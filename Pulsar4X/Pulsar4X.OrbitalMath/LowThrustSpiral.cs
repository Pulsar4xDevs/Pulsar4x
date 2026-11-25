using System;

namespace Pulsar4X.Orbital
{
    /// <summary>
    /// Continuous tangential thrust on a quasi-circular orbit (the sim side of
    /// <see cref="Edelbaum"/>). Pure math in metres, seconds, radians, kg and m/s.
    ///
    /// Under low thrust a circular orbit stays circular and its speed changes by exactly the Δv
    /// spent: raising loses speed, lowering gains it (v = v0 ∓ Δv, r = μ / v²). So the Δv to go
    /// between two radii is Edelbaum's coplanar |v1 − v2| and the time is the rocket equation,
    /// which is what <see cref="Edelbaum.TransferSeconds"/> quotes. The angle swept is
    /// ∫ v³/μ dt, integrated with Simpson's rule (the integrand is smooth and monotonic, so a fixed
    /// 64 intervals is accurate however many revolutions the spiral makes).
    /// Coplanar only: the plane is the parent's X-Y plane, and <c>sense</c> is +1 for prograde
    /// (counter-clockwise) and −1 for retrograde.
    /// </summary>
    public static class LowThrustSpiral
    {
        const int SimpsonIntervals = 64;

        /// <summary>Spiral state on a circular orbit around one parent.</summary>
        public readonly record struct State(double Radius, double Angle, double MassKg);

        /// <summary>Result of <see cref="Advance"/>.</summary>
        public readonly record struct Step(State State, double Seconds, double DeltaV, double PropellantKg, bool Reached);

        /// <summary>Circular speed at <paramref name="radius"/>.</summary>
        public static double CircularSpeed(double mu, double radius) => Math.Sqrt(mu / radius);

        /// <summary>
        /// Seconds of thrust to go from <paramref name="r0"/> to <paramref name="r1"/> starting at
        /// <paramref name="massKg"/>. Same expression as <see cref="Edelbaum.TransferSeconds"/>.
        /// NaN when thrust is not usable.
        /// </summary>
        public static double SecondsBetween(double mu, double r0, double r1, double massKg, double thrustN, double massFlow)
        {
            double dv = Math.Abs(CircularSpeed(mu, r0) - CircularSpeed(mu, r1));
            if (dv == 0)
                return 0;
            if (!(thrustN > 0))
                return double.NaN;
            return Edelbaum.TransferSeconds(dv, massKg, thrustN, massFlow > 0 ? thrustN / massFlow : 0, massFlow);
        }

        /// <summary>Δv spent after <paramref name="seconds"/> of thrust from <paramref name="massKg"/>.</summary>
        public static double DeltaVAfter(double seconds, double massKg, double thrustN, double massFlow)
        {
            if (!(seconds > 0) || !(thrustN > 0))
                return 0;
            if (massFlow > 0)
            {
                double end = massKg - massFlow * seconds;
                if (!(end > 0))
                    return double.PositiveInfinity;
                return thrustN / massFlow * Math.Log(massKg / end);
            }
            return thrustN * seconds / massKg;
        }

        /// <summary>
        /// Advance a spiral from <paramref name="start"/> toward <paramref name="targetRadius"/> for at
        /// most <paramref name="maxSeconds"/>, at constant thrust and mass flow (pass both already
        /// throttled). Stops early, with <see cref="Step.Reached"/>, at the target radius. Zero thrust
        /// coasts: the angle still advances on the circular orbit.
        /// </summary>
        public static Step Advance(double mu, State start, double targetRadius, double thrustN, double massFlow,
            double maxSeconds, int sense = 1)
        {
            if (!(maxSeconds > 0))
                return new Step(start, 0, 0, 0, Math.Abs(start.Radius - targetRadius) < 1e-6);

            double v0 = CircularSpeed(mu, start.Radius);
            double vT = CircularSpeed(mu, targetRadius);
            double need = Math.Abs(v0 - vT);
            double dir = targetRadius > start.Radius ? -1 : 1; // speed falls when raising
            bool thrusting = thrustN > 0 && need > 0;

            double seconds = maxSeconds;
            bool reached = need == 0;
            if (thrusting)
            {
                double toTarget = Edelbaum.TransferSeconds(need, start.MassKg, thrustN,
                    massFlow > 0 ? thrustN / massFlow : 0, massFlow);
                if (double.IsFinite(toTarget) && toTarget <= maxSeconds)
                {
                    seconds = toTarget;
                    reached = true;
                }
            }

            double SpeedAt(double t)
            {
                if (!thrusting)
                    return v0;
                double dv = Math.Min(need, DeltaVAfter(t, start.MassKg, thrustN, massFlow));
                return v0 + dir * dv;
            }

            // θ' = v³ / μ on the circular orbit.
            double h = seconds / SimpsonIntervals;
            double sum = 0;
            for (int i = 0; i <= SimpsonIntervals; i++)
            {
                double v = SpeedAt(i * h);
                double w = v * v * v / mu;
                sum += (i == 0 || i == SimpsonIntervals) ? w : (i % 2 == 1 ? 4 * w : 2 * w);
            }
            double sweep = sum * h / 3;

            double spent = thrusting ? (reached ? need : Math.Min(need, DeltaVAfter(seconds, start.MassKg, thrustN, massFlow))) : 0;
            double vEnd = reached ? vT : v0 + dir * spent;
            double radius = reached ? targetRadius : mu / (vEnd * vEnd);
            double propellant = thrusting && massFlow > 0 ? massFlow * seconds : 0;
            double angle = WrapTwoPi(start.Angle + sense * sweep);
            return new Step(new State(radius, angle, start.MassKg - propellant), seconds, spent, propellant, reached);
        }

