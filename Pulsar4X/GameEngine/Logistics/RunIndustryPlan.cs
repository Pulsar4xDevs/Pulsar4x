using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Logistics;

/// <summary>
/// A refining lot for a line that is already built. Called by Offer stock.
/// Sizes the job as a 7-day top-up of the line's rate (or enough to refill a short fuel
/// reserve), capped at what the colony can pay for, and adds to an existing open job for
/// the item when there is one. Does not read personality, does not set a bid, and does
/// not assign its own goal.
/// </summary>
public class RunIndustryPlan : IGoalPlanner
{
    public GoalType Type => GoalType.RunIndustry;

    public PlanResult Plan(Entity managedEntity, Goal goal, DateTime atDateTime)
    {
        _ = goal;
        if (!managedEntity.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            return PlanResult.Continue(new List<EntityAction>());

        var info = FactionOf(managedEntity);
        if (info == null)
            return PlanResult.Continue(new List<EntityAction>());

        var candidates = new List<Candidate>();
        foreach (var (lineId, line) in industry.ProductionLines)
        {
            if (line.IndustryTypeRates == null || LineIsBusy(line))
                continue;

            foreach (var design in info.IndustryDesigns.Values)
            {
                if (design is not ProcessedMaterial material)
                    continue;
                if (string.IsNullOrEmpty(material.IndustryTypeID))
                    continue;
                if (!IndustryTools.LineAccepts(line, material))
                    continue;
                if (material.OutputAmount < 1 || material.VolumePerUnit <= 0)
                    continue;
                if (material.ResourceCosts == null || material.ResourceCosts.Count == 0)
                    continue;
                // Multi-faction phase 7a: farms grow food on their own (ColonyNeeds.FarmDays); never a food job.
                if (material.UniqueID == Pulsar4X.Colonies.ColonyNeeds.Good(managedEntity, Pulsar4X.Colonies.ColonyNeeds.FoodId))
                    continue;
                // Tiered civilian goods are the player's choice; the NPC top-up leaves them alone.
                if (material.CivilianTier != null)
                    continue;
                if (!CanPay(managedEntity, info, material))
                    continue;

                long stock = StockOf(managedEntity, info, material.UniqueID);
                // Power plant fuel kept for the runway is not a pile to top up; a fuel below
                // its runway is refined first.
                long reserve = Pulsar4X.Energy.ColonyPowerProcessor.FuelReserveUnits(managedEntity, material.UniqueID);
                long net = stock - reserve;
                if (managedEntity.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy)
                    && policy.Rows.TryGetValue(design.UniqueID, out var row))
                {
                    if (row.AutoProduce || stock >= row.Max)
                        continue;
                }

                candidates.Add(new Candidate
                {
                    CargoId = material.UniqueID,
                    LineId = lineId,
                    Stock = net,
                    RawStock = stock,
                    OutputAmount = material.OutputAmount,
                    Batches = net / material.OutputAmount,
                    FuelShort = reserve > 0 && net < 0,
                });
            }
        }

        if (candidates.Count == 0)
            return PlanResult.Continue(new List<EntityAction>());

        // Top up a refined good already in the warehouse. A recipe with no pile
        // waits. Earth also unlocks plastic, ntp and fissile fuels with none
        // stored; stainless steel is the thinnest pile it does have.
        // When nothing refined is stored, every payable recipe stays in the list.
        if (candidates.Exists(candidate => candidate.Stock > 0 || candidate.FuelShort))
            candidates.RemoveAll(candidate => candidate.Stock <= 0 && !candidate.FuelShort);

        candidates.Sort(static (a, b) =>
        {
            int byFuel = b.FuelShort.CompareTo(a.FuelShort);
            if (byFuel != 0)
                return byFuel;
            int byBatches = a.Batches.CompareTo(b.Batches);
            if (byBatches != 0)
                return byBatches;
            int byCargo = string.CompareOrdinal(a.CargoId, b.CargoId);
            if (byCargo != 0)
                return byCargo;
            return string.CompareOrdinal(a.LineId, b.LineId);
        });

        var chosen = candidates[0];
        if (!HasRow(managedEntity, chosen.CargoId))
        {
            int capacity = CapacityOf(managedEntity);
            if (!TryAddRow(managedEntity, chosen, capacity))
                return PlanResult.Continue(new List<EntityAction>(), $"{chosen.CargoId} skipped for capacity");
        }

        if (!info.IndustryDesigns.TryGetValue(chosen.CargoId, out var chosenDesign) || chosenDesign == null)
            return PlanResult.Continue(new List<EntityAction>());
        int rate = 0;
        if (industry.ProductionLines.TryGetValue(chosen.LineId, out var chosenLine)
            && chosenLine.IndustryTypeRates != null
            && !string.IsNullOrEmpty(chosenDesign.IndustryTypeID)
            && chosenLine.IndustryTypeRates.TryGetValue(chosenDesign.IndustryTypeID, out var lineRate))
            rate = lineRate;
        ushort lot = LotBatches(managedEntity, info, chosen, chosenDesign, rate);
        if (IndustryTools.TryAddToExistingJob(managedEntity, chosenDesign, lot, "industry plan", out _, autoAddSubJobs: false))
            return PlanResult.Continue(new List<EntityAction>());

        var job = new IndustryJob(info, chosen.CargoId);
        job.InitialiseJob(lot, false);
        var order = IndustryOrder2.CreateNewJobOrder(
            managedEntity.FactionOwnerID, managedEntity, chosen.LineId, job);
        order.AutoAddSubJobs = false;
        order.UseActionLanes = true;
        order.ActionOnDate = managedEntity.StarSysDateTime;
        return PlanResult.Continue(new List<EntityAction> { order });
    }

