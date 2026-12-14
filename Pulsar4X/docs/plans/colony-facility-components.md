# Colony facility components: detail, layout and scene

Status: Built 2026-12-14 on branch `colony-facilities`; side view (section 4) built 2026-12-14 on branch `colony-side-view`, and strikes from orbit now resolve on the colony's side cut. Focused tests pass, **not played**. Delete once played.

Ships are built from their components: `ShipSceneBuilder` turns the layout and each component's `Shape` zones into a SandSim scene, and the Component Designer draws a part in `ComponentDetailPreview`. Colonies get the same: their installed facility components have real footprints and shapes, a colony layout is built from them, that layout is a damage scene for future space-to-ground fire, and the colony window shows it.

## What was there

- A colony's installations are `ComponentInstance`s in the colony entity's `ComponentInstancesDB`, grouped by design in `ComponentsByDesign`. Each has a `SlotId` (`<design id>#<n>`, given by `ComponentInstancesDB.FreeSlotId`). There is no colony design and no layout.
- Facility templates are ComponentTemplates with `MountType` containing `PlanetInstallation` (basemod `installations.json`, `storage.json`, `energy.json`). They have Mass, Volume, HTK and ResourceCost formulas but, apart from the parts that also fit ships (fuel tank, asteroid miner, construction bay), **no `Shape` block** and no idea of footprint or height. Their volume is the structure, not the ground they cover (a 1 km² mine is 10 000 m³).
- `ShipSceneBuilder.Build` already accepts an entity with no ship design (a colony) and lays its components out as if they were a ship on a hull sized to their volume. It works, but the result looks like a ship, not a colony.
- The colony window (`Pulsar4X.Client`, engine-free) reads `EntitySnapshot` views from `GameProjector`; installations are an `InstallationsView` table in the Summary tab.

## Design

### 1. Facility detail: the `Site` block (data)

`ComponentShapeSpec` gets an optional `Site` block (`ShapeSite`). A shape with a Site is a ground installation: its plan is top-down, north up, and its envelope is sized from the ground it covers rather than from a cube of its volume.

| Field | Meaning |
| --- | --- |
| `Kind` | What the facility is, for the colony view's colours and ordering: `mine`, `industry`, `refinery`, `research`, `power`, `storage`, `fuel`, `habitat`, `admin`, `logistics`, `spaceport`, `shipyard`, `academy`, `survey`, `farm`, `launch`. Any other word is allowed and is drawn in the neutral colour. |
| `HeightM` | Height of the structure, metres. The plan area is `Volume / HeightM`. Default 10. |
| `AreaProperty` | Optional: a design property that is the plan area in m². It wins over `Volume / HeightM`. |

The plan's length over width is still `Envelope.Aspect`. `FacilityFootprints.Of(design, data)` gives the footprint (length, width, height, area) of a design; the designer preview uses the same rule on the live sliders. A design saved before this change has no "Ground Area" value and falls back to `Volume / HeightM`.

**Ground area.** Facility volumes are balance numbers, not buildings (a default Factory is about 8 m³, an Administrative Complex 330 m³), so `Volume / HeightM` gives silly footprints. Each basemod facility without an `Area` slider got a read-only **"Ground Area" (m²)** property (`GuiTextDisplay`) that follows its size slider, and its Site points `AreaProperty` at it; the mines and the solar farm use their existing `Area`. The warehouses and the fuel farm keep `Volume / HeightM` (their volume is real storage). Defaults:

| Template | Ground Area formula | Default |
| --- | --- | --- |
| factory / factory-site | Size x 10 / Size x 20 | 2 000 / 20 000 m² |
| refinery / refinery-site | Size x 1.5 / Size x 4 | 1 500 / 20 000 m² |
| research-lab | 4000 | 4 000 m² |
| admin-complex | Office Space x 2 | 2 000 m² |
| infrastructure / -site | Support Colonists x 2 / x 10 | 400 / 40 000 m² |
| logistics-office / -site | 300 / 5000 x (capacity / base)^0.75 | 300 / 5 000 m² |
| local-construction / -site | Level x 500 / x 4000 | 500 / 4 000 m² |
| shipyard | Slip Size^(2/3) x 12 | about 23 000 m² |
| launch-complex | sqrt(Max Tonnage) x 100 | about 31 600 m² |
| spaceport / prefab spaceport | Size x 0.5 / 2000 x (rate / 10)^0.75 | 50 000 / 2 000 m² |
| naval-academy | 8000 + Class Size x 1000 | 10 000 m² |
| farm-site | Size x 20 | 100 000 m² |
| survey stations (crust, mantle, seabed) | 1000 / 400 / 300 x Survey Speed | 2 000 / 4 000 / 3 000 m² |
| thermal, methalox, fission plants | Output x 300, Size x 600, Size x 500 | 22 500 / 3 000 / 37 500 m² |
| grid-battery | Mass / 500 | 2 000 m² |
| automine | Size x 40 | 200 m² |

