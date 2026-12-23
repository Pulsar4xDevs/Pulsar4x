using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.Storage;

namespace Pulsar4X.Movement;

/// <summary>
/// A MoveTo goal on a ship that is short of reaction mass stops to refuel first.
///
/// Rule (simple pass; the numbers are the two questions for Jon):
/// <list type="bullet">
/// <item>Only reaction-drive trips. A feasible warp, or "already there", never detours.</item>
/// <item>Detour when the trip needs more Δv than the tank has, or would leave the tank below
/// <see cref="ReserveFraction"/> of its capacity, and a full tank would fix that.</item>
/// <item>Sources: the faction's own colonies in this system, and a fleet-mate tanker
/// (<see cref="FuelSituation.TryFindFleetTanker"/>), holding enough of our fuel to fill the tank.
/// No market purchase. The cheapest one to reach with the fuel aboard now is used.</item>
/// <item>The stop is the existing orders: a normal move to the source, then the
/// <see cref="CargoTransferOrder.CreateRefuelPair"/> pair the RefuelAt order uses. Each finished
/// step re-plans the goal from where the ship is, so after the fill it plans the real trip.
/// A full tank (<see cref="FullEnough"/>) never detours, so the stop cannot repeat.</item>
/// </list>
/// The decision is written to the ship log once per stop.
/// </summary>
public static class MoveRefuelStop
{
    /// <summary>Trip may not leave less than this share of the tank. Same as <see cref="FuelSnapshot.IsCritical"/>.</summary>
    public const double ReserveFraction = 0.15;

    /// <summary>At or above this share the tank counts as full. Same as <see cref="RefuelShipPlanner"/>.</summary>
    public const double FullEnough = 0.98;

    /// <summary>Nearest sources (straight-line) priced with the move planner.</summary>
    const int MaxCandidates = 8;

