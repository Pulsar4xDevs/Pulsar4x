# AI factions: goals, growth and a faction brain (build spec)

Status: build spec, 2026-12-19, branch `ai-faction-goals-1219` (from DamageBranch at `46e6aac8c`, Bridge and Command Levels merged). Revised from the 2026-12-18 review (branch `ai-goals-review-1218`) to Jon's finalized decisions of 18 Dec 2026 (section 8). Build status is in section 9.

Jon's ask: "next we need to start fleshing out goals and ai, so the ai in, especialy the warp start actualy do stuff and grow."

Paths are relative to `Pulsar4X/`. Code is named by file and member, not by line.

Background: the 29 Nov 2026 NPC company note (kept outside the repo) planned "chartered companies fill their need". Most of its phases 0–2 are built: recipes, kit scale, input buys, Make targets, `NpcEconomy` for companies, NPC labs and geo building. This spec is the next layer up: a **faction** that decides what to do. The colony and company plumbing it sits on stays.

---

## 1. What the warp start is

Scenario `Pulsar4x.Scenario.WarpTechStart` (`GameData/scenarios/warp-tech-start/`). Sol, Alpha Centauri and Canopus, plus a Thrumbrood nest (queen and 3 larvae) seeded 3 jumps from Sol (`ThrumbroodJumps` in `scenarioInfo.json`).

| Faction | Where | Start | Run by (before this build) |
|---|---|---|---|
| **United Earth Corp** (player) | Earth, plus Mars Outpost | 25 M cr, 7 ships, 10 ship designs, shipyard and launch complex | the player |
| **Americas Compact**, **Sino-Pacific Coalition**, **Euro Consortium** (Earth blocs) | Earth, 1,000,000 people each | 50 M cr, about 265 installations, one or two labs, a construction site, a refinery, a naval academy. No shipyard, no ship designs, no ships. `NpcEconomy` true. | `AutoHires` NPC |
| **Luna Concord** | Luna, 12,000 people | 2 M cr, 2 farms, 60 infrastructure, 2 auto-mines, 1 lab. `NpcEconomy` false | `AutoHires` NPC |
| **Ceres Depot** | Ceres, 800 people | 100 k cr, 5 refineries, 1 lab. `NpcEconomy` false | `AutoHires` NPC |
| **Strata Survey**, **Lode Mining** (`factions.json`) | one ship each at Ceres, no colony | 100 cr | standing fleet goals only, not `AutoHires` |
| Chartered companies | Earth (or the deposit body) | made at runtime by `FactionSpawner` | `AutoHires` NPC, `NpcEconomy` true |
| The Thrumbrood | a procedural system 3 jumps out | queen and larvae | `ThrumbroodAI` (creature AI, unchanged) |

`AutoHires = true` marks a computer faction. It is set for every colony-owning scenario faction in `ColonyFactory` and for companies in `FactionSpawner.Spawn`.

## 2. What the AI does today (code)

There is no faction-level AI. Everything an NPC does comes from standing mechanisms:

| Mechanism | Where | What it does |
|---|---|---|
| Monthly NPC tick | `PopulationProcessor.ProcessManager` (every 30 days) calls `FactionSpawner.TickSystem` | per **system**: fold broke companies, charter a company for a long high-price good, then `NpcGeoPlan.TickSystem` |
| `NpcGeoPlan` | `GameEngine/Factions/NpcGeoPlan.cs` | per `AutoHires` faction, each month: staff labs (`StaffLabs`), one research step (`ResearchStep`), one build step (`BuildStep`). It issues engine orders directly (`AddTechToQueueOrder`, `AssignScientistOrder`, `AddToConstructionQueueOrder`), except hires and market rows, which go through `CommandTranslator`. |
| Research choice | `NpcGeoPlan.NextTech` | crust survey, then mantle/seabed survey where a colony's body has the layer, then mining techs for mined layers. Nothing else. |
| Building | `NpcGeoPlan.TryBuildStation`, `TryBuildMine`, `TryQueueBuild` | only a survey station or a mantle/seabed mine. Queues only when every material is in the warehouse; otherwise a buy-and-hold row. |
| Catalog designs | `NpcCatalogDesigns.AfterTechLevelUp` (from `ResearchProcessor`) | an NPC that levels a tech gets every catalog component design for the unlocked templates |
| Colony market | `OfferStockPlan`, `BlocDemand` | lists stock, buys demand rows; bloc output is synthetic |
| Companies | `FactionSpawner.ConsiderSpawn`, `Spawn` | at most one charter per system per 180 days, `DefaultMaxSpawned` = 6 |
| Strata Survey and Lode Mining | `FactionFactory.AssignStandingJobs` | `SurveyStanding` / `MineStanding`, matched by faction and fleet name; now asks `CommandGate.Check(fleet, ShipGoal)` first |
| Autonomous pick | `GoalWeighting`, `AgentProcessor` | wired, but no commander has an `AgentDB`, so nothing picks |
| Planetary defence | `PlanetaryDefenceProcessor` | a colony with a fire control and weapons fires at hostile ships in reach |
| Bridge levels | `GameEngine/Engine/Orders/CommandGate.cs` | one gate for UI, translator, planners and NPC standing goals: Automated / Helm / Ship / Well / System / Sector; every refusal has a cause and a fix |

