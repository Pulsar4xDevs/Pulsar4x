# Legacy fuel tank shells removed

Status: built 2026-12-11 on `ada/legacy-tank-20261211`, focused tests pass apart from two tests that encode the old
starting masses (see "Tests"). Not played.

2026-12-17 (job fixes-1217): the compatibility left by this removal is gone too, as no save compatibility is needed:
`FormerIds` (the old ids `fuel-cargo-hold` and `stainless-steel-fuel-tank`, and `ComponentTemplateBlueprint.FindByFormerId`),
`FormerValues` (the legacy shell ids), and `FuelTankShellMigration` with its call on load. A design or start list that names an old
id or a legacy shell no longer loads. The sections below describe the 11 Dec state.

Jon, 11 Dec 2026 5:04 PM: "we can remove the legacy fuel tank I think. change existing designs to the new stainless."

Background: [fuel tank merge](fuel-tank-merge.md) kept two legacy options in the `fuel-tank` Shell Material dropdown
so old designs kept their exact numbers, and [playtest fixes 10 Dec, fix 5](playtest-fixes-20261210.md) hid them in
the designer.

## What was removed

From `basemod/TemplateFiles/installations.json`, template `fuel-tank`:

* The two dropdown options: `legacy-fuel-hold` ("Mixed steel and aluminium (legacy fuel hold)": 23.5 kg/m^2 areal
  mass, 0.75 stainless + 0.25 aluminium, 1 build point per kg) and `legacy-stainless-tank` ("Stainless steel, flat
  4 mm (legacy tank)": flat 4 mm wall at 8000 kg/m^3, no fittings).
* Every legacy branch in the `if()` chains of Shell Strength, Minimum Gauge, Shell Thickness, Shell Density, Fittings
  Mass, Build Points per kg, Stainless Steel Share and Aluminium Share. Shell Thickness is now just
  `Max(Minimum Gauge, P * r / (2 * strength / SF))`, and Fittings Mass is the constant `50`.
* The `Shell Areal Mass` property and its Dry Weight term `(4 * Pi * r * r) * Shell Areal Mass`. Only the legacy fuel
  hold used it; for the three materials it was `* 0`, and `x + 0.0` is exactly `x`, so their Dry Weight is unchanged
  to the bit.
* The legacy sentences in the Shell Material, Shell Strength, Minimum Gauge, Shell Thickness and Fittings Mass
  descriptions.

The dropdown now lists exactly Stainless steel, Aluminium, Carbon fibre. Their numbers do not change (pinned by
`TheThreeMaterials_KeepTheirNumbers`, `EachMaterial_SetsMassCostAndBuildPoints` and the `NewStainless*` constants).

Client: `DesignerWidgetHelper.VisibleOptions` no longer hides values that the template's `FormerIds` give (there are none to
hide now). It lost its `template` parameter. Locked materials (carbon fibre before Composite Materials) are still
hidden, and the edited design's own value is still listed (`keepValue`).

## How old ids and values map

* Old template ids stay as `FormerIds` of `fuel-tank`, now with the stainless shell:
  `fuel-cargo-hold` -> Shell Material `stainless-steel`, Tank Radius 8;
  `stainless-steel-fuel-tank` -> Shell Material `stainless-steel`, Tank Volume 2500.
  A design naming an old id with no size gets the old default size; a design that sets Tank Radius (old holds) keeps
  the radius as its input, one that sets Tank Volume keeps the volume.
* New template field `FormerValues` on a property (`ComponentTemplatePropertyBlueprint`, beside `FormerNames`): old
  value to the value it loads as. Shell Material has
  `{ "legacy-fuel-hold": "stainless-steel", "legacy-stainless-tank": "stainless-steel" }`.
  `ComponentDesignProperty.SetValueFromString` applies it, so it covers every replay of a string value: design JSON
  (`ComponentDesignFromJson`), and saved inputs replayed by `DesignerInputs.Apply` (the Components window opening a
  saved design, the server's `CreateComponentDesignCommand` check, `OptionStats`). A replayed legacy value comes out
  as `stainless-steel` in the design's saved inputs. Any other unknown value is unchanged from before (it is kept as
  typed and every chain falls back to the stainless numbers).
