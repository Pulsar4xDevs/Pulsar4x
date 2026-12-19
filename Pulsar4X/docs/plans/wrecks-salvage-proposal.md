# Wrecks and salvage (proposal)

Status: proposal 2026-12-18 (job salvage-thrumbrood-plan-1218, branch `thrumbrood-review-1218` from DamageBranch `4ed8d7a4c`). Planning only: no game code changed. Nothing here is to be built until Jon picks the slices and answers or accepts the open questions at the end.

**Superseded in part (2026-12-19).** Jon finalized the spec on 18 Dec 2026, and slices S1 to S3 and S5 to S8 (with a basic S4) were built
to it. See [wrecks-salvage-spec.md](wrecks-salvage-spec.md): the finalized spec, how it changed the answers below (the wreck rule,
heat, crew and lifeboats, the strip order, decay, forced fire), what was built, and the defaults taken. Where the two differ, the spec
file wins.

Jon's direction (18 Dec 2026): every destroyed ship leaves a wreck, and salvage is expanded before the Thrumbrood wreck and eating work ("yes, you might want to expand on the salvage stuff first before tackling this part of the thrumbrood. the defaults sound good here."). The Thrumbrood side is slice D of [thrumbrood-combat-plan.md](thrumbrood-combat-plan.md), which builds on the slices here.

Paths are relative to `Pulsar4X/`. "Read" means checked in the code. "Inferred" means reasoned from code that was read, not run.

## Summary

- **Today a combat death leaves nothing to salvage.** A ship dies only when its last component is destroyed (`GameEngine/Damage/DamageResultApplier.cs:90-97`). By then every part is gone. What is left in its holds is thrown out as neutral cargo crates, and the entity is removed. So a wreck made at that moment would hold scrap only.
- **The proposal has two halves:**
  1. A **wreck rule**: a ship is wrecked when its last component goes (today), or when half its component mass is destroyed (new, Q-S1). The second rule is what leaves wrecks with parts still in them.
  2. A **wreck entity**: a neutral, unowned body on the dead ship's orbit that keeps the hull outline (by its design), the surviving parts and their health, the scrap of the destroyed parts, the cargo and fuel of the surviving holds and tanks, the hull's plate health, and its former owner. It is found by sensors like any body, slowly decays, and is removed when there is nothing left worth taking or the system has too many.
- **Salvage** builds on what exists:
  - cargo and fuel come out through the cargo-transfer code that already serves crates (shuttlebays);
  - a new salvage module takes parts and materials out over days, with returns at the recycling fraction times the part's health;
  - an intact foreign part gives research progress towards its tech (reverse engineering);
  - a wreck whose hull is mostly whole can be claimed and becomes a ship of the claimer's faction, to be crewed and refitted.
- **The Thrumbrood** (later, slice D of the Thrumbrood plan) eat wrecks through the same "take mass from a wreck" call the salvage module uses, and roll their jump-drive and reactor harvests on the parts they eat.

## 1. What exists today (read)

