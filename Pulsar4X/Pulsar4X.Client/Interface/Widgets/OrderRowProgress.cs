using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Subtle background fill behind an order-row label. Unknown progress is left plain.
/// </summary>
public static class OrderRowProgress
{
    static readonly Vector4 Track = new(0.28f, 0.45f, 0.62f, 0.18f);
    static readonly Vector4 Fill = new(0.32f, 0.55f, 0.78f, 0.40f);

    public static void DrawBehindLabel(double? progress)
    {
        var min = ImGui.GetCursorScreenPos();
        float height = ImGui.GetTextLineHeightWithSpacing();
        float width = ImGui.GetContentRegionAvail().X;
        if (width < 8f)
            width = 8f;
        DrawBehindLabel(progress, min, new Vector2(min.X + width, min.Y + height));
    }

    public static void DrawBehindLabel(double? progress, Vector2 min, Vector2 max)
    {
        if (progress is not double raw)
            return;
        double p = OrderProgress.Clamp01(raw);
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(min, max, ImGui.ColorConvertFloat4ToU32(Track));
        float fillWidth = (float)((max.X - min.X) * p);
        if (fillWidth > 0.5f)
            drawList.AddRectFilled(min, new Vector2(min.X + fillWidth, max.Y), ImGui.ColorConvertFloat4ToU32(Fill));
    }
}
