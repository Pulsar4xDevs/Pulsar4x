using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;

namespace Pulsar4X.Logistics;

/// <summary>
/// Trade, freight, and supply read one step wider than the survey reach (docs/plans/bridge-levels-review.md, section 3.3).
/// Ship-level freight is a well. Well freight is the star system. System freight is one known jump. Sector freight is two known jumps.
/// </summary>
public static class LogisticsSpan
{
    public static CommandSpanKind Of(Entity unit) => CommandGate.Wider(CommandSpan.Effective(unit));

    /// <summary>Known jumps the reach crosses: 0, 1 for <see cref="CommandSpanKind.Neighbor"/>, 2 for <see cref="CommandSpanKind.Sector"/>.</summary>
    public static int Jumps(CommandSpanKind span) => span switch
    {
        CommandSpanKind.Neighbor => 1,
        CommandSpanKind.Sector => 2,
        _ => 0,
    };

    /// <summary>The unit's system, then each system within the reach's known jumps (none below <see cref="CommandSpanKind.Neighbor"/>).</summary>
    public static List<string> SystemIds(Entity unit)
    {
        var ids = new List<string>();
        if (unit?.Manager == null)
            return ids;
        ids.Add(unit.Manager.ManagerID);
        foreach (var id in JumpDestinations(unit, Jumps(Of(unit))))
        {
            if (!ids.Contains(id))
                ids.Add(id);
        }
        return ids;
    }

    public static bool ReachesManager(Entity unit, EntityManager? manager)
    {
        if (unit?.Manager == null || manager == null)
            return false;
        if (manager == unit.Manager)
            return true;
        int jumps = Jumps(Of(unit));
        if (jumps == 0)
            return false;
        return JumpDestinations(unit, jumps).Contains(manager.ManagerID);
    }

    /// <summary>Both contract ends sit inside the fleet's logistics reach.</summary>
    public static bool ContractReaches(Entity fleet, Entity source, Entity dest)
    {
        if (fleet?.Manager == null || source?.Manager == null || dest?.Manager == null)
            return false;
        var span = Of(fleet);
        if (CommandSpan.CrossesJumps(span))
            return ReachesManager(fleet, source.Manager) && ReachesManager(fleet, dest.Manager);
        if (source.Manager != fleet.Manager || dest.Manager != fleet.Manager)
            return false;
        if (span == CommandSpanKind.System)
            return true;
        return ShareWell(source, dest);
    }

    /// <summary>
    /// Same body, a body and its moon, or two moons of that body.
    /// Two planets of the same star do not share a well.
    /// </summary>
    public static bool ShareWell(Entity left, Entity right)
    {
        var a = BodyOf(left);
        var b = BodyOf(right);
        if (a == null || b == null)
            return false;
        if (a.Id == b.Id)
            return true;
        var parentA = Parent(a);
        var parentB = Parent(b);
        if (parentB != null && parentB.Id == a.Id)
            return true;
        if (parentA != null && parentA.Id == b.Id)
            return true;
        return parentA != null && parentB != null && parentA.Id == parentB.Id && !IsSystemRoot(parentA);
    }

    static Entity? BodyOf(Entity entity)
    {
        if (entity.TryGetDataBlob<ColonyInfoDB>(out var info) && info.PlanetEntity != null && info.PlanetEntity.IsValid)
            return info.PlanetEntity;
        if (entity.TryGetDataBlob<PositionDB>(out var pos) && pos.Parent != null)
            return pos.Parent;
        return entity;
    }

    static Entity? Parent(Entity body)
        => body.TryGetDataBlob<PositionDB>(out var pos) ? pos.Parent : null;

    static bool IsSystemRoot(Entity body)
        => !body.TryGetDataBlob<PositionDB>(out var pos) || pos.Parent == null;

    /// <summary>Systems within <paramref name="jumps"/> known jumps of the unit's system (the faction's known jump points), nearest first.</summary>
    static List<string> JumpDestinations(Entity unit, int jumps)
    {
        var found = new List<string>();
        if (unit.Manager == null || jumps <= 0)
            return found;
        if (!unit.Manager.Game.Factions.TryGetValue(unit.FactionOwnerID, out var faction))
            return found;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return found;

        string home = unit.Manager.ManagerID;
        var frontier = new List<string> { home };
        for (int step = 0; step < jumps; step++)
        {
            var next = new List<string>();
            foreach (var systemId in frontier)
            {
                if (!info.KnownJumpPoints.TryGetValue(systemId, out var gates))
                    continue;
                foreach (var gate in gates)
                {
                    if (gate == null || !gate.TryGetDataBlob<JumpPointDB>(out var jump))
                        continue;
                    if (!unit.Manager.TryGetGlobalEntityById(jump.DestinationId, out var dest) || dest.Manager == null)
                        continue;
                    string there = dest.Manager.ManagerID;
                    if (there != home && !found.Contains(there))
                    {
                        found.Add(there);
                        next.Add(there);
                    }
                }
            }
            frontier = next;
        }
        return found;
    }
}
