using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;
using MaterialProfile = Pulsar4X.Damage.Abstractions.MaterialProfile;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Fires one round at one design from every side, exposure and speed band and counts the results (<see cref="DuelTable"/>).
/// <para>The selected engine is used when it has <see cref="DamageCaps.GroundTargets"/>, through <see cref="IDamageSampler"/> when it
/// has that too. Any other engine, or one that fails on the scene, gives way to the Simple engine on the flat scene, and the table is
/// marked coarse.</para>
/// <para>A table depends only on what its key hashes: the aim points are the same for every table, and every random number comes from the
/// key. So it is the same byte for byte whatever the thread count, the game or the order tables are asked for.</para>
/// </summary>
public sealed class DuelTableSampler
{
    /// <summary>Raise when a change to the sampling, the scenes or the classification changes tables without changing their data.</summary>
    public const string Version = "5";

    static readonly (GroundAspect Aspect, GroundExposure Exposure)[] Views =
    {
        (GroundAspect.Front, GroundExposure.Open), (GroundAspect.Front, GroundExposure.HullDown), (GroundAspect.Side, GroundExposure.Open),
        (GroundAspect.Rear, GroundExposure.Open), (GroundAspect.Roof, GroundExposure.Open),
    };

    readonly ModDataStore _data;
    readonly GroundCombatRulesBlueprint _rules;
    readonly DamageEngineRegistry _registry;
    readonly string _engineId;
    readonly DamageEngineContext _context;
    /// <summary>What the engine gets: one thread, since cells are what is done at the same time.</summary>
    readonly DamageEngineContext _engineContext;
    readonly DamageEngineInfo _info;

    /// <summary>The most cells that are made at once, of all tables together: all processors but two, which are left to the game and its window, or but one of four or fewer.</summary>
    public static readonly int MostThreads = Math.Max(1, Environment.ProcessorCount - (Environment.ProcessorCount > 4 ? 2 : 1));

