using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>K6: the sensor designer's graph draws starlight as Planck's curve, and other emitters as triangles.</summary>
[TestFixture]
public class SensorStarCurveGraphTests
{
    [Test]
    public void DesignerGraph_DrawsStarlightAsPlancksCurve_AndOtherEmittersAsTriangles()
    {
        var star = SensorDesignPreview.Presets[0];
        var (signals, names) = SensorDesignPreview.TrianglesAt(star, 1e8);
        Assert.That(signals, Is.Not.Empty);
        for (int i = 0; i < signals.Count; i++)
        {
            bool starlit = names[i].Contains("rock") || names[i].Contains("hull (albedo");
            if (starlit)
                Assert.That(signals[i].StarCurve_K, Is.EqualTo(star.Waveform.Blackbody_K).Within(1e-9), names[i] + " reflects starlight");
            else
                Assert.That(signals[i].StarCurve_K, Is.EqualTo(0), names[i] + " stays a triangle");
        }
        Assert.That(names.Count(n => n.Contains("rock")), Is.EqualTo(1));
    }

    [Test]
    public void StarCurve_FollowsPlancksLaw_WithItsTailPastTheOldTriangle()
    {
        var sol = SensorTools.StarWaveform(Pulsar4X.DataStructures.SpectralType.G, 5772 - 273.15);
        var s = new SpectrumTriangle(sol.WavelengthMin_nm, sol.WavelengthAverage_nm, sol.WavelengthMax_nm, 1e-6) { StarCurve_K = sol.Blackbody_K };
        double peak = StarCurve.Peak_nm(s.StarCurve_K);
        double top = StarCurve.HeightAt(s, peak);
        Assert.That(StarCurve.HeightAt(s, peak * 0.6), Is.LessThan(top));
        Assert.That(StarCurve.HeightAt(s, peak * 2), Is.LessThan(top));
        // Planck's curve is highest at Wien's peak.
        for (double f = 0.3; f < 6; f += 0.1)
            Assert.That(StarCurve.HeightAt(s, peak * f), Is.LessThanOrEqualTo(top * (1 + 1e-9)));
        // The infrared tail reaches past the old triangle's end.
        // A faint companion signal, as the designer's other targets are, puts the floor well below the star curve.
        var faint = new SpectrumTriangle(3000, 5000, 9000, 1e-12);
        var layout = new SensorTriangleLayout(null, new[] { s, faint });
        double floor = System.Math.Pow(10, layout.MinLogFlux);
        var (from, to) = StarCurve.Extent_nm(s, floor);
        Assert.That(to, Is.GreaterThan(sol.WavelengthMax_nm));
        Assert.That(to, Is.GreaterThan(peak * 8), "the tail goes past the old eight-times-peak end");
        Assert.That(to, Is.LessThanOrEqualTo(peak * StarCurve.MaxExtentFactor * (1 + 1e-9)));
        Assert.That(from, Is.GreaterThanOrEqualTo(peak / StarCurve.MaxExtentFactor * (1 - 1e-9)));
        // Each end is where the curve meets the floor, unless it hit the cap.
        if (to < peak * StarCurve.MaxExtentFactor * (1 - 1e-6))
            Assert.That(StarCurve.HeightAt(s, to), Is.EqualTo(floor).Within(floor * 1e-6), "right end at the floor");
        if (from > peak / StarCurve.MaxExtentFactor * (1 + 1e-6))
            Assert.That(StarCurve.HeightAt(s, from), Is.EqualTo(floor).Within(floor * 1e-6), "left end at the floor");
        // The layout shows the whole drawn curve.
        Assert.That(layout.X(from), Is.GreaterThanOrEqualTo(0));
        Assert.That(layout.X(to), Is.LessThanOrEqualTo(1));
        TestContext.WriteLine($"peak {peak:G5} nm, drawn {from:G5} to {to:G5} nm, floor {floor:G4}, height at 8x {StarCurve.HeightAt(s, peak * 8):G4}");
        Assert.That(StarCurve.HeightAt(s, sol.WavelengthMax_nm * 1.5), Is.GreaterThan(0));
        // Same shape as the shared blackbody spectrum.
        Assert.That(StarCurve.HeightAt(s, 800) / top, Is.EqualTo(BlackbodySpectrum.PowerAt(sol.Blackbody_K, 800) / BlackbodySpectrum.PowerAt(sol.Blackbody_K, peak)).Within(1e-12));

        Assert.That(layout.SignalAt(new[] { s, faint }, layout.X(peak), layout.Y(top) * 0.5), Is.EqualTo(0), "pointing inside the curve finds it");
        Assert.That(layout.SignalAt(new[] { s, faint }, layout.X(peak), System.Math.Min(1, layout.Y(top) + 0.05)), Is.EqualTo(-1), "above the curve finds nothing");
    }
}
