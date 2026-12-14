# Mod data coupling audit

Status: audit 9 Dec 2026 (Ada). Phase 1 built 14 Dec 2026 on `mod-data-cleanup`, tests pass: steps 1, 2, 3, 6 and 7 of (f). Phase 2 built the same day: step 4, step 5 (part), step 8 (gas ids) and the cost-key check, design in [mod-data-roles.md](mod-data-roles.md). Steps 9 and 10 are not built. See "As built" at the end. Line numbers in (b) to (f) are from the audit and have moved.

Jon's question: "how much of the modfiles are bleeding into the engine/ui. eg how much will break if we completely rewrote names, etc. everything from the modfiles."

Short answer: outside the tests the coupling is **small and mostly concentrated in a few files**. There are 212 literal couplings in engine, client, host and api code:

- 16 crash or load failure.
- 104 silently wrong behaviour.
- 82 display only.
- 10 save-migration tables.

The tests are the heavy part, at about 4,100 matching lines. A full id rewrite of basemod would compile and mostly start. Then:

- One new-game crash (`default-system-gen-settings`) and one ship-designer crash (`plastic-armor`) would appear.
- About 100 engine rules would quietly stop working: colony needs, NPC company setup, launch fuels, energy techs, survey and mining techs, the shipyard and refinery line kinds, and the Earth crust grant.
- Roughly two thirds of the test suite would go red.

A rewrite of display names alone would break almost nothing outside the tests: one Earth lookup, plus the upgrade-arrow colours in the component designer if template property names change.

---

## (a) Method

**Extracting the ids.** I listed every `UniqueID`/`UniqueId`/`Id`/`TemplateId` value in `Pulsar4X/GameData` with ripgrep (2,177 id fields across 54 files). For basemod `TemplateFiles` I used the exact list of all 258 template ids. That list covers 85 techs, 1 bureaucracy tech, 10 tech categories, 17 minerals, 17 materials, 41 gases, 6 particle materials, 5 damage-resistance rows, 6 cargo types, 7 industry types, 28 installations, 11 energy, 6 engine, 5 electronics, 8 storage, 4 ordnance, 4 armour, 2 weapon templates, and `default-system-gen-settings`. Scenarios hold about 1,100 ids (designs, colonies, kits, factions, species) and systems about 600 (mostly asteroid bodies). I matched those through their prefixes (`default-design-`, `colony-`, `faction-`, `npc-kit-`, `npc-company-`, `species-`, `system-`) and the main body and system names (Sol, Earth, Luna, Mars, Ceres, Jupiter, Alpha Centauri, Canopus and others). I did not search each of the 433 main-belt asteroid names one by one.

**Matching code.** For each category I ran a ripgrep alternation of the exact ids, each wrapped in double quotes (`"(iron|water|…)"`), over all `*.cs` in the audited projects. This finds string constants, `switch` cases, dictionary keys and indexers, `==` and `string.Equals` comparisons, collection initialisers and attribute arguments. I also searched for:

- `.Contains(` / `.StartsWith(` / `.EndsWith(` with a lowercase-hyphen literal (substring matching on ids).
- `Name ==` / `Name.Equals` / `WithName(…, "…")` / `GetXByName` (display-name lookups).
- `Formulas[...]` / `Formulas.TryGetValue("…")` / `ComponentDesignProperties["…"]` (formula and property keys).
- Every template property display name used as a literal (`"Tank Volume"`, `"Power Draw"` and so on).
- `ComponentType` and kit `Category` comparisons.
- The `tech-` prefix on its own, to catch tech ids not in the list.

I read every hit outside `Pulsar4X.Tests` by hand and classified it. Test hits are counted only.

**Excluded** (read, then dropped):

- Doc comments that mention an id as an example: `ChainedExpression.cs:574`, `ComponentDesignProperty.cs:281`, `MineRates.cs:12`, `Snapshots.cs:1034`, `ColonyBlueprint.cs:13,19`, `FactionBlueprint.cs:19`, `GalaxyGraph.cs:67,71`, `InfrastructureCapacityAtb.cs:8`, `LaunchComplexAtb.cs:37`, `DesignerInputs.cs:132`.
- Player message text that happens to contain "food" or "water": `ColonyNeeds.cs:312`.
- File paths: SolBodies `Program.cs`.
- Dev-tool window keys that look like ids: `"tech-tree-visualiser"`, `"ship-design"`.
- `ImGui` ids and UI header labels: "Naval Academy", "Mining", "Power".
- Code-owned `AtbName()` labels such as "Jump Drive" and "Launch Complex". These do not read mod data; they only duplicate a name.
- Generic words in comments.
- The projects outside the audit scope: Benchmarks, Playthrough, SolBodies.

