# Ground combat tables

How Pulsar4X finds out what one hit does to a soldier or vehicle. This is the base of ground combat (slice 1): no battle, map or
window uses it yet. Code: `GameEngine/GroundCombat/`. Data: `GameData/basemod/groundCombat.json` and the materials in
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
| `BodyPlan` | A species' body: shape, skin, parts with hit points. It names its species; a species no body plan names cannot raise infantry |
| `GroundRound` | Calibre, mass, speed and material of what flies |
| `GroundComponent` | Something to select: Hull, WornArmour, Engine, RunningGear, Gun, Ammunition, Crew, Cargo |
| `GroundDesign` | The list of components |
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

## Scenes

- **People** lie along X: feet at 0, head at +X, chest up. The front is +Z, so chest armour is the Dorsal zone, back armour Ventral and
  a helmet Bow. A zone runs most of the body's length, so chest armour also covers the legs.
- **Vehicles** face +X. The shell is one tube with cut corners, turret included. The gun barrel outside it is not in the scene.
- **Simple** gets a flat scene instead: a level cut through a standing torso, or the vehicle's plan. Head and legs are not in the cut,
  so a coarse table never has a soldier who cannot walk.

## Tables

One table holds one round against one design: front, front hull-down, side and rear, each at three impact speeds, so 12 cells. A cell
fires 200 shots, or stops at 50 when none did anything. Aim points are spread evenly over what can be seen from that side.

Part damage becomes flags in `GroundConditions` only: WeaponOut, MobilityOut, CrewHurt, Out, Catastrophic. A row counts the shots for each
set of flags.

- **Speed.** The bands are shares of the muzzle speed. A battle works out the speed at impact from range and air, so one table serves
  every world.
- **Which engine.** The selected one, if it has `DamageCaps.GroundTargets` (DamageSim3D 0.10.0 or later). Any other engine, or one that
  fails on the scene, gives way to Simple. The table is then marked `Coarse`, and `Note` says why.
- **Key.** A SHA-256 of the round, the target's scene and every material in it, the rules, the engine with its version and options, and
  the sampler version. A changed material asks for a new table by itself.
- **Repeatable.** Aim points are fixed and all chance comes from the key. A table is the same byte for byte on any thread count.
- **Speed of making one.** About 35 ms for a tank on DamageSim3D, one thread.

## Known limits

- Thin sheet on anything at least 1 m wide and high is too dangerous. DamageSim3D gives each splinter at least 1 hit point of damage there,
  however weak it is; it scales weak splinters down only on people-sized bodies. A rifle bullet through 1 mm of canvas can do 15
  instead of 3. Light vehicle parts have hit points to match, but crews behind thin sheet are hurt too often.
- Shots come square on. There is no spread of bearings inside an aspect.
- A second hit draws from the same table and adds its flags, and hurt twice is out. That is poor for ceramic armour, which cracks.
- Not built yet: the disk cache, the shot kept for a replay, roof hits (the rules hold a roof multiplier for Simple that nothing reads),
  and starting the sampling on a background thread.
