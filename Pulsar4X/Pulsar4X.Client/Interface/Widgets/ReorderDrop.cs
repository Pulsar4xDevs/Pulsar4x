using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// The drop side of a drag-and-drop reorder list (Jon, playtest 10 Dec 2026): instead of ImGui's box around the
/// row under the pointer, a line in the gap where the dragged row will land, above the row when the pointer is in
/// its top half and below it in the bottom half. The landing index is <see cref="ShipDesignUi.DropIndex"/>.
/// </summary>
public static class ReorderDrop
{
    /// <summary>Light cyan: stands out on the dark theme and from the row text and status colours.</summary>
    public static readonly Vector4 LineColour = new(0.35f, 0.85f, 1f, 1f);

    /// <summary>
    /// Call right after the row's item (its selectable). While a <paramref name="payload"/> drag of row
    /// <paramref name="dragged"/> hovers it, draws the insertion line. Returns the index the dragged row ends at
    /// (for <see cref="ShipDesignUi.MoveItem{T}"/>) on the frame it is dropped here, else -1.
    /// </summary>
    public static int Target(string payload, int dragged, int target)
    {
        if (!ImGui.BeginDragDropTarget())
            return -1;

        int result = -1;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        bool below = ImGui.GetMousePos().Y > (min.Y + max.Y) * 0.5f;
        var accepted = ImGui.AcceptDragDropPayload(payload,
            ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
        bool hovering;
        unsafe
        {
            hovering = accepted.NativePtr != null;
        }
        if (hovering && dragged >= 0)
        {
            DrawLine(min, max, below);
            if (accepted.IsDelivery())
                result = ShipDesignUi.DropIndex(dragged, target, below);
        }
        ImGui.EndDragDropTarget();
        return result;
    }

    // Across the row (and on to the window's right edge, for a row whose item is only its first cell),
    // with short end marks so it reads as an insertion point rather than a border.
    static void DrawLine(Vector2 min, Vector2 max, bool below)
    {
        var draw = ImGui.GetWindowDrawList();
        var windowPos = ImGui.GetWindowPos();
        float right = System.Math.Max(max.X, windowPos.X + ImGui.GetWindowSize().X - ImGui.GetStyle().WindowPadding.X);
        float y = below ? max.Y + 1f : min.Y - 1f;
        uint colour = ImGui.GetColorU32(LineColour);

        // A table clips each cell to its column; the line crosses them.
        draw.PushClipRect(windowPos, windowPos + ImGui.GetWindowSize(), false);
        draw.AddLine(new Vector2(min.X, y), new Vector2(right, y), colour, 2f);
        draw.AddLine(new Vector2(min.X, y - 4f), new Vector2(min.X, y + 4f), colour, 2f);
        draw.AddLine(new Vector2(right, y - 4f), new Vector2(right, y + 4f), colour, 2f);
        draw.PopClipRect();
    }
}
