# Hull mounts: ships and stations put together by hand in 3D

Status: built 2026-12-24 on `feature/hull-mounts` (from `IndustryReworkBranch` 36a23370e). Tests pass, driven by mouse in the running client (`--dev-autotest <folder> --dev-autotest-hull-mounts`), **not played**.

Justin's direction (24 Dec): hulls with mount points that components attach to. The starting mount is a ring with an attachment on both sides, so parts stack in a line. More mounts, with other shapes and points, are researched, for varied ships and for stations. The designer lets the player drag mounts and components together in 3D.

## How it plays

- The ship designer has a switch over the view: **Auto layout** (as before) or **Hull mounts**. A new design starts in the way last used. Switching a ship that has parts stacks them in a line with a ring between each two; switching back takes the mounts out, and the hull is remembered while the design stays open.
- Drag a part from the Parts list onto the view. It snaps to the free mount point under the mouse: green where it fits, orange where it would run into another part, grey when it would be left loose. Drag a part in the view to move it with all it holds.
- R rolls 45°, F takes the other end, Delete removes, Ctrl+Z / Ctrl+Y undo and redo, Esc drops a drag. Under the view: Roll, Flip, Detach, Fill matching (a copy on each free point like this one), Remove.
- "+ Add" and the counts in the design's list work as before: a new part goes on the best free point, or lies loose beside the ship.

## Rules

- A component joins only to a hull mount, so there is always a mount between two components. Mounts may join to each other.
- A thruster has one point, at its fore end: nothing goes aft of it. A line of rings therefore holds one engine; more need a Cluster Plate, truss or hub.
- A design with loose parts can be saved, not built. Parts running into each other, and an engine that does not face aft, are warnings only.
- Mounts are ordinary components with mass, cost and volume. Such a ship has no auto-laid hull and no structural supports: armour is plating on its parts.

| Mount | Points | From |
|---|---|---|
| Ring Mount | fore, aft | the start (2, 3, 4, 6, 8 and 12 m designs) |
| Truss, Cluster Plate | fore, aft, 4 sides; fore, aft and 4 more aft | Modular Trusses, 1,000 RP |
| Hub | all six sides | Hub Nodes, 2,500 RP |
| Wheel | fore, aft, 6 round the rim | Wheel Structures, 5,000 RP |

**Solar arrays** (25 Dec). The Solar Array has a Panels slider, 1 to 4, which share its Area: the power, mass and cost are the same, and more panels are shorter. On hull mounts it stands unfolded round a hub that goes in line with the ship: one panel to a side, two level, three, or four in a cross. The panels are at their true size (100 m² in one panel is 20 x 5 m). One of a single panel can also be held by its root, on a truss's side. Parts may stand between the panels. The auto layout has no room for this and stands every array up as the one small wing it always was. The Warp Tech and Early Tech starts have 100 m² designs of 2, 3 and 4 panels.

A mount is a template in `GameData/basemod/TemplateFiles/hullmounts.json` with a `HullMountAtb` (its shape) and a `MountPoints` list, whose positions are fractions of the part's half size. A mod adds a mount there with no code when one of the drawn shapes suits it.

## Where it is

- `Pulsar4X.Api/ShipHull.cs`: `ShipHullSpec`, a list of nodes, each joined by its own point to a point of its parent, or loose. `ShipDesign.Hull` holds it (null: auto layout), it is saved with the game, and `SaveShipDesignCommand.Hull` sends it (null: leave as stored; no nodes: take it off).
- `GameEngine/Ships/Hulls/`: `MountPoints` (the points of any design), `HullAssembly` (poses, free points, problems, overlaps, and the `ShipLayout` read off them), `HullEdits` (every change the designer makes), `HullMountModels` and `HullShipModel` (what is drawn).
- `SolarArrayAtb` (panels, and the length and width of one) and `SolarArrayModel` (its size, points, boxes, and solids for the views and the damage scene). A design from a save older than this has no `SolarArrayAtb` and keeps its old wing.
- `SlotPlacement.Pose` carries each part's exact place into the damage scene and the map model.
- `Pulsar4X.Client.Host/Designer/HullAssemblyEditor.cs`: the view. `ShipDesignWindow.SetOnMounts` and `FitHullToList` keep the parts list and the hull together.
- Tests: `HullMountTests` (the arrays in `HullMountTests.SolarArrays.cs`).

## Left open

- No balance pass: the mounts' mass and cost, and the three technologies' cost, are first guesses.
- Only the Warp Tech and Early Tech starts have mounts. Other scenarios show the switch with no mounts on offer.
- Overlap is told by the parts' boxes, so parts that only nearly touch at an angle can be warned of.
- DamageSim3D does not hurt a part by a shot that misses the hull and only goes through what stands outside it, solar panels of either layout included.
- Stock and NPC designs stay on the auto layout.
- Extending a built station still adds parts by the free-point rule, not by hand.
