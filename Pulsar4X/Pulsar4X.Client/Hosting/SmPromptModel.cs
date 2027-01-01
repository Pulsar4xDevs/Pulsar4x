using System;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Hosting;

/// <summary>What a player's SM consent prompt shows. Counts only: the server never says who voted which way.</summary>
public sealed record SmPromptView(
    string RequestId,
    string Title,
    string Detail,
    double SecondsLeft,
    int Approvals,
    int Needed,
    int Eligible,
    int AnsweredCount,
    int Pending,
    bool TalliesHidden,
    string TallyLine,
    string? YourVoteLine,
    bool CanAnswer,
    bool Answered);

/// <summary>
/// Turns the server's <see cref="SmVoteStatus"/> into the prompt and result text. The countdown uses the server's own
/// clock (ExpiresUtc minus ServerNowUtc at receipt) and this computer's elapsed time since receipt, so a wrong local clock
/// does not skew it. Pure: pass the local time in.
/// </summary>
public sealed class SmVoteTimer
{
    private Guid _id;
    private SmVoteState _state;
    private DateTime _serverNow;
    private DateTime _receivedLocal;

    /// <summary>Call every frame with the latest vote and local time; re-anchors when a new vote or state arrives.</summary>
    public void Observe(SmVoteStatus? vote, DateTime nowLocalUtc)
    {
        if (vote == null) { _id = Guid.Empty; return; }
        if (vote.RequestId == _id && vote.State == _state && vote.ServerNowUtc == _serverNow) return;
        _id = vote.RequestId; _state = vote.State; _serverNow = vote.ServerNowUtc; _receivedLocal = nowLocalUtc;
    }

    /// <summary>Seconds until the vote times out (0 when it has).</summary>
    public double SecondsLeft(SmVoteStatus vote, DateTime nowLocalUtc)
        => Math.Max(0, (vote.ExpiresUtc - vote.ServerNowUtc).TotalSeconds - Math.Max(0, (nowLocalUtc - _receivedLocal).TotalSeconds));

    /// <summary>How long ago (local time) the current vote state arrived.</summary>
    public TimeSpan SinceReceived(DateTime nowLocalUtc) => nowLocalUtc - _receivedLocal;
}

public static class SmPromptModel
{
    /// <summary>The prompt for an open vote this player can still answer; null otherwise.</summary>
    public static SmPromptView? Prompt(SmVoteStatus? vote, SmVoteTimer timer, DateTime nowLocalUtc, bool locallyAnswered = false)
    {
        if (vote is not { State: SmVoteState.Open }) return null;
        bool answered = locallyAnswered || vote.YourVote != null;
        if (!vote.CanVote) return null;
        return new SmPromptView(
            vote.RequestId.ToString("N"),
            $"The {Requester(vote.Requester)} asks for Space Master {KindLabel(vote.AccessKind)} access",
            Detail(vote.AccessKind),
            timer.SecondsLeft(vote, nowLocalUtc),
            vote.Approvals, vote.Needed, vote.Eligible,
            AnsweredCount(vote), vote.Pending, vote.TalliesHidden || vote.State is SmVoteState.Open or SmVoteState.WaitingForPlayers,
            AnsweredLine(vote),
            YourVoteLine(answered ? vote.YourVote : null),
            CanAnswer: !answered,
            Answered: answered);
    }

    public static string Requester(SmRequesterRole role) => "host";

    private const string VoteRules = "Approving or declining is logged without your name. A yes stays yes if you then disconnect. No answer, or leaving before voting, counts as no.";

    /// <summary>What approving would allow, in plain words (no game content).</summary>
    public static string Detail(SmActionKind kind) => kind switch
    {
        SmActionKind.Reveal => "If enough players approve, the host can open a Space Master view that shows every faction's information (read-only). "
            + "The game is paused while the host looks. " + VoteRules,
        SmActionKind.Observe => "If enough players approve, the host can watch the game through a Space Master view that shows every faction's information (read-only). "
            + "The game keeps running and nothing can be changed. " + VoteRules,
        SmActionKind.Edit => "If enough players approve, the host can open Space Master tools that change the game. "
            + "The game is paused for the whole session. " + VoteRules,
        _ => "If enough players approve, the host can open a Space Master session. " + VoteRules,
    };

