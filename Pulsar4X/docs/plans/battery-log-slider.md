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

A new optional field on a template property, `"LogScale": true` (`ComponentTemplatePropertyBlueprint.LogScale`, read through `ComponentDesignProperty.LogScale`). Omitted means false. Only `battery-bank` / `Mass` sets it; `BatteryTests.Templates_OnlyTheShipBatteryBankMassSliderIsLogScale` checks that.

A flag was picked over a new `GuiHint` because `GuiSelectionMaxMinInt` is matched in several engine places (`ComponentDesigner`, `DesignerInputs`, the bounds check in `ComponentDesignProperty`, the mod editor). A new hint would have to be added to each of them. The flag only changes how the client draws the slider.

## Code

- `Pulsar4X.Client/Interface/Widgets/DotSliderMath.cs`: `LogRatio`, `LogValueToPx`, `LogPxToValue`, `SnapToStep`.
- `Pulsar4X.Client/Interface/Widgets/DotSlider.cs`: `SliderIntLog(label, ref v, min, max, step)`. The linear sliders pass no step and keep their old path.
- `Pulsar4X.Client.Host/Designer/ComponentDesignDisplay.cs`: `GuiHintMaxMinInt` calls `SliderIntLog` when `property.LogScale` is set.
- Tests: `DotSliderMathTests` (ends, monotonic drag, snap and clamp, min <= 0 fallback, zero-width range) and `BatteryTests` (only the Battery Bank Mass has the flag).

## Comparison: second log slider, dot at the linear position (11 Dec 2026)

Jon, 11 Dec 2026 5:48 PM NZDT: "can you give me one where the slider pip location is linear but the output is log? ... give me both in the battery so I can compare." At 5:52 PM he picked: "Draw the dot at the value's linear position, and keep the drag changing the value logarithmically".

**This is for comparison only. Jon will pick one of the two afterwards; the other slider and its flag then come out.**

On the ship Battery Bank Mass, the designer shows two sliders, one above the other. Both edit the same Mass value, and there is one number box (InputInt) below them, unchanged:

1. "Log (dot follows mouse)": the existing log slider. The dot sits at the value's log position, under the pointer.
2. "Log output, dot at linear position": a new slider. A drag or click maps the pointer x to value = min * (max/min)^t and snaps to the 25 kg step, exactly as slider 1 does. The dot is drawn at the value's linear position (`DotSliderMath.ValueToPx`), so 2500 kg sits near the middle. The dot does not stay under the pointer. Halfway along gives 350 kg, drawn about 6.5 % along the track. This is intended.

Opted in by a second optional template field, `"LogScaleCompareLinearDot": true` (`ComponentTemplatePropertyBlueprint.LogScaleCompareLinearDot`, read through `ComponentDesignProperty.LogScaleCompareLinearDot`). It only has an effect together with `"LogScale": true`. Only `battery-bank` / `Mass` sets it; `BatteryTests.Templates_OnlyTheShipBatteryBankMassShowsTheLinearDotCompareSlider` checks that, and that the grid battery has neither flag.

Code:
- `DotSliderMath.DotPx(value, min, max, trackLeft, trackWidth, logDot)`: the dot x, log or linear position. `DotSlider.DrawTrack` uses it for every slider.
- `DotSlider.SliderIntLogLinearDot(label, ref v, min, max, step)`: the same drag path as `SliderIntLog`, with the dot at the linear position.
- `ComponentDesignDisplay.GuiHintMaxMinInt`: when both flags are set, draws the two labels and the second slider (id `##scalerLinearDot<Name>`).
- Tests in `DotSliderMathTests`: `LinearDot_SitsAtTheValuesLinearPosition` and `LinearDot_DragGivesTheLogSlidersValue_ButTheDotIsNotUnderThePointer`.

### Questions on the comparison

6. The labels are drawn as dimmed text (`ImGui.TextDisabled`) at the normal font size, because the designer has no small font at hand. Is that fine for a temporary comparison?
7. Once Jon picks: if he picks the linear-dot slider, should it replace the log slider under the same `"LogScale"` flag, with `LogScaleCompareLinearDot` and the labels removed? Or should both stay selectable per template?
8. With the linear dot, the fill bar runs to the dot, so it shows the linear share of the range, not the share of the drag. Is that what he wants?

## Open questions for Jon

1. Snapping goes to multiples of the step counted from 0, not from min. With min 25 and step 25 these are the same. Should a property whose min is not a multiple of its step count steps from min instead?
2. With min <= 0 the opted-in slider is linear but still snaps to the step. Is that fine, or should it act exactly like the plain slider (whole numbers only)?
3. Should the grid battery (`grid-battery`, 10 t steps) or other wide-range masses (reactor 2 t to 500 t) also get `"LogScale": true`? Not done: this task was the ship Battery Bank only.
4. The mod file editor (`ComponentPropertyBlueprintUI`) does not show or edit `LogScale` yet. Add it there?
5. A drag near the low end moves in 25 kg steps, but near 5000 kg one pixel is more than one step, so not every multiple of 25 can be reached by dragging there. The number box covers those. Is that fine?
