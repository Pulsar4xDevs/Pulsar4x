using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;

namespace Pulsar4X.Industry.Orders;

/// <summary>Moves one job in the local construction queue to a given position, in one step.
/// The position is clamped to the queue.</summary>
public class MoveInConstructionQueueToIndexOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

    public override bool IsBlocking => false;

    public override string Name => "Move In Construction Queue";

    public override string Details => "Moves an item to a position in the local construction queue";

    internal override Entity EntityCommanding => _colonyEntity;
    protected override void BindCommanding(Entity entity) => _colonyEntity = entity;

    private Entity _colonyEntity;
    private LocalConstructionJob _job;
    private int _targetIndex;

    private MoveInConstructionQueueToIndexOrder(Entity colonyEntity, LocalConstructionJob job, int targetIndex)
    {
        _colonyEntity = colonyEntity;
        _job = job;
        _targetIndex = targetIndex;
        RequestingFactionGuid = colonyEntity.FactionOwnerID;
        EntityCommandingGuid = colonyEntity.Id;
        CreatedDate = colonyEntity.StarSysDateTime;
        // Run at once, like MoveUpInConstructionQueueOrder: IsFinished is always true, so in the action
        // queue the processor would mark it done and never Execute it.
        UseActionLanes = false;
    }

    public static MoveInConstructionQueueToIndexOrder Create(Entity colonyEntity, LocalConstructionJob job, int targetIndex)
    {
        return new MoveInConstructionQueueToIndexOrder(colonyEntity, job, targetIndex);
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

        var queueList = constructionDB.BuildQueue.ToList();

        int index = queueList.IndexOf(_job);
        if (index < 0)
            return;

        int target = Math.Clamp(_targetIndex, 0, queueList.Count - 1);
        if (target == index)
            return;

        queueList.RemoveAt(index);
        queueList.Insert(target, _job);
        constructionDB.BuildQueue = new Queue<LocalConstructionJob>(queueList);
        // Today's points go to the queue head first, so the order sets the scrap draw.
        Pulsar4X.Energy.ColonyPowerProcessor.RefreshDemand(_colonyEntity);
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
