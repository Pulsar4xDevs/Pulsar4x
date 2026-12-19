# DamageSim3D: full integration (3D ship in, rich results out)

Date: 15 Dec 2026. Status: **phases 1 to 4 built** (phase 1 on `ds3d-phase1`, then materials, phases 3 and 4 on `material-tidy`;
see "Progress" at the end), not played. Jon's answers: defaults for questions
1, 2, 3, 5, 6, 8, 9; question 4: engine-only material physics in the engine's own data file keyed by Pulsar material id (the SandSim
pattern), `MaterialProfile` not grown; question 7: fire and gas go on over elapsed game time (no tick), state saved as a snapshot.
Branch `ds3d-plan`, from `DamageBranch` 8a4170e13.

Read for this plan (read only):

* Pulsar: `GameEngine/Damage/` (`ShipSceneBuilder.cs`, `ComponentPlacement.cs`, `DamageService.cs`, `DamageReplayStore.cs`,
  `DamagePluginLoadContext.cs`, `DamageResultApplier.cs`), `Pulsar4X.Damage.Abstractions/` (all), `Ships/ShipDesignLayout.cs`,
  `Ships/Layout/ShipLayout.cs`, `Ships/Layout/LayoutInputs.cs`, `Ships/Shapes/ComponentShapeSpec.cs`, `Ships/ShipCrew.cs`,
  `Pulsar4X.Client.Host/DevTools/DamageReplayWindow.cs`, `docs/plans/damage-damagesim3d-plugin-notes.md`,
  `docs/design/api-layer.md`.
* Wrapper `Pulsar4x-Damage-DamageSim3D` at e668ebf: `SceneTranslator.cs`, `HitTranslator.cs`, `ReplayBuilder.cs`, `ShipSession.cs`.
* Engine `DamageSim3D` at bef56f4 (the checked-out commit; the job brief named b8de130): `Model/ShipSpec.cs`, `ShipPresets.cs`,
  `ShipModel.cs`, `ShipLayout3DBuilder.cs`, `Ballistics/HitReplay3D.cs`, `BallisticSolver3D.cs` (by grep),
  `Ballistics/ShipDamageState.cs`, `GasFire/DamageSession.cs`, `GasFire/GasFireSim.cs` (by grep), `docs/snapshots.md`,
  `docs/gasfire.md`, `docs/catchup-benchmark.txt`, `Viewer/XRayRenderer.cs`, `Viewer/ViewerApp.cs`, `Viewer/OrbitCamera.cs`.
  `Model/MaterialSpec.cs` was **untracked** in that checkout: it is Marie's caller-supplied-materials change, still in progress.
  It is described here as it was read, and may still change.
* The armour proposal (`armour-tech-proposal.md`, Tweaker, 15 Dec 2026), for the layer model.

One correction to the brief: Pulsar's layout slice is the **top-down plan** (fore-aft × port-starboard), not a side view. The
DamageSim3D wrapper stands that plan up as a slab πD/4 tall.

## Summary (recommendations)

1. **The neutral scene grows a 3D and module layer.** Pulsar builds it once, for every engine. A DamageSim3D-only builder is
   not added to Pulsar. The new fields are init-only, as the contract already does, so the Simple and SandSim engines (and old
   plugin builds) are unchanged. Each slot gets a module record: name, design id, **role** read from its attributes, mass,
   volume, crew and mount. `Scene3D` becomes a real 3D ship: a hull body made from the plan outline, module boxes placed from
   Pulsar's layout, and armour plates that carry zone, layer and standoff.
2. **Two stages for the DamageSim3D ship.**
   * Stage 1 needs only the wrapper. Its `ShipSpec` takes real categories, names and hit points from the module layer, Pulsar's
     hull length, beam and diameter, and per-zone armour. DamageSim3D still packs its own modules.
   * Stage 2 needs **Marie**. DamageSim3D accepts a *placed* ship: hull stations, module boxes where Pulsar put them, armour
     layers per zone with a standoff, and gas spaces taken from the model. Hits then land where Pulsar aimed them, and the
     aim-retargeting workaround goes.
3. **Materials come from Pulsar's data.** Once Marie's `MaterialSpec` lands, the wrapper passes each `MaterialProfile` straight
   through (the fields match one for one). The name-guessing `SceneTranslator.ArmourOf` and the tungsten guess go. On Pulsar's
   side, the hard-coded `DamageMaterials.KnownArmor` table moves into `armor.json`.
4. **Results in game: tables first, then the 3D X-ray.** The contract's `DamageReplay` grows optional, engine-neutral records:
   the engine's 3D model as built, a per-shot breakdown, typed events and module status. The Hit Replay window gets three new
   tabs (Shots, Events, Modules). After that comes a 3D X-ray tab: a Pulsar-side port of DamageSim3D's `XRayRenderer`
   (painter-sorted triangles into an ImGui draw list, no GPU pipeline). Embedding DamageSim3D's own viewer assembly is **not**
   recommended. The plugin load context, ImGui.NET version pinning and engine types in the client all argue against it.
5. **Save: use DamageSim3D's snapshots.** The wrapper's blob becomes `DamageSession.SaveSnapshot()` in place of the replay log.
   The size is bounded (about 2 to 130 KB for a Xerxes, `docs/catchup-benchmark.txt`) and a load takes 1 to 22 ms. This
   settles the plugin notes' question 7 (log growth).

---

## 1. Current state

### 1.1 Pulsar

* **Scene.** `ShipSceneBuilder.Build` (`ShipSceneBuilder.cs:52–110`) makes one plan slice, `ShipLayout.SliceDepthM` = πD/4 deep
  (`LayoutRules.cs:17`).
  * Each live component's zones become blocks (`AddComponent`, 164–198). Each block has a `BlockContents` read from the shape
    zone's contents word (`ContentsOf`, 261–272).
  * Armour is one ring of plates of the design's one armour along `ArmorOutlineM` (`AddArmor`, 131–158).
* **3D today.** `Geometry3D` (307–327) turns every plan block into a box `DepthM` tall about Z = 0, and adds one vertical
  `ArmorPlate3D` per outline edge, all of the same material and thickness. This is the "slab".
* **Contract 3D types** (`Scene.cs:187–194`):
  * `Scene3D(Plates, Modules)`.
  * `ArmorPlate3D(Vertices, ThicknessM, MaterialKey)`: no zone and no layer.
  * `ModuleVolume3D(SlotId, Center, HalfExtents, MaterialKey, MassKg, Contents)`: no name, no role, one entry per block rather
    than per slot.
* **No role in the scene.** What a component *is* never reaches an engine; only its zones' contents words do. Pulsar does
  classify components for the layout: `ShipDesignLayout.CategoryOf` (`ShipDesignLayout.cs:116–135`, `CoreCategory` in
  `LayoutInputs.cs:21–35`) gives Engines, Weapons, Sensors, Solar, Reactor, Bridge, Crew, Fuel, Cargo or Other.
  `ShipCrew.IsBridge` uses `AdminSpaceAtb` (`ShipCrew.cs:124`).
* **No hit points.** Pulsar components have only `HealthPercent` (0..1). Engines report health per slot (`ComponentDamage`,
  `Results.cs:304`), and `DamageResultApplier` writes it back.
* **Hull size.** Diameter D comes from `ShipDesign.HullDiameterM` or `DiameterForVolume` (`ShipDesignLayout.cs:60–73`).
  Ships are "roughly 4-way symmetric (there is no up)" (`ShipLayout.cs:27`).
* **Hash.** The scene hash covers the plan structure only (`Hash` and `StructureHash`, 334–368), not `Geometry3D`.
* **Replay store.** `DamageReplayStore` holds the last 50 hits in memory and never saves them (`DamageReplayStore.cs:14`).
  * A `DamageReplayRecord` keeps the plan as a `DamageReplayScene` (outline and zones, `SnapshotOf`, 116–124), the impacts, the
    engine's `DamageReplay`, and the before and after health of every slot.
  * `DamageService.Prepare` asks for `ReplayDetail.Full` on hits a player can see (`DamageService.cs:347–349`).
* **Replay window.** `Pulsar4X.Client.Host/DevTools/DamageReplayWindow.cs` (969 lines) draws the plan top-down. It shows
  components coloured by health, impact arrows, the engine's rays per frame, keyframe grids when an engine sends them, and a
  slot table (Component, Slot, Before, At step, After, Result). It has nothing 3D.
* **Plugin boundary.** Plugins load in their own `DamagePluginLoadContext`. Only `Pulsar4X.Damage.Abstractions` is shared
  (`DamagePluginLoadContext.cs:12`), so the client cannot see any DamageSim3D type.
* **Legacy.** `ComponentPlacement.cs` is the old plan-view bitmap code (`CreateComponentByteArray`, `CreateShipBmp`). No engine
  uses it. It plays no part in this plan.

