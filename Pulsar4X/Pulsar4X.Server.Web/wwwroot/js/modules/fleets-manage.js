// Under the chosen fleet or ship in the Fleets tab: organising (rename, flagship, commander, moving ships and fleets, new fleets,
// disbanding), the whole order queue (clear, pause on action), and the orders the main form does not give (warp, orbit changes,
// a burn, waits, towing, mining, loading and unloading, captain's initiative).

import { h } from '../dom.js';
import { shipsOf } from '../galaxy.js';
import { destinations } from '../panels.js';
import { captainPicker } from '../modules/commanders.js';

const form = {};
const field = (key, fallback = '') => form[key] ?? fallback;
const keep = key => e => { form[key] = e.target.value; };

function section(key, title, open, ...content) {
  return h('details', { 'data-key': key, open }, h('summary', null, title), content);
}

/** Every fleet, as [id, name with its depth]. */
function allFleets(galaxy) {
  const rows = [];
  for (const r of galaxy.units()) if (r.type === 'fleet') rows.push([r.unit.Id, `${'· '.repeat(r.depth)}${r.unit.Name}`]);
  return rows;
}

export function manageUnit(galaxy, row, ctx) {
  if (!row) return null;
  return [organise(galaxy, row, ctx), queue(row, ctx), row.type === 'ship' ? shipOrders(galaxy, row, ctx) : fleetOrders(galaxy, row, ctx)];
}

function organise(galaxy, row, ctx) {
  const { unit, type } = row, nk = `name${unit.Id}`;
  const fleets = allFleets(galaxy);
  const ships = type === 'fleet' ? unit.Ships ?? [] : [];
  const rename = () => {
    const name = field(nk, unit.Name).trim();
    if (name && name !== unit.Name) ctx.send([{ $type: 'RenameCommand', TargetEntityId: unit.Id, NewName: name }], `Renamed to ${name}.`);
  };
  return section('organise', 'Organise', true,
    h('label', { for: `rename-${unit.Id}` }, type === 'fleet' ? 'Fleet name' : 'Ship name'),
    h('div', { class: 'pair' },
      h('input', { id: `rename-${unit.Id}`, 'data-key': nk, maxlength: 64, value: field(nk, unit.Name), oninput: keep(nk), onkeydown: e => { if (e.key === 'Enter') rename(); } }),
      h('button', { 'data-key': 'rename', onclick: rename }, 'Rename')),
    type === 'ship' && [
      !unit.Automated && unit.HasCaptainSeat !== false && h('div', { class: 'pair' }, h('span', null, 'Captain'), captainPicker(galaxy, unit.Id, unit.CommanderId, ctx)),
      !unit.Automated && h('label', { class: 'check' }, h('input', { type: 'checkbox', 'data-key': 'initiative', checked: !!unit.CaptainsInitiative,
        onchange: e => ctx.send([{ $type: 'SetCaptainsInitiativeCommand', TargetEntityId: unit.Id, Enabled: e.target.checked }], e.target.checked ? 'The captain will find work when idle.' : 'The captain waits for orders.') }),
        'Captain’s initiative: find work when idle'),
      h('div', { class: 'pair' }, h('span', null, 'Fleet'),
        h('select', { 'data-key': 'tofleet', 'aria-label': 'Move to fleet', value: String(row.fleet?.Id ?? ''), onchange: e => e.target.value === ''
          ? ctx.send([{ $type: 'DetachShipCommand', TargetEntityId: unit.Id }], `${unit.Name} leaves its fleet.`)
          : ctx.send([{ $type: 'ReassignShipCommand', TargetEntityId: unit.Id, ToFleetId: +e.target.value }], `${unit.Name} joins the fleet.`) },
          h('option', { value: '' }, 'No fleet'), fleets.map(([id, name]) => h('option', { value: id }, name)))),
      h('p', { class: 'buttons' }, h('button', { 'data-key': 'details', onclick: () => ctx.openShip(unit.Id) }, 'Ship details, power and cargo'))],
    type === 'fleet' && [
      ships.length > 0 && h('div', { class: 'pair' }, h('span', null, 'Flagship'),
        h('select', { 'data-key': 'flagship', 'aria-label': 'Flagship', value: String(unit.FlagshipId ?? ''), onchange: e => e.target.value && ctx.send([{ $type: 'SetFlagshipCommand', TargetEntityId: unit.Id, ShipId: +e.target.value }], 'The flagship is changed.') },
          unit.FlagshipId == null && h('option', { value: '' }, 'None'), ships.map(s => h('option', { value: s.Id }, s.Name)))),
      unit.FlagshipId != null && h('div', { class: 'pair' }, h('span', null, 'Commander'), captainPicker(galaxy, unit.FlagshipId, unit.CommanderId, ctx)),
      unit.Command?.FlagHolderId != null && h('div', { class: 'pair' }, h('span', null, 'Flag officer'),
        h('select', { 'data-key': 'flagofficer', 'aria-label': 'Flag officer', value: String(unit.Command.FlagOfficerId ?? ''), onchange: e => ctx.send([{ $type: 'AssignFlagOfficerCommand', TargetEntityId: unit.Command.FlagHolderId, CommanderId: e.target.value === '' ? -1 : +e.target.value }], 'The flag seat is set.') },
          h('option', { value: '' }, 'Nobody'), galaxy.commanders.filter(c => c.Kind === 'Navy').map(c => h('option', { value: c.Id }, `${c.Name}${c.RankName ? `, ${c.RankName}` : ''}`)))),
      unit.Command?.FlagHolderId != null && h('label', { class: 'check' }, h('input', { type: 'checkbox', 'data-key': 'autofill', checked: !!unit.Command.AutofillCaptains,
        onchange: e => ctx.send([{ $type: 'SetFlagAutofillCommand', TargetEntityId: unit.Command.FlagHolderId, Autofill: e.target.checked }], 'Done.') }), 'Flag officer fills empty captain chairs'),
      unit.Command?.Line && h('p', { class: 'dim' }, unit.Command.Line, unit.Command.Limit && ` ${unit.Command.Limit}`),
      h('div', { class: 'pair' }, h('span', null, 'Part of'),
        h('select', { 'data-key': 'parent', 'aria-label': 'Parent fleet', value: String(parentOf(galaxy, unit.Id) ?? ''), onchange: e => ctx.send([{ $type: 'ChangeFleetParentCommand', TargetEntityId: unit.Id, NewParentId: e.target.value === '' ? ctx.factionId() : +e.target.value }], 'The fleet is moved.') },
          h('option', { value: '' }, 'No other fleet'), fleets.filter(([id]) => id !== unit.Id).map(([id, name]) => h('option', { value: id }, name)))),
      h('p', { class: 'buttons' },
        h('button', { 'data-key': 'disband', onclick: () => { if (confirm(`Disband ${unit.Name}? Its ships stay, without a fleet.`)) ctx.send([{ $type: 'DisbandFleetCommand', TargetEntityId: unit.Id }], `${unit.Name} is disbanded.`); } }, 'Disband'))],
    h('p', { class: 'buttons' }, h('button', { 'data-key': 'newfleet', title: 'A new, empty fleet in this system',
      onclick: () => { const systemId = unit.SystemId ?? galaxy.find(unit.Id)?.system.id; if (systemId) ctx.send([{ $type: 'CreateFleetCommand', TargetEntityId: ctx.factionId(), SystemId: systemId }], 'A new fleet is formed.'); } }, 'New fleet here')));
}

