using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;

namespace Pulsar4X.GeoSurveys;

/// <summary>
/// The fleet order that surveys a system with a mixed fleet (docs/plans/fleet-survey-escort-doctrine.md). Surveyors get the
/// bodies and anomalies, warships escort the surveyors that need it most, and the auxiliaries hold at the rally point: the
/// jump point the fleet came in by, or the body it started from. Planned again on every wake, so it only hands work to
/// ships that have none.
/// </summary>
public class FleetSurveySystemPlan : IGoalPlanner
{
    public GoalType Type => GoalType.SurveySystem;

    public PlanResult Plan(Entity fleet, Goal goal, DateTime atDateTime)
    {
        if (!fleet.HasDataBlob<FleetDB>())
            return PlanResult.Fail("fleet only");
        if (!fleet.Manager.TryGetGlobalEntityById(goal.TargetEntityID, out var target))
            return PlanResult.Fail("invalid target");
        if (target.Manager != fleet.Manager)
            return PlanResult.Fail("the fleet is not in the system it was sent to survey");
        // Read once: a flagship lost half way does not call off the surveyors already out.
        if (goal.Status == GoalStatus.Planning && target.HasDataBlob<StarInfoDB>() && CommandSpan.Effective(fleet) < CommandSpanKind.System)
            return PlanResult.Fail(CommandGate.RefuseReach(fleet, false).Text);

        var force = SurveyDoctrine.Sort(fleet, goal);
        if (force.Surveyors.Count == 0)
            return PlanResult.Fail("no ship in the fleet can survey", FailCause.Unit);

        var rally = RallyPoint(fleet, goal);
        var subGoals = new List<(Entity subordinate, Goal goal)>();
        var surveying = HandOutBodies(fleet, goal, target, force, atDateTime, subGoals, out int waiting, out int skipped);
        if (surveying.Count == 0 && waiting == 0)
            return PlanResult.Done(skipped > 0 ? ServeyBodyPlanner.SkippedText(skipped) : "nothing left to survey");

        int escorts = HandOutEscorts(goal, force, surveying, atDateTime, subGoals);
        HoldAtRally(goal, force.Support, rally, subGoals);

        string message = $"{surveying.Count} surveying, {escorts} escorting";
        if (rally != null)
            message += $", {force.Surveyors.Count + force.Warships.Count + force.Support.Count - surveying.Count - escorts} held for {rally.GetName(fleet.FactionOwnerID)}";
        return PlanResult.Continue(subGoals).WithMessage(message)
            .WithRoute(new PlannedRoute { SourceEntityId = rally?.Id ?? -1 });
    }

