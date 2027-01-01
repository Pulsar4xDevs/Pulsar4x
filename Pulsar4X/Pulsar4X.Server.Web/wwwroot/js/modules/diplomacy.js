// Diplomacy: the factions we know, how we stand toward them and they toward us, what we grant them, and what of theirs we see
// (FactionStanceWindow, ForeignEntities, FactionProfileModal). Stances arrive with the StancesChanged event.

import { h, render } from '../dom.js';
import { money, words } from '../format.js';
import { floatingWindow, toolButton } from '../modules/combat.js';

const STANCES = ['Hostile', 'Neutral', 'Friendly', 'Allied'];
const GRANTS = ['Trade', 'Positions', 'Geo', 'Grav', 'Research', 'Sensors'];

const has = (flags, grant) => String(flags ?? '').split(/,\s*/).includes(grant);

/** Others' entities we see, by faction id. */
function foreign(galaxy) {
  const by = new Map();
  for (const system of galaxy.systems.values())
    for (const e of system.entities.values()) {
      if (e.relation === 'Owned' || e.factionId == null || e.factionId < 0 || !e.onMap || ['Star', 'Planet', 'Moon', 'Asteroid', 'Comet', 'DwarfPlanet'].includes(e.kind)) continue;
      if (!by.has(e.factionId)) by.set(e.factionId, []);
      by.get(e.factionId).push({ system, entity: e });
    }
  return by;
}

export function install({ galaxy, send, actions, factionId }) {
  const state = { profile: null };

  const win = floatingWindow('b4-diplomacy', 'Diplomacy', body => {
    const seen = foreign(galaxy), me = galaxy.faction;
    render(body, JSON.stringify([galaxy.stances, [...seen].map(([id, list]) => [id, list.map(x => x.entity.id)]), state.profile, me?.Name]), () => [
      me ? h('div', { class: 'b4-card' }, h('h3', null, me.Name), h('p', { class: 'dim' }, `Our faction. Funds ${money(me.Funds)}.`)) : null,
      galaxy.stances.length ? h('table', { class: 'b4-stances' },
        h('thead', null, h('tr', null, ['Faction', 'We are', 'They are', 'We grant', ''].map(t => h('th', null, t)))),
        h('tbody', null, galaxy.stances.map(s => h('tr', null,
          h('td', null, s.Name),
          h('td', null, h('select', {
            'data-key': `s${s.FactionId}`, 'aria-label': `Our stance toward ${s.Name}`,
            onchange: e => send([{ $type: 'SetFactionStanceCommand', TargetEntityId: factionId(), OtherFactionId: s.FactionId, Stance: e.target.value }], `We are ${e.target.value.toLowerCase()} toward ${s.Name}.`),
          }, STANCES.map(x => h('option', { value: x, selected: x === s.Stance }, x)))),
          h('td', { class: `b4-stance-${String(s.TheirStance).toLowerCase()}` }, s.TheirStance),
          h('td', null, GRANTS.map(g => h('label', { class: 'check', title: has(s.GrantedToViewer, g) ? `${s.Name} grants us this too` : '' },
            h('input', {
              type: 'checkbox', checked: has(s.GrantedByViewer, g),
              onchange: e => send([{ $type: 'SetFactionGrantCommand', TargetEntityId: factionId(), OtherFactionId: s.FactionId, Grant: g, Enabled: e.target.checked }], 'Grant changed.'),
            }), ` ${g} `))),
          h('td', null, h('button', { class: 'link', onclick: () => { state.profile = s.FactionId; body.shownKey = null; } }, 'Profile'))))))
        : h('p', { class: 'empty' }, 'We know of no other faction.'),
      state.profile != null ? profile(state.profile, seen.get(state.profile) ?? []) : null,
      h('h3', null, 'Foreign entities we see'),
      seen.size ? h('ul', { class: 'b4-list' }, [...seen].map(([id, list]) => h('li', null,
        h('details', { 'data-key': `f${id}` },
          h('summary', null, galaxy.factionName(id) ?? `Faction ${id}`, h('span', { class: 'dim' }, ` ${list.length} seen`)),
          h('ul', null, list.map(({ system, entity }) => h('li', null,
            h('button', { class: 'link', onclick: () => actions.goTo(system.id, entity.id) }, entity.name),
            h('span', { class: 'dim' }, ` ${words(entity.kind)} in ${system.name}`))))))))
        : h('p', { class: 'empty' }, 'Nothing of another faction is in sight.'),
    ]);
  });

  function profile(id, seen) {
    const s = galaxy.stances.find(x => x.FactionId === id);
    if (!s) return null;
    const kinds = {};
    for (const { entity } of seen) kinds[entity.kind] = (kinds[entity.kind] ?? 0) + 1;
    const systems = new Set(seen.map(x => x.system.name));
    return h('div', { class: 'b4-card' },
      h('h3', null, s.Name),
      h('dl', { class: 'facts' },
        h('dt', null, 'Our stance'), h('dd', null, s.Stance),
        h('dt', null, 'Their stance'), h('dd', null, s.TheirStance),
        h('dt', null, 'They grant us'), h('dd', null, String(s.GrantedToViewer) === 'None' ? 'nothing' : String(s.GrantedToViewer)),
        h('dt', null, 'Seen'), h('dd', null, Object.entries(kinds).map(([k, n]) => `${n} ${words(k).toLowerCase()}`).join(', ') || 'nothing'),
        h('dt', null, 'Where'), h('dd', null, [...systems].join(', ') || 'unknown')),
      h('button', { onclick: () => { state.profile = null; win.body.shownKey = null; } }, 'Close profile'));
  }

  toolButton('Diplomacy', () => win.toggle());
}
