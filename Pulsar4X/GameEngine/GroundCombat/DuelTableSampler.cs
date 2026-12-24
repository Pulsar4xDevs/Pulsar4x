using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
    public const string Version = "3";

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
        Rules = TableRules(),
        Engine = $"{_info.Id} {_info.Version}",
        Options = _context.Options.Where(o => o.Key != DamageService.ThreadsOptionKey).OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => $"{o.Key}={o.Value}"),
    });

    /// <summary>All the rules but the clash's and the battle's, which change no table. A rule added later is in the key without a change here.</summary>
    JObject TableRules()
    {
        var rules = JObject.FromObject(_rules);
        rules.Remove(nameof(GroundCombatRulesBlueprint.Clash));
        rules.Remove(nameof(GroundCombatRulesBlueprint.Battle));
        return rules;
    }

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
        {
            var lines = GroundAim.Lines(target, aspect, exposure, _rules, _rules.ShotsPerCell, level: scene.Kind != SceneKind.GroundUnit);
            for (int band = 0; band < _rules.SpeedBands.Count; band++)
            {
                double speed = round.MuzzleSpeedMs * _rules.SpeedBands[band].SampledShare;
                var shots = lines.Select(l => Shot(round, target, scene.Kind, l, speed)).ToList();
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

    /// <summary>A shot along a line of <see cref="GroundAim"/>. In the Simple engine's level cut of a person, +X is where the chest points and the height is lost.</summary>
    static DamageEvent Shot(GroundRoundBlueprint round, GroundTarget target, SceneKind kind, GroundAimLine line, double speed)
    {
        var (at, from) = line;
        if (target.IsPerson && kind != SceneKind.GroundUnit)
            (at, from) = (new Vec3d(at.Z, at.Y, 0), new Vec3d(from.Z, from.Y, 0));
        return new KineticHit(new ImpactGeometry(null, at + from * 20, -from), round.MassKg, from * -speed, round.Material, round.CalibreMm / 2000, round.UniqueID);
    }
}

/// <summary>A shot's line in the frame of <see cref="GroundTarget.Scene"/>: a point on it, and the unit vector to where it comes from.</summary>
internal readonly record struct GroundAimLine(Vec3d Through, Vec3d From);

/// <summary>Where shots land on a target as seen from one side.</summary>
internal static class GroundAim
{
    /// <summary>
    /// <paramref name="count"/> lines spread evenly over the bearings and elevations round <paramref name="aspect"/> (the rules'
    /// spreads) and, for each direction, over the outline seen from there: a tank shot at from ahead and to one side also shows its
    /// side, at a slant. Side shots come from the left and right in turn. Hull-down keeps the top share of the outline's height. The
    /// first n lines are spread as evenly as all of them, so stopping early is fair.
    /// </summary>
    /// <param name="level">No elevation, for the flat Simple engine.</param>
    public static List<GroundAimLine> Lines(GroundTarget target, GroundAspect aspect, GroundExposure exposure, GroundCombatRulesBlueprint rules, int count, bool level)
    {
        var (ahead, up) = target.IsPerson ? (new Vec3d(0, 0, 1), new Vec3d(1, 0, 0)) : (new Vec3d(1, 0, 0), new Vec3d(0, 0, 1));
        var left = new Vec3d(0, 1, 0);
        double shown = exposure == GroundExposure.Open ? 1 : target.IsPerson ? rules.HullDownShareOfPerson : rules.HullDownShareOfVehicle;
        var rings = target.Scene.Hull!.Stations.Select(s => Corners.Select(c => new Vec3d(s.XM, c.Y * s.HalfWidthM, c.Z * s.HalfHeightM)).ToArray()).ToList();

        // The R4 sequence: evenly spread in four dimensions, and any first part of it is too.
        const double g = 1.16730397826141868;
        static double Spread(int i, double step) => (0.5 + i / step) % 1;
        var lines = new List<GroundAimLine>(count);
        for (int i = 1; lines.Count < count; i++)
        {
            double middle = aspect switch { GroundAspect.Front => 0, GroundAspect.Rear => 180, _ => lines.Count % 2 == 0 ? 90 : -90 };
            double bearing = (middle + (2 * Spread(i, g * g * g) - 1) * rules.ShotBearingSpreadDeg) * Math.PI / 180;
            double elevation = level ? 0 : (2 * Spread(i, g * g * g * g) - 1) * rules.ShotElevationSpreadDeg * Math.PI / 180;
            var flat = ahead * Math.Cos(bearing) + left * Math.Sin(bearing);
            var from = flat * Math.Cos(elevation) + up * Math.Sin(elevation);
            // The plane the shooter sees: across, and up leaning away from him by the elevation.
            var across = ahead * -Math.Sin(bearing) + left * Math.Cos(bearing);
            var upright = up * Math.Cos(elevation) - flat * Math.Sin(elevation);

            var seen = rings.Select(ring => ring.Select(p => new Vec2d(p.Dot(across), p.Dot(upright))).ToArray()).ToList();
            double minX = seen.Min(r => r.Min(p => p.X)), maxX = seen.Max(r => r.Max(p => p.X));
            double minY = seen.Min(r => r.Min(p => p.Y)), maxY = seen.Max(r => r.Max(p => p.Y));
            minY = maxY - (maxY - minY) * shown;
            var at = new Vec2d(minX + (maxX - minX) * Spread(i, g), minY + (maxY - minY) * Spread(i, g * g));
            // The outline is that of the hull's stretches between stations, each convex.
            if (Enumerable.Range(1, seen.Count - 1).Any(s => InHullOf(seen[s - 1].Concat(seen[s]), at)))
                lines.Add(new GroundAimLine(across * at.X + upright * at.Y, from));
        }
        return lines;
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
