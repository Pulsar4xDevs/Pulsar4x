using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Ships.Layout;
using static Pulsar4X.Tests.Layout.LayoutTestData;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// The rule-based plan-view solver: spine order, engines aft with a clear plume, mirrored externals, straddlers across the
/// armor line, pinned slots across re-layouts, volume-preserving footprints and deterministic output.
/// </summary>
[TestFixture]
public class AutoLayoutSolverTests
{
    private static ShipLayout Solve(List<LayoutSlotInput> slots, ResolvedLayoutStyle? style = null, ShipLayout? previous = null,
        LayoutSettings? settings = null)
        => new AutoLayoutSolver(settings).Solve(slots, Hull, style ?? Balanced, previous);

    private static LayoutValidationResult Validate(ShipLayout layout, List<LayoutSlotInput> slots, ResolvedLayoutStyle? style = null)
        => new LayoutValidator().Validate(layout, slots, style ?? Balanced);

    private static string Describe(LayoutValidationResult result)
        => string.Join("; ", result.Errors.Concat(result.Warnings).Select(i => $"{i.Code} {i.SlotId}: {i.Message}"));

    [Test]
    public void SliceDepth_IsPiTimesDiameterOverFour()
    {
        Assert.That(LayoutRules.SliceDepthM(2.0), Is.EqualTo(Math.PI / 2).Within(1e-12));
        var layout = Solve(Warship());
        Assert.That(layout.SliceDepthM, Is.EqualTo(Math.PI * Hull.DiameterM / 4).Within(1e-12));
    }

    /// <summary>
    /// Job component-shapes: a part keeps its own size. Without one given, a slot is the default box of its volume (its aspect
    /// long, as tall as wide), so its footprint times its height is its volume whatever the hull; with one given, exactly that.
    /// </summary>
    [TestCase(1.0)]
    [TestCase(2.25)]
    public void Footprints_AreEachPartsOwnSize_FootprintTimesHeightIsItsVolume(double scale)
    {
        var slots = Warship();
        slots[0] = slots[0] with { LengthM = 6, WidthM = 3, HeightM = 2.5 };
        var layout = Solve(slots, settings: new LayoutSettings { SliceAreaScale = scale });
        Assert.That(layout.SliceAreaScale, Is.EqualTo(scale));
        foreach (var slot in slots.Skip(1))
        {
            var placed = layout.Find(slot.SlotId)!;
            Assert.That(placed.RectM.Area * placed.HeightM, Is.EqualTo(slot.VolumeM3).Within(1e-9 * slot.VolumeM3), slot.SlotId);
            double width = Math.Min(placed.RectM.Length, placed.RectM.Width);
            Assert.That(placed.HeightM, Is.EqualTo(placed.RotationDeg % 180 == 0 ? placed.RectM.Width : placed.RectM.Length).Within(1e-9),
                slot.SlotId + ": as tall as wide");
            Assert.That(width, Is.GreaterThan(0));
        }
        var own = layout.Find("s1")!;
        Assert.That(new[] { own.RectM.Length, own.RectM.Width }.OrderBy(x => x), Is.EqualTo(new[] { 3.0, 6.0 }).Within(1e-9));
        Assert.That(own.HeightM, Is.EqualTo(2.5));
    }

    [Test]
    public void FootprintShape_FollowsAspectHintAndPreferredLength()
    {
        var slots = new List<LayoutSlotInput>
        {
            Slot("a", "tank", 40, CoreCategory.Fuel) with { AspectHint = 4 },
            Slot("b", "hold", 40, CoreCategory.Cargo) with { PreferredLengthM = 5 },
        };
        var layout = Solve(slots);
        var a = layout.Find("a")!;
        var b = layout.Find("b")!;
        Assert.That(a.RotationDeg, Is.EqualTo(0));
        Assert.That(a.RectM.Length / a.RectM.Width, Is.EqualTo(4).Within(1e-9));
        Assert.That(b.RectM.Length, Is.EqualTo(5).Within(1e-12));
        Assert.That(b.RectM.Width, Is.EqualTo(Math.Sqrt(40.0 / 5)).Within(1e-12), "a square section holding its volume");
        Assert.That(b.HeightM, Is.EqualTo(Math.Sqrt(40.0 / 5)).Within(1e-12));
    }

