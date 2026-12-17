# The Thrumbrood, tooled up: combat, damage and body design (proposal)

Status: proposal 2026-12-18 (job thrumbrood-review-1218, branch `thrumbrood-review-1218` from DamageBranch `4ed8d7a4c`). Review and proposal only: no game code changed. It extends [thrumbrood.md](thrumbrood.md) (slices 1–2 built, slices 4–6 not built). Nothing here is to be built until Jon picks the slices and answers or accepts the open questions at the end.

**Update 2026-12-18:** Jon answered Q1, Q2, Q4, Q6, Q7, Q11–Q14 and Q17, and accepted the defaults for the rest. He also added a healing rule. The build plan for slices A, B, C and F (healing), and D after the salvage slices, is [thrumbrood-combat-plan.md](thrumbrood-combat-plan.md). The settled answers are listed at its top. Wrecks and salvage, which D builds on, are in [wrecks-salvage-proposal.md](wrecks-salvage-proposal.md). Where this proposal and the plan differ, the plan wins. The main differences:
- regrowth is Jon's healing rule (plan, slice F), not "Regrowth (slice F)" in §3;
- slice D is smaller, because the wreck entity is general salvage.

Jon's ask (18 Dec 2026): "look over the thrumbrood, now we've got the mechanics of combat, damage, and ship design mostly worked out, we should be able to get them tooled up."

Paths are relative to `Pulsar4X/`. "Read" means checked in the code. "Inferred" means reasoned from code that was read, not run.

## Summary

The creatures are already ordinary ships with real organ components, so most of the combat stack reaches them with little new code. Five things stand in the way:

1. **A destroyed organ comes back for free.** `ThrumbroodOrgans.Sync` re-installs any organ whose component is gone, at full health and full mass, on the next daily pass (`GameEngine/Thrumbrood/ThrumbroodOrgans.cs:29-47`, called from `ThrumbroodProcessor.cs:66-70`). Today a creature can only be killed by losing every organ in one hit (`GameEngine/Damage/DamageResultApplier.cs:90-97`).
2. **The body has no shape of its own.** The larva design has no slots and 0 mm armour. Every hit re-solves a layout from the organs (`ShipSceneBuilder.LayoutFor`, `GameEngine/Damage/ShipSceneBuilder.cs:315-324`), and that layout has no armour plates. The map draws the empty larva outline. The organs are stainless steel at 1000 kg/m³ in DamageSim3D (DS3D).
3. **An organ can carry only one attribute.** `ThrumbroodOrgans.NewDesign` adds exactly one attribute (`ThrumbroodOrgans.cs:75-87`). A weapon needs `GenericWeaponAtb` plus its weapon attribute, a fire control, and for a laser a `PowerConsumerAtb`.
4. **No code fires a ship's weapons on its own.** Only colonies (`GameEngine/Weapons/GroundStrike/PlanetaryDefenceProcessor.cs`) and point defence fire without a player order.
5. **Creatures cannot take move orders and cannot move.** They have no bridge, so `ShipCrew.Automated` is true (`GameEngine/Ships/ShipCrew.cs:223-226`). `CommandTranslator` refuses every ship move command for an automated ship (`GameEngine/Api/CommandTranslator.cs:200-202, 1451`). They also carry no propellant, and the ion drive cannot grow (`NewtonionThrustAtb.OnComponentUninstallation` is empty, `GameEngine/Movement/NewtonMove/NewtonionThrustAtb.cs:106-109`).

The recommended order:
- **A. Make the body killable and honest.** Organs can be lost, mass follows the living organs, there is a kill rule, and organs are made of chitin and tissue.
- **B. Give each creature one body design of its own.** It is kept off the faction's design list and laid out again only at growth steps. The carapace becomes real armour.
- **C. Give the organs weapons.** Mandibles bite, the spine launcher fires spines, heat vents act as point defence, and the crown is a beam.
- **D. Add wrecks, eating and harvesting.**
- **E. Write the combat AI.**
- **F. Add regeneration.**
- **G. Add queen rivalry, migration and the start setting.**

## What is built now (read)

