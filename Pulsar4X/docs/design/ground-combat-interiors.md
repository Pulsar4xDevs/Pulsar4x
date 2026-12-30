# Ground combat inside ships and buildings

One set of rules for fights from room to room in a colony's facilities, a building or a ship. [Assaults on colonies](#assaults-on-colonies) and
[boarding of ships](#boarding-ships) use them. Code: `GameEngine/GroundCombat/Interior*.cs`. Numbers: `GroundCombatRules.Interior` in `GameData/basemod/groundCombat.json`.
Tests: `Pulsar4X.Tests/GroundCombat/InteriorTests.cs`, `InteriorFireTests.cs` and `InteriorShipTests.cs`, for colonies `ArmyTests.Assaults.cs` and `ColonyLayoutAssaultTests.cs`, and for boarding
`ShipBoardingTests.cs` and `ShipBoardingWindowTests.cs`.

| File | What it has |
|---|---|
| `InteriorMap.cs` | Rooms, doors and walls, and the air in each room |
| `InteriorMaps.cs` | Makes the map from a colony's facilities, a building's plan or a live ship, and sets charges off in the live ship |
| `InteriorAtmosphere.cs` | Air that goes out or in, smoke and fire |
| `InteriorFight.cs` | The state of a fight, what is logged, and `InteriorFightDB`, which saves it on the ship or building |
| `InteriorClash.cs` | The fight, beat by beat |
| `ColonyAssaults.cs` | Who goes into a colony, the fight on the game's clock, and its end |
| `ColonyRuins.cs` | What a fight leaves broken, and its repair |
| `ColonyCapture.cs` | A colony that changes hands, and its occupation |
| `ShipBoarding.cs` | Troops aboard ships, their way to another ship, the fight in it on the game's clock, and its end |
| `BoardShipOrder.cs` | The order *Board Ship*, with why it was refused |
| `ShipCapture.cs` | A ship that changes hands |

## The map

- A **room** has a volume, cover, its air (oxygen, inert gas and poison by partial pressure, and smoke), a fire of 0 to 100, and perhaps holes that
  leak. Some rooms are objectives.
- A **passage** joins two rooms, or a room and the outside. A *door* is open, closed, locked or breached. A *bulkhead* is a wall: whole or breached.
  Both have hit points. Defenders have the keys of every door.
- **Colonies** give their facilities as `ColonyLayoutBuilder` lays them out (`InteriorMaps.OfColony`; the `Colony...` numbers).
  - Each lot is a room, where it stands and as large as it is. Above 16 lots the closest are made one room ("Refinery and 1 more"), objectives last.
    The volume is 30 % of what the lot encloses, 50 to 20,000 m³. Cover goes by kind: 60 % between machines and stores, 20 % on fields and pads.
  - The shortest set of doors joins them all. Other neighbours, no more than a road apart, have a door between them where people can breathe
    outside, and a wall where they cannot.
  - A room with a side that nothing stands before has a way in from outside. An objective has only a wall there, unless nothing else has a door.
  - In air that cannot be breathed the inner doors are shut and the outer ones locked, so the colony holds its air until something is blown in. In good air inner
    doors stand open and outer ones are shut. The doors of objectives are always locked.
  - The objectives are the lots of the kinds admin, command, control, academy and habitat; without any it is the largest lot.
- **Buildings** are what a colony without facilities is fought over in: `GroundStructure` entries of the mod data, `habitat-dome`, `command-bunker` and `hab-block`. `"outside"` in a passage is
  the world outside.
- **Ships** give their live components. Each internal component large enough is a room. The shortest set of doors joins them all, other close pairs have
  a bulkhead between them, and the hull is round the outermost, with one hatch. The bridges are the objectives; without one it is the room with the most
  crew places. A damaged component has weaker doors, and a room at an armour plate with a hole has no air.

## A beat

A beat is 30 seconds. After 120 beats (an hour) the defenders have held.

1. **Charges** set in the beat before go off.
2. **Each group decides**, all from the same picture, and then all act. Attackers take the shortest way to an objective that they do not hold. They open what is
   closed and set charges at what is locked. They storm a room when its defenders are suppressed or half as many, and otherwise throw a charge
   in or shoot through the doorway. Defenders stay, and take back an objective that is lost.
3. **Shooting.** What a hit does comes from the [duel tables](ground-combat-tables.md). In one room hits come from any side, through a doorway from ahead.
   Few can shoot through a door at once. Smoke, cover and suppression lower the chance to hit; whoever has just come in is easier to hit.
   The pellets of a cartridge of [buckshot](ground-kit-templates.md#small-arms) hit the same man, nearly all of them in one room.
   Lasers [lose their power](ground-combat-clash.md#lasers-and-smoke) in smoke on top of that: the thicker of the two rooms counts.
   - A group fires at the enemy group that the fewest shoot at so far, for each of its people. Among equals chance decides.
   - All fire at once: whoever was alive before the first round fires all of theirs, also when hit meanwhile. The rounds of each gun are spread evenly over
     the beat, whichever group it is of, so kills do not go by the ids of the groups.
   - Nobody shoots at the fallen. When all of a group are down, the rest of the rounds go to another enemy group in the same room. When nobody stands
     there, they are not fired and stay in the ammunition. The next beat is for other rooms.
4. **Air and fire.**
5. **Suppression and morale**, by the rules of the [clash](ground-combat-clash.md), [medics](ground-combat-clash.md#medics-and-mechanics) included. A routing group runs. With an enemy in the room and
   no way out it surrenders.

The attackers win with every objective in their hands. The defenders win when no attacker is left who fights.

**Repeatable.** Every group has its own random stream for each beat, and no result depends on the order of the groups. Who chooses a target first is drawn
from the seed of the beat. All state is in `InteriorFight`, so a
fight saved at any beat goes on exactly as it would have.

## Shells that burst inside

A weapon that soldiers carry can have high-explosive and fragmentation shells, such as a launcher of 20 mm or more from the kit designer.

- **A burst hits everybody who still stands in the group it is fired at by chance**, each at most once by a fragment and once by the blast. What it does to a group spread over 30 m in the open, it does to one crowded on the
  floor of the room, so far more. Cover helps. Fragments draw from the duel table of `shell-fragment`; the blast goes past armour, and puts out or
  wounds as a thrown charge does (`ChargeOutShare`).
- **The walls add to the blast only**: three times as much in rooms up to 300 m³ (`EnclosedBlast`, `EnclosedUpToM3`), and in larger ones less, so that a hall is nearly the open.
- **Nobody hits their own side with a shell**, also when friends are in the room. Breaching charges still hurt whoever is in the room.
- **Which round**: the one that can be expected to do most to that target there, by its hits, fragments and blast, of those that are left. That is
  high explosive in a small room or against body armour, and fragmentation in a hall. Smoke shells are not fired at people.

## Breaching charges

A design with a `breaching-kit` has two charges of 0.5 kg. Each takes 140 hit points off a door or wall. They are thin cutting frames: there is
no jet that reaches the room behind. A mod can give a charge one (`JetDepthMm`), and then it goes through what stands behind the door too.

- **Pulsar's hit points decide about doors and walls on every damage engine**, so a fight has the same rules everywhere.
- **In a ship the charge also goes off in the live ship** (`InteriorMaps.BlastsOn`, contract 1.12.0's `InsideDetonation`), never in a copy. It
  damages components for good. New holes in the hull leak the air of the nearest room, a large one opens the wall, the doors of a
  destroyed component are gone, and a ship that is wrecked ends the fight. An engine without `DamageCaps.Interiors` gives way to Simple.
- **Boarders want the ship whole.** They throw no charge into an objective, and take a way up to 10 rooms longer (`ObjectiveWallCost`) before they
  blow in its wall. On DamageSim3D 1.5 kg at the hull of a small bridge can wreck the ship; 0.5 kg at its door leaves the bridge a third of its health.
- A building has no scene in the damage engine yet. DamageSim3D takes one (`SceneKind.Interior` with an `Environment`) when it is wanted.

## Air

Air goes from the higher pressure to the lower through every opening, in ten steps a beat, and takes its gases and smoke along. Between two
rooms nothing is lost. The outside never changes.

- **Into a vacuum** a dome of 30,000 m³ with a hole of 8 m² loses four fifths of its air in half a minute. Fires go out below 12 kPa of oxygen.
- **On a dense world the air comes in**, with its poison and its pressure. `InteriorAtmosphere.Of` reads the body's own atmosphere.
- An open door shuts itself at a difference of 5 kPa.
- Whoever has no `sealed-suit` drops in a vacuum (70 % a beat), above 1,000 kPa (50 %) and in air that cannot be breathed (15 %), and does not
  go there. A wounded person's suit has a hole.

## Assaults on colonies

An army with orders to attack that stands within 5 km of a hostile colony goes in, with every other army of its faction there that has such orders.
A garrison on *Defend* has some of its army in [positions outside](ground-combat-battle.md#positions-outside-a-colony), and nobody goes in before those are beaten; the others are inside. One on *Attack* is fought [outside](ground-combat-battle.md#garrisons-and-sallies) first. The numbers are `Assault` and `Occupation` in the `GroundCombatRules`.

- **Where**: in the colony's facilities as they are laid out when the fight begins (`InteriorFightDB.StructureId` is `colony-layout`). Outside is the body's own
  air. A colony without facilities is one building, the first entry of `Assault.Structures` that fits: a `habitat-dome` where the air cannot be
  breathed and a `hab-block` where it can.
- **Who defends**: the armies of the colony's faction there, also those just beaten outside and those still mustering, then the trained soldiers in its barracks, and a militia of one rifle section for each 2,500
  people, 1 to 6 of them. They hold the objectives first. The militia does not take up arms for an occupier.
- **The barracks** (`AssaultParty.Barracks`): all trained soldiers who are in no army fight as rifle sections, for the player and for computer factions, as many as fit under `MostGroupsPerSide` (60 groups with the armies). Until it is over they
  are still counted in the pool, but no army can be raised from them (`GroundTraining.ReadySoldiers`). When the base holds, the pool has lost those whom an army would have lost: half of the wounded come back.
- **Who goes in**: people who are neither broken nor running. Vehicles wait outside with the army. The living soldiers of a group that has both get out and
  go in (`ColonyAssaults.Fit`), and at the end they are one group again (`Parked`, `Rejoined`): the vehicles keep their fuel, supplies and ammunition, the
  morale is that of the soldiers. When nobody comes back the army still has the vehicles. Where the air is bad everybody gets a sealed suit
  (`GarrisonHasSuits`, `AttackersHaveSuits`), and each attacking group without charges gets two.
- **An army that stands idle** before a colony that it could assault goes in after a load (`GroundArmies.AfterLoad`), on a new order to march there, or, on *Attack*, once it is fit to (looked at each day, `GroundFuel.Day`).
- **The clock.** `ColonyAssaultProcessor` fights two beats at the end of each minute of the game, on booked interrupts. An army in an assault neither
  marches nor joins a battle, and a new posture counts when it is over.
- **The end.** The survivors are back in their armies, the hurt are carried off as after a clash, and those of the beaten side who surrendered stay prisoners: the victor's faction has them in
  `SalvageFactionDB.Prisoners`, whichever side won. Militia who are led away leave the colony's population; those who hold it stay in it. The attackers
  then defend what they took, or, beaten, stay outside for a day; another try needs a new order. Beaten attackers [without a home](ground-combat-battle.md#home-and-armies-without-one) are prisoners. A garrison that lost goes to the nearest colony its
  faction has that land leads to, or lays down its arms, the crews of its vehicles too. One that still mustered goes on with that when the base has held; when it has not it is ready at once, and leaves like the others.

### Capture

`ColonyCapture.Take` hands over the colony with its installations, stock, people, labs and officers' posts. Its queues of production, building and research,
its trade rules and its freight orders were the old owner's plans, and are gone. So are its soldiers: whoever of the barracks survives the assault is a prisoner, and who did not fight or was in training is a civilian again
(`GroundTraining.SendHome`). The new owner trains his own.

### Occupation

`ColonyOccupationDB` has control from 0 to 100, beginning at 40; unrest is what is missing. With a garrison of 3 people for every 1,000 (5 to 500), control
grows by 2 a day; with none it falls by 4, and in between by its share. Industry, mines and labs do between 25 % and all of the usual, by control.
At 100 the occupation is over. At 0 the people rise and the colony goes back to its former owner. Only fit people of armies at the colony count,
and of those who fight a battle within `NearColonyKm` (10 km) of it: a garrison that defends its colony in the open still holds it. It is the rule by which [an army is garrisoned](ground-combat-battle.md#garrisons-and-sallies).

### Ruins

`ColonyRuinsDB` keeps the facilities as the fight left them: holes, broken doors, leaks, wrecked rooms and the air. The next assault is fought in it. The colony
repairs 60 hit points, 1 m² of leaks and 5 points of a wrecked room each day, the outside first, and a room that is tight again gets its air back.
When all is whole the blob is taken off.

What the colony builds or loses meanwhile changes the map: damage stays with the facilities that are still there, by their slot. Ruins of a building of the
data, from an older save, are fought over and repaired as that building, and after that it is the facilities.

### The Colony Assault window

`GroundSiegeWindow`, opened from *Ground Forces* or the playback of the battle outside. It draws `GroundInteriorView`, which `GroundInteriorProjector` makes:
the rooms where the plan has them, in the colour of their air, doors and walls by state, the groups of both sides, charges, shots, fires and air that rushes out.

- *The fight* follows an assault that goes on, and plays back one that is over, beat by beat, with its log in words. It is kept until the next.
- *After action* tells what each group did and what it cost, as [after a battle](ground-combat-battle.md#the-windows), also of boardings: with who surrendered, the doors
  and walls each group blew in, and who stayed outside (`InteriorFightDB.StayedOutside`; a fight from before that was kept does not list groups of vehicles only).
- *As it is now* shows the ruins and how far the repairs are, beside control and the garrison. It is not there when the colony has built or lost
  facilities since the fight.
- Both sides see the whole colony. A faction that was not in the fight and does not own the colony sees none of it.

Facilities are laid out by `ShipPlan`, as the rooms of a [ship](#boarding-ships) are, without a hull: north up, in the order in which they stand, and each large
enough for a name in two lines and a group. That is not to scale, as a colony can have a battery of 6 m beside farms of kilometres. A facility
that runs along several others is drawn along all of them, so that the ways between them are short.

`InteriorLayout` and `InteriorPlayer` need no window. `GroundSiegePreviews`, an explicit test, saves pictures of all of it in the folder for temporary files,
and `ColonyLayoutAssaultTests.Draw` of some colonies.

### The fight in 3D

The switch *2D plan / 3D* over the picture, in this window and in *Ship Boarding*, shows the same moment with the roofs off: `InteriorField3D` with an
`InteriorScene3D`. It opens with the plan, as the playback of a battle outside opens with its map. The time controls, the log and *As it is now* are the same.
Camera, raster, figures and fire are those of the [field in 3D](ground-combat-battle.md#playback): what both need is in `GroundPainter3D`.

- **Places** are those of the plan (`InteriorLayout`, on a sheet of 1,000 by 620, more for over 18 rooms), so both pictures always agree. Rooms are therefore not to
  scale, and people are drawn larger than they are; the picture says so.
- **Cut open.** Walls are knee-high all round, and full height only where one looks at them from inside: the near ones never hide a room. What stands
  along a room's north wall is cut down when one looks from the north.
- **Decks.** All rooms of a ship are on one deck, as on the plan. Of two that stand one above the other in the design the upper one is raised, and the way to it
  is a ramp.
- **A ship** has its hull's outline as a deck with a shell round it, what stands on the hull, nozzles behind its engines, and stars. Without its design it is a
  bare deck. Boarders wait on a craft alongside.
- **A colony** has ground and sky by the air outside, pavement round its buildings, streets between them, and small craters where there is no air.
- **Rooms** show what they are for, along the north wall, where the plan has the name and so no group stands: screens, bunks, tanks, reactors, guns; blocks of
  flats, cooling towers, halls with stacks, crops, containers, headframes. This is `InteriorRoomView.Kind`: the kind of a facility's lot, or the role of a ship's
  component. It is read from the ship or colony as it is now and not saved with the fight; without it the room's name decides, and else there are cabinets.
- **Cover** (`InteriorRoomView.Cover`) is crates and low walls on the open floor, the more the higher it is, never where a group stands or goes, and crates before
  defenders. It shows how much there is; where it stands means nothing to the rules.
- **States.** The floor has the colour of the air and an edge in the colour of who holds the room, and gets black with damage. Doors are green when open, pale when
  closed, amber when locked. What was blown in is a jagged hole with debris; a whole wall is only a wall. Smoke, fires and air that rushes out are as
  thick or strong as on the plan. A flag marks an objective.
- **People.** One figure is one fit person, up to ten in a group; they are thinned out in proportion above that. Those who have fallen stay where their group was, those who
  gave up are pale, and those pinned (suppression from 70) lie down. A group that has fired a laser has one.
- **A beat** is shown in the order in which it is fought: charges go off, groups go through the door between their rooms (from outside round the ship or
  colony), and then they shoot, through the doorway when they are in different rooms. At most eight rounds are drawn for a group's fire, with the hits in proportion. While
  the playhead rests on a beat the fire of the one before is repeated.
- **Controls.** Left button turns, right or middle button moves, the wheel goes nearer; *Overview*, *Reset*, *Close Up* (the group picked, or the fighting),
  *Follow*, *Bars* (how many are fit, and how hard they are pressed) and *Names*. A click picks a group. Tooltips are those of the plan.

It only reads the view and changes nothing in the game. Old saves need nothing new. `InteriorScene3DTests` has the checks, and its explicit `Draw` saves pictures (`interior-3d-*.png`) in the
folder for temporary files.

## Boarding ships

Ground troops can be aboard a ship (`ShipTroopsDB`); [planetfall](ground-combat-planetfall.md) has how they get there and down again. They defend it, and the order *Board Ship* (`BoardShipCommand`) sends all that are fit across to a
hostile ship. The numbers are `Boarding` in the `GroundCombatRules`.

- **Who can be boarded**: a hostile ship in sight, within 1,000 km and 200 m/s of delta-v, when neither ship is in warp or fought over, and the
  target has a room to fight in. A living creature cannot. The refusal says which of these it is.
- **The way across** takes 6 minutes. If the target cannot be boarded any more by then, the party turns back.
- **Vehicles stay aboard** their own ship, on either side. Soldiers who come back to it are one group with theirs again (`GroupState.SplitId`); those who stay on
  a prize are a group without vehicles.
- **Who defends**: the troops aboard, and 30 % of the crew in rifle sections, 6 at most. They hold the bridge first. Everybody has a sealed suit.
- **The clock.** `ShipBoardingProcessor` fights two beats at the end of each minute of the game, on booked interrupts.
- **It is the live ship, never a copy.** Before each step the ship's damage is brought up to date (`DamageService.BringUpToDate`) and the rooms with it
  (`InteriorMaps.Refreshed`): a plate that was shot through lets the air out, a damaged component has weaker doors and burns if a fire did it, and a
  component that is gone takes everybody in it along. The other way round, charges go off in the ship itself (`InteriorMaps.BlastsOn`), and what a fire
  wrecks of a room in a beat its component loses in health (`InteriorRoom.Burnt`). All of it stays when the fight is over.
- **The boarders win** when they hold the bridge. The ship is theirs, in a fleet of its own and named "Prize ...", with its damage and its holds
  (`ShipCapture.Take`). Its orders, goals, targets and support of battles are gone, and its old fleet has a new flagship. Its captain, crew and
  troops are prisoners. The boarders stay aboard, and their ship gives a prize crew: as many as claim a wreck, at most half of its own.
- **The defenders win** when no boarder is left who fights. Those who can go back to their ship; those who surrendered, and all when it is gone, are prisoners.
- **The ship is destroyed**, by whatever: the fight ends at once (`ShipBoarding.ShipLost`). Boarders who were still outside get back; the others are lost.

*Troops aboard ships* in the Ground Forces panel gives the order. The window of the colony assaults shows the fight, live or played back, as *Ship
Boarding*, in the plan of the ship's design: seen from above as in the Ship Designer, but turned so that the bow is to the right and port at the top.
`GroundInteriorProjector.DesignOf` takes the places and sizes of the rooms, the hull's outline and what stands on it from the design's `ShipLayout`,
so nothing more is saved with a fight. `ShipPlan` lays them out:

- Rooms are to scale, but never too small for a name and a group; the ship is drawn up to 1.8 times as wide as it is, as most are long and thin.
- Rooms that would then lie over one another are pushed apart, and never past each other: the order from stern to bow and from port to starboard
  stays. Of two that stand one above the other the upper one is nearer the top, and both have a mark (a triangle that points up or down).
- The hull goes along with its rooms, and is widened where they need it.
- Hull walls and hatches are drawn in the hull, and a way between rooms with another in between goes round that.
- In a picture too narrow for all rooms one after another, neighbours stand beside each other (40 rooms at 790 pixels do; at that size a way can
  lead over a room). When the design no longer has all of the rooms, they stand where the fight has them, without a hull.

`ShipBoardingWindowTests.Draw` and `DrawDesigns`, explicit tests, save pictures.

## How it comes out

Out of 12 assaults on two armoured rifle sections, in good air, on Simple's tables (`InteriorTests.EveryFightEnds_AndNumbersCount` prints them):

| Attackers (sections of ten) | Dome | Bunker | Hab block |
|---|---|---|---|
| 1 | 5 | 5 | 2 |
| 3 | 12 | 12 | 12 |

A garrison without suits loses to the vacuum before it loses to the attackers.

## Known limits

- Only people fight inside. Vehicles are refused.
- The damage that a colony's facilities have from strikes does not weaken their doors, and a fight in them does not damage the installations.
- Fire does not spread from room to room, and nobody puts it out.
- Nobody repairs a door or a wall during the fight.
- Fights are short when the attackers are many: 70 against a militia of 60 take a dome in 9 to 12 beats.
- Toxic gas below 2 kPa does no harm, whichever gas it is.
- A ship has one deck: its rooms are where its components are on the plan.
- A crew is small, so without troops aboard a ship is lost to a few sections. One ship can board another at a time.
- The defenders stay at their posts, so boarders who break in next to the bridge meet few of them.
