# Close-up ships, round 3 (item 47 R3)

Status: partly built, 2027-01-01, branch `ada/item47r3-20270101`. Built on round 2 (`close-up-ships-r2.md`, merged at 2d2eba8aa, with 9c42d4730 and a9f33d0b3 after it). Points 1, 2, 3, 4, 6 and the SM part of 5 are built; the nose sensor and the nose pinch (5) are not, and are an open item in `agent-notes.md`.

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
6. Dorsal Command Room: the scanners' spine mount, opened to a part whose template lists the Dorsal face. Done.
7. The sensor off the deck tip; the nose with the hardened bridge. Not done (agent-notes).

## Findings

- Windows (root cause): each window was a lit pane standing on a larger steel frame panel. On the map (painter's sort, no depth buffer) the frame's big triangles often sorted in front of one of the pane's two triangles, so a window showed half lit and half grey, split on the diagonal. Round 2's `MeshColour.Backed` only sorted the habitat's skin behind its detail, not the frame behind the pane. The designer's raster has a depth buffer and never showed it, but there the windows were plain squares on a slab.
- Texture paths: `ShipSkin` gives a figure's plain-coloured faces (windows, frames) the plain white tile, and its skin (`Side`, `SidePale`, `SideDark`) the hull's livery colour, so a window has no UVs to stretch or turn; the old Habitat tile is only on the far model's boxes. Nothing to change there. Every face of the quarters (both sides, both decks) goes through the same `Panel`, so the orientation is the same on each.
- Armour over the bridge (root cause): the 3D hull is lofted round every part that is not outside the armour, straddlers included, with the armour's standoff, so it wraps the Command Room. The designer draws that hull at 18 % alpha, so the room shows through; the map draws it opaque and kept only the room's triangles outside the hull.
- Truss through parts (root cause): `SpineTruss` laid a straight lattice down the axis, sized to the usual part, and left the parts to swallow it. The map hid what was inside a part's solid, but the designer drew every bar, and the figures stand in from their solids, so bars showed through rooms and tanks; the diagonals crossed the passenger quarters' faces; the arms ran to each part's middle.
- Nose sensor (root cause): `LayoutStyle.SensorFace` is Fore, and `AutoLayoutSolver.PlaceExternals` scans a fore part out from the centreline, just off the skin; the Command Room has no clear arc (`ClearArcDeg` 0), so nothing keeps the sensor out of the deck's view. We tried a 60° clear arc on the Command Room: the solver then moves the sensor aside, but the stock scenario layouts move too (`EarlyTechStartTests.StartingShipDesign_KeepsItsScenarioLayout`, `LayoutArrangementTests.ANewRow_GoesWhereTheStyleSuggests_AndStaysWhereThePlayerPutsIt` fail), so we took it back.
- Nose pinch (root cause): the hull is shaped round the parts at each station (`Slopes` along the ship, `Mould` across it), so between the Hardened Command Room and the wider sensor at the tip the hull falls in round the thin sensor boom at the side slope and out again: a waist. That hull is the damage scene's armour too.
- SM list: the design list was two stretch columns in 48 % of the window, so the source (about 60 characters) was cut off at about 30; the preview drew the 3D view last, in whatever height was left (often about 120 px), framed by the designer's corner view at 1.35 times the ship's diagonal.

## What was built

- Windows: each window is an upright pane (about 1 m by 0.55 m on any size of room) inside four frame bars laid beside it, not under it: a post each side, a head, and a deeper pale sill. No face covers another, so the depth sort cannot cross them. Two decks of windows down each side of every bay, evenly spaced, one in three dark. The mid model (not fine) draws each deck of a bay as one strip of glass, which reads as a row of windows a few pixels high. Crew and passenger quarters, and a Command Room's aft bays, all use it.
- Armour over the bridge: a part with a solid out in the open (`ShipPartFigures.IsOutInTheOpen`: the observation deck) is drawn whole on the map, and the hull plates over it are left out: those whose middle, or a point up to half the room's size in under it, is inside one of its solids. The rest of the hull, its livery and its breaches are as before. The Hardened Command Room stays inside and hidden. The drift test (`ShipPartFigureTests.TheBridges_AndTheCrewQuarters_AreDrawnOnTheMapAsInTheDesigner`) now wants more than 80 % of the Command Room's figure on the armoured map, corner for corner in the designer's colours (it wanted 20 %).
- Control tower: the Command Room's figure stands the room and its deck in the lower 58 % of its box and puts a tower on the roof over the bridge: a short stalk, a floor slab, a cab glazed all round (dark and lit panes with a post between each, over a core in the room's colour, which the map sorts behind the glass), a roof, and a mast with a beacon. The room's `Envelope.Height` goes from 0.7 to 0.95 of its width to make room for it (same volume, so it is a little shorter and narrower). The tower is inside the room's one cuboid solid, so the damage model's exposure is the room's: External, as before. The hardened room has no tower.
- SM list: one column, each design's name on one line and its whole source wrapped under it in small type; the list 42 % wide and 440 px tall. The preview draws the ship first, in 58 % of the panel's height, seen from the side and a little above, its length filling most of the width (or its girth the height, for a short wide one).
- Truss: the spine truss keeps its lattice but each bar is kept only where it is clear of every part's solids (cuboids and cylinders, as `ShipMapModels.Hider` tests them, the warp drive's blocks included): a longeron stops at a part's face and goes on past it; a frame or diagonal that would pass through a part is left out (the part carries that bay); an arm or mast ends on its part's skin, and is left out when another part is in its way. `UnarmouredShipTests.NoArmour_TheTruss_PassesThroughNoPart` probes every bar at 40 points on the Tanker, Freighter, Cargo Courier and Sanctum Adroit Gunship. The map's far model draws the truss's thickest bars (it took its first four).
- Dorsal Command Room: the Command Room's template lists the new `Dorsal` face (`ShapeFaces.Dorsal`), which opens the spine mount the dorsal sensors use (`LayoutRules.CanMountOnSpine`, `LayoutSlotInput.DorsalMount`). Mounted dorsal it sits wholly on top of the hull on the centreline, outside the armour, lying as it is (`SpineMounts.SizeOf`; the 3D scene does not pitch it as it does a scanner), deck forward and tower up. Ventral is refused (`LayoutRules.CanMountVentral`: `SetSpineMount` returns false, the validator reports `ForbiddenFace`, the designer's mount button steps Face and Dorsal only and the menu offers no ventral). It has no mirror twin and no clear-arc check (those are the scanners'). The plan view draws it by its own outline, the map draws it whole (it keeps its observation deck, so `IsOutInTheOpen` holds), and the damage model sees an External part on the spine, as a dorsal sensor. The shape editor's face boxes include Dorsal. Players and NPCs share the rule: it comes from the template, through `ShipDesignLayout.SlotInput`. The auto layout never picks dorsal by itself. `ShipPartFigureTests.TheCommandRoom_MountsDorsal_NotVentral` checks it on the armoured Freighter.

## Overlaps and contradictions found

- The Command Room's hull plates: the layout's plan treats it as a straddler (half in the armour), the 3D hull loft wraps all of it, and the map now leaves the wrap out over it. The damage scene's armour plates come from the same shaped hull and still cover it, so for damage the room keeps that armour over it. That is a damage-model question, left as it was.
- `ShipSupports` struts are the damage model's structure (mass, yield, buckling) and are drawn as thin bars; `SpineTruss` is drawn only. Only the truss is routed round parts.
- `ShipMapModels.Hider` (hiding on the map) is now also what the truss is routed round, so both agree on what is inside a part.
- `LayoutStyle.SensorFace` (Fore by default) and the Command Room's Fore face compete for the nose; the solver puts the sensor in front of the deck. A clear arc on the room would fix it but moves the stock scenario layouts.
- The dorsal Command Room reuses the scanners' spine mount (`SpineMount.Dorsal`), so the one mount now has two rules: a scanner stands on end, may go ventral, has a twin and a clear arc; a Command Room lies flat, dorsal only, alone, no arc.
- The 3D hull near the nose is the damage model's armour too (`ShipSceneCache.ShapedHull`), so the nose pinch cannot be smoothed for the view alone.

## Defaults taken

1. The map leaves out the hull plates over an exposed Command Room rather than reshaping the hull round it; the plan outline, the armour and the damage model are unchanged by this.
2. Windows at the mid level are strips, one per deck per bay; near, framed panes about 1 m by 0.55 m.
3. The tower is drawn inside the Command Room's one cuboid solid (no new zone, no new solid), so its exposure is the room's and no new rule is needed; the room is taller (Height 0.95) to hold it.
4. The Hardened Command Room gets no tower and stays internal, so nothing unarmoured shows on its surface.
5. A dorsal Command Room sits wholly on top of the hull, outside the armour, on the centreline, lying flat (deck forward, tower up), through the scanners' spine mount; ventral stays disallowed (a room hanging under the hull has no reason we know of), and the Hardened Command Room stays internal with no dorsal face.
6. The supports (`ShipSupports`) are left as they are: they are the damage model's, and moving them changes damage.
7. The sensor and the nose pinch are left as they were this round (both change stock layouts or armour).
8. The SM preview frames the ship from the side (yaw 100°, pitch 18°) when a new design is picked; the buttons still turn it.
9. The auto layout (players' new designs and NPCs alike) keeps the Command Room on a face; dorsal is the player's choice in the designer, or a saved layout's.

## Questions (each with the default we took)

1. Dorsal Command Room: wholly on top (built), or straddling the top armour, half sunk in like the fore mount? Default: wholly on top, outside the armour.
2. Where should the nose sensor go when a Command Room holds the fore face: out of a clear arc in front of the deck (moves stock layouts), or dorsal by default? Default: left in front of the deck for now.
3. May the nose be smoothed where the Hardened Command Room leaves a neck, though that adds a little armour there? Default: not changed.
4. Should the damage scene's armour also leave the exposed Command Room bare, as the map now draws it? Default: no, the damage model is unchanged.
5. Is a control tower right on every Command Room, operations rooms and station rooms included (they are the same template)? Default: yes, one template, one look.
