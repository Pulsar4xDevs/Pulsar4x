// The Research panel's Graph view: the tech tree as nodes and prerequisite edges on a pan/zoom SVG, like the desktop
// TechTreeGraph. A tech's column is its depth below the techs that open it; within a column the techs are grouped by category.
// Pan and zoom live here, outside the redraw, and are applied as an SVG transform attribute (no inline styles).

import { h } from '../dom.js';
import { num } from '../format.js';

const NS = 'http://www.w3.org/2000/svg';
const NODE_W = 170, NODE_H = 38, COL_W = 230, ROW_H = 50, PAD = 20;
const view = { x: 0, y: 0, k: 1 };
const hidden = new Set();   // category ids switched off by the chips

/** An SVG element; children may be nested arrays, null or false. */
function s(tag, attributes, ...children) {
  const element = document.createElementNS(NS, tag);
  for (const [name, value] of Object.entries(attributes ?? {})) {
    if (value == null || value === false) continue;
    if (name.startsWith('on')) element.addEventListener(name.slice(2), value);
    else element.setAttribute(name, String(value));
  }
  element.append(...children.flat(Infinity).filter(c => c != null && c !== false));
  return element;
}

/** Each tech's depth: 0 for a tech nothing opens, else one more than the deepest tech that opens it. */
function depths(tree, parents) {
  const depth = new Map(), busy = new Set();
  const of = id => {
    if (depth.has(id)) return depth.get(id);
    if (busy.has(id)) return 0;   // a cycle in the data: cut it here
    busy.add(id);
    const d = Math.max(-1, ...(parents.get(id) ?? []).map(of)) + 1;
    busy.delete(id);
    depth.set(id, d);
    return d;
  };
  for (const e of tree) of(e.Id);
  return depth;
}

/** Node positions by column (depth) and row (category, then name). */
export function layout(tree) {
  const ids = new Set(tree.map(e => e.Id)), parents = new Map(), edges = [];
  for (const e of tree)
    for (const o of e.Opens ?? []) {
      if (!ids.has(o.Id) || o.Id === e.Id) continue;
      if (!parents.has(o.Id)) parents.set(o.Id, []);
      if (!parents.get(o.Id).includes(e.Id)) { parents.get(o.Id).push(e.Id); edges.push({ from: e.Id, to: o.Id, level: o.Level }); }
    }
  const depth = depths(tree, parents), columns = new Map();
  for (const e of tree) {
    const d = depth.get(e.Id);
    if (!columns.has(d)) columns.set(d, []);
    columns.get(d).push(e);
  }
  const at = new Map();
  for (const [d, list] of columns) {
    list.sort((a, b) => (a.CategoryName ?? '').localeCompare(b.CategoryName ?? '') || a.Name.localeCompare(b.Name));
    list.forEach((e, i) => at.set(e.Id, { x: PAD + d * COL_W, y: PAD + i * ROW_H }));
  }
  const width = PAD * 2 + Math.max(0, ...depth.values()) * COL_W + NODE_W;
  const height = PAD * 2 + Math.max(1, ...[...columns.values()].map(c => c.length)) * ROW_H;
  return { at, edges, width, height };
}

function applyView(group) {
  group.setAttribute('transform', `translate(${view.x.toFixed(1)} ${view.y.toFixed(1)}) scale(${view.k.toFixed(3)})`);
}

function zoom(group, factor, cx = 0, cy = 0) {
  const k = Math.min(3, Math.max(0.2, view.k * factor));
  view.x = cx - (cx - view.x) * (k / view.k);
  view.y = cy - (cy - view.y) * (k / view.k);
  view.k = k;
  applyView(group);
}

const short = (text, n) => text.length > n ? `${text.slice(0, n - 1)}…` : text;

/**
 * The graph. `stateOf(entry)` is the research panel's state (done, progress, queued, open, locked), `techs` the live techs by
 * id (cost, progress), `chosen` the chosen tech id and `choose(id)` picks one (the panel shows its card under the graph).
 */
