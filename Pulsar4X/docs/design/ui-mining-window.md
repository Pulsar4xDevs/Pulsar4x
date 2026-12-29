# Mining & Survey window: what it shows, in what order, and why

Status: design and build 2026-12-20 on `ui-work`. The second window redone inside after Production
(`ui-production-window.md`), on the same principles and the same widget kit (`Widgets/Kit.cs`). Research is in that note and in
`ui-dense-information-research.md`; this note only adds what mining and survey need.

## 1. What the player comes here to answer

In order of how often:

1. **Are my mines working?** For each colony: what it digs, how much a year, and whether something holds it back.
2. **Why is it less than it should be, and what do I do?** Which factor (power, staff, infrastructure, food and water), by how
   much, and the panel that fixes it. A full store, a dug-out deposit, a mineral no mine digs.
3. **What runs out, and when?** Years left per deposit, the soonest across the empire.
4. **Where should I look next?** Which bodies are not surveyed, how far each survey has come, and sending a surveyor.
5. **Make more mines.** Which mine designs, and straight into Production with the design picked.
6. **Rarely:** a body's full deposit list, its mantle and seabed, buying another faction's geo chart.

## 2. What the old window got wrong

- A table beside a detail pane. The detail was the old Colony Management mining table: "Yours / Body" for production and
  "Available to Mine" as raw numbers with no unit (minerals are 1 kg a unit), years to depletion as a bare "14.3".
- **Output was the nameplate rate.** Power, staffing, infrastructure and food and water scale what mines dig
  (`MineResourcesProcessor`), but the window showed the rate before them. A colony at 40% power read as working at full rate.
- **A full store said nothing.** A main product stops when the store is full, and a by-product is thrown away. Neither showed.
- **Nineteen rows with no order.** On Earth, 4 minerals are dug and 15 are not. All 19 rows had the same weight.
- **No path from "not mined" to "mine it".** The only pointer to building mines was a tooltip ("using the Production tab").
- **No path from "not surveyed" to "survey it".** Sending a ship meant opening the fleet window and picking the body again.
- The survey state was one word ("Su 40%", "C+M") and the survey ladder (sensor scan, surface, crust, mantle, seabed) and what
  each step needs was in tooltips.
- "All" listed 532 bodies in Sol, 500 of them numbered asteroids, as equal rows.

## 3. Hierarchy

Pages, as in Production:

- **Header**: "Mining & Survey" (24 px) and a **Mines | Bodies** segmented switch (`mining-view:Mines|Bodies`).
- **Headline tiles** on Bodies only (on Mines the survey has their room): Mines (count, where), Dug a year (after the factors; the worst held-back colony and
  its worst factor in yellow, else "every mine at full rate"), Runs out first (years, mineral and body; red under 5 years,
  yellow under 25), Crust surveyed (of the planets, dwarf planets and moons; surveys under way and surveyor ships; click: the
  bodies that need a survey).
- **Body** page from a body tile, the map or the game log, with a breadcrumb back ("Back / Bodies / Sol / Mars").

## 4. Mines

**One colony at a time**, picked in the switcher (colonies with mines first, by output). First the **Survey** of its body, always in
view: the step tiles and survey actions of section 6. Then the colony's **Mining** card. Header: the colony, a state pill
(Digging, "Held back to 62%", Store full, Dug out, "Idle: nothing here they dig", No mines), "Planet Earth · Sol · 3 mines
· 5,338 t a year", and on the right **Build mines**.

- **Factor callout** when the mines dig under full rate: "The mines at Earth HQ dig at 62% of their rate", one sentence per
  factor that is short, and one action for the worst: Open Power, Open Workforce, Open Production (infrastructure), Open
  Stock (food and water).
- **Minerals** as rows, dug first: a dot and the name; in a column with no heading a state word (Digging, By-product, Store full, Thrown away, No store, Dug out,
  Not dug, each with why on hover); **Dug a year** after the factors (hover: the full rate); **In store** (hover: room left);
  **Left in the ground** as a bar of years left (full at 50) with the mass, and the years in colour in a column with no heading; **Accessibility** as a
  short bar, the number and a word (easy, fair, hard). One table per layer, so a layer's heading and note ("not
  surveyed", with what surveys it on hover) span the card.
