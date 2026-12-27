using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;

namespace Pulsar4X.GroundCombat;

/// <summary>How units fare over different ground in a clash, by what they go on (<see cref="GroundMobility"/>).</summary>
public static class GroundGoing
{
    /// <summary>
    /// What a unit of these components goes on: its running gear, the heaviest when it has several kinds. Soldiers go on foot, and so does a
    /// vehicle or gun without running gear, which its crew drags. Null for running gear that does not say what kind it is.
    /// </summary>
    internal static GroundMobility? MobilityOf(IEnumerable<GroundComponentBlueprint> parts, bool person)
    {
        var gear = person ? null : parts.Where(c => c.Kind == GroundComponentKind.RunningGear).MaxBy(c => c.MassKg);
        return gear == null ? GroundMobility.Feet : gear.Mobility;
    }

    /// <summary>The share of its full speed that is left to a unit on some ground; 0 where nobody can go.</summary>
    /// <param name="cover">Of the ground there, 0 to 1. Enough of it is woods, which never make the ground under them faster.</param>
    /// <param name="climb">Metres up for each metre ahead. Downhill counts as level.</param>
    internal static double Share(GroundMobility? mobility, SurfaceKind ground, double cover, double climb, GroundClashRulesBlueprint rules)
    {
        double shared = rules.GroundSpeed.GetValueOrDefault(ground, 1);
        if (shared <= 0)
            return 0;
        var own = mobility is { } kind ? rules.Mobility.GetValueOrDefault(kind) : null;
        double share = own?.GroundSpeed.GetValueOrDefault(ground, shared) ?? shared;
        if (own != null && cover >= rules.WoodsAtCover)
            share = Math.Min(share, own.WoodsSpeed);
        return share / (1 + (own?.ClimbSlowdown ?? rules.ClimbSlowdown) * Math.Max(0, climb));
    }

    /// <summary>The ground that players are told of. The words after a speed: "slowest on sand".</summary>
    static readonly (string Name, string On, SurfaceKind Kind, bool Woods)[] _grounds =
    {
        ("Lowland", "on lowland", SurfaceKind.Lowland, false), ("Regolith", "on regolith", SurfaceKind.Regolith, false), ("Sand", "on sand", SurfaceKind.Sand, false),
        ("Rock", "on rock", SurfaceKind.Rock, false), ("Ice", "on ice", SurfaceKind.Ice, false), ("Woods and other cover", "in woods", SurfaceKind.Lowland, true),
    };

    /// <summary>What the player is told of a kind of mobility. Null when the rules have no table for it.</summary>
    internal static GroundMobilityView? ViewOf(GroundMobility? mobility, GroundClashRulesBlueprint rules)
    {
        if (mobility is not { } kind || !rules.Mobility.ContainsKey(kind))
            return null;
        var going = _grounds.Select(g => (g.On, View: new GroundGoingView(g.Name, Share(kind, g.Kind, g.Woods ? 1 : 0, 0, rules)))).ToList();
        // Off the plains.
        double fares = going.Skip(1).Average(g => g.View.Share);
        var worst = going.Skip(1).OrderBy(g => g.View.Share).Take(2).ToList();
        string name = kind switch { GroundMobility.HalfTrack => "Half-track", GroundMobility.Feet => "On foot", _ => kind.ToString() };
        return new GroundMobilityView($"{name}: {(fares >= 0.8 ? "good" : fares >= 0.65 ? "fair" : "poor")} cross-country, slowest {worst[0].On} and {worst[1].On}",
            going.Select(g => g.View).Append(new GroundGoingView("Lowland, uphill 1 in 5", Share(kind, SurfaceKind.Lowland, 0, 0.2, rules))).ToList());
    }
}
