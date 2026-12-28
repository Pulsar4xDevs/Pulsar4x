using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Orbital;

namespace Pulsar4X.GroundCombat;

/// <summary>A place on a body's turning surface, as a colony's site is given (<see cref="ColonySites"/>).</summary>
public readonly record struct RoutePoint(double LatitudeDeg, double LongitudeDeg);

/// <summary>What an army can go over on a body's surface (<see cref="GroundTransports.GoesOver"/>).</summary>
public enum RouteOver
{
    Land,
    /// <summary>Vessels: over the sea, and up the rivers to a place near it.</summary>
    Water,
    /// <summary>Hovercraft and vehicles that swim.</summary>
    LandAndWater,
}

/// <summary>
/// Ways over land on a body's surface, as points joined by great circles: straight there when nothing is in the way, else round the seas and
/// lava that nobody can cross (<see cref="GroundClashRulesBlueprint.GroundSpeed"/> 0). Armies that float go over the sea in the same way.
/// The same surface and ends give the same route.
/// </summary>
public static class LandRoutes
{
    static RoutePoint PointOf(Vector3 up) => new(Math.Asin(Math.Clamp(up.Z / up.Length(), -1, 1)) * 180 / Math.PI, Math.Atan2(up.Y, up.X) * 180 / Math.PI);
    static Vector3 Up(RoutePoint p) => ColonySites.Up(p.LatitudeDeg, p.LongitudeDeg);
    static double Angle(Vector3 a, Vector3 b) => Math.Atan2(Vector3.Cross(a, b).Length(), Vector3.Dot(a, b));

    public static double DistanceKm(RoutePoint a, RoutePoint b, double radiusM) => Angle(Up(a), Up(b)) * radiusM / 1000;

    /// <summary>The point a share of the way along the great circle.</summary>
    public static RoutePoint Between(RoutePoint a, RoutePoint b, double share)
    {
        Vector3 from = Up(a), to = Up(b);
        double angle = Angle(from, to);
        return angle < 1e-12 ? a : PointOf(from * (Math.Sin((1 - share) * angle) / Math.Sin(angle)) + to * (Math.Sin(share * angle) / Math.Sin(angle)));
    }

    /// <summary>Which way one point lies from another: 0 is east, 90 north.</summary>
    public static double DirectionDeg(RoutePoint from, RoutePoint to)
    {
        double lat = from.LatitudeDeg * Math.PI / 180, lon = from.LongitudeDeg * Math.PI / 180;
        var there = Up(to);
        double east = -Math.Sin(lon) * there.X + Math.Cos(lon) * there.Y;
        double north = -Math.Sin(lat) * Math.Cos(lon) * there.X - Math.Sin(lat) * Math.Sin(lon) * there.Y + Math.Cos(lat) * there.Z;
        return Math.Atan2(north, east) * 180 / Math.PI;
    }

    public static double LengthKm(IReadOnlyList<RoutePoint> route, double radiusM) => route.Zip(route.Skip(1), (a, b) => DistanceKm(a, b, radiusM)).Sum();

    /// <summary>Where one is after so many km of a route: at its end when it is shorter.</summary>
    public static RoutePoint At(IReadOnlyList<RoutePoint> route, double km, double radiusM)
    {
        for (int i = 1; i < route.Count; i++)
        {
            double leg = DistanceKm(route[i - 1], route[i], radiusM);
            if (km < leg)
                return Between(route[i - 1], route[i], Math.Max(0, km / leg));
            km -= leg;
        }
        return route[^1];
    }

    /// <summary>What is left of a route after so many km: from <see cref="At"/> on, and only its end when it is shorter.</summary>
    public static List<RoutePoint> Rest(IReadOnlyList<RoutePoint> route, double km, double radiusM)
    {
        var rest = new List<RoutePoint> { At(route, km, radiusM) };
        for (int i = 1; i < route.Count; i++)
        {
            double leg = DistanceKm(route[i - 1], route[i], radiusM);
            if (km < leg)
            {
                rest.AddRange(route.Skip(i));
                break;
            }
            km -= leg;
        }
        return rest;
    }

    /// <summary>The route between two places, both of them on it, or null when no land joins them, or no water for an army that needs that.</summary>
    public static List<RoutePoint>? Find(BodySurface surface, RoutePoint from, RoutePoint to, GroundCombatRulesBlueprint rules, RouteOver over = RouteOver.Land)
        => new RouteGrid(surface, rules).Find(from, to, over);
}

/// <summary>
/// The grid on which ways are looked for (<see cref="GroundBattleRulesBlueprint.RouteGridDeg"/>). It keeps what it has seen of the surface, for
/// several looks at the same one.
/// </summary>
internal sealed class RouteGrid
{
    /// <summary>A straight stretch is looked at this often. Narrower water has a ford or a bridge.</summary>
    const double LookEveryKm = 25;

    readonly BodySurface _surface;
    readonly GroundCombatRulesBlueprint _rules;
    readonly double _grid;
    readonly int _rows, _columns;
    readonly SurfaceKind?[] _kinds;
    public double RadiusM { get; }

    public RouteGrid(BodySurface surface, GroundCombatRulesBlueprint rules)
    {
        (_surface, _rules, _grid, RadiusM) = (surface, rules, rules.Battle!.RouteGridDeg, surface.Params.RadiusM);
        (_rows, _columns) = ((int)Math.Round(180 / _grid), (int)Math.Round(360 / _grid));
        _kinds = new SurfaceKind?[_rows * _columns];
    }

