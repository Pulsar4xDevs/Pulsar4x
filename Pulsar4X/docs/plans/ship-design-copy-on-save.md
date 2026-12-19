# Ship design: copy on save, and one prototype rule (`DesignVersion == 0`) for ships and components

Status: built 2026-12-11, focused tests pass, not played. Delete once played and the questions are answered.

Jon, 11 Dec 2026 4:48 PM: "When designing a ship, you shouldn't be able to just change a non prototype design, if it's not prototype, it should create a copy when saving."

## What "prototype" means for a ship design

Jon, 11 Dec 2026 4:58 PM, pointing at the "P" in the designer's Existing Designs list: **a prototype ship design is one that has never been built. The rule uses `ShipDesign.DesignVersion == 0`.**

- The list's second column shows "P" when `DesignVersion` is 0, and the version number otherwise.
- `ShipFactory.CreateShip` sets `DesignVersion` to 1 the first time a ship is made from the design. Nothing else changes it today, so a design built once stays at version 1 and is not a prototype again.
- The stored design is judged, before the edit.

A first version of this change (same day) used "a ship design that uses an unresearched part" instead. That was wrong and is gone. The component "(P)" mark plays no part in ship-design saves. It uses the same `DesignVersion == 0` rule; see the next section.

The ship rule is in one place, `GameEngine/Ships/ShipDesignEdit.cs` (`IsPrototype`, `IsDesignChange`, `SavesAsCopy`, `CopyName`). The server applies it in `CommandTranslator.TranslateSaveShipDesign`. The designer calls the same methods only to label its button.

## One rule for components and ships: `DesignVersion == 0` is a prototype

Jon, 11 Dec 2026 5:05 PM: "yes do that". A component design is marked prototype the same way as a ship design.

