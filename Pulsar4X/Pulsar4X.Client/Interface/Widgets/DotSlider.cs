using System;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client;

/// <summary>
/// A single-value slider drawn like the component-designer min/max slider
/// (<c>GuiHintMinMaxRange</c>): a thin track, a fill up to the value, and a round dot, with the
/// value text at the right of the frame and the label after it. Takes the same arguments as
/// ImGui.SliderFloat / SliderInt / SliderScalar and returns true when the value changed.
/// A click jumps to the pointer and a drag follows it; ctrl-click types a figure (unless
/// <c>NoInput</c>), and a typed figure is only clamped with <c>AlwaysClamp</c>, as in ImGui.
/// Inside BeginDisabled it neither reacts nor highlights, and draws faded.
/// </summary>
public static class DotSlider
{
    const float MaxHandleRadius = 8f;

    static readonly Vector4 Track = new(0.20f, 0.20f, 0.24f, 1f);
    static readonly Vector4 Fill = new(0.30f, 0.65f, 1.00f, 0.85f);
    static readonly Vector4 Handle = new(0.85f, 0.90f, 1.00f, 1f);
    static readonly Vector4 HandleHover = new(1f, 1f, 1f, 1f);
    static readonly Vector4 HandleOutline = new(0.10f, 0.15f, 0.25f, 1f);

    // Ctrl-click type-in box. One at a time, keyed by the slider's ImGui id.
    static uint _editId;
    static string _editText = "";
    static bool _editFocus;
    static int _editFrames;

    public static bool SliderFloat(string label, ref float v, float min, float max, string format = "%.3f", ImGuiSliderFlags flags = ImGuiSliderFlags.None)
    {
        double value = v;
        Draw(label, ref value, min, max, format, flags, isInt: false);
        float next = (float)value;
        if (next == v)
            return false;
        v = next;
        return true;
    }

    public static bool SliderInt(string label, ref int v, int min, int max, string format = "%d", ImGuiSliderFlags flags = ImGuiSliderFlags.None)
    {
        double value = v;
        Draw(label, ref value, min, max, format, flags, isInt: true);
        int next = (int)value;
        if (next == v)
            return false;
        v = next;
        return true;
    }

    /// <summary>
    /// An int slider on a log scale, value = min * (max/min)^t, where a drag snaps to the nearest
    /// multiple of the step (a step of 0 snaps to whole numbers). A min of 0 or less gives a linear
    /// track that still snaps. Ctrl-click typing is as in <see cref="SliderInt"/>.
    /// </summary>
    public static bool SliderIntLog(string label, ref int v, int min, int max, double step, string format = "%d", ImGuiSliderFlags flags = ImGuiSliderFlags.None)
    {
        double value = v;
        Draw(label, ref value, min, max, format, flags, isInt: true, logStep: step);
        int next = (int)value;
        if (next == v)
            return false;
        v = next;
        return true;
    }

    /// <summary>
    /// As <see cref="SliderIntLog"/>: a drag or click maps the pointer to a value on the log scale
    /// and snaps it to the step. But the dot is drawn at the value's linear position, so it does
    /// not stay under the pointer. For comparing with <see cref="SliderIntLog"/>.
    /// </summary>
    public static bool SliderIntLogLinearDot(string label, ref int v, int min, int max, double step, string format = "%d", ImGuiSliderFlags flags = ImGuiSliderFlags.None)
    {
        double value = v;
        Draw(label, ref value, min, max, format, flags, isInt: true, logStep: step, linearDot: true);
        int next = (int)value;
        if (next == v)
            return false;
        v = next;
        return true;
    }

    /// <summary>The ImGui.SliderScalar(Double) form. ImGui's default double format is "%f".</summary>
    public static bool SliderDouble(string label, ref double v, double min, double max, string format = "%f", ImGuiSliderFlags flags = ImGuiSliderFlags.None)
    {
        double value = v;
        Draw(label, ref value, min, max, format, flags, isInt: false);
        if (value == v)
            return false;
        v = value;
        return true;
    }

    /// <summary>
    /// A null <paramref name="logStep"/> is the plain linear slider. <paramref name="linearDot"/>
    /// draws a log slider's dot at the value's linear position.
    /// </summary>
    static void Draw(string label, ref double value, double min, double max, string format, ImGuiSliderFlags flags, bool isInt, double? logStep = null, bool linearDot = false)
    {
        format ??= isInt ? "%d" : "%f";
        float width = MathF.Max(1f, ImGui.CalcItemWidth());
        float height = ImGui.GetFrameHeight();
        uint id = ImGui.GetID(label);
        string visible = DotSliderMath.VisibleLabel(label);

        ImGui.BeginGroup();
        if (_editId != 0 && _editId == id)
            DrawEditor(label, ref value, min, max, flags, isInt, width);
        else
            DrawTrack(label, id, ref value, min, max, format, flags, isInt, width, height, logStep, linearDot);

        if (visible.Length > 0)
        {
            ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
            ImGui.TextUnformatted(visible);
        }
        ImGui.EndGroup();
    }

