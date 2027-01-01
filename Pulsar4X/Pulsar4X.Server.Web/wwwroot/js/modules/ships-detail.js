// The Ships tab: every ship's power, short ones first (the desktop Power panel), and the chosen ship's inspector: power in full
// with its priority order, propulsion, crew and officers, parts, cargo and fluid tanks, sensors and weapons, towing, refit and log.
// What the server cannot do (switching one part off, the heat balance) is said, not offered.

import { bar, facts, h, table } from '../dom.js';
import { count, date, duration, mass, num, percent, short, speed, time, words } from '../format.js';
import { seatRows, select } from '../modules/commanders.js';
import { loadsSection, thermalSection, wreckSection } from '../modules/ships-extra.js';

/** Every ship of ours on a map, with the fleet hierarchy's row for it. */
export function ownShips(galaxy) {
  const found = [];
  for (const system of galaxy.systems.values())
    for (const entity of system.entities.values())
      if (entity.views.ShipView && entity.relation === 'Owned') found.push({ system, entity, row: galaxy.findUnit(entity.id) });
  return found;
}

const kw = value => `${short(num(value))} kW`;
const kj = value => { const v = num(value); return Math.abs(v) >= 1e6 ? `${short(v / 1e6)} GJ` : Math.abs(v) >= 1e3 ? `${short(v / 1e3)} MJ` : `${short(v)} kJ`; };

/**
 * A ship's power in words: its state (Full, Charging, Covered, Short or None), the share served, and every reason it is short.
 * The same reading as the desktop PowerPanel: loads waiting on the batteries are charging, not short.
 */
export function powerState(entity, unit) {
  const p = entity.views.ShipPowerView;
  if (!p) return { state: 'Unknown', words: 'not reported', reasons: [], share: 1, balance: 0 };
  const demand = num(p.Demand_kW), aux = num(p.AuxDemand_kW), gen = num(p.Generation_kW), life = num(p.LifeSupport_kW) || 0;
  const total = demand + aux, delivered = Math.min(demand, gen) + num(p.AuxServed_kW);
  const mustRun = demand + life, battery = num(p.Battery_kW) || 0;
  const charging = num(p.Charging_kW) > 0 && aux > 0 && num(p.AuxServed_kW) < aux;
  const lifeShare = p.HasLifeSupport ? num(p.LifeSupportServedFraction) : 1;
  const share = total > 0 ? Math.min(1, delivered / total) : 1;
  const reasons = [];
  if (!p.HasPlant && (total > 0 || life > 0)) reasons.push('It has no power plant: nothing aboard makes power. Fit a reactor, solar array, RTG or fuel cell.');
  for (const s of p.Sources ?? []) if (s.Note) reasons.push(`${s.Kind} (${s.Name}): ${s.Note}.`);
  if (p.HasPlant && gen < mustRun) reasons.push(`The plants give ${kw(gen)} now, but warp and life support must have ${kw(mustRun)}.`
    + (num(p.Stored_kJ) > 0 ? ` The batteries cover the rest while their ${kj(p.Stored_kJ)} last.` : ' The batteries are empty, so the rest goes without.'));
  if (lifeShare < 1) reasons.push(`Life support is only ${percent(lifeShare)} powered: the crew is at risk.`);
  for (const g of p.LoadGroups ?? [])
    if (g.State === 'No power' || g.State === 'Partial')
      reasons.push(`${g.Kind}: ${words(g.State).toLowerCase()}, ${kw(g.Served_kW)} of ${kw(g.Demand_kW)}${g.Note ? ` (${g.Note})` : ''}.`);
  if (unit?.JumpRefusal === 'BatteriesTooSmall' || unit?.JumpRefusal === 'StillCharging') reasons.push(`Jump drive: ${unit.JumpRefusalText}.`);
  let state = 'Full';
  if (!p.HasPlant && (total > 0 || life > 0)) state = 'None';
  else if (lifeShare < 1 || (share < 0.999 && !charging)) state = 'Short';
  else if (gen < mustRun && battery < 0) state = 'Covered';
  else if (charging) state = 'Charging';
  const text = { Full: 'enough power', None: 'no power plant', Short: `short, ${percent(share)} served`, Covered: 'on batteries', Charging: 'loads wait for the batteries', Unknown: 'not reported' }[state];
  return { state, words: text, reasons, share, balance: gen - total - life, charging };
}

