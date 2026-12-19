using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Ships.Layout;
using static Pulsar4X.Tests.Layout.LayoutTestData;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Snapping a dropped slot against its neighbours (<see cref="LayoutSnap"/>): pulled straight in until flush, pushed out of an
/// overlap to the nearest flush spot, never overlapping anything, and stable when snapped again.
/// </summary>
[TestFixture]
public class LayoutSnapTests
{
    static SnapObstacle O(double cx, double cy, double length, double width, double clearance = 0)
        => new(new RectM(cx, cy, length, width), clearance);

    static void AssertFree(RectM rect, IEnumerable<SnapObstacle> obstacles)
    {
        foreach (var o in obstacles)
            Assert.That(rect.OverlapArea(o.Rect.Expanded(o.ClearanceM)), Is.LessThanOrEqualTo(LayoutSnap.Tolerance), $"overlaps {o.Rect}");
    }

    [Test]
    public void ArmourInset_PutsTheArmourLineOnTheHullsOuterFace_OnTheHighSideOfASlope()
    {
        // A box 20 m long, 4 m wide, nose corners cut 1 m at 45 degrees.
        var hull = LayoutRules.ChamferedOutline(-10, 10, 2, 1);
        // A port straddler 2 x 1 m, centred 3 m out: its armour line (half way in) is at 3, the hull at 2.
        Assert.That(LayoutSnap.ArmourInset(new RectM(0, 3, 2, 1), LayoutFace.Port, hull, 0.5), Is.EqualTo(1.0).Within(1e-12));
        // Deep inside: it must move out (negative).
        Assert.That(LayoutSnap.ArmourInset(new RectM(0, 0, 2, 1), LayoutFace.Port, hull, 0.5), Is.EqualTo(-2.0).Within(1e-12));
        // Starboard mirrors port; a surface slot (fraction 0) sits on the hull with its inner edge.
        Assert.That(LayoutSnap.ArmourInset(new RectM(0, -3, 2, 1), LayoutFace.Starboard, hull, 0.5), Is.EqualTo(1.0).Within(1e-12));
        Assert.That(LayoutSnap.ArmourInset(new RectM(0, 3, 2, 1), LayoutFace.Port, hull, 0), Is.EqualTo(0.5).Within(1e-12));
        // Over the nose slope (x 8.5..9.5) the hull falls from 2 to 1.5; the slot sits on the high side, 2 at x = 9.
        Assert.That(LayoutSnap.ArmourInset(new RectM(9, 3, 1, 1), LayoutFace.Port, hull, 0.5), Is.EqualTo(3 - 2.0).Within(1e-12));
        // Fore: the nose face is at x = 10.
        Assert.That(LayoutSnap.ArmourInset(new RectM(12, 0, 2, 1), LayoutFace.Fore, hull, 0.5), Is.EqualTo(2.0).Within(1e-12));
        // Beyond the hull's length the span misses it.
        Assert.That(LayoutSnap.ArmourInset(new RectM(20, 3, 2, 1), LayoutFace.Port, hull, 0.5), Is.Null);
    }

    [Test]
    public void OpenSpace_PullsStraightToTheNearestSlot_UntilFlush()
    {
        var obstacles = new[] { O(0, 0, 4, 2), O(0, 10, 4, 2) };
        var drop = new RectM(9, 0.6, 2, 1); // fore of the first slot, 6 m clear of it
        var snapped = LayoutSnap.Snap(drop, obstacles);
        Assert.That(snapped.MinX, Is.EqualTo(2), "flush against the first slot's fore face");
        Assert.That(snapped.Centre.Y, Is.EqualTo(0.6), "moved along X only");
        Assert.That(snapped.Length, Is.EqualTo(2));
        Assert.That(snapped.Width, Is.EqualTo(1));
        AssertFree(snapped, obstacles);
    }

    [Test]
    public void OpenSpace_GoesToTheNearestSlot_NotTheBiggest()
    {
        // A big slot 6 m aft, and a thin one standing across the way 2.75 m aft: the thin one is the neighbour.
        var big = O(0, 0, 4, 4);
        var thin = O(5, 0, 0.5, 10);
        var drop = new RectM(9, 0, 2, 2);
        var snapped = LayoutSnap.Snap(drop, new[] { big, thin });
        Assert.That(snapped.MinX, Is.EqualTo(5.25), "flush against the thin slot");
        AssertFree(snapped, new[] { big, thin });
    }

