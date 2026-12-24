using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;

namespace Pulsar4X.GeoSurveys;

public class ServeyBodyPlanner : IGoalPlanner
{
    public GoalType Type => GoalType.ServeyBodies;

    /// <summary>0.2 AU. Asteroids this close to the one the fleet was sent to.</summary>
    internal const double AsteroidSurveyRadius_m = 0.2 * SbdbSmallBodyImporter.AuInKm * 1000.0;

    /// <summary>0.5 AU. The same neighborhood when the fleet has a tanker that can move.</summary>
    internal const double AsteroidSurveyRadiusWithTanker_m = 0.5 * SbdbSmallBodyImporter.AuInKm * 1000.0;

    public PlanResult Plan(Entity managedEntity, Goal goal, DateTime atDateTime)
    {
        if (managedEntity.HasDataBlob<FleetDB>())
            return PlanSubGoals(managedEntity, goal);
        if (managedEntity.HasDataBlob<ShipInfoDB>())
            return PlanActions(managedEntity, goal);

        return PlanResult.Fail("Non supported entity");
    }

    /// <summary>
    /// The nearest body a captain could survey, inside <see cref="AsteroidSurveyRadius_m"/>, the neighborhood a survey fleet
    /// works. A body another of our ships is on is left to it.
    /// </summary>
    public bool TryOffer(Entity unit, DateTime at, out GoalOffer offer)
    {
        offer = default;
        if (!unit.HasOrChildHasAbility<GeoSurveyAbilityDB>() || !unit.TryGetDataBlob<PositionDB>(out var here))
            return false;

        int tier = GeoSurveyLevels.ShipSurveyTier(unit);
        var taken = new HashSet<int>();
        foreach (var ship in unit.Manager.GetAllEntitiesWithDataBlob<GoalsDB>())
        {
            if (ship.FactionOwnerID == unit.FactionOwnerID && ship.Id != unit.Id
                && ship.TryGetDataBlob<GoalsDB>(out var goals) && goals.ActiveGoal is { Type: GoalType.ServeyBodies } theirs
                && theirs.Status is not (GoalStatus.Completed or GoalStatus.Failed))
                taken.Add(theirs.TargetEntityID);
        }

        var near = new List<(Entity body, double distance)>();
        foreach (var body in unit.Manager.GetAllEntitiesWithDataBlob<GeoSurveyableDB>())
        {
            if (taken.Contains(body.Id) || !CanScan(body, unit.FactionOwnerID, tier) || !body.TryGetDataBlob<PositionDB>(out var pos))
                continue;
            double distance = pos.GetDistanceTo_m(here);
            if (distance <= AsteroidSurveyRadius_m && !GoalMemory.Avoids(unit, body.Id, at))
                near.Add((body, distance));
        }
        near.Sort((a, b) => a.distance != b.distance ? a.distance.CompareTo(b.distance) : a.body.Id.CompareTo(b.body.Id));
        for (int i = 0; i < near.Count && i < OwnWork.MaxCandidates; i++)
        {
            if (OwnWork.TryPrice(unit, new Goal(Type) { TargetEntityID = near[i].body.Id }, at, out offer))
                return true;
        }
        return false;
    }

