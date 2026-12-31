using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Comms;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Colonies
{
    /// <summary>What <see cref="ColonyStorageWarning"/> last saw of one store of a colony, and what it has told the player.</summary>
    public class StorageWarningState
    {
        [JsonProperty] public double Fill { get; internal set; }
        [JsonProperty] public DateTime SampledOn { get; internal set; }
        /// <summary>0: nothing said; 1: the early warning was posted; 2: the "full" warning was posted.</summary>
        [JsonProperty] public int Level { get; internal set; }
        /// <summary>The comms message of the last warning, or -1.</summary>
        [JsonProperty] public int MessageId { get; internal set; } = -1;

        public StorageWarningState Copy() => new() { Fill = Fill, SampledOn = SampledOn, Level = Level, MessageId = MessageId };
    }

    /// <summary>The colony's storage warning state, one entry per store type id. Added by <see cref="ColonyStorageWarning"/>.</summary>
    public class ColonyStorageWarningDB : BaseDataBlob
    {
        [JsonProperty]
        public Dictionary<string, StorageWarningState> Stores { get; internal set; } = new(StringComparer.Ordinal);

        public override object Clone()
        {
            var copy = new ColonyStorageWarningDB();
            foreach (var (id, state) in Stores)
                copy.Stores[id] = state.Copy();
            return copy;
        }
    }

    /// <summary>
    /// The colony administrator warns the player when one of the colony's stores is filling up (Discord: "the fluid tanks on
    /// Earth are full of waste water, there is no warning for this"). Once a day, for each store of each of the player's
    /// colonies that has its own administrator in its city-hall chair:
    /// <list type="bullet">
    /// <item><description>an early warning when the store is at least <see cref="EarlyFill"/> full and rising, or at least
    /// <see cref="ProjectionFloor"/> full and filling fast enough to be full within <see cref="ProjectionDays"/>;</description></item>
    /// <item><description>a second warning when it is at least <see cref="FullFill"/> full.</description></item>
    /// </list>
    /// Each is posted once, as an Alert from that administrator marked <see cref="CommsMessage.NeedsYou"/>, until the store
    /// falls below <see cref="RearmFill"/>; then the warning is acknowledged and may be given again.
    /// A fluid store counts as full for a fluid once the tanks it may use are full (tanks set to other fluids do not count).
    /// The warning then names that fluid, what it holds of what it can use, what holds the tanks it cannot use
    /// (<see cref="FluidTanks.OthersText"/>) and how full the store is overall, and suggests more tanks, a tank set to it, or a
    /// lower Make for a fluid crowding it out: one whose shared tanks, were they free, would put it under <see cref="EarlyFill"/>.
    /// When waste water is the fluid short of room or crowds it out (or, with no one fluid giving the fill, is the largest), the
    /// warning says where waste water comes from, that what does not fit is let go without harm, that treatment plants turn it
    /// back into water and that it can crowd out other fluids. If the warehouse administrator sets the waste water rule it
    /// reviews the rules at once (<see cref="WarehouseAdmin.WasteFillShare"/>) and says what Make it set; otherwise it suggests
    /// lowering the Make slider and letting the administrator set the rule. Waste water in a tank set to it does neither.
    /// </summary>
    public static class ColonyStorageWarning
    {
        public const double EarlyFill = 0.85;
        public const double ProjectionFloor = 0.50;
        public const double ProjectionDays = 5;
        public const double FullFill = 0.99;
        public const double RearmFill = 0.75;
        const string BatteryStoreId = "battery-storage";

        public static void RunDay(Entity colony, DateTime now)
        {
            if (!colony.HasDataBlob<ColonyInfoDB>() || !StockRules.IsPlayerColony(colony) || !colony.TryGetDataBlob<CargoStorageDB>(out var cargo))
                return;
            var faction = colony.GetFactionOwner;
            if (!faction.IsValid || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return;
            if (!colony.TryGetDataBlob<ColonyStorageWarningDB>(out var db))
                colony.SetDataBlob(db = new ColonyStorageWarningDB());
            bool hasAdministrator = HasOwnAdministrator(colony);

            foreach (var (typeId, store) in cargo.TypeStores)
            {
                // A full battery is what the player wants.
                if (store.MaxVolume <= 0 || typeId == BatteryStoreId)
                    continue;
                double fill = Fill(typeId, store);
                if (!db.Stores.TryGetValue(typeId, out var state))
                {
                    db.Stores[typeId] = new StorageWarningState { Fill = fill, SampledOn = now };
                    if (fill >= FullFill && hasAdministrator)
                        Warn(faction, colony, info, typeId, store, db.Stores[typeId], fill, null, now);
                    continue;
                }

                double days = (now - state.SampledOn).TotalDays;
                double? perDay = days > 0 ? (fill - state.Fill) / days : null;
                double? daysToFull = perDay > 0 ? (1 - fill) / perDay : null;
                bool rising = perDay > 0;
                bool early = fill >= EarlyFill && rising || fill >= ProjectionFloor && daysToFull <= ProjectionDays;
                state.Fill = fill;
                state.SampledOn = now;

                if (fill < RearmFill && !early)
                {
                    if (state.Level > 0 && state.MessageId >= 0)
                        FactionComms.Dismiss(faction, state.MessageId);
                    state.Level = 0;
                    state.MessageId = -1;
                    continue;
                }
                if (!hasAdministrator)
                    continue;
                if (fill >= FullFill && state.Level < 2 || early && state.Level < 1)
                    Warn(faction, colony, info, typeId, store, state, fill, daysToFull, now);
            }
        }

        /// <summary>
        /// True when the colony's own city-hall chair (its first seat at colony level or wider) holds a person. Another
        /// colony's administrator does not count.
        /// </summary>
        public static bool HasOwnAdministrator(Entity colony)
        {
            if (!colony.TryGetDataBlob<AdminSpaceDB>(out var space) || colony.Manager == null)
                return false;
            foreach (var seat in space.CommanderSeats)
            {
                if (seat.SeatType < AdminLevel.Colony)
                    continue;
                return seat.CommanderID >= 0 && colony.Manager.TryGetGlobalEntityById(seat.CommanderID, out var person)
                    && person.IsValid && person.HasDataBlob<CommanderDB>();
            }
            return false;
        }

        /// <summary>
        /// How full the store is, 0 to 1. A fluid store is as full as its fullest fluid: what the fluid holds over what it holds
        /// plus the room it still has (<see cref="FluidTanks.Room"/>), so waste water whose tanks are full counts as full even
        /// when other tanks are empty.
        /// </summary>
        public static double Fill(string typeId, TypeStore store)
        {
            double fill = 1 - store.FreeVolume / store.MaxVolume;
            if (!FluidTanks.IsTankStore(typeId))
                return Math.Clamp(fill, 0, 1);
            foreach (var (id, units) in store.CurrentStoreInUnits)
            {
                if (units <= 0 || !store.Cargoables.TryGetValue(id, out var good))
                    continue;
                double held = units * good.VolumePerUnit;
                double room = FluidTanks.Room(store, good);
                if (held + room > 0)
                    fill = Math.Max(fill, held / (held + room));
            }
            return Math.Clamp(fill, 0, 1);
        }

        static string Join(List<string> parts, string conjunction)
            => parts.Count <= 1 ? string.Join("", parts)
                : string.Join(", ", parts.Take(parts.Count - 1)) + (parts.Count > 2 ? ", " : " ") + conjunction + " " + parts[^1];

        static FluidTankSlot? LargestShared(FluidTankAllocation allocation, ICargoable taker)
            => allocation.Tanks.Where(t => t.Good == taker && t.Slot.ReservedGoodId == null)
                .OrderByDescending(t => t.Slot.Volume).ThenBy(t => t.Slot.InstanceId).Select(t => t.Slot).FirstOrDefault();

        /// <summary>True when reducing the crowding fluid to this much would let the freed tank be set to the short fluid and give it more room.</summary>
        static bool FreesForReservation(TypeStore store, ICargoable shortGood, ICargoable taker, FluidTankSlot freed, double left)
        {
            if (store.Tanks is not { Count: > 0 } || taker.VolumePerUnit <= 0)
                return false;
            var copy = store.Clone();
            long before = copy.CurrentStoreInUnits[taker.ID];
            long after = (long)Math.Floor(left / taker.VolumePerUnit);
            if (after >= before)
                return false;
            copy.CurrentStoreInUnits[taker.ID] = after;
            copy.FreeVolume += (before - after) * taker.VolumePerUnit;
            int index = store.Tanks.IndexOf(freed);
            if (index < 0)
                return false;
            copy.Tanks![index].ReservedGoodId = shortGood.UniqueID;
            foreach (var (id, units) in copy.CurrentStoreInUnits)
                if (units > 0 && copy.Cargoables.TryGetValue(id, out var stored) && FluidTanks.RawRoom(copy, stored) < -1e-6)
                    return false;
            return FluidTanks.Room(copy, shortGood) > FluidTanks.Room(store, shortGood) + 1e-6;
        }

        static void Warn(Entity faction, Entity colony, FactionInfoDB info, string typeId, TypeStore store, StorageWarningState state,
            double fill, double? daysToFull, DateTime now)
        {
            string colonyName = colony.GetName(faction.Id);
            string storeName = info.Data.CargoTypes.TryGetValue(typeId, out var type) ? type.Name : typeId;
            bool full = fill >= FullFill;

            var goods = store.CurrentStoreInUnits
                .Where(kv => kv.Value > 0 && store.Cargoables.ContainsKey(kv.Key))
                .Select(kv => (store.Cargoables[kv.Key].Name, volume: kv.Value * store.Cargoables[kv.Key].VolumePerUnit))
                .OrderByDescending(g => g.volume)
                .ThenBy(g => g.Name, StringComparer.Ordinal)
                .Take(2)
                .ToList();
            string held = goods.Count == 0 ? ""
                : " Most of it is " + string.Join(" and ", goods.Select(g => $"{g.Name} ({g.volume:N0} m³, {g.volume / store.MaxVolume * 100:0}% of the store)")) + ".";
            string when = full ? ""
                : daysToFull is { } d ? $" At the rate of the last day it will be full in about {Math.Max(1, Math.Round(d)):N0} day{(Math.Max(1, Math.Round(d)) == 1 ? "" : "s")}."
                : "";

            string title = full ? $"Storage full on {colonyName}: {storeName}" : $"Storage nearly full on {colonyName}: {storeName}";
            string body = full
                ? $"{storeName} storage on {colonyName} is {fill * 100:0}% full: no more of it can be stored here.{held}"
                : $"{storeName} storage on {colonyName} is {fill * 100:0}% full and filling.{held}{when}";
            string hint = "Ship some of it out, sell it, use it up, or build more storage.";

            // Fluid tanks: the store is as full as its fullest fluid. Name that fluid, what it holds and can hold, and what holds
            // the tanks it cannot use.
            bool tanks = FluidTanks.IsTankStore(typeId);
            ICargoable? shortGood = null;
            double shortHeld = 0, shortRoom = 0, shortFill = 0;
            if (tanks)
            {
                foreach (var (id, units) in store.CurrentStoreInUnits.OrderBy(kv => kv.Key))
                {
                    if (units <= 0 || !store.Cargoables.TryGetValue(id, out var good))
                        continue;
                    double m3 = units * good.VolumePerUnit;
                    double room = FluidTanks.Room(store, good);
                    if (m3 + room > 0 && m3 / (m3 + room) > shortFill + 1e-9)
                        (shortGood, shortHeld, shortRoom, shortFill) = (good, m3, room, m3 / (m3 + room));
                }
                if (shortFill < fill - 1e-9)
                    shortGood = null;
            }
            var allocation = tanks ? FluidTanks.Allocate(store) : null;
            // The other fluids in Any tanks, largest room first. One crowds the short fluid out when, with its tanks free, the
            // short fluid would be under the early warning.
            var crowders = new List<ICargoable>();
            if (shortGood != null && allocation != null)
                foreach (var group in allocation.Tanks.Where(t => t.Good != null && t.Good != shortGood && t.Slot.ReservedGoodId == null)
                             .GroupBy(t => t.Good!).OrderByDescending(g => g.Sum(t => t.Slot.Volume)).ThenBy(g => g.Key.Name, StringComparer.Ordinal))
                    if (shortHeld / (shortHeld + shortRoom + group.Sum(t => t.Slot.Volume)) < EarlyFill)
                        crowders.Add(group.Key);
            ICargoable? taker = crowders.FirstOrDefault();
            if (shortGood != null && allocation != null)
            {
                double overall = Math.Clamp(1 - store.FreeVolume / store.MaxVolume, 0, 1);
                string others = FluidTanks.OthersText(allocation, shortGood,
                    id => info.Data.CargoGoods.GetAny(id)?.Name ?? id);
                title = full ? $"Storage full on {colonyName}: {shortGood.Name} in the {storeName}" : $"Storage nearly full on {colonyName}: {shortGood.Name} in the {storeName}";
                string overallText = Math.Round(overall * 100) != Math.Round(fill * 100)
                    ? $" Overall the {storeName} are {overall * 100:0}% full." : "";
                body = $"{shortGood.Name} has used {shortHeld:N0} of the {shortHeld + shortRoom:N0} m³ it can use in the {storeName} on {colonyName} ({fill * 100:0}% full)"
                    + (full ? ": no more will fit." : " and is filling.")
                    + (others.Length > 0 ? " " + others : "")
                    + overallText + when;
                if (shortGood.UniqueID != WaterSector.WasteWaterId)
                {
                    var reserve = FluidTanks.UsefulReservation(store, shortGood);
                    var advice = new List<string> { "build more fluid tanks (smaller ones waste less room)" };
                    var hints = new List<string> { "Build more fluid tanks" };
                    if (reserve != null)
                    {
                        string size = $"{reserve.Volume:N0} m³";
                        advice.Add($"set the {size} tank's Stores to {shortGood.Name} under \"Fluid tanks\"");
                        hints.Add($"set a {size} tank to {shortGood.Name} under \"Fluid tanks\"");
                    }
                    body += $" For more room, {Join(advice, "or")}.";
                    if (taker != null)
                    {
                        // The crowding fluid may fit in the shared tanks it does not hold now, once there is less of it.
                        double elsewhere = store.Tanks is { Count: > 0 }
                            ? allocation.Tanks.Where(t => t.Slot.Volume > 0 && t.Slot.ReservedGoodId == null && t.Good != taker).Sum(t => t.Slot.Volume)
                            : 0;
                        double takerHeld = allocation.Fluids.First(t => t.Good == taker).Held;
                        var freed = reserve == null ? LargestShared(allocation, taker) : null;
                        double left = elsewhere > 0 && takerHeld > elsewhere ? elsewhere : 0;
                        bool reservable = freed != null && FreesForReservation(store, shortGood, taker, freed, left);
                        if (!reservable && freed != null && left > 0)
                        {
                            left = 0;
                            reservable = FreesForReservation(store, shortGood, taker, freed, 0);
                        }

                        if (reservable)
                        {
                            string reduce = left > 0
                                ? $"reduce {taker.Name} to {left:N0} m³ or less by selling, shipping out or using it"
                                : $"sell, ship out or use up all the {taker.Name}";
                            body += $" Or {reduce}, then set the {freed!.Volume:N0} m³ tank's Stores to {shortGood.Name} under \"Fluid tanks\". "
                                + $"Lowering the {taker.Name} Make slider in Stock & Logistics keeps it from filling that tank again.";
                            hint = $"Build more fluid tanks, or reduce {taker.Name} and set the freed tank to {shortGood.Name}.";
                        }
                        else
                        {
                            body += $" You can also lower the {taker.Name} Make slider in Stock & Logistics, or sell, ship out or use up some {taker.Name}.";
                            hints.Add($"lower the {taker.Name} Make slider");
                            hint = Join(hints, "or") + ".";
                        }
                    }
                    else
                    {
                        if (reserve == null)
                            body += $" Or sell, ship out or use up some {shortGood.Name}.";
                        hints.Add($"sell, ship out or use up some {shortGood.Name}");
                        hint = Join(hints, "or") + ".";
                    }
                }
            }

            // Waste water, when it is the fluid short of room, or holds shared tanks without which the short fluid would not be
            // nearly full (or, when no one fluid gives the fill, it is the largest): where it comes from, what becomes of it, and
            // what to do about it. Waste water in a tank set to it crowds out nothing.
            var waste = tanks ? store.Cargoables.Values.FirstOrDefault(g => g.UniqueID == WaterSector.WasteWaterId) : null;
            if (waste != null && store.CurrentStoreInUnits.TryGetValue(waste.ID, out long wasteUnits) && wasteUnits > 0)
            {
                bool explains;
                if (shortGood == null)
                    explains = goods.Count > 0 && goods[0].Name == waste.Name;
                else if (shortGood == waste)
                    explains = true;
                else
                    explains = crowders.Contains(waste);
                if (explains)
                {
                    double perDay = WaterSector.PeopleWastePerDay(colony) + ColonyNeeds.FarmPoints(colony) * WaterSector.FarmWasteShare;
                    double treats = WaterSector.Capacity(colony, WaterPlantKind.Treatment);
                    body += $" {waste.Name} is the used water of the people here (troops too) and of the farms' irrigation (about {perDay:N0} kg a day).";
                    body += treats > 0
                        ? $" The Waste Water Treatment Plants turn it back into clean water, {treats:N0} kg a day here."
                        : " A Waste Water Treatment Plant would turn it back into clean water; there is none here.";
                    body += " Overflow is let go, with no harm to the colony, but it can crowd other fluids out of shared tanks.";

                    var rule = StockRules.Get(colony, WaterSector.WasteWaterId);
                    bool adminOn = StockRules.AdminManagesWarehouse(colony);
                    if (adminOn && rule is not { AdminSet: false })
                    {
                        // The administrator keeps waste water under this warning; a review now catches tanks that changed since the last.
                        ManageWarehousePlan.Run(colony, now, force: true);
                        body += StockRules.Get(colony, WaterSector.WasteWaterId)?.Min is long make
                            ? $" I set the waste water rule: its Make is now {make:N0} kg, which keeps it below this warning. Above that, new waste water is let go"
                              + (treats > 0 ? " and the treatment plants work it down." : "; with no treatment plant it only goes down if it is shipped out or sold.")
                            : " I set the waste water rule and will give it a Make at my next review.";
                        hint = "Nothing to do for the waste water: I keep it below this warning. For anything else, ship it out, sell it, use it up, or build more storage.";
                    }
                    else if (adminOn)
                    {
                        body += " You set the waste water rule yourself. Lower its Make slider in Stock & Logistics, or press \"Reset to admin\" on it and I will keep it below this warning.";
                        hint = $"Lower the {waste.Name} Make slider, or press \"Reset to admin\" on its rule.";
                    }
                    else
                    {
                        body += " Lower its Make slider in Stock & Logistics, or turn on \"The administrator sets the rules\" and I will keep it below this warning.";
                        hint = $"Lower the {waste.Name} Make slider, or turn on \"The administrator sets the rules\".";
                    }
                }
            }

            if (state.MessageId >= 0)
                FactionComms.Dismiss(faction, state.MessageId);
            var message = FactionComms.Post(faction, CommsSpeakerRole.Administrator, CommsCategory.Alert, title, body, now, colony, colony,
                actionHint: hint);
            message.NeedsYou = true;
            state.Level = full ? 2 : 1;
            state.MessageId = message.Id;
            // The first fluid tanks warning of the game also brings a short lesson on the folded "Fluid tanks" list.
            if (tanks)
                TutorialLessons.Request(faction, TutorialLessons.FluidTanks, colony, now);
        }
    }

    /// <summary>
    /// Once a day, the colony administrator's storage warnings (<see cref="ColonyStorageWarning"/>). Keyed on the storage
    /// (ColonyInfoDB already keys the population processor); ships and other holders are passed over.
    /// </summary>
    public class ColonyStorageWarningProcessor : IFullRateHotloopProcessor
    {
        public TimeSpan RunFrequency => TimeSpan.FromDays(1);
        public TimeSpan FirstRunOffset => TimeSpan.FromHours(0.6);
        public Type GetParameterType => typeof(CargoStorageDB);
        public void Init(Game game) { }

        public void ProcessEntity(Entity entity, int deltaSeconds) => ColonyStorageWarning.RunDay(entity, entity.StarSysDateTime);

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            var colonies = manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>();
            foreach (var colony in colonies)
                ColonyStorageWarning.RunDay(colony, manager.StarSysDateTime);
            return colonies.Count;
        }
    }
}