    /// <summary>
    /// Gives each free surveyor the nearest body or anomaly it can work, closest pair first. Returns every surveyor that is
    /// out. <paramref name="waiting"/> is the work left that a surveyor can still do, <paramref name="skipped"/> what every
    /// able ship has failed at.
    /// </summary>
    static List<Entity> HandOutBodies(Entity fleet, Goal goal, Entity target, SurveyForce force, DateTime now,
        List<(Entity subordinate, Goal goal)> subGoals, out int waiting, out int skipped)
    {
        var claimed = new HashSet<int>();
        var surveying = new List<Entity>();
        var free = new List<Entity>();
        foreach (var ship in force.Surveyors)
        {
            if (FleetChildDuty.WorkingThisGoal(ship, goal))
            {
                if (!ship.TryGetDataBlob<GoalsDB>(out var goals)) throw new KeyNotFoundException(nameof(GoalsDB));
                claimed.Add(goals.ActiveGoal!.TargetEntityID);
                surveying.Add(ship);
            }
            else if (!FleetChildDuty.BusyWithOwnWork(ship, goal))
                free.Add(ship);
        }

        bool Skips(Entity ship, Entity body)
            => (goal.FailedAt != null && goal.FailedAt.TryGetValue(body.Id, out var failed) && failed.Contains(ship.Id))
                || GoalMemory.Avoids(ship, body.Id, now);

        var pairs = new List<(Entity ship, Entity body, GoalType type, double distance)>();
        var open = new HashSet<int>();
        skipped = 0;
        foreach (var body in Work(target, fleet))
        {
            if (claimed.Contains(body.Id))
                continue;
            var able = force.Surveyors.Where(ship => WorkFor(ship, body) != null).ToList();
            if (able.Count == 0)
                continue;
            able.RemoveAll(ship => Skips(ship, body));
            if (able.Count == 0)
            {
                skipped++;
                continue;
            }
            open.Add(body.Id);
            if (!body.TryGetDataBlob<PositionDB>(out var there)) throw new KeyNotFoundException(nameof(PositionDB));
            foreach (var ship in able)
            {
                if (!free.Contains(ship))
                    continue;
                if (!ship.TryGetDataBlob<PositionDB>(out var here)) throw new KeyNotFoundException(nameof(PositionDB));
                pairs.Add((ship, body, WorkFor(ship, body)!.Value, here.GetDistanceTo_m(there)));
            }
        }

        foreach (var (ship, body, type, _) in pairs.OrderBy(p => p.distance).ThenBy(p => p.ship.Id).ThenBy(p => p.body.Id))
        {
            if (!open.Contains(body.Id) || !free.Remove(ship))
                continue;
            open.Remove(body.Id);
            surveying.Add(ship);
            subGoals.Add((ship, new Goal(type) { ParentGoalId = goal.Id, TargetEntityID = body.Id }));
        }
        waiting = open.Count;
        return surveying;
    }

    /// <summary>What this ship would do at the body: a geo survey, a grav survey, or nothing.</summary>
    static GoalType? WorkFor(Entity ship, Entity body)
    {
        if (ship.HasDataBlob<GeoSurveyAbilityDB>() && ServeyBodyPlanner.CanScan(body, ship.FactionOwnerID, GeoSurveyLevels.ShipSurveyTier(ship)))
            return GoalType.ServeyBodies;
        if (ship.HasDataBlob<JPSurveyAbilityDB>() && ScanAnomalyPlan.CanScan(body, ship.FactionOwnerID))
            return GoalType.ScanAnomalies;
        return null;
    }

    /// <summary>
    /// The bodies the order covers. A star: its whole system. Any other body: what the command reach takes in around it.
    /// Asteroids and comets are left to the belt orders unless one is the target, or a system survey would never end.
    /// </summary>
    static List<Entity> Work(Entity target, Entity fleet)
    {
        if (!target.HasDataBlob<StarInfoDB>())
            return CommandSpan.Expand(target, CommandSpan.Effective(fleet), body => body.HasDataBlob<PositionDB>());

        var work = new List<Entity>();
        foreach (var body in target.Manager.GetAllEntitiesWithDataBlob<GeoSurveyableDB>())
        {
            if (body.HasDataBlob<PositionDB>()
                && !(body.TryGetDataBlob<SystemBodyInfoDB>(out var info) && info.BodyType is BodyType.Asteroid or BodyType.Comet))
                work.Add(body);
        }
        foreach (var anomaly in target.Manager.GetAllEntitiesWithDataBlob<JPSurveyableDB>())
        {
            if (anomaly.HasDataBlob<PositionDB>() && !work.Contains(anomaly))
                work.Add(anomaly);
        }
        return work;
    }

