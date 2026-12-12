# Master plan

The one index of Pulsar4X work. Open plans live in [`plans/`](plans/), reference notes in [`design/`](design/), the bug inbox is [`agent-notes.md`](agent-notes.md). Every plan that is finished was deleted in the 2026-11-01 cleanup. Its not-done items are carried below, so nothing is lost. Originals are in git history.

Rules for this file:
- A plan file is deleted once its work is built and tested. Anything not done goes under "Not done, from deleted plans" before the file goes.
- New plans go in `plans/` as `kebab-case.md`, with a `Status:` line, and get a row in the table below. Reference notes go in `design/`.
- Do not build anything marked "do not build until asked".

## 1. Work queue (in order)

Take the first unfinished item unless told otherwise. Delete an item when it is done.

1. **Pause checkbox fix.** Circularise and survey re-pause every tick while warping. The fix was written and put in `stash@{0}`, which is not in this clone's stash list. Check Jon's other clones before redoing it.
2. **Quickstart blank window.** `MainMenuItems.cs` (~line 54) hides the menu even if `GameLifecycle.Quickstart()` returns null, and `NewGameMenu.QuickstartGame` returns without turning the menu back on. Details in [agent-notes](agent-notes.md#quickstart-failure-leaves-a-blank-window).
3. **A bad industry job stops time.** `IndustryTools.ConstructStuff` throws inside the daily `IndustryProcessor` (about lines 94, 99, 105, 110, 139, 219, 244, 248): missing cargo storage, missing faction, a design not in `IndustryDesigns`, an industry type the line lacks, a recipe summing to 0, an input that is neither cargo nor an internal component. Skip the job and report; do not throw.
4. **Fix the 21 failing tests** (section 5). Several belong to plans that were called done.
5. **Play-test what is built but unplayed:** the Ceres direct offer (commit `61c4a603` says it was never played), the Movement plans in section 2 that say "playing" (including the Lambert porkchop, whose plot has not been clicked), fleet Bootstrap with packages (PR #493), and the colony/fleet windows (never clicked through).
6. **Earth and Luna list markets at price 0.** `OfferStockPlan` posts ask and bid 0. Price finding is a later economy session; see [agent-notes](agent-notes.md#price-finding-is-a-later-economy-session) for the interim numbers. Do not build it in a goals pass.
7. **Group colonies by sphere of influence** in the colonies window, with a player-chosen capital.
8. **Crew quarters and payroll.** Crew quarters, a crew requirement that fits, and payroll. There is no payroll code.
9. **Newtonian SOI capture** ([plan](plans/movement-newtonian-soi-capture.md)). Slices 1–4, 6, and 7 are in and tested (Earth–Luna both ways, one sphere radius, ellipse exit, Jump row hidden, Fleet window refusal and other orbits). Slice 5 can use the Lambert solver from item 10. Do not build slice 5 until asked. A game restart is needed (`SoiTransferAction`, `CanJump`, `PreviewMove`).
10. **Lambert and porkchop** ([plan](plans/movement-lambert-porkchop.md)). Built, playing. UI not play-tested. Solver, scan, planner, and the NavWindow plot are in. A game restart is needed (`TransferWindow`, `MoveOption.Window`, `NavMode.Porkchop`).
11. **Interplanetary Newtonian transfer** ([plan](plans/movement-interplanetary-newtonian.md)). Built, tests pass. UI not play-tested. Earth to Mars: escape, cruise, one mid-course, capture. Warp stays the default when both are feasible. A game restart is needed (`SoiTransferAction` phases, `TransferFromWindowCommand`, `MoveOption.Interplanetary`).
12. **Orders window freeze** ([plan](plans/orders-window-plan-on-click.md)). Built, not played (2026-11-04). A click plans one target; Execute sends it, with mode, timing, and a porkchop. The per-row preview that froze asteroid bands is gone. The jump check and the bootstrap warp-brake test are in. Phobos transfer flights still complete when the departure burn finishes and the arrival burn is dropped. High priority until that arrival is played.

## 2. Open plans (kept)

| Plan | Status |
|---|---|
| [Hit Replay keyframe grid](plans/damage-replay-grid-notes.md) | Built 2026-12-12, tests pass, **not played**. Delete once played. The Hit Replay Viewer plays `ReplayKeyframe` cell grids as a texture under the component overlay; "Load demo grid (dev)" shows a made-up one. Row orientation assumption and material palette inside. Open questions for Jon. |
| [Battery Bank log slider](plans/battery-log-slider.md) | Built, tests pass, **not played**. Delete once played. Ship Battery Bank Mass slider is log scale and snaps to 25 kg, opted in by `"LogScale": true` on the template property. Open questions for Jon. |
| [Designer log-scale sliders](plans/designer-log-sliders.md) | Built 2026-12-11, tests pass, **not played**. Delete once played. A decimal log slider (`SliderDoubleLog`); log scale on 20 whole-number and 25 decimal basemod sliders; 19 decimal sliders that only take whole numbers are now whole-number sliders. Tables of conversions and of the decimals kept. Open questions for Jon. |
| [Playtest fixes 10 Dec 2026](plans/playtest-fixes-20261210.md) | Built, tests pass, **not played**. Delete once played. Designer crash on a locked resource, short money ($1.25M), prototype (P) parts, drag insertion line. Open questions for Jon. |
| [Ship power priority order](plans/ship-power-priority-order.md) | Built 2026-12-11, tests pass, **not played**. Delete once played. The colony's [priority order](plans/power-priority-order.md) for ships: life support and engines pinned first, then Battery discharge, Battery charge and sensors and other loads in a saved, draggable order; the default is the old rule exactly. `SetShipPowerPriorityCommand`, a Priority order section on the ship Power tab. Open questions for Jon. |
| [Ship design: copy on save](plans/ship-design-copy-on-save.md) | Built 2026-12-11, tests pass, **not played**. A prototype ship design is one never built (`DesignVersion` 0, the list's "P"); only a prototype is edited in place, an edit to a built design saves as a copy ("Save as Copy"). Component designs use the same rule: `ComponentDesign.DesignVersion` 0 until its design research is done, then 1; old saves fill it from `LockedCargoGoods`. Open questions for Jon. |
| [Movement: capture ellipse](plans/movement-capture-ellipse.md) | Built, tests pass, **playing** (unplayed). Delete once played. A short tank burns to a bound ellipse, or the captain refuses before the warp. |
| [Movement: warp sustain](plans/movement-warp-sustain.md) | Built, **playing**. Delete once played. Uphill warp is a sustain draw on the same bubble, one speed per leg. |
| [Movement: warp brake](plans/movement-warp-brake.md) | Built, **playing**. Delete once played. Nav quality 1.25 coasts in the destination well and warps back to low orbit, at most three bubbles. A game restart is needed (new class, commander snapshot skill list). |
| [Movement: Newtonian SOI capture](plans/movement-newtonian-soi-capture.md) | In progress. Slices 1–4, 6, and 7 are in and tested. Slice 5 can use the Lambert solver and is still not built. Earth to Luna and back by patched conics, one sphere radius, ellipse exit, Jump row hidden, Fleet window shows a Δv refusal and offers other orbits. |
| [Movement: Lambert and porkchop](plans/movement-lambert-porkchop.md) | Built, **playing**. UI not play-tested. Delete once played. Lambert solver, transfer-window scan, and the NavWindow porkchop. A game restart is needed (`TransferWindow`, `MoveOption.Window`, `NavMode.Porkchop`). |
| [Movement: interplanetary Newtonian](plans/movement-interplanetary-newtonian.md) | Built, tests pass. UI not play-tested. Delete once played. Earth to Mars with no warp: escape, cruise, one mid-course, capture. A game restart is needed (`SoiTransferAction` phases, `TransferFromWindowCommand`). |
| [Orders window: plan on click](plans/orders-window-plan-on-click.md) | Built, not played (2026-11-04). A click plans one target; Execute sends it, with mode, timing, and a porkchop. The per-row preview is gone. Jump check and the bootstrap warp-brake test are in. Phobos transfer flights still complete when the departure burn finishes and the arrival burn is dropped. Do not mark done until that arrival is played. |
| [Ceres: consignment](plans/ceres-consignment.md) | Not started. Do not build until asked. |
| [Stations](plans/stations.md) | Not started. Do not build until asked. Ship refit, its prerequisite, is built. |
| [Industry attribute split](plans/industry-attribute-split.md) | Open note, not a plan. Whether `IndustryAtb` splits into three classes is undecided. |
| [Saved data](plans/saved-data.md) | Open note. Do not build until asked. What the save file should and should not carry. |
| [Office purses](plans/office-purses.md) | Idea. Do not build until asked. No `PurseDB` in code. |
| [Faction grants, later](plans/faction-grants.md) | Stub. Do not build until asked. Colony locations as a separate grant from ships. |
| [Damage system](plans/damage-system.md) | WIP, open. The legacy Complex and VeryComplex sims were removed 2026-12-12 (`damage/ui-settings-cleanup`); beam hits go through `game.Damage` and the "simple" engine. The vision stays for a future engine; the problem list describes the removed code. |
| [Damage core contract](plans/damage-core-contract-notes.md) | Built on `damage/core-contract-simple`: engine abstractions, the "simple" engine, `game.Damage`; beam hits use it. 12 open questions. |
| [Damage: layout wired into the scene](plans/damage-wire-layout-scene-notes.md) | Built on `damage/wire-layout-scene`: `ShipDesign.Layout`, slot inputs from components, scene from layout + shapes + blended materials, tank contents (mixtures). 10 open questions. |
| [Damage: Ship Designer layout UI](plans/damage-designer-layout-ui-notes.md) | Built on `damage/designer-layout-ui`: layout made on create/save, pin/unpin/style/validate API on `ShipDesign`, save command carries style and pins, designer top-down layout editor. 10 open questions. |
| [Damage: hit replay viewer](plans/damage-replay-viewer-notes.md) | Built on `damage/replay-viewer`: scene hash leaves out tank and hold contents; `game.Damage.Replays` (50 recent seen hits, not saved); simple engine records rays; Hit Replay Viewer window (dev tools list, game log button). 8 open questions. |
| [Damage: Missile Designer UI](plans/damage-missile-designer-ui-notes.md) | Built on `damage/missile-designer-ui`: live Missile Designer window (axial stack view with nested-payload slot, warhead/fuze/guidance/engine controls, performance readouts, launcher fit), pure helpers with tests. Not yet checked in the running client; no save until a create-ordnance command exists. 11 open questions. |
| [Damage: MIRV carriers and bomb-pumped lasers](plans/damage-mirv-bpl-notes.md) | Built on `damage/mirv-bpl`, tests pass, **not played**. Submunition bays carry other missile designs (loop, depth 3 and fit checks, carried mass in Δv) and release them as live missiles with a seeded ejection cone, shared over hostile ships; bomb-pumped laser warheads fire X-ray rods as `BeamHit`s through `game.Damage` with spot growth by standoff. Template payload indices fixed. 14 open questions. |
| [Damage: kinetic weapons](plans/damage-kinetics-notes.md) | Built on `damage/kinetics`, tests pass, **not played**: `railgun` and `autocannon` templates (`kinetics.json`), per-gun magazine, cargo reload and railgun capacitor, intercept and spread, salvo entity landing `KineticHit`s through `game.Damage`. No tech unlocks them yet. 12 open questions. |
| [Damage: beam optics](plans/damage-beam-optics-notes.md) | Built on `damage/beam-optics`: `BeamOptics` diffraction spot over range (θ = 1.22 M² λ / D), lasers carry aperture and M² to `BeamHit.BeamRadiusM`, armour reflectivity by wavelength (edge from `PhotonReflectivity`), laser template aperture in metres and a `Spot Radius` readout. 8 open questions. |
| [Damage: point defence / CIWS](plans/damage-point-defence-notes.md) | Built on `damage/point-defence`, tests pass, **not played**. CIWS turret and PD mount templates (`pointdefence.json`), modes Off / Point Defence / Area Defence / Final Defensive Fire, a seeded pass in each guidance tick that shoots down hostile missiles (MIRV darts included) before they detonate or release, urgency order, no overkill, engagement records and a log entry. 12 open questions. |
| [Damage: Sol Flashpoint (Expanse combat test)](plans/damage-expanse-combat-scenario-notes.md) | Built on `damage/expanse-combat-scenario`, tests pass, **not played**. Selectable scenario (UNN / MCRN / OPA entries): three hostile navies, nine classes with railguns, autocannons, lasers, torpedo / MIRV / BPL missiles and PD/CIWS, armed task forces engaged at Ceres on load, reserves at home. Fixes to `AddWeapons`, launching from an emptied stock, and missile fuel/coast. 12 open questions. |
| [Damage: contoured armour and drop snapping](plans/damage-layout-contour-snap-notes.md) | Built on `damage/layout-contour-snap`, tests pass, **not played**. Delete once played. The armour outline hugs each section (`HullContour`: grown internals and the inside part of each straddler, 45° slopes, cut ends, centreline keel), so pinned slots dragged outward stay inside it. Surface and external slots settle onto it, the damage scene lines it with plates, and the solver's fallbacks no longer drop slots on top of others. A dropped slot snaps flush against its neighbour (`LayoutSnap`, Shift for free placement). The designer shows the nose to the left. 10 open questions. |
| [Damage: ordnance rack volumes](plans/damage-ordnance-rack-volumes-notes.md) | Built on `damage/ordnance-rack-volumes`, **not played**. `ordnance-cargo-hold` stows 1 m^3 of missiles per tonne of rack in 2 m^3 of hull (a 2.5 t rack holds about 100 stock missiles); Truman carries 4 magazines for its 2 m^3 MIRVs. Autocannons may now mount on Fore, Port and Starboard, so the Tachi layout passes (open question 1 settled). 6 open questions. |
| [Damage: designer symmetry, mirrored drag, weapons on the armour](plans/damage-designer-symmetry-weapons-notes.md) | Built on `damage/designer-symmetry-weapons`, tests pass, **not played**. Delete once played. Internal rows lay out symmetrically (one centred slot, same-design pairs mirrored); a lone odd slot off the centreline no longer warns. Dragging one of a pair moves its twin live to the mirror (Shift: alone, no snap). A dropped weapon snaps onto the armour line. Arrow keys nudge the selected slot 0.25 m (Ctrl 0.05 m), twin mirrored. Weapon volumes are now a mount's bulk density (railgun /150, autocannon and launcher /200, laser, PD and CIWS /250), so a railgun is metres long. 4 open questions. |
| [Damage: crew requirements sanity pass](plans/damage-crew-requirements-notes.md) | Built on `damage/crew-requirements`, tests pass, **not played**. Ship-part crew is now a handful each: PD/CIWS 41 to 50 crew → 2, a 20 t magazine 20 → 1, fire control 4 → 1, and reactors and warp drives are on `0.01 x mass^0.7`. Expanse warships need 13 to 46 crew, down from 79 to 489. Every one has the bunks: the Skiff and Tachi each get one more crew quarters. 4 open questions. |
| [Damage: solar wings and turned armour slots](plans/damage-solar-autorotate-notes.md) | Built on `damage/solar-autorotate`, tests pass, **not played**. Delete once played. Solar arrays sit flush on the flanks as mirrored wings: Sensor Sat's third panel was 13 m out and the gunship's floated over the nose, because the panel's 180° clear arc was clamped to an 89° cone (now 0) and short hulls had no room along the side. Exposed slots turn to point out of their armour face in auto-layout and on drop-snap; twins take the mirrored turn (gun 90/270, panel 0/180). The validator reads the face from the contour. 5 open questions. |
| [Damage: combat map fixes](plans/damage-combat-map-fixes-notes.md) | Built on `damage/combat-map-fixes`, tests pass, **not played**. Delete once played. From Jon's Sol Flashpoint 1-hour step: sensor scans no longer double every scan time (a 1-hour step at Ceres went from never finishing to 5 s); missiles that have passed their target in Terminal self-destruct; lasers aim along the line of sight and draw from firer to target as they are now; missile hyperbolas no longer spike to the parent's centre. 3 open questions. |
| [Damage: combat in ship logs](plans/damage-ship-combat-logs-notes.md) | Built on `damage/ship-combat-logs`, focused tests pass, **not played**. Ship logs get fire lines (missiles, beams, guns; bursts merged on one line), missile reports back to the launcher (hit, detonated, released, shot down, lost target, expired, missed) and hits taken with a Replay button that opens the Hit Replay Viewer on that hit. 5 open questions. |
| [Crate-able vs site-only designs](plans/crate-vs-site-only-designs.md) | Open items carried from the out-of-repo bootstrap plan. |
| [Scenario creator](plans/scenario-creator.md) | Slices 1–5 built 2026-12-05 (shell, save/load, listing, race builder, portrait picker, randomise, save and play); slice 6 (multiplayer) is later and needs its own plan. Plan written 2026-12-05 (backlog item 20). A separate window opened from New game: a race builder limited to the existing `SpeciesBlueprint` fields, a portrait-pack picker, seeded randomise, and save/load to `<app data>/Scenarios` so the scenario shows in the New game list. Six slices; slice 1 is the shell plus headless save/load tests. No engine changes needed. |
| [Unexplored star label](plans/unexplored-star-label.md) | Plan only, waiting on design questions. "Leads to an unexplored star" for a surveyed stub jump point; a stub lasts one step today. |
| [Fuel tank merge](plans/fuel-tank-merge.md) | Backlog item 25, engine and data part. Engine and data built 2026-12-07. One `fuel-tank` template with linked volume and radius, a shell material dropdown, carbon fibre, old ids through `FormerIds`. The designer widget is Uxie's, later. |
| [Legacy fuel tank removal](plans/legacy-fuel-tank-removal.md) | Built 2026-12-11, **not played**. The two legacy shells are gone; old ids and legacy shell values load as stainless steel of the same size (saves patched on load). Starting tanks and ships are heavier (table in the plan); two tests that pin the old starting masses fail on purpose. Open questions for Jon. |
| [Obsolete designs](plans/obsolete-designs.md) | Backlog item 32. Slice 1 (engine flag, commands, saves, refusing new production) built 2026-12-06; slice 2 (UI toggles and hide-obsolete filters) built 2026-12-07; slice 3 (refit, upgrade, Components window and bootstrap filters, refit and upgrade refusal, designer warning) built 2026-12-07. Automatic removal (daily sweep, Jon's rule of 2026-12-07) built 2026-12-07. |
| [Separate jump drive](plans/jump-drive.md) | Backlog item 19. Plan 2026-12-07, being built with placeholder numbers. Own component, ability and tech beside warp; gates jumps, the projector and the route planners; energy per jump scales with hull mass; old saves keep jumping. Has "Defaults for Jon", open questions and Tweaker flags. |
| [The Thrumbrood](plans/thrumbrood.md) | Backlog item 18. Engine plan 2026-12-07. Creatures are ships with a `ThrumbroodDB` (stage, growth, organs). Slice 1 (queen, spawning, growth, 12 evolution triggers, new-queen growth) built 2026-12-07. Slice 2 (organs as real components scaled by organ mass, queen's reserve from solar with distance fall-off) and slow asteroid eating (mandibles, minerals really removed) built 2026-12-07, with placeholder numbers. Slices 4–6 listed. Has open questions for Jon, Tweaker flags and Kepler needs (travelling to asteroids, ion-drive resize). Nothing seeds them in any scenario yet. |
| [Regolith as a by-product](plans/regolith-byproduct.md) | Plan 2026-12-07; decisions 1–11 built 2026-12-09: Regolith Mine retired (obsolete on load), regolith a 0.25 by-product of crust ores, Regolith Sifting on the refinery line, by-product overflow discarded, auto-sift above IndustryMax, Earth's free water follows the water IndustryMax. Water supply (12–16) parked for a water redesign. Has "Open questions from the build" (17–29). |
| [Assets valuation](plans/assets-valuation.md) | Backlog item 23. Run 1 (engine `FactionAppraisal`, Api `AssetsValuationView`, projector fill, tests) built 2026-12-07; run 2 (ledger window "Assets valuation" section, scenario creator "Score the start") built 2026-12-07. Build cost = embodied energy x credits per kWh; population shown, not valued. v2 (Jon, 7 Dec): run 1 (build + market values, accrual bank, hulls/part-built jobs/magazines, tech = research energy x 1.5, EmbodiedEnergy lock) built 2026-12-07; run 2 (UI: "$build ($market)" rows, In production, bank liabilities, background start rescore, built obsolete crates in the bootstrap picker) built 2026-12-07. Has an "Open for Jon" list. |
| [Canopus / Arrakis spice](plans/canopus-spice.md) | Backlog item 17. Plan 2026-12-07; slice 1 (pack 8 jumps from Sol, spice deposit hidden until L2, survey-gated tech, harvester, worm output loss, satisfaction bonus) built 2026-12-07 with placeholder numbers; slice 3 (UI: deposits, mining, warehouse, designer, colony spice and worm rows) built 2026-12-09. Not in any shipped scenario until Jon answers open question 1. |
| [Long-game data retention](plans/data-retention.md) | Backlog item 10. Audit and plan 2026-12-07: ranked list of what grows over a long game, tiered downsampling rules, Uxie-area ledger proposals, "Open questions for Jon". First step (shared `TieredHistory` buffer adopted for colony power history, event-log retention per type, settings on `GameSettings.Retention`) built 2026-12-07, `DataRetentionTests`. Market history, ship logs and sensor contacts are next steps, waiting for Jon. |
| [Research categories](plans/research-categories.md) | Proposal 9 Dec 2026, Jon's answers built 2026-12-10: bonus rounding fix, Mining and Power & Energy categories, survey to Sensors, jump points to Propulsion, academy to Administration & Training, the three mineral group techs with bloc starts, weighted scientist roll, UI lists only categories with a tech. Has "Open questions from the build". |
| [Ledger merging and retention](plans/ledger-retention.md) | Proposal only (2026-12-09). Do not build until Jon answers. Merge rows on day, category, description and direction; keep 90 days of rows, then monthly and yearly summed tiers; push recent rows plus totals and page older rows through the Api. 8 questions. |

"Do not build until asked" also covers: "logistics plan 13" (any new logistics plan after the deleted 1–12), colony-administrator personality and bids, price finding, and the economy items in section 4.

## 3. Reference notes (`design/`)

| Note | What it is |
|---|---|
| [Agents and goals](design/agents-and-goals.md) | Goals, actions, agents, pipeline. Its TODO list is the open list for goals. |
| [Colony administrator](design/colony-administrator.md) | Notes only. Do not build personality, bids or construction from it. |
| [Colony bootstrap and sealed shipments](design/colony-bootstrap-and-shipments.md) | The built rules for the `BootstrapColony` goal, the fleet `Bootstrap` order, packages and sealed shipments. |
| [Market and stance](design/market-and-stance.md) | Stance, market book, settlement. Partly superseded by `FactionGrants` (2026-10-15). |
| [Industry overview](design/industry-overview.md) | What the industry code does today, and the processor work still open. |
| [Determinism](design/determinism.md) | Seeded randomness rules, the RNG audit, and the known limits (save/load stream position, threaded runs). |
| [Balance](design/balance.md) | Costs, time and propulsion philosophy. Do not retune until asked. |
| [API layer](design/api-layer.md) | `Pulsar4X.Api` design. Phases 1–6 built; phase 7 is open (section 4). |

Code-adjacent note left where it is: [`NewtonManuvers.txt`](../Pulsar4X.Client/Rendering/ManuverNodes/NewtonManuvers.txt) (Newton maneuvers). Not touched because it is a `.txt` design note next to the code it describes. (`HowDamageWorks.txt` went with the legacy damage sim on 2026-12-12.)

## 4. Not done, from deleted plans

Every plan below was built and tested, then deleted. These are its leftovers, so a new plan can pick them up. All of these are "do not build until asked".

**Economy and trade (old logistics plans 1–12, `survey-charts`, `move-own-goods`, `sealed-shipments`)**
- Stance: treaties, wars, opinion, a stance UI.
- Settlement: destination choice, reservations, refund on cancel.
- Colony market orders: sector-wide orders, population consumption, an admin skill curve, a policy editor.
- Market bars: price history, a galaxy-wide market browser.
- Independent trader: several goods per hold, NPC merchants, fuel in the route score.
- Owned freight: friendly hauling, multi-stop loops.
- Inter-system routes: jump fuel, a standing circuit, foreign markets on the galaxy map.
- Autonomous pick: **refuel interrupt and restore** (`ShouldInterruptForRefuel` swapping Active and keeping Given), skill bias.
- Fleet trade: a convoy that jumps, sibling-cancel.
- Colony supply: a governor entity, sector width, population consumption, admin XP, a member list.
- Offer stock: catalog price, restoring the offer-stock job after a supply order, an office gained later.
- Sealed shipments: cancel after loading, refund on ship destruction, a computed freight tariff, a hauler that interrupts work it is already doing.
- Survey charts: a courier item, a bid or contract for a survey, admin pricing intel, a system bundle, a jump-tag destination toggle, auto-buy under a budget, other intel kinds.
- Bootstrap: factory production at the source when crates are not in stock; the open items in [crate-vs-site-only-designs](plans/crate-vs-site-only-designs.md).
- Ceres (plans 1–5 built): the [consignment](plans/ceres-consignment.md) plan, the direct-offer play-test (queue item 5), and the price items in queue item 6.

**Industry (refine, mine, construction, yard, refit, prefab facilities)**
- Asteroid mining: a hauler that meets the miner, a cache on the rock, moons, a one-jump search, higher tech, a mineral filter, skill and claims. Six `AsteroidMineTests` fail (section 5).
- Refining: population use, a preferred fuel, a catalog price.
- Processor work (full text in [industry overview](design/industry-overview.md)): `ConstructStuff` throws (queue item 3); `OutputAmount` disagrees with `RunMarketPlan`'s `Max − stock` completion count, to fix before a second producer uses `AutoProduce`; `IndustryOrder2.Clone`, `QueueShipRefitOrder.Clone` and four construction-queue order `Clone` methods throw `NotImplementedException` (nothing calls them today); `MiningDB`'s copy constructor does not copy the rate dictionaries; `InstallationsDB` employment is unused.
- Prefab and site facilities (built 2026-11-02, plan deleted): left out were a locked range widget, a combo of live planets, ship-part balance, academy / admin / launch retunes, widening crates already built. Details in [industry overview](design/industry-overview.md).
- Stations are the next industry slice ([plan](plans/stations.md)). Attribute split: [note](plans/industry-attribute-split.md).

**Movement and engine**
- Movement "Out" list (all three movement plans): delete `CreateCommandEZ`, split the arrival burn, a tanker, power reroute, the pause-checkbox stash (queue item 1). Dead orbit helpers.
- Save and load (`01-round-trip`, `02-work-in-progress` built): the **crash-save** half of the fault dialog ([agent-notes](agent-notes.md#a-processor-fault-stops-the-clock-quietly--the-dialog-is-in-the-crash-save-is-not)); restoring open windows, selection, camera and SM mode; Player, passwords and access checks on Connect. Smaller save-file clean-up is in [saved-data](plans/saved-data.md).

**People and agents**
- Officers and span (built): a second chair on the fleet bridge, commissioning an ensign, crew training, a warship/merchant track, admiral ranks, scientists, administrators, personality and bids.
- Agent log (built): archiving old lines, printing why a weight won, rewriting planner messages, a log on the entity card.
- Agent wakes (built): nothing left.
- [Agents and goals](design/agents-and-goals.md) TODO list: translator feedback, projecting goals into the UI, `GoalsDB.Clone` copying `GivenGoal`, `CanPerform`, fleet-fail sibling cancel, a real `CanAccept`.
- [Colony administrator](design/colony-administrator.md) open list: the bid number, whether a player edit sticks, Patience and Specialization effects, Greed→Patience weights; build order personality → Luna civilian → bid pass → construction that spends cargo.

**Movement plumbing** (old `movement-issues` handoff note, built and tested, deleted 2026-11-02; the note never lived in the repo, it came from Jon's laptop)
- Done in code: goal-tagged finished actions no longer mask the lane (`ActionQueueProcessorTests`); `NavSequenceProcessor` removed; `Clone()` on every movement action (`MovementActionCloneTests`); arrival parks instead of throwing; a warp survives save and load; a short-ΔV burn fails the action and the goal; `EntityAction.Goal` is gone and only `ParentGoalId` links an action to its goal; the `NameDB` lookup and `StartNonNewtTranslation` return value are gone; the warp now queues a `CirculariseAction` for the capture burn. Plan 3 removed both `InterPlanetaryHohmann` copies and `OrbitalMath.HohmannOE2` (no caller; `Hohmann2` stays). `ScheduleSOIEntry` now uses the band prefilter, the conservative step, and a horizon rescan.
- Not done: no test that a two-action plan (warp, then circularise) runs to the end on its own; `WarpMoveAction.CreateCommand` is still used by `CommandTranslator` (insertion point path) and `CreateCommandEZ` still throws if the target is already thrusting (deleting it is "Out", above); `WarpMoveProcessor.SetOrbitHereFullNewt` is never called, `NewtonThrustAction.Thrust90ToTargetCmd` is only used by a clone test, `InterceptCalcs.FTLIntercept` has no caller; `StrictNewtonion` still picks between a free teleport into orbit and a burn inside `WarpMoveProcessor`; turning loads off or a rescue for a ship that cannot charge, a commander refusing a move, and a tanker are "Later". Plan 1 slice 6 is in: one sphere radius (`Entity.GetSOI_m`), and a bound ellipse whose apoapsis crosses that sphere schedules an exit.

**Early Tech Start decisions (Jon, 2026-11-03):** the start ship is `Starship I` (design `early-ship-design-starship`: three Raptors, 1,197 t methalox, Δv 13.6 km/s, Earth to Mars about 5.6 km/s), and the Newton Tug stays in the mod as a design only. Warp is the default on interplanetary legs, and a faster-option calculation is future work. A short tank is refused, with the refusal and alternative orbits shown in the Fleet window Orders tab.

**Agent goal weighting** (old `weighting-vertical-slice` note, also from the laptop, deleted 2026-11-02)
- Built: `GoalRoles` (Drive, Task, Stance), `FuelSituation`, `GoalWeighting`, `RefuelShipPlanner`, `CargoTransferOrder.CreateRefuelPair`; the plans call `GoalWeighting.ShouldInterruptForRefuel`, and `AgentProcessor` calls `PickAutonomousTask`.
- Not done: a goal stack and resume after an interrupt (same item as the refuel interrupt in the economy list above); `MovePlanner` prepending a refuel stop to a survey; a tanker that moves to the needy ship; the four acceptance checks have no dedicated test (nothing in `Pulsar4X.Tests` names `GoalWeighting`, `FuelSituation` or `RefuelShipPlanner`).

**Client**
- Colony and fleet windows are built but were not clicked through; grouping colonies by sphere of influence is queue item 7.

**API layer** ([design](design/api-layer.md)): phase 7 `MultiplayerAdapter` and `Pulsar4X.Server.Host`; naive faction selection on connect; geo and grav completion staleness; the designer data in-process bridge; procedural bodies lack `GeoSurveyableDB`; two `PositionDB` classes.

**Balance** ([balance](design/balance.md)): its "Still off" list is not a work order.

## 5. Known failing tests

21 fail, 948 pass (969 total, including the new `PrefabFacilitiesTests`), on `docs-plan-cleanup` over `origin/DevBranch` at 3a423fb3. The same 21 fail as before the facility balance pass; it changed none of them. Run from outside the repo with `DOTNET_ROLL_FORWARD=LatestMajor`, full path to `Pulsar4X.Tests.csproj`.

| Tests | Count | Plan they came from |
|---|---|---|
| `TestEccHypAnomalyCalcs` and `TestingVariableKeplerConversions`, the four hyperbolic `OrbitFuzzTesting` cases each | 8 | Orbit maths, old |
| `AsteroidMineTests`: `Fleet_ParcelsOneRockPerShip`, `FullHold_ReturnsToTheOwnedColonyCloserInTime`, `OwnedColonyBeatsACloserFriendlyBuyer`, `ParkedOneDay_MovesOre_AndKeepsTheClockRunning`, `SecondShip_DoesNotTakeTheFirstShipsRock`, `SurveyedAsteroid_GetsAMineOrder_OtherBodiesDoNot` | 6 | mine-asteroids |
| `InterSystemRouteTests`: `KnownJump_FirstActionsTargetTheGate`, `Freighter_KnownJump_FirstActionsTargetTheGate`, `UnknownSystem_IsNotChosen` | 3 | inter-system routes |
| `TradePlannerTests.AfterTheBuy_TheNextPlanMovesTowardMars_AndKeepsThePair`, `FreighterPlannerTests.AfterTheLoad_TheNextPlanMovesTowardTheBuyer` | 2 | independent trader, owned freight |
| `ColonyMarketOrderTests.Prune_RunMarket_RequiresALogisticsOffice` | 1 | colony market orders |
| `OfficersAndSpanTests.Span_ClipsSurveyAndHaul_EmptyChairRejectsMoveGoods_PlotIsNotSpanned` | 1 | officers-and-span |

The plans claimed these passed. Treat them as regressions to look into, not as failures of the deleted plans' features.