* Saves: a save holds its own copy of every template. `FuelTankShellMigration.AfterLoad` (called from `Game`'s load
  step after `JumpDriveMigration`) patches each copy of `fuel-tank` (the save's starting data, and each faction's
  locked and unlocked lists): removes the two legacy options from the dropdown, adds the `FormerValues` map, and
  switches the `FormerIds` presets to `stainless-steel`. The old legacy branches in that copy's formulas stay but are
  never reached. Running it again changes nothing.
  Designs already made in a save keep their stored numbers (mass, cost, attributes) and built parts are not touched;
  only when such a design is opened and saved again does it become a stainless tank. See question 5.
* A save from before the merge (07 Dec), with its own `fuel-cargo-hold` / `stainless-steel-fuel-tank` templates, is
  untouched as before (`AnOldSavesOwnOldTemplate_StillWins_ForItsOwnId`).

## Data changed

* `scenarios/warp-tech-start/designs/componentDesigns.json`: `default-design-fuel-farm-5000k`,
  `default-design-fuel-tank-1000`, `-1500`, `-3000` now name TemplateId `fuel-tank` (were
  `stainless-steel-fuel-tank`). UniqueId, Name and Tank Volume unchanged; no Shell Material property added
  (stainless steel is the default).
* `scenarios/testing/componentDesigns.json`: `default-design-fuel-tank-25`, `-50`, `-135`, `-450` the same.
* Start lists (`StartingItems`): `warp-tech-start/colonies.json` (5 lists) and `early-tech/colonies.json` (4 lists) now
  name `fuel-tank` once where they named `fuel-cargo-hold` and `stainless-steel-fuel-tank` (or the latter alone).
  `ColonyFactory` passes each id to `FactionDataStore.Unlock`, which takes `fuel-tank` directly, so this is the same
  unlock. The old ids still resolve through `FormerIds` for any other mod's list. No other scenario or mod names them.

## Effect on the starting tanks

Before: the merged template at base (`4c80ff9cc`), legacy flat 4 mm shell, no fittings (numbers from the old
`FuelTankMergeTests`). After: stainless steel, wall `Max(3 mm, 0.3 * r / 300)`, 50 kg fittings. Credits = mass and
the resource cost is stainless steel = mass, both before and after. Fuel capacity is the Tank Volume and does not
change.

| design | volume (= capacity) m^3 | r m | wall after | mass before | mass after | change | build points before | after |
|---|---|---|---|---|---|---|---|---|
| default-design-fuel-farm-5000k (warp-tech-start) | 1,000,000 | 62.0 | 62.0 mm | 1,547,025 | 23,970,063 | +22,423,038 (x15.5) | 154,702 | 2,397,006 |
| default-design-fuel-tank-1000 (warp-tech-start) | 1,000 | 6.20 | 6.20 mm | 15,461 | 24,020 | +8,559 (+55 %) | 1,546 | 2,402 |
| default-design-fuel-tank-1500 (warp-tech-start) | 1,500 | 7.10 | 7.10 mm | 20,261 | 36,005 | +15,744 (+78 %) | 2,026 | 3,600 |
| default-design-fuel-tank-3000 (warp-tech-start) | 3,000 | 8.95 | 8.95 mm | 32,167 | 71,960 | +39,793 (+124 %) | 3,216 | 7,196 |
| default-design-fuel-tank-25 (testing) | 25 | 1.81 | 3 mm (gauge) | 1,319 | 1,040 | -279 (-21 %) | 131 | 104 |
| default-design-fuel-tank-50 (testing) | 50 | 2.29 | 3 mm (gauge) | 2,096 | 1,622 | -474 (-23 %) | 209 | 162 |
| default-design-fuel-tank-135 (testing) | 135 | 3.18 | 3.18 mm | 4,066 | 3,285 | -781 (-19 %) | 406 | 328 |
| default-design-fuel-tank-450 (testing) | 450 | 4.75 | 4.75 mm | 9,077 | 10,836 | +1,759 (+19 %) | 907 | 1,083 |

Masses in kg; credits and stainless steel are the same figures as the mass. early-tech uses the warp-tech-start designs.

### Starting ships

