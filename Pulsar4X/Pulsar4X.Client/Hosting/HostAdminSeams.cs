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

/// <summary>The decided answer to a Reveal/Edit/Observe request. <see cref="Reason"/> is player-facing (Failed, NeedsServerSupport).
/// <see cref="EmptyServer"/> is set when access was granted because the empty-server wait ran out with nobody connected.</summary>
public sealed record SmAccessResult(SmConsentOutcome Outcome, string? Reason = null, bool EmptyServer = false, Pulsar4X.Api.SmVoteStatus? Vote = null,
    int? RetryAfterSeconds = null);

/// <summary>The server's SM session as <c>admin.status</c> reports it: <see cref="SmAccessState.Entered"/> with the kind means the
/// console is in SM now (Reveal/Edit: the clock is held; Observe: the game runs).</summary>
public sealed record HostSmSession(Pulsar4X.Api.Net.SmAccessState State, Pulsar4X.Api.SmActionKind? Action);

/// <summary>One pulled SM snapshot, decoded into a fresh galaxy (a new one per snapshot; it never updates itself).
/// Everything else here is the snapshot's header: counts, game time and whether the clock was running when it was built.</summary>
public sealed record HostSmSnapshot(
    IClientGalaxy Galaxy,
    Guid SnapshotId,
    DateTime GameTimeUtc,
    bool ClockRunning,
    int Systems,
    int Entities,
    Pulsar4X.Api.SmActionKind? Session,
    long CompressedBytes,
    int ChunkCount,
    DateTime ReceivedUtc,
    int Factions = 0);

/// <summary>A snapshot attempt. <see cref="RetryAfterMs"/> is the server's throttle (honour it); TimedOut/ConnectionLost are the
/// client-side flags (the server may still be fine on TimedOut).</summary>
public sealed record HostSmSnapshotResult(bool Success, string? Reason = null, int? RetryAfterMs = null, HostSmSnapshot? Snapshot = null,
    bool TimedOut = false, bool ConnectionLost = false)
{
    public static HostSmSnapshotResult Fail(string reason) => new(false, reason);
    public static readonly HostSmSnapshotResult Unsupported = new(false, UnsupportedHostAdminChannel.Reason);
    /// <summary>The server said we are not in an SM session (it ended, e.g. the console dropped).</summary>
    public bool SessionEnded => !Success && Reason != null && Reason.StartsWith("Not in an SM session", StringComparison.Ordinal);
}

/// <summary>The outcome of an SM edit. <see cref="Reason"/> says why a failed edit failed; <see cref="Applied"/> is what changed.</summary>
public sealed record HostSmEditResult(bool Success, string? Reason = null, decimal Applied = 0, bool TimedOut = false, bool ConnectionLost = false)
{
    public static HostSmEditResult Fail(string reason) => new(false, reason);
    public static readonly HostSmEditResult Unsupported = new(false, UnsupportedHostAdminChannel.Reason);
}

