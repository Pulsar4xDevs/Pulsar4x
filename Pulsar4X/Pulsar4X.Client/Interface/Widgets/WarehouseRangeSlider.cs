using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Two left/right warehouse ranges on a shared axis, using the same track, fill, and circular-handle
/// language as the component-designer min/max slider (<c>GuiHintMinMaxRange</c>). Market (buy … sell)
/// and industry (make … recycle) each have their own row so the handles do not hide behind each other
/// and can be pulled apart when they meet.
/// </summary>
public static class WarehouseRangeSlider
{
    public const float TrackHeight = 8f;
    public const float HandleRadius = 8f;
    public const float Padding = 28f;
    const float StockMarkerHalf = 5f;
    const float RowGap = 8f;

    static readonly Vector4 Track = new(0.20f, 0.20f, 0.24f, 1f);
    static readonly Vector4 MarketFill = new(0.85f, 0.55f, 0.25f, 0.55f);
    static readonly Vector4 IndustryFill = new(0.30f, 0.65f, 1.00f, 0.85f);
    static readonly Vector4 HandleOn = new(0.85f, 0.90f, 1.00f, 1f);
    static readonly Vector4 HandleOff = new(0.55f, 0.58f, 0.65f, 0.70f);
    static readonly Vector4 HandleHover = new(1f, 1f, 1f, 1f);
    static readonly Vector4 HandleOutline = new(0.10f, 0.15f, 0.25f, 1f);
    static readonly Vector4 StockMark = new(0.98f, 0.92f, 0.35f, 1f);
    static readonly Vector4 LabelOn = new(0.92f, 0.96f, 1f, 1f);
    static readonly Vector4 LabelOff = new(0.70f, 0.72f, 0.78f, 0.80f);

    static WarehouseHandle? _dragHandle;
    static string? _dragId;
    static bool _finished;

    /// <summary>True when a drag on this slider ended this frame (the tab commits on release).</summary>
    public static bool Finished => _finished;

    /// <summary>
    /// Draw the two range rows. Returns true when a bound handle was moved to a new value this frame.
    /// </summary>
    public static bool Draw(string id, ref WarehouseRangeState state)
    {
        _finished = false;
        var io = ImGui.GetIO();
        float width = ImGui.GetContentRegionAvail().X;
        if (width < 80f)
            width = 80f;

        float labelH = ImGui.GetTextLineHeight();
        float rowHeight = HandleRadius * 2f + 4f + labelH + 4f;
        float totalHeight = rowHeight * 2f + RowGap;
        var origin = ImGui.GetCursorScreenPos();
        float trackLeft = origin.X + Padding;
        float trackRight = origin.X + width - Padding;
        float trackWidth = trackRight - trackLeft;
        if (trackWidth < 1f)
        {
            ImGui.Dummy(new Vector2(width, totalHeight));
            return false;
        }

        var draw = ImGui.GetWindowDrawList();
        float marketY = origin.Y + HandleRadius + 4f;
        float industryY = marketY + rowHeight + RowGap;

        ImGui.SetCursorScreenPos(origin);
        ImGui.InvisibleButton("##" + id + "-bg", new Vector2(width, totalHeight));

        DrawRangeRow(draw, id, state, WarehouseHandle.MarketMin, WarehouseHandle.MarketMax, "Buy", "Sell",
            marketY, trackLeft, trackWidth, trackRight, MarketFill);
        DrawRangeRow(draw, id, state, WarehouseHandle.IndustryMin, WarehouseHandle.IndustryMax, "Make", "Recycle",
            industryY, trackLeft, trackWidth, trackRight, IndustryFill);

        bool changed = false;
        if (_dragId == id && _dragHandle is { } dragging && ImGui.IsMouseDown(ImGuiMouseButton.Left)
            && WarehouseRangeUi.HandleEnabled(state, dragging))
        {
            int next = WarehouseRangeUi.PxToValueUnclamped(
                io.MousePos.X, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
            var dragged = WarehouseRangeUi.Drag(state, dragging, next);
            if (dragged != state)
            {
                state = dragged;
                changed = true;
            }
        }

        if (_dragId == id && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            _finished = true;
            _dragId = null;
            _dragHandle = null;
        }

        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(width, totalHeight));
        return changed;
    }