    /// <summary>
    /// The workers for the cells of every table. Nothing that runs on them may wait for another table. They belong to the thread pool, and
    /// whoever asked for a table waits outside.
    /// </summary>
    static readonly TaskScheduler Workers = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, MostThreads).ConcurrentScheduler;

    /// <summary>How many cells of one table are made at once.</summary>
    internal int Threads { get; }

    /// <param name="engineId">The selected engine; one that is not registered is Simple.</param>
    /// <param name="context">
    /// Its options, and how many cells of a table to make at once, at most <see cref="MostThreads"/>. The options are part of the key, the
    /// thread count is not.
    /// </param>
    public DuelTableSampler(ModDataStore data, DamageEngineRegistry registry, string engineId, DamageEngineContext context)
    {
        _data = data;
        _registry = registry;
        _engineId = engineId;
        _context = context;
        Threads = Math.Clamp(context.ThreadCount, 1, MostThreads);
        _engineContext = context with { ThreadCount = 1, Options = new Dictionary<string, string>(context.Options) { [DamageService.ThreadsOptionKey] = "1" } };
        _rules = data.GroundCombatRules.TryGetValue(CoreIds.GroundCombatRules, out var rules) ? rules
            : throw new InvalidOperationException($"the mod data has no '{CoreIds.GroundCombatRules}', so there is no ground combat");
        if (rules.ShotsPerCell <= 0 || rules.SpeedBands.Count == 0 || rules.SpeedBands[^1].FromShare != 0)
            throw new InvalidOperationException($"'{CoreIds.GroundCombatRules}' needs a number of shots, and speed bands of which the last starts at 0");
        _info = registry.TryGet(engineId, out var factory) ? factory.Info : SimpleDamageEngine.StaticInfo;
    }

    /// <summary>
    /// Hash of all a table depends on: the round and its material, the target's scene (shape, parts, layers and their materials), the
    /// rules, the selected engine with its version and options, and <see cref="Version"/>.
    /// </summary>
    public string KeyOf(GroundRoundBlueprint round, GroundTarget target) => GroundSceneBuilder.Hash(new
    {
        Sampler = Version,
        Round = round.Beam != null ? new { round.UniqueID, round.Beam }
            // Without the shares when they do nothing, so that rounds from before there were any keep their tables.
            : round is { ArmourShare: 1, WoundShare: 1 } ? new { round.UniqueID, round.CalibreMm, round.MassKg, round.MuzzleSpeedMs, Material = MaterialOf(round) }
            : (object)new { round.UniqueID, round.CalibreMm, round.MassKg, round.MuzzleSpeedMs, Material = MaterialOf(round), round.ArmourShare, round.WoundShare },
        Defender = target.Scene.SceneHash,
        Roles = target.Roles.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key}={r.Value}"),
        Rules = TableRules(),
        Engine = $"{_info.Id} {_info.Version}",
        Options = _context.Options.Where(o => o.Key != DamageService.ThreadsOptionKey).OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => $"{o.Key}={o.Value}"),
    });

    /// <summary>All the rules but the clash's, the battle's, those of fights inside, assaults, occupations, boarding, planetfall, air groups and custom hulls, and what an army costs, which change no table. A rule added later is in the key without a change here.</summary>
    JObject TableRules()
    {
        var rules = JObject.FromObject(_rules);
        rules.Remove(nameof(GroundCombatRulesBlueprint.Clash));
        rules.Remove(nameof(GroundCombatRulesBlueprint.Battle));
        rules.Remove(nameof(GroundCombatRulesBlueprint.Raising));
        rules.Remove(nameof(GroundCombatRulesBlueprint.Interior));
        rules.Remove(nameof(GroundCombatRulesBlueprint.Assault));
        rules.Remove(nameof(GroundCombatRulesBlueprint.Occupation));
        rules.Remove(nameof(GroundCombatRulesBlueprint.Boarding));
        rules.Remove(nameof(GroundCombatRulesBlueprint.Planetfall));
        rules.Remove(nameof(GroundCombatRulesBlueprint.Air));
        rules.Remove(nameof(GroundCombatRulesBlueprint.CustomHull));
        return rules;
    }

    /// <summary>A target with what is the same for every round fired at it, so that it is worked out once.</summary>
    internal sealed class PreparedTarget(GroundTarget target)
    {
        public GroundTarget Target => target;
        /// <summary>Its keys by round (<see cref="RoundDamage.KeyOf"/>).</summary>
        public ConcurrentDictionary<string, string> Keys { get; } = new();
        /// <summary>The aim lines of each view.</summary>
        public ConcurrentDictionary<(GroundAspect, GroundExposure, SceneKind), Lazy<List<GroundAimLine>>> Lines { get; } = new();
    }

    /// <summary>More designs than this are seldom shot at in turn; a player who puts one together leaves many behind.</summary>
    const int MostTargets = 64;

    readonly Dictionary<string, (object?[] MadeOf, PreparedTarget Target)> _targets = new();

    /// <summary>
    /// The target that <see cref="GroundSceneBuilder"/> makes of a design, built once for the same parts. A part, or a body plan, that has been
    /// replaced in the data makes a new one. One changed in place does not: like <see cref="ClashRunner"/>, a sampler is for data that stay as they are.
    /// </summary>
    /// <exception cref="ArgumentException">The design cannot be built; the message says why.</exception>
    internal PreparedTarget TargetOf(GroundDesignBlueprint design)
    {
        var parts = design.GearIn(_data).ToList();
        string id = string.Join('\n', design.Components.Prepend(design.Species).Prepend(design.UniqueID));
        var madeOf = parts.Append<object?>(GroundSceneBuilder.BodyPlanOf(design.Species, _data)).Append(design.CustomHull).ToArray();
        lock (_targets)
        {
            if (_targets.TryGetValue(id, out var known) && known.MadeOf.SequenceEqual(madeOf, ReferenceEqualityComparer.Instance))
                return known.Target;
            var target = new PreparedTarget(GroundSceneBuilder.Build(design, _data));
            if (_targets.Count >= MostTargets)
                _targets.Clear();
            _targets[id] = (madeOf, target);
            return target;
        }
    }

    /// <summary><see cref="KeyOf(GroundRoundBlueprint, GroundTarget)"/>, hashed once for each round.</summary>
    internal string KeyOf(GroundRoundBlueprint round, PreparedTarget target) => target.Keys.GetOrAdd(RoundDamage.KeyOf(round), _ => KeyOf(round, target.Target));

    /// <summary>A table by itself, kept nowhere.</summary>
    public DuelTable Build(GroundRoundBlueprint round, GroundTarget target, CancellationToken cancel = default)
        => Build(round, new PreparedTarget(target), KeyOf(round, target), null, cancel);

    /// <param name="key">The table's (<see cref="KeyOf(GroundRoundBlueprint, PreparedTarget)"/>).</param>
    /// <param name="front">What <see cref="BuildFront"/> has made of it, or null.</param>
    internal DuelTable Build(GroundRoundBlueprint round, PreparedTarget target, string key, DuelFront? front, CancellationToken cancel)
    {
        // Coarse ones are made again, with the reason why they are.
        var (info, coarse, note, rows) = Sample(round, target, key, Views.Length, front is { Coarse: false } ? front.Rows : Array.Empty<DuelRow>(), cancel);
        return new DuelTable(key, round.UniqueID, target.Target.DesignId, info.Id, info.Version, coarse, note, rows);
    }

    /// <summary>Only the cells from ahead in the open, which are the same as in the whole table.</summary>
    internal DuelFront BuildFront(GroundRoundBlueprint round, PreparedTarget target, string key, CancellationToken cancel)
    {
        var (_, coarse, _, rows) = Sample(round, target, key, 1, Array.Empty<DuelRow>(), cancel);
        return new DuelFront(coarse, rows);
    }

    /// <param name="views">How many of <see cref="Views"/>, from the first.</param>
    /// <param name="made">Rows that the selected engine has made already: the first ones.</param>
    (DamageEngineInfo Info, bool Coarse, string? Note, IReadOnlyList<DuelRow> Rows) Sample(GroundRoundBlueprint round, PreparedTarget prepared, string key, int views,
        IReadOnlyList<DuelRow> made, CancellationToken cancel)
    {
        var target = prepared.Target;
        if (Takes(target, out string? note))
        {
            var engine = _registry.Create(_engineId, _engineContext);
            // The registry gives Simple for an engine that cannot start.
            var rows = engine.Info.Id == _info.Id ? Rows(engine, target.Scene, round, prepared, key, views, made, out note, cancel) : null;
            if (rows != null)
                return (_info, false, null, rows);
            note = $"{_info.DisplayName} could not make this table: {note ?? "it did not start"}";
        }

        var simple = SimpleFor(target, round);
        var coarse = Rows(simple, target.SimpleScene, round, prepared, key, views, Array.Empty<DuelRow>(), out string? failure, cancel)
            ?? throw new InvalidOperationException($"no table of {round.UniqueID} against {target.DesignId}: {failure}");
        return (simple.Info, true, note, coarse);
    }

    /// <summary>Whether the selected engine takes the target's 3D scene, and if not why, unless it is the Simple engine, which never does.</summary>
    bool Takes(GroundTarget target, out string? note)
    {
        note = !_info.Has(DamageCaps.GroundTargets) ? _info.Id == SimpleDamageEngine.EngineId ? null : $"{_info.DisplayName} does not take ground targets"
            : !_info.Has(DamageCaps.ArmorStretches) && target.Scene.Geometry3D!.Plates.Any(p => p.FromXM != null) ? $"{_info.DisplayName} does not take armour on one area of the body"
            : !_info.Has(DamageCaps.HullFaces) && target.Scene.Hull!.Faces != null ? $"{_info.DisplayName} does not take a hull of flat faces"
            : null;
        return note == null && _info.Has(DamageCaps.GroundTargets);
    }

    /// <summary>
    /// The 3D model that the selected engine makes of the target's scene and shoots at, as it shows it in a replay; here nothing is fired. Null
    /// when it does not take the scene, or shows no model.
    /// </summary>
    public ReplayModel3D? ModelOf(GroundTarget target)
    {
        if (!Takes(target, out _))
            return null;
        var engine = _registry.Create(_engineId, _engineContext);
        if (engine.Info.Id != _info.Id)
            return null;
        using var prepared = engine.PrepareScene(target.Scene, null);
        return engine.Resolve(prepared, new DamageBatch("look", 0, Array.Empty<DamageEvent>(), DateTime.UnixEpoch), new DamageBudget(Replay: new ReplayBudget(ReplayDetail.Full))).Replay?.Model;
    }

    SimpleDamageEngine SimpleFor(GroundTarget target, GroundRoundBlueprint round)
    {
        double wreck = target.IsPerson ? _rules.SimpleWreckEnergyOfPersonJPerKg : _rules.SimpleWreckEnergyOfVehicleJPerKg;
        return new SimpleDamageEngine(new DamageEngineContext(new Dictionary<string, string>
        {
            [SimpleDamageEngine.WreckEnergyOption] = wreck.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            // A crew is made of people, whatever they sit in.
            [SimpleDamageEngine.CrewWreckEnergyOption] = _rules.SimpleWreckEnergyOfPersonJPerKg.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            [SimpleDamageEngine.KineticArmourShareOption] = round.ArmourShare.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        }));
    }

    /// <summary>The scene with the round's material, which is not the target's, and so under a hash of its own.</summary>
    ShipScene SceneFor(ShipScene scene, GroundRoundBlueprint round, string key)
    {
        if (round.Beam != null)
            return scene with { SceneHash = key };
        var material = MaterialOf(round);
        if (scene.Materials.All(m => m.Key != material.Key))
            scene = scene with { Materials = scene.Materials.Append(material).ToList() };
        return scene with { SceneHash = key };
    }

    /// <summary>
    /// What a level shot at a vehicle's flat plan can meet: the armour, and the parts at the height it comes in at. Without this the
    /// tracks, which are as long as the hull and low down, would stop every shot at its side. A hit on the roof goes down through all of them.
    /// </summary>
    static ShipScene AtHeightOf(DamageEvent shot, ShipScene scene, GroundTarget target, GroundAspect aspect)
    {
        if (target.IsPerson || aspect == GroundAspect.Roof || scene.Kind == SceneKind.GroundUnit)
            return scene;
        var missed = target.Scene.Geometry3D!.Modules.Where(m => Math.Abs(m.CenterM.Z - shot.Impact.EntryM.Z) > m.HalfExtentsM.Z).Select(m => m.SlotId).ToHashSet();
        var plan = scene.Slices[0];
        return scene with { Slices = new[] { plan with { Blocks = plan.Blocks.Where(b => !missed.Contains(b.SlotId)).ToList() } } };
    }

    List<GroundAimLine> LinesOf(GroundTarget target, GroundAspect aspect, GroundExposure exposure, SceneKind kind)
        => GroundAim.Lines(target, aspect, exposure, _rules, _rules.ShotsPerCell, level: kind != SceneKind.GroundUnit);

    /// <summary>The seed of the shots of a cell from number <paramref name="first"/> on, which are fired together.</summary>
    static ulong SeedOf(string key, GroundAspect aspect, GroundExposure exposure, int band, int first)
        => SeedTree.Derive(SeedTree.Derive(SeedTree.Hash(key), $"{aspect} {exposure}", band), "shots", first);

    /// <summary>
    /// DamageSim3D seeds the hits of a batch and the shots of a sample by one SplitMix64 stream: hit i with the number i + 1 steps after
    /// the seed it is given. So a batch whose seed is i steps on has shot i of the sample as its first hit.
    /// </summary>
    const ulong SampleSeedStep = 0x9E3779B97F4A7C15UL;

    /// <summary>
    /// Fires one shot of a table again, at the same scene, along the same line and with the same seed, and has the engine record it.
    /// <see cref="DuelReplay.Effect"/> is what it did this time. Null, with the reason, when it cannot be fired.
    /// </summary>
    /// <param name="table">The table of the round against the target with this sampler's own key (<see cref="KeyOf"/>).</param>
    public DuelReplay? Replay(DuelTable table, GroundRoundBlueprint round, GroundTarget target, HitShot hit, out string problem)
    {
        problem = "";
        var row = table.Rows.FirstOrDefault(r => (r.Aspect, r.Exposure, r.SpeedBand) == (hit.Aspect, hit.Exposure, hit.SpeedBand));
        if (row == null || hit.Shot < 0 || hit.Shot >= row.Results.Length)
        {
            problem = "This battle began before battles kept their shots.";
            return null;
        }

        var engine = table.Coarse ? SimpleFor(target, round) : _registry.Create(_engineId, _engineContext);
        if (engine.Info.Id != table.EngineId)
        {
            problem = $"The damage engine '{table.EngineId}' did not start.";
            return null;
        }
        var scene = SceneFor(table.Coarse ? target.SimpleScene : target.Scene, round, table.Key);
        var line = LinesOf(target, hit.Aspect, hit.Exposure, scene.Kind)[hit.Shot];
        var shot = Shot(round, target, hit.Aspect, scene.Kind, line, hit.SpeedBand);
        // The first shots were fired together, and the rest after them.
        int first = hit.Shot < _rules.EarlyStopShots ? 0 : _rules.EarlyStopShots, number = hit.Shot - first;
        ulong together = SeedOf(table.Key, hit.Aspect, hit.Exposure, hit.SpeedBand, first);
        ulong seed = engine is IDamageSampler ? together + (ulong)number * SampleSeedStep : SeedTree.Derive(together, "shot", number);
        using var prepared = engine.PrepareScene(AtHeightOf(shot, scene, target, hit.Aspect), null);
        var result = engine.Resolve(prepared, new DamageBatch("duel", seed, new[] { shot }, DateTime.UnixEpoch), new DamageBudget(Replay: new ReplayBudget(ReplayDetail.Full)));
        if (result.Status != DamageStatus.Completed)
        {
            problem = result.Message ?? $"The damage engine gave no result ({result.Status}).";
            return null;
        }
        var (ahead, up) = GroundAim.Upright(target);
        double bearing = Math.Atan2(line.From.Dot(new Vec3d(0, 1, 0)), line.From.Dot(ahead)) * 180 / Math.PI;
        double elevation = Math.Asin(Math.Clamp(line.From.Dot(up), -1, 1)) * 180 / Math.PI;
        return new DuelReplay(scene, shot, result, GroundConditions.Classify(target, result.Components, _rules, round.WoundShare), row.ImpactSpeedMs, bearing, elevation, seed);
    }

    /// <summary>
    /// The rows of the first <paramref name="views"/>, or null with the reason when the engine fails on a cell: the first such cell, on any
    /// thread count. Each cell is one piece of work for one worker, and depends on no other.
    /// </summary>
    /// <param name="made">The first rows, when they are there already.</param>
    IReadOnlyList<DuelRow>? Rows(IDamageEngine engine, ShipScene scene, GroundRoundBlueprint round, PreparedTarget target, string key, int views, IReadOnlyList<DuelRow> made,
        out string? failure, CancellationToken cancel)
    {
        scene = SceneFor(scene, round, key);
        int bands = _rules.SpeedBands.Count;
        var rows = new DuelRow[views * bands];
        for (int i = 0; i < made.Count; i++)
            rows[i] = made[i];
        var failures = new string?[rows.Length];
        bool Cell(int i)
        {
            var (aspect, exposure) = Views[i / bands];
            rows[i] = Row(engine, scene, round, target, key, aspect, exposure, i % bands, out failures[i], cancel)!;
            return failures[i] == null;
        }

        if (Threads == 1 || !engine.Info.Has(DamageCaps.ThreadSafe))
        {
            for (int i = made.Count; i < rows.Length && Cell(i); i++) { }
        }
        else
        {
            try
            {
                Parallel.For(made.Count, rows.Length, new ParallelOptions { MaxDegreeOfParallelism = Threads, TaskScheduler = Workers, CancellationToken = cancel }, (i, loop) =>
                {
                    // Cells before this one are still made, so the first that fails is always found.
                    if (!Cell(i))
                        loop.Break();
                });
            }
            catch (AggregateException e)
            {
                cancel.ThrowIfCancellationRequested();
                ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
            }
        }
        failure = failures.FirstOrDefault(f => f != null);
        // A list, as in the tables of saved battles so far.
        return failure == null ? rows.ToList() : null;
    }

    /// <summary>One cell, or null with the reason when the engine fails on it.</summary>
    DuelRow? Row(IDamageEngine engine, ShipScene scene, GroundRoundBlueprint round, PreparedTarget prepared, string key, GroundAspect aspect, GroundExposure exposure, int band,
        out string? failure, CancellationToken cancel)
    {
        failure = null;
        var target = prepared.Target;
        var lines = prepared.Lines.GetOrAdd((aspect, exposure, scene.Kind), _ => new(() => LinesOf(target, aspect, exposure, scene.Kind))).Value;
        double speed = round.MuzzleSpeedMs * _rules.SpeedBands[band].SampledShare;
        var shots = lines.Select(l => Shot(round, target, aspect, scene.Kind, l, band)).ToList();
        var counts = new int[GroundConditions.Combinations];
        var done = new StringBuilder();
        int fired = 0;
        // The first shots alone decide whether the rest are fired, so stopping early does not depend on threads or time.
        foreach (int upTo in new[] { Math.Min(_rules.EarlyStopShots, shots.Count), shots.Count })
        {
            if (upTo == fired || (fired > 0 && counts[0] == fired))
                continue;
            var results = Fire(engine, scene, target, aspect, shots.GetRange(fired, upTo - fired), SeedOf(key, aspect, exposure, band, fired), cancel);
            if (results.Status != DamageStatus.Completed)
            {
                cancel.ThrowIfCancellationRequested();
                failure = results.Message ?? results.Status.ToString();
                return null;
            }
            foreach (var shot in results.Shots)
            {
                var effect = GroundConditions.Classify(target, shot.Components, _rules, round.WoundShare);
                counts[(int)effect]++;
                done.Append(DuelRow.ResultOf(effect));
            }
            fired = upTo;
        }
        // Most targets have no tanks that can be hit from most sides, and tables are saved.
        return new DuelRow(aspect, exposure, band, speed, fired, counts.Skip(GroundConditions.WithoutTanks).Any(c => c > 0) ? counts : counts[..GroundConditions.WithoutTanks]) { Results = done.ToString() };
    }

    /// <summary>Separate shots at the untouched scene.</summary>
    static SampleResult Fire(IDamageEngine engine, ShipScene scene, GroundTarget target, GroundAspect aspect, IReadOnlyList<DamageEvent> shots, ulong seed, CancellationToken cancel)
    {
        if (engine is IDamageSampler sampler)
            return sampler.Sample(scene, shots, seed, cancel);
        var results = new List<SampleShot>();
        for (int i = 0; i < shots.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            using var prepared = engine.PrepareScene(AtHeightOf(shots[i], scene, target, aspect), null);
            var result = engine.Resolve(prepared, new DamageBatch("duel", SeedTree.Derive(seed, "shot", i), new[] { shots[i] }, DateTime.UnixEpoch), DamageBudget.Unlimited);
            if (result.Status != DamageStatus.Completed)
                return new SampleResult(result.Status, Array.Empty<SampleShot>(), result.Message);
            results.Add(new SampleShot(result.Components, result.Breaches));
        }
        return new SampleResult(DamageStatus.Completed, results);
    }

    MaterialProfile MaterialOf(GroundRoundBlueprint round) => DamageMaterials.FromShape(new MaterialTable(_data).PartMatProfile(round.Material));

    /// <summary>
    /// A shot along a line of <see cref="GroundAim"/>. In the Simple engine's level cut of a person, +X is where the chest points and the
    /// height is lost. The cut has no roof either: there a hit from above is one from the side with
    /// <see cref="GroundCombatRulesBlueprint.SimpleRoofMultiplier"/> times the mass, and so the energy. A laser's bands are shares of its energy.
    /// </summary>
    DamageEvent Shot(GroundRoundBlueprint round, GroundTarget target, GroundAspect aspect, SceneKind kind, GroundAimLine line, int band)
    {
        var (at, from) = line;
        if (target.IsPerson && kind != SceneKind.GroundUnit)
            (at, from) = (new Vec3d(at.Z, at.Y, 0), new Vec3d(from.Z, from.Y, 0));
        double share = _rules.SpeedBands[band].SampledShare, times = aspect == GroundAspect.Roof && kind != SceneKind.GroundUnit ? _rules.SimpleRoofMultiplier : 1;
        var impact = new ImpactGeometry(null, at + from * 20, -from);
        if (round.Beam is { } beam)
            return new BeamHit(impact, beam.EnergyJ * share * times, beam.DurationS, beam.WavelengthNm, beam.SpotRadiusM, round.UniqueID);
        double speed = round.MuzzleSpeedMs * share;
        return new KineticHit(impact, round.MassKg * times, from * -speed, round.Material, round.CalibreMm / 2000, round.UniqueID);
    }
}

