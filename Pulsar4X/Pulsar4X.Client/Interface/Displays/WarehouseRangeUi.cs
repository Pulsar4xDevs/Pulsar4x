using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// The four warehouse-slider handles. Market is a left/right range (buy … sell) and industry is a
/// left/right range (make … recycle). Each row keeps only its own order (buy &lt;= sell, make &lt;= recycle);
/// the two ranges are independent of each other.
/// </summary>
public enum WarehouseHandle
{
    MarketMin,
    IndustryMin,
    IndustryMax,
    MarketMax,
}

/// <summary>
/// Display state for one item's four-handle slider.
/// Bound engine fields: <see cref="MarketMin"/>, <see cref="IndustryMin"/> (StockRule.Min),
/// <see cref="IndustryMax"/>, and <see cref="MarketMax"/> (StockRule.Max).
/// Dragging keeps each row's own min &lt;= max. Either range may sit left of, right of, inside or outside the other.
/// </summary>
public readonly record struct WarehouseRangeState(
    int AxisMin,
    int AxisMax,
    int MarketMin,
    int IndustryMin,
    int IndustryMax,
    int MarketMax,
    int Stock,
    bool IndustryMinSet,
    bool MarketMaxSet,
    bool IndustryMinEnabled,
    bool MarketMaxEnabled)
{
    public bool MarketMinSet { get; init; }
    public bool IndustryMaxSet { get; init; }
    public bool MarketMinEnabled { get; init; }
    public bool IndustryMaxEnabled { get; init; }
    public bool CanRecycle { get; init; }
}

/// <summary>The four warehouse bounds as the engine command takes them. Null is unset.</summary>
public readonly record struct WarehouseBounds(long? MarketMin, long? IndustryMin, long? IndustryMax, long? MarketMax)
{
    public bool AnySet => MarketMin != null || IndustryMin != null || IndustryMax != null || MarketMax != null;
}

/// <summary>One handle caption to be placed: name ("Buy"), value, handle pixel X, and solo text width.</summary>
public readonly record struct WarehouseLabelSpec(
    WarehouseHandle Handle,
    string Name,
    int Value,
    double HandleX,
    double Width);

/// <summary>A placed (and possibly merged) caption. <see cref="Line"/> is 0 for the first label row, 1 for the overflow row.</summary>
public readonly record struct WarehouseLabelPlacement(
    string Text,
    double X,
    int Line,
    double Width,
    WarehouseHandle[] Handles,
    int Value);

/// <summary>
/// Pure handle maths for the warehouse four-handle slider: clamping, per-row ordering, value↔pixel mapping,
/// command building, and recycle-eligibility gating. No ImGui.
/// </summary>
public static class WarehouseRangeUi
{
    public const string MineralKind = "Mineral";
    public const string ProcessedMaterialKind = "Processed Material";

    public const string IndustryMinTooltip = "Industry min: queue production when stock falls below this.";
    public const string MarketMaxTooltip = "Market max: sell surplus when stock is above this.";
    public const string MarketMinTooltip = "Market min: buy when stock falls below this.";
    public const string IndustryMaxTooltip = "Industry max: recycle surplus when stock is above this.";
    public const string MarketMinHiddenHint =
        "Market min is disabled: it buys to cover a shortfall, which needs a market head.";
    public const string IndustryMaxHiddenHint =
        "Industry max is disabled: it queues recycling, which needs an industry head.";
    public const string IndustryMaxNotRecyclable =
        "Industry max is unused for raw and refined goods: only components and installations can be recycled.";

