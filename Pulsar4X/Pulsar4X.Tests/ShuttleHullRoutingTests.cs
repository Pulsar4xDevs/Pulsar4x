using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests;

/// <summary>
/// Over and under 1223 (playtest: "they should go over and under the ship instead of going through it"): a shuttle whose other end is
/// on the far side of its ship from its door, hatch or fuel node flies over the hull on the way out and under it on the way back,
/// never through it, over the whole round trip; one on the near side flies straight as before.
/// </summary>
[TestFixture]
public class ShuttleHullRoutingTests
{
    // A box hull 50 m long, 10 m across and 8 m high, its middle at the origin.
    const double HalfLength = 25, HalfBeam = 5, HalfHeight = 4;
    static readonly HullEnvelope Hull = new(new double[] { -HalfLength, -HalfBeam, HalfLength, -HalfBeam, HalfLength, HalfBeam, -HalfLength, HalfBeam },
        -HalfHeight, HalfHeight);

    // A two-row bay amidships (its shuttles use their own row's door, whatever side the other end is on), doors at the hull's sides.
    static readonly ShuttleBay Bay = new(-5, 0, 0, 20, 8, 6, HalfBeam, 2500, 1)
    {
        ShuttleCount = 4, ShuttleLengthM = 6, DoorWidthM = 6, DoorHeightM = 3, Decks = 1, DoorXs = new[] { -5.0 },
    };

    // Inside the hull's box grown by margin every way.
    static bool InBox((double X, double Y, double Z) p, double margin)
        => Math.Abs(p.X) < HalfLength + margin && Math.Abs(p.Y) < HalfBeam + margin && Math.Abs(p.Z) < HalfHeight + margin;

    static IEnumerable<double> Phases(double from, double to, int steps = 800)
        => Enumerable.Range(0, steps + 1).Select(i => from + (to - from) * i / steps);

    [Test]
    public void Crosses_OnlyALegThroughOrBesideTheHull()
    {
        Assert.That(Hull.Crosses((0, 10, 0), (0, -10, 0), 1), Is.True, "port to starboard, through the middle");
        Assert.That(Hull.Crosses((0, 10, 0), (0, 500, 0), 1), Is.False, "out from the port side");
        Assert.That(Hull.Crosses((0, 10, 0), (0, -10, 20), 1), Is.True, "partly at the hull's height");
        Assert.That(Hull.Crosses((0, 10, 10), (0, -10, 10), 1), Is.False, "well over the top");
        Assert.That(Hull.Crosses((-5, 5.8, 0), (300, 5.5, 0), 1), Is.True, "along the side, within the margin");
        Assert.That(Hull.Inside(0, 0), Is.True);
        Assert.That(Hull.Inside(0, 6), Is.False);
    }

    [Test]
    public void Envelope_TakesItsHeightFromTheArmour()
    {
        var b = new ModelMeshBuilder();
        b.AddPlaced(CargoShuttle.Model, 0, 0, 0, (1, 0, 0), 10);
        var mesh = b.ToMesh();
        Assert.That(HullEnvelope.Of(Hull.Outline, mesh), Is.Null, "no armour: no envelope");
        var parts = mesh.Parts.Select(_ => ShipMapModel.Hull).ToArray();
        var armour = HullEnvelope.Of(Hull.Outline, mesh with { Parts = parts })!;
        Assert.That(armour.MaxZ, Is.EqualTo(mesh.Points.Where((_, i) => i % 3 == 2).Max()).Within(1e-6));
        Assert.That(armour.MinZ, Is.EqualTo(mesh.Points.Where((_, i) => i % 3 == 2).Min()).Within(1e-6));
        Assert.That(HullEnvelope.Of(null, mesh), Is.Null);
    }

