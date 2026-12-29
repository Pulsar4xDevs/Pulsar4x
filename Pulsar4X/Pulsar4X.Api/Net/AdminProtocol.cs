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
    public const string Progress = "admin.progress";           // server -> client frame (Id = the request's id): AdminProgress; see AdminChannelClient
    public const string Shutdown = "admin.shutdown";           // (no body) -> AdminSaveResult; on Success the server then exits
    public const string Subscribe = "admin.subscribe";         // (no body) -> AdminResult; then pushed "event" frames (GameEventEnvelope)
    public const string Time = "admin.time";                   // TimeControlRequest -> AdminResult (host authority)
    public const string SetTimePolicy = "admin.setTimePolicy"; // TimePolicy -> AdminResult
    public const string AddNewcomer = "admin.addNewcomer";     // AdminNewcomerRequest -> AdminNewcomerResult; the new token is only in the server's tokens file
    public const string GetSmPolicy = "admin.getSmPolicy";     // (no body) -> SmConsentPolicy (the threshold: Mode, Percent, TimeoutSeconds)
    public const string SetSmPolicy = "admin.setSmPolicy";     // SmConsentPolicy -> AdminResult
    public const string SmRequest = "admin.smRequest";         // AdminSmRequest -> AdminSmRequestResult, sent when the vote is decided (up to TimeoutSeconds)
    public const string SmCancel = "admin.smCancel";           // (no body) -> AdminResult
    public const string SmEnter = "admin.smEnter";             // (no body) -> AdminResult (after approval and the console's local confirm)
    public const string SmLeave = "admin.smLeave";             // (no body) -> AdminResult
    public const string SmLog = "admin.smLog";                 // (no body) -> AdminSmLog
    public const string SmSnapshot = "admin.smSnapshot";       // (no body) -> AdminSmSnapshotInfo (in SM only; builds a fresh full-visibility snapshot)
    public const string SmSnapshotChunk = "admin.smSnapshotChunk"; // AdminSmSnapshotChunkRequest -> AdminSmSnapshotChunk
    public const string SmEdit = "admin.smEdit";               // AdminSmEdit -> AdminSmEditResult (Edit session only, clock held)
    public const string WebStatus = "admin.webStatus";         // (no body) -> AdminWebStatus (the browser UI and the server's recent log)
    public const string WebControl = "admin.webControl";       // AdminWebControlRequest -> AdminResult (start, stop or restart the browser UI)
    public const string JoinTicket = "admin.joinTicket";       // AdminJoinTicketRequest -> AdminJoinTicketResult (needs the browser UI running)
    public const string PlaceNewEmpire = "admin.placeNewEmpire"; // AdminPlaceNewEmpire -> AdminResult (a request waiting in AdminStatus.PendingEmpires)
}

public sealed record AdminHello(string Token, int ProtocolVersion = AdminOp.ProtocolVersion)
{
    // The admin secret never prints, even through a record's default ToString.
    private bool PrintMembers(System.Text.StringBuilder b) { b.Append("Token = ***, ProtocolVersion = ").Append(ProtocolVersion); return true; }
}

/// <summary>
/// <see cref="TimedOut"/> and <see cref="ConnectionLost"/> are never sent by the server: <see cref="AdminChannelClient"/> fills them in
/// (with Success false and a Reason) when no reply came in time, or the connection ended first. Neither means the server is dead,
/// or that the operation did not happen.
/// </summary>
public sealed record AdminResult(bool Success, string? Reason = null, bool TimedOut = false, bool ConnectionLost = false)
{
    public static AdminResult Ok() => new(true);
    public static AdminResult Fail(string reason) => new(false, reason);
}

/// <summary>Server -> client progress frame for a long request (<see cref="AdminOp.Save"/>, <see cref="AdminOp.Shutdown"/>): sent
/// at once when the server starts the work (the ack that it is alive and saving), then about every 5 s until the reply.</summary>
public sealed record AdminProgress(string Op, string Stage, DateTime ServerNowUtc);

/// <summary>Found a new player's faction in a system of its own (<see cref="AdminOp.AddNewcomer"/>).</summary>
public sealed record AdminNewcomerRequest(string Name);

/// <summary>Where it was founded is not said: the console's player may be a rival.</summary>
public sealed record AdminNewcomerResult(bool Success, string? Reason, int? FactionId);

/// <summary>Where the server's browser UI (its web host) stands.</summary>
public enum AdminWebState
{
    Stopped = 0,
    Starting = 1,
    Running = 2,
    /// <summary>The last start failed (the port taken, a bad address): see <see cref="AdminWebStatus.Error"/>. Nothing is listening.</summary>
    Error = 3,
}

/// <summary>What the browser UI is started with: <c>--web-port</c>, <c>--web-bind</c>, <c>--web-newcomers</c>, <c>--web-local-join</c>.</summary>
public sealed record AdminWebSettings(int Port, string Bind, bool Newcomers, bool LocalJoin = false);

