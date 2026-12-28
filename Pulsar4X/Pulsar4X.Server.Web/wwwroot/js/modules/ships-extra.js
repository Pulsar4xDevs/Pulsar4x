// More of the ship inspector and the fleet's orders: the heat the server reports (aerobraking heat, what the plant gives and leaves
// idle, emissions), every powered part with where it stands in the power order, the wrecks, crates and lifeboats near a ship with
// tow, salvage, claim, collect and rescue, and cargo trips between our colonies (load, unload, carry).
// The engine has no hull temperature or radiator balance and no command to switch one part off: those are said, not offered.

import { bar, facts, h, table } from '../dom.js';
import { count, date, distance, mass, num, percent, short, time } from '../format.js';
import { positionOf } from '../orbits.js';
import { select } from '../modules/commanders.js';

const form = {};
const field = (key, fallback = '') => form[key] ?? fallback;
const keep = key => e => { form[key] = e.target.value; };
const kw = value => `${short(num(value))} kW`;

function section(key, title, note, open, ...content) {
  return h('details', { 'data-key': key, open }, h('summary', null, title, note && h('span', { class: 'dim' }, note)), content);
}

// ---- Heat ----

/** What the server reports of a ship's heat: the air on an aerobraking pass, the plant's waste and idle output, its emissions. */
export function thermalSection(entity) {
  const s = entity.views.ShipView, p = entity.views.ShipPowerView, em = entity.views.EmconView;
  if (!s) return null;
  const reentry = num(s.ReentryHeat) || 0;
  const gen = num(p?.Generation_kW) || 0;
  const used = p ? (num(p.Delivered_kW) || Math.min(num(p.Demand_kW), gen) + (num(p.AuxServed_kW) || 0)) + (num(p.LifeSupportServed_kW) || 0) + Math.max(0, num(p.Charging_kW) || 0) : 0;
  const idle = Math.max(0, gen - used);
  const nameplate = (p?.Sources ?? []).reduce((n, r) => n + (num(r.Nameplate_kW) || 0), 0);
  const torch = (em?.ActiveSensors ?? []).filter(a => a.TorchOn).reduce((n, a) => n + (num(a.TorchPower_W) || 0), 0);
  const note = reentry > 0 ? `aerobraking ${percent(reentry)}` : 'cool';
  return section('heat', 'Heat and emissions', note, reentry > 0,
    facts([
      ['Aerobraking heat', reentry > 0 ? `${percent(reentry)} of what the hull stands` : 'Outside the air: none'],
      ['Plant output in use', p?.HasPlant && `${kw(used)} of ${kw(gen)} it can give now`],
      ['Plant output idle', p?.HasPlant && kw(idle)],
      ['Plants installed', p?.HasPlant && nameplate > 0 && kw(nameplate)],
      ['Emissions', em && `${em.Level}${em.Mixed ? ' (mixed across the fleet)' : ''}`],
      ['Active sensors lit', em && (torch > 0 ? `${short(torch)} W` : 'none')],
    ]),
    reentry > 0 && h('div', { class: reentry >= 0.8 ? 'ax-hot' : 'ax-warm' }, bar(reentry, `Aerobraking heat ${percent(reentry)}`)),
    h('p', { class: 'dim' }, 'The engine keeps no hull temperature and no radiator balance; only aerobraking heats the hull.'));
}

// ---- Powered parts ----

const TIER = { 'Life support': 'MustRun', 'Engines and warp': 'MustRun', Sensors: 'Loads', 'Other loads': 'Loads', Miners: 'Loads' };

/** Every powered part, its draw and share, and where its group stands in the power order (who goes short first). */
export function loadsSection(entity) {
  const p = entity.views.ShipPowerView;
  const groups = p?.LoadGroups ?? [];
  if (!groups.length) return null;
  const order = p.PriorityOrder ?? [];
  const total = groups.reduce((n, g) => n + (num(g.Demand_kW) || 0), 0);
  const rank = g => { const tier = TIER[g.Kind] ?? 'Loads'; const i = order.indexOf(tier); return i < 0 ? order.length : i; };
  const sorted = [...groups].sort((a, b) => rank(b) - rank(a));
  const rows = sorted.flatMap(g => (g.Loads ?? []).map(l => [
    `${l.Name}${l.Count > 1 ? ` ×${l.Count}` : ''}`, g.Kind, kw(l.Draw_kW),
    total > 0 ? percent(num(l.Draw_kW) / total) : '-', `${rank(g) + 1}`, g.State]));
  return section('loads', 'Powered parts', `${count(rows.length)} parts`, false,
    h('p', { class: 'dim' }, 'Listed from the first to go short. Move a group up the power order above to keep it running; one part alone cannot be switched off.'),
    table(['Part', 'Group', 'Draw', 'Share', 'Order', 'Now'], rows),
    sorted[0] && rank(sorted[0]) < order.length && h('p', { class: 'warn' }, `If output falls, ${sorted[0].Kind.toLowerCase()} go short first.`));
}

