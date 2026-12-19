# All in on the 3D damage model

Status: plan 2026-12-16 (job all-in-3d, branch `all-in-3d` from DamageBranch 106b9a034). Phases are done in order; each is committed on its own. The "Progress" line under each phase says what is built.

Jon's direction (16 Dec): go all in on DamageSim3D and shape ship design around it. SandSim leaves the ship damage chain, the simple model stays only as a hidden fast path, gas and fire are on, fire no longer takes mass off a ship, structure burns per material, tanks are sized from the inside out, a magazine cook-off can destroy the ship (with an ejectable magazine option), the designer gets angled hull faces and a sturdier auto layout, the material and component data get one source of truth, and the Tanker, Freighter and Miner are fixed.

Rules kept: `lib/SandSim` and `lib/DamageSim3D` are not edited by hand. A wrapper change goes on a new branch `all-in-3d` of the DamageSim3D wrapper (from `ds3d-feedback`, 2ddea04) and comes in through `tools/update-damagesim3d.sh`. Engine needs are requests for Marie. The `mod-data-cleanup` branch (mod ids, `CoreIds`, `Roles`, `Better`) is not touched; phase E avoids its files' lines where it can.

## Phase A. Damage chain, gas on, fire keeps mass, per-material burn

Goal:
- SandSim is no longer a ship engine. `DamageEngineRegistry.DefaultEngineId` is DamageSim3D, else simple. A saved "sandsim" is read as the default (`ShipEngineId`). The Settings window lists only player engines (not SandSim, not simple, unless simple is all there is). SandSim stays loaded: colony impact sections ask for it by id (`ColonyImpact.SectionEngineId`), so the vendored lib cannot be dropped yet.
- Simple is a hidden fast path: a hit the engine fails or cannot handle (as before), out-of-view NPC fights when the hidden `UseSimpleForOutOfViewNpcCombat` is set (its checkbox is gone), and hits past a per-step budget (`GameSettings.DetailedDamageHitsPerStep`, default 48, hidden; player-side hits first, then visible ones, then the rest, in queue order; counted in hits, so deterministic).
- Gas and fire on by default: `GasAndFireInNpcOnlyCombat` defaults to true.
- Fire keeps mass: `StructureLost` is counted in `DamageApplication.StructureLostKg` and logged, never taken off `MassDry`.
- Per-material burn: a zone's structure is one block per PartMat material (its own mass, its own plain profile), cut along the zone by volume share as a bipropellant's contents are, instead of one `composite:` blend. Aluminium then burns as aluminium; plastic is its own block (the engine burns only a metal per module: request for Marie).

Files: `GameEngine/Damage/DamageEngineRegistry.cs`, `DamageService.cs`, `DamageResultApplier.cs`, `ShipSceneBuilder.cs`, `GameEngine/Engine/GameSettings.cs`, `Pulsar4X.Client.Host/GameLifecycle.cs`, `Pulsar4X.Client/State/GameLifecycle.cs`, `Pulsar4X.Client/Interface/Menus/SettingsWindow.cs`.

Tests: `DamageEngineChainTests` (new: default, saved sandsim, budget), `DamageSim3DPluginTests`, `ShipSceneBuilderLayoutTests`, `DamageParallelResolveTests`, `MaterialKeysTests`.

## Phase B. Tanks from the inside out, `ntp`

Goal: a tank's store volume is the hollow inside it; the wall is built around it, so the component's volume and dry mass grow by the wall. The fuel-tank template's `Tank Radius` becomes the inner radius, the component `Volume` is the outer sphere and `Dry Weight` uses outer³ − inner³. In 3D, `ZoneSolids.Heights` sizes a component with a contents zone so the contents solid holds the store's volume (`CargoStorageAtb.MaxVolume`) and the shell takes the rest of the design volume. Other stores with a shell (cargo holds, magazines) get the same rule through the same path. `ntp`'s `VolumePerUnit` follows its `lh2` PartMat (70.85 kg/m³), so stores and 3D contents agree (an `ntp` tank holds about a fifth of the mass it did: a gameplay change Jon asked for).

Files: `GameData/basemod/TemplateFiles/installations.json` (fuel-tank), `materials.json` (`ntp`), `GameEngine/Damage/ZoneSolids.cs`, `ShipSceneBuilder.cs`.

