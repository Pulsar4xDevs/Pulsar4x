# Mod data roles and id migration (mod data coupling, phase 2)

Status: built 14 Dec 2026 (Ada) on `mod-data-cleanup`, focused tests pass. This is phase 2 of [mod-data-coupling.md](mod-data-coupling.md): steps 4, 5 and 8 (gas part), plus the template cost-key load check. Steps 9 and 10 are not built. See "Not built" and "Open questions".

## Step 4: NPC kit roles

**Problem.** `FactionSpawner` sized and placed NPC companies from words in design ids: `"mine"` (but not `"admin"`), `"refinery"`, `"factory"`, `"farm"`, `"farm-small"`, `"city-hall"`, `"logistics-office"`. It also compared the kit `Category` with the free-text words `"mining"`, `"manufacturing"` and `"farm"`.

**Design.** The kit lists design ids. The design names a template, and the template already says what the installation does:

| Role | Read from the template |
|---|---|
| Mine | a property with `AttributeType` `MineResourcesAtbDB` |
| Refinery, factory, farm | an `IndustryAtb` property whose `DataDict` lists `refining`, `manufacturing` or `agriculture` (by role, see step 5) |
| Colony office (one per company, not scaled) | `AdminSpaceAtb` (city hall) or `LogiBaseAtb` (logistics office) |

`FactionSpawner.RoleOf(game, designId)` returns these as flags. It reads the template blueprint, so it does not need the sponsor to hold the design. Farm output is the sponsor's design `IndustryAtb` agriculture points when the sponsor holds the design; otherwise it is the old nominal 2,000 a day. The `FarmSmallPointsPerDay` constant is gone, because the design gives the number.

The kit `Category` stays an explicit tag in data, because it is a choice and not something derived. It is a fixed list (`NpcCompanyKitBlueprint.Mining`, `Refining`, `Farm`, `Manufacturing`, `Categories`). `ModDataReferences.FindMissing` names a kit whose category is not on the list. This answers coupling question (g)6 with "fixed list", for now.

**Behaviour change (bug fix).** Every shipped kit has `default-design-fuel-farm-5000k`. The old `id.Contains("farm")` counted it as a 2,000-a-day food farm. The farm kit's estimate falls from 7,000 to 5,000 a day, so a food company is chartered at a larger scale for the same unmet demand. No other kit is affected: mining kits size from the mine first, and refining and manufacturing size from their industry points.

## Step 5: engine roles in data

**Problem.** The engine names cargo goods (food, water, the three population goods, electricity, launch fuels, spice), cargo types and industry types by id. A mod that renames one fails the phase-1 load check. That is loud, but it means the ids cannot be renamed at all.

**Design.**

- Minerals, processed materials, cargo types and industry types take an optional `"Roles": [...]` list. A role is named by its `CoreIds` value, for example `"food"` or `"ship-assembly"`.
- `CoreRoles.Id(data | game | entity, kind, role)` returns the entry tagged with the role. With no tagged entry it returns the role name itself, which is the basemod id. Basemod, data without tags, and saves made before roles (their stored mod data has no `Roles`) therefore read exactly as before. An id that is not a role comes back unchanged.
- Basemod tags each role entry with its own id (19 entries), so a modder can see what to move.
- Load checks:
  - `FindMissingCoreIds` accepts a role-tagged entry in place of the id.
  - `FindMissing` names a role that two entries of one kind claim, using `CoreRoles.FindDuplicates`. When two claim it, the lowest id wins at run time.
- No cache. A lookup walks the goods of one kind (about 50 in basemod). It runs a handful of times per colony per day and per snapshot.

**Resolved by role now** (code that has a game or entity at hand):

- `ColonyNeeds`:
  - `Good(colony, role)` and `Agriculture(colony)`.
  - `Cargo()` resolves any id, so `Stock`, `DaysOfStock` and the daily draws take the role name.
  - `HoldUnits`, `FarmDays`, `LocalWaterCap` and `FoodCap` compare real ids against the resolved ones.
  - `WantPer1000`, `GoodsMet` and `GoodsPerDay` stay keyed by role name.
