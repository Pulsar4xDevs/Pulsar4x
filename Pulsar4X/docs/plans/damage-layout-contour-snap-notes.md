# Damage: contoured armour and drop snapping — notes

Status: built 2026-12-12 on `damage/layout-contour-snap`, Layout and Damage tests pass, **not played**. Delete once played.

Jon, after trying the Ship Designer: "can we bring back the old armor that tried to contour to the components? and after the player drags a component to a new location, it should try move/snap towards the component its next to." Added while it was being built: the designer shows the ship nose to the left.

Parent notes: [damage-designer-layout-ui-notes.md](damage-designer-layout-ui-notes.md) (its open questions 4 and 5 are answered below), [damage-wire-layout-scene-notes.md](damage-wire-layout-scene-notes.md).

## The old armour

Before `f19c50dd3` the armour came from `DamageComplex/EntityDamageProfileDB.ArmorVertex`. It held one point per component row: x the row's running length, y half its width times its count. `ComponentPlacement.CreateShipBmp` drew straight lines between those points, mirrored about the centreline. So each section got its own width, joined by slopes. The layout that replaced it wrapped one chamfered box round everything.

## As built

### Contoured armour (`GameEngine/Ships/Layout/HullContour.cs`)

`HullContour.Outline(parts, gapM, armorM, straddleInsideFraction, extraM = 0)` returns the outer face of the armour as a simple, usually concave polygon. The algorithm:

1. Every **internal** slot, pinned or not, is grown by bulkhead gap + armour (+ `extraM` for the skin).
2. Every **straddler** adds only the part of it inside the armour line. That part is `straddleInsideFraction` of its depth, on the side away from the face it is on (`HullContour.InsidePart`). It is not grown, so the armour line crosses the straddler at that fraction.
3. Surface and external slots are left out.
4. Each grown rect is a "tent": flat at its port (or starboard) edge over its own length, falling away at 45° beyond it. The port edge of the outline is the highest tent at each x, and the starboard edge the lowest. Wide sections step down to narrow ones in 45° slopes, as the old armour did, instead of a box.
5. The four end corners are cut at 45° by `min(e, 2e − √2·gap)`, the old box's chamfer (e = gap + armour), so the cut keeps the bulkhead gap. Corners are cut only on the internals' edge, never into a straddler. Sections of the same width meet flat, with no notch at the bulkhead.
6. A keel along the centreline, gap + armour each side (at least 1 mm), joins parts that are far apart. The outline is always one piece, and its top edge never crosses its bottom edge.
7. The edges are exact. Both are piecewise linear in x with slopes −1, 0 and +1. They are sampled at every possible bend: the span ends, the crossings of flanks with levels, with each other, and with the end cuts. Points on straight runs are then dropped. The output is deterministic and does not depend on input order.

The spaced-armour skin is the same outline with `extraM` = the style's `SpacedArmorGapM`. The end cut grows by `g(2 − √2)`, as before.

### Solver (`AutoLayoutSolver`)

- Stage 3 still sizes a working box. Straddlers and externals are placed against it, as before.
- After the straddlers and inner mounts are placed, the solver computes the contour (and skin). Each surface or external slot found by the normal scan then **settles** straight inward (`Settle`):
  - a surface slot until it sits on the armour;
  - an external until it stands `ExternalStandoffM` off the skin, or off the armour when there is no skin.
  - It stops short of any slot, any arc, or a spot where its own arc would cross the armour. A port/starboard twin pair moves only as far as both can (binary search on the distance).
- The final `ShipLayout.ArmorOutlineM` and `SpacedArmorOutlineM` are the contour round the final placements. `Side` is worked out against the contour.
- Pinned internals are in the contour, so a pinned internal dragged outward no longer leaves an `InternalOutsideHull` error. That answers designer notes question 4.
- **Bonus (quickstart overlaps, designer notes question 5).** The fore/aft and side scans used to fall back to a spot on top of other slots when no spot kept every arc clear. Two new fallbacks fix that: `FreeForeAft` and `FreeAlongSide` step outward row by row past whatever is in the way, until a spot overlaps no slot (arcs are ignored there). This changes two designs:
  - The WarpTechStart Sanctum Adroit Gunship and the Ob'enn Dropship no longer report `OverlappingSlots`. They now report `BlockedClearArc` on their two lasers instead. The lasers fill the whole nose, and the sensor dish may only go fore (style `SensorFace`), so the dish now sits in front of the lasers' fire arcs. That is a conflict in the design, not in the solver (question 3).
  - The Sensor Sat's third solar panel no longer lands on the first.

### Geometry (`LayoutGeometry.cs`)

