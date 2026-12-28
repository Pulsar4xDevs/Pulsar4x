using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Movement;

namespace Pulsar4X.Storage;

/// <summary>
/// Concurrent transfers 1222: a ship loading or unloading at a colony of its own faction that holds its fuel tops its tank off
/// there in the same stop. The fuel goes as its own <see cref="CargoTransferOrder.CreateRefuelPair"/> transfer, run beside the
/// cargo transfer (<see cref="CargoTransferOrder.RunsAlongside"/>); both ends' rates are shared between the two
/// (<see cref="CargoTransferProcessor"/>), and the ship leaves once both are done. Fuel at a colony of another faction is bought
/// (the BuyFuel goal), so it is not taken here.
/// </summary>
public static class FuelTopOff
{
    /// <summary>The tank is full enough at this fraction, as <see cref="RefuelShipPlanner"/> reads it.</summary>
    public const double FullEnough = 0.98;

    /// <summary>
    /// Starts the colony's half of a top-off and returns the ship's half (WaitTillFull), or null when there is nothing to take:
    /// another faction's colony, a tank full enough, no fuel at the colony, or the fuel is one of <paramref name="moving"/> (the
    /// cargo already moves it).
    /// <para>At a pickup <paramref name="next"/> is where the cargo goes and <paramref name="cargoKg"/> its mass: the ship then takes
    /// only what that leg asks for (<see cref="MoveRefuelStop.UnitsForLeg"/>). With no next leg known it fills the tank.</para>
    /// </summary>
    public static CargoTransferOrder? Start(Entity ship, Entity colony, IEnumerable<ICargoable> moving, Entity? next = null, double cargoKg = 0)
    {
        if (ship.FactionOwnerID != colony.FactionOwnerID || ship.Manager?.Game == null)
            return null;
        if (!FuelSituation.TryGetFuelMass(ship, out var fuel, out var stored, out var capacity) || capacity <= 0)
            return null;
        if (stored / capacity >= FullEnough)
            return null;
        foreach (var item in moving)
            if (item != null && (item.ID == fuel.ID || (item is PackedCargo packed && packed.Contents.ID == fuel.ID)))
                return null;
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var colonyStore) || colonyStore.GetUnitsStored(fuel, false) <= 0)
            return null;
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipStore) || shipStore.GetFreeUnitSpace(fuel) <= 0)
            return null;
        // Fuel comes up on the ordinary way: a ship dropping pods from beyond its shuttles' reach takes none.
        if (SurfaceLaunch.Rate(colony, ship) <= 0)
            return null;

        long free = shipStore.GetFreeUnitSpace(fuel);
        long units = next == null ? free : MoveRefuelStop.UnitsForLeg(ship, next, cargoKg, ship.StarSysDateTime);
        if (units <= 0)
            return null;
        var (primary, secondary) = units >= free
            ? CargoTransferOrder.CreateRefuelPair(ship.FactionOwnerID, ship, colony, fuel, CargoTransferOrder.Conditionals.WaitTillFull)
            : CargoTransferOrder.CreateLoadPair(ship.FactionOwnerID, ship, colony, new List<(ICargoable item, long amount)> { (fuel, units) });
        if (!ship.Manager.Game.OrderHandler.HandleOrder(secondary))
        {
            primary.Stop(ship.StarSysDateTime);
            return null;
        }
        if (ship.TryGetDataBlob<GoalsDB>(out var goals))
            GoalMemory.NoteRefuelled(goals);
        return primary;
    }

    /// <summary>The mass of a transfer list, for <see cref="Start"/>.</summary>
    public static double MassOf(List<(ICargoable item, long amount)> lines)
    {
        double kg = 0;
        foreach (var (item, amount) in lines)
            kg += item.MassPerUnit * (double)amount;
        return kg;
    }

    /// <summary>The items of a transfer list, for <see cref="Start"/>.</summary>
    public static IEnumerable<ICargoable> ItemsOf(List<(ICargoable item, long amount)> lines)
    {
        foreach (var (item, _) in lines)
            yield return item;
    }
}
