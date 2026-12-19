using System;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Events;

namespace Pulsar4X.Technology;

public class MoveDownInQueueOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

    public override bool IsBlocking => false;

    public override string Name => "Move Down In Queue Order";

    public override string Details => "Instantly moves the given tech down in the given labs queue";

    internal override Entity EntityCommanding => _labEntity;
    protected override void BindCommanding(Entity entity) => _labEntity = entity;

    private Entity _labEntity;
    private string _techId;

    private MoveDownInQueueOrder(Entity labEntity, string techId)
    {
        _labEntity = labEntity;
        _techId = techId;
    }

    public static MoveDownInQueueOrder Create(Entity labEntity, string techId)
    {
        return new MoveDownInQueueOrder(labEntity, techId);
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

        researcherDB.TechQueue.TryMoveDown(_techId);

        _labEntity.Manager.Game.Events.Publish(
            Event.Create(
                    EventType.TechnologyMovedInQueue,
                    atDateTime,
                    "Technology moved down in queue",
                    _labEntity.FactionOwnerID,
                    _labEntity.Manager.ManagerID,
                    _labEntity.Id));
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