- `Polygon2` now works with concave (simple) polygons:
  - `IntersectionArea(RectM)` clips the polygon against the rect.
  - `IntersectionArea(Polygon2)` needs at least one of the two to be convex.
  - `SignedDistanceInside` is exact: the distance to the nearest edge, negative outside (an even-odd test decides the sign).
  - `ClippedBounds` is unchanged in behaviour.
- `RectM.ToString()` prints only the centre and size. The record's own `ToString` recursed through `MirroredY` until the stack overflowed, so a failing assertion that printed a `RectM` used to crash the test host.
- `LayoutRules.Depth` (used for protect-priority warnings) is measured against the outline's **bounding box**, not the contour (question 2).

### Snapping (`GameEngine/Ships/Layout/LayoutSnap.cs`)

`LayoutSnap.Snap(drop, obstacles, hull = null, centrelineM = 0.25)` is a pure function. Obstacles are `SnapObstacle(Rect, ClearanceM, Target)`. The rules, in order:

1. **Centreline.** A slot dropped within 0.25 m of the centreline goes onto it, if that spot is free.
2. **Dropped on something.** If it overlaps any obstacle (each grown by its clearance) or the hull, it moves out to the nearest spot that overlaps nothing. The candidate spots line it up flush with an obstacle edge on x, on y, or both, or push it straight out of the hull along an axis. The nearest wins. Ties go to the smaller one-axis move, then fore, then port.
3. **Dropped in open space.** It moves straight toward the nearest **target** obstacle along the gap vector until it touches:
   - When the target overlaps it on one axis, the move is along the other axis and ends flush edge to edge.
   - When it is diagonal to the target, the move ends corner to corner.
   - It stops at the first contact with any obstacle or with the hull. The final edge is set exactly onto the obstacle edge, so no hair of gap or overlap is left.
4. **Already touching** anything: it stays put. Snapping a snapped slot again changes nothing.
5. **Ties.** Equal neighbours either side (the centreline case) go to the obstacle listed first. Callers list obstacles in slot id order, so the result never flickers between twins.

`LayoutSnap.SnapSlot(layout, slotId, inputs, style, armorM)` applies the rules to a placed slot:

- A slot it is mounted on, or one mounted on it, is not an obstacle.
- **Targets** are pinned slots and internals. Unpinned surface, external and straddling slots are placed against the hull again at every layout, so they only block the move.
- **Clearance:**
  - an unpinned internal neighbour: the bulkhead gap, because the next layout would push it that far;
  - a dragged internal next to a straddler: the gap, because the solver keeps straddlers that far off the internals;
  - a dragged internal next to a surface or external slot: the gap + armour, so the armour fits between them;
  - everything else: 0.
- **Hull:** a dragged surface or external slot also stops on the outside of the armour outline (`hull`). An internal or straddler does not, because the armour wraps round it.

`ShipDesignLayout.DropSlot(design, slotId, data, snap)` is what the designer does on mouse release:

1. `RefreshLayout`: the rest flow around the dropped slot.
2. With `snap`: `SnapSlot`, `PinSlot` at the snapped centre, `RefreshLayout`. This repeats until the slot stays put, at most `MaxSnapRounds` (3) times.

`ShipDesignLayout.Recontour(design, layout, data)` wraps the contour again round the slots where they are now, without moving any slot.

### Designer (`ShipLayoutEditor.cs`, `MissileStackCanvas.cs`)

- **Nose left.** `PlanTransform` is now `(Origin, MaxX, MinY, Scale)`. The plan is turned half a turn on screen: +X (the nose) points left, +Y (port) points down, still seen from above, so nothing is mirrored (question 1).
  - Drawing, hover hit tests (`ToPlan`), drag deltas and snapping all go through the same transform. A drag to the left moves a slot fore (tested).
  - `PlanTransform.ToScreen(RectM)` gives the screen box (top-left, bottom-right) for slot drawing.
  - The "NOSE +X" arrow points left from the nose. "STARBOARD −Y" is at the top left and "PORT +Y" at the bottom left. The help text says so.
- **Contoured armour drawn.** The armour fill uses `AddConcavePolyFilled`, because the contour is concave.
- **While dragging,** each move calls `PinSlot` and then `Recontour`, so the armour follows the slot and the Layout Check has no false "outside hull" error mid-drag.
- **On release,** `DropSlot` runs with `snap: !Shift`. Snapping is on by default; holding **Shift** while releasing keeps free placement.
- **Missile Designer** uses the same transform, so its stack is now nose left as well. Its "NOSE" label moved to the left of the nose, the length dimension moved below the stack, and the payload-bay child shift now uses `MaxX`.

### Damage scene (`ShipSceneBuilder`)

