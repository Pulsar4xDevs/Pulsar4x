// Ground forces: armies, troop ships, raising armies and formations, battles and their after-action reports with the flat map
// (GroundForcesWindow, GroundBattleWindow, GroundSiegeWindow, GroundFormationBuilder, GroundAfterAction, GroundFlatMap).
// Everything is read with the `groundForces` and `groundClash` questions the desktop client asks.

import { h, render } from '../dom.js';
import { count, date, mass, words } from '../format.js';
import { floatingWindow, toolButton } from '../modules/combat.js';

const POSTURES = ['Attack', 'Defend', 'Withdraw'];
const SIDE_COLOURS = ['#5fb3ff', '#ff7a5f', '#ffd25f', '#8fe08f'];

/** The colours of water, of the ways over the ground, and of a group on water. */
const WATER = '#1d3f5c', WAYS = { Road: '#6b6455', Bridge: '#a08f6a', Ford: '#3d6f86' };

/** The groups of one clash at its last frame, on a canvas the size of its map, with the water and the ways on it. */
function drawFlatMap(canvas, clash) {
  const ctx = canvas.getContext('2d'), map = clash.Map;
  const width = map.Columns * map.CellM || 1, height = map.Rows * map.CellM || 1;
  const k = Math.min(canvas.width / width, canvas.height / height), cell = map.CellM * k;
  ctx.fillStyle = '#10161d';
  ctx.fillRect(0, 0, canvas.width, canvas.height);
  for (let i = 0; i < map.Columns * map.Rows; i++) {
    const colour = WAYS[map.Ways?.[i]] ?? (map.WaterDepthM?.[i] > 0 ? WATER : null);
    if (!colour) continue;
    ctx.fillStyle = colour;
    ctx.fillRect((i % map.Columns) * cell, canvas.height - (Math.floor(i / map.Columns) + 1) * cell, cell + 0.5, cell + 0.5);
  }
  ctx.strokeStyle = '#e0e0e0';
  ctx.beginPath();
  ctx.arc(clash.ObjectiveXM * k, canvas.height - clash.ObjectiveYM * k, Math.max(3, clash.ObjectiveRadiusM * k), 0, 2 * Math.PI);
  ctx.stroke();
  const last = clash.Frames[clash.Frames.length - 1] ?? [];
  clash.Groups.forEach((g, i) => {
    const f = last[i];
    if (!f || !f.OnMap) return;
    ctx.fillStyle = SIDE_COLOURS[g.Side % SIDE_COLOURS.length];
    ctx.globalAlpha = f.Withdrawn ? 0.35 : 1;
    ctx.fillRect(f.XM * k - 3, canvas.height - f.YM * k - 3, 6, 6);
  });
  ctx.globalAlpha = 1;
}

// ---- Whether an army gets to the place picked for it: the words of the desktop's MarchForecasts ----

const HOUR = 3600e3;
/** A .NET TimeSpan, "1.02:03:04.5", in milliseconds. */
export function spanMs(text) {
  const [, minus, days, hours, minutes, seconds] = /^(-)?(?:(\d+)\.)?(\d+):(\d+):([\d.]+)$/.exec(text ?? '') ?? [];
  return hours == null ? 0 : (minus ? -1 : 1) * (((+(days ?? 0) * 24 + +hours) * 60 + +minutes) * 60 + +seconds) * 1000;
}
const spanText = ms => {
  if (ms >= 47.5 * HOUR) return `${Math.round(ms / HOUR / 24)} days`;
  const hours = Math.max(1, Math.round(ms / HOUR));
  return hours === 1 ? 'an hour' : `${hours} hours`;
};
const about = ms => ms < HOUR ? 'less than an hour' : `about ${spanText(ms)}`;
const km = d => `${count(d)} km`;