    /// <summary>
    /// The decision only, no side effects. True with a source when the trip to
    /// <paramref name="target"/> should stop to refuel first.
    /// </summary>
    public static bool TryDecide(Entity ship, Entity target, DateTime now, MoveOrderOptions? order,
        out Entity source, out string why)
    {
        source = null!;
        why = string.Empty;
        if (ship == null || target == null || ship.Manager == null)
            return false;
        if (!FuelSituation.TryGetFuelMass(ship, out var fuel, out double stored, out double capacity) || !(capacity > 0))
            return false;
        if (stored / capacity >= FullEnough)
            return false;
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust) || !(thrust.ExhaustVelocity > 0))
            return false;
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var mass) || !(mass.MassTotal > stored))
            return false;
        if (!MoveTargeting.TryResolve(target, out var resolved, out _))
            return false;

        order ??= new MoveOrderOptions();
        var options = MovePlanner.Evaluate(ship, resolved, now, order.Periapsis, order.Apoapsis, order);
        var chosen = MovePlanner.Choose(options, order.Mode, ship, resolved);

        double ve = thrust.ExhaustVelocity;
        double dry = mass.MassTotal - stored;
        double fullDv = OrbitMath.TsiolkovskyRocketEquation(dry + capacity, dry, ve);
        string targetName = resolved.GetName(ship.FactionOwnerID);
        double tripDv;
        if (chosen.Feasible)
        {
            if (chosen.Mode != MoveMode.NewtonianTransfer || !(chosen.DeltaV > 0))
                return false;
            tripDv = chosen.DeltaV;
            double left = stored - OrbitMath.TsiolkovskyFuelUse(mass.MassTotal, ve, tripDv);
            if (left >= ReserveFraction * capacity)
                return false;
            // A full tank must clear the reserve, or the stop does not fix anything.
            double leftFull = capacity - OrbitMath.TsiolkovskyFuelUse(dry + capacity, ve, tripDv);
            if (leftFull < ReserveFraction * capacity)
                return false;
            why = $"the trip to {targetName} needs {tripDv:N0} m/s Δv and would leave {Math.Max(0, left) / capacity:P0} of the tank (reserve {ReserveFraction:P0})";
        }
        else
        {
            if (order.Mode == MoveDriveChoice.Warp)
                return false;
            MoveOption? newton = null;
            foreach (var option in options)
                if (option.Mode == MoveMode.NewtonianTransfer)
                    newton = option;
            if (newton == null)
                return false;
            tripDv = MovePlanner.DeltaVFrom(newton.Value.Reason);
            if (!(tripDv > thrust.DeltaV) || tripDv > fullDv)
                return false;
            why = $"the trip to {targetName} needs {tripDv:N0} m/s Δv, have {thrust.DeltaV:N0} m/s";
        }

        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long freeUnits = cargoStorageDB.GetFreeUnitSpace(fuel);
        if (freeUnits <= 0)
            return false;

        var candidates = Candidates(ship, fuel, freeUnits, resolved);
        double bestDv = double.PositiveInfinity;
        double bestEta = double.PositiveInfinity;
        foreach (var candidate in candidates)
        {
            if (!MoveTargeting.TryResolve(candidate, out var place, out _))
                continue;
            var reach = MovePlanner.Choose(MovePlanner.Evaluate(ship, place, now), MoveDriveChoice.Auto, ship, place);
            if (!reach.Feasible)
                continue;
            double dv = reach.Mode == MoveMode.NewtonianTransfer ? reach.DeltaV : 0;
            if (dv > thrust.DeltaV)
                continue;
            double eta = reach.Mode == MoveMode.AlreadyThere ? 0 : reach.EtaSeconds;
            if (dv < bestDv - 1 || (Math.Abs(dv - bestDv) <= 1 && eta < bestEta))
            {
                bestDv = dv;
                bestEta = eta;
                source = candidate;
            }
        }
        return source != null;
    }

    /// <summary>
    /// The goal-level stop. False when no stop is needed (plan the trip as usual). True with the
    /// plan for the next leg of the stop: the move to the source, or, once there, the fill.
    /// </summary>
    internal static bool TryPlan(Entity ship, Entity target, Goal goal, MoveOrderOptions order, DateTime now,
        out PlanResult result)
    {
        result = default;
        if (!TryDecide(ship, target, now, order, out var source, out string why))
            return false;

        string sourceName = source.GetName(ship.FactionOwnerID);
        if (!MovePlanner.TryBuildMoveActions(ship, source, out var moveActions, out string moveReason, now))
            return false;

        if (moveActions.Count > 0)
        {
            string text = $"Refuelling at {sourceName} first: {why}";
            ShipLogBook.Append(ship, now, ShipLogKind.Own, text + ".");
            result = PlanResult.Continue(moveActions, text);
            return true;
        }

        // Alongside the source. The RefuelAt order's transfer pair, which fills the tank.
        if (!FuelSituation.TryGetFuelMass(ship, out var fuel, out _, out _))
            return false;
        var (primary, secondary) = CargoTransferOrder.CreateRefuelPair(
            ship.FactionOwnerID, receiver: ship, supplier: source, fuel: fuel,
            CargoTransferOrder.Conditionals.WaitTillFull);
        ship.Manager.Game.OrderHandler.HandleOrder(secondary);
        string fill = $"Refuelling at {sourceName}: {why}";
        // One line per stop: the detour already wrote "Refuelling at {source} first: ...".
        if (!ship.TryGetDataBlob<ShipLogDB>(out var log)
            || log.Entries.Count == 0
            || !log.Entries[^1].Text.StartsWith($"Refuelling at {sourceName}", StringComparison.Ordinal))
            ShipLogBook.Append(ship, now, ShipLogKind.Own, fill + ".");
        result = PlanResult.Continue(new List<EntityAction> { primary }, fill);
        return true;
    }

    /// <summary>
    /// Own colonies in this system and a fleet tanker that can fill the tank, nearest first.
    /// A source on the destination itself is left out: the trip there is the problem.
    /// </summary>
    static List<Entity> Candidates(Entity ship, ICargoable fuel, long freeUnits, Entity destination)
    {
        var found = new List<(Entity entity, double distance)>();
        var here = ship.TryGetDataBlob<PositionDB>(out var shipPos) ? shipPos.AbsolutePosition : Vector3.Zero;

        void Consider(Entity e)
        {
            if (e == null || e == ship || !e.IsValid)
                return;
            if (!e.TryGetDataBlob<CargoStorageDB>(out var store) || store.GetUnitsStored(fuel, false) < freeUnits)
                return;
            if (MoveTargeting.TryResolve(e, out var place, out _) && place == destination)
                return;
            double d = e.TryGetDataBlob<PositionDB>(out var pos) ? (pos.AbsolutePosition - here).Length() : double.MaxValue;
            found.Add((e, d));
        }

        foreach (var colony in ship.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
        {
            if (colony.FactionOwnerID == ship.FactionOwnerID)
                Consider(colony);
        }
        if (FuelSituation.TryFindFleetTanker(ship, fuel, out int tankerId, out _)
            && ship.Manager.TryGetGlobalEntityById(tankerId, out var tanker)
            && tanker.Manager == ship.Manager)
            Consider(tanker);

        found.Sort((a, b) => a.distance.CompareTo(b.distance));
        var list = new List<Entity>();
        for (int i = 0; i < found.Count && i < MaxCandidates; i++)
            list.Add(found[i].entity);
        return list;
    }
}
