# Close-up ships, round 3 (item 47 R3)

Status: partly built, 2027-01-01, branch `ada/item47r3-20270101`. Built on round 2 (`close-up-ships-r2.md`, merged at 2d2eba8aa, with 9c42d4730 and a9f33d0b3 after it). Points 1, 2, 4, 6 and the SM part of 5 are built; the dorsal Command Room (3), the nose sensor and the nose pinch (5) are not, and are an open item in `agent-notes.md`.

## What we asked for (1 Jan 2027, 12:53 and 12:56 PM)

1. The crew quarters' windows still look wrong: redo the windows themselves, not only the draw order. Passenger quarters share the figure.
2. Bridges get a piece that sticks up out of the top, a control-tower feel.
3. The bridge may attach dorsally (round 2 allowed fore, port and starboard only).
4. On armoured ships the map draws the hull armour over the external bridge and its deck.
5. Leftovers: the sensor on the deck's tip in front of the windows; the nose pinch with the hardened bridge; the SM spawn list clipping names and showing the ship small.
6. Trusses and frames pass through parts: route them round or between parts, in the map close-up and the designer, with a test.

## Plan, in the order we did it

1. Windows: `ShipPartFigures.Windows`. Done.
2. Armour over the bridge on the map: `ShipMapModels.MeshOf`. Done.
3. SM list names and preview: `SMWindow`. Done.
4. The spine truss routed round the parts, and a test that no bar runs through a part: `SpineTruss`, `UnarmouredShipTests`. Done.
5. The control tower on the Command Room: `ShipPartFigures.CommandRoom`, `storage.json`. Done.
6. The sensor off the deck tip; the nose with the hardened bridge. Not done (agent-notes).
7. Dorsal Command Room. Not done (agent-notes).

## Findings

- Windows (root cause): each window was a lit pane standing on a larger steel frame panel. On the map (painter's sort, no depth buffer) the frame's big triangles often sorted in front of one of the pane's two triangles, so a window showed half lit and half grey, split on the diagonal. Round 2's `MeshColour.Backed` only sorted the habitat's skin behind its detail, not the frame behind the pane. The designer's raster has a depth buffer and never showed it, but there the windows were plain squares on a slab.
- Texture paths: `ShipSkin` gives a figure's plain-coloured faces (windows, frames) the plain white tile, and its skin (`Side`, `SidePale`, `SideDark`) the hull's livery colour, so a window has no UVs to stretch or turn; the old Habitat tile is only on the far model's boxes. Nothing to change there. Every face of the quarters (both sides, both decks) goes through the same `Panel`, so the orientation is the same on each.
- Armour over the bridge (root cause): the 3D hull is lofted round every part that is not outside the armour, straddlers included, with the armour's standoff, so it wraps the Command Room. The designer draws that hull at 18 % alpha, so the room shows through; the map draws it opaque and kept only the room's triangles outside the hull.
- Truss through parts (root cause): `SpineTruss` laid a straight lattice down the axis, sized to the usual part, and left the parts to swallow it. The map hid what was inside a part's solid, but the designer drew every bar, and the figures stand in from their solids, so bars showed through rooms and tanks; the diagonals crossed the passenger quarters' faces; the arms ran to each part's middle.
- SM list: the design list was two stretch columns in 48 % of the window, so the source (about 60 characters) was cut off at about 30; the preview drew the 3D view last, in whatever height was left (often about 120 px), framed by the designer's corner view at 1.35 times the ship's diagonal.

## What was built

- Windows: each window is an upright pane (about 1 m by 0.55 m on any size of room) inside four frame bars laid beside it, not under it: a post each side, a head, and a deeper pale sill. No face covers another, so the depth sort cannot cross them. Two decks of windows down each side of every bay, evenly spaced, one in three dark. The mid model (not fine) draws each deck of a bay as one strip of glass, which reads as a row of windows a few pixels high. Crew and passenger quarters, and a Command Room's aft bays, all use it.
- Armour over the bridge: a part with a solid out in the open (`ShipPartFigures.IsOutInTheOpen`: the observation deck) is drawn whole on the map, and the hull plates over it are left out: those whose middle, or a point up to half the room's size in under it, is inside one of its solids. The rest of the hull, its livery and its breaches are as before. The Hardened Command Room stays inside and hidden. The drift test (`ShipPartFigureTests.TheBridges_AndTheCrewQuarters_AreDrawnOnTheMapAsInTheDesigner`) now wants more than 80 % of the Command Room's figure on the armoured map, corner for corner in the designer's colours (it wanted 20 %).
- Control tower: the Command Room's figure stands the room and its deck in the lower 58 % of its box and puts a tower on the roof over the bridge: a short stalk, a floor slab, a cab glazed all round (dark and lit panes with a post between each, over a core in the room's colour, which the map sorts behind the glass), a roof, and a mast with a beacon. The room's `Envelope.Height` goes from 0.7 to 0.95 of its width to make room for it (same volume, so it is a little shorter and narrower). The tower is inside the room's one cuboid solid, so the damage model's exposure is the room's: External, as before. The hardened room has no tower.
- SM list: one column, each design's name on one line and its whole source wrapped under it in small type; the list 42 % wide and 440 px tall. The preview draws the ship first, in 58 % of the panel's height, seen from the side and a little above, its length filling most of the width (or its girth the height, for a short wide one).
- Truss: the spine truss keeps its lattice but each bar is kept only where it is clear of every part's solids (cuboids and cylinders, as `ShipMapModels.Hider` tests them, the warp drive's blocks included): a longeron stops at a part's face and goes on past it; a frame or diagonal that would pass through a part is left out (the part carries that bay); an arm or mast ends on its part's skin, and is left out when another part is in its way. `UnarmouredShipTests.NoArmour_TheTruss_PassesThroughNoPart` probes every bar at 40 points on the Tanker, Freighter, Cargo Courier and Sanctum Adroit Gunship. The map's far model draws the truss's thickest bars (it took its first four).

