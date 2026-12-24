using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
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

    /// <summary>A battle that was saved goes on with the tables it had.</summary>
    internal void Restore(GroundBattle battle)
    {
        foreach (var table in battle.Tables)
            _tables.Add(table);
    }
}
