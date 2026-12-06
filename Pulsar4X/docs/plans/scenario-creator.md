# Scenario creator

Status: plan written 2026-12-05. Slices 1–5 built 2026-12-05 (`ScenarioCreatorStoreTests`, `ScenarioRaceBuilderTests`, `ScenarioPortraitPickerTests`, `ScenarioRandomiserTests`, `ScenarioSaveAndPlayTests`); slice 6 is later. Save and play goes through `ScenarioSaveAndPlay.Save` (no ImGui), which opens New game only after a successful save. Each part button re-rolls with a roll counter (reset when the seed changes), and "Roll from seed" re-applies the typed seed. The window refuses an unknown portrait pack (pick one to save); the store does not check it, since an unknown pack shows human in game. Backlog item 20. `creator.json` also stores `Namespace`, which the re-save rule checks. The plan is client and `Pulsar4X.Client.Host` only. Engine, `Pulsar4X.Api` and `Pulsar4X.Server.Host` stay untouched. **Blockers needing engine changes: none.** A saved scenario loads through the existing `ModLoader.ApplyScenario(scenarioId, scenarioManifestPath, …)` path. Backlog item 22 (Designs, below): slice 1 was built 2026-12-06 (the draft, catalog, validation, writer and one engine check, with `ScenarioDesignValidationTests` and `ScenarioDesignWriterTests`). Slice 2, the UI, was built 2026-12-06: a DESIGNS section in the creator window, with its edits in `ScenarioDesignEditor` (no ImGui, `ScenarioDesignEditorTests`); its problems are listed in red and Save and Save and play stay disabled until they are fixed. Item 22's one engine change is `ModDataReferences.FindMissing`, which now checks a start-listed design's TemplateId.

## What a scenario is today

- A folder with `scenarioInfo.json`, read into `Pulsar4X.Modding.ScenarioManifest`. Its fields are `Author`, `ScenarioName`, `Version`, `Namespace` (the id), `Description`, `DefaultEnabled`, `RequiredMods`, `RequiredScenarios` (applied first, in order), `IncludedSystems` (system packs), `DataFiles` (relative to the folder) and `DefaultStart`. `ScenarioDirectory` is filled at load time and is `[JsonIgnore]`. Use `ScenarioManifest.SerializerSettings` to write it (nulls are left out).
- `ScenarioStart` holds `Species`, `Colony`, `System`, `Body`, `Theme`, `StartingFunds`, `MaxSystems`, `EleStart`, `FactionName` and `FactionAbbreviation`. `ScenarioStart.Merge` runs along the chain with the base first, and a later scenario overwrites only the fields it sets. Early Tech sets only species, colony, system and body, and inherits the rest from `Pulsar4x.Scenario.WarpTechStart`.
- Data files are `ModInstruction` lists (`[{"Type": "Species", "Payload": {…}}]`). Warp Tech Start ships `species.json`, `colonies.json`, `factions.json` (NPC factions), `defaultTheme.json`, `bootstrapDefaults.json`, `npc-company-kits.json` and `designs/*`. `ApplyModGeneric` overwrites an existing blueprint that has the same `UniqueID`.
- **No seed is stored in a scenario.** The master seed is `NewGameMenu._masterSeed`, which goes to `NewGameRequest.MasterSeed`. `NewGameRequests.FromDefaultStart` throws unless DefaultStart has a species, a colony, a system, a body (not needed when the system is `"random"`), funds, `MaxSystems` and `EleStart`.
- Listing: `Client.Host/GameLifecycle.GetAvailableScenarios` calls `ModLoader.DiscoverScenarios(GameSetup.ScenarioRoots(mod paths))`. The only root it scans is `<ModsPath>/scenarios`, the folder next to the mod folders. `ModsPath` is `<SDL pref path>/Mods` or the `--data` argument. A duplicate namespace or a broken manifest throws, and that fails the whole list.

## Where it opens

A **"Scenario creator..." button** in the `NewGameMenu` footer, next to Cancel, opens a separate `ScenarioCreatorWindow : UniquePulsarGuiWindow<ScenarioCreatorWindow>`, with the same `GetInstance` and sizing pattern as `NewGameMenu`. The new-game page only gains that button, plus an "Edit" link on a user scenario row. After a save, the creator calls a new `NewGameMenu.RefreshScenarios(selectId)`. It clears the private `_scenariosLoaded` flag, so the list reloads and selects the saved scenario. There is no main-menu button in v1.

## What moves, what stays, what is shared

