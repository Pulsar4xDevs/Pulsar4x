using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Client.Hosting;

/// <summary>
/// Pure mapping between the server's admin/SM types (Pulsar4X.Api) and the client's seam types. No I/O.
/// </summary>
public static class HostAdminMapping
{
    public static HostClockStatus ToClock(AdminClock c) => new(c.Running, c.GameTimeUtc, c.Step, c.PausedByVote);

    public static AdminClockRequest ToRequest(HostClockRequest r)
        => new((AdminClockAction)(int)r.Action, r.Step);

    public static SmConsentThreshold ToThreshold(SmConsentPolicy p)
        => new((SmConsentThresholdKind)(int)p.Mode, p.Mode == SmConsentMode.Percent ? p.Percent : 0, p.TimeoutSeconds, p.EmptyServerWaitSeconds);

    /// <summary>The policy to send: the threshold, keeping <paramref name="current"/>'s version and (unless the threshold names one) timeout.</summary>
    public static SmConsentPolicy ToPolicy(SmConsentThreshold t, SmConsentPolicy? current = null)
        => (current ?? new SmConsentPolicy()) with
        {
            Mode = (SmConsentMode)(int)t.Kind,
            Percent = t.Kind == SmConsentThresholdKind.Percent ? t.Percent : (current?.Percent ?? 50),
            TimeoutSeconds = t.TimeoutSeconds,
            EmptyServerWaitSeconds = t.EmptyServerWaitSeconds,
        };

    /// <summary>Approved and ApprovedEmptyServer both mean granted. Failed is never mapped to Declined.</summary>
    public static SmConsentOutcome ToOutcome(SmAccessOutcome o) => o switch
    {
        SmAccessOutcome.Approved => SmConsentOutcome.Approved,
        SmAccessOutcome.ApprovedEmptyServer => SmConsentOutcome.Approved,
        SmAccessOutcome.Declined => SmConsentOutcome.Declined,
        SmAccessOutcome.TimedOut => SmConsentOutcome.TimedOut,
        SmAccessOutcome.Cancelled => SmConsentOutcome.Cancelled,
        SmAccessOutcome.Pending => SmConsentOutcome.Pending,
        _ => SmConsentOutcome.Failed,
    };

    public static SmAccessResult ToAccessResult(AdminSmRequestResult? r)
    {
        if (r == null) return new SmAccessResult(SmConsentOutcome.Failed, "The server did not answer.");
        // Success=false always comes with Outcome=Failed (and a Reason), including the client's TimedOut / ConnectionLost.
        // Success=true is not approval: read Outcome. Never map Failed to Declined.
        return new SmAccessResult(ToOutcome(r.Outcome), r.Reason,
            EmptyServer: r.Outcome == SmAccessOutcome.ApprovedEmptyServer,
            Vote: r.Vote,
            RetryAfterSeconds: r.RetryAfterSeconds);
    }

    /// <summary>A final vote state as an access result; null while it is still WaitingForPlayers or Open.</summary>
    public static SmAccessResult? ToAccessResult(SmVoteStatus? vote)
        => vote == null ? null : vote.State switch
        {
            SmVoteState.Approved => new SmAccessResult(SmConsentOutcome.Approved, Vote: vote),
            SmVoteState.ApprovedEmptyServer => new SmAccessResult(SmConsentOutcome.Approved, "Nobody connected during the empty-server wait.", EmptyServer: true, Vote: vote),
            SmVoteState.Refused => new SmAccessResult(SmConsentOutcome.Declined, Vote: vote),
            SmVoteState.TimedOut => new SmAccessResult(SmConsentOutcome.TimedOut, Vote: vote),
            SmVoteState.Cancelled => new SmAccessResult(SmConsentOutcome.Cancelled, Vote: vote),
            _ => null,
        };

    public static bool IsFinal(SmVoteState state)
        => state is not (SmVoteState.Open or SmVoteState.WaitingForPlayers);

    /// <summary>
    /// The log line as shown in the console and to players: the server's role label and action kind only.
    /// A <see cref="SmLogKind.Voted"/> line is always the plain "Voted" form, even when a legacy <c>ActionKind</c> still
    /// carries the choice (the server no longer sets <c>Vote</c>; older saves might).
    /// </summary>
    public static SmLogEntry ToLogEntry(Pulsar4X.Api.SmLogEntry e)
        => new(e.RealUtc, e.Who, VisibleActionKind(e));

