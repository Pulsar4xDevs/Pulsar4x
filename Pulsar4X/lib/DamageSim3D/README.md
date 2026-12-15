# Pulsar4X.Damage.DamageSim3D

A damage engine plugin for Pulsar4X that resolves hits with DamageSim3D: War Thunder-style 3D ballistics (obliquity, overmatch,
De Marre penetration, ricochet, spall, APHE fuses, HEAT jets, HESH scabs, HE blast, cook-offs) against a 3D ship, with
DamageSim3D's adaptive gas and fire simulation (venting through holes, fuel fires, fire damage) running between hits.

Engine id `damagesim3d`, version 0.7.0, contract `Pulsar4X.Damage.Abstractions` 1.6.0. Wraps `DamageSim3D.Core` only.

## Layout

| Path | What |
|---|---|
| `src/Pulsar4X.Damage.DamageSim3D` | the plugin |
| `tests/Pulsar4X.Damage.DamageSim3D.Tests` | NUnit: Pulsar's conformance suite plus focused tests |
| `vendor/pulsar` | Pulsar's contract and conformance base (see `vendor/README.md`) |
| `vendor/damagesim3d` | DamageSim3D.Core at `07025ed` (see `vendor/README.md`) |
| `tools/package.sh` | builds Release and assembles `dist/Pulsar4X.Damage.DamageSim3D/`, the folder Pulsar loads |

Build and test with the .NET 10 SDK:

    dotnet build -c Debug
    dotnet test tests/Pulsar4X.Damage.DamageSim3D.Tests/Pulsar4X.Damage.DamageSim3D.Tests.csproj
    tools/package.sh

Pulsar4X vendors the package in `Pulsar4X/lib/DamageSim3D` with its `tools/update-damagesim3d.sh --from <this checkout>`, and the build
copies it to `damage-engines/damagesim3d/`. Then "damagesim3d" is in the Damage Engine picker of the Settings window.

## Ships only

Pulsar sends every scene through the selected engine, including ones that are not ships (a colony's side cut, a doom asteroid's
impact site, the Earth impact slice). This engine only takes a ship's scene: first slice `plan`, no `Environment`. Anything else is
answered with `DamageStatus.Failed`, and Pulsar resolves it with the simple engine (`AScene_ThatIsNotAShip_IsDeclined_SoPulsarUsesSimple`).

## Scene: ShipScene → ShipSpec → ShipModel

DamageSim3D builds its own hull (octagonal rings, sloped bow, tapered stern, four bulkheads) and packs its own module boxes from a
`ShipSpec`. The translation (`SceneTranslator`) fills the spec from the first slice:

* Hull: from the scene's hull body (`ShipScene.Hull`): length and beam of the armour outline, height = the design's real hull
  diameter. Without one: slice width, height and depth. At least 6 × 2.5 × 2.5 m.
* Armour per zone, from the `Geometry3D` plates' `Zone` and `Layer`: each zone gets its own plates (outermost layer first, the
  thickest plate of each layer, the layer's `StandoffM` as the gap; several layers become a DamageSim3D layered zone). A zone with
  no plates of its own (the plan's plates stand upright, so dorsal and ventral have none) takes the thickest zone's armour. Pulsar
  has one armour, so every zone is the same; DamageSim3D's bow-heavy `FromBelt` spread is not applied. Thickness times
  `ds3d.armourScale` (1: real mm). No armour: a 3 mm skin of Pulsar's default material (stainless steel, from the scene's
  `MaterialLibrary`).