    static bool LineIsBusy(IndustryAbilityDB.ProductionLine line)
    {
        foreach (var job in line.Jobs)
        {
            if (job.NumberCompleted < job.NumberOrdered)
                return true;
        }
        return false;
    }

    /// <summary>Days of line output a new pile-top-up job aims for, when inputs allow.</summary>
    public const int TopUpDays = 7;

    static ushort LotBatches(Entity colony, FactionInfoDB info, Candidate chosen, IConstructableDesign design, int lineRate)
    {
        int affordable = AffordableBatches(colony, info, design);
        int wanted;
        if (chosen.FuelShort)
        {
            long needUnits = Math.Max(1, -chosen.Stock);
            long per = Math.Max(1, chosen.OutputAmount);
            wanted = (int)Math.Min((needUnits + per - 1) / per, (long)int.MaxValue);
        }
        else
        {
            long points = Math.Max(1, design.IndustryPointCosts);
            wanted = Math.Max(1, (int)Math.Min(Math.Max(0, lineRate) * (long)TopUpDays / points, int.MaxValue));
        }
        int lot = Math.Max(1, wanted);
        if (affordable > 0)
            lot = Math.Min(lot, affordable);
        return (ushort)Math.Min(lot, ushort.MaxValue);
    }

    static int AffordableBatches(Entity colony, FactionInfoDB info, IConstructableDesign design)
    {
        if (design.ResourceCosts == null || design.ResourceCosts.Count == 0)
            return ushort.MaxValue;
        int batches = ushort.MaxValue;
        foreach (var (cargoId, amount) in design.ResourceCosts)
        {
            if (amount <= 0)
                continue;
            long have = StockOf(colony, info, cargoId);
            int canMake = (int)Math.Min(have / amount, (long)int.MaxValue);
            batches = Math.Min(batches, canMake);
        }
        return Math.Max(0, batches);
    }

    static bool CanPay(Entity colony, FactionInfoDB info, IConstructableDesign design)
    {
        if (design.ResourceCosts == null)
            return true;
        foreach (var (cargoId, amount) in design.ResourceCosts)
        {
            if (amount > 0 && StockOf(colony, info, cargoId) < amount)
                return false;
        }
        return true;
    }

    static int CapacityOf(Entity colony)
    {
        if (!colony.TryGetDataBlob<LogiBaseDB>(out var office))
            return 0;
        return office.Capacity < 0 ? 0 : office.Capacity;
    }

    static bool HasRow(Entity colony, string cargoId)
        => colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy) && policy.Rows.ContainsKey(cargoId);

    static bool TryAddRow(Entity colony, Candidate chosen, int capacity)
    {
        if (!colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
        {
            if (capacity <= 0)
                return false;
            policy = new ColonyMarketPolicyDB();
            colony.SetDataBlob(policy);
        }
        if (policy.Rows.ContainsKey(chosen.CargoId))
            return true;
        if (policy.Rows.Count >= capacity)
            return false;

        // The row sells what is refined above its Max at the seed ask: never at 0 (that gave stock away).
        var faction = FactionOf(colony);
        policy.Rows[chosen.CargoId] = new MarketPolicyRow
        {
            CargoId = chosen.CargoId,
            Min = 0,
            Max = chosen.RawStock + chosen.OutputAmount,
            AutoProduce = false,
            Ask = faction == null ? 0 : Pulsar4X.Energy.EnergyPricing.SeedAsk(colony.Manager?.Game, faction, chosen.CargoId),
            Bid = 0,
        };
        return true;
    }

    static long StockOf(Entity colony, FactionInfoDB info, string cargoId)
    {
        if (info.Data?.CargoGoods == null || !info.Data.CargoGoods.Contains(cargoId))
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

    sealed class Candidate
    {
        public string CargoId = "";
        public string LineId = "";
        public long Stock;
        public long RawStock;
        public long OutputAmount;
        public bool FuelShort;
        public long Batches;
    }
}
