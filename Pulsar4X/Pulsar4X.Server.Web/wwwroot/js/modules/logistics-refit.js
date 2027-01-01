// The Logistics & Refit window, opened from the map's tool row: how long each colony's deposits last at today's mining rate
// and the faction-wide balance of minerals mined against those the head production jobs use; planned recurring freight runs
// between colonies; and a shipyard's refit and retool estimate from its practised class to another.
// The sums are done by the server (LogisticsAndRefitView.cs, POST /api/logistics/*) over figures this browser already holds.
// Planned routes are kept in this browser (localStorage); Dispatch gives the fleet the engine's own haul order
// (FleetHaulContractCommand), which the server checks as any order.

import { h, render, table } from '../dom.js';
import { count, distance, short } from '../format.js';
import { floatingWindow, toolButton } from '../modules/combat.js';
import { select } from '../modules/commanders.js';

const ROUTES_KEY = 'pulsar4x.logistics.routes';
const STATUS_TEXT = { critical: 'Critical', low: 'Low', healthy: 'Healthy', idle: 'Not mined', unknown: 'Unknown' };

let shipDesigns = [];

/** Every event goes by; the ship designs (mass and parts) are kept for the refit estimate. */
export function onEvent(e) {
  if (e?.Type === 'ComponentDesignsChanged' && e.ComponentDesigns) shipDesigns = e.ComponentDesigns.ShipDesigns ?? [];
}

