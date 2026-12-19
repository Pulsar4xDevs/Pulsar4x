# Damage: solar wings on the flanks, exposed slots turned to their face — notes

Status: built 2026-12-12 on `damage/solar-autorotate`, Layout, Damage, Expanse combat and volume tests pass, **not played**. Delete once played.

Jon, after trying the Ship Designer: "Solar panels are not auto placing correctly. We might need to auto rotate components that are armor attached too."

Parent notes: [damage-designer-symmetry-weapons-notes.md](damage-designer-symmetry-weapons-notes.md), [damage-layout-contour-snap-notes.md](damage-layout-contour-snap-notes.md).

## What was wrong (Warp Tech start, before the fix)

- **Sensor Sat (3 panels).** The pair sat flush at the middle of the 1.1 m hull. Panel #3 was 13.3 m out to port, with nothing touching it. With 4 panels the second pair was 12.8 m out.
- **Sanctum Adroit Gunship (1 panel).** The panel was at the nose, 3.3 m above the hull (Y 5.2 where the nose is 1.39 wide). The validator then reported "Solar Panel: Slot is on the Fore face; allowed: Both" and "Fore clear arc is blocked".
- **Causes:**
  1. `solarArray` had `ClearArcDeg 180`. The layout clamps that to an 89° half-angle cone, 3 panel-lengths deep, about 57 times as wide as it is deep, starting at the panel tip. Every slot further out had to clear it, which put the next pair 12 m out. On the gunship the cone ran into the cargo hold, so `Settle` stopped the panel short of the hull.
  2. On a hull shorter than the panels bound for one flank, `SideRange` shrank to one point, so a second panel could not go beside the first.
  3. Nothing turned an exposed slot. `RotationDeg` was 0 for every non-internal slot. A starboard panel's zones came out on its outer side, and a fore-pointing gun dropped on a flank kept its barrel along the hull.
  4. The validator judged a slot's face by the hull's bounding box. A slot on the flank beside a narrow nose counted as "Fore".
- Panel sizes were already right. A 100 m² array is 2 m³; its Envelope Aspect 0.25 makes it 4 times as long across the hull as along it, so it reaches out from the flank like a wing.

## As built

- **Data:** `solarArray` `Placement.ClearArcDeg` 180 → 0 (basemod `energy.json`). A plan-view cone does not describe shading.
- **Own frame and turn (`LayoutRules.NaturalFace`, `RotationFor`, `MirrorFace`).**
  - A slot's own frame points out of the first of its faces, in the order fore, aft, port, starboard.
  - With no faces given, it points aft for engines; port for solar, radiators and antennas; fore for everything else.
  - `RotationFor(natural, face)` is the counter-clockwise quarter turn from one to the other, the same sense `ShipSceneBuilder.ZoneBounds` uses.
  - A twin takes `RotationFor(natural, MirrorFace(face))`:
    - a fore-pointing gun is 90° on port and 270° on starboard (−θ);
    - a port-pointing panel is 0° on port and 180° on starboard.
- **Auto-layout (`AutoLayoutSolver.AssignFaces`).** Once faces are chosen, every exposed slot that is not pinned and not a mount gets its turn. A quarter turn swaps length and width before the outline and placement stages.
- **Short hulls (`AutoLayoutSolver.SideRange`).** Sometimes the surface and external slots bound for one flank do not fit along its straight part. Then their centres may run to the hull's ends, and the scan starts where that row, centred on the hull, begins. Result:
  - Sensor Sat: pair fore, odd panel aft, all flush.
  - 4 panels: two pairs, fore and aft, mirrored.
  - Long hulls are unchanged.
- **Face from the contour (`LayoutRules.OutwardFace`).**
  - Takes the outward normal of the outline edge nearest the rect (touching first, then nearest its centre) and turns it to the nearest of the four faces.
  - On a 45° edge it takes whichever of the slope's two faces `FaceOf` gives, else the fore/aft one.
  - The validator uses it for ForbiddenFace and for the arc direction. At a step or corner it still accepts the bounding-box face when that one is allowed. This keeps the gunship's fore sensor legal (see open question 2).
- **Drop snap (`ShipDesignLayout.DropSlot`).** Each snap round first turns a surface, external or straddling slot that is not mounted on another slot. It points out of the face it was dropped on, and its twin is pinned with the mirrored turn. The slot is then snapped with its new footprint. Shift-drop (no snap) does not turn.
- **No change was needed** in `ShipSceneBuilder` (it already turns zones by 0/90/180/270) or in the editor drawing (footprints are axis-aligned after the turn). The drag preview does not turn the slot; it turns on release.

## Tests

- `Layout/SolarAutoRotateTests`:
  - a probe with 1–4 wings: flush, outward, mirrored, no errors;
  - Sensor Sat and Gunship panels flush with no solar problems;
  - the `RotationFor` table and the twin formula;
  - auto-laid guns 90/270/0 with swapped size, engines 0, solar 0/180;
  - `OutwardFace` on a stepped nose and on 45° slopes;
  - the validator: solar beside a tapered nose is not ForbiddenFace;
  - a dropped laser pair turns 90/270 and stays mirrored, then turns 180 alone on aft;
  - a dropped odd panel on starboard turns 180 and snaps on.
- `Damage/ShipSceneBuilderLayoutTests.TurnedSolarWingsAndGuns_GiveBlocksInsideTheirPlacement_TurnedWithThem`: the panel zone starts at the hull on both flanks, and the turned laser's blocks run out from the flank.

## Open questions for Jon

1. **True 45° turns.** `RotationDeg` is quarter turns only. The validator, the API pin command and `ShipSceneBuilder` all reject or ignore anything else, and every footprint is an axis-aligned `RectM`. A slot on a 45° slope is turned to one of the slope's two faces. Turning it to the slope itself (`atan2(ny, nx)`) needs rotated footprints through the solver, snap, contour, validator and damage scene. Do you want that?
2. **Gunship fore sensor floats.** It sits about 0.6 m above the stepped nose. `Settle` stops it because its own 60° arc would cross the hull. This was already so before this branch; logged in agent-notes.
3. **Wide arcs.** Weapons and sensors with `ClearArcDeg` 180–270 are clamped to 89° half-angle cones, which block almost everything beside them. Should arcs over 178° mean "the half-plane in front", or be dropped from layout?
4. **Where a single panel goes on a big ship.** The side scan takes the fore-most free spot, so the gunship's one panel sits on the nose flank beside the lasers. Prefer amidships for solar?
5. **Live turn while dragging.** The slot turns only on release. Should the drag preview turn it as it crosses a face?
