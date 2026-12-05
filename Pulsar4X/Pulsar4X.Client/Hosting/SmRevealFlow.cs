using System;
using System.Threading;
using Pulsar4X.Api;
using System.Threading.Tasks;

namespace Pulsar4X.Client.Hosting;

/// <summary>Opens the SM view of the hosted game on this computer, once the server has the console in an SM session: the first
/// snapshot is pulled and shown. See <see cref="SmViewSession"/> (the real one) and <see cref="UnavailableSmViewOpener"/>.</summary>
public interface ISmViewOpener
{
    /// <summary>False when this client cannot show an SM view of a hosted game; <see cref="MissingReason"/> says exactly what is missing.</summary>
    bool CanOpen { get; }
    string? MissingReason { get; }

    /// <summary>Why the last <see cref="OpenAsync"/> returned false (a player-facing line), or null.</summary>
    string? OpenError { get; }

    /// <summary>Called after the server accepted <c>admin.smEnter</c> (snapshots only work in a session): pull the first snapshot and
    /// show it. <paramref name="accessKind"/> is Reveal, Edit or Observe. False when it could not be done; the flow then leaves SM.</summary>
    Task<bool> OpenAsync(string accessKind, CancellationToken ct = default);
    void Close();
}

/// <summary>Used when a client has no way to show an SM view (a build without the SM window, or tests that need one). The
/// real client uses <see cref="SmViewSession"/>: the server now serves full-visibility snapshots (contract section 8).</summary>
public sealed class UnavailableSmViewOpener : ISmViewOpener
{
    public const string Missing = "This client has no SM view to show the hosted game's snapshots in, so SM stays disabled.";
    public bool CanOpen => false;
    public string? MissingReason => Missing;
    public string? OpenError => Missing;
    public Task<bool> OpenAsync(string accessKind, CancellationToken ct = default) => Task.FromResult(false);
    public void Close() { }
}

public enum SmRevealStage
{
    Idle,
    /// <summary>No non-host player is connected: waiting until ExpiresUtc, when it passes if still empty.</summary>
    WaitingForPlayers,
    /// <summary>Waiting for the players' votes.</summary>
    Requesting,
    /// <summary>Approved; waiting for the host's own local confirm.</summary>
    AwaitingConfirm,
    /// <summary>In the SM view.</summary>
    Entered,
}

/// <summary>
/// The SM gate for Reveal, Edit and Observe: consent request → local confirm → tell the server the console entered → pull the
/// first snapshot and open the view. The SM view's content is only ever reached through <see cref="ISmViewOpener.OpenAsync"/>,
/// after approval and the host's confirm. Snapshots only work once the server has the session (Entered), so the order is enter,
/// then open; if the view cannot open, the console leaves again at once. Pure logic over the admin channel and an opener; the console draws it.
/// </summary>
public sealed class SmRevealFlow
{
    private readonly IHostAdminChannel _admin;
    private readonly ISmViewOpener _opener;
    private string _kind;
    private CancellationTokenSource? _cts;

    public SmRevealFlow(IHostAdminChannel admin, ISmViewOpener opener, string accessKind = "Reveal")
    {
        _admin = admin; _opener = opener; _kind = accessKind;
    }

    public SmRevealStage Stage { get; private set; }

    /// <summary>The kind being requested or in use (Reveal, Edit or Observe).</summary>
    public SmActionKind Kind => SmSessionRules.TryParse(_kind, out var k) ? k : SmActionKind.Reveal;

    /// <summary>The kind of the session the console is in, or null when it is not in one.</summary>
    public SmActionKind? EnteredKind => Stage == SmRevealStage.Entered ? Kind : null;

    /// <summary>When the server accepted the entry (set while Entered).</summary>
    public DateTime? EnteredAtUtc { get; private set; }
    /// <summary>The last outcome or problem, for the console.</summary>
    public string? Message { get; private set; }
    /// <summary>Set when Requesting: when the vote ends at the latest (request time + the timeout).</summary>
    public DateTime? VoteEndsUtc { get; private set; }

    /// <summary>Why Reveal is disabled right now, or null when it can be started.</summary>
    public string? DisabledReason(bool serverRunning, HostSmSession? serverSession = null)
        => !_opener.CanOpen ? _opener.MissingReason
         : !serverRunning ? "The server is not running."
         : !_admin.IsSupported ? "The admin channel is not connected: " + _admin.UnsupportedReason
         : Stage is not SmRevealStage.Idle ? "An SM request is already in progress."
         : SmSessionRules.BlockedByServerState(serverSession);

