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

    /// <summary>A body is unsurveyed when it has a geo-survey and that survey is not complete. Stars and unsurveyable bodies are not unsurveyed.</summary>
    public static bool IsUnsurveyed(bool hasGeoSurvey, bool isSurveyComplete)
        => hasGeoSurvey && !isSurveyComplete;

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
    public static string FormatCell(TransferWindowEstimate? row)
    {
        if (row == null)
            return NotApplicableText;
        return row.Status switch
        {
            TransferWindowStatus.AnyTime => AnyTimeText,
            TransferWindowStatus.NotApplicable => NotApplicableText,
            _ => FormatWindow(row),
        };
    }

    /// <summary>Reason for the tooltip. Empty when there is no row or no reason.</summary>
    public static string Tooltip(TransferWindowEstimate? row)
        => row?.Reason ?? "";

    /// <summary>Unsurveyed targets hide the estimate (a dash, no tooltip) so window data is not revealed.</summary>
    public static string FormatCell(TransferWindowEstimate? row, bool unsurveyed)
        => unsurveyed ? NotApplicableText : FormatCell(row);

    public static string Tooltip(TransferWindowEstimate? row, bool unsurveyed)
        => unsurveyed ? "" : Tooltip(row);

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

    static string FormatWindow(TransferWindowEstimate row)
    {
        if (row.TimeToWindow is { } wait)
            return FormatDuration(wait);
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
