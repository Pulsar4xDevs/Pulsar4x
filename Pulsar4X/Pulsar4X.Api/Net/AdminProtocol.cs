namespace Pulsar4X.Api.Net;

/// <summary>
/// The host's private control channel (in-client hosting): a second TCP listener on 127.0.0.1 only, separate from the
/// faction port, authenticated with a per-run admin token that is not a faction token. Same framing as the game port
/// (<see cref="WireFraming"/>, <see cref="WireFrame"/>). The first frame must be <see cref="Hello"/>; anything else, or a
/// wrong token, closes the connection. See docs: /workspace/pulsar4x-team/notes/mp-hosting-contract-20261205.md.
/// </summary>
public static class AdminOp
{
    public const int ProtocolVersion = 1;

    // client -> server (each answered by a "response" frame with the same Id, except where noted)
    public const string Hello = "admin.hello";                 // AdminHello -> AdminResult
    public const string Status = "admin.status";               // (no body) -> AdminStatus
    public const string GetClock = "admin.getClock";           // (no body) -> AdminClock
    public const string Clock = "admin.clock";                 // AdminClockRequest -> AdminResult (host authority)
    public const string Save = "admin.save";                   // AdminSaveRequest -> AdminSaveResult
    public const string Shutdown = "admin.shutdown";           // (no body) -> AdminSaveResult; on Success the server then exits
    public const string Subscribe = "admin.subscribe";         // (no body) -> AdminResult; then pushed "event" frames (GameEventEnvelope)
    public const string Time = "admin.time";                   // TimeControlRequest -> AdminResult (host authority)
    public const string SetTimePolicy = "admin.setTimePolicy"; // TimePolicy -> AdminResult
    public const string GetSmPolicy = "admin.getSmPolicy";     // (no body) -> SmConsentPolicy (the threshold: Mode, Percent, TimeoutSeconds)
    public const string SetSmPolicy = "admin.setSmPolicy";     // SmConsentPolicy -> AdminResult
    public const string SmRequest = "admin.smRequest";         // AdminSmRequest -> AdminSmRequestResult, sent when the vote is decided (up to TimeoutSeconds)
    public const string SmCancel = "admin.smCancel";           // (no body) -> AdminResult
    public const string SmEnter = "admin.smEnter";             // (no body) -> AdminResult (after approval and the console's local confirm)
    public const string SmLeave = "admin.smLeave";             // (no body) -> AdminResult
    public const string SmLog = "admin.smLog";                 // (no body) -> AdminSmLog
}

public sealed record AdminHello(string Token, int ProtocolVersion = AdminOp.ProtocolVersion);

public sealed record AdminResult(bool Success, string? Reason = null)
{
    public static AdminResult Ok() => new(true);
    public static AdminResult Fail(string reason) => new(false, reason);
}

/// <summary>Where the host's SM access stands.</summary>
public enum SmAccessState
{
    Off = 0,
    /// <summary>A consent vote is open.</summary>
    Voting = 1,
    /// <summary>Consent given (or not needed); waiting for the console's local confirm (<see cref="AdminOp.SmEnter"/>).</summary>
    Approved = 2,
    /// <summary>The console is in SM.</summary>
    Entered = 3,
}

/// <summary>A player slot as the console shows it. Names only what the lobby already tells anyone.</summary>
public sealed record AdminSlot(int FactionId, string Name, bool Claimed, bool IsHostFaction);

/// <summary>Spoiler-free server status for the host console: no systems, bodies, fleets or faction intel.</summary>
public sealed record AdminStatus(
    string GameName,
    DateTime GameDate,
    bool IsRunning,
    TimePolicy TimePolicy,
    SmConsentPolicy SmConsentPolicy,
    IReadOnlyList<AdminSlot> Slots,
    int ConnectedHumans,
    PauseStatus? Pause,
    SmAccessState SmState,
    SmActionKind? SmAction,
    SmVoteStatus? SmVote,
    DateTime ServerNowUtc);

public sealed record AdminSmRequest(SmActionKind Action);

public enum SmAccessOutcome
{
    Approved = 0,
    /// <summary>Someone declined, or left before voting, so the threshold could not be reached.</summary>
    Declined = 1,
    /// <summary>The timeout ran out (whoever had not voted counted as no).</summary>
    TimedOut = 2,
    /// <summary>Withdrawn by the host (admin.smCancel) or the console dropped.</summary>
    Cancelled = 3,
    /// <summary>Not started: see Reason (a vote already open, SM already granted, malformed request).</summary>
    Failed = 4,
}

/// <summary>The decided outcome of asking for SM. <see cref="Vote"/> is the final vote record (null when Failed).
/// Under SmConsentMode.None, or when no connected player needs asking, it is Approved at once.</summary>
public sealed record AdminSmRequestResult(bool Success, string? Reason, SmVoteStatus? Vote, SmAccessOutcome Outcome = SmAccessOutcome.Failed);

/// <summary>The clock, and nothing else about the game.</summary>
/// <param name="PausedByVote">Stopped by an event halt that waits for every connected player's Ready (or the host's Resume).</param>
public sealed record AdminClock(bool Running, DateTime GameTimeUtc, TimeSpan Step, bool PausedByVote);

public enum AdminClockAction { Pause = 0, Resume = 1, StepOnce = 2, SetStep = 3 }

/// <summary><see cref="Step"/>: the tick length for SetStep, or an optional one-off step length for StepOnce.</summary>
public sealed record AdminClockRequest(AdminClockAction Action, TimeSpan? Step = null);

/// <summary>Null <see cref="Path"/> saves over the file the server was started from (or its --save-path).</summary>
public sealed record AdminSaveRequest(string? Path = null);

public sealed record AdminSaveResult(bool Success, string? Path, string? Reason);

public sealed record AdminSmLog(IReadOnlyList<SmLogEntry> Entries);

/// <summary>
/// The launch handoff: <c>Pulsar4X.Server.Host --admin-file &lt;path&gt;</c> writes this JSON (owner read/write only on Unix)
/// once the admin listener is up, and deletes it on a clean exit. The parent client polls for the file, reads the port and
/// token, and connects to 127.0.0.1:Port. The token changes every server run and is never printed or logged.
/// </summary>
public sealed record AdminHandoff(int Version, string Address, int Port, string Token, int ProcessId, int GamePort);
