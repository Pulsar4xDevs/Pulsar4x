# Ground combat: planetfall

Armies go up to ships and down again. Code: `GameEngine/GroundCombat/Planetfall.cs` and `PlanetfallOrders.cs`. Numbers: `Planetfall` in the
`GroundCombatRules` of `GameData/basemod/groundCombat.json`. Tests: `PlanetfallTests` and `PlanetfallWindowTests`.

An army on the ground is an `ArmyDB`; troops aboard a ship are its `ShipTroopsDB`, the same that [board other ships](ground-combat-interiors.md#boarding-ships)
and defend their own. Between the two they are an entity of their own with a `PlanetfallDB`, so what becomes of the ship meanwhile does not touch them.

| Order | From, to | Takes | Risk | Then |
|---|---|---|---|---|
| Embark (`EmbarkArmyOrder`) | an army to a ship of its faction | 45 min | none | troops aboard |
| Land (`LandTroopsOrder`) | all troops aboard to a place on the body | 40 min | none, some 0.2 km off | an army that defends |
| Drop Pods (`DropPodAssaultOrder`) | the same | 8 min | losses, some 2.5 km off, 10 morale | an army that attacks |

## What is needed

- The ship orbits the body within 40,000 km, is not in warp and is not fought over.
- **Berths.** A ship has 100 kg for each tonne of its dry mass, and 20 t at least. A person takes 250 kg with all they carry and need; a vehicle takes its own weight. The
  dead and wrecks take none and stay behind. Those on their way up have their berths already.
- **Boats and landers need quiet.** With a hostile army or colony within 15 km of the place they do not fly. Pods go anywhere on land.
- An army that fights or musters does not go aboard, and troops on their way to another ship do not go down.

The refusal says which of these it is (`Planetfall.Refusal`), and the panel shows it before the order is given.

## Pods

Each person and vehicle has a chance to be lost, from three things that are multiplied together (`Planetfall.LossChance`):

- the hard landing, 2 %;
- the air, 2 % at sea level on Earth and less where it is thinner;
- the enemy's fire: 0.4 % for each hostile group within 15 km, 30 % at most. A hostile colony counts as 5 groups.

Of those who get down 4 % are hurt, or their vehicle cannot move.

They come down scattered, never in water, and attack. From there the rules are those of any army: within 5 km of an enemy army a battle begins or
is joined, and a hostile colony is [stormed](ground-combat-interiors.md#assaults-on-colonies). Those who came down further off than that march to the place.

## In the game

- **Repeatable.** Scatter and losses come from the game's seed, the time, the body and the army's name. All of it is saved, also in flight.
- **When the ship is gone** or has left, those on their way up go back to where they started.
- The log tells each step under *Combat* (`EventType.Planetfall`). Whoever owns a hostile colony near the place hears of a landing too.
- **Ground Forces panel.** *Troops aboard ships* has the place (colonies, battles, own armies, or latitude and longitude), *Land* and *Drop Pods*, with the
  losses to expect. An army under *Armies* has *Embark* with the ship. *Between ship and ground* lists who is under way.
- **Ground Combat Test start.** Rolling Thunder has troops aboard over Earth, and the Home Guard at the player's colony can go up to it.

## Known limits

- All troops of a ship go down together, and as one army.
- Landers and pods are not things: they cost nothing, need no component, and cannot be shot at one by one. A ship's berths come from its size alone.
- Nobody shoots at a ship in orbit from the ground because of a landing.
- Troops aboard use no life support.
- The computer's factions give none of these orders.
