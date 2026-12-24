using System;
using Pulsar4X.Api.Surfaces;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A jump point seen close (<see cref="JumpPointLook"/>): a glowing swirl lying in the map's plane, turning into a dark globe
    /// that shows the far side's sky, with a bright ring of bent light round it. The part of the swirl behind the globe is drawn
    /// first and its light is bent up over the globe (<see cref="JumpPointLook.Lensed"/>), the part in front crosses it, so it reads as 3D
    /// under the camera's tilt. A stabilized one stands in its gate (<see cref="JumpGateModel"/>). The meshes' indices and the noise are made
    /// once; each frame only colours and places are worked out.
    /// </summary>
    public sealed class JumpPointRift
    {
        const int Segments = 144, Rings = 26;
        const int GlobeSegments = 64, GlobeRings = 8;
        const int Stars = 70;
        const double SwirlInner = 0.30;
        // Entries round the swirl's brightness tables.
        const int TableAngles = 512;

        // The swirl's quads with their middle up the screen from the throat, and down it.
        static readonly int[] UpperIndices = Grid(Segments, Rings, 0, Segments / 2), LowerIndices = Grid(Segments, Rings, Segments / 2, Segments);
        static readonly int[] GlobeIndices = Grid(GlobeSegments, GlobeRings, 0, GlobeSegments);
        static readonly int[] BandIndices = Grid(GlobeSegments, 2, 0, GlobeSegments);
        static readonly int[] StarIndices = QuadIndices(Stars);
        static readonly int[] BeamIndices = QuadIndices(2 * JumpGateModel.Pylons);
        static readonly (double x, double y, double z, float bright, bool warm)[] StarAt = MakeStars();
        static readonly (double c, double s)[] SwirlTurn = Turns(Segments), GlobeTurn = Turns(GlobeSegments);
        static readonly SphereNoise Noise = new(4711);
        // The far side's clouds on the globe, ring by ring.
        static readonly float[] GlobeCloud = MakeGlobeCloud();

        readonly SDL.Vertex[] _swirl = new SDL.Vertex[(Segments + 1) * (Rings + 1)];
        readonly SDL.Vertex[] _globe = new SDL.Vertex[(GlobeSegments + 1) * (GlobeRings + 1)];
        readonly SDL.Vertex[] _band = new SDL.Vertex[(GlobeSegments + 1) * 3];
        readonly SDL.Vertex[] _halo = new SDL.Vertex[(GlobeSegments + 1) * 3];
        readonly SDL.Vertex[] _stars = new SDL.Vertex[4 * Stars];
        readonly SDL.Vertex[] _beams = new SDL.Vertex[8 * JumpGateModel.Pylons];
        JumpGateModel? _gate;

        static (double, double)[] Turns(int segments)
        {
            var turns = new (double, double)[segments + 1];
            for (int i = 0; i <= segments; i++)
                turns[i] = (Math.Cos(2 * Math.PI * i / segments), Math.Sin(2 * Math.PI * i / segments));
            return turns;
        }

        // Two triangles a cell for the segments from one to another of a grid whose vertices go ring by ring, segments + 1 in each.
        static int[] Grid(int segments, int rings, int from, int to)
        {
            var indices = new int[6 * rings * (to - from)];
            int n = 0;
            for (int ring = 0; ring < rings; ring++)
                for (int i = from; i < to; i++)
                {
                    int a = ring * (segments + 1) + i, b = a + segments + 1;
                    foreach (int v in new[] { a, a + 1, b, b, a + 1, b + 1 })
                        indices[n++] = v;
                }
            return indices;
        }

        static int[] QuadIndices(int quads)
        {
            var indices = new int[6 * quads];
            for (int i = 0; i < quads; i++)
                for (int k = 0; k < 6; k++)
                    indices[6 * i + k] = 4 * i + (k < 3 ? k : k == 3 ? 0 : k - 2);
            return indices;
        }

        static float[] MakeGlobeCloud()
        {
            var clouds = new float[(GlobeSegments + 1) * (GlobeRings + 1)];
            for (int ring = 0; ring <= GlobeRings; ring++)
                for (int i = 0; i <= GlobeSegments; i++)
                {
                    double q = (double)ring / GlobeRings;
                    var (c, s) = GlobeTurn[i];
                    clouds[ring * (GlobeSegments + 1) + i] = (float)Math.Max(0, Noise.Fbm(1.6 * q * c, 1.6 * q * s, 1.6 * Math.Sqrt(1 - q * q) + 7, 3));
                }
            return clouds;
        }

        // The sky of the far side: directions all round, a few bright.
        static (double, double, double, float, bool)[] MakeStars()
        {
            var rng = new Random(90210);
            var stars = new (double, double, double, float, bool)[Stars];
            for (int i = 0; i < Stars; i++)
            {
                double z = 2 * rng.NextDouble() - 1, a = 2 * Math.PI * rng.NextDouble(), r = Math.Sqrt(1 - z * z);
                stars[i] = (r * Math.Cos(a), r * Math.Sin(a), z, (float)(0.35 + 0.65 * Math.Pow(rng.NextDouble(), 3)), rng.Next(4) == 0);
            }
            return stars;
        }

        /// <summary>
        /// Draws the rift with its middle at (<paramref name="cx"/>, <paramref name="cy"/>) on screen and <paramref name="radiusPx"/> of radius, under
        /// the camera's <paramref name="tilt"/> and <paramref name="azimuth"/>, its swirl <paramref name="seconds"/> on. <paramref name="light"/> is the
        /// world direction of the star that lights the gate, <paramref name="alpha"/> how far the 3D look has faded in.
        /// </summary>
        public void Draw(IntPtr renderer, bool isStabilized, double cx, double cy, double radiusPx, double tilt, double azimuth,
            (double x, double y) light, double alpha, double seconds)
        {
            var look = JumpPointLook.For(isStabilized);
            float glow = (float)(alpha * JumpPointLook.CloseDim(radiusPx));
            PlaceSwirl(look, cx, cy, radiusPx, tilt, azimuth, glow, seconds);
            PlaceGlobe(look, cx, cy, radiusPx * JumpPointLook.Throat, tilt, azimuth, (float)alpha, glow, seconds);
            Band(_halo, cx, cy, 0.2 * radiusPx, 0.75 * radiusPx, 1.55 * radiusPx, look.Outer, 0, 0.20f * glow);
            // Seen from under the map's plane the far side of the swirl is down the screen.
            bool upperBehind = Math.Sin(tilt) >= 0;

            SDL.GetRenderDrawBlendMode(renderer, out var old);
            SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Add);
            Fill(_halo, BandIndices);
            if (look.Gate)
            {
                _gate ??= new JumpGateModel();
                _gate.Place(cx, cy, radiusPx, tilt, azimuth, light, (float)alpha, seconds);
                PlaceBeams(look, cx, cy, radiusPx, tilt, azimuth, glow, seconds);
                SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Blend);
                _gate.DrawBehind(renderer);
                SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Add);
                Fill(_beams, BeamIndices);
            }
            Fill(_swirl, upperBehind ? UpperIndices : LowerIndices);
            SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Blend);
            Fill(_globe, GlobeIndices);
            SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Add);
            Fill(_stars, StarIndices);
            Fill(_band, BandIndices);
            Fill(_swirl, upperBehind ? LowerIndices : UpperIndices);
            if (look.Gate)
            {
                SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Blend);
                _gate!.DrawInFront(renderer);
            }
            SDL.SetRenderDrawBlendMode(renderer, old);

            void Fill(SDL.Vertex[] vertices, int[] indices) => SDL.RenderGeometry(renderer, IntPtr.Zero, vertices, vertices.Length, indices, indices.Length);
        }

        // The swirl's brightness before it turns, by ring and by angle in its own frame: the arms with the cloud in them, and the
        // finer streaks, which turn slower. The angles are taken back by how far each ring has wound.
        static readonly float[] Arms = Table((r, a) =>
        {
            double arm = 0.5 + 0.5 * Math.Cos(3 * a);
            return arm * arm;
        }), Clouds = Table((r, a) => Noise.Fbm(2.2 * r * Math.Cos(a), 2.2 * r * Math.Sin(a), 3.3, 3)),
            Streaks = Table((r, a) => 0.5 + 0.5 * Math.Cos(11 * a + 2 * Math.Sin(2 * a + 9 * r)));

        static double RadiusOf(int ring) => SwirlInner + (1 - SwirlInner) * ring / Rings;

        static float[] Table(Func<double, double, double> value)
        {
            var table = new float[(Rings + 1) * TableAngles];
            for (int ring = 0; ring <= Rings; ring++)
                for (int i = 0; i < TableAngles; i++)
                    table[ring * TableAngles + i] = (float)value(RadiusOf(ring), 2 * Math.PI * i / TableAngles);
            return table;
        }

        // A table's value at an angle given in turns, between its two nearest entries.
        static double Sample(float[] table, int ring, double turns)
        {
            double at = (turns - Math.Floor(turns)) * TableAngles;
            int i = (int)at;
            double part = at - i;
            int row = ring * TableAngles;
            return table[row + i % TableAngles] * (1 - part) + table[row + (i + 1) % TableAngles] * part;
        }

        // The swirl: three arms winding in, finer streaks across them running inward, brighter on the side that turns toward the
        // viewer. The grid is laid out in the turned view, so its first half is always the one up the screen.
        void PlaceSwirl(in JumpPointLook look, double cx, double cy, double radiusPx, double tilt, double azimuth, float glow, double seconds)
        {
            const double Turn = 2 * Math.PI;
            double ct = Math.Cos(tilt), st = Math.Sin(tilt);
            // A stabilized rift is held calm: a clean disc with an even edge; a natural one is ragged.
            double ragged = look.Gate ? 0.25 : 1;
            // The wander of the natural rift's edge, the same for every ring.
            Span<double> wander = stackalloc double[Segments + 1];
            for (int i = 0; i <= Segments; i++)
            {
                double world = Turn * i / Segments - azimuth;
                wander[i] = ragged * 0.10 * Math.Sin(5 * world + 0.31 * seconds) * Math.Cos(3 * world - 0.17 * seconds);
            }
            for (int ring = 0; ring <= Rings; ring++)
            {
                double u = (double)ring / Rings, r = RadiusOf(ring);
                double wind = 5.2 * Math.Log(r);
                double envelope = Math.Min(1, u / 0.12) * Math.Pow(1 - u, 1.15);
                double armTurns = (wind - azimuth - 0.22 * seconds) / Turn, streakTurns = (0.72 * wind - azimuth - 0.13 * seconds) / Turn;
                // Whiter near the throat.
                double t = Math.Pow(u, 0.6);
                float cr = (float)(look.Inner.r + (look.Outer.r - look.Inner.r) * t);
                float cg = (float)(look.Inner.g + (look.Outer.g - look.Inner.g) * t);
                float cb = (float)(look.Inner.b + (look.Outer.b - look.Inner.b) * t);
                for (int i = 0; i <= Segments; i++)
                {
                    var (c, s) = SwirlTurn[i];
                    double turns = (double)i / Segments, streaks = Sample(Streaks, ring, turns + streakTurns);
                    double bright = envelope * (0.10 + 1.25 * Sample(Arms, ring, turns + armTurns) * (0.55 + 0.45 * streaks) + 0.25 * streaks)
                        * (1 + ragged * 1.3 * Sample(Clouds, ring, turns + armTurns));
                    double reach = r * (1 + u * wander[i]);
                    double x = reach * c, y = reach * s * ct, z = -reach * s * st;
                    double flat = Math.Sqrt(x * x + y * y);
                    double bent = JumpPointLook.Lensed(flat, -z) / Math.Max(1e-6, flat);
                    bright *= 1 + 0.25 * c + 0.2 * z;
                    // It crosses the globe only where it stands in front of it, so its two halves meet without a step.
                    double inside = Math.Clamp((JumpPointLook.Throat - flat) / 0.04, 0, 1);
                    bright *= 1 - inside * (1 - Math.Clamp(5 * z, 0, 1));
                    _swirl[ring * (Segments + 1) + i] = Vertex(cx + x * bent * radiusPx, cy - y * bent * radiusPx, cr, cg, cb,
                        glow * (float)Math.Clamp(bright, 0, 1));
                }
            }
        }

        // The globe: near black in the middle and lighter toward its edge, the far side's sky turning inside it, and the ring of bent
        // light round it.
        void PlaceGlobe(in JumpPointLook look, double cx, double cy, double radiusPx, double tilt, double azimuth, float alpha, float glow, double seconds)
        {
            double turn = azimuth + 0.05 * seconds, ct = Math.Cos(turn), st = Math.Sin(turn);
            for (int ring = 0; ring <= GlobeRings; ring++)
            {
                double q = (double)ring / GlobeRings;
                for (int i = 0; i <= GlobeSegments; i++)
                {
                    var (gc, gs) = GlobeTurn[i];
                    // The clouds turn with the stars.
                    double c = gc * ct - gs * st, s = gc * st + gs * ct;
                    float k = (float)(0.03 + 0.30 * Math.Pow(q, 5) + 0.45 * GlobeCloud[ring * (GlobeSegments + 1) + i]);
                    _globe[ring * (GlobeSegments + 1) + i] = Vertex(cx + q * c * radiusPx, cy - q * s * radiusPx,
                        0.01f + look.Outer.r * k, 0.01f + look.Outer.g * k, 0.03f + look.Outer.b * k, alpha);
                }
            }
            for (int i = 0; i < Stars; i++)
            {
                var star = StarAt[i];
                var (x, y, z) = MapFrames.WorldToView(star.x, star.y, star.z, tilt, turn);
                // Crowded toward the edge, as the bent light shows them; those round the back do not show.
                double d = Math.Sqrt(x * x + y * y), out1 = d > 0 ? Math.Pow(d, 0.6) / d * 0.93 : 0;
                double size = Math.Clamp(0.014 * radiusPx * (0.6 + star.bright), 0.6, 6);
                float a = z > 0 ? glow * star.bright * (float)Math.Min(1, 4 * z) * (float)Math.Clamp(radiusPx / 30, 0, 1) : 0;
                double sx = cx + x * out1 * radiusPx, sy = cy - y * out1 * radiusPx;
                float g = star.warm ? 0.85f : 0.95f, b = star.warm ? 0.65f : 1;
                _stars[4 * i] = Vertex(sx, sy - size, 1, g, b, a);
                _stars[4 * i + 1] = Vertex(sx + size, sy, 1, g, b, a);
                _stars[4 * i + 2] = Vertex(sx, sy + size, 1, g, b, a);
                _stars[4 * i + 3] = Vertex(sx - size, sy, 1, g, b, a);
            }
            float shimmer = (float)(0.88 + 0.12 * Math.Sin(1.3 * seconds));
            Band(_band, cx, cy, 0.86 * radiusPx, radiusPx, 1.22 * radiusPx, look.Rim, 0, glow * shimmer);
        }

        // From each emitter two thin beams to the swirl, one flat and one upright, so they show at any tilt.
        void PlaceBeams(JumpPointLook look, double cx, double cy, double radiusPx, double tilt, double azimuth, float glow, double seconds)
        {
            for (int i = 0; i < JumpGateModel.Pylons; i++)
            {
                double a = 2 * Math.PI * i / JumpGateModel.Pylons, c = Math.Cos(a), s = Math.Sin(a);
                float bright = glow * (float)(0.5 + 0.15 * Math.Sin(2.1 * seconds + 2 * i));
                for (int k = 0; k < 2; k++)
                {
                    SDL.Vertex At(double r, double across, float alpha)
                    {
                        double side = k == 0 ? across : 0, up = k == 0 ? 0 : across;
                        var (x, y, _) = MapFrames.WorldToView(r * c - side * s, r * s + side * c, up, tilt, azimuth);
                        return Vertex(cx + x * radiusPx, cy - y * radiusPx, 0.6f * look.Rim.r, look.Rim.g, look.Rim.b, alpha);
                    }
                    int v = 8 * i + 4 * k;
                    _beams[v] = At(1.0, 0.012, bright);
                    _beams[v + 1] = At(1.0, -0.012, bright);
                    _beams[v + 2] = At(0.5, -0.05, 0);
                    _beams[v + 3] = At(0.5, 0.05, 0);
                }
            }
        }

        /// <summary>A round band of light, clear at its inner and outer edge and <paramref name="alpha"/> bright at its middle radius.</summary>
        static void Band(SDL.Vertex[] band, double cx, double cy, double inner, double middle, double outer, (float r, float g, float b) colour,
            float edgeAlpha, float alpha)
        {
            for (int i = 0; i <= GlobeSegments; i++)
            {
                var (c, s) = GlobeTurn[i];
                band[i] = Vertex(cx + c * inner, cy + s * inner, colour.r, colour.g, colour.b, edgeAlpha);
                band[GlobeSegments + 1 + i] = Vertex(cx + c * middle, cy + s * middle, colour.r, colour.g, colour.b, alpha);
                band[2 * (GlobeSegments + 1) + i] = Vertex(cx + c * outer, cy + s * outer, colour.r, colour.g, colour.b, edgeAlpha);
            }
        }

        static SDL.Vertex Vertex(double x, double y, float r, float g, float b, float a) => new()
        {
            Position = new SDL.FPoint { X = (float)x, Y = (float)y },
            Color = new SDL.FColor { R = r, G = g, B = b, A = a },
        };
    }
}
