using System;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// The four warehouse-slider handles. Market is a left/right range (buy … sell) and industry is a
/// left/right range (make … recycle). The engine still requires
/// MarketMin &lt;= IndustryMin &lt;= IndustryMax &lt;= MarketMax.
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
/// Dragging keeps MarketMin &lt;= IndustryMin &lt;= IndustryMax &lt;= MarketMax, which the engine requires.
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

/// <summary>
/// Pure handle maths for the warehouse four-handle slider: clamping, ordering, value↔pixel mapping,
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
    /// market-max span; an unset non-recyclable one parks on market max so it stays out of the way.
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
        if (industryMin != null && marketMax != null && min > max)
            max = min;

        int buy = marketMin is long mn ? Clamp(mn, axisMin, axisMax) : axisMin;
        if (marketMin == null && buy > min)
            buy = min;

        int recycle;
        if (industryMax is long ix)
            recycle = Clamp(ix, axisMin, axisMax);
        else if (!canRecycle)
            recycle = max;
        else
            recycle = min + (max - min) / 2;
        if (industryMax == null)
        {
            if (recycle < min)
                recycle = min;
            if (recycle > max)
                recycle = max;
        }
        if (marketMax == null && max < recycle)
            max = recycle;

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
    /// Move one enabled handle, keeping MarketMin &lt;= IndustryMin &lt;= IndustryMax &lt;= MarketMax.
    /// A handle may push a neighbour to preserve that order. A disabled handle that is already set is a
    /// wall: other handles stop there instead of moving it. Disabled or ineligible handles do not drag.
    /// </summary>
    public static WarehouseRangeState Drag(WarehouseRangeState state, WarehouseHandle handle, int newValue)
    {
        if (!HandleEnabled(state, handle))
            return state;

        state = GrowAxis(state, handle, newValue);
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
                int buy = marketMin;
                buy = AllowRaise(ref industryMin, WarehouseHandle.IndustryMin, buy);
                buy = AllowRaise(ref industryMax, WarehouseHandle.IndustryMax, buy);
                buy = AllowRaise(ref marketMax, WarehouseHandle.MarketMax, buy);
                marketMin = buy;
                break;
            case WarehouseHandle.IndustryMin:
                industryMin = value;
                industryMinSet = true;
                int up = industryMin;
                up = AllowRaise(ref industryMax, WarehouseHandle.IndustryMax, up);
                up = AllowRaise(ref marketMax, WarehouseHandle.MarketMax, up);
                industryMin = up;
                int down = industryMin;
                down = AllowLower(ref marketMin, WarehouseHandle.MarketMin, down);
                industryMin = down;
                break;
            case WarehouseHandle.IndustryMax:
                industryMax = value;
                industryMaxSet = true;
                int recUp = industryMax;
                recUp = AllowRaise(ref marketMax, WarehouseHandle.MarketMax, recUp);
                industryMax = recUp;
                int recDown = industryMax;
                recDown = AllowLower(ref industryMin, WarehouseHandle.IndustryMin, recDown);
                recDown = AllowLower(ref marketMin, WarehouseHandle.MarketMin, recDown);
                industryMax = recDown;
                break;
            case WarehouseHandle.MarketMax:
                marketMax = value;
                marketMaxSet = true;
                int sell = marketMax;
                sell = AllowLower(ref industryMax, WarehouseHandle.IndustryMax, sell);
                sell = AllowLower(ref industryMin, WarehouseHandle.IndustryMin, sell);
                sell = AllowLower(ref marketMin, WarehouseHandle.MarketMin, sell);
                marketMax = sell;
                break;
            default:
                return state;
        }

        return state with
        {
            MarketMin = marketMin,
            IndustryMin = industryMin,
            IndustryMax = industryMax,
            MarketMax = marketMax,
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
    /// Extend the axis only when <paramref name="requestedValue"/> sits in the last 10% of the
    /// current track or off its right end, using <see cref="WarehouseStockUi.SliderCeiling"/>.
    /// </summary>
    public static WarehouseRangeState GrowAxis(WarehouseRangeState state, WarehouseHandle handle, int requestedValue)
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
        int axisMax = WarehouseStockUi.SliderCeiling(state.Stock, 0, make, sell, buy, recycle);
        if (axisMax < state.AxisMax)
            axisMax = state.AxisMax;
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
    /// The handle under <paramref name="x"/>, if any. Overlapping handles prefer the nearest, then an
    /// enabled handle so a click on a stacked pair edits a live bound.
    /// </summary>
    public static WarehouseHandle? HitHandle(
        WarehouseRangeState state,
        double x,
        double trackLeft,
        double trackWidth,
        double handleRadius)
    {
        WarehouseHandle? best = null;
        double bestDist = handleRadius;
        bool bestEnabled = false;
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
            if (best == null || dist < bestDist - 0.01 || (Math.Abs(dist - bestDist) <= 0.01 && enabled && !bestEnabled))
            {
                best = handle;
                bestDist = dist;
                bestEnabled = enabled;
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
