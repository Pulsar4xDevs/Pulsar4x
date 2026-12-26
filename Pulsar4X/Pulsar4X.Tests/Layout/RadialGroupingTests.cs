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
/// ADA-340: the ship designer's radial rings, grouping and list rows. An engine ring widens and tightens as one even ring; a solar
/// ring stays one ring when its count changes after a move; sliding panels along the hull leaves the internal stack alone; a row
/// brought to 0 leaves the list.
/// </summary>
[TestFixture]
[NonParallelizable]
public class RadialGroupingTests
{
    const string Raptor = "default-design-raptor";
    const string Panel = "default-design_solarpanel";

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

    /// <summary>The stock Starship: three Raptor (Vac) in a ring at the stern.</summary>
    ShipDesign Starship() => _info.ShipDesigns.Values.Single(d => d.Name == "Starship").Clone(_info);

    /// <summary>The Starship with <paramref name="panels"/> solar panels, added where the designer's + Add lists them, laid out.</summary>
    ShipDesign WithPanels(int panels)
    {
        var design = Starship();
        ShipDesignLayout.AddRowByStyle(design, _info.ComponentDesigns[Panel], panels, Data);
        design.RefreshLayout(Data);
        return design;
    }

    static List<SlotPlacement> Of(ShipDesign design, string componentId)
        => design.Layout!.Slots.Where(s => s.ComponentDesignId == componentId).OrderBy(s => s.SlotId, StringComparer.Ordinal).ToList();

    /// <summary>Asserts the engines stand in one even ring: one spot along the ship, one radius, evenly spaced, mirrored port and starboard.</summary>
    static void AssertEvenRing(IReadOnlyList<SlotPlacement> ring, string because)
    {
        Assert.That(ring.Select(e => e.RectM.Centre.X).Distinct().Count(), Is.EqualTo(1), because + ": one spot along the ship");
        double cy = ring.Average(e => e.RectM.Centre.Y), cz = ring.Average(e => e.ZM);
        Assert.That(cy, Is.EqualTo(0).Within(1e-6), because + ": centred on the centreline");
        var radii = ring.Select(e => Math.Sqrt(Math.Pow(e.RectM.Centre.Y - cy, 2) + Math.Pow(e.ZM - cz, 2))).ToList();
        Assert.That(radii.Max() - radii.Min(), Is.LessThan(1e-6), because + ": one radius");
        var angles = ring.Select(e => Math.Atan2(e.ZM - cz, e.RectM.Centre.Y - cy) * 180 / Math.PI).Select(a => (a + 360) % 360).OrderBy(a => a).ToList();
        for (int k = 0; k < angles.Count; k++)
        {
            double gap = ((k + 1 < angles.Count ? angles[k + 1] : angles[0] + 360) - angles[k]);
            Assert.That(gap, Is.EqualTo(360.0 / ring.Count).Within(1e-6), because + ": evenly spaced");
        }
        Assert.That(ring.Sum(e => e.RectM.Centre.Y), Is.EqualTo(0).Within(1e-6), because + ": mirrored port and starboard");
    }

    [Test]
    public void OutOnAnyEngineOfARing_WidensTheWholeRing_Evenly()
    {
        var start = Of(Starship(), Raptor);
        AssertEvenRing(start, "the stock ring");
        double radius = start.Max(e => e.ZM) - start.Average(e => e.ZM);
        foreach (var engine in start)
        {
            var design = Starship();
            Assert.That(ShipDesignLayout.SnapAcross(design, engine.SlotId, true, Data, true, out var message), Is.True, message);
            var ring = Of(design, Raptor);
            AssertEvenRing(ring, "Out on " + engine.SlotId);
            double now = ring.Max(e => e.ZM) - ring.Average(e => e.ZM);
            Assert.That(now, Is.EqualTo(radius + ShipDesignLayout.RingStep(engine)).Within(1e-6), "one step further out");
            Assert.That(ring.All(e => e.Pinned), Is.True, "the ring is pinned where the player put it");
        }
    }

    [Test]
    public void InOnARing_TightensItEvenly_AndStopsBeforeTheEnginesOverlap()
    {
        var design = Starship();
        string first = Of(design, Raptor)[0].SlotId;
        Assert.That(ShipDesignLayout.SnapAcross(design, first, true, Data, true, out _), Is.True);
        Assert.That(ShipDesignLayout.SnapAcross(design, first, false, Data, true, out var message), Is.True, message);
        AssertEvenRing(Of(design, Raptor), "back in");
        Assert.That(ShipDesignLayout.SnapAcross(design, first, false, Data, true, out message), Is.False, "the stock ring is as tight as it goes");
        AssertEvenRing(Of(design, Raptor), "nothing moved");
    }

