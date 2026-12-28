// Defence extras: point defence settings and coverage, threat tracking with range alerts, and the sensor triangle
// (the desktop's point defence panel, tracked contacts and the contact panel's spectrum view).

import { h } from '../dom.js';
import { distance, num, speed, words } from '../format.js';
import { positionOf } from '../orbits.js';

const ALERT = 'pulsar4x-alert-range';
const MODES = ['Off', 'PointDefence', 'AreaDefence', 'FinalDefensiveFire'];
const PRIORITIES = ['Threat', 'Largest', 'Smallest', 'Fastest', 'Closest', 'Furthest'];
const DOCTRINES = ['Hold', 'Tight', 'Free'];

/** The alert range the player chose, metres; 10 million km to begin with. */
export function alertRange() {
  const kept = Number(localStorage.getItem(ALERT));
  return kept > 0 ? kept : 1e10;
}

/** A ship's point defence: what it has, and its mode, priority, doctrine and interceptors per missile. */
export function pointDefence(ship, pd, send) {
  const set = change => send([{
    $type: 'SetPointDefenceSettingsCommand', TargetEntityId: ship.id,
    Mode: pd.Mode, Priority: pd.Priority, Doctrine: pd.Doctrine, ShotsPerIncoming: pd.ShotsPerIncoming, ...change,
  }], 'Point defence set.');
  const choice = (label, key, list, value) => h('label', null, `${label} `,
    h('select', { 'data-key': `pd${key}${ship.id}`, onchange: e => set({ [key]: e.target.value }) },
      list.map(v => h('option', { value: v, selected: v === String(value) }, words(v)))));
  const covered = pd.Mode !== 'Off' && pd.Mounts > 0;
  return h('div', { class: 'cx-pd' },
    h('div', { class: 'b4-row' }, h('strong', null, 'Point defence'),
      h('span', { class: `cx-badge ${covered ? 'cx-clear' : pd.Mounts > 0 ? 'cx-warn' : 'cx-danger'}` },
        covered ? 'covered' : pd.Mounts > 0 ? 'mounts idle' : 'no mounts'),
      h('span', { class: 'dim' }, `${pd.Mounts} mount${pd.Mounts === 1 ? '' : 's'}, ${pd.InterceptorsInFlight} interceptor${pd.InterceptorsInFlight === 1 ? '' : 's'} in flight`)),
    h('div', { class: 'b4-row' },
      choice('Mode', 'Mode', MODES, pd.Mode),
      choice('Priority', 'Priority', PRIORITIES, pd.Priority),
      choice('Interceptors', 'Doctrine', DOCTRINES, pd.Doctrine),
      h('label', { class: 'b4-count' }, 'Per missile ',
        h('input', { type: 'number', min: 1, max: 8, value: pd.ShotsPerIncoming, 'data-key': `pdn${ship.id}`,
          onchange: e => { const n = Math.round(+e.target.value); if (n >= 1 && n <= 8) set({ ShotsPerIncoming: n }); } }))));
}

/** The fleet's point defence posture in one line: ships covered of ships armed. */
export function posture(ships) {
  const withPd = ships.filter(s => s.entity.views.FireControlView.PointDefence);
  const on = withPd.filter(s => { const pd = s.entity.views.FireControlView.PointDefence; return pd.Mode !== 'Off' && pd.Mounts > 0; });
  return h('p', { class: on.length === withPd.length && withPd.length ? 'dim' : 'warn' },
    `Point defence: ${on.length} of ${ships.length} armed ships covered${withPd.length < ships.length ? `, ${ships.length - withPd.length} without point defence` : ''}.`);
}

/** Where a colony is: itself if it has a place, else the body it is on. */
function placeOf(e, system, at, memo) {
  return positionOf(e, system, at, memo) ?? (e.views.ColonyView?.PlanetEntityId != null ? positionOf(system.entities.get(e.views.ColonyView.PlanetEntityId), system, at, memo) : null);
}

/** Every contact with its nearest ship or colony of ours in its system and how far that is. */
export function threats(galaxy) {
  const rows = [];
  for (const system of galaxy.systems.values()) {
    const at = galaxy.shownTime(system), memo = new Map();
    const ours = [...system.entities.values()].filter(e => e.relation === 'Owned' && (e.kind === 'Ship' || e.views.ColonyView))
      .map(e => ({ e, p: placeOf(e, system, at, memo) })).filter(o => o.p);
    for (const c of system.entities.values()) {
      if (!c.views.ContactView || c.relation === 'Owned') continue;
      const there = positionOf(c, system, at, memo);
      let near = null;
      if (there) for (const o of ours) {
        const d = Math.hypot(there.x - o.p.x, there.y - o.p.y);
        if (!near || d < near.range) near = { range: d, target: o.e };
      }
      rows.push({ system, c, near });
    }
  }
  return rows.sort((a, b) => (a.near?.range ?? Infinity) - (b.near?.range ?? Infinity));
}

