using System;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// What an impact's global outputs (<see cref="GlobalImpactOutputs"/>) mean for the people on the body: the game side of the global
/// effects. It reads only that record, never the rock.
/// <para>Today the famine death toll is applied once, at the impact (<see cref="DoomAsteroidStrike"/>), to the people the direct
/// effects left. The crop loss, cooling, recovery time and the industry and growth factors are worked out here but nothing in the
/// game uses them yet (docs/plans/colony-impact.md §7).</para>
/// </summary>
/// <param name="OpticalDepth">Of the dust and soot at the worst.</param>
/// <param name="CropYieldLoss">Share of the harvest lost in the first year: the sunlight loss.</param>
/// <param name="CoolingK">Fall of the mean surface temperature at the worst, kelvin.</param>
/// <param name="FamineDeathShare">Share of the people left after the direct effects who die of the famine and cold.</param>
/// <param name="RecoveryYears">Years until the sky has cleared (optical depth back under <see cref="ClearOpticalDepth"/>).</param>
/// <param name="IndustryFactor">Industry output while the sky is dark, 0..1.</param>
/// <param name="GrowthFactor">Population growth while the sky is dark, 0..1.</param>
public sealed record ImpactAftermath(double OpticalDepth, double CropYieldLoss, double CoolingK, double FamineDeathShare, double RecoveryYears,
    double IndustryFactor, double GrowthFactor)
{
    /// <summary>
    /// Lofted dust and soot at which about a quarter of the people die (<see cref="ThresholdShare"/>): the global-catastrophe threshold,
    /// about 3e5 Mt (Chapman and Morrison 1994; verify), times Pulsar's estimate of 1.1e6 kg per Mt.
    /// </summary>
    public const double ThresholdLoftedKg = 3.3e11, ThresholdShare = 0.25;

    /// <summary>
    /// Lofted dust and soot at which about 95 % die (<see cref="SevereShare"/>): about 1e7 Mt, worldwide fires from the ejecta's
    /// re-entry (Toon et al. 1997; verify), times Pulsar's estimate of 1.1e6 kg per Mt.
    /// </summary>
    public const double SevereLoftedKg = 1.1e13, SevereShare = 0.95;

    /// <summary>Sunlight extinction per kg of stratospheric dust and of soot, m²/kg (about 3 and 9 m²/g; from memory, verify).</summary>
    public const double DustExtinctionM2PerKg = 3000, SootExtinctionM2PerKg = 9000;

    /// <summary>Cooling under a fully dark sky, kelvin (an impact winter over land; from memory, verify).</summary>
    public const double DarkCoolingK = 20;

    /// <summary>Half-life of the dust and soot in the stratosphere, years (from memory, verify), and the optical depth that counts as clear.</summary>
    public const double HalfLifeYears = 0.5, ClearOpticalDepth = 0.05;

    /// <summary>Industry output under a fully dark sky (Pulsar's choice: workers fed first, half the output lost).</summary>
    public const double DarkIndustryFactor = 0.5;

    /// <summary>The aftermath of <paramref name="global"/> on a body of <paramref name="bodyRadiusM"/>.</summary>
    public static ImpactAftermath From(GlobalImpactOutputs global, double bodyRadiusM)
    {
        double tau;
        if (global.SunlightLossFraction is { } given)
            tau = -Math.Log(1 - Math.Clamp(given, 0, 1 - 1e-12));
        else
        {
            double area = 4 * Math.PI * bodyRadiusM * bodyRadiusM;
            tau = area > 0 ? (DustExtinctionM2PerKg * global.DustMassKg + SootExtinctionM2PerKg * global.SootMassKg) / area : 0;
        }
        double loss = global.SunlightLossFraction is { } l ? Math.Clamp(l, 0, 1) : 1 - Math.Exp(-tau);
        double cooling = global.CoolingK ?? DarkCoolingK * loss;
        double recovery = tau > ClearOpticalDepth ? HalfLifeYears * Math.Log2(tau / ClearOpticalDepth) : 0;
        return new ImpactAftermath(tau, loss, cooling, FamineShareOf(global.LoftedMassKg), recovery,
            1 - (1 - DarkIndustryFactor) * loss, 1 - loss);
    }

    /// <summary>
    /// Share of the people left after the direct effects that the famine and cold kill: a logistic curve in log lofted mass through
    /// (<see cref="ThresholdLoftedKg"/>, <see cref="ThresholdShare"/>) and (<see cref="SevereLoftedKg"/>, <see cref="SevereShare"/>).
    /// With Pulsar's estimate (lofted mass in proportion to energy) this is the old curve in log energy.
    /// </summary>
    public static double FamineShareOf(double loftedKg)
    {
        if (!(loftedKg > 0))
            return 0;
        static double Logit(double p) => Math.Log(p / (1 - p));
        double x1 = Math.Log10(ThresholdLoftedKg), x2 = Math.Log10(SevereLoftedKg);
        double w = (x2 - x1) / (Logit(SevereShare) - Logit(ThresholdShare));
        double x50 = x1 - w * Logit(ThresholdShare);
        return 1 / (1 + Math.Exp(-(Math.Log10(loftedKg) - x50) / w));
    }
}