    [Test]
    public void Spine_FollowsCoreOrderForeToAft()
    {
        foreach (var style in new[] { Balanced, LayoutStyle.Resolve(LayoutStylePresets.SlimFreighter) })
        {
            var slots = Warship();
            var layout = Solve(slots, style);
            AssertSpineOrder(layout, slots, style);
        }

        // A custom order that reverses the usual one, with Engines listed first: engines still go aft.
        var reversed = LayoutStyle.Resolve(LayoutStylePresets.BalancedWarship, new LayoutStyle
        {
            Id = "reversed",
            CoreOrderForeToAft = new[]
            {
                CoreCategory.Engines, CoreCategory.Cargo, CoreCategory.Fuel, CoreCategory.Reactor,
                CoreCategory.Crew, CoreCategory.Bridge, CoreCategory.Sensors,
            },
        });
        var slots2 = Warship();
        slots2.Add(Slot("s30", "engine-core", 30, CoreCategory.Engines, LayoutMountKind.Internal));
        var layout2 = Solve(slots2, reversed);
        AssertSpineOrder(layout2, slots2, reversed);
        var engineCore = layout2.Find("s30")!.RectM;
        foreach (var other in slots2.Where(s => s.SlotId != "s30" && LayoutRules.ClassifyKind(s) == LayoutMountKind.Internal))
            Assert.That(engineCore.MaxX, Is.LessThan(layout2.Find(other.SlotId)!.RectM.MinX), "internal engine core aft of " + other.SlotId);
    }

    private static void AssertSpineOrder(ShipLayout layout, List<LayoutSlotInput> slots, ResolvedLayoutStyle style)
    {
        var order = style.CoreOrderForeToAft.Where(c => c != CoreCategory.Engines).Append(CoreCategory.Engines).ToList();
        var internals = slots.Where(s => LayoutRules.ClassifyKind(s) == LayoutMountKind.Internal).ToList();
        for (int i = 0; i < order.Count; i++)
        {
            for (int j = i + 1; j < order.Count; j++)
            {
                var fore = internals.Where(s => s.Category == order[i]).Select(s => layout.Find(s.SlotId)!).ToList();
                var aft = internals.Where(s => s.Category == order[j]).Select(s => layout.Find(s.SlotId)!).ToList();
                if (fore.Count == 0 || aft.Count == 0)
                    continue;
                // Job component-shapes: lone parts of neighbouring sections may share a column of decks at one station; otherwise
                // a section lies wholly fore of the next, the bulkhead gap between.
                foreach (var f in fore)
                    foreach (var a in aft)
                    {
                        if (Math.Abs(f.RectM.Centre.X - a.RectM.Centre.X) <= 1e-9 && Math.Abs(f.RectM.Centre.Y - a.RectM.Centre.Y) <= 1e-9)
                        {
                            Assert.That(f.SharesHeightWith(a), Is.False, $"{style.Id}: {f.SlotId} and {a.SlotId} share a column on different decks");
                            continue;
                        }
                        Assert.That(f.RectM.MinX, Is.GreaterThanOrEqualTo(a.RectM.MaxX + style.BulkheadGapM - 1e-9),
                            $"{style.Id}: {order[i]} must be fore of {order[j]}");
                    }
            }
        }
    }

