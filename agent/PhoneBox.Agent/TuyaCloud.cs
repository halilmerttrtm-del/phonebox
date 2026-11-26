using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

/// <summary>One data point a device can be set to (a "function") or reports (a "status"), from its specification.</summary>
public sealed record TuyaFunction(string Code, string Type, JsonElement Values);

/// <summary>What the phone gets for one device: never the local key, the owner or the IP.</summary>
public sealed record TuyaDeviceView(string Id, string Name, string Category, bool Online, bool Control,
    Dictionary<string, JsonElement> Status, List<TuyaFunction> Functions, List<TuyaFunction> Readable);

public sealed record TuyaScene(string Home, string Id, string Name);

/// <summary>
/// Tuya / Smart Life devices through the Tuya Cloud OpenAPI (a cloud project on platform.tuya.com, with the Smart Life
/// app account linked to it). The Access Secret never leaves this computer. Like the Home Assistant widget, the phone
/// only sees the devices its Tuya widgets list, and may only control those whose widget allows it; every command is
/// checked against the device's own specification first.
///
/// The free IoT Core plan allows roughly 26,000 calls a month, so the agent reads all the devices (with their states)
/// in one paged call, reads it again at most every "refresh" seconds and only while a phone shows a Tuya widget, keeps
/// the specifications for 12 hours and the scenes for 30 minutes, and applies a command's values to its cache instead
/// of reading the device again.
/// </summary>
public sealed partial class TuyaCloud(ConfigStore config, ILogger<TuyaCloud> log)
{
    /// <summary>Data center → OpenAPI host. The host is never taken from the settings as text (no request to another server).</summary>
    public static readonly IReadOnlyDictionary<string, string> Hosts = new Dictionary<string, string>
    {
        ["eu"] = "openapi.tuyaeu.com",         // Central Europe (Turkey, most of Europe)
        ["weu"] = "openapi-weaz.tuyaeu.com",   // Western Europe
        ["us"] = "openapi.tuyaus.com",         // Western America
        ["ueaz"] = "openapi-ueaz.tuyaus.com",  // Eastern America
        ["cn"] = "openapi.tuyacn.com",         // China
        ["in"] = "openapi.tuyain.com",         // India
        ["sg"] = "openapi-sg.iotbing.com",     // Singapore
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private const string NotSetUp = "Set up Tuya in Settings › General";
    internal const int MaxItems = 60;
    private const int MaxCommands = 8;

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex IdPattern();

    private sealed record Device(string Id, string Name, string Category, bool Online, string? Uid, Dictionary<string, JsonElement> Status);
    private sealed record Spec(List<TuyaFunction> Functions, List<TuyaFunction> Status, DateTime At);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _token;
    private string _tokenKey = "";
    private DateTime _tokenUntil = DateTime.MinValue;
    private Dictionary<string, Device> _devices = [];
    private DateTime _devicesAt = DateTime.MinValue;
    private string _devicesKey = "";
    private string? _error;
    private readonly Dictionary<string, Spec> _specs = [];
    private List<TuyaScene> _scenes = [];
    private DateTime _scenesAt = DateTime.MinValue;
    private string? _scenesError;
    private long _calls;
    private readonly DateTime _since = DateTime.UtcNow;

    // ---------------------------------------------------------------- which devices the phone may see and control

    private static IEnumerable<WidgetConfig> Widgets(AgentConfig cfg) => cfg.Widgets(enabledPagesOnly: true).Where(w => w.Type == "tuya");

    /// <summary>The devices a widget lists ("items": [{ id, name, icon, control }]), each with whether the phone may control it.</summary>
    public static IEnumerable<(string Id, bool Control)> ItemsOf(WidgetConfig w)
    {
        var widgetControl = w.Bool("control") != false;
        if (w.Opt("items") is not { ValueKind: JsonValueKind.Array } items) yield break;
        var seen = new HashSet<string>();
        foreach (var item in items.EnumerateArray())
        {
            if (seen.Count >= MaxItems) yield break;
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String) continue;
            var id = idEl.GetString()!.Trim();
            if (!IdPattern().IsMatch(id) || !seen.Add(id)) continue;
            var control = item.TryGetProperty("control", out var c) && c.ValueKind is JsonValueKind.True or JsonValueKind.False ? c.GetBoolean() : widgetControl;
            yield return (id, control);
        }
    }

