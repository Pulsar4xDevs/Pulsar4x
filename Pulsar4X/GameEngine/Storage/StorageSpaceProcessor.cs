using System.Collections.Generic;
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
            CargoStorageDB cargoStorageDB = parentEntity.GetDataBlob<CargoStorageDB>();
            var instancesDB = parentEntity.GetDataBlob<ComponentInstancesDB>();
            
            //TODO: needs to be a global library not a faction library or we'll potentialy have problems with captured ships
            var cargoLibrary = parentEntity.GetFactionOwner.GetDataBlob<FactionInfoDB>().Data.CargoGoods;
            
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
            
            var randr = CalcRateAndRange(instancesDB);
            cargoStorageDB.TransferRate = randr.rate;
            cargoStorageDB.TransferRangeDv_mps = randr.range;
        }

       /// <summary>
        /// A hold was just removed from the entity because it was destroyed. Brings the store's capacity down to what the
        /// remaining holds of that cargo type add up to (working or not), dumping whatever no longer fits as salvage
        /// crates. Safe to call when the store already matches: capacity is never raised here.
        /// </summary>
        internal static void ShrinkAfterHoldLost(Entity entity, ComponentInstance lostHold)
        {
            if (!lostHold.Design.TryGetAttribute<CargoStorageAtb>(out var hold)
                || !entity.TryGetDataBlob<CargoStorageDB>(out var cargo)
                || !entity.TryGetDataBlob<ComponentInstancesDB>(out var instances)
                || !cargo.TypeStores.TryGetValue(hold.StoreTypeID, out var store))
                return;

            double capacity = 0;
            if (instances.TryGetComponentsByAttribute<CargoStorageAtb>(out var holds))
            {
                foreach (var other in holds)
                {
                    var atb = other.Design.GetAttribute<CargoStorageAtb>();
                    if (atb.StoreTypeID == hold.StoreTypeID)
                        capacity += atb.MaxVolume;
                }
            }
            if (capacity >= store.MaxVolume)
                return;

            var cargoLibrary = entity.GetFactionOwner.GetDataBlob<FactionInfoDB>().Data.CargoGoods;
            cargo.ChangeMaxVolume(hold.StoreTypeID, capacity - store.MaxVolume, cargoLibrary);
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

        internal static (int rate, double range) CalcRateAndRange(ComponentInstancesDB instancesDB)
        {
            double rate = 0;
            double range = 0;
            
            int i = 0;
            if (instancesDB.TryGetComponentsByAttribute<CargoTransferAtb>(out List<ComponentInstance> componentTransferInstances))
            {
                foreach (var instance in componentTransferInstances)
                {
                    var design = instance.Design;
                    if (!design.HasAttribute<CargoTransferAtb>())
                        continue;

                    var atbdata = design.GetAttribute<CargoTransferAtb>();
                    if (instance.IsWorking)
                    {
                        rate += atbdata.TransferRate_kgs;
                        range += atbdata.TransferRange_ms;
                        i++;
                    }
                }
            }
            int finalRate = (int)rate;
            double finalRange = range / i;
            return (finalRate, finalRange);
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

        public static (int rate, double range) CalcRateAndRange(ShipDesign shipDesign)
        {
            double rate = 0;
            double range = 0;
            int i = 0;
            foreach (var component in shipDesign.Components)
            {
                if (component.design.HasAttribute<CargoTransferAtb>())
                {
                    var atbdata = component.design.GetAttribute<CargoTransferAtb>();
                    rate += atbdata.TransferRate_kgs * component.count;
                    range += atbdata.TransferRange_ms;
                    i++;
                }
            }
            int finalRate = (int)rate;
            double finalRange = range / i;
            return (finalRate, finalRange);
        }
    }
}


