using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Storage;

namespace Pulsar4X.Galaxy;

/// <summary>
/// ADA-284: the procedural delta-v map of a star system (<see cref="DeltaVMapView"/>). Patched conics on circular orbits:
/// <list type="bullet">
/// <item>A planet: a Hohmann round the star between the hub's orbit and the planet's. The transfer burn leaves the hub's low orbit
/// with the Hohmann's departure excess speed (<see cref="OberthBurn"/>); the capture burn brakes the arrival excess into the
/// planet's low orbit the same way.</item>
/// <item>A moon: a Hohmann round its planet from the planet's low orbit out to the moon's orbit, then the arrival excess braked into
/// the moon's low orbit.</item>
/// <item>Launch and landing: <see cref="SpaceportFuel.LowOrbitDv_mps"/>, the figures a Spaceport pays launch fuel for. With air the
/// landing is the deorbit burn alone (aerobraking).</item>
/// </list>
/// Low orbit is <see cref="OrbitMath.LowOrbitRadius(double)"/>. Asteroids and comets are left out.
/// </summary>
public static class DeltaVMap
{
    /// <summary>
    /// The burn (m/s) from a circular orbit of radius <paramref name="r_m"/> round a body of gravitational parameter
    /// <paramref name="mu"/> onto an escape with excess speed <paramref name="vInf_mps"/>, or from such an arrival into that orbit:
    /// √(v∞² + 2μ/r) − √(μ/r).
    /// </summary>
    public static double OberthBurn(double vInf_mps, double mu, double r_m)
        => Math.Sqrt(vInf_mps * vInf_mps + 2 * mu / r_m) - Math.Sqrt(mu / r_m);

    /// <summary>The two burns (m/s) of a Hohmann between circular orbits of radius <paramref name="r1_m"/> and <paramref name="r2_m"/> round <paramref name="mu"/>.</summary>
    public static (double Depart_mps, double Arrive_mps) Hohmann(double mu, double r1_m, double r2_m)
    {
        var burns = OrbitalMath.Hohmann(mu, r1_m, r2_m);
        return (burns[0].deltaV.Length(), burns[1].deltaV.Length());
    }

    static bool Mapped(BodyType type) => type is BodyType.Terrestrial or BodyType.GasGiant or BodyType.IceGiant or BodyType.DwarfPlanet
        or BodyType.GasDwarf or BodyType.Moon;

    static bool Landable(BodyType type) => type is not (BodyType.GasGiant or BodyType.IceGiant or BodyType.GasDwarf);

    static double Mu(Entity body) => GeneralMath.StandardGravitationalParameter(body.GetDataBlob<MassVolumeDB>().MassDry);

    static double LowOrbit(Entity body) => OrbitMath.LowOrbitRadius(body.GetDataBlob<MassVolumeDB>().RadiusInM);

    static double Sma(Entity body) => body.GetDataBlob<OrbitDB>().SemiMajorAxis;

    /// <summary>
    /// The map from <paramref name="origin"/> (a planet, or a moon: then its planet is the hub), names as <paramref name="factionId"/>
    /// knows them. Every mapped body of the system; the caller drops the ones the faction does not know.
    /// </summary>
    public static DeltaVMapView Build(Entity origin, int factionId)
    {
        if (origin.Manager is not StarSystem system)
            return DeltaVMapView.None("", "the origin is not in a star system");
        Entity? hub = origin;
        while (hub != null && hub.GetSOIParentEntity() is { } parent && parent.HasDataBlob<SystemBodyInfoDB>())
            hub = parent;
        if (hub == null || hub.GetSOIParentEntity() is not { } star || !hub.HasDataBlob<OrbitDB>() || !hub.HasDataBlob<MassVolumeDB>())
            return DeltaVMapView.None(system.ID, "the origin does not orbit a star");

        var bodies = system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
            .Where(b => Mapped(b.GetDataBlob<SystemBodyInfoDB>().BodyType) && b.HasDataBlob<MassVolumeDB>() && b.HasDataBlob<OrbitDB>()
                        && b.GetDataBlob<MassVolumeDB>().RadiusInM > 0)
            .ToList();
        var moonsOf = bodies.Where(b => b.GetSOIParentEntity() is { } p && p.HasDataBlob<SystemBodyInfoDB>())
            .GroupBy(b => b.GetSOIParentEntity()!.Id)
            .ToDictionary(g => g.Key, g => g.OrderBy(Sma).ToList());
        var planets = bodies.Where(b => b != hub && b.GetSOIParentEntity() == star).OrderBy(Sma).ToList();

        var rows = new List<DeltaVBodyLeg> { Row(hub, hub, 0, 0, 0, 0, factionId) };
        AddMoons(rows, hub, 0, moonsOf, factionId);
        double muStar = Mu(star);
        foreach (var planet in planets)
        {
            var (depart, arrive) = Hohmann(muStar, Sma(hub), Sma(planet));
            double transfer = OberthBurn(depart, Mu(hub), LowOrbit(hub));
            double capture = OberthBurn(arrive, Mu(planet), LowOrbit(planet));
            rows.Add(Row(planet, hub, 1, transfer, capture, transfer + capture, factionId));
            AddMoons(rows, planet, transfer + capture, moonsOf, factionId);
        }
        return new DeltaVMapView(system.ID, hub.Id, origin.Id, rows, "");
    }

    static void AddMoons(List<DeltaVBodyLeg> rows, Entity planet, double planetFromHub, Dictionary<int, List<Entity>> moonsOf, int factionId)
    {
        if (!moonsOf.TryGetValue(planet.Id, out var moons))
            return;
        int depth = planetFromHub > 0 ? 2 : 1;
        foreach (var moon in moons)
        {
            var (depart, arrive) = Hohmann(Mu(planet), LowOrbit(planet), Math.Max(Sma(moon), LowOrbit(planet)));
            double capture = OberthBurn(arrive, Mu(moon), LowOrbit(moon));
            rows.Add(Row(moon, planet, depth, depart, capture, planetFromHub + depart + capture, factionId) with { IsMoon = true });
        }
    }

    static DeltaVBodyLeg Row(Entity body, Entity from, int depth, double transfer, double capture, double fromHub, int factionId)
    {
        var type = body.GetDataBlob<SystemBodyInfoDB>().BodyType;
        bool landable = Landable(type);
        var (up, down) = landable ? SpaceportFuel.LowOrbitDv_mps(body) : (0, 0);
        return new DeltaVBodyLeg(body.Id, body.GetName(factionId), from.Id, depth)
        {
            TransferDv_mps = transfer,
            CaptureDv_mps = capture,
            LaunchDv_mps = up,
            LandingDv_mps = down,
            FromHubDv_mps = fromHub,
            LowOrbitAltitude_m = LowOrbit(body) - body.GetDataBlob<MassVolumeDB>().RadiusInM,
            Atmosphere = SurfaceLaunch.HasAtmosphere(body),
            Landable = landable,
        };
    }
}