    private static bool ControlAllowed(AgentConfig cfg, string id) => Widgets(cfg).Any(w => ItemsOf(w).Any(i => i.Control && i.Id == id));

    private static bool ScenesAllowed(AgentConfig cfg, bool control) =>
        Widgets(cfg).Any(w => w.Bool("scenes") == true && (!control || w.Bool("control") != false));

    /// <summary>How old the device states may be: the shortest "refresh" of the widgets, 10 seconds to 10 minutes (default 60).</summary>
    private static TimeSpan MaxAge(AgentConfig cfg)
    {
        var seconds = Widgets(cfg).Select(w => w.Int("refresh") ?? 60).DefaultIfEmpty(60).Min();
        return TimeSpan.FromSeconds(Math.Clamp(seconds, 10, 600) - 1);
    }

    private static bool Configured(TuyaConfig t) => !string.IsNullOrWhiteSpace(t.AccessId) && !string.IsNullOrWhiteSpace(t.AccessSecret) && Hosts.ContainsKey(t.Region);

    private static string ServerKey(TuyaConfig t) => $"{t.Region}\n{t.AccessId}\n{t.AccessSecret}";

    // ---------------------------------------------------------------- the phone's endpoints

    /// <summary>The listed devices with their states and specifications, and the scenes when asked for (and a widget shows them).</summary>
    public async Task<object> StateAsync(IEnumerable<string> ids, bool wantScenes, CancellationToken ct)
    {
        var cfg = config.Get();
        var t = cfg.Tuya;
        if (!Configured(t)) return new { configured = false, error = NotSetUp, devices = Array.Empty<TuyaDeviceView>(), scenes = Array.Empty<TuyaScene>(), calls = _calls };
        var allowed = new Dictionary<string, bool>();
        foreach (var (id, control) in Widgets(cfg).SelectMany(ItemsOf)) allowed[id] = allowed.GetValueOrDefault(id) || control;
        var wanted = ids.Where(allowed.ContainsKey).Distinct().Take(MaxItems).ToList();
        var views = new List<TuyaDeviceView>();
        string? error;
        await _lock.WaitAsync(ct);
        try
        {
            await RefreshDevicesAsync(t, MaxAge(cfg), ct);
            error = _error;
            foreach (var id in wanted)
            {
                var spec = await SpecAsync(t, id, ct);
                if (!_devices.TryGetValue(id, out var d))
                {
                    views.Add(new TuyaDeviceView(id, id, "", false, false, [], [], []));
                    continue;
                }
                views.Add(new TuyaDeviceView(d.Id, d.Name, d.Category, d.Online, allowed[id], new(d.Status),
                    spec?.Functions ?? [], spec?.Status ?? []));
            }
        }
        finally { _lock.Release(); }
        List<TuyaScene> scenes = [];
        if (wantScenes && ScenesAllowed(cfg, control: false))
        {
            scenes = await ScenesAsync(t, fresh: false, ct);
            error ??= _scenesError;
        }
        return new { configured = true, error, devices = views, scenes, calls = _calls };
    }

    /// <summary>Sends commands (a JSON array of { code, value }) to a device a widget lets the phone control.</summary>
    public async Task<string?> CommandAsync(string id, string json, CancellationToken ct)
    {
        var cfg = config.Get();
        const string notAllowed = "controlling this device is not allowed in the widget's settings";
        if (!IdPattern().IsMatch(id) || !ControlAllowed(cfg, id)) return notAllowed;
        var t = cfg.Tuya;
        if (!Configured(t)) return NotSetUp;
        List<(string Code, JsonElement Value)> commands = [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return "commands must be a list";
            foreach (var c in doc.RootElement.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String || !c.TryGetProperty("value", out var value))
                    return "each command needs a code and a value";
                commands.Add((code.GetString()!, value.Clone()));
            }
        }
        catch (JsonException) { return "commands are not valid JSON"; }
        if (commands.Count is 0 or > MaxCommands) return $"send 1 to {MaxCommands} commands";