- `ComponentDesign.DesignVersion` (new, int, default 0), the same name and meaning as `ShipDesign.DesignVersion`.
- A component design is 0 while its design research is not done (it sits in the faction's `LockedCargoGoods`). It goes to 1 when that research completes, at the point the design moves from `LockedCargoGoods` to `CargoGoods` (`FactionDataStore.Unlock`). Nothing takes it above 1 today. A ship design goes 0 to 1 on its first build instead.
- The lock itself is unchanged: research still gates building, `IndustryDesigns` registration is unchanged, and the component designer still always creates a new design.
- `DesignerWidgetHelper.IsPrototype(data, design)` is now `design.DesignVersion == 0` (the `data` argument is no longer read; kept so the five callers stay as they were). The component designer's list (`ComponentDesignWindow`) works from a summary snapshot with no version, so it looks the design up in the local design data by id and asks the same helper. `ComponentsWindow` and `ShipDesignWindow` (part rows, the parts warning) already called the helper. Other uses of `LockedCargoGoods` (cargo lookups, fuels, materials) are not prototype checks and are unchanged.

Where a component design gets its version:

| Path | Version |
|---|---|
| `ComponentDesigner.CreateDesign` with research cost above 0 (player designs through `CreateComponentDesignCommand`) | 0, added to `LockedCargoGoods` |
| `ComponentDesigner.CreateDesign` with research cost 0, or `StartResearched` (faction and colony start designs in `FactionFactory` / `ColonyFactory`, NPC catalogue designs in `NpcCatalogDesigns`) | 1, added to `CargoGoods` |
| `FactionDataStore.Unlock` of a locked design: research completion (`AddTechPoints` / `IncrementTechLevel` / `ApplyUnlocks`), `ComponentDesignFromJson.Create`'s own tech increment, `UnlockAll` at faction / colony creation, `FactionSpawner.CopyLibraries`, `TechUnlockRecheck` on load | raised to at least 1 |
| `ThrumbroodOrgans` (an organ's design: grown, never in any faction's goods) | 1 |

`OrdnanceDesign` (`GameEngine/Weapons/OrdnanceDesign.cs`) has its own public `DesignVersion` field, which the parked ordnance designer bumps when it saves a design of the same name. It is not a `ComponentDesign`, is not shown with a "(P)", and was left alone. See question 7.

### Saves

`ComponentDesign` is written by the game save (Newtonsoft, `Game.SaveSettings`: references preserved, type names on objects). `DesignVersion` is a `[JsonProperty]`, so new saves carry it. It is the only place component designs are read from JSON (mod data uses `ComponentDesignBlueprint`).

A save from before the field has no `DesignVersion` on its component designs. A plain default would load every design at 0, so every researched part would show "(P)". Instead:
- `[OnDeserializing]` sets the version to -1 before the saved values are read. A save that has the field overwrites it.
- `[OnDeserialized]`: still -1 means the field was missing. The design loads at 1 and is flagged (`DesignVersionMissingInSave`, not saved).
- `ComponentDesignVersions.AfterLoad`, run in `Game.Rehydrate` before `TechUnlockRecheck`, sets each flagged design still in a faction's `LockedCargoGoods` back to 0 (the game master faction too). A design no faction lists as locked (researched, or an orphan such as a Thrumbrood organ) stays at 1.

So an old save keeps exactly the "(P)" marks it showed before, and a save with the field keeps its saved values, whatever they are. `docs/plans/saved-data.md` lists no fields, so it is unchanged.

## Save behaviour

`SaveShipDesignCommand` with no `DesignId`: unchanged. A new design is created at `DesignVersion` 0.

`SaveShipDesignCommand` with a `DesignId`:

| Stored design | Edit | Before | After |
|---|---|---|---|
| prototype (never built, version 0, "P") | anything | updated in place | updated in place (unchanged, rename included) |
| built (version 1 or more) | name, components (count or order), armor type or thickness, tanker | updated in place | the original is not touched; the edit is a **new design** with a new id |
| built | only the obsolete flag | updated in place | updated in place |
| built | nothing | updated in place | in place, so no duplicate (recalculated, data unchanged) |
| unknown id | - | rejected | rejected |

The copy:
- Name: the typed name, when it differs from the original's name and no design of the faction has it. Otherwise "&lt;typed name&gt; copy", "&lt;typed name&gt; copy 2", ..., as the designer's Copy Design button names a copy. The copy never shares a name with another design.
- `DesignVersion` 0: the copy is a new prototype and shows "P". It does not take the original's version.
- Obsolete: the editor's flag. Tanker, components, armor: from the edit. `IsValid` is computed as for any save. It is registered on the faction and in `IndustryDesigns`, like a new design.
- Component and armor ids are still resolved against the faction first, so a bad reference rejects and no copy is made.

## Rename and the 7 Nov wish

Jon, 7 Nov 2026 playtest: changing a design's name should save a new design instead of overwriting it. Before this change a rename always overwrote.

- A rename of a **built** design now makes a copy with the new name, and the original keeps its name. The wish is met for these designs.
- A rename of a **prototype** (never built) design still renames it in place. That was not changed, and the 7 Nov wish is not implemented for prototypes. See question 2.

## Designer UI

`Client.Host/Designer/ShipDesignWindow.cs`, `NewShipButton`:
- The button reads "Save as Copy" when an existing design is selected, it has been built (version above 0), and the editor has a design change (`ShipDesignEdit.SavesAsCopy` on the stored design and the editor's name, components, armor, thickness and tanker flag). The tooltip says the original design is kept because it has been built (it is not a prototype, version N). Otherwise it reads "Save Design". The ImGui id is fixed (`###save-ship-design`).
- After an accepted save, the design to select is found by id (`ShipDesignSaveUi.SelectAfterSave`: the id that was not there before, else the edited id), not by name, because the server may rename a copy. When a new design or a copy appears, the editor loads it with `Select`, so the editor shows the saved name and is not dirty. The original stays in the list unchanged. In-place saves behave as before.
- Saving a new design from Create New Design or Copy Design now selects it by id too (it used to look it up by typed name). If the save is obsolete and obsolete designs are hidden, the selection is cleared, as before. `_saveError` and the unsaved-changes prompt are unchanged.

Pure helper: `Pulsar4X.Client/Interface/ShipDesignSaveUi.cs` (`Label`, `CopyTooltip(version)`, `SelectAfterSave`), no ImGui.

## Other callers of `SaveShipDesignCommand`

- The ship designer (above). The one place play changes: a player who builds a ship and then edits its design now gets a copy instead of an in-place edit.
- `Pulsar4X.Playthrough/scripts/earlytech-crust-extend.json` saves with no `DesignId`: unchanged.
- Tests: `ApiShipDesignTests` and `ObsoleteDesignTests`. The older in-place tests save with an id only on designs that were never built, so they still update in place. `ObsoleteDesignTests` builds ships from a design but never re-saves it with its id. No older test changed behaviour.
- No NPC, scenario, or scenario-writer path sends the command. Starting designs are built by `ShipDesignFromJson` and `ThrumbroodFactory`, which are unchanged.

## Files

- `GameEngine/Ships/ShipDesignEdit.cs` (new): the rule.
- `GameEngine/Api/CommandTranslator.cs`: `TranslateSaveShipDesign` copy branch.
- `Pulsar4X.Api/Commands.cs`: `SaveShipDesignCommand` doc comment.
- `Pulsar4X.Client.Host/Designer/ShipDesignWindow.cs`: button label, tooltip, selection after save.
- `Pulsar4X.Client/Interface/ShipDesignSaveUi.cs` (new): pure UI helper.
- Components: `GameEngine/Engine/Components/ComponentDesign.cs` (`DesignVersion`, load hooks), `ComponentDesignVersions.cs` (new, old-save fill), `ComponentDesigner.cs` (researched at creation: 1), `GameEngine/Factions/FactionDataStore.cs` (`Unlock`: 1), `GameEngine/Engine/Game.cs` (`Rehydrate` calls the fill), `GameEngine/Thrumbrood/ThrumbroodOrgans.cs` (1), `Pulsar4X.Client.Host/Designer/DesignerWidgetHelper.cs` and `ComponentDesignWindow.cs` (the check), `Pulsar4X.Client/Interface/PrototypeDesignUi.cs` (doc comment).

## Tests

- `ApiShipDesignTests`: `SaveShipDesign_editing_a_built_design_makes_a_copy_and_keeps_the_original` (versions 1 and 3; the original's name, component list and object, armor, flags, validity, mass and version unchanged; the copy has the typed name, the edit and version 0), `SaveShipDesign_editing_a_never_built_design_stays_in_place_rename_included`, `SaveShipDesign_after_a_ship_is_built_from_the_design_an_edit_makes_a_copy` (end to end through `ShipFactory.CreateShip`), `SaveShipDesign_copy_names_are_unique` (rename to the typed name; unchanged name to "copy", "copy 2"; a taken name to "&lt;name&gt; copy"), `SaveShipDesign_obsolete_only_or_no_change_stays_in_place` (also tanker-only makes a copy), `SaveShipDesign_copy_path_still_rejects_bad_references`. `SaveShipDesign_creates_and_then_updates_in_place` asserts its design is at version 0. The tests set `DesignVersion` directly to stand for building.
- `ShipDesignSaveUiTests`: the label, the tooltip with the version, and `SelectAfterSave`.
- Components: `ComponentResearchCostTests` (a costly new design is 0; `FinishingADesignsResearch_UnlocksIt_AtDesignVersion1`: still 0 one point short, 1 and in `CargoGoods` once done; a free design and start designs are 1), `PrototypeDesignUiTests` (`IsPrototype` follows research, and reads `DesignVersion`, not the locked goods), `ComponentDesignVersionLoadTests` (an old save with the field stripped loads a locked design at 0 and an unlocked one at 1; saved values are kept; a new save round-trips).

## Questions for Jon

1. Confirm: a prototype ship design is one never built (`DesignVersion` 0), as the "P" in the list shows.
2. Should renaming a prototype (never built) design also save a new design (the 7 Nov wish)? Today it renames in place; built designs already copy on rename.
3. Copy naming: typed name if free, else "&lt;name&gt; copy", "copy 2", ... (same as Copy Design). Would you rather have "Mk II"-style names?
4. Should the copy take the obsolete flag from the editor (built this way), or always start current?
5. Should the original be marked obsolete automatically when a copy of it is saved? Not built.
6. Should anything else bump `DesignVersion`? Today only the first build does (0 to 1), so a design built once stays at version 1 and frozen forever.
7. Components: should a component design's `DesignVersion` ever go above 1 (for example a design revision, or the first part built from it, as a ship's first build does)? Today it is 0 until its research is done, then 1.
8. Should `OrdnanceDesign` share the rule (0 = prototype until researched or first built)? Its own `DesignVersion` field is left as it was; the parked ordnance designer uses it as a revision number.
9. Should a researched component design that is not a prototype (version 1) also be kept and copied on edit, as a built ship design is? Not built: the component designer still always creates a new design.
