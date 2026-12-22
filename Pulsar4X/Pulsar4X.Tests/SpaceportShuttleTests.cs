using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests;

/// <summary>
/// A colony Spaceport's shuttles (<see cref="CargoShuttle.AddVisitors"/>) are drawn as their own winged ferry
/// (<see cref="SpaceportShuttle.Model"/>), a ship's own shuttles (<see cref="CargoShuttle.AddFleet"/>) as the orbital shuttle.
/// </summary>
[TestFixture]
public class SpaceportShuttleTests
{
    static readonly ShuttleBay Bay = new(-5, 0, 0, 20, 12, 8, 9, 2500, 1);

    [Test]
    public void ModelFor_PicksTheVariantsModel()
    {
        Assert.That(SpaceportShuttle.ModelFor(ShuttleVariant.Spaceport), Is.SameAs(SpaceportShuttle.Model));
        Assert.That(SpaceportShuttle.ModelFor(ShuttleVariant.Orbital), Is.SameAs(CargoShuttle.Model));
        Assert.That(SpaceportShuttle.Model.TriangleCount, Is.Not.EqualTo(CargoShuttle.Model.TriangleCount));
    }

    [Test]
    public void Visitors_AreSpaceportShuttles_FleetStaysOrbital()
    {
        var visitors = new ModelMeshBuilder();
        Assert.That(CargoShuttle.AddVisitors(visitors, new List<DockingPoint>(), false, 0.5, 2, 1, 0, -1e6, 6e5, 5), Is.EqualTo(2));
        var v = visitors.ToMesh();
        Assert.That(v.TriangleCount, Is.EqualTo(2 * SpaceportShuttle.Model.TriangleCount));
        Assert.That(v.Parts, Has.Some.EqualTo(SpaceportShuttle.HeatShield));
        Assert.That(v.Parts, Has.None.EqualTo(CargoShuttle.Body).And.None.EqualTo(CargoShuttle.Trim));

        var fleet = new ModelMeshBuilder();
        Assert.That(CargoShuttle.AddFleet(fleet, Bay, 0.5, 2, 1, (0, 500, 0), false), Is.EqualTo(2));
        var f = fleet.ToMesh();
        Assert.That(f.TriangleCount, Is.EqualTo(2 * CargoShuttle.Model.TriangleCount));
        Assert.That(f.Parts.Any(SpaceportShuttle.IsPart), Is.False, "a ship's own shuttles keep the orbital model");
    }

    [Test]
    public void Model_IsAWingedFerry_OneMetreLong_NoseForward()
    {
        var m = SpaceportShuttle.Model;
        Assert.That(m.TriangleCount, Is.InRange(80, 800));
        Assert.That(m.Points.All(float.IsFinite), Is.True);
        var (min, max) = Bounds(m, p => p != CargoShuttle.Glow);
        Assert.That(max.X, Is.EqualTo(0.5).Within(1e-6), "nose along +X");
        Assert.That(max.X - min.X, Is.InRange(0.95, 1.1), "about 1 m long");
        Assert.That(max.Z, Is.GreaterThan(0.25), "a tail fin");

        var (oMin, oMax) = Bounds(CargoShuttle.Model, p => p != CargoShuttle.Glow);
        Assert.That(max.Y - min.Y, Is.GreaterThan(1.4 * (oMax.Y - oMin.Y)), "wings wider than the orbital shuttle");

        var glow = Bounds(m, p => p == CargoShuttle.Glow);
        Assert.That(glow.Max.X, Is.LessThan(min.X + 0.05), "the engine glow at the rear");

        // The heat shield is the underside: its triangles face down.
        var shield = Enumerable.Range(0, m.TriangleCount).Where(k => m.Parts[k] == SpaceportShuttle.HeatShield).ToList();
        Assert.That(shield, Is.Not.Empty);
        Assert.That(shield.Count(k => m.Normals[3 * k + 2] < -0.5), Is.GreaterThan(shield.Count / 3), "a flat dark belly");
        Assert.That(m.Parts, Has.Some.EqualTo(SpaceportShuttle.Hull).And.Some.EqualTo(SpaceportShuttle.Stripe)
            .And.Some.EqualTo(CargoShuttle.Window));
        for (int k = 0; k < m.TriangleCount; k++)
        {
            double nx = m.Normals[3 * k], ny = m.Normals[3 * k + 1], nz = m.Normals[3 * k + 2];
            Assert.That(Math.Sqrt(nx * nx + ny * ny + nz * nz), Is.EqualTo(1).Within(1e-5));
        }
    }

    [Test]
    public void EveryPart_IsColouredAsAShuttle_AndNotAnotherModel()
    {
        foreach (byte part in SpaceportShuttle.Model.Parts.Distinct())
        {
            Assert.That(CargoShuttle.IsShuttle(part) || part == CargoShuttle.Glow, Is.True, $"part {part}");
            Assert.That(ShipMapModel.IsArmour(part) || DropPodCapsule.IsPod(part) || DropPodCapsule.IsGlow(part)
                || EnginePlume.IsPlume(part), Is.False, $"part {part} is another model's");
        }
        Assert.That(CargoShuttle.Colour(SpaceportShuttle.HeatShield), Is.EqualTo(SpaceportShuttle.Colour(SpaceportShuttle.HeatShield)));
        Assert.That(CargoShuttle.Colour(SpaceportShuttle.Stripe), Is.Not.EqualTo(CargoShuttle.Colour(CargoShuttle.Trim)));
        Assert.That(CargoShuttle.Colour(CargoShuttle.Body), Is.EqualTo((0.80f, 0.80f, 0.76f)), "orbital shuttles keep their colours");
    }

    static ((double X, double Y, double Z) Min, (double X, double Y, double Z) Max) Bounds(Mesh3D m, Func<byte, bool> parts)
    {
        var corners = Enumerable.Range(0, m.TriangleCount).Where(k => parts(m.Parts[k]))
            .SelectMany(k => new[] { m.Triangles[3 * k], m.Triangles[3 * k + 1], m.Triangles[3 * k + 2] }).ToList();
        var xs = corners.Select(i => (double)m.Points[3 * i]).ToList();
        var ys = corners.Select(i => (double)m.Points[3 * i + 1]).ToList();
        var zs = corners.Select(i => (double)m.Points[3 * i + 2]).ToList();
        return ((xs.Min(), ys.Min(), zs.Min()), (xs.Max(), ys.Max(), zs.Max()));
    }
}
