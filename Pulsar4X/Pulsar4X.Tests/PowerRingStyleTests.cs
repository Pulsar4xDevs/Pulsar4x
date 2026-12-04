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
        string coveredTip = PowerRing.TooltipFor(covered, PowerRingStyle.Headroom);
        Assert.That(coveredTip, Does.Contain("running at 60%"));
        Assert.That(coveredTip, Does.Contain("Batteries cover the gap while they last"));
        Assert.That(coveredTip, Does.Not.Contain("brownouts"));

        var brownout = Colony(demand: 100, delivered: 60, storeMax: 0, fraction: 0);
        string brownTip = PowerRing.TooltipFor(brownout, PowerRingStyle.Headroom);
        Assert.That(brownTip, Does.Contain("No battery cover (brownouts)"));
        Assert.That(brownTip, Does.Not.Contain("Batteries cover"));

        var fine = Colony(demand: 100, delivered: 100, storeMax: 0, fraction: 0);
        Assert.That(PowerRing.TooltipFor(fine, PowerRingStyle.Headroom), Does.Not.Contain("brownouts"));
        Assert.That(PowerRing.TooltipFor(fine, PowerRingStyle.Headroom), Does.Not.Contain("Batteries cover"));
    }

    [Test]
    public void TooltipFor_HeadroomExplainsTheCyanRing_AndEndsWithTheClickHint()
    {
        var power = Colony(demand: 100, delivered: 100, storeMax: 1000, fraction: 0.42, battery: 8, time_s: 2 * 3600)
            with { Generation_kW = 200 };
        string tip = PowerRing.TooltipFor(power, PowerRingStyle.Headroom);
        Assert.That(tip, Does.Contain("Delivered 100 KW of 100 KW demand, fully powered"));
        Assert.That(tip, Does.Contain(PowerRing.HeadroomScaleWords));
        Assert.That(tip, Does.Contain("+100% headroom"));
        Assert.That(tip, Does.Contain("Storage 42% (420 kJ), charging at 8 KW, full in 2 h"));
        Assert.That(tip, Does.EndWith(PowerRing.ClickHint));
        Assert.That(tip, Does.Not.Contain(PowerRing.EtaScaleWords));
        Assert.That(tip, Does.Not.Contain("Balanced"));
    }

    [Test]
    public void TooltipFor_EtaExplainsTheSplitRing_ShowsTime_AndSharesTheSupplyLines()
    {
        var charging = Colony(demand: 100, delivered: 100, storeMax: 1000, fraction: 0.42, battery: 8, time_s: 2 * 3600)
            with { Generation_kW = 200 };
        string tip = PowerRing.TooltipFor(charging, PowerRingStyle.Eta);
        Assert.That(tip, Does.Contain("Delivered 100 KW of 100 KW demand, fully powered"));
        Assert.That(tip, Does.Contain(PowerRing.EtaScaleWords));
        Assert.That(tip, Does.Contain(PowerRing.EtaScaleAnchors));
        Assert.That(tip, Does.Contain("Full in 2 h"));
        Assert.That(tip, Does.Contain("Storage 42% (420 kJ), charging at 8 KW"));
        Assert.That(tip, Does.Not.Contain(", full in"), "the storage line does not repeat the time; it has its own line");
        Assert.That(tip, Does.EndWith(PowerRing.ClickHint));
        Assert.That(tip, Does.Not.Contain(PowerRing.HeadroomScaleWords));
        Assert.That(tip, Does.Not.Contain("+100% headroom"));

        var discharging = Colony(demand: 100, delivered: 60, storeMax: 1000, fraction: 0.42, battery: -8, time_s: 7 * 86400);
        string empty = PowerRing.TooltipFor(discharging, PowerRingStyle.Eta);
        Assert.That(empty, Does.Contain("Delivered 60 KW of 100 KW demand, running at 60%"));
        Assert.That(empty, Does.Contain("Batteries cover the gap while they last"));
        Assert.That(empty, Does.Contain("Empty in 7 d"));
        Assert.That(empty, Does.EndWith(PowerRing.ClickHint));
    }

    [Test]
    public void TooltipFor_Eta_UsesNoBattery_Balanced_FullAndEmpty()
    {
        Assert.That(PowerRing.EtaStatus(hasStorage: false, battery_kW: 0, timeToFullOrEmpty_s: null),
            Is.EqualTo("No battery"));
        Assert.That(PowerRing.TooltipFor(Colony(100, 100, 0, 0), PowerRingStyle.Eta), Does.Contain("No battery"));

        Assert.That(PowerRing.EtaStatus(hasStorage: true, battery_kW: 0, timeToFullOrEmpty_s: 7200),
            Is.EqualTo("Balanced"));
        string idle = PowerRing.TooltipFor(Colony(100, 100, 1000, 0.42, battery: 0, time_s: 7200), PowerRingStyle.Eta);
        Assert.That(idle, Does.Contain("Balanced"));
        Assert.That(idle, Does.Not.Contain("Full in"));

        Assert.That(PowerRing.EtaStatus(hasStorage: true, battery_kW: 8, timeToFullOrEmpty_s: null),
            Is.EqualTo("Full"));
        Assert.That(PowerRing.EtaStatus(hasStorage: true, battery_kW: -8, timeToFullOrEmpty_s: null),
            Is.EqualTo("Empty"));
        Assert.That(PowerRing.EtaStatus(hasStorage: true, battery_kW: 8, timeToFullOrEmpty_s: 7200),
            Is.EqualTo("Full in 2 h"));
        Assert.That(PowerRing.EtaStatus(hasStorage: true, battery_kW: -8, timeToFullOrEmpty_s: 7 * 86400),
            Is.EqualTo("Empty in 7 d"));
    }

    [Test]
    public void TooltipFor_BothStyles_EndWithTheSameClickHint_OnShipsToo()
    {
        var ship = new ShipPowerView(200, 80, 420, 1000, true)
        {
            AuxDemand_kW = 20,
            AuxServed_kW = 20,
            StoredFraction = 0.42,
            Battery_kW = 8,
            TimeToFullOrEmpty_s = 2 * 3600,
        };
        string head = PowerRing.TooltipFor(ship, PowerRingStyle.Headroom);
        string eta = PowerRing.TooltipFor(ship, PowerRingStyle.Eta);
        Assert.That(head, Does.EndWith(PowerRing.ClickHint));
        Assert.That(eta, Does.EndWith(PowerRing.ClickHint));
        Assert.That(head, Does.Contain("Delivered"));
        Assert.That(eta, Does.Contain("Delivered"));
        Assert.That(head, Does.Contain(PowerRing.HeadroomScaleWords));
        Assert.That(eta, Does.Contain(PowerRing.EtaScaleWords));
        Assert.That(eta, Does.Contain("Full in 2 h"));
    }

    static ColonyPowerView Colony(double demand, double delivered, double storeMax, double fraction,
        double battery = 0, double? time_s = null)
        => new ColonyPowerView("electricity", demand, 80, delivered, 0.92, storeMax, 0, 0,
            Array.Empty<ColonyPowerConsumerRow>(), Array.Empty<ColonyPowerPlantRow>(),
            Array.Empty<ColonyPowerTierRow>(), Array.Empty<ColonyPowerFuelRow>())
        {
            StoredFraction = fraction,
            Battery_kW = battery,
            TimeToFullOrEmpty_s = time_s,
            HasDispatched = true,
        };
}