    /// <summary>Ask for consent. Starts with a pending request so a long empty-server wait can be shown, then follows
    /// pushed vote events (WaitingForPlayers → Open → a final state). Waits until decided.</summary>
    public async Task<SmRevealStage> RequestAsync(bool serverRunning, int voteTimeoutSeconds, DateTime nowUtc, string? accessKind = null, HostSmSession? serverSession = null)
    {
        if (accessKind != null)
        {
            if (!SmSessionRules.TryParse(accessKind, out var wanted)) { Message = $"Unknown SM kind \"{accessKind}\"."; return Stage; }
            if (Stage == SmRevealStage.Idle) _kind = wanted.ToString();
        }
        if (DisabledReason(serverRunning, serverSession) is { } why) { Message = why; return Stage; }
        _cts = new CancellationTokenSource();
        Stage = SmRevealStage.Requesting;
        VoteEndsUtc = nowUtc.AddSeconds(voteTimeoutSeconds);
        Message = "Asking the players...";
        var started = await _admin.RequestSmPendingAsync(_kind, _cts.Token).ConfigureAwait(false);
        Apply(started, nowUtc);
        if (started.Outcome != SmConsentOutcome.Pending) return Stage;

        var id = started.Vote?.RequestId;
        var tcs = new TaskCompletionSource<SmRevealStage>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnVote(Pulsar4X.Api.SmVoteStatus vote)
        {
            if (id != null && vote.RequestId != id) return;
            Apply(HostAdminMapping.ToAccessResult(vote) ?? new SmAccessResult(SmConsentOutcome.Pending, Vote: vote), DateTime.UtcNow);
            if (Stage is not (SmRevealStage.WaitingForPlayers or SmRevealStage.Requesting))
                tcs.TrySetResult(Stage);
        }
        _admin.SmVoteReceived += OnVote;
        try
        {
            // Already-final (a race with the first event) or wait.
            if (Stage is not (SmRevealStage.WaitingForPlayers or SmRevealStage.Requesting)) return Stage;
            return await tcs.Task.WaitAsync(_cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (Stage is SmRevealStage.WaitingForPlayers or SmRevealStage.Requesting)
            { Stage = SmRevealStage.Idle; Message = "The request was cancelled."; }
            return Stage;
        }
        finally { _admin.SmVoteReceived -= OnVote; VoteEndsUtc = Stage is SmRevealStage.WaitingForPlayers or SmRevealStage.Requesting ? VoteEndsUtc : null; }
    }

    private void Apply(SmAccessResult result, DateTime nowUtc)
    {
        if (result.Outcome == SmConsentOutcome.Pending)
        {
            var vote = result.Vote;
            if (vote is { State: Pulsar4X.Api.SmVoteState.WaitingForPlayers })
            {
                Stage = SmRevealStage.WaitingForPlayers;
                VoteEndsUtc = vote.ExpiresUtc;
                Message = SmPromptModel.WaitingLine(vote, nowUtc);
            }
            else
            {
                Stage = SmRevealStage.Requesting;
                VoteEndsUtc = vote?.ExpiresUtc ?? VoteEndsUtc;
                Message = "Asking the players...";
            }
            return;
        }
        VoteEndsUtc = null;
        if (result.Outcome == SmConsentOutcome.Approved)
        {
            Stage = SmRevealStage.AwaitingConfirm;
            Message = result.EmptyServer
                ? "Approved: nobody connected during the empty-server wait. Confirm to open the SM view."
                : "The players approved. Confirm to open the SM view.";
        }
        else
        {
            Stage = SmRevealStage.Idle;
            Message = result.Outcome switch
            {
                SmConsentOutcome.Declined => "The players declined (a decline, or leaving before voting, counts as no). The SM view stays closed.",
                SmConsentOutcome.TimedOut => "The vote timed out (no answer, or leaving before voting, counts as no; a yes stays yes if that player then disconnects). The SM view stays closed.",
                SmConsentOutcome.Cancelled => "The request was cancelled.",
                _ => result.Reason ?? "The request could not be made.",
            };
        }
    }

    /// <summary>Withdraw an open request (including the empty-server wait).</summary>
    public async Task CancelAsync()
    {
        if (Stage is SmRevealStage.Requesting or SmRevealStage.WaitingForPlayers)
        {
            _cts?.Cancel();
            await _admin.CancelSmRequestAsync().ConfigureAwait(false);
        }
        else if (Stage == SmRevealStage.AwaitingConfirm) { Stage = SmRevealStage.Idle; Message = "Cancelled."; }
    }

    /// <summary>The host's local confirm after approval: tell the server the console entered (logged), then pull the first snapshot
    /// and open the view. If the view cannot open the console leaves SM again, so the server is never left holding the clock for nothing.</summary>
    public async Task<bool> ConfirmAsync()
    {
        if (Stage != SmRevealStage.AwaitingConfirm) return false;
        if (!_opener.CanOpen)
        {
            Stage = SmRevealStage.Idle; Message = _opener.MissingReason;
            return false;
        }
        var entered = await _admin.EnterSmAsync().ConfigureAwait(false);
        if (!entered.Success)
        {
            Stage = SmRevealStage.Idle; Message = entered.Reason ?? "The server did not accept SM entry.";
            return false;
        }
        if (!await _opener.OpenAsync(_kind).ConfigureAwait(false))
        {
            var reason = _opener.OpenError ?? "The SM view could not be opened.";
            _opener.Close();
            await _admin.LeaveSmAsync().ConfigureAwait(false);
            Stage = SmRevealStage.Idle; Message = reason;
            return false;
        }
        Stage = SmRevealStage.Entered;
        EnteredAtUtc = DateTime.UtcNow;
        Message = SmSessionRules.HoldsClock(Kind) ? "In the SM view. The game is paused until you leave." : "In the SM view. The game keeps running.";
        return true;
    }

    /// <summary>Leave the SM view and tell the server (logged as Left, or ObserveLeft). The clock goes back as it was for Reveal and Edit.</summary>
    public async Task LeaveAsync()
    {
        if (Stage != SmRevealStage.Entered) return;
        _opener.Close();
        Stage = SmRevealStage.Idle; EnteredAtUtc = null; Message = "Left the SM view.";
        await _admin.LeaveSmAsync().ConfigureAwait(false);
    }

    /// <summary>The server no longer has the session (it ended on its side, or the connection dropped): close the view without calling it.</summary>
    public void MarkEnded(string reason)
    {
        if (Stage != SmRevealStage.Entered) return;
        _opener.Close();
        Stage = SmRevealStage.Idle; EnteredAtUtc = null; Message = reason;
    }
}
