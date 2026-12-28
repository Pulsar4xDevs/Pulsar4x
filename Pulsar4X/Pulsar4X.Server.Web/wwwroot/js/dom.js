// Building page elements. Everything from the server goes in as text, never as HTML.

export const $ = id => document.getElementById(id);

/** h('button', { class: 'x', onclick: f }, 'text', child, null) */
export function h(tag, attributes, ...children) {
  const element = document.createElement(tag);
  for (const [name, value] of Object.entries(attributes ?? {})) {
    if (value == null || value === false) continue;
    if (name.startsWith('on')) element.addEventListener(name.slice(2), value);
    else if (name === 'value' || name === 'checked' || name === 'disabled') element[name] = value;
    else element.setAttribute(name, value === true ? '' : value);
  }
  element.append(...children.flat(Infinity).filter(c => c != null && c !== false));
  return element;
}

/** Name and value rows; a row without a value is left out. */
export function facts(rows) {
  return h('dl', { class: 'facts' }, rows.filter(r => r && r[1] != null && r[1] !== false && r[1] !== '' && r[1] !== '-').map(([name, value]) => [h('dt', null, name), h('dd', null, value)]));
}

export function bar(fraction, label) {
  return h('div', { class: 'bar' }, h('progress', { max: 1, value: Number.isFinite(fraction) ? Math.min(1, Math.max(0, fraction)) : 0 }), h('span', null, label));
}

/** A small table; the first column is text and the others are numbers. */
export function table(heads, rows) {
  return h('table', null,
    h('thead', null, h('tr', null, heads.map(t => h('th', null, t)))),
    h('tbody', null, rows.map(row => h('tr', null, row.map(cell => h('td', null, cell))))));
}

// A part is rebuilt only when what it shows has changed, and never under a held mouse button, or the click would miss.
const pressed = new Set();
addEventListener('pointerdown', e => pressed.add(e.pointerId), true);
for (const type of ['pointerup', 'pointercancel']) addEventListener(type, e => setTimeout(() => pressed.delete(e.pointerId)), true);

/** Replaces the part's content, keeping the keyboard focus, the open sections and the scroll position. */
export function render(part, key, build) {
  if (part.shownKey === key || pressed.size > 0) return;
  part.shownKey = key;
  const focused = part.contains(document.activeElement) ? document.activeElement.dataset.key : null;
  const open = new Map([...part.querySelectorAll('details[data-key]')].map(d => [d.dataset.key, d.open]));
  const top = part.scrollTop;
  part.replaceChildren(...[build()].flat(Infinity).filter(c => c != null && c !== false));
  for (const d of part.querySelectorAll('details[data-key]')) if (open.has(d.dataset.key)) d.open = open.get(d.dataset.key);
  part.scrollTop = top;
  if (focused) [...part.querySelectorAll('[data-key]')].find(e => e.dataset.key === focused)?.focus({ preventScroll: true });
}
