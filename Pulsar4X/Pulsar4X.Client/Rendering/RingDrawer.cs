using System;
using System.Runtime.InteropServices;
using Pulsar4X.Api.Surfaces;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A planet's rings on the map (map-zoom item 6): an annulus in the body's equatorial plane (so it leans with the axial tilt
    /// and shows as an ellipse under the camera tilt), textured with a radial strip (the ring picture, or one made from the
    /// bands), lit from the star on its lit face and dimmer from below, and darkened where the planet's shadow falls on it.
    /// <see cref="Prepare"/> once a frame, then <see cref="DrawBack"/> before the planet and <see cref="DrawFront"/> after it,
    /// so the planet hides the far half and the near half crosses the planet. Visual only. UI thread only.
    /// </summary>
    public sealed class RingDrawer
    {
        /// <summary>Points round the ring.</summary>
        public const int Segments = 192;
        /// <summary>Steps across the ring (for the planet's shadow; the texture carries the fine structure).</summary>
        public const int Steps = 12;
        /// <summary>Texels across a strip made from bands.</summary>
        public const int StripWidth = 1024;
        /// <summary>Brightness of the rings' unlit face (light scattered through them).</summary>
        public const float UnlitFace = 0.45f;
        /// <summary>How much light the planet's shadow takes off the rings.</summary>
        public const float ShadowDepth = 0.85f;

        readonly BodyRings _rings;
        readonly double _inner, _outer; // in planet radii
        IntPtr _texture;
        bool _textureTried;
        RingProfile? _profile;
        readonly SDL.Vertex[] _verts = new SDL.Vertex[Segments * (Steps + 1)];
        readonly int[] _back = new int[Segments * Steps * 6];
        readonly int[] _front = new int[Segments * Steps * 6];
        int _backCount, _frontCount;

        public RingDrawer(BodyRings rings, double planetRadiusM)
        {
            _rings = rings;
            _inner = rings.InnerM / planetRadiusM;
            _outer = rings.OuterM / planetRadiusM;
        }

        /// <summary>The rings' opacity by radius in planet radii, for the shadow they cast on the planet (one instance, so a
        /// <see cref="SurfaceShade"/> built from it compares equal frame to frame).</summary>
        public RingProfile Profile => _profile ??= BuildProfile();

        RingProfile BuildProfile()
        {
            float[]? fromFile = _rings.TexturePath != null ? LoadStrip(_rings.TexturePath)?.alpha : null;
            return new RingProfile(_inner, _outer, fromFile ?? _rings.OpacityProfile(256));
        }

        /// <summary>The strip picture's middle row as RGBA bytes and its alpha (0 to 1), or null when it will not load.</summary>
        static (byte[] rgba, int width, float[] alpha)? LoadStrip(string path)
        {
            if (!System.IO.File.Exists(path))
                return null;
            var loaded = Image.Load(path);
            if (loaded == IntPtr.Zero)
                return null;
            var rgba = SDL.ConvertSurface(loaded, SDL.PixelFormat.ABGR8888);
            SDL.DestroySurface(loaded);
            if (rgba == IntPtr.Zero)
                return null;
            try
            {
                var s = Marshal.PtrToStructure<SDL.Surface>(rgba);
                var row = new byte[s.Width * 4];
                Marshal.Copy(s.Pixels + s.Height / 2 * s.Pitch, row, 0, row.Length);
                var alpha = new float[s.Width];
                for (int i = 0; i < s.Width; i++)
                    alpha[i] = row[4 * i + 3] / 255f;
                return (row, s.Width, alpha);
            }
            finally
            {
                SDL.DestroySurface(rgba);
            }
        }

        IntPtr Texture(IntPtr renderer)
        {
            if (_textureTried)
                return _texture;
            _textureTried = true;
            byte[] pixels;
            int width;
            if (_rings.TexturePath != null && LoadStrip(_rings.TexturePath) is { } strip)
            {
                (pixels, width) = (strip.rgba, strip.width);
            }
            else
            {
                width = StripWidth;
                var opacity = _rings.OpacityProfile(width);
                pixels = new byte[width * 4];
                var (r, g, b) = _rings.Colour;
                for (int i = 0; i < width; i++)
                {
                    pixels[4 * i] = r;
                    pixels[4 * i + 1] = g;
                    pixels[4 * i + 2] = b;
                    pixels[4 * i + 3] = (byte)Math.Round(255 * opacity[i]);
                }
            }
            _texture = CreateStrip(renderer, pixels, width);
            return _texture;
        }

        static unsafe IntPtr CreateStrip(IntPtr renderer, byte[] row, int width)
        {
            var texture = SDL.CreateTexture(renderer, SDL.PixelFormat.ABGR8888, SDL.TextureAccess.Static, width, 1);
            SdlTextureTracker.TrackCreate(texture, "RingDrawer", width, 1);
            if (texture == IntPtr.Zero)
                return IntPtr.Zero;
            fixed (byte* p = row)
                SDL.UpdateTexture(texture, IntPtr.Zero, (IntPtr)p, width * 4);
            SDL.SetTextureScaleMode(texture, SDL.ScaleMode.Linear);
            SDL.SetTextureBlendMode(texture, SDL.BlendMode.Blend);
            return texture;
        }

        /// <summary>
        /// Lays out the rings around the planet at (cx, cy), radius <paramref name="radiusPx"/>. <paramref name="ringAxes"/> are the
        /// body's axes in the view with no spin (X and Y span the ring plane, Z is the pole); <paramref name="lightView"/> is the
        /// unit view direction to the star ((0, 0, 0): evenly lit). Splits the triangles into the half behind the planet's centre
        /// (view Z below 0) and the half in front.
        /// </summary>
        public void Prepare(double cx, double cy, double radiusPx, in BodyAxes ringAxes, (double x, double y, double z) lightView)
        {
            var (ax, ay, az) = ringAxes.X;
            var (bx, by, bz) = ringAxes.Y;
            var (nx, ny, nz) = ringAxes.Z;
            var (sx, sy, sz) = lightView;
            bool lit = sx != 0 || sy != 0 || sz != 0;
            // The lit face is the one the star is on; seen from the other side the rings glow dimmer.
            double ns = nx * sx + ny * sy + nz * sz;
            float face = !lit ? 1 : Math.Sign(ns) == Math.Sign(nz) || Math.Abs(ns) < 0.02 ? 1 : UnlitFace;
            for (int i = 0; i < Segments; i++)
            {
                double t = 2 * Math.PI * i / Segments;
                double c = Math.Cos(t), s = Math.Sin(t);
                double dx = ax * c + bx * s, dy = ay * c + by * s, dz = az * c + bz * s;
                for (int j = 0; j <= Steps; j++)
                {
                    double u = (double)j / Steps;
                    double r = _inner + (_outer - _inner) * u;
                    double px = dx * r, py = dy * r, pz = dz * r;
                    float k = face;
                    if (lit)
                        k *= 1 - ShadowDepth * RingShadow.PlanetShadow(px, py, pz, sx, sy, sz);
                    _verts[i * (Steps + 1) + j] = new SDL.Vertex
                    {
                        Position = new SDL.FPoint { X = (float)(cx + px * radiusPx), Y = (float)(cy - py * radiusPx) },
                        Color = new SDL.FColor { R = k, G = k, B = k, A = 1 },
                        TexCoord = new SDL.FPoint { X = (float)u, Y = 0.5f },
                    };
                }
            }
            _backCount = _frontCount = 0;
            for (int i = 0; i < Segments; i++)
            {
                int i2 = (i + 1) % Segments;
                double tm = 2 * Math.PI * (i + 0.5) / Segments;
                bool behind = az * Math.Cos(tm) + bz * Math.Sin(tm) < 0;
                var list = behind ? _back : _front;
                ref int count = ref behind ? ref _backCount : ref _frontCount;
                for (int j = 0; j < Steps; j++)
                {
                    int a = i * (Steps + 1) + j, b = a + 1, c2 = i2 * (Steps + 1) + j, d = c2 + 1;
                    list[count++] = a;
                    list[count++] = b;
                    list[count++] = c2;
                    list[count++] = c2;
                    list[count++] = b;
                    list[count++] = d;
                }
            }
        }

        /// <summary>The far half (draw before the planet).</summary>
        public void DrawBack(IntPtr renderer)
        {
            if (_backCount > 0 && Texture(renderer) is var tex && tex != IntPtr.Zero)
                SDL.RenderGeometry(renderer, tex, _verts, _verts.Length, _back, _backCount);
        }

        /// <summary>The near half (draw after the planet).</summary>
        public void DrawFront(IntPtr renderer)
        {
            if (_frontCount > 0 && Texture(renderer) is var tex && tex != IntPtr.Zero)
                SDL.RenderGeometry(renderer, tex, _verts, _verts.Length, _front, _frontCount);
        }
    }
}
