using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Events;

namespace Pulsar4X.Engine
{
    /// <summary>
    /// How much long-game data is kept (backlog item 10, <c>docs/plans/data-retention.md</c>).
    /// Saved with <see cref="GameSettings"/>; a save from before this loads the defaults.
    /// </summary>
    public class DataRetentionSettings
    {
        /// <summary>A colony's daily power samples (<see cref="Pulsar4X.Energy.ColonyPowerDB.History"/>) and their rollups.</summary>
        public HistoryRetention ColonyPowerHistory { get; set; } = new();

        /// <summary>
        /// Each office's price buckets per good (<see cref="Pulsar4X.Logistics.LogiBaseDB.PriceHistory"/>) and their rollups.
        /// The daily tier counts buckets (days with a trade or quote), so it always covers at least that many calendar days.
        /// Keep it at least <see cref="Pulsar4X.Logistics.MarketRotation.FillWindowDays"/>: NPC listing rotation reads recent fills from it.
        /// </summary>
        public HistoryRetention MarketPriceHistory { get; set; } = new();

        /// <summary>Every faction's event log, and the space master's.</summary>
        public EventLogRetention EventLog { get; set; } = new();

        /// <summary>Every ship, fleet and colony log book (<see cref="GameEngine.Engine.Orders.ShipLogDB"/>).</summary>
        public ShipLogRetention ShipLog { get; set; } = new();

        public const int DefaultForgetDestroyedContactDays = 365;

        /// <summary>
        /// A faction forgets its sensor contact on an entity that no longer exists (destroyed, not moved to another system)
        /// this many days after it last detected it (<see cref="Pulsar4X.Sensors.SensorContactRetention"/>). 0 never forgets.
        /// </summary>
        public int ForgetDestroyedContactDays { get; set; } = DefaultForgetDestroyedContactDays;
    }

    /// <summary>
    /// Tier sizes of a <see cref="Pulsar4X.DataStructures.TieredHistory{T}"/>. A sample past a tier's limit is
    /// rolled into the next coarser tier; a yearly sample past its limit is dropped. 0 keeps nothing in that tier.
    /// </summary>
    public class HistoryRetention
    {
        public const int DefaultDailyDays = 90;
        public const int DefaultWeeklyWeeks = 104;
        public const int DefaultMonthlyMonths = 120;
        public const int DefaultYearlyYears = 200;

        /// <summary>Days kept one sample per day.</summary>
        public int DailyDays { get; set; } = DefaultDailyDays;

        /// <summary>Weeks (Monday to Sunday) kept one sample per week after the daily tier.</summary>
        public int WeeklyWeeks { get; set; } = DefaultWeeklyWeeks;

        /// <summary>Calendar months kept one sample per month after the weekly tier.</summary>
        public int MonthlyMonths { get; set; } = DefaultMonthlyMonths;

        /// <summary>Calendar years kept one sample per year after the monthly tier. Older years are dropped.</summary>
        public int YearlyYears { get; set; } = DefaultYearlyYears;
    }

    /// <summary>
    /// What one log book keeps. Routine lines are the ones written even when they repeat the last line (a colony's
    /// industry and market lines); they have their own, shorter limits. The count is held on every line added (the
    /// oldest of that group goes); the age is checked on the first line of each new day. 0 is no limit.
    /// </summary>
    public class ShipLogRetention
    {
        public const int DefaultMaxLines = 500;
        public const int DefaultMaxAgeDays = 730;
        public const int DefaultRoutineMaxLines = 200;
        public const int DefaultRoutineMaxAgeDays = 365;

        public int MaxLines { get; set; } = DefaultMaxLines;
        public int MaxAgeDays { get; set; } = DefaultMaxAgeDays;
        public int RoutineMaxLines { get; set; } = DefaultRoutineMaxLines;
        public int RoutineMaxAgeDays { get; set; } = DefaultRoutineMaxAgeDays;
    }

    /// <summary>The most a log keeps of one event type: a count, an age in days, or both. 0 is no limit.</summary>
    public class EventLogLimit
    {
        public int MaxCount { get; set; }
        public int MaxAgeDays { get; set; }

        public EventLogLimit() { }

        public EventLogLimit(int maxCount, int maxAgeDays)
        {
            MaxCount = maxCount;
            MaxAgeDays = maxAgeDays;
        }
    }

    /// <summary>
    /// Per-type event log limits. A type not in <see cref="PerType"/> uses <see cref="DefaultMaxCount"/> and
    /// <see cref="DefaultMaxAgeDays"/>. The count is held on every append (the oldest of that type goes); the
    /// age is checked on the first append of each new day.
    /// </summary>
    public class EventLogRetention
    {
        public const int DefaultMaxCountPerType = 1000;
        public const int DefaultMaxAgeDaysPerType = 3650;

        public int DefaultMaxCount { get; set; } = DefaultMaxCountPerType;
        public int DefaultMaxAgeDays { get; set; } = DefaultMaxAgeDaysPerType;

        /// <summary>
        /// Routine, repeating types keep less. Replace on load, so a save's table is not merged into these defaults.
        /// </summary>
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public Dictionary<EventType, EventLogLimit> PerType { get; set; } = new()
        {
            { EventType.MarketTradeSettled, new EventLogLimit(200, 90) },
            { EventType.FactionAiDecision, new EventLogLimit(400, 180) },
            { EventType.MarketTradesSummary, new EventLogLimit(365, 365) },
            { EventType.TargetHit, new EventLogLimit(500, 365) },
            { EventType.TargetMissed, new EventLogLimit(500, 365) },
            { EventType.SOIChanged, new EventLogLimit(500, 365) },
            { EventType.OrdersCompleted, new EventLogLimit(500, 365) },
            { EventType.ContactGained, new EventLogLimit(500, 365) },
            { EventType.MissileShotDown, new EventLogLimit(500, 365) },
            { EventType.BeingPainted, new EventLogLimit(500, 365) },
            { EventType.TrackedContactAlert, new EventLogLimit(500, 365) },
            { EventType.ContactTrackLost, new EventLogLimit(500, 365) },
        };

        public int MaxCountFor(EventType type)
            => PerType != null && PerType.TryGetValue(type, out var limit) && limit != null ? limit.MaxCount : DefaultMaxCount;

        public int MaxAgeDaysFor(EventType type)
            => PerType != null && PerType.TryGetValue(type, out var limit) && limit != null ? limit.MaxAgeDays : DefaultMaxAgeDays;
    }
}
