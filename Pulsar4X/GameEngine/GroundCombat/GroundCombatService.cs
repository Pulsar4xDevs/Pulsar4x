using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>A game's ground combat: the runner of its clashes, on its mod data and its damage engine, with the duel tables made so far. Not saved.</summary>
public sealed class GroundCombatService
{
    readonly Game _game;
    readonly object _lock = new();
    readonly DuelTables _tables = new();
    ClashRunner? _runner;
    (ModDataStore Data, string EngineId)? _madeFor;

    public GroundCombatService(Game game) => (_game, RoundDamage) = (game, new RoundDamage(this));

    /// <summary>For the kit designer.</summary>
    internal RoundDamage RoundDamage { get; }

    internal GroundCombatRulesBlueprint Rules => Runner.Rules;

    /// <summary>A new one when the mod data or the chosen damage engine have changed. Any thread may ask.</summary>
    public ClashRunner Runner
    {
        get
        {
            string engineId = DamageEngineRegistry.ShipEngineId(_game.Settings.DamageEngineId);
            var data = _game.StartingGameData;
            lock (_lock)
            {
                if (_runner == null || _madeFor != (data, engineId))
                {
                    // Not the threads per hit of ships, which are few because one ship's hit does not gain from more.
                    var context = _game.Damage.BuildContext() with { ThreadCount = _game.Settings.EnforceSingleThread ? 1 : DuelTableSampler.MostThreads };
                    _runner = new ClashRunner(data, _tables, new DuelTableSampler(data, _game.Damage.Registry, engineId, context));
                    _madeFor = (data, engineId);
                }
                return _runner;
            }
        }
    }

    /// <summary>
    /// For when a design or part of the game data has been replaced under its id: the runner has kept what it made of the old one. A clash that is being
    /// fought goes on with the runner it has, and nobody in it has what was replaced (<see cref="GroundDesignUse"/>).
    /// </summary>
    internal void ForgetRunner()
    {
        lock (_lock)
            _runner = null;
    }

    /// <summary>The duel table of a round against a design that need not be in the data, for the unit designer. It takes a moment when it is new.</summary>
    internal DuelTable TestTable(GroundRoundBlueprint round, GroundDesignBlueprint target, CancellationToken cancel = default)
        => _tables.Get(round, target, Runner.Sampler, cancel);

    /// <summary>Only the part of <see cref="TestTable"/> for hits from ahead in the open, for the kit designer. A fifth of the work.</summary>
    internal DuelFront TestFront(GroundRoundBlueprint round, GroundDesignBlueprint target, CancellationToken cancel = default)
        => _tables.GetFront(round, target, Runner.Sampler, cancel);

    /// <summary>The design that a player is putting together, as the unit designer tests it: its parts in the order they are placed.</summary>
    public GroundDesignBlueprint Draft(GroundDesignSpec spec) => GroundDesigner.Draft(spec, _game.StartingGameData, "draft", 0);

    /// <summary>A design as something to look at. Null, with the reason, when there is nothing to show yet. It takes a few milliseconds.</summary>
    public GroundDesignPreview? Preview(GroundDesignBlueprint design, out string problem) => GroundDesignPreview.Of(design, _game.StartingGameData, Runner.Sampler, out problem);

    /// <summary>For game data without any body plan.</summary>
    const double PersonM = 1.8;

