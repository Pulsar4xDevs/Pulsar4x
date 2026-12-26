using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests;

/// <summary>
/// Shuttle reentry 1226: through air a colony Spaceport's ferry comes home on a shallow arc round the planet, belly first, with a
/// plasma sheath and a fiery wake; on an airless world it keeps the ballistic retro-burn descent.
/// </summary>
[TestFixture]
public class ShuttleReentryTests
{
    const double R = 6.371e6, L = SpaceportShuttle.LengthM;
    static readonly (double X, double Y, double Z) Centre = (0, -(R + 400e3), 0);

    static FerryRoute Under(SpaceportStyle style, bool air, double gravity = 9.81) => new FerryRoute(Centre, R, (Centre.X, Centre.Y + R, Centre.Z), (0, 1, 0), (1, 0, 0), (5, -12, 0),
        CargoShuttle.VisitorLaneShare * L, null, L)
    { GravityMps2 = gravity, Style = style, Strip = (Centre.X, Centre.Y + R, Centre.Z + 300), StripAlong = (0, 0, 1), Atmosphere = air };

    static FerryRoute Offset(SpaceportStyle style, bool air, double gravity = 9.81)
    {
        var frame = ColonySurfaceFrame.InWorld(30, 40, 1.1, 0.4, 0.2, R);
        var at = frame.OffsetM(new ColonyPadAnchor(12, -20, 6, ColonyPadSource.SpaceportPad));
        var strip = frame.OffsetM(0, 300, 0);
        return new FerryRoute(Centre, R, (Centre.X + at.X, Centre.Y + at.Y, Centre.Z + at.Z), (frame.Up.X, frame.Up.Y, frame.Up.Z), (frame.North.X, frame.North.Y, frame.North.Z), (5, -12, 0),
            CargoShuttle.VisitorLaneShare * L, null, L)
        { GravityMps2 = gravity, Style = style, Strip = (Centre.X + strip.X, Centre.Y + strip.Y, Centre.Z + strip.Z), StripAlong = (frame.East.X, frame.East.Y, frame.East.Z), Atmosphere = air };
    }

    static double Leave => CargoShuttle.VisitorLeaveShare;
    static double GateOut => Leave + (1 - Leave) * SpaceportFerryFlight.ApproachShare;
    static double Touchdown => Leave + (1 - Leave) * (SpaceportFerryFlight.ApproachShare + SpaceportFerryFlight.HopShare);
    static double PhaseAt(double q) => GateOut + (Touchdown - GateOut) * q;

    static double Dist((double X, double Y, double Z) a, (double X, double Y, double Z) b)
        => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
    static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    static double Ang((double X, double Y, double Z) a, (double X, double Y, double Z) b)
        => Math.Acos(Math.Clamp(Dot(a, b) / (Math.Sqrt(Dot(a, a)) * Math.Sqrt(Dot(b, b))), -1, 1));

    // Angle round the planet between where it is and where it lands.
    static double Downrange(in FerryPose p, (double X, double Y, double Z) home)
    {
        var a = (p.At.X - Centre.X, p.At.Y - Centre.Y, p.At.Z - Centre.Z);
        var h = (home.X - Centre.X, home.Y - Centre.Y, home.Z - Centre.Z);
        return Ang(a, h);
    }

    // Flight path angle below the local horizontal, degrees.
    static double PathAngle(double phase, in FerryRoute route)
    {
        var a = SpaceportFerryFlight.Pose(phase - 1e-5, route).At;
        var b = SpaceportFerryFlight.Pose(phase + 1e-5, route).At;
        var v = (b.X - a.X, b.Y - a.Y, b.Z - a.Z);
        var r = (a.X - Centre.X, a.Y - Centre.Y, a.Z - Centre.Z);
        return Math.Asin(Math.Clamp(-Dot(v, r) / (Math.Sqrt(Dot(v, v)) * Math.Sqrt(Dot(r, r))), -1, 1)) * 180 / Math.PI;
    }

    [Test]
    public void ThroughAir_AFerryFromOverhead_SweepsRoundThePlanet_InsteadOfDroppingStraightDown([Values] SpaceportStyle style)
    {
        var air = Under(style, true);
        var none = Under(style, false);
        var home = SpaceportFerryFlight.Pose(Touchdown, air).At;
        double maxAir = 0, maxNone = 0;
        for (int i = 0; i <= 200; i++)
        {
            double q = i / 200.0;
            maxAir = Math.Max(maxAir, Downrange(SpaceportFerryFlight.Pose(PhaseAt(q), air), home));
            maxNone = Math.Max(maxNone, Downrange(SpaceportFerryFlight.Pose(PhaseAt(q), none), home));
        }
        Assert.That(maxNone, Is.LessThan(5 * Math.PI / 180), "without air it drops nearly straight down");
        Assert.That(maxAir, Is.GreaterThan(60 * Math.PI / 180), "through air it swings far round the planet");

        // Early on the way down it flies nearly along the ground, where without air it falls straight down.
        Assert.That(PathAngle(PhaseAt(0.1), none), Is.GreaterThan(80));
        Assert.That(Math.Abs(PathAngle(PhaseAt(0.1), air)), Is.LessThan(20));
        // And through the middle of the entry it is still shallow.
        // Past the hook where it turns round, along the corridor home.
        for (double q = 0.55; q <= 0.8; q += 0.05)
            Assert.That(Math.Abs(PathAngle(PhaseAt(q), air)), Is.LessThan(20), $"shallow at {q}");
    }

