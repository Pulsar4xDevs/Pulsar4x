using System;
using System.Collections.Generic;

namespace Pulsar4X.Damage.Abstractions;

/// <summary>The hits one ship takes in one resolve, in the order they arrive.</summary>
/// <param name="ShipId">Pulsar's id for the ship (for logs and replays; engines do not look it up).</param>
/// <param name="Seed">The only randomness an engine may use. Same seed, same result for a <see cref="DamageCaps.Deterministic"/> engine.</param>
/// <param name="GameTime">Game time of the batch.</param>
public sealed record DamageBatch(string ShipId, ulong Seed, IReadOnlyList<DamageEvent> Events, DateTime GameTime);

/// <summary>One hit. All geometry is in the ship frame.</summary>
/// <param name="SourceId">Who or what made the hit, for logs; may be null.</param>
public abstract record DamageEvent(ImpactGeometry Impact, string? SourceId = null)
{
    /// <summary>The energy the hit brings to the ship before any armour, joules.</summary>
    public abstract double IncomingEnergyJ { get; }

    /// <summary>The <see cref="DamageCaps"/> flag an engine needs to resolve this event.</summary>
    public abstract DamageCaps RequiredCap { get; }
}

/// <summary>A projectile or fragment.</summary>
/// <param name="RelativeVelocityMs">Projectile velocity relative to the ship, ship frame, m/s.</param>
/// <param name="ProjectileMaterialKey">A <see cref="MaterialProfile.Key"/> in the scene, or null for engine default.</param>
/// <param name="ProjectileRadiusM">0 lets the engine derive it from the mass.</param>
/// <remarks>
/// <see cref="InternalBurst"/> is init-only (not a constructor parameter), so an engine built against the six-argument
/// constructor keeps working.
/// </remarks>
public sealed record KineticHit(
    ImpactGeometry Impact,
    double MassKg,
    Vec3d RelativeVelocityMs,
    string? ProjectileMaterialKey = null,
    double ProjectileRadiusM = 0,
    string? SourceId = null) : DamageEvent(Impact, SourceId)
{
    /// <summary>
    /// Optional filler the projectile carries (an armour-piercing high-explosive penetrator): it goes off
    /// <see cref="InternalBurstSpec.FuzeDelayS"/> after the projectile meets the hull, wherever the projectile then is.
    /// Null: a plain projectile. The engine that resolves this hit resolves its burst too; Pulsar sends no separate
    /// <see cref="BlastHit"/> for it.
    /// </summary>
    public InternalBurstSpec? InternalBurst { get; init; }

    /// <summary>
    /// Drag coefficient of the projectile flying nose first through a planet's air (Pulsar's atmospheric entry of a round on its way
    /// to the ground). 0: not given; the air then treats it as a rock. Engines resolving the hit itself do not use it.
    /// </summary>
    public double DragCoefficient { get; init; }

    /// <summary>
    /// Contract 1.9.0. The projectile is a chunky fragment (a shell splinter), not a shaped round: an engine that tells the two apart
    /// gives it a fragment's shape. Init-only.
    /// </summary>
    public bool IsFragment { get; init; }

    /// <summary>½mv². The burst is not included; see <see cref="InternalBurstSpec.EnergyJ"/>.</summary>
    public override double IncomingEnergyJ => 0.5 * MassKg * RelativeVelocityMs.Dot(RelativeVelocityMs);

    /// <summary>
    /// <see cref="DamageCaps.Kinetic"/>, plus <see cref="DamageCaps.Blast"/> when it carries an <see cref="InternalBurst"/>:
    /// an engine without blasts would resolve the penetrator and drop the burst.
    /// </summary>
    public override DamageCaps RequiredCap => InternalBurst == null ? DamageCaps.Kinetic : DamageCaps.Kinetic | DamageCaps.Blast;
}

/// <summary>A charge carried inside a <see cref="KineticHit"/> projectile that goes off after a delay.</summary>
/// <param name="YieldJ">Energy the filler releases, J.</param>
/// <param name="FuzeDelayS">Time from the projectile meeting the hull to the burst, s.</param>
/// <param name="FragmentCount">Fragments the projectile's case breaks into, thrown out evenly in all directions round the burst.</param>
/// <param name="FragmentMassKg">Mass of each fragment, kg.</param>
/// <param name="FragmentSpeedMs">Speed the fragments leave the burst at, relative to the projectile, m/s.</param>
public sealed record InternalBurstSpec(double YieldJ, double FuzeDelayS, int FragmentCount = 0, double FragmentMassKg = 0, double FragmentSpeedMs = 0)
{
    /// <summary>The yield plus the fragments' kinetic energy relative to the projectile, J.</summary>
    public double EnergyJ => YieldJ + 0.5 * FragmentCount * FragmentMassKg * FragmentSpeedMs * FragmentSpeedMs;
}

