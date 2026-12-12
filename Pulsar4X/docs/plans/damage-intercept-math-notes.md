# Damage: missile intercept accuracy (ADA-136)

Built on `damage/missile-misses`, focused tests pass, **not played**. Delete once played.

Jon's report: in the Sol Flashpoint fight at Ceres almost no interceptor reached its target. They passed 1.3 to 8 km wide with about half their propellant unused (905 of 1,856 m/s for a Dart), then the overshoot rule removed them.

## Ready to move to OrbitalMath

`Pulsar4X/GameEngine/Movement/NewtonMove/InterceptRendezvousMath.cs` is pure maths. It uses `Pulsar4X.Orbital.Vector3` and doubles only: no entities, datablobs, or `Engine` types. Every position and velocity passed in must be in one frame.

- `static class InterceptRendezvousMath`
  - `ClosingSpeed(relativePosition, relativeVelocity)`: the rate the range shrinks along the line of sight.
  - `LateralVelocity(relativePosition, relativeVelocity)`: the part of the relative velocity across the line of sight.
  - `LineOfSightRate(relativePosition, relativeVelocity)`: |r × v| / |r|².
  - `TimeToIntercept(range, closingSpeed, closingAccel = 0, burnTime = 0)`: from the closing speed, with an optional burn along the line of sight.
  - `TerminalBurn(chaserPos, chaserVel, targetPos, targetVel, maxAccel, deltaVAvailable, minClosingSpeed, burnWindow = 0)` returns `InterceptBurn`. This is parallel navigation. It first matches the target's lateral velocity, so the line of sight stops turning. It then tops the closing speed up to `minClosingSpeed`, which also turns back a chaser that is receding. The burn is capped at `deltaVAvailable` and at `maxAccel × burnWindow`.
  - `DeltaVDeadband_ms`
- `readonly struct InterceptBurn`: `DeltaV`, `BurnTime_s`, `Range_m`, `ClosingSpeed_ms`, `LateralVelocity_ms`, `TimeToIntercept_s`.

The unit tests are the first eight tests in `Pulsar4X.Tests/InterceptAccuracyTests.cs`. They use no game and can move with the class. They include an orbit simulation round Ceres with point-mass gravity.

## What was fixed

Before → after, measured by `SolFlashpoint_LaunchedInterceptors_CloseOnTheirTargets_AndScoreHits`: 3 minutes, Foreground, point defence off, 464 missiles.

| | before | after |
|---|---|---|
| detonations | 64 | 400 |
| detonations within the 50 m proximity radius | 6 | 196 |
| damage replays from missiles | 143 | 363 |
| missiles past their target and self-destructed | 202 | 0 |

Of the other 204 detonations, MIRV buses release at 8 km and Lance lasers burst at standoff, by design.

1. **Lateral velocity was never cancelled.** `ThrustToTargetCmd` burned straight at the target's predicted position. Now each update calls `TerminalBurn`, which matches the target's lateral velocity first, then raises the closing speed with what is left of the burn. The burn is capped at what the motor can do before the next update, so a large closing burn cannot crowd out the lateral part. Updates come every `ceil(t_go / 4)` s, between 1 and 5 s. The last second before intercept coasts.
2. **The terminal phase kept half of its propellant.** The launch boost still spends its own budget (`MissileGuidanceDB.BoostDeltaV_ms`, half the Δv) toward the lead point. `ThrustToTargetCmd` (Terminal) may now spend everything that is left. It ends only when the target is gone, the Δv is spent (under `MinDeltaV_ms`, 0.1 m/s), or the range opens again after closing (it went past). Related engine fix: a missile has no cargo store, so its mass never dropped as it burned. Thrust stayed at the wet-mass acceleration, and `DeltaV` was recomputed with the wet mass, so it fell about twice as fast as the velocity changed. `NewtonionMovementProcessor.NewtonMove` now sets the missile's `MassTotal` (new `MassVolumeDB.SetMassTotal`, internal) to the dry mass plus the fuel left.
3. **Time to intercept and frames.** Time to intercept is range / closing speed along the line of sight (`TimeToIntercept`). Positions and velocities are all relative to the missile's SOI parent. The missile's velocity is its `NewtonMoveDB` vector. Positions come from the `PositionDB`s, which the fuze checks. The target's velocity is how its `PositionDB` moved between two updates. This mattered: a ship on an `OrbitDB` has its `PositionDB` moved only every 5 minutes (`OrbitProcessor.RunFrequency`), so between those moves it does not move relative to Ceres. Its Kepler velocity (about 204 m/s at Ceres) is not how it moves on the map. Steering by that velocity, or aiming at its Kepler future position as the old code did, threw missiles hundreds of metres to kilometres off. On the first update there is no target sample yet, so the launch boost runs one more second.
4. **The overshoot rule** in `MissileGuidanceProcessor` (Terminal, not burning, no orders left, range opening) was right. It removed missiles early because the old order quit while half the propellant was left. The order now stays queued while the missile is still steering. The rule itself is unchanged.

Two further changes were needed for the hits to register:

