using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Movement;
using Pulsar4X.Storage;

namespace Pulsar4X.Industry;

/// <summary>
/// Bottleneck text (industry progression plan v1 item 6, rule 6 "trade is a first-class route"). For an input a job is short of,
/// names the shortage and every route to it side by side: making it here, the nearest colony of the faction with stock to spare,
/// and the cheapest market offer the faction may trade with; or "no source anywhere". Worked out on demand (when a stalled job is
/// projected) and cached per colony and good for the game day, so the galaxy is scanned at most once a day per stalled input.
/// </summary>
public static class Bottlenecks
{
    /// <summary>The routes to one short input, as found on <see cref="Day"/>.</summary>
    public sealed record Routes(DateTime Day, string Surplus, string Offer, bool MinedHere)
    {
        /// <summary>The other colony of the faction with the most-to-hand spare stock, e.g. "Mars Outpost has 1,200 spare"; empty when none.</summary>
        public string Surplus { get; init; } = Surplus;
        /// <summary>The cheapest market listing, e.g. "Ceres Depot sells 4,000 at 2.50 cr"; empty when none.</summary>
        public string Offer { get; init; } = Offer;
    }

    static readonly ConditionalWeakTable<Game, Dictionary<(int colony, string cargo), Routes>> Cache = new();

    /// <summary>
    /// One line for a short input: "Short 7,000 Regolith (have 0). Make: Refinery. Nearest surplus: … Best offer: …" or "… No source anywhere."
    /// <paramref name="makeAt"/> is the line that could make it here (empty when none can).
    /// </summary>
    public static string Text(Entity colony, ICargoable good, string name, long shortBy, long have, string makeAt)
    {
        var routes = For(colony, good);
        var parts = new List<string> { $"Short {shortBy:N0} {name} (have {have:N0})." };
        bool any = false;
        if (makeAt.Length > 0)
        {
            parts.Add($"Make: {makeAt}.");
            any = true;
        }
        if (routes.MinedHere)
        {
            parts.Add("Mined here.");
            any = true;
        }
        if (routes.Surplus.Length > 0)
        {
            parts.Add($"Nearest surplus: {routes.Surplus}.");
            any = true;
        }
        if (routes.Offer.Length > 0)
        {
            parts.Add($"Buy: {routes.Offer}.");
            any = true;
        }
        if (!any)
            parts.Add("No source anywhere.");
        return string.Join(" ", parts);
    }

    /// <summary>The routes to <paramref name="good"/> for this colony today, from the day's cache.</summary>
    public static Routes For(Entity colony, ICargoable good)
    {
        var game = colony.Manager?.Game;
        DateTime day = colony.StarSysDateTime.Date;
        if (game == null)
            return new Routes(day, "", "", false);
        var cache = Cache.GetValue(game, _ => new Dictionary<(int, string), Routes>());
        lock (cache)
        {
            if (cache.TryGetValue((colony.Id, good.UniqueID), out var known) && known.Day == day)
                return known;
            var routes = new Routes(day, NearestSurplus(game, colony, good), BestOffer(game, colony, good), MinedHere(colony, good));
            cache[(colony.Id, good.UniqueID)] = routes;
            return routes;
        }
    }

    /// <summary>Units a colony can spare: its stock less what its own jobs, runway and fuel reserve need and its warehouse minimum.</summary>
    public static long Spare(Entity colony, ICargoable good)
    {
        long stock = MarketBook.Stock(colony, good);
        if (stock <= 0)
            return 0;
        long keep = RunMarketPlan.Needed(colony, good.UniqueID) + (StockRules.Get(colony, good.UniqueID)?.Min ?? 0);
        return Math.Max(0, stock - keep);
    }

    static string NearestSurplus(Game game, Entity colony, ICargoable good)
    {
        Entity? best = null;
        long bestSpare = 0;
        double bestDistance = double.MaxValue;
        foreach (var other in AllColonies(game))
        {
            if (other.Id == colony.Id || other.FactionOwnerID != colony.FactionOwnerID)
                continue;
            long spare = Spare(other, good);
            if (spare <= 0)
                continue;
            double distance = Distance(colony, other);
            if (best == null || distance < bestDistance || (distance == bestDistance && spare > bestSpare))
            {
                best = other;
                bestSpare = spare;
                bestDistance = distance;
            }
        }
        return best == null ? "" : $"{best.GetName(colony.FactionOwnerID)} has {bestSpare:N0} spare";
    }

    static string BestOffer(Game game, Entity colony, ICargoable good)
    {
        Entity? best = null;
        MarketListing? bestListing = null;
        long bestUnits = 0;
        foreach (var market in AllColonies(game))
        {
            if (market.Id == colony.Id || !MarketBook.TryGet(market, good.UniqueID, out var listing) || listing.Relocation
                || listing.SellQuantity <= 0
                || !FactionStanceRules.CanTrade(game, colony.FactionOwnerID, market.FactionOwnerID))
                continue;
            long units = Math.Min(listing.SellQuantity, MarketBook.Sellable(market, listing, good));
            if (units <= 0)
                continue;
            if (bestListing == null || listing.Ask < bestListing.Ask || (listing.Ask == bestListing.Ask && units > bestUnits))
            {
                best = market;
                bestListing = listing;
                bestUnits = units;
            }
        }
        return best == null ? "" : $"{best.GetName(colony.FactionOwnerID)} sells {bestUnits:N0} at {bestListing!.Ask:0.00} cr";
    }

    static bool MinedHere(Entity colony, ICargoable good)
    {
        if (!colony.TryGetDataBlob<MiningDB>(out var mining))
            return false;
        foreach (var layer in new[] { DepositLayer.Crust, DepositLayer.Mantle, DepositLayer.Seabed })
            if (mining.ActualRate(layer) is { } rates && rates.TryGetValue(good.ID, out var rate) && rate > 0)
                return true;
        return false;
    }

    static IEnumerable<Entity> AllColonies(Game game)
        => game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>());

    /// <summary>Metres between two colonies in one system; colonies in other systems sort after every local one.</summary>
    static double Distance(Entity a, Entity b)
    {
        if (a.Manager != b.Manager || !a.TryGetDataBlob<PositionDB>(out var pa) || !b.TryGetDataBlob<PositionDB>(out var pb))
            return double.MaxValue / 2;
        return pa.GetDistanceTo_m(pb);
    }
}
