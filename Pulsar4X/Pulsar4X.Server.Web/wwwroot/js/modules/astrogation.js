// Astrogation (the desktop DeltaVMapWindow, PorkchopPanel and ManeuverNodePanel): from one body of the shown system to another,
// the Hohmann transfer (departure and arrival burns, transit time, phase angle and the wait for it) and a porkchop of Lambert
// transfers over departure date and flight time, worked out from the orbits the server sent. A floating window from the map's
// tool row. Planning only: it gives no order. Orbits are taken in the system's plane (inclination left out).

import { h, render } from '../dom.js';
import { date, distance, duration, speed } from '../format.js';
import { anomalyAt, pointAt, samplePath } from '../orbits.js';
import { floatingWindow, toolButton } from '../modules/combat.js';
import { select } from '../modules/commanders.js';

const G = 6.674e-11;
const TWO_PI = 2 * Math.PI;
const COLS = 36, ROWS = 28;
// One-hue ramp, the cheap transfers brightest (they are what is looked for); the dear ones fade into the dark surface.
const RAMP = ['#0e3d7e', '#0f4a96', '#1757ac', '#1b64be', '#2370cd', '#257de0', '#338ced', '#519ced', '#6aabf1', '#84b9f3', '#9dc8f7', '#b6d5f8', '#cce3fd'];

const wrap = a => ((a % TWO_PI) + TWO_PI) % TWO_PI;
const len = v => Math.hypot(v.x, v.y);

/** Position relative to the body it goes around, at `at` (ms). */
function rel(entity, at) { return pointAt(entity.conic, anomalyAt(entity.conic, at)); }

/** Velocity relative to its parent, by a short difference. */
function vel(entity, at) {
  const a = rel(entity, at - 5000), b = rel(entity, at + 5000);
  return { x: (b.x - a.x) / 10, y: (b.y - a.y) / 10 };
}

function chain(system, entity) {
  const out = [];
  for (let e = entity; e && out.length < 12; e = e.conic?.parent != null ? system.entities.get(e.conic.parent) : null) out.push(e);
  return out;
}

/**
 * What the transfer is between: two bodies round the same parent (`a`, `b`, `mu` the parent's), the origin's and the target's own
 * ancestors used when they go round different ones. Null when nothing links them.
 */
export function legOf(system, origin, target) {
  if (!origin?.conic || !target?.conic || origin === target) return null;
  for (const a of chain(system, origin))
    for (const b of chain(system, target))
      if (a !== b && a.conic && b.conic && a.conic.parent === b.conic.parent)
        return { a, b, mu: Number(a.orbit.StandardGravParameter), parent: system.entities.get(a.conic.parent) };
  return null;
}

/** The Hohmann transfer between circular orbits of radius r1 and r2 round mu: the two burns (v-infinity) and the time. */
export function hohmann(mu, r1, r2) {
  const at = (r1 + r2) / 2;
  const dv1 = Math.abs(Math.sqrt(mu / r1) * (Math.sqrt(2 * r2 / (r1 + r2)) - 1));
  const dv2 = Math.abs(Math.sqrt(mu / r2) * (1 - Math.sqrt(2 * r1 / (r1 + r2))));
  return { dv1, dv2, time: Math.PI * Math.sqrt(at ** 3 / mu), a: at };
}

/** A burn from a circular parking orbit at radius rp round a body of gravity muB that leaves (or arrives) at v-infinity. */
export function oberth(vinf, muB, rp) {
  if (!(muB > 0) || !(rp > 0)) return vinf;
  return Math.sqrt(vinf * vinf + 2 * muB / rp) - Math.sqrt(muB / rp);
}

function stumpff(z) {
  if (z > 1e-8) { const s = Math.sqrt(z); return { c: (1 - Math.cos(s)) / z, s: (s - Math.sin(s)) / (s * s * s) }; }
  if (z < -1e-8) { const s = Math.sqrt(-z); return { c: (Math.cosh(s) - 1) / -z, s: (Math.sinh(s) - s) / (s * s * s) }; }
  return { c: 0.5, s: 1 / 6 };
}