/** Danger inside the alert range, watch inside three times it, else clear; unknown without a range. */
export function threatLevel(row, range) {
  if (!row.near) return ['unknown', 'cx-warn'];
  if (row.near.range <= range) return ['danger', 'cx-danger'];
  if (row.near.range <= 3 * range) return ['watch', 'cx-warn'];
  return ['clear', 'cx-clear'];
}

/** The threat board: each contact's nearest asset of ours, its badge, tracking and a range alert at the chosen range. */
export function threatBoard(galaxy, { send, actions, factionId }, redraw) {
  const range = alertRange(), rows = threats(galaxy);
  return [
    h('div', { class: 'b4-row' },
      h('label', null, 'Alert range ',
        h('input', { type: 'number', class: 'cx-threshold', min: 1, step: 'any', 'data-key': 'alertkm', value: Math.round(range / 1000),
          onchange: e => { const km = +e.target.value; if (km > 0) { localStorage.setItem(ALERT, String(km * 1000)); redraw(); } } }), ' km'),
      h('span', { class: 'dim' }, `${rows.filter(r => threatLevel(r, range)[0] === 'danger').length} inside, ${rows.length} contacts`)),
    rows.length ? h('table', { class: 'cx-threats' },
      h('thead', null, h('tr', null, ['Contact', 'Nearest of ours', 'Range', 'Status', ''].map(t => h('th', null, t)))),
      h('tbody', null, rows.map(r => {
        const v = r.c.views.ContactView, [level, cls] = threatLevel(r, range);
        return h('tr', null,
          h('td', null, h('button', { class: 'link', onclick: () => actions.goTo(r.system.id, r.c.id) }, r.c.name), h('span', { class: 'dim' }, ` ${r.system.name}`)),
          h('td', null, r.near ? r.near.target.name : '—'),
          h('td', null, r.near ? distance(r.near.range) : '—'),
          h('td', null, h('span', { class: `cx-badge ${cls}` }, level), v.PaintingUs ? h('span', { class: 'cx-badge cx-danger' }, 'painting us') : null,
            v.IsGhost ? h('span', { class: 'cx-badge cx-warn' }, 'lost') : null,
            v.RangeAlert ? h('span', { class: `cx-badge ${v.RangeAlert.Inside ? 'cx-danger' : 'cx-clear'}` }, `alert ${distance(v.RangeAlert.Range_m)} of ${v.RangeAlert.TargetName}`) : null),
          h('td', null,
            h('button', { onclick: () => send([{ $type: 'SetContactTrackCommand', TargetEntityId: factionId(), ContactEntityId: r.c.id, Tracked: !v.Tracked }], v.Tracked ? 'No longer tracked.' : 'Tracking it.') }, v.Tracked ? 'Untrack' : 'Track'),
            v.Tracked && r.near ? h('button', {
              onclick: () => send([{ $type: 'SetContactRangeAlertCommand', TargetEntityId: factionId(), ContactEntityId: r.c.id, RangeTargetId: v.RangeAlert ? 0 : r.near.target.id, Range_m: v.RangeAlert ? 0 : range }],
                v.RangeAlert ? 'Range alert cleared.' : `We are told when it comes within ${distance(range)} of ${r.near.target.name}.`),
            }, v.RangeAlert ? 'Clear alert' : 'Alert') : null));
      })))
      : h('p', { class: 'empty' }, 'No contacts.'),
  ];
}

/**
 * The sensor triangle: each waveform the contact gives off (a triangle, peak at its strongest wavelength) against our best
 * receiver's upside-down V, over wavelength on a log scale and flux on a log scale. Where a triangle rises above the V,
 * that band is detected.
 */
