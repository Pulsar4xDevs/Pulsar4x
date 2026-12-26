using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// The system map's camera tilt and turn (map-zoom items 1 to 3): tilted only while the pinned object is drawn in 3D, eased in and
/// out; a right drag turns it; screen to world lands back on the z = 0 plane at any tilt and turn; and the game itself stays 2D.
/// </summary>
[TestFixture]
public class MapCameraTiltTests
{
    static Camera NewCamera() => new(() => new Vector2(1280, 720));

    /// <summary>A camera pinned to something whose render distance is <paramref name="renderZoom"/>, at <paramref name="zoom"/>,
    /// its view eased all the way.</summary>
    static Camera Pinned(double renderZoom, float zoom)
    {
        var camera = NewCamera();
        camera.SetPinnedForTest(true);
        camera.RenderZoom = renderZoom;
        camera.SetZoomLevel(zoom);
        camera.SnapView();
        return camera;
    }

    [Test]
    public void Tilt_OnlyWhileThePinnedObjectIsDrawnIn3D()
    {
        var full = Camera.MaxTiltDegrees * Math.PI / 180;
        // Not pinned: top-down at every zoom.
        var free = NewCamera();
        foreach (float zoom in new[] { 100f, 1e7f, 1e12f })
        {
            free.SetZoomLevel(zoom);
            free.AdvanceView(1);
            Assert.That(free.TiltRad, Is.EqualTo(0), $"unpinned at {zoom}");
        }
        // Pinned: top-down short of the render distance, the full tilt from it.
        Assert.That(Pinned(1e9, 1e8f).TiltRad, Is.EqualTo(0));
        Assert.That(Pinned(1e9, 1e9f).TiltRad, Is.EqualTo(full).Within(1e-12));
        Assert.That(Pinned(1e9, 1e12f).TiltRad, Is.EqualTo(full).Within(1e-12));
        // Something with no 3D look never tilts.
        Assert.That(Pinned(0, 1e12f).TiltRad, Is.EqualTo(0));
    }

    [Test]
    public void Tilt_EasesInAndOutOverHalfASecond()
    {
        var camera = Pinned(1e9, 1e8f);
        camera.SetZoomLevel(1e10f);
        double full = camera.FullTiltRad, last = 0;
        for (int i = 1; i <= 10; i++)
        {
            camera.AdvanceView(Camera.TiltEaseSeconds / 10);
            Assert.That(camera.TiltRad, Is.GreaterThan(last), $"step {i}");
            last = camera.TiltRad;
        }
        Assert.That(last, Is.EqualTo(full).Within(1e-9));
        // A pin switch to something zoomed out of its render distance eases back to top-down.
        camera.RenderZoom = 1e11;
        camera.AdvanceView(Camera.TiltEaseSeconds / 2);
        Assert.That(camera.TiltRad, Is.GreaterThan(0).And.LessThan(full));
        camera.AdvanceView(Camera.TiltEaseSeconds);
        Assert.That(camera.TiltRad, Is.EqualTo(0));
    }

    [Test]
    public void RightDrag_TurnsAndTiltsOnlyIn3D()
    {
        var flat = Pinned(1e9, 1e8f);
        Assert.That(flat.Orbit(50, 20), Is.False);
        Assert.That(flat.UserOrbit, Is.EqualTo((0.0, 0.0)));

        var camera = Pinned(1e9, 1e10f);
        Assert.That(camera.Orbit(100, 0), Is.True);
        Assert.That(camera.Azimuth, Is.EqualTo(100 * Camera.OrbitRadiansPerPixel).Within(1e-12));
        camera.Orbit(0, -1e5);
        Assert.That(camera.TiltDegrees, Is.EqualTo(Camera.MaxUserTiltDegrees).Within(1e-9), "tilt is capped short of edge-on");
        camera.Orbit(0, 1e5);
        Assert.That(camera.TiltRad, Is.EqualTo(0).Within(1e-12), "and goes back to top-down at most");
    }

