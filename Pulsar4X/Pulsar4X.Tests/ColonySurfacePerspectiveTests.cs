using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Colony surface perspective: pinned to a colony and close in, its ground and what stands on it are seen in true perspective from an eye
/// over the ground in the middle of the window (<see cref="Camera.SurfaceEyeFrom"/>, <see cref="SurfaceEye"/>), while the map plane and the
/// planet stay orthographic. What the mouse does there (the ground under it for a zoom, a pan, a turn) is worked out by the exact inverse
/// of that projection (<see cref="Camera.SurfaceWorldCoordinate"/>); the map plane's pick (<see cref="Camera.WorldCoordinate_m"/>) stays
/// the inverse of the map plane's drawing.
/// </summary>
[TestFixture]
public class ColonySurfacePerspectiveTests
{
    static readonly Vector3 Centre = new(1.49e11, 2.1e9, 0);
    const double R = 6.371e6;
    const int Colony = 5;
    const double Deg = Math.PI / 180;

    // How near is exact: a world place 1 AU out is good to about 1e-5 m in a double, so a tenth of a millimetre, and a thousandth of a pixel.
    const double M = 1e-4, Px = 1e-3;

    static double Ppm(Camera camera) =>camera.ZoomLevel / UniversalConstants.Units.MetersPerAu;

    static float ZoomFor(double viewM) => (float)(720 / Distance.MToAU(viewM));

    // A camera pinned to a colony at 30° N, 20° E on a planet that does not turn, its window viewM metres of ground high, settled.
    static (Camera Camera, SurfaceSite Site) Pinned(double viewM = 400)
    {
        var camera = new Camera(() => new Vector2(1280, 720));
        camera.PinToPositionForTest(Colony, new StaticPosition(Centre));
        camera.PinnedOnSurface = true;
        camera.RenderZoom = 1;
        camera.SetZoomLevel(ZoomFor(viewM));
        camera.SnapView();
        camera.FaceSite();
        var site = new SurfaceSite(Centre, ColonySurfaceFrame.InWorld(30, 20, 0, 0, 0, R));
        camera.HoldSite(site);
        camera.HoldSite(site);
        return (camera, site);
    }

    static Vector3 View(Camera camera, Vector3 world)
    {
        var (x, y, z) = MapFrames.WorldToView(world.X, world.Y, world.Z, camera.TiltRad, camera.Azimuth, camera.Roll);
        return new Vector3(x, y, z);
    }

    // The site's frame in the view, as the planet and its patch draw it.
    static ColonySurfaceFrame Seen(Camera camera, SurfaceSite site)
        => new(View(camera, site.Frame.Up), View(camera, site.Frame.East), View(camera, site.Frame.North), R);

    static double ElevationDeg(Camera camera, SurfaceSite site) => Math.Asin(View(camera, site.Up).Z) / Deg;

    // Turns the view to see the ground from elevationDeg over the horizon (a right drag up or down: Camera.Orbit).
    static void Elevate(Camera camera, SurfaceSite site, double elevationDeg)
    {
        camera.Orbit(0, (elevationDeg - ElevationDeg(camera, site)) * Deg / Camera.OrbitRadiansPerPixel);
        camera.HoldSite(site);
    }

    // Where a point of the site (metres east, north, up) is drawn: the planet's centre on screen, and the point seen from the eye.
    static Vector2 Screen(Camera camera, SurfaceSite site, double east, double north, double up)
    {
        var v = View(camera, site.Frame.OffsetM(east, north, up));
        var (x, y) = camera.SurfaceEyeFrom(Centre).Seen(v);
        var c = camera.SphereOnScreen(Centre).Centre;
        return new Vector2(c.X + x * Ppm(camera), c.Y - y * Ppm(camera));
    }

    // The same point's place in the orthographic map (what a map-plane point under it is drawn at).
    static Vector2 Orthographic(Camera camera, SurfaceSite site, double east, double north, double up)
    {
        var v = View(camera, site.Frame.OffsetM(east, north, up));
        var c = camera.SphereOnScreen(Centre).Centre;
        return new Vector2(c.X + v.X * Ppm(camera), c.Y - v.Y * Ppm(camera));
    }