export function sensorTriangle(contact) {
  const v = contact.ContactView, canvas = h('canvas', { class: 'cx-triangle', width: 420, height: 160, 'aria-label': 'Signal and sensor triangle' });
  const ctx = canvas.getContext('2d'), w = canvas.width, ht = canvas.height, pad = 22;
  const spectrum = v.Spectrum ?? [], sensor = v.BestSensor;
  const waves = [...spectrum.flatMap(s => [s.Min_nm, s.Max_nm]), ...(sensor ? [sensor.Min_nm, sensor.Max_nm] : [])].filter(n => n > 0);
  const fluxes = [...spectrum.map(s => s.Magnitude), ...(sensor ? [sensor.Best_Wm2, sensor.Worst_Wm2] : [])].filter(n => n > 0);
  if (!ctx || !waves.length || !fluxes.length) return h('p', { class: 'dim' }, 'No spectrum seen yet.');
  const lw0 = Math.log10(Math.min(...waves)) - 0.1, lw1 = Math.log10(Math.max(...waves)) + 0.1;
  const lf0 = Math.log10(Math.min(...fluxes)) - 0.5, lf1 = Math.log10(Math.max(...fluxes)) + 0.5;
  const x = nm => pad + (Math.log10(Math.max(nm, 1e-9)) - lw0) / (lw1 - lw0) * (w - 2 * pad);
  const y = f => ht - pad - (Math.log10(Math.max(f, 1e-300)) - lf0) / (lf1 - lf0) * (ht - 2 * pad);
  ctx.fillStyle = '#0a0e14'; ctx.fillRect(0, 0, w, ht);
  ctx.strokeStyle = '#2c3a4a'; ctx.beginPath(); ctx.moveTo(pad, ht - pad); ctx.lineTo(w - pad, ht - pad); ctx.stroke();
  for (const s of spectrum) {
    const bottom = y(10 ** lf0);
    ctx.fillStyle = 'rgba(255, 180, 84, 0.35)'; ctx.strokeStyle = '#ffb454';
    ctx.beginPath(); ctx.moveTo(x(s.Min_nm), bottom); ctx.lineTo(x(s.Peak_nm), y(s.Magnitude)); ctx.lineTo(x(s.Max_nm), bottom); ctx.closePath(); ctx.fill(); ctx.stroke();
  }
  if (sensor) {
    ctx.strokeStyle = '#5fd7ff'; ctx.lineWidth = 2;
    ctx.beginPath(); ctx.moveTo(x(sensor.Min_nm), y(sensor.Worst_Wm2)); ctx.lineTo(x(sensor.Ideal_nm), y(sensor.Best_Wm2)); ctx.lineTo(x(sensor.Max_nm), y(sensor.Worst_Wm2)); ctx.stroke();
    ctx.lineWidth = 1;
  }
  ctx.fillStyle = '#8fa1b3'; ctx.font = '10px system-ui, sans-serif';
  ctx.fillText(`${Math.round(10 ** lw0)} nm`, pad, ht - 6);
  ctx.fillText(`${Math.round(10 ** lw1)} nm`, w - pad - 50, ht - 6);
  ctx.fillText('signal ▲ (orange), receiver ∨ (blue)', pad, 12);
  return canvas;
}

/** What a band of the spectrum is called, by its peak. */
function band(nm) { return nm < 400 ? 'ultraviolet' : nm < 750 ? 'visible' : nm < 1e6 ? 'thermal (infrared)' : 'radio / EM'; }

/** The breakdown under the triangle: each signal by band and strength, and the receiver and the contact's estimates. */
export function sensorFacts(contact) {
  const v = contact.ContactView;
  return h('ul', { class: 'b4-list' },
    (v.Spectrum ?? []).map(s => h('li', null, `${words(band(s.Peak_nm))}: peak ${Math.round(s.Peak_nm)} nm, ${num(s.Magnitude).toExponential(1)} W/m²`,
      v.BestSensor ? h('span', { class: s.Magnitude >= v.BestSensor.Worst_Wm2 ? 'cx-badge cx-clear' : s.Magnitude >= v.BestSensor.Best_Wm2 ? 'cx-badge cx-warn' : 'cx-badge cx-danger' },
        s.Magnitude >= v.BestSensor.Worst_Wm2 ? 'strong' : s.Magnitude >= v.BestSensor.Best_Wm2 ? 'detected' : 'below threshold') : null)),
    v.SpeedEstimate_ms != null ? h('li', null, `Speed ${speed(v.SpeedEstimate_ms)} ±${speed(v.SpeedError_ms)}`) : null,
    h('li', { class: 'dim' }, v.RangeKnown ? `Range known to ±${Math.round(v.RangeRelativeError * 100)}%` : 'Bearing only, no range'));
}

/** Our own ship's emissions: its EMCON level and its active sensors with torch power. */
export function emissions(ship) {
  const e = ship.views.EmconView;
  if (!e) return null;
  return h('div', { class: 'cx-pd' },
    h('div', { class: 'b4-row' }, h('strong', null, 'Emissions'), h('span', { class: 'dim' }, `EMCON ${words(String(e.Level))}${e.Mixed ? ' (mixed)' : ''}`),
      e.LastPaintedBy ? h('span', { class: 'cx-badge cx-danger' }, `painted by ${e.LastPaintedBy}`) : null),
    e.ActiveSensors.length ? h('ul', { class: 'b4-weapons' }, e.ActiveSensors.map(s => h('li', null, s.Name,
      h('span', { class: s.TorchOn ? 'warn' : 'dim' }, ` ${s.TorchOn ? 'radiating' : 'dark'}, ${(s.TorchPower_W / 1000).toFixed(0)} kW, ${words(String(s.Pointing))}${s.LockTargetName ? ` on ${s.LockTargetName}` : ''}`))))
      : h('p', { class: 'dim' }, 'No active sensors; passive only.'));
}