| Area | Built | File |
|---|---|---|
| Creature = ship + `ThrumbroodDB` (stage, growth, organs, queen state) | yes | `GameEngine/Thrumbrood/ThrumbroodDB.cs` |
| Faction, larva design (no parts, `plastic-armor` 0 mm), larva spawn, queen seeding, one queen per system, queen loses jump | yes | `ThrumbroodFactory.cs` |
| Feeding, 100 kg chunks enlarge a random organ, 12 triggers each add an organ | yes | `ThrumbroodGrowth.cs` |
| Organs as components: solar (`EnergySolarGenerationAtb`), store (`EnergyStoreAtb`), ion drive (`NewtonionThrustAtb`, sized once), sensor (`SensorReceiverAtb`), mandibles (`ThrumbroodMandiblesAtb`, eating only); the other six are the marker `ThrumbroodOrganAtb` | yes | `ThrumbroodOrgans.cs`, `ThrumbroodOrganAtb.cs` |
| Daily pass: sync organs, the queen's reserve from solar, grazing the asteroid it orbits or one within 100 km, spawning, new-queen timer | yes | `ThrumbroodProcessor.cs` |
| Portraits per stage and queen | yes | `GameProjector.ShipCaptainPortrait` (see thrumbrood.md §11) |
| Tests | `ThrumbroodTests` (16), `ThrumbroodSlice2Tests` (10), two portrait test files | `Pulsar4X.Tests/` |
| Wrecks, eating ships, jump/reactor harvesting | no (no wreck entity exists; `ShipFactory.DestroyShip` has only a "Create wreckage" comment, `GameEngine/Ships/ShipFactory.cs:158`) | |
| Weapons, armour, point defence, kill rule, regeneration | no | |
| AI, movement, propellant, seeding in a scenario | no | |

---

## 1. Organs as components

### What exists
- One `ComponentDesign` per organ per creature. Its id is `thrumbrood-<entityId>-<organId>` and it is not in `FactionInfoDB`. It is installed with `Entity.AddComponent` and resized in place as the organ grows (`ThrumbroodOrgans.cs:29-47, 58-91, 97-132`).
- The organ's attribute is picked by a `switch` on the template id (`ThrumbroodOrgans.cs:75-86`).
- The `TemplateID` it sets (`solarArray`, `ion-engine`, `passive-sensor`, `battery-bank`) also picks up those templates' basemod Shape blocks in the layout solver (`GameEngine/Ships/Layout/ShipDesignLayout.cs:104-127`):
  - the solar skin becomes port/starboard surface panels;
  - the ion drive becomes an aft nozzle;
  - the sensor pits become a fore dish with a 120° arc;
  - the store becomes an internal battery.
- The mandibles and the marker organs get the default box.
- No combat or damage code needs a component design to be in `FactionInfoDB` or to have research behind it. The only `FactionInfoDB` lookup, `MagazineCookOff.Take`, is null-safe (`GameEngine/Damage/MagazineCookOff.cs:131-132`). This was confirmed by both surveys.

### What is missing
1. **An organ with more than one attribute.** A spine launcher needs `GenericWeaponAtb`, `KineticWeaponAtb` and a fire control. `WeaponState` throws without `GenericWeaponAtb` (`GameEngine/Weapons/WeaponGeneric/WeaponState.cs:51`).
2. **An organ that is lost stays lost.** Today `Sync` resurrects it (see Summary, point 1).
3. **Mass only from living organs.** `ThrumbroodDB.OrganMass_kg` and `ThrumbroodGrowth.UpdateMass` still count destroyed organs (`ThrumbroodDB.cs:64`, `ThrumbroodGrowth.cs:61-65`). Separately, damage never lowers `MassVolumeDB`: `StructureLost` is counted, not applied (`DamageResultApplier.cs:22-23, 36-37`). That is true for all ships, not only creatures.
4. **A material.**
   - Organs have no `ResourceCosts`, so DS3D gets the default component material: stainless-steel physics at the design's density (`ShipSceneBuilder.cs:486-500, 1191-1196`).
   - The fix is data only. Add two PartMats in basemod `particleMaterials.json` (`thrumbrood-chitin`, `thrumbrood-tissue`), each with a resource that names it, and give each organ `ResourceCosts` in them.
   - The armour side works the same way: an `Armor` entry with `PartMatUniqueID` (as `hdpe-armor` does in `GameData/basemod/TemplateFiles/armor.json`).
5. **Weapon resize.** `GenericFiringWeaponsDB` copies magazine and reload numbers when weapons are added (`GameEngine/Weapons/WeaponGeneric/GenericFiringWeaponsDB.cs:115-119`). Resizing a weapon organ in place does not reach a weapon that is already firing.
6. **The ion drive cannot grow, and there is no propellant** (thrumbrood.md Kepler notes 2 and 3; still true, `NewtonionThrustAtb.cs:106-109`).

### Recommended design
- **An organ recipe, not a switch.** Replace the single-attribute `switch` with a function that returns the organ's attribute list (`List<IComponentDesignAttribute>`), all installed on the one component. A per-organ `Resize` then walks each attribute it knows. It stays a plain `switch` on the organ's template id, with one case per organ kind and no new abstraction.
- **Organ health is the component's health.**
  - `ThrumbroodOrgan` gets a `Lost` flag. When `DamageResultApplier` removes an organ's component, the next `Sync` sees the component is missing. It marks the organ `Lost` and does **not** re-install it.
  - The organ's record keeps its mass as the size it would regrow to. `OrganMass_kg` and `UpdateMass` count only organs that are not lost.
  - Regrowing is slice F.
