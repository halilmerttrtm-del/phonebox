import { API, PANEL_HEADERS, api, h, en, haptic, icon, rich, t, toast, tp as panelTp } from '../main.js';
import { W } from '../registry.js';
import { every } from './helpers.js';

/** The widget's own translations first (i18n.js TUYA_PANEL), then the panel's. */
const tp = (text) => {
  const I = window.PhoneBoxI18n;
  const own = I && I.TUYA_PANEL && I.getLang ? I.TUYA_PANEL[I.getLang()] : null;
  return own && Object.prototype.hasOwnProperty.call(own, text) ? own[text] : panelTp(text);
};

// ---------------------------------------------------------------- Tuya / Smart Life
// Lights, plugs, curtains, air conditioners, sensors… from the Tuya cloud, through the agent (which holds the Access
// Secret and checks every command against the device's specification). Tap a tile to switch it; ⋯ (or a long press)
// opens all its controls: brightness, colour temperature, colour, modes, timers, child lock, fan speed, target
// temperature… whatever the device describes. The controls are built from the device's own specification, so any
// Tuya device gets its own.

export const TUYA_ICONS = {
  dj: '💡', dd: '💡', xdd: '💡', fwd: '💡', dc: '💡', tgq: '💡', tgkg: '💡', tyndj: '💡', sxd: '💡', gyd: '💡',
  kg: '🔌', cz: '🔌', pc: '🔌', zndb: '⚡', dlq: '⚡', cl: '🪟', clkg: '🪟', ckmkzq: '🚗', mc: '🚪', fs: '🌀', fsd: '🌀',
  kt: '❄️', ktkzq: '❄️', wk: '🌡️', qn: '🔥', rs: '🚿', jsq: '💧', cs: '💧', kj: '🌫️', xxj: '🌫️', sd: '🧹', ms: '🔒', sp: '📷',
  wsdcg: '🌡️', mcs: '🚪', pir: '🏃', hps: '🧍', ywbj: '🔥', rqbj: '🔥', cobj: '🔥', sj: '💧', sgbj: '🔊', wg2: '📶', wnykq: '📺',
  bh: '☕', cwwsq: '🐾', ggq: '🌱', znrb: '🔥', mal: '🚨', ldcg: '☀️', co2bj: '🫧', pm25: '🌫️',
};
// the data point that switches a device on and off, in the order they are looked for
const MAIN = ['switch_led', 'switch', 'switch_1', 'power', 'switch_on', 'power_go', 'switch_fan'];
// what the tile shows for a sensor (the first one the device reports)
const SENSORS = ['va_temperature', 'temp_current', 'temp_indoor', 'va_humidity', 'humidity_value', 'humidity_indoor', 'cur_power', 'pm25_value', 'co2_value',
  'bright_value', 'doorcontact_state', 'pir', 'presence_state', 'watersensor_state', 'smoke_sensor_status', 'battery_percentage', 'residual_electricity'];
// data points the phone does not set (scenes and music need the Smart Life app's editors)
const SKIP = new Set(['scene_data', 'scene_data_v2', 'music_data', 'control_data', 'flash_scene_1', 'flash_scene_2', 'flash_scene_3', 'flash_scene_4',
  'scene_1', 'scene_2', 'scene_3', 'scene_4', 'dreamlight_scene_mode', 'dreamlightmic_music_data', 'lightpixel_number_set']);
const ORDER = ['switch_led', 'switch', 'switch_1', 'switch_2', 'switch_3', 'switch_4', 'switch_5', 'switch_6', 'work_mode', 'bright_value_v2', 'bright_value', 'temp_value_v2',
  'temp_value', 'colour_data_v2', 'colour_data', 'control', 'percent_control', 'mode', 'temp_set', 'fan_speed_enum', 'fan_speed', 'speed', 'fan_direction'];