    public double Km(RoutePoint a, RoutePoint b) => LandRoutes.DistanceKm(a, b, RadiusM);
    public IEnumerable<int> Nodes => Enumerable.Range(0, _kinds.Length);
    public RoutePoint Node(int n) => new(-90 + (n / _columns + 0.5) * _grid, -180 + (n % _columns + 0.5) * _grid);

    SurfaceKind KindAt(RoutePoint p) => _surface.Sample(p.LatitudeDeg, p.LongitudeDeg).Kind;
    bool Open(SurfaceKind kind, RouteOver over) => kind == SurfaceKind.Ocean ? over != RouteOver.Land : over != RouteOver.Water && _rules.Clash!.GroundSpeed.GetValueOrDefault(kind, 1) > 0;
    public bool Open(int n, RouteOver over) => Open(_kinds[n] ??= KindAt(Node(n)), over);
    public bool OpenBetween(int a, int b, RouteOver over) => Open(KindAt(LandRoutes.Between(Node(a), Node(b), 0.5)), over);
    public bool IsSea(RoutePoint p) => KindAt(p) == SurfaceKind.Ocean;
    public bool IsLand(RoutePoint p) => Open(KindAt(p), RouteOver.Land);

    // The ends themselves are where they are: a colony may stand on the shore.
    IEnumerable<bool> Looks(RoutePoint a, RoutePoint b, RouteOver over)
    {
        int steps = (int)Math.Ceiling(Km(a, b) / LookEveryKm);
        return Enumerable.Range(1, Math.Max(0, steps - 1)).Select(i => Open(KindAt(LandRoutes.Between(a, b, (double)i / steps)), over));
    }
    bool Straight(RoutePoint a, RoutePoint b, RouteOver over) => Looks(a, b, over).All(open => open);

    /// <summary>The nodes round one, up to so many away.</summary>
    public IEnumerable<int> Round(int n, int reach)
        => from down in Enumerable.Range(-reach, 2 * reach + 1)
           from along in Enumerable.Range(-reach, 2 * reach + 1)
           let row = n / _columns + down
           where (down != 0 || along != 0) && row >= 0 && row < _rows
           select row * _columns + (n % _columns + along + _columns) % _columns;

    /// <summary>The nodes round a place, the one whose cell it is in among them.</summary>
    public IEnumerable<int> Near(RoutePoint p, int reach)
    {
        int own = Math.Clamp((int)((p.LatitudeDeg + 90) / _grid), 0, _rows - 1) * _columns + ((int)Math.Floor((p.LongitudeDeg + 180) / _grid) % _columns + _columns) % _columns;
        return Round(own, reach).Append(own);
    }

    /// <summary>The nearest node from which a place is reached. On land none counts that has open sea in between: that is another shore.</summary>
    public int? Nearest(RoutePoint p, RouteOver over)
        => Near(p, 3).Where(n => Open(n, over)).OrderBy(n => (Km(p, Node(n)), n)).Where(n => over != RouteOver.Land || !HasOpenSea(p, Node(n))).Select(n => (int?)n).FirstOrDefault();

    /// <summary>Two looks in a row at a straight stretch find water.</summary>
    bool HasOpenSea(RoutePoint a, RoutePoint b)
    {
        var wet = Looks(a, b, RouteOver.Water).ToList();
        return wet.Zip(wet.Skip(1), (one, next) => one && next).Any(both => both);
    }

    public List<RoutePoint>? Find(RoutePoint from, RoutePoint to, RouteOver over)
    {
        if (Straight(from, to, over))
            return new List<RoutePoint> { from, to };
        if (Nearest(from, over) is not { } start || Nearest(to, over) is not { } goal)
            return null;

        var cost = new Dictionary<int, double> { [start] = 0 };
        var cameFrom = new Dictionary<int, int>();
        var done = new HashSet<int>();
        var open = new PriorityQueue<int, (double, int)>();
        open.Enqueue(start, (0, start));
        while (open.TryDequeue(out int here, out _) && here != goal)
        {
            if (!done.Add(here))
                continue;
            foreach (int next in Round(here, 1))
            {
                if (done.Contains(next) || !Open(next, over) || !OpenBetween(here, next, over))
                    continue;
                double there = cost[here] + Km(Node(here), Node(next));
                if (cost.TryGetValue(next, out double known) && known <= there)
                    continue;
                cost[next] = there;
                cameFrom[next] = here;
                open.Enqueue(next, (there + Km(Node(next), Node(goal)), next));
            }
        }
        if (!cost.ContainsKey(goal))
            return null;

        var steps = new List<RoutePoint> { to };
        for (int n = goal; ; n = cameFrom[n])
        {
            steps.Add(Node(n));
            if (n == start)
                break;
        }
        steps.Add(from);
        steps.Reverse();
        return Pulled(steps, over);
    }

    /// <summary>A way pulled straight: from each point on to the furthest one that nothing hides.</summary>
    public List<RoutePoint> Pulled(IReadOnlyList<RoutePoint> steps, RouteOver over)
    {
        var route = new List<RoutePoint> { steps[0] };
        for (int i = 0; i < steps.Count - 1;)
        {
            int furthest = i + 1;
            for (int j = steps.Count - 1; j > i + 1; j--)
                if (Straight(steps[i], steps[j], over))
                {
                    furthest = j;
                    break;
                }
            route.Add(steps[i = furthest]);
        }
        return route;
    }
}
