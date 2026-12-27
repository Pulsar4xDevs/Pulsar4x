# Hull sections: ships and stations put together by hand in 3D

Status: built 2026-12-26 on `feature/hull-mounts`, in place of the hull mounts built there on 24 December. Its tests pass, driven by mouse in the running client (`--dev-autotest <folder> --dev-autotest-hull-sections`), **not played**.

Research opens more shapes (26 Dec): ports that branch a hull at a right angle, spheres, disks and curved pieces, for stations and less plain ships.

Justin's direction (26 Dec): no hull mounts. The player puts down sections of hull, and components go inside a section (fuel tanks, the bridge) or attach to its outside (solar panels, sensors, gun turrets). Parts are dragged together as in Kerbal Space Program's VAB. The Early Tech start has hulls 9 m wide, and research widens them.

## How it plays

- The ship designer has a switch over the view: **Auto layout** (as before) or **Hull sections**. A new design starts in the way last used. Switching a ship that has parts puts a first hull round them; switching back takes the sections out, and the hull is remembered while the design stays open.
- Drag a part from the Parts list onto the view, or a part in the view to move it with all it holds. A ghost shows where it goes: green where it is good, orange where it runs into something or there is no room, grey when it would be loose.
- A **section** joins the end of another, or its side. A **part that goes inside** goes into the section under the mouse, which shows how full it would be. A **part for the skin** stands where the mouse is, in steps of 15° and 0.5 m (Shift: no steps). An engine held near a stern takes its middle.
- A **Hull Port** goes on the skin as a component does, and gives other sections an end to join: a 9 m port on the side of a 27 m hull takes a 9 m hull at a right angle. It stands on straight sections, spheres, and the rim and faces of a disk.
- X is symmetry, **Off** to begin with: every part is put on, moved, turned and removed by itself, also one that was put on as one of several, so a ship can be as lopsided as the player likes. At 2, 3, 4, 6 or 8, so many go on at once, evenly round the hull. They are then one group: with symmetry on they are picked up, turned and removed together, and what is put on or in one of them goes on or in all. 1x, offered on a ship with such copies, puts one on each. Separate makes them parts of their own.
- A copy changed by itself leaves the group, with what it holds. With symmetry on, one whose twins hold something else, or are no longer evenly round, is moved alone, so nothing of theirs is lost.
- R rolls 45°, F takes another end or side, Delete removes, Ctrl+Z / Ctrl+Y undo and redo, Esc puts a drag back, and a part dropped off the view is taken out. A second click on a section chooses the part inside it.
- "+ Add" and the counts in the design's list work as before, one part at a time whatever the symmetry: each new part goes where it belongs, or lies loose beside the ship.

## Rules

- Inside or outside is each template's `Shape.Placement`, the rule the auto layout uses. Inside: tanks, holds, cabins, bridges, reactors, batteries, shuttlebays, warp and jump drives. Outside: engines, sensors, solar panels, weapons, surveyors.
- What is inside is stowed by itself in decks, crew fore and tanks aft. A big part has a deck to itself and takes the round shape of the hull; small ones share a deck. Each keeps its volume, and takes the same room whatever else is in the section.
- A design with loose parts or an overfull section can be saved, not built. Parts running into each other, and an engine that does not face aft, are warnings only.
- Taking a section out takes what is in and on it; the sections it held stay, loose. The section the ship hangs from is picked up the same way.
- Sections are ordinary components with mass, cost and volume. Such a ship has no structural supports, and its armour is round the sections, not round what stands on them.
- A port's tube goes on under the skin, so it meets a round hull all the way round. On a disk's rim it stands straight out; on a sphere, nose or adapter it stands square to the skin there.
- A part can stand on an end that a section is joined to where it is clear of it, as round the hull in the middle of a disk's face.
- A Curved Hull's Length is along its middle. It is never so short that its inner side would turn back on itself: the length is then taken as the least that does not. Parts inside lie in the longest and widest straight space it has, so a sharp one holds little.
- A disk is held by a face, or by its rim (F): then it lies level, and rolled a quarter (R twice) it stands upright. Whatever is joined to its rim goes on in under it, for the views. A rim takes no other disk: a port or hull goes between.
- The section the ship hangs from has no joint: Tilt (F) turns it over a quarter, and Roll about its length, with the whole ship.
- Two ends that meet without being joined, as where four quarter turns close a ring, are no overlap.
- A solar array of 2 to 4 panels closes round a section as a collar. A single panel stands on its root.