## 3. What the warp start does over a year (re-measured at `46e6aac8c`)

Headless run, seed 12345, home system focused (as the client does), stepped by `PlaythroughRunner.StepTo`, no player orders. About 22 s of wall time per game year, Debug build.

| Faction | Start | +180 days | +1 year |
|---|---|---|---|
| Americas Compact | 1,000,000 people, 50.0 M cr, 272 installations, 0 ships | 1,068,298, 55.8 M | 1,145,525, 56.1 M, **272**, 0 ships |
| Sino-Pacific Coalition | 1,000,000, 50.0 M, 265 | 1,068,298, 45.3 M | 1,150,652, 40.2 M, **265** |
| Euro Consortium | 1,000,000, 50.0 M, 264 | 1,068,297, 44.8 M | 1,150,651, 39.6 M, **264** |
| Luna Concord | 12,000, 2.0 M, food 360 t, water 2,880 t | 11,999, 0.79 M, **food 0, water 0** | 10,428, **0 cr** |
| Ceres Depot | 800, 100 k, food 72 t | 800, **food 0** | 685, 75 k |
| Strata Survey / Lode Mining | 1 ship each | | 120 / 24,785 cr, still 1 ship each |
| Chartered companies | none | | 1 (Americas Methalox Co.) |

Luna's ledger for the half year: `Research −1,210,000`, nothing else. Its lab ran `tech-crust-mining` until the money was gone (`FactionSpending.TryAccrueResearch` stops only when funds are short). The bloc ledgers show tax (+10.3 M a half year) against wages and staff wages (−10.9 to −11.7 M) and trade (+7.6 M for Americas Compact, −4.1 M for Euro Consortium).

## 4. What blocks growth (re-checked at `46e6aac8c`)

| # | Blocker | Where | Now |
|---|---|---|---|
| B1 | No faction-level decision maker. The only planner is per system, per month, and geo-only. | `NpcGeoPlan.TickSystem` | open |
| B2 | Research has a three-item menu and no budget. Labs go idle or eat all the money. | `NpcGeoPlan.NextTech`; `FactionSpending.TryAccrueResearch` | open |
| B3 | Construction waits for all materials; "no seller for space-crete or silicon". | `NpcGeoPlan.TryQueueBuild` | **changed.** Space-Crete is now **Concrete** (id `space-crete`), 95 regolith + 5 water = 100 at a refinery. Every bloc has a refinery, water (Earth is self-supplied) and regolith from the start mines' by-product, so Concrete can be **made**, not bought (a Make target on the warehouse). Silicon is needed only by the mines and the survey stations, and still has no seller. So infrastructure, farms, labs, warehouses, factories and refineries (iron, Concrete, stainless, copper) are buildable; mines and survey stations still wait on silicon. Still no partial-materials queueing (Q13). |
| B4 | Only two kinds of building are considered (survey station, layer mine). | `NpcGeoPlan.BuildStep` | open |
| B5 | No ship pipeline: NPCs have no shipyard, no ship designs, no ship design code. | — | open; catalog designs first (Q7) |
| B6 | No colonisation: `CreateColonyCommand` needs the faction's own surface survey. | `CommandTranslator.TranslateCreateColony` | open |
| B7 | Small NPC colonies have no income and no food plan. Luna has **no water deposit** (crust: iron, aluminium, silicon, titanium, chromium, nickel, cobalt, rare earths), and its farms turn water into food. Ceres has no listed deposits. Both can be fed only by **freight**. | Luna, Ceres | open; Q5 gives them `NpcEconomy` |
| B8 | The ship-only factions are hard-coded by name, not `AutoHires`, 100 cr. | `FactionFactory.AssignStandingJobs` | open |
| B9 | Military goal types have no planners. Ships never fight without the player. | `GoalsDB` | open; defence-only (Q11) |
| B10 | Personality exists only as `AgentDB` weights, and no entity has one. | `AgentDB` | replaced by profiles (Q12) |
| B11 | 32 factions ever (the faction mask, `Game`); 6 companies. | `Game`, `FactionSpawner` | kept; the brain checks the cap (Q10) |
| B12 | A system nobody has focused runs its daily processors only every 10 days. | `PlaythroughRunner`, hotloop | not changed (Q9); the brain itself runs on game time |
| B13 | Component designs an NPC makes itself must be researched; `ComponentDesigner.StartResearched` is the only bypass, and it is global. | `ComponentDesigner` | runtime designs later (Q7) |

