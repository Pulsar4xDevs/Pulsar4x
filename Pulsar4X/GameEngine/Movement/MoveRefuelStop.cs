using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Orbital;
using Pulsar4X.Storage;

namespace Pulsar4X.Movement;

/// <summary>Somewhere our fuel can be had. Price 0 is our own. <paramref name="Units"/> is what it can give, or what we can pay for.</summary>
readonly record struct FuelSource(Entity Entity, double PricePerKg, long Units);

/// <summary>
/// A stop for fuel before a leg: where, and why. <paramref name="Units"/> is how much to load when the ship is alongside,
/// 0 when it has to fly there first. <paramref name="LegDeltaV"/> is what the leg asks for.
/// </summary>
readonly record struct FuelStop(FuelSource At, long Units, double LegDeltaV, string Why)
{
    public bool Alongside => Units > 0;
}

/// <summary>
/// Fuel is decided at a move boundary, from what the next leg needs with the cargo aboard
/// (docs/design/goals-memory-and-convenience.md, "Refuelling at move boundaries"). <see cref="LegFuel"/> holds the numbers.
/// <list type="bullet">
/// <item>Only reaction-drive legs. A warp, or "already there", never stops.</item>
/// <item>Alongside fuel: load what the leg needs, or fill up when fuel at the destination is missing or dearer.</item>
/// <item>Away from fuel: stop only when the fuel aboard does not cover the leg and its margin, at the cheapest place we can reach.</item>
/// <item>Fuel comes from our own colonies, from markets we may trade with, and, when the leg is not covered, from a fleet-mate
/// (<see cref="FuelSituation.TryFindFleetTanker"/>).</item>
/// <item>The stop is part of the order that wanted the leg. Each finished step plans the same goal again from where the ship is.</item>
/// </list>
/// The ship log names each stop, and the captain reports a detour on a given order.
/// </summary>
public static class MoveRefuelStop
{
    /// <summary>At or above this share the tank counts as full. Same as <see cref="RefuelShipPlanner"/>.</summary>
    public const double FullEnough = 0.98;

    /// <summary>Nearest sources (straight-line) priced with the move planner.</summary>
    const int MaxCandidates = 8;

