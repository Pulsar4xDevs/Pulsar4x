using System;
using System.Collections.Generic;

namespace Pulsar4X.Api;

/// <summary>One entry of a blend: a constituent (scrap) or an origin tag (food, luxuries), as a share of the pile.</summary>
/// <param name="Id">Cargo id of a scrap constituent, else the origin tag ("Other" is slag or small leftovers).</param>
/// <param name="Name">Display name.</param>
/// <param name="Share">0-1.</param>
/// <param name="PricePerKg">Scrap: the constituent's seed price per kg. Luxuries: this origin's value per unit where it
/// is valued. Food: 0.</param>
public sealed record BlendShareView(string Id, string Name, double Share, double PricePerKg = 0);

/// <summary>
/// A pile of a blended good (scrap, food, luxury goods; industry-water slice 3) as one store holds it: its shares,
/// grade and value. The good itself stays one plain cargo; this is what the warehouse badge and the hybrid market read.
/// </summary>
public sealed record BlendView(string CargoId, string Name, long Units, double MassPerUnitKg, IReadOnlyList<BlendShareView> Shares)
{
    /// <summary>The grade the pile falls in (<see cref="BlendMath.GradesOf"/>).</summary>
    public string Grade { get; init; } = "";
    /// <summary>One-line badge for the warehouse row, e.g. "~0.42 cr/kg · Iron/Steel" or "3 types · +4.1 morale".</summary>
    public string Badge { get; init; } = "";
    /// <summary>Scrap: what one unit melts to in a Recycler (60 %) at seed prices, credits.</summary>
    public double MeltPerUnit { get; init; }
    /// <summary>Scrap: the same in a Refinery (25 %).</summary>
    public double RefineryMeltPerUnit { get; init; }
    /// <summary>Food: the satisfaction this mix would give a colony eating it.</summary>
    public double VarietyBonus { get; init; }
    /// <summary>Food: origins holding at least <see cref="BlendMath.VarietyMinShare"/>.</summary>
    public int DistinctTypes { get; init; }
    /// <summary>Luxuries: value of one unit where it is valued (base x rarity x distance, share-weighted), credits.</summary>
    public double ValuePerUnit { get; init; }
    /// <summary>Luxuries: the plain base price of one unit (its seed ask).</summary>
    public double BaseValuePerUnit { get; init; }
}

/// <summary>A seller's pile of a blended good on offer: one assayed lot.</summary>
public sealed record BlendLotView(int SellerId, string SellerName, BlendView Blend, long Units, decimal Ask)
{
    /// <summary>True when the seller is on the buyer's body (the buy is delivered at once, no haul).</summary>
    public bool SameBody { get; init; }
    /// <summary>Luxuries: the main origin's distance from the buyer, AU.</summary>
    public double DistanceAu { get; init; }
    /// <summary>Luxuries: the main origin's rarity multiplier at the buyer.</summary>
    public double Rarity { get; init; }
}

/// <summary>
/// The hybrid market for a colony (owner only): every blended lot offered in its system that it can buy, valued at this
/// colony, and its own blends. The client groups lots into grade buckets.
/// </summary>
public sealed record BlendedMarketView(IReadOnlyList<BlendLotView> Lots, IReadOnlyList<BlendView> Own) : IComponentView
{
    /// <summary>The Recycler's yield the melt values use.</summary>
    public double RecyclerYield { get; init; }
    /// <summary>The Refinery's yield.</summary>
    public double RefineryYield { get; init; }
}
