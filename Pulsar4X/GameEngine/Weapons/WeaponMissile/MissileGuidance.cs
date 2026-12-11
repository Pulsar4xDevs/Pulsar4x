using System;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    public enum MissileGuidancePhase
    {
        /// <summary>Burning the boost budget toward the predicted intercept point.</summary>
        Boost,
        /// <summary>Boost burn done; falling toward the target with the rest of the fuel held back.</summary>
        Coast,
        /// <summary>Close to the target: ThrustToTarget spends the reserve.</summary>
        Terminal,
    }

    /// <summary>What the guidance needs to know to pick its next phase.</summary>
    public readonly struct MissileGuidanceInput
    {
        public readonly MissileGuidancePhase Phase;
        /// <summary>Δv spent since launch, m/s.</summary>
        public readonly double DeltaVUsed_ms;
        /// <summary>Δv the boost burn may spend, m/s. The rest is the terminal reserve.</summary>
        public readonly double BoostDeltaV_ms;
        /// <summary>True while a burn is still being flown.</summary>
        public readonly bool BurnInProgress;
        public readonly double Range_m;
        /// <summary>Rate the range is shrinking, m/s. Negative when opening.</summary>
        public readonly double ClosingSpeed_ms;
        public readonly double TerminalRange_m;
        public readonly double TerminalTimeToGo_s;

        public MissileGuidanceInput(MissileGuidancePhase phase, double deltaVUsed_ms, double boostDeltaV_ms, bool burnInProgress,
            double range_m, double closingSpeed_ms, double terminalRange_m, double terminalTimeToGo_s)
        {
            Phase = phase;
            DeltaVUsed_ms = deltaVUsed_ms;
            BoostDeltaV_ms = boostDeltaV_ms;
            BurnInProgress = burnInProgress;
            Range_m = range_m;
            ClosingSpeed_ms = closingSpeed_ms;
            TerminalRange_m = terminalRange_m;
            TerminalTimeToGo_s = terminalTimeToGo_s;
        }
    }

    /// <summary>
    /// Pure missile guidance rules. The processor feeds these from the game; tests feed them numbers.
    /// </summary>
    public static class MissileGuidance
    {
        /// <summary>Boost counts as spent when this little of its budget is left, m/s.</summary>
        public const double BoostToleranceDeltaV_ms = 0.01;

        /// <summary>
        /// Transition rules, in order:
        /// 1. Terminal is final.
        /// 2. Any phase goes Terminal when range &lt;= terminal range, or when closing and range / closing speed &lt;= terminal time-to-go.
        /// 3. Boost goes Coast when no burn is in progress or the boost Δv budget is spent.
        /// 4. Otherwise the phase holds.
        /// </summary>
        public static MissileGuidancePhase NextPhase(MissileGuidanceInput input)
        {
            if (input.Phase == MissileGuidancePhase.Terminal)
                return MissileGuidancePhase.Terminal;

            if (input.Range_m <= input.TerminalRange_m)
                return MissileGuidancePhase.Terminal;
            if (TimeToGo_s(input.Range_m, input.ClosingSpeed_ms) <= input.TerminalTimeToGo_s)
                return MissileGuidancePhase.Terminal;

            if (input.Phase == MissileGuidancePhase.Boost)
            {
                if (!input.BurnInProgress || input.DeltaVUsed_ms >= input.BoostDeltaV_ms - BoostToleranceDeltaV_ms)
                    return MissileGuidancePhase.Coast;
            }

            return input.Phase;
        }

        /// <summary>Range / closing speed, s. Infinity when the range is not closing.</summary>
        public static double TimeToGo_s(double range_m, double closingSpeed_ms)
        {
            if (closingSpeed_ms <= 0)
                return double.PositiveInfinity;
            return range_m / closingSpeed_ms;
        }

        /// <summary>Rate the range shrinks, m/s, from rel = missile - target and relVel = missile velocity - target velocity.</summary>
        public static double ClosingSpeed_ms(Vector3 relativePosition, Vector3 relativeVelocity)
        {
            double range = relativePosition.Length();
            if (range <= 0)
                return relativeVelocity.Length();
            return -Vector3.Dot(relativePosition, relativeVelocity) / range;
        }

        /// <summary>
        /// Facing of the missile body: along the burn vector while thrusting, otherwise along the missile's velocity
        /// relative to the target, otherwise the previous facing, otherwise +X. Always a unit vector.
        /// </summary>
        public static Vector3 Facing(Vector3 burnVector, Vector3 relativeVelocityToTarget, Vector3 previousFacing)
        {
            if (burnVector.Length() > 1e-9)
                return Vector3.Normalise(burnVector);
            if (relativeVelocityToTarget.Length() > 1e-9)
                return Vector3.Normalise(relativeVelocityToTarget);
            if (previousFacing.Length() > 1e-9)
                return Vector3.Normalise(previousFacing);
            return Vector3.UnitX;
        }

        /// <summary>
        /// Straight-line lead intercept. targetRelPos and targetRelVel are the target's position and velocity relative to
        /// the launcher; speed is the speed the missile adds along the aim. Solves |p + v t| = s t for the smallest t &gt; 0
        /// and aims at p + v t. With no solution it aims at the target's current position and returns infinite time.
        /// </summary>
        public static (Vector3 direction, double time_s) InterceptDirection(Vector3 targetRelPos, Vector3 targetRelVel, double speed_ms)
        {
            double a = Vector3.Dot(targetRelVel, targetRelVel) - speed_ms * speed_ms;
            double b = Vector3.Dot(targetRelPos, targetRelVel);
            double c = Vector3.Dot(targetRelPos, targetRelPos);

            double t = double.PositiveInfinity;
            if (Math.Abs(a) < 1e-12)
            {
                if (b < 0)
                    t = -c / (2 * b);
            }
            else
            {
                double disc = b * b - a * c;
                if (disc >= 0)
                {
                    double sq = Math.Sqrt(disc);
                    double t1 = (-b - sq) / a;
                    double t2 = (-b + sq) / a;
                    double lo = Math.Min(t1, t2);
                    double hi = Math.Max(t1, t2);
                    if (lo > 0)
                        t = lo;
                    else if (hi > 0)
                        t = hi;
                }
            }

            Vector3 aim = double.IsInfinity(t) ? targetRelPos : targetRelPos + targetRelVel * t;
            if (aim.Length() <= 0)
                return (Vector3.UnitX, t);
            return (Vector3.Normalise(aim), t);
        }
    }
}