| Area | What the code does | File |
|---|---|---|
| Combat death | `DamageResultApplier.Apply` removes each component at 0 health. When none are left it calls `ShipFactory.DestroyShip`. There is no structural hit-point pool and no core. | `GameEngine/Damage/DamageResultApplier.cs:56-97` |
| `DestroyShip` | Unassigns the ship from its fleet, kills the commander, drops the cargo still aboard as crates (`CargoCrates.DropAllCargo`), and destroys the entity. Its comment lists "Create wreckage" as a step that is not built. | `GameEngine/Ships/ShipFactory.cs:152-202` |
| Other callers of `DestroyShip` | Scrapping at a colony (`ShipCrew.Scrap`) and the recycle job. Neither should leave a wreck. | `GameEngine/Ships/ShipCrew.cs:572`, `GameEngine/Industry/RecycleJob.cs` |
| Cargo crates | A destroyed hold (`StorageSpaceProcessor.ShrinkAfterHoldLost`) or a destroyed ship throws 30–70 % of the lost cargo out as 1–6 neutral crates. A crate has its own `CargoStorageDB`, an orbit that continues the ship's motion (`OrbitDB.FromVector`, else circular), a `SensorProfileDB`, a `CargoCrateDB` marker (source name, former owner, time), and is revealed to every faction with a ship in the system. A ship with a shuttlebay empties it through `CargoTransferOrder.CreateCollectCommands`, and an empty crate removes itself. Crates never decay. | `GameEngine/Storage/CargoCrates.cs`, `CargoCrateDB.cs`, `CargoTransferOrder.cs:105-118, 357-369`; tests `CargoCrateTests` |
| Crates in the UI | **No player path.** `CommandTranslator`'s transfer command refuses a partner of another faction ("The transfer partner does not belong to the faction.", `GameEngine/Api/CommandTranslator.cs:1655`), and no client window calls `CreateCollectCommands`. Crates can be collected in tests only. | |
| Recycling | A shipyard line takes a ship apart, a factory line a part. Returns are the build resources, with parts expanded into their own resources, times `GameSettings.RecycleReturnFraction` (0.5). | `GameEngine/Industry/RecycleJob.cs` (`Recycling.ReturnsOf`, `Expand`) |
| Doom asteroid pieces | A split leaves tracked fragments (`DoomFragmentDB`, with `RemoveAfter` for a piece that missed) and one `DebrisCloudDB` entity per split, which an hourly processor passes and destroys. They are revealed with `ShowNeutralEntityToFaction`. A pattern for timed removal; nothing salvageable. | `GameEngine/DoomAsteroid/DoomFragmentDB.cs`, `DebrisCloudProcessor.cs`, `DoomSplit.cs:147-192` |
| Damage results | Per slot: new health and destroyed. Armour plate ("armor.*") and support ("support.*") health go to `ShipArmorDamageDB`, which keeps only damaged plates and never kills. Breaches. `ContentsLost` (tanks and holds) is taken off the stores. `StructureLost` (metal fire) is counted only. `DebrisBody` exists in the contract, but DamageSim3D (DS3D) reports none, and no impulse. | `Pulsar4X.Damage.Abstractions/Results.cs`, `lib/DamageSim3D/README.md` ("Results"), `GameEngine/Damage/ShipArmorDamageDB.cs` |
| Ship mass after damage | `MassVolumeDB` is never lowered by damage or by a removed component (no `MassDry` write outside setup). | `GameEngine/Galaxy/MassVolumeDB.cs` |
| What can be hit | `DamageService.Prepare` drops a hit on anything without `ShipInfoDB` or with no components (`hit.Gone`). | `GameEngine/Damage/DamageService.cs:434-445` |
| Parts as cargo | `ComponentInstance` is an `ICargoable` and keeps its `HealthPercent`. A part can sit in a hold or a warehouse (refits mount from there). | `GameEngine/Engine/Components/ComponentInstance.cs` |
| Sensors | Every entity with a `SensorProfileDB` is a candidate in each scan (`SensorScan.cs:50`). With a `MassVolumeDB` it reflects starlight by its cross section (π r²) and albedo (`SensorProfileDB.TargetCrossSection_msq`). | `GameEngine/Sensors/` |
| Research | A faction's `Tech` has `ResearchProgress` and `ResearchCost`. A `ComponentDesign` names its `TechID` and `ResearchCostValue`. | `GameEngine/Tech/Tech.cs`, `ComponentDesign.cs:76-77` |
| Repair | None. `ShipArmor.RestoreAllArmorPlates` has no callers. Component health only goes down. | `ShipArmorDamageDB.cs:75-98` |
| Towing and docking | None in the engine. | |
| Design lists | `new ShipDesign(...)` does not register; `Initialise` does. The obsolete sweep deletes obsolete designs that no living ship uses. `ShipInfoDB.Design` is saved with the ship. | `GameEngine/Ships/ShipDesign.cs:372-445`, `GameEngine/Industry/ObsoleteDesigns.cs` |
| Map model | `ShipMapModels.Of(design, data)` builds the map's 3D ship from a design's layout. `EngineGameServer.GetShipModel(session, shipId)` serves it by ship id. | `GameEngine/Damage/ShipMapModels.cs`, `GameEngine/Api/EngineGameServer.cs:402-408` |

## 2. When a ship becomes a wreck

### The wreck rule (new; Q-S1)
A ship is **wrecked** at the end of `DamageResultApplier.Apply` when either holds:
1. its last component is gone (today's rule; the wreck then holds hull and scrap only);
2. half or more of its component mass is destroyed: the summed `MassPerUnit` of the parts it has lost, against the design's parts (`ShipDesign.Components`), is at least `WreckAtLostComponentShare` (default 0.5).

Rule 2 is the same as the Thrumbrood kill rule's "half the organ mass" (Jon's Q4 answer), so ships and creatures die the same way. It changes how long every ship lasts in a fight, so it waits on Jon (Q-S1). With rule 2 off, wrecks still form, but they hold scrap only.

