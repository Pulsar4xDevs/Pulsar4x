# Ground combat: battles, armies and strikes from orbit

A battle is a [clash](ground-combat-clash.md) of 4 hours each day, with the night between, until one side has the field. Armies march over
land between colonies, meet and fight in the running game. The player commands them, and sees each clash played back, in two
[windows](#the-windows).

Code: `GameEngine/GroundCombat/`. Numbers: `Battle` and `Clash.Strike` in the `GroundCombatRules` of `GameData/basemod/groundCombat.json`.
Tests: `BattleTests` (no game round them), `ArmyTests` (in a game), `PlaybackTests` and `GroundWindowModelTests`.

## The pieces

| Type | What it is |
|---|---|
| `GroundBattle` | A whole battle: seed, terrain, armies, ledger, duel tables, reports. Knows nothing of the game |
| `ArmyDB` | On an army's entity: home colony, groups, posture, route and when it set out. Its place is worked out, not stored |
| `GroundBattleDB` | On a battle's entity: the battle, its site and the two factions |
| `LandRoutes` | Routes over land on a body's surface |
| `SeaTransports`, `SeaRoutes` | [Armies that cross the sea](#across-the-sea) aboard a flotilla |
| `MarchProfile` | How long an army takes along its route, by the ground |
| `GroundArmies` | Marching, meeting, supply and what follows a battle |
| `BattleStrikes` | Ships that support a battle |

## Armies

Over open, level ground an army marches 35 km a day on foot (`MarchKmPerDay`), and about 600 km (`MountedMarchKmPerDay`) when nobody has to walk: every group of soldiers has a
[transport](ground-combat-clash.md#transports) with seats for all of it, and there is a vehicle with an engine to tow each gun without one. A group of soldiers and vehicles together rides when its own vehicles with an engine have seats for all its soldiers (power armour takes several) and tow all its guns;
the seats it has over can take other groups. An army keeps together, so with one section too many for
the seats all go at the pace of those on foot. The pace is fixed when it sets out (`ArmyDB.KmPerDay`, saved), and worked out again for the way home after a battle. `LandRoutes.Find` goes straight where there is land all the way, and round the sea otherwise, on a grid of
1°. With no way over land there is no route, and the army needs a [flotilla](#across-the-sea). Sea ice counts as land.

**Power for its weight** makes a vehicle faster or slower than 600 (`Battle.MarchPower`, the same curve as [in a fight](ground-combat-clash.md#faster-away-from-the-enemy)).
600 is for 12.5 kW a tonne (`Usual` 1.25). Below 10 the pace falls in proportion, but never under that on foot; above it each further kW adds less, up to 805 km a day from
22.5 kW a tonne. The stock tank does 606, the heavy tank 549 and the scout tank 805. An army goes at the pace of its slowest vehicle (`GroundMarch.DriveKmPerDay`, for engine and
client alike). Hovercraft do 600, and vessels do not count. Without `MarchPower` in the data all do 600.

### The ground on the march

When an army sets out, `GroundArmies.SetOut` works out how long each stretch of its route takes, and saves that with it (`ArmyDB.Profile`, a `MarchProfile`: km
and days since the start). Its place, its arrival and its meetings follow from the profile and the clock. The shares of the pace that sand, rock, ice and climbs
leave are those of [a fight](ground-combat-clash.md#going-over-the-ground), `Clash.Mobility`. A battle and a colony's assault end a route; the way home, the way on and a march after a landing get profiles of their own.

Defaults of slice 2 of terrain and mobility:

- **Whoever is slowest on a stretch sets the pace there**, each at their own pace times their own share. Soldiers without a seat go on `Feet` at 35 km a day. Those with
  one do not count, only their transport does. Vehicles go on their running gear at the pace that their power gives them. Guns without an engine roll on their own wheels at that of the slowest vehicle when there is a vehicle to tow
  each; otherwise their crews drag them, on `Feet` at 35 (`GroundTransports.MoversOf`).
- **A stretch is 25 km**, or 1 % of the body's radius when that is shorter. The kind of ground is that at its middle, the climb that between its ends. So the slopes are
  those of the land at large, and gentle on a planet; single hills are not seen. Downhill counts as level.
- **The map has no woods**, so cover is 0.
- **Water, lava** and the like on a route are fords, bridges or a colony on the shore, and go as lowland. Sea ice is ground of its own. Heights are those of the water's surface.
- **At least 5 % of the pace** is left anywhere, so every march ends.
- **One pace all the way**, as before, when the data have no table of mobility, the body has no surface, or the army was on the road already in an older save. Its next march has a profile.
- **The route is still the shortest**, not the quickest.
- **Over water** (`RouteOver`) go armies of which everybody floats: only vessels by sea, up to where the water ends near the goal, and only hovercraft and swimmers over land and water. In any other army everybody goes over land, and
  vessels in it neither slow it down nor need a way: they are taken to have come by river.
- **The search for meetings** steps by the fastest that each of the two goes anywhere on its route, which can be more than its pace (`Hover`). As before a step is a minute at the least.
- **The client** gets the points ahead (`GroundArmyView.Progress`), so the maps draw an army where it is, and a sentence (`Going`) with the average of the whole route and what costs the
  most time, when the average is 1 % or more off the pace over open ground.

### Fuel, food and water

`GroundFuel` and `GroundRations`; the rules are in `Battle` of `groundCombat.json`. `GroundArmyDayProcessor` runs once a day for each army, and an army also pays for its march whenever something happens to it (`ArmyDB.FuelPaidKm`).

- **Fuel.** Every vehicle that can drive burns its `FuelKgPerKm` for a km (times `MarchFuelShare`), and the vehicles of a group share what they have. Tankers of the army fill those who would get the least far. When a group is dry the army goes at
  `MarchKmPerDay` until it has fuel again. That moment is booked like an arrival. Vessels and hovercraft burn none on the map.
- **One rule for supplies.** Armies live on what they carry, on the map and in a battle. Only a colony of their faction within `ColonyReachKm` (25 km) gives them more, out of its real stock (`GroundFuel.ColonyAt`, `Restock`). Nothing comes up from a home further off, and nobody has to keep a road open.
- **At a colony** within that reach an army gets fuel from the hydrocarbons there, and its magazines and then its supply points from the goods of ammunition: before it sets out, when it arrives, every day, and before each night of a battle.
- **From its own trucks** (`GroundRefit`), each day on the map and each night of a battle: supply points fill magazines and pay for repairs, tankers fill tanks, everybody by the same share of what is missing. On the map vehicles are repaired only while the army stands. Repairs take supply points beside a colony too.
- **Food and water.** 2 kg for each person and day: 0.5 of food and 1.5 of water (`GroundRations.WaterPerPersonPerDay`), less water than the 10 that the people of a colony use. Within reach of a colony that comes from its stock, as long as that has both; elsewhere from its [rations](#rations-taken-along), and then from the supply points. Those who march on foot need twice as much, 4 kg; soldiers who ride and the crews of vehicles stay at 2. With none left they have what everybody has in the pockets, for `RationDays` (3), and then
  morale falls by `HungerMoralePerDay` (10) to `HungerMoraleFloor` (40). It comes back twice as fast. The floor is above the morale at which an army gives up a battle, a group routs and an army withdraws (30 each), so
  hungry troops are shaken and fight worse, but they fight. A save with the old floor of 25 gets the new one, and its armies what hunger had taken past it, but not what fighting took (`GroundRations.AfterLoad`).
- **Rest.** An army that stands at a colony of its faction, and is not hungry, gets back `MoralePerNight` (35) a day, up to what its losses allow (`GroundRations.Rest`).
- **Who starves does not take heart.** While the rations of a group are gone, neither quiet beats of a clash, outside or in a building, nor a night in a battle without food lift its morale above `HungerMoraleFloor` (`GroundRations.AfterRest`). What it has above that it keeps until hunger or the enemy takes it.

### Rations taken along

A [ration pack or ration box](ground-combat-tables.md#designing-a-unit) is food and water for people and nothing else: no ammunition, no repairs, no fuel. What a group has is in its `Ammo` under `ClashRunner.Rations`, in kg, beside its supplies and fuel. Tests: `GroundFuelTests`, `MarchForecastTests`.

- **Order.** Away from a colony an army eats its rations first, then supply points, then the 3 days that everybody has. The whole army shares them. So hunger, and with it desertion, comes later by as many days as they last.
- **At a colony** they are filled when fuel is, a quarter of each kg from its food and three quarters from its water. When there is not enough of one, less of both is taken. As with fuel nothing is held back for the colonists. The first load is part of the price of the army, in the same goods. Free armies pay nothing.
- **In a battle** it is the same: at night people eat from a colony within reach, else their rations, then the trucks' supplies.
- **Going along.** They stay with an army that is joined, split up or carried. Soldiers who go into a building or a ship take what they can carry of them, and the vehicles that stay outside keep the rest. Troops who land or board from a spaceship draw ammunition, supplies and fuel from it, but not these. An assault over land is fought with the ammunition that the army has.
  After a battle or a drop, what the survivors cannot carry is left behind. Armies aboard spaceships do not eat their own rations.
- **A hit** on a ration box takes none of them, and they do not burn or explode.

### Home, and armies without one

`ArmyHomes`, for players and computer factions alike. Tests: `ArmyTests.Homeless.cs`.

- **A lost home.** When the home colony of an army is no longer its faction's, the army belongs to the nearest one of its faction on the body that it can get to: by itself, or with a flotilla of its faction there that has the room, busy or not. That is looked at when a colony changes hands, once a day,
  at each step of a battle, and after a load, which puts older saves right. An army on *Withdraw* that was marching to the lost colony turns to the new one. Nobody goes home to a colony of somebody else.
- **Homeless** is an army with no such colony on the body, also a landing force whose home is on another planet. It has only what it carries. If it was withdrawing to the lost colony it stops and defends. A colony that is taken, taken back or founded gives it a home again.
- **Beaten, it surrenders**: all that is left of it are [prisoners](#prisoners), instead of nobody meeting it for a day. That goes for one that leaves the field, by order or because its heart is gone, while the enemy stays, and for attackers beaten in a colony. When both sides leave, nobody takes it: it stays there on *Defend* and has the day.
- **Desertion.** When its rations are gone as well (more than `RationDays` without food), `DesertersPerDay` (0.1) of the starving people leave each day, also between the clashes of a battle. Parts of a person are carried over (`ArmyDB.DesertersDue`). A vehicle is left behind when its crew has gone. With fewer than `DisbandsBelow` (10) people,
  and in no battle, the army is no more. Deserters are nobody's prisoners.
- **At sea** nobody surrenders like this or deserts: not armies aboard, nor flotillas.
- **The log** has an event "Army homeless" when an army becomes so, when desertion begins, and when it disbands. Its own faction gets them.

### The forecast of a march

`IGameServer.PreviewMarch` says what an order to march would come to (`MarchForecast`, shown by `MarchForecasts` in the client). A copy of the `ArmyDB` goes all the way by the same steps as the real one: `GroundFuel.Tend` on each day,
`RunsDry` and `ChangePace` between them, `GroundRations.Feed`, `GroundRefit.Day`, and for a crossing the flotilla and the way of `SeaTransports.Across` or `FromAboard`, which the order uses too. What it would take from a colony is only added up
(`drawn` of `GroundFuel.Restock`), so nothing in the game changes. A change of the steps in `GroundArmies.Plan`, `GroundFuel.Day` or `SeaTransports.GoesOn` belongs there as well. It does not look at hostile armies.

`MarchForecast.Trip` goes the same steps for the computer: a given way there, some days on the spot, and back or not. It says how much food, beyond its rations, and fuel the army lacks for that with a margin; the days on the spot count the fuel of a battle (`FuelShareADay`). The army need not be in the game. One takes a few milliseconds at the most.

### Arrivals and meetings

Arrivals and contacts are worked out to the second and booked as interrupts, not polled. `NextEvent` holds the booked time, so an interrupt
of another time is out of date and does nothing. Any change of an army books again.

Two hostile armies within 5 km begin a battle, or join the one that is there, unless one of them is [inside its colony](#garrisons-and-sallies). The bearing an army comes from decides the edge of the map it
enters by, unless that is [too near to the enemy](#where-armies-deploy). Afterwards the victor goes on to where it was marching, and storms a hostile colony that it was sent to attack. A beaten army marches home, and nobody meets it for a day; [one without a home](#home-and-armies-without-one) surrenders. A battle's
entity is kept for 30 days for its log.

### Garrisons and sallies

`Garrisons`, for players and computer factions alike. Tests: `ArmyTests.Garrisons.cs`.

- **Garrison** (`Garrisons.Holds`) is an army at a colony of its own faction, ready and not on the march, within `ContactKm` (5 km) of it, or in a battle within `NearColonyKm` (10 km). Not one aboard, mustering or in an assault. Control over an
  [occupied colony](ground-combat-interiors.md#occupation) and what the player is told go by this same rule. All others are in the field.
- **On *Defend*** it does not go out to fight (`StaysInside`). An enemy that is not on *Attack*, or that marches past, is left alone, and can stand before the colony without a fight. One on *Attack* that comes to the colony has to beat
  those in the [positions outside](#positions-outside-a-colony) first, and then [assaults the colony](ground-combat-interiors.md#assaults-on-colonies).
- **On *Withdraw*** at its own colony all its soldiers are inside.
- **Vehicles alone** cannot fight inside. A garrison without soldiers is all outside, on *Defend* and on *Withdraw*. Flotillas do not go inside.
- **On *Attack*** it sallies: when a hostile army is within `SallyKm` (25 km) of the colony, or its side fights a battle there, it marches out to it. `ArmyDB.SallyFromId` has the colony it left. It does not weigh the odds, and leaves alone who is inside a colony or where no land leads.
  When it has won or finds nobody it goes to the next enemy near the colony, or home, still on *Attack*. Beaten, it goes home and is then on *Defend*. Another posture on the way calls it back.
- **What the player sees** (`GroundArmyView.Station`, `GarrisonId`): "Garrisoned at", "Garrison of ..., defending it outside", "Garrison of ..., in battle before it", "Garrison of ..., fighting inside", or "In the field" and what it does there. It is on the army's card, and on both maps when the mouse is on the army.
  `GroundArmyView.Defence` says who is outside and who inside, or would be. It is on the card, and on the flat map's.

### Positions outside a colony

A garrison on *Defend* shares itself out when an enemy on *Attack*, with the colony as its goal, comes within `ContactKm` (5 km). Numbers: `Battle.OuterDefence`; saves from before get the same from the code. Tests: `ArmyTests.Garrisons.cs`.

- **Who is outside** (`Garrisons.Share`): all vehicles with guns, and the supply and fuel vehicles for them. Then soldiers, by the reach of their group: the best weapon of each one who has any, on average. Groups that reach `LongRangeM` (900 m) go out,
  the longest reach first, up to `MostPeopleShare` (0.6) of the garrison's soldiers. While fewer than `LeastPeopleShare` (0.25) are out, those with the next longest reach go too, if they fit under the most.
- **Who is inside**: the other soldiers, unarmed transports, and whoever is routing or broken. In a group of soldiers and vehicles the vehicles can be out and the soldiers in; they are one group again afterwards, in the worse heart of the two.
  A single section stays inside, and trucks do not go out by themselves.
- **The fight outside** is an ordinary [battle for an objective](#battle-types), a clash a day. They hold (`ClashPlan.Hold`), dug in to level 1 at once and to 2 when the army has stood there for `HoursToDigIn` (12 h) (`DugIn`). Those inside are in `ArmyDB.HeldInside` and take no part.
  The whole army counts as the garrison; `ArmyDB.OutsideOf` is the colony.
- **No assault meanwhile**: `Garrisons.Bars` keeps attackers out of the colony while positions within reach of them are manned or fought for. The two are not fought at once, as a clash is a day and an assault less than an hour.
- **When they hold**, also in a battle that ends without a winner, they stay in their positions and go after nobody.
- **When they are driven back** the survivors go in, and all fight together when the colony is stormed, which is at once if the attacker is fit to. Surviving vehicles wait beside it. Nobody goes out again (`DrivenInAt`) until the look at each day finds no hostile army within 5 km, so
  one attack fights for the positions once.
- **Orders during the battle**: *Attack* sends those outside at the enemy, *Withdraw* takes them inside.

### Battle types

How a battle began decides what it is about. `BattleTypes.All` is the list in order, and the first type that fits is taken; `GroundArmies.StartOf` gathers what it goes by before the battle changes the armies. Numbers: `Battle.Types`. Tests: `BattleTypeTests`, `DeploymentTests`.

| | Type | When | Goal |
|---|---|---|---|
| 1 | Battle for an objective | a landing, a flotilla, within `NearColonyKm` (10 km) of a colony, or an army dug in to `DugInLevel` (1) | the ground marked on the map |
| 2 | Pursuit | one army has caught the other: that one has orders to withdraw and the other marches or attacks, or it was overtaken on the march (`OvertakenWithinDeg`, 45°) | get away over the far edge, or turn and fight; the other catches it |
| 3 | Search and destroy | all others | find the enemy and beat him, or make him leave |

To add a type, add it to `GroundBattleType` and in its place to `BattleTypes.All`. The type is saved with the battle. Saves from before there were types read as 1, so battles in them go on as they were and their replays stay the same.

Without an objective nobody holds or takes one, and the maps, the 3D field and the log show none. The middle of the field is only where the line forms up.

- **Orders.** *Attack* looks for the enemy, or goes after him when all of him leaves. *Defend* waits, in the best cover within `AmbushWithinM` (250 m). *Withdraw* leaves. Of two attackers the much weaker one (`AttackAtStrength`) waits.
- **Computer armies** decide each day (`NpcGroundCombatAi.OrdersInTheOpen`): attack from `AttacksAtStrength`, withdraw below `HopelessBelowStrength`, else go on with an attack that is not much weaker, or wait. One that was caught runs or turns by strength, morale, ammunition, hunger and the speed of its pursuer (`BattleTypes.FightOrRun`). Players' orders are left alone.
- **The end.** A side has no army left on the field; or `QuietClashesToEnd` (2) clashes without a shot in which somebody searched, and the one who searched has the field; or `QuietClashesWithoutSearch` (1) in which nobody did, and the stronger one has it; or `MostClashes` (10).

The first note of a battle, the event and the battle's card say the type and its goal, and the playback has the type at the top.

### Where armies deploy

Tests in `DeploymentTests`. `GroundArmies.WaysIn` settles the ways of the two armies that begin a battle before either is placed:

| How they met | Ways in |
|---|---|
| Both marched, from ways at least 90° apart | as they marched |
| Both marched, from ways up to 45° apart: one has caught the other | the one behind as it marched, the one ahead over the opposite edge |
| Both marched, from ways 45° to 90° apart | the one behind as it marched, the one ahead turned until it is 90° from it |
| One stood there | the other as it marched; the one that stood has its home behind it, or the opposite edge when the enemy comes from there |

In a pursuit the pursuer always keeps the way it came, and the one that was caught has the opposite edge to leave by. It begins in the middle of a field of `PursuitFieldM` (6 km) a side, the pursuer `PursuerFromEdgeM` (200 m) from its own edge: some 3 km apart. Those who join later come over an edge as in any battle.

Who is ahead goes by where they are on the map, and by the pace, the slower one ahead, when they are level. A landing comes from the sea, and whoever holds the shore is on the land side.

Then `GroundBattle.Deploy` places each army that joins, also later, and measures from its groups to those of the enemy. Nobody is placed nearer than `Battle.LeastDeploymentGapM` (1,000 m) in `groundCombat.json`. When somebody
would be, the army takes the first of these that is far enough: its start line instead of the objective, a side (90°), a corner (135°), the opposite edge. Groups that are still too near go to the nearest place that is not. An army that waits
overnight for its first clash is checked again in the morning. One that comes during a clash enters over its edge, further along it when the enemy is near by then (`ClashSetup.EntryGapM`). An army turns to the enemy when he is more than 30° off its front.

### Reinforcing an army

`Reinforcements`, tests in `ReinforcementTests`. An army with the order (`ReinforceArmyCommand`, saved as `ArmyDB.ReinforcesId`) marches to another one of its faction on the body. Within `ContactKm` its groups go over as they are, with
new numbers: who is hurt, ammunition, fuel and supplies are each group's own. Both pay for their march first, and an army that is joined on the march goes on at the pace that it can keep then. It keeps its name, posture, goal and home.

`GoesOn` looks where the other army is, at each event and once a day, and marches again when that is somewhere else. `ReachesAt` works out when the two meet, for `GroundArmies.Plan`. When they cannot join there, the army stops and stays one of its own.

`RaiseArmyCommand.ForArmyId` raises groups for an army that stands at the colony. They cost and muster as a new army does, and are one until they are ready: then they have the order above.

### Across the sea

Code: `SeaTransports` (what fits, orders, going aboard and ashore, losses) and `SeaRoutes` (the way). Tests: `SeaTransportTests`.

A **flotilla** is an army of its own whose vehicles are all vessels or hovercraft, such as the stock *Transport flotilla* of four landing ships (120 seats, 160 t). An army ordered to a place that no land leads to
gets the nearest free flotilla of its faction on the body that has room for it and can reach a shore where they meet. Both go there, the army goes aboard, is put ashore on the other side and marches on. The flotilla is
free again there. The shores are those that get the army there soonest, with the time that the flotilla takes to come for it.

Vessels raised at a colony that no water comes near (within 3 cells of the grid) are launched at the nearest shore of the largest sea. Earth HQ lies in the middle of the Sahara, so its flotillas start about 1600 km away, on the Atlantic.

**What fits.** The army crosses as a whole.

- What of it floats, hovers or swims goes alongside by itself.
- Each soldier who finds no seat in one of those needs a seat of the flotilla, also when they ride in trucks on land.
- Each other vehicle or gun, and each that can no longer move, needs its whole weight on a vehicle deck. Its crew stay in it.
- The weights are added up; how they share out over the decks is not looked at.
- The flotilla's own soldiers keep their seats, and a vessel that cannot move takes nobody.

**Going aboard and ashore** takes the same number of hours each, by `SeaTransports.BoardingTime` and the `Battle` rules:

`hours = min(24, 2 + soldiers / (15 x vessels) + tonnes / (4 x vessels))`, rounded up to a whole minute.

- `BoardingBaseHours` 2, `BoardingSoldiersPerVesselHour` 15, `BoardingTonnesPerVesselHour` 4, `MostBoardingHours` 24. Data without them, as in an older save, take no time.
- Soldiers and tonnes are what the army needs of the flotilla, as above. The vessels are those that can move and have seats or a deck, counted anew each time: with vessels lost, landing takes longer.
- With the four landing ships of a Transport flotilla: 30 soldiers 2.5 hours, 60 soldiers and a tank squad 9.2, a full load of 120 soldiers and 160 t 14.
- It begins when both are at the shore. The end is saved (`SeaCrossing.Done`), and the flotilla has the interrupt for it.

Nothing is half aboard. Until the time is up an army that goes aboard is wholly on the shore, and one that goes ashore wholly aboard. What breaks it off:

| | While it goes aboard | While it goes ashore |
|---|---|---|
| Enemy at that place | Both are ordinary armies there and fight. Afterwards it begins afresh, if both are still fit for it | By an enemy flotilla: ours fights, the army stays aboard and shares its losses. After a victory it begins afresh, after a defeat the flotilla takes the army home. By any other enemy: a [landing under fire](#landing-under-fire), with the army still aboard |
| Another goal for the army | Over the sea: the same flotilla goes on loading. Over land: the army marches there, and the flotilla is free | It sails there with the army aboard. A place that land leads to from this shore only changes the march afterwards |
| *Cancel the crossing* | The army stays on the shore, the flotilla is free | There is none: send the army or the flotilla somewhere else |
| Another order for the flotilla | It leaves. The army finds another flotilla or stays | It leaves with the army aboard, which then has no goal |
| Disbanding | Either can be; the other one is free | Neither can be |
| Storming of a colony there | The army takes part, the crossing is off | The army is ashore at once and takes part |

**Orders.** With no flotilla free or none large enough the order is refused, and says what the army needs. Another order, *Cancel the crossing* or a disbanding frees the flotilla, which stops where it is. A flotilla that is
sent elsewhere, beaten or lost before the army is aboard is replaced by another when there is one; otherwise the army stops and the log says so. By hand an army goes aboard a certain flotilla (*Embark on flotilla*), waits
there for orders, and goes ashore where the flotilla lies within `ContactKm` of dry land (*Disembark*). An army that is still mustering looks for its flotilla when it is ready.

**Battles.** An army that is aboard meets nobody: its flotilla does. After the battle it has lost the share of its soldiers that went down with the seats, and of its vehicles and guns that went down with the decks; with the last
vessel all of it is lost. A flotilla that is beaten keeps the army aboard and goes home with it: to its home, or, when that lies inland, to the shore where it was launched. There the army waits aboard for orders. Where an enemy that is no flotilla holds the coast within twice `ContactKm` of the landing, or comes there while the army goes ashore,
it is a landing under fire. A flotilla that comes to a battle which is under way on land there still puts its army ashore behind its friends at once and draws off.

### Landing under fire

The flotilla with its escorts and the army aboard come into one battle (`GroundBattle.Landing`, `BattleArmy.Flotilla` and `CarriedBy`). Tests: `SeaTransportTests.Contested.cs`.

- **The ground** is a coast (`BattleTerrain.Generate` with `seaDeg`): open sea on the side where the sea is on the body (`SeaTransports.SeaDeg`), its shore `CoastFromObjectiveM` (700 m) from the objective, `BeachWidthM` (200 m) of bare
  sand with `BeachCover` (0), and behind that `ShoreCoverDepthM` (250 m) of dunes and scrub with `ShoreCover` (25 to 45 %). It is not the ground that a battle inland at the same place has.
- **Who holds the shore** forms up `ShorePostM` (60 m) behind the beach, facing the sea, each fighting group at the place near there from which it sees most of the water's edge. Whoever stood there before is dug in, also with orders to attack:
  `ShoreDugIn`, level 1 at least and level 2 after `HoursToDigIn`. One that marches up while the army unloads has the same places but has to dig first. They stay there until everybody is ashore or gone.
- **The clash**: craft go straight in and lie at the beach. They put one group ashore every `Clash.Landing.UnloadBeatsPerGroup` (2) beats, fighting groups first. What swims or hovers comes in by itself, and vessels with guns but no room for the army fire from the water.
  `CraftExposure` (1) is how much of a target craft with troops aboard are.
- **Those aboard**: each soldier and vehicle is in a certain vessel. When it goes down they are lost with it (`SunkLossChance` 1, as at sea), and when it is only damaged each soldier has a chance of a wound (`DamagedHurtChance` 0.1).
- **After the clash** the army is ashore when any group of it has a foothold: the rest follow in the night, and the battle goes on as on land. Else all that is left is aboard again. It tries again the next day, unless it has less than `AttackAtStrength` of
  the enemy's strength or its will to fight is gone; then it goes home with its flotilla. With the last vessel all of it is lost.
- With the stock units, three rifle sections do not stop six sections and a tank squad on four landing ships. One dug-in tank squad does, without a loss. Two gunboat squads as escort beat that tank squad, but not with three rifle sections beside it.

Saves from before this have none of these numbers and take the values above; a battle in them goes on as the battle on land that it was.

What an army has to do with a crossing is saved with it (`ArmyDB.Crossing`, `ServesId`). An army aboard is still an army of its own, so wages and supplies count it once.

**Computer factions** (`NpcGroundCombatAi`, tests in `NpcGroundCombatAiTests`) invade over the sea too. In the check of each day at war:

- They look only when no hostile army threatens a colony of theirs on the body, and only at hostile colonies that no land leads to from where the army is: the three nearest that the army is strong enough for (1.25 times the hostile armies there).
- The army is one that has nothing else to do, the strongest first. With hostile armies on the body each colony keeps its home guard, and where it has none, for want of a training base, one army stays as long as there is one to go. None sets out while outmatched. One crossing a body at a time.
- For an army without a flotilla that has room for it they raise one, after the home guard and before other garrisons take the trained soldiers: of two landing ship squads, or as many as the army needs, up to four. The colony pays in people, goods and muster time, and has a month of the crew's wages to spare.
- At most two flotillas a body, also counting those that muster, sail or fight. None while one musters, while one with room is only busy, or when no way over the sea leads from the colony's shore to a target. With two that are too small a free one is disbanded to make place.
- Flotillas do not defend or attack colonies. A beaten one goes into service again when it is home, and an army left aboard without a goal is brought home, or put ashore where it is.

### What an army costs

`ArmyRaising`; the numbers are `Raising` in the `GroundCombatRules`.

- **Goods**, taken from the stock of the colony that raises it, by weight. Kilograms of goods for each kilogram:

  | What | Goods |
  |---|---|
  | Plates of a hull (`PlateGoodsPerKg`) | what they are made of: structural steel, armour steel, aluminium, carbon fibre or ceramic. Hard steel is paid in armour steel |
  | Frames, running gear, benches and decks | structural steel |
  | Guns | structural steel 0.6, precision assembly 0.4 |
  | Engines | structural steel 0.55, precision assembly 0.3, fluid system 0.15 |
  | Propellers, exhausts, turbopumps | light structure 0.4, structural steel 0.3, precision assembly 0.3 |
  | Power supplies | structural steel 0.5, precision assembly 0.3, power harness 0.2 |
  | Fuel tanks | structural steel 0.1, precision assembly 0.02; the first fuel in them is free |

  The rest, such as ammunition, supplies and worn armour, is in the data (`GoodsPerKg`, and `ExtraGoods` of a component). A Basic Tank takes 22.9 t of armour steel, 9.8 t of structural steel,
  0.8 t of precision assembly, 0.6 t of iron and 0.1 t of fluid system. Nothing stands in for a good that the colony lacks. The raise window shows each good that some unit takes.
- **Where armour steel comes from.** The Warp Tech Earth and the three blocs of both starts begin with 80 t, for three tanks, and can make it. Sino-Pacific makes 1,500 kg a day for each million people and sells what it does not keep.
  The Early Tech player researches Armour Steel, or buys it there.
- **An old save** gets these prices when it is loaded (`ArmyRaising.AfterLoad`), and whoever knows armour steel can make it from then on. Its armies stay as they are, and no stock is added.
- **People**, who leave the population. One army takes at most a tenth of them, and only those without work.
- **Time.** 2 days, and a day more for every 100 t of arms and vehicles. Until then the army musters: it does not march, and fights only inside its base when that is stormed. A march
  ordered meanwhile begins when it is ready (`ArmyDB.ReadyAt`).

Nothing is charged when the data have no `Raising`, for the Space Master's faction, or while `GameSettings.FreeArmies` is on. That is the
Free armies switch. The API's `RaiseArmyCommand` charges; `GroundArmies.Raise` itself does not, so a scenario raises what it likes.

### Computer factions on land

`NpcGroundCombatAi` looks once a day in a war, and `NpcMarchPlans` sees to food and fuel. Tests in `NpcGroundCombatAiTests`.

- **Strength** is people and tonnage by the morale of each group. The computer leaves its own trucks out. Hostile armies in a battle still guard their colony.
- **The home guard.** Once a hostile army is ready on the body, each colony with a Ground Training Base keeps half of what that houses at home (100 of 200, `HomeGuardShare`). The guard is raised on foot before
  flotillas, trucks and attacks, and no army leaves, also not for a sally or to help another colony, when fewer would stay. The attack before anybody has an army there takes all it needs.
- **Who counts as at home**: people in groups that are not broken, of armies that stand or muster within 10 km of the colony or are on their last stretch to it. Crews of supply and fuel columns and flotillas do not, and an army counts nowhere while it is away.
- **At home** armies are on *Defend*, so they hold [positions outside](#positions-outside-a-colony) and the inside, as a player's do. They get *Attack* when they are sent out: to attack, to help another colony, or for a sally, which the computer orders by strength. An idle one with that order at home gets *Defend*.
- **Outmatched** (`IsOutmatched`): all its armies on the body and the trained soldiers of its colonies are together weaker than the hostile armies there. Then it attacks nobody and makes no sallies, armies in the field and in battles away from home go home on *Withdraw*,
  those at home dig in, and it raises whom it has trained until the garrisons are as many as the base houses (200). It stays so until it has been 1.25 times as strong for 5 days (`OutmatchedUntil`, saved).
- **A new army for an attack** waits until the pool is full again after the guard was taken from it. Against hostile armies that are stronger than a full pool it raises a second garrison instead.
- **Worn armies** (mean morale below 60, rations eaten, or less than 30 % of their ammunition) go home, and stay until they have 90 % of the morale that their losses allow and nobody is hungry. They defend the colony that they are at. Armies with nothing to do in the field go home as well.
- **No army sets out without the food and fuel for its trip**: the way there, 3 days before the enemy colony, the way back, and 15 % on top. The way back does not count when the enemy colony has the stock to feed it for 30 days and to fill its tanks. For a
  sally, or help to a colony of its own, the way there is enough. Of the enemy colonies that it is strong enough for it takes the nearest that it can get to like this.
- **An army for an attack** is raised with the supply and fuel columns for its trip, those that the trucks need themselves counted, and 20 % on top. It has as many rifle sections as the colony can pay with all that, and rides when it can have carriers.
- **Armour steel** for its carriers: a colony with a Ground Training Base keeps enough for half of the soldiers that it houses, about 79 t (`PlatesToKeep`), once carriers are researched. The warehouse administrator makes it, or buys it when the start gives the colony a row to buy it (the Euro Consortium, which has no chromium or nickel), and sells only what is above that.
- **An army at home that lacks trucks** gets them as a reinforcement. When the colony cannot pay for them, the army stays.

## Between clashes

- **Supply.** An army has [what it carries](#fuel-food-and-water): food, ammunition, care and repairs come out of the load of its trucks, fuel out of its tankers. One within 25 km of a colony of its faction is filled up from that first. The log says "supplied from ..." or "on its own supplies".
- **Morale** comes back by 35 in a night (`MoralePerNight`), and by 10 (`MoralePerNightShort`) in a group that is starving or has less than 30 % of its ammunition (`Types.ShortOfAmmoBelow`). Losses and each clash fought lower how far.
- **Wounded** are taken away, marked `CarriedOff`; when the battle is over half of them come back, and none of the dead. Broken vehicles may be repaired. Those who stayed dig in to level 2 by morning.
- **[Medics](ground-combat-clash.md#medics-and-mechanics)** who can look after all the wounded have a quarter of them back in their groups by the
  morning, and bring home 80 % of the rest instead of half. They use 5 supply points for each; without any their care counts for half.
- **Mechanics** who can look after all that is broken repair at a chance of 90 % instead of 50 %, for half the supplies, also vehicles that were
  knocked out but not lost. When the battle is over they put 80 % of what is still broken right, as far as the supplies go (`GroundBattle.LookAfter`).
  The same goes for armies after an assault, and for troops who come aboard from a boarding.
- **The ground** keeps trenches, wrecks and craters.
- **Reinforcements** that come before the window start on the map. Those that come during it enter in their beat. No more than 60 groups of
  a side are on the map; the rest wait.
- An army whose will to fight is gone gives up the battle. After two clashes in which nobody fires or is hit, the side that holds the
  objective has the field. Battles [without an objective](#battle-types) have their own end.
- **Those who [surrendered](ground-combat-clash.md#surrender)** stay as they are in the enemy's hands: no night's rest, food, pay or repairs, and they count for nothing in what their side has left to fight with. An army whose groups have all surrendered or
  broken is gone.

### Prisoners

`GroundBattle.End` settles it when the battle is over.

- **Their side won**: they are free, and with their army again. When their own army has left, they join one of the side that is still there.
- **Otherwise they are prisoners** and out of their army; an army with nobody left is gone. The other side's faction has them in `SalvageFactionDB.Prisoners`, by faction, with those from wrecks, boardings and [assaults](ground-combat-interiors.md#assaults-on-colonies).
  When both sides leave, each keeps those it took. Those carried off wounded before their group surrendered are at home.
- **An army without a home** that is beaten lays down its arms, and [all its living people](#home-and-armies-without-one) are prisoners. Its wounded who were carried off earlier are lost with it.
- **Vehicles.** The crews are prisoners with the others. Their vehicles are lost to both sides, as wrecked by the crew: nobody gets a captured vehicle. When the crew is freed they have them back.
- The last note of the battle, which is the event of its end, says how many of each side were taken prisoner and how many are free again.

A side is one faction here, that of its first army: allies neither get prisoners of their own nor are told apart as prisoners. Prisoners are only counted. Nobody guards, feeds or exchanges them.

## Strikes from orbit

`SupportBattleOrder` tells a ship or a fleet to support a battle, and battle -1 tells it to stop. The ships must already be in a low orbit of
the body. `BattleSupportProcessor` finds the next pass inside a window, opens fire, looks again every minute, and ceases when the ship is
past or the window closes. The guns are the ordinary ones: they use rounds, power and reload times. Kinetic guns and
[missiles](#missiles-from-orbit) fire on battles, beams do not. The lock needs no torch, because the army marks the place, but the faction must have an army there.

The clash is fought when its window closes, after the rounds have landed. So a landing goes into the battle's ledger: when, with what energy
and direction, and how far from its mark. The clash looks up what the spotters called for in that beat and adds the scatter. With nothing
spotted, the last mark stands. Landings outside a window hit resting groups at the start of the next clash. Nobody calls for fire within
200 m of their own troops. A [forward observer](ground-combat-clash.md#artillery-and-forward-observers) who sees an enemy gets the strikes
first, with 35 % of their scatter. An enemy [on the move](ground-combat-clash.md#moving-targets) leaves the mark behind: by its way of a whole
beat, or of half a beat with an observer.

Flight and air are those of strikes on colonies (`GroundStrike`), whose constants are untouched. A tenth of a slug's energy counts as blast:
lethal to 3 m and suppressing to 15 m, per cube root of a kilogram of TNT. A round that comes in so flat that it leaves the air again does
not land.

### Missiles from orbit

A missile with a ground attack suite is launched at a battle as at a colony (`GroundAttackGuidance`): it brakes and comes down by itself, and each of a salvo is a landing in
the ledger with its own scatter. The order has an aim point for them (`AttackProfile`), which the panel sets and can change; missiles already on their way keep theirs.

| Aim point | Blast | What else |
|---|---|---|
| Direct | all of the warhead | for people in the open |
| Top attack | 30 % | A seeker looks for the nearest hostile vehicle within 300 m of where it comes down, and hits its roof with a chance of 70 %, less in cover. The hit is `Strike.TopAttackRound` in the roof row of the [duel table](ground-combat-tables.md#tables), so it can be fired again in 3D |
| Bunker buster | 50 % | Digging in counts 2 levels less against it and loses a level, and the trenches of the cell it lands in are gone |

100 missiles of 20 kg on three tanks knock out 2 direct and 13 from above. Of ten people dug in at level 3 one puts 0.11 out direct and 0.24 as a bunker buster; in the
open it is 0.73 against 0.49. Guns always fire direct. All numbers are in `Clash.Strike`.

### One ship does little

Acceptance test D4 wanted one ship with 100 mm slugs to cause less than 20 % of the enemy's losses, and to move an even battle by 5 to 20
points. The first holds (0.8 %). The second does not: 48.5 % against 48.0 %. The reasons, measured in game at 637 km with 80 MW of plant:

- The ship flies at 7.5 km/s and the gun fires at 5 km/s, so no round comes straight down. The best came in at 47° with 4.8 kg of blast,
  not the 8 kg of the plan's example.
- Of about 32 rounds a day, 26 come down, and 5 of those with more than half a kilogram of blast. The air stops those that come in flat.
- Even if every round had 8 kg of blast and a spread of 58 m, strikes would cause 7 % of the losses and not change who wins. They fall on
  infantry, and a battle is decided by tanks and morale.

The numbers were left as the plan has them.

## Playback

`ClashPlayback.Frames` tells a clash again from its report alone: the groups at the start, with each beat's events applied to them. Nothing is
rolled or fought again. Its last frame is the state the battle saved (test E1). A group that has surrendered stays on the map where it did so, with a C beside it.

Each hit in a report keeps which shot of the duel table it was (`HitShot`). `ClashRunner.Replay` fires that shot again, with its own seed,
line and speed, at an undamaged target, and gives the result the log has (test E2). The shot flies at the speed of its band in the table,
which is not quite the speed the round had in the clash; the window shows both. A hit cannot be fired again when it was the blast of a strike or the
burst of an artillery shell, when its battle began before shots were kept, or when the mod data have changed since. The window then says which.

The client gets all this as snapshots (`GroundCombatViews.cs`, made by `GroundCombatProjector`): `GetGroundForces`, `GetGroundClash` and
`ReplayGroundHit`, and `PreviewGroundDesign` for the unit designer. The orders are `RaiseArmyCommand`, `MarchArmyCommand`, `ReinforceArmyCommand`,
`SetArmyPostureCommand`, `SupportGroundBattleCommand`, `BoardShipCommand`, `EmbarkArmyCommand`, `LandTroopsCommand`, `DropPodAssaultCommand`, `SaveGroundDesignCommand`, `SaveGroundGroupCommand`,
`SaveGroundFormationCommand` and `DeleteGroundFormationCommand`. The snapshot of a clash has both sides in full, also what
the enemy never saw; the window leaves that out. The colonies of a body are known to everyone who stands on it.

## The windows

Drawn and clicked in a test without a display (`ArmyTests.Windows.cs`), but not yet played.

- **Ground Forces**, the last button of the function bar (key =), in the panel beside the map. It has four views:
  - *Overview*: battles, colonies and ships fought over, troops aboard ships, and armies. An army is sent to a colony on its body and given a posture, a fleet told to support a battle, and a clash
    that has been fought opens in the playback window.
  - *Map*: a planet unfolded flat, picked from those with a colony or an army of the player's, with colonies, armies, their ways and missions (`GroundFlatMap`).
    The wheel zooms, a drag moves it, a click on an army tells more. *Show on the globe* goes to the planet on the system map; *Map* on an army's card comes here.
  - *Raise*: an army's formations and other groups (60 groups at most), where it goes, and what it costs against what the colony has. The groups can also be for an army that stands there.
  - *Formations*: the player's own [groups and formations](ground-combat-tables.md#groups-and-formations). It takes the whole map area, as the
    designers do.
- **Design**, *Ground Units*: see [designing a unit](ground-combat-tables.md#designing-a-unit), with [the design in 3D](ground-combat-tables.md#the-3d-view).
  *Open Ground Unit Designer* in Ground Forces leads there. *Ground Kit* next to it makes [weapons and engines](ground-kit-templates.md),
  and *Ground Groups* has the builder of *Formations*.
- **Armies on the globe.** On the system map a planet of 48 pixels radius or more, the size from which its colonies are marked, has the faction's armies on it
  (`ArmyGlobeLayer`). An army is the infantry symbol over its place, blue for one's own. Its way over land is a line with arrowheads to the goal, and what it
  is about there hangs under the goal as a round badge; an army that stays has the badge beside it. A broken line is where an army goes when it has
  mustered, straight, as its road is not known yet. The far side of the globe is left out. Both maps draw the same icons (`ArmyMarks`) and move armies by the clock
  (`ArmyTrack`) between answers of the server, which come at most once a second.
- **The missions** (`GroundMission`) are, the first that fits: *In battle*; *Assault* inside a colony; *Muster*; *Withdraw*, by its posture; with the posture Defend *Garrison* when a
  colony of its own is at the goal, else *Defend*; with the posture Attack *Attack* when a hostile colony or a battle it has a side in is at the goal, or when it stands still, else
  *On the march*. A hostile army at the goal is not given away by it.
- **Ground Battle Playback.** The map with the groups' symbols, the time controls, the log and the group picked. The playhead stops on whole
  beats, where the map shows a saved state; between beats the groups glide. The fire shown is that of the beat which begins at the playhead.
  A hit in the log is fired again and opens in the Hit Replay Viewer's 3D X-ray.
- **After action**, the third view of the playback and a button on a battle's card: a row for each group with its strength at the start and end, losses, rounds fired,
  captured, the round that did most, hits, enemies put out and hurt, and what became of it, for the whole battle or one clash. `AfterActionReport` adds it up from the
  saved log, so older battles have it too. A hit counts for the group that the log names as the shooter. What a side did to itself, or a wrecked transport to those in it, is
  in the notes and in nobody's score; strikes from orbit have a row of their own. The log does not tell the dead from those who are down, so both are "out".
  *Spotted only* leaves out the enemy groups that were never seen, and says how many. The [fights inside](ground-combat-interiors.md#the-colony-assault-window) have the same table.
- **The field in 3D**, with the switch *2D map / 3D* over the map. The time controls, the log, the group picked and *Spotted only* are the same. Left drag
  turns the camera, right or middle drag moves it over the field, the wheel zooms. *Overview*, *Low Angle* and *Reset* are views, *Follow* goes with the group
  picked, *Bars* and *Names* are the words over the groups. A round mark under a group is a hit of the beat: a click fires it again, as in the log.
  Heights are 4 times what they are and the figures larger than they are, the more the farther the camera is; the picture says how much. A clash does not
  keep when in a beat a round was fired, so the shots of a beat are spread over it. While the playhead rests on a whole beat they are shown over and over.
  A missile at a roof from orbit is pink and noses over the target, a bunker buster is blue, falls straight and throws up a pillar of earth.
  `GroundScene3D` makes the picture, on the CPU with a depth for each pixel (`GroundRaster3D`), so it is the same without a display.
  While the camera rests the ground is kept, and only the parts of the picture with something else in them are made again.
- **Artillery** is an arc from the guns with shells going along it, and a burst where each one landed. A broken line goes from the forward
  observer to where the fire falls that it directs, also that of ships. An eye over a symbol is a group with an observer. The log says
  "directed by" and by whom, or "without an observer". Of an enemy who fires unseen only the bursts are shown.
- **Transports** with soldiers in them have a row of three heads over their symbol, also in 3D. The sections are not on the map until they get out: then they come out from the vehicles to
  where they stand. The log says who rides in what, why they get out, and who bails out. Of the enemy's transports nobody knows who sits in them.
- **Smoke** lies on the map as grey clouds, with its thickness under the pointer. The log says who lays it and for whom, who hides in it and why, and who is lost from sight in it. A red line is a laser, fainter towards its target the less of it gets there. An arrow
  from above is a missile that comes down on a roof, and one from orbit has its aim point written beside it.
- **Spotted only or All units**, at the top of the playback. *Spotted only* is what it opens with: an enemy group is on the map from the beat
  in which one's own side first spots it, or from the moment in it when [its fire gives it away](ground-combat-clash.md#given-away-by-fire). Out of sight it stays, faint, where it was last seen. The log leaves out what the enemy did unseen,
  and calls one who fires unseen "an unseen enemy". Who has no side in the battle, as the Space Master, always sees all.
- **Forwards or back.** Each army falls back to the edge it came over, so the two sides retreat opposite ways. An advance after a retreating
  enemy goes the same way on the map as he does, which looked as if both sides fled together. So the edges have a band in the side's colour
  with the armies' names, and each group shows what it does in the beat: a solid trail with one arrowhead for an advance and two for a
  pursuit, a broken pale one for a withdrawal, a broken amber one for a rout. The inspector and the log give the direction too. A group
  pursues when it advances and the nearest enemy that its side sees is going back (`ClashPlayback.Motions`); it is no order of its own.
- **Colony Assault**, or **Ship Boarding**. The [fight inside](ground-combat-interiors.md#the-colony-assault-window) a colony's building or a ship.
- **For the Space Master**, on the SM toolbar: a test enemy (`TestGroundWar`), who founds a camp some 500 km from the player's largest colony
  and sends an army against it, and the Free armies switch, which is also in the Ground Forces panel.

## The Ground Combat Test start

`GameData/scenarios/ground-combat-test`: pick *Ground Combat Test* in the scenario list of New game. `GroundCombatTestStart`
sets it up: on Earth the player's 1st Army has met the Dune Army and fought one clash. The next opens in ten minutes, and fresh armies of
both sides arrive 20 minutes into it. A ship with a railgun stands by to support the battle. Armies are free in this start. The 1st Army has a
battery of howitzers, the 2nd a self-propelled one, and each two forward observer teams. The Dune Army has howitzers without observers, but with smoke shells
for the two laser sections that the 1st Army has beside a guided missile team. Two squads of armoured troop carriers bring up those two sections and two of rifles.
A ship told to support the battle comes over about 50 minutes into the clash, when the observers have the enemy's fresh army in sight.

The armies of both sides have full tanks when they reach the battle, although the road there is twice as long as those last. The Dune Front keeps a Dune Guard at its
colony, 4 rifle sections and 5 tank squads: with less it counts itself [outmatched](#computer-factions-on-land), and calls its armies back from the battle.

On the Moon the player's Moon Company stands before the Dune Front's dome, and [storms it](ground-combat-interiors.md#assaults-on-colonies) in the first
seconds after the clock starts. The fight takes 5 to 6 minutes of the game; *Watch it live* is in the Ground Forces panel.

The ship that supports the battle, Rolling Thunder, has five assault sections and a rifle section aboard. The Dune Front's Sand Viper, a gunship with five
rifle sections, flies some 50 km ahead of it. *Board Ship*, under *Troops aboard ships* in the panel, [sends them across](ground-combat-interiors.md#boarding-ships):
six minutes, and about three more until it is decided.

Rolling Thunder has 12 ground attack missiles too: pick what they are aimed at beside *Support Ground Battle*. Its troops can also land or drop on Earth, and the Home
Guard at the player's colony can go [up to it](ground-combat-planetfall.md).

The code is in `Pulsar4X.Client/Interface/GroundCombat/`. `GroundClashPlayer` has the playhead and what is on the map under it, and needs no
window to be tested.

## Saving

Everything is saved, also in an open window, with a ship firing, rounds in flight and strikes waiting. The battle is packed text inside the
save (`GroundBattleJson`). It keeps the duel tables it has drawn from, so changed mod data do not alter a battle under way. All chance comes
from the battle's seed. Tests D5 and D6 compare saved with unsaved games, and one long step with many short ones.

## Acceptance, 24 December 2026

Seeds 1 to 200, the same forces as for one clash:

| Test | Target | Result |
|---|---|---|
| D1 length | an even battle lasts 3 to 6 clashes in the median | 4 |
| D2 supply cut on day 1 | wins at least 15 points less | 26.5 % against 48.0 % |
| D3 a second army on day 2 | from its own edge, in its beat, at least 10 points more | north edge, beat 12, 95.0 % against 48.0 % |
| D4 one ship in support | under 20 % of losses; 5 to 20 points | 0.8 %; 0.5 points, **not met** |
| D5 saving | the same reports | the same |
| D6 one ten-day step or ten of a day | the same | the same |
| E1 playback to the end | the positions and member counts saved | the same |
| E2 a logged hit fired again | the logged result, also after saving and loading | the same |

**D2 since 31 December 2026.** There is no supply route to cut any more. The test gives Red half its rounds and empty trucks, and all else as usual: it wins 10.5 % against 51.5 %. The median battle lasts 3 clashes.

## Not done

- Vehicles that bring supplies from a base to the front. They would unload into the groups' stock, and nothing else changes: `GroundArmies.FillUp` in a battle, `GroundFuel.Day` on the map.
- Disbanding an army, and getting its people back. Its running costs.
- Reinforcing an army at home after a battle.
- Ships changing orbit to support a battle, or holding fire while their rounds would come in too flat to matter.
- Beams from orbit, and the limit on aimed shots.
- The heat of the guns: ships have no heat store yet, only power.