* Materials: Pulsar is the one source of material physics (Pulsar's docs/plans/material-data-tidy.md). Every scene
  `MaterialProfile` goes across one to one into the ship's material table (`ShipSpec.Materials`), keyed by the profile's key:
  `MaterialSpec.FromProfile` (the ten fields and the reflectivity edge) plus the optional fields as the spec's init values
  (Young's modulus, fracture strain, Hugoniot C0 as `BulkSoundSpeedMs` and s, latent heats, boiling point, heat of combustion,
  ignition temperature, a positive O2 demand); a field Pulsar does not give stays NaN and DamageSim3D derives it. Plates
  (`ZoneArmour.Of(key, mm)`, layers `ArmourLayer.Ref(key, mm, gap)`), each module's structure (`ComponentSpec.MaterialKey`: the
  slot's heaviest block that is not stored goods), a fuel tank's fuel (`ContentsKey`, see below) and kinetic rounds
  (`ProjectileSpec.MaterialKey`) name their material by key. The materials database is `MaterialDatabase.Empty`: no built-in file
  and no plugin file, so DamageSim3D derives the armour class (ceramic from Pulsar's HB 1400), armour tuning, shock and fuel
  numbers from the profiles alone. Pulsar's default material (`MaterialKeys.DefaultMaterialId`, stainless steel, from
  `ShipScene.MaterialLibrary`) joins the table when the scene does not list it and is the bulkheads (`BulkheadMaterialKey`), the
  bare hull skin, and the round of a kinetic hit whose material the scene does not list; it is also the database's default
  bulkhead and projectile key (`MaterialDatabase.Empty.WithDefaultKeys`). DamageSim3D ships no materials of its own (engine
  46a0bce and later), so a scene without stainless steel (no library: a host before contract 1.3) is declined (resolve `Failed`, with the
  reason) and Pulsar resolves it with the simple engine. Not used (DamageSim3D has no field for them): contract 1.4.0's
  `CombustionProductKey` (metals burning to their oxide; DamageSim3D burns only fuel-tank contents, as one fuel species) and
  `SelfOxidisedFraction` (Pulsar no longer sets it).
* Bipropellant tanks (0.5.0): Pulsar sends a methalox, hydrolox or RP-1 tank as two loose fuel blocks in the tank's slot, the
  fuel (methane, LH2, kerosene) and the oxidiser (LOX). DamageSim3D has one hitbox and one contents material per module and
  burns one fuel species per ship, so the wrapper keeps one component for the slot and gives it one contents material,
  `tank:<slot>` (`SceneTranslator.FuelContents`): the heaviest fuel block that is no oxidiser plus the slot's oxidiser blocks,
  density = their mass over their volume, heat of combustion = the fuel's per kg of both, O2 demand = what the fuel still needs
  from outside per kg of both (methalox 0.151, hydrolox 0.287 kg/kg). This is the blend Pulsar used to send. A hit on the tank
  is a hit on both; DamageSim3D cannot breach one and not the other (an engine change: contents per module part, or a second
  contents key and fuel species). A tank of one fuel keeps that fuel's own key.
* Components: one per slot (`ComponentSpec.Id` = slot id). With the scene's modules (`ShipScene.Modules`): the module's name
  (the design's, "#n" when repeated), its mass and volume, and a category from its role: point defence, launchers and guns →
  weapon; fire control and sensors → sensor; bridge → bridge; magazine, fuel tank, cargo, reactor → the same; engines, warp and
  jump drives → engine; crew, batteries, solar and the rest → structure. Without modules (an older Pulsar): the slot id, the
  blocks' mass and box, and a category from what the blocks hold (explosive → magazine, fuel → fuel tank, coolant → reactor,
  machinery → engine, crew → bridge, electronics → sensor, cargo → cargo, else structure). Hit points: DamageSim3D's preset
  formula, base by category × clamp(∛volume / 2, 0.6, 2.2), times `ds3d.hpScale`.
* Module order (0.7.0): the components go into the spec fore to aft as Pulsar laid them out (their slot boxes' centre X, the
  nose first; ties by slot id). DamageSim3D's packer has no placement input, but it fills each compartment's modules of one
  category from the bow in the order given, and alternates weapons between the bow and midships compartments by it, so that
  much of the designer's arrangement carries over. The order is part of the model, so 0.6.0 blobs are dropped once (health kept).
* Zone solids (contract 1.6.0, `ModuleVolume3D.Solid`: each zone's form, Column, Cylinder, Sphere or Bell, its height from
  Pulsar's fit rule, never taller than the hull's diameter): not used. DamageSim3D packs its own module boxes and takes no caller shapes; only the blocks' bounding
  boxes go into the slot boxes hits are aimed through (their height now follows the form). Using them needs the engine items
  in Pulsar's docs/plans/damagesim3d-full-integration.md §9 (placed modules, cylinder and sphere module solids).

## Hits: Pulsar events → ShotRequest

| Pulsar | DamageSim3D | How |
|---|---|---|
| `KineticHit` | AP | speed = \|relative velocity\|; the round's material is `ProjectileMaterialKey` (a scene material, resolved by DamageSim3D: Pulsar's profile plus the file's penetrator numbers or derived ones), Pulsar's stainless steel when the hit names none the scene lists; calibre from `ProjectileRadiusM`, or from the mass as a 3-calibre rod of the material's density |
| `KineticHit` with `InternalBurst` | APHE | filler = yield / 4.184 MJ/kg (kg TNT); fuse delay = delay × speed; arms at 0.5 mm (on the hull, as the contract says); DamageSim3D throws its own burst fragments |
| `BlastHit`, `IsContact` | HESH | charge in kg TNT; calibre from `PadRadiusM` or 120 mm × ∛(charge/4 kg); rating 150 mm × ∛(charge/4 kg) |
| `BlastHit` | HE | charge in kg TNT × (0.5·∛charge / standoff)³ once the standoff is beyond 0.5·∛charge m; contact-fused on the first plate along the line |
| `BeamHit` | HEAT | jet depth (mm RHA) = energy not reflected by the armour at the wavelength / (spot area × 55 GJ/m³); calibre = spot diameter; pulse length unused |

Direction: the shot keeps the hit's direction (azimuth and elevation of where it comes from). Aim: DamageSim3D lays modules out
itself, so the hit's line is cast through Pulsar's slot boxes; the first slot it crosses is found and the shot is aimed at the same
relative point of that slot's DamageSim3D module. A line that crosses no slot is aimed at its closest point to the ship's centre.
Each hit's seed is SplitMix64(batch seed, hit index).

## Results: HitReplay3D + ShipDamageState → DamageResult

* `Components`: every slot whose module health (hp / max hp) went down, prior = Pulsar's own health for the slot. Armour plate slots
  that Pulsar named in the prior state lose the area of the hull holes charged to them over their face area (length × slice depth).
* `Breaches`: the hull holes (DamageSim3D's breach records when gas is on, else hull perforations among the events), each charged
  to the nearest armour plate block.
* `Replay`: moments (every solver event, every module destroyed), the shell's track per shot, frames of module health and rays
  (shell, spall, fragments, jet) in time buckets. No keyframes (no cell grid). Each ray carries its kind (`shell`, `ricochet`,
  `spall`, `fragment`, `jet`, `hesh-spall`, `he-fragment`, `detonation`, `debris`) and its own start and end time (contract 1.5.0).
* `Replay.Model`, `.Shots`, `.Modules` (contract 1.5.0; only for the Keyframes and Full budgets): the model as simulated (every
  hull, layer and bulkhead plate as a triangle over shared corners, with zone, material key, mm, RHA mm and hits so far; every
  module's box, name, category and max HP), one record per shot (verdict, first impact, fragment counts, typed events with
  the module they happened in, solve time) and every module's HP before and after the batch with its fire, leak and
  detonation flags. Pulsar's Hit Replay window draws the 3D X-ray from them.
* `ContentsLost` (0.6.0, contract 1.6.0; with the gas simulation on): for each fuel tank module whose fuel in the gas
  simulation (`CoarseBlock.TotalFuel`: liquid and vapour in the module's block) went down since the last resolve (it leaked into
  the hull or to space, or burned), that share of each of the slot's fuel blocks in Pulsar's scene. DamageSim3D fills a tank from
  its own rule (`GasFireConfig.FuelMassFraction` × module mass, capped by the volume), not from what Pulsar stores, so only the
  share is used, and a bipropellant tank's fuel and LOX blocks lose the same share (DamageSim3D holds them as one contents). The
  hit itself rarely moves fuel: it leaks over the following game time and is reported by the next resolve, or by the empty batch
  Pulsar sends when it brings the ship up to date. Null with `ds3d.gas` off (the ballistics keep no fuel mass).
* No casualties, debris, impulse or energy audit (the contract has no casualties; the others are not claimed).

## State between hits

One DamageSim3D `DamageSession` per ship: module hit points, holes, the air and fuel in every compartment, fires. It runs on
Pulsar's game clock (seconds) and persists through the engine blob (`DamageCaps.StateBlob`, schema 3) as a DamageSim3D snapshot
(`SaveSnapshot`, DamageSim3D's docs/snapshots.md): the whole state and clock, exact, its size bounded by how much is damaged, not by
the number of hits. The blob also holds the ship's material table and the content hash of each materials-file entry it used.
A load rebuilds the model from the scene and the materials database and loads the snapshot with the same gas config; a snapshot
of another model or config is refused (DamageSim3D's model fingerprint covers the material table and the entries in use, so a
changed Pulsar profile or a changed materials-file entry refuses it), logged with the materials that changed, and the ship starts
from Pulsar's health alone. A live session is kept in a process-wide cache under its blob's SHA-256, so the next batch normally
loads nothing. Blobs of plugin 0.1.0 (schemas 1 and 2) are of another engine version and are dropped by Pulsar; health is kept.

Game time: fire and gas go on over elapsed game time, not on a tick. `PrepareScene` brings the session up to
`ShipDamageState.AsOf` (`AdvanceTo`), `Resolve` up to the batch's `GameTime`, and each hit is fired at that time. While a fire
burns or a hull vents the captured state says `ChangesOverTime`, and Pulsar (with `DamageCaps.ElapsedTime`) resolves an empty batch
at the ship's time when it looks at the ship; the fire damage is reported then. The result does not depend on how often that is
(`AFire_BurnsOnOverElapsedGameTime_HoweverOftenTheShipIsLookedAt`). The replay is built from the session's `RecentHits`.

Pulsar's health is the authority. A slot healthier than the session means a repair: the ship starts afresh at now (`Reset`, holes
closed, air back). A slot less healthy (another engine's damage) has its hit points set down, after the session is brought up to now.

## Options (`GameSettings.DamageEngineOptions`)

| Key | Default | |
|---|---|---|
| `ds3d.gas` | `true` | adaptive gas and fire simulation |
| `ds3d.armourScale` | 1 | Pulsar armour mm multiplier (DamageSim3D's presets use 15) |
| `ds3d.hpScale` | 1 | module hit point multiplier |

## Cost

Measured on a 40 × 10 × 8 m test warship (Release, one thread): gas off 1 to 6 ms per batch of one hit (scene translation and
3D build included); gas on 10 to 170 ms per batch, and a 30 s catch-up with an open fuel fire up to 0.7 s. In Pulsar
(`DamageSim3DPluginTests`, Debug build, Warp Tech "Sanctum Adroit Gunship", one hit per batch): gas on kinetic 216 ms (first call,
JIT included), beam 46 ms, blast 114 ms; gas off 6, 3 and 8 ms. Reloading a save loads each ship's snapshot once
(DamageSim3D measures 1 to 22 ms for a Xerxes). Those timings predate snapshots and elapsed-time catch-up. Declared `DamageCost.Slow`.

## License

LGPL-3.0-or-later, matching DamageSim3D. See `COPYING` and `COPYING.LESSER`.