/// <summary>An open browser connection, and the faction its connect asked for (null before it asked). A connect the game server
/// refused is still listed until the browser closes it, which the browser UI does at once.</summary>
public sealed record AdminWebSession(int? FactionId, string? PlayerName, DateTime ConnectedUtc);

/// <summary>A line of the server's own output (what it writes to its log), numbered from 1 in the order written. <see cref="IsError"/>: written to stderr.</summary>
public sealed record AdminLogLine(long Seq, DateTime Utc, string Text, bool IsError = false);

/// <param name="Settings">What it runs with, or will start with next.</param>
/// <param name="BoundPort">The port it listens on while running (differs from Settings.Port when that is 0).</param>
/// <param name="Log">The server's most recent output lines, oldest first (not only the browser UI's).</param>
public sealed record AdminWebStatus(
    AdminWebState State,
    AdminWebSettings Settings,
    int? BoundPort,
    string? Error,
    IReadOnlyList<AdminWebSession> Browsers,
    IReadOnlyList<AdminLogLine> Log);

public enum AdminWebAction { Start = 0, Stop = 1, Restart = 2 }

/// <summary>Null <see cref="Settings"/> keeps the current ones. Stop ignores them.</summary>
public sealed record AdminWebControlRequest(AdminWebAction Action, AdminWebSettings? Settings = null);

public sealed record AdminJoinTicketRequest(int FactionId);

/// <summary>A one-time join code for one faction: typed into the browser's token field in place of the token, it works once,
/// until <see cref="ExpiresUtc"/>. The faction's token itself is never shown.</summary>
public sealed record AdminJoinTicketResult(bool Success, string? Reason, string? Ticket = null, DateTime? ExpiresUtc = null,
    bool TimedOut = false, bool ConnectionLost = false)
{
    // A ticket is as good as a token while it lasts: never print it.
    private bool PrintMembers(System.Text.StringBuilder b)
    {
        b.Append("Success = ").Append(Success).Append(", Reason = ").Append(Reason).Append(", Ticket = ").Append(Ticket == null ? "null" : "***")
         .Append(", ExpiresUtc = ").Append(ExpiresUtc).Append(", TimedOut = ").Append(TimedOut).Append(", ConnectionLost = ").Append(ConnectionLost);
        return true;
    }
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
    DateTime ServerNowUtc,
    NewEmpirePolicy? NewEmpires = null,
    IReadOnlyList<PendingNewEmpire>? PendingEmpires = null);

/// <summary>Place a player's waiting new empire (<see cref="NewEmpireSpawn.Host"/>) in one of the systems it was offered; with
/// <paramref name="SystemId"/> null the game chooses, as Fresh.</summary>
public sealed record AdminPlaceNewEmpire(string RequestId, string? SystemId);

/// <param name="WaitForOutcome">True (default): the reply comes when the request is decided, which can be an hour away
/// (the empty-server wait) - no timeout applies on the server, and the connection stays usable meanwhile. False: reply at once with
/// Outcome Pending (or the final outcome if it was decided already); follow the request through the pushed SmConsentVote events
/// (admin.subscribe) or admin.status (SmState, SmVote).</param>
public sealed record AdminSmRequest(SmActionKind Action, bool WaitForOutcome = true);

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
    /// <summary>Only with WaitForOutcome=false: the request is open or waiting for players; the outcome follows as an event.</summary>
    Pending = 5,
    /// <summary>Approved because the empty-server wait ran out with nobody connected. Treat as Approved.</summary>
    ApprovedEmptyServer = 6,
}

/// <summary>The decided outcome of asking for SM. <see cref="Vote"/> is the final vote record (null when Failed).
/// Under SmConsentMode.None, or when no connected player needs asking, it is Approved at once.</summary>
/// <remarks>
/// Read <see cref="Outcome"/>, not <see cref="Success"/>. <c>Success=false</c> always comes with <c>Outcome=Failed</c> and a
/// <c>Reason</c> (the request did not start or could not be completed: a vote already open, SM already granted, malformed,
/// connection lost). <c>Success=true</c> only says the request ran: Outcome is then Approved, ApprovedEmptyServer, Declined,
/// TimedOut or Cancelled when decided, or Pending (WaitForOutcome=false only), and is NOT necessarily an approval.
/// </remarks>
/// <param name="RetryAfterSeconds">Set when refused by the re-request cooldown (after a vote that prompted players ended
/// Refused, TimedOut or Cancelled): how long until the host may ask again.</param>
public sealed record AdminSmRequestResult(bool Success, string? Reason, SmVoteStatus? Vote, SmAccessOutcome Outcome = SmAccessOutcome.Failed,
    bool TimedOut = false, bool ConnectionLost = false, int? RetryAfterSeconds = null);

/// <summary>The clock, and nothing else about the game.</summary>
/// <param name="PausedByVote">Stopped by an event halt that waits for every connected player's Ready (or the host's Resume).</param>
public sealed record AdminClock(bool Running, DateTime GameTimeUtc, TimeSpan Step, bool PausedByVote);