const RANK = { None: 0, Short: 1, Covered: 2, Charging: 3, Full: 4, Unknown: 5 };
const BAD = { None: 'bad', Short: 'bad', Covered: 'warn', Charging: 'dim' };

// ---- The list ----

export function shipList(galaxy, selected, actions) {
  const ships = ownShips(galaxy).map(s => ({ ...s, power: powerState(s.entity, s.row?.unit) }))
    .sort((a, b) => RANK[a.power.state] - RANK[b.power.state] || a.entity.name.localeCompare(b.entity.name, 'en', { numeric: true }));
  if (!ships.length) return h('p', { class: 'empty' }, 'We have no ships yet.');
  // Only ships that are fully powered with plants that keep up count as having what they need: one on batteries, one whose
  // loads wait for the batteries, or one using more than its plants make is named in the summary.
  const of = test => ships.filter(s => test(s.power)).length;
  const shortOnes = of(p => p.state === 'Short' || p.state === 'None');
  const covered = of(p => p.state === 'Covered');
  const charging = of(p => p.state === 'Charging');
  const deficit = of(p => p.state === 'Full' && p.balance < 0);
  const unknown = of(p => p.state === 'Unknown');
  const parts = [
    shortOnes && `${shortOnes} short of power`,
    covered && `${covered} on batteries`,
    charging && `${charging} charging: loads wait for the batteries`,
    deficit && `${deficit} using more than ${deficit === 1 ? 'its plants make' : 'their plants make'}`,
    unknown && `${unknown} not reporting power`,
  ].filter(Boolean);
  const summary = parts.length ? `Of ${ships.length} ships: ${parts.join(', ')}.` : `All ${ships.length} ships have the power they need.`;
  const tone = shortOnes ? 'bad' : covered || deficit ? 'warn' : 'dim';
  return [
    h('p', { class: `sf-summary ${tone}` }, summary),
    h('ul', { class: 'units' }, ships.map(({ system, entity, power }) => {
      const p = entity.views.ShipPowerView, v = entity.views.ShipView;
      return h('li', { class: `unit${entity.id === selected ? ' selected' : ''}` },
        h('button', { class: 'row', 'data-key': `s${entity.id}`, 'aria-pressed': String(entity.id === selected), onclick: () => actions.selectShip(entity.id) },
          h('span', { class: 'line' }, h('strong', null, entity.name), h('span', { class: 'dim' }, v.DesignName)),
          h('span', { class: 'line dim' }, h('span', null, system.name),
            h('span', { class: BAD[power.state] ?? null }, p?.HasPlant ? `${kw(p.Generation_kW)} · ${power.words}` : power.words))));
    })),
  ];
}

// ---- The inspector ----

function section(key, title, note, open, ...content) {
  return h('details', { 'data-key': key, open }, h('summary', null, title, note && h('span', { class: 'dim' }, note)), content);
}

/** Form values live here, so a rebuild of the panel keeps what the player has typed or chosen. */
const form = {};
const field = (key, fallback = '') => form[key] ?? fallback;
const keep = key => e => { form[key] = e.target.type === 'checkbox' ? e.target.checked : e.target.value; };