Every basemod planet-only installation template (34 of them) got a hand-written `Shape` with a `Site` and a silhouette of 3–6 zones that reads as its type: mine head (open pit disc, headframe, spoil heap, conveyor), factory hall with sawtooth bays, refinery tank farm and towers, lab building with domes, city-hall-like administrative complex with a central court, habitat domes for infrastructure, warehouse sheds, spaceport pad and terminal, shipyard slip and gantry, fuel-farm tanks, power plant halls with cooling towers, solar panel rows, battery containers, survey rigs, farm fields. Facilities that store goods (warehouses, spaceport, fuel farm, prefab infrastructure) keep a contents zone for the stored goods block. Their zone resources are the template's own ResourceCost (space-crete and steel walls, copper and silicon plant), so the zone masses split the real cost. Walls are `shell` zones: the facility's structure and armour as far as a damage engine is concerned. The fallback for a facility template without a Shape is `ComponentShapes.Facility`: a building inside a perimeter wall, so a mod's facility still draws and still makes blocks.

The Component Designer's detail preview shows a facility top-down ("plan view, north up") at its ground footprint (e.g. a 1 km² mine is about 1.2 km x 0.8 km, its headframe tens of metres), with the height in the dimension readout.

### 2. `ColonyLayoutBuilder` and `ColonySceneBuilder` (GameEngine/Colonies/Layout)

- `ColonyLayoutBuilder.Build(ComponentInstancesDB, ModDataStore)` → `ColonyLayout`. Pure, deterministic. One **lot** per design. A lot is a grid of **cells**, each a copy of the facility at its real footprint. A lot shows at most `MaxCellsPerLot` (36) cells; beyond that each cell stands for several installations (`ColonyLayoutCell.SlotIds`, the instances dealt round-robin), so a colony with thousands of infrastructure sites is still 36 cells. Lots are ordered by kind then design id and packed in shelves (rows) into a strip about three times as long as it is wide, with a road gap between lots.
- `ColonySceneBuilder.Build` was a top-down plan slice; since the side view (section 4) it builds the side cut instead.
- The API does not depend on anything outside GameEngine and the damage contract, so `space-ground` can call `ColonySceneBuilder.Build(colony)` and map `ComponentDamage.SlotId` back through `ColonyLayout.Cells[*].SlotIds`.

### 3. Colony view (UI)

- `ColonyLayoutView` (Pulsar4X.Api) is projected for owned colonies only, cached per colony on a signature of (design id, count, operational count), so the per-tick cost is a dictionary walk. It carries lots (name, kind, count, operational, footprint, height, unit mass, cell rects) and each design's zones once (as fractions of the cell), not per cell.
- New **Layout** tab in the Colony window (`ColonyLayoutDisplay`), **Plan** view: the strip on a dark ground with a metre grid and scale bar; each lot framed and labelled "Mine x5"; cells drawn with their zone silhouettes (rect, shell, disc, bell as disc) in the kind's colour; wheel zooms about the cursor, drag pans, "Fit" resets. Zones are only drawn when a cell is at least 6 px; below that a cell is a plain rectangle, and below 1.5 px the lot is one rectangle. Hover a cell for the facility's name, count, operational, footprint, height and mass, and the zone under the cursor with its materials.

### 4. Side view (branch `colony-side-view`)

Ships are seen side-on as SandSim cross-sections; colonies now are too.

**Side elevation (data).** `ShapeZone` has an optional `Rise` block (`ZoneRise`): how the zone stands up over its plan's east-west span. `Base` and `Top` are fractions of the Site's `HeightM` above the ground (below 0 is underground), `WallM` the wall of the hollow forms (default: a Shell zone's plan rim, else 4 % of the zone's smaller side, 0.3–3 m).

