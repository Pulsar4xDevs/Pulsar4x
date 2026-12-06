# Assets valuation

Status: Built 2026-12-07 in two runs. Run 1: engine appraisal, Api view, projector fill, tests. Run 2: the ledger window section and the scenario creator's start score. Open items are under "Open for Jon". Backlog item 23.

Jon (6 Dec 2026): "how about we have a way to 'appraise' the whole faction? it's be the value of everything the faction owns, along with it's bank account. the start scenario could have a score of this too, so players could design a whole starting setup within a value."

## Jon's decisions

- Value at build cost.
- Colonies are valued at the build cost of what is on them (the same way as ships).
- Researched tech is valued at its research time plus energy cost.
- Damaged ships keep their full value (no maintenance yet).
- The scenario value is a displayed score only, not a cap.
- Shown in the ledger window as "Assets valuation", with a breakdown: bank, ships, installations/components, stockpiles, tech.
- Population is not scored. It shows as a separate line with the head count and the words "not valued yet".
- The scenario creator shows the starting setup's score.

Later, not now: maintenance and wear, depreciation.

## One unit: credits at build cost

Everything is in credits. Build cost is the engine's embodied energy (`Energy/EmbodiedEnergy.cs`: the item's own build energy plus everything it was made from, down to mineral extraction) times `EnergyPricing.CreditsPerKWh` (game setting, default 1 cr/kWh). No market markup: that markup is what a seller asks, not what it cost to build. The same kWh x credits-per-kWh rule is used by `MarketAppraisal.EnergyCostOf`.

## Categories

Code: `GameEngine/Factions/FactionAppraisal.cs`, static `FactionAppraisal.Appraise(Game, factionId)`, read-only. It returns `FactionAppraisal.Result`.

| Category | What it counts | Engine data read |
|---|---|---|
| Bank | Current funds | `FactionInfoDB.Money.GetCurrentFunds()` (the ledger balance, the same as the Funds line) |
| Ships | Each ship the faction owns, at its design's build cost | Every system's entities with `ShipInfoDB` and this `FactionOwnerID`; `EmbodiedEnergy.OfDesign(ShipInfoDB.Design)` = hull assembly energy + each component's build cost x count. Damage is ignored. |
| Installations/components | Every component mounted on the faction's colonies | Every system's entities with `ColonyInfoDB` and this `FactionOwnerID` (as ships are found), each colony's `ComponentInstancesDB.ComponentsByDesign`; build cost of the instance's design x count |
| Stockpiles | Everything in cargo on the faction's colonies and ships: minerals, materials, fuel, and crated components | `CargoStorageDB.TypeStores` → `CurrentStoreInUnits` x `EmbodiedEnergy.PerUnit(id)`; a crated component (a `ComponentInstance` in cargo) at its design's build cost |
| Tech | Every researched tech level | `FactionDataStore.Techs` with `Level > 0`; research points = Σ `CostFormula(Level = l)` for l = 0..Level-1; credits = points x the reference lab's cost per point (below) |
| Population (not in Total) | Head count of the faction's colonies | Σ `ColonyInfoDB.Population` values |

Total = Bank + Ships + Installations/components + Stockpiles + Tech. Each category is rounded to the cent first, so Total is exactly their sum.

### Tech: research time plus energy cost

A researched level took `points / lab points per day` lab-days. Each lab-day costs the lab's running cost (`ResearchPointsAtbDB.CostPerDay`, credits) plus its energy (`PowerConsumerAtb.Draw_kW` x 24 h x credits per kWh). So one research point costs `(CostPerDay + Draw_kW x 24 x CreditsPerKWh) / PointsPerEconTick`.

The reference lab is the faction's research lab design (a component design with `ResearchPointsAtbDB`); with several, the first by `UniqueID`. The basemod Research Lab is 5 points a day, 10,000 cr a day and 1,500 kW, so one point is (10,000 + 36,000) / 5 = 9,200 cr. Funding level, scientist bonuses and category bonuses are not counted (standard funding, no bonus).

## Api

`Pulsar4X.Api/Snapshots.cs`: `AssetsValuationView(Bank, Ships, InstallationsAndComponents, Stockpiles, Tech, Total, PopulationHeadCount)` and `FactionSnapshot.AssetsValuation`. `GameProjector.ProjectFaction` fills it from `FactionAppraisal.Appraise`.

## UI (run 2)

