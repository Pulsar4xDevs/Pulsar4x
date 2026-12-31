# Close-up ships, round 2 (item 47 R2)

Status: built, 2027-01-01, waiting on the questions at the end; branch `ada/item47-20270101`. Built on round 1 (`ShipPartFigures`, `ShipMapModels`, the livery work).

## What we asked for (1 Jan 2027)

1. Rename the "column" shape to "cuboid". The Command Room (`ship-command`) becomes a cuboid that sits through the hull (external placement and exposure) with an observation deck poking out.
2. A player option for a dearer, hardened combat bridge that sits inside the ship and is harder to knock out.
3. Crew quarters become cuboids, and their odd look on the map is found and fixed.
4. The map's near model keeps coming from the same `ShipPartFigures` path as the designer, with a drift test for the bridge, the hardened bridge and the crew quarters.

## Plan

1. Rename `SolidForm.Column` and `ZoneForm.Column` to `Cuboid` (same enum value 0), and every `"Form": "Column"` in basemod data, the shape editor's text and the docs that name the form. Done in the first commit.
2. Command Room: `Form` Cuboid, `Exposure` External, `Faces` Fore, Port, Starboard, and a new `observation-deck` zone at the fore end that crosses the armour line (`ArmorLineX`), drawn as a glazed deck by `ShipPartFigures`. Stays one template, so every room (bridge, operations room, flag deck, station room) keeps its seats and attributes.
3. Hardened Command Room: a second template, `ship-command-hardened`, the same seats, flag deck and attributes, placed Internal, a cuboid with a thick armoured shell and no deck. Unlocked wherever `ship-command` is unlocked.
4. Crew quarters: `Form` Cuboid. Their map look is fixed where it goes wrong (see Findings).
5. Drift test in `ShipPartFigureTests` over the three parts: map near model against the designer's look.
6. Before and after previews: `CloseUpShipPreviews` (explicit), designer X-ray beside the map's near model.

## Findings

- Crew quarters on the map (before): the map sorts triangles by depth and has no depth buffer. A habitat's skin was one long quad per side from one end dome to the other, so a window's small raised panel often sorted behind the skin quad it sits on, and grey slivers of skin cut across the lit panes. The designer's X-ray raster has a depth buffer, so it never showed there. Only ships with no armour and stations show their quarters on the map, which is why it looked like a crew-quarters problem.
- The old plating texture is not involved: `ShipSkin` gives every triangle of a figure (one with its own colour) the plain white tile; the Habitat tile (`ShipTexturePainter.Habitat`) is only used by the coarse far model's boxes.
- Fix: `ShipMapModels.Faces` marks a figure's painted skin `MeshColour.Backed` (every figure but engines), and `ShipModelRenderer.Build` sorts a Backed face by its farthest corner instead of its middle. Anything raised over a skin face is then always drawn after it, at any scale. Windows, lights, metal and glass are not Backed. The previews' third map row draws the same frame sorted the old way, for comparison.
- Mid and far map levels: the mid model (`ShipMapModel.Mid`) is the same figures with less detail, built through the same `Faces`, so its skin is Backed and the fix covers it; we did not render it on its own. The far model is coarse boxes with the Habitat tile and no raised detail to lose. Stations use the same near model and renderer, so the fix covers them too (station core preview).

## What was built

