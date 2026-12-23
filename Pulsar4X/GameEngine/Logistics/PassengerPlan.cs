using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>One passenger run a planner picked: this many of one species from an origin to a destination.</summary>
public sealed class PassengerRun
{
    public Entity Origin = null!;
    public Entity Destination = null!;
    public int SpeciesId;
    public long People;
}

/// <summary>
/// The Passengers goal (passengers and migration goal, 20 Dec 2026): one ship with Passenger Quarters carries colonists
/// waiting in the colonies' passenger ledgers (<see cref="ColonyMigrationDB"/>, kept by <see cref="MigrationBook"/>) and
/// earns <see cref="SpeciesCargo.FareCreditsPerPerson"/> a head on landing. Separate from Trade and Haul, which never carry
/// people, and needs no Logistics Office at either end.
///
/// Three ways to run it:
///   Free-roaming: the ship picks the best waiting route inside its logistics reach (<see cref="LogisticsSpan"/>, the
///   bridge tier) each trip, by people times fare over trip hours. There is no Trade-style travel-hour cutoff, so a
///   multi-day Earth to Luna run still scores. With nobody waiting it holds a day and looks again.
///   Fixed route (<see cref="Goal.FixedPassengerRoute"/>): a standing shuttle between the player's two colonies; with
///   nobody waiting it waits at the origin and goes again when people sign up.
///   Handed by <see cref="FleetPassengerPlan"/>: one load of <see cref="Goal.UnitShare"/> on the route in the goal, then done.
///
/// People already aboard always land first, at the goal's destination.
/// </summary>
public class PassengerPlan : IGoalPlanner
{
    public const string NotFreight = "Colonists are not freight: they travel on the Passengers goal.";
    public const string NoBerths = "The ship has no Passenger Quarters.";
    public const string NobodyWaiting = "waiting for passengers";
    public const string SameBodyRoute = "Both colonies are on the same body: colonists there move on the ground, not by ship.";

    /// <summary>How long a ship with nobody to carry holds before it looks again.</summary>
    public static readonly TimeSpan WaitStep = TimeSpan.FromDays(1);

    /// <summary>Hours charged when the ship cannot warp: such a run still scores, just last.</summary>
    const double NoWarpHours = 1e6;

    public GoalType Type => GoalType.Passengers;

    public PlanResult Plan(Entity managedEntity, Goal goal, DateTime atDateTime)
    {
        if (managedEntity.HasDataBlob<FleetDB>())
            return PlanResult.Fail("Passengers is one ship");
        if (!managedEntity.HasDataBlob<ShipInfoDB>())
            return PlanResult.Fail("Non supported entity");

        if (managedEntity.TryGetDataBlob<GoalsDB>(out var goals)
            && GoalWeighting.ShouldInterruptForRefuel(goals, goal))
            return PlanResult.Fail("low on fuel");

        if (!HasBerths(managedEntity))
            return PlanResult.Fail(NoBerths, FailCause.Unit);

        var ship = managedEntity;
        bool handed = !string.IsNullOrEmpty(goal.ParentGoalId);

        // People aboard land first, wherever the goal was taking them.
        if (TryAboard(ship, out int aboardSpecies, out long aboard))
        {
            if (!TryColony(ship, goal.DestEntityId, out var landAt))
                return PlanResult.Fail("Nowhere to land the passengers aboard.");
            var land = Leg(ship, landAt, goal.SourceEntityId, aboardSpecies, PassengerSide.Land, aboard, goal);
            return (handed || goal.SelfChosen) && land.Status == GoalStatus.Active ? land.WithMessage(MarketRun.ShareInFlight) : land;
        }

        // A fleet's share, or a run the captain chose, is one trip.
        if ((handed || goal.SelfChosen) && goal.Message == MarketRun.ShareInFlight)
            return PlanResult.Done(MarketRun.ShareDelivered);

        if (handed)
        {
            if (!TryColony(ship, goal.SourceEntityId, out var from) || !TryColony(ship, goal.DestEntityId, out var to)
                || !int.TryParse(goal.CargoId, NumberStyles.None, CultureInfo.InvariantCulture, out int species))
                return PlanResult.Done("share closed");
            if (SameBody.Is(from, to))
                return PlanResult.Done(SameBodyRoute);
            long waiting = MigrationBook.Waiting(from, to.Id, species);
            if (waiting < MigrationPlanner.MinimumRoom)
                return PlanResult.Done("share closed");
            long units = Math.Min(waiting, MigrationPlanner.Berths(ship));
            if (goal.UnitShare > 0)
                units = Math.Min(units, goal.UnitShare);
            return Leg(ship, from, to.Id, species, PassengerSide.Board, units, goal);
        }

        if (goal.FixedPassengerRoute)
        {
            if (!TryColony(ship, goal.SourceEntityId, out var from) || !TryColony(ship, goal.DestEntityId, out var to))
                return PlanResult.Fail("The route's colony is gone.");
            if (SameBody.Is(from, to))
                return PlanResult.Fail(SameBodyRoute);
            if (!FactionStanceRules.CanTrade(ship.Manager.Game, ship.FactionOwnerID, from.FactionOwnerID)
                || !FactionStanceRules.CanTrade(ship.Manager.Game, ship.FactionOwnerID, to.FactionOwnerID))
                return PlanResult.Fail("Trade is not mutual.", FailCause.RouteClosed);
            if (!TryChoose(ship, ship, goal, new Dictionary<(int, int, int), long>(), out var fixedRun))
                return HoldAt(ship, from, goal);
            return Leg(ship, from, to.Id, fixedRun.SpeciesId, PassengerSide.Board, fixedRun.People, goal);
        }

        // Free-roaming: keep a route while people still wait on it, else pick the best one in reach.
        if (!TryChoose(ship, ship, goal, new Dictionary<(int, int, int), long>(), out var run))
        {
            // A captain does not wait for passengers of their own accord.
            if (goal.SelfChosen)
                return PlanResult.Fail(NobodyWaiting, FailCause.RouteClosed);
            return PlanResult.Continue(new List<EntityAction> { WaitOrder.ForDuration(ship, WaitStep) }, NobodyWaiting);
        }
        var board = Leg(ship, run.Origin, run.Destination.Id, run.SpeciesId, PassengerSide.Board, run.People, goal);
        if (board.Status != GoalStatus.Active)
            return board;
        return board.WithRoute(new PlannedRoute
        {
            CargoId = run.SpeciesId.ToString(CultureInfo.InvariantCulture),
            SourceEntityId = run.Origin.Id,
            DestEntityId = run.Destination.Id,
        });
    }