/// <summary>An SM action log line: who (a role label: Host, A player, Vote, Server) and what kind of action. No names, ids or places.</summary>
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

    /// <summary>The SM session state and kind (<c>admin.status</c>); null when the server did not answer.</summary>
    Task<HostSmSession?> GetSmSessionAsync(CancellationToken ct = default);

    /// <summary>Only in an SM session: pull a full-visibility snapshot (request, every chunk, hash check, decode, a fresh galaxy).
    /// Failure carries a Reason, and <see cref="HostSmSnapshotResult.RetryAfterMs"/> when the server throttled it.</summary>
    Task<HostSmSnapshotResult> GetSmSnapshotAsync(CancellationToken ct = default);

    /// <summary>Only in an Edit session (the clock held): apply one edit. Fetch a fresh snapshot afterwards.</summary>
    Task<HostSmEditResult> SmEditAsync(Pulsar4X.Api.Net.AdminSmEdit edit, CancellationToken ct = default);

    /// <summary>The game's time rules (<c>admin.status</c>); null when the server did not answer.</summary>
    Task<Pulsar4X.Api.TimePolicy?> GetTimePolicyAsync(CancellationToken ct = default);

    /// <summary>Replace the time rules at once (clock mode, persistent rate, chunks, halts). The console is the server's operator, so
    /// it may switch the persistent clock on and off too. Players are told the new rules.</summary>
    Task<HostAdminResult> SetTimePolicyAsync(Pulsar4X.Api.TimePolicy policy, CancellationToken ct = default);

    /// <summary>The browser UI's state and the server's recent output; null when the server did not answer.</summary>
    Task<Pulsar4X.Api.Net.AdminWebStatus?> GetWebStatusAsync(CancellationToken ct = default);

    /// <summary>Start, stop or restart the browser UI; the game and the faction port carry on.</summary>
    Task<HostAdminResult> ControlWebAsync(Pulsar4X.Api.Net.AdminWebControlRequest request, CancellationToken ct = default);

    /// <summary>A one-time browser join code for a faction (needs the browser UI running).</summary>
    Task<Pulsar4X.Api.Net.AdminJoinTicketResult> GetJoinTicketAsync(int factionId, CancellationToken ct = default);

    /// <summary>Found a newcomer's faction in a free system. Its token is then in the tokens file (the console's slot list).</summary>
    Task<Pulsar4X.Api.Net.AdminNewcomerResult> AddNewcomerAsync(string name, CancellationToken ct = default);

    /// <summary>The game's new-empire rules and the requests waiting for the host to place them; null when the server did not answer
    /// (or is too old to say).</summary>
    Task<HostNewEmpires?> GetNewEmpiresAsync(CancellationToken ct = default) => Task.FromResult<HostNewEmpires?>(null);

    /// <summary>Place a waiting new empire in one of the systems it was offered; <paramref name="systemId"/> null lets the game choose.</summary>
    Task<HostAdminResult> PlaceNewEmpireAsync(string requestId, string? systemId, CancellationToken ct = default) => Task.FromResult(HostAdminResult.Unsupported);
}

/// <summary>The game's new-empire rules (host-only among them) and the requests the host is to place.</summary>
public sealed record HostNewEmpires(Pulsar4X.Api.NewEmpirePolicy Policy, IReadOnlyList<Pulsar4X.Api.PendingNewEmpire> Pending);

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
    public Task<HostSmSession?> GetSmSessionAsync(CancellationToken ct = default) => Task.FromResult<HostSmSession?>(null);
    public Task<HostSmSnapshotResult> GetSmSnapshotAsync(CancellationToken ct = default) => Task.FromResult(HostSmSnapshotResult.Unsupported);
    public Task<HostSmEditResult> SmEditAsync(Pulsar4X.Api.Net.AdminSmEdit edit, CancellationToken ct = default) => Task.FromResult(HostSmEditResult.Unsupported);
    public Task<Pulsar4X.Api.TimePolicy?> GetTimePolicyAsync(CancellationToken ct = default) => Task.FromResult<Pulsar4X.Api.TimePolicy?>(null);
    public Task<HostAdminResult> SetTimePolicyAsync(Pulsar4X.Api.TimePolicy policy, CancellationToken ct = default) => Task.FromResult(HostAdminResult.Unsupported);
    public Task<Pulsar4X.Api.Net.AdminWebStatus?> GetWebStatusAsync(CancellationToken ct = default) => Task.FromResult<Pulsar4X.Api.Net.AdminWebStatus?>(null);
    public Task<HostAdminResult> ControlWebAsync(Pulsar4X.Api.Net.AdminWebControlRequest request, CancellationToken ct = default) => Task.FromResult(HostAdminResult.Unsupported);
    public Task<Pulsar4X.Api.Net.AdminJoinTicketResult> GetJoinTicketAsync(int factionId, CancellationToken ct = default) => Task.FromResult(new Pulsar4X.Api.Net.AdminJoinTicketResult(false, Reason));
    public Task<Pulsar4X.Api.Net.AdminNewcomerResult> AddNewcomerAsync(string name, CancellationToken ct = default) => Task.FromResult(new Pulsar4X.Api.Net.AdminNewcomerResult(false, Reason, null));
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
