using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Hosting;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>The "Host multiplayer" settings: port, bind, slots, auto-join. Shared by New Game and Host a Save.</summary>
internal static class HostSettingsPanel
{
    /// <summary>Draws the fields; returns the problems with them now (empty when they can be used).</summary>
    public static IReadOnlyList<string> Draw(HostSettingsDraft draft, IReadOnlyCollection<int>? humanFactionIds)
    {
        ImGui.PushID("hostSettings");
        ImGui.InputInt("Port", ref draft.Port);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("TCP port players connect to. Forward it on your router for players outside your network.");
        ImGui.InputText("Bind address", ref draft.Bind, 64);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("0.0.0.0 listens on every network (LAN and internet). 127.0.0.1 = this computer only.\nPlayers need their faction's token to join.");
        ImGui.InputTextWithHint("Player slots", "every human faction in the save", ref draft.SlotsText, 128);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Faction ids to open, comma separated. Blank opens every human faction in the save.");
        ImGui.InputText("Your name", ref draft.PlayerName, 64);
        ImGui.Checkbox("Join as the starting faction when the server is up", ref draft.AutoJoin);
        ImGui.Checkbox("Require players to have the same mods", ref draft.RequireModHash);

        ImGui.BeginDisabled();
        ImGui.TextUnformatted("SM consent threshold: needs server support");
        ImGui.EndDisabled();

        draft.TryBuild(humanFactionIds, out var errors);
        if (errors.Count > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            foreach (var e in errors) ImGui.TextWrapped(e);
            ImGui.PopStyleColor();
        }
        ImGui.PopID();
        return errors;
    }
}
