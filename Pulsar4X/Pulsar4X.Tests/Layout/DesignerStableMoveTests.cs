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
/// Designer overhaul phase 1: a moved part leaves the others where they were unless it overlaps them (Q4), Fore on the front part
/// steps past the end (point 7), the style's rounded nose is kept (Q3), and outer parts take free angles (Q5).
/// </summary>
[TestFixture]
[NonParallelizable]
public class DesignerStableMoveTests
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

    ShipDesign BigDesign()
        => _info.ShipDesigns.Values.OrderByDescending(d => d.Components.Sum(c => c.count)).ThenBy(d => d.UniqueID, StringComparer.Ordinal).First().Clone(_info);

    static Dictionary<string, Vec2> Centres(ShipLayout layout) => layout.Slots.ToDictionary(s => s.SlotId, s => s.RectM.Centre);

    List<string> Together(ShipLayout layout, string slotId)
    {
        var ids = ShipDesignLayout.StackOf(layout, slotId);
        if (ShipDesignLayout.MirrorTwinOf(layout, slotId) is { } twin)
            ids.AddRange(ShipDesignLayout.StackOf(layout, twin).Append(twin));
        return ids;
    }

    [Test]
    public void ForeOnTheFrontPart_StepsPastTheEnd_AndTheOthersStayPut()
    {
        var design = BigDesign();
        design.Relayout(Data);
        var before = design.Layout!;
        var front = before.Slots.Where(s => s.Side == SlotSide.Inside).OrderByDescending(s => s.RectM.MaxX).First();
        var together = Together(before, front.SlotId);

        // Fore until there is no stop left ahead; then a press steps it past the end.
        string message = "";
        double x = 0;
        for (int press = 0; press < 20 && !message.Contains("stepped"); press++)
        {
            x = design.Layout!.Find(front.SlotId)!.RectM.Centre.X;
            Assert.That(ShipDesignLayout.SnapAlong(design, front.SlotId, true, Data, true, ShipDesignLayout.EndStepM, out message), Is.True, "Fore always moves the front part");
        }

        var after = design.Layout!;
        Assert.That(message, Does.Contain("stepped"));
        Assert.That(after.Find(front.SlotId)!.RectM.Centre.X, Is.EqualTo(x + ShipDesignLayout.EndStepM).Within(1e-9));
        // Nothing else moved, but an outer part the move left with a new error (its arc now blocked), which is let go and placed again.
        var centres = Centres(before);
        var inputs = ShipDesignLayout.SlotInputs(design, Data).ToDictionary(i => i.SlotId);
        foreach (var slot in after.Slots.Where(s => !together.Contains(s.SlotId)))
            if ((slot.RectM.Centre - centres[slot.SlotId]).Length > 1e-9)
                Assert.That(LayoutRules.ClassifyKind(inputs[slot.SlotId]) != LayoutMountKind.Internal && !slot.Held, Is.True,
                    $"{slot.SlotId} moved though it was not touched");
        Assert.That(after.Slots.Where(s => !together.Contains(s.SlotId) && LayoutRules.ClassifyKind(inputs[s.SlotId]) == LayoutMountKind.Internal)
            .All(s => (s.RectM.Centre - centres[s.SlotId]).Length < 1e-9), Is.True, "no inside part moved");
        Assert.That(after.ArmorOutlineM.Bounds.MaxX, Is.GreaterThan(before.ArmorOutlineM.Bounds.MaxX), "the armour follows the part out");
    }

    [Test]
    public void APartTheMoveOverlaps_IsPushedAlongTheShip_AndNothingElseMoves()
    {
        var design = BigDesign();
        design.Relayout(Data);
        var before = design.Layout!;
        // Two internal parts on the centreline, one ahead of the other: drop the aft one onto the fore one's centre.
        var spine = before.Slots.Where(s => s.Side == SlotSide.Inside && Math.Abs(s.RectM.Centre.Y) < 1e-6 && ShipDesignLayout.MirrorTwinOf(before, s.SlotId) == null)
            .OrderByDescending(s => s.RectM.Centre.X).ToList();
        Assume.That(spine.Count, Is.GreaterThanOrEqualTo(3));
        var target = spine[0];
        var mover = spine[^1];
        ShipDesignLayout.MoveSlot(design, mover.SlotId, null, target.RectM.Centre.X, 0);
        ShipDesignLayout.Settle(design, before, new[] { mover.SlotId }, Data);

        var after = design.Layout!;
        var moved = after.Find(mover.SlotId)!;
        var pushed = after.Find(target.SlotId)!;
        Assert.That(moved.RectM.OverlapArea(pushed.RectM), Is.LessThan(1e-6), "the part it landed on is pushed clear");
        Assert.That(pushed.RectM.Centre.Y, Is.EqualTo(target.RectM.Centre.Y).Within(1e-9), "pushed along the ship only");
        Assert.That(pushed.Held, Is.True);
        Assert.That(pushed.Pinned, Is.False, "a pushed part is held, not pinned");
        // Anything else that moved was pushed in turn: along the ship only, and fore of where the mover landed.
        foreach (var slot in after.Slots.Where(s => s.SlotId != mover.SlotId))
        {
            var was = before.Find(slot.SlotId)!;
            if ((slot.RectM.Centre - was.RectM.Centre).Length < 1e-9)
                continue;
            Assert.That(slot.RectM.Centre.Y, Is.EqualTo(was.RectM.Centre.Y).Within(1e-9), $"{slot.SlotId} moved across the ship");
            Assert.That(slot.RectM.Centre.X, Is.GreaterThan(was.RectM.Centre.X), $"{slot.SlotId} moved aft, against the push (fore here)");
        }
        // Only the mover and the copies on its decks (which go with it) are pinned.
        Assert.That(after.Slots.Where(s => s.Pinned).All(s => (s.RectM.Centre - moved.RectM.Centre).Length < 1e-6), Is.True);
    }

    [Test]
    public void HeldParts_StayWhereTheyAre_WhenTheDesignIsRecalculated()
    {
        var design = BigDesign();
        design.Relayout(Data);
        var front = design.Layout!.Slots.OrderByDescending(s => s.RectM.MaxX).First();
        ShipDesignLayout.SnapAlong(design, front.SlotId, true, Data);
        var held = design.Layout!;
        Assert.That(held.Slots.Count(s => s.Held), Is.GreaterThan(0));

        design.Initialise(_info);

        Assert.That(Centres(design.Layout!), Is.EquivalentTo(Centres(held)), "a save keeps the layout on screen");
        design.Relayout(Data);
        Assert.That(design.Layout!.Slots.Any(s => s.Held), Is.False, "Auto-Layout lets held parts go");
    }

    [Test]
    public void TheStylesNose_IsKept_OnEveryDesign()
    {
        foreach (var source in _info.ShipDesigns.Values)
        {
            var design = source.Clone(_info);
            design.Relayout(Data);
            Assert.That(design.Layout!.Ends.Nose, Is.EqualTo(ShipDesignLayout.StyleFor(design).NoseShape), design.Name);
            Assert.That(design.Layout!.Ends.Stern, Is.EqualTo(ShipDesignLayout.StyleFor(design).SternShape), design.Name);
        }
    }

    [TestCase(0, 0, 0)]
    [TestCase(117, 90, 27)]
    [TestCase(-117, 270, -27)]
    [TestCase(200, 180, 20)]
    [TestCase(315, 0, -45)]
    public void AnAngle_IsAQuarterTurnAndATilt(double angle, int quarter, double tilt)
    {
        var (q, t) = ShipDesignLayout.SplitAngle(angle);
        Assert.That(q, Is.EqualTo(quarter));
        Assert.That(t, Is.EqualTo(tilt).Within(1e-9));
    }

    [Test]
    public void AnOuterPart_TakesAFreeAngle_ItsTwinTheMirror_AndIts3DSolidsTurnWithIt()
    {
        var design = BigDesign();
        design.Relayout(Data);
        var layout = design.Layout!;
        var inputs = ShipDesignLayout.SlotInputs(design, Data).ToDictionary(i => i.SlotId);
        var outer = layout.Slots.FirstOrDefault(s => LayoutRules.ClassifyKind(inputs[s.SlotId]) != LayoutMountKind.Internal
                                                     && ShipDesignLayout.MirrorTwinOf(layout, s.SlotId) != null);
        Assume.That(outer, Is.Not.Null, "the design has a mirrored outer part");
        string twin = ShipDesignLayout.MirrorTwinOf(layout, outer!.SlotId)!;
        double angle = outer.RotationDeg + 20;

        Assert.That(ShipDesignLayout.TurnSlot(design, outer.SlotId, angle, Data), Is.True);

        var turned = design.Layout!.Find(outer.SlotId)!;
        Assert.That(turned.AngleDeg, Is.EqualTo(angle).Within(1e-9));
        Assert.That(turned.TiltDeg, Is.EqualTo(20).Within(1e-9));
        Assert.That(ShipDesignLayout.SplitAngle(design.Layout!.Find(twin)!.AngleDeg), Is.EqualTo(ShipDesignLayout.SplitAngle(-angle)));
        var scene = ShipSceneBuilder.BuildForDesign(design, Data)!;
        var solid = scene.Geometry3D!.Modules.First(m => m.SlotId == outer.SlotId && m.Solid != null).Solid!;
        double axisAngle = Math.Atan2(solid.AxisM.Y, solid.AxisM.X) * 180 / Math.PI;
        double expected = (angle % 360 + 360) % 360;
        Assert.That(((axisAngle - expected) % 360 + 540) % 360 - 180, Is.EqualTo(0).Within(1e-6), "the part's solid axis turns by the whole angle");
    }
}
