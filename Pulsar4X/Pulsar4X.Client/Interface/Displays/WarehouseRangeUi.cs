using System;
using System.Collections.Generic;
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
    /// <summary>Cap for buy/make (MarketMin, IndustryMin). Null means unlimited.</summary>
    public long? MaxAllowedMin { get; init; }
}

/// <summary>The four warehouse bounds as the engine command takes them. Null is unset.</summary>
public readonly record struct WarehouseBounds(long? MarketMin, long? IndustryMin, long? IndustryMax, long? MarketMax)
{
    public bool AnySet => MarketMin != null || IndustryMin != null || IndustryMax != null || MarketMax != null;
}

/// <summary>
/// Pure handle maths for the warehouse four-handle slider: clamping, per-row ordering, value↔pixel mapping,
/// command building, and recycle-eligibility gating. No ImGui.
/// </summary>
public static class WarehouseRangeUi
{
    public const string MineralKind = "Mineral";
    public const string ProcessedMaterialKind = "Processed Material";

    public const string IndustryMinTooltip =
        "Make: a production target that isn't held back from sale. Production is queued when stock falls below this.";
    public const string MarketMaxTooltip =
        "Sell: the market sells when stock is above this, even if Make is higher.";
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
    /// default (stock/queued) ceiling, not the grown axis, so dragging Sell cannot slide Recycle.
    /// A non-recyclable row does not lay out Recycle at all (no parked ghost on Make).
    /// Set values are shown as given (clamped only to the axis), including when the two ranges overlap or sit apart.
    /// Existing buy/make values above <paramref name="maxAllowedMin"/> are left as they are; the cap
    /// only limits raising a handle.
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
        bool canRecycle = true,
        long? maxAllowedMin = null)
    {
        int axisMin = 0;
        int axisMax = WarehouseStockUi.LayoutCeiling(stock, queued, industryMin, marketMax, marketMin, industryMax);
        int min = industryMin is long im ? Clamp(im, axisMin, axisMax) : axisMin;
        int max = marketMax is long mm ? Clamp(mm, axisMin, axisMax) : axisMax;

        int buy = marketMin is long mn ? Clamp(mn, axisMin, axisMax) : axisMin;

        int recycle;
        if (!canRecycle)
        {
            // Recycle is not drawn or hit-tested on this row. Keep a stored value if the
            // engine still has one; otherwise leave the unused field at the axis min so it
            // cannot glue a ghost tag onto Make.
            recycle = industryMax is long ix ? Clamp(ix, axisMin, axisMax) : axisMin;
        }
        else if (industryMax is long ix)
            recycle = Clamp(ix, axisMin, axisMax);
        else
        {
            // Midpoint of the default stock/queued axis, not the grown ceiling (which includes
            // other handles). A market-only drag must not move an unset Recycle tag.
            int defaultMax = WarehouseStockUi.SliderCeiling(stock, queued, null, null);
            int parkMax = Math.Min(Math.Max(defaultMax, min), axisMax);
            recycle = min + (parkMax - min) / 2;
        }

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
            MaxAllowedMin = maxAllowedMin,
        };
    }

    /// <summary>
    /// Recycle is omitted on raw minerals and processed/refined materials.
    /// Components and installations keep all four handles.
    /// </summary>
    public static bool ShowHandle(WarehouseRangeState state, WarehouseHandle handle)
        => handle != WarehouseHandle.IndustryMax || state.CanRecycle;

    /// <summary>
    /// Cap a buy or make request at <paramref name="maxAllowedMin"/>. Lowering is always
    /// allowed, including when the current value already exceeds the cap. A raise is
    /// limited to the cap; if the current value is already above the cap, it cannot
    /// go higher, and it is never forced down.
    /// </summary>
    public static int CapMinHandle(int requested, int current, long? maxAllowedMin)
    {
        if (maxAllowedMin is not long cap)
            return requested;
        if (requested <= current)
            return requested;
        long ceiling = current > cap ? current : cap;
        if (requested <= ceiling)
            return requested;
        if (ceiling > int.MaxValue)
            return int.MaxValue;
        if (ceiling < int.MinValue)
            return int.MinValue;
        return (int)ceiling;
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

        newValue = CappedRequest(state, handle, newValue);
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
                // Make is not constrained by Recycle on a non-recyclable row (the handle is hidden).
                if (state.CanRecycle)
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

    /// <summary>
    /// Move a handle to the value under a pointer on the track. The axis may grow or shrink
    /// first; the pointer is then read again on that updated axis so the stored value is
    /// whatever sits under the cursor and every handle is mapped through the same AxisMax.
    /// </summary>
    public static WarehouseRangeState DragAt(
        WarehouseRangeState state,
        WarehouseHandle handle,
        double x,
        double trackLeft,
        double trackWidth,
        int? gestureAxisMax = null)
    {
        if (!HandleEnabled(state, handle))
            return state;
        int requested = CappedRequest(
            state, handle, PxToValueUnclamped(x, state.AxisMin, state.AxisMax, trackLeft, trackWidth));
        state = GrowAxis(state, handle, requested, gestureAxisMax);
        int value = CappedRequest(
            state, handle, PxToValueUnclamped(x, state.AxisMin, state.AxisMax, trackLeft, trackWidth));
        return Drag(state, handle, value, gestureAxisMax);
    }

    static int CappedRequest(WarehouseRangeState state, WarehouseHandle handle, int requested)
        => handle is WarehouseHandle.MarketMin or WarehouseHandle.IndustryMin
            ? CapMinHandle(requested, ValueOf(state, handle), state.MaxAllowedMin)
            : requested;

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

    /// <summary>
    /// Command to send when a slider drag ends, or null. Only the widget whose id matches
    /// <paramref name="finishedId"/> may commit, and only when its edit actually changes the
    /// engine bounds. Layout never calls this; fitting the axis does not write bounds.
    /// </summary>
    public static GameCommand? ReleaseCommand(
        string? finishedId,
        int colonyId,
        string cargoId,
        WarehouseBounds engineBounds,
        WarehouseRangeState? edit)
    {
        if (finishedId != cargoId || edit is not { } state)
            return null;
        var bounds = BoundValues(state);
        if (bounds == engineBounds)
            return null;
        return Command(colonyId, cargoId, bounds);
    }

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
    /// Sign a handle opens in: mins open left (-1), maxes open right (+1).
    /// </summary>
    public static int OutwardSign(WarehouseHandle handle)
        => handle is WarehouseHandle.MarketMin or WarehouseHandle.IndustryMin ? -1 : 1;

    /// <summary>
    /// The filled band under the pointer, if the pointer is on the track between a pair whose
    /// span is shorter than the full axis and at least one of that pair is set. Overlapping
    /// market and industry bands prefer the narrower span. Handles themselves are not a band hit.
    /// </summary>
    public static WarehouseDragKind? HitBand(
        WarehouseRangeState state,
        double x,
        double y,
        double trackLeft,
        double trackWidth,
        double trackY,
        double trackHalfHeight,
        double handleRadius)
    {
        if (Math.Abs(y - trackY) > trackHalfHeight + 1)
            return null;
        if (HitHandle(state, x, trackLeft, trackWidth, handleRadius) != null)
            return null;

        WarehouseDragKind? best = null;
        double bestSpan = double.MaxValue;
        Consider(state.MarketMinSet || state.MarketMaxSet, state.MarketMin, state.MarketMax, WarehouseDragKind.MarketBand);
        if (state.CanRecycle)
            Consider(state.IndustryMinSet || state.IndustryMaxSet, state.IndustryMin, state.IndustryMax, WarehouseDragKind.IndustryBand);
        return best;

        void Consider(bool anySet, int low, int high, WarehouseDragKind kind)
        {
            if (!anySet || high <= low)
                return;
            double lowPx = ValueToPx(low, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
            double highPx = ValueToPx(high, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
            if (x <= lowPx + handleRadius || x >= highPx - handleRadius)
                return;
            double span = highPx - lowPx;
            if (span < bestSpan)
            {
                bestSpan = span;
                best = kind;
            }
        }
    }

    /// <summary>
    /// Shift a min/max pair by <paramref name="delta"/>, keeping the gap and staying on the axis.
    /// Both handles become set. Does not grow the axis.
    /// </summary>
    public static WarehouseRangeState ShiftPair(WarehouseRangeState state, bool market, int delta)
    {
        if (!market && !state.CanRecycle)
            return state;
        int min = market ? state.MarketMin : state.IndustryMin;
        int max = market ? state.MarketMax : state.IndustryMax;
        int gap = max - min;
        if (gap < 0)
            gap = 0;
        int newMin = min + delta;
        int newMax = max + delta;
        if (newMin < state.AxisMin)
        {
            newMin = state.AxisMin;
            newMax = newMin + gap;
        }
        if (newMax > state.AxisMax)
        {
            newMax = state.AxisMax;
            newMin = newMax - gap;
        }
        if (newMin < state.AxisMin)
            newMin = state.AxisMin;
        int cappedMin = CapMinHandle(newMin, min, state.MaxAllowedMin);
        if (cappedMin != newMin)
        {
            newMin = cappedMin;
            newMax = newMin + gap;
            if (newMax > state.AxisMax)
            {
                newMax = state.AxisMax;
                newMin = newMax - gap;
                if (newMin < state.AxisMin)
                    newMin = state.AxisMin;
                newMin = CapMinHandle(newMin, min, state.MaxAllowedMin);
            }
        }
        if (market)
        {
            return state with
            {
                MarketMin = newMin,
                MarketMax = newMax,
                MarketMinSet = true,
                MarketMaxSet = true,
            };
        }
        return state with
        {
            IndustryMin = newMin,
            IndustryMax = newMax,
            IndustryMinSet = true,
            IndustryMaxSet = true,
        };
    }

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
            if (!ShowHandle(state, handle))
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
