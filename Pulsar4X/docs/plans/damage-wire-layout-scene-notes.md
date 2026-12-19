# Damage: layout and shapes wired into the scene — notes

2026-12-12. Branch `damage/wire-layout-scene`. Wires the ship layout (`GameEngine/Ships/Layout`) and the component shapes and materials (`GameEngine/Ships/Shapes`) into `ShipDesign` and `ShipSceneBuilder`, replacing the interim cube rows. Parent: [damage-core-contract-notes.md](damage-core-contract-notes.md), [damage-system.md](damage-system.md).

## As built

- **`ShipDesign`**: `Layout` (`ShipLayout`, saved with the design, null for designs from data, new designs and old saves), `LayoutVersion` (read from the layout, 0 with none), `LayoutStyleId` (a `LayoutStylePresets` id; null or unknown = default style), `HullDiameterM` (null = worked out). `GetOrCreateLayout(data)` returns the saved layout while it places exactly the design's slots (same ids, same component designs), else lays out again with the old one as `previous` and saves the result. `Relayout(data)` always lays out again. `Clone` carries layout, style and diameter (same components, same slot ids).
- **`ShipDesignLayout`** (`GameEngine/Ships`): the bridge from designs to `LayoutSlotInput`, so the layout code stays free of designs.
  - Slot ids `r<row>.<n>:<component design id>` (`ShipFactory.SlotIdFor`), the ids live components carry.
  - Category from attributes, first match: thrust or warp drive → Engines; beam or generic weapon → Weapons; sensor receiver → Sensors; solar → Solar; power plant or energy generation → Reactor; officer slots → Bridge; crew quarters → Crew; cargo storage → Fuel (`fuel-storage`) or Cargo; else Other.
  - Mount kind: sensors always `Surface`; a warp drive without thrust `Internal`; a template Shape's Exposure `Internal` → Internal, `External` (crosses the hull) → Straddle, `Surface` (mounted outside) → External; no Shape → `Auto`.
  - `AspectHint` = Shape envelope aspect (else `ComponentDesign.AspectRatio`); `PreferredLengthM` null (the spec has no length); faces from `Placement.Faces`; clear arc half angle = `ClearArcDeg / 2`, direction "outward from the placed face", default range.
  - Volume = `VolumePerUnit`, at least 1e-3 m³.
  - Hull: `LayoutHullInput(D, null, armour mm / 1000)`, D = `HullDiameterM` or cbrt(4 V / (π × style aspect)), at least 1 m, so slice depth π D / 4 matches the damage slice.
  - `Solve` pins again every slot pinned in `previous`, so pinned slots keep their rect.
- **`ShipSceneBuilder`**: layout = the design's while it places every live part; a ship with parts the design does not place (refit, old save fallback ids) gets a layout of its own live parts with the design's as previous; an entity without a design one on a hull sized to its parts. Each placed live component is cut into its shape's zones (`ShipDesignLayout.ShapeOf`: template Shape; storage without one gets `ComponentShapes.Tank`; else `ComponentShapes.Default`), turned by the placement rotation. Zone masses from `ZoneMassNormalizer`, scaled so the component's blocks sum to `MassPerUnit`. Zone material: the blend of its resources that have a PartMat profile (`MaterialTable.ForZone`), else the old generic `component:<id>`. Rect → Rectangle, Shell → RectangleShell (thickness × smaller envelope side), Disc → Circle. Bonds map one to one.
- **Contents**: a zone with `Contents` in a component with `CargoStorageAtb` gets a second, `Loose` block of the ship's stored goods for that store type, share = component capacity / store capacity, material the mass blend of the goods (`MaterialTable.ContentsProfileOf`). Tank shell and contents are separate blocks, so mixture ids never reach the structure path. Empty tank: no contents block.
- **`MaterialTable.ContentsProfileOf`**: PartMat resource → its profile; `methalox` = methane:lox 1:3.333 by mass, `hydrolox` = lh2:lox 2.7:1 by volume (0.144:0.856 by mass); `xenon-propellant`, `argon-propellant` handbook liquid values at the cargo density (`ContentsMaterials`); anything else `contents:<id>`, loose bulk at the cargo density. Never throws.
- **Shapes `MaterialProfile`** gains `TensileStrength` (PartMat MPa × 1e6, at least the yield, 0 for fluids), `Reflectivity` (`PhotonReflectivityPeak`), `Elasticity`; blends take them by volume fraction. `DamageMaterials.FromShape` converts (Brinell = UTS / 3.45 MPa).
- **Armour**: four plates (`armor.fore/aft/port/starboard`) lining the inside of the armour outline's bounding box, thickness = belt thickness. Keys now `armor:<resource id>` so the handbook armour profile never clashes with the same resource's PartMat profile inside a component.
- **Scene**: slice depth `ShipLayout.SliceDepthM`, outline the layout's armour outline, slice size twice the largest |x| and |y| of outline and blocks (centred on the origin). `LayoutVersion` from the layout. `Geometry3D`: one box per non-armour block (Z ±depth/2), one plate per outline edge. Hash adds style id, layout version and outline vertices.
- **Save fix**: `LayoutGeometry` derived properties are `[JsonIgnore]` and `Polygon2`'s constructor is `[JsonConstructor]`; the save walked `RectM.MirroredY` for ever.

