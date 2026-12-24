using System;
using System.Collections.Generic;
using System.Globalization;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace GameEngine.Engine.Orders;

/// <summary>Why a plan failed, beside the message the player reads. Tells the memory what to hold it against.</summary>
public enum FailCause
{
    /// <summary>Not tagged. Counts against the goal's target.</summary>
    Other,

    /// <summary>The unit itself is the problem (no scanner, no berths). Not held against the target.</summary>
    Unit,

    /// <summary>No route, or not enough Δv.</summary>
    Unreachable,

    /// <summary>The depot had no fuel, or the source no goods.</summary>
    Dry,

    /// <summary>The listing is gone, or trade was refused.</summary>
    RouteClosed,
}

/// <summary>
/// What ships and fleets remember about their goals: written once when a goal ends, read when a unit chooses its next
/// target. A target the player names is always tried.
/// </summary>
static class GoalMemory
{
    const double GoodRouteWeight = 0.25;
    const double DangerWeight = 0.8;
    const double WorstFactor = 0.2;

    // ------------------------------------------------------------------ write

    /// <summary>The one write point for a finished goal. Called by the agent, once per goal.</summary>
    public static void NoteOutcome(Entity unit, Goal goal, DateTime at)
    {
        if (goal.PlayerCancelled || !(unit.HasDataBlob<ShipInfoDB>() || unit.HasDataBlob<FleetDB>()))
            return;
        if (!unit.TryGetDataBlob<GoalsDB>(out var goals))
            return;

        if (goal.Status == GoalStatus.Completed)
        {
            NoteSuccess(goals, goal, at);
            if (IssuingFleet(unit, goal) is { } fleetGoals)
                NoteRouteSuccess(fleetGoals, goal, at);
        }
        else if (goal.Status == GoalStatus.Failed)
        {
            var entry = NoteFailure(goals, goal, at);
            if (unit.HasDataBlob<ShipInfoDB>() && CaptainReports.Reports(unit))
                ReportFailure(unit, goal, entry, at);
            if (IssuingFleet(unit, goal) is not { } fleetGoals)
                return;
            if (goal.FailCause is FailCause.Dry or FailCause.RouteClosed)
                NoteFailure(fleetGoals, goal, at);
            if (goal.Type is GoalType.ServeyBodies or GoalType.ScanAnomalies && goal.FailCause != FailCause.Unit
                && fleetGoals.ActiveGoal is { Type: GoalType.ServeyBodies or GoalType.SurveySystem } order && order.Id == goal.ParentGoalId)
            {
                order.FailedAt ??= new Dictionary<int, List<int>>();
                if (!order.FailedAt.TryGetValue(goal.TargetEntityID, out var ships))
                    order.FailedAt[goal.TargetEntityID] = ships = new List<int>();
                if (!ships.Contains(unit.Id))
                    ships.Add(unit.Id);
            }
        }
    }

    static void NoteSuccess(GoalsDB goals, Goal goal, DateTime at)
    {
        if (goal.Type is GoalType.RefuelAt or GoalType.BuyFuel)
            NoteRefuelled(goals);

        if (goals.Memory != null && goal.TargetEntityID >= 0)
        {
            goals.Memory.Forget(MemoryKind.Unreachable, goal.TargetEntityID);
            goals.Memory.Forget(MemoryKind.Failed, goal.TargetEntityID);
            goals.Memory.Forget(MemoryKind.Dry, goal.TargetEntityID, text: goal.CargoId);
        }
        NoteRouteSuccess(goals, goal, at);
    }

    /// <summary>More fuel changes what the ship can reach.</summary>
    public static void NoteRefuelled(GoalsDB goals)
        => goals.Memory?.ForgetAll(MemoryKind.Unreachable);

    static void NoteRouteSuccess(GoalsDB goals, Goal goal, DateTime at)
    {
        // A share that closed before it loaded also completes. Only a delivered one says the route is good.
        if (!MarketRun.HasRoute(goal) || goal.Message != MarketRun.ShareDelivered)
            return;
        if (goals.Memory != null)
        {
            goals.Memory.Forget(MemoryKind.Dry, goal.SourceEntityId, text: goal.CargoId);
            foreach (var kind in RouteBlocks)
                goals.Memory.Forget(kind, goal.SourceEntityId, goal.DestEntityId, goal.CargoId);
        }
        goals.Remember(MemoryKind.GoodRoute, at, goal.SourceEntityId, goal.DestEntityId, goal.CargoId);
    }