    // The point of the site's ground (metres east, north) under a window point, by the eye's own inverse.
    static (double East, double North) GroundUnder(Camera camera, SurfaceSite site, double sx, double sy)
    {
        var eye = camera.SurfaceEyeFrom(Centre);
        var seen = Seen(camera, site);
        var c = camera.SphereOnScreen(Centre).Centre;
        var g = eye.Ground((sx - c.X) / Ppm(camera), -(sy - c.Y) / Ppm(camera), seen.Up);
        var from = g - seen.OffsetM(0, 0, 0);
        return (Vector3.Dot(from, seen.East), Vector3.Dot(from, seen.North));
    }

    static double Off(Vector2 a, Vector2 b) => (a - b).Length();

    // Whether a ground point is drawn by the eye's own ray to it: in front of the near plane (one behind it is drawn at the plane's scale,
    // where a nearer ground point on the same ray may be drawn too) and within SurfaceEye.FarthestRay of the eye.
    static bool OnARay(Camera camera, SurfaceSite site, double east, double north)
    {
        var eye = camera.SurfaceEyeFrom(Centre);
        double z = View(camera, site.Frame.OffsetM(east, north, 0)).Z;
        return !eye.Behind(z) && 1 - (z - eye.Look.Z) / eye.Distance <= SurfaceEye.FarthestRay;
    }

    static readonly (double East, double North)[] GroundPoints =
        { (0, 0), (60, 0), (-80, 30), (0, 150), (0, -40), (90, -60), (-30, 400), (25, 1500) };

    [Test]
    public void PinnedAndSettled_TheGroundIsInFullPerspective_AndTheMapPlaneStaysOrthographic()
    {
        var (camera, site) = Pinned();
        Assert.That(camera.TiltRad, Is.Not.EqualTo(0), "the view is tilted to the colony");
        Assert.That(camera.PerspectiveBlend, Is.EqualTo(1).Within(1e-12));
        Assert.That(camera.SurfacePerspectiveBlend, Is.EqualTo(1).Within(1e-12));
        Assert.That(camera.MapPerspectiveBlend, Is.EqualTo(0), "the planet and the map plane are orthographic");
        Assert.That(camera.IsBehindCamera(Centre, R), Is.False, "the planet is never behind the eye");

        var eye = camera.SurfaceEyeFrom(Centre);
        Assert.That(eye.IsPerspective, Is.True);
        Assert.That(eye.Distance, Is.EqualTo(camera.EyeDistance_m()).Within(1e-9));
        Assert.That(eye.Distance, Is.EqualTo(400 / (2 * Math.Tan(Camera.EyeFovDegrees / 2 * Deg))).Within(1e-3), "a 60° view of the window");
        // The eye looks at the ground in the middle of the window, which is where the site is (nothing panned).
        Assert.That(Off(Screen(camera, site, 0, 0, 0), camera.ViewPortCenter), Is.LessThan(Px));
        Assert.That(Vector3.Dot(eye.Look - Seen(camera, site).OffsetM(0, 0, 0), Seen(camera, site).Up), Is.EqualTo(0).Within(M), "on the ground");
    }

    [Test]
    public void Tilted_TheGroundIsNotOrthographic_FarGroundIsSmaller_AndUprightThingsConverge()
    {
        var (camera, site) = Pinned();
        Elevate(camera, site, 20);
        Assert.That(ElevationDeg(camera, site), Is.EqualTo(20).Within(1e-6));
        // Two 20 m stretches of ground running east, one 100 m nearer the viewer than the site and one 100 m farther.
        var seen = Seen(camera, site);
        double northFar = seen.North.Z < 0 ? 100 : -100;
        double Width(double north) => Off(Screen(camera, site, 10, north, 0), Screen(camera, site, -10, north, 0));
        double WidthOrtho(double north) => Off(Orthographic(camera, site, 10, north, 0), Orthographic(camera, site, -10, north, 0));
        Assert.That(WidthOrtho(northFar), Is.EqualTo(WidthOrtho(-northFar)).Within(1e-6), "orthographic: the same");
        Assert.That(Width(northFar), Is.LessThan(0.8 * Width(-northFar)), "in perspective the far one is smaller");
        // Two masts, 40 m high, 30 m apart: their tops are drawn farther apart than their feet (the near ones lean out).
        double feet = Off(Screen(camera, site, -15, -northFar, 0), Screen(camera, site, 15, -northFar, 0));
        double tops = Off(Screen(camera, site, -15, -northFar, 40), Screen(camera, site, 15, -northFar, 40));
        Assert.That(tops, Is.Not.EqualTo(feet).Within(1e-3 * feet));
    }

