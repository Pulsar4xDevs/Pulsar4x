using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.DataStructures;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>Missile designer fuze input: clamping, unusable values, and the payload trigger that actually flies. No ImGui.</summary>
[TestFixture]
public class MissileFuzeCheckTests
{
    static readonly TriggerTypes[] Contact = { TriggerTypes.Contact };
    static readonly TriggerTypes[] Prox = { TriggerTypes.Prox };
    static readonly TriggerTypes[] Timer = { TriggerTypes.Timer };

    [Test]
    public void ContactOnAContactPayload_IsClean()
    {
        var result = MissileFuzeCheck.Validate(MissileFuzeSettings.Default, Contact);
        Assert.That(result.Messages, Is.Empty);
        Assert.That(result.Settings, Is.EqualTo(MissileFuzeSettings.Default));
    }

    [Test]
    public void ProximityStandoff_OutOfRange_IsClampedWithAWarning()
    {
        var low = MissileFuzeCheck.Validate(new MissileFuzeSettings(MissileFuzeMode.Proximity, 0.2, 10), Prox);
        Assert.That(low.Settings.StandoffRange_m, Is.EqualTo(MissileFuzeCheck.MinStandoff_m));
        Assert.That(low.HasWarning && !low.HasError);

        var high = MissileFuzeCheck.Validate(new MissileFuzeSettings(MissileFuzeMode.Proximity, 1e9, 10), Prox);
        Assert.That(high.Settings.StandoffRange_m, Is.EqualTo(MissileFuzeCheck.MaxStandoff_m));
    }

    [Test]
    public void ProximityStandoff_NotANumber_IsAnErrorAndResetToTheEngineRadius()
    {
        var result = MissileFuzeCheck.Validate(new MissileFuzeSettings(MissileFuzeMode.Proximity, double.NaN, 10), Prox);
        Assert.That(result.HasError);
        Assert.That(result.Settings.StandoffRange_m, Is.EqualTo(MissileGuidanceDB.DefaultProximityRadius_m));
    }

    [Test]
    public void TimerDelay_IsClamped_AndInfinityIsAnError()
    {
        var neg = MissileFuzeCheck.Validate(new MissileFuzeSettings(MissileFuzeMode.Timer, 50, -3), Timer);
        Assert.That(neg.Settings.Delay_s, Is.EqualTo(MissileFuzeCheck.MinDelay_s));
        Assert.That(neg.HasWarning && !neg.HasError);

        var inf = MissileFuzeCheck.Validate(new MissileFuzeSettings(MissileFuzeMode.Timer, 50, double.PositiveInfinity), Timer);
        Assert.That(inf.HasError);
        Assert.That(double.IsFinite(inf.Settings.Delay_s));
    }

    [Test]
    public void ValuesNotUsedByTheMode_AreClampedQuietly()
    {
        var result = MissileFuzeCheck.Validate(new MissileFuzeSettings(MissileFuzeMode.Contact, double.NaN, -1), Contact);
        Assert.That(result.Messages, Is.Empty);
        Assert.That(result.Settings.StandoffRange_m, Is.EqualTo(MissileGuidanceDB.DefaultProximityRadius_m));
        Assert.That(result.Settings.Delay_s, Is.EqualTo(MissileFuzeCheck.MinDelay_s));
    }

    [Test]
    public void ModeDifferentFromThePayloadTrigger_IsFlagged()
    {
        var result = MissileFuzeCheck.Validate(new MissileFuzeSettings(MissileFuzeMode.Proximity, 50, 10), Contact);
        Assert.That(result.HasWarning);
        Assert.That(result.Messages.Any(m => m.Text.Contains("Contact trigger")));
    }

    [Test]
    public void NoWarhead_AndDepthTrigger_AreWarnings()
    {
        Assert.That(MissileFuzeCheck.Validate(MissileFuzeSettings.Default, Array.Empty<TriggerTypes>()).HasWarning);
        var depth = MissileFuzeCheck.Validate(MissileFuzeSettings.Default, new[] { TriggerTypes.Depth });
        Assert.That(depth.Messages.Any(m => m.Level == FuzeMessageLevel.Warning && m.Text.Contains("Depth")));
    }

    [Test]
    public void StandoffAndDelay_ThatTheEngineDoesNotUseYet_GetAnInfoLine()
    {
        var prox = MissileFuzeCheck.Validate(new MissileFuzeSettings(MissileFuzeMode.Proximity, 120, 10), Prox);
        Assert.That(prox.Messages.Single().Level, Is.EqualTo(FuzeMessageLevel.Info));
        var timer = MissileFuzeCheck.Validate(new MissileFuzeSettings(MissileFuzeMode.Timer, 50, 30), Timer);
        Assert.That(timer.Messages.Single().Level, Is.EqualTo(FuzeMessageLevel.Info));
    }

    [Test]
    public void UnknownMode_IsAnErrorAndBecomesContact()
    {
        var result = MissileFuzeCheck.Validate(new MissileFuzeSettings((MissileFuzeMode)99, 50, 10), Contact);
        Assert.That(result.HasError);
        Assert.That(result.Settings.Mode, Is.EqualTo(MissileFuzeMode.Contact));
    }

    [Test]
    public void TriggerMapping_RoundTrips()
    {
        foreach (var mode in Enum.GetValues<MissileFuzeMode>())
            Assert.That(MissileFuzeCheck.FromTrigger(MissileFuzeCheck.ToTrigger(mode)), Is.EqualTo(mode));
        Assert.That(MissileFuzeCheck.FromTrigger(TriggerTypes.Depth), Is.Null);
    }
}
