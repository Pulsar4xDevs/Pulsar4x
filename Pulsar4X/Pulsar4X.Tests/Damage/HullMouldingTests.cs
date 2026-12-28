using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// Hull moulding 1219: the style's cross-section (Oval, Chamfered, Blocky), corner rounding and moulding; a steep side slope no
/// longer cuts a part out of the armour; and the early-tech Starship's hull runs from its fuel tank to its cargo hold with no ridge.
/// </summary>
[TestFixture]
[NonParallelizable]
public class HullMouldingTests
{
    FactionInfoDB _early = null!;
    ModDataStore _data = null!;

    [OneTimeSetUp]
    public void QuickstartEarlyTech()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        created!.Value.game.Settings.EnforceSingleThread = true;
        Assert.That(created.Value.faction.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        _early = info!;
        _data = created.Value.game.StartingGameData;
    }

    /// <summary>The stock Starship laid out with <paramref name="overrides"/> (none: its own style).</summary>
    ShipDesign Starship(LayoutStyle? overrides = null)
    {
        var design = _early.ShipDesigns.Values.Single(d => d.Name == "Starship").Clone(_early);
        // Early Tech tutorial 1219: the stock Starship starts with no hold or bay (the player designs them in). These tests are about
        // the cargo Starship, so fit the 1000 m3 hold it had and the stock 1 Light bay, where they were: forward of the fuel tank, the
        // bay next to it with the battery between them. The list order is the spine from bow to stern since the beads-on-a-string
        // layout (0cb2ef96a), so the three go just before the tank in the list.
        int battery = design.Components.FindIndex(c => c.design.UniqueID == "default-design-battery-2t");
        var batteryRow = design.Components[battery];
        design.Components.RemoveAt(battery);
        int at = design.Components.FindIndex(c => c.design.UniqueID == "default-design-fuel-tank-1000");
        design.Components.Insert(at, (_early.ComponentDesigns["default-design-cargo-hold-1t"], 1));
        design.Components.Insert(at + 1, (_early.ComponentDesigns["default-design-shuttlebay-light-1"], 1));
        design.Components.Insert(at + 2, batteryRow);
        design.LayoutStyleOverrides = overrides;
        design.Recalculate(_early);
        design.Relayout(_data);
        return design;
    }

    static SlotPlacement Slot(ShipDesign design, string part) => design.Layout!.Slots.Single(s => s.SlotId.Contains(part));

    [Test]
    public void ASteepSideSlope_KeepsEveryInternalPartInsideTheArmour_WithNoPokeThrough_InEverySection()
    {
        var shapes = new (HullSectionShape Section, double Corner)[]
        {
            (HullSectionShape.Oval, 0.3), (HullSectionShape.Chamfered, 0.3), (HullSectionShape.Blocky, 0.3),
            (HullSectionShape.Chamfered, 0), (HullSectionShape.Chamfered, 1), (HullSectionShape.Blocky, 0),
        };
        foreach (double slope in new double[] { ResolvedLayoutStyle.MinSideSlopeDeg, 45, 70, ResolvedLayoutStyle.MaxSideSlopeDeg })
            foreach (var (section, corner) in shapes)
                foreach (double moulding in new[] { 0.0, 1.0 })
                {
                    string label = $"slope {slope}, {section} {corner}, moulding {moulding}";
                    var design = Starship(new LayoutStyle
                    {
                        Id = "starship", Scope = LayoutStyleScope.Design, SideSlopeDeg = slope, CrossSection = section, CornerRounding = corner, HullMoulding = moulding,
                    });
                    var inputs = ShipDesignLayout.SlotInputs(design, _data).ToDictionary(i => i.SlotId);
                    foreach (var slot in design.Layout!.Slots.Where(s => LayoutRules.ClassifyKind(inputs[s.SlotId]) == LayoutMountKind.Internal))
                        Assert.That(slot.Side, Is.EqualTo(SlotSide.Inside), $"{label}: {slot.SlotId} inside the plan's armour");
                    Assert.That(design.ValidateLayout(_data).Has(LayoutIssueCode.InternalOutsideHull), Is.False, label);

                    var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
                    Assert.That(scene.Hull!.Section, Is.EqualTo(section), label);
                    var inside = design.Layout.Slots.Where(s => s.Side == SlotSide.Inside).Select(s => s.SlotId).ToHashSet();
                    Assert.That(HullPokeThrough.Measure(scene, inside).Select(p => $"{p.SlotId} {p.DepthM:0.00} m"), Is.Empty, label);
                }
    }

