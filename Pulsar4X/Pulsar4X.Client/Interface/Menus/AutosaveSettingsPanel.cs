using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>On/off, interval and how many files to keep. Shared by New Game, Host a Save and the Game settings tab.</summary>
internal static class AutosaveSettingsPanel
{
    /// <summary>Draws the fields. Returns <see cref="AutosaveSettings.Validate"/> (null when they can be used).</summary>
    public static string? Draw(ref bool enabled, ref int intervalDays, ref int count, string id = "autosave")
    {
        ImGui.PushID(id);
        ImGui.Checkbox("Autosave", ref enabled);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The game writes a rotating autosave at midnight every N game days, next to the save file.");
        ImGui.BeginDisabled(!enabled);
        ImGui.SetNextItemWidth(100);
        ImGui.InputInt("Interval (game days)", ref intervalDays);
        if (ImGui.IsItemHovered())
            PlainText.Tooltip($"Save when the game date has moved on this many midnights ({AutosaveSettings.MinIntervalDays} to {AutosaveSettings.MaxIntervalDays}). 1 = every game day.");
        ImGui.SetNextItemWidth(100);
        ImGui.InputInt("Autosaves to keep", ref count);
        if (ImGui.IsItemHovered())
            PlainText.Tooltip($"How many .autosaveN files are kept ({AutosaveSettings.MinCount} to {AutosaveSettings.MaxCount}).");
        ImGui.EndDisabled();
        var error = new AutosaveSettings { Enabled = enabled, IntervalDays = intervalDays, Count = count }.Validate();
        if (error != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            PlainText.Wrapped(error);
            ImGui.PopStyleColor();
        }
        ImGui.PopID();
        return error;
    }
}