- **Creator only:** the base scenario (one shipped scenario), name, description and author, the race, the start location (`System`/`Body` from `CatalogSystemOption.StartingBodies`, or `"random"`), `Colony`, `Theme`, `StartingFunds`, `MaxSystems` and `EleStart`.
- **Stays on New game:** the scenario list, mod ticks (`ScenarioCompatibility` is unchanged), the master seed with Reroll, and Create.
- **Shared:** the corporation name and abbreviation. The creator saves them as `DefaultStart.FactionName/FactionAbbreviation`. New game still prefills them from `CatalogDefaultStart` and lets the player override them, as it does now.
- **Seam:** `ScenarioDraft`, a plain engine-free class in `Pulsar4X.Client/State`. It holds every field above plus `RaceDraft` (the fields in the next section), `BaseScenarioId`, `Namespace`, `RandomSeed` and `FolderName`. A new `IScenarioStore` interface sits next to `IGameLifecycle`: `NewDraft(modPaths, baseScenarioId)` returns a draft and its `NewGameCatalog`, and there are `Save(draft)`, `Load(folder)` and `List()`. It lives on `GlobalUIState` beside `Lifecycle`. `UserScenarioStore` in `Pulsar4X.Client.Host` implements it with `ScenarioManifest`, `SpeciesBlueprint` and `GameSetup.LoadModStore` plus `GameLifecycle.BuildCatalog`. It uses its own store, so it never replaces the lifecycle's `_modDataStore`. The window holds only buffers and calls the store.

## Race builder: existing `SpeciesBlueprint` fields only

| Field | Control | Bounds (UI only; the engine checks none) |
|---|---|---|
| `Name` | text (32 bytes, like the corp name) | not blank |
| `PortraitPack` | combo of `PortraitCatalog.Packs` (section below) | a loaded pack id |
| `BreathableGasSymbol` | combo of gas symbols from `ModDataStore.AtmosphericGas` (new `Gases` list on `NewGameCatalog`, filled in `BuildCatalog`) | a loaded gas |
| `Gravity` `Ideal/Minimum/Maximum` (`ValueRange`) | three drags, m/s² (same units as `SystemBodyInfoDB.Gravity`; human is 9.8 / 0.1 / 18.62) | 0–30, Min ≤ Ideal ≤ Max |
| `Pressure` (atm; human 1 / 0.4 / 4) | three drags | 0–10, Min ≤ Ideal ≤ Max |
| `Temperature` (°C; human 14 / −15 / 45) | three drags | −150–150, Min ≤ Ideal ≤ Max |
| `Playable` | not shown, always `true` (`BuildCatalog` lists only playable species) | |

`SpeciesFactory.CreateFromBlueprint` maps these onto `SpeciesDB` (`BaseGravity`, `Minimum/MaximumGravityConstraint`, and so on). There are no other species traits, and none are added.

## Portrait picker

Reuse `PortraitCatalog.Load(<Resources>/Portraits)`, which scans `species/*/species.json`. The shipped packs are `human`, `human-spacer`, `kzari` and `thalox`. The combo shows each `PortraitSpeciesPack.Name` with its `Author` and `License`. The preview draws three faces from `PortraitPicker.Pick(catalog, seed, role, PortraitIdentity.DefaultFactionColour, pack.Id)`, the same way `PortraitBuilderWindow` draws its preview. "Other faces" changes only the preview seeds. Only `PortraitPack` is saved, because people get their own seeds in game from `Portraits.Derive`. An unknown pack falls back to human in `ResolveSpecies`.

Built as `ScenarioPortraitOptions` (`Pulsar4X.Client/State`, no ImGui): the pack options, `Resolve` (an unknown id shows human and is flagged), and `PreviewSeeds(RandomSeed, previewIndex)`. The window's combo shows an unknown id as "Unknown", and Save stays disabled until a loaded pack is picked. With no packs loaded (no `Resources/Portraits`), the combo is disabled and the pack is not checked.

## Randomise

`ScenarioRandomiser` is a pure static class in `Pulsar4X.Client/State` with no ImGui. It uses `PortraitRng` (SplitMix32, already public, independent of the runtime). Each part draws from its own seed, `mix(draft.RandomSeed, partIndex)`, so re-rolling one part leaves the others alone. The buttons are **Randomise all** (new `RandomSeed`, then every part), **Stats**, **Name** (species name from a syllable list in the randomiser; faction name and an abbreviation that fits the 6-byte buffer), **Portrait** (a pack from the loaded ids), **Gas**, and **Start** (system, body and colony from the catalog). The stat roll spreads around the base species and keeps the base `Ideal` inside `Min…Max`, so the start body stays livable. `RandomSeed` has an input field and is saved, so the same seed gives the same draft. Tests call the randomiser directly.

## Save and load

