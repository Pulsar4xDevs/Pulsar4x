# Ground combat: aircraft

Aircraft are based at a colony's airfield and fly to the battles in their reach. Over a [clash](ground-combat-clash.md) they are called in on
the enemy by those on the ground, and shot at by anti-aircraft guns and missiles. They are no groups on the field and march in no army.

Code: `GameEngine/GroundCombat/`: `GroundFlight` (what flies where), `Airfields` and `AirfieldDB` (bases), `ClashAir` and `ClashStateAir`
(sorties). Numbers: `Air` in the `GroundCombatRules` of `GameData/basemod/groundCombat.json`, and the values on the components there.
Tests: `Pulsar4X.Tests/GroundCombat/AirforceTests.cs`.

## What flies where

An aircraft is a design with a `Lift` component in place of running gear. The unit designer takes them like any other part.

| Lift | Needs | Stock design |
|---|---|---|
| Wings | 0.3 kg/m³ of air | Attack jet: cannon, bombs, top-attack missiles. About 400 km |
| Rotors | 0.7 kg/m³ | Attack rotorcraft: cannon, rockets. About 200 km |
| Thrusters | nothing | Lift gunship: cannon, rockets, top-attack missiles. About 125 km |

- **Air.** Wings and rotors lift in proportion to its density. Below the least they do not work at all.
- **Oxygen.** Jet and turboshaft engines have `NeedsOxygenKPa`, as tank engines do. The rocket pumps of the gunship need none.
- **Gravity.** The same lift carries more in less of it, up to `MostLoads` times the munitions of Earth, and fuel goes further in proportion.
- The planets are taken as their data have them. So on Luna and Mars only thrusters fly.
- A new design with wings or rotors has to fly on Earth, and one with thrusters in the gravity of Luna.

The hull is thin sheet in blocks, like other hulls, so the duel tables and the 3D scenes need nothing of their own.

## Airfields

The airfield is a colony installation (`airfield` in `installations.json`, `AirfieldAtb`) with stands for 12 aircraft, or 2 to 48 by its
design, and comes with Industrial Base. A colony that has one raises air groups, which cost people, goods and time as an army's groups do.

The base keeps fuel (rp-1) and munitions for `StoredSorties` (3) of each group, from the colony's stock. After a clash in which it flew, a
group is rearmed, refuelled and repaired in `HoursToRearm` (12), so it is ready for the next day's. When goods are short it gets a share.

A group can move to another airfield on the same body within twice its radius. When a colony is taken, the groups there are lost.

## Sorties

When a battle's window opens, every group that stands by, is ready and has the site within its radius is assigned to it. Take-off is timed so
that the first sortie is over the field in beat 1. A group flies as a whole, at most three times in a clash; between sorties lie the flight
there and back and 40 minutes on the ground. No sortie starts without the fuel for it, or with nothing to drop.

A sortie waits up to 6 beats to be called in, and goes home with its load if nobody does. The rules for calling are those of
[strikes from orbit](ground-combat-battle.md): the target has to be spotted, what a forward observer sees comes first, and nothing is attacked
within 200 m of the sortie's own side. Then it makes one pass with all that is of use:

- **Cannon** in a dive of 35°. Each hit meets the roof or the side towards it, by how much of each it sees.
- **Bombs and rockets** scatter round where the target will be by the call, and hit whoever is there by the rules of lobbed shells. A forward
  observer brings them closer and leads a moving target. Bombs leave craters.
- **Top-attack missiles** go for vehicles, and meet the roof.

## Anti-aircraft fire

Before it attacks, every enemy group with a gun that has `AirRangeM` fires at the sortie where that comes nearest on its run. It has to be in
range and in sight, and smoke over the gun hides it. Being suppressed, shaken or on the move costs fire; pinned groups do not fire. Guns hit by
spread, range and the aircraft's speed, missiles with `AirHitChance`. Each hit draws from the duel table of the round and the aircraft.

An aircraft that loses its engine, its lift or its crew comes down with all aboard. The others may turn away, from the fire
(`AirDeterrence` of each gun) and from their losses (`BreakOffPerLoss`): then they attack nobody, and keep their load.

Stock groups: an anti-aircraft gun section (2.5 km) and a surface-to-air missile section (8 km), and an air defence battery of both.

## In the report

`SortieArrived`, `AirFired`, `SortieHit`, `SortieShotDown`, `SortieDrivenOff`, `SortieAttacked` and `SortieWentHome` are events like others, and
`ClashReport.Air` has each air group before and after. Aircraft have ids from 1000 on; the shooter of a `MemberHit` is the id with a minus.
The log, the after-action report, and the 2D and 3D replay all show them. Air groups draw from random streams of their own, so a clash without
aircraft goes as it did before there were any.

## Not there

- Aircraft do not fight each other, and are safe on the ground at their base.
- The tables have no view from below: anti-aircraft fire meets the front, side or rear.
- Hits on aircraft are in the log, and cannot be replayed one by one.
- Aircraft do not fly to fights inside ships and buildings.
