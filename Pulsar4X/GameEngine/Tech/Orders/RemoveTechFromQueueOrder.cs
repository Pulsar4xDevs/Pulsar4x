using System;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Events;

namespace Pulsar4X.Technology;

public class RemoveTechFromQueueOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

    public override bool IsBlocking => false;

    public override string Name => "Remove Tech From Queue";

    public override string Details => "Instantly removes the given tech from the given labs queue";

    internal override Entity EntityCommanding => _labEntity;
    protected override void BindCommanding(Entity entity) => _labEntity = entity;

    private Entity _labEntity;
    private string _techId;

    private RemoveTechFromQueueOrder(Entity labEntity, string techId)
    {
        _labEntity = labEntity;
        _techId = techId;
    }

    public static RemoveTechFromQueueOrder Create(Entity labEntity, string techId)
    {
        return new RemoveTechFromQueueOrder(labEntity, techId);
    }

    public override EntityAction Clone()
    {
        throw new NotImplementedException();
    }

    internal override void Execute(DateTime atDateTime)
    {
        _isFinished = true;
        if(!_labEntity.TryGetDataBlob<ResearcherDB>(out var researcherDB))
            return;

        if(string.IsNullOrEmpty(_techId))
            return;

        researcherDB.TechQueue.TryRemoveItem(_techId);

        _labEntity.Manager.Game.Events.Publish(
            Event.Create(
                    EventType.TechnologyRemovedFromQueue,
                    atDateTime,
                    "Technology removed from queue",
                    _labEntity.FactionOwnerID,
                    _labEntity.Manager.ManagerID,
                    _labEntity.Id));

        // A lab with or without a project draws differently: refresh its colony's demand now.
        Pulsar4X.Energy.ColonyPowerProcessor.RefreshLab(_labEntity);
    }

    internal override bool IsFinished()
    {
        return _isFinished;
    }

    internal override bool IsValidCommand(Game game)
    {
        return true;
    }
}