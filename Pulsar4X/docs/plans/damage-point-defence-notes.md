# Damage: point defence / CIWS (as built)

Branch `damage/point-defence`, from DamageBranch @ 9a9d214ef (after MIRV / bomb-pumped laser). Tests pass; **not played** in the client. No UI.

## What it does

Ships fitted with point defence mounts shoot down hostile missiles in flight, MIRV darts included, before those missiles can detonate or release submunitions.

## Pieces

| File | What |
|---|---|
| `GameEngine/Weapons/WeaponPointDefence/PointDefenceAtb.cs` | Component attribute: `Range_m`, `TrackingSpeed_ms`, `ShotsPerSecond`, `Effectiveness` (kill chance per shot, 0 to 1), `FinalFireOnly`. Installing it gives the parent a `PointDefenceDB`. |
| `GameEngine/Weapons/WeaponPointDefence/PointDefenceDB.cs` | `PointDefenceMode` enum, `PointDefenceEngagement` record, `PointDefenceDB`: mode, last pass time, the ship's position sample, and the last 64 engagements. |
| `GameEngine/Weapons/WeaponPointDefence/PointDefenceProcessor.cs` | `SetMode`, `HitChance`, `InRangeWindow`, `Engage` (one pass per defender per time), `IsHostile`. |
| `GameEngine/Weapons/WeaponMissile/MissileGuidanceProcessor.cs` | Additive hook only: `Update` calls `PointDefenceProcessor.Engage(manager, now)` first, then returns if the missile was shot down. |
| `GameData/basemod/TemplateFiles/pointdefence.json` | `ciws-turret` and `point-defence-mount` templates. |
| `GameData/basemod/modInfo.json` | One line, `TemplateFiles/pointdefence.json`, before `damageResistance.json`. |
| `Pulsar4X.Tests/Weapons/PointDefenceTests.cs` | 18 tests. |

## Modes (`PointDefenceProcessor.SetMode(entity, mode)`)

- **Off**: holds fire.
- **PointDefence** (the default when a mount is fitted): missiles aimed at this ship, at each mount's full range.
- **AreaDefence**: missiles aimed at this ship, or at any ship of its own faction or of a faction it is Friendly or Allied with. `FinalFireOnly` mounts (CIWS) still fire only for their own ship.
- **FinalDefensiveFire**: missiles aimed at this ship, held until they are inside half of each mount's range (`FinalFireRangeFraction` 0.5), then fired on with a ×1.25 hit chance (`FinalFireAccuracyBonus`).

Hostile missile: of another faction that the defender is Hostile to, or has no stance toward (the same rule as `MissileTargeting.IsHostileShip`). Missiles of one's own, a Neutral, Friendly or Allied faction are never engaged.

## Scheduling

The pass runs inside the guidance tick (5 s). The first missile `Update` at a given time runs `Engage` for every defender in the system; each defender stamps `LastEngagementTime` so later missiles in the same tick do not run it again. That makes the pass come before every detonation check of the tick, whatever order the hotloop dictionary runs processors in. No new hotloop processor and no new datablob-driven schedule, so replay and SceneHash are unchanged. With no `PointDefenceDB` in the system, `Engage` returns at once and draws nothing.

## One pass

For each missile with a guidance sample before now and a live target:

1. The same fuze check `TryDetonate` runs (closest approach to its own target, contact, proximity, timer) gives the detonation time in this interval, or none.
2. Urgency: the detonation time; else the time to reach its target at the current closing speed.

For each defender (by entity id), the missiles it may engage are sorted by urgency, then id. Its mounts are taken longest range first. For each missile and mount:

- The missile's straight line relative to the defender over the interval (the defender's earlier position is the missile's `LastTargetPosition_m` when it is the target, its own sample when that was taken at the same time, else its current position).
- Window = the part of the interval inside the mount range, cut at the detonation time. No window: no shots.
- Shots = `min(budget, rate × window)` with stochastic rounding. Budget per mount per pass = `rate × the longest interval among the missiles`.
- Each shot kills one missile of the salvo with `HitChance`; fire stops when the salvo is gone. Salvo at 0: `Destroy()` at once (no detonation, no submunition release). Otherwise `ProjectileInfoDB.Count` is lowered (a partly killed bus releases fewer darts).

