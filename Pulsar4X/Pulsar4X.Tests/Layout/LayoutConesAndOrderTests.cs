using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using static Pulsar4X.Tests.Layout.LayoutTestData;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Ship designer 1224, the layout rules on made-up parts: an engine may stand anywhere its exhaust cone is clear, cones may cross one
/// another, every part follows the parts list fore to aft by its centre, the style only suggests, and the supports of parts that
/// flank another or stand off the hull hold on to something.
/// </summary>
[TestFixture]
public class LayoutConesAndOrderTests
{
    static ResolvedLayoutStyle Style => ResolvedLayoutStyle.Defaults;
    static LayoutSettings Settings => Style.ApplyTo(LayoutSettings.Default);

    /// <summary>The slots of <paramref name="rows"/>, each row (design, volume, category, count) in list order; ids "design#copy".</summary>
    static List<LayoutSlotInput> Rows(params (string Design, double Volume, CoreCategory Category, int Count)[] rows)
        => rows.SelectMany((r, row) => Enumerable.Range(1, r.Count).Select(n => Slot(r.Design + "#" + n, r.Design, r.Volume, r.Category) with { ListOrder = row })).ToList();

    static ShipLayout Solve(List<LayoutSlotInput> slots) => new AutoLayoutSolver().Solve(slots, Hull, Style);

    static LayoutValidationResult Check(ShipLayout layout, List<LayoutSlotInput> slots) => new LayoutValidator().Validate(layout, slots, Style);

    static void AssertClean(ShipLayout layout, List<LayoutSlotInput> slots, string label = "")
    {
        Assert.That(Check(layout, slots).Errors.Select(e => $"{e.Code} {e.SlotId} {e.Message}"), Is.Empty, label);
        Assert.That(LayoutRules.OutOfListOrder(layout, slots), Is.Empty, label + ": centres fore to aft as listed");
    }

    static double X(ShipLayout layout, string id) => layout.Find(id)!.RectM.Centre.X;

    static readonly (string, double, CoreCategory, int) Bridge = ("bridge", 40, CoreCategory.Bridge, 1), Crew = ("crew", 80, CoreCategory.Crew, 1),
        Reactor = ("reactor", 120, CoreCategory.Reactor, 1), Fuel = ("fuel", 150, CoreCategory.Fuel, 1), Cargo = ("cargo", 100, CoreCategory.Cargo, 1),
        Engines = ("engine", 20, CoreCategory.Engines, 2);

    static Polygon2 Plume(LayoutSlotInput slot, SlotPlacement at)
        => LayoutRules.ArcPolygon(at.RectM, LayoutRules.EffectiveArc(slot, LayoutMountKind.Straddle, at.RectM, LayoutFace.Aft, Settings)!.Value);

    // ---- Engines and their cones ----

    [Test]
    public void EnginesListedAheadOfInsideParts_StandOutAsAMirroredPairOfPods_WithClearPlumes()
    {
        var slots = Rows(Bridge, Engines, Crew, Reactor, Fuel);
        var layout = Solve(slots);
        AssertClean(layout, slots);
        var port = layout.Find("engine#1")!;
        var starboard = layout.Find("engine#2")!;
        Assert.That(starboard.RectM, Is.EqualTo(port.RectM.MirroredY));
        Assert.That(X(layout, "engine#1"), Is.LessThanOrEqualTo(X(layout, "bridge#1") + 1e-6).And.GreaterThanOrEqualTo(X(layout, "crew#1") - 1e-6));
        foreach (var engine in new[] { port, starboard })
        {
            Assert.That(engine.Side, Is.EqualTo(SlotSide.Outside), "a pod beside the hull");
            Assert.That(engine.RotationDeg, Is.EqualTo(0), "it still fires aft");
            Assert.That(layout.ArmorOutlineM.IntersectionArea(Plume(slots[1], engine)), Is.LessThanOrEqualTo(Settings.AreaToleranceM2), "the hull lies outside its plume");
        }
    }

    [Test]
    public void ALoneEngine_AndThreeOfThem_KeepTheStern_WhereverTheyAreListed([Values(1, 3)] int count)
    {
        var slots = Rows(("engine", 20, CoreCategory.Engines, count), Bridge, Crew, Fuel);
        var layout = Solve(slots);
        Assert.That(Check(layout, slots).Errors, Is.Empty);
        Assert.That(slots.Take(count).Max(s => X(layout, s.SlotId)), Is.LessThan(X(layout, "fuel#1")), "an odd engine on a side would push the ship round");
    }