/// <summary>A beam pulse.</summary>
/// <param name="EnergyJ">Energy arriving at the ship.</param>
/// <param name="DurationS">How long the pulse lasts.</param>
/// <param name="WavelengthNm">Wavelength, nanometres.</param>
/// <param name="BeamRadiusM">Spot radius at the ship.</param>
public sealed record BeamHit(
    ImpactGeometry Impact,
    double EnergyJ,
    double DurationS,
    double WavelengthNm,
    double BeamRadiusM,
    string? SourceId = null) : DamageEvent(Impact, SourceId)
{
    public override double IncomingEnergyJ => EnergyJ;

    public override DamageCaps RequiredCap => DamageCaps.Beam;
}

/// <summary>An explosion near or on the ship.</summary>
/// <param name="YieldJ">Total energy released.</param>
/// <param name="StandoffM">Distance from the burst to the entry point; 0 is a contact burst.</param>
/// <remarks><see cref="IsContact"/> and <see cref="PadRadiusM"/> are init-only, so an engine built against the four-argument constructor keeps working.</remarks>
public sealed record BlastHit(
    ImpactGeometry Impact,
    double YieldJ,
    double StandoffM,
    string? SourceId = null) : DamageEvent(Impact, SourceId)
{
    /// <summary>
    /// The charge lies flat on the hull when it goes off (a squash head, HESH): part of the energy goes into the plate as a
    /// shock that throws spall off its inner face, the rest into gas. <see cref="StandoffM"/> is 0. False: a gas burst.
    /// </summary>
    public bool IsContact { get; init; }

    /// <summary>Radius of the patch of hull a contact charge is spread over, m. 0: the engine picks one from the yield.</summary>
    public double PadRadiusM { get; init; }

    /// <summary>The whole yield; how much of it reaches the hull is the engine's business.</summary>
    public override double IncomingEnergyJ => YieldJ;

    public override DamageCaps RequiredCap => DamageCaps.Blast;
}

/// <summary>
/// Contract 1.12.0. A charge that goes off inside the ship or building, at the point it was set down: a breaching charge against a
/// door, a bulkhead or the hull, a scuttling charge. Nothing flies in, so <see cref="ImpactGeometry.EntryM"/> is where it lies and
/// <see cref="ImpactGeometry.Direction"/> only says which way a shaped charge points.
/// </summary>
/// <param name="YieldJ">Energy the charge releases.</param>
public sealed record InsideDetonation(ImpactGeometry Impact, double YieldJ, string? SourceId = null) : DamageEvent(Impact, SourceId)
{
    /// <summary>A shaped charge: how deep its jet goes, metres of rolled homogeneous armour. 0: a plain charge, blast alone.</summary>
    public double JetDepthM { get; init; }

    /// <summary>Diameter of a shaped charge's cone, m. 0: the engine picks one from the yield. Used only with <see cref="JetDepthM"/>.</summary>
    public double JetDiameterM { get; init; }

    public override double IncomingEnergyJ => YieldJ;

    public override DamageCaps RequiredCap => DamageCaps.Interiors;
}

/// <summary>Limits on one resolve.</summary>
/// <param name="MaxWallTime">Wall time an engine may spend; null for no limit. An engine that stops early returns <see cref="DamageStatus.Partial"/>.</param>
/// <param name="Replay">What replay to record; null for none.</param>
/// <param name="WantOverlays">Fill <see cref="DamageResult.Overlays"/> when the engine can.</param>
public sealed record DamageBudget(TimeSpan? MaxWallTime = null, ReplayBudget? Replay = null, bool WantOverlays = false)
{
    public static DamageBudget Unlimited { get; } = new();
}

/// <summary>How much replay a resolve may record.</summary>
public enum ReplayDetail
{
    None,
    /// <summary><see cref="ReplayMoment"/>s only.</summary>
    Moments,
    /// <summary>Moments, tracks and sparse keyframes.</summary>
    Keyframes,
    /// <summary>Everything, every frame.</summary>
    Full,
}

/// <param name="MaxFrames">Most frames to keep; 0 for engine default.</param>
/// <param name="MaxBytes">Rough size cap of the replay; 0 for engine default.</param>
public sealed record ReplayBudget(ReplayDetail Detail, int MaxFrames = 0, long MaxBytes = 0);

/// <summary>A notable instant: a part destroyed, a breach opened.</summary>
public sealed record ReplayMoment(double TimeS, string Label, string? SlotId = null);

