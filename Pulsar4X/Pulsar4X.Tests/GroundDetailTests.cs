using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>
/// Close-up ground detail 1224: the procedural detail textures (<see cref="GroundDetail"/>), how they are laid on a body and fade
/// between tile sizes, which family a kind of ground takes, and the clouds' shift over the ground (<see cref="SpherePatch.CloudShift"/>).
/// </summary>
[TestFixture]
public class GroundDetailTests
{
    const int N = 256;

    [Test]
    public void ATexture_IsTheSameEveryTime_InRange_AndNeitherLightensNorDarkensTheGround([Values] GroundFamily family)
    {
        var values = GroundDetail.Values(family, N);
        Assert.That(values, Is.EqualTo(GroundDetail.Values(family, N)), "the same every time");
        Assert.That(values.All(v => v is >= -1 and <= 1), Is.True);
        Assert.That(values.Average(), Is.EqualTo(0).Within(0.08));
        double spread = Math.Sqrt(values.Average(v => v * v));
        Assert.That(spread, Is.InRange(0.15, 0.7), "it shows, and is not all black and white");

        var pixels = GroundDetail.Pixels(family, N);
        Assert.That(pixels, Has.Length.EqualTo(4 * N * N));
        for (int k = 0; k < values.Length; k++)
        {
            Assert.That(pixels[4 * k], Is.EqualTo(values[k] > 0 ? 255 : 0));
            Assert.That(pixels[4 * k + 3], Is.EqualTo(255 * GroundDetail.Strength(family) * Math.Abs(values[k])).Within(1));
        }
    }

    // Repeated side by side, the step across an edge is like the steps inside.
    [Test]
    public void ATexture_RepeatsWithoutASeam([Values] GroundFamily family)
    {
        var values = GroundDetail.Values(family, N);
        double Across(int i) => Enumerable.Range(0, N).Average(j => Math.Abs(values[j * N + (i + 1) % N] - values[j * N + i]));
        double Down(int j) => Enumerable.Range(0, N).Average(i => Math.Abs(values[(j + 1) % N * N + i] - values[j * N + i]));
        double across = Enumerable.Range(0, N - 1).Max(Across), down = Enumerable.Range(0, N - 1).Max(Down);
        Assert.That(Across(N - 1), Is.LessThanOrEqualTo(1.1 * across), "east edge to west edge");
        Assert.That(Down(N - 1), Is.LessThanOrEqualTo(1.1 * down), "south edge to north edge");
    }

    [Test]
    public void TheFamilies_LookDifferent()
    {
        var all = Enum.GetValues<GroundFamily>().Select(f => GroundDetail.Values(f, 64)).ToArray();
        for (int a = 0; a < all.Length; a++)
            for (int b = a + 1; b < all.Length; b++)
                Assert.That(all[a].Zip(all[b], (x, y) => Math.Abs(x - y)).Average(), Is.GreaterThan(0.1));
    }

    [TestCase(SurfaceKind.Ocean, 1, GroundFamily.Ocean)]
    [TestCase(SurfaceKind.Lowland, 1, GroundFamily.Land)]
    [TestCase(SurfaceKind.Rock, 1, GroundFamily.Land)]
    [TestCase(SurfaceKind.Sand, 1, GroundFamily.Land)]
    [TestCase(SurfaceKind.Ice, 1, GroundFamily.Land)]
    [TestCase(SurfaceKind.SeaIce, 1, GroundFamily.Land)]
    [TestCase(SurfaceKind.Rock, 0, GroundFamily.Rock)]
    [TestCase(SurfaceKind.Regolith, 0, GroundFamily.Rock)]
    [TestCase(SurfaceKind.Sand, 0.006, GroundFamily.Rock)]
    [TestCase(SurfaceKind.Cloud, 1, GroundFamily.Cloud)]
    public void TheFamily_FollowsTheGroundAndTheAir(SurfaceKind kind, double pressureAtm, GroundFamily family)
        => Assert.That(GroundDetail.FamilyOf(kind, pressureAtm), Is.EqualTo(family));

    [Test]
    public void TheDetail_FadesInWithTheZoom_AndAPlanetAtAShipsZoomKeepsItsLook()
    {
        Assert.That(GroundDetail.Weight(2500, MapLod.FineTextureWidth), Is.EqualTo(0));
        Assert.That(GroundDetail.Weight(3e4, MapLod.FineTextureWidth), Is.EqualTo(1));
        double last = 0;
        for (double r = 100; r < 1e8; r *= 1.01)
        {
            double w = GroundDetail.Weight(r, MapLod.FineTextureWidth);
            Assert.That(w, Is.InRange(last, Math.Min(1, last + 0.02)), $"smoothly in at {r}");
            last = w;
        }
    }