- **Minerals no mine digs fold** behind **See all minerals** (hover names them) and **Hide not dug**. On the body page
  they are all shown.
- **Mines here**: a pill per design, "1 × Starter Iron Mine", with its layer, main products, by-products and rate on hover.
- A colony with no mines is one line: "Could dig: Iron 153 kt · Aluminium 70.9 kt …", with **Build mines** as the primary
  button.

**Build mines** opens Production's Add a job on the line that makes the design, with the design picked
(`ProductionPanel.OpenAddJob`). With several mine designs (EarlyTech has 17) it asks which: first the designs that dig
something this body holds, those for a mineral nobody digs here yet before those that would add to one already dug, each with
its rate and "Copper 60.0 kt here, fair"; the designs with nothing known here are one grey line under them. Disabled, with the
reason on hover, when the faction has no mine design or no line here makes one.

## 5. Bodies

Search, and chips with counts: All, **Needs a survey**, Deposits known, Your colonies. Per system:

- **Worlds** (planets, dwarf planets, moons) as tiles: the body and its kind (or "your colony Earth HQ"), the survey summary
  beside a bar (half per ship stage), the three largest known deposits ("~" for a surface estimate), and the footer: the
  colony's mines and output, or **Survey** (and **Buy chart · price** when another office sells its geo survey), or "needs
  Crust Survey for the next stage". Order: yours, survey under way, surface only, untouched, done; planets before dwarf
  planets before moons.
- **Asteroids and comets** as one card: how many, how many surveyed, how many with deposits known; the ones worth a look
  (yours, deposits known, survey under way) as rows; **List all** for every one, in a scrolling table drawn with a list
  clipper (500 rows cost what is on screen). Each row: name (click: its page), survey, top minerals, **Survey**.
- With no surveyor ship and bodies left to survey, a yellow callout says what a surveyor needs.

**Survey** opens a menu of your ships with a geo surveyor, those in the body's system first, each with "idle" or its queued
order count. A ship in another system is greyed with why (the order works in the ship's system). Picking one sends
`GeoSurveyCommand`; a refusal shows under the header.

## 6. A body

A hero line (globe, name, "Planet in Sol · your colony Earth HQ", **Show on map**), then:

- **Survey** as numbered step tiles: Sensor scan, Surface, Crust, then Mantle and Seabed when the body has them. Each: a check
  when done, else a ring with its progress; the state in a few words ("done: rough amounts", "40% surveyed", "needs Crust
  Survey", "locked"); and "by" what does it (a ship's passive sensor, a Surface Surveyor ship, a Crust Surveyor ship, a survey
  station here). Under them **Survey with a ship** and **Buy the geo chart**, and the tier-cap note when ships cannot go past
  Surface.
- With a colony of yours: its mining card, every mineral shown. Without: **Deposits** by layer, each with its amount as a bar of
  its share of what is known, and accessibility; "To mine here, found a colony on the body, then build mines on it in
  Production."

## 7. API added for this

`ColonyMiningView`: `Mines` (installed mine designs with counts), `MineDesigns` (the faction's mine designs, not obsolete),
`Infrastructure`, `Power`, `Staff`, `Needs` and `OutputFactor` (the factors `MineResourcesProcessor` applies). `MineDesignView`
(design, layer, main products, by-products, kg a year for one mine). `MineralMiningRow.StoreRoom` (what the stores can still
take; null with no store for its cargo type). `ProductionPanel.OpenAddJob` and `LineThatMakes`. Kit glyphs `Pick`, `Scan`,
`Globe`.

## 8. Build status

Built 2026-12-20 on `ui-work`: `MiningPanel.cs` (shell, header, headline tiles, words and numbers), `.Mines.cs` (colony
cards, factor callout, mineral rows, Build mines), `.Bodies.cs` (bodies, small-body list, survey and chart actions, body page).
Checked in the UI-frame autotest's shots 17 (mines), 17b (Earth's page), 17c (bodies, needs a survey), 17e (bodies, wide),
17f (asteroids listed), 17g (the Build mines menu) and 17d (Mars, no colony); not played. EarlyTech has no held-back colony
and no full store, so the factor callout and the store states are not in a shot.

Outline ids: `mining-view:<Mines|Bodies>`, `mining-body:<body>`, `mining-build:<colony>`, `mining-survey:<body>`,
`mining-small-all`.
