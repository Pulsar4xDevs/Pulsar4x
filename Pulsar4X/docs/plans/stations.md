# Stations

Status: slice 1 built 2026-12-24 on branch `ada-space-stations-s1-1224`, focused tests pass, **not played**. Slice 2 (sector workshops and zero-G work) built 2026-12-25 on branch `ada-space-stations-s2-1225`, focused tests pass, **not played**. Slice 3 (building in place, the surface link, a flag bridge headquarters) built 2026-12-25 on branch `ada-space-stations-s3-1225`, focused tests pass, **not played**. What is left out below is not to be built until asked.

## Outcome

A station is a ship design that does not need thrust and cannot move. A yard builds it like a ship. Its own crew, power and stores run its orbital facilities, and its own yard puts a finished hull in orbit without a pad.

## How it works

- **One entity.** A station is a ship entity whose design has the flag `ShipDesign.Station` (`Stations.IsStation`). It holds the orbit it was released into (`OrbitDB`). It is never a surface (`SurfaceLaunch.SurfaceBodyOf`), and never joins a fleet by itself.
- **Design rules.** No thrust is asked for. Power and a battery are, as for every ship. One with industry also needs a bridge (its crew) and a cargo hold (`Stations.Problems`). Orbital facilities (`OrbitalAtb`) and the sectors' workshops (slice 2) go on stations only; other colony facilities go on neither (`Stations.MountRefusal`). Engines are not banned, the designer just does not offer them.
- **Structure.** 20 t and half the mass of the parts again, in structural steel (`Stations.BaseStructure_kg`, `StructureShare`).
- **Getting it up.** A colony's Orbital Drydock releases it with no pad, within its slip. A ground yard and pad take one that is light enough for the climb to orbit (`SurfaceLimits`). The first core in the tests is 206 t, so it goes up from Earth (220 t). A core with a 60 t slip is 424 t and needs a drydock.
- **Power.** Life support first, then the lines, then the battery (`ShipFactory`). An idle line draws a fifth of its load. A shortfall slows the lines as on a colony (`ColonyPowerProcessor`).
- **Crew.** The orbital facilities' crews are part of the ship's crew, and berths, boarding and transfers are a ship's.
- **Cargo.** Trades with the colony below and with ships as a ship does; its shuttlebays set the rate.
- **Yard.** Hulls finished on its own drydock are released into its orbit in the daily industry pass, with no pad and no launch fuel (`Stations.ReleaseHulls`). They take crew from the owner's largest colony on the body below, when there is one, and start with empty tanks. Refits run on its yard as on a colony's.
- **Orders.** A move, a jump and every goal that moves are refused with "A station cannot move." (`CommandGate`, `StandAloneOrderHandler`).

## Slice 2: sector workshops and zero-G work

- **Workshops on a station.** The Smelter & Foundry, Electronics Fab, Precision Works, Chemical & Propellant Plant and Bio-lab go on a station as they are (`Stations.IsWorkshop`); there are no orbital copies of them. Refused, as before: mines, farms, ground shipyards, refineries, factories, labs, the Construction Yard and the Munitions Plant.
- **Every line on a station is in orbit.** `ProductionLine.Orbital` is set when the facility is installed, from `OrbitalAtb` or `Stations.IsStation`, and is saved with the line. The same workshop on the ground is still a ground line.
- **What a line takes** (`Sectors.TakesZeroG`):

| Line | Ordinary | `bonus` | `required` |
| --- | --- | --- | --- |
| On the ground | yes | yes | no |
| Zero-G Module (in orbit, no sector) | no | yes, 1.25x | yes |
| Sector workshop on a station | yes | yes, 1.25x | yes |

- **The factors multiply.** A workshop does its own sector's bonus work at 1.5 x 1.25 = 1.875x points and 0.8x energy, and another sector's at 0.5 x 1.25. Bonus work leaves half the process scrap. The mass saved becomes product at the recipe's own yield (`Sectors.ZeroGExtraUnits`): 2 kg more a batch of Control Units, none for fusion fuel, which keeps 1 kg of a tonne.
- **Recipes.** `bonus`: Light Structure (smelting); Electronics, Control Units, Advanced Control Units (electronics); Precision Assemblies, Laboratory Instruments (precision); Fusion Fuel (chemical); Medical Supplies (bio). `required`: Zero-G Alloy (smelting); Zero-G Crystal, Casimir Lattice (electronics); Zero-G Optics (precision).
- **Zero-G Optics** is new: 85 kg of zero-g crystal and 20 kg of titanium make 100 kg. It takes the crystal's place in Laboratory Instruments, and the Laboratory Instruments tech opens both.
- **NPCs** (`SpecialistPlan`). A faction's station lines count with its colonies'. It plans a Zero-G Module when a recipe it knows needs zero-G and no line of its runs it. An idle zero-G line on a station gets up to 30 days of work from what is in the hold, recipes that need zero-G first.
- **Production panel.** Lines in orbit have a Zero-G or Orbital badge. Recipes show "Zero-G required", "+25% Zero-G" on a zero-G line or "+25% in Zero-G" on the ground, with the scrap in the note. The times shown now count the line's sector and zero-G factors.

Defaults we took, to change if we want:
- Hydroponics is in the bio sector but is a farm, whose food only a colony eats, so it stays on the ground.
- One new `required` recipe, not two. No starting design needs it.
- Tags stop at high-value goods: steel, pressure vessels, propellants, plastic, fertiliser and food gain nothing from orbit.

