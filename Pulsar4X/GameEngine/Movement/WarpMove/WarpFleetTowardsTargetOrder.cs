using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Fleets;
using Pulsar4X.Ships;

namespace Pulsar4X.Movement;

public class WarpFleetTowardsTargetOrder : EntityAction
{
    public override EntityAction.ActionLaneTypes ActionLanes => EntityAction.ActionLaneTypes.Movement;

    public override bool IsBlocking => true;

    public override string Name => "Move Fleet Towards Target";

    public override string Details => "";


    internal override Entity EntityCommanding => _entityCommanding;

    public Entity Target { get; set; }

    [JsonProperty]
    List<EntityAction> _shipCommands = new List<EntityAction>();

    public override EntityAction Clone()
    {
        return new WarpFleetTowardsTargetOrder
        {
            UseActionLanes = UseActionLanes,
            ParentGoalId = ParentGoalId,
            RequestingFactionGuid = RequestingFactionGuid,
            EntityCommandingGuid = EntityCommandingGuid,
            _entityCommanding = _entityCommanding,
            Target = Target,
            CreatedDate = CreatedDate,
            ActionOnDate = ActionOnDate,
        };
    }

    protected override void CheckProgress()
    {
        if (!IsRunning)
            return;
        foreach (var command in _shipCommands)
        {
            // A ship whose warp failed holds the fleet order, as before.
            if (!command.PollFinished() || command.Status == ActionStatus.Failed)
                return;
        }
        Succeed();
    }

    internal override void Execute(DateTime atDateTime)
    {
        if(IsRunning) return;
        if(!_entityCommanding.TryGetDataBlob<FleetDB>(out var fleetDB)) return;
        // Get all the ships we need to add the movement command to
        var ships = fleetDB.Children.Where(c => c.HasDataBlob<ShipInfoDB>());


        foreach(var ship in ships)
        {
            //don't give move order if ship is already at location.
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var shipParent = positionDB.Parent;
            if(shipParent == Target)
                continue;
            if (Target.TryGetDataBlob<ColonyInfoDB>(out var colonyDB) && colonyDB.PlanetEntity == shipParent)
                continue;
            if(!ship.HasDataBlob<WarpAbilityDB>()) continue;
                
            var shipCommand = WarpMoveAction.CreateCommandEZ(ship, Target, atDateTime);

            _shipCommands.Add(shipCommand);
            ship.Manager.Game.OrderHandler.HandleOrder(shipCommand);
        }
        MarkRunning();
    }

    public static WarpFleetTowardsTargetOrder CreateCommand(Entity fleet, Entity target)
    {
        var order = new WarpFleetTowardsTargetOrder()
        {
            RequestingFactionGuid = fleet.FactionOwnerID,
            EntityCommandingGuid = fleet.Id,
            _entityCommanding = fleet,
            Target = target,
        };

        return order;
    }

    internal override bool IsValidCommand(Game game)
    {
        return true;
    }
}