    [Test]
    public void AtA45DegreeEndCut_ASteepSlope_DoesNotCutThePartBesideAnEngineRow()
    {
        // A tank with an engine row aft of it (the Starship's ends): at 80 degrees the edge has fallen far by the engine row's
        // aft end, and the 45-degree stern cut from there used to run through the tank.
        var tank = new HullPart(new RectM(0, 0, 15, 10), LayoutMountKind.Internal, LayoutFace.None);
        var engine = new HullPart(new RectM(-10, 0, 5, 2.4), LayoutMountKind.Straddle, LayoutFace.Aft);
        foreach (double slope in new double[] { 10, 45, 80 })
        {
            var outline = HullContour.Outline(new[] { tank, engine }, 0.5, 0.01, 0.5, 0, new HullEnds(HullEndShape.Cut45, 0.5, HullEndShape.Cut45, 0.5, slope));
            Assert.That(outline.IntersectionArea(tank.Rect), Is.EqualTo(tank.Rect.Area).Within(1e-6), $"slope {slope}: the tank inside the armour");
        }
    }

    [Test]
    public void AMouldedWrap_BridgesTheShortGapBetweenTwoParts_ATightOneHugsIt()
    {
        // A tall tank and a lower bay with a small battery between them: a tight wrap dips into the gap, a moulded one does not.
        var parts = new[]
        {
            new HullPart(new RectM(-9, 0, 10, 10), LayoutMountKind.Internal, LayoutFace.None),
            new HullPart(new RectM(-2.5, 0, 2, 1), LayoutMountKind.Internal, LayoutFace.None),
            new HullPart(new RectM(4, 0, 10, 9.6), LayoutMountKind.Internal, LayoutFace.None),
        };
        const double gap = 0.5, armour = 0.01;
        double bayEdge = 4.8 + gap + armour;
        double PortAt(Polygon2 outline, double x) => outline.SignedDistanceInside(new Vec2(x, bayEdge - 0.05)) > 0 ? 1 : 0;
        var ends = new HullEnds(HullEndShape.Cut45, 0.5, HullEndShape.Cut45, 0.5, 45);
        var tight = HullContour.Outline(parts, gap, armour, 0.5, 0, ends);
        var moulded = HullContour.Outline(parts, gap, armour, 0.5, 0, ends with { Relax = 1 - ResolvedLayoutStyle.Defaults.HullMoulding });
        Assert.That(PortAt(tight, -2.15), Is.EqualTo(0), "the tight wrap dips into the gap");
        Assert.That(PortAt(moulded, -2.15), Is.EqualTo(1), "the moulded wrap stands at the bay's height over it");
        Assert.That(moulded.Area, Is.GreaterThan(tight.Area));
        foreach (var part in parts)
            Assert.That(moulded.IntersectionArea(part.Rect), Is.EqualTo(part.Rect.Area).Within(1e-9));
        Assert.That(HullContour.Outline(parts, gap, armour, 0.5, 0, ends with { Relax = 0.01 }), Is.EqualTo(tight), "a gap longer than the bridge is hugged");
    }

    [Test]
    public void TheEarlyStarship_HasNoRidge_BetweenItsFuelTankAndCargoHold()
    {
        var design = Starship();
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        var tank = Slot(design, "fuel-tank");
        var bay = Slot(design, "shuttlebay");
        var hold = Slot(design, "cargo-hold");
        Assert.That(tank.RectM.MaxX, Is.LessThan(bay.RectM.MinX).And.LessThan(hold.RectM.MinX), "the tank aft of the bay and the hold");
        double slope = design.Layout!.Ends.SideSlope;
        var between = scene.Hull!.Stations.Where(st => st.XM >= tank.RectM.MaxX - 1e-6 && st.XM <= hold.RectM.MinX + 1e-6).ToList();
        Assert.That(between.Count, Is.GreaterThan(3));
        double bayLevel = scene.Hull.Stations.Where(st => st.XM > bay.RectM.MinX && st.XM < bay.RectM.MaxX).Min(st => st.HalfWidthM);

        foreach (var (name, of) in new (string, Func<HullStation, double>)[] { ("half-width", st => st.HalfWidthM), ("half-height", st => st.HalfHeightM) })
        {
            var values = between.Select(of).ToList();
            // A valley: down from the tank, then up to the hold; nowhere a crest between them.
            int bottom = values.IndexOf(values.Min());
            for (int i = 1; i < values.Count; i++)
                Assert.That(i <= bottom ? values[i] <= values[i - 1] + 1e-6 : values[i] >= values[i - 1] - 1e-6, Is.True,
                    $"{name} at x {between[i].XM:0.00}: {values[i - 1]:0.000} -> {values[i]:0.000}, no crest between the tank and the hold");
            // No notch below the bay between it and the tank (the battery between them is bridged).
            Assert.That(values.Min(), Is.GreaterThanOrEqualTo(Math.Min(bayLevel, values[^1]) - 1e-6), $"{name}: no notch below the bay");
        }
        // From the tank down to the bay the 3D hull falls no faster than the side slope, as the plan's armour does: the tank's
        // widening (a round tank in the oval) falls off with it, not in a step half a metre on.
        var fall = between.Where(st => st.XM <= bay.RectM.MinX + 1e-6).ToList();
        for (int i = 1; i < fall.Count; i++)
        {
            double dx = fall[i].XM - fall[i - 1].XM;
            Assert.That(Math.Abs(fall[i].HalfWidthM - fall[i - 1].HalfWidthM), Is.LessThanOrEqualTo(slope * dx + 1e-6), $"half-width step at x {fall[i].XM:0.00}");
            Assert.That(Math.Abs(fall[i].HalfHeightM - fall[i - 1].HalfHeightM), Is.LessThanOrEqualTo(slope * dx + 1e-6), $"half-height step at x {fall[i].XM:0.00}");
        }
    }

