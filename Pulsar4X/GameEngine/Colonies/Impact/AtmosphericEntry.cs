using System;
using System.Collections.Generic;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;

namespace Pulsar4X.Colonies.Impact;

/// <summary>
/// The air a rock falls through: an isothermal exponential atmosphere, ρ(z) = ρ0 e^(-z/H), from the body's surface pressure,
/// temperature and gravity (ρ0 = P M / (R T), H = R T / (M g); verify). Its top is where it thins to <see cref="TopDensityKgM3"/>
/// (about 118 km on Earth).
/// </summary>
public sealed record EntryAir(double SurfaceDensityKgM3, double ScaleHeightM)
{
    /// <summary>The density taken as the top of the air, kg/m³ (Pulsar's choice: Earth's at about 118 km).</summary>
    public const double TopDensityKgM3 = 1e-6;
    /// <summary>Molar mass of the air, kg/mol: Earth's air (Pulsar's gas data has no molar masses; verify for other atmospheres).</summary>
    public const double MolarMassKgMol = 0.02897;
    public const double GasConstant = 8.314462618;

    public double TopM => SurfaceDensityKgM3 > TopDensityKgM3 ? ScaleHeightM * Math.Log(SurfaceDensityKgM3 / TopDensityKgM3) : 0;

    public double DensityAt(double altitudeM) => SurfaceDensityKgM3 * Math.Exp(-Math.Max(0, altitudeM) / ScaleHeightM);

    /// <summary>The air of a surface at <paramref name="pressurePa"/>, <paramref name="temperatureK"/> and <paramref name="gravityMs2"/>; null with no air.</summary>
    public static EntryAir? Of(double pressurePa, double temperatureK, double gravityMs2)
    {
        if (!(pressurePa > 0) || !(gravityMs2 > 0))
            return null;
        double t = temperatureK > 0 && double.IsFinite(temperatureK) ? temperatureK : ColonySceneBuilder.DefaultTemperatureK;
        var air = new EntryAir(pressurePa * MolarMassKgMol / (GasConstant * t), GasConstant * t / (MolarMassKgMol * gravityMs2));
        return air.SurfaceDensityKgM3 > TopDensityKgM3 ? air : null;
    }

    /// <summary>The air of <paramref name="body"/> (its <see cref="AtmosphereDB"/> and gravity); null with none.</summary>
    public static EntryAir? Of(Entity? body)
    {
        if (body == null || !body.TryGetDataBlob<AtmosphereDB>(out var atm) || !(atm.Pressure > 0))
            return null;
        double g = body.TryGetDataBlob<SystemBodyInfoDB>(out var info) && info.Gravity > 0 && double.IsFinite(info.Gravity) ? info.Gravity : ColonySceneBuilder.DefaultGravityMs2;
        return Of(atm.Pressure * ColonySceneBuilder.PaPerAtm, atm.SurfaceTemperature + 273.15, g);
    }
}

/// <summary>
/// The falling body as the air sees it: size, density, the strength the air's ram pressure must beat to break it, and the heat it
/// takes to ablate a kilogram of it. Both come from the material's PartMat (<see cref="FromPartMat"/>).
/// </summary>
public sealed record EntryRock(string Material, double DiameterM, double DensityKgM3, double StrengthPa, double AblationHeatJPerKg)
{
    /// <summary>
    /// Bulk strength falls with size (a big rock has more and longer cracks): the PartMat's tensile strength, measured on a sample of
    /// about <see cref="StrengthReferenceM"/>, times (that size / diameter)^<see cref="StrengthSizeExponent"/> (a Weibull-style law,
    /// 1/6 in mass; verify). Stony rock (10 MPa): 1 MPa at 10 m, 0.45 MPa at 50 m, 43 kPa at 5.5 km, in the range of observed fireball
    /// breakups (0.1 to a few MPa) and of Collins et al. 2005's 0.28 MPa for density 2865 (verify).
    /// </summary>
    public const double StrengthReferenceM = 0.1, StrengthSizeExponent = 0.5;
    /// <summary>Starting temperature of the rock's skin, K (cold, from space; Pulsar's choice).</summary>
    public const double ColdK = 300;

