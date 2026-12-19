using System;
using System.Collections.Generic;

namespace Pulsar4X.DoomAsteroid.PlanetImpact;

/// <summary>One material of the planet model: a linear (bulk modulus) equation of state plus a thermal term, and the energies
/// that melt and vaporise it. Energies are J/kg above the undisturbed planet.</summary>
public sealed record PlanetMaterial(string Name, string SandSimKey, double Rho0, double SoundMs, double Gamma, double MeltJkg, double VapourJkg,
    double CohesionPa, double Friction, uint Colour)
{
    public double BulkPa => Rho0 * SoundMs * SoundMs;
}

/// <summary>A spherical shell of one material, from the shell below it out to <see cref="OuterM"/>.</summary>
public sealed record PlanetLayer(int Species, double OuterM);

/// <summary>
/// The undisturbed planet for <see cref="PlanetImpactSim"/>: spherical layers of one material each, the mass inside a radius,
/// gravity, and the hydrostatic pressure. Layer densities are taken as uncompressed, so the reference state has every filled
/// block at its material's own density. See docs/plans/planet-impact-adaptive-blocks.md.
/// </summary>
public sealed class PlanetModel
{
    public const double G = 6.674e-11;

    // Species. Iron core, silicate mantle, basalt crust, sediment, ocean water, and the stony impactor.
    public const int Iron = 0, Mantle = 1, Crust = 2, Sediment = 3, Water = 4, Impactor = 5;
    public const int SpeciesCount = 6;

    public static readonly PlanetMaterial[] Materials =
    {
        new("iron", "iron", 11000, 9000, 1.5, 1.0e6, 7.0e6, 0, 0, 0xB0703A),
        new("mantle", "rock", 4500, 8000, 1.2, 1.5e6, 1.5e7, 5e7, 1.0, 0xC0502A),
        new("crust", "rock", 2900, 5500, 1.2, 1.5e6, 1.4e7, 5e7, 1.0, 0x7A6A5A),
        new("sediment", "regolith", 1800, 2000, 1.0, 1.2e6, 1.2e7, 1e6, 0.6, 0xC8B080),
        new("water", "water", 1025, 1500, 0.5, double.PositiveInfinity, 2.6e6, 0, 0, 0x2A5AB0),
        new("impactor", "rock", 2865, 5500, 1.2, 1.5e6, 1.4e7, 5e7, 1.0, 0xE0E040),
    };

    /// <summary>Earth, with the ocean, sediment and crust of <see cref="EarthImpactSlice"/>.</summary>
    public static PlanetModel Earth() => new(new[]
    {
        new PlanetLayer(Iron, 3_480_000),
        new PlanetLayer(Mantle, 6_341_000),
        new PlanetLayer(Crust, 6_341_000 + EarthImpactSlice.CrustRealM),
        new PlanetLayer(Sediment, 6_366_000 + EarthImpactSlice.SedimentRealM),
        new PlanetLayer(Water, 6_367_000 + EarthImpactSlice.OceanRealM),
    });

    public IReadOnlyList<PlanetLayer> Layers { get; }
    public double RadiusM { get; }
    public double MassKg { get; }
    public double Mu => G * MassKg;

    readonly double[] _pTable;
    readonly double _pStep;

    public PlanetModel(IReadOnlyList<PlanetLayer> layers)
    {
        Layers = layers;
        RadiusM = layers[^1].OuterM;
        MassKg = MassInside(RadiusM);
        // Hydrostatic pressure, integrated inward from the surface: dp/dr = -rho g.
        int n = 40000;
        _pStep = RadiusM / n;
        _pTable = new double[n + 1];
        for (int k = n - 1; k >= 0; k--)
        {
            double r = (k + 0.5) * _pStep;
            _pTable[k] = _pTable[k + 1] + DensityAt(r) * GravityAt(r) * _pStep;
        }
    }

    public double DensityAt(double r)
    {
        foreach (var layer in Layers)
            if (r <= layer.OuterM) return Materials[layer.Species].Rho0;
        return 0;
    }

    public double MassInside(double r)
    {
        double m = 0, inner = 0;
        foreach (var layer in Layers)
        {
            double outer = Math.Min(r, layer.OuterM);
            if (outer > inner) m += Materials[layer.Species].Rho0 * 4.0 / 3.0 * Math.PI * (outer * outer * outer - inner * inner * inner);
            inner = layer.OuterM;
            if (inner >= r) break;
        }
        return m;
    }

    /// <summary>Gravity's magnitude at radius r (toward the centre).</summary>
    public double GravityAt(double r) => r <= 0 ? 0 : G * MassInside(r) / (r * r);

    public double PressureAt(double r)
    {
        if (r >= RadiusM) return 0;
        double x = r / _pStep;
        int k = (int)x;
        if (k >= _pTable.Length - 1) return 0;
        double f = x - k;
        return _pTable[k] * (1 - f) + _pTable[k + 1] * f;
    }

    /// <summary>Mass of each species inside the ring r1..r2, z1..z2 (axis of symmetry along z, planet centred at the origin).</summary>
    public void RingMasses(double r1, double r2, double z1, double z2, Span<double> massKg)
    {
        massKg.Clear();
        double vInner = 0;
        foreach (var layer in Layers)
        {
            double vOuter = RingVolumeInSphere(r1, r2, z1, z2, layer.OuterM, 0);
            double v = vOuter - vInner;
            if (v > 0) massKg[layer.Species] += v * Materials[layer.Species].Rho0;
            vInner = vOuter;
        }
    }

    /// <summary>
    /// Exact volume of the ring r1..r2, z1..z2 (around the z axis) that lies inside the sphere of radius <paramref name="radius"/>
    /// centred on the axis at <paramref name="zCentre"/>.
    /// </summary>
    public static double RingVolumeInSphere(double r1, double r2, double z1, double z2, double radius, double zCentre)
    {
        double a = r1 * r1, b = r2 * r2, rr = radius * radius;
        double u1 = z1 - zCentre, u2 = z2 - zCentre;
        if (u1 >= radius || u2 <= -radius || a >= rr) return 0;
        u1 = Math.Max(u1, -radius);
        u2 = Math.Min(u2, radius);
        // Integrand clamp(R^2 - u^2, a, b) - a, piecewise between the points where R^2 - u^2 crosses a and b.
        Span<double> cuts = stackalloc double[6];
        int n = 0;
        cuts[n++] = u1;
        double ua = Math.Sqrt(rr - a);
        if (-ua > u1 && -ua < u2) cuts[n++] = -ua;
        if (ua > u1 && ua < u2) cuts[n++] = ua;
        if (rr > b)
        {
            double ub = Math.Sqrt(rr - b);
            if (-ub > u1 && -ub < u2) cuts[n++] = -ub;
            if (ub > u1 && ub < u2) cuts[n++] = ub;
        }
        cuts[n++] = u2;
        cuts.Slice(0, n).Sort();
        double sum = 0;
        for (int k = 0; k + 1 < n; k++)
        {
            double lo = cuts[k], hi = cuts[k + 1], du = hi - lo;
            if (du <= 0) continue;
            double mid = 0.5 * (lo + hi);
            double val = rr - mid * mid;
            if (val >= b) sum += (b - a) * du;
            else if (val > a) sum += du * (rr - (hi * hi + hi * lo + lo * lo) / 3.0 - a);
        }
        return Math.PI * sum;
    }
}
