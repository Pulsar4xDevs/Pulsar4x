using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.DataStructures;
using Pulsar4X.Extensions;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Galaxy;
using Pulsar4X.Factions;
using Pulsar4X.Logistics;
using Pulsar4X.Messaging;
using Pulsar4X.Movement;

namespace Pulsar4X.Engine.Api
{
    /// <summary>
    /// The engine-side implementation of <see cref="IGameServer"/>: wraps a live <see cref="Game"/> and
    /// orchestrates sessions, commands, and the event stream. All translation of engine state into the
    /// Pulsar4X.Api DTOs is delegated to <see cref="GameProjector"/>. It has no UI dependency, so the same
    /// class backs both the in-process adapter and a headless dedicated server.
    /// </summary>
    public sealed partial class EngineGameServer : IGameServer, IDisposable
    {
        private readonly Game _game;
        private readonly GameProjector _projector;
        private readonly CommandTranslator _commands;
        private readonly GroundCombatProjector _ground;
        private readonly GroundInteriorProjector _interiors;

        // Active subscriptions. Time is global, but faction snapshots (funds) differ per subscriber, so
        // we track the subscriptions (which know their faction), not bare sinks.
        private readonly object _sinkLock = new();
        private readonly List<ServerSubscription> _subscriptions = new();
        private readonly DateChangedEventHandler _onDateChanged;

        // The focused system's sub-step clock drives smooth client rendering (see SetSystemFocus).
        // Per-session focus: each session watches at most one system. A system's sub-step handler is
        // attached while at least one session watches it, and its pushes go only to those sessions.
        private sealed class FocusedSystem
        {
            public StarSystem System = null!;
            public DateChangedEventHandler Handler = null!;
            public int Watchers;
        }
        private readonly Dictionary<Guid, string> _focusBySession = new();
        private readonly Dictionary<string, FocusedSystem> _focusedSystems = new();

        // Fired when the sim loop stops (pause/step/end); we push a final clock so clients unlock.
        private readonly Action _onSimulationStopped;

        // Research completion unlocks component templates on the faction data store with no
        // MessagePublisher signal, so bridge the event here and refresh designs for that faction.
        private readonly Action<Event> _onResearchCompleted;

        // Rule 1 (docs/design/multiplayer.md): never trust the client. A PlayerSession is just data the
        // client sends back, so the server keeps its own registry of the sessions it issued and checks
        // every call against it. A forged or stale (Guid, FactionId) pair is refused.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SessionRecord> _sessions = new();
        // IsAdmin: the host console's admin-channel session (AdminSession). Host authority over the clock and policies,
        // bound to no player faction, never a voter, never subscribed.
        private sealed record SessionRecord(int FactionId, bool IsSpaceMaster, bool IsAdmin = false);

        /// <summary>When non-null, <see cref="Connect"/> refuses a ModManifestHash that differs (or is missing).
        /// Null keeps the in-process behaviour of not checking.</summary>
        public string? ExpectedModManifestHash { get; set; }

        /// <summary>When non-null, binding to a requested faction requires this to approve
        /// (factionId, credential). A refusal fails the connect instead of falling back to another
        /// faction. Null keeps the in-process behaviour (the host picks its own faction).</summary>
        public Func<int, string?, bool>? FactionBindingAuthorizer { get; set; }

        /// <summary>Whether the in-process space-master credential is honoured. A network host must set this false.</summary>
        public bool AllowSpaceMasterCredential { get; set; } = true;

        /// <summary>Largest sim step / tick length a client may request.</summary>
        public static readonly TimeSpan MaxRequestedTickLength = TimeSpan.FromDays(3650); // ten years: generous, only blocks absurd values

        public EngineGameServer(Game game)
        {
            _game = game;
            _projector = new GameProjector(game);
            _commands = new CommandTranslator(game);
            _interiors = new GroundInteriorProjector(game);
            _ground = new GroundCombatProjector(game, _interiors);

            // The clock advances on the engine thread with no per-tick request from clients; push a
            // TimeChanged delta (and a refreshed faction snapshot — funds track the economy) whenever it
            // does, so clients never have to poll. The global date only advances at coarse interrupt
            // boundaries (one big jump per long pulse), so it carries the heavy per-faction refresh;
            // the fine-grained clock for rendering comes from the focused system (see SetSystemFocus).
            _onDateChanged = _ => OnGlobalDateChanged();
            _game.TimePulse.GameGlobalDateChangedEvent += _onDateChanged;

            // When the clock stops, the date events stop firing — so without this the client's last
            // TimeState stays IsRunning=true and its time controls never unlock. Push a final clock.
            _onSimulationStopped = OnSimulationStopped;
            _game.TimePulse.SimulationStopped += _onSimulationStopped;

            // Completing research can unlock component templates (e.g. Geological Surveyor). The
            // design window only updates from ComponentDesignsChanged, which otherwise only fires
            // on connect/load and CreateComponentDesignCommand.
            _game.TimePulse.HaltHandler = OnHaltRequested;
            // No autosave while a paused SM session (Reveal/Edit) holds the clock; it is taken on the first step after.
            _game.Autosaver.SuspendWhen = () => _smHolding;
            _onResearchCompleted = OnResearchCompleted;
            _game.Events.Subscribe(EventType.ResearchCompleted, _onResearchCompleted);
            // The daily obsolete-design sweep deletes designs with no command behind it: refresh the same lists.
            _game.Events.Subscribe(EventType.ObsoleteDesignRemoved, _onResearchCompleted);
        }

        public void Dispose()
        {
            _game.TimePulse.GameGlobalDateChangedEvent -= _onDateChanged;
            _game.TimePulse.SimulationStopped -= _onSimulationStopped;
            CancelAutoResume();
            DisposeSmConsent();
            _game.Autosaver.SuspendWhen = null;
            lock (_pauseLock) { _slowTimer?.Dispose(); _slowTimer = null; _slowed = false; _slowGeneration++; }
            _game.TimePulse.SpeedScale = 1.0;
            _game.TimePulse.HaltHandler = null;
            lock (_chunkLock) { _chunkTimer?.Dispose(); _chunkTimer = null; }
            _game.TimePulse.RunUntil = null;
            _game.TimePulse.RealtimeRate = 0;
            _game.Events.Unsubscribe(EventType.ResearchCompleted, _onResearchCompleted);
            _game.Events.Unsubscribe(EventType.ObsoleteDesignRemoved, _onResearchCompleted);
            lock (_sinkLock)
            {
                foreach (var f in _focusedSystems.Values)
                {
                    f.System.ManagerSubpulses.SystemDateChangedEvent -= f.Handler;
                    f.System.DecrementExternalObserver(true);
                }
                _focusedSystems.Clear();
                _focusBySession.Clear();
            }
            lock (_sinkLock) _subscriptions.Clear();
        }

        private ServerSubscription[] SnapshotSubscriptions()
        {
            lock (_sinkLock) return _subscriptions.ToArray();
        }

        // ----- connection -----

        public ConnectResult Connect(ConnectRequest request)
        {
            if (request is null)
                return ConnectResult.Fail("Null connect request.");
            if (_game.Factions.Count == 0)
                return ConnectResult.Fail("Game has no factions to bind to.");
            if (ExpectedModManifestHash is { } expectedHash && request.ModManifestHash != expectedHash)
                return ConnectResult.Fail("Mod set does not match the server's.");

            // Bind to the requested faction, falling back to the first player faction. The
            // all-seeing GameMaster is only bound when the SM credential is presented, so a client
            // can't escalate to "see everything" just by requesting that faction id.
            // With a binding authorizer (network host) the client must name its faction; the server never picks one.
            if (request.FactionId is null && FactionBindingAuthorizer != null)
                return ConnectResult.Fail("Faction binding refused.");
            bool smAuthorised = AllowSpaceMasterCredential && request.Credential == ConnectRequest.SpaceMasterCredential;
            bool requestedExists = request.FactionId is { } r && _game.Factions.ContainsKey(r);
            if (request.FactionId is { } asked && FactionBindingAuthorizer is { } authorizer)
            {
                // Strict mode: a faction is only bound on proof, never silently substituted.
                bool isGm = asked == _game.GameMasterFaction.Id;
                if (!requestedExists || (isGm ? !smAuthorised : !authorizer(asked, request.Credential)))
                    return ConnectResult.Fail("Faction binding refused.");
            }
            bool requestedBindable = request.FactionId is { } requested
                && requestedExists
                && (requested != _game.GameMasterFaction.Id || smAuthorised);
            int factionId = requestedBindable
                ? request.FactionId!.Value
                : _game.Factions.Keys.FirstOrDefault(id => id != _game.GameMasterFaction.Id, _game.Factions.Keys.First());
            var session = new PlayerSession(Guid.NewGuid(), factionId);
            _sessions[session.SessionId] = new SessionRecord(factionId, factionId == _game.GameMasterFaction.Id);
            SmOnSessionJoined(factionId);   // an SM request waiting on an empty server becomes the vote
            return ConnectResult.Ok(session, new GameInfo(_game.Name ?? "Pulsar4X", _game.LastSaveGitHash ?? "")
            {
                StrictNewtonian = _game.Settings.StrictNewtonion,
                UseRelativeVelocity = _game.Settings.UseRelativeVelocity,
            }) with { ControlsClock = IsHost(session) && !RealtimeRefuses(session) };
        }

        /// <summary>True only for a session this server issued, bound to the faction it was issued for.</summary>
        public bool IsValidSession(PlayerSession session)
            => _sessions.TryGetValue(session.SessionId, out var rec)
               && rec.FactionId == session.FactionId
               && _game.Factions.ContainsKey(rec.FactionId);

        private const string InvalidSession = "Invalid session.";
        private const string NotControlled = "Entity not found, or faction does not control the commanded entity.";

        public void Disconnect(PlayerSession session)
        {
            if (!IsValidSession(session)) return;
            _sessions.TryRemove(session.SessionId, out _);
            ApplyFocus(null, session.SessionId);
            SmOnSessionLeft(session.FactionId);   // a voter who leaves before voting counts as no
            // The waiting list just changed: the leaver may have been the last one the clock was waiting on.
            if (_slowed)
            {
                var present = ConnectedHumanFactions();
                bool everyone; lock (_pauseLock) everyone = present.Count > 0 && present.All(_ready.Contains);
                if (everyone) EndSlowdown(clearReasons: true); else BroadcastPauseStatus();
            }
            else if (!_game.TimePulse.IsRunning)
            {
                ResumeIfAllReady();
                BroadcastPauseStatus();
            }
            CheckEarlyStart();   // the leaver may have been the last one not locked in
        }

        // The focused system gets foreground-observer scheduling priority in the engine, and its
        // sub-step clock is streamed to the sessions watching it. Focus is per session.
        public void SetSystemFocus(PlayerSession session, string? systemId)
        {
            if (!IsValidSession(session)) return;
            // A faction may only watch systems it knows (the GameMaster sees all), so focus can't be used
            // to probe or subscribe to systems the player hasn't discovered.
            if (systemId != null && !_sessions[session.SessionId].IsSpaceMaster
                && !(_game.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var info)
                     && info.KnownSystems.Contains(systemId)))
                return;
            ApplyFocus(systemId, session.SessionId);
        }

