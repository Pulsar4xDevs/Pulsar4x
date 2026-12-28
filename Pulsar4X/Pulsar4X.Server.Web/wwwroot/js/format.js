// Reading the server's JSON values and writing them for people.

/** The server writes NaN and the infinities as text. */
export function num(value) { return value == null ? NaN : Number(value); }

/** A server date as Unix milliseconds. Game dates carry no time zone; they are read as UTC, so nobody's own zone shifts them. */
export function time(text) {
  if (!text) return NaN;
  const m = /^(\d{4,})-(\d\d)-(\d\d)T(\d\d):(\d\d):(\d\d)(?:\.(\d+))?/.exec(text);
  if (!m) return NaN;
  return Date.UTC(+m[1], +m[2] - 1, +m[3], +m[4], +m[5], +m[6]) + (m[7] ? Number('0.' + m[7]) * 1000 : 0);
}

/** "1.02:03:04.5" as seconds. */
export function seconds(span) {
  const m = /^(-)?(?:(\d+)\.)?(\d+):(\d\d):(\d\d(?:\.\d+)?)$/.exec(span ?? '');
  return m ? (m[1] ? -1 : 1) * ((+(m[2] ?? 0)) * 86400 + m[3] * 3600 + m[4] * 60 + +m[5]) : NaN;
}

/** Seconds as the time span text the server reads. */
export function span(total) {
  const ms = Math.round(total * 1000), pad = (n, width = 2) => String(n).padStart(width, '0');
  return `${Math.floor(ms / 86400000)}.${pad(Math.floor(ms / 3600000) % 24)}:${pad(Math.floor(ms / 60000) % 60)}:${pad(Math.floor(ms / 1000) % 60)}.${pad(ms % 1000, 3)}`;
}

export function date(ms, withSeconds = false) {
  if (!Number.isFinite(ms)) return '-';
  const text = new Date(ms).toISOString();
  return text.slice(0, 10) + ' ' + text.slice(11, withSeconds ? 19 : 16);
}

/** A length of time, in its two largest useful units. */
export function duration(total) {
  if (!Number.isFinite(total)) return '-';
  if (total < 0) return '-' + duration(-total);
  if (total < 1) return `${Math.round(total * 1000)} ms`;
  if (total < 60) return `${round(total)} s`;
  const units = [['y', 31557600], ['d', 86400], ['h', 3600], ['min', 60]];
  const i = units.findIndex(u => total >= u[1]);
  const [name, size] = units[i], whole = Math.floor(total / size), next = units[i + 1];
  const rest = next ? Math.floor((total - whole * size) / next[1]) : 0;
  return `${whole.toLocaleString('en')} ${name}` + (rest ? ` ${rest} ${next[0]}` : '');
}

function round(value) {
  const size = Math.abs(value);
  return value.toLocaleString('en', { maximumFractionDigits: size >= 100 ? 0 : size >= 10 ? 1 : 2 });
}

export function count(value) {
  value = num(value);
  return Number.isFinite(value) ? Math.round(value).toLocaleString('en') : '-';
}

/** Large counts, short: 9.2 M. */
export function short(value) {
  value = num(value);
  if (!Number.isFinite(value)) return '-';
  for (const [size, unit] of [[1e12, 'T'], [1e9, 'G'], [1e6, 'M'], [1e4, 'k']])
    if (Math.abs(value) >= size) return `${round(value / (unit === 'k' ? 1e3 : size))} ${unit}`;
  return round(value);
}

export function mass(kg) {
  kg = num(kg);
  if (!Number.isFinite(kg)) return '-';
  if (Math.abs(kg) < 1000) return `${round(kg)} kg`;
  const tonnes = kg / 1000, size = Math.abs(tonnes);
  if (size < 1e6) return `${round(tonnes)} t`;
  if (size < 1e9) return `${round(tonnes / 1e6)} Mt`;
  return size < 1e12 ? `${round(tonnes / 1e9)} Gt` : `${tonnes.toExponential(2)} t`;
}

export const AU = 149597870700;
export function distance(m) {
  m = num(m);
  if (!Number.isFinite(m)) return '-';
  const size = Math.abs(m);
  if (size >= 0.01 * AU) return `${round(m / AU)} AU`;
  if (size >= 1e9) return `${round(m / 1e9)} M km`;
  return size >= 1000 ? `${round(m / 1000)} km` : `${round(m)} m`;
}

export function speed(mps) {
  mps = num(mps);
  if (!Number.isFinite(mps)) return '-';
  return Math.abs(mps) >= 1000 ? `${round(mps / 1000)} km/s` : `${round(mps)} m/s`;
}

export function percent(fraction) {
  fraction = num(fraction);
  return Number.isFinite(fraction) ? `${Math.round(fraction * 100)}%` : '-';
}

export function money(value) {
  value = num(value);
  return Number.isFinite(value) ? `${Math.round(value).toLocaleString('en')} cr` : '-';
}

/** "NewSensorContact" as "New sensor contact". */
export function words(name) {
  const text = String(name ?? '').replace(/([a-z\d])([A-Z])/g, (_, a, b) => `${a} ${b.toLowerCase()}`);
  return text.charAt(0).toUpperCase() + text.slice(1);
}
