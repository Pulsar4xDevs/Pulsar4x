# Mining tech: engine work for By-product Recovery and Crust Mining

Staged spec for Progex. The data side is in `techs.json` and `installations.json` on
`task/tweaker/mining-tech-staged-20261129`. Delete this file when both items are built.

Decisions (Jon): the mining output bonus stays baked into the design at design time, with no runtime multiplier.
`tech-mining-production` is already flat and read through `TechData` (branch `task/tweaker/mining-tech-20261129`).

| Tech | Id | Unlocked by | Levels | Cost to reach a level | Data |
|---|---|---|---|---|---|
| By-product Recovery | `tech-byproduct-recovery` | mining production level 2 | 5 | `(1 + [Level]) * 600` (600, 1,800, 3,600, 6,000, 9,000 RP cumulative) | `1 + [Level] * 0.2` (1.0 to 2.0, a multiplier on each by-product fraction) |
| Crust Mining | `tech-crust-mining` | mining production level 4 | 5 | `(1 + [Level]) * 1000` (1,000, 3,000, 6,000, 10,000, 15,000 RP cumulative) | `[Level] * 0.05` (0 to 0.25, added to crust / surface deposit accessibility) |

## 1. By-product Recovery (design time, needs a `MineRateDict` argument)

The by-product fractions live in `minerals.json` (`ByProducts`) and only `MineRates` reads them, so a design-time
bonus has to enter through `MineRateDict` / `MineRateFactor`. NCalc cannot scale only the by-product entries of the
returned dictionary, so there is no data-only route.

The json is already written to the new signature:

```
MineRateDict(PropertyValue('Mineral Type'), PropertyValue('MiningAmount'), TechData('tech-byproduct-recovery'))
MineRateFactor(PropertyValue('Mineral Type'), TechData('tech-byproduct-recovery'))
```

The current engine only checks `values.Length < 2` / `< 1`, so it ignores the extra argument: nothing breaks, and the
tech has no effect until this is built. `TechData` is 1.0 for a locked or level 0 tech, so level 0 equals today's rates.

### Signatures and semantics

`Pulsar4X/GameEngine/Industry/MineRates.cs`

```csharp
/// 0.5: no by-product fraction is raised above this. A fraction already above it is left as it is.
public const double MaxByProductFraction = 0.5;

/// base fraction f, multiplier m: m not finite or below 1 counts as 1 (never lowers a fraction);
/// result is f when f >= cap, else min(cap, f * m).
public static double EffectiveFraction(double fraction, double byProductMultiplier);

public static Dictionary<string, double> Dict(FactionDataStore? data, string? mineralId, double amount, double byProductMultiplier = 1); // line 21
public static double Factor(FactionDataStore? data, string? mineralId, double byProductMultiplier = 1);                                  // line 46
```

- `Dict`: primary stays `amount`. Each by-product is `amount * EffectiveFraction(kv.Value, byProductMultiplier)`.
  Round each by-product to 6 decimals (`Math.Round(x, 6)`): `MineResourcesAtbDB` casts to `long`, and `5625 * 1.2`
  style products can land on `6749.999999999999`, which truncates to 6749.
- `Factor`: `1 + sum(EffectiveFraction(f, m))` over the known, positive by-products (power draw follows the summed rate).
- Skip rules (unknown mineral, unknown by-product id, `kv.Value <= 0`, self by-product) are unchanged.

`Pulsar4X/GameEngine/Engine/Components/ChainedExpression.cs`

- `case "MineRateDict"` (line 569): keep the `values.Length < 2` check and its message; read
  `double mult = values.Length >= 3 ? Convert.ToDouble(values[2]) : 1;` and pass it to `MineRates.Dict`.
- `case "MineRateFactor"` (line 580): keep the `values.Length < 1` check; read
  `double mult = values.Length >= 2 ? Convert.ToDouble(values[1]) : 1;` and pass it to `MineRates.Factor`.

### Tests (`MineRateDictTests.cs`, plus the staged test already in `MiningTechCurveTests`)

- `Dict(nickel, 22500, 1)` equals today's output (nickel 22500, copper 5625, cobalt 5625).
- `Dict(nickel, 22500, 1.2)` gives copper and cobalt 6750; `2.0` gives 11250 (the 0.5 cap); `3.0` still 11250.
- A multiplier below 1, `0`, `NaN` and `Infinity` behave as 1. The primary never changes.
- A fraction already at or above 0.5 is left alone at any multiplier.
- `Factor(nickel, 2.0)` is 2.0; `Factor(nickel, 1)` is 1.5; unknown mineral is 1.
- Two-argument and one-argument calls give the same results as before.
- `MiningTechCurveTests.NickelMine_ByProducts_RiseWithByProductRecovery_UpToTheHalfCap` stops being ignored on its own
  once the third argument works. Do not edit it; if it fails after the change, the engine is off.

