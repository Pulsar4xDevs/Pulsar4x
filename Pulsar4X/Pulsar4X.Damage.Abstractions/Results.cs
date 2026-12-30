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
    /// <summary>
    /// Contract 1.6.0. What tanks and holds lost of what they hold: one entry per contents block (slot and material) that lost
    /// mass, vented, spilled out of its component or burned. Null: the engine does not say (Pulsar then takes contents only with
    /// a destroyed component, as before). Init-only.
    /// </summary>
    public IReadOnlyList<ContentsLoss>? ContentsLost { get; init; }

    /// <summary>
    /// Contract 1.8.0. Structure a component lost in the resolve without being destroyed by it: metal that burned (a magnesium
    /// magazine or an aluminium frame on fire burns away over game time). One entry per slot and material. Null: the engine does
    /// not say. Pulsar takes it off the ship's dry mass. Init-only.
    /// </summary>
    public IReadOnlyList<StructureLoss>? StructureLost { get; init; }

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

/// <summary>Contract 1.9.0. What <see cref="IDamageSampler.Sample"/> found.</summary>
/// <param name="Shots">One per shot fired, in order; empty unless <paramref name="Status"/> is <see cref="DamageStatus.Completed"/>.</param>
/// <param name="Message">Why, when it did not complete.</param>
public sealed record SampleResult(DamageStatus Status, IReadOnlyList<SampleShot> Shots, string? Message = null);

/// <summary>Contract 1.9.0. What one shot did to the undamaged scene: the slots whose health it changed (none: no effect) and its holes.</summary>
public sealed record SampleShot(IReadOnlyList<ComponentDamage> Components, IReadOnlyList<Breach> Breaches);

/// <summary>
/// Contract 1.6.0. Mass a contents block (a <see cref="SceneBlock"/> of stored goods: fuel, oxidiser, cargo) lost in the resolve:
/// what left its component (vented, spilled) or reacted (burned). <see cref="LostKg"/> is in the scene's terms, out of the block's
/// <see cref="SceneBlock.MassKg"/>; an engine whose own model holds a different amount reports the same share of the block's mass.
/// Pulsar takes it off the ship's stores. A bipropellant's fuel and oxidiser are separate blocks: Pulsar loses the share of the
/// stored mix that the worse-hit part makes unusable.
/// </summary>
/// <param name="SlotId">The block's slot.</param>
/// <param name="MaterialKey">The block's <see cref="SceneBlock.MaterialKey"/> (one slot never has two contents blocks of one key).</param>
/// <param name="LostKg">Mass lost, kg, at most the block's mass.</param>
public sealed record ContentsLoss(string SlotId, string MaterialKey, double LostKg);

/// <summary>
/// Contract 1.8.0. Mass of a component's structure (not its stored goods) that is gone: burned in a metal fire.
/// </summary>
/// <param name="SlotId">The component's slot (it may already be destroyed: a wreck still burns).</param>
/// <param name="MaterialKey">The structure's <see cref="SceneBlock.MaterialKey"/> that burned (its heaviest burnable block's).</param>
/// <param name="LostKg">Mass lost, kg.</param>
public sealed record StructureLoss(string SlotId, string MaterialKey, double LostKg);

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
