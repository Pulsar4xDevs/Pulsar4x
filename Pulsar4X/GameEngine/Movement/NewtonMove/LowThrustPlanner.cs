using System;
using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Names;

namespace Pulsar4X.Movement
{
    /// <summary>
    /// Plans low-thrust transfers one leg at a time (low-thrust phase 2). The same step drives the
    /// sim (<see cref="LowThrustTransferAction"/> asks for the next leg from the ship's real state)
    /// and the quote (<see cref="Quote"/> dry-runs it on a virtual state), so the preview and the
    /// flight agree by construction.
    ///
    /// The tree walk:
    ///   • target is the parent → spiral to its low orbit (<see cref="LegKind.Descend"/>);
    ///   • target is not under the parent → spiral out to 0.98 of the sphere (<see cref="LegKind.Climb"/>),
    ///     then hand over to the grandparent;
    ///   • otherwise the parent's child toward the target is phased: wait on the parking orbit, then
    ///     spiral to its radius and arrive trailing it — 1.05 spheres behind for a body with an
    ///     exterior sphere (<see cref="LegKind.Approach"/>, then hand over into it), alongside for a
    ///     ship, station or Phobos-sized moon (<see cref="LegKind.Rendezvous"/>).
    /// Every leg is coplanar and circular-to-circular (Edelbaum's assumptions). Hand-overs move the
    /// ship to a circular orbit in the new frame; see the doc for what that costs and skips.
    /// </summary>
    public static class LowThrustPlanner
    {
        public const double ClimbSphereFraction = 0.98;
        public const double OutsideSphereFraction = 1.05;
        public const double MaxEccentricity = 0.1;
        const double MaxWaitSeconds = 20 * 365.25 * 86400;
        /// <summary>A leg longer than this is refused: the drive is too weak (or too short of power) for it.</summary>
        public const double MaxLegSeconds = 100 * 365.25 * 86400;

        /// <summary><paramref name="at"/> plus <paramref name="seconds"/>, saturating instead of overflowing.</summary>
        public static DateTime After(DateTime at, double seconds)
        {
            double room = (DateTime.MaxValue - at).TotalSeconds - 1;
            return !double.IsFinite(seconds) || seconds >= room ? DateTime.MaxValue : at + TimeSpan.FromSeconds(Math.Max(0, seconds));
        }

        public enum LegKind { Done, Fail, Climb, HandoverUp, Approach, Rendezvous, Descend, Phase }

        /// <summary>Flattened, circular ship state the legs are planned on.</summary>
        public record struct ShipState(Entity Parent, double Radius, double Angle, int Sense, double MassKg, DateTime At);

        public record Leg(LegKind Kind, string Reason, Entity? Parent = null, Entity? Child = null,
            double TargetRadius = 0, DateTime Start = default, double StartRadius = 0, double StartAngle = 0,
            int Sense = 1, double Seconds = 0, double DeltaV = 0, double PropellantKg = 0, double EndAngle = 0);

        /// <summary>Thrust and flow the plan assumes: nameplate derated for power, as phase 1 quotes.</summary>
        public static (double thrust, double flow) PlanThrust(Entity ship)
        {
            var spec = MoveCostShip.FromEntity(ship);
            return (spec.EffectiveThrustInNewtons, spec.EffectiveFuelBurnRate);
        }

        public static bool IsLowThrustShip(Entity ship)
        {
            var spec = MoveCostShip.FromEntity(ship);
            return spec.MassTotal_kg > 0 && Edelbaum.IsLowThrust(spec.EffectiveThrustInNewtons, spec.MassTotal_kg);
        }

        /// <summary>The ship's real orbit, flattened to a circle at its current radius and angle.</summary>
        public static bool TryShipState(Entity ship, DateTime at, out ShipState state, out string reason)
        {
            state = default;
            reason = "";
            if (!ship.TryGetDataBlob<OrbitDB>(out var orbit) || orbit.Parent == null)
            {
                reason = "ship is not in a stable orbit";
                return false;
            }
            if (orbit.Eccentricity > MaxEccentricity)
            {
                reason = $"orbit is too eccentric for a low-thrust spiral (e = {orbit.Eccentricity:0.00}); circularise first";
                return false;
            }
            var s = OrbitMath.GetStateVectors(orbit.GetElements(), at);
            var pos = s.position;
            var vel = (Vector3)s.velocity;
            double hz = pos.X * vel.Y - pos.Y * vel.X;
            double r = Math.Sqrt(pos.X * pos.X + pos.Y * pos.Y);
            if (!(r > 0) || !double.IsFinite(r))
            {
                reason = "no usable position";
                return false;
            }
            state = new ShipState(orbit.Parent, r, Math.Atan2(pos.Y, pos.X), hz >= 0 ? 1 : -1,
                (ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB) ? massVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).MassTotal, at);
            return true;
        }

