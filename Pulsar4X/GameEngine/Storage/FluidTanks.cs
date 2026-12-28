using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;

namespace Pulsar4X.Storage
{
    /// <summary>
    /// One fluid tank of a fluid store: a working component that adds fluid storage (a Fluid Tank, a Fluid Tank Farm or a
    /// treatment plant's holding basin). <see cref="ReservedGoodId"/> is the fluid the tank is set to store, or null for Any.
    /// </summary>
    public class FluidTankSlot
    {
        /// <summary>The <see cref="ComponentInstance.ID"/> of the tank.</summary>
        public int InstanceId;
        public double Volume;
        /// <summary>UniqueID of the only fluid this tank takes, or null when it takes any fluid (Any).</summary>
        public string? ReservedGoodId;

        public FluidTankSlot Clone() => new() { InstanceId = InstanceId, Volume = Volume, ReservedGoodId = ReservedGoodId };
    }

    /// <summary>
    /// Fluid tanks (industry progression plan §4.1): the <see cref="StoreTypeId"/> store is made of tanks
    /// (<see cref="TypeStore.TankSizes"/>), and each tank holds one fluid at a time. A fluid takes whole tanks, so a part-filled
    /// tank of waste water cannot take any other fluid until it is emptied. Ship fuel tanks (fuel-storage) are not fluid tanks:
    /// they stay one pooled store.
    /// <para>
    /// Per-tank fluid selector: each tank is set to Any (the default: any fluid, as before) or to one fluid. A tank set to a
    /// fluid only ever holds that fluid. Each fluid fills the tanks set to it first, then takes Any tanks; a fluid no tank is
    /// set to only uses Any tanks. A treatment plant's holding basin is set to Waste Water unless the player changes it, so
    /// clean water does not take the waste-water buffer.
    /// </para>
    /// </summary>
    public static class FluidTanks
    {
        public const string StoreTypeId = "fluid-storage";
        public const string WasteWaterId = "waste-water";
        const string TreatmentTemplateId = "waste-water-treatment";

        public static bool IsTankStore(string storeTypeId) => storeTypeId == StoreTypeId;

        /// <summary>True when the component is a fluid tank: it adds fluid storage.</summary>
        public static bool IsTank(ComponentInstance instance)
            => instance.Design.TryGetAttribute<CargoStorageAtb>(out var atb) && IsTankStore(atb.StoreTypeID);

        /// <summary>
        /// The fluid the tank is set to store, or null for Any. A tank never set follows its default: Waste Water for a
        /// treatment plant's holding basin, Any for every other tank.
        /// </summary>
        public static string? ReservationOf(ComponentInstance instance)
        {
            if (instance.FluidTankGood != null)
                return instance.FluidTankGood.Length == 0 ? null : instance.FluidTankGood;
            return instance.Design.TemplateID == TreatmentTemplateId ? WasteWaterId : null;
        }

        /// <summary>The fluids a fluid tank can be set to store: every fluid-storage good, by name.</summary>
        public static List<ICargoable> Fluids(FactionDataStore data)
            => data.CargoGoods.GetAll().Values
                .Where(g => g.CargoTypeID == StoreTypeId && g is not ComponentInstance and not ComponentDesign)
                .OrderBy(g => g.Name, StringComparer.Ordinal)
                .ToList();

        /// <summary>
        /// Free volume, m³, the store has for <paramref name="item"/>: the store's free volume, and in a tank store no more than the
        /// tanks the other fluids leave free, less what this fluid already holds. The other fluids (in id order) each take the
        /// smallest free tanks in order until they are held, or the smallest single tank that holds them when that is less room,
        /// so a fluid wastes as little room as it can and leaves a big tank (a treatment plant's basin) to a big fluid.
        /// Tanks set to one fluid only count for that fluid.
        /// </summary>
        public static double Room(TypeStore store, ICargoable item) => Math.Max(0, RawRoom(store, item));

        /// <summary>As <see cref="Room"/>, but negative when what is stored no longer fits (after a tank was set to another fluid or lost).</summary>
        internal static double RawRoom(TypeStore store, ICargoable item)
        {
            var sizes = store.TankSizes;
            if (sizes is not { Count: > 0 } && store.Tanks is not { Count: > 0 })
                return store.FreeVolume;

            var dedicated = new List<double>();
            var any = new List<double>();
            var reservedFor = new Dictionary<string, List<double>>();
            if (store.Tanks is { Count: > 0 } slots)
            {
                foreach (var slot in slots)
                {
                    if (slot.Volume <= 0)
                        continue;
                    if (slot.ReservedGoodId == null)
                        any.Add(slot.Volume);
                    else if (slot.ReservedGoodId == item.UniqueID)
                        dedicated.Add(slot.Volume);
                    else
                    {
                        if (!reservedFor.TryGetValue(slot.ReservedGoodId, out var list))
                            reservedFor[slot.ReservedGoodId] = list = new List<double>();
                        list.Add(slot.Volume);
                    }
                }
            }
            else
            {
                any.AddRange((sizes ?? new List<double>()).Where(v => v > 0));
            }
            dedicated.Sort();
            any.Sort();

            double own = 0;
            var others = new List<(string uid, double volume)>();
            foreach (var (id, units) in store.CurrentStoreInUnits.OrderBy(kv => kv.Key))
            {
                if (units <= 0 || !store.Cargoables.TryGetValue(id, out var cargo))
                    continue;
                double volume = units * cargo.VolumePerUnit;
                if (id == item.ID)
                    own = volume;
                else
                    others.Add((cargo.UniqueID, volume));
            }

            // Other fluids fill the tanks set to them first; what is left over takes Any tanks.
            foreach (var (uid, volume) in others)
            {
                double rest = volume;
                if (reservedFor.TryGetValue(uid, out var mine))
                {
                    mine.Sort();
                    rest = volume - mine.Sum();
                }
                if (rest > 1e-9)
                    Claim(any, rest);
            }

            // This fluid fills the tanks set to it first; the rest of it sits in Any tanks.
            double dedicatedRoom = dedicated.Sum();
            double ownInAny = Math.Max(0, own - dedicatedRoom);
            double room = Math.Max(0, dedicatedRoom - own) + any.Sum() - ownInAny;
            return Math.Min(store.FreeVolume, room);
        }

