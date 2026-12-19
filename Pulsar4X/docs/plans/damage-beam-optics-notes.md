# Damage: beam optics (as built)

Built on `damage/beam-optics` (from `DamageBranch` at fd0c7ae14). A laser hit's spot now depends on range, aperture, wavelength
and beam quality, and armour reflects by wavelength. Before this, every beam hit used the engine's smallest spot (`BeamRadiusM: 0`)
and one reflectivity number per material.

## Optics (`GameEngine/Weapons/WeaponBeam/BeamOptics.cs`)

Conventions: every size is a **radius**, every angle a **half-angle**; the aperture D is the **diameter** of the output lens or
mirror. Wavelengths are nm, everything else SI.

- Divergence θ = 1.22 · M² · λ / D (Airy first-null half-angle of a circular aperture, times beam quality).
- Waist w₀ = 1.22 · M² · λ · N, N = `FastestFocalRatio` = 1 (the smallest spot any optic can focus to).
- Spot at range R: r(R) = √(w₀² + (θR)²). This is the Gaussian-beam law w(z) = w₀√(1 + (z/z_R)²) with z_R = w₀/θ. At combat
  ranges it is θR (the focused spot of aperture D at focal distance R); at point blank it is w₀. It is never 0 or NaN.
- Fluence F = E / (π r²), J/m² (`FluenceJm2`).
- Bad inputs: aperture or wavelength that is ≤ 0, NaN or ∞ falls back to `DefaultApertureM` 0.5 m or `DefaultWavelengthNm` 700 nm.
  M² < 1 is clamped to 1; M² that is NaN or ∞ falls back to `DefaultBeamQualityM2` 1.5. A range that is negative, NaN or ∞
  counts as point blank.

Example: D 0.5 m, λ 1000 nm, M² 1.5 gives θ = 3.66 µrad, so r is 3.7 mm at 1 km (the engine floors it at 1 cm), 11 cm at 30 km
and 37 cm at 100 km.

## Carrying it to the hit

- `GenericBeamWeaponAtb`: new `ApertureM` and `BeamQualityM2` (both `[JsonProperty]`), with initialisers 0.5 m and 1.5. Designs
  and saves made before this have neither field and load with those defaults. There is a new 5-argument constructor; the old
  3-argument one is still there. Weapon stats now show Aperture and Beam Quality, and Wavelength is labelled in nm (it was shown
  as metres).
- `BeamInfoDB.Frequency` is renamed `WavelengthNm`. A private set-only `[JsonProperty("Frequency")]` property still reads beams
  in older saves. New fields: `ApertureM` and `BeamQualityM2`.
- `BeamWeaponProcessor.FireBeamWeapon` takes optional trailing `apertureM` and `beamQualityM2`, so existing callers still compile.
- `BeamWeaponProcessor.OnHit` sets `BeamHit.BeamRadiusM = BeamOptics.SpotRadiusM(aperture, λ, M², range)`. The range is measured
  from the firer's current `PositionDB` to the target's predicted position at impact. If the firer is gone or has no position,
  the range is 0, which gives the waist and then the engine's 1 cm floor.
- `BeamHit` itself is unchanged, so the BPL warheads on `damage/mirv-bpl` still compile and can pass their own spot radius.

## Reflectivity by wavelength

- `MaterialProfile` (abstractions) has two new optional trailing parameters, `ReflectivityOnsetNm` and `ReflectivityFullNm`
  (default 0), plus `ReflectivityAt(nm)`. Together they describe a metal-like edge: nothing is reflected at or below onset; the
  share rises linearly to `Reflectivity` at full; above full it stays at `Reflectivity` (polished metal is still a mirror in the
  IR). If there is no edge (full = 0), or the wavelength is not usable, the result is the scalar `Reflectivity`, so materials
  without band data behave exactly as before. The result is always clamped to 0..1.
- Armour gets its edge in `DamageMaterials.ForArmor` from the blueprint's `PhotonReflectivity`: `WavelengthMin_nm` is the onset
  and `WavelengthAverage_nm` the full point. `WavelengthMax_nm` is not used, because a triangle band would make IR beams pass
  straight through metal. The four known armours keep their handbook reflectivity as the full value.
- Component and contents materials have no edge, which changes nothing for them because the simple engine only reflects at the
  armour plate.
- `SimpleDamageEngine` beam case: reflected = E · `ReflectivityAt(λ)`; the absorbed energy spreads over π·max(r, 1 cm)²; the plate
  stops thickness · area · ρc_p(T_melt − 300 K). Put another way, the beam burns through when the fluence exceeds
  thickness · U. A NaN radius now uses the floor (before, it propagated NaN). The kinetic and blast cases are unchanged.
