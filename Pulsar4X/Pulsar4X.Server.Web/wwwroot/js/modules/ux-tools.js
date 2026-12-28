// Tools across the page: the Ctrl+K command palette, the theme and text scale, the officer comms feed, and the distance
// ruler on the system map (the desktop's CommandPalette, display settings, CommsWindow and the map's ruler tool).

import { h, render } from '../dom.js';
import { AU, date, distance, duration, words } from '../format.js';
import { floatingWindow, toolButton } from '../modules/combat.js';

const LOOK = 'pulsar4x-look';
export const THEMES = [['dark', 'Dark'], ['midnight', 'Midnight'], ['contrast', 'High contrast']];
export const SCALES = ['90', '100', '110', '125'];
const BODIES = ['Star', 'Planet', 'Moon', 'DwarfPlanet'];

// ---- Theme and scale: attributes on <html>, which ux-tools.css reads ----

function readLook() {
  try { return { theme: 'dark', scale: '100', ...JSON.parse(localStorage.getItem(LOOK)) }; } catch { return { theme: 'dark', scale: '100' }; }
}

export function applyLook(look = readLook()) {
  document.documentElement.dataset.theme = look.theme;
  document.documentElement.dataset.scale = look.scale;
}

function setLook(change) {
  const look = { ...readLook(), ...change };
  localStorage.setItem(LOOK, JSON.stringify(look));
  applyLook(look);
}

/** The theme and text-size choices, for the settings window. */
export function lookSettings() {
  const look = readLook();
  return h('details', { 'data-key': 'look' }, h('summary', null, 'Theme and text size'),
    h('div', { class: 'b4-row' },
      h('label', null, 'Theme ', h('select', { 'data-key': 'theme', onchange: e => setLook({ theme: e.target.value }) },
        THEMES.map(([v, name]) => h('option', { value: v, selected: v === look.theme }, name)))),
      h('label', null, 'Text size ', h('select', { 'data-key': 'scale', onchange: e => setLook({ scale: e.target.value }) },
        SCALES.map(v => h('option', { value: v, selected: v === look.scale }, `${v}%`))))));
}

// ---- Fuzzy matching ----

/** How well the letters of `wanted` appear, in order, in `text`: higher is better, null when they do not. */
export function fuzzy(wanted, text) {
  const q = wanted.toLowerCase(), t = text.toLowerCase();
  if (!q) return 0;
  const at = t.indexOf(q);
  if (at >= 0) return 1000 - at * 2 - t.length * 0.1;
  let score = 0, i = 0, last = -1;
  for (const ch of q) {
    i = t.indexOf(ch, i);
    if (i < 0) return null;
    score += i === last + 1 ? 5 : 1;
    last = i++;
  }
  return score - t.length * 0.1;
}

/** Everything the palette can jump to. */
function entries(galaxy, ctx) {
  const all = [];
  for (const [tab, name] of [['fleets', 'Fleets'], ['colonies', 'Colonies'], ['ships', 'Ships'], ['people', 'People'], ['production', 'Production'],
    ['research', 'Research'], ['markets', 'Markets'], ['finance', 'Finance']])
    all.push({ text: name, kind: 'Tab', go: () => ctx.setTab(tab) });
  all.push({ text: 'Designers', kind: 'Window', go: ctx.openDesigners });
  all.push({ text: 'Officer comms', kind: 'Window', go: ctx.openComms });
  for (const b of document.getElementById('b4-tools')?.querySelectorAll('button') ?? [])
    all.push({ text: b.textContent, kind: 'Window', go: () => b.click() });
  for (const row of galaxy.units())
    all.push(row.type === 'fleet'
      ? { text: row.unit.Name, kind: 'Fleet', go: () => { ctx.actions.openUnit(row.unit.Id); ctx.actions.locate(row.unit.Id); } }
      : { text: row.unit.Name, kind: 'Ship', go: () => { ctx.actions.openUnit(row.unit.Id); ctx.actions.locate(row.unit.Id); } });
  for (const system of galaxy.systems.values()) {
    all.push({ text: system.name, kind: 'System', go: () => ctx.actions.showSystem(system.id) });
    for (const e of system.entities.values()) {
      if (e.views.ColonyView && e.relation === 'Owned') all.push({ text: e.name, kind: 'Colony', go: () => { ctx.actions.openColony(e.id); ctx.actions.showSystem(system.id, e.id); } });
      else if (BODIES.includes(e.kind)) all.push({ text: e.name, kind: words(e.kind), go: () => ctx.actions.showSystem(system.id, e.id) });
      else if (e.views.ContactView && e.relation !== 'Owned') all.push({ text: e.name, kind: 'Contact', go: () => ctx.actions.showSystem(system.id, e.id) });
    }
  }
  for (const c of galaxy.commanders ?? []) all.push({ text: c.Name, kind: c.RankName ? `Officer, ${c.RankName}` : 'Officer', go: () => ctx.setTab('people') });
  return all;
}

