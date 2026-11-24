using System;
using NUnit.Framework;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

[TestFixture]
public class EdelbaumTests
{
    const double Au = 149597870700;
    const double MuSun = 1.32712440018e20;
    const double MuEarth = 3.986004418e14;
    const double Day = 86400;

    [Test]
    public void CoplanarEarthMars_IsCircularSpeedDifference()
    {
        double r1 = 1.0 * Au, r2 = 1.524 * Au;
        double v1 = Math.Sqrt(MuSun / r1);
        double v2 = Math.Sqrt(MuSun / r2);
        double dv = Edelbaum.DeltaV(MuSun, r1, r2);
        Assert.That(dv, Is.EqualTo(Math.Abs(v1 - v2)).Within(1e-6));
        Assert.That(dv, Is.InRange(5500, 5800));
    }

    [Test]
    public void InclinationForm_MatchesTheFormula()
    {
        double r1 = 1.0 * Au, r2 = 1.524 * Au;
        double v1 = Math.Sqrt(MuSun / r1);
        double v2 = Math.Sqrt(MuSun / r2);
        double di = 10 * Math.PI / 180;
        double expected = Math.Sqrt(v1 * v1 + v2 * v2 - 2 * v1 * v2 * Math.Cos(0.5 * Math.PI * di));
        Assert.That(Edelbaum.DeltaV(MuSun, r1, r2, di), Is.EqualTo(expected).Within(1e-6));
        Assert.That(Edelbaum.DeltaV(MuSun, r1, r2, di), Is.GreaterThan(Edelbaum.DeltaV(MuSun, r1, r2)));
        // A plane change past 2 rad is clamped, so 180° and 2 rad match and stay finite.
        Assert.That(Edelbaum.DeltaV(MuSun, r1, r2, Math.PI), Is.EqualTo(Edelbaum.DeltaV(MuSun, r1, r2, 2)).Within(1e-9));
        Assert.That(double.IsFinite(Edelbaum.DeltaV(MuSun, r1, r2, Math.PI)), Is.True);
    }

    [Test]
    public void ParkingToParking_IsLargerThanHohmann()
    {
        double r1 = 1.0 * Au, r2 = 1.524 * Au;
        // Rough Earth / Mars μ and a low parking orbit (~200 km + radius).
        double earthMu = MuEarth, marsMu = 4.2828e13;
        double earthPark = 6.578e6, marsPark = 3.586e6;
        double edelbaum = Edelbaum.DeltaV(MuSun, r1, r2, earthMu, earthPark, marsMu, marsPark);
        double hohmann = HohmannWindow.DeltaV(MuSun, r1, r2, earthMu, earthPark, marsMu, marsPark);
        Assert.That(edelbaum, Is.GreaterThan(hohmann));
        Assert.That(edelbaum, Is.GreaterThan(Edelbaum.DeltaV(MuSun, r1, r2)), "parking spirals add Δv");
        // Heliocentric-only, no parking: both finite, Edelbaum still defined.
        Assert.That(Edelbaum.DeltaV(MuSun, r1, r2, 0, 0, 0, 0), Is.EqualTo(Edelbaum.DeltaV(MuSun, r1, r2)).Within(1e-9));
    }

    [Test]
    public void TransferSeconds_UsesRocketEquationThenForce()
    {
        double dv = 5000;
        double mass = 10000;
        double ve = 30000;
        double burnRate = 0.001;
        double rocket = (mass / burnRate) * (1 - Math.Exp(-dv / ve));
        Assert.That(Edelbaum.TransferSeconds(dv, mass, ve * burnRate, ve, burnRate), Is.EqualTo(rocket).Within(1e-6));

        double thrust = 20;
        Assert.That(Edelbaum.TransferSeconds(dv, mass, thrust), Is.EqualTo(mass * dv / thrust).Within(1e-9));
        Assert.That(Edelbaum.TransferSeconds(0, mass, thrust), Is.EqualTo(0));
    }

    [Test]
    public void BadInputs_FailClosed()
    {
        Assert.That(double.IsNaN(Edelbaum.DeltaV(0, Au, 1.5 * Au)), Is.True);
        Assert.That(double.IsNaN(Edelbaum.DeltaV(MuSun, 0, 1.5 * Au)), Is.True);
        Assert.That(double.IsNaN(Edelbaum.DeltaV(MuSun, Au, -1)), Is.True);
        Assert.That(double.IsNaN(Edelbaum.DeltaV(double.NaN, Au, 1.5 * Au)), Is.True);
        Assert.That(double.IsNaN(Edelbaum.DeltaV(MuSun, Au, 1.5 * Au, double.NaN)), Is.True);
        Assert.That(double.IsNaN(Edelbaum.TransferSeconds(-1, 1000, 10)), Is.True);
        Assert.That(double.IsNaN(Edelbaum.TransferSeconds(100, 0, 10)), Is.True);
        Assert.That(double.IsNaN(Edelbaum.TransferSeconds(100, 1000, 0)), Is.True);
        Assert.That(double.IsNaN(Edelbaum.TransferSeconds(double.PositiveInfinity, 1000, 10)), Is.True);
    }

    [Test]
    public void IsLowThrust_UsesOneMilligee()
    {
        Assert.That(Edelbaum.LowThrustAccelerationThreshold, Is.EqualTo(0.01));
        Assert.That(Edelbaum.IsLowThrust(9, 1000), Is.True, "0.009 m/s² is low-thrust");
        Assert.That(Edelbaum.IsLowThrust(10, 1000), Is.False, "0.01 m/s² is the cutoff, not below it");
        Assert.That(Edelbaum.IsLowThrust(260000, 1_000_000), Is.False, "a conventional 1,000 t ship");
        Assert.That(Edelbaum.IsLowThrust(0, 1000), Is.False);
        Assert.That(Edelbaum.IsLowThrust(10, 0), Is.False);
        Assert.That(Edelbaum.IsLowThrust(double.NaN, 1000), Is.False);
    }
}