### 1.2 Wrapper (`Pulsar4X.Damage.DamageSim3D`)

* **`SceneTranslator.Translate`** (`SceneTranslator.cs:44–121`):
  * Hull = plan length × plan width × slice depth, with a floor of 6 × 2.5 × 2.5 m.
  * The **thickest** plate's material and thickness go on **all five zones** (114–119).
  * One `ComponentSpec` per slot, **named by its slot id** ("s12"), with mass = Σ block mass and volume = Pulsar's slot box.
  * Category by `CategoryOf` (129–140): explosive → magazine, fuel → tank, coolant → reactor, machinery → engine,
    crew → bridge, electronics → sensor, cargo → cargo, anything else → structure. **No slot is ever a Weapon.**
  * HP by the preset formula, `BaseHp × clamp(∛V / 2, 0.6, 2.2) × hpScale`.
  * Armour material by name (`ArmourOf`, 159–175) into one of six enum values.
* **Layout.** `ShipLayout3DBuilder` packs the modules itself. `HitTranslator` (header comment, 25–31) casts the hit through
  Pulsar's slot boxes and re-aims it at the same relative point of that slot's DamageSim3D module.
* **Replay.** `ReplayBuilder` gives moments (event kind, plate name, note, module destroyed), one projectile track per shot,
  health frames, and every segment as a `ReplayRay` with no kind (`ReplayBuilder.cs:68–69`). DamageSim3D's per-shot verdict,
  angle, penetration and fragment counts are dropped.
* **State.** `ShipSession` saves a replay **log** (spec, shots, step counts) and keeps a SHA-256-keyed cache. The vendored
  engine predates snapshots.

### 1.3 Engine and viewer (Marie)

* **`ShipSpec`** (`ShipSpec.cs:85–99`): length, beam, height, an `ArmourSpec` of five `ZoneArmour(ArmourMaterial, mm)` (one
  plate per zone), components `(Id, Name, Category, MassKg, VolumeM3, Hp)`, and the bulkhead thickness.
* **`ComponentCategory`** has nine values: Reactor, Engine, FuelTank, Magazine, Bridge, Sensor, Weapon, Cargo, Structure. The
  category drives behaviour:
  * Fuel tanks leak and catch fire, a magazine detonates, a reactor breaches (`BallisticSolver3D.cs:974–1005`).
  * Weapon and Sensor modules take HE fragment damage as exposed mounts (875).
  * The category sets a module's RHA-equivalent per metre (`ShipModel.cs:52–72`).
  * The packer chooses a compartment and lane by category (`ShipLayout3DBuilder.cs:211–240`).
* **Hull.** `ShipLayout3DBuilder.Build` makes a fixed octagonal hull of seven stations: 112 hull triangles and four bulkheads
  at fixed fractions. A plate's zone comes from its position and normal (98–103).
* **The gas sim is tied to that hull.** `GasFireSim` takes its spaces from `ShipLayout3DBuilder.SpaceBounds`,
  `HullVolumeBetween(spec, …)` and `InsideHull(spec, …)` (`GasFireSim.cs:111–142, 230`), all worked out from the spec's
  length, beam and height and the fixed stations, not from the model.
* **`ShipModel`'s constructor is public** (`ShipModel.cs:91–105`): plates, modules, bulkhead stations and hull mesh. A caller
  could build a model, but the gas sim would still assume the octagon hull.
* **Snapshots** (`docs/snapshots.md`): `SaveSnapshot` / `TryLoadSnapshot`, an exact round trip.
  * A snapshot holds a fingerprint of the model and of the gas config.
  * Its size grows with the number of distinct holes, not the number of hits.
  * `RecentHits` keeps a ring of `HitReplay3D` for animation; it is not saved.
* **`HitReplay3D`** (`HitReplay3D.cs:134–184`): segments with a kind, events (kind, time, plate, angle, nominal, effective and
  penetration mm, velocities, note), module hits (HP before and after), breaches, debris clouds, verdict, first impact, spall
  and burst fragment counts, and the solve time.
* **Viewer.**
  * `XRayRenderer.Draw(ImDrawListPtr, OrbitCamera, ShipModel, ShipDamageState, replays, playTime, flashWindow, options, aim)`
    is about 300 lines. It draws painter-sorted triangles into an ImGui draw list: "no GPU pipeline needed" (`XRayRenderer.cs:19–22`).
  * The viewer's panels (`ViewerApp.cs:325–565`): Ship (hull size, plate counts, armour per zone), Shot Breakdown (verdict,
    plate, angle, nominal and effective mm, penetration, velocity, fragments, an event table, modules hit this shot), and
    Ship status (intact, damaged and destroyed counts, fires, leaks, detonations, a module table).
  * It pins ImGui.NET 1.90.1.1 and SDL3-CS 3.3.7. Pulsar uses its own `Libs/ImGui.NET.dll`.
* **`MaterialSpec`** (in progress, untracked): it mirrors `MaterialProfile`'s ten positional fields "one to one and in the same
  order". It adds optional init-only refinements: fracture strain, sound speed, Hugoniot slope, Young's modulus, latent heats,
  boiling point and combustion. It has six presets that reproduce the old enum, `FromPreset`, `ContentHash` and
  `WriteTo` / `ReadFrom`.
* **Licence.** DamageSim3D is GPL-3.0 with the LGPL-3.0 addition (COPYING, COPYING.LESSER), and so is the wrapper (e668ebf).
  Pulsar is GPL-3.0-or-later, so either may be linked or ported into Pulsar.

## 2. The gap

