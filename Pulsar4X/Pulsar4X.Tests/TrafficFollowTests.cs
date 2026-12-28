using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Camera follow 1222: the "Follow Drop Pod / Shuttle" button and the camera riding on the vehicle
/// (<see cref="TrafficFollowController"/>), and the places the traffic layer gives it (<see cref="PlanetaryTrafficLayer.FromFrame"/>).
/// </summary>
[TestFixture]
public class TrafficFollowTests
{
    const int Ship = 10, Colony = 20, Planet = 30, OtherShip = 11, OtherColony = 21;
    const double Dt = 1.0 / 60;

    static readonly Vector3 PlanetAt = new(1.5e11, 2e10, 0);
    static readonly Vector3 ShipAt = PlanetAt + new Vector3(6.8e6, 0, 0);

    static TrafficVehicle Pod(int index, double progress, Vector3 offset, bool arrived = false, bool shown = true, int stream = 0, int ship = Ship)
        => new(new TrafficVehicleKey(TrafficVehicleKind.DropPod, ship, stream, index), Planet, offset, progress, arrived, shown, Colony, Planet, 5e5);

    // A colony Spaceport's ferry: one vehicle from the pad to the ship and back (stitched shuttle flight 1223), anchored on the ship.
    static TrafficVehicle Ferry(int index, double progress, Vector3 offset, bool arrived = false)
        => new(new TrafficVehicleKey(TrafficVehicleKind.Shuttle, Ship, -1, index), Ship, offset, progress, arrived, true, Colony, Planet, 0);

    static TrafficVehicle Shuttle(int index, double progress, Vector3 offset, int ship = Ship, int partner = OtherShip)
        => new(new TrafficVehicleKey(TrafficVehicleKind.Shuttle, ship, 0, index), ship, offset, progress, progress >= CargoShuttle.VisitorArriveShare,
            true, partner, -1, 0);

    // The world: the planet and two ships, positions that can move.
    sealed class World
    {
        public readonly Dictionary<int, Vector3> At = new() { [Planet] = PlanetAt, [Ship] = ShipAt, [OtherShip] = ShipAt + new Vector3(500, 0, 0) };
        public Vector3? Anchor(int id) => At.TryGetValue(id, out var v) ? v : null;
    }

    // A camera pinned to the ship, zoomed in on it.
    static FollowCamera OnShip(Vector3? world = null, double zoom = 2e9, int pans = 0)
        => new(world ?? ShipAt, zoom, Ship, pans);

    static readonly int[] ShipFocus = { Ship };

    // Runs the follow for seconds, feeding its commands back as the camera; returns the last camera.
    static FollowCamera Run(TrafficFollowController follow, FollowCamera camera, double seconds, Func<IReadOnlyList<TrafficVehicle>> live, World world)
    {
        for (double t = 0; t < seconds; t += Dt)
        {
            if (follow.Step(Dt, camera, live(), world.Anchor) is { } c)
                camera = camera with { WorldM = c.WorldM, Zoom = c.Zoom ?? camera.Zoom };
        }
        return camera;
    }

    static void Near(Vector3 actual, Vector3 expected, double tolerance, string because)
        => Assert.That((actual - expected).Length(), Is.LessThan(tolerance), because);

    // ---- discovery: what the button offers ----

    [Test]
    public void Offer_NoVehicles_HidesTheButton()
    {
        Assert.That(TrafficFollowController.Offer(Array.Empty<TrafficVehicle>(), ShipFocus), Is.Null);
    }

    [Test]
    public void Offer_PrefersDropPods_ThenShuttles_AndFerriesAreShuttles()
    {
        var shuttle = Shuttle(0, 0.3, Vector3.Zero);
        var ferry = Ferry(0, 0.1, Vector3.Zero);
        var pod = Pod(0, 0.7, Vector3.Zero);
        Assert.That(TrafficFollowController.Offer(new[] { shuttle, ferry, pod }, ShipFocus)?.Key, Is.EqualTo(pod.Key));
        Assert.That(TrafficFollowController.Offer(new[] { shuttle, ferry }, ShipFocus)?.Key, Is.EqualTo(ferry.Key), "the longest ride left");
        Assert.That(TrafficFollowController.Offer(new[] { shuttle }, ShipFocus)?.Key, Is.EqualTo(shuttle.Key));
        Assert.That(TrafficFollowController.FollowLabel(TrafficVehicleKind.DropPod), Is.EqualTo("Follow Drop Pod"));
        Assert.That(TrafficFollowController.FollowLabel(TrafficVehicleKind.Shuttle), Is.EqualTo("Follow Shuttle"));
    }