const LABELS = {
  switch_led: 'Power', switch: 'Power', switch_1: 'Socket 1', switch_2: 'Socket 2', switch_3: 'Socket 3', switch_4: 'Socket 4', switch_5: 'Socket 5', switch_6: 'Socket 6',
  switch_usb1: 'USB', switch_usb2: 'USB 2', power: 'Power', power_go: 'Clean', switch_fan: 'Fan', light: 'Light', switch_light: 'Light',
  work_mode: 'Mode', mode: 'Mode', bright_value: 'Brightness', bright_value_v2: 'Brightness', bright_value_1: 'Brightness', temp_value: 'Colour temperature',
  temp_value_v2: 'Colour temperature', colour_data: 'Colour', colour_data_v2: 'Colour', countdown: 'Timer', countdown_1: 'Timer', countdown_2: 'Timer 2',
  control: 'Curtain', percent_control: 'Position', percent_state: 'Position', control_back_mode: 'Reverse direction', temp_set: 'Target temperature',
  temp_current: 'Temperature', temp_indoor: 'Temperature', va_temperature: 'Temperature', va_humidity: 'Humidity', humidity_value: 'Humidity', humidity_indoor: 'Humidity',
  humidity_set: 'Target humidity', fan_speed_enum: 'Fan speed', fan_speed: 'Fan speed', fan_speed_percent: 'Fan speed', speed: 'Fan speed', fan_direction: 'Direction',
  child_lock: 'Child lock', relay_status: 'After a power cut', light_mode: 'Indicator light', cur_power: 'Power draw', cur_current: 'Current', cur_voltage: 'Voltage',
  add_ele: 'Energy', battery_percentage: 'Battery', residual_electricity: 'Battery', battery_state: 'Battery', doorcontact_state: 'Door', pir: 'Motion',
  presence_state: 'Presence', watersensor_state: 'Water leak', smoke_sensor_status: 'Smoke', pm25_value: 'PM2.5', co2_value: 'CO₂', anion: 'Ionizer', sleep: 'Sleep',
  eco: 'Eco', heat: 'Heating', lock: 'Lock', filter_reset: 'Reset filter', suction: 'Suction', direction_control: 'Direction', switch_horizontal: 'Horizontal swing',
  switch_vertical: 'Vertical swing', windspeed: 'Fan speed', temp_unit_convert: 'Temperature unit', switch_backlight: 'Backlight', do_not_disturb: 'Do not disturb',
};
const ENUMS = {
  white: 'White', colour: 'Colour', scene: 'Scene', music: 'Music', open: 'Open', stop: 'Stop', close: 'Close', continue: 'Continue', auto: 'Auto',
  cold: 'Cool', cool: 'Cool', hot: 'Heat', heat: 'Heat', wind: 'Fan', fan: 'Fan', wet: 'Dehumidify', dehumidification: 'Dehumidify', dry: 'Dehumidify', sleep: 'Sleep', eco: 'Eco',
  low: 'Low', middle: 'Medium', mid: 'Medium', medium: 'Medium', high: 'High', strong: 'Strong', level_1: '1', level_2: '2', level_3: '3', level_4: '4', level_5: '5',
  forward: 'Forward', reverse: 'Reverse', back: 'Reverse', on: 'On', off: 'Off', memory: 'Remember', relay: 'Follow the switch', pos: 'Show position', none: 'Off',
  manual: 'Manual', smart: 'Smart', standby: 'Standby', charge_go: 'Go charging', chargego: 'Go charging', single: 'Spot', wall_follow: 'Edges', spiral: 'Spiral',
  nature: 'Natural', normal: 'Normal', true: 'Yes', false: 'No', c: '°C', f: '°F',
};
const COLOURS = [0, 25, 45, 60, 120, 175, 200, 240, 280, 320]; // preset hues
const COUNTDOWNS = [0, 900, 1800, 3600, 7200, 14400]; // timer presets in seconds