- **Root:** `<PulsarMainWindow.GetAppDataPath()>/Scenarios/<folder>/`. It is separate from `ModsPath`, so a `--data` run against the repo or the install never writes into `GameData`.
- **Files:** `scenarioInfo.json`, `species.json` (one `Species` instruction) and `creator.json` (`FormatVersion: 1`, `BaseScenario`, `RandomSeed`). `creator.json` is not in `DataFiles`, so the loader never reads it.
- **Manifest:** `Namespace = "User.Scenario.<slug>"`, `RequiredMods` copied from the base, `RequiredScenarios = [base]`, `DataFiles = ["species.json"]`, `DefaultEnabled = false` (Quickstart and the default pick are unchanged), and a full `DefaultStart` with `Species = "species-user-<slug>"`. Shipped data never uses that prefix, so `ApplyModGeneric` cannot merge the race into a shipped species.
- **Slug:** lower-case `ScenarioName`, with `[^a-z0-9]+` replaced by `-` and the result trimmed. At most 40 characters, `"scenario"` when empty. The slug is fixed on the first save and kept when the scenario is renamed. Its folder, namespace and species id never change.
- **Collisions:** a new draft whose folder exists, or whose namespace is already listed (shipped or user), gets `-2`, `-3` and so on. A re-save overwrites only the folder whose `creator.json` namespace matches the draft. Files are written as `*.tmp` and then moved over the old ones.
- **Versions:** `ScenarioManifest.Version` is the author's free text, default `"1"`. `Load` refuses a `FormatVersion` newer than it knows and says so. The scenario still lists and plays, because play needs only the manifest.
- **Listing (Client.Host):** `GetAvailableScenarios` appends `UserScenarioStore.List()`. That reads each user folder on its own with try/catch, skips (and logs) a broken file or a namespace already taken by a shipped scenario, and never calls `DiscoverScenarios` on the user root. `ScenarioOption` gains `bool IsUser = false`, which drives the "(yours)" tag and the Edit link.
- **Playing it:** `CreateNewGame` already sends `ScenarioManifestPath`, and `ApplyScenario` reads that path and resolves the base from the discovered set. One fix is needed: `NewGameMenu.EnsureCatalogCurrent` calls `LoadMods(enabledPaths, _selectedScenarioId)` without the path. A user id alone throws `ModLoadException` (`ScenarioId`), so the call must also pass `SelectedScenario().ManifestPath`.

## Slices

1. **Shell, save and load, headless.** `ScenarioDraft`, `IScenarioStore`, `UserScenarioStore`, the user root in `GetAvailableScenarios`, the `EnsureCatalogCurrent` path fix, and a window with name, description, base scenario, start fields, Save and Load. `ScenarioCreatorStoreTests` writes into a temp root under the test folder and checks the following. Save then `Load` round-trips. `GameSetup.LoadModStore(basemod, available, null, savedPath)` gives `ScenarioNamespace == "User.Scenario.x"`, the species is in `store.Species`, and DefaultStart is merged. `BuildCatalog`, then `NewGameRequests.FromDefaultStart`, succeeds. The slug and collision rules hold, a broken folder is skipped, and a newer `FormatVersion` is refused.
2. **Race builder:** the table above, the `Gases` catalog list, and the Min ≤ Ideal ≤ Max checks (tested on the draft).
3. **Portrait picker** over `PortraitCatalog` (a test that the pack ids round-trip through save).
4. **Randomise:** the buttons, plus a seeded determinism test for each part.
5. **Start from scenario:** a "Save and play" button that saves, opens New game with the scenario selected, and a headless test that `GameSetup` creates a game whose player species has the saved `SpeciesDB` values.
6. **Later, multiplayer or lobby:** the server needs the user scenario folder, which means sending files to `Pulsar4X.Server.Host`. That is a separate plan, and the slices above do not need it.

## Designs: component designs, starter ship designs, known designs (backlog item 22)

Jon, 6 Dec 2026: "this is something we want to make easyer tweakable in the scenario builder", for "starting components and starting ship designs etc." Adding `default-design-crew-quarters-7` by hand meant editing componentDesigns.json, shipDesigns.json, ships.json, colonies.json (both scenarios) and factions.json. A wrong TemplateId (`"crew-quarters 7"` for `"crew-quarters"`) failed silently. A design that no start list named was never built, and `ModDataReferences.FindMissing` did not check TemplateId at all.

