// More of a colony, under its summary in the Colonies tab: the power grid, workforce and needs, the air, mining here and
// across our colonies, installations, and the warehouse's stock rules with a form to change them.

import { bar, facts, h, table } from '../dom.js';
import { count, num, percent, short } from '../format.js';
import { colonyLayout, migrationCard } from './colony-layout.js';
import { globeWidget } from './planet-globe-3d.js';

const rules = { cargo: '', min: '', max: '', filter: '' };

function section(key, title, note, ...body) {
  return h('details', { 'data-key': `cd-${key}`, class: 'ce-section' }, h('summary', null, note ? `${title} · ${note}` : title), body);
}

/** A small line chart of generation and demand (kW) from the grid's daily samples. */
function powerChart(history) {
  if (history.length < 2) return null;
  const canvas = h('canvas', { class: 'ce-chart', width: 320, height: 80, 'aria-label': 'Power made and wanted, by day' });
  const g = canvas.getContext('2d');
  if (!g) return null;
  const top = Math.max(1, ...history.map(s => Math.max(num(s.Generation_kW), num(s.Demand_kW))));
  for (const [key, colour] of [['Generation_kW', '#6cd47c'], ['Demand_kW', '#ff9f5a']]) {
    g.strokeStyle = colour;
    g.beginPath();
    history.forEach((s, i) => {
      const x = 2 + (i / (history.length - 1)) * 316, y = 78 - (num(s[key]) / top) * 74;
      if (i) g.lineTo(x, y); else g.moveTo(x, y);
    });
    g.stroke();
  }
  return h('figure', null, canvas, h('figcaption', { class: 'dim' }, `Green: made. Orange: wanted. Top ${short(top)} kW, ${history.length} days.`));
}

function power(p) {
  if (!p) return null;
  const headroom = num(p.Generation_kW) - num(p.Demand_kW);
  return section('power', 'Power grid', `${short(num(p.Generation_kW))} of ${short(num(p.Demand_kW))} kW`,
    facts([
      ['Made', `${short(num(p.Generation_kW))} kW`], ['Wanted', `${short(num(p.Demand_kW))} kW`], ['Delivered', `${short(num(p.Delivered_kW))} kW`],
      ['Headroom', `${short(headroom)} kW`], ['Grid efficiency', percent(p.GridEfficiency)],
      ['Storage', num(p.StoreMax_kJ) > 0 && `${short(num(p.StoreMax_kJ) / 3600)} kWh`],
      ['Life support', `${short(num(p.LifeSupport_kW))} kW for ${count(p.LifeSupportColonists)} people`],
    ]),
    headroom < 0 && h('p', { class: 'warn' }, 'The grid is short: the lowest priorities go without.'),
    (p.Tiers ?? []).length > 0 && h('div', null, h('h5', null, 'By priority'),
      [...p.Tiers].sort((a, b) => num(a.TierRank) - num(b.TierRank)).map(t => h('div', null, h('span', null, `${t.TierRank}. ${t.Tier}: ${short(num(t.Demand_kW))} kW`), bar(num(t.Satisfaction), percent(t.Satisfaction))))),
    (p.Plants ?? []).length > 0 && h('div', null, h('h5', null, 'Plants'),
      table(['Plant', 'Kind', 'Count', 'Now kW', 'Full kW', 'Note'], p.Plants.map(r => [r.Name, r.Kind, count(r.Count), short(num(r.ActualOutput_kW ?? r.Output_kW)), short(num(r.Nameplate_kW)), r.Status || r.Note || (r.FuelName ? `${r.FuelName} ${short(num(r.FuelAtFull_kgPerDay))} kg/day` : '')]))),
    (p.Consumers ?? []).length > 0 && h('div', null, h('h5', null, 'Consumers'),
      table(['Consumer', 'Priority', 'Count', 'Draw kW'], [...p.Consumers].sort((a, b) => num(a.TierRank) - num(b.TierRank)).map(r => [r.Name, r.Tier, count(r.Count), short(num(r.Draw_kW))]))),
    powerChart(p.History ?? []));
}

