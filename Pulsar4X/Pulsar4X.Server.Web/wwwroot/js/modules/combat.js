// Defence: every ship's fire controls, the sensor contacts, and the combat log (DefencePanel, ShipFireControlDisplay,
// SensorContactPanel, ShipLogDisplay in the desktop client). Also the floating window the other windows of this group use.

import { h, render } from '../dom.js';
import { date, distance, percent, words } from '../format.js';
import { positionOf } from '../orbits.js';
import * as extra from '../modules/combat-extra.js';

/** A floating window with a title bar and a close button; `refresh` builds its body while it is open. */
export function floatingWindow(id, title, refresh) {
  const body = h('div', { class: 'b4-body' });
  const box = h('section', { id, class: 'b4-window', role: 'dialog', 'aria-label': title, hidden: true },
    h('header', null, h('h2', null, title), h('button', { 'aria-label': `Close ${title}`, onclick: () => { box.hidden = true; } }, '×')),
    body);
  document.getElementById('b4-windows').append(box);
  setInterval(() => { if (!box.hidden) refresh(body); }, 1000);
  return {
    box, body,
    toggle() { box.hidden = !box.hidden; if (!box.hidden) { body.shownKey = null; refresh(body); } },
    open() { box.hidden = false; body.shownKey = null; refresh(body); },
  };
}

/** A tool button in the map's tool row. */
export function toolButton(text, onclick) {
  document.getElementById('b4-tools').append(h('button', { onclick }, text));
}

const COMBAT_WORDS = /weapon|fire|hit|damage|destroy|missile|combat|shot|attack|contact|board|ground|battle|intercept/i;

export function isCombatLine(line) { return COMBAT_WORDS.test(line.EventType) || COMBAT_WORDS.test(line.Message ?? ''); }

/** Our ships with fire controls, with their system. */
function armedShips(galaxy) {
  const found = [];
  for (const system of galaxy.systems.values())
    for (const entity of system.entities.values())
      if (entity.relation === 'Owned' && entity.views.FireControlView) found.push({ system, entity });
  return found.sort((a, b) => a.entity.name.localeCompare(b.entity.name));
}

function contactsOf(galaxy, system) {
  return [...system.entities.values()].filter(e => e.views.ContactView && e.relation !== 'Owned');
}

/** Range and bearing (degrees from the system's x axis) from our nearest ship, worked out from the orbits as the map does. */
function rangeFrom(galaxy, system, contact) {
  const at = galaxy.shownTime(system), memo = new Map();
  const there = positionOf(contact, system, at, memo);
  if (!there) return null;
  let best = null;
  for (const e of system.entities.values()) {
    if (e.relation !== 'Owned' || e.kind !== 'Ship') continue;
    const here = positionOf(e, system, at, memo);
    if (!here) continue;
    const d = Math.hypot(there.x - here.x, there.y - here.y);
    if (!best || d < best.range) best = { range: d, bearing: (Math.atan2(there.y - here.y, there.x - here.x) * 180 / Math.PI + 360) % 360, from: e.name };
  }
  return best;
}