        Spec? spec;
        await _lock.WaitAsync(ct);
        try { spec = await SpecAsync(t, id, ct); }
        finally { _lock.Release(); }
        if (spec is null) return _error ?? "Tuya does not describe this device";
        var checkedCommands = new List<object>();
        var applied = new List<(string Code, JsonElement Value)>();
        foreach (var (code, value) in commands)
        {
            var f = spec.Functions.FirstOrDefault(x => x.Code == code);
            if (f is null) return $"{code} cannot be set on this device";
            if (Validate(f, value) is not { } ok) return $"{code}: value out of range";
            checkedCommands.Add(new { code, value = ok });
            applied.Add((code, ok));
        }
        // the permission and the settings may have changed while the specification was read
        var now = config.Get();
        if (!ControlAllowed(now, id)) return notAllowed;
        if (ServerKey(now.Tuya) != ServerKey(t)) return "Tuya settings changed; try again";
        try
        {
            await CallAsync(t, HttpMethod.Post, $"/v1.0/iot-03/devices/{id}/commands", null, JsonSerializer.Serialize(new { commands = checkedCommands }), ct);
            log.LogInformation("tuya: {Id} <- {Codes}", id, string.Join(',', applied.Select(a => a.Code)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // an answer that was lost may still have switched the device: read it again next time
            if (ex is not TuyaException) { await _lock.WaitAsync(CancellationToken.None); try { _devicesAt = DateTime.MinValue; } finally { _lock.Release(); } }
            return Message(ex);
        }
        // the cloud accepted it: show the new values now, the next read corrects them if the device did otherwise
        await _lock.WaitAsync(CancellationToken.None);
        try
        {
            if (_devices.TryGetValue(id, out var d))
                foreach (var (code, value) in applied) d.Status[code] = value.ValueKind == JsonValueKind.Object ? JsonSerializer.SerializeToElement(value.GetRawText()) : value;
        }
        finally { _lock.Release(); }
        return null;
    }

    /// <summary>Runs a Tap-to-Run scene from the Smart Life app, when a widget shows scenes and allows control.</summary>
    public async Task<string?> SceneAsync(string home, string scene, CancellationToken ct)
    {
        var cfg = config.Get();
        if (!IdPattern().IsMatch(home) || !IdPattern().IsMatch(scene) || !ScenesAllowed(cfg, control: true))
            return "running scenes is not allowed in the widget's settings";
        var t = cfg.Tuya;
        if (!Configured(t)) return NotSetUp;
        var scenes = await ScenesAsync(t, fresh: false, ct);
        if (!scenes.Any(s => s.Home == home && s.Id == scene)) scenes = await ScenesAsync(t, fresh: true, ct);
        if (!scenes.Any(s => s.Home == home && s.Id == scene)) return _scenesError ?? "Tuya does not know this scene";
        try
        {
            await CallAsync(t, HttpMethod.Post, $"/v1.0/homes/{home}/scenes/{scene}/trigger", null, "", ct);
            log.LogInformation("tuya: scene {Scene}", scene);
            await _lock.WaitAsync(CancellationToken.None);
            try { _devicesAt = DateTime.MinValue; } finally { _lock.Release(); } // the scene changed devices
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { return Message(ex); }
    }

    // ---------------------------------------------------------------- the settings page (local only)

    /// <summary>Every device of the linked account (id, name, category, online), for the picker in Settings. The phone never gets this.</summary>
    public async Task<object> ListAsync(CancellationToken ct)
    {
        var t = config.Get().Tuya;
        if (!Configured(t)) return new { configured = false, error = NotSetUp, devices = Array.Empty<object>() };
        await _lock.WaitAsync(ct);
        try
        {
            await RefreshDevicesAsync(t, TimeSpan.FromSeconds(10), ct);
            return new
            {
                configured = true, error = _error,
                devices = _devices.Values.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(d => new { id = d.Id, name = d.Name, category = d.Category, online = d.Online }).ToList(),
            };
        }
        finally { _lock.Release(); }
    }

    /// <summary>Settings › Test: a token and the first page of devices with the given (possibly unsaved) settings.</summary>
    public async Task<string> TestAsync(TuyaConfig body, CancellationToken ct)
    {
        var saved = config.Get().Tuya;
        var t = new TuyaConfig
        {
            Region = (body.Region ?? "").Trim().ToLowerInvariant(),
            AccessId = body.AccessId?.Trim(),
            AccessSecret = string.IsNullOrWhiteSpace(body.AccessSecret) && body.AccessId?.Trim() == saved.AccessId ? saved.AccessSecret : body.AccessSecret?.Trim(),
        };
        if (!Hosts.ContainsKey(t.Region)) return "Pick a data center";
        if (!Configured(t)) return "Enter the Access ID and the Access Secret";
        try
        {
            var r = await CallAsync(t, HttpMethod.Get, "/v1.0/iot-01/associated-users/devices", [new("size", "50")], null, ct);
            var n = Has(r, "devices", out var list) && list.ValueKind == JsonValueKind.Array ? list.GetArrayLength() : 0;
            var more = Has(r, "has_more", out var hm) && hm.ValueKind == JsonValueKind.True;
            return n == 0
                ? "Connected, but no devices: link your Smart Life app account to the project (Devices › Link App Account) and check the data center"
                : $"Connected: {n}{(more ? "+" : "")} devices";
        }
        catch (Exception ex) { return Message(ex); }
    }

    // ---------------------------------------------------------------- reading the cloud (call with _lock held)

    private async Task RefreshDevicesAsync(TuyaConfig t, TimeSpan maxAge, CancellationToken ct)
    {
        var key = ServerKey(t);
        if (_devicesKey == key && DateTime.UtcNow - _devicesAt < maxAge) return;
        try
        {
            var map = new Dictionary<string, Device>();
            var missingStatus = new List<string>();
            string? lastRow = null;
            for (var page = 0; page < 20; page++)
            {
                var query = new List<KeyValuePair<string, string>> { new("size", "50") };
                if (lastRow is not null) query.Add(new("last_row_key", lastRow));
                var r = await CallAsync(t, HttpMethod.Get, "/v1.0/iot-01/associated-users/devices", query, null, ct);
                if (Has(r, "devices", out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var e in list.EnumerateArray())
                    {
                        if (Str(e, "id") is not { } id || !IdPattern().IsMatch(id)) continue;
                        var status = new Dictionary<string, JsonElement>();
                        if (e.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.Array) ReadStatus(st, status);
                        else missingStatus.Add(id);
                        map[id] = new Device(id, (Str(e, "name") ?? id).Trim(), Str(e, "category") ?? "",
                            e.TryGetProperty("online", out var on) && on.ValueKind == JsonValueKind.True, Str(e, "uid"), status);
                    }
                var more = Has(r, "has_more", out var hm) && hm.ValueKind == JsonValueKind.True;
                lastRow = Str(r, "last_row_key");
                if (!more || string.IsNullOrEmpty(lastRow)) break;
            }
            // an answer without states: ask for them in batches of 20
            foreach (var batch in missingStatus.Chunk(20))
            {
                var r = await CallAsync(t, HttpMethod.Get, "/v1.0/iot-03/devices/status", [new("device_ids", string.Join(',', batch))], null, ct);
                if (r.ValueKind != JsonValueKind.Array) continue;
                foreach (var e in r.EnumerateArray())
                    if (Str(e, "id") is { } id && map.TryGetValue(id, out var d) && e.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.Array)
                        ReadStatus(st, d.Status);
            }
            _devices = map;
            _error = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _error = Message(ex);
            if (_devicesKey != key) _devices = []; // another account's devices must not answer for these settings
            log.LogDebug("tuya: {Msg}", _error);
        }
        _devicesKey = key;
        _devicesAt = DateTime.UtcNow;
    }

    private async Task<Spec?> SpecAsync(TuyaConfig t, string id, CancellationToken ct)
    {
        var key = ServerKey(t) + "\n" + id;
        if (_specs.TryGetValue(key, out var s) && DateTime.UtcNow - s.At < TimeSpan.FromHours(s.Functions.Count + s.Status.Count == 0 ? 0.25 : 12)) return s;
        try
        {
            var r = await CallAsync(t, HttpMethod.Get, $"/v1.0/iot-03/devices/{id}/specification", null, null, ct);
            s = new Spec(ReadFunctions(r, "functions"), ReadFunctions(r, "status"), DateTime.UtcNow);
            _specs[key] = s;
            return s;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _error ??= Message(ex);
            return s; // an older specification still describes the device
        }
    }

    private async Task<List<TuyaScene>> ScenesAsync(TuyaConfig t, bool fresh, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (!fresh && DateTime.UtcNow - _scenesAt < TimeSpan.FromMinutes(30)) return _scenes;
            // the scenes belong to the homes of the app account that owns the devices
            await RefreshDevicesAsync(t, TimeSpan.FromMinutes(10), ct);
            var uids = _devices.Values.Select(d => d.Uid).Where(u => !string.IsNullOrEmpty(u) && IdPattern().IsMatch(u!)).Distinct().Take(3).ToList();
            var list = new List<TuyaScene>();
            try
            {
                foreach (var uid in uids)
                {
                    var homes = await CallAsync(t, HttpMethod.Get, $"/v1.0/users/{uid}/homes", null, null, ct);
                    if (homes.ValueKind != JsonValueKind.Array) continue;
                    foreach (var home in homes.EnumerateArray().Take(10))
                    {
                        if (Str(home, "home_id") is not { } homeId || !IdPattern().IsMatch(homeId)) continue;
                        var scenes = await CallAsync(t, HttpMethod.Get, $"/v1.0/homes/{homeId}/scenes", null, null, ct);
                        if (scenes.ValueKind != JsonValueKind.Array) continue;
                        foreach (var sc in scenes.EnumerateArray())
                            if (Str(sc, "scene_id") is { } sid && IdPattern().IsMatch(sid) && !(sc.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.False))
                                list.Add(new TuyaScene(homeId, sid, (Str(sc, "name") ?? sid).Trim()));
                    }
                }
                _scenes = list.Take(60).ToList();
                _scenesError = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _scenesError = "Scenes: " + Message(ex);
            }
            _scenesAt = DateTime.UtcNow;
            return _scenes;
        }
        finally { _lock.Release(); }
    }

    private static void ReadStatus(JsonElement array, Dictionary<string, JsonElement> into)
    {
        foreach (var p in array.EnumerateArray())
            if (Str(p, "code") is { } code && p.TryGetProperty("value", out var v)) into[code] = v.Clone();
    }

    private static List<TuyaFunction> ReadFunctions(JsonElement r, string name)
    {
        var list = new List<TuyaFunction>();
        if (!Has(r, name, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var f in arr.EnumerateArray())
        {
            if (Str(f, "code") is not { } code || Str(f, "type") is not { } type) continue;
            // "values" is JSON in a string: {"min":10,"max":1000,"scale":0,"step":1,"unit":""} or {"range":["white","colour"]}
            JsonElement values;
            try { values = f.TryGetProperty("values", out var v) && v.ValueKind == JsonValueKind.String ? JsonDocument.Parse(v.GetString()!).RootElement.Clone() : JsonSerializer.SerializeToElement(new { }); }
            catch (JsonException) { values = JsonSerializer.SerializeToElement(new { }); }
            list.Add(new TuyaFunction(code, type, values));
        }
        return list;
    }

    /// <summary>The value to send when it fits the function's type and range, otherwise null.</summary>
    internal static JsonElement? Validate(TuyaFunction f, JsonElement v)
    {
        double? Num(JsonElement o, string n) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(n, out var x) && x.ValueKind == JsonValueKind.Number ? x.GetDouble() : null;
        switch (f.Type.ToLowerInvariant())
        {
            case "boolean" or "bool":
                return v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v : null;
            case "integer" or "value":
            {
                if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out var n)) return null;
                var min = Num(f.Values, "min") ?? long.MinValue;
                var max = Num(f.Values, "max") ?? long.MaxValue;
                return n >= min && n <= max ? v : null;
            }
            case "enum":
            {
                if (v.ValueKind != JsonValueKind.String) return null;
                var s = v.GetString();
                return f.Values.ValueKind == JsonValueKind.Object && f.Values.TryGetProperty("range", out var range) && range.ValueKind == JsonValueKind.Array
                    && range.EnumerateArray().Any(r => r.ValueKind == JsonValueKind.String && r.GetString() == s) ? v : null;
            }
            case "string":
                return v.ValueKind == JsonValueKind.String && v.GetString()!.Length <= 255 ? v : null;
            case "json":
            {
                // colours only ({"h":0-360,"s":..,"v":..}); other JSON data points (scenes, music) are not set from the phone
                if (v.ValueKind == JsonValueKind.String) { try { using var d = JsonDocument.Parse(v.GetString()!); v = d.RootElement.Clone(); } catch (JsonException) { return null; } }
                if (v.ValueKind != JsonValueKind.Object || f.Values.ValueKind != JsonValueKind.Object) return null;
                var keys = new[] { "h", "s", "v" };
                if (!keys.All(k => f.Values.TryGetProperty(k, out _))) return null;
                var o = new Dictionary<string, long>();
                foreach (var k in keys)
                {
                    if (!v.TryGetProperty(k, out var x) || x.ValueKind != JsonValueKind.Number || !x.TryGetInt64(out var n)) return null;
                    var range = f.Values.GetProperty(k);
                    if (n < (Num(range, "min") ?? 0) || n > (Num(range, "max") ?? 1000)) return null;
                    o[k] = n;
                }
                return JsonSerializer.SerializeToElement(o);
            }
            default:
                return null;
        }
    }

    private static bool Has(JsonElement e, string n, out JsonElement v)
    {
        v = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out v);
    }

