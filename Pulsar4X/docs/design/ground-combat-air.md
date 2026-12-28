# Ground combat: aircraft

Aircraft are based at a colony's airfield and fly to the battles in their reach. Over a [clash](ground-combat-clash.md) they are called in on
the enemy by those on the ground, and shot at by anti-aircraft guns and missiles. They are no groups on the field and march in no army.

Code: `GameEngine/GroundCombat/`: `GroundFlight` (what flies where), `Airfields` and `AirfieldDB` (bases), `ClashAir` and `ClashStateAir`
(sorties). Numbers: `Air` in the `GroundCombatRules` of `GameData/basemod/groundCombat.json`, and the values on the components there.
Tests: `Pulsar4X.Tests/GroundCombat/AirforceTests.cs`, and `AirforceTests.AirSuperiority.cs` for altitudes, fighters and scouts.

## Roles and altitudes

An aircraft's parts make its role; nobody sets it. A group does what the first of these does that any of its aircraft is:

| Role | Its parts | What it does | Altitude |
|---|---|---|---|
| Ground attack | any gun or rack for the ground | waits off the map to be called in, attacks once | Low |
| Fighter | only weapons with `AirToAirRangeM` | circles, and fights the enemy's aircraft | `FighterBand`: High |
| Scout | no weapon, and observer's gear | circles, finds the enemy and directs fire | `ReconBand`: Medium |

`Bands` gives the height of each layer over the ground: Low 600 m, Medium 2,000 m, High 6,000 m. The `Ceiling` of the lift can keep an aircraft lower:
rotors stay Low, thrusters get to Medium, wings to High.

- **Sight.** Lines of sight are drawn from the true height over the relief. A ridge hides a low aircraft and a high one sees over it.
- **Guns** have a share of their hits in each layer (`AirBandShare`): the 30 mm gun all of them at Low, 0.35 at Medium and none at High.
- **Missiles** reach all three, best at Medium (1.2).
- **Fighters** find what flies Low least often (`InterceptChance` 0.6, 0.9 and 0.8).

The game data have a fighter jet (30 mm cannon, missiles and the cameras of a scout) and an attack jet, two to a flight. Scouts, and aircraft for worlds
without air, are for the player to design.

## What flies where

An aircraft is a design with a `Lift` component in place of running gear. With wings it also has [propellers or jet exhausts](ground-kit-templates.md#propellers-and-jet-exhausts) for its engine. The unit designer takes them like any other part.

| Lift | Needs | For example |
|---|---|---|
| Wings | 0.3 kg/m³ of air | `attack-jet`: cannon, bombs, top-attack missiles. About 400 km |
| Rotors | 0.7 kg/m³ | Cannon and rockets, about 200 km. No design in the game data |
| Thrusters | nothing | Cannon, rockets and missiles, about 125 km. No design in the game data |

- **Air.** Wings and rotors lift in proportion to its density. Below the least they do not work at all.
- **Oxygen.** Jet and turboshaft engines have `NeedsOxygenKPa`, as tank engines do. Rocket pumps need none.
- **Gravity.** The same lift carries more in less of it, up to `MostLoads` times the munitions of Earth, and fuel goes further in proportion.
- **Engines** carry only [so much](ground-kit-templates.md#the-engine-templates): with too little thrust an aircraft is slower, or does not take off.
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

## Over the battlefield

Fighters and scouts wait for no call. They circle round the objective for `LoiterBeats` (10 beats, 50 minutes) at a radius of 900 m, 80° in a
beat, fighters 1 km towards their own side. `SortieMoved` has their way in each beat, and the run in of an attack. A sortie that waits to be called in is
off the map and has no place on it. They go home when their time is up, when they are driven off, and fighters when they have nothing left to fire.

**Fighters.** Each can meet one enemy sortie in a beat, by the `InterceptChance` of its altitude:

1. Those that circle look for the enemy's fighters first, and then for his scouts.
2. Those that have met nobody can catch an attack at the start of its run in.

So an escort is simply a flight of one's own fighters over the field: it keeps the enemy's busy. Both sides of a fight fire at the same time, if they can.
Cannon hit by spread, size and speed, missiles with `AirHitChance`; a faster aircraft hits more often, up to `MostSpeedAdvantage`. Each hit draws from the
duel table of the round and the aircraft, as one from the ground does. Fighters are met from any side, others from abeam or behind. Then either side may turn
away, by the same rule as from anti-aircraft fire.

The side that alone has fighters there has **air superiority** (`AirSuperiority`, told when it changes). It has no effect of its own: it is what
the fighters do. The battle log and the after-action report tell how long each side had it, and how many aircraft it shot down.

**Scouts** find enemies as groups on the ground do, from the air and `AirSpotsShare` times as far as plain eyes. Cover, standing still, smoke and
relief hide from them too. While they are there and see a target, they are forward observers for it: for artillery, strikes from orbit and air attacks, with
the same smaller scatter. A forward observer on the ground who sees it goes first. When they are gone, so is the help. Their id as an observer
is that of the air group with a minus.

## Anti-aircraft fire

Before it attacks, every enemy group with a gun that has `AirRangeM` fires at the sortie where that comes nearest on its run. At one that circles
it fires in every beat, with `LoiterFireShare` (0.25) of that. It has to be in range and in sight, and smoke over the gun hides it. Being suppressed, shaken or on the move costs fire; pinned groups do not fire. Guns hit by
spread, range and the aircraft's speed, missiles with `AirHitChance`. Each hit draws from the duel table of the round and the aircraft.

An aircraft that loses its engine, its lift or its crew comes down with all aboard. The others may turn away, from the fire
(`AirDeterrence` of each gun) and from their losses (`BreakOffPerLoss`): then they attack nobody, and keep their load.

The game data have an anti-air section of vehicles with surface-to-air missiles (8 km), and an air defence battery of those and supply trucks. The anti-aircraft gun
(2.5 km) is a part for designs of one's own.

## In the report

`SortieArrived`, `SortieMoved`, `AirFired`, `SortieFired`, `SortieHit`, `SortieShotDown`, `SortieDrivenOff`, `SortieAttacked`, `SortieWentHome` and
`AirSuperiority` are events like others, `GroupSpotted.ByAirId` names the scouts who found a group, and
`ClashReport.Air` has each air group before and after. Aircraft have ids from 1000 on; the shooter of a `MemberHit` is the id with a minus.
The log, the after-action report, and the 2D and 3D replay all show them. Air groups draw from random streams of their own, so a clash without
aircraft goes as it did before there were any.

The replay draws the layers at 650, 1,100 and 1,600 m, so that they fit into one picture with the ground, with a line from each sortie down to it.
Fighters and scouts leave a trail, a fighter turns towards whom it fires at, and lines go from one's own scouts to those they find and to where the fire falls
that they direct. The enemy's scouts are shown, and not what they found.

## Not there

- Aircraft are safe on the ground at their base.
- Nobody chooses a role, an altitude or a time for a group: that follows from its parts and the rules.
- The tables have no view from below: anti-aircraft fire meets the front, side or rear.
- Hits on aircraft are in the log, and cannot be replayed one by one.
- Aircraft do not fly to fights inside ships and buildings.
