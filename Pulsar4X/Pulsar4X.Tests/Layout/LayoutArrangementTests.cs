using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Ship designer 1224 on the Warp Tech start's designs: rows and parts move each other whether the part is inside, outside or an
/// engine; the style suggests where a new row goes; copies inside the hull switch between decks and side by side; and the 3D scene
/// and supports of pods and flanking parts hold together.
/// </summary>
[TestFixture]
[NonParallelizable]
public class LayoutArrangementTests
{
    const string Raptor = "default-design-raptor", Bunk = "default-design-crew-quarters-1", Tank = "default-design-fuel-tank-3000";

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

    ShipDesign Stock(string name) => _info.ShipDesigns.Values.Single(d => d.Name == name).Clone(_info);

    static List<SlotPlacement> Of(ShipDesign design, string componentId)
        => design.Layout!.Slots.Where(s => s.ComponentDesignId == componentId).OrderBy(s => s.SlotId, StringComparer.Ordinal).ToList();

    static int Row(ShipDesign design, string componentId) => design.Components.FindIndex(c => c.design.UniqueID == componentId);

    static void MoveRow(ShipDesign design, string componentId, int to)
    {
        int from = Row(design, componentId);
        var row = design.Components[from];
        design.Components.RemoveAt(from);
        design.Components.Insert(to, row);
    }

    void AssertClean(ShipDesign design, string label)
        => Assert.That(design.ValidateLayout(Data).Errors, Is.Empty, label + ": " + string.Join("\n", design.LayoutProblems(Data)));

    /// <summary>The design's 3D scene has every part, its supports' mass, and every strut meeting the parts it joins in the plan.</summary>
    void AssertSceneHolds(ShipDesign design, string label)
    {
        var scene = ShipSceneBuilder.BuildForDesign(design, Data)!;
        Assert.That(design.Layout!.Slots.Select(s => s.SlotId), Is.SubsetOf(scene.Modules!.Select(m => m.SlotId)), label);
        foreach (var solid in scene.Geometry3D!.Modules)
            Assert.That(double.IsFinite(solid.CenterM.X + solid.CenterM.Y + solid.CenterM.Z) && solid.VolumeM3 > 0, Is.True, $"{label}: {solid.SlotId}");
        foreach (var strut in ShipSupports.Of(design, design.Layout, _info.Data, Data).Where(s => !s.Hub && s.Spoke == null))
            foreach (var end in new[] { strut.ForeSlotId, strut.AftSlotId }.Where(id => id != null && !ShipSupports.IsSupportSlot(id)))
                Assert.That(strut.PlanRect.DistanceTo(design.Layout.Find(end!)!.RectM), Is.LessThan(1e-6), $"{label}: {strut.ForeSlotId}'s strut meets {end}");
    }

    // ---- List to plan and plan to list ----

    [Test]
    public void StockDesigns_AreListedInTheStylesOrder_AndLaidOutWithoutErrors()
    {
        foreach (var design in _info.ShipDesigns.Values.Where(d => d.Layout != null))
        {
            AssertClean(design, design.Name);
            var inside = ShipDesignLayout.SlotInputs(design, Data).Where(i => LayoutRules.ClassifyKind(i) == LayoutMountKind.Internal || i.Category == CoreCategory.Engines).ToList();
            Assert.That(LayoutRules.OutOfListOrder(design.Layout!, inside), Is.Empty, design.Name);
        }
    }

    [Test]
    public void AnEngineRowMovedUpTheList_BecomesSidePods_AndMovedBackReturnsToTheStern()
    {
        var design = Stock("Freighter");
        Assert.That(Of(design, Raptor).Select(e => e.Side), Is.All.EqualTo(SlotSide.Straddle));
        MoveRow(design, Raptor, design.Components.Count / 2);
        design.RelayoutInListOrder(Data);
        AssertClean(design, "pods");
        var pods = Of(design, Raptor);
        Assert.That(pods.Select(e => e.Side), Is.All.EqualTo(SlotSide.Outside));
        Assert.That(pods[0].RectM, Is.EqualTo(pods[1].RectM.MirroredY));
        double aftmost = design.Layout!.Slots.Where(s => s.Side == SlotSide.Inside).Min(s => s.RectM.Centre.X);
        Assert.That(pods[0].RectM.Centre.X, Is.GreaterThan(aftmost));
        AssertSceneHolds(design, "pods");

        MoveRow(design, Raptor, design.Components.Count - 1);
        design.RelayoutInListOrder(Data);
        AssertClean(design, "back at the stern");
        Assert.That(Of(design, Raptor).Select(e => e.Side), Is.All.EqualTo(SlotSide.Straddle));
    }

