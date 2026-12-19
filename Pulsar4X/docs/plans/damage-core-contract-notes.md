# Damage core contract — notes

2026-12-12. Branch `damage/core-contract-simple`. The pluggable damage-engine contract, the "simple" engine and the game-side plumbing. Parent plan: [damage-system.md](damage-system.md).

## As built

- **`Pulsar4X.Damage.Abstractions`** (new project, net10.0, no Pulsar references, no packages). Everything an engine sees or returns: `DamageCaps`, `DamageCost`, `DamageEngineInfo`, `DamageEngineContext`, `IDamageEngineFactory`, `IDamageEngine` (with a default `ResolveAsync`), `IDamageScene`, `IDamageOverlay`; `Vec2d`, `Vec3d`, `Rect2d`, `ImpactGeometry`; `DamageBatch`, `DamageEvent` (`KineticHit`, `BeamHit`, `BlastHit`), `DamageBudget`, replay records; `DamageStatus`, `DamageResult`, `ComponentDamage`, `Breach`, `DebrisBody`, `ShipImpulse`, `EnergyReport`, `ShipDamageState`; `ShipScene`, `MaterialProfile`, `SceneSlice`, `SceneBlock`, `BlockShape`, `BondKind`, `BlockContents`, `Scene3D`, `ArmorPlate3D`, `ModuleVolume3D`.
- **Ship frame.** +X nose, +Y port, −Y starboard, Z up out of the plan (0 on the 2D map). The first slice is the top-down plan: `WidthM` fore–aft, `HeightM` port–starboard, `DepthM` its thickness. `ImpactGeometry.EntryM` is any point on the incoming line; engines cast from there and take the first surface as the real entry.
- **Slots.** `ComponentInstance.SlotId` is saved. `ShipFactory.CreateShip` gives `r<row>.<n>:<design id>` (`ShipFactory.SlotIdFor`), following the design's front-to-back rows. An instance added without one (refit, old save, colony installation) gets `<design id>#<n>`, lowest free n, from `ComponentInstancesDB.AddComponentInstance`; a clash also gets a new one. `ComponentInstancesDB.BySlot` is rebuilt on load.
- **Blocks sharing a slot** report one `ComponentDamage`; its health is the mass-weighted mean Σ(mass × health) / Σ mass. The simple engine treats the slot's blocks as one body of their summed mass, which gives the same thing.
- **`ComponentInstance.IsWorking`** = `HealthPercent > Math.Clamp(StopWorkingAtPercent, 0, 0.99)`. Used by `StorageSpaceProcessor` and `GameProjector` in place of the raw compare, so a design with `DestructionPercent` ≥ 1 (the solar array data) works at full health. Data not edited.
- **`ShipFacing.GetFacing(entity, time)`**: burn (`NewtonMoveDB.ManuverDeltaV`, non-zero) → warp (`WarpMovingDB.Heading_Radians`) → prograde (orbit or Newton velocity relative to the parent) → world +X. `ToShipFrame`, `ToWorld`, `ImpactFrom(worldTravelDirection)` (entry 1 km up the line, aimed at the centre).
- **`game.Damage`** (`DamageService`, not saved): `Registry` (`DamageEngineRegistry`), `EngineIdFor`, `IsOutOfPlayerView`, `ResolveAndApply(ship, events, attacker)`. It builds the scene (`ShipSceneBuilder`), the prior state (health by slot from the live components, plus the engine's blob from `ShipDamageStateDB` when engine id, version, scene hash and blob schema all match), draws the batch seed from the system's RNG stream, resolves and applies.
- **Fallbacks to simple**: unknown engine id, factory throws, engine lacks the cap for an event in the batch, `Resolve` throws, returns `Failed`, or a deferred engine passes its watchdog (30 s default).
- **Deferred engines** run `ResolveAsync` and the tick blocks on it, so the game clock waits.
- **`DamageResultApplier.Apply`**: maps `SlotId` through `BySlot` (unknown slots ignored), sets `HealthPercent` (clamped 0..1), counts parts that stop working, removes a part at 0 or `Destroyed`, destroys the ship (`ShipFactory.DestroyShip`; a non-ship is `Destroy()`ed) when none are left, else `ReCalcAbilities` + `ProcessorManager.RecalcEntity`. `Cancelled` and `Failed` change nothing.
- **Settings** (`GameSettings`, saved): `DamageEngineId` ("simple"), `DamageEngineOptions` (string → string), `UseSimpleForOutOfViewNpcCombat` (true). Out of view = no player faction owns either side and none has a sensor contact on either in the target's system (`EntityManager.HasSensorContact`, added; it does not create contact lists the way `GetSensorContacts` does). Player factions are every `Player`'s access-role factions except the space master's, plus `LocalHumanFactionId`, minus the game-master faction.
- **`BeamWeaponProcessor.OnHit`** builds a `BeamHit` (energy `beamInfo.Energy`, wavelength `beamInfo.Frequency` which holds nm, 1 s, smallest spot) from the beam's velocity in the target's ship frame and calls `game.Damage.ResolveAndApply`. The hit event text now reads "Target hit: n components damaged, m destroyed".
- **Legacy `SimpleDamage`** removed: nothing in WeaponMissile or elsewhere used it.

## The simple engine formula

Id `simple`, version 1, caps Kinetic | Beam | Blast | PriorHealth | Deterministic | ThreadSafe, cost Instant. One slice (the first). Armour = blocks with `BlockContents.Armor`; everything else is grouped into slots.

1. **Line.** From `EntryM` along `Direction` (XY). If it misses every block, it is re-aimed through the centre (the weapon already rolled to hit).
2. **Plate.** The first armour block the line enters. Thickness t = `ThicknessM` (or the block's smaller side).
3. **Incoming energy E and what the plate can soak:** `armourStop = t × A × U`.
   - Kinetic: E = ½ m v². Projectile radius r = given, else ∛(3m / 4πρ) with ρ from its material or 7850 kg/m³. A = π (3r)². U = armour tensile strength (Pa = J/m³).
   - Beam: reflected = E × armour reflectivity, E′ = E − reflected. A = π max(r_beam, 0.01 m)². U = ρ c_p (T_melt − 300 K), the heat to bring the plate to melting.
   - Blast: presented area P = (|d_y| × WidthM + |d_x| × HeightM) × DepthM; E = yield × min(0.5, P / 4π s²), s = max(standoff, 0.1 m). A = P. U = tensile strength.
4. **Through** = max(0, E − armourStop).
5. **Kinetic and beam**: the slots whose blocks the line enters, nearest first (ties in scene order). If the line passes between them, one slot is picked by mass (seeded roll). Each slot takes up to `health × mass × W` of what is left, losing `taken / (mass × W)` health; the rest goes on to the next slot; anything left at the end escapes.
6. **Blast**: Through is shared over every slot by weight `mass × (0.5 + roll) / (1 + depth / length)`, depth measured along the line from the plate; same health loss rule, capped at 0.
   - A contact blast (`BlastHit.IsContact`, HESH) splits E: `ContactSpallFraction` (0.2) is spall that passes the armour, the rest is gas soaked as above; both are then shared the same way. `PadRadiusM` is not used.
   - A `KineticHit` with an `InternalBurst` (APHE) requires Kinetic | Blast, so an engine without blasts never gets it. In simple the penetrator runs as step 5; if the plate stops it, the burst (`InternalBurstSpec.EnergyJ`: yield plus fragment energy) goes off on the hull as a standoff-0 blast. Otherwise it goes off inside at the first of: entry + speed × fuze delay, half way through the slot that stopped the penetrator, or where the line leaves its last slot; the energy is shared over every slot by `mass × (0.5 + roll) / (1 + distance from the burst / length)`, no armour, at W of blasts.
7. W (wreck energy) = 1e5 J/kg by default, option `simple.wreckEnergyJPerKg`.
8. **Randomness**: each event gets its own `Pcg32Random(SeedTree.Mix(seed ^ SeedTree.Mix(index + 1)))`. Events are planned (geometry, rolls) in parallel when `ThreadCount` > 1 and applied in order, so 1 and N threads give the same result.
9. Armour does not wear (see question 3).

## Scene builder (interim, until layout step C)

Superseded: the scene is now built from the ship layout and component shapes, see [damage-wire-layout-scene-notes.md](damage-wire-layout-scene-notes.md). The interim description below is kept for history.

`ShipSceneBuilder.Build`: the design's rows, nose first; each live component a square of side ∛volume (at least 0.1 m), rows centred port–starboard; slice depth = the largest side. Extra components (not on a design row slot) go behind, one row per design. Four armour plates (`armor.fore`, `armor.aft`, `armor.port`, `armor.starboard`) of the design's armour, thickness mm / 1000, around the lot. Scene hash: FNV-1a 64 over design id, version, slice size, every material and every block (invariant culture). Health is not in the hash; losing a part changes it.

Materials (`DamageMaterials`): handbook values for stainless steel, aluminium, titanium and plastic armour (keyed by the armour's resource id, density from the blueprint); any other armour from its blueprint (TensileStrength read as MPa). Every component design gets its own blend `component:<design id>` at the design's density with generic structure-and-machinery properties.

## Open questions

1. **Wreck energy 1e5 J/kg** is a guess (about a tenth of melting steel from cold). Laser pulse energies and railgun masses in basemod have not been checked against it; balance needs a pass.
2. **Reflectivity is one number per material**, not per wavelength. Steel armour is 0.6, aluminium 0.9, so lasers lose most of their energy on bright armour. The blueprint defaults (`PhotonReflectivityPeak` 0.95) are not used for the four known armours. Should `MaterialProfile` carry a reflectivity band, or should the scene builder pick the value for the hit's wavelength?
3. **Armour does not wear** in the simple engine. Wear needs armour health somewhere: a slot Pulsar keeps (in `ShipDamageState.HealthBySlot` and a datablob) or the engine blob. Which?
4. **Interim layout** (done, see [damage-wire-layout-scene-notes.md](damage-wire-layout-scene-notes.md); slot ids kept as `r<row>.<n>:<design id>`): square components by ∛volume. Replace with the layout work (step C), which should also own the slot ids (keep `r<row>.<n>:<design id>` or switch to layout cell ids?).
5. **Component material blend** is generic. The design's resource costs could weight real material profiles once minerals and materials carry physical properties.
6. **Engine choice when an engine lacks a cap**: the whole batch goes to simple. Alternative: split the batch by event type.
7. **Seed source**: the target system's runtime RNG stream (one draw per batch). This keeps saves deterministic but means a damage roll shifts every later roll on that system. A seed derived from (master seed, ship id, game time) would not.
8. **Deferred engines block the tick** in place. A real "clock waits" path (pause the clock, resolve off-thread, apply on completion) is not built.
9. **Player factions** for the out-of-view rule come from `Game.Players` access roles and `LocalHumanFactionId`. Spectators, or allies sharing sensors, are not considered.
10. **Thread count** for engines created by `DamageService` is 1. Should it come from `GameSettings.EnableMultiThreading`, or a new setting?
11. **Event text** on a beam hit changed from "Target hit for N damage" to a count of components damaged and destroyed. Fine for the log?
12. **Old saves**: instances without a `SlotId` get the fallback id at load. Not a migration, just a default.

## Leftovers

- Missiles (`WeaponMissile`, not touched here) do not call `game.Damage` yet.
- `DamageComplex` and `DamageVeryComplex` were removed 2026-12-12 (`damage/ui-settings-cleanup`). `ComponentPlacement` and `EntityDamageProfileDB` stay in `GameEngine/Damage/` as the designer preview until layout step C. `ShipFactory` still adds the design's `EntityDamageProfileDB` to each new ship.
- The settings window's Game tab has a Damage Engine section (2026-12-12): a combo of the registered engines (`DamageEngineId`) and "Use Simple for out-of-view NPC combat" (`UseSimpleForOutOfViewNpcCombat`), through `GameRules`. No UI for `DamageEngineOptions` yet.
