using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>
/// Standing colony job. Adds a policy row for warehouse stock that has none,
/// then returns that colony's RunMarket actions. A new row asks the good's seed ask and bids its seed bid
/// (multi-faction phase 4; it was 0 / 0 before).
/// </summary>
public class OfferStockPlan : IGoalPlanner
{
    public GoalType Type => GoalType.OfferStock;

    public PlanResult Plan(Entity managedEntity, Goal goal, DateTime atDateTime)
    {
        using var roleScope = Pulsar4X.Modding.CoreRoles.BeginLookupScope();
        var notes = new List<string>();
        var actions = new List<EntityAction>();

        // Automatic refining is for NPC colonies only: on the player's colonies only the warehouse Make settings
        // (StockRules.QueueTowardMin) refine. The row an older pass wrote there is cleaned up.
        bool player = StockRules.IsPlayerColony(managedEntity);
        // The warehouse admin (E5) keeps its rules up to date (it throttles itself to every 10 days). Where it runs,
        // its IndustryMin rules drive refining instead of the thinnest-pile heuristic.
        var admin = new ManageWarehousePlan().Plan(managedEntity, goal, atDateTime);
        if (!string.IsNullOrEmpty(admin.Message))
            notes.Add(admin.Message);
        if (!player)
            PriceRefiningRows(managedEntity);
        if (player)
            DropRefiningRows(managedEntity);
        else if (!StockRules.AdminManagesWarehouse(managedEntity))
        {
            var industry = new RunIndustryPlan().Plan(managedEntity, goal, atDateTime);
            actions.AddRange(industry.Actions);
            if (!string.IsNullOrEmpty(industry.Message))
                notes.Add(industry.Message);
        }

        // Offering stock prices it: only a managed market (a seated market head, or an NPC's) does that.
        // The player's market lists only what the warehouse rules (and the player's own priced rows) ask for: no pile
        // rows there, and ones an older pass added are dropped.
        if (player)
            DropPileRows(managedEntity);
        else if (managedEntity.HasDataBlob<LogiBaseDB>() && GameEngine.People.MarketSeat.ManagesMarket(managedEntity))
            Offer(managedEntity, notes);

        // Multi-faction phase 4: bloc demand rows consume, and their bids follow the shortage premium.
        BlocDemand.Run(managedEntity, atDateTime);

        var market = new RunMarketPlan().Plan(managedEntity, goal, atDateTime);
        actions.AddRange(market.Actions);
        return new PlanResult
        {
            Status = GoalStatus.Active,
            Message = Join(market.Message, notes),
            Actions = actions,
            SubGoals = Array.Empty<(Entity, Goal)>(),
        };
    }