| Form | Side-on |
| --- | --- |
| `Block` | a solid block, Base to Top (pads and fields are Blocks a few per cent high) |
| `Hall` | walls and a roof round a hollow (a rectangle shell): buildings, sheds, vertical tanks |
| `Sawtooth` | a hall to 70 % of the height under a row of 2–8 stepped north-light teeth |
| `Dome` | a hollow stepped half-ellipse, capped |
| `Tower` | a hollow cooling tower, pinched to 70 % at about two thirds of the height, open at the top |
| `Mast` | a lattice frame: two legs, a brace and a head (headframe, derrick, gantry, crane, pipe rack) |
| `Heap` | a stepped solid mound (spoil heap) |
| `Pit` | a benched hole -Base deep (each of 4 steps narrower), the zone's mass a layer on its floor |
| `Wall` | a post at each end of the zone (perimeter walls and fences) |

A zone without a Rise gets one from its plan (`FacilityElevations.RiseOf`): stored goods a block 0.8 high; a shell round the whole site a low wall (0.15); any other shell a hall; a disc or bell a dome; a rect a block, to the full height. Every zone of the 34 basemod ground installations has a hand-set Rise: the dedicated and mantle mines dig a pit 1.5 × their height deep (45 m and 68 m) beside a headframe mast and a spoil heap, the seabed mine a dredge pit, the launch complex a flame trench and a control bunker 20 % buried, the thermal and fission plants have cooling towers, the factory a sawtooth hall and a chimney, habitats domes, the shipyard gantries, the refinery tanks, a distillation column and a pipe rack. The shape editor's JSON and `DeepCopy` keep the Rise.

`FacilityElevation.Of(shape, footprint)` → pieces (zone, rectangle about the facility's middle, metres, hollow or not, wall), the ground it digs out (`Cuts`), its top and its bottom.

**Side cut.** `ColonySideCut.Of(ColonyLayout)` stands every lot up in one street west to east, in the plan's lot order, a road (the plan's road width) apart. A lot shows its columns (its front row); each column's copy stands for every installation of that column. X east centred on the street's middle, Y up, 0 the ground.

**Scene.** `ColonySceneBuilder.Build(colony)` / `Build(ColonySideCut, ModDataStore, CargoStorageDB?, sceneId, slotOf?)` → the colony's damage scene, slice `colony-side`: each column's pieces as blocks (the zone's blended material, its mass shared over its pieces by area and times the installations the column stands for, hollow pieces rectangle shells, a storage facility's goods a contents block), carrying the column's first installation's slot (or the one `slotOf` names). Under it the ground: `RegolithM` (4 m) of regolith on bedrock, at least `RockM` (12 m) and `RockUnderDigM` (8 m) below the deepest dig, `MarginM` (20 m) of open ground beyond each end, every cut dug out of it (`ground.regolith`, `ground.rock` slots, not installations). Geometry3D has a box per building block, as deep as its facility is wide. Strikes from orbit (`GroundStrike.Strike`, `ColonyStrikeSite`) come down onto this scene from above, one batch per strike; see [space-to-ground-combat.md](space-to-ground-combat.md).

**Big blocks, coarse cells.** The quickstart colony is a 5,485 × 113 m cut of 291 blocks. Its cell hint is the longer side / 1024 (at least 0.5 m). SandSim takes `min(hint, 0.15 m)` unless `sand.cellM` is set, then coarsens to its `sand.maxCells` budget (250,000), about 1.6 m cells here, and refines up to `maxRung` 4 (16×, about 0.1 m) along each hit's corridor (`fineCorridorProjectileWidths`), so a whole colony costs about what one building did. Measured (Debug, one thread): a 2 GJ rod on the warehouse 0.74–0.76 s, a railgun slug 1.32–1.41 s; the same quickstart strike on the Warehouse and City Hall (`GroundStrike.Strike`, three runs) took 2.07 / 1.15 / 0.92 s on two per-building sites before and 1.63 / 1.05 / 0.79 s on the one cut after.

