using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>The Tuya integration's pure parts: the request signature, the value checks and which devices a widget lists.</summary>
public sealed class TuyaCloudTests
{
    private const string Id = "abcdefgh12345678", Secret = "0123456789abcdef0123456789abcdef";
    private const long T = 1700000000000;

    private static string Sign(List<(string, string)> headers) => headers.Single(h => h.Item1 == "sign").Item2;

    // the expected values come from the algorithm of Tuya's own Python SDK (tuya-iot-python-sdk)
    [Fact]
    public void SignsTheTokenRequestWithoutAToken()
    {
        var (url, headers) = TuyaCloud.Signed("openapi.tuyaeu.com", Id, Secret, "GET", "/v1.0/token", [new("grant_type", "1")], null, null, T, "");
        Assert.Equal("https://openapi.tuyaeu.com/v1.0/token?grant_type=1", url);
        Assert.Equal("81FA15BCAC78EF41A05BB946728B83615233930F347DB6B18169A46640F4D4CE", Sign(headers));
        Assert.DoesNotContain(headers, h => h.Item1 == "access_token");
    }

    [Fact]
    public void SignsTheQuerySortedByName()
    {
        var (url, headers) = TuyaCloud.Signed("openapi.tuyaeu.com", Id, Secret, "GET", "/v1.0/iot-01/associated-users/devices",
            [new("size", "50"), new("last_row_key", "AB12")], null, "tok123", T, "");
        Assert.Equal("https://openapi.tuyaeu.com/v1.0/iot-01/associated-users/devices?last_row_key=AB12&size=50", url);
        Assert.Equal("C06B8FF79F8E1CDFAEBAE444519B0F1C8B4ED123833BF5CA45643A71C9122299", Sign(headers));
        Assert.Contains(("access_token", "tok123"), headers);
    }

    [Fact]
    public void SignsTheBody()
    {
        var (_, headers) = TuyaCloud.Signed("openapi.tuyaeu.com", Id, Secret, "POST", "/v1.0/iot-03/devices/bf123/commands", null,
            """{"commands":[{"code":"switch_led","value":true}]}""", "tok123", T, "");
        Assert.Equal("0551390101D9A33565EDAF712416D52D595C0276C8DEFE6939E4F5AD626CED95", Sign(headers));
    }

    private static TuyaFunction F(string type, string values) => new("x", type, JsonDocument.Parse(values).RootElement.Clone());
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void ChecksValuesAgainstTheSpecification()
    {
        var bright = F("Integer", """{"min":10,"max":1000,"scale":0,"step":1}""");
        Assert.NotNull(TuyaCloud.Validate(bright, J("500")));
        Assert.Null(TuyaCloud.Validate(bright, J("5")));
        Assert.Null(TuyaCloud.Validate(bright, J("\"500\"")));
        Assert.NotNull(TuyaCloud.Validate(F("Boolean", "{}"), J("true")));
        Assert.Null(TuyaCloud.Validate(F("Boolean", "{}"), J("1")));
        var mode = F("Enum", """{"range":["white","colour"]}""");
        Assert.NotNull(TuyaCloud.Validate(mode, J("\"colour\"")));
        Assert.Null(TuyaCloud.Validate(mode, J("\"disco\"")));
        var colour = F("Json", """{"h":{"min":0,"max":360},"s":{"min":0,"max":1000},"v":{"min":0,"max":1000}}""");
        Assert.Equal("""{"h":120,"s":1000,"v":800}""", TuyaCloud.Validate(colour, J("""{"h":120,"s":1000,"v":800}"""))!.Value.GetRawText());
        Assert.NotNull(TuyaCloud.Validate(colour, J("\"{\\\"h\\\":1,\\\"s\\\":2,\\\"v\\\":3}\"")));
        Assert.Null(TuyaCloud.Validate(colour, J("""{"h":400,"s":1000,"v":800}""")));
        Assert.Null(TuyaCloud.Validate(F("Raw", "{}"), J("\"AAEC\"")));
    }

    [Fact]
    public void ListsOnlyUsableDevicesWithTheirControlFlag()
    {
        var w = new WidgetConfig { Type = "tuya" };
        w.Set("control", false);
        w.Set("items", new object[] { new { id = "bf1" }, new { id = "bf2", control = true }, new { id = "../x" }, new { id = "bf1" }, "junk" });
        Assert.Equal(new List<(string, bool)> { ("bf1", false), ("bf2", true) }, TuyaCloud.ItemsOf(w).ToList());
    }
}
