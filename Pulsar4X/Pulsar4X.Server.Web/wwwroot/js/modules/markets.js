// The Market panel (our offices' books, listings, price history, price intel and profit hints) and the Finance panel
// (balance, ledger, income and expense by category, assets valuation).

import { facts, h, table } from '../dom.js';
import { count, date, money, num, time } from '../format.js';
import { openGoodInspector, profitPanel, sankey, shippingPanel } from './economy-visuals.js';

const ui = { office: null, good: null, listing: { CargoId: '', SellQuantity: 0, Ask: 0, BuyQuantity: 0, Bid: 0, Reserve: 0 }, intel: new Map(), ledgerFilter: '' };

/** Our colonies with a market book. */
function offices(galaxy) {
  return galaxy.colonies().filter(c => c.entity.views.MarketView);
}

/** Close prices, oldest first, drawn as a line on a small canvas. */
function chart(days) {
  const canvas = h('canvas', { class: 'ce-chart', width: 320, height: 90, 'aria-label': 'Price history' });
  const closes = days.map(d => num(d.Close)).filter(Number.isFinite);
  const g = canvas.getContext('2d');
  if (!g || closes.length < 2) return closes.length < 2 ? h('p', { class: 'dim' }, 'Not enough trading days for a chart.') : canvas;
  const low = Math.min(...closes), high = Math.max(...closes), spread = high - low || 1;
  g.strokeStyle = '#6cb4ff';
  g.lineWidth = 1.5;
  g.beginPath();
  closes.forEach((c, i) => {
    const x = 4 + (i / (closes.length - 1)) * 312, y = 86 - ((c - low) / spread) * 78;
    if (i) g.lineTo(x, y); else g.moveTo(x, y);
  });
  g.stroke();
  g.fillStyle = '#9aa7b8';
  g.font = '10px sans-serif';
  g.fillText(money(high), 4, 10);
  g.fillText(money(low), 4, 88);
  return canvas;
}

async function loadIntel(colonyId, ctx) {
  try {
    const [intel, hints] = await Promise.all([ctx.wire.request('priceIntel', { ColonyId: colonyId }), ctx.wire.request('profitHints', { ColonyId: colonyId })]);
    ui.intel.set(colonyId, { intel, hints });
  } catch (e) { ui.intel.set(colonyId, { error: e.message }); }
  ctx.redraw();
}

function intelBlock(colonyId, ctx) {
  const got = ui.intel.get(colonyId);
  return h('details', { 'data-key': `intel-${colonyId}`, class: 'ce-section' },
    h('summary', null, 'Price intel and profit hints'),
    h('button', { 'data-key': `intel-load-${colonyId}`, onclick: () => loadIntel(colonyId, ctx) }, got ? 'Refresh' : 'Ask the market head'),
    got?.error && h('p', { class: 'warn' }, got.error),
    got?.intel && (got.intel.Unlocked
      ? table(['Good', 'Our ask', 'Our bid', 'Better bids', 'Lower asks'], got.intel.Goods.map(g => [g.Name, g.OurAsk != null ? money(g.OurAsk) : '—', g.OurBid != null ? money(g.OurBid) : '—',
        g.HigherBids.map(q => money(q.Price ?? q.Bid ?? 0)).join(', ') || '—', g.LowerAsks.map(q => money(q.Price ?? q.Ask ?? 0)).join(', ') || '—']))
      : h('p', { class: 'dim' }, got.intel.Reason || 'Price intel is locked.')),
    got?.hints && (got.hints.Unlocked
      ? table(['Good', 'Sells for', 'Costs', 'Margin'], got.hints.Hints.map(p => [p.Name, money(p.SellPrice), money(p.UnitCost),
        p.MarginPercent != null ? `${money(p.Margin)} (${Math.round(num(p.MarginPercent))}%)` : money(p.Margin)]))
      : h('p', { class: 'dim' }, got.hints.Reason || 'Profit hints are locked.')));
}

