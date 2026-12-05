using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Energy
{
    /// <summary>
    /// One entry in a colony's power priority order (<see cref="ColonyPowerDB.PriorityOrder"/>).
    /// The consumer entries stand for the <see cref="PowerTier"/> of the same name. The two battery
    /// entries are not tiers: <see cref="BatteryDischarge"/> lets the batteries cover a shortfall of
    /// every consumer below it, and <see cref="BatteryCharge"/> charges from what is left at its place.
    /// The reserved <see cref="PowerTier.Charging"/> has no entry (6 is skipped on purpose).
    /// </summary>
    public enum PowerPriority
    {
        LifeSupport = 1,
        Control = 2,
        Storage = 3,
        Industry = 4,
        Mining = 5,
        Research = 7,
        BatteryDischarge = 10,
        BatteryCharge = 11,
    }

    /// <summary>The default order and the checks on a player's order. See docs/plans/power-priority-order.md.</summary>
    public static class PowerPriorityOrder
    {
        /// <summary>
        /// Today's rule: the batteries may cover any tier's shortfall, the tiers are served in
        /// <see cref="PowerTier"/> order, and charging takes only what is left after all demand.
        /// </summary>
        public static readonly IReadOnlyList<PowerPriority> Default = new[]
        {
            PowerPriority.BatteryDischarge,
            PowerPriority.LifeSupport,
            PowerPriority.Control,
            PowerPriority.Storage,
            PowerPriority.Industry,
            PowerPriority.Mining,
            PowerPriority.Research,
            PowerPriority.BatteryCharge,
        };

        /// <summary>Null when <paramref name="order"/> holds every entry exactly once; otherwise why not.</summary>
        public static string? Refusal(IReadOnlyList<PowerPriority>? order)
        {
            if (order == null)
                return "No priority order given.";
            foreach (var entry in order)
                if (!Enum.IsDefined(typeof(PowerPriority), entry))
                    return $"Unknown power priority entry {(int)entry}.";
            var duplicate = order.GroupBy(e => e).FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null)
                return $"{duplicate.Key} is in the priority order more than once.";
            var missing = Default.Where(e => !order.Contains(e)).ToList();
            if (missing.Count > 0)
                return "The priority order is missing " + string.Join(", ", missing) + ".";
            return null;
        }

        public static bool IsValid(IReadOnlyList<PowerPriority>? order) => Refusal(order) == null;

        /// <summary>The tier a consumer entry serves; null for the two battery entries.</summary>
        public static PowerTier? TierOf(PowerPriority entry) => entry switch
        {
            PowerPriority.LifeSupport => PowerTier.LifeSupport,
            PowerPriority.Control => PowerTier.Control,
            PowerPriority.Storage => PowerTier.Storage,
            PowerPriority.Industry => PowerTier.Industry,
            PowerPriority.Mining => PowerTier.Mining,
            PowerPriority.Research => PowerTier.Research,
            _ => null,
        };
    }
}