    /// <summary>
    /// Removes the rows <see cref="RunIndustryPlan"/> wrote (no prices, no demand, a Max only: the refine-to target)
    /// and their listings. Returns the number removed.
    /// </summary>
    internal static int DropRefiningRows(Entity colony)
    {
        if (!colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
            return 0;
        var stray = policy.Rows.Where(pair => IsRefiningRow(pair.Value)).Select(pair => pair.Key).ToList();
        foreach (var key in stray)
        {
            policy.Rows.Remove(key);
            if (MarketBook.TryGet(colony, key, out var listing) && !listing.Relocation)
                MarketBook.RemoveListing(colony, key);
        }
        return stray.Count;
    }

    /// <summary>
    /// An older save's refining rows (written with ask 0) get the seed ask, so they sell their surplus instead of giving
    /// it away. Returns the number repaired.
    /// </summary>
    internal static int PriceRefiningRows(Entity colony)
    {
        if (!colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy)
            || !colony.GetFactionOwner.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info))
            return 0;
        int repaired = 0;
        foreach (var row in policy.Rows.Values.Where(IsRefiningRow))
        {
            string id = row.CargoId;
            decimal ask = string.IsNullOrEmpty(id) ? 0 : Pulsar4X.Energy.EnergyPricing.SeedAsk(colony.Manager?.Game, info, id);
            if (ask <= 0)
                continue;
            row.Ask = ask;
            repaired++;
        }
        return repaired;
    }

    /// <summary>Removes automatic pile rows (auto-priced, no warehouse rule) and their listings. Returns the number removed.</summary>
    internal static int DropPileRows(Entity colony)
    {
        if (!colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
            return 0;
        var piles = policy.Rows.Where(pair => pair.Value.AutoPriced && StockRules.Get(colony, pair.Key) == null).Select(pair => pair.Key).ToList();
        foreach (var key in piles)
        {
            policy.Rows.Remove(key);
            if (MarketBook.TryGet(colony, key, out var listing) && !listing.Relocation)
                MarketBook.RemoveListing(colony, key);
        }
        return piles.Count;
    }

    static bool IsRefiningRow(MarketPolicyRow row)
        => !row.AutoPriced && !row.AutoProduce && row.Ask == 0 && row.Bid == 0 && row.Min == 0 && row.Max > 0
           && row.UsePerDay == 0 && row.BidFactor == 0 && row.OutputPerDay == 0 && row.OutputPerDayPerMillion == 0;

    static void Offer(Entity colony, List<string> notes)
    {
        if (!colony.TryGetDataBlob<LogiBaseDB>(out var office))
            return;

        // A pile is offered only when it is a real surplus worth selling (MarketRotation.PileMinValue at the seed ask,
        // above what the warehouse, plant fuel, needs and queued jobs hold back). Pile rows that fell below that and
        // hold no listing are dropped, freeing their slot.
        DropPetty(colony);
        var piles = Piles(colony).Where(p => SurplusValue(colony, p.Id, p.Stock) >= MarketRotation.PileMinValue).ToList();
        // Manufactured parts are the colony's own building stock: they are offered, but only in a slot nothing else fills.
        var goods = colony.GetFactionOwner.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var owner) ? owner.Data.CargoGoods : null;
        bool IsPart(string id) => Pulsar4X.Industry.ScrapRecycling.IsPart(goods?.GetAny(id) as Pulsar4X.Industry.ProcessedMaterial);
        piles.Sort((a, b) =>
        {
            int byPart = IsPart(a.Id).CompareTo(IsPart(b.Id));
            if (byPart != 0)
                return byPart;
            int byStock = b.Stock.CompareTo(a.Stock);
            if (byStock != 0)
                return byStock;
            return string.CompareOrdinal(a.Id, b.Id);
        });

        // Pile rows fill only spare slots: those no priced row, warehouse-ruled row or ruled item still waiting for
        // a row will want. Ruled items get their rows from the warehouse (StockRules.AddSellRows), and a pile with
        // nothing above its hold is not offered.
        int capacity = office.Capacity < 0 ? 0 : office.Capacity;
        colony.TryGetDataBlob<ColonyStockRulesDB>(out var rules);
        colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy);
        int reserved = rules?.Rules.Values.Count(r => (r.Max != null || r.MarketMin != null) && policy?.Rows.ContainsKey(r.CargoId) != true) ?? 0;
        int spare = capacity - (policy?.Rows.Count ?? 0) - reserved;
        int skipped = 0;
        foreach (var pile in piles)
        {
            if (HasRow(colony, pile.Id) || StockRules.Get(colony, pile.Id) is { } rule && (rule.Max != null || rule.MarketMin != null))
                continue;
            if (pile.Stock <= StockRules.SellHold(colony, pile.Id, 0, true))
                continue;
            if (spare <= 0 || !TryAddRow(colony, pile.Id, capacity))
            {
                skipped++;
                continue;
            }
            spare--;
        }
        if (skipped > 0)
            notes.Add($"{skipped} skipped for capacity");
    }

    /// <summary>The surplus of a pile above everything held back, at the good's seed ask.</summary>
    internal static decimal SurplusValue(Entity colony, string cargoId, long stock)
    {
        long hold = Math.Max(StockRules.SellHold(colony, cargoId, 0, true), RunMarketPlan.Needed(colony, cargoId));
        long surplus = stock - hold;
        if (surplus <= 0)
            return 0;
        var faction = colony.GetFactionOwner.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info) ? info : null;
        decimal ask = faction == null ? 0 : Pulsar4X.Industry.ScrapRecycling.SeedAsk(colony, faction, cargoId);
        return surplus * ask;
    }

    static void DropPetty(Entity colony)
    {
        if (!colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
            return;
        foreach (var key in policy.Rows.Where(p => p.Value.AutoPriced && StockRules.Get(colony, p.Key) == null).Select(p => p.Key).ToList())
        {
            if (MarketBook.TryGet(colony, key, out _) || SurplusValue(colony, key, StockOf(colony, key)) >= MarketRotation.PileMinValue)
                continue;
            policy.Rows.Remove(key);
        }
    }

    static List<(string Id, long Stock)> Piles(Entity colony)
    {
        var piles = new List<(string Id, long Stock)>();
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return piles;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var store in storage.TypeStores.Values)
        {
            foreach (var cargo in store.Cargoables.Values)
            {
                if (string.IsNullOrEmpty(cargo.UniqueID) || !seen.Add(cargo.UniqueID))
                    continue;
                long stock = StockOf(colony, cargo.UniqueID);
                if (stock > 0)
                    piles.Add((cargo.UniqueID, stock));
            }
        }
        return piles;
    }

    static bool TryAddRow(Entity colony, string cargoId, int capacity)
    {
        if (!colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
        {
            policy = new ColonyMarketPolicyDB();
            colony.SetDataBlob(policy);
        }
        if (policy.Rows.ContainsKey(cargoId))
            return true;
        if (policy.Rows.Count >= capacity)
            return false;

        var game = colony.Manager?.Game;
        var faction = colony.GetFactionOwner.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info) ? info : null;
        policy.Rows[cargoId] = new MarketPolicyRow
        {
            CargoId = cargoId,
            Min = 0,
            Max = 0,
            AutoProduce = false,
            AutoPriced = true,
            // An assayed good (scrap, residue) asks its own pile's melt value (plan §6 question 5).
            Ask = faction == null ? 0 : Pulsar4X.Industry.ScrapRecycling.SeedAsk(colony, faction, cargoId),
            Bid = faction == null ? 0 : Pulsar4X.Energy.EnergyPricing.SeedBid(game, faction, cargoId),
        };
        return true;
    }

    static bool HasRow(Entity colony, string cargoId)
        => colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy) && policy.Rows.ContainsKey(cargoId);

    static long StockOf(Entity colony, string cargoId)
    {
        var library = colony.GetFactionCargoDefinitions();
        if (library == null || !library.Contains(cargoId))
            return 0;
        var cargo = library.GetAny(cargoId);
        if (cargo == null)
            return 0;
        return MarketBook.Stock(colony, cargo);
    }

    static string Join(string market, List<string> notes)
    {
        string extra = notes.Count == 0 ? "" : string.Join("; ", notes);
        if (string.IsNullOrEmpty(market))
            return extra;
        if (string.IsNullOrEmpty(extra))
            return market;
        return market + "; " + extra;
    }
}
