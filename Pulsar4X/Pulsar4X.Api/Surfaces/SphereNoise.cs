namespace Pulsar4X.Api.Surfaces;

/// <summary>
/// Seeded 3D gradient noise (Perlin's improved noise, 2002) and fractal sums of it. Sampled at points on the unit sphere it has
/// no seam and no pole pinch, unlike noise over latitude and longitude. Pure and deterministic for a seed.
/// </summary>
public sealed class SphereNoise
{
    readonly int[] _perm = new int[512];

    public SphereNoise(int seed)
    {
        var p = new int[256];
        for (int i = 0; i < 256; i++)
            p[i] = i;
        // Fisher-Yates with a small fixed generator, so the table does not hang on System.Random's implementation.
        uint state = (uint)seed * 2654435761u + 0x9E3779B9u;
        for (int i = 255; i > 0; i--)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            int j = (int)(state % (uint)(i + 1));
            (p[i], p[j]) = (p[j], p[i]);
        }
        for (int i = 0; i < 512; i++)
            _perm[i] = p[i & 255];
    }

    /// <summary>Noise at (x, y, z), about -1 to 1, 0 at every integer lattice point.</summary>
    public double Noise(double x, double y, double z)
    {
        double fx = Math.Floor(x), fy = Math.Floor(y), fz = Math.Floor(z);
        int X = (int)fx & 255, Y = (int)fy & 255, Z = (int)fz & 255;
        x -= fx;
        y -= fy;
        z -= fz;
        double u = Fade(x), v = Fade(y), w = Fade(z);
        var p = _perm;
        int A = p[X] + Y, AA = p[A] + Z, AB = p[A + 1] + Z;
        int B = p[X + 1] + Y, BA = p[B] + Z, BB = p[B + 1] + Z;
        return Lerp(w,
            Lerp(v, Lerp(u, Grad(p[AA], x, y, z), Grad(p[BA], x - 1, y, z)),
                    Lerp(u, Grad(p[AB], x, y - 1, z), Grad(p[BB], x - 1, y - 1, z))),
            Lerp(v, Lerp(u, Grad(p[AA + 1], x, y, z - 1), Grad(p[BA + 1], x - 1, y, z - 1)),
                    Lerp(u, Grad(p[AB + 1], x, y - 1, z - 1), Grad(p[BB + 1], x - 1, y - 1, z - 1))));
    }

    /// <summary>Fractal (fBm) sum of <paramref name="octaves"/> octaves, each twice the frequency and half the weight of the last,
    /// scaled back to about -1 to 1.</summary>
    public double Fbm(double x, double y, double z, int octaves, double lacunarity = 2.0, double gain = 0.5)
    {
        double sum = 0, amplitude = 1, norm = 0;
        for (int i = 0; i < octaves; i++)
        {
            sum += amplitude * Noise(x, y, z);
            norm += amplitude;
            amplitude *= gain;
            x *= lacunarity;
            y *= lacunarity;
            z *= lacunarity;
            // Shift each octave so their lattice zeros do not line up.
            x += 17.31;
            y -= 9.77;
            z += 3.19;
        }
        return sum / norm * 1.6;
    }

    static double Fade(double t) => t * t * t * (t * (t * 6 - 15) + 10);

    static double Lerp(double t, double a, double b) => a + t * (b - a);

    static double Grad(int hash, double x, double y, double z)
    {
        int h = hash & 15;
        double u = h < 8 ? x : y;
        double v = h < 4 ? y : h == 12 || h == 14 ? x : z;
        return ((h & 1) == 0 ? u : -u) + ((h & 2) == 0 ? v : -v);
    }
}