**Views.** `ColonyLayoutView.Side` (`ColonySideView`): the cut's length, top, bottom, regolith and ground depth, and per lot its plan lot's index, span, columns (centre, units), pieces and cuts about the column's centre. The Layout tab has a **Plan / Side** toggle: Side draws the street on regolith over bedrock, pits dug in, each column's pieces (halls as walls) in the kind's zone colours, labels, metre grid and scale bar; wheel zoom, drag pan, Fit; hover a column for the facility tooltip and the zone under the mouse (`ColonyLayoutMath.FitSide`, `HitTestSide`, `PieceAt`). The Component Designer's detail preview has the same **Plan / Side** toggle for a facility: Side draws its elevation on a band of ground, east to the right, and hovering a piece gives the zone tooltip and its form.

## Tests

`Pulsar4X.Tests/Colonies/`: `ColonyFacilityShapesTests` (every ground installation has a valid Site shape of its own resources, kinds, JSON round trip, footprint rule, fallback; every basemod zone has a Rise and stands up inside its length, pieces below ground stand in dug holes, the mine's pit is benched, derived rises, the Rise survives the editor JSON), `ColonyLayoutTests` (quickstart colony: lots, cells, aggregation over 36 cells and over the side cut's columns, the side-cut scene: one street, columns inside their lots weighing the installations, no block in the ground, the pit dug, hash stable; view zones, side view and signature, projector owner-only and cached, designer ground area), `ColonyLayoutMathTests` (fit, zoom about the mouse, hit tests, tooltip, grid step, side fit and hit test). `Pulsar4X.Tests/Weapons/GroundStrikeTests` covers the strike site on the side cut and its SandSim timing. `ComponentShapeEditorLogicTests.Patch_InsertsAShapeAfterResourceCost_WhereThereIsNone` now strips the warehouse's new Shape before patching, since no basemod template is without a Shape any more.

## Not done / open questions for Jon

1. **Real positions.** The strip is an abstract, deterministic layout, not a map of the body's surface. Should lots ever be placed by the player, or by terrain/latitude?
2. **Cell aggregation.** Above 36 installations a cell stands for several. Damage to such a cell lands on its first installation's SlotId; spreading it over `SlotIds` is for the bombardment applier (`space-ground`). Is "a hit cell damages all installations it stands for" the wanted rule?
3. **Hardening.** Walls are plain space-crete/steel shells. A piece can now be buried (a Rise with a negative Base, as the launch complex's control bunker), but there is no earth cover over it and no way for a player to choose it.
4. **Atmosphere.** The side cut has ground (done) but no air; SandSim's `air` was not tried, for cost. There is no gravity in the scene either, so loose regolith and debris do not fall.
5. **Ship parts installed on a colony** (sensors, reactors, fuel tanks that are also planet installations) use their ship shapes and a cube footprint.
6. `ShipSceneBuilder.Build(colony)` still makes the old ship-like scene. Left as is so `space-ground` is not broken; once it uses `ColonySceneBuilder`, the no-design branch of `ShipSceneBuilder` could go.
7. Kinds, silhouettes, heights (3–60 m) and the Ground Area formulas are a first pass by eye. Should Ground Area feed anything else (land use, a colony's available area)?
8. `ColonyHexMapDB` / `ColonyHexMapProcessor` (an older hex map for colonies) exist and are unrelated; the strip does not use them. Should the two be joined or the hex map dropped?
9. The Layout tab (both views) and the designer's Side view are not play-tested.
10. **Side cut.** It shows each lot's front row only, every lot in one street; the rows behind are hidden and their installations stand behind the front column's copy (a hit on a column damages the installation it was aimed at, or else the column's first). Should the cut be a real section through the plan instead (one line north-south through the strip), or the street kept?
11. **Rises.** The 165 basemod zone rises are a first pass by eye from the plan zones (pit depths 1.5 × height, the chimney and stacks 1.3–1.6 × the site height). Pits go only 45–68 m deep because the whole cut gets as deep as its deepest dig (grid cost). Overlapping plan zones (the north and south cooling towers, the two gantries) stand in the same place side-on.
12. **Cell size.** The scene asks for coarse cells (longer side / 1024), but the SandSim plugin caps the hint at 0.15 m and only its `sand.maxCells` budget makes the grid coarse. Engine options are global (`GameSettings.DamageEngineOptions`), not per scene; a colony-specific coarser base cell would need either a per-request option in the damage contract or a plugin change that trusts a large hint.
