using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Stitched shuttle flight 1223: a colony Spaceport's ferry flies one continuous trip from the colony's pad up to the ship's docking
/// point and back (<see cref="SpaceportFerryFlight"/>), drawn from that one pose at building, planet and ship scale
/// (<see cref="PlanetaryTrafficLayer"/>, <see cref="ShipIcon.Ferries"/>), and the camera rides one ferry the whole way.
/// </summary>
[TestFixture]
public class StitchedShuttleFlightTests
{
    const double R = 6.371e6, L = SpaceportShuttle.LengthM, AltitudeM = 400e3, MetresPerAu = 1.495978707e11;

    // Surface gravities, m/s^2.
    const double Earth = 9.81, Mars = 3.71, Luna = 1.62;

    // ---- the flight itself, in the ship's frame ----

    // The planet 400 km below the ship to starboard; a pad on a turned, tilted body somewhere on the ship's side of it.
    static readonly (double X, double Y, double Z) Centre = (0, -(R + AltitudeM), 0);
    static readonly HullEnvelope Hull = new(new double[] { -40, -8, 40, -8, 40, 8, -40, 8 }, -6, 6);
    static readonly (double X, double Y, double Z) NearDock = (5, -12, 0), FarDock = (5, 12, 0);

    static FerryRoute Route((double X, double Y, double Z) dock, HullEnvelope? hull = null, double gravity = Earth)
    {
        var frame = ColonySurfaceFrame.InWorld(30, 40, 1.1, 0.4, 0.2, R);
        var pad = new ColonyPadAnchor(12, -20, 6, ColonyPadSource.SpaceportPad);
        var at = frame.OffsetM(pad);
        return new FerryRoute(Centre, R, (Centre.X + at.X, Centre.Y + at.Y, Centre.Z + at.Z), T(frame.Up), T(frame.North), dock,
            CargoShuttle.VisitorLaneShare * L, hull, L) { GravityMps2 = gravity };
    }

    static (double X, double Y, double Z) T(Vector3 v) => (v.X, v.Y, v.Z);

