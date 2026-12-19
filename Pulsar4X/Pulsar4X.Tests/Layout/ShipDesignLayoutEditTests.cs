using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>The designer's layout edits on a ShipDesign: pin, unpin, unpin all, style, validation, and a layout made on create and save.</summary>
[TestFixture]
[NonParallelizable]
public class ShipDesignLayoutEditTests
{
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

    /// <summary>A working copy of the faction's design with the most slots.</summary>
    ShipDesign BigDesign()
        => _info.ShipDesigns.Values.OrderByDescending(d => d.Components.Sum(c => c.count)).ThenBy(d => d.UniqueID, StringComparer.Ordinal).First().Clone(_info);

    static List<string> SlotIds(ShipDesign design) => ShipDesignLayout.SlotInputs(design, null).Select(s => s.SlotId).ToList();

    [Test]
    public void ANewDesign_HasALayoutOfAllItsSlots_AtOnce()
    {
        var parts = BigDesign().Components.ToList();
        var design = new ShipDesign(_info, "fresh", parts, BigDesign().Armor);

        Assert.That(design.Layout, Is.Not.Null, "made on create, not at the first hit");
        Assert.That(ShipDesignLayout.Matches(design.Layout!, ShipDesignLayout.SlotInputs(design, Data)), Is.True);
    }

    [Test]
    public void ADesignWithNoComponents_GetsAnEmptyLayout()
    {
        var design = new ShipDesign(_info, "bare", new List<(ComponentDesign design, int count)>(), BigDesign().Armor);
        Assert.That(design.Layout, Is.Not.Null);
        Assert.That(design.Layout!.Slots, Is.Empty);
        Assert.That(design.LayoutProblems(Data), Is.Empty);
    }

    [Test]
    public void EveryDesignFromData_HasALayout()
    {
        Assert.That(_info.ShipDesigns.Values.Where(d => d.Layout == null).Select(d => d.Name), Is.Empty);
    }

    [Test]
    public void InitialisingAgain_KeepsAnUnchangedLayout_AndASavedChangeGetsANewOne()
    {
        var design = BigDesign();
        design.Initialise(_info);
        var first = design.Layout!;

        design.Initialise(_info);
        Assert.That(design.Layout, Is.SameAs(first), "nothing changed, so the layout and its version are kept");

        design.Armor = (design.Armor.type, design.Armor.thickness + 200);
        design.Initialise(_info);
        Assert.That(design.Layout, Is.Not.SameAs(first), "thicker armour changes the outline");
        Assert.That(design.LayoutVersion, Is.EqualTo(first.LayoutVersion + 1));
        _info.ShipDesigns.Remove(design.UniqueID);
        _info.IndustryDesigns.Remove(design.UniqueID);
    }

    [Test]
    public void PinSlot_MovesAndPinsOnlyThatSlot_AndRelayoutKeepsIt()
    {
        var design = BigDesign();
        var before = design.Layout!;
        var slot = before.Slots[0];

        double noseX = before.ArmorOutlineM.Bounds.MaxX + 50;
        Assert.That(design.PinSlot(slot.SlotId, noseX, 7, slot.RotationDeg), Is.True);
        var pinned = design.Layout!.Find(slot.SlotId)!;
        Assert.That(pinned.Pinned, Is.True);
        Assert.That(pinned.RectM.Centre, Is.EqualTo(new Vec2(noseX, 7)));
        Assert.That(pinned.RectM.Length, Is.EqualTo(slot.RectM.Length));
        Assert.That(pinned.Side, Is.EqualTo(SlotSide.Outside), "50 m off the nose is outside the armour");
        Assert.That(design.Layout.Slots.Where(s => s.SlotId != slot.SlotId), Is.EqualTo(before.Slots.Where(s => s.SlotId != slot.SlotId)),
            "nothing else moves until the next layout");

        var after = design.Relayout(Data);
        Assert.That(after.Find(slot.SlotId)!.RectM, Is.EqualTo(pinned.RectM));
        Assert.That(after.Find(slot.SlotId)!.Pinned, Is.True);
    }