export function shipDetail(galaxy, shipId, ctx) {
  const found = galaxy.find(shipId);
  if (!found || !found.entity.views.ShipView) return h('p', { class: 'empty' }, 'Choose a ship to see its power, crew, parts and cargo. Ships short of power are listed first.');
  const { system, entity } = found, v = entity.views, unit = galaxy.findUnit(shipId)?.unit;
  const power = powerState(entity, unit);
  return [
    h('header', { class: 'title' }, h('h3', null, entity.name),
      h('span', { class: 'buttons' },
        h('button', { 'data-key': 'find', onclick: () => ctx.locate(shipId) }, 'Show on map'),
        unit && h('button', { 'data-key': 'orders', onclick: () => ctx.openUnit(shipId) }, 'Orders'))),
    h('p', { class: 'dim' }, [v.ShipView.DesignName, v.ShipView.IsStation && 'station', system.name].filter(Boolean).join(' · ')),
    powerSection(entity, unit, power, ctx),
    loadsSection(entity),
    thermalSection(entity),
    driveSection(entity, unit),
    crewSection(galaxy, entity, unit, ctx),
    partsSection(entity, ctx),
    cargoSection(galaxy, system, entity, unit, ctx),
    combatSection(entity, ctx),
    towSection(system, entity, ctx),
    wreckSection(galaxy, system, entity, ctx),
    v.ShipLogView?.Lines?.length > 0 && section('log', 'Ship’s log', `${v.ShipLogView.Lines.length}`, false,
      h('ul', { class: 'sf-log' }, [...v.ShipLogView.Lines].reverse().map(l => h('li', null, h('time', null, date(time(l.At))), ' ', l.Text)))),
  ];
}

const PRIORITY = { MustRun: 'Life support, warp and electric drives (always first)', Loads: 'Sensors and other loads', BatteryDischarge: 'Batteries give power', BatteryCharge: 'Batteries charge' };

function powerSection(entity, unit, power, ctx) {
  const p = entity.views.ShipPowerView, e = entity.views.EnergyView;
  if (!p) return section('power', 'Power', 'not reported', true, h('p', { class: 'dim' }, 'The server sends no power figures for this ship.'));
  const order = p.PriorityOrder ?? [];
  const move = (i, by) => {
    const next = [...order];
    [next[i], next[i + by]] = [next[i + by], next[i]];
    ctx.send([{ $type: 'SetShipPowerPriorityCommand', TargetEntityId: entity.id, Order: next }], 'The power order is changed.');
  };
  const batteryEta = num(p.TimeToFullOrEmpty_s);
  return section('power', 'Power', power.words, true,
    h('p', { class: `sf-state sf-${power.state.toLowerCase()}` }, `${words(power.state)}: ${power.words}`),
    power.reasons.length > 0 && h('ul', { class: 'sf-reasons' }, power.reasons.map(r => h('li', null, r))),
    facts([
      ['Generation', p.HasPlant ? kw(p.Generation_kW) : 'No plant'],
      ['Warp and drives', kw(p.Demand_kW)],
      ['Life support', p.HasLifeSupport && `${kw(p.LifeSupportServed_kW)} of ${kw(p.LifeSupport_kW)} (${count(p.LifeSupportCrew)} aboard)`],
      ['Other loads', num(p.AuxDemand_kW) > 0 && `${kw(p.AuxServed_kW)} of ${kw(p.AuxDemand_kW)}`],
      ['Balance', `${power.balance >= 0 ? '+' : ''}${kw(power.balance)}`],
      ['Batteries', num(p.StoreMax_kJ) > 0 ? `${kj(p.Stored_kJ)} of ${kj(p.StoreMax_kJ)}` : 'None: nothing covers a shortfall'],
      ['Battery rate', num(p.StoreMax_kJ) > 0 && `${num(p.Battery_kW) >= 0 ? 'charging' : 'giving'} ${kw(Math.abs(num(p.Battery_kW)))}, at most ${kw(p.MaxCharge_kW)} in, ${kw(p.MaxDischarge_kW)} out`],
      ['Batteries full or empty in', Number.isFinite(batteryEta) && batteryEta > 0 && `${duration(batteryEta)} (${num(p.Battery_kW) >= 0 ? 'full' : 'empty'})`],
      ['Grid load', e && num(e.MaxOutput) > 0 && percent(num(e.Output) / num(e.MaxOutput))],
    ]),
    num(p.StoreMax_kJ) > 0 && bar(num(p.StoredFraction), `Batteries ${percent(p.StoredFraction)}`),
    (p.Sources ?? []).length > 0 && [h('h5', null, 'Sources'), table(['Kind', 'Now', 'Installed', 'Fuel'], p.Sources.map(s => [
      `${s.Kind}: ${s.Name}${s.Count > 1 ? ` ×${s.Count}` : ''}`, kw(s.Output_kW), kw(s.Nameplate_kW),
      s.FuelRemaining_kg != null ? `${mass(s.FuelRemaining_kg)}${s.FuelBurnAtFull_kgPerS > 0 ? `, ${duration(num(s.FuelRemaining_kg) / num(s.FuelBurnAtFull_kgPerS))} at full` : ''}`
        : s.HalfLife_years != null ? `half-life ${num(s.HalfLife_years)} y` : '-']))],
    (p.LoadGroups ?? []).length > 0 && [h('h5', null, 'Consumers'), (p.LoadGroups).map(g => h('div', { class: 'sf-group' },
      h('span', { class: 'line' }, h('strong', null, g.Kind), h('span', { class: BAD[g.State === 'No power' ? 'None' : g.State === 'Partial' ? 'Short' : g.State] ?? 'dim' }, `${g.State}, ${kw(g.Served_kW)} of ${kw(g.Demand_kW)}`)),
      g.Satisfaction != null && bar(num(g.Satisfaction), percent(g.Satisfaction)),
      g.Note && h('p', { class: 'dim' }, g.Note),
      (g.Loads ?? []).length > 0 && table(['Part', 'Draw'], g.Loads.map(l => [`${l.Name}${l.Count > 1 ? ` ×${l.Count}` : ''}${l.Note ? ` (${l.Note})` : ''}`, kw(l.Draw_kW)]))))],
    order.length > 0 && [h('h5', null, 'Who is served first'),
      h('ol', { class: 'sf-priority' }, order.map((entry, i) => h('li', null,
        h('span', null, `${i + 1}. ${PRIORITY[entry] ?? words(entry)}`),
        entry !== 'MustRun' && h('span', { class: 'buttons' },
          i > 1 && h('button', { class: 'quiet', 'data-key': `up${entry}`, 'aria-label': `Serve ${PRIORITY[entry]} sooner`, onclick: () => move(i, -1) }, '▲'),
          i < order.length - 1 && h('button', { class: 'quiet', 'data-key': `dn${entry}`, 'aria-label': `Serve ${PRIORITY[entry]} later`, onclick: () => move(i, 1) }, '▼'))))),
      h('p', { class: 'dim' }, 'Single parts cannot be switched on or off from here; the order above decides who goes short first.')]);
}

