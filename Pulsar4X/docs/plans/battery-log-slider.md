# Battery Bank: log slider that snaps to the step

Status: Built, tests pass, **not played** (11 Dec 2026). Delete once played.

Jon, 11 Dec 2026: "yeah a log slider please, can you make it round to whole numbers? (or to the steps)"

## What changed

The Mass slider of the ship Battery Bank (`battery-bank` in `GameData/basemod/TemplateFiles/energy.json`, 25 to 5000 kg, step 25) runs on a log scale, and a drag snaps to a multiple of the step.

- Mapping: track position t in [0, 1] gives value = min * (max/min)^t. Halfway along is the geometric mean (about 354 kg, shown as 350).
- Snapping: the mapped value is rounded to the nearest multiple of the step (half rounds away from zero), then clamped to [min, max]. A step of 0 or none rounds to a whole number. 25 and 5000 are both reachable at the track ends.
- If min is 0 or less (or max is not above min), the track is linear. It still snaps to the step.
- The number box below (InputInt) is unchanged: +/- by the step, Shift 10x, Ctrl 100x, a typed value is not snapped. Ctrl-click typing on the slider itself is also unchanged.
- Every other slider, the grid battery included, is drawn exactly as before.

## How it is opted in

A new optional field on a template property, `"LogScale": true` (`ComponentTemplatePropertyBlueprint.LogScale`, read through `ComponentDesignProperty.LogScale`). Omitted means false. `BatteryTests.Templates_ShipBatteryBankMassSliderIsLogScale` checks the Battery Bank's flag. Since 11 Dec 2026 more sliders, decimal ones included, have the flag; see [designer-log-sliders.md](designer-log-sliders.md), where `DesignerSliderTemplateTests` pins the full list.

A flag was picked over a new `GuiHint` because `GuiSelectionMaxMinInt` is matched in several engine places (`ComponentDesigner`, `DesignerInputs`, the bounds check in `ComponentDesignProperty`, the mod editor). A new hint would have to be added to each of them. The flag only changes how the client draws the slider.

## Code

- `Pulsar4X.Client/Interface/Widgets/DotSliderMath.cs`: `LogRatio`, `LogValueToPx`, `LogPxToValue`, `SnapToStep`.
- `Pulsar4X.Client/Interface/Widgets/DotSlider.cs`: `SliderIntLog(label, ref v, min, max, step)`. The linear sliders pass no step and keep their old path.
- `Pulsar4X.Client.Host/Designer/ComponentDesignDisplay.cs`: `GuiHintMaxMinInt` calls `SliderIntLog` when `property.LogScale` is set.
- Tests: `DotSliderMathTests` (ends, monotonic drag, snap and clamp, min <= 0 fallback, zero-width range) and `BatteryTests` (the Battery Bank Mass has the flag).

## Open questions for Jon

1. Snapping goes to multiples of the step counted from 0, not from min. With min 25 and step 25 these are the same. Should a property whose min is not a multiple of its step count steps from min instead?
2. With min <= 0 the opted-in slider is linear but still snaps to the step. Is that fine, or should it act exactly like the plain slider (whole numbers only)?
3. ~~Should the grid battery or other wide-range masses also get `"LogScale": true`?~~ Answered 11 Dec 2026: the grid battery and a chosen list did; see [designer-log-sliders.md](designer-log-sliders.md).
4. The mod file editor (`ComponentPropertyBlueprintUI`) does not show or edit `LogScale` yet. Add it there?
5. A drag near the low end moves in 25 kg steps, but near 5000 kg one pixel is more than one step, so not every multiple of 25 can be reached by dragging there. The number box covers those. Is that fine?