    /// <summary>
    /// The decision only, no side effects. True with a stop when the ship should take on fuel before the leg to
    /// <paramref name="target"/>.
    /// </summary>
    internal static bool TryDecide(Entity ship, Entity target, DateTime now, MoveOrderOptions? order, out FuelStop stop)
    {
        stop = default;
        order ??= new MoveOrderOptions();
        if (!TryTank(ship, out var tank) || tank.Stored / tank.Capacity >= FullEnough || tank.FreeUnits <= 0)
            return false;
        if (!TryLeg(ship, target, now, order, out var place, out double legDv, out bool flies))
            return false;
        // A leg no tank of ours can fly is not mended by fuel.
        if (!flies && legDv > tank.FullDeltaV)
            return false;

        bool covers = flies && LegFuel.Covers(tank.Dry, tank.Stored, legDv, tank.ExhaustVelocity);
        // A departure the player picked is not put off for fuel it does not need.
        if (covers && order.PickedWindow != null)
            return false;

        string trip = $"the trip to {place.GetName(ship.FactionOwnerID)}";
        string why = covers ? $"{trip} and back needs {2 * legDv:N0} m/s Δv, have {tank.DeltaV:N0} m/s"
            : flies ? $"{trip} needs {legDv:N0} m/s Δv and {LegFuel.StopMargin:P0} spare, have {tank.DeltaV:N0} m/s"
            : $"{trip} needs {legDv:N0} m/s Δv, have {tank.DeltaV:N0} m/s";
        double kgPerUnit = tank.Fuel.MassPerUnit;
        double legKg = LegFuel.Burn(tank.Dry, legDv * (1 + LegFuel.LoadMargin), tank.ExhaustVelocity);
        double? destinationPrice = PriceAt(ship, place, tank, legKg);

        foreach (var source in Sources(ship, tank.Fuel, 1, null, markets: true, tanker: !covers))
        {
            if (SurfaceLaunch.Rate(source.Entity, ship) <= 0 || (stop.Alongside && source.PricePerKg >= stop.At.PricePerKg))
                continue;
            double target_kg = LegFuel.Target(tank.Dry, tank.Stored, tank.Capacity, legDv, tank.ExhaustVelocity,
                source.PricePerKg, destinationPrice);
            // Enough for the leg, and more would only be carried there.
            if (covers && target_kg < tank.Capacity)
                continue;
            long units = Math.Min(tank.FreeUnits, (long)Math.Ceiling((target_kg - tank.Stored) / kgPerUnit));
            if (source.Units < units)
            {
                // A low depot is worth a stop only when it is what gets us there.
                if (covers || !LegFuel.Covers(tank.Dry, tank.Stored + source.Units * kgPerUnit, legDv, tank.ExhaustVelocity))
                    continue;
                units = source.Units;
            }
            if (units > 0)
                stop = new FuelStop(source, units, legDv, why);
        }
        if (stop.Alongside)
            return true;
        if (covers)
            return false;

        long enough = Math.Min(tank.FreeUnits, (long)Math.Ceiling(legKg / kgPerUnit));
        var sources = Sources(ship, tank.Fuel, enough, place, markets: true, tanker: true);
        // Fuel burnt on the way is worth what we would pay for it.
        double burntPrice = double.PositiveInfinity;
        foreach (var source in sources)
        {
            if (source.PricePerKg > 0)
                burntPrice = Math.Min(burntPrice, source.PricePerKg);
        }
        if (double.IsInfinity(burntPrice))
            burntPrice = 1;

        double bestCost = double.PositiveInfinity;
        double bestEta = double.PositiveInfinity;
        foreach (var source in sources)
        {
            if (SurfaceLaunch.NoSpaceportReason(source.Entity, ship, ship.FactionOwnerID) != null
                || !MoveTargeting.TryResolve(source.Entity, out var there, out _))
                continue;
            var reach = MovePlanner.Choose(MovePlanner.Evaluate(ship, there, now), MoveDriveChoice.Auto, ship, there);
            if (!reach.Feasible)
                continue;
            double burnt = reach.Mode == MoveMode.NewtonianTransfer
                ? OrbitMath.TsiolkovskyFuelUse(tank.Dry + tank.Stored, tank.ExhaustVelocity, reach.DeltaV) : 0;
            if (burnt > tank.Stored)
                continue;
            double load = LegFuel.Target(tank.Dry, tank.Stored - burnt, tank.Capacity, legDv, tank.ExhaustVelocity,
                source.PricePerKg, destinationPrice) - (tank.Stored - burnt);
            double cost = burnt * burntPrice + Math.Max(0, load) * source.PricePerKg;
            double eta = reach.Mode == MoveMode.AlreadyThere ? 0 : reach.EtaSeconds;
            if (cost < bestCost || (cost == bestCost && eta < bestEta))
            {
                bestCost = cost;
                bestEta = eta;
                stop = new FuelStop(source, 0, legDv, why);
            }
        }
        return stop.At.Entity != null;
    }

    /// <summary>
    /// The goal-level stop. False when no stop is needed (plan the leg as usual). True with the
    /// plan for the next step of the stop: the move to the source, or, once there, the load.
    /// </summary>
    internal static bool TryPlan(Entity ship, Entity target, Goal? goal, DateTime now, out PlanResult result)
    {
        result = default;
        if (!TryDecide(ship, target, now, MovePlanner.OrderFrom(goal, null, 0, 0), out var stop))
            return false;

        var source = stop.At.Entity;
        string sourceName = source.GetName(ship.FactionOwnerID);
        if (!stop.Alongside)
        {
            if (!MoveGoodsPlan.TryMoveIntoRange(ship, source, out var moves, out _))
                return false;
            string text = $"Refuelling at {sourceName} first: {stop.Why}";
            ShipLogBook.Append(ship, now, ShipLogKind.Own, text + ".");
            if (goal is not { SelfChosen: true })
                Pulsar4X.Comms.CommsBriefings.FuelDetour(ship, source, stop.Why, now);
            result = PlanResult.Continue(moves, text);
            return true;
        }

        if (!TryLoad(ship, stop.At, stop.Units, out var load))
            return false;
        if (ship.TryGetDataBlob<GoalsDB>(out var goals))
            GoalMemory.NoteRefuelled(goals);
        string fill = $"Refuelling at {sourceName}: {stop.Why}";
        // One line per stop: the detour already wrote "Refuelling at {source} first: ...".
        if (!ship.TryGetDataBlob<ShipLogDB>(out var log)
            || log.Entries.Count == 0
            || !log.Entries[^1].Text.StartsWith($"Refuelling at {sourceName}", StringComparison.Ordinal))
            ShipLogBook.Append(ship, now, ShipLogKind.Own, fill + ".");
        result = PlanResult.Continue(new List<EntityAction> { load }, fill);
        return true;
    }

