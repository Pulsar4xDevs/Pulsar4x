using System;
using Pulsar4X.Api.Surfaces;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The frames a body on the map is drawn through. Body frame: +Z the spin axis (north), longitude 0 on +X. World frame: the
    /// map's X right, Y up the screen, Z out of the map toward a top-down viewer. Body to world is <see cref="BodySpin"/>'s
    /// convention (the pole leans by the axial tilt toward its pole azimuth; the spin follows the local clock), shared with the
    /// engine's colony sites. View frame: X right, Y up the screen, Z toward the viewer; the camera's turn (azimuth, about the
    /// map's normal) then tilt (about X) take world into view, so with a tilt the viewer looks from the screen's bottom and a
    /// point higher in Z rises on screen.
    /// </summary>
    public static class MapFrames
    {
        /// <summary>A body-frame direction in the world (<see cref="BodySpin.BodyToSystem"/>).</summary>
        public static (double x, double y, double z) BodyToWorld(double x, double y, double z, double spin, double axialTilt, double poleAzimuth = 0)
            => BodySpin.BodyToSystem(x, y, z, spin, axialTilt, poleAzimuth);

        /// <summary>The inverse of <see cref="BodyToWorld"/>.</summary>
        public static (double x, double y, double z) WorldToBody(double x, double y, double z, double spin, double axialTilt, double poleAzimuth = 0)
            => BodySpin.SystemToBody(x, y, z, spin, axialTilt, poleAzimuth);

        /// <summary>A world direction in the view, under a camera tilt of <paramref name="tilt"/> radians from straight down and
        /// a turn of <paramref name="azimuth"/> radians about the map's normal (counter-clockwise on screen; turned first), then rolled on
        /// the screen by <paramref name="roll"/> radians, counter-clockwise (<see cref="Camera.Roll"/>).</summary>
        public static (double x, double y, double z) WorldToView(double x, double y, double z, double tilt, double azimuth = 0, double roll = 0)
        {
            if (azimuth != 0)
            {
                double ca = Math.Cos(azimuth), sa = Math.Sin(azimuth);
                (x, y) = (x * ca - y * sa, x * sa + y * ca);
            }
            double c = Math.Cos(tilt), s = Math.Sin(tilt);
            (y, z) = (y * c + z * s, -y * s + z * c);
            if (roll != 0)
            {
                double cr = Math.Cos(roll), sr = Math.Sin(roll);
                (x, y) = (x * cr - y * sr, x * sr + y * cr);
            }
            return (x, y, z);
        }

        /// <summary>The inverse of <see cref="WorldToView"/>.</summary>
        public static (double x, double y, double z) ViewToWorld(double x, double y, double z, double tilt, double azimuth = 0, double roll = 0)
        {
            if (roll != 0)
            {
                double cr = Math.Cos(roll), sr = Math.Sin(roll);
                (x, y) = (x * cr + y * sr, -x * sr + y * cr);
            }
            double c = Math.Cos(tilt), s = Math.Sin(tilt);
            double wx = x, wy = y * c - z * s, wz = y * s + z * c;
            if (azimuth != 0)
            {
                double ca = Math.Cos(azimuth), sa = Math.Sin(azimuth);
                (wx, wy) = (wx * ca + wy * sa, -wx * sa + wy * ca);
            }
            return (wx, wy, wz);
        }

        /// <summary>The body frame's axes seen in the view (<see cref="BodyToWorld"/> then <see cref="WorldToView"/>), worked
        /// out once for a frame so each vertex costs no sines.</summary>
        public static BodyAxes BodyAxesInView(double spin, double axialTilt, double viewTilt, double azimuth = 0, double poleAzimuth = 0,
            double roll = 0)
        {
            (double x, double y, double z) Axis(double x, double y, double z)
            {
                var (wx, wy, wz) = BodyToWorld(x, y, z, spin, axialTilt, poleAzimuth);
                return WorldToView(wx, wy, wz, viewTilt, azimuth, roll);
            }
            return new BodyAxes(Axis(1, 0, 0), Axis(0, 1, 0), Axis(0, 0, 1));
        }
    }

    /// <summary>The body frame's X, Y and Z axes as view-frame directions (orthonormal), from <see cref="MapFrames.BodyAxesInView"/>.</summary>
    public readonly record struct BodyAxes((double x, double y, double z) X, (double x, double y, double z) Y, (double x, double y, double z) Z)
    {
        /// <summary>A body-frame direction in the view.</summary>
        public (double x, double y, double z) ToView(double x, double y, double z)
            => (X.x * x + Y.x * y + Z.x * z, X.y * x + Y.y * y + Z.y * z, X.z * x + Y.z * y + Z.z * z);

        /// <summary>A view direction in the body frame.</summary>
        public (double x, double y, double z) ToBody(double x, double y, double z)
            => (X.x * x + X.y * y + X.z * z, Y.x * x + Y.y * y + Y.z * z, Z.x * x + Z.y * y + Z.z * z);
    }

    /// <summary>
    /// Draws a <see cref="SphereMesh"/> on the map: each vertex turned by the body's spin and axial tilt and the camera tilt on
    /// the CPU, lit per vertex from the star (<see cref="Shade"/>), back faces dropped, and the rest
    /// handed to SDL in one <c>RenderGeometry</c> call with the texture (vertex colour × texture). A lumpy body's faces are also
    /// sorted far to near, since its back faces alone do not hide everything they should. Scratch buffers are kept per
    /// instance, so a frame allocates nothing. UI thread only.
    /// </summary>
    public sealed class SphereDrawer
    {
        SDL.Vertex[] _verts = Array.Empty<SDL.Vertex>();
        float[] _vz = Array.Empty<float>();
        int[] _visible = Array.Empty<int>();
        float[] _keys = Array.Empty<float>();
        int[] _order = Array.Empty<int>();
        int[] _sorted = Array.Empty<int>();

        /// <summary>Triangles drawn in the last <see cref="Draw"/>.</summary>
        public int LastTriangles { get; private set; }

        /// <summary>A sphere's night-side brightness: a little above the small disc's <see cref="LitDisc.Ambient"/>, since a
        /// close-up shows a large stretch of night ground that should stay readable.</summary>
        public const float Ambient = 0.3f;
        /// <summary>How far past the terminator (in the cosine to the star) the light fades out: a soft edge, not a hard line.</summary>
        public const double Twilight = 0.15;

        /// <summary>A sphere's brightness where the cosine between its surface normal and the direction to the star is
        /// <paramref name="cosToStar"/>: <see cref="Ambient"/> on the night side, rising from <see cref="Twilight"/> past the
        /// terminator to 1 in full sun along an ease-out curve (1 - (1 - t)²). That lifts the half-lit ground most of a tilted
        /// close-up shows (the star lies in the map's plane) without a crease at the terminator, and full sun stays at 1, so the
        /// day side is not washed out. Shared by the mesh and the patch.</summary>
        public static float Shade(double cosToStar)
        {
            double t = Math.Clamp((cosToStar + Twilight) / (1 + Twilight), 0, 1);
            return Ambient + (1 - Ambient) * (float)(1 - (1 - t) * (1 - t));
        }

        /// <summary>
        /// Draws the sphere centred at (cx, cy) with radius <paramref name="radiusPx"/>. <paramref name="radii"/> (per vertex,
        /// optional) makes it lumpy. <paramref name="light"/> is the unit world direction toward the star ((0, 0, 0) lights it
        /// fully). With no <paramref name="texture"/> the sphere takes <paramref name="colour"/>; with one, the texture's colours.
        /// </summary>
        public void Draw(IntPtr renderer, IntPtr texture, SphereMesh mesh, float[]? radii, double cx, double cy, double radiusPx,
            in BodyAxes axes, (double x, double y, double z) lightView, (byte r, byte g, byte b) colour, float alpha = 1,
            in SurfaceShade shade = default)
        {
            int n = mesh.VertexCount;
            if (_verts.Length < n)
            {
                _verts = new SDL.Vertex[n];
                _vz = new float[n];
            }
            float cr = texture != IntPtr.Zero ? 1 : colour.r / 255f;
            float cg = texture != IntPtr.Zero ? 1 : colour.g / 255f;
            float cb = texture != IntPtr.Zero ? 1 : colour.b / 255f;
            var unit = mesh.Unit;
            var uv = mesh.Uv;
            var (lx, ly, lz) = lightView;
            bool lit = lx != 0 || ly != 0 || lz != 0;
            for (int v = 0; v < n; v++)
            {
                var (vx, vy, vz) = axes.ToView(unit[3 * v], unit[3 * v + 1], unit[3 * v + 2]);
                float k = lit ? Shade(vx * lx + vy * ly + vz * lz) : 1;
                if (shade.Active)
                    k *= shade.At(vx, vy, vz);
                double r = radiusPx * (radii?[v] ?? 1);
                _verts[v] = new SDL.Vertex
                {
                    Position = new SDL.FPoint { X = (float)(cx + vx * r), Y = (float)(cy - vy * r) },
                    Color = new SDL.FColor { R = cr * k, G = cg * k, B = cb * k, A = alpha },
                    TexCoord = new SDL.FPoint { X = uv[2 * v], Y = uv[2 * v + 1] },
                };
                _vz[v] = (float)(vz * r);
            }

            // Front faces only: on screen (Y down) an outward-wound face toward the viewer runs clockwise.
            var indices = mesh.Indices;
            if (_visible.Length < indices.Length)
                _visible = new int[indices.Length];
            int count = 0;
            int triangles = indices.Length / 3;
            if (radii != null && _keys.Length < triangles)
            {
                _keys = new float[triangles];
                _order = new int[triangles];
                _sorted = new int[indices.Length];
            }
            for (int t = 0; t < triangles; t++)
            {
                int a = indices[3 * t], b = indices[3 * t + 1], c = indices[3 * t + 2];
                var pa = _verts[a].Position;
                var pb = _verts[b].Position;
                var pc = _verts[c].Position;
                double cross = (double)(pb.X - pa.X) * (pc.Y - pa.Y) - (double)(pb.Y - pa.Y) * (pc.X - pa.X);
                if (cross >= 0)
                    continue;
                if (radii != null)
                {
                    _keys[count / 3] = _vz[a] + _vz[b] + _vz[c];
                    _order[count / 3] = count;
                }
                _visible[count++] = a;
                _visible[count++] = b;
                _visible[count++] = c;
            }
            if (count == 0)
            {
                LastTriangles = 0;
                return;
            }
            var draw = _visible;
            if (radii != null)
            {
                // Far (most negative view Z) first.
                Array.Sort(_keys, _order, 0, count / 3);
                for (int i = 0; i < count / 3; i++)
                {
                    int src = _order[i];
                    _sorted[3 * i] = _visible[src];
                    _sorted[3 * i + 1] = _visible[src + 1];
                    _sorted[3 * i + 2] = _visible[src + 2];
                }
                draw = _sorted;
            }
            LastTriangles = count / 3;
            SDL.RenderGeometry(renderer, texture, _verts, n, draw, count);
        }

        // ----- the atmosphere rim -----

        const int RimSegments = 64;
        static readonly int[] s_rimIndices = BuildRimIndices();
        readonly SDL.Vertex[] _rim = new SDL.Vertex[RimSegments * 2];

        static int[] BuildRimIndices()
        {
            var idx = new int[RimSegments * 6];
            for (int i = 0; i < RimSegments; i++)
            {
                int a = 2 * i, b = 2 * i + 1, c = 2 * ((i + 1) % RimSegments), d = c + 1;
                idx[6 * i] = a;
                idx[6 * i + 1] = b;
                idx[6 * i + 2] = c;
                idx[6 * i + 3] = c;
                idx[6 * i + 4] = b;
                idx[6 * i + 5] = d;
            }
            return idx;
        }

        /// <summary>
        /// A ring of see-through triangles just outside the limb: the air, densest at the limb and fading outward, brighter on
        /// the day side.
        /// </summary>
        public void DrawRim(IntPtr renderer, double cx, double cy, double radiusPx, double widthPx, (byte r, byte g, byte b) colour,
            float maxAlpha, (double x, double y, double z) lightView)
        {
            bool lit = lightView.x != 0 || lightView.y != 0 || lightView.z != 0;
            float r = colour.r / 255f, g = colour.g / 255f, b = colour.b / 255f;
            for (int i = 0; i < RimSegments; i++)
            {
                double a = 2 * Math.PI * i / RimSegments;
                double ox = Math.Cos(a), oy = Math.Sin(a);
                // The limb's outward direction in the view is (ox, -oy, 0) (screen Y runs down).
                float k = lit ? 0.15f + 0.85f * (float)Math.Max(0, ox * lightView.x - oy * lightView.y) : 1;
                _rim[2 * i] = new SDL.Vertex
                {
                    Position = new SDL.FPoint { X = (float)(cx + ox * radiusPx), Y = (float)(cy + oy * radiusPx) },
                    Color = new SDL.FColor { R = r, G = g, B = b, A = maxAlpha * k },
                };
                _rim[2 * i + 1] = new SDL.Vertex
                {
                    Position = new SDL.FPoint { X = (float)(cx + ox * (radiusPx + widthPx)), Y = (float)(cy + oy * (radiusPx + widthPx)) },
                    Color = new SDL.FColor { R = r, G = g, B = b, A = 0 },
                };
            }
            SDL.RenderGeometry(renderer, IntPtr.Zero, _rim, _rim.Length, s_rimIndices, s_rimIndices.Length);
        }
    }
}
