using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Storage;

namespace Pulsar4X.Engine.Api
{
    /// <summary>
    /// Blended goods for the client (industry-water slice 3): a pile's <see cref="BlendView"/> (warehouse badge, appraisal)
    /// and a colony's <see cref="BlendedMarketView"/> (every blended lot it can buy in its system, valued at the colony).
    /// </summary>
    internal static class BlendProjection
    {
        /// <summary>
        /// The pile of <paramref name="good"/> in <paramref name="storage"/>, valued for <paramref name="viewer"/> at
        /// <paramref name="here"/> (a colony; null values luxuries as if at home). Null for a plain good or an empty pile.
        /// </summary>
        public static BlendView? Of(CargoStorageDB storage, ICargoable good, FactionInfoDB viewer, Entity? here, long? units = null)
        {
            if (!Blends.IsBlended(good))
                return null;
            long have = units ?? storage.GetUnitsStored(good, false);
            if (have <= 0)
                return null;
            var game = viewer.OwningEntity?.Manager?.Game;
            var mix = Blends.Of(storage, good);
            double mass = Math.Max(1, good.MassPerUnit);
            string Name(string id) => viewer.Data.CargoGoods.GetAny(id) is { } c && !string.IsNullOrEmpty(c.Name) ? c.Name : id;
            string Short(string id) => Name(id).Split(' ')[0];

            var shares = new List<BlendShareView>();
            if (good.UniqueID == BlendMath.ScrapId)
            {
                foreach (var (id, share) in mix.OrderByDescending(m => m.Value))
                {
                    double price = id == BlendMath.Other ? 0 : (double)EnergyPricing.SeedAsk(game, viewer, id)
                        / Math.Max(1, viewer.Data.CargoGoods.GetAny(id)?.MassPerUnit ?? 1);
                    shares.Add(new BlendShareView(id, id == BlendMath.Other ? "Other (slag)" : Name(id), share, price));
                }
                double melt = (double)ScrapRecycling.MeltPrice(game, viewer, mix, ScrapRecycling.MarketYield) * mass;
                return new BlendView(good.UniqueID, good.Name, have, mass, shares)
                {
                    Grade = BlendMath.ScrapGrade(mix),
                    MeltPerUnit = melt,
                    RefineryMeltPerUnit = (double)ScrapRecycling.MeltPrice(game, viewer, mix, ScrapRecycling.RefineryYield) * mass,
                    Badge = $"~{melt:0.###} cr/u · " + BlendMath.Summary(mix, Short),
                };
            }
            if (good.UniqueID == BlendMath.FoodId || CivilianTiers.IsFood(good))
            {
                foreach (var (id, share) in mix.OrderByDescending(m => m.Value))
                    shares.Add(new BlendShareView(id, id, share));
                var staples = good is ProcessedMaterial { Blend.Staples: { } s } ? new HashSet<string>(s) : new HashSet<string>();
                double bonus = BlendMath.VarietyBonus(mix);
                int types = BlendMath.DistinctTypes(mix);
                return new BlendView(good.UniqueID, good.Name, have, mass, shares)
                {
                    Grade = BlendMath.FoodGrade(mix, staples),
                    VarietyBonus = bonus,
                    DistinctTypes = types,
                    Badge = types <= 1 ? "1 type" : $"{types} types · +{bonus:0.#} morale",
                };
            }

            // Luxury goods: each origin valued here by rarity and distance.
            double basePrice = (double)EnergyPricing.SeedAsk(game, viewer, good.UniqueID);
            var homeMix = here != null && here.TryGetDataBlob<CargoStorageDB>(out var homeStore) ? Blends.Of(homeStore, good) : null;
            double value = 0;
            foreach (var (id, share) in mix.OrderByDescending(m => m.Value))
            {
                var (local, au) = Origin(here, id);
                double destShare = homeMix != null && homeMix.TryGetValue(id, out var d) ? d : 0;
                double each = BlendMath.LuxuryValue(basePrice, local, destShare, au, BlendMath.OriginBonus(id));
                shares.Add(new BlendShareView(id, id, share, each));
                value += share * each;
            }
            return new BlendView(good.UniqueID, good.Name, have, mass, shares)
            {
                Grade = basePrice > 0 ? BlendMath.LuxuryGrade(value / basePrice) : "Common",
                ValuePerUnit = value,
                BaseValuePerUnit = basePrice,
                Badge = $"~{value:0.##} cr/u · " + BlendMath.Summary(mix, id => id.Split(' ')[0]),
            };
        }

