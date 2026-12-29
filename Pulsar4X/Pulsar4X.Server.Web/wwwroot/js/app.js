// The page: joining a faction, the clock bar, and what connects the panels, the map and the server.

import { $, h, render } from './dom.js';
import { count, date, duration, span, time, words } from './format.js';
import { Galaxy } from './galaxy.js';
import { SystemMap } from './map.js';
import { OrderForm } from './orders.js';
import * as panels from './panels.js';
import { Wire } from './wire.js';
import * as ships from './modules/ships-detail.js';
import * as people from './modules/commanders.js';
import * as manage from './modules/fleets-manage.js';
import { colonyExtra } from './modules/colonies-detail.js';
import { financePanel, marketPanel } from './modules/markets.js';
import { productionPanel } from './modules/production.js';
import { researchPanel } from './modules/research.js';
import { Designers } from './modules/designers.js';
import * as combat from './modules/combat.js';
import * as diplomacy from './modules/diplomacy.js';
import * as galaxyMap from './modules/galaxy-map.js';
import * as ground from './modules/ground.js';
import * as astrogation from './modules/astrogation.js';
import * as uxTools from './modules/ux-tools.js';
import * as systemMap3d from './modules/system-map-3d.js';
import * as combatTactical from './modules/combat-tactical.js';
import * as logistics from './modules/logistics-refit.js';
import * as multiplayerHud from './modules/multiplayer-hud.js';
import * as adminDrawer from './modules/admin-drawer.js';
import * as codexTour from './modules/codex-tour.js';

const SEAT = 'pulsar4x-seat';   // who we play as, kept for this browser tab only, so a reload comes straight back

const galaxy = new Galaxy();
const state = {
  seat: null,             // { factionId, token, name }; no token when we joined from the server's own machine
  session: null, controlsClock: false,
  tab: 'fleets', unit: null, colony: null, inspected: null, ship: null,
  open: new Set(), seenFleets: new Set(),
  logFilter: '',
};
let lobby = null, retry = null, tries = 0;

// ---- Talking to the player ----

let hush = null;
function say(text, bad = false) {
  const box = $('message');
  box.textContent = text;
  box.className = bad ? 'bad' : 'good';
  box.hidden = false;
  clearTimeout(hush);
  hush = setTimeout(() => { box.hidden = true; }, bad ? 9000 : 4000);
}

// ---- Joining ----

let hud = null;   // the multiplayer HUD, installed with the windows below
let admin = null;   // the Host / Admin drawer (admin-drawer.js)
const wire = new Wire({ onEvent, onClose: onLost, onMp: frame => { hud?.receive(frame); admin?.receive(frame); } });

async function loadLobby() {
  const response = await fetch('/api/lobby');
  if (!response.ok) throw new Error('The server did not answer.');
  lobby = await response.json();
  return lobby;
}

async function showJoin(message = '', bad = false) {
  $('game').hidden = true;
  $('join').hidden = false;
  joinStatus(message || 'Looking for the game…', bad);
  try { await loadLobby(); } catch { joinStatus('The server is not answering. We try again every few seconds.', true); setTimeout(() => { if (!$('join').hidden) showJoin(message, bad); }, 4000); return; }
  if (!message) joinStatus('');
  $('join-game').textContent = lobby.GameName === 'Pulsar4X' ? '' : lobby.GameName;
  $('join-slots').replaceChildren(...lobby.Slots.map(s => h('li', null,
    h('span', null, h('strong', null, s.Name), h('span', { class: 'dim' }, ` faction ${s.FactionId}`)),
    h('span', { class: s.Claimed ? 'warn' : 'dim' }, s.Claimed ? `Played by ${s.PlayerName || 'someone'}` : 'Free'),
    lobby.LocalJoin
      ? h('button', { onclick: () => join({ factionId: s.FactionId, token: null, name: $('join-name').value }) }, s.Claimed ? 'Take over' : 'Play')
      : h('button', { onclick: () => { $('join-faction').value = s.FactionId; $('join-token').focus(); } }, 'Choose'))));
  $('join-local').hidden = !lobby.LocalJoin;
  newEmpireForm(lobby.NewEmpires);
  $('new-form').hidden = !lobby.Newcomers;
  if (lobby.Slots.length === 0) joinStatus('This game has no faction for a player to join.', true);
}

