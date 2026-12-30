using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The vehicles that carry supplies or fuel for others, and how far behind the fight each stands. A group moves as one, so for each clash those of a group that
/// fights are a group of their own, its support column, and are back in their group when the clash is over. The further up in the formations of its army a support group
/// is, the further back it stays, and each is refilled by the next one up that has the same (<see cref="GroundSupplyRulesBlueprint"/>).
/// </summary>
internal static class SupportTrucks
{
    /// <summary>What is added to the id of a group for its support column. An army has far fewer groups, and its ids go up in thousands.</summary>
    const int IdOffset = 500;

    /// <summary>
    /// A land vehicle with supplies or fuel for others. One with seats is a troop carrier, and stays with those it carries. One with a gun is there to supply others when that is most
    /// of what it carries: the load weighs more than its guns and their ammunition, and is a good part of the whole vehicle. A tank with a spare fuel tank is still a tank.
    /// </summary>
    /// <param name="loadKg">What it has for others.</param>
    internal static bool IsSupport(IReadOnlyCollection<GroundComponentBlueprint> parts, bool person, double loadKg, GroundSupplyRulesBlueprint rules)
    {
        if (person || loadKg <= 0 || parts.All(p => p.Kind != GroundComponentKind.Engine) || GroundFloating.IsBoat(parts) || parts.Any(p => p.Seats > 0 || p.DeckKg > 0))
            return false;
        var guns = parts.Where(p => p.Kind == GroundComponentKind.Gun).ToList();
        return guns.Count == 0 || !guns.Any(g => g.Indirect)
            && loadKg > guns.Sum(g => g.MassKg) + parts.Where(p => p.Kind == GroundComponentKind.Ammunition && p.Rounds > 0).Sum(p => p.MassKg)
            && loadKg >= rules.ArmedLoadShare * parts.Sum(p => p.MassKg);
    }

    /// <summary>The plates of its hull keep out rifle fire and fragments from the front, the sides and behind.</summary>
    internal static bool IsArmoured(IEnumerable<GroundComponentBlueprint> parts, GroundSupplyRulesBlueprint rules)
    {
        var layers = parts.Where(p => p.Hull != null).SelectMany(p => p.Hull!.Layers).ToList();
        return new[] { HullZone.Bow, HullZone.Broadside, HullZone.Stern }.All(zone => layers.Where(l => l.Zones.Contains(zone)).Sum(l => l.ThicknessMm) >= rules.ArmouredFromMm);
    }

    static IEnumerable<(ClashRunner.Piece Piece, int Count)> Living(GroupState g, ClashRunner runner)
        => g.Members.Where(m => (m.Condition & GroundCondition.Out) == 0).Select(m => (runner.PieceOf(m.DesignId), m.Count));

    static bool Fights(GroupState g, ClashRunner runner) => Living(g, runner).Any(m => m.Piece.Weapons.Count > 0 && !m.Piece.Supports);

    // ----- formations -----

    /// <summary>The formation that holds this one, "" for the army itself, and null for what holds the army.</summary>
    internal static string? Above(string formation) => formation == "" ? null : formation.LastIndexOf('.') is >= 0 and var dot ? formation[..dot] : "";

    /// <summary>A formation is another one or somewhere in it.</summary>
    internal static bool IsIn(string formation, string whole) => whole == "" || formation == whole || formation.StartsWith(whole + ".", StringComparison.Ordinal);

    /// <summary>
    /// For the groups of one army, by id: the formation that each supports, and how many levels behind the fight it is. A support column is on level 0. Another support group is on the level after the highest
    /// one below it that has the same as it, so that levels without any are left out, and on level 1 when there is none. A formation of only support groups is there for the one that holds it.
    /// </summary>
    internal static Dictionary<int, (string Supports, int Level)> Levels(IReadOnlyCollection<GroupState> groups, ClashRunner runner)
    {
        var fighting = groups.Where(g => Fights(g, runner)).Select(g => g.Formation ?? "").Distinct().ToList();
        string Supported(GroupState g)
        {
            string formation = g.Formation ?? "";
            while (g.TrucksOf == null && formation != "" && !fighting.Any(f => IsIn(f, formation)))
                formation = Above(formation)!;
            return formation;
        }
        var levels = groups.ToDictionary(g => g.Id, g => (Supports: Supported(g), Level: g.TrucksOf != null ? 0 : 1));
        var support = groups.Where(g => g.TrucksOf == null && !Fights(g, runner)).Select(g => (g.Id, levels[g.Id].Supports,
            Fuel: Living(g, runner).Any(m => m.Piece.Supports && m.Piece.CargoFuelKg > 0), Supplies: Living(g, runner).Any(m => m.Piece.Supports && m.Piece.SuppliesKg > 0)))
            .Where(g => g.Fuel || g.Supplies).OrderByDescending(g => g.Supports.Length == 0 ? 0 : g.Supports.Count(c => c == '.') + 1).ToList();
        foreach (var g in support)
            levels[g.Id] = (g.Supports, 1 + support.Where(o => o.Supports != g.Supports && IsIn(o.Supports, g.Supports) && (o.Fuel && g.Fuel || o.Supplies && g.Supplies)).Select(o => levels[o.Id].Level).DefaultIfEmpty(0).Max());
        return levels;
    }