**Not caught by this method:**

- Ids built at run time. I found two, `"npc-company-" + cargoId` at `FactionSpawner.cs:330` and `"tech-" + design id` at `ComponentDesigner.cs:143`. There may be more.
- Ids reached only through formula strings inside the JSON itself, which is data-to-data coupling, covered in (d).
- Display names of scenario bodies other than the main planets.

**Confidence.**

- Engine, client, host and api basemod-template ids: **high**. The search used an exact list and I read every hit.
- Scenario and system ids: **medium**. The search was prefix-based.
- Display names: **medium-low**. The search was pattern-based.
- Test counts: these are counts of *matching lines* per category. One line can match two categories, so the test total is an upper bound, roughly 10% high.

---

## (b) Counts

### By category and layer (non-test code; hand-checked)

| Category | Engine | Client | Host | Api | Total |
|---|---:|---:|---:|---:|---:|
| Tech ids | 20 | 0 | 0 | 0 | 20 |
| Tech category ids | 2 | 0 | 0 | 0 | 2 |
| Mineral ids | 4 | 0 | 0 | 0 | 4 |
| Material ids | 15 | 0 | 0 | 0 | 15 |
| Component / installation template ids (incl. armour, substring matches) | 25 | 0 | 1 | 0 | 26 |
| Design ids (component / ship designs) | 0 | 0 | 0 | 0 | 0 |
| Installation display names | 0 | 0 | 0 | 0 | 0 |
| Cargo / industry type ids | 20 | 1 | 1 | 0 | 22 |
| NPC kit categories (`mining`, `manufacturing`, `farm`) | 6 | 0 | 0 | 0 | 6 |
| Gases and system-gen settings id | 5 | 2 | 0 | 0 | 7 |
| Scenario / colony / system / body ids | 3 | 0 | 1 | 0 | 4 |
| Display names (body name, template property names) | 1 | 0 | 70 | 0 | 71 |
| Formula / template schema keys (`Mass`, `Description`, `ExhaustVelocity`, `FuelType` …) | 18 | 0 | 6 | 0 | 24 |
| `ComponentType` string | 0 | 0 | 1 | 0 | 1 |
| Save-migration tables (old → new ids) | 10 | 0 | 0 | 0 | 10 |
| **Total** | **129** | **3** | **80** | **0** | **212** |

Scenario ids (`early-tech`, `warp-tech-start`, `testing`) and scenario namespaces appear **nowhere** outside the tests. The client chooses scenarios from the manifests.

### Tests (`Pulsar4X.Tests`, matching lines, upper bound)

| Category | Lines | Files |
|---|---:|---:|
| Tech ids (incl. categories) | ~321 | 45 |
| Mineral ids | 1,070 | 93 |
| Material ids | 706 | 109 |
| Component / installation template ids | 389 | 70 |
| Cargo / industry type ids | 239 | 62 |
| Design / colony / faction / kit / species ids | 578 | 92 |
| System / body / scenario names and ids | ~300 | ~95 |
| Scenario / mod namespaces (`"Pulsar4x.…"`) | 157 | 105 |
| Property names via `ComponentDesignProperties[...]` / `DisplayProperties[...]` | ~60 | 18 |
| Display-name assertions (`Name, Is.EqualTo("…")` etc.; includes non-mod names) | ≤392 | 159 |
| **Total** | **~4,100** | — |

By layer overall: engine 129, client 3, host 80, api 0, tests ~4,100.

### Worst offender files (non-test)

