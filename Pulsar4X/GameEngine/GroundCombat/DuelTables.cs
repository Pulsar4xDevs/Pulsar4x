using System;
using System.Collections.Concurrent;
using System.Threading;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The duel tables made so far, by content (<see cref="DuelTableSampler.KeyOf"/>): a changed weapon, target, material, rule or engine
/// asks for a new table by itself, and going back finds the old one. Kept in memory only.
/// </summary>
public sealed class DuelTables
{
    readonly ConcurrentDictionary<string, DuelTable> _tables = new();
    readonly object _building = new();

    public int Count => _tables.Count;

    /// <summary>
    /// The table of the attacker's round against the defender, sampled now when it is new. Null when the attacker has no gun. One table
    /// is made at a time; any thread may ask.
    /// </summary>
    public DuelTable? Get(GroundDesignBlueprint attacker, GroundDesignBlueprint defender, ModDataStore data, DuelTableSampler sampler,
        CancellationToken cancel = default)
    {
        var round = GroundSceneBuilder.RoundOf(attacker, data);
        if (round == null)
            return null;
        var target = GroundSceneBuilder.Build(defender, data);
        string key = sampler.KeyOf(round, target);
        if (_tables.TryGetValue(key, out var table))
            return table;
        lock (_building)
            return _tables.TryGetValue(key, out table) ? table : _tables[key] = sampler.Build(round, target, cancel);
    }
}