    [Test]
    public void WithAHull_ASlotOutsideStopsOnTheArmour_AndOneDroppedOnItMovesOut()
    {
        // An internal 4 m square inside a 6 m square hull: a dish dropped 5 m fore stops on the hull, not on the internal.
        var inside = new[] { O(0, 0, 4, 4, clearance: 0.5) };
        var hull = Polygon2.FromRect(new RectM(0, 0, 6, 6));
        var pulled = LayoutSnap.Snap(new RectM(8, 0, 1, 1), inside, hull);
        Assert.That(pulled.MinX, Is.EqualTo(3).Within(1e-9), "flush on the outside of the armour");
        Assert.That(hull.IntersectionArea(pulled), Is.LessThanOrEqualTo(LayoutSnap.Tolerance));

        // Dropped across the port armour: out through the port side, the shortest way.
        var pushed = LayoutSnap.Snap(new RectM(1, 2.8, 1, 1), inside, hull);
        Assert.That(pushed.MinY, Is.EqualTo(3).Within(1e-9));
        Assert.That(pushed.Centre.X, Is.EqualTo(1).Within(1e-9));

        // A 45-degree armour edge: it stops where its corner meets the slope.
        var slanted = new Polygon2(new[] { new Vec2(-3, -3), new Vec2(3, -3), new Vec2(3, 0), new Vec2(0, 3), new Vec2(-3, 3) });
        var onSlope = LayoutSnap.Snap(new RectM(3, 3, 1, 1), new[] { O(0, 0, 2, 2) }, slanted);
        Assert.That(slanted.IntersectionArea(onSlope), Is.LessThanOrEqualTo(LayoutSnap.Tolerance));
        Assert.That(slanted.SignedDistanceInside(new Vec2(onSlope.MinX, onSlope.MinY)), Is.EqualTo(0).Within(1e-6), "its corner sits on the slope");
    }

    [Test]
    public void DroppedOnTopOfASlot_MovesOutToTheNearestFlushSpot()
    {
        var obstacles = new[] { O(0, 0, 10, 4) };
        // Mostly over the port half: the shortest way out is to port.
        var snapped = LayoutSnap.Snap(new RectM(1, 1.5, 2, 2), obstacles);
        Assert.That(snapped.MinY, Is.EqualTo(2), "flush on the port side");
        Assert.That(snapped.Centre.X, Is.EqualTo(1), "straight out, no sideways slide");
        AssertFree(snapped, obstacles);

        // Over the fore end: out through the fore face.
        var fore = LayoutSnap.Snap(new RectM(4.6, 0, 2, 2), obstacles);
        Assert.That(fore.MinX, Is.EqualTo(5));
        AssertFree(fore, obstacles);
    }

    [Test]
    public void DroppedIntoACrowd_FindsASpotFreeOfEverySlot()
    {
        // A tight row: pushing out of the middle slot sideways would land on a neighbour.
        var obstacles = new[] { O(-3, 0, 3, 2), O(0, 0, 3, 2), O(3, 0, 3, 2), O(0, 2.5, 9, 3) };
        var snapped = LayoutSnap.Snap(new RectM(0, 0, 2, 1.5), obstacles);
        AssertFree(snapped, obstacles);
        Assert.That(snapped.MaxY, Is.EqualTo(-1).Within(1e-12), "out through the open starboard side, flush with the row");
    }

    [Test]
    public void AlreadyFlush_StaysPut_AndSnappingAgainChangesNothing()
    {
        var obstacles = new[] { O(0, 0, 4, 2), O(5, 3, 2, 2) };
        var flush = new RectM(3, 0.3, 2, 1);
        Assert.That(LayoutSnap.Snap(flush, obstacles), Is.EqualTo(flush));

        foreach (var drop in new[] { new RectM(9, 0.6, 2, 1), new RectM(0.5, 0.5, 1, 1), new RectM(-7, -4, 1.5, 1), new RectM(5, 3.2, 1, 1) })
        {
            var once = LayoutSnap.Snap(drop, obstacles);
            Assert.That(LayoutSnap.Snap(once, obstacles), Is.EqualTo(once), $"from {drop}");
        }
    }

    [Test]
    public void EqualNeighboursEitherSide_PickTheFirstListed_EveryTime()
    {
        // On the centreline, exactly between a port and a starboard twin.
        var port = O(0, 3, 2, 2);
        var starboard = O(0, -3, 2, 2);
        var drop = new RectM(0, 0, 1, 1);
        var a = LayoutSnap.Snap(drop, new[] { port, starboard });
        Assert.That(a.MaxY, Is.EqualTo(2), "to the first listed");
        for (int i = 0; i < 5; i++)
            Assert.That(LayoutSnap.Snap(drop, new[] { port, starboard }), Is.EqualTo(a));
        Assert.That(LayoutSnap.Snap(drop, new[] { starboard, port }).MinY, Is.EqualTo(-2));
    }

    [Test]
    public void NearTheCentreline_GoesOntoIt()
    {
        var obstacles = new[] { O(0, 0, 4, 4) };
        var snapped = LayoutSnap.Snap(new RectM(6, 0.2, 2, 2), obstacles);
        Assert.That(snapped.Centre, Is.EqualTo(new Vec2(3, 0)));
        var off = LayoutSnap.Snap(new RectM(6, 0.4, 2, 2), obstacles);
        Assert.That(off.Centre.Y, Is.EqualTo(0.4), "farther off than CentrelineM stays where it was put");
    }

