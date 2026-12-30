using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;

namespace Pulsar4X.Logistics;

/// <summary>
/// One pass of <see cref="GoalType.RunMarket"/>. Returns listing and industry actions.
/// Does not write the book and does not enqueue jobs. Migration is not a market: <see cref="MigrationBook"/>
/// runs from the daily workforce pass and needs no Logistics Office.
/// </summary>
public class RunMarketPlan : IGoalPlanner
{
    public GoalType Type => GoalType.RunMarket;

    public PlanResult Plan(Entity managedEntity, Goal goal, DateTime atDateTime)
    {
        using var roleScope = Pulsar4X.Modding.CoreRoles.BeginLookupScope();
        // Quality is 1.0 in this plan, including with no administrator. Listings use the policy numbers.
        _ = ColonyAdministrator.Quality(managedEntity);

        if (!managedEntity.TryGetDataBlob<LogiBaseDB>(out var book))
            return PlanResult.Continue(new List<EntityAction>(), "no logistics office");

        // Auto-pricing and the warehouse Max sale need a managed market (a seated market head, or an NPC's).
        bool managed = GameEngine.People.MarketSeat.ManagesMarket(managedEntity);
        if (!managed)
            StockRules.ClearMarketActivity(managedEntity);
        if (managed && managedEntity.TryGetDataBlob<ColonyStockRulesDB>(out var ruleBook) && ruleBook.Rules.Count > 0)
        {
            // The industry head's share first, whichever of the two passes the scheduler runs first today: jobs and
            // recycling queued here are counted below (queued output as supply, pending recycling as leaving), so a
            // tie is never both made and bought, or both recycled and sold. Both are idempotent, so the daily
            // industry pass queues nothing twice.
            StockRules.QueueTowardMin(managedEntity);
            StockRules.RecycleAboveIndustryMax(managedEntity);
            if (!managedEntity.TryGetDataBlob<ColonyMarketPolicyDB>(out var rulePolicy))
            {
                rulePolicy = new ColonyMarketPolicyDB();
                managedEntity.SetDataBlob(rulePolicy);
            }
            StockRules.AddSellRows(managedEntity, rulePolicy);
        }

        if (!managedEntity.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy) || policy.Rows.Count == 0)
            return PlanResult.Continue(new List<EntityAction>());

        // Without one, rows the market priced by itself are withdrawn; the player's own prices stay.
        if (!managed)
        {
            foreach (var key in policy.Rows.Where(pair => pair.Value.AutoPriced).Select(pair => pair.Key).ToList())
            {
                policy.Rows.Remove(key);
                MarketBook.RemoveListing(managedEntity, key);
            }
            if (policy.Rows.Count == 0)
                return PlanResult.Continue(new List<EntityAction>());
        }

        var info = FactionOf(managedEntity);

        // NPCs raise a still-short warehouse or construction hold to the listed ask before this pass fills.
        if (managedEntity.Manager?.Game is { } holdGame)
            NpcGeoPlan.TickHoldsForColony(holdGame, managedEntity);

        // Multi-faction phase 4: a shortfall at a bid first pulls from same-body sell listings (instant, fee 0),
        // so the stock read below already counts it and only the rest is listed as a buy.
        var wants = new List<(string, long, decimal, bool)>();
        foreach (var (key, row) in policy.Rows)
        {
            string cargoId = string.IsNullOrEmpty(row.CargoId) ? key : row.CargoId;
            if (string.IsNullOrEmpty(cargoId) || row.Bid <= 0)
                continue;
            long wantHold = Math.Max(Math.Max(PolicyReserve(managedEntity, row, cargoId), BuyNeeded(managedEntity, cargoId, Needed(managedEntity, cargoId), managed)), StockRules.BuyHold(managedEntity, cargoId, managed));
            // A row with use reorders below its reorder point, back up to the hold in a minimum lot (BlocDemand).
            long short_ = BlocDemand.ReorderUnits(row, wantHold, StockOf(managedEntity, info, cargoId), row.Bid);
            if (short_ > 0)
                wants.Add((cargoId, short_, row.Bid, row.IsDemand()));
        }
        BlocDemand.ClearSameBody(managedEntity, wants);
        // A refill back at Min clears the shortage flag at once, so the next bid is the normal one.
        foreach (var (key, row) in policy.Rows)
        {
            if (row.IsDemand() && row.ShortSince != null)
                BlocDemand.NoteShortage(row, StockOf(managedEntity, info, string.IsNullOrEmpty(row.CargoId) ? key : row.CargoId), atDateTime);
        }

