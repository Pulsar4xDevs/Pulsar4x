using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The gun mount of a land vehicle (<see cref="GroundGunMount"/>): which of its parts are on it, whether it is a turret or built into the hull, and what it
/// weighs. Every vehicle with a gun has one, whether its designer said something about it or not. Aircraft, vessels and hovercraft have none.
/// </summary>
internal static class GroundGunMounts
{
    /// <summary>A gun that is wider than this has a turret of its own, with nobody beside it unless its designer says so.</summary>
    const double WideGunM = 0.8;
    /// <summary>Without word from the designer so many of the crew are at the gun: a gunner, a loader and a commander.</summary>
    const int MostAtTheGun = 3;

    /// <summary>The mount of a vehicle, or null when it has none. One from before there were mounts has what its style was: a turret all round, or a casemate.</summary>
    /// <param name="parts">All that goes inside the hull.</param>
    public static GroundGunMount? Of(GroundCustomHullSpec spec, IReadOnlyList<GroundComponentBlueprint> parts, GroundCustomHullRulesBlueprint rules)
        => parts.All(p => p.Kind != GroundComponentKind.Gun) || parts.Any(p => p.Lift != GroundLiftKind.None) || GroundFloating.HasDeck(parts) ? null
            : spec.Mounts is [var own, ..] ? own : new() { ArcDeg = spec.Style == GroundHullStyle.Casemate ? rules.CasemateArcDeg : 360 };

    /// <summary>Its gun is in the hull itself, and not in a turret.</summary>
    public static bool IsCasemate(GroundGunMount mount, GroundCustomHullRulesBlueprint rules) => mount.ArcDeg <= rules.CasemateArcDeg;

    /// <summary>What a gunner aims through: it makes all guns of its vehicle hit better, and does nothing for spotting.</summary>
    public static bool IsSight(GroundComponentBlueprint part) => part.Kind == GroundComponentKind.Equipment && part.PlaceErrorShare < 1;

    /// <summary>A gun as a unit with these parts aims it. Of its own sights and those of the vehicle the better ones count.</summary>
    public static GroundComponentBlueprint Aimed(GroundComponentBlueprint gun, IEnumerable<GroundComponentBlueprint> parts)
    {
        double share = parts.Where(IsSight).Select(p => p.PlaceErrorShare).Append(1).Min();
        if (share >= gun.PlaceErrorShare)
            return gun;
        gun = gun.Copy();
        gun.PlaceErrorShare = share;
        return gun;
    }

    /// <summary>Which of the parts are on the mount: the guns with their sight, and the crew that its designer chose. Without a choice the first of the crew drives, and the next ones are at the gun.</summary>
    public static HashSet<int> PartsOn(GroundGunMount mount, IReadOnlyList<GroundComponentBlueprint> parts)
    {
        var numbers = GroundCustomHull.Numbers(parts);
        var guns = Enumerable.Range(0, parts.Count).Where(i => parts[i].Kind == GroundComponentKind.Gun).ToList();
        var crew = Enumerable.Range(0, parts.Count).Where(i => parts[i].Kind == GroundComponentKind.Crew).ToList();
        if (mount.Crew is { } chosen)
            crew = crew.Where(i => chosen.Contains(new(parts[i].UniqueID, numbers[i]))).ToList();
        else if (parts[guns.OrderBy(i => parts[i].Secondary).First()].SizeM[1] > WideGunM)
            crew.Clear();
        else
            crew = crew.Skip(parts.Any(p => p.Kind == GroundComponentKind.Engine) ? 1 : 0).Take(MostAtTheGun).ToList();
        return guns.Concat(crew).Concat(Enumerable.Range(0, parts.Count).Where(i => IsSight(parts[i]))).ToHashSet();
    }

    /// <summary>
    /// In a design whose crew was moved about before there were mounts, the driver is who sits lowest, and of those the one furthest in front. When that is one on the
    /// mount, the first of the crew has their place there: true, and it is to be arranged again.
    /// </summary>
    /// <param name="put">Where the player put them, or null.</param>
    public static bool AnotherDrives(IReadOnlyList<GroundComponentBlueprint> parts, IReadOnlyList<Vec3d> centres, IReadOnlyList<Vec3d?> put, HashSet<int> onMount)
    {
        var crew = Enumerable.Range(0, parts.Count).Where(i => parts[i].Kind == GroundComponentKind.Crew).ToList();
        if (!crew.Any(onMount.Contains) || crew.All(i => put[i] == null) || parts.All(p => p.Kind != GroundComponentKind.Engine))
            return false;
        // By the floor under each seat, to a hand's breadth.
        int driver = crew.OrderBy(i => Math.Round(centres[i].Z - parts[i].SizeM[2] / 2, 1)).ThenByDescending(i => centres[i].X).First();
        if (!onMount.Remove(driver))
            return false;
        onMount.Add(crew[0]);
        return true;
    }

    /// <summary>What the bearing, the ring and the drive weigh: the more, the heavier the guns are and the further they turn.</summary>
    public static double WeightKg(GroundGunMount mount, IEnumerable<GroundComponentBlueprint> parts, GroundCustomHullRulesBlueprint rules)
        => parts.Where(p => p.Kind == GroundComponentKind.Gun).Sum(p => p.MassKg) * (rules.MountKgPerGunKg + rules.RingKgPerGunKg * mount.ArcDeg / 360);

    /// <summary>The same hull with other names for its components, as a faction's profile has them.</summary>
    /// <param name="name">Null: without what it is said of.</param>
    public static GroundCustomHullSpec Renamed(GroundCustomHullSpec hull, Func<string, string?> name) => hull with
    {
        Places = hull.Places.Where(p => name(p.Component) != null).Select(p => p with { Component = name(p.Component)! }).ToList(),
        Mounts = hull.Mounts?.Select(m => m with { Crew = m.Crew?.Where(c => name(c.Component) != null).Select(c => c with { Component = name(c.Component)! }).ToList() }).ToList(),
    };
}