    /// <summary>Stony rock when the mod data has no PartMat for the material (the basemod "rock" numbers).</summary>
    public static EntryRock Stony(double diameterM, double densityKgM3)
        => new("rock", diameterM, densityKgM3, SizeStrength(10e6, diameterM), 790 * (2900 - ColdK) + 4e5 + 1.2e7);

    public static double SizeStrength(double labPa, double diameterM)
        => labPa * Math.Pow(Math.Min(1, StrengthReferenceM / Math.Max(diameterM, 1e-6)), StrengthSizeExponent);

    /// <summary>
    /// From the PartMat <paramref name="mat"/>: strength from its tensile strength (MPa in the data), else its yield strength, scaled to
    /// the size; ablation heat = heating from <see cref="ColdK"/> to its boiling point + heat of fusion + heat of vaporisation
    /// (the latent heats and heat capacity from the data; verify).
    /// </summary>
    public static EntryRock FromPartMat(string id, ParticleMaterialBlueprint mat, double diameterM, double densityKgM3)
    {
        double lab = mat.TensileStrength > 0 ? mat.TensileStrength * 1e6 : mat.YieldStrength;
        double boil = mat.BoilingPoint > 0 ? mat.BoilingPoint : mat.MeltingPoint > 0 ? mat.MeltingPoint : 2900;
        double q = Math.Max(0, mat.ThermalCapacity) * Math.Max(0, boil - ColdK) + Math.Max(0, mat.LatentHeatFusion) + Math.Max(0, mat.LatentHeatVaporisation);
        return new EntryRock(id, diameterM, densityKgM3 > 0 ? densityKgM3 : mat.Density, SizeStrength(lab > 0 ? lab : 10e6, diameterM), q > 1e5 ? q : 8e6);
    }

    /// <summary>The PartMat <paramref name="material"/> of <paramref name="data"/>, or <see cref="Stony"/> when there is none.</summary>
    public static EntryRock Of(ModDataStore? data, string? material, double diameterM, double densityKgM3)
        => data != null && !string.IsNullOrEmpty(material) && data.ParticleMaterials.TryGetValue(material, out var mat)
            ? FromPartMat(material, mat, diameterM, densityKgM3)
            : Stony(diameterM, densityKgM3);
}

/// <summary>The rock at one step of its fall: time from the end of the fall (≤ 0), distance along its path to where the fall ends.</summary>
/// <param name="DiameterM">The rock's, or once broken, the spreading swarm's.</param>
/// <param name="HeatFluxWm2">Heat into its front, ½ Λ ρ v³ (drives the drawn glow).</param>
public readonly record struct EntrySample(double TimeS, double PathM, double AltitudeM, double SpeedMs, double MassKg, double DiameterM, double RamPressurePa,
    double HeatFluxWm2, bool Broken);

/// <summary>
/// A rock's fall through the air (docs/plans/colony-impact.md §4.2), stepped along its straight path from the top of the air:
/// <list type="bullet">
/// <item>Drag: dv/dt = -C_D ρ A v² / (2 m) (C_D <see cref="DragCoefficient"/>, Collins et al. 2005; verify). Gravity is left out, as Collins
/// does: the speed given is the speed at the top of the air, the fall from there adds well under 1 %.</item>
/// <item>Ablation: dm/dt = -Λ ρ A v³ / (2 Q), Λ <see cref="HeatTransferCoefficient"/> (verify), Q the material's ablation heat.
/// While whole, the rock shrinks with its mass.</item>
/// <item>Breakup: once the ram pressure ρ v² passes the rock's strength. The pieces then spread sideways as a pancake,
/// d²L/dt² = C_D ρ v² / (ρ_rock L) (Chyba et al. 1993, Collins et al. 2005; verify), so drag and ablation grow with L².</item>
/// <item>Air burst: when the pancake is <see cref="PancakeFactor"/> times the rock's diameter before it reaches the ground
/// (Collins et al. 2005's f_p = 7; verify); its energy is then dumped in the air at that height.</item>
/// </list>
/// Deterministic, closed steps only. Large rocks barely notice the air (5.5 km at 17 km/s loses about 0.1 % of its speed); a 10 to
/// 50 m stony rock breaks up high and mostly bursts in the air.
/// </summary>
public sealed class AtmosphericEntry
{
    public const double DragCoefficient = 2;
    public const double HeatTransferCoefficient = 0.1;
    public const double PancakeFactor = 7;
    /// <summary>Steps per scale height of altitude.</summary>
    const int StepsPerScaleHeight = 120;