const label = (code) => tp(LABELS[code] || code.replace(/_/g, ' ').replace(/^./, (c) => c.toUpperCase()));
// an action ("open" a curtain) can need other words than a state ("open" door): "enum.<value>" first, if translated
const enumLabel = (v) => {
  const own = tp('enum.' + v);
  return own !== 'enum.' + v ? own : tp(ENUMS[v] ?? String(v).replace(/_/g, ' ').replace(/^./, (c) => c.toUpperCase()));
};
const num = (v) => (typeof v === 'number' ? v : v != null && v !== '' && !isNaN(+v) ? +v : null);
const pct = (raw, f) => { const max = num(f?.values?.max) || 1000; return Math.round((raw / max) * 100); };

/** {h, s, v} from a colour data point, whose value Tuya sends as a JSON string (or an object), or null. */
export function tuyaColour(v) {
  let o = v;
  if (typeof v === 'string') { try { o = JSON.parse(v); } catch (_) { return null; } }
  if (!o || typeof o !== 'object') return null;
  const c = { h: num(o.h), s: num(o.s), v: num(o.v) };
  return c.h == null || c.s == null || c.v == null ? null : c;
}

/** A CSS colour for an HSV value in Tuya's ranges (s and v up to 1000, or 255 for the older colour_data). */
export function tuyaCss(c, max = 1000) {
  const s = c.s / max, v = Math.max(0.35, c.v / max);
  const l = v * (1 - s / 2), sl = l === 0 || l === 1 ? 0 : (v - l) / Math.min(l, 1 - l);
  return `hsl(${Math.round(c.h)} ${Math.round(sl * 100)}% ${Math.round(l * 100)}%)`;
}

/** A value for people: scaled by the specification, with its unit (21.4 °C, 35 %, 12.5 W). */
export function tuyaValue(code, value, f) {
  if (value === true || value === false) {
    if (code === 'doorcontact_state') return value ? tp('Open') : tp('Closed');
    if (/watersensor|smoke|gas|co_/.test(code)) return value ? tp('Alarm') : tp('OK');
    return value ? tp('On') : tp('Off');
  }
  const n = num(value);
  if (n == null || typeof value === 'string' && f?.type?.toLowerCase() === 'enum') return enumLabel(value);
  if (/^(bright_value|temp_value|fan_speed_percent)/.test(code)) return pct(n, f) + '%';
  const scale = num(f?.values?.scale) || 0, unit = f?.values?.unit || '';
  const x = n / 10 ** scale;
  const text = Math.abs(x) >= 100 ? Math.round(x) : Math.round(x * 10) / 10;
  if (/countdown/.test(code)) return n ? fmtTime(n) : tp('Off');
  return text + (unit ? (unit === '%' ? '' : ' ') + unit.replace('℃', '°C').replace('℉', '°F') : '');
}

const fmtTime = (s) => (s >= 3600 ? Math.floor(s / 3600) + ' ' + tp('h') + (s % 3600 >= 60 ? ' ' + Math.floor((s % 3600) / 60) + ' ' + tp('min') : '') : Math.max(1, Math.round(s / 60)) + ' ' + tp('min'));

const fnType = (f) => String(f?.type || '').toLowerCase();
const mainOf = (d) => MAIN.find((c) => d.functions.some((f) => f.code === c && fnType(f) === 'boolean'));
const isOn = (d) => { const m = mainOf(d); return m ? d.status[m] === true : null; };

