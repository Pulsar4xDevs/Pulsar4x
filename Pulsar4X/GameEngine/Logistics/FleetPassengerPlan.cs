using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Fleets;
using Pulsar4X.Movement;
using Pulsar4X.Ships;

namespace Pulsar4X.Logistics;

/// <summary>
/// The fleet order behind <see cref="GoalType.Passengers"/>: hands one passenger run at a time to each free ship with
/// Passenger Quarters that takes logistics hand-downs (<see cref="CommandGate.TakesLogisticsHandDown"/>). Free-roaming
/// inside the fleet's logistics reach, or on the fixed route in the goal (<see cref="Goal.FixedPassengerRoute"/>). A
/// standing order: with nobody waiting it holds and hands the next run when people sign up.
/// </summary>
public class FleetPassengerPlan : IGoalPlanner
{
    public GoalType Type => GoalType.FleetPassengers;

    public PlanResult Plan(Entity managedEntity, Goal goal, DateTime atDateTime)
    {
        if (!managedEntity.TryGetDataBlob<FleetDB>(out var fleetDB))
            return PlanResult.Fail("We have no subordinates to manage");

        var withBerths = fleetDB.Children
            .Where(ship => ship.HasDataBlob<ShipInfoDB>() && PassengerPlan.HasBerths(ship)
                && (ship.HasDataBlob<WarpAbilityDB>() || ship.HasDataBlob<NewtonThrustAbilityDB>()))
            .ToList();
        if (withBerths.Count == 0)
            return PlanResult.Fail("No ship in the fleet has Passenger Quarters.");
        var liners = withBerths.Where(ship => CommandGate.TakesLogisticsHandDown(ship, managedEntity)).ToList();
        if (liners.Count == 0)
            return PlanResult.Fail("No ship with Passenger Quarters takes the fleet's orders: seat a captain, or run the fleet from a Flag Bridge.");

        // People already handed out, so two ships are not sent for the same passengers.
        var claimed = new Dictionary<(int Origin, int Dest, int Species), long>();
        var free = new List<Entity>();
        foreach (var ship in liners)
        {
            var active = ship.TryGetDataBlob<GoalsDB>(out var goals) ? goals.ActiveGoal : null;
            bool ours = active != null && active.ParentGoalId == goal.Id;
            if (ours && active!.Status is not (GoalStatus.Completed or GoalStatus.Failed)
                && int.TryParse(active.CargoId, NumberStyles.None, CultureInfo.InvariantCulture, out int species))
            {
                var key = (active.SourceEntityId, active.DestEntityId, species);
                claimed[key] = (claimed.TryGetValue(key, out var already) ? already : 0) + Math.Max(0, active.UnitShare);
                continue;
            }
            if (FleetChildDuty.HasPlayerPlottedActions(ship, goal))
                continue;
            if (active == null || active.Status is GoalStatus.Completed or GoalStatus.Failed)
                free.Add(ship);
        }

        var subGoals = new List<(Entity, Goal)>();
        foreach (var ship in free.OrderBy(ship => ship.Id))
        {
            if (!PassengerPlan.TryChoose(ship, managedEntity, goal, claimed, out var run))
                continue;
            var key = (run.Origin.Id, run.Destination.Id, run.SpeciesId);
            claimed[key] = (claimed.TryGetValue(key, out var already) ? already : 0) + run.People;
            subGoals.Add((ship, new Goal(GoalType.Passengers)
            {
                ParentGoalId = goal.Id,
                CargoId = run.SpeciesId.ToString(CultureInfo.InvariantCulture),
                SourceEntityId = run.Origin.Id,
                DestEntityId = run.Destination.Id,
                TargetEntityID = run.Destination.Id,
                UnitShare = run.People,
            }));
        }

        var result = PlanResult.Continue(subGoals);
        return subGoals.Count == 0 && claimed.Count == 0 ? result.WithMessage(PassengerPlan.NobodyWaiting) : result;
    }
}
