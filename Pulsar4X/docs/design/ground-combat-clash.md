# Ground combat: one clash

A clash is one window of a ground battle: 48 beats of 5 minutes, so 4 hours. `ClashRunner.Run` fights one and gives a report. What goes on
round it, from day to day and in the running game, is in [battles, armies and strikes from orbit](ground-combat-battle.md).

Code: `GameEngine/GroundCombat/`. Numbers: `Clash` in the `GroundCombatRules` of `GameData/basemod/groundCombat.json`, and the gun values
on the components there. What a hit does comes from the [duel tables](ground-combat-tables.md). Tests: `Pulsar4X.Tests/GroundCombat/`.

## The pieces

| Type | What it is |
|---|---|
| `BattleTerrain` | 6 x 4 km in cells of 50 m: height, kind of ground, regolith depth, cover, roads and crossings |
| `GroundGroup` (mod data) | What moves: a rifle section of 10, a tank squad of 3, a gun, a column of 4 trucks, or a mix such as a scout tank with two heavy ones |
| `GroupState` | A group before and after a clash: members and their conditions, place, suppression, morale and mood, digging, ammunition |
| `ClashSetup` | The seed, the clash's number in the battle, terrain, air density, objective and two sides |
| `ClashReport` | Both sides at the start and end, and every event between. The events applied to the start give the end |
| `ClashLog` | The report as text |

### The ground of a battle

`BattleTerrainMaker` makes it from the body's seed and the place, in hundredths of a degree (about 1 km on Earth), and from nothing else. Whoever fights there again
finds the same ground, whatever the date; wrecks and trenches of the battle before are not on it. The fighting has a seed of its own, with the time in it.
The cells are kept, not the seed, so a later change of the generator does not alter a battle under way. Numbers: `Clash.Terrain`.

The body's surface has nothing smaller than some 100 km. It says what climate the site has, the broad height and the depth of the regolith. In this order come:

- **Hills**: rolling, ridges, mesas or dunes, higher where there are more tectonics and less gravity. Craters where there is hardly any air.
- **The objective**, a hill or ridge near the middle, with open ground round it.
- **Water**: a river, a lake, both or neither (`WaterChance`, by how wet the body is). Frozen in the cold, and then in nobody's way; lava on a volcanic world. A site at sea
  is taken as a shore with water on it.
- **Zones of ground** by height, slope and water, a share of the map each: rock high up, sand low down, and so on by climate. Then woods and rocks.
- **Roads**: one from the west edge over the objective to the east edge, and often one from the north or the south (`CrossroadsChance`). They go round steep ground, and get a
  bridge where they cross water. They hang on the place, not on where the armies come from.
- **Fords**, 2 or 3 on each river. Where lava flows they are crusts of rock.
- **A check** that all open ground hangs together: what is cut off gets a crossing, or is flooded when it is small.

`BattleTerrain.Ways` has the roads, bridges and fords by cell. A battle saved before there were any has none.

`BattleTerrain.WaterDepthM` has the depth of the water by cell (`FordDepthM`, `RiverDepthM`, `LakeDepthM`, `LakeBedSlope`): 0.4 to 0.9 m in a ford, 2 to 5 m in a river, deepest in the middle, and
3 to 18 m in a lake or the sea, deeper away from the shore. Lava, ice and the water of an older save have 0. The depths have a random stream of their own, so the rest of a map is as it was before there were any.

## A beat

