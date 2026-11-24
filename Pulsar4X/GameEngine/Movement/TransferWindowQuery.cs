using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Movement;

/// <summary>
/// Time until the next good transfer window from one origin body to every other body in its
/// star system, with a rough Δv: circular-orbit Hohmann estimates (<see cref="HohmannWindow"/>).
/// For a player or an AI with an idle ship picking a next target, not for flying the transfer.
///
/// Cached per game, star system and origin. A window that has passed rolls forward by whole
/// synodic periods on read, so a table is only recomputed after <see cref="MaxAge"/>, when the
/// clock goes backwards (a load), or after <see cref="Invalidate"/>. The per-target maths reads
/// a snapshot taken on the calling thread, so it runs in parallel unless the game enforces a
/// single thread.
/// </summary>
public static class TransferWindowQuery
{
    /// <summary>
    /// A cached table is recomputed once it is this old. Body orbits do not change; this bounds the
    /// drift of windows rolled forward by a mean synodic period on eccentric orbits.
    /// </summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(180);

    static readonly ConditionalWeakTable<Game, ConcurrentDictionary<(string SystemId, int OriginId), TransferWindowTable>> _caches = new();

    /// <summary>
    /// Windows from <paramref name="origin"/> (a system body) to every other body in its system,
    /// counted from the system's current date. Cached; cheap after the first call.
    /// </summary>
    public static TransferWindowTable Get(Entity origin) => Get(origin, origin.StarSysDateTime);

    /// <summary>As <see cref="Get(Entity)"/>, counted from <paramref name="now"/>.</summary>
    public static TransferWindowTable Get(Entity origin, DateTime now)
    {
        if (origin.Manager is not StarSystem system)
            return TransferWindowTable.None("", origin.Id, "origin is not in a star system");
        var game = system.Game;
        var cache = _caches.GetValue(game, _ => new());
        var key = (system.ID, origin.Id);
        if (!cache.TryGetValue(key, out var table)
            || now < table.ComputedAt
            || now - table.ComputedAt >= MaxAge)
        {
            table = Compute(origin, now, parallel: !game.Settings.EnforceSingleThread);
            cache[key] = table;
        }
        return AsOf(table, now);
    }

    /// <summary>One target's row from the cached table, or null when the target is not a body in the origin's system.</summary>
    public static TransferWindowEstimate? Get(Entity origin, Entity target)
    {
        foreach (var row in Get(origin).Targets)
        {
            if (row.TargetId == target.Id)
                return row;
        }
        return null;
    }