function listingForm(colonyId, market, ctx) {
  const d = ui.listing, choices = [...market.Goods.map(g => ({ CargoId: g.CargoId, Name: g.Name })), ...(market.Addable ?? [])];
  if (!choices.length) return null;
  if (!choices.some(c => c.CargoId === d.CargoId)) {
    d.CargoId = choices[0].CargoId;
    const row = market.Goods.find(g => g.CargoId === d.CargoId);
    if (row) Object.assign(d, { SellQuantity: num(row.SellQuantity), Ask: num(row.Ask), BuyQuantity: num(row.BuyQuantity), Bid: num(row.Bid), Reserve: num(row.Reserve) });
  }
  const field = (name, label) => h('label', { class: 'ce-field' }, label,
    h('input', { type: 'number', min: 0, step: 'any', value: String(d[name]), 'data-key': `listing-${name}`, class: 'ce-num', oninput: e => { d[name] = Number(e.target.value) || 0; } }));
  return h('form', { class: 'ce-form', onsubmit: e => {
    e.preventDefault();
    ctx.send([{ $type: 'SetMarketListingCommand', TargetEntityId: colonyId, CargoId: d.CargoId, SellQuantity: Math.round(d.SellQuantity), Ask: d.Ask,
      BuyQuantity: Math.round(d.BuyQuantity), Bid: d.Bid, Reserve: Math.round(d.Reserve) }], 'The listing is posted.');
  } },
    h('h5', null, 'Post or change a listing'),
    h('select', { 'data-key': 'listing-good', 'aria-label': 'Good', onchange: e => { d.CargoId = e.target.value; const row = market.Goods.find(g => g.CargoId === d.CargoId);
      Object.assign(d, row ? { SellQuantity: num(row.SellQuantity), Ask: num(row.Ask), BuyQuantity: num(row.BuyQuantity), Bid: num(row.Bid), Reserve: num(row.Reserve) } : { SellQuantity: 0, Ask: 0, BuyQuantity: 0, Bid: 0, Reserve: 0 });
      ctx.redraw(); } },
    choices.map(c => h('option', { value: c.CargoId, selected: c.CargoId === d.CargoId }, c.Name))),
    field('SellQuantity', 'Sell'), field('Ask', 'Ask'), field('BuyQuantity', 'Buy'), field('Bid', 'Bid'), field('Reserve', 'Reserve'),
    h('button', { class: 'primary', type: 'submit', 'data-key': 'listing-post' }, 'Post'));
}

function officeBlock({ system, entity }, ctx, all) {
  const market = entity.views.MarketView, history = entity.views.MarketHistoryView?.Goods ?? [];
  const chosen = market.Goods.find(g => g.CargoId === ui.good) ?? market.Goods[0];
  const days = history.find(g => g.CargoId === chosen?.CargoId)?.Days ?? [];
  return h('details', { 'data-key': `office-${entity.id}`, class: 'ce-section', open: ui.office === entity.id || ui.office == null },
    h('summary', null, `${entity.name} · ${system.name} · ${market.Goods.length} goods${market.ExchangeOpen === false ? ' · exchange closed' : ''}`),
    market.Goods.length === 0 ? h('p', { class: 'dim' }, 'Nothing listed.')
      : h('table', { class: 'ce-book' },
        h('thead', null, h('tr', null, ['Good', 'Stock', 'Reserve', 'Buying', 'Bid', 'Selling', 'Ask', ''].map(t => h('th', null, t)))),
        h('tbody', null, market.Goods.map(g => h('tr', { class: g.CargoId === chosen?.CargoId ? 'ce-chosen' : null },
          h('td', null, h('button', { class: 'link', onclick: () => { ui.good = g.CargoId; ui.office = entity.id; ctx.redraw(); } }, g.Name), g.BuyerCantPay ? h('span', { class: 'warn' }, ' (no funds)') : null,
            h('button', { class: 'link ev-inspect', title: `Inspect ${g.Name}`, 'data-key': `inspect-${entity.id}-${g.CargoId}`, onclick: () => openGoodInspector(all, g.CargoId) }, 'ⓘ')),
          h('td', null, count(g.Stock)), h('td', null, count(g.Reserve)), h('td', null, count(g.BuyQuantity)), h('td', null, money(g.Bid)),
          h('td', null, count(g.SellQuantity)), h('td', null, money(g.Ask)),
          h('td', null, market.CanEdit && h('button', { class: 'danger', title: 'Take the listing down',
            onclick: () => ctx.send([{ $type: 'ClearMarketListingCommand', TargetEntityId: entity.id, CargoId: g.CargoId }], 'The listing is down.') }, '×')))))),
    chosen && h('div', { class: 'ce-chartbox' }, h('h5', null, `${chosen.Name}: closing price`), chart(days)),
    market.CanEdit && listingForm(entity.id, market, ctx),
    intelBlock(entity.id, ctx));
}

