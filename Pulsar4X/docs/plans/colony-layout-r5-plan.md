# Colony layouts, round 3: terrain and reserved facility complexes

Plan for burn item 64, based on DevBranch `c848a90ef`. Status: built; where the text below differs from Decisions 7-11 at the end, those are what was built (packed further complexes and lazily made layouts were removed in round 5). What is left is in `docs/agent-notes.md` under "Colony layout round 5".

## Agreed direction

- Colonies read rivers, lakes, coasts and steep ground from the planet's terrain. Lots turn to follow contours and roads curve along them.
- Each additional copy of a facility goes where the terrain suits it. It does not extend its existing lot into neighbouring ground.
- The spaceport, runway, airport and shipyard are one complex. We reserve its whole plot, including room for upgrades.
- The station gantry turns with the station. Launches stay limited to pinned colonies.

## What exists today

| Area | Current behaviour |
|---|---|
| Engine layout | `ColonyLayoutBuilder.Grow` (`GameEngine/Colonies/Layout/ColonyLayout.cs`) grows out from the spaceport. One lot holds up to 36 drawn cells of one design, and more copies are aggregated into those cells. Lots and L-shaped roads are axis-aligned. Shipyards go east of the spaceport in a hard-coded lane. Adding copies resizes the lot and can overlap neighbours. Nothing is saved; every consumer rebuilds the layout from installed components. |
| Colony site | `ColonySites` stores latitude and longitude on `ColonyInfoDB`. `OceanShores` picks coastal sites on ocean worlds. |
| Planetary surface | `BodySurfaces.SurfaceFor` returns `BodySurface`: broad height, land and sea, and climate. Its detail is no finer than about 100 km. |
| Local terrain | `BattleTerrainMaker` generates the local 6 × 4 km map in 50 m cells: hills, a river or lake (or both, or neither), lava or frozen water, and its own roads, bridges and fords. The colony is centred on `CrestM`. |
| Runway | `ColonyGroundPatch` draws a 600 × 30 m east–west runway 45 m north of the colony's bounds when the spaceport uses `SpaceportStyle.Runway`. `SystemMapRendering` always gives ferries an eastward runway direction. |
| Airport | There is no separate airport facility. The **Airfield** template (`installations.json`, `AirfieldAtb`) is our airport. Its shape already contains its own runway, hangars, control tower and stands. |
| Spaceport and shipyard | `spaceport` in `storage.json`; the Prefab Spaceport and `shipyard` in `installations.json`. The site-built Spaceport includes the old Launch Pad (merged in `b47c687dd`). `ColonyLayoutBuilder.IsShipyard` recognises ship assembly industry. `FacilityFootprints` computes sizes. |
| Upgrades | `FacilityUpgrade.TrySwap` replaces a facility with another design of the same template. It adds the new instance before removing the old one, and rolls back if the swap fails. |
| Launch rendering | `ShipBuildScene.YardOf` takes the lot listed after the first spaceport as the shipyard. `PlanetaryTrafficLayer` draws the cradle east–west and launches through `HullLaunchFlight`. `SpaceportFerryFlight` lands shuttles on the runway. |
| Combat and damage | `InteriorMaps.OfColony` makes one room per lot and carries axis-aligned roads. `GroundArmies.Contact` generates open-field battle terrain without colony buildings. `ColonyImpact`, `ColonySite3D`, `ColonyStrikeSite`, `ColonySceneBuilder` and `ColonySideCut` rebuild the layout independently. |

## Earlier terrain-aware placement

The earlier code is `ColonyGroundPatchBuilder.SiteFit` in `Pulsar4X.Client/Rendering/ColonyGroundFit.cs`, added on 29 Dec 2026 in `9c56a30ac` (`feat/colony-battle-terrain`, merged the same day in `ca14f39f9`). It builds on the colony ground patch added that day in `841f08e42`.

