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
        if (!System.Enum.IsDefined(Trigger)) return "Unknown halt trigger.";
        if (Version != CurrentVersion) return $"Unsupported time policy version {Version}.";
        if (MaxPauseRealMinutes is { } m && (m < 1 || m > MaxPauseLimitMinutes))
            return $"Max pause must be between 1 and {MaxPauseLimitMinutes} minutes.";
        return null;
    }
}

/// <summary>Replace the game's <see cref="TimePolicy"/>. Host only; applies immediately. <c>TargetEntityId</c> is ignored.</summary>
public sealed record SetTimePolicyCommand(int TargetEntityId, TimePolicy Policy) : GameCommand(TargetEntityId);
