using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>ADA-341: the shuttle docking zones the ship designer shows outside each shuttlebay's doors.</summary>
[TestFixture]
public class ShuttleClearanceTests
{
    // A bay 10 m long amidships, doors 6 m out from the centreline, two door columns 4 m wide, one deck of 3 m doors, 8 m shuttles.
    static readonly ShuttleBay Bay = new(0, 0, 0, 10, 12, 3, 6, 360, 100)
    {
        ShuttleCount = 2, ShuttleClass = 2, ShuttleLengthM = 8, DoorWidthM = 4, DoorHeightM = 3, Decks = 1, DoorXs = new[] { -2.5, 2.5 },
    };

    [Test]
    public void ABay_HasAZoneOutsideEachDoor_AsWideAsItsDoorColumns()
    {
        var zones = ShuttleClearance.Zones(new[] { Bay });
        Assert.That(zones.Select(z => z.Side), Is.EqualTo(new[] { 1, -1 }), "port then starboard");
        var port = zones[0];
        Assert.That(port.MinX, Is.EqualTo(-4.5).Within(1e-9));
        Assert.That(port.MaxX, Is.EqualTo(4.5).Within(1e-9));
        Assert.That(port.MinY, Is.EqualTo(6).Within(1e-9), "starts at the doors");
        Assert.That(port.MaxY, Is.EqualTo(6 + ShuttleClearance.ReachLengths * 8).Within(1e-9));
        // The doors' 3 m and the lanes above and below (0.15 of a shuttle length each).
        Assert.That(port.MaxZ - port.MinZ, Is.EqualTo(3 + 2 * 0.15 * 8).Within(1e-9));
        var starboard = zones[1];
        Assert.That(starboard.MaxY, Is.EqualTo(-6).Within(1e-9));
        Assert.That(starboard.MinY, Is.EqualTo(-6 - ShuttleClearance.ReachLengths * 8).Within(1e-9), "the mirror of the port zone");
    }

    [Test]
    public void ABayWithoutDoorColumns_UsesItsOwnLength_AndAShuttleByItsVolume()
    {
        var crate = new ShuttleBay(20, 0, 1, 6, 4, 2, 3, 64, 10);
        var zone = ShuttleClearance.Zones(new[] { crate })[0];
        Assert.That(zone.MinX, Is.EqualTo(17).Within(1e-9));
        Assert.That(zone.MaxX, Is.EqualTo(23).Within(1e-9));
        Assert.That(zone.MaxY - zone.MinY, Is.EqualTo(ShuttleClearance.ReachLengths * CargoShuttle.LengthOf(crate)).Within(1e-9));
        Assert.That((zone.MinZ + zone.MaxZ) / 2, Is.EqualTo(1).Within(1e-9), "about the bay's own height");
    }

    [Test]
    public void APartOutsideTheDoors_Blocks_OneForeOfTheDoorsOrAboveTheLanes_DoesNot()
    {
        var zones = ShuttleClearance.Zones(new[] { Bay });
        SlotPlacement Slot(string id, double x, double y, double z = 0, double height = 0)
            => new() { SlotId = id, ComponentDesignId = "solar", RectM = new RectM(x, y, 3, 2), ZM = z, HeightM = height, Side = SlotSide.Outside };
        var layout = new ShipLayout
        {
            StyleId = "test", SliceDepthM = 1, ArmorOutlineM = Polygon2.FromRect(new RectM(0, 0, 40, 12)),
            Slots = new[]
            {
                new SlotPlacement { SlotId = "bay", ComponentDesignId = "bay", RectM = new RectM(0, 0, 10, 12), HeightM = 3 },
                Slot("in-port", 1, 8),
                Slot("in-starboard", -3, -10, 0, 1),
                Slot("fore", 12, 8),
                Slot("high", 0, 8, 6, 1),
            },
        };
        Assert.That(ShuttleClearance.Blocking(layout, zones), Is.EqualTo(new[] { "in-port", "in-starboard" }),
            "the bay itself stays inside its doors; a part fore of the doors or above the lanes is clear");
        Assert.That(ShuttleClearance.Blocking(layout, new ClearanceZone[0]), Is.Empty);
    }

    // Ship designer 1222b: docking zones on cargo holds and fuel tanks.
    static ShipLayout HullOf(params SlotPlacement[] slots) => new()
    {
        StyleId = "test", SliceDepthM = 1, ArmorOutlineM = Polygon2.FromRect(new RectM(0, 0, 60, 10)), Slots = slots,
    };

    static SlotPlacement Part(string id, string design, double x, double y, double z = 0, double length = 6, double width = 4, double height = 4)
        => new() { SlotId = id, ComponentDesignId = design, RectM = new RectM(x, y, length, width), ZM = z, HeightM = height };

    [Test]
    public void ACargoHold_GetsADockingZoneEachSide_OutsideTheArmour()
    {
        var layout = HullOf(Part("hold", "cargo", 10, 0), Part("bunk", "crew", -10, 0));
        var zones = ShuttleClearance.DockZones(layout, new Dictionary<string, CoreCategory> { ["hold"] = CoreCategory.Cargo }, 8);
        Assert.That(zones.Select(z => z.Side), Is.EqualTo(new[] { 1, -1 }), "port then starboard, like a shuttlebay's");
        Assert.That(zones.All(z => z.Source == ClearanceSource.Cargo), Is.True);
        var port = zones[0];
        Assert.That((port.MinX, port.MaxX), Is.EqualTo((7.0, 13.0)), "as long as the hold");
        Assert.That(port.MinY, Is.EqualTo(5).Within(1e-9), "from the armour");
        Assert.That(port.MaxY, Is.EqualTo(5 + ShuttleClearance.ReachLengths * 8).Within(1e-9));
        Assert.That(port.MaxZ - port.MinZ, Is.EqualTo(4 + 2 * 0.15 * 8).Within(1e-9), "the hold's height and the lanes");
        Assert.That(zones[1].MaxY, Is.EqualTo(-5).Within(1e-9), "the mirror");
        var blocker = Part("panel", "solar", 10, 8, 0, 2, 2, 1);
        Assert.That(ShuttleClearance.Blocking(HullOf(Part("hold", "cargo", 10, 0), blocker), zones), Is.EqualTo(new[] { "panel" }),
            "a panel alongside the hold is in its docking zone, the hold itself is not");
    }

