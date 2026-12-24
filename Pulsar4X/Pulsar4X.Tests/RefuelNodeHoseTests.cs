using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Damage;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Refuelling job: a shuttle refuelling a ship holds belly to the hull, its length along the ship's, a little off the hull's
/// refuelling node (beside a fuel tank, on the skin, apart from the cargo hatches), with a sagging hose from its belly port to the
/// node while it holds there. Cargo transfers look as before. Visual only.
/// </summary>
[TestFixture]
[NonParallelizable]
public class RefuelNodeHoseTests
{
    const double L = 6;
    static readonly DockingPoint Fuel = new(-10, -5, 0, -1, true) { HullY = -4 };

    FactionInfoDB _warp = null!;
    ModDataStore _data = null!;

    [OneTimeSetUp]
    public void Quickstart()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        if (!created.faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _warp = factionInfoDB;
        _data = created.game.StartingGameData;
    }

    [Test]
    public void RefuellingNodes_SitOnTheHullSkin_BesideTheFuelTanks_ApartFromTheCargoHatches()
    {
        var design = _warp.ShipDesigns.Values.Single(d => d.Name == "Freighter").Clone(_warp);
        design.Recalculate(_warp);
        design.GetOrCreateLayout(_data);
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        var points = CargoShuttles.DockingPointsOf(design, scene, _data);
        var fuel = points.Where(p => p.Fuel).ToList();
        var cargo = points.Where(p => !p.Fuel).ToList();
        Assert.That(fuel, Is.Not.Empty);
        Assert.That(cargo, Is.Not.Empty);
        Assert.That(fuel.Select(p => p.Side).Distinct(), Is.EquivalentTo(new[] { 1, -1 }), "a node on each side");
        foreach (var p in fuel)
        {
            Assert.That(p.HullY, Is.Not.Null);
            var node = RefuelHose.NodeOf(p);
            Assert.That(Math.Sign(node.Y), Is.EqualTo(p.Side));
            double skin = HullSection.SideReach(HullSection.Ring(scene.Hull!, node.X), node.Z, p.Side);
            Assert.That(Math.Abs(node.Y), Is.GreaterThanOrEqualTo(skin - 1e-6), "on the skin (or a tank's face standing out of it)");
            Assert.That(Math.Abs(p.Y) - Math.Abs(node.Y), Is.EqualTo(CargoShuttles.DockStandOffM).Within(1e-9), "the docking point is still just off it");
            foreach (var c in cargo)
                Assert.That(Math.Abs(c.X - node.X) + Math.Abs(c.Y - node.Y), Is.GreaterThan(1), "not at a cargo hatch");
        }
        foreach (var c in cargo)
            Assert.That(c.HullY, Is.Null, "a cargo hatch's point has no refuelling node");
    }

    [Test]
    public void Hold_IsOffTheNode_ByTheStandOff_FromBellyToHull()
    {
        var hold = RefuelHose.HoldAt(Fuel, L);
        Assert.That(hold.Node, Is.EqualTo((-10.0, -4.0, 0.0)));
        Assert.That(hold.Along, Is.EqualTo((1.0, 0.0, 0.0)));
        Assert.That(hold.Out, Is.EqualTo((0.0, -1.0, 0.0)), "starboard: out is -Y");
        Assert.That(hold.At.X, Is.EqualTo(-10));
        Assert.That(hold.At.Y, Is.EqualTo(-4 - (RefuelHose.StandOffShare + RefuelHose.BellyShare) * L).Within(1e-9));
        var port = RefuelHose.PortOf(hold, L);
        Assert.That(-4 - port.Y, Is.EqualTo(RefuelHose.StandOffShare * L).Within(1e-9), "the belly is the stand-off from the hull");
        Assert.That(RefuelHose.StandOffShare, Is.InRange(0.5, 1.0), "a clear gap, not far");

        // A partner ship 100 m to port, turned a quarter round: its +X is this ship's +Y.
        var turned = RefuelHose.HoldAt(Fuel, L, 0, 100, Math.PI / 2);
        Assert.That(turned.Along.X, Is.EqualTo(0).Within(1e-9));
        Assert.That(turned.Along.Y, Is.EqualTo(1).Within(1e-9));
        Assert.That(turned.Out.X, Is.EqualTo(1).Within(1e-9), "its starboard is this ship's +X");
        Assert.That(turned.Node.X, Is.EqualTo(4).Within(1e-9));
        Assert.That(turned.Node.Y, Is.EqualTo(90).Within(1e-9));
    }