function parentOf(galaxy, fleetId) {
  function walk(fleets, parent) {
    for (const f of fleets) { if (f.Id === fleetId) return parent; const found = walk(f.SubFleets ?? [], f.Id); if (found !== undefined) return found; }
    return undefined;
  }
  return walk(galaxy.fleets, null) ?? null;
}

function queue(row, ctx) {
  const { unit } = row, orders = (unit.Orders ?? []).filter(o => !o.IsFinished && o.OrderId);
  if (!orders.length) return null;
  return section('queue', `Order queue (${orders.length})`, false,
    h('ol', { class: 'sf-queue' }, orders.map((o, i) => h('li', { class: o.IsRunning ? 'running' : null },
      h('span', null, `${i + 1}. ${o.Name}`, o.PhaseText && h('span', { class: 'dim' }, ` · ${o.PhaseText}`), o.IsWaiting && h('span', { class: 'warn' }, ' · waiting')),
      h('label', { class: 'check' }, h('input', { type: 'checkbox', 'data-key': `pause${o.OrderId}`, checked: !!o.PauseOnAction,
        onchange: e => ctx.send([{ $type: 'SetOrderPauseCommand', TargetEntityId: unit.Id, OrderId: o.OrderId, Pause: e.target.checked }], e.target.checked ? 'The clock will stop when it starts.' : 'It will not stop the clock.') }), 'Pause when it starts')))),
    h('p', { class: 'buttons' }, h('button', { 'data-key': 'clear', onclick: () => ctx.send(orders.map(o => ({ $type: 'CancelOrderCommand', TargetEntityId: unit.Id, OrderId: o.OrderId })), 'The queue is cleared.') }, 'Clear the queue')),
    h('p', { class: 'dim' }, 'The server has no command to reorder queued orders: cancel and give them again.'));
}

