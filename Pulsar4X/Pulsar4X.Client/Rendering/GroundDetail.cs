using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Pulsar4X.Api.Surfaces;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>What a close-up detail texture (<see cref="GroundDetail"/>) shows.</summary>
    public enum GroundFamily
    {
        /// <summary>Airless or nearly airless ground: craters on broken rock.</summary>
        Rock,
        /// <summary>Ground under weather: ridges, valleys and patches of cover.</summary>
        Land,
        /// <summary>Open water: ripples across the wind.</summary>
        Ocean,
        /// <summary>Cloud tops: billows.</summary>
        Cloud,
    }

    /// <summary>
    /// What a sphere patch needs to draw close-up detail on a body: the detail textures of its dry ground, its open water and its clouds
    /// (zero while they are being made), how much of the detail shows, and how much of the ground at a body-frame direction is open water
    /// and how much cloud lies over it (each 0 to 1; null: none).
    /// </summary>
    public readonly record struct GroundLook(IntPtr GroundTexture, IntPtr OceanTexture, IntPtr CloudTexture, float Alpha,
        Func<double, double, double, float>? Water, Func<double, double, double, float>? Cover);

    /// <summary>
    /// Close-up ground detail 1224: seamless procedural textures, one per <see cref="GroundFamily"/>, that <see cref="SpherePatch"/>
    /// lays over a body's surface where its map is far coarser than the screen. Each is a relief lit from the north-west, kept as light
    /// and dark over transparent (<see cref="Pixels"/>), so it works on any ground colour and takes the ground's light.
    /// <para>
    /// The tiles repeat at powers of two of the body's radius (<see cref="Octaves"/>): about one tile across the window, one twice and
    /// one four times as big, the smallest fading in and the biggest out as the zoom goes through a power of two, so the ground stays put
    /// and nothing pops. They are laid flat along the body's three axes (<see cref="PlaneWeights"/>), so there is no pole or seam.
    /// Drawing only: what the ground is, its height and its place are <see cref="BodySurface"/>'s, read and never changed.
    /// </para>
    /// </summary>
    public static class GroundDetail
    {
        /// <summary>Texels across a detail texture.</summary>
        public const int Size = 512;

        /// <summary>Tile sizes drawn at once (the biggest or the smallest of them fading).</summary>
        public const int OctaveCount = 3;

        /// <summary>Air pressure from which dry ground is weathered (<see cref="GroundFamily.Land"/>) rather than cratered, atm: between
        /// Mars (0.006) and Titan or Earth.</summary>
        public const double WeatheredAtm = 0.1;

        /// <summary>How strongly each family marks the ground, the alpha of its strongest light or dark.</summary>
        public static double Strength(GroundFamily family) => family switch
        {
            GroundFamily.Rock => 0.62,
            GroundFamily.Land => 0.5,
            GroundFamily.Ocean => 0.22,
            _ => 0.3,
        };

        /// <summary>The family for a kind of ground (<see cref="SurfaceKind"/>) under <paramref name="pressureAtm"/> of air.</summary>
        public static GroundFamily FamilyOf(SurfaceKind kind, double pressureAtm) => kind switch
        {
            SurfaceKind.Ocean => GroundFamily.Ocean,
            SurfaceKind.Cloud => GroundFamily.Cloud,
            _ => pressureAtm > WeatheredAtm ? GroundFamily.Land : GroundFamily.Rock,
        };

        /// <summary>How much of the detail shows on a body <paramref name="radiusPx"/> in radius drawn with a map
        /// <paramref name="textureWidth"/> texels round: none until a texel is 8 px on screen (a planet at a ship's zoom keeps its look),
        /// all from 64 px.</summary>
        public static double Weight(double radiusPx, int textureWidth)
            => textureWidth > 0 && radiusPx > 0 ? PlanetaryTraffic.Smooth((Math.Log2(2 * Math.PI * radiusPx / textureWidth) - 3) / 3) : 0;

        /// <summary>
        /// The tile sizes for a body <paramref name="radiusPx"/> in radius: tiles per radius (a power of two) and weight (0 to 1) of
        /// each, smallest tile first. The smallest is <see cref="Size"/> to twice that across on screen, so its texels are 1 to 2 px. The
        /// weights always sum to <see cref="OctaveCount"/> - 1.
        /// </summary>
        public static void Octaves(double radiusPx, Span<(double Frequency, double Weight)> into)
        {
            double finest = Math.Log2(Math.Max(1, radiusPx) / Size);
            double top = Math.Floor(finest), fade = PlanetaryTraffic.Smooth(finest - top);
            for (int o = 0; o < OctaveCount; o++)
                into[o] = (Math.Pow(2, top - o), o == 0 ? fade : o == OctaveCount - 1 ? 1 - fade : 1);
        }

        /// <summary>How much each of the three flat layouts (square to the body's X, Y and Z) shows at a body-frame direction: one alone
        /// over most of the body, smoothly blended where two or three meet. They sum to 1.</summary>
        public static (float X, float Y, float Z) PlaneWeights(double x, double y, double z)
        {
            double wx = Math.Max(0, Math.Abs(x) - 0.5), wy = Math.Max(0, Math.Abs(y) - 0.5), wz = Math.Max(0, Math.Abs(z) - 0.5);
            double sum = wx + wy + wz;
            return ((float)(wx / sum), (float)(wy / sum), (float)(wz / sum));
        }

        /// <summary>
        /// The texture coordinate, in tiles, of a body-frame direction on a flat layout (0: square to X, 1: Y, 2: Z) at
        /// <paramref name="frequency"/> tiles per radius: u toward the east and v toward the south there, so the relief is lit from the
        /// north-west everywhere (round a pole, from one side). Each tile size is shifted its own way, so their repeats do not line up.
        /// </summary>
        public static (double U, double V) TileAt(int plane, double x, double y, double z, double frequency)
        {
            double shift = 0.37 * Math.Log2(frequency);
            var (u, v) = plane switch
            {
                0 => (x < 0 ? -y : y, -z),
                1 => (y < 0 ? x : -x, -z),
                _ => (x, z < 0 ? y : -y),
            };
            return (u * frequency + shift, v * frequency + 0.61 * shift);
        }

        // ---- the textures ----

        /// <summary>The family's relief as light (up to 1) and dark (down to -1), <paramref name="size"/> square, rows from the north;
        /// it repeats without a seam, averages near 0 and is the same every time.</summary>
        public static float[] Values(GroundFamily family, int size = Size)
        {
            var height = new double[size * size];
            var shade = new double[size * size];
            int seed = 71 * ((int)family + 1);
            var craters = family == GroundFamily.Rock ? Craters(seed) : null;
            Parallel.For(0, size, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, j =>
            {
                double y = (j + 0.5) / size;
                for (int i = 0; i < size; i++)
                {
                    double x = (i + 0.5) / size;
                    var (h, s) = family switch
                    {
                        GroundFamily.Rock => Rock(x, y, seed, craters!),
                        GroundFamily.Land => Land(x, y, seed),
                        GroundFamily.Ocean => Ocean(x, y, seed),
                        _ => Cloud(x, y, seed),
                    };
                    height[j * size + i] = h;
                    shade[j * size + i] = s;
                }
            });

            // The relief lit from the north-west: the slope toward it, over one texel, wrapped.
            var lit = new double[size * size];
            double mean = 0, square = 0;
            for (int j = 0; j < size; j++)
                for (int i = 0; i < size; i++)
                {
                    int k = j * size + i, west = j * size + (i + size - 1) % size, north = (j + size - 1) % size * size + i;
                    double v = lit[k] = size * (2 * height[k] - height[west] - height[north]);
                    mean += v;
                    square += v * v;
                }
            mean /= lit.Length;
            double spread = Math.Sqrt(Math.Max(1e-12, square / lit.Length - mean * mean));
            double shadeMean = 0;
            foreach (double s in shade)
                shadeMean += s;
            shadeMean /= shade.Length;
            var values = new float[size * size];
            for (int k = 0; k < values.Length; k++)
                values[k] = (float)Math.Tanh(0.38 * (lit[k] - mean) / spread + shade[k] - shadeMean);
            return values;
        }

        /// <summary>The family's texture (RGBA): white where the relief is lighter, black where darker, as see-through as it is weak.</summary>
        public static byte[] Pixels(GroundFamily family, int size = Size)
        {
            var values = Values(family, size);
            var pixels = new byte[size * size * 4];
            for (int k = 0; k < values.Length; k++)
            {
                byte grey = values[k] > 0 ? (byte)255 : (byte)0;
                pixels[4 * k] = pixels[4 * k + 1] = pixels[4 * k + 2] = grey;
                pixels[4 * k + 3] = (byte)Math.Round(255 * Strength(family) * Math.Abs(values[k]));
            }
            return pixels;
        }

        // Each returns the height (in tiles) and a light or dark of its own at (x, y), 0 to 1 across the tile, repeating.

        static (double Height, double Shade) Rock(double x, double y, int seed, List<(double X, double Y, double R, double Depth)> craters)
        {
            double h = 0.02 * Fbm(x, y, 6, 6, seed);
            foreach (var c in craters)
            {
                double dx = Math.IEEERemainder(x - c.X, 1), dy = Math.IEEERemainder(y - c.Y, 1);
                double d = Math.Sqrt(dx * dx + dy * dy) / c.R;
                if (d >= 2)
                    continue;
                // A bowl with a raised rim, its ejecta falling away to nothing at twice the radius.
                h += c.Depth * c.R * (d < 1 ? 1.25 * d * d - 1 : 0.25 * (2 - d) * (2 - d));
            }
            return (h, 0.25 * Fbm(x, y, 4, 4, seed + 9));
        }

        static List<(double X, double Y, double R, double Depth)> Craters(int seed)
        {
            var craters = new List<(double, double, double, double)>();
            // Many small, few big: about as many per size as the inverse square of it.
            for (int k = 0; k < 170; k++)
            {
                double r = 0.008 / Math.Sqrt((k + 0.7) / 170);
                craters.Add((Hash(k, 1, seed), Hash(k, 2, seed), r, 0.16 + 0.2 * Hash(k, 3, seed)));
            }
            return craters;
        }

        static (double Height, double Shade) Land(double x, double y, int seed)
        {
            // Ridges, bent by a slow warp; patches of cover between them.
            double wx = x + 0.05 * Fbm(x, y, 3, 3, seed + 3), wy = y + 0.05 * Fbm(x, y, 3, 3, seed + 4);
            double h = 0, w = 0.05;
            int f = 3;
            for (int o = 0; o < 6; o++, f *= 2, w *= 0.48)
            {
                double n = 1 - Math.Abs(Noise(wx, wy, f, seed + 20 + o));
                h += w * n * n;
            }
            return (h, 0.45 * Fbm(x, y, 5, 5, seed + 9));
        }

        static (double Height, double Shade) Ocean(double x, double y, int seed)
        {
            // Waves mostly down one wind, each a whole number to the tile, their crests a little sharp, in patches of rougher water.
            double h = 0;
            for (int k = 0; k < 14; k++)
            {
                double length = 5 * Math.Pow(1.22, k), off = 0.9 * (Hash(k, 1, seed) - 0.5);
                int kx = (int)Math.Round(length * Math.Cos(0.6 + off)), ky = (int)Math.Round(length * Math.Sin(0.6 + off));
                double s = 0.5 + 0.5 * Math.Sin(2 * Math.PI * (kx * x + ky * y + Hash(k, 2, seed)) + 1.5 * Noise(x, y, 4, seed + k));
                h += 0.02 / length * s * s;
            }
            return (h * (1 + 0.5 * Fbm(x, y, 3, 3, seed + 5)), 0.15 * Fbm(x, y, 3, 4, seed + 9));
        }

        static (double Height, double Shade) Cloud(double x, double y, int seed)
        {
            double h = 0, w = 0.05;
            int f = 4;
            for (int o = 0; o < 6; o++, f *= 2, w *= 0.5)
                h += w * Math.Abs(Noise(x, y, f, seed + 20 + o));
            return (h, 0.5 * Fbm(x, y, 3, 5, seed + 9));
        }

        // Noise that repeats every tile: `period` lattice cells across it, doubling each octave.
        static double Fbm(double x, double y, int period, int octaves, int seed)
        {
            double sum = 0, w = 0.5;
            for (int o = 0; o < octaves; o++, period *= 2, w *= 0.5)
                sum += w * Noise(x, y, period, seed + o);
            return sum;
        }

        /// <summary>Gradient noise at (x, y), 0 to 1 across the tile, about -1 to 1, on a lattice of <paramref name="period"/> cells that
        /// wraps at the tile's edges.</summary>
        static double Noise(double x, double y, int period, int seed)
        {
            double px = x * period, py = y * period;
            double fx = Math.Floor(px), fy = Math.Floor(py), tx = px - fx, ty = py - fy;
            double Corner(int cx, int cy)
            {
                int gx = (((int)fx + cx) % period + period) % period, gy = (((int)fy + cy) % period + period) % period;
                double a = 2 * Math.PI * Hash(gx, gy, seed);
                return Math.Cos(a) * (tx - cx) + Math.Sin(a) * (ty - cy);
            }
            double u = tx * tx * tx * (tx * (6 * tx - 15) + 10), v = ty * ty * ty * (ty * (6 * ty - 15) + 10);
            double top = Corner(0, 0) + u * (Corner(1, 0) - Corner(0, 0)), bottom = Corner(0, 1) + u * (Corner(1, 1) - Corner(0, 1));
            return 1.5 * (top + v * (bottom - top));
        }

        // 0 to 1, the same for the same numbers on every machine.
        static double Hash(int a, int b, int seed)
        {
            uint h = unchecked((uint)a * 0x9E3779B1u ^ (uint)b * 0x85EBCA77u ^ (uint)seed * 0xC2B2AE3Du);
            h = unchecked((h ^ h >> 15) * 0x2C1B3C6Du);
            h = unchecked((h ^ h >> 12) * 0x297A2D39u);
            return (h ^ h >> 15) / 4294967296.0;
        }

        // ---- on the graphics card ----

        static Task<byte[]>[]? s_pixels;
        static readonly Dictionary<(IntPtr Renderer, GroundFamily Family), IntPtr> s_textures = new();

        /// <summary>The family's texture for <paramref name="renderer"/>, made once and kept; zero while its pixels are being worked out on
        /// worker threads (all families' from the first call). UI thread only.</summary>
        public static IntPtr TryTexture(GroundFamily family, IntPtr renderer)
        {
            s_pixels ??= Array.ConvertAll(Enum.GetValues<GroundFamily>(), f => Task.Run(() => Pixels(f)));
            if (s_textures.TryGetValue((renderer, family), out var known))
                return known;
            if (!s_pixels[(int)family].IsCompletedSuccessfully)
                return IntPtr.Zero;
            var texture = BodyDetailTiles.Create(renderer, s_pixels[(int)family].Result, Size, "GroundDetail");
            return s_textures[(renderer, family)] = texture;
        }
    }
}
