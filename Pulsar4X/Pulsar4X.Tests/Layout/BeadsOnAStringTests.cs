using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Ship designer 1222b (beads on a string): list order owns the order along the spine; Fore and Aft push the parts ahead instead
/// of jumping past them, and never take a part behind the stern engines; a part radially clear of another may slide alongside it;
/// an engine ring is pinned, moved and let go as one.
/// </summary>
[TestFixture]
[NonParallelizable]
public class BeadsOnAStringTests
{
    const string Raptor = "default-design-raptor";

    Game _game = null!;
    FactionInfoDB _info = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        _game = created!.Value.game;
        _game.Settings.EnforceSingleThread = true;
        Assert.That(created.Value.faction.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        _info = info!;
    }

    ModDataStore Data => _game.StartingGameData;

    ShipDesign Starship() => _info.ShipDesigns.Values.Single(d => d.Name == "Starship").Clone(_info);

    static List<SlotPlacement> Engines(ShipDesign design)
        => design.Layout!.Slots.Where(s => s.ComponentDesignId == Raptor).OrderBy(s => s.SlotId, StringComparer.Ordinal).ToList();

    /// <summary>The parts inside the hull, engines left out.</summary>
    static List<SlotPlacement> Inside(ShipDesign design)
        => design.Layout!.Slots.Where(s => s.Side == SlotSide.Inside && s.ComponentDesignId != Raptor && s.MountedOnSlotId == null).ToList();

    /// <summary>Moves the last row of the parts list to the top.</summary>
    static void ReorderList(ShipDesign design)
    {
        int last = design.Components.Count - 1;
        var row = design.Components[last];
        design.Components.RemoveAt(last);
        design.Components.Insert(0, row);
    }

    /// <summary>
    /// One Raptor pinned out of its ring mid-ship and the parts list reordered: list order owns the spine, so the ring is let go
    /// as one and ends where a clean relayout of the new order puts it, one ring at the stern, no engine left mid-ship.
    /// </summary>
    [Test]
    public void AListReorder_WithOneRaptorPinnedMidShip_PutsTheWholeRingBackAtTheStern()
    {
        var design = Starship();
        var raptor = Engines(design)[0];
        double midShip = Inside(design).Average(s => s.RectM.Centre.X);
        Assert.That(design.PinSlot(raptor.SlotId, midShip, raptor.RectM.Centre.Y, raptor.RotationDeg, raptor.TiltDeg, raptor.ZM), Is.True);
        ReorderList(design);
        design.RelayoutInListOrder(Data);

        var clean = design.Clone(_info);
        clean.UnpinAllSlots();
        clean.Relayout(Data);
        var engines = Engines(design);
        Assert.That(engines.Select(e => e.RectM.Centre.X).Distinct().Count(), Is.EqualTo(1), "one ring, at one spot along the ship");
        Assert.That(engines[0].RectM.Centre.X, Is.EqualTo(Engines(clean)[0].RectM.Centre.X).Within(1e-6), "where a clean layout puts it");
        Assert.That(engines.Max(e => e.RectM.Centre.X), Is.LessThan(Inside(design).Min(s => s.RectM.Centre.X)), "aft of every internal part");
    }

    /// <summary>
    /// The whole ring dragged (and so pinned) into the middle of the spine, then laid out again: the internals keep their list
    /// order and the pinned ring stands aft of every part it would meet, still one ring.
    /// </summary>
    [Test]
    public void ARingPinnedInTheSpine_SettlesAftOfTheInternals()
    {
        var design = Starship();
        var raptor = Engines(design)[0];
        double midShip = Inside(design).Average(s => s.RectM.Centre.X);
        Assert.That(ShipDesignLayout.MoveSlot(design, raptor.SlotId, null, midShip, raptor.RectM.Centre.Y), Is.True);
        ReorderList(design);
        design.Relayout(Data);

        var engines = Engines(design);
        Assert.That(engines.All(e => e.Pinned), Is.True);
        Assert.That(engines.Select(e => e.RectM.Centre.X).Distinct().Count(), Is.EqualTo(1), "one ring, at one spot along the ship");
        foreach (var part in Inside(design).Where(p => engines.Any(e => ShipDesignLayout.BlocksAlongSpine(p, e))))
            Assert.That(part.RectM.MinX, Is.GreaterThanOrEqualTo(engines.Max(e => e.RectM.MaxX) - 1e-6), part.SlotId + " is ahead of the engines");
    }