## Defaults chosen without asking

1. Hull diameter from volume and style aspect when the design sets none.
2. Shape `External` = layout `Straddle`, Shape `Surface` = layout `External` (the shape doc's meanings, not the words).
3. Sensors forced `Surface` even though `passive-sensor`'s Shape says External.
4. Warp drives: category Engines, mount Internal.
5. Armour as four bounding-box plates (simple engine is rectangle-based); the chamfers live only in the outline and the 3D plates.
6. Fuel and cargo in the tanks add mass to their slot (the simple engine's slot mass), so a full tank soaks more.
7. Clone keeps the layout.

## Open questions

1. **Hull diameter**: there is no hull object on `ShipDesign`. Should the designer set `HullDiameterM`, or should it come from a hull component / armour profile?
2. **Stored goods change the hash**: fuel burnt between hits changes the contents mass, so the scene hash changes and an engine's saved blob is dropped. Quantise contents, leave contents out of the hash, or keep it? **Answered 2026-12-12** (`damage/replay-viewer`): contents are left out of the hash, see [damage-replay-viewer-notes.md](damage-replay-viewer-notes.md).
3. **Mixture and noble-gas data in code** (`ContentsMaterials`). Better in basemod: PartMat entries for xenon and argon, and a PartMat mix (parts by mass) on methalox and hydrolox. Not done: outside this task's files.
4. **`GetOrCreateLayout` writes the design** during damage resolution. Two systems resolving at once give the same layout (deterministic) so the race is harmless, but a layout made at design save time would be cleaner. Where should the designer call `Relayout`? Answered: see [damage-designer-layout-ui-notes.md](damage-designer-layout-ui-notes.md).
5. **Spaced armour skin** (`SpacedArmorOutlineM`) has no blocks. Add a thin plate set, or leave it to 3D engines?
6. **Pinning** has no API beyond editing `Layout.Slots[i].Pinned`; the designer UI will need one. Answered: see [damage-designer-layout-ui-notes.md](damage-designer-layout-ui-notes.md).
7. **Clear arcs**: `ClearArcDeg` becomes a cone outward from the placed face with the default range. Is a 120° sensor arc meant as the full or the half angle? Taken as full.
8. **Zone ellipses** (`Disc`) are blocks of shape Circle with radius half the smaller side, so a long disc zone is a circle, not an ellipse. Engine nozzle bells (`Bell`) are drawn as a bell but become the same Circle block.
9. **Refit ships** lay out their own parts on every hit (not cached), and their layout version is the design's + 1.
10. **Components' reflectivity** now comes from PartMat `PhotonReflectivityPeak`, whose default 0.85 applies to every PartMat that leaves it out (most). The simple engine reads reflectivity only from armour, so nothing changes yet.

## Outside the stated boundaries

- `Pulsar4X.Tests/Damage/DamageGameTests.cs`: one assertion now compares distinct slot ids (a zoned component has several blocks; the scene contract allows it).
- `GameEngine/Ships/Layout/LayoutGeometry.cs` (inside `Ships/`): JSON attributes only.
- `docs/plans/damage-core-contract-notes.md`: scene-builder section and question 4 point here.