/** Whether it gets there and when, what else there is to know, and the rest for a tooltip: { tone, line, more, tip }. */
export function marchText(m) {
  if (m.There) return { tone: 'dim', line: `It is at ${m.Goal} already.`, more: '', tip: '' };
  if (m.Refusal) return { tone: 'bad', line: m.Blocked ? `Can't get there: ${m.Blocked}.` : "Can't get there.", more: m.Refusal, tip: '' };
  const [asOf, leaves, arrives] = [m.AsOf, m.Leaves, m.Arrives].map(t => Date.parse(t)), takes = arrives - asOf, delay = spanMs(m.Delay), more = [];
  const way = m.SeaKm <= 0 ? km(m.Km) : m.Km < 1 ? `${km(m.SeaKm)} by sea with ${m.Flotilla}` : `${km(m.Km)} by land and ${km(m.SeaKm)} by sea with ${m.Flotilla}`;
  const dry = m.DryAfterKm, hungry = m.FoodEnds && Date.parse(m.FoodEnds);
  let line = `Arrives in ${about(takes)}, ${way}.`;
  if (dry != null) {
    line = dry < 1 ? `No fuel for the ${km(m.Km)}.` : `Out of fuel after ${count(dry)} of ${km(m.Km)}.`;
    if (delay < HOUR) line += ` It goes at walking pace all the same, and arrives in ${about(takes)}.`;
    else {
      const rest = m.CrawlKm > m.Km - dry - 1;
      line += ` Crawling ${rest ? (dry < 1 ? 'there' : 'the rest') : km(m.CrawlKm)} takes about ${spanText(spanMs(m.Crawl))}${rest ? '' : ', until it is refuelled on the way'}.`;
      more.push(`Arrives in ${about(takes)}${spanText(takes) === spanText(takes - delay) ? '' : ` (${spanText(takes - delay)} with enough fuel)`}.`);
    }
  } else if (m.RangeKm != null) more.push('The fuel lasts.');
  if (hungry) {
    const food = hungry - leaves < HOUR ? 'It has no food or water left.' : `Food and water run out after about ${spanText(hungry - leaves)}.`;
    if (dry == null) line += ` ${food}`; else more.push(food);
  } else more.push('Food and water last.');
  if (!m.GoalIsYours) more.push(`No refill at ${m.Goal} (not yours).`);

  const tip = [leaves > asOf + 60e3 ? `Sets out when it is ready on ${date(leaves)}, there on ${date(arrives)}.` : `There on ${date(arrives)}, by the ground and the climbs on the way.`];
  if (m.Flotilla) tip.push('The time is with that for going aboard and ashore, and for waiting for the flotilla.');
  if (m.RangeKm == null) tip.push('Nothing in it needs fuel on the march.');
  else {
    const full = Math.round(100 * m.TankShare);
    tip.push(!m.RefilledAt ? `It is not filled up before it sets out: its tanks are ${full}% full.` : m.TankShare > 0.99 ? `It is filled up at ${m.RefilledAt} before it sets out.` : `${m.RefilledAt} has too little fuel: it sets out with its tanks ${full}% full.`);
    tip.push(`Its fuel is good for ${km(m.RangeKm)}${m.TankerKg > 0 ? `, with the ${mass(m.TankerKg)} in its tankers` : ''}.`);
    if ((dry ?? m.Km + (m.RangeLeftKm ?? 0)) > m.RangeKm + 2) tip.push('A colony of ours that it is still near, or passes, fills it up once more on the way.');
    if (dry == null && m.RangeLeftKm != null) tip.push(`When it is there it has fuel for ${km(m.RangeLeftKm)} more.`);
  }
  if (m.SuppliesEnd) {
    const empty = Date.parse(m.SuppliesEnd);
    tip.push((empty - leaves < HOUR ? 'It has no supplies for food and water, and lives on carried rations' : `Its supplies of food and water last until ${date(empty)}, then it lives on carried rations`)
      + (hungry ? ` until ${date(hungry)}. After that its morale falls day by day.` : '.'));
  }
  tip.push(m.GoalIsYours ? `At ${m.Goal} it is filled up again from the stock there.` : `${m.Goal} is not ours, so it gets no fuel, food or supplies there.`, 'Enemies that it may meet on the way are not counted.');
  return { tone: dry != null || hungry ? 'warn' : 'good', line, more: more.join(' '), tip: tip.join('\n') };
}

/** How long a forecast is good for while the clock runs, and while it stands. */
const RUNNING_MS = 5000, PAUSED_MS = 30000;