    [Test]
    public void AWidenedRing_KeepsItsHeights_ThroughTheSavedPins()
    {
        var edited = Starship();
        ShipDesignLayout.SnapAcross(edited, Of(edited, Raptor)[1].SlotId, true, Data, true, out _);
        // As the designer sends them and the server puts them back (TranslateSaveShipDesign).
        var pins = edited.Layout!.Slots.Where(s => s.Pinned || s.Held)
            .Select(s => new Pulsar4X.Api.ShipLayoutPin(s.SlotId, s.RectM.Centre.X, s.RectM.Centre.Y, s.RotationDeg, s.TiltDeg, s.Held, s.ZM)).ToList();
        var saved = new ShipDesign(_info, "saved", edited.Components.ToList(), edited.Armor);
        saved.UnpinAllSlots();
        foreach (var pin in pins)
        {
            if (pin.Held)
                saved.HoldSlot(pin.SlotId, pin.CentreX, pin.CentreY, pin.RotationDeg, pin.TiltDeg, pin.ZM);
            else
                saved.PinSlot(pin.SlotId, pin.CentreX, pin.CentreY, pin.RotationDeg, pin.TiltDeg, pin.ZM);
        }
        saved.RefreshLayout(Data);
        var before = Of(edited, Raptor);
        var after = Of(saved, Raptor);
        for (int k = 0; k < before.Count; k++)
        {
            Assert.That(after[k].RectM.Centre.Y, Is.EqualTo(before[k].RectM.Centre.Y).Within(1e-6));
            Assert.That(after[k].ZM, Is.EqualTo(before[k].ZM).Within(1e-6), "the height came back with the pin");
        }
    }

    [TestCase(false, 1)]
    [TestCase(false, 2)]
    [TestCase(false, 3)]
    [TestCase(true, 1)]
    [TestCase(true, 2)]
    [TestCase(true, 3)]
    public void PanelsAddedAfterAMove_JoinTheirDesignsRing_NotASecondOne(bool side, int before)
    {
        var design = WithPanels(before);
        if (side)
            ShipDesignLayout.MountOnSpine(design, Of(design, Panel)[0].SlotId, false, Data, true);
        Assert.That(ShipDesignLayout.SnapAlong(design, Of(design, Panel)[0].SlotId, true, Data, true, 1, out var message), Is.True, message);
        int row = design.Components.FindIndex(c => c.design.UniqueID == Panel);
        design.Components[row] = (design.Components[row].design, 6);
        design.RefreshLayout(Data);

        var panels = Of(design, Panel);
        Assert.That(panels, Has.Count.EqualTo(6));
        Assert.That(panels.All(p => p.OnSpine), Is.True, "six panels stand in a ring, none flat on the plan");
        Assert.That(panels.Select(p => p.SideRing).Distinct().Count(), Is.EqualTo(1), "one mount for the design's panels");
        Assert.That(panels.All(p => p.SideRing == side), Is.True, "the added panels took the design's mount");
        Assert.That(panels.Select(p => Math.Round(p.RectM.Centre.X, 6)).Distinct().Count(), Is.EqualTo(1), "one spot along the ship");
        Assert.That(panels.Select(p => p.AroundDeg).OrderBy(a => a), Is.EqualTo(SpineMounts.RingAngles(6, side).OrderBy(a => a)).Within(1e-6),
            "evenly round the hull");
        // The 2D plan matches the 3D ring: as many panels to port as to starboard, mirrored.
        Assert.That(panels.Sum(p => p.RectM.Centre.Y), Is.EqualTo(0).Within(1e-6), "balanced port and starboard on the plan");
    }

