using System;

namespace Pulsar4X.Api;

/// <summary>
/// Cargo planes 1222: goods moved between two colonies on one body arrive at once (<c>SameBody.Move</c>), and the map shows the move
/// as cargo planes flying between the two colonies for a while afterwards. These are the numbers for that show, shared by the
/// engine (which keeps a flight until its last plane is home) and the client (which draws the planes). Visual only.
/// <para>
/// A plane carries <see cref="PlaneKg"/>. A move needs one round trip per plane load; up to <see cref="MaxPlanes"/> planes share them,
/// each flying the same number of round trips (at most <see cref="MaxRoundTrips"/>). A leg takes the great-circle distance over
/// <see cref="CruiseMps"/>, at least <see cref="MinLegS"/>. The planes leave one after another, a round trip over the plane count apart.
/// </para>
/// </summary>
public static class CargoPlaneSchedule
{
    /// <summary>One plane's load, kg.</summary>
    public const double PlaneKg = 100_000;

    /// <summary>The most planes drawn for one move.</summary>
    public const int MaxPlanes = 6;

    /// <summary>The most round trips one plane flies for one move.</summary>
    public const int MaxRoundTrips = 3;

    /// <summary>Cruise speed along the ground, m/s (a jet freighter).</summary>
    public const double CruiseMps = 250;

    /// <summary>The shortest leg, seconds, so neighbouring colonies still show a flight.</summary>
    public const double MinLegS = 20 * 60;

    /// <summary>Round trips <paramref name="kg"/> needs: one per plane load, at least one.</summary>
    public static int Trips(double kg) => kg > 0 ? (int)Math.Min(int.MaxValue / 2, Math.Max(1, Math.Ceiling(kg / PlaneKg - 1e-9))) : 1;

    /// <summary>Planes flying a move of <paramref name="kg"/>.</summary>
    public static int Planes(double kg) => Math.Clamp(Trips(kg), 1, MaxPlanes);

    /// <summary>Round trips each plane flies for a move of <paramref name="kg"/>.</summary>
    public static int RoundTrips(double kg)
    {
        int planes = Planes(kg);
        return Math.Clamp((Trips(kg) + planes - 1) / planes, 1, MaxRoundTrips);
    }

    /// <summary>One leg's time, seconds, over <paramref name="distanceM"/> of ground.</summary>
    public static double LegSeconds(double distanceM) => Math.Max(MinLegS, (double.IsFinite(distanceM) ? Math.Max(0, distanceM) : 0) / CruiseMps);

    /// <summary>Seconds between one plane's take-off and the next.</summary>
    public static double GapS(double legS, int planes) => 2 * legS / Math.Max(1, planes);

    /// <summary>When the last plane of a flight is home.</summary>
    public static DateTime EndOf(DateTime startedAt, double legS, int planes, int roundTrips)
        => startedAt + TimeSpan.FromSeconds(GapS(legS, planes) * (Math.Max(1, planes) - 1) + 2 * legS * Math.Max(1, roundTrips));

    /// <summary>
    /// Where plane <paramref name="index"/> is at <paramref name="now"/>: null when it is on the ground (not yet off, or home);
    /// else the share of the leg flown (0 at the source, 1 at the destination along the way out; counting back down on the way home)
    /// and whether it is on its way home.
    /// </summary>
    public static (double Along, bool Returning)? Phase(DateTime startedAt, double legS, int planes, int roundTrips, int index, DateTime now)
    {
        if (!(legS > 0) || index < 0 || index >= planes)
            return null;
        double t = (now - startedAt).TotalSeconds - GapS(legS, planes) * index;
        if (t < 0 || t >= 2 * legS * Math.Max(1, roundTrips))
            return null;
        double inTrip = t % (2 * legS);
        return inTrip < legS ? (inTrip / legS, false) : (2 - inTrip / legS, true);
    }
}
