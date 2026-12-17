using System;
using System.Linq;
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
    public void Tilt_ShortensTheMapsYOnly_AndTheZoomMatrixAgrees()
    {
        var camera = Pinned(1e9, 1e10f);
        double mpp = Distance.AuToMt(1.0 / 1e10);
        var centre = camera.ViewCoordinateV2_m(new Vector3(0, 0, 0));
        var east = camera.ViewCoordinateV2_m(new Vector3(100 * mpp, 0, 0));
        var north = camera.ViewCoordinateV2_m(new Vector3(0, 100 * mpp, 0));
        Assert.That(east.X - centre.X, Is.EqualTo(100).Within(1e-6));
        Assert.That(centre.Y - north.Y, Is.EqualTo(100 * Math.Cos(camera.TiltRad)).Within(1e-6));
        var m = camera.GetZoomMatrix();
        var p = m.TransformD(0, 1);
        Assert.That(Math.Abs(p.Y), Is.EqualTo(1e10 * Math.Cos(camera.TiltRad)).Within(1));

        // Turned: the zoom matrix still maps an AU offset where ViewCoordinate puts it.
        camera.Orbit(0.9 / Camera.OrbitRadiansPerPixel, 0);
        var q = camera.GetZoomMatrix().TransformD(1e-9, 2e-9);
        var screen = camera.ViewCoordinateV2_m(new Vector3(Distance.AuToMt(1e-9), Distance.AuToMt(2e-9), 0));
        var origin = camera.ViewCoordinateV2_m(new Vector3(0, 0, 0));
        Assert.That(q.X, Is.EqualTo(screen.X - origin.X).Within(1e-3));
        Assert.That(q.Y, Is.EqualTo(screen.Y - origin.Y).Within(1e-3));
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
            .First(b => b.GetDataBlob<NameDB>().DefaultName == "Earth");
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
