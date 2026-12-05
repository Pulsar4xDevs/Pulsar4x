using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Hosting;

// The client's view of the server's host admin channel and SM consent (docs/plans/in-client-hosting.md and
// /workspace/pulsar4x-team/notes/mp-hosting-contract-20261205.md). The real implementations are
// AdminChannelHostChannel (over Pulsar4X.Api.Net.AdminChannelClient) and GameClientSmConsent (over the player's
// IGameClient); the Unsupported* ones are what the console uses before the admin handoff file shows up and in tests.

/// <summary>The hosted game's clock as the admin channel reports it. No game content beyond the clock.</summary>
public sealed record HostClockStatus(bool Running, DateTime GameTimeUtc, TimeSpan Step, bool PausedByVote);

/// <summary>Same order as the server's AdminClockAction.</summary>
public enum HostClockAction { Pause, Resume, StepOnce, SetStep }

/// <summary>A clock request; <see cref="Step"/> is used by <see cref="HostClockAction.SetStep"/> (and, optionally, StepOnce).</summary>
public sealed record HostClockRequest(HostClockAction Action, TimeSpan? Step = null);

/// <summary>How many players must approve SM access (saved with the game). Same order as the server's SmConsentMode.</summary>
public enum SmConsentThresholdKind { None, Percent, All }

public sealed record SmConsentThreshold(
    SmConsentThresholdKind Kind,
    int Percent = 0,
    int TimeoutSeconds = 60,
    int EmptyServerWaitSeconds = HostSettings.DefaultEmptyServerWaitSeconds)
{
    /// <summary>"None", "All" or "60%", as the settings and the console show it.</summary>
    public string Describe() => Kind switch
    {
        SmConsentThresholdKind.None => "no vote",
        SmConsentThresholdKind.All => "every connected player",
        _ => $"{Percent}% of connected players",
    };

    public string DescribeWait() => HostSettings.DescribeEmptyWait(EmptyServerWaitSeconds);
}

public enum SmConsentOutcome { Approved, Declined, TimedOut, Cancelled, Failed, Pending, NeedsServerSupport }

/// <summary>The decided answer to a Reveal/Edit request. <see cref="Reason"/> is player-facing (Failed, NeedsServerSupport).
/// <see cref="EmptyServer"/> is set when access was granted because the empty-server wait ran out with nobody connected.</summary>
public sealed record SmAccessResult(SmConsentOutcome Outcome, string? Reason = null, bool EmptyServer = false, Pulsar4X.Api.SmVoteStatus? Vote = null);

/// <summary>An SM action log line: who (a role label: Host, A player, Vote) and what kind of action. No names, ids or places.</summary>
public sealed record SmLogEntry(DateTime Utc, string Who, string ActionKind);

/// <summary>A pending request shown to a player.</summary>
public sealed record SmConsentPrompt(string RequestId, string Requester, string AccessKind, DateTime ExpiresUtc);

/// <summary>The outcome of an admin action; <see cref="Reason"/> is player-facing when it failed.</summary>
public sealed record HostAdminResult(bool Success, string? Reason = null)
{
    public static HostAdminResult Ok() => new(true);
    public static HostAdminResult Fail(string reason) => new(false, reason);
    public static readonly HostAdminResult Unsupported = new(false, UnsupportedHostAdminChannel.Reason);
}

/// <summary>The result of a save or shutdown: where it was written when it succeeded.</summary>
public sealed record HostSaveResult(bool Success, string? Path, string? Reason)
{
    /// <summary>Never connected, or the connection ended. Not set for a client-side inactivity timeout (see <see cref="TimedOut"/>).</summary>
    public bool Unreachable { get; init; }
    /// <summary>No reply and no progress for the whole save window. The server may still be saving: do not treat this as dead.</summary>
    public bool TimedOut { get; init; }
    /// <summary>The admin connection ended before a reply. The process may have exited (a successful shutdown) or dropped.</summary>
    public bool ConnectionLost { get; init; }
    public static HostSaveResult NotReachable(string reason) => new(false, null, reason) { Unreachable = true };
    public static HostSaveResult TimedOutResult(string reason) => new(false, null, reason) { TimedOut = true };
    public static HostSaveResult ConnectionLostResult(string reason) => new(false, null, reason) { ConnectionLost = true, Unreachable = true };
}

/// <summary>The host's admin connection to its own server (loopback only, separate from any faction session).</summary>
public interface IHostAdminChannel : IDisposable
{
    /// <summary>True while the handoff was found, the hello accepted and the connection is up; every call below then
    /// works. False otherwise: calls fail softly.</summary>
    bool IsSupported { get; }

    /// <summary>Player-facing reason when <see cref="IsSupported"/> is false.</summary>
    string UnsupportedReason { get; }

    Task<HostClockStatus?> GetClockAsync(CancellationToken ct = default);
    Task<HostAdminResult> ControlClockAsync(HostClockRequest request, CancellationToken ct = default);

    /// <summary>Ask the server to write its game to <paramref name="path"/> (null: over the save it was started from).
    /// <paramref name="onProgress"/> is called on the first "Saving" ack and about every 5 s after.</summary>
    Task<HostSaveResult> SaveAsync(string? path, CancellationToken ct = default, Action<string>? onProgress = null);

    /// <summary>Ask the server to save and exit. On Success it exits about a quarter of a second later; on failure
    /// (the save failed) it keeps running. A TimedOut result means no progress for the save window: the server may still
    /// be saving, so do not kill it on that alone.</summary>
    Task<HostSaveResult> ShutdownAsync(CancellationToken ct = default, Action<string>? onProgress = null);

