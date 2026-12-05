using System;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Hosting;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>
/// The host's console for the server this client started: status, where to connect, slots and who is connected,
/// tokens (masked, show/copy), Join, Stop server. Deliberately blank of game content: it only knows the process, the
/// lobby (slot names, claimed flags) and the tokens file. Time controls and Reveal wait for server support.
/// </summary>
public class HostConsole : UniquePulsarGuiWindow<HostConsole>
{
    private bool _showTokens;
    private bool _confirmStop;
    private string? _message;

    private HostConsole() { }

    internal static HostConsole GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<HostConsole>(out var window)) return window;
        return _uiState.AddUniqueWindow(new HostConsole());
    }

    internal override void Display()
    {
        var session = HostingUi.Session(_uiState);

        // Auto-join runs even while the console is closed.
        if (session.AutoJoinPending && session.BuildView() is { } pendingView)
        {
            if (pendingView.Status == HostServerStatus.Running)
            {
                session.AutoJoinPending = false;
                var slot = HostConsoleModel.PickAutoJoinSlot(pendingView.Slots, session.Record?.HostFactionId);
                if (slot == null)
                {
                    session.JoinError = "Auto-join: your starting faction is not an open slot. Pick a slot below.";
                    SetActive(true);
                }
                else if (Join(session, slot))
                    return;
            }
            else if (pendingView.Status == HostServerStatus.Stopped)
                session.AutoJoinPending = false;
        }

        if (!IsActive) return;
        var view = session.BuildView();

        ImGui.SetNextWindowSize(new Vector2(640, 0), ImGuiCond.FirstUseEver);
        using var w = Window.Scope("Host Console", ref IsActive, ImGuiWindowFlags.None);
        if (!w.Visible) return;

        if (view == null || session.Record is not { } record)
        {
            ImGui.TextUnformatted("No server is running.");
            if (ImGui.Button("Close")) IsActive = false;
            return;
        }

        DrawStatus(view, record);
        ImGui.Separator();
        DrawAddresses(view);
        ImGui.Separator();
        DrawSlots(session, view, record);
        ImGui.Separator();
        DrawServerSupportStubs(session, view);
        ImGui.Separator();
        DrawFooter(session, view);
    }

    private void DrawStatus(HostConsoleView view, HostedServerRecord record)
    {
        var colour = view.Status switch
        {
            HostServerStatus.Running => new Vector4(0.4f, 1f, 0.4f, 1f),
            HostServerStatus.Starting => new Vector4(1f, 0.85f, 0.3f, 1f),
            _ => new Vector4(1f, 0.4f, 0.4f, 1f),
        };
        ImGui.TextUnformatted("Status:");
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Text, colour);
        ImGui.TextUnformatted(view.StatusText);
        ImGui.PopStyleColor();
        if (view.GameName != null) ImGui.TextUnformatted("Game: " + view.GameName);
        ImGui.TextDisabled($"Save: {System.IO.Path.GetFileName(record.SavePath)}   pid {record.Pid}   started {record.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm}");
        ImGui.TextDisabled("The server keeps running if you close the game; reopen this console from the main menu.");
        foreach (var problem in view.Problems)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            ImGui.TextWrapped(problem);
            ImGui.PopStyleColor();
        }
    }

    private static void DrawAddresses(HostConsoleView view)
    {
        DisplayHelpers.Header("WHERE TO CONNECT");
        if (ImGui.BeginTable("hostAddresses", 3, ImGuiTableFlags.SizingFixedFit))
        {
            int i = 0;
            foreach (var line in view.Addresses)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(line.Label);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(line.Endpoint);
                if (line.Note != null)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled("(" + line.Note + ")");
                }
                ImGui.TableNextColumn();
                if (line.Endpoint.Length > 0 && !line.Endpoint.StartsWith("(", StringComparison.Ordinal)
                    && ImGui.SmallButton("Copy##addr" + i))
                    ImGui.SetClipboardText(line.Endpoint);
                i++;
            }
            ImGui.EndTable();
        }
    }

    private void DrawSlots(HostingSession session, HostConsoleView view, HostedServerRecord record)
    {
        DisplayHelpers.Header("PLAYERS");
        ImGui.TextUnformatted($"{view.ConnectedPlayers} of {view.Slots.Count} slot(s) connected");
        ImGui.Checkbox("Show tokens", ref _showTokens);
        string inviteAddress = view.Addresses.FirstOrDefault(a => a.Label == "LAN")?.Endpoint is { } lan && !lan.StartsWith("(", StringComparison.Ordinal)
            ? lan[..lan.LastIndexOf(':')]
            : HostAddresses.JoinAddress(record.Bind);

        if (ImGui.BeginTable("hostSlots", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("Faction");
            ImGui.TableSetupColumn("Slot");
            ImGui.TableSetupColumn("Connected");
            ImGui.TableSetupColumn("Token");
            ImGui.TableSetupColumn("");
            ImGui.TableHeadersRow();
            foreach (var slot in view.Slots)
            {
                ImGui.PushID(slot.FactionId);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(slot.FactionId.ToString());
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(slot.IsHostFaction ? slot.Name + " (you)" : slot.Name);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(slot.Claimed ? "yes" : "-");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(HostTokens.Display(slot.Token, _showTokens));
                ImGui.TableNextColumn();
                if (slot.Token != null)
                {
                    if (ImGui.SmallButton("Copy token")) ImGui.SetClipboardText(slot.Token);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Give each player only their own slot's token.");
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Copy invite"))
                        ImGui.SetClipboardText(HostTokens.Invite(inviteAddress, record.Port, slot.FactionId, slot.Name, slot.Token));
                    ImGui.SameLine();
                    if (!view.CanJoin) ImGui.BeginDisabled();
                    if (ImGui.SmallButton(slot.Claimed ? "Rejoin" : "Join"))
                    {
                        if (Join(session, slot)) { ImGui.PopID(); ImGui.EndTable(); return; }
                    }
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui.SetTooltip(slot.Claimed
                            ? "Join this slot on this computer. Its current connection is replaced."
                            : "Join this slot on this computer.");
                    if (!view.CanJoin) ImGui.EndDisabled();
                }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (session.JoinError != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            ImGui.TextWrapped(session.JoinError);
            ImGui.PopStyleColor();
        }
    }

    private static void DrawServerSupportStubs(HostingSession session, HostConsoleView view)
    {
        DisplayHelpers.Header("CLOCK");
        if (!view.TimeControlsEnabled) ImGui.BeginDisabled();
        if (ImGui.Button("Pause")) _ = session.Admin.ControlClockAsync(new HostClockRequest(HostClockAction.Pause));
        ImGui.SameLine();
        if (ImGui.Button("Resume")) _ = session.Admin.ControlClockAsync(new HostClockRequest(HostClockAction.Resume));
        ImGui.SameLine();
        if (ImGui.Button("Step")) _ = session.Admin.ControlClockAsync(new HostClockRequest(HostClockAction.StepOnce));
        if (!view.TimeControlsEnabled) ImGui.EndDisabled();
        if (view.TimeControlsReason != null)
        {
            ImGui.TextDisabled(view.TimeControlsReason);
            ImGui.TextDisabled("Meanwhile, the starting faction's player runs the clock from the in-game time controls.");
        }

        DisplayHelpers.Header("SPACE MASTER");
        ImGui.BeginDisabled(!view.RevealEnabled);
        ImGui.Button("Reveal (SM view)...");
        ImGui.EndDisabled();
        ImGui.TextDisabled(view.RevealReason);
        if (!session.Admin.IsSupported)
            ImGui.TextDisabled(HostingSeams.SaveNeedsSupport);
    }

    private void DrawFooter(HostingSession session, HostConsoleView view)
    {
        if (view.Status == HostServerStatus.Stopped)
        {
            if (ImGui.Button("Dismiss")) { session.Dismiss(); IsActive = false; }
            ImGui.SameLine();
        }
        else if (!_confirmStop)
        {
            if (!view.CanStop) ImGui.BeginDisabled();
            if (ImGui.Button("Stop Server...")) _confirmStop = true;
            if (!view.CanStop) ImGui.EndDisabled();
            ImGui.SameLine();
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.85f, 0.3f, 1f));
            ImGui.TextWrapped("Stop the server? Every player (and you, if joined) is disconnected."
                + (session.Admin.IsSupported ? "" : " Play since the server started is not saved."));
            ImGui.PopStyleColor();
            if (ImGui.Button("Stop Server")) { _message = session.Stop(); _confirmStop = false; }
            ImGui.SameLine();
            if (ImGui.Button("Keep Running")) _confirmStop = false;
            ImGui.SameLine();
        }
        if (ImGui.Button("Close")) IsActive = false;
        if (_message != null) ImGui.TextWrapped(_message);
    }

    /// <summary>Joins <paramref name="slot"/> through the normal multiplayer path on this computer's address. True when
    /// the game UI came up (every window, this one included, was reset by the join).</summary>
    private bool Join(HostingSession session, HostConsoleSlot slot)
    {
        session.JoinError = null;
        if (_uiState.Lifecycle == null || session.Record is not { } record || slot.Token == null) return false;
        var result = _uiState.Lifecycle.JoinServer(new JoinServerRequest(
            HostAddresses.JoinAddress(record.Bind), record.Port, slot.FactionId, slot.Token,
            string.IsNullOrWhiteSpace(record.PlayerName) ? "Host" : record.PlayerName));
        if (!result.Success || result.Activation == null)
        {
            session.JoinError = result.Error ?? "Could not join.";
            SetActive(true);
            return false;
        }
        _uiState.ActivateGameUI(result.Activation);
        return true;
    }
}