    [Test]
    public void ScreenToGround_IsTheExactInverse_AtEveryElevationAndTurn([Values(15, 15.5, 22, 38, 61, 85)] double elevationDeg,
        [Values(0, 75, 200, -130)] double turnPx)
    {
        var (camera, site) = Pinned();
        camera.Orbit(turnPx, 0);
        camera.HoldSite(site);
        Elevate(camera, site, elevationDeg);
        Assert.That(ElevationDeg(camera, site), Is.EqualTo(Math.Max(elevationDeg, Camera.LeastSiteElevationDegrees)).Within(1e-6));
        Assert.That(camera.PerspectiveBlend, Is.EqualTo(1).Within(1e-12));
        var eye = camera.SurfaceEyeFrom(Centre);
        int checkedPoints = 0;
        foreach (var (east, north) in GroundPoints)
        {
            var v = View(camera, site.Frame.OffsetM(east, north, 0));
            if (!OnARay(camera, site, east, north))
                continue;
            var p = Screen(camera, site, east, north, 0);
            // The ground under the pixel, by the eye's inverse: the same point.
            var (e, n) = GroundUnder(camera, site, p.X, p.Y);
            // Farther out a rounding on the screen is more ground.
            double far = Math.Max(1, eye.Scale(eye.Look.Z) / eye.Scale(v.Z));
            Assert.That(e, Is.EqualTo(east).Within(M * far), $"({east}, {north}) east");
            Assert.That(n, Is.EqualTo(north).Within(M * far), $"({east}, {north}) north");
            // The camera's ground pick gives the map-plane point the orthographic map draws where that ground point is.
            var q = camera.SurfaceWorldCoordinate(p.X, p.Y)!.Value;
            Assert.That(Off(camera.ViewCoordinateV2_m(q), Orthographic(camera, site, east, north, 0)), Is.LessThan(Px * far), $"({east}, {north})");
            // And the map plane's own pick stays the inverse of the map plane's own drawing, orthographic here.
            Assert.That(Off(camera.ViewCoordinateV2_m(camera.WorldCoordinate_m(p.X, p.Y)), p), Is.LessThan(Px), $"({east}, {north}) map plane");
            checkedPoints++;
        }
        Assert.That(checkedPoints, Is.GreaterThanOrEqualTo(6));
    }

    [Test]
    public void APointAboveTheGround_GoesToTheScreenAndBack_AtItsDepth([Values(15, 40, 75)] double elevationDeg)
    {
        var (camera, site) = Pinned();
        Elevate(camera, site, elevationDeg);
        var eye = camera.SurfaceEyeFrom(Centre).Scaled(1 / R);
        var c = camera.SphereOnScreen(Centre).Centre;
        var frame = new PlanetFrame(c.X, c.Y, R * Ppm(camera), default, eye);
        foreach (var (east, north) in GroundPoints)
            foreach (double up in new[] { 0.0, 3, 25, 120 })
            {
                var v = View(camera, site.Frame.OffsetM(east, north, up)) * (1 / R);
                var p = frame.ToScreen(v);
                Assert.That(Off(p, Screen(camera, site, east, north, up)), Is.LessThan(Px), "the planet's frame draws it where the patch does");
                var back = frame.FromScreen(p.X, p.Y, v.Z * R, R);
                Assert.That((back - v).Length() * R, Is.LessThan(M), $"({east}, {north}, {up})");
            }
    }

