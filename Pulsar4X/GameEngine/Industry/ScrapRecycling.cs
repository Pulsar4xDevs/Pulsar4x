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
        return BlendMath.Cap(mass);
    }

    /// <summary>Build mass of a design's resources (parts expanded), kg.</summary>
    public static double BuildMassKg(FactionInfoDB? info, IConstructableDesign design)
        => Recycling.ReturnsOf(info, design, 1.0).Sum(kv => kv.Value * (double)MassOf(info, kv.Key));

    /// <summary>
    /// Melt value of a scrap mix per kg at the faction's seed prices and a yield (Σ share x price x yield).
    /// </summary>
    public static decimal MeltPrice(Game? game, FactionInfoDB info, IReadOnlyDictionary<string, double> mix, double yield)
        => (decimal)BlendMath.MeltValue(mix, id => (double)Pulsar4X.Energy.EnergyPricing.SeedAsk(game, info, id) / Math.Max(1, MassOf(info, id)), yield);

    /// <summary>The ask an auto-priced scrap row starts at: the colony's scrap mix at its melt value (Recycler yield), else 0.</summary>
    public static decimal MeltAsk(Entity colony)
    {
        if (Info(colony) is not { } info || info.Data.CargoGoods.GetAny(ScrapId) is not { } scrap
            || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return 0;
        return Math.Round(MeltPrice(colony.Manager?.Game, info, Blends.Of(storage, scrap), MarketYield), 2, MidpointRounding.AwayFromZero);
    }

    static long MassOf(FactionInfoDB? info, string id)
        => info?.Data.CargoGoods.GetAny(id) is { MassPerUnit: > 0 } good ? good.MassPerUnit : 1;

    static FactionInfoDB? Info(Entity colony)
        => colony.Manager?.Game is { } game && game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
            && faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info : null;
}