- The food and water checks in `StockRules`, `RunIndustryPlan`, `ManageWarehousePlan`, `RunMarketPlan` and `Sifting`.
- `FactionSpawner`: refining, manufacturing and agriculture, both for recipe sizing and for kit roles. Also food.
- `GameProjector`: the refinery line kind.
- `MineAsteroidsPlan`: general storage.

**Not resolved yet, on purpose.** These still use the `CoreIds` value. Each needs more than a lookup:

- **Ship assembly.** It is stamped on every `ShipDesign.IndustryTypeID`, which is saved. `IndustryTools.IsShipyardLine` has no game at hand. Switching the shipyard checks only half way would make them disagree. The design must resolve the role when it is created, and a save needs a migration.
- **Ordnance construction and ordnance storage** (`OrdnanceDesign`), **passenger storage** (`TeamObject`, `SpeciesCargo`) and **electricity** (`ColonyPowerDB`, `JumpDriveAbilityDB`, `EnergySolarGenerationAtb` defaults). Each is stamped on saved objects.
- **Launch fuels.** `LaunchComplexAtb.AllowedLaunchFuels` is a static list read without a game. It needs a multi-valued `launch-fuel` role.
- **Fuel storage.** The checks in `LaunchComplexProcessor`, `ShipRefitJob` and `ShipDesignLayout`, and in the client and host, which have no mod data, only Api views.
- **Spice, and the Ceres start** (`methalox`, `iron`, `water`).

A mod that renames one of these still fails loudly at load (phase 1). It does not run silently wrong.

## Template cost keys

The phase-1 report said three ordnance templates still named the Aurora resources `gallicite`, `duranium` and `mercassium`. Commit `c0fba56b9` (12 Dec, material physics profiles) had already replaced them with `copper`, `stainless-steel` and `aluminium`. No data change was needed.

`FindMissing` now checks every template `ResourceCost` key and every processed-material `ResourceCosts` key. Each must be a mineral, a material or a component design. The designer used to drop an unknown template cost with only a trace warning. Every shipped scenario passes.

## Step 8: save-compatible id renames (gas part)

**Built for gases.** These ids were fixed in `atmosphereGases.json`:

- `hyrdogen-chloride` → `hydrogen-chloride`
- `hyrdogen-fluoride` → `hydrogen-fluoride`
- `hyrdogen-deuteride` → `hydrogen-deuteride`
- `kyrpton` → `krypton`

Each was renamed in place, so the load order is unchanged. `SystemBodyFactory.SelectGases` walks that order, so new-game generation is the same.

`GasIdMigration.Renamed` is the alias table, in the same shape as `TechIdMigration`:

- After a save loads, `AfterLoad` rewrites:
  - the save's stored mod data,
  - `Game.AtmosphericGases` (rebuilt in the same order, so an old save keeps generating the systems it would have),
  - every `AtmosphereDB.Composition` (amounts under both ids are added together).
- The mod loader reads a `Gas` entry with an old id as the new one. A third-party mod that edits `kyrpton` therefore edits krypton rather than adding a second copy.
- Systems name gases by chemical symbol, so no system or scenario file is affected.