- It ran only on the client, after the engine had laid out the colony. A cell on or near water (3 m bank margin), or on ground steeper than 0.18, moved by itself to the nearest dry, flat spot clear of other pads and ground roads, without crossing water to get there.
- The runway could move north, east, west or south but always stayed east–west.
- It drew a separate set of streets around and between the lots and linked the ground's roads to them.
- If it found no better place, the facility stayed where it was, even on water.

It was **never removed**. At `c848a90ef`, `ColonyGroundPatch.Build` still calls it. It was deliberately client-only, so the engine layout, the 2D Layout tab, sieges and damage scenes never received the moved positions. Item 64's rounds 1 and 2 (`b5e384e9c`, `af3a4a92e`) then added separate engine roads and layouts without terrain. The engine's synthetic `ColonyRiver` is passed only by tests and previews, and the engine shifts that river east if it would cross the spaceport. This explains why the colony follows the terrain only in part.

Colony siting is a separate, earlier feature: `c7b477d49` (17 Dec) keeps picked colony sites out of the sea, and `7d12e402b` (29 Dec) puts them on ocean shores. Both remain.

**Reuse:** the slope limits (0.18 for pads, 0.03 for runways), the bank margin, full-footprint sampling, the underlying battle terrain, pad levelling in `GroundGrid`, and the tests in `ColonyGroundPatchTests`. Move placement decisions into the engine and retire the client's relocation and duplicate streets.

## One terrain source

Add an engine service, `ColonyTerrain`, keyed to the colony's fixed site. It wraps `BattleTerrain.Generate` and retains the river centrelines and widths that `BattleTerrainMaker` currently discards, plus lake, sea, frozen-water and lava masks. Placement, the 2D tab, the 3D view and combat all read this service.

- Use one fixed transform from the colony frame (origin at the colony site, +X east, +Y north) to terrain coordinates. Stop assuming the spaceport's centre is the origin.
- Terrain never moves to suit a building. Remove the synthetic river and its fallback shift.
- The buildable area stays within the saved terrain map, inset from its edge.
- If a mod has no local terrain, use flat dry ground through the same rules. Orbital stations do not get a surface layout.
- Save the base terrain with the colony so later generator or mod changes cannot put saved buildings in water.
- Grade only built pads for display. Do not use graded or faded display heights for placement. The client currently fades terrain toward the edge of its patch as the colony grows; keep the faded edge outside all built land.

## Facility complexes

### Data definition

Add a moddable `FacilityComplexBlueprint` collection to `ModDataStore`, with stock definitions in the base mod. Each definition contains:

- Members matched by template id, with a fallback to facility kind. Mod validation rejects ambiguous matches.
- For each member: an envelope in the complex's local frame, maximum footprint, allowed slope, and the members it must adjoin.
- How many copies of each role the complex holds.
- Alternative arrangements, including mirrored ones, that preserve the adjacency rules.
- Boundary, gates, internal service roads and taxiways, clearance zones, terrain preferences, and preferred distance from other complex types.
- A compact variant for constrained sites.

The engine resolves the definition into one rotated, optionally mirrored unit. The reserved boundary is the union of its member envelopes, internal ways and clearance zones, including enclosed gaps. This fits uneven ground better than one bounding rectangle.

### Spaceport complex

```text
approach zone     shared runway along the long axis      approach zone
                taxiway             taxiway
       spaceport + launch pads       airport (Airfield)
                |
             shipyards
```

- **Runway:** starts at 600 × 30 m and can grow to 900 × 45 m. The spaceport and airport share it. Both stand directly beside it and connect by short taxiways.
- **Airport:** the existing Airfield. Inside a complex it draws only its terminal, hangars, tower, stands and apron, joined to the shared runway. Keep its aircraft capacity and other game rules.
- **Shipyard:** directly beside the spaceport, on the side away from the runway, with a reserved service road for moving hulls to the launch pads. Reserve a primary shipyard and one expansion shipyard.
- **Launch pads:** on the outer part of the spaceport, clear of the runway and its approach zones. Each stores a downrange direction leading away from the runway. Use this stored direction instead of deriving one from the pad and shipyard positions.
- **Approach zones:** extend 300 m beyond each end of the longest runway and widen outward. Keep buildings, launch pads and unrelated roads out of these reserved zones.
- **Orientation:** try 16 headings for each arrangement. Align the runway with the flattest long axis and favour water or open ground beyond the runway ends.