Hit chance: `effectiveness × min(1, tracking / relative speed) × clamp((body radius / 0.1 m)^2, 0.05, 1) × bonus`, capped at 1.

Random draws: one `Pcg32Random` per defender per pass, seeded `SeedTree.Derive(MissileImpactBuilder.MakeSeed(defender.Id, now.Ticks), "point-defence", 0)`. The same state gives the same intercepts (tested with two separate games).

Records: one `PointDefenceEngagement` per missile engaged (time, defender, missile, its target, its faction, shots, kills, destroyed, hit chance) on the defender's `PointDefenceDB.Engagements`. One game log event per defender per pass that fired: `TargetDestroyed` if anything was killed, else `TargetMissed`, for the defender's faction. No new `EventType`.

Released MIRV darts are new missiles with a sample at the release point, so the next pass engages them along their flight from the release.

## Basemod defaults

| Template | Range | Tracking | Rate | Kill chance per shot | Final fire only | Mass |
|---|---|---|---|---|---|---|
| `ciws-turret` | 5 km (1 to 10) | 15 km/s (5 to 40) | 50 /s (10 to 100) | 5 % | yes | 2000 + 200·km + 50·km/s + 20·rate kg |
| `point-defence-mount` | 30 km (10 to 100) | 10 km/s (2 to 25) | 4 /s (1 to 20) | 25 % | no | 3000 + 60·km + 100·km/s + 150·rate kg |

Accuracy is a fixed display value, not a designer slider.

## Tests

`dotnet test Pulsar4X.Tests.csproj -m:2 --filter "FullyQualifiedName~PointDefence"`: **18 passed, 0 failed.** They cover template loading, the hit chance, the range window, `SetMode`, Off holding fire (missile hits), self defence shooting down a missile before impact with a record and one log event, range gating, self vs area defence, a CIWS in area mode, friendly and own missiles left alone, urgency order under a tight budget, no shots at a missile another defender already killed, salvo kills one by one, a MIRV bus shot down before release (no darts), released darts engaged in the next pass, and the same intercepts from two identical games. Full solution build: 0 errors. Other suites were not run, as instructed.

## Open questions for Jon

1. Detection: point defence sees every missile in the system; it does not use sensors or contacts. Should a mount need a sensor contact (or its own radar range)?
2. The default mode when a mount is fitted is PointDefence (self), so AI and players get defence without a UI. Should it start Off?
3. Final defensive fire as built: half range, ×1.25 hit chance. Is that the meaning you want, or should it mean "CIWS only"?
4. Area defence covers same-faction, Friendly and Allied ships anywhere within the mount's range of the missile's path. Should it be limited to the defender's fleet?
5. The budget is per mount per pass (`rate × longest missile interval`), not per overlapping moment, so two missiles whose windows overlap can both get a mount's full rate in a short window. Good enough, or model the mount's time line?
6. Hit chance size term is body area against a 0.1 m radius reference, floor 5 % (it was 1 m until the 2026-12-12 volume normalization made missile bodies realistic: a stock 20 kg dart is now about 0.075 m in radius). Should it use a radar or optical cross-section instead?
7. There is no ammunition, power, heat or crew use. Should mounts use ammunition (kinetics branch) or power?
8. The templates are not unlocked by any tech or the warp-tech scenario (scenario files were out of scope). Which tech should unlock them, and should the default designs carry one?
9. No PD "fire control" component: each mount is self-directed. Should area defence need a separate PD fire control?
10. A missile launched point-blank gets one free tick before point defence can see it (it has no sample yet). Acceptable?
11. A partly killed salvo keeps its name ("Missile x5") though its count fell. Rename it?
12. The game log event reuses `TargetDestroyed` / `TargetMissed`. Add a dedicated `MissileIntercepted` event type (it may pause the game by default)?
