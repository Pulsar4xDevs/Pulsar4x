using System;
using System.Collections.Generic;
using GameEngine.People;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Fleets;
using Pulsar4X.Movement;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace GameEngine.Engine.Orders;

/// <summary>
/// How far an issued goal may reach from <c>TargetEntityID</c> (docs/plans/bridge-levels-review.md). Survey reach is Body, Well,
/// System or Neighbor (Sector level); trade reach is one step wider, up to <see cref="Sector"/>.
/// </summary>
public enum CommandSpanKind
{
    Body,
    Well,
    System,
    /// <summary>This star system and systems one known jump away: System-level trade, Sector-level survey.</summary>
    Neighbor,
    /// <summary>This star system and systems up to two known jumps away: Sector-level trade only.</summary>
    Sector,
}

/// <summary>
/// Reach read from <see cref="CommandGate"/>: a ship or fleet's survey reach is its command level's (Ship this body, Well this well,
/// System this system, Sector one jump beyond). A colony keeps its admin office's reading.
/// </summary>
public static class CommandSpan
{
    public static CommandSpanKind FromAdminLevel(AdminLevel level) => level switch
    {
        AdminLevel.Colony or AdminLevel.Planet or AdminLevel.SOI => CommandSpanKind.Well,
        AdminLevel.System or AdminLevel.Sector or AdminLevel.Empire => CommandSpanKind.System,
        _ => CommandSpanKind.Body,
    };

    /// <summary>
    /// The hardware: a ship or fleet reads the Flag Bridge that runs it (its own, the flagship's or the HQ's), as a survey reach; Body
    /// without one. A colony reads its widest admin seat.
    /// </summary>
    public static CommandSpanKind Of(Entity unit)
    {
        if (unit == null)
            return CommandSpanKind.Body;
        if (unit.HasDataBlob<ShipInfoDB>() || unit.HasDataBlob<FleetDB>())
        {
            Entity? holder = unit.HasDataBlob<FleetDB>() ? CommandGate.FlagshipOf(unit) ?? CommandGate.HeadquartersOf(unit) : unit;
            if (holder == null)
                return CommandSpanKind.Body;
            return CommandGate.SurveyReach(CommandGate.LevelOf(CommandGate.FlagBridgeOf(holder).mounted));
        }
        if (!unit.TryGetDataBlob<AdminSpaceDB>(out var admin))
            return CommandSpanKind.Body;
        var max = AdminLevel.Ship;
        bool any = false;
        foreach (var seat in admin.CommanderSeats)
        {
            any = true;
            if (seat.SeatType > max)
                max = seat.SeatType;
        }
        return any ? FromAdminLevel(max) : CommandSpanKind.Body;
    }

    /// <summary>
    /// Survey reach of a ship or fleet: its command level (<see cref="CommandGate.LevelOf"/>), with every fleet above as a ceiling.
    /// A colony keeps the hardware reading.
    /// </summary>
    public static CommandSpanKind Effective(Entity unit)
    {
        if (unit == null)
            return CommandSpanKind.Body;
        if (!unit.HasDataBlob<ShipInfoDB>() && !unit.HasDataBlob<FleetDB>() && !CommandGate.IsCreature(unit))
            return Of(unit);
        return CommandGate.SurveyReach(CommandGate.LevelOf(unit));
    }

    /// <summary>True for a reach that crosses jump points (Neighbor and Sector).</summary>
    public static bool CrossesJumps(CommandSpanKind span) => span >= CommandSpanKind.Neighbor;

    /// <summary>
    /// One line: the level, who runs the unit and what limits it. "Ship. The captain runs this ship."
    /// "Well. Flag Officer Lieutenant Ito runs the fleet. Fleet reach: Well, limited by Flag Officer rank 3; needs rank 6 for System."
    /// </summary>
    public static string Describe(Entity unit)
    {
        if (unit == null)
            return "";
        if (CommandGate.IsAutomated(unit))
            return Pulsar4X.Api.CrewText.AutomatedSpan;
        var state = CommandGate.StateOf(unit);
        return state.Limit.Length == 0 ? state.Line : state.Line + " " + state.Limit;
    }

    /// <summary>What to change so survey reach grows to <paramref name="wanted"/>. Null when it already does.</summary>
    public static string? Fix(Entity unit, CommandSpanKind wanted)
    {
        if (unit == null)
            return null;
        if (CommandGate.IsAutomated(unit))
            return wanted > CommandSpanKind.Body ? Pulsar4X.Api.CrewText.AutomatedSpan : null;
        if (Effective(unit) >= wanted)
            return null;
        var level = CommandGate.LevelOf(unit);
        if (level < CommandLevel.Ship)
            return "Seat a captain first; wider reach needs a fleet run by a Flag Bridge with a Flag Officer.";
        var state = CommandGate.StateOf(unit);
        if (level >= CommandLevel.Well && state.Limit.Length > 0)
            return state.Limit;
        return "Wider reach needs a fleet goal: fit a Command Room with a Flag Deck rated " + WantedFlagWord(wanted)
            + " on the flagship (or name an HQ with one) and seat a Flag Officer"
            + (wanted >= CommandSpanKind.System ? " of rank " + (wanted >= CommandSpanKind.Neighbor ? CommandGate.SectorFlagRank : CommandGate.SystemFlagRank) + "+" : "")
            + ".";
    }

    static string WantedFlagWord(CommandSpanKind wanted) => wanted switch
    {
        CommandSpanKind.Well => "Well",
        CommandSpanKind.System => "System",
        _ => "Sector",
    };

    /// <summary>
    /// Root first, then children of <paramref name="root"/> allowed by <paramref name="span"/>.
    /// Body: root only. Well: direct <see cref="PositionDB.Children"/>.
    /// System: all descendants. Never a parent or sibling of <paramref name="root"/>.
    /// Geo/grav pass their own <paramref name="canInclude"/>.
    /// </summary>
    public static List<Entity> Expand(Entity root, CommandSpanKind span, Func<Entity, bool> canInclude)
    {
        var list = new List<Entity>();
        if (canInclude(root))
            list.Add(root);

        int maxDepth = span switch
        {
            CommandSpanKind.Body => 0,
            CommandSpanKind.Well => 1,
            _ => int.MaxValue, // System; Neighbor and Sector fan out over the target's system only
        };
        if (maxDepth == 0 || !root.TryGetDataBlob<PositionDB>(out var rootPos))
            return list;

        var pending = new Queue<(Entity entity, int depth)>();
        foreach (var child in rootPos.Children)
            pending.Enqueue((child, 1));

        var seen = new HashSet<int> { root.Id };
        while (pending.Count > 0)
        {
            var (entity, depth) = pending.Dequeue();
            if (!seen.Add(entity.Id))
                continue;
            if (canInclude(entity))
                list.Add(entity);
            if (depth >= maxDepth || !entity.TryGetDataBlob<PositionDB>(out var childPos))
                continue;
            foreach (var grandchild in childPos.Children)
                pending.Enqueue((grandchild, depth + 1));
        }

        return list;
    }
}