    static readonly MemoryKind[] RouteBlocks = { MemoryKind.Unreachable, MemoryKind.Failed, MemoryKind.RouteClosed };

    /// <summary>The captain speaks up at the third failure in one place, and when a given order lacks fuel that is nowhere to be had.</summary>
    static void ReportFailure(Entity ship, Goal goal, MemoryEntry? entry, DateTime at)
    {
        if (entry is { Times: 3 } && NameOf(ship, entry) is { } where)
            CommsBriefings.KeepsFailing(ship, entry, where, goal.Message, at);
        else if (!goal.SelfChosen && MovePlanner.DeltaVFrom(goal.Message) > 0)
            CommsBriefings.LacksFuel(ship, goal.Message, at);
    }

    /// <summary>The entry it wrote, or null when the failure is not held against a target.</summary>
    static MemoryEntry? NoteFailure(GoalsDB goals, Goal goal, DateTime at)
    {
        if (goal.FailCause == FailCause.Unit)
            return null;

        bool route = MarketRun.HasRoute(goal);
        if (goal.FailCause == FailCause.Dry)
        {
            int depot = route ? goal.SourceEntityId : goal.TargetEntityID;
            return depot >= 0 ? goals.Remember(MemoryKind.Dry, at, depot, text: goal.CargoId) : null;
        }

        var kind = goal.FailCause switch
        {
            FailCause.Unreachable => MemoryKind.Unreachable,
            FailCause.RouteClosed => MemoryKind.RouteClosed,
            _ => MemoryKind.Failed,
        };
        if (route)
            return goals.Remember(kind, at, goal.SourceEntityId, goal.DestEntityId, goal.CargoId);
        return goal.TargetEntityID >= 0 ? goals.Remember(kind, at, goal.TargetEntityID) : null;
    }

    /// <summary>The fleet that handed this goal down, when it is in the same system: it learns the facts about the world too.</summary>
    static GoalsDB? IssuingFleet(Entity unit, Goal goal)
    {
        if (goal.IssuerEntityId < 0 || unit.Manager == null
            || !unit.Manager.TryGetEntityById(goal.IssuerEntityId, out var fleet)
            || !fleet.HasDataBlob<FleetDB>())
            return null;
        return fleet.TryGetDataBlob<GoalsDB>(out var goals) ? goals : null;
    }

    /// <summary>
    /// A ship under orders took a hit near a body. The star is skipped, or one skirmish would mark the whole system.
    /// Hits on one day are one skirmish.
    /// </summary>
    public static void NoteDanger(Entity ship, DateTime at)
    {
        if (ship is not { IsValid: true } || !ship.TryGetDataBlob<GoalsDB>(out var goals))
            return;
        var body = ship.GetSOIParentEntity();
        if (body == null || body.HasDataBlob<StarInfoDB>())
            return;
        if (goals.Memory?.Find(MemoryKind.Danger, body.Id) is { } entry && (at - entry.At).TotalDays < 1)
            return;
        goals.Remember(MemoryKind.Danger, at, body.Id);
    }

    // ------------------------------------------------------------------ read

    /// <summary>The entry leaves a target or a route out for now.</summary>
    public static bool Blocks(MemoryEntry entry, DateTime now)
        => entry.Kind is MemoryKind.Unreachable or MemoryKind.Failed or MemoryKind.Dry or MemoryKind.RouteClosed
            && MemoryBook.StrengthOf(entry, now) >= MemoryBook.BlockStrength;

    static MemoryBook? BookOf(Entity unit)
        => unit.TryGetDataBlob<GoalsDB>(out var goals) ? goals.Memory : null;

    /// <summary>This ship could not reach the target, or failed there, too recently to choose it again.</summary>
    public static bool Avoids(Entity ship, int targetId, DateTime now)
        => BlockingEntry(ship, targetId, now) != null;

    /// <summary>The entry that makes the ship avoid a target, the stronger of the two kinds. Null when it is free to go.</summary>
    public static MemoryEntry? BlockingEntry(Entity ship, int targetId, DateTime now)
    {
        if (BookOf(ship) is not { } book)
            return null;
        MemoryEntry? best = null;
        foreach (var kind in new[] { MemoryKind.Unreachable, MemoryKind.Failed })
        {
            if (book.Find(kind, targetId) is not { } entry || MemoryBook.StrengthOf(entry, now) < MemoryBook.BlockStrength)
                continue;
            if (best == null || MemoryBook.BlocksUntil(entry) > MemoryBook.BlocksUntil(best))
                best = entry;
        }
        return best;
    }