export function install({ wire, send, say, factionId }) {
  const state = { forces: null, asked: 0, clash: null, raise: { site: '', army: '-1', name: 'Army', groups: {}, formations: {}, posture: 'Defend' }, formation: { name: '', groups: {} },
    // What is picked for each army: the place it is to march to, the flotilla, and the army it is to join.
    goals: new Map(), flotillas: new Map(), others: new Map(), marches: new Map(), asking: false };

  async function refresh(force = false) {
    if (!force && Date.now() - state.asked < 5000) return;
    state.asked = Date.now();
    try { state.forces = await wire.request('groundForces'); } catch (e) { say(e.message, true); }
  }
  /** Sends and asks again, so the window shows what came of it. */
  const order = async (commands, done) => { await send(commands, done); state.marches.clear(); await refresh(true); window_.body.shownKey = null; };

  /** The forecast for the place that is picked for an army; undefined while there is none yet. It is asked for beside the page, one at a time, and the last one stands until there is another. */
  function march(army) {
    const goal = state.goals.get(army.Id);
    if (goal == null) return null;
    const key = `${army.Id}:${goal}`;
    if (!state.marches.has(key)) state.marches.set(key, { asked: -Infinity, took: 0 });
    const entry = state.marches.get(key), now = performance.now();
    const good = entry.known === undefined ? 1000 : entry.asOf !== army.AsOf ? Math.max(RUNNING_MS, 20 * entry.took) : PAUSED_MS;
    if (!state.asking && now - entry.asked > good) {
      state.asking = true;
      Object.assign(entry, { asked: now, asOf: army.AsOf });
      wire.request('previewMarch', { ArmyId: army.Id, ColonyId: goal }).then(m => { entry.known = m; entry.failed = null; }, e => { entry.failed = e.message; })
        .finally(() => { entry.took = performance.now() - now; state.asking = false; draw(window_.body); });
    }
    return entry;
  }

  function marchLines(entry) {
    if (!entry) return null;
    if (!entry.known) return h('p', { class: 'dim' }, entry.failed ? `There is no forecast: ${entry.failed}` : 'Working out the march…');
    const { tone, line, more, tip } = marchText(entry.known);
    return [h('p', { class: tone, title: tip || null }, line), more ? h('p', { class: 'dim', title: tip || null }, more) : null];
  }

  async function openClash(battleId, clash) {
    try { state.clash = await wire.request('groundClash', { BattleId: battleId, Clash: clash }); } catch (e) { say(e.message, true); return; }
    window_.body.shownKey = null;
  }

  /** A list to pick one from, and the button that gives the order; why it cannot be given stands under them. */
  function pickAndOrder(a, picked, list, label, button, title, give, blocked = false) {
    const now = list.find(x => x.id === picked.get(a.Id)) ?? null;
    return [h('div', { class: 'b4-row' },
      h('select', { 'data-key': `${button}-${a.Id}`, 'aria-label': `${label} (${a.Name})`, onchange: e => { if (e.target.value) picked.set(a.Id, +e.target.value); else picked.delete(a.Id); draw(window_.body, true); } },
        h('option', { value: '' }, label), list.map(x => h('option', { value: x.id, selected: x === now }, x.name))),
      h('button', { 'data-key': `${button}!${a.Id}`, title, disabled: !now || !!now.refusal || blocked, onclick: () => give(now.id) }, button)),
    now?.refusal ? h('p', { class: 'dim' }, now.refusal) : null];
  }

  function orders(f, a) {
    const fights = a.BattleId >= 0 || a.AssaultId >= 0, sites = f.Sites.filter(s => s.BodyId === a.BodyId), forecast = fights ? null : march(a);
    const needs = `it needs ${a.SeaSeats} seats${a.SeaDeckKg > 0 ? ` and ${mass(a.SeaDeckKg)} of vehicle deck` : ''}`;
    return [
      h('div', { class: 'b4-row' },
        h('select', { 'data-key': `posture-${a.Id}`, 'aria-label': `Orders of ${a.Name}`, title: 'Attack: goes for the enemy, marches on after a victory, and storms a hostile colony that it reaches.\nDefend: digs in where it stands.\nWithdraw: breaks off a battle and goes home.',
          onchange: e => order([{ $type: 'SetArmyPostureCommand', TargetEntityId: a.Id, Posture: e.target.value }], 'Orders given.') },
        POSTURES.map(p => h('option', { value: p, selected: p === a.Posture }, p))),
        !fights && !a.Aboard && !a.HasArmyAboard && a.Ships.length ? h('select', { 'data-key': `ship-${a.Id}`, 'aria-label': `Ship for ${a.Name}`, onchange: e => e.target.value && order([{ $type: 'EmbarkArmyCommand', TargetEntityId: +e.target.value, ArmyId: a.Id }], 'Embarking.') },
          h('option', { value: '' }, 'Embark on…'), a.Ships.map(s => h('option', { value: s.ShipId, disabled: !!s.Refusal, title: s.Refusal }, s.Name))) : null,
        h('button', { disabled: fights || a.Aboard || a.HasArmyAboard, title: 'Its soldiers go back to the people of their colony.', onclick: () => { if (confirm(`Disband ${a.Name}?`)) order([{ $type: 'DisbandArmyCommand', TargetEntityId: a.Id }], 'Disbanded.'); } }, 'Disband')),
      !fights && sites.length ? [pickAndOrder(a, state.goals, sites.map(s => ({ id: s.ColonyId, name: `${s.Name}${s.Yours ? '' : ' (foreign)'}`, refusal: '' })),
        'March to…', 'March', a.Aboard ? 'Its flotilla takes it there, or to the shore from which it can march there.' : `It goes there by land. Where only the sea leads there, a free flotilla with room for it takes it across: ${needs}. If it meets an enemy army on the way, they fight.`,
        id => order([{ $type: 'MarchArmyCommand', TargetEntityId: a.Id, ColonyId: id }], 'Marching.'), !!forecast?.known?.Refusal), marchLines(forecast)] : null,
      !fights && a.Others.length ? pickAndOrder(a, state.others, a.Others.map(o => ({ id: o.ArmyId, name: o.Name, refusal: o.Refusal })), 'Reinforce…', 'March and join',
        'It goes there by land, and after the other army when that moves. There its groups join that army, which keeps its name and orders. Another order calls it off.',
        id => order([{ $type: 'ReinforceArmyCommand', TargetEntityId: a.Id, ArmyId: id }], 'Marching to join.')) : null,
      a.Aboard ? [h('button', { disabled: !!a.NoLanding, title: 'It goes ashore where its flotilla is, and then the flotilla is free. That takes some hours.', onclick: () => order([{ $type: 'LeaveFlotillaCommand', TargetEntityId: a.Id }], 'Going ashore.') }, 'Disembark'),
        a.NoLanding ? h('p', { class: 'dim' }, a.NoLanding) : null]
        : fights ? null
          : a.FlotillaId >= 0 ? h('button', { title: 'The army stops where it is, and the flotilla is free.', onclick: () => order([{ $type: 'LeaveFlotillaCommand', TargetEntityId: a.Id }], 'The crossing is cancelled.') }, 'Cancel the crossing')
            : a.Flotillas.length ? pickAndOrder(a, state.flotillas, a.Flotillas.map(x => ({ id: x.Id, name: `${x.Name} (${x.Seats} seats${x.DeckKg > 0 ? `, ${mass(x.DeckKg)} of deck` : ''})`, refusal: x.Refusal })), 'Flotilla…', 'Go aboard',
              `It goes aboard and stays there until we send it somewhere or put it ashore: ${needs}. A march across the sea does this by itself.`, id => order([{ $type: 'BoardFlotillaCommand', TargetEntityId: a.Id, FlotillaId: id }], 'Going aboard.')) : null,
    ];
  }

  function armies(f) {
    const joins = a => f.Armies.find(x => x.Id === a.ReinforcesId)?.Name;
    return h('details', { 'data-key': 'armies', open: true }, h('summary', null, `Armies (${f.Armies.length})`),
      f.Armies.length ? h('ul', { class: 'b4-list' }, f.Armies.map(a => h('li', null,
        h('div', { class: 'b4-row' }, h('strong', null, a.Name), h('span', { class: 'dim' }, ` ${a.BodyName}`), h('span', null, ` strength ${a.Strength}, ${a.Fit} fit`), a.Ferry ? h('span', { class: 'warn' }, a.Ferry) : null),
        h('p', { class: 'dim' }, a.Doing, '.', a.ReadyAt ? ` Ready ${date(Date.parse(a.ReadyAt))}.` : '', joins(a) ? ` Joins ${joins(a)}.` : '', a.Going ? ` ${a.Going}` : ''),
        h('p', { class: 'dim' }, a.Groups.map(g => `${g.Count} × ${g.Name}`).join(', ')),
        h('p', { class: 'dim' }, a.DeckKg > 0 ? `Sails ${count(a.KmPerDay)} km a day. Room for ${a.Seats} soldiers and ${mass(a.DeckKg)} of vehicles and guns.`
          : `Marches ${count(a.KmPerDay)} km a day over open, level ground.${a.Seats > 0 ? ` Its transports have ${a.Seats} seats for ${a.OnFoot} on foot.` : ''}`),
        a.Yours ? orders(f, a) : null)))
        : h('p', { class: 'empty' }, 'No armies.'));
  }

  function troopShips(f) {
    return h('details', { 'data-key': 'ships' }, h('summary', null, `Troops aboard ships (${f.TroopShips.length})`),
      f.TroopShips.length ? h('ul', { class: 'b4-list' }, f.TroopShips.map(s => h('li', null,
        h('div', { class: 'b4-row' }, h('strong', null, s.Name), h('span', null, ` strength ${s.Strength}`), h('span', { class: 'dim' }, ` ${Math.round(s.TakenKg / 1000)}/${Math.round(s.RoomKg / 1000)} t`)),
        h('p', { class: 'dim' }, s.Doing, s.BodyId < 0 && s.NoLanding ? ` ${s.NoLanding}` : ''),
        h('div', { class: 'b4-row' },
          s.Landings.length ? h('select', {
            onchange: e => {
              const [kind, i] = e.target.value.split(':'), place = s.Landings[+i];
              if (place) order([{ $type: kind === 'drop' ? 'DropPodAssaultCommand' : 'LandTroopsCommand', TargetEntityId: s.ShipId, LatitudeDeg: place.LatitudeDeg, LongitudeDeg: place.LongitudeDeg }], kind === 'drop' ? 'Pods away.' : 'Landing.');
            },
          }, h('option', { value: '' }, `Send down to ${s.BodyName}…`),
          s.Landings.map((p, i) => [
            h('option', { value: `land:${i}`, disabled: !!p.LandRefusal, title: p.LandRefusal }, `Land at ${p.Name}`),
            h('option', { value: `drop:${i}`, disabled: !!p.DropRefusal, title: p.DropRefusal }, `Drop pods on ${p.Name} (${Math.round(p.DropLoss * 100)}% loss)`)])) : null,
          s.Targets.length ? h('select', { onchange: e => e.target.value && order([{ $type: 'BoardShipCommand', TargetEntityId: s.ShipId, ShipId: +e.target.value }], 'Boarding.') },
            h('option', { value: '' }, 'Board…'), s.Targets.map(t => h('option', { value: t.ShipId, disabled: !!t.Refusal, title: t.Refusal }, `${t.Name} (${Math.round(t.DistanceKm)} km)`))) : null))))
        : h('p', { class: 'empty' }, 'No troops aboard ships.'));
  }

  function raising(f) {
    const own = f.Sites.filter(s => s.Yours), r = state.raise;
    // One that waits for research is shown, and says for what; one that waits for a tech that we do not know of is not.
    const groups = f.GroupDesigns.filter(g => !g.Flies && !g.Deleted && !g.OutOfSight && !g.Obsolete), wanting = x => groups.find(g => g.Locked && x.AllGroups[g.Id] > 0)?.Locked ?? '';
    const formations = f.Formations.filter(x => Object.keys(x.AllGroups).every(id => groups.some(g => g.Id === id)));
    if (!own.some(s => String(s.ColonyId) === r.site)) r.site = own[0] ? String(own[0].ColonyId) : '';
    const takers = f.Armies.filter(a => a.Yours && String(a.TakesGroupsAtId) === r.site), army = takers.find(a => String(a.Id) === r.army);
    if (!army) r.army = '-1';
    const counts = (into, list, locked) => list.map(g => h('label', { class: 'b4-count', title: locked(g) || null }, g.Name, g.Yours ? ' (ours)' : '', locked(g) ? h('span', { class: 'dim' }, ' (needs research)') : null,
      h('input', { type: 'number', min: 0, value: locked(g) ? 0 : into[g.Id] ?? 0, disabled: !!locked(g), onchange: e => { into[g.Id] = Math.max(0, Math.round(+e.target.value) || 0); } })));
    const chosen = (from, list, locked) => Object.fromEntries(list.filter(g => from[g.Id] > 0 && !locked(g)).map(g => [g.Id, from[g.Id]])), lockOf = g => g.Locked;
    return [
      h('details', { 'data-key': 'raise' }, h('summary', null, 'Raise an army'),
        own.length ? h('form', {
          class: 'b4-form',
          onsubmit: e => {
            e.preventDefault();
            const command = { $type: 'RaiseArmyCommand', TargetEntityId: +r.site, Name: r.name || 'Army', Groups: chosen(r.groups, groups, lockOf), Formations: chosen(r.formations, formations, wanting), Posture: r.posture, ForArmyId: +r.army };
            if (!Object.keys(command.Groups).length && !Object.keys(command.Formations).length) { say('Choose at least one group.', true); return; }
            order([command], army ? `The groups are mustering for ${army.Name}.` : 'The army is mustering.');
          },
        },
        h('select', { 'data-key': 'raise-site', 'aria-label': 'Where it is raised', onchange: e => { r.site = e.target.value; draw(window_.body, true); } }, own.map(s => h('option', { value: s.ColonyId, selected: String(s.ColonyId) === r.site }, `${s.Name} (${s.TrainedSoldiers} trained, ${s.PeopleToSpare} to spare)`))),
        h('select', { 'data-key': 'raise-for', 'aria-label': 'What the groups are for', title: 'A new army, or one of ours that stands at this colony. When the groups are ready they join it, and follow it when it has left.', onchange: e => { r.army = e.target.value; draw(window_.body, true); } },
          h('option', { value: '-1' }, 'For a new army'), takers.map(a => h('option', { value: a.Id, selected: a === army }, `For ${a.Name}`))),
        army ? null : h('input', { value: r.name, maxlength: 40, 'aria-label': 'Army name', oninput: e => { r.name = e.target.value; } }),
        army ? null : h('select', { 'aria-label': 'Its orders', onchange: e => { r.posture = e.target.value; } }, POSTURES.map(p => h('option', { value: p, selected: p === r.posture }, p))),
        counts(r.formations, formations, wanting), counts(r.groups, groups, lockOf),
        h('button', { class: 'primary', type: 'submit' }, army ? `Add to ${army.Name}` : 'Raise')) : h('p', { class: 'empty' }, 'We have no colony to raise an army at.')),
      h('details', { 'data-key': 'formations' }, h('summary', null, `Formations (${f.Formations.length})`),
        h('ul', { class: 'b4-list' }, f.Formations.map(x => h('li', null, h('strong', null, x.Name), ' ',
          h('span', { class: 'dim' }, Object.entries(x.AllGroups).map(([id, n]) => `${n} × ${f.GroupDesigns.find(g => g.Id === id)?.Name ?? id}`).join(', ')),
          x.Yours ? h('button', { class: 'link', onclick: () => order([{ $type: 'DeleteGroundFormationCommand', TargetEntityId: factionId(), Id: x.Id }], 'Formation forgotten.') }, 'Delete') : null))),
        h('form', {
          class: 'b4-form',
          onsubmit: e => {
            e.preventDefault();
            const chosen = Object.fromEntries(Object.entries(state.formation.groups).filter(([, n]) => n > 0));
            if (!state.formation.name || !Object.keys(chosen).length) { say('Name the formation and give it a group.', true); return; }
            order([{ $type: 'SaveGroundFormationCommand', TargetEntityId: factionId(), Formation: { Id: '', Name: state.formation.name, Groups: chosen, Formations: {} } }], 'Formation saved.');
          },
        }, h('input', { placeholder: 'New formation name', value: state.formation.name, oninput: e => { state.formation.name = e.target.value; } }),
        counts(state.formation.groups, groups, () => ''), h('button', { type: 'submit' }, 'Save formation'))),
      f.GroupDesigns.some(g => g.Yours && !g.Deleted) ? h('details', { 'data-key': 'groups' }, h('summary', null, 'Our groups'),
        h('ul', { class: 'b4-list' }, f.GroupDesigns.filter(g => g.Yours && !g.Deleted).map(g => h('li', null, h('strong', null, g.Name), h('span', { class: 'dim' }, ` ${g.People} people, ${mass(g.KitKg)} of arms and vehicles${g.Obsolete ? ', obsolete' : ''}`), ' ',
          h('button', { class: 'link', title: 'No more of an obsolete group is raised, and it can be brought back.', onclick: () => order([{ $type: 'SetGroundGroupObsoleteCommand', TargetEntityId: factionId(), GroupId: g.Id, Obsolete: !g.Obsolete }], g.Obsolete ? 'Back in use.' : 'Marked obsolete.') }, g.Obsolete ? 'Back in use' : 'Obsolete'))))) : null,
    ];
  }

  function battles(f) {
    return h('details', { 'data-key': 'battles', open: true }, h('summary', null, `Battles (${f.Battles.length})`),
      f.Battles.length ? h('ul', { class: 'b4-list' }, f.Battles.map(b => h('li', null,
        h('div', { class: 'b4-row' }, h('strong', null, b.Name), h('span', { class: b.Over ? 'dim' : 'warn' }, ` ${b.State}`)),
        h('p', { class: 'dim' }, `${b.BodyName}: ${b.SideNames.join(' against ')}`, b.Next ? `, next clash ${date(Date.parse(b.Next))}` : ''),
        b.Notes.map(n => h('p', { class: 'dim' }, n)),
        h('ol', null, b.Clashes.map(c => h('li', null, h('button', { class: 'link', onclick: () => openClash(b.Id, c.Index) }, `${date(Date.parse(c.Opened))}`), ` ${c.Text}`))),
        !b.Over ? h('select', { onchange: e => e.target.value && order([{ $type: 'SupportGroundBattleCommand', TargetEntityId: +e.target.value, BattleId: b.Id }], 'Fleet supports the battle.') },
          h('option', { value: '' }, 'Support from orbit with…'), f.Fleets.filter(x => x.CanSupport && x.SystemId === b.SystemId).map(x => h('option', { value: x.Id }, x.Name))) : null)))
        : h('p', { class: 'empty' }, 'No ground battles.'),
      f.Sieges.length ? h('p', { class: 'dim' }, `Sieges: ${f.Sieges.map(s => s.Name ?? s.ColonyName ?? '').filter(Boolean).join(', ')}`) : null);
  }

  function afterAction(c) {
    if (!c) return null;
    const canvas = h('canvas', { class: 'b4-flatmap', width: 360, height: 240, 'aria-label': 'Where the groups stood at the end of the clash' });
    drawFlatMap(canvas, c);
    return h('details', { 'data-key': 'aar', open: true }, h('summary', null, `After action: clash ${c.Clash + 1}`),
      c.Reason ? h('p', { class: 'warn' }, c.Reason) : null,
      c.Map.Columns ? canvas : null,
      c.Report.map(side => h('div', null, h('h3', null, side.Name),
        h('table', null, h('thead', null, h('tr', null, ['Group', 'Fired', 'Hits', 'Out', 'Note'].map(t => h('th', null, t)))),
          h('tbody', null, side.Groups.map(g => h('tr', null, h('td', null, g.Name), h('td', null, g.Fired), h('td', null, g.Hits), h('td', null, g.PeopleOut + g.VehiclesOut), h('td', null, g.Note))))))),
      h('ul', { class: 'log' }, c.Log.slice(-60).map(l => h('li', null, h('span', { class: 'kind' }, `beat ${l.Beat}`), ' ', l.Text))),
      h('button', { onclick: () => { state.clash = null; window_.body.shownKey = null; } }, 'Close report'));
  }

  /** What changes with every step of the clock is not shown, and must not rebuild the page under the pointer. */
  const shown = (key, value) => key === 'AsOf' || key === 'Progress' || key === 'Route' ? undefined : value;

  function draw(body, afresh) {
    const f = state.forces;
    for (const a of f?.Armies ?? []) if (a.Yours) march(a);
    if (afresh) body.shownKey = null;
    render(body, JSON.stringify([f, state.clash?.BattleId, state.clash?.Clash, [...state.goals].map(([id, goal]) => { const m = state.marches.get(`${id}:${goal}`); return m?.known ? marchText(m.known) : m?.failed; })], shown), () => !f ? h('p', { class: 'empty' }, 'Asking…')
      : f.Reason && !f.Armies.length && !f.Sites.length ? h('p', { class: 'empty' }, f.Reason)
        : [h('button', { onclick: () => { refresh(true).then(() => { body.shownKey = null; }); } }, 'Refresh'),
          afterAction(state.clash), battles(f), armies(f), troopShips(f), raising(f),
          f.Flights.length ? h('p', { class: 'dim' }, `In flight: ${f.Flights.map(x => `${x.Name} to ${x.BodyName} (${words(x.Doing)})`).join(', ')}`) : null]);
  }

  const window_ = floatingWindow('b4-ground', 'Ground forces', body => { refresh().then(() => draw(body)); });
  toolButton('Ground forces', () => window_.toggle());
}
