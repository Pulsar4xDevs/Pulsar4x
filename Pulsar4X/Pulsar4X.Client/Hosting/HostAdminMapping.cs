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
        => new((SmConsentThresholdKind)(int)p.Mode, p.Mode == SmConsentMode.Percent ? p.Percent : 0, p.TimeoutSeconds);

    /// <summary>The policy to send: the threshold, keeping <paramref name="current"/>'s version and (unless the threshold names one) timeout.</summary>
    public static SmConsentPolicy ToPolicy(SmConsentThreshold t, SmConsentPolicy? current = null)
        => (current ?? new SmConsentPolicy()) with
        {
            Mode = (SmConsentMode)(int)t.Kind,
            Percent = t.Kind == SmConsentThresholdKind.Percent ? t.Percent : (current?.Percent ?? 50),
            TimeoutSeconds = t.TimeoutSeconds,
        };

    public static SmConsentOutcome ToOutcome(SmAccessOutcome o) => o switch
    {
        SmAccessOutcome.Approved => SmConsentOutcome.Approved,
        SmAccessOutcome.TimedOut => SmConsentOutcome.TimedOut,
        SmAccessOutcome.Cancelled => SmConsentOutcome.Cancelled,
        SmAccessOutcome.Failed => SmConsentOutcome.Failed,
        _ => SmConsentOutcome.Declined,
    };

    public static SmAccessResult ToAccessResult(AdminSmRequestResult? r)
    {
        if (r == null) return new SmAccessResult(SmConsentOutcome.Failed, "The server did not answer.");
        return new SmAccessResult(ToOutcome(r.Outcome), r.Reason);
    }

    /// <summary>The log line as shown: the server's role label and action kind only (names, ids and places never travel).</summary>
    public static SmLogEntry ToLogEntry(Pulsar4X.Api.SmLogEntry e) => new(e.RealUtc, e.Who, e.ActionKind);

    public static IReadOnlyList<SmLogEntry> ToLog(AdminSmLog? log)
        => log == null ? Array.Empty<SmLogEntry>() : log.Entries.Select(ToLogEntry).ToList();

    public static HostAdminResult ToResult(AdminResult? r)
        => r == null ? HostAdminResult.Fail("The server did not answer.") : new HostAdminResult(r.Success, r.Reason);

    public static HostSaveResult ToSave(AdminSaveResult? r)
        => r == null
            ? HostSaveResult.NotReachable("The server did not answer.")
            : new HostSaveResult(r.Success, r.Path, r.Reason);

    /// <summary>Whether the handoff file belongs to the server this record started (its pid) and speaks our version.</summary>
    public static bool HandoffMatches(AdminHandoff? h, HostedServerRecord record)
        => h is { Version: 1, Port: > 0 } && !string.IsNullOrEmpty(h.Token) && h.ProcessId == record.Pid
           && h.Address is "127.0.0.1" or "localhost";

    /// <summary>The prompt a player sees for an open vote they can still answer; null otherwise.</summary>
    public static SmConsentPrompt? ToPrompt(SmVoteStatus? v)
        => v is { State: SmVoteState.Open, CanVote: true, YourVote: null }
            ? new SmConsentPrompt(v.RequestId.ToString("N"), v.Requester.ToString(), v.AccessKind.ToString(), v.ExpiresUtc)
            : null;
}