| File | Lines | Count | What |
|---|---|---:|---|
| `Pulsar4X.Client.Host/Designer/ComponentUpgradeHelper.cs` | 219–295 | 70 | `LowerIsBetter` / `HigherIsBetter` sets of template property display names ("Power Draw", "Tank Volume", "Exhaust Velocity" …) |
| `GameEngine/Factions/FactionSpawner.cs` | 69, 330, 655, 664, 667, 707, 789, 891, 892, 899, 901, 903, 909, 933–934, 975, 977, 1001–1002 | 19 | kit categories `"mining"`/`"manufacturing"`/`"farm"`; installation id substrings `"refinery"`, `"factory"`, `"mine"`, `"admin"`, `"farm"`, `"farm-small"`, `"city-hall"`, `"logistics-office"`; industry ids `"refining"`/`"manufacturing"`/`"agriculture"`; `npc-company-settings` |
| `GameEngine/Engine/Components/ComponentDesigner.cs` | 33–61, 143, 146 | 17 | `Formulas["Mass"/"Volume"/"CrewReq"/"HTK"/"ResearchCost"/"BuildPointCost"/"CreditCost"/"Description"/"EnergyCost"]`, `"tech-category-designs"` |
| `GameEngine/Thrumbrood/ThrumbroodSettings.cs` + `ThrumbroodOrgans.cs` | Settings 26, 86–89, 91, 114; Organs 68, 76, 78, 80, 81 | 13 | organ → template map (`solarArray`, `ion-engine`, `battery-bank`, `passive-sensor`), `plastic-armor`, `xenon-propellant`, `electricity`, `general-storage` |
| `GameEngine/Energy/EnergyTech.cs` | 15–22 | 8 | energy tech ids (constants with fallback) |
| `GameEngine/Colonies/ColonyNeeds.cs` | 78–80, 96–98 | 7 | `food`, `water`, `agriculture`, `consumer-goods`, `medical-supplies`, `luxury-goods` |
| `GameEngine/Factions/NpcCatalogDesigns.cs` + `Tech/ResearchProcessor.cs` | 66–71; 128 | 7 | survey station / mine / surveyor template ids |
| `GameEngine/Tech/TechIdMigration.cs` | 18–20, 29–30 | 5 | migration table (intentional) |
| `GameEngine/Ships/LaunchComplexAtb.cs` + `LaunchComplexProcessor.cs` | 16, 19; 233, 255 | 4 | `rp-1`/`methalox`/`hydrolox`, `fuel-storage`, `ship-assembly` |
| `GameEngine/Factions/CeresStart.cs` | 20–22, 53 | 4 | `methalox`, `iron`, `water`, `colony-ceres-depot` |
| `GameEngine/Galaxy/StarSystemFactory.cs` | 144–146 | 3 | `AtmosphericGas["nitrogen"/"oxygen"/"water-vapour"]` (test system) |
| `GameEngine/Api/GameProjector.cs` | 2217, 2362, 3180 | 3 | `"refining"`, `"ship-assembly"`, `Formulas["Description"]` |
| `GameEngine/Industry/ShipRefitJob.cs`, `MineAsteroidsPlan.cs`, `Ships/ShipDesign.cs`, `Weapons/OrdnanceDesign.cs` | 82, 113; 447, 455; 128, 132; 58, 92 | 8 | `fuel-storage`, `ship-assembly`, `general-storage`, `ordnance-construction`, `ordnance-storage` |
| `GameEngine/Engine/Game.cs` | 238 | 1 | `SystemGenSettings["default-system-gen-settings"]` |
| `GameEngine/GeoSurveys/GeoSurveyLevels.cs` | 26–28, 536 | 4 | survey tech ids; `"Earth"` by **display name** |
| `Pulsar4X.Client.Host/Designer/ShipDesignWindow.cs` | 239 | 1 | `factionData.Armor["plastic-armor"]` (the code even says `//TODO: bleed over from mod data`) |
| `Pulsar4X.Client/Interface/Displays.cs`, `Windows/SystemWindow.cs`, `Windows/FleetWindow.cs` | 128; 290; 2506 | 3 | `"oxygen"`, `"fuel-storage"` |

Worst test files: `MarketHistoryTests.cs` (76 mineral lines), `MineRateDictTests.cs` (73), `MarketSeatStockRulesTests.cs` (54), `ColonyMarketOrderTests.cs` (62), `NpcTradeFixesTests.cs` (88), `EnergyGenFuelTests.cs` (51), `TechTreeFoundationTests.cs` (~80 tech lines), `EarlyTechStartTests.cs` (~90), `BootstrapColonyTests.cs` (~60), `MultiFactionEarthPhase4Tests.cs` (50).

---

## (c) Severity

