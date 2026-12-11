using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>Charge-level mapping for the slim battery bar under the power rings.</summary>
[TestFixture]
public class PowerStorageTests
{
    [Test]
    public void HasStorage_IsOnlyTrueWithAPositiveCapacity()
    {
        Assert.That(PowerStorage.HasStorage(10_000), Is.True);
        Assert.That(PowerStorage.HasStorage(0), Is.False);
        Assert.That(PowerStorage.HasStorage(-1), Is.False);
        Assert.That(PowerStorage.HasStorage(double.NaN), Is.False);
        Assert.That(PowerStorage.HasStorage(double.PositiveInfinity), Is.False);
        Assert.That(PowerStorage.HasStorage(Colony(0, 0, 0)), Is.False);
        Assert.That(PowerStorage.HasStorage(Colony(0.5, 1000, 0)), Is.True);
        Assert.That(PowerStorage.HasStorage(Ship(0, 0, 0)), Is.False);
        Assert.That(PowerStorage.HasStorage(Ship(400, 1000, 0)), Is.True);
    }

    [Test]
    public void Fill_IsStoredOverCapacity_Clamped_AndEmptyWithoutAStore()
    {
        Assert.That(PowerStorage.Fill(0.42, 1000), Is.EqualTo(0.42).Within(1e-12));
        Assert.That(PowerStorage.Fill(0, 1000), Is.EqualTo(0));
        Assert.That(PowerStorage.Fill(1, 1000), Is.EqualTo(1));
        Assert.That(PowerStorage.Fill(1.5, 1000), Is.EqualTo(1));
        Assert.That(PowerStorage.Fill(-0.2, 1000), Is.EqualTo(0));
        Assert.That(PowerStorage.Fill(0.42, 0), Is.EqualTo(0), "no store means no bar, even if a stale fraction lingers");
        Assert.That(PowerStorage.Fill(double.NaN, 1000), Is.EqualTo(0));
        Assert.That(PowerStorage.Fill(Colony(0.42, 1000, 0)), Is.EqualTo(0.42).Within(1e-12));
        Assert.That(PowerStorage.Fill(Ship(420, 1000, 0)), Is.EqualTo(0.42).Within(1e-12));
    }

    [Test]
    public void Words_ReportsPercentEnergyAndChargeState()
    {
        // 420 kJ of 1000 kJ: Stringify.Energy stays in kJ below its 100,000 kJ MJ step.
        Assert.That(PowerStorage.Words(420, 1000, 0), Is.EqualTo("Storage 42% (420 kJ)"));
        Assert.That(PowerStorage.Words(420, 1000, 5), Is.EqualTo("Storage 42% (420 kJ), charging at 5 KW"));
        Assert.That(PowerStorage.Words(420, 1000, -5), Is.EqualTo("Storage 42% (420 kJ), discharging at 5 KW"));
        Assert.That(PowerStorage.Words(420, 1000, 1e-9), Is.EqualTo("Storage 42% (420 kJ)"), "a numerical whisper is still idle");
        Assert.That(PowerStorage.Words(420, 1000, 5, estimate: true), Is.EqualTo("Storage 42% (420 kJ), charging at 5 KW, estimate"));
        Assert.That(PowerStorage.Words(1000, 1000, 0), Is.EqualTo("Storage 100% (1000 kJ), full"));
        Assert.That(PowerStorage.Words(420, 1000, 5, timeToFullOrEmpty_s: 7200),
            Is.EqualTo("Storage 42% (420 kJ), charging at 5 KW, full in 2 h"));
        Assert.That(PowerStorage.Words(0, 0, 5), Is.Null);
        Assert.That(PowerStorage.Words(double.NaN, 1000, 0), Is.EqualTo("Storage 0% (0 J)"));
    }

    [Test]
    public void Words_ColonyUsesFractionTimesCapacity_AndMarksAnEstimateBeforeTheFirstPass()
    {
        var charged = Colony(0.42, 1000, 3, hasDispatched: true);
        Assert.That(PowerStorage.Words(charged), Is.EqualTo("Storage 42% (420 kJ), charging at 3 KW"));
        var pending = Colony(0.42, 1000, 0, hasDispatched: false);
        Assert.That(PowerStorage.Words(pending), Is.EqualTo("Storage 42% (420 kJ), estimate"));
        Assert.That(PowerStorage.Words(Colony(0, 0, 0)), Is.Null);
    }