Reserve the first spaceport complex when a surface colony is founded, before any other facility is placed. This avoids rearranging the colony if a shipyard or airfield is built before the spaceport.

### Reserved sizes

Size each envelope for a declared upgrade tier and check those sizes against `FacilityFootprints` during mod validation. The reserved size is fixed when the complex is placed.

Reserving the theoretical maximum would take too much land. A 4-pad default Spaceport is about 316 × 158 m; a Spaceport with 40 pads at the maximum payload class is about 1,990 × 995 m. The whole battle map is 6 × 4 km. Other maxima are about 930 × 232 m for an Airfield (including its own runway) and 362 × 121 m for a Shipyard. A default mine is about 1,225 × 816 m, so mines will also limit large colonies.

| Member | Proposed reserved size |
|---|---|
| Spaceport | About 640 × 320 m, enough for 4 pads at maximum payload or 8 pads at default payload (about 436 × 218 m) |
| Airport | One maximum-size Airfield envelope, reduced by the runway it no longer duplicates |
| Shipyards | Two envelopes of about 370 × 130 m, each fitting a maximum stock shipyard |

An upgraded facility grows inside its own envelope from a fixed anchor, such as the edge facing the runway.

### Lifecycle

- **Partial complex:** draw only installed facilities and the roads leading to them. Show other reserved ground as a faint outline in the owner's Layout tab and as natural ground in 3D. Draw the shared runway when a Runway-style spaceport or an Airfield exists. Switching between Runway and Catch Tower styles changes only the drawing; the runway land stays reserved. An Airfield always keeps the shared runway. Any member of a further complex reserves that whole complex when it is first placed.
- **Upgrade:** check the new footprint before queueing and again when the swap starts. Map the old instance id to the new one in the same plot as part of the swap. A failed swap restores the old mapping. An upgrade that does not fit is refused before resources are spent, and the message suggests building another complex. Never shrink buildings silently.
- **More copies:** fill the next free matching envelope in the existing complex in a fixed order. When full, create another complex of the same type at the best remaining terrain site, with the same adjacency rules.
- **Removal and damage:** a removed facility frees its member slot for another member of that role. A disabled or damaged facility that is still installed keeps its slot. A complex keeps its reservation while any member remains. Release a secondary complex's reservation when its last member is gone and nothing is queued there. Keep the founding spaceport reservation.
- **Queueing:** reserve and check a plot when construction is accepted, before spending. Cancelling releases only that claim. Instant installation and starting scenarios use the same allocation function.
- **No room:** search the entire usable terrain in all orientations and mirrored arrangements. Then try the definition's compact variant, which holds fewer copies but still reserves room to upgrade them. If nothing fits, refuse construction and show the reason. Never overlap water, another plot or a road, and never move existing lots. If a starting scenario or generator cannot place a facility, report an error rather than dropping it silently.

### Other complexes

| Complex | Members and placement |
|---|---|
| Mining | Land mines, crust survey and a smelter toward the outskirts on firm ground. Seabed mines are an explicit offshore exception: a platform in ocean water, with a small dry shore terminal for its road. |
| Industry park | Factories, refineries, construction yards, fuel and storage on broad flat ground, buffered from housing. |
| Military base | Ground training base, naval academy and ground defences on slightly raised dry ground at the outskirts, with one main gate. |
| Housing district | Separate housing lots and a local admin or research lot on gentle ground, near the centre and clear of launch corridors. Lots follow the contours. |
| Farming and water | Farms on low, gentle ground; water works on dry banks near fresh water. |