    private static string? Str(JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
            : null;

    // ---------------------------------------------------------------- signed requests

    private sealed class TuyaException(long code, string message) : Exception(message)
    {
        public long Code { get; } = code;
    }

    private static string Message(Exception ex) => ex switch
    {
        TuyaException { Code: 1004 } => "Tuya refused the signature: check the Access Secret",
        TuyaException { Code: 1005 or 2009 } => "Tuya does not know this Access ID (or it is in another data center)",
        TuyaException { Code: 1106 } => "Tuya refused: the device is not in the linked app account, or the project lacks the API (IoT Core / Smart Home Basic Service)",
        TuyaException { Code: 28841002 or 28841105 } => "Tuya refused: the cloud project's API quota or trial has run out (platform.tuya.com › Cloud › Cloud Services)",
        TuyaException { Code: 2008 } => "The device is offline",
        TuyaException t => $"Tuya: {t.Message} ({t.Code})",
        TaskCanceledException => "Tuya did not answer",
        HttpRequestException => "Tuya cannot be reached: " + ex.Message,
        _ => ex.Message,
    };

    /// <summary>The "result" of a signed OpenAPI request; throws <see cref="TuyaException"/> when Tuya says no.</summary>
    private async Task<JsonElement> CallAsync(TuyaConfig t, HttpMethod method, string path, List<KeyValuePair<string, string>>? query, string? body, CancellationToken ct, bool retried = false)
    {
        var token = await TokenAsync(t, ct);
        var root = await SendAsync(t, method, path, query, body, token, ct);
        var code = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt64() : 0;
        if (!retried && code is 1010 or 1011 or 1012)
        {
            await _tokenLock.WaitAsync(ct);
            try { if (_token == token) _token = null; } finally { _tokenLock.Release(); }
            return await CallAsync(t, method, path, query, body, ct, retried: true);
        }
        return Result(root);
    }

    private static JsonElement Result(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new TuyaException(0, "unexpected answer");
        // an object even when Tuya sends no result, so callers can look for properties without checking the kind
        if (root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True)
            return root.TryGetProperty("result", out var r) && r.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? r : JsonSerializer.SerializeToElement(new { });
        var code = root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt64() : 0;
        throw new TuyaException(code, Str(root, "msg") ?? "request failed");
    }

    private async Task<string> TokenAsync(TuyaConfig t, CancellationToken ct)
    {
        var key = ServerKey(t);
        await _tokenLock.WaitAsync(ct);
        try
        {
            if (_token is not null && _tokenKey == key && DateTime.UtcNow < _tokenUntil) return _token;
            var r = Result(await SendAsync(t, HttpMethod.Get, "/v1.0/token", [new("grant_type", "1")], null, null, ct));
            _token = Str(r, "access_token") ?? throw new TuyaException(0, "no access token in Tuya's answer");
            var seconds = Has(r, "expire_time", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt64() : 3600;
            _tokenUntil = DateTime.UtcNow.AddSeconds(Math.Max(60, seconds - 120));
            _tokenKey = key;
            return _token;
        }
        finally { _tokenLock.Release(); }
    }

    private async Task<JsonElement> SendAsync(TuyaConfig t, HttpMethod method, string path, List<KeyValuePair<string, string>>? query, string? body, string? token, CancellationToken ct)
    {
        var (url, headers) = Signed(Hosts[t.Region], t.AccessId!, t.AccessSecret!, method.Method, path, query, body, token,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "");
        using var req = new HttpRequestMessage(method, url);
        foreach (var (k, v) in headers) req.Headers.TryAddWithoutValidation(k, v);
        if (body is not null && method != HttpMethod.Get) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        Interlocked.Increment(ref _calls);
        using var res = await Http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode && text.Length == 0) throw new HttpRequestException($"Tuya answered {(int)res.StatusCode}");
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException) { throw new HttpRequestException($"Tuya answered {(int)res.StatusCode} without JSON"); }
    }

