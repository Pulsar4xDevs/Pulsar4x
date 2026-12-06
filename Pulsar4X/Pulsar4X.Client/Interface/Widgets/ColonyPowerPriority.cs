using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// One line of the Power tab's priority list, top first. A consumer entry carries its tier row and the
/// consumers in that tier; the two battery entries carry neither. Tier is null for a consumer entry
/// the view has no tier row for.
/// </summary>
public sealed record ColonyPowerPriorityGroup(
    PowerPriorityEntry? Entry,
    string Name,
    ColonyPowerTierRow? Tier,
    IReadOnlyList<ColonyPowerConsumerRow> Consumers)
{
    public bool IsBattery => Entry is PowerPriorityEntry.BatteryDischarge or PowerPriorityEntry.BatteryCharge;
}

/// <summary>
/// The colony power priority order for the Power tab (ImGui-free): the order shown, the rows grouped in
/// that order, and the <see cref="SetPowerPriorityCommand"/> a drag-and-drop move sends.
/// See docs/plans/power-priority-order.md.
/// </summary>
public static class ColonyPowerPriority
{
    /// <summary>The engine's default order (PowerPriorityOrder.Default): today's dispatch.</summary>
    public static readonly IReadOnlyList<PowerPriorityEntry> Default = new[]
    {
        PowerPriorityEntry.BatteryDischarge,
        PowerPriorityEntry.LifeSupport,
        PowerPriorityEntry.Control,
        PowerPriorityEntry.Storage,
        PowerPriorityEntry.Industry,
        PowerPriorityEntry.Mining,
        PowerPriorityEntry.Research,
        PowerPriorityEntry.BatteryCharge,
    };

    /// <summary>The view's order when it holds every entry exactly once; otherwise the default (as the engine reads it).</summary>
    public static IReadOnlyList<PowerPriorityEntry> Order(ColonyPowerView power)
    {
        var order = power.PriorityOrder;
        bool valid = order.Count == Default.Count && Default.All(e => order.Count(o => o == e) == 1);
        return valid ? order : Default;
    }

    public static bool IsDefault(IReadOnlyList<PowerPriorityEntry> order) => order.SequenceEqual(Default);

    /// <summary>The order with the entry at <paramref name="from"/> moved to <paramref name="to"/>; null when that changes nothing.</summary>
    public static List<PowerPriorityEntry>? Move(IReadOnlyList<PowerPriorityEntry> order, int from, int to)
    {
        var moved = order.ToList();
        return ShipDesignUi.MoveItem(moved, from, to) ? moved : null;
    }

    /// <summary>The command for a drag from row <paramref name="from"/> to row <paramref name="to"/>; null when nothing moves.</summary>
    public static SetPowerPriorityCommand? MoveCommand(int colonyId, IReadOnlyList<PowerPriorityEntry> order, int from, int to)
        => Move(order, from, to) is { } moved ? new SetPowerPriorityCommand(colonyId, moved) : null;

    /// <summary>The tier name the projector uses ("Life support"), or the battery entry's name.</summary>
    public static string Name(PowerPriorityEntry entry) => entry switch
    {
        PowerPriorityEntry.LifeSupport => "Life support",
        PowerPriorityEntry.BatteryDischarge => "Battery discharge",
        PowerPriorityEntry.BatteryCharge => "Battery charge",
        _ => entry.ToString(),
    };

    /// <summary>
    /// One group per entry of <paramref name="order"/>, in that order, each consumer entry with its tier row
    /// (TierRank = the entry's value) and its consumers. A tier with demand that is not an entry (the reserved
    /// Charging tier) follows with a null Entry: the engine serves it from what is left after the whole order.
    /// </summary>
    public static List<ColonyPowerPriorityGroup> Groups(ColonyPowerView power, IReadOnlyList<PowerPriorityEntry> order)
    {
        var groups = new List<ColonyPowerPriorityGroup>();
        foreach (var entry in order)
        {
            if (entry is PowerPriorityEntry.BatteryDischarge or PowerPriorityEntry.BatteryCharge)
            {
                groups.Add(new ColonyPowerPriorityGroup(entry, Name(entry), null, Array.Empty<ColonyPowerConsumerRow>()));
                continue;
            }
            int rank = (int)entry;
            groups.Add(new ColonyPowerPriorityGroup(entry, Name(entry),
                power.Tiers.FirstOrDefault(t => t.TierRank == rank),
                power.Consumers.Where(c => c.TierRank == rank).ToList()));
        }
        foreach (var tier in power.Tiers.Where(t => order.All(e => (int)e != t.TierRank)).OrderBy(t => t.TierRank))
        {
            var consumers = power.Consumers.Where(c => c.TierRank == tier.TierRank).ToList();
            if (tier.Demand_kW > 0 || consumers.Count > 0)
                groups.Add(new ColonyPowerPriorityGroup(null, tier.Tier, tier, consumers));
        }
        return groups;
    }
}
