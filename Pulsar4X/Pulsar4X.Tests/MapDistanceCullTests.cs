using System;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// The tilted map leaves out far things when zoomed in (MapDistanceCull): the keep radius grows with the window's height in
/// metres, never drops below the pinned object's neighbourhood (a planet's moons, its sphere of influence), and nothing is left
/// out seen from straight down. A label behind a nearer planet's disc is hidden with the planet.
/// </summary>
[TestFixture]
public class MapDistanceCullTests
{
    const double Au = UniversalConstants.Units.MetersPerAu;
    const double EarthR = 6371e3, EarthSoi = 9.25e8, LunaDistance = 3.844e8;
    const double JupiterSoi = 4.82e10, CallistoDistance = 1.883e9;
    const double Tilt = Camera.MaxTiltDegrees * Math.PI / 180;
    const double WindowPx = 720;

    /// <summary>The zoom (pixels per AU) at which a 720 pixel high window shows <paramref name="heightM"/> metres.</summary>
    static double ZoomShowing(double heightM) => WindowPx / (heightM / Au);

    static Camera Tilted(double zoom)
    {
        var camera = new Camera(() => new Vector2(1280, 720));
        camera.SetPinnedForTest(true);
        camera.RenderZoom = 1000;
        camera.SetZoomLevel((float)zoom);
        camera.SnapView();
        return camera;
    }

    // A ship in low Earth orbit with the camera on it: Earth's centre a few thousand km away, its sphere of influence round it.
    static double EarthOrbitKeep(double zoom)
        => MapDistanceCull.KeepRadius_m(zoom, WindowPx, MapDistanceCull.LocalRadius_m(0, EarthR + 200e3, EarthSoi));

    [Test]
    public void KeepRadius_ScalesWithZoom_AboveTheFloor()
    {
        // Zoomed out (a window 1e10 m high) the keep radius is 20 window heights, and halves as the zoom doubles.
        double wide = MapDistanceCull.KeepRadius_m(ZoomShowing(1e10), WindowPx, 0);
        Assert.That(wide, Is.EqualTo(MapDistanceCull.ViewHeightsKept * 1e10).Within(1e3));
        double closer = MapDistanceCull.KeepRadius_m(ZoomShowing(5e9), WindowPx, 0);
        Assert.That(closer, Is.EqualTo(wide / 2).Within(1e3));

        // Close in (a window 1 km high) it stops at the floor.
        Assert.That(MapDistanceCull.KeepRadius_m(ZoomShowing(1000), WindowPx, 0), Is.EqualTo(MapDistanceCull.MinKeepRadius_m));
    }

    [Test]
    public void OrbitingEarth_EarthAndLunaStay()
    {
        foreach (double zoom in new[] { ZoomShowing(1000), ZoomShowing(1e6), ZoomShowing(1e8) })
        {
            double keep = EarthOrbitKeep(zoom);
            Assert.That(MapDistanceCull.IsCulled(EarthR + 200e3, Tilt, keep), Is.False, "Earth");
            Assert.That(MapDistanceCull.IsCulled(LunaDistance + EarthR, Tilt, keep), Is.False, "Luna at its far side");
            Assert.That(MapDistanceCull.IsCulled(5e3, Tilt, keep), Is.False, "a ship nearby");
        }
    }

    [Test]
    public void OrbitingEarth_FarAsteroidsAndOuterPlanetsAreCulled()
    {
        double keep = EarthOrbitKeep(ZoomShowing(1000));
        Assert.That(MapDistanceCull.IsCulled(0.52 * Au, Tilt, keep), Is.True, "Mars at its closest");
        Assert.That(MapDistanceCull.IsCulled(1.2 * Au, Tilt, keep), Is.True, "a main-belt asteroid");
        Assert.That(MapDistanceCull.IsCulled(18.2 * Au, Tilt, keep), Is.True, "Uranus");
        Assert.That(MapDistanceCull.IsCulled(29.1 * Au, Tilt, keep), Is.True, "Neptune");
        // The Sun's distance too (the map keeps the star's disc, and leaves out its label).
        Assert.That(MapDistanceCull.IsCulled(1 * Au, Tilt, keep), Is.True);
    }

    [Test]
    public void PinnedOnJupiter_ItsOuterMoonsStay()
    {
        // Pinned on Jupiter itself (its parent is the Sun, which adds nothing): its own sphere of influence keeps Callisto.
        double keep = MapDistanceCull.KeepRadius_m(ZoomShowing(1e8), WindowPx, MapDistanceCull.LocalRadius_m(JupiterSoi, 0, 0));
        Assert.That(MapDistanceCull.IsCulled(CallistoDistance, Tilt, keep), Is.False);
        Assert.That(MapDistanceCull.IsCulled(4.2 * Au, Tilt, keep), Is.True, "Earth from Jupiter");
    }

    [Test]
    public void TopDown_NothingIsCulled()
    {
        double keep = EarthOrbitKeep(ZoomShowing(1000));
        Assert.That(MapDistanceCull.Active(0), Is.False);
        Assert.That(MapDistanceCull.IsCulled(29.1 * Au, 0, keep), Is.False, "Neptune seen from straight down");

        // A camera that is not in its 3D look stays top-down, so culling is off.
        var flat = Tilted(ZoomShowing(1000));
        flat.RenderZoom = 0;
        flat.SnapView();
        Assert.That(MapDistanceCull.Active(flat.TiltRad), Is.False);
        Assert.That(MapDistanceCull.Active(Tilted(ZoomShowing(1000)).TiltRad), Is.True);
    }

    [Test]
    public void HiddenBehindDisc_InsideAndBehindOnly()
    {
        Assert.That(MapDistanceCull.HiddenBehindDisc(105, 100, -10, 100, 100, 20, 0), Is.True, "inside, behind");
        Assert.That(MapDistanceCull.HiddenBehindDisc(105, 100, 10, 100, 100, 20, 0), Is.False, "inside, in front");
        Assert.That(MapDistanceCull.HiddenBehindDisc(130, 100, -10, 100, 100, 20, 0), Is.False, "outside the disc");
        Assert.That(MapDistanceCull.HiddenBehindDisc(100, 100, -10, 100, 100, 0, 0), Is.False, "no disc");
    }

    [Test]
    public void TiltedCamera_ALabelJustBeyondAPlanetIsHidden_OneInFrontIsNot()
    {
        // The camera on Earth, a window 100,000 km high: Earth's disc is about 90 px across.
        var camera = Tilted(ZoomShowing(1e8));
        var earth = new Vector3(0, 0, 0);
        double earthPx = camera.ViewDistanceAt(EarthR / Au, earth);
        var earthAt = camera.ViewCoordinateV2_m(earth);
        double earthDepth = camera.ViewDepth(earth);

        bool Hidden(Vector3 p)
        {
            var at = camera.ViewCoordinateV2_m(p);
            return MapDistanceCull.HiddenBehindDisc(at.X, at.Y, camera.ViewDepth(p), earthAt.X, earthAt.Y, earthPx, earthDepth);
        }

        // North is away from the viewer: just past Earth's limb that way it is behind the disc; south it is in front of it.
        Assert.That(Hidden(new Vector3(0, 1.5 * EarthR, 0)), Is.True);
        Assert.That(Hidden(new Vector3(0, -1.5 * EarthR, 0)), Is.False);
        Assert.That(Hidden(new Vector3(3 * EarthR, 0, 0)), Is.False, "beside the disc");
    }
}
