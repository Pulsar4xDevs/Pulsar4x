using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.DataStructures;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>How the kinds of star look on the map and read on their card.</summary>
[TestFixture]
[NonParallelizable]
public class StarLookTests
{
    static StarView View(SpectralType type, double temperatureC) => new(type.ToString(), 3, type + "3", "V", temperatureC, 1, 1e9, 0.9, 1.4) { SpectralTypeIndex = (int)type };

    static readonly StarView Pulsar = View(SpectralType.NS, 1e6) with
        { SpectralClass = "PSR", TypeDescription = "Pulsar", IsPulsar = true, SpinPeriodS = 0.033, BeamHalfAngleDeg = 8, HasHabitableZone = false, HighEnergyLuminosity = 1000 };

    static readonly StarView Hole = View(SpectralType.BH, -273.15) with
        { SpectralClass = "BH", TypeDescription = "Black hole", IsBlackHole = true, HasHabitableZone = false, Luminosity = 0 };

    [Test]
    public void TheIndicesAreTheEnginesTypes()
    {
        var types = new[] { SpectralType.M, SpectralType.D, SpectralType.C, SpectralType.L, SpectralType.T, SpectralType.Y, SpectralType.W, SpectralType.NS, SpectralType.BH };
        Assert.That(new[] { StarLook.M, StarLook.WhiteDwarf, StarLook.Carbon, StarLook.BrownDwarfL, StarLook.BrownDwarfT, StarLook.BrownDwarfY, StarLook.WolfRayet, StarLook.NeutronStar, StarLook.BlackHole },
            Is.EqualTo(Array.ConvertAll(types, t => (int)t)));
    }

    [Test]
    public void Colours_AreBlueForHot_AndDeepRedForCarbonAndBrownDwarfs()
    {
        var blue = StarLook.Colour(30_000, 0);
        Assert.That(blue.b, Is.GreaterThan(blue.r), "a hot star is blue");
        var sun = StarLook.Colour(5778, 4);
        Assert.That(sun.r, Is.EqualTo(255));
        Assert.That(sun.g, Is.GreaterThan(220));
        var red = StarLook.Colour(3000, StarLook.M);
        Assert.That(StarLook.Colour(3000, StarLook.Carbon).g, Is.LessThan(red.g), "a carbon star is redder than an M star as hot");
        Assert.That(StarLook.Colour(1500, StarLook.BrownDwarfL).r, Is.LessThan(red.r), "a brown dwarf is dull");
        Assert.That(StarLook.Colour(0, StarLook.BrownDwarfY).r, Is.GreaterThan(80), "but can be seen");
    }

    [Test]
    public void APulsarsBeams_TurnAtARateTheEyeCanFollow()
    {
        Assert.That(StarLook.ShownPeriod_s(0.0015), Is.InRange(1.5, 2.5));
        Assert.That(StarLook.ShownPeriod_s(3), Is.InRange(5, 6));
        Assert.That(StarLook.ShownPeriod_s(0), Is.InRange(1.5, 6));
        double period = StarLook.ShownPeriod_s(0.5);
        Assert.That(StarLook.BeamAngle(0, 0.5), Is.Zero);
        Assert.That(StarLook.BeamAngle(period / 4, 0.5), Is.EqualTo(Math.PI / 2).Within(1e-9));
        Assert.That(StarLook.BeamLength(16), Is.GreaterThan(32));
    }

    [Test]
    public void ABlackHole_LightsThingsOnlyWhenItIsAlone()
    {
        var light = new MapLight();
        light.AddStar(1, new StaticPosition(new Vector3(-10, 0, 0)), shines: false);
        Assert.That(light.DirectionFrom(new Vector3(0, 0, 0)).x, Is.LessThan(0), "the only one there is");
        light.AddStar(2, new StaticPosition(new Vector3(1000, 0, 0)));
        Assert.That(light.DirectionFrom(new Vector3(0, 0, 0)).x, Is.GreaterThan(0), "the star, though it is farther");
        light.Remove(2);
        Assert.That(light.DirectionFrom(new Vector3(0, 0, 0)).x, Is.LessThan(0));
    }