- **Materials (data, basemod).**
  - `thrumbrood-chitin`: dense, stiff and brittle, about 1 400 kg/m³ with low melting.
  - `thrumbrood-tissue`: about 1 050 kg/m³, water-like thermal, no yield strength to speak of.
  - Shells and plates (carapace, mandibles, spines) are chitin. Everything else is tissue with a chitin share.
  - All numbers are Tweaker's.
- **Shapes.** For now, keep borrowing the real templates' Shape blocks through `TemplateID`. They already put the solar organs on the surface and the drive aft, which is what the damage model needs. Organic shapes (`Sphere` or `Domed` zones, `ComponentShapeSpec.cs:125-156`) come later as their own Shape-only templates in basemod. That is a look task for Bonestell, not a blocker.
- **The ion drive.** This stays a Kepler request: a symmetric `NewtonionThrustAtb` uninstall, or a rebuild of the thrust ability from the installed parts. Until it lands, the drive keeps the thrust it grew in with.
- **Propellant: the gut.** The gut becomes a real store, a `CargoStorageAtb` for one new cargo good, `thrumbrood-biomass`. Food goes into the gut first. The ion drive burns biomass (`IonFuelType` = `thrumbrood-biomass`). Spines reload from it, and regrowth draws on it. This uses existing mechanics for each use:
  - cargo storage;
  - fuel for the Newton drive;
  - kinetic reload through `LoadFromCargo` (`GameEngine/Weapons/WeaponKinetic/KineticWeaponAtb.cs:222-241`);
  - a contents solid in the DS3D scene, so a gut hit spills biomass.

  It means the gut must come before the ion drive in the stage order, or the larva needs a small built-in store (open question Q3).

## 2. Weapons and defences

### What exists (read)
- **The firing chain.** It runs `GenericWeaponAtb` → `WeaponState` → fire control (`BeamFireControlAtbDB`, the only fire-control attribute) → `GenericFiringWeaponsProcessor`, once a second (`GameEngine/Weapons/WeaponGeneric/GenericFiringWeaponsProcessor.cs:31-92`). A weapon with no fire control throws (inferred, line 43).
- **Lock.** The fire control must lock with its own torch (`RequireActiveLock = true`). It is cued by a faction sensor contact or for 600 s after `SetTarget` (`GameEngine/Weapons/WeaponFireControl/FireControlTracking.cs:85-151`).
- **Beam.** `GenericBeamWeaponAtb` → `BeamWeaponProcessor` → `BeamHit`. A beam with `PowerConsumerAtb` adds auxiliary demand while engaged, and its reload scales with the share of power served (`GameEngine/Energy/LaserEngagement.cs`).
- **Kinetic.** `KineticWeaponAtb` → `KineticSalvoProcessor.FireSalvo` (public static) → `KineticHit`. The capacitor energy is drawn through `ShipPower.DrawEnergy`: spare plant output first, then the batteries (`KineticWeaponAtb.cs:194-200`; `GameEngine/Energy/ShipPower.cs:19-71`). Creatures already have a plant and a store from their solar and store organs.
- **Missiles.** These need an `OrdnanceDesign` registered on a `FactionInfoDB`, and a `CargoStorageDB` holding built missiles (`GameEngine/Weapons/WeaponMissile/MissileProcessor.cs:35-138`). A launcher cannot fire an undesigned projectile.
- **Point defence.** `PointDefenceAtb`'s install adds a `PointDefenceDB` that fires on its own, with no order, at hostile missiles aimed at the ship (`GameEngine/Weapons/WeaponPointDefence/PointDefenceAtb.cs:70-74`, `PointDefenceProcessor.cs:141-151, 458-469`). It is a single attribute and needs no fire control. It shoots missiles only.
- **Armour.** Armour is one type and one thickness on `ShipDesign.Armor` (`GameEngine/Ships/ShipDesign.cs:87`). It becomes a ring of plates around the layout outline. There are no plates at 0 mm (`ShipSceneBuilder.cs:141-151`). DS3D puts a 3 mm steel skin on a ship with none (`lib/DamageSim3D/README.md`). Plate health keeps breaches open; it never kills (`GameEngine/Damage/ShipArmorDamageDB.cs:11-15`).
- **Shields.** There are none in the game.
- **Contact weapons.** There is no melee, ram or contact damage. `ThrustToTargetCmd` ("Intercept/Collide") only moves the ship (`GameEngine/Movement/NewtonMove/NewtonThrustAction.cs:309`).
- **Every hit goes through `game.Damage.BeginQueue().Add(target, events, attacker, source, callback)`** (`GameEngine/Damage/DamageService.cs:347, 990`), with the impact direction from `ShipFacing` (`KineticSalvoProcessor.cs:180-195`). A creature weapon can use the same call.

### Mapping the organs