Build the spaceport complex first. The same data format then covers the others. Unassigned and modded facilities remain standalone lots, each reserving its own declared upgrade footprint.

### New copies

Each copy gets its own lot. In the spaceport complex it fills the next matching reserved envelope, because those members need to stay together. Elsewhere, choose by terrain first: a copy can take a suitable reserved slot in an existing district or start a new district where the terrain is better.

Score candidate sites by terrain suitability, then road cost. Add only a small preference for related facilities nearby. Keep a saved placement for every copy; for very large colonies, simplify distant buildings in the renderer rather than merging copies into a grid.

## Terrain-aware placement and roads

1. **Reject** any candidate whose full rotated footprint and bank margin touch water, frozen water, lava, another reservation, an existing road or a clearance zone. Use the same shoreline for placement and drawing, derived from the retained water geometry, and check the whole polygon so narrow water cannot fall between sample points.
2. **Reject** slopes above 0.18 for buildings and 0.03 for runways. Check local slope as well as the difference across the whole pad, using unfaded base terrain.
3. **Orient** each lot along the local contour. Also try offsets of ±15° and the other axis. On nearly flat ground, face the nearest road with a small seeded variation. The entrance faces the connecting road.
4. **Choose** among candidates generated in a fixed order around the existing colony and along its roads. Try to route a road for the best candidates; reject any candidate without a valid road. Commit the plot and its road together.
5. **Route roads** with a deterministic cost search, extending `GroundPaths` and the costs used by `BattleTerrainMaker.Roads`. Penalise climbing across slopes, avoid buildings and other reserved plots, and favour existing roads.
6. **Smooth** the route into curves and recheck the full width of the curve. If smoothing hits an obstacle, reduce the smoothing or keep the valid unsmoothed path.
7. **Bridges:** reuse an existing bridge when nearby, otherwise prefer a short dry detour. Make each bridge a straight deck between two dry banks, crossing as close to perpendicular as practical. Do not route roads through lakes, sea or lava.

### Roads between complexes

- Each complex has one or more gates defined in its data. Outside roads end at a gate; only the complex's internal roads and taxiways enter its reserved plot.
- Connect new complexes to the nearest suitable point on the connected network. Public roads go around other complexes and never cross runways or launch corridors.
- Roads between major complexes are wider than local branches. Join the network to the terrain's regional roads at the colony edge, route those regional roads around reserved plots, and remove cut-off stubs.
- Every built entrance must reach the main network.

### Stability

Existing lots, complexes, reservations and roads never move when anything is added, upgraded or removed. Keep a removed standalone facility's plot and road available for reuse by a later standalone facility that fits. Convert development saves once; we do not need save compatibility.

## Saving, determinism and multiplayer

- Add `ColonyLayoutDB` to each surface colony: generator version, terrain snapshot, coordinate frame, complexes (definition id, transform, mirror flag, variant), plots (status, installation `UniqueID`, reserved envelope, actual footprint), clearance zones, and roads with bridges.
- Key installations by `ComponentInstance.UniqueID`, not only `SlotId`, because freed slot ids are reused.
- Update the saved layout inside the simulation when facilities are installed, upgraded or removed, including starting colonies. Views only read it. Include a layout revision in the view cache.
- Seed variation from the game seed, colony id and a saved allocation counter. Use fixed candidate orders and tie-breaking, independent of dictionary order, wall time and the client.
- NPC colonies, generated colonies and every human player's colonies call the same engine functions. NPC construction checks for a plot before building and is refused under the same conditions.
- In multiplayer the host owns the layout and sends the saved result to clients. Clients never recompute placement. Keep existing visibility rules: the owner receives full terrain and reserved outlines; other players receive only what they are already allowed to see.
- Changing a colony's owner keeps its layout.

## Sieges, battles and other consumers

