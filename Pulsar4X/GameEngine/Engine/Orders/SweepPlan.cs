using System;
using System.Collections.Generic;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace GameEngine.Engine.Orders;

/// <summary>
/// One warship looks a body over before the surveyors come. With more bodies on its route it only passes: it leaves warp wide
/// of the body, scans once, and warps on with the speed it has. At the last one, or without the speed to pass, it parks. Each body with no hostile contact
/// near it goes on the fleet order's <see cref="Goal.Swept"/> list.
/// </summary>
public class SweepPlan : IGoalPlanner
{
    /// <summary>A pass leaves warp this many low orbits out, so the ship has hours before its path could meet the body.</summary>
    const double PassLowOrbits = 10;

    public GoalType Type => GoalType.Scout;

    public PlanResult Plan(Entity ship, Goal goal, DateTime atDateTime)
    {
        if (!ship.HasDataBlob<ShipInfoDB>())
            return PlanResult.Fail("ship only", FailCause.Unit);
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue))
            return PlanResult.Fail("no action queue", FailCause.Unit);
        if (queue.ActionsFor(goal).Exists(a => !a.IsFinished))
            return PlanResult.Continue();
        if (EscortPlan.OrderIsOver(ship, goal))
            return EscortPlan.Relieve(ship, goal, atDateTime);

        while (true)
        {
            if (!ship.Manager.TryGetEntityById(goal.TargetEntityID, out var body))
                return PlanResult.Fail("invalid target");

            bool last = goal.SweepRoute is not { Count: > 0 };
            if (!TryApproach(ship, body, goal, last, atDateTime, out var actions, out var reason))
                return PlanResult.Fail(reason, FailCause.Unreachable);
            if (actions.Count > 0)
                return PlanResult.Continue(actions, "Sweeping " + body.GetName(ship.FactionOwnerID));

            LookAround(ship, body, goal, atDateTime);
            if (last)
                return PlanResult.Done("swept " + body.GetName(ship.FactionOwnerID));
            goal.TargetEntityID = goal.SweepRoute![0];
            goal.SweepRoute.RemoveAt(0);
        }
    }

    /// <summary>The way to the body: parked at the last one, else a warp that ends wide of it. No actions when the ship is there.</summary>
    static bool TryApproach(Entity ship, Entity body, Goal goal, bool last, DateTime now, out List<EntityAction> actions, out string reason)
    {
        double wide = PassRadius(body);
        if (!last && (FleetSurveySystemPlan.IsAt(ship, body)
            || (ship.TryGetDataBlob<PositionDB>(out var here) && body.TryGetDataBlob<PositionDB>(out var there) && here.GetDistanceTo_m(there) <= wide * 1.5)))
        {
            actions = new List<EntityAction>();
            reason = "";
            return true;
        }
        if (!MovePlanner.TryBuildMoveActions(ship, body, out actions, out reason, now, goal))
            return false;
        if (!last && actions.Count > 0 && actions[0] is WarpMoveAction)
        {
            var state = ship.Manager.Game.Settings.UseRelativeVelocity ? MoveMath.GetRelativeFutureState(ship, now) : MoveMath.GetAbsoluteState(ship, now);
            var exit = MovePlanner.PlannedWarpExitOffset(ship, body, state.Item2);
            // Slower than a circular orbit out there, it would fall at the body instead of passing: off a jump point a ship is
            // at rest. It parks at this one, and has the speed for the next.
            if (exit.Length() > 0 && state.Item2.Length() < Math.Sqrt(OrbitMath.SGP(body, ship) / wide))
                return true;
            if (exit.Length() > 0)
                exit = Vector3.Normalise(exit) * wide;
            actions = new List<EntityAction> { WarpMoveAction.CreateWarpOnly(ship, body, now, exit) };
        }
        return true;
    }

    /// <summary>Well inside the body's sphere of influence, and never below its low orbit. 0 for a point with no mass.</summary>
    static double PassRadius(Entity body)
    {
        if (!body.HasDataBlob<MassVolumeDB>())
            return 0;
        double low = OrbitMath.LowOrbitRadius(body);
        double wide = low * PassLowOrbits;
        if (body.TryGetDataBlob<OrbitDB>(out var orbit))
            wide = Math.Min(wide, OrbitMath.GetSOIRadius(orbit) / 2);
        return Math.Max(low, wide);
    }

    static void LookAround(Entity ship, Entity body, Goal goal, DateTime now)
    {
        if (ship.HasDataBlob<SensorAbilityDB>())
            new SensorScan().ProcessEntity(ship, now);
        if (!ship.Manager.TryGetEntityById(goal.IssuerEntityId, out var fleet) || !fleet.TryGetDataBlob<GoalsDB>(out var goals)
            || goals.ActiveGoal is not { } order || order.Id != goal.ParentGoalId)
            return;
        if (!SurveyDoctrine.IsNear(body, SurveyDoctrine.HostileContacts(ship, now), SurveyDoctrine.KeepClear_m))
        {
            order.Swept ??= new List<int>();
            if (!order.Swept.Contains(body.Id))
                order.Swept.Add(body.Id);
        }
        FleetSurveySystemPlan.Wake(fleet);
    }
}
