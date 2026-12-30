using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.GroundCombat;

/// <summary>A way over the sea for an army and the flotilla that takes it. A list of one point is a place where nobody has to go anywhere.</summary>
/// <param name="Approach">The army's march to the shore where it goes aboard; empty when it is aboard already.</param>
/// <param name="Fetch">The flotilla's way there; empty when the army is aboard already.</param>
/// <param name="Sea">From there to the shore where the army lands; empty when they only meet.</param>
/// <param name="Ashore">From that shore to where the army is going; empty when they only meet.</param>
internal sealed record SeaWay(List<RoutePoint> Approach, List<RoutePoint> Fetch, List<RoutePoint> Sea, List<RoutePoint> Ashore);

/// <summary>
/// Ways that go over land, then over the sea, then over land again: those that get the army there soonest, with the time that the flotilla takes
/// to come for it. The same surface, places and paces give the same way.
/// </summary>
internal static class SeaRoutes
{
    /// <summary>The way to a shore is looked at this often, for the last dry spot on it.</summary>
    const double ShoreLookKm = 2;

    /// <param name="army">Where the army stands; null when it is aboard.</param>
    /// <param name="over">What the flotilla goes over on its way to the army. With the army aboard it keeps to the water.</param>
    /// <param name="to">Null when the two only have to meet, at the shore where both are soonest.</param>
    public static SeaWay? Find(RouteGrid grid, RoutePoint? army, RoutePoint flotilla, RouteOver over, RoutePoint? to, double landKmPerDay, double seaKmPerDay)
    {
        // How soon each can be where, in days: the army on its side of the sea, the flotilla, and backwards from the goal.
        var byLand = army is { } stands ? Spread(grid, FromPlace(grid, stands, RouteOver.Land, landKmPerDay), RouteOver.Land, landKmPerDay) : new();
        var fetch = Spread(grid, FromPlace(grid, flotilla, over, seaKmPerDay), over, seaKmPerDay);
        var fromGoal = to is { } goal ? Spread(grid, FromPlace(grid, goal, RouteOver.Land, landKmPerDay), RouteOver.Land, landKmPerDay) : new();

        // The crossing between a place on land and a node at sea beside it: half of it on foot, half afloat.
        double Shore(RoutePoint dry, int sea) => grid.Km(dry, grid.Node(sea)) / 2;
        var aboard = new Dictionary<int, (double Days, int Shore)>();
        const int itself = -1;
        void Board(int sea, RoutePoint dry, double days, int node)
        {
            if (!grid.Open(sea, RouteOver.Water) || !fetch.TryGetValue(sea, out var there))
                return;
            days = Math.Max(days + Shore(dry, sea) / landKmPerDay, there.Days) + Shore(dry, sea) / seaKmPerDay;
            if (!aboard.TryGetValue(sea, out var known) || days < known.Days)
                aboard[sea] = (days, node);
        }
        if (army is { } from)
        {
            foreach (int sea in grid.Near(from, 1))
                Board(sea, from, 0, itself);
            foreach (var (land, (days, _)) in byLand.OrderBy(l => l.Key))
                foreach (int sea in grid.Round(land, 1))
                    Board(sea, grid.Node(land), days, land);
        }
        else
            foreach (var (sea, days) in FromPlace(grid, flotilla, RouteOver.Water, seaKmPerDay))
                aboard[sea] = (days, itself);
        if (aboard.Count == 0)
            return null;

        List<RoutePoint> March(int shoreNode, RoutePoint shore) => Points(grid, Path(grid, byLand, shoreNode).Prepend(army!.Value).Append(shore), RouteOver.Land);
        List<RoutePoint> Fetching(int sea, RoutePoint shore) => Points(grid, Path(grid, fetch, sea).Prepend(flotilla).Append(shore), over);
        RoutePoint ShoreAt(int sea) => ShoreOf(grid, aboard[sea].Shore == itself ? army!.Value : grid.Node(aboard[sea].Shore), grid.Node(sea));
        if (to is not { } place)
        {
            int meet = aboard.MinBy(b => (b.Value.Days, b.Key)).Key;
            var shore = ShoreAt(meet);
            return new SeaWay(March(aboard[meet].Shore, shore), Fetching(meet, shore), new(), new());
        }

        var sail = Spread(grid, aboard.Select(b => (b.Key, b.Value.Days)), RouteOver.Water, seaKmPerDay);
        (double Days, int Sea, int Land)? best = null;
        void Land(int sea, RoutePoint dry, double days, int node)
        {
            days += sail[sea].Days + Shore(dry, sea) / seaKmPerDay + Shore(dry, sea) / landKmPerDay;
            if (best is not { } b || days < b.Days)
                best = (days, sea, node);
        }
        if (grid.IsLand(place))
            foreach (int sea in grid.Near(place, 1).Where(sail.ContainsKey))
                Land(sea, place, 0, itself);
        foreach (var (land, (days, _)) in fromGoal.OrderBy(l => l.Key))
            foreach (int sea in grid.Round(land, 1).Where(sail.ContainsKey))
                Land(sea, grid.Node(land), days, land);
        if (best is not { } end)
            return null;

        var nodes = PathNodes(sail, end.Sea);
        var landing = ShoreOf(grid, end.Land == itself ? place : grid.Node(end.Land), grid.Node(end.Sea));
        var home = Path(grid, fromGoal, end.Land).Reverse();
        var ashore = Points(grid, home.Prepend(landing).Append(place), RouteOver.Land);
        var crossing = nodes.Select(grid.Node);
        if (army == null)
            return new SeaWay(new(), new(), Points(grid, crossing.Prepend(flotilla).Append(landing), RouteOver.Water), ashore);
        var boards = ShoreAt(nodes[0]);
        return new SeaWay(March(aboard[nodes[0]].Shore, boards), Fetching(nodes[0], boards), Points(grid, crossing.Prepend(boards).Append(landing), RouteOver.Water), ashore);
    }

