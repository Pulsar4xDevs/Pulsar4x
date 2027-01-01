namespace Pulsar4X.Api;

/// <summary>
/// How the shared clock behaves when someone stops it (see docs/design/multiplayer.md, "Time modes").
/// Chosen at setup, saved with the game (the save is authoritative) and changeable only by the host, through
/// <see cref="SetTimePolicyCommand"/>, taking effect at once. Clients are told the policy; it holds nothing hidden.
/// Every default is today's behaviour, so a save from before this existed loads unchanged. New fields are added
/// with defaults and a bump of <see cref="Version"/> when their meaning changes.
/// </summary>
/// <summary>
/// Whose halt settings can stop the shared clock. Each human faction's per-event-type halt setting
/// (<c>SetEventHaltCommand</c>) is its vote; nothing new is stored. A faction with no connected player still votes.
/// </summary>
public enum HaltTrigger
{
    /// <summary>Any human faction's halt stops the clock (today's behaviour, the default). A faction's own events
    /// are the only ones it can halt on, so this is also "owner pauses for its own events".</summary>
    Any = 0,
    /// <summary>A halt stops the clock only if more than half of all human factions have halt on for that event type.
    /// No faction can override the count, not even the one the event happened to.</summary>
    Majority = 1,
    /// <summary>Only the host faction's halts stop the clock. Others' events are logged, nothing more.</summary>
    Host = 2,
}

/// <summary>What an allowed halt does to the clock.</summary>
public enum HaltResponse
{
    /// <summary>Stop the clock (today's behaviour, the default).</summary>
    Pause = 0,
    /// <summary>Keep it running at <see cref="TimePolicy.SlowdownFactor"/> of normal speed for
    /// <see cref="TimePolicy.SlowdownRealSeconds"/>, or until every connected human is ready. A manual pause by
    /// anyone is still a real pause: this governs event halts only.</summary>
    Slowdown = 1,
}

/// <summary>What an event halt does during a chunk. Between chunks the clock is held anyway.</summary>
public enum ChunkEventBehaviour
{
    /// <summary>The chunk keeps running; the event is only logged. Right for unattended runs.</summary>
    Ignore = 0,
    /// <summary>The clock stops until every connected human is Ready or the max pause runs out (the policy must set one).</summary>
    PauseUntilReadyOrTimeout = 1,
    /// <summary>The clock slows (the policy's slowdown factor and window) instead of stopping.</summary>
    Slow = 2,
}

/// <summary>What to do with chunks whose time passed while the host was down.</summary>
public enum ChunkCatchUp
{
    /// <summary>Run each missed chunk back to back, at most <see cref="ChunkSchedule.MaxCatchUpChunks"/>.</summary>
    RunAll = 0,
    /// <summary>Run one chunk, drop the rest.</summary>
    RunOne = 1,
    /// <summary>Run none that were missed; wait for the next scheduled time. (A chunk that is merely a minute or two late still runs.)</summary>
    Skip = 2,
}

/// <summary>
/// Simultaneous turns: the clock is held, players queue orders and lock in, and a chunk of game time runs at the
/// scheduled real time whether or not anyone is online or locked in, using whatever is queued.
/// </summary>
public sealed record ChunkSchedule
{
    /// <summary>Game time one chunk runs.</summary>
    public TimeSpan GameTime { get; init; } = TimeSpan.FromDays(30);

    /// <summary>Daily start time, "HH:mm", in <see cref="TimeZoneId"/>. (Cron-style schedules are not supported yet.)</summary>
    public string DailyAt { get; init; } = "00:00";

    /// <summary>The host's time zone (a system id). A host sets it from its own machine.</summary>
    public string TimeZoneId { get; init; } = "UTC";

    public ChunkEventBehaviour OnEvent { get; init; } = ChunkEventBehaviour.Ignore;
    public ChunkCatchUp CatchUp { get; init; } = ChunkCatchUp.RunAll;
    public int MaxCatchUpChunks { get; init; } = 5;

    /// <summary>When every connected human has locked in, run the chunk at once instead of waiting (off by default).
    /// It uses up the next scheduled slot.</summary>
    public bool StartEarlyWhenAllLocked { get; init; }

    public static readonly TimeSpan MinGameTime = TimeSpan.FromHours(1), MaxGameTime = TimeSpan.FromDays(3650);

    public string? Validate()
    {
        if (GameTime < MinGameTime || GameTime > MaxGameTime) return "Chunk game time must be between 1 hour and 3650 days.";
        if (!TimeOnly.TryParseExact(DailyAt ?? "", "HH:mm", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _)) return "Chunk start time must be HH:mm.";
        try { TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId ?? ""); }
        catch (Exception) { return "Unknown time zone."; }
        if (!Enum.IsDefined(OnEvent)) return "Unknown chunk event behaviour.";
        if (!Enum.IsDefined(CatchUp)) return "Unknown chunk catch-up.";
        if (MaxCatchUpChunks < 1 || MaxCatchUpChunks > 100) return "Max catch-up chunks must be 1 to 100.";
        return null;
    }

    /// <summary>The first scheduled start strictly after <paramref name="afterUtc"/> (UTC). Clients use it to count down.</summary>
    public DateTime NextAfter(DateTime afterUtc)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        var at = TimeOnly.ParseExact(DailyAt, "HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(afterUtc, DateTimeKind.Utc), zone);
        for (int d = 0; d < 4; d++)
        {
            var candidate = local.Date.AddDays(d) + at.ToTimeSpan();
            if (zone.IsInvalidTime(candidate)) candidate = candidate.AddHours(1);   // a spring-forward gap
            candidate = DateTime.SpecifyKind(candidate, DateTimeKind.Unspecified);
            // A fall-back hour happens twice: take the first (daylight) occurrence, the earlier instant.
            var utc = zone.IsAmbiguousTime(candidate)
                ? DateTime.SpecifyKind(candidate - zone.GetAmbiguousTimeOffsets(candidate).Max(), DateTimeKind.Utc)
                : TimeZoneInfo.ConvertTimeToUtc(candidate, zone);
            if (utc > afterUtc) return DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        }
        return DateTime.SpecifyKind(afterUtc.AddDays(1), DateTimeKind.Utc);
    }
}

