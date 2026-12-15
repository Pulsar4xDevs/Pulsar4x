using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Damage;

/// <summary>
/// The damage engines a game can use, by id. "simple" is always registered; asking for an id that is not registered,
/// or whose factory fails, gives the simple engine instead.
/// </summary>
public sealed class DamageEngineRegistry
{
    readonly object _lock = new();
    readonly Dictionary<string, IDamageEngineFactory> _factories = new();

    public DamageEngineRegistry()
    {
        Register(new SimpleDamageEngineFactory());
    }

    /// <summary>
    /// The engine new games start with: "damagesim3d" when that plugin was loaded (<see cref="DamageEnginePluginLoader.Shared"/>),
    /// else "sandsim" when that one was, otherwise "simple". A game that saved its own choice keeps it.
    /// </summary>
    public static string DefaultEngineId =>
        DamageEnginePluginLoader.Shared.Plugins.Any(p => p.EngineId == DamageSim3DEngineId) ? DamageSim3DEngineId
        : DamageEnginePluginLoader.Shared.Plugins.Any(p => p.EngineId == SandSimEngineId) ? SandSimEngineId
        : SimpleDamageEngine.EngineId;

    /// <summary>The id of the DamageSim3D damage engine plugin.</summary>
    public const string DamageSim3DEngineId = "damagesim3d";

    /// <summary>The id of the SandSim damage engine plugin.</summary>
    public const string SandSimEngineId = "sandsim";

    /// <summary>Adds a factory, replacing one already registered under the same id.</summary>
    public void Register(IDamageEngineFactory factory)
    {
        lock (_lock)
            _factories[factory.Info.Id] = factory;
    }

    public bool TryGet(string id, out IDamageEngineFactory factory)
    {
        lock (_lock)
            return _factories.TryGetValue(id, out factory!);
    }

    public IReadOnlyList<DamageEngineInfo> Engines
    {
        get
        {
            lock (_lock)
                return _factories.Values.Select(f => f.Info).OrderBy(i => i.Id, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>
    /// An engine for <paramref name="id"/>, or the simple engine when the id is unknown or its factory throws (the
    /// reason goes to <see cref="DamageEngineContext.Log"/>).
    /// </summary>
    public IDamageEngine Create(string? id, DamageEngineContext context)
    {
        if (id != null && id != SimpleDamageEngine.EngineId && TryGet(id, out var factory))
        {
            try
            {
                return factory.Create(context);
            }
            catch (Exception e)
            {
                context.Log?.Invoke($"Damage engine '{id}' failed to start, using simple: {e.Message}");
            }
        }
        else if (id != null && id != SimpleDamageEngine.EngineId)
        {
            context.Log?.Invoke($"Damage engine '{id}' is not registered, using simple.");
        }
        TryGet(SimpleDamageEngine.EngineId, out var simple);
        return simple.Create(context);
    }
}
