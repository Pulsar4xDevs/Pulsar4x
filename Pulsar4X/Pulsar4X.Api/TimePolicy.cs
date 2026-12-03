namespace Pulsar4X.Api;

/// <summary>
/// How the shared clock behaves when someone stops it (see docs/design/multiplayer.md, "Time modes").
/// Chosen at setup, saved with the game (the save is authoritative) and changeable only by the host, through
/// <see cref="SetTimePolicyCommand"/>, taking effect at once. Clients are told the policy; it holds nothing hidden.
/// Every default is today's behaviour, so a save from before this existed loads unchanged. New fields are added
/// with defaults and a bump of <see cref="Version"/> when their meaning changes.
/// </summary>
public sealed record TimePolicy
{
    public const int CurrentVersion = 1;
    public const int MaxPauseLimitMinutes = 7 * 24 * 60;

    public int Version { get; init; } = CurrentVersion;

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
        if (Version != CurrentVersion) return $"Unsupported time policy version {Version}.";
        if (MaxPauseRealMinutes is { } m && (m < 1 || m > MaxPauseLimitMinutes))
            return $"Max pause must be between 1 and {MaxPauseLimitMinutes} minutes.";
        return null;
    }
}

/// <summary>Replace the game's <see cref="TimePolicy"/>. Host only; applies immediately. <c>TargetEntityId</c> is ignored.</summary>
public sealed record SetTimePolicyCommand(int TargetEntityId, TimePolicy Policy) : GameCommand(TargetEntityId);
