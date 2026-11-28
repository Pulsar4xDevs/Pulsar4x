using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface;

namespace Pulsar4X.Tests;

/// <summary>Pure Wait-picker validation and conversion. No ImGui and no game.</summary>
[TestFixture]
public class WaitOrderUiTests
{
    static readonly DateTime Now = new(2100, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    public void DefaultUntil_IsOneDayAfterTheGameDate()
    {
        Assert.That(WaitOrderUi.DefaultUntil(Now), Is.EqualTo(Now.AddDays(1)));
    }

    [Test]
    public void TryMakeDate_AcceptsARealDate_AndRejectsAnInvalidOne()
    {
        Assert.That(WaitOrderUi.TryMakeDate(2100, 6, 15, 8, out var until, out var error), Is.True);
        Assert.That(until, Is.EqualTo(new DateTime(2100, 6, 15, 8, 0, 0)));
        Assert.That(error, Is.Null);

        Assert.That(WaitOrderUi.TryMakeDate(2100, 2, 31, 0, out until, out error), Is.False);
        Assert.That(until, Is.EqualTo(default(DateTime)));
        Assert.That(error, Is.EqualTo("That is not a valid date."));
    }

    [Test]
    public void ValidateUntil_RequiresADateAfterNow()
    {
        Assert.That(WaitOrderUi.ValidateUntil(Now, default), Is.EqualTo("Enter a date."));
        Assert.That(WaitOrderUi.ValidateUntil(Now, Now), Is.EqualTo("The wait must be after the current game date."));
        Assert.That(WaitOrderUi.ValidateUntil(Now, Now.AddHours(-1)), Is.EqualTo("The wait must be after the current game date."));
        Assert.That(WaitOrderUi.ValidateUntil(Now, Now.AddDays(1)), Is.Null);
    }

    [Test]
    public void DurationSeconds_ConvertsUnits_AndRejectsNonPositive()
    {
        Assert.That(WaitOrderUi.DurationSeconds(2, WaitDurationUnit.Hours), Is.EqualTo(7200.0).Within(1e-9));
        Assert.That(WaitOrderUi.DurationSeconds(1, WaitDurationUnit.Days), Is.EqualTo(86400.0).Within(1e-9));
        Assert.That(WaitOrderUi.DurationSeconds(1, WaitDurationUnit.Weeks), Is.EqualTo(604800.0).Within(1e-9));
        Assert.That(WaitOrderUi.DurationSeconds(0, WaitDurationUnit.Days), Is.Null);
        Assert.That(WaitOrderUi.DurationSeconds(-3, WaitDurationUnit.Hours), Is.Null);
        Assert.That(WaitOrderUi.DurationSeconds(double.NaN, WaitDurationUnit.Days), Is.Null);
        Assert.That(WaitOrderUi.ValidateDuration(0, WaitDurationUnit.Days), Is.EqualTo("Enter a duration greater than zero."));
        Assert.That(WaitOrderUi.ValidateDuration(1.5, WaitDurationUnit.Hours), Is.Null);
    }

    [Test]
    public void ValidateStock_RequiresColonyItemAndPositiveUnits()
    {
        Assert.That(WaitOrderUi.ValidateStock(0, 7, 5), Is.EqualTo("Choose a colony."));
        Assert.That(WaitOrderUi.ValidateStock(-1, 7, 5), Is.EqualTo("Choose a colony."));
        Assert.That(WaitOrderUi.ValidateStock(3, 0, 5), Is.EqualTo("Choose an item."));
        Assert.That(WaitOrderUi.ValidateStock(3, 7, 0), Is.EqualTo("Enter a quantity greater than zero."));
        Assert.That(WaitOrderUi.ValidateStock(3, 7, -2), Is.EqualTo("Enter a quantity greater than zero."));
        Assert.That(WaitOrderUi.ValidateStock(3, 7, 5), Is.Null);
    }

    [Test]
    public void OrderLabel_UsesStatusTextWhileWaiting_OtherwiseTheName()
    {
        var waiting = new OrderSnapshot("Wait", true, false, "until stock")
        {
            IsWaiting = true,
            StatusText = "Waiting for stock: Stainless Steel in production",
        };
        Assert.That(WaitOrderUi.OrderLabel(waiting), Is.EqualTo("Waiting for stock: Stainless Steel in production"));

        var bareWait = new OrderSnapshot("Wait", true, false)
        {
            IsWaiting = true,
            StatusText = "",
        };
        Assert.That(WaitOrderUi.OrderLabel(bareWait), Is.EqualTo("Wait"));

        var burn = new OrderSnapshot("Burn", true, false, "prograde")
        {
            IsWaiting = false,
            StatusText = "should not show",
        };
        Assert.That(WaitOrderUi.OrderLabel(burn), Is.EqualTo("Burn"));
    }

    [Test]
    public void OrderLabel_NullOrEmptyName_ReturnsANonNullCaption()
    {
        // Starship I's queued CargoTransferOrder loads with a null Name (get-only
        // auto-property; JSON skips the "Cargo Transfer" initializer).
        var unnamed = new OrderSnapshot(null!, false, false, "With Earth HQ. Waiting to start");
        Assert.That(WaitOrderUi.OrderLabel(unnamed), Is.EqualTo("Order"));

        var blank = new OrderSnapshot("", false, false);
        Assert.That(WaitOrderUi.OrderLabel(blank), Is.EqualTo("Order"));

        var waitingNoText = new OrderSnapshot(null!, true, false)
        {
            IsWaiting = true,
            StatusText = null!,
        };
        Assert.That(WaitOrderUi.OrderLabel(waitingNoText), Is.EqualTo("Order"));
    }
}
