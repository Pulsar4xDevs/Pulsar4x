using System;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// The Ground Kit Designer's left sidebar, shared so the Ship Kit, Facilities and Ships designers split their sidebar the same way:
/// templates (or starting points) in a bordered panel over the top 30%, and all the saved designs in a bordered panel under it.
/// </summary>
public static class DesignerSidebar
{
    /// <summary>Share of the sidebar's height given to the top (templates) panel, as in the Ground Kit Designer.</summary>
    public const float TopShare = 0.3f;

    /// <summary>Sidebar width: 15% of the room, never under 180 px, as in the Ground Kit Designer.</summary>
    public static float Width(float roomX) => MathF.Max(180f, roomX * 0.15f);

    public static Vector2 TopSize(Vector2 sidebar) => new(sidebar.X, sidebar.Y * TopShare);

    public static Vector2 BottomSize(Vector2 sidebar, float gap) => new(sidebar.X, MathF.Max(1f, sidebar.Y * (1f - TopShare) - gap));

    /// <summary>
    /// A design made in the designer rather than one that came with the game data. Designs made in the designer get a GUID id;
    /// the game data and scenarios name theirs (e.g. "default-design-cargo-hold-1t", "default-ship-design-geo-surveyor").
    /// </summary>
    public static bool IsCustomDesign(string? id) => !string.IsNullOrEmpty(id) && Guid.TryParse(id, out _);

    /// <summary>Draws the two bordered panels of the sidebar. <paramref name="footer"/> is drawn under them (standalone buttons).</summary>
    public static void Draw(string id, Vector2 sidebar, Action top, Action bottom, Action? footer = null, float footerHeight = 0f)
    {
        float gap = ImGui.GetStyle().ItemSpacing.Y;
        var panels = new Vector2(sidebar.X, MathF.Max(2f, sidebar.Y - (footer != null ? footerHeight + gap : 0f)));
        ImGui.BeginGroup();
        if (ImGui.BeginChild(id + "-templates", TopSize(panels), ImGuiChildFlags.Borders))
            top();
        ImGui.EndChild();
        if (ImGui.BeginChild(id + "-designs", BottomSize(panels, gap), ImGuiChildFlags.Borders))
            bottom();
        ImGui.EndChild();
        footer?.Invoke();
        ImGui.EndGroup();
    }
}