        private void ApplyFocus(string? systemId, Guid sessionId)
        {
            lock (_sinkLock)
            {
                if (_focusBySession.TryGetValue(sessionId, out var old))
                {
                    if (old == systemId) return;
                    _focusBySession.Remove(sessionId);
                    if (_focusedSystems.TryGetValue(old, out var prev) && --prev.Watchers <= 0)
                    {
                        // Subscribe to the focused system's sub-step clock: ManagerSubpulse advances StarSysDateTime
                        // (and fires SystemDateChangedEvent) at hotloop-processor granularity, many times within a
                        // single long global pulse. Bridging it keeps the client's clock advancing smoothly.
                        prev.System.ManagerSubpulses.SystemDateChangedEvent -= prev.Handler;
                        prev.System.DecrementExternalObserver(true);
                        _focusedSystems.Remove(old);
                    }
                }
                if (systemId == null) return;
                var system = _game.Systems.FirstOrDefault(s => s.ID == systemId);
                if (system == null) return;
                _focusBySession[sessionId] = systemId;
                if (!_focusedSystems.TryGetValue(systemId, out var f))
                {
                    f = new FocusedSystem { System = system };
                    f.Handler = d => OnFocusedSystemDateChanged(system, d);
                    system.IncrementExternalObserver(true);
                    system.ManagerSubpulses.SystemDateChangedEvent += f.Handler;
                    _focusedSystems[systemId] = f;
                }
                f.Watchers++;
            }
        }

        private string? FocusOf(Guid sessionId)
        {
            lock (_sinkLock) return _focusBySession.TryGetValue(sessionId, out var id) ? id : null;
        }

        // Fires on the engine thread per system sub-step. Push only the lightweight, render-critical
        // updates at this fine cadence — the clock (so client-side orbit propagation advances) and the
        // focused system's server-computed movers (warp/newtonian/beams, which the client can't
        // propagate itself). The heavy per-faction refresh stays on the coarse global-date cadence.
        private void OnFocusedSystemDateChanged(StarSystem system, DateTime systemDate)
        {
            var subs = SnapshotSubscriptions().Where(sub => FocusOf(sub.SessionId) == system.ID).ToArray();
            if (subs.Length == 0) return;

            var time = new GameEventEnvelope(GameEventType.TimeChanged, Time: _projector.ProjectTime(systemDate), SystemId: system.ID);
            foreach (var sub in subs)
            {
                sub.Send(time);
                RefreshSystemMovers(system, sub);
            }
        }

        // Fires (off-thread) once the sim loop has fully stopped. The date events have gone silent, so
        // push one more TimeChanged — now carrying IsRunning=false — so clients unlock their controls.
        // Use the focused system's sub-step clock so the final time matches the last sub-step we
        // streamed (the global date can lag behind it mid-pulse).
        private void OnSimulationStopped()
        {
            ServiceSmSnapshotWaiters();
            var fault = _game.TimePulse.LastFault;
            var faultEvt = fault == null
                ? null
                : new GameEventEnvelope(GameEventType.SimulationFaulted, FaultReport: fault.Report);
            foreach (var sub in SnapshotSubscriptions())
            {
                // Each session's final clock comes from the system it watches, so it matches the last
                // sub-step it was streamed.
                var focusId = FocusOf(sub.SessionId);
                var focus = focusId == null ? null : _game.Systems.FirstOrDefault(sy => sy.ID == focusId);
                var date = focus?.ManagerSubpulses.StarSysDateTime ?? _game.TimePulse.GameGlobalDateTime;
                sub.Send(new GameEventEnvelope(GameEventType.TimeChanged, Time: _projector.ProjectTime(date)));
                if (faultEvt != null)
                    sub.Send(faultEvt);
                // The pause reason rides the faction snapshot. A pause mid-step may not move the
                // global date, so push it here where the clock has just stopped.
                var faction = _projector.ProjectFaction(sub.FactionId);
                if (faction != null)
                    sub.Send(new GameEventEnvelope(GameEventType.FactionChanged, Faction: faction));
            }
            // A real stop (a manual pause, the SM, a fault) ends any slowdown, and the slowdown's halt with it: the pause
            // that replaced it is a plain one (a host pause stays exempt from max pause).
            EndSlowdown(clearReasons: true);
            // A fresh stop: nobody is ready yet. Tell everyone who stopped the clock, and only that.
            lock (_pauseLock) _ready.Clear();
            ArmAutoResume();
            BroadcastPauseStatus();
            OnChunkClockStopped();
        }

        // The position-relevant, server-computed movers of one system (the focused one), owner-scoped.
        // Excludes energy generators (their plot doesn't need sub-step granularity — they ride the
        // coarse global refresh in RefreshMovers).
        private void RefreshSystemMovers(StarSystem system, ServerSubscription sub)
        {
            foreach (var mover in system.GetAllEntitiesWithDataBlob<Pulsar4X.Movement.WarpMovingDB>())
                if (mover.FactionOwnerID == sub.FactionId) PushEntityRefresh(mover, sub.FactionId);
            foreach (var mover in system.GetAllEntitiesWithDataBlob<Pulsar4X.Movement.NewtonMoveDB>())
                if (RefreshesFor(mover, sub.FactionId)) PushEntityRefresh(mover, sub.FactionId);
            foreach (var mover in system.GetAllEntitiesWithDataBlob<Pulsar4X.Movement.NewtonSimpleMoveDB>())
                if (mover.FactionOwnerID == sub.FactionId) PushEntityRefresh(mover, sub.FactionId);
            // Low-thrust spirals re-set their orbit every tick and project as Newtonian thrust.
            foreach (var mover in system.GetAllEntitiesWithDataBlob<Pulsar4X.Movement.LowThrustSpiralDB>())
                if (mover.FactionOwnerID == sub.FactionId) PushEntityRefresh(mover, sub.FactionId);
            foreach (var beam in system.GetAllEntitiesWithDataBlob<Pulsar4X.Weapons.BeamInfoDB>())
                if (RefreshesFor(beam, sub.FactionId)) PushEntityRefresh(beam, sub.FactionId);
            foreach (var salvo in system.GetAllEntitiesWithDataBlob<Pulsar4X.Weapons.KineticSalvoDB>())
                if (RefreshesFor(salvo, sub.FactionId)) PushEntityRefresh(salvo, sub.FactionId);
        }

        /// <summary>
        /// Whether a mover is re-pushed to <paramref name="factionId"/> each clock advance: its own entities, and
        /// ordnance in flight the faction can see (<see cref="EntityManager.IsEntityVisibleToFaction"/>): missiles it holds
        /// a sensor contact on, and kinetic salvos and beams fired at it or by a ship it sees.
        /// </summary>
        static bool RefreshesFor(Entity mover, int factionId)
        {
            if (mover.FactionOwnerID == factionId)
                return true;
            bool ordnance = mover.HasDataBlob<Pulsar4X.Weapons.ProjectileInfoDB>()
                || mover.HasDataBlob<Pulsar4X.Weapons.KineticSalvoDB>()
                || mover.HasDataBlob<Pulsar4X.Weapons.BeamInfoDB>();
            return ordnance && mover.Manager != null && mover.Manager.IsEntityVisibleToFaction(mover, factionId);
        }

        // ----- time -----

        // ----- time policy (multiplayer phase 3) -----

        /// <summary>The faction whose session is the host (controls start, step and speed). Null uses
        /// <see cref="Game.LocalHumanFactionId"/>, which is today's single-player behaviour. The host faction is
        /// a separate idea from "human faction": any number of factions can be human, one is the host.</summary>
        public int? HostFactionId { get => _game.HostFactionId; set => _game.HostFactionId = value; }

        /// <summary>The game's saved <see cref="TimePolicy"/> (host-changeable through <see cref="SetTimePolicyCommand"/>).</summary>
        public TimePolicy TimePolicy => _game.TimePolicy;

        /// <summary>Whether non-host players may pause the shared clock. Stored in the saved <see cref="TimePolicy"/>.</summary>
        public bool GuestsMayPause
        {
            get => _game.TimePolicy.GuestsMayPause;
            set => _game.TimePolicy = _game.TimePolicy with { GuestsMayPause = value };
        }

