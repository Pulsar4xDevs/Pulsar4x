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
        Assert.That(f.Parts.Count(p => p != CargoShuttle.Glow), Is.EqualTo(2 * CargoShuttle.Stopped.TriangleCount));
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

        var bells = Bounds(m, p => p == SpaceportShuttle.Nozzle);
        Assert.That(bells.Max.X, Is.LessThan(min.X + 0.06), "the engine bells at the rear");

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

    /// <summary>
    /// Spaceport ferries 1223: the ferry is 14 m (was 8), and each one lifts more a trip: one ferry per 2.5 kg/s of the Spaceport's
    /// rate (a ship's own shuttle stands for 0.5) on a two-hour round trip (a ship's own, one hour). Ship-bay shuttles are unchanged.
    /// </summary>
    [Test]
    public void Ferries_AreBigger_AndCarryMoreATrip_BayShuttlesUnchanged()
    {
        Assert.That(SpaceportShuttle.LengthM / 8, Is.InRange(1.5, 2.0), "1.5x to 2x the old 8 m ferry");
        Assert.That(CargoShuttle.VisitorLengthM, Is.EqualTo(SpaceportShuttle.LengthM));
        Assert.That(CargoShuttle.VisitorCount(10), Is.EqualTo(4), "the default 10 kg/s Spaceport flies 4 ferries (was 8)");
        Assert.That(CargoShuttle.VisitorCount(0.1), Is.EqualTo(1));
        Assert.That(CargoShuttle.VisitorCount(0), Is.EqualTo(0));
        double perTrip = 10 * CargoShuttle.VisitorRoundTripS / CargoShuttle.VisitorCount(10);
        Assert.That(perTrip, Is.EqualTo(18_000).Within(1e-6), "18 t a ferry trip (was 4.5 t)");
        Assert.That(CargoShuttle.TripsPerShuttle(72_000, 1, CargoShuttle.VisitorRoundTripS), Is.EqualTo(10), "20 h of transfer: ten two-hour trips");

        Assert.That(CargoShuttle.LengthOf(Bay), Is.EqualTo(CargoShuttle.LengthM(2500)), "a bay's shuttle keeps its size");
        Assert.That(CargoShuttle.Count(2, 5000), Is.EqualTo(4), "and a ship's own shuttles their count");
        Assert.That(CargoShuttle.TripsPerShuttle(36_000, 1), Is.EqualTo(10), "and their hour-long trips");
    }

    [Test]
    public void RefuellingFerry_RunsItsHoseFromItsOwnBelly()
    {
        // A fuel tank's node 4 m to starboard; the ferry holds off it, belly to the hull, and its hose starts at its flat belly.
        var fuel = new DockingPoint(-10, -5, 0, -1, true) { HullY = -4 };
        var b = new ModelMeshBuilder();
        Assert.That(CargoShuttle.AddVisitors(b, new List<DockingPoint> { fuel }, true, 0.5, 1, 1, 0, -1e6, 6e5, 5), Is.EqualTo(1));
        var m = b.ToMesh();
        double l = SpaceportShuttle.LengthM;
        var hold = RefuelHose.HoldAt(fuel, l, bellyShare: SpaceportShuttle.BellyShare);
        var (bodyMin, bodyMax) = Bounds(m, CargoShuttle.IsShuttle);
        Assert.That(bodyMax.Y, Is.EqualTo(hold.At.Y + SpaceportShuttle.BellyShare * l).Within(0.02 * l), "its belly faces the hull");
        var (hoseMin, hoseMax) = Bounds(m, p => p == RefuelHose.Hose);
        double radius = RefuelHose.HoseRadiusShare * l;
        Assert.That(hoseMin.Y, Is.InRange(bodyMax.Y - 2 * radius, bodyMax.Y + 0.1), "the hose starts at the belly, not a gap off it");
        Assert.That(hoseMax.Y, Is.EqualTo(-4).Within(2 * radius), "and reaches the node on the hull");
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

    static IEnumerable<Mesh3D> SpaceportModels() => new[]
        { SpaceportShuttle.Model, SpaceportShuttle.Booster, SpaceportShuttle.TowerModel, SpaceportShuttle.TowerBooster };

    // The playtest's docked engines: nothing on a ferry glows by itself, only the plume of an engine that burns.
    [Test]
    public void NoSpaceportModel_GlowsOfItself()
    {
        foreach (var m in SpaceportModels())
            Assert.That(m.Parts, Has.None.EqualTo(CargoShuttle.Glow));
    }

    [Test]
    public void EverySpaceportModel_IsTextured_EachTriangleInsideItsPartsTile()
    {
        foreach (var m in SpaceportModels())
        {
            Assert.That(m.Uvs, Is.Not.Null);
            Assert.That(m.Uvs!.Length, Is.EqualTo(6 * m.TriangleCount));
            for (int k = 0; k < m.TriangleCount; k++)
            {
                var tile = ShipTextureAtlas.Tile(SpaceportShuttle.TileOf(m.Parts[k]));
                double u0 = (double)tile.X / ShipTextureAtlas.Size, u1 = (double)(tile.X + tile.Size) / ShipTextureAtlas.Size;
                double v0 = (double)tile.Y / ShipTextureAtlas.Height, v1 = (double)(tile.Y + tile.Size) / ShipTextureAtlas.Height;
                for (int c = 0; c < 3; c++)
                {
                    Assert.That(m.Uvs[6 * k + 2 * c], Is.InRange(u0, u1), $"triangle {k}");
                    Assert.That(m.Uvs[6 * k + 2 * c + 1], Is.InRange(v0, v1), $"triangle {k}");
                }
            }
        }
    }

    [Test]
    public void TheTowersFerry_IsASteelCylinder_OnABoosterAsWide_NotTheWingedOne()
    {
        Assert.That(SpaceportShuttle.ModelFor(SpaceportStyle.Runway), Is.SameAs(SpaceportShuttle.Model));
        Assert.That(SpaceportShuttle.ModelFor(SpaceportStyle.CatchTower), Is.SameAs(SpaceportShuttle.TowerModel));
        Assert.That(SpaceportShuttle.BoosterFor(SpaceportStyle.Runway), Is.SameAs(SpaceportShuttle.Booster));
        Assert.That(SpaceportShuttle.BoosterFor(SpaceportStyle.CatchTower), Is.SameAs(SpaceportShuttle.TowerBooster));

        var (min, max) = Bounds(SpaceportShuttle.TowerModel, _ => true);
        var (wingedMin, wingedMax) = Bounds(SpaceportShuttle.Model, _ => true);
        Assert.That(max.X, Is.EqualTo(0.5).Within(1e-6));
        Assert.That(max.Y - min.Y, Is.LessThan(0.6 * (wingedMax.Y - wingedMin.Y)), "flaps, not wings");
        Assert.That(max.Z, Is.LessThan(0.5 * wingedMax.Z), "no tail fin");
        Assert.That(SpaceportShuttle.TowerModel.Parts, Has.Some.EqualTo(SpaceportShuttle.Steel).And.Some.EqualTo(SpaceportShuttle.HeatShield));

        var body = Bounds(SpaceportShuttle.TowerModel, p => p == SpaceportShuttle.Steel);
        var tank = Bounds(SpaceportShuttle.TowerBooster, p => p == SpaceportShuttle.Steel);
        Assert.That(tank.Max.Z, Is.EqualTo(body.Max.Z).Within(0.01), "one width all the way up the stack");
        var (boosterMin, boosterMax) = Bounds(SpaceportShuttle.TowerBooster, _ => true);
        Assert.That(boosterMax.X - boosterMin.X, Is.EqualTo(SpaceportShuttle.BoosterLengths).Within(0.02));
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