    /// <summary>
    /// A <see cref="GoalType.MoveTo"/> that has arrived beside one of our colonies with a tankful to spare fills up: nobody knows
    /// the next leg yet. A full tank never comes back here, so it runs once.
    /// </summary>
    internal static bool TryFillOnArrival(Entity ship, out PlanResult result)
    {
        result = default;
        if (!TryTank(ship, out var tank))
            return false;
        foreach (var source in Sources(ship, tank.Fuel, tank.FreeUnits, null, markets: false, tanker: false))
        {
            if (FuelTopOff.Start(ship, source.Entity, Array.Empty<ICargoable>()) is not { } load)
                continue;
            string text = $"Refuelling at {source.Entity.GetName(ship.FactionOwnerID)} on arrival";
            ShipLogBook.Append(ship, ship.StarSysDateTime, ShipLogKind.Own, text + ".");
            result = PlanResult.Continue(new List<EntityAction> { load }, text);
            return true;
        }
        return false;
    }

    static bool TryLoad(Entity ship, FuelSource source, long units, out EntityAction load)
    {
        if (source.PricePerKg > 0)
        {
            if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            load = MarketExchangeAction.Create(ship, source.Entity.Id, thrust.FuelType,
                MarketSide.BuyFromMarket, units);
            return true;
        }
        FuelSituation.TryGetFuelMass(ship, out var fuel, out _, out _);
        var (primary, secondary) = CargoTransferOrder.CreateLoadPair(ship.FactionOwnerID, ship, source.Entity,
            new List<(ICargoable item, long amount)> { (fuel, units) });
        load = primary;
        if (ship.Manager.Game.OrderHandler.HandleOrder(secondary))
            return true;
        primary.Stop(ship.StarSysDateTime);
        return false;
    }

    /// <summary>
    /// How much to load beside a cargo pickup at our own <paramref name="source"/>, for the leg to <paramref name="dest"/> with
    /// <paramref name="cargoKg"/> more aboard. A full tank when that leg is not known to be a reaction-drive one.
    /// </summary>
    internal static long UnitsForLeg(Entity ship, Entity dest, double cargoKg, DateTime now)
    {
        if (!TryTank(ship, out var tank))
            return 0;
        if (dest.Manager != ship.Manager || !TryLeg(ship, dest, now, new MoveOrderOptions(), out var place, out double legDv, out _))
            return tank.FreeUnits;
        double dry = tank.Dry + cargoKg;
        double legKg = LegFuel.Burn(dry, legDv * (1 + LegFuel.LoadMargin), tank.ExhaustVelocity);
        double target = LegFuel.Target(dry, tank.Stored, tank.Capacity, legDv, tank.ExhaustVelocity, 0, PriceAt(ship, place, tank, legKg));
        return Math.Clamp((long)Math.Ceiling((target - tank.Stored) / tank.Fuel.MassPerUnit), 0, tank.FreeUnits);
    }

    readonly record struct Tank(ICargoable Fuel, double Stored, double Capacity, long FreeUnits, double Dry, double ExhaustVelocity, double DeltaV)
    {
        public double FullDeltaV => OrbitMath.TsiolkovskyRocketEquation(Dry + Capacity, Dry, ExhaustVelocity);
    }