    /// <summary>Drop cached tables for one system, or for the whole game when <paramref name="systemId"/> is null.</summary>
    public static void Invalidate(Game game, string? systemId = null)
    {
        if (!_caches.TryGetValue(game, out var cache))
            return;
        if (systemId == null)
        {
            cache.Clear();
            return;
        }
        foreach (var key in cache.Keys)
        {
            if (key.SystemId == systemId)
                cache.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// Uncached. Reads the bodies on this thread, then estimates each target independently,
    /// in parallel when <paramref name="parallel"/> is set.
    /// </summary>
    public static TransferWindowTable Compute(Entity origin, DateTime now, bool parallel)
    {
        if (origin.Manager is not StarSystem system)
            return TransferWindowTable.None("", origin.Id, "origin is not in a star system");

        var nodes = new Dictionary<int, Node>();
        var targets = new List<int>();
        foreach (var body in system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>())
        {
            AddNode(nodes, body, now);
            if (body.Id != origin.Id)
                targets.Add(body.Id);
        }
        if (!nodes.TryGetValue(origin.Id, out var from))
            return TransferWindowTable.None(system.ID, origin.Id, "origin is not a system body");
        if (!from.Bound)
            return TransferWindowTable.None(system.ID, origin.Id, "origin is not on a closed orbit");

        var rows = new TransferWindowEstimate[targets.Count];
        if (parallel)
            Parallel.For(0, targets.Count, i => rows[i] = Estimate(nodes, from, nodes[targets[i]], now));
        else
            for (int i = 0; i < targets.Count; i++)
                rows[i] = Estimate(nodes, from, nodes[targets[i]], now);

        return new TransferWindowTable(system.ID, origin.Id, now, now, rows, "");
    }

    /// <summary>The cached rows counted from <paramref name="now"/>: passed windows roll forward by whole synodic periods.</summary>
    static TransferWindowTable AsOf(TransferWindowTable table, DateTime now)
    {
        if (now == table.AsOf)
            return table;
        var rows = new TransferWindowEstimate[table.Targets.Count];
        for (int i = 0; i < rows.Length; i++)
        {
            var row = table.Targets[i];
            switch (row.Status)
            {
                case TransferWindowStatus.AnyTime:
                    row = row with { WindowAt = now, TimeToWindow = TimeSpan.Zero };
                    break;
                case TransferWindowStatus.Window when row.WindowAt is { } at && row.SynodicPeriod is { } synodic:
                    if (at < now && synodic > TimeSpan.Zero)
                    {
                        long periods = (long)Math.Ceiling((now - at).Ticks / (double)synodic.Ticks);
                        at += TimeSpan.FromTicks(periods * synodic.Ticks);
                    }
                    row = row with { WindowAt = at, TimeToWindow = at - now };
                    break;
            }
            rows[i] = row;
        }
        return table with { AsOf = now, Targets = rows };
    }

    /// <summary>What the estimate needs from one body, read on the calling thread.</summary>
    sealed class Node
    {
        public int Id;
        public int ParentId = -1;
        public string Name = "";
        /// <summary>The body's own μ, m³/s², for the Oberth term and as the parent of its moons.</summary>
        public double OwnMu;
        /// <summary>μ of the orbit around the parent (parent plus body), m³/s².</summary>
        public double OrbitMu;
        public double Sma;
        public double Eccentricity;
        public double ParkRadius;
        /// <summary>Angle of the parent-relative position at the query date, radians, in the X-Y plane.</summary>
        public double Angle;
        public KeplerElements Elements;
        public bool Bound;
        public bool IsStar;
    }

    static void AddNode(Dictionary<int, Node> nodes, Entity body, DateTime now)
    {
        if (nodes.ContainsKey(body.Id))
            return;
        var node = new Node { Id = body.Id, IsStar = !body.HasDataBlob<SystemBodyInfoDB>() };
        nodes[body.Id] = node;
        if (body.TryGetDataBlob<NameDB>(out var name))
            node.Name = name.DefaultName;
        if (body.TryGetDataBlob<MassVolumeDB>(out var mass))
        {
            node.OwnMu = GeneralMath.StandardGravitationalParameter(mass.MassTotal);
            node.ParkRadius = OrbitMath.LowOrbitRadius(mass.RadiusInM);
        }
        if (!body.TryGetDataBlob<OrbitDB>(out var orbit) || orbit.Parent == null || orbit.IsStationary)
            return;

        node.ParentId = orbit.Parent.Id;
        node.OrbitMu = orbit.GravitationalParameter_m3S2;
        node.Sma = orbit.SemiMajorAxis;
        node.Eccentricity = orbit.Eccentricity;
        node.Bound = orbit.SemiMajorAxis > 0 && orbit.Eccentricity < 1;
        if (node.Bound)
        {
            node.Elements = orbit.GetElements();
            node.Angle = AngleAt(node, now);
        }
        AddNode(nodes, orbit.Parent, now);
    }

    /// <summary>Pure: reads <paramref name="nodes"/> only, so targets can be estimated in parallel.</summary>
    static TransferWindowEstimate Estimate(Dictionary<int, Node> nodes, Node from, Node to, DateTime now)
    {
        TransferWindowEstimate NotApplicable(string why)
            => new(to.Id, "", TransferWindowStatus.NotApplicable, null, null, null, null, null, why);

        if (!to.Bound)
            return NotApplicable("not on a closed orbit");

        string rough = Math.Max(from.Eccentricity, to.Eccentricity) > 0.3 ? "eccentric orbit, rough estimate" : "";

        // Moon of the origin: leave the low parking orbit for the moon's orbit and capture there.
        if (to.ParentId == from.Id)
        {
            if (!(from.OwnMu > 0) || !(from.ParkRadius > 0) || to.Sma <= from.ParkRadius)
                return NotApplicable("orbits inside the origin's parking orbit");
            double dv = HohmannWindow.DeltaV(from.OwnMu, from.ParkRadius, to.Sma, arriveMu: to.OwnMu, arriveParkRadius: to.ParkRadius);
            double coast = HohmannWindow.TransferSeconds(from.OwnMu, from.ParkRadius, to.Sma);
            return AnyTime(to, now, dv, coast, Join("orbits the origin", rough));
        }

        // The origin's parent: leave the origin's orbit and drop to a low orbit around the parent.
        if (from.ParentId == to.Id)
        {
            if (to.IsStar)
                return NotApplicable("the origin's star");
            if (!(to.OwnMu > 0) || !(to.ParkRadius > 0) || from.Sma <= to.ParkRadius)
                return NotApplicable("no parking orbit below the origin");
            double dv = HohmannWindow.DeltaV(to.OwnMu, from.Sma, to.ParkRadius, departMu: from.OwnMu, departParkRadius: from.ParkRadius);
            double coast = HohmannWindow.TransferSeconds(to.OwnMu, from.Sma, to.ParkRadius);
            return AnyTime(to, now, dv, coast, Join("the origin's parent", rough));
        }

        // Otherwise the window is set by the two bodies (or their ancestors) that orbit a common parent.
        if (!TryCommonParent(nodes, from, to, out var fromSide, out var toSide))
            return NotApplicable("more than one level apart");
        if (!fromSide.Bound || !toSide.Bound)
            return NotApplicable("not on a closed orbit");

        double mu = toSide.OrbitMu;
        double r1 = fromSide.Sma;
        double r2 = toSide.Sma;
        if (!HohmannWindow.TryWait(mu, r1, r2, toSide.Angle - fromSide.Angle, out double wait, out double synodic))
            return NotApplicable("co-orbital: the phase angle does not change");

        wait = HohmannWindow.Refine(mu, r1, r2, wait,
            seconds => AngleAt(toSide, now.AddSeconds(seconds)) - AngleAt(fromSide, now.AddSeconds(seconds)));

        // A moon end rides along at its distance from the planet; a planet end uses its low parking orbit.
        double departPark = fromSide == from ? from.ParkRadius : from.Sma;
        double arrivePark = toSide == to ? to.ParkRadius : to.Sma;
        double deltaV = HohmannWindow.DeltaV(mu, r1, r2, fromSide.OwnMu, departPark, toSide.OwnMu, arrivePark);
        double transfer = HohmannWindow.TransferSeconds(mu, r1, r2);

        string via = fromSide == from && toSide == to ? "" : $"window of {fromSide.Name} to {toSide.Name}";
        var windowAt = now + TimeSpan.FromSeconds(wait);
        return new TransferWindowEstimate(
            to.Id, "", TransferWindowStatus.Window,
            windowAt - now, windowAt,
            Finite(deltaV), TimeSpan.FromSeconds(transfer), TimeSpan.FromSeconds(synodic),
            Join(via, rough));
    }

    /// <summary>Parent-relative angle in the X-Y plane at <paramref name="at"/>. Pure Kepler maths on the snapshot.</summary>
    static double AngleAt(Node node, DateTime at)
    {
        var position = OrbitalMath.GetRelativePosition(node.Elements, at);
        return Math.Atan2(position.Y, position.X);
    }

    static TransferWindowEstimate AnyTime(Node to, DateTime now, double dv, double coast, string reason)
        => new(to.Id, "", TransferWindowStatus.AnyTime, TimeSpan.Zero, now, Finite(dv), TimeSpan.FromSeconds(coast), null, reason);

    /// <summary>The ancestors of each body (itself included) that are children of one common parent.</summary>
    static bool TryCommonParent(Dictionary<int, Node> nodes, Node from, Node to, out Node fromSide, out Node toSide)
    {
        fromSide = toSide = from;
        var fromChain = new List<Node>();
        for (var n = from; n != null; n = nodes.GetValueOrDefault(n.ParentId))
            fromChain.Add(n);

        Node? previous = null;
        for (var n = to; n != null; n = nodes.GetValueOrDefault(n.ParentId))
        {
            int at = fromChain.IndexOf(n);
            if (at >= 0)
            {
                // n is the common parent. Each side is the chain member just below it.
                if (at == 0 || previous == null)
                    return false;
                fromSide = fromChain[at - 1];
                toSide = previous;
                return fromSide.Id != toSide.Id;
            }
            previous = n;
        }
        return false;
    }

    static double? Finite(double value) => double.IsFinite(value) ? value : null;

    static string Join(string a, string b)
        => a.Length == 0 ? b : b.Length == 0 ? a : a + "; " + b;
}