## 2. Crust Mining (accessibility of crust / surface deposits, read where accessibility is consumed)

Today's deposits are crust (surface) deposits. Crust Mining's bonus applies to those only; there is no
bonus that applies to all layers, and Mantle Mining and Seabed Mining are not in this change.

A design cannot carry an accessibility bonus: accessibility belongs to each deposit and the design does not know its
body, so any baked stand-in would be a flat output multiplier, which Jon ruled out. The bonus is therefore added where
accessibility is read. It is derived from the faction's tech level, so nothing new is saved and no output multiplier
is added; `ResourcesPerEconTick` and power stay as designed.

### Helper (`Pulsar4X/GameEngine/Industry/MiningHelper.cs`)

```csharp
public const string CrustMiningTechId = "tech-crust-mining";

/// The faction's Crust Mining accessibility bonus (crust / surface deposits): that tech's TechDataFormula() at its current level,
/// 0 when the faction has no such tech or it is still locked.
public static double AccessibilityBonus(FactionInfoDB? faction);

/// 0 stays 0 (a deposit with no access is never opened); otherwise min(1, accessibility + bonus).
public static double EffectiveAccessibility(MineralDeposit deposit, double bonus);
```

### Where it is read

1. `MiningHelper.CalculateActualMiningRates` (line 36): `baseRate * miningBonuses * EffectiveAccessibility(deposit, bonus)`,
   with `bonus = AccessibilityBonus(colonyEntity.GetFactionOwner.GetDataBlob<FactionInfoDB>())` read once per call.
2. `FactionSpawner.HasDeposit` (line ~652): `accessibility = EffectiveAccessibility(deposit, AccessibilityBonus(info))`
   so `EstimateKitOutputPerDay` / `KitScale` size NPC charters on what the sponsor's mines would actually dig.
   The company copies the sponsor's tech levels (`CopyLibraries`, line ~959), so it gets the same bonus.
3. Display: `GameProjector.cs` line 834 (`DepositAccess` rows) and line 1986 (`MineralMiningRow`) should show the effective
   accessibility for the viewer's own faction; `ColonyMiningDisplay.cs` line 55 follows the row. Leave the body's raw
   accessibility in `MineralsDBDisplay.cs` and `BlueprintsWindow.cs` (it is the deposit's property).
4. `ColonyPowerProcessor.MineWorking` (line 166) tests `Accessibility <= 0`; leave it as it is.
5. `MiningHelper.Deplete` keeps working on the raw accessibility (floor 0.1); the bonus is added on read, so a worked-out
   deposit reads 0.1 + bonus.

### Refresh

`MiningDB.ActualMiningRate` is cached and recomputed only by `MineResourcesProcessor.CalcMaxRate` (through
`ReCalcProcessor`), when instances change. A level-up must refresh it: in `ResearchProcessor.cs` after the
`if (tech.Level > currentLvl)` (line ~116), when `tech.UniqueID == MiningHelper.CrustMiningTechId`, call
`MineResourcesProcessor.CalcMaxRate(colony)` for every colony the faction owns that has a `MiningDB`.
Charters need no extra step: a new company's mines are installed after its techs are copied, so `CalcMaxRate` already
sees the level.

### Tests (`MiningHelperCrustMiningTests`)

- Bonus is 0 for a faction without the tech or at level 0; 0.05 x level otherwise (0.25 at level 5).
- Effective accessibility: 0.5 at level 2 gives 0.6; 0.9 at level 5 gives 1.0 (clamped); a deposit at 0 stays 0.
- `CalculateActualMiningRates` for a colony with an iron deposit at accessibility 0.5 and a 22,500 mine:
  11,250 at level 0, 13,500 at level 4 (0.7), and a research level-up refreshes `ActualMiningRate` without reinstalling a mine.
- `EstimateKitOutputPerDay` for a sponsor at level 3 uses the raised accessibility (charter scale drops accordingly).
- A faction without the tech is unchanged in every existing mining test.

### Balance note for Jon

The bonus is additive on accessibility, so poor deposits gain far more in proportion: at level 5 (+0.25) a 0.1 deposit is
0.35 (3.5x), a 0.5 deposit is 0.75 (1.5x), and a deposit at 0.8 or above is nearly capped. If that is too strong, cut
MaxLevel to 4 (+0.20) or the step to 0.04; both are one-line json changes.

## Other effects to know

- `FactionFactory.cs` line 282 raises every locked tech of a blueprint faction to level 1 before it bakes its designs.
  Once Progex lands, those factions start with By-product Recovery 1 (1.2x on by-products) and Crust Mining 1 (+0.05 on crust / surface deposits).
  That matches how they already hold every other tech at level 1, so leave it unless Jon wants otherwise.
- The tech-state parity tool needs `+tech-byproduct-recovery +tech-crust-mining` against the pre-branch dump.
