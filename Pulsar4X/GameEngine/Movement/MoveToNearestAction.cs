using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Orbital;
using Pulsar4X.DataStructures;
using Pulsar4X.Extensions;
using Pulsar4X.Fleets;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Galaxy;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Engine;

namespace Pulsar4X.Movement
{
    public class MoveToNearestAction : EntityAction
    {
        public override string Name => "Move to Nearest";
        public override string Details => "Moves the fleet to the nearest X by filter.";

        public override ActionLaneTypes ActionLanes => ActionLaneTypes.InteractWithSelf | ActionLaneTypes.InteractWithEntitySameFleet | ActionLaneTypes.Movement;

        public override bool IsBlocking => true;

        /// <summary>
        /// Entity commanding is a fleet in this action
        /// </summary>
        internal override Entity EntityCommanding
        {
            get { return _entityCommanding; }
        }

        public EntityManager.FilterEntities Filter { get; protected set; }

        public delegate Entity EntitySelector(Entity entity);
        public EntitySelector? TargetSelector { get; protected set; }
        public EntityFilter EntityFactionFilter { get; protected set; } = EntityFilter.Friendly | EntityFilter.Neutral | EntityFilter.Hostile;

        [JsonProperty]
        private List<EntityAction> _shipCommands = new List<EntityAction>();

        protected override void CheckProgress()
        {
            if (ShipsFinishedWarping())
                Succeed();
        }

        internal override void Execute(DateTime atDateTime)
        {
            if(!IsRunning) FindNearestAndSetupWarpCommands();
        }

        private void FindNearestAndSetupWarpCommands()
        {
            if(!EntityCommanding.TryGetDataBlob<FleetDB>(out var fleetDB)) return;
            if(fleetDB.FlagShipID == -1) return;
            if(!EntityCommanding.Manager.TryGetEntityById(fleetDB.FlagShipID, out var flagship)) return;
            if(!flagship.TryGetDataBlob<PositionDB>(out var flagshipPositionDB)) return;

            // Get all entites based on the filter
            List<Entity> filteredEntities = EntityCommanding.Manager.GetFilteredEntities(
                EntityFactionFilter,
                RequestingFactionGuid,
                Filter);

            Entity? closestValidEntity = null;
            double closestDistance = double.MaxValue;

            // Find the closest colony
            foreach(var entity in filteredEntities)
            {
                if(!entity.TryGetDataBlob<PositionDB>(out var positionDB))
                {
                    continue;
                }

                var distance = positionDB.GetDistanceTo_m(flagshipPositionDB);
                if(distance < closestDistance)
                {
                    closestDistance = distance;
                    closestValidEntity = entity;
                }
            }

            if(closestValidEntity == null) return;

            var targetEntity = TargetSelector == null ? closestValidEntity : TargetSelector(closestValidEntity);

            if(!targetEntity.TryGetDataBlob<PositionDB>(out var targetEntityPositionDB))
            {
                return;
            }

            if(targetEntityPositionDB.Parent == null) return;

            double targetSMA = OrbitMath.LowOrbitRadius(targetEntityPositionDB.Parent);

            // Get all the ships we need to add the movement command to
            var ships = fleetDB.Children.Where(c => c.HasDataBlob<ShipInfoDB>());

            foreach(var ship in ships)
            {
                if(!ship.HasDataBlob<WarpAbilityDB>()) continue;
                if(!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) continue;
                if(shipPositionDB.Parent == targetEntityPositionDB.OwningEntity) continue;

                if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var shipMass = massVolumeDB.MassTotal;

                if (!targetEntity.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
                (Vector3 position, DateTime _) = WarpMath.GetInterceptPosition
                (
                    ship,
                    orbitDB,
                    EntityCommanding.StarSysDateTime
                );

                //var maxRangeRate = CargoTransferProcessor.GetMaxRangeRate(targetEntity, ship);

                // Create the movement order
                var cmd = WarpMoveAction.CreateCommandEZ(
                    ship,
                    targetEntity,
                    EntityCommanding.StarSysDateTime);
                _shipCommands.Add(cmd);
                ship.Manager.Game.OrderHandler.HandleOrder(cmd);
            }

            MarkRunning();
        }

        private bool ShipsFinishedWarping()
        {
            if(!IsRunning) return false;

            foreach(var command in _shipCommands)
            {
                // A ship whose warp failed holds the fleet order, as before.
                if(!command.PollFinished() || command.Status == ActionStatus.Failed)
                    return false;
            }
            return true;
        }

        internal override bool IsValidCommand(Game game)
        {
            return true;
        }

        protected MoveToNearestAction() { }

        protected static T CreateCommand<T>(int factionId, Entity commandingEntity) where T : MoveToNearestAction, new()
        {
            var command = new T()
            {
                _entityCommanding = commandingEntity,
                UseActionLanes = true,
                RequestingFactionGuid = factionId,
                EntityCommandingGuid = commandingEntity.Id,
            };

            return command;
        }

        public override EntityAction Clone()
        {
            var command = new MoveToNearestAction()
            {
                _entityCommanding = this._entityCommanding,
                Filter = this.Filter,
                UseActionLanes = this.UseActionLanes,
                RequestingFactionGuid = this.RequestingFactionGuid,
                EntityCommandingGuid = this.EntityCommandingGuid,
                CreatedDate = this.CreatedDate,
                ActionOnDate = this.ActionOnDate,
                ActionedOnDate = this.ActionedOnDate,
                Status = this.Status,
                TargetSelector = this.TargetSelector
            };

            return command;
        }
    }
}