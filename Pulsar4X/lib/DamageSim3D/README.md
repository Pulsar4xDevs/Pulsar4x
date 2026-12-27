# Pulsar4X.Damage.DamageSim3D

A damage engine plugin for Pulsar4X that resolves hits with DamageSim3D: War Thunder-style 3D ballistics (obliquity, overmatch,
De Marre penetration, ricochet, spall, APHE fuses, HEAT jets, HESH scabs, HE blast, cook-offs) against a 3D ship, with
DamageSim3D's adaptive gas and fire simulation (venting through holes, fuel fires, fire damage) running between hits.

Engine id `damagesim3d`, version 0.13.0, contract `Pulsar4X.Damage.Abstractions` 1.12.0. Wraps `DamageSim3D.Core` only.

## Layout

| Path | What |
|---|---|
| `src/Pulsar4X.Damage.DamageSim3D` | the plugin |
| `tests/Pulsar4X.Damage.DamageSim3D.Tests` | NUnit: Pulsar's conformance suite plus focused tests |
| `vendor/pulsar` | Pulsar's contract and conformance base (see `vendor/README.md`) |
| `vendor/damagesim3d` | DamageSim3D.Core at `2740e84` (see `vendor/README.md`) |
| `tools/package.sh` | builds Release and assembles `dist/Pulsar4X.Damage.DamageSim3D/`, the folder Pulsar loads |

Build and test with the .NET 10 SDK:

    dotnet build -c Debug
    dotnet test tests/Pulsar4X.Damage.DamageSim3D.Tests/Pulsar4X.Damage.DamageSim3D.Tests.csproj
    tools/package.sh

Pulsar4X vendors the package in `Pulsar4X/lib/DamageSim3D` with its `tools/update-damagesim3d.sh --from <this checkout>`, and the build
copies it to `damage-engines/damagesim3d/`. Then "damagesim3d" is in the Damage Engine picker of the Settings window.

## Ships and ground units