        /// <summary>Host-only: replace the time policy at once and tell every client.</summary>
        private CommandResult SetTimePolicy(PlayerSession session, SetTimePolicyCommand command)
        {
            if (!IsHost(session)) return CommandResult.Reject("Only the host can change the time policy.");
            if (command.Policy is null) return CommandResult.Reject("No policy given.");
            if (command.Policy.Validate() is { } why) return CommandResult.Reject(why);
            var previous = _game.TimePolicy;
            if (command.Policy.RealtimeRate != previous.RealtimeRate && !IsOperator(session))
                return CommandResult.Reject("Only the server's operator can change the persistent clock.");
            _game.TimePolicy = command.Policy;
            OnTimePolicyChanged(previous, command.Policy);
            var evt = new GameEventEnvelope(GameEventType.TimePolicyChanged, Policy: command.Policy);
            foreach (var sub in SnapshotSubscriptions()) sub.Send(evt);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // Hook for policy fields that act on a clock already stopped (see max pause).
        // A new policy acts on a clock that is already stopped: the max-pause countdown (re)starts from now, or ends.
        private void OnTimePolicyChanged(TimePolicy previous, TimePolicy current)
        {
            if (!Equals(previous.Chunks, current.Chunks))
                ApplyChunkPolicy(current.Chunks);
            if (previous.RealtimeRate != current.RealtimeRate)
                ApplyRealtimeRate(current.RealtimeRate);
            if (_slowed)
            {
                if (current.Response != HaltResponse.Slowdown) EndSlowdown(clearReasons: true);
                else
                {
                    _game.TimePulse.SpeedScale = current.SlowdownFactor;
                    if (previous.SlowdownRealSeconds != current.SlowdownRealSeconds) RearmSlowdownWindow(current);
                    BroadcastPauseStatus();
                }
                return;
            }
            if (_game.TimePulse.IsRunning) return;
            if (previous.MaxPauseRealMinutes != current.MaxPauseRealMinutes)
            {
                ArmAutoResume();
                BroadcastPauseStatus();
            }
        }

        // ----- scheduled chunks: simultaneous turns -----

        // Between chunks the clock is held; players queue orders and lock in. At the scheduled real time a chunk of game
        // time runs whether or not anyone is online or locked in. NextChunkUtc is saved with the game; locks are not.
        private readonly object _chunkLock = new();
        private readonly HashSet<int> _locked = new();
        private volatile bool _chunkRunning;
        private int _chunksToRun;
        private ITimer? _chunkTimer;

        /// <summary>A chunk this late or less still runs under <see cref="ChunkCatchUp.Skip"/>.</summary>
        public static readonly TimeSpan OnTimeGrace = TimeSpan.FromMinutes(2);

        /// <summary>
        /// Starts the chunk scheduler for a game whose policy has chunks: holds the clock, sets the next start if there is none,
        /// and catches up on chunks missed while the host was down (per the policy). A policy with the persistent clock starts that.
        /// Call once after the policy is set. Safe to call when the policy has neither.
        /// </summary>
        public void StartScheduler()
        {
            if (_game.TimePolicy.RealtimeRate is { } rate) ApplyRealtimeRate(rate);
            if (_game.TimePolicy.Chunks == null) return;
            HoldClockForChunks();
            ProcessDueChunks();
        }

        private void HoldClockForChunks()
        {
            if (!_chunkRunning && _game.TimePulse.IsRunning) _game.TimePulse.PauseTime();
        }

        // The schedule changed (or was switched on or off): the next start is recomputed from now, applying at once.
        private void ApplyChunkPolicy(ChunkSchedule? chunks)
        {
            lock (_chunkLock)
            {
                lock (_pauseLock) _locked.Clear();
                if (chunks == null)
                {
                    _game.NextChunkUtc = null;
                    _chunksToRun = 0;
                    _chunkTimer?.Dispose(); _chunkTimer = null;
                }
                else
                {
                    HoldClockForChunks();
                    _game.NextChunkUtc = chunks.NextAfter(Clock.GetUtcNow().UtcDateTime);
                    _chunksToRun = 0;
                    ArmChunkTimer();
                }
            }
            BroadcastPauseStatus();
        }

        private void ArmChunkTimer()
        {
            lock (_chunkLock)
            {
                _chunkTimer?.Dispose(); _chunkTimer = null;
                if (_game.TimePolicy.Chunks == null || _game.NextChunkUtc is not { } next) return;
                var wait = next - Clock.GetUtcNow().UtcDateTime;
                _chunkTimer = Clock.CreateTimer(_ => ProcessDueChunks(), null,
                    wait < TimeSpan.Zero ? TimeSpan.Zero : wait, Timeout.InfiniteTimeSpan);
            }
        }

        // Runs whatever is due: the chunk whose time has come and, per the catch-up setting, those missed while down.
        private void ProcessDueChunks()
        {
            lock (_chunkLock)
            {
                if (_game.TimePolicy.Chunks is not { } chunks) return;
                var now = Clock.GetUtcNow().UtcDateTime;
                if (_game.NextChunkUtc is not { } next)
                {
                    _game.NextChunkUtc = chunks.NextAfter(now);
                    ArmChunkTimer();
                    return;
                }
                if (_chunkRunning) return;   // due while one runs: picked up when it finishes
                if (now < next) { ArmChunkTimer(); return; }

                // Count the missed slots only up to the cap (that is all RunAll uses), and jump straight to the first slot
                // after now, so the cap applies once per downtime however long it was.
                int slots = 0;
                var missed = next;
                while (missed <= now && slots < chunks.MaxCatchUpChunks) { slots++; missed = chunks.NextAfter(missed); }
                var after = chunks.NextAfter(now);
                int run = chunks.CatchUp switch
                {
                    ChunkCatchUp.RunAll => slots,
                    ChunkCatchUp.RunOne => 1,
                    _ => now - next <= OnTimeGrace ? 1 : 0,
                };
                _game.NextChunkUtc = after;
                _chunksToRun = Math.Max(0, run - 1);
                ArmChunkTimer();
                if (run > 0) BeginChunk(); else BroadcastPauseStatus();
            }
        }

        private void BeginChunk()
        {
            lock (_chunkLock)
            {
                if (_game.TimePolicy.Chunks is not { } chunks) return;
                var tp = _game.TimePulse;
                lock (_pauseLock) _locked.Clear();
                ClearPauseTracking();
                _chunkRunning = true;
                tp.RunUntil = tp.GameGlobalDateTime + chunks.GameTime;
                tp.StartTime();
            }
            BroadcastTimeChanged();
            BroadcastPauseStatus();
        }

        // After a stop: if the chunk reached its end, close it and go on to a queued catch-up chunk or whatever is next due.
        private void OnChunkClockStopped()
        {
            if (!_chunkRunning) return;
            var tp = _game.TimePulse;
            if (tp.LastFault != null || tp.RunUntil is not { } until || tp.GameGlobalDateTime < until) return;   // halted mid-chunk
            lock (_chunkLock)
            {
                _chunkRunning = false;
                tp.RunUntil = null;
                tp.ForgetHaltReasons();
                ClearPauseTracking();
                lock (_pauseLock) _locked.Clear();
                if (_chunksToRun > 0)
                {
                    _chunksToRun--;
                    BeginChunk();
                    return;
                }
            }
            BroadcastPauseStatus();
            ProcessDueChunks();
        }

        private void HandleChunkAction(PlayerSession session, bool host, TimeControlAction action)
        {
            if (_game.TimePolicy.Chunks == null) return;
            if (action == TimeControlAction.RunChunkNow)
            {
                if (host && !_chunkRunning) ConsumeNextSlotAndBegin();
                return;
            }
            if (_sessions[session.SessionId].IsSpaceMaster || !_game.IsHumanFaction(session.FactionId) || _chunkRunning) return;
            lock (_pauseLock)
            {
                if (action == TimeControlAction.LockIn) _locked.Add(session.FactionId);
                else _locked.Remove(session.FactionId);
            }
            BroadcastPauseStatus();
            if (action == TimeControlAction.LockIn) CheckEarlyStart();
        }

        // An early run (all locked in, or the host's Run now) uses up the next scheduled slot.
        private void ConsumeNextSlotAndBegin()
        {
            lock (_chunkLock)
            {
                if (_game.TimePolicy.Chunks is not { } chunks || _chunkRunning) return;
                var now = Clock.GetUtcNow().UtcDateTime;
                var slot = _game.NextChunkUtc ?? chunks.NextAfter(now);
                _game.NextChunkUtc = chunks.NextAfter(slot > now ? slot : now);
                _chunksToRun = 0;
                ArmChunkTimer();
                BeginChunk();
            }
        }

        private void CheckEarlyStart()
        {
            if (_game.TimePolicy.Chunks is not { StartEarlyWhenAllLocked: true } || _chunkRunning) return;
            var connected = ConnectedHumanFactions();
            bool all; lock (_pauseLock) all = connected.Count > 0 && connected.All(_locked.Contains);
            if (all) ConsumeNextSlotAndBegin();
        }

        // ----- slowdown response (real time) -----

        // While slowed the clock runs at TimePolicy.SlowdownFactor of normal speed (MasterTimePulse.SpeedScale; the
        // player's tick length is never touched). It ends when the window runs out, when every connected human is ready,
        // when the host presses Start, or when anyone really stops the clock.
        private volatile bool _slowed;
        private DateTime _slowStartUtc, _slowUntilUtc;
        private ITimer? _slowTimer;
        private long _slowGeneration;

        // Called by the pulse after an allowed halt is recorded. True = handled here, do not stop the clock.
        private bool OnHaltRequested(int factionId, Pulsar4X.Events.Event reason)
        {
            var policy = _game.TimePolicy;
            if (policy.Chunks != null && !_chunkRunning)
            {
                _game.TimePulse.ForgetHaltReasons();   // between chunks the clock is held anyway; nothing to stop or time out
                return true;
            }
            if (policy.Chunks != null && _chunkRunning)
            {
                // Inside a chunk the schedule says what an event does; the Response setting is for free running.
                switch (policy.Chunks.OnEvent)
                {
                    case ChunkEventBehaviour.Ignore:
                        _game.TimePulse.ForgetHaltReasons();   // logged by the faction, nothing more
                        return true;
                    case ChunkEventBehaviour.PauseUntilReadyOrTimeout:
                        RestartMaxPauseIfAlreadyStopped();
                        return false;
                }
            }
            else if (policy.Response != HaltResponse.Slowdown)
            {
                RestartMaxPauseIfAlreadyStopped();
                return false;
            }
            var now = Clock.GetUtcNow().UtcDateTime;
            DateTime until;
            lock (_pauseLock)
            {
                if (!_slowed)
                {
                    _slowStartUtc = now;
                    until = now.AddSeconds(policy.SlowdownRealSeconds);
                }
                else
                {
                    // A further halt extends the window, only within the max-pause cap; with none set it does not extend.
                    until = _slowUntilUtc;
                    if (policy.MaxPauseRealMinutes is { } cap)
                    {
                        var capped = _slowStartUtc.AddMinutes(cap);
                        var wanted = now.AddSeconds(policy.SlowdownRealSeconds);
                        until = wanted < capped ? wanted : capped;
                        if (until < _slowUntilUtc) until = _slowUntilUtc;
                    }
                }
                _ready.Clear();   // Ready resets with each new halt, as for a stop
                _slowTimer?.Dispose();
                long generation = ++_slowGeneration;
                _slowUntilUtc = until;
                _game.TimePulse.SpeedScale = policy.SlowdownFactor;
                _slowed = true;
                var wait = until - now;
                _slowTimer = Clock.CreateTimer(_ => { if (generation == _slowGeneration) EndSlowdown(clearReasons: true); },
                    null, wait < TimeSpan.Zero ? TimeSpan.Zero : wait, Timeout.InfiniteTimeSpan);
            }
            BroadcastPauseStatus();
            return true;
        }

        // The window's length changed mid-slowdown: it now runs that long from the change (never past the max-pause cap).
        private void RearmSlowdownWindow(TimePolicy policy)
        {
            var now = Clock.GetUtcNow().UtcDateTime;
            lock (_pauseLock)
            {
                if (!_slowed) return;
                var until = now.AddSeconds(policy.SlowdownRealSeconds);
                if (policy.MaxPauseRealMinutes is { } cap)
                {
                    var capped = _slowStartUtc.AddMinutes(cap);
                    if (until > capped) until = capped < now ? now : capped;
                }
                _slowTimer?.Dispose();
                long generation = ++_slowGeneration;
                _slowUntilUtc = until;
                _slowTimer = Clock.CreateTimer(_ => { if (generation == _slowGeneration) EndSlowdown(clearReasons: true); },
                    null, until - now, Timeout.InfiniteTimeSpan);
            }
        }

        // A further halt while the clock is already stopped is a new stop: the max-pause countdown starts again from it.
        private void RestartMaxPauseIfAlreadyStopped()
        {
            if (_game.TimePulse.IsRunning || _slowed) return;   // a stop in progress arms it when the clock has stopped
            ArmAutoResume();
            BroadcastPauseStatus();
        }

        // Back to full speed, forgetting the halt reasons (the halt is over, however it ended).
        private void EndSlowdown(bool clearReasons)
        {
            lock (_pauseLock)
            {
                if (!_slowed) return;
                _slowed = false;
                _slowTimer?.Dispose();
                _slowTimer = null;
                _slowGeneration++;
                _ready.Clear();
                _game.TimePulse.SpeedScale = 1.0;
            }
            if (clearReasons) _game.TimePulse.ForgetHaltReasons();
            BroadcastPauseStatus();
        }

        // ----- max pause (real time) -----

        /// <summary>Real-time source for the max-pause countdown. Tests replace it.</summary>
        public TimeProvider Clock { get; set; } = TimeProvider.System;

        private ITimer? _autoResumeTimer;
        private DateTime? _autoResumeAtUtc;
        private long _stopGeneration;

        // A stop counts toward max pause when a human faction's event halt caused it, or a guest paused by hand.
        // The host's own manual pause never does (decided 4 Dec 2026), and neither does a stop by nobody (the SM, a fault).
        private bool StopCountsTowardMaxPause()
        {
            var tp = _game.TimePulse;
            if (tp.IsRunning || _game.TimePolicy.MaxPauseRealMinutes == null) return false;
            if (tp.PausedFactionIds().Any(_game.IsHumanFaction)) return true;
            int manual;
            lock (_pauseLock) manual = _manualPauser;
            return manual >= 0 && manual != _game.EffectiveHostFactionId;
        }

        // (Re)start the countdown from now for the stop in progress, replacing any earlier one.
        private void ArmAutoResume()
        {
            CancelAutoResume();
            if (!StopCountsTowardMaxPause()) return;
            var now = Clock.GetUtcNow().UtcDateTime;
            var at = now.AddMinutes(_game.TimePolicy.MaxPauseRealMinutes!.Value);
            lock (_pauseLock)
            {
                long generation = ++_stopGeneration;
                _autoResumeAtUtc = at;
                _autoResumeTimer = Clock.CreateTimer(_ => AutoResume(generation), null, at - now, Timeout.InfiniteTimeSpan);
            }
        }

        private void CancelAutoResume()
        {
            lock (_pauseLock)
            {
                _autoResumeTimer?.Dispose();
                _autoResumeTimer = null;
                _autoResumeAtUtc = null;
                _stopGeneration++;
            }
        }

        // The limit ran out: resume as if everyone were ready. Only for the stop that armed it, and only once.
        private void AutoResume(long generation)
        {
            lock (_pauseLock)
            {
                if (generation != _stopGeneration || _autoResumeAtUtc == null) return;
                _autoResumeAtUtc = null;
            }
            var tp = _game.TimePulse;
            if (tp.IsRunning) return;
            ClearPauseTracking();
            tp.StartTime();
            BroadcastTimeChanged();
            BroadcastPauseStatus();
        }

        // Host = the space-master session, the host faction, or anyone when no human is recorded
        // (headless / tests). Everyone else may pause (if allowed) but not start, step or change speed.
        private bool IsHost(PlayerSession session)
            => _sessions.TryGetValue(session.SessionId, out var rec)
               && (rec.IsSpaceMaster || rec.IsAdmin || !_game.HasHumanFaction || rec.FactionId == _game.EffectiveHostFactionId);

        // Who stopped the clock by hand, and who has said they are ready to resume after an event halt.
        private readonly object _pauseLock = new();
        private int _manualPauser = -1;
        private readonly HashSet<int> _ready = new();

        private HashSet<int> ConnectedHumanFactions()
            => _sessions.Values.Where(r => !r.IsSpaceMaster && _game.IsHumanFaction(r.FactionId)).Select(r => r.FactionId).ToHashSet();

        private PauseStatus BuildPauseStatus(int viewerFactionId)
        {
            var core = BuildCorePauseStatus(viewerFactionId);
            if (_game.TimePolicy.Chunks is not { } chunks) return core;
            var connected = ConnectedHumanFactions();
            HashSet<int> locked; lock (_pauseLock) locked = _locked.ToHashSet();
            PauseParticipant P(int id) => new(id, _game.Factions.TryGetValue(id, out var f) ? f.GetName(viewerFactionId) : id.ToString());
            var status = new ChunkStatus(_chunkRunning, _game.NextChunkUtc, chunks.GameTime,
                connected.Where(locked.Contains).OrderBy(i => i).Select(P).ToList(),
                connected.Where(i => !locked.Contains(i)).OrderBy(i => i).Select(P).ToList(),
                chunks.StartEarlyWhenAllLocked, _chunksToRun);
            return core with { Chunk = status, ServerNowUtc = core.ServerNowUtc ?? Clock.GetUtcNow().UtcDateTime };
        }

        private PauseStatus BuildCorePauseStatus(int viewerFactionId)
        {
            var tp = _game.TimePulse;
            if (tp.IsRunning && !_slowed) return PauseStatus.Running;
            if (!tp.IsRunning && _slowed) EndSlowdown(clearReasons: true);   // stale: the stop has not been reported yet
            var byEvent = tp.PausedFactionIds().Where(_game.IsHumanFaction).ToList();
            var connected = ConnectedHumanFactions();
            int manual; HashSet<int> ready;
            lock (_pauseLock) { manual = _manualPauser; ready = _ready.ToHashSet(); }
            var by = byEvent.ToList();
            if (manual >= 0 && !by.Contains(manual)) by.Add(manual);
            PauseParticipant P(int id) => new(id, _game.Factions.TryGetValue(id, out var f) ? f.GetName(viewerFactionId) : id.ToString());
            bool waiting = byEvent.Count > 0;
            int? votesFor = null, votesOf = null;
            if (waiting && _game.TimePolicy.Trigger == HaltTrigger.Majority
                && tp.GetPauseReason(byEvent[0]) is { } firstReason)
                (votesFor, votesOf) = _game.HaltVotes(firstReason.Event.EventType);
            DateTime? resumeAt;
            lock (_pauseLock) resumeAt = _autoResumeAtUtc;
            if (_slowed)
            {
                DateTime until; lock (_pauseLock) until = _slowUntilUtc;
                return new PauseStatus(false, by.Select(P).ToList(), true,
                    connected.Where(ready.Contains).OrderBy(i => i).Select(P).ToList(),
                    connected.Where(i => !ready.Contains(i)).OrderBy(i => i).Select(P).ToList(),
                    null, Clock.GetUtcNow().UtcDateTime, votesFor, votesOf, true, until);
            }
            return new PauseStatus(true,
                by.Select(P).ToList(), waiting,
                connected.Where(ready.Contains).OrderBy(i => i).Select(P).ToList(),
                waiting ? connected.Where(i => !ready.Contains(i)).OrderBy(i => i).Select(P).ToList() : Array.Empty<PauseParticipant>(),
                resumeAt, resumeAt == null ? null : Clock.GetUtcNow().UtcDateTime, votesFor, votesOf);
        }

        private void BroadcastPauseStatus()
        {
            foreach (var sub in SnapshotSubscriptions())
                sub.Send(new GameEventEnvelope(GameEventType.PauseStatusChanged, PauseStatus: BuildPauseStatus(sub.FactionId)));
        }

        // After an event halt, once every connected human faction is ready the server resumes the clock.
        // A host Start always works without waiting. Nobody connected means nobody to wait for, so no auto-start.
        private void ResumeIfAllReady()
        {
            var tp = _game.TimePulse;
            if (tp.IsRunning) return;
            if (!tp.PausedFactionIds().Any(_game.IsHumanFaction)) return;
            var connected = ConnectedHumanFactions();
            bool all;
            lock (_pauseLock) all = connected.Count > 0 && connected.All(_ready.Contains);
            if (!all) return;
            ClearPauseTracking();
            tp.StartTime();
        }

        private void ClearPauseTracking()
        {
            lock (_pauseLock) { _manualPauser = -1; _ready.Clear(); }
            CancelAutoResume();
        }

        public void SetTimeControl(PlayerSession session, TimeControlRequest request)
        {
            if (request is null || !IsValidSession(session) || RealtimeRefuses(session)) return;
            bool host = IsHost(session);
            if (request.Action == TimeControlAction.ReadyToResume)
            {
                // Only a connected human player, and only while the clock is stopped on an event halt.
                if (_sessions[session.SessionId].IsSpaceMaster || !_game.IsHumanFaction(session.FactionId)) return;
                if (_slowed)
                {
                    // Ready while slowed: when every connected human is, the slowdown ends at once.
                    lock (_pauseLock) _ready.Add(session.FactionId);
                    var present = ConnectedHumanFactions();
                    bool everyone; lock (_pauseLock) everyone = present.Count > 0 && present.All(_ready.Contains);
                    if (everyone) EndSlowdown(clearReasons: true); else BroadcastPauseStatus();
                    return;
                }
                if (_game.TimePulse.IsRunning || !_game.TimePulse.PausedFactionIds().Any(_game.IsHumanFaction)) return;
                lock (_pauseLock) _ready.Add(session.FactionId);
                BroadcastPauseStatus();
                ResumeIfAllReady();
                if (_game.TimePulse.IsRunning) { BroadcastTimeChanged(); BroadcastPauseStatus(); }
                return;
            }
            if (request.Action is TimeControlAction.LockIn or TimeControlAction.Unlock or TimeControlAction.RunChunkNow)
            {
                HandleChunkAction(session, host, request.Action);
                return;
            }
            if (_game.TimePolicy.Chunks != null)
            {
                // Simultaneous turns: no free pausing or stepping; only a chunk the host (or an event stop) left halted resumes.
                if (request.Action is TimeControlAction.Pause or TimeControlAction.StepOnce) return;
                if (request.Action == TimeControlAction.Start && !_chunkRunning) return;
            }
            if (request.Action == TimeControlAction.Pause ? !(host || GuestsMayPause) : !host) return;
            // Reject nonsense values before they reach the clock.
            static bool BadSpan(TimeSpan? t) => t is { } v && (v <= TimeSpan.Zero || v > MaxRequestedTickLength);
            if (BadSpan(request.TickLength) || BadSpan(request.StepLength)) return;
            if (request.TickFrequency is { } f && f < TimeSpan.Zero) return;
            var tp = _game.TimePulse;
            switch (request.Action)
            {
                case TimeControlAction.Pause:
                    if (tp.IsRunning && _game.IsHumanFaction(session.FactionId))
                        lock (_pauseLock) _manualPauser = session.FactionId;
                    tp.PauseTime();
                    break;
                case TimeControlAction.Start:
                    EndSlowdown(clearReasons: true);   // the host overrides a slowdown like it overrides waiting
                    ClearPauseTracking();
                    tp.StartTime();
                    break;
                case TimeControlAction.SetTickLength:
                    if (request.TickLength is { } tickLength) tp.Ticklength = tickLength;
                    break;
                case TimeControlAction.SetTickFrequency:
                    if (request.TickFrequency is { } tickFrequency) tp.TickFrequency = tickFrequency;
                    break;
                case TimeControlAction.StepOnce:
                    ClearPauseTracking();
                    if (request.StepLength is { } step) tp.TimeStep(tp.GameGlobalDateTime + step);
                    else tp.TimeStep();
                    break;
            }

            // Control changes (pause/start/speed/tick settings) don't advance the date, so push a
            // TimeChanged delta here too. A step that does advance the date also fires the date event,
            // which is fine — clients just apply the latest snapshot.
            BroadcastTimeChanged();
            if (request.Action is TimeControlAction.Start or TimeControlAction.StepOnce)
                BroadcastPauseStatus();
        }

        // Control changes (pause/start/speed/tick) don't move the economy, so push only the clock.
        private void BroadcastTimeChanged()
        {
            var evt = new GameEventEnvelope(GameEventType.TimeChanged, Time: _projector.ProjectTime());
            foreach (var sub in SnapshotSubscriptions())
                sub.Send(evt);
        }

        // A clock advance refreshes the time plus each subscriber's per-faction snapshots: the
        // (funds-bearing) faction, the fleet hierarchy (order progress, locations, and ship
        // membership all evolve as the simulation runs), and research (progress accrues per tick).
        private void OnGlobalDateChanged()
        {
            ServiceSmSnapshotWaiters();   // an Observe snapshot waits for this step boundary
            NoteWhoPlays();
            var time = new GameEventEnvelope(GameEventType.TimeChanged, Time: _projector.ProjectTime());
            // A ship whose damage engine state goes on with game time (a fire aboard, a hull venting) is brought up to now
            // before its faction's ships are pushed (DamageService.BringUpToDate).
            foreach (int factionId in SnapshotSubscriptions().Select(s => s.FactionId).Distinct())
                _game.Damage.BringUpToDate(factionId);
            foreach (var sub in SnapshotSubscriptions())
            {
                sub.Send(time);
                var faction = _projector.ProjectFaction(sub.FactionId);
                if (faction != null)
                    sub.Send(new GameEventEnvelope(GameEventType.FactionChanged, Faction: faction));
                sub.Send(FleetsEnvelope(sub.FactionId));
                var research = _projector.ProjectResearch(sub.FactionId);
                if (research != null)
                    sub.Send(new GameEventEnvelope(GameEventType.ResearchChanged, Research: research));
                var commanders = _projector.ProjectCommanders(sub.FactionId);
                if (commanders != null)
                    sub.Send(new GameEventEnvelope(GameEventType.CommandersChanged, Commanders: commanders, FreeAgents: _projector.ProjectFreeAgents(sub.FactionId)));
                sub.Send(StancesEnvelope(sub.FactionId));
                // A tutorial step that waits for the clock finishes here, before its faction's comms are pushed.
                if (_game.Factions.TryGetValue(sub.FactionId, out var factionEntity))
                {
                    Pulsar4X.Comms.TutorialDirector.Check(factionEntity, _game.TimePulse.GameGlobalDateTime);
                    // A lesson waiting for the first-steps tutorial to end is shown here; one whose reason has gone is put away.
                    Pulsar4X.Comms.TutorialLessons.Check(factionEntity, _game.TimePulse.GameGlobalDateTime);
                }
                sub.Send(CommsEnvelope(sub.FactionId));
                RefreshColonies(sub);
                RefreshMovers(sub);
            }
        }

        // Colony economics (population, stockpiles, mining, infrastructure) and the planet beneath
        // (mineral depletion) mutate every econ tick without engine messages. Colonies are few, so
        // re-push them (and their planets) whole each clock advance until generic change-tracking exists.
        private void RefreshColonies(ServerSubscription sub)
        {
            if (!_game.Factions.TryGetValue(sub.FactionId, out var faction)) return;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) return;

            foreach (var colony in info.Colonies)
            {
                if (!colony.IsValid) continue;
                PushEntityRefresh(colony, sub.FactionId);

                if (!colony.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Colonies.ColonyInfoDB));
                var planet = colonyInfoDB?.PlanetEntity;
                if (planet != null && planet.IsValid)
                    PushEntityRefresh(planet, sub.FactionId);
            }
        }

        // Keplerian movement is propagated client-side from OrbitView elements, but warp and
        // newtonian thrust aren't predictable from a snapshot — re-push those movers each clock
        // advance so their PositionView is at most a tick old.
        private void RefreshMovers(ServerSubscription sub)
        {
            if (!_game.Factions.TryGetValue(sub.FactionId, out var faction)) return;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) return;

            foreach (var systemId in info.KnownSystems)
            {
                var system = _game.Systems.FirstOrDefault(s => s.ID == systemId);
                if (system == null) continue;

                foreach (var mover in system.GetAllEntitiesWithDataBlob<Pulsar4X.Movement.WarpMovingDB>())
                    if (mover.FactionOwnerID == sub.FactionId)
                        PushEntityRefresh(mover, sub.FactionId);
                foreach (var mover in system.GetAllEntitiesWithDataBlob<Pulsar4X.Movement.NewtonMoveDB>())
                    if (RefreshesFor(mover, sub.FactionId))
                        PushEntityRefresh(mover, sub.FactionId);
                foreach (var mover in system.GetAllEntitiesWithDataBlob<Pulsar4X.Movement.NewtonSimpleMoveDB>())
                    if (mover.FactionOwnerID == sub.FactionId)
                        PushEntityRefresh(mover, sub.FactionId);
                foreach (var beam in system.GetAllEntitiesWithDataBlob<Pulsar4X.Weapons.BeamInfoDB>())
                    if (RefreshesFor(beam, sub.FactionId))
                        PushEntityRefresh(beam, sub.FactionId);
                foreach (var salvo in system.GetAllEntitiesWithDataBlob<Pulsar4X.Weapons.KineticSalvoDB>())
                    if (RefreshesFor(salvo, sub.FactionId))
                        PushEntityRefresh(salvo, sub.FactionId);
                // Energy generation/storage evolves through engine-scheduled interrupts with no
                // message; re-push so the power display's plot stays current.
                foreach (var generator in system.GetAllEntitiesWithDataBlob<Pulsar4X.Energy.EnergyGenAbilityDB>())
                    if (generator.FactionOwnerID == sub.FactionId)
                        PushEntityRefresh(generator, sub.FactionId);
            }
        }

        // The fleet hierarchy is always pushed whole (root fleets + unattached ships) — it's small,
        // and a self-contained replacement keeps the client's apply logic trivial.
        private GameEventEnvelope FleetsEnvelope(int factionId)
        {
            var (fleets, unattached) = _projector.ProjectFleetHierarchy(factionId);
            return new GameEventEnvelope(GameEventType.FleetsChanged, Fleets: fleets, UnattachedShips: unattached);
        }

        // ----- commands -----

        public TripPreview PreviewMove(PlayerSession session, int shipId, int bodyId, MoveOrderOptions? options = null)
        {
            if (!IsValidSession(session))
                return TripPreview.None(InvalidSession);
            if (!_game.GlobalManager.TryGetGlobalEntityById(shipId, out var ship)
                || ship.FactionOwnerID != session.FactionId)
                return TripPreview.None("ship not found");
            // A target the faction can't see is "not found", the same answer as one that doesn't exist.
            if (!_game.GlobalManager.TryGetGlobalEntityById(bodyId, out var body)
                || body.Manager == null
                || !body.Manager.IsEntityVisibleToFaction(body, session.FactionId))
                return TripPreview.None("target not found");
            return MovePlanner.Preview(ship, body, ship.StarSysDateTime, options);
        }

        public GoodAppraisal AppraiseGood(PlayerSession session, int colonyId, string cargoId, long quantity = 1)
        {
            if (!IsValidSession(session))
                return GoodAppraisal.None(cargoId ?? "", cargoId ?? "", quantity, InvalidSession);
            if (!_game.GlobalManager.TryGetGlobalEntityById(colonyId, out var colony))
                return GoodAppraisal.None(cargoId ?? "", cargoId ?? "", quantity, "colony not found");
            if (colony.FactionOwnerID != session.FactionId)
                return GoodAppraisal.None(cargoId ?? "", cargoId ?? "", quantity, "colony not found");
            return Pulsar4X.Logistics.MarketAppraisal.Appraise(_game, colony, cargoId, quantity);
        }

        public PriceIntelView GetPriceIntel(PlayerSession session, int colonyId)
        {
            if (!IsValidSession(session))
                return PriceIntelView.Locked(-1, InvalidSession);
            if (!_game.GlobalManager.TryGetGlobalEntityById(colonyId, out var colony))
                return PriceIntelView.Locked(-1, "colony not found");
            if (colony.FactionOwnerID != session.FactionId)
                return PriceIntelView.Locked(-1, "colony not found");
            return Pulsar4X.Logistics.PriceIntel.For(_game, colony);
        }

        public ProfitHintsView GetProfitHints(PlayerSession session, int colonyId)
        {
            if (!IsValidSession(session))
                return ProfitHintsView.Locked(-1, InvalidSession);
            if (!_game.GlobalManager.TryGetGlobalEntityById(colonyId, out var colony))
                return ProfitHintsView.Locked(-1, "colony not found");
            if (colony.FactionOwnerID != session.FactionId)
                return ProfitHintsView.Locked(-1, "colony not found");
            return Pulsar4X.Logistics.ProfitHints.For(_game, colony);
        }

        public GoodInfoView? GetGoodInfo(PlayerSession session, string goodId, int? placeId)
        {
            if (string.IsNullOrEmpty(goodId) || !_game.Factions.TryGetValue(session.FactionId, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return null;
            // Somebody else's place, or one that is gone, gives the page without a place.
            Entity? place = null;
            if (placeId is { } id && _game.GlobalManager.TryGetGlobalEntityById(id, out var found) && found.FactionOwnerID == session.FactionId)
                place = found;
            return Pulsar4X.Industry.GoodSources.For(_game, info, place, goodId);
        }

        public ShipMapModel? GetShipModel(PlayerSession session, int shipId)
        {
            if (!IsValidSession(session))
                return null;
            // Any ship the map shows: its hull outline is in the snapshot already. A ship this faction cannot see is
            // not answered (a joined player may ask for any id).
            if (!_game.GlobalManager.TryGetGlobalEntityById(shipId, out var ship)
                || ship.Manager == null || !ship.Manager.IsEntityVisibleToFaction(ship, session.FactionId)
                || !ship.TryGetDataBlob<Pulsar4X.Ships.ShipInfoDB>(out var info) || info.Design == null)
                return null;
            return Pulsar4X.Damage.ShipMapModels.Of(info.Design, _game.StartingGameData);
        }

        public ShipMapModel? GetDesignModel(PlayerSession session, string designId)
        {
            if (!_game.Factions.TryGetValue(session.FactionId, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info) || !info.ShipDesigns.TryGetValue(designId, out var design))
                return null;
            design.GetOrCreateLayout(_game.StartingGameData);
            return Pulsar4X.Damage.ShipMapModels.Of(design, _game.StartingGameData);
        }

        public TransferWindowTable PreviewTransferWindows(PlayerSession session, string systemId, int? originBodyId = null)
        {
            int asked = originBodyId ?? -1;
            if (!IsValidSession(session) || !_game.Factions.TryGetValue(session.FactionId, out var faction))
                return TransferWindowTable.None(systemId ?? "", asked, InvalidSession);
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            if (systemId == null || !info.KnownSystems.Contains(systemId))
                return TransferWindowTable.None(systemId ?? "", asked, "system not known");

            // Same notion of "known" as the System window: the system projection's visible entities.
            var system = _game.Systems.FirstOrDefault(s => s.ID == systemId);
            if (system == null)
                return TransferWindowTable.None(systemId, asked, "system not known");
            system.SetupDefaultNeutralEntitiesForFaction(session.FactionId);
            var known = new HashSet<int>();
            foreach (var visible in system.GetFilteredEntities(
                         EntityFilter.Friendly | EntityFilter.Neutral | EntityFilter.Hostile, session.FactionId))
                known.Add(visible.Id);

            Entity? origin = null;
            if (originBodyId is { } id)
            {
                if (known.Contains(id) && _game.GlobalManager.TryGetGlobalEntityById(id, out var body) && body.Manager?.ManagerID == systemId)
                    origin = body;
            }
            else
            {
                // The start colony is the faction's first colony; otherwise its first colony in this system.
                foreach (var colony in info.Colonies)
                {
                    if (colony.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfo)
                        && colonyInfo.PlanetEntity.Manager?.ManagerID == systemId)
                    {
                        origin = colonyInfo.PlanetEntity;
                        break;
                    }
                }
            }
            if (origin == null)
                return TransferWindowTable.None(systemId, asked, originBodyId == null ? "no colony in this system" : "origin body not found in this system");

            // The engine table is faction-neutral body data. Visibility and survey state are applied here,
            // per faction, so neither belongs in the cache key and a survey shows up on the next call.
            var table = TransferWindowQuery.Get(origin);
            var rows = new List<TransferWindowEstimate>(table.Targets.Count);
            foreach (var row in table.Targets)
            {
                if (!known.Contains(row.TargetId) || !_game.GlobalManager.TryGetGlobalEntityById(row.TargetId, out var target))
                    continue;
                // Same rule as the System window (TransferWindowUi.IsUnsurveyed): a geo-surveyable body whose survey is not complete.
                bool surveyed = !target.TryGetDataBlob<GeoSurveyableDB>(out var geo)
                    || geo.IsSurveyComplete(session.FactionId);
                rows.Add(row with { TargetName = target.GetName(session.FactionId), Surveyed = surveyed });
            }
            return table with { Targets = rows };
        }

        public DeltaVMapView PreviewDeltaVMap(PlayerSession session, string systemId)
        {
            if (!IsValidSession(session) || !_game.Factions.TryGetValue(session.FactionId, out var faction))
                return DeltaVMapView.None(systemId ?? "", InvalidSession);
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var system = systemId == null || !info.KnownSystems.Contains(systemId) ? null : _game.Systems.FirstOrDefault(s => s.ID == systemId);
            if (system == null)
                return DeltaVMapView.None(systemId ?? "", "system not known");
            system.SetupDefaultNeutralEntitiesForFaction(session.FactionId);
            var known = new HashSet<int>();
            foreach (var visible in system.GetFilteredEntities(
                         EntityFilter.Friendly | EntityFilter.Neutral | EntityFilter.Hostile, session.FactionId))
                known.Add(visible.Id);

            // As the transfer windows: the faction's first colony in this system; else the system's largest planet.
            Entity? origin = null;
            foreach (var colony in info.Colonies)
            {
                if (colony.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfo) && colonyInfo.PlanetEntity.Manager?.ManagerID == systemId)
                {
                    origin = colonyInfo.PlanetEntity;
                    break;
                }
            }
            origin ??= system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                .Where(b => known.Contains(b.Id) && (b.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB) ? systemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType != BodyType.Moon
                            && (b.TryGetDataBlob<SystemBodyInfoDB>(out var bSystemBodyInfoDB) ? bSystemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType != BodyType.Asteroid && (b.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB2) ? systemBodyInfoDB2 : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType != BodyType.Comet
                            && b.HasDataBlob<MassVolumeDB>())
                .OrderByDescending(b => (b.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB) ? massVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).MassDry)
                .FirstOrDefault();
            if (origin == null)
                return DeltaVMapView.None(systemId!, "no planet known in this system");

            var map = Pulsar4X.Galaxy.DeltaVMap.Build(origin, session.FactionId);
            return map with { Bodies = map.Bodies.Where(b => known.Contains(b.BodyId)).ToList() };
        }

        public GroundForcesView GetGroundForces(PlayerSession session) => _ground.Forces(session.FactionId);

        public GroundMarchForecast PreviewMarch(PlayerSession session, int armyId, int colonyId)
            => _game.GlobalManager.TryGetGlobalEntityById(armyId, out var army) && army.FactionOwnerID == session.FactionId && _game.GlobalManager.TryGetGlobalEntityById(colonyId, out var colony)
                ? GroundCombat.MarchForecast.Of(army, colony) : new GroundMarchForecast { Refusal = "There is no such army of yours, or no such colony." };

        public GroundDesignStats PreviewGroundDesign(PlayerSession session, GroundDesignSpec design) => GroundCombat.GroundDesigner.Stats(_game, session.FactionId, design);

        public GroundKitStats PreviewGroundKit(PlayerSession session, GroundKitSpec kit) => GroundCombat.GroundKitDesigner.Stats(_game, session.FactionId, kit);

        public GroundClashView GetGroundClash(PlayerSession session, int battleId, int clash) => _ground.Clash(session.FactionId, battleId, clash);

        public GroundInteriorView GetGroundInterior(PlayerSession session, int colonyId) => _interiors.Interior(session.FactionId, colonyId);

        public GroundHitView ReplayGroundHit(PlayerSession session, int battleId, int clash, int hitEvent) => _ground.Hit(session.FactionId, battleId, clash, hitEvent);

        public CommandResult SubmitCommand(PlayerSession session, GameCommand command)
        {
            if (command is null)
                return CommandResult.Reject("Null command.");

            if (!IsValidSession(session) || !_game.Factions.TryGetValue(session.FactionId, out var faction))
                return CommandResult.Reject(InvalidSession);

            // A host setting, not an entity command: no target to look up or own.
            if (command is SetTimePolicyCommand setPolicy)
                return SetTimePolicy(session, setPolicy);
            if (command is SetSmConsentPolicyCommand setSm)
                return SetSmConsentPolicy(session, setSm.Policy);
            if (command is SmConsentVoteCommand smVote)
                return SmVote(session, smVote);

            if (!_game.GlobalManager.TryGetGlobalEntityById(command.TargetEntityId, out var commanded))
                return CommandResult.Reject(NotControlled);   // same text as a foreign entity: no existence oracle

            // Uniform authorization: a faction may only command entities it owns — or itself (e.g.
            // CreateFleet targets the faction). (Commands with a secondary target — e.g. a move
            // destination — carry that as a separate DTO field, which the translator resolves; only
            // the commanded entity is ownership-checked here.)
            // BuyIntel targets the seller's office. Mutual Trade grants are the permission for that one command.
            // ClaimHaul targets the buyer's office too, and a bid-fill seal targets the buying office with the
            // session owning the seller. The translator checks the ship or the seller belongs to the session.
            if (commanded.Id != session.FactionId && commanded.FactionOwnerID != session.FactionId
                && !(command is BuyIntelCommand or ClaimHaulCommand
                    && commanded.HasDataBlob<LogiBaseDB>()
                    && FactionStanceRules.CanTrade(_game, session.FactionId, commanded.FactionOwnerID))
                && !(command is SealShipmentCommand { FillBid: true } fill
                    && commanded.HasDataBlob<LogiBaseDB>()
                    && _game.GlobalManager.TryGetGlobalEntityById(fill.SellerId, out var sealSeller)
                    && sealSeller.FactionOwnerID == session.FactionId
                    && FactionStanceRules.CanTrade(_game, session.FactionId, commanded.FactionOwnerID))
                // A hire from another faction's colony targets that colony. Recruitment.Hire checks knowledge, stance,
                // the candidate's wait and the fee.
                && !(command is HireCandidateCommand && commanded.HasDataBlob<Pulsar4X.Colonies.ColonyInfoDB>()))
                return CommandResult.Reject(NotControlled);

            // An order may make entities or designs, or publish, through the static id and event paths: on this
            // (the caller's) thread they work for this game, never for another game made or loaded here.
            CommandResult result;
            using (_game.EnterScope())
                result = _commands.Translate(faction, commanded, command);

            // Many instant orders (assign scientist, change funding, queue ops, …) mutate DataBlobs
            // without raising an engine message, so after any accepted command re-project the
            // commanded entity and push it — the client sees the effect without waiting for a tick.
            if (result.Accepted)
            {
                PushEntityRefresh(commanded, session.FactionId);
                if (command is BuyIntelCommand bought
                    && int.TryParse(bought.Subject, NumberStyles.Integer, CultureInfo.InvariantCulture, out int subjectId)
                    && _game.GlobalManager.TryGetGlobalEntityById(subjectId, out var subject))
                    PushEntityRefresh(subject, session.FactionId);

                if (command is SealShipmentCommand sealCmd)
                {
                    if (_game.GlobalManager.TryGetGlobalEntityById(sealCmd.SellerId, out var sealSource))
                        PushEntityRefresh(sealSource, session.FactionId);
                }
                if (command is ClaimHaulCommand claimed
                    && _game.GlobalManager.TryGetGlobalEntityById(claimed.ShipId, out var claimShip))
                    PushEntityRefresh(claimShip, session.FactionId);

                // A hire from another faction changes the foreign list every one of our colonies shows, and the home
                // faction's own view of that colony (its pool and population) and its funds.
                if (command is HireCandidateCommand && commanded.FactionOwnerID != session.FactionId)
                {
                    if (faction.TryGetDataBlob<FactionInfoDB>(out var hirerInfo))
                        foreach (var colony in hirerInfo.Colonies.ToList())
                            if (colony.IsValid && colony.FactionOwnerID == session.FactionId)
                                PushEntityRefresh(colony, session.FactionId);
                    PushEntityRefresh(commanded, commanded.FactionOwnerID);
                    PushFaction(session.FactionId);
                    PushFaction(commanded.FactionOwnerID);
                }

                // Assignment commands re-post commanders with no engine message; the roster is tiny,
                // so re-push it after every accepted command rather than special-casing them.
                PushCommanders(session.FactionId);

                // The scientist choosers read the research snapshot, not the roster, so a scientist hired, dismissed or
                // moved while paused has to be pushed there too.
                if (command is HireCandidateCommand { Role: Pulsar4X.Api.HireRole.LabTechnician } or HireFreeAgentCommand
                    or DismissCommanderCommand or AssignScientistCommand or UnassignScientistCommand)
                {
                    PushResearch(session.FactionId);
                    // A hire may take an empty lab, a dismissal empties one and a move empties the lab left behind.
                    foreach (var system in _game.Systems)
                        foreach (var lab in system.GetAllEntitiesWithDataBlob<Pulsar4X.Technology.ResearcherDB>())
                            if (lab.FactionOwnerID == session.FactionId && lab.Id != commanded.Id)
                                PushEntityRefresh(lab, session.FactionId);
                }

                if (command is SetFactionStanceCommand)
                    PushStances(session.FactionId);

                if (command is SetEventHaltCommand or SetContactPauseCommand)
                    PushFaction(session.FactionId);

                // A system named or renamed: the prompt queue rides the faction snapshot, and the new name is on the system
                // list, its stars and bodies and the jump points leading there (a rename message carries no system id, so
                // the systems are sent again whole).
                if (command is NameSystemCommand)
                {
                    PushFaction(session.FactionId);
                    PushKnownSystems(session.FactionId);
                }

                // A captain answers an order at once, paused or not.
                bool answered = _game.CaptainReports.Post(_game);
                // A tutorial step that waits for an order (a survey, a job, a seated head) finishes on the order, paused or not.
                // A lesson that waited is shown as soon as the first-steps tutorial ends or is skipped, paused or not.
                bool lessonChanged = Pulsar4X.Comms.TutorialLessons.Check(faction, _game.TimePulse.GameGlobalDateTime);
                if (answered || lessonChanged || command is MarkCommsReadCommand or DismissCommsCommand or StartTutorialCommand
                    or AdvanceTutorialCommand or SkipTutorialCommand or PostCommsPreviewCommand
                    or FinishTutorialLessonCommand or SkipTutorialLessonCommand
                    || Pulsar4X.Comms.TutorialDirector.Check(faction, _game.TimePulse.GameGlobalDateTime))
                    PushComms(session.FactionId);

                if (command is SetFactionGrantCommand grant)
                {
                    PushStances(session.FactionId);
                    PushStances(grant.OtherFactionId);
                    if (grant.Grant is FactionGrants.Trade or FactionGrants.Positions or FactionGrants.Sensors)
                    {
                        PushKnownSystems(session.FactionId);
                        PushKnownSystems(grant.OtherFactionId);
                    }
                }

                if (command is SetContactTrackCommand track)
                    PushContact(track.ContactEntityId, session.FactionId);
                else if (command is SetContactRangeAlertCommand rangeAlert)
                    PushContact(rangeAlert.ContactEntityId, session.FactionId);

                // Ship and component designs are saved on the faction, but each producer's
                // IndustryView contains its own projected design choices (build and upgrade lists).
                // Refresh those snapshots even while paused, rather than waiting for the next colony tick.
                if (command is SaveShipDesignCommand or DeleteShipDesignCommand or CreateComponentDesignCommand
                    or SetShipDesignObsoleteCommand or SetComponentDesignObsoleteCommand or DeleteComponentDesignCommand
                    or SetFactionProfileLibraryEnabledCommand)
                    PushProducerRefresh(session.FactionId);

                // Ships already flying wear a new livery at once, paused or not.
                if (command is SetFactionLiveryCommand)
                    PushShips(session.FactionId, null);
                else if (command is SaveShipDesignCommand { Livery: not null, DesignId: { Length: > 0 } designId })
                    PushShips(session.FactionId, designId);

                // A new component design also registers a research project for itself.
                // The obsolete flags and the ship designs are part of the design list.
                if (command is CreateComponentDesignCommand or SetComponentDesignObsoleteCommand or DeleteComponentDesignCommand
                    or SaveShipDesignCommand or DeleteShipDesignCommand or SetShipDesignObsoleteCommand
                    or SetFactionProfileLibraryEnabledCommand)
                    PushComponentDesigns(session.FactionId);
            }

            return result;
        }

        /// <summary>
        /// In-process bridge for the client-side interactive component designer: the faction's
        /// design-time state (unlocked data store, tech levels, missile designs). Deliberately NOT on
        /// <see cref="IGameServer"/> — the contract stays engine-type-free; a network adapter instead
        /// syncs this state to the client on connect (both DataBlobs are save-serializable).
        /// </summary>
        public (FactionInfoDB Info, FactionTechDB Techs)? GetFactionDesignData(PlayerSession session)
        {
            if (!IsValidSession(session) || !_game.Factions.TryGetValue(session.FactionId, out var faction)) return null;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) return null;
            if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) return null;
            return (info, techs);
        }

        /// <summary>
        /// The designer's data as a projected snapshot for a remote client (see <see cref="DesignDataProjection"/>).
        /// Null for an invalid session. Unlike <see cref="GetFactionDesignData"/> this never hands out live objects.
        /// </summary>
        public DesignDataSnapshot? GetDesignDataSnapshot(PlayerSession session)
        {
            if (!IsValidSession(session) || !_game.Factions.TryGetValue(session.FactionId, out var faction)) return null;
            if (_sessions[session.SessionId].IsSpaceMaster) return null;
            return faction.TryGetDataBlob<FactionInfoDB>(out var info) ? DesignDataProjection.Project(info) : null;
        }

        private void OnResearchCompleted(Event e)
        {
            if (e.FactionId is not int factionId) return;
            PushComponentDesigns(factionId);
            // A design the research unlocked joins the producers' build lists now.
            PushProducerRefresh(factionId);
        }

        /// <summary>Pushes a fresh snapshot of every production site the faction owns.</summary>
        private void PushProducerRefresh(int factionId)
        {
            foreach (var system in _game.Systems)
                foreach (var producer in system.GetAllEntitiesWithDataBlob<Pulsar4X.Industry.IndustryAbilityDB>())
                    if (producer.FactionOwnerID == factionId)
                        PushEntityRefresh(producer, factionId);
        }

        private void PushComponentDesigns(int factionId)
        {
            var designs = _projector.ProjectComponentDesigns(factionId);
            var research = _projector.ProjectResearch(factionId);
            foreach (var sub in SnapshotSubscriptions())
            {
                if (sub.FactionId != factionId) continue;
                if (designs != null)
                    sub.Send(new GameEventEnvelope(GameEventType.ComponentDesignsChanged, ComponentDesigns: designs));
                if (research != null)
                    sub.Send(new GameEventEnvelope(GameEventType.ResearchChanged, Research: research));
            }
        }

        private GameEventEnvelope CommsEnvelope(int factionId)
            => new(GameEventType.CommsChanged, Comms: _projector.ProjectComms(factionId));

        /// <summary>Send the faction's comms to its clients. Public for the host's dev tools, which change the tutorial without a command.</summary>
        public void PushComms(int factionId)
        {
            var evt = CommsEnvelope(factionId);
            foreach (var sub in SnapshotSubscriptions())
                if (sub.FactionId == factionId)
                    sub.Send(evt);
        }

        private GameEventEnvelope StancesEnvelope(int factionId)
            => new(GameEventType.StancesChanged, Stances: _projector.ProjectStances(factionId));

        private void PushStances(int factionId)
        {
            var evt = StancesEnvelope(factionId);
            foreach (var sub in SnapshotSubscriptions())
                if (sub.FactionId == factionId)
                    sub.Send(evt);
        }

        private void PushFaction(int factionId)
        {
            var faction = _projector.ProjectFaction(factionId);
            if (faction == null) return;
            var evt = new GameEventEnvelope(GameEventType.FactionChanged, Faction: faction);
            foreach (var sub in SnapshotSubscriptions())
                if (sub.FactionId == factionId)
                    sub.Send(evt);
        }

        /// <summary>
        /// Re-sends each system this faction already knows. A Trade or Ship-positions grant changes
        /// which entities belong in that snapshot, and the client replaces the system wholesale.
        /// </summary>
        private void PushKnownSystems(int factionId)
        {
            if (!_game.Factions.TryGetValue(factionId, out var faction))
                return;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.KnownSystems == null)
                return;

            foreach (var sub in SnapshotSubscriptions())
            {
                if (sub.FactionId != factionId)
                    continue;
                foreach (var systemId in info.KnownSystems)
                {
                    var system = _projector.ProjectSystem(systemId, factionId);
                    if (system != null)
                        sub.Send(new GameEventEnvelope(GameEventType.SystemRevealed, systemId, System: system));
                }
            }
        }

        private void PushResearch(int factionId)
        {
            var research = _projector.ProjectResearch(factionId);
            if (research == null) return;
            var evt = new GameEventEnvelope(GameEventType.ResearchChanged, Research: research);
            foreach (var sub in SnapshotSubscriptions())
                if (sub.FactionId == factionId)
                    sub.Send(evt);
        }

        private void PushCommanders(int factionId)
        {
            var commanders = _projector.ProjectCommanders(factionId);
            if (commanders == null) return;
            var evt = new GameEventEnvelope(GameEventType.CommandersChanged, Commanders: commanders, FreeAgents: _projector.ProjectFreeAgents(factionId));
            foreach (var sub in SnapshotSubscriptions())
                if (sub.FactionId == factionId)
                    sub.Send(evt);
        }

        /// <summary>Pushes a fresh snapshot of every ship the faction owns, or of those of one design.</summary>
        private void PushShips(int factionId, string? designId)
        {
            foreach (var system in _game.Systems)
                foreach (var ship in system.GetAllEntitiesWithDataBlob<Pulsar4X.Ships.ShipInfoDB>())
                    if (ship.FactionOwnerID == factionId && ship.TryGetDataBlob<Pulsar4X.Ships.ShipInfoDB>(out var info)
                        && (designId == null || info.Design?.UniqueID == designId))
                        PushEntityRefresh(ship, factionId);
        }

        private void PushEntityRefresh(Entity commanded, int factionId)
        {
            if (commanded.Manager is not StarSystem system) return;

            var evt = new GameEventEnvelope(GameEventType.EntityChanged, system.ID, commanded.Id, factionId,
                Entity: _projector.ProjectEntity(commanded, factionId));
            foreach (var sub in SnapshotSubscriptions())
                if (sub.FactionId == factionId)
                    sub.Send(evt);
        }

        /// <summary>Pushes a contact, live or ghost, again: what the faction asked of it changed (<see cref="ContactView.Tracked"/>).</summary>
        private void PushContact(int entityId, int factionId)
        {
            foreach (var system in _game.Systems)
            {
                if (_projector.ProjectShown(system, entityId, factionId) is not { } shown)
                    continue;
                var evt = new GameEventEnvelope(GameEventType.EntityChanged, system.ID, entityId, factionId, Entity: shown);
                foreach (var sub in SnapshotSubscriptions())
                    if (sub.FactionId == factionId)
                        sub.Send(evt);
            }
        }

        // ----- events -----

        public IDisposable Subscribe(PlayerSession session, Action<GameEventEnvelope> handler)
            => IsValidSession(session) && handler is not null
                ? new ServerSubscription(this, session, handler)
                : NullSubscription.Instance;

        private sealed class NullSubscription : IDisposable
        {
            public static readonly NullSubscription Instance = new();
            public void Dispose() { }
        }

        // Pushed to a subscriber immediately on Subscribe so the client gets its starting state with no
        // fetch: time + faction, then every system this faction already knows (with its visible
        // entities), then the fleet hierarchy. Thereafter deltas keep it current.
        private void PushInitialState(PlayerSession session, Action<GameEventEnvelope> sink, GameProjector? projector = null)
        {
            var _projector = projector ?? this._projector;   // SM snapshots pass a full-visibility projector
            sink(new GameEventEnvelope(GameEventType.TimeChanged, Time: _projector.ProjectTime()));
            sink(new GameEventEnvelope(GameEventType.TimePolicyChanged, Policy: _game.TimePolicy));
            PushInitialSmState(session, sink);
            var pause = BuildPauseStatus(session.FactionId);
            if (pause.PausedBy.Count > 0 || pause.Chunk != null)
                sink(new GameEventEnvelope(GameEventType.PauseStatusChanged, PauseStatus: pause));

            var faction = _projector.ProjectFaction(session.FactionId);
            if (faction != null)
                sink(new GameEventEnvelope(GameEventType.FactionChanged, Faction: faction));

            if (_game.Factions.TryGetValue(session.FactionId, out var factionEntity))
            {
                if (!factionEntity.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                foreach (var systemId in factionInfoDB.KnownSystems)
                {
                    var system = _projector.ProjectSystem(systemId, session.FactionId);
                    if (system != null)
                        sink(new GameEventEnvelope(GameEventType.SystemRevealed, systemId, System: system));
                }
            }

            sink(FleetsEnvelope(session.FactionId));

            var research = _projector.ProjectResearch(session.FactionId);
            if (research != null)
                sink(new GameEventEnvelope(GameEventType.ResearchChanged, Research: research));

            var designs = _projector.ProjectComponentDesigns(session.FactionId);
            if (designs != null)
                sink(new GameEventEnvelope(GameEventType.ComponentDesignsChanged, ComponentDesigns: designs));

            var commanders = _projector.ProjectCommanders(session.FactionId);
            if (commanders != null)
                sink(new GameEventEnvelope(GameEventType.CommandersChanged, Commanders: commanders, FreeAgents: _projector.ProjectFreeAgents(session.FactionId)));

            sink(StancesEnvelope(session.FactionId));
            // A save whose fluid tanks warning was already up before the lesson existed gets the lesson here, on load.
            if (_game.Factions.TryGetValue(session.FactionId, out var lessonFaction))
                Pulsar4X.Comms.TutorialLessons.Check(lessonFaction, _game.TimePulse.GameGlobalDateTime);
            sink(CommsEnvelope(session.FactionId));

            // The faction's persisted event log is the starting backlog; live events follow as
            // they happen (the subscription's EventManager bridge starts after this, so nothing
            // is double-delivered).
            if (_game.Factions.TryGetValue(session.FactionId, out var loggedFaction)
                && loggedFaction.TryGetDataBlob<FactionInfoDB>(out var loggedInfo)
                && loggedInfo.EventLog != null)
            {
                var backlog = loggedInfo.EventLog.GetEvents()
                    .Select(e => _projector.ProjectLogEvent(e, session.FactionId))
                    .ToList();
                if (backlog.Count > 0)
                    sink(new GameEventEnvelope(GameEventType.LogEvent, Log: backlog));
            }
        }

        /// <summary>
        /// One subscriber's live feed. Bridges the engine's <see cref="MessagePublisher"/> (faction-
        /// filtered) into self-contained <see cref="GameEventEnvelope"/>s — delegating to the server's
        /// <see cref="GameProjector"/> for payloads so the client needs no follow-up request — and
        /// registers for the global time/faction broadcast. Disposing unsubscribes and deregisters.
        /// </summary>
        private sealed class ServerSubscription : IDisposable
        {
            private static readonly (MessageTypes Msg, GameEventType Evt)[] Map =
            {
                (MessageTypes.EntityAdded, GameEventType.EntityAdded),
                (MessageTypes.EntityRemoved, GameEventType.EntityRemoved),
                (MessageTypes.EntityHidden, GameEventType.EntityHidden),
                (MessageTypes.EntityRevealed, GameEventType.EntityRevealed),
                (MessageTypes.StarSystemRevealed, GameEventType.SystemRevealed),
                (MessageTypes.EntityRenamed, GameEventType.EntityRenamed),
                (MessageTypes.DBAdded, GameEventType.EntityChanged),
                (MessageTypes.DBRemoved, GameEventType.EntityChanged),
                (MessageTypes.EntityChanged, GameEventType.EntityChanged),
                (MessageTypes.FleetReorganized, GameEventType.FleetsChanged),
                // Order-queue changes are carried on the fleet snapshot's order lists, so a queue
                // mutation re-pushes the whole fleet tree (same handling as a reorganisation).
                (MessageTypes.OrdersChanged, GameEventType.FleetsChanged),
                // A new captain is on the ship snapshot and on the roster. Map onto the fleet
                // refresh, and Forward also re-pushes commanders when it sees this type.
                (MessageTypes.PersonnelChanged, GameEventType.FleetsChanged),
            };

            private readonly EngineGameServer _server;
            private readonly PlayerSession _session;
            private readonly Action<GameEventEnvelope> _sink;
            private readonly List<(MessageTypes Type, MessagePublisher.MessageHandler Handler)> _handlers = new();
            private readonly Action<Pulsar4X.Events.Event> _onLogEvent;

            public ServerSubscription(EngineGameServer server, PlayerSession session, Action<GameEventEnvelope> sink)
            {
                _server = server;
                _session = session;
                // Remember which entities this client was told about, so a removal or hide is only forwarded
                // for one it knows (the entity is already gone when a removal fires, so visibility can't be asked).
                _sink = e => { Track(e); sink(e); };

                foreach (var (msg, evt) in Map)
                {
                    GameEventType eventType = evt;
                    MessagePublisher.MessageHandler handler = m => Forward(eventType, m);
                    server._game.Messages.Subscribe(msg, handler, PassesFactionFilter);
                    _handlers.Add((msg, handler));
                }

                var missed = server.BuildCatchUp(session.FactionId);   // before we count as playing
                lock (server._sinkLock) server._subscriptions.Add(this);

                // Prime the new subscriber with its starting state (time + faction + known systems +
                // fleets + the game-log backlog).
                server.PushInitialState(session, _sink);
                if (missed != null) _sink(new GameEventEnvelope(GameEventType.CaughtUp, CatchUp: missed));

                // Bridge the game-log stream (EventManager) after the backlog push, so an event
                // can't land in both. The sync-state bridges above are upserts, so their
                // overlap with the initial state is harmless; log entries append.
                _onLogEvent = OnLogEvent;
                server._game.Events.SubscribeAll(_onLogEvent);
            }

            // Mirrors FactionEventLog's filter: an event reaches a faction when addressed to it or
            // when listed as concerned.
            private void OnLogEvent(Pulsar4X.Events.Event e)
            {
                if (e.FactionId != _session.FactionId && !e.ConcernedFactions.Contains(_session.FactionId))
                    return;

                _sink(new GameEventEnvelope(GameEventType.LogEvent, e.SystemId, e.EntityId, e.FactionId,
                    Log: new[] { _server._projector.ProjectLogEvent(e, _session.FactionId) }));
            }

            internal int FactionId => _session.FactionId;
            internal Guid SessionId => _session.SessionId;
            internal void Send(GameEventEnvelope evt) => _sink(evt);

            private readonly HashSet<int> _knownEntities = new();

            private void Track(GameEventEnvelope e)
            {
                lock (_knownEntities)
                {
                    if (e.Entity != null) _knownEntities.Add(e.Entity.Id);
                    if (e.System != null)
                        foreach (var s in e.System.Entities) _knownEntities.Add(s.Id);
                    if (e.Type is GameEventType.EntityRemoved or GameEventType.EntityHidden && e.EntityId is { } gone)
                        _knownEntities.Remove(gone);
                }
            }

            private bool Knows(int? entityId)
            {
                if (entityId is not { } id) return false;
                lock (_knownEntities) return _knownEntities.Contains(id);
            }

            // Messages for this faction and faction-less ones reach Forward. A faction-less entity removal or hide is
            // not a broadcast: Forward drops it unless this client was told about that entity.
            private bool PassesFactionFilter(Message m) => m.FactionId is null || m.FactionId == _session.FactionId;

            private StarSystem? SystemOf(Message m) => _server._game.Systems.FirstOrDefault(s => s.ID == m.SystemId);

            private Task Forward(GameEventType type, Message m)
            {
                var projector = _server._projector;

                // A fleet reorganisation just re-pushes the faction's whole fleet tree.
                if (type == GameEventType.FleetsChanged)
                {
                    _sink(_server.FleetsEnvelope(_session.FactionId));
                    if (m.MessageType == MessageTypes.PersonnelChanged)
                    {
                        var commanders = projector.ProjectCommanders(_session.FactionId);
                        if (commanders != null)
                            _sink(new GameEventEnvelope(GameEventType.CommandersChanged, Commanders: commanders, FreeAgents: projector.ProjectFreeAgents(_session.FactionId)));
                    }
                    // EntityCard reads OrdersView on the per-entity system snapshot,
                    // not the fleet tree. OrdersChanged is mapped to FleetsChanged, so
                    // also upsert the commanded entity when we have its id.
                    if (m.EntityId is { } orderEntityId
                        && _server._game.GlobalManager.TryGetGlobalEntityById(orderEntityId, out var orderEntity)
                        && orderEntity.Manager != null
                        && orderEntity.Manager.IsEntityVisibleToFaction(orderEntity, _session.FactionId))
                    {
                        _sink(new GameEventEnvelope(GameEventType.EntityChanged,
                            orderEntity.Manager.ManagerID, orderEntity.Id, _session.FactionId,
                            Entity: projector.ProjectEntity(orderEntity, _session.FactionId)));
                    }
                    return Task.CompletedTask;
                }

                if (type is GameEventType.EntityRemoved or GameEventType.EntityHidden && !Knows(m.EntityId))
                    return Task.CompletedTask;

                // Deltas carry their payload so the client never makes a follow-up request.
                EntitySnapshot? entity = null;
                SystemSnapshot? system = null;

                if (type is GameEventType.EntityAdded or GameEventType.EntityRevealed
                         or GameEventType.EntityChanged or GameEventType.EntityRenamed)
                {
                    // The engine's add/change messages aren't visibility-scoped; drop pushes for
                    // entities this faction can't see — or can't be resolved (mid-construction
                    // DBAdded messages) — rather than leak them into its galaxy.
                    // A ship our sensors lost is shown as its ghost, which knows nothing of the ship since.
                    if (m.EntityId is not { } id)
                        return Task.CompletedTask;
                    if (_server._game.GlobalManager.TryGetGlobalEntityById(id, out var e)
                        && e.Manager != null
                        && e.Manager.IsEntityVisibleToFaction(e, _session.FactionId))
                        entity = projector.ProjectEntity(e, _session.FactionId);
                    else if (type == GameEventType.EntityRevealed && SystemOf(m) is { } lostIn)
                        entity = projector.ProjectShown(lostIn, id, _session.FactionId);
                    if (entity == null)
                        return Task.CompletedTask;
                }
                else if (type == GameEventType.EntityRemoved && m.EntityId is { } goneId
                         && SystemOf(m)?.FindGhost(_session.FactionId, goneId) != null)
                {
                    // Nothing of ours saw it go: the ghost stays, and the client is not told.
                    return Task.CompletedTask;
                }
                else if (type == GameEventType.SystemRevealed && m.SystemId is { } sysId)
                {
                    // Ship the whole revealed system — including every entity now visible to this
                    // faction — so the client adds it without pulling anything back.
                    system = projector.ProjectSystem(sysId, _session.FactionId);
                }

                _sink(new GameEventEnvelope(type, m.SystemId, m.EntityId, m.FactionId, Entity: entity, System: system));

                // A newly known system can also put a naming prompt on the faction snapshot (SystemsToName). That
                // snapshot otherwise rides the clock, so send it with the reveal: the prompt shows at once, paused or not.
                if (type == GameEventType.SystemRevealed && system != null
                    && _server._projector.ProjectFaction(_session.FactionId) is { } revealedFaction)
                    _sink(new GameEventEnvelope(GameEventType.FactionChanged, Faction: revealedFaction));

                // Entity creation/destruction/rename can reshape the fleet list (membership/names).
                // Explicit fleet ops push via FleetReorganized; this backstops entity-level changes.
                if (type is GameEventType.EntityAdded or GameEventType.EntityRemoved or GameEventType.EntityRenamed)
                    _sink(_server.FleetsEnvelope(_session.FactionId));

                return Task.CompletedTask;
            }

            public void Dispose()
            {
                foreach (var (type, handler) in _handlers)
                    _server._game.Messages.Unsubscribe(type, handler);
                _handlers.Clear();
                _server._game.Events.UnsubscribeAll(_onLogEvent);
                lock (_server._sinkLock) _server._subscriptions.Remove(this);
            }
        }
    }
}
