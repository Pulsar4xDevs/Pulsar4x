using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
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

    /// <summary>A group as the march sees it, by the members of it that are still in the fight.</summary>
    public static GroundMarchGroup MarchOf(GroupState g, ModDataStore data)
    {
        var living = Living(g).ToList();
        return new GroundMarchGroup(g.Id, OnFoot(g, data), SeatsOf(g, data),
            OnFoot(g, data) == 0 && living.Any(m => IsPerson(m, data)),
            living.Where(m => !IsPerson(m, data)).Sum(m => (Parts(m, data).Any(c => c.Kind == GroundComponentKind.Engine) ? 1 : -1) * m.Count));
    }

    /// <summary>
    /// The transport of each group on foot that gets one, by their ids. The largest first, each takes the first with seats left for all of it.
    /// </summary>
    /// <param name="can">Whether the first may ride in the second; null for always.</param>
    public static Dictionary<int, int> Pairs(IReadOnlyCollection<GroupState> groups, ModDataStore data, Func<GroupState, GroupState, bool>? can = null)
        => GroundMarch.Pairs(groups.Select(g => MarchOf(g, data)).ToList(), can == null ? null : (a, b) => can(groups.First(g => g.Id == a), groups.First(g => g.Id == b)));

    /// <summary>
    /// Whether nobody of an army has to walk: every group of soldiers has a transport, and there is a vehicle with an engine to tow each gun
    /// without one. A group of soldiers and vehicles together walks.
    /// </summary>
    public static bool AllRide(IReadOnlyCollection<GroupState> groups, ModDataStore data)
        => GroundMarch.AllRide(groups.Select(g => MarchOf(g, data)).ToList());

    /// <summary>How fast an army marches: it keeps together, so all ride or all go at the pace of those who walk.</summary>
    public static double KmPerDay(IReadOnlyCollection<GroupState> groups, ModDataStore data, GroundBattleRulesBlueprint rules)
        => GroundMarch.KmPerDay(groups.Select(g => MarchOf(g, data)).ToList(), rules.MarchKmPerDay, rules.MountedMarchKmPerDay);
}