    [Test]
    public void Words_ShipUsesStored_kJ()
    {
        Assert.That(PowerStorage.Words(Ship(420, 1000, -2)), Is.EqualTo("Storage 42% (420 kJ), discharging at 2 KW"));
    }

    [Test]
    public void Words_KeepsThePercentSignAsPlainText()
    {
        string words = PowerStorage.Words(420, 1000, 5)!;
        Assert.That(words, Does.Contain("%"));
        Assert.That(words, Does.Not.Contain("{"));
    }

    [Test]
    public void TooltipFor_AppendsTheStorageLine_OnColonyAndShip()
    {
        var colony = Colony(0.42, 1000, 3, hasDispatched: true) with { Demand_kW = 100, Generation_kW = 200, Delivered_kW = 100 };
        string colonyTip = PowerRing.TooltipFor(colony, PowerRingStyle.Headroom);
        Assert.That(colonyTip, Does.Contain("Delivered"));
        Assert.That(colonyTip, Does.Contain("+100% headroom"));
        Assert.That(colonyTip, Does.Contain("Storage 42% (420 kJ), charging at 3 KW"));

        var ship = Ship(420, 1000, 0) with { AuxDemand_kW = 20, AuxServed_kW = 20 };
        // Generation 200, warp 80, aux 20: fully served, +100% headroom.
        string shipTip = PowerRing.TooltipFor(ship, PowerRingStyle.Headroom);
        Assert.That(shipTip, Does.Contain("Delivered"));
        Assert.That(shipTip, Does.Contain("+100% headroom"));
        Assert.That(shipTip, Does.Contain("Storage 42% (420 kJ)"));
        Assert.That(PowerRing.TooltipFor(Ship(0, 0, 0) with { AuxDemand_kW = 20, AuxServed_kW = 20 }, PowerRingStyle.Headroom),
            Does.Not.Contain("Storage"));
    }

    [Test]
    public void ExtraWidth_IsZeroWithoutAStore()
    {
        Assert.That(PowerStorage.ExtraWidth(false), Is.EqualTo(0));
        Assert.That(PowerStorage.ExtraWidth(true), Is.GreaterThan(PowerStorage.BarThickness));
    }

    [Test]
    public void BarAndNub_AreWideEnoughToReadAtCardSize()
    {
        // The original 3.5 px sliver made a 2 px nub that disappeared at radius 22.
        Assert.That(PowerStorage.BarThickness, Is.GreaterThanOrEqualTo(6.5f));
        Assert.That(PowerStorage.NubWidth, Is.LessThan(PowerStorage.BarThickness), "a narrower nub leaves a visible shoulder");
        Assert.That(PowerStorage.NubWidth, Is.GreaterThanOrEqualTo(PowerStorage.MinNubWidth));
        Assert.That(PowerStorage.NubHeight, Is.GreaterThanOrEqualTo(1.5f).And.LessThanOrEqualTo(2.5f),
            "the nub only needs to be tall enough to see; the shoulder does the rest");
        Assert.That(PowerStorage.ExtraWidth(true),
            Is.EqualTo(PowerStorage.BarGap + PowerStorage.BarThickness + PowerStorage.OutlineThickness * 2f + 2f));
    }

    static ColonyPowerView Colony(double fraction, double storeMax, double battery_kW, bool hasDispatched = true)
        => new ColonyPowerView("electricity", 100, 100, 100, 0.92, storeMax, 0, 0,
            Array.Empty<ColonyPowerConsumerRow>(), Array.Empty<ColonyPowerPlantRow>(),
            Array.Empty<ColonyPowerTierRow>(), Array.Empty<ColonyPowerFuelRow>())
        {
            StoredFraction = fraction,
            Battery_kW = battery_kW,
            HasDispatched = hasDispatched,
        };

    static ShipPowerView Ship(double stored, double storeMax, double battery_kW)
        => new ShipPowerView(200, 80, stored, storeMax, true)
        {
            StoredFraction = storeMax > 0 ? stored / storeMax : 0,
            Battery_kW = battery_kW,
        };
}
