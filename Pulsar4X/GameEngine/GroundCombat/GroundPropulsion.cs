using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// How the engines of an aircraft and what they push it with go together: a piston engine, a turbine or an electric drive turns a propeller, a jet
/// engine blows out of an exhaust or turns a propeller, a turboshaft engine turns a rotor or a propeller, and a rocket engine feeds lift thrusters.
/// The fans of tilting pods and wings that beat hang on the engine themselves, and need neither propeller nor exhaust.
/// An aircraft from before there were propellers and exhausts has neither, and flies by the figures of its engines alone, as it always did.
/// </summary>
internal static class GroundPropulsion
{
    /// <summary>What one kilowatt on a shaft carries through the air at full speed, kg. That of a turboshaft engine by its template too.</summary>
    const double HaulsKgPerShaftKw = 5;
    /// <summary>What a kilonewton of a jet does.</summary>
    const double HaulsKgPerKn = 408;
    /// <summary>Of what a ground engine burns on a kilometre across country, so much on one in the air: it is over in a fraction of the time.</summary>
    const double ShaftFuelShare = 0.07;
    /// <summary>A jet engine that turns a propeller pulls more and burns less.</summary>
    const double TurbopropThrust = 1.1, TurbopropFuel = 0.65;
    /// <summary>A gas turbine without a propeller, that only blows.</summary>
    const double BlownTurbineThrust = 0.6;
    /// <summary>Of what an engine carries on a propeller, so much on the fans of tilting pods, which are small for what they hold up, and so much on wings that beat. And what they burn for it.</summary>
    const double FanPull = 0.72, FanFuel = 1.5, BeatPull = 1.3, BeatFuel = 0.7;
    /// <summary>What a propeller makes of an engine that is too strong or too weak for it.</summary>
    const double LeastPull = 0.4, MostPull = 1.15;
    /// <summary>The most exhausts that a design from before there were any gets.</summary>
    const int MostExhausts = 4;

    /// <summary>What kind of engine a component is, by the properties of the template that it was made from, whatever its id is.</summary>
    public static GroundDrive DriveOf(GroundComponentBlueprint part)
    {
        bool Has(string property) => part.TemplateValues.ContainsKey(property);
        return part.Kind != GroundComponentKind.Engine ? GroundDrive.None
            : Has("PowerKw") ? Has("ExchangerPercent") ? GroundDrive.GasTurbine : part.NeedsKw > 0 || Has("Source") ? GroundDrive.Electric : GroundDrive.Combustion
            : Has("ShaftKw") ? GroundDrive.Turboshaft
            : Has("BypassPercent") ? GroundDrive.Jet
            : Has("ThrustKn") ? GroundDrive.Rocket : GroundDrive.None;
    }

    /// <summary>It was made for a vehicle on the ground: what it burns is for a kilometre across country.</summary>
    internal static bool OfTheGround(GroundComponentBlueprint engine) => DriveOf(engine) is GroundDrive.Combustion or GroundDrive.GasTurbine or GroundDrive.Electric;

    /// <summary>The fuel in the weight of the components is not counted again: that in tanks, and in ground engines from before there were any.</summary>
    static double FuelOnTopKg(IEnumerable<GroundComponentBlueprint> parts) => parts.Where(p => p.Kind != GroundComponentKind.FuelTank && !OfTheGround(p)).Sum(p => p.FuelKg);

    static bool IsOwnTank(GroundComponentBlueprint part) => part.Kind == GroundComponentKind.FuelTank && !part.FuelForOthers;

    /// <summary>An engine that has its fuel in it, as those of aircraft do and those of old designs that could not be converted.</summary>
    static bool HasItsFuel(GroundComponentBlueprint engine) => engine.FuelKg > 0 || !OfTheGround(engine);

    /// <summary>Of the power that its electric motors need, what the power supplies give: 1 when that is enough, and for a unit without such motors.</summary>
    public static double PoweredShare(IReadOnlyCollection<GroundComponentBlueprint> parts)
        => parts.Where(p => p.Kind == GroundComponentKind.Engine).Sum(p => p.NeedsKw) is > 0 and var needs ? Math.Min(1, parts.Where(p => p.Kind == GroundComponentKind.PowerSupply).Sum(p => p.PowerKw) / needs) : 1;

