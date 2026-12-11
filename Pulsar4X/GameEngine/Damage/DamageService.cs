using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;

namespace Pulsar4X.Damage;

/// <summary>
/// The game's way into damage (<see cref="Game.Damage"/>): picks the engine for a fight, builds the ship's scene and
/// prior state, resolves the hits and applies the result. An engine that fails, times out or cannot handle a hit is
/// replaced by the simple engine for that batch.
/// </summary>
public sealed class DamageService
{
    /// <summary>A deferred engine is cancelled after this long when its context sets no watchdog.</summary>
    public static readonly TimeSpan DefaultWatchdog = TimeSpan.FromSeconds(30);

    readonly Game _game;
    readonly object _lock = new();
    readonly Dictionary<string, IDamageEngine> _engines = new();

    public DamageEngineRegistry Registry { get; } = new();

    /// <summary>Engine messages (fallbacks, failures). Not saved.</summary>
    public event Action<string>? Log;

    public DamageService(Game game)
    {
        _game = game;
    }

    /// <summary>Drops created engines so the next hit makes them again from the current settings and registry.</summary>
    public void ResetEngines()
    {
        lock (_lock)
            _engines.Clear();
    }

    /// <summary>The engine id a hit on <paramref name="target"/> by <paramref name="attacker"/> uses.</summary>
    public string EngineIdFor(Entity target, Entity? attacker)
    {
        var settings = _game.Settings;
        string id = string.IsNullOrEmpty(settings.DamageEngineId) ? SimpleDamageEngine.EngineId : settings.DamageEngineId;
        if (id != SimpleDamageEngine.EngineId && settings.UseSimpleForOutOfViewNpcCombat && IsOutOfPlayerView(target, attacker))
            return SimpleDamageEngine.EngineId;
        return id;
    }

    /// <summary>
    /// True when no player faction owns either side and none has a sensor contact on either in the target's system.
    /// Game state only: what a player's sensors hold, never where a UI camera looks.
    /// </summary>
    public bool IsOutOfPlayerView(Entity target, Entity? attacker)
    {
        var players = PlayerFactionIds();
        foreach (var side in new[] { target, attacker })
        {
            if (side == null || !side.IsValid)
                continue;
            if (players.Contains(side.FactionOwnerID))
                return false;
            foreach (int faction in players)
                if (target.Manager.HasSensorContact(faction, side.Id))
                    return false;
        }
        return true;
    }

    /// <summary>Factions a player (not the space master) controls, plus the local human faction.</summary>
    HashSet<int> PlayerFactionIds()
    {
        var ids = new HashSet<int>();
        foreach (var player in _game.Players)
            if (player != _game.SpaceMaster)
                ids.UnionWith(player.AccessRoles.Keys);
        if (_game.LocalHumanFactionId >= 0)
            ids.Add(_game.LocalHumanFactionId);
        if (_game.GameMasterFaction != null)
            ids.Remove(_game.GameMasterFaction.Id);
        return ids;
    }

