// Tactical combat: a fire-control summary per ship with its ammunition, a combat and missile timeline, quick fleet orders
// (the server's CombatAndStandingOrdersView turns each into game commands), and a unit-by-unit breakdown of the ground
// forces with how ready the fleets in orbit are to support or bombard.

import { h, render } from '../dom.js';
import { date, distance, percent, words } from '../format.js';
import { floatingWindow, toolButton } from '../modules/combat.js';

/** The timeline's categories, the first that matches a line wins. */
export const CATEGORIES = [
  ['destroyed', /destroy|wreck|lost with|killed|scuttl/i],
  ['intercepted', /intercept|point defen|shot down/i],
  ['missile', /missile|launch|salvo|ordnance|torpedo/i],
  ['damage', /damage|breach|armou?r|hull|injur/i],
  ['hit', /\bhit|struck|fire|shot|weapon|beam|railgun|laser/i],
  ['ground', /ground|army|battle|bombard|boarding|board|landing|siege/i],
  ['contact', /contact|detect|sensor|sight/i],
];

export function categoryOf(text) {
  return CATEGORIES.find(([, re]) => re.test(text))?.[0] ?? null;
}

function ownShips(galaxy) {
  const found = [];
  for (const system of galaxy.systems.values())
    for (const entity of system.entities.values())
      if (entity.relation === 'Owned' && entity.kind === 'Ship') found.push({ system, entity });
  return found.sort((a, b) => a.entity.name.localeCompare(b.entity.name));
}

/** Rounds in the magazines, room for them, and missiles in the holds, over all the ship's weapons. */
function ammunition(fcv) {
  let current = 0, size = 0;
  for (const w of fcv.Weapons) { current += w.MagazineCurrent; size += w.MagazineSize; }
  const stored = fcv.Ordnance.reduce((sum, o) => sum + Number(o.Stored), 0);
  return { current, size, stored };
}

function ammoBar(current, size) {
  if (size <= 0) return h('span', { class: 'dim' }, 'no magazines');
  const share = current / size;
  return h('span', { class: 'ct-ammo' },
    h('progress', { class: share < 0.25 ? 'ct-low' : null, max: size, value: current }),
    h('span', { class: share < 0.25 ? 'bad' : 'dim' }, ` ${current}/${size}`));
}

