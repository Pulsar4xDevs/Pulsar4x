# Ground combat: one clash

A clash is one window of a ground battle: 48 beats of 5 minutes, so 4 hours. This is slice 2 of ground combat. `ClashRunner.Run` fights
one and gives a report. Nothing in the running game starts one yet: the clock, armies, saves and windows come with slices 3 and 4.

Code: `GameEngine/GroundCombat/`. Numbers: `Clash` in the `GroundCombatRules` of `GameData/basemod/groundCombat.json`, and the gun values
on the components there. What a hit does comes from the [duel tables](ground-combat-tables.md). Tests: `Pulsar4X.Tests/GroundCombat/`.

## The pieces

| Type | What it is |
|---|---|
| `BattleTerrain` | 6 x 4 km in cells of 50 m: height, kind of ground, regolith depth, cover |
| `GroundGroup` (mod data) | What moves: a rifle section of 10, a tank squad of 3, a gun, a column of 4 trucks |
| `GroupState` | A group before and after a clash: members and their conditions, place, suppression, morale and mood, digging, ammunition |
| `ClashSetup` | The seed, the clash's number in the battle, terrain, air density, objective and two sides |
| `ClashReport` | Both sides at the start and end, and every event between. The events applied to the start give the end |
| `ClashLog` | The report as text |

The terrain takes ground, broad height and regolith from the body's surface at the site. The battle's seed adds a ridge, small folds and
patches of cover, and leaves open ground on both sides of the ridge. The cells are kept, not the seed, so a later change of the generator
does not alter a battle under way.

## A beat

1. **Arrivals and strikes.** Groups enter in their beat. `ClashSetup.Strikes` is asked for landings, and told where each side's spotters
   call for one. Landings go in the report and do nothing yet (slice 3).
2. **Actions.** Hold, advance, flank, dig in, withdraw or resupply, from the side's plan: `Hold`, `Frontal` or `PinAndFlank`. Defenders
   nearest a flank march turn on it, unless they are suppressed.
3. **Spotting.** By range, cover, movement and firing, along a line of sight over the terrain.
4. **Movement.** All at once, a cell's length at a time.
5. **Fire.** Each gun type of a group takes one target. Rounds become hits by spread, range, posture, cover and digging. Each hit draws
   from the duel table for the side it met and its speed there.
6. **Suppression, then morale.** Every round adds suppression, hit or miss. Suppressed at 35: half speed and half fire. Pinned at 70: no
   movement and a quarter of the fire. It falls by 10 in a beat without incoming fire. Then morale, below.

Digging in goes from level 0 to 3 while a group holds still, helps only in the 90° arc in front, and is lost by moving or turning.

## Morale

Each group has morale from 0 to 100, and a mood that follows from it:

| Mood | When | What it does |
|---|---|---|
| Steady | 60 or more | |
| Shaken | below 60 | does not go forward, fires three quarters |
| Routing | below 30 | runs home, does not fire. Rallies to shaken at 45 |
| Broken | below 5, or half of its members out | leaves the battle for good |

What changes it in a beat:

- **Losses.** 100 times the share of the group lost in the beat, plus 350 times the square of that share. So four men of ten cost 96 when
  they go at once and 54 one by one. Someone hurt, or a vehicle that lost its gun or tracks, counts for 0.3.
- **Down:** pinned 4, suppressed 1, all fire from the side 2, all fire from behind 4 (part of the fire, part of it), and 2 for each
  neighbour within 300 m that runs, up to three.
- **Up:** a steady neighbour 0.3, each dug-in level 0.2, being steady 0.2, a beat without fire 0.5. A routing group gets 6 a beat once
  nobody has shot at it for two beats.

An army withdraws when the average morale of the groups that came able to fight is below 30. Those that rout, are broken or have left
count as 0. This replaces slice 2's fixed limit of half the groups.

## The same seed gives the same clash

In each step a group reads what all groups were at the start of it and writes only its own results. The results are then applied together
in order of group id. Every group has its own random stream for each beat, from the battle's seed, the clash's number, the beat and the
group's number in the battle, never an entity id. A test runs the groups in reverse order and expects the same report.

## Acceptance, 24 December 2026

Seeds 1 to 200, tables from DamageSim3D, forces of 6 rifle sections, 3 tank squads, 2 anti-tank guns and 4 trucks a side:

| Test | Target | Result |
|---|---|---|
| C1 flanking | objective taken at least 1.5 times as often as from in front | 75.5 % against 17.0 %: 4.4 times |
| C2 pinning | without suppression that advantage at least halves | 3.5 % against 3.5 %: none left |
| C3 losses | under 15 % out in the median even fight | 12.7 % |
| C4 digging | level 2 cuts losses from in front by a third, none from behind | half in the first hour; from behind the same |
| C5 time | 120 groups in under 50 ms | 24 ms |

These are first values, set by trying them out. What was learnt on the way:

- **Compare on more than 200 seeds when tuning.** One set of slice 2's values passed C2 on seeds 1 to 200 and failed it on 800 others.
- **With morale, an attack without suppression hardly ever succeeds.** The defenders are never pinned, so they never run. C2 therefore
  compares how many attacks more succeed, and how many times as often only when at least 5 % of the frontal ones do.
- **C3 is close to its limit.** A change that makes fire deadlier will probably break it.
- **C4 is about fire from in front.** Two lines 800 m wide and 400 m apart fire aslant at each other, past the edge of the dug-in arc, and
  digging in then helps little. The test uses lines within each other's arc, and no trucks, which leave their holes to bring ammunition.

## Known limits

- With Simple's coarse tables flanking brings nothing (50 % against 51 %): they hardly tell a tank's front from its side.
- Tanks and guns have only solid shot, which does little to infantry. No machine guns, high explosive or mortars yet.
- A group walks straight at its goal and stops at water or lava. There is no way round.
- Fuel is not counted.
- The test site's ground rises to the east by about 13 m, which helps Blue a little in even fights.
- The shape of the flank march (how far past the objective, how far apart) is in the code of `ClashState.Plan`, not in the data.