    [Test]
    public void Offer_OfAKind_TakesTheLongestRideLeft_AndNeverOneThatIsDown()
    {
        var live = new[] { Pod(0, 0.97, Vector3.Zero, arrived: true), Pod(1, 0.6, Vector3.Zero), Pod(2, 0.2, Vector3.Zero) };
        Assert.That(TrafficFollowController.Offer(live, ShipFocus)?.Key.Index, Is.EqualTo(2));
        Assert.That(TrafficFollowController.Offer(new[] { live[0] }, ShipFocus), Is.Null, "only a landed pod: no button");
    }

    [Test]
    public void Offer_OnlyForTransfersTheFocusIsPartOf()
    {
        var pod = Pod(0, 0.3, Vector3.Zero);
        Assert.That(TrafficFollowController.Offer(new[] { pod }, new[] { Colony }), Is.Not.Null, "watching the colony");
        Assert.That(TrafficFollowController.Offer(new[] { pod }, new[] { Planet }), Is.Not.Null, "watching the planet");
        Assert.That(TrafficFollowController.Offer(new[] { pod }, new[] { OtherShip, OtherColony }), Is.Null, "another ship's transfer");
        Assert.That(TrafficFollowController.Offer(new[] { pod }, Array.Empty<int>()), Is.Null, "nothing watched");
    }

    // ---- following: easing on, then riding with it ----

