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
/// What fights leave of a colony's facilities or building (<see cref="ColonyRuinsDB"/>): doors and walls blown in, leaks, rooms wrecked, burnt or without
/// air. The colony repairs some of it every day, and an assault before it is done finds it as it is then.
/// </summary>
public static class ColonyRuins
{
    /// <summary>After this long the air is as good as at rest.</summary>
    const double AirSettlesS = 3600;

    /// <summary>What was fought over as it is when nothing is broken: the facilities as they are laid out now, or a building of the data; null when these no longer have it.</summary>
    internal static InteriorMap? Whole(Entity colony, string structureId, RoomAir outside)
    {
        var game = colony.Manager.Game;
        return structureId == InteriorMaps.ColonyLayoutId ? InteriorMaps.OfColony(colony, outside)
            : game.StartingGameData.GroundStructures.TryGetValue(structureId, out var structure) ? InteriorMaps.Of(structure, outside, game.GroundCombat.Rules.Interior!) : null;
    }

    /// <summary>
    /// What is broken in <paramref name="map"/>, in <paramref name="whole"/>. A building has to be the same, or the ruins are of an older plan
    /// and forgotten (null). A colony can have built and lost facilities since: what is broken stays with those that are still there.
    /// </summary>
    static InteriorMap? Onto(InteriorMap map, InteriorMap whole, string structureId)
    {
        if (structureId != InteriorMaps.ColonyLayoutId)
            return map.Rooms.Count == whole.Rooms.Count && map.Passages.Count == whole.Passages.Count ? map : null;
        // A room of the saved layout is its plot's; one of the schematic strip, from before the layout was made, is its facility's slot.
        static string Of(InteriorRoom room) => room.PlotId != "" ? "plot:" + room.PlotId : "slot:" + room.SlotId;
        static (string, string, PassageKind) Key(InteriorMap of, InteriorPassage p)
        {
            string a = p.RoomA == InteriorMap.Outside ? "" : Of(of.Rooms[p.RoomA]), b = p.RoomB == InteriorMap.Outside ? "" : Of(of.Rooms[p.RoomB]);
            return string.CompareOrdinal(a, b) <= 0 ? (a, b, p.Kind) : (b, a, p.Kind);
        }
        var rooms = map.Rooms.ToDictionary(Of);
        var passages = map.Passages.ToDictionary(p => Key(map, p));
        // Ruins of the strip are kept on the saved layout's room of the same facility.
        InteriorRoom? Was(InteriorRoom r) => rooms.TryGetValue(Of(r), out var was) || rooms.TryGetValue("slot:" + r.SlotId, out was) ? was : null;
        return whole with
        {
            Rooms = whole.Rooms.Select(r => Was(r) is not { } was ? r
                : r with { Air = was.Air, Fire = was.Fire, HeldBy = was.HeldBy, LeakM2 = was.LeakM2, Damage = was.Damage, Burnt = was.Burnt }).ToList(),
            Passages = whole.Passages.Select(p => !passages.TryGetValue(Key(whole, p), out var was) ? p
                : p with { HitPoints = was.HitPoints, MostHitPoints = was.MostHitPoints, State = was.State == PassageState.Breached ? was.State : p.State, AreaM2 = was.AreaM2 }).ToList(),
        };
    }

    /// <summary>The map after the air has moved and fires have burnt from one time to another.</summary>
    static InteriorMap Aired(InteriorMap map, DateTime from, DateTime to, Game game)
    {
        for (double left = Math.Min(AirSettlesS, (to - from).TotalSeconds); left > 0; left -= 60)
            map = InteriorAtmosphere.After(map, Math.Min(60, left), game.GroundCombat.Rules.Interior!);
        return map;
    }

    /// <summary>The place as an assault finds it: whole, or what the last one and the repairs since then have left of it. The defenders hold all of it.</summary>
    internal static InteriorMap MapOf(Entity colony, string structureId, RoomAir outside, DateTime at)
    {
        var whole = Whole(colony, structureId, outside)!;
        if (!colony.TryGetDataBlob<ColonyRuinsDB>(out var ruins) || ruins.StructureId != structureId || Onto(ruins.Map, whole, structureId) is not { } left)
            return whole;
        var map = Aired(left with { OutsideAir = outside }, ruins.AiredAt, at, colony.Manager.Game);
        return map with { Rooms = map.Rooms.Select(r => r with { HeldBy = 1 }).ToList() };
    }

    /// <summary>Whether nothing is left to repair.</summary>
    static bool IsWhole(InteriorMap map)
        => map.Passages.All(p => p.HitPoints >= p.MostHitPoints && p.State != PassageState.Breached) && map.Rooms.All(r => r.LeakM2 <= 0 && r.Damage <= 0 && r.Fire <= 0);

    /// <summary>A fight is over: what it has left of the place stays.</summary>
    internal static void Leave(Entity colony, string structureId, InteriorMap map, DateTime at)
    {
        if (Whole(colony, structureId, map.OutsideAir) is { } whole && Onto(map, whole, structureId) is { } left)
            // Whoever has it now shuts and locks what is still there.
            map = left with { Passages = left.Passages.Select(p => p.State == PassageState.Breached ? p : p with { State = whole.Passages[p.Id].State }).ToList() };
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
        if (rules == null || Whole(colony, ruins.StructureId, ruins.Map.OutsideAir) is not { } whole || Onto(ruins.Map, whole, ruins.StructureId) is not { } left)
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

        var map = Aired(left, ruins.AiredAt, at, game);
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
