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

- Ships on an `OrbitDB` move on the map only every 5 minutes, and then jump along their orbit (about 60 km at Ceres). A missile in flight across that jump loses its target. Should ships in combat use `OrbitUpdateOftenDB` (1 s)? Not changed here. It is also in `agent-notes.md`.
- Is a 1 s missile guidance pass acceptable? With it, the 1-hour Ceres step test still runs in about 7 s. `ExpanseCombatScenarioTests` (point defence kill counts) was not run, by the test rule for this task.
- Should a missile that has gone past its target turn back for another pass when it still has propellant? It does not now.
