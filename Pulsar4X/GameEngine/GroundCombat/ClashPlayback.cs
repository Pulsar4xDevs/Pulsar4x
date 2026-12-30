using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>A group at one moment of a clash.</summary>
/// <param name="OnMap">False before it enters, while it rides in a transport, and once it has left or nobody of it is left. One that has surrendered stays where it did.</param>
/// <param name="Spotted">The enemy knows where it is.</param>
public sealed record PlaybackGroup(int Side, GroupState State, bool OnMap, bool Spotted)
{
    /// <summary>The id of the transport it sits in, or -1.</summary>
    public int RidesIn { get; init; } = -1;
    /// <summary>The phase of its contact drill.</summary>
    public GroupDrill Drill { get; init; }
    /// <summary>When in the beat that ends with this frame the enemy first found it, 0 to 1, or null when it did not: when its fire gave it away, and else 0, the start.</summary>
    public double? FoundAt { get; init; }
}

/// <summary>
/// A clash told again from its report alone: the starting groups with the events applied beat by beat. Nothing is rolled or fought again, so
/// it is the same in a loaded game, and with other mod data.
/// </summary>
public static class ClashPlayback
{
    /// <summary>
    /// The groups, in order of id, at the start and after each beat: frame 0 is the start, frame n the end of the n-th beat. The states of the
    /// last frame are the report's closing ones.
    /// </summary>
    /// <param name="beats">How many the clash has; more when its events go on for longer.</param>
    public static IReadOnlyList<IReadOnlyList<PlaybackGroup>> Frames(ClashReport report, int beats)
    {
        var offMap = report.OffMapAtStart.ToHashSet();
        var now = report.Sides.SelectMany((side, i) => side.Start.Select(g => new PlaybackGroup(i,
            g with { FacingDeg = ClashState.Normal(g.FacingDeg), Members = Sorted(g.Members) }, !offMap.Contains(g.Id), false))).OrderBy(g => g.State.Id).ToArray();
        var places = now.Select((g, i) => (g.State.Id, i)).ToDictionary(g => g.Id, g => g.i);
        void Change(int id, Func<GroupState, GroupState> to) => now[places[id]] = now[places[id]] with { State = to(now[places[id]].State) };
        void Put(int id, bool onMap) => now[places[id]] = now[places[id]] with { OnMap = onMap };
        void Seat(int id, int transport) => now[places[id]] = now[places[id]] with { RidesIn = transport, OnMap = transport < 0 };
        // Those who get in at the start sit in their transports from the first frame on.
        foreach (var x in report.Events.TakeWhile(e => e.Beat == 0).OfType<GroupMounted>())
            Seat(x.GroupId, x.TransportId);

        var frames = new List<IReadOnlyList<PlaybackGroup>> { now.ToArray() };
        var byBeat = report.Events.ToLookup(e => e.Beat);
        beats = Math.Max(beats, report.Events.Count == 0 ? 0 : report.Events[^1].Beat + 1);
        for (int beat = 0; beat < beats; beat++)
        {
            for (int i = 0; i < now.Length; i++)
                now[i] = now[i] with { FoundAt = null };
            foreach (var e in byBeat[beat])
                switch (e)
                {
                    case GroupEntered x:
                        Change(x.GroupId, g => g with { PositionM = x.AtM });
                        Put(x.GroupId, true);
                        break;
                    case GroupMoved x:
                        Change(x.GroupId, g => g with { PositionM = x.ToM, FacingDeg = x.FacingDeg });
                        break;
                    case GroupActed x:
                        Change(x.GroupId, g => g with { Action = x.Action });
                        break;
                    case GroupDrilled x:
                        now[places[x.GroupId]] = now[places[x.GroupId]] with { Drill = x.Phase };
                        break;
                    case GroupSpotted x:
                        now[places[x.GroupId]] = now[places[x.GroupId]] with { Spotted = x.Seen, FoundAt = x.Seen ? Math.Min(now[places[x.GroupId]].FoundAt ?? 1, x.At) : now[places[x.GroupId]].FoundAt };
                        break;
                    case GroupPressed x:
                        Change(x.GroupId, g => g with { Suppression = x.Suppression, Morale = x.Morale, DugIn = x.DugIn, Mood = x.Mood });
                        break;
                    case MemberHit x:
                        Change(x.GroupId, g => g with
                        {
                            Members = Sorted(g.Members.Append(new GroupMembers(x.DesignId, x.Before, -1)).Append(new GroupMembers(x.DesignId, x.After, 1))),
                            Ammo = new[] { (Of: ClashRunner.Fuel, Kg: x.FuelLostKg), (Of: ClashRunner.CargoFuel, Kg: x.CargoFuelLostKg) }.Where(f => f.Kg > 0).Aggregate(g.Ammo, (ammo, f) => Add(ammo, f.Of, -f.Kg)),
                        });
                        break;
                    case GroupFired x:
                        Change(x.GroupId, g => g with { Ammo = Add(g.Ammo, x.RoundId, -x.Rounds) });
                        break;
                    case GroupShelled x:
                        Change(x.GroupId, g => g with { Ammo = Add(g.Ammo, x.RoundId, -x.Rounds) });
                        break;
                    case GroupSmoked x:
                        Change(x.GroupId, g => g with { Ammo = Add(g.Ammo, x.RoundId, -x.Rounds) });
                        break;
                    case AirFired x:
                        Change(x.GroupId, g => g with { Ammo = Add(g.Ammo, x.RoundId, -x.Rounds) });
                        break;
                    case GroupResupplied x:
                        Change(x.GroupId, g => g with { Ammo = Add(g.Ammo, x.RoundId, x.Rounds) });
                        Change(x.FromGroupId, g => g with { Ammo = Add(g.Ammo, ClashRunner.Supplies, -x.SuppliesKg) });
                        break;
                    case GroupRefuelled x:
                        Change(x.FromGroupId, g => g with { Ammo = Add(g.Ammo, ClashRunner.CargoFuel, -x.FuelKg) });
                        Change(x.GroupId, g => g with { Ammo = Add(g.Ammo, ClashRunner.Fuel, x.FuelKg) });
                        break;
                    case GroupRefilled x:
                        Change(x.FromGroupId, g => g with { Ammo = Add(g.Ammo, x.What, -x.Kg) });
                        Change(x.GroupId, g => g with { Ammo = Add(g.Ammo, x.What, x.Kg) });
                        break;
                    case GroupWithdrew x:
                        Change(x.GroupId, g => g with { Withdrawn = true });
                        break;
                    case GroupLaidDownArms x:
                        Change(x.GroupId, g => g with { Withdrawn = true, Surrendered = true });
                        Seat(x.GroupId, -1);
                        break;
                    case GroupMounted x:
                        Change(x.GroupId, g => g with { DugIn = 0 });
                        Seat(x.GroupId, x.TransportId);
                        break;
                    case GroupDismounted x:
                        Change(x.GroupId, g => g with { PositionM = x.AtM });
                        Seat(x.GroupId, -1);
                        break;
                    case GroupBailedOut x:
                        Change(x.GroupId, g => g with { PositionM = x.AtM });
                        Seat(x.GroupId, -1);
                        break;
                    case GroupLeft x:
                        now[places[x.GroupId]] = now[places[x.GroupId]] with { OnMap = false, RidesIn = -1 };
                        break;
                }
            for (int i = 0; i < now.Length; i++)
                if (now[i].OnMap && now[i].State.Members.All(m => (m.Condition & GroundCondition.Out) != 0))
                    now[i] = now[i] with { OnMap = false };
            frames.Add(now.ToArray());
        }
        return frames;
    }