    /// <summary>The best waiting run the ship can fly. One it cannot fly is counted as taken, and the next best is tried.</summary>
    public bool TryOffer(Entity unit, DateTime at, out GoalOffer offer)
    {
        var claimed = new Dictionary<(int Origin, int Dest, int Species), long>();
        for (int i = 0; i < OwnWork.MaxCandidates && TryChoose(unit, unit, new Goal(Type), claimed, out var run); i++)
        {
            var goal = new Goal(Type)
            {
                CargoId = run.SpeciesId.ToString(CultureInfo.InvariantCulture),
                SourceEntityId = run.Origin.Id,
                DestEntityId = run.Destination.Id,
            };
            if (OwnWork.TryPrice(unit, goal, at, out offer))
                return true;
            claimed[(run.Origin.Id, run.Destination.Id, run.SpeciesId)] = long.MaxValue;
        }
        offer = default;
        return false;
    }

    /// <summary>
    /// The best waiting run for <paramref name="ship"/>, inside <paramref name="reachUnit"/>'s logistics reach (the ship
    /// itself, or the fleet that hands the run down). A fixed-route goal looks only at its own two colonies; a free goal
    /// that already has a route keeps it while people still wait on it. <paramref name="claimed"/> is people already
    /// handed to other ships, by origin, destination and species. Score: people times fare over trip hours, with no cutoff.
    /// </summary>
    public static bool TryChoose(Entity ship, Entity reachUnit, Goal goal, Dictionary<(int Origin, int Dest, int Species), long> claimed, out PassengerRun run)
    {
        run = null!;
        long berths = MigrationPlanner.Berths(ship);
        if (berths < MigrationPlanner.MinimumRoom || ship.Manager?.Game is not Game game)
            return false;

        bool fixedRoute = goal.FixedPassengerRoute && goal.SourceEntityId >= 0 && goal.DestEntityId >= 0;
        double bestScore = 0;
        double bestApproach = double.MaxValue;
        var now = ship.StarSysDateTime;
        foreach (var origin in Origins(reachUnit))
        {
            if (fixedRoute && origin.Id != goal.SourceEntityId)
                continue;
            if (!origin.TryGetDataBlob<ColonyMigrationDB>(out var ledger) || ledger.Waiting.Count == 0)
                continue;
            if (!FactionStanceRules.CanTrade(game, ship.FactionOwnerID, origin.FactionOwnerID) || !JumpRoute.CanReach(ship, origin))
                continue;
            foreach (var row in ledger.Waiting)
            {
                if (fixedRoute && row.DestinationId != goal.DestEntityId)
                    continue;
                long left = row.Waiting - (claimed.TryGetValue((origin.Id, row.DestinationId, row.SpeciesId), out var taken) ? taken : 0);
                if (left < MigrationPlanner.MinimumRoom)
                    continue;
                if (!TryColony(ship, row.DestinationId, out var dest))
                    continue;
                // Same body settles on the ground (multi-faction phase 2): no space shuttle between colonies on one planet.
                if (SameBody.Is(origin, dest))
                    continue;
                if (!FactionStanceRules.CanTrade(game, ship.FactionOwnerID, dest.FactionOwnerID) || !JumpRoute.CanReach(ship, dest))
                    continue;
                if (!LogisticsSpan.ContractReaches(reachUnit, origin, dest))
                    continue;
                string species = row.SpeciesId.ToString(CultureInfo.InvariantCulture);
                // The player's own route is flown whatever the ship remembers.
                if (!fixedRoute && GoalMemory.AvoidsRoute(ship, origin.Id, dest.Id, species, now))
                    continue;
                if (!TradePlan.TryHours(ship, origin, dest, out var hours))
                    continue;
                if (!double.IsFinite(hours) || hours > NoWarpHours)
                    hours = NoWarpHours;

                long people = Math.Min(left, berths);
                double score = people * (double)SpeciesCargo.FareCreditsPerPerson / (1.0 + Math.Max(0, hours))
                    * GoalMemory.RouteFactor(ship, origin, dest, species, now);
                // A free ship stays on the route it is flying while people still wait there.
                if (!fixedRoute && goal.SourceEntityId == origin.Id && goal.DestEntityId == dest.Id
                    && goal.CargoId == species)
                    score = double.MaxValue;
                double approach = MarketRun.DistanceMeters(ship, origin);
                if (score < bestScore || (score == bestScore && approach >= bestApproach))
                    continue;
                bestScore = score;
                bestApproach = approach;
                run = new PassengerRun { Origin = origin, Destination = dest, SpeciesId = row.SpeciesId, People = people };
            }
        }
        return run != null;
    }

