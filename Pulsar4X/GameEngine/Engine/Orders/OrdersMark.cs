using System;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.People;

namespace GameEngine.Engine.Orders;

/// <summary>
/// What a client can see of a unit's orders after an agent pass: its goals, its order lines and its log. An OrdersChanged
/// makes every client of the faction take a new copy of the whole fleet tree, so a pass that left all this alone is silent.
/// </summary>
internal readonly record struct OrdersMark(
    string? ActiveId, string? GivenId, GoalStatus Status, string? Message, bool Cancelled, bool Initiative,
    string? CargoId, int SourceId, int DestId, int HandedDown, string Why, ShipLogEntry? LastLogLine, int Lines)
{
    /// <summary>
    /// True when the unit's orders are not as the last OrdersChanged showed them, and takes note of them. Also true for a
    /// colony (its planners change listings and jobs that are not on the goal), for a commander (the goals are on what they
    /// command) and for a unit with no goals.
    /// </summary>
    public static bool Changed(Entity unit)
    {
        if (!unit.TryGetDataBlob<GoalsDB>(out var goals) || unit.HasDataBlob<ColonyInfoDB>() || unit.HasDataBlob<CommanderDB>())
            return true;

        var mark = Of(unit, goals);
        if (goals.Published == mark)
            return false;
        goals.Published = mark;
        return true;
    }

    /// <summary>Somebody else is publishing this unit's orders, perhaps in the middle of a pass: the next pass speaks up again.</summary>
    public static void Forget(Entity unit)
    {
        if (unit.TryGetDataBlob<GoalsDB>(out var goals))
            goals.Published = null;
    }

    static OrdersMark Of(Entity unit, GoalsDB goals)
    {
        var lines = new HashCode();
        if (unit.TryGetDataBlob<ActionQueueDB>(out var queue))
        {
            foreach (var action in queue.ActionList)
            {
                lines.Add(action.CmdID);
                lines.Add(action.Status);
                lines.Add(action.PauseOnAction);
                lines.Add(action.IsWaiting);
                lines.Add(action.StatusText);
            }
        }
        var lastLine = unit.TryGetDataBlob<ShipLogDB>(out var log) ? log.Entries.LastOrDefault() : null;
        var goal = goals.ActiveGoal;
        return new OrdersMark(goal?.Id, goals.GivenGoal?.Id, goal?.Status ?? default, goal?.Message, goal?.PlayerCancelled ?? false,
            goals.CaptainsInitiative, goal?.CargoId, goal?.SourceEntityId ?? -1, goal?.DestEntityId ?? -1,
            goals.HandedDown, GoalMemory.Why(unit, goals, unit.StarSysDateTime), lastLine, lines.ToHashCode());
    }
}