function fireControlSummary(galaxy, send, actions) {
  const ships = ownShips(galaxy).filter(s => s.entity.views.FireControlView);
  const contacts = system => [...system.entities.values()].filter(e => e.views.ContactView && e.relation !== 'Owned');
  return {
    key: () => JSON.stringify(ships.map(s => [s.entity.id, s.entity.views.FireControlView, contacts(s.system).map(c => c.id)])),
    build: () => ships.length ? ships.map(({ system, entity }) => {
      const v = entity.views.FireControlView, ammo = ammunition(v);
      const engaging = v.FireControls.filter(fc => fc.IsEngaging).length;
      const aimed = v.FireControls.filter(fc => fc.TargetId != null);
      const targets = contacts(system);
      return h('details', { 'data-key': `ct-fc${entity.id}`, open: true, class: 'ct-ship' },
        h('summary', null, h('strong', null, entity.name), h('span', { class: 'dim' }, ` ${system.name}`),
          h('span', { class: engaging ? 'warn' : 'dim' }, ` ${engaging}/${v.FireControls.length} firing`),
          ' ', ammoBar(ammo.current, ammo.size),
          ammo.stored ? h('span', { class: 'dim' }, `, ${ammo.stored} in the holds`) : null,
          h('button', { class: 'link', onclick: () => actions.goTo(system.id, entity.id) }, 'Show')),
        h('div', { class: 'b4-row' },
          h('button', {
            disabled: !aimed.length,
            onclick: () => send(aimed.map(fc => ({ $type: 'SetFireModeCommand', TargetEntityId: entity.id, FireControlId: fc.Id, OpenFire: true })), 'All fire controls open fire.'),
          }, 'All open fire'),
          h('button', {
            disabled: !engaging,
            onclick: () => send(v.FireControls.filter(fc => fc.IsEngaging).map(fc => ({ $type: 'SetFireModeCommand', TargetEntityId: entity.id, FireControlId: fc.Id, OpenFire: false })), 'All fire controls cease fire.'),
          }, 'All cease fire'),
          targets.length && v.FireControls.length ? h('select', {
            'data-key': `ct-all${entity.id}`,
            onchange: e => e.target.value && send(v.FireControls.map(fc => ({ $type: 'SetFireControlTargetCommand', TargetEntityId: entity.id, FireControlId: fc.Id, TargetId: +e.target.value })), 'Every fire control has the target.'),
          }, h('option', { value: '' }, 'Every fire control at…'), targets.map(t => h('option', { value: t.id }, t.name))) : null),
        h('table', { class: 'ct-table' },
          h('thead', null, h('tr', null, ['Fire control', 'Target', 'Status', 'Lock range', 'Weapons', 'Ammunition', 'Ordnance', 'Mode'].map(t => h('th', null, t)))),
          h('tbody', null, v.FireControls.map(fc => {
            const weapons = v.Weapons.filter(w => w.FireControlId === fc.Id);
            const current = weapons.reduce((s, w) => s + w.MagazineCurrent, 0), size = weapons.reduce((s, w) => s + w.MagazineSize, 0);
            const loaded = [...new Set(weapons.filter(w => w.OrdnanceName).map(w => `${w.OrdnanceName} (${w.OrdnanceStored})`))];
            const status = fc.Locked ? 'locked' : fc.BelowHorizon ? 'below horizon' : fc.HasContact ? 'tracking' : fc.TargetId != null ? 'no contact' : 'idle';
            return h('tr', null,
              h('td', null, fc.Name),
              h('td', null, h('select', {
                'data-key': `ct-t${entity.id}${fc.Id}`,
                onchange: e => e.target.value && send([{ $type: 'SetFireControlTargetCommand', TargetEntityId: entity.id, FireControlId: fc.Id, TargetId: +e.target.value }], 'Target assigned.'),
              }, h('option', { value: '' }, fc.TargetName ?? 'None'), targets.filter(t => t.id !== fc.TargetId).map(t => h('option', { value: t.id }, t.name)))),
              h('td', { class: fc.Locked ? 'good' : fc.TargetId != null ? 'warn' : 'dim' }, status),
              h('td', null, fc.LockRange_m > 0 ? distance(fc.LockRange_m) : '–'),
              h('td', null, weapons.length ? weapons.map(w => w.Name).join(', ') : h('span', { class: 'dim' }, 'none')),
              h('td', null, ammoBar(current, size)),
              h('td', null, loaded.length ? loaded.join(', ') : '–'),
              h('td', null, h('button', {
                class: fc.IsEngaging ? '' : 'primary', disabled: fc.TargetId == null,
                onclick: () => send([{ $type: 'SetFireModeCommand', TargetEntityId: entity.id, FireControlId: fc.Id, OpenFire: !fc.IsEngaging }], fc.IsEngaging ? 'Ceasing fire.' : 'Opening fire.'),
              }, fc.IsEngaging ? 'Cease fire' : 'Open fire')));
          }))),
        v.Weapons.some(w => !w.FireControlId) ? h('p', { class: 'warn' }, `Not on a fire control: ${v.Weapons.filter(w => !w.FireControlId).map(w => w.Name).join(', ')}`) : null,
        v.PointDefence ? h('p', { class: 'dim' }, `Point defence ${words(String(v.PointDefence.Mode))}, ${v.PointDefence.Mounts} mounts, ${v.PointDefence.InterceptorsInFlight} interceptors in flight.`) : null);
    }) : h('p', { class: 'empty' }, 'None of our ships has a fire control.'),
  };
}

/** The faction's combat lines and every ship's log, newest first. */
function timelineLines(galaxy, factionId) {
  const lines = [];
  for (const l of galaxy.log) {
    const text = `${l.EventType ?? ''} ${l.Message ?? ''}`;
    const category = categoryOf(text);
    if (category) lines.push({ at: l.at, category, ship: l.EntityId, shipName: l.EntityName ?? '', text: l.Message || l.EntityName || words(l.EventType),
      incoming: l.TargetFactionId != null && l.TargetFactionId === factionId(), system: l.SystemId, entity: l.EntityId });
  }
  for (const { system, entity } of ownShips(galaxy))
    for (const l of entity.views.ShipLogView?.Lines ?? []) {
      const category = categoryOf(`${l.Kind} ${l.Text}`);
      if (category) lines.push({ at: Date.parse(l.At), category, ship: entity.id, shipName: entity.name, text: l.Text, system: system.id, entity: entity.id });
    }
  return lines.sort((a, b) => b.at - a.at);
}