    Task<SmConsentThreshold?> GetSmConsentThresholdAsync(CancellationToken ct = default);
    Task<HostAdminResult> SetSmConsentThresholdAsync(SmConsentThreshold threshold, CancellationToken ct = default);

    /// <summary>Pushed SM vote states after <c>admin.subscribe</c> (WaitingForPlayers, Open, then a final state). Match by RequestId.</summary>
    event Action<Pulsar4X.Api.SmVoteStatus>? SmVoteReceived;

    /// <summary>Start an SM request and return at once (Pending, or already decided). Prefer this for a long empty-server wait.</summary>
    Task<SmAccessResult> RequestSmPendingAsync(string accessKind, CancellationToken ct = default);

    /// <summary>Ask for SM access and wait until it is decided (via pending + pushed vote events, not a blocking
    /// <c>RequestSmAsync</c>). Under "no vote" it is approved at once. ApprovedEmptyServer is mapped to Approved.</summary>
    Task<SmAccessResult> RequestSmAccessAsync(string accessKind, CancellationToken ct = default);
    Task<HostAdminResult> CancelSmRequestAsync(CancellationToken ct = default);

    /// <summary>Tell the server the console has entered / left SM (after approval and the local confirm). Logged.</summary>
    Task<HostAdminResult> EnterSmAsync(CancellationToken ct = default);
    Task<HostAdminResult> LeaveSmAsync(CancellationToken ct = default);

    Task<IReadOnlyList<SmLogEntry>> GetSmLogAsync(CancellationToken ct = default);
}

/// <summary>A player's side of SM consent: the prompt to answer, the shared SM log, and the answer.</summary>
public interface ISmConsentClient : IDisposable
{
    bool IsSupported { get; }
    event Action<SmConsentPrompt>? PromptReceived;
    event Action<SmLogEntry>? LogEntryReceived;
    Task<bool> RespondAsync(string requestId, bool approve, CancellationToken ct = default);
}

/// <summary>Used before the admin handoff shows up, and when there is no server.</summary>
public sealed class UnsupportedHostAdminChannel : IHostAdminChannel
{
    public const string Reason = "The admin channel is not connected (the server has not offered it yet, or it cannot be reached).";
    public bool IsSupported => false;
    public string UnsupportedReason => Reason;
    public Task<HostClockStatus?> GetClockAsync(CancellationToken ct = default) => Task.FromResult<HostClockStatus?>(null);
    public Task<HostAdminResult> ControlClockAsync(HostClockRequest request, CancellationToken ct = default) => Task.FromResult(HostAdminResult.Unsupported);
    public Task<HostSaveResult> SaveAsync(string? path, CancellationToken ct = default, Action<string>? onProgress = null) => Task.FromResult(HostSaveResult.NotReachable(Reason));
    public Task<HostSaveResult> ShutdownAsync(CancellationToken ct = default, Action<string>? onProgress = null) => Task.FromResult(HostSaveResult.NotReachable(Reason));
    public Task<SmConsentThreshold?> GetSmConsentThresholdAsync(CancellationToken ct = default) => Task.FromResult<SmConsentThreshold?>(null);
    public Task<HostAdminResult> SetSmConsentThresholdAsync(SmConsentThreshold threshold, CancellationToken ct = default) => Task.FromResult(HostAdminResult.Unsupported);
    public event Action<Pulsar4X.Api.SmVoteStatus>? SmVoteReceived { add { } remove { } }
    public Task<SmAccessResult> RequestSmPendingAsync(string accessKind, CancellationToken ct = default) => Task.FromResult(new SmAccessResult(SmConsentOutcome.NeedsServerSupport, Reason));
    public Task<SmAccessResult> RequestSmAccessAsync(string accessKind, CancellationToken ct = default) => Task.FromResult(new SmAccessResult(SmConsentOutcome.NeedsServerSupport, Reason));
    public Task<HostAdminResult> CancelSmRequestAsync(CancellationToken ct = default) => Task.FromResult(HostAdminResult.Unsupported);
    public Task<HostAdminResult> EnterSmAsync(CancellationToken ct = default) => Task.FromResult(HostAdminResult.Unsupported);
    public Task<HostAdminResult> LeaveSmAsync(CancellationToken ct = default) => Task.FromResult(HostAdminResult.Unsupported);
    public Task<IReadOnlyList<SmLogEntry>> GetSmLogAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SmLogEntry>>(Array.Empty<SmLogEntry>());
    public void Dispose() { }
}

/// <summary>Used when there is no game client.</summary>
public sealed class UnsupportedSmConsentClient : ISmConsentClient
{
    public bool IsSupported => false;
    public event Action<SmConsentPrompt>? PromptReceived { add { } remove { } }
    public event Action<SmLogEntry>? LogEntryReceived { add { } remove { } }
    public Task<bool> RespondAsync(string requestId, bool approve, CancellationToken ct = default) => Task.FromResult(false);
    public void Dispose() { }
}

/// <summary>Where the client gets its admin channel and SM consent client. The defaults are the real ones.</summary>
public static class HostingSeams
{
    public static Func<HostedServerRecord, IHostAdminChannel> AdminChannelFactory { get; set; } = record => new AdminChannelHostChannel(record);
    public static Func<IGameClient?, ISmConsentClient> SmConsentFactory { get; set; } = client => client == null ? new UnsupportedSmConsentClient() : new GameClientSmConsent(client);
}