    /// <summary>
    /// What one engine burns a kilometre, of what is in the tanks of its unit. An electric motor burns what its share of the fuel cells does. Tanks with and without oxygen are emptied together.
    /// </summary>
    static double BurnOf(GroundComponentBlueprint engine, IReadOnlyCollection<GroundComponentBlueprint> parts)
    {
        if (HasItsFuel(engine))
            return engine.FuelKgPerKm;
        double burns = engine.FuelKgPerKm;
        if (engine.NeedsKw > 0)
        {
            double needs = parts.Where(p => p.Kind == GroundComponentKind.Engine).Sum(p => p.NeedsKw);
            var supplies = parts.Where(p => p.Kind == GroundComponentKind.PowerSupply).ToList();
            burns = supplies.Sum(p => p.FuelKgPerKm) * Math.Min(1, needs / Math.Max(1, supplies.Sum(p => p.PowerKw))) * engine.NeedsKw / needs;
        }
        var tanks = parts.Where(p => IsOwnTank(p) && p.FuelKg > 0).ToList();
        return tanks.Count == 0 ? burns : burns * tanks.Sum(t => t.FuelKg) / tanks.Sum(t => t.FuelKg / t.FuelBurnShare);
    }

    /// <summary>What a unit burns on a kilometre across country.</summary>
    public static double BurnOf(IReadOnlyCollection<GroundComponentBlueprint> parts) => parts.Where(p => p.Kind == GroundComponentKind.Engine).Sum(e => BurnOf(e, parts));

    /// <summary>
    /// The fuel for its own engines, and what it has for others: that in tanks marked so, and of its own what is more than it needs for <paramref name="ownKm"/>. An aircraft keeps all of its own.
    /// </summary>
    /// <param name="ownKm"><see cref="GroundBattleRulesBlueprint.OwnFuelKm"/>; 0: none of its own is for others.</param>
    public static (double OwnKg, double ForOthersKg) FuelOf(IReadOnlyCollection<GroundComponentBlueprint> parts, double ownKm)
    {
        double own = parts.Where(p => !p.FuelForOthers).Sum(p => p.FuelKg), others = parts.Where(p => p.FuelForOthers).Sum(p => p.FuelKg);
        double spare = ownKm <= 0 || parts.Any(p => p.Lift != GroundLiftKind.None) ? 0 : Math.Max(0, own - ownKm * BurnOf(parts));
        return (own - spare, others + spare);
    }

    /// <summary>The oxygen in the air that the engines need: that of the one that needs most, and none for those whose tanks all have oxygen in them.</summary>
    public static double NeedsOxygenOf(IEnumerable<GroundComponentBlueprint> parts)
    {
        var all = parts.ToList();
        bool own = all.Any(IsOwnTank) && all.Where(IsOwnTank).All(t => t.OwnOxygen);
        return all.Where(p => !own || p.Kind != GroundComponentKind.PowerSupply && HasItsFuel(p)).Select(p => p.NeedsOxygenKPa).Append(0).Max();
    }

    /// <summary>What the ground engines of a unit lack to run, in words that say what to add; null when they have it.</summary>
    public static string? Unfuelled(IReadOnlyCollection<GroundComponentBlueprint> parts)
    {
        var engines = parts.Where(p => p.Kind == GroundComponentKind.Engine && !HasItsFuel(p)).ToList();
        if (engines.FirstOrDefault(e => e.NeedsKw > 0) is { } motor && parts.All(p => p.Kind != GroundComponentKind.PowerSupply))
            return $"The {motor.Name} has no power. Add a Power supply.";
        if (parts.FirstOrDefault(p => p.Kind == GroundComponentKind.PowerSupply) is { } idle && engines.All(e => e.NeedsKw <= 0))
            return $"The {idle.Name} has nothing to drive. Add an Electric drive, or take it off.";
        return parts.Any(IsOwnTank) || (engines.FirstOrDefault(e => e.FuelKgPerKm > 0) ?? parts.FirstOrDefault(p => p.Kind == GroundComponentKind.PowerSupply && p.FuelKgPerKm > 0)) is not { } dry ? null
            : $"The {dry.Name} has no fuel. Add a Fuel tank" + (parts.Any(p => p.FuelForOthers) ? " of its own: the one that it has is for others." : ".");
    }