function joinStatus(text, bad = false) {
  $('join-status').textContent = text;
  $('join-status').className = bad ? 'bad' : '';
}

const SPAWN_TEXT = {
  Fresh: 'You begin with the same start as every other empire, in a star system nobody holds.',
  Premades: 'You begin with the same start as every other empire, in one of the starts the host set aside (or a free system when they are gone).',
  Host: 'You begin with the same start as every other empire. The host picks your star system; that can take a minute or two.',
};

/** The new-empire part of the form, when the game takes new empires: species, pre-made starts, and why not when it does not now. */
function newEmpireForm(offer) {
  $('new-empire-fields').hidden = !offer;
  $('new-closed').hidden = !offer || offer.Allowed;
  if (!offer) return;
  $('new-title').textContent = 'Start a new empire';
  $('new-name-label').textContent = 'Empire name';
  $('new-where').textContent = SPAWN_TEXT[offer.Spawn] || SPAWN_TEXT.Fresh;
  $('new-closed').textContent = offer.Allowed ? '' : `New empires: ${offer.Reason}`;
  $('new-species').replaceChildren(...offer.Species.map(s => h('option', { value: s.Id }, s.Name)));
  $('new-premade-row').hidden = offer.Premades.length === 0;
  $('new-premade').replaceChildren(h('option', { value: '' }, 'Any'), ...offer.Premades.map(p => h('option', { value: p.SystemId }, p.Name)));
}

/** Founds a faction. Its token is shown before we play, because losing it loses the faction. */
async function found(name) {
  const offer = lobby?.NewEmpires;
  joinStatus(offer?.Spawn === 'Host' ? 'Waiting for the host to pick your star system…' : 'Looking for a free star system…');
  const button = $('new-form').querySelector('button');
  button.disabled = true;
  try {
    const body = offer
      ? { Name: name, Abbreviation: $('new-abbr').value.trim() || null, SpeciesId: $('new-species').value || null,
          PremadeSystemId: $('new-premade').value || null, PlayerName: $('join-name').value.trim() || null }
      : { Name: name };
    const response = await fetch('/api/newcomer', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    if (!response.ok) throw new Error('The server did not take the request.');
    const seat = await response.json();
    if (seat.FactionId == null) throw new Error(seat.Refusal);
    joinStatus('');
    $('new-form').hidden = true;
    $('new-seat').hidden = false;
    $('new-id').textContent = seat.FactionId;
    $('new-token').textContent = seat.Token;
    $('new-system').textContent = seat.SystemName || '';
    $('new-play').onclick = () => join({ factionId: seat.FactionId, token: seat.Token, name });
  } catch (e) { joinStatus(e.message, true); } finally { button.disabled = false; }
}

async function credential(seat) {
  if (seat.token) return seat.token;
  const response = await fetch('/api/local-join', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ FactionId: seat.factionId }),
  });
  if (!response.ok) throw new Error('This server wants the faction’s token.');
  return (await response.json()).Ticket;
}

/** Joins, or throws with the reason in words. */
async function connect(seat) {
  await wire.open();
  const result = await wire.request('connect', { PlayerName: seat.name || 'Player', FactionId: seat.factionId, Credential: await credential(seat) });
  if (!result.Success) { wire.close(); const refused = new Error(result.FailureReason || 'The server refused.'); refused.refused = true; throw refused; }
  Object.assign(galaxy, new Galaxy());
  state.session = result.Session;
  state.controlsClock = !!result.ControlsClock;
  state.seat = seat;
  sessionStorage.setItem(SEAT, JSON.stringify(seat));
  tries = 0;
  wire.send('subscribe');
}

