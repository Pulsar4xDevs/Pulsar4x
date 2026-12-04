using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>
/// Log-scale mapping for the charge-time half-rings: 18 h is a full half, a week a quarter-circle,
/// a month a thin slice. Idle, no store, and a missing time stay empty.
/// </summary>
[TestFixture]
public class PowerEtaTests
{
    const double Hour = 3600;
    const double Day = 24 * Hour;

    [Test]
    public void Anchors_MatchTheDocumentedScale()
    {
        Assert.That(PowerEta.FullHalfSeconds, Is.EqualTo(18 * Hour).Within(1e-9));
        Assert.That(PowerEta.QuarterCircleSeconds, Is.EqualTo(7 * Day).Within(1e-9));
        Assert.That(PowerEta.EmptyArcSeconds,
            Is.EqualTo(PowerEta.QuarterCircleSeconds * PowerEta.QuarterCircleSeconds / PowerEta.FullHalfSeconds).Within(1e-9));
        Assert.That(PowerEta.EmptyArcSeconds / Day, Is.EqualTo(65.333333).Within(1e-5), "T_zero is week² / 18 h, about 65.33 days");
    }

    [Test]
    public void ArcFill_HitsThePlayAnchors()
    {
        Assert.That(PowerEta.ArcFill(PowerEta.FullHalfSeconds), Is.EqualTo(1).Within(1e-12), "18 h is a full half");
        Assert.That(PowerEta.ArcFill(Day), Is.EqualTo(0.93).Within(0.02), "about a day is a nearly full half");
        Assert.That(PowerEta.ArcFill(PowerEta.QuarterCircleSeconds), Is.EqualTo(0.5).Within(1e-12), "a week is a quarter-circle");
        Assert.That(PowerEta.ArcFill(30 * Day), Is.EqualTo(0.17).Within(0.03), "a month is a thin slice");
        Assert.That(PowerEta.ArcFill(PowerEta.EmptyArcSeconds), Is.EqualTo(0).Within(1e-12));
    }

    [Test]
    public void ArcFill_ClampsFastAndSlowTimes_AndTreatsMissingTimeAsEmpty()
    {
        Assert.That(PowerEta.ArcFill(Hour), Is.EqualTo(1), "faster than 18 h still reads as a full half");
        Assert.That(PowerEta.ArcFill(1), Is.EqualTo(1));
        Assert.That(PowerEta.ArcFill(120 * Day), Is.EqualTo(0), "slower than T_zero collapses to empty");
        Assert.That(PowerEta.ArcFill(null), Is.EqualTo(0));
        Assert.That(PowerEta.ArcFill(0), Is.EqualTo(0), "already full or empty (no remaining time)");
        Assert.That(PowerEta.ArcFill(-10), Is.EqualTo(0));
        Assert.That(PowerEta.ArcFill(double.NaN), Is.EqualTo(0));
        Assert.That(PowerEta.ArcFill(double.PositiveInfinity), Is.EqualTo(0));
    }

    [Test]
    public void ArcFill_IsStrictlyDecreasingInTheOpenInterval()
    {
        double a = PowerEta.ArcFill(PowerEta.FullHalfSeconds + 1);
        double b = PowerEta.ArcFill(Day);
        double c = PowerEta.ArcFill(PowerEta.QuarterCircleSeconds);
        double d = PowerEta.ArcFill(30 * Day);
        Assert.That(a, Is.GreaterThan(b));
        Assert.That(b, Is.GreaterThan(c));
        Assert.That(c, Is.GreaterThan(d));
        Assert.That(a, Is.LessThan(1));
        Assert.That(d, Is.GreaterThan(0));
    }

    [Test]
    public void FlowOf_UsesTheSameWhisperThresholdAsStorageWords()
    {
        Assert.That(PowerEta.FlowOf(8), Is.EqualTo(PowerEta.Flow.Charging));
        Assert.That(PowerEta.FlowOf(-8), Is.EqualTo(PowerEta.Flow.Discharging));
        Assert.That(PowerEta.FlowOf(0), Is.EqualTo(PowerEta.Flow.Idle));
        Assert.That(PowerEta.FlowOf(1e-9), Is.EqualTo(PowerEta.Flow.Idle), "a numerical whisper is still idle");
        Assert.That(PowerEta.FlowOf(-1e-9), Is.EqualTo(PowerEta.Flow.Idle));
        Assert.That(PowerEta.FlowOf(double.NaN), Is.EqualTo(PowerEta.Flow.Idle));
    }

    [Test]
    public void For_NoStoreOrIdle_IsAnEmptyIdlePair()
    {
        Assert.That(PowerEta.For(hasStorage: false, battery_kW: 8, timeToFullOrEmpty_s: Hour),
            Is.EqualTo((PowerEta.Flow.Idle, 0.0)));
        Assert.That(PowerEta.For(hasStorage: true, battery_kW: 0, timeToFullOrEmpty_s: Hour),
            Is.EqualTo((PowerEta.Flow.Idle, 0.0)), "balanced: empty tracks even if a stale time lingers");
        Assert.That(PowerEta.For(hasStorage: true, battery_kW: 8, timeToFullOrEmpty_s: null),
            Is.EqualTo((PowerEta.Flow.Charging, 0.0)), "charging but already full (no remaining time) stays an empty right half");
        Assert.That(PowerEta.For(hasStorage: true, battery_kW: -8, timeToFullOrEmpty_s: null),
            Is.EqualTo((PowerEta.Flow.Discharging, 0.0)), "discharging but already empty stays an empty left half");
    }

    [Test]
    public void For_ColonyAndShipViews_PassThroughRateAndTime()
    {
        var charging = Colony(storeMax: 1000, battery: 8, time_s: Day);
        Assert.That(PowerEta.For(charging).Flow, Is.EqualTo(PowerEta.Flow.Charging));
        Assert.That(PowerEta.For(charging).Fill, Is.EqualTo(PowerEta.ArcFill(Day)));

        var discharging = Ship(storeMax: 1000, battery: -8, time_s: 7 * Day);
        Assert.That(PowerEta.For(discharging).Flow, Is.EqualTo(PowerEta.Flow.Discharging));
        Assert.That(PowerEta.For(discharging).Fill, Is.EqualTo(0.5).Within(1e-12));

        var noStore = Colony(storeMax: 0, battery: 8, time_s: Hour);
        Assert.That(PowerEta.For(noStore), Is.EqualTo((PowerEta.Flow.Idle, 0.0)));
    }

    static ColonyPowerView Colony(double storeMax, double battery, double? time_s)
        => new ColonyPowerView("electricity", 100, 100, 100, 0.92, storeMax, 0, 0,
            Array.Empty<ColonyPowerConsumerRow>(), Array.Empty<ColonyPowerPlantRow>(),
            Array.Empty<ColonyPowerTierRow>(), Array.Empty<ColonyPowerFuelRow>())
        {
            StoredFraction = storeMax > 0 ? 0.42 : 0,
            Battery_kW = battery,
            TimeToFullOrEmpty_s = time_s,
            HasDispatched = true,
        };

    static ShipPowerView Ship(double storeMax, double battery, double? time_s)
        => new ShipPowerView(200, 80, storeMax > 0 ? 420 : 0, storeMax, true)
        {
            StoredFraction = storeMax > 0 ? 0.42 : 0,
            Battery_kW = battery,
            TimeToFullOrEmpty_s = time_s,
        };
}
