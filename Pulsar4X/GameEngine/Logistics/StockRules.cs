using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>
/// Per-colony, per-item warehouse rules (<see cref="ColonyStockRulesDB"/>).
/// The industry range (Make = Min, Recycle = IndustryMax) and the market range (Buy = MarketMin, Sell = Max) are fully
/// independent: neither side holds stock back for the other.
/// Min (Make): make up to this much. A production target, not a purchase: it never makes the market bid (that is MarketMin). With the industry seat filled (<see cref="IndustrySeat.HasHead"/>) production is
/// queued toward it each day, counting jobs already queued as supply (a bloc's output and farms stop there too). It is
/// not held back from sale: the market sells above its own Max even when Make is higher.
/// Max (Sell above): sell if above. A sale threshold, not a cap: mines and factories do not stop at it. With the market seat filled (<see cref="MarketSeat.ManagesMarket"/>) the market lists the
/// stock above it for sale (<see cref="RunMarketPlan"/>).
/// On a station both belong to its surface link (<see cref="SurfaceLink"/>): it brings up to Min and sends down what is above Max.
/// </summary>
public static class StockRules
{
    /// <summary>The rule for this item, or null.</summary>
    public static StockRule? Get(Entity colony, string cargoId)
        => colony.TryGetDataBlob<ColonyStockRulesDB>(out var db) && db.Rules.TryGetValue(cargoId, out var rule) ? rule : null;

    /// <summary>Why this rule cannot be set, or null when it can. Both bounds null is a clear and is fine.</summary>
    public static string? Refusal(Entity colony, string? cargoId, long? min, long? max)
    {
        if (!colony.HasDataBlob<ColonyInfoDB>() && !Stations.IsStation(colony))
            return "Stock rules belong to a colony or a station.";
        if (string.IsNullOrEmpty(cargoId))
            return "Cargo id is required.";
        if (min < 0 || max < 0)
            return "Min and max cannot be negative.";
        // Min is the IndustryMin and Max the MarketMax: different ranges, so either may be above the other.
        if (min == null && max == null)
            return null;
        if (Item(colony, cargoId) == null)
            return $"Unknown item '{cargoId}'.";
        return null;
    }

    /// <summary>
    /// Why this range cannot be set, or null when it can. Each range keeps its own order (MarketMin &lt;= MarketMax,
    /// IndustryMin &lt;= IndustryMax); the two ranges are independent. A null bound is unset. All four null is a clear.
    /// </summary>
    public static string? RangeRefusal(Entity colony, string? cargoId, long? marketMin, long? industryMin, long? industryMax, long? marketMax)
    {
        if (!colony.HasDataBlob<ColonyInfoDB>() && !Stations.IsStation(colony))
            return "Stock rules belong to a colony or a station.";
        if (string.IsNullOrEmpty(cargoId))
            return "Cargo id is required.";
        if (marketMin < 0 || industryMin < 0 || industryMax < 0 || marketMax < 0)
            return "Stock bounds cannot be negative.";
        if (marketMin is long mMin && marketMax is long mMax && mMax < mMin)
            return "Market max cannot be below market min.";
        if (industryMin is long iMin && industryMax is long iMax && iMax < iMin)
            return "Industry max cannot be below industry min.";
        if (marketMin == null && industryMin == null && industryMax == null && marketMax == null)
            return null;
        var item = Item(colony, cargoId);
        if (item == null)
            return $"Unknown item '{cargoId}'.";
        if (industryMax != null && !HasIndustryMax(colony, cargoId))
            return $"{item.Name} cannot be recycled, so it cannot have an industry max: only components and installations can.";
        return null;
    }

    /// <summary>True for a component or installation design (what a recycle job can take apart); false for minerals and processed materials.</summary>
    public static bool IsRecyclable(Entity colony, string cargoId) => Recycling.ComponentDesignOf(colony, cargoId) != null;

    /// <summary>
    /// True when the item may have an IndustryMax: a component or installation (recycled above it), a good a refining
    /// recipe sifts (regolith, sifted above it: <see cref="Sifting.QueueAboveIndustryMax"/>), or water (the colony's
    /// water buildings stop at it: <see cref="Pulsar4X.Colonies.WaterSector.Ceiling"/>), waste water (its buffer cap:
    /// <see cref="Pulsar4X.Colonies.WaterSector.WasteCap"/>), or scrap and residue (above it they go to the dump: <see cref="Dumps"/>).
    /// </summary>
    public static bool HasIndustryMax(Entity colony, string cargoId)
        => IsRecyclable(colony, cargoId) || Sifting.Sifts(colony, cargoId) || cargoId == Pulsar4X.Colonies.ColonyNeeds.Good(colony, Pulsar4X.Colonies.ColonyNeeds.WaterId)
           || cargoId == Pulsar4X.Colonies.WaterSector.WasteWaterId || Array.IndexOf(Dumps.DumpedIds, cargoId) >= 0
           || Pulsar4X.Colonies.AirSeparation.Products.Values.Contains(cargoId);

