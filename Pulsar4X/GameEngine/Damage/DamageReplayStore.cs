using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Damage;

/// <summary>
/// The last few resolved hits worth showing a player (<see cref="DamageService.Replays"/>), for the Hit Replay viewer. A ring
/// buffer: the oldest record goes when a new one would pass <see cref="Capacity"/>. In memory only; never saved.
/// <para><see cref="DamageService"/> records a hit when the target belongs to a player faction, a player faction holds a
/// sensor contact on it, or <see cref="CaptureAll"/> is on. Thread safe: hits can resolve on several systems at once.</para>
/// </summary>
public sealed class DamageReplayStore
{
    public const int DefaultCapacity = 50;

    readonly object _lock = new();
    readonly Queue<DamageReplayRecord> _records = new();
    int _capacity = DefaultCapacity;
    long _sequence;
    long _version;

    /// <summary>Dev and debug: record every hit, seen or not.</summary>
    public bool CaptureAll { get; set; }

    /// <summary>Game seconds within which hits on one ship are also shown as one combined replay, by default.</summary>
    public const double DefaultMergeWindowS = 5;

    double _mergeWindowS = DefaultMergeWindowS;

    /// <summary>
    /// Hits on one ship within this many game seconds of the group's first are also shown as one combined replay
    /// (<see cref="Combined"/>); 0 turns that off. Never negative. A change bumps <see cref="Version"/>. Not saved, like the
    /// records.
    /// </summary>
    public double MergeWindowS
    {
        get { lock (_lock) return _mergeWindowS; }
        set
        {
            lock (_lock)
            {
                double v = double.IsFinite(value) ? Math.Max(0, value) : 0;
                if (v == _mergeWindowS)
                    return;
                _mergeWindowS = v;
                _version++;
            }
        }
    }

    /// <summary>Most records kept, at least 1. Lowering it drops the oldest at once.</summary>
    public int Capacity
    {
        get { lock (_lock) return _capacity; }
        set
        {
            lock (_lock)
            {
                _capacity = Math.Max(1, value);
                Trim();
            }
        }
    }

    public int Count
    {
        get { lock (_lock) return _records.Count; }
    }

    /// <summary>Goes up on every add and clear, so a window can tell when to refresh its copy.</summary>
    public long Version => System.Threading.Interlocked.Read(ref _version);

    /// <summary>Stores <paramref name="record"/> under the next sequence number and returns it as stored.</summary>
    public DamageReplayRecord Add(DamageReplayRecord record)
    {
        lock (_lock)
        {
            var stored = record with { Sequence = ++_sequence };
            _records.Enqueue(stored);
            Trim();
            _version++;
            return stored;
        }
    }

    /// <summary>A copy of the records, oldest first.</summary>
    public IReadOnlyList<DamageReplayRecord> Snapshot()
    {
        lock (_lock)
            return _records.ToList();
    }

    /// <summary>
    /// The combined replays over the records held now (<see cref="DamageReplayMerge.Group"/> with <see cref="MergeWindowS"/>):
    /// views over the stored records, which stay as they are.
    /// </summary>
    public IReadOnlyList<DamageReplayGroup> Combined()
    {
        List<DamageReplayRecord> records;
        double window;
        lock (_lock)
        {
            records = _records.ToList();
            window = _mergeWindowS;
        }
        return DamageReplayMerge.Group(records, window);
    }

    public void Clear()
    {
        lock (_lock)
        {
            _records.Clear();
            _version++;
        }
    }

    void Trim()
    {
        while (_records.Count > _capacity)
            _records.Dequeue();
    }
}

