# Sensor rework

Status: phases 1 and 2 built 2026-12-14 on `sensor-rework` (from `space-ground`), focused tests pass, **not played**. Phase 2b (IR signatures and IR sensors) and phases 3-6 are proposals: do not build until asked. Active sensors have a design write-up below ("Design review and active sensors"), no code. A game restart is needed; old saves are not migrated (Jon, 2026-12-14).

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

## Proposed phases (not built)

**Phase 2b: thermal (IR) signatures and IR sensors.**
- Give hot things a proper IR signature: drives scaled by *current* thrust (`EMData.StateLoad` exists and is unused, so a coasting ship is as loud as a burning one today), reactors by output, radiators by waste heat, from σT⁴ × area at their temperature with a blackbody-wide waveform (about 0.5-3 × the Wien peak, as the colony's waste heat now uses). Planets' thermal waveforms (`PlanetEmmisionSig`, ±400-600 nm) want the same width.
- Make `tech-antenna-bandwidth` a fractional bandwidth (Δλ/λ) instead of a fixed 500 nm. At 10 µm a 500 nm band catches only about 4 % of a 300 K blackbody, and at radio wavelengths it is meaningless.
- Add IR sensor designs (peak 3-15 µm) next to the optical ones. A coasting ship should be dark; a burning one should be loud.

**Phase 3: active sensors.** Superseded in detail by "Design review and active sensors" below.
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

This is the rule the engine should follow. Phase 2's `SensorTools` detection is close: in-band share of the signal minus a threshold that rises from best to worst towards the band edges, quality = 1 - off-peak. Differences to resolve: it measures off-peak at the centre of the overlap, not at the signal's peak, and has no 2x penalty when the peak is outside the band.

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

## Open questions for Jon

1. **Colony loudness.** With 10 kW a person, Earth's 8,000-person start colony emits 9.5e7 W: the scanner sees its lights at only 0.03 AU, and its IR not at all (no IR sensors). A million-person colony is seen at about 0.5 AU. Is a colony's population a head count, or should a person count for more (a population scale), or should industry add its own heat per installation, to make colonies "fairly loud" across a system?
2. **Bandwidth as a fraction** (Δλ/λ) instead of a fixed number of nm, before IR sensors (phase 2b)? Without it IR and radio sensors are much weaker than visible ones.
3. **Active sensor balance.** A plain radar equation gives echoes at hundreds of km while the torch is heard across most of an AU. Add a coherent processing gain (and how big), or keep active sensors short-range and dangerous?
4. **Armour albedos.** Stainless 0.55, aluminium 0.6, titanium 0.5, plastic 0.3 (most Warp Tech hulls are plastic, so ships got darker). Right direction?
5. **Missile seeker band.** It still uses two separate inputs (ideal wavelength and bandwidth, with its guidance-type enable formula). Move it to the min/max range slider too?
