using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Pulsar4X.Api.Surfaces;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>Where a detail tile lies on its body: a latitude band and a longitude span round a centre, degrees.</summary>
    public readonly record struct DetailBounds(double CentreLonDeg, double HalfLonDeg, double LatMinDeg, double LatMaxDeg)
    {
        /// <summary>The tile's (u, v) for a latitude and longitude (u along longitude from the west edge, v from the north edge);
        /// outside the tile when either is outside 0 to 1.</summary>
        public (double u, double v) Uv(double latDeg, double lonDeg)
        {
            double dl = Math.IEEERemainder(lonDeg - CentreLonDeg, 360);
            return ((dl + HalfLonDeg) / (2 * HalfLonDeg), (LatMaxDeg - latDeg) / (LatMaxDeg - LatMinDeg));
        }
    }

    /// <summary>A detail tile to draw over a sphere patch: its texture, where it lies and how opaque.</summary>
    public readonly record struct DetailOverlay(IntPtr Texture, DetailBounds Bounds, float Alpha);

    /// <summary>
    /// A body's clouds to draw over a sphere patch: the whole-sphere cloud texture laid as the surface's (<see cref="CloudField"/>) and how
    /// strong it is, the finer cloud tiles that take over from it (<see cref="EarthDetail.FillClouds"/>), and how much of them all shows.
    /// </summary>
    public readonly record struct CloudLayer(IntPtr Texture, float Alpha, DetailOverlay Under, DetailOverlay Over, float Show);

    /// <summary>
    /// Map-zoom item 7: a generated body's surface gains detail as the map zooms in past its texture. Around the middle of the
    /// view a tile (<see cref="Size"/> texels square) of the same generated surface is filled in the background with more
    /// noise octaves (<see cref="BodySurface.SampleAt(double, double, double, int)"/>) and a little hill shading, and faded in
    /// over the patch. A new tile (the view moved off it, or the zoom changed a power of two) fades in over the old, which then
    /// fades out (<see cref="HandOff"/>), so nothing pops, and the frame only draws: the work is on a worker thread. One per
    /// body icon; UI thread only.
    /// </summary>
    public sealed class BodyDetailTiles
    {
        /// <summary>Texels across a tile.</summary>
        public const int Size = 512;
        /// <summary>Seconds a new tile takes to fade in.</summary>
        public const double FadeSeconds = 0.4;
        /// <summary>How much of a texel-wide step in height (metres) lightens or darkens it: a gentle shading.</summary>
        public const double ShadePerMetre = 0.0015;

        sealed class Tile
        {
            public DetailBounds Bounds;
            public volatile byte[]? Pixels;
            public IntPtr Texture;
            public double ReadyAt = -1;
        }

        Tile? _current, _previous, _pending;
        readonly int _size;
        static readonly Stopwatch Clock = Stopwatch.StartNew();

        /// <param name="size">Texels across a tile (<see cref="EarthDetail.TileSize"/> for an Earth-like body's).</param>
        public BodyDetailTiles(int size = Size)
        {
            _size = size;
        }

        /// <summary>The tile bounds for a view centred at <paramref name="latDeg"/>, <paramref name="lonDeg"/> showing
        /// <paramref name="halfAngleDeg"/> of arc each way: the half span rounded up to a power of two (so a zoom within one
        /// keeps the tile) and the centre snapped to a quarter of it (so a small pan keeps it too). The half span is at most
        /// <paramref name="maxHalfDeg"/>.</summary>
        public static DetailBounds BoundsFor(double latDeg, double lonDeg, double halfAngleDeg, double maxHalfDeg = 45)
        {
            double half = Math.Pow(2, Math.Ceiling(Math.Log2(Math.Clamp(halfAngleDeg * 1.5, 1e-4, maxHalfDeg))));
            double step = half / 4;
            double lat = Math.Round(latDeg / step) * step;
            double lon = Math.Round(lonDeg / step) * step;
            double latMin = Math.Max(-90, lat - half), latMax = Math.Min(90, lat + half);
            double c = Math.Cos(Math.Clamp(Math.Max(Math.Abs(latMin), Math.Abs(latMax)), 0, 85) * Math.PI / 180);
            return new DetailBounds(lon, Math.Min(180, half / c), latMin, latMax);
        }

        /// <summary>Extra noise octaves for a tile of <paramref name="size"/> texels: enough that the finest has about two
        /// texels a wavelength.</summary>
        public static int ExtraOctaves(in DetailBounds b, int size = Size)
        {
            double texelRad = (b.LatMaxDeg - b.LatMinDeg) / size * Math.PI / 180;
            double finestWavelength = 1 / BodySurface.FinestFrequency;
            return Math.Clamp((int)Math.Ceiling(Math.Log2(finestWavelength / (2 * texelRad))), 0, 10);
        }

        /// <summary>
        /// The overlays to draw this frame for a view at those bounds (<paramref name="wanted"/>) on <paramref name="surface"/>,
        /// at <paramref name="weight"/> (0 to 1, the zoom's fade-in): the old tile under the new while the new fades in, then
        /// fading out (<see cref="HandOff"/>). A filled tile waits until no hand-off is running. Starts a fill when the wanted
        /// tile is not the current one and none is being filled.
        /// </summary>
        public (DetailOverlay under, DetailOverlay over) Get(IntPtr renderer, BodySurface surface, DetailBounds wanted, double weight)
            => Get(renderer, b => Fill(surface, b, _size), wanted, weight);

        /// <summary>The same with the tile's texels from <paramref name="fill"/> (run on a worker thread; RGBA, the tile's
        /// size square, rows from the north).</summary>
        public (DetailOverlay under, DetailOverlay over) Get(IntPtr renderer, Func<DetailBounds, byte[]> fill, DetailBounds wanted, double weight)
        {
            double now = Clock.Elapsed.TotalSeconds;
            // The old tile goes only once it has faded out; a new one comes in only when no hand-off is running, so no tile
            // still on screen is dropped at once (its clouds would snap to the softer whole-sphere layer's).
            if (_previous != null && _current != null && HandOff(now - _current.ReadyAt).under <= 0)
            {
                SdlTextureTracker.TrackDestroy(_previous.Texture);
                SDL.DestroyTexture(_previous.Texture);
                _previous = null;
            }
            if (_previous == null && _pending is { Pixels: { } px } ready)
            {
                ready.Texture = Create(renderer, px, _size, "BodyDetailTiles");
                ready.Pixels = null;
                ready.ReadyAt = now;
                _previous = _current;
                _current = ready;
                _pending = null;
            }
            if (_pending == null && (_current == null || _current.Bounds != wanted) && weight > 0)
                Start(fill, wanted);

            float w = (float)Math.Clamp(weight, 0, 1);
            if (_current == null || _current.Texture == IntPtr.Zero)
                return (default, default);
            var (underShare, overShare) = HandOff(now - _current.ReadyAt);
            var over = new DetailOverlay(_current.Texture, _current.Bounds, w * overShare);
            var under = _previous != null ? new DetailOverlay(_previous.Texture, _previous.Bounds, w * underShare) : default;
            return (under, over);
        }

        /// <summary>
        /// The hand-off from the old tile to a new one, <paramref name="secondsSinceReady"/> after the new one came in: each
        /// one's share of the zoom's weight. The new one fades in over the old (still in full) for <see cref="FadeSeconds"/>,
        /// then the old fades out under it for as long, and is dropped at 0. Where only the old tile lies (the view moved on)
        /// its detail and clouds fade to the whole sphere's instead of snapping to them.
        /// </summary>
        public static (float under, float over) HandOff(double secondsSinceReady)
        {
            double t = secondsSinceReady / FadeSeconds;
            return ((float)Math.Clamp(2 - t, 0, 1), (float)Math.Clamp(t, 0, 1));
        }

        void Start(Func<DetailBounds, byte[]> fill, DetailBounds bounds)
        {
            var tile = new Tile { Bounds = bounds };
            _pending = tile;
            Task.Run(() => tile.Pixels = fill(bounds));
        }

        /// <summary>The tile's RGBA texels: the generated surface with <see cref="ExtraOctaves"/> more octaves, shaded by the
        /// height step to the north-west neighbour (a light from the north-west, as relief maps are).</summary>
        public static byte[] Fill(BodySurface surface, DetailBounds b, int size = Size)
        {
            int extra = ExtraOctaves(b, size);
            var pixels = new byte[size * size * 4];
            var heights = new float[size * size];
            double texelM = (b.LatMaxDeg - b.LatMinDeg) / size * Math.PI / 180 * surface.Params.RadiusM;
            Parallel.For(0, size, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, j =>
            {
                double lat = b.LatMaxDeg - (j + 0.5) * (b.LatMaxDeg - b.LatMinDeg) / size;
                for (int i = 0; i < size; i++)
                {
                    double lon = b.CentreLonDeg - b.HalfLonDeg + (i + 0.5) * 2 * b.HalfLonDeg / size;
                    var (x, y, z) = BodySurface.ToUnit(lat, lon);
                    var sample = surface.SampleAt(x, y, z, extra);
                    var (r, g, bl) = surface.Colour(sample);
                    int o = 4 * (j * size + i);
                    pixels[o] = r;
                    pixels[o + 1] = g;
                    pixels[o + 2] = bl;
                    pixels[o + 3] = 255;
                    heights[j * size + i] = sample.Kind is SurfaceKind.Ocean or SurfaceKind.SeaIce ? 0 : (float)Math.Max(0, sample.HeightM);
                }
            });
            double k = ShadePerMetre * Math.Clamp(1000 / Math.Max(texelM, 1), 0.05, 1);
            for (int j = 1; j < size; j++)
                for (int i = 1; i < size; i++)
                {
                    double step = heights[j * size + i] - 0.5 * (heights[(j - 1) * size + i] + heights[j * size + i - 1]);
                    double shade = Math.Clamp(1 + k * step, 0.75, 1.25);
                    int o = 4 * (j * size + i);
                    pixels[o] = (byte)Math.Clamp(pixels[o] * shade, 0, 255);
                    pixels[o + 1] = (byte)Math.Clamp(pixels[o + 1] * shade, 0, 255);
                    pixels[o + 2] = (byte)Math.Clamp(pixels[o + 2] * shade, 0, 255);
                }
            return pixels;
        }

        /// <summary>A square, smoothly scaled, blended texture of RGBA <paramref name="pixels"/>, tracked as <paramref name="owner"/>'s.</summary>
        internal static unsafe IntPtr Create(IntPtr renderer, byte[] pixels, int size, string owner)
        {
            var texture = SDL.CreateTexture(renderer, SDL.PixelFormat.ABGR8888, SDL.TextureAccess.Static, size, size);
            SdlTextureTracker.TrackCreate(texture, owner, size, size);
            if (texture == IntPtr.Zero)
                return IntPtr.Zero;
            fixed (byte* p = pixels)
                SDL.UpdateTexture(texture, IntPtr.Zero, (IntPtr)p, size * 4);
            SDL.SetTextureScaleMode(texture, SDL.ScaleMode.Linear);
            SDL.SetTextureBlendMode(texture, SDL.BlendMode.Blend);
            return texture;
        }
    }
}
