using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>
/// The goods a colony makes on its own, with no industry job: mines, farms, water buildings, air separation, biosolids,
/// waste water, scrap and residue, and a policy row's output. Under <see cref="StockRules.UsesPlayerStockRules"/> each stops
/// at its Make. Changes nothing.
/// </summary>
public static class PassiveStock
{
    /// <summary>One passively made good: who makes it, and units a day at full share.</summary>
    public readonly record struct Producer(string Name, double PerDay);

    /// <summary>Every good the colony makes passively, by cargo id.</summary>
    public static Dictionary<string, Producer> Producers(Entity colony)
    {
        var found = new Dictionary<string, Producer>(StringComparer.Ordinal);
        if (!colony.HasDataBlob<ColonyInfoDB>() || colony.Manager?.Game is not { } game
            || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return found;
        var goods = info.Data.CargoGoods;
        void Add(string id, string name, double perDay)
        {
            if (perDay <= 0 || !goods.Contains(id))
                return;
            found[id] = found.TryGetValue(id, out var had) ? new Producer(had.Name, had.PerDay + perDay) : new Producer(name, perDay);
        }

        if (colony.TryGetDataBlob<MiningDB>(out var mining) && colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo)
            && colonyInfo.PlanetEntity?.Manager != null && colonyInfo.PlanetEntity.TryGetDataBlob<MineralsDB>(out var deposits))
        {
            foreach (var layer in MiningHelper.Layers)
            {
                var here = deposits.For(layer);
                foreach (var (mineralId, rate) in mining.ActualRate(layer))
                    if (rate > 0 && here != null && here.TryGetValue(mineralId, out var deposit) && deposit.Amount.Actual > 0
                        && goods.Contains(mineralId))
                        Add(goods.GetAny(mineralId).UniqueID, "Mines", rate);
            }
        }

        Add(ColonyNeeds.Good(colony, ColonyNeeds.FoodId), "Farms", ColonyNeeds.FarmPoints(colony));

        string waterId = ColonyNeeds.Good(colony, ColonyNeeds.WaterId);
        double water = 0;
        foreach (var kind in new[] { WaterPlantKind.Pump, WaterPlantKind.Ice, WaterPlantKind.Moisture })
            if (WaterSector.Works(colony, kind))
                water += WaterSector.Capacity(colony, kind);
        double treatment = WaterSector.Capacity(colony, WaterPlantKind.Treatment);
        water += treatment * WaterSector.Recovery(info.Data);
        Add(waterId, "Water buildings", water);
        Add(Fertiliser.Id, "Biosolids", treatment * Fertiliser.BiosolidsShare);

        double air = AirSeparation.Capacity(colony);
        if (air > 0)
            foreach (var (id, kg) in AirSeparation.Yield(colony, air))
                Add(id, "Air separation", kg / (double)Math.Max(1, goods.GetAny(id)?.MassPerUnit ?? 1));

        Add(WaterSector.WasteWaterId, "People and farms", WaterSector.PeopleWastePerDay(colony) + ColonyNeeds.FarmPoints(colony) * WaterSector.FarmWasteShare);

        if (colony.TryGetDataBlob<CargoStorageDB>(out var storage))
        {
            double scrap = ColonyNeeds.GoodsPerDay(colony, ColonyNeeds.ConsumerGoodsId) + ColonyNeeds.GoodsPerDay(colony, ColonyNeeds.LuxuryId);
            foreach (var id in Dumps.DumpedIds)
            {
                if (goods.GetAny(id) is not { MassPerUnit: > 0 } good)
                    continue;
                bool held = storage.GetUnitsStored(good, false) > 0 || Dumps.Held(colony, id) > 0 || StockRules.Get(colony, id) != null;
                double perDay = id == Pulsar4X.Api.BlendMath.ScrapId ? scrap * PopulationScrap.Share : 0;
                if (perDay > 0 || held)
                    Add(id, "Scrap and residue", Math.Max(1, perDay / good.MassPerUnit));
            }
        }

        if (colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
            foreach (var row in policy.Rows.Values)
                if (!string.IsNullOrEmpty(row.CargoId))
                    Add(row.CargoId, "Output", BlocDemand.LiveOutputPerDay(row, colony));
        return found;
    }

    /// <summary>
    /// True when the good's passive producer is stopped at its Make. Food and water are made before the day's use is drawn, so
    /// a stock within a day's use of the Make counts as there.
    /// </summary>
    public static bool Paused(Entity colony, string cargoId)
    {
        if (StockRules.PassiveCap(colony, cargoId) is not long make || StockRules.Item(colony, cargoId) is not { } item
            || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return false;
        long stock = storage.GetUnitsStored(item, false);
        return stock + DayOfUse(colony, cargoId) >= make;
    }

    /// <summary>A day's use drawn after the good is made: food and water only.</summary>
    public static long DayOfUse(Entity colony, string cargoId)
    {
        if (cargoId == ColonyNeeds.Good(colony, ColonyNeeds.FoodId))
            return (long)Math.Ceiling(ColonyNeeds.FoodPerDay(colony));
        if (cargoId == ColonyNeeds.Good(colony, ColonyNeeds.WaterId))
            return (long)Math.Ceiling(ColonyNeeds.WaterPerDay(colony) + Math.Min(ColonyNeeds.FarmPoints(colony), ColonyNeeds.FoodPerDay(colony)));
        return 0;
    }

    /// <summary>Share of a mine's main output still below its Make, 0 to 1.</summary>
    internal static double MineRunning(Entity colony, MineResourcesAtbDB mine)
    {
        if (mine.ResourcesPerEconTick is not { Count: > 0 } rates || !colony.HasDataBlob<ColonyStockRulesDB>()
            || !colony.TryGetDataBlob<CargoStorageDB>(out var storage) || !colony.TryGetDataBlob<ColonyInfoDB>(out var info)
            || info.PlanetEntity?.Manager == null || !info.PlanetEntity.TryGetDataBlob<MineralsDB>(out var minerals))
            return 1;
        var layer = Pulsar4X.GeoSurveys.GeoSurveyLevels.TryParseLayer(mine.Layer, out var parsed) ? parsed : Pulsar4X.Api.DepositLayer.Crust;
        var here = minerals.For(layer);
        long top = rates.Values.Max();
        double all = 0, running = 0;
        foreach (var (id, rate) in rates)
        {
            if (rate <= 0 || rate < top || StockRules.Item(colony, id) is not Mineral mineral
                || here == null || !here.TryGetValue(mineral.ID, out var deposit) || deposit.Amount.Actual <= 0)
                continue;
            all += rate;
            if (!MineResourcesProcessor.AtMake(colony, storage, id))
                running += rate;
        }
        return all <= 0 ? 1 : running / all;
    }

    /// <summary>Share of the air separation's output still below its Make, 0 to 1.</summary>
    internal static double AirRunning(Entity colony)
    {
        if (!colony.HasDataBlob<ColonyStockRulesDB>() || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return 1;
        double all = 0, running = 0;
        foreach (var (id, kg) in AirSeparation.Yield(colony, AirSeparation.Capacity(colony)))
        {
            all += kg;
            if (!MineResourcesProcessor.AtMake(colony, storage, id))
                running += kg;
        }
        return all <= 0 ? 1 : running / all;
    }

    /// <summary>0 while the water is at its Make, else 1.</summary>
    internal static double IceRunning(Entity colony)
        => Paused(colony, ColonyNeeds.Good(colony, ColonyNeeds.WaterId)) ? 0 : 1;
}
