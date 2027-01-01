# Sensor rework

Status: phases 1, 2, 3 and 3b built 2026-12-14 on `sensor-rework` (from `space-ground`), focused tests pass, **not played**. Jon's answers to the phase 3b questions (band gaps refused, process heat from energy, a ship IR sensor) built 2026-12-15: see "Phase 3c, as built". Phase 2b (IR signatures and IR sensors) and phases 4-6 are proposals: do not build until asked. The first planet scan, ship IR and albedo by wavelength, the contact identification ladder, beams/sweeps/EMCON, the designer star hook and the scan performance work were built 2026-12-20 on `sensor-rework-1220`: see "As built (2026-12-20)" at the end. A game restart is needed; old saves are not migrated (Jon, 2026-12-14).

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

Phase 2 changed these numbers: see "Phase 2, as built" for the current table.

### Tests

`Pulsar4X.Tests/SensorReflectionTests.cs`: the Sun in watts (1361 W/m² at 1 AU); solar panels still give kW; the reflection formula; one entity's update leaving the others' reflections alone; the phase function; the inverse square and the night side at the sensor; the scanner's range for the rock (0.3-0.7 AU) and a ship's hull (under 0.1 AU); the 3-day doom rock as a home colony contact and `CanSee`; and a rock with no reflection not seen. `DoomAsteroidCommsTests` now scans before detection. `DoomAsteroidImpactScenarioTests.TheScenario_HomeSensorsPickUpTheRockByItsReflection_InTheFirstHours` runs the real clock.

## Jon's answers (2026-12-14)

1. Antenna law: sensitivity ∝ 1/area, so range ∝ √area. The S50 is the small cheap default every ship gets, not a military sensor; dedicated sensors should be clearly better.
2. Rock detection timing: leave as is.
3. Ship albedo from the armour material, with a hook for stealth research later.
4. Colony emissions from population and power: mostly IR waste heat, about 1 % visible, a little radio. Normal colonies fairly loud. Quieter dedicated military facilities come later.
5. Old saves: no migration.
6. Fix the waveband check now (phase 2).

## Phase 2, as built

**Waveband check** (`SensorTools.DetectonQuality`). A receiver picks up only the part of each waveform inside its band: `SensorTools.InBandShare` is the area of the emitter's triangle (`EMWaveForm`: zero at min and max, peak at the average) inside the receiver's min-max, over its whole area. The threshold rises linearly from `BestSensitivity_W` at the band's middle to `WorstSensitivity_W` at its edges, taken where the overlap is centred. The strongest waveform over its threshold is the detection; `SignalQuality` is 1 at the band's middle, 0 at its edge. The old triangle-intersection code (`Get_line_intersection`) is gone. Consequences: the optical sensors no longer see planets' thermal glow, reactors (1,700 K, peak 1.7 µm) or colony waste heat; they see reflected sunlight, drive plumes (3,500 K, peak 830 nm, partly in band), and colony lights. Only about 38-45 % of the Sun's triangle falls in the starting sensors' bands.

**Antenna law.** The passive-sensor template (and the missile seeker) is now `tech-antenna-sensitivity / (Effective Size × Efficiency)`, worst = 10 × best: range grows with √area. `tech-antenna-sensitivity` is `(0.01 - [Level] * 0.001) * 8e-10`, chosen with the in-band share so Earth's Passive Scanner still sees a fully lit 1 km rock at about 0.4 AU. Thrumbrood's `SensorSensitivity_W` (renamed from `SensorSensitivity_Wm4`) is 0.01 × 8e-10, and its organ uses 1/area too.

**Receiver band in the designer.** The passive sensor sets its band with `Min Detection Wavelength` ↔ `Max Detection Wavelength`, a `GuiSelectionMinMaxRange` pair (the designer's existing min/max range slider, the one the warehouse slider's tags copy). The slider now honours `LogScale` (axis 0.01 nm to 1e12 nm; the widest band is `tech-antenna-bandwidth`, 500 nm at the start). `Ideal Detection Wavelength` (the middle) and `Detection Bandwidth` (the width, at least 1 nm) are now read-only, so the receiver attribute and `Efficiency` are unchanged. The Warp Tech and Expanse sensor designs carry the same bands as before, as min/max: Passive Scanner 345-595 nm, S50 and the Expanse suite 379-579 nm. The missile seeker keeps its two separate inputs. `WarehouseRangeSlider` is not changed: it is a four-handle stock widget with integer values; the designer's pair widget is the one that fits.

**Ship albedo** (`SensorProfileTools.ShipAlbedo`). Each armour material has an `Albedo` (`ArmorBlueprint.Albedo`, basemod `armor.json`): stainless steel 0.55, aluminium 0.6, titanium 0.5, plastic 0.3; a material without one gets 0.5. The ship's `SensorProfileDB.Reflectivity` is its design's armour albedo, set when the ship is built (`ShipFactory`, which now always gives a ship a profile) and at refit (`LocalConstructionProcessor`); a design without armour gets 0.5. A design has one armour today, so there is nothing to weight; per-zone armour would be area-weighted in `ShipAlbedo`. Most Warp Tech hulls are plastic, so they reflect 0.3 (was 0.5).

*Stealth hook.* `ShipAlbedo` is the one place a ship's reflectivity is decided. A low-albedo coating tech, a coating component, or a faction multiplier would scale its result there (for example `armour albedo × coating factor`, the factor from `FactionInfoDB` tech data). The armour's `PhotonReflectivity` waveform (the laser side) is where a wavelength-dependent albedo would come from later (radar-absorbent vs optical coatings). Nothing of that is built.

**Colony emissions** (`SensorProfileTools.SetColonyEmissions`). The `1e9` W "Not balanced" signature is gone from Prefab Infrastructure and the infrastructure site. A colony's power is people × `ColonyPowerPerPerson_W` (10 kW, the top of the 2-10 kW range) plus its plants' `ColonyPowerDB.Generation_kW`. It emits all of that as IR waste heat at 300 K (peak 9.7 µm, waveform 4.8-29 µm), 1 % (`ColonyVisibleShare`) as visible light (400-700 nm, peak 555), and 0.01 % (`ColonyRadioShare`) as radio (1 cm-10 m). Colonies always have a `SensorProfileDB` (`ColonyFactory`); the emissions are set at founding, on each installation, and hourly by `SensorReflectionProcessor`, so they follow population and power. A colony's installations' own signatures (reactors) are not added: the colony's figure covers them. Quieter dedicated military facilities (low emission, few people) come later.

### Ranges after phase 2 (Warp Tech start, tech as it starts)

Measured by `SensorPhase2Tests.Ranges_…` with the real detection test (bisection on distance); reflections at full phase, 1 AU from the Sun.

| | power | Earth's Passive Scanner (5,000 m², 1.07e-15 W/m²) | Ship S50 (5.5 m², 7.76e-13 W/m²) |
|---|---|---|---|
| 1 km rock, albedo 0.1 | 1.07e8 W | **0.41 AU** | 2.07 million km (0.014 AU) |
| largest hull by reflection (Tanker) | 2.3e5 W | 0.019 AU (2.8 million km) | 96,000 km |
| smallest hull by reflection (Sensor Sat) | 1.7e3 W | 0.0016 AU (240,000 km) | 8,200 km |
| ship emissions (drive plumes; reactors are out of band) | 1e6-4.3e6 W | 0.004-0.016 AU | 21,000-88,000 km |
| Earth colony visible light (8,000 people + 15 MW plants) | 9.5e5 W | 0.028 AU (4.2 million km) | 182,000 km |
| Earth colony IR (9.5e7 W) and radio | | not in band | not in band |

For comparison, by calculation: a 1,000,000-person colony (the Warp Tech placed colonies) emits about 1e10 W, 1e8 W visible, which the scanner sees at about 0.5 AU and an S50 at about 0.017 AU. Its IR would reach several AU with an IR scanner of the same size, once IR sensors with a realistic band exist (phase 2b).

The scanner's 1 km rock range dropped from 0.46 to 0.41 AU, so the doom rock is first seen slightly later than the phase 1 timing table; the detection rule is unchanged (answer 2), and the doom asteroid tests pass.

### Tests (phase 2)

`Pulsar4X.Tests/SensorPhase2Tests.cs`: `InBandShare` on symmetric and lopsided triangles; an optical receiver blind to a 10 µm signal a million times over threshold; the in-band share and the band-edge threshold; the S50 / scanner threshold ratio is the area ratio × the bandwidth ratio (1/area); the S50's band from its min/max design values; every Warp Tech ship's reflectivity is its armour's albedo; a colony's three emissions follow population and power; and the range table above (scanner rock 0.3-0.5 AU, S50 under 0.05 AU, a hull past 10,000 km for the S50, a colony louder than 0.01 AU). `SensorReflectionTests`' range test now counts the in-band share (0.3-0.5 AU). `LunaConcordTests.PlacedColony_IsDetectedByEarthPassiveSensor` checks the new colony emissions and still sees Luna Concord. `DesignerSliderTemplateTests` lists the new log-scale range pair.

## Jon's answers to the phase 2 questions (2026-12-14)

1. **Colony heat.** Installations add their own heat, more when running (from their power draw and output; idle ones less). City night lights stay the 1 % visible share of a colony's power.
2. **Bands.** Bandwidth becomes fractional (Δλ/λ). Detector technologies are techs; the designer's min/max wavelength limits are the union of the researched detectors' ranges. One passive sensor component stays.
3. **Active sensors.** Yes to a coherent processing gain, tech-scaled, starting about 1e6 (about 20,000 km echo in the S50-class example). Not built yet: see "Active sensors: processing gain" below.
4. **Armour albedos** stay as they are. Plastic is mostly civilian, so its darkness is a passive bonus for civilian hulls.
5. **Missile seeker** moves to the min/max range slider. Then investigate guidance and fire control (report only): see "Missile guidance and fire control" below.

Jon also asked that detection follow his triangle model exactly: distortion from the signal's peak.

## Phase 3, as built

