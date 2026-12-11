# Designer log-scale sliders: whole-number, decimal, and decimal-to-whole conversions

Status: Built, tests pass, **not played** (11 Dec 2026). Delete once played.

Jon, 11 Dec 2026: "A, Decimals, and check which decimals can be whole and change them." A = log scale only on the best-fit whole-number sliders; the second whole-number group (engine and fuel cell masses, shipyard crew, shuttlebay, construction office level) stays linear.

Follows [battery-log-slider.md](battery-log-slider.md), which added `"LogScale": true` and the whole-number log slider.

## What changed

1. **Decimal log slider.** `DotSlider.SliderDoubleLog` with `DotSliderMath.LogDragDouble`. `GuiHintMaxMin` (and the linked fuel-tank pair, which uses the same `MaxMinSliders`) draws it when `property.LogScale` is set. The feel is the same as the whole-number one: value = min * (max/min)^t, the dot drawn at the log position under the pointer.
2. **Whole-number log scale** on 11 whole-number sliders, plus the 9 decimal log candidates that became whole numbers (20 in all).
3. **19 decimal sliders became whole-number sliders.** See the tables below.
4. **Decimal log scale** on the 25 log candidates that stay decimal.

The whole-number path (`SliderIntLog`) is unchanged. It already went linear when min <= 0 (`LogPxToValue` and `LogRatio` fall back), and `DotSliderMathTests.LogTrack_FallsBackToLinear_WhenMinIsNotAboveZero` already covered that.

### Decimal snapping (the choice)

- A drag between the ends snaps to the nearest **multiple of the step, counted from 0** (as the whole-number slider does), then clamps to [min, max].
- The **track ends give min and max exactly**, so both can be reached even when neither is on the step (min 0.01 with step 1, or a max from an expression).
- A step of 0 or less does not snap; the log value is used as it is.
- Min <= 0, or max <= min, gives a linear track. It still snaps to a step above 0.
- Result with min 0.01 and step 1 (Ideal Detection Wavelength): the left end gives 0.01, then the drag gives 0, which clamps up to 0.01, until the value reaches 0.5. After that it gives 1, 2, 3 and so on. Values between 0.01 and 1 can be typed in the number box but cannot be reached by dragging. This affects the four sliders whose min is below their step: both Ideal Detection Wavelengths (0.01 / 1), both Resolutions (0.1 / 1) and Liner Radius (0.01 / 1). On the wavelength track that is about the first 2 of 14 decades.

### Why converting is safe

Both hints save the value as a double in `TemplatePropertyValues` (only the type label differs), and `DesignerInputs.Extract` and the mod file editor treat the two hints the same. `SetValueFromInput` writes a whole double as a whole literal ("100"), so the formulas read whole values the same way before and after. The only fractional values in scenario designs are passive-sensor Antenna Size 5.5, Frag Mass 0.1 and the infrastructure gravity and pressure values. None of them is converted. Every converted property has a whole min, max, step and default, and its max fits in an int.

## Sliders with a log scale

Whole-number (`GuiSelectionMaxMinInt`), 20:

| Template | Property | Range, step |
|---|---|---|
| battery-bank | Mass | 25 to 5000, 25 (already) |
| dedicated-mine, mantle-mine, seabed-mine | Area | 1e4 to 1e8, 1e4 |
| spice-harvester | Area | 1e4 to 1e8, 1e4 |
| passenger-hold | Berths | 10 to 200000, 10 |
| crew-quarters | Berths | 1 to 1000, 1 |
| grid-battery | Mass | 1e4 to 1e7, 1e4 |
| warehouse-site | Storage Volume | 1e4 to 1e7, 1e4 |
| launch-complex | Max Tonnage | 1e4 to 1e7, 1e4 |
| asteroid-miner | Mining Rate | 1 to 1000, 1 |
| rtg | Mass | 25 to 25000, 1 (converted) |
| solarArray | Area | 1 to 10000, 1 (converted) |
| solar-farm | Area | 1000 to 1e7, 1000 (converted) |
| automine (Prefab RoboMiner) | Size | 5 to 5000, 1 (converted) |
| admin-complex | Office Space | 10 to 10000, 100 (converted) |
| missile-payload | Explosive Mass | 1 to 500, 1 (converted) |
| ordnance-cargo-hold | Rack Size | 100 to 1e6, 100 (converted) |
| laser-weapon (EMaser) | Chamber Volume | 1 to 10000, 10 (converted) |
| missile-launcher | Max Mass | 1 to 100000, 1 (converted) |

The Warehouse Storage Volume flag works: the designer draws it with the generic slider. `WarehouseRangeSlider` is the colony warehouse tab's stock-band widget and is not changed.

Decimal (`GuiSelectionMaxMin`), 25:

