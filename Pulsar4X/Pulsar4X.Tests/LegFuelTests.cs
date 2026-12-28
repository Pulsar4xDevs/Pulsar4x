using System;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Movement;

namespace Pulsar4X.Tests;

/// <summary>How much fuel a leg needs and how much to leave with (goals-memory-and-convenience.md, "Refuelling at move boundaries").</summary>
[TestFixture]
public class LegFuelTests
{
    const double Ve = 3500;
    const double LegDv = 2000;
    const double Dry = 100_000;
    const double Tank = 500_000;
    static readonly double Haul = Math.Exp(LegDv / Ve);

    [Test]
    public void Burn_IsTheRocketEquation_AndGrowsWithTheCargo()
    {
        double empty = LegFuel.Burn(Dry, LegDv, Ve);
        Assert.That(OrbitMath.TsiolkovskyRocketEquation(Dry + empty, Dry, Ve), Is.EqualTo(LegDv).Within(0.01));
        Assert.That(LegFuel.Burn(Dry * 3, LegDv, Ve), Is.EqualTo(empty * 3).Within(0.01));
    }

    [Test]
    public void FuelAtTheDestination_NoDearer_LoadsJustTheLegAndItsMargin()
    {
        double leg = LegFuel.Burn(Dry, LegDv * 1.1, Ve);
        Assert.That(LegFuel.Target(Dry, 0, Tank, LegDv, Ve, 0, 0), Is.EqualTo(leg));
        Assert.That(LegFuel.Target(Dry, 0, Tank, LegDv, Ve, 10, 10 * Haul * 0.99), Is.EqualTo(leg), "dearer there, but hauling it costs more");
        Assert.That(leg, Is.LessThan(Tank / 2));
    }

    [Test]
    public void NoFuelThere_OrDearerFuel_FillsTheTank()
    {
        Assert.That(LegFuel.Target(Dry, 0, Tank, LegDv, Ve, 0, null), Is.EqualTo(Tank));
        Assert.That(LegFuel.Target(Dry, 0, Tank, LegDv, Ve, 0, 5), Is.EqualTo(Tank), "free here, sold there");
        Assert.That(LegFuel.Target(Dry, 0, Tank, LegDv, Ve, 10, 10 * Haul * 1.01), Is.EqualTo(Tank));
    }

    [Test]
    public void EnoughAboardForBothWays_LoadsNothing()
    {
        double bothWays = LegFuel.Burn(Dry, 2 * LegDv * 1.1, Ve);
        Assert.That(LegFuel.Target(Dry, bothWays + 1, Tank, LegDv, Ve, 0, null), Is.LessThan(bothWays + 1));
    }

    [Test]
    public void AShipThatJustLoaded_DoesNotStopAgain()
    {
        double loaded = LegFuel.Target(Dry, 0, Tank, LegDv, Ve, 0, 0);
        Assert.That(LegFuel.Covers(Dry, loaded, LegDv * 1.03, Ve), Is.True, "the window moved a little");
        Assert.That(LegFuel.Covers(Dry, LegFuel.Burn(Dry, LegDv, Ve), LegDv, Ve), Is.False, "no margin");
    }
}
