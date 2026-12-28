using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Zoom to this between things near each other: the camera moves there (<see cref="Camera.FlyTo(int, IPosition, float, bool)"/>,
/// <see cref="CameraPath"/>) instead of jumping, which targets qualify (<see cref="MapZoomTo.MovesSmoothly"/>), and a colony's zoom, on
/// its ground patch (<see cref="MapZoomTo.ColonyGroundZoom"/>). A UI state with no window over a fake galaxy; <see cref="Frame"/> does
/// what the map does with the camera each frame.
/// </summary>
[TestFixture]
[NonParallelizable]
public class CameraTransitionTests
{
    const string Sol = "sol", Alpha = "alpha";
    const double Au = 1.495978707e11, EarthR = 6.371e6, Dt = 1 / 60.0;
    const int Star = 1, Earth = 2, Moon = 3, Mars = 4, City = 5, Town = 6, NoSite = 7, MoonBase = 8, Ship = 9, SunShip = 10, Foreign = 11;
    const int AlphaStar = 21, AlphaPlanet = 22;

    // ---- a colony's zoom ----

    [Test]
    public void AColony_IsZoomedToItsGroundPatch_WithAMargin()
    {
        var state = NewState();
        var system = SystemOf(state);
        var city = system.GetEntity(City)!;
        MapZoomTo.ZoomAndPin(state, City, Sol);

        double spanPx = ColonyGroundPatchBuilder.Build(Layout).SpanM * state.Camera.ZoomLevel / Au;
        Assert.That(spanPx, Is.EqualTo(0.75 * 720).Within(1), "three quarters of the window's shorter side");
        Assert.That(ColonyGroundPatchFade.Alpha(spanPx), Is.EqualTo(1), "the patch is drawn");
        Assert.That(state.Camera.ZoomLevel, Is.LessThan(Camera.MaxZoomLevel));
        Assert.That(state.Camera.PinnedOnSurface, Is.True);
        Assert.That(state.Camera.PinnedEntityGuid, Is.EqualTo(City));
        Assert.That(MapZoomTo.RenderZoomFor(city, system), Is.EqualTo(MapLod.RenderZoom(system.GetEntity(Earth)!)), "it still tilts from its body's render distance");
    }

    [Test]
    public void AColonyWithNoSite_IsZoomedToItsBody_AndOneWithNoLayoutToItsGround()
    {
        var state = NewState();
        var system = SystemOf(state);
        MapZoomTo.ZoomAndPin(state, NoSite, Sol);
        Assert.That(state.Camera.ZoomLevel, Is.EqualTo((float)(MapZoomTo.BodyFull3DFactor * MapLod.RenderZoom(system.GetEntity(Earth)!))));
        Assert.That(state.Camera.PinnedOnSurface, Is.False);
        Assert.That(MapZoomTo.ColonyGroundZoom(system.GetEntity(NoSite)!, system, 720), Is.Null);
        Assert.That(MapZoomTo.ColonyGroundZoom(system.GetEntity(Foreign)!, system, 720),
            Is.EqualTo(0.75 * 720 / MapZoomTo.UnknownColonySpanM * Au).Within(0.01).Percent);
    }

    // ---- which targets it moves to ----

    [TestCase(Earth, City, true)]
    [TestCase(City, Earth, true)]
    [TestCase(City, Town, true)]
    [TestCase(Ship, Earth, true)]
    [TestCase(Ship, City, true)]
    [TestCase(Ship, MoonBase, true)]
    [TestCase(Moon, Earth, true)]
    [TestCase(Earth, Mars, false)]
    [TestCase(City, Mars, false)]
    [TestCase(Earth, Star, false)]
    [TestCase(Star, Mars, false)]
    [TestCase(SunShip, Earth, false)]
    public void ItMovesWithinAnOrbitalWell_AndJumpsBetweenThem(int from, int to, bool smooth)
    {
        var state = NewState();
        MapZoomTo.ZoomAndPin(state, from, Sol);
        // Star: close up, not the whole system on screen.
        if (from == Star)
            state.Camera.SetZoomLevel(1e6f);
        Frame(state);
        MapZoomTo.ZoomAndPin(state, to, Sol);

        Assert.That(state.Camera.InTransition, Is.EqualTo(smooth));
        Assert.That(state.Camera.PinnedEntityGuid, Is.EqualTo(to), "pinned at once either way");
    }

    [Test]
    public void TheStar_IsNoOrbitalWell()
    {
        var system = SystemOf(NewState());
        int? Well(int id) => MapZoomTo.OrbitalWell(system.GetEntity(id)!, system);
        foreach (int id in new[] { Earth, Moon, City, Town, NoSite, MoonBase, Ship })
            Assert.That(Well(id), Is.EqualTo(Earth), $"{id}");
        Assert.That(Well(Mars), Is.EqualTo(Mars));
        Assert.That(Well(SunShip), Is.EqualTo(SunShip));
        Assert.That(Well(Star), Is.Null);
    }

    [Test]
    public void ItMovesToWhatIsNearOnScreen_WithNothingPinned()
    {
        var state = NewState();
        state.Camera.CenterOnPosition(1.45 * Au, 0, 0);
        state.Camera.SetZoomLevel(1e4f);
        Frame(state);
        // 0.05 AU off, in a window 0.128 AU wide.
        MapZoomTo.ZoomAndPin(state, Mars, Sol);
        Assert.That(state.Camera.InTransition, Is.True);

        state.Camera.Unpin();
        state.Camera.CenterOnPosition(1.2 * Au, 0, 0);
        state.Camera.SetZoomLevel(1e4f);
        MapZoomTo.ZoomAndPin(state, Mars, Sol);
        Assert.That(state.Camera.InTransition, Is.False, "0.3 AU off");
    }

    [Test]
    public void ItJumps_ToAnotherSystem_AndBeforeAnyFrameIsDrawn()
    {
        var state = NewState();
        MapZoomTo.ZoomAndPin(state, Earth, Sol);
        MapZoomTo.ZoomAndPin(state, City, Sol);
        Assert.That(state.Camera.InTransition, Is.False, "no frame drawn yet");

        Frame(state);
        MapZoomTo.ZoomAndPin(state, AlphaPlanet, Alpha);
        Assert.That(state.SelectedStarSystemId, Is.EqualTo(Alpha));
        Assert.That(state.Camera.InTransition, Is.False, "another system");

        // The caller may have switched systems itself (the Navigator).
        Frame(state);
        state.SetActiveSystem(Sol);
        MapZoomTo.ZoomAndPin(state, Earth, Sol);
        Assert.That(state.Camera.InTransition, Is.False);
    }

    // ---- the way there ----

    [Test]
    public void ThePath_ZoomsEvenlyInItsLogarithm_AndTheTargetComesInSteadily()
    {
        // Earth 48 px in radius down to a colony at its edge, 1 px a metre and more.
        double from = 48 * Au / EarthR, to = 2 * Au;
        var path = new CameraPath(from, to, 1.75 * EarthR, 720);
        Assert.That(path.ZoomAt(0), Is.EqualTo(from).Within(1e-6).Percent);
        Assert.That(path.ZoomAt(0.5), Is.EqualTo(Math.Sqrt(from * to)).Within(1e-6).Percent);
        Assert.That(path.ZoomAt(1), Is.EqualTo(to).Within(1e-6).Percent);
        Assert.That(path.Seconds, Is.EqualTo(CameraPath.MaxSeconds));
        Assert.That(path.Ease(path.Seconds / 2), Is.EqualTo(0.5).Within(1e-12));

        double last = double.PositiveInfinity;
        for (double e = 0; e <= 1; e += 0.01)
        {
            double px = (1 - path.MoveShareAt(e)) * EarthR * path.ZoomAt(e) / Au;
            Assert.That(px, Is.LessThanOrEqualTo(last), $"{e}");
            last = px;
        }
        // Orthographic before the planet is much bigger than the window.
        for (double e = 0; e <= 1; e += 0.01)
            if (path.HandoffAt(e) < 1)
                Assert.That(path.ZoomAt(e) * EarthR / Au, Is.LessThan(720), $"{e}");
        Assert.That(new CameraPath(1e6, 1.1e6, 1000, 720).Seconds, Is.LessThan(0.5), "a tiny hop is brisk");
    }

    [Test]
    public void BetweenTwoThingsCloseUp_ItPullsBackToSeeBoth()
    {
        double zoom = 1.3 * Au, apartM = 1.0e7;
        var path = new CameraPath(zoom, 2 * zoom, apartM, 720);
        double low = Enumerable.Range(0, 1001).Min(i => path.ZoomAt(i / 1000.0));
        Assert.That(apartM * low / Au, Is.EqualTo(CameraPath.PathShare * 720).Within(1));
        Assert.That(path.ZoomAt(1), Is.EqualTo(2 * zoom).Within(1e-6).Percent);
        double last = 0;
        for (double e = 0; e <= 1; e += 0.001)
        {
            Assert.That(path.MoveShareAt(e), Is.InRange(last - 1e-12, 1));
            last = path.MoveShareAt(e);
        }
        Assert.That(path.MoveShareAt(0), Is.EqualTo(0).Within(1e-12));
        Assert.That(path.MoveShareAt(1), Is.EqualTo(1).Within(1e-12));
    }

    [Test]
    public void FromAPlanetToAColonyOnIt_NothingJumps_AndItLandsOnTheTurningSite()
    {
        var state = NewState();
        var camera = state.Camera;
        MapZoomTo.ZoomAndPin(state, Earth, Sol);
        for (int i = 0; i < 60; i++)
            Frame(state);
        MapZoomTo.ZoomAndPin(state, City, Sol);
        float target = MapZoomTo.TargetZoom(SystemOf(state).GetEntity(City)!, SystemOf(state), camera)!.Value;
        int labels = 0;
        camera.ZoomOccured += (_, _) => labels++;

        float zoom = camera.ZoomLevel;
        double blend = camera.PerspectiveBlend;
        Assert.That(blend, Is.EqualTo(1).Within(1e-9), "it starts from the planet's perspective view");
        var planet = camera.SphereOnScreen(EarthAt);
        int frames = 0;
        while (camera.InTransition)
        {
            Frame(state, spin: 0.002 * ++frames);
            Assert.That(frames, Is.LessThan(100));
            Assert.That(camera.ZoomLevel, Is.GreaterThanOrEqualTo(zoom));
            Assert.That(camera.IsBehindCamera(EarthAt, EarthR), Is.False, $"{frames}: the planet is never behind the eye");
            var now = camera.SphereOnScreen(EarthAt);
            // The planet's drawn scale against the zoom's changes little from frame to frame.
            Assert.That(now.Scale / planet.Scale, Is.InRange(0.8, 1.25), $"{frames}");
            Assert.That(SiteOffPx(camera, 0.002 * frames), Is.LessThan(200), $"{frames}: the site stays in sight");
            (zoom, planet) = (camera.ZoomLevel, now);
        }
        Assert.That(frames * Dt, Is.EqualTo(CameraPath.MaxSeconds).Within(0.1));
        Assert.That(labels, Is.EqualTo(frames), "the labels go with the zoom");
        Assert.That(camera.ZoomLevel, Is.EqualTo(target));
        Assert.That(camera.MapPerspectiveBlend, Is.EqualTo(0), "the planet and the map plane are orthographic on the colony");
        Assert.That(camera.PinnedEntityGuid, Is.EqualTo(City));
        Assert.That(SiteOffPx(camera, 0.002 * frames), Is.LessThan(0.01));

        // No pop on the frame after either.
        Frame(state, spin: 0.002 * frames);
        Assert.That(SiteOffPx(camera, 0.002 * frames), Is.LessThan(0.01));

        // A jump ends the same.
        var snap = NewState();
        MapZoomTo.ZoomAndPin(snap, City, Sol);
        for (int i = 0; i < 60; i++)
            Frame(snap, spin: 0.002 * frames);
        Assert.That(snap.Camera.ZoomLevel, Is.EqualTo(camera.ZoomLevel));
        Assert.That(snap.Camera.PinnedOnSurface, Is.True);
        Assert.That(SiteOffPx(snap.Camera, 0.002 * frames), Is.LessThan(0.01));
    }

    [Test]
    public void BackFromTheColony_ItEndsInThePlanetsPerspectiveView()
    {
        var state = NewState();
        var camera = state.Camera;
        MapZoomTo.ZoomAndPin(state, City, Sol);
        for (int i = 0; i < 60; i++)
            Frame(state);
        double onColony = camera.PerspectiveBlend;
        MapZoomTo.ZoomAndPin(state, Earth, Sol);
        Assert.That(camera.PinnedOnSurface, Is.False);
        Assert.That(camera.MapPerspectiveBlend, Is.EqualTo(0).Within(1e-9), "still the colony's view");
        Assert.That(camera.PerspectiveBlend, Is.EqualTo(onColony).Within(1e-9), "its ground's perspective too");
        var planet = camera.SphereOnScreen(EarthAt);
        for (int i = 0; i < 60; i++)
        {
            Frame(state);
            Assert.That(camera.IsBehindCamera(EarthAt, EarthR), Is.False);
            var now = camera.SphereOnScreen(EarthAt);
            Assert.That(now.Scale / planet.Scale, Is.InRange(0.8, 1.25), $"{i}");
            planet = now;
        }
        Assert.That(camera.InTransition, Is.False);
        Assert.That(camera.PerspectiveBlend, Is.EqualTo(1).Within(1e-9));
        Assert.That(camera.CameraWorldPosition, Is.EqualTo(EarthAt));
    }

    [Test]
    public void ItLandsOnATargetThatMoves()
    {
        var camera = NewCamera();
        var start = new MovingPosition(new Vector3(1 * Au, 0, 0));
        var ship = new MovingPosition(new Vector3(1 * Au + 7e6, 0, 0));
        camera.PinToPositionForTest(1, start);
        camera.SetZoomLevel(1e8f);
        camera.AdvanceView(Dt);
        camera.FlyTo(2, ship, 2e10f, onSurface: false);
        Assert.That((camera.CameraWorldPosition - start.AbsolutePosition).Length(), Is.LessThan(1e-3), "it sets off from where it was");

        double last = double.PositiveInfinity;
        for (int i = 0; camera.InTransition; i++)
        {
            Assert.That(i, Is.LessThan(100));
            // Both go round the star together, and the ship round the planet.
            start.AbsolutePosition += new Vector3(0, 5e5, 0);
            ship.AbsolutePosition += new Vector3(0, 5e5 + 1e4, 0);
            camera.AdvanceView(Dt);
            camera.StepTransition(Dt, _ => null);
            double off = (camera.CameraWorldPosition - ship.AbsolutePosition).Length();
            Assert.That(off, Is.LessThanOrEqualTo(last));
            last = off;
        }
        Assert.That(last, Is.EqualTo(0));
        Assert.That(camera.ZoomLevel, Is.EqualTo(2e10f));
        Assert.That(camera.IsPinnedToEntity, Is.True);
        Assert.That(camera.PinnedEntityGuid, Is.EqualTo(2));
        Assert.That(camera.PinnedOnSurface, Is.False);
    }

    [Test]
    public void AColonyAnywhere_FacesTheViewer_AndStandsUpright([Values(-90, -85, -70, -60, -45, -20, 0, 20, 45, 85, 90)] double lat,
        [Values(0, 90, 180, 270)] double lon, [Values(0, 0.4, 1.7)] double axialTilt)
    {
        for (double spin = 0; spin < 2 * Math.PI; spin += 0.7)
            foreach (var (turn, tip) in new[] { (0.0, 0.0), (400.0, 0.0), (-150.0, 90.0), (200.0, -150.0) })
            {
                var camera = NewCamera();
                camera.PinToPositionForTest(City, new MovingPosition(EarthAt));
                camera.RenderZoom = 1;
                camera.SetZoomLevel((float)Au);
                camera.SnapView();
                camera.Orbit(turn, tip);
                camera.PinnedOnSurface = true;
                camera.FaceSite();
                var frame = ColonySurfaceFrame.InWorld(lat, lon, spin, axialTilt, 0.3, EarthR);
                camera.HoldSite(new SurfaceSite(EarthAt, frame));
                // The map does this every frame: the view is not tipped back.
                camera.ClearFocus();

                var up = AssertUpright(camera, frame);
                Assert.That(Math.Abs(up.X), Is.LessThan(0.26), "near straight up the screen");
                var body = camera.ViewCoordinateV2_m(EarthAt);
                double rPx = EarthR * camera.ZoomLevel / Au;
                Assert.That(body.X + up.X * rPx, Is.EqualTo(640).Within(0.01), "and in the middle of the screen");
                Assert.That(body.Y - up.Y * rPx, Is.EqualTo(360).Within(0.01));

                // The frame the patch is drawn in is this one, east, north and up right-handed.
                var axes = MapFrames.BodyAxesInView(spin, axialTilt, camera.TiltRad, camera.Azimuth, 0.3);
                var drawn = ColonySurfaceFrame.InView(axes, lat, lon, EarthR);
                Assert.That((drawn.Up - up).Length(), Is.LessThan(1e-9));
                Assert.That((Vector3.Cross(drawn.East, drawn.North) - drawn.Up).Length(), Is.LessThan(1e-9), "not mirrored");
            }
    }

    [Test]
    public void ZoomToAColony_SmoothlyOrAtOnce_EndsUpright([Values(City, Town)] int colony, [Values(0, 1, 2, 3, 4, 5, 6)] double spin, [Values] bool smooth)
    {
        var state = NewState();
        if (smooth)
        {
            MapZoomTo.ZoomAndPin(state, Earth, Sol);
            for (int i = 0; i < 60; i++)
                Frame(state, spin);
        }
        MapZoomTo.ZoomAndPin(state, colony, Sol);
        Frame(state, spin);
        Assert.That(state.Camera.InTransition, Is.EqualTo(smooth));
        for (int i = 0; i < 90; i++)
            Frame(state, spin);
        AssertUpright(state.Camera, FrameOf(state, colony, spin));

        // Back at the planet the map has its own view again.
        MapZoomTo.ZoomAndPin(state, Earth, Sol);
        for (int i = 0; i < 90; i++)
            Frame(state, spin);
        Assert.That(state.Camera.UserOrbit.Azimuth, Is.EqualTo(0).Within(1e-9));
        Assert.That(state.Camera.UserOrbit.Tilt, Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void OnTheWayToAColonyAnywhere_ItsSiteStaysInSight([Values(-89, -80, -72, -60, -10, 35, 80)] double lat, [Values(0, 90, 200)] double lon)
    {
        var camera = NewCamera();
        camera.PinToPositionForTest(Earth, new MovingPosition(EarthAt));
        camera.RenderZoom = 48 * Au / EarthR;
        camera.SetZoomLevel((float)camera.RenderZoom);
        camera.SnapView();
        camera.AdvanceView(Dt);
        var frame = ColonySurfaceFrame.InWorld(lat, lon, 0, 0, 0, EarthR);
        camera.FlyTo(City, new MovingPosition(EarthAt), (float)Au, onSurface: true);
        while (camera.InTransition)
        {
            camera.AdvanceView(Dt);
            camera.StepTransition(Dt, id => id == City ? new SurfaceSite(EarthAt, frame) : null);
            var (x, y, _) = MapFrames.WorldToView(frame.Up.X, frame.Up.Y, frame.Up.Z, camera.TiltRad, camera.Azimuth, camera.Roll);
            var (centre, scale) = camera.SphereOnScreen(EarthAt);
            double rPx = EarthR * camera.ZoomLevel / Au * scale;
            Assert.That(centre.X + x * rPx, Is.EqualTo(640).Within(100));
            Assert.That(centre.Y - y * rPx, Is.EqualTo(360).Within(100));
        }
        AssertUpright(camera, frame);
    }

    // ---- pan, turn and unpin at a colony ----

    [Test]
    public void APanAtAColony_Stays_MovesWithTheDrag_AndHoldsTheGroundAsItTurns([Values(City, Town)] int colony, [Values(0, 2, 4)] double spin)
    {
        var state = At(colony, spin);
        var camera = state.Camera;
        var frame = FrameOf(state, colony, spin);
        var corners = new[] { new Vector3(0, 0, 0), new Vector3(200, 0, 0), new Vector3(0, 150, 0), new Vector3(-90, 60, 40) };
        var before = OnScreen(camera, frame, corners[0]);

        // Dragged from the site 30 right and 20 down, then 40 left, a frame between: the ground under the mouse goes with it, pixel for
        // pixel. (In perspective only that ground does: what is nearer or farther moves more or less.)
        camera.SetMouseForTest(670, 380);
        camera.WorldOffset_m(-30, -20);
        Frame(state, spin);
        camera.SetMouseForTest(630, 380);
        camera.WorldOffset_m(40, 0);
        for (int i = 0; i < 30; i++)
            Frame(state, spin);
        var now = OnScreen(camera, frame, corners[0]);
        Assert.That(now.X - before.X, Is.EqualTo(-10).Within(0.05));
        Assert.That(now.Y - before.Y, Is.EqualTo(20).Within(0.05));

        // The body turns: the ground in the middle of the screen stays there.
        var middle = GroundInMiddle(camera, frame);
        double later = spin + 0.05;
        for (int i = 0; i < 5; i++)
            Frame(state, later);
        frame = FrameOf(state, colony, later);
        AssertInMiddle(camera, frame, middle);

        // And a wheel turn keeps what is under the mouse.
        var held = OnScreen(camera, frame, corners[1]);
        camera.ZoomIn((int)held.X, (int)held.Y);
        Frame(state, later);
        var after = OnScreen(camera, frame, corners[1]);
        Assert.That(after.X, Is.EqualTo(held.X).Within(1));
        Assert.That(after.Y, Is.EqualTo(held.Y).Within(1));
    }

    [Test]
    public void ATurnAtAColony_IsAboutTheGroundInTheMiddle_AndNeverTurnsItUpsideDown([Values(City, Town)] int colony,
        [Values(-1, 0, 1)] int right, [Values(-1, 1)] int down)
    {
        var state = At(colony, 1);
        var camera = state.Camera;
        var frame = FrameOf(state, colony, 1);
        camera.WorldOffset_m(120, -80);
        Frame(state, 1);
        var middle = GroundInMiddle(camera, frame);
        var start = camera.UserOrbit;
        for (int i = 0; i < 400; i++)
        {
            Assert.That(camera.Orbit(5 * right, 5 * down), Is.True);
            Frame(state, 1);
            AssertUpright(camera, frame);
            AssertInMiddle(camera, frame, middle);
        }
        Assert.That(camera.UserOrbit, Is.Not.EqualTo(start), "it does turn");
    }

    [Test]
    public void Unpin_LeavesTheCameraWhereItIs([Values(City, Town, Earth, Ship)] int from, [Values] bool panned)
    {
        var state = At(from, 1);
        var camera = state.Camera;
        if (panned)
        {
            camera.WorldOffset_m(100, 40);
            Frame(state, 1);
        }
        bool onGround = camera.PinnedOnSurface;
        var (at, tilt, azimuth, blend) = (camera.CameraWorldPosition, camera.TiltRad, camera.Azimuth, camera.PerspectiveBlend);
        var earth = camera.ViewCoordinateV2_m(EarthAt);

        camera.Unpin();
        Assert.That(camera.IsPinnedToEntity, Is.False);
        Assert.That((camera.CameraWorldPosition - at).Length(), Is.EqualTo(0));
        Assert.That(camera.PerspectiveBlend, Is.EqualTo(blend).Within(1e-9), "no change of projection at once");
        for (int i = 0; i < 60; i++)
            Frame(state, 1);
        Assert.That((camera.CameraWorldPosition - at).Length(), Is.EqualTo(0));
        if (!onGround)
        {
            Assert.That(camera.TiltRad, Is.EqualTo(0), "off a ship or planet the map eases to straight down");
            return;
        }
        Assert.That((camera.TiltRad, camera.Azimuth, camera.MapPerspectiveBlend, camera.PerspectiveBlend), Is.EqualTo((tilt, azimuth, 0.0, blend)),
            "the ground holds still, seen as before");
        Assert.That((camera.ViewCoordinateV2_m(EarthAt) - earth).Length(), Is.LessThan(0.01));

        // Zoomed out, it is the map's own view.
        while (camera.ZoomLevel > 1e5)
        {
            camera.ZoomOut(640, 360);
            Frame(state, 1);
            Assert.That(camera.IsBehindCamera(EarthAt, EarthR), Is.False);
            Assert.That((camera.CameraWorldPosition - at).Length(), Is.LessThan(1));
        }
        for (int i = 0; i < 60; i++)
            Frame(state, 1);
        Assert.That((camera.TiltRad, camera.SurfaceShare), Is.EqualTo((0.0, 0.0)));
        camera.SetZoomLevel(1e10f);
        Frame(state, 1);
        Assert.That(camera.TiltRad, Is.EqualTo(0), "it does not tilt again");
    }

    // The camera on what is zoomed to, at rest.
    static GlobalUIState At(int id, double spin)
    {
        var state = NewState();
        MapZoomTo.ZoomAndPin(state, id, Sol);
        for (int i = 0; i < 60; i++)
            Frame(state, spin);
        return state;
    }

    static ColonySurfaceFrame FrameOf(GlobalUIState state, int colony, double spin)
        => SiteAt(SystemOf(state), ColonyPin.Site(SystemOf(state).GetEntity(colony))!.Value, spin).Frame;

    static Vector3 AssertUpright(Camera camera, ColonySurfaceFrame frame)
    {
        var (x, y, z) = MapFrames.WorldToView(frame.Up.X, frame.Up.Y, frame.Up.Z, camera.TiltRad, camera.Azimuth, camera.Roll);
        Assert.That(z, Is.GreaterThan(Math.Sin(14 * Math.PI / 180)), "the site faces the viewer");
        Assert.That(y, Is.GreaterThanOrEqualTo(0), "and its up is up the screen");
        return new Vector3(x, y, z);
    }

    static void AssertInMiddle(Camera camera, ColonySurfaceFrame frame, Vector3 localM)
    {
        var at = OnScreen(camera, frame, localM);
        Assert.That(at.X, Is.EqualTo(640).Within(0.05));
        Assert.That(at.Y, Is.EqualTo(360).Within(0.05));
    }

    // Where a point of an Earth colony's site is drawn: from the body's centre on screen, seen from the camera's eye over the ground, as
    // the patch is (Camera.SurfaceEyeFrom).
    static Vector2 OnScreen(Camera camera, ColonySurfaceFrame frame, Vector3 localM)
    {
        var at = frame.OffsetM(localM.X, localM.Y, localM.Z);
        var (x, y, z) = MapFrames.WorldToView(at.X, at.Y, at.Z, camera.TiltRad, camera.Azimuth, camera.Roll);
        (x, y) = camera.SurfaceEyeFrom(EarthAt).Seen(new Vector3(x, y, z));
        var body = camera.ViewCoordinateV2_m(EarthAt);
        double ppm = camera.ZoomLevel / Au;
        return new Vector2(body.X + x * ppm, body.Y - y * ppm);
    }

    // The same in the orthographic view, where the ground in the middle of the screen is the same.
    static Vector2 Orthographic(Camera camera, ColonySurfaceFrame frame, Vector3 localM)
    {
        var at = frame.OffsetM(localM.X, localM.Y, localM.Z);
        var (x, y, _) = MapFrames.WorldToView(at.X, at.Y, at.Z, camera.TiltRad, camera.Azimuth, camera.Roll);
        var body = camera.ViewCoordinateV2_m(EarthAt);
        double ppm = camera.ZoomLevel / Au;
        return new Vector2(body.X + x * ppm, body.Y - y * ppm);
    }

    // The point of the site's ground drawn in the middle of the screen.
    static Vector3 GroundInMiddle(Camera camera, ColonySurfaceFrame frame)
    {
        var o = Orthographic(camera, frame, Vector3.Zero);
        var e = Orthographic(camera, frame, new Vector3(100, 0, 0)) - o;
        var n = Orthographic(camera, frame, new Vector3(0, 100, 0)) - o;
        double dx = 640 - o.X, dy = 360 - o.Y, det = e.X * n.Y - e.Y * n.X;
        return new Vector3(100 * (dx * n.Y - dy * n.X) / det, 100 * (e.X * dy - e.Y * dx) / det, 0);
    }

    // ---- the view turns with the colony's planet ----

    // A day in steps of so many hours; at 0.1 h the view passes everything on the way, edge-on to the map's plane too.
    static IEnumerable<double> SpinsOfADay(double start, double stepHours)
    {
        for (double h = stepHours; h < 24 + stepHours / 2; h += stepHours)
            yield return start + h * Math.PI / 12;
    }

    [Test]
    public void AsThePlanetSpins_TheColonyHoldsStillAndUpright([Values(City, Town)] int colony, [Values(0, 2, 4)] double start, [Values(0.1, 1, 6)] double stepHours)
    {
        var state = At(colony, start);
        var camera = state.Camera;
        var seen = InView(camera, FrameOf(state, colony, start));
        foreach (double spin in SpinsOfADay(start, stepHours))
        {
            Frame(state, spin);
            var frame = FrameOf(state, colony, spin);
            Assert.That(AssertUpright(camera, frame).Z, Is.GreaterThan(0));
            AssertSeen(camera, frame, seen);
            AssertInMiddle(camera, frame, Vector3.Zero);
        }
    }

    [Test]
    public void AtAnyLatitudeAndAxialTilt_TheColonyHoldsStill([Values(-90, -80, -52, -35, -14.6, 0, 15, 38, 61, 90)] double lat, [Values(0, 0.4, 1.7)] double axialTilt)
    {
        var camera = NewCamera();
        camera.PinToPositionForTest(City, new MovingPosition(EarthAt));
        camera.RenderZoom = 1;
        camera.PinnedOnSurface = true;
        camera.SetZoomLevel((float)Au);
        camera.SnapView();
        camera.FaceSite();
        ColonySurfaceFrame At(double spin) => ColonySurfaceFrame.InWorld(lat, 30, spin, axialTilt, 0.3, EarthR);
        camera.HoldSite(new SurfaceSite(EarthAt, At(0)));
        var seen = InView(camera, At(0));
        foreach (double spin in SpinsOfADay(0, 0.25))
        {
            camera.HoldSite(new SurfaceSite(EarthAt, At(spin)));
            AssertUpright(camera, At(spin));
            AssertSeen(camera, At(spin), seen);
            AssertInMiddle(camera, At(spin), Vector3.Zero);
        }
    }

    [Test]
    public void ThePlayersTurn_IsKeptFromTheColony_AsThePlanetSpins([Values(City, Town)] int colony, [Values(-300, 0, 250)] double right, [Values(-40, 60)] double down)
    {
        var state = At(colony, 1);
        var camera = state.Camera;
        var facing = InView(camera, FrameOf(state, colony, 1));
        Assert.That(camera.Orbit(right, down), Is.True);
        Frame(state, 1);
        var seen = InView(camera, FrameOf(state, colony, 1));
        Assert.That((seen.North - facing.North).Length(), Is.GreaterThan(0.1), "it turned");
        foreach (double spin in SpinsOfADay(1, 1.5))
        {
            Frame(state, spin);
            AssertUpright(camera, FrameOf(state, colony, spin));
            AssertSeen(camera, FrameOf(state, colony, spin), seen);
        }

        // Turned right round by night it is the same view again, and never upside down on the way.
        const double Night = 4;
        Frame(state, Night);
        seen = InView(camera, FrameOf(state, colony, Night));
        for (int i = 0; i < 100; i++)
        {
            camera.Orbit(2 * Math.PI / Camera.OrbitRadiansPerPixel / 100, 0);
            Frame(state, Night);
            AssertUpright(camera, FrameOf(state, colony, Night));
        }
        AssertSeen(camera, FrameOf(state, colony, Night), seen);
    }

    [Test]
    public void APannedPlace_IsKeptOnTheGround_AsThePlanetSpins([Values(City, Town)] int colony)
    {
        var state = At(colony, 1);
        var camera = state.Camera;
        camera.WorldOffset_m(120, -80);
        Frame(state, 1);
        var corner = new Vector3(200, 150, 0);
        var held = OnScreen(camera, FrameOf(state, colony, 1), corner);
        camera.ZoomIn((int)held.X, (int)held.Y);
        Frame(state, 1);
        var middle = GroundInMiddle(camera, FrameOf(state, colony, 1));
        Assert.That(middle.Length(), Is.GreaterThan(20));
        var seen = InView(camera, FrameOf(state, colony, 1));
        foreach (double spin in SpinsOfADay(1, 0.1))
        {
            Frame(state, spin);
            var frame = FrameOf(state, colony, spin);
            AssertSeen(camera, frame, seen);
            AssertInMiddle(camera, frame, middle);

            // At any hour a drag from the middle goes with the mouse, and back again.
            var before = OnScreen(camera, frame, middle);
            camera.SetMouseForTest(670, 380);
            camera.WorldOffset_m(-30, -20);
            Frame(state, spin);
            var after = OnScreen(camera, frame, middle);
            Assert.That((after.X - before.X, after.Y - before.Y), Is.EqualTo((30.0, 20.0)).Using<(double X, double Y)>(
                (a, b) => Math.Abs(a.X - b.X) < 0.05 && Math.Abs(a.Y - b.Y) < 0.05), $"{spin}");
            camera.SetMouseForTest(640, 360);
            camera.WorldOffset_m(30, 20);
        }
    }

    [Test]
    public void FromFarOut_TheViewStandsStill_AndCloseInAgainItGoesBackToTheColony([Values(City, Town)] int colony, [Values(0.0, 0.05, 2, 4)] double spun)
    {
        var state = At(colony, 1);
        var camera = state.Camera;
        var seen = InView(camera, FrameOf(state, colony, 1));
        while (camera.ZoomLevel * EarthR / Au > 100)
        {
            camera.ZoomOut(640, 360);
            Frame(state, 1);
        }
        var (tilt, azimuth, roll) = (camera.TiltRad, camera.Azimuth, camera.Roll);
        for (int i = 0; i < 40; i++)
            Frame(state, 1 + spun * i / 39);
        Assert.That((camera.TiltRad, camera.Azimuth, camera.Roll), Is.EqualTo((tilt, azimuth, roll)), "the planet turns under it");

        // Zooming in there is no jump: from frame to frame the ground's turn on screen is small, and it ends as it was.
        var last = InView(camera, FrameOf(state, colony, 1 + spun));
        for (int i = 0; i < 90; i++)
        {
            if (i < 10)
                camera.ZoomIn(640, 360);
            Frame(state, 1 + spun);
            var now = InView(camera, FrameOf(state, colony, 1 + spun));
            Assert.That((now.Up - last.Up).Length() + (now.North - last.North).Length(), Is.LessThan(0.6), $"{i}");
            last = now;
        }
        AssertSeen(camera, FrameOf(state, colony, 1 + spun), seen);
        Assert.That(GroundInMiddle(camera, FrameOf(state, colony, 1 + spun)).Length() * camera.ZoomLevel / Au, Is.LessThan(1), "on the colony");
    }

    [Test]
    public void ATransitionToAColonyOnASpinningPlanet_LandsUpright_WithNoJump([Values(City, Town)] int colony, [Values(0, 1, 2, 3, 4, 5, 6)] double start)
    {
        // An hour a real second or so, and more.
        foreach (double perFrame in new[] { 0.004, 0.02 })
        {
            var state = NewState();
            var camera = state.Camera;
            double spin = start;
            MapZoomTo.ZoomAndPin(state, Earth, Sol);
            for (int i = 0; i < 60; i++)
                Frame(state, spin += perFrame);
            MapZoomTo.ZoomAndPin(state, colony, Sol);
            Frame(state, spin += perFrame);
            var last = InView(camera, FrameOf(state, colony, spin));
            while (camera.InTransition)
            {
                Frame(state, spin += perFrame);
                var now = InView(camera, FrameOf(state, colony, spin));
                Assert.That((now.Up - last.Up).Length() + (now.North - last.North).Length(), Is.LessThan(0.35));
                last = now;
            }
            AssertUpright(camera, FrameOf(state, colony, spin));
            for (int i = 0; i < 30; i++)
            {
                Frame(state, spin += perFrame);
                AssertSeen(camera, FrameOf(state, colony, spin), last);
                AssertInMiddle(camera, FrameOf(state, colony, spin), Vector3.Zero);
            }
        }
    }

    [Test]
    public void LeavingASpunColony_NothingJumps_AndTheMapHasItsOwnViewBack([Values(City, Town)] int colony, [Values] bool unpin)
    {
        var state = At(colony, 1);
        var camera = state.Camera;
        const double Later = 3;
        Frame(state, Later);
        Assert.That(Math.Abs(camera.Roll), Is.GreaterThan(0.01), "the axis leans, so the view is rolled");
        var frame = FrameOf(state, colony, Later);
        var seen = InView(camera, frame);
        var corner = new Vector3(200, 150, 0);
        var before = OnScreen(camera, frame, corner);
        if (unpin)
        {
            camera.Unpin();
            for (int i = 0; i < 60; i++)
                Frame(state, Later);
            AssertSeen(camera, frame, seen);
            Assert.That((OnScreen(camera, frame, corner) - before).Length(), Is.LessThan(0.05));
            while (camera.ZoomLevel > 1e5)
                camera.ZoomOut(640, 360);
            for (int i = 0; i < 60; i++)
                Frame(state, Later);
            Assert.That((camera.TiltRad, camera.Azimuth, camera.Roll), Is.EqualTo((0.0, 0.0, 0.0)));
        }
        MapZoomTo.ZoomAndPin(state, Earth, Sol);
        for (int i = 0; i < 90; i++)
            Frame(state, Later);
        Assert.That(camera.UserOrbit.Azimuth, Is.EqualTo(0).Within(1e-9));
        Assert.That(camera.UserOrbit.Tilt, Is.EqualTo(0).Within(1e-9));
        Assert.That(camera.Roll, Is.EqualTo(0));
    }

    [Test]
    public void ARolledView_PlacesAndPicksTheSamePoints()
    {
        var state = At(City, 1);
        var camera = state.Camera;
        Frame(state, 3);
        Assert.That(Math.Abs(camera.Roll), Is.GreaterThan(0.01));
        var (x, y, z) = MapFrames.WorldToView(1, 2, 3, camera.TiltRad, camera.Azimuth, camera.Roll);
        var (wx, wy, wz) = MapFrames.ViewToWorld(x, y, z, camera.TiltRad, camera.Azimuth, camera.Roll);
        Assert.That((new Vector3(wx, wy, wz) - new Vector3(1, 2, 3)).Length(), Is.LessThan(1e-12));

        var world = camera.WorldCoordinate_m(900, 200);
        var screen = camera.ViewCoordinateV2_m(world);
        Assert.That((screen - new Vector2(900, 200)).Length(), Is.LessThan(0.01));
        // Orbit lines go by the matrix, icons by the projection.
        var (dx, dy) = camera.PlaneToScreen(3 * camera.ZoomLevel, 4 * camera.ZoomLevel);
        var line = camera.GetZoomMatrix().TransformD(3, 4);
        var flipped = camera.GetZoomMatrixFlippedY().TransformD(3, -4);
        Assert.That((line.X / dx, line.Y / dy), Is.EqualTo((1.0, 1.0)).Using<(double X, double Y)>((a, b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) < 1e-6));
        Assert.That((flipped.X / dx, flipped.Y / dy), Is.EqualTo((1.0, 1.0)).Using<(double X, double Y)>((a, b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) < 1e-6));
    }

    // The site's up, east and north on screen (X right, Y up the screen, Z toward the viewer).
    static ColonySurfaceFrame InView(Camera camera, ColonySurfaceFrame frame)
    {
        Vector3 View(Vector3 v)
        {
            var (x, y, z) = MapFrames.WorldToView(v.X, v.Y, v.Z, camera.TiltRad, camera.Azimuth, camera.Roll);
            return new Vector3(x, y, z);
        }
        return new ColonySurfaceFrame(View(frame.Up), View(frame.East), View(frame.North), frame.RadiusM);
    }

    static void AssertSeen(Camera camera, ColonySurfaceFrame frame, ColonySurfaceFrame seen)
    {
        var now = InView(camera, frame);
        // The view is kept a few millionths of a radian off edge-on to the map's plane.
        Assert.That((now.Up - seen.Up).Length(), Is.LessThan(1e-5), "up");
        Assert.That((now.East - seen.East).Length(), Is.LessThan(1e-5), "east");
        Assert.That((now.North - seen.North).Length(), Is.LessThan(1e-5), "north");
    }

    // ---- the player takes over ----

    static readonly (string Name, Action<Camera> Do)[] Inputs =
    {
        ("pan", c => c.WorldOffset_m(20, 10)),
        ("wheel in", c => c.ZoomIn(640, 360)),
        ("wheel out", c => c.ZoomOut(640, 360)),
        ("turn", c => c.Orbit(5, 0)),
        ("unpin", c => c.Unpin()),
        ("set zoom", c => c.SetZoomLevel(c.ZoomLevel)),
    };

    [Test]
    public void ThePlayersInput_EndsItAtOnce_WhereItIs([Range(0, 5)] int input, [Values(Town, Earth)] int target)
    {
        var state = NewState();
        var camera = state.Camera;
        MapZoomTo.ZoomAndPin(state, Ship, Sol);
        for (int i = 0; i < 60; i++)
            Frame(state);
        MapZoomTo.ZoomAndPin(state, target, Sol);
        for (int i = 0; i < 12; i++)
            Frame(state);
        Assert.That(camera.InTransition, Is.True);
        var before = camera.CameraWorldPosition;
        double pixelM = Au / camera.ZoomLevel;

        var (name, act) = Inputs[input];
        act(camera);
        Assert.That(camera.InTransition, Is.False, name);
        var after = camera.CameraWorldPosition;
        Assert.That((after - before).Length() / pixelM, Is.LessThan(100), $"{name}: no jump");
        float zoom = camera.ZoomLevel;
        for (int i = 0; i < 30; i++)
            Frame(state);
        Assert.That(camera.ZoomLevel, Is.EqualTo(zoom), $"{name}: the zoom is the player's");
        Assert.That((camera.CameraWorldPosition - after).Length() / pixelM, Is.LessThan(0.01), $"{name}: and so is the place");
        Assert.That(camera.IsPinnedToEntity, Is.EqualTo(name != "unpin"));

        if (name == "unpin")
            return;
        // A drag goes on from there.
        camera.WorldOffset_m(50, 0);
        Frame(state);
        Assert.That((camera.CameraWorldPosition - after).Length() * camera.ZoomLevel / Au, Is.GreaterThan(40));
    }

    [Test]
    public void ANewTarget_TakesOverFromWhereItIs_AndAPlainPinJumps()
    {
        var state = NewState();
        var camera = state.Camera;
        MapZoomTo.ZoomAndPin(state, Earth, Sol);
        for (int i = 0; i < 60; i++)
            Frame(state);
        MapZoomTo.ZoomAndPin(state, City, Sol);
        for (int i = 0; i < 15; i++)
            Frame(state);
        var (at, zoom, share) = (camera.CameraWorldPosition, camera.ZoomLevel, camera.SurfaceShare);

        MapZoomTo.ZoomAndPin(state, Moon, Sol);
        Assert.That(camera.InTransition, Is.True);
        Assert.That((camera.CameraWorldPosition - at).Length(), Is.LessThan(1e-3));
        Assert.That(camera.ZoomLevel, Is.EqualTo(zoom));
        Assert.That(camera.SurfaceShare, Is.EqualTo(share).Within(1e-9));
        for (int i = 0; i < 60; i++)
            Frame(state);
        Assert.That(camera.InTransition, Is.False);
        Assert.That(camera.PinnedEntityGuid, Is.EqualTo(Moon));
        Assert.That(camera.SurfaceShare, Is.EqualTo(0));

        MapZoomTo.ZoomAndPin(state, Earth, Sol);
        Frame(state);
        camera.PinToEntity(Ship, Sol, state);
        Assert.That(camera.InTransition, Is.False);
        Assert.That(camera._camWorldPos_m, Is.EqualTo(Vector3.Zero));
    }

    [Test]
    public void SwitchingSystemOnTheWay_KeepsWhereItWasGoing()
    {
        var state = NewState();
        MapZoomTo.ZoomAndPin(state, Moon, Sol);
        Frame(state);
        MapZoomTo.ZoomAndPin(state, Earth, Sol);
        Frame(state);
        state.SetActiveSystem(Alpha);
        Assert.That(state.Camera.InTransition, Is.False);
        state.SetActiveSystem(Sol);
        Assert.That(state.Camera.PinnedEntityGuid, Is.EqualTo(Earth));
        Assert.That(state.Camera.CameraWorldPosition, Is.EqualTo(EarthAt));
        Assert.That(state.Camera.ZoomLevel, Is.EqualTo((float)(MapZoomTo.BodyFull3DFactor * MapLod.RenderZoom(SystemOf(state).GetEntity(Earth)!))));
    }

    // ---- the fakes ----

    static readonly Vector3 EarthAt = new(Au, 0, 0);

    static readonly ColonyLayoutView Layout = new(600, 300, new List<ColonyLotView>());

    // What SystemMapRendering does with the camera each frame, the body turned by spin (radians).
    static void Frame(GlobalUIState state, double spin = 0)
    {
        var camera = state.Camera;
        var system = SystemOf(state);
        SurfaceSite? SiteOf(int id) => ColonyPin.Site(system.GetEntity(id)) is { } s ? SiteAt(system, s, spin) : null;
        var pinned = camera.IsPinnedToEntity ? system.GetEntity(camera.PinnedEntityGuid) : null;
        camera.RenderZoom = pinned == null ? 0 : MapZoomTo.RenderZoomFor(pinned, system) ?? 0;
        camera.AdvanceView(Dt);
        var site = pinned == null ? null : SiteOf(pinned.Id);
        camera.PinnedOnSurface = site != null;
        if (!camera.StepTransition(Dt, SiteOf) && site is { } at)
            camera.HoldSite(at);
    }

    static SurfaceSite SiteAt(IClientSystem system, (int BodyId, double LatDeg, double LonDeg) s, double spin)
    {
        var body = system.GetEntity(s.BodyId)!;
        var p = body.GetView<PositionView>()!.AbsolutePosition;
        double r = body.GetView<MassVolumeView>()!.RadiusMetres;
        return new SurfaceSite(new Vector3(p.X, p.Y, p.Z), ColonySurfaceFrame.InWorld(s.LatDeg, s.LonDeg, spin, 0.4, 0, r));
    }

    // How far from the middle of the screen the city's site is drawn, pixels.
    static double SiteOffPx(Camera camera, double spin)
    {
        var up = ColonySurfaceFrame.InWorld(CityLat, CityLon, spin, 0.4, 0, EarthR).Up;
        var (x, y, _) = MapFrames.WorldToView(up.X, up.Y, up.Z, camera.TiltRad, camera.Azimuth, camera.Roll);
        var (centre, scale) = camera.SphereOnScreen(EarthAt);
        double rPx = EarthR * camera.ZoomLevel / Au * scale;
        return Math.Sqrt(Math.Pow(centre.X + x * rPx - 640, 2) + Math.Pow(centre.Y - y * rPx - 360, 2));
    }

    const double CityLat = 35, CityLon = 80;

    sealed class MovingPosition(Vector3 at) : IPosition
    {
        public Vector3 AbsolutePosition { get; set; } = at;
        public Vector3 RelativePosition => AbsolutePosition;
    }

    static Camera NewCamera() => new(() => new Vector2(1280, 720));

    static IClientSystem SystemOf(GlobalUIState state) => state.GameClient!.Galaxy.GetSystem(state.SelectedStarSystemId)!;

    static GlobalUIState NewState()
    {
        var state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(GlobalUIState).GetField("_savedCameraStates", Hidden)!.SetValue(state, new Dictionary<string, CameraState>());
        var galaxy = Fake<IClientGalaxy>.Of(new()
        {
            ["get_Time"] = _ => new TimeState(default, false, false, TimeSpan.FromHours(1), TimeSpan.FromSeconds(1)),
            ["GetSystem"] = a => Systems.GetValueOrDefault((string)a![0]!),
        });
        typeof(GlobalUIState).GetProperty("GameClient", Hidden)!.SetValue(state, Fake<IGameClient>.Of(new()
        {
            ["get_Galaxy"] = _ => galaxy,
            ["SetSystemFocusAsync"] = _ => System.Threading.Tasks.Task.CompletedTask,
        }));
        state.Camera = NewCamera();
        state.SetActiveSystem(Sol);
        return state;
    }

    static readonly Dictionary<string, IClientSystem> Systems = new()
    {
        [Sol] = new FakeSystem(Sol,
            Entity(Star, BodyKind.Star, 0, 0, null, 7e8),
            Entity(Earth, BodyKind.Planet, Au, 0, Star, EarthR),
            Entity(Moon, BodyKind.Moon, Au + 3.84e8, 0, Earth, 1.737e6),
            Entity(Mars, BodyKind.Planet, 1.5 * Au, 0, Star, 3.39e6),
            Entity(City, BodyKind.Colony, Au, 0, Earth, 0, new ColonyView(1000, Earth) { SiteLatitudeDeg = CityLat, SiteLongitudeDeg = CityLon }, Layout),
            Entity(Town, BodyKind.Colony, Au, 0, Earth, 0, new ColonyView(1000, Earth) { SiteLatitudeDeg = -10, SiteLongitudeDeg = 200 }, Layout),
            Entity(NoSite, BodyKind.Colony, Au, 0, Earth, 0, new ColonyView(1000, Earth)),
            Entity(Foreign, BodyKind.Colony, Au, 0, Earth, 0, new ColonyView(1000, Earth) { SiteLatitudeDeg = 5, SiteLongitudeDeg = 5 }),
            Entity(MoonBase, BodyKind.Colony, Au + 3.84e8, 0, Moon, 0, new ColonyView(10, Moon) { SiteLatitudeDeg = 0, SiteLongitudeDeg = 0 }, Layout),
            Entity(Ship, BodyKind.Ship, Au, 7e6, Earth, 0, ShipLook()),
            Entity(SunShip, BodyKind.Ship, 0, 0.7 * Au, Star, 0)),
        [Alpha] = new FakeSystem(Alpha,
            Entity(AlphaStar, BodyKind.Star, 0, 0, null, 7e8),
            Entity(AlphaPlanet, BodyKind.Planet, Au, 0, AlphaStar, 6e6)),
    };

    // A hull 50 m long.
    static IComponentView ShipLook()
    {
        var ship = (ShipView)RuntimeHelpers.GetUninitializedObject(typeof(ShipView));
        typeof(ShipView).GetProperty(nameof(ShipView.HullOutlineM))!.SetValue(ship, new double[] { -25, -5, 25, 0, -25, 5 });
        return ship;
    }

    static EntitySnapshot Entity(int id, BodyKind kind, double x, double y, int? parentId, double radiusM, params IComponentView[] extra)
    {
        var views = new List<IComponentView> { new PositionView(new Vec3(x, y, 0), new Vec3(0, 0, 0), parentId) };
        if (radiusM > 0)
            views.Add(new MassVolumeView(1, radiusM, 1));
        if (kind is BodyKind.Planet or BodyKind.Moon)
            views.Add((IComponentView)RuntimeHelpers.GetUninitializedObject(typeof(BodyView)));
        views.AddRange(extra);
        return new EntitySnapshot { Id = id, Kind = kind, Views = views };
    }

    sealed class FakeSystem(string id, params EntitySnapshot[] entities) : IClientSystem
    {
        readonly Dictionary<int, EntitySnapshot> _entities = entities.ToDictionary(e => e.Id);
        public string SystemId => id;
        public string Name => id;
        public DateTime DateTime => default;
        public IReadOnlyCollection<EntitySnapshot> Entities => _entities.Values;
        public EntitySnapshot? GetEntity(int entityId) => _entities.GetValueOrDefault(entityId);
        public int Version => 1;
    }

    /// <summary>An interface with only the named members, the rest throwing.</summary>
    public class Fake<T> : DispatchProxy where T : class
    {
        Dictionary<string, Func<object?[]?, object?>> _members = null!;
        public static T Of(Dictionary<string, Func<object?[]?, object?>> members)
        {
            var fake = Create<T, Fake<T>>();
            ((Fake<T>)(object)fake)._members = members;
            return fake;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
            => _members.TryGetValue(method!.Name, out var member) ? member(args) : throw new NotSupportedException(method.Name);
    }
}