    [Test]
    public void PinSlot_AQuarterTurnSwapsTheFootprint_AndBadInputIsRefused()
    {
        var design = BigDesign();
        var slot = design.Layout!.Slots.First(s => Math.Abs(s.RectM.Length - s.RectM.Width) > 1e-6);
        int turned = (slot.RotationDeg + 90) % 360;

        Assert.That(design.PinSlot(slot.SlotId, slot.RectM.Centre.X, slot.RectM.Centre.Y, turned), Is.True);
        var placed = design.Layout!.Find(slot.SlotId)!;
        Assert.That(placed.RotationDeg, Is.EqualTo(turned));
        Assert.That(placed.RectM.Length, Is.EqualTo(slot.RectM.Width));
        Assert.That(placed.RectM.Width, Is.EqualTo(slot.RectM.Length));

        Assert.That(design.PinSlot("no-such-slot", 0, 0, 0), Is.False);
        Assert.Throws<ArgumentOutOfRangeException>(() => design.PinSlot(slot.SlotId, 0, 0, 45));
        Assert.Throws<ArgumentException>(() => design.PinSlot(slot.SlotId, double.NaN, 0, 0));
    }

    [Test]
    public void UnpinSlot_AndUnpinAll_ClearThePins_AndAutoLayoutThenMatchesAFreshLayout()
    {
        var design = BigDesign();
        var fresh = design.Relayout(Data);
        var a = fresh.Slots[0];
        var b = fresh.Slots[1];
        design.PinSlot(a.SlotId, a.RectM.Centre.X + 40, 0, a.RotationDeg);
        design.PinSlot(b.SlotId, b.RectM.Centre.X - 40, 0, b.RotationDeg);

        Assert.That(design.UnpinSlot(a.SlotId), Is.True);
        Assert.That(design.UnpinSlot(a.SlotId), Is.False, "already unpinned");
        Assert.That(design.Layout!.Find(a.SlotId)!.Pinned, Is.False);
        Assert.That(design.Layout.Find(a.SlotId)!.RectM.Centre.X, Is.EqualTo(a.RectM.Centre.X + 40), "unpinning does not move it");
        Assert.That(design.Layout.Find(b.SlotId)!.Pinned, Is.True);

        design.PinSlot(a.SlotId, a.RectM.Centre.X + 40, 0, a.RotationDeg);
        Assert.That(design.UnpinAllSlots(), Is.EqualTo(2));
        Assert.That(design.Layout!.Slots.Any(s => s.Pinned), Is.False);
        Assert.That(design.UnpinAllSlots(), Is.EqualTo(0));

        var again = design.Relayout(Data);
        Assert.That(ShipDesignLayout.SamePlan(again, fresh), Is.True, "with no pins the solver puts everything back");
    }

    [Test]
    public void SetLayoutStyle_StoresTheIdAndLaysOutInThatStyle()
    {
        var design = BigDesign();
        design.SetLayoutStyle(LayoutStylePresets.BalancedWarship.Id, Data);
        Assert.That(design.LayoutStyleId, Is.EqualTo("balanced-warship"));
        Assert.That(design.Layout!.StyleId, Is.EqualTo("balanced-warship"));
        Assert.That(design.Layout.SpacedArmorOutlineM, Is.Not.Null, "the warship style has spaced armour");

        design.SetLayoutStyle(LayoutStylePresets.SlimFreighter.Id, Data);
        Assert.That(design.Layout!.StyleId, Is.EqualTo("slim-freighter"));
        Assert.That(design.Layout.SpacedArmorOutlineM, Is.Null);

        design.SetLayoutStyle(null, Data);
        Assert.That(design.Layout!.StyleId, Is.EqualTo(ResolvedLayoutStyle.Defaults.Id));
    }

    [Test]
    public void ArmorMass_MatchesWhatRecalculateAdds()
    {
        var design = BigDesign();
        Assert.That(ShipDesign.ArmorMass(design.Components, design.Armor, _info.Data.CargoGoods),
            Is.EqualTo(ShipDesign.GetArmorMass(design.DamageProfileDB, _info.Data.CargoGoods)));
    }

    [Test]
    public void StyleChoices_StartWithTheDefault_ThenEveryPreset()
    {
        var choices = ShipDesignLayout.StyleChoices();
        Assert.That(choices[0].Id, Is.EqualTo(ResolvedLayoutStyle.Defaults.Id));
        Assert.That(choices.Skip(1).Select(c => c.Id), Is.EqualTo(LayoutStylePresets.All.Select(p => p.Id)));
    }

