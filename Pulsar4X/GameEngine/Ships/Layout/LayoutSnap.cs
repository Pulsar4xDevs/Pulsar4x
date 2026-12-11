using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Layout;

/// <summary>
/// Something a dropped slot snaps against: a placed slot's footprint and the clearance to keep from it (metres). A slot that is
/// not a <paramref name="Target"/> is never pulled toward, but still stops one that runs into it.
/// </summary>
public readonly record struct SnapObstacle(RectM Rect, double ClearanceM = 0, bool Target = true);

/// <summary>
/// Snapping a dropped slot against its neighbours, for the Ship Designer's drag and drop. Plan view: +X fore, +Y port.
/// <para>Rules, in order:</para>
/// <list type="number">
/// <item>Near the centreline (within <c>centrelineM</c>) the slot goes onto it, when that overlaps nothing.</item>
/// <item>Dropped on top of other slots, it moves out to the nearest spot that overlaps none, which is flush against one of them.</item>
/// <item>Dropped in open space, it moves straight toward the nearest target slot until it touches it, or something else in the way.</item>
/// <item>Already touching a slot, it stays put.</item>
/// </list>
/// <para>An optional hull (the armour outline, for surface and external slots) is an obstacle too: such a slot stops flush on
/// the outside of the armour rather than going through it toward the slots inside, and one dropped on the hull moves out of it.</para>
/// <para>"Touching" keeps each obstacle's clearance. Ties go to the obstacle listed first, so the result never depends on
/// rounding between two equal neighbours. Deterministic.</para>
/// </summary>
public static class LayoutSnap
{
    /// <summary>Overlaps smaller than this (square metres) and gaps smaller than this (metres) count as touching.</summary>
    public const double Tolerance = 1e-6;

    /// <summary>A slot dropped this close to the centreline (metres) goes onto it.</summary>
    public const double CentrelineM = 0.25;

    /// <summary>Where <paramref name="drop"/> ends up after snapping against <paramref name="obstacles"/>. Its size never changes.</summary>
    public static RectM Snap(RectM drop, IReadOnlyList<SnapObstacle> obstacles, Polygon2? hull = null, double centrelineM = CentrelineM)
    {
        var boxes = obstacles.Select(o => o.Rect.Expanded(Math.Max(0, o.ClearanceM))).ToList();
        if (boxes.Count == 0 && hull == null)
            return drop;

        if (Math.Abs(drop.Centre.Y) <= centrelineM && drop.Centre.Y != 0)
        {
            var onCentreline = drop with { Centre = new Vec2(drop.Centre.X, 0) };
            if (!Overlaps(onCentreline, boxes, hull))
                drop = onCentreline;
        }

        if (Overlaps(drop, boxes, hull))
            return PushOut(drop, boxes, hull);
        // With no targets at all, any slot will do.
        var targets = obstacles.Any(o => o.Target) ? obstacles.Select(o => o.Target).ToList() : obstacles.Select(_ => true).ToList();
        return boxes.Count > 0 ? PullIn(drop, boxes, targets, hull) : drop;
    }

    static bool Overlaps(RectM rect, List<RectM> boxes, Polygon2? hull)
        => boxes.Any(b => b.OverlapArea(rect) > Tolerance) || (hull != null && hull.IntersectionArea(rect) > Tolerance);

    /// <summary>
    /// The nearest free spot: the centre lined up flush with an edge of some box on X, on Y, or both, or moved straight out of the
    /// hull along an axis.
    /// </summary>
    static RectM PushOut(RectM drop, List<RectM> boxes, Polygon2? hull)
    {
        var xs = new List<double> { drop.Centre.X };
        var ys = new List<double> { drop.Centre.Y };
        foreach (var b in boxes)
        {
            xs.Add(b.MinX - drop.Length / 2);
            xs.Add(b.MaxX + drop.Length / 2);
            ys.Add(b.MinY - drop.Width / 2);
            ys.Add(b.MaxY + drop.Width / 2);
        }
        if (hull != null)
        {
            // Out of the hull along each axis: from well beyond it, come back until the slot touches it.
            var reach = hull.Bounds.Union(drop);
            double far = reach.Length + reach.Width;
            foreach (var d in new[] { new Vec2(1, 0), new Vec2(-1, 0), new Vec2(0, 1), new Vec2(0, -1) })
            {
                var start = drop with { Centre = drop.Centre + d * far };
                double t = HullContact(start, d * -far, hull);
                if (double.IsPositiveInfinity(t))
                    continue;
                var at = start.Centre + d * (-far * t);
                if (d.X != 0)
                    xs.Add(at.X);
                else
                    ys.Add(at.Y);
            }
        }
        // Order by distance moved; ties by the smaller single-axis move, then fore before aft and port before starboard.
        var candidates = xs.SelectMany(x => ys.Select(y => new Vec2(x, y)))
            .Select(c => (Centre: c, D2: (c - drop.Centre).X * (c - drop.Centre).X + (c - drop.Centre).Y * (c - drop.Centre).Y))
            .OrderBy(c => c.D2)
            .ThenBy(c => Math.Min(Math.Abs(c.Centre.X - drop.Centre.X), Math.Abs(c.Centre.Y - drop.Centre.Y)))
            .ThenByDescending(c => c.Centre.X)
            .ThenByDescending(c => c.Centre.Y);
        foreach (var (centre, _) in candidates)
        {
            var rect = drop with { Centre = centre };
            if (!Overlaps(rect, boxes, hull))
                return rect;
        }
        return drop; // only when boxes and hull leave no axis-aligned way out
    }

