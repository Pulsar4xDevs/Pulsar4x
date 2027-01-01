using System;

namespace Pulsar4X.Api;

/// <summary>
/// How a game saves itself as it runs (the daily rotating autosave). Saved with the game, so a reload or a server restart
/// keeps what the player chose. The defaults are on, every game day, three files. Where the files go and how the oldest
/// is chosen are described on <c>Pulsar4X.Engine.GameAutosaver</c>.
/// </summary>
public sealed record AutosaveSettings
{
    public const int DefaultIntervalDays = 1, DefaultCount = 3;
    public const int MinIntervalDays = 1, MaxIntervalDays = 3650;
    public const int MinCount = 1, MaxCount = 20;

    /// <summary>Autosave on or off. On by default, also for a save made before autosave existed.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Save when the game date has moved on this many midnights since the last autosave (1 = every game day).
    /// Out-of-range values are clamped to <see cref="MinIntervalDays"/>..<see cref="MaxIntervalDays"/> when used.</summary>
    public int IntervalDays { get; init; } = DefaultIntervalDays;

    /// <summary>How many autosave files are kept (<c>.autosave1</c> .. <c>.autosaveN</c>). Clamped to
    /// <see cref="MinCount"/>..<see cref="MaxCount"/> when used.</summary>
    public int Count { get; init; } = DefaultCount;

    public int EffectiveIntervalDays => Math.Clamp(IntervalDays, MinIntervalDays, MaxIntervalDays);
    public int EffectiveCount => Math.Clamp(Count, MinCount, MaxCount);

    /// <summary>Null when the values are in range, otherwise what is wrong (for a command line or a settings screen).</summary>
    public string? Validate()
    {
        if (IntervalDays < MinIntervalDays || IntervalDays > MaxIntervalDays)
            return $"The autosave interval must be {MinIntervalDays} to {MaxIntervalDays} days.";
        if (Count < MinCount || Count > MaxCount)
            return $"The number of autosaves must be {MinCount} to {MaxCount}.";
        return null;
    }
}
