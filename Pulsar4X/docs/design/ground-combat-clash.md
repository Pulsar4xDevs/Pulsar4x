# Ground combat: one clash

A clash is one window of a ground battle: 48 beats of 5 minutes, so 4 hours. `ClashRunner.Run` fights one and gives a report. What goes on
round it, from day to day and in the running game, is in [battles, armies and strikes from orbit](ground-combat-battle.md).

Code: `GameEngine/GroundCombat/`. Numbers: `Clash` in the `GroundCombatRules` of `GameData/basemod/groundCombat.json`, and the gun values
on the components there. What a hit does comes from the [duel tables](ground-combat-tables.md). Tests: `Pulsar4X.Tests/GroundCombat/`.

## The pieces

| Type | What it is |
|---|---|
| `BattleTerrain` | 6 x 4 km in cells of 50 m: height, kind of ground, regolith depth, cover |
| `GroundGroup` (mod data) | What moves: a rifle section of 10, a tank squad of 3, a gun, a column of 4 trucks, or a mix such as a scout tank with two heavy ones |
| `GroupState` | A group before and after a clash: members and their conditions, place, suppression, morale and mood, digging, ammunition |
| `ClashSetup` | The seed, the clash's number in the battle, terrain, air density, objective and two sides |
| `ClashReport` | Both sides at the start and end, and every event between. The events applied to the start give the end |
| `ClashLog` | The report as text |

The terrain takes ground, broad height and regolith from the body's surface at the site. The battle's seed adds a ridge, small folds and
patches of cover, and leaves open ground on both sides of the ridge. The cells are kept, not the seed, so a later change of the generator
does not alter a battle under way.

## A beat

