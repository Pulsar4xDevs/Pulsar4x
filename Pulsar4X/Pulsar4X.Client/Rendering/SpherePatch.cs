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
    /// The same frames, texture coordinates and light as <see cref="SphereDrawer"/>. Scratch buffers per instance; UI thread only.
    /// </summary>
    public sealed class SpherePatch
    {
        /// <summary>The smallest grid cell, pixels.</summary>
        public const double MinCellPx = 8;
        /// <summary>Cells over a big window before they grow past <see cref="MinCellPx"/>.</summary>
        public const int MaxCells = 12000;

        SDL.Vertex[] _verts = Array.Empty<SDL.Vertex>();
        int[] _indices = Array.Empty<int>();
        int _count;
        int _vertexCount;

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

        /// <summary>
        /// Draws the sphere centred at (cx, cy) with radius <paramref name="radiusPx"/>, the part inside a window of
        /// <paramref name="viewW"/> × <paramref name="viewH"/>. <paramref name="light"/> is the unit world direction toward the
        /// star ((0, 0, 0) lights it fully). With no <paramref name="texture"/> the sphere takes <paramref name="colour"/>.
        /// </summary>
        public void Draw(IntPtr renderer, IntPtr texture, double cx, double cy, double radiusPx, int viewW, int viewH,
            double spin, double axialTilt, double viewTilt, (double x, double y, double z) light, (byte r, byte g, byte b) colour)
        {
            LastTriangles = 0;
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

            var axes = MapFrames.BodyAxesInView(spin, axialTilt, viewTilt);
            var (ax, ay, az) = (axes.X, axes.Y, axes.Z);
            var (lx, ly, lz) = MapFrames.WorldToView(light.x, light.y, light.z, viewTilt);
            bool lit = light.x != 0 || light.y != 0 || light.z != 0;
            float cr = texture != IntPtr.Zero ? 1 : colour.r / 255f;
            float cg = texture != IntPtr.Zero ? 1 : colour.g / 255f;
            float cb = texture != IntPtr.Zero ? 1 : colour.b / 255f;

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
                    // axes.ToBody and Uv written out: this loop runs for every grid point every frame.
                    double bx = ax.x * dx + ax.y * dy + ax.z * dz;
                    double by = ay.x * dx + ay.y * dy + ay.z * dz;
                    double bz = az.x * dx + az.y * dy + az.z * dz;
                    float k = lit ? SphereDrawer.Shade(dx * lx + dy * ly + dz * lz) : 1;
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

            _count = 0;
            _vertexCount = gridVerts;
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
            if (_count == 0)
                return;
            LastTriangles = _count / 3;
            if (texture != IntPtr.Zero)
                SDL.SetRenderTextureAddressMode(renderer, SDL.TextureAddressMode.Wrap, SDL.TextureAddressMode.Clamp);
            SDL.RenderGeometry(renderer, texture, _verts, _vertexCount, _indices, _count);
            if (texture != IntPtr.Zero)
                SDL.SetRenderTextureAddressMode(renderer, SDL.TextureAddressMode.Auto, SDL.TextureAddressMode.Auto);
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
            return _vertexCount++;
        }
    }
}
