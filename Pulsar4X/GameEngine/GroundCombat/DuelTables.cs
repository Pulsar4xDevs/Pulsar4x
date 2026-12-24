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

    /// <summary>Puts back a table that a saved battle used, so that it goes on with the very same one.</summary>
    public void Add(DuelTable table) => _tables[table.Key] = table;

    /// <summary>
    /// The table of the attacker's round (that of its first gun) against the defender, or null when the attacker has no gun.
    /// </summary>
    public DuelTable? Get(GroundDesignBlueprint attacker, GroundDesignBlueprint defender, ModDataStore data, DuelTableSampler sampler,
        CancellationToken cancel = default)
        => GroundSceneBuilder.RoundOf(attacker, data) is { } round ? Get(round, defender, data, sampler, cancel) : null;

    /// <summary>The table of a round against the defender, sampled now when it is new. One table is made at a time; any thread may ask.</summary>
    public DuelTable Get(GroundRoundBlueprint round, GroundDesignBlueprint defender, ModDataStore data, DuelTableSampler sampler, CancellationToken cancel = default)
    {
        var target = GroundSceneBuilder.Build(defender, data);
        string key = sampler.KeyOf(round, target);
        if (_tables.TryGetValue(key, out var table))
            return table;
        lock (_building)
            return _tables.TryGetValue(key, out table) ? table : _tables[key] = sampler.Build(round, target, cancel);
    }
}
