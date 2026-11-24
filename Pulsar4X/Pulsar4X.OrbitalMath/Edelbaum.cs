using System;

namespace Pulsar4X.Orbital
{
    /// <summary>
    /// Circular-orbit Edelbaum estimates for low-thrust transfers: Δv, burn time, and a
    /// parking-to-parking compose. Pure math in metres, seconds, radians and m/s.
    /// Orbits are treated as circles at their semi-major axis; eccentric or inclined bodies
    /// get a rough answer, not a plan. See docs/design/low-thrust-drives.md.
    /// </summary>
    public static class Edelbaum
    {
        /// <summary>
        /// A ship whose acceleration (thrust / mass) is below this, in m/s², is treated as
        /// low-thrust. One milligee: long enough that an impulsive Hohmann burn is a poor model,
        /// and well below any current chemical or nuclear-thermal design in this tree.
        /// </summary>
        public const double LowThrustAccelerationThreshold = 0.01;

        /// <summary>
        /// True when <paramref name="thrustNewtons"/> / <paramref name="massKg"/> is finite,
        /// positive, and below <see cref="LowThrustAccelerationThreshold"/>. Zero or unusable
        /// thrust is not low-thrust (the ship cannot make this estimate).
        /// </summary>
        public static bool IsLowThrust(double thrustNewtons, double massKg)
        {
            if (!(thrustNewtons > 0) || !(massKg > 0))
                return false;
            double acceleration = thrustNewtons / massKg;
            return double.IsFinite(acceleration) && acceleration < LowThrustAccelerationThreshold;
        }

        /// <summary>
        /// Edelbaum Δv between two circular orbits around <paramref name="mu"/>, in m/s.
        /// <paramref name="inclinationChange"/> is radians (0 is coplanar). The classic formula
        /// is only meaningful out to 2 rad (~115°); larger plane changes are clamped to that.
        /// Returns NaN when an input is not usable.
        /// </summary>
        public static double DeltaV(double mu, double r1, double r2, double inclinationChange = 0)
        {
            if (!(mu > 0) || !(r1 > 0) || !(r2 > 0) || !double.IsFinite(mu + r1 + r2)
                || !double.IsFinite(inclinationChange))
                return double.NaN;

            double v1 = Math.Sqrt(mu / r1);
            double v2 = Math.Sqrt(mu / r2);
            double plane = Math.Min(Math.Abs(inclinationChange), 2);
            if (plane == 0)
                return Math.Abs(v1 - v2);

            // Δv = sqrt(v1² + v2² − 2 v1 v2 cos(π/2 · Δi)), Δi in radians, |Δi| ≤ 2.
            return Math.Sqrt(v1 * v1 + v2 * v2 - 2 * v1 * v2 * Math.Cos(0.5 * Math.PI * plane));
        }

        /// <summary>
        /// Parking-to-parking Edelbaum Δv around <paramref name="mu"/> from <paramref name="r1"/>
        /// to <paramref name="r2"/>, in m/s. An end with a body (μ and parking radius above zero)
        /// adds a spiral between that parking orbit and the body's sphere (or to escape when the
        /// sphere cannot be estimated). An end with μ = 0 is the plain circular-orbit term only,
        /// the same shape as <see cref="HohmannWindow.DeltaV"/>.
        /// </summary>
        public static double DeltaV(double mu, double r1, double r2,
            double departMu, double departParkRadius,
            double arriveMu, double arriveParkRadius,
            double inclinationChange = 0)
        {
            double heliocentric = DeltaV(mu, r1, r2, inclinationChange);
            if (!double.IsFinite(heliocentric))
                return double.NaN;
            return heliocentric
                + EndSpiral(departMu, departParkRadius, SphereRadius(mu, r1, departMu))
                + EndSpiral(arriveMu, arriveParkRadius, SphereRadius(mu, r2, arriveMu));
        }

        /// <summary>
        /// Time, in seconds, to expend <paramref name="deltaV"/> under constant thrust.
        /// When <paramref name="exhaustVelocity"/> and <paramref name="fuelBurnRate"/> are both
        /// above zero, uses the rocket equation: (m0 / ṁ) · (1 − exp(−Δv / ve)).
        /// Otherwise m0 · Δv / F. Returns NaN when an input is not usable.
        /// </summary>
        public static double TransferSeconds(double deltaV, double massKg, double thrustNewtons,
            double exhaustVelocity = 0, double fuelBurnRate = 0)
        {
            if (!(deltaV >= 0) || !(massKg > 0) || !double.IsFinite(deltaV + massKg))
                return double.NaN;
            if (deltaV == 0)
                return 0;

            if (exhaustVelocity > 0 && fuelBurnRate > 0
                && double.IsFinite(exhaustVelocity + fuelBurnRate))
                return (massKg / fuelBurnRate) * (1 - Math.Exp(-deltaV / exhaustVelocity));

            if (!(thrustNewtons > 0) || !double.IsFinite(thrustNewtons))
                return double.NaN;
            return massKg * deltaV / thrustNewtons;
        }

        /// <summary>
        /// Laplace sphere of the body at <paramref name="sma"/> around a parent of μ
        /// <paramref name="parentMu"/>, using the body's μ. Infinity when it cannot be estimated,
        /// so <see cref="EndSpiral"/> falls back to escape.
        /// </summary>
        static double SphereRadius(double parentMu, double sma, double bodyMu)
        {
            if (!(parentMu > 0) || !(sma > 0) || !(bodyMu > 0))
                return double.PositiveInfinity;
            return Math.Abs(sma * Math.Pow(bodyMu / parentMu, 0.4));
        }

        /// <summary>
        /// Spiral Δv from a circular parking orbit out to the sphere, or to escape (|v_park|)
        /// when the sphere is missing or inside the parking radius. Zero when there is no parking
        /// term, so the circular-orbit Δv already covers that end.
        /// </summary>
        static double EndSpiral(double bodyMu, double parkRadius, double soiRadius)
        {
            if (!(bodyMu > 0) || !(parkRadius > 0))
                return 0;
            double vPark = Math.Sqrt(bodyMu / parkRadius);
            if (double.IsFinite(soiRadius) && soiRadius > parkRadius)
                return Math.Abs(vPark - Math.Sqrt(bodyMu / soiRadius));
            return vPark;
        }
    }
}
