# Ground combat: battles, armies and strikes from orbit

A battle is a [clash](ground-combat-clash.md) of 4 hours each day, with the night between, until one side has the field. This is slice 3 of
ground combat. Armies march over land between colonies, meet and fight in the running game. There are no player orders or windows for them
yet (slice 4): code calls `GroundArmies.Raise` and `GroundArmies.March`.

Code: `GameEngine/GroundCombat/`. Numbers: `Battle` and `Clash.Strike` in the `GroundCombatRules` of `GameData/basemod/groundCombat.json`.
Tests: `BattleTests` (no game round them) and `ArmyTests` (in a game).

## The pieces

| Type | What it is |
|---|---|
| `GroundBattle` | A whole battle: seed, terrain, armies, ledger, duel tables, reports. Knows nothing of the game |
| `ArmyDB` | On an army's entity: home colony, groups, posture, route and when it set out. Its place is worked out, not stored |
| `GroundBattleDB` | On a battle's entity: the battle, its site and the two factions |
| `LandRoutes` | Routes over land on a body's surface |
| `GroundArmies` | Marching, meeting, supply and what follows a battle |
| `BattleStrikes` | Ships that support a battle |

## Armies

An army marches 300 km a day. `LandRoutes.Find` goes straight where there is land all the way, and round the sea otherwise, on a grid of
1°. With no way over land there is no route. Sea ice counts as land.

Arrivals and contacts are worked out to the second and booked as interrupts, not polled. `NextEvent` holds the booked time, so an interrupt
of another time is out of date and does nothing. Any change of an army books again.

Two hostile armies within 5 km begin a battle, or join the one that is there. The bearing an army comes from decides the edge of the map it
enters by. Afterwards the victor goes on to where it was marching. A beaten army marches home, and nobody meets it for a day. A battle's
entity is kept for 30 days for its log.

## Between clashes

- **Supply.** Trucks fetch what their load, 400 km a day and the length of the road allow, and only over an open road. A hostile army within
  20 km of the road cuts it. Ammunition, fuel and repairs come out of the same load.
- **Morale** comes back by 35 in a night, by 10 when cut off. Losses and each clash fought lower how far.
- **Wounded** are taken away. Broken vehicles may be repaired. Those who stayed dig in to level 2 by morning.
- **The ground** keeps trenches, wrecks and craters.
- **Reinforcements** that come before the window start on the map. Those that come during it enter in their beat. No more than 60 groups of
  a side are on the map; the rest wait.
- An army whose will to fight is gone gives up the battle. After two clashes in which nobody fires or is hit, the side that holds the
  objective has the field.

## Strikes from orbit

`SupportBattleOrder` tells a ship or a fleet to support a battle, and battle -1 tells it to stop. The ships must already be in a low orbit of
the body. `BattleSupportProcessor` finds the next pass inside a window, opens fire, looks again every minute, and ceases when the ship is
past or the window closes. The guns are the ordinary ones: they use rounds, power and reload times. Only kinetic guns fire on battles, no
beams or missiles. The lock needs no torch, because the army marks the place, but the faction must have an army there.

The clash is fought when its window closes, after the rounds have landed. So a landing goes into the battle's ledger: when, with what energy
and direction, and how far from its mark. The clash looks up what the spotters called for in that beat and adds the scatter. With nothing
spotted, the last mark stands. Landings outside a window hit resting groups at the start of the next clash. Nobody calls for fire within
200 m of their own troops.

Flight and air are those of strikes on colonies (`GroundStrike`), whose constants are untouched. A tenth of a slug's energy counts as blast:
lethal to 3 m and suppressing to 15 m, per cube root of a kilogram of TNT. A round that comes in so flat that it leaves the air again does
not land.

### One ship does little

Acceptance test D4 wanted one ship with 100 mm slugs to cause less than 20 % of the enemy's losses, and to move an even battle by 5 to 20
points. The first holds (0.7 %). The second does not: 50.0 % against 49.5 %. The reasons, measured in game at 637 km with 80 MW of plant:

- The ship flies at 7.5 km/s and the gun fires at 5 km/s, so no round comes straight down. The best came in at 47° with 4.8 kg of blast,
  not the 8 kg of the plan's example.
- Of about 32 rounds a day, 26 come down, and 5 of those with more than half a kilogram of blast. The air stops those that come in flat.
- Even if every round had 8 kg of blast and a spread of 58 m, strikes would cause 8 % of the losses and not change who wins. They fall on
  infantry, and a battle is decided by tanks and morale.

The numbers were left as the plan has them.

## Saving

Everything is saved, also in an open window, with a ship firing, rounds in flight and strikes waiting. The battle is packed text inside the
save (`GroundBattleJson`). It keeps the duel tables it has drawn from, so changed mod data do not alter a battle under way. All chance comes
from the battle's seed. Tests D5 and D6 compare saved with unsaved games, and one long step with many short ones.

## Acceptance, 24 December 2026

Seeds 1 to 200, the same forces as for one clash:

| Test | Target | Result |
|---|---|---|
| D1 length | an even battle lasts 3 to 6 clashes in the median | 4 |
| D2 supply cut on day 1 | wins at least 15 points less | 27.0 % against 49.5 % |
| D3 a second army on day 2 | from its own edge, in its beat, at least 10 points more | north edge, beat 12, 96.0 % against 49.5 % |
| D4 one ship in support | under 20 % of losses; 5 to 20 points | 0.7 %; 0.5 points, **not met** |
| D5 saving | the same reports | the same |
| D6 one ten-day step or ten of a day | the same | the same |

## Not done

- Fuel used on the march, and refilling or reinforcing an army at home after a battle.
- Ships changing orbit to support a battle, or holding fire while their rounds would come in too flat to matter.
- Beams, missiles, smoke and the limit on aimed shots.
- The heat of the guns: ships have no heat store yet, only power.