| Severity | Count | Where | Why |
|---|---:|---|---|
| **Crash / load failure** | 16 | `Game.cs:238`; `ShipDesignWindow.cs:239`; `ComponentDesigner.cs:41, 43–49, 60`; `ComponentsWindow.cs:441`; `ChainedExpression.cs:557`; `StarSystemFactory.cs:144–146` (test system only) | Hard dictionary indexers (`[...]`) on mod-keyed dictionaries throw `KeyNotFoundException`. `Game.cs:238` runs for every new game. `ShipDesignWindow.cs:239` runs when the ship designer opens. The `ComponentDesigner` lines are schema keys: a template without `Mass`/`Volume`/`CrewReq`/`HTK`/`ResearchCost`/`BuildPointCost`/`CreditCost`/`Description` throws. They are template *fields*, not ids, so they only break if the key names change. |
| **Silent wrong behaviour** | 104 | Engine rest: tech constants, colony needs, kit categories and substrings, industry and cargo types, launch fuels, survey and mining techs, Thrumbrood organ map, Ceres start, `"Earth"` lookup, `"oxygen"` breathability (`ColonyPowerProcessor.cs:980`), and others | The engine looks things up with `TryGetValue` / `GetAny(...)` null-tolerant / `Contains` / fallback values. `EnergyTech.Value(..., fallback)` (`EnergyTech.cs:28–38`) is typical: a renamed tech silently counts as level 0. Nothing logs, so these are the most dangerous group. |
| **Display only** | 82 | Host: `ComponentUpgradeHelper.cs:219–295`, `ComponentDesignDisplay.cs:1199–1202`, `ComponentsWindow.cs:450`, `DesignerWidgetHelper.cs:131`, `EngineSmGalaxySource.cs:70`, `DamageViewerWindow.cs:192`; client: `Displays.cs:128`, `SystemWindow.cs:290`, `FleetWindow.cs:2506`; engine: `GameProjector.cs:3180` | Wrong colours, arrows or labels, or a missing fuel bar or breathable tag. Dev tools lose their default home system or weapon filter. |
| **Migration tables** | 10 | `TechIdMigration.cs:18–30`, `BlocProductionMigration.cs:22–23`, `JumpDriveMigration.cs:19–20, 74` | These name old ids on purpose, so old saves load. They do not break on a rename, but each rename needs a new row. |
| **Tests only** | ~4,100 lines | `Pulsar4X.Tests` | Tests load basemod and the scenarios and assert ids, names and formula values. A rename fails the test and does not affect the game. |

---

## (d) What breaks on a rewrite

### Rewrite of every id and name in the mod files

1. **New game fails** at `Game.cs:238` if `default-system-gen-settings` is renamed.
2. **The ship designer crashes on open** at `ShipDesignWindow.cs:239` if `plastic-armor` is renamed.
3. **About 104 engine rules go quiet, with no error.** For example:
   - Colonies stop needing or growing on food and water (`ColonyNeeds.cs:78–98`).
   - NPC companies get no kit or wrong output estimates (`FactionSpawner.cs:655–1002`).
   - Energy, crew, mining, survey and academy techs stop applying, because they fall back to level-0 values (`EnergyTech.cs`, `CrewTech.cs`, `MiningHelper.cs`, `GeoSurveyLevels.cs`, `NavalAcademyCourse.cs`).
   - Launch complexes reject every fuel (`LaunchComplexAtb.cs:19`).
   - Shipyards and refits stop being found (`"ship-assembly"` in `ShipRefitJob.cs:113`, `LaunchComplexProcessor.cs:255`, `GameProjector.cs:2362`).
   - Ordnance and ship designs get an industry type that does not exist (`OrdnanceDesign.cs:58`, `ShipDesign.cs:132`).
   - Spice harvesting is not recognised (`Spice.cs:16–18`).
   - The Ceres depot start breaks (`CeresStart.cs`).
   - Thrumbrood creatures lose their organs (`ThrumbroodSettings.cs:86–91`).
   - Earth's crust is no longer pre-known if Earth is renamed (`GeoSurveyLevels.cs:536`).
   - NPCs and the player stop receiving catalog designs for surveyors and layer mines (`NpcCatalogDesigns.cs:66–71`, `ResearchProcessor.cs:128`).
