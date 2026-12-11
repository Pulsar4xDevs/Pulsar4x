# Damage: Ship Designer layout UI — notes

2026-12-12. Branch `damage/designer-layout-ui`. Moves the Ship Designer from the interim damage-profile bitmap to the top-down `ShipLayout`, and gives `ShipDesign` an edit API for it. Parent: [damage-wire-layout-scene-notes.md](damage-wire-layout-scene-notes.md) (answers its questions 4 and 6).

## As built

- **Layout on create and save**: `ShipDesign.Recalculate` (run by the constructor and by `Initialise`, so by every create, data load and save) ends with `RefreshLayout(data)`. `RefreshLayout` lays the design out (pinned slots kept) and keeps the new layout only when its plan differs from the saved one (`ShipDesignLayout.SamePlan`: style, outline, skin, slice, every placement; version not compared), so an unchanged design keeps its layout and version. Data = `ShipDesignLayout.DataFor(faction)` = the game's `StartingGameData` (null for a faction outside a game: no template shapes).
- **Edit API on `ShipDesign`**:
  - `PinSlot(slotId, x, y, rotationDeg)`: centre in metres (+X nose, +Y port), rotation 0/90/180/270 (else `ArgumentOutOfRangeException`; non-finite point `ArgumentException`). A quarter turn swaps the footprint's length and width. Side is worked out again; nothing else moves. False with no layout or no such slot.
  - `UnpinSlot(slotId)` (false when not pinned), `UnpinAllSlots()` (returns the count). Both leave slots where they are; the next layout moves them.
  - `SetLayoutStyle(styleId, data)`: stores the id and calls `Relayout`.
  - `ValidateLayout(data)` → `LayoutValidationResult`; `LayoutProblems(data)` → lines `Error: <slot name>: <message>`, errors first, slot ids in the text replaced by component names (`ShipDesignLayout.SlotNames`: name, `#n` when a row holds more than one).
  - `ArmorMass(components, armor, cargo)`: the armour mass `Recalculate` adds, so the designer no longer builds an `EntityDamageProfileDB` itself.
  - `ShipDesignLayout`: `DataFor`, `StyleChoices` (default first, then every preset), `WithPinned`, `WithUnpinned`, `SamePlan`, `SlotNames`, `Describe`.
- **Save command**: `SaveShipDesignCommand` gains `LayoutStyleId` (null keeps the design's) and `LayoutPins` (`ShipLayoutPin(SlotId, CentreX, CentreY, RotationDeg)`; null keeps the design's pins, a list replaces them, empty unpins all). The translator checks pins against the saved component rows (unknown slot, odd rotation, non-finite point → reject before anything changes), sets the style before `Initialise`, then unpins all, pins each and calls `RefreshLayout`.
- **Designer** (`Pulsar4X.Client.Host/Designer/ShipLayoutEditor.cs`, in the band under Current Design and Statistics, 45% of the window height, at least 180 px):
  - Toolbar: layout style combo (Default, Balanced Warship, Slim Freighter), Auto-Layout (`Relayout`, pins kept), Reset Pins (unpin all, lay out again; disabled with no pins), a help `(?)`.
  - Canvas: plan fitted to the canvas, nose right, port up. Armour outline (filled), spaced-armour skin (thin), centreline, a "NOSE +X" arrow, "PORT +Y", a 1/2/5 scale bar, a colour legend. Slots filled by group: engine, weapon, fuel/tank, sensor, crew/bridge, reactor/power (reactor and solar), cargo, other. White dot = pinned; red border = slot with a hard error; name drawn when it fits. Tooltip: name, category, size and rotation, centre, side against the armour, pinned state.
  - Drag a slot: it follows the mouse (snapped to 0.1 m, view held still during the drag) and is pinned; on release the rest are laid out around it (`RefreshLayout`). Right-click: Pin here / Unpin (then lay out again) / Rotate 0° / Rotate 90° (pins it turned, lays out again).
  - Layout Check panel beside the canvas: counts, then every error (red) and warning (yellow) line, recomputed whenever the layout changes (including while dragging).
  - A layout edit marks the design unsaved but does not recalculate statistics. A component or armour change recalculates: the working design's components and armour are synced and `RefreshLayout` runs (pins kept). Copy Design carries the layout, style and hull diameter. Save sends the working style id and pins.
  - The "Show Pic" checkbox, the SDL bitmap texture and `GenImage` / `DisplayImage` / `CheckDisplayImage` are gone.