- Command Room (`ship-command`): Cuboid, Aspect 2.0, Height 0.7, Exposure External (a straddle mount, half inside the armour), Faces Fore, Port, Starboard. Zones: pressure-hull shell, life support, computer core, bridge (crew), and an `observation-deck` (crew) at the fore 38%, outside the armour line. `ShipPartFigures.ObservationDeck` draws it as a tapered, glazed deck with stepped panes, side windows and a roof plate.
- Hardened Command Room (`ship-command-hardened`): Internal, Faces None, Cuboid, Aspect 1.5, Height 0.8. Zones: a 0.14-thick `blast-shell` (pressure vessel), life support, computer core, bridge. `ShipPartFigures.BlastShell` draws it as a bevelled box with heavy hoops and plates and no hatch. Same seats, flag deck, officer slots, life support, admin space and auto-name pattern as the Command Room.
- Crew quarters: Form Cylinder → Cuboid. The figure (the habitat drawing) stays the same; it follows the zone solids.
- Drift test: `ShipPartFigureTests.TheBridges_AndTheCrewQuarters_AreDrawnOnTheMapAsInTheDesigner`, over the three parts on the stock Freighter. With no armour, more than 80% of the figure's triangles are on the map corner for corner in the designer's colours, the skin is Backed, and the windows are not. With armour the Command Room's deck still shows and the hardened room does not.

## How the costs are worked out, and the numbers

Both rooms take mass from `500 × SeatFactor × FlagFactor` (the standard) and every other cost from mass: Volume = mass × 0.1, BuildPointCost = mass, ResourceCost is the same mix per tonne. Credits are a separate `120 × SeatFactor × FlagFactor`. Research cost comes from the template's tech, which both share (neither is behind a tech; both are starting unlocks in the scenarios).

| | Command Room | Hardened Command Room |
|---|---|---|
| Mass (1 seat, no flag deck) | 500 kg | 750 kg (1.5×) |
| Credits | 120 | 180 (1.5×) |
| Build points, resources, volume | from mass | 1.5× (from mass) |
| HTK (`DestructionPercent`) | 0.5 | 0.33 |
| Crew | same | same |
| Placement | External, straddles the hull | Internal |

Durability: in the Simple engine a part stops working when its health falls to its HTK, and the energy to wreck it is mass × J/kg. The energy to knock out the hardened room is (1 − 0.33) × 1.5 ≈ 1.0 against (1 − 0.5) × 1 = 0.5 for the standard room, so 2×. In DamageSim3D the thick blast shell is real pressure-vessel material in front of the crew zone.

## Overlaps and contradictions found

- `LayoutStyle.ProtectFirst` lists Bridge to bury it deep. The standard Command Room now straddles the hull, so the rule only places the hardened room.
- The Simple engine picks the part hit by mass (`PickByMass`), so the heavier hardened room draws about 1.5× the hits. Its 2× toughness is net of that only in energy, not in hit count.
- DamageSim3D may miss small outer solids (open agent note), which may let the exposed observation deck dodge hits it should take.
- `NearMeshOf` hides parts only by cylinders, not by cuboids.
- The stock Freighter carries passenger quarters, not crew quarters, so the preview's close-up shows passenger quarters (same habitat figure).
- `lib/DamageSim3D/README.md` still says "Column"; that folder is out of bounds for us, so it was left.
- Older plans (`component-research-cost`, `bridge-levels-review`) describe the internal cylinder bridge; they are history and were left.

## Questions for Jon (each with the default we took)

1. Which faces may the Command Room sit on? We took Fore, Port, Starboard (the plan view), not Dorsal or Ventral.
2. Operations rooms, flag decks and station rooms are the same template, so they all become external with a deck. We kept one template, so every room keeps its seats and command behaviour; a player who wants it buried picks the hardened room.
3. How is the hardened room unlocked? We made it a second template unlocked wherever `ship-command` is (every scenario start), with no new tech.
4. The numbers: we took 1.5× mass, credits, resources and build points, and HTK 0.33 for 2× the energy to disable, with the same crew and seats.
5. Stock designs keep the standard Command Room. We changed no stock design or layout; all stock ships still build and place their parts.
6. Which figures sort their skin behind their detail? We took every figure but engines. Engines keep the old sort because we saw no fault there and their bells are open shapes.
7. Is the observation deck a crew zone? We made it one, so a hit there can hurt the crew.
8. Should the hardened room be behind a tech or cost research? We left it with the standard room's (none).
