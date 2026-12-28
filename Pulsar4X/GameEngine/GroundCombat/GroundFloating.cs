using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// How units float and how fast they go on water: vessels, which go nowhere else, hovercraft, which go over it on their cushion, and vehicles on
/// wheels or tracks with a swim drive.
/// <para>What floats pushes away as much water as it weighs, so its draft follows from its weight and from how long and wide its hull is. Weight and
/// buoyancy both grow with gravity: the draft is the same on every world.</para>
/// </summary>
public static class GroundFloating
{
    const double WaterKgM3 = 1000;
    /// <summary>The share of the box round the hull under water that the hull fills: a vessel is pointed in front and rounded below, a vehicle is a box.</summary>
    const double VesselFills = 0.55, VehicleFills = 0.85;
    /// <summary>How much of the hull has to stay out of the water.</summary>
    const double VesselFreeboardM = 0.35, VehicleFreeboardM = 0.15;
    const double LeastDraftM = 0.3, MostDraftM = 6;
    /// <summary>The keel of a vessel goes so much deeper than the armour round its parts, as a share of its beam.</summary>
    const double KeelShare = 0.2;

    public static bool IsBoat(IEnumerable<GroundComponentBlueprint> parts) => parts.Any(p => p.Kind == GroundComponentKind.RunningGear && p.Mobility == GroundMobility.Boat);
    public static bool Hovers(IEnumerable<GroundComponentBlueprint> parts) => parts.Any(p => p.Kind == GroundComponentKind.RunningGear && p.Mobility == GroundMobility.Hover);
    public static bool Swims(IEnumerable<GroundComponentBlueprint> parts) => parts.Any(p => p.Propulsion == GroundPropulsionKind.SwimDrive);
    /// <summary>It has the hull of a vessel: a bow, a deck and a deckhouse.</summary>
    public static bool HasDeck(IReadOnlyCollection<GroundComponentBlueprint> parts) => IsBoat(parts) || Hovers(parts);

    public static double KeelM(double beamM) => KeelShare * beamM;

    /// <summary>The length and the width of the hull without what stands on it, and its height up to the deck. Zeros when it has none of blocks.</summary>
    static (double LengthM, double BeamM, double HighM) HullOf(IEnumerable<GroundComponentBlueprint> parts)
    {
        var blocks = parts.FirstOrDefault(p => p.Kind == GroundComponentKind.Hull)?.Hull?.Blocks;
        if (blocks == null || blocks.Count == 0)
            return default;
        var afloat = blocks.Where(b => b.Name == "hull" || b.Name.StartsWith("bow")).ToList();
        var levels = afloat.SelectMany(b => b.Levels).ToList();
        return (levels.Max(l => l.FrontM) - levels.Min(l => l.RearM), 2 * levels.Max(l => l.HalfWidthM), levels.Max(l => l.ZM) - levels.Min(l => l.ZM));
    }

    static double DeepM(double kg, double lengthM, double beamM, double fills) => kg / (WaterKgM3 * lengthM * beamM * fills);

    /// <summary>What it weighs on the water: with its vehicle decks full, so that it never goes where it would run aground with them full.</summary>
    static double LadenKg(IEnumerable<GroundComponentBlueprint> parts) => parts.Sum(p => p.MassKg + p.DeckKg);

    /// <summary>How deep it lies in the water, or 0 for what does not float: a hovercraft is above it.</summary>
    public static double DraftM(IReadOnlyCollection<GroundComponentBlueprint> parts)
    {
        bool boat = IsBoat(parts);
        if (!boat && !Swims(parts) || HullOf(parts) is not { LengthM: > 0 } hull)
            return 0;
        return Math.Clamp(DeepM(LadenKg(parts) - parts.Sum(p => p.FloatsKg), hull.LengthM, hull.BeamM, boat ? VesselFills : VehicleFills), LeastDraftM, MostDraftM);
    }

    /// <summary>
    /// How fast it goes on water in a fight; 0 for what does not go on it. As on land an engine that is too weak for the weight makes it slower, and a
    /// vessel's drive takes no more power than it is made for.
    /// </summary>
    public static double SpeedOf(IReadOnlyCollection<GroundComponentBlueprint> parts, GroundClashRulesBlueprint rules)
    {
        var drives = parts.Where(p => p.WaterPace > 0).ToList();
        if (drives.Count == 0 || parts.All(p => p.Kind != GroundComponentKind.Engine))
            return 0;
        double takes = drives.Sum(d => d.ShaftKw), power = parts.Where(p => p.Kind == GroundComponentKind.Engine).Sum(GroundCustomHull.PowerKw);
        double used = takes > 0 && power > takes ? takes / power : 1;
        return FullSpeedOf(parts, rules) * Math.Min(1, used * ClashRunner.HauledKg(parts) / LadenKg(parts));
    }