    [Test]
    public void TheEyesInverse_IsExact_InFrontOfTheNearPlane_AndOnIt()
    {
        // An eye 100 m from the ground it looks at, seen from 15° over it.
        double s = Math.Sin(15 * Deg), co = Math.Cos(15 * Deg);
        var eye = new SurfaceEye(new Vector3(3, -2, 5), 100);
        var up = new Vector3(0, co, s);
        int rays = 0, onNear = 0;
        for (double x = -400; x <= 400; x += 20)
            for (double y = -2000; y <= 300; y += 10)
            {
                var g = eye.Ground(x, y, up);
                if (Math.Abs(Vector3.Dot(g - eye.Look, up)) > 1e-9)
                    continue;
                var (sx, sy) = eye.Seen(g);
                Assert.That(sx, Is.EqualTo(x).Within(1e-9), $"({x}, {y})");
                Assert.That(sy, Is.EqualTo(y).Within(1e-9), $"({x}, {y})");
                if (eye.Behind(g.Z))
                    onNear++;
                else
                    rays++;
            }
        Assert.That(rays, Is.GreaterThan(100), "ground in front of the near plane");
        Assert.That(onNear, Is.GreaterThan(10), "ground nearer than the near plane, drawn at its scale");
        // Over the horizon there is no ground: the far point along the ray, finite.
        var sky = eye.Ground(0, 1e4, up);
        Assert.That(double.IsFinite(sky.X + sky.Y + sky.Z), Is.True);
    }

    [Test]
    public void ZoomingAboutTheMouse_KeepsTheGroundUnderIt([Values(15, 30, 70)] double elevationDeg)
    {
        var (camera, site) = Pinned(800);
        Elevate(camera, site, elevationDeg);
        // Below the horizon at 15°, whose line is over the top of the window there.
        foreach (var (px, py) in new[] { (900, 280), (300, 650), (640, 360), (100, 300) })
        {
            var (east, north) = GroundUnder(camera, site, px, py);
            for (int i = 0; i < 6; i++)
            {
                if (i % 3 == 2)
                    camera.ZoomOut(px, py);
                else
                    camera.ZoomIn(px, py);
                camera.HoldSite(site);
                Assert.That(Off(Screen(camera, site, east, north, 0), new Vector2(px, py)), Is.LessThan(1e-3), $"({px}, {py}) zoom {i}");
            }
        }
    }

    [Test]
    public void APan_TakesTheGroundUnderTheDragAlong_AndATurn_KeepsTheGroundInTheMiddle([Values(15, 45)] double elevationDeg)
    {
        var (camera, site) = Pinned();
        Elevate(camera, site, elevationDeg);
        var middle = camera.ViewPortCenter;
        // An off-screen camera has no mouse: a drag is taken about the middle of the window.
        foreach (var (dx, dy) in new[] { (120.0, -40.0), (-200.0, 150.0), (30.0, 260.0) })
        {
            var (east, north) = GroundUnder(camera, site, middle.X + dx, middle.Y + dy);
            camera.WorldOffset_m(dx, dy);
            camera.HoldSite(site);
            Assert.That(Off(Screen(camera, site, east, north, 0), middle), Is.LessThan(1e-3), $"drag ({dx}, {dy})");
        }
        // With the mouse: dragged from one place to another and back, the ground under it goes with it, and back where it was.
        var (ge, gn) = GroundUnder(camera, site, 500, 500);
        var at = camera.CameraWorldPosition;
        camera.SetMouseForTest(560, 420);
        camera.WorldOffset_m(500 - 560, 500 - 420);
        camera.HoldSite(site);
        Assert.That(Off(Screen(camera, site, ge, gn, 0), new Vector2(560, 420)), Is.LessThan(1e-3), "dragged");
        camera.SetMouseForTest(500, 500);
        camera.WorldOffset_m(60, -80);
        camera.HoldSite(site);
        Assert.That(Off(Screen(camera, site, ge, gn, 0), new Vector2(500, 500)), Is.LessThan(1e-3), "and back");
        Assert.That((camera.CameraWorldPosition - at).Length(), Is.LessThan(1e-3));

        var (e0, n0) = GroundUnder(camera, site, middle.X, middle.Y);
        camera.Orbit(160, 25);
        camera.HoldSite(site);
        Assert.That(Off(Screen(camera, site, e0, n0, 0), middle), Is.LessThan(1e-3), "the view turns about the ground in the middle");
        Assert.That(camera.PerspectiveBlend, Is.EqualTo(1).Within(1e-12));
    }

