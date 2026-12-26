using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Movement;

namespace Pulsar4X.Towing;

/// <summary>
/// Go alongside a hull and take it in tow. The trip is the one a captain's Move to would fly, run inside this one order: when its
/// legs are done and the ship is not alongside yet, the next legs are plotted from where it is (a captain re-plans the same way).
/// </summary>
public class TowShipAction : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
    public override bool IsBlocking => true;
    public override string Name => _name;
    public override string Details => Leg != null ? "Going alongside: " + Leg.Details : _name;

    /// <summary>Trips plotted before the order gives up on getting alongside.</summary>
    const int MaxTrips = 8;

    [JsonProperty] public int TargetId { get; private set; }
    [JsonProperty] string _name = "Tow";
    [JsonProperty] List<EntityAction> _legs = new();
    [JsonProperty] int _trips;
    [JsonIgnore] Entity? _target;

    /// <summary>The leg of the trip alongside it is on; null before and after.</summary>
    [JsonIgnore] public EntityAction? Leg => _legs.Count > 0 ? _legs[0] : null;

    public static TowShipAction Create(Entity tug, Entity target) => new()
    {
        RequestingFactionGuid = tug.FactionOwnerID,
        EntityCommandingGuid = tug.Id,
        _entityCommanding = tug,
        _target = target,
        TargetId = target.Id,
        CreatedDate = tug.StarSysDateTime,
        ActionOnDate = tug.StarSysDateTime,
        _name = "Tow " + target.GetName(tug.FactionOwnerID),
    };

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        if (IsFinished)
            return;
        if (!game.GlobalManager.TryGetGlobalEntityById(TargetId, out _target))
        {
            Fail("The hull to tow is missing.");
            return;
        }
        foreach (var leg in _legs)
            leg.Rehydrate(game);
    }

    internal override bool IsValidCommand(Game game)
        => CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _, out _entityCommanding)
           && game.GlobalManager.TryGetGlobalEntityById(TargetId, out _target);

    internal override void Execute(DateTime atDateTime)
    {
        if (IsFinished || atDateTime < ActionOnDate)
            return;
        MarkRunning();
        while (true)
        {
            while (_legs.Count > 0)
            {
                var leg = _legs[0];
                if (!leg.PollFinished())
                {
                    leg.Execute(atDateTime);
                    if (!leg.PollFinished())
                        return;
                }
                if (leg.Status == ActionStatus.Failed)
                {
                    Fail("Could not get alongside: " + leg.DetailText);
                    return;
                }
                _legs.RemoveAt(0);
            }

            if (_target is not { IsValid: true })
            {
                Fail("The hull to tow is gone.");
                return;
            }
            var refusal = Tow.Attach(_entityCommanding, _target, atDateTime);
            if (refusal == null)
            {
                Succeed();
                return;
            }
            if (refusal != Tow.NotAlongside || ++_trips > MaxTrips)
            {
                Fail(refusal);
                return;
            }
            bool plotted = MovePlanner.TryBuildMoveActions(_entityCommanding, _target, out _legs, out var reason, atDateTime);
            var game = _entityCommanding.Manager.Game;
            if (!plotted || _legs.Count == 0 || !_legs.All(l => l.IsValidCommand(game)))
            {
                _legs.Clear();
                Fail("Could not get alongside: " + reason);
                return;
            }
        }
    }

    public override void Stop(DateTime at) => Leg?.Stop(at);

    public override EntityAction Clone() => Create(_entityCommanding, _target!);
}

/// <summary>
/// Let go of what the ship has in tow. Queued behind other lines on the movement lane (tow it there, then let go), or at once with
/// <see cref="EntityAction.UseActionLanes"/> off.
/// </summary>
public class ReleaseTowAction : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
    public override bool IsBlocking => true;
    public override string Name => "Release tow";
    public override string Details => Name;

    public static ReleaseTowAction Create(Entity tug, bool now) => new()
    {
        RequestingFactionGuid = tug.FactionOwnerID,
        EntityCommandingGuid = tug.Id,
        _entityCommanding = tug,
        CreatedDate = tug.StarSysDateTime,
        ActionOnDate = tug.StarSysDateTime,
        UseActionLanes = !now,
    };

    internal override bool IsValidCommand(Game game)
        => CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _, out _entityCommanding);

    internal override void Execute(DateTime atDateTime)
    {
        if (IsFinished || atDateTime < ActionOnDate)
            return;
        if (Tow.ReleaseRefusal(_entityCommanding) is { } refusal)
        {
            Fail(refusal);
            return;
        }
        Tow.Release(_entityCommanding, atDateTime);
        Succeed();
    }

    public override EntityAction Clone() => Create(_entityCommanding, !UseActionLanes);
}