    /// <summary>How tall the people of a faction are who crew its vehicles, by the body plan of its first species that has one; without any, by the first body plan there is.</summary>
    public double CrewHeightM(Entity? faction)
    {
        var data = _game.StartingGameData;
        var names = faction != null && faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info.Species.Where(s => s.IsValid).Select(s => s.GetDefaultName()).ToList() : new();
        var body = names.Select(n => data.Species.Values.FirstOrDefault(s => s.Name == n)).OfType<SpeciesBlueprint>().Select(s => GroundSceneBuilder.BodyPlanOf(s.UniqueID, data)).FirstOrDefault(b => b != null)
            ?? data.BodyPlans.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => b.Value).FirstOrDefault();
        return body == null ? PersonM : body.Stations[^1].XM - body.Stations[0].XM;
    }

    /// <summary>The rounds that a design's guns fire and that it carries.</summary>
    public List<GroundRoundBlueprint> RoundsOf(GroundDesignBlueprint design)
        => GroundDesigner.RoundsOf(design, _game.StartingGameData);

    /// <summary>
    /// Fires one shot of the unit designer's test fire again, at a fresh target in the open and at muzzle speed: shot
    /// <paramref name="number"/> of those that its shares are counted from. Null, with the reason, when it cannot be fired. It takes a moment
    /// when the round has not been fired at the design before.
    /// </summary>
    public GroundTestShot? TestShot(GroundRoundBlueprint round, GroundDesignBlueprint design, GroundAspect aspect, int number, out string problem)
    {
        if (Preview(design, out problem) is not { } preview || problem != "")
            return null;
        var table = TestTable(round, design);
        var row = table.Row(aspect, GroundExposure.Open, 1, Rules);
        var results = row.Results.Select(DuelRow.EffectOf).ToList();
        number = Math.Clamp(number, 0, results.Count - 1);
        var shot = Runner.Sampler.Replay(table, round, preview.Target, new HitShot(round.UniqueID, aspect, GroundExposure.Open, row.SpeedBand, number, results[number]), out problem);
        return shot == null ? null : new GroundTestShot(preview, shot, number, results, ClashLog.Words(shot.Effect, preview.Target.IsPerson), table.Coarse);
    }

    /// <summary>A battle that was saved goes on with the tables it had.</summary>
    internal void Restore(GroundBattle battle)
    {
        foreach (var table in battle.Tables)
            _tables.Add(table);
    }

    /// <summary>
    /// Fires a hit of a fought clash again and puts it with the game's hit replays (<see cref="DamageService.Replays"/>), where it stays
    /// until later ones push it out. Null, with the reason, when it cannot be fired again.
    /// </summary>
    /// <param name="hitEvent">The <see cref="MemberHit"/>, by its place in the clash's events.</param>
    public (DuelReplay Shot, DamageReplayRecord Record)? ReplayHit(GroundBattleDB fought, int clash, int hitEvent, out string problem)
    {
        var battle = fought.Battle;
        var runner = Runner;
        var report = battle.Reports[clash];
        var hit = (MemberHit)report.Events[hitEvent];
        if (runner.Replay(hit, battle.Tables, out problem) is not { } shot)
            return null;

        string by = runner.Data.GroundRounds.GetValueOrDefault(hit.Shot!.RoundId)?.Name ?? hit.Shot.RoundId;
        string summary = $"Clash {clash + 1}, hit {hitEvent}: {by} from {(ClashAir.IsAir(hit.ByGroupId) ? report.Air.First(a => a.Id == -hit.ByGroupId).Name : hit.ByGroupId < 0 ? report.Sides[-1 - hit.ByGroupId].Name : ClashLog.Names(report, runner.Data)[hit.ByGroupId])}";
        var at = battle.Opened(clash, runner.Rules.Battle!).AddMinutes(hit.Beat * report.BeatMinutes);
        // Every hit is a target of its own: the viewer would take two in one beat for one target hit twice.
        int targetId = -1000 - hitEvent;
        // Every part, then the layers that were hit. The Simple engine's flat scene names no parts.
        var after = shot.Result.Components.ToDictionary(c => c.SlotId);
        var parts = shot.Scene.Modules?.ToDictionary(m => m.SlotId, m => m.Name) ?? new Dictionary<string, string>();
        var slots = parts.Keys.Union(after.Keys).Select(id => (Id: id, Name: parts.GetValueOrDefault(id, id)))
            .Select(s => after.TryGetValue(s.Id, out var c) ? new DamageReplaySlot(s.Id, s.Name, c.PriorHealth, c.NewHealth, c.Destroyed) : new DamageReplaySlot(s.Id, s.Name, 1, 1, false)).ToList();
        int side = report.Sides[0].Start.Any(g => g.Id == hit.GroupId) ? 0 : 1;
        var record = _game.Damage.Replays.Snapshot().FirstOrDefault(r => r.TargetId == targetId && r.GameTime == at && r.Summary == summary)
            ?? _game.Damage.Replays.Add(new DamageReplayRecord(0, at, targetId, runner.Data.GroundDesigns[hit.DesignId].Name, fought.Factions[side],
                shot.Result.EngineId, shot.Result.Status, shot.Result.Message, DamageReplayRecord.SnapshotOf(shot.Scene), new[] { DamageReplayRecord.ImpactOf(shot.Shot) },
                shot.Result.Replay, slots, slots.Count(s => s.HealthAfter < s.HealthBefore && !s.Destroyed), slots.Count(s => s.Destroyed), false, summary));
        return (shot, record);
    }
}