- `InteriorMaps.OfColony` creates rooms only for built facilities and carries their angles. Keep each room inside its rotated footprint so roads no longer run under rooms. Reserved empty plots create no rooms, doors, cover or objectives.
- Give every built room an entrance connected through the road network, instead of relying on nearby axis-aligned rooms to have doors between them. Keep airlock rules for worlds without breathable air.
- `ColonyRuins` and active sieges keep a snapshot. Match saved room damage by plot id.
- For a field battle at a colony, start from the saved colony terrain and apply the colony to a copy: buildings become obstacles and cover, and colony roads and bridges join the terrain's roads. Reserved empty ground, runways and approaches remain open and walkable. A landing at a colony uses the same saved terrain instead of generating a different coastline.
- Battles away from colonies keep generating terrain as now.
- Impact, strike and 3D site scenes read the saved layout and rotated footprints. The side-on view can remain a schematic line of built facilities taken from the same saved data.

## Station gantry rotation

`PlanetaryTrafficLayer.DrawStationCradle` currently fixes forward, side and up to the map axes. Derive the gantry's basis from the station's drawn heading, as `ShipIcon.FerryToWorld` already does. That heading is the smoothed `ShipAttitude` result, so the gantry matches the station while it turns.

- Rotate the cradle, hull, components, clamps, lights and connecting truss together.
- Use the same heading in each frame as the station model, with the existing default heading if none is available.
- This is visual only, with no saved state and no orbit changes. Keep launches limited to pinned colonies.

## Overlaps to resolve

1. **Two placers:** `ColonyLayoutBuilder` places lots, then the client `SiteFit` moves some cells and the runway. Other views show the unmoved positions.
2. **Two river models:** the engine's synthetic straight `ColonyRiver`, and the curved rivers, lakes and coasts from `BattleTerrainMaker`. The planetary `BodySurface` has its own broad coastline; saved local terrain should be authoritative inside the colony.
3. **Separate road networks:** engine colony roads, client ring streets and links, and battle-terrain roads. `LandRoutes` separately handles army travel between colonies over the planet and should remain the strategic layer.
4. **Duplicate runways:** the client draws a spaceport runway, and each Airfield shape draws its own. The client runway also moves as the colony's outer bounds grow.
5. **Hard-coded shipyard positions:** the yard lane in `Grow` and the list-order lookup in `ShipBuildScene.YardOf` duplicate placement rules. The lookup can choose a non-shipyard when there is no shipyard.
6. **Separate battle terrain generation:** `GameProjector.ToColonyGroundView` and `GroundArmies.Contact` generate terrain independently. Landing and pursuit battles can get different terrain at the same place.
7. **Independent layout rebuilds:** layout views, sieges, interior projection, impact, strikes and damage scenes each call `Build`. Replace these with reads from the saved layout.
8. **Launch pads:** `LaunchComplexProcessor` tracks launch pads as simulation objects. Give those existing pads stored positions in the complex rather than adding another launch system.

Retire the redundant placement and road code as part of this work.

## Build slices

Run the slices in this order. Kepler is not needed. Each slice runs its focused tests and FastCheck.

