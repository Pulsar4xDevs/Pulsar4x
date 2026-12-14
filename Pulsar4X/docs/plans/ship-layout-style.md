# Ship layout style: player-tweakable rules and nose shapes

Status: built 2026-12-14 on `layout-style` (off DamageBranch 3e93f4252), focused tests pass, **not played**. Delete once played.
The design below is what was planned; **As built** says where the build differs.

Jon's two requests:

1. Make the auto-layout rules tweakable in the Ship Designer: edit a design's overrides (each field can inherit from the faction
   style), save and edit faction house styles, live re-layout preview, and the useful `LayoutSettings` knobs per style. Persist in
   saves (house styles on the faction, overrides on the design) through the existing command path; old saves keep loading.
2. Ships look "hammerheaded": the armour contour cuts its ends at 45° round the internals, and wide fore items (sensors default to
   the fore face) stick out at the nose. Add a nose shape rule (Cut45 / Rounded / Blunt) with a length knob, and a stern shape if
   cheap. Rounded is the new default; designs with saved layouts keep them until laid out again. The new shape must reach the
   designer view, the true-scale map outline, external parts and the damage scene (plates follow the curve). The validator must
   accept it.

## Current rules (before this branch)

All in `GameEngine/Ships/Layout`. Plan view, metres: +X fore, +Y port.

- **Style** (`LayoutStyle`, every field nullable; `ResolvedLayoutStyle` with everything set). A design names one style by id
  (`ShipDesign.LayoutStyleId`): a built-in preset (`LayoutStylePresets`: Balanced Warship, Slim Freighter) or the defaults.
  `LayoutStyle.Merge/Resolve` can layer a design-scope style on a faction style, but nothing used it: designs had no overrides and
  factions had no styles of their own. The designer offered only a dropdown of the presets.
- **Style fields**: `TargetAspect` (internal length:width, 4), `CoreOrderForeToAft` (spine order, bridge first; engines always
  aft-most), `ProtectFirst` (categories / slot ids / design ids kept nearest the centreline), `SolarFace` (both sides),
  `SensorFace` (fore), `BulkheadGapM` (0.5 m between internals and armour and between spine sections), `SpacedArmor` (off),
  `SpacedArmorGapM` (1 m), `Symmetric` (on: port/starboard pairs mirror).
- **Solver knobs** (`LayoutSettings`, one global default): `StraddleInsideFraction` (0.5 of a straddler's depth inside the
  armour line), `MountSpacingM` (0.25 m between neighbouring exposed slots), `ExternalStandoffM` (0), `DefaultPlumeHalfAngleDeg`
  (15°), plus tolerances and scan limits.
- **Solver stages** (`AutoLayoutSolver`): classify each slot (internal / surface / external / straddle, allowed faces, clear arc);
  lay the internal spine fore to aft in rows, each row symmetric; size a working box (internals + gap + armour); put the fore and
  aft straddlers in centred rows across the box's ends and the side straddlers along its straight sides; place surface and
  external slots outside on their face, clear of every arc, then let them settle in onto the contoured armour; place mounts;
  wrap the final contour.
- **Contour** (`HullContour.Outline`): every internal grown by gap + armour, plus the inside part of every straddler, becomes a
  "tent" (flat over its length, falling away at 45°). The outline's port edge is the highest tent at each x, starboard the lowest.
  The four end corners are cut at 45° by `min(e, 2e − √2·gap)` (e = gap + armour). A keel joins separate parts. Surface and
  external slots are left out, so a fore sensor sits in front of the hull's narrow end.
- **Validator**: internals inside, exposed slots not buried, on an allowed face (taken from the contour edge nearest them), arcs
  clear of slots and hull, no overlaps; warnings for protection order and symmetry.

## Design

### Style fields added

On `LayoutStyle` (nullable, so a design override can inherit) and `ResolvedLayoutStyle`:

