using System;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// A rock hitting a body, as an estimator of the global effects is given it (the same quantities as DamageSim3D's
/// <c>ImpactorSpec</c>, plus the body): mass, radius, speed at impact, angle from the horizontal (90: straight down), the body's
/// radius and surface gravity.
/// </summary>
public sealed record GlobalImpactInputs(double MassKg, double RadiusM, double SpeedMs, double AngleDeg, double BodyRadiusM, double GravityMs2)
{
    public double EnergyJ => 0.5 * MassKg * SpeedMs * SpeedMs;
}

/// <summary>
/// The physical global outputs of an impact: what it puts into the body's stratosphere and what that does to the sunlight. The
/// game side (<see cref="ImpactAftermath"/>) reads only this record, so the estimator that fills it can change (Pulsar's own
/// <see cref="PulsarGlobalImpactEstimate"/> now, DamageSim3D's later) without touching the game side.
/// </summary>
/// <param name="EnergyJ">The impact's kinetic energy.</param>
/// <param name="DustMassKg">Fine dust lofted into the stratosphere (the part that stays up for months).</param>
/// <param name="SootMassKg">Soot from the fires the impact starts, lofted into the stratosphere.</param>
/// <param name="SunlightLossFraction">Share of the sunlight that no longer reaches the ground at the worst, 0..1. Null: the game side
/// works it out from the dust and soot.</param>
/// <param name="CoolingK">Fall of the mean surface temperature at the worst, kelvin (positive is colder). Null: the game side works it
/// out from the sunlight loss.</param>
/// <param name="Source">Who filled it (for the log).</param>
public sealed record GlobalImpactOutputs(double EnergyJ, double DustMassKg, double SootMassKg, double? SunlightLossFraction = null, double? CoolingK = null,
    string Source = "")
{
    /// <summary>Dust and soot together.</summary>
    public double LoftedMassKg => DustMassKg + SootMassKg;
}

/// <summary>Fills <see cref="GlobalImpactOutputs"/> for an impact. Pulsar's own estimate is <see cref="PulsarGlobalImpactEstimate"/>.</summary>
public interface IGlobalImpactEffects
{
    GlobalImpactOutputs Estimate(GlobalImpactInputs impact);
}

/// <summary>
/// Pulsar's stand-in for the global outputs until DamageSim3D gives them: dust and soot in proportion to the impact's energy
/// (<see cref="DustKgPerMt"/>, <see cref="SootKgPerMt"/>), sunlight loss and cooling left to the game side. A crude estimate: both
/// constants are from memory and only set the scale (verify). With them, the game side's famine curve
/// (<see cref="ImpactAftermath.FamineShareOf"/>) is the old logistic curve in log energy: about a quarter dead at 3e5 Mt and 95 %
/// at 1e7 Mt.
/// </summary>
public sealed class PulsarGlobalImpactEstimate : IGlobalImpactEffects
{
    public const double JPerMt = 4.184e15;

    /// <summary>
    /// Sub-micron dust reaching the stratosphere per megaton, kg: about 1e11 to 1e12 kg for a 1e5 Mt impact, the threshold of a
    /// global catastrophe (from memory, after Toon et al. 1997; verify).
    /// </summary>
    public const double DustKgPerMt = 1e6;

    /// <summary>Soot from the fires lit by the fireball and the ejecta coming back down, per megaton, kg: a tenth of the dust (from memory; verify).</summary>
    public const double SootKgPerMt = 1e5;

    public const string SourceName = "Pulsar estimate";

    public GlobalImpactOutputs Estimate(GlobalImpactInputs impact)
    {
        double mt = Math.Max(0, impact.EnergyJ) / JPerMt;
        return new GlobalImpactOutputs(impact.EnergyJ, DustKgPerMt * mt, SootKgPerMt * mt, Source: SourceName);
    }
}