    /// <summary>
    /// Resolves <paramref name="events"/> (ship frame, see <see cref="ShipFacing"/>) on <paramref name="ship"/> and
    /// applies the result. A ship with no components takes no damage.
    /// </summary>
    public DamageApplication ResolveAndApply(Entity ship, IReadOnlyList<DamageEvent> events, Entity? attacker = null)
    {
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var instances) || instances.AllComponents.Count == 0 || events.Count == 0)
            return new DamageApplication(DamageResult.Empty(SimpleDamageEngine.EngineId), 0, 0, 0, false);

        var scene = ShipSceneBuilder.Build(ship);
        ulong seed = unchecked((ulong)ship.Manager.RNG.NextInt64());
        var batch = new DamageBatch(ship.Id.ToString(), seed, events, ship.StarSysDateTime);

        var engine = EngineFor(EngineIdFor(ship, attacker));
        var needed = events.Aggregate(DamageCaps.None, (caps, e) => caps | e.RequiredCap);
        DamageResult? result = null;
        if (engine.Info.Has(needed))
            result = TryResolve(engine, ship, scene, batch);
        else
            Log?.Invoke($"Damage engine '{engine.Info.Id}' lacks {needed & ~engine.Info.Caps}, using simple.");

        if (result == null || result.Status == DamageStatus.Failed)
        {
            if (engine.Info.Id == SimpleDamageEngine.EngineId && result != null)
                return DamageResultApplier.Apply(ship, result);
            engine = EngineFor(SimpleDamageEngine.EngineId);
            result = TryResolve(engine, ship, scene, batch) ?? DamageResult.Empty(SimpleDamageEngine.EngineId, DamageStatus.Failed);
        }
        return DamageResultApplier.Apply(ship, result);
    }

    /// <summary>Resolves on <paramref name="engine"/>, saving its blob if it keeps one. Null when the engine threw or timed out.</summary>
    DamageResult? TryResolve(IDamageEngine engine, Entity ship, ShipScene scene, DamageBatch batch)
    {
        try
        {
            using var prepared = engine.PrepareScene(scene, PriorState(ship, scene, engine.Info));
            DamageResult result;
            if (engine.Info.Has(DamageCaps.Deferred))
            {
                // The game clock waits: this runs inside the tick, so the tick does not end until the engine answers.
                var timeout = Context().WatchdogTimeout ?? DefaultWatchdog;
                using var cancel = new CancellationTokenSource(timeout);
                var task = engine.ResolveAsync(prepared, batch, DamageBudget.Unlimited, cancel.Token);
                if (!task.Wait(timeout))
                {
                    cancel.Cancel();
                    Log?.Invoke($"Damage engine '{engine.Info.Id}' timed out after {timeout}.");
                    return null;
                }
                result = task.Result;
            }
            else if (engine.Info.Has(DamageCaps.ThreadSafe))
            {
                result = engine.Resolve(prepared, batch, DamageBudget.Unlimited);
            }
            else
            {
                lock (engine)
                    result = engine.Resolve(prepared, batch, DamageBudget.Unlimited);
            }

            if (result.Status is DamageStatus.Completed or DamageStatus.Partial)
                SaveState(ship, engine, prepared);
            return result;
        }
        catch (Exception e)
        {
            Log?.Invoke($"Damage engine '{engine.Info.Id}' failed: {e.GetBaseException().Message}");
            return null;
        }
    }

    /// <summary>The ship's health by slot, with the engine's own blob when it wrote one for this scene.</summary>
    static ShipDamageState PriorState(Entity ship, ShipScene scene, DamageEngineInfo info)
    {
        var health = ship.TryGetDataBlob<ComponentInstancesDB>(out var parts)
            ? parts.BySlot.ToDictionary(kv => kv.Key, kv => kv.Value.HealthPercent)
            : new Dictionary<string, float>();
        if (ship.TryGetDataBlob<ShipDamageStateDB>(out var saved))
        {
            var state = new ShipDamageState(saved.EngineId, saved.EngineVersion, saved.SceneHash, saved.EngineId, health, saved.EngineBlob, saved.BlobSchema);
            if (state.BlobMatches(info, scene.SceneHash, saved.BlobSchema))
                return state;
        }
        return new ShipDamageState(info.Id, info.Version, scene.SceneHash, info.Id, health, null, 0);
    }

    /// <summary>Keeps the engine's blob, or drops a stale one another engine wrote.</summary>
    static void SaveState(Entity ship, IDamageEngine engine, IDamageScene prepared)
    {
        var state = engine.Info.Has(DamageCaps.StateBlob) ? engine.CaptureState(prepared) : null;
        if (state?.EngineBlob != null)
        {
            ship.SetDataBlob(new ShipDamageStateDB
            {
                EngineId = state.EngineId,
                EngineVersion = state.EngineVersion,
                SceneHash = state.SceneHash,
                EngineBlob = state.EngineBlob,
                BlobSchema = state.BlobSchema,
            });
        }
        else if (ship.HasDataBlob<ShipDamageStateDB>())
        {
            ship.RemoveDataBlob<ShipDamageStateDB>();
        }
    }

    IDamageEngine EngineFor(string id)
    {
        lock (_lock)
        {
            if (!_engines.TryGetValue(id, out var engine))
            {
                engine = Registry.Create(id, Context());
                _engines[id] = engine;
            }
            return engine;
        }
    }

    DamageEngineContext Context()
        => new(new Dictionary<string, string>(_game.Settings.DamageEngineOptions), 1, m => Log?.Invoke(m));
}