| Field | Default | Meaning |
|---|---|---|
| `NoseShape` | `Rounded` | `Cut45` (the old 45° corner cut), `Rounded` (elliptical cap from full width to a round tip), `Blunt` (flat front, rounded corners). |
| `NoseFineness` | 0.5 | Rounded: nose length as a share of the hull width (0.5 is a hemisphere, 1 a long bullet). Blunt: corner radius as a share of half the width. |
| `SternShape` | `Cut45` | Same choices for the stern. Cut45 by default so engine rows keep their square stern. |
| `SternFineness` | 0.5 | As `NoseFineness`. |
| `StraddleInsideFraction` | null (solver's 0.5) | Per-style `LayoutSettings` knob. |
| `MountSpacingM` | null (0.25) | Per-style knob. |
| `ExternalStandoffM` | null (0) | Per-style knob. |
| `PlumeHalfAngleDeg` | null (15) | Per-style knob: default engine plume half angle. |

The four knobs stay null in the defaults, meaning "the solver's `LayoutSettings`", so a solver built with its own settings (tests)
is not overridden. `ResolvedLayoutStyle.ApplyTo(LayoutSettings)` returns the settings with the style's knobs on top; the solver,
validator, re-contour and snap all use it.

### Where styles live

- **House styles**: `FactionInfoDB.LayoutStyles` (list of `LayoutStyle`, faction scope). Saved with the faction; an old save has
  none (the list initialiser stands).
- **A design's base style**: `ShipDesign.LayoutStyleId` as before. It may now also name a house style. Lookup order: the faction's
  house style with that id, else a preset, else the defaults.
- **A design's overrides**: `ShipDesign.LayoutStyleOverrides` (a `LayoutStyle`, design scope, only the set fields count). Saved
  with the design; null in old saves.
- **Finding the faction from a design**: a design only stores its faction's id. It gets a non-saved link to its
  `FactionInfoDB`, set by the constructor, `Recalculate(faction)`, and after a load by `FactionInfoDB`'s `[OnDeserialized]`.
  Without the link (a bare design in a test) house styles are not found and the presets/defaults are used.
- `ShipDesignLayout.StyleFor(ShipDesign)` resolves base + overrides; the layout's `StyleId` stays the base id.

### Commands (Api; no GameEngine types)

- `ShipLayoutStyleDto`: id, name and every style field as nullable primitives (enums as their names, faces as flag names,
  spine order as category names).
- `SaveShipDesignCommand` gains `LayoutOverrides` (null keeps the design's overrides, an all-null DTO clears them).
- `SaveLayoutStyleCommand(factionId, style)`: create or replace a house style by id; rejected if the id is a preset's or
  "default", or the resolved style has problems.
- `DeleteLayoutStyleCommand(factionId, styleId)`: remove a house style; designs naming it fall back to the defaults the next
  time they are laid out.

### Designer UI

The layout toolbar keeps the style dropdown (now defaults, presets and the faction's house styles) and gains a **Style…** button
that opens a **Layout Style** window for the working design:

- One row per field: an **Inherit** checkbox (ticked: the value comes from the base style, shown greyed) and an editor when
  unticked. Every change re-lays the working design out at once (live preview in the layout view) and marks the design unsaved;
  the overrides go to the server with the save.
- **Save as house style**: name it; the resolved style (base + overrides) becomes a new house style, the design switches to it and
  its overrides clear. **Update house style** (when the base is a house style) folds the overrides into it. **Delete house style**.
  These are faction commands, sent at once.
- So the override fields are also the edit buffer for a house style: tweak with live preview, then fold in.

### Rounded and blunt noses (`HullContour`)

The nose cap replaces the 45° fore cut. Worked on each edge (port, starboard) as heights over x, like the tents:

1. **Held parts**: the internals (grown by gap + armour) and, with a non-Cut45 nose, the inside part of every fore-face straddler
   *and fore-face surface slot* (sensors). The nose must contain them all, so a wide fore row is wrapped by the curve instead of
   poking out as a box: that is what removed the hammerhead.
2. **Length**: `a = NoseFineness × W` (Rounded) or `NoseFineness × W/2` (Blunt), W the full width of the held parts.
3. **Base station x0**: scan back from the front of the held parts in small steps while the cap still contains every held part
   (each tent's flat top must lie under the cap at its front end); the most aft such x0 wins. The cap's height at x0 is the
   edge's own height there (or a held part ahead of it, if taller), so the nose joins the hull without a step.
4. **Profile**: nodes at equal angles θ (12 steps): x = x0 + a·sinθ, h = R·cosθ (Rounded), h = R − r + r·cosθ with r = min(a, R)
   (Blunt). Between nodes the outline is the straight chord, and containment is checked against those chords, so the polygon,
   not just the ideal curve, holds every internal.
5. **Tip limit**: the tip may not pass the outer face of any held fore item, so a tucked sensor or gun still straddles and its fore
   arc stays clear of the hull. If it would, the nose is shortened (largest length that fits, by bisection).
6. Side straddlers and other straddlers are still added as tents on top, so a gun beside the nose still crosses the armour.
7. The spaced-armour skin uses the same cap grown by the skin gap.

The stern uses the same code mirrored, holding aft straddlers (engines) and aft surface slots.

### Solver changes

- With a non-Cut45 nose, fore-face surface slots (sensors) join the fore straddler row (centred, crossing the armour line at
  `StraddleInsideFraction`) instead of being placed outside and settled: they are tucked into the nose. Same for the stern.
- The side straight part (where side straddlers and externals go) ends where the nose and stern caps begin
  (`HullContour.EndStations`), so side guns and panels are not put on the curve.

### Other consumers

- Designer view, true-scale map outline (`GameProjector.HullOutlineOf`), damage scene (`ShipSceneBuilder.AddArmor`) and armour
  breaches all read `ShipLayout.ArmorOutlineM`; the curve is a polygon, and every slanted edge is already lined with plates cut
  into ≤ 0.5 m pieces, so the plates follow the curve with no change there.
- `ShipExternalParts`: a surface slot the armour crosses (a tucked sensor) is drawn clipped like a straddler (its outside part).
- `ShipDesignLayout.Recontour` (drag preview) and `LayoutSnap` pass the style's nose/stern and inside fraction, and give surface
  slots their face so tucked sensors stay held.

### Old saves

- Saved layouts are kept as they are: loading never re-lays a design out, so old designs keep their 45° noses until laid out
  again (Auto-Layout, an edit, or a save in the designer). Then the new Rounded default applies unless a style or override says
  Cut45.
- Old saves have no house styles and no overrides; both default to empty.

## As built

Commits on `layout-style`: f4abbc4a0 (shapes, knobs, solver), 31ea1ae42 (house styles, overrides, commands), 8ace14552 (designer
panel), 20d97f8cb (plate test).

Differences from the design above:

- **Only fore and aft straddlers are held by a cap.** Sensors and other surface slots are *not* tucked into the nose: tucking them
  buried them or blocked their arcs. They are placed outside as before; the working box is stretched to the cap's tip so they go
  ahead of it. So a wide fore sensor still stands in front of the (now round) nose.
- **The fore straddler row is straight**, at the one station (`HullContour.CapStation`) where the cap is still as wide as the row,
  and each item at least the bulkhead gap clear of the internals behind it. A row that follows the curve collapsed the cap.
- **Tip limit**: the tip stays behind the outer face of every held straddler; if the full length would pass one, the length is
  bisected down to the longest that fits.
- **Cap profile** (`HullContour.Cap`): x = x0 + a·sinθ, h = r − c + c·cosθ over 12 chords, c = r for Rounded and min(a, r) for
  Blunt, a = fineness × width (× ½ for Blunt). Port and starboard keep their own r, so a lopsided hull gets a lopsided nose. Over a
  cap, straddler tents drop their outward 45° flanks (a side turret's flank used to cover the nose).
- **Fallback** (`AutoLayoutSolver.Solve`): a shaped end is kept only when it adds no layout error (by code and slot) that the plain
  cut ends do not also have. Otherwise it tries Blunt instead of Rounded, then a cut stern, then a cut nose, and lastly both cut.
  `ShipLayout.Ends` records the ends used (old saves read as cut), and `Recontour` and `LayoutSnap` use it. In the quickstart, 9 of
  10 designs get the rounded nose; the Sanctum Adroit Gunship falls back to Cut45 (its fore sensor finds no clear fore spot).
- **Side range**: only side straddlers are kept on the straight part between the caps. Surface and external slots use the whole
  box and settle onto the curve (otherwise Sensor Sat's wing pair was pushed out a row).
- **DTO** is `ShipLayoutRules` (no id or name; those are command fields): `SaveLayoutStyleCommand(faction, id, name, rules)`.
  `LayoutStyleRules.ToRules/FromRules` convert. House style ids are made from the name ("house-" + slug, numbered if taken).
- **UI**: no separate window. A **Rules >** button on the layout toolbar (highlighted when the design has overrides) opens a
  **Layout Rules** panel beside the canvas, above the Layout Check, so the check updates live with the preview. Editable there:
  nose/stern shape and fineness, length/width, bulkhead gap, symmetric, spaced armour and its gap, sensor and solar faces, share
  inside the armour, mount spacing, standoff, plume angle; plus Inherit all. Spine order and protect-first are not editable in the
  panel (they pass through Save as house style unchanged).
- `ShipExternalParts` needed no change (no tucked sensors); straddlers are clipped at the outline, curve included.
- Tests: `HullEndShapeTests` (contour, solver default and fallback contract, style merge/apply/problems), `LayoutStyleRulesTests`,
  two command/save tests in `ShipDesignSaveLayoutTests` (house style + overrides survive `Game.Save/Load`, refusals),
  `ShipSceneBuilderLayoutTests.ARoundedNose_IsLinedByAPlatePerCurveSegment`. The focused set has only the two failures already
  on the base commit (MCRN arc errors, missile body aspect).

## Open questions

1. Re-saving any design re-lays it out (that was already so), so the first save of an old design in the designer gives it the
   rounded nose. A built design changes its look on the map too, and its armour plate ids (by outline edge) shift. Should built
   designs keep Cut45 unless the player changes the nose explicitly?
2. Rounded nose caps add length in front of the internals (a hemisphere is half the hull width long). The armour mass still comes
   from the old `ArmorVertex` profile, not from the outline, so the nose is free. Should armour mass follow the outline?
3. A wide fore row (several sensors plus an odd gun) makes the nose bulge to wrap it. Should sensors spill to the flanks behind the
   nose instead when the row is wider than the hull?
4. House styles are faction-wide; deleting one leaves designs naming it on the defaults at their next re-layout. Should delete be
   refused while designs use it?
5. When a shaped end would add a layout error the solver silently uses a plainer one (the gunship gets Cut45). Should the designer
   say so ("Rounded nose did not fit: using Cut 45°")? The panel shows the style's nose, not the one used.
6. Sensors are not tucked into the nose, so a sensor wider than the tip still stands proud in front of it. Tuck them (and accept
   their arc rules), or let a sensor row spill to the flanks?
7. House styles reach the designer through its in-process `FactionInfoDB`. A networked client would need them pushed like the
   component designs.
8. The panel re-lays out on every slider move; with the fallback one change can run up to five solves. Fine for the quickstart;
   may lag on very large designs. Re-lay out on release instead?