4. **Display losses** in the designer and fleet windows, as in (c).
5. **The test suite** goes largely red (~4,100 lines).
6. **Inside the data itself**, every cross-reference has to be rewritten in the same pass:
   - 81 formula lines use `TechData('tech-…')`/`TechLevel(...)` in TemplateFiles.
   - Tech `Unlocks` lists.
   - `CargoTypeID` on 17 minerals and 17 materials.
   - `IndustryTypeID` on templates and materials.
   - Design `TemplateId`s, ship `Components` and `Armor.Id`.
   - Colony and faction design lists.
   - Kit installation lists.
   - Scenario `StartingItems`/`StartingResearchable`.

   `ModDataReferences.FindMissing` (`ModDataReferences.cs:16–89`) fails loudly only for colony and faction design lists, a start design's `TemplateId`, ship-design components and armour. A missed tech unlock, formula id, cargo type or kit installation id gives a bare exception or silence later (for example `ChainedExpression.cs:513, 521` hard-index `Techs[techID]`).

### (1) Display names only (every `Name` changed, ids kept)

- Engine: **1 coupling**, `GeoSurveyLevels.cs:536` finds Earth by its `NameDB` name. Silent: the Earth crust L2 grant is skipped. `MineRates`/`MineRateDict` also accept a mineral display name as a fallback (`ChainedExpression.cs:574`), but the shipped data passes ids. `CargoDefinitionsLibrary.GetMineralByName/GetMaterialByName/GetOtherByName` (`CargoDefinitionsLibrary.cs:141–161`) would throw on a miss, but nothing calls them.
- Host: **the 70 template property names** in `ComponentUpgradeHelper.cs`. Upgrade deltas lose their better or worse colour. Template property `Name`s also act as formula variables in the data (`[Tank Volume]`), so renaming one also means updating the formulas in the same file.
- Client: nothing. The client shows names from the snapshots.
- Tests: up to ~390 name assertions, for example `TechTreeFoundationTests.cs:67–72` ("Chemical Rocketry"), `NuclearTechTreeTests.cs:52`, `PlaythroughScriptTests.cs:156`, plus ~60 property-name lookups.
- Saves: names are stored inside the save, so old saves keep old names. No error.

### (2) Ids only (every id changed, names kept)

Everything in the first list except the Earth lookup and the property-name colours: the 16 crashes, the 104 silent rules, 12 display-only id checks, and nearly all of the ~4,100 test lines. The data cross-references in item 6 above must move with the ids.

### Save-game compatibility

- **Saves store mod ids, heavily.** `Game.StartingGameData` is a `[JsonProperty]` (`Game.cs:97–98`), so every save embeds the whole `ModDataStore` as it was when saved. Each faction's `FactionDataStore` (tech tree keyed by id, with unlock lists, cargo library, templates, designs) is saved too, as is every cargo store keyed by cargo id, every design's template id, and every lab queue of tech ids.
- **An old save stays self-consistent after a rename**, because it carries its own copy of the data. But the *code* constants now name the new ids, so every silent rule above misses in the old save, and the save keeps the old behaviour gaps.
- On load, `TechUnlockRecheck.AfterLoad` (`TechUnlockRecheck.cs:45, 135–156`) merges the current mod techs into a save. With renamed ids it would add the new id **alongside** the old one, leaving two copies of the tech in a faction's tree, unless a `TechIdMigration.Renamed` row exists.
- Existing rename paths cover only techs (`TechIdMigration`), component templates (`FormerIds`, used once at `installations.json:942`), the jump drive and bloc production. Minerals, materials, cargo types, industry types, designs and colonies have no rename path.

---

## (e) Indirection that already works

- **Constants classes** keep most engine literals in one place per feature. This is the pattern to extend:
  - `EnergyTech.cs:15–22`, `CrewTech.cs:15, 25`, `MiningHelper.cs:16–18`.
  - `GeoSurveyLevels.cs:26–28` (plus `SurveyTechId(layer)`), `NavalAcademyCourse.cs:19–21`, `Spice.cs:16–18`.
  - `ColonyNeeds.cs:78–98`, `IndustryTools.cs:20` (`ShipAssemblyIndustryType`), `SpeciesCargo.cs:18`, `EmbodiedEnergy.cs:34`.
  - `CeresStart.cs:20–53`, `LaunchComplexAtb.cs:16–19`, `FactionSpawner.SettingsId` (`FactionSpawner.cs:69`), `JumpDriveMigration.TemplateId` (`JumpDriveMigration.cs:19`).

  The tech constants are referenced on about 20 lines in 9 files, and the colony, cargo, Ceres, launch-fuel and Spice constants on about 67 lines (both counts include a few lines in the defining files).