Tests: `ZoneSolids`/scene tests (new: a full stock tank's contents solid holds its store), fuel tank template tests, `DamageSim3DPluginTests`.

## Phase C. Magazine cook-off and ejectable magazines

Goal: a magazine (an `ordnance-storage` hold) holding warheads that is destroyed cooks off: the explosives in it go off as one blast at the magazine, resolved by the ship's engine as a follow-up hit, which can destroy the whole ship. The ordnance's TNT comes from its payload attributes. A new designer checkbox on the magazine, "Ejectable" (tech `tech-ejectable-magazines`), adds blow-out rails: more mass and volume for the same racks. An ejectable magazine that is destroyed is thrown clear with its load: no blast aboard, the ordnance lost. Players choose between several small magazines and one big one.

Files: `GameData/basemod/TemplateFiles/ordnance.json`, `techs.json`, new `GameEngine/Damage/MagazineCookOff.cs`, `DamageService.cs`, attribute for the option.

Tests: `MagazineCookOffTests` (new: cook-off on DamageSim3D and simple, ejectable thrown clear, TNT from payloads).

## Phase D. Designer angles and a sturdier auto layout

Goal: angled hull faces. A layout style gets `SideSlopeDeg` (the plan fall-off of the hull, 45° today) and a `Taper` end with `NoseTaperDeg`/`SternTaperDeg` (a straight wedge). `HullContour` uses tan(slope) where it used 1. DamageSim3D builds its stations from the outline, so its hull and the 3D plates follow. Then survey the auto layout, list its problems and fix the ones that can be fixed safely (see "Auto-layout issues" below, filled in when built).

Files: `GameEngine/Ships/Layout/LayoutStyle.cs`, `HullContour.cs`, `AutoLayoutSolver.cs`, `LayoutValidator.cs`, designer style panel.

Tests: `HullContourTests`, `HullEndShapeTests`, `AutoLayoutSolverTests`, `LayoutValidatorTests`, `LayoutStyleTests`, `SolarAutoRotateTests`.

## Phase E. Data tidy

Goal: one source of truth. Armour density comes from its resource's PartMat (`armor.json` `Density` disagrees: stainless 7900 against 8000, plastic 1175 against 1410); the field goes, or is read nowhere. RP-1 and `fissile-fuels` mass per volume follow their PartMats if Jon agrees (open question; RP-1 is 3 % off). Nothing that `mod-data-cleanup` changes (ids, `Roles`, `Better`) is touched.

Files: `GameData/basemod/TemplateFiles/armor.json`, armour blueprint code.

Tests: armour/material tests, `ShipSceneBuilderLayoutTests`.

## Phase F. Stock designs: Tanker, Freighter, Miner

Goal: the Tanker and Freighter carry one 5000 m³ shuttlebay that straddles one side and makes the hull lopsided. Give them a smaller pair of shuttlebays (mirrored) or an internal one; check the Miner's layout. Before and after X-rays.

Files: `GameData/scenarios/warp-tech-start/designs/shipDesigns.json`, `componentDesigns.json`.

Tests: `ShipSceneBuilderLayoutTests`, a layout validity test of the three.

## Phase G. Profiling and optimisation

Goal: time a hit with gas on and off on the Gunship (before: about 67 ms against 21 ms), profile Pulsar's side (scene build, hash, prior state, apply), make the cheap fixes, and list the engine hot spots for Marie.

Files: `GameEngine/Damage/DamageService.cs`, `ShipSceneBuilder.cs`.

Tests: timing test kept only as a log (`DamageSim3DPluginTests`).

## Progress

- Phase A: done. Ship hits never go to SandSim (`DamageEngineRegistry.ShipEngineId`), the Settings window offers DamageSim3D only, the out-of-view checkbox is gone, `DetailedDamageHitsPerStep` (48) sends the rest of a step's hits to simple, gas and fire are on by default, burned structure is counted and logged but the ship keeps its dry mass, and each zone's structure is a block per material. The SandSim ship tests now resolve through the plugin directly (`SandSimPluginTests.ResolveWithSandSim`); the parallel-resolve determinism test runs on DamageSim3D. Gunship per hit (single thread, this laptop, the plugin test): kinetic 38.8 ms gas on, 17.4 ms gas off.
- Phase B: done. The fuel tank's store is the space inside its shell: `Tank Radius` is the inner radius, the shell (real wall, `Shell Thickness`) is built round it for `Dry Weight`, and the design volume is `Outer Volume` = held / (1 − 2 × `Wall Allowance` 0.02)³, which is the 3D wall (the tank shape's wall is now 2 % of its width, was 4 %). In 3D every store's contents solid holds the store's volume and the walls stand round it (`ShipSceneBuilder.AddComponent` scales the fit rule until it does; only the hull-diameter cap stops it). A 1000 m³ stainless tank: 1130 m³ of room, 15 531 kg (was 1000 m³, 15 511 kg). `ntp` is 70.85 kg/m³ (its `lh2` PartMat), so a full `ntp` tank fills its contents solid (`AFullTank_ItsContentsFillItsContentsSolid`).
- Phase C: done, as a Pulsar-side rule (`GameEngine/Damage/MagazineCookOff.cs`), not an engine hit: the damage contract has no blast inside the hull (a `BlastHit` is fused on the outer hull), so a cook-off resolved by DamageSim3D would land on the skin. When `DamageResultApplier` removes a destroyed magazine (`MagazineAtb`, the `ordnance-cargo-hold` template), its share of the `ordnance-storage` store is taken off the ship and its TNT summed from the ordnance's payload attributes (submunitions counted). Components within 2.5 m × ∛(kg TNT) of the magazine (plan distance between centres) are destroyed, those within 5 m × ∛kg lose health falling off with distance, and a destroyed magazine in reach cooks off in turn. When the chain's total destroy diameter (2 × 2.5 × ∛ΣTNT) reaches the hull's length the ship's back is broken and the whole ship goes. The combat log names each cook-off. The magazine's "Ejectable" checkbox (tech `tech-ejectable-magazines`, under High Explosives) costs × 1.4 mass, × 1.3 volume and × 2 credits; a destroyed ejectable magazine is thrown clear with its load, and nothing else is hurt. Truman, full magazines (59 Hydras, 3.1 t TNT): 4 magazines chain and wreck most of the ship but its 85 m hull holds; the Skiff-class Gunboat, full of Interceptors (10.9 t), is lost. `MixedSalvoDamageTests` now aims its beam through a component: since phase B moved the parts, the line through the ship's centre passed between them and simple picked a slot with the run's seed, which a split run does not share with a lone call. Request for Marie: an internal detonation event at a module (explosive kg), so the engine can resolve the blast inside the hull.
- Phase D: angles done; of the auto-layout issues, one fixed and the rest listed below for later. A layout style has `SideSlopeDeg` (10° to 80°, default 45°): the angle to the axis at which the hull's side falls from a wider section to a narrower one (`HullContour`'s tents fall at tan(angle), their bends found with it). There is also a new end shape `Taper`: a straight wedge to a point, whose fineness is its length over the hull width, so its half-angle is atan(1 / (2 × fineness)). The wedge's length is its base height over tan(angle), so the angle holds wherever the cap starts. Both travel in `HullEnds`, so a change re-lays the design; the API's `ShipLayoutRules` carries `SideSlopeDeg`. In the designer's Layout Rules panel, Taper is an end choice with a "Nose angle °"/"Stern angle °" slider, and there is a "Side slope °" slider. At 45° the outline is bit for bit the old one. DamageSim3D builds its hull from the outline, so its plates follow. Tests: `HullEndShapeTests` (taper to a point at 20°/30°/60°, slope fall at 20°/30°/70°, the warship with a 30° taper and 30° sides validates, a taper the solver may drop adds no error), `LayoutStyleTests`, `LayoutStyleRulesTests`.