## Overlaps and contradictions found

- The Command Room's hull plates: the layout's plan treats it as a straddler (half in the armour), the 3D hull loft wraps all of it, and the map now leaves the wrap out over it. The damage scene's armour plates come from the same shaped hull and still cover it, so for damage the room keeps that armour over it. That is a damage-model question, left as it was.
- `ShipSupports` struts are the damage model's structure (mass, yield, buckling) and are drawn as thin bars; `SpineTruss` is drawn only. Only the truss is routed round parts.
- `ShipMapModels.Hider` (hiding on the map) is now also what the truss is routed round, so both agree on what is inside a part.
- `LayoutStyle.SensorFace` (Fore by default) and the Command Room's Fore face compete for the nose; the solver puts the sensor in front of the deck.
- The 3D hull near the nose is the damage model's armour too (`ShipSceneCache.ShapedHull`), so the nose pinch cannot be smoothed for the view alone.

## Defaults taken

1. The map leaves out the hull plates over an exposed Command Room rather than reshaping the hull round it; the plan outline, the armour and the damage model are unchanged by this.
2. Windows at the mid level are strips, one per deck per bay; near, framed panes about 1 m by 0.55 m.
3. The tower is drawn inside the Command Room's one cuboid solid (no new zone, no new solid), so its exposure is the room's and no new rule is needed; the room is taller (Height 0.95) to hold it.
4. The Hardened Command Room gets no tower and stays internal, so nothing unarmoured shows on its surface.
5. Ventral placement stays as it was (not allowed); dorsal is not built this round.
6. The supports (`ShipSupports`) are left as they are: they are the damage model's, and moving them changes damage.
7. The sensor and the nose pinch are left as they were this round (both change stock layouts or armour).
8. The SM preview frames the ship from the side (yaw 100°, pitch 18°) when a new design is picked; the buttons still turn it.

## Questions (each with the default we took)

1. Dorsal Command Room: a mount of its own (straddling the top armour, lying flat) or the scanners' spine mount (wholly on top, standing on end)? Default: its own mount, not built yet.
2. Where should the nose sensor go when a Command Room holds the fore face: beside the deck on the nose, or dorsal by default? Default: left in front of the deck for now.
3. May the nose be smoothed where the Hardened Command Room leaves a neck, though that adds a little armour there? Default: not changed.
4. Should the damage scene's armour also leave the exposed Command Room bare, as the map now draws it? Default: no, the damage model is unchanged.
5. Is a control tower right on every Command Room, operations rooms and station rooms included (they are the same template)? Default: yes, one template, one look.
