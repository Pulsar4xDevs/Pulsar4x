using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;

namespace Pulsar4X.GroundCombat;

/// <summary>Some of an army that goes over the ground by itself on the march (<see cref="GroundTransports.MoversOf"/>).</summary>
/// <param name="KmPerDay">Its pace over open and level ground.</param>
/// <param name="Pressure">On the ground, against what is usual for what it goes on (<see cref="GroundGoing.PressureOf"/>).</param>
public readonly record struct MarchMover(GroundMobility? Mobility, double KmPerDay, double Pressure = 1)
{
    /// <summary>The share of that pace that it has on water; 0 for what cannot go on it.</summary>
    public double OnWater { get; init; }
}

/// <summary>How long an army takes, from where it set out, for so many km of its route.</summary>
public readonly record struct MarchPoint(double Km, double Days);

/// <summary>
/// How an army gets on along one route: how far it is after how long, by the ground and the slopes on the way. Worked out once, when it sets
/// out; between two points it goes at one pace.
/// </summary>
/// <param name="Points">From 0 km on to the end of the route.</param>
/// <param name="SlowedBy">What costs it the most time, as the end of "slowed ...": "by sand", "uphill". Empty when nothing does.</param>
public sealed record MarchProfile(IReadOnlyList<MarchPoint> Points, string SlowedBy)
{
    /// <summary>The ground is looked at this often, or as often as a share of the body's radius says when that is shorter: its hills are smaller on a small one.</summary>
    const double LookEveryKm = 25, LookEveryRadius = 0.01;

    /// <summary>What is left of a pace at the least, so that every march ends.</summary>
    const double LeastShare = 0.05;

    [JsonIgnore] public double Km => Points[^1].Km;
    [JsonIgnore] public double Days => Points[^1].Days;

    /// <summary>Km a day where it goes fastest: more than its pace over open ground when that suits it.</summary>
    internal double Fastest()
    {
        double fastest = 0;
        for (int i = 1; i < Points.Count; i++)
            if (Points[i].Days > Points[i - 1].Days)
                fastest = Math.Max(fastest, (Points[i].Km - Points[i - 1].Km) / (Points[i].Days - Points[i - 1].Days));
        return fastest;
    }

    public double KmAfter(double days) => Read(days, p => p.Days, p => p.Km);
    public double DaysTo(double km) => Read(km, p => p.Km, p => p.Days);

    double Read(double at, Func<MarchPoint, double> from, Func<MarchPoint, double> to)
    {
        if (at <= 0)
            return 0;
        if (at >= from(Points[^1]))
            return to(Points[^1]);
        // The first point beyond it.
        int low = 1, high = Points.Count - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (from(Points[middle]) > at)
                high = middle;
            else
                low = middle + 1;
        }
        MarchPoint a = Points[low - 1], b = Points[low];
        return to(a) + (to(b) - to(a)) * (at - from(a)) / (from(b) - from(a));
    }

    /// <summary>
    /// The profile of a route. On each stretch the army goes at the pace of whoever is slowest there. Null, for one pace all the way, when
    /// the rules have no table of mobility, nobody moves, or the route has no length.
    /// </summary>
    /// <param name="kmPerDay">The army's pace over open and level ground, against which <see cref="SlowedBy"/> is judged.</param>
    internal static MarchProfile? Of(IReadOnlyList<RoutePoint> route, double radiusM, IReadOnlyCollection<MarchMover> movers, double kmPerDay,
        Func<RoutePoint, SurfaceSample> ground, GroundClashRulesBlueprint rules)
    {
        if (rules.Mobility.Count == 0 || movers.Count == 0 || !(LandRoutes.LengthKm(route, radiusM) > 0))
            return null;
        // Over the sea bed one goes on the ice, or over a bridge.
        double Height(RoutePoint p)
        {
            var sample = ground(p);
            return sample.HeightM + sample.WaterDepthM;
        }
        var points = new List<MarchPoint> { new(0, 0) };
        var lost = new Dictionary<string, double>();
        void Lose(string to, double days) => lost[to] = lost.GetValueOrDefault(to) + Math.Max(0, days);
        for (int leg = 1; leg < route.Count; leg++)
        {
            RoutePoint from = route[leg - 1], to = route[leg];
            double legKm = LandRoutes.DistanceKm(from, to, radiusM), startKm = points[^1].Km;
            if (legKm <= 0)
                continue;
            int steps = Math.Max(1, (int)Math.Ceiling(legKm / Math.Min(LookEveryKm, LookEveryRadius * radiusM / 1000)));
            double km = legKm / steps, height = Height(from);
            for (int i = 1; i <= steps; i++)
            {
                double ahead = Height(LandRoutes.Between(from, to, (double)i / steps)), climb = (ahead - height) / (km * 1000);
                height = ahead;
                var kind = ground(LandRoutes.Between(from, to, (i - 0.5) / steps)).Kind;
                // The route goes over water only where it is narrow enough for a ford or a bridge, or at a colony on the shore.
                bool wet = kind == SurfaceKind.Ocean && movers.All(m => m.OnWater > 0);
                if (rules.GroundSpeed.GetValueOrDefault(kind, 1) <= 0)
                    kind = SurfaceKind.Lowland;
                // Where its way ends ashore, a vessel is on a river there.
                double Pace(MarchMover m, double up) => m.KmPerDay * (wet || m.Mobility == GroundMobility.Boat ? m.OnWater : Math.Max(LeastShare, GroundGoing.Share(m.Mobility, kind, 0, up, rules, m.Pressure)));
                var slowest = movers.MinBy(m => Pace(m, climb));
                double level = km / Pace(slowest, 0), days = km / Pace(slowest, climb);
                Lose(wet ? "by water" : kind == SurfaceKind.SeaIce ? "by sea ice" : "by " + kind.ToString().ToLowerInvariant(), level - km / kmPerDay);
                Lose("uphill", days - level);
                points.Add(new(i == steps ? startKm + legKm : startKm + km * i, points[^1].Days + days));
            }
        }
        var most = lost.MaxBy(l => l.Value);
        return new MarchProfile(points, most.Value > 0 ? most.Key : "");
    }
}
