using System;
using System.Collections.Generic;

namespace Pulsar4X.Damage.Abstractions;

public enum DamageStatus
{
    /// <summary>Every event was resolved.</summary>
    Completed,
    /// <summary>The budget ran out; the result covers the events resolved so far.</summary>
    Partial,
    /// <summary>The resolve was cancelled; nothing should be applied.</summary>
    Cancelled,
    /// <summary>The engine failed; Pulsar falls back to another engine.</summary>
    Failed,
}

/// <summary>What a resolve did to a ship.</summary>
/// <param name="Components">One entry per slot whose health changed (an engine may also list unchanged slots).</param>
/// <param name="Impulse">Null unless the engine has <see cref="DamageCaps.Impulse"/>.</param>
/// <param name="Energy">Null unless the engine has <see cref="DamageCaps.EnergyAudit"/>.</param>
public sealed record DamageResult(
    DamageStatus Status,
    string EngineId,
    IReadOnlyList<ComponentDamage> Components,
    IReadOnlyList<Breach> Breaches,
    IReadOnlyList<DebrisBody> Debris,
    ShipImpulse? Impulse = null,
    EnergyReport? Energy = null,
    DamageReplay? Replay = null,
    IReadOnlyList<IDamageOverlay>? Overlays = null,
    string? Message = null)
{
    /// <summary>A result with nothing in it.</summary>
    public static DamageResult Empty(string engineId, DamageStatus status = DamageStatus.Completed, string? message = null)
        => new(status, engineId, Array.Empty<ComponentDamage>(), Array.Empty<Breach>(), Array.Empty<DebrisBody>(), Message: message);
}

/// <summary>
/// One slot's health change, 0..1. When several <see cref="SceneBlock"/>s share a slot, its health is their
/// mass-weighted mean: Σ(mass × health) / Σ mass.
/// </summary>
/// <param name="Destroyed">True when the slot is gone (NewHealth is then 0).</param>
public sealed record ComponentDamage(string SlotId, float PriorHealth, float NewHealth, bool Destroyed);

/// <summary>A hole through the hull.</summary>
public sealed record Breach(string? SliceId, Vec3d PositionM, double AreaM2, string? SlotId = null);

/// <summary>A piece thrown off the ship, ship frame.</summary>
public sealed record DebrisBody(Vec3d PositionM, Vec3d VelocityMs, double MassKg, string? MaterialKey = null);

/// <summary>The push the hits gave the ship, ship frame.</summary>
/// <param name="LinearNs">Momentum change, N·s.</param>
/// <param name="AngularNms">Angular momentum change about the ship's centre, N·m·s.</param>
public sealed record ShipImpulse(Vec3d LinearNs, Vec3d AngularNms);

/// <summary>Where the incoming energy went, joules. The parts add up to <see cref="DeliveredJ"/>.</summary>
public sealed record EnergyReport(double DeliveredJ, double ReflectedJ, double AbsorbedByArmorJ, double AbsorbedByComponentsJ, double EscapedJ);

/// <summary>
/// What the save keeps of a ship's damage. <see cref="HealthBySlot"/> is always usable. <see cref="EngineBlob"/> is
/// only used by the engine that wrote it, at the same <see cref="EngineVersion"/>, for the same <see cref="SceneHash"/>
/// and <see cref="BlobSchema"/>; otherwise an engine starts from the health alone.
/// </summary>
/// <param name="LastWriterEngineId">The engine that last changed the health (may differ from the blob's engine).</param>
public sealed record ShipDamageState(
    string EngineId,
    string EngineVersion,
    string SceneHash,
    string LastWriterEngineId,
    IReadOnlyDictionary<string, float> HealthBySlot,
    byte[]? EngineBlob,
    int BlobSchema)
{
    /// <summary>
    /// The game time <see cref="HealthBySlot"/> was read at, when Pulsar hands the state to <see cref="IDamageEngine.PrepareScene"/>:
    /// an engine whose state follows game time brings itself up to this time before it compares health. Null: not given. Init-only.
    /// </summary>
    public DateTime? AsOf { get; init; }

    /// <summary>
    /// Set by an engine with <see cref="DamageCaps.ElapsedTime"/> in <see cref="IDamageEngine.CaptureState"/>: its state will go
    /// on changing with game time (a fire still burning, a hull still venting). Pulsar keeps it with the blob. Init-only.
    /// </summary>
    public bool ChangesOverTime { get; init; }

    /// <summary>True when <paramref name="info"/> can use <see cref="EngineBlob"/> on a scene with <paramref name="sceneHash"/>.</summary>
    public bool BlobMatches(DamageEngineInfo info, string sceneHash, int blobSchema)
        => EngineBlob != null && EngineId == info.Id && EngineVersion == info.Version && SceneHash == sceneHash && BlobSchema == blobSchema;
}
