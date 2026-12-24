# Market: what it shows, in what order, and why

Status: built 2026-12-21 on `ui-work`, **not played**. Same principles as Production, Mining and Stock
(`ui-production-window.md`, `ui-stock-window.md`): hierarchy first, pages, state in words with the fix beside it, the kit.
`Interface/Windows/MarketPanel*.cs`.

## What the player comes here to answer

1. **Is my market running?** Who heads it, what it lists, whether a supply order keeps it posted.
2. **What does a good cost, here and elsewhere?** Bid, ask, stock, the last trade and its trend; the cheapest seller.
3. **List or change a listing**, or **buy** from another faction's office.
4. Rarely: what the head's price intel and profit hints say; the intel book.

## What the old window got wrong

- A tree table of offices beside a second copy of the office (the old Colony Management market tab) with its own goods
  list, so every good showed twice, and 100+ addable goods filled the list under the listed ones.
- The market head as "Empty" with Seat/Unseat; nothing said what the head does or what stops without one.
- Supply orders as three bare buttons, with a sentence about Stockpile under them and no word on Run or Balance.
- The listing editor as five unlabelled number boxes (Sell, Ask, Buy, Bid, Reserve) under the chart.
- Price intel, profit hints and the intel book as closed headers at the bottom.

## Layout

- **Header**: title and an Offices | By good | Intel switch.
- **Headline tiles**: Your listings (slots used of the slots you have), Market head (Nobody in yellow, with the office
  whose prices are typed by hand), Trading partners (other factions' offices you can trade with, listings for sale,
  how many are not mutual), Supply order (the order running, or none). Each opens where it points.
- **Offices page**: one chip per office, yours first, a divider, then other factions' (a chip counts its listings; yours
  is yellow when nobody heads it).
  - The office card: name, whose and where, Show on map and Stock rules; for yours, the head row: portrait or an empty
    seat, "Nobody runs this market" and what that means (listings keep typed prices, Buy and Sell rules do nothing),
    Appoint a head / Replace / Dismiss.
  - Yours: the supply order as three tiles (Run markets, Balance, Stockpile), each saying what it does, the running one
    outlined with its status; the reach in words. Another faction's: a callout when trade is not mutual.
  - Listings: good, bid, ask (a dash where the office is not buying or selling), stock, buying and selling when wide.
    Goods that could be listed are hidden, counted under the table, and appear on search under "Not listed". A row opens
    the good's page.
    A blended good (scrap, food, luxuries) at your office has a chip with the lots it can buy; it folds out the grades.
- **Good page** (breadcrumb back): tiles Bid, Ask, Stock (and the reserve), Last trade (and its move over the chart's
  range, green or red with the figure). The price chart with Candles/Line, Compare (chips in each line's colour), range
  presets and dates. For a blended good at your office a switch above it picks Grades and lots (the hybrid market, shown first) or the chart. Then, at your office, the listing as sentences with the fields in them: "Sell up to [n] at [price]
  each", "Buy up to [n] paying [price] each", "Keep [n] back, never sold", with List it / Update listing, Revert, and
  Remove listing (a second click within 4 s). At another faction's office, Buy: units, the colony to deliver to, the
  freight fee when it is not on the same body, the cost in words, and Buy and ship / Buy, delivered here. Last, the same
  good at every other office, cheapest ask first. Appraise and Stock rule beside the name.
- **By good page**: every listed good across the offices, each with its offices, cheapest ask first, the cheapest named
  in green ("all ask $1.50" in grey when every seller asks the same).
- **Intel page**: price intel and profit hints for an office of yours (read once, and on Refresh; locked without a
  head, which the card says), then the office's intel book.

Tutorial: `market-office:<id>` on the chips and `market-seat:<id>` on Appoint a head; the market step runs to the end.

Autotest (`--dev-autotest-ui-frame`): 14 offices (with an iron listing at Earth HQ, removed after), 14b iron's page,
14c water (not listed), 14d and 14e another faction's office and a good there, 14f by good, 14g intel, 15 wide.
Not in a shot: a seated head, a running supply order, price intel and profit hints unlocked, Compare on.

Left over: the old `MarketTabDisplay.Display` path (and `MarketBarsDisplay.DisplayBuyAndShip`, `PriceIntelDisplay.Draw`,
`ProfitHintsDisplay.Draw`, `MarketSeatDisplay.DrawMarket`) has no caller now; the chart code in `MarketTabDisplay` is
still used through `DrawChart`.
