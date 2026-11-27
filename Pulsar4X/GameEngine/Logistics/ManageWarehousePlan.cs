using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Industry;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>
/// Warehouse phase 2 (E5): the colony administrator's warehouse job. Every <see cref="IntervalDays"/> days, while the
/// colony's admin manages the warehouse (<see cref="StockRules.AdminManagesWarehouse"/>), it sets the mins of its own
/// (admin-set) rules from the colony's needs and leaves every player-set rule alone:
/// <list type="bullet">
/// <item>population use (a policy row's UsePerDay) and the food/water runway: MarketMin for <see cref="RunwayDays"/> days;</item>
/// <item>power plant fuel: MarketMin = the plants' runway;</item>
/// <item>inputs of queued jobs: IndustryMin when the colony can make the input, else MarketMin;</item>
/// <item>a blueprint floor kept back from sale (a Sell row's Min): IndustryMin;</item>
/// <item>a refined good it sells (OutputPerDay): IndustryMin = its MarketMax plus <see cref="RunwayDays"/> days of output.</item>
/// </list>
/// Each min is capped at <see cref="StockRules.MaxAllowedMin"/> so the warehouse is not overfilled.
/// <para>A bloc output good with no output cap of its own (a Sell row with live output and Max 0, e.g. Sino-Pacific's
/// stainless steel) is also bounded above: MarketMax = <see cref="RunwayDays"/> days of output (the make target's runway; stock above it is sold;
/// capped at what the warehouse can hold), and the bloc's output stops at <see cref="OutputMaxDays"/> days of output
/// (<see cref="OutputStop"/>, used by <see cref="BlocDemand"/>) instead of the default 90. A good cannot carry an
/// IndustryMax (<see cref="StockRules.RangeRefusal"/>: only recyclable items can), so the stop lives on the output, not
/// the rule. A row with its own Max (Americas' food, 450k) keeps it and its rule's bounds as they are.</para>
/// Other max bounds on its rules are kept; an admin rule with nothing left is removed. Run by Offer stock (like RunIndustry), so it needs no
/// scheduling of its own.
/// </summary>
public class ManageWarehousePlan : IGoalPlanner
{
    public const int IntervalDays = 10;
    public const int RunwayDays = 30;

    /// <summary>Days of output an admin-bounded output good is made up to (<see cref="OutputStop"/>). Balance number.</summary>
    public const int OutputMaxDays = 75;

    /// <summary>
    /// True when the admin bounds this output row: the colony's admin manages the warehouse, the row makes the good
    /// (live output) and has no Max of its own, and the item's rule (if any) is the admin's.
    /// </summary>
    static bool AdminBoundsOutput(Entity colony, MarketPolicyRow row, double rate)
        => rate > 0 && row.Max <= 0 && !string.IsNullOrEmpty(row.CargoId)
           && StockRules.Get(colony, row.CargoId) is not { AdminSet: false }
           && StockRules.AdminManagesWarehouse(colony);

    /// <summary>
    /// Where the bloc's output of an admin-bounded row stops (<see cref="OutputMaxDays"/> days of <paramref name="rate"/>),
    /// or null when the admin does not bound it (the player's rule, a row with its own Max, or no admin).
    /// </summary>
    public static long? OutputStop(Entity colony, MarketPolicyRow row, double rate)
        => AdminBoundsOutput(colony, row, rate) ? (long)Math.Ceiling(rate * OutputMaxDays) : null;

    public GoalType Type => GoalType.ManageWarehouse;

    public PlanResult Plan(Entity managedEntity, Goal goal, DateTime atDateTime)
    {
        _ = goal;
        int changed = Run(managedEntity, atDateTime);
        return PlanResult.Continue(new List<EntityAction>(), changed > 0 ? $"admin adjusted {changed} warehouse rules" : "");
    }

