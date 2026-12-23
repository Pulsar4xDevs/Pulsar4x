using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
    public const string Version = "1";

    static readonly (GroundAspect Aspect, GroundExposure Exposure)[] Views =
    {
        (GroundAspect.Front, GroundExposure.Open), (GroundAspect.Front, GroundExposure.HullDown), (GroundAspect.Side, GroundExposure.Open),
        (GroundAspect.Rear, GroundExposure.Open),
    };

    readonly ModDataStore _data;
    readonly GroundCombatRulesBlueprint _rules;
    readonly DamageEngineRegistry _registry;
    readonly string _engineId;
    readonly DamageEngineContext _context;
    readonly DamageEngineInfo _info;

    /// <param name="engineId">The selected engine; one that is not registered is Simple.</param>
    /// <param name="context">Its options and thread count. The options are part of the key, the thread count is not.</param>
    public DuelTableSampler(ModDataStore data, DamageEngineRegistry registry, string engineId, DamageEngineContext context)
    {
        _data = data;
        _registry = registry;
        _engineId = engineId;
        _context = context;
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
        Round = new { round.UniqueID, round.CalibreMm, round.MassKg, round.MuzzleSpeedMs, Material = MaterialOf(round) },
        Defender = target.Scene.SceneHash,
        Roles = target.Roles.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key}={r.Value}"),
        Rules = _rules,
        Engine = $"{_info.Id} {_info.Version}",
        Options = _context.Options.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => $"{o.Key}={o.Value}"),
    });

    public DuelTable Build(GroundRoundBlueprint round, GroundTarget target, CancellationToken cancel = default)
    {
        string key = KeyOf(round, target);
        string? note = null;
        if (_info.Has(DamageCaps.GroundTargets))
        {
            var engine = _registry.Create(_engineId, _context);
            // The registry gives Simple for an engine that cannot start.
            var rows = engine.Info.Id == _info.Id ? Rows(engine, target.Scene, round, target, key, out note, cancel) : null;
            if (rows != null)
                return new DuelTable(key, round.UniqueID, target.DesignId, _info.Id, _info.Version, false, null, rows);
            note = $"{_info.DisplayName} could not make this table: {note ?? "it did not start"}";
        }
        else if (_info.Id != SimpleDamageEngine.EngineId)
        {
            note = $"{_info.DisplayName} does not take ground targets";
        }

        double wreck = target.IsPerson ? _rules.SimpleWreckEnergyOfPersonJPerKg : _rules.SimpleWreckEnergyOfVehicleJPerKg;
        var simple = new SimpleDamageEngine(new DamageEngineContext(new Dictionary<string, string>
        {
            [SimpleDamageEngine.WreckEnergyOption] = wreck.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        }));
        var coarse = Rows(simple, target.SimpleScene, round, target, key, out string? failure, cancel)
            ?? throw new InvalidOperationException($"no table of {round.UniqueID} against {target.DesignId}: {failure}");
        return new DuelTable(key, round.UniqueID, target.DesignId, simple.Info.Id, simple.Info.Version, true, note, coarse);
    }

    /// <summary>Every cell's row, or null with the reason when the engine fails on one.</summary>
    List<DuelRow>? Rows(IDamageEngine engine, ShipScene scene, GroundRoundBlueprint round, GroundTarget target, string key, out string? failure,
        CancellationToken cancel)
    {
        failure = null;
        // The round's material is not the target's, so it joins the scene only here, under a hash of its own.
        var material = MaterialOf(round);
        if (scene.Materials.All(m => m.Key != material.Key))
            scene = scene with { Materials = scene.Materials.Append(material).ToList() };
        scene = scene with { SceneHash = key };

        ulong seed = SeedTree.Hash(key);
        var rows = new List<DuelRow>();
        foreach (var (aspect, exposure) in Views)
            for (int band = 0; band < _rules.SpeedBands.Count; band++)
            {
                double speed = round.MuzzleSpeedMs * _rules.SpeedBands[band].SampledShare;
                var shots = GroundAim.Points(target, aspect, exposure, _rules, _rules.ShotsPerCell)
                    .Select((p, i) => Shot(round, target, scene.Kind, aspect, p, i, speed)).ToList();
                ulong cell = SeedTree.Derive(seed, $"{aspect} {exposure}", band);
                var counts = new int[GroundConditions.Combinations];
                int fired = 0;
                // The first shots alone decide whether the rest are fired, so stopping early does not depend on threads or time.
                foreach (int upTo in new[] { Math.Min(_rules.EarlyStopShots, shots.Count), shots.Count })
                {
                    if (upTo == fired || (fired > 0 && counts[0] == fired))
                        continue;
                    var results = Fire(engine, scene, shots.GetRange(fired, upTo - fired), SeedTree.Derive(cell, "shots", fired), cancel);
                    if (results.Status != DamageStatus.Completed)
                    {
                        cancel.ThrowIfCancellationRequested();
                        failure = results.Message ?? results.Status.ToString();
                        return null;
                    }
                    foreach (var shot in results.Shots)
                        counts[(int)GroundConditions.Classify(target, shot.Components, _rules)]++;
                    fired = upTo;
                }
                rows.Add(new DuelRow(aspect, exposure, band, speed, fired, counts));
            }
        return rows;
    }

    /// <summary>Separate shots at the untouched scene.</summary>
    static SampleResult Fire(IDamageEngine engine, ShipScene scene, IReadOnlyList<DamageEvent> shots, ulong seed, CancellationToken cancel)
    {
        if (engine is IDamageSampler sampler)
            return sampler.Sample(scene, shots, seed, cancel);
        var results = new List<SampleShot>();
        for (int i = 0; i < shots.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            using var prepared = engine.PrepareScene(scene, null);
            var result = engine.Resolve(prepared, new DamageBatch("duel", SeedTree.Derive(seed, "shot", i), new[] { shots[i] }, DateTime.UnixEpoch), DamageBudget.Unlimited);
            if (result.Status != DamageStatus.Completed)
                return new SampleResult(result.Status, Array.Empty<SampleShot>(), result.Message);
            results.Add(new SampleShot(result.Components, result.Breaches));
        }
        return new SampleResult(DamageStatus.Completed, results);
    }

    MaterialProfile MaterialOf(GroundRoundBlueprint round) => DamageMaterials.FromShape(new MaterialTable(_data).PartMatProfile(round.Material));

    /// <summary>
    /// A shot along the aspect's axis through an aim point (<see cref="GroundAim"/>). Side shots come from the left and right in turn.
    /// In the Simple engine's level cut of a person, +X is where the chest points and the aim point's height is lost.
    /// </summary>
    static DamageEvent Shot(GroundRoundBlueprint round, GroundTarget target, SceneKind kind, GroundAspect aspect, Vec2d aim, int index, double speed)
    {
        double side = index % 2 == 0 ? 1 : -1;
        bool standing = target.IsPerson && kind == SceneKind.GroundUnit;
        // Where the shot comes from, and the aim point, in the scene's frame.
        var (from, at) = aspect switch
        {
            GroundAspect.Side when standing => (new Vec3d(0, side, 0), new Vec3d(aim.Y, 0, aim.X)),
            GroundAspect.Side when target.IsPerson => (new Vec3d(0, side, 0), new Vec3d(aim.X, 0, 0)),
            GroundAspect.Side => (new Vec3d(0, side, 0), new Vec3d(aim.X, 0, aim.Y)),
            _ when standing => (new Vec3d(0, 0, aspect == GroundAspect.Front ? 1 : -1), new Vec3d(aim.Y, aim.X, 0)),
            _ => (new Vec3d(aspect == GroundAspect.Front ? 1 : -1, 0, 0), new Vec3d(0, aim.X, target.IsPerson ? 0 : aim.Y)),
        };
        return new KineticHit(new ImpactGeometry(null, at + from * 20, -from), round.MassKg, from * -speed, round.Material, round.CalibreMm / 2000, round.UniqueID);
    }
}

