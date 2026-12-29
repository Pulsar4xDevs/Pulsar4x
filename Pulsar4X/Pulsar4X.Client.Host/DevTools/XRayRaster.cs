using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using ImGuiNET;
using SDL3;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Paints an <see cref="XRayRenderer"/> frame into a picture of its own on the CPU and shows it as one image, instead of handing
    /// ImGui a triangle per face. SDL's software renderer fills each blended triangle through a scratch surface the size of its
    /// bounding box, so thousands of see-through faces and thin lines cost far more than the pixels they cover; here each row is
    /// filled only across the span the triangle covers, in bands of rows painted side by side on all cores.
    /// <para>
    /// The triangles and model lines are painted far to near (the renderer's order). The nearest opaque surface at each pixel is found
    /// first (a depth pre-pass of the faces drawn at full opacity, the hull at opacity 1), and nothing behind it is painted, so an
    /// opaque hull hides everything inside it however the painter's order falls. The overlay (rays, event dots) is painted last with
    /// no depth test; labels go on top through ImGui.
    /// </para>
    /// </summary>
    public sealed unsafe class XRayRaster : IDisposable
    {
        // The picture (ImGui colours) and the nearest opaque surface at each pixel as 1/depth (0: none), from the pre-pass; native
        // memory, so the painting threads can share plain pointers.
        uint* _pixels;
        float* _nearest;
        int _width, _height;
        nint _texture;
        int _textureWidth, _textureHeight;
        // Every triangle to paint, set up once, far to near (a model line is two); the overlay's dots; the labels.
        Item[] _items = Array.Empty<Item>();
        int _count;
        readonly List<XRayRenderer.DrawPrim> _dots = new();
        readonly List<XRayRenderer.DrawPrim> _text = new();

        /// <summary>A pixel's depth slack against the opaque surface in front (relative), so the surface itself and lines on it pass.</summary>
        const float DepthSlack = 4e-4f;

        /// <summary>Rows per band: a band is painted by one thread, and the threads take bands as they finish.</summary>
        const int BandRows = 8;

        /// <summary>
        /// One triangle ready to paint: its corners sorted top to bottom, each edge's x as a line in y, 1/depth as a plane across the
        /// screen, its colour, and the rows it covers [<see cref="RowFrom"/>, <see cref="RowTo"/>) (empty: nothing to paint).
        /// </summary>
        struct Item
        {
            public float Ax, Ay, Bx, By, Cy;
            public float LongSlope, UpperSlope, LowerSlope;
            public float Q0, Qx, Qy;
            public uint Col;
            public int RowFrom, RowTo;
            /// <summary>Depth tested (it has depths); opaque (drawn at full alpha, and with depths: in the pre-pass).</summary>
            public bool Depth, Opaque;
        }

        /// <summary>
        /// Paints <paramref name="xray"/>'s last build into the picture, <paramref name="size"/> pixels whose top left is at screen
        /// <paramref name="origin"/>, on <paramref name="background"/> (an ImGui colour).
        /// </summary>
        public void Paint(XRayRenderer xray, Vector2 origin, Vector2 size, uint background)
        {
            long stage = System.Diagnostics.Stopwatch.GetTimestamp();
            int w = Math.Max(1, (int)MathF.Ceiling(size.X)), h = Math.Max(1, (int)MathF.Ceiling(size.Y));
            if (w != _width || h != _height)
            {
                Free();
                _width = w;
                _height = h;
                _pixels = (uint*)NativeMemory.Alloc((nuint)(w * h), sizeof(uint));
                _nearest = (float*)NativeMemory.Alloc((nuint)(w * h), sizeof(float));
            }
            var trisList = xray.TriangleList;
            var edgesList = xray.EdgeList;
            var prims = xray.Prims;
            int lines = 0;
            _dots.Clear();
            _text.Clear();
            foreach (var p in prims)
            {
                if (p.Kind == XRayRenderer.PrimKind.Line)
                    lines++;
                else if (p.Kind == XRayRenderer.PrimKind.Dot)
                    _dots.Add(p);
                else
                    _text.Add(p);
            }

            // Item slots: the triangles and model lines merged far to near (a triangle before a line at the same depth: the line
            // sits on its face), then the overlay's lines. Worked out here; the set-up runs on all cores below.
            int nTris = trisList.Count, nEdges = edgesList.Count;
            int count = nTris + 2 * nEdges + 2 * lines;
            if (_items.Length < count)
                _items = new Item[count];
            if (_slotOf.Length < nTris + nEdges)
                _slotOf = new int[nTris + nEdges];
            {
                var tris = CollectionsMarshal.AsSpan(trisList);
                var edges = CollectionsMarshal.AsSpan(edgesList);
                int ti = 0, ei = 0, slot = 0;
                while (ti < nTris || ei < nEdges)
                {
                    if (ei >= nEdges || ti < nTris && tris[ti].Depth >= edges[ei].Depth)
                    {
                        _slotOf[ti++] = slot;
                        slot++;
                    }
                    else
                    {
                        _slotOf[nTris + ei++] = slot;
                        slot += 2;
                    }
                }
            }
            _count = count;
            float ox = origin.X, oy = origin.Y;
            var items = _items;
            var slotOf = _slotOf;
            int threads = Math.Clamp(Environment.ProcessorCount, 1, 32);
            int chunk = (nTris + nEdges + lines + threads - 1) / threads;
            Parallel.For(0, threads, t =>
            {
                var tris = CollectionsMarshal.AsSpan(trisList);
                var edges = CollectionsMarshal.AsSpan(edgesList);
                int from = t * chunk, to = Math.Min(nTris + nEdges + lines, from + chunk);
                for (int i = from; i < to; i++)
                {
                    if (i < nTris)
                    {
                        ref readonly var d = ref tris[i];
                        Setup(ref items[slotOf[i]], d.A.X - ox, d.A.Y - oy, d.B.X - ox, d.B.Y - oy, d.C.X - ox, d.C.Y - oy, d.DA, d.DB, d.DC, d.Col, h);
                    }
                    else if (i < nTris + nEdges)
                    {
                        ref readonly var e = ref edges[i - nTris];
                        int slot = slotOf[i];
                        SetupLine(ref items[slot], ref items[slot + 1], e.A.X - ox, e.A.Y - oy, e.B.X - ox, e.B.Y - oy, e.DA, e.DB, e.Width, e.Col, h);
                    }
                }
            });
            // The overlay's lines (rays) after everything, in their order, with no depth.
            {
                int slot = nTris + 2 * nEdges;
                foreach (var p in prims)
                {
                    if (p.Kind != XRayRenderer.PrimKind.Line)
                        continue;
                    SetupLine(ref items[slot], ref items[slot + 1], p.A.X - ox, p.A.Y - oy, p.B.X - ox, p.B.Y - oy, 0, 0, p.Size, p.Col, h);
                    slot += 2;
                }
            }
            // The items of each band, in their order: a band that looked through all of them would mostly find those of others.
            bool anyOpaque = false;
            int bands = (h + BandRows - 1) / BandRows;
            if (_bandFrom.Length < bands + 1)
                _bandFrom = new int[bands + 1];
            var bandFrom = _bandFrom;
            Array.Clear(bandFrom);
            for (int i = 0; i < count; i++)
            {
                ref readonly var it = ref items[i];
                if (it.RowFrom >= it.RowTo)
                    continue;
                anyOpaque |= it.Opaque && it.Depth;
                for (int band = it.RowFrom / BandRows; band <= (it.RowTo - 1) / BandRows; band++)
                    bandFrom[band]++;
            }
            // Each to where its band ends; filled from the last item back, it comes to where the band begins.
            for (int band = 1; band <= bands; band++)
                bandFrom[band] += bandFrom[band - 1];
            if (_bandItems.Length < bandFrom[bands])
                _bandItems = new int[bandFrom[bands]];
            var bandItems = _bandItems;
            for (int i = count - 1; i >= 0; i--)
            {
                ref readonly var it = ref items[i];
                if (it.RowFrom < it.RowTo)
                    for (int band = it.RowFrom / BandRows; band <= (it.RowTo - 1) / BandRows; band++)
                        bandItems[--bandFrom[band]] = i;
            }
            FrameStages.Add("raster.setup", stage);
            stage = System.Diagnostics.Stopwatch.GetTimestamp();

            uint* pixels = _pixels;
            float* nearest = _nearest;
            var dots = _dots;
            var options = new ParallelOptions { MaxDegreeOfParallelism = threads };
            Parallel.For(0, bands, options, band =>
            {
                int y0 = band * BandRows, y1 = Math.Min(h, y0 + BandRows);
                uint fill = background | 0xFF000000u;
                for (int y = y0; y < y1; y++)
                {
                    new Span<uint>(pixels + y * w, w).Fill(fill);
                    if (anyOpaque)
                        new Span<float>(nearest + y * w, w).Clear();
                }
                var here = bandItems.AsSpan(bandFrom[band], bandFrom[band + 1] - bandFrom[band]);
                if (anyOpaque)
                {
                    foreach (int i in here)
                    {
                        ref var it = ref items[i];
                        if (it.Opaque && it.Depth)
                            Paint(ref it, pixels, nearest, w, Math.Max(y0, it.RowFrom), Math.Min(y1, it.RowTo), true, false);
                    }
                }
                foreach (int i in here)
                {
                    ref var it = ref items[i];
                    Paint(ref it, pixels, nearest, w, Math.Max(y0, it.RowFrom), Math.Min(y1, it.RowTo), false, anyOpaque);
                }
                foreach (var dot in dots)
                    Dot(pixels, w, y0, y1, dot.A.X - ox, dot.A.Y - oy, dot.Size, dot.Col);
            });
            FrameStages.Add("raster.paint", stage);
            stage = System.Diagnostics.Stopwatch.GetTimestamp();
            Upload();
            FrameStages.Add("raster.upload", stage);
        }

        int[] _slotOf = Array.Empty<int>();
        // The items that each band of rows has in it, one band after the other, and where in that list each begins.
        int[] _bandItems = Array.Empty<int>(), _bandFrom = Array.Empty<int>();

        /// <summary>Sets up the triangle (corners in canvas pixels, their depths: 0 for none) as <paramref name="it"/>.</summary>
        static void Setup(ref Item it, float ax, float ay, float bx, float by, float cx, float cy, float da, float db, float dc, uint col, int height)
        {
            it.RowFrom = it.RowTo = 0;
            if (col >> 24 == 0)
                return;
            // Corners sorted by y.
            float t;
            if (by < ay)
            {
                t = ax; ax = bx; bx = t;
                t = ay; ay = by; by = t;
                t = da; da = db; db = t;
            }
            if (cy < by)
            {
                t = bx; bx = cx; cx = t;
                t = by; by = cy; cy = t;
                t = db; db = dc; dc = t;
                if (by < ay)
                {
                    t = ax; ax = bx; bx = t;
                    t = ay; ay = by; by = t;
                    t = da; da = db; db = t;
                }
            }
            int rowFrom = Math.Max(0, (int)MathF.Ceiling(ay - 0.5f));
            int rowTo = Math.Min(height, (int)MathF.Ceiling(cy - 0.5f));
            if (rowFrom >= rowTo)
                return;
            float area = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
            if (area > -1e-6f && area < 1e-6f)
                return;
            it.Ax = ax;
            it.Ay = ay;
            it.Bx = bx;
            it.By = by;
            it.Cy = cy;
            it.LongSlope = (cx - ax) / (cy - ay);
            it.UpperSlope = by > ay ? (bx - ax) / (by - ay) : 0;
            it.LowerSlope = cy > by ? (cx - bx) / (cy - by) : 0;
            it.Col = col;
            it.Opaque = col >> 24 == 255;
            it.Depth = da > 0 && db > 0 && dc > 0;
            if (it.Depth)
            {
                // 1/depth is linear across the screen: its plane q = q0 + qx·x + qy·y.
                float qa = 1f / da, qb = 1f / db, qc = 1f / dc;
                it.Qx = ((qb - qa) * (cy - ay) - (qc - qa) * (by - ay)) / area;
                it.Qy = ((qc - qa) * (bx - ax) - (qb - qa) * (cx - ax)) / area;
                it.Q0 = qa - it.Qx * ax - it.Qy * ay;
            }
            it.RowFrom = rowFrom;
            it.RowTo = rowTo;
        }

        /// <summary>A line <paramref name="width"/> pixels wide (at least one) as a quad of two triangles; depths 0 mean no depth test.</summary>
        static void SetupLine(ref Item first, ref Item second, float ax, float ay, float bx, float by, float da, float db, float width, uint col, int height)
        {
            first.RowFrom = first.RowTo = second.RowFrom = second.RowTo = 0;
            float half = MathF.Max(width, 1f) * 0.5f;
            float dx = bx - ax, dy = by - ay;
            float length = MathF.Sqrt(dx * dx + dy * dy);
            if (length < 1e-4f)
                return;
            float nx = -dy * half / length, ny = dx * half / length;
            Setup(ref first, ax - nx, ay - ny, bx - nx, by - ny, bx + nx, by + ny, da, db, db, col, height);
            Setup(ref second, ax - nx, ay - ny, bx + nx, by + ny, ax + nx, ay + ny, da, db, da, col, height);
        }

        /// <summary>
        /// Fills the item's rows [<paramref name="rowFrom"/>, <paramref name="rowTo"/>): pixels whose centre is inside (shared edges
        /// are filled once). With <paramref name="prepass"/> it only records the nearest opaque surface; otherwise it blends its colour,
        /// skipping pixels behind an opaque surface when <paramref name="depthTest"/>.
        /// </summary>
        static void Paint(ref Item it, uint* pixels, float* nearest, int width, int rowFrom, int rowTo, bool prepass, bool depthTest)
        {
            uint col = it.Col;
            uint a = col >> 24;
            // 0..255 → 0..256, so full alpha replaces the pixel.
            uint sa = a + (a >> 7), da = 256 - sa;
            uint srb = (col & 0x00FF00FFu) * sa, sg = (col & 0x0000FF00u) * sa;
            bool test = depthTest && it.Depth;
            const float keep = 1f - DepthSlack;
            for (int y = rowFrom; y < rowTo; y++)
            {
                float yc = y + 0.5f;
                float xLong = it.Ax + it.LongSlope * (yc - it.Ay);
                float xShort = yc < it.By ? it.Ax + it.UpperSlope * (yc - it.Ay) : it.Bx + it.LowerSlope * (yc - it.By);
                float left = xLong < xShort ? xLong : xShort, right = xLong < xShort ? xShort : xLong;
                int x0 = (int)MathF.Ceiling(left - 0.5f), x1 = (int)MathF.Ceiling(right - 0.5f);
                if (x0 < 0)
                    x0 = 0;
                if (x1 > width)
                    x1 = width;
                if (x0 >= x1)
                    continue;
                float* near = nearest + y * width;
                float q = it.Q0 + it.Qy * yc + it.Qx * (x0 + 0.5f), qx = it.Qx;
                if (prepass)
                {
                    for (int x = x0; x < x1; x++, q += qx)
                        if (q > near[x])
                            near[x] = q;
                    continue;
                }
                uint* px = pixels + y * width;
                if (test)
                {
                    for (int x = x0; x < x1; x++, q += qx)
                    {
                        if (q < near[x] * keep)
                            continue;
                        uint d = px[x];
                        px[x] = 0xFF000000u | (((srb + (d & 0x00FF00FFu) * da) >> 8) & 0x00FF00FFu) | (((sg + (d & 0x0000FF00u) * da) >> 8) & 0x0000FF00u);
                    }
                }
                else if (sa == 256)
                {
                    new Span<uint>(px + x0, x1 - x0).Fill(col);
                }
                else
                {
                    for (int x = x0; x < x1; x++)
                    {
                        uint d = px[x];
                        px[x] = 0xFF000000u | (((srb + (d & 0x00FF00FFu) * da) >> 8) & 0x00FF00FFu) | (((sg + (d & 0x0000FF00u) * da) >> 8) & 0x0000FF00u);
                    }
                }
            }
        }

        /// <summary>A filled dot of <paramref name="radius"/> pixels in rows [<paramref name="y0"/>, <paramref name="y1"/>) (overlay: no depth test).</summary>
        static void Dot(uint* pixels, int width, int y0, int y1, float cx, float cy, float radius, uint col)
        {
            int rowFrom = Math.Max(y0, (int)MathF.Ceiling(cy - radius - 0.5f));
            int rowTo = Math.Min(y1, (int)MathF.Ceiling(cy + radius - 0.5f));
            uint a = col >> 24;
            uint sa = a + (a >> 7), da = 256 - sa;
            uint srb = (col & 0x00FF00FFu) * sa, sg = (col & 0x0000FF00u) * sa;
            for (int y = rowFrom; y < rowTo; y++)
            {
                float dy = y + 0.5f - cy;
                float half = MathF.Sqrt(MathF.Max(0, radius * radius - dy * dy));
                int x0 = Math.Max(0, (int)MathF.Ceiling(cx - half - 0.5f)), x1 = Math.Min(width, (int)MathF.Ceiling(cx + half - 0.5f));
                uint* px = pixels + y * width;
                for (int x = x0; x < x1; x++)
                {
                    uint d = px[x];
                    px[x] = 0xFF000000u | (((srb + (d & 0x00FF00FFu) * da) >> 8) & 0x00FF00FFu) | (((sg + (d & 0x0000FF00u) * da) >> 8) & 0x0000FF00u);
                }
            }
        }

        void Upload()
        {
            nint renderer = SDL3Window.MainRenderer;
            if (renderer == 0)
                return;
            if (_texture == 0 || _textureWidth != _width || _textureHeight != _height)
            {
                if (_texture != 0)
                {
                    Rendering.SdlTextureTracker.TrackDestroy(_texture);
                    SDL.DestroyTexture(_texture);
                }
                // ImGui's packed colour (red in the low byte) is SDL's ABGR8888 on a little-endian machine.
                _texture = SDL.CreateTexture(renderer, SDL.PixelFormat.ABGR8888, SDL.TextureAccess.Streaming, _width, _height);
                Rendering.SdlTextureTracker.TrackCreate(_texture, "XRayRaster", _width, _height);
                _textureWidth = _width;
                _textureHeight = _height;
                if (_texture == 0)
                    return;
                SDL.SetTextureBlendMode(_texture, SDL.BlendMode.None);
                SDL.SetTextureScaleMode(_texture, SDL.ScaleMode.Nearest);
            }
            SDL.UpdateTexture(_texture, IntPtr.Zero, (nint)_pixels, _width * 4);
        }

        /// <summary>Puts the last painted picture at <paramref name="origin"/>, then the labels over it. False when there is no texture to show (no renderer).</summary>
        public bool Draw(ImDrawListPtr dl, Vector2 origin)
        {
            if (_texture == 0)
                return false;
            dl.AddImage(_texture.ToTextureRef(), origin, origin + new Vector2(_width, _height));
            foreach (var p in _text)
                dl.AddText(p.A, p.Col, p.Text);
            return true;
        }

        /// <summary>The painted pixel at (<paramref name="x"/>, <paramref name="y"/>) of the canvas, an ImGui colour; for tests.</summary>
        internal uint PixelAt(int x, int y) => _pixels[y * _width + x];

        void Free()
        {
            NativeMemory.Free(_pixels);
            NativeMemory.Free(_nearest);
            _pixels = null;
            _nearest = null;
        }

        public void Dispose()
        {
            Free();
            if (_texture != 0)
            {
                Rendering.SdlTextureTracker.TrackDestroy(_texture);
                SDL.DestroyTexture(_texture);
            }
            _texture = 0;
            GC.SuppressFinalize(this);
        }

        ~XRayRaster() => Free();
    }
}
