using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job designer-3d: the designers' view-only 3D views, the placement snap buttons, radial stacking, structural supports, the
/// warp ring, weapon placement and the EMaser sphere, on the Warp Tech start's stock designs.
/// </summary>
[TestFixture]
[NonParallelizable]
public class Designer3DTests
{
    Game _game = null!;
    Entity _faction = null!;
    FactionInfoDB _info = null!;
    ModDataStore _store = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        (_game, _faction) = (created!.Value.game, created.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        _store = _game.StartingGameData;
        _info = _faction.GetDataBlob<FactionInfoDB>();
    }

    ShipDesign Stock(string name) => _info.ShipDesigns.Values.Single(d => d.Name == name);

    /// <summary>Item 4: a design's scene, before any ship is built, becomes a 3D model: a lofted hull and each part as its solids.</summary>
    [TestCase("Tanker")]
    [TestCase("Sanctum Adroit Gunship")]
    public void ADesign_BecomesA3DModel_HullAndEveryPartsSolids(string name)
    {
        var design = Stock(name);
        var scene = ShipSceneBuilder.BuildForDesign(design, _store);
        Assert.That(scene, Is.Not.Null);
        var model = DesignModel3D.From(scene!);
        var slots = design.GetOrCreateLayout(_store)!.Slots.Select(s => s.SlotId).ToHashSet();
        Assert.That(model.Modules.Select(m => m.SlotId).ToHashSet(), Is.SupersetOf(slots), "every laid-out part is in the model");
        Assert.That(model.Modules.Where(m => slots.Contains(m.SlotId)).All(m => m.Solids is { Count: > 0 }), Is.True, "each part is drawn as its own solids");
        Assert.That(model.Plates, Has.Count.GreaterThan(32), "the hull is lofted");
        Assert.That(model.Plates.All(p => p.A < model.Vertices.Count && p.B < model.Vertices.Count && p.C < model.Vertices.Count), Is.True);
        var (min, max) = XRayRenderer.Bounds(model);
        Assert.That(max.X - min.X, Is.EqualTo(model.LengthM).Within(model.LengthM * 0.25 + 1), "the model is the ship's length");
        // Outward normals: a broadside plate's normal points away from the centreline.
        var plate = model.Plates.First(p => p.Zone == "Broadside");
        var a = model.Vertices[plate.A];
        Assert.That(plate.Normal.Y * a.Y + plate.Normal.Z * a.Z, Is.GreaterThan(0), "the hull's normals point out");
    }

    ShipDesign Copy(string name) => Stock(name).Clone(_info);

    /// <summary>
    /// Item 5: Fore/Aft jump a part to the next obvious spot against another part (just in front, front edges in line, centres in
    /// line, back edges in line, just behind) or the hull's middle; it is pinned there.
    /// </summary>
    [Test]
    public void SnapAlong_StepsThroughTheSpotsAgainstOtherParts_AndPins()
    {
        var design = Copy("Tanker");
        var layout = design.Layout!;
        var part = layout.Slots.Where(s => s.Side == SlotSide.Inside).OrderBy(s => s.RectM.Centre.X).First();
        var neighbour = layout.Slots.Where(s => s.SlotId != part.SlotId && s.Side == SlotSide.Inside).OrderBy(s => s.RectM.Centre.X).First();
        var stops = ShipDesignLayout.AlongStops(design, layout, part.SlotId);
        double half = part.RectM.Length / 2;
        double gap = ShipDesignLayout.StyleFor(design).BulkheadGapM;
        foreach (double expected in new[] { neighbour.RectM.MaxX + gap + half, neighbour.RectM.MaxX - half, neighbour.RectM.Centre.X, neighbour.RectM.MinX + half, neighbour.RectM.MinX - gap - half })
            Assert.That(stops, Has.Some.EqualTo(expected).Within(ShipDesignLayout.SnapStepToleranceM));
        Assert.That(stops, Is.Ordered);

        double x0 = part.RectM.Centre.X;
        double next = stops.First(s => s > x0 + ShipDesignLayout.SnapStepToleranceM);
        Assert.That(ShipDesignLayout.SnapAlong(design, part.SlotId, fore: true, _store), Is.True);
        var moved = design.Layout!.Find(part.SlotId)!;
        Assert.That(moved.RectM.Centre.X, Is.EqualTo(next).Within(1e-9));
        Assert.That(moved.RectM.Centre.Y, Is.EqualTo(part.RectM.Centre.Y).Within(1e-9), "Fore/Aft keep the distance from the centreline");
        Assert.That(moved.Pinned, Is.True);
        Assert.That(ShipDesignLayout.SnapAlong(design, part.SlotId, fore: false, _store), Is.True);
        Assert.That(design.Layout!.Find(part.SlotId)!.RectM.Centre.X, Is.LessThan(next));
    }

    /// <summary>
    /// Item 5: In/Out jump a part to the next obvious distance from the centreline: on it, touching it, outer edges in line with a
    /// part alongside, against a part alongside, the armour line the rest would give. A mirrored pair moves together.
    /// </summary>
    [Test]
    public void SnapAcross_StepsOutAndBackIn_AndAPairStaysMirrored()
    {
        var design = Copy("Sanctum Adroit Gunship");
        var layout = design.Layout!;
        var lone = layout.Slots.First(s => s.Side == SlotSide.Inside && Math.Abs(s.RectM.Centre.Y) < 1e-6 && ShipDesignLayout.MirrorTwinOf(layout, s.SlotId) == null);
        var stops = ShipDesignLayout.AcrossStops(design, layout, lone.SlotId, _store);
        Assert.That(stops[0], Is.EqualTo(0), "on the centreline");
        Assert.That(stops, Has.Some.EqualTo(lone.RectM.Width / 2).Within(1e-9), "inner edge on the centreline");
        Assert.That(stops.Count, Is.GreaterThanOrEqualTo(4));

        Assert.That(ShipDesignLayout.SnapAcross(design, lone.SlotId, outward: true, _store), Is.True);
        double y1 = design.Layout!.Find(lone.SlotId)!.RectM.Centre.Y;
        Assert.That(y1, Is.EqualTo(stops.First(s => s > ShipDesignLayout.SnapStepToleranceM)).Within(1e-9), "on the centreline goes to port");
        Assert.That(ShipDesignLayout.SnapAcross(design, lone.SlotId, outward: false, _store), Is.True);
        Assert.That(design.Layout!.Find(lone.SlotId)!.RectM.Centre.Y, Is.EqualTo(0).Within(1e-9), "back in onto the centreline");
        Assert.That(ShipDesignLayout.SnapAcross(design, lone.SlotId, outward: false, _store), Is.False, "nothing further in");

        var pairs = design.Layout!.Slots.Where(s => s.RectM.Centre.Y > 1e-3 && ShipDesignLayout.MirrorTwinOf(design.Layout, s.SlotId) != null).ToList();
        if (pairs.Count == 0)
            Assert.Inconclusive("no mirrored pair on this design");
        var port = pairs[0];
        string twin = ShipDesignLayout.MirrorTwinOf(design.Layout!, port.SlotId)!;
        Assert.That(ShipDesignLayout.SnapAcross(design, port.SlotId, outward: true, _store), Is.True);
        var a = design.Layout!.Find(port.SlotId)!;
        var b = design.Layout.Find(twin)!;
        Assert.That(b.RectM.Centre.Y, Is.EqualTo(-a.RectM.Centre.Y).Within(1e-9));
        Assert.That(b.RectM.Centre.X, Is.EqualTo(a.RectM.Centre.X).Within(1e-9));
    }
}
