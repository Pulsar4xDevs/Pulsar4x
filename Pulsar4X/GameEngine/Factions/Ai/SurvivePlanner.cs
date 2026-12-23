using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>
    /// Survive is a gate (proposal 5.5): it runs first every pass. The lab runway guard (Q6) takes queued techs off the
    /// most expensive labs until the money lasts the profile's months with the rest running; a colony that eats from stock
    /// and is short of food or water gets a captained freighter on a trade run from the cheapest seller in reach (Q5, Q13:
    /// bought at the seller's ask and carried, nothing made up). While Survive is short, no new research or building starts.
    /// </summary>
    internal sealed class SurvivePlanner : IFactionGoalPlanner
    {
        public FactionGoalType Goal => FactionGoalType.Survive;

        /// <summary>Under this many months of runway even without labs, nothing new is bought or built.</summary>
        internal const double BrokeMonths = 3;

        public double Urgency(FactionAiContext ctx)
        {
            var s = ctx.Situation;
            if (LabsShort(ctx) || s.RunwayWithoutLabs < BrokeMonths || ShortColonies(ctx).Any())
                return 1;
            return 0;
        }

        static bool LabsShort(FactionAiContext ctx)
            => ctx.Situation.LabCostPerMonth > 0 && ctx.Situation.RunwayWithLabs < ctx.Profile.LabRunwayMonths;

        static IEnumerable<ColonySituation> ShortColonies(FactionAiContext ctx)
            => ctx.Situation.Colonies.Where(c => !c.SelfSupplied && c.People > 0 && c.SupplyDays < ctx.Profile.FoodWaterDays);

        public void Plan(FactionAiContext ctx)
        {
            var s = ctx.Situation;
            if (LabsShort(ctx))
                GuardLabs(ctx);
            if (s.RunwayWithoutLabs < BrokeMonths)
            {
                ctx.SurviveActive = true;
                ctx.Note("hold", $"runway {s.RunwayWithoutLabs:0.#} months without labs: nothing new is bought or built");
            }
            RightSizeStaff(ctx);
            foreach (var colony in ShortColonies(ctx).ToList())
            {
                ctx.SurviveActive = true;
                // The shorter need first, so a single freighter carries the one that runs out sooner.
                var needs = new List<(string Cargo, double Days)>
                {
                    (ColonyNeeds.WaterId, colony.WaterDays),
                    (ColonyNeeds.FoodId, colony.FoodDays),
                };
                foreach (var (cargo, days) in needs.OrderBy(n => n.Days))
                {
                    if (days < ctx.Profile.FoodWaterDays)
                        Feed(ctx, colony, cargo, days, colony);
                }
            }
        }

        /// <summary>Runway above this many months lets a colony's staff target go back to Required.</summary>
        internal const double RehireMonths = 2 * BrokeMonths;

        /// <summary>
        /// While broke with no lab running, research staff are wages for nothing: the colony's staff target drops by the
        /// Research tier's demand (the last tier staffed, so the cut falls on the labs). When the runway recovers the
        /// target goes back to Required. Through <see cref="SetStaffTargetCommand"/>, as the player would.
        /// </summary>
        static void RightSizeStaff(FactionAiContext ctx)
        {
            var s = ctx.Situation;
            bool labsIdle = s.LabCostPerMonth == 0 || ctx.LabsStopped;
            foreach (var colony in s.Colonies)
            {
                if (!colony.Colony.TryGetDataBlob<ColonyWorkforceDB>(out var wf))
                    continue;
                if (s.RunwayWithoutLabs < BrokeMonths && labsIdle)
                {
                    long research = wf.RequiredByTier.TryGetValue(StaffTier.Research, out var r) ? r : 0;
                    long target = Math.Max(0, wf.Required - research);
                    if (research <= 0 || (wf.Target is { } t && t <= target))
                        continue;
                    ctx.Issue(colony.Colony, new SetStaffTargetCommand(colony.Colony.Id, target),
                        $"broke ({s.RunwayWithoutLabs:0.#} months) with labs idle: {research} lab staff let go",
                        key: "staff:" + colony.Colony.Id);
                }
                else if (wf.Target != null && s.RunwayWithoutLabs >= RehireMonths)
                {
                    ctx.Issue(colony.Colony, new SetStaffTargetCommand(colony.Colony.Id, null),
                        $"runway {s.RunwayWithoutLabs:0.#} months: staff target back to Required",
                        key: "staff:" + colony.Colony.Id);
                }
            }
        }

        /// <summary>Q6: stop the most expensive running labs until the runway with the rest is long enough.</summary>
        static void GuardLabs(FactionAiContext ctx)
        {
            var s = ctx.Situation;
            decimal net = s.IncomePerMonth - s.OtherSpendPerMonth - s.LabCostPerMonth;
            var running = s.Labs
                .Select(l => (Lab: l, Db: l.TryGetDataBlob<ResearcherDB>(out var researcherDB) ? researcherDB : throw new KeyNotFoundException(nameof(ResearcherDB))))
                .Where(l => l.Db.TechQueue.TryPeek(out _))
                .OrderByDescending(l => l.Db.CostPerDay.GetValue())
                .ThenBy(l => l.Lab.Id)
                .ToList();
            foreach (var (lab, db) in running)
            {
                if (Runway(s.Funds, net) >= ctx.Profile.LabRunwayMonths)
                    break;
                foreach (var techId in db.TechQueue.ToArray())
                {
                    ctx.Issue(lab, new RemoveTechFromQueueCommand(lab.Id, techId),
                        $"lab runway guard: {s.RunwayWithLabs:0.#} months with labs, needs {ctx.Profile.LabRunwayMonths:0.#}",
                        key: "guard:" + lab.Id + ":" + techId);
                }
                net += db.CostPerDay.GetValue() * 30;
                ctx.LabsStopped = true;
            }
        }

        static double Runway(decimal funds, decimal net)
            => net >= 0 ? FactionSituation.NoRunwayLimit : funds <= 0 ? 0 : (double)(funds / -net);

        /// <summary>
        /// A captained ship with a hold, idle or already on this run, carries <paramref name="cargoId"/> from the cheapest
        /// colony in reach that lists it for sale to the short colony (<see cref="TradePairCommand"/>, a ship goal through the gate).
        /// A ship feeding the same colony with a need that lasts at least twice as long is switched to this one.
        /// </summary>
        static void Feed(FactionAiContext ctx, ColonySituation short_, string cargoId, double days, ColonySituation needs)
        {
            var colony = short_.Colony;
            string goodId = ColonyNeeds.Good(colony, cargoId);
            Entity? switchable = null;
            foreach (var ship in ctx.Situation.Ships)
            {
                if (!ship.TryGetDataBlob<GoalsDB>(out var goals) || (goals.GivenGoal ?? goals.ActiveGoal) is not { } goal
                    || goal.Type != GoalType.Trade || goal.DestEntityId != colony.Id)
                    continue;
                if (goal.CargoId == goodId)
                {
                    ctx.Note("freight running", $"{goodId} for {colony.GetDefaultName()} ({days:0} days left)", ship.Id);
                    return;
                }
                double otherDays = goal.CargoId == ColonyNeeds.Good(colony, ColonyNeeds.FoodId) ? needs.FoodDays
                    : goal.CargoId == ColonyNeeds.Good(colony, ColonyNeeds.WaterId) ? needs.WaterDays
                    : double.PositiveInfinity;
                if (switchable == null && otherDays >= 2 * days)
                    switchable = ship;
            }

            var seller = CheapestSeller(ctx, colony, goodId);
            if (seller == null)
            {
                ctx.Note("no seller", $"{goodId} for {colony.GetDefaultName()}: nobody in the system lists it ({days:0} days left)", colony.Id);
                return;
            }
            if (!LocalConstructionProcessor.TryResolve(ctx.Info, goodId, out var good))
                return;
            var freighter = ctx.Situation.Ships.FirstOrDefault(sh => IsIdleHauler(sh, good.CargoTypeID)) ?? switchable;
            if (freighter == null)
            {
                ctx.Note("no freighter", $"{goodId} for {colony.GetDefaultName()}: no idle ship with a hold ({days:0} days left)", colony.Id);
                return;
            }
            ctx.Issue(freighter, new TradePairCommand(freighter.Id, seller.Id, colony.Id, goodId),
                $"{goodId} for {colony.GetDefaultName()}: {days:0} days left, from {seller.GetDefaultName()}",
                key: "feed:" + colony.Id + ":" + goodId + ":" + freighter.Id);
        }

        /// <summary>
        /// A captained, unarmed, idle ship with a store for <paramref name="cargoTypeId"/>. A ship with only a fuel tank (a reaction-drive
        /// belt miner) has storage but no room for food or water, so it is not a hauler.
        /// </summary>
        internal static bool IsIdleHauler(Entity ship, string cargoTypeId)
        {
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var storage) || !storage.TypeStores.ContainsKey(cargoTypeId)
                || ship.HasDataBlob<Pulsar4X.Weapons.FireControlAbilityDB>())
                return false;
            if (!ship.TryGetDataBlob<Pulsar4X.Ships.ShipInfoDB>(out var info) || info.CommanderID < 0)
                return false;
            return FactionAiTools.IsIdle(ship);
        }

        static Entity? CheapestSeller(FactionAiContext ctx, Entity buyer, string goodId)
        {
            if (buyer.Manager is not StarSystem system)
                return null;
            Entity? best = null;
            decimal bestAsk = 0;
            foreach (var seller in system.GetAllEntitiesWithDataBlob<ColonyInfoDB>().OrderBy(c => c.Id))
            {
                if (seller.Id == buyer.Id || !FactionStanceRules.CanTrade(ctx.Game, ctx.Faction.Id, seller.FactionOwnerID))
                    continue;
                if (!MarketBook.TryGet(seller, goodId, out var sell) || sell.Relocation || sell.SellQuantity <= 0 || sell.Ask <= 0)
                    continue;
                if (best == null || sell.Ask < bestAsk)
                {
                    best = seller;
                    bestAsk = sell.Ask;
                }
            }
            return best;
        }
    }
}
