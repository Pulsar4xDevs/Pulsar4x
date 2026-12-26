using System;
using System.Collections.Generic;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Ships;

namespace GameEngine.Engine.Orders;

/// <summary>
/// One ship guards another, or a place. It goes where its ward is going, so both arrive at the same body, and plans again
/// each wake for as long as the fleet order that handed it down runs (the agent does not end it for having nothing queued).
/// </summary>
public class EscortPlan : IGoalPlanner
{
    public GoalType Type => GoalType.Defend;

    public PlanResult Plan(Entity ship, Goal goal, DateTime atDateTime)
    {
        if (!ship.HasDataBlob<ShipInfoDB>())
            return PlanResult.Fail("ship only", FailCause.Unit);
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue))
            return PlanResult.Fail("no action queue", FailCause.Unit);
        if (goal.TargetEntityID < 0)
            return PlanResult.Fail("nothing named to guard");
        if (!ship.Manager.TryGetGlobalEntityById(goal.TargetEntityID, out var ward) || !ward.IsValid || ward.Manager != ship.Manager)
            return PlanResult.Done("nothing left to guard");
        if (queue.ActionsFor(goal).Exists(a => !a.IsFinished))
            return PlanResult.Continue();
        if (OrderIsOver(ship, goal))
            return Relieve(ship, goal, atDateTime);

        var place = PlaceOf(ward);
        if (place == null)
            return PlanResult.Continue();
        if (MoveRefuelStop.TryPlan(ship, place, goal, atDateTime, out var refuel))
            return refuel;
        if (MovePlanner.TryBuildMoveActions(ship, place, out var actions, out var reason, atDateTime, goal))
            return PlanResult.Continue(actions, actions.Count > 0 ? reason : "On station at " + place.GetName(ship.FactionOwnerID));
        // In the same gravity well but short of the last burn to its moon: near enough to help.
        if (ship.GetSOIParentEntity() is { } well && !well.HasDataBlob<StarInfoDB>() && (well == place || well == place.GetSOIParentEntity()))
            return PlanResult.Continue(new List<EntityAction>(), "On station near " + place.GetName(ship.FactionOwnerID));
        return PlanResult.Fail(reason, FailCause.Unreachable);
    }

    /// <summary>
    /// The order is over. A ship that has just left warp still has its old speed, so it parks where it is before it stands down.
    /// </summary>
    internal static PlanResult Relieve(Entity ship, Goal goal, DateTime now)
    {
        if (ship.GetSOIParentEntity() is { } place && !place.HasDataBlob<StarInfoDB>()
            && MovePlanner.TryBuildMoveActions(ship, place, out var actions, out _, now, goal) && actions.Count > 0)
            return PlanResult.Continue(actions, "Parking at " + place.GetName(ship.FactionOwnerID));
        return PlanResult.Done("relieved");
    }

    /// <summary>The body the ward was last sent to, else the one it is flying to or sits at. A ward that is no ship is the place itself.</summary>
    static Entity? PlaceOf(Entity ward)
    {
        if (!ward.HasDataBlob<ShipInfoDB>())
            return ward;
        if (ward.TryGetDataBlob<GoalsDB>(out var goals)
            && goals.ActiveGoal is { PlayerCancelled: false, Type: GoalType.ServeyBodies or GoalType.ScanAnomalies or GoalType.MoveTo } errand
            && ward.Manager.TryGetEntityById(errand.TargetEntityID, out var target))
            return target;
        if (!MoveTargeting.TryResolve(ward, out var resolved, out _))
            return null;
        if (resolved != ward)
            return resolved;
        var parent = ward.GetSOIParentEntity();
        return parent == null || parent.HasDataBlob<StarInfoDB>() ? null : parent;
    }

    /// <summary>The fleet order that handed this goal down has ended or was replaced. False for a goal no fleet handed down.</summary>
    internal static bool OrderIsOver(Entity ship, Goal goal)
    {
        if (goal.IssuerEntityId < 0)
            return false;
        return !ship.Manager.TryGetEntityById(goal.IssuerEntityId, out var fleet)
            || !fleet.TryGetDataBlob<GoalsDB>(out var goals)
            || goals.ActiveGoal is not { } order
            || order.Id != goal.ParentGoalId
            || order.PlayerCancelled
            || order.Status is GoalStatus.Completed or GoalStatus.Failed;
    }
}