    [Test]
    public void HeldShuttle_LiesAlongTheHull_BellyToIt()
    {
        var hold = RefuelHose.HoldAt(Fuel, L);
        var b = new ModelMeshBuilder();
        // Half way through the trip it is stopped; it arrived heading in from starboard and a bit aft.
        RefuelHose.AddHeld(b, CargoShuttle.Model, L, 0.5, 0.42, 0.58, hold.At, (0, 1, 0), (0.3, 0.95, 0), hold);
        var mesh = b.ToMesh();
        var body = Corners(mesh, CargoShuttle.IsShuttle);
        double spanX = body.Max(p => p.X) - body.Min(p => p.X);
        double spanY = body.Max(p => p.Y) - body.Min(p => p.Y);
        Assert.That(spanX, Is.EqualTo(L).Within(0.1 * L), "its length along the ship's");
        Assert.That(spanY, Is.LessThan(0.35 * L), "its height across: belly to the hull");
        Assert.That(-4 - body.Max(p => p.Y), Is.EqualTo(RefuelHose.StandOffShare * L).Within(0.02 * L), "held off the hull by the stand-off");
        var windows = Corners(mesh, part => part == CargoShuttle.Window);
        Assert.That(windows.Average(p => p.Y), Is.LessThan(hold.At.Y), "its top (the windscreen) faces away from the hull");
        var glow = Corners(mesh, part => part == CargoShuttle.Glow);
        Assert.That(glow.Average(p => p.X), Is.LessThan(hold.At.X), "nose forward: it came in heading fore");
        Assert.That(mesh.Parts, Has.Some.EqualTo(RefuelHose.Hose), "the hose is out");
    }

    [Test]
    public void Hose_RunsFromTheBellyPort_ToTheNode_Sagging()
    {
        var hold = RefuelHose.HoldAt(Fuel, L);
        var port = RefuelHose.PortOf(hold, L);
        var sag = (0.0, 0.0, -1.0);
        var curve = RefuelHose.Curve(port, hold.Node, sag);
        Assert.That(curve.Length, Is.EqualTo(RefuelHose.HosePieces + 1));
        Assert.That(curve[0], Is.EqualTo(port));
        Assert.That(curve[^1], Is.EqualTo(hold.Node));
        double span = Math.Abs(hold.Node.Y - port.Y);
        var middle = curve[RefuelHose.HosePieces / 2];
        Assert.That(middle.Z, Is.EqualTo(-RefuelHose.SagShare * span).Within(1e-9), "sags most at its middle");
        Assert.That(middle.Y, Is.EqualTo((port.Y + hold.Node.Y) / 2).Within(1e-9));
        for (int k = 1; k < curve.Length - 1; k++)
            Assert.That(curve[k].Z, Is.LessThan(0), "every point between the ends hangs below the line");

        var full = new ModelMeshBuilder();
        RefuelHose.AddHose(full, port, hold.Node, sag, L, 1);
        var half = new ModelMeshBuilder();
        RefuelHose.AddHose(half, port, hold.Node, sag, L, 0.5);
        var all = Corners(full.ToMesh(), p => p == RefuelHose.Hose);
        var some = Corners(half.ToMesh(), p => p == RefuelHose.Hose);
        double r = RefuelHose.HoseRadiusShare * L;
        Assert.That(all.Max(p => p.Y), Is.EqualTo(hold.Node.Y).Within(2 * r), "all the way to the node");
        Assert.That(some.Max(p => p.Y), Is.LessThan(hold.Node.Y - span / 3), "half let out: half way");
        Assert.That(some.Min(p => p.Y), Is.EqualTo(port.Y).Within(2 * r), "from the shuttle's port");
    }

    [Test]
    public void Attitude_AndHose_FollowTheStop()
    {
        Assert.That(RefuelHose.Attitude(0.2, 0.42, 0.58), Is.EqualTo(0), "flying: as before");
        Assert.That(RefuelHose.Attitude(0.40, 0.42, 0.58), Is.InRange(0.01, 0.99), "turning in as it comes up");
        Assert.That(RefuelHose.Attitude(0.5, 0.42, 0.58), Is.EqualTo(1));
        Assert.That(RefuelHose.Attitude(0.8, 0.42, 0.58), Is.EqualTo(0));
        Assert.That(RefuelHose.Reel(0.41, 0.42, 0.58), Is.EqualTo(0), "no hose before it stops");
        Assert.That(RefuelHose.Reel(0.43, 0.42, 0.58), Is.InRange(0.01, 0.99), "let out");
        Assert.That(RefuelHose.Reel(0.5, 0.42, 0.58), Is.EqualTo(1));
        Assert.That(RefuelHose.Reel(0.6, 0.42, 0.58), Is.EqualTo(0), "reeled in before it leaves");
    }