    [Test]
    public void ThroughAir_TheWayDown_StaysAboveTheGround_ArrivesAtTheSite_AndIsContinuous([Values] SpaceportStyle style, [Values(false, true)] bool offset)
    {
        var route = offset ? Offset(style, true) : Under(style, true);
        var dry = offset ? Offset(style, false) : Under(style, false);
        int steps = 100_000;
        var last = SpaceportFerryFlight.Pose(0, route);
        for (int i = 1; i < steps; i++)
        {
            double ph = (double)i / steps;
            var p = SpaceportFerryFlight.Pose(ph, route);
            Assert.That(p.AltitudeM, Is.GreaterThan(0), $"above the ground at {ph}");
            Assert.That(Dist(p.At, last.At), Is.LessThan(4000), $"no jump at {ph}");
            Assert.That(Ang(p.Heading, last.Heading), Is.LessThan(0.12), $"no snap of the nose at {ph}");
            Assert.That(Ang(p.Up, last.Up), Is.LessThan(0.12), $"no snap of the top at {ph}");
            last = p;
        }
        // Same place at the gate and at touchdown as the old descent, so the stitched flight still meets.
        Assert.That(Dist(SpaceportFerryFlight.Pose(GateOut + 1e-9, route).At, SpaceportFerryFlight.Pose(GateOut + 1e-9, dry).At), Is.LessThan(1));
        Assert.That(Dist(SpaceportFerryFlight.Pose(Touchdown - 1e-9, route).At, SpaceportFerryFlight.Pose(Touchdown - 1e-9, dry).At), Is.LessThan(1));
        Assert.That(Ang(SpaceportFerryFlight.Pose(GateOut + 1e-9, route).Heading, SpaceportFerryFlight.Pose(GateOut - 1e-9, route).Heading), Is.LessThan(2e-3));
    }

    [Test]
    public void TheClimb_IsTheSameThroughAir()
    {
        foreach (var style in new[] { SpaceportStyle.Runway, SpaceportStyle.CatchTower })
        {
            var air = Offset(style, true);
            var dry = Offset(style, false);
            for (int i = 0; i <= 500; i++)
            {
                double ph = Leave * i / 500.0;
                var a = SpaceportFerryFlight.Pose(ph, air);
                var d = SpaceportFerryFlight.Pose(ph, dry);
                Assert.That(Dist(a.At, d.At), Is.LessThan(1e-6));
                Assert.That(Ang(a.Heading, d.Heading), Is.LessThan(1e-9));
                Assert.That(a.Heat, Is.EqualTo(0));
            }
        }
    }

    [Test]
    public void PlasmaHeat_PeaksMidEntry_AndIsZeroElsewhere([Values] SpaceportStyle style)
    {
        var route = Offset(style, true);
        double peak = 0, peakQ = 0;
        for (int i = 0; i <= 1000; i++)
        {
            double ph = i / 1000.0;
            var p = SpaceportFerryFlight.Pose(ph, route);
            if (p.Stage != FerryStage.Descent)
                Assert.That(p.Heat, Is.EqualTo(0), $"no plasma outside the way down at {ph}");
            if (p.Heat > peak) { peak = p.Heat; peakQ = (ph - GateOut) / (Touchdown - GateOut); }
        }
        Assert.That(peak, Is.GreaterThan(0.95));
        Assert.That(peakQ, Is.InRange(0.2, 0.6), "peaks mid-entry");
        Assert.That(SpaceportFerryFlight.Pose(PhaseAt(0.0) + 1e-6, route).Heat, Is.EqualTo(0), "not yet at the gate");
        Assert.That(SpaceportFerryFlight.Pose(Touchdown - 1e-6, route).Heat, Is.EqualTo(0), "gone by touchdown");
        Assert.That(SpaceportFerryFlight.Pose(PhaseAt(0.9), route).Heat, Is.EqualTo(0), "gone on the final approach");

        var airless = Offset(style, false);
        for (int i = 0; i <= 1000; i++)
            Assert.That(SpaceportFerryFlight.Pose(i / 1000.0, airless).Heat, Is.EqualTo(0));
    }

