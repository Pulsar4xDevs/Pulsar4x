using System;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;

namespace Pulsar4X.Colonies.Impact;

/// <summary>
/// Where a colony's <see cref="ColonySite3D"/> sits on its body: the body's radius and surface gravity, and the colony's place on
/// the sphere as a local east-north-up frame. The site frame (+X east, +Y north, +Z up, Z = 0 the ground at the site's centre)
/// maps onto the body with the surface's curvature (a point 2.5 km out on Earth is about 0.5 m lower than a flat patch).
/// <para>The place comes from the colony's position against its body's (the game puts a colony at a point on its body's surface);
/// latitude and longitude are in the star system's frame, since the game does not model a body's spin axis. A colony at the
/// body's centre (no position) is put at the body's north pole of that frame.</para>
/// <para>The planet impact model (<see cref="PlanetImpact.PlanetImpactSim"/>) is axisymmetric about the line through the impact point
/// and the body's centre: <see cref="OnImpactAxis"/> gives a site point's ring coordinates in it.</para>
/// </summary>
public sealed record ColonySurfacePatch(int BodyId, string BodyName, double BodyRadiusM, double SurfaceGravityMs2, Vec3d Up, Vec3d East, Vec3d North,
    double LatitudeDeg, double LongitudeDeg)
{
    /// <summary>Gravity used when the body gives none, m/s².</summary>
    public const double DefaultGravityMs2 = 9.81;

    /// <summary>The patch of <paramref name="colony"/> on its body, its site where the body has turned it at <paramref name="at"/>
    /// (the colony's time when null).</summary>
    public static ColonySurfacePatch Of(Entity colony, DateTime? at = null)
    {
        var body = colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? info.PlanetEntity : null;
        if (body == null || !body.TryGetDataBlob<MassVolumeDB>(out var mv))
            throw new ArgumentException("The colony is on no body with a size.", nameof(colony));
        double g = body.TryGetDataBlob<SystemBodyInfoDB>(out var bodyInfo) && bodyInfo.Gravity > 0 && double.IsFinite(bodyInfo.Gravity)
            ? bodyInfo.Gravity : DefaultGravityMs2;
        var up = new Vec3d(0, 0, 1);
        // A sited colony: where its site has turned to now, east and north by the body's own pole (map-zoom item 9).
        if (info!.SiteLatitudeDeg is { } lat && info.SiteLongitudeDeg is { } lon)
        {
            var site = Pulsar4X.Colonies.ColonySites.UpAt(body, lat, lon, at ?? colony.StarSysDateTime);
            var pole = Pulsar4X.Galaxy.BodyOrientation.Pole(body);
            return At(body.Id, body.GetOwnersName(), mv.RadiusInM, g, new Vec3d(site.X, site.Y, site.Z), new Vec3d(pole.X, pole.Y, pole.Z), lat, lon);
        }
        if (colony.TryGetDataBlob<PositionDB>(out var pos) && body.TryGetDataBlob<PositionDB>(out var bodyPos))
        {
            var d = pos.AbsolutePosition - bodyPos.AbsolutePosition;
            var v = new Vec3d(d.X, d.Y, d.Z);
            if (v.Length > 1e-6)
                up = v.Normalized();
        }
        return At(body.Id, body.GetOwnersName(), mv.RadiusInM, g, up);
    }

    /// <summary>A patch at the place <paramref name="up"/> points to on a body of <paramref name="radiusM"/>, east and north by
    /// <paramref name="pole"/> (the system's Z when not given); its latitude and longitude as given, else from up in the system frame.</summary>
    public static ColonySurfacePatch At(int bodyId, string bodyName, double radiusM, double gravityMs2, Vec3d up, Vec3d? pole = null,
        double? latitudeDeg = null, double? longitudeDeg = null)
    {
        up = up.Normalized();
        // East is the pole crossed with up; at a pole, the system's X axis stands in for east.
        var axis = pole ?? new Vec3d(0, 0, 1);
        var east = Cross(axis, up);
        if (east.Length < 1e-9)
            east = new Vec3d(0, up.Z >= 0 ? 1 : -1, 0);
        east = east.Normalized();
        var north = Cross(up, east).Normalized();
        double lat = latitudeDeg ?? Math.Asin(Math.Clamp(up.Z, -1, 1)) * 180 / Math.PI;
        double lon = longitudeDeg ?? Math.Atan2(up.Y, up.X) * 180 / Math.PI;
        return new ColonySurfacePatch(bodyId, bodyName, radiusM, gravityMs2, up, east, north, lat, lon);
    }

    /// <summary>A site point (+X east, +Y north, +Z up) on the body, body-centred metres: the ground follows the sphere.</summary>
    public Vec3d ToBody(Vec3d site)
    {
        double s = Math.Sqrt(site.X * site.X + site.Y * site.Y);
        double r = BodyRadiusM + site.Z;
        if (s < 1e-9)
            return Up * r;
        // Along the great circle from the site's centre towards (east, north), s metres of surface.
        var dir = (East * site.X + North * site.Y) * (1 / s);
        double theta = s / BodyRadiusM;
        return (Up * Math.Cos(theta) + dir * Math.Sin(theta)) * r;
    }

    /// <summary>How far below the site's flat ground plane the body's surface is, <paramref name="distanceM"/> from its centre, metres.</summary>
    public double CurvatureDropM(double distanceM) => BodyRadiusM * (1 - Math.Cos(distanceM / BodyRadiusM));

    /// <summary>Distance along the surface between two site points (their plan positions), metres.</summary>
    public double SurfaceDistanceM(Vec3d a, Vec3d b)
    {
        var pa = ToBody(a with { Z = 0 }).Normalized();
        var pb = ToBody(b with { Z = 0 }).Normalized();
        return Math.Acos(Math.Clamp(pa.Dot(pb), -1, 1)) * BodyRadiusM;
    }

    /// <summary>
    /// <paramref name="site"/> in the planet impact model's ring frame for an impact at <paramref name="impact"/>: R the distance
    /// from the impact line, Z along it from the body's centre (the impact point is at R 0, Z the body's radius).
    /// </summary>
    public (double R, double Z) OnImpactAxis(Vec3d site, Vec3d impact)
    {
        double theta = SurfaceDistanceM(site, impact) / BodyRadiusM;
        double r = BodyRadiusM + site.Z;
        return (r * Math.Sin(theta), r * Math.Cos(theta));
    }

    /// <summary>
    /// How something comes in here, moving at <paramref name="velocity"/> relative to the ground (system frame). Returns its angle
    /// above the horizontal (90: straight down; 0 or less: it does not come down here) and the side it comes from, in degrees
    /// clockwise from north. It comes from north when it falls straight down.
    /// </summary>
    public (double AngleDeg, double FromBearingDeg) Incoming(Vec3d velocity)
    {
        double speed = velocity.Length;
        if (!(speed > 0))
            return (90, 0);
        var from = velocity * (-1 / speed);
        double angle = Math.Asin(Math.Clamp(from.Dot(Up), -1, 1)) * 180 / Math.PI;
        var flat = from - Up * from.Dot(Up);
        double bearing = flat.Length > 1e-9 ? Math.Atan2(flat.Dot(East), flat.Dot(North)) * 180 / Math.PI : 0;
        return (angle, (bearing + 360) % 360);
    }

    /// <summary>
    /// The ground's velocity at <paramref name="up"/> on <paramref name="body"/> from its spin, system frame, m/s: prograde about
    /// the body's pole (its axial tilt leaning it, <see cref="Pulsar4X.Galaxy.BodyOrientation.Pole"/>), once per
    /// <see cref="SystemBodyInfoDB.LengthOfDay"/>, as <c>MoveMath.GetRelativeState</c> takes for a colony and the map's globe
    /// turns (map-zoom item 9). Zero with no day length.
    /// </summary>
    public static Vec3d GroundVelocity(Entity body, Vec3d up, double radiusM)
    {
        var r = up.Normalized() * radiusM;
        var v = Pulsar4X.Colonies.ColonySites.GroundVelocity(body, new Pulsar4X.Orbital.Vector3(r.X, r.Y, r.Z));
        return new Vec3d(v.X, v.Y, v.Z);
    }

    static Vec3d Cross(Vec3d a, Vec3d b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}