function driveSection(entity, unit) {
  const t = entity.views.ThrustView, w = entity.views.WarpAbilityView, m = entity.views.MassVolumeView, jump = unit?.JumpDrive;
  if (!t && !w && !jump) return null;
  const massKg = num(m?.MassKg), accel = t && massKg > 0 ? num(t.ThrustNewtons) / massKg : NaN;
  return section('drive', 'Propulsion and fuel', t && num(t.FuelCapacityKg) > 0 ? percent(num(t.TotalFuelKg) / num(t.FuelCapacityKg)) : '', false,
    facts([
      ['Fuel', t && num(t.FuelCapacityKg) > 0 && `${mass(t.TotalFuelKg)} of ${mass(t.FuelCapacityKg)}${t.FuelName ? ` ${t.FuelName}` : ''}`],
      ['Δv', t && `${speed(t.DeltaVMps)} of ${speed(t.MaxDeltaVMps)}`],
      ['Thrust', t && `${short(num(t.ThrustNewtons))} N`],
      ['Exhaust velocity', t && speed(t.ExhaustVelocityMps)],
      ['Burn rate', t && num(t.FuelBurnRateKgPerSec) > 0 && `${num(t.FuelBurnRateKgPerSec).toPrecision(3)} kg/s`],
      ['Mass', m && mass(m.MassKg)],
      ['Thrust to mass', Number.isFinite(accel) && `${accel.toPrecision(3)} m/s² (${(accel / 9.80665).toPrecision(2)} g)`],
      ['Warp speed', w && speed(w.MaxSpeedMps)],
      ['Jump drive', jump && `${unit.JumpRefusalText || 'ready'}; one jump takes ${kj(jump.EnergyForJumpKJ)}`],
      ['Heat', 'See Heat and emissions'],
    ]),
    t && num(t.FuelCapacityKg) > 0 && bar(num(t.TotalFuelKg) / num(t.FuelCapacityKg), 'Fuel'));
}

