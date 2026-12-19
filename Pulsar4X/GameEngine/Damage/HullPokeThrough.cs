using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Damage
{
    /// <summary>One part whose solids reach out through the 3D hull: how far its worst point lies outside the hull's skin, in metres.</summary>
    public sealed record PokeThrough(string SlotId, double DepthM, Vec3d WorstPointM);

    /// <summary>
    /// Designer overhaul (point 10): which parts inside the hull poke out through the 3D hull as it is drawn. Each part's solids
    /// (their corners for a block, points round each end for a round one) are tested against the lofted hull: at each X the hull
    /// is a <paramref name="segments"/>-sided polygon through the station's section (<see cref="HullSection"/>: an ellipse, or the style's blocky or chamfered shape; <see cref="DesignModel3D.Segments"/>; a moulded hull's own ring, <see cref="HullSection.Ring"/>), its
    /// half-width and half-height met between stations in a straight line. Read only: nothing is changed.
    /// </summary>
    public static class HullPokeThrough
    {
        /// <summary>A point less than this far outside counts as on the skin.</summary>
        public const double ToleranceM = 0.02;

        /// <summary>
        /// The parts of <paramref name="scene"/> named in <paramref name="insideSlots"/> (the slots laid inside the armour) that reach
        /// outside its hull by more than <see cref="ToleranceM"/>, deepest first.
        /// </summary>
        public static List<PokeThrough> Measure(ShipScene scene, ISet<string> insideSlots, int segments = DesignModel3D.Segments)
        {
            var result = new List<PokeThrough>();
            if (scene.Hull is not { Stations.Count: >= 2 } hull || scene.Geometry3D == null)
                return result;
            foreach (var group in scene.Geometry3D.Modules.Where(m => insideSlots.Contains(m.SlotId) && m.Solid != null
                                                                       && m.ZoneId is not ("warp-ring" or "warp-spoke" or "strut"))
                         .GroupBy(m => m.SlotId, StringComparer.Ordinal))
            {
                double worst = 0;
                Vec3d at = default;
                foreach (var module in group)
                {
                    foreach (var p in Points(module.Solid!))
                    {
                        double d = Outside(hull, p, segments);
                        if (d > worst)
                        {
                            worst = d;
                            at = p;
                        }
                    }
                }
                if (worst > ToleranceM)
                    result.Add(new PokeThrough(group.Key, worst, at));
            }
            return result.OrderByDescending(p => p.DepthM).ThenBy(p => p.SlotId, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// How far <paramref name="p"/> lies outside the hull (0 inside): beyond either end, the distance past it; else how far past
        /// the section polygon at its X it lies, along the ray from the axis, in metres.
        /// </summary>
        public static double Outside(HullBody3D hull, Vec3d p, int segments = DesignModel3D.Segments)
        {
            var st = hull.Stations;
            if (p.X < st[0].XM)
                return st[0].XM - p.X;
            if (p.X > st[^1].XM)
                return p.X - st[^1].XM;
            if (hull.Mould is { Count: > 0 })
            {
                // A moulded hull (lateral moulding): its section at p's X as drawn, round it however it is shaped.
                double g = HullSection.Gauge(HullSection.Ring(hull, p.X, segments), p.Y, p.Z);
                double reach = Math.Sqrt(p.Y * p.Y + p.Z * p.Z);
                if (g <= 1)
                    return 0;
                return double.IsPositiveInfinity(g) ? reach : reach * (1 - 1 / g);
            }
            int i = 1;
            while (i < st.Count - 1 && st[i].XM < p.X)
                i++;
            var a = st[i - 1];
            var b = st[i];
            double f = b.XM > a.XM ? (p.X - a.XM) / (b.XM - a.XM) : 0;
            double hw = a.HalfWidthM + (b.HalfWidthM - a.HalfWidthM) * f;
            double hh = a.HalfHeightM + (b.HalfHeightM - a.HalfHeightM) * f;
            double r = Math.Sqrt(p.Y * p.Y + p.Z * p.Z);
            if (hw <= 1e-9 || hh <= 1e-9)
                return r;
            // In the section's own frame (half-width and half-height 1) it is the polygon the loft draws (HullSection).
            double inner = HullSection.Gauge(hull, p.Y / hw, p.Z / hh, segments);
            if (inner <= 1)
                return 0;
            // Back to metres along the ray: the skin lies at r / inner.
            return r * (1 - 1 / inner);
        }

        /// <summary>The test points of a solid: a block's 8 corners; points round each end and the middle of a round one; the corners of its section at each end of one with its own (<see cref="ZoneSolid3D.Section"/>).</summary>
        internal static IEnumerable<Vec3d> Points(ZoneSolid3D s)
        {
            double ax = s.AxisM.X, ay = s.AxisM.Y;
            double len = Math.Sqrt(ax * ax + ay * ay);
            if (len < 1e-12)
                (ax, ay, len) = (1, 0, 1);
            ax /= len;
            ay /= len;
            Vec3d At(double along, double across, double up)
                => new(s.CenterM.X + ax * along - ay * across, s.CenterM.Y + ay * along + ax * across, s.CenterM.Z + up);
            double l = s.LengthM / 2, w = s.WidthM / 2, h = s.HeightM / 2;
            if (s.Section is { Count: >= 3 } section && s.Form is SolidForm.Column or SolidForm.Cylinder)
            {
                // A prism of its own section (a bay's lozenge): the section's corners at each end.
                foreach (int i in new[] { -1, 1 })
                    foreach (var p in section)
                        yield return At(i * l, p.X, p.Y);
                yield break;
            }
            switch (s.Form)
            {
                case SolidForm.Column when !s.Elliptic:
                    foreach (int i in new[] { -1, 1 })
                        foreach (int j in new[] { -1, 1 })
                            foreach (int k in new[] { -1, 1 })
                                yield return At(i * l, j * w, k * h);
                    break;
                case SolidForm.Column:
                    // An elliptic prism: eight points round the plan ellipse, top and bottom.
                    foreach (int k in new[] { -1, 1 })
                        for (int n = 0; n < 8; n++)
                        {
                            double a = n * Math.PI / 4;
                            yield return At(l * Math.Cos(a), w * Math.Sin(a), k * h);
                        }
                    break;
                case SolidForm.Torus:
                    break;
                default:
                    // Round across its axis (a cylinder, bell, elliptic column or sphere): eight points round each end and the middle.
                    foreach (double along in s.Form == SolidForm.Sphere ? new[] { 0.0 } : new[] { -l, 0, l })
                        for (int k = 0; k < 8; k++)
                        {
                            double a = k * Math.PI / 4;
                            yield return At(along, w * Math.Cos(a), h * Math.Sin(a));
                        }
                    if (s.Form == SolidForm.Sphere)
                    {
                        yield return At(l, 0, 0);
                        yield return At(-l, 0, 0);
                    }
                    break;
            }
        }
    }
}
