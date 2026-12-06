# Assets valuation

Status: v1 built 2026-12-07 in two runs (engine + Api; ledger window + scenario creator score). v2 (Jon's 7 Dec 2026 decisions) run 1 built 2026-12-07: engine appraisal, Api, projector, tests. v2 run 2 (UI: both values, In production line, liabilities, background rescore) is not built yet. Open items are under "Open for Jon". Backlog item 23.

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

## UI (v1, run 2)

- **Lines:** `Pulsar4X.Client/Interface/Windows/AssetsValuationLines.cs` (no ImGui). `Rows(view)` gives Bank, Ships, Installations/components, Stockpiles, Tech, Total (the view's Total, as money). `PopulationLine(n)` gives "Population: N (not valued yet)". Population is never a row and never in Total. Tests: `AssetsValuationLinesTests`. **v2 run 1 left the rows at build cost only** (a compile fix); they do not show In production yet, so while a job is part-built the shown Total is more than the shown rows.
- **Ledger window:** a collapsing "Assets valuation" header under the finances, above the Statement and Flow tabs: the six rows in a table, then the population line. When the snapshot has no valuation it says "Assets valuation is not available." `LedgerWindow.DrawAssetsValuation` draws the table; the scenario creator uses it too.
- **Scenario creator:** a "START SCORE" section above Save. "Score the start" builds the starting game from the draft as it is and shows the same rows and population line. The score is a display only: it never disables Save or Save and play.
  - `IScenarioStore.Appraise(modPaths, draft)`; `UserScenarioStore` (Client.Host) saves a copy of the draft into a temporary folder with a store of its own, loads it and builds the game the way New game does (`NewGameRequests.FromDefaultStart`, `GameLifecycle.CreateGameCore`), appraises the player corporation with `FactionAppraisal.Appraise`, then deletes the folder. The draft and the user scenario folder are not touched.
  - `Pulsar4X.Client/State/ScenarioScore.cs` (no ImGui) wraps it: on any failure the window shows "The start could not be scored: <reason>". Tests: `ScenarioScoreTests`.

## v2 run 2 (UI, to build)

- Each row as build cost then market price in brackets, e.g. `$530 ($673)`; add the In production row; under Bank, the ledger balance and the two liabilities (accrued wages, accrued lab costs).
- Start score: rescore in the background after edits if the player does not notice it; otherwise monthly.
- Bootstrap: built obsolete items may ship, with a warning.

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
5. **Start score is on a button** until v2 run 2 (background rescore).
