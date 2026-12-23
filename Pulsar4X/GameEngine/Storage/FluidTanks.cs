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
        /// smallest free tanks in order until they are held, or the smallest single tank that holds them when that is less room,
        /// so a fluid wastes as little room as it can and leaves a big tank (a treatment plant's basin) to a big fluid.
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
                // The smallest tanks, in order, until they hold it; or the smallest single tank that holds it, when that is less
                // room. So 200 m³ of oxygen takes two 100 m³ tanks, not a treatment plant's 2,400 m³ basin.
                int fit = free.FindIndex(v => v >= volume - 1e-9);
                double run = 0;
                int count = 0;
                while (count < free.Count && run < volume - 1e-9)
                    run += free[count++];
                if (fit >= 0 && (free[fit] <= run || run < volume - 1e-9))
                    free.RemoveAt(fit);
                else
                    free.RemoveRange(0, count);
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
