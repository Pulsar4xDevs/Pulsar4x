using System;
using GameEngine.Engine.Orders;
using Pulsar4X.Components;

namespace Pulsar4X.Engine.Orders
{
    public class InstallComponentInstanceOrder : EntityAction
    {
        public override ActionLaneTypes ActionLanes => ActionLaneTypes.InteractWithSelf | ActionLaneTypes.InteractWithExternalEntity | ActionLaneTypes.InstantOrder;

        public override bool IsBlocking => true;

        public override string Name => "Install Component Instance";

        public override string Details => "Add a component to an entity";

        public ComponentInstance ComponentInstance { get; private set; }


        internal InstallComponentInstanceOrder(Entity entity, ComponentInstance componentInstance)
        {
            _entityCommanding = entity;
            ComponentInstance = componentInstance;
        }

        public static InstallComponentInstanceOrder Create(Entity entity, ComponentInstance componentInstance)
        {
            var cmd = new InstallComponentInstanceOrder(entity, componentInstance)
            {
                RequestingFactionGuid = entity.FactionOwnerID,
                EntityCommandingGuid = entity.Id,
                CreatedDate = entity.Manager.ManagerSubpulses.StarSysDateTime,
                UseActionLanes = false
            };

            return cmd;
        }

        public override EntityAction Clone()
        {
            throw new NotImplementedException();
        }

        internal override bool IsFinished()
        {
            return _isFinished;
        }

        internal override void Execute(DateTime atDateTime)
        {
            EntityCommanding.AddComponent(ComponentInstance);
            _isFinished = true;
        }

        internal override bool IsValidCommand(Game game)
        {
            return Pulsar4X.GeoSurveys.GeoSurveyLevels.InstallRefusal(ComponentInstance?.Design, EntityCommanding) == null;
        }
    }
}