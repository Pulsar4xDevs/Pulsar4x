using System;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface;

public enum WaitDurationUnit
{
    Hours,
    Days,
    Weeks,
}

public enum WaitIssueKind
{
    UntilDate,
    ForDuration,
    ForStock,
}

/// <summary>
/// Pure validation and conversion for the FleetWindow Wait picker and waiting-row captions.
/// </summary>
public static class WaitOrderUi
{
    public static readonly string[] DurationUnitLabels = { "Hours", "Days", "Weeks" };

    public const int DefaultUntilOffsetDays = 1;
    public const double DefaultDurationAmount = 1;
    public const WaitDurationUnit DefaultDurationUnit = WaitDurationUnit.Days;

    public static DateTime DefaultUntil(DateTime gameNow)
        => gameNow + TimeSpan.FromDays(DefaultUntilOffsetDays);

    public static bool TryMakeDate(int year, int month, int day, int hour, out DateTime until, out string? error)
    {
        until = default;
        try
        {
            until = new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Unspecified);
            error = null;
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            error = "That is not a valid date.";
            return false;
        }
    }

    public static string? ValidateUntil(DateTime gameNow, DateTime until)
    {
        if (until == default)
            return "Enter a date.";
        if (until <= gameNow)
            return "The wait must be after the current game date.";
        return null;
    }

    public static double? DurationSeconds(double amount, WaitDurationUnit unit)
    {
        if (!double.IsFinite(amount) || amount <= 0)
            return null;
        double seconds = unit switch
        {
            WaitDurationUnit.Hours => amount * 3600.0,
            WaitDurationUnit.Days => amount * 86400.0,
            WaitDurationUnit.Weeks => amount * 86400.0 * 7.0,
            _ => double.NaN,
        };
        if (!double.IsFinite(seconds) || seconds <= 0)
            return null;
        return seconds;
    }

    public static string? ValidateDuration(double amount, WaitDurationUnit unit)
    {
        if (DurationSeconds(amount, unit) is null)
            return "Enter a duration greater than zero.";
        return null;
    }

    public static string? ValidateStock(int colonyId, int itemId, long units)
    {
        if (colonyId <= 0)
            return "Choose a colony.";
        if (itemId <= 0)
            return "Choose an item.";
        if (units <= 0)
            return "Enter a quantity greater than zero.";
        return null;
    }

    /// <summary>
    /// The row caption: the engine's waiting status when present, otherwise the order name.
    /// Never null or empty, so it is safe to pass to ImGui.Text / TextUnformatted.
    /// A loaded get-only Name auto-property can come back null from JSON (initializers
    /// are skipped); a null format string aborts native ImGui with no managed stack.
    /// </summary>
    public static string OrderLabel(OrderSnapshot order)
    {
        if (order.IsWaiting && !string.IsNullOrWhiteSpace(order.StatusText))
            return order.StatusText;
        if (!string.IsNullOrWhiteSpace(order.Name))
            return order.Name;
        return "Order";
    }
}
