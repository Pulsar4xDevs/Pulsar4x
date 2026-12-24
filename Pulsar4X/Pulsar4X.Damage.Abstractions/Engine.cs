using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Pulsar4X.Damage.Abstractions;

/// <summary>What an engine can do. Pulsar reads these and never asks an engine for something it lacks.</summary>
[Flags]
public enum DamageCaps
{
    None = 0,
    /// <summary>Resolves <see cref="KineticHit"/>.</summary>
    Kinetic = 1 << 0,
    /// <summary>Resolves <see cref="BeamHit"/>.</summary>
    Beam = 1 << 1,
    /// <summary>Resolves <see cref="BlastHit"/>.</summary>
    Blast = 1 << 2,
    /// <summary>Reports hull <see cref="Breach"/>es.</summary>
    Breaches = 1 << 3,
    /// <summary>Reports <see cref="DebrisBody"/> thrown off the ship.</summary>
    Debris = 1 << 4,
    /// <summary>Reports the <see cref="ShipImpulse"/> the hits gave the ship.</summary>
    Impulse = 1 << 5,
    /// <summary>Reports an <see cref="EnergyReport"/>.</summary>
    EnergyAudit = 1 << 6,
    /// <summary><see cref="IDamageEngine.CaptureState"/> returns an engine blob worth saving.</summary>
    StateBlob = 1 << 7,
    /// <summary>Starts from the health in the <see cref="ShipDamageState"/> given to PrepareScene.</summary>
    PriorHealth = 1 << 8,
    /// <summary>Resolves off the calling thread through <see cref="IDamageEngine.ResolveAsync"/>; the game clock waits.</summary>
    Deferred = 1 << 9,
    /// <summary>Can fill <see cref="DamageResult.Replay"/>.</summary>
    Replay = 1 << 10,
    /// <summary>Can fill <see cref="DamageResult.Overlays"/>.</summary>
    Overlays = 1 << 11,
    /// <summary>One engine instance may resolve on several threads at once.</summary>
    ThreadSafe = 1 << 12,
    /// <summary>The same scene, state, batch and seed give the same result, whatever the thread count.</summary>
    Deterministic = 1 << 13,
    /// <summary>Uses more than one <see cref="SceneSlice"/>.</summary>
    MultiSlice = 1 << 14,
    /// <summary>Uses <see cref="ShipScene.Geometry3D"/> and non-zero Z.</summary>
    Spatial3D = 1 << 15,
    /// <summary>
    /// The engine's state goes on changing with game time between batches (fires burn, gas vents). It reports this in
    /// <see cref="ShipDamageState.ChangesOverTime"/>, and Pulsar then brings the ship up to date when it is looked at by resolving
    /// an empty <see cref="DamageBatch"/> at the current game time (no regular tick).
    /// </summary>
    ElapsedTime = 1 << 16,
    /// <summary>Contract 1.9.0. Resolves <see cref="SceneKind.GroundUnit"/> scenes: people and vehicles at their real size.</summary>
    GroundTargets = 1 << 17,
    /// <summary>
    /// Contract 1.12.0 (the flag was reserved in 1.9.0). Resolves <see cref="InsideDetonation"/>, a charge set off inside a ship, and
    /// takes a ship's or an interior's scene that stands in a world's air (<see cref="ShipScene.Environment"/>).
    /// </summary>
    Interiors = 1 << 18,
    /// <summary>Contract 1.10.0. Keeps the armour of a ground unit to the stretch it is on (<see cref="ArmorPlate3D.FromXM"/>).</summary>
    ArmorStretches = 1 << 19,
    /// <summary>Contract 1.11.0. Builds a ground unit's hull from its own faces (<see cref="HullBody3D.Faces"/>).</summary>
    HullFaces = 1 << 20,
}

/// <summary>How long a resolve takes, roughly, so Pulsar can choose where to use an engine.</summary>
public enum DamageCost
{
    /// <summary>Microseconds: fine inside a game tick for every fight.</summary>
    Instant,
    /// <summary>Milliseconds.</summary>
    Fast,
    /// <summary>Tens to hundreds of milliseconds.</summary>
    Slow,
    /// <summary>Seconds or more; wants <see cref="DamageCaps.Deferred"/>.</summary>
    VerySlow,
}

