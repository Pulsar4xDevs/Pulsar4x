using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>
/// The warehouse administrator under <see cref="StockRules.UsesPlayerStockRules"/> (docs/plans/stock-rules-qol.md). It looks at
/// every good the colony holds, makes or uses. Buy is set only for real needs: the people's food, water and goods, plant fuel,
/// demand rows and queued job inputs the colony cannot make. Every good the colony can make gets a Make sized from its use and
/// output. The free room of each store is shared fairly, needs first. <see cref="Recommend"/> changes nothing.
/// </summary>
public static class WarehouseAdmin
{
    /// <summary>Days of a line's output an industry-made good is kept up to when nothing says how fast it is used.</summary>
    public const int IndustryBufferDays = 7;

    /// <summary>Days of waste water kept when no treatment plant stands.</summary>
    public const int WasteDays = 5;

    /// <summary>
    /// Most of the room waste water has in the fluid tanks (what it holds plus its free room) the administrator lets it fill:
    /// under the storage warning's <see cref="ColonyStorageWarning.RearmFill"/> (0.75), so it never reaches the early warning
    /// (0.85) or the full one (0.99), and a warning posted before the cap took hold is cleared once it settles.
    /// </summary>
    public const double WasteFillShare = 0.70;

    /// <summary>
    /// Days of waste water output the administrator's waste water Make never goes under: a day's waste water is stored
    /// before the plants treat it, so a cap under one day's output throws water away. Two days leave room for growth.
    /// </summary>
    public const int WasteMinDays = 2;

    /// <summary>The administrator's bounds for one good.</summary>
    public readonly record struct Recommendation(long? MarketMin, long? IndustryMin, long? IndustryMax, long? MarketMax)
    {
        public bool Any => MarketMin != null || IndustryMin != null || IndustryMax != null || MarketMax != null;
    }

    sealed class Want
    {
        public string Id = "";
        public ICargoable Item = null!;
        public long Stock;
        public long Buy;
        public long Make;
        public long? IndustryMax;
        public long? Sell;
        public bool PlayerSet;
        public long PlayerGap;
    }

