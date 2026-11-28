using System;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// NewtonMoveIcon's fading orbit line must trail the ship for both prograde
/// and retrograde motion. Point arrays are built counter-clockwise; direction
/// comes from the sign of r × v. Pure helper, no SDL and no game.
/// </summary>
[TestFixture]
public class OrbitTrailOrderTests
{
    const int PointCount = 72;
    const int TrailCount = 8;

    [Test]
    public void ProgradeShip_TrailWalksBehindTheVelocity()
    {
        // Kepler's example: ship at -0.541 rad, CCW (prograde) motion.
        // Walking increasing index used to pick ~-0.491 (ahead); the orbit
        // icon correctly went to ~-0.559 (behind).
        AssertTrailIsBehind(angleRad: -0.541, prograde: true);
    }

    [Test]
    public void RetrogradeShip_TrailWalksBehindTheVelocity()
    {
        AssertTrailIsBehind(angleRad: -0.541, prograde: false);
    }

    [Test]
    public void CrossZ_SignMatchesTravelDirection()
    {
        // At (1, 0): (0, 1) is CCW / prograde; (0, -1) is CW / retrograde.
        Assert.That(OrbitTrailOrder.CrossZ(1, 0, 0, 1), Is.GreaterThan(0));
        Assert.That(OrbitTrailOrder.WalkIncreasingIndex(1, 0, 0, 1), Is.False);

        Assert.That(OrbitTrailOrder.CrossZ(1, 0, 0, -1), Is.LessThan(0));
        Assert.That(OrbitTrailOrder.WalkIncreasingIndex(1, 0, 0, -1), Is.True);

        Assert.That(OrbitTrailOrder.WalkIncreasingIndex(1, 0, 1, 0), Is.False,
            "radial / zero cross product falls back to decreasing, like OrbitEllipseIcon");
    }

    static void AssertTrailIsBehind(double angleRad, bool prograde)
    {
        var points = BuildCounterClockwiseCircle(PointCount);
        int shipIndex = ClosestIndex(points, Math.Cos(angleRad), Math.Sin(angleRad));
        var ship = points[shipIndex];

        // Tangential velocity: prograde is CCW, (−y, x); retrograde is CW, (y, −x).
        double vx = prograde ? -ship.y : ship.y;
        double vy = prograde ? ship.x : -ship.x;
        Assert.That(OrbitTrailOrder.CrossZ(ship.x, ship.y, vx, vy) > 0, Is.EqualTo(prograde));

        bool increasing = OrbitTrailOrder.WalkIncreasingIndex(ship.x, ship.y, vx, vy);
        var trail = new int[TrailCount];
        OrbitTrailOrder.FillTrailIndices(trail, shipIndex, PointCount, increasing);

        Assert.That(trail[0], Is.EqualTo(shipIndex));

        // The old NewtonMoveIcon walk always incremented. That is ahead of a
        // prograde ship and must not be used there.
        var oldWalk = new int[TrailCount];
        OrbitTrailOrder.FillTrailIndices(oldWalk, shipIndex, PointCount, increasing: true);
        if (prograde)
            Assert.That(trail[1], Is.Not.EqualTo(oldWalk[1]), "prograde must not walk ahead (index++)");
        else
            Assert.That(trail[1], Is.EqualTo(oldWalk[1]), "retrograde trails by walking increasing index");

        for (int i = 1; i < trail.Length; i++)
        {
            var p = points[trail[i]];
            double alongVelocity = (p.x - ship.x) * vx + (p.y - ship.y) * vy;
            Assert.That(alongVelocity, Is.LessThan(0),
                $"{(prograde ? "prograde" : "retrograde")} trail point {i} (index {trail[i]}) is ahead of the ship, not behind it");
        }
    }

    static (double x, double y)[] BuildCounterClockwiseCircle(int count)
    {
        var points = new (double x, double y)[count];
        double step = 2 * Math.PI / count;
        for (int i = 0; i < count; i++)
        {
            double a = i * step;
            points[i] = (Math.Cos(a), Math.Sin(a));
        }
        return points;
    }

    static int ClosestIndex((double x, double y)[] points, double x, double y)
    {
        int best = 0;
        double min = double.MaxValue;
        for (int i = 0; i < points.Length; i++)
        {
            double dx = points[i].x - x;
            double dy = points[i].y - y;
            double d = dx * dx + dy * dy;
            if (d < min)
            {
                min = d;
                best = i;
            }
        }
        return best;
    }
}