| Organ (stage) | Today | Proposed | Existing mechanic used | New code |
|---|---|---|---|---|
| `mandibles` (4) | eats rock | **Bite**: a contact attack within `BiteRange_m` (default 2 km) of a ship or wreck. It queues `KineticHit` events straight into the damage queue (heavy chitin "slugs" at closing speed plus jaw speed), mass and rate scaling with organ mass. Still eats rock. | `DamageQueue.Add`, `KineticHit`, `ShipFacing` | `ThrumbroodBite` (fired by the combat pass, slice E; no fire control, no `WeaponState`) |
| `carapace` (5) | marker | **Armour**: the body design's armour (slice B). Thickness = carapace mass ÷ (hull plan area × chitin density), with a floor and a cap. Material is `thrumbrood-chitin-armor`. | `ShipDesign.Armor`, DS3D plates, `ShipArmorDamageDB` | thickness rule in the body-design builder |
| `sensor-pits` (6) | passive sensor | Passive sensor **plus the creature's fire control** (`BeamFireControlAtbDB`, range scaled by mass). The spine and crown are parented to it. | `SensorReceiverAtb`, `BeamFireControlAtbDB` | recipe entry |
| `gut` (7) | marker | **Biomass store** (`CargoStorageAtb`): food, propellant, spine reload and regrowth stock. | cargo storage, `LoadFromCargo`, Newton fuel | cargo good + recipe |
| `spine-launcher` (8) | marker | **Kinetic weapon**: `GenericWeaponAtb` + `KineticWeaponAtb`, slug = a chitin spine (`MaterialId` = `thrumbrood-biomass`, reloading from the gut). It charges from the store organ through `ShipPower.DrawEnergy`. | kinetic stack unchanged | recipe entry |
| `heat-vents` (10) | marker | **Point defence**: `PointDefenceAtb` (plasma bursts at incoming missiles). It fires on its own with no AI. | point defence unchanged | recipe entry |
| `resonance-crown` (12) | marker | **Beam**: `GenericWeaponAtb` + `GenericBeamWeaponAtb` + `PowerConsumerAtb`, fed from the store organ. This is the big creatures' long-range weapon. | beam stack unchanged | recipe entry |
| `brood-sac` (11) | marker | Stays a marker (or a "spawn a larva away from the queen" organ later; open question Q8). | | |
| harvested `jump-organ` | planned (thrumbrood.md §6) | `JumpDriveAtb` sized to the creature, unchanged plan. | `JumpDriveAtb` install, which is symmetric (`GameEngine/JumpPoints/JumpDriveAtb.cs:34-50`) | slice D |
| harvested `reactor-organ` | planned | `EnergyGenerationAtb` with biomass as fuel, so it can run from the gut. | energy gen | slice D |

Why these choices:
- **The bite is not a `GenericFiringWeapons` weapon.** It needs no lock and no fire control. Routed through the fire control it would also need the torch lock, which makes no sense at 2 km. A direct `DamageQueue.Add` call from the combat pass is the plainest path, and it still goes through DS3D like every other hit.
- **The spine is the ordinary kinetic gun with a biomass magazine.** This avoids a custom `IFireWeaponInstr`, and the gun's ammunition becomes a real cost to the creature. The fallback, if the gut-as-cargo approach turns out awkward, is a small custom fire instruction that calls `KineticSalvoProcessor.FireSalvo` and charges biomass itself.
- **Missiles: none.** An organic missile would need an `OrdnanceDesign` on the Thrumbrood `FactionInfoDB` and built missiles in a cargo hold. That is possible, but it fits a factory, not a creature. Left out unless Jon wants it (Q7).
- **The order of capability.** The bite (stage 4) comes before the carapace (5), the fire control (6), spines (8), point defence (10) and the crown (12). Small creatures are swarming biters. Big ones fight at range. That matches "many small ones, fewer big ones".
- **Resizing weapons.** A weapon organ resizes only at growth steps (section 4), and its weapons are removed from and re-added to `GenericFiringWeaponsDB` at that moment, so the firing copy picks up the new numbers. This is done in the Thrumbrood code, not the weapon code.

## 3. DS3D damage on living bodies

### What exists (read)
- `DamageService.Prepare` builds the scene from `ShipInfoDB.Design` plus the live `ComponentInstancesDB`, and refuses a ship with no components (`DamageService.cs:434-445`).
- The layout is the design's when every live slot matches it. Otherwise one is solved from the live parts on every build (`ShipSceneBuilder.cs:315-324`).
- The organs' slot ids are `<designId>#n` (`GameEngine/Engine/Components/ComponentInstancesDB.cs:120-122, 190-198`), so a creature always takes the re-solve path. That is the costliest part of a hit already (agent-notes "Most of a ship hit's time is rebuilding its damage scene").
- **Death.** A ship dies when its last component goes (`DamageResultApplier.cs:90-97`); there is no structural HP or core. `ShipFactory.DestroyShip` drops the cargo as crates and destroys the entity, and nothing else.
- **Healing.** DS3D treats a Pulsar health higher than the session's as a repair. It starts a fresh session (holes closed). Setting `HealthPercent` back up is therefore the supported heal path (`lib/DamageSim3D/README.md`).
- **The scene hash.** It contains every module's mass (`ShipSceneBuilder.cs:1067`), so any organ resize drops the DS3D blob: holes and fires reset (inferred).
- **NPC combat.** NPC-only fights can be sent to the simple engine (`GameSettings.UseSimpleForOutOfViewNpcCombat`, `DamageService.cs:138-145`), and gas and fire can be turned off for them (`GasAndFireInNpcOnlyCombat`, `:149-161`).

