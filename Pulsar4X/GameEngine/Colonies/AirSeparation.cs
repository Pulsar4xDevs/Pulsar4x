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
    /// <summary>An Atmosphere Processor: kilograms of local air it separates a day (<see cref="AirSeparation"/>).</summary>
    public class AtmosphereProcessorAtb : IComponentDesignAttribute
    {
        public double AirKgPerDay { get; set; }

        public AtmosphereProcessorAtb() { }

        public AtmosphereProcessorAtb(double airKgPerDay)
        {
            AirKgPerDay = double.IsFinite(airKgPerDay) ? Math.Max(0, airKgPerDay) : 0;
        }

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }
        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

        public string AtbName() => "Air Separation";

        public string AtbDescription() => $"Separates {AirKgPerDay:N0} kg of air a day into oxygen, argon and xenon.";
    }

    /// <summary>
    /// Air separation (industry progression plan §4.3): Atmosphere Processors take the body's air and keep
    /// <see cref="Recovery"/> of its oxygen, argon and xenon, by the air's mass shares (its volume shares x molar masses, from
    /// <see cref="AtmosphereDB"/>). Oxygen goes into fluid tanks, argon and xenon into fuel storage; what does not fit is vented.
    /// Run once a day in the colony's needs pass, like the water buildings. This gives argon and xenon their only source.
    /// </summary>
    public static class AirSeparation
    {
        public const string OxygenId = "oxygen";
        public const string ArgonId = "argon-propellant";
        public const string XenonId = "xenon-propellant";
        public const double Recovery = 0.9;

        /// <summary>
        /// Embodied energy of the air-separated goods, kWh a kg (they have no recipe). Oxygen: the processor's 0.1 kWh a kg of
        /// Earth air over its 23 % oxygen at 90 % recovery. Argon and xenon keep the values their old refinery recipes had (50 and
        /// 2,000), which price their scarcity.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, double> EmbodiedKWhPerKg = new Dictionary<string, double>
        {
            [OxygenId] = 0.48, [ArgonId] = 50, [XenonId] = 2000,
        };

        /// <summary>Gas id (atmosphereGases.json) -> the good it is kept as.</summary>
        public static readonly IReadOnlyDictionary<string, string> Products = new Dictionary<string, string>
        {
            ["oxygen"] = OxygenId, ["argon"] = ArgonId, ["xenon"] = XenonId,
        };

        /// <summary>Molar masses, g/mol, by gas id; a gas not listed counts as 30.</summary>
        static readonly Dictionary<string, double> MolarMass = new()
        {
            ["nitrogen"] = 28, ["oxygen"] = 32, ["argon"] = 40, ["carbon-dioxide"] = 44, ["water-vapour"] = 18, ["neon"] = 20,
            ["xenon"] = 131.3, ["carbon-monoxide"] = 28, ["methane"] = 16, ["helium"] = 4, ["hydrogen"] = 2, ["krypton"] = 83.8,
            ["ozone"] = 48, ["sulphur-dioxide"] = 64, ["ammonia"] = 17, ["nitrogen-dioxide"] = 46, ["nitrogen-oxide"] = 30,
        };

        /// <summary>The body's air as mass shares by gas id; empty with no atmosphere.</summary>
        public static Dictionary<string, double> MassShares(Entity colony)
        {
            var result = new Dictionary<string, double>();
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity?.Manager == null
                || !info.PlanetEntity.TryGetDataBlob<AtmosphereDB>(out var atmo) || atmo.Composition == null)
                return result;
            double total = 0;
            foreach (var (gas, amount) in atmo.Composition)
            {
                if (amount <= 0)
                    continue;
                double mass = amount * MolarMass.GetValueOrDefault(gas, 30);
                result[gas] = mass;
                total += mass;
            }
            if (total <= 0)
                return new Dictionary<string, double>();
            foreach (var gas in result.Keys.ToList())
                result[gas] /= total;
            return result;
        }

        /// <summary>Air the colony's working, enabled processors separate a day, kg (each one's capacity x its health).</summary>
        public static double Capacity(Entity colony)
        {
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                return 0;
            double total = 0;
            foreach (var design in instances.GetDesignsByType(typeof(AtmosphereProcessorAtb)))
            {
                var atb = design.GetAttribute<AtmosphereProcessorAtb>();
                foreach (var unit in instances.GetComponentsBySpecificDesign(design.UniqueID))
                    if (unit.IsEnabled)
                        total += atb.AirKgPerDay * unit.HealthPercent;
            }
            return total;
        }

        /// <summary>Kilograms of each product <paramref name="airKg"/> of this colony's air gives, by good id.</summary>
        public static Dictionary<string, long> Yield(Entity colony, double airKg)
        {
            var result = new Dictionary<string, long>();
            foreach (var (gas, share) in MassShares(colony))
                if (Products.TryGetValue(gas, out var id) && (long)Math.Floor(airKg * share * Recovery) is long kg and > 0)
                    result[id] = kg;
            return result;
        }

        /// <summary>Runs the colony's processors for the days elapsed. Returns kg stored, by good id.</summary>
        public static Dictionary<string, long> RunDays(Entity colony, int days)
        {
            var stored = new Dictionary<string, long>();
            double cap = Capacity(colony);
            if (days <= 0 || cap <= 0 || !colony.TryGetDataBlob<CargoStorageDB>(out var storage)
                || colony.Manager?.Game is not { } game || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return stored;
            double share = InfrastructureProcessor.GetEfficiency(colony)
                * Pulsar4X.Energy.ColonyPowerProcessor.Satisfaction(colony, Pulsar4X.Energy.PowerTier.Industry)
                * Workforce.Share(colony, StaffTier.Industry)
                * ColonyNeeds.OutputFactor(colony);
            // The treatment plants' holding basins are fluid tanks; the gases leave that volume free for the waste water, or a
            // full oxygen store would take the basin the day it empties and the next day's waste water would be lost.
            // A tank set to Waste Water (a basin's default) is already closed to the gases, so only the rest is left free here.
            var waste = info.Data.CargoGoods.GetAny(WaterSector.WasteWaterId);
            double basinM3 = waste == null ? 0 : WaterSector.Capacity(colony, WaterPlantKind.Treatment) * WaterSector.WasteBufferDays * waste.VolumePerUnit;
            if (waste != null && storage.TypeStores.TryGetValue(waste.CargoTypeID, out var fluidStore) && fluidStore.Tanks != null)
                basinM3 = Math.Max(0, basinM3 - fluidStore.Tanks.Where(t => t.ReservedGoodId == WaterSector.WasteWaterId).Sum(t => t.Volume));
            foreach (var (id, kg) in Yield(colony, cap * share * days))
            {
                if (info.Data.CargoGoods.GetAny(id) is not { MassPerUnit: > 0 } good)
                    continue;
                long units = kg / good.MassPerUnit;
                if ((Pulsar4X.Logistics.StockRules.PassiveCap(colony, id) ?? Pulsar4X.Logistics.StockRules.IndustryMax(colony, id)) is long max)
                    units = Math.Min(units, Math.Max(0, max - storage.GetUnitsStored(good, false)));
                if (basinM3 > 0 && good.CargoTypeID == waste!.CargoTypeID && good.VolumePerUnit > 0)
                    units = Math.Min(units, Math.Max(0, storage.GetFreeUnitSpace(good, false) - (long)Math.Ceiling(basinM3 / good.VolumePerUnit)));
                long got = units > 0 ? storage.AddCargoByUnit(good, units) : 0;
                if (got > 0)
                    stored[id] = got * good.MassPerUnit;
            }
            return stored;
        }
    }
}