    /// <summary>How fast it goes on water with an engine that is strong enough.</summary>
    public static double FullSpeedOf(IEnumerable<GroundComponentBlueprint> parts, GroundClashRulesBlueprint rules)
        => rules.VehicleSpeedMs * parts.Select(p => p.WaterPace).Where(p => p > 0).DefaultIfEmpty(0).Min() * FanShare(parts);

    /// <summary>What the thrust fans of a hovercraft make of its speed.</summary>
    public static double FanShare(IEnumerable<GroundComponentBlueprint> parts)
        => parts.Where(p => p.Propulsion == GroundPropulsionKind.ThrustFan).Select(p => p.SpeedShare).DefaultIfEmpty(1).Min();

    /// <summary>What a vessel, a hovercraft or a swimming vehicle lacks, in words that say what to add or take off; null when all is well.</summary>
    public static string? Problem(IReadOnlyCollection<GroundComponentBlueprint> parts)
    {
        const string engines = "a Combustion engine, a Gas turbine or an Electric drive";
        var gear = parts.Where(p => p.Kind == GroundComponentKind.RunningGear).ToList();
        var fans = parts.FirstOrDefault(p => p.Propulsion == GroundPropulsionKind.ThrustFan);
        var swim = parts.FirstOrDefault(p => p.Propulsion == GroundPropulsionKind.SwimDrive);
        bool boat = IsBoat(parts), hovers = Hovers(parts);
        if (!boat && !hovers && parts.FirstOrDefault(p => p.DeckKg > 0) is { } hold)
            return $"The {hold.Name} is for a vessel or a hovercraft that takes vehicles across water. Add a Marine propeller, a Marine waterjet or a Hover skirt, or take it off.";
        if (!boat && !hovers && fans == null && swim == null)
            return null;
        if (parts.FirstOrDefault(p => p.Lift != GroundLiftKind.None) is { } lift)
            return $"The {(gear.FirstOrDefault() ?? fans ?? swim)!.Name} is for water, and the {lift.Name} for the air. Take one of the two off.";
        if (gear.Select(p => p.Mobility).Distinct().Count() > 1 && (boat || hovers))
            return $"It goes on {(boat ? "water like a boat" : "an air cushion")} or on something else, and not on both. Take off all but one of {string.Join(", ", gear.Select(p => p.Name).Distinct())}."
                + (boat ? " A vehicle on wheels or tracks swims with a Swim drive." : "");
        if (swim != null && (boat || hovers || gear.Count == 0 || gear.Any(p => p.Legs > 0)))
            return $"The {swim.Name} is for a vehicle on wheels or tracks that is to cross water. {(boat || hovers ? "Take it off: this one goes on water without." : "Add wheels or tracks, or take it off.")}";
        if (fans != null && !hovers)
            return $"The {fans.Name} push a hovercraft. Add a Hover skirt, or take them off.";
        if (hovers && fans == null)
            return "Nothing pushes it along on its air cushion. Add Thrust fans.";
        if (hovers && gear.Count > 1)
            return "A hovercraft has one skirt with its lift fan. Take the others off.";
        if (parts.All(p => p.Kind != GroundComponentKind.Engine))
            return $"It has no engine to drive it on the water. Add {engines}.";
        if (parts.FirstOrDefault(p => p.Kind == GroundComponentKind.Engine && GroundPropulsion.DriveOf(p) is GroundDrive.Jet or GroundDrive.Turboshaft or GroundDrive.Rocket) is { } airborne)
            return $"The {airborne.Name} is for an aircraft and drives nothing on the water. Put {engines} in its place.";

        double kg = LadenKg(parts);
        string weighs = $"it weighs {kg / 1000:0.0} t{(parts.Any(p => p.DeckKg > 0) ? " with a full vehicle deck" : "")}";
        if (hovers)
            return gear[0].CarriesKg >= kg ? null : $"Its air cushion holds up {gear[0].CarriesKg / 1000:0.0} t, and {weighs}. Give it a stronger lift fan, or take weight off.";
        if (HullOf(parts) is not { LengthM: > 0 } hull)
            return null;
        double most = hull.HighM + (boat ? KeelM(hull.BeamM) - VesselFreeboardM : -VehicleFreeboardM), fills = boat ? VesselFills : VehicleFills;
        double floats = Math.Max(0, most) * WaterKgM3 * hull.LengthM * hull.BeamM * fills + parts.Sum(p => p.FloatsKg);
        return kg <= floats ? null : $"It would sink: its hull floats with up to {floats / 1000:0.0} t, and {weighs}. Take weight off, such as armour, or put its parts further apart, so that the hull is longer or wider."
            + (boat ? "" : " Larger floats on the swim drive help too.");
    }
}
