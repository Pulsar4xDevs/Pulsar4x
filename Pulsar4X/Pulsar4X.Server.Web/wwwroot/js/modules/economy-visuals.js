// Pictures for the Finance and Market panels: the ledger as a Sankey cashflow (income sources -> treasury -> spending, like
// the desktop LedgerSankeyLayout), the Good inspector dialog, cross-office profit hints, and the freight overview.
// Everything is SVG built with attributes, or text; nothing goes in as HTML or inline style.

import { facts, h, table } from '../dom.js';
import { count, money, num, short } from '../format.js';

const NS = 'http://www.w3.org/2000/svg';
const SANKEY_W = 640, SANKEY_H = 260, NODE = 14;

function s(tag, attributes, ...children) {
  const element = document.createElementNS(NS, tag);
  for (const [name, value] of Object.entries(attributes ?? {})) if (value != null && value !== false) element.setAttribute(name, String(value));
  element.append(...children.flat(Infinity).filter(c => c != null && c !== false));
  return element;
}

/** Income and spending by ledger category: [{ name, amount }] each, biggest first, amounts positive. */
export function cashflow(transactions) {
  const income = new Map(), spending = new Map();
  for (const t of transactions ?? []) {
    const a = num(t.Amount);
    if (a > 0) income.set(t.Category, (income.get(t.Category) ?? 0) + a);
    else if (a < 0) spending.set(t.Category, (spending.get(t.Category) ?? 0) - a);
  }
  const list = m => [...m].map(([name, amount]) => ({ name, amount })).sort((x, y) => y.amount - x.amount);
  return { income: list(income), spending: list(spending) };
}

/** Stacks the rows down one side of the diagram, each as tall as its share of the bigger side's total. */
function stack(rows, total, height) {
  const gap = 6, usable = height - gap * Math.max(0, rows.length - 1);
  let y = 0;
  return rows.map(r => { const hgt = Math.max(2, usable * r.amount / total); const at = { ...r, y, h: hgt }; y += hgt + gap; return at; });
}

/** The Sankey cashflow of the recent ledger. */
export function sankey(transactions) {
  const { income, spending } = cashflow(transactions);
  if (!income.length && !spending.length) return h('p', { class: 'dim' }, 'No money has moved yet.');
  const totalIn = income.reduce((n, r) => n + r.amount, 0), totalOut = spending.reduce((n, r) => n + r.amount, 0);
  const total = Math.max(totalIn, totalOut, 1), net = totalIn - totalOut;
  const top = 12, height = SANKEY_H - top * 2;
  const left = stack(income, total, height), right = stack(spending, total, height);
  const cx = SANKEY_W / 2 - NODE / 2, lx = 150, rx = SANKEY_W - 150 - NODE;
  const treasuryH = Math.max(4, height * Math.max(totalIn, totalOut) / total);
  let inY = top, outY = top;
  const band = (x1, y1, h1, x2, y2, h2, cls, label) => {
    const mid = (x1 + x2) / 2;
    return s('path', { class: `ev-band ${cls}`, d: `M${x1} ${y1} C${mid} ${y1} ${mid} ${y2} ${x2} ${y2} L${x2} ${y2 + h2} C${mid} ${y2 + h2} ${mid} ${y1 + h1} ${x1} ${y1 + h1} Z` },
      s('title', null, label));
  };
  const scaleT = treasuryH / Math.max(totalIn, totalOut, 1);
  return h('figure', { class: 'ev-sankey' },
    s('svg', { viewBox: `0 0 ${SANKEY_W} ${SANKEY_H}`, class: 'ev-sankey-svg', role: 'img', 'aria-label': 'Cashflow: income sources into the treasury and out to spending' },
      left.map(r => {
        const th = r.amount * scaleT, path = band(lx + NODE, top + r.y, r.h, cx, inY, th, 'ev-in', `${r.name}: ${money(r.amount)}`);
        inY += th;
        return [path, s('rect', { class: 'ev-snode ev-in', x: lx, y: top + r.y, width: NODE, height: r.h }),
          s('text', { class: 'ev-slabel', x: lx - 4, y: top + r.y + r.h / 2 + 3, 'text-anchor': 'end' }, `${r.name} ${money(r.amount)}`)];
      }),
      right.map(r => {
        const th = r.amount * scaleT, path = band(cx + NODE, outY, th, rx, top + r.y, r.h, 'ev-out', `${r.name}: ${money(-r.amount)}`);
        outY += th;
        return [path, s('rect', { class: 'ev-snode ev-out', x: rx, y: top + r.y, width: NODE, height: r.h }),
          s('text', { class: 'ev-slabel', x: rx + NODE + 4, y: top + r.y + r.h / 2 + 3 }, `${r.name} ${money(-r.amount)}`)];
      }),
      s('rect', { class: 'ev-snode ev-treasury', x: cx, y: top, width: NODE, height: treasuryH }),
      s('text', { class: 'ev-slabel ev-strong', x: cx + NODE / 2, y: top + treasuryH + 12, 'text-anchor': 'middle' }, `Treasury ${net >= 0 ? '+' : ''}${money(net)}`)),
    h('figcaption', { class: 'dim' }, `In ${money(totalIn)} from ${income.length} sources, out ${money(totalOut)} to ${spending.length} kinds of spending, over the ledger shown.`));
}