    /// <summary>How far behind those whom it supports a group on a level stays.</summary>
    internal static double BehindM(int level, GroundSupplyRulesBlueprint rules) => level == 0 ? rules.BehindGroupM : rules.BehindLineM + (level - 1) * rules.LevelM;

    /// <summary>The groups of two armies that become one. Their formations stay apart.</summary>
    internal static List<GroupState> Together(IReadOnlyCollection<GroupState> army, IEnumerable<GroupState> others)
    {
        int first = army.Select(g => g.Formation).OfType<string>().Select(f => int.Parse(f.Split('.')[0])).DefaultIfEmpty(0).Max();
        return army.Concat(others.Select(g => g.Formation is not { } formation ? g
            : g with { Formation = string.Join('.', formation.Split('.').Select((n, i) => i == 0 ? (int.Parse(n) + first).ToString() : n)) })).Select((g, i) => g with { Id = i + 1 }).ToList();
    }

    // ----- the support column of a group -----

    /// <summary>
    /// A group without its support vehicles, and those. Null when it goes as it is: without any that are left, without anybody else who fights, with a vessel in it, or
    /// as artillery, which is in the rear itself. While they are still together, fighters who are short of fuel fill up.
    /// </summary>
    public static (GroupState Fighters, GroupState Trucks)? Split(GroupState g, ClashRunner runner)
    {
        var living = Living(g, runner).ToList();
        if (!living.Any(m => m.Piece.Supports) || !Fights(g, runner) || living.Any(m => m.Piece.Mobility == GroundMobility.Boat) || ClashState.IsArtillery(living))
            return null;

        var members = g.Members.ToLookup(m => runner.PieceOf(m.DesignId).Supports);
        IReadOnlyDictionary<string, int> Full(bool trucks)
            => runner.FullAmmo(members[trucks].Where(m => (m.Condition & GroundCondition.Out) == 0).GroupBy(m => m.DesignId).ToDictionary(m => m.Key, m => m.Sum(x => x.Count)));
        var (fighters, others) = (Full(false), Full(true));
        // Each has its part of what the group has, by what it can carry.
        var ammo = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var left = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (what, count) in g.Ammo)
        {
            int room = others.GetValueOrDefault(what);
            int theirs = room == 0 ? 0 : (int)((long)count * room / (room + fighters.GetValueOrDefault(what)));
            if (room > 0)
                ammo[what] = theirs;
            if (room == 0 || fighters.ContainsKey(what))
                left[what] = count - theirs;
        }
        int tanks = fighters.GetValueOrDefault(ClashRunner.Fuel), has = left.GetValueOrDefault(ClashRunner.Fuel);
        if (has < runner.Clash.ResupplyBelow * tanks && Math.Min(tanks - has, ammo.GetValueOrDefault(ClashRunner.CargoFuel)) is > 0 and var filled)
        {
            left[ClashRunner.Fuel] = has + filled;
            ammo[ClashRunner.CargoFuel] -= filled;
        }
        return (g with { Members = members[false].ToList(), Ammo = left }, g with { Id = g.Id + IdOffset, TrucksOf = g.Id, Members = members[true].ToList(), Ammo = ammo });
    }

    /// <summary>The whole group again after a clash. It is where its fighters are and as they are, or its support vehicles when nobody else is left.</summary>
    public static GroupState Rejoin(GroupState fighters, GroupState trucks)
    {
        var ammo = new SortedDictionary<string, int>(fighters.Ammo.ToDictionary(a => a.Key, a => a.Value), StringComparer.Ordinal);
        foreach (var (what, count) in trucks.Ammo)
            ammo[what] = ammo.GetValueOrDefault(what) + count;
        var leads = fighters.Members.Any(m => (m.Condition & GroundCondition.Out) == 0) ? fighters : trucks;
        return leads with
        {
            Id = fighters.Id, TrucksOf = null, Ammo = ammo,
            Members = fighters.Members.Concat(trucks.Members).OrderBy(m => m.DesignId, StringComparer.Ordinal).ThenBy(m => m.Condition).ToList(),
        };
    }

    /// <summary>Only the fighters or only the support vehicles have surrendered, and the others are still free. They stay two groups then: the ones are in the enemy's hands, the others fight on or go home.</summary>
    public static bool Parted(GroupState fighters, GroupState trucks)
        => fighters.Surrendered != trucks.Surrendered && new[] { fighters, trucks }.All(g => g.Members.Any(m => (m.Condition & GroundCondition.Out) == 0));

    /// <summary>The groups of an army whose prisoners are free again, those that were <see cref="Parted"/> being one again where both are there.</summary>
    public static List<GroupState> Reunited(IEnumerable<GroupState> groups)
    {
        var all = groups.ToList();
        foreach (var trucks in all.Where(g => GroupOf(g) != null).ToList())
            if (all.FindIndex(g => g.Id == GroupOf(trucks)) is >= 0 and var at)
            {
                all[at] = Rejoin(all[at], trucks);
                all.RemoveAll(g => g.Id == trucks.Id);
            }
        return all;
    }

    /// <summary>In a battle, the id of the group that support vehicles come from, also when they are <see cref="Parted"/> from it. Null for any other group.</summary>
    static int? GroupOf(GroupState g) => g.TrucksOf ?? (g.Id % 1000 > IdOffset ? g.Id - IdOffset : null);

    /// <summary>What reports call a group.</summary>
    public static string NameOf(GroupState g, string design) => GroupOf(g) is { } group ? $"{design} {group} support column" : $"{design} {g.Id}";
}