| DamageSim3D viewer shows | In Pulsar today | Missing piece | Fixed in |
|---|---|---|---|
| Real hull, 52 × 9.5 × 8.5 m, 112 plates, bulkheads | DamageSim3D's octagon hull at plan length × width × πD/4 | Pulsar's own hull size (D) and shape | §3.2: stage 1 size, stage 2 shape (Marie) |
| Per-zone armour, each zone its own material and mm | Thickest plate on all five zones | Zones and layers from Pulsar | §3.4 |
| Named modules: Bridge, Torpedo tube, CIWS, Fire control… | Modules named "s12", category guessed from contents, never Weapon | Role and name per slot | §3.3 |
| Module HP | Preset formula on a guessed category | Same formula, right category; Pulsar has no HP | §3.3 |
| Materials from a physics table | Name → six-value enum | `MaterialProfile` → `MaterialSpec` | §3.5 (Marie's queued change) |
| X-ray hit-cam with spall and debris rays | 2D plan with untyped rays | 3D model and segment kinds in the replay; a 3D view | §4 |
| Shot breakdown | Moment labels only | Per-shot record in the replay | §4.3 |
| Event list | Moments (text) | Typed events | §4.3 |
| Module health, fires, leaks, detonations | Slot health before and after | Module status in the replay | §4.3 |

---

## 3. Part 1: building the 3D ship

### 3.1 Where the 3D model is built

| | (A) Neutral contract grows a module and 3D layer (**recommended**) | (B) A DamageSim3D-specific builder in Pulsar | (C) The wrapper derives everything from today's scene |
|---|---|---|---|
| What | `ShipSceneBuilder` emits module records and a real `Scene3D`; every engine may read them | Pulsar references DamageSim3D types and builds a `ShipSpec` | The wrapper reads more from blocks and component ids |
| Roles | From attributes, in Pulsar, where the attributes are | Same | Impossible: the wrapper never sees the attributes |
| Plugin boundary | Kept: Pulsar knows no engine | Broken: Pulsar depends on one engine's model | Kept |
| Simple and SandSim | Unchanged; they may use roles later | Unchanged | Unchanged |
| Cost | Contract additions plus a builder pass | Engine coupling and version lockstep | Small, but stays a guess |

(C) is what exists now, and it is the reason the module list is wrong. (B) puts a plugin's types into the game and defeats the
plugin design. So the recommendation is (A).

**Contract sketch** (all init-only; record names are suggestions):

```csharp
public sealed record ShipScene(...) {
    public IReadOnlyList<SceneModule>? Modules { get; init; }       // one per component slot, slot id order
    public HullBody3D? Hull { get; init; }                          // optional; see §3.2
}

public sealed record SceneModule(string SlotId, string DesignId, string Name, ModuleRole Role,
    double MassKg, double VolumeM3, int Crew, ModuleMount Mount, IReadOnlyList<ModuleRole> AlsoRoles);

public enum ModuleRole { Other, Bridge, Crew, Sensor, FireControl, Weapon, Launcher, PointDefence, Magazine,
    Engine, WarpDrive, JumpDrive, Reactor, Battery, Solar, FuelTank, Cargo, Structure }

public enum ModuleMount { Internal, Straddle, Surface }             // ShipDesignLayout.MountKindOf

// Scene3D, existing records, new init-only fields:
ArmorPlate3D { string? SlotId; HullZone Zone; int Layer; double StandoffM; }   // Layer 0 = outermost
ModuleVolume3D { /* one per slot, not per block */ }
```

`HullZone` mirrors DamageSim3D's five zones (Bow, Broadside, Dorsal, Ventral, Stern), since every 3D engine needs a facing
name. Pulsar has no "up", so Dorsal and Ventral are simply ±Z.

**Hash.** The 3D layer is derived from the design and layout, which the hash already covers. Even so, the new layer should be
appended to the hash text, so that a change to the builder itself also drops stale blobs. The cost is a one-time drop of every
engine blob (SandSim's included) on the first load after the change. Health is kept, as for any blob mismatch
(`ShipDamageState.BlobMatches`).

### 3.2 Hull

* **Size.**
  * L is the outline's X extent.
  * D is the design's hull diameter, `HullDiameterM` or `DiameterForVolume`, the value the layout already used. It should go
    into the scene: either as a `HullBody3D.DiameterM` or by setting the slice's real height.
  * Beam is the outline's Y extent; height is D.
  * Today the wrapper uses πD/4 as the height, which is about 21% too low.
* **Shape** (`HullBody3D`): stations along X from the plan outline.
  * At each outline vertex X, the half-width is y(x).
  * Ships are 4-way symmetric, so the half-height is the same y(x), capped at D/2.
  * The section is an octagon with DamageSim3D's profile, so its plate zoning and gas sections keep working.
  * Concave contours (the armour outline is "usually concave", `ShipLayout.cs:39`) give stations whose width steps in and out.
    That is fine for a lofted body. Bow and stern caps come from the outline's end vertices.
* **Stage 1:** only L, beam and D cross over (`ShipSpec.LengthM`, `BeamM`, `HeightM`). The hull keeps DamageSim3D's stations.
* **Stage 2 (Marie):** `ShipSpec` takes optional custom stations (X fraction, half-width and half-height scale, Z offset), the
  same shape as the private `Station` record (`ShipLayout3DBuilder.cs:16`). `SectionAt`, `InsideHull` and `HullVolumeBetween`
  then read the spec's stations rather than the static table, so the gas sim follows the hull.
* **Bulkheads.** Pulsar has none. Keep DamageSim3D's four at fixed fractions for now. Later, Pulsar's layout sections (the
  cut points `HullContour` uses) could be passed as bulkhead stations (open question 6).

### 3.3 Modules: roles, names and hit points

**Role from attributes.** This lives in Pulsar: a `DamageRoles.Of(ComponentDesign)` beside `ShipDesignLayout.CategoryOf`, first
match wins. The table also gives the stage 1 DamageSim3D category, which the wrapper applies.

| Pulsar attribute (first match) | `ModuleRole` | DamageSim3D category | Notes |
|---|---|---|---|
| `PointDefenceAtb` | PointDefence | Weapon | Before Weapon: CIWS and PD mounts are guns too |
| `MissileLauncherAtb` | Launcher | Weapon | Torpedo tubes, racks |
| `GenericBeamWeaponAtb`, `GenericWeaponAtb`, `KineticWeaponAtb` | Weapon | Weapon | Exposed: takes HE fragment damage |
| `BeamFireControlAtbDB` (and other fire controls) | FireControl | Sensor | As in `ShipPresets.Xerxes` |
| `SensorReceiverAtb` | Sensor | Sensor | |
| `AdminSpaceAtb` or `OfficerSlotsAtb` | Bridge | Bridge | `ShipCrew.IsBridge` |
| `CrewQuartersAtb` | Crew | Structure | Presets use Structure; a Crew category is a Marie wish (§5) |
| `CargoStorageAtb`, ordnance store | Magazine | Magazine | Detonation chance |
| `CargoStorageAtb`, `fuel-storage` | FuelTank | FuelTank | Leaks and fire |
| `CargoStorageAtb`, other | Cargo | Cargo | |
| `PowerPlantAtb`, `EnergyGenerationAtb` | Reactor | Reactor | Containment breach |
| `EnergyStoreAtb` | Battery | Structure | Presets call it "Battery bank", Structure |
| `NewtonionThrustAtb` | Engine | Engine | |
| `WarpDriveAtb`, `JumpDriveAtb` | WarpDrive, JumpDrive | Engine | |
| `EnergySolarGenerationAtb` | Solar | Structure | Surface mount |
| none of these | Other | Structure | |

The ordnance store type id is a literal in `OrdnanceDesign.cs:166`. It needs a constant beside `FuelStoreTypeId`.
`AlsoRoles` keeps the other matches (a gun with its own magazine). Engines may use it; DamageSim3D ignores it in stage 1.

**Name.** Use the design's `Name`, with "#n" added when a design appears more than once, as the presets do
(`ShipPresets.cs:27–37`). The DamageSim3D `ComponentSpec.Id` stays the slot id, so health maps straight back.

**Hit points.** Pulsar has none, and this plan does not add any. Keep DamageSim3D's preset formula (base HP by category × size
factor × `ds3d.hpScale`), now fed the right category and Pulsar's real volume. Health in Pulsar stays 0..1 = HP / max HP. If
Jon later wants designed toughness (an HTK-like attribute), it would go into `SceneModule`, not the engine (open question 3).

**Placement.**
* Stage 1: DamageSim3D still packs the modules, and the hit retargeting stays.
* Stage 2: the boxes come from Pulsar's layout.
  * X and Y are the slot's `RectM`.
  * Z: the plan footprint is V / (πD/4) × `SliceAreaScale` (`LayoutInputs.cs:115`). A box of that footprint has volume V when
    its height is πD/4 / `SliceAreaScale`. Centre it on Z = 0 and clamp it to the local section height.
  * Straddle and Surface mounts reach the hull surface on their plan side.
  * This keeps the 2D layout the authority: the designer, the plan replay and the 3D model agree. The modules are still
    full-depth columns. A real 3D packer that stacks small parts in Z is possible later, but it would make the 3D ship disagree
    with the designer (open question 5).
* Stage 2 also needs a `Compartment` per module, which the gas sim uses. It comes from the module's X fraction against the
  bulkhead stations.

### 3.4 Armour per zone, and the coming layers

* **Today Pulsar has one armour** (`ShipDesign.Armor`). So every zone honestly gets the same material and thickness. The
  wrapper must not invent DamageSim3D's `FromBelt` multipliers (bow 1.4…stern 0.5); those are the engine's preset taste, not
  the design. Per-facing armour would be a designer feature, for Jon (open question 2).
* **Zone of a Pulsar plate.** For each plate, use the outward normal of its outline edge and its X position, with the same rule
  as `ShipLayout3DBuilder` (98–103). Pulsar emits the zone on `ArmorPlate3D.Zone`.
* **Layers** (the armour proposal's option (c)). The proposal adds a bumper ring on `SpacedArmorOutlineM` (`armor.b.*`), liners
  `armor.l<k>.*`, and the belt keeping `armor.<edge>`. In 3D each ring is one set of plates with `Layer` and `StandoffM`.
  * Stage 1 (wrapper): collapse each zone's stack into one plate. Use the belt's material at the summed RHA-equivalent
    thickness, Σ tᵢ × factorᵢ / factor_belt, as the proposal says in §5. The proposal also notes that the thickest-plate rule
    must go as soon as Pulsar emits layers.
  * Stage 2 (Marie): `ZoneArmour` becomes a list `ArmourLayer(MaterialSpec, ThicknessMm, GapBeforeM)`, outer to inner. The
    builder makes one shell of plates per layer, inset by the layer's depth. The solver already handles plate stacks and the
    hypervelocity debris cloud across a gap (`PlateTargets.Stack`, `Whipple`; `docs/hypervelocity.md`).
  * **Gas semantics (Marie):** only a breach of the innermost hull layer opens a space to vacuum. A bumper hole must not vent.
    This needs a `PlateKind` (or layer index) that the breach recorder reads.
* **Plate health back into the model** (plugin notes question 8). Pulsar keeps `ShipArmorDamageDB.PlateHealth` per plate id.
  * Stage 1: thin each zone by the mean health of its Pulsar plates.
  * Stage 2: the placed plates carry their Pulsar slot id, so each can be thinned on its own. DamageSim3D counts hits per plate
    (`ShipDamageState.PlateHits`), and the in-progress `MaterialSpec` weakens a plate with them (`DerivedMaterial.RhaFactorAfterHits`), so the
    wrapper should report plate damage only one way, to avoid counting it twice. This is a detail for the wrapper; no question
    needed.

### 3.5 Materials from Pulsar's data

* **Wrapper.** When the engine with `MaterialSpec` is vendored, `Plate` and `ZoneArmour` take a `MaterialSpec`:
  * Map every `MaterialProfile` with `new MaterialSpec(p.Key, p.DensityKgM3, …, p.Elasticity) { ReflectivityOnsetNm, ReflectivityFullNm }`.
  * The projectile's material does the same, if the solver accepts a projectile `MaterialSpec`. If not, that is a Marie item.
  * `ArmourOf` and the density thresholds are deleted. `ds3d.armourScale` stays as a balance knob.
* **Pulsar.**
  * `DamageMaterials.KnownArmor` (`ShipSceneBuilder.cs:378–385`) is a hard-coded handbook table. Move its numbers into the four
    rows of `armor.json` (`TensileStrength`, the thermal fields and `Elasticity`), and read every armour from its blueprint.
  * The armour proposal already says a new blueprint must set every field. This keeps every engine on the same numbers.
  * Data work, basemod only.
* **Optional growth of `MaterialProfile`.** `MaterialSpec` takes optional refinements that Pulsar cannot send today: latent heats,
  boiling point, fracture strain, sound speed and Hugoniot slope. SandSim uses its own table for the same physics. Adding them
  to `MaterialProfile` (init-only, NaN for "not given") and to the materials data would feed both engines. This is a separate,
  data-heavy job (open question 4). Until then DamageSim3D derives them, which is its documented behaviour.
* **Fingerprints.** A snapshot fingerprints the model, which includes the plate materials. A change to the materials data drops
  the snapshot, and the ship keeps its health only. That is the same rule as today.

### 3.6 Simple and SandSim keep working

* They read `Slices`. Everything new is an init-only property or a new record, so nothing they compile against changes. The
  conformance base in the wrapper's `vendor/pulsar` must be refreshed, as for any contract change.
* The plan slice stays exactly as it is, and the 3D layer is built beside it from the same placements.
* The one visible effect is the one-time blob drop from the hash change (§3.1).
* Later, and optional: Simple could use `ModuleRole` (a magazine hit could cook off); SandSim could paint a crew role. Neither
  is part of this plan.

---

## 4. Part 2: showing DamageSim3D's results in Pulsar

### 4.1 What the window needs

To draw the X-ray, the window needs the **engine's** model: hull triangles with zone, material, thickness and name; bulkheads;
module boxes with id, name, category and max HP. It also needs each shot's typed segments (shell, ricochet, spall, fragments,
jet, debris cloud) with times, the events, and the module status after the batch.

In stage 1 the engine's module boxes are **not** Pulsar's. So the model must come from the engine, not from the scene. In
stage 2 they agree, but sending the engine's model still costs little and stays true to what was simulated.

### 4.2 Options

| | (D) Tables only | (A) Neutral 3D replay + Pulsar's own X-ray tab (**recommended after D**) | (C) Engine draws through a neutral draw sink | (B) Embed DamageSim3D's viewer code in the client |
|---|---|---|---|---|
| What | Shots, Events, Modules tabs in the replay window | The contract carries the model, shots and events; the client ports `XRayRenderer` (~300 lines) to neutral types | New optional `IDamageReplayRenderer.Draw(IDrawSink, camera, time)`; the plugin emits triangles, lines and text and Pulsar draws them with ImGui | Client loads `DamageSim3D.Core` plus a renderer dll and rebuilds `ShipModel` from an opaque blob |
| Look | Text | Pulsar's look, any 3D engine can fill it | Marie's exact look | Marie's exact look |
| Boundary | Clean | Clean | Clean (no ImGui types cross) | Broken: engine types in the client, a second copy outside the plugin context |
| Coupling | None | None | A draw-sink interface to version | ImGui.NET pin (viewer 1.90.1.1 vs Pulsar's `Libs`), engine version in the client |
| Multiplayer | DTOs only | DTOs only | Renders only where the engine runs (server): **does not work** for a networked client | Client needs the engine |
| Size | S–M | M | M, plus Marie | M–L, fragile |

**Recommendation.** Do D first: it is cheap and immediately useful. Then do A. Keep C on file in case Marie wants to own the
look, but note that it cannot work over the network. B is rejected.

Porting `XRayRenderer` into Pulsar is allowed under LGPL-3.0 → GPL-3.0. The file header should keep its notice. Alternatively,
Marie can split a tiny `DamageSim3D.XRay` source file that takes only `System.Numerics` arrays, and Pulsar copies that.

### 4.3 Contract additions for the replay

All init-only on existing records, plus new records. The names are suggestions.

```csharp
public sealed record DamageReplay(...) {
    public ReplayModel3D? Model { get; init; }                     // the engine's own geometry, as simulated
    public IReadOnlyList<ReplayShot>? Shots { get; init; }
    public IReadOnlyList<ReplayModuleStatus>? Modules { get; init; } // after the batch
}
public sealed record ReplayRay(...) { public string? Kind { get; init; } }   // "shell", "spall", "fragment", "jet", "debris"...

public sealed record ReplayModel3D(IReadOnlyList<Vec3d> Vertices, IReadOnlyList<ReplayPlate3D> Plates,
    IReadOnlyList<ReplayModule3D> Modules, double LengthM, double BeamM, double HeightM);
public sealed record ReplayPlate3D(int A, int B, int C, string Name, string Zone, bool Bulkhead, int Layer,
    string MaterialKey, double ThicknessMm, double RhaMm, string? SlotId);
public sealed record ReplayModule3D(string SlotId, string Name, string Category, Vec3d Min, Vec3d Max, double MaxHp);

public sealed record ReplayShot(int Index, double StartS, double DurationS, string Projectile, string Warhead, string Verdict,
    ReplayImpact? FirstImpact, int SpallFragments, int BurstFragments, int VolumetricSamples, bool Seam,
    IReadOnlyList<ReplayShotEvent> Events, double SolveMicroseconds);
public sealed record ReplayImpact(string Plate, string Zone, double AngleDeg, double NominalMm, double EffectiveMm,
    double PenetrationMm, double VelocityBeforeMs, double VelocityAfterMs);
public sealed record ReplayShotEvent(double TimeS, string Kind, Vec3d PositionM, string? Plate, double AngleDeg,
    double NominalMm, double EffectiveMm, double PenetrationMm, string? Note, string? SlotId);
public sealed record ReplayModuleStatus(string SlotId, double HpBefore, double HpAfter, double MaxHp,
    bool OnFire, bool Leaking, bool Detonated);
```

* Strings, not enums, for kinds, zones and verdicts, so another engine can use its own words without a contract change.
* **Wrapper.** `ReplayBuilder` fills these from `HitReplay3D` (every field above exists there) and from `ShipModel` and
  `ShipDamageState`. Model, shots and module status are filled only when the budget asks for `Keyframes` or `Full`, so a hit
  nobody sees costs nothing extra.
* **Pulsar.** `DamageReplayRecord` already keeps `Replay` whole. Nothing else is needed in the store.

### 4.4 The Hit Replay window

The window keeps today's Plan view and gains:

* **Shots tab:** one row per shot (verdict, plate, zone, angle, nominal / effective mm, penetration, velocities, fragments,
  solve time). Selecting a row jumps the playhead to that shot.
* **Events tab:** the typed event list, in time order, filterable by kind.
* **Modules tab:** name, category, HP before and after / max, fire, leak, detonation flags, and the cumulative intact / damaged
  / destroyed counts. This replaces the slot table when module status is present.
* **3D X-ray tab** (stage A): drawn only when `Model` is present.
  * A port of `XRayRenderer.Draw`: painter-sorted triangles into the window's draw list.
  * Thickness colours, hull alpha, module alpha by category and health, segment colours by ray kind, and event callouts.
  * Orbit, pan and zoom from an `OrbitCamera` copy. The playhead is shared with the plan view.
  * Its cost: a few thousand triangles sorted on the CPU per frame, the viewer's own budget.

### 4.5 Not in this plan

* Fires, leaks and detonations as **live game state** (a damage panel on the ship, fires that keep burning between fights).
  `ComponentDamage` carries health only. This touches the contract's results and Pulsar's damage datablobs, and it needs the
  periodic `Advance` call from plugin notes question 6. It deserves its own plan (open question 7).

---

## 5. What changes where

| Where | Item | Size | Stage |
|---|---|---|---|
| **Pulsar** contract | `SceneModule`, `ModuleRole`, `ModuleMount`, `HullBody3D`; `ArmorPlate3D.Zone` / `Layer` / `StandoffM` / `SlotId`; per-slot `ModuleVolume3D` | S | 1 |
| Pulsar engine | `DamageRoles.Of`; `ShipSceneBuilder` emits modules, the hull body, zoned plates; hash covers the 3D layer; ordnance store id constant | M (2 days) | 1 |
| Pulsar data | `armor.json` gets the full physics of the four armours; `KnownArmor` deleted | S | 1 |
| Pulsar contract | `ReplayModel3D`, `ReplayShot`, `ReplayShotEvent`, `ReplayModuleStatus`, `ReplayRay.Kind` | S | 3 |
| Pulsar client | Shots, Events, Modules tabs | M (2 days) | 3 |
| Pulsar client | 3D X-ray tab (port) | M (2–3 days) | 4 |
| Pulsar engine | Armour layers in the scene (armour proposal §6 work split) | M | 6 |
| **Wrapper** | Refresh `vendor/pulsar`; `ShipSpec` from modules (category, name, HP, L / beam / D); zone armour from zoned plates, layers collapsed by RHA | M (2 days) | 2 |
| Wrapper | Vendor the engine with snapshots and `MaterialSpec`; blob = snapshot; drop the replay log; `MaterialProfile` → `MaterialSpec`; delete `ArmourOf` | M (2 days) | 2 |
| Wrapper | `ReplayBuilder` fills model, shots, events, module status, ray kinds | S–M | 3 |
| Wrapper | Stage 2 placed ship; delete the aim retargeting in `HitTranslator` | S–M | 5 |
| **Engine (needs Marie)** | `MaterialSpec`, caller-supplied materials (**already queued**); a projectile `MaterialSpec` if not included | in progress | 0 |
| **Engine (needs Marie)** | Custom hull stations in `ShipSpec`; `SectionAt`, `InsideHull`, `HullVolumeBetween` and gas spaces from the spec or model | L | 5 |
| **Engine (needs Marie)** | Pre-placed modules (box + compartment) skip `PackModules` | M | 5 |
| **Engine (needs Marie)** | `ZoneArmour` as a list of layers with a gap; one shell per layer; only the innermost hull layer vents | L | 5–6 |
| **Engine (needs Marie)**, optional | Optional bulkhead stations from the caller | S | 5 |
| **Engine (needs Marie)**, optional | Categories Crew and Battery (and maybe FireControl) with their own effects; today they fall back to Structure and Sensor | S | later |
| **Engine (needs Marie)**, optional | `XRayRenderer` geometry split into a file free of `ImGui` / engine types, to make Pulsar's port easy | S | 4 |

## 6. Phases

| Phase | What | Who | Size | Gives |
|---|---|---|---|---|
| 0 | Caller-supplied materials | Marie | queued | `MaterialSpec` |
| 1 | Scene module and 3D layer, roles, armour data | Pulsar | M (≈3 days) | Engines can know what each slot is |
| 2 | Wrapper stage 1, snapshots, materials | Wrapper | M (≈4 days) | Named modules with the right roles and HP, real hull size, zone armour, Pulsar materials, bounded saves |
| 3 | Replay tables (shots, events, modules) | Pulsar + wrapper | M (≈3 days) | The shot breakdown, event list and module health in game |
| 4 | 3D X-ray tab | Pulsar (+ optional Marie split) | M (≈3 days) | The hit-cam in game |
| 5 | Placed ship (hull, modules, compartments, bulkheads) | Marie, then wrapper | L (engine) + S–M | DamageSim3D's ship *is* Pulsar's ship; hits land where aimed |
| 6 | Layered and spaced armour end to end | Pulsar (armour proposal) + Marie | M + L | Whipple bumpers matter in DamageSim3D |
| 7 | Interior blocks and contents (§9.4) | Marie, then wrapper | M–L (engine) + S–M | Half a split tank breaches alone; contents loss at the hit; self-oxidised and metal fires |

Phases 1 to 4 need nothing from Marie beyond phase 0. Phase 2 can start without phase 0 by keeping the enum materials, then
take `MaterialSpec` when it lands.

## 7. Risks

* **Performance per hit.**
  * Phases 1 to 4 add almost nothing. The scene builder does O(slots + plates) more work. The replay extras are built only for
    hits a player sees.
  * Snapshots save in about 1–9 ms and load in about 1–22 ms (Xerxes table). A load happens once per ship after a game load,
    instead of replaying a log.
  * Phase 5 may make gas spaces irregular, which could change gas cost; Marie should benchmark against `gasfire-benchmark.txt`.
  * Layers multiply the hull plates (2–4×), which the BVH absorbs.
  * Gas on stays 10–200 ms per batch (plugin notes); this plan does not change that.
* **Save size.** A snapshot is about 2–12 KB after one hit and about 35–130 KB after 100–1,000 hits (Xerxes, settled vs live).
  Without the log, the blob no longer grows with every hit. A fleet of 100 damaged ships is a few MB at worst. The replay
  store is never saved.
* **Determinism.**
  * DamageSim3D is deterministic per `ShotRequest` seed, and snapshots round-trip bit for bit.
  * Pulsar's scene build stays ordinal-ordered. Role mapping and the 3D layer are pure functions of the design, layout and data.
  * The open risk is cross-machine float differences (`MathF`), which matter only if two machines must agree (below).
  * Changing the builder or the materials data invalidates blobs once (health kept). That is by design.
* **Multiplayer.** Pulsar's model is server-authoritative (`docs/design/api-layer.md`): the engine runs only on the server, so
  cross-machine float determinism is not needed. But the Hit Replay window reads `game.Damage.Replays` in process today. A
  networked client would need replay records as Api DTOs. The 3D model (a few hundred triangles and modules, roughly 10–30 KB
  per record) and the shots are fine to send on demand, not pushed. This rules out option C for the remote case.
* **Stage 1 mismatch.** Until phase 5, DamageSim3D's modules sit where its packer put them, not where Pulsar did. The X-ray tab
  shows the engine's layout, which differs from the designer's. Tell the player. A hit can also land on a module "behind"
  something that, in Pulsar's layout, is not in the way.
* **Gas sim coupling.** The gas spaces assume DamageSim3D's octagon stations. A wrapper that built `ShipModel` itself (its
  constructor is public) would desynchronise ballistics and gas. So that shortcut must not be taken before phase 5.
* **Balance shift.** Real D (hulls about 27% taller), real Weapon modules (HE fragments now hit guns), and `MaterialSpec`
  derivations will change outcomes against today's tuning. Use the auto-tuner and a playtest after phase 2.
* **Contract churn.** Several init-only additions mean several conformance refreshes in both plugin repositories. Batch them in
  phases 1 and 3.

## 8. Open questions for Jon

1. **Order.** Do phases 1–4 (everything without new engine work) before asking Marie for phase 5? *Default: yes.*
2. **Per-zone armour.** Pulsar designs have one armour. Should every zone get the same armour, or should the wrapper apply
   DamageSim3D's bow-heavy spread? Or should the designer get per-facing armour later? *Default: same on every zone; per-facing
   armour only if you want it as a designer feature (with the layer work).*
3. **Hit points.** Keep DamageSim3D's formula (category × size), or give components a designed toughness? *Default: keep the
   formula, with the right category and Pulsar's volume.*
4. **`MaterialProfile` growth.** Add the optional physics (latent heats, boiling point, fracture strain, sound speed, Hugoniot)
   to the contract and the materials data, so both SandSim and DamageSim3D use Pulsar's numbers? *Default: later, its own
   data plan; DamageSim3D derives them meanwhile.*
5. **3D placement.** In stage 2, keep components as full-depth columns from the 2D layout (3D agrees with the designer), or let
   a packer stack small parts in Z (more realistic, disagrees with the designer)? *Default: columns from the layout.*
6. **Bulkheads.** Keep DamageSim3D's four fixed bulkheads, or pass Pulsar's layout section breaks? *Default: keep the four until
   phase 5 works.*
7. **Live fires and leaks.** Should fires and leaks become ship state in the game (a damage panel, fires burning between fights,
   damage control)? *Default: not in this plan; its own plan after phase 3.*
8. **Replay window home.** The Hit Replay window is a dev tool, opened also from ship logs. Should it become a player window
   once the 3D tab works? *Default: keep it where it is until it has been played.*
9. **Embedding vs porting.** OK to port `XRayRenderer` into Pulsar (keeping its LGPL notice) rather than load DamageSim3D's
   viewer? *Default: port.*
10. **Forms (§9).** A shell's top and bottom are open (Column) or thin to nothing (revolved forms); contents loss is not applied
    to colonies; DamageSim3D reports losses only through the gas sim, over time; no ship-log line for lost contents. Solids are
    capped at the hull's diameter D, but `HullOf` gives a narrow section a half-height of its half-width, so a part there can
    stand above the hull, and a lopsided outline (a shuttlebay on one side) gets a symmetric hull as wide as its wider side.
    *Defaults: as built, each its own change if wanted.*

## 9. 3D forms and volume, interior blocks, engine items for Marie

Jon's decisions of 15 Dec 2026. Pulsar's side (9.1 to 9.3) is built on `material-tidy` with contract 1.6.0; the engine items (9.4)
wait for Marie.

### 9.1 Forms in the Shape data

* Every shape zone has a 3D form: `Column` (a box), `Cylinder` (axis fore-aft), `Sphere` or `Bell`. It is set on the zone
  (`ShapeZone.Form`) or on the shape (`ComponentShapeSpec.Form`); otherwise a Bell op is `Bell`, a thruster (a component with
  `NewtonionThrustAtb`) is `Cylinder` and everything else is `Column` (`ComponentShapes.FormOf`). The Tank fallback shape is
  `Cylinder`.
* Basemod Forms (branch `component-forms`, 16 Dec 2026): every ship and missile part names its form. `Cylinder`: engines, the
  missile SRB and liquid engine, the fuel tank, reactors, crew quarters, passenger hold, bridge, the sensors, the alcubierre
  drive, warheads and the missile electronics suite. `Sphere` zones: the active sensor's aperture, the turrets (CIWS, point
  defence, laser), the jump drive's containment and field generator, the alcubierre's field projector, the gravitational
  surveyor's gradiometer, the APHE nose and the seeker dome. Gun barrels and rails are `Cylinder` zones. Electronics, batteries,
  fuel cells, holds, launchers, solar arrays, fire control and the shipyard stay `Column`. The RTG is a `Cylinder` with `Column`
  fins and a Surface mount (Port, Starboard). Nozzle zones stay `Bell` through the op.
