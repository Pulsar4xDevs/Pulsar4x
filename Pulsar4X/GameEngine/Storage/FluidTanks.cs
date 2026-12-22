using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Storage
{
    /// <summary>
    /// Fluid tanks (industry progression plan §4.1): the <see cref="StoreTypeId"/> store is made of tanks
    /// (<see cref="TypeStore.TankSizes"/>), and each tank holds one fluid at a time. A fluid takes whole tanks, so a part-filled
    /// tank of waste water cannot take any other fluid until it is emptied. Ship fuel tanks (fuel-storage) are not fluid tanks:
    /// they stay one pooled store.
    /// </summary>
    public static class FluidTanks
    {
        public const string StoreTypeId = "fluid-storage";

        public static bool IsTankStore(string storeTypeId) => storeTypeId == StoreTypeId;

        /// <summary>
        /// Free volume, m³, the store has for <paramref name="item"/>: the store's free volume, and in a tank store no more than the
        /// tanks the other fluids leave free, less what this fluid already holds. The other fluids (in id order) each take the
        /// smallest free tank that holds them, else the largest free tank and go on, so a fluid wastes as little room as it can.
        /// </summary>
        public static double Room(TypeStore store, ICargoable item)
        {
            if (store.TankSizes is not { Count: > 0 } sizes)
                return store.FreeVolume;
            var free = sizes.Where(v => v > 0).OrderBy(v => v).ToList();
            double own = 0;
            foreach (var (id, units) in store.CurrentStoreInUnits.OrderBy(kv => kv.Key))
            {
                if (units <= 0 || !store.Cargoables.TryGetValue(id, out var cargo))
                    continue;
                double volume = units * cargo.VolumePerUnit;
                if (id == item.ID)
                {
                    own = volume;
                    continue;
                }
                while (volume > 1e-9 && free.Count > 0)
                {
                    int fit = free.FindIndex(v => v >= volume - 1e-9);
                    int take = fit >= 0 ? fit : free.Count - 1;
                    volume -= free[take];
                    free.RemoveAt(take);
                }
            }
            double room = free.Sum() - own;
            return Math.Max(0, Math.Min(store.FreeVolume, room));
        }

        /// <summary>Tanks of a fluid store: each working component that adds to it is one tank of its volume.</summary>
        internal static List<double> WorkingTanks(ComponentInstancesDB instances)
        {
            var sizes = new List<double>();
            if (instances.TryGetComponentsByAttribute<CargoStorageAtb>(out var holds))
                foreach (var instance in holds)
                    if (instance.IsWorking && instance.Design.GetAttribute<CargoStorageAtb>() is { } atb && IsTankStore(atb.StoreTypeID))
                        sizes.Add(atb.MaxVolume);
            return sizes;
        }
    }
}
