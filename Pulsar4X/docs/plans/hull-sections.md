# Hull sections: ships and stations put together by hand in 3D

Status: built 2026-12-26 on `feature/hull-mounts`, in place of the hull mounts built there on 24 December. Its tests pass, driven by mouse in the running client (`--dev-autotest <folder> --dev-autotest-hull-sections`), **not played**.

Justin's direction (26 Dec): no hull mounts. The player puts down sections of hull, and components go inside a section (fuel tanks, the bridge) or attach to its outside (solar panels, sensors, gun turrets). Parts are dragged together as in Kerbal Space Program's VAB. The Early Tech start has hulls 9 m wide, and research widens them.

## How it plays

- The ship designer has a switch over the view: **Auto layout** (as before) or **Hull sections**. A new design starts in the way last used. Switching a ship that has parts puts a first hull round them; switching back takes the sections out, and the hull is remembered while the design stays open.
- Drag a part from the Parts list onto the view, or a part in the view to move it with all it holds. A ghost shows where it goes: green where it is good, orange where it runs into something or there is no room, grey when it would be loose.
- A **section** joins the end of another, or its side. A **part that goes inside** goes into the section under the mouse, which shows how full it would be. A **part for the skin** stands where the mouse is, in steps of 15° and 0.5 m (Shift: no steps). An engine held near a stern takes its middle.
- X is symmetry: 1, 2, 3, 4, 6 or 8 at once, evenly round the hull. They are then one group: picked up, turned and removed together, and what is put on or in one of them goes on or in all. Separate makes them parts of their own.
- R rolls 45°, F takes another end or side, Delete removes, Ctrl+Z / Ctrl+Y undo and redo, Esc puts a drag back, and a part dropped off the view is taken out. A second click on a section chooses the part inside it.
- "+ Add" and the counts in the design's list work as before: each new part goes where it belongs, or lies loose beside the ship.

## Rules

- Inside or outside is each template's `Shape.Placement`, the rule the auto layout uses. Inside: tanks, holds, cabins, bridges, reactors, batteries, shuttlebays, warp and jump drives. Outside: engines, sensors, solar panels, weapons, surveyors.
- What is inside is stowed by itself in decks, crew fore and tanks aft. A big part has a deck to itself and takes the round shape of the hull; small ones share a deck. Each keeps its volume, and takes the same room whatever else is in the section.
- A design with loose parts or an overfull section can be saved, not built. Parts running into each other, and an engine that does not face aft, are warnings only.
- Taking a section out takes what is in and on it; the sections it held stay, loose. The section the ship hangs from is picked up the same way.
- Sections are ordinary components with mass, cost and volume. Such a ship has no structural supports, and its armour is round the sections, not round what stands on them.
- A solar array of 2 to 4 panels closes round a section as a collar. A single panel stands on its root.

| Section | Ends | From |
|---|---|---|
| Hull Section (straight) | fore, aft | the start |
| Nose Cone | aft | the start |
| Hull Adapter (one width to another) | fore, aft | Shaped Hulls, 1,000 RP |
| Hull Node | all six sides | Hull Nodes, 2,500 RP |

The widest a section can be is `tech-hull-diameter`, **Wider Hulls**: 9 m, and 3 m more for each of 7 levels (1,000 RP, then 2,000 and so on). It opens with Industrial Base. The Early Tech start is at 9 m, with Industrial Base still to research; the Warp Tech start is at 18 m. Both have ready-made designs: 9 m wide and 6, 12, 24 and 60 m long with a nose, and at the Warp Tech start 12 and 18 m ones too. Other sizes are made in the Component Designer.

## Where it is

- `GameData/basemod/TemplateFiles/hullsections.json`: the templates, each with a `HullSectionAtb` (shape, length, width aft and fore).
- `Pulsar4X.Api/ShipHull.cs`: `ShipHullSpec`, a list of nodes, each held by a section (`ShipHullPlace` End, Inside or Skin) or loose. `ShipDesign.Hull` holds it (null: auto layout), it is saved with the game, and `SaveShipDesignCommand.Hull` sends it (null: leave as stored; no nodes: take it off).
- `GameEngine/Ships/Hulls/`: `SectionShape` (the skin, the ends, the room inside), `HullParts` (inside or outside, and the sides a part stands by), `HullInterior` (stowing), `HullAssembly` (poses, problems, overlaps, and the `ShipLayout` read off them), `HullEdits` (every change the designer makes, `Enclose` for the first hull), `HullSectionModels` and `HullShipModel` (what is drawn).
- `SlotPlacement.Pose` and `SlotPlacement.Fit` carry each part's exact place and size into the damage scene and the map model.
- `Pulsar4X.Client.Host/Designer/HullAssemblyEditor.cs`: the view. `ShipDesignWindow.SetOnSections` and `FitHullToList` keep the parts list and the hull together.
- Tests: `HullSectionTests` (the arrays in `HullSectionTests.SolarArrays.cs`).

## Left open

- No balance pass: the sections' mass (4 kg per m² of skin) and the technologies' cost are first guesses.
- Only the Warp Tech and Early Tech starts have sections. Other scenarios show the switch with none on offer.
- A design made with the hull mounts of 24 December does not load: there were none in any save.
- To a damage engine every section is a straight tube as wide as its widest.
- DamageSim3D does not hurt a part by a shot that misses the hull and only goes through what stands outside it, solar panels of either layout included.
- Stock and NPC designs stay on the auto layout.
- Extending a built station still adds parts by rule, not by hand.