    [Test]
    public void BothStyles_HaveAPlasmaSheath_OnTheBelly_TrailingAft([Values] SpaceportStyle style)
    {
        var mesh = ShuttleReentryPlasma.Sheath(style, 0.8);
        Assert.That(mesh.TriangleCount, Is.GreaterThan(50));
        Assert.That(mesh.Parts.Any(p => p == DropPodCapsule.ReentryCore), Is.True, "hot core");
        Assert.That(mesh.Parts.Any(p => p == DropPodCapsule.ReentryOuter), Is.True, "outer plasma");
        float minZ = float.MaxValue, maxZ = float.MinValue, minX = float.MaxValue;
        for (int i = 0; i < mesh.Points.Length; i += 3)
        {
            minX = Math.Min(minX, mesh.Points[i]);
            minZ = Math.Min(minZ, mesh.Points[i + 2]);
            maxZ = Math.Max(maxZ, mesh.Points[i + 2]);
        }
        Assert.That(minZ, Is.LessThan(-0.08), "reaches below the belly");
        Assert.That(maxZ, Is.LessThan(0.12), "stays on the windward side");
        Assert.That(minX, Is.LessThan(-1.0), "wake trails aft");
        Assert.That(ShuttleReentryPlasma.CachedSheath(style, 0.8), Is.SameAs(ShuttleReentryPlasma.CachedSheath(style, 0.8)));
    }

    [Test]
    public void AShipsSheath_CoversTheWindwardHalfOfItsHull_AndTrailsFurtherTheHotterItBurns()
    {
        (float MinX, float MaxX, float MinY, float MaxY, float MinZ, float MaxZ) Box(double heat)
        {
            var mesh = ShuttleReentryPlasma.HullSheath(60, 12, heat);
            Assert.That(mesh.Parts.Any(p => p == DropPodCapsule.ReentryCore) && mesh.Parts.Any(p => p == DropPodCapsule.ReentryOuter), Is.True);
            float[] Of(int axis) => mesh.Points.Where((_, i) => i % 3 == axis).ToArray();
            return (Of(0).Min(), Of(0).Max(), Of(1).Min(), Of(1).Max(), Of(2).Min(), Of(2).Max());
        }
        var mild = Box(0.2);
        var hot = Box(1);
        foreach (var box in new[] { mild, hot })
        {
            Assert.That(box.MaxX, Is.InRange(30, 34), "just ahead of the nose");
            Assert.That(box.MaxY, Is.InRange(6, 9), "just outside the hull");
            Assert.That(box.MinY, Is.EqualTo(-box.MaxY).Within(1e-3));
            Assert.That(box.MinZ, Is.InRange(-9, -5.5));
            Assert.That(box.MaxZ, Is.LessThan(0.1), "stays on the windward side");
        }
        Assert.That(hot.MinX, Is.LessThan(mild.MinX - 30));
    }

    [Test]
    public void ThroughAir_TheFerry_FliesBellyFirst_ThenLandsAsBefore([Values] SpaceportStyle style)
    {
        var route = Offset(style, true);
        var dry = Offset(style, false);
        // Mid entry: nose up off its way.
        double ph = PhaseAt(0.45);
        var p = SpaceportFerryFlight.Pose(ph, route);
        var a = SpaceportFerryFlight.Pose(ph - 1e-5, route).At;
        var b = SpaceportFerryFlight.Pose(ph + 1e-5, route).At;
        var v = (b.X - a.X, b.Y - a.Y, b.Z - a.Z);
        double aoa = Ang(p.Heading, v) * 180 / Math.PI;
        if (style == SpaceportStyle.Runway)
            Assert.That(aoa, Is.InRange(30, 50), "winged ferry about 40 degrees nose up");
        else
            Assert.That(aoa, Is.InRange(55, 80), "tower ferry belly flop about 65 degrees");

        // Landing unchanged: same attitude at touchdown.
        var end = SpaceportFerryFlight.Pose(Touchdown - 1e-7, route);
        var endDry = SpaceportFerryFlight.Pose(Touchdown - 1e-7, dry);
        Assert.That(Ang(end.Heading, endDry.Heading), Is.LessThan(1e-3));
        if (style == SpaceportStyle.CatchTower)
            Assert.That(SpaceportFerryFlight.Pose(Touchdown - 0.02 * (Touchdown - GateOut), route).Thrust, Is.EqualTo(1).Within(1e-6), "landing burn");
    }

    [Test]
    public void Airless_KeepsTheBallisticDescent([Values] SpaceportStyle style)
    {
        var airless = Offset(style, false, 1.62);
        var span = Touchdown - GateOut;
        for (int i = 1; i < 200; i++)
        {
            double q = i / 200.0;
            var p = SpaceportFerryFlight.Pose(GateOut + span * q, airless);
            if (style == SpaceportStyle.CatchTower && q > SpaceportFerryFlight.FlipEndShare + 0.05 && p.Stage == FerryStage.Descent)
                Assert.That(p.Thrust, Is.EqualTo(1).Within(1e-9), "retro burn");
            Assert.That(p.Heat, Is.EqualTo(0));
        }
    }
}
