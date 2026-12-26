using System;
using System.Collections.Generic;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A filled, shaded hull for the map's true-scale ship drawing, in the ship frame (+X nose, +Y port, metres): triangles over
    /// the hull outline with a brightness per vertex (0..1) that makes the hull read as a lit cylinder seen from above.
    /// Pure geometry, no SDL, so it is unit-testable; the ship icon turns it into screen vertices each frame.
    /// </summary>
    public sealed class HullMesh
    {
        /// <summary>Vertex positions as flat x,y metres.</summary>
        public double[] Positions { get; }

        /// <summary>Brightness of each vertex, 0..1 (see <see cref="HullShading.Brightness"/>).</summary>
        public double[] Shade { get; }

        /// <summary>Three vertex indices per triangle.</summary>
        public int[] Indices { get; }

        /// <summary>True when the hull was cut into cross-section strips; false when it fell back to ear clipping.</summary>
        public bool Strips { get; }

        public HullMesh(double[] positions, double[] shade, int[] indices, bool strips)
        {
            Positions = positions;
            Shade = shade;
            Indices = indices;
            Strips = strips;
        }

        public int VertexCount => Shade.Length;

        /// <summary>
        /// Across-hull fractions (0 starboard edge, 1 port edge) where the strips meet: the edge, the lower flank, the centre,
        /// the highlight a little to port of it, the upper flank and the other edge.
        /// </summary>
        public static readonly double[] StripFractions = { 0, 0.22, 0.5, 0.5 + HullShading.HighlightT / 2, 0.82, 1 };

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<double[], HullMesh> Cache = new();

        /// <summary>The mesh of a hull outline, built once per outline array (every ship of a design shares the array).</summary>
        public static HullMesh For(double[] outline) => Cache.GetValue(outline, Build);

        /// <summary>
        /// Builds the mesh of a simple polygon (flat x,y, closed or not). The hull is cut at each vertex X into slabs; within a slab
        /// one bottom and one top edge bound it, and it is split across into <see cref="StripFractions"/> strips shaded by where they
        /// lie across that cross-section. A slab whose cross-section is not one span (a notch, a fork) makes the whole hull fall back
        /// to ear clipping, shaded by Y across the full width.
        /// </summary>
        public static HullMesh Build(double[] outline)
        {
            var poly = Polygon.Open(outline);
            return BuildStrips(poly) ?? BuildEarClipped(poly);
        }

        static HullMesh? BuildStrips(double[] poly)
        {
            int n = poly.Length / 2;
            if (n < 3)
                return null;
            var stations = new List<double>(n);
            for (int i = 0; i < n; i++)
                stations.Add(poly[2 * i]);
            stations.Sort();
            double span = stations[^1] - stations[0];
            if (!(span > 0))
                return null;
            double eps = span * 1e-9;
            var xs = new List<double> { stations[0] };
            foreach (var x in stations)
                if (x - xs[^1] > eps)
                    xs.Add(x);

            int k = StripFractions.Length;
            var positions = new List<double>();
            var shade = new List<double>();
            var indices = new List<int>();
            for (int s = 0; s + 1 < xs.Count; s++)
            {
                double x0 = xs[s], x1 = xs[s + 1];
                var edges = Polygon.EdgesAcross(poly, (x0 + x1) / 2);
                if (edges.Count != 2)
                    return null;
                int bottom = edges[0].y <= edges[1].y ? edges[0].edge : edges[1].edge;
                int top = edges[0].y <= edges[1].y ? edges[1].edge : edges[0].edge;
                double b0 = Polygon.EdgeY(poly, bottom, x0), b1 = Polygon.EdgeY(poly, bottom, x1);
                double t0 = Polygon.EdgeY(poly, top, x0), t1 = Polygon.EdgeY(poly, top, x1);

                int start = shade.Count;
                foreach (var (x, lo, hi) in new[] { (x0, b0, t0), (x1, b1, t1) })
                {
                    foreach (var f in StripFractions)
                    {
                        positions.Add(x);
                        positions.Add(lo + f * (hi - lo));
                        shade.Add(HullShading.Brightness(2 * f - 1));
                    }
                }
                for (int j = 0; j + 1 < k; j++)
                {
                    int a = start + j, b = start + j + 1, c = start + k + j, d = start + k + j + 1;
                    AddTriangle(positions, indices, a, c, b);
                    AddTriangle(positions, indices, b, c, d);
                }
            }
            if (indices.Count == 0)
                return null;
            return new HullMesh(positions.ToArray(), shade.ToArray(), indices.ToArray(), true);
        }

        static HullMesh BuildEarClipped(double[] poly)
        {
            var indices = Polygon.Triangulate(poly);
            var (_, minY, _, maxY) = Polygon.Bounds(poly);
            double mid = (minY + maxY) / 2, half = Math.Max((maxY - minY) / 2, 1e-9);
            int n = poly.Length / 2;
            var shade = new double[n];
            for (int i = 0; i < n; i++)
                shade[i] = HullShading.Brightness((poly[2 * i + 1] - mid) / half);
            return new HullMesh(poly, shade, indices, false);
        }

        // Adds the triangle unless it has (next to) no area, as where a strip runs into a pointed nose.
        static void AddTriangle(List<double> p, List<int> indices, int a, int b, int c)
        {
            double area = (p[2 * b] - p[2 * a]) * (p[2 * c + 1] - p[2 * a + 1]) - (p[2 * c] - p[2 * a]) * (p[2 * b + 1] - p[2 * a + 1]);
            if (Math.Abs(area) < 1e-12)
                return;
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }
    }

    /// <summary>The hull's colours: a lit cylinder in dark steel grey, with a hint of the owner's tint.</summary>
    public static class HullShading
    {
        /// <summary>Across-hull position (-1 starboard edge, 1 port edge) of the brightest line: the key light is a little to port.</summary>
        public const double HighlightT = 0.25;

        /// <summary>Brightness that is not from the key light, so the edges stay visible.</summary>
        public const double Ambient = 0.32;

        /// <summary>The steel grey of the hull at full brightness.</summary>
        public static readonly (byte r, byte g, byte b) Steel = (150, 156, 166);

        /// <summary>How much of the owner's tint is mixed into the steel.</summary>
        public const double TintMix = 0.12;

        /// <summary>
        /// Brightness 0..1 at across-hull position <paramref name="t"/> (-1..1). The surface of a cylinder seen from above has its
        /// normal at (t, sqrt(1 - t^2)) across and up; it is lit by a key light tilted to <see cref="HighlightT"/>, so the
        /// brightness is a smooth cosine that peaks there and falls off towards both edges.
        /// </summary>
        public static double Brightness(double t)
        {
            t = Math.Clamp(t, -1, 1);
            double up = Math.Sqrt(1 - t * t);
            double lightUp = Math.Sqrt(1 - HighlightT * HighlightT);
            double lambert = Math.Max(0, t * HighlightT + up * lightUp);
            return Ambient + (1 - Ambient) * lambert;
        }

        /// <summary>The hull colour at <paramref name="brightness"/>: steel with a little of the tint, darkened.</summary>
        public static (float r, float g, float b) Colour(double brightness, (byte r, byte g, byte b) tint)
        {
            double r = (Steel.r + (tint.r - Steel.r) * TintMix) * brightness / 255;
            double g = (Steel.g + (tint.g - Steel.g) * TintMix) * brightness / 255;
            double b = (Steel.b + (tint.b - Steel.b) * TintMix) * brightness / 255;
            return ((float)Math.Clamp(r, 0, 1), (float)Math.Clamp(g, 0, 1), (float)Math.Clamp(b, 0, 1));
        }
    }

    /// <summary>The faint seams drawn over the hull fill once a ship is big enough on screen: a dorsal spine and a few ribs.</summary>
    public static class HullDetail
    {
        /// <summary>The seams start to show at this many pixels of ship length, and are fully in by <see cref="FullPx"/>.</summary>
        public const double StartPx = 24;
        public const double FullPx = 48;

        /// <summary>How strongly the seams show, 0..1, for a ship <paramref name="lengthPx"/> long on screen: a smoothstep from StartPx to FullPx.</summary>
        public static double Blend(double lengthPx)
        {
            if (!double.IsFinite(lengthPx))
                return 0;
            double t = Math.Clamp((lengthPx - StartPx) / (FullPx - StartPx), 0, 1);
            return t * t * (3 - 2 * t);
        }

        /// <summary>How many ribs a ship <paramref name="lengthPx"/> long on screen gets: 3, one more per 80 px past 48, at most 6.</summary>
        public static int RibCount(double lengthPx)
            => double.IsFinite(lengthPx) ? Math.Clamp(3 + (int)Math.Floor((lengthPx - FullPx) / 80), 3, 6) : 3;

        /// <summary>The spine: the pieces of the line along the hull's middle (the midpoint of its Y extent) that lie inside it, as x0,y,x1,y quads.</summary>
        public static List<double> Spine(double[] outline)
        {
            var poly = Polygon.Open(outline);
            var (_, minY, _, maxY) = Polygon.Bounds(poly);
            double y = (minY + maxY) / 2;
            var segments = new List<double>();
            var xs = Polygon.CrossingsAlongY(poly, y);
            for (int i = 0; i + 1 < xs.Count; i += 2)
                segments.AddRange(new[] { xs[i], y, xs[i + 1], y });
            return segments;
        }

        /// <summary>
        /// <paramref name="count"/> ribs evenly spaced along the hull, each the pieces of the line across it at that X that lie
        /// inside it (from yMin(x) to yMax(x)), as x,y0,x,y1 quads.
        /// </summary>
        public static List<double> Ribs(double[] outline, int count)
        {
            var poly = Polygon.Open(outline);
            var (minX, _, maxX, _) = Polygon.Bounds(poly);
            var segments = new List<double>();
            for (int i = 1; i <= count; i++)
            {
                double x = minX + (maxX - minX) * i / (count + 1);
                var ys = Polygon.CrossingsAlongX(poly, x);
                for (int j = 0; j + 1 < ys.Count; j += 2)
                    segments.AddRange(new[] { x, ys[j], x, ys[j + 1] });
            }
            return segments;
        }
    }

    /// <summary>Small polygon helpers on flat x,y arrays (no SDL).</summary>
    public static class Polygon
    {
        /// <summary>The polygon without a closing point that repeats the first.</summary>
        public static double[] Open(double[] flat)
        {
            int n = flat.Length / 2;
            if (n > 1 && flat[0] == flat[2 * n - 2] && flat[1] == flat[2 * n - 1])
                return flat[..(2 * n - 2)];
            return flat.Length % 2 == 0 ? flat : flat[..(2 * n)];
        }

        public static (double minX, double minY, double maxX, double maxY) Bounds(double[] poly)
        {
            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            for (int i = 0; i + 1 < poly.Length; i += 2)
            {
                minX = Math.Min(minX, poly[i]);
                maxX = Math.Max(maxX, poly[i]);
                minY = Math.Min(minY, poly[i + 1]);
                maxY = Math.Max(maxY, poly[i + 1]);
            }
            return (minX, minY, maxX, maxY);
        }

        /// <summary>Twice the signed area: positive when counter-clockwise.</summary>
        public static double SignedArea2(double[] poly)
        {
            int n = poly.Length / 2;
            double a = 0;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                a += poly[2 * i] * poly[2 * j + 1] - poly[2 * j] * poly[2 * i + 1];
            }
            return a;
        }

        /// <summary>The edges (index of their first vertex) that cross the vertical line at <paramref name="x"/>, with their Y there, sorted by Y.</summary>
        public static List<(int edge, double y)> EdgesAcross(double[] poly, double x)
        {
            int n = poly.Length / 2;
            var list = new List<(int, double)>();
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                double xa = poly[2 * i], xb = poly[2 * j];
                if ((xa > x) == (xb > x))
                    continue;
                list.Add((i, EdgeY(poly, i, x)));
            }
            list.Sort((a, b) => a.Item2.CompareTo(b.Item2));
            return list;
        }

        /// <summary>The Y of edge <paramref name="edge"/> (from vertex edge to the next) at <paramref name="x"/>, on its line.</summary>
        public static double EdgeY(double[] poly, int edge, double x)
        {
            int n = poly.Length / 2;
            int j = (edge + 1) % n;
            double xa = poly[2 * edge], ya = poly[2 * edge + 1], xb = poly[2 * j], yb = poly[2 * j + 1];
            if (xb == xa)
                return Math.Min(ya, yb);
            return ya + (x - xa) / (xb - xa) * (yb - ya);
        }

        /// <summary>The Ys where the vertical line at <paramref name="x"/> crosses the outline, sorted (pairs bound the inside).</summary>
        public static List<double> CrossingsAlongX(double[] poly, double x)
        {
            var edges = EdgesAcross(poly, x);
            var ys = new List<double>(edges.Count);
            foreach (var (_, y) in edges)
                ys.Add(y);
            return ys;
        }

        /// <summary>The Xs where the horizontal line at <paramref name="y"/> crosses the outline, sorted (pairs bound the inside).</summary>
        public static List<double> CrossingsAlongY(double[] poly, double y)
        {
            int n = poly.Length / 2;
            var xs = new List<double>();
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                double ya = poly[2 * i + 1], yb = poly[2 * j + 1];
                if ((ya > y) == (yb > y))
                    continue;
                double xa = poly[2 * i], xb = poly[2 * j];
                xs.Add(xa + (y - ya) / (yb - ya) * (xb - xa));
            }
            xs.Sort();
            return xs;
        }

        /// <summary>
        /// Ear-clipping triangulation of a simple polygon (flat x,y, not closed, either winding): three vertex indices per
        /// triangle. A polygon that is not simple still gets a triangle fan for what is left, so it never fails.
        /// </summary>
        public static int[] Triangulate(double[] poly)
        {
            int n = poly.Length / 2;
            if (n < 3)
                return Array.Empty<int>();
            var remaining = new List<int>(n);
            for (int i = 0; i < n; i++)
                remaining.Add(i);
            double winding = SignedArea2(poly) >= 0 ? 1 : -1;
            var result = new List<int>((n - 2) * 3);
            int guard = 0;
            while (remaining.Count > 3 && guard < n * n)
            {
                guard++;
                bool clipped = false;
                for (int k = 0; k < remaining.Count; k++)
                {
                    int a = remaining[(k + remaining.Count - 1) % remaining.Count], b = remaining[k], c = remaining[(k + 1) % remaining.Count];
                    double cross = Cross(poly, a, b, c) * winding;
                    if (cross <= 0)
                        continue;
                    bool contains = false;
                    foreach (int p in remaining)
                    {
                        if (p == a || p == b || p == c)
                            continue;
                        if (InTriangle(poly, p, a, b, c, winding))
                        {
                            contains = true;
                            break;
                        }
                    }
                    if (contains)
                        continue;
                    result.Add(a);
                    result.Add(b);
                    result.Add(c);
                    remaining.RemoveAt(k);
                    clipped = true;
                    break;
                }
                if (!clipped)
                {
                    // Not simple (or all that is left is collinear): drop a collinear vertex, else fan the rest.
                    int flat = -1;
                    for (int k = 0; k < remaining.Count && flat < 0; k++)
                    {
                        int a = remaining[(k + remaining.Count - 1) % remaining.Count], b = remaining[k], c = remaining[(k + 1) % remaining.Count];
                        if (Math.Abs(Cross(poly, a, b, c)) < 1e-12)
                            flat = k;
                    }
                    if (flat >= 0)
                    {
                        remaining.RemoveAt(flat);
                        continue;
                    }
                    for (int k = 1; k + 1 < remaining.Count; k++)
                    {
                        result.Add(remaining[0]);
                        result.Add(remaining[k]);
                        result.Add(remaining[k + 1]);
                    }
                    return result.ToArray();
                }
            }
            if (remaining.Count == 3 && Math.Abs(Cross(poly, remaining[0], remaining[1], remaining[2])) >= 1e-12)
            {
                result.Add(remaining[0]);
                result.Add(remaining[1]);
                result.Add(remaining[2]);
            }
            return result.ToArray();
        }

        static double Cross(double[] p, int a, int b, int c)
            => (p[2 * b] - p[2 * a]) * (p[2 * c + 1] - p[2 * a + 1]) - (p[2 * b + 1] - p[2 * a + 1]) * (p[2 * c] - p[2 * a]);

        static bool InTriangle(double[] p, int q, int a, int b, int c, double winding)
        {
            double Side(int u, int v) => ((p[2 * v] - p[2 * u]) * (p[2 * q + 1] - p[2 * u + 1]) - (p[2 * v + 1] - p[2 * u + 1]) * (p[2 * q] - p[2 * u])) * winding;
            return Side(a, b) >= 0 && Side(b, c) >= 0 && Side(c, a) >= 0;
        }
    }

    /// <summary>
    /// A filled, shaded external part for the map's true-scale ship drawing, in the ship frame: the part cut into strips across
    /// its own axis (the component's fore-aft line, see <see cref="Pulsar4X.Api.ExternalPartShape.AftX"/>) like the hull, so it
    /// reads as a lit cylinder round that axis, plus how near each vertex is to the part's aft end (an engine's exhaust lip).
    /// Pure geometry, no SDL.
    /// </summary>
    public sealed class PartMesh
    {
        /// <summary>Vertex positions as flat x,y metres, ship frame.</summary>
        public double[] Positions { get; }

        /// <summary>Cylinder brightness of each vertex across the part's axis, 0..1 (see <see cref="HullShading.Brightness"/>).</summary>
        public double[] Shade { get; }

        /// <summary>How near each vertex is to the part's aft end, 1 on it to 0 at <see cref="ExternalPartShading.LipDepth"/> of the part's length in.</summary>
        public double[] Lip { get; }

        /// <summary>Three vertex indices per triangle.</summary>
        public int[] Indices { get; }

        public PartMesh(double[] positions, double[] shade, double[] lip, int[] indices)
        {
            Positions = positions;
            Shade = shade;
            Lip = lip;
            Indices = indices;
        }

        public int VertexCount => Shade.Length;

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Pulsar4X.Api.ExternalPartShape, PartMesh> Cache = new();

        /// <summary>The mesh of a part, built once per part (every ship of a design shares its parts).</summary>
        public static PartMesh For(Pulsar4X.Api.ExternalPartShape part) => Cache.GetValue(part, Build);

        /// <summary>
        /// Turns the part's outline so its fore direction (against <c>AftX, AftY</c>) runs along +X, builds it like a hull
        /// (<see cref="HullMesh.Build"/>: strips across that axis, ear clipping when a cross-section is not one span) and turns it back.
        /// </summary>
        public static PartMesh Build(Pulsar4X.Api.ExternalPartShape part)
        {
            double len = Math.Sqrt(part.AftX * part.AftX + part.AftY * part.AftY);
            double fx = len > 0 ? -part.AftX / len : 1, fy = len > 0 ? -part.AftY / len : 0;
            var poly = Polygon.Open(part.PolygonM);
            var local = new double[poly.Length];
            for (int i = 0; i + 1 < poly.Length; i += 2)
            {
                local[i] = poly[i] * fx + poly[i + 1] * fy;
                local[i + 1] = -poly[i] * fy + poly[i + 1] * fx;
            }
            var mesh = HullMesh.Build(local);
            var (minX, _, maxX, _) = Polygon.Bounds(local);
            double depth = Math.Max((maxX - minX) * ExternalPartShading.LipDepth, 1e-9);
            int n = mesh.VertexCount;
            var positions = new double[2 * n];
            var lip = new double[n];
            for (int i = 0; i < n; i++)
            {
                double x = mesh.Positions[2 * i], y = mesh.Positions[2 * i + 1];
                positions[2 * i] = x * fx - y * fy;
                positions[2 * i + 1] = x * fy + y * fx;
                lip[i] = Math.Clamp(1 - (x - minX) / depth, 0, 1);
            }
            return new PartMesh(positions, mesh.Shade, lip, mesh.Indices);
        }
    }

    /// <summary>
    /// The colours of a shaded external part: its kind's fill lit as a cylinder round its axis (fully for engines, subtly for the
    /// rest), and on an engine a faint warm rim at the exhaust lip.
    /// </summary>
    public static class ExternalPartShading
    {
        /// <summary>The lip rim fades out this far in from the part's aft end, as a fraction of the part's length.</summary>
        public const double LipDepth = 0.12;

        /// <summary>The warm colour the lip of an engine blends towards.</summary>
        public static readonly (byte r, byte g, byte b) RimColour = (204, 132, 72);

        /// <summary>How much of <see cref="RimColour"/> is mixed in right at the lip.</summary>
        public const double RimMix = 0.4;

        /// <summary>How strongly a part of this kind is shaded as a cylinder, 0..1: engines fully, the others subtly.</summary>
        public static double Strength(Pulsar4X.Api.ExternalPartKind kind) => kind == Pulsar4X.Api.ExternalPartKind.Engine ? 1.0 : 0.4;

        /// <summary>
        /// Colour 0..1 of a part vertex with cylinder <paramref name="brightness"/> (0..1, <see cref="HullShading.Brightness"/>) and
        /// lip weight <paramref name="lip"/> (0..1). The fill is scaled from 0.45x at an edge to 1.3x on the highlight, eased towards 1x
        /// by <see cref="Strength"/>; an engine's lip then blends towards <see cref="RimColour"/>.
        /// </summary>
        public static (float r, float g, float b) Colour(Pulsar4X.Api.ExternalPartKind kind, double brightness, double lip)
        {
            var (r, g, b) = ExternalPartColours.Fill(kind);
            double edge = HullShading.Ambient;
            double lit = 0.45 + (1.3 - 0.45) * (Math.Clamp(brightness, edge, 1) - edge) / (1 - edge);
            double factor = 1 + Strength(kind) * (lit - 1);
            double rim = kind == Pulsar4X.Api.ExternalPartKind.Engine ? RimMix * Math.Clamp(lip, 0, 1) : 0;
            float Channel(byte fill, byte warm) => (float)Math.Clamp((fill * factor * (1 - rim) + warm * rim) / 255, 0, 1);
            return (Channel(r, RimColour.r), Channel(g, RimColour.g), Channel(b, RimColour.b));
        }
    }

    /// <summary>Colours of the external parts drawn on a true-scale ship, muted by kind.</summary>
    public static class ExternalPartColours
    {
        /// <summary>Fill colour of a part, 0..255.</summary>
        public static (byte r, byte g, byte b) Fill(Pulsar4X.Api.ExternalPartKind kind) => kind switch
        {
            Pulsar4X.Api.ExternalPartKind.Engine => (78, 68, 58),       // dark gunmetal with a bronze cast
            Pulsar4X.Api.ExternalPartKind.Weapon => (118, 112, 96),     // steel with a hint of amber
            Pulsar4X.Api.ExternalPartKind.Sensor => (92, 118, 124),     // cyan-grey
            Pulsar4X.Api.ExternalPartKind.Radiator => (104, 70, 52),    // dark copper
            Pulsar4X.Api.ExternalPartKind.Solar => (52, 64, 92),        // dark blue cells
            Pulsar4X.Api.ExternalPartKind.Antenna => (112, 114, 118),
            Pulsar4X.Api.ExternalPartKind.Tank => (206, 208, 204),      // off-white, under the livery
            Pulsar4X.Api.ExternalPartKind.Cargo => (206, 208, 204),
            Pulsar4X.Api.ExternalPartKind.Habitat => (196, 194, 186),   // white blankets
            Pulsar4X.Api.ExternalPartKind.Reactor => (124, 116, 104),   // warm steel
            Pulsar4X.Api.ExternalPartKind.Truss => (128, 134, 144),     // pale blue-grey paint
            _ => (96, 98, 104),
        };

        /// <summary>Outline colour of a part: its fill darkened, or a faint exhaust glow round an engine.</summary>
        public static (byte r, byte g, byte b) Edge(Pulsar4X.Api.ExternalPartKind kind)
        {
            if (kind == Pulsar4X.Api.ExternalPartKind.Engine)
                return (150, 96, 52);
            var (r, g, b) = Fill(kind);
            return ((byte)(r * 0.55), (byte)(g * 0.55), (byte)(b * 0.55));
        }
    }
}
