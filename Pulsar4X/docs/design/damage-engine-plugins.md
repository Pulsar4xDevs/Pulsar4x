# Damage engine plugins

How a damage engine that is not built into Pulsar4X (for instance SandSim's `Pulsar4X.Damage.SandSim` adapter) gets into the game, and how
to read the ship scene it is given. The contract itself is `Pulsar4X.Damage.Abstractions` (net10.0, no Pulsar4X references).

## Folder layout

```
<app>/damage-engines/                    (DamageEnginePluginLoader.DefaultPluginsPath, next to AppContext.BaseDirectory)
  sandsim/                               one folder per engine; the name is free
    Pulsar4X.Damage.SandSim.dll          the plugin: references Pulsar4X.Damage.Abstractions
    SandSim.Core.dll                     a dependency: managed, loaded on demand from this folder
    libsandsim_c.so | sandsim_c.dll      a native library, found by the plugin's DllImport / NativeLibrary calls
    Pulsar4X.Damage.SandSim.deps.json    optional; used when present
    runtimes/<rid>/native/...            optional; also searched for native libraries
```

SandSim itself is committed as a package in `Pulsar4X/lib/SandSim` (both `runtimes/linux-x64/native` and `runtimes/win-x64/native`) and copied to `damage-engines/sandsim/`
by `build/SandSim.props` on build and publish; `tools/update-sandsim.sh` refreshes it. `SandSimPath` (property or git-ignored `external.local.props`) copies another folder instead.
DamageSim3D (`Pulsar4X.Damage.DamageSim3D`, pure managed) is packaged the same way in `Pulsar4X/lib/DamageSim3D` and copied to `damage-engines/damagesim3d/` by
`build/DamageSim3D.props`; `tools/update-damagesim3d.sh` refreshes it and `DamageSim3DPath` copies another folder. It takes ship scenes only (see
[the plugin notes](../plans/damage-damagesim3d-plugin-notes.md)).

`PULSAR4X_DAMAGE_PLUGINS` is a list (`:` on Linux and macOS, `;` on Windows) of entries searched before the default folder; the first engine
with an id wins. An entry may be a plugin folder (it holds a plugin DLL, e.g. a `bin/Debug/net10.0` of the adapter), a parent folder of
plugin folders (`<entry>/<engine-name>/...`) or one plugin DLL. Dev builds can be loaded in place, no copying.

A DLL is a plugin when it is a managed assembly in the folder itself that references `Pulsar4X.Damage.Abstractions`; this is read from
its metadata, so dependencies, native libraries and the plugin folder's own copy of the abstractions are not loaded as plugins.

## Engines in a plugin

Each public, non-abstract class with a public parameterless constructor is an engine when it implements:

* `IDamageEngineFactory`: made once; `Create(DamageEngineContext)` makes each engine (preferred, gets the context directly); or
* `IDamageEngine`: a throwaway instance is made to read `Info`; every `Create` makes a new instance, then calls
  `IDamageEngineConfigurable.Configure(DamageEngineContext)` if the engine implements it (added in abstractions 1.1.0), before any other call.

A class that is both is taken as the factory. Ids are unique: the built-in `simple`, ids taken by an earlier plugin and ids reserved by the
caller are skipped. A missing folder, a corrupt or incompatible DLL, a constructor that throws or a plugin with no usable engine is skipped
and noted in `DamageEnginePluginLoader.Shared.Messages` (`DamageService.PluginMessages`); startup never fails. At play time an engine that throws
or times out is already replaced by `simple` for that batch.

## Load context

Each plugin DLL gets its own `DamagePluginLoadContext` (non-collectible) backed by `AssemblyDependencyResolver(pluginDllPath)`:

* `Pulsar4X.Damage.Abstractions`, and any assembly the default context already has loaded (the framework, Pulsar4X itself), always come
  from the host, even if the plugin folder carries a copy, so `IDamageEngine` is the same type on both sides.
* Other managed dependencies (`SandSim.Core.dll`): `ResolveAssemblyToPath`, then `<plugin folder>/<name>.dll`.
* The plugin and its managed dependencies are read into memory, so their files are not locked on Windows and can be deleted or
  replaced while loaded. Native libraries are still loaded from their path.
* Native libraries: `ResolveUnmanagedDllToPath`, then the plugin folder and `runtimes/<os>-<arch>/native`, `runtimes/<os>/native`, trying
  Linux `name`, `lib<name>.so`, `<name>.so`; Windows `name`, `<name>.dll`; macOS `name`, `lib<name>.dylib`, `<name>.dylib`. So `[DllImport("sandsim_c")]`
  finds `libsandsim_c.so` beside the adapter.

## Options

`GameSettings.DamageEngineOptions` (saved with the game; string keys, engine specific, unknown keys ignored) is copied into
`DamageEngineContext.Options` each time `DamageService` creates an engine (it keeps one shared instance per engine id until `ResetEngines()`
or until the threads per hit change, plus spare instances for parallel resolves, see below).
Prefix keys with the engine's own name (`sand.cellM`, `sand.DustMaxMassKg`). `WatchdogTimeout` is null (the 30 s default) at the moment.
There is no settings UI for options yet. The Settings window lists whatever the registry holds, so plugin engines show up in the Damage Engine picker.

## Threads and parallel ships

`ThreadCount` (and the generic option `threads`) is the threads per hit, never 0: `GameSettings.DamageEngineThreads` when set, else (Auto)
this machine's auto-tuned value, else 1. Handing an engine 0 let SandSim take every core, which made a 40,000-cell ship hit 2 to 6 times
slower than one thread. `EnforceSingleThread` forces 1.

The kinetic salvo and beam processors queue a step's hits in a `DamageQueue` (`DamageService.BeginQueue`) and resolve them together. The
queue goes in rounds (each ship's next hit, ships in entity id order). Scenes and prior state are built on the step's thread, and the
hits on different ships resolve at once, up to `GameSettings.MaxConcurrentShipResolves` (Auto: the tuned value, else half the cores,
1 to 6; `EnforceSingleThread`: 1). Results are then applied, recorded and published on the step's thread in the same order. Hits on one
ship stay in order, each from the health the last left. Seeds are drawn when a hit is queued, so the outcome does not depend on the
concurrency. An engine without `ThreadSafe` gets one instance per parallel lane (rented from a pool). A hit whose ship an earlier hit in
the queue destroyed is dropped without a callback. The missile impact sink still resolves each detonation at once (`ResolveAndApply`,
a one-hit queue).

`DamageEngineAutoTuner.Run` times the engine for about 4 to 5 s on a synthetic 52 m ship (about 41,000 SandSim cells, one 0.3 kg hit at 2 km/s,
no replay). It tries 1, 2, 4 and 8 threads per hit, and 1, 2, 4 and 6 ships at once, and keeps the pair with the most hits a second. The
client's "Auto-Tune for This CPU" button (Settings, Game) runs it off the UI thread and saves `damage-tuning.json` in the client
settings folder (`~/.local/share/Pulsar4X/Pulsar4X/` on Linux). The host loads that file at start into `DamageService.MachineProfile`,
which Auto uses only when its `MachineFingerprint` (OS, architecture, core count, CPU model) matches this machine.

## Reading a ShipScene (for engine adapters)

* `Materials`: only the materials the scene uses, ordinal order by `Key`; each `SceneBlock.MaterialKey` is in it. SI units. The profile's numbers are
  the authority, a blend's included; `MaterialKeys.Parse(key)` (abstractions 1.1.0) says what the material is made of:

  | key | kind | parts |
  |---|---|---|
  | `aluminium`, `stainless-steel`, ... | Resource | the resource id, 1.0 |
  | `composite:copper=0.300\|stainless-steel=0.700` | Composite | mass fractions (3 places, sum 1), ordinal id order; `Dominant` is the largest |
  | `armor:<resource id>` | Armor | the resource id; armour plates only |
  | `component:<design id>` | Component | none: a generic structure blend, use the profile |
  | `contents:<cargo id>` | Contents | the cargo id: loose bulk goods with no physics data, use the profile |

  A single-resource key is the resource id (a one-part blend is not wrapped). Fuel and cargo blends are keyed the same way.
* One material per block. The layered zones of a component are separate blocks: a hull or tank wall is a `RectangleShell`/`CircleShell` block with
  `ThicknessM` and the structure blend; what a tank or hold holds is another block with the same `SlotId`, `BondKind.Loose`, `BlockContents.Fuel`/`Cargo`
  and its own material. Contents blocks are in the scene but not in `SceneHash`.
* `BlockContents` says what a block holds; `BondKind` how it is held (`Welded`, `Bolted`, `Loose`). Armour plates have `SlotId` starting
  `armor.` (`ShipSceneBuilder.ArmorPrefix`) and `BlockContents.Armor`; their `MassKg` is their own length of plate.
* Frame: `+X` fore, `+Y` port, `-Y` starboard; the first slice (`plan`) is the top-down cut, `DepthM` thick along Z. `CellHintM` is a suggested cell size.
* `ShipScene.Environment` (`SceneEnvironment`, init-only, so a plugin built against the seven-argument constructor still loads) is null for every
  ship: no gravity, vacuum. A colony's side cut (`colony-side`) sets it: uniform `GravityMs2` in the slice frame (`(0, -g)`), `GroundLevelM`, the air's
  pressure at the ground (`AirPressurePa`, 0 for an airless body), `AirTemperatureK`, `AirComposition` (Pulsar gas id → mole share, empty: Earth-like
  air) and `SettleS`, the simulated time to keep stepping after the last hit so loose matter falls (0: the engine's own; an engine may cap it).
  An engine that ignores it resolves the scene as if in space. SandSim (0.6.0) ignores it.
* Abstractions 1.2.0 (all init-only or new, so older plugins load unchanged): `ShipScene.Modules` (one `SceneModule` per live slot, ordinal
  slot id order: the design's name with " #n" when repeated, `ModuleRole` from the attributes by `DamageRoles`, mass, volume, crew, `ModuleMount`,
  `AlsoRoles`) and `ShipScene.Hull` (`HullBody3D`: outline length and beam, the design's hull diameter, a station per outline X). Each
  `ArmorPlate3D` carries `SlotId` (`armor.<edge>`), `Zone` (`HullZone`), `Layer` (0 outermost) and `StandoffM`. The scene hash covers this layer.
  Null for colony and body scenes.
* Elapsed time (1.2.0): an engine whose state goes on changing with game time (fires, venting) has `DamageCaps.ElapsedTime` and sets
  `ShipDamageState.ChangesOverTime` in `CaptureState`; Pulsar keeps it on `ShipDamageStateDB` and, when it pushes a faction's ships on a clock
  advance, resolves an empty batch at the ship's time (`DamageService.BringUpToDate`). No regular tick. `ShipDamageState.AsOf` is the game time
  Pulsar read the health at, given to `PrepareScene`.
* Materials (contract 1.3.0 and 1.4.0, [material data tidy](../plans/material-data-tidy.md)): Pulsar is the one source of material physics.
  `MaterialProfile` carries Pulsar's PartMat physics (optional init-only fields: Young's modulus, fracture strain, compressive
  strength, boiling point, latent heats, sound speeds, Hugoniot, emissivity, liquid and vapour data, combustion, oxidiser), and
  `ShipScene.MaterialLibrary` every PartMat by id; `MaterialKeys.DefaultMaterialId` (stainless steel) is the material for anything
  nobody named. 1.4.0 adds `CombustionProductKey` (a metal burns to its oxide, a library key) and `SelfOxidisedFraction` (for a blend
  carrying its own oxidiser; Pulsar no longer sends such blends and leaves it null). A bipropellant tank (methalox, hydrolox,
  RP-1) is two loose fuel blocks in the tank's slot, the fuel and the LOX, each its own PartMat, mass and bounds (the mix is
  `Composition` data on the resource). An armour plate's profile reflectivity is the armour's own (its finish), not its PartMat's. Every scene material,
  colony ground, asteroid and Earth-impact layers and tank contents included, is a PartMat with phase data. An engine keeps only
  tuning of its own, keyed by Pulsar id: DamageSim3D none (`MaterialDatabase.Empty` with stainless steel as default bulkhead and
  round key, the ship's table from the profiles; a scene without stainless steel is declined); SandSim `Data/pulsar-sandsim.json`
  (colour, friction, restitution, laser absorptivity for non-armour materials, Weibull modulus, softening, dust, reaction rates),
  its material table and reactions built per scene from the profiles (oxide products, armour absorptivity 1 − reflectivity,
  a bipropellant tank's fuel and LOX painted as themselves); DamageSim3D, with one contents material per module, takes a
  tank's fuel and LOX as one contents material.
* Replay records (contract 1.5.0, [DamageSim3D full integration](../plans/damagesim3d-full-integration.md) phases 3 and 4): a 3D
  engine may add, for the Keyframes and Full budgets only, `DamageReplay.Model` (its own model as simulated: plate triangles over
  shared vertices with normal, zone, layer, material key, mm, RHA mm and hits so far; module boxes with slot, name, category and max
  HP), `.Shots` (`ReplayShot` per shot: verdict, first impact, fragment counts, typed `ReplayShotEvent`s in replay time, solve time)
  and `.Modules` (`ReplayModuleStatus`: HP before and after the batch, fire, leak, detonation), and `ReplayRay.Kind`, `.StartS`,
  `.EndS`. Kinds, zones and verdicts are the engine's own words. The Hit Replay viewer then shows Plan, 3D X-ray, Shots, Events and
  Modules tabs (the X-ray is a port of DamageSim3D's `XRayRenderer`, `Pulsar4X.Client.Host/DevTools/XRayRenderer.cs`); without them
  it is unchanged. DamageSim3D fills them; Simple and SandSim leave them null.
* Zone solids and contents loss (contract 1.6.0, [DamageSim3D full integration](../plans/damagesim3d-full-integration.md) §9): every
  scene block's `ModuleVolume3D` carries its zone's `ZoneSolid3D` (form Column, Cylinder, Sphere or Bell, sized by the fit rule
  so a component's solids hold its design volume, none taller than the hull's diameter), `ZoneId`, `VolumeM3`, and for a split
  store's blocks their span of the shared solid. An engine may report `DamageResult.ContentsLost` (slot, material key, kg lost);
  Pulsar takes it off ships' stores by the limiting share. SandSim 0.9.0 and DamageSim3D 0.6.0 and later report it (DamageSim3D
  from its gas sim, over elapsed time); neither uses the solids yet (DamageSim3D 0.7.0 takes the components fore to aft as laid
  out, so its packer keeps their order); Simple leaves it null.
* Placed ships and oxygen (contract 1.7.0, [DamageSim3D full integration](../plans/damagesim3d-full-integration.md) progress,
  "Placed ships"): `MaterialProfile.OxidiserFraction` is the oxygen share of an oxidiser by mass (basemod lox 1; null when the data
  does not give it), and a 3D engine may add `ReplayModule3D.Solids` (`ReplaySolid3D`: the module's `ZoneSolid3D`, its span,
  material key and whether it is contents) so the X-ray draws the module as placed instead of its box. DamageSim3D 0.8.0 places
  ships from the scene's hull outline and solids; Simple and SandSim ignore both.
* Structure lost (contract 1.8.0, [DamageSim3D full integration](../plans/damagesim3d-full-integration.md) progress, "Placed-ship
  feedback"): an engine may report `DamageResult.StructureLost` (slot, material key, kg), structure that is gone without the
  component being destroyed by the resolve, such as metal burned in a fire over game time. Pulsar counts it
  (`DamageApplication.StructureLostKg`) and logs it, but since all-in-3d phase A it no longer takes it off the ship's dry mass. DamageSim3D 0.9.0 fills it, mostly in the empty batches of `BringUpToDate`; Simple and
  SandSim leave it null.
* Ground targets and sampling (contract 1.9.0, all optional, so a 1.8 plugin still loads): `ShipScene.Kind` (`SceneKind`: Ship by
  default, GroundUnit, Interior), `SceneModule.HitPoints`, `HullBody3D.BulkheadsXM` (empty: none), `KineticHit.IsFragment`, the flags
  `DamageCaps.GroundTargets` and `Interiors`, and `IDamageSampler` (every shot meets the undamaged scene; one `SampleShot` each).
  Pulsar sends a GroundUnit scene only to an engine with `GroundTargets`; see [ground combat tables](ground-combat-tables.md).
* Armour on a stretch of the hull (contract 1.10.0, optional, so a 1.9 plugin still loads): `ArmorPlate3D.FromXM` and `ToXM`, along the
  scene's X. On that stretch these plates replace, in every zone, the plates that have neither. An engine that reads them sets
  `DamageCaps.ArmorStretches`; one that does not is never sent such a target. Only ground units use it.
* A hull of flat faces (contract 1.11.0, optional, so a 1.10 plugin still loads): `HullBody3D.Faces`, each a flat convex polygon with a
  name and the zone whose plates are on it. They close round one body or several; `Stations` are then only the outline. An engine that
  builds them sets `DamageCaps.HullFaces`; one that does not is never sent such a target. Only ground vehicles use it.
* Charges inside, and air outside (contract 1.12.0, optional, so a 1.11 plugin still loads): `InsideDetonation` is a charge that goes off
  where `Impact.EntryM` says, inside the hull, with a jet along `Impact.Direction` when it has a `JetDepthM`. An engine that resolves it
  sets `DamageCaps.Interiors`; without the flag the hit goes to Simple. Such an engine also reads `ShipScene.Environment` as the air outside
  the hull, which comes in where its pressure is the higher. See [ground combat inside](ground-combat-interiors.md).
* Mapping to a one-material-per-cell engine: take `MaterialKeys.Parse(key).Dominant` by mass for a composite (or the nearest of your own
  materials by `DensityKgM3`), and keep the profile's density and strengths when your cells can carry per-cell properties.