1. **Arrivals and strikes.** Groups enter in their beat. `ClashSetup.Strikes` is asked for landings, and told where each side's spotters
   call for one, first on what a [forward observer](#artillery-and-forward-observers) sees. A landing suppresses who is near, kills people
   and stops vehicles close by, friend and enemy alike. Digging in helps, and after the first one those in the open spread out.
2. **Actions.** Hold, advance, flank, dig in, withdraw or resupply, from the side's plan: `Hold`, `Frontal` or `PinAndFlank`. Defenders
   nearest a flank march turn on it, unless they are suppressed. Then those under fire who need it hide in [smoke of their own](#who-lays-smoke-and-when).
3. **Spotting.** By range, size, optics, cover, smoke, movement and firing, along a line of sight over the terrain. See [below](#spotting).
4. **Movement.** All at once, a cell's length at a time, as fast as [the ground](#going-over-the-ground) lets them.
5. **Fire.** Each gun type of a group takes one target. Rounds become hits by spread, range, posture, cover and digging. Each hit draws
   from the duel table for the side it met and its speed there. Artillery lobs its shells at what others see instead.
6. **Suppression, then morale.** Every round adds suppression, hit or miss. Suppressed at 35: half speed and half fire. Pinned at 70: no
   movement and a quarter of the fire. It falls by 10 in a beat without incoming fire. Then morale, below.

Digging in goes from level 0 to 3 while a group holds still, helps only in the 90° arc in front, and is lost by moving or turning.

### Steps of a beat

While the sides are in contact, everybody fights each beat in `Clash.Steps.PerBeat` (5) steps, so of a minute each; otherwise a beat is one step of 5 minutes. A step goes through all of the
list above, so that groups turn, hide, stop and shoot back within the beat. Tests: `ClashStepTests`.

- **Contact** is a shot or a hit, by whatever weapon, or a spotted enemy within `WithinM` (2000 m) of a group of the other side that is in the fight. It is looked at when a beat begins and lasts
  `HoldBeats` (2) beats longer, so that it does not go on and off.
- **The beat stays the frame.** 48 of them are a clash; reinforcements, strikes, orders to observers, reports, playback and log go by them. `ClashReport.SteppedBeats` says how many were
  fought in steps. In such a beat a group can have several `GroupMoved`; its shots with one round at one target from the same side are one `GroupFired`.
- **All values in the data are per beat**, and mean the same with any number of steps:

| What | In a step |
|---|---|
| Movement, digging, lying at the beach, what suppression, neighbours, trenches and steadiness do to morale | its share of the beat |
| Rounds | its share, and what is left of a round is carried on. Each weapon begins the beat with a random part of one, so a gun with one round a beat fires exactly one |
| The chance to be spotted | 1 - (1 - chance)^share |
| Smoke | keeps `KeptPerBeat`^share. A burning vehicle adds as much as makes the same in the end |
| Losses, and fire from the side and from behind | the cost of all in the beat so far, less what was paid already. So the shock is that of the beat |
| Beats without fire (suppression falls, morale rises, rallying) | the time beyond the first quiet beat, so that single shots now and then hold a group down as long as before |
| How far a target got away from shells | the way it really went in those seconds, up to a beat back |
| Smoke of batteries, supplies and fuel handed over | once a beat for each, or up to the limit for a beat |
| Strikes, calls for them, aircraft | in the first step |
| Whether the objective is taken | in the last step |
| Every other beat, attackers near an enemy wait | by the beat, and only those without the [contact drill](#contact-drill) |

- **Suppression** counts `SuppressionShare` (0.6) in steps. In a whole beat it only tells on the next one; in steps it tells after a minute, and at full strength an attack at two to one, which
  should succeed, was pinned down in 41 % of the cases instead of 5 %.
- **Fewer are hit in one clash**, by about a quarter: a tank that is knocked out in the first minute does not fire for the rest of the beat, nor draw fire that others are then spared. A battle
  lasts longer for it (5.7 clashes instead of 5.0) and costs as much in all.
- Data without `Steps`, such as saves from before there were any, fight whole beats exactly as before. So does `PerBeat` 1.
- Fighting inside buildings has a clock of its own (`Interior`), which this does not touch.

## Spotting

A group is seen with a chance of 1 minus its distance over a range. That range is `SpotRangeM` (1200 m) times:

- **its visibility.** A soldier is 1. A vehicle is its area, front and side averaged, over `SpotAreaM2`, to the power `SpotAreaPower`, times the
  `SpottedShare` of its components: less than 1 for a low hull, more for a tall one. So the anti-tank gun is at 1.5, the light scout tank
  1.8, the tank 2.5, the truck 2.7 and the heavy tank 2.9.
- **the sight of who looks.** Plain eyes are 1. Field glasses give 1.3, a commander's periscope 1.25, scout optics 1.7, a forward observer
  kit 1.4 and a fire-direction suite 1.5 (`SpotsShare`). The best one counts. On a vehicle they are [for its commander](#aim-and-sights).
- 0.5 for standing still, 2.5 for having fired within the last beat (`FiringSpotShare`; 1.6 with a [suppressor](#given-away-by-fire)), and less in cover;
- what [smoke](#smoke-and-sight) on the way leaves of it.

A group is as visible as the most visible of its members still in the fight, and sees as well as the one that sees best.
A vehicle on the move may look only ahead, by [how many crew it has](#crew).

### Given away by fire

A group that fires aimed shots may be spotted at once by those it fires at, without waiting for the next look (`Clash.FireReveal`, `GroundFireReveal`, `ClashState.GiveAway`). The chance for a beat at
the full rate of fire is

    min(MostChance, Chance x (mm / ReferenceMm)^ChancePower) x exp(-distance / (FallsOffM x (mm / ReferenceMm)^FallsOffPower)) x FireSeenShare

| Chance in a beat, % (in brackets: in one minute of it) | 100 m | 300 m | 600 m | 1000 m | 2000 m |
|---|---|---|---|---|---|
| Rifle, 5.56 mm | 36 (9) | 28 (6) | 19 (4) | 12 (2) | 3 (1) |
| The same with a suppressor | 14 (3) | 11 (2) | 8 (2) | 5 (1) | 1 (0) |
| Machine gun, 7.62 mm | 40 (10) | 32 (8) | 23 (5) | 15 (3) | 5 (1) |
| 20 mm | 56 (15) | 49 (13) | 40 (10) | 31 (7) | 16 (3) |
| Tank gun, 75 mm | 86 (33) | 80 (28) | 73 (23) | 63 (18) | 45 (11) |
| Tank gun, 105 mm | 92 (40) | 87 (34) | 80 (27) | 71 (22) | 53 (14) |
| Laser rifle, 100 kJ | 32 (7) | 24 (5) | 15 (3) | 8 (2) | 2 (0) |
| Laser cannon, 12 MJ | 56 (15) | 49 (13) | 40 (10) | 31 (7) | 16 (3) |
| Railgun, 60 mm | 80 (28) | 74 (24) | 66 (20) | 57 (15) | 39 (9) |

- **One roll for each group and beat.** The rounds fired add up against that roll, so it does not matter how many volleys or [steps](#steps-of-a-beat) they come in: 600 ambushes with an anti-tank gun gave
  62 % in one step (63 % by the rule) and 61 % in five (60 %). Who fires at half the rate gives itself away less. Of several kinds of gun the one that shows most counts, and how many guns the group has does not.
- **Those fired at must be able to see it**: they look that way, no hill is between, and smoke lets some of it through. The cover of the shooter does not count. The whole side then knows of it, and it
  stays spotted by the usual rule, as long as somebody sees it.
- **Lobbed shells give nobody away**, nor does what aircraft and fights inside do.
- **The usual look goes on as before**, with its 2.5 for having fired: the roll is for the moment of the shot, the look for the search after it.
- **What counts as calibre:** the bore; for a railgun the distance between its rails; for a missile its diameter. A laser has no bang and next to no flash: 4 mm at 100 kJ, more by the cube root of its energy (`LaserMm`, `LaserKJ`).
- **A suppressor** (`FireSeenShare` 0.4) leaves two fifths of the chance, and of what firing adds to the next look: 1.6 instead of 2.5. [What it costs](ground-kit-templates.md#small-arms).
- Data without `FireReveal` fight as before. Old saves get it when they are loaded.

What it does, 30 December 2026, the same build without and with the rule (200 seeds each; 100 even battles). "Unseen" is how long the groups of the attacker and the defender, added up, fire in beats that begin and end without
the other side seeing them:

| | Without | With | With, and all rifles suppressed |
|---|---|---|---|
| Frontal: objective taken; out of action | 0.0 %; 11.2 and 1.6 | 1.0 %; 10.9 and 1.7 | 1.0 %; 11.9 and 1.8 |
| Its first defender spotted; unseen | 7.6 min; 100 and 198 min | 6.3 min; 86 and 157 min | 6.3 min; 104 and 223 min |
| Pin and flank: objective taken; out of action | 37.0 %; 9.5 and 6.3 | 32.5 %; 9.7 and 6.0 | 37.0 %; 9.4 and 6.5 |
| Its first defender spotted; unseen | 13.2 min; 58 and 150 min | 12.3 min; 43 and 115 min | 12.3 min; 51 and 178 min |
| Two armies that meet: out of action | 10.7 and 11.4 | 10.6 and 11.3 | 10.8 and 11.6 |
| First Red group spotted; unseen | 40.8 min; 78 and 75 min | 40.8 min; 59 and 59 min | 40.8 min; 67 and 66 min |
| Firing lasts, in the three | 233, 226, 161 min | 232, 226, 163 min | 234, 226, 165 min |
| Even battles: clashes, won by Red and Blue, out in all | 3.57, 54 and 43, 34.8 | 3.51, 54 and 45, 34.1 | 3.45, 58 and 40, 34.7 |

On 800 other seeds pin and flank takes the objective in 30.9 % instead of 33.9 %, and C2 is 13.6 points against at most 15.1 (without: 14.6 against 16.4). On seeds 1 to 200 alone C2 is over its limit,
17.5 against 15.8, so C1 and C2 now go by 1000 seeds. (C2 has [another limit](#flanking-and-suppression) since 31 December 2026.)

A landing that was sunk by tanks it never saw (a save of Jon's, 200 re-rolls):

| | Without | With |
|---|---|---|
| Some of the guard ever spotted | 181 | 200 |
| In or before the beat of the first hit | 95 | 199 |
| Groups of the guard spotted; the first after | 4.0; 5.0 min | 5.5; 3.4 min |
| The landing side fires back | 67 | 67 |
| The landing fails; lost of 67 | 200; 65.2 | 200; 65.2 |

## Aim and sights

A round hits by the spread of its gun and by how far wrong the shooter is about where the target is (`ClashState.HitChance`). About people that error is `PersonPlaceErrorM` (5 m) from
`PersonPlaceErrorFullAtM` (1000 m) on. Nearer it shrinks evenly with the distance, down to `PersonPlaceErrorLeastM` (3.5 m, so from 700 m in). About vehicles it is 0.5 m at any distance.
The bursts of shells do not depend on it. Lower least errors were tried: with 2.5 m the median of test C3 is 20 % out and C2 fails as well.

Vehicles and vessels have two kinds of optics:

- **For the gunner: `gun-sight`**, on the gun mount. It halves the error (`PlaceErrorShare` 0.5) for all guns of the vehicle, about people and vehicles, but only from a halt. Of a gun's own
  share and that of the sight the better one counts. It does nothing for spotting. Without one a vehicle aims as with plain sights.
- **For the commander: periscope and scout optics.** They do nothing for aiming. A [commander](#crew) gets all of them, and 15 % on top. Without one, or once the commander is lost, they do half of
  what they add to plain eyes (`OpticsShareWithoutCommander`). A commander without optics has plain eyes and the 15 %.

Per round at riflemen who lie still in the open, 200 clashes each (three vehicles with a 20 mm gun each; armour-piercing and fragmentation), 30 December 2026:

| | Before | Now | Now, with a gunner's sight |
|---|---|---|---|
| Rifle, 30 m | 0.116 % | 0.247 % | |
| Rifle, 300 m | 0.069 % | 0.096 % | |
| 20 mm vehicle gun, 300 m | 0.195 % | 0.291 % | 0.775 % |
| 20 mm vehicle gun, 1600 m | 0.163 % | 0.163 % | 0.215 % |

Checked by `GroundAimTests`.

## Crew

There is one crew component, and a design has one entry of it for each person. They take the jobs by themselves, in a fixed order
(`GroundCrewWork`): driver, gunner, loader if the main gun needs one, commander. More than that are spare. A gun without an engine has no driver, so
it is one step further with the same people. Soldiers and aircraft have no crew jobs and fight as before.

| Crew, with an engine | Without an engine | Main gun loaded by hand | Main gun that loads itself, or none |
|---|---|---|---|
| 1 | - | drives or shoots: no fire in a beat in which it moves, slow fire from a halt; sees 100° ahead on the move | the same, at full rate from a halt |
| 2 | 1 | fires on the move; the gunner loads, so slow fire; sees 200° ahead on the move | fires on the move at full rate; sees 200° ahead on the move |
| 3 | 2 | a loader: full rate; sees 200° ahead on the move | a commander: sees all round, 15 % further |
| 4 | 3 | loader and commander: full rate, sees all round, 15 % further | as with one less |

- **Field of view.** The arc lies about the way the group faces, half of it to each side, and counts only for a group that moved in the last movement
  step (spotting comes before movement in a beat). From a halt every crew sees all round. An enemy outside the arcs of everybody who could see it is lost from sight,
  as behind a crest. A forward observer on the move directs fire only at what is in the arc. In a mixed group each member has its own arc.
- **The loader.** Without one a gun with `Loading` 0 keeps its full rate up to 40 mm, 78 % at 75 mm, 60 % at 105 mm and 30 % from 154 mm on:
  a straight line from `LightGunMm` through `BigGunFireShare` at `BigGunMm`, never under `LeastFireShare`. `Loading` 1 and 2 are the
  autoloader. It is about each gun by itself, so a coaxial machine gun keeps its rate.
- **Losses.** `CrewHurt` says that somebody is wounded and not how many, so it takes one person away, and the vehicle goes down one step: the commander's job is
  lost first, then the loader's, then the gunner's. A second wound puts the vehicle out, as before. A wounded lone operator goes on alone; when that one is
  lost the vehicle is out, as before.
- **The designer** has the line *Crew jobs* under *Crew*, and names the seats in the cutaway and in the list of parts.

The numbers are in `Battle.Crew` of `groundCombat.json` (`GroundCrewRulesBlueprint`). Checked by `GroundCrewWorkTests`.

Defaults that were chosen, 29 December 2026:

1. A lone driver sees 100° ahead on the move, 50° to each side.
2. A crew without a commander sees 200° ahead on the move, and nothing behind that, instead of less far behind.
3. The commander's bonus is 15 % of spotting range, from a halt as well.
4. The loader's curve is the one above. By hand up to 40 mm needs no loader, so there the third of the crew is the commander.
5. A gun without a `Loading` value (launchers, lasers, aircraft guns, old data) needs no loader. Guns designed in older games have kept theirs.
6. A save from before this gets the numbers of the class, which are those of the mod data.
7. A wound takes away the last job on the list, whoever was hit.
8. What fire on the move costs stays on top, for every crew: by the share that moves in [dashes](#dashes), otherwise half (`MovingFireShare`).
9. Vessels and hovercraft go by the same steps as other vehicles. Aircraft do not.
10. The arcs are about enemies on the ground. An anti-aircraft vehicle sees aircraft all round, but a lone operator fires at none on the move, and the loader counts.
11. Seats have their jobs in the order of the crew's numbers. In a land vehicle with a [gun mount](#gun-mounts) the driver is the first who is not on the mount.
    In a design from before there were mounts, whose crew the player had moved, it is the lowest one, then the one furthest in front.
12. A vehicle without a gun has a lookout in place of the gunner.
13. No stock design was changed: each fires on the move, and has a loader if its main gun needs one.

Later, not built: an autoloader as a component of its own, and wounds that count how many are hurt or who.

### Gun mounts

The guns of a land vehicle fire only within the arc of their [mount](ground-combat-tables.md#hulls), half of it to each side of the way the group faces
(`ClashState.ArcOf`). Soldiers, vessels and what has no mount have `Clash.FireArcDeg`, 180°, as before. There are no rotation speeds.

- **Turning the hull.** A group of vehicles that stands still and has no enemy in its arc turns to the nearest one it sees and can hurt (`TurnToFire`), after spotting
  and before firing. Dug in it turns only within `DugInArcDeg` of the way its position faces, and the position goes on facing that way.
- **On the move** the guns also fire no further round than the [crew](#crew) looks. In [dashes](#dashes) those who have halted turn to any enemy, so their share of the fire goes outside the arc too.
- **With soldiers in the group** a halted vehicle has at least `FireArcDeg`: the group does not turn for it.
- **Artillery** that lobs is not held back by the arc, and turns to where it fired in the next step. Fire at aircraft goes all round.

Checked by `GunMountClashTests`.

## Going over the ground

Running gear says what kind it is (`Mobility` on the component): `Wheels`, `HalfTrack`, `Tracks`, `Legs` or `Hover`, and `Burrower` for [sandworms](#sandworms). Soldiers go on `Feet`, and so does a gun or
vehicle without running gear. `Boat` is for [vessels](#on-water). In the game data tanks and troop carriers have tracks, and trucks and guns have wheels.
`Clash.Mobility` has the share of its full speed that each keeps, by kind of ground (`GroundGoing.Share`):

| Ground | Feet | Wheels | HalfTrack | Tracks | Legs | Hover |
|---|---|---|---|---|---|---|
| Road, bridge | 1 | 1.3 | 1.15 | 1 | 0.9 | 1.2 |
| Lowland | 1 | 1 | 1 | 1 | 1 | 1.1 |
| Regolith | 0.9 | 0.7 | 0.85 | 0.95 | 0.9 | 1 |
| Sand | 0.8 | 0.45 | 0.7 | 0.85 | 0.8 | 1 |
| Rock | 0.85 | 0.5 | 0.7 | 0.85 | 1 | 0.6 |
| Ice, sea ice | 0.7 | 0.5 | 0.65 | 0.8 | 0.75 | 0.9 |
| Woods | 0.8 | 0.4 | 0.6 | 0.7 | 0.85 | 0.3 |
| `ClimbSlowdown` | 3.5 | 7 | 5 | 4 | 2 | 6 |

- **Woods** are any cell with cover of `WoodsAtCover` (30 %) or more. They slow down, and never make the ground under them faster.
- **Soft ground** slows a vehicle that presses hard on it, and one with wide tracks less ([ground pressure](ground-kit-templates.md#parts-adjusted-on-the-unit)).
- **A lost track** of a vehicle that has [several sets](ground-kit-templates.md#parts-adjusted-on-the-unit) slows its group to three quarters of its pace (`TrackOut`).
- **A wrecked harvester head** (`HarvesterOut`) changes nothing in a fight. The vehicle [harvests nothing](ground-kit-templates.md#parts-adjusted-on-the-unit) until mechanics have put it right. A wrecked spice processor (`ProcessorOut`) leaves half the yield.
- **Roads and bridges** are hard, whatever is under them, and no slower than the ground beside them. A ford is `FordSpeed` (0.4) for all.
- **Uphill** the speed is divided by 1 plus `ClimbSlowdown` times the slope. Downhill is as level.
- **A group goes at the pace of the member that is slowest on that very ground.** A truck is as fast as a tank on a plain and holds it back on sand. A vehicle whose
  running gear is lost keeps its kind and slows the group down as before.
- **Round water** a group finds its way over bridges and fords (`GroundPaths`), by the time it takes. It does so only when it cannot go straight; it does not look for a road otherwise.
- **Sea, lava and cloud** nobody on land crosses but by a bridge or ford (for the sea see [on water](#on-water)): `Clash.GroundSpeed` 0. The other values there, and `Clash.ClimbSlowdown`, are for running gear that does not say its
  kind and for data without the table, such as saves from before there was one.

The [march on the map](ground-combat-battle.md#the-ground-on-the-march) goes by the same table, but knows no woods.

### Sandworms

A component with `Mobility` `Burrower` goes under the sand (`ClashState`, in `ClashStateBurrow.cs`). Its rules are in `Clash.Burrow`:

| Value | Default | What it is |
|---|---|---|
| `Grounds`, `LeastDepthM`, `LeastCells` | Sand, 1 m, 40 cells | Where it can go: loose ground that deep, in a patch that large. Not under a road, ford or bridge |
| `SurfacePace` | 0.1 | The share of its pace on a field without such sand |
| `HearsM`, `StillHeardShare` | 6000 m, 0.6 | How far off it hears somebody on the move or firing, and the share of that for those who stand still |
| `ReachM` | 60 m | How far from the sand, and from where it is, it gets somebody |
| `UpMinutes`, `BetweenMinutes` | 3, 12 | How long it lies on the sand after an attack, and the least time between two |
| `TakesChance` | 0.85 | The chance that its mouth gets the one that it came up under |
| `CrushShare` | 0.25 | Of those where its body comes down, the share crushed |
| `SuppressionM`, `Suppression` | 200 m, 50 | How far an attack frightens, and how much |
| `MostMeals` | 4 | After so many attacks that fed it, it leaves |
| `DustM`, `DustSeenM` | 12 m, 4000 m | How high its dust stands, and from how far that is seen |
| `RefugeM` | 400 m | How far those who see its dust run for rock |

- **Under the sand** nobody spots it, aims at it or hits it, blasts included, and it is in nobody's way. It begins there, and goes round all other ground. On a field without sand it lies in the open and crawls.
- **It hunts** whoever it hears best of those it can get at, and comes up under them (`GroupSurfaced`). Of those at the place its mouth (`EngulfM`) takes some and its body crushes others (`GroupEngulfed`, and a
  `MemberHit` for each). No trench helps. All those who fire in that step still do.
- **On top** it is seen by all and can be fired at, until it dives (`GroupDived`). Once its rings are broken (`MobilityOut`) it cannot dive.
- **Wormsign.** An enemy who sees the ground over a moving worm sees its dust (`WormsignSeen`). That is no target. Those within its reach run for the nearest ground out of it (`SeekRock`), and go on until they are there.
- **It never** surrenders, takes an objective or leaves a wreck. It leaves the field when it has fed or its morale is broken.
- **In the report** a `GroupMoved` of a worm has its `Way` with every turn, since it goes some 2 km in a beat.

The stock worm (`sandworm`) is 210 m long, 22 m thick and weighs some 50,000 t. Its parts are a maw, 12 rings with a joint between each two (running gear), 5 nerve knots (`Nerve`, which count as crew) and a furnace, under 500 mm of
chitin. Rifles, machine guns and 30 mm shot do nothing. A 105 mm sabot shot from the side hurts it with about 10 % of its hits, a guided missile with 20 %, and one from above with a third. It takes two such wounds to kill it, so no single hit does. The
hull is straight in the damage engine: it bends only in the playback. A blast under `LeastBlastKg` does nothing to it.

The playback shows a moving ridge and dust while it is under, and the worm itself from `GroundBreachView.From` to `To` (`GroundScene3D.Sandworm.cs`). Its rings lie along the way that it came (`GroundClashPlayer.WormLies`).

### Dashes

A group on land crosses the ground by fire and movement: part of it goes in short dashes with pauses between, and the rest halt and cover. It is worked out by shares, not for each member, and
says nothing of what other groups do. Numbers: `Clash.Dash`. Code: `ClashState.DashOf`. Tests: `ClashDashTests`.

On average it gets on by **speed of a dash x share that has its turn x part of that turn in which it runs**:

| | When | Share | Soldiers run | Vehicles run |
|---|---|---|---|---|
| `Unlikely` | none of the below, and all who leave, flank unseen or drive for supplies | 1 | 26.7 % | 19.2 % |
| `Possible` | it is spotted, knows of an enemy within `PossibleWithinM` (1500 m), or attacks and is so near to the objective | 0.5 | 53.3 % | 38.4 % |
| `UnderFire` | it was shot at within the last beat | 0.33 | 80 % | 58 % |

- **A dash** is 3 m/s for soldiers. A vehicle with 12.5 kW a tonne does 30 km/h. More power adds by its square root, up to 30 kW a tonne (46 km/h), and below 10 kW a tonne the speed falls in proportion (5 kW: 13 km/h).
  Running gear, ground, slope and power armour count as for any speed; suppression and members that cannot move make the pauses longer.
- **The pauses are set so that an advance is as fast as before**: 0.8 m/s for soldiers and 1.6 m/s for a vehicle of usual power, in each of the three. A stronger vehicle now does advance faster.
  The [contact drill](#contact-drill) then shortens or lengthens the pauses by the threat.
- **Withdrawing, a flank unseen and supply runs** keep the paces [below](#faster-away-from-the-enemy). Everybody moves then, and vehicles run some 65 to 86 % of the time.
- **Being hit.** At any moment as many are in a dash as it takes for the way that the group really went, so 19 % of the vehicles in an advance and 65 % in a withdrawal. Someone who runs stands up
  (`DashingPersonExposure` 1), and the others kneel in what cover there is (`CoveringPersonExposure` 0.45), which is together about the 0.6 of before. Shooters guess where a target in a dash will be, and are
  wrong by `LeadErrorShare` (0.2) of the way it goes while the round flies: for a tank gun at 1000 m some 1 m. Lasers and guided missiles are not.
- **Fire.** Those who cover fire in full and aim as from a halt. Those whose turn it is fire a quarter (`MovingFireShare` 0.25), aimed as on the move. So a group fires 62 % of its rounds while contact is possible, and
  75 % under fire, instead of half of them. While some halt, the group looks all round, and a driver who is alone in the vehicle fires when it is their turn to cover.
- **One that is alone** takes turns with itself: in half of the [steps](#steps-of-a-beat) it goes twice as far, and in the others it halts and fires. A beat without steps has the average of both.
- **Mixed groups** go at the pace of the slowest, and each kind runs as much of the time as its own dash needs for that. As before, a group with soldiers in it does not hurry.
- **Pushed guns, vessels and whatever is on water** move as they did, and so does a group with one of them in it.
- Data without `Dash`, such as saves from before there was one, fight exactly as before.

Turns between groups, and soldiers who shelter behind their vehicles, are not in the game.

### Contact drill

What a group does when it meets the enemy: it stops and tries to win the firefight, then assaults or breaks off, and reorganises afterwards. Numbers: `Clash.Drill`. Code: `ClashStateDrill.cs`. Tests: `ClashDrillTests`.

It is for groups that fight on foot or from vehicles, on land. Trucks, artillery, forward observers, anti-aircraft guns, vessels, aircraft, whoever is afloat, transports whose soldiers are in them or
before them, and fighting inside buildings have no part in it. Each group decides for itself, by what everybody was at the start of the [step](#steps-of-a-beat).

| Phase | Begins when | What it does | Ends |
|---|---|---|---|
| Firefight | it fired at somebody in the last step | Attackers halt. For the first `FirefightMinutes` (3) it fires `FirefightFireShare` (1.5) times as fast, for as many rounds | after 3 minutes at the least, and for attackers `MostFirefightMinutes` (6) at the most, unless they are suppressed |
| Assault | attackers only: see below | on to the objective in dashes, firing | when it is suppressed after `LeastAssaultMinutes` (10): back to the firefight |
| Breaking off | attackers only: see below | goes back up to `BreakOffM` (400 m) towards where it came from | there, or after 6 minutes |
| Reorganising | it neither fired nor was fired at for `ContactLostMinutes` (5), or it got away | half its fire (`ReorganiseFireShare`) and half its pace (`ReorganisePace`) for `ReorganiseMinutes` (5) | then, or when a new firefight begins |

- **It assaults** when it is not suppressed itself and one of these holds, by its *odds* - what it can do to the enemy it can hurt most, over what all who see it can do to it:
  the enemy it fires at is suppressed or runs, and its odds are at least `SuppressedEnemyOdds` (0.5); its odds are `AssaultOdds` (1.5) or better; or it has fired for 6 minutes. So nobody lies there for ever.
- **It breaks off** when its odds are `LosingOdds` (0.25) or worse and it is hurt: shaken, `LosingLossShare` (20 %) of those who were fit at the contact are out, or it is still suppressed after 6 minutes. It must be able to
  move (not pinned), and the enemy must not stand between it and its way back. It does that `MostBreakOffs` (1) times in a clash; the next time it gives up and leaves, as with broken morale.
- **Defenders hold.** They fire fast on contact, and reorganise when it is over. They neither assault nor break off by this; their morale still decides whether they stay.
- **Groups that pin** halt only while they fire fast, and then go on to the place they fire from.
- **Rapid fire** is for a group that has reorganised since the last time and has more than `ResupplyBelow` of its ammunition. A firefight that is taken up again is at the usual rate.
- **The objective is cleared.** Until their side has it, attackers go on to their very place on it, not only to its edge. Without that two armies stopped either side of a crest and saw nothing of each other.
- **How fast an advance is** now goes by the threat, on top of the [dashes](#dashes): 1.1 times when no contact is likely (`UnlikelyPace`), 1.5 times on an enemy who is suppressed (`SuppressedEnemyPace`), as before when contact is
  possible, and 0.8 times under fire (`UnderFirePace`). For soldiers 0.88, 1.2, 0.8 and 0.64 m/s. Nobody gets faster than his dash allows.
- **The log** has a line when a group halts to fire, assaults, breaks off or reorganises, and why, in place of the line that it holds, advances or withdraws: about one line in 15.
- Data without `Drill`, such as saves from before there was one, fight to the last shot as before.

### Searching and pursuing

For battles [without an objective](ground-combat-battle.md#battle-types) (`ClashSetup.HasObjective` false). Numbers: `Clash.Search`. Code: `ClashState.PlanSearch`, `Quarry`. Tests: `BattleTypeTests`.

- **`Sweep`**: the groups go side by side over the field to its far end and back, `LaneM` (500 m) apart at the most. When they are too few for its width they take it in strips, on later days another one first. They wait for those who are behind. What cannot keep up, such as pushed guns, covers them from where it is.
- **What they know** is only what their side has spotted, and where it last saw somebody until one of them has looked there. A group turns to such a place within `HuntWithinM` (2,000 m), and does not go far ahead of others who go there too. Then the [drill](#contact-drill) goes as for an attack.
- **`Pursue`**: each group goes straight for the edge that the enemy runs to, at `FlankPace` and without waiting, and at anybody whom its side sees. It halts to fire only within `PinFromM` of one who runs, and soldiers stay in their transports until then.

Measured on 6 x 6 km, 12 rifle sections (120 people) that run, 3 seeds, before anybody could [surrender](#surrender): 6 tank squads fire after 10 to 15 minutes, put 16 to 33 people out, and 8 to 10 sections get away. 24 rifle sections never fire, and all get away in 50 to 65 minutes. 4 carriers with 8 sections put 8 to 16 out.

### Faster away from the enemy

`VehicleSpeedMs` (1.6) is the careful pace of an advance, on average ([dashes](#dashes)). `Clash.Haste` says how many times that vehicles with an engine do otherwise. Tests: `GroundHasteTests`.

| What the group does | Times | Tank, 12.7 kW a tonne |
|---|---|---|
| Advances on the enemy, or goes the last leg of a flank march | 1 | 5.8 km/h |
| Withdraws or runs away | `WithdrawPace` 3 | 19.5 km/h |
| Goes round a flank, or is artillery that changes its place, and nobody has spotted it | `FlankPace` 3 | 19.5 km/h |
| Drives to a truck for supplies and back, or is a truck that follows the line or falls back | `SupplyPace` 4 | 26.0 km/h |

- **Power** (`Haste.Power`, `GroundGoing.PowerShare`) multiplies these; an advance has the power of its [dashes](#dashes). 1 is the power for full speed in an advance, about 10 kW a tonne. Half of
  it gives half the speed. Beyond it the speed grows with the square root (`Returns` 0.5), up to `Most` (1.5).
- **Near an enemy** (`WaryWithinM`, 800 m) who is spotted or in line of sight, a group goes on at the pace of an advance for the rest of the step. That is looked at after every
  cell, so nobody can dash past him while he cannot fire. For a group that leaves or fetches supplies only enemies ahead count.
- **Ground, climbs, damage and suppression** count as always, and for these groups where they are by then, as they cross many cells in a beat.
- **Soldiers, pushed guns and vessels** have one pace, and so has a group with one of them in it. On water nothing changes.
- Data without `Haste`, such as saves from before there was one, have 1 for all.

### On water

Code: `GroundFloating` (draft, speed, what is missing) and `GroundGoing`. Tests: `NavalUnitTests`.

| | Goes on | Parts |
|---|---|---|
| Vessel (`Boat`) | water at least as deep as its draft, under bridges too | marine propeller or waterjet |
| Hovercraft (`Hover`) | water of any depth, and land that is not steeper than `HoverMostClimb` (0.2) and has cover of no more than `HoverMostCover` (0.5) | hover skirt with lift fan, and thrust fans |
| Swimmer | land as its wheels or tracks go, and water | those and a swim drive |

A vessel or hovercraft can have a **vehicle deck** (`DeckKg`), which takes vehicles and guns [across the sea](ground-combat-battle.md#across-the-sea). Its draft, its speed on water and what it floats with are those with the deck full.

- **Draft** is weight / (1000 kg/m³ x length x width x fill), with a fill of 0.55 for a vessel and 0.85 for a vehicle, from 0.3 to 6 m. Gravity pulls at the vessel and at the water alike, so it is the same on every world.
  The patrol boat lies 0.8 m deep, the gunboat 1.9 m and the landing ship, with its vehicle deck full, 1.5 m. What is too heavy for its hull cannot be saved as a design.
- **Lava** stops all three.
- **Speed on water** is `VehicleSpeedMs` times the `WaterPace` of the slowest drive, less where the engine is weak for the weight or gives more than the drives take (`ShaftKw`).
- **Vessels form up** on navigable water near the edge of their side. They never take or hold the objective: when it is inland they go to where they reach it with their guns, and fire from there. Without water that is
  deep enough they stand ashore where they are, and the battle goes on without their moving.
- Nobody digs in on water, and soldiers do not get out of a carrier there. What sinks leaves no wreck on the ground.

## Artillery and forward observers

A gun with `Indirect` lobs its shells over hills. A group in which at least half of the armed members have one for a main gun is artillery.
The numbers are on the gun and in `Clash.IndirectFire`.

- **It stays in the rear.** It starts `BehindLineM` (800 m) behind its army's line. In an attack it fires from its own side of the
  objective, never nearer to it than `StandOffM` (1500 m). It neither assaults nor flanks, and digs in where it stands.
- **It shells any enemy its side has spotted**, in sight of it or not, from `MinRangeM` to `RangeM` (600 to 8000 m for the howitzer), and only when it
  has not moved in the [step](#steps-of-a-beat).
- **Each shell comes down by itself**, `ScatterM` (100 m) off in each direction by a normal spread, and does what a strike from orbit with
  its `Burst.BlastKg` does, to friend and enemy alike. It is no duel of round and armour, so such a hit cannot be fired again in 3D. A shell whose
  fragments reach further than its blast kills people that far, but counts by its `DugInShare` against those who are dug in, and stops vehicles
  only by its blast. A gun that has both kinds lobs the one that does most to the target it has picked.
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
target, on the way of its last beat and never further back than that. A target that stood still is hit where it is.

| Target on open lowland, at 3 km | Artillery, with an observer | Without | Strike from orbit, with an observer | Without |
|---|---|---|---|---|
| Infantry, 0.8 m/s | 41 m behind | 82 m | 120 m | 240 m |
| Vehicles, 1.6 m/s | 82 m behind | 163 m | 240 m | 480 m |

Rough ground, climbs and suppression slow a group down, and shorten that. Vehicles that go [faster](#faster-away-from-the-enemy) are missed by that much more.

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

These numbers are from before smoke hid anybody, and have not been taken again. With 200 battles a difference of a few points is chance. The time to target changes little because most shells fall on those who stand still: with 2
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
- smoke shells, and the smoke that units hide themselves with. [Who lays it, and when](#who-lays-smoke-and-when), is below.

A beat keeps 70 % of it. Below 0.01 kg/m³ of air none hangs, so on the Moon lasers are at their best, and nobody can hide in smoke.

A `laser-section` of ten has rifles of 100 kJ a pulse, 12 a beat to 1000 m. One hit is about as good as one of a rifle bullet, on the unarmoured and on rifle plates.

### Smoke and sight

Smoke also hides who is in it or behind it. All that lies on the straight line between two groups counts, and 100 m of it (`SightDepthM`) hide as much as a room full. It works both ways.

- **Thin smoke** shortens the range from which a group is spotted (the curve `SightShare`: 70 % is left at 20, 40 % at 40). A group that is spotted already stays spotted.
- **Thin smoke spoils the aim** of every gun that is aimed straight. In smoke of 100 only `HitShare` (30 %) of the hits would be left, as with `SmokeHitShare` in a room; in less smoke, more.
- **Thick smoke**, from `BlocksSightAt` (60) on, cuts the line of sight. A group that no enemy sees any more is no longer spotted. Nobody aims at it, artillery does not shell it and no forward observer
  directs fire at it, until the smoke thins out or somebody gets round it. The log says "is lost from sight in the smoke".

Lasers lose power in smoke as before, on top of this. A mod whose smoke rules lack these numbers keeps smoke that hides nobody.

### Thermal sights, and smoke that hides heat

This is ready for later technology. The game data have neither yet; a mod needs only two values in its data, and no code:

- **`SmokeSeeThrough`** on an item of equipment, from 0 (the default: eyes, and optics that only magnify) to 1. It is the share of ordinary smoke that a thermal sight sees through. With 0.8, smoke of 50
  is to it as smoke of 10. It counts for spotting, for keeping an enemy in sight, for directing artillery and for the aim. The best item in a group counts.
- **`BlocksThermal`** on a round that makes smoke, be it a shell, a grenade or a discharger's. False (the default) is ordinary smoke, true is multispectral smoke. That one hides from thermal sights as
  well as from eyes.

Each cell keeps the two kinds apart, so both can hang in one place. Together they count as 100 at most. Lasers are weakened by both alike. The playback says how much of the smoke hides from thermal
sights, and the unit designer says what an item or a round does.

### Who lays smoke, and when

**Artillery with smoke shells** (`AlsoFires`) that stood still in the beat lays them

- **before an enemy who could stop an advance.** It covers groups that assault or go round the flank, transports with soldiers too, while they cross ground with less than `OpenCover` (30 %) of cover. The enemy
  has to be spotted and able to hit them with guns that are aimed straight, from where they are or almost. The smoke comes down `ScreenAheadM` (50 m) before that enemy, up to `ScreenShells` (9) shells a beat. Each
  battery takes one enemy, the most dangerous first (`ClashState.PlanScreens`);
- **on groups with lasers**, as before.

It lays none where there is more than `EnoughSmoke` (60) already, and no screen with friends within `Strike.DangerCloseM` of the enemy. Nor does it hide an enemy whom its side outguns: one that loses `OutgunnedAt` (2)
times the share of its group to the side's direct fire that it could take from those who advance. Then the guns want to see it. Otherwise it fires high explosive.

**Smoke of one's own.** Soldiers can carry smoke grenades, and vehicles have smoke dischargers on the outside, where they take no room. The riflemen of the game data have the grenades,
and the tank and the troop carrier have the dischargers. A group uses them where it stands (`ClashState.Hide`) when it is spotted, was shot at in the last beat, and

- is pulling back, in good order or not; the smoke stays between it and the enemy; or
- is pinned or shaken in the open, with nothing dug and less than `OpenCover` of cover; or
- is a transport whose soldiers get out in this beat.

It uses no more than fills the place with smoke, and none where there is more than `EnoughSmoke`. Getting in needs none: soldiers get into transports only at the start of a clash and away from the enemy. Each item holds
one charge (`SelfSmokeCharges`), so a section of ten has enough for two times and three tanks for one and a half. Trucks do not bring new ones in a clash; they come with the ammunition between clashes.

One charge, because of what it does to battles. With the coarse tables, a frontal attack on a dug-in position took it 16 times in 100 with smoke that hides nobody, and 22 times with one charge each. With two
charges it was 45 times: whoever was pinned hid until he could go on. Going round the flank took it about 20 times in all three.

## Mixed groups

A group of several designs moves as fast as its slowest [on that ground](#going-over-the-ground). An enemy aims at one of the designs in it, by what its round is worth against that
one, and the hits fall on members of that design. Fragments fly at everyone. How much suppression counts goes by how many of them are
people. A group with guns and supplies of its own fills its own magazines from them first, and then those of whoever is within
`ResupplyWithinM`. Nobody goes to others with supplies: those who are short [come for them](#supplies-in-a-clash).

## Supplies in a clash

Support vehicles, and other groups without a part in the fight (medics, mechanics, emptied troop trucks), keep out of the fire, and those who are short of ammunition go back to the trucks. The code is
`ClashState.KeepBack` and `PlanTrips` and `SupportTrucks`, the numbers are `Clash.Supply`.

**What a support vehicle is** (`SupportTrucks.IsSupport`). A land vehicle with an engine and with supplies or fuel for others. One with seats or a vehicle deck is a transport and stays with those it carries. One with a gun is
a support vehicle when its load weighs more than its guns and ammunition and is at least `ArmedLoadShare` (15 %) of its weight, and none of the guns fires indirectly; it then fires only to defend itself. A tank with
spare fuel is a tank. It counts as armoured with plates of at least `ArmouredFromMm` (8 mm) in front, at the sides and behind.

**In a fighting group.** A group moves as one, so for each clash its support vehicles are a group of their own, its *support column* (`GroupState.TrucksOf`), and are back in it when the clash is over. The column
rides and enters with its group and takes no place of the 60. The group fights at the speed of its fighters. A battery of artillery keeps its trucks with it, and so does a group with a vessel. Before they part, fighters with less than
`ResupplyBelow` of their fuel fill up from their own tankers.

**Levels.** `GroupState.Formation` says where in the formations of its army a group is ("2.1" is the first formation in the second), to any depth.

| Level | Who | Stays behind |
|---|---|---|
| 0 | the support column of a fighting group | that group, by `BehindGroupM` (300 m) |
| 1 | the lowest formation with such vehicles of its own | the rearmost fighting group of that formation, by `BehindLineM` (600 m) |
| each one after it | the formation that holds that one, and so on up to the army | those of its own formation, by `LevelM` (400 m) more |

A level without vehicles that carry the same (fuel or supplies) does not count. A formation of nothing but support groups supports the one that holds it. Groups that were raised without a formation, and all in armies from
older saves, are straight in the army.

**Refills.** Support vehicles with less than `ResupplyBelow` (40 %) of their load go to the nearest ones of the next level up that have the same, or of the level after that when nobody there has enough to get them over it, fill
up as far as those have it, and return (`RefillsFrom`, `Refill`, the event `GroupRefilled`). They do not leave while somebody is on the way to them, and nobody goes to those who are on such a trip themselves.

**Where trucks stay.** Behind means towards the edge of the map that their army came from.

- As far behind the fighting line of whom they support as their level says. Artillery, anti-aircraft guns, groups that are shaken, running or cannot move, and groups away for
  ammunition are not part of the line.
- `ReachMarginM` (200 m) beyond the range of every known enemy who could see them there. One behind a hill or a wood counts only up to `ContactM` (800 m). Armoured support vehicles stay only
  `ContactM` from every enemy, without the margin; fired on, they go back like the others. Each level after the first adds `LevelM`. If the place straight behind the line is not safe, they look further back and up to 400 m to each side.
- Never nearer to the objective than 1000 m (`ContactM` and the margin; 800 m when armoured, 400 m more for each level after the first) until an attack has taken it.
- They go back when the line does, when an enemy comes into reach, and at least `FallBackM` (500 m) when they are fired on, but not off the map. If nowhere is safe, they take the place that is
  least within the enemy's reach.
- They follow a line that has gone on by `MoveUpM` (400 m; a support column by `BehindGroupM`), after `MoveUpQuietBeats` (6) beats without fire or falling back, and when nobody is on the way to them. Only those with supplies do.

**Who goes back to them.** A group with less than `ResupplyBelow` (40 %) of all its ammunition, by weight, and no supplies of its own. A tank that is only out of one kind of shell stays.

- It goes to its own support column, or else to the nearest truck with something for it, tops up within `ResupplyWithinM` (100 m), and returns: an attacker to its task, a defender to its post. A trip goes on until it has ammunition,
  runs, or no truck has any left.
- A gun in the rear may have the truck in front of it or beside it. It goes there, as that place is safe, and the log says so instead of "falls back".
- No more than a third of a side's fighting groups (`MostAwayShare`) are away at once, those with least left first. One always may go.
- Nobody sets out who is pinned, running, broken or leaving, or whose way leads past an enemy: within `ContactM` of him and to less than half the distance.
- The others do not wait for those who are away.

Trucks and groups with supplies still give to whoever is beside them and has less than 40 % of any one round.

**Fuel** is no part of supplies. A tanker (a vehicle with a tank for others, or with far more fuel than it needs) fills the group within `ResupplyWithinM` that has the smallest share in its tanks, itself included, once that is below
`ResupplyBelow`. It stays behind like a truck, and nobody goes back to it for fuel alone, so those at the front are filled between the clashes, or by their own tankers as they part. A hit on a tank lets out what was in it (`MemberHit.FuelLostKg`).

## Transports

A component with `Seats` (a bench of 5) gives its vehicle room for soldiers. The game data have an armoured troop carrier with a 30 mm gun and 10 seats, in
groups of two. `GroundTransports` says who rides in what, `ClashState.Mount`, `Ride` and `BailOut` what comes of it, and the numbers are in `Clash.Transport`.

- **A group rides whole**, in one group of vehicles. The largest group takes a seat first, in the first transport with room for all of it. A group with a vehicle or gun in it never rides in another, and in a clash its soldiers walk beside its
  vehicles. On the march they [ride in them](ground-combat-battle.md#armies) when all have a seat. Other groups get only the seats that its own soldiers leave free.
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

- **Landing craft** (`ClashSide.Aboard`, `Clash.Landing`) differ: whole vehicles ride too, spread over the vessels of the group, nobody gets out before the beach, and who is in one that goes down is lost (`ClashState.GoDown`, `GroupHitAboard`). See
  [landing under fire](ground-combat-battle.md#landing-under-fire). Defenders in a trench on that shore do not turn or leave it for an enemy at their side, only for one behind them.

A clash without transports has the same chances as before there were any.

## Shells and machine guns

A gun has the round it is made for and others it `AlsoFires`. An ammunition component says which round it holds. A design can have several
guns; one marked `Secondary` can be lost without the vehicle counting as disarmed. In each beat, each kind of gun of a group picks its
target and the round that is worth most against it, of those it has left. Rounds are counted by kind, and [trucks](#supplies-in-a-clash) have more of them.

The tank carries, for its 75 mm gun, 30 sabot, 15 high-explosive and 15 fragmentation shells, and 1200 rounds for a machine gun beside it:

| Round | For | What it does |
|---|---|---|
| Sabot | vehicles | Disables a tank with 29 % of hits from ahead and 57 % from the side, close by |
| High explosive | people dug in, and rooms | Burst: 0.0035 fragment hits per m² shown and a blast of 0.8 kg, together 0.0063; 60 % of that at level 2. Suppresses most |
| Fragmentation | people in the open | Burst: 0.012 hits per m²; 20 % at level 2 |
| Machine gun | people to 900 m | Mostly suppression |

Solid armour-piercing shot is still there: the anti-tank gun fires only that, and a tank with `shell-rack-75mm` can too.

A `Burst` hits each member of the target group by chance, and each hit draws from the duel table of its fragment (`shell-fragment`). The
shell itself is a solid body to the damage engine: its charge does nothing to armour it hits directly.

**High explosive is for the assault, fragmentation for the defence.** `GroundBursts` has how far each reaches, for battles, fights inside and the
kit designer alike:

- The **blast radius** is 3 m times the cube root of `BlastKg`. A shell fired straight counts with a third of that circle (`Strike.DirectBlastShare`),
  because a blast falls off on the way to its edge, and is added to the fragments: a fragment stands for it on one person.
- The **fragment radius** is `FootprintM` (30 m) times the root of `HitsPerM2`: the circle in which everybody in full view would have to be hit, for as many hits.
- A 75 mm fragmentation shell reaches 3.3 m in the open and 1.0 m against people dug in to level 3, a high-explosive one 2.4 m and 1.7 m.

In a room the walls add to the blast: see [shells inside](ground-combat-interiors.md#shells-that-burst-inside).

Nine tanks on four rifle sections for half an hour: with solid shot 0.50 people out in the open and 0.31 dug in to level 2, with shells 1.29 and 0.75
(0.18 and 0.05, and 1.09 and 0.31, before the tank had a [gunner's sight](#aim-and-sights)).

## Medics and mechanics

A unit with `MedicalCare` is a medic, one with `RepairSkill` a mechanic. The numbers are `Care` in the `Clash` rules, the code is `GroundCare`.

- **Nobody they save comes back in the same clash.** Of those who would be lost, up to half get the condition `Stabilised` on top of `Out`: they
  are out of the clash like the dead, but [come back later](ground-combat-battle.md#between-clashes). A vehicle that blew up is beyond saving. One
  that is saved does not burn and leaves no wreck.
- **How many** hangs on the care of the group against its people (medics) or its vehicles (mechanics). With `x` the one divided by the other, 1 at
  most, the coverage is `1 - (1 - x)²`, so the first medic does most. The other groups of its side that do not run add up to 40 % of what is lacking.
- Only a person who is not hurt can look after others, or a vehicle that is not out, and nobody looks after themselves.
- **Morale.** Losses cost up to 35 % less: of people with medics, of vehicles with mechanics.
- The chance has a random stream of its own, so a clash without medics and mechanics goes as it always did.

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
  [Medics and mechanics](#medics-and-mechanics) make it cost up to 35 % less.
- **Down:** pinned 4, suppressed 1, all fire from the side 2, all fire from behind 4 (part of the fire, part of it), and 2 for each
  neighbour within 300 m that runs, up to three.
- **Up:** a steady neighbour 0.3, each dug-in level 0.2, being steady 0.2, a beat without fire 0.5. A routing group gets 6 a beat once
  nobody has shot at it for two beats. None of this lifts a group whose rations are gone above 40, the [floor of hunger](ground-combat-battle.md#fuel-food-and-water).

A group that gives up goes back the way it came, but skips the points of its way that lie further from its own edge than it is itself. So no
group ever retreats towards the enemy's edge, not even one that had marched round behind the enemy (`RetreatTests`).

An army withdraws when the average morale of the groups that came able to fight is below 30. Those that rout, are broken or have left
count as 0. This replaces slice 2's fixed limit of half the groups.

## Surrender

A group that is overrun lays down its arms when it has no heart left to fight and cannot get away. Numbers: `Clash.Surrender`. Code: `ClashState.Surrender`. Tests: `BattleTypeTests`. It is looked at when each step is over, for both sides alike.

1. **It is ready to.** It routs or is broken; or it is shaken and has been hungry for `HungryDays` (3); or it is shaken and has less than `AmmoShare` (0.1) of all its ammunition, by weight; or it is shaken and cut off: an enemy who still fights stands within `CutOffWithinM` (500 m) in the
   direction of its own edge (45° to each side). A steady group never surrenders, however it stands with it.
2. **An enemy is upon it**, within `WithinM` (100 m; 0 switches surrender off). The enemy has spotted and sees it, is in better heart, not pinned, can fight, and is at least as fast. One that is pinned or cannot move gets away from nobody. Boats and aircraft take nobody prisoner.
3. **No help is as near**: no steady group of its own that can fight and is not pinned.

From then on it neither moves nor fires, and nobody fires at it (`GroupLaidDownArms`, `GroupState.Surrendered`; also `Withdrawn`). Those who ride home in a transport surrender with it. Nobody surrenders afloat, or while a transport still brings
its soldiers in. What becomes of them is decided when the [battle ends](ground-combat-battle.md#prisoners).

**Support vehicles** ([supplies in a clash](#supplies-in-a-clash)) surrender by the same rules, and a group and its support column each on their own (`SupportTrucks.Parted`):

- When both have, or nobody is left of the other, they are one group again after the clash, in the enemy's hands.
- When only the group has, its column gets away. For the rest of the battle it is a support group of its own, and it goes home with the army if the group stays a prisoner.
- When only the column has, the group fights on without its own trucks and goes to others for ammunition. If its side loses, the trucks and their crews are gone.
- Freed when their side wins, they are one group again. If their army had left without them, they join another as they are.
- A support vehicle with a gun takes nobody prisoner, cuts nobody off and is no help that keeps others from surrendering: the gun is for its own defence.
- Those who have surrendered neither give nor fetch supplies.

The staged pursuit, `WhoIsOverrunInAPursuit_Surrenders_AndWhoCanGetAwayDoes`: 12 rifle sections, 120 people, run from 6 tank squads. Seeds 1, 2 and 3:

| Those who run | Out of action | Prisoners | Got away |
|---|---|---|---|
| Healthy, morale 100 (they rout under the fire first) | 9, 7, 5 | 41, 24, 105 | 70, 89, 10 |
| Shaken, morale 45 | 1, 4, 2 | 119, 116, 118 | none |
| Shaken and the road cut, starving, or routing | 1, 2, 0 | 119, 118, 120 | none |
| Any, from 16 rifle sections on foot | none | none | all |

200 even battles, with surrender switched off and on: 3.54 and 2.92 clashes on average (the median is 3 both times), Red won 47.0 and 49.5 %, 34.3 and 23.6 out of action, and 36.4 prisoners of the 150 people and vehicles of both sides.

## The same seed gives the same clash

In each [step](#steps-of-a-beat) a group reads what all groups were at the start of it and writes only its own results. The results are then applied together
in order of group id. Every group has its own random stream for each beat, from the battle's seed, the clash's number, the beat and the
group's number in the battle, never an entity id. A test runs the groups in reverse order and expects the same report.

## Acceptance, 24 December 2026

Seeds 1 to 200, tables from DamageSim3D, forces of 6 rifle sections, 3 tank squads, 2 anti-tank guns and 4 trucks a side:

| Test | Target | Result |
|---|---|---|
| C1 flanking | objective taken at least 1.5 times as often as from in front | 52.0 % against 3.5 % |
| C2 pinning | without suppression that advantage at least halves; since 31 December 2026 it loses at least a third, [with surrender switched off](#flanking-and-suppression) | 3.0 % against 0 % |
| C3 losses | under 15 % out in the median even fight | 14.0 % |
| C4 digging | level 2 cuts losses from in front by a third, none from behind | four fifths in the first hour; from behind the same |
| C5 time | 120 groups in under 50 ms; since there are [steps](#steps-of-a-beat) 150 ms, and 120 ms since the pass over its [speed](#what-a-clash-costs) | 29 ms; 42 ms just before the steps, 76 ms with them, 67 to 82 ms with dashes too, 189 ms with the contact drill (it fights in 79 % of the beats instead of 50 %), 69 ms since the pass |

[Steps of a beat](#steps-of-a-beat), after them [dashes](#dashes), and then the [contact drill](#contact-drill) moved the results on 29 December 2026. 200 seeds, and 100 even battles:

| | Whole beats | In steps | In steps, with dashes | And with the contact drill |
|---|---|---|---|---|
| Frontal: objective taken, out of action | 3.0 %, 10.6 and 1.8 | 2.5 %, 9.0 and 1.4 | 3.5 %, 8.9 and 1.8 | 1.0 %, 8.9 and 1.4 |
| Pin and flank | 52.0 %, 6.7 and 7.6 | 42.0 %, 6.0 and 5.6 | 46.0 %, 6.0 and 5.9 | 39.5 %, 6.1 and 5.4 |
| Frontal, two to one | 95.5 %, 9.4 and 7.9 | 91.0 %, 7.8 and 6.7 | 95.0 %, 6.9 and 7.1 | 82.5 %, 7.3 and 7.0 |
| Two armies that meet | 51.0 %, 8.4 and 7.7 | 56.5 %, 6.1 and 5.5 | 61.5 %, 6.0 and 6.1 | 65.5 %, 6.7 and 7.3 |
| Even battles: clashes, won by Red and Blue, out in all | 4.97, 52 and 47, 25.7 | 5.67, 45 and 55, 25.1 | 5.83, 43 and 51, 25.3 | 4.63, 57 and 42, 24.3 |

With the [aim by distance and the sights](#aim-and-sights), 30 December 2026, just before and after. After, the stock vehicles have sights and commanders:

| | Before | After |
|---|---|---|
| Frontal: objective taken, out of action | 1.0 %, 8.9 and 1.5 | 0.0 %, 11.2 and 1.6 |
| Pin and flank | 41.0 %, 6.4 and 5.5 | 37.0 %, 9.5 and 6.3 |
| Frontal, two to one | 85.5 %, 7.6 and 7.4 | 90.5 %, 9.5 and 14.3 |
| Two armies that meet | 60.0 %, 7.0 and 6.6 | 59.5 %, 10.7 and 11.4 |
| Even battles: clashes, won by Red and Blue, out in all | 4.36, 48 and 52, 24.0 | 3.57, 54 and 43, 34.8 |

C3 is then 14.0 % in the median, and C2 16.5 points against at most 18.5 (seeds 1 to 200; 14.0 %, and 14.6 against 16.4, on 800 others).

How long groups that fight are in each phase of the drill, in per cent (the rest of the time they are not in contact):

| | Firefight | Assault | Breaking off | Reorganising | None |
|---|---|---|---|---|---|
| Frontal: attackers, defenders | 31, 57 | 9, 0 | 3, 0 | 5, 2 | 52, 41 |
| Pin and flank | 29, 45 | 10, 0 | 0.4, 0 | 2, 3 | 58, 52 |
| Frontal, two to one | 18, 61 | 21, 0 | 1, 0 | 3, 2 | 58, 37 |
| Two armies that meet: Red, Blue | 27, 30 | 13, 10 | 0.4, 0.4 | 2, 2 | 58, 58 |

`ClashMeasurements` measures this and the times again; its tests run only by name.

These are first values, set by trying them out. What was learnt on the way:

- **Compare on more than 200 seeds when tuning.** One set of slice 2's values passed C2 on seeds 1 to 200 and failed it on 800 others.
- **With morale, an attack without suppression hardly ever succeeds.** The defenders are never pinned, so they never run. (On 31 December 2026 17 % of those that flank do succeed.) C2 therefore
  compares how many attacks more succeed, and how many times as often only when at least 5 % of the frontal ones do.
- **A frontal attack needs numbers.** At even odds, over 2 km of open ground, shells and machine guns stop nearly all of them (with
  morale but only solid shot 17 % succeeded). At two to one 97 % succeed.
- **A sabot that beats the front as easily as the side ends flanking.** At 1100 m/s it did, and C1's flanking fell to a third.
- **C3 is close to its limit.** A change that makes fire deadlier will probably break it.
- **C4 is about fire from in front.** Two lines 800 m wide and 400 m apart fire aslant at each other, past the edge of the dug-in arc, and
  digging in then helps little. The test uses lines within each other's arc, and no trucks.

### Flanking and suppression

C2 asks how much of what flanking gains over a frontal attack comes from suppression. Since groups that are overrun [surrender](#surrender), flanking gains more by itself: they give up without having been pinned. C2 therefore
runs with surrender switched off (`Surrender.WithinM` 0), with and without suppression, and wants suppression to make at least a third of the gain. C1 and the rest of that test have surrender on. Objective taken, seeds 1 to 10000,
31 December 2026:

| | Frontal | Pin and flank | Gain | Without suppression: frontal | Pin and flank | Gain | Share of suppression |
|---|---|---|---|---|---|---|---|
| Surrender off (C2) | 0.5 % | 32.7 % | 32.2 points | 0.4 % | 16.8 % | 16.5 points | 48.8 % |
| Surrender on | 0.5 % | 32.6 % | 32.1 points | 0.4 % | 20.5 % | 20.0 points | 37.5 % |

- **Why a third.** The test has 1000 seeds, for which the share is give or take 4.3 points (standard deviation); ten sets of 1000 gave 43.8 to 56.3 %. The old limit, a half, lies in the middle of that. A third is 3.6 standard deviations
  below 48.8 %.
- **The seeds are fixed**, so the result only moves when the rules or the data do; the room is for the luck of the draw that any such change brings.

## What a clash costs

Median times in Release with DamageSim3D's tables, 29 December 2026 (`ClashMeasurements.Timings`):

| Fight | Before the contact drill | With it | After the pass over its speed |
|---|---|---|---|
| 24 groups, frontal | 16.4 ms | 15.5 ms | 7.8 ms |
| 24 groups, pin and flank | 17.0 ms | 18.3 ms | 8.4 ms |
| 24 groups, meeting | 11.4 ms | 12.2 ms | 6.2 ms |
| 120 groups, meeting | 67 ms | 189 ms | 69 ms |

None of it is an approximation: the reports of 360 mixed clashes, with artillery, aircraft, smoke, transports and armies that leave, were the same to the last digit before and after, with the drill, without it and in whole beats. What to keep to:

- **A line of sight is worked out when somebody asks** (`ClashState.Shown`), by where both stood when all last looked round. Never read `_shown` itself.
- **Spotting stops when nothing more can change.** One that is spotted stays so as long as one enemy sees it, and the last who did is asked first. For one that is not, only enemies count who could find it with this roll.
- **Sight comes last** among conditions, after sides, distances and arcs. `_bySide` has the groups of a side.
- **Smoke** thins only in the cells that have some (`_smokeIn`), so add to it by `AddSmoke`.
- **What a group can carry** is kept until its members change (`Room`), which `CountMembers` has to be told.
- **Who surrenders** is asked of everyone who has lost heart, in each step: the distance comes first there, and whether somebody can fight and sees them last.

These times are of optimised code. Without optimisation the same clash of 120 groups takes four times as long, so the tests on GitHub are a Debug build with `-p:Optimize=true`.

In a clash of 120 groups firing takes most now (some 15 ms), then spotting (13) and deciding (10). A report is as long as before, 0.5 MB of plain text for 24 groups and 3 MB for 120, and is saved zipped. Rounding the
numbers in its events would make it shorter, but fuel is worked out from them after a clash, so a battle could go on differently once it was saved and loaded.

## Known limits

- With Simple's coarse tables flanking brings nothing (50 % against 51 %): they hardly tell a tank's front from its side.
- Sections have only rifles, and anti-tank guns only solid shot. There is no mortar, but a gun with `Indirect` for soldiers would be one.
- The howitzer's shell does nothing to a tank from in front, so a battery that tanks overrun does not fire at them.
- Nobody shells the enemy's artillery for having fired. It is shelled once somebody sees it.
- Artillery leaves no craters.
- Soldiers do not shoot out of a transport, and do not get into one again when the fight has moved on.
- Smoke stays where it is: there is no wind.
- A battery that has no high explosive left lays screens, but no smoke on lasers.
- What is said under [Acceptance](#acceptance-24-december-2026) was measured before smoke hid anybody.
- A group walks straight at its goal and stops at water or lava. There is no way round.
- Fuel goes down between clashes, by the day and by the distance driven, and not during one.
- The test site's ground rises to the east by about 13 m, which helps Blue a little in even fights.
- A sandworm's way under the sand goes by where the sand is at least `LeastDepthM` deep, and not by whether it is as deep as the worm is thick.
- Both sides see a worm's dust in the playback, also where no group of theirs saw it.
- Nobody surrenders to artillery, aircraft or ships, and nobody offers to: it takes an enemy at close range.
- The shape of the flank march (how far past the objective, how far apart) is in the code of `ClashState.Plan`, not in the data.
