using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>Click-to-toggle between the v5 headroom ring and the charge-time half-rings, plus brownout colour.</summary>
[TestFixture]
public class PowerRingStyleTests
{
    [SetUp]
    public void RestoreHeadroom()
    {
        // Tests share a process; always start from the default style and no UI settings object.
        PowerRingStyleState.Current = PowerRingStyle.Headroom;
    }

    [TearDown]
    public void TearDown() => PowerRingStyleState.Current = PowerRingStyle.Headroom;

    [Test]
    public void Next_FlipsBetweenTheTwoStyles()
    {
        Assert.That(PowerRingStyleState.Next(PowerRingStyle.Headroom), Is.EqualTo(PowerRingStyle.Eta));
        Assert.That(PowerRingStyleState.Next(PowerRingStyle.Eta), Is.EqualTo(PowerRingStyle.Headroom));
        Assert.That(PowerRingStyleState.Next(PowerRingStyleState.Next(PowerRingStyle.Headroom)),
            Is.EqualTo(PowerRingStyle.Headroom));
    }

    [Test]
    public void Toggle_FlipsCurrentInMemory_WhenNoClientSettingsAreLoaded()
    {
        Assert.That(PowerRingStyleState.Current, Is.EqualTo(PowerRingStyle.Headroom));
        Assert.That(PowerRingStyleState.Toggle(), Is.EqualTo(PowerRingStyle.Eta));
        Assert.That(PowerRingStyleState.Current, Is.EqualTo(PowerRingStyle.Eta));
        Assert.That(PowerRingStyleState.Toggle(), Is.EqualTo(PowerRingStyle.Headroom));
        Assert.That(PowerRingStyleState.Current, Is.EqualTo(PowerRingStyle.Headroom));
    }

    [Test]
    public void SyncFrom_AdoptsASettingsValue()
    {
        var settings = new Pulsar4X.Client.GameSettings { PowerRingStyle = PowerRingStyle.Eta };
        PowerRingStyleState.SyncFrom(settings);
        // No UI state is bound, so Current reads the in-memory fallback SyncFrom just set.
        Assert.That(PowerRingStyleState.Current, Is.EqualTo(PowerRingStyle.Eta));
        PowerRingStyleState.SyncFrom(new Pulsar4X.Client.GameSettings());
        Assert.That(PowerRingStyleState.Current, Is.EqualTo(PowerRingStyle.Headroom), "a fresh settings object defaults to Headroom");
    }

    [Test]
    public void ColourFor_TurnsAShortfallRedWhenThereIsNoBatteryCover()
    {
        Assert.That(PowerRing.ColourFor(1, batteryCovers: false), Is.EqualTo(PowerRing.FullColour));
        Assert.That(PowerRing.ColourFor(0.6, batteryCovers: true), Is.EqualTo(PowerRing.PartialColour),
            "yellow: not enough generation, but the store is taking up the slack");
        Assert.That(PowerRing.ColourFor(0.6, batteryCovers: false), Is.EqualTo(PowerRing.NoneColour),
            "red: a shortfall with no battery cover is a brownout");
        Assert.That(PowerRing.ColourFor(0, batteryCovers: false), Is.EqualTo(PowerRing.NoneColour));
        Assert.That(PowerRing.ColourFor(0.6), Is.EqualTo(PowerRing.PartialColour),
            "the one-argument form keeps the old yellow mid-range for per-tier bars");
    }

    [Test]
    public void BatteryCovers_NeedsAShortfallAndRemainingCharge()
    {
        Assert.That(PowerRing.BatteryCovers(0.6, storeMax_kJ: 1000, storedFraction: 0.42), Is.True);
        Assert.That(PowerRing.BatteryCovers(0.6, storeMax_kJ: 1000, storedFraction: 0), Is.False, "empty store cannot cover");
        Assert.That(PowerRing.BatteryCovers(0.6, storeMax_kJ: 0, storedFraction: 0.42), Is.False, "no store cannot cover");
        Assert.That(PowerRing.BatteryCovers(1, storeMax_kJ: 1000, storedFraction: 0.42), Is.False, "no shortfall to cover");
        Assert.That(PowerRing.BatteryCovers(0, storeMax_kJ: 1000, storedFraction: 0.42), Is.True,
            "a total outage with charge left still counts as cover (the store is the slack)");
    }

    [Test]
    public void TooltipFor_NamesBatteryCoverOrABrownout()
    {
        var covered = Colony(demand: 100, delivered: 60, storeMax: 1000, fraction: 0.42);
        string coveredTip = PowerRing.TooltipFor(covered);
        Assert.That(coveredTip, Does.Contain("running at 60%"));
        Assert.That(coveredTip, Does.Contain("Batteries cover the gap while they last"));
        Assert.That(coveredTip, Does.Not.Contain("brownouts"));

        var brownout = Colony(demand: 100, delivered: 60, storeMax: 0, fraction: 0);
        string brownTip = PowerRing.TooltipFor(brownout);
        Assert.That(brownTip, Does.Contain("No battery cover (brownouts)"));
        Assert.That(brownTip, Does.Not.Contain("Batteries cover"));

        var fine = Colony(demand: 100, delivered: 100, storeMax: 0, fraction: 0);
        Assert.That(PowerRing.TooltipFor(fine), Does.Not.Contain("brownouts"));
        Assert.That(PowerRing.TooltipFor(fine), Does.Not.Contain("Batteries cover"));
    }

    static ColonyPowerView Colony(double demand, double delivered, double storeMax, double fraction)
        => new ColonyPowerView("electricity", demand, 80, delivered, 0.92, storeMax, 0, 0,
            Array.Empty<ColonyPowerConsumerRow>(), Array.Empty<ColonyPowerPlantRow>(),
            Array.Empty<ColonyPowerTierRow>(), Array.Empty<ColonyPowerFuelRow>())
        {
            StoredFraction = fraction,
            HasDispatched = true,
        };
}
