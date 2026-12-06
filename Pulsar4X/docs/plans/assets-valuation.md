# Assets valuation

Status: v1 built 2026-12-07 in two runs (engine + Api; ledger window + scenario creator score). v2 (Jon's 7 Dec 2026 decisions) run 1 built 2026-12-07: engine appraisal, Api, projector, tests. v2 run 2 built 2026-12-07: UI (both values, In production line, bank liabilities), background start rescore, built obsolete crates in the bootstrap picker. Open items are under "Open for Jon". Backlog item 23.

Jon (6 Dec 2026): "how about we have a way to 'appraise' the whole faction? it's be the value of everything the faction owns, along with it's bank account. the start scenario could have a score of this too, so players could design a whole starting setup within a value."

## Jon's decisions

6 Dec 2026:

- Colonies are valued at the build cost of what is on them (the same way as ships).
- Damaged ships keep their full value (no maintenance yet).
- The scenario value is a displayed score only, not a cap.
- Shown in the ledger window as "Assets valuation", with a breakdown: bank, ships, installations/components, stockpiles, tech.
- Population is not scored. It shows as a separate line with the head count and the words "not valued yet".
- The scenario creator shows the starting setup's score.

7 Dec 2026 (notes/burn-backlog.md), replacing "value at build cost" and "tech at research time plus energy cost":

- Tech: base research energy cost x a small multiplier. Later (once factions can see each other's tech): higher value the fewer other factions have it; leave a hook.
- Valuation unit: show both, build cost then market price in brackets, e.g. $530 ($673).
- Bank: accrual accounting, subtract accrued unbilled wages/lab costs as liabilities.
- Also count: hulls on slips, part-built jobs (spent resources), ordnance in magazines. Colony body = value of scan data/intel only.
- Start score: rescore automatically in the background after edits if not noticeable to the player; otherwise monthly.
- Defaults kept: crated components, ship cargo and fuel = stockpiles; ship at current design; starting techs count; fixed seed 12345. Fix the EmbodiedEnergy cache thread-safety.
- Bootstrap: built obsolete items may ship, with a warning.

Later, not now: maintenance and wear, depreciation.

## Two values: build cost and market price

Every category carries both (`Pulsar4X.Api.AssetsValue(Build, Market)`).

- **Build cost** is the engine's embodied energy (`Energy/EmbodiedEnergy.cs`: the item's own build energy plus everything it was made from, down to mineral extraction) times `EnergyPricing.CreditsPerKWh` (game setting, default 1 cr/kWh).
- **Market price** is the engine's own price, read-only:
  - goods, crated components, mounted parts and ordnance: `MarketAppraisal.MarketUnitPrice` at the holder (the lowest ask of a seller on the colony's body, else the seed ask, `EnergyPricing.SeedAsk` = build energy x credits per kWh x (1 + markup), default markup 4, so x5). Where it gives no price (an id that is not a cargo good), the seed-ask formula on the item's build energy. A ship's hold has no body market, so ship cargo is at the seed ask.
  - ships and hulls on slips: the seed-ask formula `EnergyPricing.Credits(kWh)` (there is no ship market; `SeedAsk` prices a ship design the same way).
  - bank, tech and part-built jobs have no market price: market = build.

A real ask on the body can be under the seed ask, so a stock's market value is usually, not always, x5 of build.

## Categories

Code: `GameEngine/Factions/FactionAppraisal.cs`, static `FactionAppraisal.Appraise(Game, factionId)`, read-only. It returns `FactionAppraisal.Result`.

| Category | What it counts | Engine data read |
|---|---|---|
| Bank | Ledger balance less accrued liabilities (accrual) | `FactionInfoDB.Money.GetCurrentFunds()` - (`AccruedWages` + `AccruedStaffWages`) - `AccruedResearch`. The three are also on the result: `LedgerBalance`, `AccruedWages` (crew + staff), `AccruedLabCosts`. |
| Ships | Each ship the faction owns, at its design's build cost; and each finished hull waiting on a slip | Every system's entities with `ShipInfoDB` and this `FactionOwnerID`: `EmbodiedEnergy.OfDesign(ShipInfoDB.Design)`. Hulls: each owned colony's `IndustryAbilityDB.ProductionLines[*].Hulls`, `EmbodiedEnergy.PerUnit(hull.DesignId)`. Damage is ignored. |
| Installations/components | Every component mounted on the faction's colonies | Each colony's `ComponentInstancesDB.ComponentsByDesign`; build cost of the instance's design x count |
| Stockpiles | Everything in cargo on the faction's colonies and ships (minerals, materials, fuel, crated components, ordnance in the hold); and ordnance loaded in launcher magazines | `CargoStorageDB.TypeStores` → `CurrentStoreInUnits` x `EmbodiedEnergy.PerUnit(id)`; a crate at its design's build cost. Magazines: each `WeaponState` whose launcher has assigned ordnance: whole rounds = `InternalMagCurAmount / GenericWeaponAtb.AmountPerShot`, x `OfDesign(ordnance)`. |
| In production | What part-built jobs have already used | Each owned colony's `ProductionLines[*].Jobs`: inputs taken (`ResourcesCosts` - `ResourcesRequiredRemaining`) x `PerUnit(input)` + `EnergyPerPoint` x points done (`ProductionPointsCost` - `ProductionPointsLeft`). Only the item in progress (finished items are already counted where they went). Refit and recycle jobs are not counted. A new line, not folded into another category: a part-built item is not yet a ship, an installation or a stock. |
| Tech | Every researched tech level (starting levels too) | `FactionDataStore.Techs` with `Level > 0`; points = Σ `CostFormula(Level = l)` for l = 0..Level-1; credits = points x base research energy cost (below) x `TechValueMultiplier` x `TechRarityFactor` |
| Colony body | Only the value of its scan data / intel | Not counted: there is no engine price for a body's survey data (an intel listing's ask is set by its seller, per office). 0, TODO in the code. |
| Population (not in Total) | Head count of the faction's colonies | Σ `ColonyInfoDB.Population` values |

Total = Bank + Ships + Installations/components + Stockpiles + In production + Tech, separately for build and market. Each figure is rounded to the cent first, so Total is exactly their sum.

### Tech: base research energy cost x 1.5

Base research energy cost is the energy the reference lab draws per research point: `PowerConsumerAtb.Draw_kW` x 24 h / `ResearchPointsAtbDB.PointsPerEconTick`, x credits per kWh. The lab's running cost in credits (`CostPerDay`) is not energy and is not counted. The reference lab is the faction's research lab design (a component design with `ResearchPointsAtbDB`); with several, the first by `UniqueID`. Standard funding, no scientist or category bonus. A faction with no lab design values tech at 0.

The basemod Research Lab is 5 points a day at 1,500 kW: 7,200 kWh a point. `FactionAppraisal.TechValueMultiplier` = 1.5, so a point is 10,800 cr.

Hook: `FactionAppraisal.TechRarityFactor(game, factionId, tech)` multiplies each tech's value. It returns 1 now; later it is to return more the fewer other factions have the tech.

## Thread safety

`EmbodiedEnergy` keeps one calculator per faction data (`ConditionalWeakTable`), shared by the market processors and the projector's appraisal. Its public reads (`PerUnit`, `OfDesign`, and the `Cycles`/`Unknown` lists, now returned as copies) take a per-calculator lock. The lock is reentrant, so the recursion keeps it. Test: `FactionAppraisalTests.EmbodiedEnergyCache_GivesTheSameValues_UnderAParallelHammer` (it fails with HashSet corruption without the lock).

## Api

`Pulsar4X.Api/Snapshots.cs`: `AssetsValue(Build, Market)` (with `+` and `Zero`); `AssetsValuationView(Bank, Ships, InstallationsAndComponents, Stockpiles, InProduction, Tech, Total, PopulationHeadCount)`, each an `AssetsValue`, plus `LedgerBalance`, `AccruedWages`, `AccruedLabCosts`; and `FactionSnapshot.AssetsValuation`. `GameProjector.ProjectFaction` and `UserScenarioStore.Appraise` fill it from `FactionAppraisal.Appraise`.

## UI

- **Lines:** `Pulsar4X.Client/Interface/Windows/AssetsValuationLines.cs` (no ImGui). `Rows(view)` gives, in order: Bank; then three detail lines under it, Ledger balance, Accrued wages, Accrued lab costs (single amounts, the liabilities negative, e.g. "-$1,234.50"); Ships, Installations/components, Stockpiles, In production, Tech, Total (the view's Total). Each category is build cost then market price in brackets, `Both(value)`: "$530.00 ($673.00)" (the ledger's money format, so with cents). Detail lines (`AssetsValuationRow.Detail`) explain Bank and are not in Total. `PopulationLine(n)` gives "Population: N (not valued yet)". Population is never a row and never in Total. Tests: `AssetsValuationLinesTests`.
- **Ledger window:** a collapsing "Assets valuation" header under the finances, above the Statement and Flow tabs: the note "Build cost, then market price in brackets.", the rows in a table (detail lines indented and greyed), then the population line. When the snapshot has no valuation it says "Assets valuation is not available." `LedgerWindow.DrawAssetsValuation` draws the table; the scenario creator uses it too.
- **Scenario creator:** a "START SCORE" section above Save, with the same rows and population line. The score is a display only: it never disables Save or Save and play.
  - `IScenarioStore.Appraise(modPaths, draft)`; `UserScenarioStore` (Client.Host) saves a copy of the draft into a temporary folder with a store of its own, loads it and builds the game the way New game does (`NewGameRequests.FromDefaultStart`, `GameLifecycle.CreateGameCore`), appraises the player corporation with `FactionAppraisal.Appraise`, then deletes the folder. The draft and the user scenario folder are not touched.
  - `Pulsar4X.Client/State/ScenarioScore.cs` (no ImGui) wraps it: on any failure the window shows "The start could not be scored: <reason>". Tests: `ScenarioScoreTests`.

### Start score: background rescore (v2 run 2)

Chosen: rescore automatically in the background, not monthly.

- `Pulsar4X.Client/State/ScenarioScoreScheduler.cs` (no ImGui) decides when. The window passes it the draft as JSON every frame. A change restarts a 1 s debounce (`DebounceSeconds`). When the draft has been still that long, the scheduler takes a copy of the draft on the UI thread (from that JSON, with the faction name buffers) and runs `ScenarioScore.Compute` on it with `Task.Run`. Only one score runs at a time. A result for a draft that changed while it ran is dropped, and the newer draft is scored next. Opening a draft (`Reset`) scores it at once. "Score the start" stays as a manual fallback (`ScoreNow`: at once, even if unchanged). While a score is pending or running, the previous score stays on screen greyed, with "Rescoring after your changes; the greyed score is the previous one." Tests: `ScenarioScoreSchedulerTests`.
- Why it is unnoticeable: the UI thread only serialises the draft (a few KB) each frame. The build of the start (a few seconds) runs on a pool thread.
- Shared state, and how it is handled: building a game is not isolated. `new Game` clears the process-wide `EventManager` and `MessagePublisher` that a live game subscribes to (research processor, event logs, server feeds; see `SmSystemPreviewIsolation`), and the entity id counters are global (they are locked). So:
  - No score is built while a game is loaded (`GlobalUIState.IsGameLoaded`; the creator can be opened from the in-game main menu). The section says "The start is not scored while a game is loaded: building a start would disturb the running game." and **the manual button is disabled then too**. Before this, pressing it in a running game cleared that game's subscriptions. The last score stays, greyed.
  - `GameLifecycle.EngineBuildLock` (Client.Host) is held by the score build (`UserScenarioStore.Appraise`, around `CreateGameCore` and the appraisal) and by New game, Quickstart and Load game. A real new game or load started while a score runs waits for that score to finish, at most a few seconds, so the two never clear each other's state.
  - Monthly rescoring of game time was not used: the creator has no game time when no game is loaded, and while a game is loaded a build would disturb it.
  - The isolated load context the SM preview uses was not used: per that file, each use leaves a copy of the assemblies loaded, which a rescore after every edit would pile up.

## Bootstrap: built obsolete items may ship (v2 run 2)

The fleet bootstrap crate picker (`FleetWindow`) lists an obsolete crate design that has crates in stock at the picked source, even with "Hide obsolete" on. It can be picked and is tagged " (obsolete)" in amber, with the tooltip "Obsolete: only crates already built at the source can ship; no new ones are built." An obsolete design with no crates at the source stays hidden, or greyed and not pickable. New builds of obsolete designs stay refused (the order seals crates from source stock and builds none). Logic: `ObsoleteDesignUi.CratesAtSource`, `ObsoleteDesignUi.BlockedCrate`. Details in `obsolete-designs.md`.

## Example: Warp Tech start, player (seed 12345)

From `FactionAppraisalTests.EarthStart_HasAValueInEveryCategory_AndTotalIsTheirSum` (v2):

| Line | Build cost | Market price |
|---|---|---|
| Bank | 25,000,000.00 | 25,000,000.00 |
| (ledger 25,000,000.00; accrued wages 0; accrued lab costs 0) | | |
| Ships | 15,636,853.64 | 78,184,268.19 |
| Installations/components | 26,966,043.50 | 134,830,217.55 |
| Stockpiles | 81,951,103.92 | 409,755,305.33 |
| In production | 0.00 | 0.00 |
| Tech | 12,013,056,000.00 (1,112,320 points x 7,200 kWh x 1.5) | 12,013,056,000.00 |
| **Total** | **12,162,610,001.06** | **12,660,825,791.07** |
| Population | 9,000 (not valued yet) | |

## Open for Jon

0. **Tech is still about 98.8 % of the build-cost score** (95 % of market). At 7,200 kWh a point x 1.5 the start's 1.1 million researched points are 12.0 billion cr; everything physical is about 150 million at build cost (620 million at market). The old lab-cost rule gave 9,200 cr a point; energy x 1.5 gives 10,800. A smaller multiplier, or leaving starting levels out, are the levers. Built as you said.
1. **Ordnance in magazines** is read from the launcher's internal magazine (`WeaponState.InternalMagCurAmount`, whole rounds of `AmountPerShot`). Reloading the magazine does not take missiles from the hold today, so a loaded launcher's rounds are counted without having been built. Ordnance is parked in the engine.
2. **Colony body is 0.** There is no price for a body's scan data. Options: the faction's own intel listing ask for the body when it has one, or a value from the survey's cost.
3. **Part-built ship jobs** count the components already taken (at their build cost) and the assembly energy so far; the finished hull is then in Ships.
4. **Ship market price** is the seed-ask formula (x5 of build) since there is no ship market.
5. ~~Start score is on a button.~~ Done in v2 run 2: background rescore (see above).
6. **No start score while a game is loaded**, and the manual button is disabled then. This changes v1, where the button worked in a running game but cleared that game's event subscriptions. To score inside a running game, the build would need its own engine statics (an isolated load context that unloads cleanly) or an engine change so `new Game` stops clearing process-wide singletons.
7. **Money format** keeps cents: "$530.00 ($673.00)", the ledger's format, not "$530 ($673)".
8. **Bootstrap default list** (`FromDefaults`, and "Reset to default list") still drops obsolete designs even when crates are in stock; only the picker offers them.