    [Test]
    public void FromStraightOverhead_TheGroundIsAsTheOrthographicView_AndHeightsStillShow()
    {
        var (camera, site) = Pinned();
        Elevate(camera, site, 90);
        Assert.That(ElevationDeg(camera, site), Is.EqualTo(90).Within(1e-4));
        foreach (var (east, north) in GroundPoints.Where(g => Math.Abs(g.North) < 500))
            Assert.That(Off(Screen(camera, site, east, north, 0), Orthographic(camera, site, east, north, 0)), Is.LessThan(1e-3), $"({east}, {north})");
        // A roof 30 m up and 100 m east is drawn a little farther out than its foot: the eye is over the middle.
        double foot = Screen(camera, site, 100, 0, 0).X, roof = Screen(camera, site, 100, 0, 30).X;
        Assert.That(Math.Abs(roof - camera.ViewPortCenter.X), Is.GreaterThan(Math.Abs(foot - camera.ViewPortCenter.X)));
    }

    [Test]
    public void TheSurfacesPerspective_ComesInWithTheZoom_AndStaysExactOnTheWay()
    {
        Assert.That(Camera.SurfaceCloseShare(Camera.SurfacePerspectiveFullM), Is.EqualTo(1));
        Assert.That(Camera.SurfaceCloseShare(Camera.SurfacePerspectiveNoneM), Is.EqualTo(0));
        double last = 0;
        foreach (double viewM in new[] { 1e6, 4e4, 3e4, 2e4, 1.2e4, 8e3, 5e3, 4e3, 400 })
        {
            var (camera, site) = Pinned(viewM);
            double blend = camera.SurfacePerspectiveBlend;
            Assert.That(blend, Is.GreaterThanOrEqualTo(last - 1e-12), $"{viewM} m");
            Assert.That(camera.PerspectiveBlend, Is.EqualTo(blend).Within(1e-12), "the map plane has none on the ground");
            var eye = camera.SurfaceEyeFrom(Centre);
            Assert.That(eye.IsPerspective, Is.EqualTo(blend > 0));
            if (eye.IsPerspective)
            {
                Assert.That(eye.Distance, Is.EqualTo(camera.EyeDistance_m() / blend).Within(1e-6 * eye.Distance), "part way, the eye stands farther off");
                foreach (var (east, north) in GroundPoints.Where(g => OnARay(camera, site, g.East, g.North)))
                {
                    var p = Screen(camera, site, east, north, 0);
                    var q = camera.SurfaceWorldCoordinate(p.X, p.Y)!.Value;
                    Assert.That(Off(camera.ViewCoordinateV2_m(q), Orthographic(camera, site, east, north, 0)), Is.LessThan(1e-3), $"{viewM} m ({east}, {north})");
                }
            }
            last = blend;
        }
        Assert.That(last, Is.EqualTo(1));
    }