function crewSection(galaxy, entity, unit, ctx) {
  const s = entity.views.ShipView, seats = entity.views.OfficerSeatsView?.Seats ?? [];
  const colonies = (unit?.ColoniesInCargoRange ?? []).map(id => galaxy.find(id)?.entity).filter(Boolean);
  const colonyKey = `crew-colony-${entity.id}`, colonyId = +field(colonyKey, colonies[0]?.id ?? '');
  const crewLine = s.Automated ? 'Automated: no crew, no captain' : s.CrewTracked ? `${count(s.CrewAboard)} of ${count(s.CrewRequired)} crew, ${count(s.CrewBerths)} bunks` : `${count(s.CrewRequired)} needed`;
  return section('crew', 'Crew, officers and life support', s.Automated ? 'automated' : s.NoCaptain ? 'no captain' : s.UnderCrewed ? 'under-crewed' : '', true,
    facts([
      ['Crew', crewLine],
      ['Captain', !s.Automated && (s.CommanderName || 'Nobody')],
      ['Officers', !s.Automated && `${count(s.OfficersAboard)} of ${count(s.OfficersRequired)}, ${count(s.OfficerSlots)} officer slots`],
      ['People aboard', !s.Automated && count(s.PeopleAboard)],
      ['Crew effect', s.CrewNote],
      ['Engines crewed', s.CrewTracked && !s.Automated && num(s.EngineCrewFactor) < 1 && percent(s.EngineCrewFactor)],
    ]),
    (s.CrewByComponent ?? []).length > 0 && table(['Crew by part', 'Copies', 'Crew'], s.CrewByComponent.map(r => [r.Name, count(r.Count), count(r.Count * r.CrewPerCopy)])),
    (s.BerthsByComponent ?? []).length > 0 && table(['Bunks from', 'Copies', 'Bunks'], s.BerthsByComponent.map(r => [r.Name, count(r.Count), count(r.Count * r.BerthsPerCopy)])),
    (s.OfficerSlotsByComponent ?? []).length > 0 && table(['Officer slots from', 'Copies', 'Slots'], s.OfficerSlotsByComponent.map(r => [r.Name, count(r.Count), count(r.Count * r.BerthsPerCopy)])),
    seats.length > 0 ? [h('h5', null, 'Officer seats'), seatRows(galaxy, entity.id, seats, ctx)]
      : !s.Automated && unit?.HasCaptainSeat !== false && h('p', { class: 'dim' }, 'Seat a captain from the People tab or the fleet’s Organise section.'),
    !s.Automated && colonies.length > 0 && [h('h5', null, 'Crew from a colony in range'),
      h('div', { class: 'pair' },
        select({ 'data-key': colonyKey, 'aria-label': 'Colony', value: String(colonyId), onchange: keep(colonyKey) }, colonies.map(c => h('option', { value: c.id }, c.name))),
        h('button', { 'data-key': 'topup', onclick: () => ctx.send([{ $type: 'TopUpCrewCommand', TargetEntityId: entity.id, ColonyId: +field(colonyKey, colonies[0].id), Count: -1 }], 'Crew are coming aboard.') }, 'Fill up crew'),
        h('button', { 'data-key': 'topool', onclick: () => ctx.send([{ $type: 'CrewToPoolCommand', TargetEntityId: entity.id, ColonyId: +field(colonyKey, colonies[0].id), Count: -1 }], 'The crew go ashore.') }, 'Crew ashore'))]);
}