async function join(seat) {
  joinStatus('Joining…');
  for (const b of $('join').querySelectorAll('button')) b.disabled = true;
  try {
    await connect(seat);
    Object.assign(state, { unit: null, colony: null, inspected: null });
    map.systemId = null;
    map.views.clear();
    $('join-token').value = '';
    $('new-seat').hidden = true;
    $('new-token').textContent = '';
    $('join').hidden = true;
    $('game').hidden = false;
    map.resize();
    dirty = new Set(ALL);
  } catch (e) {
    wire.close();
    sessionStorage.removeItem(SEAT);
    joinStatus(e.refused ? `The server refused: ${e.message}` : e.message, true);
  } finally {
    for (const b of $('join').querySelectorAll('button')) b.disabled = false;
  }
}

/** The connection dropped. Come back by ourselves, unless somebody else sits in our seat now (another tab, for one). */
function onLost() {
  state.session = null;
  if (!state.seat || $('game').hidden) return;
  $('offline').hidden = false;
  $('offline-text').textContent = 'Connection lost. Reconnecting…';
  $('offline-now').hidden = true;
  clearTimeout(retry);
  retry = setTimeout(reconnect, Math.min(15000, 500 * 2 ** tries++));
}

async function reconnect(insist = false) {
  clearTimeout(retry);
  try {
    await loadLobby();
    if (insist !== true && lobby.Slots.find(s => s.FactionId === state.seat.factionId)?.Claimed) {
      $('offline-text').textContent = 'This faction is being played from another window or computer.';
      $('offline-now').hidden = false;
      return;
    }
    await connect(state.seat);
    $('offline').hidden = true;
    dirty = new Set(ALL);
  } catch (e) {
    wire.close();
    if (e.refused) { leave(`The server refused: ${e.message}`); return; }
    onLost();
  }
}

function leave(message) {
  clearTimeout(retry);
  hud?.left();
  admin?.left();
  state.seat = null;
  state.session = null;
  sessionStorage.removeItem(SEAT);
  wire.send('disconnect');
  wire.close();
  $('offline').hidden = true;
  stopPick();
  showJoin(message, !!message);
}

// ---- Events in, changes out ----

const ALL = ['clock', 'missed', 'vote', 'fleets', 'faction', 'log', 'systems', 'entities', 'people', 'research'];
let dirty = new Set(ALL), version = 0;

function onEvent(event) {
  designers.onEvent(event);
  logistics.onEvent(event);
  const part = galaxy.apply(event);
  hud?.observe(event);
  if (!part) return;
  dirty.add(part);
  if (part === 'fleets') {
    for (const fleet of galaxy.fleets) if (!state.seenFleets.has(fleet.Id)) { state.seenFleets.add(fleet.Id); state.open.add(fleet.Id); }
  }
  if (part === 'systems' && !map.systemId) showSystem(homeSystem());
}

/** Our biggest colony's system, or where a fleet is, or any. */
function homeSystem() {
  return galaxy.colonies()[0]?.system.id ?? galaxy.fleets.find(f => galaxy.systems.has(f.SystemId))?.SystemId ?? galaxy.systems.keys().next().value ?? null;
}

/** Sends the orders and says how it went; when some are refused, why the first one was. */
async function send(commands, done) {
  try {
    const refused = (await Promise.all(commands.map(c => wire.request('command', c)))).filter(r => !r.Accepted);
    const why = refused[0]?.RejectionReason || 'The order was refused.';
    if (!refused.length) say(done);
    else say(commands.length === 1 ? why : `${refused.length} of ${commands.length} ships cannot: ${why}`, true);
  } catch (e) { say(e.message, true); }
}

