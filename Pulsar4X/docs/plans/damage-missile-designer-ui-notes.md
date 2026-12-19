# Damage: Missile Designer UI — notes

2026-12-12. Branch `damage/missile-designer-ui`. A live Missile Designer window, replacing the parked `Parked/OrdnanceDesignWindow.cs` (still parked and not compiled; left alone). UI and tests only: no engine, API or data change. The engine and data side of missiles (including MIRV) belongs to the parallel `damage/mirv-bpl` branch.

**Not yet checked in the running client.** The GUI could not be run here. The build is clean and the pure helpers are unit tested, but nobody has looked at the window, the canvas drawing, or the layout and sizing yet.

## Before this branch

- No live UI made missiles. `OrdnanceDesignWindow` is excluded from the build ("parked pending their API-layer port"). It called `new OrdnanceDesign(...)` straight on engine state, and it had bugs (combo indexes never advanced, a payload picker mixed up with the design picker).
- Missile parts are component designs, made in the Component Designer: `missile-payload` (warhead, trigger), `missile-srb` (engine), `missile-electronics-suite` (guidance). The launcher's ordnance combo (`OrdnanceSelectionList`) only picks an existing missile design.
- No command creates an `OrdnanceDesign`; `Pulsar4X.Api` has none, and neither has `CommandTranslator`.
- The fuze is the payload component's `TriggerTypes` (Contact, Timer, Prox, Depth), fixed when the payload is designed. In flight, proximity uses `MissileGuidanceDB.DefaultProximityRadius_m` (50 m). The timer is set to the predicted intercept time at launch. No design field holds a standoff or a delay.

## As built

- **Window**: `MissileDesignWindow` (`Pulsar4X.Client.Host/Designer/MissileDesignWindow.cs`), "Missile Designer". It is a toolbar button, "Design a new Missile", using the existing `Img_DesignOrdnance` icon, Order 120 (after component 100 and ship 110). Faction data comes through `IDesignDataProvider`. The part lists are rebuilt when the number of component or missile designs changes.
  - **Left: Missile Designs.** "New" starts a fresh draft. Clicking a design loads it into the draft (`MissileDraft.FromDesign`). The tooltip shows wet/dry mass.
  - **Middle: controls.**
    - Name, plus a button that opens the Component Designer.
    - **Warhead / Payload**: a combo of missile payload designs, a count, and a stats table from `MissileWarheadSummary`.
      - HE: TNT equivalent, blast energy and radius, fragment count, mass, speed and cone.
      - Shaped charge: liner, then jet mass and speed and an estimated steel penetration.
      - Laser and submunitions: marked "not delivered yet". The submunitions line names the child design and its count.
    - **Fuze**: radio buttons Contact / Proximity / Timer. Proximity adds a standoff (m) input; Timer adds a delay (s) input. Picking a payload sets the mode to that payload's trigger. When the mode and the payload's trigger differ, a "Use <payload> (<trigger>)" button appears if a payload of the same kind exists with the chosen trigger. Validation messages are coloured red (error), yellow (warning) or grey (info).
    - **Guidance / Sensor**: a combo with "(none)". It shows the guidance type.
    - **Engine & Fuel**: an engine combo, a count, and fuel in kg.
    - "Other parts": rows of a loaded design that fit no slot. They are listed and kept.
    - **Create Design**: disabled, with a tooltip explaining why (see open question 1).
  - **Right: stack canvas, then readouts.**
    - The canvas is `MissileStackCanvas`, 40% of the column height, between 160 and 340 px.
    - Performance table: wet/dry mass, length, diameter, volume, delta-V, thrust, burn time, launch and burnout acceleration (m/s² and g), body kinetic energy at full delta-V (the kinetic/contact yardstick), and fuel fraction. Warnings appear for no engine, no fuel, or parts that cannot mount on a missile.
    - **Launcher Fit** table: every launcher design in the faction (obsolete ones can be hidden) with max mass, calibre and length, and a Fits/No result. The first problem is shown inline; the tooltip lists them all. A summary line gives the count, e.g. "Fits n of m".