        /// <summary>
        /// Where a luxury origin tag ("&lt;body&gt; Crafts", "&lt;body&gt; Spice Delicacies") comes from, seen from
        /// <paramref name="here"/>: local when the body is here's body (or unknown), else the distance in AU.
        /// </summary>
        static (bool Local, double Au) Origin(Entity? here, string tag)
        {
            if (here == null || !here.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity == null || here.Manager == null)
                return (true, 0);
            string bodyName = tag.EndsWith(" Crafts", StringComparison.Ordinal) ? tag[..^" Crafts".Length]
                : tag.EndsWith(" " + BlendMath.SpiceTag + " Delicacies", StringComparison.Ordinal) ? tag[..^(" " + BlendMath.SpiceTag + " Delicacies").Length]
                : "";
            if (bodyName == "")
                return (true, 0);
            var body = here.Manager.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                .FirstOrDefault(b => b.TryGetDataBlob<NameDB>(out var n) && (n.DefaultName == bodyName || n.GetName(here.FactionOwnerID) == bodyName));
            if (body == null || body.Id == info.PlanetEntity.Id)
                return (true, 0);
            double metres = (MoveMath.GetAbsolutePosition(body) - MoveMath.GetAbsolutePosition(info.PlanetEntity)).Length();
            return (false, metres / UniversalConstants.Units.MetersPerAu);
        }

        /// <summary>
        /// The hybrid market for an owned colony with a logistics office: every other office in its system it may buy from
        /// (its own faction's, or one that grants Trade with exchange open) that sells a blended good, one lot per seller
        /// and good, valued here; and the colony's own blends.
        /// </summary>
        public static BlendedMarketView? MarketOf(Entity colony, int factionId)
        {
            if (colony.FactionOwnerID != factionId || !colony.HasDataBlob<LogiBaseDB>() || !colony.TryGetDataBlob<CargoStorageDB>(out var own)
                || colony.Manager?.Game is not { } game || !game.Factions.TryGetValue(factionId, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var viewer))
                return null;
            var blended = new[] { BlendMath.ScrapId, BlendMath.FoodId, BlendMath.LuxuryId }
                .Select(id => viewer.Data.CargoGoods.GetAny(id)).Where(g => g != null && Blends.IsBlended(g)).ToList();
            if (blended.Count == 0)
                return null;

            var ownViews = new List<BlendView>();
            foreach (var good in blended)
                if (Of(own, good!, viewer, colony) is { } view)
                    ownViews.Add(view);

            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var body = colonyInfoDB.PlanetEntity;
            var lots = new List<BlendLotView>();
            foreach (var office in colony.Manager.GetAllEntitiesWithDataBlob<LogiBaseDB>())
            {
                if (office.Id == colony.Id || !office.IsValid || !office.TryGetDataBlob<CargoStorageDB>(out var store))
                    continue;
                bool mine = office.FactionOwnerID == factionId;
                if (!mine && !(FactionStanceRules.Granted(game, office.FactionOwnerID, factionId, FactionGrants.Trade)
                               && FactionStanceRules.CanTrade(game, factionId, office.FactionOwnerID)))
                    continue;
                if (!game.Factions.TryGetValue(office.FactionOwnerID, out var seller) || !seller.TryGetDataBlob<FactionInfoDB>(out var sellerInfo))
                    continue;
                if (!office.TryGetDataBlob<LogiBaseDB>(out var book)) throw new KeyNotFoundException(nameof(LogiBaseDB));
                foreach (var good in blended)
                {
                    if (!book.Listings.TryGetValue(good!.UniqueID, out var listing) || listing.Relocation || listing.SellQuantity <= 0
                        || sellerInfo.Data.CargoGoods.GetAny(good.UniqueID) is not { } theirs)
                        continue;
                    long units = Math.Min(listing.SellQuantity, MarketBook.Stock(office, theirs));
                    if (units <= 0 || Of(store, theirs, viewer, colony, units) is not { } view)
                        continue;
                    double au = 0, rarity = 1;
                    if (good.UniqueID == BlendMath.LuxuryId && view.Shares.Count > 0)
                    {
                        var top = view.Shares[0];
                        var (local, distance) = Origin(colony, top.Id);
                        double destShare = ownViews.FirstOrDefault(v => v.CargoId == good.UniqueID)?.Shares.FirstOrDefault(s => s.Id == top.Id)?.Share ?? 0;
                        au = distance;
                        rarity = BlendMath.LuxuryRarity(local, destShare, BlendMath.OriginBonus(top.Id));
                    }
                    bool sameBody = office.TryGetDataBlob<ColonyInfoDB>(out var oi) && body != null && oi.PlanetEntity?.Id == body.Id;
                    lots.Add(new BlendLotView(office.Id, office.GetName(factionId), view, units, listing.Ask)
                    {
                        SameBody = sameBody,
                        DistanceAu = au,
                        Rarity = rarity,
                    });
                }
            }
            return new BlendedMarketView(lots, ownViews)
            {
                RecyclerYield = ScrapRecycling.MarketYield,
                RefineryYield = ScrapRecycling.RefineryYield,
            };
        }
    }
}