    [TestCase(1, false)]
    [TestCase(2, true)]
    [TestCase(6, false)]
    [TestCase(6, true)]
    public void SlidingPanelsAlongTheHull_LeavesTheInternalStackAndEnginesAlone(int panels, bool side)
    {
        var design = WithPanels(panels);
        if (side)
            ShipDesignLayout.MountOnSpine(design, Of(design, Panel)[0].SlotId, false, Data, true);
        var start = design.Layout!;
        for (int k = 0; k < 6; k++)
            ShipDesignLayout.SnapAlong(design, Of(design, Panel)[0].SlotId, k < 3, Data, true, 1, out _);
        foreach (var slot in design.Layout!.Slots.Where(s => s.ComponentDesignId != Panel))
        {
            var was = start.Find(slot.SlotId)!;
            Assert.That(slot.RectM.Centre.X, Is.EqualTo(was.RectM.Centre.X).Within(1e-6), slot.SlotId + " stayed along the ship");
            Assert.That(slot.RectM.Centre.Y, Is.EqualTo(was.RectM.Centre.Y).Within(1e-6), slot.SlotId + " stayed across");
            Assert.That(slot.ZM, Is.EqualTo(was.ZM).Within(1e-6), slot.SlotId + " stayed at its height");
        }
        AssertEvenRing(Of(design, Raptor), "the engine ring after the panels slid");
    }

    /// <summary>Ship designer 1222b: the Starship's Raptor ring is held by a spoke to each engine, in the plan and in 3D.</summary>
    [Test]
    public void TheStarshipsEngineRing_IsHeldByASpokeToEachEngine_In2DAnd3D()
    {
        var design = Starship();
        var supports = ShipSupports.Of(design, design.Layout, _info.Data, Data);
        var engines = Of(design, Raptor).Select(e => e.SlotId).ToList();
        var spokes = supports.Where(s => s.Spoke != null && engines.Contains(s.ForeSlotId)).ToList();
        Assert.That(spokes.Select(s => s.ForeSlotId).OrderBy(id => id, StringComparer.Ordinal), Is.EqualTo(engines), "one spoke to every Raptor");
        Assert.That(spokes.Select(s => s.AftSlotId).Distinct().Count(), Is.EqualTo(1), "all off one hub or central part");
        Assert.That(supports.Where(s => s.Spoke == null).Select(s => s.AftSlotId), Has.None.AnyOf(engines.Cast<object>().ToArray()),
            "no part rests on one engine alone");

        var scene = Pulsar4X.Damage.ShipSceneBuilder.BuildForDesign(design, Data)!;
        foreach (var spoke in spokes)
        {
            var struts = scene.Geometry3D!.Modules.Where(v => v.SlotId == spoke.Id).ToList();
            Assert.That(struts, Has.Count.EqualTo(ShipSupports.StrutsPerSupport), "the spoke's struts in 3D");
            Assert.That(struts.All(v => v.Solid!.AxisM.X == 0), Is.True, "in the ring's section");
            Assert.That(scene.Slices[0].Blocks.Count(b => b.SlotId == spoke.Id), Is.EqualTo(2), "and in the plan");
        }
    }

    [Test]
    public void InAndOut_DoNotMoveARingOfPanels_AndSaySo()
    {
        var design = WithPanels(6);
        var before = Of(design, Panel);
        Assert.That(ShipDesignLayout.SnapAcross(design, before[2].SlotId, true, Data, true, out var message), Is.False);
        Assert.That(message, Does.Contain("Fore and Aft"));
        Assert.That(Of(design, Panel).Select(p => p.RectM), Is.EqualTo(before.Select(p => p.RectM)));
    }

    [Test]
    public void ARowBroughtTo0_LeavesTheList_AndA0RowIsNoDesignChange()
    {
        var rows = new List<(string design, int count)> { ("bunk", 1), ("bunk", 2), ("tank", 1) };
        Assert.That(ShipDesignUi.LowerCount(rows, 1, 1), Is.False);
        Assert.That(rows[1], Is.EqualTo(("bunk", 1)));
        Assert.That(ShipDesignUi.LowerCount(rows, 1, 10), Is.True, "down to 0: removed");
        Assert.That(rows, Is.EqualTo(new[] { ("bunk", 1), ("tank", 1) }));

        var saved = new List<(string design, int count)> { ("bunk", 1), ("bunk", 0), ("tank", 0) };
        Assert.That(ShipDesignUi.RemoveEmptyRows(saved), Is.True);
        Assert.That(saved, Is.EqualTo(new[] { ("bunk", 1) }));

        var stored = Starship();
        int crewRow = stored.Components.FindIndex(c => c.design.UniqueID == "default-design-crew-quarters-1");
        stored.Components.Insert(crewRow, (stored.Components[crewRow].design, 0));
        var edit = stored.Components.Where(c => c.count > 0).ToList();
        Assert.That(ShipDesignEdit.IsDesignChange(stored, stored.Name, edit, stored.Armor.type, stored.Armor.thickness, stored.Tanker), Is.False,
            "dropping a row of 0 does not make a built design save as a copy");
    }
}