/// <summary>Where shots land on a target as seen from one side.</summary>
internal static class GroundAim
{
    /// <summary>
    /// <paramref name="count"/> points spread evenly over the outline seen from <paramref name="aspect"/>, (across, up) in metres: a
    /// person's up is from the feet, a vehicle's from the hull's middle; seen from the side, across is a vehicle's length or a person's
    /// depth. Hull-down keeps the top share of the height. The first n points are spread as evenly as all of them, so stopping early
    /// is fair.
    /// </summary>
    public static List<Vec2d> Points(GroundTarget target, GroundAspect aspect, GroundExposure exposure, GroundCombatRulesBlueprint rules, int count)
    {
        var stations = target.Scene.Hull!.Stations;
        double halfAcross = stations.Max(s => aspect == GroundAspect.Side && target.IsPerson ? s.HalfHeightM : s.HalfWidthM);
        double tall = stations.Max(s => s.HalfHeightM);
        var (minX, maxX, minY, maxY) = target.IsPerson ? (-halfAcross, halfAcross, stations[0].XM, stations[^1].XM)
            : aspect == GroundAspect.Side ? (stations[0].XM, stations[^1].XM, -tall, tall)
            : (-halfAcross, halfAcross, -tall, tall);
        if (exposure == GroundExposure.HullDown)
            minY = maxY - (maxY - minY) * (target.IsPerson ? rules.HullDownShareOfPerson : rules.HullDownShareOfVehicle);

        bool OnOutline(Vec2d p)
        {
            if (target.IsPerson)
                return Math.Abs(p.X) <= Between(stations, p.Y, s => aspect == GroundAspect.Side ? s.HalfHeightM : s.HalfWidthM);
            if (aspect == GroundAspect.Side)
                return Math.Abs(p.Y) <= Between(stations, p.X, s => s.HalfHeightM);
            // End on: inside any station's section, a box with its corners cut from (1, 0.4) to (0.6, 1) of its half size.
            return stations.Any(s =>
            {
                double y = Math.Abs(p.X) / s.HalfWidthM, z = Math.Abs(p.Y) / s.HalfHeightM;
                return y <= 1 && z <= 1 && (y - 0.6) / 0.4 + (z - 0.4) / 0.6 <= 1;
            });
        }

        // The R2 sequence: evenly spread, and any first part of it is too.
        const double g = 1.32471795724474602596;
        var points = new List<Vec2d>(count);
        for (int i = 1; points.Count < count; i++)
        {
            var p = new Vec2d(minX + (maxX - minX) * ((0.5 + i / g) % 1), minY + (maxY - minY) * ((0.5 + i / (g * g)) % 1));
            if (OnOutline(p))
                points.Add(p);
        }
        return points;
    }

    static double Between(IReadOnlyList<HullStation> stations, double x, Func<HullStation, double> size)
    {
        for (int i = 1; i < stations.Count; i++)
            if (x <= stations[i].XM)
            {
                var (a, b) = (stations[i - 1], stations[i]);
                return size(a) + (x - a.XM) / (b.XM - a.XM) * (size(b) - size(a));
            }
        return 0;
    }
}
