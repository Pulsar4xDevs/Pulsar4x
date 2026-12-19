using System;
using Pulsar4X.Api.Surfaces;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A premade land/sea mask's coastline made fine for the map's close-up detail (Earth detail job, 18 Dec 2026). The mask (a
    /// <see cref="SurfaceMask"/> picture, one pixel about 20 km on Earth) is smoothed a little and read between its pixels, so
    /// the coast is a smooth line rather than pixel steps; then seeded fractal noise, from about twelve mask pixels down to the
    /// size asked for, moves the line by up to about a mask pixel either way: gentle at a mask pixel's scale (the coast keeps
    /// the mask's shape) and rougher the closer the view, giving coves, headlands and small islands along it.
    /// Each mask pixel stays on its own side at its centre (a one-pixel island survives the smoothing), noise aside.
    /// Away from a coast (two or three mask pixels and more) the smoothed mask is all land or all sea and the noise is too weak
    /// to change it, so land stays land and sea stays sea there. Visual only: the engine keeps the plain mask. Thread-safe.
    /// </summary>
    public sealed class CoastField
    {
        /// <summary>The noise's swing in the smoothed mask (0 sea, 1 land, the coast at 0.5): under a half, so it never turns
        /// all-land or all-sea ground.</summary>
        public const double Amplitude = 0.42;
        /// <summary>The noise's longest wavelength, in mask pixels.</summary>
        public const double LongestWavelengthPx = 12;
        /// <summary>Each octave's weight against the last: over a half, so the coast grows rougher closer in, as real ones do.</summary>
        const double Gain = 0.7;

        readonly int _width, _height;
        readonly float[] _land;
        readonly bool[] _maskLand;
        readonly SphereNoise _noise;

        /// <summary>From a mask's grey pixels (rows from the north, longitude -180° at the left edge; 128 and up is land) and the
        /// body's surface seed.</summary>
        public CoastField(int width, int height, byte[] grey, int seed)
        {
            _width = width;
            _height = height;
            _noise = new SphereNoise(seed ^ 0x6a09e667);
            _maskLand = new bool[width * height];
            var a = new float[width * height];
            for (int i = 0; i < a.Length; i++)
            {
                _maskLand[i] = grey[i] >= 128;
                a[i] = _maskLand[i] ? 1 : 0;
            }
            // A 1-4-6-4-1 blur along rows (wrapping in longitude), then along columns (clamped at the poles).
            ReadOnlySpan<float> k = stackalloc float[] { 1 / 16f, 4 / 16f, 6 / 16f, 4 / 16f, 1 / 16f };
            var b = new float[a.Length];
            for (int j = 0; j < height; j++)
                for (int i = 0; i < width; i++)
                {
                    float s = 0;
                    for (int t = -2; t <= 2; t++)
                        s += k[t + 2] * a[j * width + (i + t + width) % width];
                    b[j * width + i] = s;
                }
            for (int j = 0; j < height; j++)
                for (int i = 0; i < width; i++)
                {
                    float s = 0;
                    for (int t = -2; t <= 2; t++)
                        s += k[t + 2] * b[Math.Clamp(j + t, 0, height - 1) * width + i];
                    // Each pixel keeps its side at its centre, so a one-pixel island or strait is not smoothed away; only just,
                    // so the pixel grid does not come back as steps along a slanting coast.
                    a[j * width + i] = _maskLand[j * width + i] ? Math.Max(s, 0.58f) : Math.Min(s, 0.42f);
                }
            _land = a;
        }

        /// <summary>The mask at <paramref name="path"/> as a coast field, or null when it is missing or unreadable.</summary>
        public static CoastField? Load(string path, int seed)
        {
            try
            {
                var (w, h, grey) = PngGrey.Read(System.IO.File.ReadAllBytes(path));
                return new CoastField(w, h, grey, seed);
            }
            catch (Exception e) when (e is System.IO.IOException or System.IO.InvalidDataException or NotSupportedException or UnauthorizedAccessException)
            {
                Console.WriteLine($"Coast detail: mask {path} unreadable ({e.Message}); no coast detail.");
                return null;
            }
        }

        public int Width => _width;
        public int Height => _height;

        /// <summary>The plain mask at a latitude and longitude, degrees (its nearest pixel, as <see cref="SurfaceMask.IsSeaAt"/>).</summary>
        public bool MaskLandAt(double latDeg, double lonDeg)
        {
            int i = Math.Clamp((int)Math.Floor((lonDeg + 180) / 360 * _width), 0, _width - 1);
            int j = Math.Clamp((int)Math.Floor((90 - latDeg) / 180 * _height), 0, _height - 1);
            return _maskLand[j * _width + i];
        }

        /// <summary>The smoothed mask at a latitude and longitude, degrees: 0 sea, 1 land, read between pixel centres.</summary>
        public double SmoothAt(double latDeg, double lonDeg)
        {
            double fx = (lonDeg + 180) / 360 * _width - 0.5, fy = (90 - latDeg) / 180 * _height - 0.5;
            double x0 = Math.Floor(fx), y0 = Math.Floor(fy);
            double tx = fx - x0, ty = fy - y0;
            int i0 = (((int)x0 % _width) + _width) % _width, i1 = (i0 + 1) % _width;
            int j0 = Math.Clamp((int)y0, 0, _height - 1), j1 = Math.Clamp((int)y0 + 1, 0, _height - 1);
            double top = _land[j0 * _width + i0] + tx * (_land[j0 * _width + i1] - _land[j0 * _width + i0]);
            double bottom = _land[j1 * _width + i0] + tx * (_land[j1 * _width + i1] - _land[j1 * _width + i0]);
            return top + ty * (bottom - top);
        }

        /// <summary>Noise octaves for a tile of <paramref name="size"/> texels at those bounds: from <see cref="LongestWavelengthPx"/>
        /// mask pixels down to about two texels.</summary>
        public int Octaves(in DetailBounds b, int size)
        {
            double texelRad = (b.LatMaxDeg - b.LatMinDeg) / size * Math.PI / 180;
            double longest = LongestWavelengthPx * 2 * Math.PI / _width;
            return Math.Clamp((int)Math.Floor(Math.Log2(longest / (2 * texelRad))) + 1, 1, 14);
        }

        /// <summary>Land at the unit vector (x, y, z) with <paramref name="octaves"/> octaves of coast detail (0: the smoothed
        /// mask alone).</summary>
        public bool IsLand(double x, double y, double z, int octaves)
        {
            double lat = Math.Asin(Math.Clamp(z, -1, 1)) * 180 / Math.PI, lon = Math.Atan2(y, x) * 180 / Math.PI;
            double land = SmoothAt(lat, lon);
            if (land <= 0.5 - Amplitude || land >= 0.5 + Amplitude || octaves <= 0)
                return land >= 0.5;
            double f = _width / (LongestWavelengthPx * 2 * Math.PI), w = 1, sum = 0, norm = 0;
            for (int k = 0; k < octaves; k++, f *= 2, w *= Gain)
            {
                sum += w * _noise.Noise(x * f + 13.7 * k, y * f - 7.3 * k, z * f + 2.9 * k);
                norm += w;
            }
            double n = Math.Clamp(1.6 * sum / norm, -1, 1);
            return land + Amplitude * n >= 0.5;
        }

        /// <summary>This coast with <paramref name="octaves"/> octaves of detail, as a mask for <see cref="BodySurface"/>.</summary>
        public ISurfaceMask Detailed(int octaves) => new DetailedMask(this, octaves);

        sealed class DetailedMask(CoastField coast, int octaves) : ISurfaceMask
        {
            public bool IsSea(double x, double y, double z) => !coast.IsLand(x, y, z, octaves);
        }
    }
}