| # | Slice | Runner | Deliverable and tests |
|---|---|---|---|
| 1 | Station gantry rotation | Uxie | Rotate the whole station cradle with the station. Test 0°, 45°, 90°, 180° and 270°, a turn in progress, and the default heading, extending `ShipBuildSceneTests`. |
| 2 | Shared terrain and saved layout | Progex | Add `ColonyTerrain`, `ColonyLayoutDB`, rotated rectangles and road polylines. Test determinism, save/load, cloning, coordinate transforms and missing terrain. |
| 3 | Complex definitions and reservation | Progex | Add complex data, founding reservation, partial building, atomic upgrades, expansion, cancellation and no-room handling, starting with the spaceport complex. |
| 4 | Terrain placement and curved roads | Progex | Place standalone copies by terrain and route curved roads and bridges. Switch all engine consumers to the saved layout. Remove synthetic rivers and the hard-coded yard lane. |
| 5 | Draw the shared layout | Uxie | Draw terrain, rotated lots, curves, bridges, reserved outlines and the unified complex in 2D and 3D. Remove client relocation and duplicate streets. Move construction, launches and shuttle landings to stored positions and headings. |
| 6 | Siege and battle terrain | Progex | Apply colonies to field battles there, update rotated siege rooms and entrances, and update impact and strike scenes. |
| 7 | Siege drawing | Uxie | Draw rotated rooms, terrain, roads and empty plots. Share a ground-geometry helper between the colony and siege 3D scenes where practical; keep the 2D tab on the same data. |
| 8 | Other complexes | Progex | Add mining, industry, military, housing, farming and water definitions with mod validation. Check generated and NPC colonies. |
| 9 | Final presentation and multiplayer check | Uxie | Draw the remaining complex details and owner-only outlines, and verify visibility with a second player's client. |

Merge slices 2–5 together if landing them separately would leave the views inconsistent.

### Required tests

- **Anti-grid:** extend `Layout_IsNotAGrid_NorAPackedBlock`. On sloping and riverside fixtures, most lots follow local contours, several distinct headings appear, and roads are not mostly axis-aligned. Runways themselves remain straight.
- **Stability:** add, upgrade and remove facilities, including more copies than the old 36-cell limit. All remaining lots, reservations and roads keep their positions and angles. Test a shipyard or airfield built before the spaceport.
- **No building on water:** use rivers, lakes, sea, frozen water and lava, including water crossing only a corner of a rotated lot. Check reserved empty plots and every smoothed road. Only valid bridges cross rivers; seabed platforms are the explicit exception.
- **Steep ground:** no building or runway exceeds its slope limit.
- **Plot reservation:** no unrelated lot or road enters a reserved plot or approach zone, before or after upgrades. Check adjacency, launch clearance, partial complexes, upgrades up to the supported tier, failed upgrade rollback, cancellation, compact fallback and complete failure.
- **Roads:** every built entrance connects to the network, no road crosses a building or runway, and every crossing has a bridge.
- **Determinism and multiplayer:** the same seed and command order give identical layouts after save/load and for human and NPC owners. Opening a view does not change saved state.
- **Combat:** siege rooms exist only for built facilities; field battles match colony buildings, roads and bridges; empty reserved land is walkable.

### Screenshot checks

Capture the 2D Layout tab and the 3D colony view for:

- A small colony with only a spaceport, showing the remaining reserved outline.
- A medium colony beside a river, and a large colony between a lake and hills.
- The same colony before and after upgrading the spaceport and adding several factories and houses.
- A fully built spaceport complex during a shuttle landing and a ship launch, plus an airless world and a Catch Tower style.
- A constrained site using the compact complex.
- A siege and a field battle at the river colony, compared with its colony view.
- A station building a ship at two different headings, including mid-construction and clamp release.

## Open questions

1. **How much land do we reserve?** Default: reserve the practical tier above. Further copies start a new complex, and upgrades beyond that tier are refused with an explanation. The alternative is to reserve the absolute maximum, which can take several square kilometres.
2. **When do we reserve the first spaceport complex?** Default: when the colony is founded, even before its first facility.
3. **Do the spaceport and airport share one runway?** Default: yes. Remove the Airfield's separate runway from its drawing inside the complex, keeping its aircraft capacity.
4. **What if the full spaceport complex does not fit?** Default: try a compact complex, then refuse construction. Never build on water or move existing buildings.
5. **Can other facilities use reserved land temporarily?** Default: no. Reserved land stays clear until its own complex needs it.

## Decisions (31 Dec 2026)