    [Test]
    public void Tilt_OffInTheSettingIsTopDown()
    {
        var camera = Pinned(1e9, 1e10f);
        Assert.That(camera.TiltRad, Is.GreaterThan(0));
        camera.AutoTilt = false;
        Assert.That(camera.TiltRad, Is.EqualTo(0));
        Assert.That(camera.TiltScaleY, Is.EqualTo(1));
    }

    [TestCase(100f, 0.0)]
    [TestCase(3e6f, 0.0)]
    [TestCase(1e9f, 0.0)]
    [TestCase(1e9f, 0.7)]
    [TestCase(1e12f, -2.3)]
    public void WorldToScreenToWorld_RoundTripsOnThePlane(float zoom, double turnPixels)
    {
        var camera = Pinned(1e8, zoom);
        camera.Orbit(turnPixels / Camera.OrbitRadiansPerPixel, 0);
        camera.CenterOnPosition(1.2e11, -3.4e10, 0);
        double metresPerPixel = Distance.AuToMt(1.0 / zoom);
        var rng = new Random(3);
        for (int i = 0; i < 20; i++)
        {
            var world = new Vector3(1.2e11 + (rng.NextDouble() - 0.5) * 1000 * metresPerPixel,
                -3.4e10 + (rng.NextDouble() - 0.5) * 1000 * metresPerPixel, 0);
            var screen = camera.ViewCoordinateV2_m(world);
            var back = camera.WorldCoordinate_m(screen.X, screen.Y);
            Assert.That(back.Z, Is.EqualTo(0), "clicks land on the z = 0 plane");
            Assert.That(back.X, Is.EqualTo(world.X).Within(1e-5 * metresPerPixel + 1e-3 * Math.Abs(world.X) * 1e-9));
            Assert.That(back.Y, Is.EqualTo(world.Y).Within(1e-5 * metresPerPixel + 1e-3 * Math.Abs(world.Y) * 1e-9));
        }
    }

    [Test]
    public void Tilt_ForeshortensWithPerspective_AndMatchesOrthographicAtFocus()
    {
        var camera = Pinned(1e9, 1e10f);
        double mpp = Distance.AuToMt(1.0 / 1e10);
        var centre = camera.ViewCoordinateV2_m(new Vector3(0, 0, 0));
        var eastPos = new Vector3(100 * mpp, 0, 0);
        var northPos = new Vector3(0, 100 * mpp, 0);
        var east = camera.ViewCoordinateV2_m(eastPos);
        var north = camera.ViewCoordinateV2_m(northPos);

        // Along the focus plane (z = 0), perspective scale is 1.0 so screen size is unchanged.
        Assert.That(camera.PerspectiveScale(eastPos), Is.EqualTo(1.0).Within(1e-12));
        Assert.That(east.X - centre.X, Is.EqualTo(100).Within(1e-6));

        // Further away (+Y), perspective shrinks screen offset by eye / (eye + dy * sin(tilt)).
        double northScale = camera.PerspectiveScale(northPos);
        Assert.That(northScale, Is.LessThan(1.0).And.GreaterThan(0.0));
        Assert.That(centre.Y - north.Y, Is.EqualTo(100 * Math.Cos(camera.TiltRad) * northScale).Within(1e-6));

        var m = camera.GetZoomMatrix();
        var p = m.TransformD(0, 1);
        Assert.That(Math.Abs(p.Y), Is.EqualTo(1e10 * Math.Cos(camera.TiltRad)).Within(1));

        // Turned: GetZoomMatrix matches ViewCoordinate at the focus plane (scaled by PerspectiveScale).
        camera.Orbit(0.9 / Camera.OrbitRadiansPerPixel, 0);
        var worldPt = new Vector3(Distance.AuToMt(1e-9), Distance.AuToMt(2e-9), 0);
        var q = camera.GetZoomMatrix().TransformD(1e-9, 2e-9);
        var screen = camera.ViewCoordinateV2_m(worldPt);
        var origin = camera.ViewCoordinateV2_m(new Vector3(0, 0, 0));
        double scale = camera.PerspectiveScale(worldPt);
        Assert.That(q.X * scale, Is.EqualTo(screen.X - origin.X).Within(1e-3));
        Assert.That(q.Y * scale, Is.EqualTo(screen.Y - origin.Y).Within(1e-3));
    }

