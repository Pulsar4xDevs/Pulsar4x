# Agent notes

Inbox for small bugs and follow-ups that came up while doing something else. Any agent session in this repo should read this at the start and append to it.

## How to use this file

- One item, one heading. Say what happens, the file and function, and how you know. A repro or a test name is enough. Skip a story about how you found it.
- Read the open items before you edit. If you are already in that code and the fix is small, do it in the same pass, then mark the note done.
- A new problem that is unrelated to the task, or that is not a small change, gets an entry and stays unfixed.
- When you fix one, replace the body with the date and the one-line outcome, or delete the entry. An open heading means it is still open.
- Longer writeups already have a home. Link them. Do not paste them here.
- Plans own their own "later" lists, and the master plan carries the ones from deleted plans. Do not copy those into this file.
- No secrets, no save files, no logs.

## Longer notes, already written

Everything is linked from [master-plan.md](master-plan.md): the work queue, the open plans in `plans/`, and the reference notes in `design/`. This file is only the bug inbox.

## Done

### OrbitalMath cannot move a ship along a very thin hyperbola round an asteroid (fixed)

2026-12-23, job orbitalmath-multisoi-1223. The cause was in OrbitalMath's hyperbolic Kepler solve, `TryGetHyperbolicAnomaly`. It started Newton's method at H = M, and sinh(H) overflows once |M| passes about 710. Round Ellie, M is about 1e11 at once; it is also reached by an ordinary e = 10 hyperbola near Earth's sphere edge. The result was NaN, and `GetStateVectors3D` / `TrueAnomalyFromTime` then held the epoch state. The solve now starts at an upper bound of the root, so Newton comes down without overshoot and any e > 1 and any M converge. That is OrbitalMath 3ac39be (branch ada-high-e-hyperbola-1223, local, not pushed yet); Pulsar4X's `lib/OrbitalMath` holds that build. We also found a second cause in the game: `OrbitMath.TimeToRadius` ignored a hyperbola's epoch mean anomaly. An orbit built on entering a sphere had its sphere exit scheduled half a pass early, `ChangeSOIProcessor` dropped that exit as stale, and a flyby never left. It now subtracts Mh0 / n. A ship with no orders now crosses Ellie's 128 km sphere and leaves the far side (`MultiLevelNewtonianTransferTests.AShipWithNoOrders_CrossesEllieSphere`). `SoiTransferAction.TryCapture` keeps the e > 1000 branch, but only for the capture itself: it now waits for the native closest point instead of flying its own straight line. A ship crosses Ellie's whole sphere in about 80 s, too short for a finite capture burn, so the capture there is still one impulsive burn paid from the tank.

### A ship at Luna is told to warp when moved to Ellie (fixed)

2026-12-23, job orbitalmath-multisoi-1223. `PatchedConicPlanner` now plans up to two spheres on each side of the common ancestor (`PatchedConic.TryGetChains`): Luna to Ellie or Mars, Mars to Luna, and a moon to another planet's moon. Climbing out of a moon takes one burn, at the moon. It is aimed so the hyperbola round the planet leaves with the window's excess, at the cheapest phase of the moon's month (closed form, short way or falling past the planet). Going down to a moon, the cruise correction aims at the point where the moon-bound hyperbola enters the planet's sphere, and a second correction inside that sphere aims at the moon. `MovePlanner` sends these through `EvaluatePatched`. A mid-course correction under 1 m/s used to be skipped. It now still burns when it would move the arrival by more than a tenth of the target's sphere (`SoiTransferAction.MissFraction`): Luna to Ellie's plan was within 0.5 m/s, which is a 10,000 km miss after 233 days, and her sphere is 128 km. Results: Luna to Ellie 9,750 to 11,000 m/s through 2050 (flown on 2050-01-02: 6,696 m/s departure, a 0.01 m/s correction, 3,811 m/s capture, 10,507 m/s spent as planned); Luna to Mars 3,495 m/s; Mars to Luna 3,661 m/s (flown: 3,735 m/s spent including a 13 m/s correction). The remaining "no route" refusal now says "no Newtonian route from X's sphere into Y's", not "warp". Tests are in `MultiLevelNewtonianTransferTests`.

### Unseeded Guid in CommsBriefings fails the determinism scan (fixed)

