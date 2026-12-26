using System;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Industry;
using Pulsar4X.Ships;

namespace Pulsar4X.Storage
{
    public static class CargoMath
    {
        /// <summary>
        /// Whether this store may hold the item at all. A site-only facility (mounts on a planet but has
        /// no ShipCargo mount) is not freight, so a ship's hold refuses it. Colony storage is not
        /// restricted here: factory output and uninstalled facilities can still sit in a warehouse.
        /// </summary>
        public static bool Accepts(this CargoStorageDB db, ICargoable cargoItem)
        {
            var design = cargoItem switch
            {
                ComponentInstance instance => instance.Design,
                ComponentDesign d => d,
                _ => null
            };
            if (design == null || !LocalConstructionJob.IsSiteOnly(design))
                return true;
            return !(db.OwningEntity is { IsValid: true } owner && owner.HasDataBlob<ShipInfoDB>());
        }
        
        /// <summary>
        /// Add or remove cargo by volume.
        /// Ignores transfer rate. Does  not update MassVolumeDB
        /// </summary>
        /// <param name="cargoItem"></param>
        /// <param name="volume">negitive to remove cargo</param>
        /// <returns>amount of volume successfuly added or removed</returns>
        internal static double AddRemoveCargoByVolume(this CargoStorageDB db, ICargoable cargoItem, double volume)
        {
            if (volume > 0 && !db.Accepts(cargoItem))
                return 0;
            //check we're actualy capable of
            if (!db.TypeStores.ContainsKey(cargoItem.CargoTypeID))
            {
                // FIXME:
                // string errString = "Can't add or remove " + cargoItem.Name + " because this entity cannot store this type of cargo";
                // StaticRefLib.EventLog.AddPlayerEntityErrorEvent(db.OwningEntity, EventType.Storage, errString);
                return 0;
            }
            TypeStore store = db.TypeStores[cargoItem.CargoTypeID];

            double unitsToTryStore = volume / cargoItem.VolumePerUnit;
            double unitsStorable = FluidTanks.Room(store, cargoItem) / cargoItem.VolumePerUnit;

            long unitsStoring = (long)Math.Min(unitsToTryStore, unitsStorable);
            double volumeStoring = unitsStoring * cargoItem.VolumePerUnit;
            double massStoring = unitsStoring * cargoItem.MassPerUnit;

            if (unitsStoring == 0)
                return 0;
            if (!store.CurrentStoreInUnits.ContainsKey(cargoItem.ID))
            {
                store.CurrentStoreInUnits.Add(cargoItem.ID, unitsStoring);
                store.Cargoables.Add(cargoItem.ID, cargoItem);
            }
            else
            {
                store.CurrentStoreInUnits[cargoItem.ID] += unitsStoring;
            }
            DropIfEmpty(store, cargoItem.ID);
            ClearBlendIfEmpty(db, store, cargoItem);

            store.FreeVolume -= volumeStoring;
            db.TotalStoredMass += massStoring;
            PassengersMoved(db, cargoItem);

            return volumeStoring;
        }

        /// <summary>
        /// Add or removes cargo from storage,
        /// Ignores transfer rate. Does  not update MassVolumeDB
        /// </summary>
        /// <param name="cargoItem"></param>
        /// <param name="mass">kg, negitive to remove; whole units of <see cref="ICargoable.MassPerUnit"/> are moved</param>
        /// <returns>mass succesfully added or removed</returns>
        internal static double AddRemoveCargoByMass(this CargoStorageDB db, ICargoable cargoItem, double mass)
        {
            if (mass > 0 && !db.Accepts(cargoItem))
                return 0;
            // A massless good (electricity) cannot be counted by mass.
            if (cargoItem.MassPerUnit <= 0)
                return 0;
            //check we're actualy capable of

            if (!db.TypeStores.ContainsKey(cargoItem.CargoTypeID))
            {
                // var type = StaticRefLib.StaticData.CargoTypes[cargoItem.CargoTypeID];
                // string errString = "Can't add or remove " + cargoItem.Name + " because this entity cannot even store " + type.Name + " types of cargo";
                // StaticRefLib.EventLog.AddPlayerEntityErrorEvent(db.OwningEntity,EventType.Storage, errString);
                return 0;
            }
            TypeStore store = db.TypeStores[cargoItem.CargoTypeID];


            double unitsToTryStore = mass / cargoItem.MassPerUnit;
            double unitsStorable = FluidTanks.Room(store, cargoItem) / cargoItem.VolumePerUnit;

            long unitsStoring = Convert.ToInt64(Math.Min(unitsToTryStore, unitsStorable));
            double volumeStoring = unitsStoring * cargoItem.VolumePerUnit;
            double massStoring = unitsStoring * cargoItem.MassPerUnit;

            if (unitsStoring == 0)
                return 0;
            if (!store.CurrentStoreInUnits.ContainsKey(cargoItem.ID))
            {
                store.CurrentStoreInUnits.Add(cargoItem.ID, unitsStoring);
                store.Cargoables.Add(cargoItem.ID, cargoItem);
            }
            else
            {
                store.CurrentStoreInUnits[cargoItem.ID] += unitsStoring;
            }
            DropIfEmpty(store, cargoItem.ID);
            ClearBlendIfEmpty(db, store, cargoItem);

            store.FreeVolume -= volumeStoring;
            db.TotalStoredMass += massStoring;
            PassengersMoved(db, cargoItem);

            return massStoring;
        }