    /// <summary>The route is closed, its source was dry, or this unit could not fly it.</summary>
    public static bool AvoidsRoute(Entity unit, int sourceId, int destId, string cargoId, DateTime now)
    {
        if (BookOf(unit) is not { } book)
            return false;
        if (book.Strength(MemoryKind.Dry, now, sourceId, text: cargoId) >= MemoryBook.BlockStrength)
            return true;
        foreach (var kind in RouteBlocks)
        {
            if (book.Strength(kind, now, sourceId, destId, cargoId) >= MemoryBook.BlockStrength)
                return true;
        }
        return false;
    }

    /// <summary>The depot had no fuel for this ship lately. <see cref="GoalType.RefuelAt"/> names no cargo.</summary>
    public static bool AvoidsDepot(Entity ship, int depotId, DateTime now)
        => BookOf(ship)?.Strongest(MemoryKind.Dry, now, depotId) is { } entry
            && MemoryBook.StrengthOf(entry, now) >= MemoryBook.BlockStrength;

    /// <summary>
    /// How lately remembered runs change a route that is not blocked: up a little when it paid off, down when a ship was
    /// hit at either end. 1 when nothing is remembered.
    /// </summary>
    public static double RouteFactor(Entity unit, Entity source, Entity dest, string cargoId, DateTime now)
    {
        if (BookOf(unit) is not { } book)
            return 1;
        double good = book.Strength(MemoryKind.GoodRoute, now, source.Id, dest.Id, cargoId);
        double danger = Math.Max(
            book.Strength(MemoryKind.Danger, now, BodyOf(source)),
            book.Strength(MemoryKind.Danger, now, BodyOf(dest)));
        return Math.Clamp(1 + GoodRouteWeight * good - DangerWeight * danger, WorstFactor, 1 + GoodRouteWeight);
    }

    // ------------------------------------------------------------------ explain

    /// <summary>Most skipped targets the tooltip names.</summary>
    const int SkipLines = 3;

    /// <summary>
    /// For the unit's owner: why it chose the job in hand, then what it leaves alone for now, and until when. Empty when
    /// there is nothing to say.
    /// </summary>
    public static string Why(Entity unit, GoalsDB goals, DateTime now)
    {
        var lines = new List<string>();
        if (goals.ActiveGoal?.Choice is { } choice)
            lines.Add(choice.Sentence());
        if (goals.Memory != null)
        {
            var blocking = goals.Memory.Entries.FindAll(entry => Blocks(entry, now));
            blocking.Sort((a, b) => MemoryBook.BlocksUntil(b).CompareTo(MemoryBook.BlocksUntil(a)));
            foreach (var entry in blocking)
            {
                if (lines.Count >= SkipLines + 1)
                    break;
                if (SkipLine(unit, entry) is { } line)
                    lines.Add(line);
            }
        }
        return string.Join("\n", lines);
    }

    /// <summary>"Ellie", or "Luna to Ceres" for a route. Null when either is gone.</summary>
    static string? NameOf(Entity unit, MemoryEntry entry)
    {
        if (unit.Manager == null || !unit.Manager.TryGetGlobalEntityById(entry.SubjectId, out var subject))
            return null;
        string name = subject.GetName(unit.FactionOwnerID);
        if (entry.OtherId < 0)
            return name;
        return unit.Manager.TryGetGlobalEntityById(entry.OtherId, out var other)
            ? name + " to " + other.GetName(unit.FactionOwnerID)
            : null;
    }

    /// <summary>"Skipping Ellie: could not reach it, 2 tries. Will try again about 14 March 2051."</summary>
    static string? SkipLine(Entity unit, MemoryEntry entry)
    {
        if (NameOf(unit, entry) is not { } name)
            return null;
        string reason = entry.Kind switch
        {
            MemoryKind.Unreachable => "could not reach it",
            MemoryKind.Dry => "nothing left to load there",
            MemoryKind.RouteClosed => "the trade there closed",
            _ => "could not finish there",
        };
        string tries = entry.Times == 1 ? "1 try" : entry.Times + " tries";
        return $"Skipping {name}: {reason}, {tries}. Will try again about "
            + MemoryBook.BlocksUntil(entry).ToString("d MMMM yyyy", CultureInfo.InvariantCulture) + ".";
    }

    static int BodyOf(Entity place)
        => place.TryGetDataBlob<ColonyInfoDB>(out var colony) ? colony.PlanetEntity.Id : place.Id;
}
