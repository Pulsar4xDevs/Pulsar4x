using System;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Over and under 1223: a ship's hull as its shuttles fly round it, ship frame (metres, +X nose, +Y port, +Z up): its armour's
    /// plan outline (<paramref name="Outline"/>, flat x, y, as <see cref="ShipView.HullOutlineM"/>) and its armour's lowest and highest
    /// Z. A shuttle leg that would pass through it (<see cref="Crosses"/>) climbs over the hull or drops under it instead
    /// (<see cref="CargoShuttle.Leg"/>). Visual only.
    /// </summary>
    public sealed record HullEnvelope(double[] Outline, double MinZ, double MaxZ)
    {
        /// <summary>
        /// The envelope of a ship with plan outline <paramref name="outline"/> and model <paramref name="model"/> (its armour's
        /// triangles give the height); null with no outline or no armour.
        /// </summary>
        public static HullEnvelope? Of(double[]? outline, Mesh3D model)
        {
            if (outline == null || outline.Length < 6)
                return null;
            double minZ = double.MaxValue, maxZ = double.MinValue;
            for (int t = 0; t < model.TriangleCount; t++)
            {
                if (!ShipMapModel.IsArmour(model.Parts[t]))
                    continue;
                for (int k = 0; k < 3; k++)
                {
                    double z = model.Points[3 * model.Triangles[3 * t + k] + 2];
                    minZ = Math.Min(minZ, z);
                    maxZ = Math.Max(maxZ, z);
                }
            }
            return maxZ >= minZ ? new HullEnvelope(outline, minZ, maxZ) : null;
        }

        /// <summary>
        /// Whether a straight flight from <paramref name="a"/> to <paramref name="b"/> comes within <paramref name="marginM"/> of the
        /// hull: in plan it crosses the outline or passes that close to it, at a height the hull (that much taller) reaches.
        /// </summary>
        public bool Crosses((double X, double Y, double Z) a, (double X, double Y, double Z) b, double marginM)
        {
            if (Math.Max(a.Z, b.Z) < MinZ - marginM || Math.Min(a.Z, b.Z) > MaxZ + marginM)
                return false;
            int n = Outline.Length / 2;
            if (Inside(a.X, a.Y) || Inside(b.X, b.Y))
                return true;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                if (Distance(a.X, a.Y, b.X, b.Y, Outline[2 * i], Outline[2 * i + 1], Outline[2 * j], Outline[2 * j + 1]) < marginM)
                    return true;
            }
            return false;
        }

        /// <summary>Whether plan point (<paramref name="x"/>, <paramref name="y"/>) is inside the outline.</summary>
        public bool Inside(double x, double y)
        {
            int n = Outline.Length / 2;
            bool inside = false;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = Outline[2 * i], yi = Outline[2 * i + 1], xj = Outline[2 * j], yj = Outline[2 * j + 1];
                if ((yi > y) != (yj > y) && x < xi + (xj - xi) * (y - yi) / (yj - yi))
                    inside = !inside;
            }
            return inside;
        }

        // The least distance between plan segments a-b and c-d.
        static double Distance(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy)
        {
            double o1 = Cross(bx - ax, by - ay, cx - ax, cy - ay), o2 = Cross(bx - ax, by - ay, dx - ax, dy - ay);
            double o3 = Cross(dx - cx, dy - cy, ax - cx, ay - cy), o4 = Cross(dx - cx, dy - cy, bx - cx, by - cy);
            if (o1 * o2 < 0 && o3 * o4 < 0)
                return 0;
            return Math.Min(Math.Min(ToSegment(ax, ay, cx, cy, dx, dy), ToSegment(bx, by, cx, cy, dx, dy)),
                Math.Min(ToSegment(cx, cy, ax, ay, bx, by), ToSegment(dx, dy, ax, ay, bx, by)));
        }

        static double Cross(double ux, double uy, double vx, double vy) => ux * vy - uy * vx;

        // The distance from point p to segment a-b.
        static double ToSegment(double px, double py, double ax, double ay, double bx, double by)
        {
            double ux = bx - ax, uy = by - ay, l2 = ux * ux + uy * uy;
            double t = l2 > 1e-18 ? Math.Clamp(((px - ax) * ux + (py - ay) * uy) / l2, 0, 1) : 0;
            double ex = ax + ux * t - px, ey = ay + uy * t - py;
            return Math.Sqrt(ex * ex + ey * ey);
        }
    }
}
