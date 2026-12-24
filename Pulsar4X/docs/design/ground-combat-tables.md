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
| `GroundComponent` | Something to select: Hull, WornArmour, Engine, RunningGear, Gun, Ammunition, Crew, Cargo |
| `GroundDesign` | The list of components |
| `GroundGroup` | How many of each design fight as one group (for the clash) |
| `GroundCombatRules` | Every tunable number. There are no values for them in code: without this entry ground combat stops with an error |

The body plan is its own type, not a field of the species, because the species are scenario data and the body belongs in the base mod.

## Placement

The player picks components; Pulsar places them. The rules are all in `GroundPlacer`:

- Components go in the order they were selected, at their real size.
- Each goes in the first of the hull's bays that takes its kind and has room.
- A bay fills from its front: across, then the next row back, then the next layer up. Rows stand centred.
- What does not fit is an error that names the component.

A new vehicle is a new Hull component with its bays, and needs no code. Worn armour goes over a soldier's skin in the order selected, the
first outermost. A soldier's weapon and ammunition are not in the scene: an arm lost is the weapon lost.

The five first pieces are `rifle-soldier`, `rifle-soldier-armoured`, `tank`, `anti-tank-gun` and `supply-truck`.

## Designing a unit

The player makes designs of his own from the same components (`GroundDesigner`; the *Unit designer* in the Ground Forces panel). A design is
saved with a group of so many of it, and that group can be raised in an army.

- Both go into the game's own copy of the mod data, which is saved with the game, under `design-<faction>-<number>`. `OwnerFactionId` keeps
  them from other factions.
- A saved design never changes and cannot be deleted, because battles and old reports name it.
- The parts of a vehicle are placed gun first, then crew, engine, tracks and ammunition, whatever order they were picked in. A soldier's
  armour goes on in the order picked, the last one outermost.
- `GroundDesigner.Problem` says in a sentence what is wrong with a design. A vehicle has one hull, a crew, and one main gun and one machine gun
  at most; every gun has ammunition. A soldier has one weapon. A component without a size is one for soldiers.
- The stats come from the data. The test fire reads the duel tables, and makes them when they are new.

Every component is there for everyone; nothing needs research yet. To add one, write a `GroundComponent` in the mod data. There are three tank
hulls, tank guns of 30, 75 and 105 mm, and for soldiers a rifle, a light machine gun, and armour by where it is worn: two helmets, a vest
and two sets of plates for the torso, guards and plates for the limbs, and a vest and two sets of plates for the whole body.

**Armour on an area of the body.** A body plan cuts the body into areas (`Areas`): head, torso and limbs for a human. An area is one or more
stretches of the body's length, each with the sides of it that belong to the area. So the arms are the sides of the stretch whose front and
back are the torso. A worn layer that names an `Area` is on that area only, and one with `Zones` as well only on those sides of it. A layer
without an area is on its zones over the whole length of the body, as before there were areas, so older designs and their armour are unchanged.

One hit of a rifle from ahead, share of the hits, each over the uniform:

| Worn | Out of the fight | Cannot walk | Hurt or worse |
|---|---|---|---|
| Uniform only | 16 % | 30 % | 80 % |
| Chest plates | 4 % | 30 % | 43 % |
| Limb plates | 16 % | 1 % | 53 % |
| Rifle plates (whole front and back) | 4 % | 0 % | 7 % |

### The 3D view