        /// <summary>
        /// Takes the tanks a fluid of <paramref name="volume"/> holds out of <paramref name="free"/> (sorted ascending): the smallest
        /// tanks, in order, until they hold it; or the smallest single tank that holds it, when that is less room. So 200 m³ of
        /// oxygen takes two 100 m³ tanks, not a treatment plant's 2,400 m³ basin.
        /// </summary>
        static void Claim(List<double> free, double volume)
        {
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

        internal static FluidTankSlot SlotOf(ComponentInstance instance, double volume)
            => new() { InstanceId = instance.ID, Volume = volume, ReservedGoodId = ReservationOf(instance) };

        /// <summary>Tanks of a fluid store: each working component that adds to it is one tank of its volume.</summary>
        internal static List<double> WorkingTanks(ComponentInstancesDB instances)
            => WorkingSlots(instances).Select(s => s.Volume).ToList();

        /// <summary>Each working fluid tank of the entity, with the fluid it is set to store.</summary>
        internal static List<FluidTankSlot> WorkingSlots(ComponentInstancesDB instances)
        {
            var slots = new List<FluidTankSlot>();
            if (instances.TryGetComponentsByAttribute<CargoStorageAtb>(out var holds))
                foreach (var instance in holds)
                    if (instance.IsWorking && instance.Design.GetAttribute<CargoStorageAtb>() is { } atb && IsTankStore(atb.StoreTypeID))
                        slots.Add(new FluidTankSlot { InstanceId = instance.ID, Volume = atb.MaxVolume, ReservedGoodId = ReservationOf(instance) });
            return slots;
        }

        /// <summary>Rebuilds the fluid store's tank list (sizes and settings) from the entity's working tanks.</summary>
        public static void Refresh(Entity entity)
        {
            if (!entity.TryGetDataBlob<CargoStorageDB>(out var cargo) || !entity.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                return;
            if (!cargo.TypeStores.TryGetValue(StoreTypeId, out var store))
                return;
            var slots = WorkingSlots(instances);
            store.Tanks = slots;
            store.TankSizes = slots.Select(s => s.Volume).ToList();
        }

        /// <summary>
        /// Sets what the fluid tank <paramref name="instanceId"/> on <paramref name="holder"/> stores: null or empty for Any, else a
        /// fluid-storage good's UniqueID. Refused when a stored fluid would no longer fit (for example setting a tank that holds
        /// waste water to Water): empty it first. Returns null when set, else the refusal.
        /// </summary>
        public static string? SetReservation(Entity holder, int instanceId, string? goodId)
        {
            if (!holder.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                return "That fluid tank is not installed here.";
            var tank = instances.AllComponents.Values.FirstOrDefault(c => c.ID == instanceId);
            if (tank == null)
                return "That fluid tank is not installed here.";
            if (!IsTank(tank))
                return tank.Design.Name + " is not a fluid tank.";
            if (!holder.TryGetDataBlob<CargoStorageDB>(out var cargo) || !cargo.TypeStores.TryGetValue(StoreTypeId, out var store))
                return "There is no fluid storage here.";

            string? wanted = string.IsNullOrEmpty(goodId) ? null : goodId;
            if (wanted != null)
            {
                if (!holder.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info))
                    return "Unknown owner.";
                if (!Fluids(info.Data).Any(f => f.UniqueID == wanted))
                    return "Fluid tanks cannot be set to store that.";
            }

            string? before = tank.FluidTankGood;
            // "" is Any, even for a holding basin whose default is Waste Water.
            tank.FluidTankGood = wanted ?? "";
            Refresh(holder);

            foreach (var (id, units) in store.CurrentStoreInUnits)
            {
                if (units <= 0 || !store.Cargoables.TryGetValue(id, out var stored))
                    continue;
                if (RawRoom(store, stored) < -1e-6)
                {
                    tank.FluidTankGood = before;
                    Refresh(holder);
                    return $"The fluid tanks would no longer hold the {stored.Name} stored here. Empty some first.";
                }
            }
            return null;
        }
    }
}
