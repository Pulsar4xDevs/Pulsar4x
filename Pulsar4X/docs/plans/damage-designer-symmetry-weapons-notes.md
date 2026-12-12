# Damage: designer symmetry, mirrored drag, weapons on the armour, arrow nudge, weapon sizes — notes

Status: built 2026-12-12 on `damage/designer-symmetry-weapons`, Layout, Damage, Expanse combat and volume tests pass, **not played**. Delete once played.

Jon, after trying the MCRN ships in the Ship Designer: place things symmetrically; drag a pair together but let a lone part break symmetry; weapons should snap onto the armour; arrow keys to nudge; weapons look far too small.

Parent notes: [damage-layout-contour-snap-notes.md](damage-layout-contour-snap-notes.md).

## What was asymmetric

- **Internal rows.** The spine put the first slot of each row on the centreline and stacked the rest alternately port and starboard, so two crew quarters sat one centred, one to port; three CIWS one centred, two to port, and so on. The validator only checks exposed slots, so this never warned.
- **"No mirror twin" warnings.** Every one came from a single fore sensor pushed off the centreline by the gun arcs (Tachi, Morrigan, Pella, Leonidas). A single slot has no twin to mirror, but the validator still warned.
- Exposed pairs (launchers, autocannons, railgun rows, engines) were already mirrored.

## As built

### Symmetric auto-layout (`AutoLayoutSolver.LayInternals`)

- Each internal row holds at most one slot on the centreline. The rest go in mirrored pairs of one design (and equal protection), stacked outward.
- A design with an odd count puts one on the centreline first, then pairs.
- A lone slot that finds the centre taken starts a new row, centred.
- A pair too wide for an empty row is laid as two lone slots, one centred row each, as the two 3000 m^3 tanks were before.
- Only equally protected slots pair. A ProtectFirst slot keeps the centreline; its less protected twin takes the centreline of the next row aft (`ProtectFirst_SitsOnTheCentreline` changed to say so).
- Every Expanse warship, all three sides, now lays out with no errors and no warnings.

### The odd one out (`LayoutValidator.CheckSymmetry`)

A design with an odd number of exposed slots, none on the centreline, may have one off the centreline alone. A broken pair still warns. This covers the lone sensor and a lone slot the player drags aside.

### Mirrored drag and drop (`ShipDesignLayout`, `ShipLayoutEditor`)

- `MirrorTwinOf(layout, slot)`: the same-design, same-size slot at exactly (x, −y). Failing that, the nearest same-design slot off the centreline that has no mirror of its own, so a pair the player split earlier pairs again. A slot on the centreline has none.
- `MoveSlot(design, slot, twin, x, y)` pins the slot and the twin at (x, −y). A pair dragged onto the centreline meets there (each half its width off it) instead of overlapping.
- While dragging, the twin follows live on every move and is highlighted. Holding **Shift** puts the twin back where it was and the slot moves alone.
- On release, `DropSlot(…, twinId)` lays out, snaps the slot with the twin left out of the snap, and pins the twin at the mirror of where the slot lands. Shift on release: no twin, no snap (as before).
- A slot with no twin (a lone or odd slot) just moves. It may sit off the centreline without a warning.

### Weapons onto the armour (`LayoutSnap.ArmourInset`, `SnapSlot`)

- `ArmourInset(rect, face, hull, fraction)`: how far a slot must move in across a face so the line `fraction` of its depth in sits on the hull's outer face. The hull is taken at its outermost point over the slot's span, so on a 45° slope it sits on the high side. Null when the span misses the hull.
- A dropped **straddler** (gun, launcher, turret) now snaps onto the armour first:
  1. It moves straight across the face it is nearest until its armour line sits on the armour wrapped round the other slots.
  2. It moves out past anything it would overlap, keeping the bulkhead gap off internals.
  3. On the fore or aft face the 0.25 m centreline lock applies.
- It ends exactly half in, half out (tested from outside and from deep inside). Only if its span misses the hull does it fall back to the old slot-to-slot snap.
- Surface and external slots keep the old behaviour, which already stops them flush on the armour.
- **Auto-layout was left alone.** The armour contour is already built through every straddler at its armour line, so auto-placed weapons are never floating or buried. A side-straddler "settle onto the contour" was tried and dropped. The side scan puts straddlers fore-most, where the nose is narrow, so settling them stacked a line of turrets across the nose, and the outer ones buried the inner ones.

### Arrow-key nudge (`ShipLayoutView.NudgeDelta`, `ShipDesignLayout.NudgeSlot`)