        /// <summary>
        /// adds cargo by unit count. ie the minimum MassUnit.
        /// Ignores transfer rate. Does  not update MassVolumeDB
        /// </summary>
        /// <param name="cargoItem"></param>
        /// <param name="count"></param>
        /// <returns>amount succesfully added</returns>
        internal static long AddCargoByUnit(this CargoStorageDB db, ICargoable cargoItem, long count)
        {
            if (count > 0 && !db.Accepts(cargoItem))
                return 0;
            //check we're actualy capable of

            if (!db.TypeStores.ContainsKey(cargoItem.CargoTypeID))
            {
                // var type = StaticRefLib.StaticData.CargoTypes[cargoItem.CargoTypeID];
                // string errString = "Can't add or remove " + cargoItem.Name + " because this entity cannot even store " + type.Name + " types of cargo";
                // StaticRefLib.EventLog.AddPlayerEntityErrorEvent(db.OwningEntity,EventType.Storage, errString);
                return 0;
            }

            double volumePerUnit = cargoItem.VolumePerUnit;
            if (volumePerUnit == 0.0)
            {
                // var type = StaticRefLib.StaticData.CargoTypes[cargoItem.CargoTypeID];
                // string errString = "Can't add or remove " + cargoItem.Name + " because it does not have a volumetric value.";
                // StaticRefLib.EventLog.AddPlayerEntityErrorEvent(db.OwningEntity, EventType.Storage, errString);
                return 0;
            }

            double totalVolume = volumePerUnit * count;
            TypeStore store = db.TypeStores[cargoItem.CargoTypeID];

            // When it all fits, all of it goes in: dividing the volume back by the unit volume can land a hair under the
            // count (3 x 0.0002202643 / 0.0002202643 is 2.999...) and the cast would drop a unit.
            // A store kept over its capacity (a refit's part, a packed prefab on the ground) has a negative free volume: nothing more fits.
            double room = FluidTanks.Room(store, cargoItem);
            long amountToAdd = totalVolume <= room
                ? count
                : Math.Max(0, (long)(room / cargoItem.VolumePerUnit));

            // Nothing fitted: no entry is made, so a full hold does not list the item at 0.
            if (amountToAdd == 0)
                return 0;
            if (!store.CurrentStoreInUnits.ContainsKey(cargoItem.ID))
            {
                store.CurrentStoreInUnits.Add(cargoItem.ID, amountToAdd);
                store.Cargoables.Add(cargoItem.ID, cargoItem);
            }
            else
            {
                store.CurrentStoreInUnits[cargoItem.ID] += amountToAdd;
            }
            DropIfEmpty(store, cargoItem.ID);
            ClearBlendIfEmpty(db, store, cargoItem);

            store.FreeVolume -= amountToAdd * volumePerUnit;
            db.TotalStoredMass += amountToAdd * cargoItem.MassPerUnit;
            PassengersMoved(db, cargoItem);

            return amountToAdd;
        }