    /// <summary>One admin pass (skipped inside the interval unless <paramref name="force"/>). Returns the rules written or removed.</summary>
    public static int Run(Entity colony, DateTime at, bool force = false)
    {
        if (!colony.HasDataBlob<ColonyInfoDB>() || !StockRules.AdminManagesWarehouse(colony))
            return 0;
        if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var db))
            colony.SetDataBlob(db = new ColonyStockRulesDB());
        if (!force && db.LastAdminPass is DateTime last && (at - last).TotalDays < IntervalDays)
            return 0;
        db.LastAdminPass = at;

        var market = new Dictionary<string, long>(StringComparer.Ordinal);
        var make = new Dictionary<string, long>(StringComparer.Ordinal);
        static void Raise(Dictionary<string, long> into, string id, double units)
        {
            long whole = (long)Math.Ceiling(units);
            if (whole > 0 && (!into.TryGetValue(id, out var had) || had < whole))
                into[id] = whole;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var sellAbove = new Dictionary<string, long>(StringComparer.Ordinal); // MarketMax of admin-bounded output goods
        colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy);
        if (policy != null)
        {
            foreach (var (key, row) in policy.Rows)
            {
                string id = string.IsNullOrEmpty(row.CargoId) ? key : row.CargoId;
                ids.Add(id);
                if (row.UsePerDay > 0)
                    Raise(market, id, row.UsePerDay * RunwayDays);
                if (row.Bid <= 0 && row.Min > 0)
                    Raise(make, id, row.Min);
                double rate = BlocDemand.LiveOutputPerDay(row, colony);
                bool bounded = AdminBoundsOutput(colony, row, rate) && !StockRules.IsRecyclable(colony, id);
                // The sale line is the same runway as the make target (row.OutputPerDay when set), so the stock the
                // market keeps back does not grow with it.
                if (bounded)
                    sellAbove[id] = (long)Math.Ceiling((row.OutputPerDay > 0 ? row.OutputPerDay : rate) * RunwayDays);
                // The make target sits a runway above the sale line; a bounded good's own MarketMax is that runway
                // already, so it is not stacked on it.
                if (row.OutputPerDay > 0 && CanMake(colony, id))
                    Raise(make, id, (bounded ? row.Max : StockRules.Get(colony, id)?.Max ?? row.Max) + row.OutputPerDay * RunwayDays);
            }
        }
        if (colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            foreach (var store in storage.TypeStores.Values)
                foreach (var cargo in store.GetCargoables().Values)
                    if (!string.IsNullOrEmpty(cargo.UniqueID))
                        ids.Add(cargo.UniqueID);
        foreach (var id in ids)
        {
            Raise(market, id, Pulsar4X.Energy.ColonyPowerProcessor.FuelReserveUnits(colony, id));
            Raise(market, id, Pulsar4X.Colonies.ColonyNeeds.HoldUnits(colony, id));
        }
        if (colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
        {
            var inputs = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var line in industry.ProductionLines.Values)
                foreach (var job in line.Jobs)
                    if (job.ResourcesRequiredRemaining != null)
                        foreach (var (id, amount) in job.ResourcesRequiredRemaining)
                            inputs[id] = (inputs.TryGetValue(id, out var sum) ? sum : 0) + amount;
            foreach (var (id, amount) in inputs)
                Raise(CanMake(colony, id) ? make : market, id, amount);
        }

        int changed = 0;
        var targets = market.Keys.Concat(make.Keys).Concat(sellAbove.Keys).Concat(db.Rules.Values.Where(r => r.AdminSet).Select(r => r.CargoId))
            .Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList();
        foreach (var id in targets)
        {
            var rule = StockRules.Get(colony, id);
            if (rule is { AdminSet: false } || StockRules.Item(colony, id) == null)
                continue; // the player's rule, or an item the faction does not know
            long? marketMin = market.TryGetValue(id, out var m) ? m : null;
            long? industryMin = make.TryGetValue(id, out var i) ? i : null;
            long? industryMax = rule?.IndustryMax, marketMax = rule?.Max;
            if (sellAbove.TryGetValue(id, out var above))
            {
                // Sold above a runway of output, never above what the warehouse can hold.
                if (StockRules.MaxAllowedMin(colony, id) is long room)
                    above = Math.Min(above, room);
                marketMax = above > 0 ? above : null;
            }
            if (marketMax is long mMax && marketMin > mMax)
                marketMin = mMax;
            if (industryMax is long iMax && industryMin > iMax)
                industryMin = iMax;
            if (StockRules.MaxAllowedMin(colony, id) is long cap)
            {
                long current = rule == null ? 0 : Math.Max(rule.MarketMin ?? 0, rule.Min ?? 0);
                long limit = Math.Max(cap, current); // never raised past the cap; an existing min is not forced down
                if (marketMin > limit) marketMin = limit;
                if (industryMin > limit) industryMin = limit;
            }
            if (marketMin == 0) marketMin = null;
            if (industryMin == 0) industryMin = null;
            if (rule != null && rule.MarketMin == marketMin && rule.Min == industryMin && rule.Max == marketMax)
                continue;
            if (rule == null && marketMin == null && industryMin == null && marketMax == null)
                continue;
            StockRules.WriteAdminRule(colony, id, marketMin, industryMin, industryMax, marketMax);
            changed++;
        }
        return changed;
    }

    /// <summary>True when a line here builds the item from inputs (so an IndustryMin can be made, not bought).</summary>
    static bool CanMake(Entity colony, string id)
    {
        // Farms grow food on their own (ColonyNeeds.FarmDays); it is never an industry job, so it has no make target
        // (a bloc's food output would otherwise hold its whole pile back from sale).
        if (id == Pulsar4X.Colonies.ColonyNeeds.FoodId)
            return false;
        var faction = colony.GetFactionOwner;
        if (!faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info)
            || !info.IndustryDesigns.TryGetValue(id, out var design) || design == null
            || design.ResourceCosts == null || design.ResourceCosts.Values.Sum() == 0
            || string.IsNullOrEmpty(design.IndustryTypeID)
            || !colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            return false;
        return IndustryTools.FastestLineId(industry, design.IndustryTypeID) != null;
    }
}
