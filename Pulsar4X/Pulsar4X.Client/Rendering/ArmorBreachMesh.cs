using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The map's drawing of a hole in a ship's armour: a jagged cavity biting inward from the hull edge for a breached plate, a
    /// shallower scuff for a chipped one. Triangles in the ship frame (+X nose, +Y port, metres) with a per-vertex rim weight, built
    /// once per damaged plate. The same segment always gives the same shape. Pure geometry, no SDL, so it is unit-testable; the
    /// ship icon turns it into screen vertices. <see cref="TrimRuns"/> splits the hull outline round the damage.
    /// </summary>
    public sealed class ArmorBreachMesh
    {
        /// <summary>A breach bites in this fraction of its plate's length (before the clamps).</summary>
        public const double DepthPerLength = 0.45;

        /// <summary>The shallowest a full breach is, metres, so a short plate still reads as a hole.</summary>
        public const double MinDepthM = 0.04;

        /// <summary>A breach never bites deeper than this fraction of the hull width, so it cannot cut across the ship.</summary>
        public const double MaxHullWidthFraction = 0.2;

        /// <summary>A chipped plate's scuff is this fraction of a full breach's depth at most.</summary>
        public const double ScuffDepthFraction = 0.4;

        /// <summary>Trim brightness over a chipped plate runs from here (health 0) to <see cref="ChippedTrimMax"/> (health 1).</summary>
        public const double ChippedTrimMin = 0.25;
        public const double ChippedTrimMax = 0.75;

        /// <summary>The fewest and most points along a notch's jagged edge.</summary>
        public const int MinPoints = 3, MaxPoints = 9;

        /// <summary>Vertex positions, flat x,y metres.</summary>
        public double[] Positions { get; }

        /// <summary>0 for a vertex on the hull edge, 1 for one on the notch's inner edge (the rim).</summary>
        public double[] Rim { get; }

        /// <summary>Three vertex indices per triangle.</summary>
        public int[] Indices { get; }

        /// <summary>The notch's inner edge as a polyline from one end of the plate to the other, flat x,y metres.</summary>
        public double[] RimLine { get; }

        /// <summary>True for a full breach (health 0), false for a chipped plate.</summary>
        public bool Breached { get; }

        public float Health { get; }

        /// <summary>How deep the notch bites at its deepest, metres.</summary>
        public double DepthM { get; }

        /// <summary>How opaque the cavity is drawn, 0..1.</summary>
        public double Opacity => OpacityOf(Health);

        public int VertexCount => Rim.Length;

        ArmorBreachMesh(double[] positions, double[] rim, int[] indices, double[] rimLine, bool breached, float health, double depth)
        {
            Positions = positions;
            Rim = rim;
            Indices = indices;
            RimLine = rimLine;
            Breached = breached;
            Health = health;
            DepthM = depth;
        }

        /// <summary>
        /// How deep a plate of this length and health bites, metres: 0 for an intact plate (health 1 or more, or not a number) or a
        /// plate with no length; for a breach 0.45 of the length, between <see cref="MinDepthM"/> and a fifth of the hull width; for a
        /// chipped plate a fraction of that which grows as the health falls.
        /// </summary>
        public static double DepthOf(double lengthM, float health, double hullWidthM)
        {
            if (!(lengthM > 0) || !double.IsFinite(lengthM) || float.IsNaN(health) || health >= 1f)
                return 0;
            double full = Math.Max(DepthPerLength * lengthM, MinDepthM);
            if (hullWidthM > 0 && double.IsFinite(hullWidthM))
                full = Math.Min(full, MaxHullWidthFraction * hullWidthM);
            if (health <= 0f)
                return full;
            return full * ScuffDepthFraction * (0.25 + 0.75 * (1 - health));
        }

        /// <summary>How opaque a plate's cavity is, 0..1: nearly solid for a breach, fainter the healthier a chipped plate is.</summary>
        public static double OpacityOf(float health)
        {
            if (float.IsNaN(health) || health >= 1f)
                return 0;
            return health <= 0f ? 0.96 : 0.25 + 0.5 * (1 - health);
        }

        /// <summary>How bright the hull trim stays over a plate: 0 over a breach, <see cref="ChippedTrimMin"/> to <see cref="ChippedTrimMax"/> over a chipped plate, 1 when intact.</summary>
        public static double TrimBrightness(float health)
        {
            if (float.IsNaN(health) || health >= 1f)
                return 1;
            if (health <= 0f)
                return 0;
            return ChippedTrimMin + (ChippedTrimMax - ChippedTrimMin) * health;
        }

        /// <summary>
        /// The notch for a damaged plate, or null when the plate is intact or has no length. It bites to the left of the segment (the
        /// ship's inside, as the outline runs counter-clockwise), its depth from <see cref="DepthOf"/> and its edge jagged from a hash of
        /// the segment's own coordinates. <paramref name="hullWidthM"/> caps the depth; 0 for no cap.
        /// </summary>
        public static ArmorBreachMesh? Build(ArmorBreachSegment segment, double hullWidthM = 0)
        {
            double dx = segment.X1 - segment.X0, dy = segment.Y1 - segment.Y0;
            double length = Math.Sqrt(dx * dx + dy * dy);
            double depth = DepthOf(length, segment.Health, hullWidthM);
            if (!(depth > 0))
                return null;
            double ux = dx / length, uy = dy / length;
            double nx = -uy, ny = ux;   // inward: left of a counter-clockwise edge
            bool breached = segment.Health <= 0f;

            int interior = Math.Clamp((int)Math.Ceiling(length / Math.Max(depth * 0.7, 1e-9)), MinPoints, MaxPoints);
            uint rng = Seed(segment);
            // Profile points 0..interior+1 (the two ends on the hull edge), then the interior baseline points on the hull edge.
            int count = interior + 2;
            var positions = new double[(count + interior) * 2];
            var rim = new double[count + interior];
            for (int k = 0; k < count; k++)
            {
                double t = (double)k / (count - 1);
                double d = 0;
                if (k > 0 && k < count - 1)
                {
                    rng = Next(rng);
                    double jag = 0.55 + 0.45 * ((rng >> 8) & 0xFFFF) / 65535.0;
                    d = depth * Math.Pow(Math.Sin(Math.PI * t), 0.6) * jag;
                }
                positions[2 * k] = segment.X0 + dx * t + nx * d;
                positions[2 * k + 1] = segment.Y0 + dy * t + ny * d;
                rim[k] = k > 0 && k < count - 1 ? 1 : 0;
            }
            for (int k = 1; k <= interior; k++)
            {
                double t = (double)k / (count - 1);
                int at = count + k - 1;
                positions[2 * at] = segment.X0 + dx * t;
                positions[2 * at + 1] = segment.Y0 + dy * t;
            }

            // One quad per gap between profile points, from the hull edge up to the profile; the two end gaps are single triangles.
            var indices = new List<int>();
            for (int k = 0; k + 1 < count; k++)
            {
                int lowLeft = k == 0 ? 0 : count + k - 1;
                int lowRight = k + 1 == count - 1 ? count - 1 : count + k;
                int topLeft = k, topRight = k + 1;
                if (lowRight != topRight)
                {
                    indices.Add(lowLeft); indices.Add(lowRight); indices.Add(topRight);
                }
                if (lowLeft != topLeft)
                {
                    indices.Add(lowLeft); indices.Add(topRight); indices.Add(topLeft);
                }
            }
            var rimLine = new double[count * 2];
            Array.Copy(positions, rimLine, count * 2);
            return new ArmorBreachMesh(positions, rim, indices.ToArray(), rimLine, breached, segment.Health, depth);
        }

        static uint Seed(ArmorBreachSegment s)
        {
            uint h = 2166136261;
            foreach (double v in new[] { s.X0, s.Y0, s.X1, s.Y1 })
            {
                int q = (int)Math.Round(v * 1000);
                for (int b = 0; b < 4; b++)
                {
                    h ^= (uint)((q >> (8 * b)) & 0xFF);
                    h *= 16777619;
                }
            }
            return h == 0 ? 1u : h;
        }

        static uint Next(uint x)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            return x;
        }

        /// <summary>One stretch of the hull trim to draw: an open polyline (flat x,y metres; closed when it runs all the way round) and how bright it is, 0..1.</summary>
        public readonly record struct TrimRun(double[] Points, double Brightness);

        const double OnEdgeTolM = 1e-5;
        const double ParamEps = 1e-9;

        /// <summary>
        /// The hull outline (flat x,y, closed or not) cut into runs to draw as trim: full brightness where the plates are intact, dimmed
        /// over chipped ones (<see cref="TrimBrightness"/>), and no run at all over a breach, so the outline opens at the hole. A segment
        /// that does not lie on an outline edge changes nothing. With no damaged segments the result is one run, the whole outline.
        /// </summary>
        public static List<TrimRun> TrimRuns(double[] hull, IReadOnlyList<ArmorBreachSegment>? breaches)
        {
            var runs = new List<TrimRun>();
            int n = hull.Length / 2;
            if (n > 1 && hull[0] == hull[2 * n - 2] && hull[1] == hull[2 * n - 1])
                n--;
            if (n < 2)
                return runs;

            // The outline's pieces in order, each with its brightness.
            var pieces = new List<(double x0, double y0, double x1, double y1, double b)>();
            for (int i = 0; i < n; i++)
            {
                double px = hull[2 * i], py = hull[2 * i + 1];
                int j = (i + 1) % n;
                double qx = hull[2 * j], qy = hull[2 * j + 1];
                var spans = new List<(double t0, double t1, double b)>();
                if (breaches != null)
                    foreach (var s in breaches)
                    {
                        double b = TrimBrightness(s.Health);
                        if (b >= 1)
                            continue;
                        if (ParamOnEdge(px, py, qx, qy, s.X0, s.Y0) is not { } ta || ParamOnEdge(px, py, qx, qy, s.X1, s.Y1) is not { } tb)
                            continue;
                        spans.Add((Math.Min(ta, tb), Math.Max(ta, tb), b));
                    }
                spans.Sort((a, c) => a.t0.CompareTo(c.t0));
                double cursor = 0;
                foreach (var (t0, t1, b) in spans)
                {
                    if (t0 < cursor - ParamEps || t1 - t0 <= ParamEps)
                        continue;
                    if (t0 - cursor > ParamEps)
                        pieces.Add((Lerp(px, qx, cursor), Lerp(py, qy, cursor), Lerp(px, qx, t0), Lerp(py, qy, t0), 1));
                    pieces.Add((Lerp(px, qx, t0), Lerp(py, qy, t0), Lerp(px, qx, t1), Lerp(py, qy, t1), b));
                    cursor = t1;
                }
                if (1 - cursor > ParamEps)
                    pieces.Add((Lerp(px, qx, cursor), Lerp(py, qy, cursor), qx, qy, 1));
            }

            // Join neighbouring pieces of one brightness into polylines.
            var current = new List<double>();
            double currentB = -1;
            foreach (var (x0, y0, x1, y1, b) in pieces)
            {
                if (b <= 0)
                {
                    Flush();
                    continue;
                }
                if (current.Count > 0 && b != currentB)
                    Flush();
                if (current.Count == 0)
                {
                    current.Add(x0); current.Add(y0);
                    currentB = b;
                }
                current.Add(x1); current.Add(y1);
            }
            Flush();

            // Round the closure the last run may continue into the first.
            if (runs.Count >= 2 && runs[0].Brightness == runs[^1].Brightness && Pieces0Joins(pieces))
            {
                var first = runs[0];
                var last = runs[^1];
                var joined = new double[last.Points.Length + first.Points.Length - 2];
                Array.Copy(last.Points, joined, last.Points.Length);
                Array.Copy(first.Points, 2, joined, last.Points.Length, first.Points.Length - 2);
                runs.RemoveAt(runs.Count - 1);
                runs[0] = new TrimRun(joined, first.Brightness);
            }
            return runs;

            void Flush()
            {
                if (current.Count >= 4)
                    runs.Add(new TrimRun(current.ToArray(), currentB));
                current.Clear();
                currentB = -1;
            }
        }

        // The last piece ends where the first begins (always so for a closed outline) and neither is a gap.
        static bool Pieces0Joins(List<(double x0, double y0, double x1, double y1, double b)> pieces)
            => pieces.Count > 1 && pieces[0].b > 0 && pieces[^1].b > 0 && pieces[0].x0 == pieces[^1].x1 && pieces[0].y0 == pieces[^1].y1;

        static double Lerp(double a, double b, double t) => a + (b - a) * t;

        // Where along the edge p to q a point lies (0 at p, 1 at q), or null when it is off the edge.
        static double? ParamOnEdge(double px, double py, double qx, double qy, double x, double y)
        {
            double ex = qx - px, ey = qy - py;
            double len2 = ex * ex + ey * ey;
            if (!(len2 > 0))
                return null;
            double t = ((x - px) * ex + (y - py) * ey) / len2;
            double len = Math.Sqrt(len2);
            double off = Math.Abs((x - px) * ey - (y - py) * ex) / len;
            if (off > OnEdgeTolM || t < -OnEdgeTolM / len || t > 1 + OnEdgeTolM / len)
                return null;
            return Math.Clamp(t, 0, 1);
        }
    }

    /// <summary>The colours of a hull breach and its scorching, bytes.</summary>
    public static class ArmorBreachShading
    {
        /// <summary>The cavity's open-space black (#080a0e).</summary>
        public static readonly (byte r, byte g, byte b) Cavity = (8, 10, 14);

        /// <summary>The charred rim of a full breach: dark, warm grey.</summary>
        public static readonly (byte r, byte g, byte b) CharredRim = (74, 48, 34);

        /// <summary>A scuff on a chipped plate: burnt brown-black.</summary>
        public static readonly (byte r, byte g, byte b) Scorch = (34, 24, 18);

        /// <summary>The colour of a notch vertex: the cavity black on the hull edge, easing towards the rim tint on the notch's inner edge.</summary>
        public static (byte r, byte g, byte b) Colour(bool breached, double rim)
        {
            var from = breached ? Cavity : Scorch;
            var to = breached ? (CharredRim.r / 3, CharredRim.g / 3, CharredRim.b / 3) : (Scorch.r + 14, Scorch.g + 8, Scorch.b + 4);
            double t = Math.Clamp(rim, 0, 1);
            return ((byte)Math.Clamp(from.Item1 + (to.Item1 - from.Item1) * t, 0, 255),
                    (byte)Math.Clamp(from.Item2 + (to.Item2 - from.Item2) * t, 0, 255),
                    (byte)Math.Clamp(from.Item3 + (to.Item3 - from.Item3) * t, 0, 255));
        }
    }
}
