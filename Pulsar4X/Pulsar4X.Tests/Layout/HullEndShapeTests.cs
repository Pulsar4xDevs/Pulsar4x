using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Ships.Layout;
using static Pulsar4X.Tests.Layout.LayoutTestData;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Rounded and blunt noses and sterns (<see cref="HullEnds"/>): the cap wraps the internals with the bulkhead gap, stays
/// symmetric, stops short of the fore straddlers it holds, and the solver only keeps a shaped end that adds no layout error
/// the plain cut ends do not have.
/// </summary>
[TestFixture]
public class HullEndShapeTests
{
    const double Gap = 0.5, Armor = 0.3, F = 0.5;

    static HullPart Internal(double cx, double cy, double length, double width)
        => new(new RectM(cx, cy, length, width), LayoutMountKind.Internal, LayoutFace.None);

    static HullEnds Nose(HullEndShape shape, double fineness = 0.5) => new(shape, fineness, HullEndShape.Cut45, 0.5);

    static Polygon2 Outline(HullEnds ends, params HullPart[] parts) => HullContour.Outline(parts, Gap, Armor, F, 0, ends);

    static HullPart[] Body() => new[] { Internal(-4, 0, 8, 6), Internal(4, 0, 8, 4) };

    [Test]
    public void CutEnds_AreTheOldOutline_WhateverTheFineness()
    {
        var parts = Body();
        var old = HullContour.Outline(parts, Gap, Armor, F);
        Assert.That(Outline(HullEnds.Cut, parts).Vertices, Is.EqualTo(old.Vertices));
        Assert.That(Outline(new HullEnds(HullEndShape.Cut45, 2, HullEndShape.Cut45, 2), parts).Vertices, Is.EqualTo(old.Vertices));
    }

    [TestCase(HullEndShape.Rounded)]
    [TestCase(HullEndShape.Blunt)]
    public void ShapedNose_WrapsTheInternals_IsSimple_AndMirrored(HullEndShape shape)
    {
        var parts = Body();
        var outline = Outline(Nose(shape), parts);
        var cut = HullContour.Outline(parts, Gap, Armor, F);

        Assert.That(HullContourTests.IsSimple(outline), Is.True);
        foreach (var part in parts)
        {
            Assert.That(outline.IntersectionArea(part.Rect), Is.EqualTo(part.Rect.Area).Within(1e-9));
            Assert.That(part.Rect.Corners().Min(outline.SignedDistanceInside), Is.GreaterThanOrEqualTo(Gap - 1e-9), "the bulkhead gap");
        }
        foreach (var v in outline.Vertices)
            Assert.That(outline.SignedDistanceInside(new Vec2(v.X, -v.Y)), Is.GreaterThanOrEqualTo(-1e-9), "port mirrors starboard");
        Assert.That(outline.Bounds.MaxX, Is.GreaterThan(cut.Bounds.MaxX), "the cap runs past where the 45 degree cut ended");
        Assert.That(outline.Bounds.MinX, Is.EqualTo(cut.Bounds.MinX).Within(1e-9), "the stern is still cut");
        Assert.That(outline.Vertices.Count(v => v.X > 8 + Gap + Armor), Is.GreaterThan(4), "a curve, not a single slope");
    }

    /// <summary>The angle to the X axis of each port edge (both ends above the centreline), degrees, with the edge's ends.</summary>
    static List<(double Deg, Vec2 From, Vec2 To)> PortEdges(Polygon2 outline)
    {
        var v = outline.Vertices;
        var edges = new List<(double, Vec2, Vec2)>();
        for (int i = 0; i < v.Count; i++)
        {
            var a = v[i];
            var b = v[(i + 1) % v.Count];
            if (a.Y > 1e-9 && b.Y > 1e-9 && Math.Abs(b.X - a.X) > 1e-9)
                edges.Add((Math.Atan(Math.Abs(b.Y - a.Y) / Math.Abs(b.X - a.X)) * 180 / Math.PI, a, b));
        }
        return edges;
    }