    [Test]
    public void FlyingToTheColony_TheProjectionHandsOverSmoothly_AndPickingStaysExact()
    {
        var camera = new Camera(() => new Vector2(1280, 720));
        camera.PinToPositionForTest(7, new StaticPosition(Centre + new Vector3(4e7, -1e7, 0)));
        camera.RenderZoom = 1;
        camera.SetZoomLevel(ZoomFor(2e8));
        camera.SnapView();
        var site = new SurfaceSite(Centre, ColonySurfaceFrame.InWorld(30, 20, 0, 0, 0, R));
        camera.FlyTo(Colony, new StaticPosition(Centre), ZoomFor(400), onSurface: true);
        double lastSurface = camera.SurfacePerspectiveBlend, lastZoom = camera.ZoomLevel;
        int frames = 0, exact = 0;
        const double Dt = 1 / 60.0;
        while (camera.InTransition)
        {
            Assert.That(++frames, Is.LessThan(1000));
            camera.AdvanceView(Dt);
            camera.StepTransition(Dt, id => id == Colony ? (SurfaceSite?)site : null);
            double blend = camera.PerspectiveBlend, surface = camera.SurfacePerspectiveBlend;
            Assert.That(blend, Is.InRange(-1e-12, 1 + 1e-12), $"frame {frames}");
            // It comes in with the zoom, no faster than SurfaceCloseShare's steepest (1.5 over the decade of zoom it takes), and never jumps.
            double byZoom = 1.5 * Math.Abs(Math.Log(camera.ZoomLevel / lastZoom)) / Math.Log(Camera.SurfacePerspectiveNoneM / Camera.SurfacePerspectiveFullM);
            Assert.That(Math.Abs(surface - lastSurface), Is.LessThanOrEqualTo(byZoom + 0.05), $"frame {frames}: the ground's perspective comes in smoothly");
            if (camera.SurfaceEyeFrom(Centre).IsPerspective && View(camera, site.Up).Z > 0.2 && OnARay(camera, site, 20, -30))
            {
                var p = Screen(camera, site, 20, -30, 0);
                var q = camera.SurfaceWorldCoordinate(p.X, p.Y)!.Value;
                Assert.That(Off(camera.ViewCoordinateV2_m(q), Orthographic(camera, site, 20, -30, 0)), Is.LessThan(1e-3), $"frame {frames}");
                exact++;
            }
            (lastSurface, lastZoom) = (surface, camera.ZoomLevel);
        }
        Assert.That(exact, Is.GreaterThan(0), "picked on the ground part way in");
        for (int i = 0; i < 60; i++)
        {
            camera.AdvanceView(Dt);
            camera.HoldSite(site);
        }
        Assert.That(camera.PerspectiveBlend, Is.EqualTo(1).Within(1e-9), "settled on the colony");
        Assert.That(camera.MapPerspectiveBlend, Is.EqualTo(0));
    }

    [Test]
    public void ThePatch_IsDrawnWhereThePerspectivePutsItsGround_CutAtTheNearPlane()
    {
        // Bare ground and its frame, about 350 by 250 m; the camera low over it, close in, so its near part is behind the eye.
        var patch = ColonyGroundPatchBuilder.Build(new ColonyLayoutView(300, 200, new List<ColonyLotView>()));
        var (camera, site) = Pinned(60);
        Elevate(camera, site, 15);
        var eye = camera.SurfaceEyeFrom(Centre);
        var seen = Seen(camera, site);
        var c = camera.SphereOnScreen(Centre).Centre;
        double ppm = Ppm(camera);

        var renderer = new ColonyPatchRenderer();
        renderer.Build(patch, seen, c.X, c.Y, ppm, (0, 0, 1), (180, 120, 90), 1f, textured: false, eye);
        var drawn = renderer.Vertices.ToArray();
        Assert.That(drawn.Length, Is.GreaterThan(3 * renderer.TriangleCount), "split where its ends are seen at scales far apart");
        double nearest = double.PositiveInfinity;
        foreach (var v in drawn)
        {
            Assert.That(float.IsFinite(v.Position.X) && float.IsFinite(v.Position.Y), Is.True);
            var (east, north) = GroundUnder(camera, site, v.Position.X, v.Position.Y);
            // The frame stands 0.4 m high; at its far edge, seen from under 5° over the ground, that is under 10 m along it.
            Assert.That(Math.Abs(east), Is.LessThanOrEqualTo(patch.HalfLengthM + 10), "east");
            Assert.That(Math.Abs(north), Is.LessThanOrEqualTo(patch.HalfWidthM + 10), "north");
            var g = View(camera, site.Frame.OffsetM(east, north, 0));
            nearest = Math.Min(nearest, eye.Distance - (g.Z - eye.Look.Z));
        }
        Assert.That(nearest, Is.GreaterThanOrEqualTo(eye.Distance * Camera.NearPlaneFraction * 0.99), "nothing nearer the eye than its near plane");

        // With no eye it is drawn as before: orthographic.
        var flat = new ColonyPatchRenderer();
        flat.Build(patch, seen, c.X, c.Y, ppm, (0, 0, 1), (180, 120, 90), 1f, textured: false);
        Assert.That(flat.Vertices.Length, Is.EqualTo(3 * flat.TriangleCount));
    }
}
