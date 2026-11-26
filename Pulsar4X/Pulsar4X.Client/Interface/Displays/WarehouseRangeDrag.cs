using System;

namespace Pulsar4X.Client;

/// <summary>How a warehouse slider gesture started.</summary>
public enum WarehouseDragKind
{
    Handle,
    Tag,
    MarketBand,
    IndustryBand,
}

/// <summary>
/// One pointer's warehouse-slider drag. All press, move, and release state is keyed by
/// widget id (the row <c>CargoId</c>). Only that widget may apply the pointer or finish
/// a commit; a second row cannot steal or end the gesture.
/// </summary>
public sealed class WarehouseRangeDrag
{
    public string? Id { get; private set; }
    public WarehouseHandle? Handle { get; private set; }
    public WarehouseDragKind Kind { get; private set; }
    public int AxisAtStart { get; private set; }
    public float ClickX { get; private set; }
    public float LastX { get; private set; }
    public float GrabOffset { get; private set; }
    public bool DirectionLocked { get; private set; }
    public int PairMinAtStart { get; private set; }
    public int PairMaxAtStart { get; private set; }
    public int ClickValue { get; private set; }

    /// <summary>The widget id whose drag ended in the last <see cref="TryRelease"/>; otherwise null.</summary>
    public string? FinishedId { get; private set; }

    public bool IsDragging(string id) => Id != null && Id == id;

    public bool IsBand => Kind is WarehouseDragKind.MarketBand or WarehouseDragKind.IndustryBand;

    public void ClearFinished() => FinishedId = null;

    /// <summary>
    /// Start a drag for <paramref name="id"/> if no other widget is already being dragged.
    /// Re-activating the same widget mid-gesture keeps the frozen axis baseline.
    /// A tag or band grab locks the target so <see cref="Move"/> will not re-pick by direction.
    /// <paramref name="grabOffset"/> is handlePx − clickX, so the value does not jump on press.
    /// </summary>
    public void Begin(string id, float x, int axisMax, WarehouseHandle? handle)
        => Begin(id, x, axisMax, handle, grabOffset: 0f, WarehouseDragKind.Handle);

    public void Begin(
        string id,
        float x,
        int axisMax,
        WarehouseHandle? handle,
        float grabOffset,
        WarehouseDragKind kind,
        int pairMin = 0,
        int pairMax = 0,
        int clickValue = 0)
    {
        if (Id != null)
            return;
        Id = id;
        ClickX = x;
        LastX = x;
        GrabOffset = grabOffset;
        AxisAtStart = axisMax;
        Handle = handle;
        Kind = kind;
        DirectionLocked = kind != WarehouseDragKind.Handle;
        PairMinAtStart = pairMin;
        PairMaxAtStart = pairMax;
        ClickValue = clickValue;
        FinishedId = null;
    }

    public WarehouseRangeState Move(
        string id,
        WarehouseRangeState state,
        float x,
        float trackLeft,
        float trackWidth,
        float handleRadius)
    {
        if (!IsDragging(id))
            return state;
        LastX = x;
        int dir = 0;
        if (Math.Abs(x - ClickX) >= 2f)
            dir = x >= ClickX ? 1 : -1;
        if (!DirectionLocked && dir != 0)
        {
            var picked = WarehouseRangeUi.HitHandle(state, ClickX, trackLeft, trackWidth, handleRadius, dir);
            if (picked != null)
                Handle = picked;
            DirectionLocked = true;
        }
        return Apply(state, trackLeft, trackWidth);
    }

    /// <summary>
    /// End the drag for <paramref name="id"/> only. Applies the last press-time pointer on the
    /// fitted axis and reports <see cref="FinishedId"/>. Other widgets are left unchanged.
    /// </summary>
    public bool TryRelease(string id, ref WarehouseRangeState state, float trackLeft, float trackWidth)
    {
        if (!IsDragging(id))
            return false;
        state = Apply(state, trackLeft, trackWidth);
        FinishedId = id;
        Id = null;
        Handle = null;
        DirectionLocked = false;
        Kind = WarehouseDragKind.Handle;
        return true;
    }

    WarehouseRangeState Apply(WarehouseRangeState state, float trackLeft, float trackWidth)
    {
        if (IsBand)
        {
            int now = WarehouseRangeUi.PxToValueUnclamped(
                LastX, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
            int delta = now - ClickValue;
            bool market = Kind == WarehouseDragKind.MarketBand;
            // Restore the press-time pair, then shift, so rounding cannot creep.
            var reset = market
                ? state with { MarketMin = PairMinAtStart, MarketMax = PairMaxAtStart, MarketMinSet = true, MarketMaxSet = true }
                : state with { IndustryMin = PairMinAtStart, IndustryMax = PairMaxAtStart, IndustryMinSet = true, IndustryMaxSet = true };
            return WarehouseRangeUi.ShiftPair(reset, market, delta);
        }

        if (Handle is { } handle && WarehouseRangeUi.HandleEnabled(state, handle))
            return WarehouseRangeUi.DragAt(state, handle, LastX + GrabOffset, trackLeft, trackWidth, AxisAtStart);
        return state;
    }
}
