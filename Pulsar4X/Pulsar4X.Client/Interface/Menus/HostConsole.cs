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
/// lobby (slot names, claimed flags) and the tokens file. Space Master (Reveal, Edit, Observe) opens in its own window (HostSmWindow) only
/// after the players approved, so this console shows nothing about the game while SM is closed.
/// </summary>
public class HostConsole : UniquePulsarGuiWindow<HostConsole>
{
    private bool _showTokens;
    private bool _confirmStop;
    private bool _confirmReveal;
    private DateTime? _smWindowOpenedFor;
    private int _stepIndex = 2;
    private int _smChoice;          // SmConsentChoice (None, Percent, All)
    private int _smPercent = 75;
    private string _smEmptyWait = "1h";
    private string? _smError;
    private string? _clockMessage;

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

        // The SM window opens when the console enters an SM session (and only then).
        if (session.Reveal is { Stage: SmRevealStage.Entered, EnteredAtUtc: { } enteredAt } && _smWindowOpenedFor != enteredAt)
        {
            _smWindowOpenedFor = enteredAt;
            HostSmWindow.GetInstance().Show();
        }

        if (!IsActive) return;
        var view = session.BuildView();

        ImGui.SetNextWindowSize(new Vector2(640, 0), ImGuiCond.FirstUseEver);
        using var w = Window.Scope("Host Console", ref IsActive, ImGuiWindowFlags.None);
        if (!w.Visible) return;

        if (view == null || session.Record is not { } record)
        {
            ImGui.TextUnformatted("No server is running.");
            if (session.StopStatus.Message is { } stopMessage) PlainText.Wrapped(stopMessage);
            if (ImGui.Button("Close")) IsActive = false;
            return;
        }