- **Lines:** `Pulsar4X.Client/Interface/Windows/AssetsValuationLines.cs` (no ImGui). `Rows(view)` gives Bank, Ships, Installations/components, Stockpiles, Tech, Total (the view's Total, as money). `PopulationLine(n)` gives "Population: N (not valued yet)". Population is never a row and never in Total. Tests: `AssetsValuationLinesTests`.
- **Ledger window:** a collapsing "Assets valuation" header under the finances, above the Statement and Flow tabs: the six rows in a table, then the population line. When the snapshot has no valuation it says "Assets valuation is not available." `LedgerWindow.DrawAssetsValuation` draws the table; the scenario creator uses it too.
- **Scenario creator:** a "START SCORE" section above Save. "Score the start" builds the starting game from the draft as it is and shows the same rows and population line. The score is a display only: it never disables Save or Save and play.
  - `IScenarioStore.Appraise(modPaths, draft)`; `UserScenarioStore` (Client.Host) saves a copy of the draft into a temporary folder with a store of its own, loads it and builds the game the way New game does (`NewGameRequests.FromDefaultStart`, `GameLifecycle.CreateGameCore`), appraises the player corporation with `FactionAppraisal.Appraise`, then deletes the folder. The draft and the user scenario folder are not touched.
  - `Pulsar4X.Client/State/ScenarioScore.cs` (no ImGui) wraps it: on any failure the window shows "The start could not be scored: <reason>". Tests: `ScenarioScoreTests` (plain draft scores, total is the sum, nothing saved; a new component design and a starter ship score higher; a start that cannot be built shows the fallback and still saves).

## Example: Warp Tech start, player (seed 12345)

From `FactionAppraisalTests.EarthStart_HasAValueInEveryCategory_AndTotalIsTheirSum`:

| Line | Credits |
|---|---|
| Bank | 25,000,000.00 |
| Ships | 15,636,853.64 |
| Installations/components | 26,966,043.50 |
| Stockpiles | 81,951,103.92 |
| Tech | 10,233,344,000.00 (1,112,320 research points x 9,200 cr) |
| **Total** | **10,382,898,001.06** |
| Population | 9,000 (not valued yet) |

## Open for Jon

0. **Tech is about 98.6 % of the start score.** At the reference lab's cost (9,200 cr a point, mostly the 10,000 cr a day running cost and 36,000 kWh a day of power), the start's 1.1 million researched points come to 10.2 billion cr. Everything physical is about 150 million. Options: keep it (tech really is the costly part), value tech at energy only (7,200 cr a point, still about 98 %), leave starting levels out of the score, or show tech beside the total and not in it. Built as written; nothing changed until you choose.
1. **Unit and markup.** Build cost is embodied energy x credits per kWh (1 cr/kWh), with no market markup (the seed ask adds x5). Is cost without markup what you meant?
2. **Bank is the ledger balance.** Wages and lab costs accrued this month and not yet billed are not taken off. Should they be?
3. **Crated components count as stockpiles**, not installations/components. Installations/components is only what is mounted on a colony.
4. **Ship cargo and fuel count as stockpiles.** Everything in a ship's hold or tank is counted, as on a colony.
5. **A ship is valued at its design**, not at its mounted parts. A refitted ship takes its current design; a part mounted outside the design is not counted.
6. **Not counted yet:** hulls waiting on a slip, part-built jobs (resources already spent on a queued job), ordnance in magazines (only cargo), and the colony body itself.
7. **Tech starting levels count.** Techs a scenario starts researched are valued like researched ones, so a high-tech start scores higher.
8. **Reference lab.** One lab-day at standard funding, no scientist or category bonus. A faction with no lab design values tech at 0.
9. **Thread note.** `EmbodiedEnergy` keeps a cache per faction data with no lock. The projector now reads it on every faction snapshot; market pricing already reads it from processors.
10. **The start score is on a button, not live.** Building the starting game takes a few seconds and runs on the UI thread, so the creator scores only when "Score the start" is pressed, and the shown score can be out of date after later edits (it clears when another draft or base is loaded). Should it rescore by itself, or run in the background?
11. **The start score uses master seed 12345.** New game's seed is chosen there, not in the creator. A fixed seed gives the same draft the same score; with a random start system a real game can start elsewhere and score differently.
12. **Tech dominates the start score too** (see 0): in the Warp Tech example above, tech is 10.2 of the 10.4 billion, so one extra starter ship barely moves the total. The breakdown shows Ships separately.
