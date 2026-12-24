using System;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// An order to a ship about its troops and the ground below (<see cref="Planetfall"/>). Instant: the refusals are checked when it is given, so
/// a refused order is not queued and says why (<see cref="Refusal"/>).
/// </summary>
public abstract class PlanetfallOrder : EntityAction
{
    /// <summary>Why the order was refused (set by <see cref="IsValidCommand"/>), else null.</summary>
    [JsonIgnore] public string? Refusal { get; private set; }

    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;
    public override bool IsBlocking => false;
    public override string Details => Refusal ?? "";

    /// <summary>Gives an order; returns null when it was carried out, else why not.</summary>
    protected static string? Give(Game game, int factionId, Entity ship, PlanetfallOrder order)
    {
        order.RequestingFactionGuid = factionId;
        order.EntityCommandingGuid = ship.Id;
        order.CreatedDate = ship.StarSysDateTime;
        order.UseActionLanes = false;
        return game.OrderHandler.HandleOrder(order) ? null : order.Refusal ?? "The order was refused.";
    }

    protected abstract string? WhyNot(Game game);
    protected abstract void CarryOut();

    internal override bool IsValidCommand(Game game)
    {
        Refusal = CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _, out _entityCommanding) ? WhyNot(game) : "That is not yours to command.";
        return Refusal == null;
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (Status != ActionStatus.Queued)
            return;
        CarryOut();
        Succeed();
    }

    public override EntityAction Clone() => throw new NotImplementedException();
}

/// <summary>Has a ship take an army aboard from the body it orbits.</summary>
public class EmbarkArmyOrder : PlanetfallOrder
{
    [JsonProperty] public int ArmyId { get; private set; }
    [JsonIgnore] Entity? _army;

    public override string Name => "Embark Army";

    public static string? Give(Game game, int factionId, Entity ship, int armyId) => Give(game, factionId, ship, new EmbarkArmyOrder { ArmyId = armyId });

    protected override string? WhyNot(Game game)
        => !game.GlobalManager.TryGetGlobalEntityById(ArmyId, out _army) || !_army.IsValid ? "The army was not found." : Planetfall.Refusal(_army, _entityCommanding);

    protected override void CarryOut() => Planetfall.Embark(_army!, _entityCommanding);
}

/// <summary>Sends all troops of a ship down in landers, to a quiet place.</summary>
public class LandTroopsOrder : PlanetfallOrder
{
    [JsonProperty] public RoutePoint To { get; private set; }

    public override string Name => "Land Troops";

    public static string? Give(Game game, int factionId, Entity ship, RoutePoint to) => Give(game, factionId, ship, new LandTroopsOrder { To = to });

    protected override string? WhyNot(Game game) => Planetfall.Refusal(_entityCommanding, PlanetfallKind.Land, To);
    protected override void CarryOut() => Planetfall.Launch(_entityCommanding, PlanetfallKind.Land, To);
}

/// <summary>Drops all troops of a ship in pods, on the enemy or anywhere else.</summary>
public class DropPodAssaultOrder : PlanetfallOrder
{
    [JsonProperty] public RoutePoint To { get; private set; }

    public override string Name => "Drop Pod Assault";

    public static string? Give(Game game, int factionId, Entity ship, RoutePoint to) => Give(game, factionId, ship, new DropPodAssaultOrder { To = to });

    protected override string? WhyNot(Game game) => Planetfall.Refusal(_entityCommanding, PlanetfallKind.Drop, To);
    protected override void CarryOut() => Planetfall.Launch(_entityCommanding, PlanetfallKind.Drop, To);
}