- **Stack canvas** (`MissileStackCanvas`): a side view with the nose to the right, drawn the same way as the ship layout canvas.
  - Same dark background and centreline. Colours are shared: `MissileStackView.ColourGroupOf` maps sections onto `LayoutColourGroup`, so a warhead is Weapon red, a payload bay is Cargo brown, guidance is Sensor cyan, fuel is Fuel yellow and the engine is Engine orange.
  - The casing outline has a straight conical nose cone and two tail fins.
  - Labels are drawn when they fit, and the hovered section is outlined in white.
  - Also: an L / Ø dimension line, a "NOSE" marker, the shared 1/2/5 scale bar (`ShipLayoutEditor.ScaleBar`, now `internal`), and a legend of the kinds present.
  - Tooltip: name, kind, mass, x range and, for a payload bay, its contents.
  - A payload bay draws its child missile inside it, outline only, with "xN" (the nested-payload slot).
- **Pure helpers** (`Pulsar4X.Client.Host/Designer/MissileDesignView.cs`, no ImGui):
  - `MissileStackView`:
    - `KindOf` reads the attributes: payload → Warhead or PayloadBay, thrust → Engine, `ElectronicsSuite`/`SensorReceiverAtb` → Guidance, else Other.
    - `Build` creates one section per missile-mountable row plus a Fuel section. Rows are ordered nose to tail (Guidance, Warhead, PayloadBay, Other, Fuel, Engine). Children are resolved through a lookup and capped at `MaxNestingDepth` = 3.
    - `Layout` places sections by mass share with a 5% minimum, nose first.
    - `BodyOf` uses `MissileBody`.
    - `SectionAt` does hit testing.
  - `MissileStackGeometry`: `RadiusAt`, `SliceOutline` (convex section polygon, tapered in the cone), `Fins`, `Bounds`.
  - `MissileStackSection.Children` / `ChildCount`: the payload slot model for nested payloads.
  - `MissilePerformance.From`: mirrors `OrdnanceDesign` for dry mass and exhaust velocity, but counts every engine copy in the burn rate.
  - `MissileFuzeSettings` / `MissileFuzeCheck.Validate` → `FuzeValidation`: clamped settings plus messages.
  - `MissileLauncherSpec.FromDesign`: max mass from `MissileLauncherAtb.LauncherSize`; calibre and length from the design's `TemplatePropertyValues` "Max Calibre" / "Max Length"; NaN when absent.
  - `MissileLauncherFit.Check` / `CheckAll`: fitting launchers first, then current before obsolete, then by name.
  - `MissileWarheadSummary`: calls the engine's public `MissileImpactBuilder.BuildBlast`, `FragmentSpeed_ms` and `BuildShapedJet`, so the numbers match detonation.
  - `MissileDraft`: the edited missile (slots, other rows, fuel, fuze), with `Components()`, `Clamp()` and `FromDesign()`.

## Defaults chosen without asking