        var ranked = new List<RowWork>();
        foreach (var (key, row) in policy.Rows)
        {
            string cargoId = string.IsNullOrEmpty(row.CargoId) ? key : row.CargoId;
            if (string.IsNullOrEmpty(cargoId))
                continue;

            long stock = StockOf(managedEntity, info, cargoId);
            long needed = Needed(managedEntity, cargoId);
            long queued = AlreadyQueued(managedEntity, cargoId);
            // Warehouse MarketMin: the managed market bids up to it. Policy Min is the row's own reserve
            // (player-priced rows and demand rows). Industry Make lives on the stock rule, not here, and
            // SellHold does not hold it back from sale.
            long hold = Math.Max(Math.Max(PolicyReserve(managedEntity, row, cargoId), needed), StockRules.BuyHold(managedEntity, cargoId, managed));
            // Warehouse rules: Max is sold above when the market is managed. Min (Make) is the industry's and is not held back.
            long sellHold = StockRules.SellHold(managedEntity, cargoId, hold, managed);
            // The bid stops at the player's MarketMin, not the food and water runway (the sale still keeps the runway back).
            long buyHold = Math.Max(Math.Max(PolicyReserve(managedEntity, row, cargoId), BuyNeeded(managedEntity, cargoId, needed, managed)), StockRules.BuyHold(managedEntity, cargoId, managed));
            ranked.Add(new RowWork
            {
                Row = row,
                CargoId = cargoId,
                Stock = stock,
                Queued = queued,
                Hold = buyHold,
                SellHold = sellHold,
                Deficit = buyHold - stock,
                Surplus = Math.Max(0, stock - sellHold),
                Tier = SlotTier(managedEntity, row, cargoId),
                Holder = MarketBook.TryGet(managedEntity, cargoId, out var standing) && !standing.Relocation,
            });
        }
        foreach (var item in ranked)
        {
            (item.Score, item.Row.SlotScore) = MarketRotation.Score(managedEntity, item.Row, item.CargoId, item.Value,
                item.Tier, item.Holder, atDateTime);
        }

        // Slots go by tier (rows with set prices, then warehouse-ruled rows, then automatic pile rows), then by the
        // rotation score (MarketRotation): trade value weighted by fills, admin goals, waiting time and holding.
        ranked.Sort(static (a, b) =>
        {
            int byTier = a.Tier.CompareTo(b.Tier);
            if (byTier != 0)
                return byTier;
            int byScore = b.Score.CompareTo(a.Score);
            if (byScore != 0)
                return byScore;
            int byHolder = b.Holder.CompareTo(a.Holder);
            if (byHolder != 0)
                return byHolder;
            return string.CompareOrdinal(a.CargoId, b.CargoId);
        });

        // Listings no row here owns (none in practice) keep their slots; relocations never take one.
        int capacity = book.Capacity < 0 ? 0 : book.Capacity;
        int free = capacity - book.Listings.Count(pair => !pair.Value.Relocation && !policy.Rows.ContainsKey(pair.Key));
        var actions = new List<EntityAction>();
        var notes = new List<string>();
        RowWork? lastSeated = null;
        bool npcEconomy = managedEntity.Manager?.Game is { } econGame
            && FactionSpending.IsNpcEconomy(econGame, managedEntity.FactionOwnerID);
        decimal remainingSpare = BlocDemand.SpareFunds(managedEntity);

