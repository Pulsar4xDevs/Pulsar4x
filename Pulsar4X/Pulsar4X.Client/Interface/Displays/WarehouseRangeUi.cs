using System;

namespace Pulsar4X.Client;

/// <summary>
/// The four warehouse-slider handles, left to right:
/// Market min (buy below), industry min (make below), industry max (recycle above), market max (sell above).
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
/// Bound engine fields today: <see cref="IndustryMin"/> is StockRule.Min, <see cref="MarketMax"/> is StockRule.Max.
/// <see cref="MarketMin"/> and <see cref="IndustryMax"/> are placeholders until the engine has fields for them.
/// Ordering is always MarketMin &lt;= IndustryMin &lt;= IndustryMax &lt;= MarketMax.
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
    bool MarketMaxEnabled);

/// <summary>
/// Pure handle maths for the warehouse four-handle slider: clamping, ordering, value↔pixel mapping,
/// and which handles are enabled. No ImGui.
/// </summary>
public static class WarehouseRangeUi
{
    public const string MarketMinNeedsEngine =
        "Market min would buy to cover a shortfall automatically. It needs engine support.";

    public const string IndustryMaxNeedsEngine =
        "Industry max would recycle surplus automatically. It needs engine support.";

    public const string IndustryMinTooltip = "Industry min: queue production when stock falls below this.";
    public const string MarketMaxTooltip = "Market max: sell surplus when stock is above this.";

    public static bool IsBound(WarehouseHandle handle)
        => handle is WarehouseHandle.IndustryMin or WarehouseHandle.MarketMax;

    public static bool IsEnabled(WarehouseHandle handle, bool industrySeatFilled, bool marketSeatFilled)
        => handle switch
        {
            WarehouseHandle.IndustryMin => industrySeatFilled,
            WarehouseHandle.MarketMax => marketSeatFilled,
            _ => false,
        };

    public static string? HandleTooltip(WarehouseHandle handle, bool industrySeatFilled, bool marketSeatFilled)
        => handle switch
        {
            WarehouseHandle.MarketMin => MarketMinNeedsEngine,
            WarehouseHandle.IndustryMax => IndustryMaxNeedsEngine,
            WarehouseHandle.IndustryMin => industrySeatFilled ? IndustryMinTooltip : WarehouseStockUi.MinHiddenHint,
            WarehouseHandle.MarketMax => marketSeatFilled ? MarketMaxTooltip : WarehouseStockUi.MaxHiddenHint,
            _ => null,
        };

    /// <summary>
    /// Place the four handles on the axis. Unset industry min sits at 0; unset market max sits at the
    /// ceiling. The unbound market-min and industry-max placeholders sit at 0 and the midpoint of the
    /// industry-min/market-max span so all four handles are visible and ordered.
    /// </summary>
    public static WarehouseRangeState Layout(
        long? industryMin,
        long? marketMax,
        long stock,
        long queued,
        bool industrySeatFilled,
        bool marketSeatFilled)
    {
        int axisMin = 0;
        int axisMax = WarehouseStockUi.SliderCeiling(stock, queued, industryMin, marketMax);
        int min = industryMin is long im ? Clamp(im, axisMin, axisMax) : axisMin;
        int max = marketMax is long mm ? Clamp(mm, axisMin, axisMax) : axisMax;
        if (industryMin != null && marketMax != null && min > max)
            max = min;

        int marketMin = axisMin;
        if (marketMin > min)
            marketMin = min;
        int industryMax = min + (max - min) / 2;
        if (industryMax < min)
            industryMax = min;
        if (industryMax > max)
            industryMax = max;

        return new WarehouseRangeState(
            axisMin, axisMax,
            marketMin, min, industryMax, max,
            Clamp(stock, axisMin, axisMax),
            industryMin != null,
            marketMax != null,
            IsEnabled(WarehouseHandle.IndustryMin, industrySeatFilled, marketSeatFilled),
            IsEnabled(WarehouseHandle.MarketMax, industrySeatFilled, marketSeatFilled));
    }

    /// <summary>
    /// Move one handle, keeping MarketMin &lt;= IndustryMin &lt;= IndustryMax &lt;= MarketMax.
    /// A bound handle may push the other bound (and the placeholders) to preserve that order.
    /// Disabled or unbound handles do not move.
    /// </summary>
    public static WarehouseRangeState Drag(WarehouseRangeState state, WarehouseHandle handle, int newValue)
    {
        if (!HandleEnabled(state, handle))
            return state;

        int value = Clamp(newValue, state.AxisMin, state.AxisMax);
        int marketMin = state.MarketMin;
        int industryMin = state.IndustryMin;
        int industryMax = state.IndustryMax;
        int marketMax = state.MarketMax;
        bool industryMinSet = state.IndustryMinSet;
        bool marketMaxSet = state.MarketMaxSet;

        switch (handle)
        {
            case WarehouseHandle.IndustryMin:
                industryMin = value;
                industryMinSet = true;
                if (industryMin < marketMin)
                    marketMin = industryMin;
                if (industryMin > industryMax)
                    industryMax = industryMin;
                if (industryMin > marketMax)
                    marketMax = industryMin;
                marketMaxSet = marketMaxSet || industryMin > state.MarketMax;
                break;
            case WarehouseHandle.MarketMax:
                marketMax = value;
                marketMaxSet = true;
                if (marketMax > state.AxisMax)
                    marketMax = state.AxisMax;
                if (marketMax < industryMax)
                    industryMax = marketMax;
                if (marketMax < industryMin)
                    industryMin = marketMax;
                if (marketMax < marketMin)
                    marketMin = marketMax;
                industryMinSet = industryMinSet || marketMax < state.IndustryMin;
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
            IndustryMinSet = industryMinSet,
            MarketMaxSet = marketMaxSet,
        };
    }

    public static bool HandleEnabled(WarehouseRangeState state, WarehouseHandle handle)
        => handle switch
        {
            WarehouseHandle.IndustryMin => state.IndustryMinEnabled,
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

    /// <summary>The bound fields to send: industry min is StockRule.Min, market max is StockRule.Max.</summary>
    public static (long? industryMin, long? marketMax) BoundValues(WarehouseRangeState state)
        => (state.IndustryMinSet ? state.IndustryMin : null,
            state.MarketMaxSet ? state.MarketMax : null);

    public static (long? industryMin, long? marketMax) ClearIndustryMin(WarehouseRangeState state)
        => (null, state.MarketMaxSet ? state.MarketMax : null);

    public static (long? industryMin, long? marketMax) ClearMarketMax(WarehouseRangeState state)
        => (state.IndustryMinSet ? state.IndustryMin : null, null);

    public static double ValueToPx(double value, double axisMin, double axisMax, double trackLeft, double trackWidth)
    {
        if (trackWidth <= 0 || axisMax <= axisMin)
            return trackLeft;
        double t = (value - axisMin) / (axisMax - axisMin);
        if (t < 0) t = 0;
        if (t > 1) t = 1;
        return trackLeft + t * trackWidth;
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
    /// enabled (bound) handle so a click on a stacked pair edits the engine field.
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

    static int Clamp(long value, int min, int max)
    {
        if (value < min)
            return min;
        if (value > max)
            return max;
        return (int)value;
    }
}
