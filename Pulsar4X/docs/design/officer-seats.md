# Officer seats and command rooms

How officers beyond the captain sit on ships, stations and colonies. The command levels themselves are in [bridge levels](../plans/bridge-levels-review.md).

## Roles

`OfficerSeatRole`: Captain, Sensors, Weapons, Engineering. We add new roles (Flag, Science, Flight Ops) at the end of the enum, because designs save the number. A new role also needs a skill domain in `OfficerSeatsDB.DomainOf` and a higher `MaxFormula` on the seat dropdowns.

Each specialist role has its own `SkillDomain`. Any navy officer can take any seat, so an officer can learn in one role and move to another, or to the captain's chair. Points come from work, 1 for each piece and at most 10 a game day:

| Role | Earns points from |
| --- | --- |
| Sensors | a new contact |
| Weapons | a weapon firing |
| Engineering | a hit the ship survives |

## Rooms

One template, `ship-command`, makes both a Ship Bridge and an operations room; its seats decide which. The designer shows one seat dropdown more than are filled, up to six. A new bridge starts with a Captain seat. Setting a seat to None removes it and the later ones move up.

The first seat costs what a bridge always did. Each further seat in the room adds 35 % to its mass, volume, crew, cost and consoles, where a separate room of the same console space adds 100 %. A shared room is cheaper; separate rooms survive a hit better.

Colonies get the same dropdowns on the Administrative Complex, all empty at first. A colony has no captain, so its Captain seats cannot be filled.

## Active seat and backups

A role is run from one seat, the active one: the first installed whose room works. Other seats of that role are backups. They give nothing, even with an officer in them, until the active seat's room is disabled or lost. Then the next one takes over by itself. Bonuses never add up.

The active seat counts whether or not someone sits in it: an empty active seat gives nothing, although a backup is filled.

## Losing a room

- The officers in a destroyed or removed room are unseated, not killed. Officers in other rooms keep their seats.
- If the captain's room goes and another Captain seat is left, its officer takes command. If that seat is empty, the captain moves to it.
- If no Captain seat is left but another command or operations room is, the ship is not wrecked: it drops to Helm (plotted actions only).
- When the last such room goes, the ship is wrecked, and officers aboard die with it, including those the same hit unseated.
- A disabled room keeps its officers. A working backup covers for it until it is repaired.

## Code

- `OfficerSeatsAtb`: the seat list of a design. `OfficerSeatsDB`: the seats on an entity, each tied to its component instance.
- `ShipInfoDB.CommanderID` stays the acting captain. Setting it seats that officer in the active Captain seat.
- Queries: `GetActiveOfficer`, `GetActiveSkillLevel`, `GetActiveQuality`.
- Orders: `AssignOfficerSeatCommand`. Snapshot: `OfficerSeatsView`, owner only.

## Not done yet

- `RepairMultiplier`, `GunneryMultiplier` and `SensorMultiplier` are ready, but nothing reads them. Ships have no repair processor, and how much a specialist should add to gunnery and sensors is a balance choice we still have to make.
- Specialists, like the Flag Officer, are not counted in people aboard, berths or life support.