## Slice 3: building in place, the surface link and the flag

### Building onto itself

- **Who can.** A station with a Construction Bay (`ship-construction`), at the bay's points a day times its crew's work rate. The Construction Yard and the construction offices are still ground buildings and stay off a station.
- **What.** Every part a station design takes: ship parts, orbital facilities, sector workshops, a Command Room. Engines, jump and warp drives are refused, and so is anything that stands on a colony's ground (`Stations.InPlaceRefusal`).
- **Two jobs.** *Mount* a part from the hold, for the points a colony pays to mount a crate. *Build* a researched part from its materials in the hold, for its industry points. Each also takes structural steel for half the part's mass (`Stations.StructureUnits`), the share a designed station has. Inputs are drawn as the points are spent, and a job that is short waits.
- **The design grows with it** (`Stations.Extend`). The station gets a copy of its design with the part added, named "… (extended)". It is that station's own and not in the design list. Mass, volume, layout, damage profile and the 3D model come from it as for any design, and it is saved with the station. A part that fills the place of one we lost keeps the design as it is.
- **The new part works at once**: a workshop is a zero-G line, a hold is room, bunks are bunks. It brings no crew: top up on the Crew tab.
- A station's bay still works on a colony in range as a ship's does, when we pick that colony.

### The surface link

- **What it is** (`SurfaceLink`, `SurfaceLinkDB`). A station trades by itself with its owner's largest colony on the body below, every hour. It is on from the start, with a switch on each station.
- **Up:** the inputs of its lines for the next 4 days, those of the part it is building, and what its stock rules keep (Min). The colony keeps the fuel its power plants need.
- **Down:** what its own lines made and it does not need, and any good over its rule's Max. With a Max, a product is kept up to it.
- **Rates** are those of an ordered transfer (`SurfaceLaunch.EndRate`): a Spaceport's or shuttles', no lift off Earth or Mars without a Spaceport. The link counts as one more transfer beside the ones we ordered, and stations over one colony share its rate.
- **Launch fuel.** Every kg burns the colony's launch fuel by the Spaceport's own formula (`SpaceportFuel.FuelPerKg`): the whole climb up, only the deorbit burn down through air, a powered landing without. It moves what the fuel in store pays for and no more.
- **When it stops** it says why: "No Spaceport. …", "No launch fuel. …", or no crew for the shuttles.
- **NPCs.** Their stations have the link too. A faction gives an idle station line work from the hold plus half of what the linked colony has in store, as long as the link can lift (`SpecialistPlan.StationWork`).

### The flag

- A Command Room with a rated Flag Deck goes on in the designer or is built on in place. A station with one seats a Flag Officer and can be the headquarters of a fleet in its system. The engine allowed this already; the fleet's Summary now has a Headquarters picker.

Defaults we took, to change if we want:
- The link burns fuel for a shuttle's trips too, not only for a Spaceport's, so no station trades for free. An ordered transfer by a ship's own shuttles still burns none.
- Lifts are paid for before landings when fuel is short.
- The link is for our own colonies only, not a friend's.
- An extended station cannot be built again from its design. We design one like it instead.

## UI

- **Fleets & Orders**, on a station: Station, Flag Bridge and Surface link badges in the header; a Surface Link tab with the switch, the rates, the fuel a tonne, what moved today and yesterday, the blockers, and Keep / Send above for each good; the Construction tab builds at "This station" or at a colony. The entity card shows the link too.
- **Production panel**: the station's installation queue has "This station" as a target, with the parts in the hold and those it can build.
- `ShipDesignWindow` has Ship / Station at the top of the parts column. Station mode offers the orbital facilities and sector workshops first and no engines or jump drives, opens on the 3D Preview, and has a Station section in the statistics (structure, industry load, drydock slip, Zero-G lines, transfer bays). Thrust, delta-v, warp and jump rows are left out.
- `StationModel` draws a station from its parts: hub, cargo drums, habitation ring, arms with solar arrays (radiators with none), workshops, a cradle for each drydock and the reactor on a boom. The map and the designer share it. `ShipTexturePreviews.WriteStationSheet` writes a picture of three.
- Jobs are queued in the Production panel, where a station is listed with the colonies.

## Tests

`StationTests`: valid without thrust, part rules, move orders refused, deployed from a drydock, life support and lines, a hull released with no pad, cargo both ways, refit, save and load, its model; which workshops go on and what stays off, a fab making ordinary, bonus and zero-G goods, its line and jobs after a save. `StationTests.InPlace.cs` (same fixture): what a station builds onto itself, its steel, mass, slots and lines after it, a save, a lost part replaced, a flag bridge headquarters; the link up and down, its fuel, its blockers, the switch, stock rules, a save, and the clock. `ZeroGIndustryTests`: the rules and factors, the tags of every sector, the panel's words. `IndustryPolishTests`: an NPC counting and working its station's lines.

## Left out

- The flat outline drawn far out on the map, and the Damage tab's plan, are still the layout's hull, not the station's shape.
- A Release button for a station's hulls (they go by themselves).
- Taking a part off a station in place.
- Crew runs to a station, supply from anywhere but the colony below, and its place in the logistics office.
- Space elevators, to move cargo without launch fuel.
- Moving a station by tug, and a window of its own.
- NPCs do not design or build stations, and no start has a station design.
