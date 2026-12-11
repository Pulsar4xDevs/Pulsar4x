# Ship design: copy on save

Status: built 2026-12-11, focused tests pass, not played. Delete once played and the questions are answered.

Jon, 11 Dec 2026: "When designing a ship, you shouldn't be able to just change a non prototype design, if it's not prototype, it should create a copy when saving."

## What "prototype" means for a ship design (assumption)

Jon defined "prototype" for component designs only (10 Dec 2026, [playtest-fixes-20261210](playtest-fixes-20261210.md) section 3): a part that is designed, but its design research is not done, so it is still in the faction's `LockedCargoGoods`.

Ada's reading for ship designs: **a ship design is a prototype while at least one of its components (count above 0) is a prototype part.** The design is judged by its stored components, before the edit. When the last of its parts is researched, the design stops being a prototype and the next edit makes a copy.

The rule is in one place, `GameEngine/Ships/ShipDesignEdit.cs` (`IsPrototypeComponent`, `IsPrototype`, `IsDesignChange`, `SavesAsCopy`, `CopyName`). The server applies it in `CommandTranslator.TranslateSaveShipDesign`. The designer calls the same methods only to label its button, and `DesignerWidgetHelper.IsPrototype` (the component "(P)" mark) now calls `ShipDesignEdit.IsPrototypeComponent`. To change the definition, change `ShipDesignEdit.IsPrototype`.

Note: the designer's existing-designs list already has a second column that shows "P" when `ShipDesign.DesignVersion` is 0, and the version number otherwise. `ShipFactory.CreateShip` sets the version to 1 the first time a ship is made from the design. That is a different meaning ("never built"), and it is not used by this change. See question 1.

## Save behaviour

`SaveShipDesignCommand` with no `DesignId`: unchanged. A new design is created.

`SaveShipDesignCommand` with a `DesignId`:

| Stored design | Edit | Before | After |
|---|---|---|---|
| prototype | anything | updated in place | updated in place (unchanged, rename included) |
| not a prototype | name, components (count or order), armor type or thickness, tanker | updated in place | the original is not touched; the edit is a **new design** with a new id |
| not a prototype | only the obsolete flag | updated in place | updated in place |
| not a prototype | nothing | updated in place | in place, so no duplicate (recalculated, data unchanged) |
| unknown id | - | rejected | rejected |

The copy:
- Name: the typed name, when it differs from the original's name and no design of the faction has it. Otherwise "&lt;typed name&gt; copy", "&lt;typed name&gt; copy 2", ..., as the designer's Copy Design button names a copy. The copy never shares a name with another design.
- Obsolete: the editor's flag. Tanker, components, armor: from the edit. `IsValid` is computed as for any save. It is registered on the faction and in `IndustryDesigns`, like a new design. `DesignVersion` starts at 0.
- Component and armor ids are still resolved against the faction first, so a bad reference rejects and no copy is made.

## Rename and the 7 Nov wish

Jon, 7 Nov 2026 playtest: changing a design's name should save a new design instead of overwriting it. Before this change a rename always overwrote.

- A rename of a design that is **not** a prototype now makes a copy with the new name, and the original keeps its name. The wish is met for these designs.
- A rename of a **prototype** design still renames it in place. That was not changed, and the 7 Nov wish is not implemented for prototypes. See question 2.

## Designer UI

`Client.Host/Designer/ShipDesignWindow.cs`, `NewShipButton`:
- The button reads "Save as Copy" when an existing design is selected, it is not a prototype, and the editor has a design change (`ShipDesignEdit.SavesAsCopy` on the stored design and the editor's name, components, armor, thickness and tanker flag). The tooltip says the original design is kept because it is not a prototype. Otherwise it reads "Save Design". The ImGui id is fixed (`###save-ship-design`).
- After an accepted save, the design to select is found by id (`ShipDesignSaveUi.SelectAfterSave`: the id that was not there before, else the edited id), not by name, because the server may rename a copy. When a new design or a copy appears, the editor loads it with `Select`, so the editor shows the saved name and is not dirty. The original stays in the list unchanged. In-place saves behave as before.
- Saving a new design from Create New Design or Copy Design now selects it by id too (it used to look it up by typed name). If the save is obsolete and obsolete designs are hidden, the selection is cleared, as before. `_saveError` and the unsaved-changes prompt are unchanged.

Pure helper: `Pulsar4X.Client/Interface/ShipDesignSaveUi.cs` (`Label`, `CopyTooltip`, `SelectAfterSave`), no ImGui.

## Other callers of `SaveShipDesignCommand`

- The ship designer (above).
- `Pulsar4X.Playthrough/scripts/earlytech-crust-extend.json` saves with no `DesignId`: unchanged.
- Tests: `ApiShipDesignTests` and `ObsoleteDesignTests`. The older in-place tests use parts that are not researched, so their designs are prototypes and still update in place. No test changed behaviour.
- No NPC, scenario, or scenario-writer path sends the command. Starting designs are built by `ShipDesignFromJson` and `ThrumbroodFactory`, which are unchanged.

## Files

- `GameEngine/Ships/ShipDesignEdit.cs` (new): the rule.
- `GameEngine/Api/CommandTranslator.cs`: `TranslateSaveShipDesign` copy branch.
- `Pulsar4X.Api/Commands.cs`: `SaveShipDesignCommand` doc comment.
- `Pulsar4X.Client.Host/Designer/DesignerWidgetHelper.cs`: `IsPrototype` calls the engine rule.
- `Pulsar4X.Client.Host/Designer/ShipDesignWindow.cs`: button label, tooltip, selection after save.
- `Pulsar4X.Client/Interface/ShipDesignSaveUi.cs` (new): pure UI helper.

## Tests

- `ApiShipDesignTests`: `SaveShipDesign_editing_a_non_prototype_makes_a_copy_and_keeps_the_original` (original's name, component list and object, armor, flags, validity and mass unchanged; copy has the typed name and the edit), `SaveShipDesign_editing_a_prototype_stays_in_place_until_its_parts_are_researched`, `SaveShipDesign_copy_names_are_unique` (unchanged name to "copy", "copy 2"; a taken name to "&lt;name&gt; copy"), `SaveShipDesign_obsolete_only_or_no_change_stays_in_place` (also tanker-only makes a copy), `SaveShipDesign_copy_path_still_rejects_bad_references`. `SaveShipDesign_creates_and_then_updates_in_place` now asserts that its design is a prototype.
- `ShipDesignSaveUiTests`: the label and tooltip, and `SelectAfterSave`.

## Questions for Jon

1. Is a "prototype ship design" one that uses a part whose research is not done (built this way)? Alternatives: a design no ship has been built from yet (the list's existing "P" column, `DesignVersion` 0), or no ships of that design exist now, or an explicit "prototype / final" flag the player sets.
2. Should renaming a prototype design also make a copy (the 7 Nov wish), or stay a rename in place as now?
3. Should a prototype design freeze on its own once all its parts are researched (built: yes, it then behaves as any non-prototype design on the next save), or only once a ship of it is built?
4. Copy naming: typed name if free, else "&lt;name&gt; copy", "copy 2", ... (same as Copy Design). Would you rather have "Mk II"-style versions, or bump `DesignVersion` on the copy?
5. Should the copy take the original's obsolete flag from the editor (built), or always start current?
6. Should the original become obsolete automatically when a copy of it is saved? Not built.
