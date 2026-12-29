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
/// colony's admin manages the warehouse (<see cref="StockRules.AdminManagesWarehouse"/>), it sets its own (admin-set)
/// rules from the colony's needs and leaves every player-set rule alone:
/// <list type="bullet">
/// <item>population use (a policy row's UsePerDay) and the food/water runway: MarketMin for <see cref="RunwayDays"/> days;</item>
/// <item>power plant fuel: MarketMin = the plants' runway;</item>
/// <item>inputs of queued jobs: IndustryMin when the colony can make the input, else MarketMin;</item>
/// <item>the plates of a computer faction's troop carriers (<see cref="Pulsar4X.GroundCombat.NpcGroundCombatAi.PlatesToKeep"/>): IndustryMin
/// when the colony can make them and has no row to buy them, else MarketMin, and only what is above that is sold;</item>
/// <item>a blueprint floor (a Sell row's Min, which the row itself keeps from sale): IndustryMin, so it is made;</item>
/// <item>a good it makes and sells (a row with live output, not a recyclable design): Make (IndustryMin) =
/// <see cref="OutputMakeDays"/> days of output, where the bloc's output and farms stop, and Sell (MarketMax) =
/// <see cref="RunwayDays"/> days of output, above which it is sold. Make sits above Sell, so the band between them is
/// what the colony sells.</item>
/// </list>
/// Each min is capped at <see cref="StockRules.MaxAllowedMin"/> so the warehouse is not overfilled, and an output
/// good's Sell line is capped there too. Other max bounds on its rules are kept (components get no admin IndustryMax);
/// an admin rule with nothing left is removed. Run by Offer stock (like RunIndustry), so it needs no scheduling of its own.
/// </summary>
public class ManageWarehousePlan : IGoalPlanner
{
    public const int IntervalDays = 10;
    public const int RunwayDays = 30;

    /// <summary>Days of output a good the admin makes and sells is made up to (its Make, IndustryMin). Balance number.</summary>
    public const int OutputMakeDays = 75;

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
        if (StockRules.UsesPlayerStockRules(colony))
            return WarehouseAdmin.Apply(colony, db);

        var market = new Dictionary<string, long>(StringComparer.Ordinal);
        var make = new Dictionary<string, long>(StringComparer.Ordinal);
        static void Raise(Dictionary<string, long> into, string id, double units)
        {
            long whole = (long)Math.Ceiling(units);
            if (whole > 0 && (!into.TryGetValue(id, out var had) || had < whole))
                into[id] = whole;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var sellAbove = new Dictionary<string, long>(StringComparer.Ordinal); // Sell (MarketMax) of goods it makes and sells
        colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy);
        if (policy != null)
        {
            foreach (var (key, row) in policy.Rows)
            {
                string id = string.IsNullOrEmpty(row.CargoId) ? key : row.CargoId;
                ids.Add(id);
                if (row.UsePerDay > 0)
                    Raise(market, id, row.UsePerDay * RunwayDays);
                if (row.BidFactor > 0 && row.Min > 0)
                    Raise(market, id, row.Min);
                if (row.Bid <= 0 && row.Min > 0)
                    Raise(make, id, row.Min);
                // A good it makes and sells: Make up to OutputMakeDays of output, Sell above RunwayDays of it.
                double rate = BlocDemand.LiveOutputPerDay(row, colony);
                if (rate > 0 && !StockRules.IsRecyclable(colony, id))
                {
                    Raise(make, id, rate * OutputMakeDays);
                    sellAbove[id] = (long)Math.Ceiling(rate * RunwayDays);
                }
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

        foreach (var (id, kg) in Pulsar4X.GroundCombat.NpcGroundCombatAi.PlatesToKeep(colony))
        {
            long units = (long)Math.Ceiling(kg / Math.Max(1, StockRules.Item(colony, id)?.MassPerUnit ?? 1));
            // One that buys it by its start (it lacks the ores) is not to queue a job that never runs and keeps its iron from sale.
            bool buys = policy != null && policy.Rows.TryGetValue(id, out var row) && row.IsDemand();
            Raise(!buys && CanMake(colony, id) ? make : market, id, units);
            sellAbove[id] = Math.Max(sellAbove.GetValueOrDefault(id), units);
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
                // Sold above a runway of output (replacing an older Sell line, e.g. a blueprint's), never above what
                // the warehouse can hold.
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
        // Farms grow food on their own (ColonyNeeds.FarmDays); it is never an industry job, so a job's food input is
        // bought, not made (an output row's Make for food is the farms' and output's stop, set above).
        if (id == Pulsar4X.Colonies.ColonyNeeds.Good(colony, Pulsar4X.Colonies.ColonyNeeds.FoodId))
            return false;
        var faction = colony.GetFactionOwner;
        if (!faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info)
            || !info.IndustryDesigns.TryGetValue(id, out var design) || design == null
            || design.ResourceCosts == null || design.ResourceCosts.Values.Sum() == 0
            || string.IsNullOrEmpty(design.IndustryTypeID)
            || !colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            return false;
        return IndustryTools.FastestLineId(industry, design.IndustryTypeID, Sectors.ZeroGOf(design)) != null;
    }
}
