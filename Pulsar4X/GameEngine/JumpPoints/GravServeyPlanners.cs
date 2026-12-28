using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Messaging;
using Pulsar4X.Movement;
using Pulsar4X.Ships;

namespace Pulsar4X.JumpPoints;

    
public class ScanAnomalyPlan : IGoalPlanner
{
    public PlanResult Plan(Entity managedEntity, Goal goal, DateTime atDateTime)
    {
        bool isFleet = managedEntity.TryGetDataBlob<FleetDB>(out var fleetDB);
        bool isShip = managedEntity.TryGetDataBlob<ShipInfoDB>(out var shipDB);
        if(isFleet)
            return PlanSubGoals(managedEntity, goal );
        if (isShip)
            return PlanActions(managedEntity, goal);
        
        return PlanResult.Fail("Non supported entity");
    }
    
    public GoalType Type => GoalType.ScanAnomalies;

    public PlanResult PlanActions(Entity ship, Goal goal)
    {
        PlanResult plan = PlanResult.Fail("unknown fail");
        if (!ship.HasOrChildHasAbility<JPSurveyAbilityDB>())
        {
            plan = PlanResult.Fail("no Grav-survey capability", FailCause.Unit);
        }
        else if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueue))
        {
            plan = PlanResult.Fail("no action queue");
        }
        else if (!ship.Manager.TryGetGlobalEntityById(goal.TargetEntityID, out var targetEntity) ||
                 !targetEntity.TryGetDataBlob<JPSurveyableDB>(out var serveyable))
        {
            plan = PlanResult.Fail("Not a valid target");
        }
        else if (serveyable.IsSurveyComplete(ship.FactionOwnerID))
        {
            // Agent drops Succeeded actions before Plan(); without this we'd enqueue
            // another JPSurveyOrder on the same finished site (100% forever, AgentProcessor flood).
            plan = PlanResult.Done();
        }
        else
        {
            var actionsForGoal = actionQueue.ActionsFor(goal);

            if (actionsForGoal.Count > 0)
            {
                if (actionsForGoal.Exists(a => a.Status == ActionStatus.Failed))
                    plan = PlanResult.Fail("a survey action failed");
                else if (actionsForGoal.TrueForAll(a => a.Status == ActionStatus.Succeeded))
                    plan = PlanResult.Done();
                else
                    plan = PlanResult.Continue(new List<EntityAction>()); // still running
            }
            else if (MoveRefuelStop.TryPlan(ship, targetEntity, goal, ship.StarSysDateTime, out var refuel))
                plan = refuel;
            else if (MovePlanner.TryBuildMoveActions(
                         ship,
                         targetEntity,
                         out var moveActions,
                         out var moveReason,
                         goal))
            {
                moveActions.Add(new JPSurveyOrder(ship, targetEntity));
                plan = PlanResult.Continue(moveActions);
            }
            else
            {
                plan = PlanResult.Fail(moveReason, FailCause.Unreachable);
            }
        }
        
        return plan;
    }
    
    /// <summary>
    /// Hand each capable free ship a different unfinished anomaly (nearest first).
    /// Fan-out is <see cref="CommandSpan"/> of the flagship bridge (Body / Well / System).
    /// Does not mutate <paramref name="goal"/> — agent applies the returned status.
    /// Re-entrant: skips ships already working this parent goal; skips POIs already assigned.
    /// </summary>
    public PlanResult PlanSubGoals(Entity fleet, Goal goal)
    {
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB))
            return PlanResult.Fail("We have no subordinates to manage");

        if (!fleet.Manager.TryGetGlobalEntityById(goal.TargetEntityID, out var targetEntity))
            return PlanResult.Fail("We have no target");

        var pointsOfInterest = CollectAnomalies(targetEntity, CommandSpan.Effective(fleet), fleet.FactionOwnerID);

        if (pointsOfInterest.Count == 0)
            return PlanResult.Done("nothing left to survey");

        // POIs already claimed by a live child of this goal — don't double-assign.
        var claimedPoiIds = new HashSet<int>();
        var freeShips = new List<Entity>();

        foreach (var subunit in fleetDB.Children)
        {
            if (!subunit.HasOrChildHasAbility<JPSurveyAbilityDB>())
                continue;
            if (!MovePlanner.CanMove(subunit, out _))
                continue;
            // An automated ship follows hand-downs from a Flag Bridge only (docs/plans/bridge-levels-review.md).
            if (!CommandGate.FollowsFleet(subunit, fleet))
                continue;

            if (FleetChildDuty.WorkingThisGoal(subunit, goal))
            {
                if (!subunit.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
                claimedPoiIds.Add(goalsDB.ActiveGoal!.TargetEntityID);
                continue;
            }

            if (FleetChildDuty.BusyWithOwnWork(subunit, goal))
                continue;

            freeShips.Add(subunit);
        }

        var remaining = new List<Entity>();
        foreach (var poi in pointsOfInterest)
        {
            if (!claimedPoiIds.Contains(poi.Id))
                remaining.Add(poi);
        }

        if (remaining.Count == 0)
            return PlanResult.Done("all anomalies already assigned or complete");

        if (freeShips.Count == 0)
        {
            // Work remains but everyone is busy — stay Active so agent rechecks / top-ups later.
            return PlanResult.Continue(new List<(Entity subordinate, Goal goal)>());
        }

        var subGoals = new List<(Entity subordinate, Goal goal)>();

        foreach (var ship in freeShips)
        {
            if (remaining.Count == 0)
                break;

            Entity best = remaining[0];
            double bestDist = double.MaxValue;
            foreach (var poi in remaining)
            {
                if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                if (!poi.TryGetDataBlob<PositionDB>(out var poiPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                double d = positionDB
                    .GetDistanceTo_m(poiPositionDB);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = poi;
                }
            }

            remaining.Remove(best);
            subGoals.Add((ship, new Goal(GoalType.ScanAnomalies)
            {
                ParentGoalId = goal.Id,
                TargetEntityID = best.Id,
            }));
        }

        return PlanResult.Continue(subGoals);
    }
    
    /// <summary>
    /// A system-span order on a star covers every unfinished anomaly in that system.
    /// Factory rings are not parented to the star, so <see cref="CommandSpan.Expand"/>
    /// would miss them. The star itself is never a destination.
    /// </summary>
    static List<Entity> CollectAnomalies(Entity target, CommandSpanKind span, int factionId)
    {
        if (span >= CommandSpanKind.System && target.HasDataBlob<StarInfoDB>() && target.Manager != null)
        {
            var list = new List<Entity>();
            foreach (var anomaly in target.Manager.GetAllEntitiesWithDataBlob<JPSurveyableDB>())
            {
                if (CanScan(anomaly, factionId))
                    list.Add(anomaly);
            }
            return list;
        }

        return CommandSpan.Expand(target, span, e => CanScan(e, factionId));
    }

    internal static bool CanScan(Entity targetEntity, int factionID)
    {
        if (targetEntity.HasDataBlob<StarInfoDB>())
            return false;
        if (targetEntity.TryGetDataBlob<JPSurveyableDB>(out var anomalyDB))
        {
            if (!anomalyDB.IsSurveyComplete(factionID))
                return true;
        }
        return false;
    }
}