/// <summary>One shot of a duel table, fired again (<see cref="DuelTableSampler.Replay"/>).</summary>
/// <param name="Shot">The hit, in the frame of <paramref name="Scene"/>.</param>
/// <param name="Effect">What it did this time.</param>
/// <param name="BearingDeg">Where it came from as the target faces: 0 is ahead, 90 its left.</param>
/// <param name="ElevationDeg">How far above the level it came from.</param>
public sealed record DuelReplay(ShipScene Scene, DamageEvent Shot, DamageResult Result, GroundCondition Effect, double SpeedMs, double BearingDeg, double ElevationDeg, ulong Seed);

/// <summary>A shot's line in the frame of <see cref="GroundTarget.Scene"/>: a point on it, and the unit vector to where it comes from.</summary>
internal readonly record struct GroundAimLine(Vec3d Through, Vec3d From);

/// <summary>Where shots land on a target as seen from one side.</summary>
internal static class GroundAim
{
    /// <summary>Which way a target faces in its scene, and which way is up: a person lies in it, chest up.</summary>
    internal static (Vec3d Ahead, Vec3d Up) Upright(GroundTarget target)
        => target.IsPerson ? (new Vec3d(0, 0, 1), new Vec3d(1, 0, 0)) : (new Vec3d(1, 0, 0), new Vec3d(0, 0, 1));