        foreach (var item in ranked)
        {
            item.Row.NoSlot = false;
            // Nothing is ever offered at an ask of 0 or less (an older save's leftover row would give it away).
            long sellQuantity = item.Row.Ask <= 0 || StockRules.AdminSellsNothing(managedEntity, item.Row, item.CargoId) ? 0
                : Math.Max(0, item.Stock - item.SellHold - StockRules.PendingRecycle(managedEntity, item.CargoId));
            long buyQuantity = BuyQuantityOf(managedEntity, item, npcEconomy, ref remainingSpare);
            // A bid at 0 never trades, so a row with only that has nothing to buy either.
            bool empty = sellQuantity == 0 && (buyQuantity == 0 || item.Row.Bid <= 0);
            if (!empty && free <= 0)
            {
                // Past capacity: its old listing goes so the book matches the ranking. An automatic pile row that held
                // a listing is evicted outright (row and listing) to make room for the higher tiers, and logged.
                item.Row.NoSlot = true;
                item.Row.NoSlotSince ??= atDateTime;
                item.Row.ListedSince = null;
                string by = lastSeated == null ? "" : $" for {NameOf(info, lastSeated.CargoId)} ({lastSeated.Row.SlotScore})";
                if (item.Holder && item.Tier == 2)
                {
                    policy.Rows.Remove(item.CargoId);
                    ShipLogBook.NoteMarketChange(managedEntity,
                        $"dropped the automatic {NameOf(info, item.CargoId)} listing ({item.Row.SlotScore}) to free a slot{by}");
                }
                else if (item.Holder)
                    ShipLogBook.NoteMarketChange(managedEntity, $"{NameOf(info, item.CargoId)} ({item.Row.SlotScore}) lost its slot{by}");
                RemoveOwnListing(managedEntity, item.CargoId);
                notes.Add($"{item.CargoId} skipped for capacity");
                continue;
            }

            // Phase 7a: farms grow food on their own (ColonyNeeds.FarmDays); no food jobs.
            bool needsJob = item.CargoId != Pulsar4X.Colonies.ColonyNeeds.Good(managedEntity, Pulsar4X.Colonies.ColonyNeeds.FoodId) && item.Row.AutoProduce && item.Queued < item.Row.Max && item.Stock < item.Row.Max - item.Queued;
            if (needsJob)
            {
                if (TryFindLine(managedEntity, info, item.CargoId, out var lineId))
                {
                    long gap = item.Row.Max - item.Stock - item.Queued;
                    ushort count = (ushort)Math.Min(gap, ushort.MaxValue);
                    var job = new IndustryJob(info!, item.CargoId);
                    job.InitialiseJob(count, false);
                    var order = IndustryOrder2.CreateNewJobOrder(managedEntity.FactionOwnerID, managedEntity, lineId, job);
                    order.AutoAddSubJobs = false;
                    order.ActionOnDate = managedEntity.StarSysDateTime;
                    actions.Add(order);
                }
                else
                {
                    notes.Add($"{item.CargoId} has no production line");
                }
            }

            StockRules.NoteMarketActivity(managedEntity, item.CargoId, buyQuantity, sellQuantity, atDateTime);
            if (empty)
            {
                // Nothing to buy or sell: no listing, so the slot is free for a row that trades.
                RemoveOwnListing(managedEntity, item.CargoId);
                item.Row.ListedSince = null;
                item.Row.NoSlotSince = null;
                continue;
            }
            free--;
            if (!item.Holder || item.Row.ListedSince == null)
                item.Row.ListedSince = atDateTime;
            item.Row.NoSlotSince = null;
            lastSeated = item;
            var desired = new MarketListing
            {
                CargoId = item.CargoId,
                // Units already queued for recycling are leaving: they are not offered as well.
                SellQuantity = sellQuantity,
                Ask = item.Row.Ask,
                BuyQuantity = buyQuantity,
                Bid = item.Row.Bid,
                Reserve = item.Row.Min,
            };
            if (!ListingMatches(managedEntity, desired))
                actions.Add(PostMarketListingAction.Create(managedEntity, desired));
        }

