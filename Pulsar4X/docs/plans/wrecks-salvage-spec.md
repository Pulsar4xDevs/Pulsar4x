# Wrecks and salvage: the finalized spec, and what was built

Status: built 2026-12-19 (job salvage-wrecks-1219, branch `salvage-wrecks-1219`). This is the companion to the
[proposal](wrecks-salvage-proposal.md). Where they differ, this file and Jon's spec below win. Built: slices S1 to S3, S5, S6, S7, S8
and a basic S4 (views and an entity-card panel, no wreck icon). Not built: S9 (towing), and the Thrumbrood eating wrecks.

Paths are relative to `Pulsar4X/`.

## Jon's finalized spec (18 Dec 2026)

1. **When a ship is wrecked.** A crewed ship is wrecked when its last bridge is destroyed (if it had one), when all its power supply
   (generators and batteries) is destroyed, or when all its crew are dead or gone. An automated ship is wrecked when all its power
   is lost, or when its last part is lost.
2. **The wreck.** A wreck is a neutral entity with a lightweight record and no DS3D state. Automatic targeting drops a wrecked
   ship. Manual forced fire on a wreck damages it and can destroy it.
3. **Crew.** If the bridge is dead but life support works, the crew stay aboard. Otherwise they take to lifeboats, which can be
   rescued, or taken as prisoners. Claiming a hull needs a prize crew.
4. **Seeing a wreck.** The former owner and the factions that had the ship as a sensor contact see the wreck. Others must detect it
   on sensors. Its heat comes from active power and life support, fire, and freshness, and it cools to zero.
5. **Taking things.** Shuttlebays collect cargo and fuel from wrecks and from crates. A crate expires after 365 days. The salvage
   module strips a wreck in this order: intact parts (50 % health or more) come out as components; then damaged (under 50 %) and
   destroyed parts come out as 15 % of their raw materials; then the hull's materials. A hull that is 60 % or more intact can be
   claimed with a prize crew. Only a shipyard refit repairs it.
6. **Reverse engineering.** A foreign part is either installed in a refit, or researched. Researching destroys the part and lets the
   faction build that one design (ADA-350, 2026-12-22; it used to give a quarter of its tech's cost). No tech gains anything. Once per
   foreign design. Thrumbrood organs give materials only.
7. **Decay.** No wreck decays while its system has 40 or fewer. Above 40, the excess decays (lightest first, then oldest, then lowest
   id) until 40 are left.

## How the proposal was reconciled

| Proposal | Now |
|---|---|
| Q-S1: wrecked at half the part mass lost, as a game setting | Spec item 1: last bridge, all power supply, all crew, or the last part. No setting. |
| Q-S5: no heat | Spec item 4: heat from power, fire and freshness, cooling to zero. |
| Q-S6: good parts, then materials, then scrap, then hull | Spec item 5: intact parts, then damaged and destroyed parts as 15 % raw, then the hull. |
| Q-S8: the crew are lost | Spec item 3: they stay aboard with life support, otherwise they take to lifeboats. |
| Q-S10: organs give materials only | Kept (spec item 6). |
| Q-S13: cap of 40, the lightest removed | Spec item 7: no decay at 40 or fewer; the excess decays, not just removed. |
| Q-S14: wrecks cannot be shot | Spec item 2: forced fire damages and destroys them. |
| S2: parts decay over a year; a minimum mass | Replaced by spec item 7. A wreck goes when it is stripped bare. |
| `DestroyedScrapShare` 0.3, `RecycleReturnFraction` for scrap | One share, 15 % (`RawMaterialShare`), for broken parts and the hull. |
| Claiming takes `ClaimDays` | Instant (see Defaults). |
| Q-S2, Q-S3, Q-S4, Q-S7, Q-S9, Q-S11, Q-S12 | Kept as the proposal had them. |

## What was built

All game code is in `GameEngine/Salvage/`. The numbers are in `WreckRules.cs`.

- **The wreck rule.** `DamageResultApplier.Apply` takes the ship's state before the hit (`Wrecks.StateOf`: has a bridge, has power,
  berths). After the hit, it kills the crew whose quarters were destroyed (`Wrecks.KillCrewInLostQuarters`). It then asks
  `Wrecks.WreckReason`, in this order: no parts left; all power supply lost (if it had any); the last bridge lost (if it had one);
  no crew left aboard (only for a ship that had a bridge). A Thrumbrood creature still dies by its own kill rule, and leaves an
  organic wreck. `ThrumbroodBody.Kill` (starving) leaves one too.
