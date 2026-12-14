using System;

namespace Pulsar4X.Api;

/// <summary>
/// The shape of a missile's nose, shared by every place a missile is drawn (the Missile Designer's stack view, the map's
/// true-scale missile): a blunted ogive. The body cylinder runs into a curved ogive that meets it smoothly (no shoulder) and
/// ends in a rounded tip instead of a point. Pure numbers, metres, no engine or UI types.
/// </summary>
/// <remarks>
/// The profile is a spherically blunted tangent ogive worked out for a nose <see cref="ReferenceLengthToRadius"/> body radii
/// long with a tip sphere of <see cref="Bluntness"/> body radii, then stretched or squashed along the axis to whatever nose
/// length the body gets (<see cref="Length_m"/>), so a short nose stays rounded too. The nose length rule is unchanged from the
/// old cone: <see cref="LengthToDiameter"/> diameters, at most <see cref="MaxFraction"/> of the body.
/// </remarks>
public static class MissileNoseProfile
{
    /// <summary>Nose length over body diameter, capped by <see cref="MaxFraction"/> of the body length.</summary>
    public const double LengthToDiameter = 1.5;

    /// <summary>The nose is at most this share of the body's length.</summary>
    public const double MaxFraction = 0.3;

    /// <summary>Radius of the rounded tip over the body radius.</summary>
    public const double Bluntness = 0.4;

    /// <summary>Nose length over body radius the ogive is worked out at (the uncapped nose: 1.5 diameters).</summary>
    public const double ReferenceLengthToRadius = 2 * LengthToDiameter;

    /// <summary>Points along the nose from its base to the tip, both included, for drawn outlines.</summary>
    public const int Stations = 12;

    // The blunted ogive for radius 1 and length L: ogive radius rho, tip sphere centre xn and radius rn, the point xt where
    // sphere and ogive meet, and the apex xa, all from the sharp ogive's tip at x = 0 towards its base at x = L.
    const double L = ReferenceLengthToRadius;
    static readonly double Rho = (1 + L * L) / 2;
    static readonly double Xn = L - Math.Sqrt((Rho - Bluntness) * (Rho - Bluntness) - (Rho - 1) * (Rho - 1));
    static readonly double Yt = Bluntness * (Rho - 1) / (Rho - Bluntness);
    static readonly double Xt = Xn - Math.Sqrt(Bluntness * Bluntness - Yt * Yt);
    static readonly double Xa = Xn - Bluntness;

    /// <summary>
    /// The nose length for a body <paramref name="bodyLength_m"/> long and <paramref name="diameter_m"/> wide:
    /// <see cref="LengthToDiameter"/> diameters, at most <see cref="MaxFraction"/> of the body; 0 for a body with no size.
    /// </summary>
    public static double Length_m(double bodyLength_m, double diameter_m)
    {
        if (!(bodyLength_m > 0) || !(diameter_m > 0) || !double.IsFinite(bodyLength_m) || !double.IsFinite(diameter_m))
            return 0;
        return Math.Min(LengthToDiameter * diameter_m, MaxFraction * bodyLength_m);
    }

    /// <summary>
    /// Half-width of the nose as a fraction of the body radius at <paramref name="fromTip"/>, the distance from the tip as a
    /// fraction of the nose length: 0 at the tip, rising steeply round the rounded tip, 1 at the base where it meets the body
    /// with no shoulder. Outside 0..1 it is clamped.
    /// </summary>
    public static double HalfWidthFraction(double fromTip)
    {
        if (double.IsNaN(fromTip))
            return 0;
        fromTip = Math.Clamp(fromTip, 0, 1);
        double x = Xa + fromTip * (L - Xa);
        double y;
        if (x < Xt)
        {
            double dx = x - Xn;
            y = Math.Sqrt(Math.Max(0, Bluntness * Bluntness - dx * dx));
        }
        else
        {
            double dx = L - x;
            y = Math.Sqrt(Math.Max(0, Rho * Rho - dx * dx)) + 1 - Rho;
        }
        return Math.Clamp(y, 0, 1);
    }

    /// <summary>
    /// Station <paramref name="i"/> of <see cref="Stations"/> along the nose, as a distance from the tip over the nose length:
    /// 1 (the base) at i = 0 down to 0 (the tip) at the last, closer together towards the tip where the curve turns fastest.
    /// </summary>
    public static double StationFromTip(int i)
    {
        int last = Stations - 1;
        i = Math.Clamp(i, 0, last);
        if (i == last)
            return 0;
        return 1 - Math.Sin(Math.PI / 2 * i / last);
    }

    /// <summary>
    /// A missile's plan outline as flat x,y metres pairs, centred on the body, nose at +X, port at +Y: the body cylinder and the
    /// rounded nose. Counter-clockwise from the starboard tail corner, not closed (the last vertex joins the first). Empty for a
    /// body with no size.
    /// </summary>
    public static double[] BodyOutline(double length_m, double diameter_m)
    {
        if (!(length_m > 0) || !(diameter_m > 0) || !double.IsFinite(length_m) || !double.IsFinite(diameter_m))
            return Array.Empty<double>();
        double hl = length_m / 2, r = diameter_m / 2;
        double nose = Length_m(length_m, diameter_m);
        int last = Stations - 1;
        // Tail starboard, the starboard side of the nose base to the tip, the port side back to the base, tail port.
        var flat = new double[2 * (2 + 2 * last + 1)];
        int n = 0;
        void Add(double x, double y) { flat[n++] = x; flat[n++] = y; }
        Add(-hl, -r);
        for (int i = 0; i < last; i++)
        {
            double s = StationFromTip(i);
            Add(hl - s * nose, -r * HalfWidthFraction(s));
        }
        Add(hl, 0);
        for (int i = last - 1; i >= 0; i--)
        {
            double s = StationFromTip(i);
            Add(hl - s * nose, r * HalfWidthFraction(s));
        }
        Add(-hl, r);
        return flat;
    }
}