* The shape editor has a Form (3D) box for the shape and for each zone ("default (X)" names the form it stands for) and a side
  view under the plan: each zone's solid height and form against the hull's diameter, for a part width the user sets.

### 9.2 The volume rule

* The footprint is the designer's layout. Heights follow the fit rule (`ZoneSolids.Heights`, 16 Dec 2026), and no solid stands
  taller than the cap, the hull's diameter D:
  * A part with Column zones: each round form (Cylinder, Sphere, Bell) is as tall as its zone is wide, so it is round. The Column
    zones share one height and hold the rest of the design volume (`VolumePerUnit`), up to D.
  * A part of round forms only (a tank, a reactor vessel): one scale for all, each that many times its width tall, so they hold the
    design volume, or all stand at D.
  * A part capped at D holds less than its design volume: its footprint is partly empty space round a barrel or a dome. On the five
    stock ships checked, the solids hold 74–97% of the design volume (the big tanks and holds are the ones capped).
* The section of a zone's solid per metre of height is its form factor × (L·W − hollow L·W), the factor being 1 for a Column
  (π/4 for an elliptic one: a Disc or Bell op), π/4 for a Cylinder, π/6 for a Sphere and π/4·∫w² for a Bell.
* The old share rule is kept, capped, for a part without a volume and where the round forms alone would hold more than the
  volume (overlapping zones): h0 = design volume / Σ zone plan areas (a rect zone its box, a shell its rim, a disc π/4·L·W, a bell
  L·W·mean width), each zone its plan-area share, so a rect Column is h0 tall, a rect Cylinder 4h0/π and a rect Sphere 6h0/π.
  Since the plan slice is πD/4 deep, h0 is about πD/4, so a Sphere under the old rule stood about 1.5 D tall.
