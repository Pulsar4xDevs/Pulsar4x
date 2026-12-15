# Material data tidy: Pulsar is the one source of material physics

Status: approved by Jon 2026-12-15; built on `material-tidy` 2026-12-15 (Pulsar, contract 1.4.0, the DamageSim3D wrapper 0.4.0 on
engine 46a0bce and the SandSim plugin 0.7.0, both in `lib/`). Not merged. See "As built" at the end.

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
  2000 K and takes up no heat, so a beam's damage to it stops growing with energy. The hand-built profiles are gone (follow-up,
  Jon: yes), so every scene material now has phase data:
  * New PartMats, each with a `Source` note: `regolith`, `ice`, `alien-alloy` (fictional, said so in its Source), `xenon`,
    `argon`, `loose-goods` (notional bulk cargo), `magnesium`, and the oxides `lithium-oxide`, `titania`, `magnesia` (alumina is
    the `ceramic` PartMat).
  * Colony ground (`ColonySceneBuilder`): `regolith` and `rock`. Doom asteroid site (`AsteroidSceneBuilder.Build(data)`):
    `regolith`, `rock`, `iron`, `ice`, `alien-alloy` (the core was a titanium/tungsten composite key). Earth impact slice
    (`EarthImpactSlice.Build(data)`): ocean `water`, sediment `regolith`, crust `rock`. Both body scenes carry the
    `MaterialLibrary` themselves and are `LayoutVersion` 2 (their hash is layout-only, so the bump drops old blobs).
  * Contents: `ContentsMaterials.Bulk` maps `xenon-propellant` and `argon-propellant` to the `xenon` and `argon` PartMats, and loose
    cargo is `loose-goods` (key still `contents:<id>`); both take the cargo's mass per volume as density.
  * Not changed: the `regolith` mineral still links to the `rock` PartMat (so regolith cargo is rock, 2700 kg/m³).
* Contract 1.4.0 (`MaterialProfile`, init-only, in the structure hash only when set):
  * `CombustionProductKey`: what burning the material makes, a scene or library key; all 1 + O₂ kg per kg goes to it. From the
    new PartMat field `CombustionProduct`. Null: the engine's own hydrocarbon rule.
  * `SelfOxidisedFraction`: a blend holding a fuel and an oxidiser (methalox, hydrolox) is a self-oxidising mixture.
  * No field for armour reflectivity: the armour profile's `Reflectivity` (and edge) already is the armour's own (armor.json,
    its finish), documented on `MaterialProfile`.
