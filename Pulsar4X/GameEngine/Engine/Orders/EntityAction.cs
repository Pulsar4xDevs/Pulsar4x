using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace GameEngine.Engine.Orders
{
    public enum ActionStatus
    {
        Queued,
        Running,
        Succeeded,
        Failed,
    }

    public abstract class EntityAction
    {
        [Flags]
        public enum ActionLaneTypes
        {
            InstantOrder = 0,
            Movement = 1,
            InteractWithExternalEntity = 2,
            InteractWithEntitySameFleet = 4,
            InteractWithSelf = 8,
        }

        [JsonProperty]
        public string CmdID { get; internal set; } = Guid.NewGuid().ToString();

        /// <summary>
        /// Id of the Goal that spawned this action ("" if issued directly / manually by a player).
        /// Lets the owning agent roll up completion/failure and cancel-propagate.
        /// </summary>
        [JsonProperty]
        public string ParentGoalId { get; set; } = "";

        /// <summary>
        /// Where the action is in its life. The action moves it itself with <see cref="MarkRunning"/>,
        /// <see cref="Succeed"/> and <see cref="Fail"/>; the agent layer and the client read it.
        /// </summary>
        [JsonProperty]
        public ActionStatus Status { get; set; } = ActionStatus.Queued;

        /// <summary>
        /// Set by <see cref="Succeed"/> until the ActionQueueProcessor has seen the success: woken the agent and held
        /// the lanes for that pass. An action may succeed outside the processor (a jump transfer that lands between passes).
        /// </summary>
        [JsonProperty]
        internal bool SuccessUnreported { get; set; }

        /// <summary>Started and not yet ended.</summary>
        public bool IsRunning => Status == ActionStatus.Running;

        /// <summary>Ended, whether it succeeded or failed.</summary>
        public bool IsFinished => Status is ActionStatus.Succeeded or ActionStatus.Failed;

        /// <summary>A save from before <see cref="Status"/> drove the action kept its end in this field.</summary>
        [JsonProperty("_isFinished")]
        private bool LegacyIsFinished { set { if (value) _legacyFinished = true; } }
        private bool _legacyFinished;

        public bool UseActionLanes = true;
        public abstract ActionLaneTypes ActionLanes { get; }
        public abstract bool IsBlocking { get; }

        /// <summary>
        /// Concurrent transfers 1222: true when <paramref name="later"/>, queued behind this blocking action on a lane it holds, may
        /// start while this one is still on (a fuel transfer beside a cargo transfer). Everything else still waits for both.
        /// </summary>
        internal virtual bool RunsAlongside(EntityAction later) => false;

        public abstract string Name { get; }
        public abstract string Details { get; }

        /// <summary>
        /// Shown in place of <see cref="Details"/> after a rehydrate failure.
        /// </summary>
        public string FailureMessage { get; private set; } = "";

        public string DetailText => string.IsNullOrEmpty(FailureMessage) ? Details : FailureMessage;

        /// <summary>
        /// True while the action is holding for an external condition (stock still in production).
        /// The action stays in the queue and is not finished.
        /// </summary>
        public virtual bool IsWaiting => false;

        /// <summary>
        /// Short status for a snapshot row, e.g. "Waiting for stock: Iron in production".
        /// Empty when there is no extra status. Uxie can show this on the order row.
        /// </summary>
        public virtual string StatusText => "";

        public virtual void UpdateDetailString()
        {}
        
        /// <summary>
        /// This is the faction that has requested the command.
        /// </summary>
        /// <value>The requesting faction GUID.</value>
        [JsonProperty]
        internal int RequestingFactionGuid { get; set; }
        
        /// <summary>
        /// The Entity this command is targeted at
        /// </summary>
        /// <value>The entity GUID.</value>
        [JsonProperty]
        internal int EntityCommandingGuid { get; set; }
        
        /// <summary>
        /// Gets or sets the datetime this command was created by the player/client.
        /// </summary>
        /// <value>The created date.</value>
        [JsonProperty]
        public DateTime CreatedDate{ get; set; }

        /// <summary>
        /// This sets the datetime that the order should be actioned on (ie delayed from creation)
        ///
        /// </summary>
        [JsonProperty]
        public DateTime ActionOnDate { get; set; }
        
        /// <summary>
        /// Gets or sets the datetime this command was actioned/processed by the server.
        /// this may be needed by the client to ensure it stays in synch with the server.
        /// </summary>
        /// <value>The actioned on date.</value>
        [JsonProperty]
        public DateTime ActionedOnDate { get; set; }

        protected Entity _entityCommanding;

        internal virtual Entity EntityCommanding
        {
            get => _entityCommanding;
            private set => _entityCommanding = value;
        }

        /// <summary>
        /// Point this order at the entities and datablobs already in the save.
        /// The action processor then keeps calling <see cref="Execute"/>.
        /// </summary>
        public virtual void Rehydrate(Game game)
        {
            if (game.GlobalManager.TryGetGlobalEntityById(EntityCommandingGuid, out var entity))
                BindCommanding(entity);
            else if (Status != ActionStatus.Failed && Status != ActionStatus.Succeeded)
                Fail("The commanding entity is missing.");

            if (_legacyFinished && !IsFinished)
                Succeed();
            _legacyFinished = false;
        }

        protected virtual void BindCommanding(Entity entity)
        {
            _entityCommanding = entity;
        }

        protected void Fail(string message)
        {
            Status = ActionStatus.Failed;
            FailureMessage = message;
            SuccessUnreported = false;
            ShipLogBook.NoteFailed(this);
        }

        /// <summary>Queued → Running. An action that has already ended stays ended.</summary>
        protected void MarkRunning()
        {
            if (Status == ActionStatus.Queued)
                Status = ActionStatus.Running;
        }

        /// <summary>Ends the action as done. A failure is not turned into a success.</summary>
        protected internal void Succeed()
        {
            if (IsFinished)
                return;
            Status = ActionStatus.Succeeded;
            SuccessUnreported = true;
        }

        /// <summary>
        /// Looks at the world and ends the action when it is done (<see cref="Succeed"/>) or cannot be done (<see cref="Fail"/>).
        /// Called through <see cref="PollFinished"/> before and after each <see cref="Execute"/> pass, and by a parent order
        /// that waits on this one. Orders that end inside <see cref="Execute"/> need not override it.
        /// </summary>
        protected virtual void CheckProgress()
        {
        }

        /// <summary>Checks progress if the action has not ended, then says whether it has.</summary>
        internal bool PollFinished()
        {
            if (!IsFinished)
                CheckProgress();
            return IsFinished;
        }

        /// <summary>
        /// checks that the entities exsist and that the entity is owned by the faction.
        /// may eventualy need to return a responce instead of just bool.
        /// </summary>
        internal abstract bool IsValidCommand(Game game);
        /// <summary>
        /// Actions the command.
        /// </summary>
        /// <param name="game">Game.</param>
        internal abstract void Execute(DateTime atDateTime);

        /// <summary>
        /// Stop motion this action already started. The caller removes the line.
        /// The default has no motion of its own.
        /// </summary>
        public virtual void Stop(DateTime at)
        {
        }

        public bool PauseOnAction = false;


        public abstract EntityAction Clone();
    }

    public static class CommandHelpers
    {
        public static bool IsCommandValid(EntityManager globalManager, int factionId, int targetEntityId, out Entity factionEntity, out Entity targetEntity)
        {
            if(globalManager.TryGetGlobalEntityById(targetEntityId, out targetEntity))
            {
                if(globalManager.Game.Factions.ContainsKey(factionId))
                {
                    factionEntity = globalManager.Game.Factions[factionId];
                    if(targetEntity.FactionOwnerID == factionEntity.Id)
                        return true;
                }
            }
            factionEntity = Entity.InvalidEntity;
            return false;
        }
    }

    public class CommandReferences
    {
        internal int FactionId;
        internal int EntityId;
        public IOrderHandler Handler;
        private ManagerSubPulse _subPulse;
        internal DateTime GetSystemDatetime { get { return _subPulse.StarSysDateTime; } }

        internal CommandReferences(int faction, int entity, IOrderHandler handler, ManagerSubPulse subPulse)
        {
            FactionId = faction;
            EntityId = entity;
            Handler = handler;
            _subPulse = subPulse;
        }

        public static CommandReferences CreateForEntity(Game game, Entity entity)
        {
            return new CommandReferences(entity.FactionOwnerID, entity.Id, game.OrderHandler, entity.Manager.ManagerSubpulses);
        }

        public static CommandReferences CreateForEntity(Game game, int entityId)
        {
            Entity entity;
            if (game.GlobalManager.TryGetEntityById(entityId, out entity))
                return new CommandReferences(entity.FactionOwnerID, entityId, game.OrderHandler, entity.Manager.ManagerSubpulses);
            else
                throw new Exception("Entity Not Found");
        }
    }
}
