using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace GameEngine.Engine.Orders;

/// <summary>
/// The best job of one type a ship could start now, with its target or route filled in. <paramref name="Hours"/> is the
/// whole job, waits for a window included. <paramref name="FuelShare"/> is the Δv it needs over the Δv aboard, 0 for warp.
/// </summary>
public readonly record struct GoalOffer(Goal Goal, double Hours, double FuelShare);

/// <summary>
/// A captain with initiative (<see cref="GoalsDB.CaptainsInitiative"/>) picks the ship's work: every planner offers its best
/// job, and the best score wins (docs/design/goals-memory-and-convenience.md). An order from the player, a fleet or the
/// faction brain is never compared: it simply replaces the ship's own work.
/// </summary>
static class OwnWork
{
    /// <summary>Most candidates one planner prices with the move planner for an offer.</summary>
    public const int MaxCandidates = 8;

    /// <summary>How long a ship that found nothing to do waits before it looks again.</summary>
    public static readonly TimeSpan IdleLook = TimeSpan.FromDays(1);

    const double Commitment = 1.25;
    const double NeglectStep = 0.25;

    /// <summary>1.5 for a job alongside, falling towards 0.25. Never 0, so "far" and "impossible" stay different.</summary>
    public static double Convenience(GoalOffer offer)
        => 0.25 + 1.25 / (1 + offer.Hours / 120 + offer.FuelShare / 0.5);

    /// <summary>
    /// The captain may choose now: the switch is on, there is a captain, nothing plotted is still running, the last order is
    /// over and was not cancelled, the ship is not queued for recycling, and no fleet order that uses this ship is still open (the fleet hands the next share).
    /// </summary>
    public static bool MayChoose(Entity ship, GoalsDB goals)
    {
        if (!goals.CaptainsInitiative || goals.GivenGoal is { PlayerCancelled: true }
            or { Status: not (GoalStatus.Completed or GoalStatus.Failed) })
            return false;
        if (!CommandGate.Check(ship, OrderKind.ShipGoal).Allowed || Recycling.TryFindShip(ship, out _, out _))
            return false;
        if (ship.TryGetDataBlob<ActionQueueDB>(out var queue) && queue.ActionList.Any(a => !a.PollFinished()))
            return false;
        return !(goals.GivenGoal is { IssuerEntityId: >= 0 } share
            && ship.Manager.TryGetGlobalEntityById(share.IssuerEntityId, out var fleet)
            && fleet.TryGetDataBlob<GoalsDB>(out var fleetGoals)
            && fleetGoals.ActiveGoal is { } order && order.Id == share.ParentGoalId
            && order.Status is not (GoalStatus.Completed or GoalStatus.Failed));
    }

    /// <summary>
    /// The best job for an idle ship, or null when no planner has one. Each other type that had an offer was passed over once
    /// more, and scores higher next time.
    /// </summary>
    public static Goal? Choose(Entity ship, GoalsDB goals, DateTime at)
        => Decide(ship, goals, at, null);

    /// <summary>
    /// A ship that found nothing would have found something, were it not for what it lately failed at. Asks every planner once
    /// more with an empty memory.
    /// </summary>
    public static bool OnlyMemoryHoldsBack(Entity ship, GoalsDB goals, DateTime at)
    {
        if (goals.Memory is not { } memory || !memory.Entries.Exists(entry => GoalMemory.Blocks(entry, at)))
            return false;
        goals.Memory = null;
        try
        {
            return goals.EffectiveGoals.Any(g => GoalRoles.IsTask(g.Key) && g.Value.Weight > 0 && AgentProcessor.TryOffer(g.Key, ship, at, out _));
        }
        finally
        {
            goals.Memory = memory;
        }
    }

