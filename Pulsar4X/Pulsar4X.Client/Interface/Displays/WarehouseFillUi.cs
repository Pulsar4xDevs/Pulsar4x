using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>One store type's warehouse fill: now, and after buy/make or sell/recycle targets.</summary>
public readonly record struct WarehouseFillTotals(
    string TypeId,
    string TypeName,
    double MaxVolume,
    double StoredNow,
    double AfterBuyMake,
    double AfterSellRecycle)
{
    public bool StoredNowOver => MaxVolume > 0 && StoredNow > MaxVolume;
    public bool AfterBuyMakeOver => MaxVolume > 0 && AfterBuyMake > MaxVolume;
    public bool AfterSellRecycleOver => MaxVolume > 0 && AfterSellRecycle > MaxVolume;
}

/// <summary>Per-store fill figures, plus whether any ruled item was skipped for missing volume.</summary>
public readonly record struct WarehouseFillReport(
    IReadOnlyList<WarehouseFillTotals> Stores,
    bool Partial);

/// <summary>
/// Display-only warehouse fill projections per cargo store type. No ImGui and no slider caps.
/// </summary>
public static class WarehouseFillUi
{
    /// <summary>
    /// Volume per unit for a ruled item that has no stock today. Always null until
    /// <see cref="StockRuleView"/> carries volume (Progex E4). Replace the body with a
    /// one-line read of that field when it lands; <see cref="Project"/> will then include
    /// zero-stock rules instead of marking the report partial.
    /// TODO(warehouse-fill-e4): return the volume from StockRuleView once Progex adds it.
    /// </summary>
    public static double? VolumePerUnitForUnstockedRule(StockRuleView? rule)
        => null;

    public static long AfterBuyMakeUnits(long stock, long? marketMin, long? industryMin)
    {
        long units = stock;
        if (industryMin is long make && make > units)
            units = make;
        if (marketMin is long buy && buy > units)
            units = buy;
        return units;
    }

    public static long AfterSellRecycleUnits(long stock, long? marketMax, long? industryMax)
    {
        long units = stock;
        if (marketMax is long sell && sell < units)
            units = sell;
        if (industryMax is long recycle && recycle < units)
            units = recycle;
        return units < 0 ? 0 : units;
    }

    /// <summary>
    /// Project fill for each store on <paramref name="storage"/>. Items with zero stock are
    /// skipped (no volume is available today) unless <see cref="VolumePerUnitForUnstockedRule"/>
    /// returns a volume. <paramref name="edits"/> overrides a row's bounds for a live drag.
    /// Does not change stored rules.
    /// </summary>
    public static WarehouseFillReport Project(
        CargoStorageView? storage,
        IReadOnlyList<WarehouseStockRow>? rows = null,
        IReadOnlyDictionary<string, WarehouseBounds>? edits = null)
    {
        if (storage == null || storage.Stores.Count == 0)
            return new WarehouseFillReport(Array.Empty<WarehouseFillTotals>(), Partial: false);

        var boundsById = new Dictionary<string, WarehouseBounds>(StringComparer.Ordinal);
        if (rows != null)
        {
            foreach (var row in rows)
            {
                if (string.IsNullOrEmpty(row.CargoId))
                    continue;
                boundsById[row.CargoId] = new WarehouseBounds(row.MarketMin, row.Min, row.IndustryMax, row.Max);
            }
        }
        if (edits != null)
        {
            foreach (var pair in edits)
                boundsById[pair.Key] = pair.Value;
        }

        var inStock = new HashSet<string>(StringComparer.Ordinal);
        var totals = new List<WarehouseFillTotals>(storage.Stores.Count);
        foreach (var store in storage.Stores)
        {
            double afterBuy = 0;
            double afterSell = 0;
            foreach (var item in store.Items)
            {
                if (item.Units > 0 && !string.IsNullOrEmpty(item.CargoId))
                    inStock.Add(item.CargoId);
                if (item.Units <= 0 || item.VolumePerUnit <= 0)
                    continue;
                boundsById.TryGetValue(item.CargoId ?? "", out var bounds);
                afterBuy += AfterBuyMakeUnits(item.Units, bounds.MarketMin, bounds.IndustryMin) * item.VolumePerUnit;
                afterSell += AfterSellRecycleUnits(item.Units, bounds.MarketMax, bounds.IndustryMax) * item.VolumePerUnit;
            }
            totals.Add(new WarehouseFillTotals(
                store.TypeId ?? "",
                string.IsNullOrEmpty(store.TypeName) ? "Store" : store.TypeName,
                store.MaxVolume,
                store.MaxVolume - store.FreeVolume,
                afterBuy,
                afterSell));
        }

        bool partial = false;
        if (rows != null)
        {
            foreach (var row in rows)
            {
                if (row.Stock > 0 || string.IsNullOrEmpty(row.CargoId))
                    continue;
                if (!row.HasRule && row.MarketMin == null && row.Min == null
                    && row.IndustryMax == null && row.Max == null)
                    continue;
                if (inStock.Contains(row.CargoId))
                    continue;
                StockRuleView? rule = null;
                foreach (var candidate in storage.StockRules)
                {
                    if (candidate.CargoId == row.CargoId)
                    {
                        rule = candidate;
                        break;
                    }
                }
                // Hook: when VolumePerUnitForUnstockedRule returns a volume, include the item
                // in the matching store. Today it is always null (E4 has not landed).
                if (VolumePerUnitForUnstockedRule(rule) is double)
                    continue;
                partial = true;
                break;
            }
        }

        return new WarehouseFillReport(totals, partial);
    }
}
