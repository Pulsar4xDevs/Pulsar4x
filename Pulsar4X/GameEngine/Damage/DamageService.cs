using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using GameEngine.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Ships;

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
    /// <summary>The shared engines, by id and whether they were made with the gas and fire simulation off (<see cref="GasOffFor"/>).</summary>
    readonly Dictionary<(string Id, bool GasOff), IDamageEngine> _engines = new();
    /// <summary>Spare instances of engines that are not <see cref="DamageCaps.ThreadSafe"/>, one per parallel resolve (see <see cref="RentEngine"/>).</summary>
    readonly Dictionary<(string Id, bool GasOff), Stack<IDamageEngine>> _idle = new();
    /// <summary>Bumped whenever the created engines are dropped, so an engine rented before then is not given back.</summary>
    int _generation;
    /// <summary>The threads per hit the created engines were made with.</summary>
    int _engineThreads = -1;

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

    /// <summary>The generic option key that carries the damage thread count per hit to engines ("1".."N").</summary>
    public const string ThreadsOptionKey = "threads";

    /// <summary>
    /// This machine's auto-tuned damage profile (<see cref="DamageEngineAutoTuner"/>), or null when it has none. Machine wide,
    /// never saved in a game: the client loads it from its settings folder at start and replaces it after a new benchmark.
    /// Auto settings use it only when its <see cref="DamageTuningProfile.MachineFingerprint"/> is this machine's.
    /// </summary>
    public static DamageTuningProfile? MachineProfile { get; set; }

    /// <summary>
    /// Threads handed to damage engines for one hit, for the <see cref="GameSettings.DamageEngineThreads"/> setting:
    /// 1 when <paramref name="enforceSingleThread"/> is set; the configured count (at least 1, at most
    /// <see cref="Environment.ProcessorCount"/>) when it is above 0; for Auto (0), the <paramref name="profile"/>'s
    /// <see cref="DamageTuningProfile.ThreadsPerHit"/> when it was measured on this machine, else 1. Never 0: an engine
    /// left to its own default takes every core, which is several times slower on a ship-sized grid.
    /// </summary>
    public static int ResolveEffectiveThreads(int configuredThreads, bool enforceSingleThread, DamageTuningProfile? profile)
    {
        int cores = Math.Max(1, Environment.ProcessorCount);
        if (enforceSingleThread)
            return 1;
        if (configuredThreads > 0)
            return Math.Clamp(configuredThreads, 1, cores);
        if (profile != null && profile.MatchesThisMachine() && profile.ThreadsPerHit > 0)
            return Math.Clamp(profile.ThreadsPerHit, 1, cores);
        return 1;
    }

    /// <summary>
    /// How many ships' hits one step may resolve at once, for the <see cref="GameSettings.MaxConcurrentShipResolves"/> setting:
    /// 1 when <paramref name="enforceSingleThread"/> is set; the configured count (at least 1, at most
    /// <see cref="Environment.ProcessorCount"/>) when it is above 0; for Auto (0), the <paramref name="profile"/>'s
    /// <see cref="DamageTuningProfile.MaxConcurrentShips"/> when it was measured on this machine, else half the processors, 1 to 6.
    /// </summary>
    public static int ResolveConcurrentShips(int configuredShips, bool enforceSingleThread, DamageTuningProfile? profile)
    {
        int cores = Math.Max(1, Environment.ProcessorCount);
        if (enforceSingleThread)
            return 1;
        if (configuredShips > 0)
            return Math.Clamp(configuredShips, 1, cores);
        if (profile != null && profile.MatchesThisMachine() && profile.MaxConcurrentShips > 0)
            return Math.Clamp(profile.MaxConcurrentShips, 1, cores);
        return Math.Clamp(cores / 2, 1, 6);
    }

    /// <summary>The DamageSim3D option key that turns its gas and fire simulation on or off ("true"/"false").</summary>
    public const string GasOptionKey = "ds3d.gas";

    /// <summary>
    /// The engine context for the current settings. <see cref="DamageEngineContext.ThreadCount"/> is the effective
    /// threads per hit (<see cref="ResolveEffectiveThreads"/>, at least 1), also written as the generic option "threads".
    /// <paramref name="gasOff"/> sets <see cref="GasOptionKey"/> to "false" (see <see cref="GasOffFor"/>).
    /// </summary>
    internal DamageEngineContext BuildContext(bool gasOff = false)
    {
        var settings = _game.Settings;
        int threads = ResolveEffectiveThreads(settings.DamageEngineThreads, settings.EnforceSingleThread, MachineProfile);
        var options = new Dictionary<string, string>(settings.DamageEngineOptions);
        options[ThreadsOptionKey] = threads.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (gasOff)
            options[GasOptionKey] = "false";
        return new(options, threads, m => Log?.Invoke(m));
    }

    /// <summary>Drops created engines so the next hit makes them again from the current settings and registry.</summary>
    public void ResetEngines()
    {
        lock (_lock)
        {
            _engines.Clear();
            _idle.Clear();
            _generation++;
        }
    }

    /// <summary>The engine id a hit on <paramref name="target"/> by <paramref name="attacker"/> uses.</summary>
    public string EngineIdFor(Entity target, Entity? attacker)
    {
        var settings = _game.Settings;
        string id = DamageEngineRegistry.ShipEngineId(settings.DamageEngineId);
        if (id != SimpleDamageEngine.EngineId && settings.UseSimpleForOutOfViewNpcCombat && IsOutOfPlayerView(target, attacker))
            return SimpleDamageEngine.EngineId;
        return id;
    }

    /// <summary>
    /// True when a hit on <paramref name="target"/> by <paramref name="attacker"/> runs its engine with the gas and fire
    /// simulation off: <see cref="GameSettings.GasAndFireInNpcOnlyCombat"/> is false and no player faction owns either side.
    /// Otherwise the engine options are used as configured. Ownership only: a player's sensor contact does not count.
    /// </summary>
    public bool GasOffFor(Entity target, Entity? attacker)
    {
        if (_game.Settings.GasAndFireInNpcOnlyCombat)
            return false;
        var players = PlayerFactionIds();
        foreach (var side in new[] { target, attacker })
            if (side != null && side.IsValid && players.Contains(side.FactionOwnerID))
                return false;
        return true;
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

    /// <summary>Factions a player (not the space master) controls, plus the human factions (the local one and, multiplayer, the others).</summary>
    HashSet<int> PlayerFactionIds()
    {
        var ids = new HashSet<int>();
        foreach (var player in _game.Players)
            if (player != _game.SpaceMaster)
                ids.UnionWith(player.AccessRoles.Keys);
        if (_game.LocalHumanFactionId >= 0)
            ids.Add(_game.LocalHumanFactionId);
        ids.UnionWith(_game.AdditionalHumanFactionIds);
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
        DamageApplication? applied = null;
        var queue = BeginQueue();
        queue.Add(ship, events, attacker, source, a => applied = a);
        queue.ResolveAll();
        return applied ?? new DamageApplication(DamageResult.Empty(SimpleDamageEngine.EngineId), 0, 0, 0, false);
    }

    /// <summary>
    /// Resolves hits on a scene that is not a ship's (a doom asteroid's impact site, the Earth impact slice). Nothing is
    /// applied to an entity: the caller keeps the health and reads <see cref="BodyDamageOutcome.Result"/>. The engine is
    /// <see cref="BodyDamageRequest.EngineId"/>, else the one the settings select; one that lacks a hit's caps, throws, times
    /// out or fails is replaced by the simple engine, as for a ship. A request that captures a replay goes into <see cref="Replays"/>.
    /// </summary>
    public BodyDamageOutcome ResolveBody(BodyDamageRequest request)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var settings = _game.Settings;
        string id = DamageEngineRegistry.ShipEngineId(request.EngineId ?? settings.DamageEngineId);
        var engine = EngineFor(id, request.GasOff);
        var batch = new DamageBatch(request.TargetId.ToString(), request.Seed, request.Events, request.GameTime);
        var budget = request.CaptureReplay ? new DamageBudget(Replay: new ReplayBudget(ReplayDetail.Full)) : DamageBudget.Unlimited;
        var timeout = BuildContext().WatchdogTimeout ?? DefaultWatchdog;
        var needed = request.Events.Aggregate(DamageCaps.None, (caps, e) => caps | e.RequiredCap);

        Resolved? outcome = null;
        // A body's scene built without the mod data gets Pulsar's material library here (the doom asteroid and Earth impact scenes bring their own).
        var scene = request.Scene.MaterialLibrary != null || _game.StartingGameData == null
            ? request.Scene
            : request.Scene with { MaterialLibrary = DamageMaterials.Library(_game.StartingGameData) };
        if (engine.Info.Has(needed))
            outcome = ResolveOn(engine, scene, BodyPrior(request, engine.Info), batch, budget, timeout);
        else
            Log?.Invoke($"Damage engine '{engine.Info.Id}' lacks {needed & ~engine.Info.Caps}, using simple.");
        if (outcome != null && outcome.Result == null)
            Log?.Invoke(outcome.Error ?? "Damage engine failed.");
        if ((outcome?.Result == null || outcome.Result.Status is DamageStatus.Failed or DamageStatus.Cancelled)
            && engine.Info.Id != SimpleDamageEngine.EngineId)
        {
            // DamageSim3D resolves ships only: a body's scene (an asteroid site, a ground cut) comes back Failed with its reason.
            if (outcome?.Result != null)
                Log?.Invoke($"Damage engine '{engine.Info.Id}' {outcome.Result.Status}: {outcome.Result.Message} Using simple.");
            engine = EngineFor(SimpleDamageEngine.EngineId);
            outcome = ResolveOn(engine, scene, BodyPrior(request, engine.Info), batch, budget, timeout);
        }
        var result = outcome?.Result ?? DamageResult.Empty(SimpleDamageEngine.EngineId, DamageStatus.Failed, outcome?.Error);

        long sequence = -1;
        if (request.CaptureReplay)
        {
            var after = result.Components.ToDictionary(c => c.SlotId);
            var slots = request.Scene.Slices.SelectMany(sl => sl.Blocks).Select(b => b.SlotId).Distinct().OrderBy(s => s, StringComparer.Ordinal)
                .Select(slot =>
                {
                    float before = request.Health.TryGetValue(slot, out float h) ? h : 1f;
                    bool changed = after.TryGetValue(slot, out var c);
                    return new DamageReplaySlot(slot, request.SlotName?.Invoke(slot) ?? slot, before, changed ? c!.NewHealth : before, changed && c!.Destroyed);
                }).ToList();
            var record = new DamageReplayRecord(0, request.GameTime, request.TargetId, request.TargetName, request.TargetFactionId,
                result.EngineId, result.Status, result.Message, DamageReplayRecord.SnapshotOf(request.Scene),
                request.Events.Select(DamageReplayRecord.ImpactOf).ToList(), DamageReplayRecord.WithZones(result.Replay, request.Scene), slots,
                slots.Count(s => s.HealthAfter < s.HealthBefore), slots.Count(s => s.Destroyed), false, request.Summary);
            if (request.DecorateReplay != null)
                record = request.DecorateReplay(record);
            sequence = Replays.Add(record).Sequence;
        }
        return new BodyDamageOutcome(result, outcome?.State, sequence, watch.Elapsed);
    }

    /// <summary>The request's health, with its saved engine blob when it was written by <paramref name="info"/> for this scene.</summary>
    static ShipDamageState BodyPrior(BodyDamageRequest request, DamageEngineInfo info)
    {
        var health = new Dictionary<string, float>(request.Health);
        if (request.Saved is { } saved && saved.BlobMatches(info, request.Scene.SceneHash, saved.BlobSchema))
            return saved with { HealthBySlot = health };
        return new ShipDamageState(info.Id, info.Version, request.Scene.SceneHash, info.Id, health, null, 0);
    }

    /// <summary>
    /// Brings a ship whose engine state changes with game time (<see cref="DamageCaps.ElapsedTime"/>: a fire still burning, a hull
    /// still venting) up to the ship's current time, and applies what that did to it. Pulsar calls this when the ship is looked at
    /// (each clock advance's ship push, in EngineGameServer), not on a regular tick: the engine catches up over the
    /// elapsed game time in one call, so how often it is called does not change the outcome. Does nothing unless the ship's saved
    /// state says it <see cref="ShipDamageStateDB.ChangesOverTime"/> and the selected engine wrote it. Damage it finds goes in the
    /// ship's log ("Fire aboard: 2 components damaged.", <see cref="ShipCombatLog.NoteFireDamage"/>). Returns the application, or
    /// null when nothing was resolved.
    /// </summary>
    public DamageApplication? BringUpToDate(Entity ship)
    {
        if (!ship.IsValid || !ship.TryGetDataBlob<ShipDamageStateDB>(out var saved) || !saved.ChangesOverTime
            || !ship.HasDataBlob<ShipInfoDB>() || !ship.TryGetDataBlob<ComponentInstancesDB>(out var instances) || instances.AllComponents.Count == 0)
            return null;
        var engine = EngineFor(EngineIdFor(ship, null));
        if (engine.Info.Id != saved.EngineId || !engine.Info.Has(DamageCaps.ElapsedTime))
            return null;
        var scene = ShipSceneBuilder.Build(ship);
        var batch = new DamageBatch(ship.Id.ToString(), 0, Array.Empty<DamageEvent>(), ship.StarSysDateTime);
        var result = TryResolve(engine, ship, scene, batch, DamageBudget.Unlimited);
        if (result == null || result.Status is DamageStatus.Failed or DamageStatus.Cancelled)
            return null;
        var applied = DamageResultApplier.Apply(ship, result);
        ShipCombatLog.NoteFireDamage(ship, applied, batch.GameTime);
        return applied;
    }

    /// <summary>Every ship of <paramref name="factionId"/> whose engine state changes with game time: <see cref="BringUpToDate"/>. Returns how many were resolved.</summary>
    public int BringUpToDate(int factionId)
    {
        int count = 0;
        foreach (var system in _game.Systems)
            foreach (var ship in system.GetAllEntitiesWithDataBlob<ShipDamageStateDB>().ToList())
                if (ship.FactionOwnerID == factionId && (ship.TryGetDataBlob<ShipDamageStateDB>(out var shipDamageStateDB) ? shipDamageStateDB : throw new KeyNotFoundException(nameof(ShipDamageStateDB))).ChangesOverTime && BringUpToDate(ship) != null)
                    count++;
        return count;
    }

    /// <summary>
    /// A new, empty <see cref="DamageQueue"/>: hits added to it are resolved and applied together by
    /// <see cref="DamageQueue.ResolveAll"/>, different ships at once. Use one per processor step, on the step's thread.
    /// </summary>
    public DamageQueue BeginQueue() => new(this);

    /// <summary>One ship's hits waiting in a <see cref="DamageQueue"/>, and what preparing and resolving them gave.</summary>
    internal sealed class QueuedHit
    {
        public required Entity Ship;
        public required IReadOnlyList<DamageEvent> Events;
        public required Entity? Attacker;
        public required string? Source;
        public required Action<DamageApplication>? OnApplied;
        public required ulong Seed;

        /// <summary>Past the step's detailed budget (<see cref="GameSettings.DetailedDamageHitsPerStep"/>): resolved by the simple engine.</summary>
        public bool OverBudget;

        // Set by Prepare, on the calling thread.
        public bool Gone;
        public ShipScene Scene = null!;
        public DamageBatch Batch = null!;
        public DamageBudget Budget = DamageBudget.Unlimited;
        public Dictionary<string, (string Name, float Health)>? Before;
        public string TargetName = "";
        public int TargetFaction;
        public IDamageEngine Engine = null!;
        /// <summary><see cref="Engine"/> was made with the gas and fire simulation off (<see cref="GasOffFor"/>).</summary>
        public bool GasOff;
        /// <summary>The selected engine handles every hit, so the batch can be resolved off the calling thread.</summary>
        public bool Whole;
        public ShipDamageState Prior = null!;

        // Set by the resolve, possibly on a worker thread.
        public Resolved? Outcome;
    }

    /// <summary>What one resolve gave: the result and the engine's state to save, or the error to log. No game state is touched making it.</summary>
    internal sealed record Resolved(DamageResult? Result, ShipDamageState? State, string? Error);

    /// <summary>
    /// Resolves and applies queued hits (see <see cref="DamageQueue.ResolveAll"/>). The hits go in rounds: each round takes
    /// the next hit of every ship, ships in entity id order. A round's scenes and prior states are built on the calling
    /// thread, the hits that one engine resolves whole are resolved at once (up to <see cref="ResolveConcurrentShips"/>, each
    /// on its own engine instance unless the engine is <see cref="DamageCaps.ThreadSafe"/>), and then each is applied,
    /// recorded and logged on the calling thread in the same order. A ship's next hit starts from what its last one left.
    /// Nothing depends on how many resolve at once: each hit's seed was drawn when it was queued.
    /// </summary>
    internal void ResolveQueued(List<QueuedHit> hits)
    {
        MarkOverBudget(hits);
        var ships = hits.GroupBy(h => h.Ship.Id).OrderBy(g => g.Key).Select(g => new Queue<QueuedHit>(g)).ToList();
        while (ships.Count > 0)
        {
            var round = ships.Select(q => q.Dequeue()).ToList();
            ships.RemoveAll(q => q.Count == 0);

            foreach (var hit in round)
                Prepare(hit);
            ResolveAtOnce(round.Where(h => !h.Gone && h.Whole).ToList());
            foreach (var hit in round)
                Finish(hit);
        }
    }

    /// <summary>
    /// Marks the hits past <see cref="GameSettings.DetailedDamageHitsPerStep"/> <see cref="QueuedHit.OverBudget"/> (they use the
    /// simple engine). The budget goes first to hits with a player's ship on either side, then to hits a player sees
    /// (<see cref="IsOutOfPlayerView"/>), then to the rest, each group in queue order. Nothing is marked when the budget is 0 or
    /// less, or the hits fit it.
    /// </summary>
    void MarkOverBudget(List<QueuedHit> hits)
    {
        int budget = _game.Settings.DetailedDamageHitsPerStep;
        if (budget <= 0 || hits.Count <= budget)
            return;
        var players = PlayerFactionIds();
        int Rank(QueuedHit h)
        {
            if (players.Contains(h.Ship.FactionOwnerID) || (h.Attacker is { IsValid: true } a && players.Contains(a.FactionOwnerID)))
                return 0;
            return h.Ship.IsValid && !IsOutOfPlayerView(h.Ship, h.Attacker) ? 1 : 2;
        }
        // OrderBy is stable: queue order within a rank.
        foreach (var hit in hits.OrderBy(Rank).Skip(budget))
            hit.OverBudget = true;
        Log?.Invoke($"Damage: {hits.Count} hits this step, {hits.Count - budget} past the detailed budget of {budget} use simple.");
    }

    /// <summary>Builds the hit's scene, batch, budget and prior state from the ship as it is now. A ship destroyed since the hit was queued is <see cref="QueuedHit.Gone"/>.</summary>
    void Prepare(QueuedHit hit)
    {
        var ship = hit.Ship;
        // Only ships: a colony is struck through GroundStrike on its side cut.
        if (!ship.IsValid || !ship.HasDataBlob<ShipInfoDB>() || !ship.TryGetDataBlob<ComponentInstancesDB>(out var instances) || instances.AllComponents.Count == 0)
        {
            hit.Gone = true;
            return;
        }

        hit.Scene = ShipSceneBuilder.Build(ship);
        hit.Batch = new DamageBatch(ship.Id.ToString(), hit.Seed, hit.Events, ship.StarSysDateTime);

        // A hit worth replaying asks the engine for its full replay; an engine without the Replay cap ignores it.
        bool capture = ShouldCaptureReplay(ship);
        hit.Budget = capture ? new DamageBudget(Replay: new ReplayBudget(ReplayDetail.Full)) : DamageBudget.Unlimited;
        hit.Before = capture ? instances.BySlot.ToDictionary(kv => kv.Key, kv => (kv.Value.GetName(), kv.Value.HealthPercent)) : null;
        hit.TargetName = capture ? ship.GetOwnersName() : "";
        hit.TargetFaction = ship.FactionOwnerID;

        hit.GasOff = GasOffFor(ship, hit.Attacker);
        hit.Engine = EngineFor(hit.OverBudget ? SimpleDamageEngine.EngineId : EngineIdFor(ship, hit.Attacker), hit.GasOff);
        var needed = hit.Events.Aggregate(DamageCaps.None, (caps, e) => caps | e.RequiredCap);
        hit.Whole = hit.Engine.Info.Has(needed);
        if (hit.Whole)
            hit.Prior = PriorState(ship, hit.Scene, hit.Engine.Info);
    }

    /// <summary>
    /// Resolves <paramref name="work"/> (one hit per ship), up to <see cref="ResolveConcurrentShips"/> at once. Only the
    /// engines run here: every input was built by <see cref="Prepare"/>, and the outcomes are applied by <see cref="Finish"/>.
    /// </summary>
    void ResolveAtOnce(List<QueuedHit> work)
    {
        if (work.Count == 0)
            return;
        var settings = _game.Settings;
        int lanes = Math.Min(work.Count, ResolveConcurrentShips(settings.MaxConcurrentShipResolves, settings.EnforceSingleThread, MachineProfile));
        var timeout = BuildContext().WatchdogTimeout ?? DefaultWatchdog;
        if (lanes <= 1)
        {
            foreach (var hit in work)
                hit.Outcome = ResolveOn(hit.Engine, hit.Scene, hit.Prior, hit.Batch, hit.Budget, timeout);
            return;
        }

        int next = -1;
        Parallel.For(0, lanes, new ParallelOptions { MaxDegreeOfParallelism = lanes }, _ =>
        {
            // Each lane keeps the engines it rents, one per engine id, and gives them back when the round is done.
            var rented = new Dictionary<(string Id, bool GasOff), (IDamageEngine Engine, int Generation)>();
            try
            {
                int i;
                while ((i = Interlocked.Increment(ref next)) < work.Count)
                {
                    var hit = work[i];
                    var info = hit.Engine.Info;
                    try
                    {
                        var engine = hit.Engine;
                        if (!info.Has(DamageCaps.ThreadSafe))
                        {
                            if (!rented.TryGetValue((info.Id, hit.GasOff), out var lane))
                                rented[(info.Id, hit.GasOff)] = lane = RentEngine(info.Id, hit.GasOff);
                            engine = lane.Engine;
                        }
                        hit.Outcome = ResolveOn(engine, hit.Scene, hit.Prior, hit.Batch, hit.Budget, timeout);
                    }
                    catch (Exception e)
                    {
                        hit.Outcome = new Resolved(null, null, $"Damage engine '{info.Id}' failed: {e.GetBaseException().Message}");
                    }
                }
            }
            finally
            {
                foreach (var (key, lane) in rented)
                    ReturnEngine(key, lane.Engine, lane.Generation);
            }
        });
    }

    /// <summary>
    /// Applies the hit on the calling thread: saves the engine's state, falls back to the simple engine when the selected one
    /// failed (or splits a batch it handles only part of, see <see cref="ResolveAndApply"/>), applies the result, records the
    /// replay, writes the ship's log line and tells the caller. A <see cref="QueuedHit.Gone"/> hit does nothing, and the caller
    /// is not told: its ship was destroyed by an earlier hit, as a shot landing on a ship already gone is dropped.
    /// </summary>
    void Finish(QueuedHit hit)
    {
        // Gone also when applying an earlier ship of this round took this one with it (a ship it carried).
        if (hit.Gone || !hit.Ship.IsValid)
            return;
        var ship = hit.Ship;
        var engine = hit.Engine;
        // Named before applying: the hit may destroy the ship.
        string source = hit.Source ?? ShipCombatLog.SourceOf(hit.Events);
        string headline = ShipCombatLog.HitHeadline(ship, hit.Attacker, source);
        var officers = CombatIntel.OfficersOver(ship);
        string systemId = ship.Manager.ManagerID;
        int faction = ship.FactionOwnerID;
        DamageApplication applied;
        if (hit.Whole)
        {
            var result = Keep(ship, hit.Outcome!);
            if (result == null || (result.Status == DamageStatus.Failed && engine.Info.Id != SimpleDamageEngine.EngineId))
            {
                engine = EngineFor(SimpleDamageEngine.EngineId);
                result = TryResolve(engine, ship, hit.Scene, hit.Batch, hit.Budget) ?? DamageResult.Empty(SimpleDamageEngine.EngineId, DamageStatus.Failed);
            }
            applied = DamageResultApplier.Apply(ship, result);
        }
        else if (engine.Info.Id != SimpleDamageEngine.EngineId && hit.Events.Any(e => engine.Info.Has(e.RequiredCap)))
        {
            applied = ResolveSplit(engine, ship, hit.Scene, hit.Batch, hit.Budget);
        }
        else
        {
            var needed = hit.Events.Aggregate(DamageCaps.None, (caps, e) => caps | e.RequiredCap);
            Log?.Invoke($"Damage engine '{engine.Info.Id}' lacks {needed & ~engine.Info.Caps}, using simple.");
            engine = EngineFor(SimpleDamageEngine.EngineId);
            var result = TryResolve(engine, ship, hit.Scene, hit.Batch, hit.Budget) ?? DamageResult.Empty(SimpleDamageEngine.EngineId, DamageStatus.Failed);
            applied = DamageResultApplier.Apply(ship, result);
        }

        long replay = -1;
        if (hit.Before != null)
            replay = Record(ship, hit.TargetName, hit.TargetFaction, hit.Scene, hit.Batch, applied, hit.Before, headline);
        ShipCombatLog.NoteHitTaken(ship, hit.Attacker, source, hit.Events.Count, applied, replay, hit.Batch.GameTime);
        if (!applied.ShipDestroyed)
            GoalMemory.NoteDanger(ship, hit.Batch.GameTime);
        CombatIntel.NoteHit(_game, faction, systemId, officers, hit.Attacker, hit.Events, applied.ShipDestroyed, hit.Batch.GameTime);
        hit.OnApplied?.Invoke(applied);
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

        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var startHealth = componentInstancesDB.BySlot.ToDictionary(kv => kv.Key, kv => kv.Value.HealthPercent);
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
    /// the earlier runs'. Impulses, energy reports, contents lost and resources taken add up. The engine id names every engine used, in order (e.g.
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
        var contentsLost = new List<ContentsLoss>();
        var resourcesLost = new Dictionary<string, double>(StringComparer.Ordinal);
        var structureLost = new List<StructureLoss>();
        double structureLostKg = 0;
        var cookOffs = new List<MagazineCookOffResult>();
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
            if (result.ContentsLost != null)
                contentsLost.AddRange(result.ContentsLost);
            foreach (var (id, kg) in run.Applied?.ResourcesLostKg ?? new Dictionary<string, double>())
                resourcesLost[id] = resourcesLost.GetValueOrDefault(id) + kg;
            if (result.StructureLost != null)
                structureLost.AddRange(result.StructureLost);
            structureLostKg += run.Applied?.StructureLostKg ?? 0;
            cookOffs.AddRange(run.Applied?.CookOffs ?? Array.Empty<MagazineCookOffResult>());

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
            messages.Count > 0 ? string.Join("; ", messages) : null)
        {
            ContentsLost = contentsLost.Count > 0 ? contentsLost : null,
            StructureLost = structureLost.Count > 0 ? structureLost : null,
        };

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
        return new DamageApplication(merged, damaged, disabled, destroyed, shipGone, resourcesLost.Count > 0 ? resourcesLost : null, structureLostKg,
            cookOffs.Count > 0 ? cookOffs : null);
    }

    /// <summary>
    /// Adds the resolved hit to <see cref="Replays"/> and returns its sequence. A slot the ship no longer has after the hit
    /// was destroyed.
    /// </summary>
    long Record(Entity ship, string targetName, int targetFaction, ShipScene scene, DamageBatch batch, DamageApplication applied,
        Dictionary<string, (string Name, float Health)> before, string headline)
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
            DamageReplayRecord.SnapshotOf(scene), batch.Events.Select(DamageReplayRecord.ImpactOf).ToList(), DamageReplayRecord.WithZones(result.Replay, scene), slots,
            applied.ComponentsDamaged, applied.ComponentsDestroyed, applied.ShipDestroyed, headline)
        {
            EngineThrottle = ship.IsValid ? Pulsar4X.Movement.EngineThrottle.Of(ship) : 0,
        }).Sequence;
    }

    /// <summary>Resolves on <paramref name="engine"/>, saving its blob if it keeps one. Null when the engine threw or timed out.</summary>
    DamageResult? TryResolve(IDamageEngine engine, Entity ship, ShipScene scene, DamageBatch batch, DamageBudget budget)
    {
        ShipDamageState prior;
        try
        {
            prior = PriorState(ship, scene, engine.Info);
        }
        catch (Exception e)
        {
            Log?.Invoke($"Damage engine '{engine.Info.Id}' failed: {e.GetBaseException().Message}");
            return null;
        }
        return Keep(ship, ResolveOn(engine, scene, prior, batch, budget, BuildContext().WatchdogTimeout ?? DefaultWatchdog));
    }

    /// <summary>On the calling thread: logs a failed resolve, or saves the engine's state of a done one. The result, or null when it failed.</summary>
    DamageResult? Keep(Entity ship, Resolved resolved)
    {
        if (resolved.Result == null)
        {
            Log?.Invoke(resolved.Error ?? "Damage engine failed.");
            return null;
        }
        try
        {
            if (resolved.Result.Status is DamageStatus.Completed or DamageStatus.Partial)
                SaveState(ship, resolved.State);
        }
        catch (Exception e)
        {
            Log?.Invoke($"Damage engine '{resolved.Result.EngineId}' failed: {e.GetBaseException().Message}");
            return null;
        }
        return resolved.Result;
    }

    /// <summary>
    /// Prepares <paramref name="scene"/> from <paramref name="prior"/> on <paramref name="engine"/>, resolves the batch and
    /// captures the engine's state of a done resolve. Touches no game state, so it may run on any thread; the caller hands
    /// the <see cref="Resolved"/> to <see cref="Keep"/> on its own thread. A thrown or timed-out resolve gives the error text.
    /// </summary>
    static Resolved ResolveOn(IDamageEngine engine, ShipScene scene, ShipDamageState prior, DamageBatch batch, DamageBudget budget, TimeSpan timeout)
    {
        try
        {
            using var prepared = engine.PrepareScene(scene, prior);
            DamageResult result;
            if (engine.Info.Has(DamageCaps.Deferred))
            {
                // The game clock waits: this runs inside the tick, so the tick does not end until the engine answers.
                using var cancel = new CancellationTokenSource(timeout);
                var task = engine.ResolveAsync(prepared, batch, budget, cancel.Token);
                if (!task.Wait(timeout))
                {
                    cancel.Cancel();
                    return new Resolved(null, null, $"Damage engine '{engine.Info.Id}' timed out after {timeout}.");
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

            var state = result.Status is DamageStatus.Completed or DamageStatus.Partial && engine.Info.Has(DamageCaps.StateBlob)
                ? engine.CaptureState(prepared)
                : null;
            return new Resolved(result, state, null);
        }
        catch (Exception e)
        {
            return new Resolved(null, null, $"Damage engine '{engine.Info.Id}' failed: {e.GetBaseException().Message}");
        }
    }

    /// <summary>The ship's health by slot (components, and the armour plates "armor.*" of <paramref name="scene"/>), with the engine's own blob when it wrote one for this scene.</summary>
    static ShipDamageState PriorState(Entity ship, ShipScene scene, DamageEngineInfo info)
    {
        var health = ship.TryGetDataBlob<ComponentInstancesDB>(out var parts)
            ? parts.BySlot.ToDictionary(kv => kv.Key, kv => kv.Value.HealthPercent)
            : new Dictionary<string, float>();
        // The armour plates and structural supports too, whole unless the ship holds damage for them (kept with the plates'), so
        // engines report their damage and a hole stays open.
        foreach (var block in scene.Slices.SelectMany(sl => sl.Blocks))
            if ((block.Contents == BlockContents.Armor || ShipSupports.IsSupportSlot(block.SlotId)) && !health.ContainsKey(block.SlotId))
                health[block.SlotId] = ShipArmor.GetArmorPlateHealth(ship, block.SlotId);
        var now = ship.StarSysDateTime;
        if (ship.TryGetDataBlob<ShipDamageStateDB>(out var saved))
        {
            var state = new ShipDamageState(saved.EngineId, saved.EngineVersion, saved.SceneHash, saved.EngineId, health, saved.EngineBlob, saved.BlobSchema)
            {
                AsOf = now,
                ChangesOverTime = saved.ChangesOverTime,
            };
            if (state.BlobMatches(info, scene.SceneHash, saved.BlobSchema))
                return state;
        }
        return new ShipDamageState(info.Id, info.Version, scene.SceneHash, info.Id, health, null, 0) { AsOf = now };
    }

    /// <summary>Keeps the engine's blob (<paramref name="state"/>, captured after the resolve), or drops a stale one another engine wrote.</summary>
    static void SaveState(Entity ship, ShipDamageState? state)
    {
        if (state?.EngineBlob != null)
        {
            ship.SetDataBlob(new ShipDamageStateDB
            {
                EngineId = state.EngineId,
                EngineVersion = state.EngineVersion,
                SceneHash = state.SceneHash,
                EngineBlob = state.EngineBlob,
                BlobSchema = state.BlobSchema,
                ChangesOverTime = state.ChangesOverTime,
            });
        }
        else if (ship.HasDataBlob<ShipDamageStateDB>())
        {
            ship.RemoveDataBlob<ShipDamageStateDB>();
        }
    }

    /// <summary>
    /// The shared engine for <paramref name="id"/>, made from the current settings, with the gas and fire simulation off when
    /// <paramref name="gasOff"/>. All engines are made again when the threads per hit changed.
    /// </summary>
    IDamageEngine EngineFor(string id, bool gasOff = false)
    {
        var context = BuildContext(gasOff);
        lock (_lock)
        {
            DropEnginesIfThreadsChanged(context.ThreadCount);
            if (!_engines.TryGetValue((id, gasOff), out var engine))
            {
                engine = Registry.Create(id, context);
                _engines[(id, gasOff)] = engine;
            }
            return engine;
        }
    }

    /// <summary>
    /// An engine instance for <paramref name="id"/> that no other thread uses until it is given back to
    /// <see cref="ReturnEngine"/>: a spare one, or a new one. For engines that are not <see cref="DamageCaps.ThreadSafe"/>,
    /// so different ships can resolve at once.
    /// </summary>
    (IDamageEngine Engine, int Generation) RentEngine(string id, bool gasOff)
    {
        var context = BuildContext(gasOff);
        int generation;
        lock (_lock)
        {
            DropEnginesIfThreadsChanged(context.ThreadCount);
            generation = _generation;
            if (_idle.TryGetValue((id, gasOff), out var idle) && idle.Count > 0)
                return (idle.Pop(), generation);
        }
        return (Registry.Create(id, context), generation);
    }

    /// <summary>Keeps a rented engine for the next parallel resolve, unless the engines were dropped since it was rented.</summary>
    void ReturnEngine((string Id, bool GasOff) key, IDamageEngine engine, int generation)
    {
        lock (_lock)
        {
            if (generation != _generation)
                return;
            if (!_idle.TryGetValue(key, out var idle))
                _idle[key] = idle = new Stack<IDamageEngine>();
            idle.Push(engine);
        }
    }

    /// <summary>Under <see cref="_lock"/>: drops the created engines when they were made for another thread count.</summary>
    void DropEnginesIfThreadsChanged(int threads)
    {
        if (threads == _engineThreads)
            return;
        _engines.Clear();
        _idle.Clear();
        _generation++;
        _engineThreads = threads;
    }
}

/// <summary>
/// Hits waiting to be resolved together (<see cref="DamageService.BeginQueue"/>). A processor adds every hit of its step,
/// then calls <see cref="ResolveAll"/>: different ships resolve at once, and each hit's <c>onApplied</c> runs on the calling
/// thread in a fixed order (see <see cref="DamageService.ResolveQueued"/>), so the outcome is the same however many resolve at once.
/// Not thread safe: use one queue on one thread.
/// </summary>
public sealed class DamageQueue
{
    readonly DamageService _service;
    readonly List<DamageService.QueuedHit> _hits = new();
    readonly List<(Entity Body, IReadOnlyList<DamageEvent> Events, Entity? Attacker, string? Source, Action<DamageApplication>? OnApplied)> _bodyHits = new();

    internal DamageQueue(DamageService service)
    {
        _service = service;
    }

    /// <summary>
    /// Queues <paramref name="events"/> on <paramref name="ship"/> (as <see cref="DamageService.ResolveAndApply"/> takes them)
    /// and draws its seed now. <paramref name="onApplied"/> gets what applying them did, during <see cref="ResolveAll"/>; it is
    /// not called when an earlier hit in the queue destroyed the ship. A ship with no components, or no events, takes no damage:
    /// <paramref name="onApplied"/> gets an empty application at once.
    /// </summary>
    public void Add(Entity ship, IReadOnlyList<DamageEvent> events, Entity? attacker, string? source, Action<DamageApplication>? onApplied)
    {
        // A doom asteroid is not a ship: its hits go to its impact-site scene when the queue resolves. Nor is a missile: a beam or
        // gun hit on one goes to its own damage body (MissileDamage).
        // Nor is a wreck: forced fire on one cuts its hull and parts away (Salvage.Wrecks.Hit).
        if ((ship.HasDataBlob<DoomAsteroid.DoomsdayAsteroidDB>() || Weapons.MissileDamage.IsMissile(ship) || Salvage.Wrecks.IsWreck(ship)) && events.Count > 0)
        {
            _bodyHits.Add((ship, events, attacker, source, onApplied));
            return;
        }
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var instances) || instances.AllComponents.Count == 0 || events.Count == 0)
        {
            onApplied?.Invoke(new DamageApplication(DamageResult.Empty(SimpleDamageEngine.EngineId), 0, 0, 0, false));
            return;
        }
        ulong seed = unchecked((ulong)ship.Manager.RNG.NextInt64());
        _hits.Add(new DamageService.QueuedHit
        {
            Ship = ship, Events = events, Attacker = attacker, Source = source, OnApplied = onApplied, Seed = seed,
        });
    }

    /// <summary>Resolves and applies every queued hit and empties the queue.</summary>
    public void ResolveAll()
    {
        var bodies = new List<(Entity, IReadOnlyList<DamageEvent>, Entity?, string?, Action<DamageApplication>?)>(_bodyHits);
        _bodyHits.Clear();
        if (_hits.Count > 0)
        {
            var hits = new List<DamageService.QueuedHit>(_hits);
            _hits.Clear();
            _service.ResolveQueued(hits);
        }
        foreach (var (body, events, attacker, source, onApplied) in bodies)
        {
            if (!body.IsValid)
                continue;
            var applied = Weapons.MissileDamage.IsMissile(body)
                ? Weapons.MissileDamage.ApplyHits(body, events, attacker, source)
                : Salvage.Wrecks.IsWreck(body)
                    ? Salvage.Wrecks.Hit(body, events)
                    : DoomAsteroid.DoomAsteroidDamage.Apply(body, events, attacker, source);
            onApplied?.Invoke(applied);
        }
    }
}
