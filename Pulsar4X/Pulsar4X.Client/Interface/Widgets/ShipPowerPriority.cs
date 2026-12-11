using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// The ship power priority order for the ship Power tab (ImGui-free): the order shown, the load groups each
/// entry covers, and the <see cref="SetShipPowerPriorityCommand"/> a drag-and-drop move sends. The ship twin of
/// <see cref="ColonyPowerPriority"/>, kept apart because the entries, view and command differ and the must-run
/// entry is pinned first. See docs/plans/ship-power-priority-order.md.
/// </summary>
public static class ShipPowerPriority
{
    /// <summary>The engine's default order (ShipPowerPriorityOrder.Default): today's dispatch.</summary>
    public static readonly IReadOnlyList<ShipPowerPriorityEntry> Default = new[]
    {
        ShipPowerPriorityEntry.MustRun,
        ShipPowerPriorityEntry.BatteryDischarge,
        ShipPowerPriorityEntry.BatteryCharge,
        ShipPowerPriorityEntry.Loads,
    };

    /// <summary>The view's order when it holds every entry once with MustRun first; otherwise the default (as the engine reads it).</summary>
    public static IReadOnlyList<ShipPowerPriorityEntry> Order(ShipPowerView power)
    {
        var order = power.PriorityOrder;
        bool valid = order.Count == Default.Count && Default.All(e => order.Count(o => o == e) == 1)
            && order[0] == ShipPowerPriorityEntry.MustRun;
        return valid ? order : Default;
    }

    public static bool IsDefault(IReadOnlyList<ShipPowerPriorityEntry> order) => order.SequenceEqual(Default);

    /// <summary>
    /// The order with the entry at <paramref name="from"/> moved to <paramref name="to"/>; null when that changes
    /// nothing, or would move the pinned must-run row or put anything above it.
    /// </summary>
    public static List<ShipPowerPriorityEntry>? Move(IReadOnlyList<ShipPowerPriorityEntry> order, int from, int to)
    {
        if (from == 0 || to == 0)
            return null;
        var moved = order.ToList();
        return ShipDesignUi.MoveItem(moved, from, to) ? moved : null;
    }

    /// <summary>The command for a drag from row <paramref name="from"/> to row <paramref name="to"/>; null when nothing moves.</summary>
    public static SetShipPowerPriorityCommand? MoveCommand(int shipId, IReadOnlyList<ShipPowerPriorityEntry> order, int from, int to)
        => Move(order, from, to) is { } moved ? new SetShipPowerPriorityCommand(shipId, moved) : null;

    public static string Name(ShipPowerPriorityEntry entry) => entry switch
    {
        ShipPowerPriorityEntry.MustRun => "Life support and engines",
        ShipPowerPriorityEntry.Loads => "Sensors and other loads",
        ShipPowerPriorityEntry.BatteryDischarge => "Battery discharge",
        ShipPowerPriorityEntry.BatteryCharge => "Battery charge",
        _ => entry.ToString(),
    };

    public static bool IsBattery(ShipPowerPriorityEntry entry)
        => entry is ShipPowerPriorityEntry.BatteryDischarge or ShipPowerPriorityEntry.BatteryCharge;

    /// <summary>
    /// The view's load groups a consumer entry covers: life support and engines and warp for MustRun, sensors and
    /// other loads for Loads. Miners draw per dig after the whole order and belong to no entry.
    /// </summary>
    public static List<ShipPowerLoadGroup> Groups(ShipPowerView power, ShipPowerPriorityEntry entry)
    {
        string[] kinds = entry switch
        {
            ShipPowerPriorityEntry.MustRun => new[] { "Life support", "Engines and warp" },
            ShipPowerPriorityEntry.Loads => new[] { "Sensors", "Other loads" },
            _ => Array.Empty<string>(),
        };
        return power.LoadGroups.Where(g => kinds.Contains(g.Kind)).ToList();
    }

    /// <summary>True when the batteries back the sensors and other loads: Battery discharge above them and Battery charge below.</summary>
    public static bool LoadsBackedByBatteries(IReadOnlyList<ShipPowerPriorityEntry> order)
    {
        var list = order.ToList();
        int loads = list.IndexOf(ShipPowerPriorityEntry.Loads);
        return list.IndexOf(ShipPowerPriorityEntry.BatteryDischarge) < loads
            && list.IndexOf(ShipPowerPriorityEntry.BatteryCharge) > loads;
    }
}
