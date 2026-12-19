using System;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Events;

namespace Pulsar4X.Technology;

public class FundingChangedOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

    public override bool IsBlocking => false;

    public override string Name => "Funding Changed";

    public override string Details => "Instantly changes the funding level of a given lab";

    internal override Entity EntityCommanding => _labEntity;
    protected override void BindCommanding(Entity entity) => _labEntity = entity;

    private Entity _labEntity;
    private byte _fundingLevel;

    private FundingChangedOrder(Entity labEntity, byte fundingLevel)
    {
        _labEntity = labEntity;
        _fundingLevel = fundingLevel;
    }

    public static FundingChangedOrder Create(Entity labEntity, byte fundingLevel)
    {
        return new FundingChangedOrder(labEntity, fundingLevel);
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

        if(_fundingLevel < 0 || _fundingLevel > 5)
            return;

        researcherDB.FundingLevel = _fundingLevel;

        _labEntity.Manager.Game.Events.Publish(
            Event.Create(
                    EventType.TechnologyFundingChanged,
                    atDateTime,
                    "Funding level changed",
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