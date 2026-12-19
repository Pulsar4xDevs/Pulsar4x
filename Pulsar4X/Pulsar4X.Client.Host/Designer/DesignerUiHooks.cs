using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Developer-only (the designer play test, --dev-autotest-designer-play): where the Ship Design window drew its controls in the
    /// last two frames, by name, so the autotest can click them through ImGui's input queue as a player would. Off (and empty) unless
    /// <see cref="Recording"/> is set.
    /// </summary>
    public static class DesignerUiHooks
    {
        /// <summary>Set by the autotest; nothing is recorded otherwise.</summary>
        public static bool Recording;

        // Each rectangle with the frame it was drawn in: one not drawn in the last two frames counts as missing (a hidden tab, a closed drawer).
        static readonly Dictionary<string, (Vector2 Min, Vector2 Max, int Frame)> Rects = new();
        static readonly HashSet<string> Clipped = new();

        /// <summary>The last item ImGui drew, under <paramref name="name"/>, and whether it was clipped out of view (not clickable).</summary>
        public static void Item(string name)
        {
            if (!Recording)
                return;
            Rects[name] = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), ImGui.GetFrameCount());
            // Wholly visible: inside the current clip rectangle (a column, a child window, the window).
            var clipMin = ImGui.GetWindowDrawList().GetClipRectMin();
            var clipMax = ImGui.GetWindowDrawList().GetClipRectMax();
            var c = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
            if (ImGui.IsItemVisible() && c.X >= clipMin.X && c.X <= clipMax.X && c.Y >= clipMin.Y && c.Y <= clipMax.Y)
                Clipped.Remove(name);
            else
                Clipped.Add(name);
        }

        /// <summary>True when <paramref name="name"/> was drawn last frame but clipped out of view, so a click there misses it.</summary>
        public static bool IsClipped(string name) => Clipped.Contains(name);

        /// <summary>A box drawn by hand (a canvas), under <paramref name="name"/>.</summary>
        public static void Box(string name, Vector2 min, Vector2 max)
        {
            if (Recording)
                Rects[name] = (min, max, ImGui.GetFrameCount());
        }

        public static bool TryGet(string name, out Vector2 min, out Vector2 max)
        {
            if (Rects.TryGetValue(name, out var r) && ImGui.GetFrameCount() - r.Frame <= 2)
            {
                (min, max, _) = r;
                return true;
            }
            min = max = default;
            return false;
        }

        /// <summary>Forgets every rectangle.</summary>
        public static void Clear()
        {
            Rects.Clear();
            Clipped.Clear();
        }
    }
}
