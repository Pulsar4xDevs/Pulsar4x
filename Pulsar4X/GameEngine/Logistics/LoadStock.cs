using System.Collections.Generic;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>
/// Shared source-stock / industry-queue checks for a load that may wait
/// for production, and for a WaitOrder until a colony has enough of an item.
/// </summary>
public static class LoadStock
{
    /// <summary>
    /// True when the colony has an industry job that will produce this cargo
    /// item. Idle stock-threshold jobs and repeating auto jobs count; refit
    /// and recycle jobs do not.
    /// </summary>
    public static bool IsInProduction(Entity colony, int itemId)
    {
        return TryResolveCargo(colony, itemId, out var cargo) && IsInProduction(colony, cargo);
    }

    public static bool IsInProduction(Entity colony, ICargoable item)
    {
        if (colony == null || item == null || string.IsNullOrEmpty(item.UniqueID))
            return false;
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry) || industry.ProductionLines == null)
            return false;

        foreach (var line in industry.ProductionLines.Values)
        {
            if (line?.Jobs == null)
                continue;
            foreach (var job in line.Jobs)
            {
                if (job == null || job.Refit != null || job.Recycle != null)
                    continue;
                if (job.ItemGuid != item.UniqueID)
                    continue;
                if (job.Auto)
                    return true;
                if (job.NumberCompleted < job.NumberOrdered)
                    return true;
            }
        }
        return false;
    }

    public static bool TryResolveCargo(Entity entity, int itemId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ICargoable? cargo)
    {
        if (entity != null && MoveGoodsPlan.TryCargo(entity, itemId, out cargo))
            return true;

        cargo = null;
        if (entity == null)
            return false;
        var game = entity.Manager?.Game;
        if (game == null || !game.Factions.TryGetValue(entity.FactionOwnerID, out var faction))
            return false;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.Data?.CargoGoods == null)
            return false;
        if (!info.Data.CargoGoods.Contains(itemId))
            return false;
        cargo = info.Data.CargoGoods.GetAny(itemId);
        return cargo != null;
    }

    public static string ItemName(Entity entity, int itemId)
    {
        return TryResolveCargo(entity, itemId, out var cargo) && !string.IsNullOrWhiteSpace(cargo.Name)
            ? cargo.Name
            : "goods";
    }

    public static List<string> Names(Entity entity, IReadOnlyList<int> itemIds)
    {
        var names = new List<string>();
        var seen = new HashSet<int>();
        foreach (var id in itemIds)
        {
            if (!seen.Add(id))
                continue;
            names.Add(ItemName(entity, id));
        }
        return names;
    }
}
