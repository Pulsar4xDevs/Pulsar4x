// The colony's surface layout on a canvas (the desktop ColonyLayoutWindow's top-down view) and its passenger ledger (the desktop
// MigrationDisplay). The layout comes from the engine's ColonyLayoutView: one lot per installation design, a grid of cells in metres,
// centred on the origin with +Y north. Without one, the installations are set out on a plain grid by kind.

import { bar, facts, h, table } from '../dom.js';
import { count, num, short } from '../format.js';

const COLOURS = ['#5fd7ff', '#7ee787', '#ffb454', '#d2a8ff', '#ff8080', '#79c0ff', '#e3b341', '#56d4bc'];
const W = 480;
const picked = { colony: null, lot: null };

function colourOf(kind) {
  let n = 0;
  for (const c of kind ?? '') n = (n * 31 + c.charCodeAt(0)) >>> 0;
  return COLOURS[n % COLOURS.length];
}

/** Lots in metres: the engine's layout, or the installation groups set out in rows when the colony has none. */
export function lotsOf(v) {
  const layout = v.ColonyLayoutView;
  if (layout?.Lots?.length)
    return { length: num(layout.LengthM), width: num(layout.WidthM), lots: layout.Lots.map(l => ({ ...l, cells: l.Cells ?? [] })) };
  const groups = v.InstallationsView?.Installations ?? [];
  if (!groups.length) return null;
  const side = Math.ceil(Math.sqrt(groups.length)), cell = 40, gap = 10;
  const length = side * (cell + gap) + gap, width = Math.ceil(groups.length / side) * (cell + gap) + gap;
  return {
    length, width,
    lots: groups.map((g, i) => {
      const minX = -length / 2 + gap + (i % side) * (cell + gap), minY = width / 2 - gap - cell - Math.floor(i / side) * (cell + gap);
      return { Name: g.Name, TemplateName: g.TemplateName, Kind: g.TemplateName, Count: g.Count, OperationalCount: g.OperationalCount,
        MinX: minX, MinY: minY, LengthM: cell, WidthM: cell, cells: [], PadLimit_kg: g.PadLimit_kg, SlipLimit_kg: g.SlipLimit_kg };
    }),
  };
}

/** What one lot draws from and gives to the grid, by the power view's rows of the same name. */
function powerOf(lot, p) {
  const draw = (p?.Consumers ?? []).filter(c => c.Name === lot.Name).reduce((n, c) => n + num(c.Draw_kW), 0);
  const make = (p?.Plants ?? []).filter(c => c.Name === lot.Name).reduce((n, c) => n + num(c.ActualOutput_kW ?? c.Output_kW), 0);
  return { draw, make };
}

function describe(lot, p) {
  const { draw, make } = powerOf(lot, p), off = num(lot.Count) - num(lot.OperationalCount);
  return [
    `${lot.Name}: ${count(lot.OperationalCount)} of ${count(lot.Count)} working`,
    lot.Kind && `kind ${lot.Kind}`,
    num(lot.LengthM) > 0 && `${short(num(lot.LengthM))} × ${short(num(lot.WidthM))} m`,
    num(lot.HeightM) > 0 && `${short(num(lot.HeightM))} m high`,
    draw > 0 && `draws ${short(draw)} kW`,
    make > 0 && `makes ${short(make)} kW`,
    num(lot.PadLimit_kg) > 0 && `pads lift ${short(num(lot.PadLimit_kg) / 1000)} t`,
    off > 0 && `${count(off)} idle`,
  ].filter(Boolean).join(' · ');
}

