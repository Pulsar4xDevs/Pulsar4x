// Ground forces: armies, troop ships, raising armies and formations, battles and their after-action reports with the flat map
// (GroundForcesWindow, GroundBattleWindow, GroundSiegeWindow, GroundFormationBuilder, GroundAfterAction, GroundFlatMap).
// Everything is read with the `groundForces` and `groundClash` questions the desktop client asks.

import { h, render } from '../dom.js';
import { date, words } from '../format.js';
import { floatingWindow, toolButton } from '../modules/combat.js';

const POSTURES = ['Attack', 'Defend', 'Withdraw'];
const SIDE_COLOURS = ['#5fb3ff', '#ff7a5f', '#ffd25f', '#8fe08f'];

/** The groups of one clash at its last frame, on a canvas the size of its map. */
function drawFlatMap(canvas, clash) {
  const ctx = canvas.getContext('2d');
  const width = clash.Map.Columns * clash.Map.CellM || 1, height = clash.Map.Rows * clash.Map.CellM || 1;
  const k = Math.min(canvas.width / width, canvas.height / height);
  ctx.fillStyle = '#10161d';
  ctx.fillRect(0, 0, canvas.width, canvas.height);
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

export function install({ wire, send, say, factionId }) {
  const state = { forces: null, asked: 0, clash: null, raise: { site: '', name: 'Army', groups: {}, posture: 'Defend' }, formation: { name: '', groups: {} } };

  async function refresh(force = false) {
    if (!force && Date.now() - state.asked < 5000) return;
    state.asked = Date.now();
    try { state.forces = await wire.request('groundForces'); } catch (e) { say(e.message, true); }
  }
  /** Sends and asks again, so the window shows what came of it. */
  const order = async (commands, done) => { await send(commands, done); await refresh(true); window_.body.shownKey = null; };

  async function openClash(battleId, clash) {
    try { state.clash = await wire.request('groundClash', { BattleId: battleId, Clash: clash }); } catch (e) { say(e.message, true); return; }
    window_.body.shownKey = null;
  }

  function armies(f) {
    const sites = f.Sites;
    return h('details', { 'data-key': 'armies', open: true }, h('summary', null, `Armies (${f.Armies.length})`),
      f.Armies.length ? h('ul', { class: 'b4-list' }, f.Armies.map(a => h('li', null,
        h('div', { class: 'b4-row' }, h('strong', null, a.Name), h('span', { class: 'dim' }, ` ${a.BodyName}`), h('span', null, ` strength ${a.Strength}, ${a.Fit} fit`)),
        h('p', { class: 'dim' }, a.Doing, a.ReadyAt ? ` Ready ${date(Date.parse(a.ReadyAt))}.` : ''),
        h('p', { class: 'dim' }, a.Groups.map(g => `${g.Count} × ${g.Name}`).join(', ')),
        a.Yours ? h('div', { class: 'b4-row' },
          h('select', { onchange: e => order([{ $type: 'SetArmyPostureCommand', TargetEntityId: a.Id, Posture: e.target.value }], 'Orders given.') },
            POSTURES.map(p => h('option', { value: p, selected: p === a.Posture }, p))),
          h('select', { onchange: e => e.target.value && order([{ $type: 'MarchArmyCommand', TargetEntityId: a.Id, ColonyId: +e.target.value }], 'Marching.') },
            h('option', { value: '' }, 'March to…'), sites.filter(s => s.BodyId === a.BodyId).map(s => h('option', { value: s.ColonyId }, `${s.Name}${s.Yours ? '' : ' (foreign)'}`))),
          a.Ships.length ? h('select', { onchange: e => e.target.value && order([{ $type: 'EmbarkArmyCommand', TargetEntityId: +e.target.value, ArmyId: a.Id }], 'Embarking.') },
            h('option', { value: '' }, 'Embark on…'), a.Ships.map(s => h('option', { value: s.ShipId, disabled: !!s.Refusal, title: s.Refusal }, s.Name))) : null,
          h('button', { disabled: a.BattleId >= 0, onclick: () => order([{ $type: 'DisbandArmyCommand', TargetEntityId: a.Id }], 'Disbanded.') }, 'Disband')) : null)))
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
    const own = f.Sites.filter(s => s.Yours), r = state.raise, groups = f.GroupDesigns.filter(g => !g.Flies);
    if (!own.some(s => String(s.ColonyId) === r.site)) r.site = own[0] ? String(own[0].ColonyId) : '';
    const counts = (into, list) => list.map(g => h('label', { class: 'b4-count' }, g.Name,
      h('input', { type: 'number', min: 0, value: into[g.Id] ?? 0, onchange: e => { into[g.Id] = Math.max(0, +e.target.value || 0); } })));
    return [
      h('details', { 'data-key': 'raise' }, h('summary', null, 'Raise an army'),
        own.length ? h('form', {
          class: 'b4-form',
          onsubmit: e => {
            e.preventDefault();
            const chosen = Object.fromEntries(Object.entries(r.groups).filter(([, n]) => n > 0));
            if (!Object.keys(chosen).length) { say('Choose at least one group.', true); return; }
            order([{ $type: 'RaiseArmyCommand', TargetEntityId: +r.site, Name: r.name || 'Army', Groups: chosen, Posture: r.posture }], 'The army is mustering.');
          },
        },
        h('select', { onchange: e => { r.site = e.target.value; } }, own.map(s => h('option', { value: s.ColonyId, selected: String(s.ColonyId) === r.site }, `${s.Name} (${s.TrainedSoldiers} trained, ${s.PeopleToSpare} to spare)`))),
        h('input', { value: r.name, maxlength: 40, 'aria-label': 'Army name', oninput: e => { r.name = e.target.value; } }),
        h('select', { onchange: e => { r.posture = e.target.value; } }, POSTURES.map(p => h('option', { value: p, selected: p === r.posture }, p))),
        counts(r.groups, groups),
        h('button', { class: 'primary', type: 'submit' }, 'Raise')) : h('p', { class: 'empty' }, 'We have no colony to raise an army at.')),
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
        counts(state.formation.groups, groups), h('button', { type: 'submit' }, 'Save formation'))),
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

  const window_ = floatingWindow('b4-ground', 'Ground forces', body => {
    refresh().then(() => {
      const f = state.forces;
      render(body, JSON.stringify([f, state.clash?.BattleId, state.clash?.Clash]), () => !f ? h('p', { class: 'empty' }, 'Asking…')
        : f.Reason && !f.Armies.length && !f.Sites.length ? h('p', { class: 'empty' }, f.Reason)
          : [h('button', { onclick: () => { refresh(true).then(() => { body.shownKey = null; }); } }, 'Refresh'),
            afterAction(state.clash), battles(f), armies(f), troopShips(f), raising(f),
            f.Flights.length ? h('p', { class: 'dim' }, `In flight: ${f.Flights.map(x => `${x.Name} to ${x.BodyName} (${words(x.Doing)})`).join(', ')}`) : null]);
    });
  });
  toolButton('Ground forces', () => window_.toggle());
}