/** The Market panel. */
export function marketPanel(galaxy, ctx) {
  const all = offices(galaxy);
  if (!all.length) return h('p', { class: 'empty' }, 'None of our colonies has a market office.');
  return [all.map(o => officeBlock(o, ctx, all)), profitPanel(all), shippingPanel(galaxy)];
}

const LINES = [['Bank', 'Bank'], ['Ships', 'Ships'], ['InstallationsAndComponents', 'Installations and parts'], ['Stockpiles', 'Stockpiles'],
  ['InProduction', 'In production'], ['Tech', 'Technology'], ['Total', 'Total']];

/** The Finance panel. */
export function financePanel(galaxy, ctx) {
  const f = galaxy.faction;
  if (!f) return h('p', { class: 'empty' }, 'Waiting for the faction.');
  const rows = f.Transactions ?? [];
  const byCategory = new Map();
  for (const t of rows) {
    const c = byCategory.get(t.Category) ?? { income: 0, expense: 0 };
    if (num(t.Amount) >= 0) c.income += num(t.Amount); else c.expense += num(t.Amount);
    byCategory.set(t.Category, c);
  }
  const income = [...byCategory.values()].reduce((n, c) => n + c.income, 0), expense = [...byCategory.values()].reduce((n, c) => n + c.expense, 0);
  const filter = ui.ledgerFilter.toLowerCase();
  const shown = rows.filter(t => !filter || `${t.Category} ${t.Description}`.toLowerCase().includes(filter));
  const a = f.AssetsValuation;
  return [
    facts([['Balance', money(f.Funds)], ['Income (recent)', money(income)], ['Spending (recent)', money(expense)], ['Net', money(income + expense)],
      ['Crew on payroll', f.CrewOnPayroll ? count(f.CrewOnPayroll) : null]]),
    h('details', { 'data-key': 'fin-sankey', class: 'ce-section', open: true }, h('summary', null, 'Cashflow'), sankey(rows)),
    h('details', { 'data-key': 'fin-cats', class: 'ce-section', open: true },
      h('summary', null, 'By category'),
      table(['Category', 'Income', 'Spending'], [...byCategory].sort((x, y) => (x[1].expense + x[1].income) - (y[1].expense + y[1].income)).map(([name, c]) => [name, money(c.income), money(c.expense)]))),
    a && h('details', { 'data-key': 'fin-assets', class: 'ce-section', open: true },
      h('summary', null, 'Assets valuation'),
      table(['', 'At build cost', 'At market'], LINES.map(([key, label]) => [label, money(a[key]?.Build ?? 0), money(a[key]?.Market ?? 0)])),
      h('p', { class: 'dim' }, `${count(a.PopulationHeadCount)} people.`)),
    h('details', { 'data-key': 'fin-ledger', class: 'ce-section', open: true },
      h('summary', null, `Ledger · ${rows.length} lines`),
      h('input', { type: 'search', 'data-key': 'ledger-filter', placeholder: 'Filter', value: ui.ledgerFilter, 'aria-label': 'Filter the ledger', oninput: e => { ui.ledgerFilter = e.target.value; ctx.redraw(); } }),
      table(['Date', 'Category', 'What', 'Amount'], shown.map(t => [date(time(t.Date)), t.Category, t.Count > 1 ? `${t.Description} ×${t.Count}` : t.Description, money(t.Amount)]))),
  ];
}
