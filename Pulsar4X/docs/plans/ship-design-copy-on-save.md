# Ship design: copy on save

Status: built 2026-12-11, focused tests pass, not played. Delete once played and the questions are answered.

Jon, 11 Dec 2026 4:48 PM: "When designing a ship, you shouldn't be able to just change a non prototype design, if it's not prototype, it should create a copy when saving."

## What "prototype" means for a ship design

Jon, 11 Dec 2026 4:58 PM, pointing at the "P" in the designer's Existing Designs list: **a prototype ship design is one that has never been built. The rule uses `ShipDesign.DesignVersion == 0`.**

- The list's second column shows "P" when `DesignVersion` is 0, and the version number otherwise.
- `ShipFactory.CreateShip` sets `DesignVersion` to 1 the first time a ship is made from the design. Nothing else changes it today, so a design built once stays at version 1 and is not a prototype again.
- The stored design is judged, before the edit.

A first version of this change (same day) used "a ship design that uses an unresearched part" instead. That was wrong and is gone. The component "(P)" mark (`DesignerWidgetHelper.IsPrototype`, a part still in `LockedCargoGoods`) is unchanged from before this work, and it plays no part in ship-design saves.

The rule is in one place, `GameEngine/Ships/ShipDesignEdit.cs` (`IsPrototype`, `IsDesignChange`, `SavesAsCopy`, `CopyName`). The server applies it in `CommandTranslator.TranslateSaveShipDesign`. The designer calls the same methods only to label its button.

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

## Tests

- `ApiShipDesignTests`: `SaveShipDesign_editing_a_built_design_makes_a_copy_and_keeps_the_original` (versions 1 and 3; the original's name, component list and object, armor, flags, validity, mass and version unchanged; the copy has the typed name, the edit and version 0), `SaveShipDesign_editing_a_never_built_design_stays_in_place_rename_included`, `SaveShipDesign_after_a_ship_is_built_from_the_design_an_edit_makes_a_copy` (end to end through `ShipFactory.CreateShip`), `SaveShipDesign_copy_names_are_unique` (rename to the typed name; unchanged name to "copy", "copy 2"; a taken name to "&lt;name&gt; copy"), `SaveShipDesign_obsolete_only_or_no_change_stays_in_place` (also tanker-only makes a copy), `SaveShipDesign_copy_path_still_rejects_bad_references`. `SaveShipDesign_creates_and_then_updates_in_place` asserts its design is at version 0. The tests set `DesignVersion` directly to stand for building.
- `ShipDesignSaveUiTests`: the label, the tooltip with the version, and `SelectAfterSave`.

## Questions for Jon

1. Confirm: a prototype ship design is one never built (`DesignVersion` 0), as the "P" in the list shows.
2. Should renaming a prototype (never built) design also save a new design (the 7 Nov wish)? Today it renames in place; built designs already copy on rename.
3. Copy naming: typed name if free, else "&lt;name&gt; copy", "copy 2", ... (same as Copy Design). Would you rather have "Mk II"-style names?
4. Should the copy take the obsolete flag from the editor (built this way), or always start current?
5. Should the original be marked obsolete automatically when a copy of it is saved? Not built.
6. Should anything else bump `DesignVersion`? Today only the first build does (0 to 1), so a design built once stays at version 1 and frozen forever.
