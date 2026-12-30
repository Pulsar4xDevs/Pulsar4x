using System;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Draws a round body that is big on screen: a grid of small cells over the part of its disc inside the window, each grid
    /// point taken back from the screen onto the sphere (view frame, then body frame) for its texture coordinate and its light.
    /// The cells stay a few pixels across however big the body is, so the light and the texture run smoothly (a
    /// <see cref="SphereMesh"/> this big shows its triangles as facets). Grid points outside the disc are pulled in onto the
    /// limb. The texture wraps in u (SDL's wrap address mode), so a cell across longitude ±180° takes the short way over the map.
    /// The same frames, texture coordinates and light as <see cref="SphereDrawer"/>. Where the texture is coarser than a few
    /// pixels on screen (a planet at a ship's zoom), a fine brightness noise in the body frame stands in for the detail it
    /// lacks: a few octaves from about three cells up, picked by the scale on screen and faded in and out at the ends, so the
    /// grain stays put on the ground as the zoom changes. Closer still the detail textures of <see cref="GroundDetail"/> take over from
    /// most of that noise. Scratch buffers per instance; UI thread only.
    /// </summary>
    public sealed class SpherePatch
    {
        /// <summary>The smallest grid cell, pixels.</summary>
        public const double MinCellPx = 8;
        /// <summary>Cells over a big window before they grow past <see cref="MinCellPx"/>.</summary>
        public const int MaxCells = 12000;

        /// <summary>The detail noise's brightness swing per unit of noise (the noise's spread is about 0.35, so about ±10 %).</summary>
        public const double DetailAmplitude = 0.3;
        /// <summary>The share of the detail noise left under the full detail textures: enough to vary the ground from tile to tile.</summary>
        const double NoiseUnderDetail = 0.4;

        /// <summary>False lays the clouds flat on the ground, with no shift between the two.</summary>
        public const bool CloudParallax = true;
        /// <summary>How high the clouds are drawn over the ground, body radii (well above real ones, 0.001, so the shift is seen).</summary>
        public const double CloudHeightRadii = 0.006;

        /// <summary>Octaves of detail noise (one more is fading in or out).</summary>
        const int DetailOctaves = 2;
        /// <summary>The finest detail octave's lattice spacing, in grid cells.</summary>
        const double DetailFinestCells = 3;
        // The detail noise's tables: a permutation (doubled) and a value in -1 to 1 per lattice hash.
        static readonly int[] s_perm = new int[512];
        static readonly float[] s_values = new float[256];

        static SpherePatch()
        {
            uint state = 0x2545F491u; // any non-zero seed
            uint Next()
            {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                return state;
            }
            var p = new int[256];
            for (int i = 0; i < 256; i++)
            {
                p[i] = i;
                s_values[i] = (Next() % 20001) / 10000f - 1;
            }
            for (int i = 255; i > 0; i--)
            {
                int j = (int)(Next() % (uint)(i + 1));
                (p[i], p[j]) = (p[j], p[i]);
            }
            for (int i = 0; i < 512; i++)
                s_perm[i] = p[i & 255];
        }

        /// <summary>Value noise at (x, y, z), -1 to 1, smooth between integer lattice points. Not <see cref="SphereNoise"/>:
        /// this one is a handful of table reads with no calls, which matters in a Debug build at ten thousand points a frame.</summary>
        public static float DetailNoise(double x, double y, double z)
        {
            double fx = Math.Floor(x), fy = Math.Floor(y), fz = Math.Floor(z);
            int X = (int)(long)fx & 255, Y = (int)(long)fy & 255, Z = (int)(long)fz & 255;
            float tx = (float)(x - fx), ty = (float)(y - fy), tz = (float)(z - fz);
            float u = tx * tx * (3 - 2 * tx), v = ty * ty * (3 - 2 * ty), w = tz * tz * (3 - 2 * tz);
            var p = s_perm;
            var h = s_values;
            int a = p[X] + Y, aa = p[a] + Z, ab = p[a + 1] + Z;
            int b = p[X + 1] + Y, ba = p[b] + Z, bb = p[b + 1] + Z;
            float x00 = h[p[aa]] + u * (h[p[ba]] - h[p[aa]]);
            float x10 = h[p[ab]] + u * (h[p[bb]] - h[p[ab]]);
            float x01 = h[p[aa + 1]] + u * (h[p[ba + 1]] - h[p[aa + 1]]);
            float x11 = h[p[ab + 1]] + u * (h[p[bb + 1]] - h[p[ab + 1]]);
            float y0 = x00 + v * (x10 - x00), y1 = x01 + v * (x11 - x01);
            return y0 + w * (y1 - y0);
        }
        readonly double[] _octaveFrequency = new double[DetailOctaves + 1];
        readonly double[] _octaveWeight = new double[DetailOctaves + 1];

        SDL.Vertex[] _verts = Array.Empty<SDL.Vertex>();
        float[] _noise = Array.Empty<float>();
        int[] _indices = Array.Empty<int>();
        int _count;
        int _vertexCount;

        // What the grid was last built for: the same again (paused, or between game ticks with the camera still) draws it
        // as it is.
        readonly record struct Inputs(IntPtr Texture, int TextureWidth, double Cx, double Cy, double RadiusPx, int ViewW, int ViewH,
            BodyAxes Axes, (double x, double y, double z) Light, (byte r, byte g, byte b) Colour, SurfaceShade Shade, LimbHaze Haze, float GroundAlpha);
        Inputs? _built;

        /// <summary>True when the last <see cref="Draw"/> reused the grid built the frame before.</summary>
        public bool LastReused { get; private set; }

        /// <summary>Triangles drawn in the last <see cref="Draw"/>.</summary>
        public int LastTriangles { get; private set; }

        /// <summary>The body-frame direction of the visible surface at screen point (sx, sy) of a sphere centred at (cx, cy); a
        /// point outside the disc gives the limb point toward it.</summary>
        public static (double x, double y, double z) ScreenToBody(double sx, double sy, double cx, double cy, double radiusPx, in BodyAxes axes)
        {
            double dx = (sx - cx) / radiusPx, dy = (cy - sy) / radiusPx;
            double r2 = dx * dx + dy * dy;
            if (r2 > 1)
            {
                double s = 1 / Math.Sqrt(r2);
                dx *= s;
                dy *= s;
                r2 = 1;
            }
            return axes.ToBody(dx, dy, Math.Sqrt(Math.Max(0, 1 - r2)));
        }

        /// <summary>The texture coordinate of a body-frame direction, as <see cref="SphereMesh"/> lays it: u 0 at longitude
        /// -180°, v 0 at the north pole.</summary>
        public static (double u, double v) Uv(double x, double y, double z)
            => (0.5 + Math.Atan2(y, x) * InvTwoPi, 0.5 - Math.Asin(Math.Clamp(z, -1, 1)) * InvPi);

        const double InvTwoPi = 0.5 / Math.PI, InvPi = 1 / Math.PI;

        /// <summary>How much detail noise a sphere of <paramref name="radiusPx"/> gets with a texture <paramref name="textureWidth"/>
        /// texels round (0: none): none while a texel is up to 2 px on screen, all from 8 px, and all with no texture.</summary>
        public static double DetailWeight(double radiusPx, int textureWidth)
        {
            if (textureWidth <= 0)
                return 1;
            double t = Math.Clamp((Math.Log2(2 * Math.PI * radiusPx / textureWidth) - 1) / 2, 0, 1);
            return t * t * (3 - 2 * t);
        }

        /// <summary>
        /// Draws the sphere centred at (cx, cy) with radius <paramref name="radiusPx"/>, the part inside a window of
        /// <paramref name="viewW"/> × <paramref name="viewH"/>, the body turned by <paramref name="axes"/> (body axes in the view).
        /// <paramref name="lightView"/> is the unit view direction toward the star ((0, 0, 0) lights it fully; a star itself passes
        /// the direction to the viewer, which gives its limb darkening). <paramref name="shade"/> darkens it further (the rings'
        /// shadow); <paramref name="haze"/> adds the air's haze over the ground near the limb and its glow above. With no <paramref name="texture"/> the sphere takes <paramref name="colour"/>;
        /// <paramref name="textureWidth"/> is the texture's width in texels (for the detail noise). Over the detail tiles
        /// <paramref name="under"/> and <paramref name="over"/> come the close-up detail textures of <paramref name="look"/>, then
        /// <paramref name="clouds"/>, a little above the ground.
        /// </summary>
        public void Draw(IntPtr renderer, IntPtr texture, int textureWidth, double cx, double cy, double radiusPx, int viewW, int viewH,
            in BodyAxes axes, (double x, double y, double z) lightView, (byte r, byte g, byte b) colour, in SurfaceShade shade = default,
            in LimbHaze haze = default, in DetailOverlay under = default, in DetailOverlay over = default, in CloudLayer clouds = default,
            in GroundLook look = default)
        {
            float groundAlpha = look.GroundTexture != IntPtr.Zero ? look.Alpha : 0;
            var inputs = new Inputs(texture, textureWidth, cx, cy, radiusPx, viewW, viewH, axes, lightView, colour, shade, haze, groundAlpha);
            LastReused = inputs == _built;
            if (!LastReused)
            {
                Build(texture, textureWidth, cx, cy, radiusPx, viewW, viewH, axes, lightView, colour, shade, haze, groundAlpha);
                _built = inputs;
                _underOf = default;
                _cloudsOf = default;
            }
            LastTriangles = _count / 3;
            LastDetailPasses = 0;
            if (_count == 0)
                return;
            // A detail tile opaque at every grid point hides all under it (the surface, the tile it replaces): those
            // passes are left out, the same picture for less work close up.
            if (!LastReused || over != _overOf)
            {
                _overLeast = OverlayVertices(over, _verts, ref _overVerts);
                _overOf = over;
            }
            bool covered = _overLeast >= 1;
            if (!covered)
            {
                if (texture != IntPtr.Zero)
                    SDL.SetRenderTextureAddressMode(renderer, SDL.TextureAddressMode.Wrap, SDL.TextureAddressMode.Clamp);
                SDL.RenderGeometry(renderer, texture, _verts, _vertexCount, _indices, _count);
                if (texture != IntPtr.Zero)
                    SDL.SetRenderTextureAddressMode(renderer, SDL.TextureAddressMode.Auto, SDL.TextureAddressMode.Auto);
                if (under.Texture != IntPtr.Zero && under.Alpha > 0)
                {
                    if (under != _underOf)
                    {
                        OverlayVertices(under, _verts, ref _overlay);
                        _underOf = under;
                    }
                    SDL.RenderGeometry(renderer, under.Texture, _overlay, _vertexCount, _indices, _count);
                }
            }
            if (over.Texture != IntPtr.Zero && over.Alpha > 0)
                SDL.RenderGeometry(renderer, over.Texture, _overVerts, _vertexCount, _indices, _count);
            if (groundAlpha > 0)
                DrawGroundDetail(renderer, look, radiusPx);
            if (clouds.Texture != IntPtr.Zero && clouds.Alpha > 0)
                DrawClouds(renderer, clouds, look, cx, cy, radiusPx, axes);
            if (haze.Active)
            {
                SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Blend);
                SDL.RenderGeometry(renderer, IntPtr.Zero, _hazeVerts, _vertexCount, _indices, _count);
                if (_glowCount > 0)
                    SDL.RenderGeometry(renderer, IntPtr.Zero, _glow, _glowVerts, _glowIndices, _glowCount);
            }
        }

        SDL.Vertex[] _overlay = Array.Empty<SDL.Vertex>(), _overVerts = Array.Empty<SDL.Vertex>();
        // What the tiles' and the clouds' vertices were last worked out for, since the grid was built.
        DetailOverlay _overOf, _underOf;
        float _overLeast;
        CloudLayer _cloudsOf;
        bool _cloudOverShown, _cloudUnderShown;
        /// <summary>How far in from a detail tile's edge (a share of its size) it fades from nothing to full.</summary>
        const double OverlayEdge = 0.08;

        /// <summary>A detail tile's (map-zoom item 7) vertices over the grid <paramref name="grid"/> into <paramref name="buffer"/>: the same positions and
        /// light, the tile's texture coordinates from each vertex's latitude and longitude, faded out toward the tile's edges.
        /// Returns the least alpha over them, 0 with no tile.</summary>
        float OverlayVertices(in DetailOverlay overlay, SDL.Vertex[] grid, ref SDL.Vertex[] buffer)
        {
            if (overlay.Texture == IntPtr.Zero || !(overlay.Alpha > 0) || _count == 0)
                return 0;
            if (buffer.Length < _vertexCount)
                buffer = new SDL.Vertex[_verts.Length];
            var b = overlay.Bounds;
            float least = 1;
            for (int v = 0; v < _vertexCount; v++)
            {
                var src = grid[v];
                double lon = (src.TexCoord.X - 0.5) * 360, lat = (0.5 - src.TexCoord.Y) * 180;
                var (u, w) = b.Uv(lat, lon);
                double edge = Math.Min(Math.Min(u, 1 - u), Math.Min(w, 1 - w));
                float a = overlay.Alpha * (float)Math.Clamp(edge / OverlayEdge, 0, 1);
                src.TexCoord = new SDL.FPoint { X = (float)Math.Clamp(u, 0, 1), Y = (float)Math.Clamp(w, 0, 1) };
                src.Color.A = a * src.Color.A;
                least = Math.Min(least, src.Color.A);
                buffer[v] = src;
            }
            return least;
        }

        SDL.Vertex[] _cloudVerts = Array.Empty<SDL.Vertex>(), _cloudUnder = Array.Empty<SDL.Vertex>(), _cloudOver = Array.Empty<SDL.Vertex>();

        /// <summary>
        /// How far toward the middle of the disc (a share of the way) the ground under a cloud seen at a point lies from it: the clouds are
        /// <see cref="CloudHeightRadii"/> above the ground, so the further from the middle the more slantwise they are seen. It goes back to
        /// none at the limb (<paramref name="toViewer"/>: the cosine there of the normal and the line to the viewer), where the grid ends.
        /// </summary>
        public static double CloudShift(double toViewer) => CloudParallax ? CloudHeightRadii * PlanetaryTraffic.Smooth(toViewer / 0.3) : 0;

        // The body-frame direction under the cloud seen at a grid point (a screen position).
        static (double x, double y, double z) CloudAt(in SDL.FPoint at, double cx, double cy, double radiusPx, in BodyAxes axes)
        {
            double dx = (at.X - cx) / radiusPx, dy = (cy - at.Y) / radiusPx;
            double k = 1 - CloudShift(Math.Sqrt(Math.Max(0, 1 - dx * dx - dy * dy)));
            dx *= k;
            dy *= k;
            return axes.ToBody(dx, dy, Math.Sqrt(Math.Max(0, 1 - dx * dx - dy * dy)));
        }

        /// <summary>The clouds over the grid: the same vertices and light, the texture coordinates of what is under each cloud. The
        /// whole-sphere texture (wrapping in u, as the surface's) shows where the finer tiles do not, and the close-up billows lie over
        /// both where there is cloud.</summary>
        void DrawClouds(IntPtr renderer, in CloudLayer clouds, in GroundLook look, double cx, double cy, double radiusPx, in BodyAxes axes)
        {
            bool over = _cloudOverShown, under = _cloudUnderShown;
            if (clouds != _cloudsOf)
            {
                _cloudsOf = clouds;
                if (_cloudVerts.Length < _vertexCount)
                    _cloudVerts = new SDL.Vertex[_verts.Length];
                for (int v = 0; v < _vertexCount; v++)
                {
                    var src = _verts[v];
                    var (x, y, z) = CloudAt(src.Position, cx, cy, radiusPx, axes);
                    var (tu, tv) = Uv(x, y, z);
                    // On the ground's side of the seam.
                    src.TexCoord = new SDL.FPoint { X = (float)(tu + Math.Round(src.TexCoord.X - tu)), Y = (float)tv };
                    _cloudVerts[v] = src;
                }
                _cloudOverShown = over = OverlayVertices(clouds.Over, _cloudVerts, ref _cloudOver) >= 0 && clouds.Over is { Texture: not 0, Alpha: > 0 };
                _cloudUnderShown = under = OverlayVertices(clouds.Under, _cloudVerts, ref _cloudUnder) >= 0 && clouds.Under is { Texture: not 0, Alpha: > 0 };
                for (int v = 0; v < _vertexCount; v++)
                {
                    float left = 1;
                    if (over)
                    {
                        left = 1 - _cloudOver[v].Color.A;
                        _cloudOver[v].Color.A *= clouds.Show;
                    }
                    if (under)
                    {
                        float a = _cloudUnder[v].Color.A;
                        _cloudUnder[v].Color.A = a * left * clouds.Show;
                        left *= 1 - a;
                    }
                    _cloudVerts[v].Color.A = clouds.Alpha * left * clouds.Show;
                }
            }
            SDL.SetRenderTextureAddressMode(renderer, SDL.TextureAddressMode.Wrap, SDL.TextureAddressMode.Clamp);
            SDL.RenderGeometry(renderer, clouds.Texture, _cloudVerts, _vertexCount, _indices, _count);
            SDL.SetRenderTextureAddressMode(renderer, SDL.TextureAddressMode.Auto, SDL.TextureAddressMode.Auto);
            if (under)
                SDL.RenderGeometry(renderer, clouds.Under.Texture, _cloudUnder, _vertexCount, _indices, _count);
            if (over)
                SDL.RenderGeometry(renderer, clouds.Over.Texture, _cloudOver, _vertexCount, _indices, _count);

            float billows = look.Alpha * clouds.Alpha * clouds.Show;
            if (look.GroundTexture == IntPtr.Zero || look.CloudTexture == IntPtr.Zero || look.Cover == null || billows <= 0)
                return;
            if (_coverOf != look.Cover)
                for (int k = 0; k < _detailCount; k++)
                    _cover[k] = look.Cover(_cloudPoints[k].X, _cloudPoints[k].Y, _cloudPoints[k].Z);
            _coverOf = look.Cover;
            DrawDetail(renderer, look.CloudTexture, _cloudPoints, radiusPx, billows, _cover, false);
        }

        // ---- close-up detail textures (GroundDetail) ----

        // They are laid on a coarser grid than the ground's, every DetailStep-th point of it: a flat tile needs no more. For each point:
        // its body-frame direction, that under the cloud seen there, its place on screen, its light, how squarely it faces the viewer (0
        // to 1, for the fade at the limb), and how much water and cloud lie there.
        const int DetailStep = 4;
        (double X, double Y, double Z)[] _points = Array.Empty<(double, double, double)>(), _cloudPoints = Array.Empty<(double, double, double)>();
        SDL.Vertex[] _detailVerts = Array.Empty<SDL.Vertex>();
        float[] _facing = Array.Empty<float>(), _water = Array.Empty<float>(), _cover = Array.Empty<float>();
        int[] _detailIndices = Array.Empty<int>();
        (float X, float Y, float Z)[] _planes = Array.Empty<(float, float, float)>();
        int _detailCount, _detailIndexCount;
        // What _water and _cover were last filled from, since the grid was built.
        Func<double, double, double, float>? _waterOf, _coverOf;

        /// <summary>Detail texture passes drawn in the last <see cref="Draw"/>, for the tests.</summary>
        public int LastDetailPasses { get; private set; }

        void BuildDetailGrid(int cols, int rows, double cx, double cy, double radiusPx, in BodyAxes axes, (double x, double y, double z) light,
            in SurfaceShade shade)
        {
            _waterOf = _coverOf = null;
            int across = (cols - 2) / DetailStep + 2, down = (rows - 2) / DetailStep + 2;
            _detailCount = across * down;
            _detailIndexCount = 6 * (across - 1) * (down - 1);
            if (_detailVerts.Length < _detailCount)
            {
                _detailVerts = new SDL.Vertex[_detailCount];
                _points = new (double, double, double)[_detailCount];
                _cloudPoints = new (double, double, double)[_detailCount];
                _facing = new float[_detailCount];
                _water = new float[_detailCount];
                _cover = new float[_detailCount];
                _planes = new (float, float, float)[_detailCount];
            }
            if (_detailIndices.Length < _detailIndexCount)
                _detailIndices = new int[_detailIndexCount];
            bool lit = light != (0, 0, 0);
            for (int j = 0, n = 0; j < down; j++)
                for (int i = 0; i < across; i++)
                {
                    int k = j * across + i;
                    var at = _verts[Math.Min(j * DetailStep, rows - 1) * cols + Math.Min(i * DetailStep, cols - 1)].Position;
                    double dx = (at.X - cx) / radiusPx, dy = (cy - at.Y) / radiusPx, dz = Math.Sqrt(Math.Max(0, 1 - dx * dx - dy * dy));
                    _points[k] = axes.ToBody(dx, dy, dz);
                    _cloudPoints[k] = CloudAt(at, cx, cy, radiusPx, axes);
                    _facing[k] = (float)PlanetaryTraffic.Smooth((dz - 0.1) / 0.3);
                    float bright = lit ? SphereDrawer.Shade(dx * light.x + dy * light.y + dz * light.z) : 1;
                    if (shade.Active)
                        bright *= shade.At(dx, dy, dz);
                    _detailVerts[k] = new SDL.Vertex { Position = at, Color = new SDL.FColor { R = bright, G = bright, B = bright } };
                    if (i == across - 1 || j == down - 1)
                        continue;
                    _detailIndices[n++] = k;
                    _detailIndices[n++] = k + 1;
                    _detailIndices[n++] = k + across;
                    _detailIndices[n++] = k + 1;
                    _detailIndices[n++] = k + across + 1;
                    _detailIndices[n++] = k + across;
                }
        }

        void DrawGroundDetail(IntPtr renderer, in GroundLook look, double radiusPx)
        {
            if (look.Water == null)
            {
                DrawDetail(renderer, look.GroundTexture, _points, radiusPx, look.Alpha, null, false);
                return;
            }
            if (_waterOf != look.Water)
                for (int k = 0; k < _detailCount; k++)
                    _water[k] = look.Water(_points[k].X, _points[k].Y, _points[k].Z);
            _waterOf = look.Water;
            DrawDetail(renderer, look.GroundTexture, _points, radiusPx, look.Alpha, _water, true);
            if (look.OceanTexture != IntPtr.Zero)
                DrawDetail(renderer, look.OceanTexture, _points, radiusPx, look.Alpha, _water, false);
        }

        // One detail texture over the body at `alpha`, by `share` (or what it leaves: rest), at each tile size and layout that shows.
        void DrawDetail(IntPtr renderer, IntPtr texture, (double X, double Y, double Z)[] points, double radiusPx, float alpha, float[]? share, bool rest)
        {
            Span<(double Frequency, double Weight)> octaves = stackalloc (double, double)[GroundDetail.OctaveCount];
            GroundDetail.Octaves(radiusPx, octaves);
            var middle = points[_detailCount / 2];
            SDL.SetRenderTextureAddressMode(renderer, SDL.TextureAddressMode.Wrap, SDL.TextureAddressMode.Wrap);
            // A layout that shows nowhere on the grid draws nothing.
            Span<bool> shows = stackalloc bool[3];
            for (int k = 0; k < _detailCount; k++)
            {
                var (x, y, z) = points[k];
                var planes = GroundDetail.PlaneWeights(x, y, z);
                _planes[k] = planes;
                shows[0] |= planes.X != 0;
                shows[1] |= planes.Y != 0;
                shows[2] |= planes.Z != 0;
            }
            for (int plane = 0; plane < 3; plane++)
                foreach (var (frequency, weight) in octaves)
                {
                    if (!shows[plane])
                        continue;
                    // Counted from the tile in the middle of the window, so the coordinates stay small enough for a float.
                    var (u0, v0) = GroundDetail.TileAt(plane, middle.X, middle.Y, middle.Z, frequency);
                    u0 = Math.Floor(u0);
                    v0 = Math.Floor(v0);
                    bool any = false;
                    for (int k = 0; k < _detailCount; k++)
                    {
                        var (x, y, z) = points[k];
                        var planes = _planes[k];
                        float a = (plane == 0 ? planes.X : plane == 1 ? planes.Y : planes.Z) * _facing[k] * (float)weight * alpha;
                        if (share != null)
                            a *= rest ? 1 - share[k] : share[k];
                        any |= a > 0.004f;
                        var (u, v) = GroundDetail.TileAt(plane, x, y, z, frequency);
                        _detailVerts[k].Color.A = a;
                        _detailVerts[k].TexCoord = new SDL.FPoint { X = (float)(u - u0), Y = (float)(v - v0) };
                    }
                    if (!any)
                        continue;
                    SDL.RenderGeometry(renderer, texture, _detailVerts, _detailCount, _detailIndices, _detailIndexCount);
                    LastDetailPasses++;
                }
            SDL.SetRenderTextureAddressMode(renderer, SDL.TextureAddressMode.Auto, SDL.TextureAddressMode.Auto);
        }

        // The haze over the grid (same positions, the air's colour, see-through) and the glow above the limb.
        SDL.Vertex[] _hazeVerts = Array.Empty<SDL.Vertex>();
        int _gridVerts;
        SDL.Vertex[] _glow = Array.Empty<SDL.Vertex>();
        int[] _glowIndices = Array.Empty<int>();
        int _glowVerts, _glowCount;
        const int GlowSegments = 160;

        void Build(IntPtr texture, int textureWidth, double cx, double cy, double radiusPx, int viewW, int viewH,
            in BodyAxes axes, (double x, double y, double z) lightView, (byte r, byte g, byte b) colour, in SurfaceShade shade, in LimbHaze haze,
            float groundAlpha)
        {
            _count = 0;
            double x0 = Math.Max(0, cx - radiusPx), x1 = Math.Min(viewW, cx + radiusPx);
            double y0 = Math.Max(0, cy - radiusPx), y1 = Math.Min(viewH, cy + radiusPx);
            if (x1 <= x0 || y1 <= y0)
                return;
            double cell = Math.Max(MinCellPx, Math.Sqrt((x1 - x0) * (y1 - y0) / MaxCells));
            int nx = Math.Max(1, (int)Math.Ceiling((x1 - x0) / cell));
            int ny = Math.Max(1, (int)Math.Ceiling((y1 - y0) / cell));
            double stepX = (x1 - x0) / nx, stepY = (y1 - y0) / ny;
            int cols = nx + 1, rows = ny + 1;
            int gridVerts = cols * rows;
            // Room for the grid, plus copies of the vertices of cells across the seam.
            int need = gridVerts + 6 * (2 * (nx + ny) + 8);
            if (_verts.Length < need)
                _verts = new SDL.Vertex[need];
            if (_indices.Length < 6 * nx * ny)
                _indices = new int[6 * nx * ny];
            if (_noise.Length < gridVerts)
                _noise = new float[gridVerts];

            var (ax, ay, az) = (axes.X, axes.Y, axes.Z);
            var (lx, ly, lz) = lightView;
            bool lit = lx != 0 || ly != 0 || lz != 0;
            _gridVerts = gridVerts;
            if (haze.Active && _hazeVerts.Length < _verts.Length)
                _hazeVerts = new SDL.Vertex[_verts.Length];
            float hr = haze.Colour.r / 255f, hg = haze.Colour.g / 255f, hb = haze.Colour.b / 255f;
            float cr = texture != IntPtr.Zero ? 1 : colour.r / 255f;
            float cg = texture != IntPtr.Zero ? 1 : colour.g / 255f;
            float cb = texture != IntPtr.Zero ? 1 : colour.b / 255f;

            // The detail octaves: lattice spacing radiusPx / frequency, the finest about DetailFinestCells cells. The finest fades
            // in and the coarsest out as the zoom moves between powers of two.
            double detail = DetailAmplitude * DetailWeight(radiusPx, texture != IntPtr.Zero ? textureWidth : 0) * (1 - (1 - NoiseUnderDetail) * groundAlpha);
            double finest = Math.Log2(radiusPx / (DetailFinestCells * cell));
            int topOctave = (int)Math.Floor(finest);
            double fade = finest - topOctave, norm = 0;
            for (int o = 0; o <= DetailOctaves; o++)
            {
                int octave = topOctave - o;
                double w = octave < 0 ? 0 : o == 0 ? fade : o == DetailOctaves ? 1 - fade : 1;
                _octaveFrequency[o] = Math.Pow(2, octave);
                _octaveWeight[o] = w;
                norm += w * w;
            }
            if (norm <= 0)
                detail = 0;
            else
                detail /= Math.Sqrt(norm);

            for (int j = 0; j < rows; j++)
            {
                double sy = y0 + j * stepY;
                for (int i = 0; i < cols; i++)
                {
                    double px = x0 + i * stepX, py = sy;
                    double dx = (px - cx) / radiusPx, dy = (cy - py) / radiusPx;
                    double r2 = dx * dx + dy * dy;
                    if (r2 > 1)
                    {
                        // Onto the limb.
                        double s = 1 / Math.Sqrt(r2);
                        dx *= s;
                        dy *= s;
                        r2 = 1;
                        px = cx + dx * radiusPx;
                        py = cy - dy * radiusPx;
                    }
                    double dz = Math.Sqrt(Math.Max(0, 1 - r2));
                    // axes.ToBody and Uv written out: this loop runs for every grid point whenever anything moves.
                    double bx = ax.x * dx + ax.y * dy + ax.z * dz;
                    double by = ay.x * dx + ay.y * dy + ay.z * dz;
                    double bz = az.x * dx + az.y * dy + az.z * dz;
                    double toStar = dx * lx + dy * ly + dz * lz;
                    float k = lit ? SphereDrawer.Shade(toStar) : 1;
                    if (shade.Active)
                        k *= shade.At(dx, dy, dz);
                    if (haze.Active)
                    {
                        ref var hv = ref _hazeVerts[j * cols + i];
                        hv.Position.X = (float)px;
                        hv.Position.Y = (float)py;
                        hv.Color = new SDL.FColor { R = hr, G = hg, B = hb, A = haze.Over(dz, toStar) };
                    }
                    // The noise at every second point each way (and the last row and column); the rest are filled in below.
                    if (detail > 0 && (i % 2 == 0 || i == cols - 1) && (j % 2 == 0 || j == rows - 1))
                    {
                        double n = 0;
                        for (int o = 0; o <= DetailOctaves; o++)
                        {
                            if (_octaveWeight[o] <= 0)
                                continue;
                            double f = _octaveFrequency[o];
                            n += _octaveWeight[o] * DetailNoise(bx * f + 17.3 * o, by * f - 9.1 * o, bz * f + 3.7 * o);
                        }
                        _noise[j * cols + i] = (float)(detail * n);
                    }
                    ref var vert = ref _verts[j * cols + i];
                    vert.Position.X = (float)px;
                    vert.Position.Y = (float)py;
                    vert.Color.R = cr * k;
                    vert.Color.G = cg * k;
                    vert.Color.B = cb * k;
                    vert.Color.A = 1;
                    vert.TexCoord.X = (float)(0.5 + Math.Atan2(by, bx) * InvTwoPi);
                    vert.TexCoord.Y = (float)(0.5 - Math.Asin(Math.Clamp(bz, -1, 1)) * InvPi);
                }
            }

            if (detail > 0)
            {
                // The noise between the sampled points (the finest octave spans three cells, so a straight blend is enough),
                // then each point's brightness scaled by it.
                for (int j = 0; j < rows; j++)
                {
                    bool jOdd = j % 2 == 1 && j != rows - 1;
                    for (int i = 0; i < cols; i++)
                    {
                        bool iOdd = i % 2 == 1 && i != cols - 1;
                        int v = j * cols + i;
                        if (iOdd && jOdd)
                            _noise[v] = 0.25f * (_noise[v - cols - 1] + _noise[v - cols + 1] + _noise[v + cols - 1] + _noise[v + cols + 1]);
                        else if (iOdd)
                            _noise[v] = 0.5f * (_noise[v - 1] + _noise[v + 1]);
                        else if (jOdd)
                            _noise[v] = 0.5f * (_noise[v - cols] + _noise[v + cols]);
                    }
                }
                for (int v = 0; v < gridVerts; v++)
                {
                    ref var c = ref _verts[v].Color;
                    float scale = Math.Max(0, 1 + _noise[v]);
                    c.R = Math.Min(1, c.R * scale);
                    c.G = Math.Min(1, c.G * scale);
                    c.B = Math.Min(1, c.B * scale);
                }
            }

            _vertexCount = gridVerts;
            if (groundAlpha > 0)
                BuildDetailGrid(cols, rows, cx, cy, radiusPx, axes, lightView, shade);
            _glowCount = 0;
            if (haze.Active)
                BuildGlow(cx, cy, radiusPx, viewW, viewH, (lx, ly, lz), haze);
            double r2Max = radiusPx * radiusPx;
            for (int j = 0; j < ny; j++)
            {
                double top = y0 + j * stepY, bottom = top + stepY;
                double qy = Math.Clamp(cy, top, bottom) - cy;
                for (int i = 0; i < nx; i++)
                {
                    // Cells wholly outside the disc are left out.
                    double left = x0 + i * stepX;
                    double qx = Math.Clamp(cx, left, left + stepX) - cx;
                    if (qx * qx + qy * qy > r2Max)
                        continue;
                    int a = j * cols + i, b = a + 1, c = a + cols, d = c + 1;
                    AddTriangle(a, b, c);
                    AddTriangle(b, d, c);
                }
            }
        }

        /// <summary>The air's glow above the limb: a band from the limb out to <see cref="LimbHaze.GlowRadii"/>, over the part of the
        /// limb inside the window (the whole round when the body's centre is on screen), lit on the day side.</summary>
        void BuildGlow(double cx, double cy, double radiusPx, int viewW, int viewH, (double x, double y, double z) light, in LimbHaze haze)
        {
            double width = Math.Max(2, haze.GlowRadii * radiusPx);
            double a0, a1;
            if (cx >= 0 && cx <= viewW && cy >= 0 && cy <= viewH)
            {
                a0 = 0;
                a1 = 2 * Math.PI;
            }
            else
            {
                // The arc of the limb the window can see: between the angles of its corners (seen from the centre, which is off screen).
                double mid = Math.Atan2(viewH / 2.0 - cy, viewW / 2.0 - cx);
                double lo = 0, hi = 0;
                foreach (var (x, y) in new[] { (0.0, 0.0), (viewW, 0.0), (0.0, viewH), (viewW, viewH) })
                {
                    double d = Math.IEEERemainder(Math.Atan2(y - cy, x - cx) - mid, 2 * Math.PI);
                    lo = Math.Min(lo, d);
                    hi = Math.Max(hi, d);
                }
                a0 = mid + lo;
                a1 = mid + hi;
            }
            int n = GlowSegments;
            if (_glow.Length < 2 * (n + 1))
            {
                _glow = new SDL.Vertex[2 * (n + 1)];
                _glowIndices = new int[6 * n];
            }
            float r = haze.Colour.r / 255f, g = haze.Colour.g / 255f, b = haze.Colour.b / 255f;
            for (int i = 0; i <= n; i++)
            {
                double a = a0 + (a1 - a0) * i / n;
                double ox = Math.Cos(a), oy = Math.Sin(a);
                // The limb's outward direction in the view is (ox, -oy, 0) (screen Y runs down).
                double toStar = ox * light.x - oy * light.y;
                float alpha = (float)(haze.MaxAlpha * LimbHaze.Day(toStar));
                _glow[2 * i] = new SDL.Vertex
                {
                    Position = new SDL.FPoint { X = (float)(cx + ox * radiusPx), Y = (float)(cy + oy * radiusPx) },
                    Color = new SDL.FColor { R = r, G = g, B = b, A = alpha },
                };
                _glow[2 * i + 1] = new SDL.Vertex
                {
                    Position = new SDL.FPoint { X = (float)(cx + ox * (radiusPx + width)), Y = (float)(cy + oy * (radiusPx + width)) },
                    Color = new SDL.FColor { R = r, G = g, B = b, A = 0 },
                };
            }
            for (int i = 0; i < n; i++)
            {
                int k = 6 * i, v = 2 * i;
                _glowIndices[k] = v;
                _glowIndices[k + 1] = v + 1;
                _glowIndices[k + 2] = v + 2;
                _glowIndices[k + 3] = v + 2;
                _glowIndices[k + 4] = v + 1;
                _glowIndices[k + 5] = v + 3;
            }
            _glowVerts = 2 * (n + 1);
            _glowCount = 6 * n;
        }

        // A triangle of grid vertices. One across the seam (u from near 1 to near 0) gets copies of its low-u vertices one turn
        // on (u + 1), which the wrap address mode brings back onto the map.
        void AddTriangle(int a, int b, int c)
        {
            float ua = _verts[a].TexCoord.X, ub = _verts[b].TexCoord.X, uc = _verts[c].TexCoord.X;
            if (Math.Max(ua, Math.Max(ub, uc)) - Math.Min(ua, Math.Min(ub, uc)) > 0.5f && _vertexCount + 3 <= _verts.Length)
            {
                a = Unwrapped(a);
                b = Unwrapped(b);
                c = Unwrapped(c);
            }
            _indices[_count++] = a;
            _indices[_count++] = b;
            _indices[_count++] = c;
        }

        int Unwrapped(int v)
        {
            if (_verts[v].TexCoord.X >= 0.5f)
                return v;
            var copy = _verts[v];
            copy.TexCoord.X += 1;
            _verts[_vertexCount] = copy;
            if (_hazeVerts.Length > _vertexCount && _gridVerts > 0 && _hazeVerts.Length >= _gridVerts && v < _hazeVerts.Length)
                _hazeVerts[_vertexCount] = _hazeVerts[v];
            return _vertexCount++;
        }
    }
}
