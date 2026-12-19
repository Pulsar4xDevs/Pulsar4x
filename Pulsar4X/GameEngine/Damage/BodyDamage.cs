using System;
using System.Collections.Generic;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Damage;

/// <summary>Hits on a scene that is not a ship's, for <see cref="DamageService.ResolveBody"/>.</summary>
/// <param name="Health">Health 0..1 of the scene's slots before the hits; a missing slot is whole.</param>
/// <param name="Saved">The engine blob kept from the last resolve, or null. Used only by the engine that wrote it, for the same scene.</param>
/// <param name="TargetId">The entity the scene stands for, or -1 (for logs and the replay).</param>
/// <param name="CaptureReplay">Ask the engine for its full replay and add the hit to <see cref="DamageService.Replays"/>.</param>
/// <param name="Summary">The replay's headline ("Hit by Railgun from ...").</param>
/// <param name="SlotName">Names a slot in the replay's slot table; null shows the slot id.</param>
/// <param name="EngineId">The engine to use; null for the one the settings select.</param>
public sealed record BodyDamageRequest(
    ShipScene Scene,
    IReadOnlyDictionary<string, float> Health,
    ShipDamageState? Saved,
    IReadOnlyList<DamageEvent> Events,
    ulong Seed,
    DateTime GameTime,
    int TargetId,
    string TargetName,
    int TargetFactionId,
    bool CaptureReplay,
    string? Summary = null,
    Func<string, string>? SlotName = null,
    string? EngineId = null)
{
    /// <summary>
    /// Changes the captured replay record before it goes into the store (a colony impact adds its 3D site and the installations'
    /// status, which the engine did not see). Null: stored as the engine gave it.
    /// </summary>
    public Func<DamageReplayRecord, DamageReplayRecord>? DecorateReplay { get; init; }

    /// <summary>Run the engine with its gas and fire simulation off (see <see cref="DamageService.GasOffFor"/>). False: as configured.</summary>
    public bool GasOff { get; init; }
}

/// <summary>What <see cref="DamageService.ResolveBody"/> gave.</summary>
/// <param name="Result">The engine's result (after any fallback to simple).</param>
/// <param name="State">The engine's state to keep for the next resolve, or null.</param>
/// <param name="ReplaySequence">The replay record's sequence, or -1 when none was captured.</param>
/// <param name="WallTime">How long the resolve took, fallback included.</param>
public sealed record BodyDamageOutcome(DamageResult Result, ShipDamageState? State, long ReplaySequence, TimeSpan WallTime);