// ---- Wrecks, crates and lifeboats ----

/** Wrecks, crates and lifeboats in the ship's system, nearest first, with what the ship can do about each. */
export function wreckSection(galaxy, system, entity, ctx) {
  const at = galaxy.shownTime(system), memo = new Map();
  const here = positionOf(entity, system, at, memo);
  const near = [...system.entities.values()]
    .filter(e => e.views.WreckView || e.views.CrateView || e.views.LifeboatView)
    .map(e => { const there = positionOf(e, system, at, memo); return { e, range: Math.hypot(there.x - here.x, there.y - here.y) }; })
    .sort((a, b) => a.range - b.range);
  if (!near.length) return null;
  const order = ($type, more, done) => ctx.send([{ $type, TargetEntityId: entity.id, ...more }], done);
  return section('wrecks', 'Wrecks and salvage nearby', `${near.length}`, false,
    near.map(({ e, range }) => {
      const w = e.views.WreckView, c = e.views.CrateView, b = e.views.LifeboatView;
      return h('div', { class: 'block ax-wreck', 'data-key': `w${e.id}` },
        h('span', { class: 'line' }, h('strong', null, e.name), h('span', { class: 'dim' }, distance(range))),
        w && [facts([
          ['Was', `${w.FormerShipName}, ${w.DesignName}${w.Organic ? ' (a creature)' : ''}`],
          ['Former owner', galaxy.factionName(w.FormerOwnerId) ?? (w.FormerOwnerId === ctx.factionId() ? 'Us' : `#${w.FormerOwnerId}`)],
          ['Died', date(time(w.DiedAt))],
          ['Mass', mass(w.MassKg)],
          ['Parts', `${count(w.IntactParts)} whole, ${count(w.BrokenParts)} broken`],
          ['Cargo', num(w.CargoKg) > 0 ? mass(w.CargoKg) : 'none'],
          ['Crew aboard', num(w.CrewAboard) > 0 && count(w.CrewAboard)],
          ['Heat', num(w.Heat) > 0 ? percent(w.Heat) : 'cold'],
        ]), bar(num(w.HullIntegrity), `Hull ${percent(w.HullIntegrity)}${w.Organic ? '' : num(w.HullIntegrity) >= 0.6 ? ', can be claimed' : ', too broken to claim'}`),
        h('p', { class: 'buttons' },
          h('button', { 'data-key': `tow${e.id}`, onclick: () => order('TowShipCommand', { ObjectId: e.id }, `${entity.name} goes to take it in tow.`) }, 'Tow'),
          h('button', { 'data-key': `salv${e.id}`, onclick: () => order('SalvageCommand', { Action: 'Salvage', ObjectId: e.id }, `${entity.name} starts stripping it.`) }, 'Salvage'),
          !w.Organic && num(w.HullIntegrity) >= 0.6 && h('button', { 'data-key': `claim${e.id}`, onclick: () => order('SalvageCommand', { Action: 'Claim', ObjectId: e.id }, 'A prize crew goes aboard.') }, 'Claim'),
          num(w.CargoKg) > 0 && h('button', { 'data-key': `coll${e.id}`, onclick: () => order('CollectCargoCommand', { SourceEntityId: e.id }, 'The shuttles go for its cargo.') }, 'Collect cargo'))],
        c && [facts([['Cargo', mass(c.CargoKg)], ['Gone on', date(time(c.ExpiresAt))]]),
          h('p', { class: 'buttons' }, h('button', { 'data-key': `crate${e.id}`, onclick: () => order('CollectCargoCommand', { SourceEntityId: e.id }, 'The shuttles go for the crate.') }, 'Collect'))],
        b && [facts([['Crew', count(b.Crew)], ['From', b.ShipName], ['Theirs', b.FactionId === ctx.factionId() ? 'Ours' : galaxy.factionName(b.FactionId) ?? `#${b.FactionId}`], ['Launched', date(time(b.LaunchedAt))]]),
          h('p', { class: 'buttons' }, h('button', { 'data-key': `rescue${e.id}`, onclick: () => order('SalvageCommand', { Action: 'Rescue', ObjectId: e.id }, b.FactionId === ctx.factionId() ? 'The shuttles go to rescue them.' : 'The shuttles go to take them aboard.') }, b.FactionId === ctx.factionId() ? 'Rescue' : 'Take prisoner'))]);
    }));
}

