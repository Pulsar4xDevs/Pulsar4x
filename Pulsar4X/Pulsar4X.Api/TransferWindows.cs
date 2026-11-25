namespace Pulsar4X.Api;

/// <summary>What a <see cref="TransferWindowEstimate"/> row means.</summary>
public enum TransferWindowStatus
{
    /// <summary>The bodies share a parent (or their ancestors do): a phase-angle window, repeating every synodic period.</summary>
    Window,
    /// <summary>Parent to moon, or moon to parent: a ship can leave on any parking orbit, so the wait is zero. Also used for a low-thrust spiral, which can usually start any day.</summary>
    AnyTime,
    /// <summary>No estimate. <see cref="TransferWindowEstimate.Reason"/> says why (a star, a hyperbolic orbit, co-orbital bodies...).</summary>
    NotApplicable,
}

/// <summary>
/// One target in a transfer-window table: when the next Hohmann-style window from the origin opens,
/// or a low-thrust spiral estimate when <see cref="LowThrust"/> is set.
/// Circular-orbit estimate, good enough to pick a next target, not a flight plan.
/// Times are null when <see cref="Status"/> is <see cref="TransferWindowStatus.NotApplicable"/>.
/// </summary>
/// <param name="TargetId">The target body's entity id.</param>
/// <param name="TargetName">Name for the asking faction. Empty from the engine query; the API fills it.</param>
/// <param name="TimeToWindow">From the table's <see cref="TransferWindowTable.AsOf"/> to <paramref name="WindowAt"/>. Zero for AnyTime.</param>
/// <param name="WindowAt">Game date the window opens.</param>
/// <param name="DeltaV">Rough total Δv in m/s from a low parking orbit at the origin to a low orbit at the target. Null when not estimated.</param>
/// <param name="TransferTime">The coast, half the transfer ellipse; for a low-thrust row, the spiral burn time.</param>
/// <param name="SynodicPeriod">Time between windows. Null for AnyTime and NotApplicable.</param>
/// <param name="Reason">Short note: which pair sets the window when it is not the bodies themselves, or why there is none.</param>
/// <param name="LowThrust">True when this row used an Edelbaum spiral estimate instead of a Hohmann window.</param>
/// <param name="Surveyed">False when the asking faction has not finished a geo survey of the target (the System window greys it out).
/// True for bodies with no geo survey (stars, unsurveyable bodies) and for the faction-neutral engine query.
/// Bodies the faction does not know at all are left out of the API table.</param>
public sealed record TransferWindowEstimate(
    int TargetId,
    string TargetName,
    TransferWindowStatus Status,
    TimeSpan? TimeToWindow,
    DateTime? WindowAt,
    double? DeltaV,
    TimeSpan? TransferTime,
    TimeSpan? SynodicPeriod,
    string Reason,
    bool LowThrust = false,
    bool Surveyed = true);

/// <summary>
/// Transfer windows from one origin body to every other body in its star system.
/// </summary>
/// <param name="SystemId">Star system id.</param>
/// <param name="OriginId">The origin body used. When the request left it out, the faction's start colony body (or its first colony in this system).</param>
/// <param name="ComputedAt">When the cached estimates were computed.</param>
/// <param name="AsOf">The system date the times-to-window count from.</param>
/// <param name="Targets">One row per other body in the system, in no particular order.</param>
/// <param name="Reason">Empty on success; why the table is empty otherwise.</param>
/// <param name="LowThrust">True when the table was computed for a low-thrust ship (Edelbaum). Body-only and high-TWR queries stay false (Hohmann).</param>
public sealed record TransferWindowTable(
    string SystemId,
    int OriginId,
    DateTime ComputedAt,
    DateTime AsOf,
    IReadOnlyList<TransferWindowEstimate> Targets,
    string Reason,
    bool LowThrust = false)
{
    public static TransferWindowTable None(string systemId, int originId, string reason)
        => new(systemId, originId, default, default, Array.Empty<TransferWindowEstimate>(), reason);
}
