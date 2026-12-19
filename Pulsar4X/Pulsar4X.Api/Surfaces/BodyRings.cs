using System;
using System.Collections.Generic;

namespace Pulsar4X.Api.Surfaces;

/// <summary>One ring (or ringlet) of a ring system: from <see cref="InnerM"/> to <see cref="OuterM"/> from the planet's centre,
/// with an opacity (0 clear, 1 opaque) to starlight seen through it.</summary>
public sealed record RingBand(double InnerM, double OuterM, double Opacity);

/// <summary>
/// A planet's rings (map-zoom item 6), drawn in its equatorial plane; visual only, no game effect. From mod data for Sol's giants
/// (<c>SystemBodyBlueprint.Rings</c>), else generated now and then for a generated giant (<see cref="Generated"/>). The look is
/// <see cref="TexturePath"/> when given (a strip, inner edge on the left: colour, and opacity in alpha), else
/// <see cref="Colour"/> over <see cref="Bands"/> (or one band from <see cref="InnerM"/> to <see cref="OuterM"/> at
/// <see cref="Opacity"/>), with a seeded fine structure.
/// </summary>
public sealed record BodyRings(double InnerM, double OuterM, double Opacity, byte R, byte G, byte B)
{
    /// <summary>Radial strip picture (absolute path), or null.</summary>
    public string? TexturePath { get; init; }

    /// <summary>The rings within <see cref="InnerM"/> to <see cref="OuterM"/>; empty: one band over the whole span.</summary>
    public IReadOnlyList<RingBand> Bands { get; init; } = Array.Empty<RingBand>();

    /// <summary>Seed of the fine structure (ringlets and gaps); 0 for none.</summary>
    public int Seed { get; init; }

    /// <summary>The colour as a tuple.</summary>
    public (byte r, byte g, byte b) Colour => (R, G, B);

    /// <summary>
    /// The opacity at <paramref name="n"/> evenly spaced radii from <see cref="InnerM"/> to <see cref="OuterM"/> (the centres of
    /// <paramref name="n"/> equal steps), from the bands, roughened by the seeded fine structure. The picture's alpha, when there
    /// is one, is read by the client instead.
    /// </summary>
    public float[] OpacityProfile(int n)
    {
        var profile = new float[n];
        var rng = Seed != 0 ? new Random(Seed) : null;
        // Fine structure: a few dozen ringlets' worth of smooth random brightness, the same for a seed.
        int waves = 24;
        var phase = new double[waves];
        var freq = new double[waves];
        var amp = new double[waves];
        for (int k = 0; k < waves && rng != null; k++)
        {
            phase[k] = rng.NextDouble() * 2 * Math.PI;
            freq[k] = 3 + rng.NextDouble() * 120;
            amp[k] = (0.5 + rng.NextDouble()) / Math.Sqrt(freq[k]);
        }
        for (int i = 0; i < n; i++)
        {
            double r = InnerM + (OuterM - InnerM) * (i + 0.5) / n;
            double o = 0;
            if (Bands.Count == 0)
                o = Opacity;
            else
                foreach (var b in Bands)
                    if (r >= b.InnerM && r <= b.OuterM)
                        o = Math.Max(o, b.Opacity);
            if (rng != null && o > 0)
            {
                double t = (r - InnerM) / (OuterM - InnerM), w = 0;
                for (int k = 0; k < waves; k++)
                    w += amp[k] * Math.Sin(freq[k] * t + phase[k]);
                o *= Math.Clamp(1 + 0.9 * w, 0.1, 1.6);
            }
            profile[i] = (float)Math.Clamp(o, 0, 1);
        }
        return profile;
    }

    /// <summary>Chance a generated gas giant has rings worth drawing.</summary>
    public const double GasGiantChance = 0.35;
    /// <summary>Chance a generated ice giant has rings.</summary>
    public const double IceGiantChance = 0.5;

    /// <summary>
    /// Rings for a generated giant of radius <paramref name="radiusM"/>, from its surface seed, or null (most have none): a gas
    /// giant <see cref="GasGiantChance"/> of the time, an ice giant <see cref="IceGiantChance"/>; nothing for other bodies. Inside
    /// about 2.5 planet radii (where a moon would be torn apart), one to four bands with gaps, faint and dark to bright and icy.
    /// </summary>
    public static BodyRings? Generated(int surfaceSeed, SurfaceStyle style, double radiusM)
    {
        double chance = style switch
        {
            SurfaceStyle.GasGiant => GasGiantChance,
            SurfaceStyle.IceGiant => IceGiantChance,
            _ => 0,
        };
        if (chance <= 0 || !(radiusM > 0))
            return null;
        var rng = new Random(unchecked(surfaceSeed * 31 + 0x52494E47)); // "RING"
        if (rng.NextDouble() >= chance)
            return null;
        double inner = radiusM * (1.25 + 0.35 * rng.NextDouble());
        double outer = Math.Min(radiusM * 2.5, inner * (1.15 + 0.6 * rng.NextDouble()));
        // Bright icy (Saturn) now and then; usually faint dust (Jupiter) or dark narrow rings (Uranus).
        double kind = rng.NextDouble();
        double opacity = kind < 0.25 ? 0.5 + 0.4 * rng.NextDouble() : kind < 0.65 ? 0.05 + 0.1 * rng.NextDouble() : 0.2 + 0.3 * rng.NextDouble();
        byte grey = (byte)(kind < 0.25 ? 200 + rng.Next(40) : 90 + rng.Next(70));
        byte r = (byte)Math.Min(255, grey + rng.Next(20)), g = (byte)Math.Min(255, grey + rng.Next(10)), b = (byte)Math.Max(0, grey - rng.Next(30));
        int bandCount = 1 + rng.Next(4);
        var bands = new List<RingBand>();
        double span = outer - inner;
        double at = inner;
        for (int i = 0; i < bandCount && at < outer; i++)
        {
            double width = span / bandCount * (0.5 + 0.5 * rng.NextDouble());
            double gap = span / bandCount - width;
            bands.Add(new RingBand(at, Math.Min(outer, at + width), opacity * (0.5 + rng.NextDouble())));
            at += width + gap;
        }
        return new BodyRings(inner, outer, opacity, r, g, b) { Bands = bands, Seed = rng.Next(1, int.MaxValue) };
    }
}