    [Test]
    public void WithNoListOrder_TheStylePutsTheFuelAft_AndTheEnginesAtTheStern()
    {
        var slots = Rows(Fuel, Engines, Crew, Bridge, Reactor).Select(s => s with { ListOrder = 0 }).ToList();
        var layout = Solve(slots);
        AssertClean(layout, slots);
        var foreToAft = layout.Slots.OrderByDescending(s => s.RectM.Centre.X).Select(s => s.ComponentDesignId).Distinct().ToList();
        Assert.That(foreToAft.TakeLast(2), Is.EqualTo(new[] { "fuel", "engine" }));
    }

    [Test]
    public void AFuelTankListedFirst_StandsAtTheBow()
    {
        var slots = Rows(Fuel, Bridge, Crew, Reactor, Engines);
        var layout = Solve(slots);
        AssertClean(layout, slots);
        Assert.That(X(layout, "fuel#1"), Is.GreaterThan(X(layout, "bridge#1")));
    }

    /// <summary><paramref name="layout"/> with a slot's centre moved.</summary>
    static ShipLayout Moved(ShipLayout layout, string id, double x, double y)
        => layout with { Slots = layout.Slots.Select(s => s.SlotId == id ? s with { RectM = s.RectM with { Centre = new Vec2(x, y) } } : s).ToList() };

    [Test]
    public void APlumeIsBlocked_ByAPartOrTheHull_AndTheDesignerShowsThatConeBlocked()
    {
        var slots = Rows(Bridge, Engines, Crew, Reactor, Fuel, ("dish", 2, CoreCategory.Antenna, 1));
        var layout = Solve(slots);
        AssertClean(layout, slots);
        var pod = layout.Find("engine#1")!.RectM;
        Assert.That(ShipLayoutShapes.Cones(layout, slots, Style, Check(layout, slots)).Where(c => c.SlotId.StartsWith("engine")).Select(c => c.Blocked), Is.EqualTo(new[] { false, false }));

        var byPart = Moved(layout, "dish#1", pod.MinX - 1.5, pod.Centre.Y);
        Assert.That(Check(byPart, slots).Has(LayoutIssueCode.BlockedClearArc, "engine#1"), Is.True, "a dish in the exhaust");
        Assert.That(Check(byPart, slots).Has(LayoutIssueCode.BlockedClearArc, "engine#2"), Is.False);
        var cones = ShipLayoutShapes.Cones(byPart, slots, Style, Check(byPart, slots)).ToDictionary(c => c.SlotId);
        Assert.That((cones["engine#1"].Blocked, cones["engine#2"].Blocked), Is.EqualTo((true, false)));

        double beside = layout.ArmorOutlineM.Bounds.MaxY + pod.Width / 2;
        Assert.That(beside, Is.LessThan(pod.Centre.Y), "the pod stands off the hull");
        var byHull = Moved(layout, "engine#1", pod.Centre.X, beside);
        Assert.That(Check(byHull, slots).Has(LayoutIssueCode.BlockedClearArc, "engine#1"), Is.True, "hard against the side, the hull aft of it is in the exhaust");
    }

    [Test]
    public void ConesMayCrossOneAnother()
    {
        // Two engines side by side at the stern: each plume spreads into the other's.
        var slots = Rows(Bridge, Crew, Fuel, Engines);
        var layout = Solve(slots);
        var a = Plume(slots[^1], layout.Find("engine#1")!);
        var b = Plume(slots[^1], layout.Find("engine#2")!);
        // A point just inside both far corners: midway between the engines, well aft.
        var between = new Vec2(Math.Max(a.Bounds.MinX, b.Bounds.MinX) + 0.1, 0);
        Assert.That(a.SignedDistanceInside(between), Is.GreaterThan(0));
        Assert.That(b.SignedDistanceInside(between), Is.GreaterThan(0));
        AssertClean(layout, slots);
    }

    [Test]
    public void AnEngineDroppedBesideTheHull_StaysThereAsANacelle_ClearOfItsPlume()
    {
        var slots = Rows(Bridge, Crew, Reactor, Fuel, Engines);
        var layout = Solve(slots);
        double amidships = layout.ArmorOutlineM.Bounds.Centre.X;
        var dropped = Moved(layout, "engine#1", amidships, layout.ArmorOutlineM.Bounds.MaxY + 1);
        var rect = LayoutSnap.SnapSlot(dropped, "engine#1", slots, Style, Hull.ArmorThicknessM)!.Value;
        Assert.That(rect.Centre.X, Is.EqualTo(amidships).Within(0.5), "not sent back to the stern");
        var beside = Moved(layout, "engine#1", rect.Centre.X, rect.Centre.Y);
        Assert.That(layout.ArmorOutlineM.IntersectionArea(Plume(slots[^1], beside.Find("engine#1")!)), Is.LessThanOrEqualTo(Settings.AreaToleranceM2));
    }

