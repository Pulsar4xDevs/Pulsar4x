// What the side panels show: the fleet list and its orders, the colonies, the inspector and the event log.

import { bar, facts, h, table } from './dom.js';
import { AU, count, date, distance, duration, mass, money, num, percent, seconds, short, speed, time, words } from './format.js';
import { shipsOf } from './galaxy.js';
import { globeWidget } from './modules/planet-globe-3d.js';

// ---- Fleets ----

/** Fuel and Δv come from the ship itself, which is in the system's entities. A fleet can go as far as its worst ship. */
function supply(galaxy, row) {
  const ships = row.type === 'fleet' ? shipsOf(row.unit) : [row.unit];
  let fuel = 0, room = 0, deltaV = Infinity, best = 0;
  for (const ship of ships) {
    const thrust = galaxy.find(ship.Id)?.entity.views.ThrustView;
    if (!thrust) continue;
    fuel += num(thrust.TotalFuelKg);
    room += num(thrust.FuelCapacityKg);
    if (num(thrust.DeltaVMps) < deltaV) { deltaV = num(thrust.DeltaVMps); best = num(thrust.MaxDeltaVMps); }
  }
  return { ships: ships.length, fuel, room, deltaV: Number.isFinite(deltaV) ? deltaV : NaN, best };
}

/** Where a unit is, in words. */
export function whereabouts(galaxy, row) {
  if (row.type === 'fleet') {
    const system = row.unit.SystemName ?? galaxy.systemName(row.unit.SystemId);
    return [row.unit.OrbitingName, system].filter(Boolean).join(', ') || 'Unknown';
  }
  const found = galaxy.find(row.unit.Id);
  const views = found?.entity.views;
  if (views?.WarpMovingView) {
    const target = found.system.entities.get(views.WarpMovingView.TargetEntityId);
    return `Warping${target ? ` to ${target.name}` : ''}, ${found.system.name}`;
  }
  const around = found && found.system.entities.get(found.entity.conic?.parent ?? views.PositionView?.ParentId);
  return [around?.name, found?.system.name ?? galaxy.systemName(row.unit.SystemId)].filter(Boolean).join(', ') || 'Unknown';
}

function doing(unit) {
  const running = (unit.Orders ?? []).find(o => o.IsRunning) ?? (unit.Orders ?? [])[0];
  if (running) return running.StatusText || running.Name;
  if (unit.Goal?.Name) return unit.Goal.Name;
  return unit.Ships && shipsOf(unit).some(s => s.Orders?.length) ? 'Ships under their own orders' : 'No orders';
}

/** Rows of the same thing as one, with how many. */
function tally(names) {
  const counts = new Map();
  for (const name of names) counts.set(name, (counts.get(name) ?? 0) + 1);
  return [...counts].map(([name, n]) => n > 1 ? `${name} ×${n}` : name).join(', ');
}

export function fleetList(galaxy, selected, open, actions) {
  const rows = [];
  let hiddenBelow = Infinity;
  for (const row of galaxy.units()) {
    if (row.depth > hiddenBelow) continue;
    hiddenBelow = Infinity;
    const { unit, type } = row, isOpen = open.has(unit.Id);
    const holds = type === 'fleet' && (unit.Ships?.length || unit.SubFleets?.length);
    if (holds && !isOpen) hiddenBelow = row.depth;
    const s = supply(galaxy, row);
    rows.push(h('li', { class: `unit depth${Math.min(row.depth, 4)}${unit.Id === selected ? ' selected' : ''}` },
      holds
        ? h('button', { class: 'twist', 'data-key': `t${unit.Id}`, 'aria-expanded': String(isOpen), 'aria-label': `Ships of ${unit.Name}`, onclick: () => actions.toggle(unit.Id) }, isOpen ? '▾' : '▸')
        : h('span', { class: 'twist' }),
      h('button', { class: 'row', 'data-key': `u${unit.Id}`, 'aria-pressed': String(unit.Id === selected), onclick: () => actions.select(unit.Id) },
        h('span', { class: 'line' },
          h('strong', null, unit.Name),
          h('span', { class: 'dim' }, type === 'fleet' ? `${s.ships} ${s.ships === 1 ? 'ship' : 'ships'}` : unit.DesignName)),
        h('span', { class: 'line dim' },
          h('span', null, whereabouts(galaxy, row)),
          s.room > 0 && h('span', { class: s.fuel / s.room < 0.2 ? 'warn' : null, title: 'Fuel, and the Δv of the ship with the least' }, `${percent(s.fuel / s.room)} · ${speed(s.deltaV)}`)),
        h('span', { class: 'line' }, h('span', { class: 'doing' }, doing(unit))))));
  }
  return rows.length ? h('ul', { class: 'units' }, rows) : h('p', { class: 'empty' }, 'We have no ships yet. A shipyard on one of our colonies can build them.');
}

