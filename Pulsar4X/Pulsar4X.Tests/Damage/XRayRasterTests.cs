using System;
using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// The 3D views' CPU painter (<see cref="XRayRaster"/>): it paints the X-ray renderer's frame into its own picture. No renderer is
/// needed to paint; the picture is read back pixel by pixel.
/// </summary>
[TestFixture]
public class XRayRasterTests
{
    /// <summary>A 10 × 4 × 4 m box hull (outward normals), with a 2 m module box in the middle when <paramref name="withModule"/>.</summary>
    static DamageReplay BoxShip(bool withModule)
    {
        var v = new List<Vec3d>();
        for (int k = 0; k < 8; k++)
            v.Add(new Vec3d((k & 1) == 0 ? -5 : 5, (k & 2) == 0 ? -2 : 2, (k & 4) == 0 ? -2 : 2));
        var plates = new List<ReplayPlate3D>();
        void quad(int a, int b, int c, int d, Vec3d n)
        {
            plates.Add(new ReplayPlate3D(a, b, c, n, "hull", "Broadside", false, 0, "steel", 10, 10, null, 0));
            plates.Add(new ReplayPlate3D(a, c, d, n, "hull", "Broadside", false, 0, "steel", 10, 10, null, 0));
        }
        quad(0, 2, 6, 4, new Vec3d(-1, 0, 0));
        quad(1, 5, 7, 3, new Vec3d(1, 0, 0));
        quad(0, 4, 5, 1, new Vec3d(0, -1, 0));
        quad(2, 3, 7, 6, new Vec3d(0, 1, 0));
        quad(0, 1, 3, 2, new Vec3d(0, 0, -1));
        quad(4, 6, 7, 5, new Vec3d(0, 0, 1));
        var modules = withModule
            ? new[] { new ReplayModule3D("s1", "Reactor", "Reactor", new Vec3d(-1, -1, -1), new Vec3d(1, 1, 1), 100) }
            : Array.Empty<ReplayModule3D>();
        return DesignModel3D.ReplayOf(new ReplayModel3D(v, plates, modules, 10, 4, 4));
    }

    static XRayRaster Paint(DamageReplay replay, float hullAlpha)
    {
        var cam = new XRayCamera();
        cam.Frame(replay.Model!);
        cam.SetView(135, 25);
        var origin = new Vector2(10, 20);
        var size = new Vector2(320, 200);
        cam.Update(origin, size);
        var xray = new XRayRenderer();
        xray.Build(cam, replay, 0, new XRayOptions { HullColour = XRayHullColour.Plain, HullAlpha = hullAlpha, ShowHullWire = false, ShowCallouts = false });
        var raster = new XRayRaster();
        raster.Paint(xray, origin, size, XRayRenderer.Rgba(0.04f, 0.05f, 0.07f, 1));
        return raster;
    }

    static int PixelsThatDiffer(XRayRaster a, XRayRaster b)
    {
        int differ = 0;
        for (int y = 0; y < 200; y++)
            for (int x = 0; x < 320; x++)
                if (a.PixelAt(x, y) != b.PixelAt(x, y))
                    differ++;
        return differ;
    }

    /// <summary>
    /// Item 3 of designer-fixes: with the hull at opacity 1 (and Wire off) nothing inside it shows, neither its faces nor its outline,
    /// so the picture is the same pixel for pixel with or without a part inside. See-through, the part shows.
    /// </summary>
    [Test]
    public void AnOpaqueHull_HidesEverythingInsideIt()
    {
        using var empty = Paint(BoxShip(false), 1f);
        using var full = Paint(BoxShip(true), 1f);
        Assert.That(empty.PixelAt(160, 100), Is.Not.EqualTo(XRayRenderer.Rgba(0.04f, 0.05f, 0.07f, 1)), "the hull is painted mid-canvas");
        Assert.That(PixelsThatDiffer(empty, full), Is.Zero);

        using var clearEmpty = Paint(BoxShip(false), 0.18f);
        using var clearFull = Paint(BoxShip(true), 0.18f);
        Assert.That(PixelsThatDiffer(clearEmpty, clearFull), Is.GreaterThan(500), "a see-through hull shows the part inside");
    }
}