**The duplicate `hydrogen-sulphide` (done, Jon's yes):**

- Its second entry was iodine (`I2`), merged over the real hydrogen sulphide at load. Iodine now has its own id, `iodine`. This changes the atmospheres of systems generated in a new game.
- Iodine is rare (`Weight` 0.01) and only a trace gas of hot bodies. Two optional `GasBlueprint` fields, used only by system generation (`SystemBodyFactory.SelectGases`), do this in data:
  - `MinTemperature` (°C): the gas only goes on a body whose base temperature is at least this. Iodine's is 184, its boiling point. Base temperature is what the existing boil-off check uses; the surface temperature is only worked out after the gases are chosen.
  - `TraceOnly`: the gas is never the primary or secondary gas, only one of the trace gases picked after them.
- An old save stores iodine's name, symbol, toxicity and temperatures under `hydrogen-sulphide`. `GasIdMigration.AfterLoad` puts hydrogen sulphide's back (only when the stored symbol is `I2`). The save has no `iodine`, and its atmospheres are left as they are, so `hydrogen-sulphide` in them now means H2S.
- The mod loader now fails a mod (or scenario or system folder) that defines one id twice within one type, naming the type, id and both files. Removing an id and defining it again, editing another mod's entry, and `CollectionOperation` edits are still allowed. All basemod, scenario and system data passes; no other duplicate was found.

**Not built:**

- **`aluminum` vs `aluminium`.** This is the particle material id that minerals and materials link to (`PartMatUniqueID`). It is the American spelling, not a typo, and renaming it needs a part-material alias. Left alone.
- **General renames for minerals, materials, cargo types, industry types and designs.** A save keys cargo stores, market books, stock rules, price history, industry jobs, recipes and design costs by these ids. An alias table would have to rekey all of them, and that is too wide to do safely without the full suite. Step 5 roles already let a mod rename the engine's own goods and types for new games. Renaming basemod ids under existing saves waits for Jon's answer to (g)4.

## Steps 9 and 10: not built

- **Step 9, tests through the registry.** About 4,100 test lines use basemod ids. Changing them is mechanical, but it can only be checked by running the full suite, which this session was not allowed to do. Each test also needs a call on whether it is a fixture (move to `CoreIds`) or a data-shape check (keep the literal; question (g)8). The new tests from both phases use `CoreIds` where they mean a role.
- **Step 10, the Thrumbrood organ map into data.** The plan says to do this only when Thrumbrood work next reaches that area, not on its own. Unchanged.

## Tests

- `NpcKitRoleTests` (13): the role of each kit installation comes from its template, renamed designs keep their role, the fuel farm grows no food, and an unknown kit category is named at load.
- `CoreRolesTests` (5): basemod tags every role on its own id, untagged data plays the role by id, a renamed and tagged food passes the load check, a role claimed twice is named, and a colony's food follows the tag.
- `ModDataReferencesTests.FindMissing_NamesATemplateCostOrRecipeInputThatIsNoGood`, plus the shipped-scenario cases, which now also cover costs, kit categories and duplicate roles.
- `GasIdMigrationTests` (5): basemod uses the corrected ids, an old save round-trips to the new ids with the gas order unchanged, and a mod that edits an old id edits the renamed gas, hydrogen sulphide is H2S and iodine its own hot trace gas, and an old save whose hydrogen sulphide was iodine loads with H2S.
- `AtmosphereGenerationTests`: with iodine made common, it is only ever a trace gas of bodies at or above its `MinTemperature`.
- `ModLoaderTests`: a mod defining one gas id twice fails to load naming both files; editing basemod's gas and removing then redefining it still load.
- `MiningHelperCrustMiningTests`: only the `EstimateKitOutputPerDay` signature changed (it now takes the game).

## Open questions (for Jon)

1. Step 4: food companies are now chartered larger, because the fuel farm no longer counts as a food farm. Keep this, or retune `MaxKitScale` and the farm kit?
2. Step 5: should ship assembly, ordnance, fuel and passenger storage, electricity and the launch fuels also move to roles? That needs the design and datablob defaults resolved at creation, plus a save migration for the stamped ids.
3. ~~Step 8: may the duplicate `hydrogen-sulphide` be split into hydrogen sulphide and a new `iodine` gas?~~ Yes; done (see step 8 above).
4. Step 8: are general id renames under old saves (minerals, materials, types, designs) wanted before 1.0? This is (g)4 of the audit.
5. Step 9: may fixture-style tests move to `CoreIds` while data-shape tests keep their literals ((g)8)? If yes, the move should be done in a session that may run the full suite.