    /// <summary>Ship designer 1222b: a drag on one engine of a ring moves the ring; unpinning one unpins them all.</summary>
    [Test]
    public void AnEngineRing_MovesAndUnpins_AsOne()
    {
        var design = Starship();
        var before = Engines(design);
        Assert.That(ShipDesignLayout.MoveSlot(design, before[1].SlotId, null, before[1].RectM.Centre.X - 1, before[1].RectM.Centre.Y), Is.True);
        var moved = Engines(design);
        for (int k = 0; k < before.Count; k++)
        {
            Assert.That(moved[k].RectM.Centre.X, Is.EqualTo(before[k].RectM.Centre.X - 1).Within(1e-6), "the whole ring moved aft 1 m");
            Assert.That(moved[k].RectM.Centre.Y, Is.EqualTo(before[k].RectM.Centre.Y).Within(1e-6));
            Assert.That(moved[k].ZM, Is.EqualTo(before[k].ZM).Within(1e-6), "each keeps its spot round the axis");
            Assert.That(moved[k].Pinned, Is.True);
        }
        Assert.That(design.UnpinSlot(moved[2].SlotId), Is.True);
        Assert.That(Engines(design).Any(e => e.Pinned), Is.False, "unpinning one lets the whole ring go");
    }

    /// <summary>
    /// Fore and Aft on a part between two others: it slides up to its neighbour, then pushes it and everything that way, opening a
    /// gap behind; no two parts that meet along the spine ever change order, and nothing passes behind the stern engines.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public void ForeAndAft_PushTheNeighbours_AndNeverLeapfrog(bool fore)
    {
        var design = Starship();
        var inside = Inside(design);
        var target = inside.OrderBy(s => s.RectM.Centre.X)
            .First(s => inside.Any(o => o.RectM.MinX >= s.RectM.MaxX - 1e-6 && ShipDesignLayout.BlocksAlongSpine(s, o))
                        && inside.Any(o => o.RectM.MaxX <= s.RectM.MinX + 1e-6 && ShipDesignLayout.BlocksAlongSpine(s, o)));
        var pairs = inside.SelectMany(a => inside.Where(b => string.CompareOrdinal(a.SlotId, b.SlotId) < 0 && ShipDesignLayout.BlocksAlongSpine(a, b))
            .Select(b => (a: a.SlotId, b: b.SlotId, aFore: a.RectM.Centre.X > b.RectM.Centre.X))).ToList();
        var behind = inside.Where(o => (fore ? o.RectM.MaxX <= target.RectM.MinX + 1e-6 : o.RectM.MinX >= target.RectM.MaxX - 1e-6)
                                       && ShipDesignLayout.BlocksAlongSpine(target, o))
            .OrderBy(o => Math.Abs(o.RectM.Centre.X - target.RectM.Centre.X)).First();
        double gapBefore = fore ? target.RectM.MinX - behind.RectM.MaxX : behind.RectM.MinX - target.RectM.MaxX;
        var engines = Engines(design);
        double sternFace = engines.Max(e => e.RectM.MaxX);
        var overEngines = inside.Where(s => engines.Any(e => ShipDesignLayout.BlocksAlongSpine(s, e))).Select(s => s.SlotId).ToList();

        for (int k = 0; k < 6; k++)
            Assert.That(ShipDesignLayout.SnapAlong(design, target.SlotId, fore, Data, true, 1, out var message), Is.True, message);

        var after = design.Layout!.Slots.ToDictionary(s => s.SlotId);
        foreach (var (a, b, aFore) in pairs)
            Assert.That(after[a].RectM.Centre.X > after[b].RectM.Centre.X, Is.EqualTo(aFore), $"{a} and {b} keep their order");
        var moved = after[target.SlotId];
        var neighbour = after[behind.SlotId];
        double gapAfter = fore ? moved.RectM.MinX - neighbour.RectM.MaxX : neighbour.RectM.MinX - moved.RectM.MaxX;
        Assert.That(gapAfter, Is.GreaterThan(gapBefore + 1), "a gap opens behind it");
        // Pushed aft against the stern, the engines go too (the ship grows aft); no part ever ends behind them.
        double sternNow = Engines(design).Max(e => e.RectM.MaxX);
        Assert.That(sternNow, Is.LessThanOrEqualTo(sternFace + 1e-6));
        foreach (var id in overEngines)
            Assert.That(after[id].RectM.MinX, Is.GreaterThanOrEqualTo(sternNow - 1e-6), id + " stays ahead of the stern engines");
    }

    /// <summary>A part radially clear of another (no overlap across the ship, or at another height) may slide alongside it.</summary>
    [Test]
    public void ARadiallyClearPart_MayOverlapAlongTheSpine()
    {
        SlotPlacement At(double y, double z, double width = 2, double height = 2) => new()
        {
            SlotId = "s", ComponentDesignId = "c", RectM = new RectM(0, y, 4, width), ZM = z, HeightM = height,
        };
        var core = At(0, 0, 4, 4);
        Assert.That(ShipDesignLayout.BlocksAlongSpine(At(0, 0), core), Is.True, "in line on the axis: it pushes");
        Assert.That(ShipDesignLayout.BlocksAlongSpine(At(1.5, 0), core), Is.True, "half over it: it pushes");
        Assert.That(ShipDesignLayout.BlocksAlongSpine(At(3.2, 0), core), Is.False, "Out past the core's side: alongside");
        Assert.That(ShipDesignLayout.BlocksAlongSpine(At(0, 3.2), core), Is.False, "above the core: alongside");
    }
}
