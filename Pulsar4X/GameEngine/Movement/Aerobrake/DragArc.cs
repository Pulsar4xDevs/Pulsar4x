using System;
using System.Collections.Generic;

namespace Pulsar4X.Movement;

/// <summary>
/// The air of a body as a ship's pass sees it: the body's μ and radius, and an exponential atmosphere (the numbers of
/// <see cref="Pulsar4X.Colonies.Impact.EntryAir"/>).
/// </summary>
public readonly record struct DragAir(double Mu, double RadiusM, double SurfaceDensityKgM3, double ScaleHeightM)
{
    /// <summary>
    /// The density a ship's pass starts and ends at, kg/m³ (about 176 km up on Earth). A bare hull's densest safe air at 11 km/s is
    /// some 6e-8 kg/m³, thinner than the 1e-6 the falling rocks and missiles start at, so ships have a ceiling of their own: here the
    /// flux is under a fiftieth of what that hull stands, and what drag is left above it is under 1 % of the pass's.
    /// </summary>
    public const double TopDensityKgM3 = 1e-9;

    public double TopRadiusM => SurfaceDensityKgM3 > TopDensityKgM3
        ? RadiusM + ScaleHeightM * Math.Log(SurfaceDensityKgM3 / TopDensityKgM3) : RadiusM;

    public double DensityAt(double radiusM) => SurfaceDensityKgM3 * Math.Exp(-Math.Max(0, radiusM - RadiusM) / ScaleHeightM);
}

/// <summary>What a pass may do to the ship. <paramref name="BallisticKgM2"/>: mass over drag coefficient times drag area.</summary>
public readonly record struct DragCraft(double BallisticKgM2, double HeatFluxCapWm2, double GLimit);

/// <summary>A point of a pass, in its plane: the angle flown round the body since the start, and the speed up and along the ground.</summary>
public readonly record struct ArcPoint(double TimeS, double RadiusM, double AngleRad, double UpMs, double AlongMs, double HeatFluxWm2);

/// <summary>
/// One pass through the air, flown by <see cref="Fly"/>. <paramref name="Exits"/>: it climbs out of the air again; false when it
/// falls back or hits the ground. <paramref name="HeatLoadJm2"/>: the heat flux summed over the pass.
/// </summary>
public readonly record struct DragPass(bool Exits, ArcPoint End, double PeakFluxWm2, double PeakG, double HeatLoadJm2);

/// <summary>
/// The maths of flying through thin air on the way past a body: point-mass gravity and drag, no lift, no turn of the air. Planar and
/// free of engine types.
/// </summary>
public static class DragArc
{
    /// <summary>Heat into the skin is ½ Λ ρ v³, as for falling rocks (<see cref="Pulsar4X.Colonies.Impact.AtmosphericEntry"/>).</summary>
    const double HeatTransfer = Pulsar4X.Colonies.Impact.AtmosphericEntry.HeatTransferCoefficient;
    const double StandardGravity = 9.80665;
    const int MaxSteps = 4000;

    public static double HeatFlux(double densityKgM3, double speedMs) => 0.5 * HeatTransfer * densityKgM3 * speedMs * speedMs * speedMs;

    public static double Energy(double mu, double radius, double up, double along) => (up * up + along * along) / 2 - mu / radius;

    /// <summary>Closest and furthest distance of the orbit through a point; the furthest is infinite when it escapes.</summary>
    public static (double Peri, double Apo) Apsides(double mu, double radius, double up, double along)
    {
        double energy = Energy(mu, radius, up, along);
        double h = radius * along;
        double e = Math.Sqrt(Math.Max(0, 1 + 2 * energy * h * h / (mu * mu)));
        double p = h * h / mu;
        return (p / (1 + e), e < 1 ? p / (1 - e) : double.PositiveInfinity);
    }

    /// <summary>Speed at distance <paramref name="at"/> on the orbit between the apsides <paramref name="at"/> and <paramref name="other"/>.</summary>
    public static double SpeedAtApsis(double mu, double at, double other) => Math.Sqrt(2 * mu * other / (at * (at + other)));