function people(v) {
  const w = v.WorkforceView, n = v.ColonyNeedsView, c = v.ColonizableView;
  if (!w && !n) return null;
  return section('people', 'Workforce and welfare', w ? `${count(num(w.Employed) + num(w.Commuters))} at work` : null,
    w && facts([['Employed', count(w.Employed)], ['Commuters', num(w.Commuters) > 0 && count(w.Commuters)], ['Needed', count(w.Required)],
      ['Civilians', w.Civilians != null && count(w.Civilians)], ['Unemployed', w.Unemployed != null && count(w.Unemployed)]]),
    w?.Tiers?.length > 0 && table(['Staffing tier', 'Needed', 'Staffed'], w.Tiers.map(t => [t.Tier ?? t.Name ?? '', count(t.Required ?? t.Needed), count(t.Staffed ?? t.Filled)])),
    n && facts([['Satisfaction', n.Satisfaction != null && `${Math.round(num(n.Satisfaction))}%`],
      ...['Food', 'Water', 'Goods', 'Medicine', 'Luxuries'].map(k => [k, n[`${k}DaysOfStock`] != null && `${Math.round(num(n[`${k}DaysOfStock`]))} days in store`])]),
    c && facts([['Habitability', c.Habitability != null && percent(c.Habitability)], ['Cost to live', c.ColonyCost != null && short(num(c.ColonyCost))]]));
}

function air(body) {
  const a = body?.views.AtmosphereView;
  if (!a) return null;
  const gases = a.Composition ?? [];
  return section('air', 'Atmosphere', `${short(num(a.PressureAtm))} atm`,
    facts([['Pressure', `${short(num(a.PressureAtm))} atm`], ['Surface temperature', `${Math.round(num(a.SurfaceTemperatureC))} °C`],
      ['Water', a.Hydrosphere && `${Math.round(num(a.HydrosphereExtentPercent))}% of the surface`]]),
    gases.length > 0 && table(['Gas', 'Share', 'Partial pressure'], gases.map(g => [g.Name, `${short(num(g.Percent))}%`, `${short(num(g.PartialPressureAtm))} atm`])));
}

function mining(v) {
  const m = v.ColonyMiningView;
  if (!m) return null;
  const rows = (m.Minerals ?? []).filter(r => num(r.AvailableToMine) > 0 || num(r.AnnualProduction) > 0 || num(r.Stockpile) > 0);
  return section('mining', 'Mining', `${count(m.NumberOfMines)} mines`,
    rows.length > 0 && table(['Mineral', 'Layer', 'Access', 'Per year', 'Body total', 'In ground', 'In store'],
      rows.map(r => [r.Name, r.Layer, percent(r.Accessibility), count(r.AnnualProduction), count(r.BodyAnnualProduction), r.AvailableToMine == null ? '?' : short(num(r.AvailableToMine)), r.Stockpile == null ? '—' : count(r.Stockpile)])),
    (m.Mines ?? []).length > 0 && h('div', null, h('h5', null, 'Mines here'),
      table(['Design', 'Layer', 'Count', 'kg a year', 'Minerals'], m.Mines.map(d => [d.Name, d.Layer, count(d.Count), short(num(d.KgPerYear)), [...d.MainMinerals, ...d.ByProducts].join(', ')]))),
    (m.MineDesigns ?? []).length > 0 && h('p', { class: 'dim' }, `Mine designs we can build: ${m.MineDesigns.map(d => d.Name).join(', ')}. Queue them in the Production tab.`));
}

/** Annual output of every mineral, summed over our colonies (the desktop Mining overview). */
function miningOverview(colonies) {
  const total = new Map();
  for (const { entity } of colonies)
    for (const r of entity.views.ColonyMiningView?.Minerals ?? []) {
      if (!num(r.AnnualProduction)) continue;
      const t = total.get(r.Name) ?? { year: 0, bodies: 0 };
      total.set(r.Name, { year: t.year + num(r.AnnualProduction), bodies: t.bodies + 1 });
    }
  if (!total.size) return null;
  return section('mining-all', 'Mining across our colonies', `${total.size} minerals`,
    table(['Mineral', 'Per year', 'Colonies'], [...total].sort((a, b) => b[1].year - a[1].year).map(([name, t]) => [name, count(t.year), count(t.bodies)])));
}