Ship mass after: the quickstart game (seed 12345678); before = after minus the tank change times the tank count
(armour follows volume, which does not change). Dry mass only; Δv falls with it (not computed here).

| scenario | ship | tanks | mass before kg | mass after kg | change |
|---|---|---|---|---|---|
| warp-tech-start | Cargo Courier | 1 x 3000 | 49,823 | 89,616 | +39,793 (+80 %) |
| warp-tech-start | Freighter | 1 x 1500 | 49,375 | 65,119 | +15,744 (+32 %) |
| warp-tech-start | Colony Ship | 1 x 1500 | 59,166 | 74,910 | +15,744 (+27 %) |
| warp-tech-start | Tanker | 1 x 1500, 1 x 3000 | 81,683 | 137,220 | +55,537 (+68 %) |
| warp-tech-start | Sanctum Adroit Gunship | 2 x 1000 | 78,986 | 96,104 | +17,118 (+22 %) |
| warp-tech-start | Ob'enn Dropship | 2 x 1000 | 84,041 | 101,159 | +17,118 (+20 %) |
| warp-tech-start | Starship | 1 x 1500 | 35,350 | 51,094 | +15,744 (+45 %) |
| warp-tech-start | Surveyor | 2 x 1000 | 56,368 | 73,486 | +17,118 (+30 %) |
| warp-tech-start | Miner (Prospector I) | 2 x 1000 | 51,813 | 68,931 | +17,118 (+33 %) |
| warp-tech-start | Crust Surveyor (Strata Survey) | 2 x 1000 | 50,373 | 67,491 | +17,118 (+34 %) |
| warp-tech-start | Prospector (Lode Mining) | 2 x 1000 | 50,110 | 67,228 | +17,118 (+34 %) |
| early-tech | Starship | 1 x 1000 | 31,029 | 39,588 | +8,559 (+28 %) |
| early-tech | Newton Tug | 1 x 3000 | 38,512 | 78,305 | +39,793 (+103 %) |
| testing | Ion Test Ship | 1 x 135 | | | -781 |
| testing | Plasma Test Ship | 1 x 450 | | | +1,759 |

Colonies: in warp-tech-start two colony entries start with 5 fuel farms and three with 1; in early-tech three start
with 1 (and NPC company kits carry them). A farm is now 23,970 t instead of 1,547 t of stainless steel, and its credits
and build points rise the same way.

Two existing tests pin the old starting masses and now fail (nothing was changed to make them pass, as asked):

* `EarthStartTests.QuickstartEarthColony_HasALogisticsOffice`: "every starting hull fits the 85 t starting slip" (Jon's
  call, 2026-11-15). Cargo Courier 89.6 t, Gunship 96.1 t, Dropship 101.2 t and Tanker 137.2 t no longer fit, so the
  starting yard cannot build them.
* `EmbodiedEnergyTests.Freight_ForAStockShip_FromTheMoveCostHook`: `EnergyPricing.ReferenceHauler.DryMass_kg` is
  51,813 kg, the starting Miner's dry mass, and the Miner is now 68,931 kg. The reference hauler prices depot
  delivery, so changing it moves market prices.

## Files touched

* `GameData/basemod/TemplateFiles/installations.json` (fuel-tank template)
* `GameData/scenarios/warp-tech-start/designs/componentDesigns.json`, `GameData/scenarios/testing/componentDesigns.json`
* `GameData/scenarios/warp-tech-start/colonies.json`, `GameData/scenarios/early-tech/colonies.json`
* `GameEngine/Engine/Blueprints/ComponentTemplatePropertyBlueprint.cs` (`FormerValues`)
* `GameEngine/Engine/Components/ComponentDesignProperty.cs` (`SetValueFromString` maps a former value)
* `GameEngine/Engine/Components/FuelTankShellMigration.cs` (new), `GameEngine/Engine/Game.cs` (calls it on load)
* `GameEngine/Api/DesignerInputs.cs` (a comment)
* `Pulsar4X.Client.Host/Designer/DesignerWidgetHelper.cs`, `Pulsar4X.Client.Host/Designer/ComponentDesignDisplay.cs`
* Tests: `FuelTankMergeTests`, `FuelTankDesignerUiTests`, `ComponentResearchCostTests`, `RefitIndustryJobTests`
* Docs: this file, `master-plan.md`, a line each in `fuel-tank-merge.md` and `playtest-fixes-20261210.md`

