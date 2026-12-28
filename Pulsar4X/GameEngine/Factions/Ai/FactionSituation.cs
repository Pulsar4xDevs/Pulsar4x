using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Industry;
using Pulsar4X.Ships;
using Pulsar4X.Technology;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>A colony as the brain sees it at the start of a pass.</summary>
    public sealed class ColonySituation
    {
        public Entity Colony = null!;
        public long People;
        /// <summary>A colony-cost-0 world (Earth): its own Water Works and farms supply it, so the survive guard leaves it to them.</summary>
        public bool Habitable;
        public double FoodPerDay;
        public double WaterPerDay;
        /// <summary>Days of stock at today's use; <see cref="double.PositiveInfinity"/> when nothing is eaten.</summary>
        public double FoodDays;
        public double WaterDays;
        public long MaxPopulation;

        public double SupplyDays => Math.Min(FoodDays, WaterDays);
    }

    /// <summary>
    /// The numbers every planner reads, built once per pass from existing aggregates (proposal section 5.3). Read-only:
    /// building it changes nothing in the game.
    /// </summary>
    public sealed class FactionSituation
    {
        /// <summary>Months of history the money signals average over.</summary>
        public const int HistoryMonths = 3;

        public DateTime Now;
        public decimal Funds;
        /// <summary>Average monthly income over the last <see cref="HistoryMonths"/> months (tax, trade, wages received).</summary>
        public decimal IncomePerMonth;
        /// <summary>Average monthly spending other than research over the same months.</summary>
        public decimal OtherSpendPerMonth;
        /// <summary>What the labs that are researching now cost a month (their daily cost × 30).</summary>
        public decimal LabCostPerMonth;
        /// <summary>Months the funds last at the current rate with the labs running, and without them. 999 when the money is not falling.</summary>
        public double RunwayWithLabs;
        public double RunwayWithoutLabs;

        public List<ColonySituation> Colonies = new();
        /// <summary>The faction's labs in id order.</summary>
        public List<Entity> Labs = new();
        /// <summary>The faction's ships in id order (wrecks excluded).</summary>
        public List<Entity> Ships = new();
        /// <summary>Hostile ships in a system where the faction has a colony, in id order.</summary>
        public List<Entity> Threats = new();
        public double DaysSinceStart;

        public const double NoRunwayLimit = 999;

        public static FactionSituation Build(Game game, Entity faction, FactionInfoDB info, FactionAiDB db, DateTime now)
        {
            var s = new FactionSituation { Now = now, Funds = info.Money.GetCurrentFunds(), DaysSinceStart = (now - db.Started).TotalDays };

            // Money: full billed months only. The ledger books wages, staff wages, research and tax on the 1st.
            var monthStart = new DateTime(now.Year, now.Month, 1);
            var from = monthStart.AddMonths(-HistoryMonths);
            decimal income = 0, other = 0;
            int months = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in info.Money.GetAllTransactions())
            {
                if (t.Date < from || t.Date >= monthStart)
                    continue;
                if (t.Category is TransactionCategory.InitialInvestment or TransactionCategory.Charter)
                    continue;
                seen.Add(t.Month);
                if (t.Amount > 0)
                    income += t.Amount;
                else if (t.Category != TransactionCategory.Research)
                    other += -t.Amount;
            }
            months = Math.Max(1, seen.Count);
            s.IncomePerMonth = income / months;
            s.OtherSpendPerMonth = other / months;

            foreach (var lab in NpcGeoPlan.Labs(game, faction.Id))
            {
                s.Labs.Add(lab);
                if (!lab.TryGetDataBlob<ResearcherDB>(out var r)) throw new KeyNotFoundException(nameof(ResearcherDB));
                if (r.TechQueue.TryPeek(out _))
                    s.LabCostPerMonth += r.CostPerDay.GetValue() * 30;
            }
            s.RunwayWithLabs = Runway(s.Funds, s.IncomePerMonth - s.OtherSpendPerMonth - s.LabCostPerMonth);
            s.RunwayWithoutLabs = Runway(s.Funds, s.IncomePerMonth - s.OtherSpendPerMonth);

            foreach (var colony in info.Colonies.Where(c => c != null && c.IsValid).OrderBy(c => c.Id))
            {
                var cs = new ColonySituation
                {
                    Colony = colony,
                    People = ColonyNeeds.People(colony),
                    Habitable = ColonyNeeds.Habitable(colony),
                    FoodPerDay = ColonyNeeds.FoodPerDay(colony),
                    WaterPerDay = ColonyNeeds.WaterPerDay(colony),
                };
                cs.FoodDays = cs.FoodPerDay > 0 ? ColonyNeeds.Stock(colony, ColonyNeeds.FoodId) / cs.FoodPerDay : double.PositiveInfinity;
                // The farms drink too (1 kg of water for each kg of food grown): counted, or the stock runs out well before the guard expects.
                double waterUse = ColonyNeeds.WaterUsePerDay(colony);
                cs.WaterDays = waterUse > 0 ? ColonyNeeds.Stock(colony, ColonyNeeds.WaterId) / waterUse : double.PositiveInfinity;
                if (colony.TryGetDataBlob<ColonyLifeSupportDB>(out var life))
                    cs.MaxPopulation = life.MaxPopulation;
                s.Colonies.Add(cs);
            }

            var colonySystems = new HashSet<string>(s.Colonies.Select(c => c.Colony.Manager?.ManagerID ?? "").Where(id => id.Length > 0), StringComparer.Ordinal);
            foreach (var system in game.Systems.OrderBy(x => x.ID, StringComparer.Ordinal))
            {
                foreach (var ship in system.GetAllEntitiesWithDataBlob<ShipInfoDB>().OrderBy(e => e.Id))
                {
                    if (!ship.IsValid)
                        continue;
                    if (ship.FactionOwnerID == faction.Id)
                    {
                        if (!Pulsar4X.Salvage.Wrecks.IsWreck(ship))
                            s.Ships.Add(ship);
                    }
                    else if (colonySystems.Contains(system.ID) && IsHostile(game, info, ship.FactionOwnerID) && !Pulsar4X.Salvage.Wrecks.IsWreck(ship))
                        s.Threats.Add(ship);
                }
            }
            return s;
        }

        static double Runway(decimal funds, decimal netPerMonth)
        {
            if (netPerMonth >= 0)
                return NoRunwayLimit;
            if (funds <= 0)
                return 0;
            return Math.Min(NoRunwayLimit, (double)(funds / -netPerMonth));
        }

        /// <summary>The faction's own stance toward <paramref name="otherId"/> is Hostile; a missing entry means Hostile, as the stance rules read it.</summary>
        internal static bool IsHostile(Game game, FactionInfoDB info, int otherId)
            => otherId != game.GameMasterFaction?.Id
               && (!info.Stances.TryGetValue(otherId, out var stance) || stance == Pulsar4X.Api.FactionStance.Hostile);
    }
}