2026-12-23, job doom-alert-luna-economy-1223. The preview's dedupe key is now `preview:<the faction's next comms message id>` (`FactionCommsDB.NextId`): unique on the faction, saved with it, and seeded. `Engine_HasNoUnseededRandomnessOutsideTheKnownSites` no longer lists CommsBriefings; it still fails on four other sites (see the open note "The determinism scan flags four seeded Random sites").

### Faction AI's days of water count the people only, not the farms' water (fixed)

2026-12-23, job doom-alert-luna-economy-1223. `ColonyNeeds.WaterUsePerDay` is the people's water plus `FarmWaterPerDay` (the farms' full rate while the food stock is below its cap, else the larger of the room left and a day's food, as `FarmDays` grows it). `FactionSituation.WaterDays` and `ColonyNeeds.DaysOfStock` use it, so the colony view's water days (`WaterDaysOfStock`) now agree with the real runway; its per-day column (`WaterPerDay`, people only) is unchanged. Luna's start: 480 days, not 720. `LunaConcordSurvivalTests.TheDaysOfWater_CountTheFarmsDraw_AsWellAsThePeoples`.

### Luna Concord and Ceres Depot go broke on the NPC economy (fixed for Early Tech Luna)

2026-12-23, job doom-alert-luna-economy-1223. Still true on this branch before the fix (hands-off Early Tech: broke in March 2051). Luna Concord's Early Tech colony data now sets `TaxPerPersonPerMonth` 16 (a life-support levy; the game's `BlocTaxPerPersonPerMonth` 2 stays for everyone else, `FactionInfoDB.TaxPerPersonPerMonth`, `FactionSpending.TaxPerPersonPerMonth`). 12,000 residents pay about 192k a month against about 178k of staff and crew wages, so funds rise slowly (2.0M to 2.33M over two years) and its lab mostly idles on the runway guard. With money, Luna's Expand goal now settles an empty colony on Earth (2051-02). Not done: Warp Tech Luna and Ceres Depot (Warp Tech only) have the same wage gap; the same field in `scenarios/warp-tech-start/colonies.json` would cover them once checked with a Warp Tech run (Ceres has 800 people, so a levy alone would need about 20 cr a head). `LunaConcordSurvivalTests.HandsOff_TwoYears_LunaStaysSolvent_AndKeepsItsWater`.

### Luna Concord runs out of water after about 16 months (fixed for Early Tech Luna)

2026-12-23, job doom-alert-luna-economy-1223. Still true before the fix (hands-off Early Tech: dry in May 2051, starving from June). Luna Concord's Early Tech colony data now sets `IceWaterPerDay` 20,000 (its own polar ice workings, about one 1 km² Ice Mine; `ColonyNeedsDB.IceWaterPerDay`, `ColonyNeeds.IceWaterDays`): that much water a day into stock, up to 180 days of all its water use. The stock falls from 8.64M to about 3.2M (179 days) by late 2050 and holds there; food holds at 994k; the population holds at 11,999 for two years. This is colony data for one established colony, not free water for new ones, so "Off-Earth water industry is a later step" stays open. Warp Tech Luna (with its freighter) is not changed or checked.

2026-12-23, merge of DevBranch into ada-industry-progression-1222. The industry branch's water sector replaces that shortcut: `IceWaterPerDay` and `ColonyNeeds.IceWaterDays` (and DevBranch's `LocalWaterDays` / `LocalWaterCap`) are gone. Early Tech Luna Concord now starts with two Prefab Ice Harvesters (20 t a day) and the Luna Treatment Plant (14 t a day of waste water), plus the industry kit's techs and designs as in the Warp Tech Luna. Luna's crust water deposit (`systems/sol/luna.json`) was abundance 0.05, only 50 t, gone in three months; it is now 50 (50,000 t, the polar ice the industry plan names), about 20 years at the 6.6 t a day the harvesters draw. Hands-off for two years: water holds at the ceiling (233 days), funds 2.0M to 2.32M (`LunaConcordSurvivalTests`).

### Haul and Refuel command tests fail "No working warp drive" (fixed)

2026-12-23, job tests-luna-check-1223. Stale test ships, not an engine fault. Their `WarpAbilityDB` had no `EnergyGenAbilityDB`, so `WarpMoveAction.Execute` fails "No working warp drive" at once. Since c07cd5ed5 (the agent runs a wake that came mid-plan right away) that failure reaches the goal inside the command, so the command is refused. The fixtures in `FreighterPlannerTests`, `InterSystemRouteTests`, `MoveGoodsTests` and `OfficersAndSpanTests` now call `AutonomousTradeTests.GiveWarpPower`, as c07cd5ed5 did for its own tests. `OwnedPair_LoadsTheHold_AndLeavesTheLedgerAlone` now expects the warp to the buyer's body, not the finished buy, in the queue.

### GeoSurvey_EmptyChair_NotAtBody_IsRejected is accepted (fixed)

2026-12-23, job tests-luna-check-1223. A stale test: since 0afcb47c6, an empty-chair ship away from the body plots the trip and then the survey (`CommandTranslator.PlotGeoSurvey`), on purpose. The test is now `GeoSurvey_EmptyChair_NotAtBody_PlotsTheTripThenTheSurvey`: accepted, no goal, the move first and the `GeoSurveyOrder` last.

### PassengerQuarters_LoadColonistsAtEarth_AndDropThemOnLuna is refused by the drop-pod orbit rule (fixed)

2026-12-23, job tests-luna-check-1223. A stale test setup. It moved the ship's `PositionDB` to Luna but left its Earth `OrbitDB`, and since c6f8ef3e1 `SurfaceLaunch.LegOf` reads an orbiting ship's radius from its orbit (6,678 km "over Luna": 2591 m/s). The test now gives the ship an `OrbitDB.FromPosition` round Luna.

### BayDoorsDesignerTests.TheFreighter_HullRoundItsBays_IsNoWiderThanThePlan (fixed)

2026-12-23, job tests-luna-check-1223. Bisected to 031b2d297 (Passenger Quarters rebalance), a data change. The Freighter came out 0.24 m deeper, so its hold box's top now fits under the hull's top, and `ShipSceneBuilder.BoxWidths` adds its top-corner widening (up to `BoxTopWiden`, x1.1) on top of the upright sides' x1.10: 10.48 m against 8.66 m. The layout code did not change. The test bound is now an eighth for the sides times `BoxTopWiden`. See the open note on the jump at that threshold.

### EarthToMars_CapturesWithin450Days_AcrossThreeSaves (fixed)

2026-12-23, job tests-luna-check-1223. Two stale test points. `StartEarlyTech` took the only ship in the game with `Single()`, which throws now that Luna Concord's Prospector also starts in Early Tech (09f905d75); it now picks the player's ship. The day loop also failed on `action == null` when the transfer finished and left the queue in the arrival step, before its own arrival check; a ship captured at Mars now ends the loop there. The arrival itself is right: all three save points, captured at Mars, periapsis and fuel within the test's bounds.

### Economy goal leaves a given-up building's bids on the market (fixed)

2026-12-23, job tests-luna-check-1223. Seen in lunaAttempt3.sav. Luna gave up its Power & Propulsion Lab on 2050-05-15, but `EconomyPlanner.Release` only put back the stock rules' market minimums. The bid rows `Bid` had set (`SetMarketPolicyCommand`, Min = Max) stayed, so at 2051-01-11 Luna still bid for 5,000 copper at 15 and 30,000 Concrete at 2.64 (154,200 cr) with 162,146 cr left. The build intent now records each bid row it set (`RaisedBid`, with the row before). `Release` clears or restores those rows, and it carries on over later passes (`Releasing`) when the 5-command budget runs out, even while Survive holds or the money is short. Test: `FactionAiTests.AGivenUpBuilding_WithdrawsTheBidsItRaised`. A save made before the fix keeps its stale rows; they can be cleared by hand in the colony's market window.

### Burn now runs out of memory when zoomed in on a ship

2026-12-18, ui-work. `OrbitOrderIcon.Draw` (Pulsar4X.Client/Rendering/Icons/OrbitOrderIcon.cs) built a Bresenham point list for the SOI and target-body circles at their screen radius. After a zoom-and-pin on a ship, that radius is millions of pixels, and opening Change Orbit (Burn now) ended the process with "Out of memory.". The circles are now skipped above 20,000 px (`MaxCircleRadius`). The ellipse outline has a fixed number of segments and still draws. The same crash was reachable on DamageBranch from the entity card's zoom icon.

### Nav Control "+Apsis" moves the time back

2026-12-17, UI slice 4: both "+Apsis" buttons in `NavWindow` now move the burn date forward half a period (they subtracted it); "Availible" typo fixed.

### Ground strikes ignore the air

2026-12-16, job impact-trajectory. Kinetic ground strikes now come down through the air: `GroundStrike.Strike` runs each kinetic round through `ThroughTheAir` (`AtmosphericEntry` with the round's PartMat), so the damage takes the slowed, ablated round, or an air burst at its height. Airless bodies are unchanged (plans/colony-impact.md §4.3).

### Damage results do not report lost tank contents

2026-12-15. Contract 1.6.0 `DamageResult.ContentsLost`, filled by SandSim 0.9.0 and the DamageSim3D wrapper 0.6.0, applied by the limiting share to ships' stores (`DamageResultApplier.TakeContentsLost`; docs/plans/damagesim3d-full-integration.md §9.3). Colonies still lose contents only with a destroyed store.

### Colonies list warehouse stock

2026-10-03. A blueprint colony with a logistics office is assigned `GoalType.OfferStock` after its cargo is loaded. `OfferStockPlan` adds a Min 0 policy row for each warehouse pile that has none, largest first, up to office capacity, then `RunMarket` posts the sell. Luna Concord lists iron, titanium, silicon, and methalox. New rows ask and bid 0. `OfferStockTests`, `EarthStartTests`, and `LunaConcordTests.PlacedColony_ListsItsWarehouse` pass.

### Sol start: the first mining hour kills the clock

2026-10-03. A mine rate for a mineral the body does not have is omitted in `MiningHelper.CalculateActualMiningRates`, and `MineResourcesProcessor.MineResources` skips a rate whose deposit is missing. `TimeStopDiagnosticTests.SolStart_FirstHour_MiningDoesNotKillTheClock` passes.

### Master pulse keeps a jump interrupt forever

2026-10-17. `ProcessNextInterupt` removes the datetime key it just ran. A later key stays. `AgentWakeTests.JumpKey_IsGoneAfterThePulse_AndTheNextStepMovesOn` passes. Live jumps stay on `ShipJumpAction`.

### Geo survey: finishing a site can hang the subpulse

2026-10-17. `FleetSurvey_MarsAndMoons_ShipsSurvey_TankerMovesToParent` runs to 30 hours and Mars is complete. `FleetGravSurvey_OnSite_CompletesAssignedAnomalies` includes the outer anomaly and returns. A second pass still due at the current instant throws and names the processor. A ship parked on a `MoveTypes.None` site can plot the next warp.

### Escrow of a moving load does not finish

2026-11-08. Escrow reserves units only. Delivery frees that volume once and subtracts the mass of the units that left. A sub-unit remainder no longer sticks in escrow. Passenger load and unload do not index a colony passenger store.

### Only the first mine gets a Space-Crete input job

2026-12-07. Four mines each needing 10,000 Space-Crete got one 10,000 feeder: `IndustryTools.InputShortfalls` counted the first feeder's output as supply for every later mine. It now takes what the colony's other queued jobs still need (`RemainingResourceDemand`, idle stock orders and refits left out) off the stock first, then off the queued output, so the feeders together cover all four. The missing-inputs view shares the numbers. `IndustryChainingTests.FourFactoryJobs_AreFedForAllFour` passes.

### Launcher ordnance combo shows one name and blanks

2026-12-07. Found during backlog 32. `ComponentDesignDisplay.GuiHintOrdnanceSelection` filled its names and designs in a `foreach` that never advanced the index, so every missile design wrote row 0 and the rest stayed null; picking a blank row dereferenced null. The rows now come from `OrdnanceSelectionList.Build` (Client.Host, no ImGui), one per design in order. `OrdnanceSelectionListTests` passes.

### Warp Tech ships two component designs whose templates are not loaded

2026-12-07. Data fix (Tweaker). `default-design-missle-sensors` and `default-design-prox-frag-5kg` in `scenarios/warp-tech-start/designs/componentDesigns.json` named `missle-electronics-suite` and `missle-payload`; they now name `missile-electronics-suite` and `missile-payload` (design ids unchanged). The basemod ordnance templates named attribute classes that had moved: `Pulsar4X.Atb.*` is now `Pulsar4X.Weapons.*` (three payload kinds, `ElectronicsSuite`), and `ordnance-cargo-hold` used `VolumeStorageAtb` and `StorageTransferRateAtbDB`, now `Pulsar4X.Storage.CargoStorageAtb` and `CargoTransferAtb` (same argument shapes). `missile-payload`'s `Submunition Type` default was `0`, an int where the ordnance list holds a design id, so creating any payload design threw; it is now `''`. All five Warp Tech missile and ordnance designs now load, and `PrefabFacilitiesTests.EveryTemplate_OpensInTheDesigner_WithGoodsStillLocked` no longer skips the three ordnance templates. Still open, not done here: `ModDataReferences.FindMissing` checks TemplateId only for listed designs (engine; it could now cover every design); `missile-electronics-suite` costs `gallicite` and `ordnance-cargo-hold` costs `duranium` and `mercassium`, which are not loaded, so those parts cost no material (a cost choice); `OrdnanceSubmunitionsPayload` takes a `Guid`, but design ids are strings, so payload type 2 cannot build.

### Fleet window reads CanJump as "can warp"

2026-12-07. The Trip panel's Warp mode now reads the previewed ship's `WarpAbilityView` (`FleetWindow.DisplayTrip`), not `CanJump`, so a warp ship with no jump drive keeps Warp. The Jump goal row and the uncaptained ship's Jump action are now greyed, not hidden, when `CanJump` is false, with the tooltip from `JumpDriveGate.Refusal`. `JumpDriveUiTests` passes.

### Jump refusal reasons are not on the snapshot (for Progex)

2026-12-07. The new Api fields are wired (`uxie/jump-tooltips-20261207`). `JumpDriveGate.Refusal(ShipSnapshot)` greys Jump from `JumpRefusal` with the server's `JumpRefusalText` (no drive, hull too heavy, store too small); StillCharging is not a refusal, and `JumpDriveGate.Note` gives the charging line as a hover tooltip and in the Jump panel. The fleet row greys from `AnyShipCanJump`, naming the first ship's reason. The Jump panel lists the ship's `JumpDriveView` (`JumpDriveSnapshotStats.ForShip`: max hull mass or "no limit", energy per tonne, energy for this jump). `JumpDriveUiTests` passes.

### DamagePhysicsLoopTimingTests cannot find the Freighter blueprint

2026-12-12. Seen while running the new `Pulsar4X.Tests.Damage.` tests with a filter that also matched this fixture (branch `damage/core-contract-simple`). `DamagePhysicsLoopTimingTests.OneTimeSetUp` (`Pulsar4X.Tests/DamagePhysicsLoopTimingTests.cs`, line 47) fails "expected Freighter blueprint in basemod", so `LaserHit_Freighter_RecordsPhysicsLoopTime` and `ParticleHit_Freighter_RecordsPhysicsLoopTime` fail before they start. Not caused by the damage contract work; not looked into.

Done 2026-12-12 (branch `damage/ui-settings-cleanup`): the test and the `DamageVeryComplex` sim it timed were removed, so there is nothing left to fix.

### Ships on an OrbitDB jump along their orbit every 5 minutes

2026-12-12, `damage/combat-orbit-tick` (ADA-137). Ships in combat get the `OrbitUpdateCombatDB` marker and move along their plain `OrbitDB` every second; `CombatOrbitTickTests`. See [damage-intercept-math-notes.md](plans/damage-intercept-math-notes.md).

### DesignerSliderTemplateTests: Bay Capacity is log scale but not listed

2026-12-13. Fixed with the warhead split: the lists name the six `missile-warhead-*` templates' log sliders (and the suite's Proximity Standoff); the three slider-list tests pass.

### Entities that gain a sensor after the start never scan

2026-12-14, `sensor-rework`. Fixed: `SensorTools.SetInstances` and `SensorAbilityDB.OnSetToEntity` (a jump to another system) queue a scan through `SensorScan.QueueScan` unless one is queued, and `SensorScan` re-queues only when none is. Missiles still do not scan (missile plan). `SensorScanKickOffTests`.

### Camera follow of a Spaceport shuttle may chase its own far end

2026-12-23, job playtest-batch-1223. Fixed: while the camera follows (or lingers at) one of a ship's shuttles (`TrafficFollowController.FollowsShuttlesOf`), the map sets `ShipIcon.ShuttlesFollowed` and that ship draws its shuttles with no `ScreenFrame`, so their far ends are not drawn in to the screen's edge. Other ships, and the ship when not followed, clamp as before. `TrafficFollowTests.FollowsShuttlesOf_*`, `AFollowedShipsVisitors_FlyToThePlanet_NotTheScreenEdge`. Not seen in the GUI.

### A ship's shuttles copy its whole 3D model mesh every frame

2026-12-23, job playtest-batch-1223. Fixed: `ShipIcon.Shuttles` builds only the shuttles' small mesh, and `ShipModelRenderer.Build(..., with:)` draws it with the cached model, sorting both meshes' triangles together as one, so the picture is unchanged. `CargoShuttleTests.ShuttlesDrawnBesideTheModel_GiveTheSameTrianglesAsOneMergedMesh`. Not measured in the GUI.

### The "ship" tutorial step says the captain is ashore in starts where she has one

2026-12-23, job playtest-batch-1223. Fixed: `TutorialStep.CaptainedBody`; the "ship" step posts it when the tutorial ship already has a captain (Warp Tech): the Colony Head says her captain is aboard and passes on the captain's word. Early Tech's Starship I keeps the "still ashore" text. `OfficerCommsTests.Tutorial_ShipStep_SaysTheCaptainIsAboard_InAStartWhereTheShipHasOne`.

### Zoomed onto a colony, drop pods are no longer drawn at the pad

2026-12-23, job colony-ground-patch-1223; ferries fixed in stitched-shuttle-flight-1223. Fixed in ui-tooltips-moveto-pods-1223: when the camera is pinned to the drop's colony, `PlanetaryTraffic.DropPodVisibility` has no upper limit, and past `HandOverBodyRadiusPx` (`DropPodPadShare`, whole at `MaxBodyRadiusPx`) `PlanetaryTrafficLayer` draws each pod's descent shrunk about the colony's pad (`DropPodDescent.OnPad`; the ferries' pad, `ColonyGroundPatchCache.PadOf`): the chute opens (or the burn lights) about 300 m up and the pods land within 12 m of the pad, at least their true 2.6 m size. Not pinned, or at planet scale, nothing changes. `DropPodOnPadTests`. Not seen in the GUI.

### Thirteen power and early-tech tests already fail at DevBranch 43fd91e9e (fixed)

2026-12-23, job tests-and-notes-sweep-1223. All stale tests, no regression. Early Tech colonies and ships (`EveryScenarioColony_StartsFullyPowered_WithAFuelRunway`, `EveryScenarioColony_StartsWithAFullBank_OfTwoToSixHours`, the four `EarlyTechStartTests.NewGameWithEarlyMod_*`, `NewtonianOnlyShip_*`, `StartingShip_*`): Luna Concord and its Lunar Prospector came back on purpose in c5c0a5d9c, so the tests count five colonies (four on Earth, Luna Concord on Luna) and pick the player's ship by owner (`bda35ae06`). The same `.Single()` ship pick also broke the setups of `LowThrustSpiralTests`, `NewtonianTransferTests`, `PredictedTrajectoryTests` and `SoiCaptureTests` (64 tests), fixed the same way (`30c8d761d`). Warp Tech Luna Concord's bank now lasts 6.9 h (Luna's colony cost is 2 since acaf84bab gave moons their planet's sun distance), so its cap is 8 h. `ColonyPowerTests.LifeSupport_HostilityIsCappedAtMaxColonyCost`: Luna's raw cost is 2 for the same reason; the test uses Venus. `WarpTechPowerSizingTests.EverythingWorking_IsCovered_WithASensibleMargin`: 9,612 kW, raised by the 50 kW Thermal Scanner (9b4f0d0de); the range is 9,200 to 9,700.

### OrbitDB.FromPosition loses the latitude (fixed)

2026-12-23, job tests-and-notes-sweep-1223, `cdd5ff64c`. A position off the XY plane now gets the least inclined prograde circular orbit through it (inclination = |latitude|, the object at the orbit's highest or lowest point); a position on the plane gets the same equatorial orbit as before. The entity overload calls the position one. `OrbitFromPositionTests`. The note's `MoveMath.GetAbsoluteFutureVelocity` remark is unchanged.

### A sensor scan's new contact never reaches the client mid-game (fixed)

2026-12-23, job tests-and-notes-sweep-1223, `23a5a2e46`. `SensorScan` now calls `EntityManager.PublishContactChange` where it adds a contact (only when the entity was not already visible to the faction) and where it drops one (only when nothing else still shows it, such as a body seen by default or a position grant, since the client removes the entity on `EntityHidden`). `SensorContactPushTests`.

### The pause-reason click centres the camera without clearing its pin (fixed)

2026-12-23, job tests-and-notes-sweep-1223, `bccb2ace3`. `TimeControl.PauseReasonClicked` now zooms to and pins the entity by `MapZoomTo.ZoomAndPin`, as the entity list does (covered by `EntityListZoomTests`; no test of its own, the window is not built in tests).

### AddRemoveCargoByMass multiplies by the unit mass (fixed)

2026-12-23, job tests-and-notes-sweep-1223, `52f95d1c9`. Units are now mass / MassPerUnit, and a massless good (electricity) is not moved. Every good the game moves by mass today (fuels, start cargo, Flashpoint and Orbital Strike ammunition) is 1 kg a unit, so no amounts change and no fuel or cargo test changed. `CargoByMassTests`.

### Two warp-tech component designs are both named "Crew Bunk" (fixed)

2026-12-22, job ship-designer-1222b, `43b10da2f`: renamed to "Crew Bunk 1" and "Crew Bunk 7" (ids unchanged), matching "Crew Quarters 10"/"Crew Quarters 25" (`CrewBerthTests.WarpTechCrewBunks_NameTheirBerths`). Moved here by 2026-12-23, job tests-and-notes-sweep-1223.

### Designer docking zones still assume an 8 m visiting ferry (fixed)

2026-12-23, job tests-and-notes-sweep-1223, `04cbe7dea`. `ShuttleClearance.DefaultVisitorLengthM` is now `CargoShuttle.VisitorLengthM` (the 14 m `SpaceportShuttle.LengthM`). No stock design without its own shuttlebay gets a blocked part at 14 m (Warp Tech, Early Tech and Orbital Strike QA checked; the Expanse warships size their zones from their own bays). `ShuttleClearanceTests`.

## Open

### Four Early Tech tests fail since Luna Concord came back to Early Tech

2026-12-23, seen in the DevBranch merge into ada-industry-progression-1222. They fail after the merge, not before it on the industry branch. All four come from DevBranch's Early Tech changes, not the water sector. They were not run on DevBranch itself. `ScenarioSelectionTests.LoadModStore_ExplicitEarlyTech_HasOnlyTheEarthHqAndTwoShipDesigns` and `ScenarioWizardTests.ExplicitEarlyTech_HasOneEarthHqAndTwoShipDesigns` count 5 colonies, expected 4 (Luna Concord is the fifth). `CrewBerthTests.EveryStockDesign_SleepsItsCrew_IncludingTheNpcFactions(EarlyTech)`: Lunar Prospector crew 3 in 2 bunks. `PrefabAuditTests.ThePrefabPowerGenerator_IsAPrefab_AvailableInEarlyTech_AndPowersABareLunaColony`: the panels' Output_kW is 0, likely the bare Luna site starting in its lunar night since colony day and night (`ColonySunlight`).

### A doom asteroid has no owner faction, so the projector calls it Hostile

2026-12-23, job ui-tooltips-moveto-pods-1223. `AsteroidFactory.CreateDoomAsteroid` and `DoomSplit` make the rock and its pieces with `Entity.Create()` after the system's bodies were set to `Game.NeutralFactionId`, so their owner is 0 and `GameProjector.RelationOf` reports them Hostile to the player. Move To left them out (`Relation != Hostile`); we now let doom bodies into FleetWindow's order candidates on the client (`MoveToDoomAsteroidTests`). Other client code that treats Hostile as an enemy (map colours, contact lists) may still show the rock as one. Setting the owner to `NeutralFactionId` in the engine is the likely fix; it is outside the client and touches GameEngine/DoomAsteroid, so we left it.

### Client.Host still passes runtime text to ImGui format calls

2026-12-23, job ui-tooltips-moveto-pods-1223. ImGui's Text, TextWrapped, TextDisabled, TextColored, BulletText and SetTooltip read their text as a printf format, so a '%' in it prints garbage. In `Pulsar4X.Client/Interface` and `Rendering` every such call now gets a plain literal or goes through `PlainText` / `ImGui.TextUnformatted` (`PlainTextTests` guards it). In `Pulsar4X.Client.Host` only the designer's description tooltips were changed (`ComponentDesignDisplay.Title`, the attribute, fuel and property descriptions, `ComponentsWindow`'s descriptions). About 600 calls there (DevTools, the ship, missile and layout designers) still pass runtime text; a ship or design name with '%' would show wrong. The same mechanical change and guard would cover them.

### Manoeuvre burns do not count for sensors or the hit replay

2026-12-20, job zoomed-shuttles-plumes. `EngineThrottle.Of` reads only NewtonMoveDB and low-thrust spirals. A player manoeuvre (SoiTransferAction, CirculariseAction, ChangeOrbitalAltitudeAction, MatchOrbitAction, NewtonSimpleAction) burns on NewtonSimpleMoveDB, so `SensorTools.DriveLoad` shows the ship dark in the plume band during the burn, and `DamageService`/`DamageSim3DTestHit` draw no plume in a hit replay. The map plume now uses `EngineThrottle.Burning(NewtonSimpleMoveDB, now)` through `NewtonSimpleMoveView`. Adding that to `Of` is one line, but it changes sensor detection, so it waits for a decision.

### DamageSim3D does not hit a small outer part's solids

2026-12-20, job mount-roll-thirds-1220. A throwaway test fired a 0.5 kg slug at 15 km/s at the Surveyor's passive sensor: from straight above with the sensor mounted dorsal (its solids' axis +Z), the same scene with that axis laid flat, and the sensor at its usual bow mount hit from the fore and from above. DamageSim3D completed every time with no NaN, but never damaged the sensor; the slug went on into the hull (crew quarters). With the sensor's `Solid` set to null (its box only) the same hit destroyed it. So the plugin seems to miss small outer solids whatever their axis. Not changed here; a question for the DamageSim3D repo. Do not hand-edit `lib/DamageSim3D`.

### ComponentShapeTests.ZoneMassesMatchResourceCostForEveryTemplate fails at DevBranch 1052075c3

2026-12-20, job mount-roll-thirds-1220. "prefab-power shape leaves resources unclaimed: silicon". It fails on the branch point as well, so it is not this job's. Not changed.

### A thin missile skin hardly slows a fragment in DamageSim3D

2026-12-17, job fixes-1217. `MissileDamageBodyTests.DamageSim3D_ResolvesAHitOnAMissile_AndASkinStopsALightFragment` fired 10 g at 1 km/s on the Dart's nose and expected 5 mm of steel skin to stop it. With the vendored DamageSim3D, 5 mm barely changes the damage behind it (even a 1 g fragment goes through almost unslowed); 15 mm still lets it through and 20 mm stops it. The scene's bow plate is in place (x = hull end, outward normal +X) and the cell hint makes no difference. The test now uses 20 mm. Whether a few mm of plate on a small body should do more is a question for the DamageSim3D repo; do not hand-edit `lib/DamageSim3D`.

### A brake-None ground attack missile with fuel to spare spends it slowing down

2026-12-17, job strike-3. `GroundAttackGuidance.Plan` takes the smallest burn onto the colony that holds now. With the QA missile's new 80 kg (6.5 km/s), there is one from the frigate's starting place: a retro burn of about 3 km/s. So a missile whose suite says brake `None` (keep its speed, kinetic) comes in at 3.9 km/s, not 6.6. `TheBrake_IsTheDesignsChoice_CasingSafeOrNone` gives its None missile 40 kg to keep the old coast plan. A `None` design should probably prefer a later coast plan over a big retro burn now (`PlanFor` / `PlanLater`). Ask Jon before changing it.

### Phobos transfer completes when the departure burn finishes

2026-11-04. Orders-window plan slice 7d. A Phobos move now queues two `NewtonThrustAction` burns named `Transfer window` (depart, then arrive). When the departure succeeds, the ship agent drops the still-queued arrival and replans (`AgentProcessor.cs`, ship Active path, around line 312). A later wake with an empty queue sets the goal `Completed` (line 344) without checking that the ship has arrived. `MoveToPlanner.PlanActions` (around line 85) also returns done when every action still on the goal has succeeded, and that check does not look at the orbit. `ApplyPlanMessage` leaves the `Transfer to …` text when done carries an empty message. The old one-action circularise hid this. Do not weaken `AssertArrivedMatchingPhobos`, and do not put circularise back. Failing tests: the Phobos cases of `WarpOrder_EarthToPhobos_ArrivesOnTimeInPlaceWithWellFormedOrbit` (prograde, eccentric, retrograde), `LeftoverCircularAtMarsRetrograde`, the fueled one-day tick, and `MoveToPlan_HyperbolicAroundMarsNearPhobos_MatchesPhobosOrbit`. The Mars cases of that warp test still pass. The empty-tank long tick passes: the goal fails and the ship stays bound to Mars. Fix only when asked.

### A processor fault stops the clock quietly — the dialog is in, the crash save is not

2026-10-03. The silent half is done. `MasterTimePulse.AdvanceOneStep` catches one step, `Debugger.Break()` when a debugger is attached, and stores `LastFault` (exception text, `CurrentProcess`, system, both clocks). `NotifyWhenStopped` records a fault that escapes the task instead of dropping `t.Exception`. The client gets `GameEventType.SimulationFaulted` and shows a modal. `TimeStopDiagnosticTests.ProcessorFault_stops_the_clock_and_keeps_the_report` passes. No save is written.

The crash-save half is still unbuilt. Do not build it until asked. Two files: a `Game.Save` of the live game plus the fault text (a replay dump — the step may already be torn), and a resume file taken after `GameGlobalDateTime` is assigned, every few minutes. The half-finished step is discarded. Offer the checkpoint from the dialog. If it dies on the next unpause, say so. A data bug already in the checkpoint throws again. If `EnableMultiThreading` is on, checkpoint before the parallel pass. `DiscordCrashLogger` is not this path.

### Quickstart failure leaves a blank window

`MainMenuItems` sets `IsActive = false` after `NewGameMenu.QuickstartGame()` whether or not a game was created (`Pulsar4X.Client/Interface/Menus/MainMenuItems.cs`). `QuickstartGame` returns immediately when `GameLifecycle.Quickstart()` returns null, and does not turn the menu back on (`NewGameMenu.cs`). `Quickstart` catches failures and returns null (`Pulsar4X.Client.Host/GameLifecycle.cs`). The result is a blank viewport and no Escape menu.

### Price finding is a later economy session

2026-10-10. `OfferStockPlan` posts a new row at ask 0 and bid 0 because cargo has no catalog price. Strata Survey, Lode Mining, and Ceres Depot need non-zero prices so charts, fuel, and ore actually move cash. Do not build price finding in the faction-goal pass. What a chart, a unit of ore, and a unit of fuel are worth, and how a bid moves, belongs in an economy session. [design/colony-administrator.md](design/colony-administrator.md) already holds the bid notes. Do not implement them from this inbox item.

Interim for the Ceres trade test only. Methalox already has `WealthCost` 3 on the processed-material blueprint. Use that as the depot's fuel ask. Ore and survey charts have no catalog number, so their starting rows use fixed non-zero ask and bid, with the bid below the ask. Leave `OfferStockPlan`'s default of 0 in place. Luna Concord and Earth keep listing at 0 until that session.

### A single-ship faction cannot post its own buy or sell orders

2026-10-10. Strata Survey and Lode Mining have a ship and no colony. A market order is stored on the colony that owns the logistics office. `EngineGameServer.SubmitCommand` rejects a command against an entity the faction does not own. `BuyIntelCommand` is the exception, and it buys a chart the owner already listed. A friendly ship can fill an existing listing with `MarketExchangeAction` when `FactionStanceRules.CanTrade` is true and the ship is in cargo-transfer range. It cannot add a bid or an ask. `MarketView.CanEdit` is true only for the owner. Do not build a visitor order book unless asked.

### Warehouse sector filter has no industry type to read

2026-12-06. Backlog 33. The warehouse filter (`WarehouseSectors.Producers`, `Pulsar4X.Client/Interface/Displays/WarehouseSectors.cs`) finds a good's producing sector from which of the faction's production lines accept it (`IndustryView` constructibles), because no Api view carries `IndustryTypeID`. That works for refinery, farm, factory and shipyard. The factory split into ship components and colony facilities goes by mount type, not by component- or installation-construction, because those do not follow the mount in basemod (cargo holds and crew quarters are installation-construction; passive sensors are component-construction and planet-mountable). A good no faction line accepts yet (not researched, or no such facility) shows under "No producer", and a mineral that is only a market choice has no ItemKind and lands there too. An `IndustryTypeId` on `ConstructibleItemView` and `StockRuleView` (GameProjector) would remove the guesswork. Test: `WarehouseSectorTests`.

### Head card chatter has no head-specific stream (for Progex)

2026-12-06. Backlog 29. Clicking a seated administrator, industry head, or market head portrait opens `HeadCardWindow`: `DisplayHelpers.PersonCard` (the commander window's right pane), then a Chatter section built by `HeadCardUi.Chatter` from what the Api already has. The market head shows Price intel (`IGameClient.GetPriceIntel`, sharing `PriceIntelDisplay.Cache`) and the colony's `MarketTradesSummary` / `MarketTradeSettled` log entries. The industry head shows the colony's `ProductionCompleted` entries. The administrator has none ("Nothing to report yet."). These are colony events matched by `LogEvent.EntityId` and event-type name, not things the head said. Missing hooks: (1) a log event or view field naming the acting head (a commander id on `LogEvent`, or per-seat entries) for auto-pricing and surplus sales, which today emit nothing of their own; (2) industry-head stock-order decisions (what it queued and why); (3) a pushed Price intel result, or a change signal, so the card does not need the manual Refresh on the Market tab to update; (4) anything for the city-hall chair once it does colony work. Test: `HeadCardUiTests`.

### EarlyTech Earth cannot build its first mines: Regolith and Silicon loops

2026-12-07. Playthrough `earlytech-crust-extend.json`, seed 12345678, 878 days. The 4 Space-Crete feeders (100 batches each) are stuck from 2050-01-04 to the end on "Regolith short 7000 (have 0)", so the 4 mines are stuck too. This is a design and data issue, not a chaining bug:
- **No Regolith source.** Regolith is a raw mineral (`basemod/TemplateFiles/minerals.json`, `regolith`). No recipe makes it, the EarlyTech Earth start has none (`scenarios/early-tech/colonies.json`, Cargo), and no bloc buys or sells it. Only a Regolith Mine (`dedicated-mine`, 10,000 Space-Crete at the default area) or a RoboMiner (`automine`, not in the EarlyTech design list) can produce it. Earth's crust does have a deposit (`randomHW`).
- **The chaining is correct.** `IndustryTools.AutoAddSubJobs` stops at a raw input (`shortfall.Builder` is null for a `Mineral`), so a Space-Crete feeder gets no Regolith job. Space-Crete is `regolith 70, silicon 10, aluminium 10, iron 5, water 5` → 100 per batch, so 100 batches need 7,000 Regolith. The quantities match.
- **Silicon is a second loop.** Start silicon is 5,000. One mine needs 5,000 silicon plus 1,000 more for its 10,000 Space-Crete, so even one mine is 1,000 short. Silicon comes only from the Silicon Mine, and no bloc sells it. All four mines with their feeders need 24,000. Graphite is also short: 5,000 in stock against 2,500 per mine plus 200 for the battery, and nobody sells it.
- **Snapshot "have 0".** The Space-Crete feeders show Silicon "have 0" while stock is 5,000, because the mines they feed claim the stock first (`InputShortfalls` nets out other jobs). The numbers are right, but the feeders are effectively starved by the jobs they serve.
- **Stainless held for stuck jobs.** The market now holds 20,000 stainless (4 × 5,000) for the four mines for the whole run, even though they can never start.

Options (none applied, and the numbers below are balance changes that Tweaker should review):
1. Starting data. Add Regolith (≥ 7,000) and more Silicon (≥ 6,000 per mine) to the EarlyTech Earth cargo, or add some Space-Crete (10,000 per mine).
2. Add the Prefab RoboMiner (`automine`) to the EarlyTech design list, so Regolith can be mined without Space-Crete.
3. A bloc that sells Regolith, Silicon, Graphite and/or Space-Crete on Earth.
4. Give the start a placed Regolith Mine, the way it already places the start iron, aluminium and copper mines (`colonies.json`, Installations).
5. Do not hold market stock for jobs blocked on a raw input that has no source. Also, the missing-inputs view could flag "no source" for a raw input that nothing on the colony mines or the market lists.

2026-12-09 update: the Regolith loop is partly addressed. The Regolith Mine is retired, and in a new game the start iron, aluminium and copper mines bring up regolith at 0.25 as a by-product (`docs/plans/regolith-byproduct.md`, As built); saves made before that do not. The Silicon and Graphite loops are unchanged, so this item stays open.

2026-12-19 update: Space-Crete is now Concrete (id `space-crete` kept), 95 regolith + 5 water per 100 at the refinery, no silicon, aluminium or iron. A mine's 10,000 Concrete now needs 9,500 regolith and 500 water and no silicon, so one Silicon Mine needs only its own 5,000 silicon (the start stock exactly), not 6,000; four still need 20,000. Graphite is unchanged. Not checked in a playthrough, so this item stays open.


### Off-Earth water industry is a later step

2026-12-06. Item 34 gave habitable ocean worlds (Earth) free water: `ColonyNeeds.LocalWaterDays`, 10 t a day up to 30 t (a water Make rule does not raise that cap). Every other colony still gets water only from an Ice Mine (a `dedicated-mine` costing 10 t of Space-Crete at 1 km²) or the market. Off Earth that loop is still closed: a new colony cannot build its first Ice Mine without Space-Crete, which needs water. Ideas for that session, not to be built from this note: an Ice Mine variant (or a small prefab ice harvester) that needs no Space-Crete; an ice melter on comets and icy moons (the `Ocean` flag) fed by regolith or ice ore; water as a hauled good from Earth, priced from `ExtractionEnergy`; and dropping water from the Space-Crete recipe off Earth. Keep free water to self-supplied ocean worlds.

### Tachi layout: autocannon fore arcs blocked by the keel railgun

2026-12-12. Found on `damage/ordnance-rack-volumes`. `ExpanseCombatScenarioTests.EveryWarshipDesign_HasACleanLayoutWeaponsFireControlSensorsFuelAndPower` fails on the Tachi with "Light Autocannon #1/#2: Fore clear arc is blocked by Keel Railgun".
- All three guns are fore-only with a 180° arc (`kinetics.json` Shape).
- The Tachi used to pass only because the ordnance magazine claimed 20,000 m^3, which made a huge hull.
- At its real volume (about 3,000 m^3) the solver cannot place the three side by side. It needs about 13,000 m^3 of hull.
- This is a design or solver choice. See open question 1 in [damage-ordnance-rack-volumes-notes.md](plans/damage-ordnance-rack-volumes-notes.md).

### Tachi layout fixed: autocannons may mount on Port and Starboard

2026-12-12. Jon chose this fix for the note above. `autocannon` `Placement.Faces` in `kinetics.json` is now `Fore, Port, Starboard`. The symmetric solver pairs the Tachi's two light autocannons onto the port and starboard shoulders, leaving the keel railgun on the fore face. Ships with an even autocannon count now carry them on the sides.

### Gunship fore sensor floats above the stepped nose

2026-12-12. Seen on `damage/solar-autorotate`. In the Warp Tech start, the Sanctum Adroit Gunship's Passive Sensor S50 is placed at (28.54, 2.72). The hull under it is at Y 2.05, so it floats about 0.6 m clear. `AutoLayoutSolver.Settle` stops a surface slot when its own clear arc would cross the hull, and on a stepped nose the 60° sensor arc meets the step's 45° slope before the sensor reaches the armour. The validator does not flag it because the bounding-box face (Fore) is allowed. Not fixed; see open questions 2 and 3 in [damage-solar-autorotate-notes.md](plans/damage-solar-autorotate-notes.md).

### NewtonMoveIcon ellipse drift

2026-12-12. Seen on `damage/combat-map-fixes`. `NewtonMoveIcon.CreateEllipsePoints` (also `NewtonSimpleIcon` and `KeIcon`) builds the ellipse with an incremental rotation recurrence. At e ≈ 0.8 the points drift about 2 % off the true radius (a missile at Ceres under thrust, `CombatMapFixesTests.MissileTrajectory_…` measured 2.0 %). It is visually minor. Not fixed; the test allows 10 % for ellipses. `CreatePrimitiveShapes` has exact ellipse builders that could replace it. (2026-12-12, `damage/missile-misses`: the ellipse now takes its longitude of periapsis from `GetLongditudeOfPeriapsis`, so a retrograde ellipse is no longer drawn rotated; the drift itself is unchanged.)

### A game with an open fire control cannot be saved

2026-12-12. Seen on `damage/combat-orbit-tick`. `Game.Save` then `Game.Load` of the Sol Flashpoint fight throws `JsonSerializationException: Unable to find a constructor to use for type Pulsar4X.Weapons.GenericFiringWeaponsDB`. `GenericFiringWeaponsDB` has only an internal constructor that takes component instances, no `[JsonConstructor]`, and its `Clone` throws. Any game where a ship has opened fire cannot be loaded. Not fixed; `CombatOrbitTickTests.CombatMarker_SavesAndLoads_…` saves a game at peace for that reason.

### Four focused tests already fail at 286ec320c

2026-12-13. Seen on `DamageBranch` during the missile-launcher rework; each fails the same way at 286ec320c (checked in a clean worktree). (`DesignerSliderTemplateTests.LogScale_IsOnExactlyTheListedDecimalSliders` passes since the warhead split.) `ExpanseCombatScenarioTests.EveryWarshipDesign_HasACleanLayout…` and `DesignerSymmetryWeaponsTests.McrnWarships_LayOutSymmetrically…`: clear-arc errors (Leonidas lasers blocked by the PD mount, Donnager PD mount #3 by the Mk-7 railguns, Pella mass driver by the PD mount). `ExpanseCombatScenarioTests.AFewMinutesOfCombat…`: no MIRV bus releases its darts in the 120 s fight (point defence kills them first). Not fixed.

### Flashpoint Dart flies contact-fuzed since the fuze moved to the electronics suite

2026-12-13. The missile fuze (Trigger Type, Proximity Standoff) is now on `missile-electronics-suite`. `ExpanseFlashpointStart.CreateOrdnance` gives the Torpedo a "Prox Fuze" suite, but not the Dart: a 10 kg suite (0.0167 m^3) makes the Dart about 206 mm across, wider than the 200 mm Swarm Missile Rack. The Dart (and the Hydra's darts) were 50 m prox; they are now contact. To restore prox: widen the rack, or make the suite's mass follow its options (a dumbfire fuze-only suite is still 10 kg). Not tested: the Expanse scenario tests are slow and were not run.

### `GlobalUIState.SDLRendererPtr` is always zero

2026-12-13. `GlobalUIState` sets it with `SDL.CreateRenderer(window, "pulsar4x")`, but `SDL3Window` already made the window's renderer with `SDL_CreateWindowAndRenderer`, and SDL refuses a second ("Renderer already associated with window"; "pulsar4x" is not a driver name either). Anything drawn or made on it does nothing. It blanked the Hit Replay canvas, which now uses `ViewPort.Renderer` (`SandSimPluginTests.ARealSandSimReplay_DrawsItsGridOnTheCanvas_…`). `DistanceRuler` still draws its measuring line with it, so that line has never shown. Pointing the property at `ViewPort.Renderer` would make that line draw, but it is drawn mid-ImGui-frame before `RenderClear`, and its `SetRenderDrawColor(255,255,255,255)` would make every later clear white. Not fixed.

### Flank railguns block the CIWS side arcs on the Donnager and Truman

2026-12-14. Seen on `weapon-faces`. The railgun and laser templates now allow Fore, Port and Starboard (they were Fore only). The auto layout now mounts the Mk-7 (Donnager) and Mk-IV (Truman) railguns and the Hydra MIRV launchers on the flanks, where they block the Port/Starboard clear arcs of every CIWS turret. `ExpanseCombatScenarioTests.EveryWarshipDesign_HasACleanLayout…` and `DesignerSymmetryWeaponsTests.McrnWarships_LayOutSymmetrically…` already failed (see "Four focused tests already fail at 286ec320c"). The Leonidas laser and Donnager PD #3 fore-arc errors are gone, but these CIWS errors are new and the Truman, which was clean, also warns that Military Sensor Suite #2 has no mirror twin. The solver does not keep a flank weapon out of another mount's side arc. Not fixed.
### TechTreeFoundationTests: tech-compressed-air is a root

2026-12-14. `TechTreeFoundationTests.TheRoots_AreTheSevenFoundations_AndTheDeferredWeaponTechs` and `TheTree_HasNoCycle_AndEveryTechHangsUnderAFoundationOrAWeaponRoot` fail: `tech-compressed-air` (added by the launcher rework, 711c2131a) hangs under no foundation. They fail the same way on `6103cb167`, the base of `sensor-rework`, so the sensor techs did not cause it. Not fixed.

### Ceres fight one-hour step times out

2026-12-14. `CombatMapFixesTests.OneHourStep_OfTheCeresFight_RunsInSeconds_AndLeavesNoSpentMissilesOrStackedScans` hits its 10-minute timeout on `sensor-rework` at `e81db126b` (a clean worktree, before the scan kick-off fix) and with the fix. Not looked into; the scan-count part of it is covered by `SensorScanKickOffTests`.

2026-12-15. The rest of the Ceres fight is slow too, at `a8e73494e` (before the missile rework) as after it: `CombatMapFixesTests.MissileVectors_OnTheMap_…` (60 s of fight) takes 8 m 18 s (8 m 34 s after), `MissileTrajectory_OnTheMap_…` 13 m 53 s and fails, and `ExpanseMissileFlightTests` does not finish in 25 minutes. Each needs `--blame-hang-timeout` well over 5 minutes. `CombatOrbitTickTests.ShipsInCombat_MoveAlongTheirOrbitEverySecond` hits its 10-minute timeout, and `ExpanseCombatScenarioTests.AFewMinutesOfCombat_FiresEveryWeaponType_…` passes 15 minutes with no result, on both.

2026-12-18, job combatstall-1217, at `5247f8d27`. No stall now: one 1 h step of the Flashpoint fight (`Pulsar4x.Scenario.ExpanseFlashpoint`, seed 12345) ends in about 55–62 s in a Debug build, single thread or the client's threading, with or without a client subscribed (about 5 s of it is the per-second push to the client). `CombatStepTimingTests` checks it (4 min timeout). About 40 s of it is the first eight game minutes, while 40–65 kinetic salvos are in flight: about 10 ship hits a game second, each about 15 ms. The step is damage bound (see "Most of a ship hit's time is rebuilding its damage scene" below). `OneHourStep_…` itself was not run.

### Ceres fight: point defence shoots down every missile, so the save/load tests fail

2026-12-15. `CombatSaveLoadTests.MidCombatSave_WhileMissilesLaunch_…` (no detonation after the load) and `MidCombatSave_WithMissilesInFlight_…` (no missile in flight at 15 s) fail the same way at `a8e73494e` as after the missile rework. In the first 60 s of the fight 64 missiles launch and 58 are logged "shot down by point defence"; none detonates (same on both). The tests assume missiles get through. Not looked into: point defence balance, or the tests' save times.

### Crew and Warp Tech power-sizing tests fail on sensor-rework

2026-12-15. `CrewBerthTests.EveryStockDesign_SleepsItsCrew_IncludingTheNpcFactions("…WarpTechStart")` (expected (14, 14, 2), was (8, 14, 2)), `MultiFactionEarthTests.BothStarts_PlaceThreeBlocsOnEarth_BesideTheSmallCompany` (both starts: crew 5,619 for 6,110 and 5,575 for 6,100) and `WarpTechPowerSizingTests.EverythingWorking_IsCovered_WithASensibleMargin` (9,637 kW, outside 9,200-9,600; the Thermal Scanner's 50 kW from phase 3b may be the overrun) fail the same way on a clean worktree at `9e788c3ec`, before sensor phase 3c. Not looked into.

### Focused tests failing on sensor-rework after the DamageBranch fast-forward

Seen 2026-12-15 on `sensor-rework`. None of them comes from the sensor-rework-6 changes. The first four also fail on the tree before that work; the last two were not checked there.
- `MirvCarrierTests.GuidanceTick_BusReleasesLiveMissiles_SharedOverHostileShips_AndIsSpent`: expected 2 live missiles, got 4.
- `MissileLauncherReworkTests.LaunchMissile_GivesTheMissileTheLaunchersRealVelocity_AndAMissileThatDoesNotFitStaysAboard`: `Single` finds no match.
- `CrewBerthTests.EveryStockDesign_SleepsItsCrew_IncludingTheNpcFactions(WarpTechStart)`: (8, 14, 2), expected (14, 14, 2).
- `WarpTechPowerSizingTests.EverythingWorking_IsCovered_WithASensibleMargin`: 9,637 kW, expected 9,200 to 9,600.
- `MultiFactionEarthTests.BothStarts_PlaceThreeBlocsOnEarth_BesideTheSmallCompany(WarpTechStart)`: company Earth CrewReq 5,619, expected 6,110.
- `CrewAboardTests.Launch_DrawsTheLargestSpeciesPoolFirst`: written for a 14-crew Courier; it now needs 8, so the other species' pool (22) stays the larger and `Take` draws from it.
- `DotSliderMathTests.Client_NoLongerCallsImGuiBlockSliders`: the DamageBranch windows call ImGui sliders (`LayoutStylePanel.cs:232`, `ComponentShapeEditorWindow`, `DamageReplayWindow`).

### Fuel resource densities that do not match their PartMats

2026-12-15. basemod `materials.json` mass per volume against the PartMat liquid densities: methalox 1196.8 kg/m³, but methane and LOX at 1 : 3.333 by mass mix to 819.5; RP-1 1058.5 against a 0.52 : 1 kerosene-LOX mix of 1027.8 (3 % off); `ntp` 360 (hydrolox's number) though it links to `lh2` at 70.85 (done, see below); `fissile-fuels` 18 800 (uranium metal) though it links to `uranium-oxide`. Hydrolox (360 against 360.1) and argon propellant (1388.9 against liquid argon 1395) agree. Damage scenes are not affected (a tank's contents fill its zone by mass, split by the PartMat densities), but cargo volume is. Changing these changes gameplay: ask first.

`ntp` done 2026-12-16 (job all-in-3d phase B, Jon asked): `VolumePerUnit` 0.014114326, 70.85 kg/m³ like `lh2`; a full `ntp` tank holds about a fifth of the mass it did. Methalox done 2026-12-15 (Jon asked): `VolumePerUnit` 0.001220256, 819.5 kg/m³; a full tank holds 68.5 % of the mass it did, so stock methalox ships lose about 1.3 to 1.4 km/s of Δv (see [material data tidy](plans/material-data-tidy.md), "Methalox mass per volume"). RP-1 and `fissile-fuels` are still open.

### Damage hull body: narrow sections are low and lopsided outlines symmetric

2026-12-16. `ShipSceneBuilder.HullOf` gives each station a half-height of min(half-width, D/2) and a half-width of the larger |Y| of the outline there. Zone solids stand up to D (`ZoneSolids.Heights`), so a part in a section narrower than D stands above the 3D hull. A lopsided outline (the Tanker and Freighter shuttlebays straddle one side: Y −7.08 … +15.57 and −8.72 … +16.90) gets a symmetric hull as wide as its wider side. `HullStation` has no port and starboard edges; [DamageSim3D full integration](plans/damagesim3d-full-integration.md) §9.5 asks for them. Nothing uses the hull body for hits yet (SandSim uses the plan; DamageSim3D builds its own octagon), so it matters from phase 5. Changing it changes the scene hash: ask first.

### Hit Replay play test: what is still wrong

2026-12-16, branch `overnight-test`, found by the dev autotest (`--dev-autotest`, see [damage-replay-viewer-notes.md](plans/damage-replay-viewer-notes.md)). Fixed there: cease fire on a second fire control threw; the last step's module health disagreed with "After"; the doubled "[DEV TEST]"; an empty "Changed only" table; the viewer running off a 720-high window. Fixed on `replay-camera`: the plan arrows stopping short of the hull, a 3-hit combined replay in 3 parts, the export pacing (now seconds per hit). Still open:
- **Cease fire on one fire control stands the whole ship down.** `SetOpenFireControlOrder` (CeaseFire) removes the ship's `GenericFiringWeaponsDB`, so the other fire controls stop too though they still say engaging. `GenericFiringWeaponsDB.RemoveWeapons` could drop just that fire control's weapons. Behaviour change: ask Jon.
- **Plan view: DamageSim3D's rays and Pulsar's arrows do not line up along the ship.** The test hit's third shell is aimed at x = -0.3 L; its engine rays enter near -0.1 L. DamageSim3D uses its own hull and packs its own modules (§9.5 of the full-integration plan), so its frame is not the plan's. Not looked into further.
- **DamageSim3D destroys modules after its last frame.** In the test hit, Crew Quarters r1.1 is 94.1 HP in the last frame (t = 0.074 s) and destroyed in the module status and the result. The viewer now shows the final status from the last frame on; the frames themselves are the engine's (for Marie).
- **One 0.5 kg slug at 15 km/s destroys five modules on the Donnager** (both 3000 m³ fuel tanks and three crew quarters, by fire and leaks). Engine balance; for Marie and Jon to judge.
- **System map at Ceres:** thick, jagged vertical blue bars under ship stacks at close zoom (an orbit line at extreme zoom?). Not looked into.


### Planet impact runs away after ~3000 s simulated

2026-12-15. Seen on `planet-impact` ([planet-impact-adaptive-blocks.md](plans/planet-impact-adaptive-blocks.md)). The whole-Earth impact looks steady for the first ~3000 s (crater ~2 km deep, 3 km radius, ~25 km³). After that the ocean round it empties, ejecta go round a launch-and-land loop, and gravity work reaches 3500 times the impact energy by 9355 s. The ledger stays exact, so the energy is made by the solver (gravity on the excess mass), not lost from the books. Four faster leaks of the same kind were fixed (see the plan's "Bugs found"). Suspects: blocks between a quarter and all of their reference mass, and settled blocks re-settling every step. Not fixed.

### Hit Replay Plan tab draws a colony's side cut upside down

2026-12-16, seen on `colony-impact`. The viewer draws every scene with the ship plan's half turn (`DamageReplayWindow`, "+X (the nose) goes left and +Y (port) goes down"). A colony's side cut (Y up, X east) therefore shows the ground at the top and east on the left, for the colony strike replays and the colony impact section alike. A per-scene orientation (the record could say "side cut: Y up") would fix it. Not changed.

Done 2026-12-16 (job ellie-colonies, `885360ed4`): a scene with ground slots gets an upright `ReplayCanvas`.

### A warp command with an insertion point measures it from a colony's own site

2026-12-16, job colony-sites. Colonies now stand at their own surface sites (`ColonySites`, plans/colony-impact.md §2.1). `CommandTranslator` (warp with `InsertionPointRelative`, around line 2015) calls `WarpMoveAction.CreateCommand` with the raw destination, so a colony id as the destination puts the insertion offset relative to the colony's surface point and sets no orbit. `CreateCommandEZ` and the client (`WarpOrderWindow` swaps a colony for its planet) are fine. Resolve a colony to its planet (`MoveTargeting.TryResolve`) there if a client ever sends a colony.

### Three missile tests fail on DamageBranch 8ff17be97

2026-12-16, job impact-trajectory. They fail on the untouched base commit as well: `InterceptAccuracyTests.SolFlashpoint_LaunchedInterceptors_CloseOnTheirTargets_AndScoreHits` (93 hits, wants over 150), `MirvCarrierTests.GuidanceTick_BusReleasesLiveMissiles_SharedOverHostileShips_AndIsSpent` (4, wants 2) and `MissileLauncherReworkTests.LaunchMissile_GivesTheMissileTheLaunchersRealVelocity_AndAMissileThatDoesNotFitStaysAboard` (line 279). Not looked into.

### Missiles at a colony fly past it (fixed)

2026-12-16, job impact-trajectory, corrected in job strike-followups. Missiles do feel the planet's gravity: `NewtonionMovementProcessor` steps them with `OrbitalMath.IntegrateOneStep` about their SOI parent (`NewtonMoveDB.ParentMass`). The old `MissileProcessor.GroundArc` launch missed for other reasons. It aimed at the top of the air above the site, nothing steered the missile onto the ground, and the QA missile's solid booster was spent in 15 s. They passed about 130 km up at 9 km/s and self-destructed. Since strike-followups a missile at a colony needs ground attack guidance (`GroundAttackGuidance`, plans/colony-impact.md §4.5).

Lesson for steering a missile onto the ground: resolve the strike from a prediction of where it crosses the top of the air, not from the first 1 s tick below it. On a shallow path the straight line to the ground sweeps kilometres per second.

### The Dart's booster sits at its nose

2026-12-16, job missile-damage. `MissileBody.Compute` and `MissileSceneBuilder` lay a missile's parts nose first in component order, and the Expanse Flashpoint Dart lists its SRB before its warhead (`ExpanseFlashpointStart`, `new OrdnanceDesign(info, "Dart", …, (dartSrb, 1), (frag, 1))`), so the Dart is drawn and hit with its motor at the nose and its warhead behind. Either order the parts payload first in those two, or have the body put the engine aft whatever the order. Not changed: it moves the Dart's picture and its damage scenes.

### Saves from before 2026-12-12 no longer load

2026-12-16, job ds3d-placed-hulls. `PhasePoint` moved from `GameEngine.Damage` to `Pulsar4X.Blueprints` (`e5700c83e`), and a save keeps the old `$type` (`FactionInfoDB` ... `LockedArmor.<armour>.TriplePoint`). Loading any save in Jon's Saves folder from 2026-12-05 or 2026-12-11 (`GameSetup.LoadSave`) throws `Could not find type 'GameEngine.Damage.PhasePoint'`. A type-name map in the save's serialisation binder would let them load. Not changed.

### A destroyed component drops the DamageSim3D session, and a wreck's metal fire with it

2026-12-16, job ds3d-feedback. `ShipSceneBuilder.Build` leaves out a slot whose component is gone, so the scene hash changes after any component is destroyed and `ShipDamageState.BlobMatches` fails at the next batch: the DamageSim3D wrapper starts a fresh session from Pulsar's health. Holes, air, fires and a destroyed magazine's metal fire (which DamageSim3D 0.9.0 burns over game time) end there; `BringUpToDate` resolves at most once after the hit that destroyed it. Seen in the autotest's logs: the Truman's destroyed magazine would burn 20 t over five days if the ship were left alone. Carrying the session across a lost slot (the wrapper keeping its model when the new scene is the old one less some slots) is a wrapper and contract change: ask first.

### Stock tanks hold more than their DamageSim3D contents solids

2026-12-16, job ds3d-feedback. With DamageSim3D 0.9.0 taking Pulsar's stored mass (`SolidSpec.ContentsMassKg`), the engine clamps a full stock methalox tank to about 84.6 % of what Pulsar stores (Tanker 1500 m³: 800.3 of 945.5 t LOX, 240.1 of 283.7 t methane), because the contents solid is the hollow inside the tank's wall, smaller than the store's volume. A full `ntp` tank is clamped to a sixth (60 of 360 t), because `ntp` is 360 kg/m³ against `lh2`'s 70.85 (see "Fuel resource densities that do not match their PartMats"). Pulsar's stores still lose the right share (the wrapper reports shares), but the engine's own spill and burn use the clamped mass. Either the contents hollow should hold the store's volume (`ZoneSolids`) or the store's volume should be what the hollow holds: a layout or data choice, ask first.

Done 2026-12-16 (job all-in-3d, phase B, Jon's direction): tanks are built from the inside out. A store's contents solid holds the store's volume and its walls stand round it (`ShipSceneBuilder.AddComponent`); the fuel tank's `Tank Volume` is the space inside the shell, its design volume is that over (1 − 2 × 0.02)³ and its shell is built round the inner radius; `ntp` is 70.85 kg/m³ like its `lh2` PartMat.

### A ship's damage scene is built afresh for every hit

2026-12-16. `DamageService` calls `ShipSceneBuilder.Build` once per resolved hit, about 3.7 ms warm on the Gunship. Of that, 1.6 ms is `AddComponent` over the slots and 1.4 ms is the FNV text in `Hash`; that text must stay byte for byte, because saved engine blobs are keyed by it. A ship hit many times in one step rebuilds the same scene each time. A cache per ship keyed by design version, the layout object, the live slot ids and a fingerprint of the cargo stores (contents blocks follow the fill) would save it. Not built: the key has to cover everything `Build` reads. Measured in all-in-3d phase G (`docs/plans/all-in-3d.md`).

### Cargo transfer: bays' whole-number rates add, their ranges average

2026-12-16. `StorageSpaceProcessor.CalcRateAndRange` adds each bay's `TransferRate_kgs`, an int cut from the template's fractional kg/s, and averages `TransferRange_ms`. Two 2500 m³ bays therefore give 2 kg/s against one 5000 m³ bay's 3 kg/s, and half the range. Seen in all-in-3d phase F (the Tanker and Freighter now carry a pair).
### A mod's partial edit resets the entry's number and bool fields

2026-12-14. Seen on `mod-data-cleanup` while splitting iodine from hydrogen sulphide. `ModLoader.ApplyModGeneric` copies every non-null property of an edit onto the existing entry. A `double`, `int` or `bool` is never null, so an edit that names only `Weight` of a gas also sets its `BoilingPoint`, `MeltingPoint`, `MinGravity` and the rest to 0 or false. `GasIdMigrationTests.AModThatEditsAnOldId_EditsTheRenamedGas` only checks a string field is kept. The new gas fields `MinTemperature` and `TraceOnly` are nullable to avoid it. Fix would be to apply only the fields present in the JSON payload. Not fixed.

### A ship on an inclined OrbitDB: its velocity gains a radial part while its radius stays fixed

2026-12-16, job strike-followups-2. In the Orbital Strike QA start (the frigate's orbit is inclined to the colony's latitude, built by
`OrbitDB.FromVector`), `GroundStrike.TryGetGeometry` (position from `PositionDB`, velocity from `MoveMath.GetRelativeFutureVelocity`)
gives r = 7,015,100 m and a horizontal 7,538 m/s at the start, then r = 6,995,036 m (20 km lower) and the same speed with a radial
part of -8, -16, -24 m/s on the next three seconds, while r stays at 6,995,036. So position and velocity of an `OrbitDB` ship do not
agree for an inclined orbit. Ground attack missiles launched from it on successive seconds start on different orbits and pick
coast times 86 to 89 min apart by more than their launch times. Seen with a throwaway probe; look at the inclined case of the
OrbitDB position and velocity (OrbitalMath or `MoveMath`). Not changed.


### MissileDamageBodyTests: 5 mm of steel no longer stops the 10 g fragment

2026-12-17, job ds3d-bodies. `MissileDamageBodyTests.DamageSim3D_ResolvesAHitOnAMissile_AndASkinStopsALightFragment` fails: the
armoured Dart (5 mm `stainless-steel-armor`) still loses `fuel`, `m00.0` and `m01.0` to a 10 g fragment at 1 km/s on the nose. It
fails the same on the DamageSim3D plugin before this job (engine 6e75361) and after it (78123cd), so it is not the engine update.
Look at the armoured missile scene (skin thickness or material reaching DamageSim3D) or the wrapper's plate mapping. Not changed.


### "Destroy" in the cargo and installation right-click menus does nothing

2026-12-17, UI inventory. `CargoStorageDBDisplay.cs:110` and `ComponentInstancesDBDisplay.cs:67` draw a red "Destroy" menu item with an
empty body. Either wire a command or remove the item. Not changed.

### PowerGenWindow cannot be opened

2026-12-17, UI inventory. Its only entry is `EntityUIWindowSelector`, and nothing calls `EntityUIWindowSelector.GetInstance()`, so the
window is unreachable. `PowerGenWindow` also reads `_uiState.LastClickedEntity`, not the entity it was opened for. The power tabs in the
Colony and Fleet windows cover the same data. See [design/ui-inventory.md](design/ui-inventory.md). Not changed.

### Dev autotests that turn the tutorial off save that into the player's settings

2026-12-17, UI work. `DevAutotest.BodyScenes`, `.DesignerFixes`, `.Map3D`, `.Map3DEarthLimb` and `.Map3DEarthShip` set
`GameSettings.ShowTutorial = false` ("not saved: the run never saves settings"), but `PulsarMainWindow.Exit` saves the game
settings, so `game-settings.json` keeps `ShowTutorial: false` and the next real game starts with no tutorial. `DevAutotest.UiFrame`
puts the old value back before it ends; the others do not. Not changed.

### ACharter_StartsWithASmallConstructionSite_ALab_AndTheFacilityItsOutputNeeds("food", ...) finds two labs

2026-12-17, seen on `ui-work` (engine unchanged from DamageBranch `785c83114` but for tutorial text). The test expects one lab entity
owned by the company and gets 2. The other cases of the test pass. Not looked into.

### EverythingWorking_IsCovered_WithASensibleMargin is just over its range

2026-12-17, seen on `ui-work` (engine unchanged from DamageBranch `785c83114` but for tutorial text). "lab + factory + refinery + yard +
working mines + idle offices": expected in range (9200, 9600), was 9637.11. Not looked into.

### Full test run on `ui-work` fails about twenty engine, damage and plugin tests

2026-12-18. The first full run on this branch (the earlier runs were filtered) failed at least these, none in code the UI work touched
(the engine changes are tutorial text, the design snapshot and `ShipView.DesignId`): MissileTrajectory_OnTheMap_..., CombatMarker_SavesAndLoads_...,
MidCombatSave_WhileMissilesLaunch_... and _WithMissilesInFlight_..., EveryBasemodDisplayStatTheTableKnows_DeclaresTheSameBetter
(missile-electronics-suite Ground Attack Accuracy declares Lower), Launch_DrawsTheLargestSpeciesPoolFirst (573 against 100573),
EveryStockDesign_SleepsItsCrew_IncludingTheNpcFactions(WarpTechStart) ((8, 14, 2) against (14, 14, 2)), FindTemplateSourceFile_WalksUpToGameData
(a `/` in the path on Windows), the nine engine-plugin loader tests, DamageSim3D_ResolvesAHitOnAMissile_..., Engine_HasNoUnseededRandomnessOutsideTheKnownSites
(ColonySites.cs:134, CommsBriefings.cs:112, DamageEngineAutoTuner.cs:136) and Client_NoLongerCallsImGuiBlockSliders (slider calls in the damage and
layout-style windows). They look like DamageBranch state, not checked against `785c83114`. Not looked into.
2026-12-18, a filtered run (Design|Missile|Tutorial) also failed, each again when run alone: ShipsCarryTheirHullOutline_AndMissilesTheirBodySize,
RollWeights_AreTheSquareRootOfTheTechCount_AndDesignsGetsTheMean (3 expected, 4), GuidanceTick_BusReleasesLiveMissiles_... (2 expected, 4),
SaveAndLoad_KeepsEachLaunchersMissile, AStrikeTime_LaunchesNow_..., TheBrake_IsTheDesignsChoice_... and LaunchMissile_GivesTheMissileTheLaunchersRealVelocity_...
The branch's engine changes since `785c83114` are only the design snapshot, `ShipView.DesignId` and tutorial text.
2026-12-18, after merging DamageBranch `9a905b301` into `ui-work`: the full run fails 42 of 5150, and the same 42 fail on `9a905b301`
alone (built and run in a separate worktree), so they come with DamageBranch, not the UI work. Besides the ones above: CombatMarker_SavesAndLoads,
Broadside_ChipsTheCargoHold (Xerxes), QuickstartEarthColony_HasALogisticsOffice, Freight_ForAStockShip_FromTheMoveCostHook, the three Flashpoint
combat runs (AFewMinutesOfCombat, WithoutPointDefence_Hydra..., SolFlashpoint_LaunchedInterceptors), WarpTechStart_WarpShipsHaveAJumpDrive,
BothStarts_PlaceThreeBlocsOnEarth (both starts), EarthToMars_CapturesWithin450Days, EarthColony_RoundTripsTheSavedGame,
EarthSlice_HasTheSeaOfTheImpactPoint, and four tech-tree tests (EveryStaticTech_IsInADefinedCategory, TheRoots_AreTheSevenFoundations,
TheTree_HasNoCycle, RollWeights). Not looked into.
2026-12-18, after merging DamageBranch `968606c92`: the full run fails 50 of 5389, and the same 50 fail on `968606c92` alone (5388 tests there), so again none come from the UI work.

### Most of a ship hit's time is rebuilding its damage scene

2026-12-18, job combatstall-1217. In the Flashpoint fight each DamageSim3D hit (`DamageService.ResolveQueued`) took, over 10 game seconds a few seconds in: `ShipSceneBuilder.Build` 237 ms, the engine's `PrepareScene` from the saved state 824 ms, `Resolve` 92 ms, `CaptureState` 280 ms (105 hits). Early on `Resolve` is larger (1,051 of 1,544 ms in the first 10 s), but the rebuild, restore and save around each hit are most of the cost. A ship hit several times in a step goes through all of it once per hit (one hit per ship per round). Keeping a ship's prepared scene between hits (while its scene hash is unchanged) would remove most of it, but only gives the same outcomes if DamageSim3D's `PrepareScene(scene, CaptureState(p))` is the same as `p`. That is a question for the DamageSim3D repo (do not hand-edit `lib/DamageSim3D`). Not built; ask Jon first.

### Ship Design window crashes on a design whose armour the faction lacks

2026-12-18, job thrumbrood-build-1218. `ShipDesignWindow.Select` sets `_armorIndex = _armorSelection.IndexOf(_armor)`, which is −1 when the design's armour is not in the faction's armour list; `DisplayComponents` then indexes `_armorSelection[-1]` (ShipDesignWindow.cs, the Density line) and the client dies. Seen by opening a Thrumbrood body design (chitin armour) in the player's designer from an autotest; no game path does that today (bodies are on no design list), but a captured or salvaged design would.

### Ordnance racks count as shuttlebays, and now pull a ship below the no-bay 1 kg/s

2026-12-19, job ordnance-rack-rate-1219. The rack (`ordnance-cargo-hold`) carries a `CargoTransferAtb`, so everything that reads "a part with a CargoTransferAtb" as a shuttlebay counts it: `StorageSpaceProcessor.CalcRateAndRange` (its rate is added and its range can be the ship's longest), `SalvageOps.ShuttleRangeOf` (a rack-only ship gets a shuttle range), `CargoShuttles.BaysOf` (the map draws a plain bay for it), and `ShipCrew` (its crew is work crew). Since the rack rate is now kg/s (kg/h / 3600), a warship whose only transfer parts are two stock 2.5 t racks moves 0.056 kg/s at 100 m/s, where the same ship with no rack would get the bayless fallback of 1 kg/s. Options: drop the rack's `CargoTransferAtb`, or keep the fallback as a floor. Not changed: it changes behaviour, so ask Jon first.

### Removing a component recalculates before the part is gone

2026-12-19, job spaceport-shuttlebay-1219. `Entity.RemoveComponent` calls each attribute's `OnComponentUninstallation` before `ComponentInstancesDB.RemoveComponentInstance`. `CargoTransferAtb` and the storage attributes recalculate there (`StorageSpaceProcessor.RecalcVolumeCapacityAndRates`), so they still count the removed part. A colony whose Spaceport is scrapped or destroyed keeps its transfer rate and range, and a ship that loses a cargo hold keeps its capacity, until something else recalculates. Seen in the spaceport-shuttlebay autotest, which now recalculates again after removing Earth's Spaceport. The fix is to run the hooks after the instance is removed, but every attribute's uninstall hook would then see the part already gone. Not changed: ask Jon first.

### The UI-frame autotest leaves ShowTutorial off when it dies

2026-12-18, ui-work. `DevAutotest.UiFrame` turns `GameSettings.ShowTutorial` off for its run and puts the player's value back
only at its last step. A run that ends early (the burn-window out-of-memory crash did) leaves it off in the saved settings,
and the next tutorial autotest never starts the tutorial. It was set back by hand. Restoring it on any exit, or not saving
settings during autotests, would fix it.

### MissingInputsPin and MissingInputsPanel have no caller in the game

2026-12-18, ui-work. The Production window's second pass removed `ColonyProductionDisplay`, the last game code that drew
`MissingInputsPin` (and through it `MissingInputsPanel`). Both remain, with their tests (`MissingInputsPinTests`,
`IndustryChainingTests` uses `MissingInputsPin.StockText`). The Production window shows a waiting job's shortfall and fix
itself (docs/design/ui-production-window.md). Delete them and their tests, or reuse them, when someone decides.

### Shuttlebays' own volume no longer matches their design volume

2026-12-19, job solar-mounts-layout-1219. `ComponentShapeTests.EveryPlacedPart_HoldsItsDesignVolume` fails on the warp-tech shuttlebays: `ShipDesignLayout.OwnVolumeOf` gives 109.1 m³ for Shuttlebay 2 Light (design 160.6), 946.3 for Shuttlebay 4 Standard (995.9), 1383.1 for Shuttlebay 6 Standard (1486.4). It depends only on the part and its shape, not the layout, so it came in with the shuttlebay shape work (spaceport-shuttlebay-1219 step 1), not with the solar mounts. Not changed: the bay's shape is that job's.
Still failing after job single-shuttlebay-1219 made the smallest stock bay Shuttlebay 1 Light (`default-design-shuttlebay-light-1`): own volume 63.0 m³, design 87.8.

### Armour plates and the scene's armour blocks disagree over a bay door

2026-12-19, job solar-mounts-layout-1219. `ArmorBreachProjectionTests.PlateIdsMatchTheScene_AndDestroyedExternalPartsDropOutOfTheView` fails on the MCRN Raptor (ExpanseFlashpoint) at the base commit 968606c92 too: `ShipSceneBuilder.AddArmor` leaves a bay door's stretch out of a slanted edge and cuts the rest into pieces (`BayDoorSpans.Stretches`), but `ShipArmorBreaches.Plates` cuts the whole edge, so plate `armor.N.0`'s midpoint is not inside the block of the same id. Breach damage on such a plate lands on the wrong stretch. Not changed: it is the bay-doors work's, not this job's.

### Tests already failing at DevBranch 886a6b552

2026-12-19, job construction-bay-seeding-1219. These fail at the base commit 886a6b552 too, so they predate this job. `ComponentUpgradeBetterTests.EveryBasemodDisplayStatTheTableKnows_DeclaresTheSameBetter`: salvage-module "Salvage Rate" declares Better Higher, but the table has it unset. `ComponentVolumeNormalizationTests.EveryShipAndMissileTemplate_HasABelievableDensity_AtItsDefaults`: salvage-module is 1.2 kg/m³ (2400 kg in 2000 m³). `EmbodiedEnergyTests.Freight_ForAStockShip_FromTheMoveCostHook`: 52173, expected 52176. `WarpTechPowerSizingTests.EverythingWorking_IsCovered_WithASensibleMargin`: demand 9637 kW, expected 9200 to 9600. `NpcLabsIndustryTests.ACharter_StartsWithASmallConstructionSite_ALab_AndTheFacilityItsOutputNeeds("food", "default-design-farm-site")`: line 82, "one lab entity, owned by the company", expected 1 but there are 2. `ShipRefitTests.ColonyShipDiff_MountsTheBayWhenItIsInCargo`: line 266, expected an empty list but it has 4 items. Not looked into further.

### More tests failing at DevBranch 62a4fdac6, outside the prefab audit

2026-12-19, job prefab-audit-1219. These failed in the focused run and do not touch the prefab data that job changed. `CrewBerthTests.EveryStockDesign_SleepsItsCrew_IncludingTheNpcFactions`: Cargo Courier (9, 14, 2), expected (8, 14, 2); early-tech Starship (8, 8, 2), expected (7, 7, 2). `EarlyTechStartTests.WarpTechStart_WarpShipsHaveAJumpDrive_AndEarlyTechShipsHaveNone`: "Serial Peacemaker: the hull is too heavy for its jump drive". `MultiFactionEarthTests.BothStarts_PlaceThreeBlocsOnEarth_BesideTheSmallCompany`: company Earth CrewReq 5569 / 5525, expected 6110 / 6100 (that colony has no farm). Probably the hull moulding commit; not looked into. `WarpTechPowerSizingTests` (now 9612 kW) and the NpcLabs food case are still failing, as noted above.

### Daily and hourly hotloops do a tenth of their work in a system nobody watches

2026-12-19, job cargo-transfer-rate-1219. Only the focused system is Foreground (`EngineGameServer.SetSystemFocus`); every other system with faction entities is Background, where `ManagerSubPulse.ProcessToNextInterupt` schedules a non-`IFullRateHotloopProcessor` every 10 × `RunFrequency`. These processors do one fixed run's worth per pass, not the time since their last pass, so in an unfocused system they work at a tenth of their rate: research, mining, industry, local construction (`PointsPerDay`), population (`TickDays`), salvage (`SalvageOps.Work(…, RunFrequency.TotalDays)`), wreck decay (`Decay(…, RunFrequency.TotalDays)`), ground survey, JP survey (hourly), colony power, colony needs, workforce, crew market. `PlaythroughRunner.Prepare` already says so ("every 10 days with no catch-up") and focuses the home system to dodge it. Cargo transfers had the same fault and now pay each transfer for the time since its own last pass (`CargoTransferDB.PaidUpTo`); the same per-pass elapsed time would fix these, but a daily processor doing ten days at once changes queue and event timing, so ask Jon before changing it. `deltaSeconds` itself must stay the sub-step span: the orbit, Newton, warp, low-thrust and action-queue processors read it as "move to `StarSysDateTime + deltaSeconds`".

### SaveRoundTripTests.EarthColony_RoundTripsTheSavedGame already fails at cad5842e9

2026-12-19, job cargo-transfer-rate-1219. Line 33: `StockRules.QueueTowardMin(colony)` returns 0 after `StockRules.Set(colony, "stainless-steel", 1_000_000, null)`, so the test stops before any save. Same failure with the base engine files (checked by reverting the cargo transfer change). Not looked into.

### Armour standoff does not reach the design's armour mass or cost

2026-12-19, job armour-standoff-1219. The new `ArmorStandoffM` layout rule moves the armour skin out in the plan, the 3D loft and the damage scene, so the scene's armour blocks and skin area grow. The design's own armour mass and cost come from `ShipDesign.GetArmorMass`, which reads the legacy `EntityDamageProfileDB.ArmorVertex` outline and ignores the layout, so neither changes with the standoff (nor with hull moulding). Making the design mass follow the layout skin would change every stock ship's mass, so ask Jon before doing it. Also: the lateral moulding pass (`ShipSceneBuilder.Mould`) adds about 10–20 ms to each scene build; the designer only rebuilds on a layout or armour change, but `DamageService` and wrecks build too. Cheaper ray marching would help if that shows up.

### Large prefabs run past their 12-pod limit

Found 2026-12-20, job prefab-minimums. `DropPodAtb.PodsFor` clamps to `MaxPods` (12), so a prefab over 9,000 kg drops in 12 pods whatever it weighs. Over the limit at the top of their sliders: Prefab RoboMiner from Size 12 (800 kg a Size; Size 5000 is 4,000 t), Prefab Power Generator (solar) from about 430 kW (2000 kW is 44 t), Prefab Construction Office (solar) from Level 3. Either cap those sliders, or let a heavy unit need more pods or refuse drop pods (a design choice; not changed).

### The site Warehouse is lighter per m3 than the Prefab Warehouse

Found 2026-12-20, job prefab-minimums. `warehouse-site` (storage.json) weighs `Size Efficiency * 4`, 0.04 kg per m3 of storage (1,000,000 m3 is 40 t; `docs/design/balance.md` says 1.5 %, 15 t), while the Prefab Warehouse is now 200 kg plus 2 kg per m3. The site twin should be the heavier build per m3 (industry-overview.md). Not changed: it is a balance choice for the site store.

### The Prefab Warehouse's volume is its deployed size, not its packed crate

Found 2026-12-20, job prefab-minimums. Every other prefab is `[Mass] / 300` m3 packed; `warehouse-facility` is `Storage Volume + Size Efficiency` (the stock 500 m3 store takes 505 m3 of hold). The colony footprint (`FacilityFootprints.Of`) and ground-strike size also read `VolumePerUnit`, so a packed volume would shrink the warehouse building on the colony map. Left as it is; needs a choice (a separate packed volume, or accept the smaller footprint).

### MapOutlineSnapshotTests: ships of one design no longer share the parts array

2026-12-20, job ship-burn-orientation-rcs. `MapOutlineSnapshotTests.ShipsCarryTheirHullOutline_AndMissilesTheirBodySize` fails at line 69 ("ships of one design share the parts array"): two ships with the same hull outline get different `ShipView.ExternalParts` instances. The burn-orientation job does not touch `ShipView` or its parts; likely from the ring-panel/mount commits (d1a07eefb, ac7546e76) giving parts per ship. Not looked into: either the parts cache should key per design again, or the test should allow per-ship parts.

### Passengers draw life support: the Warp Tech Freighter cannot carry a full load, and the designer does not count them

2026-12-20, job rebalance-passenger-quarters. Passengers in a ship's passenger store now book 1 kW each x the life-support factor into the must-run demand (`ShipCrew.RefreshLifeSupport`, `ShipCrew.PassengersAboard`). The warp-tech-start Freighter (`default-ship-design-freighter`) has a 49 kW reactor for about 25 crew; with its Passenger Quarters 100 full it needs about 125 kW, so life support fails and `WarpMath.PriceCruise` has no output left for the bubble. The ship designer's life-support row and `WarpMath.DesignWarpWarnings` count crew capacity only (`ShipDesignWindow` `_lifeSupportCapacity = crewTotals.PeopleCapacity`), so a design shows no warning. Needs a choice: a bigger Freighter plant, fewer berths on it, and/or passenger berths in the designer's life-support total.

### A ship with no shuttlebay shows no Spaceport shuttles

2026-12-20, job fix-spaceport-shuttle-travel. `CargoShuttles.ViewOf` (GameEngine/Storage/CargoShuttles.cs) returns null unless the ship itself has a `CargoTransferAtb` bay, so a ship with no shuttlebay that a colony Spaceport loads or refuels gets no `CargoShuttleView` and the map draws none of the Spaceport's visiting shuttles. Showing them would mean a view for any ship in a transfer with a colony (behaviour choice); left as it is.

### Spaceport shuttles aim at the planet orthographically under the tilted perspective view

2026-12-20, job fix-spaceport-shuttle-travel. Shuttles are added to the ship's model mesh, which `ShipModelRenderer.Build` draws orthographically round the ship's centre, while the planet is drawn with the tilted perspective (`Camera.ViewCoordinateV2_m`). When both the ship's model and the planet are on screen under a tilt, the shuttles' far end (the planet's surface on the line to it) may not sit on the drawn planet. Zoomed in on the ship (the usual case) the far end is just off screen and this does not show.

### MarketListing.Relocation is no longer posted

2026-12-20, job passengers-migration-goal. Colonists now move only through the migration ledger (`ColonyMigrationDB`, `MigrationBook.Refresh`) and the Passengers / Fleet Passengers goals; no market listing with `Relocation = true` is posted any more, and Trade, Haul and the fleet trade pairs skip `SpeciesCargo`. The flag and its checks (market tables, `RunMarketPlan`, listing filters) are left in place and are dead. Removing them is a cleanup across the market code, left for a separate job.

### Earth's blocs swap their overcrowded people with each other

2026-12-20, job luna-migration-moon-temp-fix. In lunaAttemptPax.sav, after a migration refresh, Euro Consortium shows 117,177 pushed people waiting for Sino-Pacific Coalition, and Sino-Pacific and Americas Compact show 122,178 each waiting for Euro Consortium. All three are on Earth and over their own species' support (room 0), but each has 500,000 room for the other blocs' species, because `MigrationPlanner.Support` divides support by the sharing species, and an absent species counts as one more sharer. People on the same body trade places, and no ship can carry them that far. A same-body destination, or support counted across a body's colonies, probably needs a rule. That is a design choice, so it is left alone.


### OrbitalMath GetStateVectors mirrors the velocity of a retrograde orbit (fixed)

Fixed 2026-12-22 (job orbits-1222b). Cause: the state velocity was turned by LoAN only; inclination was never applied, so cos i = -1 mirrored Y and sin i (the Z part) was lost. OrbitalMath e59db4b (branch ada-burn-heading-1222b, local, not yet pushed) adds `GetStateVectors3D` (3D velocity through `ParentLocalVeclocityVector`, elliptic and hyperbolic) and makes the flat `GetStateVectors` its X/Y; prograde coplanar values are unchanged. Pulsar4X uses that build. `NewtonSimpleProcessor.StateVectors3D` and `SoiTransferMath.At3`'s own maths are gone. The fuel charge, `SoiTransferMath.ProcessorDv`, `SoiTransferAction.DvBetween`, `CirculariseAction`, the parking Δv in `MoveToPlanners`, `MatchOrbitAction`, `ChangeOrbitalAltitudeAction` and the warp insertion Δv now read the 3D state, so a plane change is charged in full. Callers that only need the in-plane velocity (client windows, `MoveState`'s `PositionDB`, snapshot code) keep the flat one. Push OrbitalMath e59db4b before merging. The original note follows.


Seen 2026-12-22 (job orbits-orders-1222, ADA-348). `OrbitalMath.GetStateVectors(KeplerElements, DateTime)` returns a flat velocity: for an orbit with inclination π (clockwise, as every Earth-to-Luna arrival is) its Y is mirrored (state (0.6r, 0.8r) moving (1541, -1156) m/s comes back as (1541, +1156)), and an inclined orbit loses its out-of-plane part. Position is right. The game now reads 3D state through `NewtonSimpleProcessor.StateVectors3D` for the burn heading and the mid-burn blend, but other callers still use the flat one: `NewtonSimpleProcessor.NewtonMove` (fuel for a burn, `FuelTotal`), `SoiTransferMath.ProcessorDv`/`At`, `SoiTransferAction.DvBetween` (the departure and capture log lines), `MoveMath`/snapshot code. The fuel charge and the planners agree with each other (both flat), so a coplanar burn costs the right Δv; a plane change is under-charged. The fix belongs in the OrbitalMath repo (`GetStateVectors` velocity), then `tools/update-orbitalmath.sh`; after it, the flat/3D split above can go.

### BoxWidths: a hull a little taller round a cargo hold comes out 10% wider

2026-12-23, job tests-luna-check-1223. `ShipSceneBuilder.BoxWidths` skips the top-corner widening when the hold box's top does not fit under the hull (`top <= 1e-3`) and lowers the roof instead. Once it just fits, the widening goes straight to its cap (`BoxTopWiden`, x1.1). The stock Freighter crossed that line with 031b2d297: 0.24 m deeper, 0.92 m wider (9.56 to 10.48 m half-width). If the jump shows on the model, the widening could rise smoothly from 0 at the threshold. That would change hull shapes, so it is left alone.

### The determinism scan flags four seeded Random sites (fixed)

2026-12-23, job doom-alert-luna-economy-1223. With the CommsBriefings Guid gone, `DeterministicGenerationTests.Engine_HasNoUnseededRandomnessOutsideTheKnownSites` still fails on `Colonies/ColonySites.cs:134`, `Factions/Ai/FactionAi.cs:135` and `Factions/Ai/PirateSpawner.cs:42` (all `new Random(<seed from MasterSeed or ids>)`, so seeded, but the scan matches `new Random(`) and `Damage/DamageEngineAutoTuner.cs:136` (`DateTime.UtcNow` as a measured time stamp). They need adding to the test's known list with a reason, or switching to the game's seeded generator.

### Two more focused tests are stale against the Early Tech and company data

2026-12-23, job doom-alert-luna-economy-1223. Besides the ones in "Thirteen power and early-tech tests", `MultiFactionEarthPhase7aTests.Luna_HasFarmsAndAHundredEightyDaysOfGapStock` expects 2 farms at 2 t a day (Luna has four since early-tech-campaign-1222, 8,000) and `NpcLabsIndustryTests.ACharter_StartsWithASmallConstructionSite_ALab_AndTheFacilityItsOutputNeeds("food", ...)` finds two lab entities where it expects one. Neither touches this job's code. Not looked into further.

### Multi-level Newtonian transfers: what we left out

2026-12-23, job orbitalmath-multisoi-1223. If we want cheaper moon departures, the climb could burn at the planet's periapsis (Oberth): fall from Luna to low Earth orbit, then burn there. We estimate Luna to Ellie would save about 1.5 to 2 km/s on today's 9.8 to 11 km/s, at the cost of a second planned burn inside Earth's sphere. A multi-level plan is not offered on the porkchop: picked cells replan through `PlanFromWindow`, which flies one level only, so `CanPick` is false and a pick falls back to the best window. Chains deeper than two spheres on a side are refused. Phobos and Deimos have no usable sphere (smaller than the moon), so Newtonian Earth to Phobos still reads "target is under a different SOI parent". The way there is Move To Mars, then Move To Phobos inside Mars's sphere. We did not test that pair in this job.

### A company's construction hold does not raise MarketMin above its kit stock

2026-12-23, job industry-v2-followups-1223. `NpcGeoPlan.TryQueueBuild` asks the market for a missing input through `FactionSpawner.RequestHold`, which issues `SetStockRangeCommand` with MarketMin = max(existing, hold) but keeps the existing rule's Max. When the kit holds less than the hold, the command leaves MarketMin at the kit's amount, so no buy-and-hold row covers the lab. Our guess is that `StockRules.SetRange` refuses it, either `RangeRefusal` for a market max below the market min or `FillRefusal`; we did not pin down which. Seen with power harness and control units before the kits were raised to cover a lab (`NpcLabsIndustryTests.ACharteredCompany_ShortOfMaterials_QueuesNothing_AndAsksTheMarket`). Check the command's refusal in `RequestHold` first.

### DevBranch test pass 1223: what was fixed, what needs Jon, what is still open

2026-12-23, job devbranch-tests-1223, at DevBranch `077b2aabc`. Code and data fixed: `EnergySolarGenProcessor` skips a ship destroyed earlier in the step (its energy interrupt fired after its datablobs were gone: about ten combat tests threw `KeyNotFound EnergyGenAbilityDB`); `GameProjector.ToThrustView` with a null design (seated-captain orders), `ContactOf` asking `HasSensorContact` before `GetSensorContacts` (viewer -1); `MagazineAtb` loads a saved bool `Ejectable` through a private `[JsonConstructor]`; `ColonySites`, `FactionAi` and `PirateSpawner` draw from `Pcg32Random`/`SeedTree` (the rolls differ from the old `System.Random` ones, still seeded); the damage auto-tuner's time stamp is on the scan's known list; every client slider goes through `DotSlider` (the replay's play-time and zoom sliders keep a log scale via `SliderDoubleLog`); `Ship Launch Mass` is Higher-is-better; `EnergyPricing.ReferenceHauler` 52,245 kg (the live miner); the Early Tech Lunar Prospector has 3 bunks for its 3 crew. Tests brought up to date with the data and code of 19-23 Dec: crew berths and Starship life support, research category counts, Luna's four farms, Earth company crew (sensor crew formula, Launch Complex gone), prefab power (solar day and night), the captain portrait (Early Tech's captain starts ashore), the missile thrust line (seen from above), the pinned-slot relayout (beads on a string), shuttlebay solids (stand the bay's height), the warp life-support warning (kW per crew set by the test).

Needs Jon (not changed):
- `QuickstartEarthColony_HasALogisticsOffice`: the 85 t starting slip (15 Nov) is smaller than the stock Freighter (86.9 t), Tanker (109 t), Gunship (131 t) and Dropship (134 t).
- `WarpTechStart_WarpShipsHaveAJumpDrive_...` ("Serial Peacemaker"): Jump Drive 1k carries 100 t of hull; the gunship, dropship and tanker are heavier since the 72 t reactor (17 Dec).
- The Flashpoint missile tests (see "Ceres fight: point defence shoots down every missile"): `MidCombatSave_WhileMissilesLaunch` and `_WithMissilesInFlight`, `SolFlashpoint_LaunchedInterceptors_...`, `MissileTrajectory_OnTheMap_...` (6 icons, wants over 50), `LauncherThatCeasedFire_...` ("a missile targets Medina"), `MissilesAreDrawnWhereTheEngineHasThem_AfterALongTick`, `FirstSecond_...` (Medina's fire controls target the MCRN Donnager and six have no target at 1 s; the start gives every fire control a target, nearest first).

Still open, not looked into far:
- `NpcLabsIndustryTests.ACharter_...("food", ...)`: the food company gets two lab entities (both ResearcherDB, one owner); the other kits get one.
- `CeresDirectOfferTests.FullDepot_SellsTheWholeHoldToTheNextOffice`: the ship's active goal is MineAsteroids (DestEntityId -1) and its hold has no iron after the test's setup.
- `SaveFormatTests.AGzipSave_RunsTheUnlockRecheck_...`: the load takes 20 entity ids (1299 to 1319).
- `ReplayDeterminismTests.ThreadedRun_EqualsSingleThreadedRun`: the threaded run hands out 20 more cargoable ids (nextCargo 25891 against 25871); everything else matches.
- `ComponentDesigner` test `SetValueFromInput_ParsesInvariantDecimal_...`: a NullReferenceException; the catch at `ComponentDesigner.SetAttributes` calls `arg.GetType()` on a null constructor argument, which hides the real MissingMethodException.
- `Broadside_ChipsTheCargoHold_...` (Xerxes, Medina): the broadside rod at the hold's centre leaves the hold untouched (1.0).
- `ArmorBreachProjectionTests.PlateIds...` (armor.5.0 below its block) and `MapOutlineSnapshotTests.ShipsCarryTheirHullOutline_...` (a Pella-class Raider Other part protrudes at (35.64, -0.55)).

- Loads take 20 entity ids (1295 to 1315 on a fresh warp-tech game): `ALoad_TakesNoEntityIds`, `SaveToFile_WritesGzip_...`, `AnOldPlainJsonSave_StillLoads_...` and `AGzipSave_RunsTheUnlockRecheck_...` all fail on it, and probably `SaveLoadThenContinue_EqualsContinuingWithoutTheSave` and the threaded run's 20 extra cargoable ids too. One cause to find.
- Tech tree: `TheTree_HasNoCycle_...` (`tech-compressed-air` hangs under no foundation or weapon root), `TheRoots_AreTheSevenFoundations_...`, `EveryStaticTech_IsInADefinedCategory_...` ("Designs has no static tech; the weapon categories stay empty") and `RollWeights_...` (sensors 4, wants 3), likely from the 21-22 Dec launcher and detector techs.
- Missiles and strikes: `LaunchMissile_GivesTheMissileTheLaunchersRealVelocity_...`, `TheBrake_IsTheDesignsChoice_...`, `GuidanceTick_BusReleasesLiveMissiles_...` (4, wants 2), `AStrikeTime_LaunchesNow_...` (the colony is not struck), `SaveAndLoad_KeepsEachLaunchersMissile` (the `Ejectable` bool, fixed by the `MagazineAtb` constructor; not rerun).
- Others seen once on the unmodified branch: `EarthSlice_HasTheSeaOfTheImpactPoint_NoneOnLand`, `CaptainMove_WritesTheGoalAndEachAction_AndSurvivesSave` (NRE, likely the null-design `ToThrustView`, fixed; not rerun), `ColonyShipDiff_MountsTheBayWhenItIsInCargo`, three determinism tests that compare whole saves (`AfterAPreview_...`, `TwoRunsWithoutAnyPreview_...`, `GeneratingInThisLoadContext_...`), `FirstPlanetScan_...`, `EarthColony_RoundTripsTheSavedGame`, `SimpleBurn_Capture_OnAClockwiseOrbit_...`, the two active-sensor echo tests (13.6, wants 16 for half the range), `TheCreatures_LeaveAWrecksCargo_ForSalvors`, `ANewDesign_IsAPrototype_UntilItsDesignResearchIsDone`, `AnOldSave_WithoutASeedTree_...` (its save file is not in the repo) and `ZoneMassesMatchResourceCostForEveryTemplate` (prefab-power silicon, noted before).

### Tests that lag the industry data on IndustryReworkBranch

2026-12-23, merge of DevBranch `b3c347f8a` into IndustryReworkBranch `6d0374c88`. These fail with the same values at `6d0374c88` alone, and all but the first two pass at `b3c347f8a`, so their expected values predate the industry work: `ACharter_StartsWithASmallConstructionSite_...("food", ...)` and `WarpTechStart_WarpShipsHaveAJumpDrive_...` (both also fail on DevBranch, noted above); six of `EarlyTechPowerSizingTests` (every demand is about 0.6 MW over its range); `EarlyStart_` and `WarpStart_PlayerEarth_ChainsOnDayOne` (one job, wants more); `BothStarts_PlaceThreeBlocsOnEarth_...` (Early Tech crew 7,113, wants 5,525); `StockPrefabWarehouse_KeepsItsCosts` (now built from facility parts). `OutpostsStartOnCrates_AndOnlyLunaAndCeresKeepCityHall` fails on `default-design-warehouse-luna`, added by `1c257af1f`; it was not rerun on the parents. The chaining two may be a real change in what the head queues: look before changing the number.

### Seven more tests fail at IndustryReworkBranch `ee1ddc2f3`, before the industry polish pass

2026-12-23, job industry-polish-1223. Run on an untouched export of `ee1ddc2f3`; the polish pass changes none of them.

- `PrefabAuditTests.EveryStockDesignNamedPrefab_...` and `EveryTemplateNamedPrefab_...`: the Prefab Water Works (`water-works`) has no drop pods.
- `EveryTemplateProperty_DescriptionAndFormulas_...`: the ice harvester's "Water Per Day" description has an unescaped apostrophe ("body's"), so its tooltip does not evaluate.
- `WarpTechPowerSizingTests.Day1Demand_AndFullPotential_...` and `EverythingWorking_IsCovered_...`: demand is about 0.6 MW over the range, as in the Early Tech ones above.
- `MultiFactionEarthPhase4Tests.BlocKits_AndDemandRows_...` (20,000,000, wants 100,000) and `MultiFactionEarthPhase6Tests.Bloc_CollectsTax_...` (3 cr tax, wants 2): expected values from before the tiered water and bloc tax change.