    /// <summary>What the engines of an aircraft do together with its propellers or exhausts.</summary>
    /// <param name="HaulsKg">The weight, fuel and load with it, that they carry at full speed on Earth; infinite when the data set no limit.</param>
    /// <param name="FuelKgPerKm">In the air, on Earth.</param>
    /// <param name="FuelKg">On top of the weight of the components.</param>
    /// <param name="SpeedShare">Of the speed that its wings are made for.</param>
    /// <param name="MostSpeedMs">No faster than this, however good the wings are.</param>
    public readonly record struct Push(double HaulsKg, double FuelKgPerKm, double FuelKg, double SpeedShare, double MostSpeedMs);

    public static Push Of(IReadOnlyCollection<GroundComponentBlueprint> parts)
    {
        var engines = parts.Where(p => p.Kind == GroundComponentKind.Engine).ToList();
        var propellers = parts.Where(p => p.Propulsion == GroundPropulsionKind.Propeller).ToList();
        var exhausts = parts.Where(p => p.Propulsion == GroundPropulsionKind.JetExhaust).ToList();
        double powered = PoweredShare(parts);
        if (parts.FirstOrDefault(p => p.Lift is GroundLiftKind.FanPods or GroundLiftKind.FlappingWings) is { } moved)
        {
            var (pulls, thirst) = moved.Lift == GroundLiftKind.FanPods ? (FanPull, FanFuel) : (BeatPull, BeatFuel);
            return new(pulls * engines.Sum(e => Turned(e)), thirst * engines.Sum(e => BurnOf(e, parts) * (OfTheGround(e) ? ShaftFuelShare : DriveOf(e) == GroundDrive.Jet ? TurbopropFuel : 1)),
                FuelOnTopKg(parts), 1, double.PositiveInfinity);
        }
        if (propellers.Count == 0 && exhausts.Count == 0)
            return new(engines.All(e => e.HaulsKg > 0) ? engines.Sum(e => e.HaulsKg) : double.PositiveInfinity, BurnOf(parts), parts.Where(p => p.Kind != GroundComponentKind.FuelTank).Sum(p => p.FuelKg), 1, double.PositiveInfinity);

        // What turns the propellers, all of them together.
        bool Turns(GroundComponentBlueprint e) => propellers.Count > 0 && DriveOf(e) is not (GroundDrive.None or GroundDrive.Rocket);
        double pulled = engines.Where(Turns).Sum(Turned), takes = propellers.Sum(p => p.ShaftKw) * HaulsKgPerShaftKw;
        double pull = pulled <= 0 || takes <= 0 ? 1 : Math.Clamp(Math.Pow(takes / pulled, 0.2), LeastPull, MostPull);

        double hauls = 0, burns = 0;
        foreach (var engine in engines)
        {
            var drive = DriveOf(engine);
            double limit = engine.HaulsKg > 0 ? engine.HaulsKg : double.PositiveInfinity;
            if (Turns(engine))
            {
                hauls += pull * Turned(engine);
                burns += BurnOf(engine, parts) * (OfTheGround(engine) ? ShaftFuelShare : TurbopropFuel);
            }
            else if (exhausts.Count > 0 && drive is GroundDrive.Jet or GroundDrive.GasTurbine)
            {
                hauls += (drive == GroundDrive.Jet ? limit : BlownTurbineThrust * HaulsKgPerShaftKw * GroundCustomHull.PowerKw(engine)) * exhausts.Average(e => e.ThrustShare);
                burns += BurnOf(engine, parts) * (drive == GroundDrive.Jet ? 1 : ShaftFuelShare) * exhausts.Average(e => e.FuelShare);
            }
            else
            {
                hauls += limit;
                burns += BurnOf(engine, parts);
            }
        }
        return new(hauls, burns, FuelOnTopKg(parts), exhausts.Select(e => e.SpeedShare).DefaultIfEmpty(1).Average(),
            propellers.Select(p => p.AirSpeedMs).DefaultIfEmpty(double.PositiveInfinity).Min());

        double Turned(GroundComponentBlueprint engine) => TurnedKg(engine) * (engine.NeedsKw > 0 ? powered : 1);
    }

