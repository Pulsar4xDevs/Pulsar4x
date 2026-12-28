# Stock & Logistics: what it shows, in what order, and why

Status: built 2026-12-20 on `ui-work`, **not played**. Same principles as Production and Mining
(`ui-production-window.md`, `ui-mining-window.md`): hierarchy first, pages, state in words with the fix beside it, the kit.
`Interface/Windows/StockPanel*.cs`.

## What the player comes here to answer

1. **Is anything short, or a store full?** Which good, where, by how much.
2. **Are my stock rules doing anything?** Make and Recycle are orders to the industry head, Buy and Sell to the market
   head; without the head they do nothing, and the old window only said so in a paragraph above 22 sliders.
3. **Set a rule** for a good.
4. **What is on the move?** Hauls and relocations.
5. Rarely: transfer cargo, install a crate, a ship's hold.

## What the old window got wrong

- A tree table beside a second list of the same goods as sliders: two views of one thing, the slider list 22 deep.
- "set..." in every Rule cell; held amounts with no unit; nothing said what a rule was doing ("Idle" meant the market).
- Stores as "General 3% · Fuel 2%" in a grey cell; the projection after rules as three bare numbers.
- Four paragraphs of help text above the sliders, read once and then in the way.

## Layout

- **Header**: title and a Stock | Hauls switch (the Hauls label carries its count).
- **Headline tiles**: Fullest store (colony warehouses only: a ship's full fuel tank is not a problem), Below target
  (goods under Make or Buy, the first named), Stock rules (count, or which colony's rules are idle and why), Under way
  (hauls and relocations). Each opens where it points.
- **Stock page**: one chip per colony, then ships (a colony's chip counts its goods under target).
  - When a colony has Make/Recycle rules and no industry head, or Buy/Sell rules and no market head, a callout says so
    and offers **Appoint a head** (or says to build a Colony Admin with Logistic Capacity when there is no market, or with a Market seat when there is none).
  - The place card: name, where, total held, Show on map and Transfer cargo (a ship: Ship orders), one tile per store with
    a fill bar (red only for a colony store, and when the rules would overfill it), the administrator toggle and the
    market slots in use.
  - The goods card: search, chips (All, Below target, With a rule, In stock, with counts), one table grouped by kind:
    good (dot in the state's colour), held (yellow when under target), mass, the rule as words ("make 600,000"), and
    **Doing** as a pill: Making, Buying, Selling, Recycling, or Short / Over with the reason ("no industry head",
    "no market slot"). "on target" stays grey. A row opens the good's page; crates have Install.
  - A blended good (scrap, food, luxuries) has its mix in a line under the name; hover shows the breakdown, a click pins it
    open under the row. The good's page always shows it.
  - Goods the market could trade but that are neither held nor ruled are counted under the table ("N more goods can be
    traded here") and appear when searched for, or when the tutorial's step names one (Plastic).
  - Installations folded at the bottom.
- **Good page** (breadcrumb back): tiles Held, Queued to make (and made last month), On the market, Doing; the rule card
  says each bound in words with who acts on it ("Idle: no industry head is seated here" in yellow), then the existing
  four-handle slider (every handle drags, seated head or not; the old tab disabled a handle without its head, which read
  as a broken slider), Type numbers (the typed editor) and Clear rule; Market listing. Then the other places that hold it.
- **Hauls page**: a card per office (yours, then others' through a trade grant): relocations, migration, and each haul as
  "from > to · fee · carried by ship" (yellow while waiting for a ship) with its buttons.

The tutorial's ids are kept: `stock-location:<id>` on the chips, `stock-section:goods|hauls` on the switch, and
`warehouse-slider:<good>` on both the table row and the slider on the good's page, so the steps light the row, then the
slider. The tutorial text still says the sliders are "beside the table"; left for the tutorial pass.

Autotest (`--dev-autotest-ui-frame`): 13-stock (with a Make rule on iron and Buy/Sell on water, cleared after), 13b wide,
13c the iron page, 13d hauls (empty in Early Tech), 13e the ship. Not in a shot: a haul, Install, the typed editor.