/** A select of the bodies in the unit's system. */
function bodySelect(system, key, label) {
  const groups = destinations(system);
  return h('select', { 'data-key': key, 'aria-label': label, value: field(key), onchange: keep(key) },
    h('option', { value: '' }, 'Choose a body…'),
    Object.entries(groups).filter(([, list]) => list.length).map(([name, list]) => h('optgroup', { label: name }, list.map(e => h('option', { value: e.id }, e.name)))));
}

function shipOrders(galaxy, row, ctx) {
  const { unit } = row, found = galaxy.find(unit.Id);
  if (!found || unit.Automated) return null;
  const { system } = found, id = unit.Id, me = unit.Name;
  const order = ($type, more, done) => ctx.send([{ $type, TargetEntityId: id, ...more }], done);
  const body = () => { const b = +field('ob'); if (!b) ctx.say('Choose a body first.', true); return b; };
  const others = [...system.entities.values()].filter(e => e.id !== id && e.relation === 'Owned' && e.views.ShipView);
  const colonies = (unit.ColoniesInCargoRange ?? []).map(c => galaxy.find(c)?.entity).filter(Boolean);
  const ownColonies = galaxy.colonies().map(c => c.entity);
  return section('more', 'More orders', false,
    h('h5', null, 'Movement'),
    h('div', { class: 'pair' }, bodySelect(system, 'ob', 'Body'),
      h('button', { 'data-key': 'warpto', onclick: () => { const b = body(); if (b) order('WarpToBodyCommand', { BodyId: b }, `${me} warps there.`); } }, 'Warp to'),
      h('button', { 'data-key': 'match', onclick: () => { const b = body(); if (b) order('MatchOrbitCommand', { BodyId: b }, `${me} matches its orbit.`); } }, 'Match orbit')),
    h('p', { class: 'buttons' },
      h('button', { 'data-key': 'circ', onclick: () => order('CirculariseCommand', {}, `${me} circularises.`) }, 'Circularise'),
      h('button', { 'data-key': 'mine', onclick: () => order('MineAsteroidsCommand', {}, `${me} goes mining.`), disabled: !unit.CanMineAsteroids }, 'Mine asteroids')),
    h('div', { class: 'pair' }, h('input', { 'data-key': 'alt', type: 'number', min: 1, step: 'any', placeholder: 'Orbit radius, km', 'aria-label': 'Orbit radius from the centre, km', value: field('alt'), oninput: keep('alt') }),
      h('button', { 'data-key': 'altgo', onclick: () => { const km = +field('alt'); if (km > 0) order('ChangeAltitudeCommand', { RadiusMetres: km * 1000 }, `${me} changes its orbit.`); else ctx.say('Give the radius in km.', true); } }, 'Change orbit')),
    h('h5', null, 'Burn'),
    h('div', { class: 'sf-grid' }, ['pro', 'rad', 'nor'].map((k, i) => h('label', null, ['Prograde m/s', 'Radial m/s', 'Normal m/s'][i],
      h('input', { 'data-key': `b${k}`, type: 'number', step: 'any', value: field(`b${k}`, '0'), oninput: keep(`b${k}`) }))),
      h('label', null, 'In, minutes', h('input', { 'data-key': 'bin', type: 'number', min: 0, step: 'any', value: field('bin', '10'), oninput: keep('bin') }))),
    h('p', { class: 'buttons' }, h('button', { 'data-key': 'burn', onclick: () => {
      const at = (galaxy.time?.at ?? Date.now()) + (+field('bin', '10')) * 60000;
      order('NewtonThrustCommand', { NodeTime: new Date(at).toISOString().replace('Z', ''), DeltaVMps: { X: +field('brad', '0'), Y: +field('bpro', '0'), Z: +field('bnor', '0') } }, `${me} will burn.`);
    } }, 'Plan the burn')),
    h('h5', null, 'Wait'),
    h('div', { class: 'pair' }, h('input', { 'data-key': 'wait', type: 'number', min: 0, step: 'any', placeholder: 'Hours', 'aria-label': 'Hours to wait', value: field('wait'), oninput: keep('wait') }),
      h('button', { 'data-key': 'waitgo', onclick: () => { const hours = +field('wait'); if (hours > 0) order('WaitForDurationCommand', { DurationSeconds: hours * 3600 }, `${me} will wait ${hours} h.`); } }, 'Wait')),
    others.length > 0 && [h('h5', null, 'Tow'),
      h('div', { class: 'pair' }, h('select', { 'data-key': 'tow', 'aria-label': 'Ship to tow', value: field('tow'), onchange: keep('tow') }, h('option', { value: '' }, 'Choose a ship…'), others.map(e => h('option', { value: e.id }, e.name))),
        h('button', { 'data-key': 'towgo', onclick: () => field('tow') && order('TowShipCommand', { ObjectId: +field('tow') }, `${me} goes to take it in tow.`) }, 'Take in tow'),
        h('button', { 'data-key': 'release', onclick: () => order('ReleaseTowCommand', {}, 'The tow is let go.') }, 'Let go'))],
    ownColonies.length > 1 && [h('h5', null, 'Haul between colonies'),
      h('p', { class: 'dim' }, 'Load and unload orders take cargo by line; choose the goods in the Ships tab’s cargo section when the ship is in range.'),
      colonies.length > 0 && h('p', { class: 'dim' }, `In range now: ${colonies.map(c => c.name).join(', ')}.`)]);
}

