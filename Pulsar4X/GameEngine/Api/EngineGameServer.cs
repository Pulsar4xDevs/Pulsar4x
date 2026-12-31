using System;
using System.Collections.Generic;
using System.Linq;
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
    public sealed class EngineGameServer : IGameServer, IDisposable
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
        private readonly DateChangedEventHandler _onFocusedSystemDateChanged;
        private StarSystem? _focusedSystem;

        // Fired when the sim loop stops (pause/step/end); we push a final clock so clients unlock.
        private readonly Action _onSimulationStopped;

        // Research completion unlocks component templates on the faction data store with no
        // MessagePublisher signal, so bridge the event here and refresh designs for that faction.
        private readonly Action<Event> _onResearchCompleted;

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
            _onFocusedSystemDateChanged = OnFocusedSystemDateChanged;

            // When the clock stops, the date events stop firing — so without this the client's last
            // TimeState stays IsRunning=true and its time controls never unlock. Push a final clock.
            _onSimulationStopped = OnSimulationStopped;
            _game.TimePulse.SimulationStopped += _onSimulationStopped;

            // Completing research can unlock component templates (e.g. Geological Surveyor). The
            // design window only updates from ComponentDesignsChanged, which otherwise only fires
            // on connect/load and CreateComponentDesignCommand.
            _onResearchCompleted = OnResearchCompleted;
            _game.Events.Subscribe(EventType.ResearchCompleted, _onResearchCompleted);
            // The daily obsolete-design sweep deletes designs with no command behind it: refresh the same lists.
            _game.Events.Subscribe(EventType.ObsoleteDesignRemoved, _onResearchCompleted);
        }

        public void Dispose()
        {
            _game.TimePulse.GameGlobalDateChangedEvent -= _onDateChanged;
            _game.TimePulse.SimulationStopped -= _onSimulationStopped;
            _game.Events.Unsubscribe(EventType.ResearchCompleted, _onResearchCompleted);
            _game.Events.Unsubscribe(EventType.ObsoleteDesignRemoved, _onResearchCompleted);
            if (_focusedSystem != null)
                _focusedSystem.ManagerSubpulses.SystemDateChangedEvent -= _onFocusedSystemDateChanged;
            lock (_sinkLock) _subscriptions.Clear();
        }

        private ServerSubscription[] SnapshotSubscriptions()
        {
            lock (_sinkLock) return _subscriptions.ToArray();
        }

        // ----- connection -----

        public ConnectResult Connect(ConnectRequest request)
        {
            if (_game.Factions.Count == 0)
                return ConnectResult.Fail("Game has no factions to bind to.");

            // Bind to the requested faction, falling back to the first player faction. The
            // all-seeing GameMaster is only bound when the SM credential is presented, so a client
            // can't escalate to "see everything" just by requesting that faction id.
            bool smAuthorised = request.Credential == ConnectRequest.SpaceMasterCredential;
            bool requestedBindable = request.FactionId is { } requested
                && _game.Factions.ContainsKey(requested)
                && (requested != _game.GameMasterFaction.Id || smAuthorised);
            int factionId = requestedBindable
                ? request.FactionId!.Value
                : _game.Factions.Keys.FirstOrDefault(id => id != _game.GameMasterFaction.Id, _game.Factions.Keys.First());
            var session = new PlayerSession(Guid.NewGuid(), factionId);
            return ConnectResult.Ok(session, new GameInfo(_game.Name ?? "Pulsar4X", _game.LastSaveGitHash ?? "")
            {
                StrictNewtonian = _game.Settings.StrictNewtonion,
                UseRelativeVelocity = _game.Settings.UseRelativeVelocity,
            });
        }

        public void Disconnect(PlayerSession session)
        {
            SetSystemFocus(session, null);
        }

        // The focused system gets foreground-observer scheduling priority in the engine. One focus
        // per server is enough for the in-process case; per-session focus lands with networking.
        private string? _focusedSystemId;

        public void SetSystemFocus(PlayerSession session, string? systemId)
        {
            if (systemId == _focusedSystemId) return;

            // Subscribe to the focused system's sub-step clock: ManagerSubpulse advances StarSysDateTime
            // (and fires SystemDateChangedEvent) at hotloop-processor granularity, many times within a
            // single long global pulse. Bridging it keeps the client's clock — and thus its client-side
            // orbit propagation — advancing smoothly, instead of frozen until the whole pulse completes.
            if (_focusedSystem != null)
            {
                _focusedSystem.DecrementExternalObserver(true);
                _focusedSystem.ManagerSubpulses.SystemDateChangedEvent -= _onFocusedSystemDateChanged;
            }

            _focusedSystem = systemId != null ? _game.Systems.FirstOrDefault(s => s.ID == systemId) : null;
            _focusedSystemId = systemId;

            if (_focusedSystem != null)
            {
                _focusedSystem.IncrementExternalObserver(true);
                _focusedSystem.ManagerSubpulses.SystemDateChangedEvent += _onFocusedSystemDateChanged;
            }
        }

        // Fires on the engine thread per system sub-step. Push only the lightweight, render-critical
        // updates at this fine cadence — the clock (so client-side orbit propagation advances) and the
        // focused system's server-computed movers (warp/newtonian/beams, which the client can't
        // propagate itself). The heavy per-faction refresh stays on the coarse global-date cadence.
        private void OnFocusedSystemDateChanged(DateTime systemDate)
        {
            var system = _focusedSystem;
            if (system == null) return;

            var subs = SnapshotSubscriptions();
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
            var date = _focusedSystem?.ManagerSubpulses.StarSysDateTime ?? _game.TimePulse.GameGlobalDateTime;
            var evt = new GameEventEnvelope(GameEventType.TimeChanged, Time: _projector.ProjectTime(date));
            var fault = _game.TimePulse.LastFault;
            var faultEvt = fault == null
                ? null
                : new GameEventEnvelope(GameEventType.SimulationFaulted, FaultReport: fault.Report);
            foreach (var sub in SnapshotSubscriptions())
            {
                sub.Send(evt);
                if (faultEvt != null)
                    sub.Send(faultEvt);
                // The pause reason rides the faction snapshot. A pause mid-step may not move the
                // global date, so push it here where the clock has just stopped.
                var faction = _projector.ProjectFaction(sub.FactionId);
                if (faction != null)
                    sub.Send(new GameEventEnvelope(GameEventType.FactionChanged, Faction: faction));
            }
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

        public void SetTimeControl(PlayerSession session, TimeControlRequest request)
        {
            var tp = _game.TimePulse;
            switch (request.Action)
            {
                case TimeControlAction.Pause:
                    tp.PauseTime();
                    break;
                case TimeControlAction.Start:
                    tp.StartTime();
                    break;
                case TimeControlAction.SetTickLength:
                    if (request.TickLength is { } tickLength) tp.Ticklength = tickLength;
                    break;
                case TimeControlAction.SetTickFrequency:
                    if (request.TickFrequency is { } tickFrequency) tp.TickFrequency = tickFrequency;
                    break;
                case TimeControlAction.StepOnce:
                    if (request.StepLength is { } step) tp.TimeStep(tp.GameGlobalDateTime + step);
                    else tp.TimeStep();
                    break;
            }

            // Control changes (pause/start/speed/tick settings) don't advance the date, so push a
            // TimeChanged delta here too. A step that does advance the date also fires the date event,
            // which is fine — clients just apply the latest snapshot.
            BroadcastTimeChanged();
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
            if (!_game.Factions.ContainsKey(session.FactionId))
                return TripPreview.None("Unknown faction for session.");
            if (!_game.GlobalManager.TryGetGlobalEntityById(shipId, out var ship)
                || ship.FactionOwnerID != session.FactionId)
                return TripPreview.None("ship not found");
            if (!_game.GlobalManager.TryGetGlobalEntityById(bodyId, out var body))
                return TripPreview.None("target not found");
            return MovePlanner.Preview(ship, body, ship.StarSysDateTime, options);
        }

        public GoodAppraisal AppraiseGood(PlayerSession session, int colonyId, string cargoId, long quantity = 1)
        {
            if (!_game.Factions.ContainsKey(session.FactionId))
                return GoodAppraisal.None(cargoId ?? "", cargoId ?? "", quantity, "Unknown faction for session.");
            if (!_game.GlobalManager.TryGetGlobalEntityById(colonyId, out var colony))
                return GoodAppraisal.None(cargoId ?? "", cargoId ?? "", quantity, "colony not found");
            if (colony.FactionOwnerID != session.FactionId)
                return GoodAppraisal.None(cargoId ?? "", cargoId ?? "", quantity, "colony not found");
            return Pulsar4X.Logistics.MarketAppraisal.Appraise(_game, colony, cargoId, quantity);
        }

        public PriceIntelView GetPriceIntel(PlayerSession session, int colonyId)
        {
            if (!_game.Factions.ContainsKey(session.FactionId))
                return PriceIntelView.Locked(-1, "Unknown faction for session.");
            if (!_game.GlobalManager.TryGetGlobalEntityById(colonyId, out var colony))
                return PriceIntelView.Locked(-1, "colony not found");
            if (colony.FactionOwnerID != session.FactionId)
                return PriceIntelView.Locked(-1, "colony not found");
            return Pulsar4X.Logistics.PriceIntel.For(_game, colony);
        }

        public ProfitHintsView GetProfitHints(PlayerSession session, int colonyId)
        {
            if (!_game.Factions.ContainsKey(session.FactionId))
                return ProfitHintsView.Locked(-1, "Unknown faction for session.");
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
            // Any ship the map shows: its hull outline is in the snapshot already.
            if (!_game.GlobalManager.TryGetGlobalEntityById(shipId, out var ship)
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
            if (!_game.Factions.TryGetValue(session.FactionId, out var faction))
                return TransferWindowTable.None(systemId ?? "", asked, "Unknown faction for session.");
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
            if (!_game.Factions.TryGetValue(session.FactionId, out var faction))
                return DeltaVMapView.None(systemId ?? "", "Unknown faction for session.");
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

            if (!_game.Factions.TryGetValue(session.FactionId, out var faction))
                return CommandResult.Reject("Unknown faction for session.");

            if (!_game.GlobalManager.TryGetGlobalEntityById(command.TargetEntityId, out var commanded))
                return CommandResult.Reject($"Entity {command.TargetEntityId} not found.");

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
                return CommandResult.Reject("Faction does not control the commanded entity.");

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
            if (!_game.Factions.TryGetValue(session.FactionId, out var faction)) return null;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) return null;
            if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) return null;
            return (info, techs);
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
            => new ServerSubscription(this, session, handler);

        // Pushed to a subscriber immediately on Subscribe so the client gets its starting state with no
        // fetch: time + faction, then every system this faction already knows (with its visible
        // entities), then the fleet hierarchy. Thereafter deltas keep it current.
        private void PushInitialState(PlayerSession session, Action<GameEventEnvelope> sink)
        {
            sink(new GameEventEnvelope(GameEventType.TimeChanged, Time: _projector.ProjectTime()));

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
                _sink = sink;

                foreach (var (msg, evt) in Map)
                {
                    GameEventType eventType = evt;
                    MessagePublisher.MessageHandler handler = m => Forward(eventType, m);
                    server._game.Messages.Subscribe(msg, handler, PassesFactionFilter);
                    _handlers.Add((msg, handler));
                }

                lock (server._sinkLock) server._subscriptions.Add(this);

                // Prime the new subscriber with its starting state (time + faction + known systems +
                // fleets + the game-log backlog).
                server.PushInitialState(session, sink);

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
            internal void Send(GameEventEnvelope evt) => _sink(evt);

            // Broadcast messages (no faction) and messages for this faction pass through.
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
