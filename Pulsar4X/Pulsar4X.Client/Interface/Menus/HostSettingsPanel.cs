using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Hosting;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>The "Host multiplayer" settings: port, bind, slots, auto-join, SM consent, the browser UI and the time rules.
/// Shared by New Game and Host a Save.</summary>
internal static class HostSettingsPanel
{
    /// <summary>Draws the fields; returns the problems with them now (empty when they can be used).</summary>
    public static IReadOnlyList<string> Draw(HostSettingsDraft draft, IReadOnlyCollection<int>? humanFactionIds, bool allowKeepSaveSm = false)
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
        ImGui.Checkbox("Host only (no empire for the host)", ref draft.HostOnly);
        if (ImGui.IsItemHovered())
            PlainText.Tooltip("You play no empire: every human faction is a seat for players, and you run the game from the Host Console.\n"
                + "You can watch the whole map from there (Space Master Observe, no vote needed). Saved with the game.");
        if (!draft.HostOnly)
        {
            ImGui.InputText("Your name", ref draft.PlayerName, 64);
            ImGui.Checkbox("Join as the starting faction when the server is up", ref draft.AutoJoin);
        }
        ImGui.Checkbox("Require players to have the same mods", ref draft.RequireModHash);

        // Space Master consent: how many connected players must approve before the host can Reveal (SM view).
        string[] choices = allowKeepSaveSm
            ? new[] { "No vote", "Percent of players", "Every player", "Keep the save's setting" }
            : new[] { "No vote", "Percent of players", "Every player" };
        int choice = (int)draft.SmChoice;
        ImGui.SetNextItemWidth(190);
        if (ImGui.Combo("SM consent needed", ref choice, choices, choices.Length)) draft.SmChoice = (SmConsentChoice)choice;
        if (!allowKeepSaveSm && draft.SmChoice == SmConsentChoice.FromSave) draft.SmChoice = SmConsentChoice.None;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Before the host's SM view opens, this many connected players must approve (no answer in the timeout counts as no).\nSaved with the game; the host can change it later from the console.");
        if (draft.SmChoice == SmConsentChoice.Percent)
        {
            ImGui.SetNextItemWidth(100);
            ImGui.InputInt("Percent of players (1-100)", ref draft.SmPercent);
        }
        if (draft.SmChoice != SmConsentChoice.FromSave)
        {
            ImGui.SetNextItemWidth(100);
            ImGui.InputInt("Vote timeout (seconds, 10-600)", ref draft.SmTimeoutSeconds);
            ImGui.InputText("Empty-server SM wait", ref draft.EmptyServerWaitText, 32);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("When nobody else is connected, wait this long (1h, 30m, 5s, or 0) before approving SM.\n0 = no wait (passes at once if only you are connected). Up to 7 days.");
        }

        ImGui.Separator();
        if (allowKeepSaveSm) ImGui.Checkbox("Change the save's new-empire rules", ref draft.NewEmpiresOverride);
        if (!allowKeepSaveSm || draft.NewEmpiresOverride) NewEmpiresPanel(draft);

        ImGui.Separator();
        ImGui.Checkbox("Serve the browser UI (play in a web browser)", ref draft.Web.Enabled);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Players can also join from a web browser, with their faction's token or a join code from the console.\nYou can start, stop and restart it later from the Host Console.");
        if (draft.Web.Enabled)
            WebSettingsPanel.Draw(draft.Web);

        ImGui.Separator();
        ImGui.Checkbox(allowKeepSaveSm ? "Change the save's time rules" : "Choose the time rules", ref draft.TimeRulesOverride);
        if (ImGui.IsItemHovered())
            PlainText.Tooltip(allowKeepSaveSm
                ? "Leave this off to keep the clock mode and halt rules saved with the game.\nYou can change them later from the Host Console too."
                : "Leave this off for the host-controlled clock with the usual halt rules.\nYou can change them later from the Host Console too.");
        if (draft.TimeRulesOverride)
            TimeRulesPanel.Draw(draft.Time);

        if (allowKeepSaveSm)
        {
            ImGui.Separator();
            ImGui.Checkbox("Change the save's autosave settings", ref draft.AutosaveOverride);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Leave this off to keep the autosave setting saved with the game.\nTurn it on to set on/off, interval and how many files to keep for this host.");
            if (draft.AutosaveOverride)
                AutosaveSettingsPanel.Draw(ref draft.AutosaveEnabled, ref draft.AutosaveIntervalDays, ref draft.AutosaveCount);
        }

        draft.TryBuild(humanFactionIds, out var errors);
        if (errors.Count > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            foreach (var e in errors) PlainText.Wrapped(e);
            ImGui.PopStyleColor();
        }
        ImGui.PopID();
        return errors;
    }

    /// <summary>Whether players may found new empires when they join, where those start, and whether also mid-game.</summary>
    static void NewEmpiresPanel(HostSettingsDraft draft)
    {
        ImGui.Checkbox("Players may start a new empire when they join", ref draft.NewEmpiresEnabled);
        if (ImGui.IsItemHovered())
            PlainText.Tooltip("A joining player can found an empire of their own (name, species) instead of taking a free one.\n"
                + "It gets the same start as the game's own empires: no catch-up bonus. Saved with the game.");
        if (!draft.NewEmpiresEnabled) return;
        string[] spawns = { "A new home system far from the others", "Pre-made starts set aside now", "I place each one (Host Console)" };
        int spawn = (int)draft.NewEmpireSpawn;
        ImGui.SetNextItemWidth(280);
        if (ImGui.Combo("New empires start in", ref spawn, spawns, spawns.Length)) draft.NewEmpireSpawn = (Pulsar4X.Api.NewEmpireSpawn)spawn;
        if (draft.NewEmpireSpawn == Pulsar4X.Api.NewEmpireSpawn.Premades)
        {
            ImGui.SetNextItemWidth(100);
            ImGui.InputInt($"Pre-made starts (0-{Pulsar4X.Api.NewEmpirePolicy.MaxPremades})", ref draft.NewEmpirePremades);
            if (ImGui.IsItemHovered())
                PlainText.Tooltip("Free home systems set aside when the game begins; a player may pick one.\nWhen they are all taken, new empires get a new home system.");
        }
        if (draft.NewEmpireSpawn == Pulsar4X.Api.NewEmpireSpawn.Host)
        {
            ImGui.SetNextItemWidth(100);
            ImGui.InputInt("Seconds to place one", ref draft.NewEmpireHostTimeoutSeconds);
            if (ImGui.IsItemHovered())
                PlainText.Tooltip("The Host Console offers a few free systems for each request.\nWith no console open, or no answer in time, the game picks a new home system.");
        }
        ImGui.Checkbox("Also after the clock has started (mid-game)", ref draft.NewEmpiresMidGame);
        if (ImGui.IsItemHovered())
            PlainText.Tooltip("Off: new empires only while the game is still at its start date.");
    }
}