/** The chosen unit: its state, its goal and the orders it holds. The order form is beside it, see orders.js. */
export function unitDetail(galaxy, row, actions) {
  const { unit, type } = row, s = supply(galaxy, row);
  const warp = type === 'ship' && galaxy.find(unit.Id)?.entity.views.WarpAbilityView;
  const orders = (unit.Orders ?? []).filter(o => !o.IsFinished);
  const hasGoal = unit.Goal?.Name && !/^(completed?|failed|cancell?ed)$/i.test(unit.Goal.Status);
  return [
    h('header', { class: 'title' }, h('h3', null, unit.Name), h('button', { 'data-key': 'find', onclick: () => actions.locate(unit.Id) }, 'Show on map')),
    facts([
      ['Where', whereabouts(galaxy, row)],
      ['Fuel', s.room > 0 && `${mass(s.fuel)} of ${mass(s.room)}`],
      ['Δv', Number.isFinite(s.deltaV) && `${speed(s.deltaV)} of ${speed(s.best)}`],
      ['Warp speed', warp && speed(warp.MaxSpeedMps)],
      [type === 'fleet' ? 'Commander' : 'Captain', unit.CommanderName || (unit.Automated ? 'Automated' : 'Nobody')],
      ['Goal', unit.Goal?.Name && [unit.Goal.Name, unit.Goal.Status && ` (${words(unit.Goal.Status).toLowerCase()})`]],
      ['', unit.Goal?.Message || unit.Goal?.Why],
      ['Jump drive', type === 'ship' && unit.CanJump && (unit.JumpRefusalText || 'Ready')],
    ]),
    h('h4', null, 'Orders'),
    orders.length
      ? h('ol', { class: 'orders' }, orders.map(o => h('li', { class: o.IsRunning ? 'running' : null },
        h('div', null,
          h('strong', null, o.Name),
          (o.StatusText || o.Details) && h('p', { class: 'dim' }, o.StatusText || o.Details),
          o.Progress != null && bar(num(o.Progress), percent(o.Progress))),
        o.OrderId && h('button', { class: 'quiet', 'data-key': `c${o.OrderId}`, 'aria-label': `Cancel ${o.Name}`, onclick: () => actions.cancelOrder(unit.Id, o.OrderId) }, 'Cancel'))))
      : h('p', { class: 'empty' }, `${doing(unit)}.`),
    hasGoal && h('p', { class: 'buttons' },
      h('button', { 'data-key': 'stop', onclick: () => actions.cancelGoal(unit.Id, 'Now') }, 'Stop now'),
      h('button', { 'data-key': 'later', title: 'Finish the step it is on, and start no other', onclick: () => actions.cancelGoal(unit.Id, 'WhenConvenient') }, 'Stop after this step')),
  ];
}

// ---- Colonies ----

const population = view => num(view.Population);