- **`MissileGuidanceProcessor.RunFrequency` is now 1 s (was 5 s).** The fuze checks a straight line between position samples. Over a 5 s sample, the terminal corrections bent the path off that line by more than 50 m, so missiles that passed within 3 to 18 m did not detonate. Point defence runs on the same pass, but its shots scale with the sample length.
- **`NewtonMoveIcon.CreateEllipsePoints`** now uses `OrbitalMath.GetLongditudeOfPeriapsis`, as the hyperbola branch already did. `AoP + LoAN` drew a retrograde missile ellipse rotated. `CombatMapFixesTests.MissileTrajectory_…` caught it once missiles started looping back round Ceres.

## Defaults chosen

- `ThrustToTargetCmd.MinClosingFraction = 0.5`. The closing speed is held at no less than half the Δv the missile had when Terminal began. A missile that goes Terminal straight off the launcher (anything under 50 km, as at Ceres) still closes about as fast as its boost would have made it, and keeps the rest for corrections.
- Steering updates every `ceil(t_go / 4)` s, between 1 and 5 s. The last second coasts.
- No re-attack after a pass. Once the range opens after closing, the order ends and the overshoot rule cleans up. A burn after the pass would bend the fuze line.
- The test runs Foreground with point defence off. A system nobody watches runs its hotloops 10× slower (`FrequencyMultiplier`), so missiles there move and steer every 10 s.

## Open questions for Jon

- ~~Should ships in combat use `OrbitUpdateOftenDB` (1 s)?~~ Approved; done in ADA-137 below, with a marker instead of `OrbitUpdateOftenDB`.
- Is a 1 s missile guidance pass acceptable? With it, the 1-hour Ceres step test still runs in about 7 s. `ExpanseCombatScenarioTests` (point defence kill counts) was not run, by the test rule for this task.
- Should a missile that has gone past its target turn back for another pass when it still has propellant? It does not now.

# Ships in combat move every second (ADA-137)

Built on `damage/combat-orbit-tick`, focused tests pass, **not played**.

Jon approved moving ships in combat every second instead of every 5 minutes. Out of combat a ship on an `OrbitDB` keeps the 5-minute `OrbitProcessor` pass and its jumps (about 60 km at Ceres).

## What changed

- **`OrbitUpdateCombatDB`** (new, `GameEngine/Orbits/OrbitUpdateCombat.cs`) is an empty marker datablob, like `OrbitUpdateSlowDB`. The ship keeps its plain `OrbitDB`.
- **`OrbitUpdateCombatProcessor`** is a 1 s hotloop on that marker. Each pass it works out which ships are in combat (`CombatOrbits.ShipsInCombat`), adds the marker to new ones, drops it from ships that are no longer in combat, and moves each marked ship on an `OrbitDB` to where its orbit puts it now. The maths is the same as the 5-minute pass (`OrbitProcessor.TryRelativePosition`, then `MoveStateProcessor.ProcessForType`), so the two passes agree. A marked ship under thrust or warp is skipped; `NewtonMoveDB` and the others move it as before.
- **`GenericFiringWeaponsDB.OnSetToEntity`** marks the ship that opens fire. That first marker wakes the processor, which sleeps while no ship carries one (hotloops with nothing to do stop until a datablob of their type is set).
- **`ThrustToTargetCmd`** now steers only from the instance pass (new `ManagerSubPulse.HotloopsRunning`). Missile guidance gives the order from inside its hotloop pass, which runs before the orbit and movement passes of that second. The first target sample was therefore a second old but stamped with the current time. With moving targets the next update read twice the target's velocity, and 104 missiles passed 150 to 620 m wide with 1,400 to 2,000 m/s still unused. The 10-minute `ActionQueueDB` pass could hit an update the same way. Under a hotloop the order now re-queues itself for the instance pass of the same second.

### "In combat"

A ship (`ShipInfoDB`) in the same system is in combat while any of these holds:

1. it has a fire control set to open fire (it carries `GenericFiringWeaponsDB`);
2. an open fire control in the system targets it (`GenericFiringWeaponsDB.FireControlStates[i].Target`);
3. a guided missile in flight targets it (`MissileGuidanceDB.TargetId`).

Each pass reads only these two datablob lists, so the check costs little. It is decided again every second (every 10 s in a system nobody watches, from `FrequencyMultiplier`). The marker is dropped on the first pass after none holds. Not included: sensor contacts, hostile ships merely in range, point defence firing by itself, and kinetic or beam shots in flight. A ship under point-defence fire from missiles is covered by rule 3.

### Why a marker and not `OrbitUpdateOftenDB`

`OrbitUpdateOftenDB` derives from `OrbitDB`. The datablob store is keyed by exact type (`EntityManager.SetDataBlob` stores by `dataBlob.GetType()`), so a ship carrying it has no `OrbitDB` for `TryGetDataBlob<OrbitDB>`, `GetDataBlob<OrbitDB>`, `HasDataBlob<OrbitDB>` or `GetAllDataBlobsOfType<OrbitDB>`. There are 156 such lookups outside the tests, in 45 files: movement and planners (27 files: `MoveMath`, `MoveState`, transfer and warp planners, Newton actions, `InterceptCalcs`, `PatchedConic*`), `Orbits/*` (SOI entry and exit), `Galaxy` factories, colonies, `Sensors/SensorEntityFactory`, `Damage/ShipFacing`, `Api/GameProjector` (orbit lines on the map), and the client `DevTools` windows. Only `MoveMath`, `MoveState`, `MoveToPlanners` and the two debug windows check for `OrbitUpdateOftenDB` too. There are more problems:

