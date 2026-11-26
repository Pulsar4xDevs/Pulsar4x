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
    /// <paramref name="peakX"/>. For <see cref="PeakedLabelPointing.Up"/> (the designer default),
    /// <paramref name="boxEdgeY"/> is the top of the box and the peak sits above it; for Down it is
    /// the bottom of the box and the peak sits below it. Returns the box edge farther from the peak
    /// (the bottom when pointing up, the top when pointing down).
    /// </summary>
    public static float Draw(
        ImDrawListPtr drawList,
        float peakX,
        float boxEdgeY,
        float peakOverhang,
        float padX,
        float padY,
        float boxLeftX,
        string text,
        uint colBg,
        uint colBorder,
        uint colText,
        PeakedLabelPointing pointing = PeakedLabelPointing.Up)
    {
        var textSize = ImGui.CalcTextSize(text);
        var box = PeakedLabelUi.Measure(textSize.X, textSize.Y, padX, padY);
        float boxTopY, boxBottomY, peakY, seamY;
        if (pointing == PeakedLabelPointing.Down)
        {
            boxBottomY = boxEdgeY;
            boxTopY = boxBottomY - box.Height;
            peakY = boxBottomY + peakOverhang;
            seamY = boxBottomY;
        }
        else
        {
            boxTopY = boxEdgeY;
            boxBottomY = boxTopY + box.Height;
            peakY = boxTopY - peakOverhang;
            seamY = boxTopY;
        }
        float boxRightX = boxLeftX + box.Width;
        float clampedPeakX = PeakedLabelUi.ClampedPeakX(boxLeftX, box, peakX);

        // Fill: rectangle body + triangle pointer share the same color, so the seam is invisible.
        drawList.AddRectFilled(new Vector2(boxLeftX, boxTopY), new Vector2(boxRightX, boxBottomY), colBg, 2f);
        drawList.AddTriangleFilled(
            new Vector2(clampedPeakX, peakY),
            new Vector2(boxLeftX, seamY),
            new Vector2(boxRightX, seamY),
            colBg);

        // Border: only the outer pentagon edges (no internal seam line across the peaked edge).
        float t = PeakedLabelUi.BorderThickness;
        if (pointing == PeakedLabelPointing.Down)
        {
            drawList.AddLine(new Vector2(boxLeftX, boxBottomY), new Vector2(boxLeftX, boxTopY), colBorder, t);
            drawList.AddLine(new Vector2(boxLeftX, boxTopY), new Vector2(boxRightX, boxTopY), colBorder, t);
            drawList.AddLine(new Vector2(boxRightX, boxTopY), new Vector2(boxRightX, boxBottomY), colBorder, t);
            drawList.AddLine(new Vector2(boxRightX, boxBottomY), new Vector2(clampedPeakX, peakY), colBorder, t);
            drawList.AddLine(new Vector2(clampedPeakX, peakY), new Vector2(boxLeftX, boxBottomY), colBorder, t);
        }
        else
        {
            drawList.AddLine(new Vector2(boxLeftX, boxBottomY), new Vector2(boxLeftX, boxTopY), colBorder, t);
            drawList.AddLine(new Vector2(boxLeftX, boxTopY), new Vector2(clampedPeakX, peakY), colBorder, t);
            drawList.AddLine(new Vector2(clampedPeakX, peakY), new Vector2(boxRightX, boxTopY), colBorder, t);
            drawList.AddLine(new Vector2(boxRightX, boxTopY), new Vector2(boxRightX, boxBottomY), colBorder, t);
            drawList.AddLine(new Vector2(boxRightX, boxBottomY), new Vector2(boxLeftX, boxBottomY), colBorder, t);
        }

        drawList.AddText(
            new Vector2(boxLeftX + (box.Width - textSize.X) * 0.5f, boxTopY + padY),
            colText, text);

        return pointing == PeakedLabelPointing.Down ? boxTopY : boxBottomY;
    }
}