1. **No save.** The designer previews and checks, and "Create Design" is disabled, rather than mutating engine state from the UI as the parked window did.
2. **Body size is the engine's.** Length, diameter and volume come from `MissileBody` (component volume only, length = 4 × diameter). That is what flies and gets hit, and the launcher fit uses it. Fuel adds no volume, as in the engine.
3. **Section lengths follow mass share,** fuel included, because fuel has no volume in the engine. There is a 5% minimum so light parts stay visible.
4. **Nose-to-tail order** is Guidance, Warhead, Payload bay, Other, Fuel, Engine: the electronics suite and seeker sit at the nose ahead of the warhead (changed 2026-12-13; it was warhead first, seeker behind).
5. **Fuze limits**: standoff from 1 m to 100 km, delay from 0.1 s to 86,400 s. A NaN or infinite value in the active mode is an error and resets to the default (50 m / 10 s). Values outside the limits are clamped with a warning. A value the mode does not use is clamped silently.
6. **Fuze mode follows the payload's trigger** when a payload is picked or a design is loaded.
7. **Launcher "Max Mass" is read as kilograms.** The template's units say "unknown".
8. **Launcher fit is advisory.** `MissileLauncherAtb.CanLoadOrdnance` accepts everything.
9. **Burn rate counts every engine copy,** as the installed components on a launched missile would. `OrdnanceDesign.BurnRate` adds each row once.
10. **Shaped-charge penetration** uses the hydrodynamic estimate: jet length × √(copper 8940 / steel 7850). It is labelled "(est.)".
11. **"Kinetic" warhead stat**: the body's kinetic energy at full delta-V, since there is no kinetic payload type. There is no nuclear payload type, so nuclear yield is not shown.
12. **A fresh draft starts with the first payload, engine and guidance design** (by name). Fuel is 20 kg.

## Files

- New: `Pulsar4X.Client.Host/Designer/MissileDesignView.cs`, `MissileStackCanvas.cs`, `MissileDesignWindow.cs`.
- Changed: `Pulsar4X.Client.Host/Designer/ShipLayoutEditor.cs` (`ScaleBar` is `internal static`; the "PORT +Y" label moved to the ship canvas call site, so the drawing is unchanged) and `Pulsar4X.Client.Host/DevToolWindows.cs` (toolbar registration).
- Tests (new): `Pulsar4X.Tests/MissileStackViewTests.cs` (8), `MissileFuzeCheckTests.cs` (10), `MissileLauncherFitTests.cs` (7), `MissilePerformanceTests.cs` (7), and `MissileDesignerTestGame.cs` (one basemod game as the id source for hand-built designs). 32 tests, all passing.

## Open questions for Jon

1. **Saving missiles**: there is no `CreateOrdnanceDesignCommand`. One needs adding in `Pulsar4X.Api` + `CommandTranslator` (engine side, `damage/mirv-bpl` or later). It would carry name, component rows and fuel; later also fuze standoff and delay. The window has one disabled button ready to be wired.
2. **Fuze fields on the design**: should `OrdnanceDesign` (or the payload) store a fuze mode, proximity standoff and timer delay? Today the trigger is baked into the payload component, proximity is a fixed 50 m, and the timer is the launch-time intercept. The UI validates standoff and delay, but they go nowhere.
3. **Fuze per missile vs per payload**: with the trigger on the payload, changing the fuze means designing another payload component. Move the trigger to the missile design?
4. **Launcher limits**: `MissileLauncherAtb` keeps only Max Mass (as `LauncherSize`). Calibre and length are read from the design's template inputs. Should the attribute carry them, and should `CanLoadOrdnance` enforce them? What unit is "Max Mass"?
5. **Missile length/diameter**: the engine body is a fixed 4:1 cylinder from component volume, and fuel takes no volume. Should fuel have a tank volume, so a fuel-heavy missile is longer?
6. **BurnRate per row**: `OrdnanceDesign.BurnRate` adds each engine row once, not per copy. Which is intended?
7. ~~**Payload template volume** was `Volume = Mass`.~~ Done 2026-12-12 (volume normalization): missile parts are 1500 kg/m³ (electronics 600), so an 11 kg warhead is about 0.007 m³.
8. **Nuclear / kinetic warheads**: none exist as payload types. Add them on the engine side, so the summary can show yield?
9. **Parked `OrdnanceDesignWindow`**: delete it now that the Missile Designer replaces it?
10. **Nested payloads**: the stack view already draws the child design of an `OrdnanceSubmunitionsPayload` (read-only, nesting capped at 3). When MIRV lands, should the child stack be editable from this window, or stay a picked existing design?
11. **Missile designs list**: obsolete missile designs are shown, tagged. Add a hide toggle or an obsolete command for ordnance?
