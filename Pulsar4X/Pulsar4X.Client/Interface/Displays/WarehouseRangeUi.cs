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
    /// <summary>Units the colony's queued jobs will still make. Only used to fit the axis on release.</summary>
    public long Queued { get; init; }
    /// <summary>Mass of one unit in kg. Exactly 1 means the stock figures are kilograms and labels use kg/t/kt.</summary>
    public long MassPerUnitKg { get; init; }
    /// <summary>The good is made passively here, so Make is where that producer pauses.</summary>
    public bool Passive { get; init; }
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
        "Make: a production target, not a purchase. Production is queued when stock falls below this; the market does not buy to reach it, and it is not held back from sale.";
    public const string MarketMaxTooltip =
        "Sell above: the market lists stock above this for sale, even if Make is higher. It is a sale threshold, not a cap: mines and factories keep producing past it.";
    public const string MarketMinTooltip = "Buy: below this, the market bids at the best reachable ask to restock up to it. Use it, not Make, for goods you cannot produce.";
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
        => state.Passive && handle == WarehouseHandle.IndustryMin ? PassiveMakeTooltip
            : HandleTooltip(handle, state.IndustryMinEnabled, state.MarketMaxEnabled, state.CanRecycle);

    public const string PassiveMakeTooltip =
        "Make: mines, farms and other producers that run on their own pause at this and resume below it. No industry head is needed.";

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
        long? maxAllowedMin = null,
        long massPerUnitKg = 0,
        int? axisFloor = null)
    {
        int axisMin = 0;
        int axisMax = WarehouseStockUi.LayoutCeiling(stock, queued, industryMin, marketMax, marketMin, industryMax);
        // A scale extended on release (or by a typed figure) is remembered by the tab and stays
        // until the next gesture refits it; it never undercuts the natural layout axis.
        if (axisFloor is int floor && floor > axisMax)
            axisMax = floor;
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
            Queued = queued,
            MassPerUnitKg = massPerUnitKg,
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

        state = PinAxis(state, gestureAxisMax);
        newValue = CappedRequest(state, handle, newValue);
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
    /// Move a handle to the value under a pointer on the track. The axis is frozen for the whole
    /// gesture (<paramref name="gestureAxisMax"/>, or the state's own axis when omitted): dragging
    /// into the last 10% or past the end just clamps to the current end, so no other handle
    /// moves. The scale is only refitted on release, see <see cref="FitOnRelease"/>.
    /// With <paramref name="snap"/> the value is rounded to the 1-2-5 step for that axis
    /// (<see cref="SnapStep"/>); the end of the axis is always reachable.
    /// </summary>
    public static WarehouseRangeState DragAt(
        WarehouseRangeState state,
        WarehouseHandle handle,
        double x,
        double trackLeft,
        double trackWidth,
        int? gestureAxisMax = null,
        bool snap = true)
    {
        if (!HandleEnabled(state, handle))
            return state;
        state = PinAxis(state, gestureAxisMax);
        int value = PxToValueUnclamped(x, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
        if (snap)
            value = Snap(value, SnapStep(state.AxisMax), state.AxisMin, state.AxisMax);
        return Drag(state, handle, value, gestureAxisMax);
    }

    static WarehouseRangeState PinAxis(WarehouseRangeState state, int? gestureAxisMax)
        => gestureAxisMax is int axis && axis != state.AxisMax ? state with { AxisMax = axis } : state;

    /// <summary>
    /// Drag step for an axis: the 1-2-5 × 10ⁿ step closest below axis/100 (never under 1), so
    /// axis 100 steps by 1, 200 by 2, 500 by 5, 1,000 by 10 and 100,000 by 1,000.
    /// </summary>
    public static int SnapStep(int axisMax)
    {
        long raw = Math.Max(1, (long)axisMax / 100);
        long pow = 1;
        while (pow * 10 <= raw)
            pow *= 10;
        long step = raw >= 5 * pow ? 5 * pow : raw >= 2 * pow ? 2 * pow : pow;
        return (int)Math.Min(int.MaxValue, step);
    }

    /// <summary>
    /// Round to the nearest multiple of <paramref name="step"/> and keep it on the axis. A value
    /// within half a step of the axis end lands on the end, so the end is always reachable.
    /// </summary>
    public static int Snap(int value, int step, int axisMin, int axisMax)
    {
        if (step <= 1)
            return Clamp(value, axisMin, axisMax);
        long snapped = (long)Math.Round(value / (double)step, MidpointRounding.AwayFromZero) * step;
        if (value >= axisMax || snapped >= axisMax)
            return axisMax;
        return Clamp(snapped, axisMin, axisMax);
    }

    /// <summary>
    /// Axis after a drag ends. A handle that was let go at the end of the frozen axis asks for
    /// more room: grow one <see cref="WarehouseStockUi.GrowOneStep"/> (the value stays where it
    /// was, now at a smaller fraction of the track). Any other drag refits the axis to the
    /// committed values via <see cref="WarehouseStockUi.LayoutCeiling"/>, so a Sell of 195 stays
    /// on a 200 axis and a handle pulled back lets the scale shrink. This is the only place a
    /// gesture changes the scale.
    /// </summary>
    public static WarehouseRangeState FitOnRelease(WarehouseRangeState state, int axisAtStart, WarehouseHandle? handle)
    {
        int axis;
        if (handle is { } h && HandleEnabled(state, h)
            && ValueOf(state, h) >= state.AxisMax && state.AxisMax >= axisAtStart && state.AxisMax < int.MaxValue)
            axis = WarehouseStockUi.GrowOneStep(axisAtStart);
        else
            axis = LayoutAxis(state);
        return axis == state.AxisMax ? state : state with { AxisMax = axis };
    }

    /// <summary>The axis Layout would give these values (stock headroom, tight for set bounds).</summary>
    public static int LayoutAxis(WarehouseRangeState state)
        => WarehouseStockUi.LayoutCeiling(
            state.Stock, state.Queued,
            state.IndustryMinSet ? state.IndustryMin : null,
            state.MarketMaxSet ? state.MarketMax : null,
            state.MarketMinSet ? state.MarketMin : null,
            state.IndustryMaxSet ? state.IndustryMax : null);

    /// <summary>
    /// The scale to remember for a row after a commit: the state's axis when it is wider than
    /// what Layout would pick from the committed bounds (an extension), otherwise null.
    /// </summary>
    public static int? AxisToKeep(WarehouseRangeState state)
        => state.AxisMax > LayoutAxis(state) ? state.AxisMax : null;

    /// <summary>True while a dragged handle sits at the end of the frozen axis: releasing now extends the scale.</summary>
    public static bool WouldExtendOnRelease(WarehouseRangeState state, WarehouseHandle handle)
        => HandleEnabled(state, handle) && ValueOf(state, handle) >= state.AxisMax && state.AxisMax < int.MaxValue;

    /// <summary>
    /// Set a handle to a typed figure. Not snapped. The figure may be past the axis; the scale
    /// is then widened to hold it with the usual headroom, otherwise it is refitted like a release.
    /// Order, caps and partner rules are those of <see cref="Drag"/>.
    /// </summary>
    public static WarehouseRangeState SetExact(WarehouseRangeState state, WarehouseHandle handle, long value)
    {
        if (!HandleEnabled(state, handle))
            return state;
        int requested = (int)Math.Max(0, Math.Min(value, int.MaxValue));
        int axisBefore = state.AxisMax;
        var wide = state with { AxisMax = int.MaxValue };
        var result = Drag(wide, handle, requested);
        int axis = ValueOf(result, handle) > axisBefore
            ? WarehouseStockUi.SliderCeiling(
                result.Stock, result.Queued,
                result.IndustryMinSet ? result.IndustryMin : null,
                result.MarketMaxSet ? result.MarketMax : null,
                result.MarketMinSet ? result.MarketMin : null,
                result.IndustryMaxSet ? result.IndustryMax : null)
            : LayoutAxis(result);
        axis = Math.Max(axis, WarehouseStockUi.TightCeiling(
            result.Stock, result.Queued,
            result.IndustryMinSet ? result.IndustryMin : null,
            result.MarketMaxSet ? result.MarketMax : null,
            result.MarketMinSet ? result.MarketMin : null,
            result.IndustryMaxSet ? result.IndustryMax : null));
        // Unset parked handles belong to the old scale; the next Layout re-parks them.
        return result with
        {
            AxisMax = axis,
            Stock = Clamp(result.Stock, result.AxisMin, axis),
            MarketMin = Clamp(result.MarketMin, result.AxisMin, axis),
            IndustryMin = Clamp(result.IndustryMin, result.AxisMin, axis),
            IndustryMax = Clamp(result.IndustryMax, result.AxisMin, axis),
            MarketMax = Clamp(result.MarketMax, result.AxisMin, axis),
        };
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

    /// <summary>Compact caption, e.g. "Sell 50k" or "Buy 2.5 T" (see <see cref="FormatValue"/>).</summary>
    public static string FormatBoundLabel(IEnumerable<string> names, int value, long massPerUnitKg)
        => string.Join("/", names) + " " + FormatValue(value, massPerUnitKg);

    /// <summary>
    /// Compact figure for a tag, using the existing helpers: <see cref="Stringify.Mass"/> when one
    /// unit weighs exactly 1 kg (minerals, refined goods: "850 Kg", "1.5 T", "2 KT"), otherwise
    /// <see cref="Stringify.Quantity"/> as an item count ("850", "1.5k", "2M"). Always non-empty.
    /// The exact integer stays in the tooltip.
    /// </summary>
    public static string FormatValue(int value, long massPerUnitKg)
        => massPerUnitKg == 1
            ? Stringify.Mass(value, CompactFormat)
            // Quantity switches to "k" only above 1,000 and to "M" only above 1,000,000, so a round
            // 1000 would print as "1000" and 1,000,000 as "1000k". Half a unit lifts exactly those
            // boundaries over; it is far below the two printed decimals everywhere else.
            : Stringify.Quantity(value >= 1000 ? value + 0.5 : value, CompactFormat);

    const string CompactFormat = "0.##";

    /// <summary>The exact figure for the type-in box: plain digits, no separators.</summary>
    public static string EditText(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Read a typed figure. Accepts digits with optional , _ or space separators and a decimal
    /// point, then an optional suffix: k, m, b (thousand, million, billion) on any row; on a
    /// kilogram row (<paramref name="massPerUnitKg"/> == 1) also kg, t, kt, mt, matching what
    /// <see cref="Stringify.Mass"/> prints. Parsed with the invariant culture. The result must be a
    /// whole number of units from 0 to <see cref="int.MaxValue"/>; otherwise <paramref name="error"/>
    /// says why. Never throws.
    /// </summary>
    public static bool TryParseTyped(string? text, long massPerUnitKg, out long value, out string error)
    {
        value = 0;
        error = "";
        string t = (text ?? "").Trim();
        if (t.Length == 0)
        {
            error = "Type a number, e.g. 1500 or 1.5k.";
            return false;
        }
        t = t.Replace(",", "").Replace("_", "").Replace(" ", "");
        int split = 0;
        while (split < t.Length && (char.IsDigit(t[split]) || t[split] == '.'))
            split++;
        string number = t.Substring(0, split);
        string suffix = t.Substring(split).ToLowerInvariant();
        if (number.Length == 0
            || !double.TryParse(number, System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out double parsed))
        {
            error = "Not a number: '" + (text ?? "").Trim() + "'.";
            return false;
        }
        double scale;
        switch (suffix)
        {
            case "": scale = 1; break;
            case "k": scale = 1e3; break;
            case "m": scale = 1e6; break;
            case "b": scale = 1e9; break;
            case "kg" when massPerUnitKg == 1: scale = 1; break;
            case "t" when massPerUnitKg == 1: scale = 1e3; break;
            case "kt" when massPerUnitKg == 1: scale = 1e6; break;
            case "mt" when massPerUnitKg == 1: scale = 1e9; break;
            default:
                error = "Unknown unit '" + t.Substring(split) + "'.";
                return false;
        }
        double units = parsed * scale;
        if (units > int.MaxValue)
        {
            error = "Too large: the most is " + int.MaxValue.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + ".";
            return false;
        }
        double whole = Math.Round(units);
        if (Math.Abs(units - whole) > 1e-6)
        {
            error = "Use a whole number of units.";
            return false;
        }
        value = (long)whole;
        return true;
    }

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