Only combat death leaves a wreck. Scrapping and recycling call `DestroyShip` too, so the wreck is made in `DamageResultApplier`, not in `DestroyShip`.

### What happens, in order
`Wrecks.WreckAndDestroy(ship)` does both steps below. It is called from the death branch of `DamageResultApplier.Apply`, and from the Thrumbrood daily pass when a creature starves (Thrumbrood plan, slice A). Those are its only two callers.
1. `Wrecks.FromShip(ship)` makes the wreck entity (section 3). It moves the cargo of the surviving holds and tanks into the wreck's store, so the ship's holds are empty afterwards.
2. `ShipFactory.DestroyShip(ship)` runs unchanged. `DropAllCargo` finds nothing left, so it throws no crates. Crates still come from holds destroyed earlier in the fight (`ShrinkAfterHoldLost`, unchanged).
3. The crew is lost with the ship, as today (Q-S8 asks about escape pods).

A pending hit on the dead ship in the same step is dropped as it is today (`hit.Gone`). A wreck has no `ShipInfoDB`, so it cannot be shot.

## 3. The wreck entity

A new entity (not the ship entity kept alive). A new id stops old orders, fleets, targeting and the ship lists from treating it as a ship. It carries:

| Datablob | Holds |
|---|---|
| `WreckDB` (new, `GameEngine/Salvage/WreckDB.cs`) | see below |
| `CargoStorageDB` | the surviving holds' and tanks' contents (cargo, fuel, ordnance, spare parts). One `TypeStore` per store type, sized to what it holds, as a crate's is. |
| `MassVolumeDB` | the wreck's mass (below) and the design's volume |
| `PositionDB`, `OrbitDB` | the ship's motion continued, made the way `CargoCrates.MakeOrbit` does it: `OrbitDB.FromVector` from the ship's relative state, else a circular orbit at its radius. A ship in warp or on an escape path gets the circular fallback. |
| `SensorProfileDB` | reflected light from its cross section and albedo (section 5) |
| `NameDB` | "Wreck of <ship name>" |

Owner: `Game.NeutralFactionId`, as crates. Any faction may salvage it.

### `WreckDB`
- `Design`: the dead ship's `ShipDesign`, by reference. It gives the hull outline and the map model, and it is also the record of what the ship was. It is the same object as the former owner's design, so it costs nothing extra in the save. The obsolete sweep must count a wreck as a user (slice S1 test).
- `FormerOwnerId`, `FormerShipName`, `DiedAt`.
- `Parts`: one `WreckPart` per surviving component: `SlotId`, `Design` (the `ComponentDesign`, by reference), `Health` (0..1). Not a `ComponentInstancesDB`: a wreck has no abilities to install, and a plain list keeps install hooks, processors and recalcs away from it.
- `Scrap`: resources (cargo id → units) left from the destroyed parts: each destroyed part's resources, expanded as `Recycling.ReturnsOf` does, times `DestroyedScrapShare` (default 0.3).
- `PlateHealth`: a copy of `ShipArmorDamageDB.PlateHealth` (only the damaged plates). `HullHealth` is computed from it: 1 − the damaged share of the plates, by plate count.
- `HullMass_kg`: the design's armour and support mass (`ShipDesign` armour mass plus `SupportMassKg`), times `HullHealth`.
- `HullTaken_kg`: hull mass already cut away by salvage or eaten.
- `Salvors`: nothing. Salvage progress lives on the salvaging ship's order (section 6), so two factions can work one wreck.

Mass = hull mass left + the parts' mass (`MassPerUnit`) + the scrap's mass + the cargo's mass. It is updated whenever something is taken.

### What it does not keep
- The DS3D session (`ShipDamageStateDB`): a wreck is never hit again, so holes, air and fires end at death. A metal fire still burning stops (see the agent note "A destroyed component drops the DamageSim3D session, and a wreck's metal fire with it"). Default; Q-S9.
- Crew, the commander, fleet membership, orders.

### Creature wrecks
A dead Thrumbrood leaves a wreck by the same call. Its parts are its living organs (each a `WreckPart` with its organ design). Its `Design` is its body design (Thrumbrood plan, slice B), which the wreck keeps by reference after the creature's entry leaves `ThrumbroodFactionDB.Bodies`. The organs' resources are chitin, tissue and biomass (Thrumbrood plan, slice A). `WreckDB.FormerOwnerId` is the Thrumbrood faction, and a flag is not needed: the parts tell.