- The four bounding-box plates are replaced by a ring of plates lining the inside of the contoured outline, as thick as the armour:
  - one `Rectangle` block per axis-aligned edge;
  - a 45° edge is cut into pieces of at most 0.5 m (at most 8 per edge), each the bounding box of its stretch of plate.
- Ids are `armor.<edge>` or `armor.<edge>.<piece>` (`ShipSceneBuilder.ArmorPrefix`). The old `ArmorFore`/`ArmorAft`/`ArmorPort`/`ArmorStarboard` constants are gone.
- Each plate's mass is its own length × thickness × slice depth × density, so the ring weighs perimeter × t × depth × ρ.
- The slice outline and the 3D plates (one per edge) were already built from `ArmorOutlineM`, so they follow the contour unchanged. The simple engine still takes the first armour block a ray enters, now one that lies along the contour the player sees.

## Tests

New tests:
- `Layout/HullContourTests`: the contour hugs each section; it has only axis and 45° edges; there is no notch between same-width sections; a keel joins a far slot; a straddler crosses at its fraction; surface and external slots are not wrapped; the skin stands off; the result is deterministic; area and distance are exact on a concave polygon; a pinned internal dragged outboard gives no `InternalOutsideHull`.
- `Layout/LayoutSnapTests`: pull in until flush; nearest wins; hull stop and push-out, including on a 45° edge; overlap push-out; crowd; idempotence; twin ties; centreline; clearance; diagonal; non-target slots; `SnapSlot` on the warship.

Additions to existing files:
- `ShipDesignLayoutEditTests`: `Recontour`, and `DropSlot` with and without snap, including that the slot has settled.
- `ShipSceneBuilderLayoutTests`: the armour lines the contour and weighs what its perimeter does.
- `ShipLayoutViewTests`: nose left and port down, a drag delta, the screen box and the hit test.

Updated: `ArmorOutline_IsASimpleContour…` (it was "convex"), `DamageGameTests` (at least one plate per edge, not 4).

## Defaults chosen without asking

1. **Half a turn, not a mirror.** Nose left, so port is down on screen (see question 1).
2. **Slopes.** Wide-to-narrow steps fall at 45°. Not a square step, and not the old straight line from one section's end to the next.
3. **Keel.** The keel is gap + armour each side of the centreline.
4. **No mirroring of the armour.** It hugs each side on its own, so an odd row or an off-centre pin bulges one side only.
5. **Settle.** Surface and external slots settle onto the contour, so a sensor dish is flush with the armour even where a section is narrow.
6. **Snap distance.** It always runs to the nearest target, however far away the slot is dropped. A corner-to-corner contact counts as flush.
7. **Centreline lock.** 0.25 m.
8. **Shift on release.** Shift is read at the moment of release, not at the start of the drag.
9. **Missile Designer.** It turns nose left too, because it shares the transform.

## Open questions for Jon

1. **Port up or down?** With the nose left and the view still from above, port is down. A mirror would keep port up, but would show the ship from below. Which do you want?
2. **Protection depth.** Should the protect-priority warning measure depth to the contoured armour? It is the real armour, but then a bridge in a narrow nose always counts as shallower than a wide mid-section, and the stock warship warns. For now depth is measured to the box round the outline, as before.
3. **Gunship and Dropship lasers.** Their two 30 m lasers straddle the whole nose. The sensor dish may only go fore, so it now sits in the lasers' fire arcs (`BlockedClearArc`) instead of on top of them (`OverlappingSlots`). Options: let sensors fall back to another face when theirs is full, have the fore row leave a centre gap for fore surface mounts, or change the designs.
4. **Armour mass.** `ShipDesign` still takes armour mass from the old `EntityDamageProfileDB` revolved estimate. The damage scene's plates now weigh perimeter × thickness × slice depth × density. Should the design's mass use the contour too? That is out of this branch's files.
5. **Slope angle.** 45° matches the corner cut. Would steeper (tighter) or gentler (smoother) slopes read better?
6. **Snap clearance.** Internals snap a bulkhead gap off unpinned internals, because the solver would push them that far anyway. Should internals instead pack flush (zero gap), with the solver changed to allow that next to pinned slots?
7. **Snap while dragging.** Today it snaps only on release. Do you want a live preview of where it will snap while you drag?
8. **Diagonal drops.** A drop diagonal to its neighbour ends corner to corner. Should it slide on to share an edge?
9. **Straddler face.** While dragging, a pinned straddler's face (and so which part of it the armour crosses) is taken from the old outline. The solver uses the face it placed it on. Fine as is?
10. **Plate pieces.** 45° plates are cut into pieces of at most 0.5 m (at most 8 per edge), each a bounding box, so a ray can meet armour up to about half a plate's width outside the true slope. Is that close enough for the simple engine, or should `SceneBlock` gain a polygon or rotated-rect shape?
