using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;

namespace Pulsar4X.Industry.Orders;

public class MoveDownInConstructionQueueOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

    public override bool IsBlocking => false;

    public override string Name => "Move Down In Construction Queue";

    public override string Details => "Moves an item down in the local construction queue";

    internal override Entity EntityCommanding => _colonyEntity;
    protected override void BindCommanding(Entity entity) => _colonyEntity = entity;

    private Entity _colonyEntity;
    private LocalConstructionJob _job;

    private MoveDownInConstructionQueueOrder(Entity colonyEntity, LocalConstructionJob job)
    {
        _colonyEntity = colonyEntity;
        _job = job;
        RequestingFactionGuid = colonyEntity.FactionOwnerID;
        EntityCommandingGuid = colonyEntity.Id;
        CreatedDate = colonyEntity.StarSysDateTime;
        // Run at once, like AddToConstructionQueueOrder: IsFinished is always true, so in the action
        // queue the processor would mark it done and never Execute it.
        UseActionLanes = false;
    }

    public static MoveDownInConstructionQueueOrder Create(Entity colonyEntity, LocalConstructionJob job)
    {
        return new MoveDownInConstructionQueueOrder(colonyEntity, job);
    }

    public override EntityAction Clone()
    {
        throw new NotImplementedException();
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (!_colonyEntity.TryGetDataBlob<LocalConstructionDB>(out var constructionDB))
            return;

        if (_job == null)
            return;

        // Convert queue to list
        var queueList = constructionDB.BuildQueue.ToList();

        // Find the item's index
        int index = queueList.IndexOf(_job);

        // If item is found and not already at the bottom, move it down
        if (index >= 0 && index < queueList.Count - 1)
        {
            queueList.RemoveAt(index);
            queueList.Insert(index + 1, _job);
            constructionDB.BuildQueue = new Queue<LocalConstructionJob>(queueList);
            // Today's points go to the queue head first, so the order sets the scrap draw.
            Pulsar4X.Energy.ColonyPowerProcessor.RefreshDemand(_colonyEntity);
        }
    }

    internal override bool IsFinished()
    {
        return true;
    }

    internal override bool IsValidCommand(Game game)
    {
        return _colonyEntity != null && _job != null;
    }
}
