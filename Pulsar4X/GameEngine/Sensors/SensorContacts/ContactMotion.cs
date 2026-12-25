using System;
using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Sensors
{
    /// <summary>How a contact was moving when it was last detected, and so how its ghost moves on.</summary>
    public enum ContactMotionKind
    {
        /// <summary>Holding still beside its position parent (parked at a jump point, or a bubble that has not opened).</summary>
        Static = 0,
        /// <summary>On a Keplerian orbit round its parent.</summary>
        Orbit = 1,
        /// <summary>Newtonian flight off any stored orbit: a straight line relative to its parent.</summary>
        Coast = 2,
        /// <summary>In a warp bubble: a straight line at the bubble's velocity.</summary>
        Warp = 3,
    }

    /// <summary>
    /// A contact's motion as one detection saw it, and the prediction from it (docs/plans/sensor-rework.md, "Ghost
    /// contacts"). Taken at the time of the detection, so a ghost knows nothing of what the ship did after it was lost.
    /// </summary>
    public class ContactMotion
    {
        /// <summary>A ship found this close to its predicted place is on the predicted course, m.</summary>
        public const double BaseTolerance_m = 1_000_000;

        /// <summary>The tolerance grows this fast with the prediction's age, m/s: a smaller burn is not told from drift.</summary>
        public const double DriftTolerance_ms = 10;

        /// <summary>The most of the distance from its parent an orbit's tolerance grows to, so a low orbit is not all tolerance.</summary>
        public const double OrbitToleranceShare = 0.1;

        /// <summary>A warp's tolerance grows by this share of the distance gone.</summary>
        public const double WarpToleranceShare = 0.01;

        [JsonProperty] public ContactMotionKind Kind { get; private set; }
        /// <summary>When the ship was at <see cref="Position"/>.</summary>
        [JsonProperty] public DateTime At { get; private set; }
        /// <summary>The body the motion is relative to; -1: none, the position is absolute.</summary>
        [JsonProperty] public int ParentId { get; private set; } = -1;
        /// <summary>Relative to the parent, m and m/s.</summary>
        [JsonProperty] public Vector3 Position { get; private set; }
        [JsonProperty] public Vector3 Velocity { get; private set; }
        /// <summary>
        /// The orbit (<see cref="ContactMotionKind.Orbit"/>), or the one a coasting ship would fall along, which only the
        /// burn check reads (<see cref="StateAt"/> with ballistic set). Null without one.
        /// </summary>
        [JsonProperty] public KeplerElements? Elements { get; private set; }

        [JsonConstructor]
        private ContactMotion() { }

        /// <summary>The motion of <paramref name="entity"/> at <paramref name="at"/>, solved for that time (positions are only refreshed every few minutes).</summary>
        public static ContactMotion Capture(Entity entity, DateTime at)
        {
            if (!entity.TryGetDataBlob<PositionDB>(out var position))
                throw new InvalidOperationException("A contact needs a position.");
            var motion = new ContactMotion
            {
                At = at,
                ParentId = position.Parent?.Id ?? -1,
                Position = position.RelativePosition,
            };

            if (entity.TryGetDataBlob<WarpMovingDB>(out var warp))
            {
                if (!warp.HasStarted || warp.CurrentNonNewtonionVectorMS.Length() <= 0)
                    return motion;
                motion.Kind = ContactMotionKind.Warp;
                motion.Velocity = warp.CurrentNonNewtonionVectorMS;
                if (!warp.IsAtTarget && warp._parentEnitity == null)
                    motion.Position = (Vector3)warp._position + warp.CurrentNonNewtonionVectorMS * (at - warp.LastProcessDateTime).TotalSeconds;
                return motion;
            }

            OrbitDB? orbit = null;
            if (entity.TryGetDataBlob<OrbitDB>(out var plain))
                orbit = plain;
            else if (entity.TryGetDataBlob<OrbitUpdateOftenDB>(out var often))
                orbit = often;
            if (orbit?.Parent != null)
                return motion.Along(orbit.GetElements(), orbit.Parent.Id);
            if (entity.TryGetDataBlob<NewtonSimpleMoveDB>(out var simple) && simple.SOIParent != null)
                return motion.Along(simple.CurrentTrajectory, simple.SOIParent.Id);

            if (entity.TryGetDataBlob<NewtonMoveDB>(out var newton))
            {
                motion.Kind = ContactMotionKind.Coast;
                motion.Velocity = newton.CurrentVector_ms;
                if (newton.SOIParent != null && newton.SOIParent.TryGetDataBlob<MassVolumeDB>(out var parentMass)
                    && entity.TryGetDataBlob<MassVolumeDB>(out var mass))
                {
                    double sgp = GeneralMath.StandardGravitationalParameter(parentMass.MassTotal + mass.MassTotal);
                    motion.Elements = OrbitMath.KeplerFromPositionAndVelocity(sgp, motion.Position, motion.Velocity, at);
                }
            }
            return motion;
        }

        ContactMotion Along(KeplerElements elements, int parentId)
        {
            Kind = ContactMotionKind.Orbit;
            Elements = elements;
            ParentId = parentId;
            if (OrbitState(At) is { } now)
                (Position, Velocity) = now;
            return this;
        }

        (Vector3 position, Vector3 velocity)? OrbitState(DateTime at)
        {
            if (Elements is not { } elements)
                return null;
            var state = OrbitalMath.GetStateVectors3D(elements, at);
            if (!double.IsFinite(state.position.Length()) || !double.IsFinite(state.velocity.Length()))
                return null;
            return (state.position, state.velocity);
        }

        /// <summary>
        /// Predicted position and velocity relative to the parent at <paramref name="at"/>. With <paramref name="ballistic"/> a
        /// coasting ship falls along its orbit instead of the straight line, so gravity is not taken for a burn.
        /// </summary>
        public (Vector3 position, Vector3 velocity) RelativeStateAt(DateTime at, bool ballistic = false)
        {
            if ((Kind == ContactMotionKind.Orbit || ballistic) && OrbitState(at) is { } state)
                return state;
            if (Kind is ContactMotionKind.Warp or ContactMotionKind.Coast)
                return (Position + Velocity * (at - At).TotalSeconds, Velocity);
            return (Position, Velocity);
        }

        /// <summary>Predicted absolute position at <paramref name="at"/>, round where the parent is now.</summary>
        public Vector3 PositionAt(EntityManager manager, DateTime at) => RelativeStateAt(at).position + ParentPosition(manager);

        /// <summary>How far from <see cref="PositionAt"/> the ship may turn up at <paramref name="at"/> and still be on its predicted course, m.</summary>
        public double Tolerance_m(DateTime at)
        {
            double age = Math.Max(0, (at - At).TotalSeconds);
            double tolerance = BaseTolerance_m + DriftTolerance_ms * age;
            if (Kind == ContactMotionKind.Warp)
                return tolerance + WarpToleranceShare * Velocity.Length() * age;
            if (Kind == ContactMotionKind.Orbit)
                return Math.Max(BaseTolerance_m, Math.Min(tolerance, OrbitToleranceShare * RelativeStateAt(at).position.Length()));
            return tolerance;
        }

        Vector3 ParentPosition(EntityManager manager)
            => ParentId >= 0 && manager.TryGetEntityById(ParentId, out var parent) && parent.TryGetDataBlob<PositionDB>(out var there)
                ? there.AbsolutePosition : Vector3.Zero;
    }
}
