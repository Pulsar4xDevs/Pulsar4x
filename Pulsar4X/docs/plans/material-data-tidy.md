# Material data tidy: Pulsar is the one source of material physics

Status: approved by Jon 2026-12-15; built on `material-tidy` 2026-12-15 (Pulsar, the DamageSim3D wrapper 0.3.0 and the SandSim
plugin 0.6.0, both in `lib/`). Not merged. See "As built" at the end.

## Rule

If a number describes a material, it lives in Pulsar: `GameData/basemod/TemplateFiles/particleMaterials.json` (PartMat), with a
`Source` note on every entry. Damage engines get it through `MaterialProfile` and nowhere else. An engine keeps only its own
tuning (colours, friction, Weibull modulus...), in a small file keyed by Pulsar material id. Stainless steel is the default
material wherever a fallback is needed, read from Pulsar's data, never hard-coded.

## Fields

New optional PartMat fields, carried as optional init-only `MaterialProfile` fields (null = not given; the engine derives). Contract
`Pulsar4X.Damage.Abstractions` 1.2.0 → 1.3.0. Blend rule = how `CompositeMaterialBuilder` mixes a zone (w = mass share, v = volume
share). A blend field is null when any part lacks it, except where the rule says otherwise.

| PartMat field | Profile field | Unit | DS3D | SandSim | Blend |
|---|---|---|---|---|---|
| `HardnessBrinell` | `HardnessBrinell` (existing) | HB | flow strength, class, brittleness | – | Σv (every part has one: absent → UTS/3.45 MPa) |
| `YoungsModulus` | `YoungsModulusPa` | Pa | bar sound speed | – | Σv |
| `FractureStrain` | `FractureStrain` | – | ductility | `failureStrain` | Σv |
| `CompressiveStrength` | `CompressiveStrengthPa` | Pa | – | `compressivePa` | Σv |
| `BoilingPoint` | `BoilingPointK` | K | vapour onset | `boilK` | lowest |
| `LatentHeatFusion` | `LatentHeatFusionJKg` | J/kg | melt complete | `latentFusion` | Σw |
| `LatentHeatVaporisation` | `LatentHeatVaporisationJKg` | J/kg | vapour onset | `latentVapour` | Σw |
| `SoundSpeed` | `SoundSpeedMs` | m/s | – | `soundSpeed` | Σv |
| `HugoniotC0`, `HugoniotS` | `HugoniotC0Ms`, `HugoniotS` | m/s, – | shock row | – | Σv |
| `Emissivity` | `Emissivity` | 0..1 | – | `emissivity` | Σv |
| `MolarMass` | `MolarMassKgMol` | kg/mol | – | `molarMass` (vapour) | 1/Σ(w/M) |
| `LiquidDensity` | `LiquidDensityKgM3` | kg/m³ | – | `liquidDensity` | 1/Σ(w/ρ) |
| `LiquidHeatCapacity` | `LiquidHeatCapacityJKgK` | J/(kg·K) | – | `cpLiquid` | Σw |
| `LiquidConductivity` | `LiquidConductivityWmK` | W/(m·K) | – | `liquidConductivity` | Σv |
| `LiquidSoundSpeed` | `LiquidSoundSpeedMs` | m/s | – | `liquidSoundSpeed` | Σv |
| `VapourHeatCapacity` | `VapourHeatCapacityJKgK` | J/(kg·K), cv | – | `cvGas` | Σw |
| `HeatOfCombustion` | `HeatOfCombustionJKg` | J/kg | fuel | reaction heat | Σw, a non-fuel counts 0; null if no part burns |
| `IgnitionTemperature` | `IgnitionTemperatureK` | K | fuel | reaction ignition | lowest of the fuels |
| `StoichO2PerKg` | `StoichO2PerKg` | kg O₂/kg | fuel | oxidiser per fuel | Σw of the fuels, less the oxidiser parts' mass, at least 0 |
| `Oxidiser` | `IsOxidiser` | bool | – | `oxidiser` | the dominant part's |

Existing fields get their real values where the data left them out (stainless steel, aluminium and Delrin had no `TensileStrength`
and fell back to 110 MPa or the yield).

## Scene and context

