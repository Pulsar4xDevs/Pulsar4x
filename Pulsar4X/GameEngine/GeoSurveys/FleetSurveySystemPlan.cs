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
using Pulsar4X.People;
using Pulsar4X.Sensors;
using Pulsar4X.Weapons;

namespace Pulsar4X.GeoSurveys;

/// <summary>
/// The fleet order that surveys a system with a mixed fleet (docs/plans/fleet-survey-escort-doctrine.md). Surveyors get the
/// bodies and anomalies, warships escort the surveyors that need it most, and the rest hold at the rally point: the jump
/// point the fleet came in by, or the body it started from. An officer good at command sends warships ahead to look a body
/// over first. The Flag Officer's <see cref="OfficerDoctrine"/> and what they expect to meet (<see cref="CombatIntel"/>) decide
/// how many go out at once, how well escorted, and what an unexpected contact changes. Planned again on every wake, so it
/// only hands work to ships that have none, or that it calls off their work.
/// </summary>
public class FleetSurveySystemPlan : IGoalPlanner
{
    public GoalType Type => GoalType.SurveySystem;

    /// <summary>One planning pass: what the officer sees and wants, and what each ship ends up doing.</summary>
    sealed class Pass
    {
        public required Entity Fleet;
        public required Goal Order;
        public required SurveyForce Force;
        public required OfficerDoctrine Doctrine;
        public required ExpectedThreat Threat;
        public required DateTime Now;
        /// <summary>Hostile ships that were not here when the order was given.</summary>
        public required List<Entity> Unexpected;
        /// <summary>The hostile ships whose surroundings the officer keeps out of: all of them, or none for a bold officer.</summary>
        public required List<Entity> Avoid;
        /// <summary>By the book: nobody starts on anything new.</summary>
        public required bool Hold;
        public required Entity? Rally;
        /// <summary>The warships this order may use, the flagship last.</summary>
        public required List<Entity> Warships;

        public readonly List<Entity> Recalled = new();
        public readonly List<Entity> Surveying = new();
        /// <summary>Surveyors with nothing to do that are away from the rally point. Their escort stays with them.</summary>
        public readonly List<Entity> Waiting = new();
        public readonly List<Entity> Sweeping = new();
        public readonly List<(Entity Warship, Entity Ward)> Escorts = new();
        public readonly List<Entity> Picket = new();
        public readonly List<(Entity subordinate, Goal goal)> SubGoals = new();

        /// <summary>How much escort this officer wants for the surveyor now.</summary>
        public double Demand(Entity surveyor) => SurveyDoctrine.EscortDemand(surveyor) * SurveyDoctrine.EscortFactor(Doctrine) * (1 + Threat.Level);

        public bool Exposed(Entity surveyor) => SurveyDoctrine.WarshipsFor(Demand(surveyor)) > 0;

        public void Give(Entity ship, Goal share)
        {
            share.ParentGoalId = Order.Id;
            share.Recall = true;
            SubGoals.Add((ship, share));
        }

        /// <summary>The share of this order the ship is working on. Null when it has none, or has finished it.</summary>
        public Goal? Work(Entity ship)
            => FleetChildDuty.WorkingThisGoal(ship, Order) && ship.TryGetDataBlob<GoalsDB>(out var goals) ? goals.ActiveGoal : null;
    }