    [Test]
    public void ProtectFirst_SitsOnTheCentreline()
    {
        var style = LayoutStyle.Resolve(LayoutStylePresets.BalancedWarship, new LayoutStyle { Id = "crew-first", ProtectFirst = new[] { "s4" } });
        var slots = Warship();
        // Room for the crew section in one row: the more protected crew module still takes the centreline, and as the two are
        // not equally protected they do not pair up; the other takes the centreline of the next row aft, so the rows stay symmetric.
        var layout = new AutoLayoutSolver().Solve(slots, Hull with { DiameterM = 12 }, style with { TargetAspect = 0.5 });
        var s3 = layout.Find("s3")!.RectM;
        var s4 = layout.Find("s4")!.RectM;
        Assert.That(s4.Centre.Y, Is.EqualTo(0).Within(1e-12));
        Assert.That(s3.Centre.Y, Is.EqualTo(0).Within(1e-12));
        // Job component-shapes: the two lone crew modules share a column of decks (or the less protected one is aft of it).
        Assert.That(s3.Centre.X, Is.LessThanOrEqualTo(s4.Centre.X + 1e-9), "the less protected one is not fore of it");
    }

    [Test]
    public void InternalRows_AreSymmetric_PairsMirroredAndTheOddOneCentred()
    {
        // Three small reactors, three tiny fire controls and one battery (job component-shapes: copies stand in decks, one above
        // another, before they pair up port and starboard). The two crew modules are too wide to sit side by side in this hull.
        var slots = Warship();
        for (int i = 0; i < 3; i++)
            slots.Add(Slot("aux" + i, "aux-reactor", 5, CoreCategory.Reactor));
        for (int i = 0; i < 3; i++)
            slots.Add(Slot("fc" + i, "fire-control", 0.5, CoreCategory.Other));
        slots.Add(Slot("bat", "battery", 0.7, CoreCategory.Other));
        var layout = Solve(slots);
        var internals = layout.Slots.Where(s => LayoutRules.ClassifyKind(slots.Single(i => i.SlotId == s.SlotId)) == LayoutMountKind.Internal).ToList();
        foreach (var slot in internals)
        {
            var c = slot.RectM.Centre;
            if (Math.Abs(c.Y) <= 1e-9)
                continue;
            Assert.That(internals.Any(o => o != slot && o.ComponentDesignId == slot.ComponentDesignId
                                           && Math.Abs(o.RectM.Centre.X - c.X) <= 1e-9 && Math.Abs(o.RectM.Centre.Y + c.Y) <= 1e-9),
                Is.True, $"{slot.SlotId} at {c} has a mirrored twin");
        }
        foreach (var row in internals.GroupBy(s => Math.Round(s.RectM.Centre.X, 6)))
        {
            var centred = row.Where(s => Math.Abs(s.RectM.Centre.Y) <= 1e-9).ToList();
            foreach (var a in centred)
                Assert.That(centred.Count(b => b != a && b.SharesHeightWith(a)), Is.Zero, $"centred slots in the row at x = {row.Key} stand on separate decks");
        }
        var aux = internals.Where(s => s.ComponentDesignId == "aux-reactor").ToList();
        Assert.That(aux.Select(s => Math.Round(s.RectM.Centre.X, 6)).Distinct().Count(), Is.EqualTo(1), "all three at one station");
        Assert.That(aux.Select(s => s.ZM).Distinct().Count(), Is.EqualTo(3), "one above another");
        Assert.That(Validate(layout, slots).Errors, Is.Empty, Describe(Validate(layout, slots)));
    }

    [Test]
    public void Engines_AreAftMost_AndThePlumeIsClear()
    {
        var slots = Warship();
        var layout = Solve(slots);
        var engines = new[] { layout.Find("s8")!, layout.Find("s9")! };
        var others = layout.Slots.Where(s => s.SlotId != "s8" && s.SlotId != "s9").ToList();
        foreach (var engine in engines)
        {
            Assert.That(engine.RectM.MinX, Is.LessThan(others.Min(o => o.RectM.MinX)), engine.SlotId + " aft-most");
            Assert.That(engine.Side, Is.EqualTo(SlotSide.Straddle));
            Assert.That(LayoutRules.FaceOf(engine.RectM, layout.ArmorOutlineM), Is.EqualTo(LayoutFace.Aft));
        }
        var result = Validate(layout, slots);
        Assert.That(result.Has(LayoutIssueCode.BlockedClearArc), Is.False, Describe(result));
        Assert.That(result.Has(LayoutIssueCode.BuriedEngine), Is.False, Describe(result));
    }

