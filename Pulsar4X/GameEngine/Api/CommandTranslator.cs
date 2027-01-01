using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.GroundCombat;
using Pulsar4X.Industry;
using Pulsar4X.Industry.Orders;
using Pulsar4X.Interfaces;
using Pulsar4X.JumpPoints;
using Pulsar4X.Logistics;
using Pulsar4X.Messaging;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Towing;
using Pulsar4X.Technology;

namespace Pulsar4X.Engine.Api
{
    /// <summary>
    /// Translates authorized API <see cref="GameCommand"/> DTOs into engine orders and dispatches them.
    /// <see cref="EngineGameServer"/> handles auth (resolving the faction/commanded entity and checking
    /// ownership) and delegates the per-command mapping here, so the command surface grows in one
    /// isolated place. Adding a command is one DTO (in Pulsar4X.Api) + one entry in <see cref="_translators"/>
    /// and a <c>Translate*</c> method. Secondary targets (a move destination, a ship to assign, …) travel
    /// as DTO fields and are resolved — and visibility-checked where applicable — here.
    /// </summary>
    internal sealed class CommandTranslator
    {
        private readonly Game _game;
        private readonly Dictionary<Type, Func<Entity, Entity, GameCommand, CommandResult>> _translators;

        public CommandTranslator(Game game)
        {
            _game = game;
            _translators = new Dictionary<Type, Func<Entity, Entity, GameCommand, CommandResult>>
            {
                [typeof(Pulsar4X.Api.RenameCommand)] = TranslateRename,
                [typeof(SetFactionStanceCommand)] = TranslateSetFactionStance,
                [typeof(SetFactionGrantCommand)] = TranslateSetFactionGrant,
                [typeof(SetEventHaltCommand)] = TranslateSetEventHalt,
                [typeof(SetContactPauseCommand)] = TranslateSetContactPause,
                [typeof(NameSystemCommand)] = TranslateNameSystem,
                [typeof(SetContactTrackCommand)] = TranslateContactTrack,
                [typeof(SetContactRangeAlertCommand)] = TranslateContactTrack,
                [typeof(MarkCommsReadCommand)] = TranslateComms,
                [typeof(DismissCommsCommand)] = TranslateComms,
                [typeof(StartTutorialCommand)] = TranslateComms,
                [typeof(AdvanceTutorialCommand)] = TranslateComms,
                [typeof(SkipTutorialCommand)] = TranslateComms,
                [typeof(FinishTutorialLessonCommand)] = TranslateComms,
                [typeof(SkipTutorialLessonCommand)] = TranslateComms,
                [typeof(PostCommsPreviewCommand)] = TranslateComms,
                [typeof(SetMarketPolicyCommand)] = TranslateSetMarketPolicy,
                [typeof(ClearMarketPolicyCommand)] = TranslateClearMarketPolicy,
                [typeof(RunMarketCommand)] = TranslateRunMarket,
                [typeof(SupplyLocalCommand)] = TranslateSupplyLocal,
                [typeof(SetCaptainsInitiativeCommand)] = TranslateSetCaptainsInitiative,
                [typeof(TradeCommand)] = TranslateTrade,
                [typeof(FreighterCommand)] = TranslateFreighter,
                [typeof(FleetTradeCommand)] = TranslateFleetTrade,
                [typeof(FleetFreighterCommand)] = TranslateFleetFreighter,
                [typeof(PassengersCommand)] = TranslatePassengers,
                [typeof(FleetPassengersCommand)] = TranslateFleetPassengers,
                [typeof(FleetHaulContractCommand)] = TranslateFleetHaulContract,
                [typeof(MoveGoodsCommand)] = TranslateMoveGoods,
                [typeof(MoveGoodsSameBodyCommand)] = TranslateMoveGoodsSameBody,
                [typeof(ContractStaffCommand)] = TranslateStaff,
                [typeof(RelocateCommutersCommand)] = TranslateStaff,
                [typeof(SetStaffTargetCommand)] = TranslateStaff,
                [typeof(SetColonyWageLevelCommand)] = TranslateStaff,
                [typeof(SetSpaceportFuelCommand)] = TranslateSpaceportFuel,
                [typeof(SetLaunchPadFuelCommand)] = TranslateSpaceportFuel,
                [typeof(SetSpaceportStyleCommand)] = TranslateSpaceportStyle,
                [typeof(ListCrewCommand)] = TranslateCrewMarket,
                [typeof(BuyCrewCommand)] = TranslateCrewMarket,
                [typeof(DischargeCrewCommand)] = TranslateDischargeCrew,
                [typeof(DismissCommanderCommand)] = TranslateDismissCommander,
                [typeof(HireFreeAgentCommand)] = TranslateHireFreeAgent,
                [typeof(BootstrapColonyCommand)] = TranslateBootstrapColony,
                [typeof(FleetBootstrapCommand)] = TranslateFleetBootstrap,
                [typeof(QueueMoveGoodsCommand)] = TranslateQueueMoveGoods,
                [typeof(LoadGoodsCommand)] = TranslateLoadGoods,
                [typeof(UnloadGoodsCommand)] = TranslateUnloadGoods,
                [typeof(WaitUntilCommand)] = TranslateWait,
                [typeof(WaitForDurationCommand)] = TranslateWait,
                [typeof(WaitForStockCommand)] = TranslateWait,
                [typeof(FleetMoveGoodsCommand)] = TranslateFleetMoveGoods,
                [typeof(SetMarketListingCommand)] = TranslateSetMarketListing,
                [typeof(ClearMarketListingCommand)] = TranslateClearMarketListing,
                [typeof(SetIntelListingCommand)] = TranslateSetIntelListing,
                [typeof(ClearIntelListingCommand)] = TranslateClearIntelListing,
                [typeof(BuyIntelCommand)] = TranslateBuyIntel,
                [typeof(SealShipmentCommand)] = TranslateSealShipment,
                [typeof(ClaimHaulCommand)] = TranslateClaimHaul,
                [typeof(CreateFleetCommand)] = TranslateCreateFleet,
                [typeof(CreateColonyCommand)] = TranslateCreateColony,
                [typeof(DisbandFleetCommand)] = TranslateDisbandFleet,
                [typeof(ChangeFleetParentCommand)] = TranslateChangeFleetParent,
                [typeof(ReassignShipCommand)] = TranslateReassignShip,
                [typeof(DetachShipCommand)] = TranslateDetachShip,
                [typeof(SetFlagshipCommand)] = TranslateSetFlagship,
                [typeof(AssignCaptainCommand)] = TranslateAssignCaptain,
                [typeof(AssignFlagOfficerCommand)] = TranslateAssignFlagOfficer,
                [typeof(AssignOfficerSeatCommand)] = TranslateAssignOfficerSeat,
                [typeof(SetFlagAutofillCommand)] = TranslateSetFlagAutofill,
                [typeof(SetFleetHeadquartersCommand)] = TranslateSetFleetHeadquarters,
                [typeof(FleetHubAndSpokeCommand)] = TranslateFleetHubAndSpoke,
                [typeof(AssignAdministratorCommand)] = TranslateAssignAdministrator,
                [typeof(SeatIndustryHeadCommand)] = TranslateSeatIndustryHead,
                [typeof(UnseatIndustryHeadCommand)] = TranslateUnseatIndustryHead,
                [typeof(SeatMarketHeadCommand)] = TranslateSeatMarketHead,
                [typeof(UnseatMarketHeadCommand)] = TranslateUnseatMarketHead,
                [typeof(SetStockRuleCommand)] = TranslateSetStockRule,
                [typeof(ClearStockRuleCommand)] = TranslateClearStockRule,
                [typeof(SetStockRangeCommand)] = TranslateSetStockRange,
                [typeof(SetAdminManagesWarehouse)] = TranslateSetAdminManagesWarehouse,
                [typeof(ResetStockRuleToAdminCommand)] = TranslateResetStockRuleToAdmin,
                [typeof(SetPowerPriorityCommand)] = TranslateSetPowerPriority,
                [typeof(SetShipPowerPriorityCommand)] = TranslateSetShipPowerPriority,
                [typeof(SetSurfaceLinkCommand)] = TranslateSetSurfaceLink,
                [typeof(SetFarmsPausedCommand)] = TranslateSetFarmsPaused,
                [typeof(HireCandidateCommand)] = TranslateHireCandidate,
                [typeof(TrainAcademyClassCommand)] = TranslateTrainAcademyClass,
                [typeof(AcademyCommandCourseCommand)] = TranslateAcademyCommandCourse,
                [typeof(CancelAcademyCourseCommand)] = TranslateCancelAcademyCourse,
                [typeof(TrainAcademyCrewCommand)] = TranslateTrainAcademyCrew,
                [typeof(TopUpCrewCommand)] = TranslateTopUpCrew,
                [typeof(CrewToPoolCommand)] = TranslateCrewToPool,
                [typeof(HaulPairCommand)] = TranslateHaulPair,
                [typeof(TradePairCommand)] = TranslateTradePair,
                [typeof(SetStandingOrdersCommand)] = TranslateSetStandingOrders,
                [typeof(MoveToBodyCommand)] = TranslateMoveToBody,
                [typeof(Pulsar4X.Api.GeoSurveyCommand)] = TranslateGeoSurvey,
                [typeof(SurveySystemCommand)] = TranslateSurveySystem,
                [typeof(MineAsteroidsCommand)] = TranslateMineAsteroids,
                [typeof(GravSurveyCommand)] = TranslateGravSurvey,
                [typeof(Pulsar4X.Api.JumpCommand)] = TranslateJump,
                [typeof(RefuelAtCommand)] = TranslateRefuelAt,
                [typeof(AssignScientistCommand)] = TranslateAssignScientist,
                [typeof(UnassignScientistCommand)] = TranslateUnassignScientist,
                [typeof(SetResearchFundingCommand)] = TranslateSetResearchFunding,
                [typeof(AddTechToQueueCommand)] = TranslateAddTechToQueue,
                [typeof(RemoveTechFromQueueCommand)] = TranslateRemoveTechFromQueue,
                [typeof(MoveTechInQueueCommand)] = TranslateMoveTechInQueue,
                [typeof(CreateComponentDesignCommand)] = TranslateCreateComponentDesign,
                [typeof(SaveShipDesignCommand)] = TranslateSaveShipDesign,
                [typeof(DeleteShipDesignCommand)] = TranslateDeleteShipDesign,
                [typeof(SaveLayoutStyleCommand)] = TranslateSaveLayoutStyle,
                [typeof(SetFactionLiveryCommand)] = TranslateSetFactionLivery,
                [typeof(DeleteLayoutStyleCommand)] = TranslateDeleteLayoutStyle,
                [typeof(SaveNamingRuleCommand)] = TranslateSaveNamingRule,
                [typeof(SetFactionProfileLibraryEnabledCommand)] = TranslateSetFactionProfileLibraryEnabled,
                [typeof(SetShipDesignObsoleteCommand)] = TranslateSetShipDesignObsolete,
                [typeof(SetComponentDesignObsoleteCommand)] = TranslateSetComponentDesignObsolete,
                [typeof(DeleteComponentDesignCommand)] = TranslateDeleteComponentDesign,
                [typeof(SetEmconCommand)] = TranslateSetEmcon,
                [typeof(SetSensorPointingCommand)] = TranslateSetSensorPointing,
                [typeof(TransferCargoCommand)] = TranslateTransferCargo,
                [typeof(CollectCargoCommand)] = TranslateCollectCargo,
                [typeof(SalvageCommand)] = TranslateSalvage,
                [typeof(TowShipCommand)] = TranslateTowShip,
                [typeof(ReleaseTowCommand)] = TranslateReleaseTow,
                [typeof(SetOrderPauseCommand)] = TranslateSetOrderPause,
                [typeof(Pulsar4X.Api.CancelOrderCommand)] = TranslateCancelOrder,
                [typeof(CancelGoalCommand)] = TranslateCancelGoal,
                [typeof(Pulsar4X.Api.NewtonThrustCommand)] = TranslateNewtonThrust,
                [typeof(Pulsar4X.Api.WarpMoveCommand)] = TranslateWarpMove,
                [typeof(GoToBodyCommand)] = TranslateGoToBody,
                [typeof(TransferFromWindowCommand)] = TranslateTransferFromWindow,
                [typeof(WarpToBodyCommand)] = TranslateWarpToBody,
                [typeof(CirculariseCommand)] = TranslateCircularise,
                [typeof(ChangeAltitudeCommand)] = TranslateChangeAltitude,
                [typeof(MatchOrbitCommand)] = TranslateMatchOrbit,
                [typeof(SetFireControlWeaponsCommand)] = TranslateSetFireControlWeapons,
                [typeof(SetFireControlTargetCommand)] = TranslateSetFireControlTarget,
                [typeof(AssignOrdnanceCommand)] = TranslateAssignOrdnance,
                [typeof(SetFireModeCommand)] = TranslateSetFireMode,
                [typeof(SetPointDefenceSettingsCommand)] = TranslateSetPointDefenceSettings,
                [typeof(UninstallComponentCommand)] = TranslateUninstallComponent,
                [typeof(SetFluidTankGoodCommand)] = TranslateSetFluidTankGood,
                [typeof(InstallComponentCommand)] = TranslateInstallComponent,
                [typeof(QueueIndustryJobCommand)] = TranslateQueueIndustryJob,
                [typeof(ChangeIndustryJobPriorityCommand)] = TranslateChangeIndustryJobPriority,
                [typeof(CancelIndustryJobCommand)] = TranslateCancelIndustryJob,
                [typeof(EditIndustryJobCommand)] = TranslateEditIndustryJob,
                [typeof(AddToConstructionQueueCommand)] = TranslateAddToConstructionQueue,
                [typeof(QueueShipRefitCommand)] = TranslateQueueShipRefit,
                [typeof(RecycleShipCommand)] = TranslateRecycleShip,
                [typeof(RecycleComponentCommand)] = TranslateRecycleComponent,
                [typeof(UpgradeFacilityCommand)] = TranslateUpgradeFacility,
                [typeof(MoveConstructionJobCommand)] = TranslateMoveConstructionJob,
                [typeof(MoveConstructionJobToIndexCommand)] = TranslateMoveConstructionJobToIndex,
                [typeof(RemoveConstructionJobCommand)] = TranslateRemoveConstructionJob,
                [typeof(RaiseArmyCommand)] = TranslateRaiseArmy,
                [typeof(RaiseAirGroupCommand)] = TranslateAirGroup,
                [typeof(MoveAirGroupCommand)] = TranslateAirGroup,
                [typeof(SetAirGroupStandbyCommand)] = TranslateAirGroup,
                [typeof(SaveGroundDesignCommand)] = TranslateSaveGroundDesign,
                [typeof(SaveGroundKitCommand)] = TranslateSaveGroundDesign,
                [typeof(SaveGroundGroupCommand)] = TranslateSaveGroundDesign,
                [typeof(SaveGroundFormationCommand)] = TranslateSaveGroundDesign,
                [typeof(DeleteGroundFormationCommand)] = TranslateSaveGroundDesign,
                [typeof(DeleteGroundDesignCommand)] = TranslateDeleteGroundDesign,
                [typeof(DeleteGroundKitDesignCommand)] = TranslateDeleteGroundKitDesign,
                [typeof(SetGroundDesignObsoleteCommand)] = TranslateSetGroundObsolete,
                [typeof(SetGroundKitDesignObsoleteCommand)] = TranslateSetGroundObsolete,
                [typeof(SetGroundGroupObsoleteCommand)] = TranslateSetGroundObsolete,
                [typeof(MarchArmyCommand)] = TranslateMarchArmy,
                [typeof(SetArmyPostureCommand)] = TranslateSetArmyPosture,
                [typeof(ReinforceArmyCommand)] = TranslateReinforceArmy,
                [typeof(DisbandArmyCommand)] = TranslateDisbandArmy,
                [typeof(SupportGroundBattleCommand)] = TranslateSupportGroundBattle,
                [typeof(BoardShipCommand)] = TranslateBoardShip,
                [typeof(EmbarkArmyCommand)] = TranslatePlanetfall,
                [typeof(BoardFlotillaCommand)] = TranslateFlotilla,
                [typeof(LeaveFlotillaCommand)] = TranslateFlotilla,
                [typeof(LandTroopsCommand)] = TranslatePlanetfall,
                [typeof(DropPodAssaultCommand)] = TranslatePlanetfall,
            };
        }

        /// <summary>
        /// Translates and dispatches a command that has already been authorized: <paramref name="faction"/>
        /// is the requesting faction entity and <paramref name="commanded"/> the resolved, owned target.
        /// </summary>
        public CommandResult Translate(Entity faction, Entity commanded, GameCommand command)
        {
            // A ship in a refit accepts no new orders. Move to Storage still uninstalls.
            if (command is not UninstallComponentCommand
                && commanded.HasDataBlob<ShipInfoDB>()
                && ShipRefitJob.TryFind(commanded, out _, out _))
                return CommandResult.Reject(ShipRefitJob.InRefit);
            // Nor does a ship queued for scrapping (cancel the job to free it).
            if (command is not UninstallComponentCommand
                && commanded.HasDataBlob<ShipInfoDB>()
                && Recycling.TryFindShip(commanded, out _, out _))
                return CommandResult.Reject(Recycling.QueuedForRecycling);
            // A fleet order would reach that ship through the fleet, so a fleet holding one takes none either,
            // except the housekeeping that lets the player cancel, rename, pause or break the fleet up.
            if (commanded.HasDataBlob<FleetDB>() && !FleetHousekeepingCommands.Contains(command.GetType())
                && LockedFleetMember(commanded) is { } locked)
                return CommandResult.Reject($"{locked.GetName(faction.Id)}: {Recycling.QueuedForRecycling}");

            if (!_translators.TryGetValue(command.GetType(), out var translate))
                return CommandResult.Reject($"Unsupported command: {command.GetType().Name}");

            // One gate (docs/plans/bridge-levels-review.md): Helm for plotted actions, a captain for ship goals, a Flag Bridge for
            // fleet goals. Fire control and housekeeping always pass. The refusal names the cause and the fix.
            var gate = CommandGate.Check(commanded, command);
            if (!gate.Allowed)
                return CommandResult.Reject(gate.Text);

            return translate(faction, commanded, command);
        }

        // ----- helpers -----

        private CommandResult Dispatch(EntityAction order)
            => _game.OrderHandler.HandleOrder(order)
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject("Command rejected by engine validation.");

        // The cancel/pause/standing-order paths mutate the order or standing-order list directly
        // (they have no engine order of their own), so unlike HandleOrder they must signal the
        // change themselves — otherwise the fleet UI wouldn't refresh while paused.
        private static void PublishOrdersChanged(Entity holder)
        {
            OrdersMark.Forget(holder);
            _ = holder.Manager.Game.Messages.Publish(Message.Create(
                MessageTypes.OrdersChanged,
                entityId: holder.Id,
                systemId: holder.Manager.ManagerID,
                factionId: holder.FactionOwnerID));
        }

        // Captain changes are a direct write, same as standing orders: publish so the fleet tree
        // and the personnel roster refresh while the sim is paused.
        private static void PublishPersonnelChanged(Entity ship)
            => _ = ship.Manager.Game.Messages.Publish(Message.Create(
                MessageTypes.PersonnelChanged,
                entityId: ship.Id,
                systemId: ship.Manager.ManagerID,
                factionId: ship.FactionOwnerID));

        // Crew moves are a direct write: publish so the ship and colony views refresh while paused.
        private static void PublishEntityChanged(Entity entity)
            => _ = entity.Manager.Game.Messages.Publish(Message.Create(
                MessageTypes.EntityChanged,
                entityId: entity.Id,
                systemId: entity.Manager.ManagerID,
                factionId: entity.FactionOwnerID));

        /// <summary>A failed goal's message, with a move planner dump reworded into one sentence.</summary>
        CommandResult RejectGoal(Entity faction, Goal goal)
        {
            string? target = TryResolve(goal.TargetEntityID, out var t) && t.TryGetDataBlob<NameDB>(out var name)
                ? name.GetName(faction.Id)
                : null;
            return CommandResult.Reject(MoveRefusalText.Readable(goal.Message, target));
        }

        private bool TryResolve(int entityId, out Entity entity)
            => _game.GlobalManager.TryGetGlobalEntityById(entityId, out entity);

        /// <summary>Finds the node in the faction's command tree whose direct children include
        /// <paramref name="ship"/>. That node is the faction itself when the ship sits on the
        /// faction root, and null when the ship is not in the tree.</summary>
        private static Entity? FindHoldingFleet(Entity fleet, Entity ship)
        {
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) return null;

            foreach (var child in fleetDB.GetChildren())
            {
                if (child == ship) return fleet;
                if (FindHoldingFleet(child, ship) is { } holder) return holder;
            }
            return null;
        }

        // ----- translators -----

        // Fully qualified engine order type: it shares its name with the API DTO.
        private CommandResult TranslateSetFactionStance(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetFactionStanceCommand)command;
            if (commanded.Id != faction.Id)
                return CommandResult.Reject("Stance is set on the faction itself.");
            if (set.OtherFactionId == faction.Id)
                return CommandResult.Reject("A faction cannot set a stance toward itself.");
            if (set.OtherFactionId == Game.NeutralFactionId)
                return CommandResult.Reject("The neutral faction cannot be a stance target.");
            if (!_game.Factions.ContainsKey(set.OtherFactionId))
                return CommandResult.Reject($"Faction {set.OtherFactionId} not found.");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return CommandResult.Reject("Faction has no info.");