        /// <summary>
        /// Angle swept (radians, unsigned) by a full spiral from <paramref name="r0"/> to
        /// <paramref name="r1"/>. NaN when thrust is not usable.
        /// </summary>
        public static double Sweep(double mu, double r0, double r1, double massKg, double thrustN, double massFlow)
        {
            double t = SecondsBetween(mu, r0, r1, massKg, thrustN, massFlow);
            if (!double.IsFinite(t))
                return double.NaN;
            return UnwrappedSweep(mu, r0, r1, massKg, thrustN, massFlow, t);
        }

        static double UnwrappedSweep(double mu, double r0, double r1, double massKg, double thrustN, double massFlow, double seconds)
        {
            if (!(seconds > 0))
                return 0;
            double v0 = CircularSpeed(mu, r0);
            double need = Math.Abs(v0 - CircularSpeed(mu, r1));
            double dir = r1 > r0 ? -1 : 1;
            double h = seconds / SimpsonIntervals;
            double sum = 0;
            for (int i = 0; i <= SimpsonIntervals; i++)
            {
                double v = v0 + dir * Math.Min(need, DeltaVAfter(i * h, massKg, thrustN, massFlow));
                double w = v * v * v / mu;
                sum += (i == 0 || i == SimpsonIntervals) ? w : (i % 2 == 1 ? 4 * w : 2 * w);
            }
            return sum * h / 3;
        }

        /// <summary>
        /// Phase a spiral onto a moving target. The spiral starts after waiting
        /// <paramref name="wait"/> seconds from "now" (offset 0), from the point
        /// <paramref name="startAt"/>(wait) gives, and ends at the target's radius when the target is
        /// <paramref name="arriveAngleOffset"/> radians (signed, in the direction of motion) from the
        /// ship ends up at (signed in the direction of motion: negative trails the target).
        /// Functions take seconds from now and return parent-relative (radius, angle).
        /// Searches the first root in [0, <paramref name="maxWait"/>]. False when no root exists
        /// (co-orbital, or the spiral cannot be timed).
        /// </summary>
        public static bool TrySolveWait(double mu, int sense, double massKg, double thrustN, double massFlow,
            Func<double, (double radius, double angle)> startAt,
            Func<double, (double radius, double angle)> targetAt,
            double arriveAngleOffset, double maxWait,
            out double wait, out double spiralSeconds, out double arriveRadius)
        {
            wait = spiralSeconds = arriveRadius = double.NaN;
            if (!(maxWait >= 0) || !(thrustN > 0) || !(mu > 0))
                return false;

            (double f, double t, double r) Miss(double w)
            {
                var (r0, a0) = startAt(w);
                double rT = targetAt(w).radius;
                double t = 0, aT = 0;
                for (int i = 0; i < 4; i++)
                {
                    t = SecondsBetween(mu, r0, rT, massKg, thrustN, massFlow);
                    if (!double.IsFinite(t))
                        return (double.NaN, double.NaN, double.NaN);
                    (rT, aT) = targetAt(w + t);
                }
                double sweep = UnwrappedSweep(mu, r0, rT, massKg, thrustN, massFlow, t);
                double shipAt = a0 + sense * sweep;
                double want = aT + sense * arriveAngleOffset;
                return (WrapPi(shipAt - want), t, rT);
            }

            // Relative angular rate sets the scan step: the miss turns once per synodic period.
            var s0 = startAt(0);
            var s1 = startAt(60);
            var g0 = targetAt(0);
            var g1 = targetAt(60);
            double rate = Math.Abs(WrapPi(s1.angle - s0.angle) - WrapPi(g1.angle - g0.angle)) / 60;
            double synodic = rate > 0 ? 2 * Math.PI / rate : double.PositiveInfinity;
            double step = Math.Min(maxWait, double.IsFinite(synodic) ? synodic / 32 : maxWait / 64);
            if (!(step > 0))
                step = 1;

            var prev = Miss(0);
            if (!double.IsFinite(prev.f))
                return false;
            if (Math.Abs(prev.f) < 1e-9)
            {
                (wait, spiralSeconds, arriveRadius) = (0, prev.t, prev.r);
                return true;
            }

            for (double w = step; w <= maxWait + step * 0.5; w += step)
            {
                double hi = Math.Min(w, maxWait);
                var cur = Miss(hi);
                if (!double.IsFinite(cur.f))
                    return false;
                // A root, not the ±π wrap.
                if (Math.Sign(cur.f) != Math.Sign(prev.f) && Math.Abs(cur.f - prev.f) < Math.PI)
                {
                    double lo = hi - step, flo = prev.f;
                    double a = lo, b = hi;
                    for (int i = 0; i < 60 && b - a > 1e-3; i++)
                    {
                        double m = 0.5 * (a + b);
                        var mid = Miss(m);
                        if (Math.Sign(mid.f) == Math.Sign(flo))
                        {
                            a = m;
                            flo = mid.f;
                        }
                        else
                            b = m;
                    }
                    var end = Miss(b);
                    (wait, spiralSeconds, arriveRadius) = (b, end.t, end.r);
                    return true;
                }
                prev = cur;
                if (hi >= maxWait)
                    break;
            }
            return false;
        }

        /// <summary>Angle in [0, 2π).</summary>
        public static double WrapTwoPi(double angle)
        {
            double a = angle % (2 * Math.PI);
            return a < 0 ? a + 2 * Math.PI : a;
        }

        /// <summary>Angle in (−π, π].</summary>
        public static double WrapPi(double angle)
        {
            double a = WrapTwoPi(angle);
            return a > Math.PI ? a - 2 * Math.PI : a;
        }
    }
}
