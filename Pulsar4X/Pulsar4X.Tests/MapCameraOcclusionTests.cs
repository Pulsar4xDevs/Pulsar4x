using System;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// The system map camera's eye: it stands a zoom-dependent distance toward the viewer from the camera's point, and a planet or
/// moon behind it (past its near plane where it would cover the camera's point) is not drawn over a zoomed-in ship. Spheres in
/// front of the eye keep the far-to-near order, and the map seen from straight down keeps every sphere.
/// </summary>
[TestFixture]
public class MapCameraOcclusionTests
{
    const double EarthR = 6371e3, MoonR = 1737e3, Altitude = 200e3;
    const double MetresPerAu = 1.496e11;

    /// <summary>The zoom (pixels per AU) at which a 720 pixel high window shows <paramref name="heightM"/> metres.</summary>
    static float ZoomShowing(double heightM) => (float)(720 / (heightM / MetresPerAu));

    /// <summary>A camera on a ship at the origin, its 3D look reached from 1000 px/AU, at <paramref name="zoom"/>, eased all the
    /// way (tilted <see cref="Camera.MaxTiltDegrees"/> unless <paramref name="renderZoom"/> is 0).</summary>
    static Camera OnShip(float zoom, double renderZoom = 1000)
    {
        var camera = new Camera(() => new Vector2(1280, 720));
        camera.SetPinnedForTest(true);
        camera.RenderZoom = renderZoom;
        camera.SetZoomLevel(zoom);
        camera.SnapView();
        return camera;
    }

    // A planet whose ship is in low orbit on its far side as seen on screen: the planet's centre is south of (below, and
    // nearer the viewer than) the ship, so its disc covers the ship's spot.
    static readonly Vector3 PlanetSouth = new(0, -(EarthR + Altitude), 0);
    static readonly Vector3 PlanetNorth = new(0, EarthR + Altitude, 0);
    static readonly Vector3 Ship = new(0, 0, 0);

    [Test]
    public void EyeDistance_ComesCloserZoomedIn()
    {
        double near = Camera.EyeDistance_m(1e11, 720), far = Camera.EyeDistance_m(1e5, 720);
        Assert.That(near, Is.LessThan(far));
        Assert.That(far / near, Is.EqualTo(1e6).Within(1e-3), "inversely proportional to the zoom");
        // The window's height in metres over 2·tan(30°).
        double heightM = 720 / 1e5 * MetresPerAu;
        Assert.That(far, Is.EqualTo(heightM / (2 * Math.Tan(Math.PI / 6))).Within(heightM * 1e-3));
        var camera = OnShip(1e9f);
        Assert.That(camera.EyeDistance_m(), Is.EqualTo(Camera.EyeDistance_m(1e9, 720)).Within(1e-6));
    }