    static double Dist((double X, double Y, double Z) a, (double X, double Y, double Z) b)
        => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));

    static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    static double Angle((double X, double Y, double Z) a, (double X, double Y, double Z) b) => Math.Acos(Math.Clamp(Dot(a, b), -1, 1));

    // A point over the pad, ferry lengths up its normal.
    static (double X, double Y, double Z) Over(in FerryRoute route, double lengths)
        => (route.Pad.X + route.PadUp.X * lengths * L, route.Pad.Y + route.PadUp.Y * lengths * L, route.Pad.Z + route.PadUp.Z * lengths * L);

    // The route as it is at a phase of the round trip: the ship flies round the planet (+X, along its nose) and so, seen from it, the
    // ground turns back under it.
    static FerryRoute Turning(in FerryRoute route, double phase)
    {
        double angle = route.ShipVelocityMps.X / Dist(route.Dock, route.Centre) * phase * CargoShuttle.VisitorRoundTripS, c = Math.Cos(angle), s = Math.Sin(angle);
        (double X, double Y, double Z) Turn((double X, double Y, double Z) v) => (v.X * c - v.Y * s, v.X * s + v.Y * c, v.Z);
        (double X, double Y, double Z) About((double X, double Y, double Z) p)
        {
            var v = Turn((p.X - Centre.X, p.Y - Centre.Y, p.Z - Centre.Z));
            return (Centre.X + v.X, Centre.Y + v.Y, Centre.Z + v.Z);
        }
        return route with
        {
            Pad = About(route.Pad),
            PadUp = Turn(route.PadUp),
            PadNorth = Turn(route.PadNorth),
            Strip = About(route.Strip),
            StripAlong = Turn(route.StripAlong),
        };
    }

    // The round trip's stage boundaries (shares of it).
    static double Arrive => CargoShuttle.VisitorArriveShare;
    static double Leave => CargoShuttle.VisitorLeaveShare;
    static double Liftoff => Arrive * SpaceportFerryFlight.PadShare;
    static double GateIn => Arrive * (SpaceportFerryFlight.PadShare + SpaceportFerryFlight.HopShare);
    static double GateOut => Leave + (1 - Leave) * SpaceportFerryFlight.ApproachShare;
    static double Touchdown => Leave + (1 - Leave) * (SpaceportFerryFlight.ApproachShare + SpaceportFerryFlight.HopShare);

    [Test]
    public void TheFerry_StandsOnThePad_NoseUpItsNormal_FadingIn_AndLandsThereTheSameWay()
    {
        var route = Route(NearDock);
        Assert.That(SpaceportFerryFlight.Pose(0, route).Alpha, Is.EqualTo(0), "out of the hangar: not yet there");
        foreach (double share in new[] { 0.3, 0.6, 0.99 })
        {
            var stand = SpaceportFerryFlight.Pose(share * Liftoff, route);
            Assert.That(stand.Stage, Is.EqualTo(FerryStage.OnPad));
            var stack = SpaceportFerryFlight.CatchLengths * L;
            var onTop = (route.Pad.X + route.PadUp.X * stack, route.Pad.Y + route.PadUp.Y * stack, route.Pad.Z + route.PadUp.Z * stack);
            Assert.That(Dist(stand.At, onTop), Is.LessThan(1e-6), "on its booster on the pad, its middle half its length over that");
            Assert.That(Dist(SpaceportFerryFlight.Pose(share * Liftoff, Route(NearDock, gravity: Luna)).At, Over(route, 0.5)), Is.LessThan(1e-6), "or on its tail on the pad itself");
            Assert.That(Angle(stand.Heading, route.PadUp), Is.LessThan(1e-9), "nose up the pad's normal");
            Assert.That(stand.ShipWeight, Is.EqualTo(0));
        }
        Assert.That(SpaceportFerryFlight.Pose(0.99 * Liftoff, route).Thrust, Is.GreaterThan(0.9), "engines lit for liftoff");
        Assert.That(SpaceportFerryFlight.Pose(0.2 * Liftoff, route).Thrust, Is.EqualTo(0), "not yet lit");

        var landed = SpaceportFerryFlight.Pose(Touchdown + 0.5 * (1 - Touchdown), route);
        Assert.That(landed.Stage, Is.EqualTo(FerryStage.Landed));
        Assert.That(Dist(landed.At, Over(route, 0.5)), Is.LessThan(1e-6), "back on its tail on the pad");
        Assert.That(Angle(landed.Heading, route.PadUp), Is.LessThan(1e-9), "standing nose up");
        Assert.That(SpaceportFerryFlight.Pose(1 - 1e-9, route).Alpha, Is.LessThan(1e-3), "rolled into the hangar by the end");
    }

    [Test]
    public void Liftoff_ClimbsStraightUpThePadsNormal_ThenPitchesOverSmoothly()
    {
        var route = Route(NearDock);
        double hop = Arrive * SpaceportFerryFlight.HopShare;
        double lastHeight = -1, lastTilt = 0;
        for (int i = 1; i <= 4000; i++)
        {
            double phase = Liftoff + hop * 0.5 * i / 4000;
            var pose = SpaceportFerryFlight.Pose(phase, route);
            Assert.That(pose.Stage, Is.EqualTo(FerryStage.Ascent));
            var off = (pose.At.X - route.Pad.X, pose.At.Y - route.Pad.Y, pose.At.Z - route.Pad.Z);
            double height = Dot(off, route.PadUp);
            double altitude = Dist(pose.At, route.Centre) - route.RadiusM;
            Assert.That(altitude, Is.GreaterThan(lastHeight), $"always climbing at {phase}");
            lastHeight = altitude;
            double tilt = Angle(pose.Heading, route.PadUp);
            if (phase < Liftoff + hop * SpaceportFerryFlight.VerticalShare(route))
            {
                double across = Math.Sqrt(Math.Max(0, Dot(off, off) - height * height));
                Assert.That(across, Is.LessThan(0.5), $"straight up the normal at {phase}");
                Assert.That(tilt, Is.LessThan(1e-4), $"nose up at {phase}");
            }
            Assert.That(Math.Abs(tilt - lastTilt), Is.LessThan(0.01), $"pitching smoothly at {phase}");
            lastTilt = tilt;
        }
        Assert.That(lastTilt, Is.GreaterThan(0.3), "pitched well over half way up");
    }

    // The ferry at share s of its climb.
    static FerryPose Climb(double s, in FerryRoute route) => SpaceportFerryFlight.Pose(Liftoff + Arrive * SpaceportFerryFlight.HopShare * s, route);

    // How far a pose's nose leans from straight up where it is.
    static double Lean(in FerryPose pose, in FerryRoute route)
    {
        double r = Dist(pose.At, route.Centre);
        return Angle(pose.Heading, ((pose.At.X - route.Centre.X) / r, (pose.At.Y - route.Centre.Y) / r, (pose.At.Z - route.Centre.Z) / r));
    }

    [Test]
    public void TheClimb_IsAGravityTurn_NoseAlongItsVelocity_LeaningOverMoreAndMore([Values(Earth, Mars, Luna, 0.01)] double gravity)
    {
        var route = Route(NearDock, gravity: gravity);
        double last = 0;
        for (int i = 1; i < 2000; i++)
        {
            double s = i / 2000.0;
            var pose = Climb(s, route);
            var before = Climb(s - 1e-5, route).At;
            var after = Climb(s + 1e-5, route).At;
            double n = Dist(before, after);
            // Its engines cut, it turns to the ship while it coasts.
            if (s <= SpaceportFerryFlight.CutoffShare)
                Assert.That(Angle(pose.Heading, ((after.X - before.X) / n, (after.Y - before.Y) / n, (after.Z - before.Z) / n)), Is.LessThan(0.01),
                    $"nose along its velocity at {s}");
            if (s > 0.65)
                continue;
            double lean = Lean(pose, route);
            Assert.That(lean, Is.GreaterThanOrEqualTo(last - 1e-4), $"never standing up again at {s}");
            Assert.That(lean - last, Is.LessThan(0.02), $"no kink at {s}");
            last = lean;
        }
        Assert.That(last * 180 / Math.PI, Is.GreaterThan(70), "mostly along the ground by the end of the burn");
        // The speed along the ground is gathered late: far more of it after the booster is gone than under it.
        double Along(double s) => Math.Acos(Math.Clamp(Dot(Out(Climb(s, route).At, route), route.PadUp), -1, 1));
        Assert.That(Along(0.6) - Along(0.5), Is.GreaterThan(4 * (Along(0.3) - Along(0.2))));
    }

    static (double X, double Y, double Z) Out((double X, double Y, double Z) at, in FerryRoute route)
    {
        double r = Dist(at, route.Centre);
        return ((at.X - route.Centre.X) / r, (at.Y - route.Centre.Y) / r, (at.Z - route.Centre.Z) / r);
    }

    [Test]
    public void FromALighterBody_ItTurnsOverLater_AndGoesUpInOneStage()
    {
        var earth = Route(NearDock, gravity: Earth);
        var luna = Route(NearDock, gravity: Luna);
        Assert.That(SpaceportFerryFlight.VerticalShare(luna), Is.GreaterThan(1.5 * SpaceportFerryFlight.VerticalShare(earth)));
        foreach (double s in new[] { 0.12, 0.2, 0.3 })
            Assert.That(Lean(Climb(s, luna), luna), Is.LessThan(Lean(Climb(s, earth), earth)), $"steeper at {s}");
        for (int i = 0; i < 1000; i++)
        {
            Assert.That(SpaceportFerryFlight.Pose(i / 1000.0, luna).Booster, Is.Null);
            Assert.That(SpaceportFerryFlight.Pose(i / 1000.0, Route(NearDock, gravity: Mars)).Booster, Is.Null);
        }
        Assert.That(Climb(SpaceportFerryFlight.StageShare + 0.5 * SpaceportFerryFlight.StageGapShare, luna).Thrust, Is.EqualTo(1), "one long burn");
    }

    [Test]
    public void TheBooster_IsDroppedOnce_KeepsItsSpeed_AndFallsBackToTheGround()
    {
        var route = Route(NearDock);
        const double stage = SpaceportFerryFlight.StageShare;
        var under = Climb(stage - 1e-9, route);
        var off = Climb(stage + 1e-9, route);
        Assert.That(under.Booster!.Value.Attached, Is.True);
        Assert.That(off.Booster!.Value.Attached, Is.False);
        Assert.That(Dist(under.Booster.Value.At, off.Booster.Value.At), Is.LessThan(0.1), "let go where it was");
        Assert.That(Angle(under.Booster.Value.Heading, off.Booster.Value.Heading), Is.LessThan(2e-3));
        Assert.That(Dist(under.At, off.At), Is.LessThan(0.1), "the ferry flies on without a jump");
        Assert.That(Dist(under.At, under.Booster.Value.At), Is.EqualTo(SpaceportFerryFlight.BoosterOffset * L).Within(1e-3), "right behind the ferry's tail");

        // Its speed at the drop: the climb's.
        const double step = 1e-6;
        var going = Climb(stage + step, route).Booster!.Value.At;
        var gone = Climb(stage - step, route).Booster!.Value.At;
        double ahead = Dist(going, off.Booster.Value.At), behind = Dist(off.Booster.Value.At, gone);
        Assert.That(ahead, Is.EqualTo(behind).Within(0.02 * behind));
        double Apart(double u)
        {
            var pose = Climb(stage + u, route);
            return Dist(pose.At, pose.Booster!.Value.At) / L;
        }
        Assert.That(Apart(0.01), Is.InRange(3, 8), "half a minute on it is still in a follow camera's view");
        Assert.That(Apart(0.1) * L, Is.GreaterThan(1e4), "and later far behind");

        // The plumes: the booster's dies, the ferry's lights after a gap.
        Assert.That(off.Booster.Value.Thrust, Is.EqualTo(1).Within(1e-6));
        Assert.That(off.Thrust, Is.EqualTo(0), "coasting clear");
        Assert.That(Climb(stage + 3 * SpaceportFerryFlight.StageGapShare, route).Thrust, Is.EqualTo(1).Within(1e-9), "its own engines lit");
        Assert.That(Climb(stage + SpaceportFerryFlight.BoosterBurnoutShare, route).Booster!.Value.Thrust, Is.EqualTo(0).Within(1e-9));

        double lastGap = 0, lastAlpha = 1, top = 0, height = 0;
        bool falling = false;
        for (int i = 1; i < 1000; i++)
        {
            var pose = Climb(stage + SpaceportFerryFlight.BoosterFallShare * i / 1000, route);
            var b = pose.Booster!.Value;
            double gap = Dist(b.At, pose.At), h = Dist(b.At, route.Centre) - R;
            Assert.That(gap, Is.GreaterThan(lastGap), "left behind");
            Assert.That(b.Alpha, Is.LessThanOrEqualTo(lastAlpha));
            Assert.That(h, Is.GreaterThan(-100), "not into the ground");
            if (falling)
                Assert.That(h, Is.LessThan(height), "once it falls it falls");
            falling |= i > 1 && h < height;
            (lastGap, lastAlpha, height) = (gap, b.Alpha, h);
            top = Math.Max(top, h);
        }
        Assert.That(height, Is.LessThan(0.02 * top), "down at the ground");
        Assert.That(lastAlpha, Is.LessThan(1e-3), "and faded out");
        Assert.That(Climb(stage + SpaceportFerryFlight.BoosterFallShare + 1e-9, route).Booster, Is.Null);
        for (int i = 0; i <= 100; i++)
            Assert.That(SpaceportFerryFlight.Pose(Arrive + (1 - Arrive) * i / 100.001, route).Booster, Is.Null, "it comes back alone");
    }

    // The playtest's snap: the dropped stage goes on from the attitude it was let go in, nose and top, turning over with its arc.
    [Test]
    public void TheDroppedBooster_KeepsTurningOverSmoothly_AlongItsArc([Values(0.0, 7670.0)] double shipMps)
    {
        var route = Route(NearDock) with { ShipVelocityMps = (shipMps, 0, 0) };
        const double stage = SpaceportFerryFlight.StageShare, fall = SpaceportFerryFlight.BoosterFallShare;
        FerryPose ClimbTurning(double s) => Climb(s, Turning(route, Liftoff + Arrive * SpaceportFerryFlight.HopShare * s));
        var last = ClimbTurning(stage - 1e-6).Booster!.Value;
        Assert.That(last.Attached, Is.True);
        double turned = 0;
        for (int i = 0; i < 2000; i++)
        {
            var b = ClimbTurning(stage + 1e-6 + fall * i / 2000.0).Booster!.Value;
            Assert.That(b.Attached, Is.False);
            double step = Angle(b.Heading, last.Heading);
            Assert.That(step, Is.LessThan(i == 0 ? 2e-3 : 0.005), $"no snap of its nose at {i}");
            Assert.That(Angle(b.Up, last.Up), Is.LessThan(i == 0 ? 2e-3 : 0.005), $"nor of its top at {i}");
            Assert.That(Dot(b.Heading, b.Up), Is.EqualTo(0).Within(1e-9));
            turned += step;
            last = b;
        }
        Assert.That(turned, Is.InRange(0.3, 2.5), "it tips over once, gently");
        Assert.That(Dot(last.Heading, Out(last.At, route)), Is.LessThan(0), "and comes down nose first");
    }

    // The playtest's strafing: the ship goes round the planet while the ferry climbs, so the climb's own path moves. The nose is
    // along where the ferry really goes over the ground, not along the path as it stands that moment.
    [Test]
    public void TheNose_IsAlongTheFerrysMotionOverTheGround_WhileTheShipMovesOn()
    {
        const double v = 7670, dt = 0.05;
        double Phase(double s, double t) => Liftoff + Arrive * SpaceportFerryFlight.HopShare * s + t / CargoShuttle.VisitorRoundTripS;
        // In the planet's frame: the dock moves, the pad stands.
        FerryRoute At(double t) => Route((NearDock.X + v * t, NearDock.Y, NearDock.Z)) with { ShipVelocityMps = (v, 0, 0) };
        double worst = 0, without = 0;
        for (double s = 0.01; s < 0.5; s += 0.005)
        {
            var before = SpaceportFerryFlight.Pose(Phase(s, -dt), At(-dt)).At;
            var after = SpaceportFerryFlight.Pose(Phase(s, dt), At(dt)).At;
            double n = Dist(before, after);
            var going = ((after.X - before.X) / n, (after.Y - before.Y) / n, (after.Z - before.Z) / n);
            worst = Math.Max(worst, Angle(SpaceportFerryFlight.Pose(Phase(s, 0), At(0)).Heading, going));
            without = Math.Max(without, Angle(SpaceportFerryFlight.Pose(Phase(s, 0), Route(NearDock)).Heading, going));
        }
        TestContext.WriteLine($"nose off its motion by at most {worst * 180 / Math.PI:0.00} deg, {without * 180 / Math.PI:0.0} deg without the ship's motion");
        Assert.That(worst, Is.LessThan(0.02));
        Assert.That(without, Is.GreaterThan(worst));
    }

    [Test]
    public void TheDroppedBooster_IsDrawnBesideTheFollowedFerry()
    {
        double Phase(double s) => Liftoff + (GateIn - Liftoff) * s;
        var map = new Map(AtPhase(Phase(SpaceportFerryFlight.StageShare - 0.002)));
        map.PinToShip();
        map.Settle();
        Assert.That(map.Traffic.BoostersDropped, Is.EqualTo(0), "still under the ferry");
        map = new Map(AtPhase(Phase(SpaceportFerryFlight.StageShare + 0.001)));
        map.PinToShip();
        map.Settle();
        Assert.That(map.Ferry(0).Pose.Booster, Is.Not.Null);
        Assert.That(map.Traffic.BoostersDropped, Is.EqualTo(1));
    }

    // Every stage meets the next without a jump in place or attitude, over or under the hull, with the dock near or far.
    [TestCase(false)]
    [TestCase(true)]
    public void TheWholeRoundTrip_IsOneContinuousFlight(bool farSide)
    {
        var route = Route(farSide ? FarDock : NearDock, Hull, farSide ? Luna : Earth);
        foreach (double b in new[] { Liftoff, GateIn, Arrive, Leave, GateOut, Touchdown })
        {
            var before = SpaceportFerryFlight.Pose(b - 1e-9, route);
            var after = SpaceportFerryFlight.Pose(b + 1e-9, route);
            Assert.That(before.Stage, Is.Not.EqualTo(after.Stage), $"a hand-over at {b}");
            Assert.That(Dist(before.At, after.At), Is.LessThan(0.5), $"no jump at {b} ({before.Stage} to {after.Stage})");
            Assert.That(Angle(before.Heading, after.Heading), Is.LessThan(2e-3), $"no turn in a step at {b}");
            Assert.That(Angle(before.Up, after.Up), Is.LessThan(2e-3), $"no roll in a step at {b}");
            Assert.That(Math.Abs(before.ShipWeight - after.ShipWeight), Is.LessThan(1e-6), $"drawn against the same end at {b}");
        }

        const int steps = 400_000;
        var last = SpaceportFerryFlight.Pose(0, route);
        var stages = new List<FerryStage> { last.Stage };
        for (int i = 1; i < steps; i++)
        {
            var pose = SpaceportFerryFlight.Pose((double)i / steps, route);
            Assert.That(Dist(pose.At, last.At), Is.LessThan(500), $"at {(double)i / steps}");
            Assert.That(Angle(pose.Heading, last.Heading), Is.LessThan(0.03), $"at {(double)i / steps}");
            Assert.That(Angle(pose.Up, last.Up), Is.LessThan(0.03), $"at {(double)i / steps}");
            Assert.That(Dot(pose.Heading, pose.Up), Is.EqualTo(0).Within(1e-9), "its top square to its nose");
            if (pose.Stage != stages[^1])
                stages.Add(pose.Stage);
            last = pose;
        }
        Assert.That(stages, Is.EqualTo(new[] { FerryStage.OnPad, FerryStage.Ascent, FerryStage.Approach, FerryStage.Docked,
            FerryStage.Departure, FerryStage.Descent, FerryStage.Landed }));
        var docked = SpaceportFerryFlight.Pose(0.5 * (Arrive + Leave), route);
        Assert.That(Dist(docked.At, route.Dock), Is.LessThan(1e-9), "at the docking point half way through the stop");
    }

    [Test]
    public void TheClimb_EndsAtTheGate_HeadedStraightInToTheDock()
    {
        var route = Route(NearDock);
        var gate = SpaceportFerryFlight.Gate(route);
        Assert.That(Dist(gate, route.Dock), Is.EqualTo(SpaceportFerryFlight.GateLengths * L).Within(1e-6));
        var atGate = SpaceportFerryFlight.Pose(GateIn - 1e-12, route);
        Assert.That(Dist(atGate.At, (gate.X, gate.Y, gate.Z + route.LaneM)), Is.LessThan(1e-3), "in at the gate, in the inbound lane");
        var inbound = (route.Dock.X - gate.X, route.Dock.Y - gate.Y, route.Dock.Z - gate.Z);
        double n = Math.Sqrt(Dot(inbound, inbound));
        Assert.That(Angle(atGate.Heading, (inbound.Item1 / n, inbound.Item2 / n, inbound.Item3 / n)), Is.LessThan(2e-3),
            "already flying the approach's line");
        Assert.That(atGate.Thrust, Is.EqualTo(0), "main engines long cut");
    }

    // Over and under 1223 kept: a dock on the far side from the planet is reached over the hull and left under it.
    [Test]
    public void AtTheShip_TheFerryGoesOverTheHullIn_AndUnderItOut()
    {
        var route = Route(FarDock, Hull);
        double clear = CargoShuttle.HullClearShare * L;
        double top = double.MinValue, bottom = double.MaxValue;
        bool pitchedUp = false, pitchedDown = false;
        for (int i = 0; i <= 2000; i++)
        {
            var inbound = SpaceportFerryFlight.Pose(GateIn + (Arrive - GateIn) * i / 2000, route);
            top = Math.Max(top, inbound.At.Z);
            pitchedUp |= inbound.Heading.Z > 0.2;
            if (Hull.Inside(inbound.At.X, inbound.At.Y))
                Assert.That(inbound.At.Z, Is.GreaterThanOrEqualTo(Hull.MaxZ + clear - 1e-6), "over the hull, clear of it");
            var outbound = SpaceportFerryFlight.Pose(Leave + (GateOut - Leave) * i / 2000, route);
            bottom = Math.Min(bottom, outbound.At.Z);
            pitchedDown |= outbound.Heading.Z < -0.2;
            if (Hull.Inside(outbound.At.X, outbound.At.Y))
                Assert.That(outbound.At.Z, Is.LessThanOrEqualTo(Hull.MinZ - clear + 1e-6), "under the hull, clear of it");
        }
        Assert.That(top, Is.GreaterThanOrEqualTo(Hull.MaxZ + clear), "in over the top");
        Assert.That(bottom, Is.LessThanOrEqualTo(Hull.MinZ - clear), "out under the bottom");
        Assert.That(pitchedUp && pitchedDown, Is.True, "pitching into the climb and the drop");

        var straight = Route(NearDock, Hull);
        for (int i = 0; i <= 200; i++)
            Assert.That(SpaceportFerryFlight.Pose(GateIn + (Arrive - GateIn) * i / 200, straight).At.Z,
                Is.EqualTo(straight.LaneM).Within(1e-9), "a near-side dock is flown straight in, in its lane");
    }

    [Test]
    public void TheDescent_FlipsTailFirst_AndLandsOnItsBurn()
    {
        var route = Route(NearDock);
        double span = Touchdown - GateOut;
        for (int i = 1; i < 1000; i++)
        {
            double q = (double)i / 1000, phase = GateOut + span * q;
            var pose = SpaceportFerryFlight.Pose(phase, route);
            var next = SpaceportFerryFlight.Pose(phase + 1e-7, route);
            var travel = (next.At.X - pose.At.X, next.At.Y - pose.At.Y, next.At.Z - pose.At.Z);
            double n = Math.Sqrt(Dot(travel, travel));
            if (n < 1e-9)
                continue;
            double along = Dot(pose.Heading, (travel.Item1 / n, travel.Item2 / n, travel.Item3 / n));
            // At first still turning from the ship to its way, coasting.
            if (q >= 1 - SpaceportFerryFlight.CutoffShare && q < SpaceportFerryFlight.FlipStartShare)
                Assert.That(along, Is.GreaterThan(0.99), $"nose first at {q}");
            else if (q > SpaceportFerryFlight.FlipEndShare)
                Assert.That(along, Is.LessThan(-0.99), $"tail first at {q}");
            if (q > SpaceportFerryFlight.FlipEndShare + 0.05)
                Assert.That(pose.Thrust, Is.EqualTo(1).Within(1e-9), $"landing burn at {q}");
        }
        var last = SpaceportFerryFlight.Pose(Touchdown - 1e-9, route);
        Assert.That(Dist(last.At, Over(route, 0.5)), Is.LessThan(0.01), "down on the pad");
        Assert.That(Angle(last.Heading, route.PadUp), Is.LessThan(1e-3), "nose up the normal at touchdown");
    }

    // ---- the two looks of a Spaceport (SpaceportStyle) ----

    // A route home to a runway 300 m from the pad, or to its tower.
    static FerryRoute Styled(SpaceportStyle style, double gravity = Earth, double shipMps = 0)
    {
        var frame = ColonySurfaceFrame.InWorld(30, 40, 1.1, 0.4, 0.2, R);
        var strip = frame.OffsetM(0, 300, 0);
        return Route(NearDock, gravity: gravity) with
        {
            Style = style,
            Strip = (Centre.X + strip.X, Centre.Y + strip.Y, Centre.Z + strip.Z),
            StripAlong = T(frame.East),
            ShipVelocityMps = (shipMps, 0, 0),
        };
    }

    [Test]
    public void EitherStyle_FliesOneContinuousRoundTrip([Values] SpaceportStyle style, [Values(Earth, Luna)] double gravity, [Values(0.0, 7400.0)] double shipMps)
    {
        var route = Styled(style, gravity, shipMps);
        const int steps = 200_000;
        var last = SpaceportFerryFlight.Pose(0, route);
        for (int i = 1; i < steps; i++)
        {
            double phase = (double)i / steps;
            var pose = SpaceportFerryFlight.Pose(phase, Turning(route, phase));
            Assert.That(Dist(pose.At, last.At), Is.LessThan(1500), $"at {phase}");
            Assert.That(Angle(pose.Heading, last.Heading), Is.LessThan(0.03), $"nose at {phase}");
            Assert.That(Angle(pose.Up, last.Up), Is.LessThan(0.03), $"top at {phase}");
            Assert.That(pose.AltitudeM, Is.GreaterThan(0), $"above the ground at {phase}");
            last = pose;
        }
    }

    // The playtest's docked plume: from the engines' cutoff until the way down nothing burns.
    [Test]
    public void AtTheShip_TheEnginesAreOff([Values] SpaceportStyle style)
    {
        var route = Styled(style);
        for (int i = 0; i <= 1000; i++)
        {
            double phase = GateIn + (GateOut - GateIn) * i / 1000.001;
            Assert.That(SpaceportFerryFlight.Pose(phase, route).Thrust, Is.EqualTo(0), $"at {phase}");
        }
    }

    [Test]
    public void AWingedFerry_GlidesHome_TouchesDownOnTheRunway_AndRollsOutLevel([Values(Earth, Mars)] double gravity)
    {
        var route = Styled(SpaceportStyle.Runway, gravity);
        Assert.That(SpaceportFerryFlight.Glides(route), Is.True);
        double Off((double X, double Y, double Z) at, (double X, double Y, double Z) along)
            => Dot((at.X - route.Strip.X, at.Y - route.Strip.Y, at.Z - route.Strip.Z), along);
        var side = (route.PadUp.Y * route.StripAlong.Z - route.PadUp.Z * route.StripAlong.Y, route.PadUp.Z * route.StripAlong.X - route.PadUp.X * route.StripAlong.Z,
            route.PadUp.X * route.StripAlong.Y - route.PadUp.Y * route.StripAlong.X);

        double last = double.MaxValue;
        for (int i = 1; i < 2000; i++)
        {
            var pose = SpaceportFerryFlight.Pose(GateOut + (Touchdown - GateOut) * i / 2000, route);
            Assert.That(pose.Thrust, Is.EqualTo(0), "gliding");
            Assert.That(pose.AltitudeM, Is.LessThan(last), "always coming down");
            last = pose.AltitudeM;
        }

        // Its last seconds and its touchdown: fast along the runway, hardly sinking, nose along it and a little up, wings level.
        double second = 1 / CargoShuttle.VisitorRoundTripS;
        var down = SpaceportFerryFlight.Pose(Touchdown - 1e-9, route);
        var before = SpaceportFerryFlight.Pose(Touchdown - second, route);
        Assert.That(Dist(down.At, before.At), Is.EqualTo(SpaceportFerryFlight.TouchdownMps).Within(3));
        Assert.That(before.AltitudeM - down.AltitudeM, Is.LessThan(5), "flared");
        Assert.That(Math.Abs(Off(down.At, side)), Is.LessThan(1), "on the middle line");
        Assert.That(Math.Abs(Off(down.At, route.StripAlong)), Is.LessThan(ColonyGroundPatchBuilder.StripLengthM / 2), "on the runway");
        Assert.That(Math.Abs(Dot(down.Heading, route.StripAlong)), Is.GreaterThan(0.99));
        Assert.That(Dot(down.Up, route.PadUp), Is.GreaterThan(0.99));

        // Rolling out: on the ground, straight on, to a stop on the runway, its nose down.
        double rolled = 0;
        var at = down;
        for (int i = 1; i <= 200; i++)
        {
            var pose = SpaceportFerryFlight.Pose(Touchdown + second * SpaceportFerryFlight.RollS * i / 200, route);
            Assert.That(pose.Stage, Is.EqualTo(FerryStage.Landed));
            Assert.That(Off(pose.At, route.PadUp), Is.LessThan(0.2 * L), "on its wheels");
            Assert.That(Math.Abs(Off(pose.At, route.StripAlong)), Is.LessThan(ColonyGroundPatchBuilder.StripLengthM / 2));
            rolled += Dist(pose.At, at.At);
            at = pose;
        }
        Assert.That(rolled, Is.EqualTo(0.5 * SpaceportFerryFlight.TouchdownMps * SpaceportFerryFlight.RollS).Within(5));
        Assert.That(Dot(at.Heading, route.PadUp), Is.EqualTo(0).Within(1e-3));
        Assert.That(Dist(SpaceportFerryFlight.Pose(Touchdown + 0.3 * (1 - Touchdown), route).At, at.At), Is.LessThan(0.01), "and stands there");
    }

    [Test]
    public void ATowersFerry_ComesDownOnItsEngines_IntoTheArms([Values(Earth, Luna)] double gravity)
    {
        var route = Styled(SpaceportStyle.CatchTower, gravity);
        Assert.That(SpaceportFerryFlight.Glides(route), Is.False);
        foreach (double share in new[] { 0.07, 0.03, 0.01 })
        {
            var pose = SpaceportFerryFlight.Pose(Touchdown - share * (Touchdown - GateOut), route);
            Assert.That(pose.Thrust, Is.EqualTo(1).Within(1e-6), "on its burn");
            var held = Over(route, SpaceportFerryFlight.CatchLengths);
            var off = (pose.At.X - held.X, pose.At.Y - held.Y, pose.At.Z - held.Z);
            double height = Dot(off, route.PadUp);
            Assert.That(Math.Sqrt(Math.Max(0, Dot(off, off) - height * height)), Is.LessThan(ColonyGroundPatchBuilder.ArmsApartM * 1.5), "straight down between the arms");
        }
        var caught = SpaceportFerryFlight.Pose(Touchdown + 0.3 * (1 - Touchdown), route);
        Assert.That(Dist(caught.At, Over(route, SpaceportFerryFlight.CatchLengths)), Is.LessThan(1e-6), "held off the ground");
        Assert.That(Angle(caught.Heading, route.PadUp), Is.LessThan(1e-6), "upright");
        Assert.That(caught.Thrust, Is.EqualTo(0), "its engines cut");
        // Its flaps, at the tail, hang over the arms.
        double arms = ColonyGroundPatchBuilder.ArmsHeightM / L;
        Assert.That(SpaceportFerryFlight.CatchLengths + 0.36, Is.GreaterThan(arms), "the nose flaps are over the arms");
        Assert.That(SpaceportFerryFlight.BoosterCatchLengths + 0.5, Is.EqualTo(arms).Within(0.1), "a caught booster hangs by its grid fins");
    }

    [Test]
    public void ATowersBooster_FliesBack_AndIsCaughtUpright()
    {
        var route = Styled(SpaceportStyle.CatchTower);
        const double stage = SpaceportFerryFlight.StageShare, back = SpaceportFerryFlight.BoosterReturnShare;
        var last = Climb(stage - 1e-7, route).Booster!.Value;
        const int steps = 20_000;
        double burnt = 0;
        for (int i = 0; i < steps; i++)
        {
            var b = Climb(stage + 1e-7 + back * i / steps, route).Booster!.Value;
            Assert.That(Dist(b.At, last.At), Is.LessThan(300), $"no jump at {i}");
            Assert.That(Angle(b.Heading, last.Heading), Is.LessThan(0.01), $"no snap at {i}");
            Assert.That(Dist(b.At, route.Centre) - R, Is.GreaterThan(0), "above the ground");
            burnt += i > steps / 10 && b.Thrust > 0.5 ? 1.0 / steps : 0;
            last = b;
        }
        Assert.That(burnt, Is.InRange(0.1, 0.5), "a burn to turn it round and one to land it");
        var held = Climb(stage + back + 0.2 * SpaceportFerryFlight.BoosterHeldShare, route).Booster!.Value;
        Assert.That(Dist(held.At, Over(route, SpaceportFerryFlight.BoosterCatchLengths)), Is.LessThan(0.1), "in the arms");
        Assert.That(Angle(held.Heading, route.PadUp), Is.LessThan(0.01), "upright");
        Assert.That(held.Thrust, Is.EqualTo(0).Within(1e-6));
        Assert.That(held.Alpha, Is.EqualTo(1));
        Assert.That(Climb(stage + back + SpaceportFerryFlight.BoosterHeldShare + 1e-6, route).Booster, Is.Null, "and taken away");
        // Gone before the ferry it launched is home.
        Assert.That(stage + back + SpaceportFerryFlight.BoosterHeldShare, Is.LessThan(1));
    }

    // The playtest's staging pop: seen from the ferry, the booster starts back from rest where it was, and gathers way.
    [Test]
    public void TheDroppedBooster_LeavesTheFerryFromRest([Values] SpaceportStyle style)
    {
        var route = Styled(style, shipMps: 7400);
        const double stage = SpaceportFerryFlight.StageShare;
        // A frame at a sixtieth of a second, the game at a minute a second: one game second.
        double frame = 1 / (CargoShuttle.VisitorRoundTripS * Arrive * SpaceportFerryFlight.HopShare);
        double Gap(double s)
        {
            var pose = Climb(s, Turning(route, Liftoff + Arrive * SpaceportFerryFlight.HopShare * s));
            return Dist(pose.At, pose.Booster!.Value.At) / L;
        }
        double last = Gap(stage - 1e-9), step = 0;
        Assert.That(last, Is.EqualTo(SpaceportFerryFlight.BoosterOffset).Within(1e-6));
        for (int i = 1; i <= 60; i++)
        {
            double gap = Gap(stage + i * frame);
            Assert.That(gap - last, Is.GreaterThanOrEqualTo(-1e-6).And.LessThan(step + (i <= 10 ? 0.05 : 0.4)), $"gathering way, second {i}");
            step = gap - last;
            last = gap;
        }
        Assert.That(last, Is.GreaterThan(5), "well clear a minute on");
    }

    // ---- on the map: the pad at building scale, and the camera riding one ferry ----

    const int ShipId = 10, ColonyId = 20, PlanetId = 30;
    const double Lat = 20, Lon = -60;
    static readonly Vector3 PlanetAt = new(1.49e11, 2.1e9, 0);
    static readonly ColonyPadAnchor Pad = new(12, -20, 6, ColonyPadSource.SpaceportPad);

    sealed class Moving : IPosition
    {
        public Vector3 At;
        public Vector3 AbsolutePosition => At;
        public Vector3 RelativePosition => At;
    }

    // A planet, a ship in a 400 km orbit over the colony's side of it, its Spaceport transfer (10 kg/s, the default Spaceport: four
    // ferries), the map's traffic layer and a camera, run frame by frame at a game time set by Now.
    sealed class Map
    {
        public DateTime Now;
        // How the colony's Spaceport looks (its runway 120 m north of the site).
        public SpaceportStyle Style;
        // The side of the planet the ship is on, quarter turns.
        public int Quarter;
        public readonly Moving ShipPosition = new();
        public readonly SysBodyIcon Body;
        public readonly ShipIcon Ship;
        public readonly PlanetaryTrafficLayer Traffic = new();
        public readonly Camera Camera = new(() => new Vector2(1280, 720));
        readonly Dictionary<int, Icon> _ships = new(), _bodies = new();
        readonly HashSet<int> _culled = new();

        public Map(DateTime now)
        {
            Now = now;
            Body = new SysBodyIcon(new EntitySnapshot
            {
                Id = PlanetId,
                Kind = BodyKind.Planet,
                Views = new IComponentView[] { new MassVolumeView(5.97e24, R, 5.5) },
            }, "sys", new StaticPosition(PlanetAt), R / MetresPerAu);
            MoveShip();
            var view = new CargoShuttleView(ColonyId, PlanetId, R, null, 1e6, 10, 0, 0);
            Ship = new ShipIcon(ShipPosition, null, (200, 200, 200), null, shuttles: view, shuttlePartner: new StaticPosition(PlanetAt),
                clock: () => Now, ferryGround: Ground);
            _ships[ShipId] = Ship;
            _bodies[PlanetId] = Body;
        }

        FerryGround? Ground()
        {
            var frame = Body.SurfaceInWorld(Lat, Lon);
            return FerryGround.Of(Body.WorldPosition_m, frame, Pad) with
            {
                GravityMps2 = Body.GravityMps2,
                Style = Style,
                StripM = Body.WorldPosition_m + frame.OffsetM(0, 120, 0),
                StripAlong = frame.East,
            };
        }

        // The ship goes round its orbit, starting over the colony's side of the planet; slowly (a fiftieth of low orbit's speed), so it
        // stays on the viewer's side for the whole round trip and the ferry is never behind the planet's disc.
        public void MoveShip()
        {
            double angle = -0.9 + Quarter * Math.PI / 2 + 7670 / 50 / (R + AltitudeM) * (Now - Start).TotalSeconds;
            ShipPosition.At = PlanetAt + new Vector3(Math.Cos(angle), Math.Sin(angle), 0) * (R + AltitudeM);
        }

        public void Frame()
        {
            MoveShip();
            var matrix = Camera.GetZoomMatrix();
            Ship.OnFrameUpdate(matrix, Camera);
            Body.OnFrameUpdate(matrix, Camera);
            Traffic.Update(null!, Camera, Now, _ships, _bodies, _culled);
        }

        public Vector3? Anchor(int id) => id == ShipId ? ShipPosition.At : id is PlanetId or ColonyId ? PlanetAt : null;

        public TrafficVehicle Vehicle(int index)
            => Traffic.Vehicles.Single(v => v.Key == new TrafficVehicleKey(TrafficVehicleKind.Shuttle, ShipId, -1, index));

        public SpaceportFerry Ferry(int index) => Ship.Ferries.Single(f => f.Index == index);

        // Pinned to the colony, zoomed to building scale on its pad (orthographic, tilted), as the colony pin puts it.
        public void PinToColony()
        {
            Camera.PinToPositionForTest(ColonyId, new StaticPosition(PlanetAt));
            Camera.PinnedOnSurface = true;
            Camera.RenderZoom = 1;
            Camera.SetZoomLevel((float)Camera.MaxZoomLevel);
            Camera.SnapView();
            Camera.PlaceAt(ColonyPin.CameraPoint(Camera, PlanetAt, Body.SurfaceInView(Camera, Lat, Lon), Pad.EastM, Pad.NorthM, Pad.UpM));
        }

        // Pinned to the ship, zoomed to ship scale (tilted, in perspective).
        public void PinToShip()
        {
            Camera.PinToPositionForTest(ShipId, ShipPosition);
            Camera.RenderZoom = 1;
            Camera.SetZoomLevel((float)(Camera.MaxZoomLevel / 8));
            Camera.SnapView();
        }

        public Vector3 Site => FerryGround.Of(PlanetAt, Body.SurfaceInWorld(Lat, Lon), ColonyPadAnchor.SiteCentre).PadM;

        public FollowCamera FollowCamera() => new(!Camera.HasFocus && Camera.PinnedOnSurface ? Site : Camera.FocusM, Camera.ZoomLevel,
            Camera.IsPinnedToEntity ? Camera.PinnedEntityGuid : null, Camera.ManualPans);

        // One frame of a follow as the map runs it (SystemMapRendering.Update): the view tilted and turned, the followed ferry flown on
        // to now, the camera on it, then everything placed on screen.
        public void Follow(TrafficFollowController follow, double realDt)
        {
            MoveShip();
            Camera.AdvanceView(realDt);
            Camera.SteerOverGround(realDt);
            if (follow.Target is { } target)
            {
                Ship.FlyFerries();
                Traffic.RefreshFerry(target, Ship);
            }
            if (follow.Step(realDt, FollowCamera(), Traffic.Vehicles, Anchor) is { } command)
            {
                if (command.Zoom is { } z)
                    Camera.SetZoomLevel((float)z);
                Camera.LookAt(command.WorldM, PlanetAt, R);
            }
            Traffic.Followed = follow.Target;
            Frame();
        }

        // Follows ferry 0 with the game paused until the camera has settled on it.
        public TrafficFollowController Settle()
        {
            var follow = new TrafficFollowController();
            Frame();
            follow.Start(Vehicle(0), new[] { ShipId }, "sys", FollowCamera(), Anchor);
            for (int i = 0; i < 240; i++)
                Follow(follow, 1.0 / 60);
            return follow;
        }
    }

    static readonly DateTime Start = new(2060, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    // The game time at which ferry 0 of four is at phase of a round trip that loops by the clock (CargoShuttle.Looping).
    static DateTime AtPhase(double phase)
    {
        double lap = CargoShuttle.VisitorRoundTripS * 1.75;
        double into = Start.Ticks / (double)TimeSpan.TicksPerSecond % lap;
        return Start.AddSeconds(lap - into + phase * CargoShuttle.VisitorRoundTripS);
    }

    [Test]
    public void AtBuildingScale_OnTheColonyPin_TheFerryStandsOnThePad_DrawnAsItsModel()
    {
        var map = new Map(AtPhase(0.9 * Liftoff));
        map.PinToColony();
        map.Frame();

        Assert.That(PlanetaryTraffic.Visibility(map.Body.TrueRadiusPx), Is.EqualTo(0), "the planet is far past the planet zoom's limit");
        double ppm = TrueScaleOutline.PixelsPerMetre(map.Camera.ZoomLevel);
        Assert.That(PlanetaryTrafficLayer.FerryModelShare(L * ppm), Is.EqualTo(1), "a ferry this big on screen is its 3D model");
        var ferry = map.Ferry(0);
        Assert.That(ferry.Pose.Stage, Is.EqualTo(FerryStage.OnPad));
        var vehicle = map.Vehicle(0);
        Assert.That(vehicle.Shown, Is.True, "drawn at building scale");
        Assert.That(map.Traffic.LastDrawn, Is.GreaterThanOrEqualTo(1));

        // The camera is on the pad as the patch draws it; the ferry stands right there, in the middle of the screen, on its booster.
        Assert.That((map.ShipPosition.At + vehicle.OffsetM - ferry.AtM).Length(), Is.LessThan(1 / ppm), "the vehicle is where the ferry is");
        var up = map.Ship.FerryToWorld(ferry.Route.PadUp) - map.Ship.FerryToWorld((0, 0, 0));
        var (screen, _, _) = PlanetaryTrafficLayer.FerryOnScreen(map.Camera, map.Body.Frame(map.Camera), new Vector3(PlanetAt.X, PlanetAt.Y, 0), R,
            ferry.AtM - up * (SpaceportFerryFlight.CatchLengths * L),
            map.ShipPosition.At, default, 0);
        Assert.That(screen.X, Is.EqualTo(640).Within(0.5));
        Assert.That(screen.Y, Is.EqualTo(360).Within(0.5));
    }

    [Test]
    public void ThePad_TurnsWithTheBody_AndTheFerryOnItWithIt()
    {
        var frame0 = ColonySurfaceFrame.InWorld(Lat, Lon, 0.0, 0.4, 0.2, R);
        var frame1 = ColonySurfaceFrame.InWorld(Lat, Lon, 0.01, 0.4, 0.2, R);
        var g0 = FerryGround.Of(PlanetAt, frame0, Pad);
        var g1 = FerryGround.Of(PlanetAt, frame1, Pad);
        Assert.That((g1.PadM - g0.PadM).Length(), Is.GreaterThan(1e4), "a hundredth of a turn moves the pad tens of kilometres");
        Assert.That((g0.PadM - new Vector3(PlanetAt.X, PlanetAt.Y, 0) - frame0.OffsetM(Pad)).Length(), Is.LessThan(1e-6));
        Assert.That((g1.Up - frame1.Up).Length(), Is.LessThan(1e-12), "its normal turns with it");
    }

    // Follow Shuttle rides one ferry from its pad up to the ship and back down, without losing it, letting go or lagging a frame.
    [TestCase(true)]
    [TestCase(false)]
    public void FollowShuttle_RidesOneFerry_FromThePadToTheShipAndBack(bool fromColony)
    {
        var map = new Map(AtPhase(0.5 * Liftoff));
        if (fromColony)
            map.PinToColony();
        else
            map.PinToShip();
        map.Frame();
        var follow = new TrafficFollowController();
        var key = new TrafficVehicleKey(TrafficVehicleKind.Shuttle, ShipId, -1, 0);
        int[] focus = { fromColony ? ColonyId : ShipId };
        var offer = TrafficFollowController.Offer(map.Traffic.Vehicles, focus);
        Assert.That(offer?.Key.Kind, Is.EqualTo(TrafficVehicleKind.Shuttle), "the button offers a ferry");
        follow.Start(map.Vehicle(0), focus, "sys", map.FollowCamera(), map.Anchor);
        double zoom = map.Camera.ZoomLevel;

        const double realDt = 1.0 / 60, gameDt = 2;
        var stages = new List<FerryStage>();
        int frame = 0;
        for (; frame < 4000; frame++)
        {
            map.Now = map.Now.AddSeconds(gameDt);
            map.Follow(follow, realDt);

            var ferry = map.Ferry(0);
            if (stages.Count == 0 || stages[^1] != ferry.Pose.Stage)
                stages.Add(ferry.Pose.Stage);
            if (follow.Mode == TrafficFollowController.FollowMode.Lingering)
                break;
            Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Following), $"still following at frame {frame}");
            Assert.That(follow.Target, Is.EqualTo(key), "the same ferry all the way");
            Assert.That(map.Camera.HasFocus, Is.True, "looking at the ferry, not at the map's plane");
            var vehicle = map.Vehicle(0);
            Assert.That(vehicle.Shown, Is.True, $"drawn at frame {frame} ({ferry.Pose.Stage})");
            if (frame * realDt > TrafficFollowController.TransitionSeconds + 0.05)
            {
                var (screen, scale) = map.Camera.NearFocus(ferry.AtM);
                Assert.That(scale, Is.EqualTo(1).Within(1e-6), "at its true size");
                Assert.That((screen - new Vector2(640, 360)).Length(), Is.LessThan(1),
                    $"the ferry in the middle of the screen, to the pixel, at frame {frame} ({ferry.Pose.Stage})");
                Assert.That(map.Traffic.LastDrawn, Is.GreaterThanOrEqualTo(1), $"and drawn there at frame {frame} ({ferry.Pose.Stage})");
            }
        }
        Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Lingering), "down on the pad: lingering there");
        Assert.That(follow.Target, Is.EqualTo(key));
        Assert.That(stages, Is.EqualTo(new[] { FerryStage.OnPad, FerryStage.Ascent, FerryStage.Approach, FerryStage.Docked,
            FerryStage.Departure, FerryStage.Descent, FerryStage.Landed }), "pad, up, docked, down, pad");
        Assert.That(map.Camera.ZoomLevel, Is.EqualTo(zoom), "the player's zoom kept");
    }

    // ---- what the ride shows: the ferry framed, and the planet under it by the camera's height alone ----

    static double At(FerryStage stage) => stage switch
    {
        FerryStage.OnPad => 0.05 * Liftoff, // still fading in, out of the hangar
        FerryStage.Ascent => Liftoff + 0.5 * (GateIn - Liftoff),
        FerryStage.Approach => 0.5 * (GateIn + Arrive),
        FerryStage.Docked => 0.5 * (Arrive + Leave),
        FerryStage.Departure => 0.5 * (Leave + GateOut),
        FerryStage.Descent => 0.5 * (GateOut + Touchdown),
        _ => 0.5 * (Touchdown + 1),
    };

    // Paused, from a pinned ship on either side of its planet (the far one has the planet between the ship and the viewer: nothing
    // of the flight was drawn from there).
    [Test]
    public void Following_WhilePaused_FramesTheFerryAtEveryStage([Values] FerryStage stage, [Values(0, 1, 2, 3)] int quarter)
    {
        var map = new Map(AtPhase(At(stage))) { Quarter = quarter };
        map.PinToShip();
        var follow = map.Settle();
        Assert.That(SpaceportFerryFlight.StageAt(At(stage)), Is.EqualTo(stage));
        Assert.That(map.Ferry(0).Pose.Stage, Is.EqualTo(stage));
        if (stage != FerryStage.Landed)
            Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Following));
        else
            return; // down: it lingers and goes back
        var (screen, scale) = map.Camera.NearFocus(map.Ferry(0).AtM);
        Assert.That((screen - new Vector2(640, 360)).Length(), Is.LessThan(0.5), "in the middle of the screen");
        double lengthPx = L * TrueScaleOutline.PixelsPerMetre(map.Camera.ZoomLevel) * scale;
        // Near the ship the view goes out as far as it takes to have the ship in it too.
        double leastPx = stage is FerryStage.Approach or FerryStage.Departure ? TrafficFollowController.FerryWithShipPx : TrafficFollowController.FerryMinPx;
        Assert.That(lengthPx, Is.InRange(leastPx, TrafficFollowController.FerryMaxPx), "big enough to see, small enough to frame");
        Assert.That(map.Vehicle(0).Shown, Is.True);
        Assert.That(map.Traffic.LastDrawn, Is.GreaterThanOrEqualTo(1), "and drawn");
        var up = map.Camera.FocusM - PlanetAt;
        var (_, _, facing) = MapFrames.WorldToView(up.X / up.Length(), up.Y / up.Length(), up.Z / up.Length(), map.Camera.TiltRad, map.Camera.Azimuth);
        Assert.That(facing, Is.GreaterThan(0.6), "the ground under it faces the viewer: no tile seen edge-on");
    }

    // Which way is up over the ground at a world point, in the view (X right, Y up the screen, Z toward the viewer).
    static (double X, double Y, double Z) UpInView(Camera camera, Vector3 at)
    {
        var up = (at - PlanetAt) * (1 / (at - PlanetAt).Length());
        return MapFrames.WorldToView(up.X, up.Y, up.Z, camera.TiltRad, camera.Azimuth);
    }

    // The playtest's sideways ground: over any site, at any height, the ground is at the bottom of the screen.
    [Test]
    public void FollowingOverASite_ItsUpIsStraightUpTheScreen([Values(-88.0, -52.0, 0.0, 38.0, 75.0)] double lat,
        [Values(-170.0, -60.0, 100.0)] double lon, [Values(0.0, 4e5)] double heightM)
    {
        var map = new Map(AtPhase(0));
        var frame = map.Body.SurfaceInWorld(lat, lon);
        var camera = new Camera(() => new Vector2(1280, 720));
        camera.SetZoomLevel((float)(4 * MetresPerAu));
        camera.RenderZoom = 1;
        var at = PlanetAt + frame.Up * (R + heightM);
        camera.LookAt(at, PlanetAt, R);
        camera.SnapView();
        for (int i = 0; i < 240; i++)
            camera.SteerOverGround(1.0 / 60);
        camera.LookAt(at, PlanetAt, R);
        var up = UpInView(camera, at);
        Assert.That(up.X, Is.EqualTo(0).Within(Math.Abs(lat) > 80 ? 0.05 : 1e-3), "not leaning");
        Assert.That(up.Y, Is.GreaterThan(0.75), "up the screen");
        // What is drawn agrees: the planet's middle straight under the site, and a point above the site over it on screen.
        map.Body.OnFrameUpdate(camera.GetZoomMatrix(), camera);
        var planet = map.Body.Frame(camera);
        Assert.That((planet.CentreX - 640) / planet.RadiusPx, Is.EqualTo(0).Within(0.06));
        Assert.That(planet.CentreY, Is.GreaterThan(360));
        var above = camera.NearFocus(at + frame.Up * 20).Screen;
        Assert.That(above.Y, Is.LessThan(330));
        // And the view let go of is the map's own again, from the same side.
        double tilt = camera.TiltRad;
        camera.ClearFocus();
        Assert.That(camera.TiltRad, Is.EqualTo(Math.Min(Math.Abs(tilt), Camera.MaxUserTiltDegrees * Math.PI / 180)).Within(1e-9),
            "within the player's own tilt");
    }

    // From the pad to the ship the ground stays at the bottom, and the view never turns in a step.
    [Test]
    public void TheRide_KeepsTheGroundAtTheBottom_AndTurnsSmoothly()
    {
        var map = new Map(AtPhase(0.5 * Liftoff));
        map.PinToShip();
        map.Frame();
        var follow = new TrafficFollowController();
        follow.Start(map.Vehicle(0), new[] { ShipId }, "sys", map.FollowCamera(), map.Anchor);
        var last = map.Camera.UserOrbit;
        double lean = 0;
        // 120 game seconds a second: the ground turns under the view fast enough for its easing to trail a few degrees.
        for (int frame = 0; map.Ferry(0).Pose.Stage < FerryStage.Docked; frame++)
        {
            map.Now = map.Now.AddSeconds(2);
            map.Follow(follow, 1.0 / 60);
            var now = map.Camera.UserOrbit;
            if (frame > 180)
            {
                var up = UpInView(map.Camera, map.Ferry(0).AtM);
                lean = Math.Max(lean, Math.Abs(up.X));
                Assert.That(Math.Abs(up.X), Is.LessThan(0.08), $"leaning at frame {frame}");
                Assert.That(up.Y, Is.GreaterThan(0.7), $"up at frame {frame}");
                Assert.That(Math.Abs(Math.IEEERemainder(now.Azimuth - last.Azimuth, 2 * Math.PI)), Is.LessThan(0.02), $"turning at frame {frame}");
                Assert.That(Math.Abs(now.Tilt - last.Tilt), Is.LessThan(0.02), $"tilting at frame {frame}");
            }
            last = now;
        }
        TestContext.Out.WriteLine($"leaned by at most {Math.Asin(lean) * 180 / Math.PI:0.0} deg");
    }

    // The playtest's missing ship and snap on arrival: from the last of the climb to the first of the way down the ship is in the
    // window, and the zoom goes in and out by degrees.
    [Test]
    public void RidingInToTheShipAndOut_TheShipIsInTheWindow_AndTheZoomNeverJumps([Values] SpaceportStyle style)
    {
        var map = new Map(AtPhase(GateIn - 0.03)) { Style = style };
        map.PinToShip();
        var follow = map.Settle();
        double last = map.Camera.ZoomLevel;
        for (int frame = 0; SpaceportFerryFlight.StageAt(map.Ferry(0).Phase) != FerryStage.Descent; frame++)
        {
            map.Now = map.Now.AddSeconds(2);
            map.Follow(follow, 1.0 / 60);
            Assert.That(follow.Mode, Is.EqualTo(TrafficFollowController.FollowMode.Following));
            double zoom = map.Camera.ZoomLevel;
            Assert.That(Math.Abs(Math.Log(zoom / last)), Is.LessThan(1.01 * TrafficFollowController.MaxZoomPerS / 60), $"no jump at frame {frame}");
            last = zoom;
            if (map.Ferry(0).Pose.Stage is FerryStage.Approach or FerryStage.Docked or FerryStage.Departure && frame > 60)
            {
                var ship = map.Camera.ViewCoordinateV2_m(map.ShipPosition.At);
                Assert.That(ship.X, Is.InRange(0, 1280), $"the ship in the window at frame {frame} ({map.Ferry(0).Pose.Stage})");
                Assert.That(ship.Y, Is.InRange(0, 720), $"the ship in the window at frame {frame} ({map.Ferry(0).Pose.Stage})");
            }
        }
    }

    // The playtest's pad camera: it went down into the ground and would not go up over the rocket.
    [Test]
    public void TurnedByThePlayer_TheViewStaysAboveTheGround_AndGoesOverTheTop([Values(-60.0, 0.0, 20.0, 80.0)] double lat, [Values(-60.0, 100.0)] double lon)
    {
        var map = new Map(AtPhase(0));
        var up = map.Body.SurfaceInWorld(lat, lon).Up;
        var camera = new Camera(() => new Vector2(1280, 720));
        camera.PinToPositionForTest(ColonyId, new StaticPosition(PlanetAt));
        camera.SetZoomLevel((float)(4 * MetresPerAu));
        camera.RenderZoom = 1;
        var at = PlanetAt + up * (R + 2 * L);
        camera.LookAt(at, PlanetAt, R);
        camera.SnapView();
        for (int i = 0; i < 240; i++)
            camera.SteerOverGround(1.0 / 60);

        // Z of the ground's up in the view: the sine of how high over the horizontal the viewer stands.
        double Height() => UpInView(camera, at).Z;
        double least = Math.Sin((Camera.LeastElevationDegrees - 0.3) * Math.PI / 180), top = -1, last = Height();
        void Drag(double dy, int times, Action<int> check)
        {
            for (int i = 0; i < times; i++)
            {
                Assert.That(camera.Orbit(0, dy), Is.True);
                Assert.That(Height(), Is.GreaterThan(least), $"in the ground at {i}");
                Assert.That(Math.Abs(Math.Asin(Height()) - Math.Asin(last)), Is.LessThan(0.1), $"no jump at {i}");
                last = Height();
                check(i);
            }
        }
        // Down to the horizon it was on the side of, then all the way over the top to the other.
        Drag(8, 400, _ => { });
        double oneSide = Height();
        Drag(-8, 800, _ => top = Math.Max(top, Height()));
        double otherSide = Height();
        Assert.That(Math.Min(oneSide, otherSide), Is.LessThan(0.2), "down to the ground");
        Assert.That(top, Is.GreaterThan(0.9), "up over the top");
        // Round it too.
        for (int i = 0; i < 400; i++)
        {
            camera.Orbit(8, 0);
            Assert.That(Height(), Is.GreaterThan(least), $"in the ground, turned {i}");
        }
    }

    // The playtest's giant plume: a ferry far from a zoomed-in camera was drawn at a share of the ship's own scale, thousands of times
    // the planet's. Its size now only falls with its distance, and passes from the planet's to the ship's with no step.
    [Test]
    public void ABackgroundFerry_IsDrawnAtTheSizeItsDistanceGivesIt([Values] bool following)
    {
        var map = new Map(AtPhase(At(FerryStage.OnPad)));
        map.PinToShip();
        if (following)
            map.Settle();
        else
            map.Frame();
        var camera = map.Camera;
        var frame = map.Body.Frame(camera);
        var ship = map.ShipPosition.At;
        double shipPpm = TrueScaleOutline.PixelsPerMetre(camera.ZoomLevel), planetPpm = frame.RadiusPx / R, eye = camera.EyeDistance_m();
        var shipScreen = camera.ViewCoordinateV2_m(ship);
        var route = map.Ferry(0).Route;
        double last = 0;
        const int steps = 20000;
        for (int i = 0; i <= steps; i++)
        {
            var pose = Climb((double)i / steps, route);
            var at = map.Ship.FerryToWorld(pose.At);
            var (_, ppm, _) = PlanetaryTrafficLayer.FerryOnScreen(camera, frame, PlanetAt, R, at, ship, shipScreen, shipPpm);
            double beyond = (at - ship).Length() - PlanetaryTrafficLayer.ShipSpaceM;
            if (camera.HasFocus)
                beyond = Math.Min(beyond, (at - camera.FocusM).Length());
            Assert.That(ppm, Is.LessThanOrEqualTo(Math.Max(planetPpm, shipPpm * PlanetaryTrafficLayer.NearScale(beyond, eye)) * (1 + 1e-9)));
            if (!following && beyond > 1e5)
                Assert.That(L * ppm, Is.LessThan(1), $"a speck 100 km off, at {i}");
            if (!following)
                Assert.That(ppm, Is.GreaterThanOrEqualTo(last * (1 - 1e-9)), "bigger only as it comes nearer");
            last = ppm;
        }
        Assert.That(last, Is.EqualTo(shipPpm).Within(1e-6 * shipPpm), "at the gate, the ship's own scale");
    }

    // Zoomed out from the ship, a background ferry shrinks with everything else.
    [Test]
    public void ABackgroundFerry_NeverGrows_ZoomingOut()
    {
        var map = new Map(AtPhase(At(FerryStage.Ascent)));
        map.PinToShip();
        double last = double.MaxValue;
        for (double zoom = Camera.MaxZoomLevel / 8; zoom > 1e6; zoom /= 1.25)
        {
            map.Camera.SetZoomLevel((float)zoom);
            map.Frame();
            var ship = map.ShipPosition.At;
            var (_, ppm, _) = PlanetaryTrafficLayer.FerryOnScreen(map.Camera, map.Body.Frame(map.Camera), PlanetAt, R, map.Ferry(0).AtM, ship,
                map.Camera.ViewCoordinateV2_m(ship), TrueScaleOutline.PixelsPerMetre(map.Camera.ZoomLevel) * map.Camera.PerspectiveScale(ship));
            Assert.That(ppm, Is.LessThanOrEqualTo(last * 1.001), $"at {zoom:0.0e0}");
            Assert.That(L * ppm, Is.LessThan(1), "hundreds of km off");
            last = ppm;
        }
    }

    // Going behind the planet it fades out over the disc's edge.
    [Test]
    public void BehindThePlanet_WhatFliesFadesOut_WithNoStep()
    {
        Assert.That(PlanetaryTraffic.Seen(new Vector3(0, 0.5, 0.9)), Is.EqualTo(1));
        Assert.That(PlanetaryTraffic.Seen(new Vector3(0, 0.5, -0.9)), Is.EqualTo(0));
        double last = 1;
        for (double a = 0; a < Math.PI; a += 1e-3)
        {
            double seen = PlanetaryTraffic.Seen(new Vector3(Math.Sin(a), 0, Math.Cos(a)) * 1.02);
            Assert.That(Math.Abs(seen - last), Is.LessThan(0.03), $"at {a}");
            last = seen;
        }
        Assert.That(last, Is.EqualTo(0));
    }

    // The playtest's clue: at the ship the ride kept the ground's scale, the planet 1e7 px across. It must be what a pinned ship sees.
    [Test]
    public void AtTheShip_ThePlanetIsDrawnAsWhenPinnedToTheShip()
    {
        var map = new Map(AtPhase(At(FerryStage.Docked)));
        map.PinToShip();
        map.Settle();
        var ridden = map.Body.Frame(map.Camera);

        var pinned = new Map(map.Now);
        pinned.PinToShip();
        pinned.Camera.SetZoomLevel(map.Camera.ZoomLevel);
        pinned.Camera.Ease(map.Camera.UserOrbit.Azimuth, map.Camera.UserOrbit.Tilt, 1e3);
        pinned.Frame();
        var still = pinned.Body.Frame(pinned.Camera);
        Assert.That(ridden.RadiusPx, Is.EqualTo(still.RadiusPx).Within(1e-3 * still.RadiusPx));
        Assert.That(ridden.CentreX, Is.EqualTo(still.CentreX).Within(1));
        Assert.That(ridden.CentreY, Is.EqualTo(still.CentreY).Within(1));
        Assert.That(ridden.RadiusPx, Is.LessThan(20 * 720), "a planet, not a wall of texture");
    }

    // The planet's drawing knows nothing of the follow: the same point, zoom and view give the same drawing.
    [Test]
    public void ThePlanetsDrawing_DependsOnlyOnTheCamera([Values(0.0, 500.0, 2e4, 4e5)] double heightM, [Values(0.4, 4.0)] double ppm)
    {
        var map = new Map(AtPhase(0));
        var up = (map.Site - PlanetAt) * (1 / R);
        PlanetFrame See(bool pinned, double fromHeight)
        {
            var camera = new Camera(() => new Vector2(1280, 720));
            if (pinned)
                camera.PinToPositionForTest(ShipId, map.ShipPosition);
            camera.SetZoomLevel((float)(ppm * MetresPerAu));
            camera.RenderZoom = 1;
            camera.LookAt(PlanetAt + up * (R + fromHeight), PlanetAt, R);
            camera.SnapView();
            camera.LookAt(PlanetAt + up * (R + heightM), PlanetAt, R);
            map.Body.OnFrameUpdate(camera.GetZoomMatrix(), camera);
            return map.Body.Frame(camera);
        }
        var fromBelow = See(true, 0);
        var fromAbove = See(false, 1e6);
        Assert.That(fromAbove.RadiusPx, Is.EqualTo(fromBelow.RadiusPx).Within(1e-6 * fromBelow.RadiusPx));
        Assert.That(fromAbove.CentreX, Is.EqualTo(fromBelow.CentreX).Within(0.5));
        Assert.That(fromAbove.CentreY, Is.EqualTo(fromBelow.CentreY).Within(0.5));
    }

    // From the ground's own scale on the pad down to the whole planet's, shrinking all the way up with no step.
    [Test]
    public void ThePlanet_FallsAwaySmoothly_AsTheCameraClimbs()
    {
        const double eye = 100, depth = 0.8 * R;
        static double Scale(double h) => eye / (eye + depth * Camera.GroundShare(h, h, depth, R, eye));
        Assert.That(Scale(0), Is.EqualTo(1).Within(1e-9), "on the ground, at the ground's scale");
        Assert.That(Camera.GroundShare(0.01 * R, 0.01 * R, depth, R, eye), Is.EqualTo(1), "high up, a pinned ship's perspective");
        double last = 1;
        for (double h = 1; h < 0.02 * R; h *= 1.01)
        {
            double s = Scale(h);
            Assert.That(s, Is.LessThanOrEqualTo(last * (1 + 1e-9)), $"never growing at {h}");
            Assert.That(s, Is.GreaterThan(0.93 * last), $"no jump at {h}");
            last = s;
        }
    }

    // A colony tile stays a tile: on the pad its square sides keep their lengths and right angle, to what a view 35° off allows.
    [Test]
    public void OnThePad_TheColonysTilesAreNotSheared([Values(-40.0, 0.0, 20.0, 65.0)] double lat, [Values(-170.0, -60.0, 0.0, 100.0)] double lon)
    {
        var map = new Map(AtPhase(0));
        var frame = map.Body.SurfaceInWorld(lat, lon);
        var camera = new Camera(() => new Vector2(1280, 720));
        camera.SetZoomLevel((float)(4 * MetresPerAu));
        camera.RenderZoom = 1;
        var site = PlanetAt + frame.OffsetM(0, 0, 0);
        camera.LookAt(site, PlanetAt, R);
        camera.SnapView();
        for (int i = 0; i < 240; i++)
            camera.SteerOverGround(1.0 / 60);
        camera.LookAt(site, PlanetAt, R);
        var seen = map.Body.SurfaceInView(camera, lat, lon);
        double cross = Math.Abs(seen.East.X * seen.North.Y - seen.East.Y * seen.North.X);
        Assert.That(cross, Is.GreaterThan(0.6), "a tile keeps most of its area on screen");
    }

    [Test]
    public void TheFerrysZoom_IsThePlayers_WhileTheFerryReadsWell()
    {
        double perM = MetresPerAu;
        Assert.That(TrafficFollowController.FerryZoom(L, 4 * perM), Is.EqualTo(0), "56 px: kept");
        Assert.That(TrafficFollowController.FerryZoom(L, 0.001 * perM) * L / perM, Is.EqualTo(TrafficFollowController.FerryLengthPx).Within(1e-3), "a speck: brought in");
    }

    // Let go part way, the camera keeps looking where it did; a drag moves it on; a pin ends it.
    [Test]
    public void LettingGo_KeepsTheView_UntilSomethingIsPinned()
    {
        var map = new Map(AtPhase(At(FerryStage.Ascent)));
        map.PinToShip();
        map.Settle().Release();
        var before = map.Body.Frame(map.Camera);
        map.Camera.LookAt(map.Camera.FocusM, PlanetAt, R);
        map.Frame();
        Assert.That(map.Body.Frame(map.Camera).RadiusPx, Is.EqualTo(before.RadiusPx).Within(1e-6 * before.RadiusPx));
        var focus = map.Camera.FocusM;
        map.Camera.WorldOffset_m(100, 0);
        Assert.That((map.Camera.FocusM - focus).Length() * TrueScaleOutline.PixelsPerMetre(map.Camera.ZoomLevel), Is.EqualTo(100).Within(0.5));
        map.PinToShip();
        Assert.That(map.Camera.HasFocus, Is.False);
    }
}
