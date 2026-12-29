using System;
using System.Collections.Generic;

namespace Pulsar4X.Client.Hosting;

/// <summary>What the console last learned over the admin channel. All null/empty until it connects. Clock only, SM
/// threshold, the SM log (role + action kind), the time rules and the browser UI's state: nothing about the game itself.</summary>
public sealed record HostAdminSnapshot(
    HostClockStatus? Clock,
    SmConsentThreshold? SmThreshold,
    IReadOnlyList<SmLogEntry> SmLog,
    DateTime? ClockAtUtc)
{
    /// <summary>The server's SM session state at the last poll (null until it answered).</summary>
    public HostSmSession? SmSession { get; init; }

    /// <summary>When <see cref="SmSession"/> was read.</summary>
    public DateTime? SmSessionAtUtc { get; init; }

    /// <summary>The game's time rules at the last poll (null until it answered). Rules hold nothing hidden: every player is told them.</summary>
    public Pulsar4X.Api.TimePolicy? TimePolicy { get; init; }

    /// <summary>The browser UI and the server's recent output at the last poll (null until it answered).</summary>
    public Pulsar4X.Api.Net.AdminWebStatus? Web { get; init; }

    /// <summary>The new-empire rules and the requests waiting for the host, at the last poll (null until it answered).</summary>
    public HostNewEmpires? NewEmpires { get; init; }

    public static readonly HostAdminSnapshot Empty = new(null, null, Array.Empty<SmLogEntry>(), null);

    /// <summary>Whether the clock reading is too old to show as live (the poll runs about once a second).</summary>
    public bool ClockIsStale(DateTime nowUtc) => ClockAtUtc is not { } at || nowUtc - at > TimeSpan.FromSeconds(6);
}

/// <summary>The clock steps the console offers for "set step" (the engine caps a step at ten years).</summary>
public static class HostClockSteps
{
    public static readonly (string Label, TimeSpan Step)[] Options =
    {
        ("1 minute", TimeSpan.FromMinutes(1)),
        ("5 minutes", TimeSpan.FromMinutes(5)),
        ("1 hour", TimeSpan.FromHours(1)),
        ("6 hours", TimeSpan.FromHours(6)),
        ("1 day", TimeSpan.FromDays(1)),
        ("5 days", TimeSpan.FromDays(5)),
    };

    /// <summary>The index of the option closest to <paramref name="step"/> (for the combo's selection).</summary>
    public static int Nearest(TimeSpan step)
    {
        int best = 0;
        for (int i = 1; i < Options.Length; i++)
            if (Math.Abs((Options[i].Step - step).TotalSeconds) < Math.Abs((Options[best].Step - step).TotalSeconds)) best = i;
        return best;
    }

    public static string Describe(TimeSpan step)
        => step.TotalDays >= 1 && step.TotalDays == Math.Floor(step.TotalDays) ? $"{step.TotalDays:0} day(s)"
         : step.TotalHours >= 1 && step.TotalHours == Math.Floor(step.TotalHours) ? $"{step.TotalHours:0} hour(s)"
         : step.TotalMinutes >= 1 ? $"{step.TotalMinutes:0.#} minute(s)"
         : $"{step.TotalSeconds:0.#} second(s)";
}
