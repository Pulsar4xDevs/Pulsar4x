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

    /// <summary>What a track, wheel or axle stands on, estimated: a track with all of its length, a tyre with a short stretch of its round.</summary>
    internal static double ContactM2(GroundComponentBlueprint gear) => gear.Kind != GroundComponentKind.RunningGear || gear.Mobility is GroundMobility.Hover or GroundMobility.Boat ? 0
        : gear.Mobility is GroundMobility.Tracks or GroundMobility.HalfTrack ? gear.SizeM[0] * gear.SizeM[1]
        : gear.Legs > 0 ? gear.Legs * FootLongM(gear.LegM) * 0.7 * FootLongM(gear.LegM)
        // Two tyres on an axle, 30 cm wide unless it says more.
        : 0.3 * (gear.WheelM > 0 ? gear.WheelM : gear.SizeM[0]) * (GroundHullLayout.IsAxle(gear) ? 2 * (gear.WheelWideM > 0 ? gear.WheelWideM : 0.3) : gear.SizeM[1]);

    /// <summary>The length of the foot of a leg that holds the belly so high. It is 0.7 of that wide.</summary>
    public static double FootLongM(double legM) => 0.35 + 0.25 * legM;

    /// <summary>
    /// The pressure under the wheels of a vehicle on Earth: more than its weight spread over all it stands on, since a track sags between its road
    /// wheels, and the less so the more of them there are and the nearer they stand together. 0 when its running gear does not say how many wheels it has.
    /// </summary>
    internal static double PressureKPa(IReadOnlyCollection<GroundComponentBlueprint> parts)
    {
        var gear = parts.Where(p => p.Wheels > 0 && ContactM2(p) > 0).ToList();
        double carries = gear.Sum(p => ContactM2(p) * (p.Mobility is GroundMobility.Tracks or GroundMobility.HalfTrack ? p.Wheels / (p.Wheels + 2 * p.TrackStretch) : 1));
        return carries <= 0 ? 0 : parts.Sum(p => p.MassKg) * 9.81 / 1000 / carries;
    }

    /// <summary>That pressure, against what is usual for what it goes on: more than 1 sinks in. 1 when nothing is known of it, and for a gun without an engine, which goes as fast as it is pushed or towed.</summary>
    internal static double PressureOf(IReadOnlyCollection<GroundComponentBlueprint> parts, GroundClashRulesBlueprint rules)
        => parts.Any(p => p.Kind == GroundComponentKind.Engine) && PressureKPa(parts) is > 0 and var kPa && MobilityOf(parts, false) is { } kind && rules.Mobility.GetValueOrDefault(kind) is { PressureKPa: > 0 } usual ? Math.Round(kPa / usual.PressureKPa, 2) : 1;

    /// <summary>What the power of a vehicle for its weight makes of a speed. 1 when nothing limits its engine, as in old data.</summary>
    internal static double PowerShare(IReadOnlyCollection<GroundComponentBlueprint> parts, GroundPowerPaceBlueprint rules)
    {
        double power = ClashRunner.HauledKg(parts) / parts.Sum(p => p.MassKg);
        double Share(double of) => of <= 1 ? of : Math.Min(rules.Most, Math.Pow(of, rules.Returns));
        return double.IsFinite(power) ? Share(power) / Share(rules.Usual) : 1;
    }

    /// <summary>What a pressure leaves of the speed on some ground, 1 for the usual one and where the ground is hard.</summary>
    static double Sinking(double pressure, SurfaceKind ground, bool woods, GroundClashRulesBlueprint rules)
        => pressure != 1 && Math.Max(rules.SoftGround.GetValueOrDefault(ground), woods ? rules.SoftWoods : 0) is > 0 and var soft
            ? 1 + soft * (Math.Clamp(Math.Pow(pressure, -0.4), rules.LeastPressureShare, rules.MostPressureShare) - 1) : 1;

    /// <summary>The share of its full speed that is left to a unit on some ground; 0 where nobody can go. How anybody goes on water, <see cref="ShareAt"/> says.</summary>
    /// <param name="cover">Of the ground there, 0 to 1. Enough of it is woods, which never make the ground under them faster.</param>
    /// <param name="climb">Metres up for each metre ahead. Downhill counts as level.</param>
    /// <param name="pressure">On the ground, against the usual (<see cref="PressureOf"/>).</param>
    /// <param name="way">A road is hard whatever is under it, and nobody has to use one that is slower than the ground beside it.</param>
    internal static double Share(GroundMobility? mobility, SurfaceKind ground, double cover, double climb, GroundClashRulesBlueprint rules, double pressure = 1, GroundWay way = GroundWay.None)
    {
        if (mobility == GroundMobility.Boat)
            return 0;
        if (way == GroundWay.Ford)
            return rules.FordSpeed;
        var own = mobility is { } kind ? rules.Mobility.GetValueOrDefault(kind) : null;
        if (way != GroundWay.None)
            return Math.Max((own?.RoadSpeed ?? 1) / (1 + (own?.ClimbSlowdown ?? rules.ClimbSlowdown) * Math.Max(0, climb)), Share(mobility, ground, cover, climb, rules, pressure));
        double shared = rules.GroundSpeed.GetValueOrDefault(ground, 1);
        if (shared <= 0)
            return 0;
        double share = own?.GroundSpeed.GetValueOrDefault(ground, shared) ?? shared;
        if (own != null && cover >= rules.WoodsAtCover)
            share = Math.Min(share, own.WoodsSpeed);
        return share * Sinking(pressure, ground, cover >= rules.WoodsAtCover, rules) / (1 + (own?.ClimbSlowdown ?? rules.ClimbSlowdown) * Math.Max(0, climb));
    }

    /// <summary>The share of its full speed on land that a piece has in a cell of a battlefield: that on water where it goes on it, unless a bridge or a ford is faster.</summary>
    internal static double ShareAt(ClashRunner.Piece piece, BattleTerrain ground, int cell, double climb, GroundClashRulesBlueprint rules)
    {
        double share = Share(piece.Mobility, ground.Ground[cell], ground.Cover[cell], climb, rules, piece.Pressure, ground.WayAt(cell));
        return piece.WaterSpeedMs > 0 && ground.Ground[cell] == SurfaceKind.Ocean ? Math.Max(share, piece.WaterSpeedMs / piece.SpeedMs) : share;
    }

    /// <summary>
    /// By cell, whether a piece can cross it. Vehicles and soldiers: as <see cref="BattleTerrain.OpenCells"/>, and one that swims every water too. A
    /// hovercraft: every water, roads, and land that is neither steep nor thickly wooded. A vessel: water as deep as its draft. Nobody crosses lava.
    /// </summary>
    internal static bool[] OpenTo(ClashRunner.Piece piece, BattleTerrain ground, GroundClashRulesBlueprint rules)
    {
        if (piece.Mobility == GroundMobility.Boat)
            return ground.NavigableCells(piece.DraftM);
        var open = ground.OpenCells(rules);
        for (int cell = 0; cell < open.Length; cell++)
            if (ground.Ground[cell] == SurfaceKind.Ocean)
                open[cell] |= piece.WaterSpeedMs > 0;
            else if (piece.Mobility == GroundMobility.Hover && ground.WayAt(cell) == GroundWay.None)
                open[cell] &= ground.SteepnessAt(cell) <= rules.HoverMostClimb && ground.Cover[cell] <= rules.HoverMostCover;
        // Level ground between slopes that it cannot get up is of no use to a hovercraft.
        return piece.Mobility == GroundMobility.Hover ? Largest(ground, open) : open;
    }

    /// <summary>What everybody in a group can cross; null for one of soldiers and land vehicles alone, who all share <see cref="BattleTerrain.OpenCells"/>.</summary>
    internal static bool[]? OpenTo(IEnumerable<ClashRunner.Piece> group, BattleTerrain ground, GroundClashRulesBlueprint rules)
    {
        var pieces = group.Distinct().ToList();
        return pieces.All(p => !p.OnWater) ? null : pieces.Select(p => OpenTo(p, ground, rules)).Aggregate((a, b) => a.Zip(b, (x, y) => x && y).ToArray());
    }

    static bool[] Largest(BattleTerrain ground, bool[] open)
    {
        var (left, largest) = ((bool[])open.Clone(), new List<int>());
        for (int cell = 0; cell < open.Length; cell++)
        {
            if (!left[cell])
                continue;
            var region = ground.JoinedTo(cell, left);
            foreach (int c in region)
                left[c] = false;
            if (region.Count > largest.Count)
                largest = region;
        }
        var kept = new bool[open.Length];
        foreach (int c in largest)
            kept[c] = true;
        return kept;
    }

    /// <summary>The ground that players are told of. The words after a speed: "slowest on sand".</summary>
    static readonly (string Name, string On, SurfaceKind Kind, bool Woods)[] _grounds =
    {
        ("Lowland", "on lowland", SurfaceKind.Lowland, false), ("Regolith", "on regolith", SurfaceKind.Regolith, false), ("Sand", "on sand", SurfaceKind.Sand, false),
        ("Rock", "on rock", SurfaceKind.Rock, false), ("Ice", "on ice", SurfaceKind.Ice, false), ("Woods and other cover", "in woods", SurfaceKind.Lowland, true),
    };

    /// <summary>What the player is told of a kind of mobility. Null when the rules have no table for it.</summary>
    internal static GroundMobilityView? ViewOf(GroundMobility? mobility, GroundClashRulesBlueprint rules, double pressure = 1)
    {
        if (mobility is not { } kind || !rules.Mobility.ContainsKey(kind))
            return null;
        var going = _grounds.Select(g => (g.On, View: new GroundGoingView(g.Name, Share(kind, g.Kind, g.Woods ? 1 : 0, 0, rules, pressure)))).ToList();
        // Off the plains.
        double fares = going.Skip(1).Average(g => g.View.Share);
        var worst = going.Skip(1).OrderBy(g => g.View.Share).Take(2).ToList();
        string name = kind switch { GroundMobility.HalfTrack => "Half-track", GroundMobility.Feet => "On foot", _ => kind.ToString() };
        return new GroundMobilityView($"{name}: {(fares >= 0.8 ? "good" : fares >= 0.65 ? "fair" : "poor")} cross-country, slowest {worst[0].On} and {worst[1].On}",
            going.Select(g => g.View).Append(new GroundGoingView("Road", Share(kind, SurfaceKind.Lowland, 0, 0, rules, pressure, GroundWay.Road))).Append(new GroundGoingView("Lowland, uphill 1 in 5", Share(kind, SurfaceKind.Lowland, 0, 0.2, rules, pressure))).ToList());
    }
}