    [Test]
    public void Follow_EasesOnto_ThenTracksTheVehicle_AsItAndItsPlanetMove()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var offset = new Vector3(3e6, 4e6, 0);
        var pod = Pod(0, 0.2, offset);
        var camera = OnShip();
        follow.Start(pod, ShipFocus, "sol", camera, world.Anchor);
        Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Following));

        // The first frame barely moves (eased, no snap).
        var first = follow.Step(Dt, camera, new[] { pod }, world.Anchor)!.Value;
        Assert.That((first.WorldM - ShipAt).Length(), Is.LessThan(0.01 * (PlanetAt + offset - ShipAt).Length()), "no snap");
        camera = camera with { WorldM = first.WorldM, Zoom = first.Zoom ?? camera.Zoom };

        camera = Run(follow, camera, follow.EaseSeconds + 0.1, () => new[] { pod }, world);
        Near(camera.WorldM, PlanetAt + offset, 1, "on the pod once eased");
        Assert.That(camera.Zoom, Is.EqualTo(pod.FollowZoom).Within(1e-6 * pod.FollowZoom), "at the follow zoom");

        // The planet moves on its orbit and the pod falls: the camera stays on it.
        world.At[Planet] = PlanetAt + new Vector3(1e8, -2e7, 0);
        var lower = pod with { OffsetM = new Vector3(1e6, 2e6, 0), Progress = 0.5 };
        var c = follow.Step(Dt, camera, new[] { lower }, world.Anchor)!.Value;
        Near(c.WorldM, world.At[Planet] + lower.OffsetM, 1, "tracks the live position");
        Assert.That(c.Zoom, Is.Null, "the zoom is the player's once eased");
    }

    // Playtest 1223: while the camera follows a ship's shuttle, that ship does not draw its shuttles' far ends in to the screen's
    // edge (ShipIcon.ShuttlesFollowed), which moves with the camera. Only that ship, only a shuttle, only while it is followed.
    [Test]
    public void FollowsShuttlesOf_OnlyTheShipWhoseShuttleIsFollowed_WhileFollowedOrLingering()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        Assert.That(follow.FollowsShuttlesOf(Ship), Is.False, "idle");

        var shuttle = Shuttle(1, 0.1, new Vector3(50, 0, 0));
        follow.Start(shuttle, ShipFocus, "sol", OnShip(), world.Anchor);
        Assert.That(follow.FollowsShuttlesOf(Ship), Is.True, "its ship's shuttles are not clamped to the screen");
        Assert.That(follow.FollowsShuttlesOf(OtherShip), Is.False, "another ship's are");

        // Docked: the camera lingers there, still on it.
        var docked = shuttle with { Progress = 0.5, Arrived = true };
        follow.Step(Dt, OnShip(), new[] { docked }, world.Anchor);
        Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Lingering));
        Assert.That(follow.FollowsShuttlesOf(Ship), Is.True);

        follow.Back(OnShip(), world.Anchor);
        Assert.That(follow.FollowsShuttlesOf(Ship), Is.False, "going back: clamped again");
        follow.Release();
        Assert.That(follow.FollowsShuttlesOf(Ship), Is.False, "let go");

        follow.Start(Pod(0, 0.2, new Vector3(3e6, 4e6, 0)), ShipFocus, "sol", OnShip(), world.Anchor);
        Assert.That(follow.FollowsShuttlesOf(Ship), Is.False, "a drop pod followed: the ship's shuttles stay clamped");
    }

    // With no screen frame (followed), a Spaceport shuttle's far end runs to the planet; with one, it is drawn in to the screen's edge.
    [Test]
    public void AFollowedShipsVisitors_FlyToThePlanet_NotTheScreenEdge()
    {
        var screen = new CargoShuttle.ScreenFrame(640, 360, 0, 0.5, 0, 1280, 720);
        var clamped = new List<CargoShuttle.PlacedShuttle>();
        var followed = new List<CargoShuttle.PlacedShuttle>();
        // A planet 1,000 km off to port (radius 600 km), the shuttle on its way in (phase near 0: near the far end).
        CargoShuttle.AddVisitors(new ModelMeshBuilder(), new List<Pulsar4X.Api.DockingPoint>(), false, 0.001, 1, 1, 0, 1e6, 6e5, 5, screen, clamped);
        CargoShuttle.AddVisitors(new ModelMeshBuilder(), new List<Pulsar4X.Api.DockingPoint>(), false, 0.001, 1, 1, 0, 1e6, 6e5, 5, null, followed);
        Assert.That(clamped, Has.Count.EqualTo(1));
        Assert.That(followed, Has.Count.EqualTo(1));
        Assert.That(clamped[0].At.Y, Is.LessThan(2000), "clamped: just off the screen's edge, a few hundred metres out");
        Assert.That(followed[0].At.Y, Is.GreaterThan(3e5), "followed: out toward the planet's surface");
    }

    [Test]
    public void Follow_ZoomingOut_ZoomsBeforeItMoves()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var pod = Pod(0, 0.2, new Vector3(3e6, 4e6, 0));
        var camera = OnShip(zoom: 1e10);
        follow.Start(pod, ShipFocus, "sol", camera, world.Anchor);
        camera = Run(follow, camera, 0.35 * follow.EaseSeconds, () => new[] { pod }, world);
        Assert.That(camera.Zoom, Is.LessThan(1e10 / 5), "well on its way out");
        Assert.That((camera.WorldM - ShipAt).Length(), Is.LessThan(0.05 * (PlanetAt + pod.OffsetM - ShipAt).Length()), "has hardly moved");
    }

    [Test]
    public void Follow_AShuttle_KeepsTheZoom()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var shuttle = Shuttle(0, 0.2, new Vector3(120, -40, 0));
        var camera = OnShip(zoom: 2e9);
        follow.Start(shuttle, ShipFocus, "sol", camera, world.Anchor);
        camera = Run(follow, camera, TrafficFollowController.TransitionSeconds + 0.1, () => new[] { shuttle }, world);
        Near(camera.WorldM, ShipAt + shuttle.OffsetM, 1e-3, "on the shuttle");
        Assert.That(camera.Zoom, Is.EqualTo(2e9));
    }

    [Test]
    public void Follow_PlayerZooms_TheFollowStopsDrivingTheZoom()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var pod = Pod(0, 0.2, new Vector3(3e6, 4e6, 0));
        var camera = OnShip();
        follow.Start(pod, ShipFocus, "sol", camera, world.Anchor);
        var c = follow.Step(Dt, camera, new[] { pod }, world.Anchor)!.Value;
        camera = camera with { WorldM = c.WorldM, Zoom = c.Zoom!.Value * 1.25 };
        c = follow.Step(Dt, camera, new[] { pod }, world.Anchor)!.Value;
        Assert.That(c.Zoom, Is.Null, "left to the player");
        camera = Run(follow, camera with { WorldM = c.WorldM }, follow.EaseSeconds, () => new[] { pod }, world);
        Near(camera.WorldM, PlanetAt + pod.OffsetM, 1, "still lands on the pod");
    }

    // ---- the offsets put the vehicle in the middle of the screen ----

    [TestCase(0.0, 0.0)]
    [TestCase(300.0, -40.0)]
    public void LookingAtAFramePoint_PutsItInTheMiddleOfTheScreen(double dragX, double dragY)
    {
        var camera = new Camera(() => new Vector2(1280, 720));
        camera.SetPinnedForTest(true);
        camera.RenderZoom = 1;
        camera.SetZoomLevel(4e5f);
        camera.SnapView();
        camera.Orbit(dragX, dragY);
        double radiusM = 6.371e6;
        var v = new Vector3(0.4, -0.7, 0.3);

        v *= 1.5 / v.Length();
        camera.LookAt(PlanetAt + PlanetaryTrafficLayer.FromFrame(camera, v, radiusM), PlanetAt, radiusM);

        var (centre, scale) = camera.SphereOnScreen(PlanetAt);
        var frame = new PlanetFrame(centre.X, centre.Y, Distance.MToAU(radiusM) * camera.ZoomLevel * scale, default);
        var drawn = frame.ToScreen(v);
        Assert.That(drawn.X, Is.EqualTo(640).Within(0.5), "x");
        Assert.That(drawn.Y, Is.EqualTo(360).Within(0.5), "y");
    }

    [Test]
    public void FollowZoom_ShowsThePlanetAtTheFollowRadius()
    {
        double radiusM = 3.39e6;
        double zoom = PlanetaryTrafficLayer.FollowZoom(radiusM);
        Assert.That(Distance.MToAU(radiusM) * zoom, Is.EqualTo(TrafficFollowController.FollowBodyRadiusPx).Within(1e-6));
        Assert.That(PlanetaryTrafficLayer.FollowZoom(0), Is.EqualTo(0));
    }

    // ---- Next ----

    [Test]
    public void Next_CyclesThroughTheWatchedTransfers_InKeyOrder_AndRound()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var live = new List<TrafficVehicle>
        {
            Pod(0, 0.8, new Vector3(1, 0, 0)), Pod(1, 0.5, new Vector3(2, 0, 0)), Pod(2, 0.97, new Vector3(3, 0, 0), arrived: true),
            Ferry(0, 0.3, new Vector3(4, 0, 0)), Pod(0, 0.5, new Vector3(5, 0, 0), ship: OtherShip) with { PartnerId = OtherColony, PlanetId = -1 },
        };
        var camera = OnShip();
        follow.Start(live[0], ShipFocus, "sol", camera, world.Anchor);
        var seen = new List<TrafficVehicleKey>();
        for (int i = 0; i < 4; i++)
        {
            Assert.That(follow.Next(live, camera, world.Anchor), Is.True);
            seen.Add(follow.Target!.Value);
        }
        Assert.That(seen.Select(k => (k.Kind, k.Index)), Is.EqualTo(new[]
        {
            (TrafficVehicleKind.DropPod, 1), (TrafficVehicleKind.Shuttle, 0), (TrafficVehicleKind.DropPod, 0), (TrafficVehicleKind.DropPod, 1),
        }), "pod 1, the ferry, round to pod 0; the landed pod and the other ship's are skipped");
        Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Following));
    }

    [Test]
    public void Next_WithNoOther_Stays()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var pod = Pod(0, 0.4, Vector3.Zero);
        follow.Start(pod, ShipFocus, "sol", OnShip(), world.Anchor);
        Assert.That(follow.Next(new[] { pod }, OnShip(), world.Anchor), Is.False);
        Assert.That(follow.Target, Is.EqualTo(pod.Key));
    }

    // ---- end of the trip ----

    [Test]
    public void Touchdown_Lingers_ThenHandsOverToThePodClosestBehind()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var site = new Vector3(2e6, 5e6, 0);
        var lead = Pod(0, 0.9, site);
        var behind = Pod(1, 0.7, new Vector3(3e6, 5.5e6, 0));
        var last = Pod(2, 0.3, new Vector3(5e6, 6e6, 0));
        var camera = Run(follow, OnShip(), 0, () => Array.Empty<TrafficVehicle>(), world);
        follow.Start(lead, ShipFocus, "sol", camera, world.Anchor);
        camera = Run(follow, camera, follow.EaseSeconds + 0.1, () => new[] { lead, behind, last }, world);

        var down = lead with { Progress = 0.97, Arrived = true };
        camera = Run(follow, camera, 0.5 * TrafficFollowController.LingerSeconds, () => new[] { down, behind, last }, world);
        Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Lingering));
        Near(camera.WorldM, PlanetAt + site, 1, "stays on the touchdown");

        // The pod fades out; the camera still stays where it came down until the linger is over.
        camera = Run(follow, camera, 0.4 * TrafficFollowController.LingerSeconds, () => new[] { behind, last }, world);
        Near(camera.WorldM, PlanetAt + site, 1, "lingers on the site");
        camera = Run(follow, camera, 0.2 * TrafficFollowController.LingerSeconds, () => new[] { behind, last }, world);
        Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Following));
        Assert.That(follow.Target, Is.EqualTo(behind.Key), "the next one down");

        camera = Run(follow, camera, TrafficFollowController.TransitionSeconds + 0.1, () => new[] { behind, last }, world);
        Near(camera.WorldM, PlanetAt + behind.OffsetM, 1, "eased across to it");
    }

    [Test]
    public void LastOneDown_Lingers_ThenEasesBackToTheShip_AndLetsGo()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var pod = Pod(0, 0.9, new Vector3(2e6, 5e6, 0));
        var start = OnShip(world: ShipAt + new Vector3(30, 40, 0), zoom: 2e9);
        follow.Start(pod, ShipFocus, "sol", start, world.Anchor);
        var camera = Run(follow, start, follow.EaseSeconds + 0.1, () => new[] { pod }, world);

        camera = Run(follow, camera, TrafficFollowController.LingerSeconds + 0.05, Array.Empty<TrafficVehicle>, world);
        Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Returning));

        // The ship moved on meanwhile: the camera goes back to it, as far off it as it started, at the zoom it had.
        world.At[Ship] = ShipAt + new Vector3(5e5, 5e5, 0);
        camera = Run(follow, camera, follow.EaseSeconds + 0.1, Array.Empty<TrafficVehicle>, world);
        Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Idle));
        Near(camera.WorldM, world.At[Ship] + new Vector3(30, 40, 0), 1e-3, "back on the ship");
        Assert.That(camera.Zoom, Is.EqualTo(2e9).Within(1), "at its zoom");
        Assert.That(follow.Step(Dt, camera, Array.Empty<TrafficVehicle>(), world.Anchor), Is.Null, "let go");
    }

    [Test]
    public void Back_EasesWithoutASnap()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var pod = Pod(0, 0.3, new Vector3(2e6, 5e6, 0));
        follow.Start(pod, ShipFocus, "sol", OnShip(), world.Anchor);
        var camera = Run(follow, OnShip(), follow.EaseSeconds + 0.1, () => new[] { pod }, world);
        follow.Back(camera, world.Anchor);
        var c = follow.Step(Dt, camera, new[] { pod }, world.Anchor)!.Value;
        Assert.That((c.WorldM - camera.WorldM).Length(), Is.LessThan(0.01 * (camera.WorldM - ShipAt).Length()), "no snap");
        Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Returning));
    }

    // The playtest's snap: the player zoomed out to the planet during the ride; at its end the camera dived back to the ship close up.
    [Test]
    public void TheRideEnds_AtTheZoomThePlayerHas()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var ferry = Ferry(0, 0.3, new Vector3(-3e5, 0, 0));
        follow.Start(ferry, ShipFocus, "sol", OnShip(zoom: 6e11), world.Anchor);
        var camera = Run(follow, OnShip(zoom: 6e11), follow.EaseSeconds + 0.1, () => new[] { ferry }, world);
        camera = Run(follow, camera with { Zoom = 7e6 }, 1, () => new[] { ferry }, world);
        camera = Run(follow, camera, TrafficFollowController.LingerSeconds + follow.EaseSeconds + 1, Array.Empty<TrafficVehicle>, world);
        Assert.That(follow.Active, Is.False, "gone back to the ship");
        Near(camera.WorldM, ShipAt, 1, "on it");
        Assert.That(camera.Zoom, Is.EqualTo(7e6), "without diving in");
    }

    // The button's own way back does change the zoom, however far: never faster than a flight in.
    [Test]
    public void GoingBack_FromThePlanetToTheShip_IsNotASnap()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var ferry = Ferry(0, 0.3, new Vector3(-3e5, 0, 0));
        follow.Start(ferry, ShipFocus, "sol", OnShip(zoom: 6e11), world.Anchor);
        var camera = Run(follow, OnShip(zoom: 6e11), follow.EaseSeconds + 0.1, () => new[] { ferry }, world) with { Zoom = 6e6 };
        follow.Back(camera, world.Anchor);
        double frames = follow.EaseSeconds / Dt;
        for (int i = 0; i < frames + 2 && follow.Active; i++)
        {
            double before = camera.Zoom;
            camera = Run(follow, camera, 0.5 * Dt, Array.Empty<TrafficVehicle>, world);
            Assert.That(camera.Zoom / before, Is.InRange(1 - 1e-9, 1.15), $"frame {i}");
        }
        Assert.That(camera.Zoom, Is.EqualTo(6e11).Within(1));
    }

    // Near its ship a followed ferry is watched from far enough out to see the ship, coming in smoothly as they close; far away and at
    // the dock at the ride's own zoom.
    [Test]
    public void TheApproach_KeepsTheShipInView_AndZoomsInSmoothly()
    {
        const double length = SpaceportShuttle.LengthM, height = 720;
        var world = new World();
        var follow = new TrafficFollowController();
        double home = TrafficFollowController.FerryLengthPx / Distance.MToAU(length);
        TrafficVehicle At(double distance) => Ferry(0, 0.3, new Vector3(-distance, 0, 0)) with
        {
            ShipInView = TrafficFollowController.ShipInViewZoom(distance, length, height),
        };
        follow.Start(At(4e5), ShipFocus, "sol", OnShip(zoom: home), world.Anchor);
        var camera = Run(follow, OnShip(zoom: home), follow.EaseSeconds + 0.1, () => new[] { At(4e5) }, world);
        Assert.That(camera.Zoom, Is.EqualTo(home), "far from the ship: the ride's zoom");
        for (double d = 4e5; d > 10; d *= 0.99)
        {
            double before = camera.Zoom;
            camera = Run(follow, camera, 0.5 * Dt, () => new[] { At(d) }, world);
            double perM = camera.Zoom * Distance.MToAU(1);
            Assert.That(camera.Zoom / before, Is.InRange(0.93, 1.03), $"no snap at {d} m");
            Assert.That(perM * length, Is.GreaterThanOrEqualTo(TrafficFollowController.FerryWithShipPx - 1e-6), "the ferry still its model");
            if (d < 280)
                Assert.That(d * perM, Is.LessThanOrEqualTo(0.4 * height + 1e-6), $"the ship in the window at {d} m");
        }
        camera = Run(follow, camera, 4, () => new[] { At(10) }, world);
        Assert.That(camera.Zoom, Is.EqualTo(home).Within(1e-4 * home), "at the dock: the ride's zoom again");
    }

    [Test]
    public void ShipRemoved_WhileFollowingItsShuttle_GoesBackToThePlanetPin()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var shuttle = Shuttle(0, 0.1, new Vector3(100, 0, 0), ship: OtherShip, partner: Ship);
        var start = new FollowCamera(PlanetAt, 2e9, Planet, 0);
        follow.Start(shuttle, new[] { Ship, Planet }, "sol", start, world.Anchor);
        var camera = Run(follow, start, 0.5, () => new[] { shuttle }, world);
        world.At.Remove(OtherShip);
        Assert.That(follow.Step(Dt, camera, Array.Empty<TrafficVehicle>(), world.Anchor), Is.Null, "no move the frame it went");
        Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Returning));
        camera = Run(follow, camera, TrafficFollowController.TransitionSeconds + 0.1, Array.Empty<TrafficVehicle>, world);
        Near(camera.WorldM, PlanetAt, 1e-3, "back on the planet");
        Assert.That(follow.Active, Is.False);
    }

    [Test]
    public void ZoomedOutOfSight_LetsGoWhereTheCameraIs()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var pod = Pod(0, 0.3, new Vector3(2e6, 5e6, 0));
        follow.Start(pod, ShipFocus, "sol", OnShip(), world.Anchor);
        var camera = Run(follow, OnShip(), follow.EaseSeconds + 0.1, () => new[] { pod }, world);
        var unseen = pod with { Shown = false };
        camera = Run(follow, camera, 0.5 * TrafficFollowController.UnseenSeconds, () => new[] { unseen }, world);
        Assert.That(follow.Active, Is.True, "a moment out of sight is fine");
        Run(follow, camera, TrafficFollowController.UnseenSeconds, () => new[] { unseen }, world);
        Assert.That(follow.Active, Is.False);
    }

    // ---- letting go ----

    [Test]
    public void PlayerPans_LetsGo_WhereTheCameraIs()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var pod = Pod(0, 0.3, new Vector3(2e6, 5e6, 0));
        follow.Start(pod, ShipFocus, "sol", OnShip(pans: 7), world.Anchor);
        var camera = Run(follow, OnShip(pans: 7), 0.5, () => new[] { pod }, world);
        Assert.That(follow.Step(Dt, camera with { ManualPans = 8 }, new[] { pod }, world.Anchor), Is.Null);
        Assert.That(follow.Active, Is.False);
        Assert.That(follow.Target, Is.Null);
    }

    [Test]
    public void PinningSomethingElse_LetsGo()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var pod = Pod(0, 0.3, new Vector3(2e6, 5e6, 0));
        follow.Start(pod, ShipFocus, "sol", OnShip(), world.Anchor);
        Assert.That(follow.Step(Dt, OnShip() with { PinnedId = Planet }, new[] { pod }, world.Anchor), Is.Null);
        Assert.That(follow.Active, Is.False);
    }

    [Test]
    public void Stop_OrEscape_Releases_AndLeavesTheCamera()
    {
        var world = new World();
        var follow = new TrafficFollowController();
        var pod = Pod(0, 0.3, new Vector3(2e6, 5e6, 0));
        follow.Start(pod, ShipFocus, "sol", OnShip(), world.Anchor);
        var camera = Run(follow, OnShip(), 0.5, () => new[] { pod }, world);
        follow.Release();
        Assert.That(follow.Active, Is.False);
        Assert.That(follow.Step(Dt, camera, new[] { pod }, world.Anchor), Is.Null, "the camera is left where it is");
        Assert.That(follow.Next(new[] { pod }, camera, world.Anchor), Is.False, "Next does nothing once let go");
    }

    [Test]
    public void ManualPan_OnTheCamera_IsCounted_ButPlacingItIsNot()
    {
        var camera = new Camera(() => new Vector2(1280, 720));
        int before = camera.ManualPans;
        camera.PlaceAt(PlanetAt);
        Assert.That(camera.ManualPans, Is.EqualTo(before), "the follow's own moves");
        Assert.That(camera.CameraWorldPosition.X, Is.EqualTo(PlanetAt.X));
        camera.WorldOffset_m(10, 0);
        Assert.That(camera.ManualPans, Is.EqualTo(before + 1), "a drag of the map");
    }
}
