using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Ships.Layout;
using static Pulsar4X.Tests.Layout.LayoutTestData;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// The contoured armour (<see cref="HullContour"/>): it hugs each section instead of boxing them all, falls away at 45 degrees,
/// takes in pinned slots wherever they are, lets straddlers cross at their armour line, and is a simple polygon the validator
/// can work with.
/// </summary>
[TestFixture]
public class HullContourTests
{
    const double Gap = 0.5, Armor = 0.3, E = Gap + Armor;

    static HullPart Internal(double cx, double cy, double length, double width)
        => new(new RectM(cx, cy, length, width), LayoutMountKind.Internal, LayoutFace.None);

    static Polygon2 Outline(params HullPart[] parts) => HullContour.Outline(parts, Gap, Armor, 0.5);

    /// <summary>Highest point of the outline's port edge over x (the outline is one interval at every x).</summary>
    static double PortEdgeAt(Polygon2 outline, double x)
    {
        var v = outline.Vertices;
        double best = double.NegativeInfinity;
        for (int i = 0; i < v.Count; i++)
        {
            var a = v[i];
            var b = v[(i + 1) % v.Count];
            if (Math.Min(a.X, b.X) - 1e-12 > x || Math.Max(a.X, b.X) + 1e-12 < x)
                continue;
            double y = Math.Abs(b.X - a.X) < 1e-12 ? Math.Max(a.Y, b.Y) : a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X);
            best = Math.Max(best, y);
        }
        return best;
    }

    /// <summary>True when no two non-adjacent edges touch or cross.</summary>
    internal static bool IsSimple(Polygon2 polygon)
    {
        var v = polygon.Vertices;
        int n = v.Count;
        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                if (j == i + 1 || (i == 0 && j == n - 1))
                    continue;
                if (SegmentsTouch(v[i], v[(i + 1) % n], v[j], v[(j + 1) % n]))
                    return false;
            }
        }
        return true;
    }

    static bool SegmentsTouch(Vec2 p1, Vec2 p2, Vec2 q1, Vec2 q2)
    {
        double d1 = Vec2.Cross(q2 - q1, p1 - q1), d2 = Vec2.Cross(q2 - q1, p2 - q1);
        double d3 = Vec2.Cross(p2 - p1, q1 - p1), d4 = Vec2.Cross(p2 - p1, q2 - p1);
        if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0)))
            return true;
        bool on(Vec2 a, Vec2 b, Vec2 p, double d) => Math.Abs(d) < 1e-12
            && p.X >= Math.Min(a.X, b.X) - 1e-12 && p.X <= Math.Max(a.X, b.X) + 1e-12
            && p.Y >= Math.Min(a.Y, b.Y) - 1e-12 && p.Y <= Math.Max(a.Y, b.Y) + 1e-12;
        return on(q1, q2, p1, d1) || on(q1, q2, p2, d2) || on(p1, p2, q1, d3) || on(p1, p2, q2, d4);
    }

    [Test]
    public void Outline_HugsEachSection_InsteadOfBoxingThemAll()
    {
        // A wide section aft (8 m) and a narrow one fore (2 m).
        var wide = Internal(-5, 0, 10, 8);
        var narrow = Internal(6, 0, 10, 2);
        var outline = Outline(wide, narrow);

        Assert.That(PortEdgeAt(outline, -5), Is.EqualTo(4 + E).Within(1e-9), "over the wide section: its edge plus gap and armour");
        Assert.That(PortEdgeAt(outline, 9), Is.EqualTo(1 + E).Within(1e-9), "over the narrow section, clear of the slope: tight to it");
        Assert.That(outline.IsConvex(), Is.False, "it steps in");
        var box = outline.Bounds;
        Assert.That(outline.Area, Is.LessThan(0.8 * box.Area), "much less than the box round both");

        foreach (var part in new[] { wide, narrow })
        {
            Assert.That(outline.IntersectionArea(part.Rect), Is.EqualTo(part.Rect.Area).Within(1e-9));
            double clearance = part.Rect.Corners().Min(outline.SignedDistanceInside);
            Assert.That(clearance, Is.GreaterThanOrEqualTo(Gap - 1e-9), "the end cut keeps the bulkhead gap");
        }
    }

    [Test]
    public void Outline_FallsAwayAt45Degrees_AndHasOnlyAxisOrDiagonalEdges()
    {
        var outline = Outline(Internal(-5, 0, 10, 8), Internal(6, 0, 10, 2));
        // From the wide section's corner (x = 0 + E) the edge falls one metre per metre until it meets the narrow section's level.
        Assert.That(PortEdgeAt(outline, E + 1), Is.EqualTo(4 + E - 1).Within(1e-9));
        Assert.That(PortEdgeAt(outline, E + 2), Is.EqualTo(4 + E - 2).Within(1e-9));

        var v = outline.Vertices;
        for (int i = 0; i < v.Count; i++)
        {
            var d = v[(i + 1) % v.Count] - v[i];
            bool axis = Math.Abs(d.X) < 1e-9 || Math.Abs(d.Y) < 1e-9;
            bool diagonal = Math.Abs(Math.Abs(d.X) - Math.Abs(d.Y)) < 1e-9;
            Assert.That(axis || diagonal, Is.True, $"edge {i}: {v[i]} -> {v[(i + 1) % v.Count]}");
        }
        Assert.That(IsSimple(outline), Is.True);
    }

    [Test]
    public void Outline_AdjacentSectionsOfOneWidth_MeetFlat_WithNoNotch()
    {
        // Two 4 m wide sections with a 0.5 m bulkhead gap between them: one flat side, not a dip at the bulkhead.
        var outline = Outline(Internal(-2.75, 0, 5, 4), Internal(2.75, 0, 5, 4));
        Assert.That(outline.Vertices.Count, Is.EqualTo(8), "a box with its four end corners cut");
        Assert.That(PortEdgeAt(outline, 0), Is.EqualTo(2 + E).Within(1e-9));
    }

    [Test]
    public void Outline_TakesInASlotFarOutboard_JoinedByAKeel()
    {
        var spine = Internal(0, 0, 10, 4);
        var outboard = Internal(20, 15, 2, 2); // pinned well fore and to port
        var outline = Outline(spine, outboard);

        Assert.That(IsSimple(outline), Is.True);
        Assert.That(outline.IntersectionArea(outboard.Rect), Is.EqualTo(outboard.Rect.Area).Within(1e-9));
        Assert.That(outline.IntersectionArea(spine.Rect), Is.EqualTo(spine.Rect.Area).Within(1e-9));
        Assert.That(outline.SignedDistanceInside(new Vec2(12, 0)), Is.GreaterThan(0), "a keel joins them along the centreline");
        Assert.That(outline.SignedDistanceInside(new Vec2(12, -E - 0.01)), Is.LessThan(0), "the keel is as wide as gap plus armour");
    }

    [Test]
    public void Straddler_CrossesTheArmourLine_AtItsInsideFraction()
    {
        var spine = Internal(0, 0, 10, 4);
        var engine = new HullPart(new RectM(-6 - E, 0, 2, 2), LayoutMountKind.Straddle, LayoutFace.Aft);
        foreach (double f in new[] { 0.25, 0.5, 0.75 })
        {
            var outline = HullContour.Outline(new[] { spine, engine }, Gap, Armor, f);
            double inside = outline.IntersectionArea(engine.Rect) / engine.Rect.Area;
            Assert.That(inside, Is.EqualTo(f).Within(1e-9), $"fraction {f}");
            Assert.That(outline.Bounds.MinX, Is.EqualTo(engine.Rect.MaxX - f * engine.Rect.Length).Within(1e-9), "the aft end is the armour line");
        }
        Assert.That(HullContour.InsidePart(engine.Rect, LayoutFace.Port, 0.5), Is.EqualTo(RectM.FromMinMax(-7.8, -1, -5.8, 0)));
    }

    [Test]
    public void SurfaceAndExternalSlots_AreNotWrapped()
    {
        var spine = Internal(0, 0, 10, 4);
        var dish = new HullPart(new RectM(8, 0, 2, 2), LayoutMountKind.Surface, LayoutFace.Fore);
        var panel = new HullPart(new RectM(0, 6, 4, 1), LayoutMountKind.External, LayoutFace.Port);
        Assert.That(Outline(spine, dish, panel), Is.EqualTo(Outline(spine)));
    }

    [Test]
    public void Skin_StandsOffTheArmourByTheGap_AllRound()
    {
        var parts = new[] { Internal(-5, 0, 10, 8), Internal(6, 0, 10, 2) };
        var armour = Outline(parts);
        var skin = HullContour.Outline(parts, Gap, Armor, 0.5, extraM: 1.0);
        Assert.That(PortEdgeAt(skin, -5) - PortEdgeAt(armour, -5), Is.EqualTo(1.0).Within(1e-9));
        Assert.That(PortEdgeAt(skin, 9) - PortEdgeAt(armour, 9), Is.EqualTo(1.0).Within(1e-9));
        foreach (var vertex in armour.Vertices)
            Assert.That(skin.SignedDistanceInside(vertex), Is.GreaterThanOrEqualTo(1.0 * Math.Sin(Math.PI / 4) - 1e-9));
    }

    [Test]
    public void Outline_IsDeterministic_AndIndependentOfPartOrder()
    {
        var parts = new[]
        {
            Internal(-5, 0, 10, 8), Internal(6, 1, 10, 2), Internal(6, -2, 3, 3), Internal(14, 0, 4, 5),
            new HullPart(new RectM(-11, 2, 2, 2), LayoutMountKind.Straddle, LayoutFace.Aft),
        };
        var a = Outline(parts);
        Assert.That(Outline(parts.Reverse().ToArray()), Is.EqualTo(a));
        Assert.That(Outline(parts), Is.EqualTo(a));
        Assert.That(IsSimple(a), Is.True);
    }

    [Test]
    public void NoParts_GivesASmallOutlineRoundTheOrigin()
    {
        var outline = HullContour.Outline(Array.Empty<HullPart>(), Gap, Armor, 0.5);
        Assert.That(outline.SignedDistanceInside(new Vec2(0, 0)), Is.GreaterThan(0));
        Assert.That(outline.Bounds.Length, Is.EqualTo(2 * E).Within(1e-9));
    }

    [Test]
    public void ConcavePolygon_AreaAndDistance_AreExact()
    {
        // An L: the 4 x 4 square with its top-right 2 x 2 quarter missing.
        var l = new Polygon2(new[] { new Vec2(0, 0), new Vec2(4, 0), new Vec2(4, 2), new Vec2(2, 2), new Vec2(2, 4), new Vec2(0, 4) });
        Assert.That(l.Area, Is.EqualTo(12).Within(1e-12));
        Assert.That(l.IntersectionArea(new RectM(3, 3, 2, 2)), Is.EqualTo(0).Within(1e-12), "the missing quarter");
        Assert.That(l.IntersectionArea(new RectM(2, 2, 2, 2)), Is.EqualTo(3).Within(1e-12), "a square over the inner corner");
        Assert.That(l.IntersectionArea(Polygon2.FromRect(new RectM(2, 2, 2, 2))), Is.EqualTo(3).Within(1e-12));
        Assert.That(Polygon2.FromRect(new RectM(2, 2, 2, 2)).IntersectionArea(l), Is.EqualTo(3).Within(1e-12), "either way round");
        Assert.That(l.SignedDistanceInside(new Vec2(3, 3)), Is.EqualTo(-1).Within(1e-12), "outside, one metre from the inner corner's edges");
        Assert.That(l.SignedDistanceInside(new Vec2(1, 1)), Is.EqualTo(1).Within(1e-12));
        Assert.That(l.SignedDistanceInside(new Vec2(1.5, 3)), Is.EqualTo(0.5).Within(1e-12));
    }

    [Test]
    public void Solver_WrapsAPinnedInternalDraggedOutboard_WithNoOutsideHullError()
    {
        var slots = Warship();
        var first = new AutoLayoutSolver().Solve(slots, Hull, Balanced);
        var reactor = first.Find("s5")!.RectM;
        // Pinned 12 m out to port, where the old box outline never reached.
        var spot = reactor with { Centre = new Vec2(reactor.Centre.X, reactor.Centre.Y + 12) };
        var pinned = slots.Select(s => s.SlotId == "s5" ? s with { Pinned = true, PinnedPlacement = new PinnedPlacement(spot) } : s).ToList();
        var layout = new AutoLayoutSolver().Solve(pinned, Hull, Balanced, first);

        Assert.That(layout.Find("s5")!.RectM, Is.EqualTo(spot));
        Assert.That(layout.Find("s5")!.Side, Is.EqualTo(SlotSide.Inside));
        Assert.That(IsSimple(layout.ArmorOutlineM), Is.True);
        var result = new LayoutValidator().Validate(layout, pinned, Balanced);
        Assert.That(result.Has(LayoutIssueCode.InternalOutsideHull), Is.False,
            string.Join("; ", result.Errors.Select(i => $"{i.Code} {i.SlotId}: {i.Message}")));
    }
}