    /// <summary>Straight toward the nearest target box until the first contact, with any box or with the hull.</summary>
    static RectM PullIn(RectM drop, List<RectM> boxes, List<bool> targets, Polygon2? hull)
    {
        if (boxes.Any(b => drop.DistanceTo(b) <= Tolerance))
            return drop; // already touching something
        int nearest = -1;
        double best = double.PositiveInfinity;
        for (int i = 0; i < boxes.Count; i++)
        {
            if (!targets[i])
                continue;
            double d = drop.DistanceTo(boxes[i]);
            if (d < best - Tolerance)
            {
                best = d;
                nearest = i;
            }
        }
        if (best <= Tolerance)
            return drop;

        var target = boxes[nearest];
        double moveX = target.MinX >= drop.MaxX ? target.MinX - drop.MaxX : target.MaxX <= drop.MinX ? target.MaxX - drop.MinX : 0;
        double moveY = target.MinY >= drop.MaxY ? target.MinY - drop.MaxY : target.MaxY <= drop.MinY ? target.MaxY - drop.MinY : 0;
        var move = new Vec2(moveX, moveY);

        // The first box the slot meets on the way: at worst the target itself, at the full move.
        double first = 1;
        int hit = nearest;
        for (int i = 0; i < boxes.Count; i++)
        {
            double t = ContactTime(drop, move, boxes[i]);
            if (t < first - 1e-12)
            {
                first = t;
                hit = i;
            }
        }
        if (hull != null)
        {
            double t = HullContact(drop, move, hull);
            if (t < first - 1e-12)
                return drop with { Centre = drop.Centre + move * t };
        }
        var moved = drop with { Centre = drop.Centre + move * first };
        return Flush(moved, move, boxes[hit]);
    }

    /// <summary>
    /// The share (0..1) of <paramref name="move"/> the rect can travel before it starts to overlap <paramref name="hull"/>, or
    /// infinity (0 when it already overlaps it). Overlap can only begin when a corner of one meets an edge of the other, so those times are the candidates;
    /// the first after which a hair more travel overlaps is the answer.
    /// </summary>
    public static double HullContact(RectM rect, Vec2 move, Polygon2 hull)
    {
        double length = move.Length;
        if (!(length > 0))
            return double.PositiveInfinity;
        var times = new List<double> { 0 };
        var corners = rect.Corners();
        var v = hull.Vertices;
        for (int i = 0; i < v.Count; i++)
        {
            var p = v[i];
            var q = v[(i + 1) % v.Count];
            foreach (var c in corners)
                AddHit(times, c, move, p, q);
        }
        for (int i = 0; i < corners.Length; i++)
        {
            var p = corners[i];
            var q = corners[(i + 1) % corners.Length];
            foreach (var w in v)
                AddHit(times, w, move * -1, p, q);
        }
        double probe = 1e-5 / length;
        foreach (var t in times.Where(t => t >= 0 && t <= 1).Distinct().OrderBy(t => t))
        {
            var ahead = rect with { Centre = rect.Centre + move * (t + probe) };
            if (hull.IntersectionArea(ahead) > 1e-12)
                return t;
        }
        return double.PositiveInfinity;
    }

    /// <summary>Adds when the point <paramref name="origin"/> moving by <paramref name="move"/> crosses the segment p-q, as a share of the move.</summary>
    static void AddHit(List<double> times, Vec2 origin, Vec2 move, Vec2 p, Vec2 q)
    {
        var edge = q - p;
        double denominator = Vec2.Cross(move, edge);
        if (Math.Abs(denominator) <= 1e-15)
            return;
        var w = p - origin;
        double t = Vec2.Cross(w, edge) / denominator;
        double u = Vec2.Cross(w, move) / denominator;
        if (u >= -1e-12 && u <= 1 + 1e-12)
            times.Add(t);
    }

