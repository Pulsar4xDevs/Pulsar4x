// The Codex: a searchable reference of the game's minerals, tech tree, component templates and rules (GET /api/codex,
// CodexView.cs), opened from the top bar's Codex button or F1. Its header also starts the Quick Tour, a short walkthrough
// that rings each part of the page in turn. The tour never starts by itself; finishing or skipping it is remembered.

import { h } from '../dom.js';

const TOUR_KEY = 'pulsar4x.web.tourDismissed';
const TABS = [['All', 'All'], ['Minerals', 'Minerals'], ['Technologies', 'Technologies'], ['Components', 'Components & Hulls'], ['Rules', 'Rules & Formulas']];
const LIST_LIMIT = 400;

/** The tour's stops: a selector for what it rings, and what to say. A stop whose target is hidden shows as a centred card. */
export const TOUR = [
  { target: '#map', title: 'System map', text: 'The star system you are looking at. Drag to pan, scroll or + / − to zoom, click a body or ship to inspect it. Choose another system in the System box.' },
  { target: '#map-dim', title: '3D view', text: 'Switch the map between the flat 2D chart and the 3D view of the same system.' },
  { target: '#tab-fleets', title: 'Ships & Fleets', text: 'Your fleets and ships: their orders, cargo, fuel and crews. Pick one, then give it orders or pick a destination on the map.' },
  { target: '#tab-colonies', title: 'Colonies', text: 'Each colony’s population, installations, mining and stockpiles. Production and Markets sit next to it.' },
  { target: '#tab-research', title: 'Research', text: 'Assign your scientists and labs to techs. Look a tech up in the Codex to see what it needs and what it unlocks.' },
  { target: '#designers-open', title: 'Designers', text: 'Design components and ship classes from what you have researched.' },
  { target: '#map-tools', title: 'Command palette (Ctrl+K)', text: 'Press Ctrl+K anywhere to jump to any tab, window, fleet, colony or system by typing part of its name.' },
  { target: '#mp-players-open', fallback: '#mp-chat-open', title: 'Multiplayer HUD', text: 'Who is playing and whether they are ready, and the chat with the other browser players. Press ? for the keyboard shortcuts.' },
];

// ---- Search ----

/** The entry's searchable text, lower case. */
function haystack(entry) {
  return [entry.Title, entry.Category, entry.Subtitle, entry.Description, ...(entry.Tags ?? [])].join(' \n ').toLowerCase();
}

/** Whether every word of the query is somewhere in the entry. */
export function matches(entry, words) {
  const text = entry.search ??= haystack(entry);
  return words.every(w => text.includes(w));
}

export function queryWords(query) {
  return query.toLowerCase().split(/\s+/).filter(Boolean);
}

/** The text with each query word wrapped in <mark>, as nodes (never HTML). */
export function highlight(text, words) {
  text = text ?? '';
  if (!words.length || !text) return [text];
  const lower = text.toLowerCase(), parts = [];
  let at = 0;
  while (at < text.length) {
    let next = -1, length = 0;
    for (const w of words) {
      const i = lower.indexOf(w, at);
      if (i >= 0 && (next < 0 || i < next || (i === next && w.length > length))) { next = i; length = w.length; }
    }
    if (next < 0) { parts.push(text.slice(at)); break; }
    if (next > at) parts.push(text.slice(at, next));
    parts.push(h('mark', null, text.slice(next, next + length)));
    at = next + length;
  }
  return parts;
}

// ---- The codex window ----