1. **Arrivals and strikes.** Groups enter in their beat. `ClashSetup.Strikes` is asked for landings, and told where each side's spotters
   call for one, first on what a [forward observer](#artillery-and-forward-observers) sees. A landing suppresses who is near, kills people
   and stops vehicles close by, friend and enemy alike. Digging in helps, and after the first one those in the open spread out.
2. **Actions.** Hold, advance, flank, dig in, withdraw or resupply, from the side's plan: `Hold`, `Frontal` or `PinAndFlank`. Defenders
   nearest a flank march turn on it, unless they are suppressed.
3. **Spotting.** By range, size, optics, cover, movement and firing, along a line of sight over the terrain. See [below](#spotting).
4. **Movement.** All at once, a cell's length at a time.
5. **Fire.** Each gun type of a group takes one target. Rounds become hits by spread, range, posture, cover and digging. Each hit draws
   from the duel table for the side it met and its speed there. Artillery lobs its shells at what others see instead.
6. **Suppression, then morale.** Every round adds suppression, hit or miss. Suppressed at 35: half speed and half fire. Pinned at 70: no
   movement and a quarter of the fire. It falls by 10 in a beat without incoming fire. Then morale, below.

Digging in goes from level 0 to 3 while a group holds still, helps only in the 90° arc in front, and is lost by moving or turning.

## Spotting

A group is seen with a chance of 1 minus its distance over a range. That range is `SpotRangeM` (1200 m) times:

- **its visibility.** A soldier is 1. A vehicle is its area, front and side averaged, over `SpotAreaM2`, to the power `SpotAreaPower`, times the
  `SpottedShare` of its components: less than 1 for a low hull, more for a tall one. So the anti-tank gun is at 1.5, the light scout tank
  1.8, the tank 2.5, the truck 2.7 and the heavy tank 2.9.
- **the sight of who looks.** Plain eyes are 1. Field glasses give 1.3, a commander's periscope 1.25, scout optics 1.7, a forward observer
  kit 1.4 and a fire-direction suite 1.5 (`SpotsShare`). The best one counts.
- 0.5 for standing still, 2.5 for having fired, and less in cover.

A group is as visible as the most visible of its members still in the fight, and sees as well as the one that sees best.

## Artillery and forward observers

A gun with `Indirect` lobs its shells over hills. A group in which at least half of the armed members have one for a main gun is artillery.
The numbers are on the gun and in `Clash.IndirectFire`.

- **It stays in the rear.** It starts `BehindLineM` (800 m) behind its army's line. In an attack it fires from its own side of the
  objective, never nearer to it than `StandOffM` (1500 m). It neither assaults nor flanks, and digs in where it stands.
- **It shells any enemy its side has spotted**, in sight of it or not, from `MinRangeM` to `RangeM` (600 to 8000 m for the howitzer), and only when it
  has not moved in the beat.
- **Each shell comes down by itself**, `ScatterM` (100 m) off in each direction by a normal spread, and does what a strike from orbit with
  its `Burst.BlastKg` does, to friend and enemy alike. It is no duel of round and armour, so such a hit cannot be fired again in 3D.
- **It is never called down near friends.** No target is nearer than `Strike.DangerCloseM` (200 m) plus the scatter to a group of its own side,
  and neither is the point the shells are aimed at.
- **Overrun, it fires straight** at an enemy that it sees within `DirectRangeM` (1000 m), like any other gun and by the duel tables.

A **forward observer** is a group with a member still in the fight whose equipment has `Observer`. It directs fire at an enemy as long as it sees that enemy
itself and is not pinned, running or gone. What it directs:

| | With an observer | Without |
|---|---|---|
| Who is shelled | enemies an observer sees go first | any that is spotted |
| Artillery scatter | 35 % (`ObservedScatterShare`) | 100 % |
| Artillery rate of fire | full | half (`UnobservedFireShare`) |
| Time in which a moving enemy gets away | half (`ObservedLeadLagShare`): the observer leads it | all of it |
| Strikes from orbit | 35 % of the scatter, aimed half a beat behind the enemy | the usual scatter, aimed where it was a beat ago |

A group that is mostly observers never marches round a flank. In an attack it goes forward only until it sees an enemy within `ObserveFromM`
(900 m), and on to the high ground of the objective when it sees none.

### Moving targets

Fire comes down where the target was when it was called for. For artillery that is `FireDirectionDelayS` (90 s) and the flight of the shell, its
distance over the gun's `FlightSpeedMs` (250 m/s): 102 s at 3 km. For a strike from orbit it is one beat. So the aim point lies behind the
target, on the straight line of its last beat and never before the start of it. A target that stood still is hit where it is.

| Target on open lowland, at 3 km | Artillery, with an observer | Without | Strike from orbit, with an observer | Without |
|---|---|---|---|---|
| Infantry, 0.8 m/s | 41 m behind | 82 m | 120 m | 240 m |
| Vehicles, 1.6 m/s | 82 m behind | 163 m | 240 m | 480 m |

Rough ground, climbs and suppression slow a group down, and shorten that.

### What it is worth

In 200 even battles with these groups added:

| Extra groups | Red wins | If shells took no time | Shellings directed | Blue's losses to artillery |
|---|---|---|---|---|
| none | 48.0 % | 48.0 % | | |
| Red 1 battery | 53.5 % | 57.5 % | 0 % | 10.3 % |
| Red 1 battery, 1 observer team | 75.5 % | 77.5 % | 33 % | 25.4 % |
| Red 2 batteries | 66.0 % | 64.5 % | 0 % | 21.1 % |
| Red 2 batteries, 2 teams | 94.5 % | 96.5 % | 57 % | 31.5 % |
| Red 2 teams | 67.5 % | 67.5 % | | |
| Red 1 tank squad | 73.0 % | 73.0 % | | |
| both 2 batteries, 2 teams | 52.0 % | 46.5 % | 63 % | 42.3 % |

With 200 battles a difference of a few points is chance. The time to target changes little because most shells fall on those who stand still: with 2
batteries and 2 teams, 22 % of the directed rounds and 28 % of the others go to a target that moved in the beat.

## Guided missiles

A gun with `Profiles` fires guided missiles. For each target the crew takes the way that is worth most of those it has:

- **Direct**, like any other round.
- **Top attack.** It comes down on the roof: neither the crest nor what the target has dug hides it, and the hit is of the roof row of the duel table.
- **Bunker buster.** Digging in counts `Strike.BunkerBusterLevels` less.

The `guided-missile-launcher` has all three, 2500 m of range and three missiles a gunner. A `guided-missile-team` at 1200 m from three tanks knocks out 1.4 of them from above
and 0.1 straight ahead. What missiles [from orbit](ground-combat-battle.md#missiles-from-orbit) do is alike.

## Lasers and smoke

A round with a `Beam` is a pulse of light: it does not drop or slow down, but air takes 10 % of it in a kilometre (as much less as the air is thinner), and smoke far more.

**How much gets through** is a curve in the data, `Clash.Smoke.BeamShare`, with straight lines between its points:

| Smoke | 0 | 20 | 40 | 60 | 80 | 100 |
|---|---|---|---|---|---|---|
| Energy left | 100 % | 72 % | 45 % | 22 % | 8 % | 2 % |

The duel table has a laser's hits at the three shares of its energy that a bullet has of its speed. A hit in between is drawn from the row above or below, the nearer one the oftener,
and below the last row fewer hits do anything (`GroundBeams`). So a laser weakens evenly: first it no longer goes through armour, then it does nothing.

**Smoke on the field** is 0 to 100 in each cell of 50 m, and 200 m of it (`DepthM`) count as much as a room full. It comes from

- blasts: shells and strikes, by the cube root of their charge;
- burning vehicles, 25 a beat for an hour;
- smoke shells. Artillery that has them (`AlsoFires`) lays them on groups with lasers until the smoke there is thicker than 60, and then fires high explosive again.

A beat keeps 70 % of it. Below 0.01 kg/m³ of air none hangs, so on the Moon lasers are at their best. Smoke does nothing to other weapons, nor to who sees whom; for that the
balance of all battles would have to be set again.

A `laser-section` of ten has rifles of 100 kJ a pulse, 12 a beat to 1000 m. One hit is about as good as one of a rifle bullet, on the unarmoured and on rifle plates.

## Mixed groups

A group of several designs moves as fast as its slowest. An enemy aims at one of the designs in it, by what its round is worth against that
one, and the hits fall on members of that design. Fragments fly at everyone. How much suppression counts goes by how many of them are
people. A group with guns and supplies of its own fills its own magazines from them first, and then those of whoever is within
`ResupplyWithinM`. It does not go to others: only groups without guns do.

## Transports

A component with `Seats` (a bench of 5) gives its vehicle room for soldiers. The game data have an armoured troop carrier with a 30 mm gun and a troop truck, 10 seats each, in
groups of two. `GroundTransports` says who rides in what, `ClashState.Mount`, `Ride` and `BailOut` what comes of it, and the numbers are in `Clash.Transport`.

- **A group rides whole**, in one group of vehicles. The largest group takes a seat first, in the first transport with room for all of it. A group with a vehicle or gun in it never rides.
- **They sit in it from the start** when their army attacks or has orders to leave, and the transport is within `MountWithinM` (1000 m) and no enemy within `DismountFromEnemyM`. Defenders
  stay in their trenches. Nobody gets in again in the same clash.
- **Riding**, they are not on the map: nobody sees them, shoots at them or is shot at by them. Only what happens to their vehicles counts. The transport takes over their task and way, goes at
  its own speed and does not wait for those on foot.
- **They get out** when a known enemy is within `DismountFromEnemyM` (900 m) or bars the way, in cover of `DismountInCover` with one within `CoverFromEnemyM` (1500 m), `DismountFromObjectiveM` (600 m) from the
  objective, when the transport is damaged or its suppression reaches `DismountAtSuppression` (25), or when it cannot go on or gives way. The transport stops for that beat, and they
  stand `DismountGapM` (30 m) beside it. On the way home they stay in it.
- **Then** a transport with a gun stays `SupportBehindM` (150 m) behind those it brought and fires over them. One without goes back until it is `PullBackM` (1500 m) from the objective and from every enemy
  it knows of.
- **A vehicle knocked out with people in it** costs each of them a chance of `LossChance` (30 %) to be out as well and `HurtChance` (20 %) to be wounded; when it blows up, `BlownUpLossChance` (80 %) to be out. The whole group
  gets out there, with `BailOutMorale` (10) less morale on top of that for its losses, and `BailOutSuppression` (40) more suppression. The hits on them follow their `GroupBailedOut` event. They cannot be
  fired again in 3D: the shot was at the vehicle.

A clash without transports has the same chances as before there were any.

## Shells and machine guns

A gun has the round it is made for and others it `AlsoFires`. An ammunition component says which round it holds. A design can have several
guns; one marked `Secondary` can be lost without the vehicle counting as disarmed. In each beat, each kind of gun of a group picks its
target and the round that is worth most against it, of those it has left. Rounds are counted by kind, and trucks bring what is short.

The tank carries, for its 75 mm gun, 30 sabot, 15 high-explosive and 15 fragmentation shells, and 1200 rounds for a machine gun beside it:

| Round | For | What it does |
|---|---|---|
| Sabot | vehicles | Disables a tank with 29 % of hits from ahead and 57 % from the side, close by |
| High explosive | people dug in | Burst: 0.006 fragment hits per m² shown; 60 % of that at level 2. Suppresses most |
| Fragmentation | people in the open | Burst: 0.01 hits per m²; 20 % at level 2 |
| Machine gun | people to 900 m | Mostly suppression |

Solid armour-piercing shot is still there: the anti-tank gun fires only that, and a tank with `shell-rack-75mm` can too.

A `Burst` hits each member of the target group by chance, and each hit draws from the duel table of its fragment (`shell-fragment`). The
shell itself is a solid body to the damage engine: its charge does nothing to armour it hits directly.

Nine tanks on four rifle sections for half an hour: with solid shot 0.08 people out in the open and 0.02 dug in; now 0.84 and 0.33.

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

A group that gives up goes back the way it came, but skips the points of its way that lie further from its own edge than it is itself. So no
group ever retreats towards the enemy's edge, not even one that had marched round behind the enemy (`RetreatTests`).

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
| C1 flanking | objective taken at least 1.5 times as often as from in front | 52.0 % against 3.5 % |
| C2 pinning | without suppression that advantage at least halves | 3.0 % against 0 % |
| C3 losses | under 15 % out in the median even fight | 14.0 % |
| C4 digging | level 2 cuts losses from in front by a third, none from behind | four fifths in the first hour; from behind the same |
| C5 time | 120 groups in under 50 ms | 29 ms |

These are first values, set by trying them out. What was learnt on the way:

- **Compare on more than 200 seeds when tuning.** One set of slice 2's values passed C2 on seeds 1 to 200 and failed it on 800 others.
- **With morale, an attack without suppression hardly ever succeeds.** The defenders are never pinned, so they never run. C2 therefore
  compares how many attacks more succeed, and how many times as often only when at least 5 % of the frontal ones do.
- **A frontal attack needs numbers.** At even odds, over 2 km of open ground, shells and machine guns stop nearly all of them (with
  morale but only solid shot 17 % succeeded). At two to one 97 % succeed.
- **A sabot that beats the front as easily as the side ends flanking.** At 1100 m/s it did, and C1's flanking fell to a third.
- **C3 is close to its limit.** A change that makes fire deadlier will probably break it.
- **C4 is about fire from in front.** Two lines 800 m wide and 400 m apart fire aslant at each other, past the edge of the dug-in arc, and
  digging in then helps little. The test uses lines within each other's arc, and no trucks, which leave their holes to bring ammunition.

## Known limits

- With Simple's coarse tables flanking brings nothing (50 % against 51 %): they hardly tell a tank's front from its side.
- Sections have only rifles, and anti-tank guns only solid shot. There is no mortar, but a gun with `Indirect` for soldiers would be one.
- The howitzer's shell does nothing to a tank from in front, so a battery that tanks overrun does not fire at them.
- Nobody shells the enemy's artillery for having fired. It is shelled once somebody sees it.
- Artillery leaves no craters.
- Soldiers do not shoot out of a transport, and do not get into one again when the fight has moved on.
- Smoke stays where it is: there is no wind.
- A group walks straight at its goal and stops at water or lava. There is no way round.
- Fuel is counted by the day, not by the distance driven.
- The test site's ground rises to the east by about 13 m, which helps Blue a little in even fights.
- The shape of the flank march (how far past the objective, how far apart) is in the code of `ClashState.Plan`, not in the data.