- `TreeHierarchyDB.GetSameTypeDB` looks for an `OrbitUpdateOftenDB` on the parent body. Ceres has none, so it throws. The note in `NewtonianMovementProcessor` records this fault for missiles.
- `OrbitUpdateOftenDB.OnSetToEntity` does not call the `OrbitDB` one, so it schedules no SOI exit or entry and does not set the `PositionDB` parent.
- The `OrbitDB(OrbitUpdateOftenDB)` copy constructor does not call `CalculateExtendedParameters`.

With the marker, none of that code changes. Entering or leaving combat never replaces the orbit. It stays the same `OrbitDB` instance, with the same parent, elements and epoch, and the same SOI interrupts. The marker is saved with the game, and on a load the first pass decides again.

### Transitions

- Into combat: the ship is on its orbit at the next 1 s pass. Between 5-minute passes its `PositionDB` held the position of the last pass. That first 1 s pass moves it on to the current point of the same orbit, no further than the 5-minute pass would have, and from then on it moves one second of its orbit at a time.
- Out of combat: nothing moves. The position and velocity stay where the last 1 s pass put them, and the next 5-minute pass puts the ship on the same orbit.

## Results

`SolFlashpoint_LaunchedInterceptors_CloseOnTheirTargets_AndScoreHits`: 3 minutes, Foreground, point defence off.

| | ADA-136 (targets still for 5 min) | 1 s combat pass, before the `ThrustToTargetCmd` fix | after |
|---|---|---|---|
| missiles | 464 | 464 | 464 |
| detonations | 400 | 270 | 400 |
| within the 50 m proximity radius | 196 | 135 | 225 |
| damage replays from missiles | 363 | 313 | 362 |
| past the target and self-destructed | 0 | 104 | 0 |

`CombatOrbitTickTests` (5 tests) and `InterceptAccuracyTests` (11) pass, 16 in all. `Pulsar4X.Client.Host` builds with 0 errors. The full suite was not run, by the test rule for this task.

- `ShipsInCombat_MoveAlongTheirOrbitEverySecond`: 10 ships in the fight, 3,990 one-second samples. Each is on its orbit within 1 mm, and the largest step is 204.3 m.
- `ShipsOutOfCombat_KeepTheFiveMinuteOrbitPass`: every fire control ceased. 16 ships, no marker, at most 3 moves in 610 s, and the largest jump is 1,675.8 km. It is the fastest ship's 5-minute step, whatever it orbits.
- `EnteringAndLeavingCombat_KeepsTheOrbit`: opening fire with an empty weapon list marks the ship, leaving the same `OrbitDB` instance, parent and elements. Position and velocity match the orbit every second. On cease fire the marker goes, with no jump in position or velocity, and the next 5-minute pass puts the ship on the same orbit.
- `ShipInCombat_StillReadsAsAnOrbit`: the orbit is a plain `OrbitDB` found by exact-type lookups and still in the 5-minute pass list. The ship is still a child of its parent's orbit, `MoveType` is `Orbit`, and `MoveMath` future position and velocity match `PositionDB`.
- `CombatMarker_SavesAndLoads_AndIsDecidedAgainAfterTheLoad`: the marker survives a save and load, and the first pass drops it from a ship not in combat.

## Defaults chosen

- The "in combat" rules above, re-checked every second, with no grace time after combat ends.
- The marker stays on a ship that starts thrusting, so its orbit moves every second again as soon as it is back on one.
- Only ships are marked. A fire-control or missile target that is a colony or a planet is not.
- A combat ship whose `PositionDB` reads 1 s old inside a hotloop is consistent with the missiles, which `NewtonMoveDB` also moves later in the pass. Guidance and the fuze compare positions from the same pass. Only `ThrustToTargetCmd`, which stamps its samples with a time, needed the instance-pass fix.

## Open questions for Jon (ADA-137)

1. Should "in combat" also cover hostile sensor contacts in range, or a ship firing only point defence? It does not now. Ships moving to engage on an `OrbitDB` keep the 5-minute pass until someone opens fire.
2. Should a ship keep the 1 s pass for a while after combat (for example 5 minutes), in case fire reopens? It is dropped at once now. Dropping it costs nothing, and the marker comes back on the next pass.
3. Saving a game during a fight fails (`GenericFiringWeaponsDB` has no JSON constructor; see `agent-notes.md`). This bug was already there before this change. Should it be fixed next?
4. `OrbitUpdateOftenDB` is now used only for unguided projectiles: the `ProjectileInfoDB` branch in `NewtonianMovementProcessor`, plus the checks in `MoveMath` and the debug windows. Should those move to the marker too, so `OrbitUpdateOftenDB` can be removed?