function summary(d) {
  if (!d.online) return t('w.unavailable');
  const on = isOn(d);
  if (on === false) return tp('Off');
  const fn = (code) => d.functions.find((f) => f.code === code) || d.readable.find((f) => f.code === code);
  const curtain = d.status.percent_state ?? d.status.percent_control;
  if (d.category === 'cl' || d.category === 'clkg') {
    if (curtain != null) return tuyaValue('percent_state', curtain, fn('percent_state') || fn('percent_control'));
    if (d.status.control) return enumLabel(d.status.control);
  }
  if (on === true) {
    const b = ['bright_value_v2', 'bright_value', 'bright_value_1'].find((c) => num(d.status[c]) != null && fn(c));
    const temp = d.status.temp_current ?? d.status.temp_set;
    if (['kt', 'wk', 'qn', 'ktkzq'].includes(d.category) && temp != null) return tuyaValue('temp_current', temp, fn(d.status.temp_current != null ? 'temp_current' : 'temp_set'));
    if (b && d.status.work_mode !== 'colour') return tp('On') + ' · ' + pct(d.status[b], fn(b)) + '%';
    if (num(d.status.cur_power) != null && fn('cur_power')) return tp('On') + ' · ' + tuyaValue('cur_power', d.status.cur_power, fn('cur_power'));
    return tp('On');
  }
  const s = SENSORS.find((c) => d.status[c] != null);
  if (s) return tuyaValue(s, d.status[s], fn(s));
  const first = Object.keys(d.status)[0];
  return first ? tuyaValue(first, d.status[first], fn(first)) : '—';
}

function tint(d) {
  if (isOn(d) === false || !d.online) return '';
  const code = ['colour_data_v2', 'colour_data'].find((c) => d.status[c] != null);
  if (code && d.status.work_mode === 'colour') { const c = tuyaColour(d.status[code]); if (c) return tuyaCss(c, code === 'colour_data' ? 255 : 1000); }
  return '';
}