    /// <summary>Seconds between the periapsis and distance <paramref name="radius"/> on an orbit of that energy.</summary>
    public static double TimeFromPeriapsis(double mu, double energy, double peri, double radius)
    {
        // A parabola has no semi-major axis; one part in a million off it is the same path here.
        if (Math.Abs(energy) < 1e-6 * mu / peri)
            energy = 1e-6 * mu / peri;
        double a = -mu / (2 * energy);
        double e = 1 - peri / a;
        double n = Math.Sqrt(mu / Math.Abs(a * a * a));
        if (e < 1e-9)
            return 0;
        double c = (1 - radius / a) / e;
        if (energy < 0)
        {
            double anomaly = Math.Acos(Math.Clamp(c, -1, 1));
            return (anomaly - e * Math.Sin(anomaly)) / n;
        }
        double hyperbolic = Math.Acosh(Math.Max(1, c));
        return (e * Math.Sinh(hyperbolic) - hyperbolic) / n;
    }

    /// <summary>The bound orbit's period, s.</summary>
    public static double Period(double mu, double peri, double apo) => 2 * Math.PI * Math.Sqrt(Math.Pow((peri + apo) / 2, 3) / mu);

    /// <summary>
    /// The speed along the ground at <paramref name="radius"/>, climbing at <paramref name="up"/>, of an orbit whose periapsis is
    /// <paramref name="peri"/>: what a burn along the ground there has to leave.
    /// </summary>
    public static double AlongForPeriapsis(double mu, double radius, double up, double peri)
        => Math.Sqrt(Math.Max(0, (peri * peri * (up * up - 2 * mu / radius) + 2 * mu * peri) / (radius * radius - peri * peri)));

    /// <summary>The point where a path of <paramref name="energy"/> aimed at <paramref name="peri"/> comes into the air.</summary>
    public static ArcPoint Entry(DragAir air, double energy, double peri)
    {
        double top = air.TopRadiusM;
        double v2 = 2 * (energy + air.Mu / top);
        double along = peri * Math.Sqrt(2 * (energy + air.Mu / peri)) / top;
        return new ArcPoint(0, top, 0, -Math.Sqrt(Math.Max(0, v2 - along * along)), along, 0);
    }

    /// <summary>
    /// Flies from <paramref name="start"/> until the path leaves the top of the air (RK4). A burn of <paramref name="burnMs"/> against
    /// the path is made in an instant at its lowest point. <paramref name="points"/>, when given, gets every step, the first at the start.
    /// With <paramref name="stopAtLowest"/> the flight ends there, before the burn.
    /// </summary>
    public static DragPass Fly(DragAir air, double ballisticKgM2, ArcPoint start, double burnMs = 0, List<ArcPoint>? points = null, bool stopAtLowest = false)
    {
        double r = start.RadiusM, angle = start.AngleRad, up = start.UpMs, along = start.AlongMs, t = start.TimeS;
        double top = air.TopRadiusM;
        // The air does most of its work over the distance the path stays within a scale height of its lowest point.
        double reach = Math.Sqrt(2 * Math.PI * air.RadiusM * air.ScaleHeightM);
        bool climbing = up >= 0;
        double peakFlux = 0, peakG = 0, load = 0;
        for (int step = 0; ; step++)
        {
            double v = Math.Sqrt(up * up + along * along);
            double density = air.DensityAt(r);
            double flux = HeatFlux(density, v);
            peakFlux = Math.Max(peakFlux, flux);
            peakG = Math.Max(peakG, density * v * v / (2 * ballisticKgM2) / StandardGravity);
            var here = new ArcPoint(t, r, angle, up, along, flux);
            points?.Add(here);
            if (climbing && r >= top)
                return new DragPass(true, here, peakFlux, peakG, load);
            if (climbing && stopAtLowest)
                return new DragPass(true, here, peakFlux, peakG, load);
            if (r <= air.RadiusM || step >= MaxSteps || (climbing && up < 0))
                return new DragPass(false, here, peakFlux, peakG, load);

            double dt = reach / v / 30;
            var k1 = Rate(air, ballisticKgM2, r, up, along);
            var k2 = Rate(air, ballisticKgM2, r + k1.R * dt / 2, up + k1.Up * dt / 2, along + k1.Along * dt / 2);
            var k3 = Rate(air, ballisticKgM2, r + k2.R * dt / 2, up + k2.Up * dt / 2, along + k2.Along * dt / 2);
            var k4 = Rate(air, ballisticKgM2, r + k3.R * dt, up + k3.Up * dt, along + k3.Along * dt);
            r += (k1.R + 2 * k2.R + 2 * k3.R + k4.R) * dt / 6;
            angle += (k1.Angle + 2 * k2.Angle + 2 * k3.Angle + k4.Angle) * dt / 6;
            up += (k1.Up + 2 * k2.Up + 2 * k3.Up + k4.Up) * dt / 6;
            along += (k1.Along + 2 * k2.Along + 2 * k3.Along + k4.Along) * dt / 6;
            t += dt;
            load += flux * dt;
            if (!climbing && up >= 0)
            {
                climbing = true;
                if (burnMs > 0 && !stopAtLowest)
                {
                    double speed = Math.Sqrt(up * up + along * along);
                    double keep = Math.Max(0, speed - burnMs) / speed;
                    up *= keep;
                    along *= keep;
                }
            }
        }
    }

