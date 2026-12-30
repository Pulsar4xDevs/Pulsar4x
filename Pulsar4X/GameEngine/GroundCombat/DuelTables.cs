using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The duel tables made so far, by content (<see cref="DuelTableSampler.KeyOf(GroundRoundBlueprint, GroundTarget)"/>): a changed weapon,
/// target, material, rule or engine asks for a new table by itself, and going back finds the old one. Kept in memory only.
/// <para>Any thread may ask. Different tables are made at the same time, on the workers that <see cref="DuelTableSampler"/> shares among them
/// all; the same one is made once, and whoever else asks for it waits.</para>
/// </summary>
public sealed class DuelTables
{
    readonly ConcurrentDictionary<string, DuelTable> _tables = new();
    /// <summary>What <see cref="GetFront"/> has made of tables that nobody has needed whole yet.</summary>
    readonly ConcurrentDictionary<string, DuelFront> _fronts = new();
    /// <summary>By key: what is being made now. A task ends when its maker is done, whether it has made anything or not.</summary>
    readonly ConcurrentDictionary<string, Task> _making = new();

    /// <summary>Whole tables.</summary>
    public int Count => _tables.Count;

    /// <summary>Puts back a table that a saved battle used, so that it goes on with the very same one.</summary>
    public void Add(DuelTable table) => _tables[table.Key] = table;

    /// <summary>
    /// The table of the attacker's round (that of its first gun) against the defender, or null when the attacker has no gun.
    /// </summary>
    public DuelTable? Get(GroundDesignBlueprint attacker, GroundDesignBlueprint defender, ModDataStore data, DuelTableSampler sampler,
        CancellationToken cancel = default)
        => GroundSceneBuilder.RoundOf(attacker, data) is { } round ? Get(round, defender, sampler, cancel) : null;

    /// <summary>The whole table of a round against the defender, sampled now when it is new. Cells that <see cref="GetFront"/> has made are not made again.</summary>
    public DuelTable Get(GroundRoundBlueprint round, GroundDesignBlueprint defender, DuelTableSampler sampler, CancellationToken cancel = default)
    {
        var target = sampler.TargetOf(defender);
        string key = sampler.KeyOf(round, target);
        return Once(key, () => _tables.GetValueOrDefault(key), () =>
        {
            var table = _tables.GetOrAdd(key, sampler.Build(round, target, key, _fronts.GetValueOrDefault(key), cancel));
            _fronts.TryRemove(key, out _);
            return table;
        }, cancel);
    }

    /// <summary>Only what the round does from ahead to a defender in the open: from the whole table when there is one, else just those cells are sampled.</summary>
    internal DuelFront GetFront(GroundRoundBlueprint round, GroundDesignBlueprint defender, DuelTableSampler sampler, CancellationToken cancel = default)
    {
        var target = sampler.TargetOf(defender);
        string key = sampler.KeyOf(round, target);
        return Once(key, () => _tables.TryGetValue(key, out var table) ? DuelFront.Of(table) : _fronts.GetValueOrDefault(key),
            () => _fronts[key] = sampler.BuildFront(round, target, key, cancel), cancel);
    }

    /// <summary>What is known under a key, or else what <paramref name="make"/> gives. When another thread's making of it fails or is cancelled, this one makes it.</summary>
    T Once<T>(string key, Func<T?> known, Func<T> make, CancellationToken cancel) where T : class
    {
        while (true)
        {
            if (known() is { } found)
                return found;
            var done = new TaskCompletionSource();
            var making = _making.GetOrAdd(key, done.Task);
            if (making != done.Task)
            {
                making.Wait(cancel);
                continue;
            }
            try
            {
                // Another may have finished it since the look above.
                return known() ?? make();
            }
            finally
            {
                _making.TryRemove(key, out _);
                done.SetResult();
            }
        }
    }
}
