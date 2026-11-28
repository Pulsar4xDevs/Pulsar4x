using System;
using System.Collections.Generic;
using Pulsar4X.Factions;
using Pulsar4X.Storage;

namespace Pulsar4X.Industry;

/// <summary>
/// Builds the mineral-rate dictionary used by dedicated mines. The NCalc functions
/// <c>MineRateDict(mineralId, amount)</c> and <c>MineRateFactor(mineralId)</c> call this.
/// <paramref name="mineralId"/> is a mineral UniqueID (e.g. "iron") or, if that is not found,
/// the mineral's display Name (e.g. "Iron").
/// </summary>
public static class MineRates
{
    /// <summary>
    /// The primary mineral at <paramref name="amount"/>, plus each known by-product at
    /// amount times its fraction. Unknown minerals, unknown by-product ids, and non-positive
    /// fractions are omitted. An unknown primary returns an empty dictionary.
    /// </summary>
    public static Dictionary<string, double> Dict(FactionDataStore? data, string? mineralId, double amount)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        var mineral = Resolve(data, mineralId);
        if (mineral == null || !double.IsFinite(amount))
            return result;
        result[mineral.UniqueID] = amount;
        if (mineral.ByProducts == null)
            return result;
        foreach (var kv in mineral.ByProducts)
        {
            if (kv.Value <= 0 || !double.IsFinite(kv.Value))
                continue;
            var by = Resolve(data, kv.Key);
            if (by == null || by.UniqueID == mineral.UniqueID)
                continue;
            result[by.UniqueID] = amount * kv.Value;
        }
        return result;
    }

    /// <summary>
    /// 1 plus the sum of known, positive by-product fractions. Unknown minerals return 1
    /// (primary only, no extras).
    /// </summary>
    public static double Factor(FactionDataStore? data, string? mineralId)
    {
        var mineral = Resolve(data, mineralId);
        if (mineral?.ByProducts == null)
            return 1;
        double extra = 0;
        foreach (var kv in mineral.ByProducts)
        {
            if (kv.Value <= 0 || !double.IsFinite(kv.Value))
                continue;
            var by = Resolve(data, kv.Key);
            if (by == null || by.UniqueID == mineral.UniqueID)
                continue;
            extra += kv.Value;
        }
        return 1 + extra;
    }

    /// <summary>A mineral from unlocked or locked cargo, by UniqueID first, then by Name.</summary>
    public static Mineral? Resolve(FactionDataStore? data, string? mineralId)
    {
        if (data == null || string.IsNullOrWhiteSpace(mineralId))
            return null;
        string id = mineralId.Trim();
        return Find(data.CargoGoods, id) ?? Find(data.LockedCargoGoods, id);
    }

    static Mineral? Find(CargoDefinitionsLibrary? lib, string id)
    {
        if (lib == null)
            return null;
        if (lib.IsMineral(id))
            return lib.GetMineral(id);
        foreach (var mineral in lib.GetMineralsList())
        {
            if (string.Equals(mineral.UniqueID, id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(mineral.Name, id, StringComparison.OrdinalIgnoreCase))
                return mineral;
        }
        return null;
    }
}