* Small parts stand thin and tall (a 0.3 m³ sensor is 0.19 m across and D tall): their footprint is the volume over the slice
  depth πD/4, as in the designer, so they span the hull's depth (open question 5).
* A shell's hollow has the shell's form and full height, so the contents zone fits it exactly. The cost: a Column shell is open at
  top and bottom, a revolved shell thins to nothing there.
* `ShipSceneBuilder` gives every scene block its zone's solid (`ModuleVolume3D.Solid`, `ZoneId`, `VolumeM3`; contract
  `ZoneSolid3D`). The scene hash covers structural solids only, so it changes once (engine blobs drop, health kept) and not when
  stores change.

### 9.3 Interior blocks: how Pulsar's zones map onto the engine's

What Jon and Marie discussed on 14 Dec, "blocks of material inside components", is in Pulsar already: a component is its zones,
and each zone is one or more scene blocks, each with one material.

* A structural zone (wall, casing, nozzle) is one block of its PartMat, in its zone's solid.
* A contents zone is the store's goods. A plain store is one block. A bipropellant store is two blocks, fuel and oxidiser (the
  material-data-tidy split). Both blocks share the zone's one `ZoneSolid3D`, each with its own span along the axis
  (`SpanFrom`/`SpanTo`): fuel aft, LOX fore, as before. The cut sits where the volume shares meet: linear for a Column or Cylinder,
  3s²−2s³ for a Sphere, the cumulative ∫w² for a Bell. Its box (`ModuleVolume3D` centre and half extents) covers only its span.
