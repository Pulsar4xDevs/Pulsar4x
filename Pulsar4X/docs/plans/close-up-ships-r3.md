# Close-up ships, round 3 (item 47 R3)

Status: in progress, 2027-01-01, branch `ada/item47r3-20270101`. Built on round 2 (`close-up-ships-r2.md`, merged at 2d2eba8aa, with 9c42d4730 and a9f33d0b3 after it).

## What we asked for (1 Jan 2027, 12:53 and 12:56 PM)

1. The crew quarters' windows still look wrong: redo the windows themselves, not only the draw order. Passenger quarters share the figure.
2. Bridges get a piece that sticks up out of the top, a control-tower feel.
3. The bridge may attach dorsally (round 2 allowed fore, port and starboard only).
4. On armoured ships the map draws the hull armour over the external bridge and its deck.
5. Leftovers: the sensor on the deck's tip in front of the windows; the nose pinch with the hardened bridge; the SM spawn list clipping names and showing the ship small.
6. Trusses and frames pass through parts: route them round or between parts, in the map close-up and the designer, with a test.

## Plan, in order of what it buys

1. Windows (done): `ShipPartFigures.Windows`.
2. Armour over the bridge on the map (done): `ShipMapModels.MeshOf`.
3. SM list names and preview.
4. Trusses round the parts, and a test that no truss bar runs through a part.
5. The control tower on the Command Room.
6. The sensor off the deck tip; the nose with the hardened bridge.
7. Dorsal Command Room.

## Findings

- Windows (root cause): each window was a lit pane standing on a larger steel frame panel. On the map (painter's sort, no depth buffer) the frame's big triangles often sorted in front of one of the pane's two triangles, so a window showed half lit and half grey, split on the diagonal. Round 2's `MeshColour.Backed` only sorted the habitat's skin behind its detail, not the frame behind the pane. The designer's raster has a depth buffer and never showed it.
- The texture paths: `ShipSkin` gives a figure's plain-coloured faces (windows, frames) the plain white tile, and its skin (`Side`, `SidePale`, `SideDark`) the hull's livery colour, so there are no UVs on a window to stretch; the old Habitat tile is only on the far model's boxes. Nothing to change there.
- Armour over the bridge (root cause): the 3D hull is lofted round every part that is not outside the armour, straddlers included, with the armour's standoff. The designer draws that hull at 18 % alpha, so the room shows through; the map draws it opaque, and kept only the room's triangles outside the hull.

## What was built

- Windows: each window is an upright pane (about 1 m by 0.55 m on any room) inside four frame bars laid beside it, not under it: posts each side, a head, and a deeper pale sill. No face covers another, so the depth sort cannot cross them. Two decks of windows down each side of every bay, evenly spaced. The mid model (not fine) draws each deck of a bay as one strip of glass, which reads as a row of windows a few pixels high. Crew and passenger quarters, and a Command Room's aft bays, all use it.
- Armour over the bridge: a part with a solid out in the open (`ShipPartFigures.IsOutInTheOpen`: the observation deck) is drawn whole on the map, and the hull plates over it are left out: those whose middle, or a point up to half the room's size in under it, is inside one of its solids. The rest of the hull, its livery and its breaches are as before. The hardened room stays inside and hidden.

## Defaults taken

1. The map leaves out the hull plates over an exposed Command Room rather than reshaping the hull round it; the plan outline, the armour and the damage model are unchanged by this.
2. Windows at the mid level are strips, one per deck per bay.

## Questions (each with the default we took)

(filled in as we go)
