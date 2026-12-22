using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Planetary traffic 1222: drop pods coming down to a colony (<see cref="DropPodDescent"/>) and Spaceport cargo launches climbing to a
/// ship (<see cref="CargoAscent"/>), drawn round the planet sphere in its view frame, with limb occlusion and zoom culling
/// (<see cref="PlanetaryTraffic"/>).
/// </summary>
[TestFixture]
public class PlanetaryTrafficTests
{
    // A ship two tenths of a radius up, off to the side; the site a quarter turn round the planet on the side facing the viewer.
    static readonly Vector3 Ship = new(1.2, 0, 0.05);
    static readonly Vector3 Site = Unit(new Vector3(0.3, 0.5, 0.81));

    static Vector3 Unit(Vector3 v) => v * (1.0 / v.Length());

    static double Angle(Vector3 a, Vector3 b) => Math.Acos(Math.Clamp(Vector3.Dot(Unit(a), Unit(b)), -1, 1));

    static IEnumerable<double> Samples(int n = 2000) => Enumerable.Range(0, n + 1).Select(i => (double)i / n);

    static bool Finite(Vector3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    // ---- drop pod descent ----

    [TestCase(true)]
    [TestCase(false)]
    public void Descent_LeavesTheShip_AndTouchesDownOnTheSite(bool atmosphere)
    {
        var first = DropPodDescent.At(0, Ship, Site, atmosphere);
        Assert.That((first.At - Ship).Length(), Is.LessThan(1e-9), "starts on the ship");
        var down = DropPodDescent.At(DropPodDescent.TouchdownShare, Ship, Site, atmosphere);
        Assert.That((down.At - Site).Length(), Is.LessThan(1e-9), "touches down on the site");
        var end = DropPodDescent.At(1, Ship, Site, atmosphere);
        Assert.That((end.At - Site).Length(), Is.LessThan(1e-9), "stays there");
        Assert.That(end.Size, Is.EqualTo(0).Within(1e-9), "faded out by the end");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Descent_IsFinite_NeverUnderground_AndOnlyComesDown(bool atmosphere)
    {
        double lastAltitude = double.MaxValue;
        foreach (double f in Samples())
        {
            var s = DropPodDescent.At(f, Ship, Site, atmosphere);
            Assert.That(Finite(s.At) && Finite(s.Heading), Is.True, $"finite at {f}");
            Assert.That(s.At.Length(), Is.GreaterThanOrEqualTo(1 - 1e-9), $"above the ground at {f}");
            Assert.That(s.Heading.Length(), Is.EqualTo(1).Within(1e-6));
            foreach (double v in new[] { s.Heat, s.Chute, s.Retro, s.Dust, s.Size })
                Assert.That(v, Is.InRange(0, 1));
            Assert.That(s.AltitudeShare, Is.LessThanOrEqualTo(lastAltitude + 1e-12), $"never climbs, at {f}");
            lastAltitude = s.AltitudeShare;
        }
    }

    static List<DescentPhase> PhaseOrder(bool atmosphere)
    {
        var order = new List<DescentPhase>();
        foreach (double f in Samples())
        {
            var phase = DropPodDescent.At(f, Ship, Site, atmosphere).Phase;
            if (order.Count == 0 || order[^1] != phase)
                order.Add(phase);
        }
        return order;
    }

    [Test]
    public void Atmosphere_Reenters_ThenChutes_ThenLands()
    {
        Assert.That(PhaseOrder(true), Is.EqualTo(new[]
            { DescentPhase.Separation, DescentPhase.Coast, DescentPhase.Plasma, DescentPhase.Chute, DescentPhase.Touchdown }));
        var states = Samples().Select(f => DropPodDescent.At(f, Ship, Site, true)).ToList();
        Assert.That(states.Where(s => s.Phase != DescentPhase.Plasma).All(s => s.Heat == 0), "heat only in the plasma phase");
        Assert.That(states.Max(s => s.Heat), Is.GreaterThan(0.98), "peak heating");
        Assert.That(states.All(s => s.Retro == 0), "no retro-burn in air");
        Assert.That(states.Where(s => s.Phase == DescentPhase.Chute).Max(s => s.Chute), Is.EqualTo(1).Within(1e-9));
        Assert.That(states.Where(s => s.Phase != DescentPhase.Chute).All(s => s.Chute == 0));
    }

    [Test]
    public void Atmosphere_HeatingPeaksBeforeHalfWay_AndCoolsToNothing()
    {
        Assert.That(DropPodDescent.HeatAt(0), Is.EqualTo(0));
        Assert.That(DropPodDescent.HeatAt(1), Is.EqualTo(0));
        var peak = Samples(1000).OrderByDescending(DropPodDescent.HeatAt).First();
        Assert.That(peak, Is.InRange(0.25, 0.5));
        Assert.That(DropPodDescent.HeatAt(0.95), Is.LessThan(0.3), "cooling at the end of the plasma phase");
    }

    [Test]
    public void Airless_FallsBallistically_ThenRetroBurns_ThenLands()
    {
        Assert.That(PhaseOrder(false), Is.EqualTo(new[]
            { DescentPhase.Separation, DescentPhase.Coast, DescentPhase.Retro, DescentPhase.Touchdown }));
        var states = Samples().Select(f => DropPodDescent.At(f, Ship, Site, false)).ToList();
        Assert.That(states.All(s => s.Heat == 0 && s.Chute == 0), "no reentry glow or chute without air");
        Assert.That(states.Max(s => s.Retro), Is.GreaterThan(0.95));
        Assert.That(states.Where(s => s.Phase != DescentPhase.Retro).All(s => s.Retro == 0));
        Assert.That(DropPodDescent.At(DropPodDescent.TouchdownShare - 1e-6, Ship, Site, false).Retro, Is.LessThan(0.01),
            "the burn cuts just before touchdown");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void FinalDescent_IsNearlyStraightDown(bool atmosphere)
    {
        double from = atmosphere ? DropPodDescent.ChuteShare : DropPodDescent.RetroShare;
        foreach (double f in Samples(200).Select(u => from + u * (DropPodDescent.TouchdownShare - from)))
            Assert.That(Angle(DropPodDescent.At(f, Ship, Site, atmosphere).At, Site), Is.LessThan(1e-6), $"over the site at {f}");
    }

    [Test]
    public void Touchdown_RaisesDust_ThatSettles()
    {
        var landing = DropPodDescent.At(DropPodDescent.TouchdownShare + 1e-6, Ship, Site, true);
        Assert.That(landing.Phase, Is.EqualTo(DescentPhase.Touchdown));
        Assert.That(landing.Dust, Is.GreaterThan(0.99));
        Assert.That(DropPodDescent.At(0.999, Ship, Site, true).Dust, Is.LessThan(0.05));
    }

    [Test]
    public void ShipUnderTheAir_StillDropsFromAboveIt()
    {
        var low = new Vector3(1.01, 0, 0);
        var s = DropPodDescent.At(DropPodDescent.SeparationShare, low, Site, true);
        Assert.That(s.AltitudeShare, Is.GreaterThan(DropPodDescent.EntryAltitudeShare));
        Assert.That(Samples().All(f => Finite(DropPodDescent.At(f, low, Site, true).At)));
    }

    [Test]
    public void Scatter_KeepsPodsOnTheSphere_ALittleApart_TheSameEachTime()
    {
        Assert.That(PlanetaryTraffic.Scatter(Site, 0, 0.01), Is.EqualTo(Site), "the first pod lands on the site");
        var spots = Enumerable.Range(1, 12).Select(i => PlanetaryTraffic.Scatter(Site, i, 0.01)).ToList();
        foreach (var p in spots)
        {
            Assert.That(p.Length(), Is.EqualTo(1).Within(1e-9));
            Assert.That(Angle(p, Site), Is.InRange(1e-4, 0.011));
        }
        Assert.That(spots.Distinct().Count(), Is.EqualTo(spots.Count), "no two pods on one spot");
        Assert.That(PlanetaryTraffic.Scatter(Site, 5, 0.01), Is.EqualTo(spots[4]));
    }

    // ---- limb occlusion ----

    [Test]
    public void Hidden_OnlyBehindTheDisc()
    {
        Assert.That(PlanetaryTraffic.Hidden(new Vector3(0, 0, -1.1)), Is.True, "straight behind");
        Assert.That(PlanetaryTraffic.Hidden(new Vector3(0.5, 0.5, -0.8)), Is.True, "behind, inside the disc");
        Assert.That(PlanetaryTraffic.Hidden(new Vector3(0, 0, 1.1)), Is.False, "in front");
        Assert.That(PlanetaryTraffic.Hidden(new Vector3(1.2, 0, -0.5)), Is.False, "behind but outside the disc: beside the limb");
        Assert.That(PlanetaryTraffic.Hidden(new Vector3(0.6, 0.6, 0.53)), Is.False, "on the near side's surface");
    }

    [Test]
    public void DropToTheFarSide_GoesBehindTheLimb_DropToTheNearSide_StaysInView()
    {
        var far = Unit(new Vector3(0.2, 0.1, -0.97));
        Assert.That(PlanetaryTraffic.Hidden(DropPodDescent.At(0, Ship, far, true).At), Is.False, "the ship beside the limb is seen");
        Assert.That(PlanetaryTraffic.Hidden(DropPodDescent.At(DropPodDescent.TouchdownShare, Ship, far, true).At), Is.True,
            "the far-side landing is hidden");
        Assert.That(Samples(400).Any(f => PlanetaryTraffic.Hidden(DropPodDescent.At(f, Ship, Site, true).At)), Is.False,
            "a near-side drop is never hidden");
    }

    // ---- zoom culling ----

    [Test]
    public void Visibility_HiddenWhenSmall_FadesIn_AndHandsOverWhenZoomedToTheShip()
    {
        Assert.That(PlanetaryTraffic.Visibility(double.NaN), Is.EqualTo(0));
        Assert.That(PlanetaryTraffic.Visibility(PlanetaryTraffic.MinBodyRadiusPx), Is.EqualTo(0));
        Assert.That(PlanetaryTraffic.Visibility(5), Is.EqualTo(0), "a dot of a planet: nothing drawn");
        Assert.That(PlanetaryTraffic.Visibility(PlanetaryTraffic.FullBodyRadiusPx), Is.EqualTo(1));
        Assert.That(PlanetaryTraffic.Visibility(PlanetaryTraffic.HandOverBodyRadiusPx), Is.EqualTo(1));
        Assert.That(PlanetaryTraffic.Visibility(PlanetaryTraffic.MaxBodyRadiusPx), Is.EqualTo(0));
        double last = 0;
        for (double r = PlanetaryTraffic.MinBodyRadiusPx; r <= PlanetaryTraffic.FullBodyRadiusPx; r += 0.5)
        {
            double v = PlanetaryTraffic.Visibility(r);
            Assert.That(v, Is.GreaterThanOrEqualTo(last));
            last = v;
        }
    }

    [Test]
    public void ShipScaleDrawing_TakesOverWherePlanetaryLeavesOff_NeverDoubling()
    {
        Assert.That(PlanetaryTraffic.ShipScaleShare(500), Is.EqualTo(0), "at the planet zoom only the planetary drawing");
        Assert.That(PlanetaryTraffic.ShipScaleShare(5), Is.EqualTo(1), "a far planet: the ship draws its pods as before");
        Assert.That(PlanetaryTraffic.ShipScaleShare(1e7), Is.EqualTo(1), "zoomed to the ship");
        for (double r = 1; r < 1e7; r *= 1.07)
            Assert.That(PlanetaryTraffic.Visibility(r) + PlanetaryTraffic.ShipScaleShare(r), Is.LessThanOrEqualTo(1 + 1e-9), $"at {r} px");
        double mid = Math.Sqrt(PlanetaryTraffic.HandOverBodyRadiusPx * PlanetaryTraffic.MaxBodyRadiusPx);
        Assert.That(PlanetaryTraffic.Visibility(mid) + PlanetaryTraffic.ShipScaleShare(mid), Is.EqualTo(1).Within(1e-9), "a crossfade");
    }

    [Test]
    public void PlanetFrame_PutsPointsOnScreen_AndBack()
    {
        var frame = new PlanetFrame(400, 300, 100, new BodyAxes((1, 0, 0), (0, 1, 0), (0, 0, 1)));
        var p = frame.ToScreen(new Vector3(0.5, 0.25, 0));
        Assert.That(p.X, Is.EqualTo(450).Within(1e-9));
        Assert.That(p.Y, Is.EqualTo(275).Within(1e-9), "screen Y runs down");
        var back = frame.FromScreen(p.X, p.Y, 2000, 1000);
        Assert.That((back - new Vector3(0.5, 0.25, 2)).Length(), Is.LessThan(1e-12));
        var north = frame.Site(90, 0);
        Assert.That((north - new Vector3(0, 0, 1)).Length(), Is.LessThan(1e-12));
    }

    // ---- cargo launches ----

    static readonly Vector3 Orbit = new(-0.4, 1.05, 0.3);

    [TestCase(true)]
    [TestCase(false)]
    public void Launch_StandsOnThePad_ThenReachesTheShip(bool atmosphere)
    {
        var pad = CargoAscent.At(CargoAscent.IgnitionShare * 0.5, Site, Orbit, atmosphere);
        Assert.That(pad.Phase, Is.EqualTo(AscentPhase.Ignition));
        Assert.That((pad.At - Site).Length(), Is.LessThan(1e-12), "on the pad");
        Assert.That(Angle(pad.Heading, Site), Is.LessThan(1e-6), "pointing straight up");
        Assert.That(pad.Thrust, Is.InRange(0.25, 1), "lighting up");
        var end = CargoAscent.At(1, Site, Orbit, atmosphere);
        Assert.That((end.At - Orbit).Length(), Is.LessThan(1e-9), "at the ship");
        Assert.That(end.Size, Is.EqualTo(0).Within(1e-9), "faded into the ship-scale shuttles");
    }

    [Test]
    public void Launch_PhasesInOrder_EnginesCutBeforeTheCoast()
    {
        var order = new List<AscentPhase>();
        foreach (double a in Samples())
        {
            var s = CargoAscent.At(a, Site, Orbit, true);
            if (order.Count == 0 || order[^1] != s.Phase)
                order.Add(s.Phase);
            if (s.Phase is AscentPhase.Liftoff or AscentPhase.GravityTurn)
                Assert.That(s.Thrust, Is.EqualTo(1), $"full thrust climbing at {a}");
            if (a >= CargoAscent.CutoffShare + CargoAscent.CutoffFadeShare)
                Assert.That(s.Thrust, Is.EqualTo(0), $"engines off at {a}");
        }
        Assert.That(order, Is.EqualTo(new[]
            { AscentPhase.Ignition, AscentPhase.Liftoff, AscentPhase.GravityTurn, AscentPhase.Coast, AscentPhase.Arrive }));
    }

    [Test]
    public void Launch_ClearsTheTowerStraightUp_ThenTurnsOverDownrange()
    {
        double lastAltitude = 0, lastDownrange = 0;
        foreach (double a in Samples())
        {
            var s = CargoAscent.At(a, Site, Orbit, true);
            Assert.That(Finite(s.At) && Finite(s.Heading), Is.True);
            Assert.That(s.At.Length(), Is.GreaterThanOrEqualTo(1 - 1e-12));
            double downrange = Angle(s.At, Site);
            if (s.Phase is AscentPhase.Ignition or AscentPhase.Liftoff)
                Assert.That(downrange, Is.LessThan(1e-6), $"vertical at {a}");
            Assert.That(s.AltitudeShare, Is.GreaterThanOrEqualTo(lastAltitude - 1e-12), $"always climbing at {a}");
            Assert.That(downrange, Is.GreaterThanOrEqualTo(lastDownrange - 1e-7), $"never back toward the pad at {a}");
            lastAltitude = s.AltitudeShare;
            lastDownrange = downrange;
        }
        // The gravity turn: by the time it has climbed half way it has flown under half the way round.
        var half = Samples().Select(a => CargoAscent.At(a, Site, Orbit, true))
            .First(s => s.AltitudeShare >= 0.5 * (Orbit.Length() - 1));
        Assert.That(Angle(half.At, Site), Is.LessThan(0.5 * Angle(Orbit, Site)));
    }

    [Test]
    public void Launch_AirThinsAsItClimbs_AndAirlessHasNone()
    {
        var states = Samples().Select(a => CargoAscent.At(a, Site, Orbit, true)).ToList();
        Assert.That(states[0].Air, Is.EqualTo(1).Within(1e-12), "thick air on the pad");
        for (int i = 1; i < states.Count; i++)
            Assert.That(states[i].Air, Is.LessThanOrEqualTo(states[i - 1].Air + 1e-12));
        Assert.That(states[^1].Air, Is.LessThan(0.01), "vacuum at the ship");
        Assert.That(Samples().All(a => CargoAscent.At(a, Site, Orbit, false).Air == 0));
    }

    [Test]
    public void Launch_IsTheInBoundLegOfTheSpaceportShuttles()
    {
        Assert.That(CargoAscent.LaunchShare, Is.EqualTo(CargoShuttle.VisitorArriveShare));
        Assert.That(CargoAscent.Climb(0), Is.EqualTo(0));
        Assert.That(CargoAscent.Climb(CargoAscent.LaunchShare / 2), Is.EqualTo(0.5).Within(1e-12));
        Assert.That(CargoAscent.Climb(CargoAscent.LaunchShare), Is.Null, "at the ship: the ship-scale shuttle");
        Assert.That(CargoAscent.Climb(0.8), Is.Null, "on its way back");
        Assert.That(CargoAscent.Climb(double.NaN), Is.Null);
    }

    [Test]
    public void LaunchFromTheFarSide_IsHiddenOnThePad_AndShowsOnceOverTheLimb()
    {
        var farPad = Unit(new Vector3(-0.5, 0.2, -0.84));
        var target = new Vector3(-1.3, 0.4, 0.2);
        Assert.That(PlanetaryTraffic.Hidden(CargoAscent.At(0.01, farPad, target, true).At), Is.True);
        Assert.That(PlanetaryTraffic.Hidden(CargoAscent.At(1, farPad, target, true).At), Is.False);
    }
}
