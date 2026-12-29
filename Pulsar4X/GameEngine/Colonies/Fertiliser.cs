using System;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Storage;

namespace Pulsar4X.Colonies
{
    /// <summary>
    /// Fertiliser (industry progression plan v3): made from hydrocarbons and water, from regolith in a Bio-lab, or as biosolids
    /// left over by Waste Water Treatment Plants. Farms with fertiliser in stock grow up to <see cref="Boost"/> more food a day.
    /// It is never needed: a farm without it runs at its plain rate.
    /// </summary>
    public static class Fertiliser
    {
        public const string Id = "fertiliser";
        /// <summary>Biosolids kept per kg of waste water treated. Taken from the 5-20 % the plant loses as sludge, so mass is conserved.</summary>
        public const double BiosolidsShare = 0.002;
        /// <summary>Fertiliser a fully fertilised farm spreads per kg of food grown.</summary>
        public const double PerKgFood = 0.02;
        /// <summary>Extra growth of a fully fertilised farm (its water use rises with it).</summary>
        public const double Boost = 0.25;
        /// <summary>Biosolids stop at this many days of the farms' use (at least <see cref="CapFloorKg"/>), unless IndustryMax is set.</summary>
        public const double CapDays = 60;
        public const long CapFloorKg = 1_000;

        /// <summary>Where biosolids stop, kg: the good's IndustryMax, else <see cref="CapDays"/> of the farms' full use.</summary>
        public static long Cap(Entity colony)
            => Pulsar4X.Logistics.StockRules.PassiveCap(colony, Id) ?? Pulsar4X.Logistics.StockRules.Get(colony, Id)?.IndustryMax
               ?? DefaultCap(colony);

        /// <summary>Where biosolids stop with no rule.</summary>
        public static long DefaultCap(Entity colony)
            => Math.Max(CapFloorKg, (long)Math.Ceiling(ColonyNeeds.FarmPoints(colony) * (1 + Boost) * PerKgFood * CapDays));

        /// <summary>The biosolids of <paramref name="treatedKg"/> of waste water, into stock up to <see cref="Cap"/>; the rest is lost as sludge. Returns kg stored.</summary>
        internal static long AddBiosolids(Entity colony, long treatedKg)
        {
            if (Good(colony) is not { } good || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return 0;
            long make = Math.Min((long)Math.Floor(treatedKg * BiosolidsShare), Cap(colony) - storage.GetUnitsStored(good, false));
            return make > 0 ? storage.AddCargoByUnit(good, make) : 0;
        }

        /// <summary>The share of full fertiliser use the stock covers when the farms would grow <paramref name="plainKg"/> without it, 0 to 1.</summary>
        public static double Coverage(Entity colony, double plainKg)
        {
            if (plainKg <= 0 || Good(colony) is not { } good || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return 0;
            return Math.Clamp(storage.GetUnitsStored(good, false) / (plainKg * (1 + Boost) * PerKgFood), 0, 1);
        }

        /// <summary>Spreads the fertiliser for <paramref name="grownKg"/> of food at a coverage; returns kg used.</summary>
        internal static long Spread(Entity colony, long grownKg, double coverage)
        {
            if (coverage <= 0 || Good(colony) is not { } good || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return 0;
            long use = Math.Min((long)Math.Ceiling(grownKg * PerKgFood * coverage), storage.GetUnitsStored(good, false));
            return use > 0 ? storage.RemoveCargoByUnit(good, use) : 0;
        }

        /// <summary>The good, once the owner knows it (Agronomy).</summary>
        static ICargoable? Good(Entity colony)
            => colony.Manager?.Game is { } game && game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
               && faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info.Data.CargoGoods.GetAny(Id) : null;
    }
}