    /// <summary>
    /// True on a colony under <see cref="UsesPlayerStockRules"/> for a good whose IndustryMax was only a storage cap that its
    /// Make now sets (<see cref="PassiveCap"/>): water, waste water, the air separation gases, biosolids (fertiliser), scrap and
    /// residue. Its Recycle slider is hidden and any IndustryMax it still holds is ignored (<see cref="IndustryMax"/>).
    /// A good that is really recycled or sifted (components, installations, regolith) keeps it. NPC colonies: always false.
    /// </summary>
    public static bool LeftoverIndustryMax(Entity colony, string cargoId)
        => UsesPlayerStockRules(colony)
           && (cargoId == Pulsar4X.Colonies.ColonyNeeds.Good(colony, Pulsar4X.Colonies.ColonyNeeds.WaterId)
               || cargoId == Pulsar4X.Colonies.WaterSector.WasteWaterId || cargoId == Pulsar4X.Colonies.Fertiliser.Id
               || Array.IndexOf(Dumps.DumpedIds, cargoId) >= 0 || Pulsar4X.Colonies.AirSeparation.Products.Values.Contains(cargoId))
           && !IsRecyclable(colony, cargoId) && !Sifting.Sifts(colony, cargoId);

    /// <summary>True when the warehouse shows the item's Recycle slider: it may have an IndustryMax (<see cref="HasIndustryMax"/>) that is not a leftover (<see cref="LeftoverIndustryMax"/>).</summary>
    public static bool ShowsIndustryMax(Entity colony, string cargoId)
        => HasIndustryMax(colony, cargoId) && !LeftoverIndustryMax(colony, cargoId);

    /// <summary>The item's IndustryMax as it acts: its rule's, or null when there is none or it is a leftover (<see cref="LeftoverIndustryMax"/>).</summary>
    public static long? IndustryMax(Entity colony, string cargoId)
        => Get(colony, cargoId)?.IndustryMax is long max && !LeftoverIndustryMax(colony, cargoId) ? max : null;

    /// <summary>
    /// Sets the item's IndustryMin (<paramref name="min"/>) and MarketMax (<paramref name="max"/>), keeping its
    /// IndustryMax and MarketMin; both null clears the whole rule. Returns the refusal, or null when done.
    /// </summary>
    public static string? Set(Entity colony, string cargoId, long? min, long? max)
    {
        var refusal = Refusal(colony, cargoId, min, max);
        if (refusal != null)
            return refusal;
        if (min == null && max == null)
        {
            Clear(colony, cargoId);
            return null;
        }
        var old = Get(colony, cargoId);
        return SetRange(colony, cargoId, old?.MarketMin, min, old?.IndustryMax, max);
    }

