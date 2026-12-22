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
/// 25 %, the Recycler's Scrap Recycling 60 %) turns it back into constituents: mass x share x yield.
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

    /// <summary>Scrap input of one batch, kg.</summary>
    public static long InputKg(ProcessedMaterial recipe)
        => recipe.ResourceCosts != null && recipe.ResourceCosts.TryGetValue(ScrapId, out var kg) ? kg : 0;

    /// <summary>
    /// Kilograms one finished batch returns from a store's scrap, by constituent id: input x share x yield, rounded down
    /// ("Other" is slag). The composition is the store's scrap blend when the batch finishes.
    /// </summary>
    public static Dictionary<string, long> Returns(CargoStorageDB storage, ICargoable scrap, ProcessedMaterial recipe)
        => BlendMath.Recover(Blends.Of(storage, scrap), InputKg(recipe), recipe.ScrapRecoveryYield ?? 0);

    /// <summary>Puts one finished batch's constituents into the store (kept over capacity, like refit parts).</summary>
    internal static void AddReturns(Entity colony, CargoStorageDB storage, ProcessedMaterial recipe)
    {
        var info = Info(colony);
        if (info == null || info.Data.CargoGoods.GetAny(ScrapId) is not { } scrap)
            return;
        foreach (var (id, kg) in Returns(storage, scrap, recipe))
        {
            if (info.Data.CargoGoods.GetAny(id) is { MassPerUnit: > 0 } good)
                storage.AddCargoByUnitUnbounded(good, kg / good.MassPerUnit);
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