        /// <summary>
        /// Stores one unit whatever the free volume: used for a part a refit takes off a ship, which is never
        /// refused for lack of room. It goes into the store of its own cargo type; when that store is full the
        /// unit is kept anyway and the store runs a volume deficit until stock leaves. Returns 0 only when this
        /// entity has no store of that type at all.
        /// </summary>
        /// <summary>
        /// <see cref="AddCargoByUnitUnbounded(CargoStorageDB, ICargoable)"/> for many units: what fits goes in normally, the
        /// rest is kept over capacity. Returns 0 only when this entity has no store of that type.
        /// </summary>
        internal static long AddCargoByUnitUnbounded(this CargoStorageDB db, ICargoable cargoItem, long units)
        {
            if (units <= 0)
                return 0;
            long added = db.AddCargoByUnit(cargoItem, units);
            long rest = units - added;
            if (rest <= 0 || !db.TypeStores.TryGetValue(cargoItem.CargoTypeID, out var store))
                return added;
            if (store.CurrentStoreInUnits.ContainsKey(cargoItem.ID))
                store.CurrentStoreInUnits[cargoItem.ID] += rest;
            else
            {
                store.CurrentStoreInUnits.Add(cargoItem.ID, rest);
                store.Cargoables.Add(cargoItem.ID, cargoItem);
            }
            store.FreeVolume -= cargoItem.VolumePerUnit * rest;
            db.TotalStoredMass += cargoItem.MassPerUnit * rest;
            return units;
        }

        internal static long AddCargoByUnitUnbounded(this CargoStorageDB db, ICargoable cargoItem)
        {
            if (db.AddCargoByUnit(cargoItem, 1) >= 1)
                return 1;
            if (!db.TypeStores.TryGetValue(cargoItem.CargoTypeID, out var store))
                return 0;
            if (store.CurrentStoreInUnits.ContainsKey(cargoItem.ID))
            {
                store.CurrentStoreInUnits[cargoItem.ID] += 1;
            }
            else
            {
                store.CurrentStoreInUnits.Add(cargoItem.ID, 1);
                store.Cargoables.Add(cargoItem.ID, cargoItem);
            }
            store.FreeVolume -= cargoItem.VolumePerUnit;
            db.TotalStoredMass += cargoItem.MassPerUnit;
            return 1;
        }

        /// <summary>
        /// removes cargo by unit count, ie the minimum MassUnit;
        /// Ignores transfer rate. Does  not update MassVolumeDB
        /// </summary>
        /// <param name="cargoItem"></param>
        /// <param name="count"></param>
        /// <returns>amount successfuly removed</returns>
        internal static long RemoveCargoByUnit(this CargoStorageDB db, ICargoable cargoItem, long count)
        {
            //check we're actualy capable of
            if (!db.TypeStores.ContainsKey(cargoItem.CargoTypeID))
            {
                // var type = StaticRefLib.StaticData.CargoTypes[cargoItem.CargoTypeID];
                // string errString = "Can't add or remove " + cargoItem.Name + " because this entity cannot even store " + type.Name + " types of cargo";
                // StaticRefLib.EventLog.AddPlayerEntityErrorEvent(db.OwningEntity, EventType.Storage, errString);
                return 0;
            }

            double volumePerUnit = cargoItem.VolumePerUnit;
            double totalVolume = volumePerUnit * count;
            TypeStore store = db.TypeStores[cargoItem.CargoTypeID];
            if (!store.CurrentStoreInUnits.ContainsKey(cargoItem.ID))
            {
                return 0;
            }

            long amountInStore = store.CurrentStoreInUnits[cargoItem.ID];
            long amountToRemove = Math.Min(count, amountInStore);

            store.CurrentStoreInUnits[cargoItem.ID] -= amountToRemove;
            store.FreeVolume += amountToRemove * volumePerUnit;
            db.TotalStoredMass -= amountToRemove * cargoItem.MassPerUnit;

            DropIfEmpty(store, cargoItem.ID);
            ClearBlendIfEmpty(db, store, cargoItem);
            PassengersMoved(db, cargoItem);

            return amountToRemove;
        }

        /// <summary>
        /// Removes an item's entry once it holds no units, so an emptied item is not kept (and listed) at 0.
        /// Only the entry goes: free volume and mass are the caller's to settle.
        /// </summary>
        internal static void DropIfEmpty(TypeStore store, int cargoID)
        {
            if (store.CurrentStoreInUnits.TryGetValue(cargoID, out var units) && units == 0)
            {
                store.CurrentStoreInUnits.Remove(cargoID);
                store.Cargoables.Remove(cargoID);
            }
        }

        /// <summary>
        /// Drops a blended good's share map once its pile is empty, so a later plain add takes the material's default blend
        /// instead of inheriting the old pile's (industry progression plan §4.2).
        /// </summary>
        internal static void ClearBlendIfEmpty(CargoStorageDB db, TypeStore store, ICargoable cargoItem)
        {
            if (db.BlendMaps.Count > 0 && !store.CurrentStoreInUnits.ContainsKey(cargoItem.ID) && cargoItem.UniqueID != null)
                db.BlendMaps.Remove(cargoItem.UniqueID);
        }