    [Test]
    public void Visitors_BringingFuel_HoldAtTheNode_WithAHose_OnlyWhileStopped()
    {
        var points = new List<DockingPoint> { new(5, -4, 0, -1, false), Fuel };
        var b = new ModelMeshBuilder();
        Assert.That(CargoShuttle.AddVisitors(b, points, fuel: true, progress: 0.5, count: 1, trips: 1, 0, -1e6, 6e5, 5), Is.EqualTo(1));
        var mesh = b.ToMesh();
        var hold = RefuelHose.HoldAt(Fuel, CargoShuttle.VisitorLengthM, bellyShare: SpaceportShuttle.BellyShare);
        var body = Corners(mesh, CargoShuttle.IsShuttle);
        Assert.That((body.Max(p => p.X) + body.Min(p => p.X)) / 2, Is.EqualTo(hold.At.X).Within(0.05 * CargoShuttle.VisitorLengthM));
        Assert.That(body.Max(p => p.X) - body.Min(p => p.X), Is.EqualTo(CargoShuttle.VisitorLengthM).Within(0.1 * CargoShuttle.VisitorLengthM), "along the hull");
        Assert.That(mesh.Parts, Has.Some.EqualTo(RefuelHose.Hose));

        b = new ModelMeshBuilder();
        CargoShuttle.AddVisitors(b, points, fuel: true, progress: 0.2, count: 1, trips: 1, 0, -1e6, 6e5, 5);
        Assert.That(b.ToMesh().Parts, Has.None.EqualTo(RefuelHose.Hose), "on its way: no hose");
    }

    [Test]
    public void Visitors_FuelAlongsideCargo_RefuelAtTheNode_AndUnloadAtTheHatch()
    {
        // Refuel animation 1222: a fuel top-off beside the cargo is not a fuel-only transfer, yet its shuttles still refuel.
        var points = new List<DockingPoint> { new(5, -4, 0, -1, false), Fuel };
        var b = new ModelMeshBuilder();
        // Two shuttles, two trips each: at 0.2 the first is stopped half way through its first trip.
        CargoShuttle.AddVisitors(b, points, fuel: false, progress: 0.2, count: 2, trips: 2, 0, -1e6, 6e5, 5, fuelAlongside: true);
        var mesh = b.ToMesh();
        Assert.That(mesh.Parts, Has.Some.EqualTo(RefuelHose.Hose), "the first shuttle refuels, with its hose to the node");
        var body = Corners(mesh, CargoShuttle.IsShuttle).Where(p => Math.Abs(p.Y) < 100).ToList();
        var hold = RefuelHose.HoldAt(Fuel, CargoShuttle.VisitorLengthM, bellyShare: SpaceportShuttle.BellyShare);
        Assert.That((body.Max(p => p.X) + body.Min(p => p.X)) / 2, Is.EqualTo(hold.At.X).Within(0.05 * CargoShuttle.VisitorLengthM), "held at the fuel tank's node");

        // At 0.4 the second is stopped at the cargo hatch: no hose (the first is just leaving, far off).
        b = new ModelMeshBuilder();
        CargoShuttle.AddVisitors(b, points, fuel: false, progress: 0.4, count: 2, trips: 2, 0, -1e6, 6e5, 5, fuelAlongside: true);
        mesh = b.ToMesh();
        Assert.That(mesh.Parts, Has.None.EqualTo(RefuelHose.Hose));
        body = Corners(mesh, CargoShuttle.IsShuttle).Where(p => Math.Abs(p.Y) < 100).ToList();
        Assert.That((body.Max(p => p.X) + body.Min(p => p.X)) / 2, Is.EqualTo(5).Within(0.05 * CargoShuttle.VisitorLengthM), "the second unloads at the hatch");
    }

