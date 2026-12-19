using System;
using System.Collections.Generic;
using Pulsar4X.Engine;
using GameEngine.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Movement;

/// <summary>
/// The path ahead of a ship for the map's predicted trajectory: the conic it flies now (or the
/// planned departure conic while it waits for its window) to the next sphere-of-influence
/// crossing, then the conic it will fly in the next sphere, up to <see cref="MaxLegs"/> legs.
/// A running <see cref="SoiTransferAction"/> names the target, so the path goes up out of a
/// moon, across, and down into the target. Without one, a ship whose conic leaves its parent's
/// sphere is followed up into the parent's parent.
/// Each leg is drawn around an anchor body as it is now, moved by an offset: a leg entered by
/// leaving a sphere is drawn around its own parent, and a leg entered by falling into a body's
/// sphere is drawn around where that body will be at the crossing, so the marker sits on both lines.
/// View data only: nothing here changes the ship.
/// </summary>
internal static class PredictedTrajectory
{
    internal const int MaxLegs = 3;

    /// <summary>Samples for the scan that looks for a fall into a body's sphere.</summary>
    const int EntrySamples = 2000;

    /// <summary>Samples per period for the scan of an ellipse out to a radius.</summary>
    const int EllipseSamples = 720;

    /// <summary>Longest span searched or drawn, 30 years.</summary>
    const double MaxSpanSeconds = 86400.0 * 365.25 * 30;

    internal struct Leg
    {
        /// <summary>Conic about <see cref="Parent"/>, parent-relative.</summary>
        public KeplerElements Conic;
        public Entity Parent;
        public DateTime From;
        public DateTime Until;
        /// <summary>Body whose position now the leg is drawn around.</summary>
        public Entity Anchor;
        /// <summary>Added to the anchor's position now before the conic's parent-relative point.</summary>
        public Vector3 AnchorOffset;
    }

    internal struct Crossing
    {
        public DateTime At;
        /// <summary>The leg's parent before the crossing.</summary>
        public Entity FromBody;
        /// <summary>The leg's parent after the crossing.</summary>
        public Entity ToBody;
        /// <summary>True when the ship leaves <see cref="FromBody"/>'s sphere, false when it falls into <see cref="ToBody"/>'s.</summary>
        public bool Exit;
        public Entity Anchor;
        /// <summary>The crossing point: the anchor's position now plus this.</summary>
        public Vector3 AnchorOffset;
    }

    internal sealed class Path
    {
        public readonly List<Leg> Legs = new();
        public readonly List<Crossing> Crossings = new();
        /// <summary>The transfer's target; null for an unscripted escape.</summary>
        public Entity? Target;
    }