export function install({ galaxy, send, actions, factionId }) {
  const state = { logShip: null, logSearch: '' };

  const fireControl = (ship, system, fc, weapons, ordnance) => {
    const targets = contactsOf(galaxy, system);
    const mine = weapons.filter(w => w.FireControlId === fc.Id);
    const free = weapons.filter(w => !w.FireControlId);
    const status = [fc.IsEngaging ? 'Firing' : 'Holding fire', fc.Locked ? 'locked' : fc.HasContact ? 'tracking' : fc.TargetId != null ? 'no contact' : null,
      fc.BelowHorizon ? 'below the horizon' : null].filter(Boolean).join(', ');
    return h('div', { class: 'b4-fc' },
      h('div', { class: 'b4-row' }, h('strong', null, fc.Name), h('span', { class: fc.IsEngaging ? 'warn' : 'dim' }, status)),
      h('div', { class: 'b4-row' },
        h('label', null, 'Target ',
          h('select', {
            'data-key': `t${ship.id}${fc.Id}`,
            onchange: e => e.target.value && send([{ $type: 'SetFireControlTargetCommand', TargetEntityId: ship.id, FireControlId: fc.Id, TargetId: +e.target.value }], 'Target assigned.'),
          }, h('option', { value: '' }, fc.TargetName ?? 'None'),
          targets.filter(t => t.id !== fc.TargetId).map(t => h('option', { value: t.id }, t.name)))),
        h('button', {
          class: fc.IsEngaging ? '' : 'primary', disabled: fc.TargetId == null,
          onclick: () => send([{ $type: 'SetFireModeCommand', TargetEntityId: ship.id, FireControlId: fc.Id, OpenFire: !fc.IsEngaging }], fc.IsEngaging ? 'Ceasing fire.' : 'Opening fire.'),
        }, fc.IsEngaging ? 'Cease fire' : 'Open fire')),
      h('ul', { class: 'b4-weapons' }, [...mine, ...free].map(w => h('li', null,
        h('label', { class: 'check' }, h('input', {
          type: 'checkbox', checked: w.FireControlId === fc.Id,
          onchange: e => {
            const ids = mine.map(m => m.Id).filter(id => id !== w.Id);
            if (e.target.checked) ids.push(w.Id);
            send([{ $type: 'SetFireControlWeaponsCommand', TargetEntityId: ship.id, FireControlId: fc.Id, WeaponIds: ids }], 'Weapons assigned.');
          },
        }), ` ${w.Name}`),
        h('span', { class: 'dim' }, w.MagazineSize > 0 ? ` ${w.MagazineCurrent}/${w.MagazineSize}` : ''),
        ordnance.length ? h('select', {
          onchange: e => e.target.value && send([{ $type: 'AssignOrdnanceCommand', TargetEntityId: ship.id, WeaponId: w.Id, OrdnanceDesignId: e.target.value }], 'Ordnance loaded.'),
        }, h('option', { value: '' }, w.OrdnanceName ? `${w.OrdnanceName} (${w.OrdnanceStored} stored)` : 'No ordnance'),
        ordnance.map(o => h('option', { value: o.Id }, `${o.Name} (${o.Stored})`))) : null))));
  };

  const defence = floatingWindow('b4-defence', 'Defence', body => {
    const ships = armedShips(galaxy);
    render(body, JSON.stringify(ships.map(s => [s.entity.id, s.entity.views.FireControlView, s.entity.views.EmconView, contactsOf(galaxy, s.system).map(c => c.id)])), () => ships.length
      ? [extra.posture(ships), ...ships.map(({ system, entity }) => {
        const v = entity.views.FireControlView;
        return h('details', { 'data-key': `d${entity.id}`, open: true },
          h('summary', null, entity.name, h('span', { class: 'dim' }, ` ${system.name}`),
            h('button', { class: 'link', onclick: () => actions.goTo(system.id, entity.id) }, 'Show')),
          v.FireControls.length ? v.FireControls.map(fc => fireControl(entity, system, fc, v.Weapons, v.Ordnance)) : h('p', { class: 'empty' }, 'No fire control.'),
          v.PointDefence ? extra.pointDefence(entity, v.PointDefence, send) : null,
          extra.emissions(entity));
      })]
      : h('p', { class: 'empty' }, 'None of our ships has a fire control.'));
  });

  const contacts = floatingWindow('b4-contacts', 'Sensor contacts', body => {
    const rows = [];
    for (const system of galaxy.systems.values())
      for (const c of contactsOf(galaxy, system)) rows.push({ system, c, r: rangeFrom(galaxy, system, c) });
    const ships = armedShips(galaxy);
    render(body, JSON.stringify(rows.map(({ c, r }) => [c.id, c.views.ContactView, r && Math.round(r.range / 1000)])) + ships.length, () => rows.length
      ? h('ul', { class: 'b4-list' }, rows.map(({ system, c, r }) => {
        const v = c.views.ContactView;
        const shooters = ships.filter(s => s.system === system).flatMap(s => s.entity.views.FireControlView.FireControls.map(fc => ({ ship: s.entity, fc })));
        return h('li', null,
          h('details', { 'data-key': `c${c.id}` },
            h('summary', null, h('strong', null, c.name), ` ${words(String(v.Level))}`, v.IsGhost ? h('span', { class: 'warn' }, ' lost') : null,
              v.PaintingUs ? h('span', { class: 'bad' }, ' painting us') : null, h('span', { class: 'dim' }, ` ${system.name}`)),
            h('dl', { class: 'facts' },
              r ? [h('dt', null, 'Range'), h('dd', null, `${distance(r.range)} from ${r.from}`), h('dt', null, 'Bearing'), h('dd', null, `${r.bearing.toFixed(0)}°`)] : null,
              h('dt', null, 'Quality'), h('dd', null, percent(v.Quality)),
              h('dt', null, 'Signal/noise'), h('dd', null, Number(v.SignalToNoise).toFixed(1)),
              v.MassEstimateKg != null ? [h('dt', null, 'Mass'), h('dd', null, `${Math.round(v.MassEstimateKg / 1000)} t ±${Math.round(v.MassErrorKg / 1000)}`)] : null,
              h('dt', null, 'Last seen'), h('dd', null, date(Date.parse(v.LastDetection))),
              v.SharedBy ? [h('dt', null, 'Shared by'), h('dd', null, v.SharedBy)] : null,
              v.BestSensor ? [h('dt', null, 'Best sensor'), h('dd', null, `${v.BestSensor.Name || 'receiver'} ${Math.round(v.BestSensor.Min_nm)}–${Math.round(v.BestSensor.Max_nm)} nm`)] : null),
            v.Spectrum.length ? h('p', { class: 'dim' }, `Spectrum: ${v.Spectrum.map(s => `${Math.round(s.Peak_nm)} nm`).join(', ')}`) : null,
            extra.sensorTriangle(c.views), extra.sensorFacts(c.views),
            h('div', { class: 'b4-row' },
              h('button', { onclick: () => actions.goTo(system.id, c.id) }, 'Show'),
              shooters.length ? h('select', {
                onchange: e => {
                  const pick = shooters[+e.target.value];
                  if (pick) send([{ $type: 'SetFireControlTargetCommand', TargetEntityId: pick.ship.id, FireControlId: pick.fc.Id, TargetId: c.id }], 'Target assigned.');
                },
              }, h('option', { value: '' }, 'Assign as target of…'), shooters.map((s, i) => h('option', { value: i }, `${s.ship.name}: ${s.fc.Name}`))) : null)));
      }))
      : h('p', { class: 'empty' }, 'No contacts.'));
  });

  const combatLog = floatingWindow('b4-combat-log', 'Combat log', body => {
    const own = [...galaxy.systems.values()].flatMap(s => [...s.entities.values()]).filter(e => e.relation === 'Owned' && e.views.ShipLogView);
    const ship = own.find(e => e.id === state.logShip);
    const wanted = state.logSearch.toLowerCase();
    const lines = ship
      ? [...ship.views.ShipLogView.Lines].reverse().map(l => ({ at: Date.parse(l.At), kind: words(String(l.Kind)), text: l.Text }))
      : galaxy.log.filter(isCombatLine).map(l => ({ at: l.at, kind: words(l.EventType), text: l.Message || l.EntityName || '', incoming: l.TargetFactionId != null && l.TargetFactionId === factionId(), l }));
    const shown = lines.filter(l => !wanted || `${l.kind} ${l.text}`.toLowerCase().includes(wanted)).slice(0, 200);
    render(body, JSON.stringify([state.logShip, wanted, own.map(e => e.id), shown.map(l => [l.at, l.text])]), () => [
      h('div', { class: 'b4-row' },
        h('select', { 'data-key': 'logship', onchange: e => { state.logShip = e.target.value ? +e.target.value : null; body.shownKey = null; } },
          h('option', { value: '' }, 'Combat events of the faction'), own.map(e => h('option', { value: e.id, selected: e.id === state.logShip }, `Ship's log: ${e.name}`))),
        h('input', { type: 'search', 'data-key': 'logsearch', placeholder: 'Search', value: state.logSearch, oninput: e => { state.logSearch = e.target.value; body.shownKey = null; } })),
      shown.length ? h('ul', { class: 'log' }, shown.map(l => h('li', { class: l.incoming ? 'b4-incoming' : null },
        h('div', { class: 'entry' }, h('time', null, date(l.at)), h('span', { class: 'kind' }, l.kind), h('span', { class: 'what' }, l.text),
          l.l?.SystemId ? h('button', { class: 'link', onclick: () => actions.goTo(l.l.SystemId, l.l.EntityId) }, 'Show') : null))))
        : h('p', { class: 'empty' }, 'No hits, shots or contacts yet.'),
    ]);
  });

  toolButton('Defence', () => defence.toggle());
  toolButton('Contacts', () => contacts.toggle());
  const threatWin = floatingWindow('cx-threats', 'Threats and range alerts', body => {
    const rows = extra.threats(galaxy);
    render(body, JSON.stringify([extra.alertRange(), rows.map(r => [r.c.id, r.c.views.ContactView, r.near && Math.round(r.near.range / 1e6)])]), () =>
      extra.threatBoard(galaxy, { send, actions, factionId }, () => { body.shownKey = null; }));
  });

  toolButton('Combat log', () => combatLog.toggle());
  toolButton('Threats', () => threatWin.toggle());
}