- **Behaviour from data, not ids.** The `AttributeType` on 122 template properties names the C# `Atb` class (`ComponentDesignProperty.cs:117`), so the engine finds mines, refineries, labs and engines by attribute rather than by id. `IndustryTypeID` / `CargoTypeID` fields on templates and materials. The template property `GuiHint` (`Enums.cs:145`) drives the designer widgets. `ComponentMountFlags` sort the warehouse sectors (`WarehouseSectors.cs:42–54`).
- **The formula language** is the contract between data and engine (`ChainedExpression.cs:336–593`: `TechData`, `PropertyValue`, `MineRateDict`, `ExhaustVelocityLookup`, `ChemicalEnergyLookup` …). Data can rename its own ids freely as long as it also updates its formulas.
- **Fail-loud load checks.** `ModDataReferences.FindMissing` → `ModLoadException` (`Game.cs:206–208`, `ModLoadException.cs:12, 74`). `FactionFactory.FindMissingReferences` (`FactionFactory.cs:216`). Missing mod and system manifests (`ModLoader.cs:514, 534`). Unknown scenario (`GameSetup.cs:179, 190`). Missing template (`ComponentDesignFromJson.cs:24`).
- **Rename and migration support.** `TechIdMigration` (`TechIdMigration.cs:16–93`), `ComponentTemplateBlueprint.FormerIds` + `FindByFormerId` (`ComponentTemplateBlueprint.cs:33–40`, used by `ComponentDesignFromJson.cs:22`, `ModDataReferences.cs:47`, `FactionDataStore.cs:175`), `TechUnlockRecheck`.
- **Client.** The tech tree is built from data, with a warning for missing ids (`Pulsar4X.Client/Interface/TechTree/TechTreeGraph.cs:107`, tested at `TechTreeGraphTests.cs:100–107`). Scenario selection uses manifests, with no scenario-id literals. Names come through the API snapshots. Only 3 client lines touch mod ids.

---

## (f) Fix plan (proposal, priority order)

| # | Step | Size | Owner |
|---|---|---|---|
| 1 | **Fail loudly at load on missing required ids.** Make one list of the ids the engine relies on, gathered from the constants classes in (e) plus the literals in (b). Check it in `ModDataReferences.FindMissing`, so a mod without e.g. `food`, `ship-assembly`, `fuel-storage` or `tech-grid-distribution` stops with a `ModLoadException` that names every missing id, instead of running silently wrong. Extend the same check to tech `Unlocks`, scenario `StartingItems`/`StartingResearchable`, `CargoTypeID`, `IndustryTypeID`, kit installation ids, and ids inside `TechData(...)` formulas. | M | Progex |
| 2 | **Remove the 3 crash literals.** `Game.cs:238`: take the one `SystemGenSettings` entry, or one named in modInfo. `ShipDesignWindow.cs:239`: default to the first armour, or one flagged default in data. `ComponentsWindow.cs:441` / `ComponentDesigner.cs:41, 60`: `TryGetValue` on `Description`. | S | Progex (engine), Uxie (designer) |
| 3 | **One registry file for the remaining engine literals.** Move the inline literals into the existing constants classes or one `CoreIds` file: `GameProjector.cs:2217, 2362`, `ShipRefitJob.cs:82, 113`, `LaunchComplexProcessor.cs:233, 255`, `MineAsteroidsPlan.cs:447, 455`, `ShipDesign.cs:128, 132`, `OrdnanceDesign.cs:58, 92`, `TeamObject.cs:66`, `ColonyPowerDB.cs:25`, `EnergySolarGenerationAtb.cs:38`, `JumpDriveAbilityDB.cs:20`, `EnergyPricing.cs:82, 102`, `ColonyPowerProcessor.cs:980`, `GameSetup.cs:377`, `ComponentDesigner.cs:146`, the client and host fuel-storage and oxygen checks. Step 1 then checks a single list. | S–M | Progex (+ Uxie for the 3 client lines) |
| 4 | **Roles instead of id substrings in NPC setup.** Replace `id.Contains("refinery"/"factory"/"mine"/"farm"/"city-hall"/"logistics-office")` and the kit `Category` strings (`FactionSpawner.cs:655–1002`). Either derive the role from the template's attributes and `IndustryTypeID`, or add a `Roles`/`Tags` field to installations and kits. | M | Progex (engine), Tweaker (data) |
| 5 | **Data roles for cargo, industry and colony needs.** Add a role field on materials and minerals (food, water, consumer, medical, luxury, electricity, launch fuel), on industry types (ship assembly, refining, agriculture, ordnance), and on cargo types (fuel, general, ordnance, passenger). The engine then finds "the" food or shipyard type by role, not by id. | M | Progex, Tweaker |
| 6 | **Earth by id or scenario flag.** `GeoSurveyLevels.cs:536` should use a body id or a `KnownCrust` flag on the colony or system blueprint, not the `"Earth"` display name. | S | Progex, Tweaker |
| 7 | **Designer property hints in data.** Replace `ComponentUpgradeHelper.cs:219–295` with a per-property data field such as `"Better": "Lower"`, next to `GuiHint`. | M | Uxie, Tweaker |
| 8 | **General save migration.** Extend the `TechIdMigration` pattern to minerals, materials, cargo and industry types, and designs (one `Renamed` table per kind, applied after load), so an id rename keeps old saves working. | M | Progex |
| 9 | **Tests through the registry.** Tests that only *use* basemod ids as fixtures should reference the registry constants. Tests that check basemod *data shape* (tech tree layout, formula values) keep their literals, since that is their purpose. | L | Progex |
| 10 | Thrumbrood organ → template map (`ThrumbroodSettings.cs:86–91`) into data. Only when Thrumbrood work next reaches that area; not on its own. | S | Progex, Tweaker |