export function colonyList(colonies, selected, actions) {
  if (!colonies.length) return h('p', { class: 'empty' }, 'We have no colonies.');
  return h('ul', { class: 'units' }, colonies.map(({ system, entity }) => {
    const v = entity.views, jobs = (v.IndustryView?.ProductionLines ?? []).reduce((n, l) => n + l.Jobs.length, 0);
    const trouble = v.ColonyNeedsView && v.ColonyNeedsView.ShortageState !== 'Supplied' ? words(v.ColonyNeedsView.ShortageState)
      : v.ColonyPowerView && num(v.ColonyPowerView.GridEfficiency) < 0.99 ? `Power ${percent(v.ColonyPowerView.GridEfficiency)}` : null;
    return h('li', { class: `unit${entity.id === selected ? ' selected' : ''}` },
      h('button', { class: 'row', 'data-key': `u${entity.id}`, 'aria-pressed': String(entity.id === selected), onclick: () => actions.select(entity.id) },
        h('span', { class: 'line' }, h('strong', null, entity.name), h('span', null, short(population(v.ColonyView)))),
        h('span', { class: 'line dim' },
          h('span', null, [system.entities.get(v.ColonyView.PlanetEntityId)?.name, system.name].filter(Boolean).join(', ')),
          trouble ? h('span', { class: 'warn' }, trouble) : h('span', null, jobs ? `${jobs} ${jobs === 1 ? 'job' : 'jobs'}` : 'No production'))));
  }));
}

function section(key, title, note, open, ...content) {
  return h('details', { 'data-key': key, open }, h('summary', null, title, note && h('span', { class: 'dim' }, note)), content);
}

export function colonyDetail({ system, entity }, actions) {
  const v = entity.views, colony = v.ColonyView;
  const lines = v.IndustryView?.ProductionLines ?? [];
  const jobs = lines.reduce((n, l) => n + l.Jobs.length, 0);
  const minerals = (v.ColonyMiningView?.Minerals ?? []).filter(m => num(m.Stockpile) > 0 || num(m.AnnualProduction) > 0 || num(m.AvailableToMine) > 0);
  // Assembled parts are kept one by one; the same kind is one row here.
  const stores = (v.CargoStorageView?.Stores ?? []).map(s => {
    const byName = new Map();
    for (const i of s.Items.filter(i => num(i.Units) > 0)) {
      const row = byName.get(i.Name) ?? { Name: i.Name, Units: 0, MassStoredKg: 0 };
      byName.set(i.Name, { ...row, Units: row.Units + num(i.Units), MassStoredKg: row.MassStoredKg + num(i.MassStoredKg) });
    }
    return { ...s, Items: [...byName.values()] };
  });
  const goods = stores.reduce((n, s) => n + s.Items.length, 0);
  const groups = v.InstallationsView?.Installations ?? [];
  const needs = v.ColonyNeedsView, power = v.ColonyPowerView, work = v.WorkforceView, infra = v.InfrastructureView;
  return [
    h('header', { class: 'title' }, h('h3', null, entity.name), h('button', { 'data-key': 'find', onclick: () => actions.locate(entity.id) }, 'Show on map')),
    facts([
      ['Population', count(colony.Population)],
      ...(colony.SpeciesPopulations ?? []).length > 1 ? colony.SpeciesPopulations.map(s => [s.SpeciesName, count(s.Population)]) : [],
      ['Administrator', colony.HasAdministrativePost && (colony.AdministratorName || 'Nobody')],
      ['Workforce', work && `${count(num(work.Employed) + num(work.Commuters))} of ${count(work.Required)} needed`],
      ['Power', power && `${short(num(power.Generation_kW))} kW made, ${short(num(power.Demand_kW))} kW wanted`],
      ['Infrastructure', infra && num(infra.CapacityRequired) > 0 && percent(infra.Efficiency)],
      ['Food', needs && needs.FoodDaysOfStock != null && `${duration(num(needs.FoodDaysOfStock) * 86400)} in store`],
      ['Water', needs && needs.WaterDaysOfStock != null && `${duration(num(needs.WaterDaysOfStock) * 86400)} in store`],
      ['Satisfaction', needs && `${Math.round(num(needs.Satisfaction))}%`],
    ]),
    section('production', 'Production', jobs ? `${jobs}` : 'idle', true,
      lines.filter(l => l.Jobs.length).map(l => h('div', { class: 'block' },
        h('h5', null, l.Name),
        l.Jobs.map(j => h('div', { class: 'job' },
          h('span', { class: 'line' }, h('span', null, j.Name), h('span', { class: 'dim' }, j.Repeat ? 'repeating' : `${num(j.NumberCompleted)} of ${num(j.NumberOrdered)}`)),
          bar(num(j.PercentComplete) / 100, `${Math.round(num(j.PercentComplete))}%`),
          (j.WaitReason || j.FundsReason) && h('p', { class: 'warn' }, j.WaitReason || j.FundsReason))))),
      lines.length === 0 ? h('p', { class: 'dim' }, 'No production lines.')
        : lines.some(l => !l.Jobs.length) && h('p', { class: 'dim' }, `Idle: ${tally(lines.filter(l => !l.Jobs.length).map(l => l.Name))}`)),
    section('minerals', 'Minerals', minerals.length ? `${minerals.length}` : 'none', true,
      minerals.length > 0 && table(['Mineral', 'In store', 'Per year', 'In ground'], minerals.map(m => [
        m.Layer === 'Crust' ? m.Name : `${m.Name} (${words(m.Layer).toLowerCase()})`,
        mass(m.Stockpile ?? 0), num(m.AnnualProduction) > 0 ? mass(m.AnnualProduction) : '-', m.AvailableToMine == null ? '?' : mass(m.AvailableToMine)]))),
    section('stores', 'Stockpiles', goods ? `${goods}` : 'empty', false,
      stores.filter(s => s.Items.length).map(s => h('div', { class: 'block' },
        h('h5', null, s.TypeName, ' ', h('span', { class: 'dim' }, `${percent(1 - num(s.FreeVolume) / num(s.MaxVolume))} full`)),
        table(['Item', 'Units', 'Mass'], s.Items.map(i => [i.Name, count(i.Units), mass(i.MassStoredKg)]))))),
    section('installations', 'Installations', `${groups.reduce((n, g) => n + num(g.Count), 0)}`, false,
      groups.length > 0 && table(['Design', 'Built', 'Working'], groups.map(g => [g.Name, count(g.Count), count(g.OperationalCount)]))),
  ];
}

