using System;
using System.Collections.Concurrent;
using Pulsar4X.Api.Surfaces;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// An Earth-like body's clouds on the map, close up only (Earth detail job, 18 Dec 2026): a seeded field on the unit sphere,
    /// so a body's clouds stay put and differ from another's. Large systems from a domain-warped fBm, stretched east-west and
    /// biased by latitude (cloudy near the equator and at 50 to 65°, clear in the subtropics); with extra octaves (a detail
    /// tile) the edges sharpen and gain wisps and small swirls. Visual only: the engine never reads it. Thread-safe.
    /// <para>The coverage, the latitude bands and the edge widths are picked for looks: verify by eye.</para>
    /// </summary>
    public sealed class CloudField
    {
        /// <summary>The whole-sphere cloud texture's width (height half): as fine as the body's fine texture.</summary>
        public const int TextureWidth = 2048;
        /// <summary>The cover noise's lowest frequency (cycles per unit length on the unit sphere): systems about a third of the
        /// radius across.</summary>
        public const double BaseFrequency = 3;
        /// <summary>Octaves of the cover noise in the whole-sphere texture: the finest about three of its texels long.</summary>
        public const int BaseOctaves = 6;
        /// <summary>The finest base octave's frequency.</summary>
        public const double FinestFrequency = BaseFrequency * 32;
        /// <summary>North-south squeeze of the noise: cloud bands run east-west.</summary>
        const double ZonalStretch = 1.8;
        /// <summary>Most a cloud covers the ground (a little shows through the thickest).</summary>
        public const float MaxCover = 0.94f;
        /// <summary>The cover threshold and the half-width of its soft edge in the whole-sphere texture; each extra octave
        /// halves the edge (as each halves the texel), so edges stay a few texels sharp however close the view.</summary>
        const double Threshold = 0.06, Edge = 0.15, EdgeNarrowing = 0.5, MinEdge = 0.0002;
        /// <summary>How far into a cloud (in the noise) it thickens from thin and see-through at its edge to its thickest.</summary>
        const double Thickening = 0.3;
        /// <summary>Weight change per extra octave: more than a half, so the finer octaves' slopes grow and their wisps show.</summary>
        const double ExtraGain = 0.62;

        readonly SphereNoise _cover, _warp;
        static readonly ConcurrentDictionary<int, CloudField> s_fields = new();

        public CloudField(int seed)
        {
            _cover = new SphereNoise(seed ^ 0x3c6ef372);
            _warp = new SphereNoise(seed ^ 0x1b873593);
        }

        /// <summary>The shared field for a body's surface seed.</summary>
        public static CloudField For(int seed) => s_fields.GetOrAdd(seed, s => new CloudField(s));

        /// <summary>An Earth-like body: solid ground with water and air enough for weather, not so thick that only cloud tops show
        /// (Venus, drawn as cloud already).</summary>
        public static bool Has(BodySurfaceParams? p)
            => p is { Style: SurfaceStyle.Rocky, HydroExtentPercent: > 0, PressureAtm: > 0.3 and <= 10 };

        /// <summary>Extra octaves for a tile: enough that the finest is about two texels long.</summary>
        public static int ExtraOctaves(in DetailBounds b, int size)
        {
            double texelRad = (b.LatMaxDeg - b.LatMinDeg) / size * Math.PI / 180;
            return Math.Clamp((int)Math.Ceiling(Math.Log2(1 / (2 * texelRad) / (FinestFrequency * ZonalStretch))), 0, 10);
        }

        /// <summary>
        /// The cloud at the unit vector (x, y, z): its cover (0 clear to <see cref="MaxCover"/>; a cloud's edge is sharp but thin
        /// and see-through, thickening inward) and brightness (0.7 to 1: brighter where thick, lumpy close up), with
        /// <paramref name="extraOctaves"/> octaves past the whole-sphere texture's.
        /// </summary>
        public (float cover, float shade) At(double x, double y, double z, int extraOctaves)
        {
            // Swirls: the cover noise read through a slowly varying offset (domain warp).
            double wx = _warp.Fbm(2 * x, 2 * y, 2 * z, 3);
            double wy = _warp.Fbm(2 * x + 5.2, 2 * y - 1.3, 2 * z + 7.7, 3);
            double wz = _warp.Fbm(2 * x - 3.1, 2 * y + 8.4, 2 * z - 2.6, 3);
            double qx = x + 0.22 * wx, qy = y + 0.22 * wy, qz = z + 0.22 * wz;
            if (extraOctaves > 0)
            {
                // Small eddies, about a hundredth of the radius across, for the close-up only.
                const double F = 40, A = 0.006;
                qx += A * _warp.Noise(F * qx + 11.1, F * qy, F * qz);
                qy += A * _warp.Noise(F * qx, F * qy + 23.7, F * qz);
                qz += A * _warp.Noise(F * qx, F * qy, F * qz + 37.3);
            }
            double sx = BaseFrequency * qx, sy = BaseFrequency * qy, sz = BaseFrequency * ZonalStretch * qz;
            double n = _cover.Fbm(sx, sy, sz, BaseOctaves);
            // The extra octaves' sum on its own, scaled to about -1 to 1: a cloud's lumps and cells close up.
            double fine = 0;
            if (extraOctaves > 0)
            {
                // The fBm carried on (Fbm's six weights sum to about 2, scaled by 1.6), each octave a little stronger than half.
                double f = 64, w = 1.6 / 1.97 / 64 * 1.2, sum = 0, norm = 0;
                for (int k = 0; k < extraOctaves; k++, f *= 2, w *= ExtraGain)
                {
                    double o = w * _cover.Noise(sx * f + 31.7 * k, sy * f, sz * f);
                    n += o;
                    sum += o;
                    norm += w;
                }
                fine = Math.Clamp(1.6 * sum / norm, -1, 1);
            }
            n += LatitudeBias(z);
            double edge = Math.Max(MinEdge, Edge * Math.Pow(EdgeNarrowing, extraOctaves));
            double t = Math.Clamp((n - Threshold + edge) / (2 * edge), 0, 1);
            double thick = Math.Clamp((n - Threshold) / Thickening, 0, 1);
            // Thin and see-through at the edge, thickening inward.
            float cover = (float)(t * t * (3 - 2 * t) * (0.55 + 0.45 * thick)) * MaxCover;
            double shade = Math.Clamp(0.76 + 0.2 * thick + 0.1 * fine, 0.7, 1);
            return (cover, (float)shade);
        }

        /// <summary>Cloudier along the equator (the convergence zone) and at 50 to 65° (the storm tracks), clearer in the
        /// subtropics around 25°; by the sine of the latitude.</summary>
        static double LatitudeBias(double sinLat)
        {
            double lat = Math.Abs(Math.Asin(Math.Clamp(sinLat, -1, 1))) * 180 / Math.PI;
            static double Bump(double d, double width) => Math.Exp(-(d / width) * (d / width));
            return 0.1 * Bump(lat, 8) - 0.14 * Bump(lat - 25, 10) + 0.1 * Bump(lat - 57, 12);
        }

        /// <summary>The cloud colour, unlit: white with a touch of blue, by brightness.</summary>
        public static (byte r, byte g, byte b) Colour(float shade)
            => ((byte)(246 * shade), (byte)(248 * shade), (byte)(252 * shade));

        /// <summary>Fills rows <paramref name="firstRow"/> to <paramref name="firstRow"/> + <paramref name="rows"/> - 1 of the
        /// whole-sphere cloud texture (equirectangular as <see cref="BodySurfaceTexture"/>; alpha is the cover).</summary>
        public void FillTexture(int width, int height, Span<byte> rgba, int firstRow, int rows)
        {
            for (int j = firstRow; j < Math.Min(height, firstRow + rows); j++)
            {
                double lat = 90 - (j + 0.5) * 180.0 / height;
                for (int i = 0; i < width; i++)
                {
                    var (x, y, z) = BodySurface.ToUnit(lat, -180 + (i + 0.5) * 360.0 / width);
                    var (cover, shade) = At(x, y, z, 0);
                    var (r, g, b) = Colour(shade);
                    int o = 4 * (j * width + i);
                    rgba[o] = r;
                    rgba[o + 1] = g;
                    rgba[o + 2] = b;
                    rgba[o + 3] = (byte)Math.Round(cover * 255);
                }
            }
        }
    }
}