## Interim classes: not removable

`ComponentPlacement` and `EntityDamageProfileDB` stay unchanged. The designer no longer references them. Still referencing them:

- `GameEngine/Weapons/OrdnanceDesign.cs:74` — `EntityDamageProfileDB DamageProfileDB` (Weapons is out of bounds here).
- `GameEngine/Ships/ShipDesign.cs` — `DamageProfileDB` field, `Recalculate` (armour mass from the profile's revolved outline), `GetArmorMass`, `ArmorMass`.
- `GameEngine/Ships/ShipDesignFromJson.cs:47` — sets `DamageProfileDB`.
- `GameEngine/Ships/ShipFactory.cs:106` — clones the design's profile onto every built ship as a datablob.
- `GameEngine/Api/GameProjector.cs:1244` — reads the ship's profile datablob.
- `Pulsar4X.Tests/SaveFormatTests.cs` — save round trip of the profile datablob.
- `EntityDamageProfileDB` itself calls `ComponentPlacement` (bitmap build); `ComponentPlacement.CreateShipBmp` takes the profile.

## Defaults chosen without asking

1. The layout is made in `Recalculate`, so every design from data is laid out at game start (one solve each), and `Clone` solves once before the copied layout replaces the result.
2. Dragging pins at once, and releasing lays out the rest again around the dropped slot; Auto-Layout is still offered (after an unpin, a style change or to force a fresh run).
3. Unpin and rotate also lay out again, so the slot goes straight to (or stays in) a solver spot.
4. Rotation menu offers 0° and 90° only (the brief); 180/270 are accepted by the API and the save command.
5. Snap of 0.1 m for dragged centres.
6. A layout-only change (style, pins) is saved in place even on a built design (no "save as copy"), because `ShipDesignEdit.SavesAsCopy` does not look at the layout.
7. Layout errors do not make a design invalid or block the save; they are only shown.
8. The designer sends the resolved style id (`default` for the default style), never null.
9. `PinSlot` does not bump `LayoutVersion`; the next `RefreshLayout`/`Relayout` does (when the plan changed).
10. Slot names in the check panel: component name, `#n` (1-based within its row) when a row has several.

## Open questions for Jon

1. **Layout errors and validity**: should hard layout errors (overlaps, buried engines, internals outside the hull) make the design invalid, or block saving?
2. **Built designs**: should a layout-only edit of a built design save as a copy (like a component change), since it changes the damage geometry of ships already flying?
3. **Row reorder loses pins**: slot ids are `r<row>.<n>:<design id>`, so moving a component row (or changing a count in a row before it) renames slots and their pins are dropped. Keep, or key pins by component design + index?
4. **Dragging internals out of the hull**: the solver builds the armour outline from the unpinned internals only, so a pinned internal can end up outside it (an `InternalOutsideHull` error). Should the outline grow to take in pinned internals?
5. **Quickstart layouts have errors out of the box**: the biggest WarpTechStart design's auto layout already reports two `OverlappingSlots` errors before any edit (seen in a test). Worth a look on the solver side (not changed here).
6. **Remote clients**: the designer lays out with `ShipDesignLayout.DataFor(faction)`; a remote client without the game's `StartingGameData` lays out without template shapes, so its preview can differ from what the server saves. Ship the template shapes to clients, or have the server send the layout back?
7. **Armour mass**: still the old revolved-profile estimate from `EntityDamageProfileDB`. Move it to the layout's armour outline (perimeter × slice depth × thickness), which would let the profile go once OrdnanceDesign and the ship datablob stop using it?
8. **Hull diameter**: still not editable in the designer (`HullDiameterM` null → worked out). Add a field?
9. **`ShipDesignUi.ImageBandHeight`** and its test are now unused by the designer. Delete?
10. **Rotation 180/270** are not offered in the menu (they look the same in plan for a rectangle but swap a slot's fore/aft shape zones). Offer them?