    /// <summary>The shore of the largest sea that is nearest to a place over land; null when no land leads to it.</summary>
    public static RoutePoint? NearestShore(RouteGrid grid, RoutePoint place)
    {
        var sea = new Dictionary<int, (double, int)>();
        var seen = new HashSet<int>();
        foreach (int node in grid.Nodes.Where(n => grid.Open(n, RouteOver.Water)))
            if (!seen.Contains(node) && Spread(grid, new[] { (node, 0.0) }, RouteOver.Water, 1) is var one)
            {
                seen.UnionWith(one.Keys);
                if (one.Count > sea.Count)
                    sea = one;
            }
        var shores = from land in Spread(grid, FromPlace(grid, place, RouteOver.Land, 1), RouteOver.Land, 1)
                     from wet in grid.Round(land.Key, 1).Where(sea.ContainsKey)
                     select (Km: land.Value.Days + grid.Km(grid.Node(land.Key), grid.Node(wet)), Land: land.Key, Sea: wet);
        return shores.OrderBy(s => s).Select(s => (RoutePoint?)ShoreOf(grid, grid.Node(s.Land), grid.Node(s.Sea))).FirstOrDefault();
    }

    static IEnumerable<(int Node, double Days)> FromPlace(RouteGrid grid, RoutePoint place, RouteOver over, double kmPerDay)
        => grid.Nearest(place, over) is { } node ? new[] { (node, grid.Km(place, grid.Node(node)) / kmPerDay) } : Array.Empty<(int, double)>();

    /// <summary>How soon every node is reached from some of them that are reached at a time, and from which one next to it; -1 for those themselves.</summary>
    static Dictionary<int, (double Days, int From)> Spread(RouteGrid grid, IEnumerable<(int Node, double Days)> from, RouteOver over, double kmPerDay)
    {
        var reached = new Dictionary<int, (double Days, int From)>();
        var done = new HashSet<int>();
        var open = new PriorityQueue<int, (double, int)>();
        foreach (var (node, days) in from)
        {
            reached[node] = (days, -1);
            open.Enqueue(node, (days, node));
        }
        while (open.TryDequeue(out int here, out _))
        {
            if (!done.Add(here))
                continue;
            foreach (int next in grid.Round(here, 1))
            {
                if (done.Contains(next) || !grid.Open(next, over))
                    continue;
                double days = reached[here].Days + grid.Km(grid.Node(here), grid.Node(next)) / kmPerDay;
                if (reached.TryGetValue(next, out var known) && known.Days <= days || !grid.OpenBetween(here, next, over))
                    continue;
                reached[next] = (days, here);
                open.Enqueue(next, (days, next));
            }
        }
        return reached;
    }

    /// <summary>The nodes by which one was reached, from the first to itself. None for -1.</summary>
    static List<int> PathNodes(Dictionary<int, (double Days, int From)> spread, int node)
    {
        var nodes = new List<int>();
        for (; node >= 0; node = spread[node].From)
            nodes.Add(node);
        nodes.Reverse();
        return nodes;
    }

    static IEnumerable<RoutePoint> Path(RouteGrid grid, Dictionary<int, (double, int)> spread, int node) => PathNodes(spread, node).Select(grid.Node);

    /// <summary>A way through some places pulled straight, or the one place that all of them are.</summary>
    static List<RoutePoint> Points(RouteGrid grid, IEnumerable<RoutePoint> steps, RouteOver over)
    {
        var way = new List<RoutePoint>();
        foreach (var p in steps)
            if (way.Count == 0 || way[^1] != p)
                way.Add(p);
        return grid.Pulled(way, over);
    }

    /// <summary>The last dry spot on the way from a place on land to one at sea; the place itself when it is in the water already.</summary>
    static RoutePoint ShoreOf(RouteGrid grid, RoutePoint land, RoutePoint sea)
    {
        int steps = Math.Max(1, (int)Math.Ceiling(grid.Km(land, sea) / ShoreLookKm));
        var shore = land;
        for (int i = 1; i <= steps && LandRoutes.Between(land, sea, (double)i / steps) is var next && !grid.IsSea(next); i++)
            shore = next;
        return shore;
    }
}