### Recommended design
- **Body shape.** This is the creature's own body design (section 4). Its organs are slotted with real `SlotIdFor` ids, so the scene uses the saved layout. There are no per-hit re-solves. The layout style:
  - `Rounded` nose and stern (`GameEngine/Ships/Layout/LayoutStyle.cs:16-27`);
  - `Symmetric`;
  - a shallow side slope;
  - a long `TargetAspect` for the larva look.

  The contour then wraps the organs as it does any hull. The carapace is the armour ring.
- **Organs as internal parts.**
  - The store, gut and brood sac are internal. Solar, sensor pits, spines and the crown are surface or external through their template shapes. Mandibles go fore: a Shape with `Placement` fore, or pinned fore with `PinSlot` (`ShipDesign.cs:304-354`).
  - Damage roles are picked from attributes (`GameEngine/Damage/DamageRoles.cs:37-68`), so a weapon organ is a weapon and the gut is cargo with no new role code.
  - The DS3D material is chitin or tissue (section 1).
- **What "destroyed" and "killed" mean.**
  - An organ is destroyed when its component's health reaches 0. It is then `Lost` (section 1), and its ability goes with the component through the normal uninstall: solar leaves the plant, the store leaves the store, point defence leaves.
  - A creature is **killed** when any of these holds (default; Q4):
    1. it has no organs left (today's rule);
    2. half or more of its organ mass is lost;
    3. every solar organ **and** the store are lost. It cannot feed itself, so it starves; this is checked in the daily pass.

    Rules 2 and 3 are checked in one plain call, `ThrumbroodBody.AfterDamage(creature)`. `DamageResultApplier.Apply` makes that call after the components are removed, when the ship has a `ThrumbroodDB`. It calls `ShipFactory.DestroyShip` the same way the last-component rule does.
  - A killed creature leaves a wreck (slice D) holding its remaining organ mass. The dead queen's wreck is the richest meal in the system.
- **Eating.**
  - Rock: built.
  - A wreck: slice D. The creature removes the wreck's mass over `WreckEatTime_hours` per tonne. The meal goes to the gut, then to growth.
  - A living ship is not eaten. It is bitten until it dies, then its wreck is eaten.
- **Regrowth (slice F).**
  - A damaged organ heals `HealRate_perDay` of health a day (it raises `HealthPercent`, which is DS3D's repair path), paid from the gut at `HealCost_kgPerKg` of organ.
  - A `Lost` organ regrows from `NewOrganMass_kg` back towards its recorded size, through the ordinary growth path, only out of combat. While it regrows, the stage stays the same; no trigger fires again.
  - Carapace plates heal through `ShipArmor.SetArmorPlateHealth`. `RestoreAllArmorPlates` (`ShipArmorDamageDB.cs:75-98`) exists with no callers.
  - All healing pauses while a hostile armed ship is within `WreckSafeRange_km` (the same "safe" rule as eating).
- **The DS3D session.** Healing and growth steps start a fresh session, which is acceptable: they happen out of combat. Between steps, nothing about a creature's scene changes except the damage, so holes and fires carry across hits as for any ship.

## 4. Growth changing the design

### What exists (read)
- The plan chose to keep the larva design, so that the design lists do not fill with one-off designs (thrumbrood.md §1).
- Organs are resized in place on every meal (`ThrumbroodGrowth.Feed` → `Sync` → `Resize`).
- `ShipDesign` can be built and laid out in code (`new ShipDesign(...)` runs `Recalculate`, which runs `RefreshLayout`; `ShipDesign.cs:372, 422`; style overrides, `Relayout`, `PinSlot`, `ShipDesign.cs:279-354`).
- `ShipFactory.CreateShip` holds a reference to the design and slots the parts as `r<row>.<n>:<designId>` (`ShipFactory.cs:93-149`).
- `ShipInfoDB.SetDesign` only swaps the reference (`GameEngine/Ships/ShipInfoDB.cs:69-73`).
- The map outline and external parts read only `ShipInfoDB.Design.Layout` (`GameEngine/Api/GameProjector.cs:1322-1371`).
- There is no hidden-design flag. The only filter is `IsObsolete`, and obsolete unused designs are deleted (`GameEngine/Industry/ObsoleteDesigns.cs:49-59`). Every `ShipDesigns` entry is offered as a refit target (`GameProjector.cs:2734`).

### Recommended design: one body design per living creature, off the list
- **The body design.** Each creature has exactly one `ShipDesign`, its *body*: the organ designs as rows (count 1 each), the creature layout style, and the carapace armour.
  - It is **not** in `FactionInfoDB.ShipDesigns` or `IndustryDesigns`, so it is never in a design list, a refit list or the obsolete sweep.
  - It is kept in a new `ThrumbroodFactionDB.Bodies` dictionary (creature id → design), so the save owns it in one known place. The live creature's `ShipInfoDB.Design` points to it.
  - When the creature dies, its entry is removed (the wreck keeps what it needs).
  - So there is at most one design per living creature (30 per system at the cap), and the lists the player sees do not change.
- **Growth steps, not every meal.** The body is rebuilt only at a *growth step*:
  - each evolution trigger;
  - each `RelayoutGrowth_pct` (default 25 %) of organ mass since the last step;
  - when a lost organ is marked or regrows.

  Between steps, `Feed` adds mass to the organ records only. The components, abilities, `MassVolumeDB` and DS3D scene stay as they were. This is a change from slice 2, which resizes the components on every meal. The effects:
  - the DS3D scene hash, and so the damage session, is stable between steps;
  - the layout solve (a few ms) runs about 20–30 times in a creature's life, not every meal;
  - weapon organs are re-added to the firing state only at steps (section 2).
- **The rebuild at a step:**
  1. resize the organ designs (as `Resize` does now);
  2. build the new body `ShipDesign` with the same organ designs and the creature style;
  3. carry the old layout over as the previous one, so the parts do not jump about;
  4. set `ShipDesign.Armor` from the carapace;
  5. re-slot the live component instances to the new `SlotIdFor` ids;
  6. `SetDesign`;
  7. `UpdateMass`.

  Health and armour-plate health are kept. Plates are re-keyed by outline edge: the outline changes, so plate health is carried over as the old plates' average (default; inferred to be acceptable, see Q10).
- **Mass and damage profile.**
  - Mass = the body hull (supports from `ShipSupports.Of`, which now knows the slot ids) plus the living organs.
  - The legacy `DamageProfileDB` keeps feeding only the armour-mass number. For a creature, armour mass is the carapace organ's mass, so the carapace is not counted twice: the armour mass from the design is ignored, and `UpdateMass` adds organs only.
- **Refits.** Players never refit a creature. Refit code never sees a body design (it is not in `ShipDesigns`).
- **Why this rather than keeping the larva.**
  - It answers the slice-2 objection (no design flood). The design is off the list and replaced, not added.
  - It gives each creature a real outline on the map, real armour, and a saved layout DS3D can use. The larva path gives none of these.
- **Open risk (not verified).** A design referenced from `ShipInfoDB.Design` but in no faction list must survive a save and load. The save keeps references, and `ThrumbroodFactionDB.Bodies` holds it, so it is inferred to work. Slice B's first test is that save/load round trip.

## 5. How they fight

### What exists (read)
- **There is no ship combat AI.** The goal system (`GameEngine/Engine/Orders/AgentProcessor.cs`, `IGoalPlanner`, `GoalsDB.cs:68-108`) has `Attack`, `Defend`, `Intercept`, `Patrol` and `RepairAt` goal types, but no planner for any of them. `AgentDB` has `Aggression` and `Caution` weights (`AgentDB.cs`).
- **The colony auto-defence is a working model.** `PlanetaryDefenceProcessor` runs every 5 s. It:
  1. hands the weapons to the first fire control;
  2. keeps or picks the nearest hostile ship in reach (`MissileTargeting.HostileShipsNear`);
  3. opens or ceases fire by setting the fire-control state directly, with no orders (`PlanetaryDefenceProcessor.cs:23-146`).

  `ExpanseFlashpointStart.OpenFire` wires a ship the same way (`GameEngine/Factions/ExpanseFlashpointStart.cs:396-447`).
- **Moves.** NPC planners build moves with `MovePlanner.TryBuildMoveActions` (`GameEngine/Movement/MoveToPlanners.cs:340-`). Creatures need not go through `CommandTranslator`, so the automated-ship refusal does not matter to the AI. It only stops a player ordering a creature, which is right.
- **Hostility.** `MissileTargeting.IsHostileShip`: a missing stance counts as hostile (`GameEngine/Weapons/WeaponMissile/MissileTargeting.cs:21-30`). Creatures are hostile to everyone without any diplomacy code.
- **Point defence needs no AI** (section 2).

### Recommended design
Two passes, both in `GameEngine/Thrumbrood/`.

**1. The daily pass (strategy, extends `ThrumbroodProcessor`).** It sets each creature's `Mode` in `ThrumbroodDB`:
- **Graze**: go to the best rock in reach (food left ÷ travel time) and orbit it. This needs Kepler's "go to and orbit a small body" (Kepler note 1).
- **Hunt**: a contact the faction knows about is worth eating. The rule:
  - the prey is a ship whose mass ≤ `HuntMassRatio` × the attacking group's mass (default 1.0);
  - ships with a jump drive or a reactor are preferred (the creatures want them);
  - armed ships count double when weighed against the group.

  Creatures in hunt mode near each other pick the same prey, which makes a *pack*. There are no fleets; the pack is just a shared target (default; Q11).
- **Eat**: a wreck is in reach and no hostile armed ship is within `WreckSafeRange_km`. Go to it and eat.
- **Guard**: the queen was attacked or a hostile is within `GuardRange_km` of her. Every creature in `GuardRadius` goes to her and fights. Guard overrides every other mode.
- **Flee**: health or lost organ mass is past `FleeAt` (default 40 % organ mass lost), or the enemy outmasses the group by `FleeRatio`. Go back to the queen and heal there.
- **Feed the candidate** (Jon, 9 Dec): with no queen, bring food to the candidate (thrumbrood.md §3 and Q19). Rival candidates of the same stage hunt each other.
- **Migrate**: a creature with a jump organ, at or above `MigrateMinStage`, leaves through a known jump point when the system is at `MaxPerSystem` or the food (rock mass plus wrecks) falls below `MigrateFoodFloor`. The queen never jumps (already enforced). A migrant arriving in an empty system becomes that system's candidate (the built timer, or slice G's rule).

**2. The combat pass (tactics, new 5 s hot-loop on `ThrumbroodDB`, modelled on `PlanetaryDefenceProcessor`).** For each creature in Hunt, Guard or a fight it did not choose:
- **Target.** Keep the current target while it is valid. Otherwise pick the target the pack shares, else the nearest hostile ship, preferring one that is attacking the queen or a sibling.
- **Fire.** Wire every weapon organ to the sensor-pits fire control. `SetTarget` and open fire by setting the state directly, as the colony code does. Cease fire when out of range or the target is gone.
- **Bite.** If within `BiteRange_m`, call `ThrumbroodBite`, once per `BiteCycle_s`.
- **Close.** A biter with no ranged weapon orders an intercept to the target: the existing `ThrustToTargetCmd` "Intercept/Collide" (`NewtonThrustAction.cs:309`), or a Kepler request if it overshoots. A ranged creature keeps its range.

The 5 s pass runs only for creatures that are in a fight. A system with no fight costs one check a pass.

**Swarms and determinism.**
- Many small biters on one ship will put several hits on the same ship in one step. Each goes through the damage queue as now. DS3D's cost per hit (agent-notes, "Most of a ship hit's time is rebuilding its damage scene") is the main performance risk of a swarm.
- Swarm fights with no player ship involved go to the simple engine when `UseSimpleForOutOfViewNpcCombat` is on.
- All random choices use the system RNG, as now.

**The queen.**
- She never moves. She does not bite.
- From stage 12 she has the crown and heat vents. Her guard is her defence.
- Killing her stops spawning until a new queen is grown (built), and leaves the richest wreck in the system.

**Jump drives taken from ships.**
- The harvest plan stays as thrumbrood.md §6 (faction-wide trait, a `jump-organ` at the next trigger at or above `JumpOrganMinStage`).
- The migration rule above is what uses it. Jump gates are those of item 19: energy per tonne, `MaxJumpMass_kg` from organ mass. The creature must therefore fit its own jump organ's mass limit, so big creatures need big jump organs.

---

## Slices

| Slice | What | Size | Needs |
|---|---|---|---|
| **A. Body that can die** | Organ recipe (several attributes); `Lost` organs not resurrected; mass from living organs; kill rule (`ThrumbroodBody.AfterDamage` called from `DamageResultApplier`); chitin/tissue PartMats, resources and armour entry in basemod; organs given `ResourceCosts`. Tests: a creature shot down to half its organ mass dies; a lost organ stays lost after the daily pass; DS3D sees chitin. | S–M (about 1 day) | nothing |
| **B. Body design per creature** | `ThrumbroodFactionDB.Bodies`; growth steps (trigger, +25 %, loss) instead of a resize per meal; re-slot; creature layout style; carapace thickness → `ShipDesign.Armor`; map outline. Tests: save/load round trip of an unlisted body design; no per-hit re-solve; armour plates exist at stage 5; the design lists are unchanged. | M (1–2 days) | A |
| **C. Weapons** | Gut as biomass store (cargo good); spine launcher (kinetic, biomass reload); sensor pits carry the fire control; heat vents = point defence; crown = beam with power draw; bite (`ThrumbroodBite` → `DamageQueue.Add`); weapon re-add at growth steps. Tests: wired directly (no AI), a stage-8 creature's spines damage a target ship through the simple engine; a bite at 1 km does and at 5 km does not; vents shoot down a missile. | M (2 days) | A, B |
| **D. Wrecks, eating ships, harvesting** | The old slice 4: a wreck entity at `DestroyShip` (for every ship, not only creatures); eating wrecks and siblings; jump and reactor harvesting and organs. | M–L (2–3 days) | A; shared with any player salvage plan, so ask first |
| **E. Combat AI** | Daily modes; the 5 s combat pass; packs; flee; guard the queen. Tests: a pack of larvae kills a lone freighter; a frigate drives off a stage-4 biter; creatures guard an attacked queen. | L (3–4 days) | C; Kepler: propellant use, go-to-and-orbit a rock, intercept a moving ship |
| **F. Regeneration** | Heal over time from the gut; regrow lost organs out of combat; carapace plates heal. | S (½–1 day) | A, C (gut) |
| **G. Queen rivalry, migration, start setting** | The rest of the old slice 5: the candidate fed to stage 12, rival candidates fight, migration through jump points, the game setting that seeds a queen `MinStartJumps` from home, per-system larva counter. | M–L | D, E |
| **H. Look and numbers** | Organic Shape templates for organs (Bonestell), the stage-contrast portrait pass, and every number in `ThrumbroodSettings` (Tweaker). | ongoing | B |

The recommended first build is A + B together. They are small, change no behaviour for any other faction, and are the base every later slice needs. C can follow with tests that wire the weapons by hand, before any AI exists.

**Kepler requests** (unchanged from thrumbrood.md, plus one):
1. Go to and orbit a small body.
2. A growing ion drive (symmetric thrust uninstall).
3. Propellant from a cargo good: confirm `NewtonThrustAbilityDB` burns any cargo good named as its fuel.
4. **New:** intercept a moving ship and hold station at a set distance (for the bite and for keeping range).

## Open questions for Jon (each with a default)

1. **Body design per creature, off the design lists (section 4)?** This reverses slice 2's "keep the larva design". Default: yes, one unlisted body design per living creature, rebuilt at growth steps.
2. **Growth steps instead of resizing on every meal?** Organ abilities would then grow in steps (at each trigger and every +25 % of organ mass), not smoothly. Default: yes.
3. **Propellant: the gut as a biomass store, and the stage order?** The gut is stage 7 and the ion drive stage 2. Default: larvae are born with a small biomass store built into the solar skin (enough for a few hops between rocks), and the gut becomes the main store at stage 7. The organ order is unchanged.
4. **Kill rule?** Default: dead when every organ is lost, or half the organ mass is lost, or every solar organ and the store are lost (starvation, checked daily).
5. **Organ-to-weapon mapping (section 2 table)?** Default: as in the table. Mandibles bite, carapace is armour, sensor pits carry the fire control, the gut stores biomass, spines are a kinetic gun, heat vents are point defence, the crown is a beam, the brood sac stays a marker.
6. **Bite as a contact weapon outside the fire-control chain?** Default: yes, queued straight into the damage queue within 2 km.
7. **Organic missiles?** Default: no missiles. Spines and the crown are the ranged weapons.
8. **Brood sac?** Default: a marker for now. Later it could let a big creature spawn a larva away from the queen. That would break "one queen spawns", so it waits on Jon.
9. **Materials: new chitin and tissue PartMats in basemod?** Default: yes, with Tweaker numbers. Organs stop being stainless steel.
10. **Carapace plate health when the outline changes at a growth step?** Default: the new plates start at the old plates' average health.
11. **Packs: fleets or a shared target?** Default: a shared target, no fleet entities. Fleets can come later if the player should see them grouped.
12. **Hunting choice: prefer ships with jump drives and reactors?** Default: yes, they are what the Thrumbrood want. Otherwise the biggest ship the group outmasses.
13. **Do creatures attack colonies?** Default: no (they eat ships and rock). Colony point defence and guns still shoot creatures that come in range.
14. **Wreck entity for every destroyed ship (slice D), or creatures only?** Default: every ship, since a wreck is general salvage. That touches `ShipFactory.DestroyShip`, which is shared code, so it is asked here.
15. **Healing while in combat?** Default: no. Healing and regrowth wait until no hostile armed ship is within `WreckSafeRange_km`.
16. **Simple damage engine for creature-only fights?** Default: follow the existing game setting (`UseSimpleForOutOfViewNpcCombat`, off by default). A big swarm fight in view of the player uses DS3D, and its cost is the main performance risk.
17. **Should a player be able to give orders to a captured or tamed creature?** Default: no. Creatures stay "automated" for `CommandTranslator`; only their own AI moves them.

## Tweaker flags (new, all placeholders)

`BiteRange_m` 2 000, `BiteCycle_s` 10, bite slug mass per organ kg, `RelayoutGrowth_pct` 25, carapace thickness floor and cap (mm), `KillLostOrganShare` 0.5, `HealRate_perDay`, `HealCost_kgPerKg`, `FleeAt` 0.4, `FleeRatio` 2, `HuntMassRatio` 1.0, `GuardRange_km`, `GuardRadius_km`, `MigrateMinStage`, `MigrateFoodFloor`, the chitin and tissue PartMat numbers, and the spine, crown and vent weapon numbers (per kg of organ).