    public EntryAir Air { get; }
    public EntryRock Rock { get; }
    public double EntrySpeedMs { get; }
    public double AngleDeg { get; }
    public double EntryMassKg { get; }
    /// <summary>From the top of the air to the end of the fall, in step order (the first at the top, the last at the end).</summary>
    public IReadOnlyList<EntrySample> Samples { get; }
    /// <summary>Where the ram pressure first beat the rock's strength (NaN: it never did).</summary>
    public double BreakupAltitudeM { get; }
    public double BreakupSpeedMs { get; }
    public double BreakupMassKg { get; }
    /// <summary>True when the pancake reached <see cref="PancakeFactor"/> before the ground; then the fall ends at <see cref="EndAltitudeM"/>.</summary>
    public bool AirBurst { get; }
    public double EndAltitudeM { get; }
    public double EndSpeedMs { get; }
    public double EndMassKg { get; }
    public double EndDiameterM { get; }
    public double MaxHeatFluxWm2 { get; }

    public double EntryEnergyJ => 0.5 * EntryMassKg * EntrySpeedMs * EntrySpeedMs;
    public double EndEnergyJ => 0.5 * EndMassKg * EndSpeedMs * EndSpeedMs;
    public bool BrokeUp => !double.IsNaN(BreakupAltitudeM);
    /// <summary>When it broke up, seconds from the end of the fall (NaN: it never did).</summary>
    public double BreakupTimeS
    {
        get
        {
            foreach (var x in Samples)
                if (x.Broken)
                    return x.TimeS;
            return double.NaN;
        }
    }
    /// <summary>The kinetic energy at the breakup (NaN without one): what a burst dumps into the air.</summary>
    public double BreakupEnergyJ => BrokeUp ? 0.5 * BreakupMassKg * BreakupSpeedMs * BreakupSpeedMs : double.NaN;
    /// <summary>Seconds from the top of the air to the end of the fall.</summary>
    public double DurationS => Samples.Count > 0 ? -Samples[0].TimeS : 0;
    /// <summary>Path length from the top of the air to the end of the fall.</summary>
    public double PathM => Samples.Count > 0 ? Samples[0].PathM : 0;

