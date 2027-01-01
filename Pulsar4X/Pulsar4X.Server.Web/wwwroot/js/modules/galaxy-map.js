// The galaxy map, the system navigator with survey progress, and the log filters and view preferences
// (GalaxyWindow, SystemWindow, Navigator, GeoSurveyDisplay, SurveyProgressTree, GameLogWindow, LogFilter, SystemViewPreferences).

import { h, render } from '../dom.js';
import { date, duration, words } from '../format.js';
import { floatingWindow, isCombatLine, toolButton } from '../modules/combat.js';
import { lookSettings } from '../modules/ux-tools.js';
import { createGalaxy3D } from './galaxy-map-3d.js';

const LIGHT_YEAR = 9.4607e15;   // metres

const PREFS = 'pulsar4x-view';
const NATURAL = ['Star', 'Planet', 'Moon', 'DwarfPlanet', 'Asteroid', 'Comet'];

/** What each known system holds that the galaxy map shows, and where its jump points lead. */
export function systemSummary(galaxy) {
  const out = new Map();
  for (const system of galaxy.systems.values()) {
    const s = { id: system.id, name: system.name, colonies: 0, ships: 0, foreign: 0, links: [], unexplored: 0 };
    for (const e of system.entities.values()) {
      if (e.views.ColonyView && e.relation === 'Owned') s.colonies++;
      else if (e.kind === 'Ship' && e.relation === 'Owned') s.ships++;
      else if (e.relation !== 'Owned' && e.onMap && !NATURAL.includes(e.kind) && (e.views.ContactView || e.views.ColonyView)) s.foreign++;
      const jump = e.views.JumpPointView;
      if (jump) { if (jump.DestinationSystemId) s.links.push(jump.DestinationSystemId); else s.unexplored++; }
    }
    out.set(system.id, s);
  }
  return out;
}

/**
 * Where each system is drawn: its place in the galaxy, light years scaled to the map, when the server sends places and they are
 * not all zero; else rings by jumps (layout). Says which it used.
 */
export function placeSystems(galaxy, summary, home) {
  const known = [...summary.keys()].map(id => [id, galaxy.systems.get(id)?.at]).filter(([, p]) => p);
  if (!known.length || known.every(([, p]) => p.x === 0 && p.y === 0)) return { place: layout(summary, home), real: false };
  const far = Math.max(...known.map(([, p]) => Math.hypot(p.x, p.y))) || 1;
  const k = 200 / far, place = new Map(), fallback = layout(summary, home);
  for (const id of summary.keys()) { const p = galaxy.systems.get(id)?.at; place.set(id, p ? { x: p.x * k, y: -p.y * k } : fallback.get(id)); }
  return { place, real: true };
}

/** Fewest jumps from one system to another over the known links, or null when they are not linked. */
export function jumpsBetween(summary, from, to) {
  const depth = new Map([[from, 0]]), queue = [from];
  while (queue.length) {
    const id = queue.shift();
    if (id === to) return depth.get(id);
    for (const next of summary.get(id)?.links ?? []) if (!depth.has(next)) { depth.set(next, depth.get(id) + 1); queue.push(next); }
  }
  return null;
}

/** Rings out from the home system by jumps; systems not linked to it on an outer ring of their own. */
export function layout(summary, home) {
  const depth = new Map(), queue = [];
  if (summary.has(home)) { depth.set(home, 0); queue.push(home); }
  while (queue.length) {
    const id = queue.shift();
    for (const next of summary.get(id).links) if (summary.has(next) && !depth.has(next)) { depth.set(next, depth.get(id) + 1); queue.push(next); }
  }
  const far = Math.max(0, ...depth.values()) + 1;
  for (const id of summary.keys()) if (!depth.has(id)) depth.set(id, far);
  const rings = new Map();
  for (const [id, d] of depth) { if (!rings.has(d)) rings.set(d, []); rings.get(d).push(id); }
  const place = new Map();
  for (const [d, ids] of rings) {
    ids.sort((a, b) => summary.get(a).name.localeCompare(summary.get(b).name));
    ids.forEach((id, i) => {
      const angle = (2 * Math.PI * i) / ids.length + d * 0.6;
      place.set(id, d === 0 ? { x: 0, y: 0 } : { x: Math.cos(angle) * d * 120, y: Math.sin(angle) * d * 120 });
    });
  }
  return place;
}

