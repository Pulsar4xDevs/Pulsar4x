using System;
using System.Collections.Generic;
using Pulsar4X.Factions;
using Pulsar4X.Storage;

namespace Pulsar4X.Industry;

/// <summary>
/// Builds the mineral-rate dictionary used by dedicated mines. The NCalc functions
/// <c>MineRateDict(mineralId, amount)</c> / <c>MineRateDict(mineralId, amount, byProductMultiplier)</c>
/// and <c>MineRateFactor(mineralId)</c> / <c>MineRateFactor(mineralId, byProductMultiplier)</c> call this.
/// <paramref name="mineralId"/> is a mineral UniqueID (e.g. "iron") or, if that is not found,
/// the mineral's display Name (e.g. "Iron").
/// </summary>
public static class MineRates
{
    /// <summary>By-product fractions never rise above this, even with a large multiplier.</summary>
    public const double MaxByProductFraction = 0.5;

    /// <summary>
    /// Effective by-product fraction after By-product Recovery. A multiplier that is not finite
    /// or is below 1 counts as 1, so a fraction is never lowered. When <paramref name="fraction"/>
    /// is already at or above <see cref="MaxByProductFraction"/> it is left alone; otherwise the
    /// result is <c>min(cap, fraction * m)</c>.
    /// </summary>
    public static double EffectiveFraction(double fraction, double byProductMultiplier)
    {
        if (!double.IsFinite(fraction) || fraction <= 0)
            return 0;
        double m = byProductMultiplier;
        if (!double.IsFinite(m) || m < 1)
            m = 1;
        if (fraction >= MaxByProductFraction)
            return fraction;
        return Math.Min(MaxByProductFraction, fraction * m);
    }

    /// <summary>
    /// The primary mineral at <paramref name="amount"/>, plus each known by-product at
    /// amount times its effective fraction (rounded to 6 decimals before a long cast).
    /// Unknown minerals, unknown by-product ids, and non-positive fractions are omitted.
    /// An unknown primary returns an empty dictionary. The two-argument form is <paramref name="byProductMultiplier"/> = 1.
    /// </summary>
    public static Dictionary<string, double> Dict(FactionDataStore? data, string? mineralId, double amount, double byProductMultiplier = 1)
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
            result[by.UniqueID] = Math.Round(amount * EffectiveFraction(kv.Value, byProductMultiplier), 6);
        }
        return result;
    }

    /// <summary>
    /// 1 plus the sum of known, positive effective by-product fractions. Unknown minerals return 1
    /// (primary only, no extras). The one-argument form is <paramref name="byProductMultiplier"/> = 1.
    /// </summary>
    public static double Factor(FactionDataStore? data, string? mineralId, double byProductMultiplier = 1)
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
            extra += EffectiveFraction(kv.Value, byProductMultiplier);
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
