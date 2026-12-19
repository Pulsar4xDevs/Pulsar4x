using System;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    public enum MissileDetonationTrigger
    {
        None,
        Contact,
        Proximity,
        Timer,
    }

    /// <summary>The fuzes armed on a missile for one tick.</summary>
    public readonly struct MissileFuze
    {
        /// <summary>Target radius + missile radius, m. Contact is always armed.</summary>
        public readonly double ContactRadius_m;

        /// <summary>Proximity fuze radius, m. Zero or less: no proximity fuze.</summary>
        public readonly double ProximityRadius_m;

        /// <summary>Seconds from the start of the tick until the timer fuze fires. Infinity or NaN: no timer.</summary>
        public readonly double TimerRemaining_s;

        public MissileFuze(double contactRadius_m, double proximityRadius_m = 0, double timerRemaining_s = double.PositiveInfinity)
        {
            ContactRadius_m = contactRadius_m;
            ProximityRadius_m = proximityRadius_m;
            TimerRemaining_s = timerRemaining_s;
        }
    }

    public readonly struct ClosestApproachResult
    {
        public readonly MissileDetonationTrigger Trigger;

        /// <summary>Seconds after the start of the tick at which the missile detonates (0 when nothing fired).</summary>
        public readonly double DetonationTime_s;

        /// <summary>Separation at <see cref="DetonationTime_s"/>, m.</summary>
        public readonly double DetonationDistance_m;

        /// <summary>Time of closest approach within the tick, clamped to [0, dt].</summary>
        public readonly double ClosestApproachTime_s;

        public readonly double ClosestApproachDistance_m;

        public bool Detonates => Trigger != MissileDetonationTrigger.None;

        public ClosestApproachResult(MissileDetonationTrigger trigger, double detonationTime_s, double detonationDistance_m, double tca, double dca)
        {
            Trigger = trigger;
            DetonationTime_s = detonationTime_s;
            DetonationDistance_m = detonationDistance_m;
            ClosestApproachTime_s = tca;
            ClosestApproachDistance_m = dca;
        }
    }

    /// <summary>
    /// Per-tick closest approach of a missile to its target, with both moving in straight lines over the tick.
    /// </summary>
    public static class MissileClosestApproach
    {
        /// <summary>Below this |v|^2 (m^2/s^2) the pair is treated as not moving relative to each other.</summary>
        public const double StillVelocitySquared = 1e-18;

        /// <summary>
        /// r0 = missile position - target position at the start of the tick, v = missile velocity - target velocity.
        /// t_ca = clamp(-(r0.v)/(v.v), 0, dt), d_ca = |r0 + v t_ca|. A sphere fuze (contact or proximity) fires at the
        /// first time in the tick the separation reaches its radius; the timer fires at its own time. The earliest wins;
        /// on a tie Contact beats Proximity beats Timer.
        /// </summary>
        public static ClosestApproachResult Solve(Vector3 r0, Vector3 v, double dt, MissileFuze fuze)
        {
            if (dt < 0)
                dt = 0;

            double a = Vector3.Dot(v, v);
            double b = Vector3.Dot(r0, v);
            double c = Vector3.Dot(r0, r0);

            double tca = 0;
            if (a > StillVelocitySquared)
                tca = Math.Clamp(-b / a, 0, dt);
            double dca = Distance(r0, v, tca);

            var trigger = MissileDetonationTrigger.None;
            double time = double.PositiveInfinity;

            if (TryEntry(a, b, c, tca, dca, fuze.ContactRadius_m, out double tContact))
            {
                trigger = MissileDetonationTrigger.Contact;
                time = tContact;
            }

            if (fuze.ProximityRadius_m > 0
                && TryEntry(a, b, c, tca, dca, fuze.ProximityRadius_m, out double tProx)
                && tProx < time)
            {
                trigger = MissileDetonationTrigger.Proximity;
                time = tProx;
            }

            double timer = fuze.TimerRemaining_s;
            if (!double.IsNaN(timer) && timer <= dt)
            {
                double tTimer = Math.Max(0, timer);
                if (tTimer < time)
                {
                    trigger = MissileDetonationTrigger.Timer;
                    time = tTimer;
                }
            }

            if (trigger == MissileDetonationTrigger.None)
                return new ClosestApproachResult(trigger, 0, dca, tca, dca);
            return new ClosestApproachResult(trigger, time, Distance(r0, v, time), tca, dca);
        }

        static double Distance(Vector3 r0, Vector3 v, double t)
        {
            return (r0 + v * t).Length();
        }

        /// <summary>The first time in [0, tca] at which |r0 + v t| = radius, if the pair gets that close at all.</summary>
        static bool TryEntry(double a, double b, double c, double tca, double dca, double radius, out double t)
        {
            t = 0;
            if (radius <= 0 || dca > radius)
                return false;

            double c2 = c - radius * radius;
            if (c2 <= 0 || a <= StillVelocitySquared)
                return true; // already inside at the start of the tick

            // a t^2 + 2 b t + c2 = 0, smaller root.
            double disc = b * b - a * c2;
            if (disc < 0)
                disc = 0; // only by rounding: dca <= radius says a root exists
            t = Math.Clamp((-b - Math.Sqrt(disc)) / a, 0, tca);
            return true;
        }
    }
}