function installations(v) {
  const groups = v.InstallationsView?.Installations ?? [];
  if (!groups.length) return null;
  return section('installations', 'Installations', `${groups.length} kinds`,
    table(['Installation', 'Count'], groups.map(g => [g.Name ?? g.DesignName ?? '', count(g.Count ?? g.Number ?? 1)])));
}

function stock(colonyId, v, ctx) {
  const c = v.CargoStorageView;
  if (!c) return null;
  const all = c.StockRules ?? [], filter = rules.filter.toLowerCase();
  const shown = all.filter(r => !filter || r.Name.toLowerCase().includes(filter));
  const items = (c.Stores ?? []).flatMap(s => s.Items).filter((i, k, list) => list.findIndex(j => j.Name === i.Name) === k);
  const set = r => ctx.send([{ $type: 'SetStockRuleCommand', TargetEntityId: colonyId, CargoId: r.cargo, Min: r.min === '' ? null : Number(r.min), Max: r.max === '' ? null : Number(r.max) }], 'The stock rule is set.');
  return section('stock', 'Warehouse and stock rules', `${all.length} rules`,
    facts([['Stored', `${short(num(c.TotalStoredMassKg) / 1000)} t`], ['Transfer rate', `${short(num(c.TransferRateKgPerSec))} kg/s`]]),
    h('input', { type: 'search', 'data-key': 'stock-filter', placeholder: 'Filter goods', value: rules.filter, 'aria-label': 'Filter the stock rules', oninput: e => { rules.filter = e.target.value; ctx.redraw(); } }),
    shown.length > 0 && table(['Good', 'Stock', 'Make up to', 'Sell above', 'Buy below', 'Recycle above', ''], shown.map(r => [
      r.IsColonyNeed ? `${r.Name} (need)` : r.Name, count(r.Stock), r.Min ?? '—', r.Max ?? '—', r.MarketMin ?? '—', r.IndustryMax ?? '—',
      h('button', { class: 'danger', title: 'Clear the rule', onclick: () => ctx.send([{ $type: 'ClearStockRuleCommand', TargetEntityId: colonyId, CargoId: r.CargoId }], 'The rule is cleared.') }, '×')])),
    (items.length > 0 || all.length > 0) && h('form', { class: 'ce-form', onsubmit: e => { e.preventDefault(); if (rules.cargo) set(rules); } },
      h('select', { 'data-key': 'stock-good', 'aria-label': 'Good', onchange: e => { rules.cargo = e.target.value; } },
        h('option', { value: '' }, 'Choose a good…'),
        [...new Map([...all.map(r => [r.CargoId, r.Name]), ...items.filter(i => i.CargoId).map(i => [i.CargoId, i.Name])])].map(([id, name]) => h('option', { value: id, selected: id === rules.cargo }, name))),
      h('input', { type: 'number', min: 0, class: 'ce-num', placeholder: 'Min', 'aria-label': 'Make up to', value: rules.min, oninput: e => { rules.min = e.target.value; } }),
      h('input', { type: 'number', min: 0, class: 'ce-num', placeholder: 'Max', 'aria-label': 'Sell above', value: rules.max, oninput: e => { rules.max = e.target.value; } }),
      h('button', { class: 'primary', type: 'submit' }, 'Set rule')));
}

/** What goes under the colony's summary. */
export function colonyExtra({ system, entity }, galaxy, ctx) {
  const v = entity.views;
  const body = system.entities.get(v.ColonyView?.PlanetEntityId);
  return h('div', { class: 'ce-colony' },
    globeWidget('colony', system, body), colonyLayout(entity.id, v), migrationCard(v),
    power(v.ColonyPowerView), people(v), air(body), mining(v), miningOverview(galaxy.colonies()), installations(v), stock(entity.id, v, ctx));
}