* `ShipScene.MaterialLibrary` (new, init-only): every PartMat profile, keyed by PartMat id. Engines take from it what a scene's
  blocks do not name: the stainless-steel fallback, bulkheads, the default round, gases and combustion products (SandSim's
  nitrogen blast gas, oxygen, water, CO₂, soot). PartMat gains `nitrogen` and `carbon-dioxide` for that.
* `MaterialKeys.DefaultMaterialId = "stainless-steel"`.

## Files, before and after

| | Before | After |
|---|---|---|
| Pulsar PartMat | 27 entries, 10 physics fields, no sources | 29 entries, + the fields above, `Source` on each |
| Pulsar `DamageMaterials` | hand table for 4 armours, generic component numbers | armour from its resource's PartMat (armour density and reflectivity edge kept), unknown → stainless; generic component = stainless at the design's density |
| Pulsar `damageResistance.json` | loaded, read by nothing | deleted with its blueprint and loader case |
| DS3D plugin | engine's built-in file + `Data/pulsar-materials.json` (ceramic `profileOverride` HB 1400, armour class) | `MaterialDatabase.Empty` + the ship table from profiles; no `Data/`; bulkheads and the default round are stainless from the library |
| SandSim plugin | the core's `materials.json` and `reactions.json`, Pulsar keys mapped onto 17 SandSim names, strength scaled | per scene: a material table and reactions built from the scene's profiles and the library, names = Pulsar keys, plus `Data/pulsar-sandsim.json` (colour, friction, restitution, laser absorptivity, Weibull modulus, soften start, packing, reaction rate and flame speed); the core's `sim.json` and `health.json` still used |

The SandSim core's solver needs no change: `MaterialTable.Parse` and `SimData`'s init properties take a caller table. Its scene
format did: see "As built". The DamageSim3D engine
change (no built-in table, `Empty` the only database, bulkhead and round defaults set by the caller) is the engine author's; the
plugin already passes everything, so it works before and after that lands.

## Migration

* Scene hashes include the new fields, so every saved engine blob is dropped once; ship health is kept. DS3D plugin 0.3.0 and SandSim
  plugin 0.6.0 also bump their versions.
* `steel` PartMat is used by no resource; it stays as data (mild steel) for mods and tests.

## Expected result shifts

* DS3D: stainless, aluminium and titanium plates and steel modules lose the hand-tuned built-in rows (RHA factor 0.90 / 0.33 / 0.65,
  original shock rows) and go through the formulas (about 0.86 / 0.33 / 0.76). Ceramic is classed ceramic from its PartMat HB 1400.
  Bulkheads and untagged rounds are stainless instead of structural steel. Plastic armour is Delrin (Pulsar's plastic resource)
  instead of the 1175 kg/m³ hand profile, so it is a little stronger.
* SandSim: each material is its own SandSim material with Pulsar's numbers; no nearest-density stand-ins and no strength scaling.
  Tungsten is no longer "steel", carbon fibre no longer "plastic". Delrin, RP-1, hydrogen, methane burn by their own reactions.
* Simple engine: only through the armour and component profiles above.

## As built

* SandSim's scene format (`SceneSpec`) took only its 17 fixed material names. The plugin's vendored harness has one small patch for
  upstream, `SceneSpec.CustomMaterials` (off by default): a scene may name any material of the loaded table. It is a separate commit
  in the plugin and noted in its `vendor/README.md`.
* SandSim refuses a scene with no `stainless-steel` (no library: a host before contract 1.3); Pulsar then uses the simple engine.
  Stainless steel answers to SandSim's "steel" and graphite to "carbon" when the scene has no such material (SandSim's harness
  builds a "steel" plate scene in its constructor; its char is "carbon"). Cryogens are placed 1 K below their boiling point (at it
  SandSim takes them for gas).
* A profile field left out keeps the engine's default. In SandSim a material with no boiling point and no latent heats boils at
  2000 K and takes up no heat, so a beam's damage to it stops growing with energy. Pulsar's hand-built profiles (colony regolith
  and rock, asteroid and contents profiles, `ContentsMaterials.Bulk` xenon and argon) still lack them: open item.
* The conformance test scene (`DamageEngineConformanceTestsBase`) carries a `MaterialLibrary` of stainless steel and nitrogen,
  copied into both plugins' `vendor/`.
* `update-sandsim.sh` checks the package for `Data/pulsar-sandsim.json` instead of `Data/materials.json`.
