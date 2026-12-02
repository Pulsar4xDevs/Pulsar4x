using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client
{
    /// <summary>Pure helpers for the jagged asteroid outline: close the ring and fill scanlines.</summary>
    public static class AsteroidShape
    {
        /// <summary>
        /// Number of unique vertices, ignoring a closing duplicate of the first point.
        /// </summary>
        public static int VertexCount(Orbital.Vector2[] points)
        {
            if (points == null || points.Length == 0)
                return 0;
            int n = points.Length;
            if (n > 1 && points[0].X == points[n - 1].X && points[0].Y == points[n - 1].Y)
                n--;
            return n;
        }

        /// <summary>
        /// Force the last point to equal the first so a polylined arc closes.
        /// Returns the same array when it is already closed or empty.
        /// </summary>
        public static Orbital.Vector2[] ClosePath(Orbital.Vector2[] points)
        {
            if (points == null || points.Length == 0)
                return points ?? System.Array.Empty<Orbital.Vector2>();
            int last = points.Length - 1;
            if (points[0].X == points[last].X && points[0].Y == points[last].Y)
                return points;
            points[last] = points[0];
            return points;
        }

        /// <summary>
        /// Pull even-indexed vertices toward the origin by <paramref name="pullAmount"/>,
        /// then close the ring. <paramref name="segmentCount"/> is the number of arc
        /// segments (CreateArc emits segmentCount+1 points).
        /// </summary>
        public static void JagTowardCenterAndClose(
            Orbital.Vector2[] points,
            int segmentCount,
            Func<int> pullAmount)
        {
            if (points == null || points.Length == 0 || pullAmount == null)
                return;
            int limit = Math.Min(segmentCount, points.Length);
            for (int i = 0; i < limit; i += 2)
            {
                double x = points[i].X;
                double y = points[i].Y;
                double len = Math.Sqrt(x * x + y * y);
                if (len <= 0)
                    continue;
                double pull = pullAmount();
                double s = Math.Max(0.3, (len - pull) / len);
                points[i] = new Orbital.Vector2 { X = x * s, Y = y * s };
            }
            ClosePath(points);
        }

        /// <summary>
        /// Sorted X crossings of the polygon with a horizontal scanline at <paramref name="y"/>.
        /// Uses a half-open Y rule so vertices on the line are counted once.
        /// </summary>
        public static void ScanlineCrossings(Orbital.Vector2[] points, int vertexCount, double y, List<double> crossings)
        {
            crossings.Clear();
            if (points == null || vertexCount < 2)
                return;
            for (int i = 0; i < vertexCount; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % vertexCount];
                if ((a.Y <= y && b.Y > y) || (b.Y <= y && a.Y > y))
                {
                    double dy = b.Y - a.Y;
                    if (dy == 0)
                        continue;
                    crossings.Add(a.X + (y - a.Y) / dy * (b.X - a.X));
                }
            }
            crossings.Sort();
        }
    }
}
