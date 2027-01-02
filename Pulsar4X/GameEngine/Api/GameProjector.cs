using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Pulsar4X.Api;
using Pulsar4X.Modding;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.JumpPoints;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Storage;
using Pulsar4X.Towing;
using Pulsar4X.Technology;

namespace Pulsar4X.Engine.Api
{
    /// <summary>
    /// The single place a live <see cref="Game"/> is translated into the faction-scoped Pulsar4X.Api
    /// DTOs. <see cref="EngineGameServer"/> handles sessions/commands/events and delegates <em>all</em>
    /// projection here, so the mapping grows in one isolated, cohesive place rather than swelling the
    /// server. Adding an entity view is one entry in <see cref="ViewProjectors"/> (plus a small
    /// <c>To*View</c> helper if it needs logic); new snapshot kinds get their own <c>Project*</c> method.
    /// </summary>
    internal sealed class GameProjector
    {
        private readonly Game _game;

        public GameProjector(Game game) => _game = game;

        /// <summary>SM snapshots only: when the viewer is the GameMaster, project each owned entity's views as its owner sees
        /// them (cargo, orders, installations, ship internals...), so the snapshot really is full visibility. Relation stays
        /// the GameMaster's. Off for every live session, including a local SM session.</summary>
        public bool OwnerViewsForGameMaster { get; init; }

        // ----- top-level projections -----

        public TimeState ProjectTime() => ProjectTime(_game.TimePulse.GameGlobalDateTime);

        // Overload taking an explicit clock value: the focused system advances its own sub-step clock
        // (StarSysDateTime) far more finely than the global date during a long pulse, and the client
        // renders from this clock — so we push it, not the coarse global date, for smooth motion.
        public TimeState ProjectTime(DateTime gameDateTime)
        {
            var tp = _game.TimePulse;
            return new TimeState(gameDateTime, tp.IsRunning, tp.IsStopping, tp.Ticklength, tp.TickFrequency);
        }

        public FactionSnapshot? ProjectFaction(int factionId, int? maxLedgerRows = null) => ProjectFaction(factionId, maxLedgerRows, out _);

        private FactionSnapshot? ProjectFaction(int factionId, int? maxLedgerRows, out int ledgerRows)
        {
            ledgerRows = 0;
            if (!_game.Factions.TryGetValue(factionId, out var faction)) return null;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) return null;
            string name = faction.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB.OwnersName : factionId.ToString();
            var transactions = new List<LedgerEntrySnapshot>();
            var allTransactions = info.Money.GetAllTransactions();   // newest first
            ledgerRows = allTransactions.Count;
            // SM overviews keep only the newest rows (the ledger of a long game is large); a player's own faction gets all.
            foreach (var tx in maxLedgerRows is { } keep ? allTransactions.Take(keep) : allTransactions)
            {
                transactions.Add(new LedgerEntrySnapshot(
                    tx.Date,
                    tx.Category.ToString(),
                    tx.Description ?? "",
                    tx.Amount,
                    Math.Max(1, tx.Count)));
            }
            var halts = new Dictionary<string, bool>();
            var contactPauses = ContactTraits.None;
            if (info.EventLog is FactionEventLog eventLog)
            {
                foreach (var kv in eventLog.HaltSettings)
                    halts[kv.Key.ToString()] = kv.Value;
                contactPauses = eventLog.ContactPauses;
            }
            decimal funds = info.Money.GetCurrentFunds();
            var (payrollCrew, labCosts) = FactionRunningCosts(factionId);
            // Crew plan phase 5: the player pays the game's wage per crew per day; NPCs pay nothing for now.
            decimal wage = Pulsar4X.Factions.FactionSpending.WagePerDay(_game, factionId);
            bool blocked = Pulsar4X.Factions.FactionSpending.IsBlocked(_game, factionId);
            decimal payroll = payrollCrew * wage;
            // Multi-faction phase 6: staff wages on own staff and commuters, and a bloc's tax.
            long staff = Pulsar4X.Factions.FactionSpending.StaffOnPayroll(info);
            long commuters = Pulsar4X.Factions.FactionSpending.CommutersByBloc(info).Values.Sum();
            decimal baseStaffWage = Pulsar4X.Factions.FactionSpending.StaffWagePerDay(_game, factionId);
            // Each colony pays its staff at its own wage level; the faction wage shown is the average per head.
            decimal staffPerDay = Pulsar4X.Factions.FactionSpending.StaffWagesPerDay(info, baseStaffWage);
            decimal staffWage = staff + commuters > 0 ? staffPerDay / (staff + commuters) : baseStaffWage;
            decimal baseArmyWage = Pulsar4X.Factions.FactionSpending.ArmyWagePerDay(_game, factionId);
            decimal armyPerDay = Pulsar4X.GroundCombat.GroundArmyUpkeep.ArmyWagesPerDay(_game, factionId, baseArmyWage, out long soldiers, out _);
            decimal armyWage = soldiers > 0 ? armyPerDay / soldiers : baseArmyWage;
            decimal running = payroll + labCosts + staffPerDay + armyPerDay;
            // Monthly billing: costs accrue daily and are billed on the 1st; a month's bill is the daily rate x its days.
            DateTime now = _game.TimePulse.GameGlobalDateTime;
            int daysInMonth = Pulsar4X.Factions.FactionSpending.DaysInMonth(now);
            decimal owed = info.AccruedOwed;
            decimal spendable = funds - owed;
            var lastWages = info.Money.GetAllTransactions().Where(t => t.Category == TransactionCategory.Wages)
                .GroupBy(t => t.Date.Date).OrderByDescending(g => g.Key).FirstOrDefault();
            var appraisal = Pulsar4X.Factions.FactionAppraisal.Appraise(_game, factionId);
            return new FactionSnapshot(name, info.Abbreviation, funds, transactions, halts,
                ProjectPauseReason(factionId))
            {
                ContactPauses = contactPauses,
                SystemsToName = info.SystemsToName
                    .Select(id => _game.Systems.FirstOrDefault(s => s.ManagerID == id))
                    .Where(s => s != null)
                    .Select(s => new SystemSummary(s!.ManagerID, s.NameDB.GetName(factionId)))
                    .ToList(),
                CrewOnPayroll = payrollCrew,
                CrewWagePerDay = wage,
                PayrollPerDay = payroll,
                LabCostsPerDay = labCosts,
                RunningCostsPerDay = running,
                DaysUntilBroke = running <= 0 ? null : spendable <= 0 ? 0 : (double)(spendable / running),
                DaysInMonth = daysInMonth,
                PayrollPerMonth = payroll * daysInMonth,
                LabCostsPerMonth = labCosts * daysInMonth,
                RunningCostsPerMonth = running * daysInMonth,
                MonthsUntilBroke = running <= 0 ? null : spendable <= 0 ? 0 : (double)(spendable / (running * daysInMonth)),
                NextPayday = Pulsar4X.Factions.FactionSpending.NextPayday(now),
                AccruedThisMonth = owed,
                AccruedWagesThisMonth = info.AccruedWages,
                AccruedResearchThisMonth = info.AccruedResearch,
                StaffOnPayroll = staff,
                CommutersOnPayroll = commuters,
                StaffWagePerDay = staffWage,
                StaffWagesPerDay = staffPerDay,
                StaffWagesPerMonth = staffPerDay * daysInMonth,
                AccruedStaffWagesThisMonth = info.AccruedStaffWages,
                SoldiersOnPayroll = soldiers,
                ArmyWagePerDay = armyWage,
                ArmyWagesPerDay = armyPerDay,
                ArmyWagesPerMonth = armyPerDay * daysInMonth,
                AccruedArmyWagesThisMonth = info.AccruedArmyWages,
                TaxIncomePerMonth = info.NpcEconomy && Pulsar4X.Factions.FactionSpending.PaysWages(_game, factionId)
                    ? Pulsar4X.Factions.FactionSpending.Residents(info) * _game.Settings.BlocTaxPerPersonPerMonth : 0,
                BidReserve = info.NpcEconomy
                    ? Pulsar4X.Factions.FactionSpending.MonthlyRunningCosts(_game, factionId) * (decimal)Pulsar4X.Logistics.BlocDemand.ReserveMonths : 0,
                LastWages = lastWages?.Sum(t => t.Amount) ?? 0,
                LastWagesDate = lastWages?.Key,
                FundsNegative = funds < 0,
                SpendingBlocked = blocked,
                BlockedSpending = blocked ? Pulsar4X.Factions.FactionSpending.BlockedWhileNegative : Array.Empty<string>(),
                AssetsValuation = appraisal == null ? null : new AssetsValuationView(
                    appraisal.Bank,
                    appraisal.Ships,
                    appraisal.InstallationsAndComponents,
                    appraisal.Stockpiles,
                    appraisal.InProduction,
                    appraisal.Tech,
                    appraisal.Total,
                    appraisal.PopulationHeadCount)
                {
                    LedgerBalance = appraisal.LedgerBalance,
                    AccruedWages = appraisal.AccruedWages,
                    AccruedLabCosts = appraisal.AccruedLabCosts,
                },
            };
        }

        /// <summary>
        /// Crew the faction would pay (aboard its ships and in its colony pools) and what its research labs cost
        /// per day (labs with a queued tech and points to spend, as ResearchProcessor charges them).
        /// </summary>
        private (long crew, decimal labs) FactionRunningCosts(int factionId)
        {
            long crew = Pulsar4X.Factions.FactionSpending.CrewOnPayroll(_game, factionId);
            decimal labs = 0;
            foreach (var system in _game.Systems)
            {
                foreach (var lab in system.GetAllEntitiesWithDataBlob<ResearcherDB>())
                {
                    if (lab.FactionOwnerID != factionId)
                        continue;
                    if (!lab.TryGetDataBlob<ResearcherDB>(out var r)) throw new KeyNotFoundException(nameof(ResearcherDB));
                    if (r.TechQueue.Count > 0 && r.PointsPerDay.GetValue() > 0)
                        labs += r.CostPerDay.GetValue();
                }
            }
            return (crew, labs);
        }

        public PauseReasonSnapshot? ProjectPauseReason(int factionId)
        {
            var reason = _game.TimePulse.GetPauseReason(factionId);
            if (reason == null) return null;
            var e = reason.Event;
            string? entityName = null;
            if (e.EntityId is { } entityId && _game.GlobalManager.TryGetGlobalEntityById(entityId, out var entity))
                entityName = entity.GetName(factionId);
            return new PauseReasonSnapshot(e.EventType.ToString(), e.Message, e.StarDate,
                e.EntityId, entityName, e.SystemId, reason.OrderName, reason.OthersCount);
        }

        /// <summary>
        /// Other factions this viewer can set a stance toward. Skips the viewer, the game master,
        /// and <see cref="Game.NeutralFactionId"/>. A missing dictionary entry is Hostile.
        /// A normal faction only gets rows for factions it has seen (<see cref="HasSeenFaction"/>);
        /// the space master (game master faction) sees every faction.
        /// </summary>
        public IReadOnlyList<FactionStanceRow> ProjectStances(int viewerFactionId)
        {
            var rows = new List<FactionStanceRow>();
            FactionInfoDB? info = null;
            if (_game.Factions.TryGetValue(viewerFactionId, out var viewer))
                viewer.TryGetDataBlob(out info);

            foreach (var (id, faction) in _game.Factions)
            {
                if (id == viewerFactionId || id == _game.GameMasterFaction.Id || id == Game.NeutralFactionId)
                    continue;
                if (viewerFactionId != _game.GameMasterFaction.Id && faction.TryGetDataBlob<FactionInfoDB>(out var candidateInfo) && candidateInfo.IsDormant)
                    continue;
                if (viewerFactionId != _game.GameMasterFaction.Id && !HasSeenFaction(viewerFactionId, info, id, faction))
                    continue;

                string name = faction.TryGetDataBlob<NameDB>(out var nameDB)
                    ? nameDB.GetName(viewerFactionId)
                    : id.ToString();
                var stance = FactionStance.Hostile;
                var theirStance = FactionStance.Hostile;
                var grantedByViewer = FactionGrants.None;
                var grantedToViewer = FactionGrants.None;
                if (info != null)
                {
                    if (info.Stances != null && info.Stances.TryGetValue(id, out var stored))
                        stance = stored;
                    if (info.Grants != null && info.Grants.TryGetValue(id, out var mine))
                        grantedByViewer = mine;
                }
                if (faction.TryGetDataBlob<FactionInfoDB>(out var theirs))
                {
                    if (theirs.Stances != null && theirs.Stances.TryGetValue(viewerFactionId, out var storedTheirs))
                        theirStance = storedTheirs;
                    if (theirs.Grants != null && theirs.Grants.TryGetValue(viewerFactionId, out var opened))
                        grantedToViewer = opened;
                }
                rows.Add(new FactionStanceRow(id, name, stance, grantedByViewer, grantedToViewer, theirStance));
            }

            return rows;
        }

        /// <summary>Whether the viewer knows the other faction, by the shared rule <see cref="FactionKnowledge"/>.</summary>
        private bool HasSeenFaction(int viewerFactionId, FactionInfoDB? info, int otherId, Entity other)
            => FactionKnowledge.KnowsFaction(viewerFactionId, info, otherId, other.TryGetDataBlob<FactionInfoDB>(out var theirs) ? theirs : null);

        /// <summary>Projects a system by id, or null if this game has no such system.</summary>
        public SystemSnapshot? ProjectSystem(string systemId, int factionId)
        {
            var system = FindSystem(systemId);
            return system == null ? null : ProjectSystem(system, factionId);
        }

        public SystemSnapshot ProjectSystem(StarSystem system, int factionId)
        {
            // Mirror the client's SystemState: make this faction aware of the system's default-visible
            // neutral bodies (stars, planets, …) before filtering.
            system.SetupDefaultNeutralEntitiesForFaction(factionId);

            const EntityFilter all = EntityFilter.Friendly | EntityFilter.Neutral | EntityFilter.Hostile;
            var visible = system.GetFilteredEntities(all, factionId);

            var entities = new List<EntitySnapshot>(visible.Count);
            foreach (var entity in visible)
                entities.Add(ProjectEntity(entity, factionId));

            var visibleIds = visible.Select(e => e.Id).ToHashSet();
            foreach (var ghost in system.GhostsShownTo(factionId))
                if (!visibleIds.Contains(ghost.EntityId))
                    entities.Add(ProjectGhost(system, ghost, factionId));

            var galaxyPosition = GalaxyMapPosition(system);
            return new SystemSnapshot
            {
                SystemId = system.ID,
                Name = system.NameDB.GetName(factionId),
                DateTime = system.StarSysDateTime,
                Entities = entities,
                GalaxyX = galaxyPosition?.X,
                GalaxyY = galaxyPosition?.Y,
            };
        }

        /// <summary>
        /// Where the galaxy map draws a system: its star's <see cref="Pulsar4X.Galaxy.GalaxyGraph.CosmeticPosition"/>.
        /// An anchored system (Sol and the other named ones) has no position of its own, so it sits at the middle of
        /// the procedural stars it links to, or at the centre when it links to none. Null outside a galaxy graph.
        /// </summary>
        internal (double X, double Y)? GalaxyMapPosition(StarSystem system)
        {
            var graph = _game.Galaxy?.Graph;
            if (graph == null || _game.Galaxy!.GraphIdOf(system) is not { } id)
                return null;
            if (id >= 0)
                return graph.CosmeticPosition(id);
            var neighbours = graph.LinksOf(id).Where(l => l >= 0).ToList();
            if (neighbours.Count == 0)
                return (0, 0);
            double x = 0, y = 0;
            foreach (var n in neighbours)
            {
                var p = graph.CosmeticPosition(n);
                x += p.X;
                y += p.Y;
            }
            return (x / neighbours.Count, y / neighbours.Count);
        }

        public EntitySnapshot ProjectEntity(Entity entity, int factionId)
        {
            int viewer = OwnerViewsForGameMaster && factionId == _game.GameMasterFaction.Id
                         && entity.FactionOwnerID != Game.NeutralFactionId && _game.Factions.ContainsKey(entity.FactionOwnerID)
                ? entity.FactionOwnerID : factionId;
            var views = new List<IComponentView>(ViewProjectors.Length);
            foreach (var project in ViewProjectors)
                if (project(entity, viewer) is { } view)
                    views.Add(view);

            return new EntitySnapshot
            {
                Id = entity.Id,
                FactionId = entity.FactionOwnerID,
                Relation = RelationOf(entity, factionId),
                Kind = ClassifyKind(entity),
                Views = views,
            };
        }

        /// <summary>What the faction's map shows for <paramref name="entityId"/> in <paramref name="system"/>: the entity when it is visible, else a ghost of it, else null.</summary>
        internal EntitySnapshot? ProjectShown(EntityManager system, int entityId, int factionId)
        {
            if (system.TryGetEntityById(entityId, out var entity) && entity.IsValid && system.IsEntityVisibleToFaction(entity, factionId))
                return ProjectEntity(entity, factionId);
            return system.FindGhost(factionId, entityId) is { } ghost ? ProjectGhost(system, ghost, factionId) : null;
        }

        /// <summary>
        /// A ship the sensors have lost, under the ship's id: where it is predicted to be and what had been made out of it. Read
        /// from the ghost alone, never from the ship.
        /// </summary>
        private EntitySnapshot ProjectGhost(EntityManager system, Pulsar4X.Sensors.GhostContact ghost, int factionId)
        {
            var at = system.StarSysDateTime;
            var info = ghost.SensorInfo;
            var motion = ghost.Motion;
            int? parentId = motion.ParentId < 0 ? null : motion.ParentId;
            string label = Pulsar4X.Sensors.ContactIdentification.Label(info.IdLevel, "Ship", ghost.Size_m, ghost.ClassName, ghost.Name);
            var contact = new ContactView((ContactIdLevelView)info.IdLevel, label, info.HighestDetectionQuality.SignalQuality.Percent,
                info.BestSignalToNoise, info.BestElements, info.RangeKnown, info.RangeError, info.EstimateError)
            {
                LastDetection = info.LastDetection,
                IsGhost = true,
            };
            if (info.IdLevel >= Pulsar4X.Sensors.ContactIdLevel.Size)
            {
                var (mass, massErr) = info.Estimate(ghost.Mass_kg);
                contact = contact with { MassEstimateKg = mass, MassErrorKg = massErr };
            }
            var state = motion.RelativeStateAt(at);
            if (motion.Kind != Pulsar4X.Sensors.ContactMotionKind.Static)
            {
                var (speed, speedErr) = info.Estimate(state.velocity.Length());
                contact = contact with { SpeedEstimate_ms = speed, SpeedError_ms = speedErr };
            }

            var views = new List<IComponentView>
            {
                new NameView(label),
                new PositionView(ToVec3(motion.PositionAt(system, at)), ToVec3(state.position), parentId),
                new ShipView(info.IdLevel >= Pulsar4X.Sensors.ContactIdLevel.Class ? ghost.ClassName : ""),
                WithTrack(contact, system, ghost.EntityId, info.FactionId, factionId),
            };
            if (motion.Kind == Pulsar4X.Sensors.ContactMotionKind.Orbit && motion.Elements is { } elements)
                views.Add(ToOrbitView(elements, parentId));
            else if (motion.Kind != Pulsar4X.Sensors.ContactMotionKind.Static)
                views.Add(new LinearMotionView(ToVec3(motion.Position), ToVec3(motion.Velocity), parentId, motion.At));

            return new EntitySnapshot
            {
                Id = ghost.EntityId,
                FactionId = ghost.OwnerFactionId,
                Relation = RelationTo(ghost.OwnerFactionId, _game, factionId),
                Kind = BodyKind.Ship,
                Views = views,
            };
        }

        /// <summary>Adds whose sensors hold the contact, when not the viewer's own, and what the viewer asked of it (<see cref="Pulsar4X.Sensors.ContactTracking"/>).</summary>
        private static ContactView WithTrack(ContactView view, EntityManager system, int entityId, int holderId, int factionId)
        {
            if (holderId != factionId && system.Game.Factions.TryGetValue(holderId, out var holder))
                view = view with { SharedBy = holder.GetName(factionId) };
            var track = Pulsar4X.Sensors.ContactTracking.TrackOf(system.Game, factionId, entityId);
            if (track == null)
                return view;
            view = view with { Tracked = true };
            return track.Range is { } range
                ? view with
                {
                    RangeAlert = new ContactRangeAlertView(range.TargetId,
                        Pulsar4X.Sensors.ContactTracking.NameOf(system, factionId, range.TargetId), range.Range_m, range.Inside)
                }
                : view;
        }

        /// <summary>The faction's whole command hierarchy: its root fleets (each with nested sub-fleets
        /// and member ships) plus the ships sitting at the root outside any fleet.</summary>
        public (IReadOnlyList<FleetSnapshot> Fleets, IReadOnlyList<ShipSnapshot> UnattachedShips) ProjectFleetHierarchy(int factionId)
        {
            var fleets = new List<FleetSnapshot>();
            var unattached = new List<ShipSnapshot>();
            if (!_game.Factions.TryGetValue(factionId, out var faction)) return (fleets, unattached);
            if (!faction.TryGetDataBlob<FleetDB>(out var factionFleet)) return (fleets, unattached);

            var roots = factionFleet.RootDB?.Children;
            if (roots == null) return (fleets, unattached);

            // The faction-visible entity set per system, computed at most once per hierarchy projection
            // (used to resolve each fleet's "orbiting" body to an ancestor the faction can actually see).
            var visibleCache = new Dictionary<string, HashSet<int>>();

            foreach (var child in roots)
            {
                if (child.HasDataBlob<FleetDB>())
                    fleets.Add(ProjectFleet(child, factionId, visibleCache));
                else
                    unattached.Add(ProjectShip(child, factionId));
            }
            return (fleets, unattached);
        }

        /// <summary>A display-ready game-log entry: the event-type name plus entity/faction names
        /// resolved with the subscriber's faction scope.</summary>
        public LogEvent ProjectLogEvent(Pulsar4X.Events.Event e, int factionId)
        {
            string? entityName = null;
            if (e.EntityId is { } entityId && _game.GlobalManager.TryGetGlobalEntityById(entityId, out var entity))
                entityName = entity.GetName(factionId);

            string? factionName = null;
            if (e.FactionId is { } eventFactionId && _game.Factions.TryGetValue(eventFactionId, out var faction))
                factionName = faction.GetName(factionId);

            return new LogEvent(e.StarDate, e.EventType.ToString(), e.Message,
                e.SystemId, e.EntityId, entityName, factionName, e.FactionId, e.TargetFactionId, e.ContactTraits, e.SightingCount);
        }

        // ----- entity views: add a view by adding one entry here (+ a To*View helper if it needs logic) -----