    AtmosphericEntry(EntryAir air, EntryRock rock, double speedMs, double angleDeg)
    {
        Air = air;
        Rock = rock;
        EntrySpeedMs = speedMs;
        AngleDeg = Math.Clamp(angleDeg, 5, 90);
        double sin = Math.Sin(AngleDeg * Math.PI / 180);
        double d0 = rock.DiameterM, rho = rock.DensityKgM3;
        double m0 = Math.PI / 6 * d0 * d0 * d0 * rho;
        EntryMassKg = m0;
        double z = air.TopM, v = speedMs, m = m0, l = d0, dl = 0, t = 0;
        double dz = air.ScaleHeightM / StepsPerScaleHeight;
        bool broken = false;
        double breakZ = double.NaN, breakV = double.NaN, breakM = double.NaN;
        var raw = new List<(double T, double Z, double V, double M, double L, double Ram, double Q, bool Broken)>();
        double maxQ = 0;
        bool burst = false;
        while (true)
        {
            double rhoA = air.DensityAt(z);
            double ram = rhoA * v * v, q = 0.5 * HeatTransferCoefficient * rhoA * v * v * v;
            if (!broken && ram > rock.StrengthPa)
            {
                broken = true;
                breakZ = z;
                breakV = v;
                breakM = m;
            }
            maxQ = Math.Max(maxQ, q);
            raw.Add((t, z, v, m, l, ram, q, broken));
            if (z <= 0)
                break;
            if (broken && l >= PancakeFactor * d0)
            {
                burst = true;
                break;
            }
            double step = Math.Min(dz, z);
            double dt = step / Math.Max(v * sin, 1e-3);
            double area = Math.PI / 4 * l * l;
            double dv = -DragCoefficient * rhoA * area * v * v / (2 * m) * dt;
            double dm = HeatTransferCoefficient * rhoA * area * v * v * v / (2 * rock.AblationHeatJPerKg) * dt;
            m = Math.Max(m - dm, 1e-6 * m0);
            v = Math.Max(v + dv, 1);
            if (broken)
            {
                dl += DragCoefficient * rhoA * v * v / (rho * l) * dt;
                l += dl * dt;
            }
            else
                l = d0 * Math.Cbrt(m / m0);
            z -= step;
            t += dt;
        }
        var end = raw[^1];
        var samples = new EntrySample[raw.Count];
        for (int i = 0; i < raw.Count; i++)
        {
            var r = raw[i];
            samples[i] = new EntrySample(r.T - end.T, (r.Z - end.Z) / sin, r.Z, r.V, r.M, r.L, r.Ram, r.Q, r.Broken);
        }
        Samples = samples;
        BreakupAltitudeM = breakZ;
        BreakupSpeedMs = breakV;
        BreakupMassKg = breakM;
        AirBurst = burst;
        EndAltitudeM = end.Z;
        EndSpeedMs = end.V;
        EndMassKg = end.M;
        EndDiameterM = end.L;
        MaxHeatFluxWm2 = maxQ;
    }

    /// <summary>A rock of <paramref name="rock"/> entering <paramref name="air"/> at <paramref name="speedMs"/>, <paramref name="angleDeg"/> above the horizontal.</summary>
    public static AtmosphericEntry Run(EntryAir air, EntryRock rock, double speedMs, double angleDeg)
        => new(air, rock, speedMs, angleDeg);

    /// <summary>The rock at <paramref name="realS"/> from the end of the fall (≤ 0), interpolated; before the top of the air, the top's sample.</summary>
    public EntrySample At(double realS)
    {
        if (realS <= Samples[0].TimeS)
            return Samples[0];
        if (realS >= Samples[^1].TimeS)
            return Samples[^1];
        int lo = 0, hi = Samples.Count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (Samples[mid].TimeS <= realS)
                lo = mid;
            else
                hi = mid;
        }
        var a = Samples[lo];
        var b = Samples[hi];
        double u = (realS - a.TimeS) / Math.Max(b.TimeS - a.TimeS, 1e-12);
        double L(double x, double y) => x + u * (y - x);
        return new EntrySample(realS, L(a.PathM, b.PathM), L(a.AltitudeM, b.AltitudeM), L(a.SpeedMs, b.SpeedMs), L(a.MassKg, b.MassKg),
            L(a.DiameterM, b.DiameterM), L(a.RamPressurePa, b.RamPressurePa), L(a.HeatFluxWm2, b.HeatFluxWm2), u < 0.5 ? a.Broken : b.Broken);
    }

    /// <summary>
    /// How brightly the rock glows for drawing, 0..1: the heat flux on a log scale from 10⁵ W/m² (a faint glow, Earth's air at about
    /// 115 km at 17 km/s) to 10¹⁰ W/m² (cosmetic).
    /// </summary>
    public static double GlowOf(double heatFluxWm2) => heatFluxWm2 <= 1e5 ? 0 : Math.Clamp(Math.Log10(heatFluxWm2 / 1e5) / 5, 0, 1);
}