**Detection rule (triangle model).** Strength is unchanged: the in-band part of the signal minus the upside-down V threshold (best at the receiver's ideal wavelength, worst at its edges, taken where the overlap is centred); the strongest waveform wins. Quality now comes from `SensorTools.SignalDistortion`: the offset between the **signal's peak** and the **receiver's ideal wavelength**, divided by the signal's half-width on the receiver's side (peak to max when the receiver's ideal is longer, min to peak when shorter; the wiki's "peak to max wavelength"), and **doubled when the peak lies outside the receiver's band**. `SignalQuality` = 1 - distortion, clamped to 0-1. `PercentValue` holds 1/255 steps. Examples (400-600 nm receiver, ideal 500): a signal peaking at 500 is 1.0; peaking at 550 with a 150 nm short side, 0.67; peaking outside at 650 with a 350 nm short side, 1 - 2 × 150/350 = 0.14. Sunlight (peak 501 nm, 300 nm short side) in the S50 (ideal 479) is 0.93; colony lights (peak 555) in the scanner (ideal 470) are 0.45. Only stars and planets read quality today (the body ladder: type over 20 %, tectonics over 80 %).

**Colony heat** (`SensorProfileTools.ColonyHeat_W`). A colony's waste heat is:
- people × 10 kW (homes, transport), as before;
- plus each installation line's current draw (`ColonyPowerDB.Consumers[].Draw_kW`, which is already the nameplate when busy and a fifth of it when idle for labs, mines, construction and production lines), times its tier's satisfaction (an unpowered factory makes no heat);
- plus each fuel plant's own loss, output × (1/η - 1), with the plants run at demand / delivered.

The plants' electric output is no longer added on its own: all the electricity a colony uses ends up as heat in the consumers, so phase 2 counted it once and this counts it where it is spent. The IR, visible (1 %, city lights) and radio (0.01 %) shares are unchanged. **Earth at the Warp Tech start: 9.15e7 W** = people 8.0e7 + installations' draw 3.6e6 + fission plant loss 7.9e6 (phase 2: 9.5e7 W). So installation heat barely changes Earth: the start colony draws only 3.6 MW, and population dominates. See open question 1.

**Fractional bandwidth.** `tech-antenna-bandwidth` is now the widest band as a fraction of its middle wavelength, `1 + [Level] * 0.2` (was `500 + [Level] * 100` nm). `Efficiency` = tech fraction / (band / middle wavelength). The range slider's `MaxRangeFormula` is `tech fraction × Ideal Detection Wavelength`, re-evaluated each frame, so the widest band scales with where it sits (at Δλ/λ = 1: 250-750 nm at 500 nm, 5-15 µm at 10 µm). The start fraction is 1; the old 500 nm sat at about 1.05 of the starting bands' middles, so starting sensors are about 5 % less sensitive (ranges about 2.5 % shorter, table below).

**Detector techs** (basemod `techs.json`, category Sensors, MaxLevel 1, `DataFormula` = the edge in nm):

| tech | reaches | opened by | cost |
|---|---|---|---|
| (silicon, no tech) | 300-1,100 nm | Electromagnetic Sensors | |
| `tech-detector-uv` Ultraviolet Detectors | down to 10 nm | Electromagnetic Sensors | 1,500 |
| `tech-detector-ingaas` InGaAs Detectors | up to 1.7 µm | Electromagnetic Sensors | 1,000 |
| `tech-detector-insb` InSb Detectors | up to 5.5 µm | InGaAs | 2,000 |
| `tech-detector-hgcdte` HgCdTe Detectors | up to 14 µm | InSb | 3,000 |
| `tech-detector-bolometer` Bolometers | up to 1 mm | HgCdTe | 4,000 |
| `tech-detector-radio` Microwave and Radio Receivers | up to 1 km (1e12 nm) | Bolometers | 5,000 |

Silicon is the baseline that comes with Electromagnetic Sensors, so every faction and scenario keeps its current designs without a tech list change. The infrared-to-radio detectors are a **chain**, so the researched ranges always join into one unbroken range and "clamp to the union" is just the lowest researched lower edge to the highest researched upper edge. The passive sensor's and the missile seeker's `Min/Max Detection Wavelength` both carry these limits as `MinFormula`/`MaxFormula` (nested `if(TechLevel(...) > 0, TechData(...), ...)`), so the designer's track runs over exactly the researched range. Designs loaded from JSON are not clamped (`ComponentDesignFromJson` uses `clampToTrack: false`), so existing designs stay valid regardless. No techs were added to any scenario's starting or researchable lists: they open from Electromagnetic Sensors.

**Missile seeker.** `missile-electronics-suite` now has the same `Min/Max Detection Wavelength` range pair (log track, detector-tech limits, fractional bandwidth); `Ideal Detection Wavelength`, `Detection Bandwidth` and `Efficiency` are derived and read-only, all still gated on Guidance Type 2 or 3. The Warp Tech stock seeker (`default-design-missle-sensors`, 470 nm, 2 nm) is now 469-471 nm. Its efficiency moves from 250 to 235.

### Ranges after phase 3 (Warp Tech start)

| | phase 2 scanner | phase 3 scanner | phase 2 S50 | phase 3 S50 |
|---|---|---|---|---|
| thresholds | 1.07e-15 W/m² | 1.135e-15 W/m² | 7.76e-13 W/m² | 8.10e-13 W/m² |
| 1 km rock, albedo 0.1, full phase at 1 AU | 0.41 AU | 0.394 AU | 2.07 million km | 2.02 million km |
| largest hull (Tanker) by reflection | 0.019 AU | 0.0183 AU | 96,000 km | 93,600 km |
| smallest hull (Sensor Sat) | 0.0016 AU | 0.0016 AU | 8,200 km | 8,000 km |
| ship drive plumes | 0.004-0.016 AU | 0.0037-0.0153 AU | 21,000-88,000 km | 21,000-86,500 km |
| Earth colony lights (1 % of its heat) | 9.5e5 W: 0.028 AU | 9.15e5 W: 0.0268 AU | 182,000 km | 175,000 km |
| Earth colony IR (9.15e7 W) and radio | out of band | out of band | out of band | out of band |

The doom asteroid tests pass (the scanner's rock range is still inside 0.3-0.5 AU).

### Tests (phase 3)

`Pulsar4X.Tests/SensorPhase3Tests.cs`: quality from the signal's peak with the 2× outside-band penalty; Earth's heat is people + installations' draw + plant loss, and city lights stay 1 %; the designer's track is 300-1,100 nm at the start and widens with InGaAs, InSb, HgCdTe, UV, bolometers and radio (both the passive sensor and the seeker), and InSb is not open before InGaAs; the widest band is the tech fraction × the middle wavelength and Efficiency follows Δλ/λ; the seeker's band from min/max. Updated: `SensorPhase2Tests` (antenna law ratio with fractional bands; colony emissions use `ColonyHeat_W`), `TechTreeFoundationTests.EachBranch_HoldsItsTechs` (the detector chain), `DesignerSliderTemplateTests` (the seeker's range pair; a range pair's track ends may be formulas).

## Jon's answers to the phase 3 questions (2026-12-14)

1. **Colony heat:** production lines add process heat, scaling with their active production (their power draw). Built in phase 3b.
2. **Detector chain:** radio branches straight off Electromagnetic Sensors. Built in phase 3b, with the gap handled by Detector Coverage.
3. **Starting detectors:** the Warp Tech start begins with the infrared detectors, and its sensor designs follow. Built in phase 3b.
4. **Starting bandwidth:** keep the fraction at 1 (no 1.05).
5. **Quality scale:** keep the signal's half-width.
6. **First planet scan:** keep the 100-resolution-element gate. It stays a plan.
7. **Scan kick-off bug:** fix now. Fixed in phase 3b.
8. **Processing gain:** keep 1e6 → 1e9 over six levels, as planned.

## Phase 3b, as built

**Scan kick-off.** Before, a `SensorScan` chain was started only by `Game.PostNewGameInitialization`, for entities that had sensors at the new game. Four of the five new tests failed before the fix:
- a ship built after the start never scanned;
- a colony that installed a sensor later never scanned;
- after a save and load, that ship still had no scan queued;
- a ship moved to another system (`EntityManager.Transfer`) lost its scan, because the old system's queue dropped it and nothing queued one in the new system.

The fix:
- `SensorScan.QueueScan(entity)` queues a scan at the next safe time through `ManagerSubPulse.AddEntityInteruptOnce`, unless one is already queued for the entity. While instance processors run, it queues one second later, because the current sub-step has already been split off.
- `SensorTools.SetInstances` calls it, which covers a build, a refit, a colony installation and the new game. `SensorAbilityDB.OnSetToEntity` calls it when the blob arrives with instances, which covers a jump to another system.
- `SensorScan.ProcessEntity` re-queues only when no scan is queued for the entity. So a scan run from outside the queue (the new game's first pass, a test, the dev window) does not start a second chain.
- Saves already store the queue, and a load does not run either hook.
- Missiles (`MissileGuidanceDB`) are skipped. A seeker's own scan is step 3 of the missile plan below.

`SensorScanKickOffTests` (5 tests) checks that each entity has exactly one queued scan:
- a ship built late (it also scans);
- a refit or a second sensor on a start ship;
- a colony that installs a sensor;
- every sensor entity after a save and load, and after 3 more hours;
- a ship transferred to another system.

**Process heat** (`SensorProfileTools.ColonyHeat_W`, `ProcessHeatFactor` = 10). A consumer line whose design is one of the colony's production lines (`IndustryAbilityDB.ProductionLines`: factories, refineries, shipyards) adds 10 × its current draw on top of the draw itself. That draw is already the full nameplate when a job runs and a fifth of it when idle, and it is scaled by its tier's satisfaction. This is fuel burnt in furnaces, kilns and smelters, not electricity.

Earth at the Warp Tech start is now **1.04e8 W**:

| part | heat |
|---|---|
| people | 8.0e7 W |
| installations' draw | 3.6e6 W |
| production lines' process heat | 1.2e7 W |
| fission plant loss | 8.0e6 W |

Phase 3 gave 9.15e7 W and phase 2 gave 9.5e7 W. City lights stay 1 % of the total: 1.04e6 W.

**Radio off Electromagnetic Sensors.**
- `tech-detector-radio` (1 mm to 1 km) now opens from Electromagnetic Sensors. Bolometers no longer open it.
- The designer track is still the lowest researched lower edge to the highest researched upper edge.
- Radio without Bolometers leaves a gap between the top of the infrared chain and 1 mm. The new read-only property **Detector Coverage** (passive sensor and seeker) is the share of the band, linear in wavelength like `InBandShare`, that the researched detectors cover.
- `Efficiency` is multiplied by it, with a floor of 1e-6. A band in the gap is therefore blind (a million times less sensitive), and a band that straddles the gap loses the uncovered part.
- Bolometers close the gap.
- Nothing blocks such a design. A hard refusal would need a validation hook in the designer and in `CreateComponentDesignCommand` (open question 1).

**Warp Tech start detectors and designs.**
- The four Warp Tech colony tech lists (Earth and the three nations) now start with InGaAs, InSb and HgCdTe, so the track is 300-14,000 nm.
- New basemod-scenario design **Thermal Scanner** (`default-design-thermal-scanner`, `warp-tech-start/designs/componentDesigns.json`): passive sensor, 5,000 m², 7-14 µm (HgCdTe, Δλ/λ 0.67), 100 MP, 3,600 s.
- One Thermal Scanner is installed at Earth and is in Earth's design list.
- The optical Passive Scanner, the S50 and the seeker are unchanged. The S50 stays the cheap visible default.

### Ranges after phase 3b (Warp Tech start)

Optical numbers are unchanged from phase 3. Earth's colony is louder because of process heat.

| | Earth's Passive Scanner | Ship S50 | Earth's Thermal Scanner (1.42e-15 W/m²) |
|---|---|---|---|
| 1 km rock, albedo 0.1, full phase at 1 AU | 0.394 AU | 2.02 million km | blind (sunlight is out of band) |
| largest / smallest hull by reflection | 0.0183 / 0.0016 AU | 93,600 / 8,000 km | blind |
| ship drive plumes (3,500 K) | 0.0037-0.0153 AU | 21,000-86,500 km | blind |
| Earth colony lights (1.04e6 W) | 0.0285 AU | 186,000 km | out of band |
| Earth colony waste heat (1.04e8 W, 9.7 µm) | out of band | out of band | **0.35 AU** |

Ships still have no IR signature (phase 2b), so the Thermal Scanner sees colonies and nothing else for now.

### Tests (phase 3b)

- New: `SensorScanKickOffTests` and `SensorPhase3Tests.RadioWithoutBolometers_LeavesAGap_WhereABandCollectsNothing`.
- Updated:
  - `SensorPhase3Tests.ColonyHeat_…`: process heat.
  - `SensorPhase3Tests.DetectorTechs_…`: the Warp Tech start has IR, and radio opens from Electromagnetic Sensors.
  - `SensorPhase2Tests.Ranges_…`: the Thermal Scanner column; it hears a colony's heat further than the optical scanner sees its lights, and it is blind to sunlight.
  - `TechTreeFoundationTests.EachBranch_HoldsItsTechs`: radio is under Electromagnetic Sensors.
  - `ColonyPowerEnforcementTests.Brownout_ServesTiersInOrder_…`: its small-Earth fixture had 3 kW of slack, and the Thermal Scanner's 50 kW took research to zero, so the test plant goes from 3.5 to 3.7 MW. Real Earth runs on a 15 MW fission plant.
- Known failures, unchanged by this work:
  - `ExpanseCombatScenarioTests.EveryWarshipDesign_…`;
  - `TechTreeFoundationTests.TheRoots_…` and `TheTree_HasNoCycle_…`. These fail the same way on the base `6103cb167` (`tech-compressed-air`).
  - `CombatMapFixesTests.OneHourStep_OfTheCeresFight_…` times out at 10 minutes, with and without this work (see agent-notes).

## Jon's answers to the phase 3b questions (2026-12-15)

These were open questions 1-3 after phase 3b (the job brief called them the phase 4 questions; they are not the proposed "Phase 4: star glare" below).

1. **Band gaps:** the designer's wavelength range slider greys out the stretches no researched detector covers and keeps the handles out of them (snap to the nearest covered edge); a band may not span a gap. The missile seeker gets the same. The server refuses such a design, so it cannot be made through commands. Other users of the slider are unaffected.
2. **Process heat:** no arbitrary factor 10. Heat from energy: all electricity a colony draws ends as heat once (no double counting of installation and production-line draw), plus the energy of fuel or chemical inputs a recipe burns if the data models it; if not, a documented factor 3 on production-line draw.
3. **Ship IR sensor:** give the Warp Tech start a small IR sensor design now, in the design lists; do not force it onto existing ship designs.

## Phase 3c, as built (2026-12-15)

**Band gaps** (`RangeGap`, `ComponentTemplatePropertyBlueprint.GapMinFormula`/`GapMaxFormula`, `ComponentDesignProperty.SetGap`, `ComponentDesigner.RangeGapProblem`).
- A `GuiSelectionMinMaxRange` property may declare one uncovered stretch of its track, `GapMinFormula` to `GapMaxFormula`; there is no gap when either is missing or GapMax is not above GapMin. Templates without them (the infrastructure gravity and pressure windows) are unchanged.
- The passive sensor, the active sensor and the missile seeker declare the stretch between the top of the infrared chain (HgCdTe 14 µm, InSb 5.5 µm, InGaAs 1.7 µm or silicon 1,100 nm) and 1 mm, open only while `tech-detector-radio` is researched and `tech-detector-bolometer` is not. That is the only gap the detector techs can make: UV and the infrared chain join silicon without a break.
- The rule (`RangeGap`): no handle inside the gap, and the band lies wholly below or wholly above it.
- **Designer slider** (`ComponentDesignDisplay.GuiHintMinMaxRange`): the gap is drawn as a grey block on the track with a tooltip. A dragged or typed handle that lands in it snaps to the nearer edge (by ratio on a log track), and a handle cannot pass the gap while the other handle is on the far side. Dragging the bar between the handles moves the whole band; when the band would touch the gap it sits against the near edge until its middle passes the gap's middle (geometric on a log track), then jumps to the far side at the same width. That jump is the only way across: the widest band (Δλ/λ = tech fraction) is far narrower than the gap. A loaded design already in the gap shows a red line under the slider.
- **Server** (`CommandTranslator.TranslateCreateComponentDesign`): after replaying the inputs, `RangeGapProblem` checks every enabled range pair; a band in or across a gap is refused with the reason. A seeker with neither seeker box ticked has its band disabled and is not checked.
- Designs loaded from JSON and old saves are not checked; such a design keeps working at its Detector Coverage, which stays as it was (now only an older design's penalty).
- The fire control's single **Torch Wavelength** slider (over the same detector range) is not gap-aware (open question 1).

**Process heat from energy** (`SensorProfileTools.ColonyHeat_W`, `ProcessFuelFactor` = 3; `ProcessHeatFactor` 10 removed). What the game data models:
- Recipes (`materials.json`) and designs carry an `EnergyCost` in kWh: the job's electricity, spent inside the line's process capacity (`IndustryTools.LineEnergyBudget_kWh`), so it is already in the line's draw.
- Recipe inputs do not say which are burnt and which end up in the product (hydrocarbons are carbon fibre's and RP-1's feedstock and 1 % of stainless steel), and nothing but power-plant fuel (`PowerPlantAtb.LHV_MJperKg`) has a heating value.

So fuel burnt in production is not modelled, and the stand-in is used: a production line burns **3 ×** its current draw as fuel (heavy industry gets most of its energy from fuel, not electricity), on top of the draw itself. Every term now counts energy once:

| part | rule | Earth (Warp Tech start) |
|---|---|---|
| people | × 10 kW (homes, transport; includes household power) | 8.0e7 W |
| installations' draw | each grid line's current draw × its tier's satisfaction, once; production lines are in their design's line; the life-support line (8.1e4 W) is skipped because it is household power, already in the people's figure | 3.56e6 W, of which production lines 1.2e6 W |
| production lines' fuel | 3 × their draw | 3.6e6 W |
| grid loss (new) | served × (1/grid efficiency - 1), 0.92 at the start | 3.2e5 W |
| fuel plants' loss | output × (1/η - 1), at demand / delivered | 8.0e6 W |
| **total** | | **9.55e7 W** (phase 3b: 1.04e8 W; phase 3: 9.15e7 W) |

City lights stay 1 % of the total: 9.55e5 W. Earth is still led by its population; Earth's industry is small at the start (1.2 MW of production lines).

**Ship IR sensor.** New Warp Tech design **Thermal Sensor T10** (`default-design-thermal-sensor-t10`, `warp-tech-start/designs/componentDesigns.json`): passive sensor, 10 m², 7-14 µm (HgCdTe, the 300 K peak is 9.7 µm), 1 MP, 3,600 s; 91 kg, 0.1 kW (the S50 is 5.5 m², 90 kg). Threshold 7.1e-13 W/m², close to the S50's 8.1e-13. It is in Earth's design list and the two Ceres companies' lists (Strata Survey, Lode Mining), next to the S50. No stock ship carries it: the Warp Tech ship layouts are full, and ships have no IR signature until phase 2b, so it would see only colonies today.

### Ranges after phase 3c (Warp Tech start)

Optical numbers are unchanged from phase 3b. The 300 K hull is what a ship's skin would radiate once ships have IR signatures (phase 2b): the fire-control reference hull (300 m² cross section, a sphere of 1,200 m²) at emissivity 0.9, 4.96e5 W, with the colony's blackbody waveform. Ships do not emit it yet.

| | Earth's Passive Scanner | Ship S50 | Earth's Thermal Scanner | **Thermal Sensor T10** |
|---|---|---|---|---|
| 1 km rock, sunlight | 0.394 AU | 2.02 million km | blind | blind |
| hulls by reflection | 0.0016-0.0183 AU | 8,000-93,600 km | blind | blind |
| Earth colony lights (9.55e5 W) | 0.0274 AU | 179,000 km | out of band | out of band |
| Earth colony waste heat (9.55e7 W) | out of band | out of band | 0.338 AU | **2.26 million km (0.015 AU)** |
| 1,000,000-person colony (1e10 W, people only) | out of band | out of band | 3.46 AU | **23 million km (0.155 AU)** |
| 300 K hull (4.96e5 W) | out of band | out of band | 0.0244 AU (3.6 million km) | **163,000 km** |

### Tests (phase 3c)

- New: `SensorBandGapTests`: the `RangeGap` rules (snap, clamp, the band's jump, the problem text); no gap without radio; with radio and no Bolometers the passive sensor's and the seeker's gap is 14,000 nm to 1 mm; the server accepts a 7-14 µm band and a 1-1.5 mm band and refuses a band in the gap, a band with one edge in it, and a seeker band in it; Bolometers make the refused band acceptable.
- Updated: `SensorPhase3Tests.ColonyHeat_…` (people, draw without the life-support line, production lines' fuel at 3 ×, grid loss, plant loss); `SensorPhase2Tests.Ranges_…` (a T10 column, the 300 K hull and million-person colony rows; the T10 hears Earth further than the S50 sees it, and the warm hull at 10,000 to 1,000,000 km).

## Proposed phases (not built)

**Phase 2b: thermal (IR) signatures and IR sensors.**
- Give hot things a proper IR signature: drives scaled by *current* thrust (`EMData.StateLoad` exists and is unused, so a coasting ship is as loud as a burning one today), reactors by output, radiators by waste heat, from σT⁴ × area at their temperature with a blackbody-wide waveform (about 0.5-3 × the Wien peak, as the colony's waste heat now uses). Planets' thermal waveforms (`PlanetEmmisionSig`, ±400-600 nm) want the same width.
- ~~Make `tech-antenna-bandwidth` a fractional bandwidth (Δλ/λ).~~ Done in phase 3.
- Add IR sensor designs (peak 3-15 µm) next to the optical ones. A coasting ship should be dark; a burning one should be loud.

**Active sensors** (was "phase 3" here; phase 3 is now the build below). Superseded in detail by "Design review and active sensors".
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

## Design review and active sensors

Not built. Jon's intent: an active sensor is the passive receiver plus a "torch" that emits at the receiver's best wavelength.

### The current passive design, reviewed

What holds up: every magnitude is a power or flux in watts; signals are triangles in wavelength, so a band, a share of a signal and a per-wavelength threshold are all simple sums; reflection is per reflector with a phase; and anything put in `SensorProfileDB.EmittedEMSpectra` is seen by every other faction's receivers with no extra code.

What is weak:
- **Everything is isotropic and unobstructed.** No direction, no beam, no pointing, no planet in the way. A contact's position is exact the moment it is detected (`SensorEntityFactory`): a single passive sensor gets a full position, where physically it gets only a bearing.
- **`Resolution` (megapixels) is a free dial and is unused.** `ScanTime` only sets how often the sensor scans.
- **Bandwidth is an absolute number of nm** (`tech-antenna-bandwidth`, 500 nm at the start), and `Efficiency` = tech bandwidth / band. That works in the visible; it does not at 10 µm or in radio (phase 2b).
- **Albedo is one number for all wavelengths.** A metal hull reflects radio far better than light; a coating could do the reverse.
- **Worst sensitivity is always 10 × best**, and there is no noise floor (phase 4).
- **Drive and reactor signatures are fixed at nameplate**, with narrow waveforms (phase 2b).

### The torch and the radar equation

The torch is an emitter of power P (W) at the receiver's best wavelength λ, into a beam of solid angle Ω (sr). Everything below is in the same units as the passive code: thresholds are fluxes in W/m² with the aperture already in them.

- Flux on a target at range R: P / (Ω R²).
- The target reflects it as the reflection code already does for starlight: power P / (Ω R²) × σ × ρ(λ), where σ is the cross section (π r²) and ρ(λ) its albedo at λ, spread over 4π.
- Echo flux back at the sensor: **P σ ρ / (4π Ω R⁴)**. Two-way: 1/R⁴.
- Detected when echo × the in-band share > the threshold T (T ∝ 1 / aperture area). So **R_echo = (P σ ρ / (4π Ω T))^¼**: range grows with P^¼, with (σρ)^¼, and with area^¼. Doubling the range costs 16 × the power.
- The beam is set by the aperture: a dish of width D gives a beam about λ/D wide, Ω ≈ (λ/D)². A bigger aperture both lowers T and narrows Ω, so for one aperture used both ways, R⁴ ∝ P A² / λ² (the classic radar equation, gain G = 4πA/λ²). A narrow beam must sweep its field of regard: covering 4π sr with beam Ω takes 4π/Ω pointings, which is what `ScanTime` should come to mean for an active sensor.

**The torch is itself an emission, seen one-way.** Anyone with a passive receiver in band sees flux P / (Ω R²) inside the beam (1/R²), and a sidelobe fraction of that outside it. So the target hears the torch at R_heard = √(P / (Ω T_target)), which grows with √P, not P^¼. Example with S50-class thresholds (7.8e-13 W/m²) on both sides, P = 1 MW, a 0.6° beam (Ω = 1e-4 sr) and a 300 m² hull of albedo 0.5: the echo comes back from about **630 km**; the target's S50 sees the torch from about **0.75 AU**. Active sensors reveal you long before they find anyone. That is the intended trade-off, but these numbers also show that a plain radar equation makes active sensors nearly useless at game ranges. Ways to make them worth having, to decide in balance: a coherent processing gain (the sender knows its own signal: matched filtering and integration over the scan time, as real radars do; a gain of 1e6 makes the example's echo range about 20,000 km, 1e9 about 110,000 km); far higher torch powers from reactors; and the exact range and radial velocity an echo gives (below), which passive sensing cannot.

What an echo gives that passive does not: **range** from the round-trip time and **radial velocity** from the Doppler shift, so one active sensor gets a full position and velocity (an orbit) from one contact. A single passive sensor gets a bearing; range needs a second sensor (triangulation), or tracking over time (phase 5).

### Size and resolution, as in Aurora

Aurora's sensors trade size (range) against resolution (the smallest hull class seen at full range). Mapped onto physics:
- **Aperture area → sensitivity → detection range.** Already in: T ∝ 1/area, passive range ∝ √area, active ∝ area^½ (or area^¼ with a fixed beam).
- **Aperture width vs wavelength → angular resolution θ ≈ 1.22 λ / D.** D comes from the area (D = √(4A/π) for a dish). At range R the sensor resolves θR.
- **Contact quality from how many resolution elements the target covers**, n = target size / (θR), together with the SNR (phase 5):
  - n < 1, low SNR: a **blip** (bearing, brightness; position if ranged).
  - n ≈ 1-3: **size** (from n directly, or from brightness and an assumed albedo).
  - n ≈ 10: **class** (shape, drive plume, radiators).
  - n ≈ 100 or high SNR: **ID** and components.
- Examples: an S50-sized aperture (2.6 m) at 500 nm resolves 2.3e-7 rad, 23 m at 100,000 km, so a 50 m hull is about 2 elements (size, not class). The same dish at 10 cm radio resolves 0.047 rad: a blip at anything beyond a few km. So optical and IR identify, radio and radar range: which is how the two kinds of sensor would split.
- `Resolution` (megapixels) would then stop being a free dial. It could become the detector's pixel count: field of view per pointing (pixels × θ²), so more pixels sweep the sky faster for the same detail.

### What the current code supports

- **Supports.** The torch as an emission: add an `EMData` to the owner's `EmittedEMSpectra` while it is on (the component's load already feeds `EMData.StateLoad`), and every other faction's receivers pick it up through the unchanged scan. The band and its in-band share (`InBandShare`) serve the torch's waveform and the echo. The echo formula is the reflection formula with the torch as the illuminator (`UpdateReflectionProfile` minus the cache). `SensorReceiverAtb` already has a band, thresholds, `Resolution` and `ScanTime`.
- **Does not.** There is no direction anywhere: no beam, pointing or sweep; an isotropic torch is the only thing that fits today. Echoes cannot go through the hourly, star-only reflection cache: they are per scan and only for the torch's owner, so `SensorScan` needs an active branch that computes them directly. Contacts carry no notion of known or unknown range, so the active-versus-passive difference (range, Doppler) has nowhere to show. Albedo is one number, not a function of wavelength. Contact quality is one number, `SignalQuality`, from the band offset only.

### Proposed phase plan (active and resolution)

1. **Resolution and contact levels** (with phase 5, passive first): θ from aperture width and band; contact level blip / size / class / ID from n and SNR; a contact keeps a bearing-only state when no range is known; `Resolution` becomes pixels (field of view). No torch yet.
2. **Wavelength-dependent albedo** (with phase 2b's fractional bandwidth): `ρ(λ)` from the armour's `PhotonReflectivity` waveform and the stealth hook (`ShipAlbedo`), so radar and optical see hulls differently.
3. **The torch**: an active-sensor template (the passive receiver plus emitter power; beam from aperture and λ; on/off as a component state), its emission added to the profile while on, and an active branch in `SensorScan` that computes echoes for the owner (P σ ρ / (4π Ω R⁴), × a processing gain set in balance), giving range and radial velocity.
4. **Beams and sweeps**: pointing, a sweep schedule from `ScanTime` and Ω, and a sidelobe share for how the torch is heard outside its beam.
5. **Emission control**: fleet-level torch on/off, a "being painted" alert when a receiver sees a torch, and AI that goes dark or attacks the source.

## Jon's triangle model, quality, and the player view (added 2026-12-14)

### The model (from `Pulsar4x.wiki/SensorsAndDetection.md` and `doc/*Detection.png`)
Each signal is a triangle (min, peak, max wavelength; height = magnitude). Each receiver is an upside-down "V" hanging from the top: its point is BestSensitivity at its ideal wavelength, rising to WorstSensitivity at the band edges. The dev window `Pulsar4X.Client.Host/DevTools/SensorDraw.cs` draws exactly this.
- **Strength**: how far the (attenuated) signal rises above the V. Decides detection and position/velocity accuracy.
- **Distortion**: offset between the signal's peak and the receiver's ideal wavelength, doubled if the peak falls outside the band. Decides **quality**.
- **Resolution**: separating close objects, and parts within one.

This is the rule the engine follows since phase 3 (`SensorTools.DetectonQuality` and `SignalDistortion`): strength is the in-band share of the signal minus the V; distortion is the signal's peak against the receiver's ideal wavelength, doubled when the peak is outside the band.

### What quality should do (proposal, Jon to confirm)
Strength = "where is it", quality = "what is it", resolution = "how many / which parts".
- An identification ladder for ships like the planet one (`SystemBodyInfoDB`, 20 % / 80 %): ~20 % rough size, ~50 % hull class or mass, ~80 % design and component list.
- Error bars on mass, thrust and speed estimates that tighten with quality, rather than all-or-nothing.
- Object type: at low quality a rock, a hull and a dead ship look alike ("unknown object", then "asteroid, ~1 km").
- Decoys and emission tricks only need to fool poorly matched sensors, which gives stealth and electronic-warfare research something to work against.
- Quality does not affect targeting or weapon accuracy; strength alone decides whether you can shoot.
Today only stars and planets read `SignalQuality`; ships ignore it.

### Resolution from aperture
Aperture area sets sensitivity (detection). Aperture width D compared with wavelength λ sets angular resolution ≈ λ/D, which at range R gives a resolvable size of R·λ/D. That gives Aurora's size-and-resolution feel: long wavelengths with small apertures only make out big things.

### Planet surveys stay separate
Geo surveys stay a slow, close-up job that gives mineral amounts and accessibility. Sensors give only what light can tell: size, temperature, albedo and rough atmosphere (the existing body quality ladder), and for rocks a spectral-type hint (carbon-rich vs metallic) with no amounts.

### A player-facing triangle view
Turn the `SensorDraw` dev window into a player view: in the sensor component designer, show the receiver's V against typical targets (a 1 km rock at 1 AU, a hull, a colony) at a chosen range, on a log scale. On a contact's info panel, show the contact's spectrum against your best sensor. Fix the wiki page's broken image links (they point at `github.com/Pulsar4x/Doc/...`).

## Active sensors: processing gain (plan, Jon agreed 2026-12-14; built 2026-12-15 with the torch, see "Missile and fire-control rework, as built")

The torch's echo gets a coherent processing gain G: the sender knows its own waveform, so matched filtering and integration over the dwell pull the echo out of noise that would bury an unknown signal. In the echo test the threshold is divided by G (or the echo multiplied by it):

    echo flux × in-band share × G  >  threshold T        R_echo = (P σ ρ G / (4π Ω T))^¼

G applies only to the owner's own echoes, never to someone else hearing the torch, so the trade-off (heard far, sees near) stays, only less lopsided.

**Numbers** (P = 1 MW, beam 0.6° so Ω = 1e-4 sr, a 300 m² hull of albedo 0.5, S50-class receiver T = 8.1e-13 W/m²; R ∝ G^¼):

| gain G | echo range |
|---|---|
| 1 | 620 km |
| 1e3 | 3,500 km |
| **1e6 (start)** | **19,600 km** |
| 1e7 | 35,000 km |
| 1e8 | 62,000 km |
| 1e9 | 110,000 km |

The target's S50 hears the same 1 MW torch at about **0.74 AU**. With Earth's scanner as the receiver (T = 1.1e-15 W/m²) and G = 1e6 the echo comes back from about 100,000 km.

**Tech scaling.** A new `tech-coherent-processing` (Sensors, under Electromagnetic Sensors, MaxLevel about 6): `DataFormula` `1e6 * Pow(10, [Level] * 0.5)`, so each level is ×3.2 in G and ×1.33 in echo range; level 6 is 1e9 (110,000 km in the example). The active-sensor template reads it as `TechData('tech-coherent-processing')` into a `ProcessingGain` on its receiver attribute.

**Where it fits.** In the active branch of `SensorScan` (step 3 of "Proposed phase plan (active and resolution)"): the echo is computed per scan for the torch's owner and compared with `T / G`. Echo strength (echo × G - T) gives range and radial velocity accuracy as passive strength gives position. The torch's own emission (an `EMData` on the owner's profile while on) is unchanged and is heard by everyone without G.

## First planet scan by passive sensor (plan, not built)

**What exists.** The "first planet scan" is the **Surface survey**, geo survey level 1 (`GeoSurveyLevels.SurfaceLevel`, `GameEngine/GeoSurveys/GeoSurveyLevels.cs`): it lets a faction found a colony on a body and reveals its large, easily reached crust deposits. It is done by the **Surface Surveyor** component (`geo-surveyor`, basemod `electronics.json`; `GeoSurveyAtb` with `Tier` 1), opened by `tech-geo-surveyor` (whose further levels raise survey speed for it and for colony survey stations; level 2 opens Crust Survey). A ship has to fly to the body and spend survey points there (`GeoSurveyProcessor`, `GeoServeyPlanners`). The Crust Surveyor (`crust-surveyor`, Tier 2) does the Surface survey and then the Crust survey. Separately, any sensor contact on a body already fills `SystemBodyInfoDB` through the body quality ladder (`SystemBodyInfoDB.UpdateDatablob`: body type over 20 % quality, tectonics over 80 %; temperature, gravity, atmosphere-ish fields copied). So two things answer "what is this body": the ladder (from sensors) and the Surface survey (from a dedicated component). Jon thinks the dedicated one is an orphan.

**Proposal.** The first planet scan becomes a sensor job:
1. **Resolution gate.** A body is "scanned" for a faction when one of its passive sensors has a contact on it with at least about 100 resolution elements across its disc: n = body diameter / (R × 1.22 λ / D) ≥ 100, D from the antenna area (D = √(4A/π)), λ the band's middle. With diffraction-limited optics this is generous: an S50 (D = 2.6 m) at 500 nm resolves 2.3e-7 rad, so a 1,000 km moon has 100 elements out to 0.29 AU and an Earth-sized planet out to 3.7 AU; at 10 µm the same dish manages a 1,000 km moon to 0.015 AU. Earth's scanner (D = 80 m) at 500 nm covers the whole of Sol. If that is too easy for the game, the threshold n and a seeing/pointing floor on θ (for example θ ≥ 1e-6 rad for a ship sensor) are the dials.
2. **Quality and bandwidth.** The contact's quality (triangle model) sets how much of the ladder fills: body type at 20 %, then temperature (needs an IR band covering the body's thermal peak), albedo, gravity and rough atmosphere (a narrow band, Δλ/λ well under the tech maximum, gives the spectral detail) at higher quality. A "good passive sensor" is one with enough aperture, a band that matches the body's light, and a narrow enough fraction.
3. **What it unlocks.** Reaching the gate gives what the Surface survey gives today **except mineral amounts**: the body may be colonised, and the planet view shows the ladder's fields. Minerals stay with geo surveys (Jon: geo survey stays separate): the large-deposit reveal of L1 moves to the Crust survey's first stage, or becomes a spectral hint (carbon-rich / silicate / metallic) with no amounts.

**What would be removed or changed.**
- The `geo-surveyor` template (Surface Surveyor) and the stock designs that use it (Warp Tech "Surface Surveyor Mk1", Early Tech "Surface Surveyor Mk0") go; `tech-geo-surveyor` becomes the geo-survey tech that opens the Crust Surveyor directly (today it opens Crust Survey at level 2).
- `GeoSurveyLevels`: L1 stops being a geo-survey level and becomes "sensor-scanned" (a per-faction flag set by the sensor scan when the gate is met). The colony-founding check that now reads `HasLevel(..., SurfaceLevel)` reads that flag instead. `GeoSurveyAtb.Tier` and `GeoSurveyAbilityDB.Tier` lose tier 1.
- Client: `GeoSurveyUi` (`ReconLevel`, "Send a ship with a Surface Surveyor") and `GeoSurveyTree` show "needs a sensor scan" with the best sensor's n and quality for that body.
- Survey planners and AI (`GeoServeyPlanners`, the faction AI's survey ship logic) stop sending ships for L1; instead they plan a sensor pass (a ship with a suitable sensor within the gate range).
- Saves: a body already at L1 counts as scanned.

## Star dependence and the sensor designer (plan, not built)

Reflected-light range depends on the star lighting the target (luminosity and spectrum) and on the target's distance from it, so a sensor that is good at Sol may be poor at a red dwarf whose light peaks at 1 µm. The designer cannot show "the range" because there is no single one. Proposed hook:

- **Reference targets under a reference star.** Next to the band slider, the designer lists detection ranges for a few reference targets: a 1 km rock (albedo 0.1), a 300 m² hull (albedo 0.5), a 1,000-person colony's lights, a 1 MW drive plume, each lit (where reflective) at 1 AU-equivalent flux by a **reference star**. The reference star defaults to the faction's home star and is a dropdown of the stars the faction knows (plus "Sun-like G2", "red dwarf M5", "hot A0" presets). The numbers come from the same `DetectonQuality` the scan uses (the bisection the tests use), so they cannot drift from the game.
- **The triangle view** (see "A player-facing triangle view") draws the receiver's V over the chosen star's reflected triangle, so the player sees how much of the light lands in band.
- **"Tune to star" preset.** A button that sets the band around the chosen star's peak at the current maximum fraction (for example 501 nm peak, Δλ/λ = 1: 334-668 nm), and a second "tune to thermal" that centres on a body or plume temperature (Wien peak). The player can then narrow it for efficiency.
- **Not in the attribute.** The design stays star-independent (min, max, sensitivity); only the designer's read-out depends on the reference star. A ship's actual range follows the star it is under, as today.

## Missile guidance and fire control (investigation 2026-12-14; built 2026-12-15, see "as built" below)

**Findings.** Missiles do not use sensors in flight, and the Guidance Type setting does nothing at run time.
- `GuidanceTypes` (`Engine/DataStructures/Enums.cs`) is stored on `ElectronicsSuite.GuidenceType` (`Weapons/OrdnancePayloadAtb.cs`) and read only by the client's missile designer label. Its one effect is at design time: every seeker property in `missile-electronics-suite`, including the `SensorReceiverAtb` arguments, is enabled only for Passive (2) or Active (3), and `ComponentDesigner.SetAttributes` builds only enabled attributes. So Passive and Active seekers carry a receiver, Dumbfire and Parent do not. The seeker's mass formula is charged whatever the type.

| Guidance Type | used in flight? | what it does |
|---|---|---|
| Dumbfire (0) | no | no receiver; flies like the others |
| Parent (1) | no | no receiver; no link to the launcher's sensors |
| Passive (2) | design time only | adds a `SensorReceiverAtb` that is never scanned |
| Active (3) | design time only | as Passive; there is no emitter |

- **A missile never scans.** Its receiver gives it a `SensorAbilityDB` (`SensorTools.SetInstances`, from `SensorReceiverAtb.OnComponentInstallation`), but `SensorScan` is started only in `Game.PostNewGameInitialization` for entities that had sensors at the start, then reschedules itself. Nothing schedules a first scan for an entity that gains a sensor later. This was also true of ships built or refitted after the start, of colonies that install a sensor, and of ships that jump to another system. That was fixed in phase 3b; missiles are still skipped on purpose.
- **Homing uses the true target.** `MissileGuidanceProcessor.Update` reads the target entity's real `PositionDB` by `TargetId`; `ThrustToTargetCmd` steers on it; the launch lead (`MissileProcessor`) uses true position and velocity. A missile loses its target only when the entity is gone (then self-destructs, or an interceptor retargets), when its flight time runs out, or when it has passed the target. No detection, band, stealth or field-of-view check.
- **Retargeting is omniscient.** Interceptor `Retarget` loops over every `MissileGuidanceDB`; submunitions and bomb-pumped laser extra targets use `MissileTargeting.HostileShipsNear`, which scans every ship.
- **No missile fire control.** The only fire-control attribute is `BeamFireControlAtbDB`. Missile launchers are fired through a beam fire control (`GenericFiringWeaponsProcessor` → `MissileLauncherAtb.FireWeapon` → `LaunchMissile`); `ToHitChance` is always 1 and there is no range check. Sensors are checked once, when a target is assigned (`CommandTranslator` rejects targets not visible to the faction); `SetTargetFireControlOrder` then swaps the contact for the real entity (`SensorInfoDB.DetectedEntity`), and losing the contact later does not matter.
- **Point defence** builds its threat list from every `MissileGuidanceDB` in the system (`PointDefenceProcessor.Engage`), with no sensor check, and launches interceptors directly.
- **Fuzes** are geometry on true positions (closest approach, a proximity radius, a timer); the seeker plays no part.

**Proposed plan** (not built; order is a suggestion):
1. ~~**Scan kick-off**~~ Done in phase 3b for ships, colonies and jumps. Missiles are still skipped (`SensorScan.QueueScan`): their scan is step 3.
2. **Missile fire control**: a component (or a mode of the beam fire control) that holds a *track*: the faction contact's estimated position and velocity, with a track quality from signal strength. Launch needs a track; range from the missile's Δv and the track's age. Assigning a target keeps the contact, not the real entity.
3. **Guidance by type**, steering on an estimate instead of the truth:
   - Dumbfire: the launch solution only (a predicted intercept point), no updates.
   - Parent: updates from the launching faction's contact on the target over a data link while the launcher keeps a track (optionally range-limited); coasts on the last update when it is lost.
   - Passive: the seeker's own detections of the target's emissions and reflections (`SensorTools.DetectonQuality` with the seeker's band, from the missile's position); a lighter per-missile scan of only its target (and decoys near it), not the whole system, and kept off the faction contact list unless linked.
   - Active: as Passive plus a seeker torch (an emission on the missile's profile, heard by the target) using the active-sensor echo with processing gain; works on dark targets.
4. **Lost lock**: coast on the last estimate, re-acquire within a time window, then self-destruct; this is where stealth, band choice and decoys start to matter.
5. **Point defence and retargeting from contacts**: threat lists, interceptor retargeting, submunition and laser-warhead target lists from the faction's (or the missile's) contacts.
6. **Optional**: a seeker-driven proximity fuze; seeker mass and cost only when the guidance type has a seeker.

## Missile and fire-control rework, as built (2026-12-15)

Built on `sensor-rework` from Jon's decisions (active torch first; one fire control; suite checkboxes; guidance on an estimate; lost lock; contacts, not omniscient loops). Focused tests pass, **not played**.

**Active sensor torch** (`ActiveSensorMath`, `SensorTools.SetTorch/ClearTorch/AddEcho`, `active-sensor` template, `tech-coherent-processing`). An active sensor is a passive receiver plus a torch at its band. Echo flux P σρ / (4π Ω R⁴) × G against the receiver threshold; the torch is an emission of effective isotropic power P·4π/Ω on the owner's `SensorProfileDB.TorchEmissions`, so every other receiver hears it one-way (no G), at √(P/(ΩT)). Beam Ω = (1.22 λ / D)², never below 1e-6 sr. G from `tech-coherent-processing` (1e6 at level 0, ×√10 a level, max level 6; level 1 unlocks `active-sensor`). A scan with the torch on adds its own echoes.

**One fire control** (`BeamFireControlAtbDB`, kept by name; `FireControlTracking`, `FireControlTrack`, `TargetEstimate`). Beams, guns and missile launchers all go through it. It has a torch: wavelength (designer slider over the detector range, default 1064 nm), a 1 m² aperture, receiver from the antenna techs with a 1 % band, G from Coherent Processing, and the power that locks a 300 m² albedo-0.5 hull (σρ 150 m²) at its Range. Older designs get the same torch from their Range. Mass formula unchanged. Each second while it has a target:
- the torch is on (heard by everyone); off on cease fire, on clearing the target, or when the target is gone;
- it is cued while its faction has a contact on the target, or for 600 s after the target was set or last locked;
- active lock: cued, and echo × G over threshold (SNR ≥ 1). A colony's echo is its planet's;
- `Locked` (weapons fire) = active lock while `FireControlTracking.RequireActiveLock` (default **true**); with it false, the faction contact is enough;
- the track (position and velocity relative to the target's SOI parent) is updated with an error of range × 1e-5 rad / √SNR (passive contact only: range × 1e-3 rad), in a fixed direction per fire control and target. The fire control still names the target entity; what it knows of it is the track.
Weapons without a lock hold fire and keep their magazine.

**Launch range** (`MissileProcessor.InLaunchRange`). A missile launches only when the track is at most 30 s old and the straight-line lead at launch kick plus boost Δv (all of it for a solid booster, half otherwise) reaches the estimate within the flight time limit less the track's age. The missile starts with a copy of the track as its estimate.

**Electronics suite checkboxes** (`missile-electronics-suite`, `ElectronicsSuite`). Guidance Type is hidden; three checkboxes (new `GuiHint.GuiCheckbox`): Parent Data Link, Passive Seeker, Active Seeker. None is dumbfire; they combine. Mass = 10 kg + data link (0.5 + 0.5 × (range / 10,000 km)² kg) + seeker (1 + 0.5 kg/m² of antenna, only with a seeker) + torch (1 kg/kW, active only). Data Link Range is a log slider, 100 km to 10 million km. Old designs: Guidance Type 1/2/3 sets the matching box (the checkbox defaults read it); a saved `ElectronicsSuite` with only the type maps on load; legacy Parent gets a 10,000 km link. Jamming hook: `DataLinkJamming.IsJammed` (always false).

**Guidance on an estimate** (`MissileGuidanceSources`, `MissileGuidanceDB.AimPosition`). Steering and `ThrustToTargetCmd` aim at the missile's estimate; only the fuze (closest approach) uses true positions. Each guidance tick the best working source updates it:
1. seeker: the in-band triangle detection, from the missile, of its target only (decoys would join in `SeekerCandidates`); an active seeker adds its echo with the torch, which goes on in Terminal or within 2× its reference acquisition range of the estimate. Error range × 1e-4 rad / √SNR;
2. data link: launcher alive, within link range, not jammed, and its fire control still targets the same entity with a lock this second (point defence launches with no fire control use the launcher's own sight of the target);
3. none: it coasts on the last estimate (a dumbfire missile always does, so it flies to the launch intercept point).
A guided missile in Terminal with no fix for 60 s self-destructs ("lost track of …").

**From contacts** (`MissileTargeting.Sees`). Point defence threat lists, interceptor retargeting, submunition target lists and bomb-pumped laser target lists take only what the side knows: a faction sensor contact; ordnance the map rule shows the side (aimed at it, or fired by a ship it sees: `EntityManager.OrdnanceVisible`, since missiles have no sensor profile); the observer's own sensors now (active ones with their torch); or a missile's own seeker (and, for retargeting, the launcher's sight over the link).

**Performance.** A fire control's track updates once per second however many weapons and missiles ask. A seeker looks at one entity per tick; no missile scans the system. The Ceres fight runs at the same speed as before (`MissileVectors_OnTheMap…`: 8 m 18 s before, 8 m 34 s after, in parallel runs).

### Ranges (Warp Tech start, techs as they start: G = 1e6)

| what | number |
|---|---|
| Fire control, Range 100 kkm (the Warp Tech "Beam Fire Control"): torch | 0.89 MW, locks the reference hull at 100,000 km, heard by an S50 at 7.0 AU |
| Fire control, Range 20 kkm (template default) | 1.4 kW, heard at 0.28 AU |
| Fire control, Range 10 kkm | 89 W, heard at 10.5 million km |
| Seeker, 1 m², 465-475 nm, 1 kW torch: active acquisition | about 15,100 km on the reference hull |
| that seeker's torch heard by an S50 at | about 35 million km (0.23 AU) |
| Passive seeker on a quickstart hull (σρ 88.5 m²) lit by the Sun near Earth: 1 m², 465-475 nm (11 kg suite) | 27,000 km |
| the same, 10 m², 469-471 nm (the Warp Tech "Passive Yellow Sensor 1MP", 16 kg) | 86,000 km |
| the same, 100 m², 465-475 nm (61 kg) | 270,000 km |
| Active 1 m² seeker's own echo on that hull (no sunlight needed) | about 13,000 km; in sunlight its passive reach (27,000 km) is longer, so the torch pays only on a dark target |
| Data link 1,000 km / 10,000 km / 100,000 km / 1 million km | 0.5 / 1 / 50.5 / 5,000.5 kg |

### Tests (missile and fire-control rework)
`ActiveSensorTests`, `FireControlTrackingTests` (lock in and out of range, the estimate's error, cue window, torch dropped, launch range), `MissileGuidanceSourceTests` (checkboxes and masses, legacy mapping, dumbfire coasts, active seeker lights and fixes, the link in and out of range, lost-lock self-destruct), `BplWarheadTests` (rods only at seen ships), `DesignerSliderTemplateTests` (new log sliders).

## Jon's answers to the phase 3c and missile questions (2026-12-15)

Phase 3c: (1) make the torch wavelength gap-aware; (2) old saves need no migration; (3) the bar jump is to be tried in play (how to see it is in the sensor-rework-6 report); (4) recipes carry their own fuel energy, data-driven, default zero; process heat is electrical draw plus fuel; (5) count life support again; grid loss stays but is undecided; (6) fit the T10 to stock ships with room. Missiles: (7) keep `RequireActiveLock = true`; (8) the fire control torch adds mass and power draw like the active sensor's, and the stock ships are redesigned to fit; (10) missiles get a sensor profile and point defence finds them by detection; (11) the stock missiles get guidance suited to their job; (14) keep the 600 s cue and the 30 s track age.

## Sensor-rework-6, as built (2026-12-15)

Built on `sensor-rework` (fast-forwarded first to `DamageBranch`, which already held it plus 16 layout, weapon-face and space-ground commits). Focused tests pass, **not played**.

**Fire control torch cost** (`beam-fire-control` template). Mass + Torch Power / 1000 kg (1 kg/kW); a Power Draw of 0.01 + 4 × Torch Power kW (`PowerConsumerAtb`, tier Control). Warp Tech "Beam Fire Control" is now Range 10 (89 W torch, 0.37 kW, 60 kg; Range 100 would have been 0.89 MW and about 1 t). Expanse ships use a new "Fire Control 100 kkm" (187 kW torch, about 0.75 MW, against 50 to 300 MW of reactors). No stock design gained a warning.

**Missile sensor profile.** `MissileProcessor.CreateMissile` gives every missile a `SensorProfileDB` with sunlight reflection (albedo 0.5 × πr² from its `MassVolumeDB`, kept up by the hourly reflection pass). The engine's plume (thrust in W at 811 nm, from the engine's `SensorSignatureAtb`) is emitted only while `MissileGuidanceProcessor` sees the missile burning. `MissileTargeting.Sees` no longer uses the map rule: point defence, retargeting and submunitions see a missile through a contact, their own sensors or a seeker. `EntityManager.OrdnanceVisible` now only draws ordnance on the map (no detection cost added per tick).

**Stock missile guidance** (`ExpanseFlashpointStart`): Torpedo: 10,000 km link + active seeker (100 W torch); Lance: link + passive seeker; Hydra bus: link; Dart: dumbfire; new Interceptor (20 kg: SRB, frag, missile-class active seeker, 15 m prox, 1,000 km link), not loaded on any launcher yet. The 100 kkm fire control locks well past the link range. The Donnager gets a third ordnance magazine: its 16 Lances and 16 Hydras, now with suites, filled 86 % of two (the scenario keeps 15 % spare).

**Lock in the client.** `FireControlSnapshot` carries Locked, ActiveLock, HasContact, SignalToNoise, TorchOn, TorchPower_W, LockRange_m, TrackAge_s. The ship's Fire Control tab shows "Locked, echo SNR x", "Tracking, no echo (locks inside …)" or "No track", and "Torch on (power)" or "Torch off".

**Torch wavelength gap.** The fire control's Torch Wavelength has the sensors' gap formulas: with radio and no Bolometers the 14 µm to 1 mm stretch is greyed on its slider (`DotSlider.SetNextGap`), a slid or typed value in it snaps to the nearer edge, a loaded one shows a red line, and the server refuses it (`ComponentDesigner.RangeGapProblem` checks single sliders too).

**Colony heat.** `ProcessFuelFactor` is gone. A recipe may set `FuelEnergyCost` (kWh of fuel a batch, default 0): stainless steel 40, carbon fibre 1,400, RP-1 2,500, methalox 2,000, hydrolox 13,000, plastic 10, Concrete (`space-crete`) 30. A job copies it per point; a line totals `FuelUsedLastDay`; colony heat adds that over 24 h. The life-support line counts again. Warp Tech Earth at the start: 9.55e7 W before, 9.20e7 W after (life support +8.1e4 W; the old 3× fuel on idle lines gone; Earth runs no fuel recipe at the start, a busy refinery on stainless adds 2 kWh per point).

**Thermal Sensor T10 on ships.** Fitted to the Warp Tech gunship, dropship, starship, surveyor, crust surveyor, prospector and sensor sat (about 0.1 t, 0.1 kW and 1 crew each). Hook for phase 2b: ships emit no hull heat yet, so the T10 sees colonies and engine plumes only.

**Nose rule.** The solver dropped any shaped nose that added a layout error, the design's own choice too, so on ships with a fore weapon (Pella, Skiff, Tachi, Donnager, Leonidas) every Nose setting gave the same cut hull. Now a nose or stern the design sets itself is kept (`ResolvedLayoutStyle.KeepEnds`) and its error shown; a style's nose still falls back, and the Layout Rules panel says so.

**Clean stock layouts.** Clear arcs now clamp at 80° (was 89°): a hemisphere turret on a side was "blocked" by any neighbour a little taller within about 57 times its arc depth (see `damage-solar-autorotate-notes.md` question 3). Fore and aft external pairs of one design mirror across the centreline (the Truman's two sensors). The Starship gets a battery. `EveryWarshipDesign_HasACleanLayout…` passes; the only red lines left are the Sensor Sat's "no thrust".

### Tests (sensor-rework-6)
`MissileSensorProfileTests`, `AntiMissileTests`, `StockMissiles_CarryGuidanceSuitedToTheirJob_AndFitTheirLaunchers`, `TheFireControlTab_ShowsLockedTrackingOrNoTrack_TheEchoSnr_AndTheTorch`, `RadioWithoutBolometers_RefusesAFireControlTorchWavelengthInTheGap`, `ColonyHeat_AddsWhatInstallationsDraw_LifeSupport_TheRecipesFuel_TheGridLoss_AndThePlantsLoss`, `RefiningEnergy_IsChargedAtTheRefinery_NotTheMine` (fuel), `NoseRuleTests`, `CrewFormulaTests`, `CrewLifeSupportTests`.

## Sensor-rework-7, as built (2026-12-15)

Jon's asks: no magic missile visibility; log shoot-downs and new contacts; fold runs of them in the log UI. Focused tests pass, **not played**.

**No map rule for missiles.** `EntityManager.OrdnanceVisible` is gone. Its salvo and beam half stays as `ShotVisible` (they have no sensor profile, so without it nobody would ever see a round). A faction sees, draws and lists a hostile missile only while it holds a sensor contact on it; the system snapshot, the per-tick mover refresh and every server visibility check go through that one test (`IsEntityVisibleToFaction`).

**Missile contacts each second** (`Sensors/SensorContacts/MissileContacts.cs`). `SensorScan` now leaves missiles out (a scan minutes apart would add and drop them out of step). Once per guidance tick, before point defence fires, each system with missiles in flight runs one pass:
- for every missile and every other faction with working receivers in the system (ships and colonies, not seekers), `MissileTargeting.Detects` (sunlight, plume, an active sensor's echo while its torch is on);
- the first receiver that sees it makes or refreshes the contact; the one that saw it last is tried first, so a missile in steady view costs one detection a faction a second;
- a contact not refreshed for `LoseAfter_s` (5 s) is dropped. The faction's memory of a lost or destroyed missile is dropped with it (no `FactionInfoDB.SensorContacts` growth, no left-over message subscription);
- gaining and losing push `EntityRevealed` / `EntityHidden` to that faction, so the map adds and drops the missile at once.
Point defence, retargeting and submunitions use `MissileTargeting.Sees` as before; the faction contact it checks first is now kept fresh every second, so one ship's sight serves the whole side.

**Logs.**
- `EventType.ContactGained` (faction event log): "New contact: ship|missile|colony|body|object <name>." when a faction gains a contact on something it does not own and does not see by default (`VisibleByDefaultDB`), from either path (`SystemSensorContacts.AddContact`). Every time a lost contact is regained, including one found where its ghost predicted, is another sighting. The faction's log keeps one entry per contact, moved to the newest place, with the number of sightings and the time of the latest; known contacts never pause. The previous ReacquireLogGap now only governs when officers note a hostile sighting.
- `EventType.MissileShotDown`: each kill of a point defence mount ("Defender: Shot down Hornet x4 from MCRN Donnager with CIWS Turret.", "2 of … (2 still flying)") and of an interceptor ("… with interceptor <name>."), at the tick time, to the defender's faction; the same line goes in the defender's ship log (`ShipLogEntry.Group = "shot-down"`). An interceptor's kill replaces its old "From … — intercepted …" line in the launcher's log; a miss still reports there. The per-pass "Point defence fired N shots…" event is unchanged.
- Both types: 500 entries / 365 days retention; both can be ticked under "Pause on → Combat" (off by default).

**Folding in the UI** (`Client/Interface/Windows/LogRuns.cs`). The game log window folds a run of two or more `MissileShotDown` (or `ContactGained`) entries in a row into one tree row ("12 missile shoot-downs to <time>", "8 new contacts …"); the ship's Log tab does the same for lines with a `Group`. Only neighbours fold: an entry of any other kind between them starts a new run, nothing is reordered, and expanded children are in log order. A pause-reason highlight opens its folded row.

**Cost of the missile pass** (measured with a throwaway test, quickstart, 20 ships with 40 receivers, 300 hostile missiles): 2.4 ms a pass when every missile is in view (the receiver that saw it last answers), 14 ms when none is (every receiver tried, about 1.2 µs a detection). One pass per system per simulated second while missiles fly.

### Tests (sensor-rework-7)
`MissileContactTests` (shown only with a contact; held 5 s then dropped; logged once, not on quick reacquire, again after the gap), `PointDefenceTests.AShootDown_IsLogged_…`, `LogRunsTests`, and the reworked `OrdnanceVisibilityTests` order 1 and `MissileSensorProfileTests.TheTarget_SeesTheMissile_…`.

## Sensor-rework-8, as built (2026-12-15): log filters

The game log window and the Log tab (ships, fleets, colonies) get a filter bar: a search box, one "show" checkbox per category (Detections, Point defence, Weapons fire, Hits and damage, Missiles, Other), and in the game log a list to show one entity. A "Clear filters" button and "Showing N of M" appear while a filter is on. Filters only hide entries: the rest keep their order, and folding (`LogRuns`) runs on the filtered list, so a run split only by hidden entries folds into one row. Settings last while the client runs (the game log's on its window, one shared setting for every Log tab); they are not saved. Opening the game log from a pause reason clears its filters so the reason's rows are shown.

- The logic is `Client/Interface/Windows/LogFilter.cs` (no ImGui); the controls are `LogFilterBar.cs`.
- A ship's-log line carries its category (`ShipLogEntry.Category`, `ShipLogLine.Category`, new `Api.LogCategory`), set by `ShipCombatLog` (fired missiles and missile reports: Missiles; gun and beam fire: Weapons fire; shoot-downs: Point defence; hits taken and orbital strikes on a colony: Hits). Every other line, and lines from older saves, are Other. `ShipLogDB.Clone` now copies `Group` and `Category`.
- A game-log event's category comes from its type: `ContactGained`, `DoomAsteroidDetected` are Detections; `MissileShotDown` is Point defence; `ShipDestroyed`, `CrewLosses` are Hits. The shared weapon types (`TargetHit`, `TargetMissed`, `TargetDestroyed`) are split by how the message opens: "Point defence…" is Point defence, "Missile …" is Missiles, else a miss is Weapons fire and a hit or kill is Hits.
- Search: any case, on the type, entity and message (game log) or the line's text (Log tab).

### Tests (sensor-rework-8)
`LogFilterTests` (categories, order kept and runs merged when a category is hidden, search and entity filter, ship-log lines); `ShipCombatLogTests` check the categories the combat lines carry.

## Log tweaks, as built (2026-12-15): incoming/outgoing, saved filters, pause reason

Changes to sensor-rework-8 above.

- **Incoming and Outgoing replace Hits and Missiles**, from the viewing faction's side. `LogCategory` keeps its saved numbers: 4 is now Incoming (was Hits), 5 is Outgoing (was Missiles). Checkboxes: Detections, Point defence, Weapons fire, Incoming, Outgoing, Other, each with a tooltip.
- Game log: `LogEvent` now carries `FactionId` (the event's faction; for a weapon event, the side that fired) and `TargetFactionId` (the target's owner, from the engine `Event.TargetFactionId`, set where missiles, guns, beams and orbital strikes raise their results; null in older saves). A non-point-defence `TargetMissed` is Weapons fire, either way. A non-point-defence `TargetHit` or `TargetDestroyed` (missile, gun, beam or orbital strike) is Incoming when the viewer owns the target (so friendly fire and an orbital strike on our colony with no known attacker are Incoming), else Outgoing when the viewer fired it, else Incoming. `ShipDestroyed` and `CrewLosses` are Incoming.
- Ship's log: hits taken and orbital strikes on a colony are Incoming; missile reports to the launcher ("From Hornet x4 — …") are Outgoing; missile launches are Weapons fire, like gun bursts. A launch line saved before this reads as Outgoing.
- **Saved filters.** The game log's filter and the shared Log-tab filter are `GameSettings.GameLogFilter` and `GameSettings.ShipLogFilter`, saved in `game-settings.json` (on exit and from the Settings window, as the other settings). Hidden categories and search are kept; the entity is not saved (an older file that has one still loads). An entity with no row in the current log is dropped, so a name chosen in an earlier game this session does not hide everything. "Reset to defaults" in Settings resets them too.
- **Pause reason.** Opening the log from the pause reason keeps the filters. The rows behind the pause are shown even when the filters (or `HidenEvents`) hide them, marked "[pause]", with a note and a Dismiss button above the table; closing the log also ends it. The saved filters are not changed.
- Tests: `LogFilterTests` (incoming/outgoing for each hit and kill and side, misses as weapons fire, target ownership: orbital strike on our colony, friendly fire, enemy hit on us, our hit on the enemy, no faction info; the old saved numbers, the `GameSettings` JSON round trip without the entity, the pause row kept past the filters). `ShipCombatLogTests`: a missile hit's engine event carries the target owner and projects to Outgoing/Incoming.

## Open questions for Jon

Answered ones are above. Still open, or new (2026-12-15):

**Answered 15 Dec** (Jon):
- (1) Grid loss in colony heat: kept.
- (2) Fuel energy figures: kept, no per-industry fallback.
- (3) Missile albedo stays 0.5 until missiles have armour materials.
- (5) Interceptor: a pair (2) on every warship with a launcher and an ordnance magazine. **Not built**: a launcher's ordnance is held on its design's shared `MissileLauncherAtb`, and every stock launcher design is committed to the Torpedo, Hydra, Lance or Dart, so no ship can fire an Interceptor without a redesign (a new launcher design, or one launcher swapped) or per-launcher loading. Waiting on Jon's choice. **Built 15 Dec:** the loaded missile is now per launcher (`WeaponState.AssignedOrdnance`). Every stock Flashpoint warship has two Interceptor Launchers (300 mm x 1 m coil, `flashpoint-design-interceptor-launcher`), off its fire controls so point defence fires them, and 10-20 Interceptors in its magazine (`ExpanseFlashpointStart.InterceptorStock`).
- (7) A nose or stern from the faction's house style is kept and its error shown, like the design's own (`ShipDesignLayout.StyleFor` sets `KeepEnds` when the house style sets an end). The defaults and presets still fall back, so stock layouts stay clean.
- (8) Arc clamp 80° kept; it only affects the designer's layout check.
- (9) A design with no engine components is a satellite or station: no "no thrust" error in the designer (it shows "No engines: stationary") and the server's validity no longer asks for an engine. A design with engines but no thrust still gets the error.

1. **Grid loss in colony heat.** Kept, undecided.
2. **Fuel energy numbers.** The seven `FuelEnergyCost` values are estimates; components, installations and ships burn no fuel. Add a per-industry-type fallback?
3. **Missile albedo.** Missiles reflect at the default 0.5. Should a missile's material set it (stealth coatings)?
4. ~~**Missile retention.**~~ Superseded by sensor-rework-7: missiles are faction contacts, refreshed every second, dropped 5 s after the last detection (see 13).
5. **Interceptor.** The new design is not on any Expanse launcher. Load one, or a PD launcher?
6. **QA strike missile** stays dumbfire.
7. **Shaped noses from a style.** They still fall back silently in the layout (the panel now says so). Keep that, or show the error?
8. **Arc clamp.** 80° is a judgement; wider arcs than 160° in plan view are not modelled.
9. **Sensor Sat.** The designer calls it invalid ("no thrust"). Exempt designs with no engines (satellites)?
10. **Torch pointing**, **seeker scan time** and **planetary defence auto-targeting** (old 9, 12, 13) are still open.
11. **Old designs in a gap** (old 2) are still not refused on load; Jon said no migration.
12. **Salvos and beams** are still shown by rule (`ShotVisible`: aimed at you, or fired by a ship you see). They have no sensor profile. Give rounds a profile, or keep the rule? (new, sensor-rework-7)
13. **Missile contact timing.** A missile contact is dropped 5 s after its last detection, and a contact regained within 5 minutes of its last detection is not logged again. Both are judgement calls. (new)
14. **What "new contact" logs.** Every entity not owned by the faction and not visible by default (ships, missiles, colonies, asteroids, comets, jump points without `VisibleByDefaultDB`). A new game's first scans may log a burst of asteroids (folded into one row). Exclude bodies? (new)
15. **Pass cost when nothing is seen** (14 ms for 300 missiles × 40 receivers) could be cut by checking unseen missiles every other second. Not done. (new)
16. **Log filter categories.** A missile's hit on a ship is under Missiles (both the launcher's report and the faction event), but the target's own "Hit by a missile" line is under Hits. Weapon misses are Weapons fire. Is that the split you want? (new, sensor-rework-8)
17. **Log filters are not saved** with the game or the client settings, and one setting serves every Log tab. Save them, or keep one per window? (new)

## As built (2026-12-20)

Branch `sensor-rework-1220`. The six remaining plan items are built. The solution builds with 0 errors and the focused tests pass (see "Tests" below). **Not played.** No save migration.

### 1. First planet scan
- `SensorResolution`: θ = max(floor, 1.22 λ / D), D = √(4A/π), λ the band's middle. The floor is **2.5e-7 rad**, a Hubble-class pointing limit. A sensor's aperture is `SensorReceiverAtb.ApertureArea_m2`, set from the template's `Antenna Size` (`electronics.json`, passive and active). A receiver with no aperture (the ordnance seeker, older attributes) falls back on 8e-12 W / best sensitivity.
- Gate **n = diameter / (R θ) ≥ 100** (`PlanetScan.GateElements`). With the floor that is generous, as the plan said it would be. The S50 resolves Luna to about 0.93 AU and Mars to about 1.8 AU, so Earth's scanner reads the inner system at the start. The floor is the dial if this should need a ship nearby: 1e-6 rad makes every range four times shorter.
- The scan also needs a detection: the body's reflected light and blackbody glow on the receiver's triangle. Sol bodies loaded from JSON have no profile, so `PlanetScan.BodySignal` works this out.
- Quality ladder (`PlanetScanFields`), all at n ≥ 100:

  | Quality | Fields revealed |
  |---|---|
  | 0.2 | body type, and temperature if the band takes in its thermal glow |
  | 0.4 | radius and mass |
  | 0.5 | gravity and albedo |
  | 0.8 | atmosphere, only with a band of Δλ/λ ≤ 0.5 |

- Records are per faction, in `GeoSurveyableDB.SensorScans` (`PlanetScanRecord`). The first pass of the gate logs `SensorScanCompleted`.
- **The geo-surveyor is kept.** The `geo-surveyor` template is used by the tutorial and by many tests, so it stays. `GeoSurveyLevels.CanFoundColony` is now "L1 survey **or** sensor-scanned". Minerals (the L1 reveal) still need a geo survey.
- UI: the survey tree's Colonize node is locked until a scan, with the text "Needs a sensor scan: best n = X of 100 resolution elements, quality Y %…". The Surface node tooltips carry the same line, and read "Sensor-scanned: …" once scanned. `GeoSurveyView` gained `SensorScanned`, `SensorElements`, `SensorQuality` and `SensorKnown`.
- Planner: a ship with a passive sensor but no geo-survey gear, given a survey goal, plans a **sensor pass** (`PlanSensorPass`). It flies to the body and waits inside its own gate range until the faction may found a colony there.

### 2. Ship IR and albedo by wavelength
- Each emission now has a kind (`EmissionKind`):
  - **Drive** plumes scale with `EngineThrottle.Of`. A coasting ship shows no plume. Missiles are exempt.
  - **Reactors** scale with output / max output, never below 0.1, and use a blackbody-wide waveform.
  - Every ship has **hull heat**: ε 0.9, 300 K, σT⁴ × 4πr², with a blackbody triangle from 0.5 × to 3 × Wien's peak.
- Planet thermal emission now uses the same blackbody-wide triangle.
- Albedo curve (`SensorProfileDB.AlbedoCurve`), built from the armour: the armour's `Albedo` at 550 nm; at 10 µm, max(Albedo, reflectivity peak) for a metal (reflectivity peak ≥ 0.5), otherwise 0.1; at 1 mm, 0.95 for a metal, otherwise 0.3. Values in between are interpolated linearly in log λ. `ArmorBlueprint` can override the 10 µm and 1 mm values with `InfraredAlbedo` and `RadarAlbedo` (-1 = derived).
- Reflection is computed at each star waveform's peak. An echo is computed at the torch's band middle; this covers active sensors, fire control and the missile seeker.

### 3. Contact quality and identification
- `ContactIdLevel`: Blip, Size, Class, Identified. The level is the lower of the level by quality (0.2 / 0.5 / 0.8) and the level by resolution elements (1 / 3 / 30). An SNR of 100 or more raises the resolution level by one step. The level only rises over a contact's life.
- Error bars (`ContactIdentification.RelativeError`) shrink with quality and with n.
- **Range known**: from an echo, from a second scanner within 1 h (triangulation), or from brightness at SNR ≥ 1000. Range knowledge lapses after 6 h. Without it the contact is bearing-only, and `RangeRelativeError` stays high.
- **Fade hold**: a missed contact is kept for 1.5 × the sensor's scan time (at least 60 s) after its last detection before it is dropped. `ActiveSensorTests` was moved to this rule.
- Labels: "Unknown object", "Object, ~43 m", "Ship, Frigate class", then the name. These are used by the projector's `NameView` and `ShipView`. A design name is shown only from Class up.
- UI: `ContactView` (level, label, quality, SNR, n, range, mass and speed estimates with error bars, spectrum, best sensor) is projected for non-owners. The entity card shows `SensorContactPanel` with the triangle view.

### 4. Beams, sweeps, EMCON
- Torch pointing (`SensorReceiverAbility.Pointing`):
  - **Sweep** is the default: the whole sky, no gain.
  - **Sector** points an axis and half-angle.
  - **Lock** points at a contact, and falls back to a sweep when the contact is gone.
- Pointed gain is 4π / covered solid angle, capped at 1000. Outside the beam a listener hears the **2 % sidelobe share**. Echoes outside the cone are not computed.
- `SetSensorPointingCommand` sets the pointing.
- **Fire-control torches stay unpointed.** They are short-range, and a lock already aims them.
- EMCON (`EmconDB`, `SetEmconCommand`; applying it to a fleet applies it to its ships):

  | Level | Sensor torches | Fire-control torches |
  |---|---|---|
  | Active | yes | yes |
  | PassiveOnly | no | yes |
  | Silent | no | no |

- **Being painted**: a torch reaching one of our scanners at main-beam strength marks the painter's contact `PaintingUsAt`, and logs `BeingPainted` (at most once per painter per hour). **AI factions go dark when painted**: they switch to PassiveOnly. The player does not, unless `GoDarkWhenPainted` is set.
- UI: the fleet window has a Sensors tab with EMCON radio buttons and a pointing combo for each active sensor (Sweep, or Lock on a contact). The log has labels and filters for both new event types.

### 5. Designer star hook
- The TargetBodyPreview "Preview at" dropdown now works for passive and active sensors. `SensorDesignPreview.Rows` lists:
  - "Lit by" (the body's star, or a preset: G2 5772 K, M5 3050 K, A0 9600 K, each at 1 AU-equivalent flux);
  - detection ranges for the reference targets: a 1 km rock (albedo 0.1), a 300 m² hull, a 1,000-person colony's lights, a 1 MW drive plume, and a 300 K hull. These use the same `DetectonQuality` with a bisection between 1 m and 1e16 m;
  - the echo range on the reference hull for an active sensor;
  - "First scan of X" (the gate range).
- **Tune to star** centres the band on the star's peak. **Tune to thermal** centres it on the previewed body's thermal peak, or a 1,000 K plume's when there is no body. The band is as wide as the tech allows, shifted onto the track rather than shrunk.
- The triangle view (`SensorTriangleView`, log-log) draws the sensor's V and the signals. It appears in the designer and on the contact panel.

### 6. Performance
- **Early-out**: a target whose peak total (emissions plus reflection, × 1/(4πd²), plus an echo bound) cannot reach the receiver's best sensitivity is skipped. A test checks that the early-out gives the same detections as the full scan.
- **Reflection cache**: `UpdateReflectionProfile` reruns only when the distance to any star changes by more than 0.5 %, or when the profile's inputs (stars, albedo, size) change.

### Tests
- New: `SensorRework1220Tests`, 20 tests.
- Moved to the fade hold: `ActiveSensorTests`.
- The existing focused set (Sensor, GeoSurvey, TargetBodyPreview, ActiveSensor) passes except `GeoSurvey_EmptyChair_NotAtBody_IsRejected`. That test predates the captainless survey trip (commit 0afcb47c6) and is logged in `agent-notes.md`.

### Open (for Jon)
1. Is a pointing floor of 2.5e-7 rad too generous? Earth's scanner sensor-scans the inner system on day one.
2. Should the player also go dark automatically when painted? The default is no.
3. Is a 60 s minimum fade hold right for slow scanners?

## Ghost contacts, as built (2026-12-25)

Branch `ada-ghost-contacts-1225`. Focused tests pass, **not played**. When our sensors lose a ship it leaves a **ghost** (`GhostContact`), which moves on as the ship was last seen to.

- **What leaves one**: ships only. A missile or rock is dropped as before. A ship whose owner shares positions with us (the Ships grant) leaves none: it is on the map anyway.
- **Kept apart from contacts** (`SystemSensorContacts.GetGhosts`). `HasSensorContact` is false for a ghost, so nothing can lock or fire at it, and nothing of where the ship really is reaches the client.
- **Losing a contact**: a scan's contact is lost once nothing has seen it for its fade hold, whichever scanner made it. `ContactWatchProcessor` (every 5 minutes) also checks, so a contact is lost even when its only scanner is gone.
- **Prediction** (`ContactMotion`), taken at the last detection: an orbit follows its orbit; a warping ship goes straight on at its warp velocity; one under newtonian movement goes straight on relative to its parent, ignoring gravity; anything else stays where it is beside its parent.
- **Found again**: compared with the prediction at that moment. The tolerance is 1,000 km + 10 m/s × age. In warp we add 1 % of the distance flown; in orbit it is at most 10 % of the orbit's radius (but never under 1,000 km). Within it, the contact is the same one: no log entry, and what we knew of it is kept. Outside it, or after the ghost expired, it is a `ContactGained`.
- **Disproved** (`GhostDisproof`): each scan works out the signal the ghost's last known hull heat, reactor heat and reflected light would give us where it is predicted to be. At a signal to noise of 2 or better, a miss drops the ghost at once. Drive plumes and torches do not count, so a ship that stopped burning is not taken for gone. A hostile or tracked one logs "Track lost".
- **Expiry**: 7 days after the last detection. Silent unless it is tracked.
- **A ship that is destroyed or jumps out of our sight** keeps its ghost. We did not see it go.
- **Friendly silence**: a ship whose owner grants us Ships raises no `ContactGained`. Friendly stance alone does not silence it.
- **Sensors grant** (`FactionGrants.Sensors`): the granter's contacts and ghosts show on our map, marked with who shares them. They log nothing for us and give no lock. A Friendly or Allied stance does not tick it.
- **Client**: a ghost is dimmed, with a dashed track and "Ghost · 4h ago" on its label. The contact panel, entity card and contact lists say whether a contact is live or predicted, and how old it is.

## Tracked contacts, as built (2026-12-25)

We can **track** any ship contact or ghost from the contact panel (`SetContactTrackCommand`). Tracks are saved (`FactionInfoDB.TrackedContacts`) and outlive the contact, so a ship found again is still tracked.

- **Alerts** (`TrackedContactAlert`; pauses by default, like other log events that can be set to pause): a change of course of more than 10 m/s (in warp, 1 % of the speed), going into or out of warp, being found off its predicted track or in another system, losing the track, and coming within a set range. One long burn alerts once.
- **Range alert** (`SetContactRangeAlertCommand`): one for each contact, measured to a colony, body or ship we can see in the same system. It alerts once as the contact comes in, and again only after it has gone out to 1.1 × the range. A ghost's predicted position counts.
- Alerts are judged from detections, never from where the ship really is.
- **For the Sensor Officer's seat, later**: `Game.SensorWatch` (`ISensorWatchProvider`) decides how many contacts can be tracked, how long ghosts last, how far off still counts as the same track, and which alerts are raised. `DefaultSensorWatch` has no limit and raises them all. It is not saved.

### Tests (ghosts and tracking)
`GhostContactTests` and `ContactTrackingTests`.
