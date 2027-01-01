namespace Pulsar4X.Api;

/// <summary>A snapshot of the simulation clock.</summary>
/// <param name="GameDateTime">Current global simulation time.</param>
/// <param name="IsRunning">Whether the clock is advancing.</param>
/// <param name="IsStopping">Whether the clock is running but has a pending pause/stop request.</param>
/// <param name="TickLength">How much simulation time advances per tick/step.</param>
/// <param name="TickFrequency">Real-time interval between ticks while running (also sets the speed).</param>
public sealed record TimeState(
    DateTime GameDateTime,
    bool IsRunning,
    bool IsStopping,
    TimeSpan TickLength,
    TimeSpan TickFrequency);

public enum TimeControlAction
{
    Pause,
    Start,
    StepOnce,
    SetTickLength,
    SetTickFrequency,
    /// <summary>Mark this faction ready to resume after the clock stopped on an event. When every connected
    /// human faction is ready the server resumes the clock. The host can always just start it.</summary>
    ReadyToResume,
    /// <summary>Scheduled chunks: this faction is done queueing orders for the next chunk.</summary>
    LockIn,
    /// <summary>Scheduled chunks: take the lock-in back before the chunk runs.</summary>
    Unlock,
    /// <summary>Scheduled chunks, host only: run the next chunk now (it uses up the next scheduled slot).</summary>
    RunChunkNow,
}

/// <summary>A human faction named in <see cref="PauseStatus"/>. Just who, never why: what an event was
/// stays with the faction it happened to.</summary>
public sealed record PauseParticipant(int FactionId, string Name);

/// <summary>
/// Shared view of a stopped clock, sent identically to every connected player (rule 1: it carries
/// faction names the viewer already knows from the stance list and a coarse kind, never the event).
/// </summary>
/// <param name="IsPaused">The clock is stopped.</param>
/// <param name="PausedBy">Human factions that stopped it (an event halt on their side, or a manual pause).</param>
/// <param name="ByEvent">True when at least one of them was an event halt, so resuming waits for everyone
/// to be ready (or for the host to start it).</param>
/// <param name="Ready">Connected human factions that have said they are ready to resume.</param>
/// <param name="WaitingOn">Connected human factions not yet ready. Empty when not waiting.</param>
/// <param name="AutoResumeAtUtc">When the server will resume the clock by itself (the policy's max pause), in the
/// server's UTC. Null when there is no limit for this stop. Clients compute the countdown from it (nothing is pushed per second).</param>
/// <param name="VotesFor">Under the Majority trigger, how many human factions had halt on for the kind of event that stopped
/// the clock. Only the count: never which event, and not who.</param>
/// <param name="Slowed">An event halt slowed the clock instead of stopping it (the Slowdown response). <see cref="IsPaused"/> is false.
/// Like a pause it names who, never what.</param>
/// <param name="SlowedUntilUtc">When the slowdown ends by itself (server UTC); clients count down locally. Ready can end it sooner.</param>
/// <param name="Chunk">Set when the policy runs scheduled chunks (simultaneous turns): the next start, who has locked in.</param>
/// <param name="VotesOf">Under the Majority trigger, how many human factions voted in all (connected or not).</param>
/// <param name="ServerNowUtc">The server's UTC when this was built, so a client can correct for its own clock being off.</param>
public sealed record PauseStatus(
    bool IsPaused,
    IReadOnlyList<PauseParticipant> PausedBy,
    bool ByEvent,
    IReadOnlyList<PauseParticipant> Ready,
    IReadOnlyList<PauseParticipant> WaitingOn,
    DateTime? AutoResumeAtUtc = null,
    DateTime? ServerNowUtc = null,
    int? VotesFor = null,
    int? VotesOf = null,
    bool Slowed = false,
    DateTime? SlowedUntilUtc = null,
    ChunkStatus? Chunk = null)
{
    public static readonly PauseStatus Running = new(false, Array.Empty<PauseParticipant>(), false,
        Array.Empty<PauseParticipant>(), Array.Empty<PauseParticipant>());
}

/// <summary>A request to change the simulation clock (server/SM authority). Only the field relevant to
/// <see cref="Action"/> is read.</summary>
public sealed record TimeControlRequest(
    TimeControlAction Action,
    TimeSpan? StepLength = null,
    TimeSpan? TickLength = null,
    TimeSpan? TickFrequency = null);