function partsSection(entity, ctx) {
  const groups = entity.views.InstallationsView?.Installations ?? [], s = entity.views.ShipView;
  if (!groups.length) return null;
  const damaged = groups.filter(g => num(g.OperationalCount) < num(g.Count)).length;
  return section('parts', 'Parts', `${percent(s.AverageComponentHealth)} sound${damaged ? `, ${damaged} damaged` : ''}`, false,
    facts([['Working parts', `${count(s.OperationalComponents)} of ${count(s.TotalComponents)}`], ['Armour', num(s.ArmorThicknessMm) > 0 && `${num(s.ArmorThicknessMm)} mm`]]),
    h('table', null, h('thead', null, h('tr', null, ['Part', 'Kind', 'Fitted', 'Working', ''].map(t => h('th', null, t)))),
      h('tbody', null, groups.map(g => h('tr', { class: num(g.OperationalCount) < num(g.Count) ? 'warn' : null },
        h('td', null, g.Name), h('td', null, g.TemplateName), h('td', null, count(g.Count)), h('td', null, count(g.OperationalCount)),
        h('td', null, g.CanStore && h('button', { class: 'quiet', 'data-key': `st${g.DesignId}`, title: 'Take one out and put it in the hold',
          onclick: () => ctx.send([{ $type: 'UninstallComponentCommand', TargetEntityId: entity.id, DesignId: g.DesignId }], `One ${g.Name} goes into the hold.`) }, 'Store')))))));
}

/** Goods of a store, the same kind added up. */
function goods(store) { return (store.Items ?? []).filter(i => num(i.Units) > 0); }