    [Test]
    public void ViewDepth_IsAlongTheTiltedViewDirection()
    {
        var camera = OnShip(ZoomShowing(1000));
        double tilt = Camera.MaxTiltDegrees * Math.PI / 180;
        Assert.That(camera.TiltRad, Is.EqualTo(tilt).Within(1e-12));
        // South of the camera's point is nearer the viewer by sin(tilt) of the distance; north is farther; east is level.
        Assert.That(camera.ViewDepth(new Vector3(0, -1000, 0)), Is.EqualTo(1000 * Math.Sin(tilt)).Within(1e-9));
        Assert.That(camera.ViewDepth(new Vector3(0, 1000, 0)), Is.EqualTo(-1000 * Math.Sin(tilt)).Within(1e-9));
        Assert.That(camera.ViewDepth(new Vector3(1000, 0, 0)), Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void PlanetBehindTheCamera_IsCulledZoomedInOnAShip()
    {
        // A window 1 km high: the eye is under a kilometre from the ship, over the planet, looking away from it.
        var camera = OnShip(ZoomShowing(1000));
        Assert.That(camera.EyeDistance_m(), Is.LessThan(1000));
        Assert.That(camera.ViewDepth(PlanetSouth), Is.GreaterThan(camera.ViewDepth(Ship)), "the planet sorts nearer than the ship");
        Assert.That(camera.IsBehindCamera(PlanetSouth, EarthR), Is.True);
    }

    [Test]
    public void MoonBehindTheCamera_IsCulledZoomedInOnAShip_AtATurn()
    {
        // Turned a quarter, the side nearer the viewer is west: a moon west of the ship is behind the eye.
        var camera = OnShip(ZoomShowing(1000));
        camera.Orbit(Math.PI / 2 / Camera.OrbitRadiansPerPixel, 0);
        var moon = new Vector3(-(MoonR + 50e3), 0, 0);
        Assert.That(camera.ViewDepth(moon), Is.GreaterThan(0));
        Assert.That(camera.IsBehindCamera(moon, MoonR), Is.True);
        // The same moon east of the ship is behind the ship, in front of the eye.
        Assert.That(camera.IsBehindCamera(new Vector3(MoonR + 50e3, 0, 0), MoonR), Is.False);
    }

    [Test]
    public void SamePlanet_ZoomedOut_IsInFrontOfTheEye_AndHidesTheShip()
    {
        // A window 20,000 km high: the eye is past the planet, so it is drawn after the ship and covers it.
        var camera = OnShip(ZoomShowing(20_000e3));
        Assert.That(camera.TiltRad, Is.GreaterThan(0));
        Assert.That(camera.IsBehindCamera(PlanetSouth, EarthR), Is.False);
        Assert.That(camera.ViewDepth(PlanetSouth), Is.GreaterThan(camera.ViewDepth(Ship)), "drawn after the ship, over it");
    }

    [Test]
    public void PlanetBehindTheShip_IsKept_AndDrawnBeforeTheShip()
    {
        foreach (double heightM in new[] { 1000.0, 1e6, 20_000e3 })
        {
            var camera = OnShip(ZoomShowing(heightM));
            Assert.That(camera.IsBehindCamera(PlanetNorth, EarthR), Is.False, $"{heightM} m window");
            Assert.That(camera.ViewDepth(PlanetNorth), Is.LessThan(camera.ViewDepth(Ship)), $"{heightM} m window");
        }
    }

    [Test]
    public void BodyTheCameraIsOn_IsNeverCulled()
    {
        // Pinned to the planet itself: the camera's point is its centre.
        var camera = OnShip(ZoomShowing(1000));
        Assert.That(camera.IsBehindCamera(Ship, EarthR), Is.False);
    }

    [Test]
    public void Untilted_NothingIsBehindTheCamera()
    {
        // No 3D look: straight down at every zoom, and every sphere is kept and at depth 0.
        foreach (double heightM in new[] { 1000.0, 20_000e3 })
        {
            var camera = OnShip(ZoomShowing(heightM), renderZoom: 0);
            Assert.That(camera.TiltRad, Is.EqualTo(0));
            Assert.That(camera.IsBehindCamera(PlanetSouth, EarthR), Is.False);
            Assert.That(camera.IsBehindCamera(PlanetNorth, EarthR), Is.False);
            Assert.That(camera.ViewDepth(PlanetSouth), Is.EqualTo(0));
        }
        Assert.That(Camera.SphereBehindEye(0, -(EarthR + Altitude), EarthR, 0, 0, 1), Is.False);
    }

    [Test]
    public void SphereBehindEye_ThresholdIsTheNearPlane()
    {
        // A small sphere straight toward the viewer at depth d (tilt 90°, y = -d): behind once d reaches the near plane.
        double eye = 1000, near = eye * (1 - Camera.NearPlaneFraction), tilt = Math.PI / 2;
        Assert.That(Camera.SphereBehindEye(0, -(near - 1), 0.5, tilt, 0, eye), Is.False);
        Assert.That(Camera.SphereBehindEye(0, -near, 0.5, tilt, 0, eye), Is.True);
        // Off to the side of the camera's point, not covering it, it is kept until its centre passes the near plane.
        Assert.That(Camera.SphereBehindEye(100, -(near - 1), 50, tilt, 0, eye), Is.False);
    }
}
