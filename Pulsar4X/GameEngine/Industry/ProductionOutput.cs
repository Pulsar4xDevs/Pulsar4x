using System;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Industry
{
    /// <summary>
    /// What a colony's industry finished, per item, by calendar month (the warehouse's "produced last month"
    /// hint for the industry head). Counted when a job's item completes; the month rolls on the first record in
    /// a later month, as the monthly wages do (<see cref="FactionSpending.SettleMonth"/>). A month with nothing
    /// made counts as 0.
    /// </summary>
    public static class ProductionOutput
    {
        /// <summary>Units one completion of <paramref name="design"/> adds to the stores: a refined batch's output, or one component. 0 for others (ships, refits, recycling, sifting).</summary>
        public static long UnitsPerCompletion(IConstructableDesign design)
            => design switch
            {
                ProcessedMaterial material when !Sifting.IsSifting(material) => (long)material.OutputAmount,
                ComponentDesign => 1,
                _ => 0,
            };

        public static void Record(IndustryAbilityDB db, DateTime at, IConstructableDesign design)
            => Record(db, at, design.UniqueID, UnitsPerCompletion(design));

        public static void Record(IndustryAbilityDB db, DateTime at, string itemId, long units)
        {
            if (units <= 0 || string.IsNullOrEmpty(itemId))
                return;
            var month = FactionSpending.MonthStart(at);
            if (db.OutputMonth is not { } counted)
                db.OutputMonth = month;
            else if (counted < month)
            {
                db.OutputLastMonth = counted.AddMonths(1) == month ? db.OutputThisMonth : new Dictionary<string, long>();
                db.OutputThisMonth = new Dictionary<string, long>();
                db.OutputMonth = month;
            }
            db.OutputThisMonth.TryGetValue(itemId, out long had);
            db.OutputThisMonth[itemId] = had + units;
        }

        /// <summary>
        /// Units finished per item in the calendar month before <paramref name="at"/>'s. Read-only: a month with no
        /// record since is rolled here as it would be on the next record.
        /// </summary>
        public static IReadOnlyDictionary<string, long> LastMonth(IndustryAbilityDB? db, DateTime at)
        {
            if (db?.OutputMonth is not { } counted)
                return new Dictionary<string, long>();
            var month = FactionSpending.MonthStart(at);
            if (counted >= month)
                return db.OutputLastMonth;
            if (counted.AddMonths(1) == month)
                return db.OutputThisMonth;
            return new Dictionary<string, long>();
        }
    }
}