    /// <summary>
    /// The predicted path of <paramref name="ship"/> from <paramref name="now"/>. Null when the ship
    /// has no running transfer and its conic stays inside its parent's sphere.
    /// </summary>
    internal static Path? Build(Entity ship, DateTime now)
    {
        if (ship == null || !ship.IsValid)
            return null;

        Entity? target = null;
        DateTime horizon = default;
        KeplerElements conic;
        Entity? parent;
        DateTime from;
        bool scripted = false;

        var transfer = RunningTransfer(ship);
        if (transfer != null
            && transfer.TryGetPredictionPlan(out bool before, out var departure, out var departAt, out var arriveAt)
            && ship.Manager?.Game != null
            && ship.Manager.Game.GlobalManager.TryGetGlobalEntityById(transfer.TargetId, out var resolved))
        {
            target = resolved;
            scripted = true;
            if (before && departure.Epoch != default)
            {
                conic = departure;
                parent = ship.GetSOIParentEntity();
                from = departAt > now ? departAt : now;
            }
            else if (!TryCurrentConic(ship, out conic, out parent))
            {
                return null;
            }
            else
            {
                from = now;
            }
            double trip = (arriveAt - from).TotalSeconds;
            if (!double.IsFinite(trip) || trip < 3600)
                trip = 3600;
            horizon = After(arriveAt > from ? arriveAt : from, Math.Max(86400, trip * 0.5));
        }
        else
        {
            if (!TryCurrentConic(ship, out conic, out parent))
                return null;
            from = now;
        }

        if (parent == null || !IsUsable(conic))
            return null;

        // An unscripted path is only worth drawing when the ship is on its way out of the sphere.
        if (!scripted && !LeavesSphere(conic, parent))
            return null;

        var path = new Path { Target = target };
        var leg = new Leg { Conic = conic, Parent = parent, From = from, Anchor = parent, AnchorOffset = Vector3.Zero };
        for (int i = 0; i < MaxLegs; i++)
        {
            bool last = i == MaxLegs - 1;

            if (target != null && leg.Parent == target)
            {
                leg.Until = ArrivalEnd(leg.Conic, leg.Parent, leg.From);
                path.Legs.Add(leg);
                break;
            }

            var child = target != null ? ChildOnPathTo(target, leg.Parent) : null;
            if (!last && child != null
                && TryEntry(ship, leg, child, horizon, out var entryAt, out var shipPos, out var shipVel))
            {
                leg.Until = entryAt;
                path.Legs.Add(leg);
                var childState = PatchedConic.StateRelativeToAncestor(child, leg.Parent, entryAt);
                path.Crossings.Add(new Crossing
                {
                    At = entryAt,
                    FromBody = leg.Parent,
                    ToBody = child,
                    Exit = false,
                    Anchor = leg.Anchor,
                    AnchorOffset = leg.AnchorOffset + shipPos,
                });
                var nextConic = OrbitalMath.KeplerFromPositionAndVelocity(
                    OrbitMath.SGP(child, ship), shipPos - childState.pos, shipVel - childState.vel, entryAt);
                if (!IsUsable(nextConic))
                    break;
                leg = new Leg
                {
                    Conic = nextConic,
                    Parent = child,
                    From = entryAt,
                    Anchor = leg.Anchor,
                    AnchorOffset = leg.AnchorOffset + childState.pos,
                };
                continue;
            }

            var up = leg.Parent.GetSOIParentEntity();
            if (!last && child == null && up != null
                && TryRadiusCrossing(leg.Conic, leg.Parent.GetSOI_m(), leg.From, out var exitAt))
            {
                leg.Until = exitAt;
                path.Legs.Add(leg);
                var exit = StateOn(leg.Conic, exitAt);
                path.Crossings.Add(new Crossing
                {
                    At = exitAt,
                    FromBody = leg.Parent,
                    ToBody = up,
                    Exit = true,
                    Anchor = leg.Anchor,
                    AnchorOffset = leg.AnchorOffset + exit.pos,
                });
                var parentState = PatchedConic.StateRelativeToAncestor(leg.Parent, up, exitAt);
                var nextConic = OrbitalMath.KeplerFromPositionAndVelocity(
                    OrbitMath.SGP(up, ship), exit.pos + parentState.pos, exit.vel + parentState.vel, exitAt);
                if (!IsUsable(nextConic))
                    break;
                leg = new Leg { Conic = nextConic, Parent = up, From = exitAt, Anchor = up, AnchorOffset = Vector3.Zero };
                continue;
            }

            leg.Until = FreeEnd(leg.Conic, leg.Parent, leg.From, horizon);
            path.Legs.Add(leg);
            break;
        }

        if (path.Legs.Count == 0 || (!scripted && path.Crossings.Count == 0))
            return null;
        return path;
    }

