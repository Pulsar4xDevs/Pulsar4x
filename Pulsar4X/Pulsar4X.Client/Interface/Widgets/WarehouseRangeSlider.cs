using System;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// One-line four-handle warehouse slider, using the same track, fill, and circular-handle language as
/// the component-designer min/max range slider (<c>GuiHintMinMaxRange</c>).
/// </summary>
public static class WarehouseRangeSlider
{
    public const float TrackHeight = 8f;
    public const float HandleRadius = 8f;
    public const float Padding = 28f;
    const float StockMarkerHalf = 5f;

    static readonly Vector4 Track = new(0.20f, 0.20f, 0.24f, 1f);
    static readonly Vector4 BuyZone = new(0.35f, 0.45f, 0.85f, 0.50f);
    static readonly Vector4 MakeZone = new(0.25f, 0.55f, 0.32f, 0.55f);
    static readonly Vector4 HoldZone = new(0.30f, 0.65f, 1.00f, 0.85f);
    static readonly Vector4 RecycleZone = new(0.75f, 0.35f, 0.40f, 0.50f);
    static readonly Vector4 SellZone = new(0.85f, 0.55f, 0.25f, 0.55f);
    static readonly Vector4 HandleOn = new(0.85f, 0.90f, 1.00f, 1f);
    static readonly Vector4 HandleOff = new(0.55f, 0.58f, 0.65f, 0.70f);
    static readonly Vector4 HandleHover = new(1f, 1f, 1f, 1f);
    static readonly Vector4 HandleOutline = new(0.10f, 0.15f, 0.25f, 1f);
    static readonly Vector4 StockMark = new(0.98f, 0.92f, 0.35f, 1f);
    static readonly Vector4 LabelOn = new(0.92f, 0.96f, 1f, 1f);
    static readonly Vector4 LabelOff = new(0.70f, 0.72f, 0.78f, 0.80f);

    static WarehouseHandle? _dragHandle;
    static string? _dragId;

    /// <summary>
    /// Draw the slider. Returns true when a bound handle was released or moved to a new value this frame.
    /// </summary>
    public static bool Draw(string id, ref WarehouseRangeState state)
    {
        var io = ImGui.GetIO();
        float width = ImGui.GetContentRegionAvail().X;
        if (width < 80f)
            width = 80f;

        float rowHeight = HandleRadius * 2f + 4f + ImGui.GetTextLineHeight() + 4f;
        var cursor = ImGui.GetCursorScreenPos();
        float trackY = cursor.Y + HandleRadius + 4f;
        float trackLeft = cursor.X + Padding;
        float trackRight = cursor.X + width - Padding;
        float trackWidth = trackRight - trackLeft;
        if (trackWidth < 1f)
        {
            ImGui.Dummy(new Vector2(width, rowHeight));
            return false;
        }

        ImGui.InvisibleButton("##" + id, new Vector2(width, rowHeight));
        bool hovered = ImGui.IsItemHovered();
        bool active = ImGui.IsItemActive();
        var draw = ImGui.GetWindowDrawList();

        int axisMin = state.AxisMin;
        int axisMax = state.AxisMax;
        float Px(int value) => (float)WarehouseRangeUi.ValueToPx(
            value, axisMin, axisMax, trackLeft, trackWidth);

        uint Col(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);

        draw.AddRectFilled(
            new Vector2(trackLeft, trackY - TrackHeight * 0.5f),
            new Vector2(trackRight, trackY + TrackHeight * 0.5f),
            Col(Track), 2f);

        if (state.MarketMinSet && state.MarketMin > state.AxisMin)
        {
            draw.AddRectFilled(
                new Vector2(trackLeft, trackY - TrackHeight * 0.5f),
                new Vector2(Px(state.MarketMin), trackY + TrackHeight * 0.5f),
                Col(BuyZone), 2f);
        }

        if (state.IndustryMinSet && state.IndustryMin > state.AxisMin)
        {
            draw.AddRectFilled(
                new Vector2(trackLeft, trackY - TrackHeight * 0.5f),
                new Vector2(Px(state.IndustryMin), trackY + TrackHeight * 0.5f),
                Col(MakeZone), 2f);
        }

        int holdLeft = state.IndustryMinSet ? state.IndustryMin : state.AxisMin;
        int holdRight = state.IndustryMaxSet ? state.IndustryMax
            : state.MarketMaxSet ? state.MarketMax : state.AxisMax;
        if (holdRight > holdLeft)
        {
            draw.AddRectFilled(
                new Vector2(Px(holdLeft), trackY - TrackHeight * 0.5f),
                new Vector2(Px(holdRight), trackY + TrackHeight * 0.5f),
                Col(HoldZone), 2f);
        }

        if (state.IndustryMaxSet && state.MarketMaxSet && state.MarketMax > state.IndustryMax)
        {
            draw.AddRectFilled(
                new Vector2(Px(state.IndustryMax), trackY - TrackHeight * 0.5f),
                new Vector2(Px(state.MarketMax), trackY + TrackHeight * 0.5f),
                Col(RecycleZone), 2f);
        }

        if (state.MarketMaxSet && state.MarketMax < state.AxisMax)
        {
            draw.AddRectFilled(
                new Vector2(Px(state.MarketMax), trackY - TrackHeight * 0.5f),
                new Vector2(trackRight, trackY + TrackHeight * 0.5f),
                Col(SellZone), 2f);
        }

        float stockX = Px(state.Stock);
        draw.AddLine(
            new Vector2(stockX, trackY - TrackHeight * 0.5f - StockMarkerHalf),
            new Vector2(stockX, trackY + TrackHeight * 0.5f + StockMarkerHalf),
            Col(StockMark), 2f);

        bool changed = false;
        float mouseX = io.MousePos.X;
        var hit = WarehouseRangeUi.HitHandle(state, mouseX, trackLeft, trackWidth, HandleRadius + 2f);

        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && hit is { } start)
        {
            _dragId = id;
            _dragHandle = start;
        }