* These are the "big blocks" the engine should split at a breach: one block of one material in a known solid. A hole in the
  LOX span should vent LOX and leave the fuel span sealed. SandSim does this already (each block is painted as its own material in
its top-down plan). DamageSim3D cannot yet (one
  hitbox, one contents material and one fuel species per module; 9.4).
* Contents loss (contract 1.6.0, `DamageResult.ContentsLost`): an engine reports per slot and material key the kg its blocks lost.
  Pulsar applies the limiting share (material-data-tidy, "Loss rule"): per block f = min(1, lost / block mass); a resource in a
  slot loses the largest f of its blocks × its mass in that slot; slots add up; whole units, taken off the ship's cargo store.
  Ships only (a colony column holds several installations under one slot). SandSim 0.9.0 measures each contents block's own
  material still inside its bounds. The DamageSim3D wrapper 0.6.0 measures each tank module's gas-sim fuel before and after a
  resolve, as a share of the slot's fuel blocks (gas on only; otherwise null). Simple leaves it null.

### 9.4 Engine items for Marie

| Item | Why | Phase |
|---|---|---|
| Placed modules skip `PackModules` (box or solid and compartment from the caller) | Hits land where Pulsar laid them out | 5 |
| Caller hull outline and stations in `ShipSpec` (and gas spaces from them) | DamageSim3D's hull is Pulsar's hull | 5 |
| Caller bulkhead stations | Compartments match Pulsar's section breaks | 5 |
| Cylinder and sphere module solids (hitbox and volume; Bell as a cone or a profile) | Round tanks and engines are round, as `ZoneSolid3D` says | 5 |
| Per-zone contents blocks: more than one contents material per module, each in its own span of the solid, its own breach and leak | One half of a split tank can breach alone | 7 |
| Contents-loss output: kg lost per module and contents material at the hit (spilled, vented, burned), not only through the gas sim's later state | The wrapper reports `ContentsLost` at the hit and with gas off | 7 |
| `SelfOxidisedFraction` (or a per-material oxidiser share): fuel that brings its own oxidiser burns without outside O₂ | Solid propellant, a mixed spill | 7 |
| Burnable mass per module and a second fuel species, so a metal fire (magnesium, aluminium, titanium) burns its structure apart from the tank's fuel | Metal fires from the material-data tidy reach DamageSim3D | 7 |

Phase 7 (new): **interior blocks and contents.** Marie first, then the wrapper (S–M): map each `ModuleVolume3D` contents span to
an engine contents block, read the engine's contents-loss output, pass `SelfOxidisedFraction` and metal fuels. Pulsar's side needs
nothing more.

### 9.5 API request for Marie: a placed ship (phase 5 items, asked with phase 7)

Written 16 Dec 2026 (branch `component-forms`). This is the smallest addition to `ShipSpec` that lets DamageSim3D's ship be
Pulsar's ship. It covers the first four rows of §9.4. Every new field is optional: null keeps today's behaviour (octagon hull,
`PackModules`, four bulkheads), so old callers and saved blobs are unaffected.

**What the wrapper sends today, and the stopgap.** The wrapper sends L, beam, D, armour per zone, materials, and one
`ComponentSpec` per slot (id, name, category, mass, volume, HP). Since wrapper 0.7.0 it lists components fore to aft as Pulsar laid
them out (slot box centre X, nose first). `PackModules` keeps that input order within a compartment and category, so two holds
keep the designer's order. Compartments, positions and shapes are still the packer's.

**Frame and units.**
* Pulsar's ship frame: +X the nose, +Y port, −Y starboard, +Z up out of the plan.
* The origin is the layout's origin, not the hull's middle. The Tanker runs from X −25.44 (the nozzle lip) to +31.26 (the nose).
  The engine should take X as given, or say where it wants 0 and the wrapper will shift.
* Units are metres, m³ and kg.
* If the engine's own frame differs (bow at −X, Y up), say so and the wrapper converts. All numbers below are in Pulsar's frame.

**1. Hull stations** (`ShipSpec.Stations`):