| Template | Property | Range, step |
|---|---|---|
| passive-sensor, missile-electronics-suite | Ideal Detection Wavelength | 0.01 to 1e12, 1 |
| passive-sensor, missile-electronics-suite | Antenna Size | 1 to 50000 / 2500, 1 |
| passive-sensor, missile-electronics-suite | Detection Bandwidth | 1 to TechData (500 to 10000), 1 |
| passive-sensor, missile-electronics-suite | Resolution | 0.1 to 1000, 1 |
| passive-sensor, missile-electronics-suite | Scan Time | 1 to 86400, 1 |
| laser-weapon | Focal Length | 1 to 1e8, 1 |
| laser-weapon | Lens Diameter | 1 to 10000, 10 |
| laser-weapon | Target Wavelength | 1 to 10000, 1 |
| laser-weapon | Power Input | 1 to expression, 10 |
| laser-weapon | Radiator Volume | 1 to Chamber Volume, 10 |
| fuel-tank | Tank Volume | 1 to 1e6, 1 |
| fuel-tank | Tank Radius | 0.5 to 62, 0.1 |
| ordnance-cargo-hold | Cargo Transfer Rate, Transfer Range | 100 to 1e6, 100 |
| reactor | Lifetime | 1 to 87600, 1 |
| thermal-plant | Output | 1 to 2000 MW, 1 |
| fission-plant | Size | 1 to 2000 MW, 1 |
| oxidiser-turbine (Methalox) | Size | 1 to 500 MW, 1 |
| missile-payload | Liner Radius | 0.01 to 500, 1 |
| missile-launcher | Max Calibre | 10 to 2500, 1 |

`DesignerSliderTemplateTests` pins both lists exactly and checks that every log slider has a literal min above 0.

## Decimal-to-whole conversions (19)

| Template | Property | Old to new | Reason |
|---|---|---|---|
| reactor | Mass | MaxMin to MaxMinInt | mass, 1000 to 25000 step 1 |
| rtg | Mass | MaxMin to MaxMinInt | mass, 25 to 25000 step 1 |
| solarArray | Area | MaxMin to MaxMinInt | area, 1 to 10000 step 1 |
| solar-farm | Area | MaxMin to MaxMinInt | area, 1000 to 1e7 step 1000 |
| automine (Prefab RoboMiner) | Size | MaxMin to MaxMinInt | size, 5 to 5000 step 1 |
| refinery (Prefab Refinery) | Size | MaxMin to MaxMinInt | size, 1000 to 10000 step 50 |
| refinery-site | Size | MaxMin to MaxMinInt | size, 1000 to 10000 step 50 |
| farm-site | Size | MaxMin to MaxMinInt | size, 1000 to 10000 step 50 |
| logistics-office | Logistic Capacity | MaxMin to MaxMinInt | count of items, 2 to 5 step 1 |
| logistics-office-site | Logistic Capacity | MaxMin to MaxMinInt | count of items, 10 to 80 step 5 |
| admin-complex | Office Space | MaxMin to MaxMinInt | space, 10 to 10000 step 100 |
| missile-payload | Explosive Mass | MaxMin to MaxMinInt | mass, 1 to 500 step 1 |
| missile-payload | Frag Count | MaxMin to MaxMinInt | count, 0 to 500 step 1 (no log: min 0) |
| missile-payload | Submunition Count | MaxMin to MaxMinInt | count, 25 to 180 step 1 |
| missile-srb | Engine Mass | MaxMin to MaxMinInt | mass, 1 to 10 step 1 |
| ordnance-cargo-hold | Rack Size | MaxMin to MaxMinInt | size, 100 to 1e6 step 100 |
| ship-command | Console Space | MaxMin to MaxMinInt | space/count, 1 to 20 step 1 |
| laser-weapon | Chamber Volume | MaxMin to MaxMinInt | volume, 1 to 10000 step 10 |
| missile-launcher | Max Mass | MaxMin to MaxMinInt | mass, 1 to 100000 step 1 |

None of these is on the "do not add LogScale" list. The ones that also have a log scale are the ones in the decimal candidate lists.

## Decimals kept (46)

