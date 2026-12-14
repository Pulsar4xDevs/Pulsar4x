# Sensor rework

Status: phase 1 built 2026-12-14 on `sensor-rework` (from `space-ground`), focused tests pass, **not played**. Phases 2-6 are proposals: do not build until asked. A game restart is needed (saved stars and planets carry kW, and saved sensor designs carry the old `BestSensitivity_kW`).

The trigger: the doom asteroid was never a sensor contact. It was only "seen" through a 0.5 AU proximity rule in `DoomAsteroidComms.CanSee`. Phase 1 makes passive sensors see rocks and hulls by the starlight they reflect. The doom asteroid is now found by a normal sensor contact.

## What was wrong (found 2026-12-14)

1. **Reflection used the star's size, not the reflector's.** `SensorProfileTools.UpdateReflectionProfile` multiplied the star's flux by the *emitter's* `ReflectionCoefficent` (the Sun: 0.9 × π R☉² ≈ 1.4e18 m²). Every reflector near 1 AU reflected about 2e18 "kW" whatever its size or albedo. A "hack" then capped the result at source × reflectivity.
2. **Each update wiped everyone else's reflections.** The same loop called `ReflectedEMSpectra.Clear()` on every *other* profile. Only the last entity processed in a pass kept its reflections, so the doom rock usually had none.
3. **Albedo was not real and not saved.** The doom asteroid had an empty `new SensorProfileDB()`, which gives the default `Reflectivity` 0.9. `Reflectivity` was an `internal` field, and `BaseDataBlob` serialises opt-out (public members only), so every body's albedo came back as 0.9 after a load. The cross section was cached on first read and never refreshed.
4. **Units were mixed.** Stars (`Luminosity × 3.827e23`) and planet thermal emission (`× 0.001`) were kW. Receivers took watts from the template and stored `× 0.001` as `BestSensitivity_kW`. Component emitters (engines, reactors, colonies' placeholder 1e9) were never converted, so they were 1000 times too bright next to stars and planets. Solar panels read the star in kW.
5. **The reflection processor did run.** `ProcessorManager` finds every `IHotloopProcessor` by reflection, and `SensorReflectionProcessor` (hourly, first run at 30 min) is among them. It was O(n²): each entity looped over every profile in the system.
6. **The scan path.** `SensorScan` → `SensorTools.GetDetectedEntites` covers every entity with a `SensorProfileDB` that another faction owns, so rocks and comets can be contacts. The doom rock is faction 0. `AttenuatedForDistance` sums emitted and reflected power, each divided by 4π d², then `DetectonQuality` compares each waveform with the receiver. Problems found:
   - The *last* waveform the receiver could pick up overwrote the detection, not the strongest one. Fixed in phase 1.
   - There was no phase: a rock on the night side looked fully lit. Fixed in phase 1.
   - The waveband check `Max(rMin, sMin) < Max(sMin, sMax)` is true for almost any signal. An optical sensor "sees" a planet's 10 µm thermal glow or a 1700 K reactor. **Not fixed.** Fixing it changes which ships and planets are seen; see phase 2.
7. **Other things noticed, not changed:**
   - Sol bodies loaded from JSON (planets, moons, the 500 asteroids) carry `VisibleByDefaultDB` and no `SensorProfileDB`; only comets get a profile. Procedurally generated systems give every body one (`SystemBodyFactory`, thermal emission, albedo).
   - The passive-sensor template's sensitivity goes as 1 / (effective area)². Range therefore grows linearly with antenna area, so Earth's 5,000 m² Passive Scanner reaches 909 times as far as a ship's 5.5 m² S50 (open question 1).
   - `EMData.SourceEntity` is not saved. After a load the phase is taken as 1 until the next hourly reflection pass.
   - `ExpanseCombatScenarioTests.EveryWarshipDesign_HasACleanLayoutWeaponsFireControlSensorsFuelAndPower` fails on this branch and on its base (`6103cb167`) with weapon-arc errors. It is unrelated to sensors.

## Phase 1, as built

**Units: watts everywhere.** An emission's magnitude is watts. A received signal is a flux in W/m². A receiver's `BestSensitivity_W` / `WorstSensitivity_W` is the faintest flux it picks up, W/m², with the antenna's collecting area already folded in by the template formula. `SensorReturnValues.SignalStrength_W` is the flux above that threshold.
- Stars: `Luminosity × SensorTools.SolarLuminosity_W` (3.828e26 W). The Sun gives 1361 W/m² at 1 AU.
- Planet thermal: watts (the `× 0.001` is gone).
- Receivers: the template's watts are stored as is (the hidden `× 0.001` is gone). The properties are renamed `_W`.
- Solar panels: `SolarAt` and `SolarAt1AU.AtDistance` turn the panel's watts into kW (`× 0.001`) and cull fluxes under 100 W/m² (was 0.1 kW/m²). Output is unchanged.

**Reflection** (`SensorProfileTools.UpdateReflectionProfile`, run hourly by `SensorReflectionProcessor`):

    P_reflected = L_star / (4π d_star²) × (π r²) × albedo        [W, full phase]

- r comes from the entity's `MassVolumeDB`, read fresh each time. An entity with no `MassVolumeDB` (a colony, a crate) reflects nothing.
- The illuminators are the system's stars only (`SensorProfileTools.Illuminators`). The pass is O(reflectors × stars), and the star list is built once per run.
- Only the entity's own `ReflectedEMSpectra` changes. Entries under 1 W are dropped. Reflected power is capped at the star's output × albedo, which only matters for a body about as close to the star as it is wide.
- Each entry keeps the star as `SourceEntity` and the star's waveform.

**At the sensor** (`SensorTools.AttenuatedForDistance`), each reflected entry is multiplied by the phase `(1 + cos α) / 2`. α is the star–body–sensor angle (`SensorTools.ReflectionPhase`): 1 fully lit, 0.5 side-on, 0 for the night side. Then everything is divided by 4π d². `DetectonQuality` keeps the strongest waveform.

**Albedo** (`SensorProfileDB.Reflectivity`, now public and saved):
- Bodies: `SystemBodyInfoDB.Albedo`, as before.
- Doom asteroid: `AsteroidFactory.DoomAlbedo` = 0.1, an ordinary rock.
- Ships and anything else that sets none: `SensorProfileDB.DefaultReflectivity` = 0.5 (was 0.9). That is a painted hull with radiators and foil.

**Sensitivity scale.** `tech-antenna-sensitivity` is now `(0.01 - [Level] * 0.001) * 0.000005`, and Thrumbrood's `SensorSensitivity_Wm4` is 0.01 × 0.000005 to match. The scale is chosen so Earth's starting Passive Scanner sees a fully lit 1 km rock at about half an AU. That is the old proximity rule's range, about magnitude 20.

**Doom asteroid.** `AsteroidFactory` gives the rock `new SensorProfileDB { Reflectivity = DoomAlbedo }`, and its 500 m radius gives the cross section. `DoomAsteroidComms.CanSee` is now only a sensor contact; `DetectionRangeM` is gone. Surveying the rock still counts as finding it (`AlienTechFound`). The impact test scenario still marks the rock detected at the start, and the home colony also gets a real contact within its first hours.

### Measured ranges (Warp Tech start, tech as it starts)

| | flux threshold | 1 km rock, fully lit, 1 AU from the Sun (1.07e8 W) | ship hull by reflection (≈300 m², 2.2e5 W) |
|---|---|---|---|
| Earth's Passive Scanner (5,000 m²) | 1.78e-15 W/m² | **0.46 AU** | 0.021 AU (3.1 million km) |
| Ship S50 (5.5 m²) | 1.18e-9 W/m² | 85,000 km | 3,800 km |

Ships also emit: engines (thrust as watts), reactors and solar arrays, about 1e6-4e6 W in the Warp Tech fleet. With the loose waveband check (item 6), the scanner picks up such a ship at roughly 0.05-0.1 AU, and an S50 at about 8,000-16,000 km. Colonies emit 4e9-2.5e11 W (a placeholder), so every colony in Sol is in range of Earth's scanner.

Doom rock (a 1 km rock; on its last approach it comes from the Sun's side, phase angle about 155°, so only about 5 % lit), Earth's scanner only, sampled daily:

| start | first seen | days visible before impact |
|---|---|---|
| 50 years out (the default) | 15.0 years in (35 years before impact) | 209 |
| 30 years out | 0.6 years in | 90 |
| 10 or 1 year out | on the final approach, 38 days before impact | 38 |
| 3 days out (impact test scenario) | the first scan | 3 |

### Tests

`Pulsar4X.Tests/SensorReflectionTests.cs`: the Sun in watts (1361 W/m² at 1 AU); solar panels still give kW; the reflection formula; one entity's update leaving the others' reflections alone; the phase function; the inverse square and the night side at the sensor; the scanner's range for the rock (0.3-0.7 AU) and a ship's hull (under 0.1 AU); the 3-day doom rock as a home colony contact and `CanSee`; and a rock with no reflection not seen. `DoomAsteroidCommsTests` now scans before detection. `DoomAsteroidImpactScenarioTests.TheScenario_HomeSensorsPickUpTheRockByItsReflection_InTheFirstHours` runs the real clock.

## Proposed phases (not built)

**Phase 2: wavebands and thermal (IR) emission.**
- Make the waveband overlap check real. A receiver picks up only the part of a signal inside its band, weighted by its sensitivity curve, the way `EnergyGenHotloopProcessor.AbsorbedPower` already does for panels.
- Then give hot things a proper IR signature: drives scaled by *current* thrust (`EMData.StateLoad` exists and is unused), reactors by output, radiators by waste heat, from σT⁴ × area at their temperature (Wien peak, as `PlanetEmmisionSig` does).
- Add IR sensor designs (peak 3-15 µm) next to the optical ones. A coasting ship should be dark; a burning one should be loud.

**Phase 3: active sensors.**
- A radar or lidar emitter of power P and beam solid angle Ω lights a target. The echo is P / (Ω d²) × σ × albedo-at-λ / (4π d²): the 1/d⁴ law.
- Reuse the reflection path, with the emitter as a temporary illuminator, only for its owner's scan (not cached per hour).
- The active emitter's own output is a loud emission other factions can pick up much further away (the classic trade-off).

**Phase 4: star glare and background.**
- Add a noise floor per sensor that rises with the star's flux at the sensor, and near the star's direction: a target within a few degrees of the Sun is hidden.
- A sungrazing doom rock would then be hard to see, which is realistic. The phase factor already darkens the final approach.

**Phase 5: contact quality from signal.**
- Use signal / threshold (SNR) for what a contact reveals: position only near 1, then velocity and orbit, size and albedo, then hull class and components at higher SNR. Drop the triangle-intersection maths in `DetectonQuality`.
- Combine detections from several sensors and factions (triangulation for range).
- Keep a contact through short gaps (a fade timer), not drop it on the first scan that misses.

**Phase 6: performance.**
- Today each scan visits every profile in the system for each receiver; that is fine at Sol scale. Later: skip targets whose best possible flux (emitted + reflected, full phase) is below the receiver's threshold at the current distance. Precompute each target's peak total once per reflection pass, then compare with d² × threshold (no waveform work).
- A spatial grid if systems grow to thousands of profiles.
- Do the reflection pass on change (moved more than x %, or the star changed) instead of hourly for everything.

## Open questions for Jon

1. **Antenna law.** Sensitivity is ∝ 1/area², so range ∝ area. Physically the collected power is ∝ area, so range ∝ √area. Under √area, keeping Earth's scanner where it is, an S50 would see the 1 km rock at about 0.016 AU (2.4 million km) and a ship's hull at about 100,000 km, instead of 85,000 km and 3,800 km. Change the template to 1/area (one formula in basemod), or keep the steep curve so big ground scanners matter?
2. **Ranges.** The scanner sees a 1 km rock at about 0.46 AU and the default 50-year rock first about 35 years before impact. Is that the experience you want, or should Earth know at the start (sandsim plan open item 2)?
3. **Ship albedo 0.5** (was 0.9) for every ship. Should armour or hull material set it (the damage materials already have `Reflectivity`)?
4. **Colony emission.** The placeholder 1e9 W per installation (marked "Not balanced") makes every colony visible across the system. Keep it, or tie it to power use and population?
5. **Old saves.** Saved stars and planets carry kW, and saved sensor designs carry `BestSensitivity_kW`, which no longer loads (it reads as 0, which sees everything). Is "start a new game" acceptable, as for other recent engine changes, or should load convert them?
6. **Phase 2 first?** Fixing the waveband check will make planets' IR and reactor heat invisible to the optical sensors. Some ships that are seen today would then be seen only by reflection. Do that together with IR sensors?
