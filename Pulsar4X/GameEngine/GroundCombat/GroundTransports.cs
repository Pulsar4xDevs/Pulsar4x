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
    internal static IEnumerable<GroupMembers> Living(GroupState g) => g.Members.Where(m => (m.Condition & GroundCondition.Out) == 0);

    static IEnumerable<GroundComponentBlueprint> Parts(GroupMembers m, ModDataStore data) => data.GroundDesigns[m.DesignId].GearIn(data);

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
            living.Where(m => !IsPerson(m, data)).Sum(m => (Parts(m, data).Any(c => c.Kind == GroundComponentKind.Engine) ? 1 : -1) * m.Count))
        {
            ExtraSeats = OnFoot(g, data) == 0 ? 0 : living.Sum(m => m.Count * (GroundPowerArmour.SeatsFor(data.GroundDesigns[m.DesignId], data) - 1)),
            ExtraPace = living.Where(m => IsPerson(m, data)).Select(m => GroundPowerArmour.PaceOf(Parts(m, data))).DefaultIfEmpty(1).Min() - 1,
        };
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

    /// <summary>
    /// Those who set an army's pace on the march, each kind once. Soldiers go on foot, at the pace on foot, unless their group has a transport:
    /// then only the transport counts. Vehicles go on their running gear, at the mounted pace, and so do guns when there is a vehicle to tow each;
    /// when there is not, their crews drag them on foot. Over open and level ground the slowest of them goes at <see cref="KmPerDay"/>.
    /// </summary>
    internal static List<MarchMover> MoversOf(IReadOnlyCollection<GroupState> groups, ModDataStore data, GroundBattleRulesBlueprint rules)
    {
        var march = groups.Select(g => MarchOf(g, data)).ToList();
        var riding = GroundMarch.Pairs(march);
        bool towed = march.Sum(g => g.Tow) >= 0;
        var onFoot = new MarchMover(GroundMobility.Feet, rules.MarchKmPerDay);
        double mounted = rules.MountedMarchKmPerDay > 0 ? rules.MountedMarchKmPerDay : rules.MarchKmPerDay;
        var movers = new List<MarchMover>();
        foreach (var g in groups)
            foreach (var m in Living(g))
            {
                if (IsPerson(m, data))
                {
                    if (!riding.ContainsKey(g.Id))
                        movers.Add(new MarchMover(GroundMobility.Feet, rules.MarchKmPerDay * GroundPowerArmour.PaceOf(Parts(m, data))));
                    continue;
                }
                var piece = data.GroundDesigns[m.DesignId].PartsIn(data).ToList();
                var clash = data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
                bool drives = towed || Parts(m, data).Any(c => c.Kind == GroundComponentKind.Engine);
                movers.Add(drives ? new MarchMover(GroundGoing.MobilityOf(piece, false), mounted, GroundGoing.PressureOf(piece, clash)) { OnWater = OnWater(piece, clash) } : onFoot);
            }
        // The vessels of an army that marches over land keep up with it on the rivers, or on trailers.
        if (movers.Any(m => m.Mobility != GroundMobility.Boat))
            movers.RemoveAll(m => m.Mobility == GroundMobility.Boat);
        return movers.Distinct().ToList();
    }

    /// <summary>How fast something is on water, against its pace on land; a hovercraft and a vessel are no faster on a long way than others on a road.</summary>
    static double OnWater(List<GroundComponentBlueprint> parts, GroundClashRulesBlueprint clash)
        => GroundFloating.HasDeck(parts) ? 1 : Math.Round(GroundFloating.SpeedOf(parts, clash) / ClashRunner.SpeedOf(parts, false, clash), 2);

    /// <summary>What an army can go over as a whole. Vessels alone go by water, and what floats or hovers goes over both; one with anybody who cannot goes over land.</summary>
    internal static RouteOver GoesOver(IReadOnlyCollection<GroupState> groups, ModDataStore data, GroundBattleRulesBlueprint rules)
    {
        // Hovercraft among vessels keep to the water with them.
        if (SeaTransports.IsFlotilla(groups, data) && groups.SelectMany(Living).Any(m => GroundFloating.IsBoat(data.GroundDesigns[m.DesignId].PartsIn(data))))
            return RouteOver.Water;
        var movers = MoversOf(groups, data, rules);
        return movers.Count == 0 || movers.Any(m => m.OnWater <= 0) ? RouteOver.Land : movers.All(m => m.Mobility == GroundMobility.Boat) ? RouteOver.Water : RouteOver.LandAndWater;
    }
}
