using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Layout;

/// <summary>One placed slot as the armour contour sees it: its footprint, how it sits against the armour, and for a straddler the face it crosses.</summary>
public readonly record struct HullPart(RectM Rect, LayoutMountKind Kind, LayoutFace Face);

/// <summary>
/// The contoured armour: an outline that hugs the slots it holds instead of one box round them all.
/// Plan view: +X fore, +Y port (see <see cref="ShipLayout"/>).
/// <para>Every internal slot is grown by the bulkhead gap plus the armour, and every straddler adds the part of it that lies
/// inside the armour line. Along X the outline's port edge is the highest of these, and its starboard edge the lowest; where one
/// part stands taller than its neighbour the edge falls away from it at 45 degrees rather than in a step. The four corners at
/// the fore and aft ends are cut at 45 degrees as the old box outline's were (never into a straddler). A keel along the
/// centreline, as wide as the gap plus the armour, joins parts that lie apart, so the outline is always one piece.</para>
/// <para>The result is a simple polygon, usually concave, with edges along the axes or at 45 degrees. Deterministic.</para>
/// </summary>
public static class HullContour
{
    /// <summary>The smallest keel half-width, metres, so a ship with no gap and no armour still has an outline with area.</summary>
    public const double MinKeelHalfWidthM = 1e-3;

    /// <summary>
    /// The armour outline round <paramref name="parts"/> (the outer face of the armour), or the spaced-armour skin when
    /// <paramref name="extraM"/> is the spaced-armour gap. Surface and external parts are left out.
    /// </summary>
    /// <param name="gapM">Bulkhead gap between internal slots and the armour.</param>
    /// <param name="armorM">Armour thickness.</param>
    /// <param name="straddleInsideFraction">Share of a straddler's depth that lies inside the armour line (0..1).</param>
    /// <param name="extraM">How far the outline stands off the armour's outer face (0 for the armour itself).</param>
    public static Polygon2 Outline(IReadOnlyList<HullPart> parts, double gapM, double armorM, double straddleInsideFraction, double extraM = 0)
    {
        double gap = Math.Max(0, gapM);
        double e = gap + Math.Max(0, armorM);
        double g = Math.Max(0, extraM);
        double f = Math.Clamp(straddleInsideFraction, 0, 1);
        // The 45-degree end cut keeps at least the bulkhead gap between the cut and a slot's corner; the skin's cut stands
        // g off the armour's (the old box outline used the same two numbers).
        double chamfer = Math.Max(0, Math.Min(e, 2 * e - Math.Sqrt(2) * gap)) + g * (2 - Math.Sqrt(2));

        var internals = new List<RectM>();
        var straddlers = new List<RectM>();
        foreach (var part in parts)
        {
            if (part.Kind == LayoutMountKind.Internal)
                internals.Add(part.Rect.Expanded(e + g));
            else if (part.Kind == LayoutMountKind.Straddle)
                straddlers.Add(InsidePart(part.Rect, part.Face, f).Expanded(g));
        }
        if (internals.Count == 0 && straddlers.Count == 0)
            internals.Add(new RectM(0, 0, 0, 0).Expanded(e + g));
        return Build(internals, straddlers, chamfer, Math.Max(MinKeelHalfWidthM, e + g));
    }

    /// <summary>
    /// The part of a straddler inside the armour line: the inward <paramref name="fraction"/> of its depth across
    /// <paramref name="face"/>. A straddler with no single face (None, or several) counts whole.
    /// </summary>
    public static RectM InsidePart(RectM rect, LayoutFace face, double fraction) => face switch
    {
        LayoutFace.Aft => RectM.FromMinMax(rect.MaxX - fraction * rect.Length, rect.MinY, rect.MaxX, rect.MaxY),
        LayoutFace.Fore => RectM.FromMinMax(rect.MinX, rect.MinY, rect.MinX + fraction * rect.Length, rect.MaxY),
        LayoutFace.Port => RectM.FromMinMax(rect.MinX, rect.MinY, rect.MaxX, rect.MinY + fraction * rect.Width),
        LayoutFace.Starboard => RectM.FromMinMax(rect.MinX, rect.MaxY - fraction * rect.Width, rect.MaxX, rect.MaxY),
        _ => rect,
    };

    /// <summary>
    /// One part's edge as a height above the centreline (the starboard edge is worked with negated): H over its flat span
    /// [P, Q], falling away at 45 degrees on both sides, H - d(x) with d the distance from x to the span.
    /// </summary>
    private readonly record struct Tent(double H, double P, double Q)
    {
        public double At(double x) => H - Math.Max(0, Math.Max(P - x, x - Q));
    }

    /// <summary>One edge of the outline: the height function and the x values where it may bend.</summary>
    private sealed class Edge
    {
        public required List<Tent> Internals;
        public required List<Tent> Straddlers;
        public double Keel, Chamfer, MinX, MaxX;
        // The end cuts: lines rising at 45 degrees from the aft end and falling to the fore end, c below the internals' edge there.
        double _aftCut, _foreCut;

        public void Prepare()
        {
            _aftCut = Envelope(Internals, MinX) - Chamfer;
            _foreCut = Envelope(Internals, MaxX) - Chamfer;
        }

        double AftLine(double x) => _aftCut + (x - MinX);
        double ForeLine(double x) => _foreCut + (MaxX - x);

