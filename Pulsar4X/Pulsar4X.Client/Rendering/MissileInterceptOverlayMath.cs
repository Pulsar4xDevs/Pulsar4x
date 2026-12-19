using System;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>What the selected-missile intercept overlay draws, in world metres (y not flipped).</summary>
    public readonly struct MissileInterceptOverlayResult
    {
        /// <summary>Missile velocity minus target velocity (same frame), m/s.</summary>
        public Vector3 TargetRelativeVelocity_mps { get; init; }
        /// <summary>True when the target-relative velocity vector should be drawn.</summary>
        public bool HasRelativeVelocity { get; init; }
        /// <summary>True when a predicted intercept / closest-approach point exists.</summary>
        public bool HasIntercept { get; init; }
        /// <summary>Seconds until closest approach on the current velocities (clamped to the horizon).</summary>
        public double TimeToGo_s { get; init; }
        /// <summary>Where the target will be at <see cref="TimeToGo_s"/>.</summary>
        public Vector3 InterceptPosition_m { get; init; }
        /// <summary>Where the missile will be at <see cref="TimeToGo_s"/> if it keeps its velocity.</summary>
        public Vector3 MissilePositionAtIntercept_m { get; init; }
        /// <summary>Distance between missile and target at <see cref="TimeToGo_s"/> (the predicted miss).</summary>
        public double MissDistance_m { get; init; }
    }

    /// <summary>
    /// Pure math for the faint overlay shown when a missile is selected on the system map:
    /// the missile's velocity relative to its target, and the straight-line closest-approach
    /// point (where the target will be when the missile passes nearest to it).
    /// </summary>
    public static class MissileInterceptOverlayMath
    {
        /// <summary>Longest time-to-go the overlay predicts ahead, seconds.</summary>
        public const double MaxHorizon_s = 600;

        /// <summary>The target-relative velocity vector is drawn this many seconds of travel long.</summary>
        public const double RelativeVelocitySeconds = 1.0;

        static bool Finite(Vector3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

        public static MissileInterceptOverlayResult Compute(
            Vector3 missilePos_m, Vector3 missileVel_mps,
            Vector3 targetPos_m, Vector3 targetVel_mps,
            double maxHorizon_s = MaxHorizon_s)
        {
            if (!Finite(missilePos_m) || !Finite(missileVel_mps) || !Finite(targetPos_m) || !Finite(targetVel_mps)
                || !double.IsFinite(maxHorizon_s) || maxHorizon_s <= 0)
                return default;

            var vRel = missileVel_mps - targetVel_mps;
            double vRelSq = Vector3.Dot(vRel, vRel);
            var result = new MissileInterceptOverlayResult
            {
                TargetRelativeVelocity_mps = vRel,
                HasRelativeVelocity = vRelSq > 1e-12,
            };

            // Position of the target relative to the missile, and how that changes per second.
            var r = targetPos_m - missilePos_m;
            // d/dt |r - vRel t|^2 = 0  =>  t = (r . vRel) / |vRel|^2
            if (vRelSq <= 1e-12)
                return result;
            double t = Vector3.Dot(r, vRel) / vRelSq;
            if (!double.IsFinite(t) || t <= 0)
                return result; // receding or already at closest approach: nothing ahead to predict

            t = Math.Min(t, maxHorizon_s);
            var intercept = targetPos_m + targetVel_mps * t;
            var missileAt = missilePos_m + missileVel_mps * t;
            double miss = (intercept - missileAt).Length();
            if (!Finite(intercept) || !Finite(missileAt) || !double.IsFinite(miss))
                return result;

            return new MissileInterceptOverlayResult
            {
                TargetRelativeVelocity_mps = vRel,
                HasRelativeVelocity = true,
                HasIntercept = true,
                TimeToGo_s = t,
                InterceptPosition_m = intercept,
                MissilePositionAtIntercept_m = missileAt,
                MissDistance_m = miss,
            };
        }

        /// <summary>
        /// Places a point given relative to an orbit parent onto the map, anchored at where that parent is
        /// <em>now</em> (the map draws orbits around the parent's current position, not its future one).
        /// </summary>
        public static Vector3 AnchorToParentNow(Vector3 parentAbsNow_m, Vector3 relativeToParent_m)
            => parentAbsNow_m + relativeToParent_m;
    }
}