const QUICK_TARGETS = {
  none: () => [],
  'optional-body': (galaxy, fleet) => bodiesOf(galaxy, fleet),
  body: (galaxy, fleet) => bodiesOf(galaxy, fleet),
  colony: galaxy => galaxy.colonies().map(({ system, entity }) => ({ id: entity.id, name: `${entity.name} (${system.name})` })),
  ship: (galaxy, fleet) => galaxy.fleets.flatMap(function walk(f) { return [f, ...(f.SubFleets ?? []).flatMap(walk)]; })
    .filter(f => f.Id !== fleet?.Id && f.FlagshipId != null).map(f => ({ id: f.FlagshipId, name: `${f.Name} (${f.FlagshipName ?? 'flagship'})` })),
};

function bodiesOf(galaxy, fleet) {
  const system = fleet && galaxy.systems.get(fleet.SystemId);
  if (!system) return [];
  return [...system.entities.values()].filter(e => e.views.BodyView).map(e => ({ id: e.id, name: e.name }))
    .sort((a, b) => a.name.localeCompare(b.name));
}

async function planQuickOrder(request) {
  const response = await fetch('/api/quick-orders/plan', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(request) });
  if (!response.ok) throw new Error(`The server would not plan that order (${response.status}).`);
  return response.json();
}