    [Test]
    public void ASingleFuelTank_GetsTwoSideZones_AndAShipWithoutBaysUsesTheDefaultShuttle()
    {
        var layout = HullOf(Part("tank", "fuel", -5, 0));
        var zones = ShuttleClearance.DockZones(layout, new Dictionary<string, CoreCategory> { ["tank"] = CoreCategory.Fuel }, 0);
        Assert.That(zones, Has.Count.EqualTo(2));
        Assert.That(zones.All(z => z.Source == ClearanceSource.Fuel), Is.True);
        Assert.That(zones[0].MaxY - zones[0].MinY, Is.EqualTo(ShuttleClearance.ReachLengths * ShuttleClearance.DefaultVisitorLengthM).Within(1e-9));
        // The visitor is the colony Spaceport's 14 m ferry, not the old 8 m guess.
        Assert.That(ShuttleClearance.DefaultVisitorLengthM, Is.EqualTo(SpaceportShuttle.LengthM));
        Assert.That(zones[0].MaxY - zones[0].MinY, Is.EqualTo(28).Within(1e-9));
    }

    /// <summary>The stock designs with no shuttlebay of their own keep their outer parts clear of the 14 m ferry's docking zones.</summary>
    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void StockDesignsWithoutBays_KeepTheVisitingFerrysDockingZonesClear(string scenario)
    {
        var game = Pulsar4X.Engine.GameSetup.NewFromScenario("Data", scenario, 12345).Game;
        var designs = game.Factions.Values.Where(f => f.HasDataBlob<Pulsar4X.Factions.FactionInfoDB>())
            .SelectMany(f => (f.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB))).ShipDesigns.Values)
            .Where(d => Pulsar4X.Storage.CargoShuttles.BaysOf(d).Count == 0)
            .GroupBy(d => d.UniqueID).Select(g => g.First()).ToList();
        Assert.That(designs, Is.Not.Empty);
        foreach (var design in designs)
        {
            var layout = design.GetOrCreateLayout(game.StartingGameData);
            if (layout == null)
                continue;
            Assert.That(ShuttleClearance.Blocking(layout, ShuttleClearance.DockZones(design)), Is.Empty, design.Name);
        }
    }

    [TestCase(3)]
    [TestCase(4)]
    [TestCase(6)]
    public void ARingOfRadialFuelTanks_IsCappedToTwoSideSpots(int count)
    {
        // A ring of tanks round the axis at one station, 6 m out, standing outside the 10 m hull.
        var tanks = Enumerable.Range(0, count).Select(k =>
        {
            double a = Math.PI / 2 + 2 * Math.PI * k / count;
            return Part("tank-" + k, "radial-tank", -12, 6 * Math.Cos(a), 6 * Math.Sin(a), 5, 3, 3);
        }).ToArray();
        var layout = HullOf(tanks.Append(Part("core", "reactor", 10, 0)).ToArray());
        var docks = tanks.ToDictionary(t => t.SlotId, _ => CoreCategory.Fuel);
        var zones = ShuttleClearance.DockZones(layout, docks, 8);
        Assert.That(zones, Has.Count.EqualTo(2), "two spots from the side, not one per tank");
        Assert.That(zones.Select(z => z.Side), Is.EqualTo(new[] { 1, -1 }));
        double outer = tanks.Max(t => Math.Max(Math.Abs(t.RectM.MinY), Math.Abs(t.RectM.MaxY)));
        Assert.That(zones[0].MinY, Is.EqualTo(outer).Within(1e-9), "from the ring's outer side");
        Assert.That(zones[1].MaxY, Is.EqualTo(-outer).Within(1e-9));
        Assert.That(ShuttleClearance.Blocking(layout, zones), Is.Empty, "the ring stays clear of its own spots");

        // A second ring of the same tanks further aft is its own group, with its own two spots.
        var second = tanks.Select(t => t with { SlotId = t.SlotId + "-b", RectM = t.RectM with { Centre = new Vec2(-25, t.RectM.Centre.Y) } }).ToArray();
        var both = HullOf(tanks.Concat(second).ToArray());
        Assert.That(ShuttleClearance.DockZones(both, tanks.Concat(second).ToDictionary(t => t.SlotId, _ => CoreCategory.Fuel), 8), Has.Count.EqualTo(4));
    }

    [Test]
    public void TheZones_MakeABoxEachInThe3DView()
    {
        var b = new ModelMeshBuilder();
        ShuttleClearance.AddBoxes(b, ShuttleClearance.Zones(new[] { Bay }));
        var mesh = b.ToMesh();
        Assert.That(mesh.TriangleCount, Is.EqualTo(2 * 12), "six faces of two triangles a box");
        Assert.That(Enumerable.Range(0, mesh.TriangleCount).All(k => mesh.Parts[k] == ShuttleClearance.ZonePart), Is.True);
    }
}
