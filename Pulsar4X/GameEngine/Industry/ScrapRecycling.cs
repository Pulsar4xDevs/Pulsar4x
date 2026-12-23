using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Storage;

namespace Pulsar4X.Industry;

/// <summary>
/// Blended scrap (industry-water plan §6, slice 3). One <see cref="ScrapId"/> good; each pile keeps its composition
/// (<see cref="Blends"/>). Salvage and colony recycling make scrap with the broken item's build composition; a scrap
/// recipe (<see cref="Pulsar4X.Blueprints.ProcessedMaterialBlueprint.ScrapRecoveryYield"/>: the Refinery's Scrap Smelting
/// 25 %, the Recycler's Scrap Recycling 60 %) turns it back into constituents: mass x share x yield. Early recipes leave the
/// hard constituents as blended <see cref="ResidueId"/> (industry progression plan §4.2).
/// </summary>
public static class ScrapRecycling
{
    public const string ScrapId = BlendMath.ScrapId;
    /// <summary>The yield a scrap pile is priced at on the market: the Recycler's.</summary>
    public const double MarketYield = 0.6;
    /// <summary>The Refinery's Scrap Smelting yield, for the appraisal's comparison line.</summary>
    public const double RefineryYield = 0.25;

    /// <summary>True for a scrap recipe.</summary>
    public static bool IsRecycling(IConstructableDesign? design) => design is ProcessedMaterial { ScrapRecoveryYield: > 0 };

    public const string ResidueId = BlendMath.ResidueId;

    /// <summary>The blended good a scrap recipe takes: scrap, else residue (the specialist recycler's residue recipe).</summary>
    public static string InputId(ProcessedMaterial recipe)
        => recipe.ResourceCosts != null && recipe.ResourceCosts.ContainsKey(ResidueId) && !recipe.ResourceCosts.ContainsKey(ScrapId) ? ResidueId : ScrapId;

    /// <summary>Scrap (or residue) input of one batch, kg.</summary>
    public static long InputKg(ProcessedMaterial recipe)
        => recipe.ResourceCosts != null && recipe.ResourceCosts.TryGetValue(InputId(recipe), out var kg) ? kg : 0;

    /// <summary>
    /// Kilograms one finished batch returns from a store's scrap, by constituent id: input x share x yield, rounded down
    /// ("Other" is slag). The composition is the store's blend; <see cref="AddReturns"/> uses the job's input blend.
    /// </summary>
    public static Dictionary<string, long> Returns(CargoStorageDB storage, ICargoable scrap, ProcessedMaterial recipe)
        => Split(Blends.Of(storage, scrap), recipe).returns;