export function install({ galaxy, wire, send, say, actions, factionId }) {
  const state = {
    filters: new Set(CATEGORIES.map(([c]) => c)), ship: '', search: '',
    templates: null, fleet: '', template: 'survey-system', target: '', results: new Map(), busy: false,
    forces: null, asked: 0, clashes: new Map(),
  };

  const fc = floatingWindow('ct-fire', 'Fire control summary', body => {
    const view = fireControlSummary(galaxy, send, actions);
    render(body, view.key(), view.build);
  });

  const timeline = floatingWindow('ct-timeline', 'Combat timeline', body => {
    const all = timelineLines(galaxy, factionId);
    const wanted = state.search.toLowerCase();
    const shown = all.filter(l => state.filters.has(l.category) && (!state.ship || String(l.ship) === state.ship)
      && (!wanted || `${l.category} ${l.shipName} ${l.text}`.toLowerCase().includes(wanted))).slice(0, 300);
    const counts = Object.fromEntries(CATEGORIES.map(([c]) => [c, all.filter(l => l.category === c).length]));
    const ships = [...new Map(all.filter(l => l.ship != null).map(l => [l.ship, l.shipName || `#${l.ship}`])).entries()];
    render(body, JSON.stringify([[...state.filters], state.ship, wanted, counts, shown.map(l => [l.at, l.text])]), () => [
      h('div', { class: 'b4-row ct-chips' }, CATEGORIES.map(([c]) => h('label', { class: `ct-chip ct-${c}` },
        h('input', { type: 'checkbox', checked: state.filters.has(c), onchange: e => { if (e.target.checked) state.filters.add(c); else state.filters.delete(c); body.shownKey = null; } }),
        ` ${words(c)} (${counts[c]})`))),
      h('div', { class: 'b4-row' },
        h('select', { 'data-key': 'ct-ship', onchange: e => { state.ship = e.target.value; body.shownKey = null; } },
          h('option', { value: '' }, 'Every ship'), ships.map(([id, name]) => h('option', { value: id, selected: String(id) === state.ship }, name))),
        h('input', { type: 'search', 'data-key': 'ct-search', placeholder: 'Search', value: state.search, oninput: e => { state.search = e.target.value; body.shownKey = null; } }),
        h('span', { class: 'dim' }, `${shown.length} of ${all.length}`)),
      shown.length ? h('ol', { class: 'ct-timeline' }, shown.map(l => h('li', { class: `ct-${l.category}${l.incoming ? ' b4-incoming' : ''}` },
        h('time', null, date(l.at)), h('span', { class: 'ct-tag' }, words(l.category)),
        l.shipName ? h('strong', null, l.shipName) : null, h('span', { class: 'what' }, l.text),
        l.system ? h('button', { class: 'link', onclick: () => actions.goTo(l.system, l.entity) }, 'Show') : null)))
        : h('p', { class: 'empty' }, 'No hits, missiles or losses to show.'),
    ]);
  });

  const quick = floatingWindow('ct-quick', 'Fleet quick orders', body => {
    if (!state.templates) {
      state.templates = [];
      fetch('/api/quick-orders').then(r => r.json()).then(list => { state.templates = list; body.shownKey = null; }).catch(e => say(e.message, true));
    }
    const fleets = galaxy.fleets.flatMap(function walk(f) { return [f, ...(f.SubFleets ?? []).flatMap(walk)]; });
    if (!fleets.some(f => String(f.Id) === state.fleet)) state.fleet = fleets[0] ? String(fleets[0].Id) : '';
    const fleet = fleets.find(f => String(f.Id) === state.fleet);
    const template = state.templates.find(t => t.Id === state.template) ?? state.templates[0];
    const targets = template ? QUICK_TARGETS[template.Target]?.(galaxy, fleet) ?? [] : [];
    if (!targets.some(t => String(t.id) === state.target)) state.target = template?.Target === 'optional-body' || !targets[0] ? '' : String(targets[0].id);
    const result = fleet && state.results.get(fleet.Id);

    const apply = async () => {
      if (!fleet || !template || state.busy) return;
      state.busy = true; body.shownKey = null;
      try {
        const plan = await planQuickOrder({ Template: template.Id, FleetId: fleet.Id, TargetId: state.target ? +state.target : -1, Existing: fleet.StandingOrders ?? [] });
        if (plan.Refusal) { state.results.set(fleet.Id, { ok: false, text: plan.Refusal }); say(plan.Refusal, true); return; }
        for (const command of plan.Commands) {
          const answer = await wire.request('command', command);
          if (!answer.Accepted) {
            const why = answer.RejectionReason || 'The order was refused.';
            state.results.set(fleet.Id, { ok: false, text: `${template.Name}: ${why}` });
            say(why, true);
            return;
          }
        }
        state.results.set(fleet.Id, { ok: true, text: plan.Status });
        say(`${fleet.Name}: ${plan.Status}`);
      } catch (e) { state.results.set(fleet.Id, { ok: false, text: e.message }); say(e.message, true); }
      finally { state.busy = false; body.shownKey = null; }
    };

    render(body, JSON.stringify([state.templates.length, fleets.map(f => [f.Id, f.Goal, f.Orders, f.StandingOrders]), state.fleet, state.template, state.target, targets.length, result, state.busy]), () => !fleets.length
      ? h('p', { class: 'empty' }, 'We have no fleets.')
      : [
        h('div', { class: 'b4-row' },
          h('select', { 'data-key': 'ct-fleet', 'aria-label': 'Fleet', onchange: e => { state.fleet = e.target.value; body.shownKey = null; } },
            fleets.map(f => h('option', { value: f.Id, selected: String(f.Id) === state.fleet }, f.Name)))),
        h('div', { class: 'ct-templates' }, state.templates.map(t => h('button', {
          class: t.Id === template?.Id ? 'primary' : '', title: t.Description,
          onclick: () => { state.template = t.Id; body.shownKey = null; },
        }, t.Name))),
        template ? h('p', { class: 'dim' }, template.Description) : null,
        h('div', { class: 'b4-row' },
          template && template.Target !== 'none' ? h('select', { 'data-key': 'ct-target', 'aria-label': 'Target', onchange: e => { state.target = e.target.value; body.shownKey = null; } },
            template.Target === 'optional-body' ? h('option', { value: '' }, 'The whole system') : null,
            targets.map(t => h('option', { value: t.id, selected: String(t.id) === state.target }, t.name))) : null,
          h('button', { class: 'primary', disabled: state.busy || !template || (template.Target !== 'none' && template.Target !== 'optional-body' && !state.target), onclick: apply },
            state.busy ? 'Giving the order…' : 'Give order')),
        result ? h('p', { class: result.ok ? 'good' : 'bad' }, result.text) : null,
        fleet ? h('div', { class: 'b4-card' },
          h('h3', null, `${fleet.Name} now`),
          h('p', null, fleet.Goal ? `${fleet.Goal.Name}: ${words(String(fleet.Goal.Status))}${fleet.Goal.Message ? `, ${fleet.Goal.Message}` : ''}` : h('span', { class: 'dim' }, 'No goal.')),
          (fleet.Orders ?? []).length ? h('ol', null, fleet.Orders.map(o => h('li', { class: o.IsRunning ? 'warn' : o.IsFinished ? 'dim' : null }, o.Name, o.Details ? h('span', { class: 'dim' }, ` ${o.Details}`) : null))) : h('p', { class: 'dim' }, 'No orders queued.'),
          h('h3', null, 'Standing orders'),
          (fleet.StandingOrders ?? []).length ? h('ul', null, fleet.StandingOrders.map(s => h('li', { class: s.Name.startsWith('Quick: ') ? 'ct-quick-order' : null },
            s.Name, h('span', { class: 'dim' }, ` when ${s.Conditions.map(c => `fuel ${words(String(c.Comparison)).toLowerCase()} ${c.Threshold}%`).join(' and ')}: ${s.Actions.map(a => a.replace('action:', '').replace(/-/g, ' ')).join(', ')}`))))
            : h('p', { class: 'dim' }, 'None.')) : null,
      ]);
  });

  async function askForces(force) {
    if (!force && Date.now() - state.asked < 5000) return;
    state.asked = Date.now();
    try { state.forces = await wire.request('groundForces'); } catch (e) { say(e.message, true); }
  }

  async function unitsOf(battle) {
    const last = battle.Clashes[battle.Clashes.length - 1];
    if (!last) { say('That battle has had no clash yet.', true); return; }
    try { state.clashes.set(battle.Id, await wire.request('groundClash', { BattleId: battle.Id, Clash: last.Index })); } catch (e) { say(e.message, true); }
    ground.body.shownKey = null;
  }

  function clashUnits(clash) {
    if (clash.Reason) return h('p', { class: 'warn' }, clash.Reason);
    const frame = clash.Frames[clash.Frames.length - 1] ?? [];
    const report = new Map(clash.Report.flatMap(s => s.Groups.map(g => [g.Id, g])));
    return h('table', { class: 'ct-table' },
      h('thead', null, h('tr', null, ['Side', 'Unit', 'Kind', 'Fit', 'Morale', 'Suppressed', 'Rounds fired', 'Hits', 'Out', 'State'].map(t => h('th', null, t)))),
      h('tbody', null, clash.Groups.map((g, i) => {
        const f = frame[i], r = report.get(g.Id);
        const rounds = r ? r.Weapons.reduce((s, w) => s + w.Rounds, 0) || r.Fired : 0;
        return h('tr', { class: f?.Withdrawn ? 'dim' : null },
          h('td', null, clash.SideNames[g.Side] ?? g.Side), h('td', null, g.Name), h('td', null, words(String(g.Kind))),
          h('td', null, f ? `${f.Fit}/${g.Members}` : g.Members),
          h('td', null, f ? percent(f.Morale) : '–'), h('td', null, f ? percent(f.Suppression) : '–'),
          h('td', null, rounds), h('td', null, r?.Hits ?? 0), h('td', null, r ? r.PeopleOut + r.VehiclesOut : 0),
          h('td', null, !f ? '–' : f.Withdrawn ? 'withdrawn' : !f.OnMap ? 'off the map' : f.Spotted ? 'spotted' : 'hidden'));
      })));
  }

  function support(f, battle) {
    const fleets = f.Fleets.filter(x => x.SystemId === battle.SystemId);
    if (!fleets.length) return h('p', { class: 'dim' }, 'No fleet of ours in this system to support from orbit.');
    return h('ul', { class: 'b4-list ct-support' }, fleets.map(x => {
      const supporting = x.SupportsBattleId === battle.Id;
      const state_ = supporting ? ['supporting', 'good'] : x.SupportsBattleId >= 0 ? ['supporting another battle', 'warn'] : x.CanSupport ? ['ready', 'good'] : ['cannot support', 'bad'];
      return h('li', null, h('div', { class: 'b4-row' },
        h('strong', null, x.Name), h('span', { class: `ct-badge ${state_[1]}` }, state_[0]),
        h('span', { class: 'dim' }, x.HasMissiles ? `ground attack missiles${supporting ? `, aimed: ${words(String(x.Profile))}` : ''}` : 'guns only'),
        !battle.Over && x.CanSupport && !supporting ? h('button', {
          onclick: () => send([{ $type: 'SupportGroundBattleCommand', TargetEntityId: x.Id, BattleId: battle.Id }], 'Fleet supports the battle.').then(() => askForces(true)),
        }, 'Support') : null,
        supporting ? h('button', {
          onclick: () => send([{ $type: 'SupportGroundBattleCommand', TargetEntityId: x.Id, BattleId: -1 }], 'Support stopped.').then(() => askForces(true)),
        }, 'Stop support') : null));
    }));
  }

  function bombardment() {
    const ships = ownShips(galaxy).filter(s => s.entity.views.FireControlView?.GroundTargets?.length);
    if (!ships.length) return h('p', { class: 'dim' }, 'No ship of ours has a colony below it to bombard.');
    return h('ul', { class: 'b4-list' }, ships.map(({ entity }) => {
      const v = entity.views.FireControlView;
      return h('li', null, h('strong', null, entity.name), ' ',
        v.GroundTargets.map(t => h('span', { class: `ct-badge ${t.BelowHorizon ? 'warn' : t.InStrikeRange ? 'good' : 'dim'}` },
          `${t.Name}: ${t.BelowHorizon ? 'below the horizon' : t.InStrikeRange ? 'in strike range' : 'too high to strike'}`)),
        v.FireControls.filter(fc => fc.GroundStrikeInS != null).map(fc => h('span', { class: 'dim' }, ` ${fc.Name} strikes in ${Math.round(fc.GroundStrikeInS)} s`)));
    }));
  }

  const ground = floatingWindow('ct-ground', 'Ground units and orbital support', body => {
    askForces().then(() => {
      const f = state.forces;
      render(body, JSON.stringify([f, [...state.clashes.entries()].map(([id, c]) => [id, c.Clash]), ownShips(galaxy).map(s => s.entity.views.FireControlView?.GroundTargets)]), () => !f
        ? h('p', { class: 'empty' }, 'Asking…')
        : [
          h('button', { onclick: () => askForces(true).then(() => { body.shownKey = null; }) }, 'Refresh'),
          h('h3', null, 'Armies'),
          f.Armies.length ? h('table', { class: 'ct-table' },
            h('thead', null, h('tr', null, ['Army', 'Where', 'Unit', 'Count', 'Fit', 'Strength', 'Posture', 'Doing'].map(t => h('th', null, t)))),
            h('tbody', null, f.Armies.flatMap(a => (a.Groups.length ? a.Groups : [{ Name: '–', Count: 0 }]).map((g, i) => h('tr', { class: a.BattleId >= 0 ? 'ct-in-battle' : null },
              h('td', null, i === 0 ? a.Name : ''), h('td', null, i === 0 ? a.BodyName : ''), h('td', null, g.Name), h('td', null, g.Count),
              h('td', null, i === 0 ? a.Fit : ''), h('td', null, i === 0 ? a.Strength : ''),
              h('td', null, i === 0 ? words(String(a.Posture)) : ''), h('td', { class: 'dim' }, i === 0 ? a.Doing : '')))))) : h('p', { class: 'empty' }, 'No armies.'),
          h('h3', null, 'Battles'),
          f.Battles.length ? f.Battles.map(b => h('details', { 'data-key': `ct-b${b.Id}`, open: !b.Over, class: 'b4-card' },
            h('summary', null, h('strong', null, b.Name), h('span', { class: b.Over ? 'dim' : 'warn' }, ` ${b.State}`), h('span', { class: 'dim' }, ` ${b.BodyName}`)),
            h('h4', null, 'Orbital support'), support(f, b),
            h('div', { class: 'b4-row' }, h('button', { disabled: !b.Clashes.length, onclick: () => unitsOf(b) }, 'Unit breakdown of the last clash')),
            state.clashes.has(b.Id) ? clashUnits(state.clashes.get(b.Id)) : null))
            : h('p', { class: 'empty' }, 'No ground battles.'),
          h('h3', null, 'Bombardment from orbit'), bombardment(),
        ]);
    });
  });

  toolButton('Fire control', () => fc.toggle());
  toolButton('Timeline', () => timeline.toggle());
  toolButton('Quick orders', () => quick.toggle());
  toolButton('Ground units', () => ground.toggle());
}
