using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace Pulsar4X.Ships.Layout;

// Coordinate convention for everything in Pulsar4X.Ships.Layout:
// a top-down plan view of the ship, in metres.
//   +X = fore (the nose), -X = aft.
//   +Y = port, -Y = starboard.
// Ships are treated as roughly 4-way symmetric: there is no "up" in space, so the plan view is the only view.
// With +X right and +Y up this is the usual right-handed frame, so counter-clockwise polygons have positive area.
// A ShipLayout is saved with its ShipDesign, so the values below save only what they are built from: derived properties
// are [JsonIgnore] (RectM.MirroredY would otherwise recurse for ever).

/// <summary>
/// A point or a direction in the plan view, in metres. +X is fore, +Y is port (see <see cref="ShipLayout"/>).
/// </summary>
public readonly record struct Vec2(double X, double Y)
{
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator *(Vec2 a, double s) => new(a.X * s, a.Y * s);

    /// <summary>Z of the 3D cross product: positive when <paramref name="b"/> lies counter-clockwise of <paramref name="a"/>.</summary>
    public static double Cross(Vec2 a, Vec2 b) => a.X * b.Y - a.Y * b.X;

    [JsonIgnore]
    public double Length => Math.Sqrt(X * X + Y * Y);
}

/// <summary>
/// An axis-aligned rectangle in the plan view, stored as a centre and a size.
/// <see cref="Length"/> is the extent along X (fore-aft), <see cref="Width"/> the extent along Y (port-starboard). Metres.
/// </summary>
public readonly record struct RectM(Vec2 Centre, double Length, double Width)
{
    public RectM(double centreX, double centreY, double length, double width)
        : this(new Vec2(centreX, centreY), length, width) { }

    [JsonIgnore] public double MinX => Centre.X - Length / 2;
    [JsonIgnore] public double MaxX => Centre.X + Length / 2;
    [JsonIgnore] public double MinY => Centre.Y - Width / 2;
    [JsonIgnore] public double MaxY => Centre.Y + Width / 2;
    [JsonIgnore] public double Area => Length * Width;

    public static RectM FromMinMax(double minX, double minY, double maxX, double maxY)
        => new(new Vec2((minX + maxX) / 2, (minY + maxY) / 2), maxX - minX, maxY - minY);

    /// <summary>The same rectangle reflected across the centreline (Y -> -Y): port becomes starboard.</summary>
    [JsonIgnore]
    public RectM MirroredY => new(new Vec2(Centre.X, -Centre.Y), Length, Width);

    public RectM Union(RectM other)
        => FromMinMax(Math.Min(MinX, other.MinX), Math.Min(MinY, other.MinY), Math.Max(MaxX, other.MaxX), Math.Max(MaxY, other.MaxY));

    /// <summary>The rectangle grown by <paramref name="margin"/> on every side.</summary>
    public RectM Expanded(double margin) => new(Centre, Length + 2 * margin, Width + 2 * margin);

    /// <summary>Area shared with <paramref name="other"/>; zero when they only touch.</summary>
    public double OverlapArea(RectM other)
    {
        double dx = Math.Min(MaxX, other.MaxX) - Math.Max(MinX, other.MinX);
        double dy = Math.Min(MaxY, other.MaxY) - Math.Max(MinY, other.MinY);
        return dx > 0 && dy > 0 ? dx * dy : 0;
    }

    /// <summary>Shortest distance between the two rectangles; zero when they touch or overlap.</summary>
    public double DistanceTo(RectM other)
    {
        double gapX = Math.Max(0, Math.Max(MinX, other.MinX) - Math.Min(MaxX, other.MaxX));
        double gapY = Math.Max(0, Math.Max(MinY, other.MinY) - Math.Min(MaxY, other.MaxY));
        return Math.Sqrt(gapX * gapX + gapY * gapY);
    }

    /// <summary>
    /// Centre and size only. The record's own ToString would print <see cref="MirroredY"/>, which is a RectM too, and so
    /// on for ever.
    /// </summary>
    public override string ToString() => $"RectM {{ Centre = {Centre}, Length = {Length}, Width = {Width} }}";

    /// <summary>The four corners, counter-clockwise from aft-starboard.</summary>
    public Vec2[] Corners() => new[]
    {
        new Vec2(MinX, MinY), new Vec2(MaxX, MinY), new Vec2(MaxX, MaxY), new Vec2(MinX, MaxY),
    };
}

/// <summary>
/// A closed polygon in the plan view, as an ordered vertex list (the last vertex joins the first). Metres.
/// The constructor stores the vertices counter-clockwise (positive area), reversing them if needed.
/// The polygon may be concave (the armour contour is) as long as it is simple (its edges do not cross).
/// </summary>
public sealed class Polygon2 : IEquatable<Polygon2>
{
    private readonly Vec2[] _vertices;

