using System;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Hosting;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>The browser UI's port, bind address and newcomers. Shared by the launch settings and the console's restart.</summary>
internal static class WebSettingsPanel
{
    private static readonly string[] BindChoices = { "This computer only (127.0.0.1)", "Every network (0.0.0.0)", "Another address" };

    public static void Draw(HostWebDraft draft)
    {
        ImGui.PushID("webSettings");
        ImGui.SetNextItemWidth(100);
        ImGui.InputInt("Web port", ref draft.Port);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("TCP port browsers open, as in http://<this computer>:8080/. It must differ from the game port.");
        ImGui.SetNextItemWidth(230);
        ImGui.Combo("Web bind address", ref draft.BindChoice, BindChoices, BindChoices.Length);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Who can open the browser UI. It is plain HTTP: on every network, keep it to a trusted network,\nor put a VPN or a TLS proxy in front of it. Players still need their faction's token or a join code.");
        if (draft.BindChoice == (int)HostWebBindChoice.Custom)
        {
            ImGui.SetNextItemWidth(200);
            ImGui.InputTextWithHint("Address##webbind", "e.g. 192.168.1.20", ref draft.CustomBind, 64);
        }
        ImGui.Checkbox("Let visitors found a faction of their own (newcomers)", ref draft.Newcomers);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Anyone who opens the browser UI may start a new faction in a free star system,\nup to the server's player limit. Each takes a slot for good.");
        ImGui.PopID();
    }
}

/// <summary>The clock mode and the halt rules. Shared by the launch settings and the console's live time rules.</summary>
internal static class TimeRulesPanel
{
    private static readonly string[] Modes = { "Host-controlled clock", "Chunks (ready-up turns)", "Persistent real-time clock" };
    private static readonly string[] ChunkEvents = { "Keep running (log only)", "Pause until ready or the max pause", "Slow down" };
    private static readonly string[] Triggers = { "Any player's halt", "A majority of players", "The host's halts only" };
    private static readonly string[] Responses = { "Pause the clock", "Slow the clock down" };

    public static void Draw(HostTimeRulesDraft draft)
    {
        ImGui.PushID("timeRules");
        ImGui.SetNextItemWidth(230);
        ImGui.Combo("Clock mode", ref draft.Mode, Modes, Modes.Length);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Host-controlled: the host starts, pauses and steps the game.\nChunks: the clock is held while players queue orders; a chunk of game time runs once a day at a set time.\nPersistent: game time passes day and night at a fixed rate, and no player can stop it (the console can).");

        switch ((HostClockMode)draft.Mode)
        {
            case HostClockMode.Realtime:
            {
                int preset = Array.FindIndex(HostTimeRules.RealtimePresets, p => p.Rate == draft.RealtimeRate);
                var labels = new string[HostTimeRules.RealtimePresets.Length + 1];
                for (int i = 0; i < HostTimeRules.RealtimePresets.Length; i++) labels[i] = HostTimeRules.RealtimePresets[i].Label;
                labels[^1] = "Other rate";
                int choice = preset < 0 ? labels.Length - 1 : preset;
                ImGui.SetNextItemWidth(230);
                if (ImGui.Combo("Game time each real second", ref choice, labels, labels.Length) && choice < HostTimeRules.RealtimePresets.Length)
                    draft.RealtimeRate = HostTimeRules.RealtimePresets[choice].Rate;
                ImGui.SetNextItemWidth(120);
                ImGui.InputDouble("Game seconds each real second", ref draft.RealtimeRate, 1, 60, "%.0f");
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip($"{TimePolicy.MinRealtimeRate:0} to {TimePolicy.MaxRealtimeRate:0} (a week a second). Saved with the game.");
                break;
            }
            case HostClockMode.Chunks:
                ImGui.SetNextItemWidth(100);
                ImGui.InputInt("Game days each chunk", ref draft.ChunkDays);
                ImGui.SetNextItemWidth(80);
                ImGui.InputText("Daily start (HH:mm)", ref draft.ChunkAt, 8);
                ImGui.SetNextItemWidth(160);
                ImGui.InputText("Time zone", ref draft.ChunkZone, 64);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("A system time zone id, such as UTC, Europe/Berlin or America/New_York.");
                ImGui.SetNextItemWidth(230);
                ImGui.Combo("Events during a chunk", ref draft.ChunkOnEvent, ChunkEvents, ChunkEvents.Length);
                break;
        }

        ImGui.SetNextItemWidth(230);
        ImGui.Combo("Whose event halts stop the clock", ref draft.Trigger, Triggers, Triggers.Length);
        ImGui.SetNextItemWidth(230);
        ImGui.Combo("An event halt does", ref draft.Response, Responses, Responses.Length);
        if (draft.Response == (int)HaltResponse.Slowdown)
        {
            ImGui.SetNextItemWidth(100);
            ImGui.InputDouble("Slowed speed (0.01-0.9)", ref draft.SlowdownFactor, 0.01, 0.1, "%.2f");
            ImGui.SetNextItemWidth(100);
            ImGui.InputInt("Slowdown lasts (real seconds)", ref draft.SlowdownSeconds);
        }
        ImGui.Checkbox("Other players may pause", ref draft.GuestsMayPause);
        ImGui.SetNextItemWidth(100);
        ImGui.InputInt("Max pause (real minutes, 0 = no limit)", ref draft.MaxPauseMinutes);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("After this long a clock stopped by an event halt or another player's pause runs again.\nThe host's own pause never counts.");
        ImGui.PopID();
    }
}