    [Test]
    public void Untilted_IsStrictlyOrthographic()
    {
        var camera = NewCamera();
        camera.SetZoomLevel(1e10f);
        camera.CenterOnPosition(5e10, -2e10, 0);
        Assert.That(camera.TiltRad, Is.EqualTo(0));
        Assert.That(camera.PerspectiveBlend, Is.EqualTo(0));

        double mpp = Distance.AuToMt(1.0 / camera.ZoomLevel);
        var far = new Vector3(5e10 + 1234 * mpp, -2e10 + 5678 * mpp, 0);
        Assert.That(camera.PerspectiveScale(far), Is.EqualTo(1.0));
        Assert.That(camera.ViewDistanceAt(1e-6, far), Is.EqualTo(camera.ViewDistance(1e-6)));
        var s = camera.ViewCoordinateV2_m(far);
        Assert.That(s.X, Is.EqualTo(640 + 1234).Within(1e-6));
        Assert.That(s.Y, Is.EqualTo(360 - 5678).Within(1e-6));
        Assert.That(camera.IsPointBehindCamera(far), Is.False);
    }

    [Test]
    public void LunaAttemptEarthApproach_PerspectiveEarthSizeIsRealistic()
    {
        // Real geometry from lunaAttemptEarthAproach:
        // Starship I at 46,161 km from Earth's centre (Earth R = 6,371 km), zoomed in at ~1.07 px/m,
        // viewport 1920x1011, 60° FOV, tilted 85° toward Earth.
        var camera = new Camera(() => new Vector2(1920, 1011));
        camera.SetPinnedForTest(true);
        double zoom = 1.07 * UniversalConstants.Units.MetersPerAu;
        camera.RenderZoom = zoom * 0.5;
        camera.SetZoomLevel((float)zoom);
        camera.SnapView();
        // Drag from default 55° to 85° (+30°).
        camera.Orbit(0, -(30.0 * Math.PI / 180.0) / Camera.OrbitRadiansPerPixel);
        Assert.That(camera.TiltDegrees, Is.EqualTo(85.0).Within(1e-6));

        var earthPos = new Vector3(0, 46_161_000, 0);
        double earthRadiusAU = Distance.MToAU(6_371_000);
        double apparentRadiusPx = camera.ViewDistanceAt(earthRadiusAU, earthPos);
        double apparentDiameterPx = 2.0 * apparentRadiusPx;

        // Real angular diameter is 2 * asin(6371 / 46161) = 15.87° -> ~242.6 px at 85° (f * D / depth) on 1011 px height.
        Assert.That(apparentDiameterPx, Is.InRange(235.0, 280.0), "Earth apparent diameter should match ~15.9° FOV, not 6.8M px");

        // Earth's centre should sit visibly on screen above the ship, not millions of pixels off-screen.
        var earthScreen = camera.ViewCoordinateV2_m(earthPos);
        Assert.That(earthScreen.X, Is.EqualTo(960.0).Within(1e-3));
        Assert.That(earthScreen.Y, Is.InRange(0.0, 1011.0));
        Assert.That(camera.IsBehindCamera(earthPos, 6_371_000), Is.False);
    }

