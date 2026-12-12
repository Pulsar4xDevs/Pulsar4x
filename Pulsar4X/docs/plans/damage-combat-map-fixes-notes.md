# Damage: combat map fixes

Branch `damage/combat-map-fixes` (from `DamageBranch` @ 662904bad). Tests pass, **not played**. Delete once played.

Jon loaded Sol Flashpoint (Expanse Combat Test) as UNN and stepped once with `1 Hours`. Three things went wrong. The client crawled. Lasers showed as vertical red lines floating beside Donnager and Medina. Missiles drew long blue V-shaped lines and straight drops to Ceres.

Tests: `CombatMapFixesTests` (four tests). Numbers below come from a headless probe of the same game: seed 12345, single thread, steps of 60 s up to 3600 s. The probe was deleted afterwards.

## 1. The one-hour step: sensor scans doubled every scan time

**Before.** The entity count stayed flat at 742 (148 missiles), yet each game minute took twice as long as the last: 0.6 s, 1.2 s, 2.1 s, 3.5 s, 7.0 s, 12.8 s, then 27.2 s for the minute ending at 15 min. The single 3600 s step never finished (it was stopped after 10 min). Per-processor timing put `SensorScan` on top, doubling every minute. Kinetic salvos and NewtonMove grew only linearly.

**Cause.** `SensorScan.ProcessEntity` queued its next scan inside the loop over the entity's sensors. A ship with two sensors queued two rescans. Each of those queued two more. The interrupt queue does not de-duplicate. This is not limited to the Expanse scenario: any ship with more than one sensor does it, at its scan time.

**Fix.** One rescan per entity per pass, at the shortest scan time of its sensors. Every pass already scans all of them.

**After.** The one-hour step takes 4 to 5 s. Each 60 s step takes about 200 ms, flat. The queue holds one scan per sensor entity (19 for 19). At the end: 606 entities, 12 missiles, 3 beams, 0 salvos.

## 2. Missiles that have passed their target were kept for 12 hours

**Before.** All 148 missiles left at 1 h were opening their range: 136 in Terminal and 12 in Coast, all with fuel left. ThrustToTarget is issued once, on entering Terminal. Nothing turns a missile back after it overshoots, so it flew on until `MaxFlightTime_s` (12 h). The whole time it was a live entity, and a trajectory icon rebuilt on every push.

**Fix.** `MissileGuidanceProcessor` destroys a missile that meets all of these: it was in Terminal at the last sample, it is not burning, it has no order queued, and its range is opening. That is the same outcome as the flight-time limit. This is the one behaviour change in this branch (open question 1).

**After.** 12 Coast missiles are left at 1 h (open question 2). There are no spent Terminal missiles. `ExpanseCombatScenarioTests`, `PointDefenceTests` and `MirvCarrierTests` still pass.

## 3. Lasers aimed off the line of sight and drew frozen lines

**Before.** A beam fired at an engaged target 10 km away had its velocity 4.8° off the line of sight. In the fight the probe logged shots up to 35° off. The cause is `WeaponUtils.PredictTargetPositionAndTime`, which used `MoveMath.GetAbsoluteFuturePosition` as an absolute position. For an orbiting ship that Kepler position sat about 1 km from its `PositionDB`. The Newtonian `GetAbsoluteState` and `GetRelativeState` also integrated in whole 1 s steps, so a 33 µs light-time prediction moved the target a full second ahead.

The map line had a second problem. `BeamView` used `BeamInfoDB.Positions`, absolute points frozen on the tick the beam was fired. A beam lives until the next beam-processor run: 1 to 2 s in a watched system, 10 s in a background one. Meanwhile the ships move with Ceres at about 15 km/s. The test measured the start point 16.6 km away from the firer after 1 s. With ships 10 km apart, that is the line floating beside them at the wrong angle.

**Fix.**
- Prediction is now the target's current position plus the displacement the move maths gives over the time to target.
- The Newtonian integrators take a part step for a part second.
- The projector draws a beam that has not yet hit or missed from its firer's current position to its target's current position. A missed beam flies on at light speed and keeps its own segment.

**After.** The aim is within 0.01° of the line of sight. The map line ends within 1 m of the firer and the target on every tick of the beam's life.

## 4. Missile trajectories: spikes to the parent's centre

**Cause.** `NewtonMoveIcon.CreateHyperbolicPoints` filled only the drawn arc, the middle of a full-ellipse sized array (255 slots). The other slots stayed (0,0), which is the parent's centre (Ceres). The trail walk wrapped around the array like an ellipse. Starting from the missile, it ran into those empty slots and drew straight lines to Ceres and back. Those are the V shapes in screenshot 1 and the straight drops in screenshots 2 and 3. Every missile near Ceres is on a hyperbola.

**Fix.** The same construction as `NewtonSimpleIcon` and `OrbitHyperbolicIcon2`: `CreatePrimitiveShapes.HyperbolicPoints` from SOI to periapsis to SOI, every slot filled. The walk does not wrap. The ellipse path and the thrust line are unchanged.

**Check.** Each missile's icon is built from its real `NewtonMoveView` at 10, 30, 60 and 120 s. Every point is finite and on the conic of the drawn elements (exact for hyperbolas). No point lies inside periapsis. The arc passes through the missile.

## Open questions

1. A missile that overshoots in Terminal now self-destructs. Should it turn back and spend its reserve on a second pass instead?
2. 12 missiles are still coasting away at 1 h. They never reach Terminal, because they are opening and outside terminal range, so they keep flying to 12 h. Should a coasting missile whose range is opening, with not enough Δv left to close, also self-destruct? Or should `MaxFlightTime_s` come from the design's Δv and range?
3. The ellipse path of `NewtonMoveIcon` (and of `NewtonSimpleIcon` and `KeIcon`) builds its points with a rotation recurrence. At e ≈ 0.8 that drifts about 2 % off the true ellipse. It is visually minor and not changed here (agent-notes, "NewtonMoveIcon ellipse drift").