    [Test]
    public void PodsDraggedPastAPartsCentre_MoveTheirRow()
    {
        var design = Stock("Freighter");
        MoveRow(design, Raptor, design.Components.Count / 2);
        design.RelayoutInListOrder(Data);
        int row = Row(design, Raptor);
        var pod = Of(design, Raptor)[0];
        var inside = design.Layout!.Slots.Where(s => s.Side == SlotSide.Inside).ToList();
        // To just fore of the next inside part's centre.
        double next = inside.Select(s => s.RectM.Centre.X).Where(x => x > pod.RectM.Centre.X + 0.01).Min();
        ShipDesignLayout.MoveSlot(design, pod.SlotId, ShipDesignLayout.MirrorTwinOf(design.Layout, pod.SlotId), next + 0.01, pod.RectM.Centre.Y);
        Assert.That(ShipDesignLayout.ReorderRowByPlan(design, pod.SlotId, Data), Is.True);
        Assert.That(Row(design, Raptor), Is.LessThan(row));
    }

    [Test]
    public void ANewRow_GoesWhereTheStyleSuggests_AndStaysWhereThePlayerPutsIt()
    {
        var design = Stock("Cargo Courier");
        int tank = ShipDesignLayout.AddRowByStyle(design, _info.ComponentDesigns["default-design-fuel-tank-1500"], 1, Data);
        Assert.That(tank, Is.GreaterThan(Row(design, "default-design-Cockpit")).And.LessThan(Row(design, "default-design-rs-25")), "fuel aft, ahead of the engine");
        var bow = Stock("Cargo Courier");
        MoveRow(bow, Tank, 0);
        bow.RelayoutInListOrder(Data);
        bow.RefreshLayout(Data);
        Assert.That(Row(bow, Tank), Is.EqualTo(0));
        Assert.That(Of(bow, Tank)[0].RectM.Centre.X, Is.GreaterThanOrEqualTo(Of(bow, "default-design-Cockpit")[0].RectM.Centre.X - 1e-6), "not sent aft again");
    }

    // ---- Decks and side by side ----

    static (int Port, int Middle, int Starboard) Sides(IEnumerable<SlotPlacement> copies)
        => (copies.Count(s => s.RectM.Centre.Y > 1e-3), copies.Count(s => Math.Abs(s.RectM.Centre.Y) <= 1e-3), copies.Count(s => s.RectM.Centre.Y < -1e-3));

    [TestCase("Cargo Courier", 4, 2, 0)]
    [TestCase("Sanctum Adroit Gunship", 3, 1, 1)]
    public void Out_SplitsADeckStackIntoAMirroredPair_AndIn_StacksItAgain(string name, int count, int each, int middle)
    {
        var design = Stock(name);
        design.Relayout(Data);
        string id = Of(design, Bunk)[0].SlotId;
        double x = design.Layout!.Find(id)!.RectM.Centre.X;
        Assert.That(ShipDesignLayout.IsSideBySide(design, id, Data), Is.False, "in decks to start with");

        Assert.That(ShipDesignLayout.SnapAcross(design, id, true, Data, true, out var message), Is.True, message);
        Assert.That(Sides(Of(design, Bunk)), Is.EqualTo((each, middle, each)));
        Assert.That(Of(design, Bunk).Select(s => s.RectM.Centre.X), Is.All.EqualTo(x).Within(1e-6), "at the same station");
        Assert.That(ShipDesignLayout.IsSideBySide(design, id, Data), Is.True);
        AssertClean(design, "side by side");
        AssertSceneHolds(design, "side by side");

        // A copy off the centreline moves with its mirror twin.
        var port = Of(design, Bunk).First(s => s.RectM.Centre.Y > 1e-3);
        string? twin = ShipDesignLayout.MirrorTwinOf(design.Layout!, port.SlotId);
        Assert.That(twin, Is.Not.Null);
        Assert.That(design.Layout!.Find(twin!)!.RectM.Centre.Y, Is.EqualTo(-port.RectM.Centre.Y).Within(1e-6));

        // Laid out again, the arrangement is kept.
        design.UnpinAllSlots();
        design.Relayout(Data);
        Assert.That(Sides(Of(design, Bunk)), Is.EqualTo((each, middle, each)), "kept by a re-layout");

        // In as often as there are stops ends in decks again.
        int steps = 0;
        while (ShipDesignLayout.IsSideBySide(design, id, Data) == true && steps++ < 20)
        {
            string off = Of(design, Bunk).First(s => s.RectM.Centre.Y > 1e-3).SlotId;
            Assert.That(ShipDesignLayout.SnapAcross(design, off, false, Data, true, out message), Is.True, message);
        }
        Assert.That(Sides(Of(design, Bunk)), Is.EqualTo((0, count, 0)), "in decks again");
        Assert.That(Of(design, Bunk).Select(s => Math.Round(s.ZM, 3)), Is.Unique);
        AssertClean(design, "in decks");
    }

