using System;
using Newtonsoft.Json;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Engine;

namespace Pulsar4X.Ships;

public class LaunchShipAction : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InteractWithSelf;
    public override bool IsBlocking => true;
    public override string Name => "Launch Ship";
    public override string Details => "";

    Entity _factionEntity;
    internal override Entity EntityCommanding => _entityCommanding;

    [JsonProperty]
    private string _padId;

    public static void CreateCommand(int factionId, Entity colonyEntity, string padId)
    {
        var cmd = new LaunchShipAction()
        {
            RequestingFactionGuid = factionId,
            EntityCommandingGuid = colonyEntity.Id,
            CreatedDate = colonyEntity.Manager.ManagerSubpulses.StarSysDateTime,
            _padId = padId
        };

        colonyEntity.Manager.Game.OrderHandler.HandleOrder(cmd);
    }

    internal override void Execute(DateTime atDateTime)
    {
        MarkRunning();

        if (LaunchComplexProcessor.TryLaunchShip(_entityCommanding, _padId))
            Succeed();
    }

    internal override bool IsValidCommand(Game game)
    {
        return CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding);
    }

    public override EntityAction Clone()
    {
        throw new NotImplementedException();
    }
}
