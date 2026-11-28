using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>Formatting, row matching, and refetch decisions for the System window transfer-window column. No ImGui.</summary>
public static class TransferWindowUi
{
    public const string AnyTimeText = "now";
    public const string NotApplicableText = "-";
    public const string DefaultOriginLabel = "First colony";

    /// <summary>True when the estimate exists and <see cref="TransferWindowEstimate.Surveyed"/> is false.</summary>
    public static bool IsUnsurveyed(TransferWindowEstimate? row)
        => row is { Surveyed: false };

    public static TransferWindowEstimate? RowFor(TransferWindowTable? table, int targetId)
    {
        if (table?.Targets == null)
            return null;
        foreach (var row in table.Targets)
        {
            if (row != null && row.TargetId == targetId)
                return row;
        }
        return null;
    }

    /// <summary>
    /// Cell text for a target. AnyTime is "now", NotApplicable (or no row) is a dash.
    /// A window row shows <see cref="TransferWindowEstimate.TimeToWindow"/> when it is set,
    /// otherwise <see cref="TransferWindowEstimate.WindowAt"/> plus Δv.
    /// </summary>
    /// <summary>
    /// Cell text for a target. Unsurveyed rows (<see cref="TransferWindowEstimate.Surveyed"/> false) and
    /// missing rows are a dash. AnyTime is "now". A window row shows <see cref="TransferWindowEstimate.TimeToWindow"/>
    /// (counted down from <paramref name="asOf"/> to <paramref name="now"/> when both are set, clamped at "now"),
    /// otherwise <see cref="TransferWindowEstimate.WindowAt"/> plus Δv.
    /// </summary>
    public static string FormatCell(TransferWindowEstimate? row, DateTime? asOf = null, DateTime? now = null)
    {
        if (row == null || IsUnsurveyed(row))
            return NotApplicableText;
        return row.Status switch
        {
            TransferWindowStatus.AnyTime => AnyTimeText,
            TransferWindowStatus.NotApplicable => NotApplicableText,
            _ => FormatWindow(row, asOf, now),
        };
    }

    /// <summary>Reason for the tooltip. Empty when there is no row, the target is unsurveyed, or there is no reason.</summary>
    public static string Tooltip(TransferWindowEstimate? row)
        => IsUnsurveyed(row) ? "" : row?.Reason ?? "";

    /// <summary>
    /// Remaining wait from a cached table: <see cref="TransferWindowEstimate.TimeToWindow"/> minus
    /// (<paramref name="now"/> - <paramref name="asOf"/>), clamped at zero. When as-of or now is omitted, the stored wait is used as-is.
    /// </summary>
    public static TimeSpan? TimeRemaining(TransferWindowEstimate? row, DateTime? asOf = null, DateTime? now = null)
    {
        if (row?.TimeToWindow is not { } wait)
            return row?.TimeToWindow;
        if (asOf is { } origin && now is { } at)
        {
            var remaining = wait - (at - origin);
            return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
        }
        return wait;
    }

    /// <summary>Fetch on first open, when the system or requested origin changes, or when Refresh is pressed — never every frame.</summary>
    public static bool ShouldRefetch(
        string? cachedSystemId,
        int? cachedOriginRequest,
        bool hasCache,
        string? currentSystemId,
        int? currentOriginRequest,
        bool windowJustOpened,
        bool refreshPressed)
    {
        if (refreshPressed || windowJustOpened)
            return true;
        if (!hasCache)
            return true;
        if (!string.Equals(cachedSystemId, currentSystemId, StringComparison.Ordinal))
            return true;
        if (cachedOriginRequest != currentOriginRequest)
            return true;
        return false;
    }

    /// <summary>Drop a requested origin that is not in the current system so the picker falls back to the default (null).</summary>
    public static int? CoerceOrigin(int? requestedOriginId, IReadOnlyCollection<int>? bodyIds)
    {
        if (requestedOriginId is not { } id)
            return null;
        if (bodyIds == null || !Contains(bodyIds, id))
            return null;
        return id;
    }

    /// <summary>Which body the table actually used, from <see cref="TransferWindowTable.OriginId"/>.</summary>
    public static string OriginCaption(TransferWindowTable? table, Func<int, string?>? nameOf)
    {
        if (table == null)
            return NotApplicableText;
        if (table.OriginId <= 0)
            return string.IsNullOrEmpty(table.Reason) ? NotApplicableText : table.Reason;
        string? name = nameOf?.Invoke(table.OriginId);
        return string.IsNullOrEmpty(name) ? "body " + table.OriginId : name;
    }

    public static string FormatDuration(TimeSpan time)
    {
        if (time < TimeSpan.Zero)
            time = TimeSpan.Zero;
        if (time.TotalDays >= 365)
        {
            int years = (int)(time.TotalDays / 365);
            int days = (int)(time.TotalDays - years * 365);
            return days > 0 ? years + "y " + days + "d" : years + "y";
        }
        if (time.TotalDays >= 1)
            return ((int)time.TotalDays) + "d " + time.Hours + "h";
        if (time.TotalHours >= 1)
            return ((int)time.TotalHours) + "h " + time.Minutes + "m";
        if (time.TotalMinutes >= 1)
            return ((int)time.TotalMinutes) + "m";
        return ((int)time.TotalSeconds) + "s";
    }

    static string FormatWindow(TransferWindowEstimate row, DateTime? asOf, DateTime? now)
    {
        if (TimeRemaining(row, asOf, now) is { } wait)
            return asOf != null && now != null && wait <= TimeSpan.Zero ? AnyTimeText : FormatDuration(wait);
        if (row.WindowAt is { } at)
        {
            string date = DateDisplay.FormatDate(at);
            return row.DeltaV is { } dv ? date + "  " + Stringify.Velocity(dv) : date;
        }
        return row.DeltaV is { } onlyDv ? Stringify.Velocity(onlyDv) : NotApplicableText;
    }

    static bool Contains(IReadOnlyCollection<int> ids, int id)
    {
        foreach (var item in ids)
        {
            if (item == id)
                return true;
        }
        return false;
    }
}