        private static readonly Func<Entity, int, IComponentView?>[] ViewProjectors =
        {
            // A foreign ship seen only as a weak contact is named by what the sensors make of it (ContactIdentification).
            (e, f) => e.TryGetDataBlob<NameDB>(out var n) ? new NameView(ContactLabel(e, f) ?? n.GetName(f)) : null,
            (e, _) => e.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var p) ? ToPositionView(p) : null,
            (e, _) => e.TryGetDataBlob<OrbitDB>(out var o) ? ToOrbitView(o) : null,
            (e, _) => e.TryGetDataBlob<MassVolumeDB>(out var m)
                ? new MassVolumeView(m.MassTotal, m.RadiusInM, m.DensityDry_gcm) { DryMassKg = m.MassDry, TowedMassKg = m.TowedMass } : null,
            // Projected even when the queue is empty: its presence marks the entity as orderable,
            // which gates the order-queue UI. Owner only, so a revealed foreign ship keeps its goals.
            (e, f) => e.FactionOwnerID == f && (e.HasDataBlob<ActionQueueDB>() || e.HasDataBlob<GoalsDB>())
                ? new OrdersView(ProjectGoals(e), ProjectOrders(e)) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<ShipLogDB>(out var log)
                ? ToShipLogView(log) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<Pulsar4X.Movement.NewtonThrustAbilityDB>(out var th)
                ? ToThrustView(th, e, f) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<Pulsar4X.Movement.WarpAbilityDB>(out var wa)
                ? new WarpAbilityView(wa.MaxSpeed) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<Pulsar4X.Energy.EnergyGenAbilityDB>(out var eg)
                ? ToEnergyView(eg) : null,
            (e, f) => e.FactionOwnerID == f && e.HasDataBlob<ShipInfoDB>() ? ToShipPowerView(e) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<Pulsar4X.Movement.WarpMovingDB>(out var wm)
                ? new WarpMovingView(wm.CurrentNonNewtonionVectorMS.Length())
                {
                    EntryPointAbsolute = ToVec3(wm.EntryPointAbsolute),
                    ExitPointAbsolute = ToVec3(wm.ExitPointAbsolute),
                    ExitPointRelative = ToVec3(wm.ExitPointrelative),
                    TargetEntityId = wm.TargetEntity?.Id,
                }
                : null,
            (e, _) => e.TryGetDataBlob<SystemBodyInfoDB>(out var b) ? ToBodyView(b, e) : null,
            (e, _) => e.TryGetDataBlob<SystemBodyInfoDB>(out var sb) && e.HasDataBlob<MassVolumeDB>()
                ? ToBodySurfaceView(e, sb) : null,
            (e, _) => e.TryGetDataBlob<StarInfoDB>(out var s) ? ToStarView(s, e) : null,
            (e, f) => e.TryGetDataBlob<ColonyInfoDB>(out var c) ? ToColonyView(c, e, f) : null,
            (e, _) => e.TryGetDataBlob<AtmosphereDB>(out var a) ? ToAtmosphereView(a, a.OwningEntity?.Manager?.Game) : null,
            // Non-owners see a ship's class but not its internals (health, armor, crew).
            (e, f) => e.TryGetDataBlob<ShipInfoDB>(out var sh)
                ? (e.FactionOwnerID == f ? WithHull(ToShipView(sh, e, f), sh) : WithHull(new ShipView(ContactKnowsClass(e, f) ? sh.Design?.Name ?? "" : ""), sh))
                    with
                    {
                        Livery = LiveryOf(sh, e, f),
                        ReentryHeat = e.TryGetDataBlob<Pulsar4X.Movement.AerobrakeDB>(out var pass) ? Math.Round(pass.HeatShareAt(e.StarSysDateTime) * 20) / 20 : 0,
                        HeadingRad = sh.HeadingRadians,
                    }
                : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<OfficerSeatsDB>(out var seats) && seats.Seats.Count > 0
                ? ToOfficerSeatsView(seats, e, f) : null,
            (e, f) => e.FactionOwnerID != f ? ToContactView(e, f) : null,
            (e, f) => e.FactionOwnerID == f ? ToEmconView(e, f) : null,
            (e, f) => e.FactionOwnerID == f && e.HasDataBlob<ShipInfoDB>() ? ToShipRefitView(e, f) : null,
            (e, f) => ToGeoSurveyView(e, f),
            (e, _) => e.HasDataBlob<ColonizeableDB>() ? new ColonizableView() : null,
            (e, f) => e.TryGetDataBlob<MineralsDB>(out var md) ? ToMineralDepositsView(md, e, f) : null,
            // The splitting doom asteroid: each tracked body's chance of hitting, the debris cloud, and what a crust survey found inside.
            (e, _) => e.TryGetDataBlob<Pulsar4X.DoomAsteroid.DoomsdayAsteroidDB>(out var doom) ? ToDoomBodyView(doom, e) : null,
            (e, _) => e.TryGetDataBlob<Pulsar4X.DoomAsteroid.DebrisCloudDB>(out var cloud) ? ToDebrisCloudView(cloud) : null,
            // Wrecks, lifeboats and crates (docs/plans/wrecks-salvage-spec.md): neutral, seen by whoever sees them.
            (e, _) => e.TryGetDataBlob<Pulsar4X.Salvage.WreckDB>(out var wreck) ? ToWreckView(wreck, e) : null,
            (e, _) => e.TryGetDataBlob<Pulsar4X.Salvage.LifeboatDB>(out var boat) ? new LifeboatView(boat.Crew, boat.FactionId, boat.ShipName, boat.LaunchedAt) : null,
            (e, _) => e.TryGetDataBlob<CargoCrateDB>(out var crate)
                ? new CrateView(Pulsar4X.Salvage.Wrecks.CargoMassKg(e), crate.CreatedAt.AddDays(Pulsar4X.Salvage.WreckRules.CrateLifetimeDays)) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<Pulsar4X.Salvage.SalvageJobDB>(out var job)
                ? new SalvageJobView(job.WreckId, e.Manager.Game.GlobalManager.TryGetGlobalEntityById(job.WreckId, out var jw) ? jw.GetName(f) : "", job.WaitReason) : null,
            (e, f) => ToTowView(e, f),
            (e, f) => e.FactionOwnerID == f ? ToForeignPartsView(e, f) : null,
            (e, f) => ToArtefactSiteView(e, f),
            (e, f) => e.TryGetDataBlob<Pulsar4X.DoomAsteroid.AsteroidInteriorDB>(out var inside) && Pulsar4X.DoomAsteroid.DoomAsteroidScan.FeaturesKnownTo(e, f)
                ? new AsteroidInteriorView(inside.Structure.ToString(), inside.DominantClass.ToString(),
                    inside.Features.Select(x => new InteriorFeatureRow(x.Kind.ToString(), x.Material.ToString(), x.SizeM, x.Strength)).ToList())
                : null,
            (e, f) => e.TryGetDataBlob<JPSurveyableDB>(out var j) ? ToGravSurveyView(j, f) : null,
            // A jump point is only part of a faction's world once that faction has discovered it.
            (e, f) => e.TryGetDataBlob<JumpPointDB>(out var jp) && jp.IsDiscovered.Contains(f) ? ToJumpPointView(jp, e, f) : null,
            // The views below expose an entity's internals (cargo, installations, mining economics),
            // so they are only projected for the owning faction.
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<CargoStorageDB>(out var cs) ? ToCargoStorageView(cs, e) : null,
            // Shuttle job: a ship's shuttles while it moves cargo (the map draws them; view data only).
            (e, f) => e.FactionOwnerID == f ? CargoShuttles.ViewOf(e) : null,
            // Prefab drop pods exit 1219: a ship's drop pods leaving it for the colony below (the map draws them; view data only).
            (e, f) => e.FactionOwnerID == f ? DropPodExits.ViewOf(e) : null,
            // Cargo planes 1222: goods a colony sent to another on its body, flown on the map (view data only). Air traffic is
            // seen by anyone who sees the colony.
            (e, _) => e.HasDataBlob<ColonyInfoDB>() ? Pulsar4X.Logistics.CargoPlanes.ViewOf(e) : null,
            (e, f) => ToMarketView(e, f),
            (e, f) => BlendProjection.MarketOf(e, f),
            (e, f) => ToMarketHistoryView(e, f),
            (e, f) => ToIntelBookView(e, f),
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<InfrastructureDB>(out var inf)
                ? new InfrastructureView(inf.CapacityProvided, inf.CapacityRequired, inf.CapacityAvailable, inf.Efficiency,
                    HasInstalledInfrastructure(e),
                    GroundSurveyStationLayers(e))
                : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<Pulsar4X.Energy.ColonyPowerDB>(out var power) ? ToColonyPowerView(power, e) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<ComponentInstancesDB>(out var ci) ? ToInstallationsView(ci, e) : null,
            (e, f) => e.FactionOwnerID == f && e.HasDataBlob<ColonyInfoDB>() && e.TryGetDataBlob<ComponentInstancesDB>(out var cil)
                ? ToColonyLayoutView(cil, e) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<ColonyInfoDB>(out var site) ? ToColonyGroundView(site, e) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<DropPodLandingsDB>(out var pods) && pods.Landings.Count > 0
                ? new DropPodLandingsView(e.StarSysDateTime, pods.Landings
                    .Select(l => new DropPodLandingView(l.Seq, l.At, l.Name, l.Units, l.Pods, l.Atmosphere, l.Deployed, l.People, l.Cargo)).ToList())
                : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<ColonyWorkforceDB>(out var wf) ? ToWorkforceView(wf, e) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<ColonyNeedsDB>(out var needs) ? ToColonyNeedsView(needs, e) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<ColonyMigrationDB>(out var migration) ? ToMigrationView(migration, e, f) : null,
            (e, f) => e.FactionOwnerID == f && e.HasDataBlob<ColonyInfoDB>() ? ToCrewMarketView(e, f) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<ColonyInfoDB>(out var col) ? ToColonyMiningView(col, e, f) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<NavalAcademyDB>(out var na) ? ToNavalAcademyView(na, e) : null,
            (e, f) => e.FactionOwnerID == f && e.HasDataBlob<ColonyInfoDB>() ? ToRecruitmentView(e, f) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<IndustryAbilityDB>(out var ind) ? ToIndustryView(ind, e, f) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<LocalConstructionDB>(out var lc) ? ToConstructionView(lc, e, f) : null,
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<SurfaceLinkDB>(out var link) ? ToSurfaceLinkView(link, e, f) : null,
            // A lab's queue/economics are internal to its owner; other factions just see the entity.
            (e, f) => e.FactionOwnerID == f && e.TryGetDataBlob<ResearcherDB>(out var r) ? ToResearcherView(r, e, f) : null,
            (e, f) => e.FactionOwnerID == f && (e.HasDataBlob<Pulsar4X.Weapons.FireControlAbilityDB>() || e.HasDataBlob<Pulsar4X.Weapons.PointDefenceDB>())
                ? ToFireControlView(e) : null,
            (e, _) => e.TryGetDataBlob<Pulsar4X.Movement.NewtonMoveDB>(out var nm) ? ToNewtonMoveView(nm, e)
                : e.TryGetDataBlob<Pulsar4X.Movement.LowThrustSpiralDB>(out var spiral) ? ToSpiralNewtonMoveView(spiral, e)
                : null,
            (e, _) => e.TryGetDataBlob<Pulsar4X.Movement.NewtonSimpleMoveDB>(out var ns) ? ToNewtonSimpleMoveView(ns, e) : null,
            // The path ahead across sphere crossings, for the selected ship's predicted trajectory on the map (view data only).
            (e, f) => e.FactionOwnerID == f && e.HasDataBlob<ShipInfoDB>() ? ToPredictedTrajectoryView(e) : null,
            (e, _) => e.HasDataBlob<Pulsar4X.Weapons.ProjectileInfoDB>()
                ? ToProjectileView(e)
                : null,
            (e, _) => e.TryGetDataBlob<Pulsar4X.Weapons.BeamInfoDB>(out var beam) ? ToBeamView(beam, e) : null,
            (e, _) => e.TryGetDataBlob<Pulsar4X.Weapons.KineticSalvoDB>(out var salvo)
                ? new KineticSalvoView(ToVec3(salvo.VelocityVector), salvo.Rounds,
                    salvo.TargetEntity != null && salvo.TargetEntity.IsValid ? salvo.TargetEntity.Id : -1, salvo.WeaponName)
                : null,
        };

        private static Vec3 ToVec3(Pulsar4X.Orbital.Vector3 v) => new(v.X, v.Y, v.Z);

        /// <summary>
        /// The beam's line on the map. A beam that has not yet hit or missed is drawn from its firer to its target as
        /// they are now. Its stored endpoints are absolute and frozen at the tick it was fired, while the ships move on
        /// with their parent (about 15 km/s at Ceres), so they left the line floating beside the ships at the wrong
        /// angle. A missed beam flies on at light speed and keeps its own last segment.
        /// </summary>
        private static BeamView ToBeamView(Pulsar4X.Weapons.BeamInfoDB beam, Entity e)
        {
            if (beam.BeamState != Pulsar4X.Weapons.BeamInfoDB.BeamStates.MissedTarget
                && e.Manager != null
                && e.Manager.TryGetEntityById(beam.FiredBy, out var firer) && firer.IsValid
                && firer.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var firerPos)
                && beam.TargetEntity != null && beam.TargetEntity.IsValid
                && beam.TargetEntity.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var targetPos))
                return new BeamView(ToVec3(firerPos.AbsolutePosition), ToVec3(targetPos.AbsolutePosition));
            return new BeamView(ToVec3(beam.Positions.Item1), ToVec3(beam.Positions.Item2));
        }

        private static PositionView ToPositionView(Pulsar4X.Movement.PositionDB p)
            => new(new Vec3(p.AbsolutePosition.X, p.AbsolutePosition.Y, p.AbsolutePosition.Z),
                   new Vec3(p.RelativePosition.X, p.RelativePosition.Y, p.RelativePosition.Z),
                   p.Parent?.Id);

        private static OrbitView ToOrbitView(OrbitDB o)
            => new(o.SemiMajorAxis / 1000.0,   // engine stores SMA in metres
                   o.Eccentricity, o.OrbitalPeriod.TotalSeconds, o.Parent?.Id)
            {
                SemiMajorAxisM = o.SemiMajorAxis,
                InclinationRad = o.Inclination,
                LongitudeOfAscendingNodeRad = o.LongitudeOfAscendingNode,
                ArgumentOfPeriapsisRad = o.ArgumentOfPeriapsis,
                MeanAnomalyAtEpochRad = o.MeanAnomalyAtEpoch,
                MeanMotionRadPerSec = o.MeanMotion,
                Epoch = o.Epoch,
                StandardGravParameter = o.GravitationalParameter_m3S2,
                ParentSoiRadiusM = FiniteSoi(o.ParentDB is OrbitDB parentOrbit ? OrbitMath.GetSOIRadius(parentOrbit) : 0),
                SoiRadiusM = FiniteSoi(o.Parent != null ? OrbitMath.GetSOIRadius(o) : 0),
            };

        /// <summary>The star's sphere is infinite. The map draws no ring for that.</summary>
        static double FiniteSoi(double radius)
            => double.IsFinite(radius) && radius > 0 ? radius : 0;

        private static OrbitView ToOrbitView(Pulsar4X.Orbital.KeplerElements ke, int? parentId)
            => new(ke.SemiMajorAxis / 1000.0, ke.Eccentricity, ke.Period, parentId)
            {
                SemiMajorAxisM = ke.SemiMajorAxis,
                InclinationRad = ke.Inclination,
                LongitudeOfAscendingNodeRad = ke.LoAN,
                ArgumentOfPeriapsisRad = ke.AoP,
                MeanAnomalyAtEpochRad = ke.MeanAnomalyAtEpoch,
                MeanMotionRadPerSec = ke.MeanMotion,
                Epoch = ke.Epoch,
                StandardGravParameter = ke.StandardGravParameter,
            };

        /// <summary>The ship's power ring: generation the plants can give now against current demand.</summary>
        private static ShipPowerView ToShipPowerView(Entity ship)
        {
            if (!ship.TryGetDataBlob<Pulsar4X.Energy.EnergyGenAbilityDB>(out var energy))
                return new ShipPowerView(0, 0, 0, 0, false);

            double stored = 0, storeMax = 0;
            if (energy.EnergyType?.UniqueID is { } energyType)
            {
                energy.EnergyStored.TryGetValue(energyType, out stored);
                energy.EnergyStoreMax.TryGetValue(energyType, out storeMax);
            }
            bool hasPlant = energy.MaxOutputFromReactor > 0 || energy.MaxOutputFromSolar > 0 || storeMax > 0
                || energy.MaxOutputFromCells > 0 || (energy.DecaySources?.Count ?? 0) > 0;
            // Crew plan phase 4: the engine's must-run demand is warp plus life support. The view's
            // Demand_kW (and so TotalDemand_kW, Share, Delivered_kW) stays warp-only; life support has its own fields.
            double mustRun = Math.Max(0, energy.Demand);
            double lifeSupport = Math.Min(mustRun, ShipCrew.LifeSupport(ship));
            double demand = Math.Max(0, mustRun - lifeSupport);
            double generation = energy.TotalOutputMax;
            // Life support is served by the plant and, while there is charge, the batteries (up to their discharge limit).
            double fromStore = stored > 1e-9 ? Math.Max(0, energy.DischargeLimit_kW) : 0;
            double lifeSupportShare = mustRun > 0 ? Math.Clamp((generation + fromStore) / mustRun, 0, 1) : 1;
            double aux = Math.Max(0, energy.AuxDemand);
            double auxServed = Math.Clamp(energy.AuxServed, 0, aux);
            // The engine's step model (EnergyGenProcessor.Phases): with room in the store, Battery charge takes
            // what is left at its place in the priority order, up to the charge limit (by default the spare over
            // the must-run demand, before the other loads).
            double charging = storeMax - stored > 1e-9 ? Pulsar4X.Energy.EnergyGenProcessor.StoreRates(energy).chargeIn : 0;
            var order = energy.PriorityOrder ?? Pulsar4X.Energy.ShipPowerPriorityOrder.Default.ToList();
            bool loadsBelowCharge = order.IndexOf(Pulsar4X.Energy.ShipPowerPriority.Loads) > order.IndexOf(Pulsar4X.Energy.ShipPowerPriority.BatteryCharge);
            double battery = Pulsar4X.Energy.EnergyGenProcessor.BatteryRate(energy);
            double? timeTo = storeMax > 0 && battery > 0 ? (storeMax - Math.Max(0, stored)) / battery
                : storeMax > 0 && battery < 0 ? Math.Max(0, stored) / -battery
                : null;
            return new ShipPowerView(generation, demand, stored, storeMax, hasPlant)
            {
                AuxDemand_kW = aux,
                AuxServed_kW = auxServed,
                Charging_kW = charging,
                Battery_kW = battery,
                StoredFraction = storeMax > 0 ? Math.Clamp(stored / storeMax, 0, 1) : 0,
                MaxCharge_kW = storeMax > 0 ? FiniteRate(energy.ChargeLimit_kW, storeMax) : 0,
                MaxDischarge_kW = storeMax > 0 ? FiniteRate(energy.DischargeLimit_kW, storeMax) : 0,
                TimeToFullOrEmpty_s = timeTo,
                HasDispatched = true,
                LastDispatch = null,
                Sources = ShipPowerSources(ship, energy),
                History = Pulsar4X.Energy.ShipPowerLog.UpTo(ship, energy, ship.StarSysDateTime)
                    .Select(s => new ShipPowerSampleView(s.From, s.To, s.Flow.Solar, s.Flow.Isotopes, s.Flow.Reactor, s.Flow.Cells, s.Flow.Batteries,
                        s.Flow.LifeSupport, s.Flow.Engines, s.Flow.Sensors, s.Flow.OtherLoads))
                    .ToList(),
                LoadGroups = ShipPowerLoadGroups(ship, mustRun, lifeSupport, lifeSupportShare, generation, aux, auxServed, charging, loadsBelowCharge),
                PriorityOrder = order.Select(e => (ShipPowerPriorityEntry)(int)e).ToList(),
                // Crew plan phase 4: life support is booked into the plant's must-run demand.
                HasLifeSupport = ship.HasDataBlob<ShipCrewDB>(),
                LifeSupportCrew = ShipCrew.Aboard(ship),
                LifeSupportPerCrew_kW = ship.HasDataBlob<ShipCrewDB>() ? ShipCrew.KWPerCrew(ship) : 0,
                LifeSupport_kW = ShipCrew.LifeSupport(ship),
                LifeSupportServed_kW = lifeSupport * lifeSupportShare,
                LifeSupportServedFraction = lifeSupport > 0 ? lifeSupportShare : 1,
                LifeSupportMustRun = true,
            };
        }

        /// <summary>
        /// A store limit for the view: an unrated store (no limit) shows as its whole capacity per
        /// second, which is what the engine can move in its shortest step.
        /// </summary>
        private static double FiniteRate(double limit_kW, double storeMax_kJ)
            => double.IsFinite(limit_kW) ? Math.Max(0, limit_kW) : storeMax_kJ;

        /// <summary>The installed designs on a ship carrying attribute T, with their copy counts.</summary>
        private static List<(ComponentDesign design, int count, T atb)> DesignsWith<T>(Entity ship) where T : IComponentDesignAttribute
        {
            var list = new List<(ComponentDesign, int, T)>();
            if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var ci))
                return list;
            foreach (var instances in ci.ComponentsByDesign.Values)
            {
                if (instances.Count == 0)
                    continue;
                var design = instances[0].Design;
                if (design != null && design.TryGetAttribute<T>(out var atb))
                    list.Add((design, instances.Count, atb));
            }
            return list.OrderBy(d => d.Item1.Name).ToList();
        }

        static string DesignNames<T>(List<(ComponentDesign design, int count, T atb)> designs, string fallback)
            => designs.Count == 0 ? fallback : string.Join(", ", designs.Select(d => d.design.Name).Distinct());

        const double SecondsPerYear = 365.25 * 86400.0;

        /// <summary>
        /// Solar, RTG, reactor and fuel-cell rows in dispatch order, from the ship's EnergyGenAbilityDB
        /// (phase 6: DecaySources, LocalFuel, cell propellant in the hold). Names and counts come from the
        /// installed designs; a kind is listed when the plant has it even if no design is found.
        /// </summary>
        private static IReadOnlyList<ShipPowerSourceRow> ShipPowerSources(Entity ship, Pulsar4X.Energy.EnergyGenAbilityDB energy)
        {
            var rows = new List<ShipPowerSourceRow>();
            var flow = Pulsar4X.Energy.ShipPowerLog.CanRun(energy) ? Pulsar4X.Energy.ShipPowerLog.Flow(ship, energy, 0) : null;
            var generators = DesignsWith<Pulsar4X.Energy.EnergyGenerationAtb>(ship);
            var cells = generators.Where(g => g.atb.TankFed > 0).ToList();
            var isotopes = generators.Where(g => g.atb.TankFed <= 0 && g.atb.HalfLife_s > 0).ToList();
            var reactors = generators.Where(g => g.atb.TankFed <= 0 && !(g.atb.HalfLife_s > 0)).ToList();
            var library = ship.Manager != null ? ship.GetFactionCargoDefinitions() : null;
            string FuelName(string id) => library?.GetAny(id)?.Name ?? id;

            var solar = DesignsWith<Pulsar4X.Energy.EnergySolarGenerationAtb>(ship);
            if (energy.MaxOutputFromSolar > 0 || solar.Count > 0 || energy.SolarPanels.Count > 0)
            {
                double solarKw = Math.Max(0, energy.MaxOutputFromSolar);
                rows.Add(new ShipPowerSourceRow("Solar", DesignNames(solar, "Solar panels"),
                    solar.Count > 0 ? solar.Sum(s => s.count) : energy.SolarPanels.Count, solarKw, solarKw)
                {
                    Note = solarKw > 0 ? null : "No sunlight",
                    Making_kW = flow?.Solar ?? 0,
                });
            }

            var sources = energy.DecaySources ?? new List<Pulsar4X.Energy.DecaySource>();
            if (sources.Count > 0)
            {
                double halfLife = sources.Where(d => d.HalfLife_s > 0).Select(d => d.HalfLife_s).DefaultIfEmpty(0).Max();
                rows.Add(new ShipPowerSourceRow("RTG", DesignNames(isotopes, "RTG"),
                    isotopes.Count > 0 ? isotopes.Sum(i => i.count) : sources.Count,
                    energy.DecayOutputMax, sources.Sum(d => Math.Max(0, d.Output_kW)))
                {
                    HalfLife_years = halfLife > 0 ? halfLife / SecondsPerYear : null,
                    Making_kW = flow?.Isotopes ?? 0,
                });
            }

            if (energy.MaxOutputFromReactor > 0)
            {
                string fuelId = energy.TotalFuelUseAtMax.type ?? "";
                bool tracksFuel = energy.TotalFuelUseAtMax.maxUse > 0;
                rows.Add(new ShipPowerSourceRow("Reactor", DesignNames(reactors, "Reactor"),
                    reactors.Sum(r => r.count), energy.ReactorOutputMax, energy.MaxOutputFromReactor)
                {
                    FuelId = fuelId.Length > 0 ? fuelId : null,
                    FuelName = fuelId.Length > 0 ? FuelName(fuelId) : null,
                    FuelRemaining_kg = tracksFuel ? Math.Max(0, energy.LocalFuel) : null,
                    FuelBurnAtFull_kgPerS = tracksFuel ? energy.TotalFuelUseAtMax.maxUse : null,
                    Note = energy.ReactorOutOfFuel ? "Out of fuel" : null,
                    Making_kW = flow?.Reactor ?? 0,
                });
            }

            if (energy.MaxOutputFromCells > 0)
            {
                string fuelId = energy.CellFuelUseAtMax.type ?? "";
                double left = energy.CellFuelAvailable_kg;
                rows.Add(new ShipPowerSourceRow("Fuel cell", DesignNames(cells, "Fuel cell"),
                    cells.Sum(c => c.count), energy.CellsOutputMax, energy.MaxOutputFromCells)
                {
                    FuelId = fuelId.Length > 0 ? fuelId : null,
                    FuelName = fuelId.Length > 0 ? FuelName(fuelId) : null,
                    FuelRemaining_kg = left,
                    FuelBurnAtFull_kgPerS = energy.CellFuelUseAtMax.maxUse > 0 ? energy.CellFuelUseAtMax.maxUse : null,
                    Note = left > 0 ? null : "No propellant in the hold",
                    Making_kW = flow?.Cells ?? 0,
                });
            }
            return rows;
        }

        static string StateFor(double share) => share >= 1 - 1e-9 ? "Powered" : share <= 1e-9 ? "No power" : "Partial";

        /// <summary>
        /// Loads by kind. Warp draws EnergyGenAbilityDB.Demand and is served first; sensors and other
        /// consumers (PowerConsumerAtb, phase 6 AuxDemand) share what is spare once the batteries are full,
        /// so both groups get the same share. Miners draw per dig (ShipPower.DrawEnergy) and keep no kW
        /// load, so their state comes from the running mining order's report.
        /// </summary>
        private static bool IsSensorLoad(ComponentDesign design) => Pulsar4X.Energy.ShipPowerLog.IsSensorLoad(design);

        private static IReadOnlyList<ShipPowerLoadGroup> ShipPowerLoadGroups(Entity ship, double demand, double lifeSupport, double lifeSupportShare,
            double generation, double aux, double auxServed, double charging, bool loadsBelowCharge)
        {
            var groups = new List<ShipPowerLoadGroup>();

            // Crew plan phase 4: life support is part of the must-run demand; show it apart from the warp.
            double mustRunShare = demand > 0 ? Math.Clamp(generation / demand, 0, 1) : 1;
            if (lifeSupport > 0)
            {
                int aboard = ShipCrew.Aboard(ship);
                groups.Add(new ShipPowerLoadGroup("Life support", lifeSupport, lifeSupport * lifeSupportShare, lifeSupportShare,
                    StateFor(lifeSupportShare),
                    new List<ShipPowerLoadRow> { new ShipPowerLoadRow("life-support", "Crew life support", aboard, lifeSupport,
                        $"{ShipCrew.KWPerCrew(ship):0.###} kW per crew aboard; must run") },
                    null));
            }
            demand = Math.Max(0, demand - lifeSupport);

            var drives = DesignsWith<Pulsar4X.Movement.WarpDriveAtb>(ship);
            // Electric (ion, plasma) drives: booked into the must-run demand while a spiral burns.
            var electric = DesignsWith<Pulsar4X.Movement.NewtonionThrustAtb>(ship).Where(d => d.atb.PowerDraw_kW > 0).ToList();
            if (drives.Count > 0 || electric.Count > 0 || demand > 0)
            {
                double share = demand > 0 ? mustRunShare : 1;
                var rows = drives.Select(d => new ShipPowerLoadRow(d.design.UniqueID, d.design.Name, d.count,
                    d.atb.BubbleSustainCost * d.count, "Bubble sustain; creating a bubble draws more for a moment")).ToList();
                if (electric.Count > 0)
                {
                    var leg = ship.TryGetDataBlob<Pulsar4X.Movement.LowThrustSpiralDB>(out var l) ? l : null;
                    double booked = leg?.DriveDemand_kW ?? 0;
                    double nameplate = electric.Sum(d => d.atb.PowerDraw_kW * d.count);
                    bool burning = leg?.Status == Pulsar4X.Movement.LowThrustSpiralStatus.Burning;
                    foreach (var d in electric)
                    {
                        double kw = d.atb.PowerDraw_kW * d.count;
                        string note = !burning ? "Draws only while a low-thrust spiral burns"
                            : booked <= 1e-9 ? "Burning, no spare power: thrust waits for the plant"
                            : $"Burning at {Math.Clamp(booked / nameplate, 0, 1):P0} thrust ({booked * kw / nameplate:N0} kW)";
                        rows.Add(new ShipPowerLoadRow(d.design.UniqueID, d.design.Name, d.count, kw, note));
                    }
                }
                string idle = drives.Count > 0 && electric.Count > 0 ? "Not warping or thrusting; the drives draw nothing"
                    : electric.Count > 0 ? "Not thrusting; the drives draw nothing"
                    : "Not warping; the drives draw nothing";
                groups.Add(new ShipPowerLoadGroup("Engines and warp", demand, demand * share, share,
                    demand > 0 ? StateFor(share) : "Idle", rows,
                    demand > 0 ? null : idle));
            }

            var consumers = DesignsWith<Pulsar4X.Energy.PowerConsumerAtb>(ship).Where(c => c.atb.Draw_kW > 0).ToList();
            double auxShare = aux > 0 ? Math.Clamp(auxServed / aux, 0, 1) : 1;
            // Waiting on a charge is not a shortage: the plant has output, it goes to the batteries first.
            // (Above Battery charge the loads are served before it, so it gets nothing while they are short.)
            bool waitingOnCharge = aux > 0 && auxServed < aux && charging > 0;
            string? auxNote = waitingOnCharge
                ? $"Waiting for the batteries: they charge first ({charging:0.###} kW spare), then these run"
                : aux > 0 && auxServed < aux
                    ? loadsBelowCharge
                        ? "Runs on spare output once the batteries are full, after warp and charging"
                        : "Short: generation (and the batteries, if Battery discharge is above these loads) cannot cover them"
                    : null;
            foreach (var (kind, sensors) in new[] { ("Sensors", true), ("Other loads", false) })
            {
                var mine = consumers.Where(c => IsSensorLoad(c.design) == sensors).ToList();
                if (mine.Count == 0)
                    continue;
                double kw = mine.Sum(c => c.atb.Draw_kW * c.count);
                groups.Add(new ShipPowerLoadGroup(kind, kw, kw * auxShare, auxShare, waitingOnCharge ? "Charging" : StateFor(auxShare),
                    mine.Select(c => new ShipPowerLoadRow(c.design.UniqueID, c.design.Name, c.count, c.atb.Draw_kW * c.count)).ToList(),
                    auxNote));
            }

            var miners = DesignsWith<AsteroidMinerAtb>(ship);
            if (miners.Count > 0)
            {
                var order = ship.TryGetDataBlob<ActionQueueDB>(out var queue)
                    ? queue.ActionList.OfType<AsteroidMineOrder>().FirstOrDefault()
                    : null;
                // An order that has not run yet reports nothing, which reads as idle.
                string details = order?.Details ?? "";
                (string state, double? share) = details switch
                {
                    "Mining" => ("Powered", (double?)1),
                    "No power for the miner" => ("No power", 0),
                    "Mining, short of power" => ("Partial", null),
                    _ => ("Idle", null),
                };
                groups.Add(new ShipPowerLoadGroup("Miners", 0, 0, share, state,
                    miners.Select(m => new ShipPowerLoadRow(m.design.UniqueID, m.design.Name, m.count, 0,
                        $"{m.atb.UnitsPerDay * m.count:N0} units/day")).ToList(),
                    "Each dig draws the minerals' extraction energy from spare output, then the batteries"));
            }
            return groups;
        }

        private static EnergyView? ToEnergyView(Pulsar4X.Energy.EnergyGenAbilityDB energy)
        {
            string? energyType = energy.EnergyType?.UniqueID;
            if (energyType == null
                || !energy.EnergyStored.TryGetValue(energyType, out double stored)
                || !energy.EnergyStoreMax.TryGetValue(energyType, out double storeMax))
                return null;

            // Unroll the engine's ring buffer into chronological order for plotting.
            var histogram = new List<EnergyHistogramPoint>(energy.Histogram.Count);
            for (int i = 0; i < energy.Histogram.Count; i++)
            {
                var sample = energy.Histogram[(energy.HistogramIndex + i) % energy.Histogram.Count];
                histogram.Add(new EnergyHistogramPoint(sample.seconds, sample.outputval, sample.demandval, sample.storval));
            }

            return new EnergyView(energy.Load, energy.Output, energy.TotalOutputMax, energy.Demand, stored, storeMax)
            {
                Histogram = histogram,
            };
        }

        private static NewtonMoveView ToNewtonMoveView(Pulsar4X.Movement.NewtonMoveDB n, Entity entity)
        {
            double thrust = entity.TryGetDataBlob<Pulsar4X.Movement.NewtonThrustAbilityDB>(out var thrustAbility)
                ? thrustAbility.ThrustInNewtons
                : 0;
            return new NewtonMoveView(
                n.SOIParent?.Id,
                n.SOIParent?.GetSOI_m() ?? 0,
                ToVec3(n.CurrentVector_ms),
                ToVec3(n.ManuverDeltaV),
                thrust,
                ToOrbitView(n.GetElements(), n.SOIParent?.Id))
            {
                Burning = Pulsar4X.Movement.EngineThrottle.Burning(n, entity.StarSysDateTime),
                ThrottleFraction = thrust > 0 && Pulsar4X.Movement.EngineThrottle.Burning(n, entity.StarSysDateTime) ? 1 : 0,
                BurnStartsAt = n.ActionOnDateTime,
                Propellant = thrustAbility?.FuelType,
            };
        }

        /// <summary>
        /// A burning low-thrust spiral leg as Newtonian thrust: the trajectory is the osculating
        /// circle the processor keeps in OrbitDB, and the manoeuvre is the leg's remaining Δv along
        /// the thrust (prograde climbing, retrograde descending). Without this the ship carries only
        /// an OrbitView, and the map draws and styles it as a plain elliptical orbit.
        /// A leg waiting for its window or finished is a coast: no view.
        /// </summary>
        internal static NewtonMoveView? ToSpiralNewtonMoveView(Pulsar4X.Movement.LowThrustSpiralDB leg, Entity entity)
        {
            if (leg.Status != Pulsar4X.Movement.LowThrustSpiralStatus.Burning || leg.SOIParent == null
                || !entity.TryGetDataBlob<OrbitDB>(out var orbit) || !entity.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var position))
                return null;
            double mu = orbit.GravitationalParameter_m3S2;
            var rel = position.RelativePosition;
            double r = rel.Length();
            if (!(mu > 0) || !(r > 0))
                return null;
            double speed = Pulsar4X.Orbital.LowThrustSpiral.CircularSpeed(mu, r);
            var prograde = new Pulsar4X.Orbital.Vector3(-rel.Y / r, rel.X / r, 0) * (leg.Sense >= 0 ? 1 : -1);
            var velocity = prograde * speed;
            double remaining = Math.Abs(speed - Pulsar4X.Orbital.LowThrustSpiral.CircularSpeed(mu, leg.TargetRadius_m));
            // Climbing thrusts prograde, descending retrograde. Never zero while burning (it is the thrust flag).
            var burn = prograde * (leg.TargetRadius_m >= r ? 1 : -1) * Math.Max(remaining, 1e-3);
            double thrust = entity.TryGetDataBlob<Pulsar4X.Movement.NewtonThrustAbilityDB>(out var thrustAbility)
                ? thrustAbility.ThrustInNewtons * Math.Clamp(leg.LastThrottle, 0, 1)
                : 0;
            return new NewtonMoveView(
                leg.SOIParent.Id,
                leg.SOIParent.GetSOI_m(),
                ToVec3(velocity),
                ToVec3(burn),
                thrust,
                ToOrbitView(orbit))
            {
                Burning = true,
                ThrottleFraction = thrust > 0 ? Math.Clamp(leg.LastThrottle, 0, 1) : 0,
                Propellant = thrustAbility?.FuelType,
            };
        }

        /// <summary>The ship's predicted path across sphere crossings (<see cref="Pulsar4X.Movement.PredictedTrajectory"/>); null when there is none.</summary>
        internal static PredictedTrajectoryView? ToPredictedTrajectoryView(Entity ship)
        {
            var path = Pulsar4X.Movement.PredictedTrajectory.Build(ship, ship.StarSysDateTime);
            if (path == null)
                return null;
            var legs = path.Legs
                .Select(l => new PredictedLegView(ToOrbitView(l.Conic, l.Parent.Id), l.From, l.Until, l.Anchor.Id, ToVec3(l.AnchorOffset)))
                .ToList();
            var crossings = path.Crossings
                .Select(c => new SoiCrossingView(c.At, c.FromBody.Id, c.ToBody.Id, c.Exit, c.Anchor.Id, ToVec3(c.AnchorOffset)))
                .ToList();
            var burns = path.Burns
                .Select(b => new PredictedBurnView(b.Label, b.At, b.Until, b.DeltaV, ToVec3(b.Direction), b.LegIndex))
                .ToList();
            return new PredictedTrajectoryView(legs, crossings, path.Target?.Id) { Burns = burns };
        }

        private static NewtonSimpleMoveView ToNewtonSimpleMoveView(Pulsar4X.Movement.NewtonSimpleMoveDB n, Entity entity)
        {
            bool burning = Pulsar4X.Movement.EngineThrottle.Burning(n, entity.StarSysDateTime);
            bool thrust = entity.TryGetDataBlob<Pulsar4X.Movement.NewtonThrustAbilityDB>(out var thrustAbility) && thrustAbility.ThrustInNewtons > 0;
            return new(n.SOIParent?.Id,
                   n.SOIParent?.GetSOI_m() ?? 0,
                   ToOrbitView(n.CurrentTrajectory, n.SOIParent?.Id))
            {
                BurnDeltaVMps = ToVec3(NewtonSimpleBurnNow(n, entity.StarSysDateTime)),
                BurnStartsAt = n.ActionOnDateTime,
                Burning = burning,
                ThrottleFraction = thrust && burning ? 1 : 0,
                Propellant = thrustAbility?.FuelType,
            };

        }
        /// <summary>
        /// Which way a simple (orbit-to-orbit) burn thrusts now, for the map's ship heading: the velocity change from the start
        /// trajectory to the target one at the burn's node, kept in the ship's radial/along-track frame and turned to where the
        /// ship is now on its current trajectory (the node can lie a while back). Zero once the burn is over, or when it has no
        /// usable direction. SOI-parent frame, world axes, m/s.
        /// </summary>
        internal static Pulsar4X.Orbital.Vector3 NewtonSimpleBurnNow(Pulsar4X.Movement.NewtonSimpleMoveDB n, DateTime now)
            => Pulsar4X.Movement.NewtonSimpleProcessor.BurnDirection(n, now);

        /// <summary>The body's surface inputs and premade pictures, and its rings: the blueprint's, else (a generated giant) rings
        /// from its surface seed now and then (map-zoom item 6).</summary>
        private static BodySurfaceView ToBodySurfaceView(Entity e, SystemBodyInfoDB sb)
        {
            var p = BodySurfaces.ParamsFor(e);
            var rings = sb.Rings;
            if (rings == null && !sb.FromBlueprint && e.TryGetDataBlob<MassVolumeDB>(out var mv))
                rings = Pulsar4X.Api.Surfaces.BodyRings.Generated(p.Seed, p.Style, mv.RadiusInM);
            return new BodySurfaceView(p) { TexturePath = sb.SurfaceTexture, MaskPath = sb.SurfaceMask, Rings = rings };
        }

        private static BodyView ToBodyView(SystemBodyInfoDB b, Entity e)
            => new(b.BodyType.ToDescription(), b.Gravity, b.BaseTemperature, b.LengthOfDay,
                   b.AxialTilt, b.Tectonics.ToDescription(), b.MagneticField, b.SupportsPopulations,
                   b.RadiationLevel, b.AtmosphericDust)
            {
                Albedo = b.Albedo.Percent,
                PoleAzimuthDeg = Pulsar4X.Galaxy.BodyOrientation.PoleAzimuth(e) * 180 / Math.PI,
            };

        private static AtmosphereView ToAtmosphereView(AtmosphereDB a, Game? game)
        {
            var composition = new List<GasAmount>(a.CompositionByPercent.Count);
            foreach (var (gasId, percent) in a.CompositionByPercent)
            {
                string name = game != null && game.AtmosphericGases.TryGetValue(gasId, out var gas) ? gas.Name : gasId;
                a.Composition.TryGetValue(gasId, out var partialPressure);
                composition.Add(new GasAmount(name, percent, gasId, partialPressure));
            }

            return new AtmosphereView(a.SurfaceTemperature, a.Pressure, a.Hydrosphere, (double)a.HydrosphereExtent)
            {
                Composition = composition,
            };
        }

        /// <summary>
        /// The viewing faction's sensor contact on <paramref name="e"/>, else one shared with it, or null. A shared one counts only
        /// when it is why the viewer sees the entity: an owner who opened its ship to us tells more than a friend's sensors.
        /// </summary>
        private static Pulsar4X.Sensors.SensorContact? ContactOf(Entity e, int factionId)
        {
            if (e.Manager == null || e.FactionOwnerID == factionId)
                return null;
            var own = e.Manager.FindSensorContacts(factionId);
            if (own != null && own.TryGetSensorContact(e.Id, out var contact))
                return contact?.SensorInfo != null ? contact : null;
            return e.Manager.GrantedByOwner(e, factionId) ? null : e.Manager.FindSharedContact(factionId, e.Id);
        }

        /// <summary>A foreign ship's or missile's name below <see cref="Pulsar4X.Sensors.ContactIdLevel.Identified"/>: what the sensors make of it. Null otherwise.</summary>
        private static string? ContactLabel(Entity e, int factionId)
        {
            if (!e.HasDataBlob<ShipInfoDB>())
                return null;
            var contact = ContactOf(e, factionId);
            if (contact == null || contact.SensorInfo.IdLevel >= Pulsar4X.Sensors.ContactIdLevel.Identified)
                return null;
            e.TryGetDataBlob<ShipInfoDB>(out var ship);
            return Pulsar4X.Sensors.ContactIdentification.Label(contact.SensorInfo.IdLevel, "Ship",
                Pulsar4X.Sensors.SensorTools.TargetSize_m(e), ship?.Design?.Name ?? "", contact.Name);
        }

        /// <summary>The viewing faction may see a foreign ship's class: it has no contact on it (shared or scripted sight), or one at Class or better.</summary>
        private static bool ContactKnowsClass(Entity e, int factionId)
        {
            var contact = ContactOf(e, factionId);
            return contact == null || contact.SensorInfo.IdLevel >= Pulsar4X.Sensors.ContactIdLevel.Class;
        }

        /// <summary>The viewing faction's contact on a foreign entity (docs/plans/sensor-rework.md, identification ladder).</summary>
        /// <summary>For the owner of the tug: a ship that can tow or is towing, and what it tows (a wreck is no one's).</summary>
        private static TowView? ToTowView(Entity e, int factionId)
        {
            var tug = Tow.TugOf(e);
            if ((tug ?? e).FactionOwnerID != factionId || !(tug ?? e).HasDataBlob<ShipInfoDB>())
                return null;
            var towed = Tow.TowedBy(e);
            double rating = Tow.RatingOf(e);
            if (tug == null && towed == null && rating <= 0)
                return null;
            return new TowView(towed?.Id, towed?.GetName(factionId) ?? "", tug?.Id, tug?.GetName(factionId) ?? "",
                tug != null ? Tow.MassOf(e) : towed != null ? Tow.MassOf(towed) : 0, rating);
        }

        private static ContactView? ToContactView(Entity e, int factionId)
        {
            var contact = ContactOf(e, factionId);
            if (contact == null)
                return null;
            var info = contact.SensorInfo;
            bool isShip = e.TryGetDataBlob<ShipInfoDB>(out var ship);
            string kind = isShip ? "Ship" : e.HasDataBlob<Pulsar4X.Weapons.ProjectileInfoDB>() ? "Missile" : e.HasDataBlob<ColonyInfoDB>() ? "Colony" : "Object";
            string label = Pulsar4X.Sensors.ContactIdentification.Label(info.IdLevel, kind, Pulsar4X.Sensors.SensorTools.TargetSize_m(e),
                isShip ? ship!.Design?.Name ?? "" : "", contact.Name);
            var view = new ContactView((ContactIdLevelView)info.IdLevel, label, info.HighestDetectionQuality.SignalQuality.Percent,
                info.BestSignalToNoise, info.BestElements, info.RangeKnown, info.RangeError, info.EstimateError)
            {
                LastDetection = info.LastDetection,
                PaintingUs = info.PaintingUsAt != default && info.LastDetection - info.PaintingUsAt <= TimeSpan.FromHours(2),
            };
            if (info.IdLevel >= Pulsar4X.Sensors.ContactIdLevel.Size && e.TryGetDataBlob<MassVolumeDB>(out var mv))
            {
                var (mass, massErr) = info.Estimate(mv.MassTotal - mv.TowedMass);
                view = view with { MassEstimateKg = mass, MassErrorKg = massErr };
            }
            if (e.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var pos) && (e.HasDataBlob<Pulsar4X.Movement.NewtonMoveDB>() || e.HasDataBlob<OrbitDB>()))
            {
                double speed = Pulsar4X.Movement.MoveMath.GetRelativeState(e).Velocity.Length();
                var (est, err) = info.Estimate(speed);
                view = view with { SpeedEstimate_ms = est, SpeedError_ms = err };
            }
            if (isShip || e.HasDataBlob<Pulsar4X.Weapons.ProjectileInfoDB>())
                view = WithSpectrum(view, e, factionId);
            return WithTrack(view, e.Manager!, e.Id, info.FactionId, factionId);
        }

        /// <summary>The contact's spectrum at the faction's nearest scanner in the system, and that scanner's most sensitive receiver.</summary>
        private static ContactView WithSpectrum(ContactView view, Entity e, int factionId)
        {
            if (e.Manager == null || !e.TryGetDataBlob<Pulsar4X.Sensors.SensorProfileDB>(out var profile) || !e.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var there))
                return view;
            Entity? nearest = null;
            double best = double.MaxValue;
            Orbital.Vector3 here = default;
            foreach (var scanner in e.Manager.GetAllEntitiesWithDataBlob<Pulsar4X.Sensors.SensorAbilityDB>())
            {
                if (scanner.FactionOwnerID != factionId || Pulsar4X.Sensors.SensorScan.ScannerPosition(scanner) is not { } at)
                    continue;
                double d = (at - there.AbsolutePosition).Length();
                if (d < best)
                {
                    best = d;
                    nearest = scanner;
                    here = at;
                }
            }
            if (nearest == null)
                return view;
            var spectrum = Pulsar4X.Sensors.SensorTools.AttenuatedForDistance(profile, there.AbsolutePosition, here)
                .Select(kv => new SpectrumTriangle(kv.Key.WavelengthMin_nm, kv.Key.WavelengthAverage_nm, kv.Key.WavelengthMax_nm, kv.Value)
                {
                    StarCurve_K = kv.Key.Starlight ? kv.Key.Blackbody_K : 0,
                })
                .ToList();
            SensorV? v = null;
            if (!nearest.TryGetDataBlob<Pulsar4X.Sensors.SensorAbilityDB>(out var sensorAbilityDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Sensors.SensorAbilityDB));
            foreach (var receiver in sensorAbilityDB.InstanceAtributes)
            {
                if (receiver.IsEnergyGen)
                    continue;
                var band = receiver.RecevingWaveformCapabilty;
                if (v == null || receiver.BestSensitivity_W < v.Best_Wm2)
                    v = new SensorV(band.WavelengthMin_nm, band.WavelengthAverage_nm, band.WavelengthMax_nm, receiver.BestSensitivity_W, receiver.WorstSensitivity_W, nearest.GetName(factionId));
            }
            return view with { Spectrum = spectrum, BestSensor = v };
        }

        /// <summary>Emission control and active-sensor pointing for the owner (ships, colonies and fleets).</summary>
        private static EmconView? ToEmconView(Entity e, int factionId)
        {
            if (e.TryGetDataBlob<Pulsar4X.Fleets.FleetDB>(out var fleet) && !e.HasDataBlob<ShipInfoDB>())
            {
                var levels = new HashSet<Pulsar4X.Sensors.EmconLevel>();
                foreach (var child in fleet.Children)
                    if (child.HasDataBlob<ShipInfoDB>())
                        levels.Add(Pulsar4X.Sensors.Emcon.LevelOf(child));
                if (levels.Count == 0)
                    return null;
                return new EmconView((EmconSetting)levels.Min(), levels.Count > 1);
            }
            if (!e.HasDataBlob<ShipInfoDB>() && !e.HasDataBlob<ColonyInfoDB>())
                return null;
            var view = new EmconView((EmconSetting)Pulsar4X.Sensors.Emcon.LevelOf(e));
            if (e.TryGetDataBlob<Pulsar4X.Sensors.EmconDB>(out var db) && db.LastPaintedBy >= 0)
            {
                string by = e.Manager != null && e.Manager.GetSensorContacts(factionId).TryGetSensorContact(db.LastPaintedBy, out var painter) && painter != null
                    ? painter.Name : "an unknown emitter";
                view = view with { LastPaintedAt = db.LastPaintedAt, LastPaintedBy = by };
            }
            if (e.TryGetDataBlob<Pulsar4X.Sensors.SensorAbilityDB>(out var ability))
            {
                var rows = new List<ActiveSensorPointingRow>();
                for (int i = 0; i < ability.InstanceStates.Count && i < ability.InstanceAtributes.Count; i++)
                {
                    var atb = ability.InstanceAtributes[i];
                    if (!atb.IsActive)
                        continue;
                    var state = ability.InstanceStates[i];
                    string target = "";
                    if (state.LockTargetId >= 0 && e.Manager != null && e.Manager.TryGetEntityById(state.LockTargetId, out var locked))
                        target = locked.GetName(factionId);
                    rows.Add(new ActiveSensorPointingRow(state.ComponentInstance.UniqueID, state.ComponentInstance.Name, atb.TorchPower_W,
                        (SensorPointingSetting)state.Pointing, state.LockTargetId, target,
                        Pulsar4X.Sensors.SensorTools.TorchIsOn(e, state.ComponentInstance.UniqueID),
                        Pulsar4X.Sensors.ActiveSensorMath.SweepPointings(atb.BeamSolidAngle_sr),
                        Pulsar4X.Sensors.ActiveSensorMath.SweepDwell_s(atb.ScanTime, atb.BeamSolidAngle_sr)));
                }
                view = view with { ActiveSensors = rows };
            }
            return view;
        }

        private static GeoSurveyView? ToGeoSurveyView(Entity body, int factionId)
        {
            bool hasGeo = body.TryGetDataBlob<GeoSurveyableDB>(out var g);
            bool hasMantle = MiningHelper.HasMantle(body);
            bool hasSeabed = MiningHelper.HasOcean(body);
            if (!hasGeo && !hasMantle && !hasSeabed)
                return null;

            var game = body.Manager?.Game;
            var layers = new List<GeoSurveyLayerView>();
            if (hasMantle)
                layers.Add(GeoSurveyLevels.LayerView(g, factionId, DepositLayer.Mantle));
            if (hasSeabed)
                layers.Add(GeoSurveyLevels.LayerView(g, factionId, DepositLayer.Seabed));
            var layerList = layers.Count > 0 ? layers : null;

            // Start knowledge that never ran a survey still shows: the owner of Earth is crust L2, others on a
            // recon-exempt body at least L1.
            int projected = GeoSurveyLevels.ProjectedCrustLevel(body, g, factionId);
            int tier = GeoSurveyLevels.FactionSurveyTierCap(game, factionId);

            if (!hasGeo || g == null)
            {
                if (projected == 0)
                    return new GeoSurveyView(false, false, 0, 0, 0, 0, 1, layerList);
                bool done = projected >= GeoSurveyLevels.CrustLevel;
                return new GeoSurveyView(done, true, done ? 100 : 0, 0, 0, projected, tier, layerList);
            }

            GeoSurveyLevels.EnsureDerived(g, factionId);
            bool started = g.HasSurveyStarted(factionId);
            int level = GeoSurveyLevels.GetLevel(g, factionId);
            double percent = GeoSurveyLevels.StagePercent(g, factionId, tier);
            uint stageCost;
            long completed;
            // Capped before L2: PointsRequired stays the body's P and completed includes
            // finished lower levels plus banked leftover, so 75 left of P=100 reads 25/100.
            if (level < GeoSurveyLevels.CrustLevel && level >= tier)
            {
                stageCost = g.PointsRequired;
                completed = GeoSurveyLevels.PointsApplied(g, factionId);
            }
            else
            {
                stageCost = GeoSurveyLevels.CurrentStageCost(g, factionId, tier);
                uint remaining = GeoSurveyLevels.CurrentStageRemaining(g, factionId, tier);
                completed = started ? (long)stageCost - remaining : 0;
            }
            if (completed < 0)
                completed = 0;

            if (projected > level)
            {
                bool done = projected >= GeoSurveyLevels.CrustLevel;
                return WithSensorScan(new GeoSurveyView(g.IsSurveyComplete(factionId) || done, true, done ? 100 : percent,
                    done ? g.PointsRequired : stageCost, done ? g.PointsRequired : completed, projected, tier, layerList), g, factionId);
            }

            return WithSensorScan(new GeoSurveyView(g.IsSurveyComplete(factionId), started, percent, stageCost, completed, level, tier, layerList), g, factionId);
        }

        /// <summary>The faction's passive-sensor reading of the body (<see cref="Pulsar4X.Sensors.PlanetScan"/>) on its survey view.</summary>
        private static GeoSurveyView WithSensorScan(GeoSurveyView view, GeoSurveyableDB geo, int factionId)
        {
            if (geo.SensorScans == null || !geo.SensorScans.TryGetValue(factionId, out var record) || record == null)
                return view;
            return view with
            {
                SensorScanned = record.Scanned,
                SensorElements = record.BestElements,
                SensorQuality = record.BestQuality,
                SensorKnown = Pulsar4X.Sensors.PlanetScan.KnownText(record),
            };
        }

        /// <summary>A discovered jump point. Where it leads is left out unless the faction knows the system there.</summary>
        private static JumpPointView ToJumpPointView(JumpPointDB jump, Entity e, int factionId)
        {
            var view = new JumpPointView { IsStabilized = jump.IsStabilized };
            var game = e.Manager.Game;
            if (jump.DestinationId <= 0
                || !game.GlobalManager.TryGetGlobalEntityById(jump.DestinationId, out var destination) || destination.Manager is not StarSystem system
                || !game.Factions.TryGetValue(factionId, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
                || !info.KnownSystems.Contains(system.ManagerID))
                return view;
            bool farSideFound = destination.TryGetDataBlob<JumpPointDB>(out var farSide) && farSide.IsDiscovered.Contains(factionId);
            return view with
            {
                DestinationSystemId = system.ManagerID,
                DestinationJumpPointId = farSideFound ? destination.Id : null,
            };
        }

        private static GravSurveyView ToGravSurveyView(JPSurveyableDB j, int factionId)
        {
            bool started = j.HasSurveyStarted(factionId);
            double percent = 0;
            if (started && j.PointsRequired > 0)
                percent = (1.0 - (double)j.SurveyPointsRemaining[factionId] / j.PointsRequired) * 100;

            bool complete = j.IsSurveyComplete(factionId);
            return new GravSurveyView(complete, started, percent)
            {
                JumpPointToSystemId = complete && j.JumpPointTo != null && !string.IsNullOrEmpty(j.SystemToGuid)
                    ? j.SystemToGuid
                    : null,
            };
        }

        /// <summary>A doom body's chance of hitting its target now (<see cref="Pulsar4X.DoomAsteroid.DoomTracking.ChanceOf"/>).</summary>
        private static WreckView ToWreckView(Pulsar4X.Salvage.WreckDB wreck, Entity e)
            => new(wreck.FormerShipName, wreck.Design?.Name ?? "", wreck.FormerOwnerId, wreck.DiedAt, Pulsar4X.Salvage.Wrecks.MassKg(e),
                wreck.HullIntegrity, wreck.Parts.Count(p => p.Intact), wreck.Parts.Count(p => !p.Intact), Pulsar4X.Salvage.Wrecks.CargoMassKg(e),
                wreck.CrewAboard, wreck.Heat, wreck.Organic);

        /// <summary>The foreign parts in the entity's hold or warehouse, with why each cannot be studied; null when it holds none.</summary>
        private static ForeignPartsView? ToForeignPartsView(Entity e, int factionId)
        {
            if (!e.TryGetDataBlob<CargoStorageDB>(out var store) || !e.Manager.Game.Factions.TryGetValue(factionId, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return null;
            var rows = new List<ForeignPartRow>();
            foreach (var part in store.TypeStores.Values.SelectMany(t => t.Cargoables.Values).OfType<ComponentInstance>())
                if (part.Design != null && Pulsar4X.Salvage.ReverseEngineering.IsForeign(info, part.Design))
                    rows.Add(new ForeignPartRow(part.ID, part.Design.Name, Pulsar4X.Salvage.ReverseEngineering.StudyRefusal(e, part)));
            return rows.Count == 0 ? null : new ForeignPartsView(rows);
        }

        /// <summary>
        /// ADA-354: the ruins on this body, or on the body the faction's own ship orbits, that the faction has found; else null. A doom
        /// asteroid's guidance core is dug from alongside the rock, not from orbit: a ship within salvage range of one gets its site too.
        /// </summary>
        private static ArtefactSiteView? ToArtefactSiteView(Entity e, int factionId)
        {
            Entity? body = e.HasDataBlob<Pulsar4X.Salvage.ArtefactDB>() ? e
                : e.FactionOwnerID == factionId && e.HasDataBlob<ShipInfoDB>() ? e.GetSOIParentEntity() : null;
            if (body != e && e.FactionOwnerID == factionId && e.HasDataBlob<ShipInfoDB>()
                && (body == null || Pulsar4X.Salvage.Artefacts.FoundSite(body, factionId) == null))
            {
                double reach = Pulsar4X.Salvage.SalvageOps.SalvageRangeOf(e);
                body = e.Manager?.GetAllEntitiesWithDataBlob<Pulsar4X.DoomAsteroid.DoomsdayAsteroidDB>()
                    .Where(r => Pulsar4X.Salvage.Artefacts.FoundSite(r, factionId) != null && Pulsar4X.Salvage.SalvageOps.InRange(e, r, reach))
                    .OrderBy(r => r.Id)
                    .FirstOrDefault() ?? body;
            }
            if (body == null || Pulsar4X.Salvage.Artefacts.FoundSite(body, factionId) is not { } site)
                return null;
            return new ArtefactSiteView(body.Id, body.GetName(factionId), site.Name, site.Parts.Count, site.Parts.Sum(p => (double)p.MassPerUnit),
                body == e ? null : Pulsar4X.Salvage.Artefacts.RecoverRefusal(e, body));
        }

        private static DoomBodyView ToDoomBodyView(Pulsar4X.DoomAsteroid.DoomsdayAsteroidDB doom, Entity e)
        {
            var chance = Pulsar4X.DoomAsteroid.DoomTracking.ChanceOf(e, e.StarSysDateTime);
            var piece = e.TryGetDataBlob<Pulsar4X.DoomAsteroid.DoomFragmentDB>(out var p) ? p : null;
            return new DoomBodyView(doom.TargetName, doom.State.ToString(), chance.Chance, chance.Firmness, chance.SigmaM / 1000,
                doom.PredictedImpactDate, piece?.Material.ToString() ?? "", piece?.Generation ?? 0, piece?.RootId ?? e.Id,
                piece?.RootName ?? e.GetDefaultName(), 2 * doom.RadiusM, doom.MassKg);
        }

        private static DebrisCloudView ToDebrisCloudView(Pulsar4X.DoomAsteroid.DebrisCloudDB cloud)
            => new(cloud.TargetName, cloud.SplitDate, cloud.DispersalMs, cloud.TotalMassKg, cloud.PassageDate, cloud.EarthShare, cloud.RootId, cloud.RootName);

        private static MineralDepositsView? ToMineralDepositsView(MineralsDB minerals, Entity body, int factionId)
        {
            var game = body.Manager?.Game;
            if (game == null || !game.Factions.TryGetValue(factionId, out var faction)) return null;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)) return null;

            MineralDepositFactory.EnsureLayers(body);

            int factionMask = factionInfo.FactionMask;
            var mineralsById = factionInfo.Data.CargoGoods.GetMineralsList().ToDictionary(m => m.ID);
            // Spice stays locked cargo until Spice Harvesting is researched, but the faction's own Crust survey
            // found it: list it like any surveyed deposit. The None check below still hides it before that survey.
            if (factionInfo.Data.LockedCargoGoods.IsMineral(Spice.MineralId))
            {
                var spice = factionInfo.Data.LockedCargoGoods.GetMineral(Spice.MineralId);
                mineralsById[spice.ID] = spice;
            }

            var rows = new List<MineralDepositRow>();
            foreach (var layer in new[] { DepositLayer.Crust, DepositLayer.Mantle, DepositLayer.Seabed })
            {
                foreach (var (mineralId, deposit) in minerals.For(layer))
                {
                    if (!mineralsById.TryGetValue(mineralId, out var mineral)) continue;

                    var amount = deposit.Amount.Resolve(factionMask, ObscureWithError);
                    // Un-surveyed deposits must not leak their existence/accessibility to the faction.
                    // Mantle and seabed stay hidden until GrantLayerAccess (same None check).
                    if (amount.Access == AccessLevel.None) continue;

                    rows.Add(new MineralDepositRow(
                        mineralId,
                        mineral.Name,
                        amount.Access switch
                        {
                            AccessLevel.Full => DepositAccess.Full,
                            AccessLevel.Partial => DepositAccess.Partial,
                            _ => DepositAccess.None,
                        },
                        amount.Value,
                        deposit.Accessibility,
                        layer));
                }
            }

            return new MineralDepositsView(rows);
        }

        /// <summary>Obscures a value by a deterministic +/- 20% error margin (stable for the same input).</summary>
        private static long ObscureWithError(long value)
        {
            var hash = value.GetHashCode();
            var factor = (hash % 41 - 20) / 100.0;
            return (long)(value * (1 + factor));
        }

        private static CrewMarketView ToCrewMarketView(Entity e, int factionId)
        {
            var game = e.Manager!.Game;
            e.TryGetDataBlob<ColonyCrewPoolDB>(out var pool);
            var offers = new List<CrewOfferView>();
            if (e.TryGetDataBlob<ColonyInfoDB>(out var info) && info.PlanetEntity.IsValid)
            {
                foreach (var seller in info.PlanetEntity.ColoniesOnBody().Where(c => c.Id != e.Id && c.FactionOwnerID != factionId).OrderBy(c => c.Id))
                {
                    string reason = Pulsar4X.Colonies.CrewMarket.CannotTrade(e, seller) ?? "";
                    string factionName = game.Factions.TryGetValue(seller.FactionOwnerID, out var sf) && sf.TryGetDataBlob<NameDB>(out var sn)
                        ? sn.GetName(factionId) : seller.FactionOwnerID.ToString();
                    foreach (var (speciesId, available) in Pulsar4X.Colonies.CrewMarket.Offers(seller))
                    {
                        string species = e.Manager.TryGetGlobalEntityById(speciesId, out var sp) && sp.TryGetDataBlob<NameDB>(out var spn)
                            ? spn.GetName(factionId) : speciesId.ToString();
                        offers.Add(new CrewOfferView(seller.Id, seller.GetName(factionId), seller.FactionOwnerID, factionName,
                            speciesId, species, available, Pulsar4X.Colonies.CrewMarket.Fee(seller), reason));
                    }
                }
            }
            return new CrewMarketView
            {
                PoolTotal = pool?.Total ?? 0,
                Listed = pool?.Listed ?? false,
                Reserve = pool?.Reserve ?? 0,
                SpareToSell = pool != null && pool.Listed ? Math.Max(0, pool.Total - pool.Reserve) : 0,
                Fee = Pulsar4X.Colonies.CrewMarket.Fee(e),
                DefaultFee = Pulsar4X.Colonies.CrewMarket.DefaultFee(game),
                TuitionEquivalent = Pulsar4X.Colonies.CrewMarket.TuitionEquivalent(game),
                SellerShare = Pulsar4X.Colonies.CrewMarket.SellerShare,
                Offers = offers,
            };
        }

        private static ColonyNeedsView ToColonyNeedsView(ColonyNeedsDB db, Entity e)
        {
            int? day = ColonyNeeds.ShortageDay(e, e.StarSysDateTime);
            var game = e.Manager?.Game;
            FactionInfoDB? owner = null;
            if (game != null && game.Factions.TryGetValue(e.FactionOwnerID, out var ownerEntity))
                ownerEntity.TryGetDataBlob(out owner);
            bool spiceKnown = owner != null && owner.Data.CargoGoods.Contains(Spice.MineralId);
            double spicePerDay = spiceKnown ? ColonyNeeds.People(e) / 1000.0 * Spice.WantPer1000(game) / PopulationProcessor.TickDays : 0;
            long spiceStock = ColonyNeeds.Stock(e, Spice.MineralId);

            // Worms are shown only where the owner has found spice: the same survey that reveals the deposit.
            bool wormsHere = false;
            Entity? planet = e.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo) ? colonyInfo.PlanetEntity : null;
            if (owner != null && game != null && planet != null && planet.IsValid
                && planet.TryGetDataBlob<MineralsDB>(out var planetMinerals)
                && game.StartingGameData.Minerals.TryGetValue(Spice.MineralId, out var spiceMineral)
                && planetMinerals.Minerals.TryGetValue(spiceMineral.ID, out var spiceDeposit))
                wormsHere = MiningHelper.LayerIsKnown(spiceDeposit, owner.FactionMask);

            return new ColonyNeedsView
            {
                FoodPerDay = ColonyNeeds.FoodPerDay(e),
                WaterPerDay = ColonyNeeds.WaterPerDay(e),
                FoodStock = ColonyNeeds.NeedStock(e, ColonyNeeds.FoodId),
                WaterStock = ColonyNeeds.Stock(e, ColonyNeeds.WaterId),
                FoodDaysOfStock = ColonyNeeds.DaysOfStock(e, ColonyNeeds.FoodId),
                WaterDaysOfStock = ColonyNeeds.DaysOfStock(e, ColonyNeeds.WaterId),
                ShortageState = day switch
                {
                    null => "Supplied",
                    < ColonyNeeds.DeclineDay => "Short",
                    < ColonyNeeds.DeathDay => "Declining",
                    _ => "Dying",
                },
                ShortageDay = day,
                FoodShort = db.FoodShort,
                WaterShort = db.WaterShort,
                SuppliedDays = db.SuppliedDays,
                DeathsTotal = db.DeathsTotal,
                LeftTotal = db.LeftTotal,
                Satisfaction = db.Satisfaction,
                SatisfactionTarget = db.SatisfactionTarget,
                GrowthFactor = ColonyNeeds.GrowthStopped(e) ? 0 : ColonyNeeds.GrowthFactor(e),
                OutputFactor = ColonyNeeds.OutputFactor(e),
                WaterPerPersonToday = db.WaterPerPerson,
                WaterPerPersonMonth = db.WaterPerPersonMonth,
                FoodPerPersonPerDay = ColonyNeeds.FoodPerPersonPerDay,
                WaterPerPersonPerDay = ColonyNeeds.WaterPerPersonPerDay,
                ConsumerGoodsPer1000PerMonth = ColonyNeeds.WantPer1000(ColonyNeeds.ConsumerGoodsId),
                MedicalPer1000PerMonth = ColonyNeeds.WantPer1000(ColonyNeeds.MedicalId),
                LuxuryPer1000PerMonth = ColonyNeeds.WantPer1000(ColonyNeeds.LuxuryId),
                SpicePer1000PerMonth = Spice.WantPer1000(game),
                ConsumerGoodsPerDay = ColonyNeeds.GoodsPerDay(e, ColonyNeeds.ConsumerGoodsId),
                MedicalPerDay = ColonyNeeds.GoodsPerDay(e, ColonyNeeds.MedicalId),
                LuxuryPerDay = ColonyNeeds.GoodsPerDay(e, ColonyNeeds.LuxuryId),
                ConsumerGoodsStock = ColonyNeeds.NeedStock(e, ColonyNeeds.ConsumerGoodsId),
                MedicalStock = ColonyNeeds.NeedStock(e, ColonyNeeds.MedicalId),
                LuxuryStock = ColonyNeeds.NeedStock(e, ColonyNeeds.LuxuryId),
                ConsumerGoodsDaysOfStock = ColonyNeeds.GoodsDaysOfStock(e, ColonyNeeds.ConsumerGoodsId),
                MedicalDaysOfStock = ColonyNeeds.GoodsDaysOfStock(e, ColonyNeeds.MedicalId),
                LuxuryDaysOfStock = ColonyNeeds.GoodsDaysOfStock(e, ColonyNeeds.LuxuryId),
                ConsumerGoodsMet = db.ConsumerMet,
                MedicalMet = db.MedicalMet,
                LuxuryMet = db.LuxuryMet,
                ConsumerGoodsShort = db.ConsumerMet == false,
                MedicalShort = db.MedicalMet == false,
                LuxuryShort = db.LuxuryMet == false,
                MedicalFactor = ColonyNeeds.MedicalFactor(e),
                GoodsGrowthFactor = ColonyNeeds.GoodsGrowthFactor(e),
                LuxuryMigrationPull = ColonyNeeds.MigrationPull(e),
                SatisfactionParts = ColonyNeeds.Breakdown(e, db).Select(p => new SatisfactionPartView(p.Label, p.Delta)).ToList(),
                SpiceKnown = spiceKnown,
                SpicePerDay = spicePerDay,
                SpiceStock = spiceStock,
                SpiceDaysOfStock = spicePerDay > 0 ? spiceStock / spicePerDay : null,
                SpiceMet = db.SpiceMet,
                SpiceBonus = Spice.SatisfactionBonus(game),
                WormsHere = wormsHere,
                WormChancePerDay = Math.Clamp(game?.Settings?.SpiceWormChancePerDay ?? GameSettings.DefaultSpiceWormChancePerDay, 0, 1),
                WormOutputLoss = Math.Clamp(game?.Settings?.SpiceWormOutputLoss ?? GameSettings.DefaultSpiceWormOutputLoss, 0, 1),
                WormHarvestFactorToday = wormsHere && planet != null ? Spice.WormFactor(planet, e.StarSysDateTime) : 1,
            };
        }

        private static MigrationView ToMigrationView(ColonyMigrationDB db, Entity e, int factionId)
        {
            var routes = new List<PassengerRouteView>();
            foreach (var row in db.Waiting)
            {
                string destination = e.Manager.TryGetGlobalEntityById(row.DestinationId, out var dest) ? dest.GetName(factionId) : "?";
                string species = e.Manager.TryGetGlobalEntityById(row.SpeciesId, out var kind) && kind.TryGetDataBlob<NameDB>(out var name)
                    ? name.DefaultName : "Colonists";
                int ships = 0;
                foreach (var unit in e.Manager.GetAllEntitiesWithDataBlob<GoalsDB>())
                {
                    if (!unit.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
                    var goal = goalsDB.ActiveGoal;
                    if (goal is { Type: GoalType.Passengers } && goal.SourceEntityId == e.Id && goal.DestEntityId == row.DestinationId
                        && goal.Status is not (GoalStatus.Completed or GoalStatus.Failed))
                        ships++;
                }
                routes.Add(new PassengerRouteView(row.DestinationId, destination, species, row.Pushed, row.Voluntary, ships));
            }
            return new MigrationView(
                db.Waiting.Sum(row => row.Waiting),
                db.Accepting,
                db.OpenJobs,
                ColonyNeeds.MigrationPull(e),
                db.Status,
                routes);
        }

        private static WorkforceView ToWorkforceView(ColonyWorkforceDB db, Entity e)
        {
            var game = e.Manager!.Game;
            var rows = new List<WorkforceFacilityRow>();
            if (e.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            {
                foreach (var (design, _) in instances.DesignsAndComponentCount)
                {
                    if (design.CrewReq <= 0)
                        continue;
                    int enabled = instances.GetComponentsBySpecificDesign(design.UniqueID).Count(c => c.IsEnabled);
                    if (enabled == 0)
                        continue;
                    var tier = Workforce.TierOf(design);
                    rows.Add(new WorkforceFacilityRow
                    {
                        DesignId = design.UniqueID, Name = design.Name, Tier = tier.ToString(), TierRank = (int)tier,
                        Count = enabled, Required = (long)design.CrewReq * enabled, Staffed = Workforce.Share(e, tier),
                    });
                }
            }
            var tiers = Enum.GetValues(typeof(StaffTier)).Cast<StaffTier>().Select(t => new WorkforceTierRow
            {
                Tier = t.ToString(), TierRank = (int)t,
                Required = db.RequiredByTier.TryGetValue(t, out var r) ? r : 0, Staffed = Workforce.Share(e, t),
            }).ToList();
            var contracts = new List<WorkforceContractRow>();
            if (e.TryGetDataBlob<ColonyInfoDB>(out var info) && info.PlanetEntity.IsValid)
            {
                foreach (var other in info.PlanetEntity.ColoniesOnBody().Where(c => c.FactionOwnerID != e.FactionOwnerID)
                             .GroupBy(c => c.FactionOwnerID).Select(g => g.OrderBy(c => c.Id).First()).OrderBy(c => c.FactionOwnerID))
                {
                    string name = game.Factions.TryGetValue(other.FactionOwnerID, out var fe) ? (fe.TryGetDataBlob<NameDB>(out var feNameDB) ? feNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName : "";
                    contracts.Add(new WorkforceContractRow
                    {
                        FactionId = other.FactionOwnerID, FactionName = name, ColonyId = other.Id,
                        Contracted = db.Commuters.TryGetValue(other.FactionOwnerID, out var n) ? n : 0,
                        LabourPool = Workforce.LabourPool(info.PlanetEntity, other.FactionOwnerID),
                        CanContract = Workforce.FriendlyBothWays(game, e.FactionOwnerID, other.FactionOwnerID),
                    });
                }
            }
            decimal baseWage = Pulsar4X.Factions.FactionSpending.StaffWagePerDay(game, e.FactionOwnerID);
            decimal wage = Pulsar4X.Factions.FactionSpending.ColonyStaffWage(e, baseWage);
            int days = Pulsar4X.Factions.FactionSpending.DaysInMonth(game.TimePulse.GameGlobalDateTime);
            return new WorkforceView
            {
                Required = db.Required, Employed = db.Employed, Commuters = db.CommuterTotal, Civilians = Workforce.Civilians(e),
                Target = db.Target ?? db.Required, TargetSet = db.Target.HasValue,
                WageLevel = db.WageLevel, BaseStaffWagePerDay = baseWage,
                StaffWagePerDay = wage, StaffWagesPerMonth = (db.Employed + db.CommuterTotal) * wage * days,
                Tiers = tiers, Facilities = rows.OrderBy(r => r.TierRank).ThenBy(r => r.Name, StringComparer.Ordinal).ToList(),
                Contracts = contracts,
            };
        }

        private static ColonyPowerView ToColonyPowerView(Pulsar4X.Energy.ColonyPowerDB power, Entity e)
        {
            string FuelName(string? id)
            {
                if (string.IsNullOrEmpty(id)) return "";
                return e.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var fi) && fi.Data.CargoGoods.GetAny(id) is { } good
                    ? good.Name : id;
            }
            string TierName(Pulsar4X.Energy.PowerTier t) => t switch
            {
                Pulsar4X.Energy.PowerTier.LifeSupport => "Life support",
                _ => t.ToString(),
            };
            var consumers = power.Consumers
                .Select(c => new ColonyPowerConsumerRow(c.DesignId, c.Name, TierName(c.Tier), (int)c.Tier, c.Count, c.Draw_kW,
                    c.Nameplate_kW > 0 ? c.Nameplate_kW : c.Draw_kW))
                .ToList();
            var plants = power.Plants
                .Select(p => new ColonyPowerPlantRow(p.DesignId, p.Name, p.Kind.ToString(), p.Count, p.Output_kW, p.Nameplate_kW,
                    p.FuelId == null ? null : FuelName(p.FuelId), p.FuelAtFull_kgPerDay, p.Store_kJ, p.Note,
                    p.Kind == Pulsar4X.Energy.ColonyPowerPlantKind.Solar ? SolarStatus(power, e.StarSysDateTime) : null,
                    p.ActualOutput_kW))
                .ToList();
            var tiers = Enum.GetValues(typeof(Pulsar4X.Energy.PowerTier)).Cast<Pulsar4X.Energy.PowerTier>()
                .Select(t => new ColonyPowerTierRow(TierName(t), (int)t,
                    power.DemandByTier.TryGetValue(t, out var d) ? d : 0,
                    power.TierSatisfaction.TryGetValue(t, out var s) ? s : 1))
                .ToList();
            var fuelIds = power.Plants
                .Where(p => p.Kind == Pulsar4X.Energy.ColonyPowerPlantKind.Fuel && !string.IsNullOrEmpty(p.FuelId))
                .Select(p => p.FuelId!)
                .Distinct()
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();
            var fuel = fuelIds
                .Select(id =>
                {
                    double atFull = power.FuelAtFull_kgPerDay.TryGetValue(id, out var f) ? f : 0;
                    double burnt = power.FuelBurnt_kgLastDay.TryGetValue(id, out var b) ? b : 0;
                    double stock = Pulsar4X.Energy.ColonyPowerProcessor.FuelAvailable_kg(e, power, id);
                    double? runway = burnt > 0 ? stock / burnt : null;
                    return new ColonyPowerFuelRow(id, FuelName(id), atFull, burnt, stock, runway);
                })
                .ToList();
            return new ColonyPowerView(power.EnergyTypeID, power.Demand_kW, power.Generation_kW, power.Delivered_kW,
                power.GridEfficiency, power.StoreMax_kJ, power.LifeSupport_kW, power.LifeSupportColonists,
                consumers, plants, tiers, fuel, power.Dispatched_kW)
            {
                History = (power.History ?? new List<Pulsar4X.Energy.ColonyPowerSample>())
                    .Select(h => new ColonyPowerSampleView(h.Date, h.Demand_kW, h.Generation_kW, h.Delivered_kW, h.Stored_kJ,
                        h.Charge_kW, h.Discharge_kW, h.Made_kW, h.Used_kW))
                    .ToList(),
                Battery_kW = power.StoreMax_kJ > 0 ? power.Battery_kW : 0,
                StoredFraction = power.StoreMax_kJ > 0 ? Math.Clamp(power.Stored_kJ / power.StoreMax_kJ, 0, 1) : 0,
                MaxCharge_kW = power.StoreMax_kJ > 0 ? Math.Max(0, power.MaxCharge_kW) : 0,
                BatteryCharge_kW = power.StoreMax_kJ > 0 ? Math.Max(0, power.BatteryCharge_kW) : 0,
                BatteryDischarge_kW = power.StoreMax_kJ > 0 ? Math.Max(0, power.BatteryDischarge_kW) : 0,
                MaxDischarge_kW = power.StoreMax_kJ > 0 ? Math.Max(0, power.MaxDischarge_kW) : 0,
                TimeToFullOrEmpty_s = ColonyBatteryTime(power),
                HasDispatched = power.LastDispatch != default,
                LastDispatch = power.LastDispatch != default ? power.LastDispatch : null,
                PriorityOrder = Pulsar4X.Energy.ColonyPowerProcessor.PriorityOrder(power)
                    .Select(p => (PowerPriorityEntry)(int)p)
                    .ToList(),
                LifeSupportPerPerson_kW = LifeSupportRate(power).perPerson,
                LifeSupportSealed = LifeSupportRate(power).isSealed,
                LifeSupportRateLabel = LifeSupportRate(power).label,
            };
        }

        /// <summary>A solar farm's day or night at the colony (<see cref="Pulsar4X.Energy.ColonySunlight"/>), for its row:
        /// "Day, sets in 5.2 h", "Night (occluded), dawn in 9.4 d", or with no sunrise or sunset ahead "Day (sun never sets)" /
        /// "Night (occluded, no sunrise)".</summary>
        private static string SolarStatus(Pulsar4X.Energy.ColonyPowerDB power, DateTime now)
        {
            if (power.NextSunChange is not { } change)
                return power.SunUp ? "Day (sun never sets)" : "Night (occluded, no sunrise)";
            double hours = Math.Max(0, (change - now).TotalHours);
            string when = hours < 48 ? $"{hours:0.#} h" : $"{hours / 24:0.#} d";
            return power.SunUp ? $"Day, sets in {when}" : $"Night (occluded), dawn in {when}";
        }

        /// <summary>Per-person life support and its label from the last life-support figure: above the base rate means a sealed world.</summary>
        private static (double perPerson, bool isSealed, string label) LifeSupportRate(Pulsar4X.Energy.ColonyPowerDB power)
        {
            if (power.LifeSupportColonists <= 0)
                return (0, false, "");
            double perPerson = power.LifeSupport_kW / power.LifeSupportColonists;
            bool isSealed = perPerson > Pulsar4X.Energy.ColonyPowerProcessor.LifeSupportBase_kWPerColonist + 1e-9;
            return (perPerson, isSealed, $"{(isSealed ? "Sealed" : "Garden")} world: {perPerson:0.###} kW per person");
        }

        /// <summary>Seconds to full or empty at the last daily pass's battery rate; null when idle or with no storage.</summary>
        private static double? ColonyBatteryTime(Pulsar4X.Energy.ColonyPowerDB power)
        {
            if (!(power.StoreMax_kJ > 0))
                return null;
            double stored = Math.Clamp(power.Stored_kJ, 0, power.StoreMax_kJ);
            if (power.Battery_kW > 1e-9 && power.StoreMax_kJ - stored > 1e-9)
                return (power.StoreMax_kJ - stored) / power.Battery_kW;
            if (power.Battery_kW < -1e-9 && stored > 1e-9)
                return stored / -power.Battery_kW;
            return null;
        }

        private static IReadOnlyList<string> GroundSurveyStationLayers(Entity colony)
        {
            var layers = new List<string>();
            if (colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)
                && instances.TryGetComponentsByAttribute<Pulsar4X.GeoSurveys.GroundSurveyAtb>(out var stations))
            {
                foreach (var instance in stations)
                {
                    if (instance.Design.AttributesByType.TryGetValue(typeof(Pulsar4X.GeoSurveys.GroundSurveyAtb), out var atb)
                        && atb is Pulsar4X.GeoSurveys.GroundSurveyAtb station)
                    {
                        string layer = Pulsar4X.GeoSurveys.GeoSurveyLevels.NormalizeLayer(station.Layer);
                        if (!layers.Contains(layer))
                            layers.Add(layer);
                    }
                }
            }
            return layers;
        }

        private static bool HasInstalledInfrastructure(Entity colony)
        {
            return colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)
                && instances.TryGetComponentsByAttribute<InfrastructureCapacityAtb>(out var components)
                && components.Count > 0;
        }

        private static StarView ToStarView(StarInfoDB s, Entity e)
            => new(s.SpectralType.ToDescription(), s.SpectralSubDivision, s.Class, s.LuminosityClass.ToString(),
                   s.Temperature, s.Luminosity, s.Age, s.MinHabitableRadius_AU, s.MaxHabitableRadius_AU,
                   s.LuminosityClass.ToDescription())
            {
                SpectralTypeIndex = (int)s.SpectralType,
                TypeDescription = StarTypes.Describe(s),
                HasHabitableZone = s.HasHabitableZone,
                IsBlackHole = s.SpectralType == SpectralType.BH,
                HasAccretionDisk = s.HasAccretionDisk,
                IsPulsar = s.IsPulsar,
                SpinPeriodS = s.SpinPeriod_s,
                BeamHalfAngleDeg = s.BeamHalfAngle_deg,
                HighEnergyLuminosity = s.HighEnergyLuminosity,
                PeakWavelengthNm = SensorTools.StarPeakWavelengthNm(s.Temperature),
                TexturePath = s.SurfaceTexture,
                SurfaceSeed = e.TryGetDataBlob<NameDB>(out var name) ? Pulsar4X.Api.Surfaces.BodySurfaceSeeds.ByName(name.DefaultName) : e.Id,
            };

        // The seated captain of a ship: the captain's seed, and the role "captain" whatever their track. (0, "") when the chair is empty.
        // A captain id that points at an entity that is gone is an empty chair: (0, "", "").
        // A Thrumbrood creature has no commander: it is its own captain, (ship id, "stage-N" or "queen", "thrumbrood").
        // The stage is clamped to 1..12 as the client's PortraitIdentity.ThrumbroodRole does.
        private static (int seed, string role, string species) ShipCaptainPortrait(Entity ship, int commanderId)
        {
            if (ship.TryGetDataBlob<Pulsar4X.Thrumbrood.ThrumbroodDB>(out var creature))
                return (ship.Id, creature.IsQueen ? "queen" : "stage-" + Math.Clamp(creature.Stage, 1, 12), "thrumbrood");
            if (commanderId < 0 || ship.Manager == null || !ship.Manager.TryGetGlobalEntityById(commanderId, out var captain))
                return (0, "", "");
            return (Pulsar4X.People.Portraits.SeedOf(captain), PortraitRoles.Captain,
                Pulsar4X.People.Portraits.PackFor(captain, ship.FactionOwnerID));
        }

        /// <summary>A missile's view: its guidance target and the size of its body cylinder, for the map's true-scale outline.</summary>
        private static ProjectileView ToProjectileView(Entity e)
        {
            if (!e.TryGetDataBlob<Pulsar4X.Weapons.MissileGuidanceDB>(out var mg))
                return new ProjectileView();
            var view = new ProjectileView { TargetId = mg.TargetId, BodyLengthM = mg.BodyLength_m, BodyRadiusM = mg.BodyRadius_m };
            if (MissilePlanOf(e, mg) is not { OutlineM.Length: >= 6 } plan)
                return view;
            return view with { BodyOutlineM = plan.OutlineM, SectionSeamsM = plan.SeamsM, ExternalParts = plan.Parts };
        }

        // One plan per missile design, shared by every missile of it, so projections compare equal and nothing is rebuilt per tick.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Pulsar4X.Weapons.OrdnanceDesign, Pulsar4X.Weapons.MissilePlan> MissilePlanCache = new();

        /// <summary>The plan view of the design a missile was built from (see <see cref="Pulsar4X.Weapons.MissilePlans"/>), or null when the design is unknown.</summary>
        private static Pulsar4X.Weapons.MissilePlan? MissilePlanOf(Entity e, Pulsar4X.Weapons.MissileGuidanceDB mg)
        {
            if (string.IsNullOrEmpty(mg.DesignId) || e.Manager?.Game is not { } game
                || !game.Factions.TryGetValue(e.FactionOwnerID, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
                || !info.MissileDesigns.TryGetValue(mg.DesignId, out var design))
                return null;
            return MissilePlanCache.GetValue(design, d => Pulsar4X.Weapons.MissilePlans.Of(d, game.StartingGameData));
        }

        // One flat outline array per design layout, so every ship of a design shares it and the views compare equal tick to tick.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Pulsar4X.Ships.Layout.Polygon2, double[]> HullOutlineCache = new();

        /// <summary>The design's saved plan-view hull outline as flat x,y metres (ship frame), or null when it has no layout. Never builds a layout.</summary>
        private sealed class ProjectedHullOutline
        {
            public Pulsar4X.Ships.ShipDesign? Design;
            public int DesignVersion;
            public bool Armoured;
            public double[]? Outline;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Pulsar4X.Ships.Layout.ShipLayout, ProjectedHullOutline> BridgeOutlineCache = new();

        private static double[]? HullOutlineOf(ShipInfoDB shipInfo)
        {
            var design = shipInfo.Design;
            var layout = design?.Layout;
            var outline = layout?.ArmorOutlineM;
            if (design == null || layout == null || outline == null)
                return null;
            var data = shipInfo.OwningEntity?.Manager?.Game?.StartingGameData;
            if (data != null && !design.IsUnarmoured && !design.Station && design.Hull == null
                && design.Components.Any(c => c.design.TemplateID == "ship-command"))
            {
                var cached = BridgeOutlineCache.GetOrCreateValue(layout);
                lock (cached)
                {
                    if (ReferenceEquals(cached.Design, design) && cached.DesignVersion == design.DesignVersion && cached.Armoured && cached.Outline != null)
                        return cached.Outline;
                    var scene = Pulsar4X.Damage.ShipSceneBuilder.BuildForDesign(design, data);
                    if (scene?.Hull is { Stations.Count: >= 2, Faces: null } hull
                        && scene.Geometry3D?.Modules.Any(m => m.ZoneId == "observation-deck" && m.Solid != null) == true)
                    {
                        // Item 47 R5: the map's outline is the plan of the shared hull that wraps the bridge.
                        var result = new List<double>();
                        var starboard = new List<(double X, double Y)>();
                        for (int i = 0; i < hull.Stations.Count; i++)
                        {
                            double x = hull.Stations[i].XM;
                            var ring = Pulsar4X.Damage.HullSection.Ring(hull, x);
                            result.Add(x);
                            result.Add(ring.Max(p => p.Y));
                            starboard.Add((x, ring.Min(p => p.Y)));
                        }
                        for (int i = starboard.Count - 1; i >= 0; i--)
                        {
                            result.Add(starboard[i].X);
                            result.Add(starboard[i].Y);
                        }
                        cached.Design = design;
                        cached.DesignVersion = design.DesignVersion;
                        cached.Armoured = true;
                        return cached.Outline = result.ToArray();
                    }
                }
            }
            return HullOutlineCache.GetValue(outline, o =>
            {
                var v = o.Vertices;
                var flat = new double[v.Count * 2];
                for (int i = 0; i < v.Count; i++)
                {
                    flat[2 * i] = v[i].X;
                    flat[2 * i + 1] = v[i].Y;
                }
                return flat;
            });
        }

        /// <summary>Adds the design's hull outline and its length and width to a ship view.</summary>
        /// <summary>What the ship's owner chose of its livery; null for a contact whose owner the viewer has not identified.</summary>
        private static ShipLiverySpec? LiveryOf(ShipInfoDB ship, Entity e, int factionId)
        {
            if (e.FactionOwnerID != factionId && ContactOf(e, factionId) is { } contact && contact.SensorInfo.IdLevel < Pulsar4X.Sensors.ContactIdLevel.Identified)
                return null;
            FactionInfoDB? owner = null;
            if (e.Manager != null && e.Manager.Game.Factions.TryGetValue(e.FactionOwnerID, out var faction))
                faction.TryGetDataBlob(out owner);
            return ShipLiverySpec.Resolve(ship.Design?.Livery, owner?.ShipLivery);
        }

        private static ShipView WithHull(ShipView view, ShipInfoDB shipInfo)
        {
            var flat = HullOutlineOf(shipInfo);
            if (flat == null || flat.Length < 6)
                return view;
            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            for (int i = 0; i + 1 < flat.Length; i += 2)
            {
                minX = Math.Min(minX, flat[i]); maxX = Math.Max(maxX, flat[i]);
                minY = Math.Min(minY, flat[i + 1]); maxY = Math.Max(maxY, flat[i + 1]);
            }
            return view with
            {
                HullOutlineM = flat, HullLengthM = maxX - minX, HullWidthM = maxY - minY,
                ExternalParts = StandingExternalPartsOf(shipInfo),
                ArmorBreaches = ArmorBreachesOf(shipInfo, ArmorPlateHealthOf(shipInfo)),
            };
        }

        // One external-parts array per design layout, shared by every ship of the design like the hull outline.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Pulsar4X.Ships.Layout.ShipLayout, ExternalPartShape[]> ExternalPartsCache = new();

        /// <summary>The parts of the design's components that show outside its hull (see <see cref="ShipExternalParts"/>), or null with no layout.</summary>
        private static ExternalPartShape[]? ExternalPartsOf(ShipInfoDB shipInfo)
        {
            var design = shipInfo.Design;
            var layout = design?.Layout;
            if (layout == null)
                return null;
            return ExternalPartsCache.GetValue(layout, _ => ShipExternalParts.Of(design!, shipInfo.OwningEntity?.Manager?.Game?.StartingGameData));
        }

        /// <summary>
        /// The ship's damaged armour plate health by plate slot id ("armor.&lt;edge&gt;[.&lt;piece&gt;]", see <see cref="ShipArmorBreaches"/>),
        /// or null when every plate is whole.
        /// </summary>
        private static IReadOnlyDictionary<string, float>? ArmorPlateHealthOf(ShipInfoDB shipInfo)
        {
            var entity = shipInfo.OwningEntity;
            return entity != null && entity.IsValid
                && entity.TryGetDataBlob<Pulsar4X.Damage.ShipArmorDamageDB>(out var db) && !db.IsEmpty
                ? db.PlateHealth
                : null;
        }

        // What the last projection of a ship carried, so unchanged damage gives the same arrays again and the views compare equal.
        private sealed class ShipDamageViewState
        {
            public ArmorBreachSegment[]? Breaches;
            public ExternalPartShape[]? PartsSource;
            public string DestroyedKey = "";
            public ExternalPartShape[]? Parts;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShipInfoDB, ShipDamageViewState> DamageViewStates = new();

        /// <summary>The ship's damaged armour plates as hull outline segments (see <see cref="ShipArmorBreaches"/>); null with none.</summary>
        private static ArmorBreachSegment[]? ArmorBreachesOf(ShipInfoDB shipInfo, IReadOnlyDictionary<string, float>? armorPlateHealth)
        {
            ArmorBreachSegment[]? found = null;
            if (armorPlateHealth != null && shipInfo.Design is { Layout: { } layout } design)
            {
                // The doors of the parts still aboard: the scene the plates were hit in had no others.
                var gone = ShipExternalParts.DestroyedSlots(layout,
                    shipInfo.OwningEntity != null && shipInfo.OwningEntity.TryGetDataBlob<ComponentInstancesDB>(out var instances) ? instances.BySlot : null);
                var inputs = ShipDesignLayout.SlotInputs(design, shipInfo.OwningEntity?.Manager?.Game?.StartingGameData)
                    .Where(s => gone == null || !gone.Contains(s.SlotId)).ToList();
                found = ShipArmorBreaches.Of(layout.ArmorOutlineM,
                    BayDoorSpans.Of(layout, inputs, ShipDesignLayout.StyleFor(design).ArmorClearanceM), armorPlateHealth);
            }
            var state = DamageViewStates.GetOrCreateValue(shipInfo);
            if (found == null)
            {
                state.Breaches = null;
                return null;
            }
            if (state.Breaches != null && state.Breaches.AsSpan().SequenceEqual(found))
                return state.Breaches;
            return state.Breaches = found;
        }

        /// <summary>
        /// The design's external parts without those of destroyed components. An intact ship gets the design's shared array itself;
        /// a damaged one a filtered copy, kept between projections while the same parts are gone.
        /// </summary>
        private static ExternalPartShape[]? StandingExternalPartsOf(ShipInfoDB shipInfo)
        {
            var all = ExternalPartsOf(shipInfo);
            var layout = shipInfo.Design?.Layout;
            if (all == null || all.Length == 0 || layout == null)
                return all;
            IReadOnlyDictionary<string, Pulsar4X.Components.ComponentInstance>? bySlot =
                shipInfo.OwningEntity != null && shipInfo.OwningEntity.TryGetDataBlob<ComponentInstancesDB>(out var instances) ? instances.BySlot : null;
            var gone = ShipExternalParts.DestroyedSlots(layout, bySlot);
            var standing = ShipExternalParts.Without(all, gone);
            var state = DamageViewStates.GetOrCreateValue(shipInfo);
            if (ReferenceEquals(standing, all))
            {
                state.Parts = null;
                return all;
            }
            string key = string.Join("|", gone!.OrderBy(s => s, StringComparer.Ordinal));
            if (state.Parts != null && ReferenceEquals(state.PartsSource, all) && state.DestroyedKey == key)
                return state.Parts;
            state.PartsSource = all;
            state.DestroyedKey = key;
            return state.Parts = standing;
        }

        private static ShipView ToShipView(ShipInfoDB shipInfo, Entity ship, int factionId)
        {
            // The captain is looked up across the whole game: people are not moved between systems with their ship, so a
            // captain can sit in another system's (or the global) manager. This matches the portrait lookup below.
            string? commander = null;
            int? commanderId = null;
            if (shipInfo.CommanderID >= 0)
            {
                commanderId = shipInfo.CommanderID;
                if (ship.Manager != null
                    && ship.Manager.TryGetGlobalEntityById(shipInfo.CommanderID, out var commanderEntity)
                    && commanderEntity.IsValid)
                {
                    commander = commanderEntity.GetName(factionId);
                }
            }
            var captainPortrait = ShipCaptainPortrait(ship, shipInfo.CommanderID);

            double totalHealth = 0;
            int totalCount = 0, operationalCount = 0;
            if (ship.TryGetDataBlob<ComponentInstancesDB>(out var components))
            {
                foreach (var instances in components.ComponentsByDesign.Values)
                {
                    foreach (var instance in instances)
                    {
                        totalHealth += instance.HealthPercent;
                        totalCount++;
                        if (instance.IsWorking && instance.IsEnabled)
                            operationalCount++;
                    }
                }
            }

            double armorThickness = 0;
            if (ship.TryGetDataBlob<Pulsar4X.Damage.EntityDamageProfileDB>(out var damage)
                && damage.Armor.thickness > 0)
            {
                armorThickness = damage.Armor.thickness;
            }

            // The crew numbers come from the parts mounted now (what the engine's under-crewed test uses), plus the
            // captain; the ship's design can differ after a refit and leaves the captain out.
            var parts = ShipCrew.Tracked(ship) && ShipCrew.Mounted(ship) is { Count: > 0 } mounted
                ? mounted
                : shipInfo.Design?.Components ?? new List<(ComponentDesign design, int count)>();
            var crewRows = parts
                .Where(c => c.design != null && c.design.CrewReq != 0 && c.count > 0)
                .GroupBy(c => c.design.UniqueID)
                .Select(g => new ShipCrewRow(g.Key, g.First().design.Name, g.Sum(c => c.count), g.First().design.CrewReq))
                .OrderByDescending(r => r.Crew).ThenBy(r => r.Name)
                .ToList();
            var splitNow = ShipCrew.Tracked(ship) ? ShipCrew.SplitOf(ship) : default;
            if (crewRows.Count > 0 && ShipCrew.Tracked(ship) && splitNow.Automated)
                crewRows.Clear(); // an automated ship runs with no crew
            var berthRows = parts
                .Where(c => c.design != null && c.count > 0)
                .GroupBy(c => c.design.UniqueID)
                .Select(g => new ShipBerthRow(g.Key, g.First().design.Name, g.Sum(c => c.count), ShipCrew.Berths(new[] { (g.First().design, 1) })))
                .Where(r => r.BerthsPerCopy > 0)
                .OrderByDescending(r => r.Berths).ThenBy(r => r.Name)
                .ToList();

            return new ShipView(
                shipInfo.Design?.Name ?? "",
                ShipCrew.Tracked(ship) ? ShipCrew.SplitOf(ship).Required : shipInfo.Design?.CrewReq ?? 0,
                commander,
                totalCount > 0 ? totalHealth / totalCount : 1,
                operationalCount,
                totalCount,
                armorThickness)
            {
                ArmorTopBottomMm = shipInfo.Design?.ArmorTopBottomMm ?? armorThickness,
                DesignId = shipInfo.Design?.UniqueID ?? "",
                IsStation = Stations.IsStation(ship),
                CrewByComponent = crewRows,
                CommanderId = commanderId,
                CommanderPortraitSeed = captainPortrait.seed,
                CommanderPortraitRole = captainPortrait.role,
                CommanderPortraitSpecies = captainPortrait.species,
                CrewBerths = splitNow.Automated && ShipCrew.Tracked(ship) ? 0 : ShipCrew.Berths(parts),
                BerthsByComponent = berthRows,
                OfficerSlots = ShipCrew.OfficerSlots(parts),
                OfficerSlotsByComponent = parts
                    .Where(c => c.design != null && c.count > 0)
                    .GroupBy(c => c.design.UniqueID)
                    .Select(g => new ShipBerthRow(g.Key, g.First().design.Name, g.Sum(c => c.count), ShipCrew.SlotsPer(g.First().design)))
                    .Where(r => r.BerthsPerCopy > 0)
                    .OrderByDescending(r => r.Berths).ThenBy(r => r.Name)
                    .ToList(),
                OfficersAboard = ShipCrew.OfficersAboard(ship),
                OfficersRequired = ShipCrew.Tracked(ship) ? splitNow.OfficersRequired : 0,
                PeopleAboard = ShipCrew.Aboard(ship),
                Automated = ShipCrew.Tracked(ship) && splitNow.Automated,
                NoCaptain = ShipCrew.NoCaptain(ship),
                CrewTracked = ShipCrew.Tracked(ship),
                CrewAboard = ShipCrew.CrewAboard(ship),
                CrewFactor = ShipCrew.WorkFactor(ship),
                EngineCrewFactor = ShipCrew.EngineFactor(ship),
                UnderCrewed = ShipCrew.IsUnderCrewed(ship),
                CrewNote = ShipCrew.Note(ship),
            };
        }

        private static ThrustView? ToThrustView(Pulsar4X.Movement.NewtonThrustAbilityDB thrust, Entity ship, int factionId)
        {
            // ΔV at full tanks: the dry mass pushed by however much fuel the tanks could hold.
            // FuelCapacityKg is that same tank figure, exposed so the Δv widget can show fuel %.
            double maxDeltaV = 0;
            double fuelCapacityKg = 0;
            string fuelName = "";
            if (ship.Manager?.Game is { } game
                && game.Factions.TryGetValue(factionId, out var faction)
                && faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
                && thrust.FuelType != null && factionInfo.Data.CargoGoods.Contains(thrust.FuelType)
                && factionInfo.Data.CargoGoods.GetAny(thrust.FuelType) is { } fuel)
            {
                fuelName = fuel.Name;
                if (fuel.VolumePerUnit > 0
                    && ship.TryGetDataBlob<CargoStorageDB>(out var storage)
                    && storage.TypeStores.TryGetValue(fuel.CargoTypeID, out var fuelStore))
                {
                    fuelCapacityKg = Math.Max(0, fuelStore.MaxVolume / fuel.VolumePerUnit * fuel.MassPerUnit);
                    if (thrust.ExhaustVelocity > 0
                        && ship.TryGetDataBlob<MassVolumeDB>(out var massVolume))
                    {
                        double dryMass = massVolume.MassTotal - thrust.TotalFuel_kg;
                        if (dryMass > 0 && fuelCapacityKg > 0)
                            maxDeltaV = thrust.ExhaustVelocity * Math.Log((dryMass + fuelCapacityKg) / dryMass);
                    }
                }
            }

            return new ThrustView(thrust.ThrustInNewtons, thrust.FuelBurnRate, thrust.ExhaustVelocity,
                thrust.DeltaV, maxDeltaV)
            {
                TotalFuelKg = thrust.TotalFuel_kg,
                FuelCapacityKg = fuelCapacityKg,
                FuelName = fuelName,
                Sound = ship.TryGetDataBlob<ShipInfoDB>(out var shipInfo) && shipInfo.Design != null
                    ? Pulsar4X.Movement.ThrusterSound.Of(shipInfo.Design.Components, ship.Manager?.Game?.StartingGameData)
                    : ThrusterSoundProfile.Default,
            };
        }

        // A seated person's portrait seed, role and species pack for a view. (0, "", "") when the post is empty (id below 0) or its id
        // points at an entity that no longer exists: a dangling post has nobody to draw. The role is the post's (the caller passes it),
        // because the post is what the person is doing here. The pack comes from the person's species, else the owning faction's
        // primary species (the colony's owner when the person has none), else "human".
        private static (int seed, string role, string species) Portrait(EntityManager? manager, int personId, string role, int fallbackFactionId = -1)
        {
            if (personId < 0 || manager == null || !manager.TryGetGlobalEntityById(personId, out var person))
                return (0, "", "");
            return (Pulsar4X.People.Portraits.SeedOf(person), role, Pulsar4X.People.Portraits.PackFor(person, fallbackFactionId));
        }

        // A colony's warehouse stock rules, with stock and queued output, ordered by item name.
        private static IReadOnlyList<StockRuleView> StockRuleViews(Entity colony, CargoStorageDB storage)
        {
            if (!colony.TryGetDataBlob<Pulsar4X.Logistics.ColonyStockRulesDB>(out var db) || db.Rules.Count == 0)
                return Array.Empty<StockRuleView>();
            var info = colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var owner) ? owner : null;
            var needGoods = ColonyNeeds.NeedGoods(colony);
            var rows = new List<StockRuleView>();
            bool playerRules = Pulsar4X.Logistics.StockRules.UsesPlayerStockRules(colony);
            var passive = playerRules ? Pulsar4X.Logistics.PassiveStock.Producers(colony) : null;
            var recommended = playerRules && db.Rules.Values.Any(r => !r.AdminSet) ? Pulsar4X.Logistics.WarehouseAdmin.Cached(colony) : null;
            foreach (var rule in db.Rules.Values)
            {
                var item = Pulsar4X.Logistics.StockRules.Item(colony, rule.CargoId);
                long queued = info != null && info.IndustryDesigns.TryGetValue(rule.CargoId, out var design) && design != null
                    ? IndustryTools.QueuedOutput(colony, design) : 0;
                rows.Add(new StockRuleView(rule.CargoId, item?.Name ?? rule.CargoId, rule.Min, rule.Max)
                {
                    Stock = item != null ? storage.GetUnitsStoredByDesign(item, false) : 0,
                    Queued = queued,
                    // A leftover IndustryMax (a storage cap the Make now sets, on a player colony) is not shown: it does nothing.
                    IndustryMax = Pulsar4X.Logistics.StockRules.IndustryMax(colony, rule.CargoId),
                    MarketMin = rule.MarketMin,
                    // The warehouse view's "shows the Recycle slider": regolith (sifted above it) as well as parts; on a player
                    // colony not water, waste water, the gases, biosolids, scrap or residue (StockRules.LeftoverIndustryMax).
                    IsRecyclable = Pulsar4X.Logistics.StockRules.ShowsIndustryMax(colony, rule.CargoId),
                    IsColonyNeed = needGoods.Contains(rule.CargoId),
                    VolumePerUnit = item?.VolumePerUnit ?? 0,
                    MassPerUnitKg = item?.MassPerUnit ?? 0,
                    StoreTypeId = item?.CargoTypeID ?? "",
                    ListingState = ListingStateOf(colony, rule),
                    MaxAllowedMin = Pulsar4X.Logistics.StockRules.MaxAllowedMin(colony, rule.CargoId),
                    AdminSet = rule.AdminSet,
                    CanResetToAdmin = playerRules && !rule.AdminSet,
                    Recommended = !rule.AdminSet && recommended != null && recommended.TryGetValue(rule.CargoId, out var rec)
                        ? new StockRecommendationView(rec.MarketMin, rec.IndustryMin, rec.IndustryMax, rec.MarketMax) : null,
                    PassiveProducer = passive != null && passive.TryGetValue(rule.CargoId, out var producer) ? producer.Name : "",
                    PassivePaused = passive != null && passive.ContainsKey(rule.CargoId) && Pulsar4X.Logistics.PassiveStock.Paused(colony, rule.CargoId),
                    SlotScore = colony.TryGetDataBlob<Pulsar4X.Logistics.ColonyMarketPolicyDB>(out var slotPolicy)
                        && slotPolicy.Rows.TryGetValue(rule.CargoId, out var slotRow) ? slotRow.SlotScore : null,
                });
            }
            return rows.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
        }

        private static StockListingState ListingStateOf(Entity colony, Pulsar4X.Logistics.StockRule rule)
        {
            if (rule.Max == null && rule.MarketMin == null)
                return StockListingState.Idle;
            if (!MarketSeat.ManagesMarket(colony))
                return StockListingState.NoHead;
            if (Pulsar4X.Logistics.MarketBook.TryGet(colony, rule.CargoId, out _))
                return StockListingState.Listed;
            return colony.TryGetDataBlob<Pulsar4X.Logistics.ColonyMarketPolicyDB>(out var policy)
                && policy.Rows.TryGetValue(rule.CargoId, out var row) && row.NoSlot
                ? StockListingState.NoSlot : StockListingState.Idle;
        }

        // The colony's seated market head, for the owning faction only. (-1, null) when empty.
        private static (int id, string? name) MarketHead(Entity colony, int factionId)
        {
            if (colony.FactionOwnerID != factionId)
                return (-1, null);
            int id = MarketSeat.HeadId(colony);
            if (id < 0)
                return (-1, null);
            string name = "Unknown";
            if (colony.Manager != null && colony.Manager.TryGetGlobalEntityById(id, out var person))
            {
                string resolved = person.GetName(factionId);
                if (!string.IsNullOrEmpty(resolved))
                    name = resolved;
            }
            return (id, name);
        }

        // The colony's seated industry head, for the owning faction only. (-1, null) when empty.
        private static (int id, string? name) IndustryHead(Entity colony, int factionId)
        {
            if (colony.FactionOwnerID != factionId)
                return (-1, null);
            int id = IndustrySeat.HeadId(colony);
            if (id < 0)
                return (-1, null);
            string name = "Unknown";
            if (colony.Manager != null && colony.Manager.TryGetGlobalEntityById(id, out var person))
            {
                string resolved = person.GetName(factionId);
                if (!string.IsNullOrEmpty(resolved))
                    name = resolved;
            }
            return (id, name);
        }

        private static OfficerSeatsView ToOfficerSeatsView(OfficerSeatsDB db, Entity holder, int factionId)
        {
            if (!holder.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            // Rooms of one design are numbered, so the main bridge and its backup can be told apart.
            var rooms = db.Seats.Select(s => s.RoomId).Distinct()
                .Select(id => (Id: id, Part: instances.AllComponents.GetValueOrDefault(id)))
                .Where(r => r.Part != null).ToList();
            var names = new Dictionary<string, string>();
            foreach (var same in rooms.GroupBy(r => r.Part!.Name))
            {
                int number = 0;
                foreach (var room in same)
                    names[room.Id] = same.Count() == 1 ? same.Key : same.Key + " " + ++number;
            }

            var seats = new List<OfficerSeatView>(db.Seats.Count);
            foreach (var seat in db.Seats)
            {
                if (!names.TryGetValue(seat.RoomId, out var roomName))
                    continue;
                bool active = OfficerSeatsDB.ActiveSeat(holder, seat.Role) == seat;
                // A colony's heads are held by the colony and shown in the seat in use.
                int officerId = seat.Role switch
                {
                    OfficerSeatRole.Market => active ? MarketSeat.HeadId(holder) : -1,
                    OfficerSeatRole.Industry => active ? IndustrySeat.HeadId(holder) : -1,
                    _ => seat.OfficerID,
                };
                Entity? officer = officerId >= 0 && holder.Manager != null && holder.Manager.TryGetGlobalEntityById(officerId, out var found)
                    ? found : null;
                seats.Add(new OfficerSeatView(seat.Id, seat.RoomId, roomName, OfficerSeatsDB.RoomWorks(holder, seat), seat.Role.ToString(), active)
                {
                    OfficerId = officer?.Id,
                    OfficerName = officer?.GetName(factionId),
                    SkillPoints = officer != null && officer.TryGetDataBlob<CommanderDB>(out var commander)
                        && OfficerSeatsDB.DomainOf(seat.Role) is SkillDomain domain ? CommanderSkills.Get(commander, domain) : 0,
                });
            }
            return new OfficerSeatsView(seats);
        }

        private static ColonyView ToColonyView(ColonyInfoDB c, Entity colony, int factionId)
        {
            long population = 0;
            var species = new List<SpeciesPopulation>(c.Population.Count);
            foreach (var (speciesId, speciesPop) in c.Population)
            {
                population += speciesPop;
                string name = colony.Manager != null && colony.Manager.TryGetGlobalEntityById(speciesId, out var speciesEntity)
                    ? speciesEntity.GetName(factionId)
                    : "Unknown";
                species.Add(new SpeciesPopulation(name, speciesPop));
            }

            int? planetId = c.PlanetEntity.IsValid ? c.PlanetEntity.Id : null;
            int administratorId = -1;
            string? administratorName = null;
            var administratorPortrait = (seed: 0, role: "", species: "");
            bool hasAdministrativePost = false;
            // The chair is the first seat at colony level or wider. A ship bridge does not count.
            if (colony.FactionOwnerID == factionId
                && colony.TryGetDataBlob<AdminSpaceDB>(out var admin))
            {
                foreach (var seat in admin.CommanderSeats)
                {
                    if (seat.SeatType < AdminLevel.Colony)
                        continue;
                    hasAdministrativePost = true;
                    if (seat.CommanderID >= 0)
                    {
                        administratorId = seat.CommanderID;
                        administratorPortrait = Portrait(colony.Manager, seat.CommanderID, PortraitRoles.Administrator, colony.FactionOwnerID);
                        administratorName = "Unknown";
                        if (colony.Manager != null
                            && colony.Manager.TryGetGlobalEntityById(seat.CommanderID, out var person))
                        {
                            string name = person.GetName(factionId);
                            if (!string.IsNullOrEmpty(name))
                                administratorName = name;
                        }
                    }
                    break;
                }
            }

            long crewPool = 0;
            var crewRows = new List<CrewPoolRow>();
            if (colony.FactionOwnerID == factionId && colony.TryGetDataBlob<ColonyCrewPoolDB>(out var pool))
            {
                foreach (var (speciesId, trained) in pool.Trained.OrderByDescending(p => p.Value).ThenBy(p => p.Key))
                {
                    if (trained <= 0)
                        continue;
                    crewPool += trained;
                    string name = colony.Manager != null && colony.Manager.TryGetGlobalEntityById(speciesId, out var speciesEntity)
                        ? speciesEntity.GetName(factionId)
                        : "Unknown";
                    crewRows.Add(new CrewPoolRow(name, trained));
                }
            }

            var (industryHeadId, industryHeadName) = IndustryHead(colony, factionId);
            var (marketHeadId, marketHeadName) = MarketHead(colony, factionId);
            var headPortrait = Portrait(colony.Manager, industryHeadId, PortraitRoles.IndustryHead, colony.FactionOwnerID);
            var marketPortrait = Portrait(colony.Manager, marketHeadId, PortraitRoles.MarketHead, colony.FactionOwnerID);
            return new ColonyView(population, planetId)
            {
                SiteLatitudeDeg = c.SiteLatitudeDeg,
                SiteLongitudeDeg = c.SiteLongitudeDeg,
                SpaceportStyle = c.SpaceportStyle,
                IndustryHeadId = industryHeadId,
                IndustryHeadName = industryHeadName,
                MarketHeadId = marketHeadId,
                MarketHeadName = marketHeadName,
                IndustrySeatRefusal = colony.FactionOwnerID == factionId ? OfficerSeatsDB.HeadSeatRefusal(colony, OfficerSeatRole.Industry) : null,
                MarketSeatRefusal = colony.FactionOwnerID == factionId ? OfficerSeatsDB.HeadSeatRefusal(colony, OfficerSeatRole.Market) : null,
                IndustryHeadPortraitSeed = headPortrait.seed,
                IndustryHeadPortraitRole = headPortrait.role,
                IndustryHeadPortraitSpecies = headPortrait.species,
                MarketHeadPortraitSeed = marketPortrait.seed,
                MarketHeadPortraitRole = marketPortrait.role,
                MarketHeadPortraitSpecies = marketPortrait.species,
                AdministratorPortraitSeed = administratorPortrait.seed,
                AdministratorPortraitRole = administratorPortrait.role,
                AdministratorPortraitSpecies = administratorPortrait.species,
                SpeciesPopulations = species,
                CrewPool = crewPool,
                CrewPoolBySpecies = crewRows,
                CommandSpan = colony.FactionOwnerID == factionId ? SpanLabel(LogisticsSpan.Of(colony)) : "",
                AdministratorId = administratorId,
                AdministratorName = administratorName,
                HasAdministrativePost = hasAdministrativePost,
            };
        }

        static string SpanLabel(CommandSpanKind span) => span switch
        {
            CommandSpanKind.Well => CommandSpanLabels.Well,
            CommandSpanKind.System => CommandSpanLabels.System,
            CommandSpanKind.Neighbor => CommandSpanLabels.Neighbor,
            CommandSpanKind.Sector => CommandSpanLabels.Sector,
            _ => CommandSpanLabels.Body,
        };

        private sealed class ColonyLayoutCache
        {
            public string Signature = "";
            public ColonyLayoutView? View;
        }

        // One layout view per colony, rebuilt only when its installations change (see ColonyLayoutViews.Signature).
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ComponentInstancesDB, ColonyLayoutCache> ColonyLayoutCaches = new();

        private static ColonyLayoutView ToColonyLayoutView(ComponentInstancesDB ci, Entity entity)
        {
            var cache = ColonyLayoutCaches.GetValue(ci, _ => new ColonyLayoutCache());
            string signature = Pulsar4X.Colonies.Layout.ColonyLayoutViews.Signature(ci);
            // The saved layout, made now if the colony has none yet (another faction's, first viewed). Its revision
            // is part of the cache key.
            var saved = Pulsar4X.Colonies.Layout.ColonyLayouts.Ensure(entity);
            if (saved != null)
                signature += "|layout revision " + saved.LayoutRevision;
            lock (cache)
            {
                if (cache.View == null || cache.Signature != signature)
                {
                    var data = entity.Manager?.Game?.StartingGameData ?? new ModDataStore();
                    var layout = Pulsar4X.Colonies.Layout.ColonyLayoutBuilder.Build(ci, data);
                    cache.View = Pulsar4X.Colonies.Layout.ColonyLayoutViews.Of(layout, data) with
                    {
                        Saved = saved == null ? null : Pulsar4X.Colonies.Layout.ColonyLayoutViews.Of(saved),
                    };
                    cache.Signature = signature;
                }
                return cache.View;
            }
        }

        // The ground of each colony's site, made once for the body and the place it stands on.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ColonyInfoDB, ColonyGroundView> ColonyGrounds = new();

        /// <summary>
        /// The ground round a colony's site: what <see cref="Pulsar4X.GroundCombat.BattleTerrain.Generate"/> gives a battle there, from the same
        /// surface, place and rules as <c>GroundArmies.Contact</c>. Null without a site on a solid body, or without ground combat rules.
        /// </summary>
        private static ColonyGroundView? ToColonyGroundView(ColonyInfoDB info, Entity entity)
        {
            var body = info.PlanetEntity;
            if (info.SiteLatitudeDeg is not { } lat || info.SiteLongitudeDeg is not { } lon || !body.IsValid || !body.HasDataBlob<SystemBodyInfoDB>()
                || entity.Manager?.Game?.StartingGameData?.GroundCombatRules.GetValueOrDefault(CoreIds.GroundCombatRules)?.Clash is not { } rules)
                return null;
            var surface = BodySurfaces.SurfaceFor(body);
            if (surface.Params.Style is not (Pulsar4X.Api.Surfaces.SurfaceStyle.Rocky or Pulsar4X.Api.Surfaces.SurfaceStyle.Small))
                return null;
            // The ground goes by hundredths of a degree, and uses the colony's saved 12x8 km layout terrain when it has one.
            // Grading for a complex changes it.
            var layout = Pulsar4X.Colonies.Layout.ColonyLayouts.Ensure(entity);
            string key = $"{surface.Params}|{Math.Round(lat * 100)}|{Math.Round(lon * 100)}|{(layout != null ? "saved " + layout.Terrain.Graded.Count : "site")}";
            lock (ColonyGrounds)
            {
                if (ColonyGrounds.TryGetValue(info, out var known) && known.Key == key)
                    return known;
            }
            var terrain = Pulsar4X.GroundCombat.BattleTerrain.AtColony(entity, surface, rules)
                ?? Pulsar4X.GroundCombat.BattleTerrain.Generate(surface, lat, lon, rules);
            var view = new ColonyGroundView(new GroundMapView(terrain.Columns, terrain.Rows, terrain.CellM, terrain.HeightM, terrain.Cover, terrain.Ground,
                terrain.Trench, terrain.Wrecks, terrain.Craters) { Ways = terrain.Ways, WaterDepthM = terrain.WaterDepthM }, terrain.CrestM.X, terrain.CrestM.Y, key);
            lock (ColonyGrounds)
                ColonyGrounds.AddOrUpdate(info, view);
            return view;
        }

        private static InstallationsView ToInstallationsView(ComponentInstancesDB ci, Entity entity)
        {
            entity.TryGetDataBlob<CargoStorageDB>(out var storage);

            var groups = new List<InstallationGroup>();
            foreach (var (designId, instances) in ci.ComponentsByDesign)
            {
                if (instances.Count == 0) continue;

                var first = instances[0];
                bool canStore = first.Design.ComponentMountType.HasFlag(ComponentMountType.ShipCargo)
                    && storage != null
                    && storage.TypeStores.ContainsKey(first.CargoTypeID);

                bool orbital = first.Design.HasAttribute<OrbitalAtb>();
                double padLimit = first.Design.TryGetAttribute<LaunchComplexAtb>(out var pads) ? SurfaceLimits.Limit_kg(entity, pads.MaxTonnage) : 0;
                double slipLimit = 0;
                if (first.Design.TryGetAttribute<IndustryAtb>(out var yard) && yard.IndustryPoints.ContainsKey(CoreIds.ShipAssembly))
                    slipLimit = orbital ? yard.MaxVolume : SurfaceLimits.Limit_kg(entity, yard.MaxVolume);

                groups.Add(new InstallationGroup(
                    designId,
                    first.Name,
                    first.Design.TemplateName,
                    first.Design.Description,
                    instances.Count,
                    instances.Count(i => i.IsEnabled),
                    canStore)
                {
                    PadLimit_kg = padLimit,
                    PadReachesOrbit = pads == null || SurfaceLimits.Reaches(entity, pads.RatedDv_mps),
                    SlipLimit_kg = slipLimit,
                    Orbital = orbital,
                });
            }

            return new InstallationsView(groups.OrderBy(g => g.Name).ToList()) { LaunchLimit = LaunchLimitOf(entity) };
        }

        /// <summary>How heavy a ship a colony or a station can build and launch (<see cref="SurfaceLimits"/>); null for anything else.</summary>
        private static LaunchLimitView? LaunchLimitOf(Entity entity)
        {
            if (!entity.HasDataBlob<ColonyInfoDB>() && !Stations.IsStation(entity))
                return null;

            double groundSlip = 0, orbitalSlip = 0;
            if (entity.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            {
                foreach (var line in industry.ProductionLines.Values.Where(IndustryTools.IsShipyardLine))
                {
                    double slip = SurfaceLimits.Slip_kg(entity, line);
                    if (line.Orbital)
                        orbitalSlip = Math.Max(orbitalSlip, slip);
                    else
                        groundSlip = Math.Max(groundSlip, slip);
                }
            }
            if (SurfaceLaunch.SurfaceBodyOf(entity) is not { } body)
                return new LaunchLimitView(false) { OrbitalSlip_kg = orbitalSlip };

            double cap = SurfaceLimits.Limit_kg(entity, SurfaceLimits.EarthCap_kg);
            bool reaches = LaunchComplexProcessor.ReachesOrbit(entity);
            return new LaunchLimitView(true)
            {
                BodyName = body.GetName(entity.FactionOwnerID),
                ClimbDv_mps = SurfaceLaunch.LaunchDv_mps(body),
                LowOrbitDv_mps = SpaceportFuel.LowOrbitDv_mps(body).Up_mps,
                Factor = SurfaceLimits.Factor(entity),
                EarthCap_kg = SurfaceLimits.EarthCap_kg,
                BodyCap_kg = cap,
                HasGroundYard = groundSlip > 0,
                Slip_kg = groundSlip > 0 ? groundSlip : cap,
                OrbitalSlip_kg = orbitalSlip,
                Pad_kg = entity.TryGetDataBlob<LaunchComplexDB>(out var launch)
                    ? launch.Pads.Values.Select(pad => reaches ? SurfaceLimits.Pad_kg(entity, pad) : SurfaceLimits.Limit_kg(entity, pad.MaxTonnage)).DefaultIfEmpty(0).Max() : 0,
                ReachesOrbit = reaches,
            };
        }

        private static FireControlView? ToFireControlView(Entity entity)
        {
            if (!entity.TryGetDataBlob<ComponentInstancesDB>(out var instances)) return null;
            if (!instances.TryGetStates<Pulsar4X.Weapons.FireControlAbilityState>(out List<Pulsar4X.Weapons.FireControlAbilityState> fcStates)
                && !entity.HasDataBlob<Pulsar4X.Weapons.PointDefenceDB>())
                return null;
            fcStates ??= new List<Pulsar4X.Weapons.FireControlAbilityState>();

            entity.TryGetDataBlob<CargoStorageDB>(out var cargo);
            long StoredUnits(Weapons.OrdnanceDesign design)
                => cargo != null
                   && cargo.TypeStores.TryGetValue(design.CargoTypeID, out var store)
                   && store.CurrentStoreInUnits.TryGetValue(design.ID, out var units)
                    ? units : 0;

            var fireControls = new List<FireControlSnapshot>(fcStates.Count);
            foreach (var fc in fcStates)
            {
                var track = fc.Track;
                bool hasTarget = fc.Target != null && fc.Target.IsValid && track.TargetId == fc.Target.Id;
                fc.ComponentInstance.Design.TryGetAttribute<Pulsar4X.Weapons.BeamFireControlAtbDB>(out var fcAtb);
                fireControls.Add(new FireControlSnapshot(
                    fc.ComponentInstance.UniqueID,
                    fc.Name,
                    fc.Target != null && fc.Target.IsValid ? fc.Target.Id : null,
                    fc.Target != null && fc.Target.IsValid ? fc.TargetName : null,
                    fc.IsEngaging)
                {
                    AssignedWeaponIds = fc.ChildrenStates.Select(w => w.ID).ToList(),
                    AimSlotId = fc.AimSlotId,
                    GroundStrikeInS = fc.GroundStrikeAt is { } strikeAt ? Math.Max(0, (strikeAt - entity.StarSysDateTime).TotalSeconds) : null,
                    Locked = hasTarget && track.Locked,
                    BelowHorizon = hasTarget && track.BelowHorizon,
                    ActiveLock = hasTarget && track.ActiveLock,
                    HasContact = hasTarget && track.HasContact,
                    SignalToNoise = hasTarget ? track.SignalToNoise : 0,
                    ClutterToNoise = hasTarget ? track.ClutterToNoise : 0,
                    TorchOn = Pulsar4X.Sensors.SensorTools.TorchIsOn(entity, Pulsar4X.Weapons.FireControlTracking.TorchKey(fc)),
                    TorchPower_W = fcAtb?.Torch.Power_W ?? 0,
                    LockRange_m = hasTarget ? track.LockRange_m : 0,
                    TrackAge_s = hasTarget ? track.Age_s(entity.StarSysDateTime) : double.PositiveInfinity,
                });
            }

            var weapons = new List<WeaponSnapshot>();
            if (instances.TryGetStates<Pulsar4X.Weapons.WeaponState>(out List<Pulsar4X.Weapons.WeaponState> weaponStates))
            {
                foreach (var weapon in weaponStates)
                {
                    var ordnance = weapon.AssignedOrdnance;

                    weapons.Add(new WeaponSnapshot(
                        weapon.ID,
                        weapon.Name,
                        weapon.ParentState?.ID,
                        weapon.InternalMagCurAmount,
                        weapon.ComponentInstance.Design.GetAttribute<Pulsar4X.Weapons.GenericWeaponAtb>().InternalMagSize,
                        ordnance?.UniqueID,
                        ordnance?.Name,
                        ordnance != null ? StoredUnits(ordnance) : 0)
                    {
                        IsInterceptor = ordnance?.TargetClass == MissileTargetClass.Missile,
                    });
                }
            }

            // Loadable ordnance: the faction's missile designs this entity actually has in cargo.
            var ordnanceItems = new List<OrdnanceStoreItem>();
            if (entity.Manager?.Game.Factions.TryGetValue(entity.FactionOwnerID, out var faction) == true
                && faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
            {
                foreach (var design in factionInfo.MissileDesigns.Values)
                {
                    long stored = StoredUnits(design);
                    if (stored > 0)
                        ordnanceItems.Add(new OrdnanceStoreItem(design.UniqueID, design.Name, stored));
                }
            }

            // Point defence settings: shown for a ship with PD mounts, and for one with launchers (they can take interceptors).
            PointDefenceSnapshot? pointDefence = null;
            entity.TryGetDataBlob<Pulsar4X.Weapons.PointDefenceDB>(out var pd);
            bool hasLaunchers = instances.TryGetComponentsByAttribute<Pulsar4X.Weapons.MissileLauncherAtb>(out _);
            if (pd != null || hasLaunchers)
            {
                int mounts = instances.TryGetComponentsByAttribute<Pulsar4X.Weapons.PointDefenceAtb>(out var mountList)
                    ? mountList.Count(m => m.IsEnabled && m.IsWorking)
                    : 0;
                int inFlight = pd?.Interceptors.Count(a => entity.Manager != null
                    && entity.Manager.TryGetGlobalEntityById(a.InterceptorId, out var i) && i.IsValid) ?? 0;
                pointDefence = new PointDefenceSnapshot(
                    (PointDefenceModeChoice)(pd?.Mode ?? Pulsar4X.Weapons.PointDefenceDB.DefaultMode),
                    (TargetingPriorityChoice)(pd?.Priority ?? Pulsar4X.Weapons.TargetingPriority.Threat),
                    (InterceptorDoctrineChoice)(pd?.Doctrine ?? Pulsar4X.Weapons.InterceptorDoctrine.Free),
                    pd?.ShotsPerIncoming ?? Pulsar4X.Weapons.PointDefenceDB.DefaultShotsPerIncoming,
                    mounts,
                    inFlight);
            }

            // Space-to-ground: other factions' colonies on the body this entity orbits.
            var groundTargets = new List<GroundTargetSnapshot>();
            if (fcStates.Count > 0 && !Pulsar4X.Weapons.GroundStrike.IsGroundTarget(entity) && entity.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var here) && here.Parent is { } body && body.IsValid)
            {
                foreach (var colony in body.ColoniesOnBody())
                {
                    if (colony.FactionOwnerID == entity.FactionOwnerID || colony == entity)
                        continue;
                    var installations = Pulsar4X.Weapons.GroundStrike.Installations(colony)
                        .Select(i => new InstallationTargetSnapshot(i.SlotId!, i.GetName(), i.HealthPercent)).ToList();
                    bool canStrike = Pulsar4X.Weapons.GroundStrike.TryGetGeometry(entity, colony, out _, out var block);
                    groundTargets.Add(new GroundTargetSnapshot(colony.Id, colony.GetName(entity.FactionOwnerID), canStrike, installations)
                    {
                        BelowHorizon = block == Pulsar4X.Weapons.GroundStrike.StrikeBlock.BelowHorizon,
                    });
                }
            }

            return new FireControlView(fireControls)
            {
                Weapons = weapons,
                Ordnance = ordnanceItems.OrderBy(o => o.Name).ToList(),
                PointDefence = pointDefence,
                GroundTargets = groundTargets,
            };
        }

        /// <summary>
        /// The office book for the owner, and for a viewer the owner has granted Trade.
        /// Names come from the viewer's cargo list. Stock is resolved with the owner's cargo definition.
        /// Exchange is open only when trade is mutual, or the viewer owns the office.
        /// </summary>
        private static MarketView? ToMarketView(Entity entity, int factionId)
        {
            if (!entity.TryGetDataBlob<LogiBaseDB>(out var book))
                return null;
            bool owned = entity.FactionOwnerID == factionId;
            var game = entity.Manager?.Game;
            bool theyGrantTrade = !owned && game != null
                && FactionStanceRules.Granted(game, entity.FactionOwnerID, factionId, FactionGrants.Trade);
            if (!owned && !theyGrantTrade)
                return null;
            FactionInfoDB? viewer = null;
            FactionInfoDB? owner = null;
            if (game != null)
            {
                if (game.Factions.TryGetValue(factionId, out var viewerEntity))
                    viewerEntity.TryGetDataBlob(out viewer);
                if (game.Factions.TryGetValue(entity.FactionOwnerID, out var ownerEntity))
                    ownerEntity.TryGetDataBlob(out owner);
            }

            var goods = new List<MarketGoodView>(book.Listings.Count);
            foreach (var listing in book.Listings.Values.OrderBy(l => l.CargoId, StringComparer.Ordinal))
            {
                long stock = StockOf(entity, owner, listing.CargoId);
                bool buyerCantPay = listing.BuyQuantity > 0 && listing.Bid > 0
                    && (owner == null
                        || owner.Money.GetCurrentFunds() < listing.Bid
                        || (game != null && Pulsar4X.Factions.FactionSpending.IsBlocked(game, entity.FactionOwnerID)));
                goods.Add(new MarketGoodView(
                    listing.CargoId,
                    CargoName(viewer, listing.CargoId),
                    stock,
                    listing.Reserve,
                    listing.BuyQuantity,
                    listing.Bid,
                    listing.SellQuantity,
                    listing.Ask,
                    buyerCantPay));
            }

            bool canEdit = owned;
            bool exchangeOpen = game != null && FactionStanceRules.CanTrade(game, factionId, entity.FactionOwnerID);
            return new MarketView(book.Capacity, goods)
            {
                CanEdit = canEdit,
                ExchangeOpen = exchangeOpen,
                Addable = canEdit ? AddableCargo(owner, book) : Array.Empty<MarketGoodChoice>(),
                SameBodyColonyIds = SameBodyOwnColonies(entity, factionId),
            };
        }

        static IReadOnlyList<int> SameBodyOwnColonies(Entity office, int factionId)
        {
            if (!office.TryGetDataBlob<ColonyInfoDB>(out var info) || !info.PlanetEntity.IsValid)
                return Array.Empty<int>();
            return info.PlanetEntity.ColoniesOnBody()
                .Where(c => c.Id != office.Id && c.FactionOwnerID == factionId)
                .Select(c => c.Id).ToList();
        }

        const int MaxGoodsInView = 64;

        /// <summary>
        /// Daily price history for the same viewers as <see cref="ToMarketView"/>.
        /// Null when the office has no history. Cached on the book while <see cref="LogiBaseDB.HistoryVersion"/> is unchanged.
        /// </summary>
        private static MarketHistoryView? ToMarketHistoryView(Entity entity, int factionId)
        {
            if (!entity.TryGetDataBlob<LogiBaseDB>(out var book))
                return null;
            bool owned = entity.FactionOwnerID == factionId;
            var game = entity.Manager?.Game;
            bool theyGrantTrade = !owned && game != null
                && FactionStanceRules.Granted(game, entity.FactionOwnerID, factionId, FactionGrants.Trade);
            if (!owned && !theyGrantTrade)
                return null;

            book.PriceHistory ??= new Dictionary<string, TieredHistory<PriceBucket>>();
            if (book.ProjectedHistory != null && book.ProjectedHistoryVersion == book.HistoryVersion)
                return book.ProjectedHistory;

            // The rolled tiers come first, oldest first, one point per year, month or week dated its first day,
            // then the daily tier unchanged. The client's chart buckets points by date.
            var ranked = new List<(string CargoId, DateTime LastDay, List<PriceBucket> Days)>();
            foreach (var (cargoId, history) in book.PriceHistory)
            {
                if (history == null)
                    continue;
                var days = new List<PriceBucket>();
                foreach (var tier in new[] { history.Yearly, history.Monthly, history.Weekly })
                {
                    if (tier == null)
                        continue;
                    foreach (var sample in tier)
                    {
                        if (sample?.Value != null)
                            days.Add(sample.Value);
                    }
                }
                if (history.Daily != null)
                    days.AddRange(history.Daily);
                if (days.Count == 0)
                    continue;
                ranked.Add((cargoId, days[days.Count - 1].Day, days));
            }
            if (ranked.Count == 0)
                return null;

            ranked.Sort(static (a, b) =>
            {
                int byDay = b.LastDay.CompareTo(a.LastDay);
                if (byDay != 0)
                    return byDay;
                return string.Compare(a.CargoId, b.CargoId, StringComparison.Ordinal);
            });
            if (ranked.Count > MaxGoodsInView)
                ranked.RemoveRange(MaxGoodsInView, ranked.Count - MaxGoodsInView);

            ranked.Sort(static (a, b) => string.Compare(a.CargoId, b.CargoId, StringComparison.Ordinal));

            var goods = new List<MarketGoodHistoryView>(ranked.Count);
            foreach (var item in ranked)
            {
                var points = new List<PricePointView>(item.Days.Count);
                foreach (var bucket in item.Days)
                {
                    points.Add(new PricePointView(
                        bucket.Day,
                        bucket.Open,
                        bucket.High,
                        bucket.Low,
                        bucket.Close,
                        bucket.Volume,
                        bucket.Bid,
                        bucket.Ask,
                        bucket.Stock));
                }
                goods.Add(new MarketGoodHistoryView(item.CargoId, points));
            }

            var view = new MarketHistoryView(goods);
            book.ProjectedHistory = view;
            book.ProjectedHistoryVersion = book.HistoryVersion;
            return view;
        }

        /// <summary>
        /// Intel on the same office as <see cref="ToMarketView"/>. Names and tags come from <see cref="IntelBook"/>.
        /// A jump the viewer has not found is named without its destination.
        /// </summary>
        private static IntelBookView? ToIntelBookView(Entity entity, int factionId)
        {
            if (!entity.TryGetDataBlob<LogiBaseDB>(out var book))
                return null;
            bool isOwner = entity.FactionOwnerID == factionId;
            var game = entity.Manager?.Game;
            bool theyGrantTrade = !isOwner && game != null
                && FactionStanceRules.Granted(game, entity.FactionOwnerID, factionId, FactionGrants.Trade);
            if (!isOwner && !theyGrantTrade)
                return null;

            bool canEdit = isOwner;
            book.Intel ??= new Dictionary<string, IntelListing>(StringComparer.Ordinal);
            var stored = book.Intel.Values
                .Where(row => canEdit || row.ForSale)
                .OrderBy(row => row.Kind)
                .ThenBy(row => row.Subject, StringComparer.Ordinal)
                .ToList();

            var unknownIndex = UnknownJumpIndex(game, factionId, stored);
            var rows = new List<IntelRowView>(stored.Count);
            foreach (var row in stored)
            {
                int index = 0;
                if (row.Kind == IntelKind.Jump)
                    unknownIndex.TryGetValue(row.Subject, out index);
                var label = game == null
                    ? new IntelBook.IntelLabel { Name = row.Subject, SystemId = null }
                    : IntelBook.Describe(game, factionId, row.Kind, row.Subject, index);
                bool owned = game != null && IntelBook.BuyerHas(game, factionId, row.Kind, row.Subject);
                string? sourceName = null;
                string? destName = null;
                string rowName = label.Name;
                string? systemId = label.SystemId;
                if (row.Kind == IntelKind.Haul && game != null)
                {
                    HaulLabel(game, factionId, row, out rowName, out sourceName, out destName, out var haulSystem);
                    systemId = haulSystem ?? systemId;
                }
                rows.Add(new IntelRowView(
                    row.Kind,
                    row.Subject,
                    rowName,
                    IntelBook.ResultTag(row.Kind),
                    row.Ask,
                    row.ForSale,
                    owned,
                    systemId,
                    row.ClaimantId,
                    sourceName,
                    destName));
            }

            IReadOnlyList<IntelCandidateView> candidates = Array.Empty<IntelCandidateView>();
            if (canEdit && game != null && game.Factions.TryGetValue(entity.FactionOwnerID, out var owner))
            {
                candidates = IntelBook.Candidates(owner)
                    .Select(candidate => new IntelCandidateView(candidate.Kind, candidate.Subject, candidate.Name, candidate.SystemId))
                    .ToList();
            }

            return new IntelBookView(canEdit, rows, candidates);
        }

        /// <summary>A haul row reads as its goods and where they go, from the sealed shipment at the source.</summary>
        private static void HaulLabel(
            Game game, int factionId, IntelListing row,
            out string name, out string? sourceName, out string? destName, out string? systemId)
        {
            name = "Shipment";
            sourceName = null;
            destName = null;
            systemId = null;
            Entity? source = null;
            if (row.SourceId >= 0 && game.GlobalManager.TryGetGlobalEntityById(row.SourceId, out var found))
            {
                source = found;
                sourceName = found.GetName(factionId);
                systemId = found.Manager is StarSystem sourceSystem ? sourceSystem.ID : null;
            }
            if (row.DestId >= 0 && game.GlobalManager.TryGetGlobalEntityById(row.DestId, out var dest))
                destName = dest.GetName(factionId);
            if (source != null && ShipmentBook.TryFind(source, row.Subject, out var shipment))
            {
                var goods = string.Join(", ", shipment.Lines.Select(line => $"{line.Units} {line.Held.Name}"));
                name = $"Deliver {goods}";
            }
            if (sourceName != null || destName != null)
                name += $" · {sourceName ?? "?"} → {destName ?? "?"}";
        }

        static Dictionary<string, int> UnknownJumpIndex(Game? game, int viewerId, List<IntelListing> rows)
        {
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            if (game == null)
                return index;

            var unknown = new List<(string SystemId, string Subject)>();
            foreach (var row in rows)
            {
                if (row.Kind != IntelKind.Jump || IntelBook.BuyerHas(game, viewerId, row.Kind, row.Subject))
                    continue;
                var label = IntelBook.Describe(game, viewerId, row.Kind, row.Subject, 0);
                unknown.Add((label.SystemId ?? "", row.Subject));
            }

            foreach (var group in unknown.GroupBy(row => row.SystemId))
            {
                int n = 1;
                foreach (var row in group.OrderBy(row => row.Subject, StringComparer.Ordinal))
                    index[row.Subject] = n++;
            }
            return index;
        }

        private static IReadOnlyList<MarketGoodChoice> AddableCargo(FactionInfoDB? owner, LogiBaseDB book)
        {
            if (owner == null)
                return Array.Empty<MarketGoodChoice>();

            var listed = new HashSet<string>(book.Listings.Keys, StringComparer.Ordinal);
            return owner.Data.CargoGoods.GetAll().Values
                .Where(cargo => !string.IsNullOrEmpty(cargo.UniqueID) && !listed.Contains(cargo.UniqueID))
                .Select(cargo => new MarketGoodChoice(
                    cargo.UniqueID,
                    string.IsNullOrEmpty(cargo.Name) ? cargo.UniqueID : cargo.Name)
                {
                    IsRecyclable = owner.ComponentDesigns.ContainsKey(cargo.UniqueID),
                })
                .OrderBy(cargo => cargo.Name, StringComparer.Ordinal)
                .ToList();
        }

        private static string CargoName(FactionInfoDB? viewer, string cargoId)
        {
            if (viewer != null && viewer.Data.CargoGoods.Contains(cargoId))
            {
                var cargo = viewer.Data.CargoGoods.GetAny(cargoId);
                if (cargo != null && !string.IsNullOrEmpty(cargo.Name))
                    return cargo.Name;
            }
            return cargoId;
        }

        private static long StockOf(Entity entity, FactionInfoDB? owner, string cargoId)
        {
            if (owner == null || !owner.Data.CargoGoods.Contains(cargoId))
                return 0;
            var cargo = owner.Data.CargoGoods.GetAny(cargoId);
            if (cargo == null)
                return 0;
            return MarketBook.Stock(entity, cargo);
        }

        /// <summary>
        /// Each built fluid tank of the holder, with the fluid it is set to store and what it holds in <paramref name="allocation"/>
        /// (a tank that is not working holds nothing).
        /// </summary>
        private static List<FluidTankView> FluidTankViews(Entity holder, Dictionary<string, string> names, Pulsar4X.Storage.FluidTankAllocation allocation)
        {
            var list = new List<FluidTankView>();
            if (!holder.TryGetDataBlob<ComponentInstancesDB>(out var instances)
                || !instances.TryGetComponentsByAttribute<Pulsar4X.Storage.CargoStorageAtb>(out var holds))
                return list;
            var seen = new Dictionary<string, int>();
            foreach (var tank in holds)
            {
                if (!Pulsar4X.Storage.FluidTanks.IsTank(tank))
                    continue;
                var atb = tank.Design.GetAttribute<Pulsar4X.Storage.CargoStorageAtb>();
                seen[tank.Design.UniqueID] = seen.GetValueOrDefault(tank.Design.UniqueID) + 1;
                string? good = Pulsar4X.Storage.FluidTanks.ReservationOf(tank);
                var held = allocation.Tanks.FirstOrDefault(t => t.Slot.InstanceId == tank.ID);
                list.Add(new FluidTankView(
                    tank.ID,
                    tank.Design.Name + " #" + seen[tank.Design.UniqueID],
                    atb.MaxVolume,
                    good,
                    good == null ? "Any" : names.GetValueOrDefault(good, good),
                    tank.IsWorking)
                {
                    HeldGoodId = held?.Good?.UniqueID,
                    HeldGoodName = held?.Good?.Name ?? "",
                    HeldM3 = held?.Held ?? 0,
                    FillFraction = held != null && held.Slot.Volume > 0 ? held.Held / held.Slot.Volume : 0,
                });
            }
            return list;
        }

        private static CargoStorageView ToCargoStorageView(CargoStorageDB storage, Entity holder)
        {
            if (!holder.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var factionData = factionInfoDB.Data;
            bool isColony = holder.HasDataBlob<ColonyInfoDB>();
            bool hasRate = holder.TryGetDataBlob<LocalConstructionDB>(out var rate) && rate.PointsPerDay > 0;
            var installColonies = !isColony && hasRate
                ? LocalConstructionProcessor.ColoniesInRange(holder)
                : new List<Entity>();
            var needGoods = ColonyNeeds.NeedGoods(holder);

            var stores = new List<CargoTypeStoreView>(storage.TypeStores.Count);
            foreach (var (typeId, typeStore) in storage.TypeStores)
            {
                var cargoables = typeStore.GetCargoables();
                var items = new List<CargoItemView>(typeStore.CurrentStoreInUnits.Count);
                foreach (var (itemId, units) in typeStore.CurrentStoreInUnits)
                {
                    if (!cargoables.TryGetValue(itemId, out var cargoable)) continue;
                    // An emptied item (unloaded, used up, or an emptied pack wrapper) is not shown. One whose units are all
                    // in a transfer still in progress is, with its units in escrow.
                    long inEscrow = CargoMath.GetUnitCountInEscro(storage, cargoable);
                    if (units <= 0 && inEscrow <= 0) continue;

                    string kind = "", description = "";
                    bool canInstall = false;
                    bool showInstall = false;
                    long mountCost = 0;
                    string designId = "";
                    bool isCrate = false;
                    switch (cargoable)
                    {
                        case Mineral mineral:
                            kind = "Mineral";
                            description = mineral.Description;
                            break;
                        case ProcessedMaterial material:
                            kind = "Processed Material";
                            description = material.Description;
                            break;
                        case ComponentInstance instance:
                            kind = instance.Design.ComponentType;
                            description = instance.Design.Description;
                            designId = instance.Design.UniqueID;
                            isCrate = LocalConstructionJob.IsCrate(instance.Design);
                            if (hasRate && LocalConstructionJob.IsCrate(instance.Design))
                            {
                                showInstall = true;
                                canInstall = isColony || installColonies.Count > 0;
                                mountCost = LocalConstructionJob.MountCost(instance.MassPerUnit);
                            }
                            break;
                        case Pulsar4X.Components.ComponentDesign design:
                            kind = design.ComponentType;
                            description = design.Description;
                            break;
                        case ShipmentCargo shipment:
                            kind = "Shipment";
                            description = shipment.IsMarket
                                ? "Sealed for delivery. Paid for, and waiting for a carrier."
                                : "Sealed for delivery to a fleet order.";
                            break;
                        case SpeciesCargo:
                            kind = MigrationLabels.CargoKind;
                            description = MigrationLabels.CargoDescription;
                            break;
                        case SealedLineCargo:
                            kind = "Sealed";
                            description = "Part of a sealed shipment. It unseals on arrival.";
                            break;
                    }

                    // Cargo drop pods 1219: packed cargo is counted in its goods' units (a pack holds several), its mass and
                    // volume per unit the goods' and their share of the pod shell.
                    long perPack = 1;
                    if (cargoable is PackedCargo packed)
                    {
                        perPack = packed.UnitsPerPack;
                        kind = "Packed in drop pods";
                        description = $"{packed.Contents.Name} packed in expendable drop pods: "
                            + $"{DropPodPacking.KgPerPod:0} kg of goods to a pod, plus {100.0 * packed.ShellKg / packed.ContentKgPerPack:0} per cent for the pod shells. "
                            + "Dropped from low orbit one way down onto a colony with no Spaceport, it unpacks into the colony's stores; "
                            + "the spent shells become scrap there. It also unpacks at any colony it is unloaded at.";
                    }

                    items.Add(new CargoItemView(
                        cargoable.ID,
                        cargoable.Name,
                        kind,
                        description,
                        units * perPack,
                        inEscrow * perPack,
                        storage.GetMassStored(cargoable, true),
                        cargoable.MassPerUnit / (double)perPack,
                        storage.GetVolumeStored(cargoable, true),
                        cargoable.VolumePerUnit / perPack,
                        storage.GetFreeUnitSpace(cargoable) * perPack,
                        canInstall)
                    {
                        MountCost = mountCost,
                        ShowInstall = showInstall,
                        DesignId = designId,
                        CargoId = string.IsNullOrEmpty(designId) ? cargoable.UniqueID : designId,
                        IsCrate = isCrate,
                        IsColonyNeed = needGoods.Contains(cargoable is PackedCargo packedNeed ? packedNeed.Contents.UniqueID : cargoable.UniqueID),
                        IsPrefab = DropPods.IsPrefab(DropPods.DesignOf(cargoable)),
                        DropPods = cargoable is SpeciesCargo or PackedCargo ? 1 : DropPods.PodsPerUnit(cargoable),
                        PeoplePerPod = cargoable is SpeciesCargo ? DropPods.DefaultKgPerPod / cargoable.MassPerUnit : 0,
                        PackedGoodsKgPerUnit = cargoable is PackedCargo goods ? goods.Contents.MassPerUnit : 0,
                        CanPack = PackedCargo.CanPack(cargoable),
                        Blend = BlendProjection.Of(storage, cargoable, holder.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var holderInfo) ? holderInfo : throw new KeyNotFoundException(nameof(FactionInfoDB)), isColony ? holder : null, units),
                    });
                }

                string typeName = factionData.CargoTypes.TryGetValue(typeId, out var cargoType) ? cargoType.Name : typeId;
                var storeView = new CargoTypeStoreView(typeId, typeName, typeStore.MaxVolume, storage.GetFreeVolume(typeId))
                {
                    Items = items.OrderBy(i => i.Name).ToList(),
                };
                if (Pulsar4X.Storage.FluidTanks.IsTankStore(typeId))
                {
                    var allocation = Pulsar4X.Storage.FluidTanks.Allocate(typeStore);
                    var names = factionData.CargoGoods.GetAll().Values.GroupBy(g => g.UniqueID).ToDictionary(g => g.Key, g => g.First().Name);
                    storeView = storeView with
                    {
                        FluidTanks = FluidTankViews(holder, names, allocation),
                        FluidRooms = allocation.Fluids.Select(f => new FluidRoomView(f.Good.UniqueID, f.Good.Name, f.Held, f.Usable)
                        {
                            NearLimit = f.Usable > 0 && f.Held / f.Usable >= Pulsar4X.Colonies.ColonyStorageWarning.EarlyFill,
                            OthersText = Pulsar4X.Storage.FluidTanks.OthersText(allocation, f.Good, id => names.GetValueOrDefault(id, id), m3 => Pulsar4X.Api.Stringify.VolumeLtr(m3, "0.#")),
                        }).ToList(),
                        FluidChoices = Pulsar4X.Storage.FluidTanks.Fluids(factionData).Select(f => new FluidChoiceView(f.UniqueID, f.Name)).ToList(),
                    };
                }
                stores.Add(storeView);
            }

            var dropPodColonies = isColony ? new List<Entity>() : DropPodColonies(holder);
            return new CargoStorageView(storage.TotalStoredMass, storage.TransferRate, storage.TransferRangeDv_mps)
            {
                Stores = stores,
                InstallColonyIds = installColonies.Select(colony => colony.Id).ToList(),
                DropPodColonyIds = dropPodColonies.Select(colony => colony.Id).ToList(),
                UnpackedCargoBlockedColonyIds = dropPodColonies
                    .Where(colony => SurfaceLaunch.BlockedReason(holder, colony, holder.FactionOwnerID) != null).Select(colony => colony.Id).ToList(),
                DropPodShellShare = DropPods.ShellShare(holder, isColony ? holder : null),
                DropPodsOnlyColonyIds = isColony ? Array.Empty<int>() : DropPodsOnlyColonies(holder),
                StockRules = isColony ? StockRuleViews(holder, storage) : Array.Empty<StockRuleView>(),
                IndustrySeatFilled = isColony && Pulsar4X.Industry.ColonyAutomation.RunsIndustry(holder),
                ProducedLastMonth = isColony && Pulsar4X.Industry.ColonyAutomation.RunsIndustry(holder)
                    && holder.TryGetDataBlob<Pulsar4X.Industry.IndustryAbilityDB>(out var industryDB)
                    ? new Dictionary<string, long>(Pulsar4X.Industry.ProductionOutput.LastMonth(industryDB, holder.StarSysDateTime))
                    : new Dictionary<string, long>(),
                AdminManagesWarehouse = isColony && Pulsar4X.Logistics.StockRules.AdminManagesWarehouse(holder),
                PassiveProducers = isColony && Pulsar4X.Logistics.StockRules.UsesPlayerStockRules(holder)
                    ? Pulsar4X.Logistics.PassiveStock.Producers(holder).ToDictionary(p => p.Key, p => p.Value.Name, StringComparer.Ordinal)
                    : new Dictionary<string, string>(),
                MarketSlotsUsed = isColony && holder.TryGetDataBlob<Pulsar4X.Logistics.LogiBaseDB>(out var office)
                    ? office.Listings.Count : 0,
                MarketSlotsMax = isColony && holder.TryGetDataBlob<Pulsar4X.Logistics.LogiBaseDB>(out var office2) ? office2.Capacity : 0,
                MarketSeatFilled = isColony && MarketSeat.ManagesMarket(holder),
            };
        }

        /// <summary>Drop-pod ship orders 1219: the faction's colonies that unpacked cargo from <paramref name="holder"/> can never go down to (<see cref="SurfaceLaunch.ReceivesUnpacked"/>).</summary>
        private static IReadOnlyList<int> DropPodsOnlyColonies(Entity holder)
        {
            if (holder.Manager?.Game is not { } game || !game.Factions.TryGetValue(holder.FactionOwnerID, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return Array.Empty<int>();
            return info.Colonies.Where(colony => colony.IsValid && !SurfaceLaunch.ReceivesUnpacked(holder, colony)).Select(colony => colony.Id).ToList();
        }

        /// <summary>Prefab drop pods 1219: same-faction colonies on the body below that <paramref name="holder"/> can drop drop pods onto now.</summary>
        private static List<Entity> DropPodColonies(Entity holder)
        {
            var found = new List<Entity>();
            if (holder.Manager == null || holder.GetSOIParentEntity() is not { } body)
                return found;
            foreach (var colony in holder.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
                if (colony.FactionOwnerID == holder.FactionOwnerID && (colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == body
                    && DropPods.CanDrop(holder, colony))
                    found.Add(colony);
            return found;
        }

        private static ColonyMiningView? ToColonyMiningView(ColonyInfoDB colonyInfo, Entity colony, int factionId)
        {
            colony.TryGetDataBlob<MiningDB>(out var mining);

            if (!colonyInfo.PlanetEntity.IsValid
                || !colonyInfo.PlanetEntity.TryGetDataBlob<MineralsDB>(out var deposits))
            {
                return mining == null ? null : new ColonyMiningView(mining.NumberOfMines);
            }

            var game = colony.Manager?.Game;
            if (game == null || !game.Factions.TryGetValue(factionId, out var faction)) return null;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)) return null;

            int factionMask = factionInfo.FactionMask;
            var mineralsById = factionInfo.Data.CargoGoods.GetMineralsList().ToDictionary(m => m.ID);
            // Spice is listed only once surveyed (unlike other crust rows), and also before the research, as in the
            // deposit view. It is not mined until the research brings the harvester.
            if (factionInfo.Data.LockedCargoGoods.IsMineral(Spice.MineralId))
            {
                var spice = factionInfo.Data.LockedCargoGoods.GetMineral(Spice.MineralId);
                mineralsById[spice.ID] = spice;
            }
            int spiceId = game.StartingGameData.Minerals.TryGetValue(Spice.MineralId, out var spiceBlueprint) ? spiceBlueprint.ID : -1;
            colony.TryGetDataBlob<CargoStorageDB>(out var storage);

            var rows = new List<MineralMiningRow>(deposits.Minerals.Count);
            foreach (var layer in MiningHelper.Layers)
            {
                var layerDeposits = deposits.For(layer);
                var actualRates = mining?.ActualRate(layer);
                foreach (var (mineralId, deposit) in layerDeposits)
                {
                    if (!mineralsById.TryGetValue(mineralId, out var mineral)) continue;
                    // Crust rows always list (amount masked); mantle and seabed rows only appear once
                    // the viewer's faction has surveyed that layer, so an unsurveyed layer is not leaked.
                    if (layer != DepositLayer.Crust && !MiningHelper.LayerIsKnown(deposit, factionMask)) continue;
                    if (mineralId == spiceId && !MiningHelper.LayerIsKnown(deposit, factionMask)) continue;

                    long? stockpile = null;
                    if (storage != null)
                    {
                        var store = storage.TypeStores.Values.FirstOrDefault(s => s.CurrentStoreInUnits.ContainsKey(mineralId));
                        stockpile = store?.CurrentStoreInUnits[mineralId] ?? 0;
                    }

                    bool canMine = actualRates != null && actualRates.ContainsKey(mineralId);
                    long annualProduction = canMine ? 365 * actualRates![mineralId] : 0;

                    long? available = deposit.Amount.For(factionMask);
                    long bodyAnnual = MiningHelper.BodyAnnualProduction(colonyInfo.PlanetEntity, mineralId, layer);
                    long? room = storage != null && storage.TypeStores.ContainsKey(mineral.CargoTypeID)
                        ? storage.GetFreeUnitSpace(mineral)
                        : null;
                    rows.Add(new MineralMiningRow(
                        mineralId,
                        mineral.Name,
                        mineral.Description,
                        stockpile,
                        available,
                        deposit.Accessibility,
                        annualProduction,
                        canMine,
                        layer)
                    {
                        BodyAnnualProduction = bodyAnnual,
                        YearsToDepletion = MiningHelper.YearsToDepletion(available, bodyAnnual),
                        StoreRoom = room,
                    });
                }
            }

            // The mines here by design, and every mine design the faction could build.
            var mineralNames = game.StartingGameData.Minerals.ToDictionary(m => m.Key, m => m.Value.Name);
            var installed = new Dictionary<string, (ComponentDesign Design, int Count)>();
            if (colony.TryGetDataBlob<ComponentInstancesDB>(out var instancesDB)
                && instancesDB.TryGetComponentsByAttribute<MineResourcesAtbDB>(out var mineInstances))
            {
                foreach (var instance in mineInstances)
                {
                    var design = instance.Design;
                    installed[design.UniqueID] = (design, installed.TryGetValue(design.UniqueID, out var seen) ? seen.Count + 1 : 1);
                }
            }
            var mines = installed.Values.Select(m => ToMineDesignView(m.Design, m.Count, mineralNames)).OrderBy(m => m.Layer).ThenBy(m => m.Name).ToList();
            var mineDesigns = factionInfo.ComponentDesigns.Values
                .Where(d => d.IsValid && !d.IsObsolete && d.HasAttribute<MineResourcesAtbDB>())
                .Select(d => ToMineDesignView(d, 0, mineralNames))
                .OrderBy(m => m.Layer).ThenBy(m => m.Name).ToList();

            return new ColonyMiningView(mining?.NumberOfMines ?? 0)
            {
                Minerals = rows.OrderBy(r => r.Name).ThenBy(r => r.Layer).ToList(),
                Mines = mines,
                MineDesigns = mineDesigns,
                Infrastructure = InfrastructureProcessor.GetEfficiency(colony),
                Power = Pulsar4X.Energy.ColonyPowerProcessor.Satisfaction(colony, Pulsar4X.Energy.PowerTier.Mining),
                Staff = Workforce.Share(colony, StaffTier.Mining),
                Needs = ColonyNeeds.OutputFactor(colony),
            };
        }

        /// <summary>A mine design's layer and products: those at its top rate are main products, the rest by-products.</summary>
        private static MineDesignView ToMineDesignView(ComponentDesign design, int count, IReadOnlyDictionary<string, string> mineralNames)
        {
            var atb = design.GetAttribute<MineResourcesAtbDB>();
            var layer = GeoSurveyLevels.TryParseLayer(atb.Layer, out var parsed) ? parsed : DepositLayer.Crust;
            var rates = atb.ResourcesPerEconTick ?? new Dictionary<string, long>();
            long top = rates.Count > 0 ? rates.Values.Max() : 0;
            string Name(string id) => mineralNames.TryGetValue(id, out var name) ? name : id;
            var main = rates.Where(r => r.Value >= top).Select(r => Name(r.Key)).OrderBy(n => n).ToList();
            var by = rates.Where(r => r.Value < top).Select(r => Name(r.Key)).OrderBy(n => n).ToList();
            // A mine digs once a day (MineResourcesProcessor.RunFrequency).
            return new MineDesignView(design.UniqueID, design.Name, layer, count, main, by, top * 365);
        }

        private static RecruitmentView? ToRecruitmentView(Entity colony, int factionId)
        {
            var game = colony.Manager?.Game;
            if (game == null || !game.Factions.TryGetValue(factionId, out var faction))
                return null;

            var here = new List<CandidateView>();
            var all = new List<CandidateView>();
            foreach (var (candidate, at) in Recruitment.FactionCandidates(faction))
            {
                string category = game.TechCategories.TryGetValue(candidate.LabCategory, out var cat) ? cat.Name : candidate.LabCategory;
                var view = new CandidateView(candidate.Id, candidate.Name, candidate.Age, at.Id, at.GetName(factionId),
                    (int)game.Settings.CrewWagePerDay, category, candidate.MaxLabs)
                    {
                        WagePerMonth = (int)game.Settings.CrewWagePerDay * Pulsar4X.Factions.FactionSpending.DaysInMonth(colony.StarSysDateTime),
                        PortraitSeed = Pulsar4X.People.Portraits.SeedOf(candidate),
                        PortraitRole = PortraitRoles.Candidate,
                        PortraitSpecies = Pulsar4X.People.Portraits.PackFor(game.GlobalManager, candidate.SpeciesId, faction.Id),
                    };
                all.Add(view);
                if (at.Id == colony.Id)
                    here.Add(view);
            }
            // Recruitment phase 2: after our own, candidates of known factions that let us hire them, cheapest first.
            foreach (var (candidate, at, home, fee) in Recruitment.ForeignCandidates(faction))
            {
                string category = game.TechCategories.TryGetValue(candidate.LabCategory, out var cat) ? cat.Name : candidate.LabCategory;
                all.Add(new CandidateView(candidate.Id, candidate.Name, candidate.Age, at.Id, at.GetName(factionId),
                    (int)game.Settings.CrewWagePerDay, category, candidate.MaxLabs)
                    {
                        WagePerMonth = (int)game.Settings.CrewWagePerDay * Pulsar4X.Factions.FactionSpending.DaysInMonth(colony.StarSysDateTime),
                        PortraitSeed = Pulsar4X.People.Portraits.SeedOf(candidate),
                        PortraitRole = PortraitRoles.Candidate,
                        PortraitSpecies = Pulsar4X.People.Portraits.PackFor(game.GlobalManager, candidate.SpeciesId, home.Id),
                        Foreign = true,
                        HomeFactionId = home.Id,
                        HomeFaction = home.GetName(factionId),
                        Fee = (long)fee,
                        HireRefusal = Recruitment.ForeignRefusal(faction, at, fee) ?? "",
                    });
            }
            return new RecruitmentView(here, Recruitment.EmptyReason(colony), all);
        }

        private static NavalAcademyView ToNavalAcademyView(NavalAcademyDB na, Entity colony)
        {
            int instruction = NavalAcademyCourse.InstructionOf(colony);
            long population = colony.TryGetDataBlob<ColonyInfoDB>(out var info)
                ? NavalAcademyCourse.PopulationOf(info)
                : 0;
            var academies = new List<NavalAcademyClassView>(na.Academies.Count);
            foreach (var academy in na.Academies)
            {
                var row = academy;
                NavalAcademyCourse.FoldLegacy(ref row);
                var cohorts = new List<AcademyCohortView>(row.Cohorts.Count);
                foreach (var cohort in row.Cohorts)
                {
                    cohorts.Add(new AcademyCohortView(
                        cohort.CohortId,
                        cohort.Kind switch
                        {
                            Pulsar4X.People.AcademyCourseKind.Class => Pulsar4X.Api.AcademyCourseKind.Class,
                            Pulsar4X.People.AcademyCourseKind.Command => Pulsar4X.Api.AcademyCourseKind.Command,
                            Pulsar4X.People.AcademyCourseKind.Crew => Pulsar4X.Api.AcademyCourseKind.Crew,
                            _ => Pulsar4X.Api.AcademyCourseKind.Idle,
                        },
                        cohort.Count,
                        cohort.GraduationDate,
                        cohort.OfficerId,
                        cohort.PopulationTaken));
                }
                academies.Add(new NavalAcademyClassView(
                    row.ComponentId,
                    row.ClassSize,
                    row.TrainingPeriodInMonths,
                    NavalAcademyCourse.SeatsUsed(row),
                    NavalAcademyCourse.SchoolMean(row.TrainingPeriodInMonths, instruction),
                    cohorts)
                {
                    CrewSeats = row.CrewSeats,
                    CrewSeatsInUse = NavalAcademyCourse.CrewSeatsUsed(row),
                    CrewCourseLengthMonths = row.CrewCourseMonths,
                    NextCrewGraduation = NavalAcademyCourse.NextCrewCohort(row)?.GraduationDate,
                    NextCrewGraduationCount = NavalAcademyCourse.NextCrewCohort(row)?.Count ?? 0,
                    // Why one more trainee could not start now; empty when one can.
                    CrewCourseReason = NavalAcademyCourse.CrewRefusal(colony, row, 1) ?? "",
                    FundsReason = Pulsar4X.Factions.FactionSpending.IsBlocked(colony) ? FundsText.PausedFundsNegative : "",
                });
            }
            return new NavalAcademyView(academies, population, NavalAcademyCourse.PeoplePerEnsign(colony));
        }

        // ----- industry / local construction -----

        // The job's current item's inputs the stockpile is short of. Shares IndustryTools.InputShortfalls and
        // the line choice (ColonyAutomation, when someone runs the industry) with the head's chaining, so a one-click queue
        // matches what chaining would do.
        private static IReadOnlyList<MissingInputView> ProjectMissingInputs(
            Entity colony, IndustryAbilityDB industry, CargoStorageDB? storage, FactionInfoDB factionInfo, IndustryJob job)
        {
            var required = IndustryTools.RemainingResourceDemand(job);
            if (required.Count == 0)
                return Array.Empty<MissingInputView>();

            string? LineFor(IConstructableDesign builder, int batches)
            {
                if (!ColonyAutomation.RunsIndustry(colony))
                    return IndustryTools.FastestLineId(industry, builder.IndustryTypeID, Sectors.ZeroGOf(builder));
                var feeder = new IndustryJob(builder);
                feeder.InitialiseJob((ushort)Math.Clamp(batches, 1, ushort.MaxValue), false);
                return ColonyAutomation.LineFor(industry, feeder);
            }

            var views = new List<MissingInputView>();
            foreach (var shortfall in IndustryTools.InputShortfalls(colony, required, storage, job))
            {
                var view = new MissingInputView(
                    shortfall.ResourceId,
                    string.IsNullOrEmpty(shortfall.Item.Name) ? ResolveItemName(factionInfo, shortfall.ResourceId) : shortfall.Item.Name,
                    shortfall.Required, shortfall.InStock, shortfall.Short)
                {
                    Queued = shortfall.Queued,
                    Stored = storage?.GetUnitsStoredByDesign(shortfall.Item, false) ?? 0,
                };
                if (shortfall.Builder is { } builder
                    && LineFor(builder, shortfall.QueueQuantity) is { } lineId)
                {
                    var line = industry.ProductionLines[lineId];
                    view = view with
                    {
                        CanBuild = true,
                        DesignId = builder.UniqueID,
                        LineId = lineId,
                        LineName = string.IsNullOrEmpty(line.Name) ? lineId : line.Name,
                        LineKind = IndustryTools.IsShipyardLine(line) ? IndustryLineKinds.Shipyard
                            : builder.IndustryTypeID == CoreRoles.Id(colony, CoreIdKind.IndustryType, CoreIds.Refining) ? IndustryLineKinds.Refinery
                            : IndustryLineKinds.Factory,
                        QueueQuantity = shortfall.QueueQuantity,
                    };
                }
                view = view with
                {
                    Bottleneck = Bottlenecks.Text(colony, shortfall.Item, view.Name, shortfall.Short, shortfall.InStock, view.LineName),
                };
                views.Add(view);
            }
            return views;
        }

        private static IndustryView? ToIndustryView(IndustryAbilityDB industry, Entity entity, int factionId)
        {
            var game = entity.Manager?.Game;
            if (game == null || !game.Factions.TryGetValue(factionId, out var faction)) return null;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)) return null;

            entity.TryGetDataBlob<CargoStorageDB>(out var storage);
            bool hasInstallationRate = entity.TryGetDataBlob<LocalConstructionDB>(out var localConstruction)
                && localConstruction.PointsPerDay > 0;

            // A deleted ship or component design is left in IndustryDesigns for its jobs under way; it is not offered.
            var sortedDesigns = factionInfo.IndustryDesigns.Values
                .Where(d => d.IsValid && (d is not ShipDesign || factionInfo.ShipDesigns.ContainsKey(d.UniqueID)) && d is not ComponentDesign { IsDeleted: true })
                .OrderBy(d => d.Name)
                .ToList();

            var lines = new List<ProductionLineView>(industry.ProductionLines.Count);
            var efficiency = new ProductionEfficiency(entity, factionInfo);
            // Crew plan phase 5: no industry points are spent while the player's balance is negative.
            string fundsReason = Pulsar4X.Factions.FactionSpending.IsBlocked(entity) ? FundsText.PausedFundsNegative : "";
            // A colony's farms grow food on their own (ColonyNeeds.FarmDays) and take no food job; their lines show the
            // passive farm state instead. The colony-wide figures are read once.
            bool colony = entity.HasDataBlob<ColonyInfoDB>();
            string agriculture = ColonyNeeds.Agriculture(entity);
            string foodId = ColonyNeeds.Good(entity, ColonyNeeds.FoodId);
            factionInfo.IndustryDesigns.TryGetValue(foodId, out var foodDesign);
            double farmPoints = 0, farmGrow = 0;
            long foodStock = 0, foodCap = 0;
            string farmStatus = "";
            bool farmsPaused = false;
            if (colony && industry.ProductionLines.Values.Any(l => l.IndustryTypeRates.ContainsKey(agriculture)))
            {
                farmPoints = ColonyNeeds.FarmPoints(entity);
                farmGrow = ColonyNeeds.FarmGrowPerDay(entity);
                foodStock = ColonyNeeds.NeedStock(entity, ColonyNeeds.FoodId);
                foodCap = ColonyNeeds.FoodCap(entity);
                farmStatus = ColonyNeeds.FarmStatus(entity);
                farmsPaused = ColonyNeeds.FarmsPaused(entity);
            }
            // The same inputs come up in design after design, and the same design on line after line.
            var inputs = new Dictionary<string, (string Name, long Available, bool CanProduce)>();
            var designCosts = new Dictionary<IConstructableDesign, List<IndustryCostItem>>(ReferenceEqualityComparer.Instance);
            foreach (var (lineId, line) in industry.ProductionLines)
            {
                bool farm = colony && line.IndustryTypeRates.ContainsKey(agriculture);
                var jobs = new List<IndustryJobView>(line.Jobs.Count);
                foreach (var job in line.Jobs)
                {
                    var requirements = new List<ResourceRequirement>(job.ResourcesRequiredRemaining.Count);
                    foreach (var (resourceId, amount) in job.ResourcesRequiredRemaining)
                        requirements.Add(new ResourceRequirement(ResolveItemName(factionInfo, resourceId), amount) { ItemId = resourceId });

                    double percent = (1 - (double)job.ProductionPointsLeft / job.ProductionPointsCost) * 100;
                    jobs.Add(new IndustryJobView(
                        job.JobID, job.Name, job.NumberCompleted, job.NumberOrdered, job.Auto,
                        job.Status.ToString(), job.Status == IndustryJobStatus.MissingResources,
                        percent, job.ProductionPointsLeft)
                    {
                        RemainingRequirements = requirements,
                        DesignId = job.Refit == null && job.Recycle == null ? job.ItemGuid : "",
                        WaitReason = job.Refit != null || job.Recycle != null ? ""
                            : factionInfo.IndustryDesigns.TryGetValue(job.ItemGuid, out var made) && CivilianTiers.IsFood(made as ICargoable)
                                ? CivilianTiers.MixBlock(entity, made, job) : job.WaitReason ?? "",
                        MissingInputs = ProjectMissingInputs(entity, industry, storage, factionInfo, job),
                        CrewRequired = factionInfo.IndustryDesigns.TryGetValue(job.ItemGuid, out var jobDesign) && jobDesign is ShipDesign jobShip
                            ? jobShip.CrewReq : 0,
                        CrewWarning = jobDesign is ShipDesign crewed ? JobCrewWarning(entity, crewed) : "",
                        FundsReason = fundsReason,
                        Refit = job.Refit == null ? null : ToRefitJobInfo(entity, factionInfo, factionId, job),
                        Recycle = job.Recycle == null ? null : new RecycleJobInfo(job.Recycle.Kind.ToString(), job.Recycle.ShipEntityId, job.Recycle.DesignId)
                        {
                            Returns = ReturnRows(factionInfo, job.Recycle.Returns),
                            WaitReason = job.WaitReason,
                        },
                    });
                }

                // The line spends its output on the head job's industry type.
                double currentRate = 0;
                if (line.Jobs.Count > 0
                    && factionInfo.IndustryDesigns.TryGetValue(line.Jobs[0].ItemGuid, out var headDesign)
                    && line.IndustryTypeRates.TryGetValue(headDesign.IndustryTypeID, out var rate))
                {
                    currentRate = rate;
                }

                var constructibles = new List<ConstructibleItemView>();
                double lineEnergy = efficiency.EnergyBudget_kWh(lineId);
                foreach (var design in sortedDesigns)
                {
                    if (!IndustryTools.LineAccepts(line, design)) continue;
                    if (farm && design.UniqueID == foodId) continue;

                    if (!designCosts.TryGetValue(design, out var costs))
                    {
                        costs = new List<IndustryCostItem>(design.ResourceCosts.Count);
                        foreach (var (resourceId, perUnit) in design.ResourceCosts)
                        {
                            if (!inputs.TryGetValue(resourceId, out var input))
                            {
                                long available = 0;
                                if (storage != null && TryResolveCargoable(factionInfo, resourceId, out var cargoable))
                                    available = storage.GetUnitsStoredByDesign(cargoable, false);

                                bool canProduce = factionInfo.IndustryDesigns.ContainsKey(resourceId)
                                    || factionInfo.Data.CargoGoods.IsMineral(resourceId);

                                input = (ResolveItemName(factionInfo, resourceId), available, canProduce);
                                inputs[resourceId] = input;
                            }

                            costs.Add(new IndustryCostItem(input.Name, perUnit, input.Available, input.CanProduce) { ItemId = resourceId });
                        }
                        designCosts[design] = costs;
                    }

                    bool isColonyInstallation = design is Pulsar4X.Components.ComponentDesign componentDesign
                        && componentDesign.ComponentMountType.HasFlag(ComponentMountType.PlanetInstallation);
                    string reason = "";
                    if (!isColonyInstallation)
                        reason = "This design is not a colony installation.";
                    else if (!hasInstallationRate)
                        reason = "This colony has no installation points.";

                    bool overSlip = design is ShipDesign ship && SurfaceLimits.OverSlip(entity, line, ship.MassPerUnit);
                    ComponentMountFlags mountFlags = 0;
                    string componentType = "";
                    bool isShipDesign = false;
                    bool isMaterial = false;
                    if (design is Pulsar4X.Components.ComponentDesign component)
                    {
                        mountFlags = (ComponentMountFlags)(int)component.ComponentMountType;
                        componentType = component.ComponentType ?? "";
                    }
                    else if (design is ShipDesign)
                    {
                        isShipDesign = true;
                        componentType = "Ship";
                    }
                    else if (design is ProcessedMaterial)
                    {
                        isMaterial = true;
                        componentType = "Material";
                    }
                    var efficiencyParts = efficiency.Parts(line, design, lineEnergy);
                    constructibles.Add(new ConstructibleItemView(
                        design.UniqueID, design.Name, design.IndustryPointCosts, design.OutputAmount,
                        isColonyInstallation && hasInstallationRate)
                    {
                        Costs = costs,
                        LinePointsPerDay = line.IndustryTypeRates.TryGetValue(design.IndustryTypeID, out var lineRate) ? lineRate : 0,
                        PointFactor = Sectors.PointFactor(line, design),
                        Efficiency = ProductionEfficiency.Total(efficiencyParts),
                        EfficiencyParts = efficiencyParts,
                        ZeroG = Sectors.ZeroGOf(design) ?? "",
                        ZeroGPointsGain = Sectors.ZeroGOf(design) == Sectors.ZeroGBonus ? Sectors.ZeroGPoints - 1 : 0,
                        ZeroGScrapShare = Sectors.ZeroGOf(design) == Sectors.ZeroGBonus && design is ProcessedMaterial { ScrapShare: > 0 } ? Sectors.ZeroGScrap : 1,
                        WaitReason = CivilianTiers.MixBlock(entity, design),
                        AutoInstallReason = reason,
                        Mass = design is ICargoable cargo ? cargo.MassPerUnit : 0,
                        OverSlip = overSlip,
                        SlipReason = design is ShipDesign heavy ? SurfaceLimits.SlipReason(entity, line, heavy.MassPerUnit) : "",
                        CrewRequired = design switch
                        {
                            ShipDesign s => s.CrewReq,
                            Pulsar4X.Components.ComponentDesign c => c.CrewReq,
                            _ => 0,
                        },
                        CrewBerths = design is ShipDesign withBerths ? withBerths.CrewBerths : 0,
                        OfficerSlots = design is ShipDesign withSlots ? withSlots.OfficerSlots : 0,
                        Automated = design is ShipDesign auto && !auto.NeedsCaptain,
                        CrewWarning = design is ShipDesign warned ? string.Join("; ", ShipCrew.DesignCrewWarnings(warned.Components)) : "",
                        MountFlags = mountFlags,
                        ComponentType = componentType,
                        IsShipDesign = isShipDesign,
                        IsMaterial = isMaterial,
                        IsObsolete = ObsoleteDesigns.IsObsolete(design),
                        IsPrefab = DropPods.IsPrefab(design as Pulsar4X.Components.ComponentDesign),
                        TemplateName = design is Pulsar4X.Components.ComponentDesign templated ? templated.TemplateName ?? "" : "",
                        Description = design switch
                        {
                            Pulsar4X.Components.ComponentDesign c => c.Description ?? "",
                            ProcessedMaterial m => m.Description ?? "",
                            _ => "",
                        },
                    });
                }

                bool shipyard = line.IndustryTypeRates.ContainsKey(CoreIds.ShipAssembly);
                long refitPoints = 0;
                var refitShips = new List<RefitShipView>();
                var refitCargo = new List<RefitPartView>();
                var refitJobs = new List<RefitJobView>();
                var refitTargets = new List<RefitTargetView>();
                if (shipyard)
                {
                    CollectRefit(entity, line, lineId, factionId, ref refitPoints, refitShips, refitCargo, refitJobs);
                    foreach (var shipDesign in factionInfo.ShipDesigns.Values
                        .OrderBy(design => design.Name)
                        .ThenBy(design => design.UniqueID))
                        refitTargets.Add(ToRefitTarget(shipDesign));
                }

                string facilityName = "";
                var upgradeTargets = new List<FacilityUpgradeView>();
                bool upgradeQueued = localConstruction != null && FacilityUpgrade.IsQueued(localConstruction, lineId);
                if (FacilityUpgrade.TryFindFacility(entity, lineId, out var facility))
                {
                    facilityName = facility.Design.Name;
                    foreach (var candidate in FacilityUpgrade.Candidates(factionInfo, facility.Design))
                        upgradeTargets.Add(ToUpgradeTarget(entity, lineId, facility.Design, candidate, factionInfo, storage));
                }
                string upgradeReason = "";
                if (upgradeQueued)
                    upgradeReason = FacilityUpgrade.InProgress;
                else if (upgradeTargets.Count == 0)
                    upgradeReason = FacilityUpgrade.NoOtherDesign;

                var hulls = new List<YardHullView>(line.Hulls.Count);
                foreach (var hull in line.Hulls)
                {
                    string designName = factionInfo.IndustryDesigns.TryGetValue(hull.DesignId, out var hullDesign)
                        ? hullDesign.Name
                        : hull.DesignId;
                    string held = LaunchComplexProcessor.HoldReason(entity, hull.Mass, line.Orbital);
                    if (held == LaunchComplexProcessor.OverTonnage && entity.TryGetDataBlob<LaunchComplexDB>(out var spaceport))
                        held = SurfaceLimits.PadReason(entity, hull.Mass, spaceport.Pads.Values.Max(pad => SurfaceLimits.Pad_kg(entity, pad)));
                    hulls.Add(new YardHullView(hull.DesignId, designName, hull.Name, hull.Mass, held));
                }

                PassiveFarmView? farmView = null;
                if (farm)
                {
                    double lineRate = line.IndustryTypeRates[agriculture];
                    // The same points ColonyNeeds.FarmPoints counts for this line; the colony's growth is shared out by them.
                    double linePoints = FarmKinds.LinePoints(entity, line, (int)lineRate, foodDesign);
                    farmView = new PassiveFarmView(
                        foodId, ResolveItemName(factionInfo, foodId), farmsPaused, farmStatus,
                        farmPoints > 0 ? farmGrow * linePoints / farmPoints : 0, linePoints, foodStock, foodCap);
                }

                lines.Add(new ProductionLineView(lineId, line.Name, currentRate)
                {
                    Farm = farmView,
                    Jobs = jobs,
                    Constructibles = constructibles,
                    IsShipyard = shipyard,
                    IsOrbital = line.Orbital,
                    IsZeroG = Sectors.IsZeroGLine(line),
                    RepeatItemName = line.RepeatItemId == null ? ""
                        : factionInfo.IndustryDesigns.TryGetValue(line.RepeatItemId, out var practised) ? practised.Name : line.RepeatItemId,
                    RepeatBonus = RepeatEfficiency.Bonus(line),
                    SlipSize = SurfaceLimits.Slip_kg(entity, line),
                    Hulls = hulls,
                    RefitPointsPerDay = refitPoints,
                    RefitSetupCost = ShipRefitJob.SetupCost,
                    RefitShips = refitShips,
                    RefitCargo = refitCargo,
                    RefitJobs = refitJobs,
                    RefitTargets = refitTargets,
                    FacilityDesignName = facilityName,
                    UpgradeTargets = upgradeTargets,
                    UpgradeInProgress = upgradeQueued,
                    UpgradeReason = upgradeReason,
                });
            }

            var pads = new List<LaunchPadStateView>();
            if (entity.TryGetDataBlob<LaunchComplexDB>(out var launch))
            {
                var nextLaunches = LaunchComplexProcessor.NextLaunches(entity);
                foreach (var (padKey, pad) in launch.Pads)
                {
                    bool due = nextLaunches.TryGetValue(padKey, out var next);
                    ShipDesign? padDesign = pad.ShipDesignId != null && factionInfo.ShipDesigns.TryGetValue(pad.ShipDesignId, out var onPad)
                        ? onPad : null;
                    int required = padDesign?.CrewReq ?? 0;
                    int board = padDesign != null ? PadCrew(entity, padDesign).board : 0;
                    pads.Add(new LaunchPadStateView((long)SurfaceLimits.Pad_kg(entity, pad), pad.ShipDesignId == null)
                    {
                        ReachesOrbit = SurfaceLimits.Reaches(entity, pad.RatedDv_mps),
                        Id = padKey,
                        LaunchFuelId = pad.LaunchFuel,
                        LaunchFuel = LaunchComplexProcessor.FuelName(entity, pad.LaunchFuel),
                        NextLaunch = due ? next.At : null,
                        NextShipName = due ? next.Ship : "",
                        ShipName = pad.ShipName ?? "",
                        ShipDesignName = padDesign?.Name ?? "",
                        ShipMass = (long)pad.ShipMass,
                        Reason = LaunchComplexProcessor.PadHoldReason(entity, pad),
                        CrewRequired = required,
                        CrewToBoard = board,
                        CrewShort = board < required,
                        CrewWarning = board < required ? $"Launches with {board}/{required} crew; train crew at an academy" : "",
                        FundsReason = Pulsar4X.Factions.FactionSpending.IsBlocked(entity) ? FundsText.PausedFundsNegative : "",
                    });
                }
            }

            var (headId, headName) = IndustryHead(entity, factionId);
            var headPortrait = Portrait(entity.Manager, headId, PortraitRoles.IndustryHead, entity.FactionOwnerID);
            bool owner = entity.FactionOwnerID == factionId && entity.HasDataBlob<ColonyInfoDB>();
            return new IndustryView(lines)
            {
                RecycleShips = owner ? RecycleShipCandidates(entity, factionInfo) : Array.Empty<RecycleCandidateView>(),
                RecycleItems = owner ? RecycleItemCandidates(entity, factionInfo) : Array.Empty<RecycleCandidateView>(),
                QueuedOutput = owner ? IndustryTools.QueuedSupply(entity, factionInfo) : new Dictionary<string, long>(),
                Pads = pads,
                RecentLaunchPads = entity.TryGetDataBlob<LaunchComplexDB>(out var launchRecord) ? launchRecord.RecentLaunchPads.ToArray() : Array.Empty<string>(),
                Launches = entity.TryGetDataBlob<LaunchComplexDB>(out var launchCount) ? launchCount.Launches : 0,
                LaunchLimit = LaunchLimitOf(entity),
                SpaceportFuel = owner ? SpaceportFuelOf(entity) : null,
                IndustryHeadId = headId,
                IndustryHeadName = headName,
                IndustryHeadPortraitSeed = headPortrait.seed,
                IndustryHeadPortraitRole = headPortrait.role,
                IndustryHeadPortraitSpecies = headPortrait.species,
            };
        }

        /// <summary>ADA-352: the colony Spaceport's launch fuel and what it burns to and from low orbit; null with no Spaceport on the ground.</summary>
        static SpaceportFuelView? SpaceportFuelOf(Entity colony)
        {
            if (Pulsar4X.Storage.SurfaceLaunch.SurfaceBodyOf(colony) is not { } body
                || !colony.TryGetDataBlob<CargoStorageDB>(out var store) || store.TransferBays == null)
                return null;
            var (up, down) = Pulsar4X.Storage.SpaceportFuel.LowOrbitDv_mps(body);
            var options = new List<SpaceportFuelOption>();
            foreach (var id in LaunchComplexAtb.AllowedLaunchFuels)
            {
                double optionVe = Pulsar4X.Storage.SpaceportFuel.ExhaustVelocity_mps(colony, id);
                options.Add(new SpaceportFuelOption(id, LaunchComplexProcessor.FuelName(colony, id), optionVe,
                    Pulsar4X.Storage.SpaceportFuel.FuelPerKg(up, optionVe))
                    { Available_kg = Pulsar4X.Storage.SpaceportFuel.Available_kg(colony, id) });
            }
            string fuel = Pulsar4X.Storage.SpaceportFuel.FuelIdOf(colony);
            double ve = Pulsar4X.Storage.SpaceportFuel.ExhaustVelocity_mps(colony, fuel);
            return new SpaceportFuelView(fuel, LaunchComplexProcessor.FuelName(colony, fuel), options)
            {
                ExhaustVelocity_mps = ve,
                UpDv_mps = up,
                DownDv_mps = down,
                UpKgPerKg = Pulsar4X.Storage.SpaceportFuel.FuelPerKg(up, ve),
                DownKgPerKg = Pulsar4X.Storage.SpaceportFuel.FuelPerKg(down, ve),
                Aerobraking = Pulsar4X.Storage.SurfaceLaunch.HasAtmosphere(body),
                Available_kg = Pulsar4X.Storage.SpaceportFuel.Available_kg(colony, fuel),
            };
        }

        /// <summary>Crew a launch of this design would board from the colony now: min(required, berths, pool).</summary>
        static (int board, int capacity) PadCrew(Entity colony, ShipDesign design)
        {
            int capacity = Math.Min(design.CrewReq, design.CrewBerths);
            return (ShipCrew.Available(colony, capacity), capacity);
        }

        static string JobCrewWarning(Entity colony, ShipDesign design)
        {
            if (design.CrewReq <= 0)
                return "";
            int board = PadCrew(colony, design).board;
            return board < design.CrewReq ? $"Pool {board} of {design.CrewReq} crew; the ship will launch under-crewed" : "";
        }

        static FacilityUpgradeView ToUpgradeTarget(
            Entity colony, string lineId, ComponentDesign current, ComponentDesign design, FactionInfoDB factionInfo, CargoStorageDB? storage)
        {
            bool crate = LocalConstructionJob.IsCrate(design);
            var free = crate ? FacilityUpgrade.FreeCrate(colony, design) : null;
            long points = crate
                ? LocalConstructionJob.MountCost(free?.MassPerUnit ?? design.MassPerUnit)
                : design.IndustryPointCosts;

            var costs = new List<IndustryCostItem>();
            if (!crate)
            {
                foreach (var (resourceId, amount) in design.ResourceCosts)
                {
                    long available = 0;
                    if (storage != null && TryResolveCargoable(factionInfo, resourceId, out var cargoable))
                        available = storage.GetUnitsStoredByDesign(cargoable, false);
                    bool canProduce = factionInfo.IndustryDesigns.ContainsKey(resourceId)
                        || factionInfo.Data.CargoGoods.IsMineral(resourceId);
                    costs.Add(new IndustryCostItem(ResolveItemName(factionInfo, resourceId), amount, available, canProduce) { ItemId = resourceId });
                }
            }

            return new FacilityUpgradeView(design.UniqueID, design.Name, crate ? "Mount" : "Assemble", points)
            {
                Costs = costs,
                Reason = FacilityUpgrade.Rejection(colony, lineId, design, free) ?? "",
                IsObsolete = design.IsObsolete,
                Changes = DesignChanges(factionInfo, current, design),
            };
        }

        /// <summary>
        /// The per-unit stats where two component designs differ: size and build cost, crew, industry rates,
        /// recipe, and the template's numeric display values (whose better direction is not known).
        /// </summary>
        static List<DesignStatChange> DesignChanges(FactionInfoDB factionInfo, ComponentDesign current, ComponentDesign design)
        {
            var changes = new List<DesignStatChange>();
            void Add(string name, double oldValue, double newValue, string unit, int betterDirection)
            {
                if (oldValue != newValue)
                    changes.Add(new DesignStatChange(name, oldValue, newValue, unit, betterDirection));
            }

            Add("Mass", current.MassPerUnit, design.MassPerUnit, "kg", -1);
            Add("Volume", current.VolumePerUnit, design.VolumePerUnit, "m³", -1);
            Add("Build points", current.IndustryPointCosts, design.IndustryPointCosts, "", -1);
            Add("Build energy", current.EnergyCost, design.EnergyCost, "kWh", -1);
            Add("Crew", current.CrewReq, design.CrewReq, "", -1);

            current.TryGetAttribute<IndustryAtb>(out var oldIndustry);
            design.TryGetAttribute<IndustryAtb>(out var newIndustry);
            var oldRates = oldIndustry?.IndustryPoints ?? new Dictionary<string, int>();
            var newRates = newIndustry?.IndustryPoints ?? new Dictionary<string, int>();
            foreach (var type in oldRates.Keys.Union(newRates.Keys).OrderBy(id => id, StringComparer.Ordinal))
            {
                string name = factionInfo.Data.GetName(type);
                Add((name.Length > 0 ? name : type) + " rate", oldRates.GetValueOrDefault(type), newRates.GetValueOrDefault(type), "/day", 1);
            }

            foreach (var resourceId in current.ResourceCosts.Keys.Union(design.ResourceCosts.Keys).OrderBy(id => id, StringComparer.Ordinal))
                Add(ResolveItemName(factionInfo, resourceId), current.ResourceCosts.GetValueOrDefault(resourceId), design.ResourceCosts.GetValueOrDefault(resourceId), "", -1);

            ComponentTemplateBlueprint? template = null;
            if (!string.IsNullOrEmpty(design.TemplateID)
                && !factionInfo.Data.ComponentTemplates.TryGetValue(design.TemplateID, out template))
                factionInfo.Data.LockedComponentTemplates.TryGetValue(design.TemplateID, out template);
            foreach (var stat in current.DisplayProperties.Keys.Union(design.DisplayProperties.Keys).OrderBy(n => n, StringComparer.Ordinal))
            {
                string unit = template?.Properties?.FirstOrDefault(p => p.Name == stat)?.Units ?? "";
                Add(stat, current.DisplayProperties.GetValueOrDefault(stat), design.DisplayProperties.GetValueOrDefault(stat), unit, 0);
            }
            return changes;
        }

        static void CollectRefit(
            Entity yard, IndustryAbilityDB.ProductionLine line, string lineId, int factionId,
            ref long refitPoints, List<RefitShipView> ships, List<RefitPartView> cargo, List<RefitJobView> jobs)
        {
            yard.TryGetDataBlob<LocalConstructionDB>(out var construction);
            refitPoints = construction?.RefitPointsPerDay ?? 0;
            if (yard.Manager == null)
                return;

            var reserved = new HashSet<int>();
            foreach (var (_, queued) in ShipRefitJob.JobsOf(yard))
            {
                foreach (var part in queued.Refit!.Remove)
                    reserved.Add(part.ID);
                foreach (var part in queued.Refit.Mount)
                    reserved.Add(part.ID);
            }

            var found = new List<Entity>();
            foreach (var ship in yard.Manager.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            {
                if (ship.FactionOwnerID != yard.FactionOwnerID)
                    continue;
                if (ShipRefitJob.TryFind(ship, out _, out _))
                    continue;
                if (!LocalConstructionProcessor.InTransferRange(yard, ship))
                    continue;
                found.Add(ship);
            }
            found.Sort((a, b) =>
            {
                int byName = string.Compare(a.GetName(factionId), b.GetName(factionId), StringComparison.Ordinal);
                return byName != 0 ? byName : a.Id.CompareTo(b.Id);
            });

            foreach (var ship in found)
            {
                long mass = ShipRefitJob.ShipMass(ship);
                bool over = SurfaceLimits.OverSlip(yard, line, mass);
                var parts = new List<RefitPartView>();
                if (ship.TryGetDataBlob<ComponentInstancesDB>(out var components))
                {
                    foreach (var part in components.AllComponents.Values)
                    {
                        if (!ShipRefitJob.IsShipPart(part.Design) || reserved.Contains(part.ID))
                            continue;
                        parts.Add(new RefitPartView(
                            part.ID, part.Name, part.MassPerUnit, ShipRefitJob.PartCost(part.MassPerUnit))
                        {
                            DesignId = part.Design.UniqueID,
                        });
                    }
                }
                parts.Sort(CompareRefitParts);
                ships.Add(new RefitShipView(ship.Id, ship.GetName(factionId), mass, over)
                {
                    SlipReason = over ? ShipRefitJob.OverSlip + " " + SurfaceLimits.SlipReason(yard, line, mass) : "",
                    Parts = parts,
                });
            }

            if (yard.TryGetDataBlob<CargoStorageDB>(out var storage))
            {
                foreach (var pair in storage.TypeStores)
                {
                    foreach (var cargoable in pair.Value.GetCargoables().Values)
                    {
                        if (cargoable is not ComponentInstance instance)
                            continue;
                        if (!ShipRefitJob.IsShipPart(instance.Design) || reserved.Contains(instance.ID))
                            continue;
                        cargo.Add(new RefitPartView(
                            instance.ID, instance.Name, instance.MassPerUnit, ShipRefitJob.PartCost(instance.MassPerUnit))
                        {
                            DesignId = instance.Design.UniqueID,
                        });
                    }
                }
            }
            cargo.Sort(CompareRefitParts);
        }

        static RefitTargetView ToRefitTarget(ShipDesign design)
        {
            var counts = new Dictionary<string, (string Name, int Count, long Cost)>();
            var order = new List<string>();
            if (design.Components != null)
            {
                foreach (var (part, count) in design.Components)
                {
                    if (part == null || count <= 0)
                        continue;
                    if (!counts.TryGetValue(part.UniqueID, out var row))
                    {
                        order.Add(part.UniqueID);
                        row = (part.Name, 0, ShipRefitJob.PartCost(part.MassPerUnit));
                    }
                    counts[part.UniqueID] = (row.Name, row.Count + count, row.Cost);
                }
            }

            var parts = new List<RefitTargetPartView>(order.Count);
            foreach (var id in order)
            {
                var row = counts[id];
                parts.Add(new RefitTargetPartView(id, row.Name, row.Count) { Cost = row.Cost });
            }
            return new RefitTargetView(design.UniqueID, design.Name) { Parts = parts, IsObsolete = design.IsObsolete };
        }

        static int CompareRefitParts(RefitPartView a, RefitPartView b)
        {
            int byName = string.Compare(a.Name, b.Name, StringComparison.Ordinal);
            return byName != 0 ? byName : a.ComponentId.CompareTo(b.ComponentId);
        }

        static ShipRefitView? ToShipRefitView(Entity ship, int factionId)
        {
            if (!ShipRefitJob.TryFind(ship, out var yard, out var job))
                return null;
            var refit = job.Refit!;
            long cost = job.ProductionPointsCost;
            long done = cost - job.ProductionPointsLeft;
            return new ShipRefitView(yard.GetName(factionId), cost, done, cost <= 0 ? 0 : (double)done / cost)
            {
                Removing = refit.Remove.Select(part => part.Name).ToList(),
                Mounting = refit.Mount.Select(part => part.Name)
                    .Concat(LocalConstructionProcessor.WaitingDesignNames(yard, refit)).ToList(),
            };
        }

        static RefitJobInfo ToRefitJobInfo(Entity yard, FactionInfoDB factionInfo, int factionId, IndustryJob job)
        {
            var refit = job.Refit!;
            string shipName = refit.ShipEntityId.ToString();
            string fromDesign = "";
            if (yard.Manager != null && yard.Manager.TryGetEntityById(refit.ShipEntityId, out var ship))
            {
                shipName = ship.GetName(factionId);
                if (ship.TryGetDataBlob<ShipInfoDB>(out var info))
                    fromDesign = info.Design.Name;
            }
            string toDesign = !string.IsNullOrEmpty(refit.TargetDesignId)
                && factionInfo.ShipDesigns.TryGetValue(refit.TargetDesignId, out var target) ? target.Name : "";
            long perDay = yard.TryGetDataBlob<LocalConstructionDB>(out var construction) ? construction.RefitPointsPerDay : 0;
            return new RefitJobInfo(refit.ShipEntityId, shipName, fromDesign, toDesign)
            {
                Removing = refit.Remove.Select(part => part.Name).ToList(),
                Mounting = refit.Mount.Select(part => part.Name)
                    .Concat(LocalConstructionProcessor.WaitingDesignNames(yard, refit)).ToList(),
                WaitingFor = LocalConstructionProcessor.WaitingDesignNames(yard, refit),
                WaitReason = job.WaitReason,
                PointsPerDay = perDay,
            };
        }

        private static ConstructionView? ToConstructionView(LocalConstructionDB construction, Entity entity, int factionId)
        {
            var game = entity.Manager?.Game;
            if (game == null || !game.Factions.TryGetValue(factionId, out var faction)) return null;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)) return null;

            entity.TryGetDataBlob<CargoStorageDB>(out var storage);

            bool isShip = !entity.HasDataBlob<ColonyInfoDB>();
            bool isStation = Stations.IsStation(entity);
            var colonies = isShip && construction.PointsPerDay > 0
                ? LocalConstructionProcessor.ColoniesInRange(entity)
                : new List<Entity>();

            var queue = new List<ConstructionJobView>(construction.BuildQueue.Count);
            foreach (var job in construction.BuildQueue)
            {
                string targetName = "";
                var site = entity;
                var shortOf = isStation && job.TargetEntityId == 0 ? Missing(job.ResourcesRemaining) : new List<string>();
                if (job.TargetEntityId != 0
                    && entity.Manager != null
                    && entity.Manager.TryGetEntityById(job.TargetEntityId, out var target))
                {
                    targetName = target.GetName(factionId);
                    site = target;
                }

                queue.Add(new ConstructionJobView(
                    job.Design.Name, job.Kind, job.PointCost, job.PointsAccumulated, job.CurrentItemProgress)
                {
                    TargetName = targetName,
                    WaitReason = shortOf.Count > 0 ? "Needs " + string.Join(", ", shortOf) : OrbitalAtb.LiftWait(job, site),
                    DesignId = job.Design.UniqueID,
                    ComponentId = job.Instance?.ID,
                });
            }

            List<string> Missing(IEnumerable<KeyValuePair<string, long>> costs)
            {
                var missing = new List<string>();
                foreach (var (resourceId, amount) in costs)
                {
                    if (amount <= 0)
                        continue;
                    long available = 0;
                    if (storage != null && TryResolveCargoable(factionInfo, resourceId, out var cargoable))
                        available = storage.GetUnitsStoredByDesign(cargoable, false);
                    if (available < amount)
                        missing.Add(ResolveItemName(factionInfo, resourceId));
                }
                return missing;
            }

            var crates = new List<ConstructionCrateView>();
            var ownParts = new List<ConstructionCrateView>();
            if (storage != null)
            {
                foreach (var pair in storage.TypeStores)
                {
                    foreach (var cargoable in pair.Value.GetCargoables().Values)
                    {
                        if (cargoable is not ComponentInstance instance)
                            continue;
                        if (isStation && Stations.InPlaceRefusal(instance.Design) == null)
                            ownParts.Add(new ConstructionCrateView(instance.ID, instance.Design.UniqueID, instance.Name,
                                LocalConstructionJob.MountCost(instance.MassPerUnit)));
                        if (!LocalConstructionJob.IsCrate(instance.Design))
                            continue;
                        crates.Add(new ConstructionCrateView(
                            instance.ID, instance.Design.UniqueID, instance.Name,
                            LocalConstructionJob.MountCost(instance.MassPerUnit),
                            isShip ? null : GeoSurveyLevels.InstallRefusal(instance.Design, entity)));
                    }
                }
            }
            static int ByName(ConstructionCrateView a, ConstructionCrateView b)
            {
                int byName = string.Compare(a.Name, b.Name, StringComparison.Ordinal);
                return byName != 0 ? byName : a.ComponentId.CompareTo(b.ComponentId);
            }
            crates.Sort(ByName);
            ownParts.Sort(ByName);

            var sites = new List<ConstructionSiteView>();
            var ownDesigns = new List<ConstructionSiteView>();
            foreach (var design in factionInfo.ComponentDesigns.Values.OrderBy(d => d.Name))
            {
                if (!design.IsValid || design.IsDeleted || LocalConstructionJob.ResearchRefusal(factionInfo, design) != null)
                    continue;
                if (isStation && Stations.InPlaceRefusal(design) == null)
                    ownDesigns.Add(new ConstructionSiteView(design.UniqueID, design.Name, Math.Max(1, design.IndustryPointCosts))
                    {
                        MissingResources = Missing(Stations.InPlaceJob(factionInfo, design, null).ResourcesRemaining),
                        IsObsolete = design.IsObsolete,
                    });
                if (!LocalConstructionJob.IsSiteOnly(design))
                    continue;

                var missing = Missing(design.ResourceCosts);
                if (!isShip && OrbitalAtb.LiftFuel(design, entity) is { Kg: > 0 } lift && SpaceportFuel.Available_kg(entity, lift.FuelId) < lift.Kg)
                    missing.Add(ResolveItemName(factionInfo, lift.FuelId));

                sites.Add(new ConstructionSiteView(design.UniqueID, design.Name, design.IndustryPointCosts)
                {
                    MissingResources = missing,
                    Refusal = isShip ? null : GeoSurveyLevels.InstallRefusal(design, entity),
                    IsObsolete = design.IsObsolete,
                });
            }

            var madeToOrder = new List<ConstructionOrderView>();
            if (!isShip && entity.TryGetDataBlob<IndustryAbilityDB>(out var industry) && ColonyAutomation.RunsIndustry(entity))
            {
                var inStock = crates.Select(c => c.DesignId).ToHashSet();
                foreach (var design in factionInfo.ComponentDesigns.Values.OrderBy(d => d.Name))
                {
                    if (!design.IsValid || design.IsObsolete || !LocalConstructionJob.IsCrate(design) || inStock.Contains(design.UniqueID)
                        || !factionInfo.IndustryDesigns.ContainsKey(design.UniqueID)
                        || IndustryTools.FastestLineId(industry, design.IndustryTypeID) == null)
                        continue;
                    int onTheWay = industry.ProductionLines.Values.SelectMany(l => l.Jobs)
                        .Where(j => j.InstallOn != null && j.ItemGuid == design.UniqueID).Sum(j => j.NumberOrdered - j.NumberCompleted);
                    madeToOrder.Add(new ConstructionOrderView(design.UniqueID, design.Name, LocalConstructionJob.MountCost(design.MassPerUnit),
                        onTheWay, GeoSurveyLevels.InstallRefusal(design, entity)));
                }
            }

            return new ConstructionView(construction.PointsPerDay)
            {
                BuildQueue = queue,
                Crates = crates,
                MadeToOrder = madeToOrder,
                SiteDesigns = sites,
                IsShip = isShip,
                IsStation = isStation,
                OwnParts = ownParts,
                OwnDesigns = ownDesigns,
                ColoniesInRange = colonies.Select(colony => new ConstructionColonyView(colony.Id, colony.GetName(factionId))).ToList(),
                ColoniesBlocked = isShip && construction.PointsPerDay > 0
                    ? LocalConstructionProcessor.ColoniesBlocked(entity).Select(b => new ConstructionColonyView(b.Colony.Id, b.Colony.GetName(factionId), b.Reason)).ToList()
                    : Array.Empty<ConstructionColonyView>(),
                EffectivePointsPerDay = isStation ? (long)Math.Floor(construction.PointsPerDay * ShipCrew.WorkRate(entity) + 1e-9)
                    : isShip ? construction.PointsPerDay
                    : (long)Math.Floor(construction.PointsPerDay * LocalConstructionProcessor.ColonyRate(entity) + 1e-9),
                RateNote = isShip ? null : LocalConstructionProcessor.ColonyRateNote(entity),
            };
        }

        private static SurfaceLinkView ToSurfaceLinkView(SurfaceLinkDB link, Entity station, int factionId)
        {
            var goods = new List<SurfaceLinkGoodView>();
            var colony = SurfaceLink.ColonyOf(station);
            var ground = colony != null && colony.TryGetDataBlob<CargoStorageDB>(out var store) ? store : null;
            if (station.TryGetDataBlob<CargoStorageDB>(out var hold))
            {
                var wanted = SurfaceLink.Wanted(station);
                var ids = new HashSet<string>(wanted.Keys.Concat(link.Products), StringComparer.Ordinal);
                if (station.TryGetDataBlob<ColonyStockRulesDB>(out var rules))
                    ids.UnionWith(rules.Rules.Keys);
                foreach (var cargo in hold.TypeStores.Values.SelectMany(s => s.GetCargoables().Values))
                    ids.Add(cargo is ComponentInstance part ? part.Design.UniqueID : cargo.UniqueID);
                foreach (var id in ids)
                {
                    if (StockRules.Item(station, id) is not { } item)
                        continue;
                    var rule = StockRules.Get(station, id);
                    goods.Add(new SurfaceLinkGoodView(id, item.Name, hold.GetUnitsStoredByDesign(item, false), wanted.GetValueOrDefault(id),
                        ground?.GetUnitsStoredByDesign(item, false) ?? 0, rule?.Min, rule?.Max, link.Products.Contains(id)));
                }
            }
            var view = new SurfaceLinkView(link.Enabled) { Goods = goods.OrderBy(g => g.Name, StringComparer.Ordinal).ToList() };
            if (colony == null || ground == null)
                return view;

            // The tally rolls over on the link's own pass, so a day with none (the link is off, or it is too early) reads as empty.
            var today = station.StarSysDateTime.Date;
            SurfaceLinkDayView Day(DateTime day) => (link.Day == day ? link.Today : link.Day == day.AddDays(1) ? link.Yesterday : null) is { } tally
                ? new SurfaceLinkDayView(tally.Lifted_kg, tally.Landed_kg, tally.Fuel_kg) : new SurfaceLinkDayView(0, 0, 0);
            var terms = SurfaceLink.TermsOf(station, colony);
            return view with
            {
                ColonyId = colony.Id,
                ColonyName = colony.GetName(factionId),
                UpRate_kgs = terms.UpRate_kgs,
                DownRate_kgs = terms.DownRate_kgs,
                FuelName = LaunchComplexProcessor.FuelName(colony, terms.FuelId),
                FuelAvailable_kg = SpaceportFuel.Available_kg(colony, terms.FuelId),
                UpFuelPerKg = terms.UpFuelPerKg,
                DownFuelPerKg = terms.DownFuelPerKg,
                UpBlocker = SurfaceLink.LiftBlocker(station, colony),
                DownBlocker = SurfaceLink.LandBlocker(station, colony),
                Today = Day(today),
                Yesterday = Day(today.AddDays(-1)),
            };
        }

        /// <summary>Resolves an industry resource id (cargo good or component design) to a display name.</summary>
        private static IReadOnlyList<ResourceRequirement> ReturnRows(FactionInfoDB info, IReadOnlyDictionary<string, long> returns)
            => returns.Select(r => new ResourceRequirement(ResolveItemName(info, r.Key), r.Value)).ToList();

        // This faction's ships in transfer range of the colony, with why each cannot be scrapped here.
        private static IReadOnlyList<RecycleCandidateView> RecycleShipCandidates(Entity colony, FactionInfoDB info)
        {
            if (colony.Manager == null)
                return Array.Empty<RecycleCandidateView>();
            string? line = Recycling.ShipyardLine(colony);
            var rows = new List<RecycleCandidateView>();
            foreach (var ship in colony.Manager.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            {
                if (ship.FactionOwnerID != colony.FactionOwnerID || !LocalConstructionProcessor.InTransferRange(colony, ship))
                    continue;
                if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                var design = shipInfoDB.Design;
                if (design == null)
                    continue;
                rows.Add(new RecycleCandidateView("Ship", ship.Id, design.UniqueID, ship.GetName(colony.FactionOwnerID), 1, line)
                {
                    Returns = ReturnRows(info, Recycling.ReturnsOf(info, design)),
                    PointCost = Recycling.PointsOf(design),
                    Refusal = line == null ? Recycling.NoShipyard : Recycling.ShipRejection(colony, line, ship) ?? "",
                });
            }
            return rows.OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.ShipEntityId).ToList();
        }

        // Component and installation designs in the colony's warehouse, with the line that would recycle them.
        private static IReadOnlyList<RecycleCandidateView> RecycleItemCandidates(Entity colony, FactionInfoDB info)
        {
            if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return Array.Empty<RecycleCandidateView>();
            var designs = new Dictionary<string, Pulsar4X.Components.ComponentDesign>();
            foreach (var store in storage.TypeStores.Values)
            {
                foreach (var cargo in store.Cargoables.Values)
                {
                    var design = cargo as Pulsar4X.Components.ComponentDesign
                        ?? (cargo as Pulsar4X.Components.ComponentInstance)?.Design;
                    if (design != null && info.ComponentDesigns.ContainsKey(design.UniqueID))
                        designs[design.UniqueID] = design;
                }
            }
            var rows = new List<RecycleCandidateView>();
            foreach (var design in designs.Values)
            {
                long available = Recycling.Available(colony, storage, design);
                if (available <= 0)
                    continue;
                string? line = Recycling.LineFor(colony, design);
                rows.Add(new RecycleCandidateView("Component", -1, design.UniqueID, design.Name, available, line)
                {
                    Returns = ReturnRows(info, Recycling.ReturnsOf(info, design)),
                    PointCost = Recycling.PointsOf(design),
                    Refusal = line == null ? Recycling.NotThisLine : Recycling.ComponentRejection(colony, line, design.UniqueID, 1) ?? "",
                });
            }
            return rows.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
        }

        private static string ResolveItemName(FactionInfoDB factionInfo, string resourceId)
        {
            if (factionInfo.ComponentDesigns.TryGetValue(resourceId, out var design)) return design.Name;
            string name = factionInfo.Data.GetName(resourceId);
            return name.Length > 0 ? name : resourceId;
        }

        private static bool TryResolveCargoable(FactionInfoDB factionInfo, string resourceId, out ICargoable cargoable)
        {
            if (factionInfo.Data.CargoGoods.GetAny(resourceId) is { } good)
            {
                cargoable = good;
                return true;
            }
            if (factionInfo.ComponentDesigns.TryGetValue(resourceId, out var design))
            {
                cargoable = design;
                return true;
            }
            cargoable = null!;
            return false;
        }

        private static ResearcherView ToResearcherView(ResearcherDB r, Entity lab, int factionId)
        {
            string templateName = "", description = "";
            if (r.Design is Pulsar4X.Components.ComponentDesign design)
            {
                templateName = design.TemplateName;
                description = design.Description;
            }

            string locationName = "";
            if (lab.Manager != null && lab.Manager.TryGetEntityById(r.LocationId, out var location))
                locationName = location.GetName(factionId);

            string? scientistName = null;
            var scientistPortrait = (seed: 0, role: "", species: "");
            if (r.ScientistId >= 0 && lab.Manager != null
                && lab.Manager.TryGetGlobalEntityById(r.ScientistId, out var scientist))
            {
                scientistName = scientist.GetName(factionId);
                scientistPortrait = (Pulsar4X.People.Portraits.SeedOf(scientist), Pulsar4X.People.Portraits.RoleOf(scientist),
                    Pulsar4X.People.Portraits.PackFor(scientist, lab.FactionOwnerID));
            }

            // The lab's points with its percentage bonuses, which DoResearch applies as doubles after the int
            // modifiers (funding), each compounding on the value before it.
            var points = ToModifiedValue(r.PointsPerDay);
            var pointModifiers = new List<ValueModifier>(points.Modifiers);
            double pointsValue = points.Value;
            foreach (var (bonusName, bonus) in r.PointBonuses)
            {
                pointModifiers.Add(new ValueModifier(bonusName, pointsValue * bonus));
                pointsValue += pointsValue * bonus;
            }

            return new ResearcherView(
                r.Design.Name,
                templateName,
                description,
                r.LocationId,
                locationName,
                r.ScientistId >= 0 ? r.ScientistId : null,
                scientistName,
                ToModifiedValue(r.CostPerDay),
                new ModifiedValue(pointsValue, points.BaseValue, pointModifiers),
                r.FundingLevel,
                new List<string>(r.TechQueue))
            {
                ScientistPortraitSeed = scientistPortrait.seed,
                ScientistPortraitRole = scientistPortrait.role,
                ScientistPortraitSpecies = scientistPortrait.species,
                DaysInMonth = Pulsar4X.Factions.FactionSpending.DaysInMonth(lab.StarSysDateTime),
                CostPerMonth = r.CostPerDay.GetValue() * Pulsar4X.Factions.FactionSpending.DaysInMonth(lab.StarSysDateTime),
                NextPayday = Pulsar4X.Factions.FactionSpending.NextPayday(lab.StarSysDateTime),
            };
        }

        private static ModifiedValue ToModifiedValue<T>(ModifiableValue<T> value) where T : IConvertible
        {
            var modifiers = new List<ValueModifier>();
            foreach (var modifier in value.GetModifiers())
                modifiers.Add(new ValueModifier(modifier.Name,
                    Convert.ToDouble(modifier.After) - Convert.ToDouble(modifier.Before)));

            return new ModifiedValue(Convert.ToDouble(value.GetValue()), Convert.ToDouble(value.BaseValue), modifiers);
        }

        // ----- research -----

        /// <summary>The faction's research state: tech categories, every unlocked tech with progress
        /// and researchability, and the faction's scientists (for assignment UIs).</summary>
        /// <summary>
        /// SM snapshots only: one overview per real faction (not the GameMaster or the neutral pseudo-faction), by faction id.
        /// Built from the same projections a faction's own session gets, so nothing here is a new view of the data. Read-only.
        /// </summary>
        public IReadOnlyList<FactionOverview> ProjectFactionOverviews(int maxLedgerRows)
        {
            var list = new List<FactionOverview>();
            foreach (var id in _game.Factions.Keys.OrderBy(k => k))
            {
                if (id == _game.GameMasterFaction.Id || id == Game.NeutralFactionId) continue;
                var faction = ProjectFaction(id, maxLedgerRows, out int ledgerRows);
                if (faction == null) continue;
                if (!_game.Factions[id].TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                list.Add(new FactionOverview(id, faction)
                {
                    IsNpc = !_game.IsHumanFaction(id),
                    LedgerRows = ledgerRows,
                    Research = ProjectResearch(id),
                    Labs = ProjectLabs(id),
                    ComponentDesigns = ProjectComponentDesigns(id),
                    ShipDesigns = ProjectShipDesigns(info),
                });
            }
            return list;
        }

        private IReadOnlyList<ResearcherView> ProjectLabs(int factionId)
        {
            var labs = new List<ResearcherView>();
            foreach (var system in _game.Systems)
                foreach (var lab in system.GetAllEntitiesWithDataBlob<ResearcherDB>())
                    if (lab.FactionOwnerID == factionId)
                        labs.Add(ToResearcherView(lab.TryGetDataBlob<ResearcherDB>(out var researcherDB) ? researcherDB : throw new KeyNotFoundException(nameof(ResearcherDB)), lab, factionId));
            return labs.OrderBy(l => l.LocationName, StringComparer.Ordinal).ThenBy(l => l.DesignName, StringComparer.Ordinal).ToList();
        }

        private static IReadOnlyList<ShipDesignSummary> ProjectShipDesigns(FactionInfoDB info)
        {
            var list = new List<ShipDesignSummary>(info.ShipDesigns.Count);
            foreach (var d in info.ShipDesigns.Values.OrderBy(d => d.Name, StringComparer.Ordinal).ThenBy(d => d.UniqueID, StringComparer.Ordinal))
                list.Add(new ShipDesignSummary(d.UniqueID, d.Name, d.DesignVersion, d.IsObsolete, d.IsValid, d.MassPerUnit, d.CreditCost, d.CrewReq)
                {
                    Parts = ToRefitTarget(d).Parts,
                });
            return list;
        }

        public ResearchSnapshot? ProjectResearch(int factionId)
        {
            if (!_game.Factions.TryGetValue(factionId, out var faction)) return null;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) return null;
            var data = info.Data;

            // Only categories that hold a tech, plus Designs: the same list the scientist roll uses.
            var categories = Pulsar4X.People.CommanderFactory.TechCategoryRollWeights(_game)
                .Select(w => _game.TechCategories[w.Id])
                .Select(c => new TechCategorySnapshot(c.UniqueID, c.Name))
                .OrderBy(c => c.Name)
                .ToList();

            // The project of a design marked obsolete before it was finished is not offered (ObsoleteDesigns.ClosesResearch).
            var open = data.Techs.Values.Where(t => !ObsoleteDesigns.ClosesResearch(t)).ToList();
            var techs = new List<TechSnapshot>(open.Count);
            foreach (var tech in open)
            {
                var unlocks = new List<string>();
                if (tech.Unlocks.TryGetValue(tech.Level + 1, out var unlockIds))
                    foreach (var unlockId in unlockIds)
                        unlocks.Add(data.GetName(unlockId));

                string categoryName = _game.TechCategories.TryGetValue(tech.Category, out var category)
                    ? category.Name
                    : "";

                techs.Add(new TechSnapshot(
                    tech.UniqueID, tech.Name, tech.DisplayName(), tech.MaxLevelName(), tech.Description,
                    tech.Category, categoryName, tech.Level, tech.MaxLevel,
                    tech.ResearchCost, tech.ResearchProgress, data.IsResearchable(tech.UniqueID))
                {
                    NextLevelUnlocks = unlocks,
                });
            }

            var scientists = new List<CommanderSnapshot>();
            foreach (var commander in info.Commanders)
            {
                if (!commander.TryGetDataBlob<CommanderDB>(out var commanderDB)
                    || commanderDB.Type != DataStructures.CommanderTypes.Scientist)
                    continue;
                scientists.Add(ProjectCommander(commander, commanderDB, data, factionId));
            }

            // The whole tree: held techs and locked ones, each with what every level opens.
            var tree = new List<TechTreeEntrySnapshot>(data.Techs.Count + data.LockedTechs.Count);
            void AddToTree(Tech tech, bool locked)
            {
                var opens = new List<TechTreeOpensSnapshot>();
                foreach (var (level, ids) in tech.Unlocks.OrderBy(u => u.Key))
                    foreach (var id in ids)
                    {
                        string name = data.GetName(id);
                        opens.Add(new TechTreeOpensSnapshot(level, id, name.Length > 0 ? name : id));
                    }
                string categoryName = _game.TechCategories.TryGetValue(tech.Category, out var category) ? category.Name : "";
                tree.Add(new TechTreeEntrySnapshot(tech.UniqueID, tech.Name, tech.Description ?? "", tech.Category ?? "", categoryName,
                    tech.Level, tech.MaxLevel, locked) { Opens = opens });
            }
            foreach (var tech in open)
                AddToTree(tech, false);
            foreach (var tech in data.LockedTechs.Values)
                if (!data.Techs.ContainsKey(tech.UniqueID))
                    AddToTree(tech, true);

            return new ResearchSnapshot { Categories = categories, Techs = techs, Scientists = scientists, Tree = tree };
        }

        // ----- commanders -----

        /// <summary>Everyone in the faction's service, for the personnel roster. Faction-scoped:
        /// only the faction's own commanders are ever projected.</summary>
        /// <summary>
        /// The faction's officer comms, oldest first, and where its tutorial is. Empty (never null) for a faction that has
        /// none yet. The tutorial is offered only while the game is in its first 30 days, so a late save does not start it.
        /// </summary>
        public CommsSnapshot ProjectComms(int factionId)
        {
            if (!_game.Factions.TryGetValue(factionId, out var faction))
                return CommsSnapshot.Empty;
            bool early = _game.TimePulse.GameGlobalDateTime - _game.Settings.StartDateTime <= TimeSpan.FromDays(30);
            if (!faction.TryGetDataBlob<Pulsar4X.Comms.FactionCommsDB>(out var db))
                return CommsSnapshot.Empty with { TutorialOffered = early, TutorialStepCount = Pulsar4X.Comms.TutorialDirector.Steps.Count };

            var messages = new List<CommsMessageSnapshot>(db.Messages.Count);
            int unread = 0;
            foreach (var m in db.Messages)
            {
                if (!m.Read)
                    unread++;
                int? focusId = null;
                string? focusSystem = null;
                string? focusName = null;
                if (m.FocusEntityId >= 0 && _game.GlobalManager.TryGetGlobalEntityById(m.FocusEntityId, out var focus) && focus.IsValid)
                {
                    focusId = focus.Id;
                    focusSystem = focus.Manager is StarSystem system ? system.ID : null;
                    focusName = focus.GetName(factionId);
                }
                messages.Add(new CommsMessageSnapshot(m.Id, m.PostedOn, m.Category, m.Title, m.Body, m.SpeakerRole, m.SpeakerName, m.SpeakerTitle)
                {
                    SpeakerEntityId = m.SpeakerEntityId,
                    PortraitSeed = m.PortraitSeed,
                    PortraitRole = m.PortraitRole,
                    PortraitSpecies = m.PortraitSpecies,
                    FocusEntityId = focusId,
                    FocusSystemId = focusSystem,
                    FocusName = focusName,
                    TutorialStepId = m.TutorialStepId,
                    ActionHint = m.ActionHint,
                    NeedsYou = m.NeedsYou,
                    Read = m.Read,
                    Dismissed = m.Dismissed,
                });
            }

            var step = Pulsar4X.Comms.TutorialDirector.Current(db);
            var lesson = Pulsar4X.Comms.TutorialLessons.Running(db);
            return new CommsSnapshot(messages, db.TutorialState)
            {
                TutorialStepId = step?.Id,
                TutorialStepTrigger = step?.Trigger ?? TutorialTrigger.Acknowledge,
                TutorialTargets = step == null ? null : Pulsar4X.Comms.TutorialDirector.TargetsFor(faction, step),
                TutorialStepNumber = step == null ? 0 : db.TutorialStepIndex + 1,
                TutorialStepCount = Pulsar4X.Comms.TutorialDirector.Steps.Count,
                TutorialOffered = db.TutorialState == TutorialState.NotStarted && early,
                UnreadCount = unread,
                LessonId = lesson?.Lesson.Id,
                LessonTargets = lesson is { } running ? Pulsar4X.Comms.TutorialLessons.TargetsFor(running.Lesson, running.Record) : null,
            };
        }

        public IReadOnlyList<CommanderSnapshot>? ProjectCommanders(int factionId)
        {
            if (!_game.Factions.TryGetValue(factionId, out var faction)) return null;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) return null;

            var shipCommands = MapShipCommands(faction, factionId);
            var commanders = new List<CommanderSnapshot>(info.Commanders.Count);
            foreach (var commander in info.Commanders)
            {
                if (!commander.IsValid || !commander.TryGetDataBlob<CommanderDB>(out var commanderDB))
                    continue;
                commanders.Add(ProjectCommander(commander, commanderDB, info.Data, factionId, shipCommands));
            }
            return commanders;
        }

        /// <summary>The free agents this faction may see and hire (dismissed named leaders waiting for an employer).</summary>
        public IReadOnlyList<FreeAgentSnapshot> ProjectFreeAgents(int factionId)
        {
            var list = new List<FreeAgentSnapshot>();
            if (!_game.Factions.TryGetValue(factionId, out var viewer) || !viewer.TryGetDataBlob<FactionInfoDB>(out var viewerInfo))
                return list;
            foreach (var person in Pulsar4X.People.FreeAgentPool.VisibleTo(_game, factionId))
            {
                if (!person.TryGetDataBlob<CommanderDB>(out var db) || !person.TryGetDataBlob<Pulsar4X.People.FreeAgentDB>(out var free))
                    continue;
                var data = viewerInfo.Data;
                string formerName = "";
                if (_game.Factions.TryGetValue(free.FormerFactionId, out var former))
                {
                    formerName = former.GetName(factionId);
                    if (former.TryGetDataBlob<FactionInfoDB>(out var formerInfo))
                        data = formerInfo.Data;
                }
                var snapshot = ProjectCommander(person, db, data, factionId) with { IsAssigned = false, AssignmentName = null };
                list.Add(new FreeAgentSnapshot(
                    person.Id,
                    db.Name,
                    ToCommanderKind(db.Type),
                    db.Rank,
                    snapshot.RankName,
                    snapshot.PortraitSeed,
                    snapshot.PortraitSpecies,
                    free.FormerFactionId,
                    formerName,
                    free.DismissedOn,
                    free.RetiresOn,
                    snapshot));
            }
            return list;
        }

        // Ship command isn't recorded on the commander (only lab/post assignments set AssignedTo), so
        // reverse-map it from the faction's fleet tree: commander id → commanded ship's name.
        private static Dictionary<int, string> MapShipCommands(Entity faction, int factionId)
        {
            var map = new Dictionary<int, string>();
            if (faction.TryGetDataBlob<FleetDB>(out var factionFleet) && factionFleet.RootDB?.Children is { } roots)
                foreach (var child in roots)
                    AddShipCommands(child, factionId, map);
            return map;
        }

        private static void AddShipCommands(Entity node, int factionId, Dictionary<int, string> map)
        {
            if (node.TryGetDataBlob<ShipInfoDB>(out var shipInfo) && shipInfo.CommanderID >= 0)
                map[shipInfo.CommanderID] = node.GetName(factionId);
            if (node.TryGetDataBlob<FleetDB>(out var fleetDB))
                foreach (var child in fleetDB.GetChildren())
                    AddShipCommands(child, factionId, map);
        }

        private CommanderSnapshot ProjectCommander(Entity commander, CommanderDB commanderDB,
            FactionDataStore data, int factionId, IReadOnlyDictionary<int, string>? shipCommands = null)
        {
            var bonuses = new List<CommanderBonusSnapshot>();
            var skills = new List<CommanderSkillSnapshot>();
            foreach (var technique in CommanderTechniques.All)
            {
                if (technique.Known(commanderDB))
                    skills.Add(new CommanderSkillSnapshot(technique.Name, technique.Line));
            }

            int domainCap = commanderDB.ExperienceCap > 0 ? commanderDB.ExperienceCap : 100;
            var domains = new List<CommanderDomainSnapshot>();
            foreach (SkillDomain domain in Enum.GetValues<SkillDomain>())
            {
                domains.Add(new CommanderDomainSnapshot(
                    domain.ToString(),
                    CommanderSkills.Get(commanderDB, domain),
                    domainCap,
                    CommanderSkills.Quality(commanderDB, domain),
                    SkillDomains.Effect(domain)));
            }
            if (commander.TryGetDataBlob<BonusesDB>(out var bonusesDB))
            {
                foreach (var bonus in bonusesDB.Bonuses)
                {
                    // Resolve the bonus's filter target to a display name: faction data first, then
                    // tech categories, then the raw id as a last resort.
                    string? filterName = null;
                    if (!string.IsNullOrEmpty(bonus.FilterId))
                    {
                        filterName = data.GetName(bonus.FilterId);
                        if (string.IsNullOrEmpty(filterName) && _game.TechCategories.TryGetValue(bonus.FilterId, out var category))
                            filterName = category.Name;
                        if (string.IsNullOrEmpty(filterName))
                            filterName = bonus.FilterId;
                    }

                    bonuses.Add(new CommanderBonusSnapshot(
                        bonus.Name, bonus.Value, bonus.Type == BonusType.Perentage, filterName));
                }
            }

            // A lab/post assignment is recorded on the commander; a ship command comes from the
            // reverse map (when the caller supplied one). Either way the name is resolved here so
            // the client never has to look the posting up.
            string? assignment = null;
            if (commanderDB.AssignedTo >= 0 && commander.Manager != null
                && commander.Manager.TryGetGlobalEntityById(commanderDB.AssignedTo, out var post))
            {
                assignment = post.GetName(factionId);
            }
            else if (shipCommands != null && shipCommands.TryGetValue(commander.Id, out var shipName))
            {
                assignment = shipName;
            }

            // Only the navy track has theme rank titles today.
            string? rankName = null;
            if (commanderDB.Type == DataStructures.CommanderTypes.Navy
                && _game.Themes.TryGetValue(_game.Settings.CurrentTheme, out var theme)
                && theme.NavyRanks != null
                && theme.NavyRanks.TryGetValue(commanderDB.Rank, out var title))
            {
                rankName = title;
            }

            return new CommanderSnapshot(
                commander.Id,
                commander.GetName(factionId),
                ToCommanderKind(commanderDB.Type),
                commanderDB.AssignedTo >= 0 || assignment != null,
                commanderDB.Experience,
                commanderDB.ExperienceCap,
                commanderDB.CommissionedOn)
            {
                Bonuses = bonuses,
                Skills = skills,
                Domains = domains,
                Doctrine = Pulsar4X.People.OfficerDoctrine.Of(commanderDB).Describe(),
                Rank = commanderDB.Rank,
                RankName = rankName,
                RankedOn = commanderDB.RankedOn,
                AssignmentName = assignment,
                PortraitSeed = Pulsar4X.People.Portraits.SeedOf(commander.Id, commanderDB.PortraitSeed),
                PortraitSpecies = Pulsar4X.People.Portraits.PackFor(commander, factionId),
                // Commanding a ship makes them its captain, whatever their track; otherwise the post decides.
                PortraitRole = shipCommands != null && shipCommands.ContainsKey(commander.Id)
                    ? PortraitRoles.Captain
                    : Pulsar4X.People.Portraits.RoleOf(commander),
            };
        }

        private static CommanderKind ToCommanderKind(DataStructures.CommanderTypes type) => type switch
        {
            DataStructures.CommanderTypes.Navy => CommanderKind.Navy,
            DataStructures.CommanderTypes.Ground => CommanderKind.Ground,
            DataStructures.CommanderTypes.Scientist => CommanderKind.Scientist,
            _ => CommanderKind.Civilian,
        };

        // ----- component design -----

        /// <summary>The faction's component-design surface: its unlocked templates and the designs it
        /// has created (each carrying the inputs it was built with, so the client can reload it).</summary>
        public ComponentDesignsSnapshot? ProjectComponentDesigns(int factionId)
        {
            if (!_game.Factions.TryGetValue(factionId, out var faction)) return null;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) return null;

            var templates = info.Data.ComponentTemplates.Values
                .Select(t => new ComponentTemplateSummary(t.UniqueID, t.Name, t.ComponentType ?? "", TemplateDescription(t))
                {
                    MountFlags = (ComponentMountFlags)(int)t.MountType,
                    IsPrefab = DropPods.IsPrefab(t),
                })
                .OrderBy(t => t.Name)
                .ToList();

            var designs = new List<ComponentDesignSummary>(info.ComponentDesigns.Count);
            foreach (var design in info.ComponentDesigns.Values)
            {
                if (design.IsDeleted)
                    continue;
                var values = new List<DesignerInput>(design.TemplatePropertyValues.Count);
                foreach (var (propName, _, propValue) in design.TemplatePropertyValues)
                {
                    values.Add(propValue switch
                    {
                        int i => new DesignerInput(propName, NumericValue: i),
                        float f => new DesignerInput(propName, NumericValue: f),
                        double d => new DesignerInput(propName, NumericValue: d),
                        _ => new DesignerInput(propName, StringValue: propValue?.ToString() ?? ""),
                    });
                }

                designs.Add(new ComponentDesignSummary(design.UniqueID, design.Name, design.TemplateID, design.TemplateName)
                {
                    PropertyValues = values,
                    IsCrate = LocalConstructionJob.IsCrate(design),
                    IsPrefab = DropPods.IsPrefab(design),
                    IsSiteOnly = LocalConstructionJob.IsSiteOnly(design),
                    NeedsResearch = LocalConstructionJob.ResearchRefusal(info, design) != null,
                    ResourceCosts = CostLines(info, design),
                    Infrastructure = InfrastructureSuitability.WindowOf(design),
                    CrewRequired = design.CrewReq,
                    Berths = ShipCrew.Berths(new[] { (design, 1) }),
                    OfficerSlots = ShipCrew.SlotsPer(design),
                    IsBridge = ShipCrew.IsBridge(design),
                    MassPerUnit = design.MassPerUnit,
                    VolumePerUnit = design.VolumePerUnit,
                    CreditCost = design.CreditCost,
                    ResearchCost = design.ResearchCostValue,
                    IndustryPoints = design.IndustryPointCosts,
                    EnergyCost = design.EnergyCost,
                    DisplayStats = design.DisplayProperties,
                    IsObsolete = design.IsObsolete,
                });
            }

            var ships = info.ShipDesigns.Values
                .OrderBy(d => d.Name, StringComparer.Ordinal)
                .Select(d => new ShipDesignSummary(d.UniqueID, d.Name)
                {
                    IsStation = d.Station,
                    Version = d.DesignVersion,
                    IsObsolete = d.IsObsolete,
                    IsValid = d.IsValid,
                    MassPerUnit = d.MassPerUnit,
                    CrewRequired = d.CrewReq,
                    CreditCost = d.CreditCost,
                    IndustryPoints = d.IndustryPointCosts,
                    ComponentCount = d.Components.Sum(c => c.count),
                    // What it is made of, for the browser's ship designer to open it with (the desktop reads the design data).
                    Parts = ToRefitTarget(d).Parts,
                })
                .ToList();

            var missiles = info.MissileDesigns.Values
                .OrderBy(d => d.Name, StringComparer.Ordinal)
                .Select(d => new MissileDesignSummary(d.UniqueID, d.Name)
                {
                    Version = d.DesignVersion,
                    IsObsolete = d.IsObsolete,
                    MassPerUnit = d.MassPerUnit,
                })
                .ToList();

            return new ComponentDesignsSnapshot
            {
                Templates = templates,
                Designs = designs,
                ShipDesigns = ships,
                MissileDesigns = missiles,
                BootstrapDefaults = BootstrapDefaultList(info),
                ActiveProfileName = info.ProfileState?.ProfileName,
                ProfileLibraryEnabled = info.ProfileState?.LibraryEnabled ?? false,
                PendingProfileDesignCount = info.ProfileState?.PendingCount ?? 0,
            };
        }

        private static List<ResourceCostLine> CostLines(FactionInfoDB info, ComponentDesign design)
        {
            var lines = new List<ResourceCostLine>();
            foreach (var (cargoId, amount) in design.ResourceCosts)
            {
                if (amount <= 0)
                    continue;
                string name = info.Data?.CargoGoods != null && info.Data.CargoGoods.Contains(cargoId)
                    ? info.Data.CargoGoods.GetAny(cargoId)!.Name
                    : cargoId;
                lines.Add(new ResourceCostLine(cargoId, name, amount));
            }
            return lines;
        }

        /// <summary>
        /// The mod's default crate list for a fleet Bootstrap order, minus any design this faction does not
        /// have or cannot crate. Lists from every loaded mod are joined in the order the mods loaded.
        /// </summary>
        private List<BootstrapCrateRequest> BootstrapDefaultList(FactionInfoDB info)
        {
            var lines = new List<BootstrapCrateRequest>();
            foreach (var list in _game.StartingGameData.BootstrapDefaults.Values)
            {
                foreach (var line in list.Crates)
                {
                    if (line.Count <= 0 || lines.Any(l => l.DesignId == line.DesignId))
                        continue;
                    if (info.ComponentDesigns.TryGetValue(line.DesignId, out var design) && !design.IsDeleted && LocalConstructionJob.IsCrate(design))
                        lines.Add(new BootstrapCrateRequest(line.DesignId, line.Count));
                }
            }
            return lines;
        }

        // The "Description" formula is usually a quoted string literal; unwrap it rather than
        // evaluating (a full evaluation needs a designer instance per template).
        private static string TemplateDescription(ComponentTemplateBlueprint template)
        {
            if (!template.Formulas.TryGetValue("Description", out var formula) || string.IsNullOrEmpty(formula))
                return "";

            return formula.Length > 1 && formula[0] == '\'' && formula[^1] == '\''
                ? formula[1..^1]
                : formula;
        }

        // ----- fleet hierarchy -----

        private FleetSnapshot ProjectFleet(Entity fleet, int factionId, Dictionary<string, HashSet<int>> visibleCache)
        {
            fleet.TryGetDataBlob<FleetDB>(out var fleetDB);
            int flagshipId = fleetDB?.FlagShipID ?? -1;

            var subFleets = new List<FleetSnapshot>();
            var ships = new List<ShipSnapshot>();
            if (fleetDB != null)
            {
                foreach (var child in fleetDB.GetChildren())
                {
                    if (child.HasDataBlob<FleetDB>())
                        subFleets.Add(ProjectFleet(child, factionId, visibleCache));
                    else
                        ships.Add(ProjectShip(child, factionId));
                }
            }

            Entity? flagship = null;
            if (flagshipId >= 0 && fleet.Manager != null
                && fleet.Manager.TryGetGlobalEntityById(flagshipId, out var foundFlagship)
                && foundFlagship.IsValid)
            {
                flagship = foundFlagship;
            }

            // The fleet entity lives in its current system (may briefly differ from flagship mid-jump).
            var system = fleet.Manager as StarSystem;
            var flagshipSystem = flagship?.Manager as StarSystem;

            // Resolve what the flagship is orbiting to the nearest ancestor this faction can see
            // (skipping hidden entities such as un-surveyed anomalies).
            (int Id, string Name)? orbiting = null;
            if (flagship != null && flagshipSystem != null
                && flagship.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var pos))
            {
                var visible = VisibleIds(flagshipSystem, factionId, visibleCache);
                var parent = pos.Parent;
                while (parent != null)
                {
                    if (visible.Contains(parent.Id))
                    {
                        orbiting = (parent.Id, parent.GetName(factionId));
                        break;
                    }
                    parent = parent.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var parentPos)
                        ? parentPos.Parent
                        : null;
                }
            }

            int? commanderId = null;
            string? commander = null;
            if (flagship != null && flagship.TryGetDataBlob<ShipInfoDB>(out var flagInfo)
                && flagInfo.CommanderID >= 0)
            {
                commanderId = flagInfo.CommanderID;
                if (flagship.Manager != null
                    && flagship.Manager.TryGetGlobalEntityById(flagInfo.CommanderID, out var commanderEntity)
                    && commanderEntity.IsValid)
                {
                    commander = commanderEntity.GetName(factionId);
                }
            }

            var flagshipCaptain = flagship != null ? ShipCaptainPortrait(flagship, commanderId ?? -1) : (seed: 0, role: "", species: "");
            return new FleetSnapshot
            {
                Id = fleet.Id,
                Name = fleet.GetName(factionId),
                FlagshipId = flagshipId >= 0 ? flagshipId : null,
                FlagshipName = flagship?.GetName(factionId),
                CommanderName = commander,
                CommanderId = commanderId,
                CommanderPortraitSeed = flagshipCaptain.seed,
                CommanderPortraitRole = flagshipCaptain.role,
                CommanderPortraitSpecies = flagshipCaptain.species,
                SystemId = system?.ID,
                SystemName = system?.NameDB.GetName(factionId),
                OrbitingEntityId = orbiting?.Id,
                OrbitingName = orbiting?.Name,
                InheritOrders = fleetDB?.InheritOrders ?? false,
                CanGeoSurvey = fleet.HasGeoSurveyAbility(),
                CanGravSurvey = fleet.HasJPSurveyAbililty(),
                // Warp takes a ship to the gate; going through needs a jump drive. JumpOrder skips a ship without one.
                CanJump = fleet.HasOrChildHasAbility<Pulsar4X.JumpPoints.JumpDriveAbilityDB>(),
                // JumpDrive.CanJump is true exactly for None and StillCharging.
                AnyShipCanJump = ships.Any(s => s.JumpRefusal is JumpRefusalReason.None or JumpRefusalReason.StillCharging)
                                 || subFleets.Any(f => f.AnyShipCanJump),
                CanMineAsteroids = fleet.HasAsteroidMineAbility(),
                CommandSpan = SpanLabel(CommandSpan.Effective(fleet)),
                SpanLine = CommandSpan.Describe(fleet),
                LogisticsSpan = SpanLabel(LogisticsSpan.Of(fleet)),
                LogisticsSystemIds = LogisticsSpan.SystemIds(fleet),
                Command = ProjectCommand(fleet, factionId),
                Goal = ProjectGoals(fleet),
                Orders = ProjectOrders(fleet),
                StandingOrders = ProjectStandingOrders(fleetDB),
                SubFleets = subFleets,
                Ships = ships,
            };
        }

        // The condition/action registries are engine code, so the type ids are part of the API
        // contract (StandingOrderTypes); only registry types can exist, the UI being their sole creator.
        private static IReadOnlyList<Pulsar4X.Api.StandingOrder> ProjectStandingOrders(FleetDB? fleetDB)
        {
            if (fleetDB == null || fleetDB.StandingOrders.Count == 0)
                return Array.Empty<Pulsar4X.Api.StandingOrder>();

            var orders = new List<Pulsar4X.Api.StandingOrder>(fleetDB.StandingOrders.Count);
            foreach (var order in fleetDB.StandingOrders)
            {
                var conditions = new List<StandingOrderCondition>();
                var items = order.Condition?.ConditionItems;
                for (int i = 0; items != null && i < items.Count; i++)
                {
                    if (items[i].Condition is not Engine.Orders.ComparisonCondition comparison)
                        continue;

                    string? conditionType = comparison switch
                    {
                        Engine.Orders.FuelCondition => StandingOrderTypes.FuelCondition,
                        _ => null,
                    };
                    if (conditionType == null)
                        continue;

                    conditions.Add(new StandingOrderCondition(
                        conditionType,
                        ToStandingOrderComparison(comparison.ComparisionType),
                        comparison.Threshold,
                        items[i].LogicalOperation switch
                        {
                            DataStructures.LogicalOperation.And => StandingOrderLogic.And,
                            DataStructures.LogicalOperation.Or => StandingOrderLogic.Or,
                            _ => null,
                        }));
                }

                var actions = new List<string>();
                foreach (var action in order.Actions)
                {
                    string? actionType = action switch
                    {
                        Pulsar4X.Movement.MoveToNearestColonyAction => StandingOrderTypes.MoveToNearestColony,
                        Pulsar4X.Movement.MoveToNearestGeoSurveyAction => StandingOrderTypes.MoveToNearestGeoSurvey,
                        Pulsar4X.Movement.MoveToNearestAnomalyAction => StandingOrderTypes.MoveToNearestAnomaly,
                        Pulsar4X.Fleets.RefuelAction => StandingOrderTypes.Refuel,
                        Pulsar4X.Fleets.ResupplyAction => StandingOrderTypes.Resupply,
                        _ => null,
                    };
                    if (actionType != null)
                        actions.Add(actionType);
                }

                orders.Add(new Pulsar4X.Api.StandingOrder(order.Name ?? "", conditions, actions));
            }
            return orders;
        }

        private static StandingOrderComparison ToStandingOrderComparison(DataStructures.ComparisonType comparison)
            => comparison switch
            {
                DataStructures.ComparisonType.LessThan => StandingOrderComparison.LessThan,
                DataStructures.ComparisonType.LessThanOrEqual => StandingOrderComparison.LessThanOrEqual,
                DataStructures.ComparisonType.EqualTo => StandingOrderComparison.EqualTo,
                DataStructures.ComparisonType.GreaterThan => StandingOrderComparison.GreaterThan,
                _ => StandingOrderComparison.GreaterThanOrEqual,
            };

        private static ShipSnapshot ProjectShip(Entity ship, int factionId)
        {
            ship.TryGetDataBlob<ShipInfoDB>(out var shipInfo);

            int? commanderId = null;
            string? commander = null;
            if (shipInfo != null && shipInfo.CommanderID >= 0)
            {
                commanderId = shipInfo.CommanderID;
                if (ship.Manager != null
                    && ship.Manager.TryGetGlobalEntityById(shipInfo.CommanderID, out var commanderEntity)
                    && commanderEntity.IsValid)
                {
                    commander = commanderEntity.GetName(factionId);
                }
            }

            var captainPortrait = ShipCaptainPortrait(ship, shipInfo?.CommanderID ?? -1);
            return new ShipSnapshot(ship.Id, ship.GetName(factionId), ship.Manager?.ManagerID ?? "",
                                    shipInfo?.Design?.Name ?? "", commander)
            {
                CommanderPortraitSeed = captainPortrait.seed,
                CommanderPortraitRole = captainPortrait.role,
                CommanderPortraitSpecies = captainPortrait.species,
                Goal = ProjectGoals(ship),
                CaptainsInitiative = ship.TryGetDataBlob<GoalsDB>(out var goals) && goals.CaptainsInitiative,
                Orders = ProjectOrders(ship),
                CanGeoSurvey = ship.HasGeoSurveyAbility(),
                CanGravSurvey = ship.HasJPSurveyAbililty(),
                CanJump = ship.HasOrChildHasAbility<Pulsar4X.JumpPoints.JumpDriveAbilityDB>(),
                JumpDrive = ship.TryGetDataBlob<Pulsar4X.JumpPoints.JumpDriveAbilityDB>(out var jumpDrive)
                    ? new JumpDriveView(jumpDrive.MaxJumpMass_kg, jumpDrive.EnergyPerTonne_kJ, jumpDrive.EnergyType,
                                        Pulsar4X.JumpPoints.JumpDrive.EnergyNeeded(ship))
                    : null,
                JumpRefusal = Pulsar4X.JumpPoints.JumpDrive.Refusal(ship, out string jumpRefusalText),
                JumpRefusalText = jumpRefusalText,
                CanMineAsteroids = ship.HasAsteroidMineAbility(),
                CommanderId = commanderId,
                HasCaptainSeat = CommandGate.HasCaptainSeat(ship),
                HasConstructionBay = ship.TryGetDataBlob<LocalConstructionDB>(out var bay) && bay.PointsPerDay > 0,
                ColoniesInCargoRange = ColoniesInCargoRange(ship, factionId),
                CommandSpan = SpanLabel(CommandSpan.Effective(ship)),
                SpanLine = CommandSpan.Describe(ship),
                ReachFixWell = CommandSpan.Fix(ship, CommandSpanKind.Well) ?? "",
                ReachFixSystem = CommandSpan.Fix(ship, CommandSpanKind.System) ?? "",
                LogisticsSystemIds = LogisticsSpan.SystemIds(ship),
                Command = ProjectCommand(ship, factionId),
                CrewRequired = ShipCrew.Tracked(ship) ? ShipCrew.SplitOf(ship).Required : shipInfo?.Design?.CrewReq ?? 0,
                CrewBerths = ShipCrew.Tracked(ship) ? ShipCrew.SplitOf(ship).Berths : shipInfo?.Design?.CrewBerths ?? 0,
                OfficerSlots = ShipCrew.Tracked(ship) ? ShipCrew.SplitOf(ship).OfficerSlots : shipInfo?.Design?.OfficerSlots ?? 0,
                CrewAboard = ShipCrew.CrewAboard(ship),
                OfficersAboard = ShipCrew.OfficersAboard(ship),
                CrewTracked = ShipCrew.Tracked(ship),
                Automated = ShipCrew.Tracked(ship) ? ShipCrew.SplitOf(ship).Automated : shipInfo?.Design is { NeedsCaptain: false },
                NoCaptain = ShipCrew.NoCaptain(ship),
                UnderCrewed = ShipCrew.IsUnderCrewed(ship),
            };
        }

        /// <summary>The one gate's answer for a ship or fleet (docs/plans/bridge-levels-review.md): the same call the translator makes.</summary>
        internal static CommandView ProjectCommand(Entity unit, int factionId)
        {
            var state = CommandGate.StateOf(unit);
            Entity? holder = state.FlagHolder;
            if (holder == null)
            {
                if (unit.HasDataBlob<FleetDB>())
                    holder = CommandGate.FlagshipOf(unit) is { } flagship && CommandGate.FlagBridgeOf(flagship).mounted != FlagReach.None
                        ? flagship
                        : CommandGate.HeadquartersOf(unit) is { } hq && CommandGate.FlagBridgeOf(hq).mounted != FlagReach.None ? hq : null;
                else if (CommandGate.FlagBridgeOf(unit).mounted != FlagReach.None)
                    holder = unit;
            }
            int? officerId = null;
            string? officerName = null;
            bool autofill = false;
            if (holder != null && holder.TryGetDataBlob<FlagBridgeDB>(out var flag))
            {
                autofill = flag.AutofillCaptains;
                if (CommandGate.TryGetFlagOfficer(holder, out var officer, out var officerDb))
                {
                    officerId = officer.Id;
                    officerName = officerDb.Name;
                }
            }
            Entity? headquarters = unit.HasDataBlob<FleetDB>() && (unit.TryGetDataBlob<FleetDB>(out var unitFleetDB) ? unitFleetDB : throw new KeyNotFoundException(nameof(FleetDB))).HeadquartersID >= 0
                && unit.Manager != null && unit.Manager.TryGetGlobalEntityById((unit.TryGetDataBlob<FleetDB>(out var fleetDB) ? fleetDB : throw new KeyNotFoundException(nameof(FleetDB))).HeadquartersID, out var hqEntity)
                ? hqEntity
                : null;
            return new CommandView
            {
                Level = CommandGate.Word(state.Level),
                Line = state.Line,
                Limit = state.Limit,
                SurveyReach = state.Level >= CommandLevel.Ship ? CommandGate.ReachWords(state.SurveyReach) : "-",
                TradeReach = state.Level >= CommandLevel.Ship ? CommandGate.ReachWords(state.TradeReach) : "-",
                PlottedRefusal = CommandGate.Check(unit, OrderKind.Plotted).Text,
                ShipGoalRefusal = CommandGate.Check(unit, OrderKind.ShipGoal).Text,
                FleetGoalRefusal = CommandGate.Check(unit, OrderKind.FleetGoal).Text,
                FlagRated = holder == null ? "None" : CommandGate.Word(CommandGate.FlagBridgeOf(holder).mounted),
                FlagWorking = holder != null && CommandGate.FlagBridgeOf(holder).working != FlagReach.None,
                FlagHolderId = holder?.Id,
                FlagHolderName = holder?.GetName(factionId),
                FlagOfficerId = officerId,
                FlagOfficerName = officerName,
                FlagOfficerRank = state.FlagOfficerRank,
                AutofillCaptains = autofill,
                HeadquartersId = headquarters?.Id,
                HeadquartersName = headquarters?.GetName(factionId),
            };
        }

        /// <summary>
        /// Owned colonies this ship could load or unload right now. The client does not recompute Hohmann.
        /// </summary>
        static IReadOnlyList<int> ColoniesInCargoRange(Entity ship, int factionId)
        {
            if (ship.FactionOwnerID != factionId
                || !ship.HasDataBlob<CargoStorageDB>()
                || ship.Manager == null)
                return Array.Empty<int>();

            var ids = new List<int>();
            foreach (var colony in ship.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            {
                if (colony.FactionOwnerID != factionId || !colony.HasDataBlob<CargoStorageDB>())
                    continue;
                if (MarketExchangeAction.InRange(ship, colony))
                    ids.Add(colony.Id);
            }
            return ids;
        }

        private static GoalSnapshot ProjectGoals(Entity entity)
        {
            if (!entity.TryGetDataBlob<GoalsDB>(out var goals))
                return new GoalSnapshot("", "", "");

            string why = GoalMemory.Why(entity, goals, entity.StarSysDateTime);
            if (goals.ActiveGoal is not { } goal)
                return new GoalSnapshot("", "", "") { Why = why };

            string strStatus = Enum.GetName(typeof(GoalStatus), goal.Status) ?? "";
            return new GoalSnapshot(goal.Name, strStatus, goal.Message)
            {
                PlayerCancelled = goal.PlayerCancelled,
                Why = why,
            };
        }

        private static ShipLogView ToShipLogView(ShipLogDB log)
        {
            var lines = new List<ShipLogLine>(log.Entries.Count);
            foreach (var entry in log.Entries)
                lines.Add(new ShipLogLine(entry.At, entry.Kind, entry.Text ?? "") { ReplaySequence = entry.ReplaySequence, Group = entry.Group, Category = entry.Category });
            return new ShipLogView(lines);
        }

        private static IReadOnlyList<OrderSnapshot> ProjectOrders(Entity entity)
        {
            if (!entity.TryGetDataBlob<ActionQueueDB>(out var orderable) || orderable.ActionList.Count == 0)
                return Array.Empty<OrderSnapshot>();

            var orders = new List<OrderSnapshot>(orderable.ActionList.Count);
            foreach (var action in orderable.ActionList)
            {
                var maneuver = action.Status is ActionStatus.Queued or ActionStatus.Failed ? action as Pulsar4X.Movement.NewtonThrustAction : null;

                string statusSymbol = "";
                switch (action.Status)
                {
                    case ActionStatus.Queued:
                        statusSymbol = ".";
                        break;
                    case ActionStatus.Running:
                        statusSymbol = ">";
                        break;
                    case ActionStatus.Succeeded:
                        statusSymbol = "-";
                        break;
                    case ActionStatus.Failed:
                        statusSymbol = "x";
                        break;
                }
                
                orders.Add(new OrderSnapshot(action.Name, action.IsRunning, action.IsFinished, action.DetailText,
                    maneuver != null)
                {
                    OrderId = action.CmdID,
                    IsBlocking = action.IsBlocking,
                    UsesMovementLane = action.ActionLanes.HasFlag(EntityAction.ActionLaneTypes.Movement),
                    UsesExternalLane = action.ActionLanes.HasFlag(EntityAction.ActionLaneTypes.InteractWithExternalEntity),
                    UsesSelfLane = action.ActionLanes.HasFlag(EntityAction.ActionLaneTypes.InteractWithSelf),
                    PauseOnAction = action.PauseOnAction,
                    ManeuverNodeTime = maneuver?.NodeDateTime,
                    ManeuverDeltaVMps = maneuver != null ? ToVec3(maneuver.OrbitrelativeDeltaV) : null,
                    Status = statusSymbol,
                    IsWaiting = action.IsWaiting,
                    StatusText = action.StatusText ?? "",
                    Progress = action.IsWaiting
                        ? null
                        : GameEngine.Engine.Orders.EntityActionProgress.TryGet(action, entity.StarSysDateTime),
                    PhaseText = action is Pulsar4X.Movement.SoiTransferAction transfer ? transfer.SubstepText : "",
                    PhaseProgress = action is Pulsar4X.Movement.SoiTransferAction step && !action.IsWaiting
                        ? step.TryGetSubstepProgress(entity.StarSysDateTime)
                        : null,
                });
            }
            return orders;
        }

        private static HashSet<int> VisibleIds(StarSystem system, int factionId, Dictionary<string, HashSet<int>> cache)
        {
            if (!cache.TryGetValue(system.ID, out var visible))
            {
                const EntityFilter all = EntityFilter.Friendly | EntityFilter.Neutral | EntityFilter.Hostile;
                visible = system.GetFilteredEntities(all, factionId).Select(e => e.Id).ToHashSet();
                cache[system.ID] = visible;
            }
            return visible;
        }

        // ----- classification -----

        // Mirrors the client's former Utils.EntityBodyType so the body classification is computed once,
        // server-side, and travels in the snapshot.
        private static BodyKind ClassifyKind(Entity entity)
        {
            if (entity.TryGetDataBlob<SystemBodyInfoDB>(out var body))
            {
                switch (body.BodyType)
                {
                    case BodyType.Asteroid: return BodyKind.Asteroid;
                    case BodyType.Comet: return BodyKind.Comet;
                    case BodyType.DwarfPlanet: return BodyKind.DwarfPlanet;
                    case BodyType.Moon: return BodyKind.Moon;
                    case BodyType.GasDwarf:
                    case BodyType.GasGiant:
                    case BodyType.IceGiant:
                    case BodyType.Terrestrial: return BodyKind.Planet;
                }
            }
            if (entity.HasDataBlob<StarInfoDB>()) return BodyKind.Star;
            if (entity.HasDataBlob<ColonyInfoDB>()) return BodyKind.Colony;
            if (entity.HasDataBlob<ShipInfoDB>()) return BodyKind.Ship;
            return BodyKind.Unknown;
        }

        private static OwnerRelation RelationOf(Entity entity, int factionId) => RelationTo(entity.FactionOwnerID, entity.Manager?.Game, factionId);

        private static OwnerRelation RelationTo(int ownerId, Game? game, int factionId)
        {
            if (ownerId == factionId) return OwnerRelation.Owned;
            if (ownerId == Game.NeutralFactionId) return OwnerRelation.Neutral;

            if (game == null
                || !game.Factions.TryGetValue(factionId, out var viewer)
                || !viewer.TryGetDataBlob<FactionInfoDB>(out var info)
                || !info.Stances.TryGetValue(ownerId, out var stance))
                return OwnerRelation.Hostile;

            return stance switch
            {
                FactionStance.Friendly or FactionStance.Allied => OwnerRelation.Friendly,
                FactionStance.Neutral => OwnerRelation.Neutral,
                _ => OwnerRelation.Hostile,
            };
        }

        private StarSystem? FindSystem(string systemId)
            => _game.Systems.FirstOrDefault(s => s.ID == systemId);
    }
}