    [TestCase(20.0)]
    [TestCase(30.0)]
    [TestCase(60.0)]
    public void TaperNose_IsAStraightWedgeToAPoint_AtItsAngle(double degrees)
    {
        var parts = Body();
        var outline = Outline(Nose(HullEndShape.Taper, HullEnds.TaperFineness(degrees)), parts);

        Assert.That(HullContourTests.IsSimple(outline), Is.True);
        foreach (var part in parts)
            Assert.That(part.Rect.Corners().Min(outline.SignedDistanceInside), Is.GreaterThanOrEqualTo(Gap - 1e-9), "the bulkhead gap");
        var tip = outline.Vertices.MaxBy(v => v.X);
        Assert.That(tip.Y, Is.EqualTo(0).Within(1e-9), "a point on the centreline");
        Assert.That(outline.Vertices.Count(v => Math.Abs(v.X - tip.X) < 1e-9), Is.EqualTo(1), "one tip vertex");
        // The port side runs straight from the wedge's base (its foremost vertex above the centreline) into the tip at the angle asked for.
        var wedgeBase = outline.Vertices.Where(v => v.Y > 1e-9).MaxBy(v => v.X);
        Assert.That(Math.Atan(wedgeBase.Y / (tip.X - wedgeBase.X)) * 180 / Math.PI, Is.EqualTo(degrees).Within(0.01));
        foreach (var v in outline.Vertices)
            Assert.That(outline.SignedDistanceInside(new Vec2(v.X, -v.Y)), Is.GreaterThanOrEqualTo(-1e-9), "port mirrors starboard");
    }

    [Test]
    public void TaperFineness_AndAngle_AreInverse()
    {
        foreach (double deg in new[] { 10.0, 26.57, 45.0, 80.0 })
            Assert.That(HullEnds.TaperAngleDeg(HullEnds.TaperFineness(deg)), Is.EqualTo(deg).Within(1e-9));
        Assert.That(HullEnds.TaperFineness(45), Is.EqualTo(0.5).Within(1e-12), "a 45 degree taper is half as long as the hull is wide");
    }

    [TestCase(20.0)]
    [TestCase(30.0)]
    [TestCase(70.0)]
    public void SideSlope_SetsTheFallFromAWideSectionToANarrowOne(double degrees)
    {
        var parts = Body();
        var sloped = Outline(HullEnds.Cut with { SideSlopeDeg = degrees }, parts);
        var plain = Outline(HullEnds.Cut, parts);

        Assert.That(HullContourTests.IsSimple(sloped), Is.True);
        foreach (var part in parts)
            Assert.That(part.Rect.Corners().Min(sloped.SignedDistanceInside), Is.GreaterThanOrEqualTo(Gap - 1e-9), "the bulkhead gap");
        // The wide section's port edge (3.8 m up to x = 0.8) falls to the narrow one's (2.8 m) at the side slope.
        var fall = PortEdges(sloped).Where(e => e.From.X > 0.5 && e.To.X > 0.5 && Math.Max(e.From.Y, e.To.Y) <= 3.8 + 1e-9
                                                && Math.Min(e.From.Y, e.To.Y) >= 2.8 - 1e-9 && Math.Abs(e.From.Y - e.To.Y) > 0.5).ToList();
        Assert.That(fall, Has.Count.EqualTo(1));
        Assert.That(fall[0].Deg, Is.EqualTo(degrees).Within(1e-6));
        Assert.That(Math.Abs(fall[0].From.X - fall[0].To.X), Is.EqualTo(1.0 / Math.Tan(degrees * Math.PI / 180)).Within(1e-6));
        if (degrees < 45)
            Assert.That(sloped.Area, Is.GreaterThan(plain.Area), "a shallower slope wraps more");
        Assert.That(Outline(HullEnds.Cut with { SideSlopeDeg = 45 }, parts).Vertices, Is.EqualTo(plain.Vertices), "45 is the old outline");
    }

    [Test]
    public void BluntNose_IsShorterThanRounded_AndFinenessLengthensIt()
    {
        var parts = Body();
        double rounded = Outline(Nose(HullEndShape.Rounded), parts).Bounds.MaxX;
        double blunt = Outline(Nose(HullEndShape.Blunt), parts).Bounds.MaxX;
        double fine = Outline(Nose(HullEndShape.Rounded, 1.5), parts).Bounds.MaxX;
        Assert.That(blunt, Is.LessThan(rounded));
        Assert.That(fine, Is.GreaterThan(rounded));
    }