    /// <summary>
    /// A self-chosen job at a step boundary: a clearly better one, or null to carry on. Not while cargo is aboard, and not at
    /// the work site. Rechecks between steps never get here, so a ship does not dither.
    /// </summary>
    public static Goal? Better(Entity ship, GoalsDB goals, Goal current, DateTime at)
    {
        if (current.Status != GoalStatus.Active || !goals.CaptainsInitiative || current.Message == MarketRun.ShareInFlight
            || !ship.TryGetDataBlob<ActionQueueDB>(out var queue))
            return null;
        var actions = queue.ActionsFor(current);
        if (!actions.Any(a => a.Status == ActionStatus.Succeeded) || actions.Any(a => a.Status == ActionStatus.Failed))
            return null;
        if (CargoAboard(ship))
            return null;
        if (TryPlace(ship, MarketRun.HasRoute(current) ? current.SourceEntityId : current.TargetEntityID, out var site)
            && TryLeg(ship, site, at, out double hours, out double fuelShare) && hours == 0 && fuelShare == 0)
            return null;
        return Decide(ship, goals, at, current);
    }

    static Goal? Decide(Entity ship, GoalsDB goals, DateTime at, Goal? current)
    {
        var offered = new List<Goal>();
        foreach (var (type, effective) in goals.EffectiveGoals)
        {
            if (!GoalRoles.IsTask(type) || effective.Weight <= 0 || effective.Choice is not { } weight)
                continue;
            // The job in hand is not weighed against another of its own type: that is not worth turning round for.
            if (type == current?.Type)
            {
                var choice = weight.Copy();
                // Halfway there the job can price worse than when it was chosen, or not at all. It has not got harder.
                choice.Convenience = current.Choice?.Convenience ?? 1;
                if (TryPrice(ship, current, at, out var now))
                    choice.Convenience = Math.Max(choice.Convenience, Convenience(now));
                choice.Commitment = Commitment;
                Weigh(ship, current, choice, at);
                offered.Add(new Goal(type) { Choice = choice });
                continue;
            }
            if (!AgentProcessor.TryOffer(type, ship, at, out var offer))
                continue;
            var chance = weight.Copy();
            chance.Convenience = Convenience(offer);
            chance.Neglect = 1 + NeglectStep * goals.PassedOver.GetValueOrDefault(type);
            Weigh(ship, offer.Goal, chance, at);
            offer.Goal.Choice = chance;
            offered.Add(offer.Goal);
        }

        // The first of equals wins, in the fixed order of the weights.
        var ranked = offered.OrderByDescending(g => g.Choice!.Score).ToList();
        if (ranked.Count == 0 || ranked[0].Type == current?.Type)
            return null;

        var best = ranked[0];
        best.SelfChosen = true;
        if (ranked.Count > 1)
        {
            best.Choice!.RunnerUp = ranked[1].Choice!.Job;
            best.Choice.RunnerUpScore = ranked[1].Choice!.Score;
        }
        foreach (var passed in ranked.Skip(1))
            goals.PassedOver[passed.Type] = goals.PassedOver.GetValueOrDefault(passed.Type) + 1;
        goals.PassedOver.Remove(best.Type);
        return best;
    }

    static void Weigh(Entity ship, Goal goal, GoalChoice choice, DateTime at)
    {
        choice.Job = ShipLogBook.Phrase(ship, goal);
        bool route = MarketRun.HasRoute(goal);
        if (TryPlace(ship, route ? goal.SourceEntityId : goal.TargetEntityID, out var from)
            && TryPlace(ship, route ? goal.DestEntityId : goal.TargetEntityID, out var to))
            choice.Memory = GoalMemory.RouteFactor(ship, from, to, goal.CargoId, at);
    }

    static bool TryPlace(Entity ship, int id, out Entity place)
    {
        place = null!;
        return id >= 0 && ship.Manager.TryGetGlobalEntityById(id, out place);
    }