    /// <summary>What an engine carries on a propeller that suits it.</summary>
    static double TurnedKg(GroundComponentBlueprint engine) => DriveOf(engine) switch
    {
        GroundDrive.Jet => TurbopropThrust * (engine.HaulsKg > 0 ? engine.HaulsKg : HaulsKgPerKn * engine.TemplateValues.GetValueOrDefault("ThrustKn")),
        GroundDrive.Turboshaft => HaulsKgPerShaftKw * engine.TemplateValues.GetValueOrDefault("ShaftKw"),
        _ => HaulsKgPerShaftKw * GroundCustomHull.PowerKw(engine),
    };

    /// <summary>What the engines and what is to push the unit lack of one another, in words that say what to add or take off; null when they go together.</summary>
    public static string? Problem(IReadOnlyCollection<GroundComponentBlueprint> parts)
    {
        var engines = parts.Where(p => p.Kind == GroundComponentKind.Engine).ToList();
        var propellers = parts.Where(p => p.Propulsion == GroundPropulsionKind.Propeller).ToList();
        var exhausts = parts.Where(p => p.Propulsion == GroundPropulsionKind.JetExhaust).ToList();
        var wings = parts.Where(p => p.Lift == GroundLiftKind.Wings).ToList();
        bool rotors = parts.Any(p => p.Lift == GroundLiftKind.Rotors), thrusters = parts.Any(p => p.Lift == GroundLiftKind.Thrusters), drives = parts.Any(p => p.Kind == GroundComponentKind.RunningGear);
        GroundComponentBlueprint? The(params GroundDrive[] kinds) => engines.FirstOrDefault(e => kinds.Contains(DriveOf(e)));
        const string turners = "Add a Combustion engine, a Gas turbine, an Electric drive or a Jet engine.";

        if (parts.FirstOrDefault(p => p.Lift is GroundLiftKind.FanPods or GroundLiftKind.FlappingWings) is { } moved)
        {
            bool fans = moved.Lift == GroundLiftKind.FanPods;
            if (parts.FirstOrDefault(p => p.Lift != GroundLiftKind.None && p.Lift != moved.Lift) is { } other)
                return $"It has {moved.Name} and the {other.Name}, and can fly on only one of the two. Take the other off.";
            if (propellers.Concat(exhausts).FirstOrDefault() is { } idle)
                return $"The {idle.Name} is for wings that stay still. Take it off: the engine moves the {(fans ? "fans of the pods" : "wings")} itself.";
            string movers = fans ? "a Gas turbine, a Jet engine, a Turboshaft engine or an Electric drive" : "an Electric drive, a Combustion engine, a Gas turbine or a Turboshaft engine";
            if (engines.Count == 0)
                return $"It has no engine. Add {movers} to {(fans ? "turn the fans of its pods" : "beat its wings")}.";
            if (The(GroundDrive.Rocket, fans ? GroundDrive.Combustion : GroundDrive.Jet) is { } unfit)
                return fans ? $"The {unfit.Name} does not turn the fast fans of its pods. Put {movers} in its place." : $"The {unfit.Name} has no shaft to beat its wings with. Put {movers} in its place.";
            return null;
        }
        if (wings.Count == 0 && propellers.Concat(exhausts).FirstOrDefault() is { } pushes)
            return drives ? $"The {pushes.Name} is for an aircraft with wings: tracks, wheels and legs move a vehicle." : $"The {pushes.Name} needs wings to fly on. Add a pair of wings.";
        if (propellers.Count > 0 && exhausts.Count > 0)
            return "Its engines turn a Propeller or blow out of a Jet exhaust, and not both. Take one of the two off.";
        if (wings.Count == 0 && !rotors && !thrusters)
            return drives ? null
                : The(GroundDrive.Jet) is { } alone ? $"The {alone.Name} is for an aircraft. Add a pair of wings and a Jet exhaust."
                : The(GroundDrive.Turboshaft) is { } turns ? $"The {turns.Name} is for a helicopter. Add a Main rotor."
                : The(GroundDrive.Rocket) is { } rocket ? $"The {rocket.Name} is for an aircraft. Add Lift thrusters." : null;
        if (engines.Count == 0)
            return propellers.Count > 0 ? "It has no engine, and nothing turns its Propeller. " + turners
                : exhausts.Count > 0 ? "It has no engine, and nothing blows out of its Jet exhaust. Add a Jet engine."
                : wings.Count > 0 ? "It has no engine. Add a Jet engine with a Jet exhaust, or a Combustion engine with a Propeller."
                : rotors ? "It has no engine. Add a Turboshaft engine to turn its rotor." : "It has no engine. Add Rocket propellant pumps and tank to feed its thrusters.";
        if (rotors && wings.Count == 0 && The(GroundDrive.Combustion, GroundDrive.GasTurbine, GroundDrive.Electric, GroundDrive.Jet) is { } wrong)
            return $"The {wrong.Name} does not turn a rotor. Put a Turboshaft engine in its place.";
        if (!thrusters && The(GroundDrive.Rocket) is { } pumps)
            return $"The {pumps.Name} has nothing to feed. Add Lift thrusters.";
        if (exhausts.Count > 0 && The(GroundDrive.Jet, GroundDrive.GasTurbine) == null)
            return "A Jet exhaust needs a Jet engine or a Gas turbine to blow out of it"
                + (The(GroundDrive.Combustion, GroundDrive.Electric, GroundDrive.Turboshaft) is { } turning ? $": the {turning.Name} turns a Propeller. Put one on in place of the exhaust." : ". Add one.");
        if (propellers.Count > 0 && engines.All(e => DriveOf(e) == GroundDrive.Rocket))
            return "Nothing turns its Propeller. " + turners;
        if (propellers.Count == 0 && wings.Count > 0)
        {
            if (The(GroundDrive.Combustion, GroundDrive.Electric) is { } turner)
                return $"The {turner.Name} has nothing to turn. Add a Propeller.";
            if (exhausts.Count == 0 && The(GroundDrive.GasTurbine) is { } turbine)
                return $"The {turbine.Name} has nothing to turn. Add a Propeller, or a Jet exhaust for it to blow out of.";
            if (!rotors && The(GroundDrive.Turboshaft) is { } shaft)
                return $"The {shaft.Name} has nothing to turn. Add a Propeller, or a Main rotor.";
            if (exhausts.Count == 0 && The(GroundDrive.Jet) is { } jet)
                return $"The {jet.Name} has nowhere to blow. Add a Jet exhaust, or a Propeller for it to turn.";
        }
        if (propellers.Count > 1)
        {
            // In front of the wings, one or two on each, clear of the body between them. A third one is on the nose.
            double span = wings.Max(w => w.SizeM[1]), across = 2 * propellers[0].BladeM, most = Math.Floor(10 * Math.Max(0, span - 0.8) / (propellers.Count > 3 ? 1.5 : 0.5)) / 10;
            if (across > most)
                return $"{propellers.Count} propellers {across:0.0} m across do not fit on wings {span:0.0} m long. Make them {most:0.0} m at most, make the wings longer, or take a propeller off.";
        }
        return null;
    }

    /// <summary>
    /// The components of a design from before there were exhausts, when one with wings and jet engines had none: with a plain one for each jet engine, which
    /// weighs nothing and changes nothing. Any other list as it is.
    /// </summary>
    public static List<string> WithExhausts(List<string> components, ModDataStore data)
    {
        var parts = components.Select(c => data.GroundComponents.GetValueOrDefault(c)).OfType<GroundComponentBlueprint>().ToList();
        int jets = parts.Count(p => DriveOf(p) == GroundDrive.Jet);
        if (jets == 0 || parts.All(p => p.Lift != GroundLiftKind.Wings) || parts.Any(p => p.Propulsion != GroundPropulsionKind.None)
            || data.GroundComponents.Values.Where(p => p.Propulsion == GroundPropulsionKind.JetExhaust && p.OwnerFactionId == null).OrderBy(p => p.UniqueID, StringComparer.Ordinal).FirstOrDefault() is not { } exhaust)
            return components;
        return components.Concat(Enumerable.Repeat(exhaust.UniqueID, Math.Min(jets, MostExhausts))).ToList();
    }
}