    /// <summary>By beat and group, whether it went forwards or back in it. Who advances on an enemy that is going back pursues them.</summary>
    internal static List<Api.GroundMotion[]> Motions(IReadOnlyList<IReadOnlyList<PlaybackGroup>> frames)
    {
        static bool GoesBack(PlaybackGroup g) => g.State.Action is GroupAction.Withdraw or GroupAction.Rout or GroupAction.FetchSupplies or GroupAction.FallBack or GroupAction.Refill;
        var motions = new List<Api.GroundMotion[]>();
        for (int beat = 0; beat + 1 < frames.Count; beat++)
        {
            var after = frames[beat + 1];
            motions.Add(after.Select((g, i) =>
            {
                if (!g.OnMap && !frames[beat][i].OnMap || g.State.Surrendered)
                    return Api.GroundMotion.None;
                if (GoesBack(g))
                    return g.State.Action == GroupAction.Rout ? Api.GroundMotion.Routing : Api.GroundMotion.Withdrawing;
                if (g.State.Action is GroupAction.MoveUp or GroupAction.GoToSupplies)
                    return Api.GroundMotion.Advancing;
                if (g.State.Action is not (GroupAction.Advance or GroupAction.Flank))
                    return Api.GroundMotion.None;
                var nearest = after.Where(e => e.Side != g.Side && e.OnMap && e.Spotted && !e.State.Surrendered).MinBy(e => (e.State.PositionM - g.State.PositionM).Length);
                return nearest != null && GoesBack(nearest) ? Api.GroundMotion.Pursuing : Api.GroundMotion.Advancing;
            }).ToArray());
        }
        return motions;
    }

    /// <summary>In the order in which a clash gives its closing groups' members back.</summary>
    static List<GroupMembers> Sorted(IEnumerable<GroupMembers> members)
        => members.GroupBy(m => (m.DesignId, m.Condition)).Select(m => new GroupMembers(m.Key.DesignId, m.Key.Condition, m.Sum(x => x.Count))).Where(m => m.Count != 0)
            .OrderBy(m => m.DesignId, StringComparer.Ordinal).ThenBy(m => m.Condition).ToList();

    static IReadOnlyDictionary<string, int> Add(IReadOnlyDictionary<string, int> ammo, string what, int count)
        => new SortedDictionary<string, int>(ammo.ToDictionary(a => a.Key, a => a.Value), StringComparer.Ordinal) { [what] = ammo.GetValueOrDefault(what) + count };
}
