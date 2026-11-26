using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client;

/// <summary>
/// Draws the peaked value tag used by the component-designer range slider and the warehouse slider.
/// Sizing and placement live in <see cref="PeakedLabelUi"/> so they can be unit-tested without ImGui.
/// </summary>
public static class PeakedLabelDraw
{
    public static PeakedLabelBoxSize Measure(string text, float padX = PeakedLabelUi.DefaultPadX, float padY = PeakedLabelUi.DefaultPadY)
    {
        var textSize = ImGui.CalcTextSize(text);
        return PeakedLabelUi.Measure(textSize.X, textSize.Y, padX, padY);
    }

    /// <summary>
    /// Draw a pointed tag whose body starts at <paramref name="boxLeftX"/> and whose pointer aims at
    /// <paramref name="peakX"/> (clamped onto the top edge). Returns the bottom of the box.
    /// </summary>
    public static float Draw(
        ImDrawListPtr drawList,
        float peakX,
        float labelTopY,
        float peakOverhang,
        float padX,
        float padY,
        float boxLeftX,
        string text,
        uint colBg,
        uint colBorder,
        uint colText)
    {
        var textSize = ImGui.CalcTextSize(text);
        var box = PeakedLabelUi.Measure(textSize.X, textSize.Y, padX, padY);
        float boxTopY = labelTopY;
        float boxBottomY = boxTopY + box.Height;
        float peakY = boxTopY - peakOverhang;
        float boxRightX = boxLeftX + box.Width;
        float clampedPeakX = System.MathF.Max(boxLeftX + box.PeakInset, System.MathF.Min(boxRightX - box.PeakInset, peakX));

        // Fill: rectangle body + triangle pointer share the same color, so the seam is invisible.
        drawList.AddRectFilled(new Vector2(boxLeftX, boxTopY), new Vector2(boxRightX, boxBottomY), colBg, 2f);
        drawList.AddTriangleFilled(
            new Vector2(clampedPeakX, peakY),
            new Vector2(boxLeftX, boxTopY),
            new Vector2(boxRightX, boxTopY),
            colBg);

        // Border: only the outer pentagon edges (no internal box-top line).
        float t = PeakedLabelUi.BorderThickness;
        drawList.AddLine(new Vector2(boxLeftX, boxBottomY), new Vector2(boxLeftX, boxTopY), colBorder, t);
        drawList.AddLine(new Vector2(boxLeftX, boxTopY), new Vector2(clampedPeakX, peakY), colBorder, t);
        drawList.AddLine(new Vector2(clampedPeakX, peakY), new Vector2(boxRightX, boxTopY), colBorder, t);
        drawList.AddLine(new Vector2(boxRightX, boxTopY), new Vector2(boxRightX, boxBottomY), colBorder, t);
        drawList.AddLine(new Vector2(boxRightX, boxBottomY), new Vector2(boxLeftX, boxBottomY), colBorder, t);

        drawList.AddText(
            new Vector2(boxLeftX + (box.Width - textSize.X) * 0.5f, boxTopY + padY),
            colText, text);

        return boxBottomY;
    }
}