    [Test]
    public void CargoTransfers_LookAsBefore()
    {
        var points = new List<DockingPoint> { new(5, -4, 0, -1, false), Fuel };
        var b = new ModelMeshBuilder();
        CargoShuttle.AddVisitors(b, points, fuel: false, progress: 0.5, count: 1, trips: 1, 0, -1e6, 6e5, 5);
        var mesh = b.ToMesh();
        Assert.That(mesh.Parts.Where(RefuelHose.IsRefuel), Is.Empty);
        // As before: nose in, half a shuttle out from the hatch's point.
        var expected = new ModelMeshBuilder();
        var dock = (X: 5.0, Y: -4 - CargoShuttle.VisitorLengthM / 2, Z: 0.0);
        // Spaceport visitors are drawn as the winged ferry since the Spaceport shuttle design.
        expected.AddPlaced(SpaceportShuttle.ModelFor(ShuttleVariant.Spaceport), dock.X, dock.Y, dock.Z, (0, 1, 0), CargoShuttle.VisitorLengthM);
        Assert.That(mesh.Points, Is.EqualTo(expected.ToMesh().Points).Within(1e-4));

        var fleet = new ModelMeshBuilder();
        var bay = new ShuttleBay(-5, 0, 0, 20, 12, 8, 9, 2500, 1);
        CargoShuttle.AddFleet(fleet, bay, 0.5, 2, 1, (0, 500, 0), false);
        Assert.That(fleet.ToMesh().Parts.Where(RefuelHose.IsRefuel), Is.Empty);
    }

    [Test]
    public void ShipToShip_Refuelling_HoldsAtThePartnersNode()
    {
        var bay = new ShuttleBay(-5, 0, 0, 20, 12, 8, 9, 2500, 1);
        var partner = new List<DockingPoint> { new(5, 4, 0, 1, false), new(-10, 5, 0, 1, true) { HullY = 4 }, Fuel };
        // The partner 200 m to port, same heading: its starboard node faces this ship.
        var hold = RefuelHose.HoldFor(bay, partner, 0, 200, 0);
        Assert.That(hold, Is.Not.Null);
        Assert.That(hold!.Value.Node, Is.EqualTo((-10.0, 196.0, 0.0)));
        Assert.That(RefuelHose.HoldFor(bay, partner.Where(p => !p.Fuel).ToList(), 0, 200, 0), Is.Null, "no fuel tank: no node");

        var b = new ModelMeshBuilder();
        // Half way through the only trip of one shuttle: stopped at the hold.
        CargoShuttle.AddFleet(b, bay, 0.5, 1, 1, hold.Value.At, false, hold);
        var mesh = b.ToMesh();
        var body = Corners(mesh, CargoShuttle.IsShuttle);
        Assert.That(body.Max(p => p.X) - body.Min(p => p.X), Is.EqualTo(CargoShuttle.LengthOf(bay)).Within(0.1 * CargoShuttle.LengthOf(bay)));
        Assert.That(196 - body.Max(p => p.Y), Is.EqualTo(RefuelHose.StandOffShare * CargoShuttle.LengthOf(bay)).Within(0.05 * CargoShuttle.LengthOf(bay)));
        Assert.That(mesh.Parts, Has.Some.EqualTo(RefuelHose.Hose));
    }

    [Test]
    public void WithNodes_AddsAFittingAtEachFuelPoint_Once()
    {
        var hull = CargoShuttle.Model;
        Assert.That(RefuelHose.WithNodes(hull, new[] { new DockingPoint(5, -4, 0, -1, false) }), Is.SameAs(hull), "no fuel tank: unchanged");
        var with = RefuelHose.WithNodes(hull, new[] { Fuel });
        Assert.That(RefuelHose.WithNodes(hull, new[] { Fuel }), Is.SameAs(with), "made once per mesh");
        var node = Corners(with, p => p == RefuelHose.Node);
        Assert.That(node, Is.Not.Empty);
        Assert.That(node.Average(p => p.X), Is.EqualTo(-10).Within(1e-3));
        Assert.That(node.Max(p => p.Y), Is.GreaterThan(-4), "set into the skin");
        Assert.That(node.Min(p => p.Y), Is.EqualTo(-4 - 0.6 * RefuelHose.NodeRadiusM).Within(1e-3), "small: standing just proud of it");
    }

    // The corners of the triangles of a part that passes.
    static List<(double X, double Y, double Z)> Corners(Mesh3D mesh, Func<byte, bool> part)
    {
        var corners = new List<(double X, double Y, double Z)>();
        for (int k = 0; k < mesh.TriangleCount; k++)
        {
            if (!part(mesh.Parts[k]))
                continue;
            for (int v = 0; v < 3; v++)
            {
                int i = mesh.Triangles[3 * k + v];
                corners.Add((mesh.Points[3 * i], mesh.Points[3 * i + 1], mesh.Points[3 * i + 2]));
            }
        }
        return corners;
    }
}