        /// <summary>Next leg from <paramref name="s"/> toward <paramref name="target"/>.</summary>
        public static Leg Next(Entity ship, Entity target, ShipState s, double thrust, double flow)
        {
            var P = s.Parent;
            if (!(thrust > 0))
                return new Leg(LegKind.Fail, "no usable thrust (check the power supply)");
            double mu = LowThrustSpiralProcessor.Mu(P, ship);

            if (P == target)
            {
                double low = OrbitMath.LowOrbitRadius(target);
                if (Math.Abs(s.Radius - low) <= Math.Max(low * 0.001, 1000))
                    return new Leg(LegKind.Done, $"in low orbit at {Name(target, ship)}");
                return Spiral(LegKind.Descend, ship, s, mu, low, 0, thrust, flow, $"spiral to low orbit at {Name(target, ship)}");
            }

            var child = ChildToward(P, target);
            if (child == null)
            {
                if (!P.HasDataBlob<OrbitDB>() || (P.TryGetDataBlob<OrbitDB>(out var orbitDB) ? orbitDB : throw new KeyNotFoundException(nameof(OrbitDB))).Parent == null)
                    return new Leg(LegKind.Fail, $"cannot find a path to {Name(target, ship)}");
                double sphere = P.GetSOI_m();
                if (!double.IsFinite(sphere))
                    return new Leg(LegKind.Fail, $"cannot find a path to {Name(target, ship)}");
                double edge = sphere * ClimbSphereFraction;
                if (s.Radius >= edge * 0.999)
                    return new Leg(LegKind.HandoverUp, $"leave {Name(P, ship)}'s sphere", P);
                return Spiral(LegKind.Climb, ship, s, mu, edge, 0, thrust, flow, $"spiral out of {Name(P, ship)}'s sphere");
            }

            bool capture = IsCaptureBody(child);
            if (!capture && child != target)
                return new Leg(LegKind.Fail, $"{Name(child, ship)} has no sphere to enter");

            // Co-orbital already: rendezvous done, or step off the orbit so the phase can change.
            double childR = Relative(child, P, s.At).Length();
            if (!capture && Math.Abs(childR - s.Radius) <= Math.Max(childR * 0.001, 1000))
            {
                double sep = Separation(ship, s, child);
                if (sep <= MovePlanner.AlongTrackArrivedSeparation(child, childR))
                    return new Leg(LegKind.Done, $"alongside {Name(child, ship)}");
            }

            double offset = capture ? -OutsideSphereFraction * child.GetSOI_m() / Math.Max(childR, 1) : 0;
            double omegaShip = Math.Sqrt(mu / (s.Radius * s.Radius * s.Radius));
            double omegaChild = Math.Sqrt(mu / (childR * childR * childR));
            double rel = Math.Abs(omegaShip - omegaChild);
            if (rel > 0 && Math.Abs(childR - s.Radius) > childR * 0.02)
            {
                double maxWait = Math.Min(MaxWaitSeconds, 1.25 * 2 * Math.PI / rel);
                var state = s;
                (double, double) StartAt(double w) => (state.Radius, state.Angle + state.Sense * omegaShip * w);
                (double, double) TargetAt(double w)
                {
                    var v = Relative(child, P, state.At + TimeSpan.FromSeconds(w));
                    return (v.Length(), Math.Atan2(v.Y, v.X));
                }
                if (LowThrustSpiral.TrySolveWait(mu, s.Sense, s.MassKg, thrust, flow, StartAt, TargetAt, offset, maxWait,
                        out double wait, out double seconds, out double arriveR))
                {
                    var phased = s with
                    {
                        Angle = LowThrustSpiral.WrapTwoPi(s.Angle + s.Sense * omegaShip * wait),
                        At = After(s.At, wait),
                    };
                    var kind = capture ? LegKind.Approach : LegKind.Rendezvous;
                    string what = capture ? $"spiral to {Name(child, ship)}" : $"spiral to rendezvous with {Name(child, ship)}";
                    return Spiral(kind, ship, phased, mu, arriveR, wait, thrust, flow, what) with { Child = child };
                }
            }

            // No phase solution from here (co-orbital, or the window never comes): change the
            // relative phase rate by stepping 5% in, or out when in would hit the parent.
            double inward = s.Radius * 0.95;
            double floor = OrbitMath.LowOrbitRadius(P);
            double phaseR = inward > floor ? inward : s.Radius * 1.05;
            return Spiral(LegKind.Phase, ship, s, mu, phaseR, 0, thrust, flow, $"phasing for {Name(child, ship)}") with { Child = child };
        }

