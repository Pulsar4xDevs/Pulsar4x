# Pulsar4X.Damage.DamageSim3D

A damage engine plugin for Pulsar4X that resolves hits with DamageSim3D: War Thunder-style 3D ballistics (obliquity, overmatch,
De Marre penetration, ricochet, spall, APHE fuses, HEAT jets, HESH scabs, HE blast, cook-offs) against a 3D ship, with
DamageSim3D's adaptive gas and fire simulation (venting through holes, fuel fires, fire damage) running between hits.

Engine id `damagesim3d`, version 0.1.0, contract `Pulsar4X.Damage.Abstractions` 1.1.0. Wraps `DamageSim3D.Core` only.

**Licence: not chosen yet.** DamageSim3D has no LICENSE file; pick one (for it and for this wrapper) before anything is published.

## Layout

| Path | What |
|---|---|
| `src/Pulsar4X.Damage.DamageSim3D` | the plugin |
| `tests/Pulsar4X.Damage.DamageSim3D.Tests` | NUnit: Pulsar's conformance suite plus focused tests |
| `vendor/pulsar` | Pulsar's contract and conformance base (see `vendor/README.md`) |
| `vendor/damagesim3d` | DamageSim3D.Core at `744cc5f` (see `vendor/README.md`) |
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

* Hull: length = slice width (fore-aft), beam = slice height (port-starboard), height = slice depth; at least 6 × 2.5 × 2.5 m.
* Armour: Pulsar's one plate thickness on every zone (bow, broadside, dorsal, ventral, stern), from `Geometry3D` plates when present,
  else the armour blocks; times `ds3d.armourScale` (1: real mm). Material by the key's resource id: stainless → stainless steel,
  alumin* → aluminium, titan* → titanium, other steel or iron → RHA, carbon, ceramic, plastic and the like → composite; an unknown
  one by density. No armour: a 3 mm structural steel skin.
* Components: one per slot (`ComponentSpec.Id` = slot id), mass = the slot's blocks, volume = the slot's box (from `Geometry3D`
  modules, else the blocks' rectangle × slice depth). Category from what the blocks hold, first match: explosive → magazine,
  fuel → fuel tank, coolant → reactor, machinery → engine, crew → bridge, electronics → sensor, cargo → cargo, else structure.
  Hit points: DamageSim3D's preset formula, base by category × clamp(∛volume / 2, 0.6, 2.2), times `ds3d.hpScale`.

## Hits: Pulsar events → ShotRequest

| Pulsar | DamageSim3D | How |
|---|---|---|
| `KineticHit` | AP | speed = \|relative velocity\|; tungsten when the material key says tungsten or the material is denser than 12 t/m³, else steel; calibre from `ProjectileRadiusM`, or from the mass as a 3-calibre rod |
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
  (shell, spall, fragments, jet) in time buckets. No keyframes (no cell grid).
* No casualties, debris, impulse or energy audit (the contract has no casualties; the others are not claimed).

## State between hits

One DamageSim3D `DamageSession` per ship: module hit points, holes, the air and fuel in every compartment, fires. It persists
through the engine blob (`DamageCaps.StateBlob`, schema 1) as a replayable log: the ship's spec, every shot, every run of gas steps
and every health override, plus the clock and the final hit points as a check. DamageSim3D is deterministic, so replaying the log
rebuilds the session bit for bit (`TheSession_SurvivesASaveAndLoad_ThroughItsBlob_GasAndFireIncluded`). A live session is kept in a
process-wide cache under its blob's SHA-256, so the next batch normally replays nothing; a loaded save replays each ship's log once.

Pulsar's health is the authority. A slot healthier than the session means a repair: the ship starts afresh (a new session from
the current scene, holes closed, air back). A slot less healthy (another engine's damage) has its hit points set down.

Game time: when a batch arrives, the gas and fire run for the game time since the ship's last batch (at most `ds3d.maxCatchUpS`),
then the hits, then `ds3d.afterHitS` more so a fire's first damage lands in the same result. Fire damage from the catch-up is
reported in the batch that triggers it.

## Options (`GameSettings.DamageEngineOptions`)

| Key | Default | |
|---|---|---|
| `ds3d.gas` | `true` | adaptive gas and fire simulation |
| `ds3d.afterHitS` | 2 | gas seconds after a batch's hits |
| `ds3d.maxCatchUpS` | 10 | most game-time seconds of gas stepped before a batch |
| `ds3d.armourScale` | 1 | Pulsar armour mm multiplier (DamageSim3D's presets use 15) |
| `ds3d.hpScale` | 1 | module hit point multiplier |

## Cost

Measured on a 40 × 10 × 8 m test warship (Release, one thread): gas off 1 to 6 ms per batch of one hit (scene translation and
3D build included); gas on 10 to 170 ms per batch, and a 30 s catch-up with an open fuel fire up to 0.7 s. In Pulsar
(`DamageSim3DPluginTests`, Debug build, Warp Tech "Sanctum Adroit Gunship", one hit per batch): gas on kinetic 216 ms (first call,
JIT included), beam 46 ms, blast 114 ms; gas off 6, 3 and 8 ms. Reloading a save replays each ship's log once: as long as all the
gas and fire it ran. Declared `DamageCost.Slow`.
