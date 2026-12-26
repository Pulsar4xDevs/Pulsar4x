using System;
using System.Collections.Generic;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace GameEngine.Engine.Orders
{

    public class ActionQueueProcessor : IInstanceProcessor, IHotloopProcessor
    {
        public TimeSpan RunFrequency => TimeSpan.FromMinutes(10);

        public TimeSpan FirstRunOffset => TimeSpan.FromMinutes(5);

        public Type GetParameterType => typeof(ActionQueueDB);

        private Game _game;

        public void Init(Game game)
        {
            _game = game;
        }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            DateTime atDateTime = entity.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            ProcessEntity(entity, atDateTime);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            List<Entity> entitysWithCargoTransfers = manager.GetAllEntitiesWithDataBlob<ActionQueueDB>();

            foreach (var entity in entitysWithCargoTransfers)
            {
                ProcessEntity(entity, deltaSeconds);
            }

            return entitysWithCargoTransfers.Count;
        }

        internal override void ProcessEntity(Entity entity, DateTime atDateTime)
        {
            if(entity.TryGetDataBlob<ActionQueueDB>(out var orderableDB))
            {
                // Give back a cargo transfer whose other half is gone (see CargoTransferOrphans).
                Pulsar4X.Storage.CargoTransferOrphans.Sweep(entity, atDateTime);

                int mask = 0;
                // Concurrent transfers 1222: lanes held by a finished goal line (the agent re-plans before anything follows), and the
                // blocking actions met so far that are not finished. A later action on a held lane may still start when every
                // one of those on its lanes lets it run alongside (EntityAction.RunsAlongside), and nothing holds it hard.
                int hardMask = 0;
                var holders = new List<EntityAction>();
                bool wakeAgent = false;
                // The instance-processor copy is a second Activator instance and is
                // never Init'd, so _game is null on WakeActionQueue / HandleOrder.
                // The hotloop copy is Init'd. Always take Game from the entity.
                var game = entity.Manager?.Game ?? _game;
                // PauseTime cancels the running step's CTS. Yield unstarted work in
                // this same pass so a warp drop-in that just paused does not start
                // circularise at this same instant.
                bool pulseStopping = game != null && game.TimePulse.IsStopping;

                foreach(var entityCommand in orderableDB.ActionList)
                {
                    // Ended in an earlier pass. A failure set before this pass frees its lanes; so does
                    // a success this loop has already reported.
                    if(entityCommand.Status == ActionStatus.Failed
                        || (entityCommand.Status == ActionStatus.Succeeded && !entityCommand.SuccessUnreported))
                        continue;

                    // Processor-side truth can lead Status: warp drop-in sets IsAtTarget
                    // before this pass. Goal-less scripts still free the lane so a
                    // hand-queued follow-on can Execute now. Goal-tagged work holds the
                    // lane until the agent drops unstarted follow-ons and Plan()s.
                    if (entityCommand.PollFinished())
                    {
                        // The check may have ended it as Failed (short ΔV, and the like).
                        entityCommand.SuccessUnreported = false;
                        if (!string.IsNullOrEmpty(entityCommand.ParentGoalId))
                        {
                            wakeAgent = true;
                            if (entityCommand.IsBlocking)
                            {
                                mask = mask | ((int)entityCommand.ActionLanes);
                                hardMask = hardMask | ((int)entityCommand.ActionLanes);
                            }
                        }
                        // One-shot at finish (the Pause box), only for this order.
                        // Warp drop-in takes this path; the stopping pulse then
                        // yields the next order in this same pass.
                        if (entityCommand.PauseOnAction)
                        {
                            if (HaltOnOneShot(entityCommand, atDateTime, game))
                                pulseStopping = true;
                        }
                        continue;
                    }

                    int lanes = (int)entityCommand.ActionLanes;
                    bool free = (mask & lanes) == 0; //bitwise and
                    if (!free && (hardMask & lanes) == 0)
                        free = holders.TrueForAll(h => ((int)h.ActionLanes & lanes) == 0 || h.RunsAlongside(entityCommand));
                    if (entityCommand.IsBlocking)
                        holders.Add(entityCommand);
                    if (free)
                    {
                        if (entityCommand.IsBlocking)
                        {
                            mask = mask | lanes; //bitwise or
                        }
                        if (atDateTime >= entityCommand.ActionOnDate)
                        {
                            // Not current-and-starting while the pulse is already
                            // stopping: a follower with a past ActionOnDate must not
                            // halt or Execute during the earlier warp's drop-in pass.
                            if (pulseStopping && entityCommand.Status == ActionStatus.Queued)
                            {
                                // A ship out of its bubble on the way down into the air cannot wait for the
                                // hotloop: look again as soon as the clock runs. (A circularise can be late, it
                                // burns from the drop-in, see CirculariseAction.SampleAt.)
                                if (entityCommand is AerobrakeCampaignAction)
                                    entity.Manager?.ManagerSubpulses.AddEntityInterupt(atDateTime.AddSeconds(1), nameof(ActionQueueProcessor), entity);
                                continue;
                            }

                            entityCommand.Execute(atDateTime);
                        }
                    }
                }
                
                foreach (var action in orderableDB.ActionList)
                {
                    // The Pause box fires when its order ends. An order that finished or failed
                    // inside its own Execute above is only seen here, before it is marked and removed.
                    bool finished = action.PollFinished();
                    if (action.PauseOnAction && finished)
                        HaltOnOneShot(action, atDateTime, game);

                    if (action.Status == ActionStatus.Failed)
                    {
                        // Failed is set by the action itself (inside Execute / CheckProgress).
                        // We only want the transition, so a simple flag on the action
                        // or a previous-status snapshot is ideal; for a first cut you can
                        // accept the occasional extra wake while a Failed is sitting around.
                        if (!string.IsNullOrEmpty(action.ParentGoalId))
                            wakeAgent = true;
                        continue;
                    }

                    if (action.SuccessUnreported)   // transition
                    {
                        action.SuccessUnreported = false;
                        if (!string.IsNullOrEmpty(action.ParentGoalId))
                            wakeAgent = true;
                    }
                }

                orderableDB.ActionList.RemoveAll(e =>
                    e.Status == ActionStatus.Succeeded
                    && string.IsNullOrEmpty(e.ParentGoalId));

                // A finished line of a goal the ship no longer holds (a new order replaced it)
                // has no agent to remove it. Left in place it shows as the ship's order forever.
                if (entity.HasDataBlob<ShipInfoDB>())
                {
                    entity.TryGetDataBlob<GoalsDB>(out var goals);
                    string? active = goals?.ActiveGoal?.Id;
                    string? given = goals?.GivenGoal?.Id;
                    orderableDB.ActionList.RemoveAll(e =>
                        e.Status is ActionStatus.Succeeded or ActionStatus.Failed
                        && !string.IsNullOrEmpty(e.ParentGoalId)
                        && e.ParentGoalId != active
                        && e.ParentGoalId != given);
                }

                if (wakeAgent)//run the agent to check off goal progression.
                    AgentProcessor.RunAgentNow(entity, atDateTime);
            }
        }

        /// <summary>
        /// One-shot PauseOnAction, when its order ends: publish OrdersHalt, pause the pulse ourselves
        /// (OrdersHalt is off by default and is not a standing special case), then
        /// clear the flag so unpause does not re-halt. Does not touch OrdersCompleted.
        /// Returns whether the clock was told to stop (a faction that may not halt it does not).
        /// </summary>
        internal static bool HaltOnOneShot(EntityAction action, DateTime atDateTime, Game? fallback)
        {
            var commanded = action.EntityCommanding;
            string name = commanded != null && commanded.TryGetDataBlob<NameDB>(out var names)
                ? names.GetName(action.RequestingFactionGuid)
                : "";
            string message = string.IsNullOrEmpty(name) ? action.Name : $"{name}: {action.Name}";
            var ev = Event.Create(
                EventType.OrdersHalt,
                atDateTime,
                message,
                action.RequestingFactionGuid,
                commanded?.Manager?.ManagerID,
                action.EntityCommandingGuid);
            var game = action.EntityCommanding?.Manager?.Game ?? fallback;
            game?.Events.Publish(ev);
            var pulse = game?.TimePulse;
            bool stopped = pulse?.PauseTime(action.RequestingFactionGuid, ev, action.Name) ?? false;
            action.PauseOnAction = false;
            return stopped;
        }
    }
}
