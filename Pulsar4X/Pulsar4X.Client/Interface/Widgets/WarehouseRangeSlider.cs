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

    static readonly WarehouseRangeDrag _drag = new();

    // Type-in box (Ctrl-click or double-click a tag or handle). One at a time, keyed by row id.
    static string? _editId;
    static WarehouseHandle _editHandle;
    static string _editText = "";
    static string _editError = "";
    static bool _editFocus;
    static int _editFrames;
    static string? _typedFinishedId;

    /// <summary>Dev autotest: the screen centre of each row's Make tag as last drawn, by row id, so a script can double-click it.</summary>
    internal static readonly Dictionary<string, Vector2> MakeTagCentres = new();

    /// <summary>
    /// The CargoId whose drag ended, or whose typed figure was accepted, in the last
    /// <see cref="Draw"/> call; otherwise null. The tab commits on this.
    /// </summary>
    public static string? FinishedId => _drag.FinishedId ?? _typedFinishedId;

    /// <summary>True when a drag on this slider ended this frame (the tab commits on release).</summary>
    public static bool Finished => FinishedId != null;

    /// <summary>
    /// Draw the four-handle track. Returns true when a bound handle was moved to a new value this frame.
    /// </summary>
    public static bool Draw(string id, ref WarehouseRangeState state, IReadOnlyList<(WarehouseHandle Handle, long Value)>? ghosts = null)
    {
        _drag.ClearFinished();
        _typedFinishedId = null;
        var io = ImGui.GetIO();
        float width = ImGui.GetContentRegionAvail().X;
        if (width < 80f)
            width = 80f;

        var origin = ImGui.GetCursorScreenPos();
        float labelH = ImGui.GetTextLineHeight();
        float tagBoxH = labelH + PeakedLabelUi.DefaultPadY * 2f;
        const float labelGap = PeakedLabelUi.DefaultLabelGap;
        const float wrapGap = PeakedLabelUi.WrapGap;

        PeakedLabelBoxSize Measure(string text) => PeakedLabelDraw.Measure(text);
        var tagBoxes = new Dictionary<WarehouseHandle, PeakedLabelBoxSize>();
        foreach (var handle in WarehouseTagLayout.Handles)
        {
            tagBoxes[handle] = Measure(WarehouseTagLayout.Caption(handle, WarehouseRangeUi.ValueOf(state, handle), state.MassPerUnitKg));
        }

        // Reserve about one tag-width on each side so a Buy/Make at 0 can hang left and a
        // Sell/Recycle at the ceiling can hang right, without ClampLeft flipping their hand.
        // ContentRegionAvail already excludes the child scrollbar; a little extra right pad
        // keeps a HangRight Sell tag from sitting against that bar.
        const float scrollbarPad = 4f;
        float rightHang = MathF.Max(
            PeakedLabelUi.HangOverhang(tagBoxes[WarehouseHandle.MarketMax]),
            PeakedLabelUi.HangOverhang(tagBoxes[WarehouseHandle.IndustryMax]));
        var (trackLeft, trackRight) = PeakedLabelUi.InsetTrack(
            origin.X, origin.X + width,
            MathF.Max(PeakedLabelUi.HangOverhang(tagBoxes[WarehouseHandle.MarketMin]),
                PeakedLabelUi.HangOverhang(tagBoxes[WarehouseHandle.IndustryMin])),
            rightHang + scrollbarPad,
            minTrack: MathF.Max(40f, HandleRadius * 2f + 4f),
            pad: LabelPad);
        float trackWidth = trackRight - trackLeft;
        float clipLeft = origin.X + LabelPad;
        float clipRight = origin.X + width - LabelPad - scrollbarPad;

        int topLines = 1;
        int bottomLines = 1;
        IReadOnlyList<WarehouseTagLayout.PlacedTag> market = Array.Empty<WarehouseTagLayout.PlacedTag>();
        IReadOnlyList<WarehouseTagLayout.PlacedTag> industry = Array.Empty<WarehouseTagLayout.PlacedTag>();
        if (trackWidth >= 1f)
        {
            (market, industry) = WarehouseTagLayout.PlaceBands(
                state, Measure, trackLeft, trackWidth, clipLeft, clipRight);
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
        float marketEdgeY = trackY - HandleRadius - labelGap;
        float industryEdgeY = trackY + HandleRadius + labelGap;

        // One hit target for the whole widget. A covering button submitted *before* per-handle
        // buttons would win ImGui's first-item hover test and make every handle un-draggable.
        // Apply the pointer before painting so fills, handles, and tags share one axis this frame.
        ImGui.SetCursorScreenPos(origin);
        ImGui.InvisibleButton("##" + id, new Vector2(width, height));
        bool active = ImGui.IsItemActive();
        bool activated = ImGui.IsItemActivated();
        bool deactivated = ImGui.IsItemDeactivated();
        bool hot = ImGui.IsItemHovered();

        var hoverTag = WarehouseTagLayout.HitTag(
            market, industry, io.MousePos.X, io.MousePos.Y,
            marketEdgeY, industryEdgeY, tagBoxH, wrapGap, enabledOnly: false);
        var grabTag = hoverTag is { } ht && ht.Enabled ? hoverTag : null;
        var hoverHandle = WarehouseRangeUi.HitHandle(
            state, io.MousePos.X, trackLeft, trackWidth, HandleRadius);
        var hoverBand = grabTag == null && hoverHandle == null
            ? WarehouseRangeUi.HitBand(
                state, io.MousePos.X, io.MousePos.Y, trackLeft, trackWidth,
                trackY, TrackHeight, HandleRadius)
            : null;

        if (hot)
        {
            if (grabTag != null || hoverHandle != null || hoverBand != null)
                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
            if (hoverTag is { } tipTag)
            {
                string? tip = WarehouseRangeUi.HandleTooltip(state, tipTag.Handle);
                if (tipTag.Enabled)
                    tip = (tip ?? "Drag to set this bound.") + "\n" + tipTag.Value.ToString("N0")
                        + "\nCtrl-click or double-click to type a figure. Hold Alt to drag without snapping.";
                if (tip != null)
                    PlainText.Tooltip(tip);
            }
            else if (hoverBand == WarehouseDragKind.MarketBand)
                ImGui.SetTooltip("Drag to shift buy and sell together");
            else if (hoverBand == WarehouseDragKind.IndustryBand)
                ImGui.SetTooltip("Drag to shift make and recycle together");
        }
        if (_drag.IsDragging(id))
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);

        // Ctrl-click or double-click a value to type an exact figure instead of dragging.
        WarehouseHandle? editTarget = grabTag is { } et ? et.Handle
            : hoverHandle is { } eh && WarehouseRangeUi.HandleEnabled(state, eh) ? eh : null;
        bool startEdit = activated && editTarget != null && !_drag.IsDragging(id)
                         && (io.KeyCtrl || ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left));
        if (startEdit)
        {
            _editId = id;
            _editHandle = editTarget!.Value;
            _editText = WarehouseRangeUi.EditText(WarehouseRangeUi.ValueOf(state, _editHandle));
            _editError = "";
            _editFocus = true;
            _editFrames = 0;
        }

        if (activated && !startEdit)
        {
            // Freeze the axis baseline for this press. A layout flicker that deactivates and
            // reactivates the same widget must not start a second growth step mid-gesture,
            // and a second row cannot steal an in-flight drag. Tags are tested before handles
            // so a hanging label grabs its own handle; a tag grab locks that handle.
            var pick = PickDrag(state, grabTag, hoverHandle, hoverBand,
                io.MousePos.X, trackLeft, trackWidth);
            _drag.Begin(
                id, io.MousePos.X, state.AxisMax, pick.handle,
                pick.grabOffset, pick.kind, pick.pairMin, pick.pairMax, pick.clickValue);
        }

        bool changed = false;
        if (_drag.IsDragging(id) && active)
        {
            var dragged = _drag.Move(id, state, io.MousePos.X, trackLeft, trackWidth, HandleRadius, snap: !io.KeyAlt);
            if (dragged != state)
            {
                state = dragged;
                changed = true;
            }
        }

        if (_drag.IsDragging(id) && active && _drag.Moved && _drag.Handle is { } held
            && WarehouseRangeUi.WouldExtendOnRelease(state, held))
            ImGui.SetTooltip("Release to extend the scale");

        // On release, only this widget may apply the last press-time pointer and finish.
        // A later (or earlier) row must not see the mouse-up and commit with shared state.
        if (_drag.IsDragging(id) && !io.MouseDown[0] && (deactivated || !active))
        {
            var before = state;
            if (_drag.TryRelease(id, ref state, trackLeft, trackWidth) && state != before)
                changed = true;
        }

        var draw = ImGui.GetWindowDrawList();
        uint Col(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);

        draw.AddRectFilled(
            new Vector2(trackLeft, trackY - TrackHeight * 0.5f),
            new Vector2(trackRight, trackY + TrackHeight * 0.5f),
            Col(Track), 2f);

        DrawBand(draw, state, WarehouseHandle.MarketMin, WarehouseHandle.MarketMax, trackY, trackLeft, trackWidth, MarketFill);
        if (state.CanRecycle)
            DrawBand(draw, state, WarehouseHandle.IndustryMin, WarehouseHandle.IndustryMax, trackY, trackLeft, trackWidth, IndustryFill);

        // The administrator's recommendation: faint hollow markers behind the real handles.
        if (ghosts != null)
            foreach (var (handle, value) in ghosts)
            {
                double shown = Math.Clamp((double)value, state.AxisMin, state.AxisMax);
                float gx = (float)WarehouseRangeUi.ValueToPx(shown, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
                bool isMarket = WarehouseTagLayout.IsMarket(handle);
                var tint = isMarket ? MarketHandle : IndustryHandle;
                draw.AddCircleFilled(new Vector2(gx, trackY), HandleRadius + 2f, Col(tint with { W = 0.18f }), 16);
                draw.AddCircle(new Vector2(gx, trackY), HandleRadius + 2f, Col(tint with { W = 0.55f }), 16, 1.5f);
                float dir = isMarket ? -1f : 1f;
                draw.AddTriangleFilled(new Vector2(gx, trackY + dir * (HandleRadius + 3f)),
                    new Vector2(gx - 4f, trackY + dir * (HandleRadius + 9f)), new Vector2(gx + 4f, trackY + dir * (HandleRadius + 9f)),
                    Col(tint with { W = 0.5f }));
                if (hot && hoverTag == null && hoverHandle == null && Math.Abs(io.MousePos.X - gx) <= HandleRadius + 2f
                    && Math.Abs(io.MousePos.Y - trackY) <= HandleRadius + 9f)
                    PlainText.Tooltip("Administrator recommends " + WarehouseTagLayout.Caption(handle, (int)Math.Min(int.MaxValue, value), state.MassPerUnitKg));
            }

        float stockX = (float)WarehouseRangeUi.ValueToPx(state.Stock, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
        draw.AddLine(
            new Vector2(stockX, trackY - TrackHeight * 0.5f - StockMarkerHalf),
            new Vector2(stockX, trackY + TrackHeight * 0.5f + StockMarkerHalf),
            Col(StockMark), 2f);

        foreach (var handle in WarehouseTagLayout.HandlesFor(state))
            DrawHandle(draw, id, state, handle, trackY, trackLeft, trackWidth, hot);

        var (marketTags, industryTags) = WarehouseTagLayout.PlaceBands(
            state, Measure, trackLeft, trackWidth, clipLeft, clipRight);
        topLines = LineCount(marketTags);
        bottomLines = LineCount(industryTags);
        height = PeakedLabelUi.RowHeight(topLines, bottomLines, tagBoxH, HandleRadius * 2f);

        DrawTagRow(draw, Col, marketTags, marketEdgeY, tagBoxH, wrapGap, PeakedLabelPointing.Down);
        DrawTagRow(draw, Col, industryTags, industryEdgeY, tagBoxH, wrapGap, PeakedLabelPointing.Up);
        foreach (var tag in industryTags)
        {
            if (tag.Handle != WarehouseHandle.IndustryMin)
                continue;
            var r = WarehouseTagLayout.TagRect(tag, industryEdgeY, tagBoxH, PeakedLabelPointing.Up, wrapGap);
            MakeTagCentres[id] = new Vector2((r.left + r.right) * 0.5f, (r.top + r.bottom) * 0.5f);
        }

        if (_editId == id)
            changed |= DrawEditor(id, ref state, marketTags, industryTags, marketEdgeY, industryEdgeY, tagBoxH, wrapGap, trackLeft, trackY, clipLeft, clipRight);

        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(width, height));
        return changed;

    }

    /// <summary>
    /// The type-in box, drawn over the tag it edits. Enter applies the exact figure (not snapped;
    /// the scale widens if needed), Esc or a click elsewhere cancels, and a bad figure keeps the
    /// box open with the reason. Returns true when a figure was applied.
    /// </summary>
    static bool DrawEditor(
        string id,
        ref WarehouseRangeState state,
        IReadOnlyList<WarehouseTagLayout.PlacedTag> marketTags,
        IReadOnlyList<WarehouseTagLayout.PlacedTag> industryTags,
        float marketEdgeY,
        float industryEdgeY,
        float tagBoxH,
        float wrapGap,
        float trackLeft,
        float trackY,
        float clipLeft,
        float clipRight)
    {
        float left = trackLeft;
        float top = trackY - HandleRadius - tagBoxH;
        float boxW = 96f;
        foreach (var tag in marketTags)
        {
            if (tag.Handle != _editHandle) continue;
            var r = WarehouseTagLayout.TagRect(tag, marketEdgeY, tagBoxH, PeakedLabelPointing.Down, wrapGap);
            left = r.left; top = r.top; boxW = MathF.Max(boxW, r.right - r.left);
        }
        foreach (var tag in industryTags)
        {
            if (tag.Handle != _editHandle) continue;
            var r = WarehouseTagLayout.TagRect(tag, industryEdgeY, tagBoxH, PeakedLabelPointing.Up, wrapGap);
            left = r.left; top = r.top; boxW = MathF.Max(boxW, r.right - r.left);
        }

        // Keep the box inside the row so it never widens the scrolling area.
        left = MathF.Max(clipLeft, MathF.Min(left, clipRight - boxW));
        ImGui.SetCursorScreenPos(new Vector2(left, top));
        ImGui.SetNextItemWidth(boxW);
        if (_editFocus)
        {
            ImGui.SetKeyboardFocusHere();
            _editFocus = false;
        }
        bool entered = ImGui.InputText("##edit-" + id, ref _editText, 24,
            ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        bool active = ImGui.IsItemActive();
        _editFrames++;
        if (_editError.Length > 0 && active)
            PlainText.Tooltip(_editError);
        else if (ImGui.IsItemHovered())
            PlainText.Tooltip(WarehouseTagLayout.NameOf(_editHandle)
                + ": type an exact figure. Enter applies, Esc cancels. 1500, 1.5k, 2M"
                + (state.MassPerUnitKg == 1 ? ", 3 t, 2 kt" : "") + ".");

        if (entered)
        {
            if (WarehouseRangeUi.TryParseTyped(_editText, state.MassPerUnitKg, out long typed, out string error))
            {
                state = WarehouseRangeUi.SetExact(state, _editHandle, typed);
                _typedFinishedId = id;
                _editId = null;
                return true;
            }
            _editError = error;
            _editFocus = true;
            return false;
        }
        if (ImGui.IsKeyPressed(ImGuiKey.Escape) || (_editFrames > 2 && !active))
            _editId = null;
        return false;
    }

    static (WarehouseHandle? handle, float grabOffset, WarehouseDragKind kind, int pairMin, int pairMax, int clickValue)
        PickDrag(
            WarehouseRangeState state,
            WarehouseTagLayout.PlacedTag? grabTag,
            WarehouseHandle? hoverHandle,
            WarehouseDragKind? hoverBand,
            float clickX,
            float trackLeft,
            float trackWidth)
    {
        int clickValue = WarehouseRangeUi.PxToValueUnclamped(
            clickX, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
        if (grabTag is { } tag)
        {
            float handlePx = (float)WarehouseRangeUi.ValueToPx(
                WarehouseRangeUi.ValueOf(state, tag.Handle), state.AxisMin, state.AxisMax, trackLeft, trackWidth);
            return (tag.Handle, handlePx - clickX, WarehouseDragKind.Tag, 0, 0, clickValue);
        }
        if (hoverHandle is { } handle && WarehouseRangeUi.HandleEnabled(state, handle))
        {
            float handlePx = (float)WarehouseRangeUi.ValueToPx(
                WarehouseRangeUi.ValueOf(state, handle), state.AxisMin, state.AxisMax, trackLeft, trackWidth);
            return (handle, handlePx - clickX, WarehouseDragKind.Handle, 0, 0, clickValue);
        }
        if (hoverBand == WarehouseDragKind.MarketBand)
        {
            return (null, 0f, WarehouseDragKind.MarketBand, state.MarketMin, state.MarketMax, clickValue);
        }
        if (hoverBand == WarehouseDragKind.IndustryBand)
        {
            return (null, 0f, WarehouseDragKind.IndustryBand, state.IndustryMin, state.IndustryMax, clickValue);
        }
        return (hoverHandle, 0f, WarehouseDragKind.Handle, 0, 0, clickValue);
    }

    static int LineCount(IReadOnlyList<WarehouseTagLayout.PlacedTag> placed)
    {
        int lines = 1;
        foreach (var p in placed)
        {
            if (p.Placement.Line + 1 > lines)
                lines = p.Placement.Line + 1;
        }
        return lines;
    }

    static void DrawTagRow(
        ImDrawListPtr draw,
        System.Func<Vector4, uint> Col,
        IReadOnlyList<WarehouseTagLayout.PlacedTag> tags,
        float boxEdgeY,
        float tagBoxH,
        float wrapGap,
        PeakedLabelPointing pointing)
    {
        foreach (var tag in tags)
        {
            var placed = tag.Placement;
            uint bg, border, textCol;
            if (!tag.Enabled)
            {
                bg = Col(TagOffBg);
                border = Col(HandleOff);
                textCol = Col(LabelOff);
            }
            else if (tag.IsMarket)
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
                placed.Left, tag.Text, bg, border, textCol, pointing);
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
        bool dragging = _drag.IsDragging(id) && _drag.Handle == handle;
        float x = (float)WarehouseRangeUi.ValueToPx(
            WarehouseRangeUi.ValueOf(state, handle), state.AxisMin, state.AxisMax, trackLeft, trackWidth);

        bool overHandle = widgetHot && Math.Abs(ImGui.GetIO().MousePos.X - x) <= HandleRadius
                          && Math.Abs(ImGui.GetIO().MousePos.Y - trackY) <= HandleRadius;
        bool hot = dragging || overHandle;

        // While this handle is being dragged the tooltip is the "Release to extend the scale" cue, not the hint.
        if (hot && !dragging && WarehouseRangeUi.HandleTooltip(state, handle) is { } tip)
            PlainText.Tooltip(tip + "\n" + WarehouseRangeUi.ValueOf(state, handle).ToString("N0"));

        uint fill = ImGui.ColorConvertFloat4ToU32(
            !enabled ? HandleOff : hot ? HandleHover : WarehouseTagLayout.IsMarket(handle) ? MarketHandle : IndustryHandle);
        uint outline = ImGui.ColorConvertFloat4ToU32(HandleOutline);
        draw.AddCircleFilled(new Vector2(x, trackY), HandleRadius, fill, 16);
        draw.AddCircle(new Vector2(x, trackY), HandleRadius, outline, 16, 1.2f);
    }

}
