using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Api;

/// <summary>
/// One group as the march on the map sees it (<see cref="GroundMarch"/>): how many of it have to walk, how many seats it has, and whether it
/// can be towed.
/// </summary>
/// <param name="Id">Its number in the army, which decides who gets a seat when two groups on foot are the same size.</param>
/// <param name="OnFoot">How many of it have to walk when they do not ride: its soldiers, when it has only soldiers; otherwise 0.</param>
/// <param name="Seats">Seats in its vehicles that can drive; when it has soldiers of its own among them, only in those with an engine.</param>
/// <param name="SoldiersAmongVehicles">How many soldiers it has together with vehicles or guns; 0 when it has only the one or the other.</param>
/// <param name="Tow">Its vehicles with an engine, less its vehicles and guns without one.</param>
public readonly record struct GroundMarchGroup(int Id, int OnFoot, int Seats, int SoldiersAmongVehicles, int Tow)
{
    /// <summary>The seats that its soldiers need beyond one each: power armour takes several.</summary>
    public int ExtraSeats { get; init; }
    /// <summary>How much faster (above 0) or slower than soldiers its people go when they walk: 0.2 for a fifth faster.</summary>
    public double ExtraPace { get; init; }
    /// <summary>The seats for all its soldiers: in a transport, or in its own vehicles when it has some.</summary>
    public int SeatsNeeded => OnFoot + SoldiersAmongVehicles + ExtraSeats;
    /// <summary>It has soldiers and vehicles together, and rides by itself: its vehicles have seats for all its soldiers, and tow all in it without an engine.</summary>
    public bool RidesItself => SoldiersAmongVehicles > 0 && SeatsNeeded <= Seats && Tow >= 0;
    /// <summary>The seats that are left for other groups: its own soldiers come first.</summary>
    public int SpareSeats => SoldiersAmongVehicles > 0 ? Math.Max(0, Seats - SeatsNeeded) : Seats;
}

/// <summary>
/// Who rides in what on the march, and how fast an army goes along the map. The engine works it out for armies
/// (<c>GroundTransports</c>), and the group and formation builder for what a player puts together, by the same rules.
/// </summary>
public static class GroundMarch
{
    /// <summary>
    /// The transport of each group on foot that gets one, by their ids. The largest first, each takes the first with seats left for all of it.
    /// </summary>
    /// <param name="can">Whether the first may ride in the second, by their ids; null for always.</param>
    public static Dictionary<int, int> Pairs(IReadOnlyCollection<GroundMarchGroup> groups, Func<int, int, bool>? can = null)
    {
        var pairs = new Dictionary<int, int>();
        var left = groups.OrderBy(g => g.Id).Where(g => g.SpareSeats > 0).Select(g => (g.Id, Seats: g.SpareSeats)).ToList();
        if (left.Count == 0)
            return pairs;
        foreach (var g in groups.Where(g => g.OnFoot > 0).OrderByDescending(g => g.SeatsNeeded).ThenBy(g => g.Id))
        {
            int transport = left.FindIndex(t => t.Seats >= g.SeatsNeeded && (can == null || can(g.Id, t.Id)));
            if (transport < 0)
                continue;
            pairs[g.Id] = left[transport].Id;
            left[transport] = (left[transport].Id, left[transport].Seats - g.SeatsNeeded);
        }
        return pairs;
    }

    /// <summary>
    /// Whether nobody of an army has to walk: every group of soldiers has a transport, there is a vehicle with an engine to tow each gun
    /// without one, and every group of soldiers and vehicles together <see cref="GroundMarchGroup.RidesItself"/>.
    /// </summary>
    public static bool AllRide(IReadOnlyCollection<GroundMarchGroup> groups)
    {
        var pairs = Pairs(groups);
        int tow = 0;
        foreach (var g in groups)
        {
            if (g.OnFoot > 0)
            {
                if (!pairs.ContainsKey(g.Id))
                    return false;
                continue;
            }
            if (g.SoldiersAmongVehicles > 0 && !g.RidesItself)
                return false;
            tow += g.Tow;
        }
        return tow >= 0;
    }

    /// <summary>How fast an army marches: it keeps together, so all ride or all go at the pace of those who walk.</summary>
    public static double KmPerDay(IReadOnlyCollection<GroundMarchGroup> groups, double marchKmPerDay, double mountedMarchKmPerDay)
    {
        if (mountedMarchKmPerDay > 0 && AllRide(groups))
            return mountedMarchKmPerDay;
        var riding = Pairs(groups);
        var walks = groups.Where(g => g.OnFoot > 0 && !riding.ContainsKey(g.Id) || g.SoldiersAmongVehicles > 0 && !g.RidesItself).Select(g => g.ExtraPace).ToList();
        // Guns that nobody tows are dragged at the pace of soldiers.
        if (walks.Count == 0 || groups.Where(g => g.OnFoot == 0).Sum(g => g.Tow) < 0)
            walks.Add(0);
        return marchKmPerDay * (1 + walks.Min());
    }

    /// <summary>
    /// The groups of an army made of so many of each group design, by id, as they are when it is raised: each at full strength, numbered in the
    /// order of their designs' ids. A group design that is not there is left out.
    /// </summary>
    public static List<GroundMarchGroup> Of(GroundForcesView forces, IEnumerable<KeyValuePair<string, long>> groups)
    {
        var made = new List<GroundMarchGroup>();
        foreach (var (id, count) in groups.OrderBy(g => g.Key, StringComparer.Ordinal))
            if (forces.GroupDesigns.FirstOrDefault(g => g.Id == id) is { } design)
                for (long i = 0; i < count; i++)
                    made.Add(Of(forces, design.Units, made.Count + 1));
        return made;
    }

    /// <summary>One group of so many of each unit design, by id, at full strength.</summary>
    public static GroundMarchGroup Of(GroundForcesView forces, IReadOnlyDictionary<string, int> units, int id)
    {
        var members = units.Where(u => u.Value > 0).Select(u => (Design: forces.Designs.FirstOrDefault(d => d.Id == u.Key), u.Value)).Where(m => m.Design != null).ToList();
        int people = members.Where(m => m.Design!.Species != "").Sum(m => m.Value);
        bool mixed = people > 0 && members.Any(m => m.Design!.Species == "");
        return new GroundMarchGroup(id, mixed ? 0 : people, members.Where(m => !mixed || m.Design!.HasEngine).Sum(m => m.Value * m.Design!.Seats), mixed ? people : 0,
            members.Where(m => m.Design!.Species == "").Sum(m => m.Design!.HasEngine ? m.Value : -m.Value))
        {
            ExtraSeats = members.Where(m => m.Design!.Species != "").Sum(m => m.Value * (Math.Max(1, m.Design!.SeatsTaken) - 1)),
            ExtraPace = members.Where(m => m.Design!.Species != "").Select(m => m.Design!.MarchShare).DefaultIfEmpty(1).Min() - 1,
        };
    }

    /// <summary>
    /// How far these units, by the ids of their designs, get on full tanks, in km: as far as the vehicle that runs out first. Infinite when no engine
    /// of theirs burns fuel, as with micro-reactors; null when none of them has an engine. What a design has in its tanks and burns is added up over
    /// all its parts, whichever of them it is in.
    /// </summary>
    public static double? RangeKm(GroundForcesView forces, IEnumerable<string> units)
        => forces.Designs.Where(d => d.HasEngine && units.Contains(d.Id)).Min(d => (double?)(d.FuelKgPerKm > 0 ? d.FuelKg / d.FuelKgPerKm : double.PositiveInfinity));
}