    /// <summary>The kind as the prompt names it ("Reveal", "Edit", "Observe").</summary>
    public static string KindLabel(SmActionKind kind) => SmSessionRules.Label(kind);

    /// <summary>How many have answered, from Eligible minus Pending. Used while tallies are hidden.</summary>
    public static int AnsweredCount(SmVoteStatus vote) => Math.Max(0, vote.Eligible - vote.Pending);

    /// <summary>"N of M have answered" (TES-38: show this while the vote is pending, not yes/no counts).</summary>
    public static string AnsweredLine(SmVoteStatus vote)
    {
        int answered = AnsweredCount(vote);
        int of = Math.Max(vote.Eligible, answered);
        return $"{answered} of {of} have answered";
    }

    /// <summary>What this voter chose, or a generic "you answered" when the choice is not on the status. Never anyone else's vote.</summary>
    public static string? YourVoteLine(SmVoteChoice? yours) => yours switch
    {
        SmVoteChoice.Approve => "You approved. Waiting for the others...",
        SmVoteChoice.Decline => "You declined. Waiting for the others...",
        SmVoteChoice.HostApproves => "You approved. Waiting for the others...",
        _ => "You answered. Waiting for the others...",
    };

    /// <summary>The empty-server wait line (not a prompt: nobody answers yet). Uses the server's clock, same as the vote countdown.</summary>
    public static string WaitingLine(SmVoteStatus vote, DateTime nowLocalUtc, SmVoteTimer? timer = null)
    {
        double left = timer?.SecondsLeft(vote, nowLocalUtc) ?? Math.Max(0, (vote.ExpiresUtc - vote.ServerNowUtc).TotalSeconds);
        // ExpiresUtc is the server's deadline; show it in local time.
        var until = vote.ExpiresUtc.ToLocalTime();
        return $"Waiting for players until {until:HH:mm} ({(int)Math.Ceiling(left)} s left). The request passes if nobody connects.";
    }

    /// <summary>A one-line result for a decided vote (counts only); null while it is still open.</summary>
    public static string? Result(SmVoteStatus? vote)
        => vote == null ? null : vote.State switch
        {
            SmVoteState.Open or SmVoteState.WaitingForPlayers => null,
            SmVoteState.Approved => $"SM {vote.AccessKind} request approved ({vote.Approvals} of {vote.Needed} needed).",
            SmVoteState.ApprovedEmptyServer => $"SM {vote.AccessKind} request approved: nobody connected during the empty-server wait.",
            SmVoteState.Refused => $"SM {vote.AccessKind} request refused (a decline, or leaving before voting, counts as no; {vote.Declines} declined, {vote.Needed} approvals were needed).",
            SmVoteState.TimedOut => $"SM {vote.AccessKind} request timed out (no answer, or leaving before voting, counts as no; a yes stays yes if that player then disconnects): {vote.Approvals} of {vote.Needed} approvals.",
            _ => $"SM {vote.AccessKind} request was cancelled.",
        };

    /// <summary>How long the result line stays up after it arrives.</summary>
    public static readonly TimeSpan ResultShownFor = TimeSpan.FromSeconds(12);

    /// <summary>"Space Master consent: no vote / 60% of connected players / every connected player".</summary>
    public static string PolicyLine(SmConsentPolicy p)
        => "Space Master consent: " + HostAdminMapping.ToThreshold(p).Describe()
            + $" (vote lasts {p.TimeoutSeconds} s; empty-server wait {HostSettings.DescribeEmptyWait(p.EmptyServerWaitSeconds)})";
}