### Auto-layout issues

Found by reading `AutoLayoutSolver`, `HullContour`, `LayoutRules`, `LayoutSnap` and the X-ray shots.

1. Fixed: a fore or aft straddler row whose arc-clear scan failed kept its own spot even when that overlapped a placed slot (`PlaceRow` `?? rect`). It now tries a slots-only scan first, as the side and external fallbacks do.
2. `Settle` stops short on sloped and curved noses. The arc check (arcs clamped to 80° at 3× range) meets the nose's flanks, so a fore sensor can float clear of the hull (Truman, Tachi shots).
3. `AssignFaces` ignores arcs, so flank railguns can be put where they block CIWS arcs; only the validator sees it.
4. The scans prefer the fore-most free spot (`Scan`/`SideRange` start fore), so parts bunch forward and the side rows are lopsided.
5. Mounts (`Surface`/`External` beside a straddler's mount) are not collision-checked against each other's mounts, only rects.
6. The contour is built before the externals are placed. A part that `Settle` cannot move in leaves the outline unchanged, so it can stand off the hull.
7. Per-side contour: a one-sided straddler (the 5000 m³ shuttlebay on the Tanker and Freighter) makes the port and starboard edges differ, while `ShipSceneBuilder.HullOf` builds a symmetric hull body from the larger |Y|. The 3D hull is wider than the plan on one side, and narrow sections stand low.
8. The spine width can exceed the hull diameter when one internal's short side is wider than D: `LayInternals` widens to the widest part, and nothing reports it.
9. Quarter turns only: a part is laid at 0° or 90°.
10. Magic numbers: `MaxScanRows`, 48 cap steps, the 80°/3× arc clamp, the 1e-9 tolerances.
11. The end-shape fallback (`Solve`) compares error counts only and may solve up to five times per layout. Warnings and cost are not weighed.
- Phase E: done for the 3D side. An armour's 3D material is its resource's PartMat, density and all; `armor.json` no longer gives a `Density`. Stainless steel was 7900 and is now 8000, plastic 1175 is now 1410 (Delrin), titanium 4540 is now 4430. `ArmorBlueprint.Density` is read only for a resource without a PartMat. The designer's Density line shows the armour resource's density, which is what the armour mass is charged at. Still open, for Jon: the game charges armour mass at the resource's bulk density (mass per unit over volume per unit), and two resources disagree with their PartMats: plastic 940 against Delrin's 1410, and titanium 4540 against 4430. Matching plastic would make every plastic-armoured ship's armour half as heavy again; the alternative is to point the plastic resource at the HDPE PartMat (950), which undoes the Delrin choice. RP-1 and `fissile-fuels` are the same question. Nothing that `mod-data-cleanup` changes was touched. `SimpleDamageEngineCalibrationTests` now aims its broadside at the cargo hold's middle: phase B's bigger tanks moved the Medina's hold off x = 0. Tests: `MaterialDataTests.EveryArmour_IsItsResourcesPartMat_InDensityToo`.
- Phase F: done.
  - **Tanker and Freighter.** Both now carry a mirrored pair of `default-design-shuttlebay-2500` (2500 m³, Rate vs Range 1) instead of one 5000 m³ bay on the starboard side. Mass and volume are the same, and both hulls are now the same to port and starboard. Tanker: 58.2 × 26.7 m, beam was 22.7. Freighter: 70.3 × 28.9 m, beam was 25.6.
  - **What the pair costs.** A ship adds its bays' whole-number transfer rates and averages their ranges, so each ship's own transfer goes from 3 kg/s at 3000 m/s to 2 kg/s at 1687 m/s. A colony's spaceport range still sets the range for a transfer at a colony.
  - **Colony Ship.** It keeps its single bay; it was not asked for.
  - **Miner.** It gets a 30° side slope. That uses the new optional `Layout` field of a JSON ship design (the API's `ShipLayoutRules`, applied as the design's overrides; a bad value is a mod load error). Its neck is the small bow parts ahead of two 10 m-wide tanks. A lower target aspect does not move them (each tank is as wide as the hull), so a real fix would rearrange the design's parts (a question for Jon).
  - **Lists and tests.** The new bay is in the warp-tech and early-tech colony design lists and in the two test fixtures that build the Freighter by hand. `ModLoaderTests`' density floor is now 50 kg/m³, since phase B's ntp is 70.85.
  - **Tests.** `ComponentTemplateShapesTests.TankerAndFreighter_AreMirrored_AndTheMinerKeepsItsSideSlope`.
- Phase G: measured; no code change. Warm numbers, median of 7 fresh Sanctum Adroit Gunships, one 0.5 kg railgun slug at 15 km/s from port, single thread, this laptop, Debug build:

  | Per hit | Gas on | Gas off |
  | --- | --- | --- |
  | Whole `ResolveAndApply` | 25.1 ms | 11.9 ms |
  | Engine `PrepareScene` | 2.5 ms | 2.3 ms |
  | Engine `Resolve` | 24.1 ms | 2.4 ms |
  | `Resolve` with a full replay | 27.5 ms | 2.9 ms |
  | Engine `CaptureState` | 4.9 ms | 1.8 ms |
  | Pulsar's scene build (once per hit) | 3.7 ms | 3.7 ms |

  The scene build's 3.7 ms splits into slots' `AddComponent` 1.6, `Hash` 1.4, armour and slice 0.5, and the rest under 0.1 each. Apply and the rest come to about 1.5 ms. So Pulsar's own share is about 5 ms a hit, and gas is almost all engine time: 22 ms of `Resolve` and 3 ms of `CaptureState`. The one big Pulsar-side saving is to cache a ship's scene between hits (agent notes, "A ship's damage scene is built afresh for every hit"); the hash text cannot be cheapened without dropping saved blobs. The earlier figure of 67 ms against 21 ms was the plugin test's first hits, which include warm-up. In the same test now: kinetic 38.8 / 17.4 ms.

  For Marie, the engine hot spots: the gas step in a kinetic hit, about 9 times the hit's gas-off cost; `CaptureState` with gas, the gas field serialised (2.7 × the gas-off blob time); and the replay with gas, +3.4 ms against +0.5 ms gas off.
