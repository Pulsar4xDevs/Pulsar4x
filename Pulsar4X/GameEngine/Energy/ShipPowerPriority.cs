using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Energy
{
    /// <summary>
    /// One entry in a ship's power priority order (<see cref="EnergyGenAbilityDB.PriorityOrder"/>).
    /// A separate set from the colony's <see cref="PowerPriority"/>: a ship's loads are not the colony
    /// tiers. See docs/plans/ship-power-priority-order.md.
    /// </summary>
    public enum ShipPowerPriority
    {
        /// <summary>
        /// The must-run demand (<see cref="EnergyGenAbilityDB.Demand"/>): crew life support, the warp
        /// bubble and electric drives. Always first and always backed by the batteries.
        /// </summary>
        MustRun = 1,

        /// <summary>Sensors and the other <see cref="PowerConsumerAtb"/> loads (<see cref="EnergyGenAbilityDB.AuxDemand"/>).</summary>
        Loads = 2,

        /// <summary>The batteries cover the shortfall of the entries below this one and above Battery charge.</summary>
        BatteryDischarge = 10,

        /// <summary>The batteries charge from the output left at this place.</summary>
        BatteryCharge = 11,
    }

    /// <summary>The default ship order and the checks on a player's order.</summary>
    public static class ShipPowerPriorityOrder
    {
        /// <summary>
        /// Today's rule: the must-run demand first (batteries cover its shortfall), then charging,
        /// then sensors and other loads on what is left.
        /// </summary>
        public static readonly IReadOnlyList<ShipPowerPriority> Default = new[]
        {
            ShipPowerPriority.MustRun,
            ShipPowerPriority.BatteryDischarge,
            ShipPowerPriority.BatteryCharge,
            ShipPowerPriority.Loads,
        };

        /// <summary>
        /// Null when <paramref name="order"/> holds every entry exactly once with <see cref="ShipPowerPriority.MustRun"/>
        /// first; otherwise why not.
        /// </summary>
        public static string? Refusal(IReadOnlyList<ShipPowerPriority>? order)
        {
            if (order == null)
                return "No priority order given.";
            foreach (var entry in order)
                if (!Enum.IsDefined(typeof(ShipPowerPriority), entry))
                    return $"Unknown ship power priority entry {(int)entry}.";
            var duplicate = order.GroupBy(e => e).FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null)
                return $"{duplicate.Key} is in the priority order more than once.";
            var missing = Default.Where(e => !order.Contains(e)).ToList();
            if (missing.Count > 0)
                return "The priority order is missing " + string.Join(", ", missing) + ".";
            if (order[0] != ShipPowerPriority.MustRun)
                return "Life support and engines must stay first in a ship's priority order.";
            return null;
        }

        public static bool IsValid(IReadOnlyList<ShipPowerPriority>? order) => Refusal(order) == null;
    }
}