function codexWindow(tour) {
  const state = { data: null, tab: 'All', query: '', selected: null, error: null };
  const search = h('input', { id: 'ct-search', type: 'search', placeholder: 'Search minerals, techs, components, rules…', 'aria-label': 'Search the codex', autocomplete: 'off' });
  const count = h('span', { id: 'ct-count', class: 'dim', role: 'status' });
  const tabs = h('div', { class: 'ct-tabs', role: 'tablist', 'aria-label': 'Codex categories' });
  const list = h('ul', { id: 'ct-list', class: 'ct-list', role: 'listbox', 'aria-label': 'Codex entries' });
  const detail = h('article', { id: 'ct-detail', class: 'ct-detail', 'aria-live': 'polite' });
  const box = h('div', { id: 'ct-codex', class: 'ct-modal', role: 'dialog', 'aria-modal': 'true', 'aria-label': 'Codex', hidden: true },
    h('div', { class: 'ct-panel' },
      h('header', { class: 'ct-head' },
        h('h2', null, 'Codex'),
        search, count,
        h('button', { id: 'ct-tour-start', type: 'button', onclick: () => { close(); tour.start(); } }, 'Quick Tour'),
        h('button', { type: 'button', 'aria-label': 'Close the codex', onclick: () => close() }, '×')),
      tabs,
      h('div', { class: 'ct-panes' }, list, detail)));
  box.addEventListener('click', e => { if (e.target === box) close(); });
  box.addEventListener('keydown', e => {
    if (e.key === 'Escape') { e.preventDefault(); close(); }
    else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); step(e.key === 'ArrowDown' ? 1 : -1); }
  });
  search.addEventListener('input', () => { state.query = search.value; draw(); });
  document.body.append(box);

  function entries() {
    const d = state.data;
    if (!d) return [];
    const all = { Minerals: d.Minerals, Technologies: d.Technologies, Components: d.Components, Rules: d.Rules };
    return state.tab === 'All' ? [...d.Rules, ...d.Minerals, ...d.Technologies, ...d.Components] : all[state.tab] ?? [];
  }

  function shown() {
    const words = queryWords(state.query);
    return entries().filter(e => matches(e, words));
  }

  function step(by) {
    const rows = shown();
    if (!rows.length) return;
    const i = rows.findIndex(e => e.Id === state.selected);
    state.selected = rows[Math.max(0, Math.min(rows.length - 1, i + by))].Id;
    draw();
    list.querySelector('[aria-selected="true"]')?.scrollIntoView({ block: 'nearest' });
  }

  function draw() {
    const words = queryWords(state.query);
    tabs.replaceChildren(...TABS.map(([key, name]) => h('button', {
      type: 'button', role: 'tab', 'aria-selected': String(state.tab === key), class: state.tab === key ? 'ct-on' : null,
      onclick: () => { state.tab = key; state.selected = null; draw(); },
    }, name)));
    if (state.error) { list.replaceChildren(); detail.replaceChildren(h('p', { class: 'empty' }, state.error)); count.textContent = ''; return; }
    if (!state.data) { list.replaceChildren(); detail.replaceChildren(h('p', { class: 'empty' }, 'Loading the codex…')); count.textContent = ''; return; }
    const rows = shown();
    count.textContent = `${rows.length} ${rows.length === 1 ? 'entry' : 'entries'}`;
    if (!rows.some(e => e.Id === state.selected)) state.selected = rows[0]?.Id ?? null;
    list.replaceChildren(...rows.slice(0, LIST_LIMIT).map(e => h('li', {
      role: 'option', 'aria-selected': String(e.Id === state.selected), class: e.Id === state.selected ? 'ct-on' : null, tabindex: -1,
      onclick: () => { state.selected = e.Id; draw(); },
    }, h('span', { class: 'ct-title' }, highlight(e.Title, words)), h('span', { class: 'ct-sub' }, highlight(e.Subtitle || e.Category, words)))),
    rows.length > LIST_LIMIT ? h('li', { class: 'dim' }, `…and ${rows.length - LIST_LIMIT} more; narrow the search.`) : null);
    const entry = rows.find(e => e.Id === state.selected);
    detail.replaceChildren(...(entry ? details(entry, words) : [h('p', { class: 'empty' }, 'Nothing matches. Try fewer or shorter words.')]));
  }

  function details(e, words) {
    const parts = [h('p', { class: 'ct-kicker' }, e.Category, e.Subtitle && e.Subtitle !== e.Category ? ` · ${e.Subtitle}` : ''), h('h3', null, highlight(e.Title, words))];
    if (e.Formula) parts.push(h('pre', { class: 'ct-formula' }, e.Formula));
    if (e.Description) parts.push(h('p', null, highlight(e.Description, words)));
    if (e.Tags?.length) parts.push(h('p', { class: 'ct-tags' }, e.Tags.map(t => h('span', { class: 'ct-tag' }, highlight(t, words)))));
    if (e.Facts?.length) parts.push(h('dl', { class: 'facts' }, e.Facts.map(f => [h('dt', null, f.Label), h('dd', null, f.Value)])));
    if (e.Links?.length) {
      const heading = e.Category === 'Technologies' ? 'Prerequisites and unlocks' : e.Category === 'Components & Hulls' ? 'Design properties' : 'Related';
      parts.push(h('h4', null, heading), h('ul', { class: 'ct-links' }, e.Links.map(l => h('li', null, l))));
    }
    return parts;
  }

  async function load() {
    if (state.data) return;
    try {
      const response = await fetch('/api/codex');
      if (!response.ok) throw new Error(`The server answered ${response.status}.`);
      state.data = await response.json();
      state.error = null;
    } catch (err) {
      state.error = `The codex could not be loaded. ${err.message ?? ''}`;
    }
    draw();
  }

  function open() {
    box.hidden = false;
    draw();
    load();
    search.focus();
    search.select();
  }
  function close() { box.hidden = true; }

  return { open, close, toggle() { if (box.hidden) open(); else close(); } };
}