    /// <summary>
    /// <paramref name="count"/> lines spread evenly over the bearings and elevations round <paramref name="aspect"/> (the rules'
    /// spreads) and, for each direction, over the outline seen from there: a tank shot at from ahead and to one side also shows its
    /// side, at a slant. Side shots come from the left and right in turn. Hull-down keeps the top share of the outline's height. The
    /// first n lines are spread as evenly as all of them, so stopping early is fair. Roof shots come down from all round, up to the
    /// spread of the bearings away from the vertical.
    /// </summary>
    /// <param name="level">No elevation, for the flat Simple engine. Its roof shots come from the sides.</param>
    public static List<GroundAimLine> Lines(GroundTarget target, GroundAspect aspect, GroundExposure exposure, GroundCombatRulesBlueprint rules, int count, bool level)
    {
        var (ahead, up) = Upright(target);
        var left = new Vec3d(0, 1, 0);
        double shown = exposure == GroundExposure.Open ? 1 : target.IsPerson ? rules.HullDownShareOfPerson : rules.HullDownShareOfVehicle;
        var pieces = Pieces(target);

        // The R4 sequence: evenly spread in four dimensions, and any first part of it is too.
        const double g = 1.16730397826141868;
        static double Spread(int i, double step) => (0.5 + i / step) % 1;
        var lines = new List<GroundAimLine>(count);
        for (int i = 1; lines.Count < count; i++)
        {
            double middle = aspect switch { GroundAspect.Front => 0, GroundAspect.Rear => 180, _ => lines.Count % 2 == 0 ? 90 : -90 };
            double bearing = (middle + (2 * Spread(i, g * g * g) - 1) * rules.ShotBearingSpreadDeg) * Math.PI / 180;
            double elevation = level ? 0 : (2 * Spread(i, g * g * g * g) - 1) * rules.ShotElevationSpreadDeg * Math.PI / 180;
            if (aspect == GroundAspect.Roof && !level)
            {
                bearing = 2 * Math.PI * Spread(i, g * g * g);
                elevation = (90 - rules.ShotBearingSpreadDeg * Math.Sqrt(Spread(i, g * g * g * g))) * Math.PI / 180;
            }
            var flat = ahead * Math.Cos(bearing) + left * Math.Sin(bearing);
            var from = flat * Math.Cos(elevation) + up * Math.Sin(elevation);
            // The plane the shooter sees: across, and up leaning away from him by the elevation.
            var across = ahead * -Math.Sin(bearing) + left * Math.Cos(bearing);
            var upright = up * Math.Cos(elevation) - flat * Math.Sin(elevation);

            var seen = pieces.Select(piece => piece.Select(p => new Vec2d(p.Dot(across), p.Dot(upright))).ToArray()).ToList();
            double minX = seen.Min(r => r.Min(p => p.X)), maxX = seen.Max(r => r.Max(p => p.X));
            double minY = seen.Min(r => r.Min(p => p.Y)), maxY = seen.Max(r => r.Max(p => p.Y));
            minY = maxY - (maxY - minY) * shown;
            var at = new Vec2d(minX + (maxX - minX) * Spread(i, g), minY + (maxY - minY) * Spread(i, g * g));
            if (seen.Any(piece => InHullOf(piece, at)))
                lines.Add(new GroundAimLine(across * at.X + upright * at.Y, from));
        }
        return lines;
    }