    static (double R, double Angle, double Up, double Along) Rate(DragAir air, double ballistic, double r, double up, double along)
    {
        double drag = air.DensityAt(r) * Math.Sqrt(up * up + along * along) / (2 * ballistic);
        return (up, along / r, along * along / r - air.Mu / (r * r) - drag * up, -up * along / r - drag * along);
    }

    /// <summary>
    /// True when the pass keeps inside the craft's limits. The heat limit is worked out for a pulse of
    /// <see cref="Pulsar4X.Ships.AerobrakeHeatLimit.PulseS"/>; a longer one soaks deeper, so its peak is held down in proportion.
    /// </summary>
    public static bool Within(DragPass pass, DragCraft craft)
    {
        // The half sine wave with this peak and heat load lasts load / peak × π/2.
        double pulse = pass.PeakFluxWm2 > 0 ? pass.HeatLoadJm2 / pass.PeakFluxWm2 * Math.PI / 2 : 0;
        double cap = craft.HeatFluxCapWm2 * Math.Min(1, Pulsar4X.Ships.AerobrakeHeatLimit.PulseS / Math.Max(pulse, 1));
        return pass.PeakFluxWm2 <= cap && pass.PeakG <= craft.GLimit;
    }

    /// <summary>
    /// The lowest periapsis (as aimed at from outside the air) a pass of <paramref name="energy"/> may have: inside the craft's limits,
    /// out of the air again, and not leaving with its apoapsis under <paramref name="apoTarget"/>. False when there is none.
    /// <paramref name="near"/>: a periapsis the answer should be close to (0: none), to save work.
    /// </summary>
    public static bool TryCorridor(DragAir air, DragCraft craft, double energy, double apoTarget, double burnMs, out double peri, out DragPass pass, double near = 0)
    {
        DragPass flown = default;
        bool Safe(double at)
        {
            var entry = Entry(air, energy, at);
            flown = Fly(air, craft.BallisticKgM2, entry, burnMs);
            // The burn may not come (an order cancelled, an engine shot away): the pass has to be safe without it too.
            return flown.Exits && Within(flown, craft) && ApoapsisOf(air, flown) >= apoTarget
                && (burnMs <= 0 || Within(Fly(air, craft.BallisticKgM2, entry), craft));
        }

        peri = 0;
        pass = default;
        // Never lower than a scale height over the ground, whatever the hull stands.
        double low = air.RadiusM + air.ScaleHeightM, high = air.TopRadiusM - 0.01 * air.ScaleHeightM;
        if (!(high > low) || !(craft.HeatFluxCapWm2 > 0) || !(craft.BallisticKgM2 > 0) || !(energy + air.Mu / high > 0))
            return false;
        double nearLow = near - 0.3 * air.ScaleHeightM, nearHigh = near + 0.3 * air.ScaleHeightM;
        if (near > 0 && nearHigh < high && nearLow > low && Safe(nearHigh) && !Safe(nearLow))
            (low, high) = (nearLow, nearHigh);
        else if (!Safe(high))
            return false;
        // Half a percent of the air's density.
        while (high - low > 5e-3 * air.ScaleHeightM)
        {
            double mid = (low + high) / 2;
            if (Safe(mid))
                high = mid;
            else
                low = mid;
        }
        peri = high;
        Safe(high);
        pass = flown;
        return true;
    }

    /// <summary>The apoapsis a pass leaves the air with; infinite when it still escapes.</summary>
    public static double ApoapsisOf(DragAir air, DragPass pass) => Apsides(air.Mu, pass.End.RadiusM, pass.End.UpMs, pass.End.AlongMs).Apo;
}
