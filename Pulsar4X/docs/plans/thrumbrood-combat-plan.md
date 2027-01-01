# The Thrumbrood, tooled up: build plan (slices A–H, healing)

Status: build plan 2026-12-18 (job salvage-thrumbrood-plan-1218, branch `thrumbrood-review-1218`). Planning only: no game code changed. It turns [thrumbrood-combat-proposal.md](thrumbrood-combat-proposal.md) (the review and the reasons) into file-level steps, with Jon's answers of 18 Dec 2026 applied. The creature basics are in [thrumbrood.md](thrumbrood.md). Wrecks and salvage, which slice D builds on, are in [wrecks-salvage-proposal.md](wrecks-salvage-proposal.md). Nothing here is to be built until Jon says go.

Built (job thrumbrood-degh-1219, branch `thrumbrood-degh-1219`, 19 Dec 2026): slices **D**, **E**, **G** and **H**, on top of A, B, C and F. See [Build status of D, E, G and H](#build-status-of-d-e-g-and-h) and the full [settings list](#every-setting-tweaker).

Paths are relative to `Pulsar4X/`. "Read" means checked in the code. "Inferred" means reasoned from code that was read, not run. Section numbers (§) point to the proposal.

## Settled (Jon, 18 Dec 2026)

| Q | Answer | Where it lands |
|---|---|---|
| Q1 | Each creature gets its own body design, kept off the design lists. | B |
| Q2 | Step growth: each growth trigger, each +25 % of organ mass, and each organ loss (and regrowth). No resize after every meal. | B |
| Q3 (default) | A small biomass store in the larva's solar skin; the gut is the main store from stage 7. | C |
| Q4 | Dead when no organs are left, or half the organ mass is lost, or every solar organ and the store are lost (it starves). | A |
| Q5 (default) | The organ-to-weapon table in §2. | C |
| Q6 | The bite is a contact hit within 2 km, outside the fire-control chain. | C |
| Q7 | No organic missiles. | C (nothing built) |
| Q8 (default) | The brood sac stays a marker. | none |
| Q9 (default) | Chitin and tissue PartMats go in basemod. | A |
| Q10 (default) | New carapace plates start at the old plates' average health. | B |
| Q11 | Packs share a target and are not fleets. | E |
| Q12 | Prefer prey with jump drives and reactors. | E |
| Q13 | Creatures do not attack colonies. | E |
| Q14 | Every destroyed ship leaves a wreck. | salvage S1, then D |
| Q15 (default) | No healing in combat. | F |
| Q16 (default) | Follow `UseSimpleForOutOfViewNpcCombat`. | nothing to build |
| Q17 | Players cannot give creatures orders. | nothing to build (`CommandTranslator` already refuses automated ships) |
| New | **Healing.** An organ heals slowly, a lost organ takes even longer to grow back, and the time scales with the damage taken. Healing is part of the growth system: while injured, a creature's food goes into repair instead of growth. | F (section "Healing") |

## Build order

1. **A.** A body that can die.
2. **B.** One hidden body design per creature, with carapace armour.
3. **C.** Weapons.
4. **F.** Healing (Jon's rule). It needs A and C (the gut), and nothing from salvage, so it can come before the salvage work.
5. **Salvage S1, S2, S3 and S6** ([wrecks-salvage-proposal.md](wrecks-salvage-proposal.md)): the wreck entity, decay and cleanup, the wreck rule, and `Wrecks.Take`.
6. **D.** Wrecks, eating and harvesting, built on those salvage slices.
7. **E** (combat AI), then **G** (queen rivalry, migration, start setting), then **H** (look and numbers), as in the proposal.

A, B and C change no other faction's behaviour. Every new number is a placeholder in `ThrumbroodSettings`, for Tweaker.

---

## Slice A. A body that can die

**Goal:** a lost organ stays lost, mass follows the living organs, the Q4 kill rule holds, and the organs are chitin and tissue to DS3D. Size S–M (about 1 day).

### Data
- `ThrumbroodOrgan` (`GameEngine/Thrumbrood/ThrumbroodDB.cs`):
  - add `public bool Lost;`;
  - copy it in the `ThrumbroodDB` copy constructor (the organ list is rebuilt there with `new ThrumbroodOrgan(...)`; add a `lost` argument, or set it after).
- `ThrumbroodDB`:
  - `OrganMass_kg` counts organs that are not `Lost`;
  - add `[JsonIgnore] LostOrganMass_kg` (the `Lost` ones) and `[JsonIgnore] RecordedOrganMass_kg` (all of them).
- `ThrumbroodSettings`:
  - `KillLostOrganShare` = 0.5;
  - `OrganChitinShare` (organ id → share of its mass that is chitin; the rest is tissue). Defaults: `carapace` 1.0, `mandibles` 0.9, `spine-launcher` 0.7, `sensor-pits` 0.3, others 0.2;
  - `ChitinId` = `"thrumbrood-chitin"`, `TissueId` = `"thrumbrood-tissue"`.
- **Basemod data** (Q9; basemod only, sol-trade unchanged):
  - `GameData/basemod/TemplateFiles/particleMaterials.json`: two `PartMat` entries, `thrumbrood-chitin` (density about 1 400 kg/m³, stiff and brittle, low melting, burns like a polymer) and `thrumbrood-tissue` (about 1 050 kg/m³, water-like heat capacity and conductivity, almost no yield strength). They take the next free `PartMatID`s. Every field of the `hdpe` entry is filled, with a `Source` line saying the numbers are placeholders for Tweaker.
  - `GameData/basemod/TemplateFiles/materials.json`: two `ProcessedMaterial` entries, `thrumbrood-chitin` and `thrumbrood-tissue`. `CargoTypeID` `general-storage`, `MassPerUnit` 1, `VolumePerUnit` from the density, `PartMatUniqueID` the matching PartMat, **no** `IndustryTypeID` and no `ResourceCosts` (as `electricity`: they cannot be made, only grown or salvaged).

### Code
1. **`ThrumbroodOrgans.Sync`** (`GameEngine/Thrumbrood/ThrumbroodOrgans.cs:18-36`):
   - an organ marked `Lost` is skipped;
   - an organ whose `ComponentId` is set but whose component is gone is marked `Lost` and **not** reinstalled;
   - an organ with an empty `ComponentId` (a new organ, or a slice-1 save) is installed as now.
2. **`ThrumbroodOrgans.NewDesign` becomes a recipe.** The single `IComponentDesignAttribute attribute = templateId switch ...` becomes a plain `static List<IComponentDesignAttribute> Attributes(ThrumbroodOrgan organ, double mass, ThrumbroodSettings settings)`. It is still a `switch` on the template id, one case per organ kind, and each case returns a list (one attribute each in A; C adds more). `NewDesign` adds every attribute in the list to `design.AttributesByType`. No other abstraction.
3. **Organ materials.** A new `static void SetResources(ComponentDesign design, string organId, double mass, ThrumbroodSettings settings)` sets `design.ResourceCosts` to `{ chitin: round(mass × share), tissue: mass − that }`. It is called from `SetMass`, so `NewDesign` and `Resize` both get it. DS3D then takes the organ's structure from those resources' PartMats (`ZoneMassNormalizer.Normalize(shape, component.ResourceCosts)`, `GameEngine/Damage/ShipSceneBuilder.cs:486`), not from the stainless-steel default (`ShipSceneBuilder.ForComponent`, `:1191-1196`).
4. **The faction knows the materials.** `ThrumbroodFactory.CreateFaction` unlocks `thrumbrood-chitin` and `thrumbrood-tissue` (`info.Data.Unlock`). `MaterialTable` reads the mod data, not the faction, so this is for cargo and reload lookups later (C), and is harmless now.
5. **`ThrumbroodGrowth.Feed`** puts each chunk into a random organ that is **not lost**. With every organ lost the creature is dead already, so the case does not arise.
6. **`ThrumbroodGrowth.UpdateMass`** already uses `OrganMass_kg`, which now counts living organs only.
7. **Kill rule** (new file `GameEngine/Thrumbrood/ThrumbroodBody.cs`, a static class; slice B adds the body design to it):
   - `public static bool IsDead(Entity creature, ThrumbroodDB db, bool checkStarving)`: true when no organ is left alive (rule 1), or `LostOrganMass_kg ≥ KillLostOrganShare × RecordedOrganMass_kg` (rule 2), or, with `checkStarving`, every `solar-skin`/`solar-fins` organ is lost **and** the `energy-store` organ is lost or was never grown (rule 3).
   - `DamageResultApplier.Apply` (`GameEngine/Damage/DamageResultApplier.cs`): after the component loop and the cook-offs, for a ship with a `ThrumbroodDB`, first runs `ThrumbroodOrgans.MarkLost(ship, db)` (the marking part of `Sync`, split out so that rule 2 sees this hit's losses), then treats `IsDead(..., checkStarving: false)` the same as "no components left". It takes the **same branch** as the last-component death, so salvage slice S1's wreck call in that branch covers creatures with no further Thrumbrood change.
   - `ThrumbroodProcessor.CreatureStep` checks `IsDead(..., checkStarving: true)` after `Sync`. A creature that is dead goes through `ShipFactory.DestroyShip` (salvage S1 then makes this `Wrecks.WreckAndDestroy`, the shared call) and is skipped for the rest of the pass.
   - Default picked here: a creature that never grew a store counts as having lost it, so a stage-2 creature that loses its solar skin starves.
8. **No regrowth in A.** A lost organ stays lost and a damaged one stays damaged until slice F.

### Tests (`Pulsar4X.Tests/Thrumbrood/ThrumbroodSliceATests.cs`; the helpers are the same as `ThrumbroodSlice2Tests.Build`)
- `ALostOrgan_StaysLost_AfterTheDailyPass`: remove one organ's component by hand (`RemoveComponent`), run `ThrumbroodProcessor.Step`. The organ is `Lost`, no component comes back, and the mass falls by its mass.
- `AMeal_NeverEnlargesALostOrgan`.
- `ACreatureShotDownToHalfItsOrganMass_Dies`: apply a `DamageResult` that destroys organs worth half the recorded mass through `DamageResultApplier.Apply`. `ShipDestroyed` is true, and the entity is gone.
- `ACreatureThatLosesLess_LivesOn`.
- `ACreatureWithNoSolarAndNoStore_StarvesInTheDailyPass`; `ACreatureWithAStoreButNoSolar_Lives`.
- `TheOrgans_AreChitinAndTissue_ToTheDamageEngine`: build the scene (`ShipSceneBuilder.Build`) for a stage-4 creature. The mandibles' blocks have material key `thrumbrood-chitin`, and no block is `stainless-steel` except the default skin.
- `ASliceTwoSave_StillGetsItsOrgansInstalled` (an empty `ComponentId` is installed, not marked lost).

---

## Slice B. One hidden body design per creature, with carapace armour

**Goal:** each creature has its own `ShipDesign` (its body), on no list, laid out again only at growth steps. The carapace is real armour, and DS3D uses the saved layout. Size M (1–2 days). Needs A.

### Data
- `ThrumbroodFactionDB`:
  - `public Dictionary<int, ShipDesign> Bodies = new();` (creature entity id → body design), copied in the copy constructor (a new dictionary, the same design objects).
- `ThrumbroodDB`:
  - `public double OrganMassAtLastStep_kg;`
  - `public int StepsTaken;` (for the logs and tests).
- `ThrumbroodSettings`:
  - `RelayoutGrowth_pct` 25;
  - `CarapaceThicknessFloor_mm` 2, `CarapaceThicknessCap_mm` 60;
  - `ArmorId` default changes to `"thrumbrood-chitin-armor"`.
  - `BodyStyle`: a `LayoutStyle` (design scope) with `Rounded` nose and stern, `Symmetric`, a shallow side slope, `TargetAspect` 5, `SensorFace` fore, `SolarFace` both, no spaced armour. It lives in settings, not in `LayoutStylePresets`, so the player's style picker never lists it.
- **Basemod** `GameData/basemod/TemplateFiles/armor.json`: `thrumbrood-chitin-armor`, `ResourceID` `thrumbrood-chitin`, `PartMatUniqueID` `thrumbrood-chitin`, a dark olive `MapColour`, `Albedo` 0.15.

### Code (all in `ThrumbroodBody.cs` unless named)
1. **`public static void Step(Entity creature, ThrumbroodDB db, ThrumbroodSettings settings)`**, the one growth step:
   1. resize each living organ's design to its recorded mass (today's `ThrumbroodOrgans.Resize`, now called only here);
   2. take the body from `Bodies` (or make it: `new ShipDesign(info, name + " body", organs, (armour, thickness), id: "thrumbrood-body-" + creature.Id)`, never `Initialise`d, so it is in no `ShipDesigns` or `IndustryDesigns`);
   3. set `body.Components` to the living organs' designs, count 1 each, in stage order, **leaving out the carapace**: the carapace is armour, not a part;
   4. set `body.LayoutStyleOverrides = settings.BodyStyle`;
   5. set `body.Armor = (chitin armour, thickness)`, with thickness = carapace mass ÷ (armour area × chitin density), clamped to the floor and cap. With no carapace yet: thickness 0. The armour area is read from the layout made by the previous `Recalculate`, so a step that changes the outline runs `Recalculate` twice. Only growth steps pay this.
   6. `body.Recalculate(info)`. It runs `RefreshLayout`, which lays out from the current layout as the previous one, so the parts do not jump about (`ShipDesign.cs:262-296`).
   7. **re-slot**: set each living organ instance's `SlotId` to `ShipFactory.SlotIdFor(row, 0, design)` for its row (`ComponentInstance.SlotId` is `internal set`; the Thrumbrood code is in the same assembly). Then rebuild `ComponentInstancesDB.BySlot` (one `internal` method on `ComponentInstancesDB` to re-key, as its slot-id fallback already does at `ComponentInstancesDB.cs:120-122, 190-198`);
   8. **plates** (Q10): when the outline changed, the old plates' mean health (from `ShipArmorDamageDB`, whole plates counting 1) is written to every new plate below 1; otherwise the plates are kept;
   9. `creature.GetDataBlob<ShipInfoDB>().SetDesign(body)` (the first time; afterwards it is the same object);
   10. `UpdateMass`, `OrganMassAtLastStep_kg = OrganMass_kg`, `StepsTaken++`.
2. **When a step runs** (Q2):
   - `ThrumbroodGrowth.Feed`: after the chunks, a step when a trigger fired or `OrganMass_kg ≥ OrganMassAtLastStep_kg × (1 + RelayoutGrowth_pct/100)`. Otherwise **no resize**: the mass goes into the organ records only. That is the change from slice 2, which resized on every meal.
   - `ThrumbroodOrgans.MarkLost` (A): a step when an organ was newly marked lost. When this happens inside `DamageResultApplier.Apply`, the step runs after the apply, from the same branch, so a hit never relays out mid-resolve.
   - Slice F's regrowth: a step when a lost organ comes back.
   - `ThrumbroodFactory.SpawnLarva`: one step at birth (stage-1 organ).
   - A creature from an older save with no entry in `Bodies`: one step in its next daily pass.
3. **`ThrumbroodGrowth.UpdateMass`**: mass = `body.SupportMassKg` + `OrganMass_kg` (the carapace's mass is in `OrganMass_kg`). The design's own armour and part mass are not added, so nothing is counted twice. Volume as now (`Density_kgm3`).
4. **Death removes the body** from `Bodies`. This is done in `ThrumbroodBody` from the death branch (A, step 7). The wreck (salvage S1) keeps its own reference to the design.
5. **The carapace component goes.** From B on, the carapace is not installed as a component (`Sync` skips it, and the recipe has no case for it). A slice-A creature's carapace component is removed at its first step. It can no longer be "lost" by a hit. Its damage is plate damage, and rule 2 counts only organs that can be lost (a default picked here).
6. **Map and refit.** The map's outline and 3D model read `ShipInfoDB.Design.Layout` (`GameProjector.cs:1322-1371`, `ShipMapModels.Of`) and need no change. Refit lists are built from `ShipDesigns`, which never holds a body.
7. **Obsolete sweep.** Not touched: bodies are not in `ShipDesigns`.

### Tests (`Pulsar4X.Tests/Thrumbrood/ThrumbroodSliceBTests.cs`)
- `ABodyDesign_SurvivesSaveAndLoad_AndStaysOffEveryList` (first, as the proposal says): save, load, and check that the creature's `ShipInfoDB.Design` is the object in `Bodies`, and that `ShipDesigns`/`IndustryDesigns` hold only the larva.
- `TheDesignLists_AreUnchangedByThirtyCreatures`.
- `AHitOnACreature_UsesTheSavedLayout_NotAResolve`: `ShipSceneBuilder.LayoutFor(creature)` returns the body's `Layout` object.
- `MealsBelowTheStep_DoNotResizeTheOrgans`: solar area and `MassPerUnit` unchanged after a meal of +10 %; changed after +25 %.
- `ATrigger_IsAStep`; `LosingAnOrgan_IsAStep`.
- `AtStageFive_TheCarapace_IsArmour`: `Armor.thickness` > 0, `ShipSceneBuilder.Build` has `armor.*` plates of `thrumbrood-chitin`, and there is no carapace component.
- `NewPlates_StartAtTheOldAverageHealth` (Q10).
- `TheMass_IsSupportsPlusLivingOrgans`.
- `ADeadCreature_LeavesNoBodyInTheFactionList`.

---

## Slice C. Weapons

**Goal:** the organs fight as in the §2 table (Q5), wired by hand in tests, before any AI. Size M (about 2 days). Needs A and B.

### Data
- `ThrumbroodSettings` (all placeholders, per kg of organ unless said):
  - **Propellant and stores (Q3):** `IonFuelType` → `"thrumbrood-biomass"`; `SkinStore_m3PerKg` (the larva's small biomass store in the solar skin), `GutStore_m3PerKg`; `SpineChitin_kgPerDay`.
  - **Bite:** `BiteRange_m` 2 000, `BiteCycle_s` 10, `BiteSlugShare` 0.05 (slug mass per kg of mandibles), `BiteJawSpeed_ms` 50.
  - **Fire control (sensor pits):** `FireControlRange_mPerKg`, `FireControlTracking_ms`, torch wavelength, sensitivity and power per kg.
  - **Spines:** `SpineSlugMass_kg`, `SpineMuzzle_ms`, `SpineCaliber_mm`, `SpineMagazine_perKg`, `SpineCycle_s`, `SpineReload_s`, `SpineChargeEfficiency`, `SpineRange_m`.
  - **Heat vents:** `VentRange_m`, `VentTracking_ms`, `VentShots_perSPerKg`, `VentEffectiveness`.
  - **Crown:** `CrownRange_m`, `CrownWavelength_nm`, `CrownJoules_perKg`, `CrownAperture_m`, `CrownDraw_kWPerKg`.
  - `OrganTemplates` gains shape-only entries so the layout solver uses the real templates' Shape blocks (`ShipDesignLayout.cs:104-127`): `gut` → `general-cargo-hold`, `spine-launcher` → `railgun`, `heat-vents` → `point-defence-mount`, `resonance-crown` → `laser-weapon`. `mandibles` stays `thrumbrood-mandibles` (default box, pinned fore, step 7 below).
- **Basemod** `materials.json`: `thrumbrood-biomass` (`ProcessedMaterial`, `general-storage`, `PartMatUniqueID` `thrumbrood-tissue`, no industry type, no costs). The faction unlocks it.
- `ThrumbroodDB`: `public DateTime LastBiteAt;`.

### Code
1. **The recipe** (`ThrumbroodOrgans.Attributes`, from A) gains cases. Numbers scale with organ mass, as now:
   - `solar-skin`: solar as now, **plus** `CargoStorageAtb("general-storage", mass × SkinStore_m3PerKg)`: the larva's propellant (Q3).
   - `gut`: `CargoStorageAtb("general-storage", mass × GutStore_m3PerKg)`: the main store.
   - `sensor-pits`: the passive sensor as now, **plus** `BeamFireControlAtbDB(range, tracking, torch…)`. `FireControlTracking.RequireActiveLock` is a global true, so the creature needs a torch to lock. It shows on enemy sensors when it locks, which fits a hunting animal.
   - `spine-launcher`: `GenericWeaponAtb(1, 1, 1, 1)` (the kinetic class's documented pairing) + `KineticWeaponAtb("Spine", "thrumbrood-chitin", …)`. The gun reloads from cargo through `LoadFromCargo` (`KineticWeaponAtb.cs:222-241`), so the spine organ grows its own ammunition: each daily pass turns up to `SpineChitin_kgPerDay` × mass of biomass in the stores into `thrumbrood-chitin` cargo (`CargoStorageDB` remove and add).
   - `heat-vents`: `PointDefenceAtb(range, tracking, shots, effectiveness, false)`. It fires at incoming missiles on its own (`PointDefenceAtb.cs:70-74`).
   - `resonance-crown`: `GenericWeaponAtb` + `GenericBeamWeaponAtb(range, wavelength, joules, aperture, M²)` + `PowerConsumerAtb(draw, tier)`, fed from the plant and the store organ.
   - `mandibles`: the eating attribute as now. The bite is not an attribute (below).
   - `brood-sac`: the marker (Q8). No missile organ (Q7).
2. **Where food goes** (`ThrumbroodGrowth.Feed`; slice F adds healing in the middle). A meal first tops up the biomass stores (skin, then gut) as `thrumbrood-biomass` cargo units, up to their free volume, and then feeds growth as now. A queen's meal still goes to her reserve. Default picked here: stores first, so a creature that eats can always move and reload.
3. **Weapons and steps.** New `static void ThrumbroodWeapons.Wire(Entity creature)` (new file `GameEngine/Thrumbrood/ThrumbroodWeapons.cs`), called at the end of each `ThrumbroodBody.Step`:
   - gives the sensor pits' `FireControlAbilityState` the spine and crown `WeaponState`s as children, as `ExpanseFlashpointStart` does (`ExpanseFlashpointStart.cs:396-413`);
   - when the creature already has a `GenericFiringWeaponsDB`, it calls `RemoveWeapons` and then `AddWeapons` for those instances, so the firing copy picks up the new magazine and reload numbers (§2, "Resizing weapons"; `GenericFiringWeaponsDB.cs:54, 146-168`);
   - the gut's and skin's hold volume after a resize goes through the same recalculation a refit uses. That path is inferred: the first test pins it.
4. **Engage, for tests now and the AI later.** `static void ThrumbroodWeapons.Engage(Entity creature, Entity target)`: `SetTarget`, `IsEngaging = true`, and add the weapons to `GenericFiringWeaponsDB`, as `ExpanseFlashpointStart.OpenFire` (`:419-447`). Plus `Cease(creature)`.
5. **The bite** (Q6). New `GameEngine/Thrumbrood/ThrumbroodBite.cs`:
   - `public static bool TryBite(Entity creature, Entity target, DamageQueue queue)`:
     - refuses when the target is not a ship (`ShipInfoDB`), is a colony (Q13), is out of `BiteRange_m`, when `BiteCycle_s` has not passed since `LastBiteAt`, or when the creature has no living mandibles;
     - otherwise it builds one `KineticHit` per mandible organ: mass = organ mass × `BiteSlugShare`, velocity = the relative velocity plus `BiteJawSpeed_ms` along the line to the target, material `thrumbrood-chitin`, impact from `ShipFacing.ImpactFrom` (as `KineticSalvoProcessor.ToDamageEvents`, `:178-194`);
     - it queues them with `queue.Add(target, hits, creature, "Bite", null)` and stamps `LastBiteAt`.
   - The caller runs `queue.ResolveAll()`. A bite never touches the fire-control chain or `WeaponState`, and it goes through DS3D like any hit. A wreck is not bitten: it is eaten (D).
6. **Damage roles.** `DamageRoles` picks roles from attributes (`GameEngine/Damage/DamageRoles.cs:37-68`), so the spine and crown are weapons, the gut is cargo, and the sensor pits are a sensor with no new code. The biomass in the stores is a contents block, so a gut hit spills biomass (`ContentsLost`).
7. **The mandibles go fore.** In `ThrumbroodBody.Step`, after `Recalculate`, the mandibles' slot is pinned at the nose (`ShipDesign.PinSlot`, `:304-354`), at the front of the outline on the centreline.
8. **The ion drive** burns biomass from the stores (`IonFuelType`). Whether `NewtonThrustAbilityDB` burns any cargo good named as its fuel is Kepler request 3 (unchanged). The drive still keeps the thrust it grew in with (Kepler request 2).

### Tests (`Pulsar4X.Tests/Thrumbrood/ThrumbroodSliceCTests.cs`; all with the simple engine and `GasAndFireInNpcOnlyCombat` off, so they run fast; none of the long combat tests)
- `ALarva_IsBornWithASmallBiomassStore_AndAMealFillsItFirst`.
- `AStageEightCreature_WiredByHand_DamagesAShipWithItsSpines`: `Engage` it on an unarmed freighter at 50 km, and step the processors for a few minutes of game time. A component of the target loses health, and chitin leaves the creature's store.
- `TheSpines_ReloadFromGrownChitin`: an empty magazine, biomass in the gut, one daily pass, then a reload.
- `ABiteAtOneKm_DamagesTheTarget_AndAtFiveKmDoesNot`.
- `ABite_WaitsForItsCycle`.
- `ABite_NeverHitsAColony` (Q13).
- `TheHeatVents_ShootDownAMissile` (the point-defence test setup of `PointDefenceTests`, with the creature as the defender).
- `TheCrown_DrawsPowerWhileEngaged`.
- `AGrowthStep_ReAddsTheWeapons_WithTheirNewMagazine`.
- `TheSensorPits_LockWithTheirTorch` (it fires only once locked).

---

## Slice F. Healing (Jon's rule)

**Goal:** an organ heals slowly, a lost organ grows back even more slowly, the time scales with the damage, and healing is part of growth: while a creature is injured, its food goes into repair, not growth. No healing in combat (Q15). Size S–M (about 1 day). Needs A and C (the stores). B makes regrowth a step.

### The rule
- **Debt.** Each organ carries a repair debt in kg, worked out when the daily pass reads the creature, not stored twice:
  - a damaged organ: `(1 − health) × mass`;
  - a lost organ: `mass × RegrowCostFactor` (default 1.5, so a lost organ costs more food than its mass);
  - the carapace: `(1 − mean plate health) × carapace mass`.
- **Food goes to repair first.** While the debt is above 0, `Feed` (after the stores) puts the meal into `ThrumbroodDB.RepairPool_kg`, not into growth. Once there is no debt left, the pool's remainder is fed to growth as an ordinary meal. A queen's meals still go to her reserve. When she is injured, the reserve pays for her healing first. (Default picked here: a queen heals from her reserve.)
- **Speed limit (time scales with damage).** In each daily pass, out of combat, each damaged organ heals by at most `HealFraction_perDay` (default 0.02) × its mass, paid from the pool at `HealCost_kgPerKg` (default 1). A 50 % damaged organ therefore takes about 25 days, a 10 % one about 5 days, whatever its size, provided the food is there.
- **Lost organs.** A lost organ regrows by at most `RegrowFraction_perDay` (default 0.005) × its recorded mass. A whole organ takes about 300 days at the defaults: "even longer". When its debt is paid in full, it is reinstalled at its recorded mass and full health, and that is a growth step (B). Damaged organs are paid before lost ones, so a creature first recovers what it still has.
- **Order** when food is short: the most damaged living organ first (lowest health), then the carapace, then lost organs, largest first; ties by organ order. This is deterministic, with no RNG.
- **Not in combat** (Q15). Healing and regrowth wait while a hostile armed ship (`MissileTargeting.IsHostileShip` and a `GenericFiringWeaponsDB` or a weapon part) is within `WreckSafeRange_km` (the same rule as eating in D). Food still goes into the pool: the creature is still injured.
- **How health goes up.** `ComponentInstance.HealthPercent` is raised directly. DS3D treats a Pulsar health above its own as a repair and starts a fresh session (`lib/DamageSim3D/README.md`, "Pulsar's health is the authority"), which is acceptable out of combat. Plates are raised with `ShipArmor.SetArmorPlateHealth`, one plate after another, lowest first.
- **Starvation** (rule 3) is still checked before healing: a creature that has lost every solar organ and its store dies, even if it could regrow them.

### Data
- `ThrumbroodDB`: `public double RepairPool_kg;`.
- `ThrumbroodSettings`: `HealFraction_perDay` 0.02, `RegrowFraction_perDay` 0.005, `RegrowCostFactor` 1.5, `HealCost_kgPerKg` 1, `WreckSafeRange_km` (shared with D) 1 000.

### Code
- New `GameEngine/Thrumbrood/ThrumbroodHealing.cs` (static): `Debt_kg(creature, db)`, `InCombat(creature, settings)`, and `Heal(creature, db, settings, days)`, which spends the pool in the order above and returns whether an organ came back (so the caller runs a step).
- `ThrumbroodGrowth.Feed`: stores first (C), then the pool while `Debt_kg > 0`, then growth.
- `ThrumbroodProcessor.CreatureStep`: after `Sync` and the death check, `Heal(...)` for the days since the last pass, then `ThrumbroodBody.Step` when an organ came back.
- `ShipArmor.RestoreAllArmorPlates` is not used: plates heal one at a time.

### Tests (`Pulsar4X.Tests/Thrumbrood/ThrumbroodHealingTests.cs`)
- `AnInjuredCreature_PutsItsFoodIntoRepair_NotGrowth`: `GrowthMass_kg` unchanged and the pool up after a meal.
- `AHalfDamagedOrgan_HealsInAboutTwentyFiveDays`; `ATenPercentDamagedOrgan_HealsFaster`.
- `ALostOrgan_GrowsBackMoreSlowly_AndComesBackWhole_AtAGrowthStep`.
- `WithNoFood_NothingHeals`.
- `NothingHeals_WhileAnArmedEnemyIsNear` (Q15); `FoodStillGoesToThePool_WhileInCombat`.
- `OnceHealed_TheRestOfThePool_GoesToGrowth`.
- `TheCarapace_HealsPlateByPlate`.
- `AStarvedCreature_DiesBeforeItCanRegrow`.

---

## Slice D. Wrecks, eating and harvesting (after the salvage slices)

**Goal:** creatures eat wrecks, including dead siblings, and gain jump drives and reactors from what they eat. Size M (1–2 days, down from 2–3, because salvage did the wreck). Needs A, B, C, and salvage **S1** (the wreck entity, made for creatures too), **S2** (decay and the cap, so eaten-down wrecks clean up), **S3** (the wreck rule, so ship wrecks hold parts such as jump drives) and **S6** (`Wrecks.Take`).

### How it builds on salvage
- **The wreck already exists.** S1's `Wrecks.WreckAndDestroy` is the death branch that slice A shares, so a dead creature leaves a wreck with no D code. Its parts are its living organs, its scrap is its lost organs at `DestroyedScrapShare`, its hull is its chitin armour, and its cargo is its stores' biomass and chitin. S1's wreck keeps the body design by reference after B removes it from `Bodies`.
- **Eating is salvage with a mouth.** S6's `Wrecks.Take(wreck, kg, order)` takes mass in a given order and returns what came off: resources by id, and whole parts. D adds one order, `WreckTakeOrder.Eat`: scrap first, then hull, then parts (lightest first), and never cargo. Cargo is left for salvors, apart from a Thrumbrood wreck's biomass and chitin, which are food.
- **Contested wrecks.** A salvor and a creature can work the same wreck. Whatever one takes is gone for the other. A salvor that takes a jump drive first denies the creatures the harvest.

### Data
- `ThrumbroodSettings`: `WreckEatTime_hours` (per tonne, for `NewOrganMass_kg` of mandibles; scales with mandible mass), `WreckGrowthYield` 0.6, `SiblingGrowthYield` 0.8, `HarvestChance_Jump` 0.25, `HarvestChance_Reactor` 0.25, `JumpOrganMinStage` 6, `ReactorOrganMinStage` 5, `JumpOrgan_MaxMassPerKg`, `ReactorOrgan_kWPerKg`.
- `ThrumbroodFactionDB`: `public bool CanGrowJumpDrive, CanGrowReactor;` (faction-wide, thrumbrood.md §6).
- `ThrumbroodSettings.OrganTemplates`: `jump-organ` → `jump-drive` template (Shape) and `reactor-organ` → the reactor template.

### Code
1. **Eating a wreck** (`ThrumbroodProcessor.Eat`, `ThrumbroodProcessor.cs:85-105`, split into `EatRock`, as now, and `EatWreck`):
   - the creature has living mandibles;
   - a wreck (`Wrecks.IsWreck`) lies within `BiteRange_m`. Until the AI (E) moves creatures, they eat only wrecks next to them, which is where their own kills are. The nearest wreck is taken, ties by id;
   - no hostile armed ship is within `WreckSafeRange_km` (`ThrumbroodHealing.InCombat`, F);
   - kg = 1 000 × days × 24 / `WreckEatTime_hours` × mandible mass / `NewOrganMass_kg`;
   - `Wrecks.Take(wreck, kg, WreckTakeOrder.Eat)`, and `Feed(creature, eaten × yield)`. The yield is `SiblingGrowthYield` when the wreck's `FormerOwnerId` is the creature's faction, else `WreckGrowthYield`;
   - a wreck the creature can eat is preferred over a rock. One food a day.
2. **Harvesting.** For each whole part `Take` returned, a `JumpDriveAtb` rolls `HarvestChance_Jump` on `creature.Manager.RNG` (the system stream), and so does a fuelled `EnergyGenerationAtb` for `HarvestChance_Reactor`. A success sets the faction flag and logs one event. The roll happens only once per part.
3. **Growing the organ.** `ThrumbroodGrowth.FireTrigger`: at a trigger at or above `JumpOrganMinStage` (or `ReactorOrganMinStage`), with the flag set and no such organ yet, it also adds `jump-organ` (or `reactor-organ`) at `NewOrganMass_kg`. A queen never gets a jump organ (`TryMakeQueen` already removes the ability; `FireTrigger` also skips the organ for a queen).
4. **Recipe cases** (`ThrumbroodOrgans.Attributes`):
   - `jump-organ`: `JumpDriveAtb` with `MaxJumpMass_kg` = organ mass × `JumpOrgan_MaxMassPerKg`. Its install is symmetric (`GameEngine/JumpPoints/JumpDriveAtb.cs:34-50`), so it can be resized at steps.
   - `reactor-organ`: `EnergyGenerationAtb` with fuel `thrumbrood-biomass`, output = mass × `ReactorOrgan_kWPerKg`.
5. **Living ships are not eaten.** They are bitten (C) and shot until salvage's wreck rule (S3) wrecks them, then eaten. Siblings and rival candidates (G) are eaten the same way.

### Tests (`Pulsar4X.Tests/Thrumbrood/ThrumbroodSliceDTests.cs`)
- `ACreatureNextToAWreck_EatsIt_AndGrows`: mass taken off the wreck, and growth at `WreckGrowthYield`.
- `ADeadSibling_FeedsAtTheSiblingYield`.
- `ACreature_DoesNotEat_WhileAnArmedEnemyIsNear`.
- `AWreckTwoKmAway_IsNotEaten_YetAtOneKmItIs`.
- `EatingAJumpDrive_CanUnlockTheJumpOrgan` (seeded so the roll succeeds), and the next trigger at or above `JumpOrganMinStage` adds a `jump-organ` with a `JumpDriveAbilityDB`.
- `AQueen_NeverGrowsAJumpOrgan`.
- `ASalvorThatTookTheJumpDrive_LeavesNothingToHarvest`.
- `AnEatenOutWreck_RemovesItself` (S2's rule).
- `TheCreatures_LeaveAWrecksCargo_ForSalvors`.

---

## Later slices (as planned; the build status follows)

- **E. Combat AI** (§5). The daily modes (graze, hunt, eat, guard, flee, feed the candidate, migrate) and the 5 s combat pass. Settled for E:
  - packs share a target and are not fleets (Q11);
  - prefer prey with jump drives and reactors (Q12);
  - never target colonies (Q13);
  - players cannot order creatures (Q17), so creatures stay "automated" for `CommandTranslator`;
  - follow `UseSimpleForOutOfViewNpcCombat` (Q16).

  It uses `ThrumbroodWeapons.Engage`/`Cease` and `ThrumbroodBite.TryBite` from C. Flee goes home to heal (F). It still needs Kepler requests 1, 3 and 4.
- **G. Queen rivalry, migration and the start setting** (thrumbrood.md §3, Q15–Q21). Rival candidates fight, using C and E, and the winner eats the dead, using D.
- **H. Look and numbers.** Organic Shape templates (Bonestell) and every setting above (Tweaker).

## Build status of D, E, G and H

- **D. Built** (commit 8da761b1d). `WreckTakeOrder.Eat` in `Wrecks.Take`: scrap, then hull, then parts with life in them, lightest first (a partial bite is kept as `WreckPart.EatenKg`), then a Thrumbrood wreck's biomass and chitin; other cargo stays for salvors. A creature eats the nearest wreck within `BiteRange_m`, at `WreckGrowthYield` or `SiblingGrowthYield`, never with an armed enemy near. Eating a whole jump drive or a fuelled reactor may (`HarvestChance_Jump`/`_Reactor`) teach the faction the jump organ or reactor organ (`ThrumbroodHarvest` event), grown at the next trigger at or above `JumpOrganMinStage`/`ReactorOrganMinStage`, never by a queen. Tests: `ThrumbroodSliceDTests` (11).
- **E. Built** (commit d951ab9d0). `ThrumbroodAI.Plan` gives each creature a daily mode (guard, rival fight, flee, migrate, feed the candidate, eat, hunt, graze); `ThrumbroodCombatProcessor` runs the 5 s pass (`CombatPassFrequency`) only while a creature holds `ThrumbroodCombatDB`, at full rate in background systems. Packs within `PackRadius_km` share a target (Q11), prefer prey with a jump drive or fuelled reactor (Q12), weigh armed prey ×`ArmedPreyWeight` against `HuntMassRatio`, never target colonies (Q13). A hit creature joins the fight; a hit queen calls her guard. Moves go through the engine's `MovePlanner`, `ThrustToTargetCmd` and `ShipJumpAction`, with biomass as propellant; the player still cannot order a creature (Q17). Tests: `ThrumbroodSliceETests` (14). **Movement caveat:** Kepler requests 1 and 4 (go to and stay by a small body; hold station at a distance) are not in the engine, so an intercept is a collision course that may overshoot, and a move `MovePlanner` refuses is noted in `ThrumbroodDB.MoveNote` and not retried until the target changes. Out-of-view fights follow the engine's `UseSimpleForOutOfViewNpcCombat` (Q16) through the ordinary weapons path.
- **G. Built** (commit c93ff19fa). With no queen, the others feed the candidate: `CandidateShare` of each meal is carried and handed over within `FeedRange_km` (a full load of `CarryLoad_kg` sends the carrier to her); she is crowned at the last stage (Q15), and after `NewQueenGrowth_days` she is grown to full size and crowned anyway. `SeedQueen` seeds a full-size queen. Two or more top-stage creatures that can fight are rival candidates and hunt each other; the winner eats the dead at `SiblingGrowthYield`. A creature with a jump organ at `MigrateMinStage` or more leaves a full system (`MaxPerSystem`) or one with less than `MigrateFoodFloor_kg` of food through the nearest jump point its faction knows; the queen and the candidate never jump. The start setting puts the nest at least `MinStartJumps` (the scenario's `ThrumbroodJumps`) from the start, searching `StartJumpsSearch` further; the test starts keep `ThrumbroodJumps` 0. Larvae are counted per system (`ThrumbroodFactionDB.BornIn`) and named `Thrumbrood Larva <system>-<n>`. Tests: `ThrumbroodSliceGTests` (10).
- **H. Built.** `ThrumbroodShapes`: an organic Shape for every organ (including `jump-organ` and `reactor-organ`), in engine code, picked by `ShipDesignLayout.TemplateShapeOf` for an organ design. Each keeps its template's placement and envelope, so slice B's layout, carapace and step behaviour are unchanged; only the zones are organic (sacs, domed tubes, pits, membranes). Not basemod templates: a start that unlocks every template would offer them to players. No art: portraits stay as they were. Every setting is a named placeholder, listed with its default in [Every setting (Tweaker)](#every-setting-tweaker). Tests: `ThrumbroodSliceHTests` (4), including one that reads the table below and checks each setting and default against `ThrumbroodSettings`.

## Every setting (Tweaker)

All placeholders, all in `ThrumbroodSettings` (per faction; the two pairs marked static are engine-wide timings). `ThrumbroodSliceHTests.EverySettingInThePlan_ExistsWithItsDefault` reads this table: every row must be a setting with that default, and every setting must have a row. A table or style is written out in the code. The slice column says which slice added it ("core" is the creature basics of thrumbrood.md). The chitin and tissue PartMat numbers (A) are in basemod `particleMaterials.json`, not here.

| Setting | Default | Slice |
|---|---|---|
| `ProcessorRunFrequency` (static) | `TimeSpan.FromDays(1)` | core |
| `ProcessorFirstRunOffset` (static) | `TimeSpan.FromHours(12)` | core |
| `FactionName` | `"The Thrumbrood"` | core |
| `Abbreviation` | `"THB"` | core |
| `LarvaDesignName` | `"Thrumbrood Larva"` | core |
| `ArmorId` | `"thrumbrood-chitin-armor"` | core |
| `ArmorThickness` | `0f` | core |
| `StageThresholds_kg` | `0, 500, 1_500, 3_500, 7_000, 12_000, 20_000, 32_000, 50_000, 75_000, 110_000, 160_000` (list) | core |
| `EvolutionOrgans` | `(list, see code)` | core |
| `NewOrganMass_kg` | `100` | core |
| `EnlargeChunk_kg` | `100` | core |
| `SpawnInterval_days` | `30` | core |
| `SpawnMassCost_kg` | `400` | core |
| `ReserveKgPerKWh` | `0.05` | core |
| `BroodSacReserve_kgPerKg` | `1` | item 18 (1 Jan 2027) |
| `MaxPerSystem` | `30` | core |
| `NewQueenGrowth_days` | `365` | core |
| `Density_kgm3` | `1_000` | core |
| `OrganTemplates` | `(table, see code)` | core |
| `SolarArea_m2PerKg` | `1` | core |
| `SolarPeakWavelength_nm` | `550` | core |
| `SolarBandwidth_nm` | `300` | core |
| `SolarBestEfficiency_pct` | `24.4` | core |
| `SolarWorstEfficiency_pct` | `12.2` | core |
| `StoreKJPerKg` | `500` | core |
| `StoreCRate` | `1` | core |
| `StoreEfficiency` | `0.9` | core |
| `IonExhaustVelocity_ms` | `40_000` | core |
| `IonFuelBurn_kgPerSPerKg` | `0.000004` | core |
| `IonFuelType` | `"thrumbrood-biomass"` | core |
| `IonEfficiency` | `0.7` | core |
| `DriveInitialMass_kg` | `20` | item 72 (1 Jan 2027) |
| `SolarTargetOutput_kWPerKg` | `0.16` | item 72 (1 Jan 2027) |
| `PlasmaExhaustVelocity_ms` | `18_000` | item 72 (1 Jan 2027) |
| `PlasmaFuelBurn_kgPerSPerKg` | `0.000009` | item 72 (1 Jan 2027) |
| `PlasmaFuelType` | `"thrumbrood-biomass"` | item 72 (1 Jan 2027) |
| `PlasmaEfficiency` | `0.6` | item 72 (1 Jan 2027) |
| `SensorArea_m2PerKg` | `0.05` | core |
| `SensorSensitivity_W` | `8e-12` | core |
| `SensorPeakWavelength_nm` | `600` | core |
| `SensorBandwidth_nm` | `250` | core |
| `AsteroidBite_kgPerDay` | `50` | core |
| `AsteroidGrowthYield` | `0.2` | core |
| `EatRange_km` | `100` | core |
| `EdibleBodyTypes` | `(list, see code)` | core |
| `LarvaGraze_kgPerDay` | `20` | item 18 (1 Jan 2027) |
| `KillLostOrganShare` | `0.5` | A |
| `ChitinId` | `"thrumbrood-chitin"` | A |
| `TissueId` | `"thrumbrood-tissue"` | A |
| `OrganChitinShare` | `(table, see code)` | A |
| `DefaultChitinShare` | `0.2` | A |
| `RelayoutGrowth_pct` | `25` | B |
| `CarapaceThicknessFloor_mm` | `2` | B |
| `CarapaceThicknessCap_mm` | `60` | B |
| `BodyStyle` | `(see code)` | B |
| `BiomassId` | `"thrumbrood-biomass"` | C |
| `SkinStore_m3PerKg` | `0.0005` | C |
| `GutStore_m3PerKg` | `0.005` | C |
| `SpineChitin_kgPerDay` | `0.5` | C |
| `BiteRange_m` | `2_000` | C |
| `BiteCycle_s` | `10` | C |
| `BiteSlugShare` | `0.05` | C |
| `BiteJawSpeed_ms` | `50` | C |
| `FireControlRange_mPerKg` | `10_000` | C |
| `FireControlTracking_ms` | `5_000` | C |
| `SpineSlugMass_kg` | `2` | C |
| `SpineMuzzle_ms` | `4_000` | C |
| `SpineCaliber_mm` | `30` | C |
| `SpineMagazine_perKg` | `0.1` | C |
| `SpineCycle_s` | `5` | C |
| `SpineReload_s` | `60` | C |
| `SpineDispersion_mrad` | `0.1` | C |
| `SpineChargeEfficiency` | `0` | C |
| `SpineRange_m` | `100_000` | C |
| `VentRange_m` | `5_000` | C |
| `VentTracking_ms` | `10_000` | C |
| `VentShots_perSPerKg` | `0.01` | C |
| `VentEffectiveness` | `0.3` | C |
| `CrownRange_m` | `200_000` | C |
| `CrownWavelength_nm` | `700` | C |
| `CrownJoules_perKg` | `1_000` | C |
| `CrownAperture_m` | `0.5` | C |
| `CrownDraw_kWPerKg` | `1` | C |
| `HealFraction_perDay` | `0.02` | F |
| `RegrowFraction_perDay` | `0.005` | F |
| `RegrowCostFactor` | `1.5` | F |
| `HealCost_kgPerKg` | `1` | F |
| `WreckSafeRange_km` | `1_000` | F |
| `WreckEatTime_hours` | `24` | D |
| `WreckGrowthYield` | `0.6` | D |
| `SiblingGrowthYield` | `0.8` | D |
| `HarvestChance_Jump` | `0.25` | D |
| `HarvestChance_Reactor` | `0.25` | D |
| `JumpOrganMinStage` | `6` | D |
| `ReactorOrganMinStage` | `5` | D |
| `JumpOrgan_MaxMassPerKg` | `200` | D |
| `JumpOrgan_EnergyPerTonne_kJ` | `1_000` | D |
| `ReactorOrgan_kWPerKg` | `10` | item 72 (1 Jan 2027) |
| `ReactorOrgan_BiomassKgPerKWh` | `0.005` | item 72 (1 Jan 2027) |
| `CombatPassFrequency` (static) | `TimeSpan.FromSeconds(5)` | E |
| `CombatPassFirstRunOffset` (static) | `TimeSpan.FromSeconds(2)` | E |
| `HuntMassRatio` | `1.0` | E |
| `ArmedPreyWeight` | `2` | E |
| `HuntRange_km` | `1_000_000` | E |
| `NoticeRange_km` | `1_000` | E |
| `PackRadius_km` | `10_000` | E |
| `FleeAt` | `0.4` | E |
| `FleeRatio` | `2` | E |
| `GuardRange_km` | `10_000` | E |
| `GuardRadius_km` | `1_000_000` | E |
| `WreckReach_km` | `1_000_000` | E |
| `MigrateMinStage` | `6` | E |
| `MigrateFoodFloor_kg` | `100_000` | E |
| `JumpGateRange_km` | `1_000` | E |
| `MoveRetry_days` | `5` | item 18 (1 Jan 2027) |
| `CandidateShare` | `0.5` | G |
| `CarryLoad_kg` | `500` | G |
| `FeedRange_km` | `100` | G |
| `MinStartJumps` | `3` | G |
| `StartJumpsSearch` | `5` | G |

## Defaults picked in this plan (not asked)

1. A creature that never grew a store counts as having lost it (rule 3): a stage-2 creature that loses its solar skin starves.
2. From slice B, the carapace is armour only, not a component. It cannot be "lost", and its damage is plate damage. Rule 2 counts only organs that can be lost.
3. One body design object per creature, changed in place at each step (not a new object per step).
4. Food fills the biomass stores first, then repair (F), then growth.
5. Spine ammunition is `thrumbrood-chitin` cargo, grown daily from stored biomass by the spine organ. The gut and skin hold `thrumbrood-biomass`, whose PartMat is tissue.
6. Heal speed is a fraction of the organ's mass a day (2 %), and regrowth a quarter of that, at 1.5 × the mass in food. Damaged organs are paid before lost ones.
7. A queen heals from her spawn reserve.
8. Creatures eat only wrecks within `BiteRange_m` until the AI can move them. They eat scrap, then hull, then parts, and leave cargo (except Thrumbrood biomass and chitin).
9. The creature fire control has a torch: `RequireActiveLock` is global, so the creature must light its target to lock.

## Files (all slices)

- New: `GameEngine/Thrumbrood/ThrumbroodBody.cs` (A, B), `ThrumbroodWeapons.cs` and `ThrumbroodBite.cs` (C), `ThrumbroodHealing.cs` (F); tests `Pulsar4X.Tests/Thrumbrood/ThrumbroodSliceATests.cs`, `…SliceBTests.cs`, `…SliceCTests.cs`, `ThrumbroodHealingTests.cs`, `…SliceDTests.cs`.
- Changed: `ThrumbroodDB.cs`, `ThrumbroodSettings.cs`, `ThrumbroodOrgans.cs`, `ThrumbroodGrowth.cs`, `ThrumbroodProcessor.cs`, `ThrumbroodFactory.cs`; `GameEngine/Damage/DamageResultApplier.cs` (the kill-rule call, A); `GameEngine/Engine/Components/ComponentInstancesDB.cs` (re-key slots, B).
- Data (basemod only): `particleMaterials.json` (two PartMats), `materials.json` (chitin, tissue, biomass), `armor.json` (chitin armour).
- Not changed: `lib/DamageSim3D/`, Movement code (Kepler requests stand), sol-trade.
