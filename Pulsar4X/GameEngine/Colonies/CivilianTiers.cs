using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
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
        /// Draws a need: tiers above 1 best first, then the plain good. Returns the units drawn; <paramref name="points"/> is the sum of
        /// units x their tier points, so points / need is the weighted bonus. <paramref name="diet"/>, when given, gathers
        /// the blend of the food drawn.
        /// </summary>
        internal static double Draw(Entity colony, string need, double amount, out double points, Dictionary<string, double>? diet = null)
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
                long taken = Take(known, storage, good.UniqueID, left, diet);
                points += taken * Points(good.CivilianTier.Multiplier);
                got += taken;
                left -= taken;
            }
            if (left <= 0)
                return got;
            return got + Take(known, storage, ColonyNeeds.Good(colony, need), left, diet);
        }

        static long Take(CargoDefinitionsLibrary known, CargoStorageDB storage, string id, long want, Dictionary<string, double>? diet)
        {
            if (want <= 0 || known.GetAny(id) is not { } cargo)
                return 0;
            long have = storage.GetUnitsStored(cargo, false);
            if (have <= 0)
                return 0;
            var mix = diet != null ? Blends.Of(storage, cargo) : null;
            long taken = storage.RemoveCargoByUnit(cargo, Math.Min(want, have));
            if (diet != null && mix != null)
                Gather(diet, mix, taken);
            return taken;
        }

        static void Gather(Dictionary<string, double> into, IReadOnlyDictionary<string, double> mix, double kg)
        {
            foreach (var (tag, share) in mix)
                into[tag] = into.GetValueOrDefault(tag) + share * kg;
        }

        /// <summary>The blend of all the food in a colony's store, every kind and tier by mass.</summary>
        public static Dictionary<string, double> Pantry(Entity colony)
        {
            var mix = new Dictionary<string, double>(StringComparer.Ordinal);
            if (!Owner(colony, out var known, out var storage))
                return mix;
            foreach (var id in Of(colony, ColonyNeeds.FoodId).Select(g => g.UniqueID).Prepend(ColonyNeeds.Good(colony, ColonyNeeds.FoodId)))
                if (known.GetAny(id) is { } cargo && storage.GetUnitsStored(cargo, false) is long have && have > 0)
                    Gather(mix, Blends.Of(storage, cargo), have);
            return FoodBlend.Cap(mix);
        }

        public const double MonotonyMax = 5;
        public const double MonotonyFrom = 10_000, MonotonyFull = 1_000_000, MonotonyGoneAt = 3;

        /// <summary>
        /// Satisfaction lost to a dull diet: up to 5 points, growing with the log of the population from 10,000 to
        /// 1,000,000 people and fading as the effective number of food types goes from 1 to 3.
        /// </summary>
        public static double MonotonyPenalty(long people, double effectiveTypes)
        {
            if (people <= MonotonyFrom || effectiveTypes <= 0)
                return 0;
            double size = Math.Clamp(Math.Log(people / MonotonyFrom) / Math.Log(MonotonyFull / MonotonyFrom), 0, 1);
            double dull = Math.Clamp(1 - (effectiveTypes - 1) / (MonotonyGoneAt - 1), 0, 1);
            return -MonotonyMax * size * dull;
        }

        /// <summary>True for a tiered food.</summary>
        public static bool IsFood(ICargoable? cargo) => cargo is ProcessedMaterial { CivilianTier.Need: ColonyNeeds.FoodId };

        /// <summary>The share of the ingredients a kind of food needs to count toward a tier's mix.</summary>
        public const double KindShare = 0.10;

        /// <summary>
        /// Why a food tier cannot be made here now: its ingredients hold too few kinds of food. Empty when it can. A job's
        /// inputs already taken count with what it still needs from the store.
        /// </summary>
        public static string MixBlock(Entity colony, IConstructableDesign? design, IndustryJob? job = null)
        {
            if (design is not ProcessedMaterial { CivilianTier: { Need: ColonyNeeds.FoodId, Kinds: > 0 } spec } food || !Owner(colony, out var known, out var storage))
                return "";
            var mix = new Dictionary<string, double>(StringComparer.Ordinal);
            if (job?.InputBlend is { Count: > 0 } taken)
                Gather(mix, taken, job.InputBlendKg);
            IDictionary<string, long> need = job?.ResourcesRequiredRemaining ?? food.ResourceCosts;
            foreach (var (id, kg) in need)
            {
                if (kg <= 0 || known.GetAny(id) is not { } input || !Blends.IsBlended(input))
                    continue;
                if (storage.GetUnitsStored(input, false) <= 0)
                    return ""; // short of the input itself, which the job already says
                Gather(mix, Blends.Of(storage, input), kg);
            }
            var kinds = FoodBlend.KindShares(mix);
            int have = kinds.Values.Count(s => s >= KindShare - 1e-9);
            if (have >= spec.Kinds)
                return "";
            string now = string.Join(", ", kinds.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value * 100:0}%"));
            return $"Needs {spec.Kinds} kinds of food at {KindShare * 100:0}% each (now {now})";
        }

        /// <summary>Before a food job takes its inputs: each blended input's mix and what the job still needs of it.</summary>
        internal static List<(string Id, Dictionary<string, double> Mix, long Before)>? BeforeTake(Entity colony, CargoStorageDB storage,
            IConstructableDesign design, IDictionary<string, long> remaining)
        {
            if (design is not ProcessedMaterial { CivilianTier: { Need: ColonyNeeds.FoodId, Tier: > 1 } } || !Owner(colony, out var known, out _))
                return null;
            var take = new List<(string, Dictionary<string, double>, long)>();
            foreach (var (id, kg) in remaining)
                if (kg > 0 && known.GetAny(id) is { } input && Blends.IsBlended(input))
                    take.Add((id, new Dictionary<string, double>(Blends.Of(storage, input)), kg));
            return take.Count > 0 ? take : null;
        }

        /// <summary>After a food job took its inputs: blends their mixes into the job's <see cref="IndustryJob.InputBlend"/>.</summary>
        internal static void AfterTake(IndustryJob job, List<(string Id, Dictionary<string, double> Mix, long Before)>? take, IDictionary<string, long> remaining)
        {
            if (take == null)
                return;
            foreach (var (id, mix, before) in take)
            {
                long taken = before - (remaining.TryGetValue(id, out var left) ? left : 0);
                if (taken <= 0)
                    continue;
                job.InputBlend = FoodBlend.Mix(job.InputBlend, job.InputBlendKg, mix, taken);
                job.InputBlendKg += taken;
            }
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
