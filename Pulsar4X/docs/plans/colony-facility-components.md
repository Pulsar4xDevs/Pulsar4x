# Colony facility components: detail, layout and scene

Status: Built 2026-12-14 on branch `colony-facilities`, focused tests pass, **not played**. Delete once played and once the `space-ground` branch has hooked the scene into bombardment.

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
- `ColonySceneBuilder.Build(Entity colony)` / `Build(ColonyLayout, ComponentInstancesDB, ModDataStore)` → the same `ShipScene` contract SandSim takes. Frame: +X east along the strip, +Y north, +Z up, origin the strip centre on the ground. One plan slice, `DepthM` the tallest facility. Each cell is cut into its zones exactly as a ship component is (`ShipSceneBuilder` zone code, now `internal`), with the SlotId of the cell's first installation. A cell's block masses are the design's mass times the installations the cell stands for. No armour ring: the "armour" of a facility is its wall zones. `Geometry3D` has a box per block standing on the ground (Z 0 to the facility's height), for engines that fire from above. `SceneHash` covers the structure (lots, cells, blocks, materials), not health.
- The API does not depend on anything outside GameEngine and the damage contract, so `space-ground` can call `ColonySceneBuilder.Build(colony)` and map `ComponentDamage.SlotId` back through `ColonyLayout.Cells[*].SlotIds`.

### 3. Colony view (UI)

- `ColonyLayoutView` (Pulsar4X.Api) is projected for owned colonies only, cached per colony on a signature of (design id, count, operational count), so the per-tick cost is a dictionary walk. It carries lots (name, kind, count, operational, footprint, height, unit mass, cell rects) and each design's zones once (as fractions of the cell), not per cell.
- New **Layout** tab in the Colony window (`ColonyLayoutDisplay`): the strip on a dark ground with a metre grid and scale bar; each lot framed and labelled "Mine x5"; cells drawn with their zone silhouettes (rect, shell, disc, bell as disc) in the kind's colour; wheel zooms about the cursor, drag pans, "Fit" resets. Zones are only drawn when a cell is at least 6 px; below that a cell is a plain rectangle, and below 1.5 px the lot is one rectangle. Hover a cell for the facility's name, count, operational, footprint, height and mass, and the zone under the cursor with its materials.

## Tests

`Pulsar4X.Tests/Colonies/`: `ColonyFacilityShapesTests` (every ground installation has a valid Site shape of its own resources, kinds, JSON round trip, footprint rule, fallback), `ColonyLayoutTests` (quickstart colony: lots, cells, aggregation over 36 cells, scene blocks inside cells and weighing the installations, hash stable, boxes on the ground, view zones and signature, projector owner-only and cached, designer ground area), `ColonyLayoutMathTests` (fit, zoom about the mouse, hit tests, tooltip, grid step). `ComponentShapeEditorLogicTests.Patch_InsertsAShapeAfterResourceCost_WhereThereIsNone` now strips the warehouse's new Shape before patching, since no basemod template is without a Shape any more.

## Not done / open questions for Jon

1. **Real positions.** The strip is an abstract, deterministic layout, not a map of the body's surface. Should lots ever be placed by the player, or by terrain/latitude?
2. **Cell aggregation.** Above 36 installations a cell stands for several. Damage to such a cell lands on its first installation's SlotId; spreading it over `SlotIds` is for the bombardment applier (`space-ground`). Is "a hit cell damages all installations it stands for" the wanted rule?
3. **Hardening.** Walls are plain space-crete/steel shells. A bunkered or buried facility (earth cover, a `DepthM` below ground) is not modelled; a later `Site.BuriedM` could add a regolith block.
4. **Ground and atmosphere.** No ground block and no atmosphere in the scene; SandSim sees buildings standing on nothing.
5. **Ship parts installed on a colony** (sensors, reactors, fuel tanks that are also planet installations) use their ship shapes and a cube footprint.
6. `ShipSceneBuilder.Build(colony)` still makes the old ship-like scene. Left as is so `space-ground` is not broken; once it uses `ColonySceneBuilder`, the no-design branch of `ShipSceneBuilder` could go.
7. Kinds, silhouettes, heights (3–60 m) and the Ground Area formulas are a first pass by eye. Should Ground Area feed anything else (land use, a colony's available area)?
8. `ColonyHexMapDB` / `ColonyHexMapProcessor` (an older hex map for colonies) exist and are unrelated; the strip does not use them. Should the two be joined or the hex map dropped?
9. The Layout tab is not play-tested.