/** Lambert's problem in the plane, prograde, one revolution at most: velocities at r1 and r2 for a flight of `tof` seconds. */
export function lambert(r1v, r2v, tof, mu) {
  const r1 = len(r1v), r2 = len(r2v);
  let dth = Math.acos(Math.max(-1, Math.min(1, (r1v.x * r2v.x + r1v.y * r2v.y) / (r1 * r2))));
  if (r1v.x * r2v.y - r1v.y * r2v.x < 0) dth = TWO_PI - dth;
  const A = Math.sin(dth) * Math.sqrt(r1 * r2 / (1 - Math.cos(dth)));
  if (!Number.isFinite(A) || Math.abs(A) < 1e-9) return null;
  const yOf = z => { const { c, s } = stumpff(z); return { y: r1 + r2 + A * (z * s - 1) / Math.sqrt(c), c, s }; };
  let lo = -4 * Math.PI * Math.PI, hi = 4 * Math.PI * Math.PI - 1e-6, z = 0;
  for (let i = 0; i < 80; i++) {
    z = (lo + hi) / 2;
    const { y, c, s } = yOf(z);
    const t = y < 0 ? -Infinity : ((y / c) ** 1.5 * s + A * Math.sqrt(y)) / Math.sqrt(mu);
    if (t < tof) lo = z; else hi = z;
  }
  const { y } = yOf(z);
  if (!(y > 0)) return null;
  const f = 1 - y / r1, g = A * Math.sqrt(y / mu), gd = 1 - y / r2;
  return { v1: { x: (r2v.x - f * r1v.x) / g, y: (r2v.y - f * r1v.y) / g }, v2: { x: (gd * r2v.x - r1v.x) / g, y: (gd * r2v.y - r1v.y) / g } };
}

/** The body's gravity and radius, when the server sent its mass. */
function bodyOf(entity) {
  const m = entity.views.MassVolumeView;
  return m && m.MassKg > 0 ? { mu: G * m.MassKg, radius: m.RadiusMetres } : null;
}

/** The plan: Hohmann figures, phase now and the wait, and the porkchop grid from `now`. */
export function plan(system, origin, target, now, parkingM) {
  const leg = legOf(system, origin, target);
  if (!leg || !(leg.mu > 0)) return null;
  const { a, b, mu } = leg;
  const r1 = Math.abs(a.conic.a), r2 = Math.abs(b.conic.a);
  const hm = hohmann(mu, r1, r2);
  const n1 = a.conic.meanMotion, n2 = b.conic.meanMotion;
  const outward = r2 > r1;
  const phaseNeeded = wrap(Math.PI - n2 * hm.time);
  const pa = rel(a, now), pb = rel(b, now);
  const phaseNow = wrap(Math.atan2(pb.y, pb.x) - Math.atan2(pa.y, pa.x));
  const synodic = n1 !== n2 ? TWO_PI / Math.abs(n1 - n2) : Infinity;
  let wait = n1 !== n2 ? (phaseNeeded - phaseNow) / (n2 - n1) : 0;
  if (Number.isFinite(synodic)) wait = ((wait % synodic) + synodic) % synodic;
  // The burns at each end: from a parking orbit when the server gave the body's mass, else v-infinity.
  const ba = a === origin ? bodyOf(origin) : null, bb = b === target ? bodyOf(target) : null;
  const burn = (vinf, body) => body ? oberth(vinf, body.mu, body.radius + parkingM) : vinf;
  const dep = burn(hm.dv1, ba), arr = burn(hm.dv2, bb);

  const span = Math.min(Number.isFinite(synodic) ? synodic * 1.2 : Infinity, TWO_PI / Math.min(n1, n2) * 1.5);
  const grid = [];
  let best = null;
  for (let i = 0; i < COLS; i++) {
    const t0 = now + span * 1000 * i / (COLS - 1);
    const r1v = rel(a, t0), va = vel(a, t0);
    for (let j = 0; j < ROWS; j++) {
      const tof = hm.time * (0.4 + 1.2 * j / (ROWS - 1));
      const t1 = t0 + tof * 1000;
      const r2v = rel(b, t1), vb = vel(b, t1);
      const sol = lambert(r1v, r2v, tof, mu);
      let cell = null;
      if (sol) {
        const v1 = len({ x: sol.v1.x - va.x, y: sol.v1.y - va.y }), v2 = len({ x: sol.v2.x - vb.x, y: sol.v2.y - vb.y });
        const d = burn(v1, ba), r = burn(v2, bb);
        cell = { i, j, t0, tof, dep: d, arr: r, total: d + r, r1v, v1v: sol.v1 };
        if (!best || cell.total < best.total) best = cell;
      }
      grid.push(cell);
    }
  }
  return { leg, r1, r2, hm, dep, arr, total: dep + arr, phaseNeeded, phaseNow, wait, synodic, outward, grid, best, span, parkingKnown: !!(ba || bb) };
}