        static Leg Spiral(LegKind kind, Entity ship, ShipState s, double mu, double toRadius, double wait,
            double thrust, double flow, string reason)
        {
            double seconds = LowThrustSpiral.SecondsBetween(mu, s.Radius, toRadius, s.MassKg, thrust, flow);
            if (!double.IsFinite(seconds))
                return new Leg(LegKind.Fail, "the spiral cannot be timed");
            if (seconds > MaxLegSeconds)
                return new Leg(LegKind.Fail, $"the drive is too weak for this spiral ({seconds / (365.25 * 86400):N0} years of thrust; check the power supply)");
            var end = LowThrustSpiral.Advance(mu, new LowThrustSpiral.State(s.Radius, s.Angle, s.MassKg), toRadius,
                thrust, flow, seconds * (1 + 1e-9) + 1e-6, s.Sense);
            return new Leg(kind, reason, s.Parent, null, toRadius, s.At, s.Radius, s.Angle, s.Sense,
                end.Seconds, end.DeltaV, end.PropellantKg, end.State.Angle);
        }

        /// <summary>A body whose sphere is worth entering (it holds a low orbit with margin).</summary>
        public static bool IsCaptureBody(Entity body)
            => body.HasDataBlob<SystemBodyInfoDB>() && body.HasDataBlob<OrbitDB>() && body.HasExteriorSoi();

        /// <summary>The child of <paramref name="parent"/> on the way down to <paramref name="target"/>, or null.</summary>
        public static Entity? ChildToward(Entity parent, Entity target)
        {
            var e = target;
            for (int i = 0; i < 16 && e != null; i++)
            {
                var up = ParentOf(e);
                if (up == parent)
                    return e;
                e = up;
            }
            return null;
        }

        static Entity? ParentOf(Entity e)
        {
            if (e.TryGetDataBlob<OrbitDB>(out var orbit) && orbit.Parent != null)
                return orbit.Parent;
            return e.TryGetDataBlob<PositionDB>(out var pos) ? pos.Parent : null;
        }

        /// <summary><paramref name="body"/> relative to <paramref name="frame"/> at <paramref name="at"/>, X-Y plane.</summary>
        public static Vector3 Relative(Entity body, Entity frame, DateTime at)
        {
            // Straight from the orbit when it is around this frame: a freshly made ship's PositionDB
            // move type can still be None, and its "future" absolute position would then stand still
            // while the frame moves on.
            if (body.TryGetDataBlob<OrbitDB>(out var orbit) && orbit.Parent == frame)
            {
                var r = orbit.GetPosition(at);
                return new Vector3(r.X, r.Y, 0);
            }
            var b = MoveMath.GetAbsoluteFuturePosition(body, at);
            var f = MoveMath.GetAbsoluteFuturePosition(frame, at);
            return new Vector3(b.X - f.X, b.Y - f.Y, 0);
        }

        static double Separation(Entity ship, ShipState s, Entity other)
        {
            var o = Relative(other, s.Parent, s.At);
            var p = new Vector3(s.Radius * Math.Cos(s.Angle), s.Radius * Math.Sin(s.Angle), 0);
            return (o - p).Length();
        }