    [Test]
    public void BayShuttle_TargetOnTheFarSide_GoesOverOutAndUnderBack_NeverThroughTheHull()
    {
        double length = Bay.ShuttleLengthM, door = Bay.DoorY + length / 2, lane = 0.15 * length;
        foreach (var target in new (double X, double Y, double Z)[] { (0, -500, 0), (0, -30, 0), (40, -60, 0), (-200, -60, 0) })
        {
            double maxOut = double.MinValue, minBack = double.MaxValue;
            // Out of the port door (+Y) to a target to starboard; the stretch in the bay itself (before the door, after it) is inside.
            foreach (double phase in Phases(0.08, 0.92))
            {
                var pose = CargoShuttle.Pose(phase, (Bay.X, Bay.Y, Bay.Z), door, 1, target, lane, false, Hull, length);
                Assert.That(InBox(pose.At, 0.2 * length), Is.False, $"clear of the hull at {phase:0.###} to {target}: {pose.At}");
                Assert.That(pose.Heading.X * pose.Heading.X + pose.Heading.Y * pose.Heading.Y + pose.Heading.Z * pose.Heading.Z,
                    Is.EqualTo(1).Within(1e-9));
                if (phase < 0.42 && Math.Abs(pose.At.Y) < HalfBeam)
                    maxOut = Math.Max(maxOut, pose.At.Z);
                if (phase > 0.58 && Math.Abs(pose.At.Y) < HalfBeam)
                    minBack = Math.Min(minBack, pose.At.Z);
            }
            Assert.That(maxOut, Is.GreaterThan(HalfHeight), $"over the top on the way out to {target}");
            Assert.That(minBack, Is.LessThan(-HalfHeight), $"under the belly on the way back from {target}");

            // Without the hull it would have flown straight through it (what the player saw).
            Assert.That(Phases(0.08, 0.92).Any(p => InBox(CargoShuttle.Pose(p, (Bay.X, Bay.Y, Bay.Z), door, 1, target, lane, false).At, 0)),
                Is.True, $"the old straight path to {target} goes through the hull");
        }
    }

    [Test]
    public void BayShuttle_TargetOnTheDoorsSide_FliesStraightAsBefore()
    {
        double length = Bay.ShuttleLengthM, door = Bay.DoorY + length / 2, lane = 0.15 * length;
        var target = (0.0, 500.0, 0.0);
        foreach (double phase in Phases(0, 1, 200))
        {
            var routed = CargoShuttle.Pose(phase, (Bay.X, Bay.Y, Bay.Z), door, 1, target, lane, false, Hull, length);
            var straight = CargoShuttle.Pose(phase, (Bay.X, Bay.Y, Bay.Z), door, 1, target, lane, false);
            Assert.That(routed, Is.EqualTo(straight), $"unchanged at {phase}");
        }
    }

    [Test]
    public void BayFleet_BothRows_ToAPartnerOnEitherSide_StayClearOfTheHull()
    {
        // Four shuttles, two from each row's door, over a whole transfer of two trips each; the bay's own space excepted.
        foreach (var target in new (double X, double Y, double Z)[] { (0, 200, 0), (0, -200, 0) })
        {
            int checkedOut = 0;
            foreach (double progress in Phases(0, 1, 600))
            {
                var placed = new List<CargoShuttle.PlacedShuttle>();
                CargoShuttle.AddFleet(new ModelMeshBuilder(), Bay, progress, 4, 2, target, false, null, placed, Hull);
                foreach (var p in placed.Where(p => p.Phase >= 0.08 && p.Phase <= 0.92))
                {
                    Assert.That(InBox(p.At, 0.2 * Bay.ShuttleLengthM), Is.False, $"shuttle {p.Index} at {p.Phase:0.###} to {target}: {p.At}");
                    checkedOut++;
                }
            }
            Assert.That(checkedOut, Is.GreaterThan(500));
        }
    }

    // One visiting Spaceport ferry's middle (the drawn mesh's, so a refuelling one's hold counts too) at progress of its only trip.
    // The planet is a small one, 1 km off to starboard (-Y), so the far end is about 500 m away and the samples near the ship are close.
    static (double X, double Y, double Z)? Visitor(IReadOnlyList<DockingPoint> points, bool fuel, double progress, HullEnvelope? hull)
    {
        var b = new ModelMeshBuilder();
        CargoShuttle.AddVisitors(b, points, fuel, progress, 1, 1, 0, -1000, 500, HalfBeam, null, null, false, hull);
        var m = b.ToMesh();
        var corners = Enumerable.Range(0, m.TriangleCount).Where(k => CargoShuttle.IsShuttle(m.Parts[k]))
            .SelectMany(k => new[] { m.Triangles[3 * k], m.Triangles[3 * k + 1], m.Triangles[3 * k + 2] }).ToList();
        if (corners.Count == 0)
            return null;
        double Mid(int axis) => (corners.Max(i => m.Points[3 * i + axis]) + corners.Min(i => m.Points[3 * i + axis])) / 2.0;
        return (Mid(0), Mid(1), Mid(2));
    }