    [Test]
    public void Clearance_IsKept()
    {
        var obstacles = new[] { O(0, 0, 4, 4, clearance: 0.5) };
        var pulled = LayoutSnap.Snap(new RectM(8, 1, 2, 1), obstacles);
        Assert.That(pulled.MinX, Is.EqualTo(2.5));
        var pushed = LayoutSnap.Snap(new RectM(2.2, 1, 2, 1), obstacles);
        Assert.That(pushed.MinX, Is.EqualTo(2.5));
    }

    [Test]
    public void Diagonal_MovesStraightToTheCorner_WithoutOverlapping()
    {
        var obstacles = new[] { O(0, 0, 2, 2) };
        var snapped = LayoutSnap.Snap(new RectM(4, 4, 2, 2), obstacles);
        Assert.That(snapped.MinX, Is.EqualTo(1));
        Assert.That(snapped.MinY, Is.EqualTo(1));
        Assert.That(snapped.DistanceTo(obstacles[0].Rect), Is.EqualTo(0));
        AssertFree(snapped, obstacles);
    }

    [Test]
    public void ASlotThatIsNotATarget_IsNeverPulledToward_ButStillStopsTheMove()
    {
        var external = new SnapObstacle(new RectM(6, 0, 1, 1), 0, Target: false);
        var spine = O(0, 0, 4, 4);
        // The external is nearer, but only the spine is a target; the external is off the path, so the slot reaches the spine.
        var drop = new RectM(6, 3, 1, 1);
        var snapped = LayoutSnap.Snap(drop, new[] { external, spine });
        Assert.That(snapped.MinX, Is.EqualTo(2).Within(1e-9), "pulled to the spine");
        // Straight across the external's path: it stops there.
        var blocked = LayoutSnap.Snap(new RectM(9, 0, 1, 1), new[] { external, spine });
        Assert.That(blocked.MinX, Is.EqualTo(6.5).Within(1e-9));
    }

    [Test]
    public void NothingToSnapTo_StaysPut()
    {
        var drop = new RectM(1, 2, 3, 4);
        Assert.That(LayoutSnap.Snap(drop, Array.Empty<SnapObstacle>()), Is.EqualTo(drop));
    }

    [Test]
    public void SnapSlot_OnALayout_KeepsTheBulkheadGapFromInternals_AndIgnoresItsMount()
    {
        // No turrets: amidships (item 11) they would be what the reactor snaps against.
        var slots = Warship().Where(s => s.Category != CoreCategory.Weapons).ToList();
        var layout = new AutoLayoutSolver().Solve(slots, Hull, Balanced);
        var reactor = layout.Find("s5")!;
        // Drag the reactor 25 m out to port, clear of everything, as the designer would, then snap.
        var moved = layout with
        {
            Slots = layout.Slots.Select(s => s.SlotId == "s5"
                ? s with { Pinned = true, RectM = s.RectM with { Centre = new Vec2(s.RectM.Centre.X, s.RectM.Centre.Y + 25) } }
                : s).ToList(),
        };
        var to = LayoutSnap.SnapSlot(moved, "s5", slots, Balanced)!.Value;
        var others = moved.Slots.Where(s => s.SlotId != "s5").ToList();
        double nearest = others.Min(o => o.RectM.DistanceTo(to));
        Assert.That(to.Centre.Y, Is.LessThan(reactor.RectM.Centre.Y + 25), "pulled back in toward the ship");
        Assert.That(others.All(o => o.RectM.OverlapArea(to) <= 1e-9), Is.True);
        var internals = others.Where(o => LayoutRules.ClassifyKind(slots.First(s => s.SlotId == o.SlotId)) == LayoutMountKind.Internal).ToList();
        Assert.That(internals.Min(o => o.RectM.Expanded(Balanced.BulkheadGapM).DistanceTo(to)), Is.EqualTo(0).Within(1e-9),
            "it is pulled toward an internal, and kept a bulkhead gap off it because the next layout would move it");
        var snappedLayout = moved with { Slots = moved.Slots.Select(s => s.SlotId == "s5" ? s with { RectM = to } : s).ToList() };
        Assert.That(LayoutSnap.SnapSlot(snappedLayout, "s5", slots, Balanced), Is.EqualTo(to), "snapping again changes nothing");

        // The antenna is mounted on the dish: snapping the dish does not push it off its own mast.
        var dish = moved.Find("s14")!;
        Assert.That(LayoutSnap.SnapSlot(moved, "s14", slots, Balanced), Is.EqualTo(dish.RectM), "already flush against its neighbours");
        Assert.That(LayoutSnap.SnapSlot(moved, "no-such-slot", slots, Balanced), Is.Null);
    }
}
