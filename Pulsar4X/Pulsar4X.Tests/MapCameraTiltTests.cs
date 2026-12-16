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
/// The system map's automatic camera tilt (docs/plans/map-3d.md §2.7): none zoomed out, rising smoothly to the maximum zoomed
/// in; screen to world lands back on the z = 0 plane at any tilt; and the game itself stays 2D.
/// </summary>
[TestFixture]
public class MapCameraTiltTests
{
    static Camera NewCamera() => new(() => new Vector2(1280, 720));

    [Test]
    public void Tilt_IsZeroZoomedOut_AndRisesMonotonicallyToTheMax()
    {
        foreach (double zoom in new[] { Camera.MinZoomLevel, 1, 100, 1e4, Camera.TiltStartZoom })
            Assert.That(Camera.TiltForZoom(zoom), Is.EqualTo(0), $"zoom {zoom}");

        double max = Camera.MaxTiltDegrees * Math.PI / 180;
        double last = 0;
        for (double zoom = Camera.TiltStartZoom; zoom <= Camera.MaxZoomLevel; zoom *= 1.1)
        {
            double tilt = Camera.TiltForZoom(zoom);
            Assert.That(tilt, Is.GreaterThanOrEqualTo(last), $"zoom {zoom:e3}");
            Assert.That(tilt, Is.LessThanOrEqualTo(max + 1e-12));
            last = tilt;
        }
        Assert.That(Camera.TiltForZoom(Camera.TiltFullZoom), Is.EqualTo(max).Within(1e-12));
        Assert.That(Camera.TiltForZoom(Camera.MaxZoomLevel), Is.EqualTo(max).Within(1e-12));
        double mid = Camera.TiltForZoom(Math.Sqrt(Camera.TiltStartZoom * Camera.TiltFullZoom));
        Assert.That(mid, Is.GreaterThan(0.2 * max).And.LessThan(0.8 * max), "part-way between the two zooms");
    }

    [Test]
    public void Tilt_OffInTheSettingIsTopDown()
    {
        var camera = NewCamera();
        camera.SetZoomLevel(1e10f);
        Assert.That(camera.TiltRad, Is.GreaterThan(0));
        camera.AutoTilt = false;
        Assert.That(camera.TiltRad, Is.EqualTo(0));
        Assert.That(camera.TiltScaleY, Is.EqualTo(1));
    }

    [TestCase(100f)]
    [TestCase(3e6f)]
    [TestCase(1e7f)]
    [TestCase(1e9f)]
    [TestCase(1e12f)]
    public void WorldToScreenToWorld_RoundTripsOnThePlane(float zoom)
    {
        var camera = NewCamera();
        camera.SetZoomLevel(zoom);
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
            Assert.That(back.X, Is.EqualTo(world.X).Within(1e-6 * metresPerPixel + 1e-3 * Math.Abs(world.X) * 1e-9));
            Assert.That(back.Y, Is.EqualTo(world.Y).Within(1e-6 * metresPerPixel + 1e-3 * Math.Abs(world.Y) * 1e-9));
        }
    }

    [Test]
    public void Tilt_ShortensTheMapsYOnly()
    {
        var camera = NewCamera();
        camera.SetZoomLevel(1e10f);
        double mpp = Distance.AuToMt(1.0 / 1e10);
        var centre = camera.ViewCoordinateV2_m(new Vector3(0, 0, 0));
        var east = camera.ViewCoordinateV2_m(new Vector3(100 * mpp, 0, 0));
        var north = camera.ViewCoordinateV2_m(new Vector3(0, 100 * mpp, 0));
        Assert.That(east.X - centre.X, Is.EqualTo(100).Within(1e-6));
        Assert.That(centre.Y - north.Y, Is.EqualTo(100 * Math.Cos(camera.TiltRad)).Within(1e-6));
        // The zoom matrix the orbit rings are drawn with agrees.
        var m = camera.GetZoomMatrix();
        var p = m.TransformD(0, 1);
        Assert.That(Math.Abs(p.Y), Is.EqualTo(1e10 * Math.Cos(camera.TiltRad)).Within(1));
    }

    [Test]
    public void ZoomingKeepsThePointUnderTheMouse_AcrossTheTiltRamp()
    {
        var camera = NewCamera();
        camera.SetZoomLevel((float)Camera.TiltStartZoom);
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
