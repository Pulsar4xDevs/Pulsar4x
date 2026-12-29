using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Storage;

namespace Pulsar4X.Colonies
{
    /// <summary>
    /// Tiered civilian goods (docs/plans/tiered-civilian-goods.md): goods with a <see cref="Pulsar4X.Blueprints.CivilianTierSpec"/>
    /// serve a colony need beside the plain good. People take the highest tier first and fall back to lower ones.
    /// </summary>
    public static class CivilianTiers
    {
        /// <summary>The satisfaction points a tier's multiplier applies to.</summary>
        public const double BasePoints = 10;

        static readonly ConditionalWeakTable<ModDataStore, Dictionary<string, ProcessedMaterial[]>> Cache = new();

        /// <summary>The tiered goods of a need (its role name) in the colony's game, best first.</summary>
        public static IReadOnlyList<ProcessedMaterial> Of(Entity colony, string need)
        {
            var data = colony.Manager?.Game?.StartingGameData;
            if (data == null)
                return Array.Empty<ProcessedMaterial>();
            var byNeed = Cache.GetValue(data, d => d.ProcessedMaterials.Values
                .Where(m => m.CivilianTier != null)
                .GroupBy(m => m.CivilianTier!.Need)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.CivilianTier!.Tier).ThenBy(m => m.UniqueID, StringComparer.Ordinal).ToArray()));
            return byNeed.TryGetValue(need, out var goods) ? goods : Array.Empty<ProcessedMaterial>();
        }

        /// <summary>Every tiered good of every need in the entity's game.</summary>
        public static IEnumerable<string> AllIds(Entity entity)
            => ColonyNeeds.NeedIds.SelectMany(need => Of(entity, need)).Select(m => m.UniqueID);

        /// <summary>Satisfaction points of a multiplier: 10 x (multiplier - 1).</summary>
        public static double Points(double multiplier) => BasePoints * Math.Max(0, multiplier - 1);

        /// <summary>Units of a need's tiered goods in stock, the plain good left out.</summary>
        public static long Stock(Entity colony, string need)
        {
            var goods = Of(colony, need);
            if (goods.Count == 0 || !Owner(colony, out var known, out var storage))
                return 0;
            long sum = 0;
            foreach (var good in goods)
                if (known.GetAny(good.UniqueID) is { } cargo)
                    sum += storage.GetUnitsStored(cargo, false);
            return sum;
        }

        /// <summary>
        /// Draws a need: tiers above 1 best first, then the plain good, then tier 1 companions. Returns the units drawn;
        /// <paramref name="points"/> is the sum of units x their tier points, so points / need is the weighted bonus.
        /// </summary>
        internal static double Draw(Entity colony, string need, double amount, out double points)
        {
            points = 0;
            var goods = Of(colony, need);
            if (goods.Count == 0 || amount <= 0 || !Owner(colony, out var known, out var storage))
                return ColonyNeeds.Draw(colony, need, amount);
            long left = (long)Math.Ceiling(amount);
            long got = 0;
            foreach (var good in goods)
            {
                if (good.CivilianTier!.Tier <= 1 || left <= 0)
                    break;
                long taken = Take(known, storage, good.UniqueID, left);
                points += taken * Points(good.CivilianTier.Multiplier);
                got += taken;
                left -= taken;
            }
            long plain = (long)ColonyNeeds.Draw(colony, need, left);
            got += plain;
            left -= plain;
            foreach (var good in goods)
            {
                if (left <= 0)
                    break;
                if (good.CivilianTier!.Tier > 1)
                    continue;
                long taken = Take(known, storage, good.UniqueID, left);
                got += taken;
                left -= taken;
            }
            return got;
        }

        static long Take(CargoDefinitionsLibrary known, CargoStorageDB storage, string id, long want)
        {
            if (known.GetAny(id) is not { } cargo)
                return 0;
            long have = storage.GetUnitsStored(cargo, false);
            return have > 0 ? storage.RemoveCargoByUnit(cargo, Math.Min(want, have)) : 0;
        }

        static bool Owner(Entity colony, out CargoDefinitionsLibrary known, out CargoStorageDB storage)
        {
            known = null!;
            if (!colony.TryGetDataBlob<CargoStorageDB>(out storage)
                || colony.Manager?.Game is not { } game || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return false;
            known = info.Data.CargoGoods;
            return true;
        }
    }
}
