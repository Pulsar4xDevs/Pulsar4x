using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Shuttlebay rework 1219, part 2: hull-independent shuttle packing (rows, decks, side by side; the same bay the same size in any
/// hull), a shuttle-sized split door per shuttle column, small bottom-hinged cargo hatches on boxy holds, and the doors closed (set in
/// from the skin) or open (leaves swung out) in the 3D model and the map's model; visiting shuttles' docking points.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ShuttlebayVisualTests
{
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

    ShipDesign Stock(string name)
    {
        var design = _warp.ShipDesigns.Values.Single(d => d.Name == name).Clone(_warp);
        design.Recalculate(_warp);
        design.GetOrCreateLayout(_data);
        return design;
    }

    // ---- packing ----

    [TestCase(1, ShuttleClass.Light, 1, 1, 1)]
    [TestCase(2, ShuttleClass.Light, 1, 1, 2)]
    [TestCase(3, ShuttleClass.Standard, 1, 1, 3)]
    [TestCase(4, ShuttleClass.Standard, 2, 2, 1)]
    [TestCase(6, ShuttleClass.Standard, 2, 2, 2)]
    [TestCase(10, ShuttleClass.Standard, 2, 2, 3)]
    [TestCase(24, ShuttleClass.Standard, 2, 3, 4)]
    [TestCase(60, ShuttleClass.LongRange, 2, 3, 10)]
    public void Packing_RowsDecksSideBySide_FromTheCountAlone(int n, ShuttleClass cls, int rows, int decks, int side)
    {
        var pack = ShuttlebayPack.Of(n, cls);
        Assert.That((pack.Rows, pack.Decks, pack.SideBySide), Is.EqualTo((rows, decks, side)));
        Assert.That(pack.WidthM, Is.GreaterThanOrEqualTo(rows * pack.CellY - 1e-9), "width: at least rows x cell across");
        Assert.That(pack.HeightM, Is.EqualTo(decks * pack.CellZ).Within(1e-9), "height: decks x cell high");
        Assert.That(pack.LengthM * pack.WidthM * pack.HeightM, Is.EqualTo(pack.VolumeM3).Within(1e-6), "the box holds the bay's volume");
        Assert.That(pack.LengthM, Is.GreaterThanOrEqualTo(side * pack.CellX - 1e-9), "the cells fit along it");
        Assert.That(pack.Column(side - 1).To, Is.EqualTo(1).Within(1e-9), "spaceport rework 1219: the shuttles at the fore end");
        if (pack.WidthM > rows * pack.CellY + 1e-9)
            Assert.That(pack.LengthM, Is.EqualTo(side * pack.CellX + pack.HandlingM).Within(1e-9), "the handling strip aft, the rest of the volume in width");
        if (side <= 2)
            Assert.That(pack.WidthM, Is.GreaterThan(pack.LengthM), "wider than long (Jon)");
        Assert.That(pack.Doors(), Has.Count.EqualTo(2 * side), "a door per column, each side");
        Assert.That(pack.DoorCount, Is.EqualTo(2 * side * decks), "door leaves (the mass formula's)");
        var (w, h) = cls switch { ShuttleClass.Light => (3.0, 2.6), ShuttleClass.Standard => (4.4, 3.8), _ => (5.5, 5.0) };
        Assert.That((pack.DoorWidthM, pack.DoorHeightM), Is.EqualTo((w, h)).Using<(double, double)>((a, b) => Math.Abs(a.Item1 - b.Item1) < 1e-9 && Math.Abs(a.Item2 - b.Item2) < 1e-9));
    }

    [Test]
    public void TheSameBay_IsTheSameSize_InDifferentHulls()
    {
        var freighter = Stock("Freighter");
        var tanker = Stock("Tanker");
        SlotPlacement Bay(ShipDesign d) => d.Layout!.Slots.Single(s => s.ComponentDesignId == "default-design-shuttlebay");
        var a = Bay(freighter);
        var b = Bay(tanker);
        var pack = ShuttlebayPack.Of(_warp.ComponentDesigns["default-design-shuttlebay"])!;
        foreach (var slot in new[] { a, b })
        {
            Assert.That(slot.RectM.Width, Is.EqualTo(pack.WidthM).Within(1e-6), "at least 17.6 m across: two rows of Standard cells");
            Assert.That(slot.RectM.Length, Is.EqualTo(pack.LengthM).Within(1e-6));
            Assert.That(slot.HeightM, Is.EqualTo(pack.HeightM).Within(1e-6), "two decks");
        }
        Assert.That(freighter.Layout!.ArmorOutlineM.Bounds.Width, Is.GreaterThanOrEqualTo(pack.WidthM), "the hull grew round the bay");
        var inside = freighter.Layout.Slots.Where(s => s.Side == SlotSide.Inside).Select(s => s.SlotId).ToHashSet();
        Assert.That(HullPokeThrough.Measure(ShipSceneBuilder.BuildForDesign(freighter, _data)!, inside), Is.Empty, "no poke-through");
    }

    // ---- doors ----

    [Test]
    public void Freighter_ShuttleSizedSplitDoors_AndASmallCargoHatch()
    {
        var design = Stock("Freighter");
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        var openings = scene.Hull!.Openings!;
        var bayId = design.Layout!.Slots.Single(s => s.ComponentDesignId == "default-design-shuttlebay").SlotId;
        var bayDoors = openings.Where(o => o.SlotId == bayId).ToList();
        Assert.That(bayDoors, Has.Count.EqualTo(4), "two columns, each side");
        foreach (var o in bayDoors)
        {
            Assert.That(o.SplitDoor, Is.True);
            Assert.That(o.Leaves, Is.EqualTo(2), "two decks");
            Assert.That(o.MaxXM - o.MinXM, Is.EqualTo(4.4).Within(1e-6), "a Standard shuttle's door, not the whole bay");
        }
        var hatches = openings.Where(o => !o.SplitDoor).ToList();
        Assert.That(hatches, Is.Not.Empty);
        foreach (var o in hatches)
        {
            Assert.That(o.MaxXM - o.MinXM, Is.LessThanOrEqualTo(BayDoorSpans.CargoDoorWidthM + 1e-6));
            Assert.That(o.Upper.Y - o.Lower.Y, Is.LessThanOrEqualTo(BayDoorSpans.CargoDoorHeightM + 1e-6));
            Assert.That(o.Leaves, Is.EqualTo(1));
        }
    }

    [Test]
    public void Doors_ClosedAreSetInFromTheSkin_OpenSwingOut()
    {
        var design = Stock("Freighter");
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        var hull = scene.Hull!;
        var closed = DesignModel3D.DoorTriangles(hull, open: false);
        var open = DesignModel3D.DoorTriangles(hull, open: true);
        Assert.That(closed, Is.Not.Empty);
        Assert.That(open, Is.Not.Empty);
        foreach (var (a, b, c) in closed)
            foreach (var p in new[] { a, b, c })
            {
                var (hw, hh) = ShipSceneBuilder.HullHalvesAt(hull, p.X);
                double r = Math.Sqrt((p.Y / hw) * (p.Y / hw) + (p.Z / hh) * (p.Z / hh));
                Assert.That(r, Is.LessThan(1).And.GreaterThan(0.9), "closed: just inside the skin, a hatch set in");
            }
        // Open leaves stand out from the hull.
        double reach = open.SelectMany(t => new[] { t.A, t.B, t.C }).Max(p =>
        {
            var (hw, _) = ShipSceneBuilder.HullHalvesAt(hull, p.X);
            return Math.Abs(p.Y) - hw;
        });
        Assert.That(reach, Is.GreaterThan(1.5), "a leaf swung out stands well clear of the hull");
        // Split doors: the upper half goes up (above the opening's middle), the lower half down.
        var o = hull.Openings!.First(x => x.SplitDoor);
        var leaves = open.Where(t => t.A.X >= o.MinXM - 1e-6 && t.A.X <= o.MaxXM + 1e-6 && o.Side * t.A.Y > 0).ToList();
        double mid = (o.Lower.Y + o.Upper.Y) / 2;
        Assert.That(leaves.Any(t => t.A.Z > mid) && leaves.Any(t => t.A.Z < mid), Is.True, "leaves above and below the middle");
        // The designer's model shows the doors closed only.
        var model = DesignModel3D.From(scene);
        Assert.That(model.Plates.Count(p => p.Name == DesignModel3D.DoorPlateName), Is.EqualTo(closed.Count));
    }

    [Test]
    public void MapModel_HasDoorsClosedAndOpen_AndDockingPoints()
    {
        var design = Stock("Freighter");
        var model = ShipMapModels.Of(design, _data)!;
        Assert.That(model.Fine.Parts, Does.Contain(ShipMapModel.DoorClosed).And.Contain(ShipMapModel.DoorOpen));
        Assert.That(ShipMapModel.Shown(ShipMapModel.DoorClosed, false), Is.True);
        Assert.That(ShipMapModel.Shown(ShipMapModel.DoorOpen, false), Is.False);
        Assert.That(ShipMapModel.Shown(ShipMapModel.DoorClosed, true), Is.False);
        Assert.That(ShipMapModel.Shown(ShipMapModel.DoorOpen, true), Is.True);
        Assert.That(ShipMapModel.Shown(ShipMapModel.Hull, true), Is.True);

        var bay = model.ShuttleBays.Single();
        Assert.That((bay.ShuttleCount, bay.ShuttleClass, bay.Decks, bay.DoorXs.Count), Is.EqualTo((6, 2, 2, 2)));
        Assert.That(bay.ShuttleLengthM, Is.EqualTo(8.0));
        Assert.That(model.DockingPoints.Any(p => !p.Fuel), Is.True, "outside the cargo hatch");
        Assert.That(model.DockingPoints.Any(p => p.Fuel), Is.True, "beside a fuel tank");
        foreach (var p in model.DockingPoints)
            Assert.That(Math.Sign(p.Y), Is.EqualTo(p.Side));
    }
}
