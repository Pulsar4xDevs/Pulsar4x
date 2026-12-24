using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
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

    public GroundCombatService(Game game) => _game = game;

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
                    _runner = new ClashRunner(data, _tables, new DuelTableSampler(data, _game.Damage.Registry, engineId, _game.Damage.BuildContext()));
                    _madeFor = (data, engineId);
                }
                return _runner;
            }
        }
    }

    /// <summary>The duel table of a round against a design that need not be in the data, for the unit designer. It takes a moment when it is new.</summary>
    internal DuelTable TestTable(GroundRoundBlueprint round, GroundDesignBlueprint target)
        => _tables.Get(round, target, _game.StartingGameData, Runner.Sampler);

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
        string summary = $"Clash {clash + 1}, hit {hitEvent}: {by} from {ClashLog.Names(report, runner.Data)[hit.ByGroupId]}";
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
