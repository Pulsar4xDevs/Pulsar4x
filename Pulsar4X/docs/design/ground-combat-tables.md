# Ground combat tables

How Pulsar4X finds out what one hit does to a soldier or vehicle. This is the base of ground combat (slice 1). The
[clash](ground-combat-clash.md) draws from it. Code: `GameEngine/GroundCombat/`. Data: `GameData/basemod/groundCombat.json` and the materials in
`particleMaterials.json`. Tests: `Pulsar4X.Tests/GroundCombat/`.

## From design to table

1. A **ground design** is a list of selected components, plus a species for a soldier.
2. `GroundSceneBuilder` turns it into a scene for the damage engine.
3. `DuelTableSampler` fires a round at the scene from each side, at three speeds, and counts what happened.
4. `DuelTables` keeps the tables made so far, in memory.

A battle then draws one result from the table for each hit, which costs almost nothing.

## Data types

| Type | What it is |
|---|---|
| `BodyPlan` | A species' body: shape, skin, parts with hit points, and the areas that armour can be worn on. It names its species; a species no body plan names cannot raise infantry |
| `GroundRound` | Calibre, mass, speed and material of what flies |
| `GroundComponent` | Something to select: Hull, WornArmour, Engine, RunningGear, Gun, Ammunition, Crew, Cargo, Equipment (and Sensor, from before there was Equipment) |
| `GroundDesign` | The list of components |
| `GroundGroup` | How many of each design fight as one group (for the clash). The designs may differ |
| `GroundFormation` | How many of which groups, and of which other formations: a company, a battalion, an army |
| `GroundStructure` | The rooms, doors and walls of a building that is [fought over from inside](ground-combat-interiors.md) |
| `GroundCombatRules` | Every tunable number. There are no values for them in code: without this entry ground combat stops with an error |

The body plan is its own type, not a field of the species, because the species are scenario data and the body belongs in the base mod.

## Placement

The player picks components; Pulsar places them. The rules are all in `GroundPlacer`:

- Components go in the order they were selected, at their real size.
- Each goes in the first of the hull's bays that takes its kind and has room.
- A bay fills from its front: across, then the next row back, then the next layer up. Rows stand centred.
- What does not fit is an error that names the component.