    [Test]
    public void TheTextSaysWhatItIs()
    {
        Assert.That(StarText.Kind(View(SpectralType.G, 5500)), Is.EqualTo("G3 V"));
        Assert.That(StarText.Kind(Pulsar), Is.EqualTo("PSR, Pulsar"));
        Assert.That(StarText.HabitableZone(View(SpectralType.G, 5500)), Is.EqualTo("0.9 to 1.4 AU"));
        Assert.That(StarText.HabitableZone(Hole), Is.EqualTo("none"));
        Assert.That(StarText.Luminosity(0), Is.EqualTo("none"));
        Assert.That(StarText.Luminosity(1), Is.EqualTo("1"));
        Assert.That(StarText.Luminosity(0.00002), Is.EqualTo("2E-5"));
        Assert.That(StarText.Spin(0.033), Is.EqualTo("33 ms a turn"));
        Assert.That(StarText.Spin(1.34), Is.EqualTo("1.3 s a turn"));
    }

    // ---- off-screen drawing ----------------------------------------------------------------

    const int Size = 200;

    /// <summary>The brightness (the strongest channel) of each pixel with this star alone in the middle.</summary>
    static byte[,] Draw(StarView star, double radiusM)
    {
        var settings = new List<List<UserOrbitSettings>>();
        foreach (var _ in Enum.GetValues<UserOrbitSettings.OrbitBodyType>())
        {
            settings.Add(new List<UserOrbitSettings>());
            foreach (var __ in Enum.GetValues<UserOrbitSettings.OrbitTrajectoryType>())
                settings[^1].Add(new UserOrbitSettings());
        }
        UserOrbitSettings.ApplyMissingIconSizes(settings);
        var preview = new SmSystemPreview(5, "Test", "sys", Array.Empty<SmPreviewBody>(), Array.Empty<SmPreviewBody>(), Array.Empty<SmPreviewJumpPoint>())
        {
            Map = new[]
            {
                new SmMapEntity(1, BodyKind.Star, "Star", new PositionView(new Vec3(0, 0, 0), new Vec3(0, 0, 0), null), null,
                    new MassVolumeView(3e30, radiusM, 1), star, null),
            },
        };
        using var view = new SmPreviewMapView(preview, settings);
        view.Render(Size, Size);
        var pixels = new byte[Size, Size];
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            Assert.That(view.TryReadPixel(x, y, out byte r, out byte g, out byte b), Is.True);
            pixels[x, y] = Math.Max(r, Math.Max(g, b));
        }
        return pixels;
    }

    static int Lit(byte[,] pixels, double minRadius, double maxRadius)
    {
        int lit = 0;
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            double r = Math.Sqrt((x - Size / 2) * (x - Size / 2) + (y - Size / 2) * (y - Size / 2));
            if (r >= minRadius && r <= maxRadius && pixels[x, y] > 40)
                lit++;
        }
        return lit;
    }

    [Test]
    public void TheSmallestStars_StillHaveAnIcon()
    {
        Assert.That(Lit(Draw(View(SpectralType.D, 20_000), 7e6), 0, 20), Is.GreaterThan(20), "a white dwarf");
        Assert.That(Lit(Draw(View(SpectralType.NS, 1e6), 12_000), 0, 20), Is.GreaterThan(20), "a neutron star");
        Assert.That(Lit(Draw(View(SpectralType.Y, 100), 7e7), 0, 20), Is.GreaterThan(20), "a brown dwarf");
    }

    [Test]
    public void APulsar_HasBeamsBeyondItsIcon()
    {
        Assert.That(Lit(Draw(View(SpectralType.NS, 1e6), 12_000), 20, 45), Is.Zero, "a quiet neutron star has none");
        Assert.That(Lit(Draw(Pulsar, 12_000), 20, 45), Is.GreaterThan(40));
    }

    [Test]
    public void ABlackHole_IsADarkCoreInARing([Values] bool disk)
    {
        var pixels = Draw(Hole with { HasAccretionDisk = disk }, 30_000);
        Assert.That(Lit(pixels, 0, 5), Is.Zero, "the core is dark");
        Assert.That(pixels[Size / 2, Size / 2], Is.LessThan(10), "darker than the sky behind it");
        Assert.That(Lit(pixels, 6, 20), Is.GreaterThan(20), "the ring");
    }
}