    /// <summary>
    /// What a job costs from where the ship is now. False when the ship cannot fly its next leg, or could not come away from
    /// where the job ends (<see cref="ComesAway"/>), so a captain never chooses the way into being stranded. The haul of a
    /// trade the ship has not reached yet is an estimate.
    /// </summary>
    public static bool TryPrice(Entity ship, Goal goal, DateTime at, out GoalOffer offer)
    {
        offer = default;
        bool route = MarketRun.HasRoute(goal);
        if (!TryPlace(ship, route ? goal.SourceEntityId : goal.TargetEntityID, out var first)
            || !TryLeg(ship, first, at, out double hours, out double fuelShare))
            return false;
        if (!route)
        {
            offer = new GoalOffer(goal, hours, fuelShare);
            return goal.Type == GoalType.RefuelAt || ComesAway(ship, first, 0, fuelShare);
        }

        if (!TryPlace(ship, goal.DestEntityId, out var dest))
            return false;
        bool alongside = hours == 0 && fuelShare == 0;
        bool reaches = TryLeg(ship, dest, at, out double haulHours, out double haulShare);
        if (alongside && !reaches)
            return false;
        if (!alongside && fuelShare == 0)
        {
            // It warps to the source, and so on from there.
            if (!TradePlan.TryHours(ship, first, dest, out haulHours))
                return false;
            haulShare = 0;
        }
        else if (!alongside)
        {
            // A transfer from the source cannot be planned from here. Take it to be like the one to the source at least: the
            // goods may be for the very place the ship is at.
            haulHours = Math.Max(haulHours, hours);
            haulShare = Math.Max(haulShare, fuelShare);
        }
        offer = new GoalOffer(goal, hours + haulHours, fuelShare + haulShare);
        return ComesAway(ship, dest, fuelShare, haulShare);
    }

    /// <summary>
    /// After the last leg of a job there is enough Δv left for another like it, or fuel to be had where it ends. A share above 1
    /// is a leg with a stop for fuel, and the stop loads for both ways (<see cref="LegFuel.Target"/>).
    /// </summary>
    static bool ComesAway(Entity ship, Entity end, double shareBefore, double lastShare)
        => shareBefore > 1 || lastShare > 1 || shareBefore + 2 * lastShare <= 1 || MoveRefuelStop.HasFuelFor(ship, end, lastShare);

    /// <summary>One leg from where the ship is: hours and the share of its Δv. False when it cannot fly it, even with a stop for fuel.</summary>
    static bool TryLeg(Entity ship, Entity place, DateTime at, out double hours, out double fuelShare)
    {
        hours = 0;
        fuelShare = 0;
        if (place.Manager != ship.Manager)
            return JumpRoute.TryTravelHours(ship, ship, place, out hours);
        if (MarketExchangeAction.InRange(ship, place))
            return true;
        if (!MoveTargeting.TryResolve(place, out var target, out _))
            return false;
        var option = MovePlanner.Choose(MovePlanner.Evaluate(ship, target, at), Pulsar4X.Api.MoveDriveChoice.Auto, ship, target);
        double deltaV = option.DeltaV;
        if (!option.Feasible)
        {
            // Out of reach on this fuel, but not after a stop. The Δv it lacks already makes it a poor job.
            if (!MoveRefuelStop.TryDecide(ship, place, at, null, out var stop)
                || (!stop.Alongside && !TryLeg(ship, stop.At.Entity, at, out hours, out _)))
                return false;
            deltaV = stop.LegDeltaV;
        }
        else if (option.Mode == MoveMode.AlreadyThere)
            return true;
        else
            hours = option.EtaSeconds / 3600;
        if (option.Mode != MoveMode.Warp && ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust) && deltaV > 0)
            fuelShare = deltaV / Math.Max(1, thrust.DeltaV);
        return true;
    }

    /// <summary>Anything in the hold but the ship's own fuel. A loaded ship finishes the delivery.</summary>
    static bool CargoAboard(Entity ship)
    {
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var hold))
            return false;
        int fuelId = FuelSituation.TryGetFuelMass(ship, out var fuel, out _, out _) ? fuel.ID : -1;
        return hold.TypeStores.Values.Any(store => store.CurrentStoreInUnits.Any(item => item.Key != fuelId && item.Value > 0));
    }
}
