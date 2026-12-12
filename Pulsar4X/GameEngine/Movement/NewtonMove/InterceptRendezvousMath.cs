using System;
using Pulsar4X.Orbital;

namespace Pulsar4X.Movement
{
    /// <summary>The burn <see cref="InterceptRendezvousMath.TerminalBurn"/> asks for, and the geometry it came from.</summary>
    public readonly struct InterceptBurn
    {
        /// <summary>Δv to burn now, m/s, in the frame of the inputs. Zero when no burn is needed.</summary>
        public Vector3 DeltaV { get; init; }
        /// <summary>Time to burn <see cref="DeltaV"/> at the given acceleration, s.</summary>
        public double BurnTime_s { get; init; }
        public double Range_m { get; init; }
        /// <summary>Rate the range shrinks before the burn, m/s. Negative when opening.</summary>
        public double ClosingSpeed_ms { get; init; }
        /// <summary>The target's velocity relative to the chaser across the line of sight, before the burn, m/s.</summary>
        public Vector3 LateralVelocity_ms { get; init; }
        /// <summary>Time until the range reaches zero once the burn is flown, s. Infinity when it never closes.</summary>
        public double TimeToIntercept_s { get; init; }
    }

    /// <summary>
    /// Pure intercept and rendezvous maths: plain vectors and doubles, no entities, no game state. Every position and
    /// velocity passed in must be in the same frame (for example relative to the same SOI parent).
    /// Ready to move to OrbitalMath.
    /// </summary>
    public static class InterceptRendezvousMath
    {
        /// <summary>A requested burn smaller than this is no burn, m/s.</summary>
        public const double DeltaVDeadband_ms = 1e-3;

        /// <summary>
        /// Rate the range shrinks, m/s; negative when opening. <paramref name="relativePosition"/> is target minus chaser,
        /// <paramref name="relativeVelocity"/> target velocity minus chaser velocity. At zero range: the relative speed.
        /// </summary>
        public static double ClosingSpeed(Vector3 relativePosition, Vector3 relativeVelocity)
        {
            double range = relativePosition.Length();
            if (range <= 0)
                return relativeVelocity.Length();
            return -Vector3.Dot(relativePosition, relativeVelocity) / range;
        }

        /// <summary>
        /// The part of the relative velocity across the line of sight, m/s. While it is not zero the line of sight
        /// turns and a coasting chaser passes wide. Zero at zero range.
        /// </summary>
        public static Vector3 LateralVelocity(Vector3 relativePosition, Vector3 relativeVelocity)
        {
            double range = relativePosition.Length();
            if (range <= 0)
                return Vector3.Zero;
            Vector3 los = relativePosition / range;
            return relativeVelocity - los * Vector3.Dot(relativeVelocity, los);
        }

        /// <summary>Turn rate of the line of sight, rad/s: |r × v| / |r|². Zero at zero range.</summary>
        public static double LineOfSightRate(Vector3 relativePosition, Vector3 relativeVelocity)
        {
            double r2 = Vector3.Dot(relativePosition, relativePosition);
            if (r2 <= 0)
                return 0;
            return Vector3.Cross(relativePosition, relativeVelocity).Length() / r2;
        }

        /// <summary>
        /// Time for the range to reach zero, s, closing at <paramref name="closingSpeed_ms"/> while the closing speed
        /// grows at <paramref name="closingAccel_ms2"/> for <paramref name="burnTime_s"/> and then holds. Infinity when
        /// the range never closes. Zero at zero range.
        /// </summary>
        public static double TimeToIntercept(double range_m, double closingSpeed_ms, double closingAccel_ms2 = 0, double burnTime_s = 0)
        {
            if (range_m <= 0)
                return 0;
            if (closingAccel_ms2 <= 0 || burnTime_s <= 0)
                return closingSpeed_ms > 0 ? range_m / closingSpeed_ms : double.PositiveInfinity;

            double a = closingAccel_ms2;
            double burnDistance = closingSpeed_ms * burnTime_s + 0.5 * a * burnTime_s * burnTime_s;
            if (burnDistance >= range_m)
                return (-closingSpeed_ms + Math.Sqrt(closingSpeed_ms * closingSpeed_ms + 2 * a * range_m)) / a;

            double finalSpeed = closingSpeed_ms + a * burnTime_s;
            if (finalSpeed <= 0)
                return double.PositiveInfinity;
            return burnTime_s + (range_m - burnDistance) / finalSpeed;
        }

