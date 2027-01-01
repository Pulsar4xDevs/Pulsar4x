using System;
using NUnit.Framework;
using Pulsar4X.DataStructures;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>Sensors take a star's light, and the starlight bodies reflect, by Planck's curve, the one the solar panels use.</summary>
[TestFixture]
public class SensorBlackbodyTests
{
    /// <summary>Share of a blackbody's power between two wavelengths, by Simpson integration of Planck's law.</summary>
    static double Numeric(double kelvin, double from_nm, double to_nm)
    {
        const double c2 = 1.438776877e7;
        double B(double nm)
        {
            double x = c2 / (nm * kelvin);
            return Math.Pow(nm, -5) / (Math.Exp(x) - 1);
        }
        double Integrate(double a, double b, int n = 200000)
        {
            double h = (b - a) / n, s = B(a) + B(b);
            for (int i = 1; i < n; i++) s += B(a + i * h) * (i % 2 == 0 ? 2 : 4);
            return s * h / 3;
        }
        // Total: integral over x of x^3/(e^x-1) is pi^4/15, times (T/c2)^4.
        double total = Math.PI * Math.PI * Math.PI * Math.PI / 15 * Math.Pow(kelvin / c2, 4);
        return Integrate(from_nm, to_nm) / total;
    }

    [TestCase(2500)]
    [TestCase(5772)]
    [TestCase(9500)]
    public void PowerBetween_MatchesPlancksLaw(double kelvin)
    {
        foreach (var (a, b) in new[] { (100.0, 300.0), (345.0, 595.0), (379.0, 579.0), (7000.0, 14000.0), (1.0, 50.0), (20000.0, 1e6) })
            Assert.That(BlackbodySpectrum.PowerBetween(kelvin, a, b), Is.EqualTo(Numeric(kelvin, a, b)).Within(1e-6), $"{kelvin} K, {a}-{b} nm");
        Assert.That(BlackbodySpectrum.PowerBelow(kelvin, 1e9), Is.EqualTo(1).Within(1e-9));
    }

    [Test]
    public void Starlight_UsesPlancksCurve_AndOtherBlackbodiesKeepTheTriangle()
    {
        var sol = SensorTools.StarWaveform(SpectralType.G, 5772 - 273.15);
        Assert.That(sol.Starlight, Is.True);
        Assert.That(SensorTools.InBandShare(sol, 345, 595), Is.EqualTo(BlackbodySpectrum.PowerBetween(sol.Blackbody_K, 345, 595)).Within(1e-12));

        // The star's triangle ends at 1,079 nm; Planck's curve has an infrared tail past it.
        Assert.That(sol.WavelengthMax_nm, Is.LessThan(7000));
        Assert.That(SensorTools.InBandShare(sol, 7000, 14000), Is.GreaterThan(0));

        var brownDwarf = SensorTools.StarWaveform(SpectralType.L, 1800 - 273.15);
        Assert.That(brownDwarf.Starlight, Is.True, "a brown dwarf is a star too");

        var hull = SensorTools.BlackbodyWaveform(300);
        Assert.That(hull.Starlight, Is.False);
        double triangle = TriangleShare(hull, 7000, 14000);
        Assert.That(SensorTools.InBandShare(hull, 7000, 14000), Is.EqualTo(triangle).Within(1e-12), "hull heat keeps the triangle");
    }

    static double TriangleShare(EMWaveForm s, double lo, double hi)
    {
        double a = s.WavelengthMin_nm, b = s.WavelengthMax_nm, c = s.WavelengthAverage_nm;
        double Below(double x)
        {
            if (x <= a) return 0;
            if (x >= b) return 1;
            if (x <= c) return (x - a) * (x - a) / ((b - a) * (c - a));
            return 1 - (b - x) * (b - x) / ((b - a) * (b - c));
        }
        return Math.Max(0, Below(hi) - Below(lo));
    }
}