        /// <summary>
        /// People in a ship's passenger store draw life support like crew: rebook it when passengers board or leave.
        /// </summary>
        static void PassengersMoved(CargoStorageDB db, ICargoable cargoItem)
        {
            if (cargoItem is Pulsar4X.Colonies.SpeciesCargo && db.OwningEntity != null)
                ShipCrew.RefreshLifeSupport(db.OwningEntity);
        }


        /// <summary>
        /// Gives the amount of volume taken up by a given cargoItem
        /// </summary>
        /// <param name="db"></param>
        /// <param name="cargoItem"></param>
        /// <returns></returns>
        public static double GetVolumeStored(this CargoStorageDB db, ICargoable cargoItem, bool includeEscro)
        {
            if (!db.TypeStores.ContainsKey(cargoItem.CargoTypeID))
                return 0.0;
            if (!db.TypeStores[cargoItem.CargoTypeID].CurrentStoreInUnits.ContainsKey(cargoItem.ID))
                return 0.0;
            long units = Math.Max(0, db.TypeStores[cargoItem.CargoTypeID].CurrentStoreInUnits[cargoItem.ID]);
            if (includeEscro)
            {
                units += GetUnitCountInEscro(db, cargoItem);
            }
            return units * cargoItem.VolumePerUnit;
        }

        /// <summary>
        /// Gives the amount of mass stored for a given item
        /// </summary>
        /// <param name="cargoItem"></param>
        /// <returns></returns>
        public static double GetMassStored(this CargoStorageDB db,ICargoable cargoItem, bool includeEscro)
        {
            if (!db.TypeStores.ContainsKey(cargoItem.CargoTypeID))
                return 0.0;
            if (!db.TypeStores[cargoItem.CargoTypeID].CurrentStoreInUnits.ContainsKey(cargoItem.ID))
                return 0.0;
            long units = Math.Max(0, db.TypeStores[cargoItem.CargoTypeID].CurrentStoreInUnits[cargoItem.ID]);

            if (includeEscro)
            {
                units += GetUnitCountInEscro(db, cargoItem);
            }
            
            return units * cargoItem.MassPerUnit;
        }

        public static long GetUnitCountInEscro(CargoStorageDB db, ICargoable cargoItem)
        {
            long unitCount = 0;
            foreach (var transferData in db.EscroItems)
            {
                if(db.OwningEntity == transferData.PrimaryStorageDB.OwningEntity || db.OwningEntity == transferData.SecondaryStorageDB.OwningEntity)//I think this is wrong
                {
                    foreach (var tup in transferData.EscroHeldInPrimary)
                    {
                        if (tup.item.ID == cargoItem.ID)
                        {
                            unitCount += tup.count;
                            break;
                        }
                    }
                    foreach (var tup in transferData.EscroHeldInSecondary)
                    {
                        if (tup.item.ID == cargoItem.ID)
                        {
                            unitCount += tup.count;
                            break;
                        }
                    }
                }   
            }
            return unitCount;
        }

        /// <summary>
        /// Gives the max amount of mass storeable for a given item
        /// </summary>
        /// <param name="cargoItem"></param>
        /// <returns></returns>
        internal static double GetMassMax(this CargoStorageDB db,ICargoable cargoItem)
        {
            if (!db.TypeStores.ContainsKey(cargoItem.CargoTypeID))
                return 0.0;
            if (!db.TypeStores[cargoItem.CargoTypeID].CurrentStoreInUnits.ContainsKey(cargoItem.ID))
                return 0.0;
            var volume = Math.Max(0, db.TypeStores[cargoItem.CargoTypeID].MaxVolume);

            return volume / cargoItem.VolumePerUnit;
        }

        /// <summary>
        /// Units of a component design in this store, counting both storage forms: stacked by the design's own ID
        /// and individual <see cref="ComponentInstance"/> entries of that design (what a factory produces: one
        /// entry per part, each with its own ID). Everything else falls back to <see cref="GetUnitsStored"/>.
        /// </summary>
        public static long GetUnitsStoredByDesign(this CargoStorageDB db, ICargoable cargoItem, bool includeEscro = false)
        {
            long units = db.GetUnitsStored(cargoItem, includeEscro);
            if (cargoItem is not ComponentDesign design)
                return units;
            // A sum does not need InstancesOf's id order, and that sorted copy was made on every stock read.
            if (!db.TypeStores.TryGetValue(design.CargoTypeID, out var store))
                return units;
            foreach (var (id, cargoable) in store.Cargoables)
            {
                if (cargoable is ComponentInstance instance && instance.Design != null
                    && (ReferenceEquals(instance.Design, design) || instance.Design.UniqueID == design.UniqueID)
                    && store.CurrentStoreInUnits.TryGetValue(id, out var count) && count > 0)
                    units += count;
            }
            return units;
        }