const control = (action, more) => wire.send('time', { Action: action, ...more });

// ---- Moving about ----

function showSystem(id, thenFocus) {
  if (!id || !galaxy.systems.has(id)) return;
  map.show(id);
  if ($('system').value !== id) $('system').value = id;
  wire.send('focus', { SystemId: id });
  if (thenFocus != null) { state.inspected = thenFocus; map.selected = thenFocus; map.focus(thenFocus); }
  dirty.add('entities');
}

function inspect(id) {
  state.inspected = id;
  map.selected = id;
  dirty.add('entities');
}

function locate(id) {
  // A fleet is where its flagship is.
  const fleet = galaxy.findUnit(id);
  const found = galaxy.find(fleet?.type === 'fleet' ? fleet.unit.FlagshipId ?? fleet.unit.Ships?.[0]?.Id : id);
  if (found) showSystem(found.system.id, found.entity.id);
  else say('We do not see it on any map just now.', true);
}

/** To the place an event is about. What it named may be gone; then the system will do. */
function goTo(systemId, entityId) {
  const found = galaxy.find(entityId);
  if (found) showSystem(found.system.id, found.entity.id); else if (galaxy.findUnit(entityId)) locate(entityId); else showSystem(systemId);
}

function selectUnit(id) {
  state.unit = id;
  stopPick();
  form.setUnit(galaxy.findUnit(id));
  dirty.add('fleets');
}

function setTab(name) {
  state.tab = name;
  for (const tab of document.querySelectorAll('[role=tab]')) {
    const own = tab.dataset.tab === name;
    tab.setAttribute('aria-selected', String(own));
    tab.tabIndex = own ? 0 : -1;
    $(tab.dataset.tab).hidden = !own;
  }
  dirty.add('fleets').add('entities');
}

function startPick() {
  map.picking = true;
  $('pick').hidden = false;
  if (form.system) showSystem(form.system.id);
  $('map').focus();
}
function stopPick() { map.picking = false; $('pick').hidden = true; }

const actions = {
  select: selectUnit,
  toggle: id => { if (!state.open.delete(id)) state.open.add(id); dirty.add('fleets'); },
  locate, inspect, goTo, showSystem,
  cancelOrder: (id, order) => send([{ $type: 'CancelOrderCommand', TargetEntityId: id, OrderId: order }], 'The order is cancelled.'),
  cancelGoal: (id, timing) => send([{ $type: 'CancelGoalCommand', TargetEntityId: id, Timing: timing }], timing === 'Now' ? 'Stopping.' : 'It will stop after this step.'),
  canOrderTo: id => state.unit != null && form.canTarget(id),
  setDestination: id => { setTab('fleets'); form.setTarget(id); },
  openUnit: id => { setTab('fleets'); selectUnit(id); },
  openColony: id => { setTab('colonies'); state.colony = id; dirty.add('entities'); },
};
// What the economy modules need: to give orders, to ask the server, and to be drawn again.
const economy = { send, wire, redraw: () => dirty.add('economy') };

// What the Ships, People and fleet-organising parts may do (see js/modules).
const shipsCtx = {
  send, say, locate, goTo,
  factionId: () => state.session?.FactionId,
  openUnit: actions.openUnit,
  openShip: id => { setTab('ships'); state.ship = id; dirty.add('entities'); },
  selectShip: id => { state.ship = id; dirty.add('entities'); },
  refresh: () => dirty.add('people').add('fleets'),
};
// A part held back while the player typed in it is drawn once they leave the field.
addEventListener('focusout', () => setTimeout(() => dirty.add('people').add('fleets')));

const map = new SystemMap($('map'), galaxy, {
  onSelect: inspect,
  onPick: ({ id, at }) => {
    stopPick();
    if (id != null && form.canTarget(form.system?.entities.get(id)?.views.ColonyView?.PlanetEntityId ?? id)) form.setTarget(id); else form.setPoint(at);
  },
});
const form = new OrderForm($('order-form'), galaxy, {
  send, startPick, stopPick, say,
  preview: (ship, body, options) => wire.request('previewMove', { ShipId: ship, BodyId: body, Options: options }),
});