That is for a hull with bays, which only games from before 28 December 2026 have. The hull of a vehicle is now [wrapped round its parts](#hulls), and the
player can move them.

Worn armour goes over a soldier's skin in the order selected, the first outermost. A soldier's weapon and ammunition are not in the scene: an arm lost is
the weapon lost.

The game data have a few basic designs to begin with, and the player makes the rest: `rifle-soldier`, `supply-truck`, `troop-carrier`, `tank`,
`self-propelled-howitzer`, `anti-air-vehicle`, `fighter-jet` and `attack-jet`. A vehicle or aircraft of the game data lists its parts and a `CustomHull` with
materials, plates and gun layout; `ModLoader` has its hull made (`GroundCustomHull.MakeStock`). `StarterRosterTests` checks them, and the groups and formations of them.

## Designing a unit

The player makes designs of their own from the same components (`GroundDesigner`; *Ground Units* on the
Design screen), and [weapons and engines of their own](ground-kit-templates.md) for them. A saved design
goes into [groups and formations](#groups-and-formations), and those into an army.

- It goes into the game's own copy of the mod data, which is saved with the game, under `design-<faction>-<number>`. `OwnerFactionId` keeps
  them from other factions.
- One saved under the name of one's own [overwrites it](ground-kit-templates.md#overwriting). Battles and old reports name their designs, so an old one that is in use stays as it was, off the lists.
- The parts of a vehicle are arranged by what they are, whatever order they were picked in. A soldier's
  armour goes on in the order picked, the last one outermost.
- `GroundDesigner.Problem` says in a sentence what is wrong with a design. A vehicle has a crew, and one main gun and one machine gun
  at most. A soldier has one weapon, or none with the gear of a medic or a mechanic. A component without a size is one for soldiers.
- **Ammunition comes with the gun**, and a slider for each kind sets how much. A gun's `StandardLoad` lists its boxes, and
  they all go in (`GroundDesigner.Draft`). A design that lists ammunition for a gun keeps just that, so what the sliders say is saved as
  components like any other. While one is on the table, `GroundDesignSpec.AmmoPickedFor` names the guns whose sliders were moved: one of those with
  nothing in it stays empty, and cannot be saved. The designer shows rounds, weight, space and beats of steady fire (`GroundAmmoView`).
- **Parts are adjusted on the unit**: tracks, wheels, wings, the posture of the crew, benches, supplies, ammunition, optics and worn armour have [settings of their own](ground-kit-templates.md#parts-adjusted-on-the-unit), and [technology](ground-kit-templates.md#technology-for-the-rest) improves the gear that has none.
- A vehicle's hull grows round its ammunition, of which the sliders offer up to 40 packs of a kind. What a soldier has on top of the standard load counts towards the 25 kg of equipment below, by
  weight only. A soldier is no slower for it, since all on foot go at one speed.
- **Equipment** is one list of items that any unit can take along. What an item does is in its data, and one can do several:

  | Item | For | Spots (`SpotsShare`) | Directs fire (`Observer`) | Supply points (`SupplyPoints`) | Weight |
  |---|---|---|---|---|---|
  | Field glasses | soldier | 130 % | | | 1 kg |
  | Forward observer kit | soldier | 140 % | yes | | 9 kg |
  | Supply pack | soldier | | | 20 | 20 kg |
  | Ration pack | soldier | | | | 8 kg (2 to 24) |
  | Commander's periscope | vehicle | 125 % | | | 30 kg |
  | Scout optics | vehicle | 170 % | | | 120 kg |
  | Fire-direction suite | vehicle | 150 % | yes | | 200 kg |
  | Supply rack | vehicle | | | 150 | 150 kg |
  | Supply crate | vehicle | | | 400 | 400 kg |
  | Ration box | vehicle | | | | 60 kg (10 to 600) |

  A **ration pack** and a **ration box** hold food and water (`RationsKg`), which [only people use](ground-combat-battle.md#rations-taken-along). A unit has at most one of them, with a slider for how much. They weigh what is in them. A person needs 2 kg a day at rest or riding and 4 kg marching on foot,
  so the usual pack lasts a soldier 4 days or 2, and the usual box a crew of 4 for 7.5. The stats say it in days for the unit. Neither is supplies: a tank with a ration box still fights as a tank, and a vehicle with nothing else is not a unit. An aircraft cannot have one, its crew eats at the base. No stock design has any.

  Smoke grenades (soldier, 0.6 kg) and smoke dischargers (vehicle, 40 kg) let a unit [hide itself](ground-combat-clash.md#who-lays-smoke-and-when): `SelfSmokeRound` is the smoke, and `SelfSmokeCharges` how much of
  it there is. Dischargers are `Outside`: they take no room in the hull and are not in the shape that is shot at, and a vehicle has one set of them. An item with `SmokeSeeThrough` would be a
  [thermal sight](ground-combat-clash.md#thermal-sights-and-smoke-that-hides-heat); the optics and sensors can be given one.

  A soldier can also take a breaching kit (6 kg): two charges for doors and walls, in [fights inside](ground-combat-interiors.md). A sealed suit
  is worn like armour and keeps its own air there. A soldier takes at most 2 items and 25 kg of them (`Raising.MostItemsOnPerson`, `MostItemKgOnPerson`). A vehicle takes any number,
  and its hull grows.
- **Medics and mechanics** are units with the gear for it, and need no gun. `MedicalCare` is how many people one can look after, `RepairSkill` how many
  vehicles: a medical kit (soldier, 8 kg) 5 people, a field hospital (vehicle, 600 kg) 25, a field toolkit (soldier, 15 kg) 1 vehicle, a recovery rig
  (vehicle, 1.2 t) 4. What they do: [in a clash](ground-combat-clash.md#medics-and-mechanics) and [after it](ground-combat-battle.md#between-clashes).
- **Supplies.** A round or fuel handed over takes a supply point for each kilogram it weighs. A unit without a gun that carries supplies goes to who
  needs them, as the truck does.
- **Seats.** A `Cargo` component with `Seats` carries [soldiers](ground-combat-clash.md#transports): the bench of the game data has 5, and can be set to 2 to 10. A vehicle needs a gun,
  supplies, seats, a vehicle deck or the gear of a medic or a mechanic, and the stats count its passengers.
- **Spotting.** The stats give how visible the unit is, from how far a plain eye sees it, and how far it sees itself, by the rules of
  the [clash](ground-combat-clash.md#spotting).
- The stats come from the data. The test fire reads the duel tables, and makes them when they are new. Its one *Fire* button, in the
  tab *Test Fire*, also shows a shot in the picture.

Some components need [research](ground-kit-templates.md#what-needs-research), and research makes others better. To add one, write a `GroundComponent` in the mod data. There are
tank guns of 30, 75 and 105 mm, and for soldiers a rifle, a light machine gun, and armour by where it is worn: two helmets on the
skull, vests on chest and belly (one of them on the arms too), hard plates on the chest (the heaviest with plates on the arms), and guards and plates for the arms, hips and legs.

**Armour on an area of the body.** A body plan cuts the body into areas (`Areas`). A human's, by height above the feet:
head 1.68 to 1.80 m, face and neck with the top of the shoulders 1.42 to 1.68, chest 1.05 to 1.42, belly 0.95 to 1.05, arms 0.85 to 1.42, and legs with the hips below 0.95.
An area is one or more stretches of the body's length, each with the sides of it that belong to the area. So the arms are the sides of the stretch whose front and
back are chest and belly. Stretches begin and end at the body's `Stations`, because DamageSim3D armours whole facets. A worn layer that names an `Area` is on that area only, and one with `Zones` as well only on those sides of it. A layer
without an area is on its zones over the whole length of the body, as a uniform is.
A saved game keeps the body plan and the armour it was started with.

One hit of a rifle with [lead ball](ground-kit-templates.md#small-arms) from ahead, share of the hits, each over the uniform. Chest and rifle plates are 6 mm and limb
plates 5 mm. Measured on DamageSim3D 0.13.0 (`DuelTableTests.ArmourOnAnArea_SavesWhatIsBehindIt` prints it):

| Worn | Out of the fight | Cannot walk | Hurt or worse |
|---|---|---|---|
| Uniform only | 14 % | 29 % | 75 % |
| Chest plates | 3 % | 30 % | 53 % |
| Limb plates | 14 % | 0 % | 33 % |
| Rifle plates | 3 % | 30 % | 52 % |

- **Designed for.** In the bar on top the player picks a planet or moon (`GroundWorlds`): the faction's homeworld first, then its other worlds, an Earth-like
  world, a moon without air, and all it knows with solid ground. The section "On ..." says how the design does there. An aircraft: whether it flies, what it lifts
  against its weight, its munitions, radius, speed and air. A vehicle: weight, power to weight, ground pressure (estimated from the size of its tracks and
  wheels) and whether its engine gets oxygen. It is a preview only: it is not saved, and changes no battle. Battles use gravity for aircraft and falling
  shells; for vehicles the oxygen counts, and [ground pressure](ground-kit-templates.md#parts-adjusted-on-the-unit) as on Earth, not gravity, and the stats say so.

### Hulls

Every vehicle and aircraft has a hull of its own. The player picks parts and how many, `GroundHullLayout` arranges them, the player moves what
they like, and `GroundHullWrap` puts the armour round it. In code and data it is called a custom hull. A new vehicle begins with medium armour, a new aircraft with a skin of 1.2 mm of steel.

- **Arranging.** Tracks and wheels low at the flanks, driver in front, ammunition low in the middle, engine at the rear, or in front when it carries people or cargo.
  With a turret the main gun and its crew are on top, over the ammunition, or on the floor with the ammunition behind them if they stand; a driver who reaches up to the gun is beside its barrel. With a casemate the gun is in the front of the hull. Wings are at the sides, a rotor on top, thrusters low at the
  sides, bombs and missiles below. The same parts are always arranged in the same way.
- **Moving.** A part is picked in the list or by a click in the picture, and moved in the tab *Inspect* with figures and step buttons, or with its arrows in the picture. X is to the
  front, Y to the left, Z up from the floor. It then stays where it was put, and the others make room. Two parts in one place are red, and the
  design cannot be saved. *Re-auto-place* arranges everything anew. A saved design has all of its parts put in place.
  With *Keep parts in place* (`GroundCustomHullSpec.KeepPlaces`, off at first, saved with the design) every part stays where it is through all edits, and a new one goes to a free place.
- **Gun mount.** A land vehicle with a gun has one (`GroundGunMount` in `GroundCustomHullSpec.Mounts`, `GroundGunMounts`). Its guns are on it, and those of the crew that the
  player chooses; one who is not on it drives. It is a row of its own in the list of parts. Picked there, its crew and *Firing arc* are set in *Inspect*, it is moved as a whole, and the arc is drawn as a fan in the picture.
  Up to `CustomHull.CasemateArcDeg` it is built into the hull, and above that it is a turret with armour round what is on the mount and nothing else. The deck
  goes by the parts that are not on the mount, so moving the gun a little changes the turret a little. Others that stand above the deck get a cover of their own.
  Its bearing and drive weigh `MountKgPerGunKg` + `RingKgPerGunKg` × arc / 360° for each kg of gun, as part of the hull. `Mounts` is null in designs from before: then `Style` tells the arc.
- **Armour.** The hull follows its parts at once: a body with a sloped front, the turret of a gun mount, and pods, wings and tail
  for aircraft. One of `CustomHull.Materials`, with a thickness for each side. The turret has the same thickness as the hull, because the damage
  engine's plates know the side they face (`HullZone`) and not the block they are on.
- **Weight.** Surface times thickness times density, and a frame of 35 kg (aircraft 15 kg) for each m². The basic designs weigh
  within 15 % of the older ones with fixed hulls. It costs goods as any hull does. An engine whose data set no limit moves 100 kg for each kW at full speed in such a hull; a heavier vehicle is slower.
- **What it is.** `GroundDesignBlueprint.CustomHull` holds the player's choices (`GroundCustomHullSpec`) and the finished Hull component. That component is in no
  list of the game data. `design.PartsIn(data)` has it among the parts, so scenes, tables, battles and prices treat it as any hull. A design from an older game that has
  a fixed hull among its components keeps it, and fights as it did; put on the table, its parts get a hull of this kind. The rules of custom hulls are not in the key of a table. The faction profile keeps custom hulls too.

### Groups and formations

*Formations* in the Ground Forces panel, and *Ground Groups* on the Design screen, where each group has a tile (`GroundFormationBuilder`; the
rules are in `GroundFormations`). Both show the same builder, with the same group on the table.

- A **group** has up to 12 people on foot and 4 vehicles or guns (`Raising`), of any designs. It stays together in a battle, at the speed of
  its slowest (`ClashRunner.SpeedOf` of each design), which is shown in km/h wherever groups are listed. A formation shows its slowest group's.
  That is on a plain. The unit designer and the group builder also say how it fares across country, with a tooltip for each kind of
  [ground](ground-combat-clash.md#going-over-the-ground).
- A **formation** has groups, other formations, or both, to any depth. It is a list for raising armies: `RaiseArmyCommand` takes formations
  and groups, and `GroundFormations.Expand` turns them into the groups the army gets, at most 60. Each group remembers which formation it came in
  (`GroupState.Formation`), which says [how far back support vehicles stay](ground-combat-clash.md#supplies-in-a-clash). When armies join, their formations stay apart.
- **No formation can hold itself**, directly or by way of another. Saving one that would is refused, and a mod whose formations do so gets
  a sentence that says which way it goes round.
- Both are saved with the game, like designs. The player can change their own, which does nothing to armies that stand, and delete them,
  except what a formation holds. An army or a battle that has a deleted group keeps it. A changed one keeps its id, and in the faction profile it
  takes the place of what it was, also under a new name. A group or formation of the game data begins a new one.

### The 3D view

The designer shows the design in 3D as the player puts it together (`GroundDesignViewer`, in the client's executable, which hooks into
`GroundUnitDesigner.DrawPreview`; the drawing is the Hit Replay's `XRayRenderer`).

- **It is what the damage engine shoots at.** `GroundDesignPreview` builds the scene as for the duel tables and lets the engine resolve an
  empty batch of hits on it (`DuelTableSampler.ModelOf`). The replay of that batch holds the engine's own model. A test checks that a shot of the test
  fire goes into the same model. An engine that fights on a flat plan has none: then only the shape is shown, and it says so.
- **Pulsar places the parts**, and the player can [move them](#hulls). The picture of a vehicle opens as a cutaway. A design with something wrong with it shows what does go in.
- **Looks.** Outside, cut open (lengthways or across, always facing the viewer; cut armour shows its true thickness and material, and the hull that is cut away stays as see-through lines), or see-through.
  From outside a vehicle or aircraft is in its [paint](ground-kit-templates.md#parts-adjusted-on-the-unit) at first, without lines along its edges; the colours of the armour can be picked instead, on the bare plates.
  So is a soldier, as a [figure](ground-kit-templates.md#the-picture-of-a-weapon-or-engine) with the weapon in hand; the cutaway keeps the body that is shot at.
  The colour of the armour is its thickness in mm of steel, all layers together; or the thickness a shot from the camera's side meets,
  which shows what a slope is worth; or the area it belongs to. The scale is always 0 to 25 mm for people and 0 to 200 mm for vehicles.
  Under the pointer it lists the layers.
- **Part models.** Weapons and engines look as they do [in the kit designer](ground-kit-templates.md#the-picture-of-a-weapon-or-engine), for the looks only: shots hit the block of the part, which
  shows when "Part models" is off. What has no template is still a block, or a guess from `GroundDesignPreview.Gear`.
- **One shot in the picture** fires a shot of the test fire's own table again (`GroundCombatService.TestShot`), slowed down to three
  seconds, with what it did in words. The first shot of a new round takes up to a quarter of a second, off the frame; a new part some milliseconds.

A unit of another shape, such as a walker, needs a body or hull and its parts in the scene. The view draws whatever model the engine makes of it.

## Scenes

- **People** lie along X: feet at 0, head at +X, chest up. The front is +Z, so chest armour is the Dorsal zone, back armour Ventral and
  a helmet Bow. A zone runs most of the body's length; Bow begins at the shoulders. Armour on an area is sent as plates that begin and end somewhere along X
  (`ArmorPlate3D.FromXM`, `ToXM`). The cut corners of the body over the arms count as front and back, so chest armour also guards the arms a
  little from ahead.
- **Vehicles** face +X. The hull's shape is a list of `Blocks`: each a stack of flat rectangles, one above the other, that may differ in
  length, width and place. So a hull, a turret on it, a gun shield, or a cab and a bed, all with flat, sloped sides. `GroundHullShape` makes
  the faces and sends each with its zone (`HullBody3D.Faces`). **A face has the armour of the side it faces, however far it leans**: front,
  side, rear, roof or belly. The gun barrel is not in the scene.
- A hull without `Blocks` is a tube with cut corners, as before (`Stations`). There a corner that leans enough counts as roof or belly.
- **Walkers** are not built. Their legs could be blocks beside one another (`CentreYM`), with bays for the parts in them.
- **Simple** gets a flat scene instead: a level cut through a standing torso, or the vehicle's plan. Head and legs are not in the cut,
  so a coarse table never has a soldier who cannot walk. And there most hits on a soldier are vital: ball puts out some 72 % of the unarmoured, where
  DamageSim3D, which shoots at the whole body, has 14 to 20 %.
- **What a shot at a vehicle meets on Simple** (since sampler version 5): the armour of the side, then the parts at the height it comes in at
  (`DuelTableSampler.AtHeightOf`). Before, the tracks, as long as the hull and low down, stopped nearly every shot at the side. A hit on the roof
  still meets every part. A crew member takes the wreck energy of a person (`SimpleWreckEnergyOfPersonJPerKg`), other parts that of a vehicle.
  Share of the hits on the side that do anything:

  | Round at the side of | Simple before | Simple now | DamageSim3D |
  |---|---|---|---|
  | 7.62 mm ball, `troop-carrier` | 0 % | 0 % | 0 % |
  | 13 mm armour-piercing, `troop-carrier` | 0 % | 22 % | 16 % |
  | 30 mm armour-piercing, `troop-carrier` | 0 % | 22 % | 48 % |
  | 75 mm armour-piercing, `troop-carrier` | 98 % | 62 % | 62 % |
  | 13 mm armour-piercing, `tank` | 0 % | 0 % | 0 % |
  | 105 mm sabot, `tank` | 99 % | 80 % | 79 % |

### Power armour

`GroundPowerArmour`. A design with a species and a part of the kind `PoweredFrame` is power armour. It takes the path of a person everywhere (fights, wounds, medics, seats), and the frame changes these:

- **Body.** `GroundSceneBuilder.BodyOf` puts the shell round the body plan of the species: the stations grow by the frame's `StandoffM` and the thickest shell, the pilot stands 1:1 on 5 cm soles, and half the depth of the pack ahead of the middle. Shells (`PoweredShell`) are layers on the areas of the body, as worn armour is.
- **Machines.** The pack behind the chest and an actuator behind each limb are parts of the scene with the role `Power`. One lost is `MobilityOut` at the share of `Mobility` in `LostAtDamage`, and never hurts the pilot.
- **Rules of a design.** One frame, pack, set of actuators, mount and life support. The pack gives `PowerKw` for the `NeedsKw` of all parts. All of it, the frame too, weighs no more than the actuators' `CarriesKg`; there is no limit on the number of things carried. Life support needs a closed frame with a shell on every area. One weapon in the hands, and one gun of vehicles up to 120 kg on a mount that carries it. Worn armour does not fit under the shell.
- **Pace.** The actuators' `PaceShare` goes on the pace of a person, on the march and in a fight.
- **Transport.** The frame's `SeatsTaken`: 2 seats for the open one and 3 for the closed one, on land and at sea, and never the vehicle deck. In the hold of a ship the berth of a person and its own weight.

## Tables

One table holds one round against one design: front, front hull-down, side, rear and roof, each at three impact speeds, so 15 cells. A cell
fires 200 shots, or stops at 50 when none did anything.

**Roof.** For what comes down from above: a plunging shell, a missile, a shot from orbit or the air. The shots come from all round, up to 30° off
the vertical. On DamageSim3D the 75 mm gun at 735 m/s does something to the tank with half its hits on the roof and a tenth of those from ahead. Simple's flat cut
has no roof, so there a roof hit is one from the side with `SimpleRoofMultiplier` times the mass. A table in a save from before there were roofs gives its side.

**Angles.** The shots of a cell come from up to 30° either side of straight ahead, abeam or behind, and up to 5° above and below level,
evenly spread (`ShotBearingSpreadDeg`, `ShotElevationSpreadDeg`). For each direction the aim points are spread over the outline seen from
there. So slopes and ricochets count, and a tank shot at from 30° off its front also shows its side, at a slant: the 75 mm gun at 735 m/s
disables it with 7 % of hits from ahead, and with none when every shot is square on. The sequence is fixed, so a table stays repeatable.
The flat Simple engine gets the bearings only.

Part damage becomes flags in `GroundConditions` only: WeaponOut, MobilityOut, CrewHurt, Out, Catastrophic, TankOut, TrackOut for one of [several sets of tracks](ground-kit-templates.md#parts-adjusted-on-the-unit), HarvesterOut for the head of a harvester, and ProcessorOut for its spice processor. A row counts the shots for each
set of flags, and keeps what each shot did. So a hit in a battle's log can be [fired again](ground-combat-battle.md#playback).

- **Speed.** The bands are shares of the muzzle speed. A battle works out the speed at impact from range and air, so one table serves
  every world.
- **Lasers.** For a round with a `Beam` the bands are shares of its energy. What [air and smoke](ground-combat-clash.md#lasers-and-smoke) leave of it decides between them.
- **Which engine.** The selected one, if it has `DamageCaps.GroundTargets` (DamageSim3D 0.10.0 or later; 0.10.1 for
  weak splinters that do little to vehicles). A soldier with armour on one area also needs `DamageCaps.ArmorStretches` (0.11.0), and a hull of
  `Blocks` needs `DamageCaps.HullFaces` (0.12.0). Any other engine, or one that fails on the scene, gives way to Simple. The table is then marked `Coarse`, and `Note` says why.
- **Key.** A SHA-256 of the round, the target's scene and every material in it, the rules (without the clash's, the battle's, those of [fights inside](ground-combat-interiors.md), of custom hulls, and what an army costs), the engine with its
  version and options, and the sampler version. A changed material asks for a new table by itself.
- **Repeatable.** Aim points are fixed and all chance comes from the key. A table is the same byte for byte on any thread count.
- **Threads.** A cell is one piece of work for one worker, and the engine gets one thread for it. All tables share the same workers
  (`DuelTableSampler.MostThreads`: all processors but two), so several can be made at once without crowding the machine. This has nothing to
  do with the threads per hit of ships; *EnforceSingleThread* turns it off. A table that several ask for is made once (`DuelTables`).
- **Fronts.** The kit designer shows hits from ahead in the open only, so it has just those three cells made (`DuelTables.GetFront`). They
  come as a `DuelFront`, never as a `DuelTable`. When a battle or the unit designer needs the table, the other twelve are added.
- **Targets are kept.** A sampler builds the scene of a design once, with its aim lines and keys, and again when a part of it is replaced in the data.
- **Speed of making one.** About 240 ms for a gun's round on DamageSim3D 0.13.0 with one thread, 60 ms with 14 (average of five rounds at five targets).

## Known limits

- What a design weighs costs goods, time and fuel, but seldom speed: all driven vehicles are as fast as one another, unless one is too heavy for an [engine of the player's own](ground-kit-templates.md#what-an-engine-does-in-a-fight), and so are all soldiers.
- A second hit draws from the same table and adds its flags, and hurt twice is out. That is poor for ceramic armour, which cracks.
- In a [clash](ground-combat-clash.md) the roof is hit by guided missiles, of troops and from orbit. Shells and other strikes hit vehicles by the blast rules.
- The turret of a custom hull cannot have plates of its own thickness: that needs plates by block in the damage engine.
- Not built yet: the disk cache, and starting the sampling on a background thread.
