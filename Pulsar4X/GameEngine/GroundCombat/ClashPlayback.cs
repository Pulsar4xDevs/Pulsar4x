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
    /// <summary>A sandworm that is under the sand.</summary>
    public bool Buried { get; init; }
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
        var live = now.Select(g => new Live(g)).ToArray();
        Live Of(int id) => live[places[id]];
        void Seat(int id, int transport) => (Of(id).RidesIn, Of(id).OnMap) = (transport, transport < 0);
        // Those who get in at the start sit in their transports from the first frame on.
        foreach (var x in report.Events.TakeWhile(e => e.Beat == 0).OfType<GroupMounted>())
            Seat(x.GroupId, x.TransportId);
        // And worms are under the sand.
        foreach (var x in report.Events.TakeWhile(e => e.Beat == 0).OfType<GroupDived>())
            Of(x.GroupId).Buried = true;
        PlaybackGroup[] Frame()
        {
            for (int i = 0; i < now.Length; i++)
                now[i] = live[i].Now();
            return now.ToArray();
        }

        var frames = new List<IReadOnlyList<PlaybackGroup>> { Frame() };
        var byBeat = report.Events.ToLookup(e => e.Beat);
        beats = Math.Max(beats, report.Events.Count == 0 ? 0 : report.Events[^1].Beat + 1);
        for (int beat = 0; beat < beats; beat++)
        {
            foreach (var g in live)
                g.FoundAt = null;
            foreach (var e in byBeat[beat])
                switch (e)
                {
                    case GroupEntered x:
                        (Of(x.GroupId).PositionM, Of(x.GroupId).OnMap) = (x.AtM, true);
                        break;
                    case GroupMoved x:
                        (Of(x.GroupId).PositionM, Of(x.GroupId).FacingDeg) = (x.ToM, x.FacingDeg);
                        break;
                    case GroupDived x:
                        (Of(x.GroupId).Buried, Of(x.GroupId).Spotted) = (true, false);
                        break;
                    case GroupSurfaced x:
                        Of(x.GroupId).Buried = false;
                        break;
                    case GroupActed x:
                        Of(x.GroupId).Action = x.Action;
                        break;
                    case GroupDrilled x:
                        Of(x.GroupId).Drill = x.Phase;
                        break;
                    case GroupSpotted x:
                        var seen = Of(x.GroupId);
                        (seen.Spotted, seen.FoundAt) = (x.Seen, x.Seen ? Math.Min(seen.FoundAt ?? 1, x.At) : seen.FoundAt);
                        break;
                    case GroupPressed x:
                        var pressed = Of(x.GroupId);
                        (pressed.Suppression, pressed.Morale, pressed.DugIn, pressed.Mood) = (x.Suppression, x.Morale, x.DugIn, x.Mood);
                        break;
                    case MemberHit x:
                        var hit = Of(x.GroupId);
                        hit.Hit(x.DesignId, x.Before, x.After);
                        if (x.FuelLostKg > 0)
                            hit.Add(ClashRunner.Fuel, -x.FuelLostKg);
                        if (x.CargoFuelLostKg > 0)
                            hit.Add(ClashRunner.CargoFuel, -x.CargoFuelLostKg);
                        break;
                    case GroupFired x:
                        Of(x.GroupId).Add(x.RoundId, -x.Rounds);
                        break;
                    case GroupShelled x:
                        Of(x.GroupId).Add(x.RoundId, -x.Rounds);
                        break;
                    case GroupSmoked x:
                        Of(x.GroupId).Add(x.RoundId, -x.Rounds);
                        break;
                    case AirFired x:
                        Of(x.GroupId).Add(x.RoundId, -x.Rounds);
                        break;
                    case GroupResupplied x:
                        Of(x.GroupId).Add(x.RoundId, x.Rounds);
                        Of(x.FromGroupId).Add(ClashRunner.Supplies, -x.SuppliesKg);
                        break;
                    case GroupRefuelled x:
                        Of(x.FromGroupId).Add(ClashRunner.CargoFuel, -x.FuelKg);
                        Of(x.GroupId).Add(ClashRunner.Fuel, x.FuelKg);
                        break;
                    case GroupRefilled x:
                        Of(x.FromGroupId).Add(x.What, -x.Kg);
                        Of(x.GroupId).Add(x.What, x.Kg);
                        break;
                    case GroupWithdrew x:
                        Of(x.GroupId).Withdrawn = true;
                        break;
                    case GroupLaidDownArms x:
                        (Of(x.GroupId).Withdrawn, Of(x.GroupId).Surrendered) = (true, true);
                        Seat(x.GroupId, -1);
                        break;
                    case GroupMounted x:
                        Of(x.GroupId).DugIn = 0;
                        Seat(x.GroupId, x.TransportId);
                        break;
                    case GroupDismounted x:
                        Of(x.GroupId).PositionM = x.AtM;
                        Seat(x.GroupId, -1);
                        break;
                    case GroupBailedOut x:
                        Of(x.GroupId).PositionM = x.AtM;
                        Seat(x.GroupId, -1);
                        break;
                    case GroupLeft x:
                        (Of(x.GroupId).OnMap, Of(x.GroupId).RidesIn) = (false, -1);
                        break;
                }
            foreach (var g in live)
                if (g.OnMap && g.AllOut())
                    g.OnMap = false;
            frames.Add(Frame());
        }
        return frames;
    }

    /// <summary>By beat and group, whether it went forwards or back in it. Who advances on an enemy that is going back pursues them.</summary>
    internal static List<Api.GroundMotion[]> Motions(IReadOnlyList<IReadOnlyList<PlaybackGroup>> frames)
    {
        static bool GoesBack(PlaybackGroup g) => g.State.Action is GroupAction.Withdraw or GroupAction.Rout or GroupAction.FetchSupplies or GroupAction.FallBack or GroupAction.Refill;
        var motions = new List<Api.GroundMotion[]>(frames.Count);
        var seen = new List<PlaybackGroup>();
        for (int beat = 0; beat + 1 < frames.Count; beat++)
        {
            var (before, after) = (frames[beat], frames[beat + 1]);
            seen.Clear();
            for (int i = 0; i < after.Count; i++)
                if (after[i].OnMap && after[i].Spotted)
                    seen.Add(after[i]);
            var these = new Api.GroundMotion[after.Count];
            for (int i = 0; i < after.Count; i++)
            {
                var g = after[i];
                if (!g.OnMap && !before[i].OnMap || g.State.Surrendered)
                    these[i] = Api.GroundMotion.None;
                else if (GoesBack(g))
                    these[i] = g.State.Action == GroupAction.Rout ? Api.GroundMotion.Routing : Api.GroundMotion.Withdrawing;
                else if (g.State.Action is GroupAction.MoveUp or GroupAction.GoToSupplies)
                    these[i] = Api.GroundMotion.Advancing;
                else if (g.State.Action is not (GroupAction.Advance or GroupAction.Flank))
                    these[i] = Api.GroundMotion.None;
                else
                {
                    PlaybackGroup? nearest = null;
                    double least = 0;
                    foreach (var e in seen)
                        if (e.Side != g.Side && !e.State.Surrendered && (e.State.PositionM - g.State.PositionM).Length is var off && (nearest == null || off < least))
                            (nearest, least) = (e, off);
                    these[i] = nearest != null && GoesBack(nearest) ? Api.GroundMotion.Pursuing : Api.GroundMotion.Advancing;
                }
            }
            motions.Add(these);
        }
        return motions;
    }

    /// <summary>In the order in which a clash gives its closing groups' members back.</summary>
    static List<GroupMembers> Sorted(IEnumerable<GroupMembers> members)
        => members.GroupBy(m => (m.DesignId, m.Condition)).Select(m => new GroupMembers(m.Key.DesignId, m.Key.Condition, m.Sum(x => x.Count))).Where(m => m.Count != 0)
            .OrderBy(m => m.DesignId, StringComparer.Ordinal).ThenBy(m => m.Condition).ToList();

    /// <summary>A group as the events change it, made into a <see cref="PlaybackGroup"/> once a beat.</summary>
    sealed class Live
    {
        PlaybackGroup _was;
        List<GroupMembers>? _members;
        SortedDictionary<string, int>? _ammo;
        public Vec2d PositionM;
        public double FacingDeg, Suppression, Morale, DugIn;
        public GroupAction Action;
        public GroupMood Mood;
        public bool Withdrawn, Surrendered, OnMap, Spotted, Buried;
        public int RidesIn;
        public GroupDrill Drill;
        public double? FoundAt;

        public Live(PlaybackGroup g)
        {
            _was = g;
            var s = g.State;
            (PositionM, FacingDeg, Suppression, Morale, DugIn, Action, Mood, Withdrawn) = (s.PositionM, s.FacingDeg, s.Suppression, s.Morale, s.DugIn, s.Action, s.Mood, s.Withdrawn);
            (Surrendered, OnMap, Spotted, RidesIn, Drill, FoundAt) = (s.Surrendered, g.OnMap, g.Spotted, g.RidesIn, g.Drill, g.FoundAt);
        }

        public void Hit(string design, GroundCondition before, GroundCondition after)
        {
            _members ??= new List<GroupMembers>(_was.State.Members);
            Count(design, before, -1);
            Count(design, after, 1);
        }

        void Count(string design, GroundCondition condition, int by)
        {
            var members = _members!;
            for (int i = 0; i < members.Count; i++)
                if (members[i].Condition == condition && members[i].DesignId == design)
                {
                    int count = members[i].Count + by;
                    if (count == 0)
                        members.RemoveAt(i);
                    else
                        members[i] = members[i] with { Count = count };
                    return;
                }
            members.Add(new GroupMembers(design, condition, by));
        }

        public void Add(string what, int count)
        {
            _ammo ??= new SortedDictionary<string, int>(_was.State.Ammo.ToDictionary(a => a.Key, a => a.Value), StringComparer.Ordinal);
            _ammo[what] = _ammo.GetValueOrDefault(what) + count;
        }

        public bool AllOut()
        {
            var members = _members ?? _was.State.Members;
            for (int i = 0; i < members.Count; i++)
                if ((members[i].Condition & GroundCondition.Out) == 0)
                    return false;
            return true;
        }

        public PlaybackGroup Now()
        {
            var s = _was.State;
            IReadOnlyList<GroupMembers> members = s.Members;
            if (_members != null)
            {
                _members.Sort((a, b) => string.CompareOrdinal(a.DesignId, b.DesignId) is var by && by != 0 ? by : a.Condition.CompareTo(b.Condition));
                members = _members;
            }
            IReadOnlyDictionary<string, int> ammo = _ammo ?? s.Ammo;
            (_members, _ammo) = (null, null);
            return _was = _was with
            {
                State = s with { PositionM = PositionM, FacingDeg = FacingDeg, Members = members, Suppression = Suppression, Morale = Morale, DugIn = DugIn, Ammo = ammo, Action = Action, Withdrawn = Withdrawn, Surrendered = Surrendered, Mood = Mood },
                OnMap = OnMap, Spotted = Spotted, RidesIn = RidesIn, Drill = Drill, FoundAt = FoundAt, Buried = Buried,
            };
        }
    }
}
