using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Who rides in what. A group of soldiers rides whole, in one group of vehicles whose <see cref="GroundComponentBlueprint.Seats"/> it finds
/// room in, and several can share one. Nothing of it is stored: it follows from the groups each time, so a loaded army rides as it did.
/// </summary>
public static class GroundTransports
{
    static IEnumerable<GroupMembers> Living(GroupState g) => g.Members.Where(m => (m.Condition & GroundCondition.Out) == 0);

    static IEnumerable<GroundComponentBlueprint> Parts(GroupMembers m, ModDataStore data) => data.GroundDesigns[m.DesignId].Components.Select(c => data.GroundComponents[c]);

    static bool IsPerson(GroupMembers m, ModDataStore data) => data.GroundDesigns[m.DesignId].Species != "";

    /// <summary>Seats in a group's vehicles that can drive.</summary>
    public static int SeatsOf(GroupState g, ModDataStore data)
        => Living(g).Where(m => (m.Condition & GroundCondition.MobilityOut) == 0).Sum(m => m.Count * Parts(m, data).Sum(c => c.Seats));

    /// <summary>How many of a group have to walk when they do not ride: 0 for one with a vehicle or gun in it, which keeps its own pace.</summary>
    public static int OnFoot(GroupState g, ModDataStore data) => Living(g).All(m => IsPerson(m, data)) ? Living(g).Sum(m => m.Count) : 0;

    /// <summary>
    /// The transport of each group on foot that gets one, by their ids. The largest first, each takes the first with seats left for all of it.
    /// </summary>
    /// <param name="can">Whether the first may ride in the second; null for always.</param>
    public static Dictionary<int, int> Pairs(IReadOnlyCollection<GroupState> groups, ModDataStore data, Func<GroupState, GroupState, bool>? can = null)
    {
        var pairs = new Dictionary<int, int>();
        var left = groups.OrderBy(g => g.Id).Select(g => (Group: g, Seats: SeatsOf(g, data))).Where(t => t.Seats > 0).ToList();
        if (left.Count == 0)
            return pairs;
        foreach (var (g, people) in groups.Select(g => (Group: g, People: OnFoot(g, data))).Where(g => g.People > 0).OrderByDescending(g => g.People).ThenBy(g => g.Group.Id))
        {
            int transport = left.FindIndex(t => t.Seats >= people && (can == null || can(g, t.Group)));
            if (transport < 0)
                continue;
            pairs[g.Id] = left[transport].Group.Id;
            left[transport] = left[transport] with { Seats = left[transport].Seats - people };
        }
        return pairs;
    }

    /// <summary>
    /// Whether nobody of an army has to walk: every group of soldiers has a transport, and there is a vehicle with an engine to tow each gun
    /// without one. A group of soldiers and vehicles together walks.
    /// </summary>
    public static bool AllRide(IReadOnlyCollection<GroupState> groups, ModDataStore data)
    {
        var pairs = Pairs(groups, data);
        int tow = 0;
        foreach (var g in groups)
        {
            if (OnFoot(g, data) > 0)
            {
                if (!pairs.ContainsKey(g.Id))
                    return false;
                continue;
            }
            foreach (var m in Living(g))
                if (IsPerson(m, data))
                    return false;
                else
                    tow += Parts(m, data).Any(c => c.Kind == GroundComponentKind.Engine) ? m.Count : -m.Count;
        }
        return tow >= 0;
    }

    /// <summary>How fast an army marches: it keeps together, so all ride or all go at the pace of those who walk.</summary>
    public static double KmPerDay(IReadOnlyCollection<GroupState> groups, ModDataStore data, GroundBattleRulesBlueprint rules)
        => rules.MountedMarchKmPerDay > 0 && AllRide(groups, data) ? rules.MountedMarchKmPerDay : rules.MarchKmPerDay;
}
