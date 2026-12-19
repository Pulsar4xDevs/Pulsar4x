using System;
using System.Collections.Generic;
using GameEngine.People;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>
/// Builds a Price intel snapshot: for goods this colony trades, which same-body trade-partner
/// markets pay more (Bid above our Ask) or sell cheaper (Ask below our Bid).
/// </summary>
public static class PriceIntel
{
    public const string LockedNoHead = "Price intel is locked: no market head is seated.";
    public const string LockedTechnique =
        "Price intel is locked until the seated market head's Trade quality is 1.25.";

    /// <summary>Engine entry the API forwards to. Locked when the seated market head does not know the technique.</summary>
    public static PriceIntelView For(Game game, Entity colony)
    {
        if (colony == null || !colony.IsValid)
            return PriceIntelView.Locked(-1, "colony not found");
        if (!CommanderTechniques.KnowsPriceIntel(colony))
        {
            string reason = MarketSeat.HasHead(colony) ? LockedTechnique : LockedNoHead;
            return PriceIntelView.Locked(colony.Id, reason);
        }
        if (game == null || colony.Manager == null)
            return PriceIntelView.Empty(colony.Id);

        if (!colony.TryGetDataBlob<LogiBaseDB>(out var book) || book.Listings.Count == 0)
            return PriceIntelView.Empty(colony.Id);

        var traded = new List<MarketListing>();
        foreach (var row in book.Listings.Values)
        {
            if (row.Relocation)
                continue;
            if (row.Ask > 0 || row.Bid > 0)
                traded.Add(row);
        }
        if (traded.Count == 0)
            return PriceIntelView.Empty(colony.Id);

        traded.Sort((a, b) => string.CompareOrdinal(a.CargoId, b.CargoId));

        var partners = SameBodyPartners(game, colony);
        var goods = new List<PriceIntelGood>();
        foreach (var ours in traded)
        {
            var higher = new List<PriceIntelQuote>();
            var lower = new List<PriceIntelQuote>();
            foreach (var other in partners)
            {
                if (!MarketBook.TryGet(other, ours.CargoId, out var theirs) || theirs.Relocation)
                    continue;
                if (ours.Ask > 0 && theirs.Bid > ours.Ask && theirs.BuyQuantity > 0)
                {
                    higher.Add(Quote(colony, other, theirs.Bid, theirs.BuyQuantity, theirs.Bid - ours.Ask));
                }
                if (ours.Bid > 0 && theirs.Ask > 0 && theirs.Ask < ours.Bid && theirs.SellQuantity > 0)
                {
                    lower.Add(Quote(colony, other, theirs.Ask, theirs.SellQuantity, ours.Bid - theirs.Ask));
                }
            }
            if (higher.Count == 0 && lower.Count == 0)
                continue;
            higher.Sort((a, b) =>
            {
                int cmp = b.Spread.CompareTo(a.Spread);
                return cmp != 0 ? cmp : a.ColonyId.CompareTo(b.ColonyId);
            });
            lower.Sort((a, b) =>
            {
                int cmp = b.Spread.CompareTo(a.Spread);
                return cmp != 0 ? cmp : a.ColonyId.CompareTo(b.ColonyId);
            });
            decimal? ourAsk = ours.Ask > 0 ? ours.Ask : null;
            decimal? ourBid = ours.Bid > 0 ? ours.Bid : null;
            goods.Add(new PriceIntelGood(
                ours.CargoId,
                CargoName(colony, ours.CargoId),
                ourAsk,
                ourBid,
                higher,
                lower));
        }

        if (goods.Count == 0)
            return PriceIntelView.Empty(colony.Id);
        return new PriceIntelView(colony.Id, true, goods, null);
    }

    internal static List<Entity> SameBodyPartners(Game game, Entity colony)
    {
        var partners = new List<Entity>();
        foreach (var other in colony.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
        {
            if (!SameBody.Is(colony, other))
                continue;
            if (!other.HasDataBlob<LogiBaseDB>())
                continue;
            if (!FactionStanceRules.CanTrade(game, colony.FactionOwnerID, other.FactionOwnerID))
                continue;
            partners.Add(other);
        }
        partners.Sort((a, b) => a.Id.CompareTo(b.Id));
        return partners;
    }

    static PriceIntelQuote Quote(Entity viewer, Entity other, decimal price, long quantity, decimal spread)
    {
        string colonyName = other.TryGetDataBlob<NameDB>(out var name) ? name.GetName(viewer.FactionOwnerID) : other.Id.ToString();
        string factionName = other.FactionOwnerID.ToString();
        if (viewer.Manager?.Game != null
            && viewer.Manager.Game.Factions.TryGetValue(other.FactionOwnerID, out var faction)
            && faction.TryGetDataBlob<NameDB>(out var fname))
        {
            factionName = fname.GetName(viewer.FactionOwnerID);
        }
        return new PriceIntelQuote(other.Id, colonyName, other.FactionOwnerID, factionName, price, quantity, spread);
    }

    static string CargoName(Entity colony, string cargoId)
    {
        if (colony.GetFactionOwner is { } faction
            && faction.TryGetDataBlob<FactionInfoDB>(out var info)
            && info.Data?.CargoGoods != null)
        {
            var good = info.Data.CargoGoods.GetAny(cargoId);
            if (good != null && !string.IsNullOrEmpty(good.Name))
                return good.Name;
            if (info.IndustryDesigns != null && info.IndustryDesigns.TryGetValue(cargoId, out var design)
                && design != null && !string.IsNullOrEmpty(design.Name))
                return design.Name;
        }
        return cargoId;
    }
}