- Clicking a slot selects it (yellow border). Clicking empty canvas clears the selection.
- With the designer window focused and no text input active, the arrow keys nudge the selected slot. The mapping follows the nose-left view: **Left** = fore (+X), **Right** = aft (−X), **Up** = starboard (−Y, top of the canvas), **Down** = port (+Y).
- Step: **0.25 m**; **Ctrl**: 0.05 m. The drag grid stays 0.1 m.
- Its twin moves (dx, −dy). **Shift** nudges it alone.
- The nudged slots are pinned and the rest laid out again, which rewraps the armour. A nudge does not snap, so it is never undone.

### Weapon sizes (basemod templates)

Footprints are volume ÷ slice depth (π·D/4, about 12 m on a 16 m hull), so a 3 t gun at steel density came out as a 0.6 × 0.2 m dot. Volumes are now a mount's bulk density, in line with engines (150–250 kg/m^3) and electronics (300):

| Template | Volume was | Volume now | Aspect | Donnager / Tachi footprint, was → now |
|---|---|---|---|---|
| railgun | Mass / 2500 | Mass / 150 | 3 → 6 | Mk-7 0.57×0.19 → 3.25×0.54 m; Keel 0.89×0.30 → 5.11×0.85 m |
| autocannon | Mass / 2500 | Mass / 200 | 3 → 4 | light 0.30×0.10 → 1.23×0.31 m |
| laser-weapon | Mass / 1000 | Mass / 250 | 2.5 → 3 | IR 0.37×0.15 → about 0.9×0.3 m |
| missile-launcher | Mass / 600 | Mass / 200 | (none) | 0.67 → 1.15 m square |
| ciws-turret, point-defence-mount | Mass / 600 | Mass / 250 | (none) | CIWS 0.88 → 1.36 m, PD 1.02 → 1.57 m square |

- Ships grow a little: about +280 m^3 on the Donnager's 9,000.
- The laser stays at /250, not /200, so `ReactorAndSolarArray_…` keeps a 2 t reactor at least a tenth of a 10 t laser.
- `ordnance.json` holds no launcher (the launcher is in `weapons.json`), so it is unchanged.

## Tests

New file `Layout/DesignerSymmetryWeaponsTests` (MCRN scenario):
- every flashpoint design is symmetric and clean;
- `MirrorTwinOf`;
- a pair dragged live and dropped;
- the odd one out dragged off the centreline without a warning;
- a dropped weapon snapping onto the armour from outside and from inside;
- the arrow nudge, mirrored and with Shift;
- the nudge on a lone slot;
- weapon densities and footprints.

Also:
- `AutoLayoutSolverTests.InternalRows_AreSymmetric…`
- `LayoutSnapTests.ArmourInset…`
- `LayoutValidatorTests.SymmetryViolation_LetsTheOddOneOut…`, with the soft-warning test changed to a broken pair
- `ShipLayoutViewTests.NudgeDelta…`

## Defaults chosen without asking

1. Shift means free placement for the whole gesture: no twin, no snap. Ctrl is the fine nudge step.
2. A pair dragged onto the centreline meets there; it is not merged or swapped.
3. The re-pairing rule in `MirrorTwinOf` (nearest unmirrored slot of the same design).
4. The nudge re-lays out the rest, like a drop without snap.
5. Bulk densities 150 (railgun), 200 (autocannon, launcher), 250 (laser, PD, CIWS) kg/m^3.

## Open questions for Jon

1. **PD and CIWS are still internal.** They have no Shape and are not classed as weapons, so they sit inside the hull at the stern. Making them straddling turrets (classing `PointDefenceAtb` as Weapons) was tried. It broke the Leonidas lasers (the odd PD mount lands in the fore row inside their 270° arc) and the Xerxes autocannons (their 180° side arc, clamped to 89° each side, spreads about 50 m along the hull, so any wider straddler on that side blocks it). Should PD and CIWS be exposed turrets? If so, the autocannon/laser arcs need narrowing, or side arcs need a sane spread.
2. **Lone fore sensor.** The single sensor on the Tachi, Morrigan, Pella and Leonidas still sits off the centreline, because the centre is inside the guns' fire arcs. Now it is allowed, but would you rather the sensor fall back to another face, or the guns leave it a gap?
3. **Should auto-layout settle weapons onto the contour?** See "Auto-layout was left alone" above. It needs the side scan to prefer the wide mid-ship first.
4. **Bigger still?** Footprints are bounded by the volume ÷ slice-depth rule: a 3 t gun cannot read like a 3,000 m^3 tank. If weapons should read larger yet, a per-category draw scale (or a footprint not tied to slice depth) is the lever, not density.