async function post(path, body) {
  const response = await fetch(`/api/logistics/${path}`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  if (!response.ok) throw new Error(`the server answered ${response.status}`);
  return response.json();
}

function loadRoutes() {
  try { return JSON.parse(localStorage.getItem(ROUTES_KEY)) ?? []; } catch { return []; }
}

function years(value) {
  if (value == null) return '—';
  if (value < 1) return `${Math.round(value * 365.25)} d`;
  return value < 100 ? `${value.toFixed(1)} y` : `${short(value)} y`;
}

function badge(status) {
  return h('span', { class: `lr-badge lr-${status}` }, STATUS_TEXT[status] ?? status);
}

function days(value) {
  return value == null ? '—' : value < 1 ? `${(value * 24).toFixed(1)} h` : `${value.toFixed(1)} d`;
}

/** What the forecast is worked out from: each colony's mining rows, and its lines' head jobs with what a unit takes. */
function forecastInput(galaxy) {
  return {
    Colonies: galaxy.colonies().map(({ entity }) => {
      const v = entity.views;
      const minerals = (v.ColonyMiningView?.Minerals ?? [])
        .filter(r => Number(r.AnnualProduction) > 0 || Number(r.AvailableToMine) > 0 || Number(r.Stockpile) > 0)
        .map(r => ({ MineralId: r.MineralId, Name: r.Name, AvailableToMine: r.AvailableToMine, AnnualProduction: r.AnnualProduction, Stockpile: r.Stockpile }));
      const lines = [];
      for (const line of v.IndustryView?.ProductionLines ?? []) {
        const head = line.Jobs?.[0];
        const item = head && (line.Constructibles ?? []).find(c => c.Name === head.Name);
        if (!item || !(Number(line.CurrentRatePerDay) > 0)) continue;
        lines.push({ JobName: head.Name, RatePerDay: line.CurrentRatePerDay, IndustryPointsPerUnit: item.IndustryPointsPerUnit,
          Costs: (item.Costs ?? []).map(c => ({ Name: c.Name, PerUnit: c.PerUnit })) });
      }
      return { ColonyId: entity.id, Name: entity.name, Minerals: minerals, Lines: lines };
    }),
  };
}

function forecastSection(state) {
  const f = state.forecast;
  if (state.forecastError) return h('p', { class: 'warn' }, `The forecast did not come: ${state.forecastError}`);
  if (!f) return h('p', { class: 'dim' }, 'Working out the forecast…');
  const colonies = f.Colonies.filter(c => c.Minerals.length);
  return [
    h('h3', null, 'Mineral depletion forecast'),
    colonies.length ? colonies.map(c => h('div', { class: 'lr-colony' },
      h('h4', null, c.Colony, ' ', worst(c.Minerals)),
      table(['Mineral', 'Remaining', 'Mined a year', 'Lasts', 'Status'],
        c.Minerals.map(r => [r.Mineral, r.Remaining == null ? '?' : short(r.Remaining), count(r.AnnualProduction), years(r.Years), badge(r.Status)]))))
      : h('p', { class: 'empty' }, 'No colony mines anything yet.'),
    h('p', { class: 'dim lr-legend' }, badge('critical'), ' under a year  ', badge('low'), ' under five years  ', badge('healthy'), ' five years or more'),
    h('h3', null, 'Faction resource balance sheet'),
    f.Balance.length
      ? table(['Mineral', 'Mined a year', 'Used a year', 'Net a year', 'Stockpile'],
        f.Balance.map(r => [r.Resource, count(Math.round(r.ProducedPerYear)), count(Math.round(r.ConsumedPerYear)),
          h('span', { class: r.NetPerYear < 0 ? 'lr-net-bad' : 'lr-net-good' }, `${r.NetPerYear < 0 ? '−' : '+'}${count(Math.round(Math.abs(r.NetPerYear)))}`), count(r.Stockpile)]))
      : h('p', { class: 'empty' }, 'Nothing is mined or used yet.'),
    h('p', { class: 'dim' }, 'Use is what the job at the head of each production line takes at its present rate.'),
  ];
}

function worst(rows) {
  for (const status of ['critical', 'low']) if (rows.some(r => r.Status === status)) return badge(status);
  return rows.some(r => r.Status === 'healthy') ? badge('healthy') : null;
}

/** A fleet's speed: its slowest ship's warp speed, when the browser sees every ship. */
function fleetSpeed(galaxy, fleet) {
  const speeds = (fleet.Ships ?? []).map(s => Number(galaxy.find(s.Id)?.entity.views.WarpAbilityView?.MaxSpeedMps));
  return speeds.length && speeds.every(s => s > 0) ? Math.min(...speeds) : 0;
}

function placeOf(galaxy, colonyId) {
  const found = galaxy.find(colonyId);
  if (!found) return null;
  const position = found.entity.views.PositionView ?? found.system.entities.get(found.entity.views.ColonyView?.PlanetEntityId)?.views.PositionView;
  return position && { system: found.system.id, at: position.AbsolutePosition };
}

function routesSection(galaxy, state, ctx, redraw) {
  const colonies = galaxy.colonies();
  const fleets = galaxy.fleets ?? [];
  const form = state.form;
  form.source ??= colonies[0]?.entity.id;
  form.dest ??= colonies.find(c => c.entity.id !== form.source)?.entity.id;
  form.fleet ??= fleets[0]?.Id;
  const source = colonies.find(c => c.entity.id === form.source);
  const goods = (source?.entity.views.CargoStorageView?.Stores ?? []).flatMap(s => s.Items ?? []).filter(i => i.CargoId && Number(i.Units) > 0);
  if (!goods.some(g => g.CargoId === form.cargo)) form.cargo = goods[0]?.CargoId;
  const pick = (key, label, value, options) => select({ 'data-key': `lr-${key}`, 'aria-label': label, value: String(value ?? ''),
    onchange: e => { form[key] = key === 'cargo' ? e.target.value : +e.target.value; redraw(); } }, options);

  const add = async () => {
    const from = placeOf(galaxy, form.source), to = placeOf(galaxy, form.dest);
    const fleet = fleets.find(f => f.Id === form.fleet), good = goods.find(g => g.CargoId === form.cargo);
    const sameSystem = from && to && from.system === to.system;
    const route = {
      Id: '', SourceId: form.source ?? 0, SourceName: source?.entity.name ?? '', DestId: form.dest ?? 0,
      DestName: colonies.find(c => c.entity.id === form.dest)?.entity.name ?? '', FleetId: form.fleet ?? 0, FleetName: fleet?.Name ?? '',
      CargoId: form.cargo ?? '', CargoName: good?.Name ?? '', Quantity: Math.floor(form.quantity || 0),
      DistanceM: sameSystem ? Math.hypot(to.at.X - from.at.X, to.at.Y - from.at.Y, to.at.Z - from.at.Z) : 0,
      SpeedMps: sameSystem && fleet ? fleetSpeed(galaxy, fleet) : 0,
    };
    await change({ Op: 'add', Route: route });
  };
  const change = async request => {
    try {
      const result = await post('routes', { ...request, Routes: state.routes });
      state.routes = result.Routes;
      localStorage.setItem(ROUTES_KEY, JSON.stringify(state.routes));
      state.routeError = result.Error;
    } catch (e) { state.routeError = `The route was not changed: ${e.message}`; }
    redraw();
  };
  const dispatch = route => ctx.send([{ $type: 'FleetHaulContractCommand', TargetEntityId: route.FleetId, SourceId: route.SourceId, DestId: route.DestId, CargoId: route.CargoId }],
    `${route.FleetName} runs ${route.CargoName} from ${route.SourceName} to ${route.DestName}.`);

  const colonyOptions = colonies.map(c => h('option', { value: c.entity.id }, c.entity.name));
  return [
    h('h3', null, 'Freight routes'),
    state.routes.length
      ? h('table', { class: 'lr-routes' },
        h('thead', null, h('tr', null, ['Route', 'Fleet', 'Cargo', 'Quantity', 'Distance', 'Round trip', ''].map(t => h('th', null, t)))),
        h('tbody', null, state.routes.map(r => h('tr', { class: r.Active ? null : 'lr-paused' },
          h('td', null, `${r.SourceName} → ${r.DestName}`), h('td', null, r.FleetName), h('td', null, r.CargoName), h('td', null, count(r.Quantity)),
          h('td', null, r.DistanceM > 0 ? distance(r.DistanceM) : 'other system'), h('td', null, days(r.EtaDays)),
          h('td', { class: 'lr-actions' },
            h('button', { onclick: () => change({ Op: 'toggle', RouteId: r.Id }) }, r.Active ? 'Pause' : 'Resume'),
            h('button', { disabled: !r.Active, title: 'Give the fleet this haul as an order', onclick: () => dispatch(r) }, 'Dispatch'),
            h('button', { 'aria-label': `Remove the route ${r.SourceName} to ${r.DestName}`, onclick: () => change({ Op: 'remove', RouteId: r.Id }) }, 'Remove'))))))
      : h('p', { class: 'empty' }, 'No freight routes are planned.'),
    h('div', { class: 'b4-row lr-form' },
      h('label', null, 'From ', pick('source', 'Load at', form.source, colonyOptions)),
      h('label', null, 'To ', pick('dest', 'Unload at', form.dest, colonyOptions.map(o => o.cloneNode(true)))),
      h('label', null, 'Fleet ', pick('fleet', 'Fleet', form.fleet, fleets.map(f => h('option', { value: f.Id }, f.Name)))),
      h('label', null, 'Cargo ', pick('cargo', 'Cargo', form.cargo, goods.map(g => h('option', { value: g.CargoId }, g.Name)))),
      h('label', null, 'Quantity ', h('input', { 'data-key': 'lr-quantity', type: 'number', min: 1, step: 1, value: String(form.quantity ?? 1000),
        onchange: e => { form.quantity = +e.target.value; } })),
      h('button', { class: 'primary', onclick: add }, 'Plan route')),
    state.routeError && h('p', { class: 'warn' }, state.routeError),
  ];
}

/** Every shipyard line the faction has, with its colony. */
function shipyards(galaxy) {
  return galaxy.colonies().flatMap(({ entity }) => (entity.views.IndustryView?.ProductionLines ?? [])
    .filter(l => l.IsShipyard).map(line => ({ key: `${entity.id}:${line.Id}`, colony: entity.name, line })));
}

function classInput(item) {
  const design = shipDesigns.find(d => d.Id === item.DesignId);
  return { Name: item.Name, MassKg: Number(design?.MassPerUnit) || 0, IndustryPoints: item.IndustryPointsPerUnit,
    Costs: (item.Costs ?? []).map(c => ({ Name: c.Name, PerUnit: c.PerUnit })), Parts: design?.Parts ?? [] };
}

function refitSection(galaxy, state, redraw) {
  const yards = shipyards(galaxy);
  if (!yards.length) return [h('h3', null, 'Shipyard refit & retool'), h('p', { class: 'empty' }, 'The faction has no shipyard.')];
  const form = state.refit;
  const yard = yards.find(y => y.key === form.yard) ?? yards[0];
  const items = yard.line.Constructibles ?? [];
  const current = items.find(c => c.Name === form.current) ?? items.find(c => c.Name === yard.line.RepeatItemName) ?? items[0];
  const target = items.find(c => c.Name === form.target) ?? items.find(c => c !== current) ?? items[0];
  const pick = (key, label, value, options) => select({ 'data-key': `lr-refit-${key}`, 'aria-label': label, value: value ?? '',
    onchange: e => { form[key] = e.target.value; redraw(); } }, options);
  const head = [h('h3', null, 'Shipyard refit & retool'),
    h('div', { class: 'b4-row lr-form' },
      h('label', null, 'Shipyard ', pick('yard', 'Shipyard', yard.key, yards.map(y => h('option', { value: y.key }, `${y.colony}: ${y.line.Name}`)))),
      h('label', null, 'Current class ', pick('current', 'Current class', current?.Name, items.map(c => h('option', { value: c.Name }, c.Name)))),
      h('label', null, 'Target class ', pick('target', 'Target class', target?.Name, items.map(c => h('option', { value: c.Name }, c.Name)))))];
  if (!current || !target) return [...head, h('p', { class: 'empty' }, 'This shipyard can build no class yet.')];

  // What the yard does for this class today. Its practice is told apart: the estimate counts it for the practised class alone.
  const efficiency = Number(target.Efficiency ?? 1) / (target.Name === yard.line.RepeatItemName ? 1 + (Number(yard.line.RepeatBonus) || 0) : 1);
  const request = {
    Yard: { Name: yard.line.Name, RatePerDay: Number(target.LinePointsPerDay) * efficiency || Number(yard.line.CurrentRatePerDay) || 0,
      SlipSizeT: Number(yard.line.SlipSize) || 0, RepeatItemName: yard.line.RepeatItemName ?? '', RepeatBonus: Number(yard.line.RepeatBonus) || 0 },
    Current: classInput(current), Target: classInput(target),
  };
  const key = JSON.stringify(request);
  if (state.refitKey !== key) {
    state.refitKey = key;
    post('refit', request).then(r => { state.estimate = r; state.refitError = null; }, e => { state.refitError = e.message; }).finally(redraw);
  }
  const e = state.estimate;
  if (state.refitError) return [...head, h('p', { class: 'warn' }, `The estimate did not come: ${state.refitError}`)];
  if (!e || e.Current !== current.Name || e.Target !== target.Name) return [...head, h('p', { class: 'dim' }, 'Working out the estimate…')];
  const signed = v => h('span', { class: v > 0 ? 'lr-net-bad' : v < 0 ? 'lr-net-good' : '' }, `${v > 0 ? '+' : v < 0 ? '−' : ''}${count(Math.abs(v))}`);
  const tons = v => `${short(v)} t`;
  return [...head,
    table(['', e.Current, e.Target, 'Change'], [
      ['Tonnage', tons(e.CurrentTons), tons(e.TargetTons), h('span', null, `${e.TonnageDelta >= 0 ? '+' : '−'}${tons(Math.abs(e.TonnageDelta))}`)],
      ['Build time a hull', days(e.CurrentBuildDays), days(e.TargetBuildDays), e.CurrentBuildDays != null && e.TargetBuildDays != null ? days(e.TargetBuildDays - e.CurrentBuildDays) : '—'],
      ...e.Costs.map(c => [c.Resource, count(c.Current), count(c.Target), signed(c.Delta)]),
      [h('strong', null, 'All minerals'), '', '', signed(e.MineralDelta)],
    ]),
    h('ul', { class: 'lr-summary' },
      h('li', null, e.FitsSlip ? 'The target fits the slipway.' : h('span', { class: 'warn' }, `The target is larger than the ${tons(request.Yard.SlipSizeT)} slipway.`)),
      h('li', null, `Refit from ${e.Current}: ${count(e.RefitPoints)} refit points, about ${days(e.RefitDays)} at this yard.`),
      h('li', null, e.Retool
        ? `Retooling: the yard is practised on ${request.Yard.RepeatItemName || 'nothing'}; each ${e.Target} hull takes about ${days(e.RetoolDays)} longer until it has practised again.`
        : `No retool: the yard is already practised on ${e.Target}.`)),
  ];
}

export function install(ctx) {
  const { galaxy } = ctx;
  const state = { routes: loadRoutes(), form: { quantity: 1000 }, refit: {}, forecast: null, forecastKey: null, version: 0 };
  const redraw = () => { state.version++; win.body.shownKey = null; };
  const win = floatingWindow('lr-window', 'Logistics & Refit', body => {
    const now = galaxy.time?.at ?? 0;
    const forecastKey = JSON.stringify([Math.floor(now / 86400000), galaxy.colonies().length]);
    if (state.forecastKey !== forecastKey) {
      state.forecastKey = forecastKey;
      post('forecast', forecastInput(galaxy)).then(f => { state.forecast = f; state.forecastError = null; }, e => { state.forecastError = e.message; }).finally(redraw);
    }
    render(body, JSON.stringify([state.version, forecastKey, (galaxy.fleets ?? []).length]), () => h('div', { class: 'lr-body' },
      h('section', { class: 'lr-part' }, forecastSection(state)),
      h('section', { class: 'lr-part' }, routesSection(galaxy, state, ctx, redraw)),
      h('section', { class: 'lr-part' }, refitSection(galaxy, state, redraw))));
  });
  toolButton('Logistics', () => win.toggle());
}