    static SoiTransferAction? RunningTransfer(Entity ship)
    {
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue))
            return null;
        foreach (var action in queue.ActionList)
        {
            if (action is SoiTransferAction transfer && transfer.Status != ActionStatus.Failed)
                return transfer;
        }
        return null;
    }

    /// <summary>
    /// The conic the ship is on, or will be on once the running burn ends, and its parent.
    /// </summary>
    static bool TryCurrentConic(Entity ship, out KeplerElements conic, out Entity? parent)
    {
        conic = default;
        parent = null;
        if (ship.TryGetDataBlob<NewtonSimpleMoveDB>(out var simple) && simple.SOIParent != null
            && !simple.IsComplete && !simple.IsFailed)
        {
            conic = simple.TargetTrajectory;
            parent = simple.SOIParent;
            return true;
        }
        if (ship.TryGetDataBlob<NewtonMoveDB>(out var newton) && newton.SOIParent != null)
        {
            conic = newton.GetElements();
            parent = newton.SOIParent;
            return true;
        }
        if (ship.TryGetDataBlob<OrbitDB>(out var orbit) && orbit.Parent != null && !orbit.IsStationary)
        {
            conic = orbit.GetElements();
            parent = orbit.Parent;
            return true;
        }
        return false;
    }

    static bool IsUsable(KeplerElements ke)
        => ke.StandardGravParameter > 0
           && double.IsFinite(ke.SemiMajorAxis) && ke.SemiMajorAxis != 0
           && double.IsFinite(ke.Eccentricity) && ke.Eccentricity >= 0;

    /// <summary>A hyperbola, or an ellipse whose apoapsis is outside the parent's sphere, and the parent has a parent.</summary>
    internal static bool LeavesSphere(KeplerElements ke, Entity parent)
    {
        if (parent.GetSOIParentEntity() == null)
            return false;
        double soi = parent.GetSOI_m();
        if (!double.IsFinite(soi) || !(soi > 0))
            return false;
        if (ke.Eccentricity >= 1)
            return true;
        return ke.SemiMajorAxis * (1 + ke.Eccentricity) > soi;
    }

    /// <summary>The body directly under <paramref name="parent"/> on <paramref name="target"/>'s chain; null when <paramref name="parent"/> is not above the target.</summary>
    static Entity? ChildOnPathTo(Entity target, Entity parent)
    {
        var node = target;
        for (int guard = 0; node != null && guard < 16; guard++)
        {
            var up = node.GetSOIParentEntity();
            if (up == parent)
                return node;
            node = up;
        }
        return null;
    }

    /// <summary>
    /// First time from <paramref name="from"/> that the conic's radius reaches <paramref name="radius"/>.
    /// False when it never does (a bound ellipse inside it) or the radius is not finite.
    /// </summary>
    internal static bool TryRadiusCrossing(KeplerElements ke, double radius, DateTime from, out DateTime at)
    {
        at = from;
        if (!double.IsFinite(radius) || !(radius > 0) || !IsUsable(ke))
            return false;
        double r0 = Radius(ke, from);
        if (!double.IsFinite(r0))
            return false;
        if (r0 >= radius)
            return true;

        double lo, hi;
        if (ke.Eccentricity < 1)
        {
            if (ke.SemiMajorAxis * (1 + ke.Eccentricity) < radius)
                return false;
            double period = Period(ke);
            if (!double.IsFinite(period) || !(period > 0))
                return false;
            double step = period / EllipseSamples;
            lo = 0;
            hi = -1;
            for (int i = 1; i <= EllipseSamples + 1; i++)
            {
                double t = step * i;
                if (Radius(ke, After(from, t)) >= radius)
                {
                    hi = t;
                    break;
                }
                lo = t;
            }
            if (hi < 0)
                return false;
        }
        else
        {
            // A hyperbola's radius falls to periapsis and then only grows, so the first sample outside brackets the crossing.
            lo = 0;
            hi = 60;
            while (Radius(ke, After(from, hi)) < radius)
            {
                lo = hi;
                hi *= 2;
                if (hi > MaxSpanSeconds)
                    return false;
            }
        }

        for (int i = 0; i < 60; i++)
        {
            double mid = (lo + hi) / 2;
            if (Radius(ke, After(from, mid)) < radius)
                lo = mid;
            else
                hi = mid;
        }
        at = After(from, hi);
        return true;
    }

    /// <summary>
    /// First time in <paramref name="leg"/>.From .. <paramref name="horizon"/> that the ship comes inside
    /// <paramref name="child"/>'s sphere. Ship state at that time is in the leg parent's frame.
    /// </summary>
    static bool TryEntry(Entity ship, Leg leg, Entity child, DateTime horizon,
        out DateTime at, out Vector3 shipPos, out Vector3 shipVel)
    {
        at = default;
        shipPos = default;
        shipVel = default;
        double soi = child.GetSOI_m();
        if (!double.IsFinite(soi) || !(soi > 0))
            return false;

        double span = (horizon - leg.From).TotalSeconds;
        if (!(span > 0) || !double.IsFinite(span))
            span = leg.Conic.Eccentricity < 1 ? Period(leg.Conic) : 86400.0 * 365.25;
        if (!(span > 0) || !double.IsFinite(span))
            return false;
        span = Math.Min(span, MaxSpanSeconds);

        double Gap(double t)
        {
            var when = After(leg.From, t);
            var childPos = PatchedConic.StateRelativeToAncestor(child, leg.Parent, when).pos;
            return (OrbitalMath.GetPosition(leg.Conic, when) - childPos).Length();
        }

        if (Gap(0) < soi)
            return false;
        double step = span / EntrySamples;
        double lo = 0;
        double hi = -1;
        for (int i = 1; i <= EntrySamples; i++)
        {
            double t = step * i;
            double gap = Gap(t);
            if (!double.IsFinite(gap))
                return false;
            if (gap < soi)
            {
                hi = t;
                break;
            }
            lo = t;
        }
        if (hi < 0)
            return false;

        for (int i = 0; i < 60; i++)
        {
            double mid = (lo + hi) / 2;
            if (Gap(mid) >= soi)
                lo = mid;
            else
                hi = mid;
        }
        at = After(leg.From, hi);
        (shipPos, shipVel) = StateOn(leg.Conic, at);
        return true;
    }

    /// <summary>
    /// End of the arrival leg: periapsis when the ship would pass through and out (the capture burn
    /// is there), else one full orbit.
    /// </summary>
    static DateTime ArrivalEnd(KeplerElements ke, Entity parent, DateTime from)
    {
        double soi = parent.GetSOI_m();
        bool escapes = ke.Eccentricity >= 1 || (double.IsFinite(soi) && ke.SemiMajorAxis * (1 + ke.Eccentricity) > soi);
        if (!escapes)
            return After(from, Math.Min(Period(ke), MaxSpanSeconds));
        double rLimit = double.IsFinite(soi) && soi > 0 ? soi : 4 * Radius(ke, from);
        if (!TryRadiusCrossing(ke, rLimit * 1.0001, from, out var outAt) || outAt <= from)
            return FreeEnd(ke, parent, from, default);
        return PeriapsisBetween(ke, from, outAt);
    }

    /// <summary>
    /// End of a leg with no crossing found: the sphere's edge when the conic leaves it, one orbit for
    /// a bound ellipse, else out to four times the starting radius.
    /// </summary>
    static DateTime FreeEnd(KeplerElements ke, Entity parent, DateTime from, DateTime horizon)
    {
        double soi = parent.GetSOI_m();
        if (parent.GetSOIParentEntity() != null && TryRadiusCrossing(ke, soi, from, out var exitAt) && exitAt > from)
            return exitAt;
        if (ke.Eccentricity < 1)
            return After(from, Math.Min(Period(ke), MaxSpanSeconds));
        if (TryRadiusCrossing(ke, 4 * Radius(ke, from), from, out var farAt) && farAt > from)
            return farAt;
        return horizon > from ? horizon : After(from, 86400.0 * 365.25);
    }

    /// <summary>Time of least radius between two times; the radius must fall then rise between them.</summary>
    internal static DateTime PeriapsisBetween(KeplerElements ke, DateTime from, DateTime until)
    {
        double lo = 0;
        double hi = (until - from).TotalSeconds;
        const double golden = 0.6180339887498949;
        for (int i = 0; i < 100 && hi - lo > 0.5; i++)
        {
            double a = hi - golden * (hi - lo);
            double b = lo + golden * (hi - lo);
            if (Radius(ke, After(from, a)) < Radius(ke, After(from, b)))
                hi = b;
            else
                lo = a;
        }
        return After(from, (lo + hi) / 2);
    }

    static double Radius(KeplerElements ke, DateTime t) => OrbitalMath.GetPosition(ke, t).Length();

    static double Period(KeplerElements ke)
    {
        double a = Math.Abs(ke.SemiMajorAxis);
        return 2 * Math.PI * Math.Sqrt(a * a * a / ke.StandardGravParameter);
    }

    /// <summary>Parent-relative position and velocity on the conic, out-of-plane velocity kept.</summary>
    internal static (Vector3 pos, Vector3 vel) StateOn(KeplerElements ke, DateTime t)
    {
        Vector3 pos = OrbitalMath.GetPosition(ke, t);
        double ta = OrbitalMath.TrueAnomalyFromTime(
            ke.StandardGravParameter, ke.SemiMajorAxis, ke.Eccentricity, ke.MeanAnomalyAtEpoch, (t - ke.Epoch).TotalSeconds);
        Vector3 vel = OrbitalMath.ParentLocalVeclocityVector(
            ke.StandardGravParameter, pos, ke.SemiMajorAxis, ke.Eccentricity, ta, ke.AoP, ke.Inclination, ke.LoAN);
        return (pos, vel);
    }

    static DateTime After(DateTime from, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            seconds = 0;
        if (seconds > MaxSpanSeconds)
            seconds = MaxSpanSeconds;
        try
        {
            return from.AddSeconds(seconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTime.MaxValue;
        }
    }
}
