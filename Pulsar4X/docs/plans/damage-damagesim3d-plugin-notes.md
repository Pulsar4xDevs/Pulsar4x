# Damage: DamageSim3D engine plugin

Built 2026-12-15 on `damagesim3d-plugin` (off `DamageBranch` 156463169). Focused tests pass, **not played**.

DamageSim3D (War Thunder-style 3D ballistics with an adaptive gas and fire simulation, local repository `DamageSim3D` at `744cc5f`)
is a third damage engine beside `simple` and `sandsim`, id `damagesim3d`. Pick it in Settings, Damage Engine.

## What was built

* **Wrapper repository** `Pulsar4x-Damage-DamageSim3D` (local only, no remote yet), `Pulsar4X.Damage.DamageSim3D` 0.1.0, laid out like the
  SandSim plugin: `vendor/pulsar` (the contract and the conformance base from this branch), `vendor/damagesim3d` (DamageSim3D.Core only,
  unchanged), `src/` (the plugin), `tests/` (Pulsar's conformance suite and focused tests, 19 pass), `tools/package.sh`. Its README is
  the reference for every mapping below; it ships in the package as `lib/DamageSim3D/README.md`.
* **Vendored here** in `Pulsar4X/lib/DamageSim3D` (pure managed: the plugin dll and `DamageSim3D.Core.dll`), copied to
  `damage-engines/damagesim3d/` by `build/DamageSim3D.props` (imported by Client.Host and Tests). Update with
  `tools/update-damagesim3d.sh [--from <checkout>]` (defaults to the sibling checkout `../Pulsar4x-Damage-DamageSim3D`). Try an unpackaged
  build with `DamageSim3DPath` in `external.local.props`. Do not edit `lib/DamageSim3D` by hand.
* **Registration**: nothing in the game code changed. The plugin loader finds it, the registry lists it, the Settings window offers it.
* **Test** `Pulsar4X.Tests/Damage/DamageSim3DPluginTests`: the package is found and loaded in its own context; kinetic, beam and blast
  hits on a real Warp Tech ship resolve in DamageSim3D, with and without gas, the blob is kept on the ship and the replay recorded.

## Mapping in short

* Scene: plan slice → `ShipSpec` (length, beam, depth; Pulsar's one armour thickness and material on every zone; one component per slot,
  category from the blocks' contents, DamageSim3D's preset hit points) → `ShipLayout3DBuilder.Build` → `ShipModel`. DamageSim3D lays
  out its own hull and modules; a hit is aimed at the same relative point of the module of the slot Pulsar's line crosses first.
* Hits: kinetic → AP (steel or tungsten), kinetic + internal burst → APHE, contact blast → HESH, blast → HE (standoff cut by scaled
  distance), beam → HEAT jet with a laser-drilling depth (energy not reflected over spot area × 55 GJ/m³).
* Results: component health per slot, hull breaches charged to the nearest armour plate (plates Pulsar names lose the hole's share of
  their face), a replay of moments, shell tracks and frames with rays (no keyframe grid). No casualties: the contract has none.

## State between hits

One DamageSim3D `DamageSession` per ship (module hit points, holes, air, fuel, fires), saved in the ship's engine blob as a replayable
log (spec, shots, gas step counts, health overrides, clock, final hit points as a check). DamageSim3D is deterministic, so replaying
rebuilds the session bit for bit; a process-wide cache keyed by the blob's SHA-256 keeps live sessions, so only a loaded save replays.
A repair (Pulsar health above the session's) starts the ship afresh; damage from another engine sets the hit points down. Game time:
each batch first runs the gas and fire for the time since the ship's last batch (at most `ds3d.maxCatchUpS`, 10 s), then the hits,
then `ds3d.afterHitS` (2 s).

Options (`GameSettings.DamageEngineOptions`, no UI): `ds3d.gas`, `ds3d.afterHitS`, `ds3d.maxCatchUpS`, `ds3d.armourScale`, `ds3d.hpScale`.

NPC-only fights (2026-12-15): `GameSettings.GasAndFireInNpcOnlyCombat` (false; Settings window checkbox "Gas and fire in NPC-only
combat") turns gas off when no player faction owns either ship. `DamageService.GasOffFor` decides per hit; the engine is then one made
with `ds3d.gas` = "false" (`BuildContext(gasOff)`; engines are cached by id and gas-off). A fight with a player's ship uses the options
as configured. The wrapper drops a saved session whose gas flag differs and starts the ship afresh from its health (holes closed, air
back), so a ship that moves between an NPC-only and a player fight loses its holes and fires once.

## Cost

Per batch of one hit, Debug, Warp Tech gunship: gas on 46 to 216 ms (first call includes JIT); gas off 3 to 8 ms. Release test warship:
gas off 1 to 6 ms, gas on 10 to 170 ms, a 30 s catch-up with an open fuel fire up to 0.7 s. Declared `DamageCost.Slow`.

## Not ships

Colony side cuts, doom asteroid sites and the Earth impact slice also go through the selected engine (`DamageService.ResolveBody`).
DamageSim3D declines them (`Failed`), so the simple engine resolves them when damagesim3d is selected. SandSim stays the engine for
those only when it is the one selected.

## Planet impact (not wired)

DamageSim3D.Core also has `PlanetImpactSim` (whole-planet asteroid impact, octree blocks, ejecta and energy ledgers, 10 to 50 s of
real time per impact). It is outside the ship damage contract and is not called. Idea for a hook, not built: the doom asteroid's
impact (`DoomAsteroidProcessor` → `EarthImpactSlice.Resolve`) could ask an optional second plugin interface, say
`IPlanetImpactEngine.Resolve(PlanetImpactRequest(impactorMassKg, speedMs, angleDeg, bodyRadiusM, bodyLayers)) → crater, ejecta mass,
energy split`, found by the same plugin loader. It would run off the game thread (it is far too slow for a tick) and replace the
1:500 slice only when present.

## Open questions for Jon

1. **Licence.** DamageSim3D has no LICENSE file, so neither the wrapper nor the package has one. Pick one before anything is published
   or pushed.
2. **Remote.** The wrapper repository is local only; the update script defaults to the sibling checkout. Make it
   `AdaSoren/Pulsar4X.Damage.DamageSim3D` on GitHub like SandSim?
3. **Armour scale.** Pulsar's armour is used at its real thickness (a Warp Tech hull is a few mm), so every gun perforates. DamageSim3D's
   presets use Pulsar thickness × 15. Keep 1, or default `ds3d.armourScale` to 15?
4. **Gas cost.** Gas and fire make a batch 10 to 200 ms and a reloaded save replays each damaged ship's log. On by default here; should
   it default off, or off for out-of-view NPC fights? (Off for NPC-only fights by default since 2026-12-15, see Options.)
5. **Weapons.** Pulsar's scene does not say which slots are weapons, so no module is a DamageSim3D weapon (exposed mount). Add a
   `BlockContents.Weapon` to the contract?
6. **Fire damage timing.** Fire damage from the catch-up shows in the next batch's result (the contract has no "between batches"
   call). A periodic `Advance` call in the contract would let fires burn on ships nobody is shooting at.
7. **Log growth.** The blob log only shrinks on a repair. A ship hit for hours carries a long log and replays it on load. Cap it, or ask
   DamageSim3D for a state snapshot (its gas sim has `ToDeterministicBytes` but no reader)?
8. **Armour health back into the model.** Pulsar's damaged plate health is reported but DamageSim3D's plates do not thin with it; a
   plate at 0 % still stops what its thickness stops.
9. **Body scenes.** Decline them (now), or let DamageSim3D try colonies as a "ship" of buildings?