// ---- The system map's ruler ----

/** The fastest warp speed of the ship chosen on the map, or of our fastest ship in the system. */
function rulerSpeed(galaxy, map) {
  const system = map.system;
  if (!system) return null;
  const chosen = system.entities.get(map.selected);
  const mine = chosen?.relation === 'Owned' && chosen.views.WarpAbilityView ? [chosen]
    : [...system.entities.values()].filter(e => e.relation === 'Owned' && e.views.WarpAbilityView);
  let best = null;
  for (const e of mine) if (!best || e.views.WarpAbilityView.MaxSpeedMps > best.speed) best = { speed: e.views.WarpAbilityView.MaxSpeedMps, name: e.name };
  return best && best.speed > 0 ? best : null;
}

export function rulerText(metres, warp) {
  const parts = [`${distance(metres)}`, `${(metres / AU).toFixed(3)} AU`, `${Math.round(metres / 1000).toLocaleString()} km`];
  if (warp) parts.push(`${duration(metres / warp.speed)} at ${warp.name}'s warp`);
  return parts.join(' · ');
}

function installRuler(galaxy, map) {
  const readout = h('div', { id: 'ux-ruler-readout', role: 'status', hidden: true });
  document.getElementById('centre')?.append(readout);
  const ruler = { active: false, from: null, to: null, dragging: false };
  const button = h('button', { 'aria-pressed': 'false', title: 'Measure a distance: drag on the map, or click two points' }, 'Ruler');
  const toggle = () => {
    ruler.active = !ruler.active;
    ruler.from = ruler.to = null;
    button.classList.toggle('ux-on', ruler.active);
    button.setAttribute('aria-pressed', String(ruler.active));
    readout.hidden = !ruler.active;
    readout.textContent = 'Drag, or click two points, to measure.';
  };
  button.onclick = toggle;
  document.getElementById('b4-tools')?.append(button);
  const show = () => {
    if (!ruler.from || !ruler.to) return;
    readout.textContent = rulerText(Math.hypot(ruler.to.x - ruler.from.x, ruler.to.y - ruler.from.y), rulerSpeed(galaxy, map));
  };
  // The hooks map.js calls first; each says whether it took the pointer.
  map.overlay = {
    down(x, y) {
      if (!ruler.active) return false;
      const p = map.toWorld(x, y);
      if (ruler.from && !ruler.dragging && ruler.to == null) { ruler.to = p; show(); return true; }
      ruler.from = p; ruler.to = null; ruler.dragging = true;
      return true;
    },
    move(x, y) {
      if (!ruler.active || !ruler.dragging) return false;
      ruler.to = map.toWorld(x, y); show();
      return true;
    },
    up(x, y) {
      if (!ruler.active || !ruler.dragging) return false;
      ruler.dragging = false;
      const p = map.toWorld(x, y), start = map.toScreen(ruler.from);
      // A click, not a drag: the next click sets the far end.
      if (Math.hypot(x - start.x, y - start.y) < 5) ruler.to = null; else { ruler.to = p; show(); }
      return true;
    },
    draw(ctx) {
      if (!ruler.active || !ruler.from) return;
      const a = map.toScreen(ruler.from), b = ruler.to ? map.toScreen(ruler.to) : map.hover ?? a;
      ctx.strokeStyle = '#ffd866'; ctx.lineWidth = 1.5; ctx.setLineDash([6, 4]);
      ctx.beginPath(); ctx.moveTo(a.x, a.y); ctx.lineTo(b.x, b.y); ctx.stroke(); ctx.setLineDash([]);
      for (const p of [a, b]) { ctx.beginPath(); ctx.arc(p.x, p.y, 3, 0, 2 * Math.PI); ctx.stroke(); }
      if (!ruler.to && map.hover) {
        const there = map.toWorld(map.hover.x, map.hover.y);
        readout.textContent = rulerText(Math.hypot(there.x - ruler.from.x, there.y - ruler.from.y), rulerSpeed(galaxy, map));
      }
    },
  };
  addEventListener('keydown', e => { if (e.key === 'Escape' && ruler.active) toggle(); });
}

// ---- Install ----