- `SceneHash`: a material's edge is appended (`,edge:onset,full`) only when one of the two values is non-zero. Materials without
  an edge hash exactly as before. Armoured ships do get a new hash once, because their armour now has an edge. That is a real
  change to the structure, and it only affects in-memory replays and engine blobs keyed on the hash.

## Basemod data

- `armor.json`, as `PhotonReflectivity` min / average / max in nm, plus peak:
  - stainless steel: 200 / 1000 / 20000, 0.6
  - aluminium: 100 / 200 / 20000, 0.9
  - titanium: 200 / 1200 / 20000, 0.55
  - plastic: 100 / 300 / 20000, 0.05
  - The peaks match the handbook values in `KnownArmor`.
- `weapons.json`, `laser-weapon`:
  - `Lens Diameter` is now metres: 0.05–10, default 0.5. It was a unitless 1–10000 with default 5000.
  - New `Beam Quality` (M², tech display, 1.5).
  - `Focal Length` is now only the range at which the readout is shown.
  - The unphysical `Beam waist` (Operating Temperature² · …) is replaced by a `Spot Radius` readout that uses the same formula as
    `BeamOptics`.
  - `genericBeamWpnAtbArgs` now passes `Lens Diameter` and `Beam Quality`.
  - `Target Wavelength` is unchanged (1–10000 nm, default 10000, a CO₂-class IR laser).

## Files

- New: `GameEngine/Weapons/WeaponBeam/BeamOptics.cs`, `Pulsar4X.Tests/Damage/BeamOpticsTests.cs`, this note.
- Changed: `GameEngine/Weapons/WeaponBeam/{GenericBeamWeaponAtb,BeamInfoDB,BeamWeaponProcessor}.cs`,
  `Pulsar4X.Damage.Abstractions/Scene.cs`, `GameEngine/Damage/Simple/SimpleDamageEngine.cs`,
  `GameEngine/Damage/ShipSceneBuilder.cs`, `GameData/basemod/TemplateFiles/{armor,weapons}.json`, `docs/master-plan.md` (one row).

## Tests

- `dotnet build Pulsar4X.sln -m:2`: 0 errors.
- `--filter FullyQualifiedName~BeamOptics`: 13 passed.
  - Spot over range, wavelength, aperture and M².
  - Waist, and bad inputs.
  - Fluence.
  - Reflectivity edge, and no-edge materials unchanged.
  - Basemod armour edge.
  - Simple engine: spot decides burn-through; X-ray beats visible beats IR on reflective armour.
  - A game test with a recording engine: `OnHit` gives `BeamHit.BeamRadiusM` the spot for the firer–target range, a wider aperture
    gives a smaller spot, and a lost firer gives the waist.
  - The default laser design carries an aperture of 0.5 m and M² 1.5.
- `--filter FullyQualifiedName~Pulsar4X.Tests.Damage.`: 71 passed.
- The full suite was not run, as instructed. `DesignerSliderTemplateTests` still lists `laser-weapon/Lens Diameter` as a decimal
  log slider; the new bounds meet its rules (min > 0, max > min), but that test was checked by reading, not run.

## Open questions for Jon

1. **Edge shape.** A linear ramp from onset to full, then flat into the far IR, and `WavelengthMax_nm` is ignored. Should real
   metals keep rising toward 0.98 in the far IR (a second point), or is one edge enough?
2. **Known armour peaks.** The four handbook reflectivities (steel 0.6 and so on) are the full value, so a 10 µm laser loses the
   same share as before. Should those values move to `armor.json` (`PhotonReflectivityPeak`) and `KnownArmor` stop overriding them?
3. **Component materials have no edge.** `particleMaterials.json` bands are authored as triangles (for example aluminum
   200/250/300). If an engine later reflects off components, should those bands be redone as edges?
4. **Range origin.** Range is taken from the firer's position at impact, as the brief asked. The beam actually left
   `LaunchPosition`; at light speed the two differ by less than a metre per second of flight. Switch to `LaunchPosition`, which
   is always known and would remove the lost-firer fallback?
5. **Old designs with Lens Diameter 5000.** A design saved with the old slider value re-evaluates to a 5 km lens if it is
   rebuilt from template properties. The attribute itself is safe, because old attributes default to 0.5 m. Clamp or migrate?
6. **Waist floor.** The waist assumes an f/1 optic, so it is sub-millimetre; in practice the engine's 1 cm `MinBeamRadiusM`
   floor applies at short range. Should the floor rise with aperture, or should a beam focused short of its target be modelled?
7. **Default wavelength 10 µm.** The default laser is now the weakest choice against bright armour. Is that intended, or
   should the default move to about 1 µm? Changing it also changes the template's energy formulas (`Conversion Efficency` uses λ).
8. Answers `damage-core-contract-notes.md` open question 2 ("Should `MaterialProfile` carry a reflectivity band?"): yes, an edge.
   That note was not edited.