Pulsar sends every scene through the selected engine, including ones that are neither (a colony's side cut, a doom asteroid's
impact site, the Earth impact slice). This engine takes a scene whose first slice is `plan` (a ship, or a building's inside, `SceneKind.Interior`) and a ground unit's
(`SceneKind.GroundUnit`). Anything else is answered with `DamageStatus.Failed`, and Pulsar resolves it with the simple engine
(`AScene_ThatIsNotAShip_IsDeclined_SoPulsarUsesSimple`).

### Ground units (0.10.0, contract 1.9.0)

A person or vehicle (`DamageCaps.GroundTargets`) is built exactly as Pulsar describes it (`GroundTranslator`): the hull stations at
their real size, each zone's own layers with the body's skin innermost, each part by its own solids and `SceneModule.HitPoints`, the
scene's bulkheads (none when it names none). There is no least size, no default armour, no zone fallback and no packer: a scene with
something missing is declined with the reason. A hit keeps Pulsar's line, so one that passes the body misses. Gas and fire are off.

Since 0.10.1 a splinter with under 80 J left does proportionally less damage to a ground unit of any size
(`ShipSpec.ScaleWeakFragments`), as it already did to a person. On a ship every splinter still does at least 1 hit point.

Since 0.11.0 (contract 1.10.0, `DamageCaps.ArmorStretches`) a plate can be on one stretch of the hull only (`ArmorPlate3D.FromXM`,
`ToXM`): chest armour that does not cover the legs. Such plates become `ShipSpec.ArmourBands`. A scene without them is built as before.

Since 0.12.0 (contract 1.11.0, `DamageCaps.HullFaces`) a hull can come face by face (`HullBody3D.Faces`): a tank with sloped plates and
a turret. The faces become `ShipSpec.HullFacets`. Each has the armour of the zone it states, whatever way it slopes. A scene without
them is built from its stations as before.

`KineticHit.IsFragment` makes the projectile DamageSim3D's compact, blunt fragment (`ProjectileSpec.Fragment`) instead of a slim rod,
against ships too; Pulsar sets it on ground combat splinters only.

`IDamageSampler.Sample` builds the model once and fires each shot at a fresh damage state, gas and fire off, with the seed that shot
would have in a batch. It uses the engine's thread count and gives the same result on any.

Ship results are bit for bit those of 0.9.0 (`ShipFingerprintTests`). A saved ship state from another version is not used, so ships
in a save start from the health Pulsar holds once, as at every version change.

### Charges inside, and outside air (0.13.0, contract 1.12.0, `DamageCaps.Interiors`)

`InsideDetonation` is a charge set off inside the ship (or against its hull): DamageSim3D's `DamageSession.Detonate`, on the ship's own
session like any hit. It lies at the point Pulsar gives; in a slot DamageSim3D packed itself, at the same relative point of the module.
Charge = yield / 4.184 MJ/kg (kg TNT). It destroys no module by itself, what is round it takes the blast. With `JetDepthM` it also has
a shaped charge's jet along the hit's direction.

A scene's `Environment` with air pressure is the air outside the hull (`GasFireConfig.OutsidePressure`): a hole lets the cabin's air
out or the world's air in, whichever way the pressure goes. Oxygen's share by mass comes from the composition (shares by mole) and the
library's molar masses; no composition is Earth-like air. The outside is part of the gas configuration, so a saved gas state is not used
under another air (the ship keeps its health). Gravity and `SettleS` are not used. Without an `Environment` nothing changes.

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
  Since 0.8.0 this order is used only for a ship that is not placed (below); a placed ship's components go in slot id order.
* **Placed ship (0.8.0; DamageSim3D's docs/placed-ship.md, Pulsar's plan §9.5).** When the scene has a hull body
  (`ShipScene.Hull`, for its diameter D) and at least one component has zone solids, DamageSim3D's ship is Pulsar's ship, in
  Pulsar's frame (+X nose, +Y port, +Z up, the layout's origin):
  * Hull (`ShipSpec.Stations`, `SceneTranslator.StationsOf`): one station per distinct X of the plan's armour outline (X within
    1 mm merged), Y from the outline's starboard edge to its port edge there (apart, so a lopsided outline such as a shuttlebay on
    one side stays lopsided), Z ± the larger |Y| up to D/2 (the hull body's rule). An end narrower than 1 cm
    (`HullStationSpec.PointTolerance`) is passed as it is with Z half 0, and DamageSim3D makes it an exact point (0.9.0; the
    wrapper rounded it to a point itself before); a flat end is a cap. Inner stations are at least 5 mm across. `HeightM` = D.
  * Bulkheads (`ShipSpec.BulkheadX`, `BulkheadsOf`): Pulsar's designs have no transverse bulkheads, so DamageSim3D's four
    (5, 32, 64, 84% of the hull from aft) are each moved to the nearest stretch of X that no placed component covers (0.1 m
    clear), if one is within a tenth of the length; otherwise it stays. Closer than 0.5 m to an end or another: dropped.
  * Solids (`ComponentSpec.Solids`, `SolidsOf`): each slot block's zone solid (`ModuleVolume3D.Solid`, contract 1.6.0) copied
    field for field (Column → Box, elliptic when round; Cylinder; Sphere; Bell with its profile; hollows), its material key, and
    for stored fuel or cargo `IsContents` with the block's own span: a bipropellant tank is its wall, the fuel aft and the
    oxidiser fore, each with its own material. A contents block carries Pulsar's stored mass as `SolidSpec.ContentsMassKg`
    (0.9.0), so a hold with 2 t of tungsten is 2 t in DamageSim3D, not a full hold (DamageSim3D clamps a mass over the full block,
    with a warning). An empty contents block is left out; a block without a solid is its bounding box.
    A slot with no solid at all is packed by DamageSim3D round the placed ones.
  * Phase 7 fields: `ContentsKey` = the tank's fuel's own key (the oxidiser is its own block and, with `OxidiserFraction`, feeds
    the air when it leaks), `SelfOxidisedFraction` = the goods' mass-weighted `MaterialProfile.SelfOxidisedFraction` (null
    when none gives one, as for every Pulsar tank today), `BurnableMassKg` / `BurnableMaterialKey` = the slot's non-goods
    blocks whose material burns to an oxide (a heat of combustion and a `CombustionProductKey`: aluminium, magnesium, titanium,
    lithium), the heaviest one's key.
  * Metal fire (0.9.0, DamageSim3D 6e75361): a hit only lights it (DamageSim3D's ignition record, block -1 and 0 kg, which the
    wrapper never reads a mass from). The structure (`ShipDamageState.BurnableKg`) burns over game time: in the gas simulation's
    air, or with `ds3d.gas` off at the normal-air rate (`GasFireSim.BurnMetalWithoutGas`, no fire damage) until it is gone. While
    one burns the captured state says `ChangesOverTime`, and what burned since the last resolve is `StructureLost` (below).
  * Not placed (no hull body, too few outline points, no component with solids, or DamageSim3D's `ValidatePlaced` refuses it):
    the old path above, and the reason is logged once per scene ("design ... is not placed (...)").

## Hits: Pulsar events → ShotRequest

| Pulsar | DamageSim3D | How |
|---|---|---|
| `KineticHit` | AP | speed = \|relative velocity\|; the round's material is `ProjectileMaterialKey` (a scene material, resolved by DamageSim3D: Pulsar's profile plus the file's penetrator numbers or derived ones), Pulsar's stainless steel when the hit names none the scene lists; calibre from `ProjectileRadiusM`, or from the mass as a 3-calibre rod of the material's density |
| `KineticHit` with `InternalBurst` | APHE | filler = yield / 4.184 MJ/kg (kg TNT); fuse delay = delay × speed; arms at 0.5 mm (on the hull, as the contract says); DamageSim3D throws its own burst fragments |
| `BlastHit`, `IsContact` | HESH | charge in kg TNT; calibre from `PadRadiusM` or 120 mm × ∛(charge/4 kg); rating 150 mm × ∛(charge/4 kg) |
| `BlastHit` | HE | charge in kg TNT × (0.5·∛charge / standoff)³ once the standoff is beyond 0.5·∛charge m; contact-fused on the first plate along the line |
| `BeamHit` | HEAT | jet depth (mm RHA) = energy not reflected by the armour at the wavelength / (spot area × 55 GJ/m³); calibre = spot diameter; pulse length unused |
| `InsideDetonation` | internal detonation | charge in kg TNT at the given point; optional jet (see above) |

Direction: the shot keeps the hit's direction (azimuth and elevation of where it comes from). Aim: DamageSim3D lays modules out
itself, so the hit's line is cast through Pulsar's slot boxes; the first slot it crosses is found and the shot is aimed at the same
relative point of that slot's DamageSim3D module. A placed module stands where Pulsar laid it out, so a shot into it is aimed at the
middle of the line's run through the slot, unchanged. A line that crosses no slot is aimed at its closest point to the origin.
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
  detonation flags (fire includes a metal fire, leaking a breached contents block). Pulsar's Hit Replay window draws the 3D X-ray
  from them. A placed module also carries its solids (`ReplayModule3D.Solids`, contract 1.7.0: each a `ZoneSolid3D` with its
  span, material key and contents flag), and each shot's contents lost at the hit is a `ContentsLost` event (and a moment) at the
  module's middle, noted "lox: 105.6 t vented" (Pulsar's kg from 0.9.0). A metal fire's ignition is the shot's `MetalFire` event
  only: no tonnage at the hit.
