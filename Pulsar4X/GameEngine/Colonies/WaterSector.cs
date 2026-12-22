using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Storage;

namespace Pulsar4X.Colonies
{
    /// <summary>What a water building does (industry-water plan §4.1, §4.4).</summary>
    public enum WaterPlantKind
    {
        /// <summary>Water Works: pumps and desalinates on an open-water world (<see cref="ColonyNeeds.HasLocalWater"/>).</summary>
        Pump = 1,
        /// <summary>Ice Harvester: melts ice from the body's water deposit (crust), and draws the deposit down.</summary>
        Ice = 2,
        /// <summary>Atmospheric Moisture Harvester: condenses water vapour where the atmosphere has some.</summary>
        Moisture = 3,
        /// <summary>Waste Water Treatment Plant: turns stored waste water back into clean water.</summary>
        Treatment = 4,
    }

    /// <summary>
    /// A water building: <see cref="Kind"/> and kg a day of capacity (water made, or waste water treated). Run once a day by
    /// <see cref="WaterSector.SourceDays"/> and <see cref="WaterSector.TreatDays"/> inside the colony's needs pass, like the farms.
    /// </summary>
    public class WaterPlantAtb : IComponentDesignAttribute
    {
        public WaterPlantKind Kind { get; set; }
        public double KgPerDay { get; set; }

        public WaterPlantAtb() { }

        public WaterPlantAtb(double kind, double kgPerDay)
        {
            Kind = (WaterPlantKind)(int)Math.Round(kind);
            KgPerDay = double.IsFinite(kgPerDay) ? Math.Max(0, kgPerDay) : 0;
        }

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }
        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

        public string AtbName() => "Water";