## 4. How DS3D damage feeds what can be recovered

The damage engine decides what is left. Salvage only reads it:

| Engine result | Becomes, in the wreck | Recovered as |
|---|---|---|
| A slot with health h > 0 | a `WreckPart` at health h | h ≥ `RecoverPartHealth` (0.5): the part itself, a `ComponentInstance` at health h. Below: its resources × `RecycleReturnFraction` × h. |
| A destroyed slot (removed during the fight) | scrap: its resources × `DestroyedScrapShare` | materials, × `RecycleReturnFraction` |
| Plate health (`ShipArmorDamageDB`) | `PlateHealth`, `HullHealth` | armour material × hull mass left × `RecycleReturnFraction`; and the claim gate (section 6.4) |
| `ContentsLost` | already off the stores before death | what is left in surviving tanks and holds |
| A destroyed hold or tank | its cargo already thrown out as crates | the crates (unchanged) |
| `StructureLost` (burned metal) | not applied, as now (information only) | none. Q-S9 asks if burned mass should come off the hull. |
| Destroyed magazine | cooked off or thrown clear, as now | nothing |

The resources of a part come from its design's `ResourceCosts`. For a foreign part, nested part ids are expanded through the former owner's `FactionInfoDB.ComponentDesigns` (looked up by `FormerOwnerId`); a part id that cannot be expanded is kept as a resource and dropped if it is not a cargo good. Creature organs have resources from Thrumbrood slice A (chitin, tissue).

## 5. Finding wrecks