    /// <summary>
    /// Warships that already guard a surveyor still out keep it. The rest, and those whose ward has no more work, go where
    /// the demand is highest. Returns how many warships are escorting.
    /// </summary>
    static int HandOutEscorts(Goal goal, SurveyForce force, List<Entity> wards, DateTime now, List<(Entity subordinate, Goal goal)> subGoals)
    {
        var demand = wards.ToDictionary(ship => ship, SurveyDoctrine.EscortDemand);
        var free = new List<Entity>();
        int escorting = 0;
        foreach (var warship in force.Warships)
        {
            if (FleetChildDuty.WorkingThisGoal(warship, goal))
            {
                if (!warship.TryGetDataBlob<GoalsDB>(out var goals)) throw new KeyNotFoundException(nameof(GoalsDB));
                if (wards.Find(ship => ship.Id == goals.ActiveGoal!.TargetEntityID) is { } ward)
                {
                    demand[ward] -= 1;
                    escorting++;
                    continue;
                }
            }
            else if (FleetChildDuty.BusyWithOwnWork(warship, goal))
                continue;
            free.Add(warship);
        }

        foreach (var (warship, ward) in SurveyDoctrine.ShareEscorts(demand, free, (ship, other) => GoalMemory.Avoids(ship, other.Id, now)))
        {
            escorting++;
            subGoals.Add((warship, new Goal(GoalType.Defend)
            {
                ParentGoalId = goal.Id,
                TargetEntityID = ward.Id,
                Name = "Escort " + ward.GetName(ward.FactionOwnerID),
                Recall = true,
            }));
        }
        return escorting;
    }

    /// <summary>Sends each auxiliary to the rally point once. One that is there already is left alone.</summary>
    static void HoldAtRally(Goal goal, List<Entity> support, Entity? rally, List<(Entity subordinate, Goal goal)> subGoals)
    {
        if (rally == null)
            return;
        foreach (var ship in support)
        {
            if (IsAt(ship, rally) || FleetChildDuty.WorkingThisGoal(ship, goal) || FleetChildDuty.BusyWithOwnWork(ship, goal))
                continue;
            if (ship.TryGetDataBlob<GoalsDB>(out var goals) && goals.ActiveGoal is { Type: GoalType.MoveTo } sent
                && sent.ParentGoalId == goal.Id && sent.TargetEntityID == rally.Id)
                continue;
            subGoals.Add((ship, new Goal(GoalType.MoveTo) { ParentGoalId = goal.Id, TargetEntityID = rally.Id }));
        }
    }

    /// <summary>In orbit of it, or within the range a jump point is worked from.</summary>
    internal static bool IsAt(Entity ship, Entity place)
    {
        if (ship.GetSOIParentEntity() == place)
            return true;
        return ship.TryGetDataBlob<PositionDB>(out var here) && place.TryGetDataBlob<PositionDB>(out var there)
            && here.GetDistanceTo_m(there) <= 100_000;
    }

    /// <summary>
    /// Fixed when the order starts, on <see cref="Goal.SourceEntityId"/>: the jump point or body the flagship is at, else the
    /// nearest jump point the faction knows. Null in open space with no known jump point.
    /// </summary>
    static Entity? RallyPoint(Entity fleet, Goal goal)
    {
        if (goal.SourceEntityId >= 0 && fleet.Manager.TryGetEntityById(goal.SourceEntityId, out var chosen))
            return chosen;
        var lead = CommandGate.FlagshipOf(fleet);
        if (lead == null || lead.Manager != fleet.Manager)
            lead = FleetChildDuty.Descendants(fleet).Find(ship => ship.Manager == fleet.Manager && ship.HasDataBlob<PositionDB>());
        if (lead == null || !lead.TryGetDataBlob<PositionDB>(out var here))
            return null;
        if (lead.GetSOIParentEntity() is { } place && !place.HasDataBlob<StarInfoDB>())
            return place;

        Entity? nearest = null;
        double best = double.MaxValue;
        foreach (var gate in fleet.Manager.GetAllEntitiesWithDataBlob<JumpPointDB>())
        {
            if (!gate.TryGetDataBlob<JumpPointDB>(out var jump) || !jump.IsDiscovered.Contains(fleet.FactionOwnerID)
                || !gate.TryGetDataBlob<PositionDB>(out var there))
                continue;
            double distance = here.GetDistanceTo_m(there);
            if (distance < best)
            {
                best = distance;
                nearest = gate;
            }
        }
        return nearest;
    }
}