    public PlanResult PlanActions(Entity ship, Goal goal)
    {
        PlanResult plan =PlanResult.Fail("unknown fail");

        if (!ship.HasOrChildHasAbility<GeoSurveyAbilityDB>())
        {
            plan = HasPassiveSensor(ship) ? PlanSensorPass(ship, goal) : PlanResult.Fail("no geo-survey capability", FailCause.Unit);
        }
        else if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueue))
        {
            plan = PlanResult.Fail("no action queue", FailCause.Unit);
        }
        else if (!ship.Manager.TryGetGlobalEntityById(goal.TargetEntityID, out var targetEntity) ||
                 !targetEntity.TryGetDataBlob<GeoSurveyableDB>(out var surveyable))
        {
            plan = PlanResult.Fail("Not a valid target");
        }
        else if (!surveyable.NeedsSurvey(ship.FactionOwnerID, GeoSurveyLevels.ShipSurveyTier(ship)))
        {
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
                moveActions.Add(new GeoSurveyOrder(ship, targetEntity));
                plan = PlanResult.Continue(moveActions);
            }
            else
            {
                plan = PlanResult.Fail(moveReason, FailCause.Unreachable);
            }
        }

        return plan;
    }

    /// <summary>A ship with a passive sensor (not a solar array): it can make the first scan of a body (<see cref="Pulsar4X.Sensors.PlanetScan"/>).</summary>
    internal static bool HasPassiveSensor(Entity ship)
    {
        if (!ship.TryGetDataBlob<Pulsar4X.Sensors.SensorAbilityDB>(out var sensors))
            return false;
        foreach (var receiver in sensors.InstanceAtributes)
            if (!receiver.IsEnergyGen)
                return true;
        return false;
    }

    /// <summary>
    /// The first scan of a body by a ship with no geo-survey scanner (docs/plans/sensor-rework.md): fly to the body and
    /// let its passive sensors resolve the disc (<see cref="Pulsar4X.Sensors.PlanetScan.GateElements"/>) on their next
    /// scans. Done once the faction may found a colony there; fails if the ship arrives and still cannot resolve it.
    /// </summary>
    PlanResult PlanSensorPass(Entity ship, Goal goal)
    {
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueue))
            return PlanResult.Fail("no action queue", FailCause.Unit);
        if (!ship.Manager.TryGetGlobalEntityById(goal.TargetEntityID, out var body) || !body.HasDataBlob<GeoSurveyableDB>())
            return PlanResult.Fail("Not a valid target");
        if (GeoSurveyLevels.CanFoundColony(body, ship.FactionOwnerID))
            return PlanResult.Done();

        var actionsForGoal = actionQueue.ActionsFor(goal);
        if (actionsForGoal.Count > 0)
        {
            if (actionsForGoal.Exists(a => a.Status == ActionStatus.Failed))
                return PlanResult.Fail("the move for a sensor pass failed");
            if (!actionsForGoal.TrueForAll(a => a.Status == ActionStatus.Succeeded))
                return PlanResult.Continue(new List<EntityAction>());
            // Arrived: the scan runs on the sensors' own schedule. Wait while the body is inside the gate range.
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!body.TryGetDataBlob<PositionDB>(out var bodyPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            double range = positionDB.GetDistanceTo_m(bodyPositionDB);
            double gate = 0;
            if (!ship.TryGetDataBlob<Pulsar4X.Sensors.SensorAbilityDB>(out var sensorAbilityDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Sensors.SensorAbilityDB));
            foreach (var receiver in sensorAbilityDB.InstanceAtributes)
                if (!receiver.IsEnergyGen)
                    gate = Math.Max(gate, Pulsar4X.Sensors.PlanetScan.GateRange_m(receiver, body));
            return range <= gate
                ? PlanResult.Continue(new List<EntityAction>())
                : PlanResult.Fail("its sensors cannot resolve the body from here");
        }
        if (MoveRefuelStop.TryPlan(ship, body, goal, ship.StarSysDateTime, out var refuel))
            return refuel;
        if (MovePlanner.TryBuildMoveActions(ship, body, out var moveActions, out var moveReason, goal))
            return PlanResult.Continue(moveActions);
        return PlanResult.Fail(moveReason, FailCause.Unreachable);
    }

    /// <summary>
    /// Hand each capable free ship a different unfinished surveyable body.
    /// A planet or moon: the targeted body first, then moons inner-to-outer.
    /// An asteroid: that rock, then other asteroids within
    /// <see cref="AsteroidSurveyRadius_m"/> (or <see cref="AsteroidSurveyRadiusWithTanker_m"/>
    /// when a tanker can move), nearest first. Command span does not clip that sphere.
    /// Closest free ship whose own scanners can still progress the body takes the current POI
    /// (a Surface Surveyor is never sent to a body that only needs a Crust Surveyor).
    /// A flagged fleet tanker is sent to orbit the parent (<see cref="GoalType.MoveTo"/>).
    /// Does not mutate <paramref name="goal"/> — agent applies the returned status.
    /// Re-entrant: skips ships already working this parent goal; skips POIs already assigned.
    /// A body a ship could not reach goes to another ship. One no ship can reach is skipped and counted in the message.
    /// The body the player named is always tried, whatever the ships remember.
    /// </summary>
    public PlanResult PlanSubGoals(Entity fleet, Goal goal)
    {
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB))
            return PlanResult.Fail("We have no subordinates to manage");

        if (!fleet.Manager.TryGetGlobalEntityById(goal.TargetEntityID, out var targetEntity))
            return PlanResult.Fail("invalid target");

        TryGetFleetTanker(fleetDB, out var tanker);
        var pointsOfInterest = IsAsteroid(targetEntity)
            ? CollectAsteroidNeighborhood(targetEntity, AsteroidRadiusFor(tanker), fleet.FactionOwnerID, GeoSurveyLevels.ShipSurveyTier(fleet))
            : CollectSurveyPois(targetEntity, CommandSpan.Effective(fleet), fleet.FactionOwnerID, GeoSurveyLevels.ShipSurveyTier(fleet));

        var claimedPoiIds = new HashSet<int>();
        var surveyors = new List<Entity>();
        var freeShips = new List<Entity>();
        bool tankerInFlight = false;

        foreach (var subunit in fleetDB.Children)
        {
            if (tanker != null && subunit.Id == tanker.Id)
            {
                tankerInFlight = TankerAlreadyTasked(subunit, goal, targetEntity.Id)
                                 && HasOpenSubgoal(subunit, goal);
                continue;
            }

            if (!subunit.HasOrChildHasAbility<GeoSurveyAbilityDB>())
                continue;
            if (!MovePlanner.CanMove(subunit, out _))
                continue;
            // An automated ship follows hand-downs from a Flag Bridge only (docs/plans/bridge-levels-review.md).
            if (!CommandGate.FollowsFleet(subunit, fleet))
                continue;
            // The ship itself is the problem. Its failed goal stays for the agent's rollup to see.
            if (subunit.TryGetDataBlob<GoalsDB>(out var held) && held.ActiveGoal is { Status: GoalStatus.Failed, FailCause: FailCause.Unit } failed
                && failed.ParentGoalId == goal.Id)
                continue;
            surveyors.Add(subunit);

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

        bool Skips(Entity ship, Entity poi)
            => (goal.FailedAt != null && goal.FailedAt.TryGetValue(poi.Id, out var failedShips) && failedShips.Contains(ship.Id))
                || (poi.Id != targetEntity.Id && GoalMemory.Avoids(ship, poi.Id, fleet.StarSysDateTime));

        var remaining = new List<Entity>();
        int skipped = 0;
        foreach (var poi in pointsOfInterest)
        {
            if (claimedPoiIds.Contains(poi.Id))
                continue;
            var able = surveyors.FindAll(ship => CanScan(poi, ship.FactionOwnerID, GeoSurveyLevels.ShipSurveyTier(ship)));
            if (able.Count > 0 && able.TrueForAll(ship => Skips(ship, poi)))
                skipped++;
            else
                remaining.Add(poi);
        }

        var subGoals = new List<(Entity subordinate, Goal goal)>();

        foreach (var poi in remaining)
        {
            if (freeShips.Count == 0)
                break;

            Entity? bestShip = null;
            double bestDist = double.MaxValue;
            foreach (var ship in freeShips)
            {
                if (!CanScan(poi, ship.FactionOwnerID, GeoSurveyLevels.ShipSurveyTier(ship)) || Skips(ship, poi))
                    continue;
                if (!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                if (!poi.TryGetDataBlob<PositionDB>(out var poiPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                double d = shipPositionDB
                    .GetDistanceTo_m(poiPositionDB);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestShip = ship;
                }
            }

            if (bestShip == null)
                continue;

            freeShips.Remove(bestShip);
            subGoals.Add((bestShip, new Goal(GoalType.ServeyBodies)
            {
                ParentGoalId = goal.Id,
                TargetEntityID = poi.Id,
            }));
        }

        // The sun is only the root of a system-wide order. Do not park the tanker on it.
        if (tanker != null
            && !IsStar(targetEntity)
            && !TankerAlreadyTasked(tanker, goal, targetEntity.Id)
            && !FleetChildDuty.BusyWithOwnWork(tanker, goal)
            && MovePlanner.CanMove(tanker, out _))
        {
            subGoals.Add((tanker, new Goal(GoalType.MoveTo)
            {
                ParentGoalId = goal.Id,
                TargetEntityID = targetEntity.Id,
            }));
        }

        if (subGoals.Count > 0)
            return PlanResult.Continue(subGoals);

        if (claimedPoiIds.Count > 0 || tankerInFlight || remaining.Count > 0)
            return PlanResult.Continue(new List<(Entity subordinate, Goal goal)>());

        if (skipped > 0)
            return PlanResult.Done(SkippedText(skipped));
        return PlanResult.Done(pointsOfInterest.Count == 0
            ? "nothing left to survey"
            : "all bodies already assigned or complete");
    }

    const string SkippedMark = " skipped: could not reach ";

    internal static string SkippedText(int bodies)
        => bodies == 1 ? "1 body" + SkippedMark + "it" : bodies + " bodies" + SkippedMark + "them";

    /// <summary>The finished survey left bodies out, and its message says how many.</summary>
    internal static bool SaysSkipped(Goal goal) => goal.Message.Contains(SkippedMark, StringComparison.Ordinal);

    static bool TryGetFleetTanker(FleetDB fleetDB, out Entity tanker)
    {
        tanker = null!;
        foreach (var child in fleetDB.Children)
        {
            if (!child.TryGetDataBlob<ShipInfoDB>(out var info) || !info.Tanker)
                continue;
            tanker = child;
            return true;
        }
        return false;
    }

    static bool HasOpenSubgoal(Entity unit, Goal parent)
    {
        return unit.TryGetDataBlob<GoalsDB>(out var goals)
               && goals.ActiveGoal != null
               && goals.ActiveGoal.ParentGoalId == parent.Id
               && goals.ActiveGoal.Status is not (GoalStatus.Completed or GoalStatus.Failed);
    }

    /// <summary>
    /// Already sent to the parent (in flight or arrived). Do not re-issue MoveTo.
    /// </summary>
    static bool TankerAlreadyTasked(Entity tanker, Goal parent, int parentBodyId)
    {
        if (!tanker.TryGetDataBlob<GoalsDB>(out var goals) || goals.ActiveGoal == null)
            return false;
        var active = goals.ActiveGoal;
        if (active.ParentGoalId != parent.Id)
            return false;
        return active.Type == GoalType.MoveTo && active.TargetEntityID == parentBodyId;
    }

    static bool IsAsteroid(Entity entity)
    {
        return entity.TryGetDataBlob<SystemBodyInfoDB>(out var info)
               && info.BodyType == BodyType.Asteroid;
    }

    static bool IsStar(Entity entity) => entity.HasDataBlob<StarInfoDB>();

    static double AsteroidRadiusFor(Entity? tanker)
    {
        if (tanker != null && MovePlanner.CanMove(tanker, out _))
            return AsteroidSurveyRadiusWithTanker_m;
        return AsteroidSurveyRadius_m;
    }

    /// <summary>
    /// The anchor first, then other unfinished asteroids in its system whose
    /// current distance from the anchor is within <paramref name="radius_m"/>.
    /// </summary>
    static List<Entity> CollectAsteroidNeighborhood(Entity anchor, double radius_m, int factionId, int tier)
    {
        var found = new List<(Entity body, double distance_m)>();
        if (anchor.Manager == null || !anchor.TryGetDataBlob<PositionDB>(out var anchorPos))
        {
            if (CanScan(anchor, factionId, tier))
                return new List<Entity> { anchor };
            return new List<Entity>();
        }

        foreach (var entity in anchor.Manager.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>())
        {
            if (!IsAsteroid(entity) || !CanScan(entity, factionId, tier))
                continue;
            if (!entity.TryGetDataBlob<PositionDB>(out var pos))
                continue;

            double distance = entity.Id == anchor.Id ? -1 : pos.GetDistanceTo_m(anchorPos);
            if (distance > radius_m)
                continue;
            found.Add((entity, distance));
        }

        found.Sort((a, b) => a.distance_m.CompareTo(b.distance_m));
        var ordered = new List<Entity>(found.Count);
        foreach (var item in found)
            ordered.Add(item.body);
        return ordered;
    }

    /// <summary>
    /// Target body first if still surveyable, then descendant extras allowed by
    /// command span (Well: direct moons inner-to-outer; System: all descendants).
    /// Parents and siblings of the target are never included.
    /// </summary>
    static List<Entity> CollectSurveyPois(Entity targetEntity, CommandSpanKind span, int factionId, int tier)
    {
        var expanded = CommandSpan.Expand(targetEntity, span, e => CanScan(e, factionId, tier));
        var extras = new List<Entity>();
        Entity target = null!;
        bool hasTarget = false;
        foreach (var e in expanded)
        {
            if (e.Id == targetEntity.Id)
            {
                target = e;
                hasTarget = true;
            }
            else
            {
                extras.Add(e);
            }
        }

        if (extras.Count > 1)
        {
            extras.Sort((a, b) => SemiMajorOrDistance_m(a, targetEntity)
                .CompareTo(SemiMajorOrDistance_m(b, targetEntity)));
        }

        var pointsOfInterest = new List<Entity>(extras.Count + (hasTarget ? 1 : 0));
        if (hasTarget)
            pointsOfInterest.Add(target);
        foreach (var extra in extras)
            pointsOfInterest.Add(extra);
        return pointsOfInterest;
    }

    static double SemiMajorOrDistance_m(Entity body, Entity parent)
    {
        if (body.TryGetDataBlob<OrbitDB>(out var orbit) && orbit.Parent == parent)
            return orbit.SemiMajorAxis;
        if (body.TryGetDataBlob<PositionDB>(out var bodyPos)
            && parent.TryGetDataBlob<PositionDB>(out var parentPos))
            return bodyPos.GetDistanceTo_m(parentPos);
        return double.MaxValue;
    }

    internal static bool CanScan(Entity targetEntity, int factionID, int tier)
    {
        if (IsStar(targetEntity))
            return false;
        if (targetEntity.TryGetDataBlob<GeoSurveyableDB>(out var surveyable))
        {
            if (surveyable.NeedsSurvey(factionID, tier))
                return true;
        }
        return false;
    }
}