    public PlanResult Plan(Entity fleet, Goal goal, DateTime atDateTime)
    {
        if (!fleet.HasDataBlob<FleetDB>())
            return PlanResult.Fail("fleet only");
        if (!fleet.Manager.TryGetGlobalEntityById(goal.TargetEntityID, out var target))
            return PlanResult.Fail("invalid target");
        if (target.Manager != fleet.Manager)
            return PlanResult.Fail("the fleet is not in the system it was sent to survey");
        // Read once: a flagship lost half way does not call off the surveyors already out.
        bool starting = goal.Status == GoalStatus.Planning;
        if (starting && target.HasDataBlob<StarInfoDB>() && CommandSpan.Effective(fleet) < CommandSpanKind.System)
            return PlanResult.Fail(CommandGate.RefuseReach(fleet, false).Text);

        var force = SurveyDoctrine.Sort(fleet, goal);
        if (force.Surveyors.Count == 0)
            return PlanResult.Fail("no ship in the fleet can survey", FailCause.Unit);

        var officer = SurveyDoctrine.OfficerOf(fleet);
        var doctrine = OfficerDoctrine.Of(officer);
        var contacts = SurveyDoctrine.HostileContacts(fleet, atDateTime);
        goal.KnownContacts ??= contacts.ConvertAll(ship => ship.Id);
        var unexpected = contacts.FindAll(ship => !goal.KnownContacts.Contains(ship.Id));
        if (starting && doctrine.Silent)
            Emcon.Set(fleet, EmconLevel.PassiveOnly);
        else if (starting && doctrine.Active)
            Emcon.Set(fleet, EmconLevel.Active);

        var pass = new Pass
        {
            Fleet = fleet,
            Order = goal,
            Force = force,
            Doctrine = doctrine,
            Threat = CombatIntel.Expect(fleet, officer, atDateTime),
            Now = atDateTime,
            Unexpected = unexpected,
            Avoid = doctrine.Bold ? new List<Entity>() : contacts,
            Hold = unexpected.Count > 0 && doctrine.ByTheBook,
            Rally = RallyPoint(fleet, goal),
            Warships = force.Warships.FindAll(ship => !FleetChildDuty.BusyWithOwnWork(ship, goal)),
        };
        if (unexpected.Count > 0 && doctrine.Cautious && pass.Rally != null)
            pass.Recalled.AddRange(force.Surveyors.Where(ship => SurveyDoctrine.Guns(ship) == 0 && !FleetChildDuty.BusyWithOwnWork(ship, goal)));

        var command = officer == null ? 1 : CommanderSkills.Quality(officer, SkillDomain.Command);
        var nav = officer == null ? 1 : CommanderSkills.Quality(officer, SkillDomain.Nav);
        HandOutBodies(pass, Work(target, fleet), command >= SurveyDoctrine.SweepCommandQuality,
            nav >= SurveyDoctrine.ChainNavQuality ? SurveyDoctrine.ChainLength : 1, out int waiting, out int skipped);
        if (pass.Surveying.Count == 0 && waiting == 0)
            return PlanResult.Done(skipped > 0 ? ServeyBodyPlanner.SkippedText(skipped) : "nothing left to survey");

        HandOutEscorts(pass);
        HoldAtRally(pass, force.Support, false);
        HoldAtRally(pass, pass.Recalled, true);
        SurveyNotes.Report(fleet, goal, new SurveyNotes.Situation(pass.Surveying, pass.Escorts, pass.Sweeping, pass.Picket, pass.Recalled,
            pass.Unexpected, pass.SubGoals, pass.Rally, pass.Hold, doctrine, pass.Threat), atDateTime);

        string message = $"{pass.Surveying.Count} surveying, {pass.Escorts.Count} escorting";
        if (pass.Sweeping.Count > 0)
            message += $", {pass.Sweeping.Count} sweeping ahead";
        if (pass.Picket.Count > 0)
            message += $", {pass.Picket.Count} guarding {pass.Rally!.GetName(fleet.FactionOwnerID)}";
        if (pass.Hold)
            message += ". Holding: unexpected contact";
        else if (pass.Recalled.Count > 0)
            message += ". Surveyors called back: unexpected contact";
        return PlanResult.Continue(pass.SubGoals).WithMessage(message)
            .WithRoute(new PlannedRoute { SourceEntityId = pass.Rally?.Id ?? -1 });
    }

