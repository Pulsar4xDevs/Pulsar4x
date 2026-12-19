using System;
using System.Linq;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Damage
{
    /// <summary>
    /// Hull moulding 1219: the hull's section (<see cref="HullBody3D.Section"/>) in unit coordinates, u across (Y over the half-width)
    /// and v up (Z over the half-height). The loft draws the point at each of its angles (<see cref="Unit"/>) and joins them with
    /// straight sides; the wrap (<see cref="ShipSceneBuilder.Wrap"/>) and the poke-through check (<see cref="HullPokeThrough"/>)
    /// measure against that same polygon, so a part the wrap holds is inside the hull as drawn whatever the shape.
    /// </summary>
    public static class HullSection
    {
        /// <summary>The least corner of a <see cref="HullSectionShape.Blocky"/> section: below it its superellipse is so square
        /// that its sides' directions no longer tell its points apart (a Chamfered section with no corner is the crisp box).</summary>
        public const double MinBlockyCorner = 0.05;

        /// <summary>
        /// The section's point at the loft's <paramref name="angle"/> (radians; 0 to port, π/2 up), unit coordinates. Oval: (cos, sin).
        /// Blocky: the superellipse |u|^(2/c) + |v|^(2/c) = 1, c the corner (1 the oval). Chamfered: each quarter runs up the side
        /// to the bevel, along it and across the top, a quarter, a half and a quarter of the angle each.
        /// </summary>
        public static (double U, double V) Unit(HullSectionShape shape, double corner, double angle)
        {
            double c = Math.Cos(angle), s = Math.Sin(angle);
            if (shape == HullSectionShape.Oval)
                return (c, s);
            double k = Corner(shape, corner);
            if (shape == HullSectionShape.Blocky)
                return (Math.Sign(c) * Math.Pow(Math.Abs(c), k), Math.Sign(s) * Math.Pow(Math.Abs(s), k));
            var (x, y) = Bevel(k, Math.Atan2(Math.Abs(s), Math.Abs(c)) / (Math.PI / 2));
            return (Math.Sign(c) * x, Math.Sign(s) * y);
        }

        /// <summary>As <see cref="Unit(HullSectionShape, double, double)"/>, for <paramref name="hull"/>'s section.</summary>
        public static (double U, double V) Unit(HullBody3D hull, double angle) => Unit(hull.Section, hull.SectionCorner, angle);

        /// <summary>The loft angle whose section point lies toward unit (<paramref name="u"/>, <paramref name="v"/>).</summary>
        public static double AngleOf(HullBody3D hull, double u, double v)
        {
            if (hull.Section == HullSectionShape.Oval)
                return Math.Atan2(v, u);
            double toward = Math.Atan2(Math.Abs(v), Math.Abs(u));
            double lo = 0, hi = Math.PI / 2;
            for (int i = 0; i < 60; i++)
            {
                double mid = (lo + hi) / 2;
                var (x, y) = Unit(hull, mid);
                if (Math.Atan2(y, x) < toward)
                    lo = mid;
                else
                    hi = mid;
            }
            double t = (lo + hi) / 2;
            return Math.Atan2(Math.Sign(v) * Math.Sin(t), (u < 0 ? -1 : 1) * Math.Cos(t));
        }

        /// <summary>
        /// How far out unit (<paramref name="u"/>, <paramref name="v"/>) lies against the section as drawn (the polygon through the
        /// loft's <paramref name="segments"/> points): 1 on its skin, less inside, more outside (the factor the polygon must grow by to
        /// reach it).
        /// </summary>
        public static double Gauge(HullBody3D hull, double u, double v, int segments = DesignModel3D.Segments)
        {
            var quarter = Quarter(hull, segments);
            double qu = Math.Abs(u), qv = Math.Abs(v), worst = 0;
            for (int i = 0; i + 1 < quarter.Length; i++)
            {
                var (ax, ay) = quarter[i];
                var (bx, by) = quarter[i + 1];
                double nx = by - ay, ny = ax - bx;
                double d = nx * ax + ny * ay;
                if (Math.Sqrt(nx * nx + ny * ny) < 1e-12 || d <= 1e-12)
                    continue;
                worst = Math.Max(worst, (nx * qu + ny * qv) / d);
            }
            return worst;
        }

        /// <summary>
        /// The highest unit |v| the section shrunk to <paramref name="fill"/> reaches at unit |<paramref name="u"/>| (by symmetry, the
        /// widest |u| at a height): negative where it does not reach out that far. The oval is taken as the circle inscribed in its
        /// polygon (cos(π / segments)), as the wrap always has; the other shapes as their polygon.
        /// </summary>
        public static double Across(HullBody3D hull, double u, double fill, int segments = DesignModel3D.Segments)
        {
            u = Math.Abs(u);
            if (hull.Section == HullSectionShape.Oval)
            {
                double c = Math.Cos(Math.PI / segments) * fill;
                return c * c - u * u >= 0 ? Math.Sqrt(c * c - u * u) : -1;
            }
            var quarter = Quarter(hull, segments);
            double best = -1;
            for (int i = 0; i + 1 < quarter.Length; i++)
            {
                double ax = quarter[i].U * fill, ay = quarter[i].V * fill, bx = quarter[i + 1].U * fill, by = quarter[i + 1].V * fill;
                if (u > Math.Max(ax, bx) + 1e-12 || u < Math.Min(ax, bx) - 1e-12)
                    continue;
                double y = Math.Abs(ax - bx) < 1e-12 ? Math.Max(ay, by) : ay + (by - ay) * (u - ax) / (bx - ax);
                best = Math.Max(best, y);
            }
            return best;
        }

        /// <summary>The farthest the section at <paramref name="station"/> reaches from the axis, metres.</summary>
        public static double Reach(HullBody3D hull, HullStation station, int segments = DesignModel3D.Segments)
        {
            double reach = 0;
            foreach (var (u, v) in Quarter(hull, segments))
                reach = Math.Max(reach, Math.Sqrt(u * u * station.HalfWidthM * station.HalfWidthM + v * v * station.HalfHeightM * station.HalfHeightM));
            return reach;
        }

        /// <summary>
        /// Lateral moulding (armour-standoff-1219): the sides of the section polygon the loft draws and every check measures against
        /// when asked for <paramref name="segments"/>: a moulded hull (<see cref="HullBody3D.Mould"/>) has as many more as its mould has
        /// factors over <see cref="DesignModel3D.Segments"/> (the designer's views and checks: all of them; the map's coarser model: fewer).
        /// </summary>
        public static int Sides(HullBody3D hull, int segments)
            => hull.Mould is { Count: > 0 } mould && mould[0].Count >= 4 ? Math.Max(4, segments * mould[0].Count / DesignModel3D.Segments) : segments;

        /// <summary>
        /// Station <paramref name="station"/>'s skin at loft <paramref name="angle"/>, (Y, Z) metres: its section point. A moulded station
        /// (<see cref="HullBody3D.Mould"/>, a factor under 1) is the polygon through its moulded points at the mould's own angles, so
        /// between two of them (a bay door's edge the loft adds) the point lies on the side joining them, where the checks measure.
        /// </summary>
        public static (double Y, double Z) Point(HullBody3D hull, int station, double angle)
        {
            var s = hull.Stations[station];
            if (hull.Mould is not { } mould || station >= mould.Count || mould[station] is not { Count: >= 4 } f || f.All(m => m >= 1))
            {
                var (u, v) = Unit(hull, angle);
                return (s.HalfWidthM * u, s.HalfHeightM * v);
            }
            int n = f.Count;
            double t = angle / (2 * Math.PI) * n;
            t -= Math.Floor(t / n) * n;
            int k = Math.Min(n - 1, (int)Math.Floor(t));
            (double Y, double Z) At(int j)
            {
                var (u, v) = Unit(hull, 2 * Math.PI * j / n);
                return (s.HalfWidthM * u * f[j % n], s.HalfHeightM * v * f[j % n]);
            }
            var a = At(k);
            double w = t - k;
            if (w < 1e-12)
                return a;
            var b = At(k + 1);
            return (a.Y + (b.Y - a.Y) * w, a.Z + (b.Z - a.Z) * w);
        }

        /// <summary>
        /// The section of the hull as drawn at <paramref name="x"/>, (Y, Z) metres, counter-clockwise from port: a point at each of
        /// the loft's <see cref="Sides"/> angles, each met between the stations either side in a straight line (the nearest end's
        /// outside them), as the loft joins its rings.
        /// </summary>
        public static (double Y, double Z)[] Ring(HullBody3D hull, double x, int segments = DesignModel3D.Segments)
        {
            var st = hull.Stations;
            int n = Sides(hull, segments);
            int a = 0, b = 0;
            double f = 0;
            if (x >= st[^1].XM)
                a = b = st.Count - 1;
            else if (x > st[0].XM)
            {
                b = 1;
                while (b < st.Count - 1 && st[b].XM < x)
                    b++;
                a = b - 1;
                f = st[b].XM > st[a].XM ? (x - st[a].XM) / (st[b].XM - st[a].XM) : 1;
            }
            var ring = new (double, double)[n];
            for (int k = 0; k < n; k++)
            {
                double angle = 2 * Math.PI * k / n;
                var (ya, za) = Point(hull, a, angle);
                var (yb, zb) = Point(hull, b, angle);
                ring[k] = (ya + (yb - ya) * f, za + (zb - za) * f);
            }
            return ring;
        }

        /// <summary>
        /// How far out (<paramref name="y"/>, <paramref name="z"/>) lies against <paramref name="ring"/> (a section round the axis,
        /// <see cref="Ring"/>), along the ray from the axis: 1 on its skin, less inside, more outside. The ring need not be convex;
        /// where the ray crosses it more than once its outermost crossing counts.
        /// </summary>
        public static double Gauge((double Y, double Z)[] ring, double y, double z)
            => Crossing(ring, y, z) is { } at ? Math.Sqrt(y * y + z * z) / at.Skin : double.PositiveInfinity;

        /// <summary>
        /// Where the ray from the axis through (<paramref name="y"/>, <paramref name="z"/>) leaves <paramref name="ring"/>: its distance
        /// out (the outermost crossing) and the side it crosses (from point K to K + 1). Null at the axis, or where it crosses none.
        /// </summary>
        public static (double Skin, int K)? Crossing((double Y, double Z)[] ring, double y, double z)
        {
            double r = Math.Sqrt(y * y + z * z);
            if (r < 1e-12)
                return null;
            double dy = y / r, dz = z / r;
            (double, int)? best = null;
            for (int k = 0; k < ring.Length; k++)
            {
                var (ay, az) = ring[k];
                var (by, bz) = ring[(k + 1) % ring.Length];
                double ey = by - ay, ez = bz - az;
                double det = ey * dz - dy * ez;
                if (Math.Abs(det) < 1e-15)
                    continue;
                double s = (ey * az - ay * ez) / det;
                double t = (dy * az - dz * ay) / det;
                if (s > 0 && t >= -1e-9 && t <= 1 + 1e-9 && (best == null || s > best.Value.Item1))
                    best = (s, k);
            }
            return best;
        }

        /// <summary>
        /// How far the skin of <paramref name="ring"/> reaches out to <paramref name="side"/> (+1 port, -1 starboard) at height
        /// <paramref name="z"/>, metres from the centreline; 0 where it does not reach that high.
        /// </summary>
        public static double SideReach((double Y, double Z)[] ring, double z, int side)
        {
            double best = 0;
            for (int k = 0; k < ring.Length; k++)
            {
                var (ay, az) = ring[k];
                var (by, bz) = ring[(k + 1) % ring.Length];
                if (z < Math.Min(az, bz) - 1e-12 || z > Math.Max(az, bz) + 1e-12)
                    continue;
                double y = Math.Abs(bz - az) < 1e-12 ? side * Math.Max(side * ay, side * by) : ay + (by - ay) * (z - az) / (bz - az);
                best = Math.Max(best, side * y);
            }
            return best;
        }

        /// <summary>The section's points at the loft's angles in the first quarter, from (1, 0) to (0, 1).</summary>
        static (double U, double V)[] Quarter(HullBody3D hull, int segments)
        {
            int n = Math.Max(1, segments / 4);
            var points = new (double, double)[n + 1];
            for (int k = 0; k <= n; k++)
                points[k] = k == n ? (0, 1) : k == 0 ? (1, 0) : Unit(hull, k * (Math.PI / 2) / n);
            return points;
        }

        /// <summary>The corner as a shape uses it: Blocky's superellipse power 2/c (c no less than <see cref="MinBlockyCorner"/>), Chamfered's bevel.</summary>
        static double Corner(HullSectionShape shape, double corner)
            => shape == HullSectionShape.Blocky ? Math.Clamp(corner, MinBlockyCorner, 1) : Math.Clamp(corner, 0, 1);

        /// <summary>The chamfered quarter at <paramref name="s"/> (0 at (1, 0), 1 at (0, 1)) for a bevel <paramref name="k"/> of the half-size.</summary>
        static (double X, double Y) Bevel(double k, double s)
        {
            if (s <= 0.25)
                return (1, 4 * s * (1 - k));
            if (s <= 0.75)
            {
                double t = (s - 0.25) * 2;
                return (1 - t * k, 1 - k + t * k);
            }
            return ((1 - k) * (4 - 4 * s), 1);
        }
    }
}
