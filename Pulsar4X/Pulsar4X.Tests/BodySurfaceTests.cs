using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// Map 3D phase 2 (docs/plans/map-3d.md §2.4): the body surface generator in Pulsar4X.Api/Surfaces. Deterministic for a seed,
/// sea share equal to the hydrosphere extent, no seam at longitude ±180°, ice where cold, no sea on a dry body; and the
/// projector's view of it.
/// </summary>
[TestFixture]
public class BodySurfaceTests
{
    static BodySurfaceParams Earthlike(int seed = 42, double hydro = 71, double tempC = 15)
        => new(seed, SurfaceStyle.Rocky, 6.371e6, 0.306, tempC, 1, hydro, 0.66, 0, 0.05);

    static double Share(BodySurface surface, Func<SurfaceSample, bool> pick, int n = 20000)
    {
        int count = 0;
        for (int i = 0; i < n; i++)
        {
            var (x, y, z) = BodySurface.FibonacciPoint(i, n);
            if (pick(surface.SampleAt(x, y, z)))
                count++;
        }
        return (double)count / n;
    }

    static bool IsSea(SurfaceSample s) => s.Kind is SurfaceKind.Ocean or SurfaceKind.SeaIce;

    [Test]
    public void SameSeed_SameTexture_OtherSeed_Differs()
    {
        var a = new byte[64 * 32 * 4];
        var b = new byte[64 * 32 * 4];
        var c = new byte[64 * 32 * 4];
        BodySurfaceTexture.Fill(new BodySurface(Earthlike(7)), 64, 32, a);
        BodySurfaceTexture.Fill(new BodySurface(Earthlike(7)), 64, 32, b);
        BodySurfaceTexture.Fill(new BodySurface(Earthlike(8)), 64, 32, c);
        Assert.That(b, Is.EqualTo(a));
        Assert.That(c, Is.Not.EqualTo(a));
    }

    [TestCase(30)]
    [TestCase(71)]
    [TestCase(95)]
    public void SeaShare_MatchesHydrosphereExtent(double hydro)
    {
        foreach (int seed in new[] { 1, 2, 3 })
        {
            double share = Share(new BodySurface(Earthlike(seed, hydro)), IsSea);
            Assert.That(share, Is.EqualTo(hydro / 100).Within(0.02), $"seed {seed}");
        }
    }

    [Test]
    public void NoSeamAtTheDateLine()
    {
        var surface = new BodySurface(Earthlike(5));
        for (double lat = -85; lat <= 85; lat += 5)
        {
            var east = surface.Sample(lat, 180);
            var west = surface.Sample(lat, -180);
            Assert.That(west.HeightM, Is.EqualTo(east.HeightM).Within(1e-6), $"lat {lat}");
            Assert.That(west.Kind, Is.EqualTo(east.Kind), $"lat {lat}");
            // Either side of the line, a hair apart, the height moves no more than it does a hair apart elsewhere on the parallel.
            double step = Math.Abs(surface.Sample(lat, 179.99).HeightM - surface.Sample(lat, -179.99).HeightM);
            double mean = 0;
            for (int k = 0; k < 72; k++)
                mean += Math.Abs(surface.Sample(lat, -175 + 5 * k + 0.01).HeightM - surface.Sample(lat, -175 + 5 * k - 0.01).HeightM) / 72;
            Assert.That(step, Is.LessThan(mean * 6 + 1), $"lat {lat}");
        }
    }

    [Test]
    public void IceWhereCold()
    {
        var temperate = new BodySurface(Earthlike(11));
        Assert.That(temperate.Sample(89, 0).Kind, Is.AnyOf(SurfaceKind.SeaIce, SurfaceKind.Ice), "a temperate world's pole is icy");
        double tropicIce = Share(temperate, s => s.Kind is SurfaceKind.SeaIce or SurfaceKind.Ice, 4000);
        Assert.That(tropicIce, Is.LessThan(0.25), "a temperate world is mostly ice-free");

        var frozen = new BodySurface(Earthlike(11, tempC: -40));
        double frozenSea = Share(frozen, s => s.Kind == SurfaceKind.SeaIce) / Share(frozen, IsSea);
        Assert.That(frozenSea, Is.GreaterThan(0.95), "a cold world's sea is frozen");
    }

    [Test]
    public void DryBody_HasNoSea()
    {
        var mars = new BodySurfaceParams(BodySurfaceSeeds.ByName("Mars"), SurfaceStyle.Rocky, 3.39e6, 0.25, -63, 0.006, 0, 0.33, 0.1, 0.3);
        var surface = new BodySurface(mars);
        Assert.That(Share(surface, IsSea), Is.EqualTo(0));
        Assert.That(Share(surface, s => s.WaterDepthM > 0), Is.EqualTo(0));
        Assert.That(Share(surface, s => s.RegolithDepthM > 0), Is.GreaterThan(0.5), "dry ground has regolith");
        var (r, g, b) = BodySurfaceTexture.MeanColour(surface);
        Assert.That(r, Is.GreaterThan((g + b) / 2), "iron-rich dry ground is reddish");
    }

    [Test]
    public void GasGiant_IsCloudBands()
    {
        var jupiter = new BodySurface(new BodySurfaceParams(BodySurfaceSeeds.ByName("Jupiter"), SurfaceStyle.GasGiant, 6.99e7, 0.5, -110, 0, 0, 0, 0, 0));
        Assert.That(Share(jupiter, s => s.Kind == SurfaceKind.Cloud, 1000), Is.EqualTo(1));
        Assert.That(Share(jupiter, s => s.HeightM != 0, 1000), Is.EqualTo(0));
    }

    [Test]
    public void Seeds_AreStable()
    {
        Assert.That(BodySurfaceSeeds.ByName("Mars"), Is.EqualTo(BodySurfaceSeeds.ByName("MARS")));
        Assert.That(BodySurfaceSeeds.ByName("Mars"), Is.Not.EqualTo(BodySurfaceSeeds.ByName("Earth")));
        Assert.That(BodySurfaceSeeds.ByGame(1, 100), Is.Not.EqualTo(BodySurfaceSeeds.ByGame(2, 100)));
        Assert.That(BodySurfaceSeeds.ByGame(1, 100), Is.EqualTo(BodySurfaceSeeds.ByGame(1, 100)));
    }

    [Test]
    public void Projector_SolBodiesAreSeededByName()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 99).Game;
        var system = game.Systems.First(s => s.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Any(b => (b.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth"));
        var earth = system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().First(b => (b.TryGetDataBlob<NameDB>(out var bNameDB) ? bNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth");
        var p = BodySurfaces.ParamsFor(earth);
        Assert.That(p.Seed, Is.EqualTo(BodySurfaceSeeds.ByName("Earth")));
        Assert.That(p.Style, Is.EqualTo(SurfaceStyle.Rocky));
        Assert.That(p.HydroExtentPercent, Is.GreaterThan(50));
        Assert.That(p.RadiusM, Is.EqualTo(6.378e6).Within(1e4));
    }
}