        return PlanResult.Continue(actions, notes.Count == 0 ? "" : string.Join("; ", notes));
    }

    /// <summary>
    /// Shortage to the hold. A bid with a max above the stock does not buy that surplus.
    /// </summary>
    static long BuyQuantityOf(Entity colony, RowWork item, bool npcEconomy, ref decimal remainingSpare)
    {
        // A row with use bids only below its reorder point, in the reorder lot (BlocDemand.ReorderUnits): the same
        // quantity the same-body pass asks for. Rows without use bid any shortfall.
        long want = BlocDemand.ReorderUnits(item.Row, item.Hold, item.Stock, item.Row.Bid);
        // Any NPC economy (blocs and chartered companies) and any demand row only bids with funds above the reserve,
        // and shares its remaining spare budget across all open listings in this pass.
        if (want > 0 && (item.Row.IsDemand() || npcEconomy))
        {
            if (item.Row.Bid > 0)
            {
                long afford = remainingSpare <= 0 ? 0 : (long)Math.Floor(remainingSpare / item.Row.Bid);
                want = Math.Min(want, afford);
                if (want > 0)
                    remainingSpare = Math.Max(0m, remainingSpare - want * item.Row.Bid);
            }
            else
            {
                want = Math.Min(want, BlocDemand.Affordable(colony, item.Row.Bid));
            }
        }
        return want;
    }

    /// <summary>0: a row with prices set by hand or a blueprint (not auto-priced); 1: warehouse-ruled; 2: automatic pile row.</summary>
    internal static int SlotTier(Entity colony, MarketPolicyRow row, string cargoId)
        => !row.AutoPriced ? 0 : StockRules.Get(colony, cargoId) != null ? 1 : 2;

    /// <summary>Trade value of a row: the larger of its shortfall at the bid and its surplus at the ask.</summary>
    internal static decimal TradeValue(long deficit, long surplus, decimal bid, decimal ask)
        => Math.Max(Math.Max(0, deficit) * Math.Max(0, bid), surplus * Math.Max(0, ask));

    static string NameOf(FactionInfoDB? info, string cargoId)
        => info?.Data.CargoGoods.Contains(cargoId) == true && info.Data.CargoGoods.GetAny(cargoId) is { } good ? good.Name
            : info != null && info.IndustryDesigns.TryGetValue(cargoId, out var design) && design != null ? design.Name : cargoId;

    /// <summary>Drops the colony's ordinary listing for the item (a relocation listing stays).</summary>
    static void RemoveOwnListing(Entity colony, string cargoId)
    {
        if (MarketBook.TryGet(colony, cargoId, out var existing) && !existing.Relocation)
            MarketBook.RemoveListing(colony, cargoId);
    }

    static bool ListingMatches(Entity colony, MarketListing desired)
    {
        if (!MarketBook.TryGet(colony, desired.CargoId, out var existing))
            return false;
        return existing.SellQuantity == desired.SellQuantity
            && existing.Ask == desired.Ask
            && existing.BuyQuantity == desired.BuyQuantity
            && existing.Bid == desired.Bid
            && existing.Reserve == desired.Reserve;
    }

    static bool TryFindLine(Entity colony, FactionInfoDB? info, string cargoId, out string lineId)
    {
        lineId = "";
        if (info == null || !info.IndustryDesigns.TryGetValue(cargoId, out var design))
            return false;
        if (string.IsNullOrEmpty(design.IndustryTypeID))
            return false;
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            return false;

        foreach (var (id, line) in industry.ProductionLines.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (IndustryTools.LineAccepts(line, design))
            {
                lineId = id;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The policy row's own reserve. A chartered company's hold bid copies its warehouse MarketMin into the row's Min
    /// (<see cref="Pulsar4X.Factions.NpcGeoPlan"/>), so for plant fuel on an admin-managed NPC colony a Min above the
    /// plants' current runway is that stale copy (saves from before the runway followed real burn) and is not held.
    /// </summary>
    static long PolicyReserve(Entity colony, MarketPolicyRow row, string cargoId)
    {
        if (row.Min <= 0 || StockRules.IsPlayerColony(colony) || !StockRules.AdminManagesWarehouse(colony))
            return row.Min;
        if (StockRules.Get(colony, cargoId) is not { AdminSet: true })
            return row.Min;
        long runway = Pulsar4X.Energy.ColonyPowerProcessor.FuelReserveUnits(colony, cargoId);
        return runway > 0 && row.Min > runway ? runway : row.Min;
    }

    internal static long Needed(Entity colony, string cargoId)
    {
        // Power plant fuel is held back for the plants' runway, and bid for when short.
        long sum = Pulsar4X.Energy.ColonyPowerProcessor.FuelReserveUnits(colony, cargoId);
        // Multi-faction phase 7a: an off-world colony holds its food and water runway too.
        sum += Pulsar4X.Colonies.ColonyNeeds.HoldUnits(colony, cargoId);
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            return sum;
        // Every item still to build, not only the current one: the feeders are sized the same way
        // (IndustryTools.RemainingResourceDemand), so their output is not sold before the job uses it.
        foreach (var line in industry.ProductionLines.Values)
        {
            foreach (var job in line.Jobs)
            {
                sum += IndustryTools.RemainingResourceDemand(job, cargoId);
            }
        }
        return sum;
    }

    /// <summary>
    /// The part of <see cref="Needed"/> the market bids for. A managed market with the player's own warehouse MarketMin
    /// for the item leaves out the food and water runway (<see cref="Pulsar4X.Colonies.ColonyNeeds.HoldUnits"/>): the
    /// MarketMin is the player's buy limit, as a demand row's Min governs the runway (ADA-494).
    /// </summary>
    static long BuyNeeded(Entity colony, string cargoId, long needed, bool managed)
        => managed && StockRules.Get(colony, cargoId) is { AdminSet: false, MarketMin: not null }
            ? needed - Pulsar4X.Colonies.ColonyNeeds.HoldUnits(colony, cargoId)
            : needed;

    static long AlreadyQueued(Entity colony, string cargoId)
    {
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            return 0;
        long sum = 0;
        foreach (var line in industry.ProductionLines.Values)
        {
            foreach (var job in line.Jobs)
            {
                if (job.ItemGuid == cargoId)
                    sum += job.NumberOrdered - job.NumberCompleted;
            }
        }
        return sum;
    }

    static long StockOf(Entity colony, FactionInfoDB? info, string cargoId)
    {
        if (info == null || !info.Data.CargoGoods.Contains(cargoId))
            return 0;
        var cargo = info.Data.CargoGoods.GetAny(cargoId);
        if (cargo == null)
            return 0;
        return MarketBook.Stock(colony, cargo);
    }

    static FactionInfoDB? FactionOf(Entity colony)
    {
        if (colony.Manager is not { Game: { } game })
            return null;
        if (!game.Factions.TryGetValue(colony.FactionOwnerID, out var faction))
            return null;
        return faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info : null;
    }

    sealed class RowWork
    {
        public MarketPolicyRow Row = null!;
        public string CargoId = "";
        public long Stock;
        public long Queued;
        public long Hold;
        public long SellHold;
        public long Deficit;
        public long Surplus;
        public int Tier;
        public bool Holder;
        public double Score;
        public decimal Value => TradeValue(Deficit, Surplus, Row.Bid, Row.Ask);
    }
}