    [Test]
    public void TheArrangementSwitch_IsOnlyForCopiesInsideTheHull()
    {
        var design = Stock("Freighter");
        Assert.That(ShipDesignLayout.IsSideBySide(design, Of(design, Raptor)[0].SlotId, Data), Is.Null, "an engine");
        Assert.That(ShipDesignLayout.IsSideBySide(design, Of(design, "default-design-bridge-well")[0].SlotId, Data), Is.Null, "one alone");
        string bunk = Of(design, Bunk)[0].SlotId;
        Assert.That(ShipDesignLayout.SetSideBySide(design, bunk, true, Data, out var message), Is.True, message);
        Assert.That(ShipDesignLayout.SetSideBySide(design, bunk, true, Data, out _), Is.False, "already so");
        Assert.That(ShipDesignLayout.SetSideBySide(design, bunk, false, Data, out message), Is.True, message);
        Assert.That(ShipDesignLayout.IsSideBySide(design, bunk, Data), Is.False);
    }

    [Test]
    public void ShiftMovesOneSideAlone()
    {
        var design = Stock("Cargo Courier");
        string bunk = Of(design, Bunk)[0].SlotId;
        Assert.That(ShipDesignLayout.SetSideBySide(design, bunk, true, Data, out var message), Is.True, message);
        var port = Of(design, Bunk).First(s => s.RectM.Centre.Y > 1e-3);
        var starboard = Of(design, Bunk).Where(s => s.RectM.Centre.Y < -1e-3).ToDictionary(s => s.SlotId, s => s.RectM);
        ShipDesignLayout.NudgeSlot(design, port.SlotId, 0, 0.5, Data, mirror: false);
        Assert.That(design.Layout!.Find(port.SlotId)!.RectM.Centre.Y, Is.EqualTo(port.RectM.Centre.Y + 0.5).Within(1e-6));
        foreach (var (id, rect) in starboard)
            Assert.That(design.Layout.Find(id)!.RectM, Is.EqualTo(rect));
    }

    [Test]
    public void CopiesSplitBesideALongerPart_StandClearOfIt_PortAndStarboard()
    {
        var design = Stock("Cargo Courier");
        design.Relayout(Data);
        var tank = Of(design, Tank)[0];
        foreach (var bunk in Of(design, Bunk))
            design.PinSlot(bunk.SlotId, tank.RectM.Centre.X, 0, bunk.RotationDeg, bunk.TiltDeg, bunk.ZM);
        Assert.That(ShipDesignLayout.SetSideBySide(design, Of(design, Bunk)[0].SlotId, true, Data, out var message), Is.True, message);
        Assert.That(Of(design, Tank)[0].RectM, Is.EqualTo(tank.RectM), "the tank stays");
        Assert.That(Sides(Of(design, Bunk)), Is.EqualTo((2, 0, 2)));
        foreach (var bunk in Of(design, Bunk))
        {
            Assert.That(bunk.RectM.OverlapArea(tank.RectM), Is.EqualTo(0).Within(1e-9));
            Assert.That(bunk.Side, Is.EqualTo(SlotSide.Inside));
        }
        AssertClean(design, "flanking the tank");
        AssertSceneHolds(design, "flanking the tank");
    }
}