const designers = new Designers($('designers'), {
  request: (op, body) => wire.request(op, body),
  command: c => wire.request('command', c),
  factionId: () => state.session?.FactionId,
  say,
});

// Defence, ground forces, diplomacy, the galaxy map and navigator: windows of their own, opened from the map's tool row.
const windowContext = { galaxy, wire, send, say, actions, map, factionId: () => state.session?.FactionId, currentSystem: () => map.systemId };
for (const module of [combat, ground, diplomacy, galaxyMap, astrogation]) module.install(windowContext);
// Fire-control summary, combat timeline, fleet quick orders and ground units with orbital support (combat-tactical.js).
combatTactical.install(windowContext);
// Mineral forecasts, freight routes and the shipyard refit estimate (logistics-refit.js).
logistics.install(windowContext);
// The command palette (Ctrl+K), theme and text size, officer comms and the map ruler.
uxTools.install({ ...windowContext, setTab, openDesigners: () => designers.open() });
// The 2D | 3D switch of the system map.
systemMap3d.install({ map, galaxy });
hud = multiplayerHud.install({ ...windowContext, setTab });
admin = adminDrawer.install();
// The Codex (F1) and its Quick Tour.
codexTour.install();

// ---- The clock bar ----

const STEPS = [[60, '1 min'], [600, '10 min'], [3600, '1 h'], [21600, '6 h'], [86400, '1 d'], [432000, '5 d'], [2592000, '30 d']];
const PACES = [[2, 'Slow'], [1, 'Normal'], [0.25, 'Fast'], [0.1, 'Faster'], [0.02, 'Fastest']];

/** The nearest named choice, or the server's own value added to the list when none is near. */
function choose(select, choices, value) {
  const near = choices.find(([n]) => Math.abs(n - value) <= n * 0.01);
  const list = near || !Number.isFinite(value) ? choices : [...choices, [value, duration(value)]].sort((a, b) => a[0] - b[0]);
  render(select, JSON.stringify(list), () => list.map(([n, name]) => h('option', { value: n }, name)));
  if (document.activeElement !== select) select.value = near ? near[0] : value;
}

function names(people) { return people.map(p => p.Name).join(', '); }
function countdown(ms) { const s = Math.max(0, Math.ceil(ms / 1000)); return s >= 3600 ? duration(s) : `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`; }

/** A deadline by the server's clock, as the time left here, so a computer whose clock is off shows it right. */
function left(deadline, serverNow, received) { return deadline && serverNow ? Date.parse(deadline) - Date.parse(serverNow) - (Date.now() - received) : null; }

function clockStatus() {
  if (galaxy.fault) return ['The simulation stopped on an error. The host has to restart it.', true];
  const p = galaxy.pause, t = galaxy.time, parts = [];
  if (p?.Chunk) {
    const next = left(p.Chunk.NextChunkUtc, p.ServerNowUtc, galaxy.pauseReceived);
    parts.push(p.Chunk.Running ? 'Turn running' : next != null ? `Next turn in ${countdown(next)}` : 'Waiting for the next turn');
    if (!p.Chunk.Running && p.Chunk.NotLocked.length) parts.push(`not locked in: ${names(p.Chunk.NotLocked)}`);
    return [parts.join(', '), false];
  }
  const rate = galaxy.policy?.RealtimeRate;
  if (rate && t?.running) return [`Always running: ${duration(rate)} each second`, false];
  if (rate) return ['Stopped for maintenance', false];
  const reason = galaxy.faction?.PauseReason;
  if (p?.IsPaused || p?.Slowed) {
    parts.push(p.Slowed ? 'Slowed' : 'Paused');
    if (p.PausedBy.length) parts[0] += ` by ${names(p.PausedBy)}`;
    if (reason?.Message) parts.push(reason.Message);
    if (p.ByEvent && p.WaitingOn.length) parts.push(`waiting on ${names(p.WaitingOn)}`);
    const back = left(p.AutoResumeAtUtc ?? p.SlowedUntilUtc, p.ServerNowUtc, galaxy.pauseReceived);
    if (back != null) parts.push(`${p.Slowed ? 'full speed' : 'resumes'} in ${countdown(back)}`);
    return [parts.join(', '), false];
  }
  return [t?.running ? (t.stopping ? 'Stopping' : 'Running') : 'Paused', false];
}