    /// <summary>Sets (or, with all four bounds null, clears) the item's whole range. Returns the refusal, or null when done.</summary>
    public static string? SetRange(Entity colony, string cargoId, long? marketMin, long? industryMin, long? industryMax, long? marketMax)
    {
        var refusal = RangeRefusal(colony, cargoId, marketMin, industryMin, industryMax, marketMax)
            ?? FillRefusal(colony, cargoId, Math.Max(marketMin ?? 0, industryMin ?? 0));
        if (refusal != null)
            return refusal;
        if (marketMin == null && industryMin == null && industryMax == null && marketMax == null)
        {
            Clear(colony, cargoId);
            return null;
        }
        if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var db))
        {
            db = new ColonyStockRulesDB();
            colony.SetDataBlob(db);
        }
        bool hadMarket = db.Rules.TryGetValue(cargoId, out var old) && (old.Max != null || old.MarketMin != null);
        db.Rules[cargoId] = new StockRule
        {
            CargoId = cargoId, Min = industryMin, Max = marketMax, IndustryMax = industryMax, MarketMin = marketMin,
        };
        KeepWaits(old, db.Rules[cargoId]);
        // With no market bound left, the rule's auto-priced row goes too (the next market pass re-adds one if due).
        if (hadMarket && marketMax == null && marketMin == null)
            WithdrawAutoRow(colony, cargoId);
        return null;
    }

    /// <summary>
    /// Removes the item's rule. Its auto-priced market row and listing are withdrawn, and the jobs
    /// <see cref="QueueTowardMin"/> queued for it are cancelled while not started (<see cref="NotStarted"/>).
    /// A missing rule is fine. Returns the number of jobs cancelled.
    /// </summary>
    public static int Clear(Entity colony, string cargoId)
    {
        if (colony.TryGetDataBlob<ColonyStockRulesDB>(out var db))
            db.Rules.Remove(cargoId);
        WithdrawAutoRow(colony, cargoId);
        return CancelMinJobs(colony, cargoId);
    }

    /// <summary>Drops the item's auto-priced market row and its listing. The player's own priced row stays.</summary>
    static void WithdrawAutoRow(Entity colony, string cargoId)
    {
        if (!colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy)
            || !policy.Rows.TryGetValue(cargoId, out var row) || !row.AutoPriced)
            return;
        policy.Rows.Remove(cargoId);
        MarketBook.RemoveListing(colony, cargoId);
    }

    /// <summary>True for a job with nothing built, spent or consumed yet: cancelling it loses nothing.</summary>
    internal static bool NotStarted(IndustryJob job)
        => job.NumberCompleted == 0
           && job.ProductionPointsLeft >= job.ProductionPointsCost
           && job.ResourcesRequiredRemaining.Values.Sum() >= (job.ResourcesCosts?.Values.Sum() ?? 0)
           && job.EnergyUsed <= 0;

    /// <summary>Cancels this colony's not-started jobs queued for the item's Min rule. Feeder jobs are left: other jobs may count on them.
    /// A started or edited job is left on the line but untagged, so it is no longer the warehouse's: a later Min
    /// posts its own job instead of enlarging leftover work.</summary>
    static int CancelMinJobs(Entity colony, string cargoId)
    {
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            return 0;
        int cancelled = 0;
        foreach (var (lineId, line) in industry.ProductionLines)
        {
            foreach (var job in line.Jobs.Where(j => j.StockRuleCargoId == cargoId).ToList())
            {
                if (NotStarted(job))
                {
                    IndustryTools.CancelExsistingJob(colony, lineId, job.JobID);
                    ShipLogBook.NoteIndustryChange(colony, $"Cancelled {job.Name} x{job.NumberOrdered}: its warehouse minimum was cleared");
                    cancelled++;
                }
                else
                    job.StockRuleCargoId = null;
            }
        }
        return cancelled;
    }

    /// <summary>
    /// The industry head's work for the Min rules: for each item below its Min (stock plus what queued jobs will make),
    /// the gap is added to an existing queued or in-progress job for that item if there is one, otherwise one
    /// new job goes on the fastest line that builds it, with its feeders. Nothing without a seated
    /// industry head. Returns the number of new jobs queued (enlarging an existing job is not a new job).
    /// </summary>
    public static int QueueTowardMin(Entity colony)
    {
        if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var db) || db.Rules.Count == 0
            || !ColonyAutomation.RunsIndustry(colony)
            || !colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)
            || !colony.TryGetDataBlob<CargoStorageDB>(out var storage)
            || Info(colony) is not { } info)
            return 0;
        int queued = 0;
        string foodId = Pulsar4X.Colonies.ColonyNeeds.Good(colony, Pulsar4X.Colonies.ColonyNeeds.FoodId);
        foreach (var rule in db.Rules.Values.OrderBy(r => r.CargoId, StringComparer.Ordinal).ToList())
        {
            if (rule.Min is not long min || min <= 0)
                continue;
            if (rule.CargoId == foodId)
                continue; // farms grow food up to the Make (ColonyNeeds.FarmDays); it is never a job
            if (!info.IndustryDesigns.TryGetValue(rule.CargoId, out var design) || design == null)
                continue; // nothing here builds it
            if (design.ResourceCosts == null || design.ResourceCosts.Values.Sum() == 0)
                continue; // costs nothing (argon propellant): a line cannot build it, and the daily pass would throw
            var item = Item(colony, rule.CargoId);
            if (item == null)
                continue;
            long toMake = min - storage.GetUnitsStoredByDesign(item, false) - IndustryTools.QueuedOutput(colony, design);
            if (toMake <= 0)
                continue;
            // The market goes first on this shortfall (higher min): wait for its bid until it is stale. The wait starts
            // when either side first sees the shortfall, so an item the market cannot list is made after the wait too.
            if (MarketBuysFirst(colony, rule))
            {
                rule.BuySince ??= colony.StarSysDateTime;
                continue;
            }
            long perBatch = IndustryTools.OutputPerItem(design);
            ushort batches = (ushort)Math.Min((toMake + perBatch - 1) / perBatch, ushort.MaxValue);
            // Only enlarge a job already tagged for this rule. A player job, or any other
            // untagged order, stays the player's; the warehouse posts its own Min job.
            var existingMin = IndustryTools.ExistingOpenJob(colony, design.UniqueID);
            if (existingMin != null && existingMin.StockRuleCargoId == rule.CargoId
                && IndustryTools.TryAddToExistingJob(colony, design, batches, "the warehouse minimum", out _))
                continue;
            var job = new IndustryJob(design) { StockRuleCargoId = rule.CargoId };
            job.InitialiseJob(batches, false);
            if (!IndustryTools.SetJobToFastest(industry, job))
                continue;
            queued++;
            ShipLogBook.NoteIndustryQueued(colony, IndustryTools.HeadName(colony), job.NumberOrdered, job.Name, "the warehouse minimum");
            IndustryTools.AutoAddSubJobs(colony, job);
        }
        return queued;
    }

    /// <summary>
    /// The industry head's work for the IndustryMax rules: for each component or installation above its IndustryMax
    /// (counting units already queued for recycling), one recycle job for the surplus goes on a factory line that builds
    /// it (<see cref="Recycling.ComponentJob"/>), tagged with the rule so clearing the rule cancels it while not started.
    /// Raw and refined goods cannot be recycled and are left. Nothing without a seated industry head. Returns the number
    /// of jobs queued.
    /// </summary>
    public static int RecycleAboveIndustryMax(Entity colony)
    {
        if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var db) || db.Rules.Count == 0
            || !ColonyAutomation.RunsIndustry(colony)
            || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return 0;
        int queued = 0;
        foreach (var rule in db.Rules.Values.OrderBy(r => r.CargoId, StringComparer.Ordinal).ToList())
        {
            if (rule.IndustryMax is not long max)
                continue;
            var design = Recycling.ComponentDesignOf(colony, rule.CargoId);
            if (design == null)
                continue; // only components and installations can be taken apart
            long pending = Recycling.JobsOf(colony)
                .Where(p => p.Job.Recycle!.Kind == RecycleKind.Component && p.Job.Recycle.DesignId == rule.CargoId)
                .Sum(p => (long)(p.Job.NumberOrdered - p.Job.NumberCompleted));
            // The ranges are independent: recycling takes the stock down to the IndustryMax even when the market's
            // MarketMin is higher (the market may then buy units back to recycle).
            long surplus = Recycling.Available(colony, storage, design) - pending - max;
            if (surplus <= 0)
                continue;
            // The market goes first on this surplus (lower max): wait for its sale until it is stale (the wait starts
            // when either side first sees the surplus).
            if (MarketSellsFirst(colony, rule))
            {
                rule.SellSince ??= colony.StarSysDateTime;
                continue;
            }
            ushort quantity = (ushort)Math.Min(surplus, ushort.MaxValue);
            var lineId = Recycling.LineFor(colony, design);
            if (lineId == null || Recycling.ComponentRejection(colony, lineId, design.UniqueID, quantity) != null)
                continue;
            var job = Recycling.ComponentJob(colony, design, quantity);
            job.StockRuleCargoId = rule.CargoId;
            IndustryTools.AddJob(colony, lineId, job);
            ShipLogBook.NoteIndustryChange(colony, $"queued {job.Name} x{quantity}: above its warehouse industry max");
            queued++;
        }
        return queued;
    }

    /// <summary>Days an unfilled bid (or unsold offer) the market goes first with is counted before the industry head acts.</summary>
    public const int MarketFallbackDays = 30;

    /// <summary>
    /// Shortfall order: the side with the higher min goes first (a tie goes to industry). True when the market goes
    /// first, its market is managed, and its bid is not yet <see cref="MarketFallbackDays"/> old (or not posted yet).
    /// </summary>
    internal static bool MarketBuysFirst(Entity colony, StockRule rule)
        => BuysFirstByRange(rule)
           && GameEngine.People.MarketSeat.ManagesMarket(colony)
           && !Stale(rule.BuySince, colony.StarSysDateTime);

    /// <summary>
    /// Surplus order: the side with the lower max goes first (a tie goes to recycling). True when the market goes
    /// first, its market is managed, and its offer is not yet <see cref="MarketFallbackDays"/> old (or not posted yet).
    /// </summary>
    internal static bool MarketSellsFirst(Entity colony, StockRule rule)
        => SellsFirstByRange(rule)
           && GameEngine.People.MarketSeat.ManagesMarket(colony)
           && !Stale(rule.SellSince, colony.StarSysDateTime);

    /// <summary>The market's min is above the industry's: on a shortfall the market goes first.</summary>
    static bool BuysFirstByRange(StockRule rule) => rule.MarketMin is long mMin && mMin > (rule.Min ?? 0);

    /// <summary>The market's max is below the industry's: on a surplus the market goes first.</summary>
    static bool SellsFirstByRange(StockRule rule) => rule.Max is long mMax && rule.IndustryMax is long iMax && mMax < iMax;

    static bool Stale(DateTime? since, DateTime now) => since is DateTime at && (now - at).TotalDays >= MarketFallbackDays;

    /// <summary>Component units of the item already queued for recycling on the colony's lines.</summary>
    internal static long PendingRecycle(Entity colony, string cargoId)
    {
        // Same jobs as Recycling.JobsOf, without its per-line array copy and the LINQ iterators: the market pass
        // asks once per policy row.
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            return 0;
        long sum = 0;
        foreach (var line in industry.ProductionLines.Values)
        {
            foreach (var job in line.Jobs)
            {
                if (job.Recycle != null && job.Recycle.Kind == RecycleKind.Component && job.Recycle.DesignId == cargoId)
                    sum += job.NumberOrdered - job.NumberCompleted;
            }
        }
        return sum;
    }

    /// <summary>
    /// Units the market bids up to for this item while the market is managed: its MarketMin, less what the colony's
    /// queued jobs will still make (production in progress counts as supply). 0 otherwise.
    /// </summary>
    internal static long BuyHold(Entity colony, string cargoId, bool managesMarket)
    {
        if (!managesMarket || Get(colony, cargoId)?.MarketMin is not long min)
            return 0;
        long queued = Info(colony) is { } info && info.IndustryDesigns.TryGetValue(cargoId, out var design) && design != null
            ? IndustryTools.QueuedOutput(colony, design) : 0;
        return Math.Max(0, min - queued);
    }

    /// <summary>Records when the managed market's bid and offer for a ruled item started (or clears them when they stop).</summary>
    internal static void NoteMarketActivity(Entity colony, string cargoId, long buyQuantity, long sellQuantity, DateTime now)
    {
        var rule = Get(colony, cargoId);
        if (rule == null)
            return;
        rule.BuySince = buyQuantity > 0 ? rule.BuySince ?? now : null;
        rule.SellSince = sellQuantity > 0 ? rule.SellSince ?? now : null;
    }

    /// <summary>The market has stopped managing: no bid or offer is running for any rule.</summary>
    internal static void ClearMarketActivity(Entity colony)
    {
        if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var db))
            return;
        foreach (var rule in db.Rules.Values)
            rule.BuySince = rule.SellSince = null;
    }

    /// <summary>
    /// Units of the item the rule keeps from sale: its Max (Sell) when the market manages sales. The Min (Make) is the
    /// industry's target only and is not held back: the ranges are independent.
    /// </summary>
    internal static long SellHold(Entity colony, string cargoId, long hold, bool managesMarket)
    {
        var rule = Get(colony, cargoId);
        if (rule == null)
            return hold;
        if (managesMarket && rule.Max is long max)
            hold = Math.Max(hold, max);
        return hold;
    }

    /// <summary>True for an administrator rule with no Sell under <see cref="UsesPlayerStockRules"/>: its automatic market row only buys.</summary>
    internal static bool AdminSellsNothing(Entity colony, MarketPolicyRow row, string cargoId)
        => row.AutoPriced && Get(colony, cargoId) is { AdminSet: true, Max: null } && UsesPlayerStockRules(colony);

    /// <summary>
    /// With the market managed, an item with a Max or a MarketMin and no market row gets an auto-priced row (the good's
    /// seed ask), so its surplus is listed. A MarketMin gives the market's own row the seed bid if it has none; the market
    /// then bids up to the MarketMin (<see cref="BuyHold"/>). The player's own priced rows keep their prices.
    /// </summary>
    internal static void AddSellRows(Entity colony, ColonyMarketPolicyDB policy)
    {
        if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var db) || Info(colony) is not { } info)
            return;
        var game = colony.Manager?.Game;
        foreach (var rule in db.Rules.Values)
        {
            if (!policy.Rows.TryGetValue(rule.CargoId, out var row))
            {
                if (rule.Max == null && rule.MarketMin == null)
                    continue;
                row = new MarketPolicyRow
                {
                    CargoId = rule.CargoId,
                    // A warehouse-held part is priced from its build cost (the goods-only seed ask is 0 for a design).
                    // Scrap and residue start at the melt value of the colony's own pile (industry-water slice 3).
                    Ask = ScrapRecycling.SeedAsk(colony, info, rule.CargoId),
                    AutoPriced = true,
                };
                policy.Rows[rule.CargoId] = row;
            }
            // An auto-priced row left at ask 0 (a part row from before parts had a price) gets its build-cost ask.
            if (row.AutoPriced && row.Ask <= 0)
                row.Ask = Pulsar4X.Energy.EnergyPricing.SeedAsk(game, info, rule.CargoId);
            if (row.AutoPriced && rule.MarketMin != null)
            {
                // The player's warehouse bid is a ceiling and a same-body buy pays the seller's ask, so it starts at the
                // best ask the colony can reach (else the full seed ask) and follows it. An NPC colony keeps the seed bid
                // (SeedBidShare of the ask): its holds are raised by NpcGeoPlan.EscalateHoldBid, and its tests pin that.
                if (IsPlayerColony(colony))
                    row.Bid = ShortageBid(game, colony, info, rule);
                else
                {
                    if (row.Bid <= 0)
                        row.Bid = Pulsar4X.Energy.EnergyPricing.SeedBid(game, info, rule.CargoId);
                    // An NPC colony still short of its MarketMin after a sustained buy raises its bid above the seed
                    // ask, up to the full shortage premium, so the shortage can charter a supplier by itself.
                    decimal sustained = SustainedNpcBid(game, colony, info, rule, colony.StarSysDateTime);
                    if (sustained > row.Bid)
                        row.Bid = sustained;
                }
            }
        }
    }

    /// <summary>
    /// What a warehouse MarketMin bid opens at: the lowest sell ask this colony can trade with on its own body (it fills at
    /// once), else the lowest in its star system (a hauler would fetch it), else the full seed ask when nobody sells.
    /// A same-body fill pays the seller's ask, so a bid at the ask costs no more than a lower one that would never fill.
    /// </summary>
    internal static decimal OpeningBid(Game? game, Entity colony, FactionInfoDB info, string cargoId)
    {
        if (game != null)
        {
            decimal ask = Pulsar4X.Factions.FactionSpawner.LowestAskOnBody(game, colony, cargoId);
            if (ask <= 0 && colony.Manager is { } manager)
            {
                foreach (var seller in manager.GetAllEntitiesWithDataBlob<LogiBaseDB>())
                {
                    if (seller.Id == colony.Id || !FactionStanceRules.CanTrade(game, colony.FactionOwnerID, seller.FactionOwnerID))
                        continue;
                    if (MarketBook.TryGet(seller, cargoId, out var sell) && !sell.Relocation && sell.SellQuantity > 0 && sell.Ask > 0
                        && (ask <= 0 || sell.Ask < ask))
                        ask = sell.Ask;
                }
            }
            if (ask > 0)
                return ask;
        }
        return Pulsar4X.Energy.EnergyPricing.SeedAsk(game, info, cargoId);
    }

    /// <summary>Most a shortage raises an auto-priced bid: this many times the opening bid (player) or seed ask (NPC).</summary>
    public const double ShortageBidCap = 3;

    /// <summary>Days of an NPC colony's unfilled warehouse buy after which its bid starts rising above the seed ask.</summary>
    public const double NpcBidRiseAfterDays = 30;

    /// <summary>Days of rise from the seed ask to <see cref="ShortageBidCap"/> times it.</summary>
    public const double NpcBidRiseDays = 90;

    /// <summary>
    /// The player's auto-priced warehouse bid: <see cref="OpeningBid"/> while stock is at the MarketMin, rising
    /// linearly as stock falls toward zero, up to <see cref="ShortageBidCap"/> times the opening bid when empty.
    /// </summary>
    internal static decimal ShortageBid(Game? game, Entity colony, FactionInfoDB info, StockRule rule)
    {
        decimal opening = OpeningBid(game, colony, info, rule.CargoId);
        if (rule.MarketMin is not long min || min <= 0 || opening <= 0)
            return opening;
        var item = Item(colony, rule.CargoId);
        long stock = item != null && colony.TryGetDataBlob<CargoStorageDB>(out var storage) ? storage.GetUnitsStored(item, false) : 0;
        if (stock >= min)
            return opening;
        double missing = 1 - Math.Max(0, stock) / (double)min;
        return Math.Round(opening * (decimal)(1 + (ShortageBidCap - 1) * missing), 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// An NPC colony's warehouse bid once its buy has gone unfilled for a while: the seed ask after
    /// <see cref="NpcBidRiseAfterDays"/> days of buying, rising linearly to <see cref="ShortageBidCap"/> times the seed
    /// ask over the next <see cref="NpcBidRiseDays"/>. 0 when the colony is not short or has not been buying that long.
    /// </summary>
    internal static decimal SustainedNpcBid(Game? game, Entity colony, FactionInfoDB info, StockRule rule, DateTime now)
    {
        if (rule.MarketMin is not long min || min <= 0 || rule.BuySince is not DateTime since)
            return 0;
        double days = (now - since).TotalDays - NpcBidRiseAfterDays;
        if (days < 0)
            return 0;
        var item = Item(colony, rule.CargoId);
        long stock = item != null && colony.TryGetDataBlob<CargoStorageDB>(out var storage) ? storage.GetUnitsStored(item, false) : 0;
        if (stock >= min)
            return 0;
        decimal seedAsk = Pulsar4X.Energy.EnergyPricing.SeedAsk(game, info, rule.CargoId);
        if (seedAsk <= 0)
            return 0;
        double factor = 1 + (ShortageBidCap - 1) * Math.Min(1, days / NpcBidRiseDays);
        return Math.Round(seedAsk * (decimal)factor, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Writes an administrator rule straight into the colony's rules (no player checks): used for the NPC starter rules
    /// and by the warehouse admin. Null bounds are unset; all four null removes the rule.
    /// </summary>
    internal static void WriteAdminRule(Entity colony, string cargoId, long? marketMin, long? industryMin, long? industryMax, long? marketMax)
    {
        if (marketMin == null && industryMin == null && industryMax == null && marketMax == null)
        {
            Clear(colony, cargoId);
            return;
        }
        if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var db))
            colony.SetDataBlob(db = new ColonyStockRulesDB());
        db.Rules.TryGetValue(cargoId, out var old);
        var rule = new StockRule
        {
            CargoId = cargoId, Min = industryMin, Max = marketMax, IndustryMax = industryMax, MarketMin = marketMin, AdminSet = true,
        };
        KeepWaits(old, rule);
        db.Rules[cargoId] = rule;
    }

    /// <summary>
    /// A running wait carries over only while the market bounds and which side goes first are unchanged; any other
    /// edit restarts it, so a retuned rule gets its full 30 days.
    /// </summary>
    static void KeepWaits(StockRule? old, StockRule rule)
    {
        if (old == null || old.MarketMin != rule.MarketMin || old.Max != rule.Max)
            return;
        if (BuysFirstByRange(old) == BuysFirstByRange(rule))
            rule.BuySince = old.BuySince;
        if (SellsFirstByRange(old) == SellsFirstByRange(rule))
            rule.SellSince = old.SellSince;
    }

    /// <summary>
    /// The largest min (IndustryMin or MarketMin, units) this item's rule may have without the buys and makes the
    /// warehouse rules ask for overfilling its store type: what is stored now (every item, ruled or not), plus for
    /// each other rule of that store type its gap max(IndustryMin, MarketMin) - stock, must fit the store's
    /// MaxVolume. Never below the current stock (a min at or under stock adds nothing). Null = unlimited (an item
    /// with no volume, or one the faction does not know).
    /// </summary>
    public static long? MaxAllowedMin(Entity colony, string cargoId)
    {
        var item = Item(colony, cargoId);
        if (item == null || item.VolumePerUnit <= 0 || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return null;
        double budget = FreeAfterRules(colony, storage, item.CargoTypeID, cargoId);
        long stock = storage.GetUnitsStoredByDesign(item, false);
        return stock + Math.Max(0, (long)Math.Floor(budget / item.VolumePerUnit + 1e-9));
    }

    /// <summary>
    /// Why a rule asking for this min would overfill the warehouse, or null. Lowering (or keeping) a rule's min is
    /// always allowed, even in a store that is already over.
    /// </summary>
    internal static string? FillRefusal(Entity colony, string cargoId, long newMin)
    {
        var old = Get(colony, cargoId);
        long oldMin = old == null ? 0 : Math.Max(old.MarketMin ?? 0, old.Min ?? 0);
        if (newMin <= oldMin || MaxAllowedMin(colony, cargoId) is not long cap || newMin <= cap)
            return null;
        var item = Item(colony, cargoId)!;
        return $"Not enough {item.CargoTypeID} storage for {item.Name}: a min of {newMin:N0} would overfill it. At most {cap:N0}.";
    }

    /// <summary>Volume left in the store type after what is stored now and the other rules' gaps to their mins.</summary>
    static double FreeAfterRules(Entity colony, CargoStorageDB storage, string typeId, string exceptCargoId)
    {
        if (!storage.TypeStores.TryGetValue(typeId, out var store))
            return 0;
        double budget = store.FreeVolume;
        if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var db))
            return budget;
        foreach (var rule in db.Rules.Values)
        {
            if (rule.CargoId == exceptCargoId || Item(colony, rule.CargoId) is not { } item
                || item.CargoTypeID != typeId || item.VolumePerUnit <= 0)
                continue;
            long gap = Math.Max(rule.Min ?? 0, rule.MarketMin ?? 0) - storage.GetUnitsStoredByDesign(item, false);
            if (gap > 0)
                budget -= gap * item.VolumePerUnit;
        }
        return budget;
    }

    /// <summary>True when the colony administrator manages the warehouse: the colony's setting, else on for NPCs, off for the player.</summary>
    public static bool AdminManagesWarehouse(Entity colony)
        => colony.TryGetDataBlob<ColonyStockRulesDB>(out var db) && db.AdminManages is bool set ? set : !IsPlayerColony(colony);

    /// <summary>Turns the warehouse admin on or off for the colony. Turning it on runs it at once under <see cref="UsesPlayerStockRules"/>, else on the next pass. Null on success.</summary>
    public static string? SetAdminManagesWarehouse(Entity colony, bool enabled)
    {
        if (!colony.HasDataBlob<ColonyInfoDB>())
            return "The warehouse administrator belongs to a colony.";
        if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var db))
            colony.SetDataBlob(db = new ColonyStockRulesDB());
        bool starting = enabled && db.AdminManages != true;
        if (starting)
            db.LastAdminPass = null;
        db.AdminManages = enabled;
        // The player's administrator picks its targets at once, so they show while the game is paused.
        if (starting && UsesPlayerStockRules(colony))
            ManageWarehousePlan.Run(colony, colony.StarSysDateTime, force: true);
        return null;
    }

    /// <summary>
    /// The one gate for the stock rule improvements (docs/plans/stock-rules-qol.md): the wider warehouse administrator and
    /// passive producers that stop at Make. Player colonies only for now; widen it here.
    /// </summary>
    public static bool UsesPlayerStockRules(Entity colony)
        => colony.HasDataBlob<ColonyInfoDB>() && IsPlayerColony(colony);

    /// <summary>Where a passive producer of the item stops: its Make, on a colony under <see cref="UsesPlayerStockRules"/>. Null = no Make, today's behaviour.</summary>
    public static long? PassiveCap(Entity colony, string cargoId)
    {
        if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var db) || !db.Rules.TryGetValue(cargoId, out var rule) || rule.Min is not long make)
            return null;
        return UsesPlayerStockRules(colony) ? make : null;
    }

    /// <summary>True for a colony of the local human player (false for every colony when no player is set).</summary>
    public static bool IsPlayerColony(Entity colony)
        => colony.Manager?.Game is { } game && game.LocalHumanFactionId >= 0 && colony.FactionOwnerID == game.LocalHumanFactionId;

    /// <summary>The faction's cargo good or industry design for this id, or null.</summary>
    internal static ICargoable? Item(Entity colony, string cargoId)
    {
        var info = Info(colony);
        if (info == null)
            return null;
        if (info.Data.CargoGoods.Contains(cargoId) && info.Data.CargoGoods.GetAny(cargoId) is { } good)
            return good;
        if (info.IndustryDesigns.TryGetValue(cargoId, out var design) && design is ICargoable buildable)
            return buildable;
        return null;
    }

    static FactionInfoDB? Info(Entity colony)
    {
        if (colony.Manager?.Game is not { } game || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction))
            return null;
        return faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info : null;
    }
}