    [Test]
    public void Engines_PlumeBlockedBySlotBehindIt_IsReported()
    {
        var slots = Warship();
        slots.Add(Slot("s40", "radiator", 2.0, CoreCategory.Radiator) with { AllowedFaces = LayoutFace.All });
        var layout = Solve(slots);
        Assert.That(Validate(layout, slots).Has(LayoutIssueCode.BlockedClearArc), Is.False);

        // Move the radiator into the plume of s8, two metres behind its nozzle.
        var engine = layout.Find("s8")!.RectM;
        var radiator = layout.Find("s40")!;
        var moved = radiator with { RectM = radiator.RectM with { Centre = new Vec2(engine.MinX - 2.0, engine.Centre.Y) } };
        var blocked = layout with { Slots = layout.Slots.Select(s => s.SlotId == "s40" ? moved : s).ToList() };
        var result = Validate(blocked, slots);
        Assert.That(result.Has(LayoutIssueCode.BlockedClearArc, "s8"), Is.True, Describe(result));
        Assert.That(result.Has(LayoutIssueCode.BlockedClearArc, "s9"), Is.False, Describe(result));
    }

    [Test]
    public void Turrets_FlowAroundAPinnedSlotInTheirSpot_AndStayMirrored()
    {
        var slots = Warship();
        var first = Solve(slots);
        var turret = first.Find("s12")!.RectM;
        // A pinned radiator just outboard of where the port turret went: it would sit in the turret's field of fire.
        var pinnedRect = new RectM(turret.Centre.X, turret.MaxY + 1.0, 1.0, 1.0);
        slots.Add(Slot("s40", "radiator", 1.0 * first.SliceDepthM, CoreCategory.Radiator) with
        {
            Pinned = true,
            PinnedPlacement = new PinnedPlacement(pinnedRect),
        });
        var layout = Solve(slots, previous: first);
        Assert.That(layout.Find("s40")!.RectM, Is.EqualTo(pinnedRect));
        // The turrets sit amidships (item 11); the port one moves fore or aft clear of the pinned slot's shadow.
        var moved = layout.Find("s12")!.RectM;
        Assert.That(moved.MaxX < pinnedRect.MinX || moved.MinX > pinnedRect.MaxX, Is.True, "port turret moved clear of the pinned slot's shadow");
        Assert.That(layout.Find("s13")!.RectM, Is.EqualTo(layout.Find("s12")!.RectM.MirroredY));
        var result = Validate(layout, slots);
        Assert.That(result.Errors, Is.Empty, Describe(result));
    }

    [Test]
    public void Symmetric_PortAndStarboardExternals_MirrorExactly()
    {
        var layout = Solve(SideMounted(Warship()));
        foreach (var (port, starboard) in new[] { ("s10", "s11"), ("s12", "s13") })
        {
            var p = layout.Find(port)!.RectM;
            var s = layout.Find(starboard)!.RectM;
            Assert.That(p.Centre.Y, Is.GreaterThan(0), port + " on port");
            Assert.That(s, Is.EqualTo(p.MirroredY), $"{starboard} mirrors {port}");
            // The turrets on the straight sides; the solar wings (with the turrets amidships, item 11) may sit beside the nose's curve.
            if (port == "s12")
            {
                Assert.That(LayoutRules.FaceOf(p, layout.ArmorOutlineM), Is.EqualTo(LayoutFace.Port));
                Assert.That(LayoutRules.FaceOf(s, layout.ArmorOutlineM), Is.EqualTo(LayoutFace.Starboard));
            }
        }
        Assert.That(layout.Find("s10")!.Side, Is.EqualTo(SlotSide.Outside));
        // Solar stands off the spaced-armor skin.
        Assert.That(layout.SpacedArmorOutlineM, Is.Not.Null);
        Assert.That(layout.SpacedArmorOutlineM!.IntersectionArea(layout.Find("s10")!.RectM), Is.LessThanOrEqualTo(1e-6));
    }

