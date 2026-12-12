using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using GameEngine.Engine.Orders;
using Pulsar4X.Extensions;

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

    /// <summary>The engines this game can use: "simple" and the plugin engines found by <see cref="DamageEnginePluginLoader.Shared"/>.</summary>
    public DamageEngineRegistry Registry { get; } = CreateRegistry();

    /// <summary>What the plugin search skipped or failed on (see <see cref="DamagePluginLoadReport.Messages"/>). Not saved.</summary>
    public IReadOnlyList<string> PluginMessages => DamageEnginePluginLoader.Shared.Messages;

    static DamageEngineRegistry CreateRegistry()
    {
        var registry = new DamageEngineRegistry();
        DamageEnginePluginLoader.Shared.RegisterInto(registry);
        return registry;
    }

    /// <summary>Recent hits a player could see, for the Hit Replay viewer. Not saved.</summary>
    public DamageReplayStore Replays { get; } = new();

    /// <summary>Engine messages (fallbacks, failures). Not saved.</summary>
    public event Action<string>? Log;

    public DamageService(Game game)
    {
        _game = game;
    }

    /// <summary>The generic option key that carries an explicit damage thread count to engines ("1".."N"). Absent for Auto.</summary>
    public const string ThreadsOptionKey = "threads";

    /// <summary>
    /// Threads handed to damage engines for the <see cref="GameSettings.DamageEngineThreads"/> setting:
    /// 1 when <paramref name="enforceSingleThread"/> is set; the configured count (at least 1, at most
    /// <see cref="Environment.ProcessorCount"/>) when it is above 0; otherwise 0, meaning Auto (the engine's own default).
    /// </summary>
    public static int ResolveEffectiveThreads(int configuredThreads, bool enforceSingleThread)
    {
        if (enforceSingleThread)
            return 1;
        if (configuredThreads > 0)
            return Math.Clamp(configuredThreads, 1, Math.Max(1, Environment.ProcessorCount));
        return 0;
    }

    /// <summary>
    /// The engine context for the current settings. <see cref="DamageEngineContext.ThreadCount"/> is the effective
    /// count, or 0 for Auto. An explicit count (or 1 forced by single-thread mode) is also written as the generic
    /// option "threads"; for Auto it is left out unless single-thread mode is off and the settings already carry one.
    /// </summary>
    internal DamageEngineContext BuildContext()
    {
        var settings = _game.Settings;
        int threads = ResolveEffectiveThreads(settings.DamageEngineThreads, settings.EnforceSingleThread);
        var options = new Dictionary<string, string>(settings.DamageEngineOptions);
        if (threads > 0)
            options[ThreadsOptionKey] = threads.ToString(System.Globalization.CultureInfo.InvariantCulture);
        else if (settings.EnforceSingleThread)
            options.Remove(ThreadsOptionKey);
        return new(options, threads, m => Log?.Invoke(m));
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
        string id = string.IsNullOrEmpty(settings.DamageEngineId) ? DamageEngineRegistry.DefaultEngineId : settings.DamageEngineId;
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

    /// <summary>
    /// True when a hit on <paramref name="target"/> goes into <see cref="Replays"/>: a player faction owns it or holds a sensor
    /// contact on it, or <see cref="DamageReplayStore.CaptureAll"/> is on.
    /// </summary>
    public bool ShouldCaptureReplay(Entity target)
    {
        if (Replays.CaptureAll)
            return true;
        var players = PlayerFactionIds();
        if (players.Contains(target.FactionOwnerID))
            return true;
        foreach (int faction in players)
            if (target.Manager.HasSensorContact(faction, target.Id))
                return true;
        return false;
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
    /// applies the result. A ship with no components takes no damage. The ship's log gets one line for the batch, naming
    /// <paramref name="source"/> (what hit it, e.g. "Railgun"; read from the hits when null) and linking the hit's replay
    /// when one was captured.
    /// <para>When the selected engine handles every hit, it gets the whole batch in one call; when it handles none, the
    /// simple engine does. When it handles some (e.g. a kinetic-only engine and a missile burst of body, blast and
    /// fragments), the batch is split into contiguous runs of hits it supports and hits it does not: each supported run
    /// goes to the selected engine, each unsupported run to the simple engine, in batch order. Each run is applied before
    /// the next is resolved, so the next run starts from the health the earlier hits left, and the runs' results and
    /// replays are merged into one result, one application and one replay record.</para>
    /// </summary>
    public DamageApplication ResolveAndApply(Entity ship, IReadOnlyList<DamageEvent> events, Entity? attacker = null, string? source = null)
    {
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var instances) || instances.AllComponents.Count == 0 || events.Count == 0)
            return new DamageApplication(DamageResult.Empty(SimpleDamageEngine.EngineId), 0, 0, 0, false);

        var scene = ShipSceneBuilder.Build(ship);
        ulong seed = unchecked((ulong)ship.Manager.RNG.NextInt64());
        var batch = new DamageBatch(ship.Id.ToString(), seed, events, ship.StarSysDateTime);

        // A hit worth replaying asks the engine for its full replay; an engine without the Replay cap ignores it.
        bool capture = ShouldCaptureReplay(ship);
        var budget = capture ? new DamageBudget(Replay: new ReplayBudget(ReplayDetail.Full)) : DamageBudget.Unlimited;
        var before = capture ? instances.BySlot.ToDictionary(kv => kv.Key, kv => (kv.Value.GetName(), kv.Value.HealthPercent)) : null;
        string targetName = capture ? ship.GetOwnersName() : "";
        int targetFaction = ship.FactionOwnerID;

        var engine = EngineFor(EngineIdFor(ship, attacker));
        var needed = events.Aggregate(DamageCaps.None, (caps, e) => caps | e.RequiredCap);
        DamageResult? result = null;
        DamageApplication? split = null;
        if (engine.Info.Has(needed))
            result = TryResolve(engine, ship, scene, batch, budget);
        else if (engine.Info.Id != SimpleDamageEngine.EngineId && events.Any(e => engine.Info.Has(e.RequiredCap)))
            split = ResolveSplit(engine, ship, scene, batch, budget);
        else
            Log?.Invoke($"Damage engine '{engine.Info.Id}' lacks {needed & ~engine.Info.Caps}, using simple.");

        DamageApplication applied;
        if (split != null)
        {
            applied = split;
        }
        else
        {
            if (result == null || (result.Status == DamageStatus.Failed && engine.Info.Id != SimpleDamageEngine.EngineId))
            {
                engine = EngineFor(SimpleDamageEngine.EngineId);
                result = TryResolve(engine, ship, scene, batch, budget) ?? DamageResult.Empty(SimpleDamageEngine.EngineId, DamageStatus.Failed);
            }
            applied = DamageResultApplier.Apply(ship, result);
        }
        long replay = -1;
        if (before != null)
            replay = Record(ship, targetName, targetFaction, scene, batch, applied, before);
        ShipCombatLog.NoteHitTaken(ship, attacker, source ?? ShipCombatLog.SourceOf(events), events.Count, applied, replay, batch.GameTime);
        return applied;
    }

    /// <summary>One contiguous run of a split batch, and what resolving it gave.</summary>
    sealed class SplitRun
    {
        public required bool Supported;
        public required List<DamageEvent> Events;
        public required int FirstIndex;
        public string EngineId = SimpleDamageEngine.EngineId;
        public DamageResult? Result;
        public DamageApplication? Applied;
    }

    /// <summary>Replay seconds left between one run's replay and the next in a merged replay.</summary>
    const double ReplayRunGapS = 0.001;

    /// <summary>
    /// Resolves a mixed <paramref name="batch"/> in contiguous runs (see <see cref="ResolveAndApply"/>) and returns the
    /// merged application. Each run is applied as soon as it resolves. A supported run whose engine throws, times out or
    /// fails is redone by the simple engine, as a whole batch would be. Stops early when the ship is destroyed.
    /// </summary>
    DamageApplication ResolveSplit(IDamageEngine selected, Entity ship, ShipScene scene, DamageBatch batch, DamageBudget budget)
    {
        var events = batch.Events;
        var runs = new List<SplitRun>();
        for (int i = 0; i < events.Count; i++)
        {
            bool supported = selected.Info.Has(events[i].RequiredCap);
            if (runs.Count == 0 || runs[^1].Supported != supported)
                runs.Add(new SplitRun { Supported = supported, Events = new List<DamageEvent>(), FirstIndex = i });
            runs[^1].Events.Add(events[i]);
        }

        var unsupportedEvents = runs.Where(r => !r.Supported).SelectMany(r => r.Events).ToList();
        var lacking = unsupportedEvents.Aggregate(DamageCaps.None, (caps, e) => caps | e.RequiredCap) & ~selected.Info.Caps;
        Log?.Invoke($"Damage engine '{selected.Info.Id}' lacks {lacking}: {unsupportedEvents.Count} of {events.Count} hits use simple, the rest '{selected.Info.Id}'.");

        var startHealth = ship.GetDataBlob<ComponentInstancesDB>().BySlot.ToDictionary(kv => kv.Key, kv => kv.Value.HealthPercent);
        var simple = EngineFor(SimpleDamageEngine.EngineId);
        var runScene = scene;
        foreach (var run in runs)
        {
            if (!ship.IsValid || !ship.TryGetDataBlob<ComponentInstancesDB>(out var parts) || parts.AllComponents.Count == 0)
                break;
            var runBatch = batch with { Events = run.Events, Seed = RunSeed(batch.Seed, run.FirstIndex) };

            var engine = run.Supported ? selected : simple;
            var result = TryResolve(engine, ship, runScene, runBatch, budget);
            if (engine != simple && (result == null || result.Status == DamageStatus.Failed))
            {
                engine = simple;
                result = TryResolve(simple, ship, runScene, runBatch, budget);
            }
            run.EngineId = engine.Info.Id;
            run.Result = result ?? DamageResult.Empty(engine.Info.Id, DamageStatus.Failed);
            run.Applied = DamageResultApplier.Apply(ship, run.Result);
            if (run.Applied.ShipDestroyed)
                break;
            // A slot this run destroyed is gone: the next run gets a scene without it.
            if (run.Applied.ComponentsDestroyed > 0 && ship.IsValid)
                runScene = ShipSceneBuilder.Build(ship);
        }
        return Merge(runs, ship, startHealth);
    }

    /// <summary>A seed for the run starting at <paramref name="firstIndex"/>, derived from the batch seed.</summary>
    static ulong RunSeed(ulong seed, int firstIndex)
        => firstIndex == 0 ? seed : unchecked(seed + 0x9E3779B97F4A7C15UL * (ulong)firstIndex);

    /// <summary>
    /// Joins the runs' results into one <see cref="DamageResult"/> and one <see cref="DamageApplication"/>. A slot's
    /// change runs from its health before the first run that touched it to its health after the last; breaches, debris,
    /// overlays and replay moments, frames and tracks are joined in run order, each later run's replay times moved on past
    /// the earlier runs'. Impulses and energy reports add up. The engine id names every engine used, in order (e.g.
    /// "sandsim+simple"). Component counts compare the ship's health before the first run (<paramref name="startHealth"/>)
    /// with after the last, so a part hit by several runs counts once.
    /// </summary>
    static DamageApplication Merge(List<SplitRun> runs, Entity ship, Dictionary<string, float> startHealth)
    {
        var done = runs.Where(r => r.Result != null).ToList();
        string engineId = string.Join("+", done.Select(r => r.EngineId).Distinct());

        var statuses = done.Select(r => r.Result!.Status).ToList();
        DamageStatus status =
            statuses.Count == 0 ? DamageStatus.Completed
            : statuses.All(s => s == DamageStatus.Completed) ? DamageStatus.Completed
            : statuses.All(s => s == DamageStatus.Failed) ? DamageStatus.Failed
            : statuses.Any(s => s is DamageStatus.Completed or DamageStatus.Partial) ? DamageStatus.Partial
            : statuses.Contains(DamageStatus.Cancelled) ? DamageStatus.Cancelled
            : DamageStatus.Failed;

        var components = new Dictionary<string, ComponentDamage>();
        var order = new List<string>();
        var breaches = new List<Breach>();
        var debris = new List<DebrisBody>();
        var overlays = new List<IDamageOverlay>();
        var moments = new List<ReplayMoment>();
        var keyframes = new List<ReplayKeyframe>();
        var frames = new List<ReplayFrame>();
        var tracks = new List<ReplayTrack>();
        bool anyReplay = false;
        ShipImpulse? impulse = null;
        EnergyReport? energy = null;
        var messages = new List<string>();
        double replayOffset = 0;
        int disabled = 0;

        foreach (var run in done)
        {
            var result = run.Result!;
            if (result.Status is DamageStatus.Cancelled or DamageStatus.Failed)
                continue;
            foreach (var change in result.Components)
            {
                if (components.TryGetValue(change.SlotId, out var earlier))
                    components[change.SlotId] = change with { PriorHealth = earlier.PriorHealth, Destroyed = earlier.Destroyed || change.Destroyed };
                else
                {
                    components[change.SlotId] = change;
                    order.Add(change.SlotId);
                }
            }
            breaches.AddRange(result.Breaches);
            debris.AddRange(result.Debris);
            if (result.Overlays != null)
                overlays.AddRange(result.Overlays);
            if (result.Impulse is { } imp)
                impulse = impulse == null ? imp : new ShipImpulse(impulse.LinearNs + imp.LinearNs, impulse.AngularNms + imp.AngularNms);
            if (result.Energy is { } en)
                energy = energy == null ? en : new EnergyReport(
                    energy.DeliveredJ + en.DeliveredJ, energy.ReflectedJ + en.ReflectedJ,
                    energy.AbsorbedByArmorJ + en.AbsorbedByArmorJ, energy.AbsorbedByComponentsJ + en.AbsorbedByComponentsJ,
                    energy.EscapedJ + en.EscapedJ);
            if (!string.IsNullOrEmpty(result.Message))
                messages.Add($"{run.EngineId}: {result.Message}");
            disabled += run.Applied?.ComponentsDisabled ?? 0;

            if (result.Replay is { } replay)
            {
                anyReplay = true;
                double offset = replayOffset;
                string prefix = $"{run.EngineId}@{run.FirstIndex}:";
                moments.AddRange(replay.Moments.Select(m => offset > 0 ? m with { TimeS = m.TimeS + offset } : m));
                keyframes.AddRange(replay.Keyframes.Select(k => offset > 0 ? k with { TimeS = k.TimeS + offset } : k));
                frames.AddRange(replay.Frames.Select(f => offset > 0 ? f with { TimeS = f.TimeS + offset } : f));
                tracks.AddRange(replay.Tracks.Select(t => t with { TrackId = prefix + t.TrackId, TimesS = offset > 0 ? t.TimesS.Select(x => x + offset).ToList() : t.TimesS }));
                double end = 0;
                foreach (var m in replay.Moments) end = Math.Max(end, m.TimeS);
                foreach (var k in replay.Keyframes) end = Math.Max(end, k.TimeS);
                foreach (var f in replay.Frames) end = Math.Max(end, f.TimeS);
                foreach (var t in replay.Tracks) foreach (var x in t.TimesS) end = Math.Max(end, x);
                replayOffset = offset + end + ReplayRunGapS;
            }
        }

        var merged = new DamageResult(status, engineId, order.Select(sl => components[sl]).ToList(), breaches, debris, impulse, energy,
            anyReplay ? new DamageReplay(moments, keyframes, frames, tracks) : null,
            overlays.Count > 0 ? overlays : null,
            messages.Count > 0 ? string.Join("; ", messages) : null);

        bool shipGone = done.Any(r => r.Applied?.ShipDestroyed == true) || !ship.IsValid;
        var after = !shipGone && ship.TryGetDataBlob<ComponentInstancesDB>(out var parts) ? parts.BySlot : null;
        int damaged = 0, destroyed = 0;
        foreach (var slot in startHealth.Keys)
        {
            bool gone = after == null || !after.ContainsKey(slot);
            if (gone)
                destroyed++;
            if (gone || after![slot].HealthPercent < startHealth[slot])
                damaged++;
        }
        return new DamageApplication(merged, damaged, disabled, destroyed, shipGone);
    }

    /// <summary>
    /// Adds the resolved hit to <see cref="Replays"/> and returns its sequence. A slot the ship no longer has after the hit
    /// was destroyed.
    /// </summary>
    long Record(Entity ship, string targetName, int targetFaction, ShipScene scene, DamageBatch batch, DamageApplication applied,
        Dictionary<string, (string Name, float Health)> before)
    {
        var after = !applied.ShipDestroyed && ship.IsValid && ship.TryGetDataBlob<ComponentInstancesDB>(out var parts) ? parts.BySlot : null;
        var slots = before.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv =>
        {
            if (after != null && after.TryGetValue(kv.Key, out var now))
                return new DamageReplaySlot(kv.Key, kv.Value.Name, kv.Value.Health, now.HealthPercent, false);
            return new DamageReplaySlot(kv.Key, kv.Value.Name, kv.Value.Health, 0f, true);
        }).ToList();
        var result = applied.Result;
        return Replays.Add(new DamageReplayRecord(0, batch.GameTime, ship.Id, targetName, targetFaction, result.EngineId, result.Status, result.Message,
            DamageReplayRecord.SnapshotOf(scene), batch.Events.Select(DamageReplayRecord.ImpactOf).ToList(), result.Replay, slots,
            applied.ComponentsDamaged, applied.ComponentsDestroyed, applied.ShipDestroyed)).Sequence;
    }

    /// <summary>Resolves on <paramref name="engine"/>, saving its blob if it keeps one. Null when the engine threw or timed out.</summary>
    DamageResult? TryResolve(IDamageEngine engine, Entity ship, ShipScene scene, DamageBatch batch, DamageBudget budget)
    {
        try
        {
            using var prepared = engine.PrepareScene(scene, PriorState(ship, scene, engine.Info));
            DamageResult result;
            if (engine.Info.Has(DamageCaps.Deferred))
            {
                // The game clock waits: this runs inside the tick, so the tick does not end until the engine answers.
                var timeout = BuildContext().WatchdogTimeout ?? DefaultWatchdog;
                using var cancel = new CancellationTokenSource(timeout);
                var task = engine.ResolveAsync(prepared, batch, budget, cancel.Token);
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
                result = engine.Resolve(prepared, batch, budget);
            }
            else
            {
                lock (engine)
                    result = engine.Resolve(prepared, batch, budget);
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

    /// <summary>The ship's health by slot (components, and the armour plates "armor.*" of <paramref name="scene"/>), with the engine's own blob when it wrote one for this scene.</summary>
    static ShipDamageState PriorState(Entity ship, ShipScene scene, DamageEngineInfo info)
    {
        var health = ship.TryGetDataBlob<ComponentInstancesDB>(out var parts)
            ? parts.BySlot.ToDictionary(kv => kv.Key, kv => kv.Value.HealthPercent)
            : new Dictionary<string, float>();
        // The armour plates too, whole unless the ship holds damage for them, so engines report plate damage and a hole stays open.
        foreach (var block in scene.Slices.SelectMany(sl => sl.Blocks))
            if (block.Contents == BlockContents.Armor && !health.ContainsKey(block.SlotId))
                health[block.SlotId] = ShipArmor.GetArmorPlateHealth(ship, block.SlotId);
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
                engine = Registry.Create(id, BuildContext());
                _engines[id] = engine;
            }
            return engine;
        }
    }

}