    static void DrawRangeRow(
        ImDrawListPtr draw,
        string id,
        WarehouseRangeState state,
        WarehouseHandle leftHandle,
        WarehouseHandle rightHandle,
        string leftLabel,
        string rightLabel,
        float trackY,
        float trackLeft,
        float trackWidth,
        float trackRight,
        Vector4 fill)
    {
        uint Col(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);

        draw.AddRectFilled(
            new Vector2(trackLeft, trackY - TrackHeight * 0.5f),
            new Vector2(trackRight, trackY + TrackHeight * 0.5f),
            Col(Track), 2f);

        int low = WarehouseRangeUi.ValueOf(state, leftHandle);
        int high = WarehouseRangeUi.ValueOf(state, rightHandle);
        float lowPx = (float)WarehouseRangeUi.ValueToPx(low, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
        float highPx = (float)WarehouseRangeUi.ValueToPx(high, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
        if (highPx > lowPx)
        {
            draw.AddRectFilled(
                new Vector2(lowPx, trackY - TrackHeight * 0.5f),
                new Vector2(highPx, trackY + TrackHeight * 0.5f),
                Col(fill), 2f);
        }

        float stockX = (float)WarehouseRangeUi.ValueToPx(state.Stock, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
        draw.AddLine(
            new Vector2(stockX, trackY - TrackHeight * 0.5f - StockMarkerHalf),
            new Vector2(stockX, trackY + TrackHeight * 0.5f + StockMarkerHalf),
            Col(StockMark), 2f);

        DrawHandle(draw, id, state, leftHandle, lowPx, trackY, leftLabel, hangLeft: true);
        DrawHandle(draw, id, state, rightHandle, highPx, trackY, rightLabel, hangLeft: false);
    }

    static void MaybeTooltip(WarehouseRangeState state, WarehouseHandle handle, bool hot)
    {
        if (!hot || WarehouseRangeUi.HandleTooltip(state, handle) is not { } tip)
            return;
        ImGui.SetTooltip(tip + "\n" + WarehouseRangeUi.ValueOf(state, handle).ToString("N0"));
    }

    static void DrawHandle(
        ImDrawListPtr draw,
        string id,
        WarehouseRangeState state,
        WarehouseHandle handle,
        float x,
        float y,
        string label,
        bool hangLeft)
    {
        bool enabled = WarehouseRangeUi.HandleEnabled(state, handle);
        bool dragging = _dragId == id && _dragHandle == handle;

        ImGui.SetCursorScreenPos(new Vector2(x - HandleRadius, y - HandleRadius));
        ImGui.InvisibleButton("##" + id + "-h-" + handle, new Vector2(HandleRadius * 2f, HandleRadius * 2f));
        bool hot = dragging || ImGui.IsItemHovered();
        if (enabled && ImGui.IsItemClicked(ImGuiMouseButton.Left))
        {
            _dragId = id;
            _dragHandle = handle;
        }
        MaybeTooltip(state, handle, hot);

        string text = label + " " + WarehouseRangeUi.ValueOf(state, handle).ToString("N0");
        var size = ImGui.CalcTextSize(text);
        float textX = hangLeft ? x - size.X - 2f : x + 2f;
        float textY = y + HandleRadius + 2f;
        ImGui.SetCursorScreenPos(new Vector2(textX, textY));
        ImGui.InvisibleButton("##" + id + "-l-" + handle, size);
        hot |= dragging || ImGui.IsItemHovered();
        if (enabled && ImGui.IsItemClicked(ImGuiMouseButton.Left))
        {
            _dragId = id;
            _dragHandle = handle;
        }
        MaybeTooltip(state, handle, hot);

        uint fill = ImGui.ColorConvertFloat4ToU32(hot && enabled ? HandleHover : enabled ? HandleOn : HandleOff);
        uint outline = ImGui.ColorConvertFloat4ToU32(HandleOutline);
        draw.AddCircleFilled(new Vector2(x, y), HandleRadius, fill, 16);
        draw.AddCircle(new Vector2(x, y), HandleRadius, outline, 16, 1.2f);
        uint col = ImGui.ColorConvertFloat4ToU32(enabled ? LabelOn : LabelOff);
        draw.AddText(new Vector2(textX, textY), col, text);
    }
}