New since the review:
- **Bridge levels.** A ship takes ship goals (survey one body, local-well trade, mine, move-to) only with a Ship Bridge and a **captain**; fleet goals (Well, System, Sector, hub-and-spoke) need a working **Flag Bridge / CIC** with a **Flag Officer**; rank caps the reach (System 6+, Sector 8+); trade reach is one step wider than survey reach; "Flag Officer fills captains" autofills empty chairs; destroying the last Ship Bridge wrecks the ship. `CommandGate.Check(unit, command)` answers every case with a cause and a fix, and `CommandTranslator.Translate` asks it first. The brain must therefore **seat a captain** before it gives a ship a goal, and **a Flag Officer** before it gives a fleet goal.
- **Salvage & Wrecks.** Wrecks, lifeboats and salvage exist (`SalvageCommand`, `CollectCargoCommand`). The brain does not salvage in this build (leftover).
- **Thrumbrood.** Creatures have mind levels (larva Ship, stage 8+ Well, queen System) and their own AI; they take no player orders. The brain leaves them alone (a `Creature` profile hook only).

## 5. The design

### 5.1 Principles (from the decisions)
1. **Player commands only (Q1).** The brain issues `GameCommand`s through `CommandTranslator.Translate` as the faction, the path the UI and `FactionSpawner.Issue` use. Ship and fleet commands are checked with `CommandGate.Check` first, and the translator checks again. It never calls `AgentProcessor.AssignGoal`, engine orders or datablob setters. A refused command is logged with the translator's text (for a gate refusal, the gate's cause and fix) and put on a cooldown, not retried blindly.
2. **No cheats (Q2).** No free money, materials, ships, research or discounts at any difficulty. Difficulty changes only the pass interval, commands per pass and scoring.
3. **Strategic layer only.** The brain decides *what*; the existing goals, planners, construction, industry, market and research processors do the *how*.
4. **Deterministic.** Factions in id order, colonies and candidates in id or ordinal order, tie-breaks from a seeded stream (`game seed ^ faction id ^ pass number`), no wall-clock input to any decision. (The pass's wall time is measured for the log and the tests only.)
5. **Data-driven knobs.** Profiles are records with defaults in code (`FactionAiSettings`, like `ThrumbroodSettings`); a scenario may name a faction's profile (`AiProfile` on the colony or faction blueprint).
6. **Observable to the SM only (Q8).** Decisions go to a saved ring buffer on the faction and to the SM log; a small read-only dev panel shows them. The player sees only results.

### 5.2 Shape

```
FactionAiProcessor.Tick(game, now)            // on the sim thread, after every system has stepped
  for each brain faction in id order whose NextPass <= now:
    situation = FactionSituation.Build(faction)            // one read-only snapshot for the pass
    weights   = profile.Weight[g] × urgency[g](situation)   // Survive is a gate: it runs first and can veto
    for each goal, highest weight first, while commands < profile.CommandsPerPass(difficulty):
        planner[g].Plan(context)  →  context.Issue(target, GameCommand, reason)
    NextPass = now + profile.IntervalDays(difficulty)
```

| Piece | What it is |
|---|---|
| `FactionGoalType` | the faction's own goal enum (Q14): `Survive`, `Economy`, `Research`, `Explore`, `Expand`, `Defend`, `Raid`, and `Prospect` (added 2026-12-22, Nimble Expansion only: a shipyard, then a belt miner prospecting the asteroid belt; see doom-asteroid-comms.md, Belt sighting). Separate from `GoalType` (unit orders); no strategic value is added to `GoalType`. |
| `FactionAiProfileKind` | `BureaucraticBloc`, `ColonyEconomy` (Luna-Ceres economy), `NarrowCompany`, `NimbleExpansion`, `Pirate`, `Creature` (stub) |
| `FactionAiProfile` | a record of knobs per kind (5.4) |
| `FactionAiSettings` | defaults in code: the profile table, difficulty factors, pirate settings, log size |
| `FactionAiDB` | on the faction entity, saved: profile kind, difficulty, next pass date, pass count, last weights, cooldowns per intent key, counters (issued, refused), last pass time, and the decision log ring buffer (200) |
| `FactionAiDecision` | date, goal, action, target, reason, score, accepted, result text |
| `FactionSituation` | the numbers every planner reads (5.3) |
| `IFactionGoalPlanner` | one class per `FactionGoalType`: `Urgency(situation, profile)` and `Plan(context)` |
| `FactionAiContext` | the pass: faction, situation, profile, seeded random, command budget, and `Issue(target, command, goal, reason)` |
| `FactionAiCommands.Issue` | the only way out: gate check for ships and fleets, `CommandTranslator.Translate`, log, cooldown on refusal |
| `IAiShipDesignSource` | where a faction gets a ship design for a role (`Surveyor`, `Freighter`, `ColonyShip`, `Warship`). `CatalogShipDesignSource` is the only implementation (Q7); a runtime designer can be added behind the same interface later |
| `PirateSpawner` | occasional seeded pirate factions, cap-checked (Q10, Q11) |
| `FactionAiView` + dev panel | read-only projection for the SM dev panel (Q8) |

The brain is created for every `AutoHires` faction that is not the local human, at game start and when a company is chartered (`FactionAi.Attach`). Strata Survey and Lode Mining get the `NarrowCompany` profile by name in the warp-start data (`AiProfile`), so the brain watches their money; their standing jobs stay as they are (leftover: move them to commands).

### 5.3 Situation signals

| Signal | Source |
|---|---|
| Funds; net income a month (last 3 billed months); runway in months | `Ledger`, `FactionSpending` |
| Research spend a month | ledger `Research` lines |
| Days of food and water per colony; people; self-supplied or not | `ColonyNeeds` |
| Labs: total, idle (empty queue), unstaffed | `ResearcherDB` via `NpcGeoPlan.Labs` |
| Construction: site points, queue length, holds | `LocalConstructionDB` |
| Stock of a good on a colony | `CargoStorageDB` |
| Ships by role, captained or not; fleets with a working flag | `ShipInfoDB`, `CommandGate` |
| Hostile ships seen in own systems | stances (`FactionStanceRules`) and the systems' ships |
| Known bodies the faction has surveyed | `GeoSurveyLevels` |

### 5.4 Profiles and pacing (Q3, Q4, Q12)

Defaults in `FactionAiSettings` (Tweaker reviews the numbers):

| Profile | Who (warp start) | Pass interval | Commands a pass | Goals (base weight) | Build | Expand |
|---|---|---|---|---|---|---|
| **Bureaucratic Bloc** | Americas Compact, Sino-Pacific Coalition, Euro Consortium | **120 days** | 2 | Survive, Economy 1.0, Research 0.6, Explore 0.2, Expand 0.1, Defend 0.5 | at most 1 build a pass; only with a runway of 36+ months; keeps 40 % of funds in reserve | off Earth **very slowly**: not before year 5, then at most one colony every 10 years |
| **Luna-Ceres Economy** (`ColonyEconomy`) | Ceres Depot | 30 days | 4 | Survive, Economy 1.0, Research 0.3, Defend 0.3 | 1 build a pass, runway 12+ months | none |
| **Narrow Company** | chartered companies, Strata Survey, Lode Mining | 30 days | 3 | Survive, Economy 1.0, Research 0.3 | its own good's producer and inputs | none |
| **Nimble Expansion** | Luna Concord | **20 days** | 5 | Survive, Economy 1.0, Research 0.6, Explore 0.6, Expand 0.6, Defend 0.4 | up to 2 builds a pass, runway 9+ months | after year 1, one colony a year at most |
| **Pirate** | spawned (5.9) | 10 days | 2 | Survive, Raid 1.0 | none | none |
| **Creature** | Thrumbrood (hook) | no pass | 0 | — (`ThrumbroodAI` stays) | — | — |

Difficulty (`GameSettings.FactionAiDifficulty`, default Normal) changes pace and scoring only:

| Level | Interval | Commands a pass | Scoring |
|---|---|---|---|
| Easy | × 1.5 | − 1 (at least 1) | — |
| Normal | × 1 | + 0 | — |
| Hard | × 0.75 | + 2 | research scored with a lookahead bonus for techs that unlock buildable designs |

### 5.5 Goals and planners

| Goal | Urgency | Actions (all player commands) |
|---|---|---|
| **Survive** (a gate) | runway under the profile's lab minimum; food or water under 60 days on a colony that eats from stock | **Lab runway guard (Q6):** remove queued techs from labs (`RemoveTechFromQueueCommand`) so no lab day is billed. Food and water: a buy row on the home colony (`SetStockRangeCommand` market min), and a captained freighter on `TradePairCommand` from the cheapest same-well seller. Survive running blocks new builds and new research that pass. |
| **Economy** | a building role short (infrastructure under the population's need, farms short for a self-fed colony, no Concrete stock), an idle site | Keep a Concrete Make target on a colony with a refinery (`SetStockRangeCommand` industry min/max) so the refinery makes it from regolith and water. Queue one site building (`AddToConstructionQueueCommand`) when every material is in the warehouse; otherwise a buy-and-hold (the same rows `NpcGeoPlan` uses) and wait. Role list: infrastructure, farm, lab, refinery, factory, warehouse; then `NpcGeoPlan`'s survey stations and layer mines. |
| **Research** | an idle lab while the runway allows | Staff labs (`AssignScientistCommand`, `HireCandidateCommand`). Queue on idle labs (`AddTechToQueueCommand`): `NpcGeoPlan.NextTech` first, then a scored pick over every researchable tech (cheapest first, bonus for a category the profile wants), deterministic ties. |
| **Explore** | a captained survey ship and an own-system body the faction has not surveyed | `GeoSurveyCommand` to the nearest such body. Without a survey ship: ask the design source for a `Surveyor` and queue one at an own shipyard (`QueueIndustryJobCommand`) when there is one. |
| **Expand** | a surveyed colonisable body, the profile's expand clock | `CreateColonyCommand` on the best surveyed body, within the profile's pace. |
| **Defend** (defence only, Q11) | hostile ships in an own system | move an armed, captained own ship to the threatened colony (`MoveToBodyCommand`) and point its fire control at the intruder (`SetFireControlTargetCommand`). Never changes a stance, never moves on a foreign colony. |
| **Raid** (pirates only) | always | move to a target body that has foreign shipping or a colony (`MoveToBodyCommand`), and fire at hostile ships in reach. |

`NpcGeoPlan` and the brain (no second decision maker): for a faction with a brain, `NpcGeoPlan.TickSystem` only staffs labs and settles holds. Its research step (`NextTech`) and build choice (`FindStation`, `FindMine`) are the brain's tools, issued as commands. Factions without a brain keep today's monthly geo step.

### 5.6 Luna and Ceres (Q5, Q13)
- `NpcEconomy` true in the warp-start data: they collect tax and pay wages like the blocs.
- The lab runway guard stops the research drain first.
- Their food and water come from Earth by **freight**: each starts with one stock freighter (`default-ship-design-freighter`) with a captain in the warp-start data, and the Survive planner keeps a `TradePairCommand` running from the Earth bloc that sells water (and food) to the home colony. Water and food are bought at the seller's ask and carried; nothing is created.
- Their buy rows stay as the scenario sets them.

### 5.7 Ships and designs (Q7)
- `IAiShipDesignSource.DesignFor(faction, role)`: a held design for the role first, then a **catalog** ship design (`StartingGameData.ShipDesigns`) whose components the faction holds, granted as `NpcCatalogDesigns` grants component designs. Roles are read from the design's parts (geo surveyor, cargo hold, colony berths, weapons).
- Ships are built only at a faction's own shipyard (`QueueIndustryJobCommand`), with real materials. A bloc has no shipyard design at the start; building one is a later slice (leftover), so in this build the AI's ships are the ones it starts with.
- A ship gets a captain before a goal: `AssignCaptainCommand` with a free officer. Without a free officer the gate's refusal is logged.

### 5.8 Wars, stances and diplomacy (Q11)
- Defence only. The brain never issues `SetFactionStanceCommand` or `SetFactionGrantCommand`. Diplomacy is a stub (`IDiplomacyAdvisor` is not built; listed as a leftover).

### 5.9 Pirates (Q10, Q11)
- `PirateSpawner`, run from the brain tick: not before **day 720** of the game, then a seeded roll every **180 days** with chance **0.25**, at most **1** pirate faction alive. It refuses when the faction count is within **4** of the 32-faction mask cap.
- A pirate faction is a small faction (`Pirate` profile) with one armed catalog ship and a captain at a seeded asteroid or outer body of a system that has an NPC colony; its stance is Hostile to every faction and every faction's stance to it is Hostile (set at creation by the spawner, like a scenario faction's start stance; the brain itself never changes a stance).
- Pirates are deterministic from the game seed and the date; a test can force or forbid them with `FactionAiSettings.Pirates`.

### 5.10 Visibility (Q8)
- `FactionAiDB.Log`: the last 200 decisions, saved.
- SM log: each pass publishes one `FactionAiDecision` event to the SpaceMaster faction only (not the player's log).
- Dev panel "AI Factions" (dev tools, read-only): pick a faction; profile, next pass, weights, counters and the last decisions.

### 5.11 Performance (Q9)
- One pass per faction per interval; the situation is built once per pass from existing aggregates; at most N commands a pass.
- No background throttling is added. The tests measure the brain pass cost and the tick cost with and without the brain, and the job report records them.

## 6. Slices

**This build (`ai-faction-goals-1219`):**
1. Architecture: `FactionGoalType`, profiles and settings, `FactionAiDB`, processor hook, situation, executor, log, SM event.
2. Survive (lab runway guard; food and water freight), Economy (Concrete Make target, role builds), Research (staffing, scored pick); `NpcGeoPlan` folded in.
3. Luna and Ceres on `NpcEconomy` with a freighter each.
4. Explore and Expand with existing ships and the catalog design source; Defend posture; Pirates.
5. Dev panel; tests; measurements.

**Later (not in this build):** a shipyard and launch complex for blocs and ship building at scale; the runtime ship designer behind `IAiShipDesignSource`; defence fleets and warship designs; hub-and-spoke freight networks with Flag Officers; salvage; diplomacy; moving Strata and Lode's standing jobs to commands; Thrumbrood under the `Creature` profile.

## 7. Who owns what

| Area | Owner |
|---|---|
| Brain, planners, situation, log, tests | Progex |
| Travel estimates, transfer windows, defence movement | Kepler (planners call his helpers) |
| Every number: thresholds, profile values, pirate odds, Luna and Ceres economics | Tweaker |
| Dev panel, any player-facing AI text | Uxie |
| Bridge and captain rules | `bridge-levels-review.md`, through `CommandGate` |

## 8. Decisions (Jon, 18 Dec 2026)

1. **Commands.** The AI acts **only** through normal player commands (`GameCommand` via `CommandTranslator`, the player's path) and routes ship and fleet goals through `CommandGate`. No direct state mutation, no `AgentProcessor.AssignGoal` or internals behind the player's back. A refused command is logged with the gate's cause and fix, not retried blindly.
2. **Cheats.** None on Hard: no free resources, no skipped supply chain, no cost discounts, no research bypass. Difficulty changes only cadence, commands per pass and scoring.
3. **Who gets the brain, and pacing.** The Earth blocs (Americas Compact, Sino-Pacific Coalition, Euro Consortium) are slow, inefficient bureaucracies: long decision intervals, conservative expansion. The smaller factions and companies are the nimble actors that grow: narrow-focus companies versus wider nimble factions (Luna Concord, Ceres Depot, Strata Survey, Lode Mining, chartered companies).
4. **Bloc colonisation.** Earth blocs colonise off Earth very, very slowly. (Replaces the old slice test "a bloc founds a colony off Earth within 3 game years".)
5. **Luna and Ceres.** They get the NPC economy controller (`NpcEconomy`: tax and wages) and stabilise and grow through the real supply chain.
6. **Lab costs.** NPCs pay the same lab and research costs as the player, plus a runway guard so a faction does not bankrupt itself or starve its colony running labs.
7. **Ship designs.** Catalog designs first (stock designs, granted as `NpcCatalogDesigns` does for components). A clean extension point (`IAiShipDesignSource`) for a later runtime designer; the designer is not built now.
8. **Visibility.** AI decisions show in a dev panel and the SpaceMaster log only; no normal-player UI. The player sees results (colonies, ships, events).
9. **Throttling.** No distant-system or background throttling now. Measure the brain's cost and the tick cost with and without it in tests, and record the numbers.
10. **Faction cap.** Stay inside the 32-faction mask and the company cap. The brain never creates factions freely; pirate spawning checks the cap first.
11. **Wars and pirates.** Defence-only by default (the AI never starts a war). Occasional pirate factions cause trouble: deterministic and seeded, testable, and quiet in the early turns.
12. **Goal profiles.** At least Bureaucratic Bloc, Narrow Company / Luna-Ceres Economy, Nimble Expansion Faction and Pirate (a Creature hook for the Thrumbrood may be a stub).
13. **Supply chain.** The real one: construction waits for real materials bought or made through the market and industry; no partial-materials shortcut, no free materials. Concrete is 95 regolith + 5 water.
14. **Goal architecture.** Faction goals use their own `FactionGoalType` enum, separate from ship and fleet orders (`GoalType`).

## 9. Build status

Built 19 Dec 2026 on branch ai-faction-goals-1219 (job report `/home/se5a/grokbot-jobs/ai-faction-goals-1219/REPORT.md`).

- **Code**: `GameEngine/Factions/Ai/`: `FactionGoalType`, `FactionAiSettings` (profiles), `FactionAiDB`, `FactionSituation`, `FactionAiContext.Issue` (the only way out: `CommandGate.Check` for ship and fleet targets, then `CommandTranslator.Translate`), planners `SurvivePlanner`, `EconomyPlanner`, `ResearchPlanner`, `FleetGoalPlanners` (Explore, Expand, Defend, Raid), `AiShipDesignSource`, `PirateSpawner`, `FactionAi` (the tick, called from `MasterTimePulse.AdvanceOneStep` after transfers). Dev panel: `Pulsar4X.Client.Host/DevTools/FactionAiWindow.cs`.
- **NpcGeoPlan** steps aside for a faction with a brain (it still settles construction holds); with `GameSettings.FactionAiEnabled` off it runs as before. Its station and mine choice is shared with the Economy planner.
- **Data**: warp-tech-start only (scenario files, not basemod): `AiProfile` on the blocs, companies, Luna and Ceres; Luna and Ceres `NpcEconomy`; Luna gets one stock freighter with a captain. Ceres has none: a ship-level freighter's trade reach is its own well, so Ceres to Earth is refused by the gate.
- **Tests**: `FactionAiTests`, `FactionAiYearTests`.
- **Measured** (one year headless, seed 12345): every pass together about 17 ms; the year ran 23.3 s with the brain and 23.8 s without (noise).
- **Not reached**: Luna and Ceres do not stabilise. Their staff wages exceed their tax, and a broke bloc posts no bids (agent-notes, "Luna Concord and Ceres Depot go broke on the NPC economy").
- **Left for later**:
  - a runtime ship designer behind `IAiShipDesignSource`;
  - a Flag Bridge or Flag Officer for interplanetary freight;
  - export trade runs;
  - pirate raids that attack (they only move today);
  - the Creature profile (a stub);
  - Expand beyond `CreateColonyCommand` on a surveyed body.