    // Each tile size's weight, by its size on the ground, as the zoom goes in: smooth, and once it has come in and gone it stays gone.
    [Test]
    public void TileSizes_HandOverSmoothly_AsTheZoomGoesIn()
    {
        var into = new (double Frequency, double Weight)[GroundDetail.OctaveCount];
        var last = new Dictionary<double, double>();
        var falling = new HashSet<double>();
        for (double r = 1e4; r < 1e8; r *= 1.002)
        {
            GroundDetail.Octaves(r, into);
            Assert.That(into.Sum(o => o.Weight), Is.EqualTo(GroundDetail.OctaveCount - 1).Within(1e-9), "always as much detail");
            Assert.That(r / into[0].Frequency, Is.InRange(GroundDetail.Size - 1e-6, 2 * GroundDetail.Size + 1e-6), "its texels 1 to 2 px");
            var now = new Dictionary<double, double>();
            foreach (var (f, w) in into)
            {
                Assert.That(w, Is.InRange(0, 1));
                Assert.That(Math.Log2(f), Is.EqualTo(Math.Round(Math.Log2(f))), "a power of two: it stays put on the ground");
                now[f] = w;
            }
            if (last.Count > 0)
                foreach (double f in now.Keys.Union(last.Keys))
                {
                    double before = last.GetValueOrDefault(f), after = now.GetValueOrDefault(f);
                    Assert.That(Math.Abs(after - before), Is.LessThan(0.01), $"no pop at {r}");
                    if (after < before - 1e-12)
                        falling.Add(f);
                    else if (after > before + 1e-12)
                        Assert.That(falling, Does.Not.Contain(f), $"in, then out, never back at {r}");
                }
            last = now;
        }
    }

    [Test]
    public void TheLayouts_BlendSmoothlyRoundTheBody_AndRunEastAndSouth()
    {
        var random = new Random(3);
        for (int k = 0; k < 2000; k++)
        {
            double lat = 180 * random.NextDouble() - 90, lon = 360 * random.NextDouble();
            var (x, y, z) = BodySurface.ToUnit(lat, lon);
            var w = GroundDetail.PlaneWeights(x, y, z);
            Assert.That(w.X + w.Y + w.Z, Is.EqualTo(1).Within(1e-5));
            Assert.That(Math.Min(w.X, Math.Min(w.Y, w.Z)), Is.GreaterThanOrEqualTo(0));
            var (x1, y1, z1) = BodySurface.ToUnit(lat, lon + 0.01);
            var w1 = GroundDetail.PlaneWeights(x1, y1, z1);
            Assert.That(Math.Abs(w1.X - w.X) + Math.Abs(w1.Y - w.Y) + Math.Abs(w1.Z - w.Z), Is.LessThan(0.01));
            // Off the poles' layout: u grows to the east and v to the south.
            var (x2, y2, z2) = BodySurface.ToUnit(Math.Max(-90, lat - 0.01), lon);
            for (int plane = 0; plane < 2; plane++)
            {
                if ((plane == 0 ? w.X : w.Y) < 0.05)
                    continue;
                Assert.That(GroundDetail.TileAt(plane, x1, y1, z1, 64).U, Is.GreaterThan(GroundDetail.TileAt(plane, x, y, z, 64).U));
                Assert.That(GroundDetail.TileAt(plane, x2, y2, z2, 64).V, Is.GreaterThan(GroundDetail.TileAt(plane, x, y, z, 64).V));
            }
        }
    }

    [Test]
    public void TheClouds_AreDrawnAboveTheGround_ShiftingAwayFromTheMiddle_AndNotAtTheLimb()
    {
        Assert.That(SpherePatch.CloudShift(1), Is.EqualTo(SpherePatch.CloudHeightRadii));
        Assert.That(SpherePatch.CloudShift(0), Is.EqualTo(0));
        double last = 0;
        for (double c = 0; c <= 1; c += 0.001)
        {
            double s = SpherePatch.CloudShift(c);
            Assert.That(s, Is.InRange(last, last + 1e-4));
            last = s;
        }
        Assert.That(SysBodyIcon.CloudShow(1e6), Is.EqualTo(1), "seen from above");
        Assert.That(SysBodyIcon.CloudShow(1e4), Is.EqualTo(0), "from down on a pad");
    }

    // Drawn on an offscreen renderer: nothing without a look, one family over all land or all water, two along a coast.
    [Test]
    public void ThePatch_LaysEachFamilyOnlyWhereItsGroundIs()
    {
        var surface = SDL.CreateSurface(16, 16, SDL.PixelFormat.ARGB8888);
        var renderer = SDL.CreateSoftwareRenderer(surface);
        Assume.That(renderer, Is.Not.EqualTo(IntPtr.Zero), "no software renderer: " + SDL.GetError());
        var texture = BodyDetailTiles.Create(renderer, GroundDetail.Pixels(GroundFamily.Land, 32), 32, "test");
        try
        {
            var patch = new SpherePatch();
            // Looking down the body's X axis, where one layout shows, at a zoom with three tile sizes out.
            var axes = new BodyAxes((0, 0, 1), (1, 0, 0), (0, 1, 0));
            const double radius = 1.3 * 512 * 1024;
            int Passes(in GroundLook look)
            {
                patch.Draw(renderer, IntPtr.Zero, 0, 640, 360, radius, 1280, 720, axes, (0, 0, 1), (255, 255, 255), look: look);
                return patch.LastDetailPasses;
            }
            Assert.That(Passes(default), Is.EqualTo(0), "as it was drawn before");
            Assert.That(Passes(new GroundLook(texture, texture, texture, 1, null, null)), Is.EqualTo(3), "dry ground");
            Assert.That(Passes(new GroundLook(texture, texture, texture, 1, (_, _, _) => 1, null)), Is.EqualTo(3), "open water");
            Assert.That(Passes(new GroundLook(texture, texture, texture, 1, (_, y, _) => y > 0 ? 1 : 0, null)), Is.EqualTo(6), "a coast");
        }
        finally
        {
            SdlTextureTracker.TrackDestroy(texture);
            SDL.DestroyRenderer(renderer);
            SDL.DestroySurface(surface);
        }
    }
}
