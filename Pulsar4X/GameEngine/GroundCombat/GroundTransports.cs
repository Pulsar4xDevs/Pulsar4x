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
/// room in, and several can share one. On the march the soldiers of a group with vehicles ride in those, when all of them find a seat. Nothing of it is stored: it follows from the groups each time, so a loaded army rides as it did.
/// </summary>
public static class GroundTransports
{
    internal static IEnumerable<GroupMembers> Living(GroupState g) => g.Members.Where(m => (m.Condition & GroundCondition.Out) == 0);

    static IEnumerable<GroundComponentBlueprint> Parts(GroupMembers m, ModDataStore data) => data.GroundDesigns[m.DesignId].GearIn(data);

    static bool IsPerson(GroupMembers m, ModDataStore data) => data.GroundDesigns[m.DesignId].Species != "";

    /// <summary>Seats in a group's vehicles that can drive.</summary>
    public static int SeatsOf(GroupState g, ModDataStore data)
        => Living(g).Where(m => (m.Condition & GroundCondition.MobilityOut) == 0).Sum(m => m.Count * Parts(m, data).Sum(c => c.Seats));

    /// <summary>How many of a group have to walk when they do not ride: 0 for one with a vehicle or gun in it, whose soldiers ride in its own vehicles or not at all.</summary>
    public static int OnFoot(GroupState g, ModDataStore data) => Living(g).All(m => IsPerson(m, data)) ? Living(g).Sum(m => m.Count) : 0;

    /// <summary>As <see cref="GroundMarchGroup.DriveShare"/>, for one unit of these components. Hovercraft, which go over the sea too, keep the usual pace.</summary>
    internal static double DriveShareOf(IReadOnlyCollection<GroundComponentBlueprint> parts, GroundBattleRulesBlueprint? rules)
        => GroundFloating.IsBoat(parts) || parts.Any(p => p.Lift != GroundLiftKind.None) || parts.All(p => p.Kind != GroundComponentKind.Engine) ? 0
            : rules?.MarchPower is not { } power || GroundFloating.Hovers(parts) ? 1 : GroundGoing.PowerShare(parts, power);

    /// <summary>A group as the march sees it, by the members of it that are still in the fight.</summary>
    public static GroundMarchGroup MarchOf(GroupState g, ModDataStore data)
    {
        var living = Living(g).ToList();
        bool Drives(GroupMembers m) => Parts(m, data).Any(c => c.Kind == GroundComponentKind.Engine);
        int people = living.Where(m => IsPerson(m, data)).Sum(m => m.Count);
        bool mixed = people > 0 && OnFoot(g, data) == 0;
        return new GroundMarchGroup(g.Id, OnFoot(g, data), SeatsOf(mixed ? g with { Members = living.Where(Drives).ToList() } : g, data), mixed ? people : 0,
            living.Where(m => !IsPerson(m, data)).Sum(m => (Drives(m) ? 1 : -1) * m.Count))
        {
            ExtraSeats = living.Where(m => IsPerson(m, data)).Sum(m => m.Count * (GroundPowerArmour.SeatsFor(data.GroundDesigns[m.DesignId], data) - 1)),
            Dry = GroundFuel.IsDry(g) && living.Any(Drives),
            ExtraPace = living.Where(m => IsPerson(m, data)).Select(m => GroundPowerArmour.PaceOf(Parts(m, data))).DefaultIfEmpty(1).Min() - 1,
            DriveShare = living.Where(Drives).Select(m => DriveShareOf(data.GroundDesigns[m.DesignId].PartsIn(data).ToList(), data.GroundCombatRules[CoreIds.GroundCombatRules].Battle)).Where(s => s > 0).DefaultIfEmpty(0).Min(),
        };
    }

    /// <summary>
    /// The transport of each group on foot that gets one, by their ids. The largest first, each takes the first with seats left for all of it.
    /// </summary>
    /// <param name="can">Whether the first may ride in the second; null for always.</param>
    public static Dictionary<int, int> Pairs(IReadOnlyCollection<GroupState> groups, ModDataStore data, Func<GroupState, GroupState, bool>? can = null)
        => GroundMarch.Pairs(groups.Select(g => MarchOf(g, data)).ToList(), can == null ? null : (a, b) => can(groups.First(g => g.Id == a), groups.First(g => g.Id == b)));

    /// <summary>
    /// Whether nobody of an army has to walk: every group of soldiers has a transport, there is a vehicle with an engine to tow each gun
    /// without one, and every group of soldiers and vehicles together <see cref="GroundMarchGroup.RidesItself"/>.
    /// </summary>
    public static bool AllRide(IReadOnlyCollection<GroupState> groups, ModDataStore data)
        => GroundMarch.AllRide(groups.Select(g => MarchOf(g, data)).ToList());

    /// <summary>How fast an army marches: it keeps together, so all ride or all go at the pace of those who walk.</summary>
    public static double KmPerDay(IReadOnlyCollection<GroupState> groups, ModDataStore data, GroundBattleRulesBlueprint rules)
        => GroundMarch.KmPerDay(groups.Select(g => MarchOf(g, data)).ToList(), rules.MarchKmPerDay, rules.MountedMarchKmPerDay);

    /// <summary>
    /// Those who set an army's pace on the march, each kind once. Soldiers go on foot, at the pace on foot, unless their group has a transport
    /// or rides in its own vehicles: then only those count. Vehicles go on their running gear, at the mounted pace as their power has it, and guns behind them at that of the slowest when there is a vehicle to tow each;
    /// when there is not, their crews drag them on foot, and a group that has run out of fuel goes no faster either. Over open and level ground the slowest of them goes at <see cref="KmPerDay"/>.
    /// </summary>
    internal static List<MarchMover> MoversOf(IReadOnlyCollection<GroupState> groups, ModDataStore data, GroundBattleRulesBlueprint rules)
    {
        var march = groups.Select(g => MarchOf(g, data)).ToList();
        var riding = GroundMarch.Pairs(march).Keys.Concat(march.Where(g => g.RidesItself).Select(g => g.Id)).ToHashSet();
        bool towed = march.Sum(g => g.Tow) >= 0;
        var dry = march.Where(g => g.Dry).Select(g => g.Id).ToHashSet();
        var onFoot = new MarchMover(GroundMobility.Feet, rules.MarchKmPerDay);
        double mounted = rules.MountedMarchKmPerDay > 0 ? rules.MountedMarchKmPerDay : rules.MarchKmPerDay, slowest = GroundMarch.DriveKmPerDay(march, rules.MarchKmPerDay, mounted);
        var movers = new List<MarchMover>();
        foreach (var g in groups)
            foreach (var m in Living(g))
            {
                if (IsPerson(m, data))
                {
                    if (!riding.Contains(g.Id))
                        movers.Add(new MarchMover(GroundMobility.Feet, rules.MarchKmPerDay * GroundPowerArmour.PaceOf(Parts(m, data))));
                    continue;
                }
                var piece = data.GroundDesigns[m.DesignId].PartsIn(data).ToList();
                var clash = data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
                bool drives = !dry.Contains(g.Id) && (towed || Parts(m, data).Any(c => c.Kind == GroundComponentKind.Engine));
                double pace = DriveShareOf(piece, rules) is > 0 and var share ? Math.Max(rules.MarchKmPerDay, mounted * share) : GroundFloating.IsBoat(piece) ? mounted : slowest;
                // Its power does nothing for it on the water.
                movers.Add(drives ? new MarchMover(GroundGoing.MobilityOf(piece, false), pace, GroundGoing.PressureOf(piece, clash)) { OnWater = OnWater(piece, clash) * mounted / pace } : onFoot);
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