/// <summary>A full picture of one slice at one time. Cells are row-major, <see cref="Columns"/> × <see cref="Rows"/>.</summary>
/// <param name="CellMaterial">Index into <see cref="ShipScene.Materials"/> per cell; 255 for empty.</param>
/// <param name="CellIntegrity">0..1 per cell.</param>
/// <remarks>
/// The optional per-cell layers below are init-only (not constructor parameters), so an engine built against the
/// seven-argument constructor keeps working. Each is row-major like <see cref="CellMaterial"/>; null or short means "not sent".
/// They carry what an engine's own picture of the cell holds that the scene's materials cannot: the phase, how much gas
/// is there, and the colour of the engine's own material (a gas species, molten metal, debris of another material).
/// </remarks>
public sealed record ReplayKeyframe(double TimeS, string SliceId, Rect2d BoundsM, int Columns, int Rows, byte[] CellMaterial, float[] CellIntegrity)
{
    /// <summary>Optional <see cref="ReplayCellPhase"/> per cell. Not sent: solid where <see cref="CellMaterial"/> is filled, else vacuum.</summary>
    public byte[]? CellPhase { get; init; }

    /// <summary>Optional 0..1 amount of gas per cell (normalised pressure, or density where there is no pressure), for gas cells.</summary>
    public float[]? CellGas { get; init; }

    /// <summary>
    /// Optional colour per cell as 0xRRGGBB: the engine's own colour for the cell's material, including gas species, liquids and
    /// debris that are not one of the scene's materials. 0 means "no colour": the viewer colours the cell from <see cref="CellMaterial"/>.
    /// </summary>
    public uint[]? CellColour { get; init; }
}

/// <summary>What fills a <see cref="ReplayKeyframe"/> cell, for <see cref="ReplayKeyframe.CellPhase"/>.</summary>
public enum ReplayCellPhase : byte
{
    Vacuum = 0,
    Solid = 1,
    Liquid = 2,
    Gas = 3,
}

/// <summary>Changes since the last frame or keyframe.</summary>
public sealed record ReplayFrame(double TimeS, IReadOnlyDictionary<string, float> HealthBySlot, IReadOnlyList<ReplayRay>? Rays = null);

/// <summary>A straight path drawn in a frame (a beam, a fragment's step).</summary>
public sealed record ReplayRay(Vec3d OriginM, Vec3d EndM, double EnergyJ)
{
    /// <summary>
    /// Contract 1.5.0. What made the ray, in the engine's own word; null when not said. DamageSim3D sends "shell", "ricochet",
    /// "spall", "fragment", "jet", "hesh-spall", "he-fragment", "detonation" and "debris".
    /// </summary>
    public string? Kind { get; init; }

    /// <summary>Contract 1.5.0. Replay time the ray leaves <see cref="OriginM"/>, s; null: the frame's time.</summary>
    public double? StartS { get; init; }

    /// <summary>Contract 1.5.0. Replay time the ray reaches <see cref="EndM"/>, s; null: drawn whole from its start.</summary>
    public double? EndS { get; init; }
}

/// <summary>A body's path through the whole replay (a projectile, a piece of debris).</summary>
public sealed record ReplayTrack(string TrackId, string Kind, IReadOnlyList<double> TimesS, IReadOnlyList<Vec3d> PositionsM);

/// <summary>What an engine recorded of a resolve.</summary>
/// <remarks>
/// The init-only properties (contract 1.5.0) are optional, engine-neutral records of a 3D engine: its own model as simulated,
/// a breakdown per shot and the status of every module after the batch. Null when the engine does not send them; an engine
/// should fill them only for <see cref="ReplayDetail.Keyframes"/> and <see cref="ReplayDetail.Full"/>. Kinds, zones and
/// verdicts are strings in the engine's own words, so another engine needs no contract change.
/// </remarks>
public sealed record DamageReplay(
    IReadOnlyList<ReplayMoment> Moments,
    IReadOnlyList<ReplayKeyframe> Keyframes,
    IReadOnlyList<ReplayFrame> Frames,
    IReadOnlyList<ReplayTrack> Tracks)
{
    /// <summary>The engine's own 3D geometry as it simulated the ship (it may differ from Pulsar's layout).</summary>
    public ReplayModel3D? Model { get; init; }

    /// <summary>One record per shot, in the order fired.</summary>
    public IReadOnlyList<ReplayShot>? Shots { get; init; }

    /// <summary>Every module's status after the batch, in the engine's module order.</summary>
    public IReadOnlyList<ReplayModuleStatus>? Modules { get; init; }
}

/// <summary>
/// An engine's 3D ship, in the replay's frame (metres; X is the ship's length, Z up). <see cref="Plates"/> are triangles over
/// <see cref="Vertices"/>; plates that share an edge share its vertex indices.
/// </summary>
public sealed record ReplayModel3D(IReadOnlyList<Vec3d> Vertices, IReadOnlyList<ReplayPlate3D> Plates, IReadOnlyList<ReplayModule3D> Modules,
    double LengthM, double BeamM, double HeightM);

