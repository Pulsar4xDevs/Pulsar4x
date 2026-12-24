# Ground combat inside ships and buildings

One set of rules for fights from room to room in a dome, a bunker or a ship. Nothing in the game starts such a fight yet: assaults on colonies
and boarding will. Code: `GameEngine/GroundCombat/Interior*.cs`. Numbers: `GroundCombatRules.Interior` in `GameData/basemod/groundCombat.json`.
Tests: `Pulsar4X.Tests/GroundCombat/InteriorTests.cs` and `InteriorShipTests.cs`.

| File | What it has |
|---|---|
| `InteriorMap.cs` | Rooms, doors and walls, and the air in each room |
| `InteriorMaps.cs` | Makes the map from a building's plan or from a live ship, and sets charges off in the live ship |
| `InteriorAtmosphere.cs` | Air that goes out or in, smoke and fire |
| `InteriorFight.cs` | The state of a fight, what is logged, and `InteriorFightDB`, which saves it on the ship or building |
| `InteriorClash.cs` | The fight, beat by beat |

## The map

- A **room** has a volume, cover, its air (oxygen, inert gas and poison by partial pressure, and smoke), a fire of 0 to 100, and perhaps holes that
  leak. Some rooms are objectives.
- A **passage** joins two rooms, or a room and the outside. A *door* is open, closed, locked or breached. A *bulkhead* is a wall: whole or breached.
  Both have hit points. Defenders have the keys of every door.
- **Buildings** are `GroundStructure` entries of the mod data: `habitat-dome`, `command-bunker` and `hab-block`. `"outside"` in a passage is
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
4. **Air and fire.**
5. **Suppression and morale**, by the rules of the [clash](ground-combat-clash.md). A routing group runs. With an enemy in the room and
   no way out it surrenders.

The attackers win with every objective in their hands. The defenders win when no attacker is left who fights.

**Repeatable.** Every group has its own random stream for each beat, and no result depends on the order of the groups. All state is in `InteriorFight`, so a
fight saved at any beat goes on exactly as it would have.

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

## How it comes out

Out of 12 assaults on two armoured rifle sections, in good air, on Simple's tables:

| Attackers (sections of ten) | Dome | Bunker | Hab block |
|---|---|---|---|
| 1 | 1 | 7 | 5 |
| 2 | 12 | 12 | 10 |
| 3 | 12 | 12 | 12 |

A garrison without suits loses to the vacuum before it loses to the attackers.

## Known limits

- Only people fight inside. Vehicles are refused.
- Fire does not spread from room to room, and nobody puts it out.
- Nobody repairs a door or a wall during the fight.
- Toxic gas below 2 kPa does no harm, whichever gas it is.
- A ship has one deck: its rooms are where its components are on the plan.