/// <param name="Id">Stable id used in settings and saves, e.g. "simple".</param>
/// <param name="Version">Engine version; a saved blob from another version is not used.</param>
public sealed record DamageEngineInfo(string Id, string Version, string DisplayName, DamageCaps Caps, DamageCost Cost)
{
    public bool Has(DamageCaps caps) => (Caps & caps) == caps;
}

/// <summary>What an engine instance is created with.</summary>
/// <param name="Options">Engine options from the game settings (keys are engine specific; unknown keys are ignored).</param>
/// <param name="ThreadCount">Threads the engine may use. 1 means only the calling thread; 0 means Auto, so the engine picks its own default.</param>
/// <param name="Log">Optional log line sink.</param>
/// <param name="WatchdogTimeout">How long Pulsar waits on one resolve before it cancels it; null for no limit.</param>
public sealed record DamageEngineContext(
    IReadOnlyDictionary<string, string> Options,
    int ThreadCount = 1,
    Action<string>? Log = null,
    TimeSpan? WatchdogTimeout = null)
{
    public static DamageEngineContext Default { get; } = new(new Dictionary<string, string>());
}

/// <summary>Registered with Pulsar under <see cref="DamageEngineInfo.Id"/>; makes engine instances.</summary>
public interface IDamageEngineFactory
{
    DamageEngineInfo Info { get; }
    IDamageEngine Create(DamageEngineContext context);
}

/// <summary>
/// Optional. An engine that Pulsar loaded as a plugin by its parameterless constructor (rather than through an
/// <see cref="IDamageEngineFactory"/>) implements this to receive its <see cref="DamageEngineContext"/> (options, thread count, log).
/// Pulsar calls <see cref="Configure"/> once, right after construction and before any other call.
/// </summary>
public interface IDamageEngineConfigurable
{
    void Configure(DamageEngineContext context);
}

/// <summary>A damage engine. Pulsar talks to it only through these calls.</summary>
public interface IDamageEngine
{
    DamageEngineInfo Info { get; }

    /// <summary>
    /// Builds the engine's working copy of a ship. <paramref name="prior"/> carries the ship's current health (and the
    /// engine's own blob when it wrote one for this scene); null means everything at full health.
    /// </summary>
    IDamageScene PrepareScene(ShipScene scene, ShipDamageState? prior);

    /// <summary>Resolves a batch of hits against a prepared scene, updating the scene.</summary>
    DamageResult Resolve(IDamageScene scene, DamageBatch batch, DamageBudget budget);

    /// <summary>
    /// The <see cref="DamageCaps.Deferred"/> path. The default runs <see cref="Resolve"/> on the calling thread.
    /// </summary>
    Task<DamageResult> ResolveAsync(IDamageScene scene, DamageBatch batch, DamageBudget budget, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Resolve(scene, batch, budget));
    }

    /// <summary>The scene's state for the save, or null when the engine keeps nothing beyond the health Pulsar holds.</summary>
    ShipDamageState? CaptureState(IDamageScene scene);
}

/// <summary>
/// Contract 1.9.0. Optional, beside <see cref="IDamageEngine"/>: many separate shots at one scene in one call, for Pulsar's ground
/// combat tables. An engine without it is sampled by one PrepareScene and Resolve per shot.
/// </summary>
public interface IDamageSampler
{
    /// <summary>
    /// Fires each shot at <paramref name="scene"/> as it was built: no shot meets another's damage. One <see cref="SampleShot"/> per
    /// shot, in order; shot i depends only on the scene, the shot, <paramref name="seed"/> and i, on any thread count.
    /// </summary>
    SampleResult Sample(ShipScene scene, IReadOnlyList<DamageEvent> shots, ulong seed, CancellationToken cancel);
}

/// <summary>An engine's working copy of one ship.</summary>
public interface IDamageScene : IDisposable
{
    /// <summary>The <see cref="ShipScene.SceneHash"/> it was prepared from.</summary>
    string SceneHash { get; }
}

/// <summary>A per-cell picture an engine can show over a slice (heat, stress, integrity...).</summary>
public interface IDamageOverlay
{
    /// <summary>What the values are, e.g. "temperature-K".</summary>
    string Name { get; }
    string SliceId { get; }
    /// <summary>The area the grid covers, ship frame, metres.</summary>
    Rect2d BoundsM { get; }
    int Columns { get; }
    int Rows { get; }
    float Sample(int column, int row);
}