export function install({ galaxy, send, actions, factionId, currentSystem, map }) {
  const prefs = { minor: false, combatOnly: false, ...(() => { try { return JSON.parse(localStorage.getItem(PREFS)) ?? {}; } catch { return {}; } })() };
  const savePrefs = () => localStorage.setItem(PREFS, JSON.stringify(prefs));
  const applyPrefs = () => {
    map.showMinor = !!prefs.minor;
    const box = document.getElementById('minor');
    if (box) box.checked = !!prefs.minor;
  };
  applyPrefs();
  document.getElementById('minor')?.addEventListener('change', e => { prefs.minor = e.target.checked; savePrefs(); });

  // ---- Galaxy map ----
  const view = { x: 0, y: 0, scale: 1, drag: null, hits: [], ruler: null, selected: null, dim: '2d' };   // ruler: null when off, else the systems picked
  const readout = h('p', { class: 'ux-galaxy-ruler', role: 'status' });
  const rulerButton = h('button', { 'aria-pressed': 'false', onclick: () => {
    view.ruler = view.ruler ? null : [];
    rulerButton.classList.toggle('ux-on', !!view.ruler);
    rulerButton.setAttribute('aria-pressed', String(!!view.ruler));
    drawGalaxy();
  } }, 'Ruler');
  const canvas = h('canvas', { class: 'b4-galaxy', width: 640, height: 440, tabindex: 0, 'aria-label': 'Galaxy map. Drag to move, wheel to zoom, click a system to show it.' });
  // The 2D | 3D toggle: the 3D view (galaxy-map-3d.js) sits over the same stage, shares the selection, and gives its graphics
  // context back when switched off or when the window closes.
  const stage = h('div', { class: 'g3d-stage' }, canvas);
  const dimButtons = ['2d', '3d'].map(dim => h('button', { type: 'button', 'data-dim': dim, 'aria-pressed': String(dim === view.dim), onclick: () => setDim(dim) }, dim.toUpperCase()));
  const dimToggle = h('span', { class: 'g3d-toggle', role: 'group', 'aria-label': 'Galaxy map view' }, dimButtons);
  const dimNote = h('span', { class: 'g3d-badge', role: 'status', hidden: true });
  const galaxyData = () => {
    const summary = systemSummary(galaxy), here = currentSystem();
    return { summary, here, galaxy, ...placeSystems(galaxy, summary, galaxy.colonies()[0]?.system.id ?? here) };
  };
  const view3d = createGalaxy3D({
    host: stage, data: galaxyData, selected: () => view.selected,
    onSelect: id => { view.selected = id; },
    onOpen: id => { view.selected = id; actions.showSystem(id); },
  });
  view3d.onFail = message => {
    setDim('2d');
    dimNote.textContent = message;
    dimNote.hidden = false;
    dimButtons[1].disabled = true;
    dimButtons[1].title = message;
  };
  function setDim(dim) {
    if (dim === '3d' && !view3d.start()) { view3d.onFail(view3d.failed); return; }
    if (dim === '2d') view3d.release();
    view.dim = dim;
    canvas.hidden = dim === '3d';
    rulerButton.disabled = dim === '3d';
    for (const b of dimButtons) b.setAttribute('aria-pressed', String(b.dataset.dim === dim));
    drawGalaxy();
  }
  const galaxyWin = floatingWindow('b4-galaxy', 'Galaxy map', body => {
    if (!body.contains(stage)) body.replaceChildren(h('div', { class: 'b4-row' }, dimToggle, rulerButton, dimNote), stage, readout, h('p', { class: 'dim' }, 'Solid lines are explored jump links; a short dash is a jump point that leads somewhere we do not know yet.'));
    if (view.dim === '3d' && !view3d.active && !view3d.start()) view3d.onFail(view3d.failed);
    drawGalaxy();
  });
  new MutationObserver(() => { if (galaxyWin.box.hidden) view3d.release(); }).observe(galaxyWin.box, { attributes: true, attributeFilter: ['hidden'] });
  function drawGalaxy() {
    if (view.dim === '3d') { view3d.refresh(); readout.textContent = 'Drag to turn, right-drag or Shift-drag to move, wheel to zoom. Click a system to select it, double-click to open it.'; return; }
    const { summary, here, place, real } = galaxyData();
    const ctx = canvas.getContext('2d'), w = canvas.width, hgt = canvas.height;
    const at = p => ({ x: w / 2 + (p.x + view.x) * view.scale, y: hgt / 2 + (p.y + view.y) * view.scale });
    ctx.fillStyle = '#0a0e14';
    ctx.fillRect(0, 0, w, hgt);
    ctx.lineWidth = 1.5;
    for (const s of summary.values()) {
      const a = at(place.get(s.id));
      for (const to of s.links) {
        if (!place.has(to)) continue;
        const b = at(place.get(to));
        ctx.strokeStyle = '#4a6a8a';
        ctx.beginPath(); ctx.moveTo(a.x, a.y); ctx.lineTo(b.x, b.y); ctx.stroke();
      }
      for (let i = 0; i < s.unexplored; i++) {
        const angle = -Math.PI / 2 + i * 0.7;
        ctx.strokeStyle = '#8a6a3a';
        ctx.setLineDash([3, 3]);
        ctx.beginPath(); ctx.moveTo(a.x, a.y); ctx.lineTo(a.x + Math.cos(angle) * 28, a.y + Math.sin(angle) * 28); ctx.stroke();
        ctx.setLineDash([]);
      }
    }
    view.hits = [];
    ctx.font = '12px system-ui, sans-serif';
    for (const s of summary.values()) {
      const p = at(place.get(s.id));
      view.hits.push({ id: s.id, x: p.x, y: p.y });
      ctx.fillStyle = s.id === here ? '#ffffff' : '#ffd27a';
      ctx.beginPath(); ctx.arc(p.x, p.y, s.id === here ? 7 : 5, 0, 2 * Math.PI); ctx.fill();
      if (s.id === view.selected) { ctx.strokeStyle = '#ffd866'; ctx.beginPath(); ctx.arc(p.x, p.y, 10, 0, 2 * Math.PI); ctx.stroke(); }
      ctx.fillStyle = '#d8dee6';
      ctx.fillText(s.name, p.x + 9, p.y + 4);
      const badges = [s.colonies ? `◆${s.colonies}` : '', s.ships ? `▲${s.ships}` : '', s.foreign ? `!${s.foreign}` : ''].filter(Boolean).join(' ');
      if (badges) { ctx.fillStyle = s.foreign ? '#ff8a6a' : '#8fd08f'; ctx.fillText(badges, p.x + 9, p.y + 18); }
    }
    drawRuler(ctx, summary, place, at, real);
  }
  /** The ruler between the two systems picked: jumps over known links, light years when the map has real places, and the warp time. */
  function drawRuler(ctx, summary, place, at, real) {
    if (!view.ruler) { readout.textContent = ''; return; }
    const [a, b] = view.ruler.filter(id => place.has(id));
    if (!a) { readout.textContent = 'Ruler: click a system, then another.'; return; }
    const pa = at(place.get(a));
    ctx.strokeStyle = '#ffd866'; ctx.beginPath(); ctx.arc(pa.x, pa.y, 11, 0, 2 * Math.PI); ctx.stroke();
    if (!b) { readout.textContent = `Ruler: from ${summary.get(a).name}, click another system.`; return; }
    const pb = at(place.get(b));
    ctx.setLineDash([6, 4]); ctx.beginPath(); ctx.moveTo(pa.x, pa.y); ctx.lineTo(pb.x, pb.y); ctx.stroke(); ctx.setLineDash([]);
    const jumps = jumpsBetween(summary, a, b), parts = [`${summary.get(a).name} to ${summary.get(b).name}`];
    parts.push(jumps == null ? 'no known jump route' : `${jumps} jump${jumps === 1 ? '' : 's'}`);
    const ga = galaxy.systems.get(a)?.at, gb = galaxy.systems.get(b)?.at;
    if (real && ga && gb) {
      const ly = Math.hypot(ga.x - gb.x, ga.y - gb.y);
      parts.push(`${ly.toFixed(2)} ly`);
      const warp = fastestWarp();
      if (warp) parts.push(`${duration(ly * LIGHT_YEAR / warp)} at our fastest warp, straight line`);
    } else parts.push('no star coordinates, so no light years');
    readout.textContent = parts.join(' · ');
  }
  function fastestWarp() {
    let best = 0;
    for (const system of galaxy.systems.values()) for (const e of system.entities.values())
      if (e.relation === 'Owned' && e.views.WarpAbilityView) best = Math.max(best, e.views.WarpAbilityView.MaxSpeedMps);
    return best || null;
  }
  canvas.addEventListener('pointerdown', e => { view.drag = { x: e.offsetX, y: e.offsetY, moved: false }; canvas.setPointerCapture(e.pointerId); });
  canvas.addEventListener('pointermove', e => {
    if (!view.drag) return;
    const dx = e.offsetX - view.drag.x, dy = e.offsetY - view.drag.y;
    if (Math.abs(dx) + Math.abs(dy) > 3) view.drag.moved = true;
    if (!view.drag.moved) return;
    view.x += dx / view.scale; view.y += dy / view.scale;
    view.drag.x = e.offsetX; view.drag.y = e.offsetY;
    drawGalaxy();
  });
  canvas.addEventListener('pointerup', e => {
    const was = view.drag;
    view.drag = null;
    if (!was || was.moved) return;
    const hit = view.hits.find(p => Math.hypot(p.x - e.offsetX, p.y - e.offsetY) < 12);
    if (hit && view.ruler) { view.ruler = view.ruler.length >= 2 ? [hit.id] : [...view.ruler, hit.id]; drawGalaxy(); }
    else if (hit) { view.selected = hit.id; actions.showSystem(hit.id); drawGalaxy(); }
  });
  canvas.addEventListener('wheel', e => { e.preventDefault(); view.scale = Math.min(6, Math.max(0.2, view.scale * (e.deltaY < 0 ? 1.2 : 1 / 1.2))); drawGalaxy(); }, { passive: false });

  // ---- Navigator ----
  const navigator = floatingWindow('b4-navigator', 'Navigator', body => {
    const system = galaxy.systems.get(currentSystem());
    if (!system) { render(body, 'none', () => h('p', { class: 'empty' }, 'No system shown.')); return; }
    const all = [...system.entities.values()].filter(e => e.onMap);
    const children = new Map();
    for (const e of all) {
      const parent = e.conic?.parent;
      if (parent == null) continue;
      if (!children.has(parent)) children.set(parent, []);
      children.get(parent).push(e);
    }
    const go = e => h('button', { class: 'link', 'data-key': `n${e.id}`, onclick: () => actions.showSystem(system.id, e.id) }, e.name);
    const survey = e => {
      const g = e.views.GeoSurveyView;
      return g ? h('span', { class: g.IsSurveyComplete ? 'dim' : 'warn' }, g.IsSurveyComplete ? ' surveyed' : g.HasSurveyStarted ? ` survey ${Math.round(g.PercentComplete)}%` : ' unsurveyed') : null;
    };
    const tree = (e, depth) => {
      const kids = (children.get(e.id) ?? []).filter(k => NATURAL.includes(k.kind) && k.kind !== 'Asteroid' && k.kind !== 'Comet');
      return h('li', null, go(e), h('span', { class: 'dim' }, ` ${words(e.kind)}`), survey(e),
        kids.length && depth < 4 ? h('ul', null, kids.map(k => tree(k, depth + 1))) : null);
    };
    const stars = all.filter(e => e.kind === 'Star');
    const group = (title, list, row = e => h('li', null, go(e))) => list.length
      ? h('details', { 'data-key': `g${title}`, open: list.length < 30 }, h('summary', null, `${title} (${list.length})`), h('ul', null, list.map(row))) : null;
    const geo = all.filter(e => e.views.GeoSurveyView), grav = all.filter(e => e.views.GravSurveyView);
    const done = list => list.filter(e => (e.views.GeoSurveyView ?? e.views.GravSurveyView).IsSurveyComplete).length;
    render(body, JSON.stringify([system.id, all.map(e => [e.id, e.name, e.views.GeoSurveyView?.PercentComplete, e.views.GravSurveyView?.IsSurveyComplete])]), () => [
      h('h3', null, system.name),
      h('p', { class: 'dim' }, `Geo survey: ${done(geo)} of ${geo.length} bodies. Grav survey: ${done(grav)} of ${grav.length} locations.`),
      h('ul', { class: 'b4-tree' }, stars.map(s => tree(s, 0))),
      group('Asteroids and comets', all.filter(e => e.kind === 'Asteroid' || e.kind === 'Comet'), e => h('li', null, go(e), survey(e))),
      group('Jump points', all.filter(e => e.views.JumpPointView), e => h('li', null, go(e),
        h('span', { class: 'dim' }, ` to ${galaxy.systemName(e.views.JumpPointView.DestinationSystemId) ?? 'unexplored'}`))),
      group('Survey locations', grav, e => h('li', null, go(e), h('span', { class: 'dim' }, e.views.GravSurveyView.IsSurveyComplete ? ' surveyed' : ` ${Math.round(e.views.GravSurveyView.PercentComplete)}%`))),
      group('Our colonies', all.filter(e => e.views.ColonyView && e.relation === 'Owned')),
      group('Our ships', all.filter(e => e.kind === 'Ship' && e.relation === 'Owned')),
      group('Contacts', all.filter(e => e.relation !== 'Owned' && !NATURAL.includes(e.kind) && !e.views.JumpPointView && !e.views.GravSurveyView)),
    ]);
  });

  // ---- Event log with filters, and view and event-halt preferences ----
  const logState = { type: '', search: '' };
  const logWin = floatingWindow('b4-log', 'Event log and settings', body => {
    const types = [...new Set(galaxy.log.map(l => l.EventType))].sort();
    const wanted = logState.search.toLowerCase();
    const lines = galaxy.log.filter(l => (!logState.type || l.EventType === logState.type) && (!prefs.combatOnly || isCombatLine(l))
      && (!wanted || `${l.EventType} ${l.Message} ${l.EntityName ?? ''}`.toLowerCase().includes(wanted))).slice(0, 200);
    const halts = galaxy.faction?.EventHaltSettings ?? null;
    render(body, JSON.stringify([logState, prefs, types, lines.map(l => [l.at, l.Message]), halts]), () => [
      h('div', { class: 'b4-row' },
        h('select', { 'data-key': 'ltype', 'aria-label': 'Event type', onchange: e => { logState.type = e.target.value; } },
          h('option', { value: '' }, 'All types'), types.map(t => h('option', { value: t, selected: t === logState.type }, words(t)))),
        h('input', { type: 'search', 'data-key': 'lsearch', placeholder: 'Search', value: logState.search, oninput: e => { logState.search = e.target.value; } }),
        h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: prefs.combatOnly, onchange: e => { prefs.combatOnly = e.target.checked; savePrefs(); } }), ' Combat only')),
      lines.length ? h('ul', { class: 'log' }, lines.map(l => h('li', null, h('div', { class: 'entry' },
        h('time', null, date(l.at)), h('span', { class: 'kind' }, words(l.EventType)), h('span', { class: 'what' }, l.Message || l.EntityName || ''),
        l.SystemId ? h('button', { class: 'link', onclick: () => actions.goTo(l.SystemId, l.EntityId) }, 'Show') : null))))
        : h('p', { class: 'empty' }, 'No events match.'),
      lookSettings(),
      h('details', { 'data-key': 'view' }, h('summary', null, 'View'),
        h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: prefs.minor, onchange: e => { prefs.minor = e.target.checked; savePrefs(); applyPrefs(); } }), ' Show asteroids and comets on the system map')),
      halts ? h('details', { 'data-key': 'halts' }, h('summary', null, 'Stop the clock on'),
        h('ul', { class: 'b4-halts' }, Object.keys(halts).sort().map(t => h('li', null, h('label', { class: 'check' },
          h('input', { type: 'checkbox', checked: halts[t], onchange: e => send([{ $type: 'SetEventHaltCommand', TargetEntityId: factionId(), EventType: t, Halt: e.target.checked }], e.target.checked ? `The clock stops on ${words(t).toLowerCase()}.` : `${words(t)} no longer stops the clock.`) }),
          ` ${words(t)}`))))) : null,
    ]);
  });

  toolButton('Galaxy', () => galaxyWin.toggle());
  toolButton('Navigator', () => navigator.toggle());
  toolButton('Log & settings', () => logWin.toggle());
}