        /// <summary>
        /// The edge height: the internals cut at the ends, the straddlers uncut, never inside the keel. Without internals the
        /// cut lines are minus infinity and drop out.
        /// </summary>
        public double At(double x)
        {
            double cut = Math.Min(Envelope(Internals, x), Math.Min(AftLine(x), ForeLine(x)));
            return Math.Max(Keel, Math.Max(Envelope(Straddlers, x), cut));
        }

        public void AddBreaks(SortedSet<double> xs)
        {
            var all = Internals.Concat(Straddlers).ToList();
            // Pieces with a level: each tent's flat top and the keel. Every bend is where two pieces cross or a tent's span ends.
            var levels = all.Select(t => t.H).Append(Keel).ToList();
            foreach (var t in all)
            {
                xs.Add(t.P);
                xs.Add(t.Q);
            }
            foreach (var a in all)
            {
                foreach (var h in levels)
                {
                    xs.Add(a.P - (a.H - h)); // rising flank meets a level
                    xs.Add(a.Q + (a.H - h)); // falling flank meets a level
                }
                foreach (var b in all)
                    xs.Add((b.H + b.Q - a.H + a.P) / 2); // a's rising flank meets b's falling flank
                // The end cuts against a's flanks.
                xs.Add((a.H + a.Q - _aftCut + MinX) / 2);
                xs.Add((_foreCut + MaxX - a.H + a.P) / 2);
            }
            foreach (var h in levels)
            {
                xs.Add(h - _aftCut + MinX);
                xs.Add(MaxX + _foreCut - h);
            }
            xs.Add((_foreCut + MaxX - _aftCut + MinX) / 2);
        }
    }

    private static double Envelope(List<Tent> tents, double x)
    {
        double best = double.NegativeInfinity;
        foreach (var t in tents)
            best = Math.Max(best, t.At(x));
        return best;
    }

    private static Polygon2 Build(List<RectM> internals, List<RectM> straddlers, double chamfer, double keel)
    {
        var all = internals.Concat(straddlers).ToList();
        double minX = all.Min(r => r.MinX);
        double maxX = all.Max(r => r.MaxX);
        if (maxX - minX < 2 * MinKeelHalfWidthM)
        {
            double mid = (minX + maxX) / 2;
            minX = mid - MinKeelHalfWidthM;
            maxX = mid + MinKeelHalfWidthM;
        }
        double c = Math.Min(chamfer, (maxX - minX) / 2);
        var port = new Edge
        {
            Internals = Prune(internals.Select(r => new Tent(r.MaxY, r.MinX, r.MaxX))),
            Straddlers = Prune(straddlers.Select(r => new Tent(r.MaxY, r.MinX, r.MaxX))),
            Keel = keel, Chamfer = c, MinX = minX, MaxX = maxX,
        };
        var starboard = new Edge
        {
            Internals = Prune(internals.Select(r => new Tent(-r.MinY, r.MinX, r.MaxX))),
            Straddlers = Prune(straddlers.Select(r => new Tent(-r.MinY, r.MinX, r.MaxX))),
            Keel = keel, Chamfer = c, MinX = minX, MaxX = maxX,
        };
        port.Prepare();
        starboard.Prepare();

        // Both edges are piecewise linear and bend only at the x values gathered here, so sampling there and joining the
        // samples with straight lines is exact.
        var xs = new SortedSet<double> { minX, maxX };
        port.AddBreaks(xs);
        starboard.AddBreaks(xs);
        var samples = xs.Where(x => x >= minX && x <= maxX).ToList();

        // Counter-clockwise: starboard edge aft to fore, then port edge fore to aft.
        var ring = samples.Select(x => new Vec2(x, -starboard.At(x))).ToList();
        for (int i = samples.Count - 1; i >= 0; i--)
            ring.Add(new Vec2(samples[i], port.At(samples[i])));
        return new Polygon2(DropStraightPoints(ring));
    }

    /// <summary>Drops a tent that never rises above another: it cannot change the envelope.</summary>
    private static List<Tent> Prune(IEnumerable<Tent> tents)
    {
        var sorted = tents.Distinct().OrderByDescending(t => t.H).ThenBy(t => t.P).ThenBy(t => t.Q).ToList();
        var kept = new List<Tent>();
        foreach (var t in sorted)
        {
            // t lies under k everywhere when k is at least t's height at both ends of t's span.
            if (!kept.Any(k => Math.Min(k.At(t.P), k.At(t.Q)) >= t.H))
                kept.Add(t);
        }
        return kept;
    }

    /// <summary>Drops repeated points and points on a straight line between their neighbours.</summary>
    private static List<Vec2> DropStraightPoints(List<Vec2> ring)
    {
        var points = new List<Vec2>(ring);
        bool changed = true;
        while (changed && points.Count > 3)
        {
            changed = false;
            for (int i = 0; i < points.Count && points.Count > 3; i++)
            {
                var prev = points[(i + points.Count - 1) % points.Count];
                var cur = points[i];
                var next = points[(i + 1) % points.Count];
                var a = cur - prev;
                var b = next - cur;
                double scale = Math.Max(1, Math.Max(a.Length, b.Length));
                bool same = a.Length <= 1e-12 || b.Length <= 1e-12;
                bool straight = Math.Abs(Vec2.Cross(a, b)) <= 1e-12 * scale * scale && a.X * b.X + a.Y * b.Y >= 0;
                if (same || straight)
                {
                    points.RemoveAt(i);
                    changed = true;
                    i--;
                }
            }
        }
        return points;
    }
}
