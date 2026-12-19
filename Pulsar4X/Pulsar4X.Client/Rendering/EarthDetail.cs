using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Pulsar4X.Api.Surfaces;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>A premade surface picture's pixels on the CPU (RGBA, rows from the north, longitude -180° at the left edge).</summary>
    public sealed record SurfacePhoto(int Width, int Height, byte[] Rgba);

    /// <summary>
    /// Close-up detail tiles for Earth-like bodies on the map (Earth detail job, 18 Dec 2026): the map-zoom detail tile
    /// (<see cref="BodyDetailTiles"/>) with a fine coastline (<see cref="CoastField"/>) where the body has a land/sea mask, and
    /// clouds (<see cref="CloudField"/>) composited over the ground. For the generated look and for a premade picture (Sol's
    /// Earth). Tiles are <see cref="TileSize"/> texels square, so a coast stays a few pixels sharp on screen. The fills run on a
    /// worker thread; the loaders here start their work in the background and answer null until it is done.
    /// </summary>
    public static class EarthDetail
    {
        /// <summary>Texels across an Earth-like body's detail tile.</summary>
        public const int TileSize = 1024;
        /// <summary>An Earth-like body's tile spans at most this far each way in latitude (<see cref="BodyDetailTiles.BoundsFor"/>,
        /// a power of two; a rocky body's reaches 64): a wider one is so much wider in longitude that its texels show as steps
        /// along a sharp coast.</summary>
        public const double MaxHalfDeg = 32;

        static readonly ConcurrentDictionary<(string, int), Task<CoastField?>> s_coasts = new();
        static readonly ConcurrentDictionary<string, Task<SurfacePhoto?>> s_photos = new();

        static ParallelOptions Workers => new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };

        /// <summary>The coast field of the mask at <paramref name="path"/> for a body's seed, or null while it loads (or when the
        /// mask cannot be read). UI thread.</summary>
        public static CoastField? TryCoast(string path, int seed)
            => Done(s_coasts.GetOrAdd((path, seed), k => Task.Run(() => CoastField.Load(k.Item1, k.Item2))));

        /// <summary>The pixels of the picture at <paramref name="path"/>, or null while it loads (or when it cannot be read). UI
        /// thread.</summary>
        public static SurfacePhoto? TryPhoto(string path)
            => Done(s_photos.GetOrAdd(path, p => Task.Run(() => LoadPhoto(p))));

        static T? Done<T>(Task<T?> task) where T : class => task.IsCompletedSuccessfully ? task.Result : null;

        static SurfacePhoto? LoadPhoto(string path)
        {
            var loaded = System.IO.File.Exists(path) ? Image.Load(path) : IntPtr.Zero;
            if (loaded == IntPtr.Zero)
                return null;
            var rgba = SDL.ConvertSurface(loaded, SDL.PixelFormat.ABGR8888);
            SDL.DestroySurface(loaded);
            if (rgba == IntPtr.Zero)
                return null;
            try
            {
                var s = System.Runtime.InteropServices.Marshal.PtrToStructure<SDL.Surface>(rgba);
                var pixels = new byte[s.Width * s.Height * 4];
                for (int y = 0; y < s.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(s.Pixels + y * s.Pitch, pixels, y * s.Width * 4, s.Width * 4);
                return new SurfacePhoto(s.Width, s.Height, pixels);
            }
            finally
            {
                SDL.DestroySurface(rgba);
            }
        }

        /// <summary>The generated look's tile: <see cref="BodyDetailTiles.Fill"/> (with the coast made fine by
        /// <paramref name="coast"/> when the body has a mask), then <paramref name="clouds"/> over it when it has them.</summary>
        public static byte[] FillGenerated(BodySurface surface, CoastField? coast, CloudField? clouds, DetailBounds b)
        {
            // A surface whose mask is the fine coast: the same params, so the same sea level and ground.
            var detailed = coast != null ? new BodySurface(surface.Params, coast.Detailed(coast.Octaves(b, TileSize))) : surface;
            var pixels = BodyDetailTiles.Fill(detailed, b, TileSize);
            if (clouds != null)
                AddClouds(pixels, clouds, b, TileSize);
            return pixels;
        }

        /// <summary>
        /// A premade picture's tile: land or sea from the fine coast, each texel coloured from the picture's nearby pixels of its
        /// own kind (so the land keeps the picture's land colours right up to the fine coast and the sea its sea), then the clouds
        /// over it. A picture pixel is sea when the mask says sea and it looks like open water (blue), land when the mask says
        /// land and it does not; where the two disagree (the picture's coast and the mask's differ by a pixel here and there) it
        /// is neither, so it does not print the mask's pixel steps along the coast.
        /// </summary>
        public static byte[] FillPhoto(SurfacePhoto photo, CoastField coast, CloudField? clouds, DetailBounds b)
        {
            const int size = TileSize;
            int octaves = coast.Octaves(b, size);
            var pixels = new byte[size * size * 4];
            // Each picture pixel's kind: 1 land, 0 sea, -1 neither (the mask at its centre, which may differ in size, against its colour).
            int pw = photo.Width, ph = photo.Height;
            var kind = new sbyte[pw * ph];
            for (int j = 0; j < ph; j++)
                for (int i = 0; i < pw; i++)
                {
                    int p = j * pw + i;
                    byte r = photo.Rgba[4 * p], g = photo.Rgba[4 * p + 1], bl = photo.Rgba[4 * p + 2];
                    bool water = bl > r + 15 && bl >= g;
                    bool maskLand = coast.MaskLandAt(90 - (j + 0.5) * 180.0 / ph, -180 + (i + 0.5) * 360.0 / pw);
                    kind[p] = (sbyte)(maskLand && !water ? 1 : !maskLand && water ? 0 : -1);
                }
            Parallel.For(0, size, Workers, j =>
            {
                double lat = b.LatMaxDeg - (j + 0.5) * (b.LatMaxDeg - b.LatMinDeg) / size;
                for (int i = 0; i < size; i++)
                {
                    double lon = b.CentreLonDeg - b.HalfLonDeg + (i + 0.5) * 2 * b.HalfLonDeg / size;
                    var (x, y, z) = BodySurface.ToUnit(lat, lon);
                    bool isLand = coast.IsLand(x, y, z, octaves);
                    var (r, g, bl) = PhotoColour(photo, kind, lat, lon, isLand);
                    int o = 4 * (j * size + i);
                    pixels[o] = r;
                    pixels[o + 1] = g;
                    pixels[o + 2] = bl;
                    pixels[o + 3] = 255;
                }
            });
            if (clouds != null)
                AddClouds(pixels, clouds, b, size);
            return pixels;
        }

        /// <summary>The picture's colour at a latitude and longitude from its pixels of one kind only (land or sea): the four
        /// round the point weighted as a bilinear read, else the sixteen round it, else all four as they are.</summary>
        static (byte r, byte g, byte b) PhotoColour(SurfacePhoto photo, sbyte[] kind, double latDeg, double lonDeg, bool isLand)
        {
            int pw = photo.Width, ph = photo.Height;
            double fx = (lonDeg + 180) / 360 * pw - 0.5, fy = (90 - latDeg) / 180 * ph - 0.5;
            int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy);
            double tx = fx - x0, ty = fy - y0;
            for (int reach = 0; reach <= 2; reach++)
            {
                double r = 0, g = 0, bl = 0, wsum = 0;
                int lo = reach == 1 ? -1 : 0, hi = reach == 1 ? 2 : 1;
                for (int dy = lo; dy <= hi; dy++)
                    for (int dx = lo; dx <= hi; dx++)
                    {
                        int i = (((x0 + dx) % pw) + pw) % pw, j = Math.Clamp(y0 + dy, 0, ph - 1);
                        if (reach < 2 && kind[j * pw + i] != (isLand ? 1 : 0))
                            continue;
                        // A tent two pixels wide (one pixel for the four nearest: the bilinear weights).
                        double span = reach == 1 ? 2 : 1;
                        double w = Math.Max(0, 1 - Math.Abs(dx - tx) / span) * Math.Max(0, 1 - Math.Abs(dy - ty) / span);
                        if (w <= 0)
                            continue;
                        int o = 4 * (j * pw + i);
                        r += w * photo.Rgba[o];
                        g += w * photo.Rgba[o + 1];
                        bl += w * photo.Rgba[o + 2];
                        wsum += w;
                    }
                if (wsum > 1e-6)
                    return ((byte)Math.Round(r / wsum), (byte)Math.Round(g / wsum), (byte)Math.Round(bl / wsum));
            }
            return (0, 0, 0);
        }

        /// <summary>The clouds over a tile's ground, with the octaves the tile's texels can show.</summary>
        static void AddClouds(byte[] pixels, CloudField clouds, DetailBounds b, int size)
        {
            int extra = CloudField.ExtraOctaves(b, size);
            Parallel.For(0, size, Workers, j =>
            {
                double lat = b.LatMaxDeg - (j + 0.5) * (b.LatMaxDeg - b.LatMinDeg) / size;
                for (int i = 0; i < size; i++)
                {
                    double lon = b.CentreLonDeg - b.HalfLonDeg + (i + 0.5) * 2 * b.HalfLonDeg / size;
                    var (x, y, z) = BodySurface.ToUnit(lat, lon);
                    var (cover, shade) = clouds.At(x, y, z, extra);
                    if (cover <= 0)
                        continue;
                    var (cr, cg, cb) = CloudField.Colour(shade);
                    int o = 4 * (j * size + i);
                    pixels[o] = (byte)Math.Round(pixels[o] + cover * (cr - pixels[o]));
                    pixels[o + 1] = (byte)Math.Round(pixels[o + 1] + cover * (cg - pixels[o + 1]));
                    pixels[o + 2] = (byte)Math.Round(pixels[o + 2] + cover * (cb - pixels[o + 2]));
                }
            });
        }
    }
}
