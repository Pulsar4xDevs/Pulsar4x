using System;
using System.Collections.Concurrent;
using Pulsar4X.Blueprints;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Ships;

/// <summary>
/// The hottest air a design may brake in: <see cref="Of(ShipDesign,ModDataStore)"/>, the peak heat flux into its skin, W/m², that keeps
/// the skin at or below its material's service temperature (<see cref="ParticleMaterialBlueprint.ServiceTemperature"/>) all through a
/// pass. A pass under it does no harm at all; the game has no pass over it.
/// <para>
/// The armour is a hot structure standing off the parts inside, so it is the whole skin and only its own limit binds (Jon's choice,
/// 2026-12-27; the parts and supports behind it do not). The air finds the weaker of the two armours, the sides' and the top and
/// bottom's. A design without armour is flown as bare parts in a skin <see cref="BareSkinMm"/> thick of its support material (aluminium
/// unless the design says otherwise), and so is a side left bare.
/// </para>
/// <para>
/// The limit comes from 1D conduction through the skin's thickness: the air heats the face as half a sine wave over
/// <see cref="PulseS"/> (real passes last some minutes), the face radiates by its emissivity, the back loses nothing. The peak flux
/// whose hottest moment just reaches the service temperature is found by bisection. Computed from the PartMat data and never saved, so
/// a change of material data reaches old designs.
/// </para>
/// </summary>
public static class AerobrakeHeatLimit
{
    /// <summary>Length of the heating pulse, s.</summary>
    public const double PulseS = 300;
    /// <summary>Temperature of the skin before the pass, K.</summary>
    public const double StartK = 300;
    /// <summary>Emissivity of a material whose data gives none.</summary>
    public const double DefaultEmissivity = 0.5;
    /// <summary>Thickness of the skin a design without armour is given, mm.</summary>
    public const double BareSkinMm = 2;

    const double StefanBoltzmann = 5.670374419e-8;
    const int Cells = 80;
    const double StepS = 1;

    // By everything the answer depends on, so changed material data never meets an old answer.
    static readonly ConcurrentDictionary<(double, double, double, double, double, double), double> Cache = new();

    /// <summary>The design's peak heat flux limit, W/m²; 0 when its skin has no PartMat.</summary>
    public static double Of(ShipDesign design, ModDataStore data)
    {
        if (design.IsUnarmoured)
            return OfBareSkin(design, data);
        double Face(float mm) => mm > 0 ? Of(design.Armor.type, mm, data) : OfBareSkin(design, data);
        return Math.Min(Face(design.Armor.thickness), Face(design.ArmorTopBottomMm));
    }

    static double OfBareSkin(ShipDesign design, ModDataStore data)
    {
        if (design.SupportMaterialId == null || !data.Armor.TryGetValue(design.SupportMaterialId, out var support))
            data.Armor.TryGetValue(ShipSupports.DefaultMaterialId, out support);
        return support == null ? 0 : Of(support, BareSkinMm, data);
    }

    /// <summary>The peak heat flux limit of a skin of <paramref name="armor"/>, <paramref name="thicknessMm"/> thick, W/m².</summary>
    public static double Of(ArmorBlueprint armor, double thicknessMm, ModDataStore data)
        => MaterialTable.PartMatOf(data, armor) is { } partMat ? Of(partMat, thicknessMm) : 0;

    /// <summary>The peak heat flux limit of a skin of the PartMat <paramref name="mat"/>, <paramref name="thicknessMm"/> thick, W/m².</summary>
    public static double Of(ParticleMaterialBlueprint mat, double thicknessMm)
    {
        double limitK = mat.ServiceTemperatureOrDefault();
        if (!(thicknessMm > 0) || !(limitK > StartK) || !(mat.Density > 0) || !(mat.ThermalCapacity > 0) || !(mat.ThermalConductivity > 0))
            return 0;
        double emissivity = mat.Emissivity > 0 ? mat.Emissivity : DefaultEmissivity;
        return Cache.GetOrAdd((mat.Density, mat.ThermalCapacity, mat.ThermalConductivity, emissivity, limitK, thicknessMm),
            k => Solve(k.Item1 * k.Item2, k.Item3, k.Item4, k.Item5, k.Item6 / 1000));
    }

    static double Solve(double heatPerM3K, double conductivity, double emissivity, double limitK, double thicknessM)
    {
        double low = 0, high = 1000;
        while (PeakK(high, heatPerM3K, conductivity, emissivity, thicknessM) <= limitK)
        {
            low = high;
            high *= 2;
        }
        while (high - low > 1e-4 * high)
        {
            double mid = (low + high) / 2;
            if (PeakK(mid, heatPerM3K, conductivity, emissivity, thicknessM) <= limitK)
                low = mid;
            else
                high = mid;
        }
        return low;
    }

    /// <summary>
    /// The hottest the skin gets, K, when the heating peaks at <paramref name="peakFlux"/> W/m². The face is always the hottest place,
    /// so its peak is the skin's. Implicit steps (stable for any material), the radiation linearised about the step's start.
    /// </summary>
    static double PeakK(double peakFlux, double heatPerM3K, double conductivity, double emissivity, double thicknessM)
    {
        // Behind this depth the pulse is not felt: an insulator's cells go where its temperature changes.
        double depth = Math.Min(thicknessM, 8 * Math.Sqrt(conductivity / heatPerM3K * PulseS));
        double dx = depth / Cells;
        double link = conductivity / dx;
        double store = heatPerM3K * dx / StepS;
        var t = new double[Cells + 1];
        Array.Fill(t, StartK);
        var c = new double[Cells + 1];
        double peak = StartK;
        for (double time = StepS; time <= PulseS; time += StepS)
        {
            double heating = peakFlux * Math.Sin(Math.PI * time / PulseS);
            double face = t[0];
            double loss = emissivity * StefanBoltzmann * face * face * face;
            // The first and last nodes are half cells. Thomas algorithm, down then back up.
            double b = store / 2 + link + 4 * loss;
            c[0] = -link / b;
            t[0] = (store / 2 * face + heating + 3 * loss * face) / b;
            for (int i = 1; i <= Cells; i++)
            {
                double mass = i == Cells ? store / 2 : store;
                double diagonal = mass + (i == Cells ? link : 2 * link) + link * c[i - 1];
                c[i] = -link / diagonal;
                t[i] = (mass * t[i] + link * t[i - 1]) / diagonal;
            }
            for (int i = Cells - 1; i >= 0; i--)
                t[i] -= c[i] * t[i + 1];
            peak = Math.Max(peak, t[0]);
            // Past its peak: the heating only falls from here.
            if (t[0] < face && time > PulseS / 2)
                break;
        }
        return peak;
    }
}