/** Every book of ours holding the good, with its office. */
function books(offices, cargoId) {
  return offices.flatMap(({ system, entity }) => {
    const g = entity.views.MarketView.Goods.find(x => x.CargoId === cargoId);
    return g ? [{ office: entity, system, good: g, days: entity.views.MarketHistoryView?.Goods?.find(x => x.CargoId === cargoId)?.Days ?? [] }] : [];
  });
}

/** A price line over the days, as SVG. */
function priceChart(days) {
  const closes = days.map(d => num(d.Close)).filter(Number.isFinite);
  if (closes.length < 2) return h('p', { class: 'dim' }, 'Not enough trading days for a chart.');
  const low = Math.min(...closes), high = Math.max(...closes), spread = high - low || 1;
  const points = closes.map((c, i) => `${(4 + i / (closes.length - 1) * 312).toFixed(1)},${(86 - (c - low) / spread * 76).toFixed(1)}`).join(' ');
  return s('svg', { viewBox: '0 0 320 92', class: 'ev-price', role: 'img', 'aria-label': `Closing price from ${money(low)} to ${money(high)}` },
    s('polyline', { class: 'ev-priceline', points }),
    s('text', { class: 'ev-slabel', x: 4, y: 9 }, money(high)), s('text', { class: 'ev-slabel', x: 4, y: 91 }, money(low)));
}

/** The Good inspector: supply and demand across our books, the price history, and who makes and uses it. */
export function goodInspector(offices, cargoId) {
  const rows = books(offices, cargoId);
  const name = rows[0]?.good.Name ?? cargoId;
  const supply = rows.reduce((n, r) => n + num(r.good.SellQuantity), 0), demand = rows.reduce((n, r) => n + num(r.good.BuyQuantity), 0);
  const stock = rows.reduce((n, r) => n + num(r.good.Stock), 0);
  const asks = rows.filter(r => num(r.good.SellQuantity) > 0).map(r => num(r.good.Ask)), bids = rows.filter(r => num(r.good.BuyQuantity) > 0).map(r => num(r.good.Bid));
  const longest = rows.reduce((best, r) => r.days.length > best.length ? r.days : best, []);
  const close = () => { dialog.close?.(); dialog.remove(); };
  const dialog = h('dialog', { class: 'ev-dialog', 'aria-label': `${name}: inspector`, oncancel: close },
    h('div', { class: 'ev-dialog-head' }, h('h4', null, name), h('button', { 'data-key': 'good-close', onclick: close }, 'Close')),
    facts([['In stock (our books)', count(stock)], ['Offered for sale', count(supply)], ['Wanted', count(demand)],
      ['Balance', supply - demand >= 0 ? `${count(supply - demand)} more offered than wanted` : `${count(demand - supply)} more wanted than offered`],
      ['Lowest ask', asks.length ? money(Math.min(...asks)) : null], ['Best bid', bids.length ? money(Math.max(...bids)) : null]]),
    h('h5', null, 'Price history'), priceChart(longest),
    h('h5', null, 'Sellers and buyers'),
    table(['Office', 'Stock', 'Sells', 'Ask', 'Buys', 'Bid'], rows.map(r => [`${r.office.name} (${r.system.name})`, count(r.good.Stock),
      count(r.good.SellQuantity), money(r.good.Ask), count(r.good.BuyQuantity), money(r.good.Bid)])),
    h('p', { class: 'dim' }, `Producers are the offices selling it (${rows.filter(r => num(r.good.SellQuantity) > 0).length}); consumers are those buying it (${rows.filter(r => num(r.good.BuyQuantity) > 0).length}).`));
  return dialog;
}

/** Opens the inspector over the page. */
export function openGoodInspector(offices, cargoId) {
  const dialog = goodInspector(offices, cargoId);
  document.body.append(dialog);
  if (dialog.showModal) dialog.showModal(); else dialog.setAttribute('open', '');
}

