using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Subtle background fill behind an order-row label. Unknown progress is left plain.
/// A step line under the label can carry its own slim bar for the step alone.
/// </summary>
public static class OrderRowProgress
{
    static readonly Vector4 Track = new(0.28f, 0.45f, 0.62f, 0.18f);
    static readonly Vector4 Fill = new(0.32f, 0.55f, 0.78f, 0.40f);

    // The step bar is thin, so it needs more alpha than the row fill to be seen.
    // A greener tone than the row bar keeps the two apart.
    static readonly Vector4 StepTrack = new(0.40f, 0.55f, 0.60f, 0.22f);
    static readonly Vector4 StepFill = new(0.40f, 0.78f, 0.80f, 0.65f);
    const float StepBarGap = 1f;
    const float StepBarHeight = 2f;

    /// <summary>
    /// Text lines the row bar covers. It covers the step line too, unless that line
    /// has its own bar: then the row bar stays on the label so the two do not overlap.
    /// </summary>
    public static int LabelLines(OrderSnapshot order)
    {
        if (string.IsNullOrEmpty(order.PhaseText) || order.PhaseProgress != null)
            return 1;
        return 2;
    }

    /// <param name="lines">Text lines the bar covers, see <see cref="LabelLines"/>.</param>
    public static void DrawBehindLabel(double? progress, int lines = 1)
    {
        var min = ImGui.GetCursorScreenPos();
        float height = ImGui.GetTextLineHeightWithSpacing() * lines;
        float width = ImGui.GetContentRegionAvail().X;
        if (width < 8f)
            width = 8f;
        DrawBehindLabel(progress, min, new Vector2(min.X + width, min.Y + height));
    }

    /// <summary>
    /// The order's current step, dimmed, on its own line under the label. The table column clips it.
    /// With <paramref name="progress"/>, a slim bar across the column sits just under the text.
    /// </summary>
    public static void PhaseLine(string phase, double? progress = null)
    {
        var min = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X;
        if (width < 8f)
            width = 8f;

        ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
        ImGui.TextUnformatted(phase);
        ImGui.PopStyleColor();

        if (progress is not double p)
            return;
        float top = min.Y + ImGui.GetTextLineHeight() + StepBarGap;
        DrawBar(p, new Vector2(min.X, top), new Vector2(min.X + width, top + StepBarHeight), StepTrack, StepFill);
        // Reserve the bar's height so the row grows by these few pixels, not a whole line.
        ImGui.SetCursorScreenPos(new Vector2(min.X, top));
        ImGui.Dummy(new Vector2(0, StepBarHeight));
    }

    public static void DrawBehindLabel(double? progress, Vector2 min, Vector2 max)
    {
        if (progress is not double raw)
            return;
        DrawBar(raw, min, max, Track, Fill);
    }

    static void DrawBar(double raw, Vector2 min, Vector2 max, Vector4 track, Vector4 fill)
    {
        double p = OrderProgress.Clamp01(raw);
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(min, max, ImGui.ColorConvertFloat4ToU32(track));
        float fillWidth = (float)((max.X - min.X) * p);
        if (fillWidth > 0.5f)
            drawList.AddRectFilled(min, new Vector2(min.X + fillWidth, max.Y), ImGui.ColorConvertFloat4ToU32(fill));
    }
}
