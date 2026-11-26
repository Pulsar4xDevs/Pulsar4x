using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// One warehouse range track with four handles (buy, make, recycle, sell), using the same
/// peaked tags as the component-designer min/max slider (<c>GuiHintMinMaxRange</c>). The
/// market pair (Buy, Sell) sits above the track with peaks pointing down; the industry pair
/// (Make, Recycle) sits below with peaks pointing up. Min tags hang left of their handle and
/// max tags hang right, like the designer. Market and industry ranges are independent and may
/// overlap; a click on stacked handles is resolved by nearest-handle, then the one that opens
/// in the drag direction. Interaction uses a single hit target so a covering button cannot
/// steal the click from the handles.
/// </summary>
public static class WarehouseRangeSlider
{
    public const float TrackHeight = 8f;
    public const float HandleRadius = 8f;
    const float StockMarkerHalf = 5f;
    const float LabelPad = 2f;

    static readonly Vector4 Track = new(0.20f, 0.20f, 0.24f, 1f);
    static readonly Vector4 MarketFill = new(0.85f, 0.55f, 0.25f, 0.55f);
    static readonly Vector4 IndustryFill = new(0.30f, 0.65f, 1.00f, 0.55f);
    static readonly Vector4 MarketHandle = new(0.95f, 0.70f, 0.35f, 1f);
    static readonly Vector4 IndustryHandle = new(0.55f, 0.80f, 1.00f, 1f);
    static readonly Vector4 HandleOff = new(0.55f, 0.58f, 0.65f, 0.70f);
    static readonly Vector4 HandleHover = new(1f, 1f, 1f, 1f);
    static readonly Vector4 HandleOutline = new(0.10f, 0.15f, 0.25f, 1f);
    static readonly Vector4 StockMark = new(0.98f, 0.92f, 0.35f, 1f);
    static readonly Vector4 LabelOn = new(0.92f, 0.96f, 1f, 1f);
    static readonly Vector4 LabelOff = new(0.70f, 0.72f, 0.78f, 0.80f);
    static readonly Vector4 TagMarketBg = new(0.22f, 0.14f, 0.06f, 0.95f);
    static readonly Vector4 TagIndustryBg = new(0.10f, 0.14f, 0.22f, 0.95f);
    static readonly Vector4 TagOffBg = new(0.16f, 0.16f, 0.18f, 0.90f);

    static WarehouseHandle? _dragHandle;
    static string? _dragId;
    static float _clickX;
    static int _axisAtDragStart;
    static bool _directionLocked;
    static bool _finished;

    /// <summary>True when a drag on this slider ended this frame (the tab commits on release).</summary>
    public static bool Finished => _finished;