    /// <summary>
    /// What the administrator would set for each good, whether or not it manages the warehouse now. A player-set good's
    /// recommendation is what <see cref="Reset"/> would apply. Changes nothing.
    /// </summary>
    public static Dictionary<string, Recommendation> Recommend(Entity colony)
    {
        var result = new Dictionary<string, Recommendation>(StringComparer.Ordinal);
        if (!StockRules.UsesPlayerStockRules(colony) || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return result;
        using var scope = Pulsar4X.Modding.CoreRoles.BeginLookupScope();
        var wants = Wants(colony, storage);
        foreach (var group in wants.GroupBy(w => w.Item.CargoTypeID ?? ""))
        {
            var list = group.OrderBy(w => w.Id, StringComparer.Ordinal).ToList();
            var admin = list.Where(w => !w.PlayerSet).ToList();
            var players = list.Where(w => w.PlayerSet).ToList();
            double free = storage.TypeStores.TryGetValue(group.Key, out var store) ? store.FreeVolume : 0;
            double reserved = players.Sum(p => p.PlayerGap * Math.Max(0, p.Item.VolumePerUnit));
            Share(storage, store, admin, free - reserved, result);
            foreach (var player in players)
            {
                var with = new List<Want>(admin) { player };
                var one = new Dictionary<string, Recommendation>(StringComparer.Ordinal);
                Share(storage, store, with, free - reserved + player.PlayerGap * Math.Max(0, player.Item.VolumePerUnit), one);
                if (one.TryGetValue(player.Id, out var rec))
                    result[player.Id] = Within(rec, StockRules.MaxAllowedMin(colony, player.Id));
            }
        }
        return result;
    }

    /// <summary><see cref="Recommend"/>, kept until the day or the rules change: for the UI's snapshots.</summary>
    public static IReadOnlyDictionary<string, Recommendation> Cached(Entity colony)
    {
        if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var db))
            return new Dictionary<string, Recommendation>();
        var day = colony.StarSysDateTime.Date;
        int key = RulesKey(db);
        if (db.Recommendations == null || db.RecommendationsDay != day || db.RecommendationsKey != key)
        {
            db.Recommendations = Recommend(colony);
            db.RecommendationsDay = day;
            db.RecommendationsKey = key;
        }
        return db.Recommendations;
    }

    static int RulesKey(ColonyStockRulesDB db)
    {
        var hash = new HashCode();
        foreach (var rule in db.Rules.Values)
        {
            hash.Add(rule.CargoId);
            hash.Add(rule.Min);
            hash.Add(rule.MarketMin);
            hash.Add(rule.Max);
            hash.Add(rule.IndustryMax);
            hash.Add(rule.AdminSet);
        }
        return hash.ToHashCode();
    }

    /// <summary>Writes the recommendations as admin rules, leaving player-set rules alone. Returns the rules changed.</summary>
    internal static int Apply(Entity colony, ColonyStockRulesDB db)
    {
        var recs = Recommend(colony);
        int changed = 0;
        var ids = recs.Keys.Concat(db.Rules.Values.Where(r => r.AdminSet).Select(r => r.CargoId))
            .Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList();
        foreach (var id in ids)
        {
            var rule = StockRules.Get(colony, id);
            if (rule is { AdminSet: false })
                continue;
            recs.TryGetValue(id, out var rec);
            if (rule != null && rule.MarketMin == rec.MarketMin && rule.Min == rec.IndustryMin && rule.Max == rec.MarketMax && rule.IndustryMax == rec.IndustryMax)
                continue;
            if (rule == null && !rec.Any)
                continue;
            Write(colony, id, rule, rec);
            changed++;
        }
        db.Recommendations = null;
        return changed;
    }

    static void Write(Entity colony, string id, StockRule? old, Recommendation rec)
    {
        bool hadMarket = old != null && (old.Max != null || old.MarketMin != null);
        if (hadMarket && rec.Any && rec.MarketMin == null && rec.MarketMax == null)
            StockRules.Clear(colony, id);
        StockRules.WriteAdminRule(colony, id, rec.MarketMin, rec.IndustryMin, rec.IndustryMax, rec.MarketMax);
    }

    /// <summary>
    /// Hands the item's rule back to the administrator and applies its recommendation at once (no recommendation removes the
    /// rule). Returns the refusal, or null when done.
    /// </summary>
    public static string? Reset(Entity colony, string cargoId)
    {
        if (!StockRules.UsesPlayerStockRules(colony))
            return "Only a colony of yours has an administrator's recommendation.";
        if (string.IsNullOrEmpty(cargoId) || StockRules.Item(colony, cargoId) == null)
            return $"Unknown item '{cargoId}'.";
        var old = StockRules.Get(colony, cargoId);
        Recommend(colony).TryGetValue(cargoId, out var rec);
        // Other rules keep what they hold now, so the reset never overfills the store.
        rec = Within(rec, StockRules.MaxAllowedMin(colony, cargoId));
        Write(colony, cargoId, old, rec);
        if (colony.TryGetDataBlob<ColonyStockRulesDB>(out var db))
            db.Recommendations = null;
        return null;
    }

    static Recommendation Within(Recommendation rec, long? cap)
    {
        if (cap is not long limit)
            return rec;
        long? buy = rec.MarketMin is long b ? Math.Min(b, limit) : null;
        long? make = rec.IndustryMin is long m ? Math.Min(m, limit) : null;
        return rec with { MarketMin = buy > 0 ? buy : null, IndustryMin = make > 0 ? make : null };
    }

    static List<Want> Wants(Entity colony, CargoStorageDB storage)
    {
        var info = colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var owner) ? owner : null;
        var wants = new Dictionary<string, Want>(StringComparer.Ordinal);
        if (info == null)
            return new List<Want>();
        colony.TryGetDataBlob<ColonyStockRulesDB>(out var rules);
        colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy);
        colony.TryGetDataBlob<IndustryAbilityDB>(out var industry);
        var passive = PassiveStock.Producers(colony);
        string foodId = ColonyNeeds.Good(colony, ColonyNeeds.FoodId);
        string waterId = ColonyNeeds.Good(colony, ColonyNeeds.WaterId);

        Want? For(string? id)
        {
            if (string.IsNullOrEmpty(id))
                return null;
            if (wants.TryGetValue(id, out var had))
                return had;
            if (StockRules.Item(colony, id) is not { } item)
                return null;
            var want = new Want { Id = id, Item = item, Stock = storage.GetUnitsStoredByDesign(item, false) };
            if (rules != null && rules.Rules.TryGetValue(id, out var rule))
            {
                want.PlayerSet = !rule.AdminSet;
                if (rule.AdminSet)
                {
                    want.IndustryMax = StockRules.IndustryMax(colony, id);
                    want.Sell = rule.Max;
                }
                else
                    want.PlayerGap = Math.Max(0, Math.Max(rule.Min ?? 0, rule.MarketMin ?? 0) - want.Stock);
            }
            wants[id] = want;
            return want;
        }
        void Buy(string id, double units)
        {
            if (units > 0 && For(id) is { } w)
                w.Buy = Math.Max(w.Buy, (long)Math.Ceiling(units));
        }
        void Make(string id, double units)
        {
            if (units > 0 && For(id) is { } w)
                w.Make = Math.Max(w.Make, RoundUp((long)Math.Ceiling(units)));
        }

        // Everything held, made, used or ruled.
        foreach (var store in storage.TypeStores.Values)
            foreach (var cargo in store.GetCargoables().Values)
                For(cargo is ComponentInstance instance ? instance.Design?.UniqueID : cargo.UniqueID);
        foreach (var id in passive.Keys)
            For(id);
        if (rules != null)
            foreach (var id in rules.Rules.Keys)
                For(id);

        // Daily use of each good.
        var use = new Dictionary<string, double>(StringComparer.Ordinal);
        void Use(string id, double perDay)
        {
            if (perDay > 0 && For(id) != null)
                use[id] = use.GetValueOrDefault(id) + perDay;
        }
        Use(foodId, ColonyNeeds.FoodPerDay(colony));
        Use(waterId, ColonyNeeds.WaterPerDay(colony) + ColonyNeeds.FarmPoints(colony));
        Use(Fertiliser.Id, ColonyNeeds.FarmPoints(colony) * Fertiliser.PerKgFood);

        // Real needs: the people and the plants.
        Buy(foodId, ColonyNeeds.HoldUnits(colony, foodId));
        Buy(waterId, ColonyNeeds.HoldUnits(colony, waterId));
        foreach (var role in ColonyNeeds.GoodsIds)
        {
            string id = ColonyNeeds.Good(colony, role);
            double perDay = ColonyNeeds.GoodsPerDay(colony, role);
            Use(id, perDay);
            Buy(id, perDay * ManageWarehousePlan.RunwayDays);
        }
        if (info.Data.CargoGoods.Contains(Spice.MineralId))
        {
            double perDay = ColonyNeeds.People(colony) / 1000.0 * Spice.WantPer1000(colony.Manager?.Game) / PopulationProcessor.TickDays;
            Use(Spice.MineralId, perDay);
        }
        if (colony.TryGetDataBlob<ColonyPowerDB>(out var power))
            foreach (var fuel in power.Plants.Select(p => p.FuelId).Where(f => !string.IsNullOrEmpty(f)).Distinct())
            {
                long reserve = ColonyPowerProcessor.FuelReserveUnits(colony, fuel!);
                Buy(fuel!, reserve);
                Use(fuel!, reserve / ColonyPowerProcessor.FuelReserveBurnDays);
            }

        if (policy != null)
            foreach (var (key, row) in policy.Rows)
            {
                string id = string.IsNullOrEmpty(row.CargoId) ? key : row.CargoId;
                if (For(id) is not { } w)
                    continue;
                Use(id, row.UsePerDay);
                Buy(id, row.UsePerDay * ManageWarehousePlan.RunwayDays);
                if (row.BidFactor > 0 && row.Min > 0)
                    Buy(id, row.Min);
                if (row.Bid <= 0 && row.Min > 0)
                    Make(id, row.Min);
                // The selling the administrator already did for a row's output; nothing new is sold.
                double rate = BlocDemand.LiveOutputPerDay(row, colony);
                if (rate > 0 && !StockRules.IsRecyclable(colony, id))
                    w.Sell = (long)Math.Ceiling(rate * ManageWarehousePlan.RunwayDays);
            }

        // Queued job inputs: made where the colony can, else bought.
        var inputs = new Dictionary<string, long>(StringComparer.Ordinal);
        if (industry != null)
            foreach (var line in industry.ProductionLines.Values)
                foreach (var job in line.Jobs)
                {
                    if (job.Recycle != null)
                        continue;
                    foreach (var (id, amount) in IndustryTools.RemainingResourceDemand(job))
                        if (amount > 0)
                            inputs[id] = inputs.GetValueOrDefault(id) + amount;
                }
        foreach (var (id, amount) in inputs)
        {
            if (For(id) == null)
                continue;
            if (passive.ContainsKey(id) || LineOutputPerDay(info, industry, id, foodId) > 0)
                Make(id, amount);
            else
                Buy(id, amount);
        }

        foreach (var w in wants.Values)
        {
            double perDayUse = use.GetValueOrDefault(w.Id);
            long queued = inputs.GetValueOrDefault(w.Id);
            double need = perDayUse * ManageWarehousePlan.RunwayDays + queued;
            if (passive.TryGetValue(w.Id, out var producer))
            {
                double target;
                // Make sits above Buy, so the colony's own output goes first and the market only covers a real shortfall.
                if (w.Id == foodId)
                    target = Math.Max(Math.Max(30_000, ColonyNeeds.FoodPerDay(colony) * ColonyNeeds.HoldDays),
                        w.Buy + ColonyNeeds.FoodPerDay(colony) * ColonyNeeds.WarnDays) + queued;
                else if (w.Id == waterId)
                    target = Math.Max(WaterSector.DefaultCeiling(colony), w.Buy + perDayUse * ColonyNeeds.WarnDays) + queued;
                else if (w.Id == Fertiliser.Id)
                    target = Math.Max(Fertiliser.DefaultCap(colony), need);
                else if (w.Id == WaterSector.WasteWaterId)
                {
                    double treatment = WaterSector.Capacity(colony, WaterPlantKind.Treatment);
                    target = treatment > 0 ? treatment * WaterSector.WasteBufferDays : producer.PerDay * WasteDays;
                    target = Math.Max(target, queued);
                }
                else if (Array.IndexOf(Dumps.DumpedIds, w.Id) >= 0)
                    target = Math.Max(Dumps.DefaultCap(w.Id) / (double)Math.Max(1, w.Item.MassPerUnit), queued);
                else
                    target = producer.PerDay * ManageWarehousePlan.OutputMakeDays + need;
                if (w.Id != WaterSector.WasteWaterId)
                    target = Math.Max(target, w.Buy * 2);
                Make(w.Id, Math.Max(target, w.Buy));
                if (w.Id == WaterSector.WasteWaterId)
                {
                    // Kept under the storage warning, but never under two days of output. The room is the tanks' and does
                    // not change with how much waste water is held, so the Make stays put from one pass to the next.
                    long room = w.Stock + Math.Max(0, storage.GetFreeUnitSpace(w.Item, false));
                    long underWarning = (long)Math.Floor(room * WasteFillShare);
                    long leastWaste = RoundUp((long)Math.Ceiling(producer.PerDay * WasteMinDays));
                    w.Make = Math.Max(Math.Min(w.Make, underWarning), leastWaste);
                }
                continue;
            }
            double line = LineOutputPerDay(info, industry, w.Id, foodId);
            if (line <= 0)
                continue;
            // Components are built to order: only a queued input or a floor gives them a Make.
            if (w.Item is ComponentDesign)
            {
                if (w.Make > 0)
                    Make(w.Id, Math.Max(w.Make, w.Buy));
                continue;
            }
            long batch = IndustryTools.OutputPerItem(info.IndustryDesigns[w.Id]);
            double made = industry != null ? ProductionOutput.LastMonth(industry, colony.StarSysDateTime).GetValueOrDefault(w.Id) : 0;
            double buffer = Math.Max(batch, Math.Max(line * IndustryBufferDays, made));
            Make(w.Id, Math.Max(Math.Max(need, buffer), w.Buy * 2));
        }
        return wants.Values.ToList();
    }

    /// <summary>Units a day the fastest line here would make of the item; 0 when no line builds it.</summary>
    static double LineOutputPerDay(FactionInfoDB info, IndustryAbilityDB? industry, string id, string foodId)
    {
        if (industry == null || id == foodId || !info.IndustryDesigns.TryGetValue(id, out var design) || design == null
            || design.ResourceCosts == null || design.ResourceCosts.Values.Sum() <= 0 || string.IsNullOrEmpty(design.IndustryTypeID)
            || design is ProcessedMaterial { OutputAmount: 0 } || Sifting.IsSifting(design))
            return 0;
        var lineId = IndustryTools.FastestLineId(industry, design.IndustryTypeID, Sectors.ZeroGOf(design));
        if (lineId == null)
            return 0;
        double points = ColonyAutomation.Rate(industry.ProductionLines[lineId], design);
        return points / Math.Max(1, design.IndustryPointCosts) * IndustryTools.OutputPerItem(design);
    }

    /// <summary>Up to two significant figures, so targets stay put from one pass to the next.</summary>
    internal static long RoundUp(long value)
    {
        if (value < 100)
            return value;
        long step = 1;
        while (value / step >= 100)
            step *= 10;
        return (value + step - 1) / step * step;
    }

    /// <summary>Shares <paramref name="budget"/> m³ of one store fairly among <paramref name="list"/>: Buy needs first, then Make.</summary>
    static void Share(CargoStorageDB storage, TypeStore? store, List<Want> list, double budget, Dictionary<string, Recommendation> into)
    {
        var active = list.Where(w => w.Buy > 0 || w.Make > 0 || w.Sell != null || w.IndustryMax != null).ToList();
        if (active.Count == 0)
            return;
        budget = Math.Max(0, budget);
        var buy = new long[active.Count];
        var make = new long[active.Count];
        for (int i = 0; i < active.Count; i++)
        {
            var w = active[i];
            buy[i] = w.Sell is long sell ? Math.Min(w.Buy, sell) : w.Buy;
            make[i] = w.IndustryMax is long max ? Math.Min(w.Make, max) : w.Make;
            if (make[i] > 0)
                make[i] = Math.Max(make[i], w.IndustryMax is long m2 ? Math.Min(buy[i], m2) : buy[i]);
            // A fluid only goes in tanks free for it.
            if (store != null && FluidTanks.IsTankStore(w.Item.CargoTypeID) && w.Item.VolumePerUnit > 0)
            {
                long room = w.Stock + Math.Max(0, storage.GetFreeUnitSpace(w.Item, false));
                buy[i] = Math.Min(buy[i], room);
                make[i] = Math.Min(make[i], room);
            }
        }

        double Volume(int i, long from, long to)
            => active[i].Item.VolumePerUnit > 0 ? Math.Max(0, to - from) * active[i].Item.VolumePerUnit : 0;
        long Units(int i, long from, long to, double given)
            => active[i].Item.VolumePerUnit <= 0 || to <= from ? to
                : Math.Min(to, from + (long)Math.Floor(given / active[i].Item.VolumePerUnit + 1e-9));

        var buyWant = active.Select((w, i) => Volume(i, w.Stock, buy[i])).ToArray();
        var buyGiven = FairShare(buyWant, budget);
        budget -= buyGiven.Sum();
        for (int i = 0; i < active.Count; i++)
            buy[i] = Units(i, active[i].Stock, buy[i], buyGiven[i]);

        var start = active.Select((w, i) => Math.Max(w.Stock, buy[i])).ToArray();
        var makeWant = active.Select((w, i) => Volume(i, start[i], make[i])).ToArray();
        var makeGiven = FairShare(makeWant, Math.Max(0, budget));
        for (int i = 0; i < active.Count; i++)
        {
            var w = active[i];
            make[i] = Units(i, start[i], make[i], makeGiven[i]);
            var rec = new Recommendation(buy[i] > 0 ? buy[i] : null, make[i] > 0 ? make[i] : null, w.IndustryMax, w.Sell);
            if (rec.Any)
                into[w.Id] = rec;
        }
    }

    /// <summary>Equal shares of <paramref name="budget"/>, with what a small want leaves going to the others.</summary>
    internal static double[] FairShare(double[] wanted, double budget)
    {
        var given = new double[wanted.Length];
        var order = Enumerable.Range(0, wanted.Length).Where(i => wanted[i] > 0).OrderBy(i => wanted[i]).ThenBy(i => i).ToList();
        double left = Math.Max(0, budget);
        for (int k = 0; k < order.Count; k++)
        {
            int i = order[k];
            given[i] = Math.Min(wanted[i], left / (order.Count - k));
            left -= given[i];
        }
        return given;
    }
}