    [TestCase(45.0, 0.0)]
    [TestCase(75.0, 0.6)]
    [TestCase(85.0, -1.1)]
    [TestCase(105.0, 0.4)]
    public void Perspective_WorldCoordinateRoundTripsAtTiltedAndUpwardAngles(double targetTiltDeg, double azimuthRad)
    {
        var camera = Pinned(1e8, 1e10f);
        camera.CenterOnPosition(1.5e11, -2.5e10, 0);
        double deltaTiltRad = (targetTiltDeg - Camera.MaxTiltDegrees) * Math.PI / 180.0;
        camera.Orbit(azimuthRad / Camera.OrbitRadiansPerPixel, -deltaTiltRad / Camera.OrbitRadiansPerPixel);
        Assert.That(camera.TiltDegrees, Is.EqualTo(targetTiltDeg).Within(1e-6));

        double mpp = Distance.AuToMt(1.0 / camera.ZoomLevel);
        // Sample points ahead of the camera focus (ry > 0) so they are guaranteed in front of the near plane.
        foreach (var (rxPx, ryPx) in new[] { (0.0, 0.0), (150.0, 200.0), (-220.0, 500.0), (80.0, 1200.0) })
        {
            double ca = Math.Cos(camera.Azimuth), sa = Math.Sin(camera.Azimuth);
            double dx = (rxPx * ca + ryPx * sa) * mpp;
            double dy = (-rxPx * sa + ryPx * ca) * mpp;
            var world = new Vector3(1.5e11 + dx, -2.5e10 + dy, 0);
            var screen = camera.ViewCoordinateV2_m(world);
            Assert.That(double.IsFinite(screen.X) && double.IsFinite(screen.Y), Is.True);
            var back = camera.WorldCoordinate_m(screen.X, screen.Y);
            Assert.That(back.Z, Is.EqualTo(0));
            Assert.That(back.X, Is.EqualTo(world.X).Within(1e-3 * mpp + 1e-6 * Math.Abs(world.X) * 1e-6));
            Assert.That(back.Y, Is.EqualTo(world.Y).Within(1e-3 * mpp + 1e-6 * Math.Abs(world.Y) * 1e-6));
        }
    }

    [Test]
    public void PitchFlat90AndUpward_ProducesFiniteProjectionsCleanCullingAndNoNaN()
    {
        var camera = Pinned(1e8, 1e10f);
        double eye = camera.EyeDistance_m();

        foreach (double targetTiltDeg in new[] { 90.0, 105.0, Camera.MaxUserTiltDegrees })
        {
            camera.ResetOrbit();
            double deltaTiltRad = (targetTiltDeg - Camera.MaxTiltDegrees) * Math.PI / 180.0;
            camera.Orbit(0, -deltaTiltRad / Camera.OrbitRadiansPerPixel);
            Assert.That(camera.TiltDegrees, Is.EqualTo(targetTiltDeg).Within(1e-6));

            var ahead = new Vector3(500, 10 * eye, 0);
            var behind = new Vector3(0, -10 * eye, 0);

            var sAhead = camera.ViewCoordinateV2_m(ahead);
            var sBehind = camera.ViewCoordinateV2_m(behind);
            Assert.That(double.IsFinite(sAhead.X) && double.IsFinite(sAhead.Y), Is.True, $"ahead finite at {targetTiltDeg}°");
            Assert.That(double.IsFinite(sBehind.X) && double.IsFinite(sBehind.Y), Is.True, $"behind finite at {targetTiltDeg}°");

            Assert.That(camera.IsPointBehindCamera(ahead), Is.False, $"ahead not behind at {targetTiltDeg}°");
            Assert.That(camera.IsPointBehindCamera(behind), Is.True, $"behind culled at {targetTiltDeg}°");
            Assert.That(camera.IsBehindCamera(behind, 100), Is.True, $"sphere behind culled at {targetTiltDeg}°");
            Assert.That(camera.IsBehindCamera(ahead, 100), Is.False, $"sphere ahead kept at {targetTiltDeg}°");

            // Near-plane segment clipping: segment from behind to ahead clips cleanly to finite screen points.
            Assert.That(camera.TryProjectSegment_m((Vector2)behind, (Vector2)ahead, out var segA, out var segB), Is.True);
            Assert.That(double.IsFinite(segA.X) && double.IsFinite(segA.Y) && double.IsFinite(segB.X) && double.IsFinite(segB.Y), Is.True);
            Assert.That(camera.TryProjectSegment_m((Vector2)behind, new Vector2(100, -20 * eye), out _, out _), Is.False);

            // WorldCoordinate_m and panning (WorldOffset_m) must never produce NaN or Infinity anywhere on screen.
            foreach (var (sx, sy) in new[] { (640.0, 360.0), (640.0, 100.0), (640.0, 620.0), (200.0, 360.0), (1100.0, 50.0) })
            {
                var w = camera.WorldCoordinate_m(sx, sy);
                Assert.That(double.IsFinite(w.X) && double.IsFinite(w.Y) && double.IsFinite(w.Z), Is.True,
                    $"WorldCoordinate_m finite at ({sx},{sy}), tilt {targetTiltDeg}°");
            }

            var beforePan = camera.CameraWorldPosition;
            camera.WorldOffset_m(25, -40);
            var afterPan = camera.CameraWorldPosition;
            Assert.That(double.IsFinite(afterPan.X) && double.IsFinite(afterPan.Y), Is.True, $"pan finite at {targetTiltDeg}°");
            camera.CenterOnPosition(beforePan.X, beforePan.Y, beforePan.Z);
        }
    }