// ---- The quick tour ----

function tourDismissed() {
  try { return localStorage.getItem(TOUR_KEY) === '1'; } catch { return false; }
}
function rememberTour() {
  try { localStorage.setItem(TOUR_KEY, '1'); } catch { /* storage off: it is forgotten with the page */ }
}

/** Whether the element is on screen: not hidden, not inside something hidden, and with a size. */
function visible(element) {
  if (!element || element.closest('[hidden]')) return false;
  const r = element.getBoundingClientRect();
  return r.width > 0 && r.height > 0;
}

function quickTour() {
  let index = 0, ringed = null;
  const counter = h('span', { id: 'ct-tour-step', class: 'dim' });
  const title = h('h3', { id: 'ct-tour-title' });
  const text = h('p', { id: 'ct-tour-text' });
  const back = h('button', { type: 'button', onclick: () => go(index - 1) }, 'Back');
  const next = h('button', { type: 'button', class: 'primary', onclick: () => (index >= TOUR.length - 1 ? finish() : go(index + 1)) }, 'Next');
  const card = h('div', { id: 'ct-tour', class: 'ct-tour', role: 'dialog', 'aria-labelledby': 'ct-tour-title', hidden: true },
    counter, title, text,
    h('p', { class: 'buttons' }, back, next, h('button', { type: 'button', onclick: () => finish() }, 'Skip / Don’t show again')));
  card.addEventListener('keydown', e => {
    if (e.key === 'Escape') { e.preventDefault(); stop(); }
    else if (e.key === 'ArrowRight') next.click();
    else if (e.key === 'ArrowLeft' && index > 0) back.click();
  });
  document.body.append(card);

  function unring() { ringed?.classList.remove('ct-spot'); ringed = null; }

  function go(i) {
    index = Math.max(0, Math.min(TOUR.length - 1, i));
    const stop = TOUR[index];
    unring();
    const target = [stop.target, stop.fallback].filter(Boolean).map(s => document.querySelector(s)).find(visible);
    if (target) {
      ringed = target;
      target.classList.add('ct-spot');
      target.scrollIntoView({ block: 'nearest', inline: 'nearest' });
      // The card sits in the half of the screen away from the target, so it never covers it.
      const r = target.getBoundingClientRect();
      card.dataset.place = (r.top + r.height / 2) > innerHeight / 2 ? 'top' : 'bottom';
      card.classList.remove('ct-centred');
    } else {
      card.dataset.place = 'centre';
      card.classList.add('ct-centred');
    }
    counter.textContent = `${index + 1} / ${TOUR.length}`;
    title.textContent = stop.title;
    text.textContent = target ? stop.text : `${stop.text} (It is not on screen just now.)`;
    back.disabled = index === 0;
    next.textContent = index === TOUR.length - 1 ? 'Finish' : 'Next';
    next.focus();
  }

  function stop() { unring(); card.hidden = true; }
  function finish() { rememberTour(); stop(); banner?.remove(); }

  let banner = null;
  return {
    start() { card.hidden = false; go(0); },
    stop, finish,
    /** A small dismissible hint in the top bar, for players who have not seen the tour; it never blocks the page. */
    offer(parent) {
      if (tourDismissed() || !parent) return;
      banner = h('span', { id: 'ct-tour-offer', class: 'ct-offer' },
        h('button', { type: 'button', onclick: () => { banner.remove(); banner = null; this.start(); } }, 'Start Tour'),
        h('button', { type: 'button', 'aria-label': 'Hide the tour hint', onclick: () => { rememberTour(); banner.remove(); banner = null; } }, '×'));
      parent.after(banner);
    },
  };
}

// ---- Wiring ----

/** Hooks the Codex button (#codex-open) and F1; offers the tour beside the button. */
export function install() {
  const tour = quickTour();
  const codex = codexWindow(tour);
  const button = document.getElementById('codex-open');
  button?.addEventListener('click', () => codex.toggle());
  tour.offer(button);
  addEventListener('keydown', e => {
    if (e.key !== 'F1' || document.getElementById('game')?.hidden) return;
    e.preventDefault();
    codex.toggle();
  });
  return { codex, tour };
}