        /// <summary>
        /// The terminal intercept burn (parallel navigation): match the target's velocity across the line of sight, so
        /// the line of sight stops turning and the chaser flies straight at the target, and raise the closing speed to
        /// at least <paramref name="minClosingSpeed_ms"/> (this also turns back a chaser whose range is opening).
        /// Cancelling the lateral velocity comes first; the closing burn gets what is left of what can be burned now:
        /// <paramref name="deltaVAvailable_ms"/>, and no more than <paramref name="maxAccel_ms2"/> over
        /// <paramref name="burnWindow_s"/> when that is given. (A burn longer than the time to the next solution would
        /// let a large closing burn crowd out the lateral one.) Whatever propellant is not asked for now stays for later
        /// corrections. Call it again as the geometry changes: each call is a fresh solution from the current state.
        /// </summary>
        /// <param name="chaserPosition">Chaser position, m.</param>
        /// <param name="chaserVelocity">Chaser velocity, m/s.</param>
        /// <param name="targetPosition">Target position, m, same frame.</param>
        /// <param name="targetVelocity">Target velocity, m/s, same frame.</param>
        /// <param name="maxAccel_ms2">The chaser's acceleration at full thrust. Only used for the burn time and time to intercept.</param>
        /// <param name="deltaVAvailable_ms">Δv the chaser may spend. The returned burn is never larger.</param>
        /// <param name="minClosingSpeed_ms">Closing speed the burn raises the closing speed to when it is lower.</param>
        /// <param name="burnWindow_s">Time until the next solution, s. Zero or less: no limit but the Δv available.</param>
        public static InterceptBurn TerminalBurn(Vector3 chaserPosition, Vector3 chaserVelocity, Vector3 targetPosition, Vector3 targetVelocity,
            double maxAccel_ms2, double deltaVAvailable_ms, double minClosingSpeed_ms, double burnWindow_s = 0)
        {
            Vector3 r = targetPosition - chaserPosition;
            Vector3 v = targetVelocity - chaserVelocity;
            double range = r.Length();
            double closing = ClosingSpeed(r, v);
            if (range <= 0)
                return new InterceptBurn { Range_m = 0, ClosingSpeed_ms = closing, TimeToIntercept_s = 0 };

            Vector3 los = r / range;
            Vector3 lateral = LateralVelocity(r, v);
            double budget = Math.Max(0, deltaVAvailable_ms);
            if (burnWindow_s > 0 && maxAccel_ms2 > 0)
                budget = Math.Min(budget, maxAccel_ms2 * burnWindow_s);

            // The chaser's Δv dv makes the new relative velocity v - dv: dv = lateral leaves no lateral part.
            Vector3 dv;
            double lateralNeed = lateral.Length();
            if (lateralNeed >= budget)
            {
                dv = lateralNeed > 0 ? lateral * (budget / lateralNeed) : Vector3.Zero;
            }
            else
            {
                double closingNeed = Math.Max(0, minClosingSpeed_ms - closing);
                double closingRoom = Math.Sqrt(budget * budget - lateralNeed * lateralNeed);
                dv = lateral + los * Math.Min(closingNeed, closingRoom);
            }

            if (dv.Length() < DeltaVDeadband_ms)
                dv = Vector3.Zero;

            double dvLength = dv.Length();
            double burnTime = maxAccel_ms2 > 0 ? dvLength / maxAccel_ms2 : 0;
            double closingGain = Vector3.Dot(dv, los);
            double closingAccel = dvLength > 0 ? maxAccel_ms2 * closingGain / dvLength : 0;
            double tti;
            if (maxAccel_ms2 > 0)
                tti = TimeToIntercept(range, closing, closingAccel, burnTime);
            else
                tti = TimeToIntercept(range, closing + closingGain); // an impulse

            return new InterceptBurn
            {
                DeltaV = dv,
                BurnTime_s = burnTime,
                Range_m = range,
                ClosingSpeed_ms = closing,
                LateralVelocity_ms = lateral,
                TimeToIntercept_s = tti,
            };
        }
    }
}
