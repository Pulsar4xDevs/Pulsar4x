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
/// star system, with a rough Δv. Body-only and high-TWR queries use circular-orbit Hohmann
/// estimates (<see cref="HohmannWindow"/>). A low-thrust ship (see <see cref="Edelbaum.IsLowThrust"/>)
/// gets an Edelbaum spiral Δv and burn time instead, and sibling-planet rows are
/// <see cref="TransferWindowStatus.AnyTime"/> — a long spiral can usually start any day.
/// For a player or an AI with an idle ship picking a next target, not for flying the transfer.
///
/// Cached per game, star system and origin. Low-thrust tables use a separate cache keyed by
/// a quantized acceleration and exhaust velocity, so a chemical ship and an ion ship do not
/// share a stale time. A window that has passed rolls forward by whole synodic periods on
/// read, so a table is only recomputed after <see cref="MaxAge"/>, when the clock goes
/// backwards (a load), or after <see cref="Invalidate"/>. The per-target maths reads a
/// snapshot taken on the calling thread, so it runs in parallel unless the game enforces a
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
    static readonly ConditionalWeakTable<Game, ConcurrentDictionary<(string SystemId, int OriginId, long AccelBucket, long VeBucket), TransferWindowTable>> _lowThrustCaches = new();

    /// <summary>Thrust and mass used for an Edelbaum table. Default (all zero) is the Hohmann path.</summary>
    readonly struct ShipThrust
    {
        public readonly double MassKg;
        public readonly double ThrustNewtons;
        public readonly double ExhaustVelocity;
        public readonly double FuelBurnRate;
        public readonly bool LowThrust;

        public ShipThrust(double massKg, double thrustNewtons, double exhaustVelocity, double fuelBurnRate)
        {
            MassKg = massKg;
            ThrustNewtons = thrustNewtons;
            ExhaustVelocity = exhaustVelocity;
            FuelBurnRate = fuelBurnRate;
            LowThrust = Edelbaum.IsLowThrust(thrustNewtons, massKg);
        }

        public static bool TryFrom(Entity ship, out ShipThrust spec)
        {
            spec = default;
            if (ship == null
                || !ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)
                || !(thrust.ThrustInNewtons > 0)
                || !ship.TryGetDataBlob<MassVolumeDB>(out var mass)
                || !(mass.MassTotal > 0))
                return false;
            spec = new ShipThrust(mass.MassTotal, thrust.ThrustInNewtons, thrust.ExhaustVelocity, thrust.FuelBurnRate);
            return true;
        }

        /// <summary>Acceleration quantized to 1e-6 m/s², so similar ships share a cache entry.</summary>
        public long AccelBucket => (long)Math.Round(ThrustNewtons / MassKg * 1_000_000);
        /// <summary>Exhaust velocity quantized to 1 m/s; 0 when the force fallback is used.</summary>
        public long VeBucket => ExhaustVelocity > 0 && FuelBurnRate > 0 ? (long)Math.Round(ExhaustVelocity) : 0;

        public double Time(double deltaV)
            => Edelbaum.TransferSeconds(deltaV, MassKg, ThrustNewtons, ExhaustVelocity, FuelBurnRate);
    }

    /// <summary>
    /// Windows from <paramref name="origin"/> (a system body) to every other body in its system,
    /// counted from the system's current date. Cached Hohmann table; cheap after the first call.
    /// </summary>
    public static TransferWindowTable Get(Entity origin) => Get(origin, origin.StarSysDateTime);

    /// <summary>As <see cref="Get(Entity)"/>, counted from <paramref name="now"/>.</summary>
    public static TransferWindowTable Get(Entity origin, DateTime now)
        => GetCached(origin, now, default);

    /// <summary>
    /// As <see cref="Get(Entity, DateTime)"/>, but if <paramref name="ship"/> is low-thrust
    /// the table is an Edelbaum spiral estimate (separate cache). A high-TWR or unreadable
    /// ship returns the same Hohmann table as the body-only query.
    /// </summary>
    public static TransferWindowTable Get(Entity origin, DateTime now, Entity ship)
        => GetCached(origin, now, ShipThrust.TryFrom(ship, out var spec) ? spec : default);

    /// <summary>
    /// As <see cref="Get(Entity, DateTime, Entity)"/> from a plain thrust and mass, so a design
    /// or test can ask without a live ship. High acceleration still returns the Hohmann table.
    /// </summary>
    public static TransferWindowTable Get(Entity origin, DateTime now,
        double thrustNewtons, double massKg, double exhaustVelocity = 0, double fuelBurnRate = 0)
        => GetCached(origin, now, new ShipThrust(massKg, thrustNewtons, exhaustVelocity, fuelBurnRate));

    /// <summary>One target's row from the cached Hohmann table, or null when the target is not a body in the origin's system.</summary>
    public static TransferWindowEstimate? Get(Entity origin, Entity target)
        => Find(Get(origin), target);

    /// <summary>One target's row from the ship-specific table (Edelbaum when the ship is low-thrust).</summary>
    public static TransferWindowEstimate? Get(Entity origin, Entity target, Entity ship)
        => Find(Get(origin, origin.StarSysDateTime, ship), target);

    static TransferWindowEstimate? Find(TransferWindowTable table, Entity target)
    {
        foreach (var row in table.Targets)
        {
            if (row.TargetId == target.Id)
                return row;
        }
        return null;
    }

    /// <summary>Drop cached tables for one system, or for the whole game when <paramref name="systemId"/> is null. Clears both the Hohmann and low-thrust caches.</summary>
    public static void Invalidate(Game game, string? systemId = null)
    {
        Clear(_caches, game, systemId, static (key, id) => key.SystemId == id);
        Clear(_lowThrustCaches, game, systemId, static (key, id) => key.SystemId == id);
    }

    static void Clear<TKey>(ConditionalWeakTable<Game, ConcurrentDictionary<TKey, TransferWindowTable>> tables,
        Game game, string? systemId, Func<TKey, string, bool> inSystem)
    {
        if (!tables.TryGetValue(game, out var cache))
            return;
        if (systemId == null)
        {
            cache.Clear();
            return;
        }
        foreach (var key in cache.Keys)
        {
            if (inSystem(key, systemId))
                cache.TryRemove(key, out _);
        }
    }

    static TransferWindowTable GetCached(Entity origin, DateTime now, ShipThrust ship)
    {
        if (origin.Manager is not StarSystem system)
            return TransferWindowTable.None("", origin.Id, "origin is not in a star system");
        var game = system.Game;
        bool low = ship.LowThrust;
        if (!low)
        {
            var cache = _caches.GetValue(game, _ => new());
            var key = (system.ID, origin.Id);
            if (!cache.TryGetValue(key, out var table)
                || now < table.ComputedAt
                || now - table.ComputedAt >= MaxAge)
            {
                table = Compute(origin, now, parallel: !game.Settings.EnforceSingleThread, ship);
                cache[key] = table;
            }
            return AsOf(table, now);
        }
        else
        {
            var cache = _lowThrustCaches.GetValue(game, _ => new());
            var key = (system.ID, origin.Id, ship.AccelBucket, ship.VeBucket);
            if (!cache.TryGetValue(key, out var table)
                || now < table.ComputedAt
                || now - table.ComputedAt >= MaxAge)
            {
                table = Compute(origin, now, parallel: !game.Settings.EnforceSingleThread, ship);
                cache[key] = table;
            }
            return AsOf(table, now);
        }
    }

    /// <summary>
    /// Uncached Hohmann table. Reads the bodies on this thread, then estimates each target independently,
    /// in parallel when <paramref name="parallel"/> is set.
    /// </summary>
    public static TransferWindowTable Compute(Entity origin, DateTime now, bool parallel)
        => Compute(origin, now, parallel, default);

    /// <summary>
    /// Uncached table from a plain thrust and mass. Low-thrust uses Edelbaum; otherwise Hohmann.
    /// </summary>
    public static TransferWindowTable Compute(Entity origin, DateTime now, bool parallel,
        double thrustNewtons, double massKg, double exhaustVelocity = 0, double fuelBurnRate = 0)
        => Compute(origin, now, parallel, new ShipThrust(massKg, thrustNewtons, exhaustVelocity, fuelBurnRate));

    static TransferWindowTable Compute(Entity origin, DateTime now, bool parallel, ShipThrust ship)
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
            Parallel.For(0, targets.Count, i => rows[i] = Estimate(nodes, from, nodes[targets[i]], now, ship));
        else
            for (int i = 0; i < targets.Count; i++)
                rows[i] = Estimate(nodes, from, nodes[targets[i]], now, ship);

        return new TransferWindowTable(system.ID, origin.Id, now, now, rows, "", ship.LowThrust);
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
    static TransferWindowEstimate Estimate(Dictionary<int, Node> nodes, Node from, Node to, DateTime now, ShipThrust ship)
    {
        bool low = ship.LowThrust;
        TransferWindowEstimate NotApplicable(string why)
            => new(to.Id, "", TransferWindowStatus.NotApplicable, null, null, null, null, null, why, low);

        if (!to.Bound)
            return NotApplicable("not on a closed orbit");

        string rough = Math.Max(from.Eccentricity, to.Eccentricity) > 0.3 ? "eccentric orbit, rough estimate" : "";

        // Moon of the origin: leave the low parking orbit for the moon's orbit and capture there.
        if (to.ParentId == from.Id)
        {
            if (!(from.OwnMu > 0) || !(from.ParkRadius > 0) || to.Sma <= from.ParkRadius)
                return NotApplicable("orbits inside the origin's parking orbit");
            double dv, coast;
            if (low)
            {
                dv = Edelbaum.DeltaV(from.OwnMu, from.ParkRadius, to.Sma, 0, 0, to.OwnMu, to.ParkRadius);
                coast = ship.Time(dv);
            }
            else
            {
                dv = HohmannWindow.DeltaV(from.OwnMu, from.ParkRadius, to.Sma, arriveMu: to.OwnMu, arriveParkRadius: to.ParkRadius);
                coast = HohmannWindow.TransferSeconds(from.OwnMu, from.ParkRadius, to.Sma);
            }
            return AnyTime(to, now, dv, coast, Join(low ? "low-thrust spiral; orbits the origin" : "orbits the origin", rough), low);
        }

        // The origin's parent: leave the origin's orbit and drop to a low orbit around the parent.
        if (from.ParentId == to.Id)
        {
            if (to.IsStar)
                return NotApplicable("the origin's star");
            if (!(to.OwnMu > 0) || !(to.ParkRadius > 0) || from.Sma <= to.ParkRadius)
                return NotApplicable("no parking orbit below the origin");
            double dv, coast;
            if (low)
            {
                dv = Edelbaum.DeltaV(to.OwnMu, from.Sma, to.ParkRadius, from.OwnMu, from.ParkRadius, 0, 0);
                coast = ship.Time(dv);
            }
            else
            {
                dv = HohmannWindow.DeltaV(to.OwnMu, from.Sma, to.ParkRadius, departMu: from.OwnMu, departParkRadius: from.ParkRadius);
                coast = HohmannWindow.TransferSeconds(to.OwnMu, from.Sma, to.ParkRadius);
            }
            return AnyTime(to, now, dv, coast, Join(low ? "low-thrust spiral; the origin's parent" : "the origin's parent", rough), low);
        }

        // Otherwise the window is set by the two bodies (or their ancestors) that orbit a common parent.
        if (!TryCommonParent(nodes, from, to, out var fromSide, out var toSide))
            return NotApplicable("more than one level apart");
        if (!fromSide.Bound || !toSide.Bound)
            return NotApplicable("not on a closed orbit");

        double mu = toSide.OrbitMu;
        double r1 = fromSide.Sma;
        double r2 = toSide.Sma;
        double departPark = fromSide == from ? from.ParkRadius : from.Sma;
        double arrivePark = toSide == to ? to.ParkRadius : to.Sma;

        if (low)
        {
            double deltaV = Edelbaum.DeltaV(mu, r1, r2, fromSide.OwnMu, departPark, toSide.OwnMu, arrivePark);
            double transfer = ship.Time(deltaV);
            string via = fromSide == from && toSide == to
                ? "low-thrust spiral"
                : $"low-thrust spiral; window of {fromSide.Name} to {toSide.Name}";
            return AnyTime(to, now, deltaV, transfer, Join(via, rough), low: true);
        }

        if (!HohmannWindow.TryWait(mu, r1, r2, toSide.Angle - fromSide.Angle, out double wait, out double synodic))
            return NotApplicable("co-orbital: the phase angle does not change");

        wait = HohmannWindow.Refine(mu, r1, r2, wait,
            seconds => AngleAt(toSide, now.AddSeconds(seconds)) - AngleAt(fromSide, now.AddSeconds(seconds)));

        // A moon end rides along at its distance from the planet; a planet end uses its low parking orbit.
        double hohmannDv = HohmannWindow.DeltaV(mu, r1, r2, fromSide.OwnMu, departPark, toSide.OwnMu, arrivePark);
        double hohmannTransfer = HohmannWindow.TransferSeconds(mu, r1, r2);

        string hohmannVia = fromSide == from && toSide == to ? "" : $"window of {fromSide.Name} to {toSide.Name}";
        var windowAt = now + TimeSpan.FromSeconds(wait);
        return new TransferWindowEstimate(
            to.Id, "", TransferWindowStatus.Window,
            windowAt - now, windowAt,
            Finite(hohmannDv), TimeSpan.FromSeconds(hohmannTransfer), TimeSpan.FromSeconds(synodic),
            Join(hohmannVia, rough));
    }

    /// <summary>Parent-relative angle in the X-Y plane at <paramref name="at"/>. Pure Kepler maths on the snapshot.</summary>
    static double AngleAt(Node node, DateTime at)
    {
        var position = OrbitalMath.GetRelativePosition(node.Elements, at);
        return Math.Atan2(position.Y, position.X);
    }

    static TransferWindowEstimate AnyTime(Node to, DateTime now, double dv, double coast, string reason, bool low = false)
        => new(to.Id, "", TransferWindowStatus.AnyTime, TimeSpan.Zero, now, Finite(dv), TimeSpan.FromSeconds(coast), null, reason, low);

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
