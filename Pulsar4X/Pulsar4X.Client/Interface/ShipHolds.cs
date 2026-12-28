using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// A ship's stores split the way a player reads them: fuel tanks and batteries are not cargo holds, so a full tank does
/// not read as a full hold.
/// </summary>
internal static class ShipHolds
{
    public const string FuelStore = "fuel-storage";
    public const string BatteryStore = "battery-storage";

    /// <summary>The stores that carry cargo: everything but fuel tanks and batteries.</summary>
    public static IEnumerable<CargoTypeStoreView> Cargo(CargoStorageView? storage)
        => storage?.Stores.Where(s => s.TypeId != FuelStore && s.TypeId != BatteryStore) ?? Enumerable.Empty<CargoTypeStoreView>();

    /// <summary>Volume used and volume there is across the cargo holds.</summary>
    public static (double Used, double Max) CargoVolume(CargoStorageView? storage)
    {
        double max = 0, free = 0;
        foreach (var s in Cargo(storage))
        {
            max += s.MaxVolume;
            free += s.FreeVolume;
        }
        return (max - free, max);
    }

    /// <summary>Mass of the cargo aboard, fuel and charge left out.</summary>
    public static double CargoMassKg(CargoStorageView? storage)
        => Cargo(storage).SelectMany(s => s.Items).Sum(i => i.MassStoredKg);
}