/** The best buy-here, sell-there margins between our offices' books, best first. */
export function arbitrage(offices) {
  const byGood = new Map();
  for (const { entity } of offices)
    for (const g of entity.views.MarketView.Goods) {
      if (!byGood.has(g.CargoId)) byGood.set(g.CargoId, []);
      byGood.get(g.CargoId).push({ office: entity, g });
    }
  const found = [];
  for (const list of byGood.values())
    for (const from of list) {
      if (num(from.g.SellQuantity) <= 0) continue;
      for (const to of list) {
        if (to === from || num(to.g.BuyQuantity) <= 0) continue;
        const margin = num(to.g.Bid) - num(from.g.Ask);
        if (margin > 0) found.push({ name: from.g.Name, from: from.office.name, to: to.office.name, buy: num(from.g.Ask), sell: num(to.g.Bid), margin,
          units: Math.min(num(from.g.SellQuantity), num(to.g.BuyQuantity)) });
      }
    }
  return found.sort((a, b) => b.margin * b.units - a.margin * a.units).slice(0, 12);
}

export function profitPanel(offices) {
  const rows = arbitrage(offices);
  return h('details', { 'data-key': 'mk-profit', class: 'ce-section', open: true },
    h('summary', null, `Profit hints · ${rows.length} trades between our offices`),
    rows.length ? table(['Good', 'Buy at', 'Ask', 'Sell at', 'Bid', 'Margin', 'Units', 'Profit'],
      rows.map(r => [r.name, r.from, money(r.buy), r.to, money(r.sell), `${money(r.margin)} (${Math.round(r.margin / Math.max(0.01, r.buy) * 100)}%)`, count(r.units), money(r.margin * r.units)]))
      : h('p', { class: 'dim' }, 'No office bids more for a good than another asks. Each office\'s own hints (what to make) are under it.'));
}

/** Our cargo ships with their holds, and the passenger routes waiting at our colonies. */
export function shippingPanel(galaxy) {
  const ships = [], routes = [];
  for (const system of galaxy.systems.values())
    for (const e of system.entities.values()) {
      if (e.relation !== 'Owned') continue;
      if (e.views.MigrationView) for (const r of e.views.MigrationView.Routes ?? []) routes.push({ from: e.name, ...r });
      const c = e.views.CargoStorageView;
      if (e.views.ColonyView || !c) continue;
      const max = (c.Stores ?? []).reduce((n, st) => n + num(st.MaxVolume), 0), free = (c.Stores ?? []).reduce((n, st) => n + num(st.FreeVolume), 0);
      if (max <= 0) continue;
      const top = (c.Stores ?? []).flatMap(st => st.Items ?? []).sort((a, b) => num(b.MassStoredKg) - num(a.MassStoredKg))[0];
      ships.push({ name: e.name, system: system.name, max, used: max - free, mass: num(c.TotalStoredMassKg), top: top ? `${top.Name} ×${count(top.Units)}` : 'empty' });
    }
  ships.sort((a, b) => b.used - a.used);
  const used = ships.reduce((n, x) => n + x.used, 0), max = ships.reduce((n, x) => n + x.max, 0);
  return h('details', { 'data-key': 'mk-shipping', class: 'ce-section' },
    h('summary', null, `Shipping · ${ships.length} holds, ${max > 0 ? Math.round(used / max * 100) : 0}% full`),
    ships.length ? [
      h('div', { class: 'ev-flow' }, s('svg', { viewBox: '0 0 320 14', class: 'ev-flowbar', role: 'img', 'aria-label': 'Hold space in use' },
        s('rect', { class: 'ev-track', x: 0, y: 2, width: 320, height: 10 }), s('rect', { class: 'ev-fill', x: 0, y: 2, width: (320 * used / Math.max(1, max)).toFixed(1), height: 10 }))),
      table(['Ship', 'System', 'Hold m³', 'In use', 'Carrying', 'Main cargo'],
        ships.map(x => [x.name, x.system, short(x.max), `${Math.round(x.used / x.max * 100)}%`, `${short(x.mass / 1000)} t`, x.top]))]
      : h('p', { class: 'dim' }, 'We have no ships with a hold.'),
    routes.length > 0 && [h('h5', null, 'Passenger routes'), table(['From', 'To', 'Who', 'Waiting', 'Ships'],
      routes.map(r => [r.from, r.DestinationName, r.Species, count(num(r.Pushed) + num(r.Voluntary)), count(r.Ships)]))]);
}