        if (_dragId == id && _dragHandle is { } dragging && active && WarehouseRangeUi.HandleEnabled(state, dragging))
        {
            int next = WarehouseRangeUi.PxToValue(mouseX, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
            var dragged = WarehouseRangeUi.Drag(state, dragging, next);
            if (dragged != state)
            {
                state = dragged;
                changed = true;
            }
        }

        if (_dragId == id && !active && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            _dragId = null;
            _dragHandle = null;
        }

        var hoverHandle = _dragId == id && _dragHandle is { } held ? held : (hovered ? hit : null);
        DrawHandle(draw, state, WarehouseHandle.MarketMin, Px(state.MarketMin), trackY, hoverHandle, "Buy");
        DrawHandle(draw, state, WarehouseHandle.IndustryMin, Px(state.IndustryMin), trackY, hoverHandle, "Make");
        DrawHandle(draw, state, WarehouseHandle.IndustryMax, Px(state.IndustryMax), trackY, hoverHandle, "Recycle");
        DrawHandle(draw, state, WarehouseHandle.MarketMax, Px(state.MarketMax), trackY, hoverHandle, "Sell");

        if (hovered && hoverHandle is { } tipHandle
            && WarehouseRangeUi.HandleTooltip(state, tipHandle) is { } tip)
        {
            ImGui.SetTooltip(tip + "\n" + WarehouseRangeUi.ValueOf(state, tipHandle).ToString("N0"));
        }
        else if (hovered)
        {
            ImGui.SetTooltip("Stock " + state.Stock.ToString("N0"));
        }

        return changed;
    }

    static void DrawHandle(
        ImDrawListPtr draw,
        WarehouseRangeState state,
        WarehouseHandle handle,
        float x,
        float y,
        WarehouseHandle? hover,
        string label)
    {
        bool enabled = WarehouseRangeUi.HandleEnabled(state, handle);
        bool hot = hover == handle;
        uint fill = ImGui.ColorConvertFloat4ToU32(hot && enabled ? HandleHover : enabled ? HandleOn : HandleOff);
        uint outline = ImGui.ColorConvertFloat4ToU32(HandleOutline);
        draw.AddCircleFilled(new Vector2(x, y), HandleRadius, fill, 16);
        draw.AddCircle(new Vector2(x, y), HandleRadius, outline, 16, 1.2f);

        string text = label + " " + WarehouseRangeUi.ValueOf(state, handle).ToString("N0");
        var size = ImGui.CalcTextSize(text);
        float textX = x - size.X * 0.5f;
        float textY = y + HandleRadius + 2f;
        uint col = ImGui.ColorConvertFloat4ToU32(enabled ? LabelOn : LabelOff);
        draw.AddText(new Vector2(textX, textY), col, text);
    }
}
