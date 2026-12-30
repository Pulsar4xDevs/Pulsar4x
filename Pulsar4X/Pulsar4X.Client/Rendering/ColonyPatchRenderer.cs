using System;
using System.Threading;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Colony ground patch 1223: draws a <see cref="ColonyGroundPatch"/> on its planet. Each corner is put on the site's ground frame in
    /// the view (<see cref="ColonySurfaceFrame.InView"/>), bent down to the sphere by its distance from the site (so a big patch on a
    /// small moon lies on the ground, not on a flat tangent), and scaled by the planet's pixels per metre, seen from the camera's eye
    /// over the ground (<see cref="SurfaceEye"/>: true perspective close in, orthographic as the planet is from far out). Faces turned
    /// away from the eye are dropped and the rest sorted far to near and drawn, textured (<see cref="ColonyGroundPatch.Skin"/>), in one
    /// <c>RenderGeometry</c>. In perspective a piece is cut off at the eye's near plane, and split where its near and far ends are seen at
    /// much different scales, since the texture is laid flat across each triangle on screen. Light: the ground as the planet's own
    /// surface is lit there (<see cref="SphereDrawer.Shade"/> of the site's up toward the star, so the patch has the planet's day and
    /// night), a facility's faces by their own turn to the star but never brighter than the ground they stand on, with a little light
    /// from the viewer's side. One instance per drawn colony: it keeps its buffers, and its last build while nothing in it changes.
    /// </summary>
    public sealed class ColonyPatchRenderer
    {
        /// <summary>Light from the viewer's side on a facility's face.</summary>
        public const float ViewFill = 0.1f;

        /// <summary>In perspective, how many times a piece is split in four at most, and a piece seen with its scale spread wider than
        /// this from end to end and longer on screen than <see cref="SplitPx"/> is split.</summary>
        public const int MaxSplits = 5;
        public const double SplitScaleRatio = 1.25, SplitPx = 32;

        SDL.Vertex[] _vertices = Array.Empty<SDL.Vertex>();
        int[] _indices = Array.Empty<int>();
        float[] _depth = Array.Empty<float>();
        int[] _order = Array.Empty<int>();
        float[] _sx = Array.Empty<float>(), _sy = Array.Empty<float>(), _sz = Array.Empty<float>();
        float[] _vx = Array.Empty<float>(), _vy = Array.Empty<float>();
        // Each corner's scale in perspective, and whether it is behind the near plane; the ground's corners as drawn, once a build.
        double[] _scale = Array.Empty<double>();
        bool[] _behind = Array.Empty<bool>();
        SDL.Vertex[] _groundCorners = Array.Empty<SDL.Vertex>();
        int[] _groundCornerOf = Array.Empty<int>();
        int _builds;
        // Where each of the skin's corners (ColonySkin.Corners) is seen this build.
        SeenCorner[] _skinSeen = Array.Empty<SeenCorner>();
        int[] _skinSeenOf = Array.Empty<int>();

        struct SeenCorner
        {
            public double Z, Scale;
            public float X, Y;
        }
        int _count, _drawn;
        // The ground of a site, drawn first with its baked texture (ColonyGroundTextures) in a call of its own.
        SDL.Vertex[] _groundVertices = Array.Empty<SDL.Vertex>();
        int[] _groundIndices = Array.Empty<int>();
        int _groundDrawn;
        ColonyGroundPatch? _groundPatch;
        (byte r, byte g, byte b) _groundColour;

        // What was last built: the same again (paused, or between game ticks with the camera still) is drawn as it is.
        readonly record struct Inputs(ColonyGroundPatch Patch, ColonySurfaceFrame Frame, double Cx, double Cy, double Ppm, (double x, double y, double z) Light,
            (byte r, byte g, byte b) Ground, float Alpha, bool Textured, bool Baked, SurfaceEye Eye, int ViewW, int ViewH);
        Inputs? _built;

        /// <summary>True when the last <see cref="Build"/> kept the one before it.</summary>
        public bool LastReused { get; private set; }

        /// <summary>Where the ground of a site's baked textures come from; the map's by default.</summary>
        public ColonyGroundTextures GroundTextures { get; init; } = ColonyGroundTextures.Shared;

        /// <summary>Triangles the last <see cref="Build"/> kept (facing the viewer).</summary>
        public int TriangleCount => _count;

        /// <summary>The last build's vertices (3 per piece of a kept triangle, far to near), for tests: the ground of a site's, when it is drawn
        /// with its baked texture, are in <see cref="GroundVertices"/> instead.</summary>
        public ReadOnlySpan<SDL.Vertex> Vertices => _vertices.AsSpan(0, _drawn * 3);

        /// <summary>The last build's ground of a site, drawn with its baked texture (3 vertices a piece, far to near); empty while that is baking.</summary>
        public ReadOnlySpan<SDL.Vertex> GroundVertices => _groundVertices.AsSpan(0, _groundDrawn * 3);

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
        /// <paramref name="alpha"/>. Not <paramref name="textured"/> (its atlas is not painted yet), it is drawn in plain colours. Seen from
        /// <paramref name="eye"/> (in the same frame, metres from the planet's centre; none: orthographic). What is wholly outside a window of
        /// <paramref name="viewW"/> × <paramref name="viewH"/> pixels is left out (0: no window, all is kept).
        /// </summary>
        public void Build(ColonyGroundPatch patch, in ColonySurfaceFrame frame, double cx, double cy, double ppm,
            (double x, double y, double z) lightView, (byte r, byte g, byte b) ground, float alpha, bool textured = true, SurfaceEye eye = default,
            int viewW = 0, int viewH = 0)
        {
            // The ground of a site with its baked texture once that is ready (whatever the zoom: it is smooth at any), lit corner by corner.
            bool baked = GroundTextures.Ready(patch, ground);
            var inputs = new Inputs(patch, frame, cx, cy, ppm, lightView, ground, alpha, textured, baked, eye, viewW, viewH);
            LastReused = inputs == _built;
            if (LastReused)
                return;
            _built = inputs;

            var mesh = patch.Mesh;
            int corners = mesh.Points.Length / 3, tris = mesh.TriangleCount;
            if (_sx.Length < corners)
            {
                _sx = new float[corners];
                _sy = new float[corners];
                _sz = new float[corners];
                _vx = new float[corners];
                _vy = new float[corners];
                _scale = new double[corners];
                _behind = new bool[corners];
                _groundCorners = new SDL.Vertex[corners];
                _groundCornerOf = new int[corners];
            }
            if (_depth.Length < tris)
            {
                _depth = new float[tris];
                _order = new int[tris];
            }

            // Corners from what the eye looks at (orthographic, the site), on screen from where that is drawn, so a huge planet's centre
            // far off screen costs no precision. In perspective that is the middle of the window, and the eye is (0, 0, eyeM) from it.
            var site = frame.OffsetM(0, 0, 0);
            bool perspective = eye.IsPerspective;
            var look = perspective ? eye.Look : site;
            var from = site - look;
            double ox = cx + look.X * ppm, oy = cy - look.Y * ppm;
            double eyeM = perspective ? eye.Distance : 0, near = perspective ? eye.NearDepth : double.PositiveInfinity;
            double r2 = frame.RadiusM > 0 ? 2 * frame.RadiusM : double.PositiveInfinity;
            var (e, n, u) = (frame.East, frame.North, frame.Up);
            var p = mesh.Points;
            for (int i = 0; i < corners; i++)
            {
                double x = p[3 * i], y = p[3 * i + 1], z = p[3 * i + 2] - (p[3 * i] * (double)p[3 * i] + p[3 * i + 1] * (double)p[3 * i + 1]) / r2;
                double vx = from.X + e.X * x + n.X * y + u.X * z, vy = from.Y + e.Y * x + n.Y * y + u.Y * z, vz = from.Z + e.Z * x + n.Z * y + u.Z * z;
                double s = Scale(vz);
                if (perspective)
                {
                    _scale[i] = s;
                    _behind[i] = vz >= near;
                }
                _sx[i] = (float)(ox + vx * s * ppm);
                _sy[i] = (float)(oy - vy * s * ppm);
                _sz[i] = (float)vz;
                _vx[i] = (float)vx;
                _vy[i] = (float)vy;
            }

            bool noStar = lightView == (0, 0, 0);
            float groundShade = noStar ? 1f : SphereDrawer.Shade(u.X * lightView.x + u.Y * lightView.y + u.Z * lightView.z);
            var normals = mesh.Normals;
            // The ground of the site and its ways (ColonyGroundPatch.GroundTriangles, WayTriangles) under everything else.
            int lands = patch.GroundTriangles, ways = lands + patch.WayTriangles;
            var bases = patch.BaseM;
            _count = 0;
            if (++_builds == int.MaxValue)
            {
                Array.Clear(_groundCornerOf);
                Array.Clear(_skinSeenOf);
                _builds = 1;
            }
            for (int k = 0; k < tris; k++)
            {
                int a = mesh.Triangles[3 * k], b = mesh.Triangles[3 * k + 1], c = mesh.Triangles[3 * k + 2];
                double nx = e.X * normals[3 * k] + n.X * normals[3 * k + 1] + u.X * normals[3 * k + 2];
                double ny = e.Y * normals[3 * k] + n.Y * normals[3 * k + 1] + u.Y * normals[3 * k + 2];
                double nz = e.Z * normals[3 * k] + n.Z * normals[3 * k + 1] + u.Z * normals[3 * k + 2];
                // Facing the eye: toward it from a corner, (0, 0, eyeM) less the corner; from straight along the view, orthographic.
                double facing = perspective ? -nx * _vx[a] - ny * _vy[a] + nz * (eyeM - _sz[a]) : nz;
                if (facing <= 0 || _sz[a] >= near && _sz[b] >= near && _sz[c] >= near)
                    continue;
                if (viewW > 0 && Outside(a, b, c))
                    continue;
                _depth[_count] = _sz[a] + _sz[b] + _sz[c] - (k < lands ? GroundFirst : k < ways ? WaysNext
                    : Under(p[3 * a + 2] - (k < bases.Length ? bases[k] : 0), normals[3 * k + 2]));
                _order[_count] = k;
                _count++;
            }
            Array.Sort(_depth, _order, 0, _count);

            var palette = patch.Palette;
            _drawn = 0;
            _groundDrawn = 0;
            (_groundPatch, _groundColour) = baked ? (patch, ground) : (null, default);
            double half = patch.GroundHalfM;
            var groundNormals = patch.GroundNormals;
            textured &= ppm >= TexturedPpm;
            float zoom = (float)Math.Log2(ppm);
            var (skinPlaces, skinIndex) = patch.Skin.Corners;
            if (textured && perspective && _skinSeen.Length < skinPlaces.Length)
            {
                _skinSeen = new SeenCorner[skinPlaces.Length];
                _skinSeenOf = new int[skinPlaces.Length];
            }
            var whiteUv = new SDL.FPoint { X = ColonyTextureAtlas.WhiteUv.X, Y = ColonyTextureAtlas.WhiteUv.Y };
            for (int j = 0; j < _count; j++)
            {
                int k = _order[j];
                if (baked && k < lands)
                {
                    int ga = mesh.Triangles[3 * k], gb = mesh.Triangles[3 * k + 1], gc = mesh.Triangles[3 * k + 2];
                    if (perspective && Whole(ga, gb, gc))
                    {
                        Room(true);
                        _groundVertices[3 * _groundDrawn] = GroundVertex(ga);
                        _groundVertices[3 * _groundDrawn + 1] = GroundVertex(gb);
                        _groundVertices[3 * _groundDrawn + 2] = GroundVertex(gc);
                        _groundDrawn++;
                        continue;
                    }
                    var white = new SDL.FColor { R = 1, G = 1, B = 1, A = alpha };
                    Piece(GroundCorner(ga), GroundCorner(gb), GroundCorner(gc), 0, white, 0, true);
                    continue;
                }
                byte part = mesh.Parts[k];
                double nx = normals[3 * k], ny = normals[3 * k + 1], nzl = normals[3 * k + 2];
                double wx = e.X * nx + n.X * ny + u.X * nzl, wy = e.Y * nx + n.Y * ny + u.Y * nzl, wz = e.Z * nx + n.Z * ny + u.Z * nzl;
                float shade;
                if (k < ways)
                    // Lit as the planet's surface would be with that slope; at the faded edge just as the planet round it.
                    shade = noStar ? 1f : SphereDrawer.Shade(wx * lightView.x + wy * lightView.y + wz * lightView.z);
                else if (part <= ColonyGroundPatch.ApronPart && nzl > 0.99)
                    shade = groundShade;
                else
                {
                    float own = noStar ? 1f : SphereDrawer.Shade(wx * lightView.x + wy * lightView.y + wz * lightView.z);
                    shade = Math.Min(own, groundShade) + ViewFill * (float)Math.Max(0, wz);
                }
                var (r, g, bl) = Colour(part, palette, ground);
                if (k < patch.PlanetShare.Length)
                {
                    // Toward the planet's own colour, all of it at the edge.
                    float s = patch.PlanetShare[k] / 255f;
                    (r, g, bl) = (r + (ground.r / 255f - r) * s, g + (ground.g / 255f - g) * s, bl + (ground.b / 255f - bl) * s);
                }
                if (!textured)
                {
                    var plain = Lit(System.Numerics.Vector3.One);
                    if (perspective && !Whole(mesh.Triangles[3 * k], mesh.Triangles[3 * k + 1], mesh.Triangles[3 * k + 2]))
                    {
                        Piece(Plain(mesh.Triangles[3 * k]), Plain(mesh.Triangles[3 * k + 1]), Plain(mesh.Triangles[3 * k + 2]), 0, plain, 0);
                        continue;
                    }
                    Room();
                    for (int v = 0; v < 3; v++)
                    {
                        int corner = mesh.Triangles[3 * k + v];
                        _vertices[3 * _drawn + v] = new SDL.Vertex
                        {
                            Position = new SDL.FPoint { X = _sx[corner], Y = _sy[corner] },
                            Color = plain,
                            TexCoord = whiteUv,
                        };
                    }
                    _drawn++;
                    continue;
                }
                if (!perspective)
                {
                    foreach (ref readonly var piece in patch.Skin.On(k))
                    {
                        // A trim or a roof fan under a pixel across would only shimmer.
                        if (piece.FeatureM > 0 && piece.FeatureM * ppm < 1)
                            continue;
                        Piece(piece.A, piece.B, piece.C, ColonyTextureAtlas.LevelFor(piece.Detail, zoom), Lit(piece.Tone), 0);
                    }
                    continue;
                }
                var pieces = patch.Skin.On(k);
                for (int q = 0; q < pieces.Length; q++)
                {
                    ref readonly var piece = ref pieces[q];
                    // A trim or a roof fan under a pixel across would only shimmer.
                    if (piece.FeatureM > 0 && piece.FeatureM * ppm < 1)
                        continue;
                    int level = ColonyTextureAtlas.LevelFor(piece.Detail, zoom);
                    var lit = Lit(piece.Tone);
                    // Drawn whole, from its corners' places worked out once.
                    int at = 3 * (patch.Skin.First[k] + q);
                    ref var ca = ref Seen(skinIndex[at]);
                    ref var cb = ref Seen(skinIndex[at + 1]);
                    ref var cc = ref Seen(skinIndex[at + 2]);
                    if (ca.Z < near && cb.Z < near && cc.Z < near
                        && !(Math.Max(ca.Scale, Math.Max(cb.Scale, cc.Scale)) > SplitScaleRatio * Math.Min(ca.Scale, Math.Min(cb.Scale, cc.Scale))
                            && Math.Max(Length(ca.X - cb.X, ca.Y - cb.Y), Math.Max(Length(cb.X - cc.X, cb.Y - cc.Y), Length(cc.X - ca.X, cc.Y - ca.Y))) > SplitPx))
                    {
                        Room();
                        Put(0, ca.X, ca.Y, piece.A, level, lit, false);
                        Put(1, cb.X, cb.Y, piece.B, level, lit, false);
                        Put(2, cc.X, cc.Y, piece.C, level, lit, false);
                        _drawn++;
                        continue;
                    }
                    Piece(piece.A, piece.B, piece.C, level, lit, 0);
                }

                SDL.FColor Lit(System.Numerics.Vector3 tone)
                    => new() { R = Math.Min(1f, r * shade * tone.X), G = Math.Min(1f, g * shade * tone.Y), B = Math.Min(1f, bl * shade * tone.Z), A = alpha };
            }

            // Whether a triangle, all in front of the near plane, is wholly off one side of the window (a little to spare for the sphere's bend).
            bool Outside(int a, int b, int c)
            {
                const float spare = 16;
                if (_sz[a] >= near || _sz[b] >= near || _sz[c] >= near)
                    return false;
                return _sx[a] < -spare && _sx[b] < -spare && _sx[c] < -spare || _sy[a] < -spare && _sy[b] < -spare && _sy[c] < -spare
                    || _sx[a] > viewW + spare && _sx[b] > viewW + spare && _sx[c] > viewW + spare
                    || _sy[a] > viewH + spare && _sy[b] > viewH + spare && _sy[c] > viewH + spare;
            }

            // The drawn size at a depth from what the eye looks at over the orthographic one (SurfaceEye.Scale).
            double Scale(double z) => perspective ? eyeM / Math.Max(eyeM - z, eyeM * Camera.NearPlaneFraction) : 1;

            // A corner of the ground of a site: its place on the baked ground, and the light on it by its own normal (in Hull.X), as the
            // planet's surface is lit with that slope.
            SkinCorner GroundCorner(int corner)
            {
                double gx = groundNormals[3 * corner], gy = groundNormals[3 * corner + 1], gz = groundNormals[3 * corner + 2];
                float light = noStar ? 1f : SphereDrawer.Shade((e.X * gx + n.X * gy + u.X * gz) * lightView.x + (e.Y * gx + n.Y * gy + u.Y * gz) * lightView.y
                    + (e.Z * gx + n.Z * gy + u.Z * gz) * lightView.z);
                return new SkinCorner
                {
                    At = new System.Numerics.Vector3(p[3 * corner], p[3 * corner + 1], p[3 * corner + 2]),
                    Uv = ColonyGroundBake.Uv(p[3 * corner], p[3 * corner + 1], half),
                    Hull = new System.Numerics.Vector2(light, 0),
                };
            }

            // A corner of the mesh as a plain piece's corner (the white tile).
            SkinCorner Plain(int corner) => new()
            {
                At = new System.Numerics.Vector3(p[3 * corner], p[3 * corner + 1], p[3 * corner + 2]),
                Uv = ColonyTextureAtlas.Tile(ColonyTile.White).Uv(0.5f, 0.5f),
            };

            // Whether a triangle of the mesh's own corners is drawn as it is: neither cut at the near plane nor split (Piece).
            bool Whole(int a, int b, int c)
            {
                if (_behind[a] || _behind[b] || _behind[c])
                    return false;
                double sa = _scale[a], sb = _scale[b], sc = _scale[c];
                return !(Math.Max(sa, Math.Max(sb, sc)) > SplitScaleRatio * Math.Min(sa, Math.Min(sb, sc))
                    && Math.Max(Length(_sx[a] - _sx[b], _sy[a] - _sy[b]), Math.Max(Length(_sx[b] - _sx[c], _sy[b] - _sy[c]), Length(_sx[c] - _sx[a], _sy[c] - _sy[a]))) > SplitPx);
            }

            // A corner of the ground of a site as Piece puts it, worked out once a build.
            ref SDL.Vertex GroundVertex(int corner)
            {
                ref var vertex = ref _groundCorners[corner];
                if (_groundCornerOf[corner] != _builds)
                {
                    _groundCornerOf[corner] = _builds;
                    var g = GroundCorner(corner);
                    float light = Math.Min(1f, g.Hull.X);
                    vertex = new SDL.Vertex
                    {
                        Position = new SDL.FPoint { X = _sx[corner], Y = _sy[corner] },
                        Color = new SDL.FColor { R = light, G = light, B = light, A = alpha },
                        TexCoord = new SDL.FPoint { X = g.Uv.X, Y = g.Uv.Y },
                    };
                }
                return ref vertex;
            }

            // A corner of the skin where Piece would put it, worked out once a build.
            ref SeenCorner Seen(int i)
            {
                ref var seen = ref _skinSeen[i];
                if (_skinSeenOf[i] != _builds)
                {
                    _skinSeenOf[i] = _builds;
                    var at = skinPlaces[i];
                    double x = at.X, y = at.Y, z = at.Z - (x * x + y * y) / r2;
                    double vx = from.X + e.X * x + n.X * y + u.X * z, vy = from.Y + e.Y * x + n.Y * y + u.Y * z, vz = from.Z + e.Z * x + n.Z * y + u.Z * z;
                    double s = Scale(vz);
                    seen = new SeenCorner { Z = vz, Scale = s, X = (float)(ox + vx * s * ppm), Y = (float)(oy - vy * s * ppm) };
                }
                return ref seen;
            }

            // A site frame point (metres) in the view, from what the eye looks at, bent down to the sphere.
            Vector3 View(in SkinCorner corner)
            {
                double x = corner.At.X, y = corner.At.Y, z = corner.At.Z - (x * x + y * y) / r2;
                return new Vector3(from.X + e.X * x + n.X * y + u.X * z, from.Y + e.Y * x + n.Y * y + u.Y * z, from.Z + e.Z * x + n.Z * y + u.Z * z);
            }

            // A piece on screen. In perspective: cut off at the near plane, the part in front kept, and split in four while its corners are
            // seen at scales far apart and it is big on screen; past MaxSplits a corner behind the near plane takes the plane's scale.
            // On the ground of a site (onGround), the piece goes to the ground's own call, its corners' Uv on the baked ground, each lit by its
            // own light (Hull.X).
            void Piece(in SkinCorner a, in SkinCorner b, in SkinCorner c, int level, SDL.FColor colour, int splits, bool onGround = false)
            {
                if (!perspective)
                {
                    Room(onGround);
                    PutAt(0, a, level, colour, onGround);
                    PutAt(1, b, level, colour, onGround);
                    PutAt(2, c, level, colour, onGround);
                    Done(onGround);
                    return;
                }
                Vector3 va = View(a), vb = View(b), vc = View(c);
                bool behindA = va.Z >= near, behindB = vb.Z >= near, behindC = vc.Z >= near;
                if (behindA && behindB && behindC)
                    return;
                if ((behindA || behindB || behindC) && splits < MaxSplits)
                {
                    Span<SkinCorner> corner = stackalloc SkinCorner[3] { a, b, c };
                    Span<double> depth = stackalloc double[3] { va.Z, vb.Z, vc.Z };
                    Span<SkinCorner> kept = stackalloc SkinCorner[4];
                    int m = 0;
                    // Just in front of the plane, so the cut corners are in front of it.
                    double cut = near - 1e-6 * eyeM;
                    for (int i = 0; i < 3; i++)
                    {
                        int j = (i + 1) % 3;
                        bool inI = depth[i] < near, inJ = depth[j] < near;
                        if (inI)
                            kept[m++] = corner[i];
                        if (inI != inJ)
                            kept[m++] = SkinCorner.Mix(corner[i], corner[j], (float)((cut - depth[i]) / (depth[j] - depth[i])));
                    }
                    for (int i = 1; i + 1 < m; i++)
                        Piece(kept[0], kept[i], kept[i + 1], level, colour, splits + 1, onGround);
                    return;
                }
                double sa = Scale(va.Z), sb = Scale(vb.Z), sc = Scale(vc.Z);
                float ax = (float)(ox + va.X * sa * ppm), ay = (float)(oy - va.Y * sa * ppm);
                float bx = (float)(ox + vb.X * sb * ppm), by = (float)(oy - vb.Y * sb * ppm);
                float cxs = (float)(ox + vc.X * sc * ppm), cys = (float)(oy - vc.Y * sc * ppm);
                if (splits < MaxSplits && Math.Max(sa, Math.Max(sb, sc)) > SplitScaleRatio * Math.Min(sa, Math.Min(sb, sc))
                    && Math.Max(Length(ax - bx, ay - by), Math.Max(Length(bx - cxs, by - cys), Length(cxs - ax, cys - ay))) > SplitPx)
                {
                    SkinCorner ab = SkinCorner.Mix(a, b, 0.5f), bc = SkinCorner.Mix(b, c, 0.5f), ca = SkinCorner.Mix(c, a, 0.5f);
                    Piece(a, ab, ca, level, colour, splits + 1, onGround);
                    Piece(ab, b, bc, level, colour, splits + 1, onGround);
                    Piece(ca, bc, c, level, colour, splits + 1, onGround);
                    Piece(ab, bc, ca, level, colour, splits + 1, onGround);
                    return;
                }
                Room(onGround);
                Put(0, ax, ay, a, level, colour, onGround);
                Put(1, bx, by, b, level, colour, onGround);
                Put(2, cxs, cys, c, level, colour, onGround);
                Done(onGround);
            }

            static double Length(double x, double y) => Math.Sqrt(x * x + y * y);

            void PutAt(int v, in SkinCorner corner, int level, SDL.FColor colour, bool onGround)
            {
                double x = corner.At.X, y = corner.At.Y, z = corner.At.Z - (x * x + y * y) / r2;
                Put(v, (float)(ox + (e.X * x + n.X * y + u.X * z) * ppm), (float)(oy - (e.Y * x + n.Y * y + u.Y * z) * ppm), corner, level, colour, onGround);
            }

            void Put(int v, float x, float y, in SkinCorner corner, int level, SDL.FColor colour, bool onGround)
            {
                if (onGround)
                {
                    float light = Math.Min(1f, corner.Hull.X);
                    _groundVertices[3 * _groundDrawn + v] = new SDL.Vertex
                    {
                        Position = new SDL.FPoint { X = x, Y = y },
                        Color = new SDL.FColor { R = light, G = light, B = light, A = colour.A },
                        TexCoord = new SDL.FPoint { X = corner.Uv.X, Y = corner.Uv.Y },
                    };
                    return;
                }
                var uv = ColonyTextureAtlas.At(corner.Uv, level);
                _vertices[3 * _drawn + v] = new SDL.Vertex
                {
                    Position = new SDL.FPoint { X = x, Y = y },
                    Color = colour,
                    TexCoord = new SDL.FPoint { X = uv.X, Y = uv.Y },
                };
            }

            void Done(bool onGround)
            {
                if (onGround)
                    _groundDrawn++;
                else
                    _drawn++;
            }

            void Room(bool onGround = false)
            {
                if (onGround)
                {
                    if (_groundVertices.Length < 3 * (_groundDrawn + 1))
                        Grow(ref _groundVertices, ref _groundIndices, Math.Max(3 * lands, 2 * _groundVertices.Length));
                    return;
                }
                if (_vertices.Length < 3 * (_drawn + 1))
                    Grow(ref _vertices, ref _indices, Math.Max(3 * tris, 2 * _vertices.Length));
            }
        }

        /// <summary>
        /// Builds <paramref name="patch"/> as seen from close by, over and over and to nowhere, on a background thread: the runtime compiles code in
        /// full only once it has run many times, and until then a colony flown to for the first time takes several times as long a frame.
        /// </summary>
        internal static void WarmUp(ColonyGroundPatch patch)
        {
            // Seen from 30° over the horizon; without its ground, so that no texture is baked for this.
            var up = new Vector3(0, Math.Sqrt(3) / 2, 0.5);
            var frame = new ColonySurfaceFrame(up, new Vector3(1, 0, 0), new Vector3(0, 0.5, -Math.Sqrt(3) / 2), 6e6);
            var eye = new SurfaceEye(up * frame.RadiusM, patch.SpanM);
            var renderer = new ColonyPatchRenderer();
            var bare = patch with { Ground = null };
            for (int i = 0; i < WarmUpBuilds; i++)
            {
                renderer.Build(bare, frame, i, 0, 1, (0, 0, 1), (120, 110, 100), 1, true, eye);
                // The full compiling waits for a pause in the first.
                Thread.Sleep(10);
            }
        }

        const int WarmUpBuilds = 80;

        static void Grow(ref SDL.Vertex[] vertices, ref int[] indices, int size)
        {
            int had = indices.Length;
            Array.Resize(ref vertices, size);
            Array.Resize(ref indices, size);
            for (int i = had; i < size; i++)
                indices[i] = i;
        }

        // How much further back the ground of a site, then its roads, are sorted than anything else (more than Under gives).
        const float GroundFirst = 3e6f, WaysNext = 2e6f;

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
            // The ground first, in one call with its baked texture (vertex colours alone should it not be made), then all on it with the atlas.
            if (_groundDrawn > 0 && _groundPatch != null)
                SDL.RenderGeometry(renderer, GroundTextures.Texture(renderer, _groundPatch, _groundColour), _groundVertices, _groundDrawn * 3, _groundIndices, _groundDrawn * 3);
            if (_drawn > 0)
                SDL.RenderGeometry(renderer, ColonyTextureAtlas.Shared.Texture(renderer), _vertices, _drawn * 3, _indices, _drawn * 3);
        }
    }
}
