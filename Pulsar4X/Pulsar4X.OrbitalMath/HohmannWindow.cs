using System;

namespace Pulsar4X.Orbital
{
    /// <summary>
    /// Circular-orbit Hohmann estimates: when the next window opens, how long the coast is,
    /// and a rough Δv. Pure math in metres, seconds, radians and m/s. Orbits are treated as
    /// circles at their semi-major axis in one plane, so eccentric or inclined orbits get a
    /// rough answer, not a plan.
    /// </summary>
    public static class HohmannWindow
    {
        /// <summary>Half of the transfer ellipse between radii <paramref name="r1"/> and <paramref name="r2"/>, in seconds.</summary>
        public static double TransferSeconds(double mu, double r1, double r2)
        {
            double a = 0.5 * (r1 + r2);
            return Math.PI * Math.Sqrt(a * a * a / mu);
        }

        /// <summary>
        /// Target-minus-origin angle at departure, in radians, for a prograde Hohmann transfer
        /// from <paramref name="r1"/> to <paramref name="r2"/>: π minus the angle the target covers during the coast.
        /// </summary>
        public static double RequiredPhase(double mu, double r1, double r2)
        {
            double n2 = Math.Sqrt(mu / (r2 * r2 * r2));
            return WrapPi(Math.PI - n2 * TransferSeconds(mu, r1, r2));
        }

        /// <summary>
        /// Time until the next window, in seconds, from the current phase
        /// (target angle minus origin angle, radians). False when the two mean motions match,
        /// so the phase never changes, or an input is not usable.
        /// </summary>
        public static bool TryWait(double mu, double r1, double r2, double phaseNow,
            out double waitSeconds, out double synodicSeconds)
        {
            waitSeconds = double.NaN;
            synodicSeconds = double.PositiveInfinity;
            if (!(mu > 0) || !(r1 > 0) || !(r2 > 0) || !double.IsFinite(phaseNow))
                return false;

            double n1 = Math.Sqrt(mu / (r1 * r1 * r1));
            double n2 = Math.Sqrt(mu / (r2 * r2 * r2));
            double rate = n2 - n1;  // phase change per second
            if (Math.Abs(rate) < 1e-15 || Math.Abs(rate) < 1e-9 * Math.Max(n1, n2))
                return false;

            synodicSeconds = 2 * Math.PI / Math.Abs(rate);
            double gap = RequiredPhase(mu, r1, r2) - phaseNow;
            // Inner target: the phase grows, so wait for it to climb to the required angle.
            // Outer target: it shrinks, so wait for it to fall.
            waitSeconds = Wrap2Pi(rate > 0 ? gap : -gap) / Math.Abs(rate);
            return true;
        }

        /// <summary>
        /// Moves a circular-orbit wait (from <see cref="TryWait"/>) onto the real orbits: a few Newton steps
        /// on the actual phase, <paramref name="phaseAt"/>(seconds from now), against the required angle.
        /// Eccentric orbits run ahead of or behind their mean motion by several degrees, which is weeks for Mars.
        /// Returns a wait in [0, synodic period); the input when the steps do not settle.
        /// </summary>
        public static double Refine(double mu, double r1, double r2, double waitSeconds, Func<double, double> phaseAt)
        {
            double n1 = Math.Sqrt(mu / (r1 * r1 * r1));
            double n2 = Math.Sqrt(mu / (r2 * r2 * r2));
            double rate = n2 - n1;
            if (!double.IsFinite(waitSeconds) || Math.Abs(rate) < 1e-15)
                return waitSeconds;
            double synodic = 2 * Math.PI / Math.Abs(rate);
            double required = RequiredPhase(mu, r1, r2);
            double t = waitSeconds;
            for (int i = 0; i < 6; i++)
            {
                double error = WrapPi(phaseAt(t) - required);
                if (!double.IsFinite(error))
                    return waitSeconds;
                t -= error / rate;
                if (Math.Abs(error) < 1e-6)
                    break;
            }
            if (!double.IsFinite(t) || Math.Abs(t - waitSeconds) > 0.25 * synodic)
                return waitSeconds;
            if (t < 0)
                t += synodic;
            return t;
        }

        /// <summary>
        /// Rough Δv for a Hohmann transfer around <paramref name="mu"/> from <paramref name="r1"/> to <paramref name="r2"/>.
        /// An end with a body (μ and parking radius above zero) leaves or captures from a circular
        /// parking orbit there, so the burn is the hyperbolic excess plus the Oberth gain.
        /// An end with μ = 0 is a plain burn on the circular orbit at that radius.
        /// </summary>
        public static double DeltaV(double mu, double r1, double r2,
            double departMu = 0, double departParkRadius = 0,
            double arriveMu = 0, double arriveParkRadius = 0)
        {
            double a = 0.5 * (r1 + r2);
            double vInf1 = Math.Abs(Math.Sqrt(mu * (2 / r1 - 1 / a)) - Math.Sqrt(mu / r1));
            double vInf2 = Math.Abs(Math.Sqrt(mu / r2) - Math.Sqrt(mu * (2 / r2 - 1 / a)));
            return EndBurn(vInf1, departMu, departParkRadius) + EndBurn(vInf2, arriveMu, arriveParkRadius);
        }

        static double EndBurn(double vInf, double mu, double parkRadius)
        {
            if (!(mu > 0) || !(parkRadius > 0))
                return vInf;
            return Math.Sqrt(vInf * vInf + 2 * mu / parkRadius) - Math.Sqrt(mu / parkRadius);
        }

        /// <summary>Angle in [0, 2π).</summary>
        public static double Wrap2Pi(double angle)
        {
            double r = angle % (2 * Math.PI);
            return r < 0 ? r + 2 * Math.PI : r;
        }

        /// <summary>Angle in (−π, π].</summary>
        public static double WrapPi(double angle)
        {
            double r = Wrap2Pi(angle);
            return r > Math.PI ? r - 2 * Math.PI : r;
        }
    }
}