Data observations, no change made:

- ~~`atmosphereGases.json` declares `hydrogen-sulphide` twice (lines 477 and 493), so one silently overwrites the other.~~ Fixed: the second is `iodine`, and the loader now rejects an id defined twice in one mod ([mod-data-roles.md](mod-data-roles.md), step 8).
- Four gas ids are misspelt (`hyrdogen-chloride`, `hyrdogen-fluoride`, `hyrdogen-deuteride`, `kyrpton`).
- `particleMaterials.json` uses `aluminum` where `minerals.json` uses `aluminium`.

Rename any of these only together with step 8.

---

## (g) Questions for Jon

1. What is the goal: making **ids** renameable by modders, or only **names**? Names are already almost free. Ids need steps 1, 3, 5 and 8.
2. If a mod lacks an id the engine needs (e.g. `food`), should loading **fail** (my default for step 1) or carry on with the feature switched off?
3. For step 4 and step 5 roles: should the role be **derived** from attributes and industry types where possible, or always an explicit `Roles`/`Tags` field in the data? My default: derive where possible, explicit field only for food, water and the like.
4. Must old saves survive id renames (step 8), or may an id rename break saves before 1.0?
5. Is a per-property `"Better": "Lower"/"Higher"` field in template JSON acceptable for the designer (step 7)?
6. Should NPC kit `Category` be a fixed list (enum) or stay free text matched by the engine?
7. Should the Earth crust exemption become a scenario or colony flag (step 6), rather than being tied to a body?
8. Tests: may tests that check basemod data keep literal basemod ids (my default), with only the fixture-style tests moved to the registry?
9. `default-system-gen-settings`: one per mod, or one chosen per scenario?
10. Should the same audit be run on any other mod folder (e.g. sol-trade, if it is still used)? This audit covers only basemod, the three scenarios and the three systems.
11. ~~Should the duplicate `hydrogen-sulphide` gas id and the misspelt gas ids be fixed now (data plus a migration row), or left alone?~~ Both fixed.

---

## As built (phase 1, 14 Dec 2026)

