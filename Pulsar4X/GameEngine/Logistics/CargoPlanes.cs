using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Logistics;

/// <summary>
/// Cargo planes 1222: a move of goods between two colonies on one body (<see cref="SameBody.Move"/>) is noted on the sending colony,
/// so the map can show cargo planes flying it (<see cref="CargoPlaneSchedule"/>). Visual only: the goods have already arrived.
/// </summary>
public static class CargoPlanes
{
    /// <summary>
    /// Notes <paramref name="kg"/> of goods sent from <paramref name="from"/> to <paramref name="to"/> at <paramref name="at"/>. Flights
    /// whose planes are all home are dropped.
    /// </summary>
    public static void Record(Entity from, Entity to, double kg, DateTime at)
    {
        if (!(kg > 0) || !from.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity is not { IsValid: true } body)
            return;
        if (!from.TryGetDataBlob<CargoPlaneFlightsDB>(out var db))
        {
            db = new CargoPlaneFlightsDB();
            from.SetDataBlob(db);
        }
        db.Flights.RemoveAll(f => CargoPlaneSchedule.EndOf(f.StartedAt, f.LegS, f.Planes, f.RoundTrips) <= at);
        double leg = CargoPlaneSchedule.LegSeconds(GroundDistanceM(from, to));
        db.Flights.Add(new CargoPlaneFlightsDB.Flight(to.Id, at, leg, CargoPlaneSchedule.Planes(kg), CargoPlaneSchedule.RoundTrips(kg), kg));
        while (db.Flights.Count > CargoPlaneFlightsDB.Kept)
            db.Flights.RemoveAt(0);
    }

    /// <summary>
    /// The great-circle distance between two colonies on one body, metres: between their sites when both have one, else between
    /// their positions on the body; 0 when neither works.
    /// </summary>
    public static double GroundDistanceM(Entity a, Entity b)
    {
        if (!a.TryGetDataBlob<ColonyInfoDB>(out var ai) || !b.TryGetDataBlob<ColonyInfoDB>(out var bi)
            || ai.PlanetEntity is not { IsValid: true } body || !body.TryGetDataBlob<MassVolumeDB>(out var mv))
            return 0;
        Vector3 ua, ub;
        if (ai.SiteLatitudeDeg is { } aLat && ai.SiteLongitudeDeg is { } aLon && bi.SiteLatitudeDeg is { } bLat && bi.SiteLongitudeDeg is { } bLon)
        {
            ua = ColonySites.Up(aLat, aLon);
            ub = ColonySites.Up(bLat, bLon);
        }
        else if (a.TryGetDataBlob<PositionDB>(out var pa) && b.TryGetDataBlob<PositionDB>(out var pb)
                 && pa.RelativePosition.Length() > 0 && pb.RelativePosition.Length() > 0)
        {
            ua = pa.RelativePosition * (1.0 / pa.RelativePosition.Length());
            ub = pb.RelativePosition * (1.0 / pb.RelativePosition.Length());
        }
        else
            return 0;
        double cos = Math.Clamp(Vector3.Dot(ua, ub), -1, 1);
        return Math.Acos(cos) * mv.RadiusInM;
    }

    /// <summary>This colony's flights with planes still up (or yet to leave) at its date, or null when none.</summary>
    internal static CargoPlaneFlightsView? ViewOf(Entity colony)
    {
        if (!colony.TryGetDataBlob<CargoPlaneFlightsDB>(out var db) || db.Flights.Count == 0
            || !colony.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity is not { IsValid: true } body)
            return null;
        var now = colony.StarSysDateTime;
        double radius = body.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.RadiusInM : 0;
        List<CargoPlaneFlightView>? flights = null;
        foreach (var f in db.Flights)
        {
            if (CargoPlaneSchedule.EndOf(f.StartedAt, f.LegS, f.Planes, f.RoundTrips) <= now)
                continue;
            (flights ??= new()).Add(new CargoPlaneFlightView(colony.Id, f.ToColonyId, body.Id, radius, f.StartedAt, f.LegS, f.Planes, f.RoundTrips, f.Kg));
        }
        return flights == null ? null : new CargoPlaneFlightsView(flights);
    }
}

/// <summary>Cargo planes 1222: goods this colony sent to colonies on its body, for the map's cargo planes (<see cref="CargoPlanes"/>).</summary>
public class CargoPlaneFlightsDB : BaseDataBlob
{
    /// <summary>One move: to <paramref name="ToColonyId"/>, the planes off from <paramref name="StartedAt"/> (<see cref="CargoPlaneSchedule"/>).</summary>
    public sealed record Flight(int ToColonyId, DateTime StartedAt, double LegS, int Planes, int RoundTrips, double Kg);

    /// <summary>Flights kept.</summary>
    public const int Kept = 8;

    [JsonProperty]
    public List<Flight> Flights { get; private set; } = new();

    public override object Clone()
    {
        var clone = new CargoPlaneFlightsDB();
        clone.Flights.AddRange(Flights);
        return clone;
    }
}