    [JsonConstructor]
    public Polygon2(IEnumerable<Vec2> vertices)
    {
        var list = vertices.ToArray();
        if (list.Length < 3)
            throw new ArgumentException("A polygon needs at least three vertices.", nameof(vertices));
        if (SignedArea(list) < 0)
            Array.Reverse(list);
        _vertices = list;
    }

    public IReadOnlyList<Vec2> Vertices => _vertices;

    [JsonIgnore]
    public double Area => Math.Abs(SignedArea(_vertices));

    [JsonIgnore]
    public RectM Bounds
        => RectM.FromMinMax(_vertices.Min(v => v.X), _vertices.Min(v => v.Y), _vertices.Max(v => v.X), _vertices.Max(v => v.Y));

    public static Polygon2 FromRect(RectM rect) => new(rect.Corners());

    public bool IsConvex()
    {
        int n = _vertices.Length;
        for (int i = 0; i < n; i++)
        {
            var a = _vertices[i];
            var b = _vertices[(i + 1) % n];
            var c = _vertices[(i + 2) % n];
            if (Vec2.Cross(b - a, c - b) < -1e-9)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Distance from <paramref name="point"/> to the boundary of this polygon: positive inside, negative outside, zero on it.
    /// </summary>
    public double SignedDistanceInside(Vec2 point)
    {
        double best = double.PositiveInfinity;
        bool inside = false;
        int n = _vertices.Length;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var a = _vertices[j];
            var b = _vertices[i];
            best = Math.Min(best, DistanceToSegment(point, a, b));
            // Even-odd crossing test along +X.
            if ((a.Y > point.Y) != (b.Y > point.Y) && point.X < a.X + (point.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X))
                inside = !inside;
        }
        return inside ? best : -best;
    }

    static double DistanceToSegment(Vec2 p, Vec2 a, Vec2 b)
    {
        var ab = b - a;
        double len2 = ab.X * ab.X + ab.Y * ab.Y;
        double t = len2 > 0 ? Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / len2, 0, 1) : 0;
        return (p - (a + ab * t)).Length;
    }

    /// <summary>Area of <paramref name="rect"/> that lies inside this polygon.</summary>
    public double IntersectionArea(RectM rect) => Math.Abs(SignedArea(Clip(_vertices, rect.Corners())));

    /// <summary>Area shared with <paramref name="other"/>. At least one of the two must be convex.</summary>
    public double IntersectionArea(Polygon2 other)
        => Math.Abs(SignedArea(other.IsConvex() ? Clip(_vertices, other._vertices) : Clip(other._vertices, _vertices)));

    /// <summary>Bounding box of the part of this polygon inside <paramref name="rect"/>, or null when they do not overlap.</summary>
    public RectM? ClippedBounds(RectM rect)
    {
        var points = Clip(_vertices, rect.Corners());
        if (points.Count < 3)
            return null;
        return RectM.FromMinMax(points.Min(v => v.X), points.Min(v => v.Y), points.Max(v => v.X), points.Max(v => v.Y));
    }

    public static double SignedArea(IReadOnlyList<Vec2> vertices)
    {
        double sum = 0;
        int n = vertices.Count;
        for (int i = 0; i < n; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % n];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return sum / 2;
    }

    /// <summary>
    /// Sutherland-Hodgman: the part of <paramref name="subject"/> inside the convex, counter-clockwise <paramref name="clip"/>.
    /// The subject may be concave: where it leaves the clip and comes back the result has zero-width seams, which add no area.
    /// </summary>
    private static List<Vec2> Clip(IReadOnlyList<Vec2> subject, IReadOnlyList<Vec2> clip)
    {
        var output = new List<Vec2>(subject);
        if (Math.Abs(SignedArea(clip)) <= 1e-12)
            return new List<Vec2>();
        int n = clip.Count;
        for (int i = 0; i < n && output.Count > 0; i++)
        {
            var a = clip[i];
            var b = clip[(i + 1) % n];
            var edge = b - a;
            var input = output;
            output = new List<Vec2>(input.Count + 2);
            for (int j = 0; j < input.Count; j++)
            {
                var cur = input[j];
                var prev = input[(j + input.Count - 1) % input.Count];
                double dCur = Vec2.Cross(edge, cur - a);
                double dPrev = Vec2.Cross(edge, prev - a);
                if (dCur >= 0)
                {
                    if (dPrev < 0)
                        output.Add(prev + (cur - prev) * (dPrev / (dPrev - dCur)));
                    output.Add(cur);
                }
                else if (dPrev >= 0)
                {
                    output.Add(prev + (cur - prev) * (dPrev / (dPrev - dCur)));
                }
            }
        }
        return output;
    }

    public bool Equals(Polygon2? other)
        => other is not null && _vertices.SequenceEqual(other._vertices);

    public override bool Equals(object? obj) => Equals(obj as Polygon2);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var v in _vertices)
            hash.Add(v);
        return hash.ToHashCode();
    }
}