    /// <summary>
    /// One batch of <paramref name="recipe"/> on <paramref name="mix"/>: the constituents it returns (input x share x yield,
    /// rounded down; "Other" is slag) and, for an early recycler (<see cref="ProcessedMaterial.ScrapLeavesResidue"/>), the
    /// residue it leaves: the hard constituents at their full mass, with their own blend.
    /// </summary>
    public static (Dictionary<string, long> returns, long residueKg, Dictionary<string, double> residueMix) Split(IReadOnlyDictionary<string, double> mix, ProcessedMaterial recipe)
    {
        long input = InputKg(recipe);
        double yield = recipe.ScrapRecoveryYield ?? 0;
        if (!recipe.ScrapLeavesResidue)
            return (BlendMath.Recover(mix, input, yield), 0, new Dictionary<string, double>());
        var easy = mix.Where(kv => !BlendMath.HardConstituents.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        var hard = mix.Where(kv => BlendMath.HardConstituents.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        double hardShare = hard.Values.Sum();
        long residue = (long)Math.Floor(input * hardShare + 1e-9);
        return (BlendMath.Recover(easy, input, yield), residue, BlendMath.Normalise(hard));
    }

    /// <summary>Before a job takes its inputs: the input blend and how much is still to take, for a scrap recipe; else null.</summary>
    internal static (Dictionary<string, double> mix, long before)? BeforeTake(Entity colony, CargoStorageDB storage, IConstructableDesign design, IDictionary<string, long> remaining)
    {
        if (design is not ProcessedMaterial recipe || !IsRecycling(recipe) || Info(colony) is not { } info
            || info.Data.CargoGoods.GetAny(InputId(recipe)) is not { } input)
            return null;
        long before = remaining.TryGetValue(InputId(recipe), out var kg) ? kg : 0;
        return before > 0 ? (new Dictionary<string, double>(Blends.Of(storage, input)), before) : null;
    }

    /// <summary>After a job took its inputs: blends what it took into the job's <see cref="IndustryJob.InputBlend"/>.</summary>
    internal static void AfterTake(IndustryJob job, (Dictionary<string, double> mix, long before)? take, IDictionary<string, long> remaining)
    {
        if (take is not { } t || job.ItemGuid == null)
            return;
        long left = 0;
        foreach (var (id, kg) in remaining)
            if (id == ScrapId || id == ResidueId)
                left = kg;
        long taken = t.before - left;
        if (taken <= 0)
            return;
        job.InputBlend = BlendMath.Mix(job.InputBlend, job.InputBlendKg, t.mix, taken);
        job.InputBlendKg += taken;
    }

    /// <summary>
    /// Puts one finished batch's constituents into the store (kept over capacity, like refit parts), and an early recycler's
    /// residue. The blend is what the job took (<see cref="IndustryJob.InputBlend"/>), else the store's.
    /// </summary>
    internal static void AddReturns(Entity colony, CargoStorageDB storage, ProcessedMaterial recipe, IndustryJob? job = null)
    {
        var info = Info(colony);
        if (info == null || info.Data.CargoGoods.GetAny(InputId(recipe)) is not { } input)
            return;
        var mix = job?.InputBlend is { Count: > 0 } taken ? taken : Blends.Of(storage, input);
        if (job != null)
        {
            job.InputBlend = null;
            job.InputBlendKg = 0;
        }
        var (returns, residueKg, residueMix) = Split(mix, recipe);
        foreach (var (id, kg) in returns)
        {
            if (info.Data.CargoGoods.GetAny(id) is { MassPerUnit: > 0 } good)
                storage.AddCargoByUnitUnbounded(good, kg / good.MassPerUnit);
        }
        if (residueKg > 0 && info.Data.CargoGoods.GetAny(ResidueId) is { MassPerUnit: > 0 } residue)
        {
            long before = storage.GetUnitsStored(residue, false);
            long added = storage.AddCargoByUnitUnbounded(residue, residueKg / residue.MassPerUnit);
            Blends.Received(storage, residue, before, added, residueMix);
        }
    }

    /// <summary>
    /// The build composition of a design (parts expanded into their own resources), as mass shares of the resources the
    /// faction knows. Empty when it has none.
    /// </summary>
    public static Dictionary<string, double> CompositionOf(FactionInfoDB? info, IConstructableDesign design)
    {
        var mass = new Dictionary<string, double>();
        foreach (var (id, units) in Recycling.ReturnsOf(info, design, 1.0))
            mass[id] = units * (double)MassOf(info, id);
        return BlendMath.Cap(MeltParts(info, mass));
    }

    /// <summary>
    /// A composition with its manufactured parts (<see cref="IsPart"/>: control units, pressure vessels and the like) broken down
    /// into what they were made of, so scrap melts back to metals and never to finished parts. Total mass is unchanged.
    /// </summary>
    public static Dictionary<string, double> MeltParts(FactionInfoDB? info, IReadOnlyDictionary<string, double> mass)
    {
        var melted = new Dictionary<string, double>(StringComparer.Ordinal);
        void Add(string id, double kg, int depth)
        {
            if (depth < 8 && Part(info, id) is { } part)
            {
                double input = part.ResourceCosts.Sum(kv => kv.Value * (double)MassOf(info, kv.Key));
                foreach (var (inputId, units) in part.ResourceCosts)
                    Add(inputId, kg * units * MassOf(info, inputId) / input, depth + 1);
            }
            else
                melted[id] = melted.GetValueOrDefault(id) + kg;
        }
        foreach (var (id, kg) in mass)
            Add(id, kg, 0);
        return melted;
    }

    /// <summary>True for a manufactured part: a good made by a solid recipe that leaves process scrap (industry progression plan §4.5).</summary>
    public static bool IsPart(ProcessedMaterial? good)
        => good is { ScrapShare: > 0, OutputAmount: > 0 } && good.ResourceCosts is { Count: > 0 };

    static ProcessedMaterial? Part(FactionInfoDB? info, string id)
        => info?.Data is { } data && (data.CargoGoods.GetAny(id) ?? data.LockedCargoGoods.GetAny(id)) is ProcessedMaterial good && IsPart(good) ? good : null;

    /// <summary>Build mass of a design's resources (parts expanded), kg.</summary>
    public static double BuildMassKg(FactionInfoDB? info, IConstructableDesign design)
        => Recycling.ReturnsOf(info, design, 1.0).Sum(kv => kv.Value * (double)MassOf(info, kv.Key));

    /// <summary>
    /// Melt value of a scrap mix per kg at the faction's seed prices and a yield (Σ share x price x yield).
    /// </summary>
    public static decimal MeltPrice(Game? game, FactionInfoDB info, IReadOnlyDictionary<string, double> mix, double yield)
        => (decimal)BlendMath.MeltValue(mix, id => (double)Pulsar4X.Energy.EnergyPricing.SeedAsk(game, info, id) / Math.Max(1, MassOf(info, id)), yield);

    /// <summary>
    /// The yield residue is priced at: half the Advanced Recycler's 70 % residue reprocessing, because only that tech-gated
    /// building gets anything back from it (an early recycler leaves it whole).
    /// </summary>
    public const double ResidueMarketYield = 0.35;

    /// <summary>The yield an assayed lot of a blended composition good is priced at: scrap at the Recycler's, residue at <see cref="ResidueMarketYield"/>.</summary>
    public static double MarketYieldOf(string cargoId) => cargoId == ResidueId ? ResidueMarketYield : MarketYield;

    /// <summary>True for a good whose lots are assayed: a blended good with a composition (scrap, residue), not an origin blend.</summary>
    public static bool IsAssayed(ICargoable? good) => good is ProcessedMaterial { Blend.Kind: "Composition" };

    /// <summary>
    /// Credits per unit of a lot with this mix: its melt value at the good's market yield (<see cref="MarketYieldOf"/>), times the
    /// unit's mass, unrounded. An empty mix (no blend map) is the good's default composition.
    /// </summary>
    public static decimal LotPrice(Game? game, FactionInfoDB info, ICargoable good, IReadOnlyDictionary<string, double>? mix)
    {
        if (mix == null || mix.Count == 0)
            mix = good is ProcessedMaterial { Blend.Default: { } fallback } ? fallback : new Dictionary<string, double>();
        return MeltPrice(game, info, mix, MarketYieldOf(good.UniqueID)) * Math.Max(1, good.MassPerUnit);
    }

    /// <summary>The ask an auto-priced scrap (or residue) row starts at: the colony's pile at its melt value, else 0.</summary>
    public static decimal MeltAsk(Entity colony, string cargoId = ScrapId)
    {
        if (Info(colony) is not { } info || info.Data.CargoGoods.GetAny(cargoId) is not { } good || !IsAssayed(good)
            || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return 0;
        return Math.Round(LotPrice(colony.Manager?.Game, info, good, Blends.Of(storage, good)), 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// A colony's seed ask for a good: an assayed good (scrap, residue) at its own pile's melt value (<see cref="MeltAsk"/>), so a
    /// rich pile is never offered at the default mix's price; anything else at its embodied-energy seed ask.
    /// </summary>
    public static decimal SeedAsk(Entity colony, FactionInfoDB info, string cargoId)
    {
        if (IsAssayed(info.Data.CargoGoods.GetAny(cargoId)) && MeltAsk(colony, cargoId) is > 0 and var melt)
            return melt;
        return Pulsar4X.Energy.EnergyPricing.SeedAsk(colony.Manager?.Game, info, cargoId);
    }

    /// <summary>
    /// What an automatically managed market pays or charges a unit of an assayed lot (industry progression plan §6 question 5):
    /// selling to it, at most the bid share of the lot's own melt value; buying from it, at least its pile's melt value. So scrap
    /// bought from a managed market cannot be melted for more than it cost, and poor scrap cannot be sold at a rich mix's bid.
    /// </summary>
    public static decimal AssayedPrice(Game? game, FactionInfoDB info, ICargoable good, IReadOnlyDictionary<string, double>? lotMix, decimal listed, bool marketSells)
    {
        decimal melt = LotPrice(game, info, good, lotMix);
        if (marketSells)
            return Math.Max(listed, Math.Round(melt, 2, MidpointRounding.AwayFromZero));
        decimal cap = Math.Round(melt * (decimal)Pulsar4X.Energy.EnergyPricing.BidShare(game), 2, MidpointRounding.AwayFromZero);
        return Math.Min(listed, cap);
    }

    /// <summary>
    /// True when an NPC faction should not buy this lot: the seller asks more than the lot's own blend melts for. The NPC assays
    /// what it buys on a market it does not run, and leaves a dear lot alone rather than pay less than the ask.
    /// </summary>
    public static bool OverAssay(Game game, FactionInfoDB buyer, int buyerFactionId, ICargoable good, IReadOnlyDictionary<string, double>? lotMix, decimal price)
        => game.LocalHumanFactionId >= 0 && buyerFactionId != game.LocalHumanFactionId && IsAssayed(good)
           && price > Math.Round(LotPrice(game, buyer, good, lotMix), 2, MidpointRounding.AwayFromZero);

    static long MassOf(FactionInfoDB? info, string id)
        => info?.Data.CargoGoods.GetAny(id) is { MassPerUnit: > 0 } good ? good.MassPerUnit : 1;

    static FactionInfoDB? Info(Entity colony)
        => colony.Manager?.Game is { } game && game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
            && faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info : null;
}