    [Test]
    public void ValidateLayout_ReportsASlotDraggedOntoAnother_InReadableLines()
    {
        var design = BigDesign();
        var slots = design.Layout!.Slots;
        // The first part in list order (slot ids no longer follow the rows, designer overhaul phase 4).
        var a = design.Layout.Find(ShipDesignLayout.SlotInputs(design, Data)[0].SlotId)!;
        var b = slots.First(s => s.ComponentDesignId != a.ComponentDesignId && s.Side == SlotSide.Inside && s.MountedOnSlotId == null);
        design.PinSlot(a.SlotId, b.RectM.Centre.X, b.RectM.Centre.Y, a.RotationDeg);
        var result = design.ValidateLayout(Data);
        // It overlaps b, or a copy on b's decks (one at its own height).
        Assert.That(result.Errors.Any(e => e.Code == LayoutIssueCode.OverlappingSlots
            && (e.SlotId == a.SlotId && e.Message.Contains(b.ComponentDesignId) || e.SlotId.EndsWith(b.ComponentDesignId) && e.Message.Contains(a.SlotId))), Is.True);

        var lines = design.LayoutProblems(Data);
        Assert.That(lines, Has.Some.StartsWith("Error: ").And.Contains("overlaps"));
        Assert.That(lines.Any(l => l.Contains(a.SlotId) || l.Contains(b.SlotId)), Is.False, "slots are named by their components, not ids");
        var names = ShipDesignLayout.SlotNames(design);
        Assert.That(lines.Any(l => l.Contains(names[a.SlotId])), Is.True);
    }

    /// <summary>An internal slot of the design that is not mounted on anything.</summary>
    string InternalSlot(ShipDesign design)
        => ShipDesignLayout.SlotInputs(design, Data).Where(s => LayoutRules.ClassifyKind(s) == LayoutMountKind.Internal && s.MountedOnSlotId == null)
            .OrderBy(s => s.SlotId, StringComparer.Ordinal).First().SlotId;

    [Test]
    public void Recontour_WrapsTheArmourRoundADraggedInternal_AtOnce()
    {
        var design = BigDesign();
        string id = InternalSlot(design);
        var slot = design.Layout!.Find(id)!;
        double outY = design.Layout.ArmorOutlineM.Bounds.MaxY + 15;
        design.PinSlot(id, slot.RectM.Centre.X, outY, slot.RotationDeg);
        Assert.That(design.ValidateLayout(Data).Has(LayoutIssueCode.InternalOutsideHull, id), Is.True, "the old outline does not reach it");

        var before = design.Layout!;
        design.Layout = ShipDesignLayout.Recontour(design, before, Data);
        Assert.That(design.Layout.Slots.Select(s => s.RectM), Is.EqualTo(before.Slots.Select(s => s.RectM)), "nothing moves");
        Assert.That(design.Layout.Find(id)!.Side, Is.EqualTo(SlotSide.Inside));
        Assert.That(design.ValidateLayout(Data).Has(LayoutIssueCode.InternalOutsideHull), Is.False, "the armour follows the slot");
    }