* `ContentsLost` of a placed module with contents blocks (0.8.0; gas on or off): DamageSim3D's phase 7 takes each hit's loss
  out of the block it holed (the hit's HP share, plus 5% on the block's first breach, all of it if the module is destroyed;
  vented below 100 kg/m³ or a boiling point below 250 K, else spilled; DamageSim3D's provisional constants). Per material, the
  share of the kg left that went since the last resolve is that share of the slot's Pulsar blocks of that material, so a holed
  LOX half loses LOX and the methane half keeps its methane. From 0.9.0 a block holds Pulsar's mass (each `PrepareScene` sets
  the session's blocks to what Pulsar stores now: fuel burned, cargo moved), so the share is DamageSim3D's own kg; it stays a
  share for a block DamageSim3D clamped to full, as the contract asks.
* `StructureLost` (0.9.0, contract 1.8.0): each module's burnable structure that burned since the last resolve (slot, the
  structure's material key, kg). It is mostly found by the empty batch Pulsar sends when it brings the ship up to date. Pulsar
  takes it off the ship's dry mass.
* `ContentsLost` of any other fuel tank (0.6.0, contract 1.6.0; with the gas simulation on): for each fuel tank module whose fuel in the gas
  simulation (`CoarseBlock.TotalFuel`: liquid and vapour in the module's block) went down since the last resolve (it leaked into
  the hull or to space, or burned), that share of each of the slot's fuel blocks in Pulsar's scene. DamageSim3D fills a tank from
  its own rule (`GasFireConfig.FuelMassFraction` × module mass, capped by the volume), not from what Pulsar stores, so only the
  share is used, and a bipropellant tank's fuel and LOX blocks lose the same share (DamageSim3D holds them as one contents). The
  hit itself rarely moves fuel: it leaks over the following game time and is reported by the next resolve, or by the empty batch
  Pulsar sends when it brings the ship up to date. Null with `ds3d.gas` off (the ballistics keep no fuel mass).
* No casualties, debris, impulse or energy audit (the contract has no casualties; the others are not claimed).

## State between hits

One DamageSim3D `DamageSession` per ship: module hit points, holes, the air and fuel in every compartment, fires. It runs on
Pulsar's game clock (seconds) and persists through the engine blob (`DamageCaps.StateBlob`, schema 4) as a DamageSim3D snapshot
(`SaveSnapshot`, DamageSim3D's docs/snapshots.md): the whole state and clock, exact, its size bounded by how much is damaged, not by
the number of hits. The blob also holds the ship's material table, the content hash of each materials-file entry it used, and (schema 4) the
contents mass each contents block was built with: DamageSim3D's fingerprint holds it, so a load rebuilds the model with those
masses and then sets the blocks to Pulsar's stores; a tank being drawn down does not drop the session.
A load rebuilds the model from the scene and the materials database and loads the snapshot with the same gas config; a snapshot
of another model or config is refused (DamageSim3D's model fingerprint covers the material table and the entries in use, so a
changed Pulsar profile or a changed materials-file entry refuses it), logged with the materials that changed, and the ship starts
from Pulsar's health alone. A live session is kept in a process-wide cache under its blob's SHA-256, so the next batch normally
loads nothing. Blobs of plugin 0.1.0 (schemas 1 and 2) and of 0.2.0 to 0.8.0 (schema 3) are of another engine version and are
dropped by Pulsar once; health is kept.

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
| `ds3d.fire.oxygenExponent` | 1 | burn rate ∝ (O₂ share / air's)^n (`GasFireConfig.OxygenBurnRateExponent`, Marie's docs/fire.md) |
| `ds3d.fire.enrichedFlameGainK` | 800 | flame temperature cap gain, K, from air to pure O₂ (`EnrichedFlameTemperatureGain`) |
| `ds3d.fire.enrichedIgnitionDrop` | 0.25 | ignition temperature drop from air to pure O₂ (`EnrichedIgnitionDrop`) |

All three at 0 give the fire model from before oxygen counted (DamageSim3D c993db1). Materials: a scene profile's
`OxidiserFraction` (contract 1.7.0; Pulsar's LOX gives 1) becomes `MaterialSpec.OxidiserFraction`, so leaked LOX enters the
compartment's air (vented if the space is under 5 kPa, at most 3 atm) and feeds fires there.

## Cost

Measured on a 40 × 10 × 8 m test warship (Release, one thread): gas off 1 to 6 ms per batch of one hit (scene translation and
3D build included); gas on 10 to 170 ms per batch, and a 30 s catch-up with an open fuel fire up to 0.7 s. In Pulsar
(`DamageSim3DPluginTests`, Debug build, Warp Tech "Sanctum Adroit Gunship", one hit per batch): gas on kinetic 216 ms (first call,
JIT included), beam 46 ms, blast 114 ms; gas off 6, 3 and 8 ms. Reloading a save loads each ship's snapshot once
(DamageSim3D measures 1 to 22 ms for a Xerxes). Those timings predate snapshots and elapsed-time catch-up. Declared `DamageCost.Slow`.

## License

LGPL-3.0-or-later, matching DamageSim3D. See `COPYING` and `COPYING.LESSER`.