The designer shows the design in 3D as the player puts it together (`GroundDesignViewer`, in the client's executable, which hooks into
`GroundUnitDesigner.DrawPreview`; the drawing is the Hit Replay's `XRayRenderer`).

- **It is what the damage engine shoots at.** `GroundDesignPreview` builds the scene as for the duel tables and lets the engine resolve an
  empty batch of hits on it (`DuelTableSampler.ModelOf`). The replay of that batch holds the engine's own model. A test checks that a shot of the test
  fire goes into the same model. An engine that fights on a flat plan has none: then only the shape is shown, and it says so.
- **Pulsar still places the parts.** There is nothing to move by hand. A design with something wrong with it shows what does go in.
- **Looks.** Outside, cut open (lengthways or across, always facing the viewer; cut armour shows its true thickness and material), or see-through.
  The colour of the armour is its thickness in mm of steel, all layers together; or the thickness a shot from the camera's side meets,
  which shows what a slope is worth; or the area it belongs to. The scale is always 0 to 25 mm for people and 0 to 200 mm for vehicles.
  Under the pointer it lists the layers.
- **Weapons** (`GroundDesignPreview.Gear`) are for the looks only: barrels, and what a soldier holds. Their sizes are guesses, and nothing hits them.
- **One shot in the picture** fires a shot of the test fire's own table again (`GroundCombatService.TestShot`), slowed down to three
  seconds, with what it did in words. The first shot of a new round takes up to a quarter of a second, off the frame; a new part some milliseconds.

A unit of another shape, such as a walker, needs a body or hull and its parts in the scene. The view draws whatever model the engine makes of it.

## Scenes

- **People** lie along X: feet at 0, head at +X, chest up. The front is +Z, so chest armour is the Dorsal zone, back armour Ventral and
  a helmet Bow. A zone runs most of the body's length. Armour on an area is sent as plates that begin and end somewhere along X
  (`ArmorPlate3D.FromXM`, `ToXM`). The cut corners of the body over the arms count as front and back, so torso armour also guards the arms a
  little from ahead.
- **Vehicles** face +X. The shell is one tube with cut corners, turret included. The gun barrel outside it is not in the scene.
- **Simple** gets a flat scene instead: a level cut through a standing torso, or the vehicle's plan. Head and legs are not in the cut,
  so a coarse table never has a soldier who cannot walk.

## Tables

One table holds one round against one design: front, front hull-down, side and rear, each at three impact speeds, so 12 cells. A cell
fires 200 shots, or stops at 50 when none did anything.

**Angles.** The shots of a cell come from up to 30° either side of straight ahead, abeam or behind, and up to 5° above and below level,
evenly spread (`ShotBearingSpreadDeg`, `ShotElevationSpreadDeg`). For each direction the aim points are spread over the outline seen from
there. So slopes and ricochets count, and a tank shot at from 30° off its front also shows its side, at a slant: the 75 mm gun at 735 m/s
disables it with 7 % of hits from ahead, and with none when every shot is square on. The sequence is fixed, so a table stays repeatable.
The flat Simple engine gets the bearings only.

Part damage becomes flags in `GroundConditions` only: WeaponOut, MobilityOut, CrewHurt, Out, Catastrophic. A row counts the shots for each
set of flags, and keeps what each shot did. So a hit in a battle's log can be [fired again](ground-combat-battle.md#playback).

- **Speed.** The bands are shares of the muzzle speed. A battle works out the speed at impact from range and air, so one table serves
  every world.
- **Which engine.** The selected one, if it has `DamageCaps.GroundTargets` (DamageSim3D 0.10.0 or later; 0.10.1 for
  weak splinters that do little to vehicles). A soldier with armour on one area also needs `DamageCaps.ArmorStretches` (0.11.0). Any other engine, or one that
  fails on the scene, gives way to Simple. The table is then marked `Coarse`, and `Note` says why.
- **Key.** A SHA-256 of the round, the target's scene and every material in it, the rules (without the clash's, the battle's and what an army costs), the engine with its
  version and options, and the sampler version. A changed material asks for a new table by itself.
- **Repeatable.** Aim points are fixed and all chance comes from the key. A table is the same byte for byte on any thread count.
- **Speed of making one.** About 35 ms for a tank on DamageSim3D, one thread.

## Known limits

- Which zone a slanted side belongs to depends on its tilt alone (DamageSim3D: roof or belly when its normal is more than 0.7 up or
  down). The heavy tank's slanted corners are just past that, at 0.702, and so have the thin armour of its roof and belly, not the 80 mm of
  its sides. The other tanks' are just short of it, at 0.696.
- What a design weighs costs goods, time and fuel, but not speed: all driven vehicles are as fast as one another, and so are all soldiers.
- A second hit draws from the same table and adds its flags, and hurt twice is out. That is poor for ceramic armour, which cracks.
- Not built yet: the disk cache, roof hits (the rules hold a roof multiplier for Simple that nothing reads), and starting the sampling on a background thread.
