# Playtest fixes, 10 Dec 2026

Four client fixes from Jon's playtest of `test/non-mp-19` (10 Dec 2026, 6:04 PM; all four approved at 6:11 PM,
including a "P" on prototypes), and a fifth asked at 6:14 PM (fix 5). Branch `ada/playtest-fixes-20261210`. Client display only: no engine rule, data,
balance or multiplayer protocol change. Built, tests pass, **not played**. Delete once Jon has played it.

## 1. Crash: resource list of a carbon fibre fuel tank

- Cause: `ComponentDesignDisplay.GuiCostText` looked a resource id up in `CargoGoods`, then indexed
  `IndustryDesigns[id]`. `carbon-fibre` is a processed material locked until Composite Materials, so it is only in
  `LockedCargoGoods`, and the indexer threw `KeyNotFoundException`.
- Fix: `DesignerWidgetHelper.FindGood(info, id)` looks in `CargoGoods`, then `LockedCargoGoods`, then
  `IndustryDesigns`; `GoodName(info, id)` returns its name, or the id when nothing has it. Nothing throws.
- Same pattern fixed in the client designers:
  - `ComponentDesignDisplay`: the resource cost table; the fuel type row (`GetMaterial` threw for a locked or
    unknown fuel; it now shows the id and no tooltip); the option comparison names (showed the raw id for a
    locked good).
  - `ComponentsWindow`: both resource requirement lists used the `CargoGoods[id]` indexer, which throws
    (`First()`) for any id not unlocked.
  - `ShipDesignWindow`: the fuel type behind the fuel figures now resolves a locked fuel too.
  - Left alone: `ShipDesignWindow.RefreshArmor` (already null-safe, armour goods are unlocked) and the DevTools
    debug window (`GetMaterial` on a live entity's fuel; dev only).
- Test: `FuelTankDesignerUiTests.ALockedResourceCost_HasAName_AndAnUnknownIdShowsTheId`.

## 2. Money: millions and billions

- `Stringify.Money(decimal|double, decimals = 2, culture = null)` in `Pulsar4X.Api/Stringify.cs`, next to
  `Quantity`. Under 1,000,000: the culture's full currency format with the screen's places (`$12,345.00`, or
  `$12,345` where the screen used C0). From 1,000,000: two places and a suffix after the number, `$1.25M`,
  `-$3.40B`, `$7.50T`, `$2.00Q`; beyond quadrillions it stays in Q. A figure that would round to 1,000 of one
  suffix moves to the next (`$999,999,999` is `$1.00B`). The culture places sign and symbol (`1,25M €`,
  `($3.40B)`).
- `Stringify.MoneyExactTip` gives the full amount for a tooltip when the shown amount was shortened, else "".
- Places changed:
  - HUD `Selector` funds (C0); its tooltip adds "Funds" with the exact amount when shortened.
  - `LedgerWindow` balance (tooltip exact), ledger entry amounts (tooltip exact), statement and category lines
    via `LedgerTree.Money`, sankey node labels via `LedgerTree.Money`; the sankey hover tooltip shows exact
    amounts.
  - `AssetsValuationLines` (ledger window and scenario creator) via `LedgerTree.Money`.
  - `Finances` (Transactions window summary: payroll, staff wages, running costs, owed, tax, bid reserve, last
    wage bill, negative-funds banner).
  - `ColonyWorkforceDisplay` staff wages line (tooltip exact for the month figure).
  - `ResearchWindow` lab cost per month, per day, base value, modifiers, and the lab cost tooltip (C0).
  - `ComponentsWindow` "Credit Cost" and "Credits" tiles (were a bare `F0` number; now `$12,345`).
- Not changed (no currency format today; see questions 3 and 4): market and price intel unit prices (`0.########
  cr`), market chart and market tab prices (`0.00`), the component designer's credit cost row (`IntFormat`, with
  its delta against the old design), the colony management wage column (`N0`), the relocation fee line (`cr`),
  and `Ledger.ToString` in the engine (a debug string).
