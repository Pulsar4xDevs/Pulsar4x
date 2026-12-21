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