    /// <summary>
    /// Gives each free surveyor the nearest body or anomaly it can work, closest pair first. A body with a contact near it
    /// waits, and so does one that is still to be swept unless the surveyor looks after itself. <paramref name="waiting"/> is the
    /// work left that a surveyor can still do, <paramref name="skipped"/> what every able ship has failed at.
    /// </summary>
    static void HandOutBodies(Pass pass, List<Entity> work, bool sweeps, int chain, out int waiting, out int skipped)
    {
        var goal = pass.Order;
        var claimed = new HashSet<int>();
        var free = new List<Entity>();
        var withdrawn = new List<Entity>();
        foreach (var ship in pass.Force.Surveyors)
        {
            if (pass.Recalled.Contains(ship))
                continue;
            if (pass.Work(ship) is { } share)
            {
                // Still on its way back from a recall: it takes a body when it gets there.
                if (share.Type == GoalType.MoveTo)
                    continue;
                // An independent officer moves a ship off a body that a contact has come near.
                if (pass.Doctrine.Independent && work.Find(body => body.Id == share.TargetEntityID) is { } at
                    && SurveyDoctrine.IsNear(at, pass.Avoid, SurveyDoctrine.KeepClear_m))
                {
                    withdrawn.Add(ship);
                    free.Add(ship);
                    continue;
                }
                claimed.Add(share.TargetEntityID);
                pass.Surveying.Add(ship);
            }
            else if (!FleetChildDuty.BusyWithOwnWork(ship, goal))
                free.Add(ship);
        }

        bool Skips(Entity ship, Entity body)
            => (goal.FailedAt != null && goal.FailedAt.TryGetValue(body.Id, out var failed) && failed.Contains(ship.Id))
                || GoalMemory.Avoids(ship, body.Id, pass.Now);

        var able = new Dictionary<Entity, List<Entity>>();
        waiting = 0;
        skipped = 0;
        foreach (var body in work)
        {
            if (claimed.Contains(body.Id))
                continue;
            var ships = pass.Force.Surveyors.FindAll(ship => WorkFor(ship, body) != null);
            if (ships.Count == 0)
                continue;
            ships.RemoveAll(ship => Skips(ship, body));
            if (ships.Count == 0)
                skipped++;
            else if (SurveyDoctrine.IsNear(body, pass.Avoid, SurveyDoctrine.KeepClear_m))
                waiting++;
            else
                able[body] = ships;
        }

        var unswept = SendSweeps(pass, able, sweeps, chain);

        var pairs = new List<(Entity ship, Entity body, double distance)>();
        foreach (var (body, ships) in able)
        {
            if (!body.TryGetDataBlob<PositionDB>(out var there)) throw new KeyNotFoundException(nameof(PositionDB));
            foreach (var ship in ships)
            {
                if (!free.Contains(ship) || (unswept.Contains(body) && pass.Exposed(ship)))
                    continue;
                if (!ship.TryGetDataBlob<PositionDB>(out var here)) throw new KeyNotFoundException(nameof(PositionDB));
                pairs.Add((ship, body, here.GetDistanceTo_m(there)));
            }
        }
        foreach (var (ship, body, _) in pairs.OrderBy(p => p.distance).ThenBy(p => p.ship.Id).ThenBy(p => p.body.Id))
        {
            if (!able.ContainsKey(body) || !free.Contains(ship) || !MaySend(pass, ship))
                continue;
            free.Remove(ship);
            able.Remove(body);
            pass.Surveying.Add(ship);
            pass.Give(ship, new Goal(WorkFor(ship, body)!.Value) { TargetEntityID = body.Id });
        }
        waiting += able.Count;

        // Moved off its body with nowhere else to go.
        foreach (var ship in withdrawn)
        {
            if (free.Remove(ship))
                pass.Recalled.Add(ship);
        }
        pass.Waiting.AddRange(free.Where(ship => pass.Rally == null || !IsAt(ship, pass.Rally)));
    }

    /// <summary>
    /// Nobody goes while the officer holds. A cautious officer sends only as many as the warships can escort in full, and
    /// always one.
    /// </summary>
    static bool MaySend(Pass pass, Entity ship)
    {
        if (pass.Hold)
            return false;
        int cover = pass.Warships.Count - pass.Sweeping.Count;
        int wanted = SurveyDoctrine.WarshipsFor(pass.Demand(ship));
        int used = pass.Surveying.Sum(other => SurveyDoctrine.WarshipsFor(pass.Demand(other)));
        return !pass.Doctrine.Cautious || cover == 0 || wanted == 0 || used == 0 || used + wanted <= cover;
    }

    /// <summary>
    /// Sends one warship ahead, or two when the officer is cautious or expects trouble, to look over the bodies an exposed
    /// surveyor would go to. One warship is always kept back as an escort. Returns the bodies that are still to be swept.
    /// </summary>
    static HashSet<Entity> SendSweeps(Pass pass, Dictionary<Entity, List<Entity>> able, bool sweeps, int chain)
    {
        var unswept = new HashSet<Entity>();
        var patrolling = pass.Warships.FindAll(ship => pass.Work(ship)?.Type == GoalType.Scout);
        pass.Sweeping.AddRange(patrolling);
        int patrol = pass.Doctrine.Cautious || pass.Threat.Level >= CombatIntel.Worrying ? 2 : 1;
        if (!sweeps || pass.Warships.Count <= patrol)
        {
            // Too few warships to start one. What a patrol is already on its way to is still worth waiting for.
            foreach (var ship in patrolling)
            {
                var share = pass.Work(ship)!;
                unswept.UnionWith(able.Keys.Where(body => body.Id == share.TargetEntityID || share.SweepRoute?.Contains(body.Id) == true));
            }
            unswept.RemoveWhere(body => pass.Order.Swept?.Contains(body.Id) == true);
            return unswept;
        }

        foreach (var (body, ships) in able)
        {
            if (pass.Order.Swept?.Contains(body.Id) != true && ships.Exists(pass.Exposed)
                && pass.Warships.Exists(ship => !GoalMemory.Avoids(ship, body.Id, pass.Now)))
                unswept.Add(body);
        }
        if (patrolling.Count > 0 || unswept.Count == 0 || pass.Hold || pass.Recalled.Count > 0)
            return unswept;

        // A warship that is out with a surveyor goes only when there is no other.
        bool Escorting(Entity ship) => pass.Work(ship) is { Type: GoalType.Defend } share && pass.Surveying.Exists(ward => ward.Id == share.TargetEntityID);
        foreach (var ship in pass.Warships.OrderBy(ship => Escorting(ship)).Take(patrol))
        {
            var route = Route(ship, unswept.Where(body => !GoalMemory.Avoids(ship, body.Id, pass.Now)).ToList(), chain);
            if (route.Count == 0)
                continue;
            pass.Sweeping.Add(ship);
            pass.Give(ship, new Goal(GoalType.Scout) { TargetEntityID = route[0], SweepRoute = route.Skip(1).ToList() });
        }
        return unswept;
    }

