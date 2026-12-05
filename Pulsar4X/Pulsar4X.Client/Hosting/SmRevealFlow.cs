using System;
using System.Threading;
using System.Threading.Tasks;

namespace Pulsar4X.Client.Hosting;

/// <summary>Opens the SM (Reveal) view of the hosted game on this computer. See <see cref="UnavailableSmViewOpener"/>.</summary>
public interface ISmViewOpener
{
    /// <summary>False when this client cannot show an SM view of a hosted game; <see cref="MissingReason"/> says exactly what is missing.</summary>
    bool CanOpen { get; }
    string? MissingReason { get; }
    Task<bool> OpenAsync(CancellationToken ct = default);
    void Close();
}

/// <summary>
/// The only opener today: the server's admin channel has no way to give the console a GameMaster view of the hosted game
/// (<c>admin.smEnter</c> only records the state and writes the log line), so Reveal stays disabled rather than ask the players
/// for consent to something that cannot be shown. See contract section 7.
/// </summary>
public sealed class UnavailableSmViewOpener : ISmViewOpener
{
    public const string Missing =
        "Needs engine support: the server has no network SM bind. The admin channel's smEnter only records state and logs "
        + "\"Entered\"; it cannot open a GameMaster view of the hosted game (it needs a GameMaster session on the admin channel, "
        + "or SM snapshots). The consent vote and log already work.";
    public bool CanOpen => false;
    public string? MissingReason => Missing;
    public Task<bool> OpenAsync(CancellationToken ct = default) => Task.FromResult(false);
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
/// Reveal's gate: consent request → local confirm → open the SM view, only if approved. The SM view's content is only ever
/// reached through <see cref="ISmViewOpener.OpenAsync"/>, after approval and the host's confirm, and the server is told
/// Entered only once the view actually opened. Pure logic over the admin channel and an opener; the console draws it.
/// </summary>
public sealed class SmRevealFlow
{
    private readonly IHostAdminChannel _admin;
    private readonly ISmViewOpener _opener;
    private readonly string _kind;
    private CancellationTokenSource? _cts;

    public SmRevealFlow(IHostAdminChannel admin, ISmViewOpener opener, string accessKind = "Reveal")
    {
        _admin = admin; _opener = opener; _kind = accessKind;
    }

    public SmRevealStage Stage { get; private set; }
    /// <summary>The last outcome or problem, for the console.</summary>
    public string? Message { get; private set; }
    /// <summary>Set when Requesting: when the vote ends at the latest (request time + the timeout).</summary>
    public DateTime? VoteEndsUtc { get; private set; }

    /// <summary>Why Reveal is disabled right now, or null when it can be started.</summary>
    public string? DisabledReason(bool serverRunning)
        => !_opener.CanOpen ? _opener.MissingReason
         : !serverRunning ? "The server is not running."
         : !_admin.IsSupported ? "The admin channel is not connected: " + _admin.UnsupportedReason
         : Stage is not SmRevealStage.Idle ? "Reveal is already in progress."
         : null;

    /// <summary>Ask for consent. Starts with a pending request so a long empty-server wait can be shown, then follows
    /// pushed vote events (WaitingForPlayers → Open → a final state). Waits until decided.</summary>
    public async Task<SmRevealStage> RequestAsync(bool serverRunning, int voteTimeoutSeconds, DateTime nowUtc)
    {
        if (DisabledReason(serverRunning) is { } why) { Message = why; return Stage; }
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

    /// <summary>The host's local confirm after approval: open the view, then tell the server (logged as Entered).</summary>
    public async Task<bool> ConfirmAsync()
    {
        if (Stage != SmRevealStage.AwaitingConfirm) return false;
        if (!_opener.CanOpen)
        {
            Stage = SmRevealStage.Idle; Message = _opener.MissingReason;
            return false;
        }
        if (!await _opener.OpenAsync().ConfigureAwait(false))
        {
            Stage = SmRevealStage.Idle; Message = "The SM view could not be opened.";
            return false;
        }
        var entered = await _admin.EnterSmAsync().ConfigureAwait(false);
        if (!entered.Success)
        {
            _opener.Close();
            Stage = SmRevealStage.Idle; Message = entered.Reason ?? "The server did not accept SM entry.";
            return false;
        }
        Stage = SmRevealStage.Entered; Message = "In the SM view.";
        return true;
    }

    /// <summary>Leave the SM view and tell the server (logged as Left).</summary>
    public async Task LeaveAsync()
    {
        if (Stage != SmRevealStage.Entered) return;
        _opener.Close();
        await _admin.LeaveSmAsync().ConfigureAwait(false);
        Stage = SmRevealStage.Idle; Message = "Left the SM view.";
    }
}