- Tests: `StringifyTests.Money_*` and `MoneyExactTip_*` (zero, small, negative, millions, billions, trillions,
  quadrillions, rounding up a suffix, invariant and French cultures). `AssetsValuationLinesTests` and
  `CrewLifeSupportAndWagesUiTests` expectations over a million changed to the short form.

## 3. Prototype components

- A prototype is a component design whose design research is not done: it is still in the faction's
  `LockedCargoGoods` (`DesignerWidgetHelper.IsPrototype`). `ComponentDesigner.CreateDesign` puts an unresearched
  design there, and finishing its `tech-<id>` research unlocks it into `CargoGoods`. Starting designs and
  zero-cost designs are never prototypes.
  Since 11 Dec 2026 the check reads `ComponentDesign.DesignVersion == 0` (0 until that research is done, then 1),
  the same rule as a ship design; see [ship-design-copy-on-save](ship-design-copy-on-save.md).
- Shown as `Name (P)` in **soft violet `(0.78, 0.62, 1.0)`** (`PrototypeDesignUi.Colour`), with the tooltip
  "Prototype: designed but not researched yet. It can go on a ship design, but cannot be built until its design
  research is done." Obsolete rows stay grey with " (obsolete)"; a part that is both reads `Name (P) (obsolete)`
  in violet.
- Where:
  - Ship designer, Available Components list (name colour, tag, tooltip line).
  - Ship designer, Current Design list (name colour, tag, tooltip line).
  - Ship designer details panel: "Uses N prototype components that are not researched yet." in violet, under the
    obsolete-parts line, with the tooltip. Advisory: validity and Save are unchanged.
  - Component Library (`ComponentsWindow`): design list (colour, tag, tooltip line) and a violet "(P)" after the
    name in the design details header.
  - Component Designer (`ComponentDesignWindow`): the "Current Component Designs of this type" list (colour, tag,
    tooltip; added to the upgrade tooltip when both apply). Read from the local design data, not the snapshot.
- Pure helpers in `Pulsar4X.Client/Interface/PrototypeDesignUi.cs`. Tests: `PrototypeDesignUiTests`.

## 4. Drag and drop insertion line

- `ReorderDrop.Target` (`Pulsar4X.Client/Interface/Widgets/ReorderDrop.cs`) replaces the drop target: it accepts
  with `AcceptBeforeDelivery | AcceptNoDrawDefaultRect`, so ImGui's box is not drawn, and draws a 2 px **light
  cyan `(0.35, 0.85, 1.0)`** line with 8 px end marks across the row: above the hovered row when the pointer is in
  its top half, below it in the bottom half. On a line next to the dragged row nothing moves.
- `ShipDesignUi.DropIndex(from, target, below)` turns the gap into the index for the existing `MoveItem`, so a row
  moved downwards lands where the line was (gap index less one, after it leaves its old place).
- Lists changed: colony power priority rows (`PowerBars.DragRow`, used by `ColonyPowerDisplay`; still sends
  `SetPowerPriorityCommand` through `ColonyPowerPriority.MoveCommand`), and the ship designer's Current Design list.
  `ColonyPowerPriority.cs` has no drag code of its own. The saved order is unchanged.
- Lists skipped (a drop there is not a reorder): `FleetWindow` (fleet onto fleet re-parents, ships onto a fleet
  assign, empty space returns to root, the unassigned drop), `FireControlWindow` (assign target, weapon, ordnance).
  `FleetWindow`'s prioritized ship list reorders with up/down buttons, not drag.
- Tests: `ShipDesignUiTests.DropIndex_*`.

## 5. Fuel tank shell material: hide options not unlocked

Jon, 6:14 PM: "fuel tank material selection should hide options not yet unlocked." Client display only, like 1 to 4.

2026-12-11: the legacy shells were removed, and the `FormerIds` hiding with them, see [legacy fuel tank removal](legacy-fuel-tank-removal.md).