function drawClock() {
  const t = galaxy.time;
  if (!t) return;
  const chunk = galaxy.pause?.Chunk, persistent = !!galaxy.policy?.RealtimeRate, host = state.controlsClock && !persistent;
  for (const id of ['play', 'step', 'tick', 'pace']) (['tick', 'pace'].includes(id) ? $(id).parentElement : $(id)).hidden = persistent;
  const mayPause = host || galaxy.policy?.GuestsMayPause !== false;
  const why = 'Only the host’s faction controls the clock.';
  $('play').disabled = persistent || !!chunk || (t.running ? !mayPause : !host);
  $('play').title = $('play').disabled && !chunk ? why : '';
  $('play').textContent = t.running ? 'Pause' : 'Play';
  $('step').disabled = !!chunk || !host || t.running;
  $('step').title = host ? 'Advance by one step' : why;
  for (const id of ['tick', 'pace']) { $(id).disabled = !host; $(id).title = host ? '' : why; }
  choose($('tick'), STEPS, t.step);
  choose($('pace'), PACES, t.every);
  const waiting = galaxy.pause?.ByEvent && (galaxy.pause.IsPaused || galaxy.pause.Slowed) && galaxy.pause.WaitingOn.some(p => p.FactionId === state.session?.FactionId);
  $('ready').hidden = !waiting;
  const locked = chunk?.Locked.some(p => p.FactionId === state.session?.FactionId);
  $('lock').hidden = !chunk || chunk.Running;
  $('lock').textContent = locked ? 'Change orders' : 'Orders done';
  $('lock').dataset.action = locked ? 'Unlock' : 'LockIn';
}

function drawMissed() {
  const m = galaxy.missed;
  $('missed').hidden = !m;
  if (!m) return;
  const from = time(m.From), to = time(m.To), kinds = Object.entries(m.EventCounts).sort((a, b) => b[1] - a[1]);
  $('missed-text').replaceChildren(
    h('p', null, `${duration((to - from) / 1000)} passed, from ${date(from)} to ${date(to)}.`),
    kinds.length ? h('dl', { class: 'facts' }, kinds.slice(0, 12).map(([kind, n]) => [h('dt', null, words(kind)), h('dd', null, count(n))])) : h('p', null, 'Nothing happened that we were told of.'),
    kinds.length ? h('p', { class: 'dim' }, 'The event log has the details.') : '');
}

function drawVote() {
  const v = galaxy.vote, wait = v && left(v.ExpiresUtc, v.ServerNowUtc, galaxy.voteReceived);
  const asked = !!v && v.State === 'Open' && v.CanVote && v.YourVote == null && wait > 0;
  $('vote').hidden = !asked;
  if (!asked) return;
  const what = { Reveal: 'look at the whole game, everyone’s secrets included', Edit: 'change the game as space master', Observe: 'watch the whole game without playing' }[v.AccessKind] ?? v.AccessKind;
  $('vote-text').textContent = `The host asks to ${what}. No answer in ${countdown(wait)} counts as no.`;
}