    [Test]
    public void Symmetric_ThreeSideMountedSolar_StandInARingInThirds()
    {
        // Job mount-roll-thirds-1220: three side-mounted panels of one design no longer put the odd one on the fore face; they
        // stand in a ring round the hull, 120° apart, starting out to port.
        var slots = Warship();
        slots.Add(Slot("s16", "solar", 10, CoreCategory.Solar) with { AspectHint = 4, AllowedFaces = LayoutFace.Both | LayoutFace.Fore });
        var style = Balanced with { SolarFace = LayoutFace.Both | LayoutFace.Fore };
        slots = SideMounted(slots);
        var layout = Solve(slots, style);
        var ring = new[] { "s10", "s11", "s16" }.Select(id => layout.Find(id)!).ToList();
        Assert.That(ring.All(p => p.OnSpine && p.SideRing), Is.True, "all three in the side ring");
        Assert.That(ring.Select(p => p.AroundDeg).OrderBy(a => a), Is.EqualTo(new[] { 0.0, 120.0, 240.0 }).Within(1e-9));
        Assert.That(ring.Select(p => p.RectM.Centre.X).Distinct().Count(), Is.EqualTo(1), "at one spot along the ship");
        var result = Validate(layout, slots, style);
        Assert.That(result.IsValid, Is.True, Describe(result));
        Assert.That(result.Has(LayoutIssueCode.SymmetryViolation), Is.False, Describe(result));
    }

    [Test]
    public void Straddlers_CrossTheArmorOutline()
    {
        var layout = Solve(Warship());
        foreach (var id in new[] { "s8", "s9", "s12", "s13" })
        {
            var rect = layout.Find(id)!.RectM;
            double inside = layout.ArmorOutlineM.IntersectionArea(rect);
            Assert.That(layout.Find(id)!.Side, Is.EqualTo(SlotSide.Straddle), id);
            Assert.That(inside, Is.GreaterThan(0.1 * rect.Area), id + " partly inside");
            Assert.That(inside, Is.LessThan(0.9 * rect.Area), id + " partly outside");
        }
    }

    [Test]
    public void ArmorOutline_IsASimpleContourAndClearsInternalsByTheBulkheadGap()
    {
        var slots = Warship();
        var layout = Solve(slots);
        var outline = layout.ArmorOutlineM;
        Assert.That(HullContourTests.IsSimple(outline), Is.True);
        Assert.That(outline.IsConvex(), Is.False, "the contour steps in where the sections narrow");
        Assert.That(outline.Vertices.Count, Is.GreaterThanOrEqualTo(4));
        foreach (var slot in slots.Where(s => LayoutRules.ClassifyKind(s) == LayoutMountKind.Internal))
        {
            var rect = layout.Find(slot.SlotId)!.RectM;
            Assert.That(layout.Find(slot.SlotId)!.Side, Is.EqualTo(SlotSide.Inside), slot.SlotId);
            double clearance = rect.Corners().Min(outline.SignedDistanceInside);
            Assert.That(clearance, Is.GreaterThanOrEqualTo(Balanced.BulkheadGapM - 1e-9), slot.SlotId + " clearance");
        }
    }

    [Test]
    public void Warship_InEachPreset_HasNoHardErrors_AndBalancedHasNoWarnings()
    {
        foreach (var preset in LayoutStylePresets.All)
        {
            var style = LayoutStyle.Resolve(preset);
            var slots = Warship();
            var layout = Solve(slots, style);
            Assert.That(layout.StyleId, Is.EqualTo(preset.Id));
            Assert.That(layout.LayoutVersion, Is.EqualTo(1));
            var result = Validate(layout, slots, style);
            Assert.That(result.Errors, Is.Empty, preset.Id + ": " + Describe(result));
            if (preset == LayoutStylePresets.BalancedWarship)
                Assert.That(result.Warnings, Is.Empty, Describe(result));
            Assert.That(layout.SpacedArmorOutlineM != null, Is.EqualTo(style.SpacedArmor), preset.Id + " skin");
        }
    }