    [Test]
    public void ABlockyHull_HoldsTheCargoHoldsBox_WithoutBallooningWide()
    {
        double Widest(HullSectionShape section, double corner)
        {
            var design = Starship(new LayoutStyle { Id = "starship", Scope = LayoutStyleScope.Design, CrossSection = section, CornerRounding = corner });
            var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
            var hold = Slot(design, "cargo-hold");
            double plan = BayDoorSpans.SideY(design.Layout!.ArmorOutlineM, hold.RectM.Centre.X, 1)!.Value;
            return scene.Hull!.Stations.Where(st => st.XM >= hold.RectM.MinX && st.XM <= hold.RectM.MaxX).Max(st => st.HalfWidthM) / plan;
        }
        double oval = Widest(HullSectionShape.Oval, 0.3);
        Assert.That(oval, Is.GreaterThan(1.12), "an oval balloons round the hold's box");
        Assert.That(Widest(HullSectionShape.Blocky, 0.3), Is.LessThan(1.05), "a blocky hull holds it within a few percent of the plan's width (BoxWidths keeps 2% in hand)");
        Assert.That(Widest(HullSectionShape.Chamfered, 0.3), Is.LessThan(1.05), "so does a chamfered one");
    }

    [Test]
    public void TheSections_DrawAndMeasureTheSameShape()
    {
        var oval = new HullBody3D(10, 4, 4, new[] { new HullStation(-5, 2, 2), new HullStation(5, 2, 2) });
        var round = oval with { Section = HullSectionShape.Blocky, SectionCorner = 1 };
        var box = oval with { Section = HullSectionShape.Chamfered, SectionCorner = 0 };
        var lozenge = oval with { Section = HullSectionShape.Chamfered, SectionCorner = 1 };
        for (int k = 0; k < DesignModel3D.Segments; k++)
        {
            double a = 2 * Math.PI * k / DesignModel3D.Segments;
            var (u, v) = HullSection.Unit(round, a);
            Assert.That(u, Is.EqualTo(Math.Cos(a)).Within(1e-12), "Blocky with the whole corner rounded is the oval");
            Assert.That(v, Is.EqualTo(Math.Sin(a)).Within(1e-12));
            foreach (var hull in new[] { oval, round, box, lozenge })
            {
                // Each drawn corner lies on the skin the check measures, and its angle is found again.
                var p = HullSection.Unit(hull, a);
                Assert.That(HullSection.Gauge(hull, p.U, p.V), Is.EqualTo(1).Within(1e-9), $"{hull.Section} {hull.SectionCorner} at {a:0.00}");
                var q = HullSection.Unit(hull, HullSection.AngleOf(hull, 0.5 * p.U, 0.5 * p.V));
                double turn = Math.IEEERemainder(Math.Atan2(q.V, q.U) - Math.Atan2(p.V, p.U), 2 * Math.PI);
                Assert.That(turn, Is.EqualTo(0).Within(1e-6), $"{hull.Section} {hull.SectionCorner}: AngleOf at {a:0.00}");
            }
        }
        // A crisp box holds its corner; the oval and the lozenge do not.
        var corner = new Vec3d(0, 1.95, 1.95);
        Assert.That(HullPokeThrough.Outside(box, corner), Is.EqualTo(0));
        Assert.That(HullPokeThrough.Outside(oval, corner), Is.GreaterThan(0));
        Assert.That(HullPokeThrough.Outside(lozenge, corner), Is.GreaterThan(HullPokeThrough.Outside(oval, corner)));

        // The wrap grows each shape round a box as wide as the hull: hardly at all in a box, much in an oval.
        var block = new ZoneSolid3D(SolidForm.Column, new Vec3d(0, 0, 0), new Vec3d(1, 0, 0), 4, 3.6, 3.6, 51.84);
        foreach (var hull in new[] { oval, round, box, lozenge })
        {
            var wrapped = ShipSceneBuilder.Wrap(hull, new[] { block }, 0.1);
            foreach (var p in HullPokeThrough.Points(block))
                Assert.That(HullPokeThrough.Outside(wrapped, new Vec3d(p.X, p.Y + Math.Sign(p.Y) * 0.1, p.Z + Math.Sign(p.Z) * 0.1)), Is.EqualTo(0),
                    $"{hull.Section} {hull.SectionCorner}: the block's corner with the margin is inside");
            double grown = wrapped.Stations.Max(st => st.HalfWidthM);
            if (ReferenceEquals(hull, box))
                Assert.That(grown, Is.EqualTo(2).Within(0.01), "a box section needs no growing");
            else
                Assert.That(grown, Is.GreaterThan(2.1), $"{hull.Section} {hull.SectionCorner} grows round the box's corners");
        }
    }
}