* Metal fires: aluminium (to alumina, `ceramic`), titanium (`titania`), lithium (`lithium-oxide`) and magnesium (`magnesia`) have
  heat of combustion, O₂ per kg (from the oxides' heats of formation) and an ignition temperature (marked verify). A blend takes
  the product of the part that brings the most heat (w·H); a blend of aluminium and plastic where plastic brings more uses the
  hydrocarbon rule. Any component or composite with aluminium (or the other metals) is now a fuel, igniting at the lowest
  ignition temperature of its burning parts.
* Blend rule (`CompositeMaterialBuilder`), removed again by the split tanks below: a blend with a part that burns and an oxidiser part is not an oxidiser (it used to be
  the dominant part's, LOX for methalox); heat = Σw·H of the fuels; O₂ per kg = what it still needs from outside,
  max(0, Σw·O₂ − oxidiser mass); `SelfOxidisedFraction` = min(1, oxidiser mass / Σw·O₂). Methalox (1 : 3.333) is 0.836
  self-oxidised and needs 0.151 kg O₂ per kg from outside; hydrolox (2.7 : 1 by volume) 0.751 and 0.287. A blend of an oxidiser
  with parts that do not burn stays the dominant part's.
* SandSim 0.7.0: metals react with LOX to their oxide; an armour plate absorbs 1 − its profile's reflectivity (else its
  resource material's, else the tuning's; other materials keep the tuning's); a stored self-oxidising blend is painted as its
  parts side by side by volume, so its own LOX burns its fuel through the usual fuel-LOX reaction (gone in 0.8.0, below).
* DamageSim3D 0.4.0 (engine 46a0bce: no built-in materials): `MaterialDatabase.Empty.WithDefaultKeys(stainless-steel,
  stainless-steel)`; a scene without stainless steel is declined, as in SandSim. It cannot use `CombustionProductKey` or
  `SelfOxidisedFraction` (DamageSim3D burns only fuel-tank contents, as one species; structures do not burn): the engine fields
  that would be needed are listed in the material-tidy-2 report and in the wrapper's README.
* The conformance test scene (`DamageEngineConformanceTestsBase`) carries a `MaterialLibrary` of stainless steel and nitrogen,
  copied into both plugins' `vendor/`.
* `update-sandsim.sh` checks the package for `Data/pulsar-sandsim.json` instead of `Data/materials.json`.

### Split bipropellant tanks (follow-up, 2026-12-15)

The game keeps methalox, hydrolox and RP-1 as one resource each. Only the damage scene splits a tank of one into a fuel block
and an oxidiser block, so an engine sees a fuel tank and a LOX tank side by side.

* Data: `ProcessedMaterialBlueprint.Composition`, PartMat id → mass fraction, on the three bipropellants in basemod
  `materials.json`. Methalox `methane` 0.2308, `lox` 0.7692 (1 : 3.333 by mass, its description); hydrolox `lh2` 0.1436,
  `lox` 0.8564 (2.7 : 1 by volume with the PartMat liquid densities 70.85 and 1141, which is 1 : 5.96 by mass, the usual
  ~1 : 6); RP-1 `kerosene` 0.2696, `lox` 0.7304 (0.52 : 1 by volume with 810 and 1141, 1 : 2.71 by mass, inside the
  usual kerolox range of 1 : 2.3 to 1 : 2.8). These match the fractions in the old composite keys
  (`composite:lox=0.769|methane=0.231`, `composite:lh2=0.144|lox=0.856`). RP-1 no longer links to the plain `kerosene`
  PartMat (it used to, so its tanks were pure kerosene). The hard-coded `ContentsMaterials.Mixtures` is gone.
* Scene (`ShipSceneBuilder.StoredGoods`, used by ship and colony scenes): a bipropellant in a store is taken as its parts.
  Its fuel part goes with the store's other goods into the first contents block (blended by mass as before); its oxidiser
  part (a PartMat marked `Oxidiser`) into a second block. Each block's volume share is mass / its profile's density (the
  PartMats' liquid densities), and the two together keep the store's whole mass and fill the contents zone as the one block
  did. A store with no bipropellant is one block, unchanged. The split is contents, not structure: the scene hash does not
  change.
* Layout: in a ship, the two blocks lie one after the other along the component's length, fuel aft and oxidiser fore (as LOX
  sits forward in most rocket stages); in a colony, fuel below and oxidiser above. Methalox's methane takes 44.8 % of the
  tank's contents volume, hydrolox's hydrogen 73.0 %, RP-1's kerosene 34.2 %.
* Loss rule: damage results carry only slot health (contract: `ComponentDamage` per slot, health the mass-weighted mean of the
  slot's blocks). Both blocks are the tank's slot, so a hit on either damages the one tank, and a destroyed tank loses its
  share of the store as before (`ShrinkAfterHoldLost`). The limiting share rule: the combined resource lost = max(fuel lost /
  fuel fraction, oxidiser lost / oxidiser fraction), capped at what the tank holds (losing either part makes the matching share
  of the mix unusable). Built 15 Dec 2026 with contract 1.6.0's `DamageResult.ContentsLost`
  (`DamageResultApplier.TakeContentsLost`, ships only; SandSim 0.9.0 and DamageSim3D wrapper 0.6.0 report it; see
  [DamageSim3D full integration](damagesim3d-full-integration.md) §9.3).
* The self-oxidising blend rule is removed from `CompositeMaterialBuilder` (nothing blends fuel and oxidiser any more);
  Pulsar leaves contract 1.4.0's `SelfOxidisedFraction` null. The contract keeps the field (removing it would be a breaking
  change); its doc and `SceneBlock`'s say a bipropellant tank is two fuel blocks.
* SandSim 0.8.0: the two blocks are painted as themselves (each its own component, its own storage temperature); the tank's
  own LOX burns its fuel through the fuel-LOX reaction. The blend painting is removed.
* DamageSim3D 0.5.0: the engine has one hitbox and one contents material per module and one fuel species per ship, so the
  wrapper gives the tank slot one contents material `tank:<slot>`, its fuel and LOX together: the fuel's heat per kg of both
  and the O₂ it still needs from outside per kg of both (what the old blend sent). A hit cannot breach one part and not the
  other in DamageSim3D; that needs an engine change.

### Methalox mass per volume (follow-up, 2026-12-15)

Basemod `materials.json` gave methalox `VolumePerUnit` 0.000835561 m³ per kg unit, 1196.8 kg/m³: denser than LOX alone
(1141), so impossible for any methane-LOX mix. It is now the ideal mix of its own stated parts, by sum of volumes, with the
PartMat liquid densities (methane 422.6, LOX 1141) at 1 : 3.333 by mass:

* 1 kg = 0.23079 kg methane + 0.76921 kg LOX → 0.23079 / 422.6 + 0.76921 / 1141 = 0.00054612 + 0.00067416 = 0.00122027 m³,
  so 819.49 kg/m³, rounded to 819.5 (the `Composition` fractions 0.2308 / 0.7692 give 819.48, the same to 0.1).
* `VolumePerUnit` 0.001220256 (1 / 819.5). `MassPerUnit` stays 1; `Composition`, the description's 1 : 3.333 and the
  tank layout (methane aft, LOX fore) are unchanged.
* Damage scenes do not change (a tank's contents already filled its zone by mass, split by the PartMat densities). Cargo
  volume does: a tank of a given volume holds 68.5 % of the methalox mass it did (819.5 / 1196.8), so every stock design
  fuelled with methalox has less Δv. Starship I carries 819.5 t (was 1196.8 t), Δv 12.1 km/s (was 13.4); the warp-start
  miner, surveyor, geo-surveyor and tanker lose 1.3 to 1.4 km/s; the Expanse flashpoint ships 1.3 to 1.4 km/s.
  `EnergyPricing.ReferenceHauler.FuelMass_kg` (the miner's start fuel) is 1,639,000 kg (was 2,393,601).
* Saved games keep their own catalog (`StartingGameData`), so a game saved before this keeps 1196.8.
* Still open from the same check ([agent notes](../agent-notes.md)): RP-1 1058.5 against a mix of 1027.8, `ntp` 360 against
  `lh2` 70.85, `fissile-fuels` 18 800 against `uranium-oxide`.