- `DesignerWidgetHelper.VisibleOptions(data, template, property, keepValue)` lists the labels of a
  `GuiTextSelectionFormula` dropdown the player may pick, in table order. An option is hidden when:
  - its value is still in the faction's `LockedCargoGoods` (the list `FactionDataStore.Unlock` moves goods out of
    when a tech or starting item unlocks them; the same list fix 1 and `IsPrototype` read). `carbon-fibre` is
    there until Composite Materials. Stainless steel and aluminium are starting items of every player colony in
    both scenarios, so they show at the start; or
  - its value is one the template's `FormerIds` give that property (`legacy-fuel-hold`, `legacy-stainless-tank`),
    i.e. it only exists to load old designs.
  - Except: the option whose value is `keepValue` is always listed. The designer window sets it from each
    dropdown's value when a saved design is loaded for editing (`SetFromComponent`), and clears it for a new
    design. So an old fuel hold shows its own legacy shell (but not the other one); a new tank shows neither.
- `DesignerWidgetHelper.FallbackOption`: when the current selection is hidden, the window switches to the
  template's default option (its `PropertyFormula`, `'stainless-steel'`), or to the first listed one if that is
  hidden too.
- `ComponentDesignDisplay.GuiHintTextSelectionFormula`: the combo lists only the visible labels (indexed by its own
  position in that list, not `ListSelection`), and the shell material comparison table only their rows.
- The rule is general, so a mine's mineral dropdown also hides a locked mineral (see question 10). Saved designs,
  `DesignerInputs.OptionStats`, the server's design check and all balance numbers are unchanged.
- Tests: `FuelTankDesignerUiTests.CarbonFibre_IsHiddenBeforeCompositeMaterials_AndShownAfter` (warp tech start,
  then the tech researched) and `ALegacyShell_IsListedOnlyForTheDesignThatUsesIt_AndAHiddenSelectionFallsBackToTheDefault`.

## Open questions for Jon

1. Short money keeps two places on every screen, including C0 screens (HUD funds reads `$25.00M`, not `$25M`). Do
   you want trailing zeros dropped (`$25M`, `$1.5M`) instead? Fixed places keep columns steady.
2. The shortening starts at 1,000,000. Thousands stay full (`$999,999.99`). Do you want `k` for thousands anywhere
   (the HUD, the ledger columns)?
3. The assets valuation lines now read `$25.00M ($25.00M)`; Bank and Ledger balance can read the same where they
   differ by a few thousand. Do you want those lines exact, or an exact tooltip per line?
4. Unit prices on the market screens (`0.######## cr`, `0.00`), the colony management wage (`N0`), the relocation
   fee (`cr`), and the component designer's credit cost row are not currency formatted today and were left. Should
   they use `$` and `Stringify.Money` too, and should "cr" and "$" become one symbol across the client?
5. Prototype colour: soft violet. Is that the colour you want, and should a prototype that is also obsolete be
   violet (chosen: not buildable matters more) or grey?
6. Should the ship designer's production view (or a ship build queue) refuse or warn when a ship design uses a
   prototype? Today only the designer shows the warning line; nothing else was changed.
7. Should the Component Designer's template list show how many of that template's designs are prototypes?
8. Insertion line colour light cyan, 2 px with end marks. Do you want ImGui's own drag-drop colour (the theme's
   `DragDropTarget`, yellow by default) instead?
9. Fleet window: dropping a fleet onto a fleet re-parents it. Do you want the fleet tree (or the ships inside a
   fleet) to reorder by drag too, with the same line? That would need an order on fleets, which the engine does
   not keep, so it is a protocol change and was not started.
10. Hiding locked options is a rule for every designer dropdown, so a mine's Mineral Type dropdown also hides a
    mineral still in the faction's locked goods. The scenarios' starting items unlock the common minerals, so in
    practice mines look the same. Should mines list every mineral instead, with only the fuel tank filtered?
11. The two legacy shells are hidden for new designs, and only the shell an old design already uses is listed when
    you edit it. Is that what you want, or should they be removed outright (old designs keep loading through
    `FormerIds` either way), or shown to everyone, marked "legacy"?
12. Hiding is display only: the server still accepts a carbon fibre tank submitted before Composite Materials (the
    tank needs carbon fibre the faction cannot stock or make yet, as before). Should `CreateComponentDesignCommand`
    refuse a locked shell material?