    [Test]
    public void Pinned_SlotIsKeptAcrossReLayout_AndOthersFlowAround()
    {
        var first = Solve(Warship());
        var reactor = first.Find("s5")!;

        var slots = Warship().Select(s => s.SlotId == "s5" ? s with { Pinned = true } : s).ToList();
        slots.Add(Slot("s20", "cargo", 60, CoreCategory.Cargo));
        slots.Add(Slot("s21", "crew", 80, CoreCategory.Crew));
        var second = Solve(slots, previous: first);
        Assert.That(second.LayoutVersion, Is.EqualTo(2));
        Assert.That(second.Find("s5")!.RectM, Is.EqualTo(reactor.RectM));
        Assert.That(second.Find("s5")!.RotationDeg, Is.EqualTo(reactor.RotationDeg));
        Assert.That(second.Find("s5")!.Pinned, Is.True);
        var result = Validate(second, slots);
        Assert.That(result.Errors, Is.Empty, Describe(result));

        var third = Solve(slots, previous: second);
        Assert.That(third.LayoutVersion, Is.EqualTo(3));
        Assert.That(third.Find("s5")!.RectM, Is.EqualTo(reactor.RectM));
    }

    [Test]
    public void Pinned_WithExplicitPlacement_IsUsedOnTheFirstLayout()
    {
        var slots = Warship();
        var spot = new RectM(-1, 12, 1.0, 1.0);
        slots.Add(Slot("s50", "antenna-mast", 1.0 * 1.0 * Math.PI * Hull.DiameterM / 4, CoreCategory.Antenna) with
        {
            Pinned = true,
            PinnedPlacement = new PinnedPlacement(spot, 90),
        });
        var layout = Solve(slots);
        Assert.That(layout.Find("s50")!.RectM, Is.EqualTo(spot));
        Assert.That(layout.Find("s50")!.RotationDeg, Is.EqualTo(90));
        var result = Validate(layout, slots);
        Assert.That(result.Errors, Is.Empty, Describe(result));
    }

    [Test]
    public void Mount_IsPlacedAgainstItsTarget()
    {
        var layout = Solve(Warship());
        var dish = layout.Find("s14")!;
        var antenna = layout.Find("s15")!;
        Assert.That(antenna.MountedOnSlotId, Is.EqualTo("s14"));
        Assert.That(antenna.RectM.DistanceTo(dish.RectM), Is.LessThanOrEqualTo(1e-9));
        Assert.That(LayoutRules.FaceOf(dish.RectM, layout.ArmorOutlineM), Is.EqualTo(LayoutFace.Fore));
        Assert.That(antenna.RectM.MinX, Is.GreaterThanOrEqualTo(dish.RectM.MaxX - 1e-9));
    }

    [Test]
    public void SameInput_GivesIdenticalLayout_InAnyOrder()
    {
        var slots = Warship();
        var a = Solve(slots);
        var b = Solve(Warship());
        AssertIdentical(a, b);

        var reversed = Enumerable.Reverse(slots).ToList();
        AssertIdentical(a, Solve(reversed));

        var interleaved = slots.Where((_, i) => i % 2 == 1).Concat(slots.Where((_, i) => i % 2 == 0)).ToList();
        AssertIdentical(a, Solve(interleaved));
    }

    [Test]
    public void DuplicateSlotIds_AreRejected()
    {
        var slots = Warship();
        slots.Add(Slot("s1", "bridge", 10, CoreCategory.Bridge));
        Assert.Throws<ArgumentException>(() => Solve(slots));
    }
}