function cargoSection(galaxy, system, entity, unit, ctx) {
  const c = entity.views.CargoStorageView;
  if (!c) return null;
  const stores = c.Stores ?? [];
  // Partners: our colonies in range, and our other ships with holds in the same system.
  const partners = [
    ...(unit?.ColoniesInCargoRange ?? []).map(id => galaxy.find(id)?.entity).filter(Boolean),
    ...[...system.entities.values()].filter(e => e.id !== entity.id && e.relation === 'Owned' && e.views.ShipView && e.views.CargoStorageView),
  ];
  const pk = `cargo-partner-${entity.id}`, partner = partners.find(p => p.id === +field(pk, partners[0]?.id)) ?? partners[0];
  const dk = `cargo-dir-${entity.id}`, inward = field(dk, 'out') === 'in';
  const from = inward ? partner : entity;
  const choices = from ? (from.views.CargoStorageView?.Stores ?? []).flatMap(goods) : [];
  const ik = `cargo-item-${entity.id}`, uk = `cargo-units-${entity.id}`;
  const item = choices.find(i => i.Id === +field(ik, choices[0]?.Id)) ?? choices[0];
  const transfer = () => {
    const units = Math.floor(+field(uk, item ? item.Units : 0));
    if (!partner || !item || !(units > 0)) { ctx.say('Choose what to move, where, and how many.', true); return; }
    ctx.send([{ $type: 'TransferCargoCommand', TargetEntityId: from.id, PartnerEntityId: inward ? entity.id : partner.id, Items: [{ CargoItemId: item.Id, Units: units }] }],
      `${count(units)} ${item.Name} will move ${inward ? `from ${partner.name}` : `to ${partner.name}`}.`);
  };
  const used = stores.reduce((n, s) => n + num(s.MaxVolume) - num(s.FreeVolume), 0), room = stores.reduce((n, s) => n + num(s.MaxVolume), 0);
  return section('cargo', 'Cargo and tanks', room > 0 ? `${percent(used / room)} full` : '', false,
    facts([['Stored', mass(c.TotalStoredMassKg)], ['Transfer rate', num(c.TransferRateKgPerSec) > 0 && `${mass(c.TransferRateKgPerSec)}/s`], ['Transfer reach', num(c.TransferRangeDvMps) > 0 && speed(c.TransferRangeDvMps)]]),
    stores.map(s => h('div', { class: 'block' },
      h('h5', null, s.TypeName, ' ', h('span', { class: 'dim' }, `${percent(1 - num(s.FreeVolume) / num(s.MaxVolume))} full`)),
      goods(s).length ? table(['Item', 'Units', 'Mass'], goods(s).map(i => [i.Name, count(i.Units), mass(i.MassStoredKg)])) : h('p', { class: 'dim' }, 'Empty.'),
      (s.FluidTanks ?? []).map(t => h('div', { class: 'pair' },
        h('span', null, `${t.Name}, ${short(num(t.VolumeM3))} m³${t.Working ? '' : ' (not working)'}`),
        select({ 'data-key': `tank${t.InstanceId}`, 'aria-label': `What ${t.Name} holds`, value: t.GoodId ?? '',
          onchange: e => ctx.send([{ $type: 'SetFluidTankGoodCommand', TargetEntityId: entity.id, InstanceId: t.InstanceId, GoodId: e.target.value || null }], `${t.Name} is set.`) },
          h('option', { value: '' }, 'Any fluid'), (s.FluidChoices ?? []).map(f => h('option', { value: f.GoodId }, f.Name))))))),
    partners.length > 0 ? [h('h5', null, 'Move cargo'),
      h('div', { class: 'sf-grid' },
        h('label', null, 'Direction', select({ 'data-key': dk, value: inward ? 'in' : 'out', onchange: e => { keep(dk)(e); delete form[ik]; ctx.refresh(); } },
          h('option', { value: 'out' }, 'From this ship to'), h('option', { value: 'in' }, 'Into this ship from'))),
        h('label', null, 'Partner', select({ 'data-key': pk, value: String(partner?.id ?? ''), onchange: e => { keep(pk)(e); delete form[ik]; ctx.refresh(); } }, partners.map(p => h('option', { value: p.id }, p.name)))),
        h('label', null, 'Item', choices.length ? select({ 'data-key': ik, value: String(item?.Id ?? ''), onchange: e => { keep(ik)(e); delete form[uk]; ctx.refresh(); } }, choices.map(i => h('option', { value: i.Id }, `${i.Name} (${count(i.Units)})`))) : h('span', { class: 'dim' }, 'Nothing to move')),
        h('label', null, 'Units', h('input', { 'data-key': uk, type: 'number', min: 1, step: 1, value: field(uk, item ? String(item.Units) : ''), oninput: keep(uk) }))),
      h('p', { class: 'buttons' }, h('button', { class: 'primary', 'data-key': 'transfer', disabled: !item, onclick: transfer }, 'Move'))]
      : h('p', { class: 'dim' }, 'No colony or ship of ours is in transfer range. Load and unload orders for a trip are in the fleet’s Organise section.'));
}