// ---- Inspector ----

const RELATIONS = { Owned: 'Ours', Friendly: 'Friendly', Neutral: 'Neutral', Hostile: 'Hostile', Unknown: 'Unknown' };

function kindOf(entity) {
  const v = entity.views;
  if (v.ContactView) return v.ContactView.IsGhost ? 'Lost contact' : 'Sensor contact';
  if (v.ColonyView) return 'Colony';
  if (v.JumpPointView) return 'Jump point';
  if (v.StarView) return `${v.StarView.SpectralClass || v.StarView.SpectralType} star`;
  if (v.BodyView) return words(v.BodyView.BodyType || entity.kind);
  if (v.GravSurveyView) return 'Gravitational anomaly';
  if (v.ProjectileView) return 'Missile';
  if (v.KineticSalvoView) return 'Kinetic salvo';
  return words(entity.kind);
}

export function inspector(galaxy, { system, entity }, actions) {
  const v = entity.views, parent = system.entities.get(entity.conic?.parent);
  const there = [...system.entities.values()].filter(e => e.views.ColonyView?.PlanetEntityId === entity.id || (e.kind === 'Ship' && e.conic?.parent === entity.id));
  const orbit = entity.conic, link = (id, name) => h('button', { class: 'link', 'data-key': `l${id}`, onclick: () => actions.inspect(id) }, name);
  const contact = v.ContactView, star = v.StarView, body = v.BodyView, air = v.AtmosphereView, jump = v.JumpPointView, geo = v.GeoSurveyView, grav = v.GravSurveyView;
  const owner = galaxy.factionName(entity.factionId);
  const far = jump?.DestinationSystemId;
  const mine = entity.relation === 'Owned' && !entity.views.BodyView && !entity.views.StarView;
  const plus = (value, error, show) => value == null ? null : `${show(value)} ± ${show(error)}`;

  return [
    h('header', { class: 'title' }, h('h3', null, entity.name), h('button', { class: 'quiet', 'data-key': 'close', 'aria-label': 'Close the inspector', onclick: () => actions.inspect(null) }, '✕')),
    h('p', { class: 'dim' }, kindOf(entity), parent && [' orbiting ', link(parent.id, parent.name)]),
    h('p', { class: 'buttons' },
      h('button', { 'data-key': 'centre', onclick: () => actions.locate(entity.id) }, 'Centre'),
      actions.canOrderTo(entity.id) && h('button', { 'data-key': 'dest', onclick: () => actions.setDestination(entity.id) }, 'Set as destination'),
      mine && galaxy.findUnit(entity.id) && h('button', { 'data-key': 'orders', onclick: () => actions.openUnit(entity.id) }, 'Orders'),
      mine && v.ColonyView && h('button', { 'data-key': 'colony', onclick: () => actions.openColony(entity.id) }, 'Colony'),
      far && galaxy.systems.has(far) && h('button', { 'data-key': 'far', onclick: () => actions.showSystem(far, jump.DestinationJumpPointId) }, `Go to ${galaxy.systemName(far)}`)),
    globeWidget('inspector', system, entity),
    facts([
      ['Allegiance', (contact || v.ShipView || v.ColonyView) && [RELATIONS[entity.relation], owner && ` (${owner})`]],
      ['Design', v.ShipView?.DesignName],
      ['Commander', v.ShipView?.CommanderName],
      ['Condition', v.ShipView && num(v.ShipView.TotalComponents) > 0 && percent(v.ShipView.AverageComponentHealth)],
      ['Fuel', v.ThrustView && num(v.ThrustView.FuelCapacityKg) > 0 && `${mass(v.ThrustView.TotalFuelKg)} of ${mass(v.ThrustView.FuelCapacityKg)}`],
      ['Δv', v.ThrustView && speed(v.ThrustView.DeltaVMps)],
      ['Warp speed', v.WarpAbilityView && speed(v.WarpAbilityView.MaxSpeedMps)],
      ['Identified as', contact && words(contact.Level)],
      ['Mass, estimated', contact && plus(contact.MassEstimateKg, contact.MassErrorKg, mass)],
      ['Speed, estimated', contact && plus(contact.SpeedEstimate_ms, contact.SpeedError_ms, speed)],
      ['Range known to', contact && contact.RangeKnown && `± ${percent(contact.RangeRelativeError)}`],
      ['Last detected', contact && date(time(contact.LastDetection))],
      ['Seen by', contact?.SharedBy],
      ['Warning', contact?.PaintingUs && 'Its fire control is on us'],
      ['Population', v.ColonyView && count(v.ColonyView.Population)],
      ['Class', star?.LuminosityClassDescription || star?.TypeDescription],
      ['Luminosity', star && `${num(star.Luminosity).toLocaleString('en', { maximumSignificantDigits: 3 })} × Sun`],
      ['Habitable zone', star?.HasHabitableZone && `${num(star.MinHabitableRadiusAu).toFixed(2)} to ${num(star.MaxHabitableRadiusAu).toFixed(2)} AU`],
      ['Mass', !contact && v.MassVolumeView && mass(v.MassVolumeView.MassKg)],
      ['Radius', (body || star) && distance(v.MassVolumeView?.RadiusMetres)],
      ['Gravity', body && `${(num(body.GravityMetresPerSec2) / 9.80665).toFixed(2)} g`],
      ['Temperature', (star ?? body) && `${Math.round(num((star ?? body).SurfaceTemperatureC)).toLocaleString('en')} °C`],
      ['Day', body && duration(Math.abs(seconds(body.DayLength)))],
      ['Pressure', air && num(air.PressureAtm) > 0 && `${num(air.PressureAtm).toLocaleString('en', { maximumSignificantDigits: 3 })} atm`],
      ['Air', air && (air.Composition ?? []).filter(g => num(g.Percent) >= 0.5).slice(0, 4).map(g => `${g.Name} ${Math.round(num(g.Percent))}%`).join(', ')],
      ['Water', air?.Hydrosphere && `${Math.round(num(air.HydrosphereExtentPercent))}% of the surface`],
      ['Habitable', body && (body.SupportsPopulations ? 'Can hold a colony' : v.ColonizableView ? 'With infrastructure' : null)],
      ['Orbit', orbit && (orbit.e < 1 ? distance(orbit.a) : 'Escape')],
      ['Lowest and highest', orbit && orbit.e < 1 && orbit.e > 0.01 && `${distance(orbit.a * (1 - orbit.e))}, ${distance(orbit.a * (1 + orbit.e))}`],
      ['Period', orbit && orbit.e < 1 && duration(num(entity.orbit.OrbitalPeriodSeconds))],
      ['Geological survey', geo && surveyed(geo)],
      ['Gravity survey', grav && !jump && surveyed(grav)],
      ['Leads to', jump && (galaxy.systemName(far) ?? 'Unknown')],
    ]),
    (v.MineralDepositsView?.Deposits ?? []).length > 0 && [h('h4', null, 'Minerals'), table(['Mineral', 'Amount', 'Access'],
      v.MineralDepositsView.Deposits.filter(d => d.Access !== 'None').map(d => [d.Name, d.Access === 'Full' ? mass(d.Amount) : '?', d.Access === 'Full' ? percent(d.Accessibility) : '?']))],
    there.length > 0 && [h('h4', null, 'Here'), h('ul', { class: 'plain' }, there.slice(0, 40).map(e => h('li', null, link(e.id, e.name), ' ', h('span', { class: 'dim' }, kindOf(e)))))],
  ];
}

