using System;
using System.Collections.Generic;
using GameEngine.People;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Logistics;

/// <summary>
/// One good the ranking may suggest. <see cref="SellPrice"/> and <see cref="UnitCost"/> are null when they could not be
/// found. <see cref="Demand"/> is the buyer's quantity, null when unknown. <see cref="Producible"/> is false for a good the
/// colony cannot make now. <see cref="CostNote"/> says why the cost is missing ("missing prices", "recipe cycle").
/// </summary>
public readonly record struct ProfitCandidate(
    string CargoId,
    string Name,
    decimal? SellPrice,
    decimal? UnitCost,
    long? Demand,
    string Buyer,
    bool Producible,
    string? CostNote = null);

/// <summary>
/// Builds the market head's Profit hints: goods this colony can make now that sell for more than they cost to make.
/// <para>Producible now: an unlocked material or component design in the faction's industry designs, not a ship, not
/// obsolete, valid, and accepted by at least one of this colony's production lines.</para>
/// <para>Sell price: the highest Bid with a positive buy quantity at a same-body trade partner (the Price intel
/// partners); that quantity is the demand. With no partner bid, this office's own Ask, demand unknown.</para>
/// <para>Unit cost: <see cref="MarketAppraisal"/> for one unit (inputs at market prices, energy, labour). A good whose
/// cost cannot be found, or which has missing input prices or a recipe cycle, is skipped and named.</para>
/// <para>Ranking (<see cref="Rank"/>): expected profit, margin times demand when the demand is known, else the margin
/// of one unit; then margin, then name. Only positive margins, top <see cref="DefaultTop"/>.</para>
/// Computed on demand only.
/// </summary>
public static class ProfitHints
{
    public const int DefaultTop = 5;

    public const string LockedNoHead = "Profit hints are locked: no market head is seated.";
    public const string LockedTechnique =
        "Profit hints are locked until the seated market head's Trade quality is 1.25.";

    /// <summary>Engine entry the API forwards to. Locked when the seated market head does not know the technique.</summary>
    public static ProfitHintsView For(Game game, Entity colony, int top = DefaultTop)
    {
        if (colony == null || !colony.IsValid)
            return ProfitHintsView.Locked(-1, "colony not found");
        if (!CommanderTechniques.KnowsProfitHints(colony))
        {
            string reason = MarketSeat.HasHead(colony) ? LockedTechnique : LockedNoHead;
            return ProfitHintsView.Locked(colony.Id, reason);
        }
        if (game == null || colony.Manager == null)
            return ProfitHintsView.Empty(colony.Id);
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry) || industry.ProductionLines.Count == 0)
            return ProfitHintsView.Empty(colony.Id);
        if (colony.GetFactionOwner is not { } faction || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return ProfitHintsView.Empty(colony.Id);

        var partners = PriceIntel.SameBodyPartners(game, colony);
        partners.RemoveAll(p => p.Id == colony.Id);

        var candidates = new List<ProfitCandidate>();
        foreach (var design in info.IndustryDesigns.Values)
        {
            if (!CanProduceNow(industry, design))
                continue;
            string id = design.UniqueID;

            // Find the buyer first: appraising every design would be wasted work for goods nobody buys.
            decimal? price = null;
            long? demand = null;
            string buyer = "";
            foreach (var other in partners)
            {
                if (!MarketBook.TryGet(other, id, out var theirs) || theirs.Relocation)
                    continue;
                if (theirs.Bid <= 0 || theirs.BuyQuantity <= 0)
                    continue;
                if (price == null || theirs.Bid > price)
                {
                    price = theirs.Bid;
                    demand = theirs.BuyQuantity;
                    buyer = ColonyName(colony, other);
                }
            }
            if (price == null && MarketBook.TryGet(colony, id, out var ours) && !ours.Relocation && ours.Ask > 0)
            {
                price = ours.Ask;
                buyer = "our ask";
            }
            if (price == null)
                continue;

            var appraisal = MarketAppraisal.Appraise(game, colony, id, 1);
            decimal? cost = appraisal.UnitCost;
            string? note = null;
            if (appraisal.Cycles.Count > 0)
                note = "recipe cycle";
            else if (appraisal.MissingPrices.Count > 0 || cost == null)
                note = "missing prices";
            if (note != null)
                cost = null;
            string name = string.IsNullOrEmpty(design.Name) ? appraisal.Name : design.Name;
            candidates.Add(new ProfitCandidate(id, name, price, cost, demand, buyer, true, note));
        }

        return Rank(colony.Id, candidates, top);
    }

    /// <summary>
    /// True when this colony could start a job for the design now: not a ship, refit or scrap job, not obsolete, valid,
    /// and at least one production line accepts it.
    /// </summary>
    public static bool CanProduceNow(IndustryAbilityDB industry, IConstructableDesign design)
    {
        if (industry == null || design == null)
            return false;
        if (design is ShipDesign or ShipRefitDesign or RecycleDesign)
            return false;
        if (!design.IsValid || ObsoleteDesigns.IsObsolete(design))
            return false;
        foreach (var line in industry.ProductionLines.Values)
        {
            if (IndustryTools.LineAccepts(line, design))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The pure ranking. Keeps producible candidates with a sell price, a unit cost, and a positive margin; orders them
    /// by expected profit (margin × demand, or the margin when demand is unknown), then margin, then name and id; keeps
    /// the first <paramref name="top"/>. Producible candidates with a sell price but no cost are named in Skipped.
    /// </summary>
    public static ProfitHintsView Rank(int colonyId, IEnumerable<ProfitCandidate> candidates, int top = DefaultTop)
    {
        var hints = new List<ProfitHint>();
        var skipped = new List<string>();
        foreach (var c in candidates)
        {
            if (!c.Producible || c.SellPrice is not decimal price || price <= 0)
                continue;
            string name = string.IsNullOrEmpty(c.Name) ? c.CargoId : c.Name;
            if (c.UnitCost is not decimal cost || cost < 0)
            {
                skipped.Add(name + " (" + (string.IsNullOrEmpty(c.CostNote) ? "no cost" : c.CostNote) + ")");
                continue;
            }
            decimal margin = price - cost;
            if (margin <= 0)
                continue;
            decimal? percent = cost > 0 ? Math.Round(margin / cost * 100m, 1, MidpointRounding.AwayFromZero) : null;
            long? demand = c.Demand is long d && d > 0 ? d : null;
            decimal? revenue = demand is long qty ? price * qty : null;
            decimal? profit = demand is long q ? margin * q : null;
            hints.Add(new ProfitHint(c.CargoId, name, price, cost, margin, percent, demand, revenue, profit, c.Buyer ?? ""));
        }

        hints.Sort((a, b) =>
        {
            int cmp = (b.EstimatedProfit ?? b.Margin).CompareTo(a.EstimatedProfit ?? a.Margin);
            if (cmp != 0) return cmp;
            cmp = b.Margin.CompareTo(a.Margin);
            if (cmp != 0) return cmp;
            cmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.CargoId, b.CargoId);
        });
        if (top >= 0 && hints.Count > top)
            hints.RemoveRange(top, hints.Count - top);
        skipped.Sort(StringComparer.OrdinalIgnoreCase);
        return new ProfitHintsView(colonyId, true, hints, skipped, null);
    }

    static string ColonyName(Entity viewer, Entity other)
        => other.TryGetDataBlob<NameDB>(out var name) ? name.GetName(viewer.FactionOwnerID) : other.Id.ToString();
}