```csharp
public sealed record HullStationSpec(float X, float YStarboard, float YPort, float ZHalf);
public IReadOnlyList<HullStationSpec>? Stations { get; init; }   // X ascending, aft to fore; at least 2
```

* Between stations the hull is straight (linear in X).
* At a station the section spans Y from `YStarboard` to `YPort`, and Z from −`ZHalf` to +`ZHalf`. The engine may keep its octagon
  section scaled to that box.
* Port and starboard are separate because outlines can be lopsided: a shuttlebay straddling one side makes the Tanker
  −7.08 … +15.57 m across.
* The hull mesh, `SectionAt`, `InsideHull`, `HullVolumeBetween` and the gas spaces all come from these stations. When `Stations`
  is given, L and beam follow from them.

Tanker (D 14.72 m), a few of its 25 stations (`ZHalf` = min(D/2, the larger |Y|), as `HullOf` makes it today):

| X | YStarboard | YPort | ZHalf |
|---|---|---|---|
| −24.94 | −1.20 | 1.20 | 1.20 |
| −20.99 | −5.15 | 5.15 | 5.15 |
| −9.26 | −5.15 | 7.89 | 7.36 |
| 13.40 | −7.08 | 15.57 | 7.36 |
| 24.18 | −1.58 | 15.27 | 7.36 |
| 31.26 | 0 | 0 | 0 |

**2. Bulkheads** (`ShipSpec.BulkheadX`):

```csharp
public IReadOnlyList<float>? BulkheadX { get; init; }   // ascending X, metres
```

* Each value is a transverse bulkhead across the whole section at that X.
* The compartments are the spaces between bulkheads, aft to fore.
* Null keeps the four at 0.05, 0.32, 0.64 and 0.84 of L.
* Which X values Pulsar sends is Pulsar's choice (open question 6).

**3. Module solids** (`ComponentSpec.Solids`):

```csharp
public enum SolidShape { Box, Cylinder, Sphere, Bell }
public sealed record SolidSpec(SolidShape Shape, Vector3 Centre, Vector2 Axis, float Length, float Width, float Height)
{
    public bool Elliptic { get; init; }                 // Box only: the ellipse inscribed in the plan section
    public float HollowLength { get; init; }            // hollow of the same shape and height, centred; 0 = solid
    public float HollowWidth { get; init; }
    public IReadOnlyList<Vector2>? Profile { get; init; } // Bell only: (t, w), t 0 = exhaust lip (aft) .. 1 = inlet (fore), w share of Width/Height
    public string? MaterialKey { get; init; }           // a ShipSpec.Materials key (phase 7: a contents block's own material)
    public float SpanFrom { get; init; }                // phase 7: this block's span along Axis, 0 aft .. 1 fore
    public float SpanTo { get; init; } = 1;
}
public IReadOnlyList<SolidSpec>? Solids { get; init; }   // on ComponentSpec
```

The shapes:
* `Axis` is the solid's length direction (aft to fore of the part), a unit vector in the plan (Z 0).
* A Box is `Length` × `Width` × `Height`.
* A Cylinder runs along `Axis` with an elliptic section `Width` × `Height`.
* A Sphere is an ellipsoid with axes `Length`, `Width` and `Height`.
* A Bell is turned about `Axis` with the section `w·Width` × `w·Height` at each station.
* The solids are exactly `ZoneSolid3D` (contract 1.6.0), so the wrapper copies them without working anything out.

