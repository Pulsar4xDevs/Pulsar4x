using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Hosting;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>
/// A joined player's side of Space Master consent in a multiplayer game: the host's request with a countdown and
/// Approve / Decline, the result when it is decided, and the SM log (who + what kind of action, never names or places).
/// It reads the server's vote, policy and log from <see cref="IClientGalaxy"/>; the answer is an SmConsentVoteCommand
/// through <see cref="ISmConsentClient"/>. Draws nothing unless there is a prompt, a fresh result, or the log is open.
/// </summary>
public class SmConsentWindow : UniquePulsarGuiWindow<SmConsentWindow>
{
    private readonly SmVoteTimer _timer = new();
    private ISmConsentClient? _consent;
    private IGameClient? _consentFor;
    private Guid _answeredId;
    private string? _error;
    private bool _showLog;
    private Guid _resultId;
    private SmVoteState _resultState;
    private DateTime _resultShownSince;

    private SmConsentWindow() { IsActive = true; }

    internal static SmConsentWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<SmConsentWindow>(out var window)) return window;
        return _uiState.AddUniqueWindow(new SmConsentWindow());
    }

    internal void ToggleLog() => _showLog = !_showLog;

    internal override void Display()
    {
        var client = _uiState.GameClient;
        if (client == null || _uiState.Lifecycle?.IsRemote != true) return;
        var galaxy = client.Galaxy;
        var vote = galaxy.SmVote;
        var now = DateTime.UtcNow;
        _timer.Observe(vote, now);

        if (!ReferenceEquals(_consentFor, client))
        {
            _consent?.Dispose();
            _consent = HostingSeams.SmConsentFactory(client);
            _consentFor = client;
        }

        // A new decided vote starts the result's display time.
        if (vote is { State: not SmVoteState.Open } && (vote.RequestId != _resultId || vote.State != _resultState))
        {
            _resultId = vote.RequestId; _resultState = vote.State; _resultShownSince = now;
        }

        if (vote is { State: SmVoteState.WaitingForPlayers })
            DrawWaiting(SmPromptModel.WaitingLine(vote, now, _timer));
        else if (SmPromptModel.Prompt(vote, _timer, now, _answeredId == vote?.RequestId) is { } prompt)
            DrawPrompt(prompt, galaxy.SmConsentPolicy.TimeoutSeconds);
        else if (vote != null && SmPromptModel.Result(vote) is { } result && now - _resultShownSince < SmPromptModel.ResultShownFor)
            DrawResult(result);

        if (_showLog) DrawLog(galaxy);
    }

    private void DrawPrompt(SmPromptView prompt, int timeoutSeconds)
    {
        ImGui.SetNextWindowPos(new Vector2(_uiState.ViewPort.Size.Width / 2f, 90), ImGuiCond.Appearing, new Vector2(0.5f, 0));
        ImGui.SetNextWindowFocus();
        bool open = true;
        using var w = Window.Scope("Space Master request##smprompt", ref open, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse);
        if (!w.Visible) return;
        ImGui.PushTextWrapPos(420);
        ImGui.TextUnformatted(prompt.Title);
        ImGui.TextUnformatted(prompt.Detail);
        ImGui.PopTextWrapPos();
        ImGui.Separator();
        int secs = (int)Math.Ceiling(prompt.SecondsLeft);
        ImGui.TextUnformatted($"Time left: {secs} s (no answer counts as no)");
        ImGui.ProgressBar((float)Math.Clamp(prompt.SecondsLeft / Math.Max(1, timeoutSeconds), 0, 1), new Vector2(300, 6), "");
        ImGui.TextUnformatted(prompt.TalliesHidden
            ? prompt.TallyLine
            : $"Approvals so far: {prompt.Approvals} of {prompt.Needed} needed ({prompt.Eligible} player(s) voting)");

        if (prompt.Answered)
        {
            ImGui.TextDisabled(prompt.YourVoteLine ?? "You answered. Waiting for the others...");
        }
        else
        {
            if (ImGui.Button("Approve")) Respond(prompt, approve: true);
            ImGui.SameLine();
            if (ImGui.Button("Decline")) Respond(prompt, approve: false);
        }
        if (_error != null) ImGui.TextWrapped(_error);
    }

    private void Respond(SmPromptView prompt, bool approve)
    {
        _error = null;
        if (_consent == null || !Guid.TryParse(prompt.RequestId, out var id)) return;
        _answeredId = id;
        var consent = _consent;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            bool ok = await consent.RespondAsync(prompt.RequestId, approve).ConfigureAwait(false);
            if (!ok) { _answeredId = Guid.Empty; _error = "The server did not accept your answer (the vote may have ended)."; }
        });
    }

    private void DrawWaiting(string line)
    {
        ImGui.SetNextWindowPos(new Vector2(_uiState.ViewPort.Size.Width / 2f, 90), ImGuiCond.Appearing, new Vector2(0.5f, 0));
        bool open = true;
        using var w = Window.Scope("Space Master request##smwait", ref open, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse);
        if (!w.Visible) return;
        ImGui.PushTextWrapPos(420);
        ImGui.TextUnformatted(line);
        ImGui.TextDisabled("Nobody is asked to vote yet. If a player joins, a normal vote starts.");
        ImGui.PopTextWrapPos();
    }

    private void DrawResult(string result)
    {
        ImGui.SetNextWindowPos(new Vector2(_uiState.ViewPort.Size.Width / 2f, 90), ImGuiCond.Appearing, new Vector2(0.5f, 0));
        bool open = true;
        using var w = Window.Scope("Space Master request result##smresult", ref open,
            ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing);
        if (!w.Visible) return;
        ImGui.PushTextWrapPos(420);
        ImGui.TextUnformatted(result);
        ImGui.PopTextWrapPos();
    }

    private void DrawLog(IClientGalaxy galaxy)
    {
        using var w = Window.Scope("Space Master log##smlogwin", ref _showLog, ImGuiWindowFlags.AlwaysAutoResize);
        if (!w.Visible) return;
        ImGui.TextUnformatted(SmPromptModel.PolicyLine(galaxy.SmConsentPolicy));
        var entries = new List<Pulsar4X.Client.Hosting.SmLogEntry>();
        foreach (var e in galaxy.SmLog) entries.Add(HostAdminMapping.ToLogEntry(e));
        if (entries.Count == 0) { ImGui.TextDisabled("Nothing yet. Requests, votes and entries are listed here for everyone."); return; }
        HostConsole.DrawSmLog(entries);
    }
}
