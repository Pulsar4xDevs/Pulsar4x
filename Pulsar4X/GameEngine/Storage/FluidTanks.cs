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

    /// <summary>What one tank holds in <see cref="FluidTanks.Allocate"/>.</summary>
    public class FluidTankContents
    {
        public FluidTankSlot Slot = new();
        /// <summary>The fluid in the tank, or null when it is empty.</summary>
        public ICargoable? Good;
        /// <summary>m³ held. Over <see cref="FluidTankSlot.Volume"/> when the fluid no longer fits its tanks.</summary>
        public double Held;
    }

    /// <summary>One stored fluid in <see cref="FluidTanks.Allocate"/>: what it holds and how much it can hold, m³.</summary>
    public class FluidShare
    {
        public ICargoable Good = null!;
        public double Held;
        /// <summary>What it holds plus the room it still has.</summary>
        public double Usable;
        /// <summary>m³ for which it got no tank at all.</summary>
        public double Unplaced;
    }

    /// <summary>The store's fluids spread over its tanks (<see cref="FluidTanks.Allocate"/>).</summary>
    public class FluidTankAllocation
    {
        /// <summary>One per tank, in the store's tank order.</summary>
        public List<FluidTankContents> Tanks = new();
        /// <summary>One per stored fluid, in id order.</summary>
        public List<FluidShare> Fluids = new();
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
            var (single, count) = Pick(free, volume);
            if (single >= 0)
                free.RemoveAt(single);
            else
                free.RemoveRange(0, count);
        }

        /// <summary>
        /// The tanks <see cref="Claim"/> takes out of <paramref name="free"/> (sorted ascending): the index of the one tank, or -1
        /// and the number of smallest tanks taken from the start.
        /// </summary>
        static (int single, int count) Pick(IReadOnlyList<double> free, double volume)
        {
            int fit = -1;
            for (int i = 0; i < free.Count && fit < 0; i++)
                if (free[i] >= volume - 1e-9)
                    fit = i;
            double run = 0;
            int count = 0;
            while (count < free.Count && run < volume - 1e-9)
                run += free[count++];
            if (fit >= 0 && (free[fit] <= run || run < volume - 1e-9))
                return (fit, 1);
            return (-1, count);
        }

        /// <summary>
        /// Which fluid each tank holds and how much, and what each stored fluid holds and can use: one allocation of the store's
        /// fluids over its tanks, by the rules of <see cref="Room"/>. The fluids go in id order, the order <see cref="Room"/>
        /// places the other fluids in: each fills the tanks set to it (smallest first), then the rest of it takes Any tanks as
        /// <see cref="Claim"/> picks them, filling them smallest first. What its tanks cannot hold is put in the last tank it took
        /// (over full), or left unplaced when it took none. Tanks of equal volume go by instance id.
        /// <para>
        /// A fluid's usable room is what it holds plus the free room of the tanks set to it, of the Any tanks it holds and of the
        /// Any tanks nobody holds, no more than the store's free volume. That is <see cref="Room"/> for every fluid whose taking
        /// a tank did not change which tanks a fluid of a higher id takes, always so for the highest id. <see cref="Room"/>
        /// places a fluid after all the others, so it can count a tank that a fluid of a higher id holds here.
        /// </para>
        /// </summary>
        public static FluidTankAllocation Allocate(TypeStore store)
        {
            var result = new FluidTankAllocation();
            if (store.Tanks is { Count: > 0 } slots)
                result.Tanks.AddRange(slots.Select(s => new FluidTankContents { Slot = s }));
            else if (store.TankSizes is { Count: > 0 } sizes)
                result.Tanks.AddRange(sizes.Select((v, i) => new FluidTankContents { Slot = new FluidTankSlot { InstanceId = -1 - i, Volume = v } }));

            var free = result.Tanks.Where(t => t.Slot.Volume > 0 && t.Slot.ReservedGoodId == null)
                .OrderBy(t => t.Slot.Volume).ThenBy(t => t.Slot.InstanceId).ToList();
            foreach (var (id, units) in store.CurrentStoreInUnits.OrderBy(kv => kv.Key))
            {
                if (units <= 0 || !store.Cargoables.TryGetValue(id, out var cargo))
                    continue;
                var share = new FluidShare { Good = cargo, Held = units * cargo.VolumePerUnit };
                result.Fluids.Add(share);
                double rest = share.Held;
                FluidTankContents? last = null;
                foreach (var tank in result.Tanks.Where(t => t.Slot.Volume > 0 && t.Slot.ReservedGoodId == cargo.UniqueID)
                             .OrderBy(t => t.Slot.Volume).ThenBy(t => t.Slot.InstanceId))
                {
                    Fill(tank, cargo, ref rest);
                    last = tank;
                }
                if (rest > 1e-9 && free.Count > 0)
                {
                    var (single, count) = Pick(free.Select(t => t.Slot.Volume).ToList(), rest);
                    var taken = single >= 0 ? free.GetRange(single, 1) : free.GetRange(0, count);
                    foreach (var tank in taken)
                    {
                        Fill(tank, cargo, ref rest);
                        free.Remove(tank);
                        last = tank;
                    }
                }
                if (rest > 1e-9 && last != null)
                {
                    last.Good = cargo;
                    last.Held += rest;
                    rest = 0;
                }
                share.Unplaced = Math.Max(0, rest);
            }

            double unclaimed = free.Sum(t => t.Slot.Volume);
            foreach (var share in result.Fluids)
            {
                double room = unclaimed - share.Unplaced;
                foreach (var tank in result.Tanks)
                    if (tank.Good == share.Good)
                        room += tank.Slot.Volume - tank.Held;
                    else if (tank.Good == null && tank.Slot.Volume > 0 && tank.Slot.ReservedGoodId == share.Good.UniqueID)
                        room += tank.Slot.Volume;
                share.Usable = share.Held + Math.Max(0, Math.Min(store.FreeVolume, room));
            }
            return result;
        }

        static void Fill(FluidTankContents tank, ICargoable good, ref double rest)
        {
            double put = Math.Min(rest, tank.Slot.Volume);
            if (put <= 1e-9)
                return;
            tank.Good = good;
            tank.Held = put;
            rest -= put;
        }

        /// <summary>
        /// What holds the tanks <paramref name="good"/> cannot use, e.g. "Oxygen (312 m³) is taking the 5,000 m³ tank. The
        /// 2,400 m³ tank is set to Waste Water.": the other fluids in Any tanks, largest first, then the tanks set to other
        /// fluids. Empty when every tank is free to it.
        /// </summary>
        public static string OthersText(FluidTankAllocation allocation, ICargoable good, Func<string, string> nameOf, Func<double, string>? format = null)
        {
            format ??= m3 => $"{m3:N0} m³";
            var parts = new List<string>();
            var taking = allocation.Tanks.Where(t => t.Good != null && t.Good != good && t.Slot.ReservedGoodId == null)
                .GroupBy(t => t.Good!)
                .Select(g => (good: g.Key, tanks: g.ToList(), held: allocation.Fluids.First(f => f.Good == g.Key).Held))
                .OrderByDescending(g => g.tanks.Sum(t => t.Slot.Volume)).ThenBy(g => g.good.Name, StringComparer.Ordinal);
            foreach (var (other, tanks, held) in taking)
                parts.Add($"{other.Name} ({format(held)}) is taking {TanksText(tanks, format)}.");
            var reserved = allocation.Tanks.Where(t => t.Slot.Volume > 0 && t.Slot.ReservedGoodId != null && t.Slot.ReservedGoodId != good.UniqueID)
                .GroupBy(t => t.Slot.ReservedGoodId!)
                .OrderByDescending(g => g.Sum(t => t.Slot.Volume)).ThenBy(g => g.Key, StringComparer.Ordinal);
            foreach (var group in reserved)
            {
                var tanks = group.ToList();
                string text = TanksText(tanks, format);
                parts.Add($"{char.ToUpperInvariant(text[0])}{text[1..]} {(tanks.Count == 1 ? "is" : "are")} set to {nameOf(group.Key)}.");
            }
            return string.Join(" ", parts);
        }

        static string TanksText(List<FluidTankContents> tanks, Func<double, string> format)
            => tanks.Count == 1 ? $"the {format(tanks[0].Slot.Volume)} tank" : $"{tanks.Count} tanks ({format(tanks.Sum(t => t.Slot.Volume))})";

        /// <summary>
        /// The tank whose Stores we could set to <paramref name="good"/> now to give it the most added room, or null when no
        /// reservation would be accepted and add room. Uses the same checks as <see cref="SetReservation"/>, on a copy.
        /// </summary>
        internal static FluidTankSlot? UsefulReservation(TypeStore store, ICargoable good)
        {
            if (store.Tanks is not { Count: > 0 })
                return null;
            double before = Room(store, good);
            var copy = store.Clone();
            FluidTankSlot? best = null;
            double bestRoom = before + 1e-6;
            for (int i = 0; i < copy.Tanks!.Count; i++)
            {
                var slot = copy.Tanks[i];
                if (slot.Volume <= 0 || slot.ReservedGoodId == good.UniqueID)
                    continue;
                string? was = slot.ReservedGoodId;
                slot.ReservedGoodId = good.UniqueID;
                bool fits = true;
                foreach (var (id, units) in copy.CurrentStoreInUnits)
                {
                    if (units > 0 && copy.Cargoables.TryGetValue(id, out var stored) && RawRoom(copy, stored) < -1e-6)
                    {
                        fits = false;
                        break;
                    }
                }
                if (fits)
                {
                    double room = Room(copy, good);
                    if (room > bestRoom)
                    {
                        bestRoom = room;
                        best = store.Tanks[i];
                    }
                }
                slot.ReservedGoodId = was;
            }
            return best;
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