function surveyed(view) {
  return view.IsSurveyComplete ? 'Complete' : view.HasSurveyStarted ? `${Math.round(num(view.PercentComplete))}%` : 'Not started';
}

// ---- Event log ----

export function logRows(galaxy, filter, actions) {
  const wanted = filter.trim().toLowerCase();
  const rows = [];
  for (const line of galaxy.log) {
    const kind = words(line.EventType), system = galaxy.systemName(line.SystemId);
    if (wanted && !`${kind} ${line.Message} ${line.EntityName ?? ''} ${system ?? ''}`.toLowerCase().includes(wanted)) continue;
    const place = system && (line.EntityId != null || line.SystemId);
    const content = [h('time', null, date(line.at)), h('span', { class: 'kind' }, kind), h('span', { class: 'what' }, line.Message || line.EntityName || '')];
    rows.push(h('li', null, place
      ? h('button', { class: 'entry', 'data-key': `e${line.StarDate}${line.EventType}${line.EntityId}`, title: `Show ${line.EntityName ?? system} on the map`, onclick: () => actions.goTo(line.SystemId, line.EntityId) }, content)
      : h('div', { class: 'entry' }, content)));
    if (rows.length === 200) break;
  }
  return rows.length ? h('ul', { class: 'log' }, rows) : h('p', { class: 'empty' }, wanted ? 'No events match.' : 'Nothing has happened yet.');
}