$('missed-close').onclick = () => { galaxy.missed = null; dirty.add('missed'); };
$('play').onclick = () => control(galaxy.time?.running ? 'Pause' : 'Start');
$('step').onclick = () => control('StepOnce');
$('tick').onchange = e => control('SetTickLength', { TickLength: span(+e.target.value) });
$('pace').onchange = e => control('SetTickFrequency', { TickFrequency: span(+e.target.value) });
$('ready').onclick = () => control('ReadyToResume');
$('lock').onclick = e => control(e.target.dataset.action);
for (const [id, approve] of [['vote-yes', true], ['vote-no', false]])
  $(id).onclick = () => send([{ $type: 'SmConsentVoteCommand', TargetEntityId: state.session.FactionId, RequestId: galaxy.vote.RequestId, Approve: approve }], 'Your vote is in.');

// ---- Drawing ----

function draw() {
  if ($('game').hidden) return;
  drawVote();
  const [status, bad] = clockStatus();
  $('status').textContent = status;
  $('status').title = status;
  $('status').className = bad ? 'bad' : '';
  if (!dirty.size) return;
  const changed = dirty;
  dirty = new Set();
  version++;
  if (changed.has('clock')) drawClock();
  if (changed.has('missed')) drawMissed();
  if (changed.has('faction') && galaxy.faction) {
    const funds = panels.fundsText(galaxy.faction);
    $('faction').textContent = galaxy.faction.Name;
    $('funds').textContent = funds.text;
    $('funds').title = funds.title;
    $('funds').className = funds.bad ? 'warn' : '';
  }
  if (changed.has('systems')) {
    const systems = [...galaxy.systems.values()].sort((a, b) => a.name.localeCompare(b.name));
    render($('system'), JSON.stringify(systems.map(s => [s.id, s.name])), () => systems.map(s => h('option', { value: s.id }, s.name)));
    $('system').value = map.systemId ?? '';
  }
  if (changed.has('log')) render($('log'), version, () => panels.logRows(galaxy, state.logFilter, actions));

  const moved = changed.has('entities') || changed.has('systems');
  if (state.tab === 'fleets' && (moved || changed.has('fleets'))) {
    render($('fleet-list'), version, () => panels.fleetList(galaxy, state.unit, state.open, actions));
    const row = state.unit == null ? null : galaxy.findUnit(state.unit);
    if (!row) state.unit = null;
    $('fleet-empty').hidden = !!row;
    render($('fleet-detail'), version, () => row && panels.unitDetail(galaxy, row, actions));
    if (!ships.typing($('fleet-manage'))) render($('fleet-manage'), version, () => manage.manageUnit(galaxy, row, shipsCtx));
    form.setUnit(row);
  }
  const people_ = changed.has('people');
  if (state.tab === 'ships' && (moved || changed.has('fleets') || people_)) {
    render($('ship-list'), version, () => ships.shipList(galaxy, state.ship, shipsCtx));
    if (!ships.typing($('ship-detail'))) render($('ship-detail'), version, () => ships.shipDetail(galaxy, state.ship, shipsCtx));
  }
  if (state.tab === 'people' && (moved || changed.has('fleets') || people_) && !ships.typing($('people-detail')))
    render($('people-detail'), version, () => people.peoplePanel(galaxy, shipsCtx));
  if (state.tab === 'colonies' && (moved || changed.has('fleets'))) {
    const colonies = galaxy.colonies();
    if (!colonies.some(c => c.entity.id === state.colony)) state.colony = colonies[0]?.entity.id ?? null;
    render($('colony-list'), version, () => panels.colonyList(colonies, state.colony, { select: id => { state.colony = id; dirty.add('entities'); } }));
    const own = colonies.find(c => c.entity.id === state.colony);
    render($('colony-detail'), version, () => own && panels.colonyDetail(own, actions));
    render($('colony-extra'), version, () => own && colonyExtra(own, galaxy, economy));
  }
  // The economy tabs (js/modules): each is rebuilt when what it reads has changed, or on its own redraw.
  for (const [tab, build, parts] of [['production', productionPanel, ['entities']], ['research', researchPanel, ['entities', 'research']],
    ['markets', marketPanel, ['entities']], ['finance', financePanel, ['faction', 'entities']]]) {
    if (state.tab === tab && (changed.has('systems') || changed.has('economy') || parts.some(p => changed.has(p))))
      render($(tab), version, () => build(galaxy, economy));
  }
  if (moved || changed.has('fleets')) {
    const found = galaxy.find(state.inspected);
    if (!found && state.inspected != null && map.selected === state.inspected) { state.inspected = null; map.selected = null; }
    $('inspector').hidden = !found;
    render($('inspector'), version, () => found && [panels.inspector(galaxy, found, actions), ships.inspectorPower(galaxy, found, shipsCtx)]);
  }
  // A part whose rebuild was held back by a pressed button is drawn on the next round.
  for (const [id, part] of [['fleet-list', 'fleets'], ['fleet-detail', 'fleets'], ['colony-list', 'entities'], ['colony-detail', 'entities'], ['inspector', 'entities'], ['log', 'log'],
    ['fleet-manage', 'fleets'], ['ship-list', 'entities'], ['ship-detail', 'entities'], ['people-detail', 'people']])
    if ($(id).shownKey !== version && changed.has(part) && !$(id).closest('[hidden]')) dirty.add(part);
}
setInterval(draw, 250);
setInterval(() => {
  const system = map.system, at = system ? galaxy.shownTime(system) : galaxy.time?.at;
  $('date').textContent = date(at, true);
}, 50);