function combatSection(entity, ctx) {
  const em = entity.views.EmconView, fc = entity.views.FireControlView;
  if (!em && !fc) return null;
  const weapons = fc?.Weapons ?? [];
  return section('combat', 'Sensors and weapons', `${weapons.length} weapons`, false,
    em && [h('div', { class: 'pair' }, h('span', null, 'Emissions'),
      select({ 'data-key': 'emcon', value: em.Level, onchange: e => ctx.send([{ $type: 'SetEmconCommand', TargetEntityId: entity.id, Level: e.target.value }], 'Emission control is set.') },
        [['Active', 'Active: sensors may light up'], ['PassiveOnly', 'Passive: sensors listen only'], ['Silent', 'Silent: no emissions at all']].map(([value, label]) => h('option', { value }, label)))),
      em.LastPaintedAt && h('p', { class: 'warn' }, `Painted by ${em.LastPaintedBy || 'something'} on ${date(time(em.LastPaintedAt))}.`),
      (em.ActiveSensors ?? []).length > 0 && table(['Active sensor', 'Power', 'Pointing'], em.ActiveSensors.map(s => [s.Name, `${short(num(s.TorchPower_W))} W${s.TorchOn ? '' : ' (off)'}`, s.LockTargetName ? `${words(s.Pointing)}: ${s.LockTargetName}` : words(s.Pointing)]))],
    fc && (fc.FireControls ?? []).map(f => h('div', { class: 'block' },
      h('span', { class: 'line' }, h('strong', null, f.Name), h('span', { class: f.IsEngaging ? 'warn' : 'dim' }, f.TargetName ? `${f.IsEngaging ? 'Firing at' : 'Aimed at'} ${f.TargetName}` : 'No target')),
      f.TargetId != null && h('p', { class: 'buttons' },
        h('button', { 'data-key': `fire${f.Id}`, onclick: () => ctx.send([{ $type: 'SetFireModeCommand', TargetEntityId: entity.id, FireControlId: f.Id, OpenFire: !f.IsEngaging }], f.IsEngaging ? 'Ceasing fire.' : 'Opening fire.') }, f.IsEngaging ? 'Cease fire' : 'Open fire')))),
    weapons.length > 0 && table(['Weapon', 'Magazine', 'Loaded'], weapons.map(w => [w.Name, w.MagazineSize > 0 ? `${w.MagazineCurrent} of ${w.MagazineSize}` : '-', w.OrdnanceName ? `${w.OrdnanceName} (${count(w.OrdnanceStored)} in store)` : '-'])),
    fc?.PointDefence && facts([['Point defence', `${words(fc.PointDefence.Mode)}, ${fc.PointDefence.Mounts} mounts, ${fc.PointDefence.InterceptorsInFlight} interceptors flying`]]));
}

function towSection(system, entity, ctx) {
  const tow = entity.views.TowView, job = entity.views.SalvageJobView, refit = entity.views.ShipRefitView;
  if (!tow && !job && !refit) return null;
  return section('tow', 'Towing, salvage and refit', '', true,
    tow && facts([
      ['Towing', tow.TowingEntityId != null && `${tow.TowingName} (${mass(tow.TowedMassKg)} of ${mass(tow.RatingKg)} rating)`],
      ['Towed by', tow.TowedByEntityId != null && tow.TowedByName],
    ]),
    tow && (tow.TowingEntityId != null || tow.TowedByEntityId != null) && h('p', { class: 'buttons' },
      h('button', { 'data-key': 'release', onclick: () => ctx.send([{ $type: 'ReleaseTowCommand', TargetEntityId: entity.id }], 'The tow is let go.') }, 'Let go now'),
      h('button', { 'data-key': 'release-later', onclick: () => ctx.send([{ $type: 'ReleaseTowCommand', TargetEntityId: entity.id, AfterOrders: true }], 'It lets go after its moves.') }, 'Let go after its moves')),
    job && [facts([['Salvaging', job.WreckName], ['Waiting', job.WaitReason]]),
      h('p', { class: 'buttons' }, h('button', { 'data-key': 'stop-salvage', onclick: () => ctx.send([{ $type: 'SalvageCommand', TargetEntityId: entity.id, Action: 'StopSalvage', ObjectId: job.WreckId }], 'Salvage stops.') }, 'Stop salvage'))],
    refit && [facts([['Refit at', refit.YardName]]), bar(num(refit.Progress), percent(refit.Progress))]);
}

/** Under the map inspector for one of our ships: its power in a line, and the way to the full inspector. */
export function inspectorPower(galaxy, { entity }, ctx) {
  if (entity.relation !== 'Owned' || !entity.views.ShipView) return null;
  const power = powerState(entity, galaxy.findUnit(entity.id)?.unit);
  return [
    h('p', { class: `sf-state sf-${power.state.toLowerCase()}` }, `Power: ${power.words}`),
    power.reasons[0] && h('p', { class: 'dim' }, power.reasons[0]),
    h('p', { class: 'buttons' }, h('button', { 'data-key': 'ship-details', onclick: () => ctx.openShip(entity.id) }, 'Power, crew and cargo')),
  ];
}

/** True while the player types in the part: it is not rebuilt under their fingers. */
export function typing(part) {
  const a = document.activeElement;
  return part.contains(a) && a.matches('input:not([type=checkbox]), textarea');
}