/** The Layout section: the canvas, a key of kinds and a line naming the lot under the pointer or the one clicked. */
export function colonyLayout(colonyId, v) {
  const plan = lotsOf(v);
  if (!plan) return null;
  if (picked.colony !== colonyId) { picked.colony = colonyId; picked.lot = null; }
  const height = Math.round(Math.min(320, Math.max(140, W * plan.width / Math.max(1, plan.length))));
  const scale = Math.min((W - 16) / Math.max(1, plan.length), (height - 16) / Math.max(1, plan.width));
  const ox = W / 2, oy = height / 2;
  const box = l => ({ x: ox + num(l.MinX) * scale, y: oy - (num(l.MinY) + num(l.WidthM)) * scale, w: num(l.LengthM) * scale, h: num(l.WidthM) * scale });
  const canvas = h('canvas', { class: 'ev-layout', width: W, height, tabindex: 0, 'aria-label': 'Colony layout: installations on the surface, seen from above' });
  const tip = h('p', { class: 'ev-tip dim', 'aria-live': 'polite' }, picked.lot != null && plan.lots[picked.lot] ? describe(plan.lots[picked.lot], v.ColonyPowerView) : 'Point at or click an installation.');
  const g = canvas.getContext('2d');

  const draw = hover => {
    if (!g) return;
    g.clearRect(0, 0, W, height);
    g.fillStyle = '#101a24';
    g.fillRect(0, 0, W, height);
    g.strokeStyle = '#1c2a38';
    g.lineWidth = 1;
    const step = Math.max(8, 10 * scale);   // a 10 m survey grid
    for (let x = ox % step; x < W; x += step) { g.beginPath(); g.moveTo(x, 0); g.lineTo(x, height); g.stroke(); }
    for (let y = oy % step; y < height; y += step) { g.beginPath(); g.moveTo(0, y); g.lineTo(W, y); g.stroke(); }
    plan.lots.forEach((l, i) => {
      const b = box(l), colour = colourOf(l.Kind), working = num(l.Count) > 0 ? num(l.OperationalCount) / num(l.Count) : 1;
      g.globalAlpha = 0.25 + 0.45 * working;
      g.fillStyle = colour;
      g.fillRect(b.x, b.y, b.w, b.h);
      g.globalAlpha = 1;
      for (const c of l.cells) {
        const cx = ox + num(c.CentreX) * scale, cy = oy - num(c.CentreY) * scale;
        g.fillStyle = colour;
        g.fillRect(cx - num(l.CellLengthM) * scale / 2 + 1, cy - num(l.CellWidthM) * scale / 2 + 1, Math.max(1, num(l.CellLengthM) * scale - 2), Math.max(1, num(l.CellWidthM) * scale - 2));
      }
      g.strokeStyle = i === picked.lot ? '#ffffff' : i === hover ? '#dbe5ef' : colour;
      g.lineWidth = i === picked.lot || i === hover ? 2 : 1;
      g.strokeRect(b.x, b.y, b.w, b.h);
      if (b.w > 40 && b.h > 14) {
        g.fillStyle = '#dbe5ef';
        g.font = '10px sans-serif';
        g.fillText(`${l.Name.slice(0, Math.floor(b.w / 6))} ×${num(l.Count)}`, b.x + 3, b.y + 11, b.w - 6);
      }
    });
  };
  const at = e => {
    const r = canvas.getBoundingClientRect(), x = (e.clientX - r.left) * W / Math.max(1, r.width), y = (e.clientY - r.top) * height / Math.max(1, r.height);
    for (let i = plan.lots.length - 1; i >= 0; i--) { const b = box(plan.lots[i]); if (x >= b.x && x <= b.x + b.w && y >= b.y && y <= b.y + b.h) return i; }
    return null;
  };
  canvas.addEventListener('mousemove', e => {
    const i = at(e);
    draw(i);
    tip.textContent = i != null ? describe(plan.lots[i], v.ColonyPowerView) : picked.lot != null ? describe(plan.lots[picked.lot], v.ColonyPowerView) : 'Point at or click an installation.';
  });
  canvas.addEventListener('mouseleave', () => draw(null));
  canvas.addEventListener('click', e => {
    const i = at(e);
    picked.lot = i === picked.lot ? null : i;
    draw(null);
    tip.textContent = picked.lot != null ? describe(plan.lots[picked.lot], v.ColonyPowerView) : 'Point at or click an installation.';
  });
  draw(null);

  const kinds = [...new Set(plan.lots.map(l => l.Kind ?? ''))];
  const idle = plan.lots.reduce((n, l) => n + num(l.Count) - num(l.OperationalCount), 0);
  return h('details', { 'data-key': 'cd-layout', class: 'ce-section' },
    h('summary', null, `Layout · ${plan.lots.length} lots${v.ColonyLayoutView ? ` · ${short(plan.length)} × ${short(plan.width)} m` : ''}`),
    canvas, tip,
    h('p', { class: 'ev-kinds' }, kinds.map(k => h('span', { class: `ev-kind ev-kc-${COLOURS.indexOf(colourOf(k))}` }, k || 'other'))),
    idle > 0 && h('p', { class: 'warn' }, `${count(idle)} installations idle (dim on the map).`),
    !v.ColonyLayoutView && h('p', { class: 'dim' }, 'Set out by kind: the engine has no surface layout for this colony.'));
}

/** The Migration card: who waits to leave, who we take in, the pull and the jobs that drive it, and the workforce balance. */
export function migrationCard(v) {
  const m = v.MigrationView, w = v.WorkforceView, n = v.ColonyNeedsView;
  if (!m && !w) return null;
  const working = w ? num(w.Employed) + num(w.Commuters) : 0, required = w ? num(w.Required) : 0;
  const balance = working - required;
  return h('details', { 'data-key': 'cd-migration', class: 'ce-section ev-migration' },
    h('summary', null, m ? `Migration · ${count(m.Waiting)} leaving, ${count(m.Accepting)} welcome` : 'Migration · workforce'),
    m && facts([
      ['Outgoing (waiting to leave)', count(m.Waiting)],
      ['Incoming (we accept)', count(m.Accepting)],
      ['Open jobs', count(m.OpenJobs)],
      ['Pull (wages and luxuries)', short(num(m.Pull))],
      ['Status', m.Status],
    ]),
    h('h5', null, 'What draws people'),
    facts([
      ['Wage level', w && `${num(w.WageLevel).toFixed(1)}×`],
      ['Satisfaction', n?.Satisfaction != null && `${Math.round(num(n.Satisfaction))}%`],
      ['Food and water', n?.ShortageState],
      ['Unemployed', w?.Unemployed != null && count(w.Unemployed)],
    ]),
    w && h('div', null, h('h5', null, 'Workforce balance'),
      bar(required > 0 ? working / required : 1, `${count(working)} at work of ${count(required)} needed`),
      h('p', { class: balance < 0 ? 'warn' : 'dim' }, balance < 0 ? `${count(-balance)} short: open jobs pull migrants in.` : `${count(balance)} spare workers.`)),
    (m?.Routes ?? []).length > 0 && table(['To', 'Who', 'Pushed out', 'Want to go', 'Ships'],
      m.Routes.map(r => [r.DestinationName, r.Species, count(r.Pushed), count(r.Voluntary), count(r.Ships)])));
}