- **At death:** the wreck is revealed (`ShowNeutralEntityToFaction`) to the former owner and to every faction that had the dead ship as a sensor contact at that moment (`manager.GetSensorContacts(faction).SensorContactExists(ship.Id)`). They saw it die. This is narrower than crates, which go to every faction with a ship in the system. Default; Q-S4.
- **Afterwards:** a wreck has a `SensorProfileDB` and a `MassVolumeDB`, so the ordinary scan finds it by reflected starlight like a small asteroid: π r² from its volume, at `WreckAlbedo` (default 0.2, darker than a painted hull's 0.5: burned and broken). A 2 000 t wreck is about as bright as a ship of its size at 40 %.
- **Heat:** none, as a default. A short thermal tail (cooling over days) would make fresh wrecks easier to find. It needs an emission entry on the profile and is left for later (Q-S5).
- A wreck is a sensor contact, not a hostile ship: `MissileTargeting.IsHostileShip` needs `ShipInfoDB`, so no weapon or point defence aims at one (inferred).

## 6. Salvage gameplay

### 6.1 Cargo and fuel (shuttlebays)
- A wreck's `CargoStorageDB` is emptied exactly as a crate's is: a ship with a shuttlebay (`CargoTransferAtb`) runs `CargoTransferOrder` with the wreck as the other half. `IsValidCommand`'s neutral-crate case (`CargoTransferOrder.cs:357-369`) is widened to `CargoCrates.IsCrate(e) || Wrecks.IsWreck(e)`.
- Fuel is cargo in tanks, so it comes out the same way. So do spare parts and ordnance.
- **The player path** (missing today for crates too): `CommandTranslator` accepts a neutral crate or wreck as the transfer partner, as the source only. The transfer window lists nearby crates and wrecks as partners. This also gives crates the UI they lack.
- No salvage module is needed for cargo. This slice is useful on its own.

### 6.2 The salvage module: parts and materials
- **New attribute `SalvageAtb`** (`GameEngine/Salvage/SalvageAtb.cs`): `Rate_kgPerDay` (hull and part mass it can cut free a day) and `Range_m` (default 1 000 m, the same idea as the transfer range). Install adds nothing: the order reads the design.
- **New basemod template** `salvage-module` (in `GameData/basemod/TemplateFiles/storage.json` or a new section beside the shuttlebay; Tweaker numbers) behind a new tech `salvage-operations` (cheap, early). Basemod only; sol-trade unchanged.
- **New order `SalvageWreckOrder`** (an `EntityCommand`, like `CargoTransferOrder`): the ship must be within `Range_m` of the wreck and stay there. Each day a processor (`SalvageProcessor`, a daily hotloop on a small `SalvageJobDB` on the ship) spends the ship's salvage rate on the wreck in this order, by default (Q-S6):
  1. parts at or above `RecoverPartHealth`, best first (a part is taken whole once its mass is paid);
  2. the other parts, into materials;
  3. scrap;
  4. the hull, into its armour material.
- What comes out goes into the ship's own holds: a whole part as a `ComponentInstance` at its health (general storage), materials as cargo goods. A full hold pauses the job, with a reason, as the recycle job does.
- The same "take this much mass from the wreck" call (`Wrecks.Take(wreck, kg, order)`) is used by the Thrumbrood to eat (section 10).
- Crew: the salvage module is a work part, so the work factor (`ShipCrew.WorkFactor`) scales its rate, as for shuttlebays.
- When the wreck has nothing left, it is removed.

### 6.3 Reverse engineering
- When a whole **foreign** part (former owner ≠ the salvor's faction) arrives in the salvor's hold, and its design names a `TechID` that the salvor's faction has not researched, the faction's `Tech` for that id gains `ReverseEngineerShare` (default 0.25) × `ResearchCost` of progress. That happens once per design per faction, so a stack of the same part counts once (recorded in a small set on a new `SalvageFactionDB`). Progress never completes a tech by itself: it is capped at cost − 1, so a lab still finishes it. Default; Q-S7.
- The part itself can be kept, or recycled at a colony for materials (existing component recycling). Mounting a foreign part in a refit needs the design in the faction's lists. That waits for the tech, and is not part of this proposal.
- **Creature organs** have no `TechID`. In the first slices they give materials only. Thrumbrood tech (bio-armour from chitin, a spine gun) is for Tweaker later (Q-S10).
- Whole parts of the salvor's own faction are simply spare parts.

### 6.4 Claiming and repairing a hull
- A wreck can be claimed when `HullHealth` ≥ `ClaimHullHealth` (default 0.6) and it still has at least one part. A ship with a salvage module orders `ClaimWreckOrder`, works for `ClaimDays` (default 5 × wreck mass in kt, at least 1 day; Tweaker) within range, and then:
  1. a new ship is made from `WreckDB.Design` for the salvor's faction (`ShipFactory.CreateShip`) at the wreck's position, with the wreck's orbit;
  2. every component the design gave it is removed, and each `WreckPart` is added back with its slot id and health, so the saved layout still applies (`ShipSceneBuilder` uses the design's layout when every live slot is in it; inferred to hold for a subset);
  3. the plate health and the cargo are copied over;
  4. the wreck entity is removed.
- **Crew.** The claimed ship starts with no crew. The salvage ship moves a prize crew across: whatever it has aboard above its own need, up to what the claimed ship needs (`ShipCrewDB.Aboard` on both). With no spare crew, the claimed ship is a hulk that cannot move until crewed (Q-S8).
- **The design.** A foreign design is not added to the claimer's design lists (the same rule as the Thrumbrood body designs). The ship can still be refitted at a yard to one of the claimer's own designs, which is the repair path. A refit to its own design, which would rebuild the foreign parts, waits for those parts' techs.
- **Repair.** There is no repair in the game. A refit at a shipyard replaces the missing and damaged parts, and `RestoreAllArmorPlates` gets its first caller when the refit finishes. A health repair over time is a separate plan, not part of this one (Q-S11).
- Claiming a creature wreck is refused: a body is not a ship anyone can crew (Jon's Q17: no orders to creatures).

### 6.5 Tugs and towing (later)
Moving a wreck to a yard needs a tow: a tug and a wreck moving as one body. There is no towing or docking in the engine, so this is a Kepler request, not part of these slices. Until then, salvage happens on site, and a claimed hull flies to the yard on its own engines if they survived.

## 7. Decay and cleanup

- **A daily `WreckProcessor`** (hotloop on `WreckDB`, at a 12 h offset like the obsolete sweep and the Thrumbrood pass, so it adds no new step boundary). For each wreck:
  - each part loses `PartDecayPerYear` (default 0.05) of health, pro rata for the days since the last pass; scrap and cargo do not decay;
  - the wreck is removed when its salvageable mass (hull left + parts + scrap + cargo) is under `WreckMinMass_kg` (default 1 000 kg).
- **A system cap.** When a system holds more than `MaxWrecksPerSystem` (default 40) wrecks, the processor removes the lightest wrecks first until it is back at the cap (ties: the oldest, then the lowest id). The cap is checked when a wreck is made and in the daily pass.
- Removing a wreck logs nothing to the player unless a faction had it as a contact. That faction gets a one-line event ("The wreck of X has broken up").
- Crates get the same daily rule (Q-S12): a crate untouched for `CrateLifetime_days` (default 365) is removed. Today they live for ever.
- Orbital decay into an atmosphere is not modelled (no drag on orbits). That is Kepler's area.

## 8. Map and UI (basic)

- **Projector:** a `WreckView` (new, `Pulsar4X.Api`) for an entity with `WreckDB`: name, former owner, design name, mass, hull health, the parts (design name and health), the scrap and cargo summaries, and the days left at the current decay rate. `GameProjector` fills it next to the crate and debris-cloud views (`GameProjector.cs:364`).
- **Map model:** `EngineGameServer.GetShipModel` also answers for a wreck, from `WreckDB.Design` (`ShipMapModels.Of`). The client draws it with the ship icon code (`Pulsar4X.Client/Rendering/Icons/ShipIcon.cs`), darkened, with no engine glow, no faction colour, and a slow tumble (a fixed spin per wreck from its id, look only). Missing parts are not cut out of the model in the first slice.
- **Label:** "Wreck of <ship>" in grey; a small broken-hull glyph when zoomed out.
- **Selection panel:** a "Wreck" section in the entity info window: the `WreckView` fields, the hull health bar, the parts list with health bars, and buttons for the orders the selected ship can give: Collect cargo (shuttlebay), Salvage (salvage module), Claim (salvage module, hull whole enough).
- **Crates** get the same Collect button.
- No new window.

## 9. Save size and performance

- **Size.** A wreck is one entity with a short `WreckDB`: references to designs the save already holds, one small record per surviving part (slot id, design reference, health), a scrap dictionary of a few goods, the damaged-plate dictionary, and a crate-sized `CargoStorageDB`. Estimated at about 1–4 KB of JSON for a frigate, and at most about 20 KB for a big ship with 200 surviving parts (inferred from the crate and ship blobs, not measured). With the cap of 40 per system, this stays small next to a system's ships.
- **Not saved:** no `ComponentInstancesDB`, no DS3D blob, no `ShipInfoDB`.
- **Per step:** a wreck's orbit is a Kepler orbit (closed form, no integration). The daily pass is O(wrecks). The sensor scan is the cost that grows: every sensor checks every `SensorProfileDB` entity each scan, so 40 wrecks add 40 candidates per scan per sensor. That is the reason for the cap. The scan already handles hundreds of asteroids, so this is inferred to be acceptable. Slice S2 has a test that measures it.
- **Many deaths in one step** (a swarm fight): each `Wrecks.FromShip` is a few small allocations plus one orbit solve, far below one DS3D hit (agent-notes "Most of a ship hit's time is rebuilding its damage scene").
- **Determinism:** no random draws in the wreck itself. Decay is deterministic. The cap's order is fixed (mass, then time, then id).

## 10. The Thrumbrood later (eating, harvesting)

This is slice D of [thrumbrood-combat-plan.md](thrumbrood-combat-plan.md), built after S1–S3 and S6 here. In short:
- **Eating a wreck.** A creature with mandibles, within `BiteRange_m` of a wreck, with no hostile armed ship within `WreckSafeRange_km`, takes `Wrecks.Take(wreck, kg, WreckTakeOrder.Eat)` each daily pass. kg = its bite rate on wrecks × days. The eat order is scrap first, then hull, then the parts, lightest first. The eaten mass feeds the creature at `WreckGrowthYield`, or at `SiblingGrowthYield` for a Thrumbrood wreck. It goes to the gut first once the gut is a store (Thrumbrood slice C).
- **Harvesting.** When a part with a `JumpDriveAtb` or a fuelled `EnergyGenerationAtb` is eaten whole, the creature rolls `HarvestChance_Jump` or `HarvestChance_Reactor` on the system RNG for the faction trait (thrumbrood.md §6). A part a salvor took first is gone, so salvage can deny the creatures their drives.
- **Living ships** are bitten until they are wrecked (rule 2 makes that sooner), then eaten as wrecks. Jon's Q12 (prefer prey with jump drives and reactors) is a hunt-target rule in slice E.
- **Siblings and rival candidates** are eaten as wrecks.

## Slices (build order)

Each slice is small and tested on its own. Test names are suggestions. Every test lives in `Pulsar4X.Tests/Salvage/`.

| Slice | What | Files | Focused tests |
|---|---|---|---|
| **S1. The wreck entity** | `WreckDB`, `WreckPart`; `Wrecks.FromShip` (parts, scrap, plates, cargo moved, orbit, mass, name, reveal to the former owner and to the factions that had the ship as a contact); `Wrecks.WreckAndDestroy` (`FromShip`, then `DestroyShip`) replaces the plain `DestroyShip` call in `DamageResultApplier.Apply`'s death branch; `Wrecks.IsWreck`; the obsolete sweep counts a wreck's design as in use. Wreck rule 1 only (last component). | new `GameEngine/Salvage/WreckDB.cs`, `Wrecks.cs`; changed `DamageResultApplier.cs`, `ObsoleteDesigns.cs` | `AShipKilledInCombat_LeavesAWreckOnItsOrbit`; `AScrappedOrRecycledShip_LeavesNoWreck`; `AWreck_HoldsTheScrapOfItsDestroyedParts`; `AWreck_IsSeenByTheFactionThatWatchedItDie_AndNotByOthers`; `AWreck_CannotBeHit` (a queued hit on it is dropped); `AWreck_SurvivesSaveAndLoad_WithItsDesign` (also after the former owner's design is made obsolete). |
| **S2. Decay and cleanup** | `WreckProcessor` (daily): part decay, removal under `WreckMinMass_kg`, the system cap; crate lifetime. | new `GameEngine/Salvage/WreckProcessor.cs`; changed `CargoCrates.cs` (a `LastTouched` on `CargoCrateDB`) | `AWrecksParts_LoseHealthOverAYear`; `AWreckBelowTheMinimumMass_IsRemoved`; `TheSystemCap_RemovesTheLightestWreckFirst`; `AnUntouchedCrate_IsRemovedAfterItsLifetime`; `FortyWrecks_AddLittleToASensorScan` (a timing guard against a baseline, loose bound). |
| **S3. The wreck rule** (Q-S1) | Rule 2: wrecked at `WreckAtLostComponentShare` of the design's part mass. The cargo of the surviving holds moves to the wreck, so no crates for it. A game setting, on by default. | changed `DamageResultApplier.cs`, `GameSettings.cs` | `AShipThatLosesHalfItsPartMass_IsWrecked_WithItsSurvivingParts`; `AShipThatLosesLess_FightsOn`; `AWreckedFreighter_KeepsTheCargoOfItsWholeHolds_AndThrowsNoCrates`; `WithTheRuleOff_OnlyTheLastPartKills` (the old behaviour). |
| **S4. Seen and drawn** | `WreckView` and the projector; `GetShipModel` for wrecks; the client's dark ship icon and label; the selection panel (read-only). | new `Pulsar4X.Api/WreckView.cs`; changed `GameProjector.cs`, `EngineGameServer.cs`, client icon and entity info display | `TheProjector_ShowsAWreck_WithItsPartsAndHullHealth`; `GetShipModel_AnswersForAWreck_FromItsDesign`. |
| **S5. Cargo and fuel** | Wreck as a transfer partner; `CommandTranslator` accepts a neutral crate or wreck as source; transfer window lists them; Collect buttons. | changed `CargoTransferOrder.cs`, `CommandTranslator.cs`, `CreateTransferWindow.cs`, the panel | `AShipWithAShuttlebay_EmptiesAWrecksFuel`; `ThePlayerCommand_CollectsACrate` (closes the crate UI gap); `ACommandCannotPutCargoIntoAWreck`. |
| **S6. The salvage module** | `SalvageAtb`; basemod `salvage-module` template and `salvage-operations` tech; `SalvageWreckOrder`, `SalvageJobDB`, `SalvageProcessor`; `Wrecks.Take` (shared with the Thrumbrood); the recovery table (section 4). | new `GameEngine/Salvage/SalvageAtb.cs`, `SalvageWreckOrder.cs`, `SalvageProcessor.cs`; basemod `storage.json` (or `industry` section), `techs.json`; changed `Recycling.ReturnsOf` (take the fraction and the faction to expand with) | `SalvagingAWholePart_PutsItInTheHold_AtItsHealth`; `ABadlyDamagedPart_ComesOutAsMaterials_ScaledByHealth`; `Scrap_ComesOutAtTheRecycleFraction`; `AFullHold_PausesTheJob_WithAReason`; `AnEmptiedWreck_RemovesItself`; `TwoFactions_CanSalvageOneWreck`. |
| **S7. Reverse engineering** | `SalvageFactionDB` (designs already studied); progress on first recovery of a foreign part, capped at cost − 1. | new `GameEngine/Salvage/ReverseEngineering.cs` | `AForeignPart_GivesAQuarterOfItsTech_Once`; `ItNeverFinishesATech_OnItsOwn`; `AnOwnPart_GivesNothing`; `AnOrgan_GivesNothing_ForNow`. |
| **S8. Claiming a hull** | `ClaimWreckOrder`; new ship from the wreck's design with its surviving parts, plates and cargo; prize crew; claimed ship off the design lists; refit to an own design restores plates. | new `GameEngine/Salvage/ClaimWreckOrder.cs`; changed `ShipRefitJob` completion (`RestoreAllArmorPlates`) | `AWholeEnoughHull_CanBeClaimed_AndKeepsItsPartsAndSlots`; `ABrokenHull_CannotBeClaimed`; `AClaimedShip_UsesItsSavedLayout_NotARe-solve`; `TheClaimer_GetsAPrizeCrew_FromTheSalvageShip`; `ACreatureWreck_CannotBeClaimed`; `AClaimedShip_SurvivesSaveAndLoad`. |
| **S9. Towing** (later) | A Kepler request. | | |

The recommended first build is S1 + S2 + S3 together: wrecks appear, hold real parts, and clean themselves up. S5 then makes them useful with no new part. The Thrumbrood slice D needs S1, S2, S3 and S6 (`Wrecks.Take`).

## Open questions for Jon (each with a default)

- **Q-S1. The wreck rule: is a ship wrecked at half its part mass lost, or only when the last part goes?** Default: half the part mass (`WreckAtLostComponentShare` 0.5), as a game setting, on. Ships then die sooner, and wrecks hold parts. It matches the Thrumbrood kill rule.
- **Q-S2. Is the wreck a new entity, or the dead ship kept with its ship parts stripped?** Default: a new entity. Nothing that knows ships needs a "dead ship" check.
- **Q-S3. Who owns a wreck?** Default: no one (neutral, as crates). Any faction may salvage. The former owner has no special right.
- **Q-S4. Who sees a new wreck?** Default: the former owner and every faction that had the ship as a contact when it died. Others find it by sensors.
- **Q-S5. Should a fresh wreck give off heat for a while?** Default: no, reflected light only, for now.
- **Q-S6. In what order does salvage take things?** Default: good parts, then the other parts as materials, then scrap, then the hull. A player choice of what to take first is for later.
- **Q-S7. Reverse engineering: how much, and can it finish a tech?** Default: a quarter of the tech's cost, once per foreign design, never past cost − 1.
- **Q-S8. Crew: lost with the ship? Prize crews for a claim?** Default: the crew is lost (as today; no escape pods). A claim takes a prize crew from the salvage ship's spare crew.
- **Q-S9. Does a wreck keep its DS3D state (a fire burning on), and should burned structure come off the hull?** Default: no and no. The session ends at death. `StructureLost` stays information only.
- **Q-S10. Thrumbrood organs as research?** Default: materials only (chitin, tissue, biomass) in these slices. A Thrumbrood tech line is Tweaker's, later.
- **Q-S11. Repair.** Default: a refit at a shipyard is the only repair, and it restores the plates. Repairing health over time (a repair bay, a damage-control crew) is a separate plan.
- **Q-S12. Crate lifetime.** Default: an untouched crate is removed after 365 days. Today they last for ever.
- **Q-S13. The system cap.** Default: 40 wrecks per system, the lightest removed first.
- **Q-S14. Can wrecks be shot (to deny them to an enemy or the Thrumbrood)?** Default: no. A wreck has no `ShipInfoDB`, so the damage service drops hits on it.

## Tweaker flags (new, all placeholders)

`WreckAtLostComponentShare` 0.5, `DestroyedScrapShare` 0.3, `RecoverPartHealth` 0.5, `WreckAlbedo` 0.2, `PartDecayPerYear` 0.05, `WreckMinMass_kg` 1 000, `MaxWrecksPerSystem` 40, `CrateLifetime_days` 365, `ReverseEngineerShare` 0.25, `ClaimHullHealth` 0.6, `ClaimDays` per kt 5, the salvage module's `Rate_kgPerDay` and `Range_m` (1 000 m), and the `salvage-operations` tech cost. `RecycleReturnFraction` (0.5) is the existing one.

## Kepler requests
1. Towing: a tug and a wreck moving as one body (S9).
2. (Optional) orbital decay of low wrecks into an atmosphere.
