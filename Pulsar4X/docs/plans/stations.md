# Stations

Status: slice 1 built 2026-12-24 on branch `ada-space-stations-s1-1224`, focused tests pass, **not played**. The later slices below are not to be built until asked.

## Outcome

A station is a ship design that does not need thrust and cannot move. A yard builds it like a ship. Its own crew, power and stores run its orbital facilities, and its own yard puts a finished hull in orbit without a pad.

## How it works

- **One entity.** A station is a ship entity whose design has the flag `ShipDesign.Station` (`Stations.IsStation`). It holds the orbit it was released into (`OrbitDB`). It is never a surface (`SurfaceLaunch.SurfaceBodyOf`), and never joins a fleet by itself.
- **Design rules.** No thrust is asked for. Power and a battery are, as for every ship. One with industry also needs a bridge (its crew) and a cargo hold (`Stations.Problems`). Orbital facilities (`OrbitalAtb`) go on stations only; other colony facilities go on neither (`Stations.MountRefusal`). Engines are not banned, the designer just does not offer them.
- **Structure.** 20 t and half the mass of the parts again, in structural steel (`Stations.BaseStructure_kg`, `StructureShare`).
- **Getting it up.** A colony's Orbital Drydock releases it with no pad, within its slip. A ground yard and pad take one that is light enough for the climb to orbit (`SurfaceLimits`). The first core in the tests is 206 t, so it goes up from Earth (220 t). A core with a 60 t slip is 424 t and needs a drydock.
- **Power.** Life support first, then the lines, then the battery (`ShipFactory`). An idle line draws a fifth of its load. A shortfall slows the lines as on a colony (`ColonyPowerProcessor`).
- **Crew.** The orbital facilities' crews are part of the ship's crew, and berths, boarding and transfers are a ship's.
- **Cargo.** Trades with the colony below and with ships as a ship does; its shuttlebays set the rate.
- **Yard.** Hulls finished on its own drydock are released into its orbit in the daily industry pass, with no pad and no launch fuel (`Stations.ReleaseHulls`). They take crew from the owner's largest colony on the body below, when there is one, and start with empty tanks. Refits run on its yard as on a colony's.
- **Orders.** A move, a jump and every goal that moves are refused with "A station cannot move." (`CommandGate`, `StandAloneOrderHandler`).

## UI

- `ShipDesignWindow` has Ship / Station at the top of the parts column. Station mode offers the orbital facilities first and no engines or jump drives, opens on the 3D Preview, and has a Station section in the statistics (structure, industry load, drydock slip, Zero-G lines, transfer bays). Thrust, delta-v, warp and jump rows are left out.
- `StationModel` draws a station from its parts: hub, cargo drums, habitation ring, arms with solar arrays (radiators with none), workshops, a cradle for each drydock and the reactor on a boom. The map and the designer share it. `ShipTexturePreviews.WriteStationSheet` writes a picture of three.
- Jobs are queued in the Production panel, where a station is listed with the colonies.

## Tests

`StationTests`: valid without thrust, part rules, move orders refused, deployed from a drydock, life support and lines, a hull released with no pad, cargo both ways, refit, save and load, its model.

## Left out of slice 1

- The flat outline drawn far out on the map, and the Damage tab's plan, are still the layout's hull, not the station's shape.
- A Release button for a station's hulls (they go by themselves).
- Building a station bigger in place (local construction on a station). For now, refit it.
- Supply and crew runs to a station, and its place in the logistics office.
- A flag bridge headquarters on a station, moving a station by tug, and a window of its own.
- NPCs do not design or build stations, and no start has a station design.