    [Test]
    public void ViewDepth_PutsTheFarSideOfTheMapBehind()
    {
        var camera = Pinned(1e9, 1e10f);
        var near = camera.ViewDepth(new Vector3(0, -1e6, 0));
        var far = camera.ViewDepth(new Vector3(0, 1e6, 0));
        Assert.That(far, Is.LessThan(near), "map +Y (up the screen) is away from the viewer");
        // Depth agrees with the view frame.
        var (_, _, z) = Pulsar4X.Client.Rendering.MapFrames.WorldToView(0, 1e6, 0, camera.TiltRad, camera.Azimuth);
        Assert.That(far - camera.ViewDepth(new Vector3(0, 0, 0)), Is.EqualTo(z).Within(1e-6));
        // Top-down: no depth.
        Assert.That(NewCamera().ViewDepth(new Vector3(0, 1e6, 0)), Is.EqualTo(0));
    }

    [Test]
    public void ZoomingKeepsThePointUnderTheMouse()
    {
        var camera = Pinned(1e9, 1e9f);
        var target = camera.WorldCoordinate_m(900, 200);
        for (int i = 0; i < 40; i++)
        {
            camera.ZoomIn(900, 200);
            var under = camera.WorldCoordinate_m(900, 200);
            double mpp = camera.WorldDistance_m(1);
            Assert.That(under.X, Is.EqualTo(target.X).Within(mpp));
            Assert.That(under.Y, Is.EqualTo(target.Y).Within(mpp * 2));
        }
        Assert.That(camera.TiltRad, Is.GreaterThan(0));
    }

    /// <summary>
    /// The tilt is a view effect: a body's projected snapshot (position, orbit, everything) is the same whatever the map camera
    /// does, and no engine or Api type grew a camera tilt or a third map coordinate for it.
    /// </summary>
    [Test]
    public void GameStateStays2D()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 5).Game;
        var earth = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>())
            .First(b => (b.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth");
        var projector = new GameProjector(game);
        int faction = game.Factions.Keys.First();
        var before = projector.ProjectEntity(earth, faction);

        var camera = NewCamera();
        foreach (float zoom in new[] { 100f, 1e7f, 1e12f })
        {
            camera.SetZoomLevel(zoom);
            camera.ZoomIn(10, 10);
            _ = camera.WorldCoordinate_m(640, 360);
        }
        var after = projector.ProjectEntity(earth, faction);
        Assert.That(after.Views.Count, Is.EqualTo(before.Views.Count));
        for (int i = 0; i < before.Views.Count; i++)
            Assert.That(Newtonsoft.Json.JsonConvert.SerializeObject(after.Views[i]),
                Is.EqualTo(Newtonsoft.Json.JsonConvert.SerializeObject(before.Views[i])), before.Views[i].GetType().Name);

        // No engine or Api member carries the camera's tilt.
        foreach (var assembly in new[] { typeof(Game).Assembly, typeof(EntitySnapshot).Assembly })
        {
            var tiltMembers = assembly.GetTypes()
                .SelectMany(t => t.GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly))
                .Where(m => m.Name.Contains("CameraTilt", StringComparison.OrdinalIgnoreCase)
                    || m.Name.Contains("ViewTilt", StringComparison.OrdinalIgnoreCase)
                    || m.Name.Contains("TiltRad", StringComparison.OrdinalIgnoreCase)
                    || m.Name.Contains("MapAutoTilt", StringComparison.OrdinalIgnoreCase))
                .Select(m => m.DeclaringType + "." + m.Name)
                .ToList();
            Assert.That(tiltMembers, Is.Empty, assembly.GetName().Name);
        }
    }
}