- **Draft (engine-free, `Pulsar4X.Client/State/ScenarioDesignDraft.cs`):** `ScenarioDraft.Designs` is a `ScenarioDesignsDraft`, which holds three lists. `ComponentDesigns` holds `ComponentDesignDraft` (Id, Name, TemplateId, Properties as Key and number). `ShipDesigns` holds `ShipDesignDraft` (Id, Name, ArmorId, ArmorThickness, Tanker, and Components as Id and Amount). `Owners` holds `StartingOwnerDraft` (Kind Colony or Faction, Id, the **full** ComponentDesigns and ShipDesigns lists that owner knows, and `Ships` added to its fleets as FleetName, DesignId and Name). An id that is already in the base overrides that base design, the way `ApplyModGeneric` does.
- **Catalog:** `ScenarioDesignCatalog` (engine-free) lists the base's templates with their property names, its component and ship design ids, its armor ids, and each colony and faction with its current design lists, which the UI uses to fill an owner. `IScenarioStore.DesignCatalog(modPaths, baseScenarioId)` builds it from the base's own store.
- **Validation (`ScenarioDesignRules.Validate`, engine-free):** every problem is reported at once, each naming the design and the bad id. The checks are: blank or duplicate ids; a TemplateId that is not a loaded template; a property key the template does not have; a ship component or armor that is unknown; an amount below 1; an owner that is not a base colony or faction; an owner's design that is unknown; a ship design in an owner's list whose components that owner does not know; and a starting ship whose design the owner does not know.
- **Writer (`Pulsar4X.Client.Host/ScenarioDesignWriter`):** `Save` validates first and throws with every problem listed. It then writes `componentDesigns.json`, `shipDesigns.json`, `colonies.json` and `factions.json` into the scenario folder, each only when it has entries, and adds them to `DataFiles` after `species.json`. A colony or faction entry is a **full copy** of the base blueprint with the lists replaced and the ships appended: `ApplyModGeneric` overwrites every non-null property, so a partial payload would reset `StartingFunds` and the `bool` flags. That means a re-save picks up base changes, but a saved scenario keeps the base colony as it was when it was saved. No separate ships.json is written. In Early Tech that file holds ship designs, and starting ships live in the colony and faction `Fleets`. The draft itself is saved in `creator.json` (`Designs`, with FormatVersion unchanged, because an old file without it loads as empty), and `Load` reads it back from there.
- **Engine (minimal):** `ModDataReferences.FindMissing` also reports a component design that a colony or faction start lists when its `TemplateId` is not a loaded template (`ComponentDesignBlueprint '<id>' field 'TemplateId'`). Before, that start reached `ComponentDesignFromJson` and failed there with a bare `Exception` that named no file. Valid data behaves the same. Designs that no start lists are not checked, because Warp Tech ships two with templates that are not loaded (see agent-notes). The creator's own check covers every design in the draft.
- **Slices:** (1) the draft, catalog, validation, writer, engine check and tests (`ScenarioDesignValidationTests`, `ScenarioDesignWriterTests`, including an end-to-end new crew-quarters variant on a starter ship in a new game). (2) The creator UI (built): a DESIGNS section with three collapsing parts. **Component designs:** pick a loaded template and add a design (free `user-<template>-N` id); edit id, name and template (a template change drops the properties the new one lacks); set any template property to a number, or remove it to keep the template's default. **Ship designs:** a new empty design, or a base design copied either as "Tweak" (same id, so it replaces the base design) or "Copy as a new design" (free `<id>-N` id); armor, thickness, tanker, and component designs with amounts. The catalog's `BaseShipDesigns` holds the base designs for this. **Starting colonies and factions:** tick a base colony or faction to set its lists (a copy of its base lists to start from), tick its component and ship designs (ticking a ship design also ticks the components it uses), and add starting ships (name, fleet, a design it knows). An owner the base no longer has is listed with Remove. Changing the base scenario keeps the designs; any that no longer fit show as problems. Ids are typed, so renaming a design does not rename its uses; the problems list shows them. Base fleets are not shown, only the ships the scenario adds.

## Decisions made

- The creator is a separate window. New game gains one button and one link.
- User scenarios go in `<app data>/Scenarios`, not `ModsPath`, and they are listed by the store, not by `DiscoverScenarios`.
- v1 has one base scenario, and it must be a shipped one. Chaining onto a user scenario comes later.
- The race is a new species with a fixed `species-user-` id and `Playable = true`. NPC factions, colonies, designs and system packs are inherited unchanged.
- The master seed stays on New game. The creator's `RandomSeed` only drives randomise.
- User scenarios are saved with `DefaultEnabled = false`.
- No new species traits are added. The bounds in the table are UI clamps, not engine rules.

## Open questions for Jon

None blocking. Two questions for later:
- Should a scenario be able to pin the master seed? That needs a `ScenarioStart` field, which is an engine change, so it stays out of this plan.
- `SpeciesFactory.CreateSpeciesHuman` hard-codes gravity as 1.0 / 0.1 / 1.9 (g), while `species.json` uses m/s² (9.8 / 0.1 / 18.62). The creator uses the blueprint path, so this does not block it.

Blockers needing engine changes: none.