    /// <summary>The corners of convex pieces whose outlines together are the target's: its flat faces, or a tube's stretches between stations.</summary>
    static List<Vec3d[]> Pieces(GroundTarget target)
    {
        var hull = target.Scene.Hull!;
        if (hull.Faces != null)
            return hull.Faces.Select(f => f.CornersM.ToArray()).ToList();
        var rings = hull.Stations.Select(s => Corners.Select(c => new Vec3d(s.XM, c.Y * s.HalfWidthM, c.Z * s.HalfHeightM)).ToArray()).ToList();
        return Enumerable.Range(1, rings.Count - 1).Select(i => rings[i - 1].Concat(rings[i]).ToArray()).ToList();
    }

    /// <summary>The area of the outline of a hull with flat faces, seen with <paramref name="across"/> and <paramref name="up"/> in the picture, m².</summary>
    public static double ShownM2(IReadOnlyList<HullFace> faces, Vec3d across, Vec3d up)
    {
        const int cells = 80;
        var seen = faces.Select(f => f.CornersM.Select(p => new Vec2d(p.Dot(across), p.Dot(up))).ToArray()).ToList();
        double minX = seen.Min(f => f.Min(p => p.X)), maxX = seen.Max(f => f.Max(p => p.X)), minY = seen.Min(f => f.Min(p => p.Y)), maxY = seen.Max(f => f.Max(p => p.Y));
        // A cell this near to an edge is left to InHullOf, so the count is what it says for all of them. Everywhere else the edges tell the same much faster.
        const double near = 1e-9;
        var covered = new bool[cells * cells];
        int shown = 0;
        var edges = new List<(Vec2d From, Vec2d Out)>();
        foreach (var face in seen)
        {
            OutlineOf(face, edges);
            double left = face.Min(p => p.X) - near, right = face.Max(p => p.X) + near, low = face.Min(p => p.Y) - near, high = face.Max(p => p.Y) + near;
            for (int row = 0; row < cells; row++)
            {
                double y = minY + (maxY - minY) * (row + 0.5) / cells;
                if (y < low || y > high)
                    continue;
                for (int column = 0; column < cells; column++)
                {
                    double x = minX + (maxX - minX) * (column + 0.5) / cells;
                    if (x < left || x > right || covered[row * cells + column])
                        continue;
                    double outside = edges.Count == 0 ? 0 : double.NegativeInfinity;
                    foreach (var (from, out_) in edges)
                        outside = Math.Max(outside, (x - from.X) * out_.X + (y - from.Y) * out_.Y);
                    if (outside > near || outside >= -near && !InHullOf(face, new Vec2d(x, y)))
                        continue;
                    covered[row * cells + column] = true;
                    shown++;
                }
            }
        }
        return (maxX - minX) * (maxY - minY) * shown / (cells * cells);
    }

