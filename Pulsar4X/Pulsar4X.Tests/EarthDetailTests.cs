using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests;

/// <summary>
/// Earth detail job (18 Dec 2026): an Earth-like body's close-up clouds (<see cref="CloudField"/>) and fine coastline
/// (<see cref="CoastField"/>) on the map, and the detail tiles built from them (<see cref="EarthDetail"/>).
/// </summary>
[TestFixture]
public class EarthDetailTests
{
    static readonly BodySurfaceParams EarthLike = new(4242, SurfaceStyle.Rocky, 6.371e6, 0.3, 15, 1, 70, 0.7, 0, 0.3);

    /// <summary>A mask 256 × 128 with one continent: land inside 40° of latitude 0, longitude 0 (a coast of about 28 pixels'
    /// radius), and a one-pixel island far out at sea.</summary>
    static (int w, int h, byte[] grey) Continent()
    {
        const int w = 256, h = 128;
        var grey = new byte[w * h];
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                double lat = 90 - (j + 0.5) * 180.0 / h, lon = -180 + (i + 0.5) * 360.0 / w;
                var (x, y, z) = BodySurface.ToUnit(lat, lon);
                grey[j * w + i] = (byte)(x > Math.Cos(40 * Math.PI / 180) ? 255 : 0);
            }
        grey[64 * w + 192] = 255; // the island: lat -0.7, lon 90.7
        return (w, h, grey);
    }

    [Test]
    public void Clouds_AreForEarthLikeBodiesOnly()
    {
        Assert.That(CloudField.Has(EarthLike), Is.True);
        Assert.That(CloudField.Has(EarthLike with { HydroExtentPercent = 0 }), Is.False, "a dry world");
        Assert.That(CloudField.Has(EarthLike with { PressureAtm = 0.006 }), Is.False, "Mars's thin air");
        Assert.That(CloudField.Has(EarthLike with { PressureAtm = 90 }), Is.False, "Venus is drawn as cloud tops already");
        Assert.That(CloudField.Has(EarthLike with { Style = SurfaceStyle.GasGiant }), Is.False);
        Assert.That(CloudField.Has(null), Is.False);
    }

    [Test]
    public void Clouds_AreTheSameForABody_AndDifferBetweenBodies()
    {
        var a = new CloudField(EarthLike.Seed);
        var again = new CloudField(EarthLike.Seed);
        var other = new CloudField(EarthLike.Seed + 1);
        int differ = 0;
        const int N = 500;
        for (int i = 0; i < N; i++)
        {
            var (x, y, z) = BodySurface.FibonacciPoint(i, N);
            Assert.That(again.At(x, y, z, 4), Is.EqualTo(a.At(x, y, z, 4)));
            if (Math.Abs(other.At(x, y, z, 4).cover - a.At(x, y, z, 4).cover) > 0.2)
                differ++;
        }
        Assert.That(differ, Is.GreaterThan(N / 5), "another body's clouds lie elsewhere");
        Assert.That(CloudField.For(EarthLike.Seed), Is.SameAs(CloudField.For(EarthLike.Seed)), "cached per body");
    }

    /// <summary>The cover stays in range at every detail level, covers a believable share of the sky, and the extra octaves
    /// sharpen the edges (fewer half-covered points) without moving the clouds at large scale.</summary>
    [Test]
    public void Clouds_StayInRange_AndSharpenCloserIn()
    {
        var clouds = new CloudField(EarthLike.Seed);
        const int N = 4000;
        double meanBase = 0, meanFine = 0;
        int softBase = 0, softFine = 0, agree = 0;
        for (int i = 0; i < N; i++)
        {
            var (x, y, z) = BodySurface.FibonacciPoint(i, N);
            var (c0, s0) = clouds.At(x, y, z, 0);
            var (c8, s8) = clouds.At(x, y, z, 8);
            foreach (var (c, s) in new[] { (c0, s0), (c8, s8) })
            {
                Assert.That(c, Is.InRange(0f, CloudField.MaxCover));
                Assert.That(s, Is.InRange(0.7f, 1f));
            }
            meanBase += c0;
            meanFine += c8;
            // Part way up a cloud's edge: under the cover of its thinnest part (0.55 of the most).
            if (c0 is > 0.02f and < 0.45f) softBase++;
            if (c8 is > 0.02f and < 0.45f) softFine++;
            if (c0 < 0.02f == c8 < 0.25f || c0 > 0.85f == c8 > 0.25f)
                agree++;
        }
        meanBase /= N;
        meanFine /= N;
        Assert.That(meanBase, Is.InRange(0.25, 0.65), "a believable share of cloud");
        Assert.That(Math.Abs(meanFine - meanBase), Is.LessThan(0.08), "the detail keeps the amount of cloud");
        Assert.That(softFine, Is.LessThan(softBase / 2), "sharper edges close up");
        Assert.That(agree, Is.GreaterThan(N * 9 / 10), "clear sky stays mostly clear and thick cloud mostly cloud");
    }

    [Test]
    public void EarthLikeTiles_StayNarrowEnoughForASharpCoast()
    {
        var wide = BodyDetailTiles.BoundsFor(30, 0, 28, EarthDetail.MaxHalfDeg);
        Assert.That(wide.LatMaxDeg - wide.LatMinDeg, Is.LessThanOrEqualTo(2 * EarthDetail.MaxHalfDeg));
        // A texel in longitude, as arc at the tile's middle, no more than twice one in latitude.
        double lonTexel = 2 * wide.HalfLonDeg / EarthDetail.TileSize * Math.Cos(30 * Math.PI / 180);
        Assert.That(lonTexel, Is.LessThan(2 * (wide.LatMaxDeg - wide.LatMinDeg) / EarthDetail.TileSize));
        Assert.That(BodyDetailTiles.BoundsFor(30, 0, 28), Is.Not.EqualTo(wide), "a rocky body's tile keeps the old cap");
    }

    [Test]
    public void Clouds_FadeInWithTheZoom_AsTheDetailTiles()
    {
        // The whole-sphere cloud layer and the tiles both show by SysBodyIcon.DetailTileWeight: none at a mid zoom.
        Assert.That(Pulsar4X.Client.SysBodyIcon.DetailTileWeight(350), Is.EqualTo(0), "Earth whole on screen: no clouds");
        double a = Pulsar4X.Client.SysBodyIcon.DetailTileWeight(600), b = Pulsar4X.Client.SysBodyIcon.DetailTileWeight(900);
        Assert.That(a, Is.GreaterThan(0).And.LessThan(b), "fading in");
        Assert.That(Pulsar4X.Client.SysBodyIcon.DetailTileWeight(1500), Is.EqualTo(1));
    }

    /// <summary>Cloud flicker in the tilted view: a new detail tile fades in over the old, and only then does the old fade
    /// out, so a tile on screen is never dropped at once (where only it lay, its sharp clouds would snap to the whole-sphere
    /// layer's softer, wider ones).</summary>
    [Test]
    public void TileHandOff_FadesTheOldTileOutAfterTheNewIsIn()
    {
        double fade = BodyDetailTiles.FadeSeconds;
        Assert.That(BodyDetailTiles.HandOff(0), Is.EqualTo((1f, 0f)), "the new tile comes in unseen over the old");
        Assert.That(BodyDetailTiles.HandOff(fade / 2), Is.EqualTo((1f, 0.5f)));
        Assert.That(BodyDetailTiles.HandOff(fade), Is.EqualTo((1f, 1f)), "the old stays in full until the new is in");
        Assert.That(BodyDetailTiles.HandOff(1.5 * fade), Is.EqualTo((0.5f, 1f)), "then it fades out");
        Assert.That(BodyDetailTiles.HandOff(2 * fade), Is.EqualTo((0f, 1f)), "and is dropped");
        Assert.That(BodyDetailTiles.HandOff(10 * fade), Is.EqualTo((0f, 1f)));

        // No step: a frame later neither share has moved more than the frame's part of a fade.
        const double frame = 1 / 60.0;
        for (double t = 0; t < 3 * fade; t += frame)
        {
            var (u0, o0) = BodyDetailTiles.HandOff(t);
            var (u1, o1) = BodyDetailTiles.HandOff(t + frame);
            Assert.That(Math.Abs(u1 - u0), Is.LessThanOrEqualTo(frame / fade + 1e-6), $"old tile at {t:0.000} s");
            Assert.That(Math.Abs(o1 - o0), Is.LessThanOrEqualTo(frame / fade + 1e-6), $"new tile at {t:0.000} s");
            Assert.That(u0 >= 1 || o0 >= 1, Is.True, "one of the two is always in full");
        }
    }

    /// <summary>Far from the mask's coast the fine coast is the mask's side at every detail level (no new islands out at sea,
    /// no lakes inland); near it, the detail moves the line both ways; a one-pixel island survives the smoothing.</summary>
    [Test]
    public void Coast_KeepsLandAndSeaAwayFromTheCoast_AndAddsDetailAlongIt()
    {
        var (w, h, grey) = Continent();
        var coast = new CoastField(w, h, grey, EarthLike.Seed);
        double pixelDeg = 360.0 / w;
        var rng = new Random(7);
        int nearChanged = 0, near = 0;
        for (int n = 0; n < 20000; n++)
        {
            double lat = rng.NextDouble() * 160 - 80, lon = rng.NextDouble() * 360 - 180;
            var (x, y, z) = BodySurface.ToUnit(lat, lon);
            double fromCentreDeg = Math.Acos(Math.Clamp(x, -1, 1)) * 180 / Math.PI;
            double fromCoastPx = Math.Abs(fromCentreDeg - 40) / pixelDeg;
            var (sx, sy, sz) = BodySurface.ToUnit(-0.7, 90.7);
            double fromIsland = Math.Acos(Math.Clamp(sx * x + sy * y + sz * z, -1, 1)) * 180 / Math.PI / pixelDeg;
            bool maskLand = fromCentreDeg < 40;
            if (fromCoastPx > 4 && fromIsland > 4)
            {
                foreach (int octaves in new[] { 0, 3, 8, 12 })
                    Assert.That(coast.IsLand(x, y, z, octaves), Is.EqualTo(maskLand), $"({lat:0.00}, {lon:0.00}) {fromCoastPx:0.0} px from the coast");
            }
            else if (fromCoastPx < 1.5)
            {
                near++;
                if (coast.IsLand(x, y, z, 8) != coast.IsLand(x, y, z, 0))
                    nearChanged++;
            }
        }
        Assert.That(nearChanged, Is.GreaterThan(near / 20), "the detail moves the coast");
        var (ix, iy, iz) = BodySurface.ToUnit(-0.7, 90.7);
        Assert.That(coast.IsLand(ix, iy, iz, 0), Is.True, "the one-pixel island stays");
    }

    [Test]
    public void Coast_IsTheSameForABody_AndDiffersBetweenBodies()
    {
        var (w, h, grey) = Continent();
        var a = new CoastField(w, h, grey, 1);
        var again = new CoastField(w, h, grey, 1);
        var other = new CoastField(w, h, grey, 2);
        int differ = 0;
        for (int k = 0; k < 2000; k++)
        {
            // Points round the coast, at 40° from the centre.
            double t = k * 2 * Math.PI / 2000;
            double c = Math.Cos(40 * Math.PI / 180), s = Math.Sin(40 * Math.PI / 180);
            double x = c, y = s * Math.Cos(t), z = s * Math.Sin(t);
            Assert.That(again.IsLand(x, y, z, 8), Is.EqualTo(a.IsLand(x, y, z, 8)));
            if (other.IsLand(x, y, z, 8) != a.IsLand(x, y, z, 8))
                differ++;
        }
        Assert.That(differ, Is.GreaterThan(100));
    }

    /// <summary>A premade picture's tile: land texels take the picture's land colours and sea texels its sea, right up to the
    /// fine coast.</summary>
    [Test]
    public void PhotoTile_ColoursEachSideFromItsOwnSideOfThePicture()
    {
        var (w, h, grey) = Continent();
        var coast = new CoastField(w, h, grey, EarthLike.Seed);
        var rgba = new byte[w * h * 4];
        for (int p = 0; p < w * h; p++)
        {
            bool isLandPixel = grey[p] >= 128;
            rgba[4 * p] = (byte)(isLandPixel ? 200 : 0);
            rgba[4 * p + 1] = (byte)(isLandPixel ? 100 : 0);
            rgba[4 * p + 2] = (byte)(isLandPixel ? 0 : 200);
            rgba[4 * p + 3] = 255;
        }
        var photo = new SurfacePhoto(w, h, rgba);
        // A tile across the coast at latitude 0, longitude 40.
        var b = BodyDetailTiles.BoundsFor(0, 40, 2);
        var pixels = EarthDetail.FillPhoto(photo, coast, b);
        int size = EarthDetail.TileSize, octaves = coast.Octaves(b, size), land = 0;
        for (int j = 0; j < size; j += 7)
            for (int i = 0; i < size; i += 7)
            {
                double lat = b.LatMaxDeg - (j + 0.5) * (b.LatMaxDeg - b.LatMinDeg) / size;
                double lon = b.CentreLonDeg - b.HalfLonDeg + (i + 0.5) * 2 * b.HalfLonDeg / size;
                var (x, y, z) = BodySurface.ToUnit(lat, lon);
                bool isLand = coast.IsLand(x, y, z, octaves);
                int o = 4 * (j * size + i);
                Assert.That((pixels[o], pixels[o + 1], pixels[o + 2]), Is.EqualTo(isLand ? ((byte)200, (byte)100, (byte)0) : ((byte)0, (byte)0, (byte)200)),
                    $"texel {i}, {j} at ({lat:0.000}, {lon:0.000})");
                if (isLand)
                    land++;
            }
        Assert.That(land, Is.GreaterThan(0), "the tile has land");
    }

    /// <summary>The clouds' own tile: see-through where the sky is clear, as covered as the field says elsewhere.</summary>
    [Test]
    public void CloudTile_IsTheFieldsCover()
    {
        var clouds = new CloudField(EarthLike.Seed);
        var b = BodyDetailTiles.BoundsFor(5, 40, 20);
        var pixels = EarthDetail.FillClouds(clouds, b);
        int size = EarthDetail.TileSize, extra = CloudField.ExtraOctaves(b, size), clear = 0, covered = 0;
        for (int j = 0; j < size; j += 31)
            for (int i = 0; i < size; i += 31)
            {
                var (x, y, z) = BodySurface.ToUnit(b.LatMaxDeg - (j + 0.5) * (b.LatMaxDeg - b.LatMinDeg) / size,
                    b.CentreLonDeg - b.HalfLonDeg + (i + 0.5) * 2 * b.HalfLonDeg / size);
                float cover = clouds.At(x, y, z, extra).cover;
                Assert.That(pixels[4 * (j * size + i) + 3], Is.EqualTo(cover * 255).Within(1));
                clear += cover <= 0 ? 1 : 0;
                covered += cover > 0.5f ? 1 : 0;
            }
        Assert.That(clear, Is.GreaterThan(0));
        Assert.That(covered, Is.GreaterThan(0));
    }

    /// <summary>The generated look's tile with a mask: sea where the fine coast says sea, land where it says land.</summary>
    [Test]
    public void GeneratedTile_FollowsTheFineCoast()
    {
        var (w, h, grey) = Continent();
        var coast = new CoastField(w, h, grey, EarthLike.Seed);
        var surface = new BodySurface(EarthLike, new SurfaceMask(w, h, grey));
        var b = BodyDetailTiles.BoundsFor(0, 40, 2);
        var pixels = EarthDetail.FillGenerated(surface, coast, b);
        var detailed = new BodySurface(EarthLike, coast.Detailed(coast.Octaves(b, EarthDetail.TileSize)));
        int size = EarthDetail.TileSize;
        for (int j = 3; j < size; j += 61)
            for (int i = 3; i < size; i += 61)
            {
                double lat = b.LatMaxDeg - (j + 0.5) * (b.LatMaxDeg - b.LatMinDeg) / size;
                double lon = b.CentreLonDeg - b.HalfLonDeg + (i + 0.5) * 2 * b.HalfLonDeg / size;
                var (x, y, z) = BodySurface.ToUnit(lat, lon);
                bool fineSea = detailed.SampleAt(x, y, z).Kind is SurfaceKind.Ocean;
                // Blue-dominant texels are sea (the hill shading only scales a texel's colour).
                int o = 4 * (j * size + i);
                Assert.That(pixels[o + 2] > pixels[o + 1] && pixels[o + 2] > pixels[o], Is.EqualTo(fineSea), $"texel {i}, {j}");
            }
    }
}