    [Test]
    public void DropSlot_SnapsAgainstItsNeighbour_PinsIt_AndTheArmourWrapsIt()
    {
        var design = BigDesign();
        string id = InternalSlot(design);
        var slot = design.Layout!.Find(id)!;
        double outY = ShipLayoutView.PlanBounds(design.Layout).MaxY + 20;
        // Pin the hull-mounted slots where they are: a flank weapon left free is laid out again onto the armour wrapped
        // round the dragged slot, right beside it, and the drop is then already touching.
        var inputs = ShipDesignLayout.SlotInputs(design, Data);
        foreach (var exposed in design.Layout.Slots.Where(s => LayoutRules.ClassifyKind(inputs.Single(i => i.SlotId == s.SlotId)) != LayoutMountKind.Internal).ToList())
            design.PinSlot(exposed.SlotId, exposed.RectM.Centre.X, exposed.RectM.Centre.Y, exposed.RotationDeg);
        design.PinSlot(id, slot.RectM.Centre.X, outY, slot.RotationDeg);

        Assert.That(ShipDesignLayout.DropSlot(design, id, Data, snap: true), Is.True);
        var dropped = design.Layout!.Find(id)!;
        Assert.That(dropped.Pinned, Is.True);
        Assert.That(dropped.RectM.Centre.Y, Is.LessThan(outY), "pulled back in");
        var others = design.Layout.Slots.Where(s => s.SlotId != id).ToList();
        Assert.That(others.All(o => o.RectM.OverlapArea(dropped.RectM) <= 1e-9), Is.True, "overlaps nothing");
        var style = ShipDesignLayout.StyleFor(design);
        double armour = ShipDesignLayout.HullFor(design, style).ArmorThicknessM;
        // DistanceTo is the straight-line gap, so a slot that settles corner to corner on the bulkhead gap is up to
        // sqrt(2) times the gap away (here 0.5 m on X and 0.5 m on Y from the crew quarters). Compare the larger
        // axis gap instead: it equals the clearance for both a face-flush and a corner-flush snap.
        static double AxisGap(RectM a, RectM b) => Math.Max(
            Math.Max(0, Math.Max(a.MinX, b.MinX) - Math.Min(a.MaxX, b.MaxX)),
            Math.Max(0, Math.Max(a.MinY, b.MinY) - Math.Min(a.MaxY, b.MaxY)));
        Assert.That(others.Min(o => AxisGap(o.RectM, dropped.RectM)), Is.LessThanOrEqualTo(style.BulkheadGapM + armour + 1e-9),
            "flush, or a bulkhead gap (and the armour) off its neighbour, face to face or corner to corner");
        Assert.That(LayoutSnap.SnapSlot(design.Layout, id, ShipDesignLayout.SlotInputs(design, Data), style, armour), Is.EqualTo(dropped.RectM),
            "it has settled: snapping again would not move it");
        var check = design.ValidateLayout(Data);
        Assert.That(check.Has(LayoutIssueCode.InternalOutsideHull, id), Is.False);
        Assert.That(check.Has(LayoutIssueCode.OverlappingSlots, id), Is.False);

        // Dropping it again where it is changes nothing.
        var settled = design.Layout;
        ShipDesignLayout.DropSlot(design, id, Data, snap: true);
        Assert.That(design.Layout!.Find(id)!.RectM, Is.EqualTo(dropped.RectM));
        Assert.That(ShipDesignLayout.SamePlan(design.Layout, settled), Is.True);
    }

    [Test]
    public void DropSlot_WithoutSnap_LeavesItWhereItWasDropped()
    {
        var design = BigDesign();
        string id = InternalSlot(design);
        var slot = design.Layout!.Find(id)!;
        double outY = ShipLayoutView.PlanBounds(design.Layout).MaxY + 20;
        design.PinSlot(id, slot.RectM.Centre.X, outY, slot.RotationDeg);

        Assert.That(ShipDesignLayout.DropSlot(design, id, Data, snap: false), Is.True);
        Assert.That(design.Layout!.Find(id)!.RectM.Centre, Is.EqualTo(new Vec2(slot.RectM.Centre.X, outY)));
        Assert.That(design.ValidateLayout(Data).Has(LayoutIssueCode.InternalOutsideHull, id), Is.False, "the armour reaches out to it");
        Assert.That(ShipDesignLayout.DropSlot(design, "no-such-slot", Data, snap: true), Is.False);
    }

    [Test]
    public void Describe_PutsErrorsFirst_AndNamesSlots()
    {
        var result = new LayoutValidationResult(
            new[] { new LayoutIssue(LayoutIssueCode.OverlappingSlots, LayoutIssueSeverity.Error, "r1.10:x", "Slot 'r1.10:x' overlaps slot 'r1.1:x'.") },
            new[] { new LayoutIssue(LayoutIssueCode.SymmetryViolation, LayoutIssueSeverity.Warning, "r1.1:x", "Slot 'r1.1:x' has no mirror twin across the centreline.") });
        var names = new Dictionary<string, string> { ["r1.1:x"] = "Laser #2", ["r1.10:x"] = "Laser #11" };

        Assert.That(ShipDesignLayout.Describe(result, names), Is.EqualTo(new[]
        {
            "Error: Laser #11: Slot 'Laser #11' overlaps slot 'Laser #2'.",
            "Warning: Laser #2: Slot 'Laser #2' has no mirror twin across the centreline.",
        }));
    }
}