- **The wreck** (`WreckDB`, `Wrecks.FromShip`, `Wrecks.WreckAndDestroy`). A new neutral entity on the dead ship's orbit, named
  "Wreck of X". It holds:
  - the design (by reference), the former owner and the ship's name, and the date of death;
  - every part slot with its health: mounted parts at their health, destroyed slots at 0;
  - the hull mass (the design's mass less its parts) and the plates' integrity;
  - the cargo and fuel of the ship (in a `CargoStorageDB`);
  - the crew aboard, its heat, and a sensor profile (albedo 0.2 plus infrared).

  It has no `ShipInfoDB` and no DS3D state. Every fire control's lock on the ship is dropped. The wreck is revealed to the former
  owner and the factions that had the ship as a contact. Scrapping and recycling call `ShipFactory.DestroyShip` directly and leave
  no wreck.
- **Crew and lifeboats.** If any power supply part still works, the crew stay aboard (life support). Otherwise a lifeboat entity
  (`LifeboatDB`) takes them, on the same orbit, with infrared of 1 kW a person. `SalvageOps.Rescue` picks lifeboats up with a
  shuttlebay. A salvage job takes off any crew still aboard a wreck. Own crew fill free bunks; the rest are counted as rescued
  passengers (`SalvageFactionDB.RescuedCrew`); another faction's crew become prisoners (`SalvageFactionDB.Prisoners`).
- **Heat.** A fresh wreck has heat 0.3; working power adds 0.5; a fire adds 0.2. It halves every 2 days (every 20 while its power
  still runs), and is zero below 0.01. The infrared is heat × 1 W/kg × mass, at 300 K.
- **Forced fire.** `DamageQueue.Add` sends hits on a wreck to `Wrecks.Hit`. The hit's energy cuts 1 kg per 50 kJ, split between the
  hull and a random part. With the hull at 0 and every part at 0, the wreck breaks up: its cargo is thrown out as crates.
- **Cargo and fuel.** `CargoTransferOrder` accepts a wreck as a neutral source, like a crate (`CreateCollectCommands`).
- **Crates.** `CrateExpiryProcessor` removes a crate 365 days after it was thrown clear, unless a transfer is running.
- **The salvage module.** Basemod `salvage-module` (`storage.json`, `SalvageAtb`): 10 kg a day per m³ of size, 500 m/s range. It
  is unlocked by `tech-salvage-operations` (cost 500, after Industry Basics). A short crew slows it, like a shuttlebay
  (`ShipCrew.IsWorkPart`). `SalvageOrder` starts a `SalvageJobDB`, and `SalvageProcessor` runs it daily through `SalvageOps.Work`
  and `Wrecks.Take`, the shared take call. Take works in order:
  - intact parts, whole and at their health, best first, once the day's cutting adds up to the part's mass;
  - then damaged and destroyed parts, as 15 % of their build resources (`Recycling.ReturnsOf`);
  - then the hull, as 15 % of its armour and structure materials.

  A full hold pauses the job with a reason. A wreck stripped bare is removed.
- **Claiming a hull** (`SalvageOps.Claim`). Needs a hull of 60 % or more, not a creature, at least one live part, the wreck in range,
  and a prize crew of a quarter of the design's crew (at least 1) from the claimer. The new ship has the wreck's design, by
  reference; the design is not added to the claimer's lists. It keeps only the surviving parts, at their health, plus its plates,
  cargo and the prize crew. Crew found aboard become prisoners. `LocalConstructionProcessor.TryApplyRefit` now restores all armour
  plates, so a refit is the repair, and it can mount a foreign part from the warehouse.
- **Reverse engineering** (`ReverseEngineering.Study`). A foreign part in a hold or warehouse is destroyed, and the faction can build
  that design from then on (`ReverseEngineering.Learn`: its component designs, industry designs and cargo list); other designs on
  the same template and every tech stay as they were (ADA-350). This happens once per foreign design
  (`SalvageFactionDB.StudiedDesigns`). An own part, an organ (`ComponentType` "Thrumbrood Organ") or a design already studied is
  refused, with the reason.
- **Decay** (`WreckProcessor`, daily). It cools every wreck. Above 40 wrecks in a system, the excess (lightest, then oldest, then
  lowest id) each lose 5 % of their first mass a day: scrap first, then parts (lightest first), then hull, then cargo. A wreck is
  removed when it is empty.
- **The player's path.**
  - Commands: `CollectCargoCommand` (shuttlebay collection from a crate or a wreck) and `SalvageCommand` (salvage, stop, claim,
    rescue, study), in `Pulsar4X.Api/Commands.cs`, translated in `CommandTranslator`.
  - Views: `WreckView`, `LifeboatView`, `CrateView`, `SalvageJobView`, `ForeignPartsView` (`Pulsar4X.Api/SalvageViews.cs`).
  - The entity card: selecting a wreck, lifeboats or a crate shows what it holds, a choice of your ships in the system, and Collect
    cargo, Salvage, Claim hull or Pick up. Your own ship shows its salvage job with a Stop button. A ship or colony holding foreign
    parts lists them with a Study button. A refused order shows the reason (`SalvageDisplay`, `SalvageUi`).
- **Events.** `ShipWrecked`, `WreckBrokenUp`, and `SalvageReport` were added.

## Planetary artefacts (ADA-354, built 2026-12-22)

- `Artefacts` (GameEngine/Salvage/Artefacts.cs). The first finished crust survey of a planet or moon (not a giant, an asteroid or a
  comet) rolls its precursor ruins once (`ArtefactDB` on the body), with a 5 % chance (`Artefacts.Chance`). Every faction whose
  crust survey of it finishes then finds them (an event). Ruins hold 2 to 5 parts, each a "Precursor" design made on the Game Master
  faction from a ship-part template at its default sizes, so they are foreign to every player.
- A ship of the finding faction with a working salvage module, in orbit round the body, digs them out (`SalvageAction.RecoverArtefact`,
  the Dig out button on the ship's salvage panel). The daily salvage pass moves whole parts into its hold at the modules' rate.
  Studying a dug-out part unlocks that one design (ADA-350).
- Campaign slice 1 (2026-12-22). A find is also reported on officer comms, once per body (`ruins:<id>`, Discovery). The surveying ship's
  captain reports it (a fleet's flagship), or, for a colony's survey station, that colony's administrator. Nothing is rolled or marked
  before a crust survey, in Sol or in generated systems, since the roll happens at the survey. In the Early Tech Sol start, crust surveys
  of all 28 planets, moons and dwarf planets found ruins on 2 of them (`ArtefactTests`). The doom asteroid's guidance core uses the same
  dig site and salvage order. It is dug from alongside the rock, within salvage range, and the ship's panel offers it there
  (doom-asteroid-comms.md, Guidance core salvage).
- Not built: ruins on the body's own card, ruins that need a colony or a ground team to dig, anything but parts in them.

## Defaults taken (not in Jon's spec)

- Prize crew: a quarter of the design's crew, at least 1. Claiming is instant.
- Salvage module: 10 kg/day per m³ (2000 m³ default size, so 20 t/day); range 500 m/s of delta-v (the same measure as cargo
  transfer). Tech cost 500, after Industry Basics.
- The heat numbers above; lifeboat 200 kg a person; forced fire 50 kJ per kg cut.
- Decay above the cap: 5 % of the wreck's first mass a day (about 20 days), in the order above.
- "Crew dead or gone" applies only to a ship that had a bridge. An automated ship has no crew rule.
- Life support = any working power supply part. A wreck with crew aboard is "active".
- Crew in destroyed quarters die in proportion to the berths lost. The captain is not counted.
- Rescued crew above the free bunks, and prisoners, are counted on `SalvageFactionDB` only. Nothing uses them yet.
- A crate's lifetime counts from when it was thrown clear, not from its last touch.

## Caveats

- Ships die sooner. Every ship in the current designs has one bridge, so one hit on it wrecks the ship. In the Sol Flashpoint fight
  at Ceres, three UN ships are wrecked within 20 seconds, and far fewer missiles fly (67 instead of 265).
  `InterceptAccuracyTests` was updated to the shorter fight. `DamageSim3DPluginTests` gives its test ship a spare bridge and power
  supply, so one hit does not wreck it.
- Lifeboats never expire, and nothing moves them. Prisoners and rescued passengers are only numbers.
- No wreck icon on the map. A wreck, lifeboats and crates are drawn as unknown bodies, and the card is the only UI.
- Wreck heat is not a game setting, and the numbers are placeholders for Tweaker.
- The obsolete-design sweep counts a wreck's design and parts as in use.

## Tests

`Pulsar4X.Tests/Salvage/`: `WreckTests` (triggers, the record, save and load, targeting, forced fire, crew and lifeboats, heat,
visibility), `SalvageTests` (collection, crate expiry, the module, the strip order, the job, a full hold, range, claims, refit
repair, reverse engineering, decay at and above 40), and `SalvageApiTests` (views, commands, card wording).