            info.Stances[set.OtherFactionId] = set.Stance;
            StanceReaction.OnStanceChanged(_game, faction.Id, set.OtherFactionId, set.Stance);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSetFactionGrant(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetFactionGrantCommand)command;
            if (commanded.Id != faction.Id)
                return CommandResult.Reject("A grant is set on the faction itself.");
            if (set.OtherFactionId == faction.Id)
                return CommandResult.Reject("A faction cannot grant itself.");
            if (set.OtherFactionId == Game.NeutralFactionId)
                return CommandResult.Reject("The neutral faction cannot be a grant target.");
            if (!_game.Factions.ContainsKey(set.OtherFactionId))
                return CommandResult.Reject($"Faction {set.OtherFactionId} not found.");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return CommandResult.Reject("Faction has no info.");
            if (!FactionStanceRules.SetGrant(info, set.OtherFactionId, set.Grant, set.Enabled))
                return CommandResult.Reject("A grant command changes one flag.");

            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private static CommandResult? RejectWithoutLogisticsOffice(Entity commanded)
        {
            if (!commanded.HasDataBlob<LogiBaseDB>())
                return CommandResult.Reject("The colony has no logistics office.");
            return null;
        }

        
        private CommandResult TranslateSetEventHalt(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetEventHaltCommand)command;
            if (commanded.Id != faction.Id)
                return CommandResult.Reject("Event halt is set on the faction itself.");
            if (!Enum.TryParse<EventType>(set.EventType, ignoreCase: false, out var eventType)
                || !Enum.IsDefined(typeof(EventType), eventType))
                return CommandResult.Reject($"Unknown event type '{set.EventType}'.");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.EventLog == null)
                return CommandResult.Reject("Faction has no event log.");

            info.EventLog.SetHaltsOn(eventType, set.Halt);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateNameSystem(Entity faction, Entity commanded, GameCommand command)
        {
            var named = (NameSystemCommand)command;
            if (commanded.Id != faction.Id)
                return CommandResult.Reject("A system is named by the faction itself.");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || !info.KnownSystems.Contains(named.SystemId))
                return CommandResult.Reject("We do not know that system.");
            var system = _game.Systems.FirstOrDefault(s => s.ManagerID == named.SystemId);
            if (system == null)
                return CommandResult.Reject("We do not know that system.");
            if (named.Name != null && named.Name.Trim().Length > NameSystemCommand.MaxNameLength)
                return CommandResult.Reject($"A system name is at most {NameSystemCommand.MaxNameLength} characters.");

            Pulsar4X.Galaxy.SystemNames.Answer(_game, faction.Id, info, system, named.Name);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSetContactPause(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetContactPauseCommand)command;
            if (commanded.Id != faction.Id)
                return CommandResult.Reject("Contact pause is set on the faction itself.");
            if (set.Trait is not (ContactTraits.Known or ContactTraits.Friendly))
                return CommandResult.Reject("A contact pause command changes one trait.");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.EventLog is not FactionEventLog log)
                return CommandResult.Reject("Faction has no event log.");

            log.SetContactPause(set.Trait, set.Pause);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // Tracks live on the faction itself.
        private CommandResult TranslateContactTrack(Entity faction, Entity commanded, GameCommand command)
        {
            if (commanded.Id != faction.Id)
                return CommandResult.Reject("Contacts are tracked by the faction itself.");
            string? error = command is SetContactTrackCommand track
                ? Pulsar4X.Sensors.ContactTracking.SetTracked(faction, track.ContactEntityId, track.Tracked)
                : command is SetContactRangeAlertCommand range
                    ? Pulsar4X.Sensors.ContactTracking.SetRange(faction, range.ContactEntityId, range.RangeTargetId, range.Range_m)
                    : "Unknown tracking command.";
            return error == null ? CommandResult.Ok(Guid.NewGuid().ToString("N")) : CommandResult.Reject(error);
        }

        // Officer comms and the tutorial live on the faction itself.
        private CommandResult TranslateComms(Entity faction, Entity commanded, GameCommand command)
        {
            if (commanded.Id != faction.Id)
                return CommandResult.Reject("Comms commands target the faction itself.");
            DateTime now = _game.TimePulse.GameGlobalDateTime;
            if (command is PostCommsPreviewCommand preview)
            {
                Pulsar4X.Comms.CommsBriefings.Preview(faction, preview.Kind, now);
                return CommandResult.Ok(Guid.NewGuid().ToString("N"));
            }
            string? refusal = command switch
            {
                MarkCommsReadCommand read => Pulsar4X.Comms.FactionComms.MarkRead(faction, read.MessageId),
                DismissCommsCommand dismiss => Pulsar4X.Comms.FactionComms.Dismiss(faction, dismiss.MessageId),
                StartTutorialCommand => Pulsar4X.Comms.TutorialDirector.Start(faction, now),
                AdvanceTutorialCommand advance => Pulsar4X.Comms.TutorialDirector.Advance(faction, advance.StepId, now),
                SkipTutorialCommand => Pulsar4X.Comms.TutorialDirector.Skip(faction),
                FinishTutorialLessonCommand finish => Pulsar4X.Comms.TutorialLessons.Finish(faction, finish.LessonId),
                SkipTutorialLessonCommand skipLesson => Pulsar4X.Comms.TutorialLessons.Skip(faction, skipLesson.LessonId),
                _ => $"Unsupported command: {command.GetType().Name}",
            };
            return refusal == null ? CommandResult.Ok(Guid.NewGuid().ToString("N")) : CommandResult.Reject(refusal);
        }

        private CommandResult TranslateSetMarketPolicy(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetMarketPolicyCommand)command;
            if (RejectWithoutLogisticsOffice(commanded) is { } missing)
                return missing;
            if (string.IsNullOrEmpty(set.CargoId))
                return CommandResult.Reject("Cargo id is required.");
            if (set.Min < 0 || set.Max < 0 || set.Ask < 0 || set.Bid < 0)
                return CommandResult.Reject("Min, max, and prices cannot be negative.");
            if (set.Max < set.Min)
                return CommandResult.Reject("Max cannot be below min.");

            if (!commanded.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
            {
                policy = new ColonyMarketPolicyDB();
                commanded.SetDataBlob(policy);
            }

            policy.Rows[set.CargoId] = new MarketPolicyRow
            {
                CargoId = set.CargoId,
                Min = set.Min,
                Max = set.Max,
                AutoProduce = set.AutoProduce,
                Ask = set.Ask,
                Bid = set.Bid,
            };
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateClearMarketPolicy(Entity faction, Entity commanded, GameCommand command)
        {
            var clear = (ClearMarketPolicyCommand)command;
            if (RejectWithoutLogisticsOffice(commanded) is { } missing)
                return missing;
            if (string.IsNullOrEmpty(clear.CargoId))
                return CommandResult.Reject("Cargo id is required.");

            if (commanded.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
                policy.Rows.Remove(clear.CargoId);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateRunMarket(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectWithoutLogisticsOffice(commanded) is { } missing)
                return missing;

            AgentProcessor.AssignGoal(commanded, new Goal(GoalType.RunMarket));
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSupplyLocal(Entity faction, Entity commanded, GameCommand command)
        {
            var supply = (SupplyLocalCommand)command;
            if (!commanded.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("The target is not a colony.");
            if (commanded.FactionOwnerID != faction.Id)
                return CommandResult.Reject("The colony is not yours.");
            if (RejectWithoutLogisticsOffice(commanded) is { } missing)
                return missing;

            var goal = new Goal(GoalType.SupplyLocal)
            {
                SupplyMode = supply.Mode,
                Name = supply.Mode switch
                {
                    SupplyMode.Balance => "Balance",
                    SupplyMode.Stockpile => "Stockpile",
                    _ => "Run markets",
                },
            };
            AgentProcessor.AssignGoal(commanded, goal);
            return CommandResult.Ok(goal.Id);
        }

        /// <summary>
        /// Turning it on also lets go of a cancelled order, so the ship looks for work again. Turning it off lets the job in hand finish.
        /// </summary>
        private CommandResult TranslateSetCaptainsInitiative(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetCaptainsInitiativeCommand)command;
            if (!commanded.HasDataBlob<ShipInfoDB>())
                return CommandResult.Reject("Captain's initiative is set on one ship.");
            if (set.Enabled && RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;

            if (!commanded.TryGetDataBlob<GoalsDB>(out var goals))
            {
                if (!set.Enabled)
                    return CommandResult.Ok(Guid.NewGuid().ToString("N"));
                goals = new GoalsDB();
                commanded.SetDataBlob(goals);
            }
            goals.CaptainsInitiative = set.Enabled;
            if (set.Enabled && goals.ActiveGoal is null or { Status: GoalStatus.Completed or GoalStatus.Failed })
            {
                if (goals.GivenGoal is { PlayerCancelled: true })
                    goals.GivenGoal = null;
                AgentProcessor.RunAgentNow(commanded);
            }
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateTrade(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;
            if (!commanded.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject("The ship has no cargo storage.");

            var goal = new Goal(GoalType.Trade);
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        private CommandResult TranslateFreighter(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;
            if (!commanded.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject("The ship has no cargo storage.");

            var goal = new Goal(GoalType.Freighter);
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        private CommandResult TranslatePassengers(Entity faction, Entity commanded, GameCommand command)
        {
            var passengers = (PassengersCommand)command;
            if (commanded.HasDataBlob<FleetDB>())
                return CommandResult.Reject("Passengers is one ship.");
            if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;
            if (!PassengerPlan.HasBerths(commanded))
                return CommandResult.Reject(PassengerPlan.NoBerths);

            var goal = new Goal(GoalType.Passengers);
            if (PassengerRoute(faction, commanded, passengers.SourceId, passengers.DestId, goal) is { } badRoute)
                return badRoute;
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        private CommandResult TranslateFleetPassengers(Entity faction, Entity commanded, GameCommand command)
        {
            var passengers = (FleetPassengersCommand)command;
            if (RejectUnlessFleet(commanded) is { } notFleet)
                return notFleet;

            var goal = new Goal(GoalType.FleetPassengers);
            if (PassengerRoute(faction, commanded, passengers.SourceId, passengers.DestId, goal) is { } badRoute)
                return badRoute;
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        /// <summary>
        /// A passenger order's fixed route, written onto <paramref name="goal"/>. Both ids -1 leaves the goal free-roaming. Null when
        /// the route is fine, else the refusal: two colonies, both inside the unit's logistics reach, both ones it may trade with.
        /// </summary>
        private CommandResult? PassengerRoute(Entity faction, Entity commanded, int sourceId, int destId, Goal goal)
        {
            if (sourceId < 0 && destId < 0)
                return null;
            if (!TryResolve(sourceId, out var source) || !TryResolve(destId, out var dest)
                || !LogisticsSpan.ContractReaches(commanded, source, dest))
                return RejectTradeReach(commanded);
            if (source.Id == dest.Id || !source.HasDataBlob<ColonyInfoDB>() || !dest.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("A passenger route needs two colonies.");
            if (Logistics.SameBody.Is(source, dest))
                return CommandResult.Reject(PassengerPlan.SameBodyRoute);
            if (!FactionStanceRules.CanTrade(_game, faction.Id, source.FactionOwnerID)
                || !FactionStanceRules.CanTrade(_game, faction.Id, dest.FactionOwnerID))
                return CommandResult.Reject("Trade is not mutual.");
            goal.FixedPassengerRoute = true;
            goal.SourceEntityId = source.Id;
            goal.DestEntityId = dest.Id;
            goal.TargetEntityID = ColonyAnchor(dest);
            return null;
        }

        private CommandResult TranslateFleetTrade(Entity faction, Entity commanded, GameCommand command)
        {
            var trade = (FleetTradeCommand)command;
            if (RejectUnlessFleet(commanded) is { } notFleet)
                return notFleet;
            if (!InLogisticsReach(commanded, trade.BodyId))
                return RejectTradeReach(commanded);

            var goal = new Goal(GoalType.FleetTrade) { TargetEntityID = trade.BodyId };
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        private CommandResult TranslateFleetFreighter(Entity faction, Entity commanded, GameCommand command)
        {
            var haul = (FleetFreighterCommand)command;
            if (RejectUnlessFleet(commanded) is { } notFleet)
                return notFleet;
            if (!InLogisticsReach(commanded, haul.BodyId))
                return RejectTradeReach(commanded);

            var goal = new Goal(GoalType.FleetFreighter) { TargetEntityID = haul.BodyId };
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        private CommandResult TranslateFleetHaulContract(Entity faction, Entity commanded, GameCommand command)
        {
            var haul = (FleetHaulContractCommand)command;
            if (RejectUnlessFleet(commanded) is { } notFleet)
                return notFleet;
            if (string.IsNullOrEmpty(haul.CargoId))
                return CommandResult.Reject("Cargo id is required.");
            if (!TryResolve(haul.SourceId, out var source) || !TryResolve(haul.DestId, out var dest)
                || !LogisticsSpan.ContractReaches(commanded, source, dest))
                return RejectTradeReach(commanded);
            if (source.Id == dest.Id
                || !source.HasDataBlob<ColonyInfoDB>()
                || !dest.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("The contract needs two colonies.");
            if (source.FactionOwnerID != commanded.FactionOwnerID || dest.FactionOwnerID != commanded.FactionOwnerID)
                return CommandResult.Reject("The colony is not yours.");

            int anchor = dest.Id;
            if (dest.TryGetDataBlob<ColonyInfoDB>(out var colony)
                && colony.PlanetEntity != null
                && colony.PlanetEntity.IsValid)
                anchor = colony.PlanetEntity.Id;

            var goal = new Goal(GoalType.FleetFreighter)
            {
                CargoId = haul.CargoId,
                SourceEntityId = source.Id,
                DestEntityId = dest.Id,
                TargetEntityID = anchor,
            };
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        private CommandResult TranslateMoveGoods(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;
            var cmd = (MoveGoodsCommand)command;
            if (RejectOwnHaul(faction, commanded, cmd.SourceId, cmd.DestId, cmd.Items, out var lines) is { } bad)
                return bad;
            if (!PairReaches(commanded, cmd.SourceId, cmd.DestId))
                return RejectTradeReach(commanded);
            var goal = new Goal(GoalType.MoveGoods)
            {
                Name = "Move goods",
                SourceEntityId = cmd.SourceId,
                DestEntityId = cmd.DestId,
                MoveGoodsLines = lines,
                PackInDropPods = cmd.PackInDropPods,
            };
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        private CommandResult TranslateBootstrapColony(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;
            var cmd = (BootstrapColonyCommand)command;
            if (commanded.HasDataBlob<FleetDB>() || !commanded.HasDataBlob<ShipInfoDB>())
                return CommandResult.Reject("Bootstrap colony is one ship.");
            if (!commanded.TryGetDataBlob<LocalConstructionDB>(out var bay) || bay.PointsPerDay <= 0)
                return CommandResult.Reject("The ship has no Construction Bay.");
            if (!commanded.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject("The ship has no cargo storage.");
            if (!TryResolve(cmd.SourceId, out var source) || !TryResolve(cmd.DestId, out var dest))
                return CommandResult.Reject("the colony is gone.");
            if (RejectWarehouse(faction, source) is { } sourceBad)
                return sourceBad;
            if (RejectWarehouse(faction, dest) is { } destBad)
                return destBad;
            if (source.Id == dest.Id)
                return CommandResult.Reject("Pick two different colonies.");
            if (cmd.Crates == null || cmd.Crates.Count == 0)
                return CommandResult.Reject("Nothing to build.");

            if (RejectCrates(faction, cmd.Crates, out var crates) is { } crateBad)
                return crateBad;

            if (!PairReaches(commanded, cmd.SourceId, cmd.DestId))
                return RejectTradeReach(commanded);
            // Construction bay seeding 1219: the bay's team shuttles down and back up; nothing lifts off Mars without a Spaceport.
            if (BootstrapColonyPlan.NeverReaches(dest))
                return CommandResult.Reject(LocalConstructionProcessor.BayNeedsSpaceport(dest.GetName(faction.Id)));
            var goal = new Goal(GoalType.BootstrapColony)
            {
                Name = "Bootstrap colony",
                SourceEntityId = cmd.SourceId,
                DestEntityId = cmd.DestId,
                TargetEntityID = cmd.DestId,
                BootstrapCrates = crates,
            };
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        /// <summary>Every requested design is a crate-able facility of this faction, with a positive count.</summary>
        static CommandResult? RejectCrates(Entity faction, IReadOnlyList<BootstrapCrateRequest> requests, out List<BootstrapCrateLine> crates)
        {
            crates = new List<BootstrapCrateLine>();
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            foreach (var request in requests)
            {
                if (request.Count <= 0)
                    return CommandResult.Reject("Crate counts must be positive.");
                if (!info.ComponentDesigns.TryGetValue(request.DesignId, out var design))
                    return CommandResult.Reject($"Unknown design {request.DesignId}.");
                if (!LocalConstructionJob.IsCrate(design))
                    return CommandResult.Reject($"{design.Name} is not a crate-able facility.");
                crates.Add(new BootstrapCrateLine { DesignId = request.DesignId, Count = request.Count });
            }
            return null;
        }

        private CommandResult TranslateFleetBootstrap(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectUnlessFleet(commanded) is { } notFleet)
                return notFleet;
            var cmd = (FleetBootstrapCommand)command;
            if (!TryResolve(cmd.SourceId, out var source) || !TryResolve(cmd.DestId, out var dest))
                return CommandResult.Reject("the colony is gone.");
            if (RejectWarehouse(faction, source) is { } sourceBad)
                return sourceBad;
            if (RejectWarehouse(faction, dest) is { } destBad)
                return destBad;
            if (source.Id == dest.Id)
                return CommandResult.Reject("Pick two different colonies.");
            if (cmd.Crates == null || cmd.Crates.Count == 0)
                return CommandResult.Reject("Nothing to build.");
            if (RejectCrates(faction, cmd.Crates, out var listed) is { } crateBad)
                return crateBad;

            // The list order is the priority. A design named twice keeps its first place and the counts add up.
            var crates = new List<BootstrapCrateLine>();
            foreach (var line in listed)
            {
                var same = crates.Find(c => c.DesignId == line.DesignId);
                if (same != null)
                    same.Count += line.Count;
                else
                    crates.Add(line);
            }

            if (!PairReaches(commanded, cmd.SourceId, cmd.DestId))
                return RejectTradeReach(commanded);
            var siteBuilds = new List<BootstrapCrateLine>();
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var designs = factionInfo.ComponentDesigns;
            foreach (var request in cmd.SiteBuilds ?? Array.Empty<BootstrapCrateRequest>())
            {
                if (request.Count <= 0)
                    return CommandResult.Reject("Site build counts must be positive.");
                if (!designs.TryGetValue(request.DesignId, out var design))
                    return CommandResult.Reject($"Unknown design {request.DesignId}.");
                if (!LocalConstructionJob.IsSiteOnly(design))
                    return CommandResult.Reject($"{design.Name} is not a site-only facility. List crates under crates.");
                if (LocalConstructionJob.ResearchRefusal(factionInfo, design) is { } unresearched)
                    return CommandResult.Reject(unresearched);
                var same = siteBuilds.Find(c => c.DesignId == request.DesignId);
                if (same != null)
                    same.Count += request.Count;
                else
                    siteBuilds.Add(new BootstrapCrateLine { DesignId = request.DesignId, Count = request.Count });
            }

            if (RejectInfrastructure(faction, source, dest, cmd.InfrastructureDesignId, crates, out var infrastructureId) is { } infraBad)
                return infraBad;

            var goal = new Goal(GoalType.FleetBootstrap)
            {
                Name = "Bootstrap",
                SourceEntityId = cmd.SourceId,
                DestEntityId = cmd.DestId,
                TargetEntityID = cmd.DestId,
                BootstrapCrates = crates,
                BootstrapSiteBuilds = siteBuilds,
                BootstrapInfrastructureId = infrastructureId,
            };

            // Seal last, after every other rejection (decision 15). The packages hold the crates and the resources
            // until the fleet loads them. Any later failure gives them back.
            if (!BootstrapPackage.TrySeal(commanded, goal, source, dest, out var packages, out var sealReason))
                return CommandResult.Reject(sealReason);
            goal.BootstrapPackageIds = packages.Select(p => p.UniqueID).ToList();

            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
            {
                BootstrapPackage.ReleaseAll(commanded.Manager.Game, goal);
                return RejectGoal(faction, goal);
            }
            return CommandResult.Ok(goal.Id);
        }

        /// <summary>
        /// The infrastructure check of the fleet Bootstrap order (decision 18). It runs only when the list has an
        /// infrastructure line, and reads the source cargo only. The designs in the source cargo that cover the
        /// destination body's gravity, pressure and temperature are the fits, and none is a rejection, whatever the player
        /// picked. The player's design is used as picked, and a null pick is the best fit. Every infrastructure
        /// line of the list becomes one line of the chosen design, at the first infrastructure line's place.
        /// </summary>
        static CommandResult? RejectInfrastructure(Entity faction, Entity source, Entity dest, string? picked,
            List<BootstrapCrateLine> crates, out string infrastructureId)
        {
            infrastructureId = "";
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var designs = factionFactionInfoDB.ComponentDesigns;
            bool IsInfrastructure(string id) => designs.TryGetValue(id, out var d) && InfrastructureSuitability.WindowOf(d) != null;
            int first = crates.FindIndex(c => IsInfrastructure(c.DesignId));
            if (first < 0)
                return null;

            var (gravity, pressure, temperature) = InfrastructureSuitability.ClimateOf(dest);
            var candidates = InfrastructureSuitability.InStock(source)
                .Select(d => (d.UniqueID, InfrastructureSuitability.WindowOf(d)!))
                .ToList();
            var best = InfrastructureFit.Best(candidates, gravity, pressure, temperature);
            if (best == null)
            {
                string planet = dest.TryGetDataBlob<ColonyInfoDB>(out var colony) && colony.PlanetEntity.IsValid
                    ? colony.PlanetEntity.GetName(faction.Id) : dest.GetName(faction.Id);
                return CommandResult.Reject(InfrastructureFit.NoFitMessage(planet));
            }

            string chosen = best;
            if (!string.IsNullOrEmpty(picked))
            {
                if (!IsInfrastructure(picked))
                    return CommandResult.Reject($"Unknown infrastructure design {picked}.");
                chosen = picked;
            }

            int total = crates.Where(c => IsInfrastructure(c.DesignId)).Sum(c => c.Count);
            crates.RemoveAll(c => IsInfrastructure(c.DesignId));
            crates.Insert(Math.Min(first, crates.Count), new BootstrapCrateLine { DesignId = chosen, Count = total });
            infrastructureId = chosen;
            return null;
        }

        private CommandResult TranslateQueueMoveGoods(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectPlotOnCaptainOrFleet(commanded) is { } rejected)
                return rejected;
            var cmd = (QueueMoveGoodsCommand)command;
            if (RejectOwnHaul(faction, commanded, cmd.SourceId, cmd.DestId, cmd.Items, out var lines) is { } bad)
                return bad;

            if (!TryResolve(cmd.SourceId, out var source))
                return CommandResult.Reject("the colony is gone.");

            var actions = new List<EntityAction>();
            if (SurfaceLaunch.NoSpaceportReason(source, commanded, faction.Id) is { } noLift)
                return CommandResult.Reject(noLift);
            if (!MarketExchangeAction.InRange(commanded, source))
            {
                if (!MoveGoodsPlan.TryMoveIntoRange(commanded, source, out var moves, out var reason))
                    return CommandResult.Reject(string.IsNullOrEmpty(reason) ? "out of range" : reason);
                actions.AddRange(moves);
            }
            actions.Add(LoadGoodsAction.Create(commanded, cmd.SourceId, cmd.DestId, lines, plotDestination: true, packInDropPods: cmd.PackInDropPods));
            return DispatchActions(actions, "Nothing to move.");
        }

        private CommandResult TranslateLoadGoods(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectPlotOnCaptainOrFleet(commanded) is { } rejected)
                return rejected;
            var cmd = (LoadGoodsCommand)command;
            if (!commanded.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject("The ship has no cargo storage.");
            if (!TryResolve(cmd.ColonyId, out var colony))
                return CommandResult.Reject("the colony is gone.");
            if (RejectWarehouse(faction, colony) is { } bad)
                return bad;
            if (!MarketExchangeAction.InRange(commanded, colony) || SurfaceLaunch.Rate(colony, commanded) <= 0)
                return CommandResult.Reject(SurfaceLaunch.BlockedReason(colony, commanded, faction.Id) ?? "out of range");
            if (RejectLines(colony, cmd.Items, aboard: false, out var lines) is { } linesBad)
                return linesBad;
            return Dispatch(LoadGoodsAction.Create(commanded, colony.Id, 0, lines, plotDestination: false, packInDropPods: cmd.PackInDropPods));
        }


        private CommandResult TranslateWait(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectPlotOnCaptainOrFleet(commanded) is { } rejected)
                return rejected;
            if (!commanded.HasDataBlob<ActionQueueDB>())
                return CommandResult.Reject("The entity has no order queue.");

            WaitOrder order;
            switch (command)
            {
                case WaitUntilCommand until:
                    order = WaitOrder.UntilDate(commanded, until.Until);
                    break;
                case WaitForDurationCommand duration:
                    if (duration.DurationSeconds < 0)
                        return CommandResult.Reject("The wait cannot be negative.");
                    order = WaitOrder.ForDuration(commanded, TimeSpan.FromSeconds(duration.DurationSeconds));
                    break;
                case WaitForStockCommand stock:
                    if (stock.Units <= 0)
                        return CommandResult.Reject("Transfer amounts must be positive.");
                    if (!TryResolve(stock.ColonyId, out var colony))
                        return CommandResult.Reject("the colony is gone.");
                    if (RejectWarehouse(faction, colony) is { } bad)
                        return bad;
                    if (!LoadStock.TryResolveCargo(colony, stock.ItemId, out _)
                        && !LoadStock.TryResolveCargo(commanded, stock.ItemId, out _))
                        return CommandResult.Reject($"Cargo item {stock.ItemId} is not in the source's storage.");
                    order = WaitOrder.UntilColonyHas(commanded, colony.Id, stock.ItemId, stock.Units);
                    break;
                default:
                    return CommandResult.Reject("Unsupported command: " + command.GetType().Name);
            }
            return Dispatch(order);
        }

        private CommandResult TranslateUnloadGoods(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectPlotOnCaptainOrFleet(commanded) is { } rejected)
                return rejected;
            var cmd = (UnloadGoodsCommand)command;
            if (!commanded.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject("The ship has no cargo storage.");
            if (!TryResolve(cmd.ColonyId, out var colony))
                return CommandResult.Reject("the colony is gone.");
            if (RejectWarehouse(faction, colony) is { } bad)
                return bad;
            if (RejectLines(commanded, cmd.Items, aboard: true, out var lines) is { } linesBad)
                return linesBad;
            // Cargo drop pods 1219: packed cargo is asked for in its goods' units; the unload takes it in whole packs, and it alone (with
            // the other drop pods) can be dropped onto a colony with no Spaceport.
            foreach (var line in lines)
            {
                if (MoveGoodsPlan.TryCargo(commanded, line.ItemId, out var aboard) && aboard is PackedCargo packed)
                {
                    line.ItemId = packed.Contents.ID;
                    line.Packed = true;
                }
            }
            bool podsOnly = MoveGoodsPlan.AboardAreDropPods(commanded, lines, useLoaded: false);
            if (!(podsOnly && DropPods.CanDrop(commanded, colony))
                && (!MarketExchangeAction.InRange(commanded, colony) || SurfaceLaunch.Rate(commanded, colony) <= 0))
                return CommandResult.Reject((podsOnly ? DropPods.WhyNot(commanded, colony, faction.Id) : null)
                    ?? SurfaceLaunch.BlockedReason(commanded, colony, faction.Id) ?? "out of range");
            return Dispatch(UnloadGoodsAction.Create(commanded, colony.Id, lines));
        }

        private CommandResult TranslateFleetMoveGoods(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectUnlessFleet(commanded) is { } notFleet)
                return notFleet;
            var cmd = (FleetMoveGoodsCommand)command;
            if (RejectOwnHaul(faction, commanded, cmd.SourceId, cmd.DestId, cmd.Items, out var lines) is { } bad)
                return bad;
            if (!PairReaches(commanded, cmd.SourceId, cmd.DestId))
                return RejectTradeReach(commanded);
            var goal = new Goal(GoalType.FleetMoveGoods)
            {
                Name = "Move goods",
                SourceEntityId = cmd.SourceId,
                DestEntityId = cmd.DestId,
                MoveGoodsLines = lines,
                PackInDropPods = cmd.PackInDropPods,
            };
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        /// <summary>
        /// Both ends are owned colonies with a warehouse. Lines are read from the source warehouse.
        /// A fleet has no hold of its own, so the cargo-storage check is the ship's.
        /// </summary>
        private CommandResult? RejectOwnHaul(
            Entity faction, Entity commanded, int sourceId, int destId,
            IReadOnlyList<CargoTransferItem> items, out List<MoveGoodsLine> lines)
        {
            lines = new List<MoveGoodsLine>();
            if (!commanded.HasDataBlob<FleetDB>() && !commanded.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject("The ship has no cargo storage.");
            if (!TryResolve(sourceId, out var source) || !TryResolve(destId, out var dest))
                return CommandResult.Reject("the colony is gone.");
            if (RejectWarehouse(faction, source) is { } sourceBad)
                return sourceBad;
            if (RejectWarehouse(faction, dest) is { } destBad)
                return destBad;
            if (source.Id == dest.Id)
                return CommandResult.Reject("Pick two different colonies.");
            if (RejectLines(source, items, aboard: false, out lines) is { } linesBad)
                return linesBad;
            return null;
        }

        /// <summary>
        /// Multi-faction phase 2: own warehouse goods between two of the faction's colonies on one body move now,
        /// with no ship and no fee. Lines clamp to the source's stock and the destination's free space.
        /// </summary>
        private CommandResult TranslateMoveGoodsSameBody(Entity faction, Entity commanded, GameCommand command)
        {
            var move = (MoveGoodsSameBodyCommand)command;
            if (RejectWarehouse(faction, commanded) is { } sourceBad)
                return sourceBad;
            if (!TryResolve(move.DestId, out var dest))
                return CommandResult.Reject("the colony is gone.");
            if (RejectWarehouse(faction, dest) is { } destBad)
                return destBad;
            if (dest.Id == commanded.Id)
                return CommandResult.Reject("Pick two different colonies.");
            if (!SameBody.Is(commanded, dest))
                return CommandResult.Reject("The colonies are not on the same body.");
            if (RejectLines(commanded, move.Items, aboard: false, out _) is { } linesBad)
                return linesBad;
            var lines = new List<(ICargoable item, long units)>();
            foreach (var item in move.Items)
            {
                MoveGoodsPlan.TryCargo(commanded, item.CargoItemId, out var cargo);
                lines.Add((cargo, item.Units));
            }
            var moved = SameBody.Move(commanded, dest, lines);
            if (moved.Sum() <= 0)
                return CommandResult.Reject("Nothing moved: no stock or no room.");
            return CommandResult.Ok("");
        }

        /// <summary>ADA-352: the launch fuel of the faction's own colony's Spaceport, or of one of its pads.</summary>
        private CommandResult TranslateSpaceportFuel(Entity faction, Entity commanded, GameCommand command)
        {
            if (!commanded.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("Not a colony.");
            if (commanded.FactionOwnerID != faction.Id)
                return CommandResult.Reject("The colony is not yours.");
            string? refusal = command is SetLaunchPadFuelCommand pad
                ? Pulsar4X.Storage.SpaceportFuel.SetPadFuel(commanded, pad.PadId, pad.FuelId)
                : Pulsar4X.Storage.SpaceportFuel.SetFuel(commanded, ((SetSpaceportFuelCommand)command).FuelId);
            return refusal == null ? CommandResult.Ok("") : CommandResult.Reject(refusal);
        }

        /// <summary>How the faction's own colony's Spaceport and its shuttles look.</summary>
        private CommandResult TranslateSpaceportStyle(Entity faction, Entity commanded, GameCommand command)
        {
            if (!commanded.TryGetDataBlob<ColonyInfoDB>(out var info))
                return CommandResult.Reject("Not a colony.");
            if (commanded.FactionOwnerID != faction.Id)
                return CommandResult.Reject("The colony is not yours.");
            var style = ((SetSpaceportStyleCommand)command).Style;
            if (!Enum.IsDefined(style))
                return CommandResult.Reject("Not a Spaceport style.");
            info.SpaceportStyle = style;
            return CommandResult.Ok("");
        }

        /// <summary>Multi-faction phase 5: workforce commands on the faction's own colony.</summary>
        private CommandResult TranslateStaff(Entity faction, Entity commanded, GameCommand command)
        {
            if (!commanded.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("Not a colony.");
            if (commanded.FactionOwnerID != faction.Id)
                return CommandResult.Reject("The colony is not yours.");
            string? refusal;
            switch (command)
            {
                case SetStaffTargetCommand t:
                    Pulsar4X.Colonies.Workforce.SetTarget(commanded, t.Target);
                    return CommandResult.Ok("");
                case SetColonyWageLevelCommand w:
                    Pulsar4X.Colonies.Workforce.SetWageLevel(commanded, w.WageLevel);
                    return CommandResult.Ok("");
                case ContractStaffCommand c:
                    if (!TryResolve(c.BlocColonyId, out var bloc) || !bloc.HasDataBlob<ColonyInfoDB>())
                        return CommandResult.Reject("the bloc colony is gone.");
                    refusal = Pulsar4X.Colonies.Workforce.TryContract(commanded, bloc, c.Count);
                    break;
                case RelocateCommutersCommand r:
                    if (!TryResolve(r.BlocColonyId, out var from) || !from.HasDataBlob<ColonyInfoDB>())
                        return CommandResult.Reject("the bloc colony is gone.");
                    refusal = Pulsar4X.Colonies.Workforce.TryRelocateCommuters(commanded, from, r.Count);
                    break;
                default:
                    return CommandResult.Reject("Unknown workforce command.");
            }
            return refusal == null ? CommandResult.Ok("") : CommandResult.Reject(refusal);
        }

        /// <summary>Multi-faction phase 8: crew market commands on the faction's own colony.</summary>
        private CommandResult TranslateCrewMarket(Entity faction, Entity commanded, GameCommand command)
        {
            if (!commanded.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("Not a colony.");
            if (commanded.FactionOwnerID != faction.Id)
                return CommandResult.Reject("The colony is not yours.");
            string? refusal;
            switch (command)
            {
                case ListCrewCommand l:
                    refusal = Pulsar4X.Colonies.CrewMarket.TryList(commanded, l.Listed, l.Reserve, l.Ask);
                    break;
                case BuyCrewCommand b:
                    if (!TryResolve(b.SellerColonyId, out var seller) || !seller.HasDataBlob<ColonyInfoDB>())
                        return CommandResult.Reject("The seller's colony is gone.");
                    refusal = Pulsar4X.Colonies.CrewMarket.TryBuy(commanded, seller, b.SpeciesId, b.Count);
                    break;
                default:
                    return CommandResult.Reject("Unknown crew market command.");
            }
            return refusal == null ? CommandResult.Ok("") : CommandResult.Reject(refusal);
        }

        /// <summary>Discharges idle crew from the faction's own colony pool back into its population.</summary>
        private CommandResult TranslateDischargeCrew(Entity faction, Entity commanded, GameCommand command)
        {
            var discharge = (DischargeCrewCommand)command;
            if (!commanded.TryGetDataBlob<ColonyInfoDB>(out var info))
                return CommandResult.Reject("Not a colony.");
            if (commanded.FactionOwnerID != faction.Id)
                return CommandResult.Reject("The colony is not yours.");
            if (discharge.Count == 0 || discharge.Count < -1)
                return CommandResult.Reject("Discharge at least one crew, or -1 for everyone.");
            var pool = ColonyCrewPoolDB.Of(commanded);
            if (pool.Total <= 0)
                return CommandResult.Reject("The colony's crew pool is empty.");
            pool.Discharge(info, discharge.Count < 0 ? pool.Total : discharge.Count);
            PublishEntityChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        /// <summary>Dismisses a named leader into the free-agent pool.</summary>
        private CommandResult TranslateDismissCommander(Entity faction, Entity commanded, GameCommand command)
        {
            var refusal = Pulsar4X.People.FreeAgentPool.Dismiss(_game, faction, commanded);
            if (refusal != null)
                return CommandResult.Reject(refusal);
            PublishPersonnelChanged(faction);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        /// <summary>Hires a free agent into the requesting faction.</summary>
        private CommandResult TranslateHireFreeAgent(Entity faction, Entity commanded, GameCommand command)
        {
            var hire = (HireFreeAgentCommand)command;
            if (commanded.Id != faction.Id)
                return CommandResult.Reject("Hire a free agent through your own faction.");
            var refusal = Pulsar4X.People.FreeAgentPool.Hire(_game, faction, hire.CommanderId);
            if (refusal != null)
                return CommandResult.Reject(refusal);
            PublishPersonnelChanged(faction);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        static CommandResult? RejectWarehouse(Entity faction, Entity colony)
        {
            if (!colony.HasDataBlob<ColonyInfoDB>() || !colony.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject("The colony has no warehouse.");
            if (colony.FactionOwnerID != faction.Id)
                return CommandResult.Reject("The colony is not yours.");
            return null;
        }

        static CommandResult? RejectLines(
            Entity storeEntity, IReadOnlyList<CargoTransferItem> items, bool aboard, out List<MoveGoodsLine> lines)
        {
            lines = new List<MoveGoodsLine>();
            if (items == null || items.Count == 0)
                return CommandResult.Reject("Nothing to move.");
            if (!storeEntity.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject(aboard ? "The ship has no cargo storage." : "The colony has no warehouse.");
            foreach (var item in items)
            {
                if (item.Units <= 0)
                    return CommandResult.Reject("Transfer amounts must be positive.");
                if (!MoveGoodsPlan.TryCargo(storeEntity, item.CargoItemId, out _))
                {
                    // A load may wait for stock that is in production, so the
                    // item only has to be a known cargo type, not already in the warehouse.
                    if (aboard || !LoadStock.TryResolveCargo(storeEntity, item.CargoItemId, out _))
                    {
                        return CommandResult.Reject(aboard
                            ? $"Cargo item {item.CargoItemId} is not aboard."
                            : $"Cargo item {item.CargoItemId} is not in the source's storage.");
                    }
                }
                lines.Add(new MoveGoodsLine { ItemId = item.CargoItemId, Requested = item.Units });
            }
            return null;
        }

        private static CommandResult? RejectUnlessFleet(Entity commanded)
            => commanded.HasDataBlob<FleetDB>()
                ? null
                : CommandResult.Reject("The commanded entity is not a fleet.");

        private bool InLogisticsReach(Entity fleet, int entityId)
        {
            if (!TryResolve(entityId, out var entity) || entity.Manager == null)
                return false;
            var span = LogisticsSpan.Of(fleet);
            if (CommandSpan.CrossesJumps(span))
                return LogisticsSpan.ReachesManager(fleet, entity.Manager);
            if (entity.Manager != fleet.Manager)
                return false;
            if (span == CommandSpanKind.System)
                return true;
            return entity.TryGetDataBlob<PositionDB>(out var pos) && pos.Parent != null;
        }

        private bool PairReaches(Entity commanded, int sourceId, int destId)
            => TryResolve(sourceId, out var source)
                && TryResolve(destId, out var dest)
                && LogisticsSpan.ContractReaches(commanded, source, dest);

        private CommandResult TranslateSetMarketListing(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetMarketListingCommand)command;
            if (RejectWithoutLogisticsOffice(commanded) is { } missing)
                return missing;
            if (string.IsNullOrEmpty(set.CargoId))
                return CommandResult.Reject("Cargo id is required.");
            if (set.SellQuantity < 0 || set.BuyQuantity < 0 || set.Reserve < 0 || set.Ask < 0 || set.Bid < 0)
                return CommandResult.Reject("Prices and quantities cannot be negative.");
            if (!OwnerCargo(commanded, set.CargoId))
                return CommandResult.Reject("Unknown cargo id.");

            var posted = MarketBook.SetListing(commanded, new MarketListing
            {
                CargoId = set.CargoId,
                SellQuantity = set.SellQuantity,
                Ask = set.Ask,
                BuyQuantity = set.BuyQuantity,
                Bid = set.Bid,
                Reserve = set.Reserve,
            });
            if (!posted)
                return CommandResult.Reject("The logistics office is at capacity.");

            UpsertListingPolicy(commanded, set.CargoId, set.Reserve, set.Ask, set.Bid);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateClearMarketListing(Entity faction, Entity commanded, GameCommand command)
        {
            var clear = (ClearMarketListingCommand)command;
            if (RejectWithoutLogisticsOffice(commanded) is { } missing)
                return missing;
            if (string.IsNullOrEmpty(clear.CargoId))
                return CommandResult.Reject("Cargo id is required.");

            MarketBook.RemoveListing(commanded, clear.CargoId);
            if (commanded.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
                policy.Rows.Remove(clear.CargoId);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSetIntelListing(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetIntelListingCommand)command;
            if (RejectWithoutLogisticsOffice(commanded) is { } missing)
                return missing;
            if (!IntelBook.TrySet(commanded, set.Kind, set.Subject, set.Ask, set.ForSale, out var reason))
                return CommandResult.Reject(reason);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateClearIntelListing(Entity faction, Entity commanded, GameCommand command)
        {
            var clear = (ClearIntelListingCommand)command;
            if (RejectWithoutLogisticsOffice(commanded) is { } missing)
                return missing;
            if (string.IsNullOrEmpty(clear.Subject))
                return CommandResult.Reject("Subject is required.");
            // A haul row is a sealed shipment. Taking the row down cancels the shipment, or the goods stay sealed.
            if (clear.Kind == IntelKind.Haul)
            {
                if (!ShipmentBook.TryCancel(commanded, clear.Subject, out var cancelReason))
                    return CommandResult.Reject(cancelReason);
                return CommandResult.Ok(Guid.NewGuid().ToString("N"));
            }
            IntelBook.Remove(commanded, clear.Kind, clear.Subject);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        /// <summary>
        /// The commanded entity is the buying office. The goods come from <c>SellerId</c>'s warehouse
        /// (a buy) or are sold into the office's bids (<c>FillBid</c>, the session owns the seller).
        /// </summary>
        private CommandResult TranslateSealShipment(Entity faction, Entity commanded, GameCommand command)
        {
            var seal = (SealShipmentCommand)command;
            if (RejectWithoutLogisticsOffice(commanded) is { } missing)
                return missing;
            if (!TryResolve(seal.SellerId, out var seller) || !seller.HasDataBlob<ColonyInfoDB>()
                || !seller.HasDataBlob<CargoStorageDB>() || !seller.HasDataBlob<LogiBaseDB>())
                return CommandResult.Reject("The seller has no warehouse.");
            if (!commanded.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("The buyer is not a colony.");
            if (seller.Id == commanded.Id)
                return CommandResult.Reject("Pick two different colonies.");
            if (seal.FillBid)
            {
                if (seller.FactionOwnerID != faction.Id)
                    return CommandResult.Reject("The colony is not yours.");
            }
            else if (commanded.FactionOwnerID != faction.Id)
                return CommandResult.Reject("The colony is not yours.");
            if (seal.Items == null || seal.Items.Count == 0)
                return CommandResult.Reject("Nothing to move.");
            var wanted = new List<(ICargoable item, long units)>();
            foreach (var item in seal.Items)
            {
                if (item.Units <= 0)
                    return CommandResult.Reject("Transfer amounts must be positive.");
                if (!TryCargoByUniqueId(seller, item.CargoId, out var cargo))
                    return CommandResult.Reject($"Cargo item {item.CargoId} is not in the source's storage.");
                wanted.Add((cargo, item.Units));
            }
            if (!ShipmentBook.TrySealMarket(commanded, seller, seal.FillBid, wanted, seal.Fee, out var made, out var reason))
                return CommandResult.Reject(reason);
            // A same-body buy settles at once and posts no shipment (multi-faction phase 2).
            return CommandResult.Ok(made.Count > 0 ? made[0].UniqueID : "");
        }

        static bool TryCargoByUniqueId(Entity holder, string cargoId, out ICargoable cargo)
        {
            cargo = null!;
            if (string.IsNullOrEmpty(cargoId) || !holder.TryGetDataBlob<CargoStorageDB>(out var storage))
                return false;
            foreach (var store in storage.TypeStores.Values)
            {
                foreach (var found in store.GetCargoables().Values)
                {
                    if (found.UniqueID == cargoId)
                    {
                        cargo = found;
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// The commanded entity is the office that holds the haul row. A ship, or a fleet of cargo ships, takes it.
        /// The claim is released again if the goal cannot be assigned.
        /// </summary>
        private CommandResult TranslateClaimHaul(Entity faction, Entity commanded, GameCommand command)
        {
            var claim = (ClaimHaulCommand)command;
            if (RejectWithoutLogisticsOffice(commanded) is { } missing)
                return missing;
            if (!TryResolve(claim.ShipId, out var carrier) || carrier.FactionOwnerID != faction.Id)
                return CommandResult.Reject("The ship is not yours.");
            bool fleet = carrier.HasDataBlob<FleetDB>();
            if (!fleet && !carrier.HasDataBlob<ShipInfoDB>())
                return CommandResult.Reject("Only a ship or a fleet can carry a haul.");
            if (RejectGoalWithoutCaptain(carrier) is { } rejected)
                return rejected;
            if (!commanded.TryGetDataBlob<LogiBaseDB>(out var book) || book.Intel == null
                || !book.Intel.TryGetValue(IntelBook.Key(IntelKind.Haul, claim.Subject ?? ""), out var row))
                return CommandResult.Reject("That haul is not listed.");
            if (!PairReaches(carrier, row.SourceId, commanded.Id))
                return RejectTradeReach(carrier);
            if (!IntelBook.TryClaim(commanded, carrier, claim.Subject!, out var reason))
                return CommandResult.Reject(reason);

            var goal = new Goal(fleet ? GoalType.FleetDeliverShipment : GoalType.DeliverShipment)
            {
                Name = "Deliver shipment",
                CargoId = claim.Subject!,
                SourceEntityId = row.SourceId,
                DestEntityId = commanded.Id,
            };
            AgentProcessor.AssignGoal(carrier, goal);
            if (goal.Status == GoalStatus.Failed)
            {
                IntelBook.ReleaseClaim(commanded, claim.Subject!, carrier.Id);
                return RejectGoal(faction, goal);
            }
            return CommandResult.Ok(goal.Id);
        }

        private CommandResult TranslateBuyIntel(Entity faction, Entity commanded, GameCommand command)
        {
            var buy = (BuyIntelCommand)command;
            if (RejectWithoutLogisticsOffice(commanded) is { } missing)
                return missing;
            if (!IntelBook.TryBuy(commanded, faction, buy.Kind, buy.Subject, out var reason))
                return CommandResult.Reject(reason);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private static bool OwnerCargo(Entity colony, string cargoId)
        {
            var game = colony.Manager?.Game;
            if (game == null || !game.Factions.TryGetValue(colony.FactionOwnerID, out var owner))
                return false;
            if (!owner.TryGetDataBlob<FactionInfoDB>(out var info))
                return false;
            return info.Data.CargoGoods.Contains(cargoId);
        }

        private static void UpsertListingPolicy(Entity colony, string cargoId, long reserve, decimal ask, decimal bid)
        {
            if (!colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
            {
                policy = new ColonyMarketPolicyDB();
                colony.SetDataBlob(policy);
            }

            if (policy.Rows.TryGetValue(cargoId, out var row))
            {
                row.CargoId = cargoId;
                row.Min = reserve;
                // A price the player typed is theirs: the Market Head stops repricing the row by itself.
                if (row.Ask != ask || row.Bid != bid)
                    row.AutoPriced = false;
                row.Ask = ask;
                row.Bid = bid;
                if (row.Max < reserve)
                    row.Max = reserve;
                return;
            }

            policy.Rows[cargoId] = new MarketPolicyRow
            {
                CargoId = cargoId,
                Min = reserve,
                Max = reserve,
                AutoProduce = false,
                Ask = ask,
                Bid = bid,
            };
        }

        private CommandResult TranslateRename(Entity faction, Entity commanded, GameCommand command)
        {
            var rename = (Pulsar4X.Api.RenameCommand)command;
            bool accepted = Pulsar4X.Names.RenameAction.CreateRenameCommand(_game, faction, commanded, rename.NewName);
            return accepted
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject("Command rejected by engine validation.");
        }

        private CommandResult TranslateCreateFleet(Entity faction, Entity commanded, GameCommand command)
        {
            var create = (CreateFleetCommand)command;
            if (commanded != faction)
                return CommandResult.Reject("A fleet can only be created by commanding the faction itself.");

            var system = _game.Systems.FirstOrDefault(s => s.ID == create.SystemId);
            if (system == null)
                return CommandResult.Reject($"System {create.SystemId} not found.");

            // The fleet's name is generated server-side; the client renames it afterwards if desired.
            return Dispatch(FleetOrder.CreateFleetOrder(NameFactory.GetFleetName(_game), faction, system));
        }

        private CommandResult TranslateCreateColony(Entity faction, Entity commanded, GameCommand command)
        {
            var create = (CreateColonyCommand)command;
            if (commanded != faction)
                return CommandResult.Reject("A colony can only be created by commanding the faction itself.");

            if (!TryResolve(create.BodyId, out var body))
                return CommandResult.Reject($"Entity {create.BodyId} not found.");

            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo) || factionInfo.Species.Count == 0)
                return CommandResult.Reject("The faction has no species to settle the colony with.");

            if (!GeoSurveyLevels.CanFoundColony(body, faction.Id))
                return CommandResult.Reject("This body has not had a Surface survey yet.");

            return Dispatch(Pulsar4X.Colonies.CreateColonyOrder.CreateCommand(faction, factionInfo.Species[0], body));
        }

        private CommandResult TranslateDisbandFleet(Entity faction, Entity commanded, GameCommand command)
            => Dispatch(FleetOrder.DisbandFleet(faction.Id, commanded));

        private CommandResult TranslateChangeFleetParent(Entity faction, Entity commanded, GameCommand command)
        {
            var change = (ChangeFleetParentCommand)command;
            if (!TryResolve(change.NewParentId, out var newParent))
                return CommandResult.Reject($"Entity {change.NewParentId} not found.");
            // The engine only validates the source fleet's owner, so check the new parent here.
            if (newParent.FactionOwnerID != faction.Id || !newParent.HasDataBlob<FleetDB>())
                return CommandResult.Reject("The new parent is not one of your fleets.");

            if (FleetOrder.WouldCycle(commanded, newParent))
                return CommandResult.Reject("A fleet cannot be nested under itself or one of its own sub-fleets.");

            return Dispatch(FleetOrder.ChangeParent(faction.Id, commanded, newParent));
        }

        private CommandResult TranslateReassignShip(Entity faction, Entity commanded, GameCommand command)
        {
            var reassign = (ReassignShipCommand)command;
            if (!TryResolve(reassign.ToFleetId, out var toFleet))
                return CommandResult.Reject($"Entity {reassign.ToFleetId} not found.");
            if (!toFleet.HasDataBlob<FleetDB>())
                return CommandResult.Reject("Reassignment target is not a fleet.");
            if (toFleet.FactionOwnerID != faction.Id)
                return CommandResult.Reject("Reassignment target is not one of your fleets.");
            if (Pulsar4X.Ships.Stations.IsStation(commanded))
                return CommandResult.Reject(Pulsar4X.Ships.Stations.CannotMove + " It cannot follow a fleet.");
            if (!faction.TryGetDataBlob<FleetDB>(out var root))
                return CommandResult.Reject("Faction has no fleet root.");

            // A ship in a fleet is removed by UnassignShip. That order rejects the faction
            // entity as the commander, so a ship sitting on the faction root is lifted off
            // directly. A ship that is in neither place is only added.
            var holder = FindHoldingFleet(faction, commanded);
            if (holder != null && holder.Id != faction.Id)
            {
                var unassign = FleetOrder.UnassignShip(faction.Id, holder, commanded);
                if (!_game.OrderHandler.HandleOrder(unassign))
                    return CommandResult.Reject("Command rejected by engine validation.");
            }
            else if (root.Children.Contains(commanded))
                root.RemoveChild(commanded);

            var reassigned = Dispatch(FleetOrder.AssignShip(faction.Id, toFleet, commanded));
            if (reassigned.Accepted)
                AutofillUnder(toFleet);
            return reassigned;
        }

        private CommandResult TranslateDetachShip(Entity faction, Entity commanded, GameCommand command)
        {
            if (!commanded.HasDataBlob<ShipInfoDB>())
                return CommandResult.Reject("Detach target is not a ship.");
            if (!faction.TryGetDataBlob<FleetDB>(out var root))
                return CommandResult.Reject("Faction has no fleet root.");

            var holder = FindHoldingFleet(faction, commanded);
            if (holder != null && holder.Id != faction.Id)
            {
                // Unassign removes the ship from that fleet. It does not hang the ship on the
                // faction root, which is what the unassigned list is.
                var unassign = FleetOrder.UnassignShip(faction.Id, holder, commanded);
                if (!_game.OrderHandler.HandleOrder(unassign))
                    return CommandResult.Reject("Command rejected by engine validation.");
            }

            if (!root.Children.Contains(commanded))
                root.AddChild(commanded);

            _ = _game.Messages.Publish(Message.Create(
                MessageTypes.FleetReorganized, factionId: faction.Id));
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSetFlagship(Entity faction, Entity commanded, GameCommand command)
        {
            var setFlagship = (SetFlagshipCommand)command;
            if (!TryResolve(setFlagship.ShipId, out var ship))
                return CommandResult.Reject($"Entity {setFlagship.ShipId} not found.");
            // The engine only validates the fleet's owner, so check the flagship ship here.
            if (ship.FactionOwnerID != faction.Id)
                return CommandResult.Reject("The flagship must be one of your own ships.");

            if (ShipCrew.Automated(ship))
                return CommandResult.Reject("An automated ship (no bridge) cannot be a flagship. It may follow one.");

            var result = Dispatch(FleetOrder.SetFlagShip(faction.Id, commanded, ship));
            if (result.Accepted)
                AutofillUnder(commanded);
            return result;
        }

        /// <summary>The Flag Officer's "fills captains" checkbox runs again when a fleet's flagship or members change.</summary>
        private static void AutofillUnder(Entity fleet)
        {
            if (!fleet.HasDataBlob<FleetDB>())
                return;
            foreach (var holder in new[] { CommandGate.FlagshipOf(fleet), CommandGate.HeadquartersOf(fleet) })
            {
                if (holder == null || !holder.HasDataBlob<FlagBridgeDB>())
                    continue;
                foreach (var ship in AutofilledBy(holder))
                    PublishPersonnelChanged(ship);
            }
        }

        private static List<Entity> AutofilledBy(Entity holder)
        {
            var before = new Dictionary<int, int>();
            var chairs = new List<Entity>();
            if (holder.HasDataBlob<ShipInfoDB>())
                chairs.Add(holder);
            foreach (var fleet in CommandGate.FleetsRunBy(holder))
            {
                if (!fleet.TryGetDataBlob<FleetDB>(out var fleetFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
                foreach (var child in fleetFleetDB.Children)
                    if (child.HasDataBlob<ShipInfoDB>())
                        chairs.Add(child);
            }
            foreach (var ship in chairs)
            {
                if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                before[ship.Id] = shipInfoDB.CommanderID;
            }
            CommandGate.Autofill(holder);
            return chairs.Where(ship => (ship.TryGetDataBlob<ShipInfoDB>(out var shipShipInfoDB) ? shipShipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).CommanderID != before[ship.Id]).ToList();
        }

        // The standing-orders editor runs client-side; the whole list replaces in one validated
        // write. Engine conditions/actions are rebuilt from their StandingOrderTypes ids — there is
        // no engine order for this (the pre-port UI mutated FleetDB.StandingOrders by reference).
        private CommandResult TranslateSetStandingOrders(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetStandingOrdersCommand)command;
            if (!commanded.TryGetDataBlob<FleetDB>(out var fleetDB))
                return CommandResult.Reject("The commanded entity is not a fleet.");

            var rebuilt = new List<ConditionalOrder>();
            foreach (var order in set.Orders ?? Array.Empty<Pulsar4X.Api.StandingOrder>())
            {
                var compound = new CompoundCondition();
                var conditions = order.Conditions ?? Array.Empty<StandingOrderCondition>();
                for (int i = 0; i < conditions.Count; i++)
                {
                    var condition = conditions[i];
                    Interfaces.ICondition? engineCondition = condition.ConditionType switch
                    {
                        StandingOrderTypes.FuelCondition => new FuelCondition(
                            Math.Clamp(condition.Threshold, 0, 100), ToComparisonType(condition.Comparison)),
                        _ => null,
                    };
                    if (engineCondition == null)
                        return CommandResult.Reject($"Unknown standing-order condition: {condition.ConditionType}");

                    // Operators link a condition to the next one; the last carries none.
                    DataStructures.LogicalOperation? logic = i < conditions.Count - 1
                        ? condition.Logic == StandingOrderLogic.Or
                            ? DataStructures.LogicalOperation.Or
                            : DataStructures.LogicalOperation.And
                        : null;
                    compound.ConditionItems.Add(new ConditionItem(engineCondition, logic));
                }

                var actions = new DataStructures.SafeList<EntityAction>();
                foreach (var actionType in order.Actions ?? Array.Empty<string>())
                {
                    EntityAction? action = actionType switch
                    {
                        StandingOrderTypes.MoveToNearestColony => MoveToNearestColonyAction.CreateCommand(faction.Id, commanded),
                        StandingOrderTypes.MoveToNearestGeoSurvey => MoveToNearestGeoSurveyAction.CreateCommand(faction.Id, commanded),
                        StandingOrderTypes.MoveToNearestAnomaly => MoveToNearestAnomalyAction.CreateCommand(faction.Id, commanded),
                        StandingOrderTypes.Refuel => new RefuelAction(),
                        StandingOrderTypes.Resupply => new ResupplyAction(),
                        _ => null,
                    };
                    if (action == null)
                        return CommandResult.Reject($"Unknown standing-order action: {actionType}");
                    actions.Add(action);
                }

                rebuilt.Add(new ConditionalOrder(compound, actions) { Name = order.Name ?? "" });
            }

            // Replace wholesale only after everything validated. Safe to swap live: the standing-
            // orders processor clones actions out of this list rather than executing them in place.
            fleetDB.StandingOrders.Clear();
            foreach (var order in rebuilt)
                fleetDB.StandingOrders.Add(order);

            PublishOrdersChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private static DataStructures.ComparisonType ToComparisonType(StandingOrderComparison comparison)
            => comparison switch
            {
                StandingOrderComparison.LessThan => DataStructures.ComparisonType.LessThan,
                StandingOrderComparison.LessThanOrEqual => DataStructures.ComparisonType.LessThanOrEqual,
                StandingOrderComparison.EqualTo => DataStructures.ComparisonType.EqualTo,
                StandingOrderComparison.GreaterThan => DataStructures.ComparisonType.GreaterThan,
                _ => DataStructures.ComparisonType.GreaterThanOrEqual,
            };

        /// <summary>
        /// A goal needs Ship level (<see cref="CommandGate"/>): a ship's captain, or a fleet whose flagship is captained (or that runs
        /// on a Flag Bridge). An empty chair is Helm: the player plots actions instead.
        /// </summary>
        private static CommandResult? RejectGoalWithoutCaptain(Entity commanded)
        {
            var gate = CommandGate.Check(commanded, OrderKind.ShipGoal);
            return gate.Allowed ? null : CommandResult.Reject(gate.Text);
        }

        /// <summary>The refusal for a target outside the unit's trade reach, with the reach and what would widen it.</summary>
        private static CommandResult RejectTradeReach(Entity commanded)
            => CommandResult.Reject(CommandGate.RefuseReach(commanded, trade: true).Text);

        /// <summary>Reason an automated ship (no bridge) takes no order of its own; it follows a Flag Bridge's fleet.</summary>
        public const string AutomatedShipNoOrders = CrewText.AutomatedNoOrders;

        /// <summary>Fleet commands that issue no orders to the member ships, so a member queued for recycling does not block them.</summary>
        private static readonly HashSet<Type> FleetHousekeepingCommands = new()
        {
            typeof(CancelGoalCommand), typeof(CancelOrderCommand), typeof(SetOrderPauseCommand), typeof(RenameCommand),
            typeof(SetFlagshipCommand), typeof(DisbandFleetCommand), typeof(ChangeFleetParentCommand), typeof(CreateFleetCommand),
        };

        /// <summary>The first ship in the fleet (or its sub-fleets) queued for recycling, or null.</summary>
        private static Entity? LockedFleetMember(Entity fleet)
        {
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            foreach (var member in fleetDB.Children)
            {
                if (member.HasDataBlob<FleetDB>())
                {
                    if (LockedFleetMember(member) is { } nested)
                        return nested;
                }
                else if (member.HasDataBlob<ShipInfoDB>() && Recycling.TryFindShip(member, out _, out _))
                    return member;
            }
            return null;
        }

        private CommandResult TranslateMoveToBody(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;
            var cmd = (MoveToBodyCommand)command;
            if (cmd.Arrival != ArrivalKind.Orbit)
                return CommandResult.Reject("not built");
            var goal = new Goal(GoalType.MoveTo)
            {
                TargetEntityID = cmd.BodyId,
                ArrivalPeriapsis = cmd.ArrivalPeriapsis,
                ArrivalApoapsis = cmd.ArrivalApoapsis,
                Mode = cmd.Mode,
                Timing = cmd.Timing,
                Arrival = cmd.Arrival,
            };
            if (cmd.PickedWindow is { } pick)
            {
                goal.HasPickedWindow = true;
                goal.PickedDepart = pick.Depart;
                goal.PickedArrive = pick.Arrive;
                goal.PickedDepartDx = pick.DepartDeltaV.X;
                goal.PickedDepartDy = pick.DepartDeltaV.Y;
                goal.PickedDepartDz = pick.DepartDeltaV.Z;
                goal.PickedArriveDx = pick.ArriveDeltaV.X;
                goal.PickedArriveDy = pick.ArriveDeltaV.Y;
                goal.PickedArriveDz = pick.ArriveDeltaV.Z;
            }
            AgentProcessor.AssignGoal(commanded, goal);
            if(goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateGeoSurvey(Entity faction, Entity commanded, GameCommand command)
        {
            var cmd = (GeoSurveyCommand)command;
            if (!commanded.HasDataBlob<FleetDB>() && IsEmptyChairShip(commanded))
            {
                if (!TryResolve(cmd.BodyId, out var body))
                    return CommandResult.Reject($"Entity {cmd.BodyId} not found.");
                return PlotGeoSurvey(commanded, body);
            }

            if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;
            // A single ship's planner marks an already-surveyed body done at once, so the order would
            // vanish with nothing said. A fleet also surveys the body's moons, so it is left to plan.
            if (!commanded.HasDataBlob<FleetDB>()
                && TryResolve(cmd.BodyId, out var target)
                && target.TryGetDataBlob<GeoSurveyableDB>(out var surveyable)
                && RejectAlreadySurveyed(commanded, surveyable) is { } done)
                return done;
            var goal = new Goal(GoalType.ServeyBodies)
            {
                TargetEntityID = cmd.BodyId,
            };
            AgentProcessor.AssignGoal(commanded, goal);
            if(goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSurveySystem(Entity faction, Entity commanded, GameCommand command)
        {
            int bodyId = ((SurveySystemCommand)command).BodyId;
            if (bodyId < 0)
            {
                var stars = commanded.Manager.GetAllEntitiesWithDataBlob<StarInfoDB>();
                if (stars.Count == 0)
                    return CommandResult.Reject("The fleet is not in a star system.");
                bodyId = stars.Min(star => star.Id);
            }
            var goal = new Goal(GoalType.SurveySystem) { TargetEntityID = bodyId };
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateMineAsteroids(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;
            if (!commanded.HasOrChildHasAbility<AsteroidMineAbilityDB>())
                return CommandResult.Reject("This ship has no asteroid miner.");

            var goal = new Goal(GoalType.MineAsteroids);
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateGravSurvey(Entity faction, Entity commanded, GameCommand command)
        {
            var cmd = (GravSurveyCommand)command;
            if (!commanded.HasDataBlob<FleetDB>() && IsEmptyChairShip(commanded))
            {
                if (!TryResolve(cmd.LocationId, out var site))
                    return CommandResult.Reject($"Entity {cmd.LocationId} not found.");
                return PlotGravSurvey(commanded, site);
            }

            if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;
            var goal = new Goal(GoalType.ScanAnomalies)
            {
                TargetEntityID = cmd.LocationId,
            };
            AgentProcessor.AssignGoal(commanded, goal);
            if(goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateJump(Entity faction, Entity commanded, GameCommand command)
        {
            if (!commanded.HasOrChildHasAbility<JumpDriveAbilityDB>())
            {
                return CommandResult.Reject(commanded.HasDataBlob<FleetDB>()
                    ? "No ship in this fleet has a jump drive, so it cannot jump."
                    : "This ship has no jump drive, so it cannot jump.");
            }

            var jump = (Pulsar4X.Api.JumpCommand)command;
            if (!TryResolve(jump.JumpPointId, out var jumpPoint)
                || !jumpPoint.TryGetDataBlob<JumpPointDB>(out var jumpPointDB))
                return CommandResult.Reject($"Jump point {jump.JumpPointId} not found.");

            // Visibility enforced at the boundary: a faction may only use jump points it has discovered.
            if (!jumpPointDB.IsDiscovered.Contains(faction.Id))
                return CommandResult.Reject("Jump point has not been discovered by the faction.");

            // Any ship jumps on its own action list, captain or not: a fleet jump order on a ship never runs.
            if (!commanded.HasDataBlob<FleetDB>() && commanded.HasDataBlob<Pulsar4X.Ships.ShipInfoDB>())
                return PlotShipJump(commanded, jumpPoint, jumpPointDB);

            if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;
            return JumpOrder.CreateAndExecute(_game, faction, commanded, jumpPointDB)
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject("Command rejected by engine validation.");
        }

        private CommandResult TranslateRefuelAt(Entity faction, Entity commanded, GameCommand command)
        {
            var refuel = (RefuelAtCommand)command;
            if (!TryResolve(refuel.ColonyId, out var colony))
                return CommandResult.Reject($"Entity {refuel.ColonyId} not found.");
            if (!colony.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject("Refuel target has no cargo storage.");

            // A captained ship gets the goal. The captain plots the flight and the fill.
            // A fleet still warps and fills its ships directly.
            if (!commanded.HasDataBlob<FleetDB>())
            {
                if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                    return rejected;
                if (!commanded.HasDataBlob<ShipInfoDB>())
                    return CommandResult.Reject("Refuel needs a ship or a fleet.");

                var goal = new Goal(GoalType.RefuelAt)
                {
                    Name = "Refuel",
                    TargetEntityID = colony.Id,
                };
                AgentProcessor.AssignGoal(commanded, goal);
                if (goal.Status == GoalStatus.Failed)
                    return CommandResult.Reject(string.IsNullOrEmpty(goal.Message) ? "Refuel failed." : goal.Message);
                return CommandResult.Ok(goal.Id);
            }

            if (!_game.OrderHandler.HandleOrder(WarpFleetTowardsTargetOrder.CreateCommand(commanded, colony)))
                return CommandResult.Reject("Command rejected by engine validation.");

            return CargoTransferOrder.CreateRefuelFleetCommand(colony, commanded)
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject("No ship in the fleet could take on fuel.");
        }

        // ----- cargo transfer (commanded entity: the source) -----

        private CommandResult TranslateTransferCargo(Entity faction, Entity commanded, GameCommand command)
        {
            var transfer = (TransferCargoCommand)command;
            if (!TryResolve(transfer.PartnerEntityId, out var partner))
                return CommandResult.Reject($"Entity {transfer.PartnerEntityId} not found.");
            if (partner.FactionOwnerID != faction.Id)
                return CommandResult.Reject("The transfer partner does not belong to the faction.");
            if (!commanded.TryGetDataBlob<CargoStorageDB>(out var storage))
                return CommandResult.Reject("The commanded entity has no cargo storage.");
            if (!partner.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject("The transfer partner has no cargo storage.");
            if (transfer.Items is not { Count: > 0 })
                return CommandResult.Reject("Nothing to transfer.");
            // Cargo only moves between ends round the same body: a ship in Earth orbit cannot hand cargo to a colony on Luna.
            // Such an order would sit in the queue for ever and hold the ship's movement lane. A transfer queued behind a move
            // already on its way is left alone: it starts once the ship gets there.
            if (CrossBodyTransferReason(commanded, partner, faction.Id) is { } crossBody)
                return CommandResult.Reject(crossBody);
            // Spaceport rework 1219: cargo off the ground of Earth (and the like) needs a Spaceport there; landing needs one or shuttles that reach.
            // Prefab drop pods 1219: unless every item going down is a drop pod (cargo drop pods 1219: packed cargo too) that can be dropped from here (checked below).
            string? blocked = SurfaceLaunch.BlockedReason(commanded, partner, faction.Id);

            // Items travel as cargo-item ids; resolve each against the source's stores (this also
            // covers entity-specific cargoables like component instances, which aren't in the
            // faction's goods library).
            var items = new List<(ICargoable, long)>(transfer.Items.Count);
            long podParts = 0;
            foreach (var (cargoItemId, units) in transfer.Items)
            {
                if (units <= 0)
                    return CommandResult.Reject("Transfer amounts must be positive.");

                ICargoable? cargoable = null;
                foreach (var store in storage.TypeStores.Values)
                {
                    if (store.GetCargoables().TryGetValue(cargoItemId, out var found))
                    {
                        cargoable = found;
                        break;
                    }
                }
                if (cargoable == null)
                    return CommandResult.Reject($"Cargo item {cargoItemId} is not in the source's storage.");

                long count = units;
                // Cargo drop pods 1219: packed cargo is asked for in its goods' units, and moves in whole packs.
                if (cargoable is PackedCargo held)
                    count = (units + held.UnitsPerPack - 1) / held.UnitsPerPack;
                else if (transfer.PackInDropPods && PackedCargo.CanPack(cargoable) && !partner.HasDataBlob<ColonyInfoDB>())
                {
                    long available = storage.TypeStores.TryGetValue(cargoable.CargoTypeID, out var source)
                        && source.CurrentStoreInUnits.TryGetValue(cargoable.ID, out var there) ? there : 0;
                    var (packs, _) = DropPodPacking.Packed(units, available, cargoable.MassPerUnit);
                    if (packs <= 0)
                        return CommandResult.Reject($"Too little {cargoable.Name} to pack in drop pods: a pack holds "
                            + $"{DropPodPacking.UnitsPerPack(cargoable.MassPerUnit)}.");
                    // Drop pod parts 1224: a transfer names no destination, so the pods are the ones for thick air.
                    if (!partner.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                    var packing = PackedCargo.For(cargoStorageDB, cargoable, DropPods.ShellShare(commanded, null));
                    podParts += packs * packing.ShellKg;
                    cargoable = packing;
                    count = packs;
                }

                // Negative = out of the primary (commanded) entity, per the engine's convention.
                items.Add((cargoable, -count));
            }
            if (blocked != null
                && DropPods.TransferRejection(commanded, partner, items.Select(i => i.Item1).ToList(), blocked, faction.Id) is { } refused)
                return CommandResult.Reject(refused);
            if (podParts > DropPods.PartsIn(storage))
            {
                IndustryTools.FeedPacking(commanded, podParts);
                return CommandResult.Reject(DropPods.PartsShortReason(commanded, podParts));
            }

            return CargoTransferOrder.CreateCommands(faction.Id, commanded, partner, items)
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject("Command rejected by engine validation.");
        }

        /// <summary>
        /// Why cargo cannot be transferred between <paramref name="commanded"/> and <paramref name="partner"/> because they are not
        /// round the same body (<see cref="SurfaceLaunch.LegOf"/> gives an infinite delta-v), or null when they are, or when a move
        /// already queued on either end may bring them together.
        /// </summary>
        private static string? CrossBodyTransferReason(Entity commanded, Entity partner, int factionId)
        {
            if (commanded.Manager != partner.Manager)
                return $"{partner.GetName(factionId)} is in another star system.";
            if (!double.IsPositiveInfinity(SurfaceLaunch.LegOf(commanded, partner).Dv_mps))
                return null;
            if (HasQueuedMove(commanded) || HasQueuedMove(partner))
                return null;
            var here = commanded.GetSOIParentEntity();
            var there = partner.GetSOIParentEntity();
            string where = here != null && there != null
                ? $" ({commanded.GetName(factionId)} is at {here.GetName(factionId)}, {partner.GetName(factionId)} at {there.GetName(factionId)})"
                : "";
            return $"Out of range: cargo can only be transferred between ships and colonies at the same body{where}. Move there first.";
        }

        /// <summary>True when the entity has a queued move (a movement-lane order other than a cargo transfer or load) still to run.</summary>
        private static bool HasQueuedMove(Entity entity)
        {
            if (!entity.TryGetDataBlob<GameEngine.Engine.Orders.ActionQueueDB>(out var queue))
                return false;
            foreach (var action in queue.ActionList)
            {
                if (action is CargoTransferOrder || action.Status is ActionStatus.Succeeded or ActionStatus.Failed)
                    continue;
                if (((int)action.ActionLanes & (int)EntityAction.ActionLaneTypes.Movement) != 0)
                    return true;
            }
            return false;
        }

        // ----- order queue (commanded entity: the holder) -----

        // PauseOnAction is a plain flag on the queued order with no engine order of its own (the
        // pre-port UI flipped it by reference), so the translator sets it directly.
        private CommandResult TranslateSetOrderPause(Entity faction, Entity commanded, GameCommand command)
        {
            var pause = (SetOrderPauseCommand)command;
            if (!commanded.TryGetDataBlob<ActionQueueDB>(out var orderable))
                return CommandResult.Reject("The entity has no order queue.");

            var order = orderable.ActionList.FirstOrDefault(o => o.CmdID == pause.OrderId);
            if (order == null)
                return CommandResult.Reject($"Order {pause.OrderId} is not in the queue.");

            order.PauseOnAction = pause.Pause;
            PublishOrdersChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // Like SetOrderPause: removing a queued order has no engine order of its own (the pre-port
        // maneuver UI removed it from the queue by reference), so the translator does it directly.
        private CommandResult TranslateCancelOrder(Entity faction, Entity commanded, GameCommand command)
        {
            var cancel = (Pulsar4X.Api.CancelOrderCommand)command;
            if (!commanded.TryGetDataBlob<ActionQueueDB>(out var orderable))
                return CommandResult.Reject("The entity has no order queue.");

            var order = orderable.ActionList.FirstOrDefault(o => o.CmdID == cancel.OrderId);
            if (order == null)
                return CommandResult.Reject($"Order {cancel.OrderId} is not in the queue.");

            AgentProcessor.CancelAction(commanded, order, commanded.StarSysDateTime);
            PublishOrdersChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateCancelGoal(Entity faction, Entity commanded, GameCommand command)
        {
            var cancel = (CancelGoalCommand)command;
            if (commanded.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("Cancel a ship or a fleet order.");
            if (!AgentProcessor.CancelGoal(commanded, cancel.Timing, commanded.StarSysDateTime))
                return CommandResult.Reject("Nothing to cancel.");

            PublishOrdersChanged(commanded);
            if (commanded.TryGetDataBlob<FleetDB>(out var fleet)
                && commanded.TryGetDataBlob<GoalsDB>(out var goals)
                && goals.GivenGoal != null)
            {
                foreach (var child in fleet.Children)
                {
                    if (child.TryGetDataBlob<GoalsDB>(out var childGoals)
                        && childGoals.ActiveGoal != null
                        && childGoals.ActiveGoal.ParentGoalId == goals.GivenGoal.Id
                        && childGoals.ActiveGoal.PlayerCancelled)
                        PublishOrdersChanged(child);
                }
            }
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // ----- ship movement (commanded entity: the ship) -----

        /// <summary>Empty chair: the player plots. A seated captain can still be handed a plot.</summary>
        static bool IsEmptyChairShip(Entity commanded)
        {
            if (commanded.HasDataBlob<FleetDB>())
                return false;
            if (!commanded.TryGetDataBlob<ShipInfoDB>(out var info))
                return true;
            return info.CommanderID < 0;
        }

        /// <summary>
        /// A fleet has no hull to plot. A ship queues the action on its own list, captain or not.
        /// The agent only replans actions tagged with its goal, so a hand-queued plot stays.
        /// </summary>
        static CommandResult? RejectPlotOnCaptainOrFleet(Entity commanded)
        {
            if (commanded.HasDataBlob<FleetDB>())
                return CommandResult.Reject("Plot actions on a ship.");
            if (!commanded.HasDataBlob<ActionQueueDB>())
                return CommandResult.Reject("The entity has no order queue.");
            return null;
        }

        CommandResult? RejectUnseen(Entity faction, Entity destination)
        {
            if (destination.Manager == null
                || !destination.Manager.IsEntityVisibleToFaction(destination, faction.Id))
                return CommandResult.Reject($"Entity {destination.Id} not found.");
            return null;
        }

        private CommandResult TranslateCollectCargo(Entity faction, Entity commanded, GameCommand command)
        {
            var collect = (CollectCargoCommand)command;
            if (!TryResolve(collect.SourceEntityId, out var source) || !(CargoCrates.IsCrate(source) || Pulsar4X.Salvage.Wrecks.IsWreck(source)))
                return CommandResult.Reject("That is not a crate or a wreck.");
            if (Pulsar4X.Salvage.SalvageOps.ShuttleRangeOf(commanded) <= 0)
                return CommandResult.Reject(Pulsar4X.Salvage.SalvageOps.NoShuttlebay);
            if (CargoCrates.Contents(source).Count == 0)
                return CommandResult.Reject("There is nothing in it to collect.");
            return CargoTransferOrder.CreateCollectCommands(faction.Id, commanded, source)
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject("Command rejected by engine validation.");
        }

        private CommandResult TranslateSalvage(Entity faction, Entity commanded, GameCommand command)
        {
            var salvage = (SalvageCommand)command;
            string? refusal = Pulsar4X.Salvage.SalvageOrder.Give(_game, faction.Id, commanded, (Pulsar4X.Salvage.SalvageOrder.Kinds)salvage.Action, salvage.ObjectId);
            return refusal == null ? CommandResult.Ok(Guid.NewGuid().ToString("N")) : CommandResult.Reject(refusal);
        }

        private CommandResult TranslateTowShip(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectPlotOnCaptainOrFleet(commanded) is { } rejected)
                return rejected;
            var cmd = (TowShipCommand)command;
            if (!TryResolve(cmd.ObjectId, out var target))
                return CommandResult.Reject($"Entity {cmd.ObjectId} not found.");
            if (RejectUnseen(faction, target) is { } unseen)
                return unseen;
            if (Tow.Refusal(commanded, target) is { } refusal)
                return CommandResult.Reject(refusal);
            var now = commanded.StarSysDateTime;
            if (!Tow.Alongside(commanded, target, now)
                && !MovePlanner.TryBuildMoveActions(commanded, target, out _, out var reason, now))
                return CommandResult.Reject(MoveRefusalText.Readable(reason, target.GetName(faction.Id)));
            return Dispatch(TowShipAction.Create(commanded, target));
        }

        private CommandResult TranslateReleaseTow(Entity faction, Entity commanded, GameCommand command)
        {
            var cmd = (ReleaseTowCommand)command;
            var tug = Tow.TugOf(commanded) ?? commanded;
            // Queued, it may follow the order that takes the hull in tow: the order itself says when there is nothing to let go.
            if (!cmd.AfterOrders && Tow.ReleaseRefusal(tug) is { } refusal)
                return CommandResult.Reject(refusal);
            return Dispatch(ReleaseTowAction.Create(tug, now: !cmd.AfterOrders));
        }

        CommandResult DispatchActions(List<EntityAction> actions, string emptyReason)
        {
            if (actions.Count == 0)
                return CommandResult.Reject(string.IsNullOrEmpty(emptyReason) ? "nothing to queue" : emptyReason);
            foreach (var action in actions)
            {
                if (!_game.OrderHandler.HandleOrder(action))
                    return CommandResult.Reject("Command rejected by engine validation.");
            }
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateGoToBody(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectPlotOnCaptainOrFleet(commanded) is { } rejected)
                return rejected;
            var cmd = (GoToBodyCommand)command;
            if (cmd.Arrival != ArrivalKind.Orbit)
                return CommandResult.Reject("not built");
            if (!TryResolve(cmd.BodyId, out var body))
                return CommandResult.Reject($"Entity {cmd.BodyId} not found.");
            if (RejectUnseen(faction, body) is { } unseen)
                return unseen;
            var plotted = new MoveOrderOptions(cmd.Mode, cmd.Timing, cmd.PickedWindow, cmd.ArrivalPeriapsis, cmd.ArrivalApoapsis, cmd.Arrival);
            if (!MovePlanner.TryBuildMoveActions(
                    commanded, body, out var actions, out var reason, commanded.StarSysDateTime,
                    null, cmd.ArrivalPeriapsis, cmd.ArrivalApoapsis, plotted))
                return CommandResult.Reject(reason);
            return DispatchActions(actions, reason);
        }

        private CommandResult TranslateTransferFromWindow(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectPlotOnCaptainOrFleet(commanded) is { } rejected)
                return rejected;
            var cmd = (TransferFromWindowCommand)command;
            if (!TryResolve(cmd.BodyId, out var body))
                return CommandResult.Reject($"Entity {cmd.BodyId} not found.");
            if (RejectUnseen(faction, body) is { } unseen)
                return unseen;

            var depart = new Pulsar4X.Orbital.Vector3(cmd.DepartDeltaVMps.X, cmd.DepartDeltaVMps.Y, cmd.DepartDeltaVMps.Z);
            var arrive = new Pulsar4X.Orbital.Vector3(cmd.ArriveDeltaVMps.X, cmd.ArriveDeltaVMps.Y, cmd.ArriveDeltaVMps.Z);
            var window = new Pulsar4X.Orbital.TransferWindow(
                cmd.Depart, cmd.Arrive, depart, arrive,
                depart.Length() + arrive.Length(), depart.Length(), arrive.Length());
            if (!MovePlanner.PlanFromWindow(commanded, body, window, commanded.StarSysDateTime, out var actions, out var reason))
                return CommandResult.Reject(string.IsNullOrEmpty(reason) ? "transfer did not converge" : reason);
            return DispatchActions(actions, reason);
        }

        private CommandResult TranslateWarpToBody(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectPlotOnCaptainOrFleet(commanded) is { } rejected)
                return rejected;
            if (!commanded.HasDataBlob<WarpAbilityDB>())
                return CommandResult.Reject("The entity has no warp drive.");
            var cmd = (WarpToBodyCommand)command;
            if (!TryResolve(cmd.BodyId, out var body))
                return CommandResult.Reject($"Entity {cmd.BodyId} not found.");
            if (RejectUnseen(faction, body) is { } unseen)
                return unseen;
            try
            {
                var actions = MovePlanner.BuildWarpAndCircularise(commanded, body, commanded.StarSysDateTime);
                return DispatchActions(actions, "warp could not be plotted");
            }
            catch (Exception e)
            {
                return CommandResult.Reject($"Warp could not be plotted: {e.Message}");
            }
        }

        private CommandResult TranslateCircularise(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectPlotOnCaptainOrFleet(commanded) is { } rejected)
                return rejected;
            if (!CirculariseAction.TryCompute(commanded, commanded.StarSysDateTime, out _, out _, out _))
                return CommandResult.Reject("Cannot circularise here.");
            return Dispatch(CirculariseAction.CreateCommand(commanded));
        }

        private CommandResult TranslateChangeAltitude(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectPlotOnCaptainOrFleet(commanded) is { } rejected)
                return rejected;
            var cmd = (ChangeAltitudeCommand)command;
            if (!(cmd.RadiusMetres > 0) || !double.IsFinite(cmd.RadiusMetres))
                return CommandResult.Reject("Orbit radius must be a positive finite number.");
            if (!ChangeOrbitalAltitudeAction.TryPlanBurns(commanded, cmd.RadiusMetres, commanded.StarSysDateTime, out var burns, out var reason))
                return CommandResult.Reject(reason);
            if (burns.Count == 0)
                return CommandResult.Reject("Already at altitude");
            return Dispatch(ChangeOrbitalAltitudeAction.CreateCommand(commanded, cmd.RadiusMetres));
        }

        private CommandResult TranslateMatchOrbit(Entity faction, Entity commanded, GameCommand command)
        {
            if (RejectPlotOnCaptainOrFleet(commanded) is { } rejected)
                return rejected;
            var cmd = (MatchOrbitCommand)command;
            if (!TryResolve(cmd.BodyId, out var body))
                return CommandResult.Reject($"Entity {cmd.BodyId} not found.");
            if (RejectUnseen(faction, body) is { } unseen)
                return unseen;
            if (!MatchOrbitAction.TryPlanBurns(commanded, body, commanded.StarSysDateTime, out _, out var reason))
                return CommandResult.Reject(reason);
            return Dispatch(MatchOrbitAction.CreateCommand(commanded, body));
        }

        CommandResult PlotGeoSurvey(Entity ship, Entity body)
        {
            if (RejectPlotOnCaptainOrFleet(ship) is { } rejected)
                return rejected;
            if (!ship.HasDataBlob<GeoSurveyAbilityDB>())
                return CommandResult.Reject("The ship has no geological survey gear.");
            if (!body.TryGetDataBlob<GeoSurveyableDB>(out var surveyable))
                return CommandResult.Reject("Nothing to geo-survey here.");
            if (RejectAlreadySurveyed(ship, surveyable) is { } done)
                return done;
            if (IsAtGeoSite(ship, body))
                return Dispatch(GeoSurveyOrder.CreateCommand(ship.FactionOwnerID, ship, body));

            // Not there yet: plot the trip, then the survey, as a captain's survey goal would (ServeyBodyPlanner.PlanActions).
            if (!MovePlanner.TryBuildMoveActions(ship, body, out var actions, out var reason, ship.StarSysDateTime))
                return CommandResult.Reject(string.IsNullOrEmpty(reason) ? "The trip to this body could not be plotted."
                    : MoveRefusalText.Readable(reason, body.TryGetDataBlob<NameDB>(out var name) ? name.GetName(ship.FactionOwnerID) : null));
            actions.Add(GeoSurveyOrder.CreateCommand(ship.FactionOwnerID, ship, body));
            return DispatchActions(actions, reason);
        }

        /// <summary>Null while the ship's survey tier can still raise the body's level, else the refusal.</summary>
        static CommandResult? RejectAlreadySurveyed(Entity ship, GeoSurveyableDB surveyable)
        {
            int shipTier = GeoSurveyLevels.ShipSurveyTier(ship);
            if (surveyable.NeedsSurvey(ship.FactionOwnerID, shipTier))
                return null;
            int cap = GeoSurveyLevels.FactionSurveyTierCap(ship.Manager?.Game, ship.FactionOwnerID);
            if (cap > shipTier && surveyable.NeedsSurvey(ship.FactionOwnerID, cap))
                return CommandResult.Reject("This ship needs a Crust Surveyor to survey this body further.");
            return CommandResult.Reject("Nothing to geo-survey here.");
        }

        CommandResult PlotGravSurvey(Entity ship, Entity site)
        {
            if (RejectPlotOnCaptainOrFleet(ship) is { } rejected)
                return rejected;
            if (!ship.HasDataBlob<JPSurveyAbilityDB>())
                return CommandResult.Reject("The ship has no gravitational survey gear.");
            if (!site.TryGetDataBlob<JPSurveyableDB>(out var surveyable)
                || surveyable.IsSurveyComplete(ship.FactionOwnerID))
                return CommandResult.Reject("Nothing to grav-survey here.");
            if (!IsAtGravSite(ship, site))
                return CommandResult.Reject("The ship is not at this site.");
            return Dispatch(JPSurveyOrder.CreateCommand(ship.FactionOwnerID, ship, site));
        }

        static bool IsAtGeoSite(Entity ship, Entity body)
        {
            if (ship.TryGetDataBlob<PositionDB>(out var pos) && pos.Parent == body)
                return true;
            return ship.GetSOIParentEntity() == body;
        }

        static bool IsAtGravSite(Entity ship, Entity site)
        {
            if (ship.TryGetDataBlob<PositionDB>(out var pos) && pos.Parent == site)
                return true;
            return MoveMath.GetDistanceBetween(ship, site) < 100_000;
        }

        CommandResult PlotShipJump(Entity ship, Entity jumpPoint, JumpPointDB jumpPointDB)
        {
            if (RejectPlotOnCaptainOrFleet(ship) is { } rejected)
                return rejected;
            if (!ship.HasDataBlob<JumpDriveAbilityDB>())
                return CommandResult.Reject("This ship has no jump drive, so it cannot jump.");
            var actions = new List<EntityAction>();
            var gate = jumpPointDB.OwningEntity ?? jumpPoint;
            bool atGate = ship.TryGetDataBlob<PositionDB>(out var pos) && pos.Parent == gate;
            if (!atGate)
            {
                if (!ship.HasDataBlob<WarpAbilityDB>())
                    return CommandResult.Reject("The entity has no warp drive.");
                try
                {
                    actions.Add(WarpMoveAction.CreateCommandEZ(ship, gate, ship.StarSysDateTime));
                }
                catch (Exception e)
                {
                    return CommandResult.Reject($"Warp could not be plotted: {e.Message}");
                }
            }
            actions.Add(ShipJumpAction.Create(ship, jumpPointDB));
            return DispatchActions(actions, "jump could not be plotted");
        }

        private CommandResult TranslateNewtonThrust(Entity faction, Entity commanded, GameCommand command)
        {
            var thrust = (Pulsar4X.Api.NewtonThrustCommand)command;
            if (!commanded.TryGetDataBlob<Pulsar4X.Movement.NewtonThrustAbilityDB>(out var thrustAbility))
                return CommandResult.Reject("The entity has no newtonian thrust ability.");
            if (thrustAbility.ThrustInNewtons <= 0 || thrustAbility.FuelBurnRate <= 0)
                return CommandResult.Reject("The ship has no working reaction drives.");
            if (!commanded.TryGetDataBlob<MassVolumeDB>(out var massVolume))
                return CommandResult.Reject("The entity has no mass data.");

            var deltaV = new Pulsar4X.Orbital.Vector3(thrust.DeltaVMps.X, thrust.DeltaVMps.Y, thrust.DeltaVMps.Z);
            if (deltaV.Length() <= 0)
                return CommandResult.Reject("The burn has no ΔV.");
            if (deltaV.Length() > thrustAbility.DeltaV)
                return CommandResult.Reject("The burn exceeds the ship's available ΔV.");

            double fuelBurned = Pulsar4X.Orbital.OrbitalMath.TsiolkovskyFuelUse(
                massVolume.MassTotal, thrustAbility.ExhaustVelocity, deltaV.Length());
            double burnSeconds = thrustAbility.FuelBurnRate > 0 ? fuelBurned / thrustAbility.FuelBurnRate : 0;

            return Dispatch(Pulsar4X.Movement.NewtonThrustAction.CreateCommand(
                faction.Id, commanded, thrust.NodeTime, deltaV, burnSeconds));
        }

        private CommandResult TranslateWarpMove(Entity faction, Entity commanded, GameCommand command)
        {
            var warp = (Pulsar4X.Api.WarpMoveCommand)command;
            if (!TryResolve(warp.DestinationId, out var destination))
                return CommandResult.Reject($"Entity {warp.DestinationId} not found.");

            // Visibility enforced at the boundary: a faction can only warp to what it can see.
            if (destination.Manager == null
                || !destination.Manager.IsEntityVisibleToFaction(destination, faction.Id))
                return CommandResult.Reject($"Entity {warp.DestinationId} not found.");

            DateTime now = commanded.StarSysDateTime;
            try
            {
                if (warp.InsertionPointRelative is { } insertion)
                    return Pulsar4X.Movement.WarpMoveAction.CreateCommand(commanded, destination, now,
                            new Pulsar4X.Orbital.Vector3(insertion.X, insertion.Y, insertion.Z))
                        ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                        : CommandResult.Reject("Command rejected by engine validation.");

                return Dispatch(Pulsar4X.Movement.WarpMoveAction.CreateCommandEZ(commanded, destination, now));
            }
            catch (Exception e)
            {
                // The intercept/insertion math throws on movement states it can't predict
                // (e.g. an entity with no velocity); reject rather than crash the server.
                return CommandResult.Reject($"Warp could not be plotted: {e.Message}");
            }
        }

        // ----- fire control (commanded entity: the ship) -----

        private CommandResult TranslateSetFireControlWeapons(Entity faction, Entity commanded, GameCommand command)
        {
            var assign = (SetFireControlWeaponsCommand)command;
            bool accepted = Pulsar4X.Weapons.SetWeaponsFireControlOrder.CreateCommand(
                _game, commanded.StarSysDateTime, faction.Id, commanded.Id,
                assign.FireControlId, assign.WeaponIds.ToList());
            return accepted
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject("Command rejected by engine validation.");
        }

        private CommandResult TranslateSetFireControlTarget(Entity faction, Entity commanded, GameCommand command)
        {
            var target = (SetFireControlTargetCommand)command;
            if (!TryResolve(target.TargetId, out var targetEntity))
                return CommandResult.Reject($"Entity {target.TargetId} not found.");
            // A faction can only target what it can see (no locking onto undetected entities). A colony on the body the
            // ship orbits is in plain view (colonies have no sensor profile; see GroundStrike).
            if (targetEntity.Manager == null
                || !(targetEntity.Manager.IsEntityVisibleToFaction(targetEntity, faction.Id)
                     || (Pulsar4X.Weapons.GroundStrike.IsGroundTarget(targetEntity) && Pulsar4X.Weapons.GroundStrike.OrbitsBodyOf(commanded, targetEntity))))
                return CommandResult.Reject($"Entity {target.TargetId} not found.");

            bool accepted = Pulsar4X.Weapons.SetTargetFireControlOrder.CreateCommand(
                _game, commanded.StarSysDateTime, faction.Id, commanded.Id,
                target.FireControlId, target.TargetId, target.InstallationSlotId,
                target.StrikeInS is { } strikeIn ? commanded.StarSysDateTime + TimeSpan.FromSeconds(Math.Max(0, strikeIn)) : null);
            return accepted
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject("Command rejected by engine validation.");
        }

        private CommandResult TranslateAssignOrdnance(Entity faction, Entity commanded, GameCommand command)
        {
            var assign = (AssignOrdnanceCommand)command;
            bool accepted = Pulsar4X.Weapons.SetOrdinanceToWpnOrder.CreateCommand(
                _game, commanded.StarSysDateTime, faction.Id, commanded.Id,
                assign.WeaponId, assign.OrdnanceDesignId);
            return accepted
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject("Command rejected by engine validation.");
        }

        private CommandResult TranslateSetFireMode(Entity faction, Entity commanded, GameCommand command)
        {
            var mode = (SetFireModeCommand)command;
            bool accepted = Pulsar4X.Weapons.SetOpenFireControlOrder.CreateCmd(
                _game, faction.Id, commanded.Id, mode.FireControlId,
                mode.OpenFire
                    ? Pulsar4X.Weapons.SetOpenFireControlOrder.FireModes.OpenFire
                    : Pulsar4X.Weapons.SetOpenFireControlOrder.FireModes.CeaseFire);
            return accepted
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject("Command rejected by engine validation.");
        }

        private CommandResult TranslateSetPointDefenceSettings(Entity faction, Entity commanded, GameCommand command)
        {
            var settings = (SetPointDefenceSettingsCommand)command;
            bool accepted = Pulsar4X.Weapons.SetPointDefenceSettingsOrder.CreateCommand(
                _game, faction.Id, commanded.Id,
                (Pulsar4X.Weapons.PointDefenceMode)settings.Mode,
                (Pulsar4X.Weapons.TargetingPriority)settings.Priority,
                (Pulsar4X.Weapons.InterceptorDoctrine)settings.Doctrine,
                settings.ShotsPerIncoming);
            return accepted
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject("Command rejected by engine validation.");
        }

        // ----- captain (commanded entity: the ship). The fleet commander is the flagship's captain. -----

        private CommandResult TranslateAssignCaptain(Entity faction, Entity commanded, GameCommand command)
        {
            var assign = (AssignCaptainCommand)command;
            if (!commanded.TryGetDataBlob<ShipInfoDB>(out var shipInfo))
                return CommandResult.Reject("A captain sits a ship.");

            if (assign.CommanderId < 0)
            {
                if (shipInfo.CommanderID >= 0 && TryResolve(shipInfo.CommanderID, out var sitting))
                    ShipLogBook.NoteLeftPost(commanded, sitting, commanded.StarSysDateTime, "command");
                ClearChair(commanded, shipInfo);
                PublishPersonnelChanged(commanded);
                return CommandResult.Ok(Guid.NewGuid().ToString("N"));
            }

            if (ShipCrew.Automated(commanded))
                return CommandResult.Reject("This ship has no bridge: it is automated and has no captain.");
            if (commanded.TryGetDataBlob<ComponentInstancesDB>(out _) && ShipCrew.SplitOf(commanded).OfficerSlots < 1)
                return CommandResult.Reject("This ship's bridge has no officer slot for a captain.");
            if (!CommandGate.HasCaptainSeat(commanded))
                return CommandResult.Reject(CrewText.NoCaptainSeat);

            if (!TryResolve(assign.CommanderId, out var officer)
                || officer.FactionOwnerID != faction.Id
                || !officer.TryGetDataBlob<CommanderDB>(out var commanderDB))
                return CommandResult.Reject($"Officer {assign.CommanderId} not found.");

            if (commanderDB.Type != DataStructures.CommanderTypes.Navy)
                return CommandResult.Reject("Only a navy officer can captain a ship.");

            if (NavalAcademyCourse.IsEnrolled(_game, officer.Id))
                return CommandResult.Reject("This officer is already on a course.");

            if (HoldsOtherPost(officer, commanderDB, commanded))
                return CommandResult.Reject("This officer already holds a post.");

            var vacated = new List<Entity>();
            if (commanderDB.AssignedTo >= 0 && commanderDB.AssignedTo != commanded.Id
                && TryResolve(commanderDB.AssignedTo, out var previousShip))
            {
                ClearOfficer(previousShip, officer.Id, commanded.Id, vacated);
            }
            ClearOfficerFromFleet(faction, officer.Id, commanded.Id, vacated);
            vacated.AddRange(CommandGate.ClearFlagSeatsOf(_game, officer.Id));
            vacated.AddRange(OfficerSeatsDB.ClearSeatsOf(_game, officer.Id));

            int leaving = shipInfo.CommanderID;
            bool alreadySeated = leaving == officer.Id;
            Entity? bumped = null;
            if (!alreadySeated && leaving >= 0 && TryResolve(leaving, out var leavingOfficer))
            {
                bumped = leavingOfficer;
                if (leavingOfficer.TryGetDataBlob<CommanderDB>(out var leavingDB)
                    && leavingDB.AssignedTo == commanded.Id)
                    leavingDB.AssignedTo = -1;
            }

            shipInfo.CommanderID = officer.Id;
            commanderDB.AssignedTo = commanded.Id;

            if (bumped != null)
                ShipLogBook.NoteLeftPost(commanded, bumped, commanded.StarSysDateTime, "command");
            if (!alreadySeated)
                ShipLogBook.NoteTookPost(commanded, officer, commanded.StarSysDateTime, "command");

            PublishPersonnelChanged(commanded);
            foreach (var ship in vacated)
                PublishPersonnelChanged(ship);

            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // ----- Flag Officer, autofill, HQ, hub-and-spoke (docs/plans/bridge-levels-review.md) -----

        private CommandResult TranslateAssignFlagOfficer(Entity faction, Entity commanded, GameCommand command)
        {
            var assign = (AssignFlagOfficerCommand)command;
            var (mounted, _) = CommandGate.FlagBridgeOf(commanded);
            if (!commanded.HasDataBlob<ShipInfoDB>() || mounted == FlagReach.None)
                return CommandResult.Reject("A Flag Officer sits a Flag Bridge. Fit a Command Room with a rated Flag Deck on this ship or station first.");
            if (!commanded.TryGetDataBlob<FlagBridgeDB>(out var flag))
            {
                flag = new FlagBridgeDB { Rated = mounted };
                commanded.SetDataBlob(flag);
            }

            if (assign.CommanderId < 0)
            {
                if (flag.FlagOfficerID >= 0 && TryResolve(flag.FlagOfficerID, out var sitting))
                    ShipLogBook.NoteLeftPost(commanded, sitting, commanded.StarSysDateTime, "flag");
                FlagBridgeDB.Unseat(commanded, flag);
                PublishPersonnelChanged(commanded);
                return CommandResult.Ok(Guid.NewGuid().ToString("N"));
            }

            if (!TryResolve(assign.CommanderId, out var officer)
                || officer.FactionOwnerID != faction.Id
                || !officer.TryGetDataBlob<CommanderDB>(out var commanderDB))
                return CommandResult.Reject($"Officer {assign.CommanderId} not found.");
            if (commanderDB.Type != DataStructures.CommanderTypes.Navy)
                return CommandResult.Reject("Only a navy officer can be a Flag Officer.");
            if (NavalAcademyCourse.IsEnrolled(_game, officer.Id))
                return CommandResult.Reject("This officer is already on a course.");
            if (HoldsOtherPost(officer, commanderDB, commanded))
                return CommandResult.Reject("This officer already holds a post.");

            // A captain's chair or another flag seat this officer holds is left empty; any rank may sit (a low rank caps reach).
            var vacated = new List<Entity>();
            ClearOfficerFromFleet(faction, officer.Id, -1, vacated);
            vacated.AddRange(CommandGate.ClearFlagSeatsOf(_game, officer.Id, commanded.Id));
            if (commanded.TryGetDataBlob<ShipInfoDB>(out var info) && info.CommanderID == officer.Id)
            {
                info.CommanderID = -1;
                vacated.Add(commanded);
            }
            vacated.AddRange(OfficerSeatsDB.ClearSeatsOf(_game, officer.Id));
            int leaving = flag.FlagOfficerID;
            if (leaving >= 0 && leaving != officer.Id && TryResolve(leaving, out var bumped))
            {
                if (bumped.TryGetDataBlob<CommanderDB>(out var bumpedDb) && bumpedDb.AssignedTo == commanded.Id)
                    bumpedDb.AssignedTo = -1;
                ShipLogBook.NoteLeftPost(commanded, bumped, commanded.StarSysDateTime, "flag");
            }
            flag.FlagOfficerID = officer.Id;
            commanderDB.AssignedTo = commanded.Id;
            if (leaving != officer.Id)
                ShipLogBook.NoteTookPost(commanded, officer, commanded.StarSysDateTime, "flag");
            foreach (var ship in AutofilledBy(commanded))
                vacated.Add(ship);

            PublishPersonnelChanged(commanded);
            foreach (var ship in vacated)
                if (ship.Id != commanded.Id)
                    PublishPersonnelChanged(ship);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        /// <summary>True when the officer sits somewhere an officer's order does not empty, like a lab: a post that is no ship and no officer seat.</summary>
        private bool HoldsOtherPost(Entity officer, CommanderDB commanderDB, Entity commanded)
            => commanderDB.AssignedTo >= 0 && commanderDB.AssignedTo != commanded.Id
               && (!TryResolve(commanderDB.AssignedTo, out var post)
                   || !post.HasDataBlob<ShipInfoDB>() && !OfficerSeatsDB.OfficersOn(post).Contains(officer.Id));

        // One officer seat of a ship, station or colony (docs/design/officer-seats.md).
        private CommandResult TranslateAssignOfficerSeat(Entity faction, Entity commanded, GameCommand command)
        {
            var assign = (AssignOfficerSeatCommand)command;
            if (!commanded.TryGetDataBlob<OfficerSeatsDB>(out var db) || db.Seats.Find(s => s.Id == assign.SeatId) is not { } seat)
                return CommandResult.Reject("That officer seat is gone.");
            // A colony's civilian heads have their own commands and rules (a ship refuses them there).
            if (seat.Role == OfficerSeatRole.Market)
                return assign.CommanderId < 0
                    ? TranslateUnseatMarketHead(faction, commanded, new UnseatMarketHeadCommand(commanded.Id))
                    : TranslateSeatMarketHead(faction, commanded, new SeatMarketHeadCommand(commanded.Id, assign.CommanderId));
            if (seat.Role == OfficerSeatRole.Industry)
                return assign.CommanderId < 0
                    ? TranslateUnseatIndustryHead(faction, commanded, new UnseatIndustryHeadCommand(commanded.Id))
                    : TranslateSeatIndustryHead(faction, commanded, new SeatIndustryHeadCommand(commanded.Id, assign.CommanderId));
            commanded.TryGetDataBlob<ShipInfoDB>(out var shipInfo);
            if (seat.Role == OfficerSeatRole.Captain)
            {
                if (shipInfo == null)
                    return CommandResult.Reject("A captain sits a ship.");
                if (OfficerSeatsDB.CaptainSeat(commanded) == seat)
                    return TranslateAssignCaptain(faction, commanded, new AssignCaptainCommand(commanded.Id, assign.CommanderId));
            }

            string post = "the " + seat.Role + " seat";
            if (assign.CommanderId < 0)
            {
                Unseat();
                PublishPersonnelChanged(commanded);
                return CommandResult.Ok(Guid.NewGuid().ToString("N"));
            }

            if (!TryResolve(assign.CommanderId, out var officer)
                || officer.FactionOwnerID != faction.Id
                || !officer.TryGetDataBlob<CommanderDB>(out var commanderDB))
                return CommandResult.Reject($"Officer {assign.CommanderId} not found.");
            if (commanderDB.Type != DataStructures.CommanderTypes.Navy)
                return CommandResult.Reject("Only a navy officer can take an officer seat.");
            if (NavalAcademyCourse.IsEnrolled(_game, officer.Id))
                return CommandResult.Reject("This officer is already on a course.");
            if (HoldsOtherPost(officer, commanderDB, commanded))
                return CommandResult.Reject("This officer already holds a post.");
            if (seat.OfficerID == officer.Id)
                return CommandResult.Ok(Guid.NewGuid().ToString("N"));

            // One officer, one seat: the captain's chair, flag seat or other officer seat they hold is left empty.
            var vacated = new List<Entity>();
            ClearOfficerFromFleet(faction, officer.Id, commanded.Id, vacated);
            if (shipInfo != null && shipInfo.CommanderID == officer.Id)
            {
                ShipLogBook.NoteLeftPost(commanded, officer, commanded.StarSysDateTime, "command");
                shipInfo.CommanderID = -1;
            }
            vacated.AddRange(CommandGate.ClearFlagSeatsOf(_game, officer.Id));
            vacated.AddRange(OfficerSeatsDB.ClearSeatsOf(_game, officer.Id));
            Unseat();
            seat.OfficerID = officer.Id;
            commanderDB.AssignedTo = commanded.Id;
            ShipLogBook.NoteTookPost(commanded, officer, commanded.StarSysDateTime, post);

            PublishPersonnelChanged(commanded);
            foreach (var holder in vacated)
                if (holder.Id != commanded.Id)
                    PublishPersonnelChanged(holder);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));

            void Unseat()
            {
                if (seat.OfficerID < 0)
                    return;
                if (TryResolve(seat.OfficerID, out var sitting))
                    ShipLogBook.NoteLeftPost(commanded, sitting, commanded.StarSysDateTime, post);
                OfficerSeatsDB.Release(commanded, seat.OfficerID);
                seat.OfficerID = -1;
            }
        }

        private CommandResult TranslateSetFlagAutofill(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetFlagAutofillCommand)command;
            var (mounted, _) = CommandGate.FlagBridgeOf(commanded);
            if (mounted == FlagReach.None)
                return CommandResult.Reject("Only a Flag Bridge has a Flag Officer to fill captains. Fit a Command Room with a rated Flag Deck first.");
            if (!commanded.TryGetDataBlob<FlagBridgeDB>(out var flag))
            {
                flag = new FlagBridgeDB { Rated = mounted };
                commanded.SetDataBlob(flag);
            }
            flag.AutofillCaptains = set.Autofill;
            if (set.Autofill && flag.FlagOfficerID < 0)
                return CommandResult.Ok(Guid.NewGuid().ToString("N"));
            foreach (var ship in AutofilledBy(commanded))
                PublishPersonnelChanged(ship);
            PublishPersonnelChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSetFleetHeadquarters(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetFleetHeadquartersCommand)command;
            if (!commanded.TryGetDataBlob<FleetDB>(out var fleetDB))
                return CommandResult.Reject("The commanded entity is not a fleet.");
            if (set.HeadquartersId < 0)
            {
                fleetDB.HeadquartersID = -1;
                PublishOrdersChanged(commanded);
                return CommandResult.Ok(Guid.NewGuid().ToString("N"));
            }
            if (!TryResolve(set.HeadquartersId, out var hq) || hq.FactionOwnerID != faction.Id || !hq.HasDataBlob<ShipInfoDB>())
                return CommandResult.Reject("The HQ must be one of your own ships or stations.");
            if (CommandGate.FlagBridgeOf(hq).mounted == FlagReach.None)
                return CommandResult.Reject("The HQ needs a Flag Bridge. Fit a Command Room with a rated Flag Deck on it first.");
            fleetDB.HeadquartersID = hq.Id;
            AutofillUnder(commanded);
            PublishOrdersChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateFleetHubAndSpoke(Entity faction, Entity commanded, GameCommand command)
        {
            var hub = (FleetHubAndSpokeCommand)command;
            if (RejectUnlessFleet(commanded) is { } notFleet)
                return notFleet;
            if (!TryResolve(hub.HubId, out var colony) || !colony.TryGetDataBlob<ColonyInfoDB>(out var info))
                return CommandResult.Reject("The hub must be a colony.");
            if (colony.FactionOwnerID != faction.Id)
                return CommandResult.Reject("The colony is not yours.");
            if (!InLogisticsReach(commanded, colony.Id))
                return RejectTradeReach(commanded);
            int anchor = info.PlanetEntity != null && info.PlanetEntity.IsValid ? info.PlanetEntity.Id : colony.Id;
            var goal = new Goal(GoalType.FleetHubAndSpoke)
            {
                Name = "Hub and spoke",
                SourceEntityId = colony.Id,
                TargetEntityID = anchor,
            };
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        // ----- administrator (commanded entity: the colony). One chair, the first post at colony level or wider. -----

        private CommandResult TranslateAssignAdministrator(Entity faction, Entity commanded, GameCommand command)
        {
            var assign = (AssignAdministratorCommand)command;
            if (!commanded.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("An administrator sits a colony.");

            var chair = ColonyChair(commanded);
            if (chair == null)
                return CommandResult.Reject("This colony has no administrative post.");

            if (assign.CommanderId < 0)
            {
                if (chair.CommanderID >= 0 && TryResolve(chair.CommanderID, out var sitting))
                {
                    ShipLogBook.NoteLeftPost(commanded, sitting, commanded.StarSysDateTime, "the post");
                    if (sitting.TryGetDataBlob<CommanderDB>(out var sittingDB)
                        && sittingDB.AssignedTo == commanded.Id)
                        sittingDB.AssignedTo = -1;
                }
                chair.CommanderID = -1;
                chair.Commander = null;
                PublishPersonnelChanged(commanded);
                return CommandResult.Ok(Guid.NewGuid().ToString("N"));
            }

            if (!TryResolve(assign.CommanderId, out var person)
                || person.FactionOwnerID != faction.Id
                || !person.TryGetDataBlob<CommanderDB>(out var commanderDB))
                return CommandResult.Reject($"Civilian {assign.CommanderId} not found.");

            if (commanderDB.Type != DataStructures.CommanderTypes.Civilian)
                return CommandResult.Reject("Only a civilian can administer a colony.");

            // The city-hall chair and the industry seat need different people.
            var industryRefusal = IndustrySeat.ChairRefusal(person);
            if (industryRefusal != null)
                return CommandResult.Reject(industryRefusal);

            if (chair.CommanderID == person.Id)
                return CommandResult.Ok(Guid.NewGuid().ToString("N"));

            var vacated = new List<Entity>();
            if (commanderDB.AssignedTo >= 0
                && commanderDB.AssignedTo != commanded.Id
                && TryResolve(commanderDB.AssignedTo, out var previous))
            {
                ClearPostedCivilian(previous, person, vacated);
            }

            int leaving = chair.CommanderID;
            if (leaving >= 0 && leaving != person.Id && TryResolve(leaving, out var bumped))
            {
                ShipLogBook.NoteLeftPost(commanded, bumped, commanded.StarSysDateTime, "the post");
                if (bumped.TryGetDataBlob<CommanderDB>(out var bumpedDB)
                    && bumpedDB.AssignedTo == commanded.Id)
                    bumpedDB.AssignedTo = -1;
            }

            chair.CommanderID = person.Id;
            chair.Commander = commanderDB;
            commanderDB.AssignedTo = commanded.Id;
            ShipLogBook.NoteTookPost(commanded, person, commanded.StarSysDateTime, "the post");

            PublishPersonnelChanged(commanded);
            foreach (var entity in vacated)
                PublishPersonnelChanged(entity);

            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // ----- industry head (commanded entity: the colony). A seat apart from the city-hall chair. -----

        private CommandResult TranslateSeatIndustryHead(Entity faction, Entity commanded, GameCommand command)
        {
            var seat = (SeatIndustryHeadCommand)command;
            if (!commanded.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("An industry head sits a colony.");

            Entity? person = TryResolve(seat.CommanderId, out var found) ? found : null;
            if (person != null && person.FactionOwnerID != faction.Id)
                person = null;

            var refusal = IndustrySeat.SeatRefusal(commanded, person, seat.CommanderId);
            if (refusal != null)
                return CommandResult.Reject(refusal);

            // The head may be moving from another colony: both colonies' views change.
            Entity? from = IndustrySeat.HoldsIndustrySeat(person!, out var previous) && previous.Id != commanded.Id ? previous : null;
            refusal = IndustrySeat.Seat(commanded, person!, commanded.StarSysDateTime);
            if (refusal != null)
                return CommandResult.Reject(refusal);

            PublishPersonnelChanged(commanded);
            if (from != null)
                PublishPersonnelChanged(from);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateUnseatIndustryHead(Entity faction, Entity commanded, GameCommand command)
        {
            var refusal = IndustrySeat.Unseat(commanded, commanded.StarSysDateTime);
            if (refusal != null)
                return CommandResult.Reject(refusal);
            PublishPersonnelChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // ----- market head and warehouse stock rules (commanded entity: the colony). -----

        private CommandResult TranslateSeatMarketHead(Entity faction, Entity commanded, GameCommand command)
        {
            var seat = (SeatMarketHeadCommand)command;
            if (!commanded.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("A market head sits a colony.");
            Entity? person = TryResolve(seat.CommanderId, out var found) ? found : null;
            if (person != null && person.FactionOwnerID != faction.Id)
                person = null;
            var refusal = MarketSeat.SeatRefusal(commanded, person, seat.CommanderId);
            if (refusal != null)
                return CommandResult.Reject(refusal);
            Entity? from = MarketSeat.HoldsMarketSeat(person!, out var previous) && previous.Id != commanded.Id ? previous : null;
            refusal = MarketSeat.Seat(commanded, person!, commanded.StarSysDateTime);
            if (refusal != null)
                return CommandResult.Reject(refusal);
            PublishPersonnelChanged(commanded);
            if (from != null)
                PublishPersonnelChanged(from);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateUnseatMarketHead(Entity faction, Entity commanded, GameCommand command)
        {
            var refusal = MarketSeat.Unseat(commanded, commanded.StarSysDateTime);
            if (refusal != null)
                return CommandResult.Reject(refusal);
            PublishPersonnelChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSetStockRule(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetStockRuleCommand)command;
            return StockRuleResult(commanded, Pulsar4X.Logistics.StockRules.Set(commanded, set.CargoId, set.Min, set.Max));
        }

        private CommandResult TranslateSetStockRange(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetStockRangeCommand)command;
            return StockRuleResult(commanded, Pulsar4X.Logistics.StockRules.SetRange(commanded, set.CargoId, set.MarketMin, set.IndustryMin, set.IndustryMax, set.MarketMax));
        }

        private CommandResult TranslateSetAdminManagesWarehouse(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetAdminManagesWarehouse)command;
            return StockRuleResult(commanded, Pulsar4X.Logistics.StockRules.SetAdminManagesWarehouse(commanded, set.Enabled));
        }

        private CommandResult TranslateResetStockRuleToAdmin(Entity faction, Entity commanded, GameCommand command)
            => StockRuleResult(commanded, Pulsar4X.Logistics.WarehouseAdmin.Reset(commanded, ((ResetStockRuleToAdminCommand)command).CargoId));

        // A changed Make may pause or resume a passive producer, and with it that producer's power draw.
        private static CommandResult StockRuleResult(Entity commanded, string? refusal)
        {
            if (refusal != null)
                return CommandResult.Reject(refusal);
            if (Pulsar4X.Logistics.StockRules.UsesPlayerStockRules(commanded))
                Pulsar4X.Energy.ColonyPowerProcessor.RefreshIfIdleStateChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // A direct write, like the stock rules: the order only changes who gets the power.
        private CommandResult TranslateSetPowerPriority(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetPowerPriorityCommand)command;
            if (set.Order == null)
                return CommandResult.Reject("No priority order given.");
            var order = set.Order.Select(e => (Pulsar4X.Energy.PowerPriority)(int)e).ToList();
            var refusal = Pulsar4X.Energy.ColonyPowerProcessor.SetPriorityOrder(commanded, order);
            if (refusal != null)
                return CommandResult.Reject(refusal);
            PublishEntityChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // The ship's twin of the colony order: a direct write that only changes who gets the plant's output.
        private CommandResult TranslateSetShipPowerPriority(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetShipPowerPriorityCommand)command;
            if (set.Order == null)
                return CommandResult.Reject("No priority order given.");
            var order = set.Order.Select(e => (Pulsar4X.Energy.ShipPowerPriority)(int)e).ToList();
            var refusal = Pulsar4X.Energy.EnergyGenProcessor.SetPriorityOrder(commanded, order);
            if (refusal != null)
                return CommandResult.Reject(refusal);
            PublishEntityChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // A direct write: the switch only says whether the link's next pass runs.
        private CommandResult TranslateSetSurfaceLink(Entity faction, Entity commanded, GameCommand command)
        {
            if (!commanded.TryGetDataBlob<SurfaceLinkDB>(out var link))
                return CommandResult.Reject("Only a station has a surface link.");
            link.Enabled = ((SetSurfaceLinkCommand)command).Enabled;
            PublishEntityChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // A direct write: the switch only says whether the next needs pass grows food. The grid drops the farms' load now.
        private CommandResult TranslateSetFarmsPaused(Entity faction, Entity commanded, GameCommand command)
        {
            ColonyNeeds.Ensure(commanded);
            if (!commanded.TryGetDataBlob<ColonyNeedsDB>(out var needs) || ColonyNeeds.FarmPoints(commanded) <= 0)
                return CommandResult.Reject("This colony has no farms.");
            needs.FarmsPaused = ((SetFarmsPausedCommand)command).Paused;
            Pulsar4X.Energy.ColonyPowerProcessor.RefreshDemand(commanded);
            PublishEntityChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateClearStockRule(Entity faction, Entity commanded, GameCommand command)
        {
            var clear = (ClearStockRuleCommand)command;
            var refusal = Pulsar4X.Logistics.StockRules.Refusal(commanded, clear.CargoId, null, null);
            if (refusal != null)
                return CommandResult.Reject(refusal);
            Pulsar4X.Logistics.StockRules.Clear(commanded, clear.CargoId);
            return StockRuleResult(commanded, null);
        }

        // A ship bridge is not a colony chair. Extra posts are not listed.
        private static AdminSpaceAbilityState? ColonyChair(Entity colony)
        {
            if (!colony.TryGetDataBlob<AdminSpaceDB>(out var admin))
                return null;
            foreach (var seat in admin.CommanderSeats)
            {
                if (seat.SeatType >= AdminLevel.Colony)
                    return seat;
            }
            return null;
        }

        // Leaves every admin seat on the previous entity that this civilian holds.
        // The previous post is found by the person, not by the component name.
        private static void ClearPostedCivilian(Entity previous, Entity person, List<Entity> vacated)
        {
            if (!person.TryGetDataBlob<CommanderDB>(out var commanderDB))
                return;

            bool left = false;
            if (previous.TryGetDataBlob<AdminSpaceDB>(out var admin))
            {
                foreach (var seat in admin.CommanderSeats)
                {
                    if (seat.CommanderID != person.Id)
                        continue;
                    seat.CommanderID = -1;
                    seat.Commander = null;
                    left = true;
                }
            }

            if (commanderDB.AssignedTo == previous.Id)
                commanderDB.AssignedTo = -1;
            if (!left)
                return;

            ShipLogBook.NoteLeftPost(previous, person, previous.StarSysDateTime, "the post");
            if (!vacated.Contains(previous))
                vacated.Add(previous);
        }

        private CommandResult TranslateHireCandidate(Entity faction, Entity commanded, GameCommand command)
        {
            var hire = (HireCandidateCommand)command;
            if (!commanded.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("Candidates are hired from a colony.");

            Entity? post = null;
            if (hire.Role == Pulsar4X.Api.HireRole.Administrator && hire.PostColonyId >= 0)
            {
                if (!TryResolve(hire.PostColonyId, out post) || post.FactionOwnerID != faction.Id || !post.HasDataBlob<ColonyInfoDB>())
                    return CommandResult.Reject($"Colony {hire.PostColonyId} not found.");
                if (ColonyChair(post) == null)
                    return CommandResult.Reject("This colony has no administrative post.");
            }

            var role = hire.Role == Pulsar4X.Api.HireRole.Administrator
                ? Pulsar4X.People.HireRole.Administrator
                : Pulsar4X.People.HireRole.LabTechnician;
            var reason = Recruitment.Hire(faction, commanded, hire.CandidateId, role, out var admin, out _);
            if (reason != null)
                return CommandResult.Reject(reason);

            if (post != null && admin != null)
                return TranslateAssignAdministrator(faction, post, new AssignAdministratorCommand(post.Id, admin.Id));

            PublishPersonnelChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateTrainAcademyClass(Entity faction, Entity commanded, GameCommand command)
        {
            var train = (TrainAcademyClassCommand)command;
            var reason = NavalAcademyCourse.TryTrain(commanded, train.ComponentId, train.Count);
            return reason == null
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject(reason);
        }

        private CommandResult TranslateAcademyCommandCourse(Entity faction, Entity commanded, GameCommand command)
        {
            var course = (AcademyCommandCourseCommand)command;
            if (!TryResolve(course.CommanderId, out var officer) || officer.FactionOwnerID != faction.Id)
                return CommandResult.Reject($"Officer {course.CommanderId} not found.");
            var reason = NavalAcademyCourse.TryCommand(commanded, course.ComponentId, officer);
            return reason == null
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject(reason);
        }

        private CommandResult TranslateCancelAcademyCourse(Entity faction, Entity commanded, GameCommand command)
        {
            var cancel = (CancelAcademyCourseCommand)command;
            var reason = NavalAcademyCourse.TryCancel(commanded, cancel.ComponentId, cancel.CohortId);
            return reason == null
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject(reason);
        }


        private CommandResult TranslateTrainAcademyCrew(Entity faction, Entity commanded, GameCommand command)
        {
            var train = (TrainAcademyCrewCommand)command;
            if (!commanded.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("Crew train at a colony's academy.");
            if (train.Count <= 0)
                return CommandResult.Reject("Enrol at least one trainee.");
            var reason = NavalAcademyCourse.TryTrainCrew(commanded, train.ComponentId, train.Count, train.SpeciesId);
            return reason == null
                ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject(reason);
        }

        private CommandResult TranslateTopUpCrew(Entity faction, Entity commanded, GameCommand command)
        {
            var topUp = (TopUpCrewCommand)command;
            if (CrewTransferCheck(faction, commanded, topUp.ColonyId, out var colony) is { } rejected)
                return rejected;
            if (ShipCrew.Automated(commanded))
                return CommandResult.Reject("This ship has no bridge: it is automated and carries no crew.");
            if (topUp.Count == 0 || topUp.Count < -1)
                return CommandResult.Reject("Top up at least one crew, or -1 to fill.");
            int room = ShipCrew.SplitOf(commanded).Capacity - ShipCrew.CrewAboard(commanded);
            if (room <= 0)
                return CommandResult.Reject("The ship has a full crew.");
            if (ShipCrew.Available(colony, 1) <= 0)
                return CommandResult.Reject(ShipCrew.CrewsFromPopulation(colony) ? "The colony has no people." : "The colony's crew pool is empty.");
            ShipCrew.TopUp(commanded, colony, topUp.Count);
            PublishEntityChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateCrewToPool(Entity faction, Entity commanded, GameCommand command)
        {
            var down = (CrewToPoolCommand)command;
            if (CrewTransferCheck(faction, commanded, down.ColonyId, out var colony) is { } rejected)
                return rejected;
            if (down.Count == 0 || down.Count < -1)
                return CommandResult.Reject("Send down at least one crew, or -1 for everyone.");
            if (ShipCrew.CrewAboard(commanded) <= 0)
                return CommandResult.Reject("Nobody is aboard.");
            ShipCrew.ToPool(commanded, colony, down.Count);
            PublishEntityChanged(commanded);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        /// <summary>A crew transfer is one owned ship and one owned colony. Null when the pair is valid.</summary>
        private CommandResult? CrewTransferCheck(Entity faction, Entity ship, int colonyId, out Entity colony)
        {
            colony = null!;
            if (!ship.HasDataBlob<ShipInfoDB>())
                return CommandResult.Reject("Crew move to or from one ship.");
            if (!TryResolve(colonyId, out colony) || colony.FactionOwnerID != faction.Id || !colony.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject($"Colony {colonyId} not found.");
            if (ShipCrew.TransferRefusal(ship, colony) is { } refusal)
                return CommandResult.Reject(refusal);
            return null;
        }

        private CommandResult TranslateHaulPair(Entity faction, Entity commanded, GameCommand command)
        {
            var haul = (HaulPairCommand)command;
            if (commanded.HasDataBlob<FleetDB>())
                return CommandResult.Reject("Haul is one ship.");
            if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;
            if (!commanded.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject("The ship has no cargo storage.");
            if (string.IsNullOrEmpty(haul.CargoId))
                return CommandResult.Reject("Cargo id is required.");
            if (!TryResolve(haul.SourceId, out var source) || !TryResolve(haul.DestId, out var dest)
                || !LogisticsSpan.ContractReaches(commanded, source, dest))
                return RejectTradeReach(commanded);
            if (source.Id == dest.Id
                || !source.HasDataBlob<ColonyInfoDB>()
                || !dest.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("The contract needs two colonies.");
            if (source.FactionOwnerID != commanded.FactionOwnerID || dest.FactionOwnerID != commanded.FactionOwnerID)
                return CommandResult.Reject("The colony is not yours.");
            if (!source.HasDataBlob<CargoStorageDB>() || !dest.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject("The colony has no warehouse.");

            var goal = new Goal(GoalType.Freighter)
            {
                CargoId = haul.CargoId,
                SourceEntityId = source.Id,
                DestEntityId = dest.Id,
                TargetEntityID = ColonyAnchor(dest),
            };
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        private CommandResult TranslateTradePair(Entity faction, Entity commanded, GameCommand command)
        {
            var trade = (TradePairCommand)command;
            if (commanded.HasDataBlob<FleetDB>())
                return CommandResult.Reject("Trade is one ship.");
            if (RejectGoalWithoutCaptain(commanded) is { } rejected)
                return rejected;
            if (!commanded.HasDataBlob<CargoStorageDB>())
                return CommandResult.Reject("The ship has no cargo storage.");
            if (string.IsNullOrEmpty(trade.CargoId))
                return CommandResult.Reject("Cargo id is required.");
            if (!TryResolve(trade.SourceId, out var source) || !TryResolve(trade.DestId, out var dest)
                || !LogisticsSpan.ContractReaches(commanded, source, dest))
                return RejectTradeReach(commanded);
            if (source.Id == dest.Id
                || !source.HasDataBlob<ColonyInfoDB>()
                || !dest.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("The contract needs two colonies.");

            var goal = new Goal(GoalType.Trade)
            {
                CargoId = trade.CargoId,
                SourceEntityId = source.Id,
                DestEntityId = dest.Id,
                TargetEntityID = ColonyAnchor(dest),
            };
            AgentProcessor.AssignGoal(commanded, goal);
            if (goal.Status == GoalStatus.Failed)
                return RejectGoal(faction, goal);
            return CommandResult.Ok(goal.Id);
        }

        static int ColonyAnchor(Entity colony)
        {
            if (colony.TryGetDataBlob<ColonyInfoDB>(out var info)
                && info.PlanetEntity != null
                && info.PlanetEntity.IsValid)
                return info.PlanetEntity.Id;
            return colony.Id;
        }

        private void ClearChair(Entity ship, ShipInfoDB shipInfo)
        {
            int leaving = shipInfo.CommanderID;
            shipInfo.CommanderID = -1;
            if (leaving >= 0
                && TryResolve(leaving, out var officer)
                && officer.TryGetDataBlob<CommanderDB>(out var commanderDB)
                && commanderDB.AssignedTo == ship.Id)
            {
                commanderDB.AssignedTo = -1;
            }
        }

        // Factory captains record the person only on the ship. Walk the fleet tree so moving
        // an officer clears the chair they actually sit, even when AssignedTo was never set.
        private static void ClearOfficerFromFleet(Entity faction, int commanderId, int exceptShipId, List<Entity> vacated)
        {
            if (!faction.TryGetDataBlob<FleetDB>(out var factionFleet) || factionFleet.RootDB == null)
                return;
            foreach (var child in factionFleet.RootDB.GetChildren())
                ClearOfficer(child, commanderId, exceptShipId, vacated);
        }

        private static void ClearOfficer(Entity node, int commanderId, int exceptShipId, List<Entity> vacated)
        {
            if (node.Id != exceptShipId
                && node.TryGetDataBlob<ShipInfoDB>(out var info)
                && info.CommanderID == commanderId)
            {
                if (node.Manager != null && node.Manager.TryGetGlobalEntityById(commanderId, out var officer))
                    ShipLogBook.NoteLeftPost(node, officer, node.StarSysDateTime, "command");
                info.CommanderID = -1;
                if (!vacated.Contains(node))
                    vacated.Add(node);
            }

            if (node.TryGetDataBlob<FleetDB>(out var fleetDB))
            {
                foreach (var child in fleetDB.GetChildren())
                    ClearOfficer(child, commanderId, exceptShipId, vacated);
            }
        }

        // ----- research (commanded entity: the lab) -----

        private CommandResult TranslateAssignScientist(Entity faction, Entity commanded, GameCommand command)
        {
            var assign = (AssignScientistCommand)command;
            if (!TryResolve(assign.ScientistId, out var scientist)
                || scientist.FactionOwnerID != faction.Id)
                return CommandResult.Reject($"Scientist {assign.ScientistId} not found.");

            return Dispatch(AssignScientistOrder.Create(commanded, assign.ScientistId));
        }

        private CommandResult TranslateUnassignScientist(Entity faction, Entity commanded, GameCommand command)
        {
            var unassign = (UnassignScientistCommand)command;
            return Dispatch(UnassignScientistOrder.Create(commanded, unassign.ScientistId));
        }

        private CommandResult TranslateSetResearchFunding(Entity faction, Entity commanded, GameCommand command)
        {
            var funding = (SetResearchFundingCommand)command;
            if (funding.FundingLevel is < 0 or > 5)
                return CommandResult.Reject("Funding level must be between 0 and 5.");

            return Dispatch(FundingChangedOrder.Create(commanded, (byte)funding.FundingLevel));
        }

        private CommandResult TranslateAddTechToQueue(Entity faction, Entity commanded, GameCommand command)
        {
            var add = (AddTechToQueueCommand)command;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return CommandResult.Reject("Faction has no info.");
            if (AddTechToQueueOrder.QueueRefusal(info.Data, add.TechId) is { } refusal)
                return CommandResult.Reject(refusal);
            return Dispatch(AddTechToQueueOrder.Create(commanded, add.TechId));
        }

        private CommandResult TranslateRemoveTechFromQueue(Entity faction, Entity commanded, GameCommand command)
        {
            var remove = (RemoveTechFromQueueCommand)command;
            return Dispatch(RemoveTechFromQueueOrder.Create(commanded, remove.TechId));
        }

        private CommandResult TranslateMoveTechInQueue(Entity faction, Entity commanded, GameCommand command)
        {
            var move = (MoveTechInQueueCommand)command;
            return move.MoveUp
                ? Dispatch(MoveUpInQueueOrder.Create(commanded, move.TechId))
                : Dispatch(MoveDownInQueueOrder.Create(commanded, move.TechId));
        }

        // ----- component design (commanded entity: the faction itself) -----

        private CommandResult TranslateCreateComponentDesign(Entity faction, Entity commanded, GameCommand command)
        {
            var create = (CreateComponentDesignCommand)command;
            if (commanded != faction)
                return CommandResult.Reject("A component design can only be created by commanding the faction itself.");

            if (string.IsNullOrWhiteSpace(create.Name))
                return CommandResult.Reject("The design needs a name.");

            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
                || !factionInfo.Data.ComponentTemplates.TryGetValue(create.TemplateId, out var template))
                return CommandResult.Reject($"Component template {create.TemplateId} not found.");

            if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTech))
                return CommandResult.Reject("The faction has no tech state.");

            try
            {
                // Like the research instant orders, design creation is a direct faction-data write
                // (no engine order exists): replay the inputs onto a fresh designer and finalise it,
                // which also registers the design's research project.
                var designer = DesignerInputs.Build(factionInfo.Data, factionTech, template,
                    create.Inputs ?? Array.Empty<DesignerInput>());
                designer.Name = create.Name;
                string? problem = designer.RangeGapProblem() ?? Pulsar4X.Energy.SolarPanelInputs.Problem(designer);
                if (problem != null)
                    return CommandResult.Reject($"The design is refused: {problem}");
                designer.CreateDesign(faction);
                Pulsar4X.Factions.FactionProfileLibrary.AutoSaveComponentDesign(faction, create.TemplateId, create.Name, create.Inputs);
            }
            catch (Exception e)
            {
                // Formula/attribute evaluation runs over moddable data; reject rather than crash.
                return CommandResult.Reject($"Design creation failed: {e.Message}");
            }

            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // ----- ship design (commanded entity: the faction itself) -----

        private CommandResult TranslateSaveShipDesign(Entity faction, Entity commanded, GameCommand command)
        {
            var save = (SaveShipDesignCommand)command;
            if (commanded != faction)
                return CommandResult.Reject("A ship design can only be saved by commanding the faction itself.");

            if (string.IsNullOrWhiteSpace(save.Name))
                return CommandResult.Reject("The design needs a name.");

            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
                return CommandResult.Reject("The faction has no data store.");

            if (!factionInfo.Data.Armor.TryGetValue(save.ArmorId, out var armor))
                return CommandResult.Reject($"Armor {save.ArmorId} not found.");

            if (save.ArmorThickness < 0 || save.ArmorTopBottom < 0)
                return CommandResult.Reject("Armor thickness cannot be negative.");

            if (save.SupportMaterialId != null && !factionInfo.Data.Armor.ContainsKey(save.SupportMaterialId))
                return CommandResult.Reject($"Support material {save.SupportMaterialId} not found.");

            if (save.Livery?.Problems() is { Count: > 0 } liveryProblems)
                return CommandResult.Reject($"Livery: {string.Join(" ", liveryProblems)}");

            // Resolve the component stacks against the faction's own designs — referencing another
            // faction's (or an unknown) component rejects here at the boundary.
            var components = new List<(ComponentDesign design, int count)>(save.Components?.Count ?? 0);
            foreach (var entry in save.Components ?? Array.Empty<ShipComponentCount>())
            {
                if (!factionInfo.ComponentDesigns.TryGetValue(entry.ComponentDesignId, out var componentDesign))
                    return CommandResult.Reject($"Component design {entry.ComponentDesignId} not found.");
                if (entry.Count < 0)
                    return CommandResult.Reject("Component counts cannot be negative.");
                // A design that has a deleted part may keep it; no other design gets it.
                if (entry.Count > 0 && componentDesign.IsDeleted
                    && !(!string.IsNullOrEmpty(save.DesignId) && factionInfo.ShipDesigns.TryGetValue(save.DesignId, out var before)
                         && before.Components.Any(c => c.design.UniqueID == entry.ComponentDesignId)))
                    return CommandResult.Reject($"{componentDesign.Name} was deleted, so a new design cannot have it.");
                if (entry.Count > 0 && Pulsar4X.Ships.Stations.MountRefusal(componentDesign, save.Station) is { } mountRefusal)
                    return CommandResult.Reject(mountRefusal);
                components.Add((componentDesign, entry.Count));
            }

            // A ship built from hull sections: the hull must hold together, and hold just the parts listed. Parts left loose are allowed (the
            // design is saved as not buildable), so a half-built ship can be kept.
            if (save.Hull is { Nodes.Count: > 0 } wantedHull
                && Pulsar4X.Ships.Hulls.HullAssembly.Build(wantedHull, components, Pulsar4X.Ships.ShipDesignLayout.DataFor(factionInfo), out var hullError) == null)
                return CommandResult.Reject($"Hull: {hullError}");
            if (save.Hull is { Nodes: null })
                return CommandResult.Reject("Hull: it has no list of parts.");

            // Pins name slots of the saved component list, so they are checked against it before anything changes.
            if (save.LayoutPins != null)
            {
                var slotIds = new HashSet<string>(StringComparer.Ordinal);
                for (int row = 0; row < components.Count; row++)
                    for (int n = 0; n < components[row].count; n++)
                        slotIds.Add(Pulsar4X.Ships.ShipFactory.SlotIdFor(components, row, n));
                foreach (var pin in save.LayoutPins)
                {
                    if (pin == null || !slotIds.Contains(pin.SlotId))
                        return CommandResult.Reject($"Layout pin names slot {pin?.SlotId} that the design does not have.");
                    if (!Pulsar4X.Ships.Layout.LayoutRules.IsValidRotation(pin.RotationDeg))
                        return CommandResult.Reject($"Layout pin {pin.SlotId} has rotation {pin.RotationDeg}; it must be 0, 90, 180 or 270.");
                    if (!double.IsFinite(pin.CentreX) || !double.IsFinite(pin.CentreY) || pin.ZM is double z && !double.IsFinite(z))
                        return CommandResult.Reject($"Layout pin {pin.SlotId} is not at a finite point.");
                    if (!double.IsFinite(pin.TiltDeg) || Math.Abs(pin.TiltDeg) > 45 + 1e-9)
                        return CommandResult.Reject($"Layout pin {pin.SlotId} has tilt {pin.TiltDeg}; it must be within -45 and 45.");
                }
            }

            // Job solar-mounts-layout-1219: side mounts name solar panels of the saved component list.
            if (save.SideMountSlots != null)
            {
                var solarSlots = new HashSet<string>(StringComparer.Ordinal);
                for (int row = 0; row < components.Count; row++)
                    if (Pulsar4X.Ships.ShipDesignLayout.CategoryOf(components[row].design) == Pulsar4X.Ships.Layout.CoreCategory.Solar)
                        for (int n = 0; n < components[row].count; n++)
                            solarSlots.Add(Pulsar4X.Ships.ShipFactory.SlotIdFor(components, row, n));
                foreach (var slotId in save.SideMountSlots)
                {
                    if (slotId == null || !solarSlots.Contains(slotId))
                        return CommandResult.Reject($"Side mount names slot {slotId}, which is not a solar panel of the design.");
                }
            }

            // Job dorsal-ventral-sensors-1219: spine mounts name sensors and scanners of the saved component list that may stand there.
            if (save.SpineMountSlots != null)
            {
                var scanData = Pulsar4X.Ships.ShipDesignLayout.DataFor(factionInfo);
                var scannerSlots = new HashSet<string>(StringComparer.Ordinal);
                for (int row = 0; row < components.Count; row++)
                    for (int n = 0; n < components[row].count; n++)
                    {
                        string id = Pulsar4X.Ships.ShipFactory.SlotIdFor(components, row, n);
                        var input = Pulsar4X.Ships.ShipDesignLayout.SlotInput(id, components[row].design, scanData);
                        if (Pulsar4X.Ships.Layout.LayoutRules.CanMountOnSpine(input) && !Pulsar4X.Ships.Layout.LayoutRules.SpineByDefault(input))
                            scannerSlots.Add(id);
                    }
                var named = new HashSet<string>(StringComparer.Ordinal);
                foreach (var mount in save.SpineMountSlots)
                {
                    if (mount?.SlotId == null || !scannerSlots.Contains(mount.SlotId))
                        return CommandResult.Reject($"Spine mount names slot {mount?.SlotId}, which is not a sensor or scanner of the design that may mount dorsal or ventral.");
                    if (!named.Add(mount.SlotId))
                        return CommandResult.Reject($"Spine mount names slot {mount.SlotId} twice.");
                }
            }

            // The design's own layout rules, checked on top of the style the design will have.
            Pulsar4X.Ships.Layout.LayoutStyle? overrides = null;
            if (save.LayoutOverrides != null)
            {
                overrides = Pulsar4X.Ships.Layout.LayoutStyleRules.FromRules(save.LayoutOverrides, "design", null,
                    Pulsar4X.Ships.Layout.LayoutStyleScope.Design, out var rulesError);
                if (overrides == null)
                    return CommandResult.Reject($"Layout rules: {rulesError}");
                string? styleId = save.LayoutStyleId
                                  ?? (!string.IsNullOrEmpty(save.DesignId) && factionInfo.ShipDesigns.TryGetValue(save.DesignId, out var current)
                                      ? current.LayoutStyleId
                                      : null);
                var problems = Pulsar4X.Ships.ShipDesignLayout.StyleFor(styleId, factionInfo.LayoutStyles, overrides).Problems();
                if (problems.Count > 0)
                    return CommandResult.Reject($"Layout rules: {string.Join(" ", problems)}");
            }

            try
            {
                Pulsar4X.Ships.ShipDesign design;
                // The hull the design will have: null in the command keeps the stored one, an empty one takes it away.
                var hull = save.Hull == null
                    ? !string.IsNullOrEmpty(save.DesignId) && factionInfo.ShipDesigns.TryGetValue(save.DesignId, out var before) ? before.Hull : null
                    : save.Hull.Nodes.Count == 0 ? null : save.Hull;
                if (!string.IsNullOrEmpty(save.DesignId))
                {
                    if (!factionInfo.ShipDesigns.TryGetValue(save.DesignId, out var stored))
                        return CommandResult.Reject($"Ship design {save.DesignId} not found.");

                    // Only a prototype design (never built, DesignVersion 0) is edited in place. A design that has
                    // been built is kept as it is and the edit becomes a new design, which starts at version 0.
                    // An obsolete-only change, or no change, stays in place.
                    if (Pulsar4X.Ships.ShipDesignEdit.SavesAsCopy(stored, save.Name, components,
                            armor, save.ArmorThickness, save.Tanker, save.Station, hull, save.ArmorTopBottom))
                    {
                        string copyName = Pulsar4X.Ships.ShipDesignEdit.CopyName(factionInfo.ShipDesigns.Values, stored, save.Name);
                        design = new Pulsar4X.Ships.ShipDesign(factionInfo, copyName, components, (armor, save.ArmorThickness), armorTopBottom: save.ArmorTopBottom);
                        design.DesignVersion = 0;
                    }
                    else
                    {
                        design = stored;
                        design.Name = save.Name;
                        design.Components = components;
                        design.Armor = (armor, save.ArmorThickness);
                        design.ArmorTopBottom = save.ArmorTopBottom;
                    }
                }
                else
                {
                    design = new Pulsar4X.Ships.ShipDesign(factionInfo, save.Name, components, (armor, save.ArmorThickness), armorTopBottom: save.ArmorTopBottom);
                }

                design.IsObsolete = save.IsObsolete;
                design.Tanker = save.Tanker;
                design.Station = save.Station;
                if (hull != null != (design.Hull != null))
                    design.Layout = null; // a layout read off a hull is no start for a solved one, nor the other way round
                design.Hull = hull;
                if (save.LayoutStyleId != null)
                    design.LayoutStyleId = save.LayoutStyleId;
                if (overrides != null)
                    design.LayoutStyleOverrides = overrides.IsEmpty ? null : overrides;
                if (save.SupportMaterialId != null)
                    design.SupportMaterialId = save.SupportMaterialId;
                if (save.Livery != null)
                    design.Livery = save.Livery.IsEmpty() ? null : save.Livery;
                // Recalculates the derived values and the layout, and (re-)registers the design on the faction.
                design.Initialise(factionInfo);
                // A ship built from hull sections stands as it was put together: no mounts or pins of a worked-out layout.
                if (save.SideMountSlots != null && hull == null)
                {
                    design.SetSideMountSlots(save.SideMountSlots, Pulsar4X.Ships.ShipDesignLayout.DataFor(factionInfo));
                    design.Recalculate(factionInfo);
                }
                if (save.SpineMountSlots != null && hull == null)
                {
                    design.SetSpineMountSlots(save.SpineMountSlots.ToDictionary(m => m.SlotId,
                            m => m.Ventral ? Pulsar4X.Ships.Layout.SpineMount.Ventral : Pulsar4X.Ships.Layout.SpineMount.Dorsal, StringComparer.Ordinal),
                        Pulsar4X.Ships.ShipDesignLayout.DataFor(factionInfo));
                    design.Recalculate(factionInfo);
                }
                if (save.LayoutPins != null && hull == null)
                {
                    design.UnpinAllSlots();
                    foreach (var pin in save.LayoutPins)
                    {
                        if (pin.Held)
                            design.HoldSlot(pin.SlotId, pin.CentreX, pin.CentreY, pin.RotationDeg, pin.TiltDeg, pin.ZM);
                        else
                            design.PinSlot(pin.SlotId, pin.CentreX, pin.CentreY, pin.RotationDeg, pin.TiltDeg, pin.ZM);
                    }
                    var abreast = save.LayoutPins.Where(p => p.SideBySide).Select(p => p.SlotId).ToHashSet(StringComparer.Ordinal);
                    if (design.Layout != null)
                        design.Layout = design.Layout with { Slots = design.Layout.Slots.Select(s => s with { SideBySide = abreast.Contains(s.SlotId) }).ToList() };
                    // Lays it out again round the pins, and the supports (and so the mass) follow the new layout.
                    design.Recalculate(factionInfo);
                }
                // Obsolete is its own flag now (production refuses it); IsValid is the build rule only.
                design.IsValid = IsShipDesignValid(design);
                Pulsar4X.Factions.FactionProfileLibrary.AutoSaveShipDesign(faction, design, save);
            }
            catch (Exception e)
            {
                // The damage-profile/armor math runs over moddable data; reject rather than crash.
                return CommandResult.Reject($"Ship design save failed: {e.Message}");
            }

            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // Mirrors the designer UI's validity rule: a producible ship needs mass and energy generation + storage.
        // Engines are not required: a design with none is a satellite or station. A warp drive is not required.
        // A station with industry also needs a bridge and a hold (Stations.Problems).
        private static bool IsShipDesignValid(Pulsar4X.Ships.ShipDesign design)
        {
            bool hasEnergyGen = false, hasEnergyStore = false;
            foreach (var (componentDesign, count) in design.Components)
            {
                if (count <= 0) continue;
                hasEnergyGen |= componentDesign.HasAttribute<Pulsar4X.Energy.EnergyGenerationAtb>();
                hasEnergyStore |= componentDesign.HasAttribute<Pulsar4X.Energy.EnergyStoreAtb>();
            }

            if (design.Station && Pulsar4X.Ships.Stations.Problems(design.Components).Count > 0)
                return false;
            // Every part must be attached to the ship, and what is inside a section fit in it.
            if (design.Hull != null && design.LayoutFaction is { } owner
                && (Pulsar4X.Ships.Hulls.HullAssembly.Of(design, Pulsar4X.Ships.ShipDesignLayout.DataFor(owner)) is not { } assembly || assembly.Problems().Count > 0))
                return false;
            return design.MassPerUnit > 0 && hasEnergyStore
                && (hasEnergyGen || Pulsar4X.Ships.ShipDesign.GetSolarCollectionArea(design.Components) > 0);
        }

        private CommandResult TranslateDeleteShipDesign(Entity faction, Entity commanded, GameCommand command)
        {
            var delete = (DeleteShipDesignCommand)command;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
                || !factionInfo.ShipDesigns.Remove(delete.DesignId, out var deleted))
                return CommandResult.Reject($"Ship design {delete.DesignId} not found.");
            // It stays in IndustryDesigns for hulls and jobs already under way, but no new one is started.
            deleted.IsObsolete = true;

            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSetFactionLivery(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetFactionLiveryCommand)command;
            if (commanded != faction)
                return CommandResult.Reject("A faction's livery can only be set by commanding the faction itself.");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
                return CommandResult.Reject("The faction has no data store.");
            if (set.Livery?.Problems() is { Count: > 0 } problems)
                return CommandResult.Reject($"Livery: {string.Join(" ", problems)}");
            factionInfo.ShipLivery = set.Livery == null || set.Livery.IsEmpty() ? null : set.Livery;
            Pulsar4X.Factions.FactionProfileLibrary.AutoSaveLivery(faction);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSaveLayoutStyle(Entity faction, Entity commanded, GameCommand command)
        {
            var save = (SaveLayoutStyleCommand)command;
            if (commanded != faction)
                return CommandResult.Reject("A layout style can only be saved by commanding the faction itself.");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
                return CommandResult.Reject("The faction has no data store.");
            if (string.IsNullOrWhiteSpace(save.StyleId))
                return CommandResult.Reject("The layout style needs an id.");
            if (string.IsNullOrWhiteSpace(save.Name))
                return CommandResult.Reject("The layout style needs a name.");
            if (save.StyleId == Pulsar4X.Ships.Layout.ResolvedLayoutStyle.Defaults.Id
                || Pulsar4X.Ships.Layout.LayoutStylePresets.All.Any(p => p.Id == save.StyleId))
                return CommandResult.Reject($"Layout style {save.StyleId} is built in and cannot be changed.");
            if (save.Rules == null)
                return CommandResult.Reject("The layout style has no rules.");
            var style = Pulsar4X.Ships.Layout.LayoutStyleRules.FromRules(save.Rules, save.StyleId, save.Name,
                Pulsar4X.Ships.Layout.LayoutStyleScope.Faction, out var error);
            if (style == null)
                return CommandResult.Reject($"Layout rules: {error}");
            var problems = Pulsar4X.Ships.Layout.LayoutStyle.Resolve(style).Problems();
            if (problems.Count > 0)
                return CommandResult.Reject($"Layout rules: {string.Join(" ", problems)}");

            int index = factionInfo.LayoutStyles.FindIndex(s => s.Id == save.StyleId);
            if (index >= 0)
                factionInfo.LayoutStyles[index] = style;
            else
                factionInfo.LayoutStyles.Add(style);
            Pulsar4X.Factions.FactionProfileLibrary.AutoSaveLayoutStyle(faction, style);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateDeleteLayoutStyle(Entity faction, Entity commanded, GameCommand command)
        {
            var delete = (DeleteLayoutStyleCommand)command;
            if (commanded != faction)
                return CommandResult.Reject("A layout style can only be deleted by commanding the faction itself.");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
                || factionInfo.LayoutStyles.RemoveAll(s => s.Id == delete.StyleId) == 0)
                return CommandResult.Reject($"Layout style {delete.StyleId} not found.");
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSaveNamingRule(Entity faction, Entity commanded, GameCommand command)
        {
            var save = (SaveNamingRuleCommand)command;
            if (commanded != faction)
                return CommandResult.Reject("A naming rule can only be saved by commanding the faction itself.");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
                return CommandResult.Reject("The faction has no data store.");
            string? pattern = string.IsNullOrWhiteSpace(save.Pattern) ? null : save.Pattern.Trim();
            if (pattern != null && pattern.Length > 200)
                return CommandResult.Reject("The naming rule is too long (200 characters at most).");

            var rules = factionInfo.NamingRules;
            switch (save.Scope)
            {
                case NamingRuleScope.ComponentDefault:
                    rules.ComponentRule = pattern ?? Pulsar4X.Naming.NamingRules.DefaultComponentRule;
                    break;
                case NamingRuleScope.Ship:
                    rules.ShipRule = pattern ?? Pulsar4X.Naming.NamingRules.DefaultShipRule;
                    break;
                case NamingRuleScope.ComponentTemplate:
                    if (string.IsNullOrWhiteSpace(save.TemplateId))
                        return CommandResult.Reject("A template's naming rule needs the template id.");
                    if (!factionInfo.Data.ComponentTemplates.ContainsKey(save.TemplateId)
                        && !factionInfo.Data.LockedComponentTemplates.ContainsKey(save.TemplateId))
                        return CommandResult.Reject($"Component template {save.TemplateId} not found.");
                    if (pattern == null)
                        rules.TemplateRules.Remove(save.TemplateId);
                    else
                        rules.TemplateRules[save.TemplateId] = pattern;
                    break;
                default:
                    return CommandResult.Reject($"Unknown naming rule scope {save.Scope}.");
            }
            Pulsar4X.Factions.FactionProfileLibrary.AutoSaveNamingRules(faction);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSetFactionProfileLibraryEnabled(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetFactionProfileLibraryEnabledCommand)command;
            if (commanded != faction)
                return CommandResult.Reject("Profile library settings can only be changed on the faction itself.");
            if (!Pulsar4X.Factions.FactionProfileLibrary.SetLibraryEnabled(_game, faction, set.Enabled))
                return CommandResult.Reject("No faction profile is attached to this faction.");
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSetShipDesignObsolete(Entity faction, Entity commanded, GameCommand command)
        {
            var obsolete = (SetShipDesignObsoleteCommand)command;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
                || !factionInfo.ShipDesigns.TryGetValue(obsolete.DesignId, out var design))
                return CommandResult.Reject($"Ship design {obsolete.DesignId} not found.");

            design.IsObsolete = obsolete.Obsolete;
            // A design saved obsolete by an older build had IsValid cleared with it; restore the build rule.
            design.IsValid = IsShipDesignValid(design);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSetComponentDesignObsolete(Entity faction, Entity commanded, GameCommand command)
        {
            var obsolete = (SetComponentDesignObsoleteCommand)command;
            if (commanded != faction)
                return CommandResult.Reject("A component design can only be marked obsolete by commanding the faction itself.");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
                || !factionInfo.ComponentDesigns.TryGetValue(obsolete.DesignId, out var design) || design.IsDeleted)
                return CommandResult.Reject($"Component design {obsolete.DesignId} not found.");

            design.IsObsolete = obsolete.Obsolete;
            if (design.IsObsolete)
                ObsoleteDesigns.DropResearch(_game, faction, design);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateDeleteComponentDesign(Entity faction, Entity commanded, GameCommand command)
        {
            var delete = (DeleteComponentDesignCommand)command;
            if (commanded != faction)
                return CommandResult.Reject("A component design can only be deleted by commanding the faction itself.");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
                || !factionInfo.ComponentDesigns.TryGetValue(delete.DesignId, out var design) || design.IsDeleted)
                return CommandResult.Reject($"Component design {delete.DesignId} not found.");

            // It stays among the designs for what was built of it and what names it; the daily sweep removes it once nothing does.
            design.IsDeleted = true;
            design.IsObsolete = true;
            ObsoleteDesigns.DropResearch(_game, faction, design);
            Pulsar4X.Factions.FactionProfileLibrary.ForgetComponentDesign(faction, design.Name);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // ----- sensors: emission control and pointing (docs/plans/sensor-rework.md, steps 4 and 5) -----

        private CommandResult TranslateSetEmcon(Entity faction, Entity commanded, GameCommand command)
        {
            var emcon = (SetEmconCommand)command;
            if (!commanded.HasDataBlob<Pulsar4X.Fleets.FleetDB>() && !commanded.HasDataBlob<ShipInfoDB>() && !commanded.HasDataBlob<ColonyInfoDB>())
                return CommandResult.Reject("Emission control is set on a ship, a colony or a fleet.");
            int set = Pulsar4X.Sensors.Emcon.Set(commanded, (Pulsar4X.Sensors.EmconLevel)emcon.Level);
            if (set == 0)
                return CommandResult.Reject("The fleet has no ships.");
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSetSensorPointing(Entity faction, Entity commanded, GameCommand command)
        {
            var point = (SetSensorPointingCommand)command;
            if (!commanded.TryGetDataBlob<Pulsar4X.Sensors.SensorAbilityDB>(out var ability))
                return CommandResult.Reject("No sensors.");
            if (point.Pointing == SensorPointingSetting.Lock
                && (commanded.Manager == null || !commanded.Manager.GetSensorContacts(faction.Id).SensorContactExists(point.LockTargetId)))
                return CommandResult.Reject("A sensor can only be locked on a contact your faction holds.");
            var axis = new Pulsar4X.Orbital.Vector3(point.AxisX, point.AxisY, point.AxisZ);
            if (point.Pointing == SensorPointingSetting.Sector && axis.Length() <= 0)
                return CommandResult.Reject("A sector needs a direction.");
            int changed = 0;
            for (int i = 0; i < ability.InstanceStates.Count && i < ability.InstanceAtributes.Count; i++)
            {
                var state = ability.InstanceStates[i];
                if (!ability.InstanceAtributes[i].IsActive)
                    continue;
                if (point.ComponentInstanceId.Length > 0 && state.ComponentInstance.UniqueID != point.ComponentInstanceId)
                    continue;
                state.Pointing = (Pulsar4X.Sensors.SensorPointing)point.Pointing;
                state.LockTargetId = point.Pointing == SensorPointingSetting.Lock ? point.LockTargetId : -1;
                if (point.Pointing == SensorPointingSetting.Sector)
                {
                    state.SectorAxis = axis;
                    state.SectorHalfAngle_rad = Math.Clamp(point.HalfAngleDeg, 0.01, 179) * Math.PI / 180;
                }
                changed++;
            }
            if (changed == 0)
                return CommandResult.Reject("No active sensor to point.");
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        // ----- installations/components (commanded entity: the colony or ship holding them) -----

        private CommandResult TranslateSetFluidTankGood(Entity faction, Entity commanded, GameCommand command)
        {
            var set = (SetFluidTankGoodCommand)command;
            var refusal = Pulsar4X.Storage.FluidTanks.SetReservation(commanded, set.InstanceId, set.GoodId);
            return refusal == null ? CommandResult.Ok(Guid.NewGuid().ToString("N")) : CommandResult.Reject(refusal);
        }

        private CommandResult TranslateUninstallComponent(Entity faction, Entity commanded, GameCommand command)
        {
            var uninstall = (UninstallComponentCommand)command;
            if (!commanded.TryGetDataBlob<ComponentInstancesDB>(out var instancesDB)
                || !instancesDB.ComponentsByDesign.TryGetValue(uninstall.DesignId, out var instances)
                || instances.Count == 0)
                return CommandResult.Reject($"No installed component of design {uninstall.DesignId}.");

            var instance = instances[0];
            if (!commanded.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var storage)
                || !storage.TypeStores.ContainsKey(instance.CargoTypeID))
                return CommandResult.Reject("The entity has no cargo storage that can hold the component.");

            if (!_game.OrderHandler.HandleOrder(UninstallComponentInstanceOrder.Create(commanded, instance)))
                return CommandResult.Reject("Command rejected by engine validation.");

            return Dispatch(AddComponentToStorageOrder.Create(commanded, instance));
        }

        private CommandResult TranslateInstallComponent(Entity faction, Entity commanded, GameCommand command)
        {
            var install = (InstallComponentCommand)command;
            bool colony = commanded.HasDataBlob<ColonyInfoDB>();
            // With no colony named, a station mounts it on itself.
            bool onStation = install.ColonyId == null && Stations.IsStation(commanded);
            if (!commanded.TryGetDataBlob<LocalConstructionDB>(out var construction) || construction.PointsPerDay <= 0)
                return CommandResult.Reject(colony
                    ? "This colony has no installation points."
                    : "This ship has no installation points.");

            if (!TryFindCargoComponent(commanded, install.ComponentId, out var instance))
                return CommandResult.Reject(colony
                    ? "That component is not in the warehouse."
                    : "That component is not in the hold.");

            if (!onStation && !LocalConstructionJob.IsCrate(instance.Design))
                return CommandResult.Reject("That component is not a colony installation crate.");

            if (AlreadyQueued(construction, instance))
                return CommandResult.Reject("That component is already in the construction queue.");

            if (colony || onStation)
            {
                if (GeoSurveyLevels.InstallRefusal(instance.Design, commanded) is { } layerRefusal)
                    return CommandResult.Reject(layerRefusal);
                return Dispatch(AddToConstructionQueueOrder.CreateMount(commanded, instance));
            }

            if (install.ColonyId is not int colonyId)
                return CommandResult.Reject("No colony in transfer range.");
            if (!TryResolveConstructionColony(commanded, colonyId, out var target, out var reason))
                return CommandResult.Reject(reason);
            if (GeoSurveyLevels.InstallRefusal(instance.Design, target) is { } targetRefusal)
                return CommandResult.Reject(targetRefusal);

            return Dispatch(AddToConstructionQueueOrder.CreateMount(commanded, instance, target));
        }

        // ----- industry / local construction (commanded entity: the colony) -----

        // IndustryTools index ProductionLines unguarded and IndustryOrder2 runs synchronously, so a
        // bad/stale line id would throw out of SubmitCommand rather than reject. Validate it here.
        private CommandResult? ValidateIndustryLine(Entity commanded, string productionLineId)
        {
            if (!commanded.TryGetDataBlob<IndustryAbilityDB>(out var industryDB))
                return CommandResult.Reject("The commanded entity has no industry.");
            if (!industryDB.ProductionLines.ContainsKey(productionLineId))
                return CommandResult.Reject($"Production line {productionLineId} not found.");
            return null;
        }

        private CommandResult TranslateQueueIndustryJob(Entity faction, Entity commanded, GameCommand command)
        {
            var queue = (QueueIndustryJobCommand)command;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
                return CommandResult.Reject($"Design {queue.DesignId} not found.");

            // The factory list sends design.UniqueID. A researched component used to be stored
            // under its tech id, so the click resolved nothing and the client dropped the rejection.
            if (!factionInfo.IndustryDesigns.TryGetValue(queue.DesignId, out var design))
            {
                IConstructableDesign? listed = null;
                foreach (var candidate in factionInfo.IndustryDesigns.Values)
                {
                    if (candidate.UniqueID != queue.DesignId)
                        continue;
                    listed = candidate;
                    break;
                }
                if (listed == null)
                    return CommandResult.Reject($"Design {queue.DesignId} not found.");
                ResearchProcessor.RegisterConstructableDesign(factionInfo, listed);
                design = listed;
            }

            if (ObsoleteDesigns.IsObsolete(design))
                return CommandResult.Reject(ObsoleteDesigns.Refusal);

            if (queue.Quantity is < 1 or > ushort.MaxValue)
                return CommandResult.Reject("Quantity must be between 1 and 65535.");

            if (ValidateIndustryLine(commanded, queue.ProductionLineId) is { } lineError)
                return lineError;

            commanded.TryGetDataBlob<IndustryAbilityDB>(out var industry);
            industry.ProductionLines.TryGetValue(queue.ProductionLineId, out var line);

            if (!IndustryTools.LineAccepts(line!, design))
                return CommandResult.Reject(IndustryTools.RejectionReason(line!, design));

            // Farms grow food on their own (ColonyNeeds.FarmDays), which deletes a food job on a farm line the next day.
            if (commanded.HasDataBlob<ColonyInfoDB>()
                && design.UniqueID == ColonyNeeds.Good(commanded, ColonyNeeds.FoodId)
                && line!.IndustryTypeRates.ContainsKey(ColonyNeeds.Agriculture(commanded)))
                return CommandResult.Reject("Farms grow food on their own; no job is needed. The Food stock rule's Make target sets how much they keep in stock.");

            if (design is ShipDesign ship && SurfaceLimits.OverSlip(commanded, line!, ship.MassPerUnit))
                return CommandResult.Reject("That design is over this slip. " + SurfaceLimits.SlipReason(commanded, line!, ship.MassPerUnit));

            var job = new IndustryJob(factionInfo, queue.DesignId);

            // A checked box queues a mount on a colony that has installation points. It does not install now.
            if (queue.AutoInstall
                && design is Pulsar4X.Components.ComponentDesign componentDesign
                && componentDesign.ComponentMountType.HasFlag(DataStructures.ComponentMountType.PlanetInstallation)
                && commanded.TryGetDataBlob<LocalConstructionDB>(out var construction)
                && construction.PointsPerDay > 0)
            {
                if (GeoSurveyLevels.InstallRefusal(componentDesign, commanded) is { } installRefusal)
                    return CommandResult.Reject(installRefusal);
                job.InstallOn = commanded;
            }

            job.InitialiseJob((ushort)queue.Quantity, queue.Repeat);
            return Dispatch(IndustryOrder2.CreateNewJobOrder(faction.Id, commanded, queue.ProductionLineId, job));
        }

        private CommandResult TranslateChangeIndustryJobPriority(Entity faction, Entity commanded, GameCommand command)
        {
            var move = (ChangeIndustryJobPriorityCommand)command;
            if (ValidateIndustryLine(commanded, move.ProductionLineId) is { } lineError)
                return lineError;
            return Dispatch(IndustryOrder2.CreateChangePriorityOrder(
                faction.Id, commanded, move.ProductionLineId, move.JobId, (short)move.Delta));
        }

        private CommandResult TranslateEditIndustryJob(Entity faction, Entity commanded, GameCommand command)
        {
            var edit = (EditIndustryJobCommand)command;
            if (edit.Quantity is < 1 or > ushort.MaxValue)
                return CommandResult.Reject("Quantity must be between 1 and 65535.");
            if (ValidateIndustryLine(commanded, edit.ProductionLineId) is { } lineError)
                return lineError;
            if (!commanded.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            var job = industryAbilityDB.ProductionLines[edit.ProductionLineId].Jobs
                .Find(j => j.JobID == edit.JobId);
            if (job == null)
                return CommandResult.Reject($"Job {edit.JobId} not found.");
            if (job.Refit != null)
                return CommandResult.Reject("A refit job cannot be edited.");
            if (job.Recycle != null)
                return CommandResult.Reject("A recycle job cannot be edited.");
            return Dispatch(IndustryOrder2.CreateEditJobOrder(
                faction.Id, commanded, edit.ProductionLineId, edit.JobId, (ushort)edit.Quantity, edit.Repeat, false));
        }

        private CommandResult TranslateCancelIndustryJob(Entity faction, Entity commanded, GameCommand command)
        {
            var cancel = (CancelIndustryJobCommand)command;
            if (ValidateIndustryLine(commanded, cancel.ProductionLineId) is { } lineError)
                return lineError;
            return Dispatch(IndustryOrder2.CreateCancelJobOrder(
                faction.Id, commanded, cancel.ProductionLineId, cancel.JobId));
        }

        private CommandResult TranslateQueueShipRefit(Entity faction, Entity commanded, GameCommand command)
        {
            var refit = (QueueShipRefitCommand)command;
            if (!TryResolveShip(commanded, refit.ShipEntityId, out var ship))
                return CommandResult.Reject(ShipRefitJob.OutOfRange);

            var remove = new List<ComponentInstance>();
            foreach (var componentId in refit.RemoveInstanceIds ?? Array.Empty<int>())
            {
                if (!TryFindMounted(ship, componentId, out var instance))
                    return CommandResult.Reject(ShipRefitJob.NotOnShip);
                remove.Add(instance);
            }

            var mount = new List<ComponentInstance>();
            foreach (var componentId in refit.MountInstanceIds ?? Array.Empty<int>())
            {
                if (!TryFindCargoComponent(commanded, componentId, out var instance))
                    return CommandResult.Reject(ShipRefitJob.NotInWarehouse);
                mount.Add(instance);
            }

            // Parts not in the warehouse yet: the job waits for each ("Waiting for <part>") and then runs.
            var wanted = new List<ComponentDesign>();
            foreach (var designId in refit.MountDesignIds ?? Array.Empty<string>())
            {
                if (!faction.TryGetDataBlob<FactionInfoDB>(out var partInfo)
                    || !partInfo.ComponentDesigns.TryGetValue(designId, out var partDesign))
                    return CommandResult.Reject(ShipRefitJob.UnknownPart);
                wanted.Add(partDesign);
            }

            var reason = ShipRefitJob.Rejection(commanded, refit.ProductionLineId, ship, remove, mount, wanted);
            if (reason != null)
                return CommandResult.Reject(reason);
            string? targetDesignId = string.IsNullOrEmpty(refit.TargetDesignId) ? null : refit.TargetDesignId;
            Pulsar4X.Ships.ShipDesign? targetDesign = null;
            if (targetDesignId != null
                && (!faction.TryGetDataBlob<FactionInfoDB>(out var info)
                    || !info.ShipDesigns.TryGetValue(targetDesignId, out targetDesign)))
                return CommandResult.Reject(ShipRefitJob.UnknownDesign);
            // A new refit toward an obsolete design is new work on it; refits already queued keep running.
            if (targetDesign != null && targetDesign.IsObsolete)
                return CommandResult.Reject(ObsoleteDesigns.Refusal);
            return Dispatch(QueueShipRefitOrder.Create(
                commanded, refit.ProductionLineId, ship, remove, mount, targetDesignId, wanted));
        }

        private CommandResult TranslateRecycleShip(Entity faction, Entity commanded, GameCommand command)
        {
            var recycle = (RecycleShipCommand)command;
            if (!TryResolveShip(commanded, recycle.ShipEntityId, out var ship))
                return CommandResult.Reject(Recycling.OutOfRange);
            string? lineId = string.IsNullOrEmpty(recycle.ProductionLineId) ? Recycling.ShipyardLine(commanded) : recycle.ProductionLineId;
            if (lineId == null)
                return CommandResult.Reject(Recycling.NoShipyard);
            if (Recycling.ShipRejection(commanded, lineId, ship) is { } reason)
                return CommandResult.Reject(reason);
            return Dispatch(Pulsar4X.Industry.Orders.RecycleOrder.CreateShip(commanded, lineId, ship));
        }

        private CommandResult TranslateRecycleComponent(Entity faction, Entity commanded, GameCommand command)
        {
            var recycle = (RecycleComponentCommand)command;
            var design = Recycling.ComponentDesignOf(commanded, recycle.DesignId ?? "");
            if (design == null)
                return CommandResult.Reject(Recycling.UnknownDesign);
            string? lineId = string.IsNullOrEmpty(recycle.ProductionLineId) ? Recycling.LineFor(commanded, design) : recycle.ProductionLineId;
            if (lineId == null)
                return CommandResult.Reject(Recycling.NotThisLine);
            if (Recycling.ComponentRejection(commanded, lineId, design.UniqueID, recycle.Quantity) is { } reason)
                return CommandResult.Reject(reason);
            return Dispatch(Pulsar4X.Industry.Orders.RecycleOrder.CreateComponent(commanded, lineId, design.UniqueID, (ushort)recycle.Quantity));
        }

        static bool TryResolveShip(Entity yard, int shipId, out Entity ship)
        {
            if (yard.Manager != null && yard.Manager.TryGetEntityById(shipId, out ship!))
                return true;
            ship = null!;
            return false;
        }

        static bool TryFindMounted(Entity ship, int componentId, out ComponentInstance instance)
        {
            instance = null!;
            if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var components))
                return false;
            foreach (var part in components.AllComponents.Values)
            {
                if (part.ID != componentId)
                    continue;
                instance = part;
                return true;
            }
            return false;
        }

        private CommandResult TranslateAddToConstructionQueue(Entity faction, Entity commanded, GameCommand command)
        {
            var add = (AddToConstructionQueueCommand)command;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
                || !factionInfo.ComponentDesigns.TryGetValue(add.DesignId, out var design))
                return CommandResult.Reject($"Design {add.DesignId} not found.");

            bool colony = commanded.HasDataBlob<ColonyInfoDB>();
            // With no colony named, a station builds onto itself.
            bool onStation = add.ColonyId == null && Stations.IsStation(commanded);
            if (!commanded.TryGetDataBlob<LocalConstructionDB>(out var construction) || construction.PointsPerDay <= 0)
                return CommandResult.Reject(colony
                    ? "This colony has no installation points."
                    : "This ship has no installation points.");

            if (add.ComponentId is int componentId)
            {
                if (!TryFindCargoComponent(commanded, componentId, out var instance))
                    return CommandResult.Reject(colony
                        ? "That component is not in the warehouse."
                        : "That component is not in the hold.");
                if (instance.Design.UniqueID != design.UniqueID)
                    return CommandResult.Reject("That crate is a different design.");
                if (!onStation && !LocalConstructionJob.IsCrate(instance.Design))
                    return CommandResult.Reject("That component is not a colony installation crate.");
                if (AlreadyQueued(construction, instance))
                    return CommandResult.Reject("That component is already in the construction queue.");

                if (colony || onStation)
                {
                    if (GeoSurveyLevels.InstallRefusal(instance.Design, commanded) is { } mountLayerRefusal)
                        return CommandResult.Reject(mountLayerRefusal);
                    return Dispatch(AddToConstructionQueueOrder.CreateMount(commanded, instance));
                }
                if (add.ColonyId is not int mountColonyId)
                    return CommandResult.Reject("No colony in transfer range.");
                if (!TryResolveConstructionColony(commanded, mountColonyId, out var mountTarget, out var mountReason))
                    return CommandResult.Reject(mountReason);
                if (GeoSurveyLevels.InstallRefusal(instance.Design, mountTarget) is { } mountTargetRefusal)
                    return CommandResult.Reject(mountTargetRefusal);
                return Dispatch(AddToConstructionQueueOrder.CreateMount(commanded, instance, mountTarget));
            }

            if (colony && LocalConstructionJob.IsCrate(design))
                return InstallCrateOf(faction, factionInfo, commanded, design);

            if (!onStation && !LocalConstructionJob.IsSiteOnly(design))
                return CommandResult.Reject(colony
                    ? "That design is carried as cargo and cannot be installed on a colony."
                    : "That design is carried as cargo. Queue a crate from the hold.");

            // Assembling a site-only design from resources is new production; mounting a crate above is not.
            if (design.IsObsolete)
                return CommandResult.Reject(ObsoleteDesigns.Refusal);
            if (LocalConstructionJob.ResearchRefusal(factionInfo, design) is { } unresearched)
                return CommandResult.Reject(unresearched);

            if (colony || onStation)
            {
                if (GeoSurveyLevels.InstallRefusal(design, commanded) is { } assembleLayerRefusal)
                    return CommandResult.Reject(assembleLayerRefusal);
                return Dispatch(AddToConstructionQueueOrder.CreateAssemble(commanded, design));
            }
            if (add.ColonyId is not int assembleColonyId)
                return CommandResult.Reject("No colony in transfer range.");
            if (!TryResolveConstructionColony(commanded, assembleColonyId, out var assembleTarget, out var assembleReason))
                return CommandResult.Reject(assembleReason);
            if (GeoSurveyLevels.InstallRefusal(design, assembleTarget) is { } assembleTargetRefusal)
                return CommandResult.Reject(assembleTargetRefusal);
            return Dispatch(AddToConstructionQueueOrder.CreateAssemble(commanded, design, assembleTarget));
        }

        /// <summary>
        /// Installs one <paramref name="design"/> on the colony: a crate from the warehouse no queued job has claimed, else the
        /// industry head has one built on the line that suits it best (<see cref="ColonyAutomation.LineFor"/>), its inputs too,
        /// and it goes on the installation queue when it is done.
        /// </summary>
        private CommandResult InstallCrateOf(Entity faction, FactionInfoDB factionInfo, Entity colony, Pulsar4X.Components.ComponentDesign design)
        {
            if (GeoSurveyLevels.InstallRefusal(design, colony) is { } refusal)
                return CommandResult.Reject(refusal);
            if (FacilityUpgrade.FreeCrate(colony, design) is { } crate)
                return Dispatch(AddToConstructionQueueOrder.CreateMount(colony, crate));
            if (!ColonyAutomation.RunsIndustry(colony))
                return CommandResult.Reject($"No crate of {design.Name} in the warehouse (it is carried as cargo), and no industry head to have one made.");
            if (design.IsObsolete)
                return CommandResult.Reject(ObsoleteDesigns.Refusal);
            if (LocalConstructionJob.ResearchRefusal(factionInfo, design) is { } unresearched)
                return CommandResult.Reject(unresearched);

            var job = new IndustryJob(factionInfo, design.UniqueID) { InstallOn = colony };
            job.InitialiseJob(1, false);
            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry) || ColonyAutomation.LineFor(industry, job) is not { } lineId)
                return CommandResult.Reject($"No production line here makes {design.Name}.");
            return Dispatch(IndustryOrder2.CreateNewJobOrder(faction.Id, colony, lineId, job));
        }

        private CommandResult TranslateUpgradeFacility(Entity faction, Entity commanded, GameCommand command)
        {
            var upgrade = (UpgradeFacilityCommand)command;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
                || !factionInfo.ComponentDesigns.TryGetValue(upgrade.DesignId, out var design))
                return CommandResult.Reject($"Design {upgrade.DesignId} not found.");

            ComponentInstance? crate = null;
            if (upgrade.ComponentId is int componentId)
            {
                if (!TryFindCargoComponent(commanded, componentId, out var found))
                    return CommandResult.Reject(FacilityUpgrade.NoCrate);
                crate = found;
            }
            else if (LocalConstructionJob.IsCrate(design))
                crate = FacilityUpgrade.FreeCrate(commanded, design);

            var reason = FacilityUpgrade.Rejection(commanded, upgrade.ProductionLineId, design, crate);
            if (reason != null)
                return CommandResult.Reject(reason);
            return Dispatch(AddToConstructionQueueOrder.CreateUpgrade(commanded, upgrade.ProductionLineId, design, crate));
        }

        static bool TryResolveConstructionColony(Entity ship, int colonyId, out Entity colony, out string reason)
        {
            colony = null!;
            if (ship.Manager == null || !ship.Manager.TryGetEntityById(colonyId, out colony!))
            {
                reason = "That colony was not found.";
                return false;
            }
            if (!colony.HasDataBlob<ColonyInfoDB>() || colony.FactionOwnerID != ship.FactionOwnerID)
            {
                reason = "That colony is out of transfer range.";
                return false;
            }
            // Construction bay seeding 1219: the bay's team shuttles down and back up (cargo-transfer rules both ways).
            if (LocalConstructionProcessor.MountBlockedReason(ship, colony, ship.FactionOwnerID) is { } blocked)
            {
                reason = blocked;
                return false;
            }
            reason = "";
            return true;
        }

        static bool AlreadyQueued(LocalConstructionDB construction, ComponentInstance instance)
        {
            foreach (var job in construction.BuildQueue)
            {
                if (job.Instance != null && job.Instance.ID == instance.ID)
                    return true;
            }
            return false;
        }

        static bool TryFindCargoComponent(Entity entity, int componentId, out ComponentInstance instance)
        {
            instance = null!;
            if (!entity.TryGetDataBlob<CargoStorageDB>(out var storage))
                return false;

            foreach (var pair in storage.TypeStores)
            {
                if (pair.Value.GetCargoables().TryGetValue(componentId, out var cargoable)
                    && cargoable is ComponentInstance found)
                {
                    instance = found;
                    return true;
                }
            }
            return false;
        }

        private CommandResult TranslateMoveConstructionJob(Entity faction, Entity commanded, GameCommand command)
        {
            var move = (MoveConstructionJobCommand)command;
            if (!TryGetConstructionJob(commanded, move.QueueIndex, out var job))
                return CommandResult.Reject($"No construction job at queue position {move.QueueIndex}.");
            if (!IsSameJob(job, move.DesignId, move.ComponentId))
                return CommandResult.Reject(QueueChanged);

            return move.MoveUp
                ? Dispatch(MoveUpInConstructionQueueOrder.Create(commanded, job))
                : Dispatch(MoveDownInConstructionQueueOrder.Create(commanded, job));
        }

        private CommandResult TranslateMoveConstructionJobToIndex(Entity faction, Entity commanded, GameCommand command)
        {
            var move = (MoveConstructionJobToIndexCommand)command;
            if (!TryGetConstructionJob(commanded, move.QueueIndex, out var job))
                return CommandResult.Reject($"No construction job at queue position {move.QueueIndex}.");
            if (!IsSameJob(job, move.DesignId, move.ComponentId))
                return CommandResult.Reject(QueueChanged);

            return Dispatch(MoveInConstructionQueueToIndexOrder.Create(commanded, job, move.TargetIndex));
        }

        private CommandResult TranslateRemoveConstructionJob(Entity faction, Entity commanded, GameCommand command)
        {
            var remove = (RemoveConstructionJobCommand)command;
            if (!TryGetConstructionJob(commanded, remove.QueueIndex, out var job))
                return CommandResult.Reject($"No construction job at queue position {remove.QueueIndex}.");
            if (!IsSameJob(job, remove.DesignId, remove.ComponentId))
                return CommandResult.Reject(QueueChanged);

            return Dispatch(RemoveFromConstructionQueueOrder.Create(commanded, job));
        }

        // ----- ground combat -----

        private CommandResult TranslateRaiseArmy(Entity faction, Entity commanded, GameCommand command)
        {
            var raise = (RaiseArmyCommand)command;
            var rules = _game.GroundCombat.Rules;
            if (rules.Battle == null)
                return CommandResult.Reject("The game data have no rules for ground battles.");
            if (!commanded.TryGetDataBlob<ColonyInfoDB>(out var colony) || colony.SiteLatitudeDeg == null || colony.SiteLongitudeDeg == null)
                return CommandResult.Reject("An army is raised at a colony that has a place on its body.");
            if (raise.ForArmyId < 0 && string.IsNullOrWhiteSpace(raise.Name))
                return CommandResult.Reject("The army needs a name.");
            var data = _game.StartingGameData;
            if (raise.Groups.Values.Concat(raise.Formations.Values).Any(count => count < 0)
                || raise.Formations.Keys.Any(id => !data.GroundFormations.TryGetValue(id, out var formation) || (formation.OwnerFactionId ?? faction.Id) != faction.Id))
                return CommandResult.Reject("The army has a group or formation that is not in the game data.");
            // A formation that has a deleted group still has it; no more of that group are raised on their own.
            if (raise.Groups.Where(g => g.Value > 0).Select(g => data.GroundGroups.GetValueOrDefault(g.Key)).FirstOrDefault(g => g is { Deleted: true }) is { } deleted)
                return CommandResult.Reject($"{deleted.Name} was deleted, so no more of it can be raised.");
            if (raise.Groups.Where(g => g.Value > 0 && data.GroundGroups.ContainsKey(g.Key)).Select(g => GroundFormations.WhyObsolete(data.GroundGroups[g.Key])).FirstOrDefault(r => r != null) is { } obsolete)
                return CommandResult.Reject(obsolete);
            if (GroundFormations.Expand(raise.Formations, data, out string problem) is not { } all)
                return CommandResult.Reject(problem);
            foreach (var (group, count) in raise.Groups)
                all[group] = all.GetValueOrDefault(group) + count;
            var groups = all.Where(g => g.Value != 0).ToDictionary(g => g.Key, g => (int)Math.Min(1_000_000, g.Value));
            if (groups.Keys.Any(id => !data.GroundGroups.TryGetValue(id, out var group) || (group.OwnerFactionId ?? faction.Id) != faction.Id))
                return CommandResult.Reject("The army has a group that is not in the game data.");
            if (groups.Keys.Select(id => data.GroundGroups[id]).FirstOrDefault(g => GroundFlight.IsAirGroup(g, data)) is { } flies)
                return CommandResult.Reject($"{flies.Name} has aircraft: it is raised at an airfield, not with an army.");
            if (groups.Keys.Select(id => GroundDesigner.WhyNotRaise(data.GroundGroups[id], data)).FirstOrDefault(p => p != null) is { } unfit)
                return CommandResult.Reject(unfit);
            if (groups.Keys.Select(id => GroundDesigner.NotResearched(data.GroundGroups[id], _game, faction.Id)).FirstOrDefault(r => r != null) is { } locked)
                return CommandResult.Reject(locked);
            if (groups.Count == 0)
                return CommandResult.Reject("The army needs at least one group.");
            int most = rules.Clash!.MostGroupsPerSide;
            if (groups.Values.Any(count => count > most) || groups.Values.Sum() > most)
                return CommandResult.Reject($"An army has at most {most} groups, and this one would have {groups.Values.Sum(count => (long)count):N0}.");
            Entity? reinforced = null;
            if (raise.ForArmyId >= 0)
            {
                if (!TryResolve(raise.ForArmyId, out reinforced) || !reinforced.IsValid)
                    return CommandResult.Reject("There is no such army of yours.");
                if (Reinforcements.Refusal(commanded, reinforced, groups) is { } whyNot)
                    return CommandResult.Reject(whyNot);
            }
            TimeSpan muster = default;
            if (rules.Raising is { } raising && !_game.Settings.FreeArmies && faction != _game.GameMasterFaction)
            {
                var cost = ArmyRaising.CostOf(groups, data);
                if (ArmyRaising.Refusal(commanded, cost, raising) is { } refusal)
                    return CommandResult.Reject(refusal);
                ArmyRaising.Pay(commanded, cost);
                muster = cost.MusterTime(raising);
            }
            var army = reinforced != null ? Reinforcements.Raise(commanded, reinforced, groups, muster, raise.Formations)
                : GroundArmies.Raise(commanded, raise.Name.Trim(), groups, (ArmyPosture)raise.Posture, muster, raise.Formations);
            return CommandResult.Ok(army.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>Air groups: raising one, sending it to another base, and whether it flies when there is a battle in its reach.</summary>
        private CommandResult TranslateAirGroup(Entity faction, Entity commanded, GameCommand command)
        {
            var data = _game.StartingGameData;
            if (command is RaiseAirGroupCommand raise)
            {
                if (string.IsNullOrWhiteSpace(raise.Name))
                    return CommandResult.Reject("The air group needs a name.");
                if (!data.GroundGroups.TryGetValue(raise.GroupDesignId, out var design) || design.Deleted || (design.OwnerFactionId ?? faction.Id) != faction.Id)
                    return CommandResult.Reject("There is no such group in the game data.");
                if (GroundFormations.WhyObsolete(design) is { } obsolete)
                    return CommandResult.Reject(obsolete);
                if (GroundDesigner.WhyNotRaise(design, data) is { } unfit)
                    return CommandResult.Reject(unfit);
                if (!commanded.HasDataBlob<ColonyInfoDB>() || Airfields.WhyNotRaise(commanded, design) is not { } whyNot)
                    return commanded.HasDataBlob<ColonyInfoDB>() ? Done(Airfields.Raise(commanded, raise.Name.Trim(), design))
                        : CommandResult.Reject("Aircraft are raised at a colony that has an airfield.");
                return CommandResult.Reject(whyNot);
            }
            int number = command is MoveAirGroupCommand move ? move.Number : ((SetAirGroupStandbyCommand)command).Number;
            if (Airfields.GroupsAt(commanded).FirstOrDefault(g => g.Number == number) is not { } group)
                return CommandResult.Reject("There is no such air group at that airfield.");
            if (command is SetAirGroupStandbyCommand standby)
            {
                group.StandsBy = standby.StandsBy;
                return Done(group);
            }
            if (!TryResolve(((MoveAirGroupCommand)command).ToColonyId, out var to))
                return CommandResult.Reject("There is no such colony.");
            return Airfields.WhyNotMove(commanded, group, to) is { } refusal ? CommandResult.Reject(refusal) : Done(Airfields.Move(commanded, group, to));

            static CommandResult Done(AirGroup of) => CommandResult.Ok(of.Number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>Unit designs, the weapons for them, and the groups and formations made of them.</summary>
        private CommandResult TranslateSaveGroundDesign(Entity faction, Entity commanded, GameCommand command)
        {
            if (commanded.Id != faction.Id)
                return CommandResult.Reject("Unit designs, ground kit, groups and formations are one's own faction's.");
            if (command is DeleteGroundFormationCommand delete)
            {
                var (goneGroup, goneFormation) = (_game.StartingGameData.GroundGroups.GetValueOrDefault(delete.Id), _game.StartingGameData.GroundFormations.GetValueOrDefault(delete.Id));
                if (GroundFormations.Delete(_game, faction.Id, delete.Id) is { } needed)
                    return CommandResult.Reject(needed);
                if (goneFormation != null)
                    Pulsar4X.Factions.FactionProfileLibrary.ForgetGroundFormation(_game, faction, goneFormation.Name);
                else
                    Pulsar4X.Factions.FactionProfileLibrary.ForgetGroundGroup(_game, faction, goneGroup!.Name);
                return CommandResult.Ok(delete.Id);
            }
            // What the group or formation that is changed was called before.
            string? before = command switch
            {
                SaveGroundGroupCommand save => _game.StartingGameData.GroundGroups.GetValueOrDefault(save.Group.Id)?.Name,
                SaveGroundFormationCommand save => _game.StartingGameData.GroundFormations.GetValueOrDefault(save.Formation.Id)?.Name,
                _ => null,
            };
            // The ammunition of the weapon that is replaced.
            var ammunition = command is SaveGroundKitCommand { Kit: var kit } && GroundKitDesigner.Named(kit.Name, faction.Id, _game.StartingGameData) is { } old
                ? GroundKitDesigner.AmmunitionNames(old.UniqueID, _game.StartingGameData) : new();
            string problem;
            string? id = command switch
            {
                SaveGroundKitCommand save => GroundKitDesigner.Save(_game, faction.Id, save.Kit, out problem),
                SaveGroundGroupCommand save => GroundFormations.Save(_game, faction.Id, save.Group, out problem),
                SaveGroundFormationCommand save => GroundFormations.Save(_game, faction.Id, save.Formation, out problem),
                _ => GroundDesigner.Save(_game, faction.Id, ((SaveGroundDesignCommand)command).Design, out problem),
            };
            if (id != null)
            {
                switch (command)
                {
                    case SaveGroundKitCommand saveKit:
                        Pulsar4X.Factions.FactionProfileLibrary.AutoSaveGroundKit(_game, faction, saveKit.Kit, id, ammunition);
                        break;
                    case SaveGroundGroupCommand saveGroup:
                        Pulsar4X.Factions.FactionProfileLibrary.AutoSaveGroundGroup(_game, faction, saveGroup.Group, before);
                        break;
                    case SaveGroundFormationCommand saveForm:
                        Pulsar4X.Factions.FactionProfileLibrary.AutoSaveGroundFormation(_game, faction, saveForm.Formation, before);
                        break;
                    case SaveGroundDesignCommand saveDesign:
                        Pulsar4X.Factions.FactionProfileLibrary.AutoSaveGroundDesign(_game, faction, saveDesign.Design, id);
                        break;
                }
                return CommandResult.Ok(id);
            }
            return CommandResult.Reject(problem);
        }

        private CommandResult TranslateDeleteGroundDesign(Entity faction, Entity commanded, GameCommand command)
        {
            string id = ((DeleteGroundDesignCommand)command).DesignId;
            if (commanded.Id != faction.Id)
                return CommandResult.Reject("Unit designs are one's own faction's.");
            if (GroundDesigner.Delete(_game, faction.Id, id) is { } refusal)
                return CommandResult.Reject(refusal);
            Pulsar4X.Factions.FactionProfileLibrary.ForgetGroundDesign(_game, faction, _game.StartingGameData.GroundDesigns[id].Name);
            return CommandResult.Ok(id);
        }

        private CommandResult TranslateDeleteGroundKitDesign(Entity faction, Entity commanded, GameCommand command)
        {
            string id = ((DeleteGroundKitDesignCommand)command).KitId;
            if (commanded.Id != faction.Id)
                return CommandResult.Reject("Ground kit is one's own faction's.");
            if (GroundKitDesigner.Delete(_game, faction.Id, id) is { } refusal)
                return CommandResult.Reject(refusal);
            Pulsar4X.Factions.FactionProfileLibrary.ForgetGroundKit(_game, faction, _game.StartingGameData.GroundComponents[id].Name);
            return CommandResult.Ok(id);
        }

        private CommandResult TranslateSetGroundObsolete(Entity faction, Entity commanded, GameCommand command)
        {
            if (commanded.Id != faction.Id)
                return CommandResult.Reject("Unit designs, ground kit and groups are one's own faction's.");
            var (id, refusal) = command switch
            {
                SetGroundKitDesignObsoleteCommand kit => (kit.KitId, GroundKitDesigner.SetObsolete(_game, faction.Id, kit.KitId, kit.Obsolete)),
                SetGroundGroupObsoleteCommand group => (group.GroupId, GroundFormations.SetObsolete(_game, faction.Id, group.GroupId, group.Obsolete)),
                SetGroundDesignObsoleteCommand unit => (unit.DesignId, GroundDesigner.SetObsolete(_game, faction.Id, unit.DesignId, unit.Obsolete)),
                _ => throw new ArgumentException(command.GetType().Name),
            };
            return refusal != null ? CommandResult.Reject(refusal) : CommandResult.Ok(id);
        }

        private CommandResult TranslateMarchArmy(Entity faction, Entity commanded, GameCommand command)
        {
            var march = (MarchArmyCommand)command;
            if (!commanded.HasDataBlob<ArmyDB>())
                return CommandResult.Reject("Only an army marches.");
            if (!TryResolve(march.ColonyId, out var goal) || !goal.TryGetDataBlob<ColonyInfoDB>(out var colony) || colony.SiteLatitudeDeg is not { } latitude
                || colony.SiteLongitudeDeg is not { } longitude || !commanded.TryGetDataBlob<PositionDB>(out var place) || colony.PlanetEntity != place.Parent)
                return CommandResult.Reject("An army marches to a colony on the body it stands on.");
            return GroundArmies.Order(commanded, new RoutePoint(latitude, longitude)) is { } refusal ? CommandResult.Reject(refusal)
                : CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateFlotilla(Entity faction, Entity commanded, GameCommand command)
        {
            string? refusal = command is not BoardFlotillaCommand board ? SeaTransports.Disembark(commanded)
                : TryResolve(board.FlotillaId, out var flotilla) ? SeaTransports.Embark(commanded, flotilla) : "There is no such flotilla.";
            return refusal != null ? CommandResult.Reject(refusal) : CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSetArmyPosture(Entity faction, Entity commanded, GameCommand command)
        {
            if (!commanded.HasDataBlob<ArmyDB>())
                return CommandResult.Reject("Only an army takes this order.");
            GroundArmies.SetPosture(commanded, (ArmyPosture)((SetArmyPostureCommand)command).Posture);
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateReinforceArmy(Entity faction, Entity commanded, GameCommand command)
        {
            string? refusal = TryResolve(((ReinforceArmyCommand)command).ArmyId, out var target) && target.IsValid ? Reinforcements.Order(commanded, target) : "There is no such army of yours.";
            return refusal != null ? CommandResult.Reject(refusal) : CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateDisbandArmy(Entity faction, Entity commanded, GameCommand command)
        {
            if (!commanded.TryGetDataBlob<ArmyDB>(out var army))
                return CommandResult.Reject("Only an army can be disbanded.");
            if (army.BattleId >= 0 || army.AssaultId >= 0)
                return CommandResult.Reject("Cannot disband an army while it is in combat.");
            if (army.Aboard)
                return CommandResult.Reject("The army is aboard a flotilla. It has to go ashore first.");
            if (SeaTransports.CargoOf(commanded) != null)
                return CommandResult.Reject("The flotilla has an army aboard, which has to go ashore first.");
            if (!GroundArmies.Disband(commanded))
                return CommandResult.Reject("Could not disband the army.");
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private CommandResult TranslateSupportGroundBattle(Entity faction, Entity commanded, GameCommand command)
        {
            var (battleId, profile) = (((SupportGroundBattleCommand)command).BattleId, ((SupportGroundBattleCommand)command).Profile);
            if (!commanded.HasDataBlob<FleetDB>() && !commanded.HasDataBlob<ShipInfoDB>())
                return CommandResult.Reject("Only a ship or a fleet supports a ground battle.");
            if (battleId >= 0)
            {
                if (!TryResolve(battleId, out var battle) || !battle.TryGetDataBlob<GroundBattleDB>(out var fought) || GroundArmies.SideOf(_game, fought, faction.Id) == null)
                    return CommandResult.Reject("You have no side in such a battle.");
                if (fought.Battle.Over)
                    return CommandResult.Reject("That battle is over.");
            }
            // What is left to refuse is a fleet without a ship that can.
            return SupportBattleOrder.CreateCommand(_game, faction.Id, commanded.Id, battleId, profile) ? CommandResult.Ok(Guid.NewGuid().ToString("N"))
                : CommandResult.Reject("No ship in this system has both a gun that throws slugs or shells, or a missile that can strike the ground, and a fire control for it.");
        }

        private CommandResult TranslateBoardShip(Entity faction, Entity commanded, GameCommand command)
            => BoardShipOrder.Give(_game, faction.Id, commanded, ((BoardShipCommand)command).ShipId) is { } refusal ? CommandResult.Reject(refusal)
                : CommandResult.Ok(Guid.NewGuid().ToString("N"));

        private CommandResult TranslatePlanetfall(Entity faction, Entity commanded, GameCommand command)
        {
            string? refusal = command switch
            {
                EmbarkArmyCommand embark => EmbarkArmyOrder.Give(_game, faction.Id, commanded, embark.ArmyId),
                LandTroopsCommand land => LandTroopsOrder.Give(_game, faction.Id, commanded, new RoutePoint(land.LatitudeDeg, land.LongitudeDeg)),
                _ => DropPodAssaultOrder.Give(_game, faction.Id, commanded, new RoutePoint(((DropPodAssaultCommand)command).LatitudeDeg, ((DropPodAssaultCommand)command).LongitudeDeg)),
            };
            return refusal != null ? CommandResult.Reject(refusal) : CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private const string QueueChanged = "The build queue changed; nothing was moved or removed. Try again.";

        // The queue may have changed since the client read it: a job whose design or crate differs from what the
        // client named is another job, and the command is refused rather than applied to it.
        private static bool IsSameJob(LocalConstructionJob job, string designId, int? componentId)
        {
            return job.Design.UniqueID == designId && job.Instance?.ID == componentId;
        }

        // Local-construction jobs carry no id, so commands address them by queue position.
        private static bool TryGetConstructionJob(Entity entity, int queueIndex, out LocalConstructionJob job)
        {
            job = null!;
            if (!entity.TryGetDataBlob<LocalConstructionDB>(out var construction)) return false;
            if (queueIndex < 0 || queueIndex >= construction.BuildQueue.Count) return false;

            job = construction.BuildQueue.ElementAt(queueIndex);
            return true;
        }
    }
}