// ---- Drawing ----

function colourOf(total, min, max) {
  const k = max > min ? (total - min) / (max - min) : 0;
  return RAMP[Math.max(0, Math.min(RAMP.length - 1, Math.round((1 - Math.sqrt(k)) * (RAMP.length - 1))))];
}

function drawPorkchop(canvas, p, pick) {
  const g = canvas.getContext('2d'), W = canvas.width, H = canvas.height;
  g.fillStyle = '#0a0e14'; g.fillRect(0, 0, W, H);
  const cells = p.grid.filter(Boolean), totals = cells.map(c => c.total).sort((x, y) => x - y);
  const min = totals[0], max = totals[Math.floor(totals.length * 0.9)] ?? min;
  const cw = W / COLS, ch = H / ROWS;
  for (const c of cells) {
    g.fillStyle = colourOf(Math.min(c.total, max), min, max);
    g.fillRect(c.i * cw + 1, H - (c.j + 1) * ch + 1, cw - 2, ch - 2);
  }
  for (const [c, colour] of [[p.best, '#ffffff'], [pick, '#ffb347']]) {
    if (!c) continue;
    g.strokeStyle = colour; g.lineWidth = 2;
    g.strokeRect(c.i * cw, H - (c.j + 1) * ch, cw, ch);
  }
  g.fillStyle = '#d8dee6'; g.font = '11px sans-serif';
  g.fillText('departure →', 4, H - 4);
  g.save(); g.translate(12, H - 70); g.rotate(-Math.PI / 2); g.fillText('flight time →', 0, 0); g.restore();
  return { min, max };
}

function drawTransfer(canvas, p, cell) {
  const g = canvas.getContext('2d'), W = canvas.width, H = canvas.height;
  g.fillStyle = '#0a0e14'; g.fillRect(0, 0, W, H);
  const { a, b, mu } = p.leg;
  const reach = Math.max(p.r1 * (1 + a.conic.e), p.r2 * (1 + b.conic.e)) * 1.08;
  const k = Math.min(W, H) / 2 / reach, cx = W / 2, cy = H / 2;
  const at = v => [cx + v.x * k, cy - v.y * k];
  const path = (points, colour, width = 1.5, dash = []) => {
    g.strokeStyle = colour; g.lineWidth = width; g.setLineDash(dash); g.beginPath();
    points.forEach((q, n) => { const [x, y] = at(q); if (n) g.lineTo(x, y); else g.moveTo(x, y); });
    g.stroke(); g.setLineDash([]);
  };
  const dot = (v, colour, r, label) => {
    const [x, y] = at(v);
    g.fillStyle = colour; g.beginPath(); g.arc(x, y, r, 0, TWO_PI); g.fill();
    if (label) { g.fillStyle = '#d8dee6'; g.font = '11px sans-serif'; g.fillText(label, x + r + 3, y - r - 2); }
  };
  path(samplePath(a.conic, cell.t0, 180), '#4d6b8a');
  path(samplePath(b.conic, cell.t0, 180), '#4d6b8a');
  dot({ x: 0, y: 0 }, '#ffd27a', 6, p.leg.parent?.name ?? '');
  // The transfer itself: fly the Lambert departure velocity under the parent's gravity.
  const pts = [cell.r1v];
  let r = { ...cell.r1v }, v = { ...cell.v1v };
  const steps = 240, dt = cell.tof / steps;
  const acc = q => { const d = len(q); return { x: -mu * q.x / d ** 3, y: -mu * q.y / d ** 3 }; };
  for (let n = 0; n < steps; n++) {
    const k1v = acc(r), k1r = v;
    const k2v = acc({ x: r.x + k1r.x * dt / 2, y: r.y + k1r.y * dt / 2 }), k2r = { x: v.x + k1v.x * dt / 2, y: v.y + k1v.y * dt / 2 };
    const k3v = acc({ x: r.x + k2r.x * dt / 2, y: r.y + k2r.y * dt / 2 }), k3r = { x: v.x + k2v.x * dt / 2, y: v.y + k2v.y * dt / 2 };
    const k4v = acc({ x: r.x + k3r.x * dt, y: r.y + k3r.y * dt }), k4r = { x: v.x + k3v.x * dt, y: v.y + k3v.y * dt };
    r = { x: r.x + dt / 6 * (k1r.x + 2 * k2r.x + 2 * k3r.x + k4r.x), y: r.y + dt / 6 * (k1r.y + 2 * k2r.y + 2 * k3r.y + k4r.y) };
    v = { x: v.x + dt / 6 * (k1v.x + 2 * k2v.x + 2 * k3v.x + k4v.x), y: v.y + dt / 6 * (k1v.y + 2 * k2v.y + 2 * k3v.y + k4v.y) };
    pts.push(r);
  }
  path(pts, '#ffb347', 2, [6, 4]);
  const t1 = cell.t0 + cell.tof * 1000;
  dot(rel(b, cell.t0), '#4d6b8a', 3);
  dot(cell.r1v, '#7ab8ff', 4, `${a.name} departs`);
  dot(rel(b, t1), '#9be29b', 4, `${b.name} on arrival`);
  // The phase angle at departure: from the origin's line round to the target's.
  const pa = Math.atan2(cell.r1v.y, cell.r1v.x), pb = rel(b, cell.t0), phase = wrap(Math.atan2(pb.y, pb.x) - pa);
  g.strokeStyle = '#d8dee6'; g.lineWidth = 1; g.beginPath(); g.arc(cx, cy, 28, -pa, -(pa + phase), true); g.stroke();
  g.fillStyle = '#d8dee6'; g.font = '11px sans-serif';
  g.fillText(`phase ${(phase * 180 / Math.PI).toFixed(1)}°`, 6, 14);
}