    [Test]
    public void SpaceportFerry_DockOnTheFarSideFromThePlanet_ComesOverAndLeavesUnder_NeverThroughTheHull()
    {
        double length = CargoShuttle.VisitorLengthM;
        var hatch = new DockingPoint(5, HalfBeam + 1, 0, 1, false);
        var tank = new DockingPoint(-10, HalfBeam + 1, 1, 1, true) { HullY = HalfBeam };
        foreach (var (point, fuel) in new[] { (hatch, false), (tank, true) })
        {
            // The planet to starboard (-Y), the dock to port: the whole round trip, planet end to dock and back.
            bool over = false, under = false, oldThrough = false;
            foreach (double progress in Phases(0, 0.9999, 1200))
            {
                var at = Visitor(new[] { point }, fuel, progress, Hull)!.Value;
                Assert.That(InBox(at, 0.2 * length), Is.False, $"{(fuel ? "tank" : "hatch")} at {progress:0.####}: {at}");
                if (Math.Abs(at.Y) < HalfBeam)
                {
                    over |= progress < 0.42 && at.Z > HalfHeight;
                    under |= progress > 0.58 && at.Z < -HalfHeight;
                }
                if (Visitor(new[] { point }, fuel, progress, null) is { } straight && InBox(straight, 0))
                    oldThrough = true;
            }
            Assert.That(over, Is.True, "came in over the top");
            Assert.That(under, Is.True, "went back under the belly");
            Assert.That(oldThrough, Is.True, "the old straight path went through the hull");
        }
    }

    [Test]
    public void SpaceportFerry_DockOnThePlanetsSide_FliesStraightAsBefore()
    {
        var hatch = new DockingPoint(5, -(HalfBeam + 1), 0, -1, false);
        foreach (double progress in Phases(0, 0.9999, 200))
        {
            var routed = CargoShuttle.VisitorPose(progress, (5, -1000, 0), (5, -12, 0), 2, Hull, CargoShuttle.VisitorLengthM);
            var straight = CargoShuttle.VisitorPose(progress, (5, -1000, 0), (5, -12, 0), 2);
            Assert.That(routed, Is.EqualTo(straight), $"unchanged at {progress}");
            Assert.That(Visitor(new[] { hatch }, false, progress, Hull), Is.EqualTo(Visitor(new[] { hatch }, false, progress, null)));
        }
    }

    [Test]
    public void RoutedLeg_IsContinuous_AndHeadsTheWayItFlies()
    {
        double length = 6;
        (double X, double Y, double Z) a = (0, 8, 1), b = (0, -300, 1);
        var last = CargoShuttle.Leg(a, b, 0, Hull, true, length);
        Assert.That(last.Routed, Is.True);
        Assert.That(last.At, Is.EqualTo(a));
        foreach (double t in Phases(0, 1, 4000).Skip(1))
        {
            var now = CargoShuttle.Leg(a, b, t, Hull, true, length);
            double dx = now.At.X - last.At.X, dy = now.At.Y - last.At.Y, dz = now.At.Z - last.At.Z;
            double step = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            Assert.That(step, Is.LessThan(0.5), $"no jump at {t}");
            if (step > 1e-6)
                Assert.That((dx * now.Tangent.X + dy * now.Tangent.Y + dz * now.Tangent.Z) / step, Is.GreaterThan(0.9), $"heading along the path at {t}");
            last = now;
        }
        Assert.That(last.At.X, Is.EqualTo(b.X).Within(1e-9));
        Assert.That(last.At.Y, Is.EqualTo(b.Y).Within(1e-9));
        Assert.That(last.At.Z, Is.EqualTo(b.Z).Within(1e-9));
    }
}
