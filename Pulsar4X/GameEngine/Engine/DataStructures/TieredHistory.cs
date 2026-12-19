using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Engine;

namespace Pulsar4X.DataStructures
{
    /// <summary>A sample a <see cref="TieredHistory{T}"/> can roll up into a coarser one.</summary>
    public interface IRollupSample<T> where T : IRollupSample<T>
    {
        /// <summary>The sample's day; for a rolled sample, its first day.</summary>
        DateTime Date { get; }

        /// <summary>
        /// One sample for <paramref name="older"/> (standing for <paramref name="olderDays"/> days) followed by
        /// <paramref name="newer"/> (<paramref name="newerDays"/> days), dated <paramref name="older"/>'s date.
        /// Each field takes its series' aggregate: a day-weighted mean for a rate, the newer value for a level,
        /// the sum for a total, and so on.
        /// </summary>
        static abstract T Rollup(T older, int olderDays, T newer, int newerDays);
    }

    /// <summary>One sample in a coarse tier and the number of days it stands for.</summary>
    public sealed record RolledSample<T>(T Value, int Days) where T : IRollupSample<T>;

    /// <summary>
    /// A time series kept at falling resolution: one sample per day, then per week, month and year, each
    /// tier capped by a <see cref="HistoryRetention"/>. The tiers do not overlap and run oldest first:
    /// <see cref="Yearly"/>, <see cref="Monthly"/>, <see cref="Weekly"/>, <see cref="Daily"/>.
    /// The owner appends to <see cref="Daily"/> and then calls <see cref="Trim"/>.
    /// </summary>
    public class TieredHistory<T> where T : IRollupSample<T>
    {
        /// <summary>One sample per day, oldest first.</summary>
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<T> Daily { get; internal set; } = new();

        /// <summary>One sample per week (weeks start on Monday), oldest first.</summary>
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<RolledSample<T>> Weekly { get; internal set; } = new();

        /// <summary>One sample per calendar month, oldest first.</summary>
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<RolledSample<T>> Monthly { get; internal set; } = new();

        /// <summary>One sample per calendar year, oldest first.</summary>
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<RolledSample<T>> Yearly { get; internal set; } = new();

        public TieredHistory() { }

        /// <summary>A copy. The samples are shared, so <typeparamref name="T"/> should be immutable.</summary>
        public TieredHistory(TieredHistory<T> other)
        {
            Daily = other.Daily == null ? new() : new List<T>(other.Daily);
            Weekly = other.Weekly == null ? new() : new List<RolledSample<T>>(other.Weekly);
            Monthly = other.Monthly == null ? new() : new List<RolledSample<T>>(other.Monthly);
            Yearly = other.Yearly == null ? new() : new List<RolledSample<T>>(other.Yearly);
        }

        /// <summary>
        /// Rolls what is past each tier's limit into the next coarser tier, oldest first, and drops yearly
        /// samples past <see cref="HistoryRetention.YearlyYears"/>. A negative limit counts as 0.
        /// </summary>
        public void Trim(HistoryRetention limits)
        {
            Daily ??= new();
            Weekly ??= new();
            Monthly ??= new();
            Yearly ??= new();

            int over = Daily.Count - Math.Max(0, limits.DailyDays);
            for (int i = 0; i < over; i++)
                Fold(Weekly, Daily[i], 1, WeekStart);
            if (over > 0)
                Daily.RemoveRange(0, over);

            over = Weekly.Count - Math.Max(0, limits.WeeklyWeeks);
            for (int i = 0; i < over; i++)
                Fold(Monthly, Weekly[i].Value, Weekly[i].Days, MonthStart);
            if (over > 0)
                Weekly.RemoveRange(0, over);

            over = Monthly.Count - Math.Max(0, limits.MonthlyMonths);
            for (int i = 0; i < over; i++)
                Fold(Yearly, Monthly[i].Value, Monthly[i].Days, YearStart);
            if (over > 0)
                Monthly.RemoveRange(0, over);

            over = Yearly.Count - Math.Max(0, limits.YearlyYears);
            if (over > 0)
                Yearly.RemoveRange(0, over);
        }

        /// <summary>Adds the sample to the tier's last entry when it falls in the same period, else starts a new entry.</summary>
        static void Fold(List<RolledSample<T>> tier, T value, int days, Func<DateTime, DateTime> periodStart)
        {
            if (tier.Count > 0)
            {
                var last = tier[tier.Count - 1];
                if (periodStart(last.Value.Date) == periodStart(value.Date))
                {
                    tier[tier.Count - 1] = new RolledSample<T>(T.Rollup(last.Value, last.Days, value, days), last.Days + days);
                    return;
                }
            }
            tier.Add(new RolledSample<T>(value, days));
        }

        internal static DateTime WeekStart(DateTime date)
            => date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

        internal static DateTime MonthStart(DateTime date) => new(date.Year, date.Month, 1);

        internal static DateTime YearStart(DateTime date) => new(date.Year, 1, 1);
    }
}
