using System;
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
