using System;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Colony ground patch 1223: draws a <see cref="ColonyGroundPatch"/> on its planet. Each corner is put on the site's ground frame in
    /// the view (<see cref="ColonySurfaceFrame.InView"/>), bent down to the sphere by its distance from the site (so a big patch on a
    /// small moon lies on the ground, not on a flat tangent), and scaled by the planet's pixels per metre; faces turned away from the
    /// viewer are dropped and the rest sorted far to near (the view is orthographic, as the planet's) and drawn, textured (<see cref="ColonyGroundPatch.Skin"/>), in one
    /// <c>RenderGeometry</c>. Light: the ground as the planet's own surface is lit there (<see cref="SphereDrawer.Shade"/> of the site's
    /// up toward the star, so the patch has the planet's day and night), a facility's faces by their own turn to the star but never
    /// brighter than the ground they stand on, with a little light from the viewer's side. One instance per drawn colony: it keeps
    /// its buffers.
    /// </summary>
    public sealed class ColonyPatchRenderer
    {
        /// <summary>Light from the viewer's side on a facility's face.</summary>
        public const float ViewFill = 0.1f;

        SDL.Vertex[] _vertices = Array.Empty<SDL.Vertex>();
        int[] _indices = Array.Empty<int>();
        float[] _depth = Array.Empty<float>();
        int[] _order = Array.Empty<int>();
        float[] _sx = Array.Empty<float>(), _sy = Array.Empty<float>(), _sz = Array.Empty<float>();
        int _count, _drawn;

        /// <summary>Triangles the last <see cref="Build"/> kept (facing the viewer).</summary>
        public int TriangleCount => _count;

        /// <summary>The last build's vertices (3 per piece of a kept triangle, far to near), for tests.</summary>
        public ReadOnlySpan<SDL.Vertex> Vertices => _vertices.AsSpan(0, _drawn * 3);

        /// <summary>
        /// A local site point (metres, east, north, up) on the planet's view frame, metres from its centre: on the tangent plane at
        /// <see cref="ColonySurfaceFrame.OffsetM(double, double, double)"/>, then lowered by the sphere's fall-off over its distance
        /// from the site, d² / 2R.
        /// </summary>
        public static Vector3 OnSphere(in ColonySurfaceFrame frame, double east, double north, double up)
        {
            double drop = frame.RadiusM > 0 ? (east * east + north * north) / (2 * frame.RadiusM) : 0;
            return frame.OffsetM(east, north, up - drop);
        }

        /// <summary>
        /// Works out the screen triangles of <paramref name="patch"/> on a planet drawn at (<paramref name="cx"/>, <paramref name="cy"/>)
        /// with <paramref name="ppm"/> pixels per metre, its site frame <paramref name="frame"/> in the view, lit from the view direction
        /// <paramref name="lightView"/> ((0, 0, 0): no star, lit from the viewer), its ground in <paramref name="ground"/>, all at
        /// <paramref name="alpha"/>. Not <paramref name="textured"/> (its atlas is not painted yet), it is drawn in plain colours.
        /// </summary>
        public void Build(ColonyGroundPatch patch, in ColonySurfaceFrame frame, double cx, double cy, double ppm,
            (double x, double y, double z) lightView, (byte r, byte g, byte b) ground, float alpha, bool textured = true)
        {
            var mesh = patch.Mesh;
            int corners = mesh.Points.Length / 3, tris = mesh.TriangleCount;
            if (_sx.Length < corners)
            {
                _sx = new float[corners];
                _sy = new float[corners];
                _sz = new float[corners];
            }
            if (_depth.Length < tris)
            {
                _depth = new float[tris];
                _order = new int[tris];
            }

            // Corners relative to the site's own place on screen, so a huge planet's centre far off screen costs no precision.
            var site = frame.OffsetM(0, 0, 0);
            double ox = cx + site.X * ppm, oy = cy - site.Y * ppm;
            double r2 = frame.RadiusM > 0 ? 2 * frame.RadiusM : double.PositiveInfinity;
            var (e, n, u) = (frame.East, frame.North, frame.Up);
            var p = mesh.Points;
            for (int i = 0; i < corners; i++)
            {
                double x = p[3 * i], y = p[3 * i + 1], z = p[3 * i + 2] - (p[3 * i] * (double)p[3 * i] + p[3 * i + 1] * (double)p[3 * i + 1]) / r2;
                double vx = e.X * x + n.X * y + u.X * z, vy = e.Y * x + n.Y * y + u.Y * z, vz = e.Z * x + n.Z * y + u.Z * z;
                _sx[i] = (float)(ox + vx * ppm);
                _sy[i] = (float)(oy - vy * ppm);
                _sz[i] = (float)vz;
            }

            bool noStar = lightView == (0, 0, 0);
            float groundShade = noStar ? 1f : SphereDrawer.Shade(u.X * lightView.x + u.Y * lightView.y + u.Z * lightView.z);
            var normals = mesh.Normals;
            _count = 0;
            for (int k = 0; k < tris; k++)
            {
                double nz = e.Z * normals[3 * k] + n.Z * normals[3 * k + 1] + u.Z * normals[3 * k + 2];
                if (nz <= 0)
                    continue;
                int a = mesh.Triangles[3 * k], b = mesh.Triangles[3 * k + 1], c = mesh.Triangles[3 * k + 2];
                _depth[_count] = _sz[a] + _sz[b] + _sz[c] - Under(p[3 * a + 2], normals[3 * k + 2]);
                _order[_count] = k;
                _count++;
            }
            Array.Sort(_depth, _order, 0, _count);

            var palette = patch.Palette;
            _drawn = 0;
            textured &= ppm >= TexturedPpm;
            float zoom = (float)Math.Log2(ppm);
            for (int j = 0; j < _count; j++)
            {
                int k = _order[j];
                byte part = mesh.Parts[k];
                double nx = normals[3 * k], ny = normals[3 * k + 1], nzl = normals[3 * k + 2];
                double wx = e.X * nx + n.X * ny + u.X * nzl, wy = e.Y * nx + n.Y * ny + u.Y * nzl, wz = e.Z * nx + n.Z * ny + u.Z * nzl;
                float shade;
                if (part <= ColonyGroundPatch.ApronPart && nzl > 0.99)
                    shade = groundShade;
                else
                {
                    float own = noStar ? 1f : SphereDrawer.Shade(wx * lightView.x + wy * lightView.y + wz * lightView.z);
                    shade = Math.Min(own, groundShade) + ViewFill * (float)Math.Max(0, wz);
                }
                var (r, g, bl) = Colour(part, palette, ground);
                if (!textured)
                {
                    var plain = Lit(System.Numerics.Vector3.One);
                    Room();
                    for (int v = 0; v < 3; v++)
                    {
                        int corner = mesh.Triangles[3 * k + v];
                        Put(v, _sx[corner], _sy[corner], ColonyTextureAtlas.WhiteUv, plain);
                    }
                    _drawn++;
                    continue;
                }
                foreach (ref readonly var piece in patch.Skin.On(k))
                {
                    // A trim or a roof fan under a pixel across would only shimmer.
                    if (piece.FeatureM > 0 && piece.FeatureM * ppm < 1)
                        continue;
                    var colour = Lit(piece.Tone);
                    int level = ColonyTextureAtlas.LevelFor(piece.Detail, zoom);
                    Room();
                    PutAt(0, piece.A, level, colour);
                    PutAt(1, piece.B, level, colour);
                    PutAt(2, piece.C, level, colour);
                    _drawn++;
                }

                SDL.FColor Lit(System.Numerics.Vector3 tone)
                    => new() { R = Math.Min(1f, r * shade * tone.X), G = Math.Min(1f, g * shade * tone.Y), B = Math.Min(1f, bl * shade * tone.Z), A = alpha };
            }

            void PutAt(int v, in SkinCorner corner, int level, SDL.FColor colour)
            {
                double x = corner.At.X, y = corner.At.Y, z = corner.At.Z - (x * x + y * y) / r2;
                Put(v, (float)(ox + (e.X * x + n.X * y + u.X * z) * ppm), (float)(oy - (e.Y * x + n.Y * y + u.Y * z) * ppm),
                    ColonyTextureAtlas.At(corner.Uv, level), colour);
            }

            void Put(int v, float x, float y, System.Numerics.Vector2 uv, SDL.FColor colour) => _vertices[3 * _drawn + v] = new SDL.Vertex
            {
                Position = new SDL.FPoint { X = x, Y = y },
                Color = colour,
                TexCoord = new SDL.FPoint { X = uv.X, Y = uv.Y },
            };

            void Room()
            {
                if (_vertices.Length >= 3 * (_drawn + 1))
                    return;
                int had = _indices.Length, size = Math.Max(3 * tris, 2 * _vertices.Length);
                Array.Resize(ref _vertices, size);
                Array.Resize(ref _indices, size);
                for (int i = had; i < size; i++)
                    _indices[i] = i;
            }
        }

        /// <summary>From how many pixels a metre the patch is textured: any smaller, its tiles average out to plain colour.</summary>
        const double TexturedPpm = 0.5;

        // How far under everything standing a triangle is drawn: what lies flat on the ground first, the lower the earlier (bare ground,
        // aprons, pit mouths), since a big one's middle can be nearer the viewer than what stands on its far side.
        static float Under(double upM, float normalUp) => normalUp > 0.99f && upM < 0.1 ? (float)(1e7 * (0.1 - upM)) : 0;

        /// <summary>A part's colour, 0..1: the ground parts from the planet's <paramref name="ground"/> (the frame darker, an apron
        /// halfway to pale concrete), the rest from the patch's palette.</summary>
        public static (float r, float g, float b) Colour(byte part, (byte r, byte g, byte b)[] palette, (byte r, byte g, byte b) ground)
        {
            float gr = ground.r / 255f, gg = ground.g / 255f, gb = ground.b / 255f;
            switch (part)
            {
                case ColonyGroundPatch.GroundPart:
                    return (gr, gg, gb);
                case ColonyGroundPatch.BorderPart:
                    return (gr * 0.62f, gg * 0.62f, gb * 0.62f);
                case ColonyGroundPatch.ApronPart:
                    return (0.5f * gr + 0.5f * 0.62f, 0.5f * gg + 0.5f * 0.61f, 0.5f * gb + 0.5f * 0.58f);
                default:
                    var c = part < palette.Length ? palette[part] : ((byte)160, (byte)160, (byte)160);
                    return (c.Item1 / 255f, c.Item2 / 255f, c.Item3 / 255f);
            }
        }

        /// <summary>Draws the last <see cref="Build"/>.</summary>
        public void Draw(IntPtr renderer)
        {
            if (_drawn > 0)
                SDL.RenderGeometry(renderer, ColonyTextureAtlas.Shared.Texture(renderer), _vertices, _drawn * 3, _indices, _drawn * 3);
        }
    }
}
