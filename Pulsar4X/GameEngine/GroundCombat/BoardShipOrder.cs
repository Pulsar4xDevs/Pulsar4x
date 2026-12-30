using System;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Sends the troops of a ship to board a hostile one (<see cref="ShipBoarding"/>). Instant: the refusals are checked when it is given, so a
/// refused order is not queued and says why (<see cref="Refusal"/>).
/// </summary>
public class BoardShipOrder : EntityAction
{
    [JsonProperty] public int TargetId { get; private set; }

    /// <summary>Why the order was refused (set by <see cref="IsValidCommand"/>), else null.</summary>
    [JsonIgnore] public string? Refusal { get; private set; }

    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;
    public override bool IsBlocking => false;
    public override string Name => "Board Ship";
    public override string Details => Refusal ?? "";

    [JsonIgnore] Entity? _target;

    /// <summary>Gives the order; returns null when it was carried out, else why not.</summary>
    public static string? Give(Game game, int factionId, Entity ship, int targetId)
    {
        var order = new BoardShipOrder
        {
            RequestingFactionGuid = factionId,
            EntityCommandingGuid = ship.Id,
            CreatedDate = ship.StarSysDateTime,
            TargetId = targetId,
            UseActionLanes = false,
        };
        return game.OrderHandler.HandleOrder(order) ? null : order.Refusal ?? "The order was refused.";
    }

    internal override bool IsValidCommand(Game game)
    {
        Refusal = null;
        if (!CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _, out _entityCommanding))
            Refusal = "That is not yours to command.";
        else if (!game.GlobalManager.TryGetGlobalEntityById(TargetId, out _target) || !_target.IsValid)
            Refusal = "The target was not found.";
        else
            Refusal = ShipBoarding.Refusal(_entityCommanding, _target) ?? (ShipBoarding.MapOf(_target) == null ? "There is no way into that ship." : null);
        return Refusal == null;
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (Status != ActionStatus.Queued)
            return;
        ShipBoarding.Launch(_entityCommanding, _target!);
        Succeed();
    }

    public override EntityAction Clone() => throw new NotImplementedException();
}
