using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons;

/// <summary>
/// The maths of a kinetic gun (railgun, autocannon), with no game state: slug energy, the charge a railgun draws, recoil,
/// the straight-line intercept, the spread of a salvo at the target and the rounds that hit.
/// <para>
/// Frames: positions and velocities are world vectors. Gravity is taken as common to gun, slug and target (they are close
/// together compared with the distance to what they orbit), so a slug flies straight in the shooter's frame and the
/// intercept is solved on relative position and velocity at the moment of firing.
/// </para>
/// </summary>
public static class KineticBallistics
{
    /// <summary>Kinetic energy of one slug at <paramref name="speedMs"/>, J: ½ m v².</summary>
    public static double SlugEnergyJ(double massKg, double speedMs) => 0.5 * massKg * speedMs * speedMs;

    /// <summary>
    /// Electrical energy one shot draws, J: the slug's muzzle energy over the gun's efficiency. An efficiency of 0 or
    /// less is a chemical gun (an autocannon): it draws nothing from the ship.
    /// </summary>
    public static double ChargeEnergyJ(double massKg, double muzzleVelocityMs, double efficiency)
        => efficiency > 0 ? SlugEnergyJ(massKg, muzzleVelocityMs) / efficiency : 0;

    /// <summary>Momentum the gun puts into its ship firing <paramref name="rounds"/>, N·s: n m v, backwards along the shot.</summary>
    public static double RecoilImpulseNs(int rounds, double massKg, double muzzleVelocityMs)
        => Math.Max(0, rounds) * massKg * muzzleVelocityMs;

    /// <summary>The ship's change of speed from <paramref name="impulseNs"/>, m/s. 0 for a ship with no mass.</summary>
    public static double RecoilDeltaVMs(double impulseNs, double shipMassKg) => shipMassKg > 0 ? impulseNs / shipMassKg : 0;

    /// <summary>Slug mass from its size, kg: a cylinder of <paramref name="caliberM"/> diameter, <paramref name="lengthCalibers"/> calibres long.</summary>
    public static double SlugMassKg(double caliberM, double lengthCalibers, double densityKgM3)
    {
        double r = caliberM / 2;
        return densityKgM3 * Math.PI * r * r * caliberM * lengthCalibers;
    }

    /// <summary>
    /// Aims a slug leaving at <paramref name="muzzleVelocityMs"/> (relative to the gun) at a target at
    /// <paramref name="relativePosition"/> (target minus shooter) moving at <paramref name="relativeVelocity"/>
    /// (target minus shooter). Solves |r + u t| = s t for the first t &gt; 0. False when the slug cannot catch it.
    /// </summary>
    /// <param name="direction">Unit aim direction, world frame.</param>
    /// <param name="timeOfFlightS">Seconds from muzzle to target.</param>
    public static bool TryIntercept(Vector3 relativePosition, Vector3 relativeVelocity, double muzzleVelocityMs,
        out Vector3 direction, out double timeOfFlightS)
    {
        direction = Vector3.Zero;
        timeOfFlightS = 0;
        if (!(muzzleVelocityMs > 0))
            return false;

        double rr = Vector3.Dot(relativePosition, relativePosition);
        if (rr <= 0)
            return false;
        double a = Vector3.Dot(relativeVelocity, relativeVelocity) - muzzleVelocityMs * muzzleVelocityMs;
        double b = 2 * Vector3.Dot(relativePosition, relativeVelocity);
        double c = rr;

        double t;
        if (Math.Abs(a) < 1e-12 * muzzleVelocityMs * muzzleVelocityMs)
        {
            // The target recedes at exactly the slug's speed along some line: one root.
            if (b >= 0)
                return false;
            t = -c / b;
        }
        else
        {
            double disc = b * b - 4 * a * c;
            if (disc < 0)
                return false;
            double sq = Math.Sqrt(disc);
            double t1 = (-b - sq) / (2 * a);
            double t2 = (-b + sq) / (2 * a);
            double lo = Math.Min(t1, t2), hi = Math.Max(t1, t2);
            t = lo > 0 ? lo : hi;
        }

        if (!(t > 0) || !double.IsFinite(t))
            return false;
        timeOfFlightS = t;
        direction = (relativePosition + relativeVelocity * t) / (muzzleVelocityMs * t);
        return true;
    }

    /// <summary>
    /// The slug's velocity relative to the target, world frame: shooter velocity plus muzzle velocity along the aim,
    /// minus target velocity.
    /// </summary>
    public static Vector3 ImpactVelocity(Vector3 shooterVelocity, Vector3 aimDirection, double muzzleVelocityMs, Vector3 targetVelocity)
        => shooterVelocity + aimDirection * muzzleVelocityMs - targetVelocity;

    /// <summary>
    /// One-sigma miss distance of a round at the target, metres, each of the two axes across the line of fire: the gun's
    /// angular spread over the distance the slug flies in the gun's frame (muzzle speed × flight time), and the drift of a
    /// target that accelerates the whole flight at <paramref name="targetAccelerationMs2"/> (½ a t²) unseen. The two add in
    /// quadrature.
    /// </summary>
    public static double SpreadSigmaM(double dispersionRad, double muzzleVelocityMs, double timeOfFlightS, double targetAccelerationMs2 = 0)
    {
        double gun = Math.Max(0, dispersionRad) * Math.Max(0, muzzleVelocityMs) * Math.Max(0, timeOfFlightS);
        double drift = 0.5 * Math.Max(0, targetAccelerationMs2) * timeOfFlightS * timeOfFlightS;
        return Math.Sqrt(gun * gun + drift * drift);
    }

    /// <summary>
    /// Chance that one round lands within <paramref name="targetRadiusM"/> of the aim point, for a round spread normally with
    /// <paramref name="sigmaM"/> on each axis: 1 − exp(−R² / 2σ²). With no spread a round always hits a target with a size.
    /// </summary>
    public static double HitChance(double sigmaM, double targetRadiusM)
    {
        if (!(targetRadiusM > 0))
            return 0;
        if (!(sigmaM > 0))
            return 1;
        return 1 - Math.Exp(-targetRadiusM * targetRadiusM / (2 * sigmaM * sigmaM));
    }

    /// <summary>
    /// Where each of <paramref name="rounds"/> rounds crosses the target plane, metres from the aim point: (in the map plane,
    /// out of it). Two normal draws per round from <paramref name="rng"/>, in round order (Box–Muller), so the same seed
    /// gives the same salvo.
    /// </summary>
    public static List<(double InPlaneM, double OutOfPlaneM)> RollRounds(Random rng, int rounds, double sigmaM)
    {
        var offsets = new List<(double, double)>(Math.Max(0, rounds));
        for (int i = 0; i < rounds; i++)
        {
            double u1 = 1 - rng.NextDouble(); // (0, 1]: never log(0)
            double u2 = rng.NextDouble();
            double radius = Math.Sqrt(-2 * Math.Log(u1)) * sigmaM;
            double angle = 2 * Math.PI * u2;
            offsets.Add((radius * Math.Cos(angle), radius * Math.Sin(angle)));
        }
        return offsets;
    }

    /// <summary>True when a round at <paramref name="offset"/> from the aim point lands on a target of <paramref name="targetRadiusM"/>.</summary>
    public static bool Hits((double InPlaneM, double OutOfPlaneM) offset, double targetRadiusM)
        => offset.InPlaneM * offset.InPlaneM + offset.OutOfPlaneM * offset.OutOfPlaneM <= targetRadiusM * targetRadiusM;
}
