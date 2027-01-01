using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;

namespace Pulsar4X.Storage
{
    public static class StorageSpaceProcessor
    {
       internal static void RecalcVolumeCapacityAndRates(Entity parentEntity)
        {
            if (!parentEntity.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            if (!parentEntity.TryGetDataBlob<ComponentInstancesDB>(out var instancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            
            //TODO: needs to be a global library not a faction library or we'll potentialy have problems with captured ships
            if (!parentEntity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var cargoLibrary = factionInfoDB.Data.CargoGoods;
            
            foreach (var kvp in CalculatedMaxStorage(instancesDB))
            {
                if(!cargoStorageDB.TypeStores.ContainsKey(kvp.Key))
                    cargoStorageDB.TypeStores.Add(kvp.Key, new TypeStore(kvp.Value));
                else
                {
                    var stor = cargoStorageDB.TypeStores[kvp.Key];
                    var dif = kvp.Value - stor.MaxVolume;
                    cargoStorageDB.ChangeMaxVolume(kvp.Key, dif, cargoLibrary);
                }
            }
            if (cargoStorageDB.TypeStores.TryGetValue(FluidTanks.StoreTypeId, out var tanks))
            {
                var slots = FluidTanks.WorkingSlots(instancesDB);
                tanks.Tanks = slots;
                tanks.TankSizes = slots.Select(s => s.Volume).ToList();
            }
            
            cargoStorageDB.SetTransferBays(WorkingBays(instancesDB));
        }

        /// <summary>Sets the entity's transfer rate and range from the working bays it has now.</summary>
        internal static void RefreshTransferBays(Entity entity)
        {
            if (entity.TryGetDataBlob<CargoStorageDB>(out var cargo) && entity.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                cargo.SetTransferBays(WorkingBays(instances));
        }

        /// <summary>
        /// A hold was just removed from the entity (taken off or destroyed). Brings the store's capacity down to what the
        /// remaining holds of that cargo type add up to (working or not), dumping whatever no longer fits as salvage
        /// crates. Capacity is never raised here.
        /// </summary>
        internal static void ShrinkAfterHoldLost(Entity entity, string storeTypeId)
        {
            if (!entity.TryGetDataBlob<CargoStorageDB>(out var cargo)
                || !entity.TryGetDataBlob<ComponentInstancesDB>(out var instances)
                || !cargo.TypeStores.TryGetValue(storeTypeId, out var store))
                return;
            if (FluidTanks.IsTankStore(storeTypeId))
                FluidTanks.Refresh(entity);

            double capacity = 0;
            if (instances.TryGetComponentsByAttribute<CargoStorageAtb>(out var holds))
            {
                foreach (var other in holds)
                {
                    var atb = other.Design.GetAttribute<CargoStorageAtb>();
                    if (atb.StoreTypeID == storeTypeId)
                        capacity += atb.MaxVolume;
                }
            }
            if (capacity >= store.MaxVolume)
                return;

            if (!entity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var getFactionOwnerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var cargoLibrary = getFactionOwnerFactionInfoDB.Data.CargoGoods;
            cargo.ChangeMaxVolume(storeTypeId, capacity - store.MaxVolume, cargoLibrary);
        }

        internal static Dictionary<string, double> CalculatedMaxStorage(ComponentInstancesDB instancesDB )
        {         
            Dictionary<string, double> calculatedMaxStorage = new ();
            if( instancesDB.TryGetComponentsByAttribute<CargoStorageAtb>(out var componentInstances))
            {

                foreach (var instance in componentInstances)
                {
                    var design = instance.Design;
                    var atbdata = design.GetAttribute<CargoStorageAtb>();

                    if (instance.IsWorking)
                    {
                        if(!calculatedMaxStorage.ContainsKey(atbdata.StoreTypeID))
                            calculatedMaxStorage[atbdata.StoreTypeID] = atbdata.MaxVolume;
                        else
                            calculatedMaxStorage[atbdata.StoreTypeID] += atbdata.MaxVolume;
                    }
                }
            }
            return calculatedMaxStorage;
        }

        /// <summary>Each working transfer bay, in instance order.</summary>
        internal static List<TransferBay> WorkingBays(ComponentInstancesDB instancesDB)
        {
            var bays = new List<TransferBay>();
            if (instancesDB.TryGetComponentsByAttribute<CargoTransferAtb>(out List<ComponentInstance> componentTransferInstances))
            {
                foreach (var instance in componentTransferInstances)
                {
                    var design = instance.Design;
                    if (!instance.IsWorking || !design.HasAttribute<CargoTransferAtb>())
                        continue;
                    var atbdata = design.GetAttribute<CargoTransferAtb>();
                    bays.Add(atbdata.Bay);
                }
            }
            return bays;
        }

        /// <summary>
        /// The entity's transfer rate (kg/s, the sum of its working bays) and range (m/s, the longest of them); with no working bay
        /// the <see cref="CargoStorageDB"/> defaults (1 kg/s at 100 m/s).
        /// </summary>
        internal static (double rate, double range) CalcRateAndRange(ComponentInstancesDB instancesDB)
            => Combine(WorkingBays(instancesDB));

        /// <summary>Sum of the rates and longest range of <paramref name="bays"/>; the defaults with none.</summary>
        public static (double rate, double range) Combine(IReadOnlyList<TransferBay> bays)
        {
            if (bays.Count == 0)
                return (CargoStorageDB.DefaultTransferRate, CargoStorageDB.DefaultTransferRangeDv_mps);
            double rate = 0, range = 0;
            foreach (var bay in bays)
            {
                rate += bay.RateKgS;
                range = System.Math.Max(range, bay.RangeDv_mps);
            }
            return (rate, range);
        }

        public static Dictionary<string, double> CalculatedMaxStorage(ShipDesign shipDesign)
        {         
            Dictionary<string, double> calculatedMaxStorage = new ();
            foreach (var component in shipDesign.Components)
            {
                if (component.design.HasAttribute<CargoStorageAtb>())
                {
                    var atbdata = component.design.GetAttribute<CargoStorageAtb>();
                    if (!calculatedMaxStorage.ContainsKey(atbdata.StoreTypeID))
                        calculatedMaxStorage[atbdata.StoreTypeID] = atbdata.MaxVolume;
                    else
                        calculatedMaxStorage[atbdata.StoreTypeID] += atbdata.MaxVolume;
                }
            }
            return calculatedMaxStorage;
        }

        /// <summary>Each shuttlebay of the design, one entry per instance (a row of 2 counts twice).</summary>
        public static List<TransferBay> DesignBays(ShipDesign shipDesign)
        {
            var bays = new List<TransferBay>();
            foreach (var component in shipDesign.Components)
            {
                if (!component.design.HasAttribute<CargoTransferAtb>())
                    continue;
                var atbdata = component.design.GetAttribute<CargoTransferAtb>();
                for (int n = 0; n < component.count; n++)
                    bays.Add(atbdata.Bay);
            }
            return bays;
        }

        /// <summary>The design's transfer rate and range as a built ship's with every bay working (see the entity overload).</summary>
        public static (double rate, double range) CalcRateAndRange(ShipDesign shipDesign)
            => Combine(DesignBays(shipDesign));

    }
}