    /// <summary>
    /// The share (0..1) of <paramref name="move"/> the rect can travel before it overlaps <paramref name="box"/>, or
    /// infinity when it never does. Sliding past along a shared edge is not an overlap.
    /// </summary>
    static double ContactTime(RectM rect, Vec2 move, RectM box)
    {
        var (enterX, exitX) = Interval(rect.MinX, rect.MaxX, box.MinX, box.MaxX, move.X);
        var (enterY, exitY) = Interval(rect.MinY, rect.MaxY, box.MinY, box.MaxY, move.Y);
        double enter = Math.Max(enterX, enterY);
        double exit = Math.Min(exitX, exitY);
        if (enter >= exit || exit <= 0 || enter > 1)
            return double.PositiveInfinity;
        return Math.Max(0, enter);
    }

    /// <summary>When, as a share of the move, the moving span [a0, a1] overlaps [b0, b1] (open interval).</summary>
    static (double Enter, double Exit) Interval(double a0, double a1, double b0, double b1, double move)
    {
        if (Math.Abs(move) <= 1e-15)
            return a1 > b0 + Tolerance && a0 < b1 - Tolerance ? (double.NegativeInfinity, double.PositiveInfinity) : (double.PositiveInfinity, double.NegativeInfinity);
        double t0 = (b0 - a1) / move;
        double t1 = (b1 - a0) / move;
        return t0 < t1 ? (t0, t1) : (t1, t0);
    }

    /// <summary>
    /// Sets the moved rect's edge exactly onto the box it met (on each axis it was moving along and now touches), so rounding in
    /// the move never leaves a hair of gap or overlap.
    /// </summary>
    static RectM Flush(RectM rect, Vec2 move, RectM box)
    {
        double x = rect.Centre.X, y = rect.Centre.Y;
        if (move.X > 0 && Math.Abs(rect.MaxX - box.MinX) <= 1e-9)
            x = box.MinX - rect.Length / 2;
        else if (move.X < 0 && Math.Abs(rect.MinX - box.MaxX) <= 1e-9)
            x = box.MaxX + rect.Length / 2;
        if (move.Y > 0 && Math.Abs(rect.MaxY - box.MinY) <= 1e-9)
            y = box.MinY - rect.Width / 2;
        else if (move.Y < 0 && Math.Abs(rect.MinY - box.MaxY) <= 1e-9)
            y = box.MaxY + rect.Width / 2;
        return rect with { Centre = new Vec2(x, y) };
    }

    /// <summary>
    /// Where slot <paramref name="slotId"/> of <paramref name="layout"/> snaps to against the other slots, or null when the
    /// layout has no such slot. A slot it is mounted on, or that is mounted on it, is not an obstacle.
    /// <list type="bullet">
    /// <item>It is pulled only toward slots the next layout leaves where they are, pinned slots and internals; surface, external
    /// and straddling slots that are not pinned are placed against the hull each time, so they only stop it.</item>
    /// <item>An internal slot that is not pinned is kept the style's bulkhead gap away, because the next layout would push it that
    /// far anyway. A dragged internal is kept the gap off a straddler too (the solver keeps straddlers that far off the internals),
    /// and the gap plus <paramref name="armorM"/> off a surface or external slot, so the armour fits between.</item>
    /// <item>A surface or external slot also stops on the outside of the armour outline; an internal or straddling one does not,
    /// because the armour is wrapped round it.</item>
    /// </list>
    /// </summary>
    public static RectM? SnapSlot(ShipLayout layout, string slotId, IReadOnlyList<LayoutSlotInput> inputs, ResolvedLayoutStyle style, double armorM = 0)
    {
        var slot = layout.Find(slotId);
        if (slot == null)
            return null;
        var kinds = new Dictionary<string, LayoutMountKind>(StringComparer.Ordinal);
        foreach (var input in inputs)
            kinds.TryAdd(input.SlotId, LayoutRules.ClassifyKind(input));
        var others = layout.Slots
            .Where(o => !string.Equals(o.SlotId, slotId, StringComparison.Ordinal)
                        && !string.Equals(o.MountedOnSlotId, slotId, StringComparison.Ordinal)
                        && !string.Equals(slot.MountedOnSlotId, o.SlotId, StringComparison.Ordinal))
            .OrderBy(o => o.SlotId, StringComparer.Ordinal)
            .ToList();
        var own = kinds.TryGetValue(slotId, out var ownKind) ? ownKind : LayoutMountKind.Internal;
        double gap = Math.Max(0, style.BulkheadGapM);
        var obstacles = others.Select(o =>
        {
            var kind = kinds.TryGetValue(o.SlotId, out var k) ? k : LayoutMountKind.External;
            bool internalOther = kind == LayoutMountKind.Internal;
            double clearance = internalOther && !o.Pinned ? gap
                : own != LayoutMountKind.Internal || internalOther ? 0
                : kind == LayoutMountKind.Straddle ? gap
                : gap + Math.Max(0, armorM);
            return new SnapObstacle(o.RectM, clearance, Target: o.Pinned || internalOther);
        }).ToList();
        var hull = own is LayoutMountKind.Surface or LayoutMountKind.External ? layout.ArmorOutlineM : null;
        return Snap(slot.RectM, obstacles, hull);
    }
}
