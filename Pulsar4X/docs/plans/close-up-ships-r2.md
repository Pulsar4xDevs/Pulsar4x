# Close-up ships, round 2 (item 47 R2)

Status: in progress, 2027-01-01, branch `ada/item47-20270101`. Built on round 1 (`ShipPartFigures`, `ShipMapModels`, the livery work).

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

## Questions for us (each with the default taken)

(filled in as the work goes)