/// <summary>One plate triangle: hull armour or a bulkhead.</summary>
/// <param name="A">Index into <see cref="ReplayModel3D.Vertices"/>; likewise <paramref name="B"/> and <paramref name="C"/>.</param>
/// <param name="Normal">Unit outward normal (along the ship for a bulkhead).</param>
/// <param name="Zone">The engine's facing name (Bow, Broadside, Dorsal, Ventral, Stern).</param>
/// <param name="Layer">0 for the outermost layer, 1, 2... behind it.</param>
/// <param name="RhaMm">Thickness as rolled homogeneous armour equivalent, mm.</param>
/// <param name="SlotId">The Pulsar armour slot it stands for, when the engine knows; else null.</param>
/// <param name="Hits">Hits the plate has taken, all batches included.</param>
public sealed record ReplayPlate3D(int A, int B, int C, Vec3d Normal, string Name, string Zone, bool Bulkhead, int Layer,
    string MaterialKey, double ThicknessMm, double RhaMm, string? SlotId, int Hits);

/// <summary>A module's box (axis aligned) in the engine's model.</summary>
/// <param name="SlotId">The Pulsar component slot.</param>
/// <param name="Category">The engine's category (Reactor, Engine, FuelTank, Magazine, Bridge, Sensor, Weapon, Cargo, Structure...).</param>
public sealed record ReplayModule3D(string SlotId, string Name, string Category, Vec3d Min, Vec3d Max, double MaxHp)
{
    /// <summary>
    /// Contract 1.7.0. The module's own solids when the engine placed it as Pulsar laid it out (its zones' forms, contents blocks
    /// with their spans), in the replay's frame; null when the engine packed it (only the box is known). Init-only.
    /// </summary>
    public IReadOnlyList<ReplaySolid3D>? Solids { get; init; }
}

/// <summary>Contract 1.7.0. One solid of a placed module: a zone's solid, or the part of it a contents block fills.</summary>
/// <param name="SpanFrom">Where along the solid's axis this part starts, 0 (aft end) to 1 (fore end).</param>
/// <param name="SpanTo">Where it ends; 1 unless the solid is split between contents blocks.</param>
/// <param name="MaterialKey">The material it is made of or holds, or null.</param>
/// <param name="IsContents">True for stored goods (fuel, oxidiser, cargo), false for structure.</param>
public sealed record ReplaySolid3D(ZoneSolid3D Solid, double SpanFrom, double SpanTo, string? MaterialKey, bool IsContents);

/// <summary>What one shot did.</summary>
/// <param name="StartS">Replay time the shot starts, s.</param>
/// <param name="Verdict">The engine's word: Penetration, Ricochet, NonPenetration, Miss...</param>
/// <param name="FirstImpact">The first outer hull impact; null on a miss.</param>
/// <param name="VolumetricSamples">Sample rays (of the engine's set) that touched the struck plate region.</param>
/// <param name="Seam">The shot struck a seam between plates.</param>
/// <param name="Events">The shot's events in time order (replay time).</param>
/// <param name="SolveMicroseconds">Wall time the engine spent, µs; not deterministic.</param>
public sealed record ReplayShot(int Index, double StartS, double DurationS, string Projectile, string Warhead, string Verdict,
    ReplayImpact? FirstImpact, int SpallFragments, int BurstFragments, int VolumetricSamples, bool Seam,
    IReadOnlyList<ReplayShotEvent> Events, double SolveMicroseconds);

/// <summary>A shot's first impact on the hull.</summary>
public sealed record ReplayImpact(string Plate, string Zone, double AngleDeg, double NominalMm, double EffectiveMm,
    double PenetrationMm, double VelocityBeforeMs, double VelocityAfterMs);

/// <summary>A typed event of a shot (an impact, a fuse, a fire...). Plate fields are null or 0 when they do not apply.</summary>
/// <param name="TimeS">Replay time, s.</param>
/// <param name="Kind">The engine's word: Perforation, Ricochet, NonPenetration, AmmoDetonation, FuelFire...</param>
/// <param name="SlotId">The module slot it happened in, if any.</param>
public sealed record ReplayShotEvent(double TimeS, string Kind, Vec3d PositionM, string? Plate, double AngleDeg, double NominalMm,
    double EffectiveMm, double PenetrationMm, bool Penetrated, double VelocityBeforeMs, double VelocityAfterMs, string? Note, string? SlotId);

/// <summary>A module after the batch: its hit points before and after, and what is going on in it.</summary>
public sealed record ReplayModuleStatus(string SlotId, double HpBefore, double HpAfter, double MaxHp, bool OnFire, bool Leaking, bool Detonated);