| Template | Property | Reason |
|---|---|---|
| passive-sensor, missile-electronics-suite | Antenna Size | fractional default (5.5 sensor, 0.1 suite) and Warp Tech design 5.5 |
| passive-sensor, missile-electronics-suite | Ideal Detection Wavelength | min 0.01; wavelength; max 1e12 does not fit an int |
| passive-sensor, missile-electronics-suite | Detection Bandwidth | wavelength band; max is a TechData expression; Efficiency divides by it |
| passive-sensor, missile-electronics-suite | Resolution | min 0.1 |
| passive-sensor, missile-electronics-suite | Scan Time | a time, not a count or size (kept by caution) |
| beam-fire-control | Range | distance (kkm), step 5 |
| beam-fire-control | Tracking Speed | speed |
| beam-fire-control | Size vs Range, Size vs TrackingSpeed | ratio, 0.25 steps |
| reactor | Lifetime | a time (kept by caution) |
| solarArray, solar-farm | Ideal Absorption Wavelength | wavelength |
| solarArray, solar-farm | Bandwidth | min is TechData * 0.5 |
| thermal-plant | Output | power in MW; tests design 3.5 MW plants (`ColonyPowerEnforcementTests`); `ThermalPlantOutputTests` pins MaxMin |
| oxidiser-turbine | Size | power in MW, as thermal |
| fission-plant | Size | power in MW, as thermal |
| alcubierre-warp-drive | Efficiency vs Power | trade-off, step 0.1, TechData bounds |
| fuel-tank | Tank Volume | derived from the radius when the radius is the input (fractional); linked pair needs both MaxMin |
| fuel-tank | Tank Radius | min 0.5, step 0.1 |
| planetary-spaceport-crate | Cargo Transfer Rate | a rate (kg/s) |
| planetary-spaceport-crate | Transfer Range | delta-v |
| missile-payload | Frag Mass | min 0, step 0.01, default 0.1 |
| missile-payload | Frag Cone Angle | angle |
| missile-payload | Liner Radius | min 0.01 |
| missile-payload | Liner Cone Height, Liner Thickness | lengths in mm (physical, kept by caution) |
| ordnance-cargo-hold | Cargo Transfer Rate | a rate |
| ordnance-cargo-hold | Transfer Range | delta-v |
| laser-weapon | Range (legacy) | distance |
| laser-weapon | ReloadRate (legacy), Charge Period | times |
| laser-weapon | Power Input | max is an expression divided by an efficiency |
| laser-weapon | Lens Diameter, Focal Length | lengths; fractions meaningful |
| laser-weapon | Duty Cycle | fraction 0 to 1 |
| laser-weapon | Target Wavelength | wavelength |
| laser-weapon | Radiator Volume | max is an expression (Chamber Volume, which old designs may hold as a fraction) |
| missile-launcher | Max Calibre, Max Length | lengths |
| missile-launcher | Auto Reloader Mass | name says mass, units say seconds; unclear, left alone |

## Candidates skipped

None from the two candidate lists. Every listed candidate has a log scale, either decimal or (if converted) whole-number. Not on the lists and so left linear, though their range is wide enough: EMaser Charge Period and ReloadRate (1 to 100 s), Missile Launcher Max Length (1 to 100 m), Prefab Spaceport Cargo Transfer Rate (1 to 25) and Transfer Range (100 to 2000). Sliders with min 0 (Frag Mass, Frag Count, Duty Cycle, Auto Reloader Mass, Naval Academy Crew Seats) cannot have a log scale.

## Code

- `Pulsar4X.Client/Interface/Widgets/DotSliderMath.cs`: `LogDragDouble`.
- `Pulsar4X.Client/Interface/Widgets/DotSlider.cs`: `SliderDoubleLog`; `DrawTrack` takes the decimal log branch when `logStep` is set and the slider is not an int.
- `Pulsar4X.Client.Host/Designer/ComponentDesignDisplay.cs`: `MaxMinSliders` calls `SliderDoubleLog` when `property.LogScale` is set.
- `GameEngine/Engine/Blueprints/ComponentTemplatePropertyBlueprint.cs`: `LogScale` doc covers both hints.
- basemod `TemplateFiles`: electronics, energy, installations, ordnance, storage, weapons.
- Tests: `DotSliderMathTests` (decimal log drag: mapping, dot under the pointer, snapping, clamp, ends reachable, linear fallback); `DesignerSliderTemplateTests` (exact LogScale lists for both types, positive min, conversions are whole); `BatteryTests.Templates_ShipBatteryBankMassSliderIsLogScale` (now only its own flag).

## Open questions for Jon

1. Snapping is to multiples of the step, so a slider whose min is below its step (Ideal Detection Wavelength 0.01 / 1, Resolution 0.1 / 1, Liner Radius 0.01 / 1) cannot drag to values between min and the first step. The number box can still type them. Should those sliders snap more finely below one step (for example to a few significant figures), or have a smaller step?
2. Scan Time and Reactor Lifetime are whole seconds with step 1, but I kept them decimal because they are times rather than counts or sizes. Convert them?
3. The MW power plants (thermal, Methalox, fission) stay decimal because tests build 3.5 MW plants. Should their steps be finer than 1 MW?
4. Missile Payload "Liner Cone Height" and "Submunition Count" default to 10 with a min of 25, and the suite's Antenna Size defaults to 0.1 with a min of 1. The slider clamps them up on first drag. Fix the defaults (data only, not done here)?
5. Missile Launcher "Auto Reloader Mass" has units "Seconds". Which is meant?
6. The decimal log slider keeps the plain slider's "%f" value text (six decimals). Should a log slider show fewer digits (for example "%.4g")?