        /// <summary>
        /// Removes up to <paramref name="count"/> units of a component design from either storage form: the stack
        /// kept under the design's ID first, then individual instances of that design (lowest ID first).
        /// Other items are removed as stacks. Returns the number removed.
        /// </summary>
        public static long RemoveUnitsByDesign(this CargoStorageDB db, ICargoable cargoItem, long count)
        {
            if (count <= 0)
                return 0;
            long removed = db.RemoveCargoByUnit(cargoItem, count);
            if (cargoItem is not ComponentDesign design)
                return removed;
            foreach (var (instance, units) in InstancesOf(db, design))
            {
                if (removed >= count)
                    break;
                removed += db.RemoveCargoByUnit(instance, Math.Min(units, count - removed));
            }
            return removed;
        }

        internal static System.Collections.Generic.List<(ComponentInstance instance, long units)> InstancesOf(CargoStorageDB db, ComponentDesign design)
        {
            var found = new System.Collections.Generic.List<(ComponentInstance, long)>();
            if (!db.TypeStores.ContainsKey(design.CargoTypeID))
                return found;
            var store = db.TypeStores[design.CargoTypeID];
            foreach (var (id, cargoable) in store.Cargoables.OrderBy(kv => kv.Key))
            {
                if (cargoable is ComponentInstance instance && instance.Design != null
                    && (ReferenceEquals(instance.Design, design) || instance.Design.UniqueID == design.UniqueID)
                    && store.CurrentStoreInUnits.TryGetValue(id, out var units) && units > 0)
                    found.Add((instance, units));
            }
            return found;
        }

        /// <summary>
        /// Gives the amount of units that are stored of a given item
        /// </summary>
        /// <param name="cargoItem"></param>
        /// <returns></returns>
        public static long GetUnitsStored(this CargoStorageDB db,ICargoable cargoItem, bool includeEscro)
        {
            if (!db.TypeStores.ContainsKey(cargoItem.CargoTypeID))
                return 0;
            if (!db.TypeStores[cargoItem.CargoTypeID].CurrentStoreInUnits.ContainsKey(cargoItem.ID))
                return 0;
            long units = Math.Max(0, db.TypeStores[cargoItem.CargoTypeID].CurrentStoreInUnits[cargoItem.ID]);
            if(includeEscro)
                units += GetUnitCountInEscro(db, cargoItem);
            return units;
        }

        /// <summary>
        /// Returns the amount of free mass for a given cargoItem
        /// (mass = density * volume)
        /// </summary>
        /// <param name="cargoItem"></param>
        /// <returns></returns>
        public static double GetFreeMass(this CargoStorageDB db, ICargoable cargoItem)
        {
            var type = cargoItem.CargoTypeID;
            if (!db.TypeStores.ContainsKey(type) || !db.Accepts(cargoItem))
                return 0;
            return FluidTanks.Room(db.TypeStores[type], cargoItem) / cargoItem.VolumePerUnit * cargoItem.MassPerUnit;
        }

        /// <summary>
        /// Returns the amount of free volume for a given cargoItem
        /// (volume = mass / density)
        /// </summary>
        /// <param name="cargoItem"></param>
        /// <returns></returns>
        public static double GetFreeVolume(this CargoStorageDB db, ICargoable cargoItem)
        {
            var type = cargoItem.CargoTypeID;
            if (!db.TypeStores.ContainsKey(type) || !db.Accepts(cargoItem))
                return 0;
            return FluidTanks.Room(db.TypeStores[type], cargoItem);
        }

        public static double GetMaxVolume(this CargoStorageDB db, ICargoable cargoItem)
        {
            var type = cargoItem.CargoTypeID;
            if(!db.TypeStores.ContainsKey(type))
                return 0;
            return db.TypeStores[type].MaxVolume;
        }