    static void DrawTrack(string label, uint id, ref double value, double min, double max, string format, ImGuiSliderFlags flags, bool isInt, float width, float height, double? logStep, bool linearDot)
    {
        var io = ImGui.GetIO();
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton(label, new Vector2(width, height));
        bool active = ImGui.IsItemActive();
        bool activated = ImGui.IsItemActivated();
        bool hovered = ImGui.IsItemHovered();

        float radius = MathF.Max(3f, MathF.Min(MaxHandleRadius, height * 0.5f - 1f));
        float trackHeight = radius;
        float gap = ImGui.GetStyle().ItemInnerSpacing.X;
        float textWidth = MathF.Max(
            ImGui.CalcTextSize(DotSliderMath.Format(min, format)).X,
            ImGui.CalcTextSize(DotSliderMath.Format(max, format)).X);
        textWidth = MathF.Max(textWidth, ImGui.CalcTextSize(DotSliderMath.Format(value, format)).X);
        var (trackLeft, trackRight) = DotSliderMath.Layout(origin.X, width, textWidth, radius, gap);
        float trackWidth = trackRight - trackLeft;

        if (activated && io.KeyCtrl && (flags & ImGuiSliderFlags.NoInput) == 0)
        {
            _editId = id;
            _editText = DotSliderMath.EditText(value, format, isInt);
            _editFocus = true;
            _editFrames = 0;
        }
        else if (active && _editId != id && logStep != null)
        {
            double raw = DotSliderMath.LogPxToValue(io.MousePos.X, min, max, trackLeft, trackWidth);
            double snapped = DotSliderMath.SnapToStep(raw, logStep.Value, min, max);
            value = isInt ? DotSliderMath.RoundInt(snapped, (int)min, (int)max) : snapped;
        }
        else if (active && _editId != id)
        {
            double raw = DotSliderMath.PxToValue(io.MousePos.X, min, max, trackLeft, trackWidth);
            double next = isInt
                ? DotSliderMath.RoundInt(raw, (int)min, (int)max)
                : (flags & ImGuiSliderFlags.NoRoundToFormat) != 0
                    ? raw
                    : DotSliderMath.ClampToRange(DotSliderMath.RoundToFormat(raw, format), min, max);
            value = next;
        }
        if (hovered || active)
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);

        // GetColorU32 applies the style alpha, so a slider inside BeginDisabled draws faded.
        var draw = ImGui.GetWindowDrawList();
        float trackY = origin.Y + height * 0.5f;
        float dotX = DotSliderMath.DotPx(value, min, max, trackLeft, trackWidth, logDot: logStep != null && !linearDot);
        draw.AddRectFilled(
            new Vector2(trackLeft, trackY - trackHeight * 0.5f),
            new Vector2(trackRight, trackY + trackHeight * 0.5f),
            ImGui.GetColorU32(Track), 2f);
        if (dotX > trackLeft)
        {
            draw.AddRectFilled(
                new Vector2(trackLeft, trackY - trackHeight * 0.5f),
                new Vector2(dotX, trackY + trackHeight * 0.5f),
                ImGui.GetColorU32(Fill), 2f);
        }
        draw.AddCircleFilled(new Vector2(dotX, trackY), radius,
            ImGui.GetColorU32(hovered || active ? HandleHover : Handle), 16);
        draw.AddCircle(new Vector2(dotX, trackY), radius, ImGui.GetColorU32(HandleOutline), 16, 1.5f);

        string text = DotSliderMath.Format(value, format);
        if (text.Length > 0)
        {
            var size = ImGui.CalcTextSize(text);
            draw.AddText(new Vector2(origin.X + width - size.X, trackY - size.Y * 0.5f),
                ImGui.GetColorU32(ImGuiCol.Text), text);
        }
    }

    /// <summary>
    /// The ctrl-click box, in place of the track. Enter or a click elsewhere applies a readable
    /// figure; Esc or an unreadable figure leaves the value as it was.
    /// </summary>
    static void DrawEditor(string label, ref double value, double min, double max, ImGuiSliderFlags flags, bool isInt, float width)
    {
        ImGui.PushID(label);
        ImGui.SetNextItemWidth(width);
        if (_editFocus)
        {
            ImGui.SetKeyboardFocusHere();
            _editFocus = false;
        }
        bool entered = ImGui.InputText("##dot-edit", ref _editText, 64,
            ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.CharsScientific);
        bool active = ImGui.IsItemActive();
        bool deactivated = ImGui.IsItemDeactivated();
        ImGui.PopID();
        _editFrames++;

        bool cancelled = ImGui.IsKeyPressed(ImGuiKey.Escape);
        if ((entered || deactivated) && !cancelled)
        {
            if (DotSliderMath.TryParseTyped(_editText, out double typed))
                value = DotSliderMath.ApplyTyped(typed, min, max, (flags & ImGuiSliderFlags.AlwaysClamp) != 0, isInt);
            _editId = 0;
        }
        else if (cancelled || entered || deactivated || (_editFrames > 2 && !active))
        {
            _editId = 0;
        }
    }
}