    [Test]
    public void RoundedStern_MirrorsARoundedNose()
    {
        var parts = new[] { Internal(0, 0, 10, 4) };
        var nose = Outline(new HullEnds(HullEndShape.Rounded, 0.8, HullEndShape.Cut45, 0.5), parts);
        var stern = Outline(new HullEnds(HullEndShape.Cut45, 0.5, HullEndShape.Rounded, 0.8), parts);
        Assert.That(-stern.Bounds.MinX, Is.EqualTo(nose.Bounds.MaxX).Within(1e-9));
        Assert.That(stern.Area, Is.EqualTo(nose.Area).Within(1e-9));
    }

    [Test]
    public void HeldForeStraddler_KeepsItsOuterFaceAheadOfTheTip()
    {
        var gun = new HullPart(new RectM(8 + Gap + 1, 0, 2, 1.5), LayoutMountKind.Straddle, LayoutFace.Fore);
        Assert.That(HullContour.IsHeld(gun, Nose(HullEndShape.Rounded)), Is.True);
        Assert.That(HullContour.IsHeld(gun, HullEnds.Cut), Is.False);
        var parts = Body().Append(gun).ToArray();
        var outline = Outline(Nose(HullEndShape.Rounded, 3), parts);
        Assert.That(outline.Bounds.MaxX, Is.LessThanOrEqualTo(gun.Rect.MaxX + 1e-9), "the tip stops behind the gun's muzzle");
        Assert.That(outline.IntersectionArea(gun.Rect), Is.GreaterThan(0), "the gun still crosses the armour");
        Assert.That(HullContourTests.IsSimple(outline), Is.True);
    }

    [Test]
    public void Solver_GivesTheWarshipARoundedNose_ThatValidates()
    {
        var slots = Warship();
        var layout = new AutoLayoutSolver().Solve(slots, Hull, Balanced);
        Assert.That(Balanced.NoseShape, Is.EqualTo(HullEndShape.Rounded), "the default");
        Assert.That(layout.Ends, Is.EqualTo(Balanced.Ends));
        var result = new LayoutValidator().Validate(layout, slots, Balanced);
        Assert.That(result.Errors, Is.Empty);
        Assert.That(HullContourTests.IsSimple(layout.ArmorOutlineM), Is.True);
    }

    [TestCase(HullEndShape.Rounded, 0.2, HullEndShape.Rounded, 0.2)]
    [TestCase(HullEndShape.Rounded, 3.0, HullEndShape.Blunt, 3.0)]
    [TestCase(HullEndShape.Blunt, 1.0, HullEndShape.Rounded, 1.0)]
    [TestCase(HullEndShape.Taper, 0.87, HullEndShape.Taper, 1.37)]
    public void Solver_NeverKeepsAShapedEnd_ThatAddsAnError(HullEndShape nose, double noseFineness, HullEndShape stern, double sternFineness)
    {
        var slots = Warship();
        var style = Balanced with { NoseShape = nose, NoseFineness = noseFineness, SternShape = stern, SternFineness = sternFineness };
        var cutStyle = style with { NoseShape = HullEndShape.Cut45, SternShape = HullEndShape.Cut45 };
        var validator = new LayoutValidator();
        var errors = validator.Validate(new AutoLayoutSolver().Solve(slots, Hull, style), slots, style).Errors.Select(i => (i.Code, i.SlotId));
        var cutErrors = validator.Validate(new AutoLayoutSolver().Solve(slots, Hull, cutStyle), slots, cutStyle).Errors.Select(i => (i.Code, i.SlotId));
        Assert.That(errors.Except(cutErrors), Is.Empty);
    }