// ---- Cargo trips ----

function goodsOf(entity) {
  return (entity?.views.CargoStorageView?.Stores ?? []).flatMap(s => s.Items ?? []).filter(i => num(i.Units) > 0);
}

/**
 * Load, unload and trip orders for ships (one, or every ship of a fleet). A trip goes from one colony of ours to another; a ship
 * with a captain takes it as a goal (MoveGoodsCommand), one with an empty chair has it plotted (QueueMoveGoodsCommand).
 * Load and unload are for a colony in cargo range now.
 */
export function cargoTrips(galaxy, ships, ctx, key) {
  const colonies = galaxy.colonies().map(c => c.entity);
  if (!colonies.length || !ships.length) return null;
  const sk = `${key}src`, dk = `${key}dst`, ik = `${key}item`, uk = `${key}units`;
  const source = colonies.find(c => c.id === +field(sk)) ?? colonies[0];
  const dest = colonies.find(c => c.id === +field(dk)) ?? colonies.find(c => c !== source) ?? colonies[0];
  const items = goodsOf(source);
  const item = items.find(i => i.Id === +field(ik)) ?? items[0];
  const units = () => Math.floor(+field(uk, item ? String(item.Units) : '0'));
  const line = () => {
    if (!item || !(units() > 0)) { ctx.say('Choose the goods and how many.', true); return null; }
    return [{ CargoItemId: item.Id, Units: units() }];
  };
  const trip = () => {
    const lines = line();
    if (!lines) return;
    if (source.id === dest.id) { ctx.say('The trip needs two colonies.', true); return; }
    ctx.send(ships.map(s => ({ $type: s.CommanderId != null ? 'MoveGoodsCommand' : 'QueueMoveGoodsCommand', TargetEntityId: s.Id, SourceId: source.id, DestId: dest.id, Items: lines })),
      `${ships.length > 1 ? 'Each ship carries' : 'It carries'} ${count(units())} ${item.Name} from ${source.name} to ${dest.name}.`);
  };
  const at = colonyId => ctx.send(ships.map(s => ({ $type: 'LoadGoodsCommand', TargetEntityId: s.Id, ColonyId: colonyId, Items: line() })), `Loading at ${source.name}.`);
  const unload = () => {
    const held = ships.flatMap(s => goodsOf(galaxy.find(s.Id)?.entity)).find(i => i.Name === item?.Name);
    if (!held) { ctx.say('No ship holds that.', true); return; }
    ctx.send(ships.map(s => ({ $type: 'UnloadGoodsCommand', TargetEntityId: s.Id, ColonyId: dest.id, Items: [{ CargoItemId: (goodsOf(galaxy.find(s.Id)?.entity).find(i => i.Name === item.Name) ?? held).Id, Units: units() }] })), `Unloading at ${dest.name}.`);
  };
  const remember = k => e => { keep(k)(e); ctx.refresh(); };
  return [h('h5', null, 'Cargo trips'),
    h('div', { class: 'sf-grid' },
      h('label', null, 'From', select({ 'data-key': sk, value: String(source.id), onchange: e => { remember(sk)(e); delete form[ik]; } }, colonies.map(c => h('option', { value: c.id }, c.name)))),
      h('label', null, 'To', select({ 'data-key': dk, value: String(dest.id), onchange: remember(dk) }, colonies.map(c => h('option', { value: c.id }, c.name)))),
      h('label', null, 'Goods', items.length ? select({ 'data-key': ik, value: String(item?.Id ?? ''), onchange: e => { remember(ik)(e); delete form[uk]; } }, items.map(i => h('option', { value: i.Id }, `${i.Name} (${count(i.Units)})`))) : h('span', { class: 'dim' }, 'Nothing there')),
      h('label', null, 'Units', h('input', { 'data-key': uk, type: 'number', min: 1, step: 1, value: field(uk, item ? String(item.Units) : ''), oninput: keep(uk) }))),
    h('p', { class: 'buttons' },
      h('button', { class: 'primary', 'data-key': `${key}trip`, disabled: !item, onclick: trip }, 'Carry it there'),
      h('button', { 'data-key': `${key}load`, disabled: !item, title: 'The ship must be in cargo range of the source colony', onclick: () => line() && at(source.id) }, 'Load at source'),
      h('button', { 'data-key': `${key}unload`, disabled: !item, title: 'The ship must be in cargo range of the destination colony', onclick: unload }, 'Unload at destination'))];
}
