using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>
/// Map 3D phase 1 (docs/plans/map-3d.md): a body's colour on the map from its type, albedo, temperature, air and sea, and the
/// lit disc's day side facing its star.
/// </summary>
[TestFixture]
public class MapBodyLookTests
{
    static double Blueness((byte r, byte g, byte b) c) => c.b - (c.r + c.g) / 2.0;
    static double Redness((byte r, byte g, byte b) c) => c.r - (c.g + c.b) / 2.0;
    static double Luma((byte r, byte g, byte b) c) => 0.3 * c.r + 0.59 * c.g + 0.11 * c.b;

    [Test]
    public void ColourRule_FollowsTheBody()
    {
        var earth = BodyColour.For(BodyKind.Planet, "Terrestrial Planet", 0.306, 15, 71, 1);
        var mercury = BodyColour.For(BodyKind.Planet, "Terrestrial Planet", 0.12, 167, 0, 0);
        var mars = BodyColour.For(BodyKind.Planet, "Terrestrial Planet", 0.25, -63, 0, 0.006);
        var venus = BodyColour.For(BodyKind.Planet, "Terrestrial Planet", 0.75, 464, 0, 92);
        var jupiter = BodyColour.For(BodyKind.Planet, "Gas Giant", 0.5, -110, 0, 0);
        var neptune = BodyColour.For(BodyKind.Planet, "Ice Giant", 0.29, -200, 0, 0);

        Assert.That(Blueness(earth), Is.GreaterThan(Blueness(mercury)), "a sea blues a planet");
        Assert.That(Blueness(earth), Is.GreaterThan(0));
        Assert.That(Redness(mars), Is.GreaterThan(Redness(mercury)), "thin dry air over cold rock reddens it");
        Assert.That(Luma(venus), Is.GreaterThan(Luma(mercury)), "Venus's cloud tops are bright");
        Assert.That(Redness(jupiter), Is.GreaterThan(0), "a gas giant is warm-toned");
        Assert.That(Blueness(neptune), Is.GreaterThan(0), "an ice giant is blue");
    }

    [Test]
    public void ColourRule_HigherAlbedoIsBrighter()
    {
        var dark = BodyColour.For(BodyKind.Moon, "Moon", 0.12, -20, 0, 0);
        var bright = BodyColour.For(BodyKind.Moon, "Moon", 0.6, -20, 0, 0);
        Assert.That(Luma(bright), Is.GreaterThan(Luma(dark)));
    }

    [Test]
    public void ColourRule_FrozenSeaIsWhiteNotBlue()
    {
        var frozen = BodyColour.For(BodyKind.Planet, "Terrestrial Planet", 0.3, -60, 80, 1);
        var open = BodyColour.For(BodyKind.Planet, "Terrestrial Planet", 0.3, 15, 80, 1);
        Assert.That(Luma(frozen), Is.GreaterThan(Luma(open)));
        Assert.That(Blueness(frozen), Is.LessThan(Blueness(open)));
    }

    [TestCase(1, 0)]
    [TestCase(0, -1)]
    [TestCase(-0.6, 0.8)]
    public void LitDisc_DaySideFacesTheStar(double lx, double ly)
    {
        var verts = new SDL.Vertex[LitDisc.Segments + 1];
        LitDisc.Fill(verts, 100, 100, 40, lx, ly, (200, 200, 200));

        int brightest = 1;
        for (int i = 1; i < verts.Length; i++)
            if (verts[i].Color.R > verts[brightest].Color.R)
                brightest = i;
        double dx = (verts[brightest].Position.X - 100) / 40, dy = (verts[brightest].Position.Y - 100) / 40;
        Assert.That(dx * lx + dy * ly, Is.GreaterThan(0.98), "the brightest rim vertex faces the star");

        // Every rim vertex on the far side of the terminator is at the ambient level.
        for (int i = 1; i < verts.Length; i++)
        {
            double nx = (verts[i].Position.X - 100) / 40, ny = (verts[i].Position.Y - 100) / 40;
            if (nx * lx + ny * ly < -1e-6)
                Assert.That(verts[i].Color.R, Is.EqualTo(200 / 255f * LitDisc.Ambient).Within(1e-4));
        }
        // The terminator runs through rim vertices 1 and 1 + Segments / 2, square to the light.
        foreach (int i in new[] { 1, 1 + LitDisc.Segments / 2 })
        {
            double nx = (verts[i].Position.X - 100) / 40, ny = (verts[i].Position.Y - 100) / 40;
            Assert.That(nx * lx + ny * ly, Is.EqualTo(0).Within(1e-5));
        }
    }

    [Test]
    public void LitDisc_NoStarIsFullyLit()
    {
        var verts = new SDL.Vertex[LitDisc.Segments + 1];
        LitDisc.Fill(verts, 0, 0, 10, 0, 0, (255, 0, 0));
        foreach (var v in verts)
            Assert.That(v.Color.R, Is.EqualTo(1f));
    }
}
