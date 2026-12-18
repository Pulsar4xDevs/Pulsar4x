using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;
using System;

namespace Pulsar4X.Client;

/// <summary>
/// A small borderless toolbar in the upper right of the map: the map tools (System Viewer, Galaxy Browser, Factions,
/// distance ruler), then toggle buttons for showing/hiding different entity types on the system map.
/// </summary>
public class EntityFilterBar : UniquePulsarGuiWindow<EntityFilterBar>
{
    private const string ViewKey = "map";

    // Measured each frame, so the bar can sit flush against the Navigator.
    private float _width = 300f;

    private EntityFilterBar()
    {
        _flags = ImGuiWindowFlags.NoScrollbar
               | ImGuiWindowFlags.NoCollapse
               | ImGuiWindowFlags.NoTitleBar
               | ImGuiWindowFlags.AlwaysAutoResize
               | ImGuiWindowFlags.NoBackground
               | ImGuiWindowFlags.NoResize;
    }

    internal static EntityFilterBar GetInstance()
    {
        if(_uiState.TryGetUniqueWindow<EntityFilterBar>(out var window))
        {
            return window;
        }

        return _uiState.AddUniqueWindow(new EntityFilterBar());
    }

    internal override void Display()
    {
        if (!IsActive || !_uiState.IsGameLoaded) return;

        var prefs = SystemViewPreferences.GetInstance();

        var work = ImGui.GetMainViewport();
        float xPos = work.WorkPos.X + work.WorkSize.X - Navigator.Width - _width - 4;
        ImGui.SetNextWindowPos(new Vector2(xPos, Math.Max(work.WorkPos.Y, StatusStrip.Bottom) + 4));
        ImGui.SetNextWindowBgAlpha(0);

        using (var w = Window.Scope("###entity-filter-bar", _flags))
        {
            if (w.Visible)
            {
                _width = ImGui.GetWindowWidth();
                MapTool("System", "View objects in the system", SystemWindow.GetInstance().GetActive(), SystemWindow.GetInstance().ToggleActive);
                MapTool("Galaxy", "Galaxy Browser", GalaxyWindow.GetInstance().GetActive(), GalaxyWindow.GetInstance().ToggleActive);
                MapTool("Factions", "Factions: stance and grants", FactionStanceWindow.GetInstance().GetActive(), FactionStanceWindow.GetInstance().ToggleActive);
                MapTool("Ruler", "Measure distance", DistanceRuler.GetInstance().GetActive(), DistanceRuler.GetInstance().ToggleActive);
                ImGui.SameLine(0, 10);

                foreach (UserOrbitSettings.OrbitBodyType type in Enum.GetValues(typeof(UserOrbitSettings.OrbitBodyType)))
                {
                    bool isVisible = prefs.ShouldDisplay(ViewKey, type);

                    var idx = (int)type;
                    if (idx > 0) ImGui.SameLine(0, 2);

                    // Style: bright when active, dim when filtered out
                    if (isVisible)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.3f, 0.5f, 0.8f, 0.9f));
                        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.4f, 0.6f, 0.9f, 1.0f));
                        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 1f, 1f, 1f));
                    }
                    else
                    {
                        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.2f, 0.2f, 0.2f, 0.6f));
                        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.3f, 0.3f, 0.3f, 0.8f));
                        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.5f, 0.5f, 0.5f, 0.8f));
                    }

                    var label = UserOrbitSettings.OrbitBodyTypeShortNames[idx];

                    if (ImGui.SmallButton($"{label}##filter-{type}"))
                    {
                        prefs.ToggleFilter(ViewKey, type);
                    }

                    ImGui.PopStyleColor(3);

                    if (ImGui.IsItemHovered())
                    {
                        var tip = UserOrbitSettings.OrbitBodyTypeTooltips[idx];
                        ImGui.SetTooltip(isVisible ? $"Hide {tip}" : $"Show {tip}");
                    }
                }
        
            }
        }
    }

    private static void MapTool(string label, string tip, bool open, Action toggle)
    {
        if (open)
            ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
        if (ImGui.SmallButton($"{label}##map-tool"))
            toggle();
        if (open)
            ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tip);
        ImGui.SameLine(0, 2);
    }
}