| Section | Ends | From |
|---|---|---|
| Hull Section (straight) | fore, aft | the start |
| Nose Cone | aft | the start |
| Hull Adapter (one width to another) | fore, aft | Shaped Hulls, 1,000 RP |
| Hull Node | all six sides | Hull Nodes, 2,500 RP |
| Hull Port (a stub, any width and length) | fore; its foot stands on another section's skin | Hull Ports, 1,500 RP, after Shaped Hulls |
| Curved Hull (turns 0 to 90 degrees) | fore, aft | Curved Hulls, 2,000 RP, after Shaped Hulls |
| Hull Sphere (to 2 times the widest hull) | fore, aft; ports anywhere | Spherical Hulls, 3,000 RP, after Hull Ports |
| Hull Disk (to 3 times the widest hull) | the middle of each face and four round its rim; ports on its rim and faces | Disk Hulls, 5,000 RP, after Spherical Hulls |

The widest a section can be is `tech-hull-diameter`, **Wider Hulls**: 9 m, and 3 m more for each of 7 levels (1,000 RP, then 2,000 and so on). It opens with Industrial Base. The Early Tech start is at 9 m, with Industrial Base still to research; the Warp Tech start is at 18 m. Both have ready-made designs: 9 m wide and 6, 12, 24 and 60 m long with a nose, and at the Warp Tech start 12 and 18 m ones too. Other sizes are made in the Component Designer.

## Where it is

- `GameData/basemod/TemplateFiles/hullsections.json`: the templates, each with a `HullSectionAtb` (shape, length, width aft and fore, angle).
- `Pulsar4X.Api/ShipHull.cs`: `ShipHullSpec`, a list of nodes, each held by a section (`ShipHullPlace` End, Inside or Skin) or loose. `ShipDesign.Hull` holds it (null: auto layout), it is saved with the game, and `SaveShipDesignCommand.Hull` sends it (null: leave as stored; no nodes: take it off).
- `GameEngine/Ships/Hulls/`: `SectionShape` (the skin, the ends, the room inside), `HullParts` (inside or outside, and the sides a part stands by), `HullInterior` (stowing), `HullAssembly` (poses, problems, overlaps, and the `ShipLayout` read off them), `HullEdits` (every change the designer makes, `Enclose` for the first hull), `HullSectionModels` and `HullShipModel` (what is drawn).
- `SlotPlacement.Pose` and `SlotPlacement.Fit` carry each part's exact place and size into the damage scene and the map model.
- `Pulsar4X.Client.Host/Designer/HullAssemblyEditor.cs`: the view. `ShipDesignWindow.SetOnSections` and `FitHullToList` keep the parts list and the hull together.
- `ZoneSolid3D.BendM` (a view hint) draws a cylinder bent along a circle; `HullFit.SkirtM` and `ForeSkirtM` are how far a port, or a section on a disk's rim, goes on under the skin.
- Tests: `HullSectionTests` (the arrays in `HullSectionTests.SolarArrays.cs`, the researched shapes in `HullSectionTests.Shapes.cs`).

## Left open

- No balance pass: the sections' mass (4 kg per m² of skin) and the technologies' cost are first guesses.
- Only the Warp Tech and Early Tech starts have sections. Other scenarios show the switch with none on offer.
- A design made with the hull mounts of 24 December does not load: there were none in any save.
- To a damage engine a section is a straight tube as wide as its widest, a sphere a ball, and a bend six straight lengths.
- The researched shapes have no ready-made designs: each is made to size in the Component Designer first.
- DamageSim3D does not hurt a part by a shot that misses the hull and only goes through what stands outside it, solar panels of either layout included.
- Stock and NPC designs stay on the auto layout.
- Extending a built station still adds parts by rule, not by hand.