public enum AdminClockAction { Pause = 0, Resume = 1, StepOnce = 2, SetStep = 3 }

/// <summary><see cref="Step"/>: the tick length for SetStep, or an optional one-off step length for StepOnce.</summary>
public sealed record AdminClockRequest(AdminClockAction Action, TimeSpan? Step = null);

/// <summary>Null <see cref="Path"/> saves over the file the server was started from (or its --save-path).</summary>
public sealed record AdminSaveRequest(string? Path = null);

/// <remarks><see cref="TimedOut"/> / <see cref="ConnectionLost"/>: client-side, see <see cref="AdminResult"/>. A timed-out Save or
/// Shutdown may still be running on the server: do not kill the server on that; ask <see cref="AdminOp.Status"/> / retry.</remarks>
public sealed record AdminSaveResult(bool Success, string? Path, string? Reason, bool TimedOut = false, bool ConnectionLost = false);

public sealed record AdminSmLog(IReadOnlyList<SmLogEntry> Entries);

/// <summary>
/// The launch handoff: <c>Pulsar4X.Server.Host --admin-file &lt;path&gt;</c> writes this JSON (owner read/write only on Unix)
/// once the admin listener is up, and deletes it on a clean exit. The parent client polls for the file, reads the port and
/// token, and connects to 127.0.0.1:Port. The token changes every server run and is never printed or logged.
/// </summary>
public sealed record AdminHandoff(int Version, string Address, int Port, string Token, int ProcessId, int GamePort)
{
    private bool PrintMembers(System.Text.StringBuilder b)
    {
        b.Append("Version = ").Append(Version).Append(", Address = ").Append(Address).Append(", Port = ").Append(Port)
         .Append(", Token = ***, ProcessId = ").Append(ProcessId).Append(", GamePort = ").Append(GamePort);
        return true;
    }
}

/// <summary>
/// A full-visibility SM snapshot, built on request. The payload is the GameMaster's initial-state push (exactly what a
/// local SM session receives on subscribe: time, policies, every system with every entity, fleets, research, designs,
/// commanders, stances, log backlog) as a JSON array of <see cref="GameEventEnvelope"/> in <see cref="WireJson"/> form,
/// gzip-compressed and served in <see cref="ChunkCount"/> chunks of at most <see cref="ChunkBytes"/> through
/// <see cref="AdminOp.SmSnapshotChunk"/>. <see cref="AdminChannelClient.GetSmSnapshotAsync"/> does all of it.
/// Only the newest snapshot is kept; a newer one (or leaving SM) makes the old <see cref="SnapshotId"/> fail.
/// </summary>
/// <param name="RetryAfterMs">Set when refused by the throttle (one build at a time; while the clock runs, at most one per
/// <c>SmSnapshotMinInterval</c>, default 2 s): ask again after this long.</param>
public sealed record AdminSmSnapshotInfo(
    bool Success,
    string? Reason = null,
    Guid SnapshotId = default,
    SmActionKind? Session = null,
    DateTime GameTimeUtc = default,
    bool ClockRunning = false,
    string Encoding = AdminSmSnapshotInfo.GzipJsonEnvelopes,
    long RawBytes = 0,
    long CompressedBytes = 0,
    int ChunkBytes = 0,
    int ChunkCount = 0,
    string? Sha256 = null,
    int Systems = 0,
    int Entities = 0,
    int? RetryAfterMs = null,
    bool TimedOut = false,
    bool ConnectionLost = false,
    int Factions = 0)
{
    /// <summary>gzip of a UTF-8 JSON array of GameEventEnvelope (WireJson options).</summary>
    public const string GzipJsonEnvelopes = "gzip+json/GameEventEnvelope[]";
}

public sealed record AdminSmSnapshotChunkRequest(Guid SnapshotId, int Index);

/// <summary>One slice of the compressed payload (<see cref="Data"/> is base64 on the wire).</summary>
public sealed record AdminSmSnapshotChunk(bool Success, string? Reason, Guid SnapshotId, int Index, byte[]? Data,
    bool TimedOut = false, bool ConnectionLost = false);

/// <summary>An SM edit. Fill the fields <see cref="Kind"/> uses:
/// <list type="bullet">
/// <item><see cref="SmEditKind.AdjustFunds"/>: <see cref="FactionId"/>, <see cref="Amount"/> (credits, may be negative).</item>
/// <item><see cref="SmEditKind.AddColonyCargo"/>: <see cref="EntityId"/> (a colony), <see cref="CargoId"/> (the item's UniqueID,
/// as the snapshot's cargo views show it), <see cref="Amount"/> (whole units, may be negative).</item>
/// </list></summary>
public sealed record AdminSmEdit(SmEditKind Kind, int? FactionId = null, int? EntityId = null, string? CargoId = null, decimal Amount = 0);

/// <summary><see cref="Applied"/>: what actually changed (credits, or units moved; less than asked when storage was short).</summary>
public sealed record AdminSmEditResult(bool Success, string? Reason, decimal Applied = 0, bool TimedOut = false, bool ConnectionLost = false);