1. **Reserved size and growth past it.** Place each complex at the colony's edge with its runway side facing open country, and reserve a practical upgrade tier. Beyond the reserved plot we keep a growth corridor on the outward side: no other complex or facility is placed in it. Upgrades past the reserved tier extend the plot outward into that corridor, keeping the anchor edge fixed so nothing already built moves. Only if the corridor is blocked (water, steep ground, map edge) does the upgrade fall back to a second complex, or a refusal with an explanation.
2. **When reserved.** When the colony is founded.
3. **Shared runway.** Yes. The Airfield, which is our ground-unit air force facility (air groups that support ground battles), and the spaceport share the one runway. There is no separate civilian airport.
4. **Bigger plot.** Make the colony's local terrain map bigger instead of leaning on compact complexes. Today it's the 6 x 4 km battle map. Grow it, either larger by default or extended deterministically in tiles as the colony grows, so complexes and their growth corridors fit. Battle maps use the same terrain. The compact variant stays only as a last resort.
5. **Temporary use of reserved land.** No. Nothing else is built on reserved plots or growth corridors.

6. **Existing map roads.** Regional and terrain roads from the local map may be rerouted where they get in the way of building placement or reserved plots. Each rerouted road keeps its origin and destination (where it comes from and where it goes); only the path between changes, still following the terrain and bridging rivers.

## Road follow-ups after R4 merge (1 Jan 2027, DevBranch a5e87e10c)

- v6 large: the big south-west complex across the river is connected. A road crosses the western of the two nearby bridges, runs south and meets the complex's northern edge, where lanes run around and between its buildings.
- Follow-up: in v6 small, a regional road runs through the Spaceport Complex and crosses the runway and the eastward growth corridor. Check whether regional roads should be rerouted clear of the runway.
- Follow-up: two unrelated ArmyTests already fail on 45b625c19 because of the Spice Harvester Crawler: Equipment_IsOneList_WithWhatEachItemAdds_AndLimitsToWhatAUnitTakes and TheDesigner_SaysWhatIsWrong.


## Decisions 7-9 (Jon, 1 Jan 2027 8:12 AM NZDT, after playtest of a5e87e10c)
7. Complexes: treat a complex (e.g. Spaceport Complex) as ONE large footprint placed as a unit, then place its buildings on that footprint. Put that footprint on one side of the colony and grow the town away from it in the other three directions.
8. Performance: no background/placeholder layout system. Building the layout should be cheap; find and fix whatever makes it slow (14 s freeze on clicking Earth HQ).
9. Buildings always sit level on a flat pad, entrance level with the road. Add connection nodes to building models where needed; a model may include a short road piece (driveway/car park) to link up with the road network.
- Playtest 1 Jan 2027 8:37-8:38 AM (Jon, laptop 999422899):
  - Map close-up (ColonyGroundPatch/ColonyPatchSkin) draws generic boxes instead of the existing facility models/textures from ColonySite3DBuilder (used by designer preview, 3D layout view, sieges). Overlap: two facility renderers. Fix: close-up builds each plot from ColonySite3DBuilder, plus a drift test.
  - Ground-level checker is buggy: many buildings sit up on platforms above the terrain. Pads should be cut/filled into the terrain (earthworks blend) at a sensible pad height, entrance level with the road, not perched on the highest ground point.

### Decision 10 (1 Jan 2027, 8:44 AM NZDT)
We reserve a plot of known size for every facility at founding, not just the spaceport, yard and airfield. Each facility type gets a fixed plot size from its model/template, so placement becomes packing known rectangles (simpler code, no lazy sizing). If plots get too big, we revisit the model/template, and where it fits we build taller rather than wider to keep footprints down.

### Decision 11 (1 Jan 2027, 8:48 AM NZDT)
We shape the ground, not just raise buildings: proper cut and fill. Each plot's true (turned) footprint is cut/filled to its pad height; ground between neighbouring plots is sloped (retaining wall only where the drop is too steep); roads are graded into the slope so entrances stay level with the road. Replaces GroundGrid.Level's "lowest pad wins on shared points", which left higher buildings standing on walls.