    /// <summary>
    /// Draw the four-handle track. Returns true when a bound handle was moved to a new value this frame.
    /// </summary>
    public static bool Draw(string id, ref WarehouseRangeState state)
    {
        _finished = false;
        var io = ImGui.GetIO();
        float width = ImGui.GetContentRegionAvail().X;
        if (width < 80f)
            width = 80f;

        var origin = ImGui.GetCursorScreenPos();
        float labelH = ImGui.GetTextLineHeight();
        float tagBoxH = labelH + PeakedLabelUi.DefaultPadY * 2f;
        const float labelGap = PeakedLabelUi.DefaultLabelGap;
        const float wrapGap = PeakedLabelUi.WrapGap;

        var tagTexts = new string[AllHandles.Length];
        var tagBoxes = new PeakedLabelBoxSize[AllHandles.Length];
        var tagHangs = new PeakedLabelHang[AllHandles.Length];
        for (int i = 0; i < AllHandles.Length; i++)
        {
            var handle = AllHandles[i];
            tagTexts[i] = WarehouseRangeUi.FormatBoundLabel(new[] { LabelOf(handle) }, WarehouseRangeUi.ValueOf(state, handle));
            tagBoxes[i] = PeakedLabelDraw.Measure(tagTexts[i]);
            tagHangs[i] = handle is WarehouseHandle.MarketMin or WarehouseHandle.IndustryMin
                ? PeakedLabelHang.HangLeft
                : PeakedLabelHang.HangRight;
        }

        // Reserve about one tag-width on each side so a Buy/Make at 0 can hang left and a
        // Sell/Recycle at the ceiling can hang right, without ClampLeft flipping their hand.
        var (trackLeft, trackRight) = PeakedLabelUi.InsetTrack(
            origin.X, origin.X + width,
            MathF.Max(PeakedLabelUi.HangOverhang(tagBoxes[IndexOf(WarehouseHandle.MarketMin)]),
                PeakedLabelUi.HangOverhang(tagBoxes[IndexOf(WarehouseHandle.IndustryMin)])),
            MathF.Max(PeakedLabelUi.HangOverhang(tagBoxes[IndexOf(WarehouseHandle.MarketMax)]),
                PeakedLabelUi.HangOverhang(tagBoxes[IndexOf(WarehouseHandle.IndustryMax)])),
            minTrack: MathF.Max(40f, HandleRadius * 2f + 4f),
            pad: LabelPad);
        float trackWidth = trackRight - trackLeft;
        float clipLeft = origin.X + LabelPad;
        float clipRight = origin.X + width - LabelPad;

        int topLines = 1;
        int bottomLines = 1;
        if (trackWidth >= 1f)
        {
            var (market, industry) = PlacePairs(state, tagBoxes, tagHangs, trackLeft, trackWidth, clipLeft, clipRight);
            topLines = LineCount(market);
            bottomLines = LineCount(industry);
        }
        float height = PeakedLabelUi.RowHeight(topLines, bottomLines, tagBoxH, HandleRadius * 2f);
        if (trackWidth < 1f)
        {
            ImGui.Dummy(new Vector2(width, height));
            return false;
        }

        float trackY = origin.Y + PeakedLabelUi.BandHeight(topLines, tagBoxH, labelGap, wrapGap) + HandleRadius;
        var draw = ImGui.GetWindowDrawList();
        uint Col(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);

        draw.AddRectFilled(
            new Vector2(trackLeft, trackY - TrackHeight * 0.5f),
            new Vector2(trackRight, trackY + TrackHeight * 0.5f),
            Col(Track), 2f);

        DrawBand(draw, state, WarehouseHandle.MarketMin, WarehouseHandle.MarketMax, trackY, trackLeft, trackWidth, MarketFill);
        DrawBand(draw, state, WarehouseHandle.IndustryMin, WarehouseHandle.IndustryMax, trackY, trackLeft, trackWidth, IndustryFill);

        float stockX = (float)WarehouseRangeUi.ValueToPx(state.Stock, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
        draw.AddLine(
            new Vector2(stockX, trackY - TrackHeight * 0.5f - StockMarkerHalf),
            new Vector2(stockX, trackY + TrackHeight * 0.5f + StockMarkerHalf),
            Col(StockMark), 2f);

        // One hit target for the whole widget. A covering button submitted *before* per-handle
        // buttons would win ImGui's first-item hover test and make every handle un-draggable.
        ImGui.SetCursorScreenPos(origin);
        ImGui.InvisibleButton("##" + id, new Vector2(width, height));
        bool active = ImGui.IsItemActive();
        bool activated = ImGui.IsItemActivated();
        bool deactivated = ImGui.IsItemDeactivated();
        bool hot = ImGui.IsItemHovered();

        if (activated && _dragId != id)
        {
            // Freeze the axis baseline for this press. A layout flicker that deactivates and
            // reactivates the button must not start a second growth step mid-gesture.
            _dragId = id;
            _clickX = io.MousePos.X;
            _axisAtDragStart = state.AxisMax;
            _directionLocked = false;
            _dragHandle = WarehouseRangeUi.HitHandle(state, _clickX, trackLeft, trackWidth, HandleRadius);
        }

        bool changed = false;
        if (_dragId == id && active)
        {
            int dir = 0;
            if (Math.Abs(io.MousePos.X - _clickX) >= 2f)
                dir = io.MousePos.X >= _clickX ? 1 : -1;

            if (!_directionLocked && dir != 0)
            {
                var picked = WarehouseRangeUi.HitHandle(state, _clickX, trackLeft, trackWidth, HandleRadius, dir);
                if (picked != null)
                    _dragHandle = picked;
                _directionLocked = true;
            }

            if (_dragHandle is { } dragging && WarehouseRangeUi.HandleEnabled(state, dragging))
            {
                int next = WarehouseRangeUi.PxToValueUnclamped(
                    io.MousePos.X, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
                var dragged = WarehouseRangeUi.Drag(state, dragging, next, _axisAtDragStart);
                if (dragged != state)
                {
                    state = dragged;
                    changed = true;
                }
            }
        }

        if (_dragId == id && !io.MouseDown[0] && (deactivated || !active))
        {
            _finished = true;
            _dragId = null;
            _dragHandle = null;
            _directionLocked = false;
        }

        foreach (var handle in AllHandles)
            DrawHandle(draw, id, state, handle, trackY, trackLeft, trackWidth, hot);

        for (int i = 0; i < AllHandles.Length; i++)
        {
            var handle = AllHandles[i];
            tagTexts[i] = WarehouseRangeUi.FormatBoundLabel(new[] { LabelOf(handle) }, WarehouseRangeUi.ValueOf(state, handle));
            tagBoxes[i] = PeakedLabelDraw.Measure(tagTexts[i]);
        }
        var (marketTags, industryTags) = PlacePairs(state, tagBoxes, tagHangs, trackLeft, trackWidth, clipLeft, clipRight);
        topLines = LineCount(marketTags);
        bottomLines = LineCount(industryTags);
        height = PeakedLabelUi.RowHeight(topLines, bottomLines, tagBoxH, HandleRadius * 2f);

        float marketEdgeY = trackY - HandleRadius - labelGap;
        float industryEdgeY = trackY + HandleRadius + labelGap;
        DrawTagRow(draw, Col, state, tagTexts, marketTags, marketEdgeY, tagBoxH, wrapGap, PeakedLabelPointing.Down);
        DrawTagRow(draw, Col, state, tagTexts, industryTags, industryEdgeY, tagBoxH, wrapGap, PeakedLabelPointing.Up);

        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(width, height));
        return changed;

    }

    static readonly WarehouseHandle[] AllHandles =
    {
        WarehouseHandle.MarketMin,
        WarehouseHandle.IndustryMin,
        WarehouseHandle.IndustryMax,
        WarehouseHandle.MarketMax,
    };


    static int IndexOf(WarehouseHandle handle)
    {
        for (int i = 0; i < AllHandles.Length; i++)
        {
            if (AllHandles[i] == handle)
                return i;
        }
        return 0;
    }

    static int LineCount(IReadOnlyList<PeakedLabelPlacement> placed)
    {
        int lines = 1;
        foreach (var p in placed)
        {
            if (p.Line + 1 > lines)
                lines = p.Line + 1;
        }
        return lines;
    }

    static (List<PeakedLabelPlacement> market, List<PeakedLabelPlacement> industry) PlacePairs(
        WarehouseRangeState state,
        PeakedLabelBoxSize[] boxes,
        PeakedLabelHang[] hangs,
        float trackLeft, float trackWidth,
        float clipLeft, float clipRight)
    {
        var marketSpecs = new List<PeakedLabelSpec>();
        var industrySpecs = new List<PeakedLabelSpec>();
        for (int i = 0; i < AllHandles.Length; i++)
        {
            var handle = AllHandles[i];
            float hx = (float)WarehouseRangeUi.ValueToPx(
                WarehouseRangeUi.ValueOf(state, handle), state.AxisMin, state.AxisMax, trackLeft, trackWidth);
            var spec = new PeakedLabelSpec(hx, boxes[i], hangs[i], i);
            if (IsMarket(handle))
                marketSpecs.Add(spec);
            else
                industrySpecs.Add(spec);
        }
        return (
            new List<PeakedLabelPlacement>(PeakedLabelUi.Place(marketSpecs, clipLeft, clipRight, 4f)),
            new List<PeakedLabelPlacement>(PeakedLabelUi.Place(industrySpecs, clipLeft, clipRight, 4f)));
    }

    static void DrawTagRow(
        ImDrawListPtr draw,
        System.Func<Vector4, uint> Col,
        WarehouseRangeState state,
        string[] tagTexts,
        IReadOnlyList<PeakedLabelPlacement> placements,
        float boxEdgeY,
        float tagBoxH,
        float wrapGap,
        PeakedLabelPointing pointing)
    {
        foreach (var placed in placements)
        {
            var handle = AllHandles[placed.Index];
            bool enabled = WarehouseRangeUi.HandleEnabled(state, handle);
            bool market = IsMarket(handle);
            uint bg, border, textCol;
            if (!enabled)
            {
                bg = Col(TagOffBg);
                border = Col(HandleOff);
                textCol = Col(LabelOff);
            }
            else if (market)
            {
                bg = Col(TagMarketBg);
                border = Col(MarketHandle);
                textCol = Col(LabelOn);
            }
            else
            {
                bg = Col(TagIndustryBg);
                border = Col(IndustryHandle);
                textCol = Col(LabelOn);
            }

            // Line 0 is nearest the track; further lines step away from it.
            float edge = pointing == PeakedLabelPointing.Down
                ? boxEdgeY - placed.Line * (tagBoxH + wrapGap)
                : boxEdgeY + placed.Line * (tagBoxH + wrapGap);
            PeakedLabelDraw.Draw(
                draw, placed.PeakX, edge, PeakedLabelUi.PeakOverhang,
                PeakedLabelUi.DefaultPadX, PeakedLabelUi.DefaultPadY,
                placed.Left, tagTexts[placed.Index], bg, border, textCol, pointing);
        }
    }

    static void DrawBand(
        ImDrawListPtr draw,
        WarehouseRangeState state,
        WarehouseHandle left,
        WarehouseHandle right,
        float trackY,
        float trackLeft,
        float trackWidth,
        Vector4 fill)
    {
        int low = WarehouseRangeUi.ValueOf(state, left);
        int high = WarehouseRangeUi.ValueOf(state, right);
        float lowPx = (float)WarehouseRangeUi.ValueToPx(low, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
        float highPx = (float)WarehouseRangeUi.ValueToPx(high, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
        if (highPx > lowPx)
        {
            draw.AddRectFilled(
                new Vector2(lowPx, trackY - TrackHeight * 0.5f),
                new Vector2(highPx, trackY + TrackHeight * 0.5f),
                ImGui.ColorConvertFloat4ToU32(fill), 2f);
        }
    }

    static void DrawHandle(
        ImDrawListPtr draw,
        string id,
        WarehouseRangeState state,
        WarehouseHandle handle,
        float trackY,
        float trackLeft,
        float trackWidth,
        bool widgetHot)
    {
        bool enabled = WarehouseRangeUi.HandleEnabled(state, handle);
        bool dragging = _dragId == id && _dragHandle == handle;
        float x = (float)WarehouseRangeUi.ValueToPx(
            WarehouseRangeUi.ValueOf(state, handle), state.AxisMin, state.AxisMax, trackLeft, trackWidth);

        bool overHandle = widgetHot && Math.Abs(ImGui.GetIO().MousePos.X - x) <= HandleRadius
                          && Math.Abs(ImGui.GetIO().MousePos.Y - trackY) <= HandleRadius;
        bool hot = dragging || overHandle;

        if (hot && WarehouseRangeUi.HandleTooltip(state, handle) is { } tip)
            ImGui.SetTooltip(tip + "\n" + WarehouseRangeUi.ValueOf(state, handle).ToString("N0"));

        uint fill = ImGui.ColorConvertFloat4ToU32(
            !enabled ? HandleOff : hot ? HandleHover : IsMarket(handle) ? MarketHandle : IndustryHandle);
        uint outline = ImGui.ColorConvertFloat4ToU32(HandleOutline);
        draw.AddCircleFilled(new Vector2(x, trackY), HandleRadius, fill, 16);
        draw.AddCircle(new Vector2(x, trackY), HandleRadius, outline, 16, 1.2f);
    }

    static bool IsMarket(WarehouseHandle handle)
        => handle is WarehouseHandle.MarketMin or WarehouseHandle.MarketMax;

    static string LabelOf(WarehouseHandle handle)
        => handle switch
        {
            WarehouseHandle.MarketMin => "Buy",
            WarehouseHandle.IndustryMin => "Make",
            WarehouseHandle.IndustryMax => "Recycle",
            WarehouseHandle.MarketMax => "Sell",
            _ => "",
        };
}