        DrawStatus(view, record);
        ImGui.Separator();
        DrawAddresses(view);
        ImGui.Separator();
        DrawSlots(session, view, record);
        ImGui.Separator();
        DrawClock(session, view);
        ImGui.Separator();
        DrawSpaceMaster(session, view);
        ImGui.Separator();
        DrawFooter(session, view, record);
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
        PlainText.Disabled($"Save: {System.IO.Path.GetFileName(record.SavePath)}   pid {record.Pid}   started {record.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm}");
        ImGui.TextDisabled("The server keeps running if you close the game; reopen this console from the main menu.");
        foreach (var problem in view.Problems)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            PlainText.Wrapped(problem);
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
                    PlainText.Disabled("(" + line.Note + ")");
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
                ImGui.TextUnformatted(slot.IsHostFaction ? HostDisplayText.Safe(slot.Name) + " (you)" : HostDisplayText.Safe(slot.Name));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(slot.Claimed ? (string.IsNullOrEmpty(slot.PlayerName) ? "yes" : HostDisplayText.Safe(slot.PlayerName)) : "-");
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
                        PlainText.Tooltip(slot.Claimed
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
            PlainText.Wrapped(session.JoinError);
            ImGui.PopStyleColor();
        }
    }

    private void DrawClock(HostingSession session, HostConsoleView view)
    {
        DisplayHelpers.Header("CLOCK");
        if (view.Clock is { } clock)
        {
            ImGui.TextUnformatted($"Game time: {clock.GameTimeUtc:yyyy-MM-dd HH:mm}   {(clock.Running ? "running" : "paused")}"
                + (clock.PausedByVote ? " (waiting for players to be ready)" : "")
                + $"   step {HostClockSteps.Describe(clock.Step)}");
        }
        else if (view.TimeControlsEnabled)
            ImGui.TextDisabled("Reading the clock...");

        var smClock = view.SmClock ?? SmClockUi.Normal;
        if (smClock.Banner != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, smClock.Held ? new Vector4(1f, 0.85f, 0.3f, 1f) : new Vector4(0.5f, 0.85f, 1f, 1f));
            PlainText.Wrapped(smClock.Banner);
            ImGui.PopStyleColor();
        }
        if (!view.TimeControlsEnabled) ImGui.BeginDisabled();
        if (ImGui.Button("Pause")) RunClock(session, new HostClockRequest(HostClockAction.Pause));
        ImGui.SameLine();
        // Reveal and Edit hold the clock: the server refuses Resume and Step (and says so); Pause and Set step still work.
        ImGui.BeginDisabled(!smClock.ResumeEnabled);
        if (ImGui.Button("Resume")) RunClock(session, new HostClockRequest(HostClockAction.Resume));
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            PlainText.Tooltip(smClock.ResumeReason ?? "Starts the clock, and overrides waiting for players to be ready.");
        ImGui.SameLine();
        ImGui.BeginDisabled(!smClock.StepEnabled);
        if (ImGui.Button("Step once")) RunClock(session, new HostClockRequest(HostClockAction.StepOnce));
        ImGui.EndDisabled();
        if (!smClock.StepEnabled && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) PlainText.Tooltip(smClock.ResumeReason);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110);
        var labels = new string[HostClockSteps.Options.Length];
        for (int i = 0; i < labels.Length; i++) labels[i] = HostClockSteps.Options[i].Label;
        ImGui.Combo("##step", ref _stepIndex, labels, labels.Length);
        ImGui.SameLine();
        if (ImGui.Button("Set step"))
            RunClock(session, new HostClockRequest(HostClockAction.SetStep, HostClockSteps.Options[_stepIndex].Step));
        if (!view.TimeControlsEnabled) ImGui.EndDisabled();

        if (view.TimeControlsReason != null)
            PlainText.Disabled(view.TimeControlsReason);
        if (_clockMessage != null) PlainText.Wrapped(_clockMessage);
    }

    private void RunClock(HostingSession session, HostClockRequest request)
    {
        _clockMessage = null;
        var admin = session.Admin;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var result = await admin.ControlClockAsync(request).ConfigureAwait(false);
            _clockMessage = result.Success ? null : result.Reason;
        });
    }

    private void DrawSpaceMaster(HostingSession session, HostConsoleView view)
    {
        DisplayHelpers.Header("SPACE MASTER");
        if (view.SmThreshold is { } threshold)
            ImGui.TextUnformatted($"Consent needed: {threshold.Describe()}   (vote lasts {threshold.TimeoutSeconds} s; empty-server wait {threshold.DescribeWait()}; no answer, or leaving before voting, counts as no; a yes stays yes)");
        else
            ImGui.TextDisabled("Consent threshold: not read yet.");

        // Change the threshold (applies to the next vote, and is announced to the players and logged).
        ImGui.BeginDisabled(!view.TimeControlsEnabled);
        string[] choices = { "No vote", "Percent of players", "Every player" };
        ImGui.SetNextItemWidth(170);
        ImGui.Combo("##smchoice", ref _smChoice, choices, choices.Length);
        if (_smChoice == (int)SmConsentChoice.Percent)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90);
            ImGui.InputInt("%##smpercent", ref _smPercent);
        }
        ImGui.SetNextItemWidth(80);
        ImGui.InputText("Empty-server wait##smwait", ref _smEmptyWait, 32);
        ImGui.SameLine();
        if (ImGui.Button("Apply##sm"))
        {
            if (!HostSettings.TryParseEmptyWait(_smEmptyWait, out int wait) || wait < 0 || wait > HostSettings.MaxEmptyServerWaitSeconds)
                _smError = "The empty-server SM wait must be 0, a number of seconds, or a duration such as 1h, 30m or 5s (up to 7 days).";
            else
            {
                var t = _smChoice switch
                {
                    (int)SmConsentChoice.Percent => new SmConsentThreshold(SmConsentThresholdKind.Percent, _smPercent, view.SmThreshold?.TimeoutSeconds ?? 60, wait),
                    (int)SmConsentChoice.All => new SmConsentThreshold(SmConsentThresholdKind.All, 0, view.SmThreshold?.TimeoutSeconds ?? 60, wait),
                    _ => new SmConsentThreshold(SmConsentThresholdKind.None, 0, view.SmThreshold?.TimeoutSeconds ?? 60, wait),
                };
                _smError = t.Kind == SmConsentThresholdKind.Percent && t.Percent is < 1 or > 100
                    ? "The percentage must be between 1 and 100."
                    : null;
                if (_smError == null)
                {
                    var admin = session.Admin;
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        var r = await admin.SetSmConsentThresholdAsync(t).ConfigureAwait(false);
                        _smError = r.Success ? null : r.Reason;
                    });
                }
            }
        }
        ImGui.EndDisabled();
        if (_smError != null) PlainText.Wrapped(_smError);

        DrawReveal(session, view);

        var log = view.SmLog;
        if (log is { Count: > 0 } && ImGui.TreeNode($"SM log ({log.Count})##smlog"))
        {
            DrawSmLog(log);
            ImGui.TreePop();
        }
        else if (log is not { Count: > 0 })
            ImGui.TextDisabled("SM log: nothing yet. Every request, vote and entry is logged here and shown to all players (who and what kind of action only). The console also reads it from the admin channel.");
    }

    /// <summary>Who plus action kind, newest first. Never names or places: the server's log carries neither.</summary>
    internal static void DrawSmLog(System.Collections.Generic.IReadOnlyList<SmLogEntry> log)
    {
        if (!ImGui.BeginTable("smLogTable", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit)) return;
        ImGui.TableSetupColumn("Time");
        ImGui.TableSetupColumn("Who");
        ImGui.TableSetupColumn("Action");
        ImGui.TableHeadersRow();
        for (int i = log.Count - 1; i >= 0; i--)
        {
            var e = log[i];
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Utc.ToLocalTime().ToString("HH:mm:ss"));
            ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Who);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(e.ActionKind);
        }
        ImGui.EndTable();
    }

    private void DrawReveal(HostingSession session, HostConsoleView view)
    {
        var flow = session.Reveal;
        if (flow == null) return;
        ImGui.Spacing();
        bool serverRunning = view.Status == HostServerStatus.Running;
        string? why = flow.DisabledReason(serverRunning, view.SmSession, DateTime.UtcNow);
        bool idle = flow.Stage == SmRevealStage.Idle;
        ImGui.TextUnformatted("Open a Space Master session (the players are asked first):");
        foreach (var (kind, label, summary) in SmSessionRules.Kinds)
        {
            ImGui.BeginDisabled(why != null);
            if (ImGui.Button(label + "...##smkind" + (int)kind))
            {
                int timeout = view.SmThreshold?.TimeoutSeconds ?? 60;
                _ = flow.RequestAsync(serverRunning, timeout, DateTime.UtcNow, kind.ToString(), view.SmSession);
            }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) PlainText.Tooltip(summary);
            ImGui.SameLine();
        }
        ImGui.NewLine();
        if (why != null && idle)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.85f, 0.3f, 1f));
            PlainText.Wrapped("Space Master is not available right now. " + why);
            ImGui.PopStyleColor();
        }

        var activeKind = SmSessionRules.Label(flow.Kind);
        switch (flow.Stage)
        {
            case SmRevealStage.WaitingForPlayers:
                var waitLeft = flow.VoteEndsUtc is { } waitEnd ? Math.Max(0, (int)Math.Ceiling((waitEnd.ToUniversalTime() - DateTime.UtcNow).TotalSeconds)) : 0;
                var until = flow.VoteEndsUtc?.ToLocalTime();
                ImGui.TextUnformatted(until != null
                    ? $"{activeKind}: waiting for players until {until:HH:mm} ({waitLeft} s left). The request passes if nobody connects."
                    : $"{activeKind}: waiting for players. The request passes if nobody connects.");
                ImGui.SameLine();
                if (ImGui.SmallButton("Cancel request")) _ = flow.CancelAsync();
                break;
            case SmRevealStage.Requesting:
                var left = flow.VoteEndsUtc is { } end ? Math.Max(0, (int)Math.Ceiling((end.ToUniversalTime() - DateTime.UtcNow).TotalSeconds)) : 0;
                // While pending, tallies are hidden: show "N of M have answered", not yes/no counts.
                string answered = flow.CurrentVote is { } vote ? SmPromptModel.AnsweredLine(vote) + ". " : "";
                ImGui.TextUnformatted($"{activeKind}: {answered}waiting for the players' votes... {left} s");
                ImGui.SameLine();
                if (ImGui.SmallButton("Cancel request")) _ = flow.CancelAsync();
                break;
            case SmRevealStage.AwaitingConfirm:
                PlainText.Wrapped(SmSessionRules.HoldsClock(flow.Kind)
                    ? $"{activeKind} approved. Opening it pauses the game for everyone until you leave, shows every faction's information in a separate window, and is logged for everyone."
                    : $"{activeKind} approved. The game keeps running. It shows every faction's information (read-only) in a separate window, and is logged for everyone.");
                if (flow.CurrentVote is { } decided && !decided.TalliesHidden
                    && decided.State is Pulsar4X.Api.SmVoteState.Approved or Pulsar4X.Api.SmVoteState.ApprovedEmptyServer
                    && SmPromptModel.Result(decided) is { } tallies)
                    ImGui.TextUnformatted(tallies);
                if (flow.EnterRetryable)
                {
                    PlainText.Wrapped(flow.Message ?? SmRevealFlow.EnterDidNotStopInTime);
                    if (ImGui.Button("Retry")) _ = flow.ConfirmAsync();
                }
                else if (ImGui.Button("Open SM window")) _ = flow.ConfirmAsync();
                ImGui.SameLine();
                if (ImGui.Button("Not now")) _ = flow.CancelAsync();
                break;
            case SmRevealStage.Entered:
                ImGui.TextUnformatted($"In an SM session ({activeKind}).");
                ImGui.SameLine();
                if (ImGui.Button("Show SM window")) HostSmWindow.GetInstance().Show();
                ImGui.SameLine();
                if (ImGui.Button("Leave SM")) _ = flow.LeaveAsync();
                break;
        }
        if (flow.Message != null && flow.Stage == SmRevealStage.Idle) PlainText.Wrapped(flow.Message);
    }

    private void DrawFooter(HostingSession session, HostConsoleView view, HostedServerRecord record)
    {
        var stop = session.StopStatus;
        if (stop.InProgress)
        {
            ImGui.TextUnformatted(stop.Message);
            return;
        }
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
            PlainText.Wrapped(HostStopPlan.Warning(session.Admin.IsSupported, System.IO.Path.GetFileName(record.SavePath), force: false, windows: OperatingSystem.IsWindows()));
            ImGui.PopStyleColor();
            if (ImGui.Button("Stop Server")) { session.BeginStop(); _confirmStop = false; }
            ImGui.SameLine();
            if (ImGui.Button("Keep Running")) _confirmStop = false;
            ImGui.SameLine();
        }
        if (ImGui.Button("Close")) IsActive = false;
        if (stop.Phase == HostStopPhase.Failed)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            PlainText.Wrapped(stop.Message);
            ImGui.PopStyleColor();
            if (stop.CanForce && ImGui.Button("Stop without saving")) session.BeginStop(force: true);
        }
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