    /// <summary>Colonies with a passenger ledger in every system inside the unit's logistics reach.</summary>
    static List<Entity> Origins(Entity unit)
    {
        var list = new List<Entity>();
        if (unit.Manager?.Game == null)
            return list;
        list.AddRange(unit.Manager.GetAllEntitiesWithDataBlob<ColonyMigrationDB>());
        foreach (var system in unit.Manager.Game.Systems)
        {
            if (system == unit.Manager || !LogisticsSpan.ReachesManager(unit, system))
                continue;
            list.AddRange(system.GetAllEntitiesWithDataBlob<ColonyMigrationDB>());
        }
        list.Sort((a, b) => a.Id.CompareTo(b.Id));
        return list;
    }

    /// <summary>A fixed-route shuttle with nobody waiting: go to the origin, then hold there a day and look again.</summary>
    static PlanResult HoldAt(Entity ship, Entity origin, Goal goal)
    {
        if (origin.Manager != ship.Manager)
            return JumpRoute.LegToward(ship, origin, goal).WithMessage(NobodyWaiting);
        if (!MarketExchangeAction.InRange(ship, origin))
            return Move(ship, origin, goal).WithMessage(NobodyWaiting);
        return PlanResult.Continue(new List<EntityAction> { WaitOrder.ForDuration(ship, WaitStep) }, NobodyWaiting);
    }

    /// <summary>Board or land at <paramref name="colony"/> when in range, else the next move toward it.</summary>
    static PlanResult Leg(Entity ship, Entity colony, int otherColonyId, int speciesId, PassengerSide side, long people, Goal goal)
    {
        if (colony.Manager != ship.Manager)
            return JumpRoute.LegToward(ship, colony, goal);
        if (MarketExchangeAction.InRange(ship, colony))
            return PlanResult.Continue(PassengerExchangeAction.Create(ship, colony.Id, otherColonyId, speciesId, side, people));
        return Move(ship, colony, goal);
    }

    static PlanResult Move(Entity ship, Entity colony, Goal goal)
    {
        if (!MovePlanner.TryBuildMoveActions(ship, colony, out var actions, out var reason, goal) || actions.Count == 0)
            return PlanResult.Fail(string.IsNullOrEmpty(reason) ? "Out of range" : reason, FailCause.Unreachable);
        return PlanResult.Continue(actions);
    }

    static bool TryColony(Entity ship, int id, out Entity colony)
        => ship.Manager.TryGetGlobalEntityById(id, out colony) && colony.HasDataBlob<ColonyInfoDB>();

    /// <summary>The first species with people in the ship's passenger store, and how many.</summary>
    static bool TryAboard(Entity ship, out int speciesId, out long people)
    {
        speciesId = -1;
        people = 0;
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var hold) || !hold.TypeStores.TryGetValue(SpeciesCargo.CargoType, out var store))
            return false;
        foreach (var (id, item) in store.Cargoables.OrderBy(pair => pair.Key))
        {
            if (item is not SpeciesCargo cargo || !store.CurrentStoreInUnits.TryGetValue(id, out var units) || units <= 0)
                continue;
            speciesId = cargo.SpeciesId;
            people = units;
            return true;
        }
        return false;
    }

    /// <summary>The ship has a passenger store (Passenger Quarters).</summary>
    public static bool HasBerths(Entity ship)
        => ship.TryGetDataBlob<CargoStorageDB>(out var hold) && hold.TypeStores.ContainsKey(SpeciesCargo.CargoType);

    /// <summary>The ship has a hold for anything other than passengers, so Trade and Haul can use it.</summary>
    public static bool CarriesFreight(Entity ship)
        => ship.TryGetDataBlob<CargoStorageDB>(out var hold) && hold.TypeStores.Keys.Any(type => type != SpeciesCargo.CargoType);
}