export function techGraph({ tree, techs, categories, stateOf, chosen, choose, redraw }) {
  const catIndex = new Map(categories.map((c, i) => [c.Id, i % 8]));
  const shown = tree.filter(e => !hidden.has(e.CategoryId));
  const { at, edges, width, height } = layout(shown);
  const near = new Set(chosen ? [chosen, ...edges.filter(e => e.from === chosen || e.to === chosen).flatMap(e => [e.from, e.to])] : []);

  const group = s('g', { class: 'ev-world' });
  applyView(group);
  group.append(
    edges.map(e => {
      const a = at.get(e.from), b = at.get(e.to);
      const x1 = a.x + NODE_W, y1 = a.y + NODE_H / 2, x2 = b.x, y2 = b.y + NODE_H / 2, mid = (x1 + x2) / 2;
      const lit = chosen && (e.from === chosen || e.to === chosen);
      return s('path', { class: `ev-edge${lit ? ' ev-lit' : ''}`, d: `M${x1} ${y1} C${mid} ${y1} ${mid} ${y2} ${x2} ${y2}`, 'marker-end': 'url(#ev-arrow)' },
        s('title', null, `Level ${e.level} opens this`));
    }),
    shown.map(e => {
      const p = at.get(e.Id), st = stateOf(e), tech = techs.get(e.Id);
      const fraction = tech ? Math.min(1, num(tech.ResearchProgress) / Math.max(1, num(tech.ResearchCost))) : 0;
      return s('g', { class: `ev-node ev-${st}${e.Id === chosen ? ' ev-chosen' : ''}${chosen && !near.has(e.Id) ? ' ev-faded' : ''}`,
        transform: `translate(${p.x} ${p.y})`, 'data-tech': e.Id, tabindex: 0, role: 'button', 'aria-label': `${e.Name}, ${st}` },
      s('title', null, `${e.Name} (${e.CategoryName ?? ''}) ${num(e.Level)}/${num(e.MaxLevel)}`),
      s('rect', { class: 'ev-box', width: NODE_W, height: NODE_H, rx: 4 }),
      s('rect', { class: `ev-stripe ev-cat-${catIndex.get(e.CategoryId) ?? 0}`, width: 5, height: NODE_H, rx: 2 }),
      s('text', { class: 'ev-name', x: 11, y: 15 }, short(e.Name, 24)),
      s('text', { class: 'ev-sub', x: 11, y: 29 }, `${num(e.Level)}/${num(e.MaxLevel)} · ${short(e.CategoryName ?? '', 16)}`),
      (st === 'progress' || st === 'queued') && fraction > 0 && [
        s('rect', { class: 'ev-track', x: 11, y: NODE_H - 5, width: NODE_W - 18, height: 3 }),
        s('rect', { class: 'ev-fill', x: 11, y: NODE_H - 5, width: ((NODE_W - 18) * fraction).toFixed(1), height: 3 })]);
    }));

  const svg = s('svg', { class: 'ev-graph', viewBox: `0 0 ${Math.max(600, width)} ${Math.min(Math.max(300, height), 900)}`, 'aria-label': 'Tech tree graph' },
    s('defs', null, s('marker', { id: 'ev-arrow', viewBox: '0 0 8 8', refX: 8, refY: 4, markerWidth: 6, markerHeight: 6, orient: 'auto' },
      s('path', { class: 'ev-arrowhead', d: 'M0 0 L8 4 L0 8 z' }))),
    s('rect', { class: 'ev-backdrop', x: -1e5, y: -1e5, width: 2e5, height: 2e5 }),
    group);

  // Drag to pan, wheel to zoom about the pointer; a press that hardly moves is a click on the node under it.
  let drag = null;
  const toSvg = e => {
    const m = svg.getScreenCTM();
    return m ? new DOMPoint(e.clientX, e.clientY).matrixTransform(m.inverse()) : { x: 0, y: 0 };
  };
  svg.addEventListener('pointerdown', e => { const p = toSvg(e); drag = { x: p.x, y: p.y, vx: view.x, vy: view.y, moved: false }; svg.setPointerCapture?.(e.pointerId); });
  svg.addEventListener('pointermove', e => {
    if (!drag) return;
    const p = toSvg(e);
    if (Math.abs(p.x - drag.x) + Math.abs(p.y - drag.y) > 4) drag.moved = true;
    if (drag.moved) { view.x = drag.vx + p.x - drag.x; view.y = drag.vy + p.y - drag.y; applyView(group); }
  });
  svg.addEventListener('pointerup', e => {
    const was = drag;
    drag = null;
    if (was && !was.moved) {
      const node = document.elementsFromPoint?.(e.clientX, e.clientY).find(n => n.closest?.('[data-tech]'))?.closest('[data-tech]');
      if (node) choose(node.getAttribute('data-tech') === chosen ? null : node.getAttribute('data-tech'));
    }
  });
  svg.addEventListener('pointercancel', () => { drag = null; });
  svg.addEventListener('wheel', e => { e.preventDefault(); const p = toSvg(e); zoom(group, e.deltaY < 0 ? 1.15 : 1 / 1.15, p.x, p.y); }, { passive: false });
  svg.addEventListener('keydown', e => {
    const id = e.target.getAttribute?.('data-tech');
    if (id && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); choose(id === chosen ? null : id); }
  });

  const counts = new Map();
  for (const e of tree) counts.set(e.CategoryId, (counts.get(e.CategoryId) ?? 0) + 1);
  return h('div', { class: 'ev-graphbox' },
    h('div', { class: 'ev-chips', role: 'group', 'aria-label': 'Categories shown' },
      categories.filter(c => counts.has(c.Id)).map(c => h('button', {
        class: `ev-chip ev-cat-${catIndex.get(c.Id)}${hidden.has(c.Id) ? ' ev-off' : ''}`, 'aria-pressed': String(!hidden.has(c.Id)), 'data-key': `chip-${c.Id}`,
        onclick: () => { if (hidden.has(c.Id)) hidden.delete(c.Id); else hidden.add(c.Id); redraw(); } }, `${c.Name} ${counts.get(c.Id)}`)),
      hidden.size > 0 && h('button', { class: 'link', onclick: () => { hidden.clear(); redraw(); } }, 'Show all')),
    h('div', { class: 'ce-buttons' },
      h('button', { title: 'Zoom in', onclick: () => zoom(group, 1.25) }, '+'),
      h('button', { title: 'Zoom out', onclick: () => zoom(group, 0.8) }, '−'),
      h('button', { 'data-key': 'graph-reset', onclick: () => { view.x = 0; view.y = 0; view.k = 1; applyView(group); } }, 'Reset view'),
      h('span', { class: 'ev-legend' }, ['done', 'progress', 'queued', 'open', 'locked'].map(k => h('span', { class: `ev-key ev-${k}` }, k === 'open' ? 'available' : k === 'progress' ? 'in progress' : k)))),
    shown.length ? svg : h('p', { class: 'dim' }, 'No techs in the chosen categories.'));
}