function fleetOrders(galaxy, row, ctx) {
  const { unit } = row, ships = shipsOf(unit).filter(s => !s.Automated);
  if (!ships.length) return null;
  const system = galaxy.systems.get(unit.SystemId) ?? galaxy.find(ships[0].Id)?.system;
  if (!system) return null;
  // Without a commander the fleet takes no goal: each ship gets the order.
  const targets = unit.Command?.FleetGoalRefusal ? ships.map(s => s.Id) : [unit.Id];
  const order = ($type, more, done) => ctx.send(targets.map(t => ({ $type, TargetEntityId: t, ...more })), done);
  return section('more', 'More orders', false,
    h('p', { class: 'buttons' },
      unit.CanMineAsteroids && h('button', { 'data-key': 'mine', onclick: () => order('MineAsteroidsCommand', {}, `${unit.Name} goes mining.`) }, 'Mine asteroids'),
      h('button', { 'data-key': 'emcon', onclick: () => ctx.send([{ $type: 'SetEmconCommand', TargetEntityId: unit.Id, Level: 'PassiveOnly' }], 'The fleet goes passive.') }, 'Go passive'),
      h('button', { 'data-key': 'active', onclick: () => ctx.send([{ $type: 'SetEmconCommand', TargetEntityId: unit.Id, Level: 'Active' }], 'The fleet may use active sensors.') }, 'Go active')),
    h('div', { class: 'pair' }, h('input', { 'data-key': 'fwait', type: 'number', min: 0, step: 'any', placeholder: 'Hours', 'aria-label': 'Hours to wait', value: field('fwait'), oninput: keep('fwait') }),
      h('button', { 'data-key': 'fwaitgo', onclick: () => { const hours = +field('fwait'); if (hours > 0) ctx.send(ships.map(s => ({ $type: 'WaitForDurationCommand', TargetEntityId: s.Id, DurationSeconds: hours * 3600 })), `Each ship waits ${hours} h.`); } }, 'Each ship waits')),
    (unit.StandingOrders ?? []).length > 0 && [h('h5', null, 'Standing orders'), h('ul', { class: 'plain' }, unit.StandingOrders.map(s => h('li', null, s.Name)))],
    h('p', { class: 'buttons' }, h('button', { 'data-key': 'refuel-standing', title: 'When the fleet’s fuel is below 30% and it is idle, it goes to the nearest colony and refuels',
      onclick: () => ctx.send([{ $type: 'SetStandingOrdersCommand', TargetEntityId: unit.Id, Orders: [...(unit.StandingOrders ?? []), { Name: 'Refuel when low', Conditions: [{ ConditionType: 'condition:fuel', Comparison: 'LessThan', Threshold: 30 }], Actions: ['action:move-to-nearest-colony', 'action:refuel'] }] }], 'Standing order added.') }, 'Add: refuel when below 30%'),
      (unit.StandingOrders ?? []).length > 0 && h('button', { 'data-key': 'clear-standing', onclick: () => ctx.send([{ $type: 'SetStandingOrdersCommand', TargetEntityId: unit.Id, Orders: [] }], 'Standing orders cleared.') }, 'Clear standing orders')));
}