/// <summary>Where scheduled chunks stand. Lock-in names only who has locked in, never what they queued.</summary>
public sealed record ChunkStatus(
    bool Running,
    DateTime? NextChunkUtc,
    TimeSpan GameTime,
    IReadOnlyList<PauseParticipant> Locked,
    IReadOnlyList<PauseParticipant> NotLocked,
    bool StartsEarlyWhenAllLocked,
    int CatchUpPending);

public sealed record TimePolicy
{
    public const int CurrentVersion = 1;
    public const int MaxPauseLimitMinutes = 7 * 24 * 60;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>Which factions' event halts stop the clock. Takes effect at once, for halts from then on.</summary>
    public HaltTrigger Trigger { get; init; } = HaltTrigger.Any;

    /// <summary>What an allowed event halt does: stop the clock or slow it.</summary>
    public HaltResponse Response { get; init; } = HaltResponse.Pause;

    /// <summary>Slowed speed as a fraction of normal (0.05 = a twentieth). Fixed by the policy: it does not scale with who is ready.</summary>
    public double SlowdownFactor { get; init; } = 0.05;

    /// <summary>Real seconds a slowdown lasts, unless everyone is ready sooner. Another halt during one extends it, but never
    /// past <see cref="MaxPauseRealMinutes"/> from its start (with no max pause set, a second halt does not extend it).</summary>
    public int SlowdownRealSeconds { get; init; } = 120;

    public const double MinSlowdownFactor = 0.01, MaxSlowdownFactor = 0.9;
    public const int MinSlowdownSeconds = 5, MaxSlowdownSeconds = 24 * 60 * 60;

    /// <summary>Null = the clock runs freely (the default). Set = simultaneous turns: the clock is held between chunks.</summary>
    public ChunkSchedule? Chunks { get; init; }

    /// <summary>
    /// Set = the persistent clock: game seconds that pass each real second, day and night, whoever is connected. No player starts,
    /// stops, steps or changes it, the host's own faction included; that and this setting belong to the server's operator (the admin
    /// channel). Event halts are only logged. Game time does not pass while the server is down. Null (the default) = off.
    /// </summary>
    public double? RealtimeRate { get; init; }

    public const double MinRealtimeRate = 1, MaxRealtimeRate = 7 * 24 * 60 * 60;

    /// <summary>Whether non-host players may pause the shared clock.</summary>
    public bool GuestsMayPause { get; init; } = true;

    /// <summary>
    /// Real-time minutes after which the server resumes a clock stopped by an event halt or a guest pause.
    /// Null is unlimited. A host's own manual pause never counts. Ready can still resume sooner.
    /// </summary>
    public int? MaxPauseRealMinutes { get; init; }

    /// <summary>Null when valid; otherwise why not (player-facing).</summary>
    public string? Validate()
    {
        if (!System.Enum.IsDefined(Response)) return "Unknown halt response.";
        if (double.IsNaN(SlowdownFactor) || SlowdownFactor < MinSlowdownFactor || SlowdownFactor > MaxSlowdownFactor)
            return $"Slowdown factor must be between {MinSlowdownFactor} and {MaxSlowdownFactor}.";
        if (SlowdownRealSeconds < MinSlowdownSeconds || SlowdownRealSeconds > MaxSlowdownSeconds)
            return $"Slowdown must last between {MinSlowdownSeconds} and {MaxSlowdownSeconds} seconds.";
        if (Chunks != null)
        {
            if (Chunks.Validate() is { } chunkWhy) return chunkWhy;
            if (Chunks.OnEvent == ChunkEventBehaviour.PauseUntilReadyOrTimeout && MaxPauseRealMinutes == null)
                return "Pausing on events during a chunk needs a max pause time, so an absent player cannot hold it forever.";
        }
        if (RealtimeRate is { } rate)
        {
            if (!(rate >= MinRealtimeRate && rate <= MaxRealtimeRate))
                return $"The persistent clock runs {MinRealtimeRate} to {MaxRealtimeRate} game seconds each real second.";
            if (Chunks != null) return "The persistent clock and scheduled chunks cannot be combined.";
        }
        if (!System.Enum.IsDefined(Trigger)) return "Unknown halt trigger.";
        if (Version != CurrentVersion) return $"Unsupported time policy version {Version}.";
        if (MaxPauseRealMinutes is { } m && (m < 1 || m > MaxPauseLimitMinutes))
            return $"Max pause must be between 1 and {MaxPauseLimitMinutes} minutes.";
        return null;
    }
}

/// <summary>Replace the game's <see cref="TimePolicy"/>. Host only; applies immediately. <c>TargetEntityId</c> is ignored.</summary>
public sealed record SetTimePolicyCommand(int TargetEntityId, TimePolicy Policy) : GameCommand(TargetEntityId);