/// <summary>One resolved batch of hits on one ship, as the replay viewer shows it.</summary>
/// <param name="Sequence">Set by the store; increases with every record.</param>
/// <param name="GameTime">The target's system time at the hit.</param>
/// <param name="EngineId">The engine whose result was applied (after any fallback).</param>
/// <param name="Scene">The plan view the engine was given.</param>
/// <param name="Impacts">The hits, ship frame, in batch order.</param>
/// <param name="Replay">What the engine recorded (frames, rays, moments); null when it records none.</param>
/// <param name="Slots">Every component slot the ship had, with its health before and after.</param>
/// <param name="Summary">What hit it, as the ship's log line opens ("Hit by Railgun from MCRN Donnager"); null when unknown.</param>
public sealed record DamageReplayRecord(
    long Sequence,
    DateTime GameTime,
    int TargetId,
    string TargetName,
    int TargetFactionId,
    string EngineId,
    DamageStatus Status,
    string? Message,
    DamageReplayScene Scene,
    IReadOnlyList<DamageReplayImpact> Impacts,
    DamageReplay? Replay,
    IReadOnlyList<DamageReplaySlot> Slots,
    int ComponentsDamaged,
    int ComponentsDestroyed,
    bool ShipDestroyed,
    string? Summary = null)
{
    /// <summary>
    /// Set only on a combined record (<see cref="DamageReplayMerge.Join"/>): the hits it plays, in order, and where each starts.
    /// Null on a stored record.
    /// </summary>
    public IReadOnlyList<DamageReplayPart>? Parts { get; init; }

    /// <summary>
    /// How hard the target's engines were firing when it was hit, as a share of full thrust (<see cref="Pulsar4X.Movement.EngineThrottle"/>):
    /// 0 when they were idle. The replay's 3D views draw the engine plumes by it. View data only.
    /// </summary>
    public double EngineThrottle { get; init; }

    /// <summary>
    /// A planetary impact's cinematic (the rock coming in, the crater, the fronts reaching the colonies), shown in the viewer's Impact
    /// tab; null for every other hit. It only shows the damage the record holds (docs/plans/colony-impact.md §4.1).
    /// </summary>
    public Pulsar4X.Colonies.Impact.ImpactCinematic? Cinematic { get; init; }

    /// <summary>
    /// The top-down plan of <paramref name="scene"/>: outline, blocks and the scene's material keys in order (so a keyframe's
    /// cell material index can be named), each with the contents of the first plan block made of it.
    /// </summary>
    public static DamageReplayScene SnapshotOf(ShipScene scene)
    {
        var slice = scene.Slices[0];
        var zones = slice.Blocks.Select(b => new DamageReplayZone(b.SlotId, b.BoundsM, b.Shape, b.Contents, b.ThicknessM, b.RadiusM)).ToList();
        var materials = scene.Materials
            .Select(m => new DamageReplayMaterial(m.Key, slice.Blocks.FirstOrDefault(b => b.MaterialKey == m.Key)?.Contents))
            .ToList();
        return new DamageReplayScene(scene.SceneHash, slice.WidthM, slice.HeightM, slice.ArmorOutlineM.ToList(), zones, materials);
    }

    /// <summary>
    /// <paramref name="replay"/> with its model's solids knowing their zones (<see cref="ZoneSolid3D.ZoneId"/>) again, so that the
    /// viewer can draw the parts' figures (<see cref="ShipPartFigures"/>). An engine that makes its own copies of the solids drops
    /// that hint; it is taken from the solid of <paramref name="scene"/> in the same slot with the same form and size, the nearest one.
    /// </summary>
    public static DamageReplay? WithZones(DamageReplay? replay, ShipScene scene)
    {
        if (replay?.Model is not { } model || scene.Geometry3D is not { } geometry)
            return replay;
        var known = geometry.Modules.Where(m => m.Solid?.ZoneId != null).ToLookup(m => m.SlotId, m => m.Solid!);
        var modules = model.Modules.Select(module => module.Solids == null || !known.Contains(module.SlotId) ? module : module with
        {
            Solids = module.Solids.Select(part => part.Solid.ZoneId != null ? part : part with
            {
                Solid = part.Solid with { ZoneId = ZoneOf(part.Solid, known[module.SlotId]) },
            }).ToList(),
        }).ToList();
        return replay with { Model = model with { Modules = modules } };
    }

    static string? ZoneOf(ZoneSolid3D solid, IEnumerable<ZoneSolid3D> known)
    {
        static bool Same(double a, double b) => Math.Abs(a - b) <= 0.01 * Math.Max(Math.Abs(a), Math.Abs(b));
        static double Apart(Vec3d a, Vec3d b) => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z);
        return known.Where(k => k.Form == solid.Form && Same(k.LengthM, solid.LengthM) && Same(k.WidthM, solid.WidthM) && Same(k.HeightM, solid.HeightM))
            .MinBy(k => Apart(k.CenterM, solid.CenterM))?.ZoneId;
    }

    /// <summary>A hit as the viewer draws it.</summary>
    public static DamageReplayImpact ImpactOf(DamageEvent hit) => new(hit switch
    {
        KineticHit => "Kinetic",
        BeamHit => "Beam",
        BlastHit or InsideDetonation => "Blast",
        _ => hit.GetType().Name,
    }, hit.Impact.EntryM, hit.Impact.Direction, hit.IncomingEnergyJ, hit.SourceId);
}

/// <summary>The plan slice of a scene. Armour plates are zones with <see cref="BlockContents.Armor"/>.</summary>
/// <param name="Materials">The scene's materials in <see cref="ShipScene.Materials"/> order, so index i names a keyframe's
/// cell material i. Null or empty when unknown; the viewer then uses fallback colours.</param>
public sealed record DamageReplayScene(string SceneHash, double WidthM, double HeightM, IReadOnlyList<Vec2d> ArmorOutlineM, IReadOnlyList<DamageReplayZone> Zones,
    IReadOnlyList<DamageReplayMaterial>? Materials = null);

/// <summary>A scene material as the viewer colours it.</summary>
/// <param name="Contents">What the first plan block made of it holds; null when no plan block uses it.</param>
public sealed record DamageReplayMaterial(string Key, BlockContents? Contents);

/// <summary>One block of the plan slice.</summary>
public sealed record DamageReplayZone(string SlotId, Rect2d BoundsM, BlockShape Shape, BlockContents Contents, double ThicknessM, double RadiusM);

/// <summary>One incoming hit, ship frame.</summary>
/// <param name="Kind">Kinetic, Beam or Blast.</param>
/// <param name="EnergyJ">The energy it brings before any armour.</param>
public sealed record DamageReplayImpact(string Kind, Vec3d EntryM, Vec3d Direction, double EnergyJ, string? SourceId);

/// <summary>A component slot's health around the hit, 0..1. A destroyed slot ends at 0.</summary>
public sealed record DamageReplaySlot(string SlotId, string Name, float HealthBefore, float HealthAfter, bool Destroyed);
