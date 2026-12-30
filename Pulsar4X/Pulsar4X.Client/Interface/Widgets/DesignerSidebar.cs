using System;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// The Ground Kit Designer's left sidebar, shared so the Ship Kit, Facilities and Ships designers split their sidebar the same way:
/// templates (or starting points) in a bordered panel over the top half, and all the saved designs in a bordered panel under it.
/// </summary>
public static class DesignerSidebar
{
    /// <summary>Share of the sidebar's height given to the top (templates) panel, as in the Ground Kit Designer.</summary>
    public const float TopShare = 0.5f;

    /// <summary>
    /// The Ships and Stations designers put the parts list (Parts | Inspect) on top and the saved designs under it, so the top
    /// panel gets the larger share.
    /// </summary>
    public const float PartsTopShare = 0.55f;

    /// <summary>Sidebar width: 15% of the room, never under 180 px, as in the Ground Kit Designer.</summary>
    public static float Width(float roomX) => MathF.Max(180f, roomX * 0.15f);

    /// <summary>Half of the sidebar each, once the gap between the panels is taken off.</summary>
    public static Vector2 HalfSize(Vector2 sidebar, float gap) => new(sidebar.X, MathF.Max(1f, (sidebar.Y - gap) * TopShare));

    public static Vector2 TopSize(Vector2 sidebar, float topShare) => new(sidebar.X, sidebar.Y * topShare);

    public static Vector2 BottomSize(Vector2 sidebar, float gap, float topShare) => new(sidebar.X, MathF.Max(1f, sidebar.Y * (1f - topShare) - gap));

    /// <summary>
    /// A design made in the designer rather than one that came with the game data. Designs made in the designer get a GUID id;
    /// the game data and scenarios name theirs (e.g. "default-design-cargo-hold-1t", "default-ship-design-geo-surveyor").
    /// </summary>
    public static bool IsCustomDesign(string? id) => !string.IsNullOrEmpty(id) && Guid.TryParse(id, out _);

    /// <summary>
    /// Draws <paramref name="header"/> (the shared filter) across the sidebar and the two bordered panels under it, half the rest each.
    /// </summary>
    public static void Draw(string id, Vector2 sidebar, Action header, Action top, Action bottom)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        bool open = ImGui.BeginChild(id, sidebar, ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleColor();
        if (open)
        {
            header();
            float gap = ImGui.GetStyle().ItemSpacing.Y;
            var panels = new Vector2(sidebar.X, MathF.Max(2f, ImGui.GetContentRegionAvail().Y));
            if (ImGui.BeginChild(id + "-templates", HalfSize(panels, gap), ImGuiChildFlags.Borders))
                top();
            ImGui.EndChild();
            if (ImGui.BeginChild(id + "-designs", new Vector2(panels.X, MathF.Max(1f, ImGui.GetContentRegionAvail().Y)), ImGuiChildFlags.Borders))
                bottom();
            ImGui.EndChild();
        }
        ImGui.EndChild();
    }

    /// <summary>Draws the two bordered panels of the sidebar, the top one given <paramref name="topShare"/> of the height. <paramref name="footer"/> is drawn under them.</summary>
    public static void Draw(string id, Vector2 sidebar, float topShare, Action top, Action bottom, Action? footer = null, float footerHeight = 0f)
    {
        float gap = ImGui.GetStyle().ItemSpacing.Y;
        var panels = new Vector2(sidebar.X, MathF.Max(2f, sidebar.Y - (footer != null ? footerHeight + gap : 0f)));
        ImGui.BeginGroup();
        if (ImGui.BeginChild(id + "-templates", TopSize(panels, topShare), ImGuiChildFlags.Borders))
            top();
        ImGui.EndChild();
        // Whatever is left down to the bottom of the sidebar (or to the footer), so the lower panel never floats above a gap.
        float rest = MathF.Max(1f, ImGui.GetContentRegionAvail().Y - (footer != null ? footerHeight + gap : 0f));
        if (ImGui.BeginChild(id + "-designs", new Vector2(panels.X, rest), ImGuiChildFlags.Borders))
            bottom();
        ImGui.EndChild();
        footer?.Invoke();
        ImGui.EndGroup();
    }
}
