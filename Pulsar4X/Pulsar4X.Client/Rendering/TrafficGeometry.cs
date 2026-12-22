using System;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Planetary traffic 1222: a batch of coloured screen-space triangles (glows, plumes, trails, silhouettes) handed to SDL in one
    /// <c>RenderGeometry</c> call. Buffers grow once and are reused, so a frame allocates nothing. UI thread only.
    /// </summary>
    internal sealed class TrafficGeometry
    {
        SDL.Vertex[] _vertices = new SDL.Vertex[512];
        int[] _indices = new int[1024];
        int _vertexCount, _indexCount;

        public int TriangleCount => _indexCount / 3;

        public void Clear()
        {
            _vertexCount = 0;
            _indexCount = 0;
        }

        /// <summary>Draws the batch with <paramref name="mode"/> blending (Add for light, Blend for smoke and solids).</summary>
        public void Draw(IntPtr renderer, SDL.BlendMode mode)
        {
            if (_indexCount == 0)
                return;
            SDL.GetRenderDrawBlendMode(renderer, out var old);
            SDL.SetRenderDrawBlendMode(renderer, mode);
            SDL.RenderGeometry(renderer, IntPtr.Zero, _vertices, _vertexCount, _indices, _indexCount);
            SDL.SetRenderDrawBlendMode(renderer, old);
        }

        public static SDL.FColor Colour(double r, double g, double b, double a)
            => new() { R = (float)r, G = (float)g, B = (float)b, A = (float)Math.Clamp(double.IsFinite(a) ? a : 0, 0, 1) };

        int Vertex(double x, double y, SDL.FColor colour)
        {
            if (_vertexCount == _vertices.Length)
                Array.Resize(ref _vertices, _vertices.Length * 2);
            _vertices[_vertexCount] = new SDL.Vertex { Position = new SDL.FPoint { X = (float)x, Y = (float)y }, Color = colour };
            return _vertexCount++;
        }

        void Triangle(int a, int b, int c)
        {
            if (_indexCount + 3 > _indices.Length)
                Array.Resize(ref _indices, _indices.Length * 2);
            _indices[_indexCount++] = a;
            _indices[_indexCount++] = b;
            _indices[_indexCount++] = c;
        }

        /// <summary>
        /// A soft disc (an ellipse <paramref name="along"/> by <paramref name="across"/> pixels, its long axis along unit
        /// <paramref name="dir"/>) at (<paramref name="cx"/>, <paramref name="cy"/>): <paramref name="inner"/> at the middle fading to
        /// <paramref name="outer"/> at the rim.
        /// </summary>
        public void Glow(double cx, double cy, double along, double across, Vector2 dir, SDL.FColor inner, SDL.FColor outer, int segments = 14)
        {
            if (!(along > 0.2) || !(across > 0.2) || inner.A <= 0.002f && outer.A <= 0.002f)
                return;
            int centre = Vertex(cx, cy, inner);
            int first = -1, previous = -1;
            for (int k = 0; k < segments; k++)
            {
                double a = 2 * Math.PI * k / segments;
                double u = Math.Cos(a) * along, v = Math.Sin(a) * across;
                int p = Vertex(cx + dir.X * u - dir.Y * v, cy + dir.Y * u + dir.X * v, outer);
                if (previous >= 0)
                    Triangle(centre, previous, p);
                else
                    first = p;
                previous = p;
            }
            Triangle(centre, previous, first);
        }

        /// <summary>A filled convex polygon in one colour (a fan from its first point).</summary>
        public void Convex(ReadOnlySpan<Vector2> points, SDL.FColor colour)
        {
            if (points.Length < 3 || colour.A <= 0.002f)
                return;
            int first = Vertex(points[0].X, points[0].Y, colour);
            int previous = Vertex(points[1].X, points[1].Y, colour);
            for (int k = 2; k < points.Length; k++)
            {
                int p = Vertex(points[k].X, points[k].Y, colour);
                Triangle(first, previous, p);
                previous = p;
            }
        }

        /// <summary>
        /// A cone of light from (<paramref name="x"/>, <paramref name="y"/>) along unit <paramref name="dir"/>, <paramref name="length"/>
        /// long, <paramref name="halfWidth"/> at its widest (a third of the way out): <paramref name="root"/> at the base fading to
        /// <paramref name="tip"/>.
        /// </summary>
        public void Plume(double x, double y, Vector2 dir, double length, double halfWidth, SDL.FColor root, SDL.FColor tip)
        {
            if (!(length > 0.3) || !(halfWidth > 0.1) || root.A <= 0.002f)
                return;
            var n = new Vector2(-dir.Y, dir.X);
            double bw = 0.55 * halfWidth, mx = x + dir.X * 0.33 * length, my = y + dir.Y * 0.33 * length;
            var mid = Colour(root.R * 0.5 + tip.R * 0.5, root.G * 0.5 + tip.G * 0.5, root.B * 0.5 + tip.B * 0.5, root.A * 0.7 + tip.A * 0.3);
            int b0 = Vertex(x + n.X * bw, y + n.Y * bw, root);
            int b1 = Vertex(x - n.X * bw, y - n.Y * bw, root);
            int c = Vertex(x, y, root);
            int m0 = Vertex(mx + n.X * halfWidth, my + n.Y * halfWidth, mid);
            int m1 = Vertex(mx - n.X * halfWidth, my - n.Y * halfWidth, mid);
            int t = Vertex(x + dir.X * length, y + dir.Y * length, tip);
            Triangle(c, b0, m0);
            Triangle(c, m0, t);
            Triangle(c, t, m1);
            Triangle(c, m1, b1);
        }

        /// <summary>
        /// A ribbon through <paramref name="points"/> (screen pixels), <paramref name="widths"/> across at each and coloured
        /// <paramref name="colours"/>; a point with <paramref name="skip"/> set breaks it (behind the planet).
        /// </summary>
        public void Ribbon(ReadOnlySpan<Vector2> points, ReadOnlySpan<double> widths, ReadOnlySpan<SDL.FColor> colours, ReadOnlySpan<bool> skip)
        {
            int prevL = -1, prevR = -1;
            for (int k = 0; k < points.Length; k++)
            {
                if (skip[k])
                {
                    prevL = prevR = -1;
                    continue;
                }
                // Across: square to the line through the neighbours.
                var a = points[Math.Max(0, k - 1)];
                var b = points[Math.Min(points.Length - 1, k + 1)];
                double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
                if (!(len > 1e-6))
                {
                    prevL = prevR = -1;
                    continue;
                }
                double nx = -dy / len * widths[k] / 2, ny = dx / len * widths[k] / 2;
                int l = Vertex(points[k].X + nx, points[k].Y + ny, colours[k]);
                int r = Vertex(points[k].X - nx, points[k].Y - ny, colours[k]);
                if (prevL >= 0)
                {
                    Triangle(prevL, prevR, l);
                    Triangle(prevR, r, l);
                }
                prevL = l;
                prevR = r;
            }
        }
    }
}
