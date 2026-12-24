using System;
using Pulsar4X.Api;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The stabilizer gate round a stabilized jump point: a segmented steel ring in the map's plane, a thinner one outside it, and
    /// pylons through both whose emitters point in at the rift. The mesh is made once (rift radius 1, Z out of the map); each frame
    /// its corners are turned into the view, lit by the star and by the rift's own glow, and sorted far to near.
    /// </summary>
    public sealed class JumpGateModel
    {
        const byte Steel = 0, DarkPanel = 1, Trim = 2, Lamp = 3, Emitter = 4;

        public const int Pylons = 6;
        const int Segments = 72;

        /// <summary>The mesh every gate is drawn from.</summary>
        public static Mesh3D Mesh { get; } = Build();

        // The triangles behind the rift's middle, and in front.
        readonly SDL.Vertex[] _back = new SDL.Vertex[3 * Mesh.TriangleCount], _front = new SDL.Vertex[3 * Mesh.TriangleCount];
        static readonly int[] Indices = Sequence();
        readonly float[] _depth = new float[Mesh.TriangleCount];
        readonly int[] _order = new int[Mesh.TriangleCount];
        readonly (double x, double y, double z)[] _view = new (double, double, double)[Mesh.Points.Length / 3];
        int _count, _behind;

        /// <summary>Triangles facing the viewer in the last <see cref="Place"/>, and how many of them are behind the rift's middle.</summary>
        public (int Shown, int Behind) Counts => (_count, _behind);

        static int[] Sequence()
        {
            var indices = new int[3 * Mesh.TriangleCount];
            for (int i = 0; i < indices.Length; i++)
                indices[i] = i;
            return indices;
        }

        static Mesh3D Build()
        {
            var b = new ModelMeshBuilder();
            // The main ring: a six-sided girder, every other panel between two pylons dark, a trim strip along its inner face.
            Ring(b, new[] { (JumpPointLook.GateInner, -0.035), (JumpPointLook.GateInner, 0.035), (1.13, 0.075), (1.21, 0.075), (JumpPointLook.GateOuter, 0.0), (1.21, -0.075), (1.13, -0.075) },
                (side, segment) => side == 0 ? Trim : segment % 6 is 2 or 3 && side is 2 or 1 or 5 ? DarkPanel : Steel);
            // The outer brace.
            Ring(b, new[] { (1.36, -0.018), (1.36, 0.018), (1.39, 0.018), (1.39, -0.018) }, (_, _) => Steel);
            for (int i = 0; i < Pylons; i++)
            {
                double a = 2 * Math.PI * i / Pylons;
                // The arm through both rings, a tower up and down from it, a lamp at each end, and the emitter's cone inside.
                Block(b, a, 1.06, JumpPointLook.PylonOuter, 0.055, 0.055, -0.095, 0.095, 1, DarkPanel);
                foreach (int up in new[] { 1, -1 })
                {
                    Block(b, a, 1.13, 1.25, 0.075, 0.075, up * 0.095, up * 0.30, 0.45, Steel);
                    Block(b, a, 1.17, 1.21, 0.02, 0.02, up * 0.30, up * 0.335, 1, Lamp);
                }
                Block(b, a, JumpPointLook.PylonOuter, JumpPointLook.PylonOuter + 0.025, 0.03, 0.03, -0.04, 0.04, 1, Lamp);
                Block(b, a, 0.99, 1.06, 0.012, 0.04, -0.03, 0.03, 1, Emitter);
            }
            return b.ToMesh();
        }

        // A ring about Z with the given cross-section, (radius, height) corners going round it.
        static void Ring(ModelMeshBuilder b, (double r, double z)[] section, Func<int, int, byte> part)
        {
            int n = section.Length, first = -1;
            double mr = 0, mz = 0;
            foreach (var (r, z) in section)
                (mr, mz) = (mr + r / n, mz + z / n);
            for (int s = 0; s < Segments; s++)
                foreach (var (r, z) in section)
                {
                    int at = b.Point(r * Math.Cos(2 * Math.PI * s / Segments), r * Math.Sin(2 * Math.PI * s / Segments), z);
                    if (first < 0)
                        first = at;
                }
            for (int s = 0; s < Segments; s++)
            {
                double mid = 2 * Math.PI * (s + 0.5) / Segments, ox = mr * Math.Cos(mid), oy = mr * Math.Sin(mid);
                int next = (s + 1) % Segments;
                for (int k = 0; k < n; k++)
                {
                    int k2 = (k + 1) % n;
                    int p = first + s * n + k, q = first + s * n + k2, t = first + next * n + k, u = first + next * n + k2;
                    b.Tri(p, q, t, part(k, s), ox, oy, mz);
                    b.Tri(t, q, u, part(k, s), ox, oy, mz);
                }
            }
        }

        // A block at angle a from r0 to r1 out, its half width w0 at r0 and w1 at r1, from z0 to z1 with its end at z1 drawn in to
        // the share taper of its size.
        static void Block(ModelMeshBuilder b, double a, double r0, double r1, double w0, double w1, double z0, double z1, double taper, byte part)
        {
            double c = Math.Cos(a), s = Math.Sin(a), rm = (r0 + r1) / 2;
            var p = new int[8];
            for (int i = 0; i < 8; i++)
            {
                double k = (i & 4) != 0 ? taper : 1;
                double r = rm + ((i & 1) != 0 ? r1 - rm : r0 - rm) * k;
                double w = ((i & 1) != 0 ? w1 : w0) * ((i & 2) != 0 ? 1 : -1) * k;
                p[i] = b.Point(r * c - w * s, r * s + w * c, (i & 4) != 0 ? z1 : z0);
            }
            void Quad(int i, int j, int k, int l)
            {
                b.Tri(p[i], p[j], p[k], part, rm * c, rm * s, (z0 + z1) / 2);
                b.Tri(p[k], p[j], p[l], part, rm * c, rm * s, (z0 + z1) / 2);
            }
            Quad(0, 1, 2, 3);
            Quad(4, 5, 6, 7);
            Quad(0, 1, 4, 5);
            Quad(2, 3, 6, 7);
            Quad(0, 2, 4, 6);
            Quad(1, 3, 5, 7);
        }

        /// <summary>How bright lamp <paramref name="pylon"/> is at <paramref name="seconds"/>, 0.25 to 1: a light that runs round the ring.</summary>
        public static double LampGlow(int pylon, double seconds)
        {
            double turn = seconds / 6 - (double)pylon / Pylons;
            double on = 0.5 + 0.5 * Math.Cos(2 * Math.PI * turn);
            return 0.25 + 0.75 * on * on * on;
        }

        /// <summary>Works out the gate's screen triangles for a rift of <paramref name="radiusPx"/> at (<paramref name="cx"/>, <paramref name="cy"/>),
        /// lit from the world direction <paramref name="light"/> in the map's plane ((0, 0): from above).</summary>
        public void Place(double cx, double cy, double radiusPx, double tilt, double azimuth, (double x, double y) light, float alpha, double seconds)
        {
            var mesh = Mesh;
            for (int i = 0; i < _view.Length; i++)
                _view[i] = MapFrames.WorldToView(mesh.Points[3 * i], mesh.Points[3 * i + 1], mesh.Points[3 * i + 2], tilt, azimuth);
            _count = _behind = 0;
            for (int k = 0; k < mesh.TriangleCount; k++)
            {
                var (_, _, nz) = MapFrames.WorldToView(mesh.Normals[3 * k], mesh.Normals[3 * k + 1], mesh.Normals[3 * k + 2], tilt, azimuth);
                if (nz <= 0)
                    continue;
                double z = _view[mesh.Triangles[3 * k]].z + _view[mesh.Triangles[3 * k + 1]].z + _view[mesh.Triangles[3 * k + 2]].z;
                _depth[_count] = (float)z;
                _order[_count++] = k;
                if (z < 0)
                    _behind++;
            }
            Array.Sort(_depth, _order, 0, _count);

            var toLight = MapFrames.WorldToView(light.x, light.y, light == (0, 0) ? 1 : 0.45, tilt, azimuth);
            double ll = Math.Sqrt(toLight.x * toLight.x + toLight.y * toLight.y + toLight.z * toLight.z);
            // Halfway between the light and the viewer, for the metal's shine.
            double hx = toLight.x / ll, hy = toLight.y / ll, hz = toLight.z / ll + 1;
            double hl = Math.Max(1e-6, Math.Sqrt(hx * hx + hy * hy + hz * hz));
            for (int j = 0; j < _count; j++)
            {
                int k = _order[j];
                double wx = mesh.Normals[3 * k], wy = mesh.Normals[3 * k + 1], wz = mesh.Normals[3 * k + 2];
                var n = MapFrames.WorldToView(wx, wy, wz, tilt, azimuth);
                int first = 3 * mesh.Triangles[3 * k];
                double px = mesh.Points[first], py = mesh.Points[first + 1], pr = Math.Sqrt(px * px + py * py);
                double lit = Math.Max(0, (n.x * toLight.x + n.y * toLight.y + n.z * toLight.z) / ll);
                double shine = Math.Pow(Math.Max(0, (n.x * hx + n.y * hy + n.z * hz) / hl), 24);
                double fromRift = Math.Max(0, -(wx * px + wy * py) / pr);
                var (vertices, start) = j < _behind ? (_back, 3 * j) : (_front, 3 * (j - _behind));
                var colour = Colour(mesh.Parts[k], lit, n.z, shine, fromRift, px, py, alpha, seconds);
                for (int v = 0; v < 3; v++)
                {
                    var at = _view[mesh.Triangles[3 * k + v]];
                    vertices[start + v] = new SDL.Vertex
                    {
                        Position = new SDL.FPoint { X = (float)(cx + at.x * radiusPx), Y = (float)(cy - at.y * radiusPx) },
                        Color = colour,
                    };
                }
            }
        }

        static SDL.FColor Colour(byte part, double lit, double toViewer, double shine, double fromRift, double px, double py, float alpha, double seconds)
        {
            if (part == Emitter)
                return new SDL.FColor { R = 0.75f, G = 1f, B = 1f, A = alpha };
            if (part == Lamp)
            {
                int pylon = (int)Math.Round(Math.Atan2(py, px) / (2 * Math.PI) * Pylons + Pylons) % Pylons;
                float glow = (float)LampGlow(pylon, seconds);
                return new SDL.FColor { R = glow, G = 0.68f * glow, B = 0.2f * glow, A = alpha };
            }
            var (r, g, b) = part switch { DarkPanel => (0.36, 0.40, 0.48), Trim => (0.45, 0.62, 0.70), _ => (0.78, 0.82, 0.88) };
            double shade = 0.26 + 0.16 * toViewer + 0.66 * lit, metal = part == DarkPanel ? 0.15 : 0.5;
            return new SDL.FColor
            {
                R = (float)Math.Min(1, r * shade + metal * shine + 0.05 * fromRift),
                G = (float)Math.Min(1, g * shade + metal * shine + 0.38 * fromRift),
                B = (float)Math.Min(1, b * shade + metal * shine + 0.46 * fromRift),
                A = alpha,
            };
        }

        /// <summary>Draws the half of the gate behind the rift's middle, before the rift.</summary>
        public void DrawBehind(IntPtr renderer) => Draw(renderer, _back, _behind);

        /// <summary>Draws the half in front of it, after the rift.</summary>
        public void DrawInFront(IntPtr renderer) => Draw(renderer, _front, _count - _behind);

        static void Draw(IntPtr renderer, SDL.Vertex[] vertices, int triangles)
        {
            if (triangles > 0)
                SDL.RenderGeometry(renderer, IntPtr.Zero, vertices, 3 * triangles, Indices, 3 * triangles);
        }
    }
}