W.tuya = {
  needs: ['tick'],
  create(box, { o }) {
    const items = [], seen = new Set();
    for (const it of Array.isArray(o.items) ? o.items : []) {
      const id = it && typeof it.id === 'string' ? it.id.trim() : '';
      if (!/^[A-Za-z0-9_-]{1,64}$/.test(id) || seen.has(id) || seen.size >= 60) continue;
      seen.add(id);
      items.push({ id, name: String(it.name || '').trim(), icon: String(it.icon || '').trim() });
    }
    const refresh = Math.min(600, Math.max(10, +o.refresh || 60)) * 1000;
    let data = null, lastKey = '', busy = null, failed = false;
    const byId = () => new Map((data?.devices || []).map((d) => [d.id, d]));
    const grid = h('div', 'ty-grid'), scenesRow = h('div', 'ty-scenes');
    if (o.title) box.append(h('div', 'w-title', o.title));
    box.append(grid);
    if (o.scenes) box.append(scenesRow);
    let dialog = null; // the open device's controls: { id, render }

    const load = async () => {
      try {
        data = await api('/tuya/state?ids=' + encodeURIComponent(items.map((i) => i.id).join(',')) + (o.scenes ? '&scenes=true' : ''), 'GET', 20000);
        failed = false;
      } catch (_) { failed = true; return false; }
    };
    // sends commands and shows the new values at once (the agent keeps them too, the next read corrects them)
    const send = async (d, commands) => {
      haptic();
      const before = { ...d.status };
      for (const c of commands) d.status[c.code] = c.value && typeof c.value === 'object' ? JSON.stringify(c.value) : c.value;
      busy = d.id; render(true); dialog?.render();
      try {
        const r = await fetch(`${API}/tuya/command/${encodeURIComponent(d.id)}?c=${encodeURIComponent(JSON.stringify(commands))}`, { method: 'POST', cache: 'no-store', headers: PANEL_HEADERS });
        if (!r.ok) { d.status = before; toast((await r.json().catch(() => ({}))).error || tp('Could not switch it'), 'err'); }
      } catch (_) { d.status = before; toast(t('panel.pcNoAnswer'), 'err'); }
      busy = null; render(true); dialog?.render();
    };
    const runScene = async (s) => {
      haptic();
      try {
        const r = await fetch(`${API}/tuya/scene/${encodeURIComponent(s.home)}/${encodeURIComponent(s.id)}`, { method: 'POST', cache: 'no-store', headers: PANEL_HEADERS });
        if (r.ok) toast(s.name, 'ok'); else toast((await r.json().catch(() => ({}))).error || tp('Could not switch it'), 'err');
      } catch (_) { toast(t('panel.pcNoAnswer'), 'err'); }
      setTimeout(async () => { await load(); render(true); }, 2500);
    };
    const toggle = (d) => { const m = mainOf(d); if (m) send(d, [{ code: m, value: !(d.status[m] === true) }]); };

    const render = (force = false) => {
      const key = JSON.stringify([data, busy, failed]);
      if (!force && key === lastKey) return;
      lastKey = key;
      if (!items.length) { grid.replaceChildren(h('div', 'empty', tp('Pick devices in the widget settings on the PC'))); return; }
      if (!data) { grid.replaceChildren(h('div', 'empty', failed ? t('panel.pcNoAnswer') : t('w.loading'))); return; }
      if (!data.configured) { grid.replaceChildren(h('div', 'empty', data.error)); return; }
      const map = byId();
      grid.replaceChildren(...items.map((it) => {
        const d = map.get(it.id);
        if (!d) return h('div', 'ty-tile gone', h('span', 'ty-ico', rich(it.icon || '◻️')), h('span', 'ty-name', it.name || it.id), h('b', 'ty-state', '—'));
        d.label = it.name || d.name;
        d.emoji = it.icon || TUYA_ICONS[d.category] || '◻️';
        // an offline device's last state is stale: it is not shown as on
        const on = d.online && isOn(d), main = mainOf(d), can = d.control && d.online;
        const more = d.functions.some((f) => f.code !== main && !SKIP.has(f.code)) || d.readable.length > 0;
        const tile = h('div', 'ty-tile' + (on ? ' on' : '') + (can && main ? ' can' : '') + (busy === d.id ? ' busy' : '') + (!d.online ? ' gone' : ''),
          h('span', 'ty-ico', rich(d.emoji)), h('span', 'ty-name', d.label), h('b', 'ty-state', summary(d)));
        const c = tint(d);
        if (c) tile.style.setProperty('--ty-tint', c);
        if (more) {
          const btn = h('button', 'ty-more', '⋯');
          btn.setAttribute('aria-label', tp('More controls'));
          btn.addEventListener('click', (e) => { e.stopPropagation(); openDevice(d.id); });
          tile.append(btn);
        }
        let pressed = 0, long = false;
        tile.addEventListener('pointerdown', () => { long = false; clearTimeout(pressed); pressed = setTimeout(() => { long = true; if (more) openDevice(d.id); }, 550); });
        for (const ev of ['pointerup', 'pointerleave', 'pointercancel']) tile.addEventListener(ev, () => clearTimeout(pressed));
        tile.addEventListener('click', () => {
          if (long) return;
          if (can && main) toggle(d);
          else if (more) openDevice(d.id);
          else if (!d.control) toast(tp('Turn on "Allow control" in the widget settings on the PC'));
        });
        return tile;
      }), ...(data.error ? [h('div', 'ty-err', icon('warn', 'm'), data.error)] : []));
      if (o.scenes) {
        const scenes = data.scenes || [];
        scenesRow.replaceChildren(...scenes.map((s) => {
          const b = h('button', 'ty-scene', rich('▶ ' + s.name));
          b.addEventListener('click', () => runScene(s));
          return b;
        }));
        scenesRow.hidden = !scenes.length;
      }
    };

    // ------------------------------------------------ a device's controls
    const openDevice = (id) => {
      haptic();
      const backdrop = h('div', 'session-backdrop ty-backdrop');
      const panel = h('div', 'session-panel ty-panel');
      panel.setAttribute('role', 'dialog');
      panel.setAttribute('aria-modal', 'true');
      const close = h('button', 'session-close', icon('x'));
      close.setAttribute('aria-label', tp('Close'));
      const body = h('div', 'ty-body');
      const head = h('div', 'ty-head');
      panel.append(h('div', 'session-panel-head', en('Tuya'), close), head, body);
      const onKey = (e) => { if (e.key === 'Escape') dismiss(); };
      const dismiss = () => { dialog = null; backdrop.remove(); document.removeEventListener('keydown', onKey); };
      close.addEventListener('click', dismiss);
      backdrop.addEventListener('click', (e) => { if (e.target === backdrop) dismiss(); });
      // the dialog stays while the controls are used: only the values are redrawn, not a slider being dragged
      let dragging = false;
      const draw = () => {
        const d = byId().get(id);
        if (!d) { dismiss(); return; }
        if (dragging) return;
        const can = d.control && d.online;
        const main = mainOf(d), on = isOn(d);
        const big = h('button', 'ty-power' + (on ? ' on' : ''), rich(d.emoji || '◻️'));
        if (main && can) big.addEventListener('click', () => toggle(d)); else big.disabled = true;
        head.replaceChildren(big, h('div', 'ty-head-text', h('h2', null, d.label || d.name), h('span', 'ty-sub', summary(d) + (d.control ? '' : ' · ' + tp('View only')))));
        const c = tint(d);
        head.style.setProperty('--ty-tint', c || '');
        const fns = d.functions.filter((f) => f.code !== main && !SKIP.has(f.code))
          .sort((a, b) => (ORDER.indexOf(a.code) + 1 || 99) - (ORDER.indexOf(b.code) + 1 || 99));
        const rows = [];
        const colourMode = d.status.work_mode;
        for (const f of fns) {
          const type = fnType(f), v = d.status[f.code];
          // a light shows the controls of its mode: brightness and warmth in white, the colour in colour mode
          if (colourMode === 'colour' && /^(bright_value|temp_value)/.test(f.code) && d.functions.some((x) => /^colour_data/.test(x.code))) continue;
          if (colourMode && colourMode !== 'colour' && /^colour_data/.test(f.code)) continue;
          const row = (control, value) => h('div', 'ty-row', h('div', 'ty-row-head', h('span', null, label(f.code)), value != null ? h('b', null, value) : null), control);
          if (type === 'boolean') {
            const sw = h('button', 'ty-switch' + (v === true ? ' on' : ''), h('i'));
            sw.setAttribute('role', 'switch');
            sw.setAttribute('aria-checked', String(v === true));
            sw.disabled = !can;
            sw.addEventListener('click', () => send(d, [{ code: f.code, value: !(v === true) }]));
            rows.push(h('div', 'ty-row ty-row-inline', h('span', null, label(f.code)), sw));
          } else if (type === 'enum') {
            const range = Array.isArray(f.values?.range) ? f.values.range : [];
            const chips = h('div', 'ty-chips', ...range.slice(0, 12).map((x) => {
              const b = h('button', 'ty-chip' + (x === v ? ' on' : ''), enumLabel(x));
              b.disabled = !can;
              b.addEventListener('click', () => { if (x !== v || f.code === 'control') send(d, [{ code: f.code, value: x }]); });
              return b;
            }));
            rows.push(row(chips, null));
          } else if (type === 'integer' || type === 'value') {
            const min = num(f.values?.min) ?? 0, max = num(f.values?.max) ?? 100, step = Math.max(1, num(f.values?.step) || 1);
            if (/countdown/.test(f.code)) {
              const chips = h('div', 'ty-chips', ...COUNTDOWNS.filter((s) => s >= min && s <= max).map((s) => {
                const b = h('button', 'ty-chip' + ((num(v) || 0) === s ? ' on' : ''), s ? fmtTime(s) : tp('Off'));
                b.disabled = !can;
                b.addEventListener('click', () => send(d, [{ code: f.code, value: s }]));
                return b;
              }));
              rows.push(row(chips, tuyaValue(f.code, v, f)));
              continue;
            }
            const out = h('b', null, tuyaValue(f.code, v ?? min, f));
            const input = h('input', 'ty-range' + (/^temp_value/.test(f.code) ? ' warm' : ''));
            Object.assign(input, { type: 'range', min, max, step, value: num(v) ?? min, disabled: !can });
            const fill = () => input.style.setProperty('--p', ((+input.value - min) / ((max - min) || 1)) * 100 + '%');
            fill();
            input.addEventListener('pointerdown', () => { dragging = true; });
            input.addEventListener('input', () => { fill(); out.textContent = tuyaValue(f.code, +input.value, f); });
            input.addEventListener('change', () => { dragging = false; send(d, [{ code: f.code, value: Math.round(+input.value / step) * step }]); });
            rows.push(h('div', 'ty-row', h('div', 'ty-row-head', h('span', null, label(f.code)), out), input));
          } else if (type === 'json' && f.values?.h && f.values?.s && f.values?.v) {
            const smax = num(f.values.s.max) || 1000, vmax = num(f.values.v.max) || 1000;
            const cur = tuyaColour(v) || { h: 0, s: smax, v: vmax };
            const set = (c) => send(d, [...(d.functions.some((x) => x.code === 'work_mode') && d.status.work_mode !== 'colour' ? [{ code: 'work_mode', value: 'colour' }] : []),
              { code: f.code, value: { h: Math.round(c.h), s: Math.round(c.s), v: Math.round(c.v) } }]);
            const swatch = h('span', 'ty-swatch');
            const paint = () => { swatch.style.background = tuyaCss(cur, smax); panel.style.setProperty('--ty-hue', `hsl(${Math.round(cur.h)} 100% 50%)`); };
            paint();
            const slider = (cls, key, maxv) => {
              const r = h('input', 'ty-range ' + cls);
              Object.assign(r, { type: 'range', min: key === 'v' ? Math.max(1, num(f.values.v.min) || 1) : 0, max: maxv, step: 1, value: cur[key], disabled: !can });
              r.addEventListener('pointerdown', () => { dragging = true; });
              r.addEventListener('input', () => { cur[key] = +r.value; paint(); });
              r.addEventListener('change', () => { dragging = false; set(cur); });
              return r;
            };
            const presets = h('div', 'ty-colours', ...COLOURS.map((hue) => {
              const b = h('button', 'ty-colour');
              b.style.background = `hsl(${hue} 90% 55%)`;
              b.disabled = !can;
              b.addEventListener('click', () => set({ h: hue, s: smax, v: cur.v || vmax }));
              return b;
            }));
            rows.push(h('div', 'ty-row', h('div', 'ty-row-head', h('span', null, label(f.code)), swatch), presets,
              h('div', 'ty-slider-label', tp('Hue')), slider('hue', 'h', num(f.values.h.max) || 360),
              h('div', 'ty-slider-label', tp('Saturation')), slider('sat', 's', smax),
              h('div', 'ty-slider-label', tp('Brightness')), slider('val', 'v', vmax)));
          } else if (type === 'string' && v != null) {
            rows.push(row(null, String(v)));
          }
        }
        // what the device only reports: temperature, humidity, power, battery…
        const settable = new Set(d.functions.map((f) => f.code));
        const info = d.readable.filter((f) => !settable.has(f.code) && d.status[f.code] != null && !SKIP.has(f.code) && fnType(f) !== 'raw' && fnType(f) !== 'json'
          && !(typeof d.status[f.code] === 'string' && d.status[f.code].length > 40));
        if (info.length) rows.push(h('div', 'session-grid ty-info', ...info.map((f) => h('div', 'session-cell', h('span', null, label(f.code)), h('strong', null, tuyaValue(f.code, d.status[f.code], f))))));
        if (!rows.length) rows.push(h('p', 'session-note', tp('This device has no other controls.')));
        body.replaceChildren(...rows);
      };
      panel.addEventListener('pointerup', () => { if (dragging) setTimeout(() => { dragging = false; }, 400); });
      dialog = { id, render: draw };
      draw();
      backdrop.append(panel);
      document.body.append(backdrop);
      close.focus();
      document.addEventListener('keydown', onKey);
    };

    const tick = every(refresh, async () => { const ok = await load(); render(); dialog?.render(); return ok; }, 15000);
    return {
      update: () => { tick(); render(); },
      destroy() { if (dialog) document.querySelector('.ty-backdrop')?.remove(); dialog = null; },
    };
  },
};