- **Step 2.** `Game.ApplyModData` and the ship designer take the default entry by id, else the first by id (`ModDataReferences.PreferredOrFirst`). `ComponentDesigner` and `ComponentsWindow` read `Description` with `TryGetValue`. The other `ComponentDesigner` schema keys (`Mass`, `Volume`, `CrewReq`, `HTK`, `ResearchCost`, `BuildPointCost`, `CreditCost`) still hard-index; they are template fields, not ids. Test: `ModDataFallbackTests`.
- **Step 3.** `Pulsar4X.Api/CoreIds.cs` holds every mod id the engine, host and client name in code (Api, so the client sees it too). The constants classes keep their names and take their values from it. Left out on purpose and listed in its header: migration tables, the Thrumbrood organ map (step 10), `FactionSpawner` kit categories and id substrings (step 4), `MiningHelper.MineralGroups`, `ContentsMaterials`.
- **Step 1.** `GameSetup.Create` throws a `ModLoadException` naming each `CoreIds.Required` id the store lacks (`ModDataReferences.FindMissingCoreIds`). Only that path checks it, so tests that make a `Game` from a partial store are not affected. `FindMissing` (every new `Game`) also checks `CargoTypeID` (`"None"` allowed on templates) and `IndustryTypeID` on minerals, materials and templates, literal tech ids in template formulas (`TechData`/`TechLevel`), tech `Unlocks`, colony `StartingItems`/`StartingResearchable`, and NPC kit installations and cargo. Not checked: `ResourceCost` keys (checked from phase 2), tech `CostFormula`/`DataFormula`, colony `Installations`/`Cargo`, ship design `TemplateId` for designs no start names. Every shipped scenario passes. Test: `ModDataReferencesTests`.
- **Step 6.** `SystemBodyBlueprint.KnownCrust`, set on Earth in `systems/sol/earth.json`. A blueprint that leaves it unset counts only if it is `planet-earth` (`CoreIds.EarthBody`), so data without the flag still grants Earth. Bodies are matched to their blueprint by name, as the starting body is. Saves are not touched, because the grant runs at new game. Test: `GeoSurveyLevelTests.KnownCrust_FollowsTheBlueprintFlag_NotTheNameEarth`.
- **Step 7.** `"Better": "Lower"`/`"Higher"` (`BetterWhen`) on template properties. `ComponentUpgradeHelper.ClassifyStat(designer, name)` reads it and falls back to the name table. All 145 basemod `GuiTextDisplay` stats the table knows now carry it. The table stays for the fixed stats (Mass … Build energy) and for mod templates without the field. Test: `ComponentUpgradeBetterTests`.

## As built (phase 2, 14 Dec 2026)

Design, limits and open questions: [mod-data-roles.md](mod-data-roles.md).

- **Step 4.** `FactionSpawner.RoleOf` reads a kit installation's role from its design's template. A `MineResourcesAtbDB` makes it a mine. An `IndustryAtb` makes it a refinery, factory or farm, going by its `DataDict` industry types. An `AdminSpaceAtb` or `LogiBaseAtb` makes it an office, which does not scale. No id substrings are left. Farm points come from the sponsor's design. The fuel farm no longer counts as a food farm, which is a bug fix: food companies are now chartered larger. Kit `Category` is a fixed list on `NpcCompanyKitBlueprint`, checked at load. Test: `NpcKitRoleTests`.
- **Step 5.** Minerals, materials, cargo types and industry types take an optional `Roles` list. `CoreRoles.Id` returns the tagged entry, else the role's own id, so basemod and old saves are unchanged. Basemod tags its 19 role entries. Resolved by role: colony needs and agriculture (`ColonyNeeds` and the food and water checks in logistics and sifting), `FactionSpawner` industry types, the `GameProjector` refinery line kind, and `MineAsteroidsPlan` general storage. Not yet resolved: ship assembly, ordnance, fuel and passenger storage, electricity, launch fuels and spice. Those are stamped on saved objects or checked without a game, and still fail loudly at load if renamed. `FindMissingCoreIds` accepts a tagged entry, and `FindMissing` names a role claimed twice. Test: `CoreRolesTests`.
- **Cost keys.** `gallicite`, `duranium` and `mercassium` had already been replaced in `c0fba56b9`. `FindMissing` now checks template `ResourceCost` and recipe `ResourceCosts` keys. Test: `ModDataReferencesTests`.
- **Step 8 (gases).** The `hyrdogen-*` and `kyrpton` ids are fixed in place, so the generation order is unchanged. `GasIdMigration.Renamed` rewrites an old save (stored data, `Game.AtmosphericGases`, every `AtmosphereDB.Composition`), and the mod loader reads an old gas id as the new one. The duplicate `hydrogen-sulphide` is split: the second entry is now `iodine`, a rare trace gas of hot bodies only (`MinTemperature`, `TraceOnly`), an old save's stored entry is repaired to H2S, and the loader rejects an id defined twice in one mod. Not done: `aluminum`; and general renames for goods, types and designs. Tests: `GasIdMigrationTests`, `AtmosphereGenerationTests`, `ModLoaderTests`.
- **Steps 9 and 10.** Not built. Step 9 can only be checked with the full suite. Step 10 waits for Thrumbrood work, as the plan says.