        public string AtbDescription() => Kind switch
        {
            WaterPlantKind.Pump => $"Pumps {KgPerDay:N0} kg of water a day on an open-water world.",
            WaterPlantKind.Ice => $"Melts {KgPerDay:N0} kg of ice a day from the body's water deposit.",
            WaterPlantKind.Moisture => $"Condenses {KgPerDay:N0} kg of water a day from the air.",
            WaterPlantKind.Treatment => $"Treats {KgPerDay:N0} kg of waste water a day back into clean water.",
            _ => "",
        };
    }

    /// <summary>
    /// The Water &amp; Waste Water sector (industry-water plan slice 1). Replaces the interim free Earth water: every kilogram of
    /// stock water now comes from a building (Water Works, Ice Harvester or Ice Mine, Moisture Harvester, Treatment Plant), the
    /// market or a freighter. People and farms turn used water into <see cref="WasteWaterId"/>, which a
    /// Waste Water Treatment Plant recovers at 80 % (95 % with Closed-Loop Life Support 8).
    /// Water buildings stop at the colony's water ceiling (<see cref="Ceiling"/>).
    /// </summary>
    public static class WaterSector
    {
        public const string WasteWaterId = "waste-water";
        /// <summary>Share of drinking water off-world that becomes waste water.</summary>
        public const double DrinkingWasteShare = 0.9;
        /// <summary>Share of a farm's water that becomes waste water (the rest is in the food or evaporates).</summary>
        public const double FarmWasteShare = 0.6;
        /// <summary>Waste water a person on a self-supplied world (Earth) makes from municipal supply, kg a day.</summary>
        public const double MunicipalWastePerPersonPerDay = 2.0;
        /// <summary>Treatment recovery at Closed-Loop Life Support level 0 and at its top level.</summary>
        public const double RecoveryBase = 0.80, RecoveryMax = 0.95;
        public const string LifeSupportTech = "tech-life-support-efficiency";
        /// <summary>The ceiling's floor, kg: the old free-water stock, so Earth keeps at least 30 t on hand.</summary>
        public const long CeilingFloor = 30_000;
        /// <summary>Days of water use above the 180-day runway the ceiling allows.</summary>
        public const double CeilingExtraDays = 30;

        /// <summary>
        /// Where water buildings stop, kg: the warehouse's water IndustryMax when set, else the larger of 30 t and
        /// (180 + 30) days of the colony's water use (people and farms).
        /// </summary>
        public static long Ceiling(Entity colony)
        {
            if (Pulsar4X.Logistics.StockRules.Get(colony, ColonyNeeds.Good(colony, ColonyNeeds.WaterId))?.IndustryMax is long max)
                return max;
            double use = ColonyNeeds.WaterPerDay(colony) + ColonyNeeds.FarmPoints(colony);
            return Math.Max(CeilingFloor, (long)Math.Ceiling(use * (ColonyNeeds.HoldDays + CeilingExtraDays)));
        }

        /// <summary>Treatment recovery for the colony's owner: 80 % + 15 % x (Closed-Loop Life Support level / its max level).</summary>
        public static double Recovery(Entity colony) => Recovery(FactionData(colony));

        public static double Recovery(FactionDataStore? data)
        {
            if (data == null || !data.Techs.TryGetValue(LifeSupportTech, out var tech) || tech == null || tech.MaxLevel <= 0)
                return RecoveryBase;
            double t = Math.Clamp(tech.Level / (double)tech.MaxLevel, 0, 1);
            return RecoveryBase + (RecoveryMax - RecoveryBase) * t;
        }

        /// <summary>Daily kg of a kind of water building on the colony: each enabled, working unit's KgPerDay x its health.</summary>
        public static double Capacity(Entity colony, WaterPlantKind kind)
        {
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                return 0;
            double total = 0;
            foreach (var design in instances.GetDesignsByType(typeof(WaterPlantAtb)))
            {
                var atb = design.GetAttribute<WaterPlantAtb>();
                if (atb.Kind != kind)
                    continue;
                foreach (var unit in instances.GetComponentsBySpecificDesign(design.UniqueID))
                    if (unit.IsEnabled)
                        total += atb.KgPerDay * unit.HealthPercent;
            }
            return total;
        }

        /// <summary>True when a kind of water source can work on this colony's body.</summary>
        public static bool Works(Entity colony, WaterPlantKind kind) => kind switch
        {
            WaterPlantKind.Pump => ColonyNeeds.HasLocalWater(colony),
            WaterPlantKind.Ice => IceDeposit(colony) is { } d && d.Amount.Actual > 0,
            WaterPlantKind.Moisture => HasWaterVapour(colony),
            WaterPlantKind.Treatment => true,
            _ => false,
        };

        /// <summary>The body's crust water deposit, or null.</summary>
        public static MineralDeposit? IceDeposit(Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity == null
                || !info.PlanetEntity.TryGetDataBlob<MineralsDB>(out var minerals) || minerals.Minerals == null
                || Cargo(colony, ColonyNeeds.WaterId) is not { } water)
                return null;
            return minerals.Minerals.TryGetValue(water.ID, out var deposit) ? deposit : null;
        }

        /// <summary>True when the body's atmosphere lists water vapour (H2O).</summary>
        public static bool HasWaterVapour(Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity == null
                || !info.PlanetEntity.TryGetDataBlob<AtmosphereDB>(out var atmo) || atmo.Composition == null)
                return false;
            return atmo.Composition.Any(kv => kv.Value > 0 && (kv.Key == "H2O" || kv.Key == "water-vapour"));
        }

        /// <summary>Output share of the colony's water buildings: infrastructure x life-support power x essential staff x satisfaction.</summary>
        static double Share(Entity colony)
            => InfrastructureProcessor.GetEfficiency(colony)
               * Pulsar4X.Energy.ColonyPowerProcessor.Satisfaction(colony, Pulsar4X.Energy.PowerTier.LifeSupport)
               * Workforce.Share(colony, StaffTier.Essential)
               * ColonyNeeds.OutputFactor(colony);

        /// <summary>
        /// Water Works, Ice Harvesters and Moisture Harvesters add water for the days elapsed, up to <see cref="Ceiling"/>.
        /// An Ice Harvester draws its water from the body's crust deposit. Returns kg added.
        /// </summary>
        public static long SourceDays(Entity colony, int days)
        {
            if (days <= 0 || Cargo(colony, ColonyNeeds.WaterId) is not { } water || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return 0;
            double share = Share(colony);
            long room = Ceiling(colony) - storage.GetUnitsStored(water, false);
            long added = 0;
            foreach (var kind in new[] { WaterPlantKind.Pump, WaterPlantKind.Ice, WaterPlantKind.Moisture })
            {
                if (room <= 0)
                    break;
                double cap = Capacity(colony, kind);
                if (cap <= 0 || !Works(colony, kind))
                    continue;
                long make = Math.Min(room, (long)Math.Floor(cap * share * days));
                if (kind == WaterPlantKind.Ice && IceDeposit(colony) is { } deposit)
                {
                    make = Math.Min(make, deposit.Amount.Actual);
                    if (make > 0)
                        MiningHelper.Deplete(deposit, make);
                }
                if (make <= 0)
                    continue;
                long got = storage.AddCargoByUnit(water, make);
                added += got;
                room -= got;
            }
            return added;
        }

        /// <summary>
        /// Waste Water Treatment Plants treat stored waste water for the days elapsed, up to their capacity. The recovered water
        /// goes into stock up to <see cref="Ceiling"/>; recovered water above it is discharged clean (rivers, sea, vents), and the
        /// lost 5-20 % is gone. What is not treated stays stored. Returns kg of waste water treated.
        /// </summary>
        public static long TreatDays(Entity colony, int days)
        {
            if (days <= 0 || Cargo(colony, ColonyNeeds.WaterId) is not { } water || Cargo(colony, WasteWaterId) is not { } waste
                || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return 0;
            double cap = Capacity(colony, WaterPlantKind.Treatment);
            if (cap <= 0)
                return 0;
            long treat = Math.Min(storage.GetUnitsStored(waste, false), (long)Math.Floor(cap * Share(colony) * days));
            if (treat <= 0)
                return 0;
            treat = storage.RemoveCargoByUnit(waste, treat);
            long recovered = (long)Math.Floor(treat * Recovery(colony));
            long room = Ceiling(colony) - storage.GetUnitsStored(water, false);
            long keep = Math.Min(recovered, Math.Max(0, room));
            if (keep > 0)
                storage.AddCargoByUnit(water, keep);
            return treat;
        }

        /// <summary>Days of treatment capacity a treatment plant's holding basin keeps (its fluid-tank volume in the data).</summary>
        public const double WasteBufferDays = 30;

        /// <summary>
        /// The colony's waste-water buffer, kg: the waste-water IndustryMax when set, else the fluid-tank room waste water can
        /// take (each treatment plant's 30-day holding basin plus any Fluid Tanks, one fluid per tank) on top of what is held.
        /// </summary>
        public static long WasteCap(Entity colony)
        {
            if (Cargo(colony, WasteWaterId) is not { } waste || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return 0;
            long held = storage.GetUnitsStored(waste, false);
            long room = held + Math.Max(0, storage.GetFreeUnitSpace(waste, false));
            if (Pulsar4X.Logistics.StockRules.Get(colony, WasteWaterId)?.IndustryMax is long max)
                return Math.Min(room, max);
            return room;
        }

        /// <summary>
        /// Adds waste water to the colony's buffer (fluid tanks, never general storage), up to <see cref="WasteCap"/>.
        /// What does not fit is lost water. Returns kg stored.
        /// </summary>
        public static long AddWaste(Entity colony, double kg)
        {
            long units = (long)Math.Floor(kg);
            if (units <= 0 || Cargo(colony, WasteWaterId) is not { } waste || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return 0;
            units = Math.Min(units, WasteCap(colony) - storage.GetUnitsStored(waste, false));
            return units <= 0 ? 0 : storage.AddCargoByUnit(waste, units);
        }

        /// <summary>
        /// Daily waste water from people: 90 % of drinking water off-world; on a self-supplied world 2 kg a person, and only
        /// while the colony has a treatment plant (else the local sewers take it).
        /// </summary>
        public static double PeopleWastePerDay(Entity colony)
            => !ColonyNeeds.SelfSupplied(colony) ? ColonyNeeds.WaterPerDay(colony) * DrinkingWasteShare
                : Capacity(colony, WaterPlantKind.Treatment) > 0 ? ColonyNeeds.People(colony) * MunicipalWastePerPersonPerDay : 0;

        static ICargoable? Cargo(Entity colony, string id)
        {
            if (id != WasteWaterId)
                id = ColonyNeeds.Good(colony, id);
            var data = FactionData(colony);
            return data != null && data.CargoGoods.Contains(id) ? data.CargoGoods.GetAny(id) : null;
        }

        static FactionDataStore? FactionData(Entity colony)
        {
            var game = colony.Manager?.Game;
            if (game == null || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return null;
            return info.Data;
        }
    }
}