    /// <summary>The warship with a 30-degree taper nose and 30-degree sides, kept by the design: it lays out, validates and is one simple outline.</summary>
    [Test]
    public void Solver_LaysTheWarshipOut_WithATaperNoseAndShallowSides()
    {
        var slots = Warship();
        var style = Balanced with
        {
            NoseShape = HullEndShape.Taper, NoseFineness = HullEnds.TaperFineness(30), SideSlopeDeg = 30, KeepEnds = true,
        };
        var layout = new AutoLayoutSolver().Solve(slots, Hull, style);
        Assert.That(layout.Ends, Is.EqualTo(style.Ends));
        Assert.That(new LayoutValidator().Validate(layout, slots, style).Errors, Is.Empty);
        Assert.That(HullContourTests.IsSimple(layout.ArmorOutlineM), Is.True);
        var tip = layout.ArmorOutlineM.Vertices.MaxBy(v => v.X);
        Assert.That(tip.Y, Is.EqualTo(0).Within(1e-9), "the nose comes to a point");
    }

    [Test]
    public void CutStyle_LaysOutAsBefore_WithCutEnds()
    {
        var slots = Warship();
        var style = Balanced with { NoseShape = HullEndShape.Cut45 };
        var layout = new AutoLayoutSolver().Solve(slots, Hull, style);
        Assert.That(layout.Ends.Nose, Is.EqualTo(HullEndShape.Cut45));
        Assert.That(layout.Ends.Stern, Is.EqualTo(HullEndShape.Cut45));
    }

    [Test]
    public void Style_DesignOverridesWin_AndNullsInherit()
    {
        var house = LayoutStylePresets.BalancedWarship with { NoseShape = HullEndShape.Blunt, MountSpacingM = 0.4 };
        var overrides = new LayoutStyle { Id = house.Id, NoseFineness = 1.2, StraddleInsideFraction = 0.3 };
        var resolved = LayoutStyle.Resolve(house, overrides);
        Assert.That(resolved.NoseShape, Is.EqualTo(HullEndShape.Blunt), "from the house style");
        Assert.That(resolved.NoseFineness, Is.EqualTo(1.2), "from the design");
        Assert.That(resolved.SternShape, Is.EqualTo(ResolvedLayoutStyle.Defaults.SternShape), "from the defaults");
        Assert.That(resolved.Problems(), Is.Empty);

        var settings = resolved.ApplyTo(LayoutSettings.Default);
        Assert.That(settings.StraddleInsideFraction, Is.EqualTo(0.3));
        Assert.That(settings.MountSpacingM, Is.EqualTo(0.4));
        Assert.That(settings.ExternalStandoffM, Is.EqualTo(LayoutSettings.Default.ExternalStandoffM), "unset knobs keep the solver's");
        Assert.That(new LayoutStyle { Id = "x" }.IsEmpty, Is.True);
        Assert.That(overrides.IsEmpty, Is.False);

        var copy = LayoutStyle.Resolve(LayoutStyle.From(resolved, "copy", "Copy"));
        Assert.That(copy with { Id = resolved.Id, Name = resolved.Name, Scope = resolved.Scope, CoreOrderForeToAft = resolved.CoreOrderForeToAft,
            ProtectFirst = resolved.ProtectFirst }, Is.EqualTo(resolved), "saving a resolved style as a house style keeps every rule");
    }

    [Test]
    public void Style_Problems_CatchBadShapesAndKnobs()
    {
        Assert.That(ResolvedLayoutStyle.Defaults.Problems(), Is.Empty);
        Assert.That((ResolvedLayoutStyle.Defaults with { NoseFineness = 0 }).Problems(), Is.Not.Empty);
        Assert.That((ResolvedLayoutStyle.Defaults with { SternFineness = 4 }).Problems(), Is.Not.Empty);
        Assert.That((ResolvedLayoutStyle.Defaults with { NoseShape = (HullEndShape)7 }).Problems(), Is.Not.Empty);
        Assert.That((ResolvedLayoutStyle.Defaults with { StraddleInsideFraction = 1.5 }).Problems(), Is.Not.Empty);
        Assert.That((ResolvedLayoutStyle.Defaults with { MountSpacingM = -1 }).Problems(), Is.Not.Empty);
        Assert.That((ResolvedLayoutStyle.Defaults with { ExternalStandoffM = -1 }).Problems(), Is.Not.Empty);
        Assert.That((ResolvedLayoutStyle.Defaults with { PlumeHalfAngleDeg = 90 }).Problems(), Is.Not.Empty);
    }
}