        /// <summary>
        /// Returns the amount of free mass for a given cargoType
        /// escro items are included in this
        /// (volume = mass / density)
        /// </summary>
        /// <param name="cargoItem"></param>
        /// <returns></returns>
        public static double GetFreeVolume(this CargoStorageDB db, string cargoType)
        {
            if (!db.TypeStores.ContainsKey(cargoType))
                return 0;
            return db.TypeStores[cargoType].FreeVolume;
        }

        /// <summary>
        /// Returns the amount of free space in units for a given cargoItem
        /// escro items are included in this
        /// (space = freeVolume / VolumePerUnit)
        /// </summary>
        /// <param name="cargoItem"></param>
        /// <returns>Number of items we can store</returns>
        public static long GetFreeUnitSpace(this CargoStorageDB db, ICargoable cargoItem, bool includeEscro = true)
        {
            var type = cargoItem.CargoTypeID;
            if (!db.TypeStores.ContainsKey(type) || !db.Accepts(cargoItem))
                return 0;
            long items = (long)(FluidTanks.Room(db.TypeStores[type], cargoItem) / cargoItem.VolumePerUnit);
            if(includeEscro)
                items -= GetUnitCountInEscro(db, cargoItem);
            return items;
        }

        /// <summary>
        /// Changes a store's capacity. When it shrinks below what is stored, random cargo kinds are taken out until it fits again
        /// (only as many units as the overflow needs). On a ship or station in space part of what was taken out survives as salvage
        /// crates other ships can collect (see <see cref="CargoCrates"/>); the rest is destroyed. A colony just loses it.
        /// TODO: cargoLibrary should be a global library not just a faction one, or we'll have problems from captured ships.
        /// </summary>
        /// <param name="typeID">cargo typeID</param>
        /// <param name="volumeChange">positive to add volume, negitive to remove volume</param>
        /// <param name="cargoLibrary">TODO this should be a global library not a faction library I think</param>
        internal static void ChangeMaxVolume(this CargoStorageDB db, string typeID, double volumeChange, CargoDefinitionsLibrary cargoLibrary)
        {
            var type = db.TypeStores[typeID];
            type.MaxVolume += volumeChange;
            type.FreeVolume += volumeChange;
            if (type.MaxVolume < 0)
                type.MaxVolume = 0; // a store cannot have less than no room

            // Only a store that shrank throws out what no longer fits. One kept over its capacity on purpose (a refit's part, packed
            // prefabs on a colony's ground) stays so when its capacity is recounted or grows.
            if (type.FreeVolume >= 0 || volumeChange >= 0)
                return;

            var owner = db.OwningEntity;
            var mgr = owner.Manager;
            var lost = new System.Collections.Generic.List<(ICargoable item, long units)>();
            var indexlist = type.CurrentStoreInUnits.Where(kv => kv.Value > 0).Select(kv => kv.Key).OrderBy(id => id).ToList();
            // Nothing (left) to dump, e.g. an empty store whose free volume was already short: stop instead of picking from an empty list.
            while (type.FreeVolume < 0 && indexlist.Count > 0)
            {
                var cargoID = indexlist[mgr.RNGNext(indexlist.Count)];
                indexlist.Remove(cargoID);
                ICargoable? cargoItem = null;
                if (type.Cargoables.ContainsKey(cargoID))
                    cargoItem = type.Cargoables[cargoID];
                else
                {
                    try { cargoItem = cargoLibrary.GetAny(cargoID); }
                    catch (System.Collections.Generic.KeyNotFoundException) { }
                }
                if (cargoItem == null)
                    continue;

                long unitsStored = type.CurrentStoreInUnits[cargoID];
                double overflow = -type.FreeVolume;
                long needed = cargoItem.VolumePerUnit > 0 ? (long)Math.Ceiling(overflow / cargoItem.VolumePerUnit) : unitsStored;
                long removed = db.RemoveCargoByUnit(cargoItem, Math.Min(unitsStored, Math.Max(1, needed)));
                if (removed > 0)
                    lost.Add((cargoItem, removed));
            }
            if (type.FreeVolume < 0)
                type.FreeVolume = type.CurrentStoreInUnits.Values.Any(units => units > 0) ? 0 : type.MaxVolume;

            if (lost.Count > 0)
            {
                CargoCrates.SpawnFromLoss(owner, lost);
                CargoTransferProcessor.UpdateMassFuelAndDeltaV(owner);
            }
        }

        internal static bool HasSpecificEntity(this CargoStorageDB storeDB, CargoAbleTypeDB item)
        {
            if (storeDB.TypeStores[item.CargoTypeID].Cargoables.ContainsKey(item.ID))
                return true;

            return false;
        }
    }
}