## Tests

`FuelTankMergeTests`:

* `ScenarioTankDesigns_AreStainlessFuelTanks_WithTheirVolume` (8 cases): the scenario JSON names `fuel-tank`; each
  design keeps its UniqueId and volume, is stainless, with the "after" numbers above.
* `OldIdDesigns_AreStainlessFuelTanks_OfTheSameSize`: old ids with and without a size give the same design as
  `fuel-tank` + stainless + that size input (radius kept as the input for holds).
* `AnExplicitLegacyShell_LoadsAsStainlessSteel_KeepingTheSize`: `legacy-fuel-hold` / `legacy-stainless-tank` in design
  JSON (new and old ids) and in replayed designer inputs load as stainless with the size kept.
* `TheModDataHasOneFuelTankTemplate_WithTheOldIdsAsFormerIds`: presets are stainless, the dropdown is exactly the three
  materials, `FormerValues`, no `Shell Areal Mass`, no "legacy" left in any formula or description.
* `TheThreeMaterials_KeepTheirNumbers`: stainless and carbon fibre at 2500 m^3 against the numbers in the merge plan.
* `ASaveFromBeforeTheRemoval_LosesTheLegacyShells_AndItsLegacyInputsLoadAsStainless`: a save whose template copy has
  the legacy options loads without them, and a replayed legacy input is stainless.
* `ScenarioStartingShips_FindTheirStainlessTanks` (warp-tech-start, early-tech): the starting ship designs load, the
  start list unlocks `fuel-tank`, and every tank on a starting ship is the scenario's `default-design-fuel-tank-*`
  design, `fuel-tank`, stainless.
* `DesignerApi_ListsEachMaterialWithItsStats`: three options; the hold preset is an 8 m stainless tank.

`FuelTankDesignerUiTests`: three labels; `ALockedShell_IsListedOnlyForTheDesignThatUsesIt_...` replaces the legacy-shell
test (carbon fibre kept for the design that uses it, fallback to the default). `ComponentResearchCostTests`: the two
legacy cases removed. `RefitIndustryJobTests`: the "fuel" hold scene picked the first fuel-storage part, the 1,000,000
m^3 fuel farm, now 24,000 t, whose refit no longer fit the test's 60 days. It now takes the smallest tank.

## Questions for Jon

1. You said "the legacy fuel tank" (singular), but there were two legacy options: the old Fuel Storage hold
   (`legacy-fuel-hold`) and the old flat 4 mm stainless tank (`legacy-stainless-tank`). Default: both removed. Confirm?
2. The starting tanks are much heavier on the pressure shell (table above: the 3000 m^3 tank 32 t to 72 t, ships
   +20 % to +103 %, the fuel farm 1.5 kt to 24 kt). Four warp-tech-start hulls no longer fit the 85 t starting slip.
   Do you want the starting ship designs (tank sizes, Δv), the starting slip, or the stainless shell (pressure,
   strength, safety factor) adjusted? Default: nothing changed, the two tests above left failing for you to decide.
3. `EnergyPricing.ReferenceHauler.DryMass_kg` (51,813 kg) was the starting Miner. Update it to 68,931 kg (which moves
   depot delivery prices), or keep the old reference? Default: kept.
4. Start lists: changed to name `fuel-tank` (one entry per list). The old ids still resolve. Default: changed.
5. Designs already made in an existing save keep their old stored numbers (and built ships their mass) until they
   are edited and saved again; only the template copy is patched on load. Should a load step also rebuild those designs
   (and existing ships' mass) as stainless tanks? Default: no; it would change ships in flight.
6. Should `FormerIds` (old ids `fuel-cargo-hold`, `stainless-steel-fuel-tank`) and the new `FormerValues` (the legacy
   shell ids) stay forever? They cost nothing at run time. Default: keep, so old mods, design JSON and saves load.
7. The fuel farm (1,000,000 m^3) is a 62 m sphere with a 62 mm wall. Should installations (planet fuel farms) keep the
   same shell rule, or get a ground-tank rule later? Default: same rule.