export function fundsText(faction) {
  const costs = num(faction.RunningCostsPerMonth);
  return { text: money(faction.Funds), title: costs > 0 ? `Running costs ${money(costs)} a month` : 'Funds', bad: faction.FundsNegative };
}

/** The ways an order can end up at a body, for the destination list. */
export function destinations(system) {
  const groups = { Colonies: [], 'Jump points': [], Planets: [], Moons: [], 'Dwarf planets': [], Anomalies: [], Asteroids: [], Comets: [] };
  const where = { Planet: 'Planets', Moon: 'Moons', DwarfPlanet: 'Dwarf planets', Asteroid: 'Asteroids', Comet: 'Comets' };
  const place = e => num(e.conic?.a) / AU;
  for (const e of system.entities.values()) {
    if (e.views.JumpPointView) groups['Jump points'].push(e);
    else if (e.views.GravSurveyView) groups.Anomalies.push(e);
    else if (where[e.kind]) groups[where[e.kind]].push(e);
  }
  const homes = new Map();
  for (const e of system.entities.values()) {
    const body = e.views.ColonyView && system.entities.get(e.views.ColonyView.PlanetEntityId);
    if (body && !homes.has(body.id)) homes.set(body.id, { ...body, name: `${body.name} (${e.name})` });
  }
  groups.Colonies = [...homes.values()];
  for (const name of Object.keys(groups)) groups[name].sort((a, b) => name === 'Planets' ? place(a) - place(b) : a.name.localeCompare(b.name, 'en', { numeric: true }));
  return groups;
}