    // ---- The list's order ----

    [Test]
    public void EveryPart_InsideAndOutside_StandsInTheListsOrder()
    {
        var turrets = ("turret", 6.0, CoreCategory.Weapons, 2);
        foreach (var rows in new[]
                 {
                     new[] { Bridge, turrets, Crew, Reactor, Cargo, Fuel, Engines },
                     new[] { Bridge, Crew, Reactor, turrets, Cargo, Fuel, Engines },
                     new[] { Fuel, Reactor, Engines, Cargo, turrets, Crew, Bridge },
                     new[] { Cargo, Engines, Bridge, Fuel, Crew, turrets, Reactor },
                     new[] { Reactor, Crew, Bridge, Cargo, Fuel, turrets, Engines },
                 })
        {
            var slots = Rows(rows);
            AssertClean(Solve(slots), slots, string.Join(", ", rows.Select(r => r.Item1)));
        }
    }

    [Test]
    public void OutOfListOrder_GoesByCentres_NotEnds_AndLevelIsInOrder()
    {
        var slots = Rows(("gun", 100, CoreCategory.Weapons, 1), ("crew", 10, CoreCategory.Crew, 2));
        SlotPlacement At(string id, double x, double y, double length, double width)
            => new() { SlotId = id, ComponentDesignId = id[..id.IndexOf('#')], RectM = new RectM(x, y, length, width) };
        ShipLayout With(double crewX) => Solve(slots) with
        {
            Slots = new[] { At("gun#1", 0, 0, 12, 2), At("crew#1", crewX, 2, 3, 1.5), At("crew#2", crewX, -2, 3, 1.5) },
        };
        Assert.That(LayoutRules.OutOfListOrder(With(-2), slots), Is.Empty, "beside the gun, their centres aft of its own");
        Assert.That(LayoutRules.OutOfListOrder(With(0), slots), Is.Empty, "level");
        Assert.That(LayoutRules.OutOfListOrder(With(2), slots), Is.EquivalentTo(new[] { ("gun#1", "crew#1"), ("gun#1", "crew#2") }));
    }

    // ---- Flanking parts, side by side ----

    /// <summary>A long gun through the nose with two crew quarters pinned either side of it, behind the armour, their centres aft of its own.</summary>
    static (ShipLayout Layout, List<LayoutSlotInput> Slots) FlankedGun()
    {
        var gun = Slot("gun#1", "gun", 48, CoreCategory.Weapons) with { ListOrder = 0, LengthM = 12, WidthM = 2, HeightM = 2, AllowedFaces = LayoutFace.Fore };
        var crew = Slot("crew#1", "crew", 13.5, CoreCategory.Crew) with { ListOrder = 1, LengthM = 3, WidthM = 1.5, HeightM = 3, Pinned = true };
        var slots = new List<LayoutSlotInput> { gun };
        slots.AddRange(new[] { 1, -1 }.Select((side, n) => crew with { SlotId = "crew#" + (n + 1), PinnedPlacement = new PinnedPlacement(new RectM(2, side * 2.2, 3, 1.5)) }));
        slots.AddRange(Rows(Bridge, Crew, Reactor, Fuel, Engines).Where(s => s.ComponentDesignId is not ("bridge" or "crew")).Select(s => s with { ListOrder = s.ListOrder + 2 }));
        var gunAt = new RectM(4, 0, 12, 2);
        slots[0] = gun with { Pinned = true, PinnedPlacement = new PinnedPlacement(gunAt) };
        return (Solve(slots), slots);
    }

    [Test]
    public void TwoCrewQuartersFlankingABigNoseGun_AreInOrder_InsideTheHull_AndHeldToTheGun()
    {
        var (layout, slots) = FlankedGun();
        AssertClean(layout, slots);
        foreach (var id in new[] { "crew#1", "crew#2" })
            Assert.That(layout.Find(id)!.Side, Is.EqualTo(SlotSide.Inside), "the armour is wrapped round it");
        Assert.That(layout.Find("gun#1")!.Side, Is.EqualTo(SlotSide.Straddle), "the gun looks out of the nose");

        var supports = ShipSupports.For(layout, _ => 10_000, 7850, 250e6, 200e9);
        foreach (var (id, side) in new[] { ("crew#1", 1), ("crew#2", -1) })
        {
            var strut = supports.Single(s => s.ForeSlotId == id);
            var crew = layout.Find(id)!.RectM;
            Assert.That(strut.Radial, Is.True, "held inboard, not by struts along the ship to nothing");
            Assert.That(strut.AftSlotId, Is.EqualTo("gun#1"));
            Assert.That(side * strut.PlanRect.Centre.Y, Is.InRange(1.0, 1.45), "in the gap between them");
            Assert.That(strut.PlanRect.MinX, Is.GreaterThanOrEqualTo(crew.MinX - 1e-9));
            Assert.That(strut.PlanRect.MaxX, Is.LessThanOrEqualTo(crew.MaxX + 1e-9));
        }
        AssertNoFloatingParts(layout, supports);
    }