    /// <summary>Raw minerals and processed (refined) materials cannot be recycled.</summary>
    public static bool IsRawOrRefined(string? itemKind)
        => string.Equals(itemKind, MineralKind, StringComparison.OrdinalIgnoreCase)
           || string.Equals(itemKind, ProcessedMaterialKind, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when IndustryMax may be set: components and installations, or an unknown kind.</summary>
    public static bool CanRecycle(string? itemKind) => !IsRawOrRefined(itemKind);

    /// <summary>
    /// Prefer <paramref name="isRecyclable"/> from <c>StockRuleView</c> or <c>MarketGoodChoice</c>
    /// when present; otherwise fall back to <see cref="CanRecycle(string?)"/> for a warehouse item with no rule.
    /// </summary>
    public static bool CanRecycle(bool? isRecyclable, string? itemKind)
        => isRecyclable ?? CanRecycle(itemKind);

    /// <summary>All four handles have engine fields.</summary>
    public static bool IsBound(WarehouseHandle handle)
        => handle is WarehouseHandle.MarketMin or WarehouseHandle.IndustryMin
            or WarehouseHandle.IndustryMax or WarehouseHandle.MarketMax;

    public static bool IsEnabled(WarehouseHandle handle, bool industrySeatFilled, bool marketSeatFilled, bool canRecycle = true)
        => handle switch
        {
            WarehouseHandle.MarketMin => marketSeatFilled,
            WarehouseHandle.IndustryMin => industrySeatFilled,
            WarehouseHandle.IndustryMax => industrySeatFilled && canRecycle,
            WarehouseHandle.MarketMax => marketSeatFilled,
            _ => false,
        };

    public static string? HandleTooltip(WarehouseHandle handle, bool industrySeatFilled, bool marketSeatFilled, bool canRecycle = true)
        => handle switch
        {
            WarehouseHandle.MarketMin => marketSeatFilled ? MarketMinTooltip : MarketMinHiddenHint,
            WarehouseHandle.IndustryMax => !canRecycle
                ? IndustryMaxNotRecyclable
                : industrySeatFilled ? IndustryMaxTooltip : IndustryMaxHiddenHint,
            WarehouseHandle.IndustryMin => industrySeatFilled ? IndustryMinTooltip : WarehouseStockUi.MinHiddenHint,
            WarehouseHandle.MarketMax => marketSeatFilled ? MarketMaxTooltip : WarehouseStockUi.MaxHiddenHint,
            _ => null,
        };

    public static string? HandleTooltip(WarehouseRangeState state, WarehouseHandle handle)
        => HandleTooltip(handle, state.IndustryMinEnabled, state.MarketMaxEnabled, state.CanRecycle);

    /// <summary>
    /// Place the four handles on the axis. Unset industry min and market min sit at 0; unset market max
    /// sits at the ceiling. An unset recyclable industry max sits at the midpoint of the industry-min /
    /// axis-max span; an unset non-recyclable one parks on industry min so the unused handle is collapsed.
    /// Set values are shown as given (clamped only to the axis), including when the two ranges overlap or sit apart.
    /// </summary>
    public static WarehouseRangeState Layout(
        long? marketMin,
        long? industryMin,
        long? industryMax,
        long? marketMax,
        long stock,
        long queued,
        bool industrySeatFilled,
        bool marketSeatFilled,
        bool canRecycle = true)
    {
        int axisMin = 0;
        int axisMax = WarehouseStockUi.SliderCeiling(stock, queued, industryMin, marketMax, marketMin, industryMax);
        int min = industryMin is long im ? Clamp(im, axisMin, axisMax) : axisMin;
        int max = marketMax is long mm ? Clamp(mm, axisMin, axisMax) : axisMax;

        int buy = marketMin is long mn ? Clamp(mn, axisMin, axisMax) : axisMin;

        int recycle;
        if (industryMax is long ix)
            recycle = Clamp(ix, axisMin, axisMax);
        else if (!canRecycle)
            recycle = min;
        else
            recycle = min + (axisMax - min) / 2;

        return new WarehouseRangeState(
            axisMin, axisMax,
            buy, min, recycle, max,
            Clamp(stock, axisMin, axisMax),
            industryMin != null,
            marketMax != null,
            IsEnabled(WarehouseHandle.IndustryMin, industrySeatFilled, marketSeatFilled, canRecycle),
            IsEnabled(WarehouseHandle.MarketMax, industrySeatFilled, marketSeatFilled, canRecycle))
        {
            MarketMinSet = marketMin != null,
            IndustryMaxSet = industryMax != null,
            MarketMinEnabled = IsEnabled(WarehouseHandle.MarketMin, industrySeatFilled, marketSeatFilled, canRecycle),
            IndustryMaxEnabled = IsEnabled(WarehouseHandle.IndustryMax, industrySeatFilled, marketSeatFilled, canRecycle),
            CanRecycle = canRecycle,
        };
    }

    /// <summary>
    /// Move one enabled handle, keeping only that row's order (MarketMin &lt;= MarketMax, or
    /// IndustryMin &lt;= IndustryMax). A handle may push its partner on the same row. A disabled
    /// partner that is already set is a wall on that row only. The other row is not moved.
    /// Disabled or ineligible handles do not drag.
    /// </summary>
    public static WarehouseRangeState Drag(WarehouseRangeState state, WarehouseHandle handle, int newValue, int? gestureAxisMax = null)
    {
        if (!HandleEnabled(state, handle))
            return state;

        state = GrowAxis(state, handle, newValue, gestureAxisMax);
        int value = Clamp(newValue, state.AxisMin, state.AxisMax);
        int marketMin = state.MarketMin;
        int industryMin = state.IndustryMin;
        int industryMax = state.IndustryMax;
        int marketMax = state.MarketMax;
        bool marketMinSet = state.MarketMinSet;
        bool industryMinSet = state.IndustryMinSet;
        bool industryMaxSet = state.IndustryMaxSet;
        bool marketMaxSet = state.MarketMaxSet;

        int AllowRaise(ref int next, WarehouseHandle nextHandle, int floor)
        {
            if (next >= floor)
                return floor;
            if (IsFixed(state, nextHandle))
                return next;
            next = floor;
            return floor;
        }

        int AllowLower(ref int prev, WarehouseHandle prevHandle, int ceiling)
        {
            if (prev <= ceiling)
                return ceiling;
            if (IsFixed(state, prevHandle))
                return prev;
            prev = ceiling;
            return ceiling;
        }

        switch (handle)
        {
            case WarehouseHandle.MarketMin:
                marketMin = value;
                marketMinSet = true;
                marketMin = AllowRaise(ref marketMax, WarehouseHandle.MarketMax, marketMin);
                break;
            case WarehouseHandle.IndustryMin:
                industryMin = value;
                industryMinSet = true;
                industryMin = AllowRaise(ref industryMax, WarehouseHandle.IndustryMax, industryMin);
                break;
            case WarehouseHandle.IndustryMax:
                industryMax = value;
                industryMaxSet = true;
                industryMax = AllowLower(ref industryMin, WarehouseHandle.IndustryMin, industryMax);
                break;
            case WarehouseHandle.MarketMax:
                marketMax = value;
                marketMaxSet = true;
                marketMax = AllowLower(ref marketMin, WarehouseHandle.MarketMin, marketMax);
                break;
            default:
                return state;
        }

        return state with
        {
            MarketMin = Clamp(marketMin, state.AxisMin, state.AxisMax),
            IndustryMin = Clamp(industryMin, state.AxisMin, state.AxisMax),
            IndustryMax = Clamp(industryMax, state.AxisMin, state.AxisMax),
            MarketMax = Clamp(marketMax, state.AxisMin, state.AxisMax),
            MarketMinSet = marketMinSet,
            IndustryMinSet = industryMinSet,
            IndustryMaxSet = industryMaxSet,
            MarketMaxSet = marketMaxSet,
        };
    }

    public static bool HandleEnabled(WarehouseRangeState state, WarehouseHandle handle)
        => handle switch
        {
            WarehouseHandle.MarketMin => state.MarketMinEnabled,
            WarehouseHandle.IndustryMin => state.IndustryMinEnabled,
            WarehouseHandle.IndustryMax => state.IndustryMaxEnabled,
            WarehouseHandle.MarketMax => state.MarketMaxEnabled,
            _ => false,
        };

    public static int ValueOf(WarehouseRangeState state, WarehouseHandle handle)
        => handle switch
        {
            WarehouseHandle.MarketMin => state.MarketMin,
            WarehouseHandle.IndustryMin => state.IndustryMin,
            WarehouseHandle.IndustryMax => state.IndustryMax,
            WarehouseHandle.MarketMax => state.MarketMax,
            _ => state.AxisMin,
        };

    public static WarehouseBounds BoundValues(WarehouseRangeState state)
        => new(
            state.MarketMinSet ? state.MarketMin : null,
            state.IndustryMinSet ? state.IndustryMin : null,
            state.IndustryMaxSet ? state.IndustryMax : null,
            state.MarketMaxSet ? state.MarketMax : null);

    public static WarehouseBounds ClearMarketMin(WarehouseRangeState state)
        => BoundValues(state) with { MarketMin = null };

    public static WarehouseBounds ClearIndustryMin(WarehouseRangeState state)
        => BoundValues(state) with { IndustryMin = null };

    public static WarehouseBounds ClearIndustryMax(WarehouseRangeState state)
        => BoundValues(state) with { IndustryMax = null };

    public static WarehouseBounds ClearMarketMax(WarehouseRangeState state)
        => BoundValues(state) with { MarketMax = null };

    /// <summary>All four unset sends <see cref="ClearStockRuleCommand"/>; otherwise <see cref="SetStockRangeCommand"/>.</summary>
    public static GameCommand Command(int colonyId, string cargoId, WarehouseBounds bounds)
        => bounds.AnySet
            ? new SetStockRangeCommand(colonyId, cargoId, bounds.MarketMin, bounds.IndustryMin, bounds.IndustryMax, bounds.MarketMax)
            : new ClearStockRuleCommand(colonyId, cargoId);

    public static GameCommand Command(int colonyId, string cargoId, WarehouseRangeState state)
        => Command(colonyId, cargoId, BoundValues(state));

    public static double ValueToPx(double value, double axisMin, double axisMax, double trackLeft, double trackWidth)
    {
        if (trackWidth <= 0 || axisMax <= axisMin)
            return trackLeft;
        double t = (value - axisMin) / (axisMax - axisMin);
        if (t < 0) t = 0;
        if (t > 1) t = 1;
        return trackLeft + t * trackWidth;
    }

    /// <summary>
    /// Fit the axis to the current values via <see cref="WarehouseStockUi.SliderCeiling"/>.
    /// Growth is at most one <see cref="WarehouseStockUi.GrowOneStep"/> past
    /// <paramref name="gestureAxisMax"/> (the axis when the drag started, or the current axis
    /// when omitted), so holding a handle in the last 10% cannot compound every frame.
    /// When handles are pulled back, the axis may shrink toward the fitted ceiling (at least 100).
    /// </summary>
    public static WarehouseRangeState GrowAxis(WarehouseRangeState state, WarehouseHandle handle, int requestedValue, int? gestureAxisMax = null)
    {
        long? buy = state.MarketMinSet ? state.MarketMin : null;
        long? make = state.IndustryMinSet ? state.IndustryMin : null;
        long? recycle = state.IndustryMaxSet ? state.IndustryMax : null;
        long? sell = state.MarketMaxSet ? state.MarketMax : null;
        switch (handle)
        {
            case WarehouseHandle.MarketMin: buy = requestedValue; break;
            case WarehouseHandle.IndustryMin: make = requestedValue; break;
            case WarehouseHandle.IndustryMax: recycle = requestedValue; break;
            case WarehouseHandle.MarketMax: sell = requestedValue; break;
        }
        int natural = WarehouseStockUi.SliderCeiling(state.Stock, 0, make, sell, buy, recycle);
        int start = gestureAxisMax ?? state.AxisMax;
        int axisMax = natural;
        if (axisMax > start)
            axisMax = Math.Min(axisMax, WarehouseStockUi.GrowOneStep(start));
        return axisMax == state.AxisMax ? state : state with { AxisMax = axisMax };
    }

    /// <summary>Pixel to value, not clamped to the current axis, so a drag past the right end can grow it.</summary>
    public static int PxToValueUnclamped(double x, double axisMin, double axisMax, double trackLeft, double trackWidth)
    {
        if (trackWidth <= 0 || axisMax <= axisMin)
            return (int)Math.Round(axisMin);
        double t = (x - trackLeft) / trackWidth;
        if (t < 0)
            t = 0;
        double value = axisMin + t * (axisMax - axisMin);
        if (value > int.MaxValue)
            return int.MaxValue;
        return (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    public static int PxToValue(double x, double axisMin, double axisMax, double trackLeft, double trackWidth)
    {
        if (trackWidth <= 0 || axisMax <= axisMin)
            return (int)Math.Round(axisMin);
        double t = (x - trackLeft) / trackWidth;
        if (t < 0) t = 0;
        if (t > 1) t = 1;
        double value = axisMin + t * (axisMax - axisMin);
        return Clamp((long)Math.Round(value, MidpointRounding.AwayFromZero), (int)axisMin, (int)axisMax);
    }

    /// <summary>
    /// Left edge for a label of <paramref name="labelWidth"/> that should sit at
    /// <paramref name="desiredX"/>, clamped so the whole label stays inside [left, right].
    /// </summary>
    public static double ClampLabelX(double desiredX, double labelWidth, double left, double right)
    {
        if (right - left <= 0)
            return left;
        if (labelWidth >= right - left)
            return left;
        if (desiredX < left)
            return left;
        if (desiredX + labelWidth > right)
            return right - labelWidth;
        return desiredX;
    }

    /// <summary>
    /// Caption for one handle or a merged same-value group, e.g. "Buy 0" or "Buy/Make 0".
    /// </summary>
    public static string FormatBoundLabel(IEnumerable<string> names, int value)
        => string.Join("/", names) + " " + value.ToString("N0");

    /// <summary>
    /// Place handle captions so they never overprint. Same-value handles whose labels would
    /// overlap are merged ("Buy/Make 0"); otherwise overlapping labels are packed side by side
    /// or onto a second line, then clamped into [clipLeft, clipRight].
    /// </summary>
    public static IReadOnlyList<WarehouseLabelPlacement> LayoutLabels(
        IReadOnlyList<WarehouseLabelSpec> specs,
        double clipLeft,
        double clipRight,
        Func<string, double> measureWidth,
        double gap = 2)
    {
        var result = new List<WarehouseLabelPlacement>();
        if (specs == null || specs.Count == 0)
            return result;

        var ordered = specs.OrderBy(s => s.HandleX).ThenBy(s => (int)s.Handle).ToList();
        var clusters = new List<List<WarehouseLabelSpec>>();
        foreach (var spec in ordered)
        {
            double left = ClampLabelX(spec.HandleX - spec.Width * 0.5, spec.Width, clipLeft, clipRight);
            if (clusters.Count == 0)
            {
                clusters.Add(new List<WarehouseLabelSpec> { spec });
                continue;
            }
            var last = clusters[clusters.Count - 1];
            double lastRight = last.Max(s =>
                ClampLabelX(s.HandleX - s.Width * 0.5, s.Width, clipLeft, clipRight) + s.Width);
            if (left < lastRight + gap)
                last.Add(spec);
            else
                clusters.Add(new List<WarehouseLabelSpec> { spec });
        }

        foreach (var cluster in clusters)
        {
            var items = new List<(string Text, double Width, double PreferredX, int Value, WarehouseHandle[] Handles)>();
            foreach (var group in cluster.GroupBy(s => s.Value).OrderBy(g => g.Min(s => s.HandleX)))
            {
                var members = group.OrderBy(s => (int)s.Handle).ToList();
                string text = FormatBoundLabel(members.Select(m => m.Name), members[0].Value);
                double width = members.Count == 1 ? members[0].Width : measureWidth(text);
                double pref = members.Average(m => m.HandleX);
                items.Add((text, width, pref, members[0].Value, members.Select(m => m.Handle).ToArray()));
            }

            var lines = new List<List<(string Text, double Width, double PreferredX, int Value, WarehouseHandle[] Handles)>>();
            foreach (var item in items.OrderBy(i => i.PreferredX).ThenBy(i => (int)i.Handles[0]))
            {
                if (lines.Count == 0)
                {
                    lines.Add(new List<(string, double, double, int, WarehouseHandle[])> { item });
                    continue;
                }
                var row = lines[lines.Count - 1];
                double used = row.Sum(i => i.Width) + gap * (row.Count - 1);
                if (used + gap + item.Width <= clipRight - clipLeft)
                    row.Add(item);
                else
                    lines.Add(new List<(string, double, double, int, WarehouseHandle[])> { item });
            }

            foreach (var (row, line) in lines.Select((row, line) => (row, line)))
            {
                double total = row.Sum(i => i.Width) + gap * (row.Count - 1);
                double pref = row.Average(i => i.PreferredX);
                double x = ClampLabelX(pref - total * 0.5, total, clipLeft, clipRight);
                foreach (var item in row)
                {
                    result.Add(new WarehouseLabelPlacement(item.Text, x, line, item.Width, item.Handles, item.Value));
                    x += item.Width + gap;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Sign a handle opens in: mins open left (-1), maxes open right (+1).
    /// </summary>
    public static int OutwardSign(WarehouseHandle handle)
        => handle is WarehouseHandle.MarketMin or WarehouseHandle.IndustryMin ? -1 : 1;

    /// <summary>
    /// The handle under <paramref name="x"/>, if any. Overlapping handles prefer the nearest, then an
    /// enabled handle so a click on a stacked pair edits a live bound. When
    /// <paramref name="dragDirection"/> is -1 (left) or +1 (right), a stacked pair prefers the handle
    /// that opens in that direction so the ranges can be pulled apart.
    /// </summary>
    public static WarehouseHandle? HitHandle(
        WarehouseRangeState state,
        double x,
        double trackLeft,
        double trackWidth,
        double handleRadius,
        int dragDirection = 0)
    {
        WarehouseHandle? best = null;
        double bestDist = handleRadius;
        bool bestEnabled = false;
        int bestOutward = 0;
        double tie = Math.Min(3.0, handleRadius * 0.5);
        foreach (WarehouseHandle handle in new[]
                 {
                     WarehouseHandle.MarketMin,
                     WarehouseHandle.IndustryMin,
                     WarehouseHandle.IndustryMax,
                     WarehouseHandle.MarketMax,
                 })
        {
            double px = ValueToPx(ValueOf(state, handle), state.AxisMin, state.AxisMax, trackLeft, trackWidth);
            double dist = Math.Abs(x - px);
            if (dist > handleRadius)
                continue;
            bool enabled = HandleEnabled(state, handle);
            int outward = OutwardSign(handle);
            if (best == null)
            {
                best = handle;
                bestDist = dist;
                bestEnabled = enabled;
                bestOutward = outward;
                continue;
            }

            if (enabled != bestEnabled)
            {
                if (enabled)
                {
                    best = handle;
                    bestDist = dist;
                    bestEnabled = true;
                    bestOutward = outward;
                }
                continue;
            }

            bool closer = dist < bestDist - 0.01;
            bool tied = Math.Abs(dist - bestDist) <= tie;
            if (closer)
            {
                best = handle;
                bestDist = dist;
                bestOutward = outward;
                continue;
            }
            if (tied && dragDirection != 0 && outward == dragDirection && bestOutward != dragDirection)
            {
                best = handle;
                bestDist = dist;
                bestOutward = outward;
            }
        }
        return best;
    }

    static bool IsFixed(WarehouseRangeState state, WarehouseHandle handle)
        => handle switch
        {
            WarehouseHandle.MarketMin => state.MarketMinSet && !state.MarketMinEnabled,
            WarehouseHandle.IndustryMin => state.IndustryMinSet && !state.IndustryMinEnabled,
            WarehouseHandle.IndustryMax => state.IndustryMaxSet && !state.IndustryMaxEnabled,
            WarehouseHandle.MarketMax => state.MarketMaxSet && !state.MarketMaxEnabled,
            _ => false,
        };

    static int Clamp(long value, int min, int max)
    {
        if (value < min)
            return min;
        if (value > max)
            return max;
        return (int)value;
    }
}