    /// <summary>"Voted" with no choice for a vote line; otherwise the server's ActionKind.</summary>
    public static string VisibleActionKind(Pulsar4X.Api.SmLogEntry e)
        => e.Kind == SmLogKind.Voted ? "Voted" : e.ActionKind;

    public static IReadOnlyList<SmLogEntry> ToLog(AdminSmLog? log)
        => log == null ? Array.Empty<SmLogEntry>() : log.Entries.Select(ToLogEntry).ToList();

    public static HostAdminResult ToResult(AdminResult? r)
        => r == null ? HostAdminResult.Fail("The server did not answer.")
         : r.TimedOut ? HostAdminResult.Fail(r.Reason ?? "No reply from the server in time.")
         : r.ConnectionLost ? HostAdminResult.Fail(r.Reason ?? "The admin connection was lost.")
         : new HostAdminResult(r.Success, r.Reason);

    /// <summary>Result methods no longer return null: a missing reply is TimedOut or ConnectionLost. A leftover null
    /// (getters) is treated as unreachable. TimedOut is not unreachable and must not be used as a kill signal.</summary>
    public static HostSaveResult ToSave(AdminSaveResult? r)
        => r == null ? HostSaveResult.NotReachable("The server did not answer.")
         : r.Success ? new HostSaveResult(true, r.Path, r.Reason)
         : r.TimedOut ? HostSaveResult.TimedOutResult(r.Reason ?? "The server did not answer in time (it may still be saving).")
         : r.ConnectionLost ? HostSaveResult.ConnectionLostResult(r.Reason ?? "The admin connection was lost.")
         : new HostSaveResult(false, r.Path, r.Reason);

    /// <summary>Whether the handoff file belongs to the server this record started (its pid) and speaks our version.</summary>
    public static bool HandoffMatches(AdminHandoff? h, HostedServerRecord record)
        => h is { Version: 1, Port: > 0 } && !string.IsNullOrEmpty(h.Token) && h.ProcessId == record.Pid
           && h.Address is "127.0.0.1" or "localhost";

    public static HostSmSession? ToSession(AdminStatus? s) => s == null ? null : new HostSmSession(s.SmState, s.SmAction);

    public static HostSmEditResult ToEditResult(AdminSmEditResult? r)
        => r == null ? HostSmEditResult.Fail("The server did not answer.")
         : r.TimedOut ? HostSmEditResult.Fail(r.Reason ?? "No reply from the server in time.") with { TimedOut = true }
         : r.ConnectionLost ? HostSmEditResult.Fail(r.Reason ?? "The admin connection was lost.") with { ConnectionLost = true }
         : new HostSmEditResult(r.Success, r.Reason, r.Applied);

    /// <summary>A pulled snapshot as a result: Success only with a decoded galaxy. A failure keeps the server's Reason and
    /// RetryAfterMs (the throttle). The galaxy is made here, so call this off the UI thread for a big game.</summary>
    public static HostSmSnapshotResult ToSnapshotResult(AdminSmSnapshot? s, DateTime receivedUtc)
    {
        if (s == null) return HostSmSnapshotResult.Fail("The server did not answer.");
        var info = s.Info;
        if (!s.Success)
            return new HostSmSnapshotResult(false, s.Reason ?? info?.Reason ?? "No snapshot.", info?.RetryAfterMs,
                TimedOut: info?.TimedOut ?? false, ConnectionLost: info?.ConnectionLost ?? false);
        var galaxy = s.ToGalaxy();
        return new HostSmSnapshotResult(true, Snapshot: new HostSmSnapshot(galaxy, info!.SnapshotId, info.GameTimeUtc, info.ClockRunning,
            info.Systems, info.Entities, info.Session, info.CompressedBytes, info.ChunkCount, receivedUtc, info.Factions));
    }

    /// <summary>The prompt a player sees for an open vote they can still answer; null otherwise.</summary>
    public static SmConsentPrompt? ToPrompt(SmVoteStatus? v)
        => v is { State: SmVoteState.Open, CanVote: true, YourVote: null }
            ? new SmConsentPrompt(v.RequestId.ToString("N"), v.Requester.ToString(), v.AccessKind.ToString(), v.ExpiresUtc)
            : null;
}