// ---- The rest of the page ----

$('join-form').onsubmit = e => {
  e.preventDefault();
  const factionId = parseInt($('join-faction').value, 10), token = $('join-token').value.trim();
  if (!Number.isInteger(factionId) || !token) { joinStatus('Give the faction’s ID and its token.', true); return; }
  join({ factionId, token, name: $('join-name').value });
};
$('new-form').onsubmit = e => {
  e.preventDefault();
  const name = $('new-name').value.trim();
  if (name) found(name); else joinStatus('Give your faction a name.', true);
};
$('offline-now').onclick = () => reconnect(true);
$('offline-leave').onclick = () => leave();
$('leave').onclick = () => leave();
$('designers-open').onclick = () => designers.open();
$('system').onchange = e => showSystem(e.target.value);
$('fit').onclick = () => map.fit();
$('zoom-in').onclick = () => map.zoom(1.6);
$('zoom-out').onclick = () => map.zoom(1 / 1.6);
$('minor').onchange = e => { map.showMinor = e.target.checked; };
$('pick-stop').onclick = stopPick;
$('log-filter').oninput = e => { state.logFilter = e.target.value; dirty.add('log'); };
for (const tab of document.querySelectorAll('[role=tab]')) {
  tab.onclick = () => setTab(tab.dataset.tab);
  tab.onkeydown = e => {
    if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
    const tabs = [...document.querySelectorAll('[role=tab]')], at = tabs.indexOf(tab);
    const other = tabs[(at + (e.key === 'ArrowRight' ? 1 : tabs.length - 1)) % tabs.length];
    setTab(other.dataset.tab);
    other.focus();
  };
}
addEventListener('keydown', e => {
  if (e.key === 'Escape') { if (map.picking) stopPick(); else inspect(null); }
  // Space works the clock, unless the key belongs to a control.
  if (e.key === ' ' && !$('game').hidden && (e.target === document.body || e.target === $('map')) && !$('play').disabled) { e.preventDefault(); $('play').click(); }
});

setTab('fleets');
let seat = null;
try { seat = JSON.parse(sessionStorage.getItem(SEAT)); } catch { /* not ours; join afresh */ }
await showJoin();
if (seat && lobby?.Slots.some(s => s.FactionId === seat.factionId && !s.Claimed)) await join(seat);