        /// <summary>
        /// Hand over out of <paramref name="from"/>'s sphere: the ship goes to the point 1.05 spheres
        /// from it on the far side (outward when the next leg climbs, inward when it descends), on a
        /// circular orbit around the grandparent in the same sense as <paramref name="from"/>.
        /// </summary>
        public static ShipState HandoverUp(Entity ship, Entity target, ShipState s)
        {
            var from = s.Parent;
            if (!from.TryGetDataBlob<OrbitDB>(out var fromOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            var grand = fromOrbitDB.Parent!;
            var p = Relative(from, grand, s.At);
            var p2 = Relative(from, grand, s.At + TimeSpan.FromSeconds(60));
            int sense = p.X * p2.Y - p.Y * p2.X >= 0 ? 1 : -1;
            double r = p.Length();
            double next;
            if (target == grand)
                next = OrbitMath.LowOrbitRadius(grand);
            else
            {
                var c = ChildToward(grand, target);
                next = c != null ? Relative(c, grand, s.At).Length() : r;
            }
            double side = next >= r ? 1 : -1;
            double radius = r + side * OutsideSphereFraction * from.GetSOI_m();
            return new ShipState(grand, radius, Math.Atan2(p.Y, p.X), sense, s.MassKg, s.At);
        }

        /// <summary>
        /// Hand over into <paramref name="body"/>'s sphere from <paramref name="s"/>, if the ship is close
        /// enough (2.5 spheres). The ship goes to 0.98 of the sphere along its bearing from the body.
        /// </summary>
        public static bool TryHandoverDown(Entity ship, ShipState s, Entity body, out ShipState inside)
        {
            inside = default;
            var o = Relative(body, s.Parent, s.At);
            var p = new Vector3(s.Radius * Math.Cos(s.Angle), s.Radius * Math.Sin(s.Angle), 0);
            var d = p - o;
            double sphere = body.GetSOI_m();
            if (!(d.Length() <= 2.5 * sphere))
                return false;
            double radius = Math.Max(ClimbSphereFraction * sphere, OrbitMath.LowOrbitRadius(body));
            double angle = d.Length() > 0 ? Math.Atan2(d.Y, d.X) : s.Angle;
            inside = new ShipState(body, radius, angle, s.Sense, s.MassKg, s.At);
            return true;
        }

        /// <summary>Planned totals for a whole transfer, dry-run on the same legs the sim flies.</summary>
        public record struct Plan(bool Ok, string Reason, double DeltaV, double BurnSeconds, double WaitSeconds,
            double FirstWaitSeconds, double PropellantKg, int Legs)
        {
            public double TotalSeconds => BurnSeconds + WaitSeconds;
            /// <summary>Each thrusting leg: kind, Δv, start and end in seconds from now.</summary>
            public List<(string kind, double deltaV, double start, double end)> Steps { get; init; } = new();
        }

        public static Plan Quote(Entity ship, Entity target, DateTime now)
        {
            if (!TryShipState(ship, now, out var s, out string why))
                return new Plan(false, why, 0, 0, 0, 0, 0, 0);
            var (thrust, flow) = PlanThrust(ship);
            double dv = 0, burn = 0, wait = 0, firstWait = -1, propellant = 0;
            int legs = 0;
            var steps = new List<(string, double, double, double)>();
            for (int i = 0; i < 24; i++)
            {
                var leg = Next(ship, target, s, thrust, flow);
                switch (leg.Kind)
                {
                    case LegKind.Done:
                        return new Plan(true, leg.Reason, dv, burn, wait, Math.Max(firstWait, 0), propellant, legs) { Steps = steps };
                    case LegKind.Fail:
                        return new Plan(false, leg.Reason, dv, burn, wait, Math.Max(firstWait, 0), propellant, legs) { Steps = steps };
                    case LegKind.HandoverUp:
                        s = HandoverUp(ship, target, s);
                        continue;
                }
                double legWait = (leg.Start - s.At).TotalSeconds;
                if (firstWait < 0)
                    firstWait = legWait;
                legs++;
                double from = (leg.Start - now).TotalSeconds;
                steps.Add((leg.Kind.ToString().ToLowerInvariant(), leg.DeltaV, from, from + leg.Seconds));
                dv += leg.DeltaV;
                burn += leg.Seconds;
                wait += legWait;
                propellant += leg.PropellantKg;
                s = new ShipState(s.Parent, leg.TargetRadius, leg.EndAngle, leg.Sense, s.MassKg - leg.PropellantKg,
                    After(leg.Start, leg.Seconds));
                if (leg.Kind == LegKind.Approach && leg.Child != null)
                {
                    if (!TryHandoverDown(ship, s, leg.Child, out var inside))
                        return new Plan(false, $"the spiral misses {Name(leg.Child, ship)}", dv, burn, wait, Math.Max(firstWait, 0), propellant, legs) { Steps = steps };
                    s = inside;
                }
                else if (leg.Kind == LegKind.Rendezvous)
                    return new Plan(true, leg.Reason, dv, burn, wait, Math.Max(firstWait, 0), propellant, legs) { Steps = steps };
            }
            return new Plan(false, "too many legs", dv, burn, wait, Math.Max(firstWait, 0), propellant, legs) { Steps = steps };
        }

        internal static string Name(Entity e, Entity viewer)
            => e.TryGetDataBlob<NameDB>(out var n) ? n.GetName(viewer.FactionOwnerID) : "target";
    }
}