    static bool TryTank(Entity ship, out Tank tank)
    {
        tank = default;
        if (!FuelSituation.TryGetFuelMass(ship, out var fuel, out double stored, out double capacity) || !(capacity > 0) || !(fuel.MassPerUnit > 0))
            return false;
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!(thrust.ExhaustVelocity > 0) || !ship.TryGetDataBlob<MassVolumeDB>(out var mass) || !(mass.MassTotal > stored))
            return false;
        tank = new Tank(fuel, stored, capacity, cargoStorageDB.GetFreeUnitSpace(fuel),
            mass.MassTotal - stored, thrust.ExhaustVelocity, thrust.DeltaV);
        return true;
    }

    /// <summary>
    /// The leg when it is flown on the reaction drive. <paramref name="flies"/> is false when only Δv is missing. False for a
    /// warp, "already there", and a leg that fails for another reason.
    /// </summary>
    static bool TryLeg(Entity ship, Entity target, DateTime now, MoveOrderOptions order, out Entity place, out double deltaV, out bool flies)
    {
        deltaV = 0;
        flies = false;
        if (!MoveTargeting.TryResolve(target, out place, out _))
            return false;
        var options = MovePlanner.Evaluate(ship, place, now, order.Periapsis, order.Apoapsis, order);
        var chosen = MovePlanner.Choose(options, order.Mode, ship, place);
        if (chosen.Feasible)
        {
            flies = true;
            deltaV = chosen.DeltaV;
            return chosen.Mode == MoveMode.NewtonianTransfer && deltaV > 0;
        }
        if (order.Mode == MoveDriveChoice.Warp)
            return false;
        foreach (var option in options)
        {
            if (option.Mode == MoveMode.NewtonianTransfer)
                deltaV = MovePlanner.DeltaVFrom(option.Reason);
        }
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        return deltaV > thrust.DeltaV;
    }

    /// <summary>Fuel for a leg of <paramref name="share"/> of the Δv aboard can be had at <paramref name="target"/>, ours or bought.</summary>
    internal static bool HasFuelFor(Entity ship, Entity target, double share)
        => TryTank(ship, out var tank) && MoveTargeting.TryResolve(target, out var place, out _)
            && PriceAt(ship, place, tank, LegFuel.Burn(tank.Dry, share * tank.DeltaV, tank.ExhaustVelocity)) != null;

    /// <summary>The cheapest fuel at <paramref name="place"/>, or null when nobody there has enough to come back on.</summary>
    static double? PriceAt(Entity ship, Entity place, Tank tank, double kg)
    {
        double? best = null;
        foreach (var source in Sources(ship, tank.Fuel, (long)Math.Ceiling(kg / tank.Fuel.MassPerUnit), null, markets: true, tanker: false, only: place))
        {
            if (best == null || source.PricePerKg < best)
                best = source.PricePerKg;
        }
        return best;
    }

    /// <summary>
    /// Where the ship could take on at least <paramref name="units"/> of fuel in this system, nearest first: our colonies, and if
    /// asked the markets of factions we trade with and a fleet-mate. One at <paramref name="except"/> is left out: the trip there
    /// is the problem. <paramref name="only"/> keeps just the ones at that place. A depot that was dry lately is skipped.
    /// </summary>
    internal static List<FuelSource> Sources(Entity ship, ICargoable fuel, long units, Entity? except, bool markets, bool tanker, Entity? only = null)
    {
        var found = new List<(FuelSource source, double distance)>();
        var here = ship.TryGetDataBlob<PositionDB>(out var shipPos) ? shipPos.AbsolutePosition : Vector3.Zero;

        void Consider(Entity e, double price, long holds)
        {
            if (e == ship || !e.IsValid || holds < units || holds <= 0 || GoalMemory.AvoidsDepot(ship, e.Id, ship.StarSysDateTime))
                return;
            if (!MoveTargeting.TryResolve(e, out var place, out _) || place == except || (only != null && place != only))
                return;
            double d = e.TryGetDataBlob<PositionDB>(out var pos) ? (pos.AbsolutePosition - here).Length() : double.MaxValue;
            found.Add((new FuelSource(e, price, holds), d));
        }

        foreach (var colony in ship.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
        {
            if (colony.FactionOwnerID == ship.FactionOwnerID && colony.TryGetDataBlob<CargoStorageDB>(out var store))
                Consider(colony, 0, store.GetUnitsStored(fuel, false));
        }
        if (tanker && FuelSituation.TryFindFleetTanker(ship, fuel, out int tankerId, out _)
            && ship.Manager.TryGetEntityById(tankerId, out var mate))
            Consider(mate, 0, (mate.TryGetDataBlob<CargoStorageDB>(out var mateStore) ? mateStore : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(fuel, false));
        if (markets && !FactionSpending.IsBlocked(ship))
        {
            foreach (var market in ship.Manager.GetAllEntitiesWithDataBlob<LogiBaseDB>())
            {
                if (market.FactionOwnerID != ship.FactionOwnerID && BuyFuelPlan.TryListing(ship, market, out decimal ask, out long forSale))
                    Consider(market, (double)ask / fuel.MassPerUnit, forSale);
            }
        }

        found.Sort((a, b) => a.distance != b.distance ? a.distance.CompareTo(b.distance) : a.source.Entity.Id.CompareTo(b.source.Entity.Id));
        var list = new List<FuelSource>();
        for (int i = 0; i < found.Count && i < MaxCandidates; i++)
            list.Add(found[i].source);
        return list;
    }
}
