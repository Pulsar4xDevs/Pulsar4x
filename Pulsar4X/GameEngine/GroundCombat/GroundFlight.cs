using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>What a world does to aircraft.</summary>
/// <param name="AirKgM3">Density of its air at the ground.</param>
/// <param name="GravityMs2">At the ground.</param>
/// <param name="OxygenKPa">Partial pressure of oxygen, for engines that breathe.</param>
public readonly record struct FlightWorld(double AirKgM3, double GravityMs2, double OxygenKPa)
{
    public static readonly FlightWorld Earth = new(ClashState.EarthAirKgM3, 9.81, 21);

    public static FlightWorld Of(Entity body) => new(EntryAir.Of(body)?.SurfaceDensityKgM3 ?? 0, body.Need<SystemBodyInfoDB>().Gravity,
        InteriorAtmosphere.Of(body, body.Manager.Game.StartingGameData).OxygenKPa);
}

/// <summary>What an aircraft can do on a world.</summary>
/// <param name="Problem">Why it cannot fly there; empty when it can.</param>
/// <param name="Load">Full loads of munitions that it lifts. The rest is 0 when it cannot fly.</param>
/// <param name="RadiusKm">How far away it can attack and come back.</param>
/// <param name="FuelKgPerKm">Of the one aircraft, in that gravity.</param>
public sealed record FlightRating(string Problem, double Load, double RadiusKm, double FuelKgPerKm, double SpeedMs)
{
    internal static FlightRating No(string why) => new(why, 0, 0, 0, 0);
}

/// <summary>
/// Whether, how far and with what an aircraft flies. Wings and rotors lift in proportion to the density of the air, rotors giving out sooner
/// than wings; thrusters need no air. Everything weighs less in lower gravity: there the same lift carries more, and the same fuel goes further.
/// </summary>
public static class GroundFlight
{
    public static bool IsAircraft(GroundDesignBlueprint design, ModDataStore data)
        => design.Components.Any(c => data.GroundComponents.TryGetValue(c, out var part) && part.Lift != GroundLiftKind.None);

    /// <summary>Whether any of a group's members is an aircraft: such a group flies from an airfield, and marches in no army.</summary>
    public static bool IsAirGroup(GroundGroupBlueprint group, ModDataStore data)
        => group.Members.Keys.Any(m => data.GroundDesigns.TryGetValue(m, out var design) && IsAircraft(design, data));

    /// <summary>What an aircraft of these parts flies for: one with any gun, rack or pod for the ground attacks it, one with only weapons for the air is a fighter, and one with none looks.</summary>
    internal static GroundAirRole RoleOf(IReadOnlyCollection<GroundComponentBlueprint> parts)
        => parts.Any(p => p.Kind == GroundComponentKind.Gun && p.RangeM > 0) ? GroundAirRole.Strike : parts.Any(p => p.Kind == GroundComponentKind.Gun && p.AirToAirRangeM > 0) ? GroundAirRole.Fighter : GroundAirRole.Recon;

    /// <summary>What a whole group flies for, and how high: what the first in the order of <see cref="GroundAirRole"/> of its aircraft does, and no higher than all of them can.</summary>
    public static (GroundAirRole Role, GroundAirBand Band) TaskOf(IEnumerable<string> designs, ModDataStore data)
    {
        var all = designs.Select(d => data.GroundDesigns[d].GearIn(data).ToList()).ToList();
        var rules = data.GroundCombatRules[CoreIds.GroundCombatRules].Air;
        if (all.Count == 0 || rules == null)
            return default;
        var role = all.Min(RoleOf);
        var wanted = role switch { GroundAirRole.Fighter => rules.FighterBand, GroundAirRole.Recon => rules.ReconBand, _ => GroundAirBand.Low };
        var ceiling = all.SelectMany(parts => parts).Where(p => p.Lift != GroundLiftKind.None).Min(p => p.Ceiling);
        return (role, wanted < ceiling ? wanted : ceiling);
    }

    public static FlightRating Rate(GroundDesignBlueprint design, ModDataStore data, FlightWorld world)
        => Rate(design.PartsIn(data).ToList(), data.GroundCombatRules[CoreIds.GroundCombatRules].Air, world);