    /// <summary>The edges of the convex hull of <paramref name="points"/>, each by a point on it and the unit vector out of the hull. None when they are all in one place.</summary>
    static void OutlineOf(Vec2d[] points, List<(Vec2d From, Vec2d Out)> edges)
    {
        edges.Clear();
        foreach (var a in points)
            foreach (var b in points)
            {
                double x = b.X - a.X, y = b.Y - a.Y, length = Math.Sqrt(x * x + y * y);
                if (length == 0)
                    continue;
                var out_ = new Vec2d(y / length, -x / length);
                bool edge = true;
                foreach (var p in points)
                    edge &= (p.X - a.X) * out_.X + (p.Y - a.Y) * out_.Y <= 1e-12;
                if (edge)
                    edges.Add((a, out_));
            }
    }

    /// <summary>A section of the hull: a box with its corners cut from (1, 0.4) to (0.6, 1) of its half size.</summary>
    static readonly (double Y, double Z)[] Corners = { (1, 0.4), (0.6, 1), (-0.6, 1), (-1, 0.4), (-1, -0.4), (-0.6, -1), (0.6, -1), (1, -0.4) };

    /// <summary>True when <paramref name="p"/> is inside the convex hull of <paramref name="points"/>: they leave no open half circle round it.</summary>
    static bool InHullOf(IEnumerable<Vec2d> points, Vec2d p)
    {
        var angles = points.Select(q => Math.Atan2(q.Y - p.Y, q.X - p.X)).OrderBy(a => a).ToList();
        double widest = angles[0] + 2 * Math.PI - angles[^1];
        for (int i = 1; i < angles.Count; i++)
            widest = Math.Max(widest, angles[i] - angles[i - 1]);
        return widest <= Math.PI;
    }
}
