using System;

namespace Pulsar4X.Client;

/// <summary>
/// One pointer's warehouse-slider drag. All press, move, and release state is keyed by
/// widget id (the row <c>CargoId</c>). Only that widget may apply the pointer or finish
/// a commit; a second row cannot steal or end the gesture.
/// </summary>
public sealed class WarehouseRangeDrag
{
    public string? Id { get; private set; }
    public WarehouseHandle? Handle { get; private set; }
    public int AxisAtStart { get; private set; }
    public float ClickX { get; private set; }
    public float LastX { get; private set; }
    public bool DirectionLocked { get; private set; }

    /// <summary>The widget id whose drag ended in the last <see cref="TryRelease"/>; otherwise null.</summary>
    public string? FinishedId { get; private set; }

    public bool IsDragging(string id) => Id != null && Id == id;

    public void ClearFinished() => FinishedId = null;

    /// <summary>
    /// Start a drag for <paramref name="id"/> if no other widget is already being dragged.
    /// Re-activating the same widget mid-gesture keeps the frozen axis baseline.
    /// </summary>
    public void Begin(string id, float x, int axisMax, WarehouseHandle? handle)
    {
        if (Id != null)
            return;
        Id = id;
        ClickX = x;
        LastX = x;
        AxisAtStart = axisMax;
        Handle = handle;
        DirectionLocked = false;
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
        return true;
    }

    WarehouseRangeState Apply(WarehouseRangeState state, float trackLeft, float trackWidth)
    {
        if (Handle is { } handle && WarehouseRangeUi.HandleEnabled(state, handle))
            return WarehouseRangeUi.DragAt(state, handle, LastX, trackLeft, trackWidth, AxisAtStart);
        return state;
    }
}
