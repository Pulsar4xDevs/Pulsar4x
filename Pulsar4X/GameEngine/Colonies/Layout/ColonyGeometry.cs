using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>
    /// A rectangle on the colony's ground, metres in the colony frame (+X east, +Y north): <see cref="Length"/> along its heading,
    /// <see cref="Width"/> across it. <see cref="HeadingRad"/> is the direction of its length, counter-clockwise from east.
    /// </summary>
    public readonly record struct RotatedRect(Vec2 Centre, double Length, double Width, double HeadingRad)
    {
        /// <summary>A unit vector along the length.</summary>
        [JsonIgnore] public Vec2 Along => new(Math.Cos(HeadingRad), Math.Sin(HeadingRad));

        /// <summary>A unit vector across it, to the left of <see cref="Along"/>.</summary>
        [JsonIgnore] public Vec2 Across => new(-Math.Sin(HeadingRad), Math.Cos(HeadingRad));

        [JsonIgnore] public double Area => Length * Width;

        /// <summary>The corners, counter-clockwise, starting behind and to the right.</summary>
        public Vec2[] Corners()
        {
            var a = Along * (Length / 2);
            var b = Across * (Width / 2);
            return new[] { Centre - a - b, Centre + a - b, Centre + a + b, Centre - a + b };
        }

        /// <summary>The rectangle grown by <paramref name="margin"/> on every side.</summary>
        public RotatedRect Expanded(double margin) => this with { Length = Length + 2 * margin, Width = Width + 2 * margin };

        /// <summary>A point in the rectangle's own frame: along its length and across it from its centre.</summary>
        public Vec2 ToLocal(Vec2 p)
        {
            var d = p - Centre;
            return new Vec2(d.X * Along.X + d.Y * Along.Y, d.X * Across.X + d.Y * Across.Y);
        }

        /// <summary>Whether a point is inside, or on the edge.</summary>
        public bool Contains(Vec2 p)
        {
            var local = ToLocal(p);
            return Math.Abs(local.X) <= Length / 2 + 1e-9 && Math.Abs(local.Y) <= Width / 2 + 1e-9;
        }

        /// <summary>The smallest axis-aligned box holding it.</summary>
        public RectM Bounds()
        {
            double halfX = Math.Abs(Along.X) * Length / 2 + Math.Abs(Across.X) * Width / 2;
            double halfY = Math.Abs(Along.Y) * Length / 2 + Math.Abs(Across.Y) * Width / 2;
            return new RectM(Centre, 2 * halfX, 2 * halfY);
        }

        /// <summary>Whether it shares any area with another; touching edges do not count.</summary>
        public bool Overlaps(RotatedRect other) => ColonyGeometry.PolygonsOverlap(Corners(), other.Corners());

        public override string ToString() => $"({Centre.X:0.#}, {Centre.Y:0.#}) {Length:0.#} x {Width:0.#} at {HeadingRad * 180 / Math.PI:0.#} deg";
    }

    /// <summary>Tests between points, segments and simple polygons (convex or not) on the colony's ground.</summary>
    public static class ColonyGeometry
    {
        const double Eps = 1e-9;

        /// <summary>Whether a point is inside a simple polygon (even-odd rule).</summary>
        public static bool Contains(IReadOnlyList<Vec2> polygon, Vec2 p)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                var a = polygon[i];
                var b = polygon[j];
                if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>Whether two segments cross each other. Segments that only touch at an end, or lie along each other, do not.</summary>
        public static bool SegmentsCross(Vec2 a, Vec2 b, Vec2 c, Vec2 d)
        {
            double d1 = Vec2.Cross(b - a, c - a), d2 = Vec2.Cross(b - a, d - a);
            double d3 = Vec2.Cross(d - c, a - c), d4 = Vec2.Cross(d - c, b - c);
            return (d1 > Eps && d2 < -Eps || d1 < -Eps && d2 > Eps) && (d3 > Eps && d4 < -Eps || d3 < -Eps && d4 > Eps);
        }

        /// <summary>Whether a segment runs into a polygon: an end inside it, or crossing one of its edges. Running along an edge does not count.</summary>
        public static bool SegmentHitsPolygon(Vec2 a, Vec2 b, IReadOnlyList<Vec2> polygon)
        {
            if (IsConvex(polygon))
                return PolygonsOverlap(new[] { a, b }, polygon);
            if (Contains(polygon, a) || Contains(polygon, b) || Contains(polygon, (a + b) * 0.5))
                return true;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
                if (SegmentsCross(a, b, polygon[j], polygon[i]))
                    return true;
            return false;
        }

        /// <summary>
        /// Whether two simple polygons share area; touching edges and corners do not count. Two convex ones are tested by their separating
        /// axes. Otherwise: an edge of one crosses an edge of the other, or a corner, the middle of an edge, or the middle of one is inside
        /// the other.
        /// </summary>
        public static bool PolygonsOverlap(IReadOnlyList<Vec2> a, IReadOnlyList<Vec2> b)
        {
            // Bounding boxes apart (or only touching): no shared area. Most pairs on a colony's ground end here.
            if (BoxesApart(a, b))
                return false;
            if (IsConvex(a) && IsConvex(b))
                return !Separated(a, b) && !Separated(b, a);
            for (int i = 0, j = a.Count - 1; i < a.Count; j = i++)
                for (int k = 0, l = b.Count - 1; k < b.Count; l = k++)
                    if (SegmentsCross(a[j], a[i], b[l], b[k]))
                        return true;
            return AnyStrictlyInside(a, b) || AnyStrictlyInside(b, a);
        }

        static bool BoxesApart(IReadOnlyList<Vec2> a, IReadOnlyList<Vec2> b)
        {
            double aMinX = double.PositiveInfinity, aMinY = double.PositiveInfinity, aMaxX = double.NegativeInfinity, aMaxY = double.NegativeInfinity;
            for (int i = 0; i < a.Count; i++)
                (aMinX, aMinY, aMaxX, aMaxY) = (Math.Min(aMinX, a[i].X), Math.Min(aMinY, a[i].Y), Math.Max(aMaxX, a[i].X), Math.Max(aMaxY, a[i].Y));
            double bMinX = double.PositiveInfinity, bMinY = double.PositiveInfinity, bMaxX = double.NegativeInfinity, bMaxY = double.NegativeInfinity;
            for (int i = 0; i < b.Count; i++)
                (bMinX, bMinY, bMaxX, bMaxY) = (Math.Min(bMinX, b[i].X), Math.Min(bMinY, b[i].Y), Math.Max(bMaxX, b[i].X), Math.Max(bMaxY, b[i].Y));
            return aMaxX <= bMinX + Eps || bMaxX <= aMinX + Eps || aMaxY <= bMinY + Eps || bMaxY <= aMinY + Eps;
        }

        static bool AnyStrictlyInside(IReadOnlyList<Vec2> of, IReadOnlyList<Vec2> polygon)
        {
            bool Inside(Vec2 p) => Contains(polygon, p) && !OnEdge(polygon, p);
            for (int i = 0, j = of.Count - 1; i < of.Count; j = i++)
                if (Inside(of[i]) || Inside((of[i] + of[j]) * 0.5))
                    return true;
            // The middle of a polygon that is not convex can be outside it.
            var middle = Centroid(of);
            return Contains(of, middle) && Inside(middle);
        }

        /// <summary>Whether a polygon is convex, in either winding.</summary>
        public static bool IsConvex(IReadOnlyList<Vec2> polygon)
        {
            int sign = 0;
            for (int i = 0; i < polygon.Count; i++)
            {
                var a = polygon[i];
                var b = polygon[(i + 1) % polygon.Count];
                var c = polygon[(i + 2) % polygon.Count];
                double turn = Vec2.Cross(b - a, c - b);
                if (Math.Abs(turn) < Eps)
                    continue;
                if (sign == 0)
                    sign = Math.Sign(turn);
                else if (Math.Sign(turn) != sign)
                    return false;
            }
            return true;
        }

        /// <summary>Whether a line along one of the edges of <paramref name="a"/> keeps two convex polygons apart.</summary>
        static bool Separated(IReadOnlyList<Vec2> a, IReadOnlyList<Vec2> b)
        {
            for (int i = 0, j = a.Count - 1; i < a.Count; j = i++)
            {
                var edge = a[i] - a[j];
                if (edge.Length < Eps)
                    continue;
                var axis = new Vec2(-edge.Y, edge.X) * (1 / edge.Length);
                double minA = double.PositiveInfinity, maxA = double.NegativeInfinity, minB = double.PositiveInfinity, maxB = double.NegativeInfinity;
                for (int k = 0; k < a.Count; k++)
                {
                    var p = a[k];
                    double d = p.X * axis.X + p.Y * axis.Y;
                    (minA, maxA) = (Math.Min(minA, d), Math.Max(maxA, d));
                }
                for (int k = 0; k < b.Count; k++)
                {
                    var p = b[k];
                    double d = p.X * axis.X + p.Y * axis.Y;
                    (minB, maxB) = (Math.Min(minB, d), Math.Max(maxB, d));
                }
                if (maxA <= minB + 1e-7 || maxB <= minA + 1e-7)
                    return true;
            }
            return false;
        }

        /// <summary>Whether an axis-aligned square (a cell of the ground) shares area with a polygon.</summary>
        public static bool SquareHitsPolygon(double minX, double minY, double size, IReadOnlyList<Vec2> polygon)
        {
            // The same test as PolygonsOverlap on the square's corners, without making an array for each cell.
            var square = SquareCorners;
            square[0] = new Vec2(minX, minY);
            square[1] = new Vec2(minX + size, minY);
            square[2] = new Vec2(minX + size, minY + size);
            square[3] = new Vec2(minX, minY + size);
            return PolygonsOverlap(square, polygon);
        }

        /// <summary>
        /// <see cref="SquareHitsPolygon(double, double, double, IReadOnlyList{Vec2})"/> for a caller that has already found the polygon's bounding box and
        /// whether it is convex: the same answer, without finding them again for every cell.
        /// </summary>
        public static bool SquareHitsPolygon(double minX, double minY, double size, IReadOnlyList<Vec2> polygon,
            (double MinX, double MinY, double MaxX, double MaxY) polygonBox, bool polygonConvex)
        {
            // Bounding boxes apart (or only touching): no shared area.
            if (minX + size <= polygonBox.MinX + Eps || polygonBox.MaxX <= minX + Eps || minY + size <= polygonBox.MinY + Eps || polygonBox.MaxY <= minY + Eps)
                return false;
            var square = SquareCorners;
            square[0] = new Vec2(minX, minY);
            square[1] = new Vec2(minX + size, minY);
            square[2] = new Vec2(minX + size, minY + size);
            square[3] = new Vec2(minX, minY + size);
            if (polygonConvex)
                return !Separated(square, polygon) && !Separated(polygon, square);
            for (int i = 0, j = square.Length - 1; i < square.Length; j = i++)
                for (int k = 0, l = polygon.Count - 1; k < polygon.Count; l = k++)
                    if (SegmentsCross(square[j], square[i], polygon[l], polygon[k]))
                        return true;
            return AnyStrictlyInside(square, polygon) || AnyStrictlyInside(polygon, square);
        }

        /// <summary>The axis-aligned box round a polygon.</summary>
        public static (double MinX, double MinY, double MaxX, double MaxY) BoxOf(IReadOnlyList<Vec2> polygon)
        {
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            for (int i = 0; i < polygon.Count; i++)
                (minX, minY, maxX, maxY) = (Math.Min(minX, polygon[i].X), Math.Min(minY, polygon[i].Y), Math.Max(maxX, polygon[i].X), Math.Max(maxY, polygon[i].Y));
            return (minX, minY, maxX, maxY);
        }

        [ThreadStatic] static Vec2[]? _squareCorners;
        static Vec2[] SquareCorners => _squareCorners ??= new Vec2[4];

        static bool OnEdge(IReadOnlyList<Vec2> polygon, Vec2 p)
        {
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                var a = polygon[j];
                var ab = polygon[i] - a;
                double length = ab.Length;
                if (length < Eps)
                    continue;
                var ap = p - a;
                double along = (ap.X * ab.X + ap.Y * ab.Y) / (length * length);
                if (along >= -Eps && along <= 1 + Eps && Math.Abs(Vec2.Cross(ab, ap)) / length < 1e-7)
                    return true;
            }
            return false;
        }

        static Vec2 Centroid(IReadOnlyList<Vec2> polygon)
        {
            var sum = new Vec2(0, 0);
            for (int i = 0; i < polygon.Count; i++)
                sum += polygon[i];
            return sum * (1.0 / polygon.Count);
        }
    }
}
