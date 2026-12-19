using System;

namespace Pulsar4X.Api.Surfaces;

/// <summary>
/// How a body is turned in its star system at a game time: one convention shared by the map's globe and the engine (colony
/// sites, strikes, landing), so a place on a body is at the same spot in both (map-zoom items 8 and 9).
/// <para>Body frame: +Z the spin axis (north), longitude 0 on +X, east toward +Y (latitude and longitude as
/// <see cref="BodySurface.ToUnit"/>). System frame: the map's X and Y, Z out of the map.</para>
/// <para>The north pole leans by the axial tilt toward <c>poleAzimuth</c> (an angle in the map plane from +X): body to system
/// is Rz(poleAzimuth - 90°) · Rx(-axialTilt) · Rz(spin).</para>
/// <para>The spin follows the local clock: a body turns once a day (its day length taken as the solar day), and longitude 0
/// has the star overhead (local noon) at 12:00 of each day counted from <see cref="Epoch"/> (on Earth: noon UTC over
/// Greenwich). So the lit side and the terminator always match where the star is at the game time, wherever the body is on
/// its orbit. The pole's lean sets the seasons (<see cref="NorthernWinterSolstice"/>).</para>
/// A view effect for the map and a reference frame for site positions; no new game state.
/// </summary>
public static class BodySpin
{
    /// <summary>Day 0, 00:00 of the local clock: 2000-01-01 00:00 UTC.</summary>
    public static readonly DateTime Epoch = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// The calendar's northern winter solstice (2000-12-21 13:37 UTC). A body's north pole leans away from its star then: its pole
    /// azimuth is the direction of the body from its parent at this date (the engine's <c>BodyOrientation.PoleAzimuth</c>). On
    /// Earth that gives winter in the north in December and summer in June whatever the phase and frame of the system's orbits
    /// (the game's Earth has its perihelion in April); for other bodies it is an arbitrary but fixed lean.
    /// </summary>
    public static readonly DateTime NorthernWinterSolstice = new(2000, 12, 21, 13, 37, 0, DateTimeKind.Utc);

    /// <summary>A body-frame direction in the system frame (see the class summary).</summary>
    public static (double x, double y, double z) BodyToSystem(double x, double y, double z, double spin, double axialTilt, double poleAzimuth)
    {
        double cs = Math.Cos(spin), ss = Math.Sin(spin);
        double x1 = x * cs - y * ss, y1 = x * ss + y * cs;
        // Rx(-axialTilt): the pole (0, 0, 1) goes to (0, sin, cos).
        double ca = Math.Cos(axialTilt), sa = Math.Sin(axialTilt);
        double y2 = y1 * ca + z * sa, z2 = -y1 * sa + z * ca;
        double p = poleAzimuth - Math.PI / 2, cp = Math.Cos(p), sp = Math.Sin(p);
        return (x1 * cp - y2 * sp, x1 * sp + y2 * cp, z2);
    }

    /// <summary>The inverse of <see cref="BodyToSystem"/>.</summary>
    public static (double x, double y, double z) SystemToBody(double x, double y, double z, double spin, double axialTilt, double poleAzimuth)
    {
        double p = poleAzimuth - Math.PI / 2, cp = Math.Cos(p), sp = Math.Sin(p);
        double x1 = x * cp + y * sp, y2 = -x * sp + y * cp;
        double ca = Math.Cos(axialTilt), sa = Math.Sin(axialTilt);
        double y1 = y2 * ca - z * sa, z1 = y2 * sa + z * ca;
        double cs = Math.Cos(spin), ss = Math.Sin(spin);
        return (x1 * cs + y1 * ss, -x1 * ss + y1 * cs, z1);
    }

    /// <summary>The longitude (radians) with the star overhead at <paramref name="now"/> on a body with a day of
    /// <paramref name="daySeconds"/>: 0 at local noon, moving west as the day goes on.</summary>
    public static double SubStellarLongitude(DateTime now, double daySeconds)
    {
        double days = (now - Epoch).TotalSeconds / daySeconds;
        double f = days - Math.Floor(days);
        return Math.PI * (1 - 2 * f);
    }

    /// <summary>
    /// The spin (radians) at <paramref name="now"/>: the turn about the pole that puts the star, in the system-frame direction
    /// (<paramref name="starX"/>, <paramref name="starY"/>, <paramref name="starZ"/>) from the body, over
    /// <see cref="SubStellarLongitude"/>. 0 with no day length or no star direction.
    /// </summary>
    public static double SpinAt(DateTime now, double daySeconds, double axialTilt, double poleAzimuth, double starX, double starY, double starZ = 0)
    {
        if (!(daySeconds > 0) || starX == 0 && starY == 0 && starZ == 0)
            return 0;
        // The star in the body frame before the spin.
        var (qx, qy, _) = SystemToBody(starX, starY, starZ, 0, axialTilt, poleAzimuth);
        double alpha = Math.Atan2(qy, qx);
        double spin = alpha - SubStellarLongitude(now, daySeconds);
        return Math.IEEERemainder(spin, 2 * Math.PI);
    }

    /// <summary>The system-frame unit vector from a body's centre to <paramref name="latitudeDeg"/>, <paramref name="longitudeDeg"/>
    /// on its turning surface.</summary>
    public static (double x, double y, double z) SiteDirection(double latitudeDeg, double longitudeDeg, double spin, double axialTilt, double poleAzimuth)
    {
        var (bx, by, bz) = BodySurface.ToUnit(latitudeDeg, longitudeDeg);
        return BodyToSystem(bx, by, bz, spin, axialTilt, poleAzimuth);
    }

    /// <summary>The system-frame spin axis (north) of a body.</summary>
    public static (double x, double y, double z) Pole(double axialTilt, double poleAzimuth) => BodyToSystem(0, 0, 1, 0, axialTilt, poleAzimuth);
}