A component with `Solids`:
* is not packed: its hitbox is its solids (exact, or the engine's own tessellation);
* has a volume that is the sum of the solids' volumes, less their hollows;
* sits in the compartment that holds its solids' bounding-box centre X.

A component without `Solids` is packed as now, into what is left.

Tanker examples (all with Axis (1, 0), Z centre 0, Height 14.72 = D, the cap):

| Component, zone | Shape | Centre X, Y | Length × Width | Hollow | Volume m³ | Note |
|---|---|---|---|---|---|---|
| Fuel Tank 3000 m³, wall | Cylinder | 3.03, 0 | 19.73 × 13.15 | 18.68 × 12.10 | 387 | its PartMat |
| Fuel Tank 3000 m³, contents | Cylinder | 3.03, 0 | 18.15 × 12.10 | – | 2,539 | phase 7: two blocks, span 0–0.45 and 0.45–1, fuel and oxidiser keys |
| Crew Quarters 10, pressure hull | Cylinder | 17.57, 2.20 | 4.79 × 3.19 | 4.41 × 2.81 | 34 | |
| Raptor (Vac), nozzle | Bell | −25.44, −0.50 | 0.53 × 0.61 | – | 1.9 | Profile (0, 1) … (0.85, 0.30) … (1, 0.55) |
| Alcubierre-White 2k, field projector | Sphere | −22.74, 0 | 0.47 × 0.24 | – | 0.85 | |

The Tanker sends 16 components with 59 solids. The engine needs nothing else from Pulsar to place them: roles, mass, volume and HP
stay as `ComponentSpec` has them now.

**4. Phase 7 on the same records.** A contents zone is one `SolidSpec` per block, sharing the zone's solid with its own `SpanFrom`
and `SpanTo` and its own `MaterialKey`. A bipropellant tank is two such blocks, fuel aft and oxidiser fore. The rest of phase 7
(contents loss at the hit, `SelfOxidisedFraction`, metal fuels) is as in §9.4.

**What the wrapper does once these land:**
* `Stations` from `scene.Hull`, adding port and starboard. This needs `HullStation` to carry both, or the wrapper reads the
  outline.
* `BulkheadX` from Pulsar.
* `Solids` from each slot's `ModuleVolume3D.Solid`.
* It stops sorting the components fore to aft; that sort was only the stopgap.

## Progress

**Phase 1 (15 Dec 2026, branch `ds3d-phase1`; wrapper branch `phase1`).**

* Contract 1.2.0: `SceneModule`, `ModuleRole`, `ModuleMount`, `HullZone`, `HullBody3D`/`HullStation`, `ShipScene.Modules` and `.Hull`;
  `ArmorPlate3D.SlotId`/`Zone`/`Layer`/`StandoffM`; `DamageCaps.ElapsedTime`, `ShipDamageState.AsOf`/`ChangesOverTime`.
* Pulsar: `DamageRoles` (§3.3 table), `ShipDesignLayout.OrdnanceStoreTypeId`; `ShipSceneBuilder` emits modules, the hull body and zoned
  plates (one per outline edge, as before) and hashes them; `DamageService.BringUpToDate` (empty batch at the ship's time), called by
  `EngineGameServer` before each clock advance's ship push for ships whose saved state `ChangesOverTime`.
* Wrapper: engine vendored at d8aa058; snapshot blob (schema 2) with a one-time schema 1 log migration; elapsed-time fire and gas;
  `ShipSpec` from modules (names, role categories with Weapon, HP formula on Pulsar's volume), real hull diameter, armour per zone and
  layer as `MaterialSpec`; DamageSim3D-only material physics in the plugin's `Data/materials.json`. `ArmourOf` is gone.
* Not done here: `KnownArmor` into `armor.json` (§3.5, a data change of armour numbers); per-slot `ModuleVolume3D` (still per block);
  module and contents materials (`ComponentSpec.Material`/`Contents`); the replay tables (phase 3); a log line for fire damage found by
  `BringUpToDate`.

**Materials (15 Dec 2026, branch `ds3d-materials`; wrapper branch `materials`).**

* Wrapper 0.2.0 (old blobs drop, health kept), engine vendored at 23d2fcf (`MaterialDatabase`, caller material table, key references,
  projectile materials). Every scene `MaterialProfile` goes into `ShipSpec.Materials` by key; plates are `ZoneArmour.Of(key)` or
  `ArmourLayer.Ref(key, mm, standoff)`; each module names its structure (heaviest non-goods block) and a fuel tank its fuel
  (`ContentsKey`); a kinetic round fires as `ProjectileSpec.MaterialKey` = the hit's projectile key (no density guess).
* Data: the plugin's `Data/pulsar-materials.json` is in DamageSim3D's own moddable format (schema 1), loaded as a mod layer over the
  engine's built-in file; every `*.json` in the plugin's `Data/` is a layer. Entries for ceramic, plastic, carbon fibre, copper, RP-1 and
  hydrogen, sourced. Ceramic's hardness 1400 is a `profileOverride`, provisional until Jon decides where real hardness lives.
* Blob schema 3: the material table and the used file entries' hashes before the snapshot; a refused snapshot names the changed materials.
* Pulsar: "Fire aboard: N components damaged." in the ship's log when `BringUpToDate` finds fire or venting damage.

**Phases 3 and 4: replay tables and the 3D X-ray (15 Dec 2026, branch `material-tidy`; wrapper branch `material-tidy`).**

* Contract 1.5.0 (§4.3, all init-only or new records): `DamageReplay.Model` (`ReplayModel3D`, `ReplayPlate3D`, `ReplayModule3D`), `.Shots`
  (`ReplayShot`, `ReplayImpact`, `ReplayShotEvent`), `.Modules` (`ReplayModuleStatus`); `ReplayRay.Kind`. Beyond the sketch: `ReplayRay.StartS`
  and `.EndS` (a ray's own times, so the X-ray can grow it as the original viewer does), `ReplayPlate3D.Normal` (the engine's outward normal; the
  triangle's winding is not promised) and `.Hits`, and `ReplayShotEvent.Penetrated`, `.VelocityBeforeMs`, `.VelocityAfterMs` (the callouts use them).
* Wrapper `ReplayBuilder` (still 0.5.0; the blob is unchanged): for Keyframes and Full, the model (plates deduplicated onto shared corners),
  one record per shot in the replay's clock (shots end to end as before), events with the module whose box holds them, every module's HP
  before (at the batch's start) and after with its flags, and each ray's kind and times. Moments only: none of them.
* Hit Replay window (dev tools, as decided): with any of the records it shows tabs Plan, 3D X-ray, Shots, Events and Modules; the Modules
  table replaces the slot table under the plan and the X-ray. All share the step slider and Play; the X-ray's time is the shown frame's,
  moving smoothly towards the next while playing. A shot or event row moves the playhead to it. Without the records the window is unchanged.
* 3D X-ray: `XRayRenderer.cs` in `Pulsar4X.Client.Host/DevTools` (LGPL notice kept), with `XRayCamera` (orbit: left drag, pan: right or
  middle drag, wheel zoom, double-click frames; Front, Side, Top buttons), hull by thickness, zone or plain, bulkheads, wireframe, callouts,
  hull and module alpha. Module health at the playhead comes from the frames, starting from the HP before the batch.
* "DamageSim3D test hit (dev)" in the viewer's list: three made-up hits on the local player's biggest ship, resolved by the packaged engine
  with a full replay, nothing applied (`DamageSim3DTestHit`).
* Not done: a module hover tooltip in the X-ray, the Shots tab's "modules hit this shot", debris-cloud records (only their tracks as rays),
  the original's aim preview (Pulsar has no aim here), Api DTOs for a networked client (§7), SandSim's vendored contract copy (still 1.4.0;
  binary compatible).

**Forms, zone solids and contents loss (§9; 15 Dec 2026, branch `material-tidy`; wrapper and SandSim branches `material-tidy`).**

* Contract 1.6.0 (init-only or new): `ModuleVolume3D.ZoneId`, `.Solid`, `.SpanFrom`, `.SpanTo`, `.VolumeM3`; `ZoneSolid3D`, `SolidForm`;
  `DamageResult.ContentsLost`, `ContentsLoss`.
* Pulsar: `ZoneForm` on shapes and zones, `ComponentShapes.FormOf`, `ZoneSolids` (volume rule, cuts), `ShipSceneBuilder` solids per block,
  `DamageResultApplier.TakeContentsLost` (limiting share), `DamageService.Merge` keeps the losses; basemod Forms (§9.1).
* SandSim 0.9.0 fills `ContentsLost`; zone solids not used (it simulates the plan). DamageSim3D wrapper 0.6.0 fills it from the gas sim;
  zone solids not used until phase 5.
* Not done: the engine items of §9.4; a Form control in the shape editor; colony contents loss; a ship-log line for lost contents.


**Component forms (16 Dec 2026, branch `component-forms`; wrapper branch `component-forms`).**

* Fit rule (§9.2): no solid stands taller than the hull's diameter D. Round forms are round beside Column zones, and an all-round
  part scales to hold its volume. On the Donnager, Freighter, Gunship, Tachi and Tanker, the zones taller than D went from 192 to 0.
* Basemod forms for every ship and missile part (§9.1). The shape editor has a Form (3D) box per shape and zone and a side view.
* DamageSim3D wrapper 0.7.0 (engine unchanged at 46a0bce; old blobs drop once, health kept): components go in fore to aft as laid
  out, so the packer keeps the designer's order within a compartment and category.
* SandSim unchanged: it simulates the plan, so it already matches the designer.
* §9.5 asks Marie for a placed ship (stations, bulkheads, module solids).
* Not done: the engine side of §9.5; `HullOf` still gives a narrow section a half-height of its half-width (parts there can stand
  above it) and a lopsided outline a symmetric hull (open question 10).

**Placed ships (16 Dec 2026, branch `placed-hulls`; wrapper branch `placed-hulls`; not played).**

* Engine vendored at c993db1 (Marie's placed-ship API of §9.5, phase 7 contents and metal fire, oxygen-aware fire). Wrapper 0.8.0
  (old blobs drop once, health kept; checked by saving a ship with a 0.7.0 blob, loading it and hitting it).
* Contract 1.7.0 (init-only or new): `MaterialProfile.OxidiserFraction` (basemod lox 1, blended by mass, in the scene hash only when
  set); `ReplayModule3D.Solids` (`ReplaySolid3D`).
* Hull: stations from the slice's armour outline, port and starboard apart (open question 10's lopsided outline); Z half is the larger
  |Y| at the station, at most D/2, at least 5 mm; ends narrower than 1 cm are points. Bulkheads: the old shares (0.05, 0.32, 0.64,
  0.84 of the length) moved into the nearest gap between placed components, dropped if within 0.5 m of an end or another bulkhead.
* Components: each block's `ZoneSolid3D` as a `SolidSpec`; a store's fuel and cargo blocks are contents blocks with their own
  material (a biprop tank's fuel aft, its oxidiser fore); a block without a solid is a box of its bounding box. `ContentsKey` is
  the fuel's own key; `SelfOxidisedFraction` from the blocks' `OxidiserFraction`; burnable mass is the non-goods blocks with a heat
  of combustion and a combustion product. A ship the engine refuses (`ValidatePlaced`) or a scene without a hull keeps the octagon,
  and the reason is logged once per scene.
* Contents lost for a placed module: the engine's lost share per material key, applied to Pulsar's goods of that key (the engine
  fills a block to its volume, so its kg are not the ship's). Fire options `ds3d.fire.oxygenExponent`, `.enrichedFlameGainK`,
  `.enrichedIgnitionDrop` (Marie's defaults 1, 800 K, 0.25).
* Hit Replay X-ray: a placed module is drawn as its solids (contents tinted), with METAL FIRE and LOST callouts. Dev autotest
  `--dev-autotest-placed-hulls` (Truman, Tachi, Tanker; test hits plus two slugs into a biprop tank).
* Not done: designer bulkheads (Pulsar has no bulkhead data); the engine taking Pulsar's contents mass (engine request).

**Placed-ship feedback (16 Dec 2026, branch `ds3d-feedback`; wrapper branch `ds3d-feedback`; not played).**

* Engine vendored at 6e75361 (Marie's answer to the placed-hulls requests). Wrapper 0.9.0, blob schema 4 (0.8.0 blobs drop once,
  health kept).
* Contents mass: each contents block carries Pulsar's stored kg (`SolidSpec.ContentsMassKg`; the engine clamps a mass over the
  block full at the material's density). The blob keeps the masses the model was built with (the engine's fingerprint holds
  them), and each `PrepareScene` sets the session's blocks to Pulsar's stores, so a tank being drawn down keeps its session.
  Contents lost stays a share of Pulsar's blocks: a stock methalox tank is clamped to about 85 % of its store (agent note).
* Metal fire: a hit only lights it (the engine's block −1, 0 kg record is never read as a mass). The structure burns over game time,
  in the gas sim's air or, with `ds3d.gas` off, at the normal-air rate until it is gone; the captured state says
  `ChangesOverTime` while it burns, so Pulsar's `BringUpToDate` keeps sending empty batches. Contract 1.8.0
  `DamageResult.StructureLost` (slot, material, kg) reports what burned, and `DamageResultApplier` takes it off the ship's dry
  mass (`DamageApplication.StructureLostKg`). The X-ray shows METAL FIRE at the hit and no tonnage.
* Exact solids for blast and fragment reach: nothing to call; same shots, same outcomes (the Gunship raking round still destroys
  19 components).
* Hull: an end narrower than 1 cm is passed as it is with Z half 0 and the engine makes it a point (`HullStationSpec.PointTolerance`).
* Dev autotest `--dev-autotest-placed-hulls` adds the Gunship's raking round, a Freighter hold with 2 t of tungsten, and follows a
  lit metal fire over game time (+100 s, 1 h, 1 d, 5 d, gas on and off).
* Not done: a destroyed component changes the scene hash, so the session (and a wreck's metal fire) is dropped at the next batch
  (agent note).
