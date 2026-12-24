using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// What fights leave of a colony's building (<see cref="ColonyRuinsDB"/>): doors and walls blown in, leaks, rooms wrecked, burnt or without
/// air. The colony repairs some of it every day, and an assault before it is done finds it as it is then.
/// </summary>
public static class ColonyRuins
{
    /// <summary>After this long the air is as good as at rest.</summary>
    const double AirSettlesS = 3600;

    static InteriorMap Whole(GroundStructureBlueprint structure, RoomAir outside, Game game) => InteriorMaps.Of(structure, outside, game.GroundCombat.Rules.Interior!);

    /// <summary>The map after the air has moved and fires have burnt from one time to another.</summary>
    static InteriorMap Aired(InteriorMap map, DateTime from, DateTime to, Game game)
    {
        for (double left = Math.Min(AirSettlesS, (to - from).TotalSeconds); left > 0; left -= 60)
            map = InteriorAtmosphere.After(map, Math.Min(60, left), game.GroundCombat.Rules.Interior!);
        return map;
    }

    /// <summary>The building as an assault finds it: whole, or what the last one and the repairs since then have left of it. The defenders hold all of it.</summary>
    internal static InteriorMap MapOf(Entity colony, GroundStructureBlueprint structure, RoomAir outside, DateTime at)
    {
        var game = colony.Manager.Game;
        var whole = Whole(structure, outside, game);
        if (!colony.TryGetDataBlob<ColonyRuinsDB>(out var ruins) || !Fits(ruins, whole))
            return whole;
        var map = Aired(ruins.Map with { OutsideAir = outside }, ruins.AiredAt, at, game);
        return map with { Rooms = map.Rooms.Select(r => r with { HeldBy = 1 }).ToList() };
    }

    /// <summary>Whether the ruins are of the building as the data now have it; those of an older plan are forgotten.</summary>
    static bool Fits(ColonyRuinsDB ruins, InteriorMap whole) => ruins.Map.Rooms.Count == whole.Rooms.Count && ruins.Map.Passages.Count == whole.Passages.Count;

    /// <summary>Whether nothing is left to repair.</summary>
    static bool IsWhole(InteriorMap map)
        => map.Passages.All(p => p.HitPoints >= p.MostHitPoints && p.State != PassageState.Breached) && map.Rooms.All(r => r.LeakM2 <= 0 && r.Damage <= 0 && r.Fire <= 0);

    /// <summary>A fight is over: what it has left of the building stays.</summary>
    internal static void Leave(Entity colony, string structureId, InteriorMap map, DateTime at)
    {
        var plan = Whole(colony.Manager.Game.StartingGameData.GroundStructures[structureId], map.OutsideAir, colony.Manager.Game);
        // Whoever has it now shuts and locks what is still there.
        map = map with { Passages = map.Passages.Select(p => p.State == PassageState.Breached ? p : p with { State = plan.Passages[p.Id].State }).ToList() };
        if (IsWhole(map))
        {
            if (colony.HasDataBlob<ColonyRuinsDB>())
                colony.RemoveDataBlob<ColonyRuinsDB>();
            return;
        }
        var ruins = new ColonyRuinsDB { StructureId = structureId, Map = map, Since = at, AiredAt = at };
        colony.SetDataBlob(ruins);
        Schedule(colony, ruins, at);
    }

    static void Schedule(Entity colony, ColonyRuinsDB ruins, DateTime at)
    {
        ruins.NextEvent = at.AddDays(1);
        colony.Manager.ManagerSubpulses.AddEntityInterupt(ruins.NextEvent, nameof(ColonyRuinsProcessor), colony);
    }

    /// <summary>A day's repairs: the outer walls and doors first, then the inner ones; leaks; and what is wrecked in the rooms.</summary>
    internal static void Repair(Entity colony, DateTime at)
    {
        if (!colony.IsValid || !colony.TryGetDataBlob<ColonyRuinsDB>(out var ruins) || ruins.NextEvent != at)
            return;
        var game = colony.Manager.Game;
        var rules = game.GroundCombat.Rules.Assault;
        if (rules == null || !game.StartingGameData.GroundStructures.TryGetValue(ruins.StructureId, out var structure) || Whole(structure, ruins.Map.OutsideAir, game) is not { } whole || !Fits(ruins, whole))
        {
            colony.RemoveDataBlob<ColonyRuinsDB>();
            return;
        }
        // Nobody works there while it is fought over; the fight leaves ruins of its own.
        if (colony.TryGetDataBlob<InteriorFightDB>(out var fight) && !fight.Over)
        {
            Schedule(colony, ruins, at);
            return;
        }

        var map = Aired(ruins.Map, ruins.AiredAt, at, game);
        double hitPoints = rules.RepairHitPointsPerDay, leakM2 = rules.RepairLeakM2PerDay;
        var passages = map.Passages.ToArray();
        foreach (var p in map.Passages.Where(p => p.HitPoints < p.MostHitPoints).OrderByDescending(p => p.LeadsOutside).ThenByDescending(p => p.State == PassageState.Breached).ThenBy(p => p.Id))
        {
            double work = Math.Min(hitPoints, p.MostHitPoints - p.HitPoints);
            hitPoints -= work;
            // It is shut again when it is done, not before.
            passages[p.Id] = p.HitPoints + work >= p.MostHitPoints ? whole.Passages[p.Id] : p with { HitPoints = p.HitPoints + work };
        }
        var rooms = map.Rooms.Select(r =>
        {
            double closed = Math.Min(leakM2, r.LeakM2);
            leakM2 -= closed;
            return r with { LeakM2 = r.LeakM2 - closed, Damage = Math.Max(0, r.Damage - rules.RepairRoomPerDay) };
        }).ToList();
        // Once it is tight again the plant fills it with good air.
        if (!passages.Any(p => p.LeadsOutside && p.IsOpen) && rooms.All(r => r.LeakM2 <= 0))
            rooms = rooms.Select(r => r with { Air = whole.Rooms[r.Id].Air, Fire = 0 }).ToList();
        ruins.Map = map with { Passages = passages, Rooms = rooms };
        ruins.AiredAt = at;
        if (IsWhole(ruins.Map))
        {
            colony.RemoveDataBlob<ColonyRuinsDB>();
            return;
        }
        Schedule(colony, ruins, at);
    }
}

/// <summary>Does a day's repairs in a colony's building (<see cref="ColonyRuinsDB.NextEvent"/>).</summary>
public class ColonyRuinsProcessor : IInstanceProcessor
{
    internal override void ProcessEntity(Entity entity, DateTime atDateTime) => ColonyRuins.Repair(entity, atDateTime);
}