    /// <summary>
    /// The URL and headers of a request signed with Tuya's HMAC-SHA256 scheme:
    /// sign = HMAC(secret, clientId [+ accessToken] + t + nonce + stringToSign), with
    /// stringToSign = METHOD \n SHA256(body) \n (no signed headers) \n path?sorted-query (not URL-encoded).
    /// </summary>
    internal static (string Url, List<(string, string)> Headers) Signed(string host, string clientId, string secret, string method, string path,
        List<KeyValuePair<string, string>>? query, string? body, string? token, long t, string nonce)
    {
        var sorted = (query ?? []).OrderBy(q => q.Key, StringComparer.Ordinal).ToList();
        var signPath = path + (sorted.Count > 0 ? "?" + string.Join('&', sorted.Select(q => q.Key + "=" + q.Value)) : "");
        var url = "https://" + host + path + (sorted.Count > 0 ? "?" + string.Join('&', sorted.Select(q => Uri.EscapeDataString(q.Key) + "=" + Uri.EscapeDataString(q.Value))) : "");
        var bodyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body ?? ""))).ToLowerInvariant();
        var stringToSign = $"{method.ToUpperInvariant()}\n{bodyHash}\n\n{signPath}";
        var payload = clientId + (token ?? "") + t.ToString(System.Globalization.CultureInfo.InvariantCulture) + nonce + stringToSign;
        var sign = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload)));
        var headers = new List<(string, string)>
        {
            ("client_id", clientId), ("sign", sign), ("t", t.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("sign_method", "HMAC-SHA256"), ("lang", "en"),
        };
        if (nonce.Length > 0) headers.Add(("nonce", nonce));
        if (token is not null) headers.Add(("access_token", token));
        return (url, headers);
    }
}