    internal static FlightRating Rate(IReadOnlyCollection<GroundComponentBlueprint> parts, GroundAirRulesBlueprint? rules, FlightWorld world)
    {
        var lifts = parts.Where(p => p.Lift != GroundLiftKind.None).ToList();
        if (rules == null || lifts.Count == 0)
            return FlightRating.No("It is no aircraft.");
        if (parts.All(p => p.Kind != GroundComponentKind.Engine))
            return FlightRating.No("It has no engine.");
        double gravity = world.GravityMs2 / FlightWorld.Earth.GravityMs2;
        if (ClashRunner.NeedsOxygenOf(parts) is var oxygen && world.OxygenKPa < oxygen)
            return FlightRating.No($"Its engine needs {oxygen:0.#} kPa of oxygen, and the air there has {world.OxygenKPa:0.#}.");
        var working = lifts.Where(l => world.AirKgM3 >= l.LeastAirKgM3).ToList();
        if (working.Count == 0)
            return FlightRating.No($"The air is too thin for its {(lifts[0].Lift == GroundLiftKind.Rotors ? "rotors" : "wings")}: they need {lifts.Min(l => l.LeastAirKgM3):0.##} kg/m³, and it has {world.AirKgM3:0.###}.");

        double lifted = LiftedKg(lifts, world);
        double weapons = parts.Where(p => p.Kind == GroundComponentKind.Ammunition).Sum(p => p.MassKg), empty = parts.Sum(p => p.MassKg + p.FuelKg) - weapons;
        // Its racks are made for one load at the weight that it has on Earth.
        double load = weapons <= 0 ? lifted >= empty ? 1 : 0 : Math.Min((lifted - empty) / weapons, Math.Min(rules.MostLoads, Math.Max(1, 1 / gravity)));
        if (load < rules.LeastLoad)
            return FlightRating.No($"It is too heavy: with fuel and a full load it weighs {(empty + weapons) / 1000:0.0} t, and there it lifts {lifted / 1000:0.0} t.");

        double perKm = parts.Sum(p => p.FuelKgPerKm) * gravity, speed = working.Min(l => l.AirSpeedMs);
        // Engines of a player's own say how much they carry; those of the game data are made for whatever their aircraft weigh.
        var engines = parts.Where(p => p.Kind == GroundComponentKind.Engine).ToList();
        if (engines.All(e => e.HaulsKg > 0))
        {
            double weighs = (empty + load * weapons) * gravity, share = engines.Sum(e => e.HaulsKg) / weighs;
            if (share < 0.5)
                return FlightRating.No($"Its engine is too weak: there the aircraft weighs as much as {weighs / 1000:0.0} t on Earth, and it is made for {engines.Sum(e => e.HaulsKg) / 1000:0.0} t.");
            speed *= Math.Min(1, Math.Sqrt(share));
        }
        double radius = perKm <= 0 ? double.PositiveInfinity : parts.Sum(p => p.FuelKg) * (1 - rules.ReserveShare) / perKm / 2;
        return new FlightRating("", load, radius, perKm, speed);
    }

    /// <summary>The mass that wings, rotors and thrusters hold up on a world: none for those that its air is too thin for.</summary>
    internal static double LiftedKg(IEnumerable<GroundComponentBlueprint> parts, FlightWorld world)
        => parts.Where(p => p.Lift != GroundLiftKind.None && world.AirKgM3 >= p.LeastAirKgM3).Sum(l => l.LiftKg * (l.Lift == GroundLiftKind.Thrusters ? 1 : world.AirKgM3 / FlightWorld.Earth.AirKgM3))
            / (world.GravityMs2 / FlightWorld.Earth.GravityMs2);

    /// <summary>What a whole group can do: no more than the worst of its aircraft.</summary>
    public static FlightRating Rate(IEnumerable<string> designs, ModDataStore data, FlightWorld world)
    {
        var all = designs.Distinct().Order(StringComparer.Ordinal).Select(d => Rate(data.GroundDesigns[d], data, world)).ToList();
        return all.FirstOrDefault(r => r.Problem != "") ?? (all.Count == 0 ? FlightRating.No("It has no aircraft left.")
            : new FlightRating("", all.Min(r => r.Load), all.Min(r => r.RadiusKm), all.Max(r => r.FuelKgPerKm), all.Min(r => r.SpeedMs)));
    }
}