    /// <summary>The nearest body, then the nearest to that, and so on.</summary>
    static List<int> Route(Entity ship, List<Entity> bodies, int length)
    {
        var route = new List<int>();
        var from = ship;
        while (route.Count < length && bodies.Count > 0)
        {
            if (!from.TryGetDataBlob<PositionDB>(out var here)) throw new KeyNotFoundException(nameof(PositionDB));
            from = bodies.OrderBy(body => body.TryGetDataBlob<PositionDB>(out var there) ? here.GetDistanceTo_m(there) : double.MaxValue)
                .ThenBy(body => body.Id).First();
            bodies.Remove(from);
            route.Add(from.Id);
        }
        return route;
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
    /// the demand is highest, the ones with point defence first when missiles are expected. Whoever is left guards the rally
    /// point.
    /// </summary>
    static void HandOutEscorts(Pass pass)
    {
        var wards = pass.Surveying.Concat(pass.Recalled).Concat(pass.Waiting).ToList();
        var demand = wards.ToDictionary(ship => ship, pass.Demand);
        var free = new List<Entity>();
        foreach (var warship in pass.Warships)
        {
            if (pass.Sweeping.Contains(warship))
                continue;
            if (pass.Work(warship) is { } share && wards.Find(ship => ship.Id == share.TargetEntityID) is { } ward)
            {
                demand[ward] -= 1;
                pass.Escorts.Add((warship, ward));
            }
            else
                free.Add(warship);
        }
        if (pass.Threat.Missiles)
            free = free.OrderByDescending(ship => ship.HasDataBlob<PointDefenceDB>()).ToList();

        foreach (var (warship, ward) in SurveyDoctrine.ShareEscorts(demand, free, (ship, other) => GoalMemory.Avoids(ship, other.Id, pass.Now)))
        {
            free.Remove(warship);
            pass.Escorts.Add((warship, ward));
            pass.Give(warship, new Goal(GoalType.Defend) { TargetEntityID = ward.Id, Name = "Escort " + ward.GetName(ward.FactionOwnerID) });
        }

        if (pass.Rally is not { } rally)
            return;
        foreach (var warship in free)
        {
            if (GoalMemory.Avoids(warship, rally.Id, pass.Now))
                continue;
            pass.Picket.Add(warship);
            if (pass.Work(warship) is not { Type: GoalType.Defend } share || share.TargetEntityID != rally.Id)
                pass.Give(warship, new Goal(GoalType.Defend) { TargetEntityID = rally.Id, Name = "Guard " + rally.GetName(warship.FactionOwnerID) });
        }
    }

    /// <summary>
    /// Sends each ship to the rally point once. One that is there already is left alone, and one at work too unless this is a
    /// <paramref name="recall"/>.
    /// </summary>
    static void HoldAtRally(Pass pass, List<Entity> ships, bool recall)
    {
        if (pass.Rally is not { } rally)
            return;
        foreach (var ship in ships)
        {
            bool working = pass.Work(ship) != null;
            if (working ? !recall : IsAt(ship, rally) || FleetChildDuty.BusyWithOwnWork(ship, pass.Order))
                continue;
            if (ship.TryGetDataBlob<GoalsDB>(out var goals) && goals.ActiveGoal is { Type: GoalType.MoveTo } sent
                && sent.ParentGoalId == pass.Order.Id && sent.TargetEntityID == rally.Id)
                continue;
            pass.Give(ship, new Goal(GoalType.MoveTo) { TargetEntityID = rally.Id });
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

    // ------------------------------------------------------------------ wake

    /// <summary>A new hostile contact, or a ship lit up: the faction's fleets surveying this system plan again now, not at their next routine look.</summary>
    internal static void WakeFleets(EntityManager manager, int factionId)
    {
        foreach (var fleet in manager.GetAllEntitiesWithDataBlob<FleetDB>())
        {
            if (fleet.FactionOwnerID == factionId && fleet.TryGetDataBlob<GoalsDB>(out var goals)
                && goals.ActiveGoal is { Type: GoalType.SurveySystem, Status: GoalStatus.Active, PlayerCancelled: false })
                Wake(fleet);
        }
    }

    internal static void Wake(Entity fleet)
        => AgentProcessor.ScheduleAgent(fleet, fleet.Manager.ManagerSubpulses.NextSafeInterruptTime + TimeSpan.FromMinutes(1));
}
