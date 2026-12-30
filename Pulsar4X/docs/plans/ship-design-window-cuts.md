# Ship design window: statistics cuts and layout (backlog item 24)

## Plan

Jon: "the statistics colomn has grown a bit big, we need to pair it back. we've got fuel displayed twice. maybe
reduce the amount of info in power ... I don't think build energy is particularly usefull. see what else can be
pruned here. ... drag and drop re-ordering for the components list. could maybe move the image to the center
colomn. if we prune the statistics back enough, maybe it could take both those colomns at the bottomn."

Run 1 (this change), client only (`ShipDesignWindow.cs`, `ShipDesignUi.cs`, tests):

1. Fuel is shown twice: the Propulsion "Fuel Capacity" row and again as the fuel's cargo type in the Cargo
   section. Keep the fuel row; drop the fuel's type from the Cargo rows (the cargo volume `_cvol` already excludes it).
2. Power: three rows (Output, Draw, Storage). Life support, component loads, solar area and solar output move into
   the tooltips. The deficit colour stays on Draw.
3. Build energy row removed (and its calculation).
4. Audit everything else; each cut is listed below.
5. ~~Ship image to the centre column; statistics in a two-half band across the bottom.~~ Jon, on testing: "the
   ship image ... has gotten placed into the centre colomn, and the statistics are across the bottom, I meant the
   image should be across the bottom." Corrected: the pruned statistics stay in their own (right) column, and the
   ship image with its "Show Pic" toggle sits in a band across the bottom of the centre and right columns.
6. Pure logic (which sections show, how many rows, the image band height, the power summary, the fuel filter)
   goes in `ShipDesignUi`, which has no ImGui, with tests in `ShipDesignUiTests`.

Run 2: drag-and-drop reordering of the component list, with the order kept through design save/load.

## Cut list

| Section | Row | Change | Why |
|---|---|---|---|
| Mass | Gross Tonnage | removed | Decorative: GT = V*K is not used anywhere else in the game. The hull volume moves into the Mass tooltip. |
| Mass | Build energy | removed (and the `_buildEnergy`/`_assemblyEnergy` calculation) | Jon: not useful. |
| Mass | Mass (Dry) | renamed "Mass" with value "dry", tooltip shows wet mass and volume | The section now has one row. |
| Crew | Crew + Bunks | merged into one "Crew / Bunks" row ("12 / 16" plus the fill bar) | The two numbers are only meaningful together. The per-component tooltips remain. |
| Propulsion | Total Thrust | moved into the Thrust to Mass Ratio tooltip | Thrust/mass is the figure you design to. |
| Propulsion | Fuel Capacity | kept (label "Fuel (name)") | This is the fuel line that stays. |
| Warp | "(warp power N)" suffix | moved to the speed tooltip | It made the value cell too wide. |
| Warp | Bubble Creation, Bubble Collapse | moved into the Bubble Sustain tooltip | One-off costs. Sustain is the continuous draw. |
| Power | Non-solar / Energy Output | became "Output" (generators + solar at 1 AU); the breakdown is in the tooltip | Trimmed to essentials. |
| Power | Life Support | moved into the Draw tooltip | Trimmed to essentials. |
| Power | Component Loads | moved into the Draw tooltip (per-component lines kept) | Trimmed to essentials. |
| Power | Total Power Draw | renamed "Draw"; deficit colour and deficit text kept | |
| Power | Solar Collector Area | moved into the Output tooltip; NaN area is still reported by the invalid-design reasons | Trimmed to essentials. |
| Power | Solar Output (1 AU, star) | folded into Output; star/where detail is in the tooltip | Trimmed to essentials. |
| Power | Energy Storage | renamed "Storage" | |
| Cargo | fuel type's "X Storage" row | removed | Duplicate of the fuel row. |
| Cargo | Cargo Transfer Range | moved into the Transfer Rate tooltip | The advisory under Details already flags a zero rate or range. The rate turns amber when either value is zero. |
| (table) | "Attribute / Value" header row, Resizable flag | removed | Each half has section headers. Resizing two small tables gains nothing. |

With every section shown, the panel went from up to 25 rows plus 6 headers in one column (more with solar and
several cargo types) to 14 rows plus 6 headers.

## Layout (run 1, corrected)

- Left column: Available Components, full height (unchanged).
- Centre, top: Current Design and Armor.
- Right, top: Statistics in one table (the pruned rows above), then Details: the warp/fuel and crew warnings,
  name, obsolete, tanker, invalid-design reasons, the cargo-handling advisory, the save error and Save. This is the
  pre-run-1 order. The column scrolls when it is taller than the panel.
- Bottom band across centre + right: "Show Pic" and the ship image. The band's height is
  `ShipDesignUi.ImageBandHeight`: the image scaled to the band's width, capped at 40% of the window's content
  height (the image then scales to the height). With Show Pic off, or before the image is built, the band shrinks
  to the Show Pic line. The image regenerates when Show Pic is turned back on.
- `DesignerColumnShares` is unchanged (the existing VisualFit test still holds); only its comment is updated.
- `ShipDesignUi.SplitSections` / `TallerHalfRows` (the two-half split of the former bottom band) are no longer
  used by the window. They and their test were left in place.

## Reorder (run 2)

- Not a cut. The Current Design list can now be reordered by drag and drop. Drag a row's name over the list: a
  line in the gap above or below the hovered row (top or bottom half) shows where it goes, and the row lands in
  that gap (`ShipDesignUi.DropIndex`, then `ShipDesignUi.MoveItem`; playtest fix 10 Dec 2026, see
  `playtest-fixes-20261210.md`). The rows in between shift by one.
  The ^/v buttons went on 28 Dec 2026 (Jon): dragging does it, and x sits next to Count. The name cell is now a
  selectable, so it has an id to drag from and drop onto. The drag preview shows the name, and the tooltip is held back during a drag.
- The order is already persisted, so no engine or Api change was needed. The window sends `SelectedComponents`
  in order as `ShipComponentCount`s. `TranslateSaveShipDesign` rebuilds the `List` in that order. `ShipDesign`
  serialises `Components` as that list, and `Clone` (opening a design) copies it in order.
- Tests: `ShipDesignUiTests.MoveItem_*` (move logic) and
  `ApiShipDesignTests.SaveShipDesign_keeps_a_drag_and_drop_reordered_component_list` (save, reorder, save, then
  check the server's list and the reopened clone).

## Notes

- The stale "Shown as 'Build energy' in the ship designer" remark on `ShipDesign.TotalBuildEnergy` was removed
  (approved one-line engine comment change).
- Fuel and other liquids can share one store type. Dropping the fuel's store from Cargo then also hides the
  non-fuel share of it. This is the same rule the cargo volume `_cvol` already used.