/** ctx: { galaxy, actions, map, setTab, openDesigners, send, factionId } */
export function install(ctx) {
  const { galaxy, actions, send, factionId } = ctx;
  applyLook();

  // Officer comms.
  const comms = { category: '', search: '', unread: false };
  const commsWin = floatingWindow('ux-comms', 'Officer comms', body => {
    const all = (galaxy.comms?.Messages ?? []).filter(m => !m.Dismissed).slice().reverse();
    const categories = [...new Set(all.map(m => String(m.Category)))].sort();
    const wanted = comms.search.toLowerCase();
    const shown = all.filter(m => (!comms.category || String(m.Category) === comms.category) && (!comms.unread || !m.Read)
      && (!wanted || `${m.Title} ${m.Body} ${m.SpeakerName}`.toLowerCase().includes(wanted)));
    render(body, JSON.stringify([comms, shown.map(m => [m.Id, m.Read]), categories]), () => [
      h('div', { class: 'b4-row' },
        h('select', { 'data-key': 'ccat', 'aria-label': 'Category', onchange: e => { comms.category = e.target.value; } },
          h('option', { value: '' }, 'All categories'), categories.map(c => h('option', { value: c, selected: c === comms.category }, words(c)))),
        h('input', { type: 'search', 'data-key': 'csearch', placeholder: 'Search', value: comms.search, oninput: e => { comms.search = e.target.value; } }),
        h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: comms.unread, onchange: e => { comms.unread = e.target.checked; } }), ' Unread only')),
      shown.length ? h('ul', { class: 'ux-comms' }, shown.map(m => h('li', null,
        h('div', { class: 'b4-row' }, h('strong', { class: m.Read ? null : 'ux-unread' }, m.Title), m.NeedsYou ? h('span', { class: 'ux-needs' }, 'needs you') : null,
          h('span', { class: 'dim' }, ` ${words(String(m.Category))}, ${m.SpeakerName}${m.SpeakerTitle ? `, ${m.SpeakerTitle}` : ''}, ${date(Date.parse(m.PostedOn))}`)),
        h('p', null, m.Body), m.ActionHint ? h('p', { class: 'dim' }, m.ActionHint) : null,
        h('div', { class: 'b4-row' },
          m.FocusEntityId != null ? h('button', { class: 'link', onclick: () => actions.goTo(m.FocusSystemId, m.FocusEntityId) }, `Show ${m.FocusName ?? ''}`) : null,
          !m.Read ? h('button', { onclick: () => send([{ $type: 'MarkCommsReadCommand', TargetEntityId: factionId(), MessageId: m.Id }], 'Marked read.') }, 'Mark read') : null,
          h('button', { onclick: () => send([{ $type: 'DismissCommsCommand', TargetEntityId: factionId(), MessageId: m.Id }], 'Acknowledged.') }, 'Acknowledge')))))
        : h('p', { class: 'empty' }, 'No messages match.'),
    ]);
  });
  const openComms = () => commsWin.open();

  // The command palette.
  const input = h('input', { type: 'search', placeholder: 'Jump to a ship, fleet, colony, system, body, officer or window…', 'aria-label': 'Search', autocomplete: 'off' });
  const list = h('ul', { class: 'ux-results', role: 'listbox' });
  const palette = h('div', { id: 'ux-palette', role: 'dialog', 'aria-label': 'Command palette', hidden: true,
    onclick: e => { if (e.target === palette) close(); } },
  h('div', { class: 'ux-palette-box' }, input, list, h('p', { class: 'ux-hint' }, '↑ ↓ to choose, Enter to go, Esc to close')));
  document.body.append(palette);
  let found = [], at = 0;
  const all = { ...ctx, openComms };
  const refresh = () => {
    const q = input.value.trim();
    found = entries(galaxy, all).map(e => ({ ...e, score: fuzzy(q, `${e.text} ${q ? '' : e.kind}`) })).filter(e => e.score != null)
      .sort((a, b) => b.score - a.score).slice(0, 40);
    at = Math.min(at, Math.max(0, found.length - 1));
    list.replaceChildren(...found.map((e, i) => h('li', { role: 'option', 'aria-selected': String(i === at), onclick: () => go(i) },
      h('span', null, e.text), h('span', { class: 'ux-kind' }, e.kind))));
    list.children[at]?.scrollIntoView({ block: 'nearest' });
  };
  const close = () => { palette.hidden = true; };
  const go = i => { const e = found[i]; close(); e?.go(); };
  const open = () => { palette.hidden = false; input.value = ''; at = 0; refresh(); input.focus(); };
  input.oninput = () => { at = 0; refresh(); };
  input.onkeydown = e => {
    if (e.key === 'ArrowDown') { at = Math.min(found.length - 1, at + 1); refresh(); e.preventDefault(); }
    else if (e.key === 'ArrowUp') { at = Math.max(0, at - 1); refresh(); e.preventDefault(); }
    else if (e.key === 'Enter') { go(at); e.preventDefault(); }
    else if (e.key === 'Escape') { close(); e.stopPropagation(); }
  };
  addEventListener('keydown', e => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k' && !document.getElementById('game').hidden) { e.preventDefault(); if (palette.hidden) open(); else close(); }
  });

  // Header buttons, before Design and Leave.
  const designs = document.getElementById('designers-open');
  designs?.before(h('button', { class: 'ux-head-button', title: 'Search everything (Ctrl+K)', onclick: open }, 'Search ⌘K'),
    h('button', { class: 'ux-head-button', onclick: () => commsWin.toggle() }, 'Comms'));
  toolButton('Comms', () => commsWin.toggle());

  installRuler(galaxy, ctx.map);
}