    /// <summary>Every strut meets both its parts in the plan, and every part (not on the spine) is held to the rest through them.</summary>
    static void AssertNoFloatingParts(ShipLayout layout, List<SupportStrut> supports)
    {
        var parts = layout.Slots.Where(s => !s.OnSpine).ToDictionary(s => s.SlotId);
        var joined = parts.Keys.ToDictionary(id => id, _ => new HashSet<string>());
        foreach (var strut in supports)
        {
            Assert.That(new[] { strut.LengthM, strut.StrutAreaM2, strut.MassKg }, Has.All.GreaterThan(0).And.All.LessThan(1e9), strut.ForeSlotId);
            Assert.That(strut.PlanRect.DistanceTo(parts[strut.ForeSlotId].RectM), Is.LessThan(1e-6), strut.ForeSlotId + "'s strut starts at it");
            if (strut.AftSlotId == null)
                continue;
            Assert.That(strut.PlanRect.DistanceTo(parts[strut.AftSlotId].RectM), Is.LessThan(1e-6), strut.ForeSlotId + "'s strut ends on " + strut.AftSlotId);
            joined[strut.ForeSlotId].Add(strut.AftSlotId);
            joined[strut.AftSlotId].Add(strut.ForeSlotId);
        }
        var reached = new HashSet<string> { layout.Slots.First(s => s.Side == SlotSide.Inside).SlotId };
        for (int before = 0; before < reached.Count;)
        {
            before = reached.Count;
            reached.UnionWith(reached.SelectMany(id => joined[id]).ToList());
        }
        Assert.That(reached, Is.EquivalentTo(parts.Keys), "every part is held to the ship");
    }

    [Test]
    public void EnginePods_AreHeldToTheHullsParts_AbreastOfThem()
    {
        var slots = Rows(Bridge, Engines, Crew, Reactor, Fuel);
        var layout = Solve(slots);
        var supports = ShipSupports.For(layout, _ => 10_000, 7850, 250e6, 200e9);
        foreach (var id in new[] { "engine#1", "engine#2" })
        {
            var strut = supports.Single(s => s.ForeSlotId == id);
            Assert.That(strut.Radial, Is.True, "a pylon in from the pod");
            Assert.That(strut.AftSlotId, Is.Not.Null, "to a part inside the hull");
            Assert.That(layout.Find(strut.AftSlotId!)!.Side, Is.EqualTo(SlotSide.Inside));
        }
        AssertNoFloatingParts(layout, supports);
    }

    [TestCase(2, 1, 0)]
    [TestCase(3, 1, 1)]
    [TestCase(4, 2, 0)]
    [TestCase(5, 2, 1)]
    public void CopiesSideBySide_StandHalfEachSide_AnOddOneInTheMiddle_AndAreNoRadialRing(int count, int eachSide, int middle)
    {
        var slots = Rows(Bridge, ("bunk", 12, CoreCategory.Crew, count), Reactor, Fuel, Engines)
            .Select(s => s.ComponentDesignId == "bunk" ? s with { SideBySide = true } : s).ToList();
        var layout = Solve(slots);
        AssertClean(layout, slots);
        var bunks = layout.Slots.Where(s => s.ComponentDesignId == "bunk").ToList();
        Assert.That(bunks.Select(b => Math.Round(b.RectM.Centre.X, 6)).Distinct().Count(), Is.EqualTo(1), "at one station");
        Assert.That(bunks.Count(b => b.RectM.Centre.Y > 1e-3), Is.EqualTo(eachSide));
        Assert.That(bunks.Count(b => b.RectM.Centre.Y < -1e-3), Is.EqualTo(eachSide));
        Assert.That(bunks.Count(b => Math.Abs(b.RectM.Centre.Y) <= 1e-3), Is.EqualTo(middle));
        Assert.That(bunks.Sum(b => b.RectM.Centre.Y), Is.EqualTo(0).Within(1e-9));
        Assert.That(ShipSupports.RingsOf(layout.Slots), Is.Empty);
        AssertNoFloatingParts(layout, ShipSupports.For(layout, _ => 10_000, 7850, 250e6, 200e9));
    }
}