// ---- The window ----

export function install({ galaxy, currentSystem }) {
  const state = { origin: null, target: null, parkingKm: 300, pick: null, hover: '' };
  const win = floatingWindow('ax-window', 'Astrogation: Δv and transfers', body => {
    const system = galaxy.systems.get(currentSystem());
    if (!system) { render(body, 'none', () => h('p', { class: 'empty' }, 'No system shown.')); return; }
    const bodies = [...system.entities.values()].filter(e => e.conic && e.views.BodyView).sort((x, y) => Math.abs(x.conic.a) - Math.abs(y.conic.a));
    const origin = bodies.find(e => e.id === state.origin) ?? bodies[0];
    const target = bodies.find(e => e.id === state.target) ?? bodies.find(e => e !== origin && legOf(system, origin, e));
    const now = galaxy.shownTime(system);
    // Drawn again when the choice changes, or every game day while the clock runs.
    const key = JSON.stringify([system.id, origin?.id, target?.id, state.parkingKm, state.pick, Math.floor(now / 86400000), bodies.length]);
    render(body, key, () => windowBody(system, bodies, origin, target, now));
  });

  function windowBody(system, bodies, origin, target, now) {
    if (bodies.length < 2) return h('p', { class: 'empty' }, 'This system has too few known bodies to plan a transfer.');
    const choose = (which, label) => select({ 'data-key': `ax-${which}`, 'aria-label': label, value: String((which === 'origin' ? origin : target)?.id ?? ''),
      onchange: e => { state[which] = +e.target.value; state.pick = null; win.body.shownKey = null; } },
    bodies.map(e => h('option', { value: e.id }, e.name)));
    const controls = h('div', { class: 'b4-row ax-controls' },
      h('label', null, 'From ', choose('origin', 'From body')),
      h('label', null, 'To ', choose('target', 'To body')),
      h('label', null, 'Parking orbit, km ', h('input', { 'data-key': 'ax-park', type: 'number', min: 0, step: 50, value: String(state.parkingKm),
        onchange: e => { state.parkingKm = Math.max(0, +e.target.value || 0); win.body.shownKey = null; } })));
    const p = plan(system, origin, target, now, state.parkingKm * 1000);
    if (!p) return [controls, h('p', { class: 'warn' }, 'These two do not share a parent the browser can see: choose two bodies of one system.')];
    const pick = p.grid[(state.pick?.i ?? -1) * ROWS + (state.pick?.j ?? -1)] ?? p.best;
    const porkchop = h('canvas', { class: 'ax-porkchop', width: 360, height: 280, 'aria-label': 'Porkchop: total Δv by departure date and flight time' });
    const transfer = h('canvas', { class: 'ax-transfer', width: 320, height: 280, 'aria-label': 'The chosen transfer between the two orbits' });
    const hover = h('p', { class: 'dim ax-hover' }, 'Point at the porkchop for a transfer; click to choose it.');
    const cellAt = e => {
      const box = porkchop.getBoundingClientRect();
      const i = Math.floor((e.clientX - box.left) / box.width * COLS), j = ROWS - 1 - Math.floor((e.clientY - box.top) / box.height * ROWS);
      return i >= 0 && i < COLS && j >= 0 && j < ROWS ? p.grid[i * ROWS + j] : null;
    };
    porkchop.addEventListener('mousemove', e => {
      const c = cellAt(e);
      hover.textContent = c ? `Depart ${date(c.t0)}, ${duration(c.tof)} in flight: ${speed(c.dep)} + ${speed(c.arr)} = ${speed(c.total)}` : '';
    });
    porkchop.addEventListener('click', e => { const c = cellAt(e); if (c) { state.pick = { i: c.i, j: c.j }; win.body.shownKey = null; } });
    const scale = drawPorkchop(porkchop, p, pick);
    if (pick) drawTransfer(transfer, p, pick);
    const leg = p.leg.a === origin && p.leg.b === target ? '' : ` (by way of ${p.leg.a.name} and ${p.leg.b.name}, round ${p.leg.parent?.name ?? 'their parent'})`;
    const bestFive = p.grid.filter(Boolean).sort((x, y) => x.total - y.total).filter((c, n, all) => all.findIndex(o => Math.abs(o.t0 - c.t0) < p.span * 1000 / 12) === n).slice(0, 5);
    return [
      controls,
      h('p', { class: 'dim' }, `${origin.name} → ${target.name}${leg}. ${p.parkingKnown ? `Burns from and into a ${state.parkingKm} km parking orbit.` : 'Burns are the speed beyond each body (its mass is not known here).'}`),
      h('div', { class: 'ax-cols' },
        h('div', null, h('h3', null, 'Hohmann transfer'),
          h('table', { class: 'ax-dv' }, h('tbody', null,
            [['Departure burn', speed(p.dep)], ['Arrival burn', speed(p.arr)], ['Total Δv', speed(p.total)],
              ['Transit time', duration(p.hm.time)], ['Transfer orbit', `${distance(Math.min(p.r1, p.r2))} to ${distance(Math.max(p.r1, p.r2))}`],
              ['Phase angle needed', `${(p.phaseNeeded * 180 / Math.PI).toFixed(1)}°`], ['Phase angle now', `${(p.phaseNow * 180 / Math.PI).toFixed(1)}°`],
              ['Next window in', Number.isFinite(p.synodic) ? `${duration(p.wait)} (${date(now + p.wait * 1000)})` : 'never: the orbits keep step'],
              ['Windows recur every', Number.isFinite(p.synodic) ? duration(p.synodic) : '-']]
              .map(([k, v], n) => h('tr', { class: n === 2 ? 'ax-total' : null }, h('th', null, k), h('td', null, v))))),
          pick && [h('h3', null, pick === p.best ? 'Cheapest on the porkchop' : 'Chosen transfer'),
            h('table', { class: 'ax-dv' }, h('tbody', null,
              [['Depart', date(pick.t0)], ['Arrive', date(pick.t0 + pick.tof * 1000)], ['In flight', duration(pick.tof)],
                ['Departure burn', speed(pick.dep)], ['Arrival burn', speed(pick.arr)], ['Total Δv', speed(pick.total)]]
                .map(([k, v], n) => h('tr', { class: n === 5 ? 'ax-total' : null }, h('th', null, k), h('td', null, v)))))]),
        h('div', null, h('h3', null, 'Transfer'), transfer),
        h('div', null, h('h3', null, 'Porkchop: total Δv'), porkchop,
          h('div', { class: 'ax-legend' }, h('span', { class: 'ax-swatch ax-low' }), ` ${speed(scale.min)}`, h('span', { class: 'ax-swatch ax-high' }), ` ${speed(scale.max)} or more`,
            h('span', { class: 'ax-swatch ax-best' }), ' cheapest', h('span', { class: 'ax-swatch ax-pick' }), ' chosen'),
          hover)),
      h('h3', null, 'Best windows'),
      h('table', { class: 'ax-windows' }, h('thead', null, h('tr', null, ['Depart', 'In flight', 'Departure', 'Arrival', 'Total'].map(t => h('th', null, t)))),
        h('tbody', null, bestFive.map(c => h('tr', null, [date(c.t0), duration(c.tof), speed(c.dep), speed(c.arr), speed(c.total)].map(t => h('td', null, t)))))),
      h('p', { class: 'dim' }, 'Worked out on the page from the orbits the server sent, in the system’s plane. To fly one, give the ship a move or warp order.'),
    ];
  }

  toolButton('Δv planner', () => win.toggle());
}
