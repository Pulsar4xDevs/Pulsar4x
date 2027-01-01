using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The planets and moons that a unit can be designed for, and what a design does on one. For the designer's figures only: a design may be raised
/// and sent anywhere, and what it meets there is worked out there.
/// </summary>
internal static class GroundWorlds
{
    public const string EarthLike = "earth-like", AirlessMoon = "airless-moon";

    /// <summary>On a moon like Earth's.</summary>
    public const double LowGravityMs2 = 1.62;

    internal sealed record World(string Id, string Name, FlightWorld Is)
    {
        public GroundWorldView View => new(Id, Name, Is.GravityMs2, Is.AirKgM3, Is.OxygenKPa);
    }

    /// <summary>Those that a faction can choose from: its worlds, the one that most of its people live on first, then the standard ones, then the rest that it knows with solid ground.</summary>
    public static List<World> For(Game game, int factionId)
    {
        var systems = game.Systems.ToArray();
        bool seesAll = factionId == game.GameMasterFaction.Id;
        var known = !game.Factions.TryGetValue(factionId, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out var info) ? new HashSet<string>() : info.KnownSystems.ToHashSet();
        var settled = systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).Where(c => c.IsValid && c.FactionOwnerID == factionId).OrderByDescending(Workforce.PopulationOf).ThenBy(c => c.Id)
            .Select(c => c.Need<ColonyInfoDB>().PlanetEntity);
        var held = systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ArmyDB>()).Where(a => a.IsValid && a.FactionOwnerID == factionId).OrderBy(a => a.Id)
            .Select(a => a.TryGetDataBlob<PositionDB>(out var at) ? at.Parent : null).OfType<Entity>();
        var others = systems.Where(s => seesAll || known.Contains(s.ID)).SelectMany(s => s.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Where(b => b.IsValid)
            .Where(b => b.TryGetDataBlob<SystemBodyInfoDB>(out var body) && body.BodyType is BodyType.Terrestrial or BodyType.DwarfPlanet or BodyType.Moon).OrderBy(b => b.GetName(factionId), StringComparer.Ordinal).ThenBy(b => b.Id));

        World? Of(Entity body) => body.TryGetDataBlob<SystemBodyInfoDB>(out var of) && of.Gravity > 0 && double.IsFinite(of.Gravity)
            ? new World(body.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), body.GetName(factionId), FlightWorld.Of(body)) : null;
        return settled.Concat(held).Distinct().Select(Of).Append(new World(EarthLike, "Earth-like world", FlightWorld.Earth)).Append(new World(AirlessMoon, "Moon without air", new FlightWorld(0, LowGravityMs2, 0)))
            .Concat(others.Select(Of)).OfType<World>().DistinctBy(w => w.Id).ToList();
    }

    /// <summary>Its engine gets too little oxygen on a world to run.</summary>
    public static bool Stalls(World world, IReadOnlyCollection<GroundComponentBlueprint> parts) => parts.Any(p => p.Kind == GroundComponentKind.Engine) && world.Is.OxygenKPa < GroundPropulsion.NeedsOxygenOf(parts);

    /// <summary>What the speed of a vehicle is called: that on land, or on water for a vessel.</summary>
    public static string SpeedName(IReadOnlyCollection<GroundComponentBlueprint> parts, GroundClashRulesBlueprint clash)
        => GroundFloating.IsBoat(parts) ? "Speed on water" : GroundFloating.SpeedOf(parts, clash) > 0 ? "Speed on land" : "Speed in a fight";

    /// <summary>What a unit of these components weighs, and whether it moves or flies, on a world.</summary>
    public static IEnumerable<GroundStatView> Stats(World world, IReadOnlyCollection<GroundComponentBlueprint> parts, bool person, GroundCombatRulesBlueprint rules)
    {
        string section = "On " + world.Name;
        GroundStatView Row(string name, string value, string tip = "") => new(section, name, value) { Tip = tip };
        GroundStatView Flying(string title, string name, string value, string brief, bool warns = false) => Row(name, value) with { Title = title, Place = "Flight", Brief = brief, Warns = warns };
        var on = world.Is;
        double gravity = on.GravityMs2 / FlightWorld.Earth.GravityMs2, kg = parts.Sum(p => p.MassKg), needs = GroundPropulsion.NeedsOxygenOf(parts);
        yield return Row("World", $"{on.GravityMs2:0.0#} m/s², {gravity:0.##} of Earth's; " + (on.AirKgM3 > 0 ? $"air of {on.AirKgM3:0.###} kg/m³ with {on.OxygenKPa:0.#} kPa of oxygen" : "no air"))
            with { Title = section, Place = "Unit", Brief = $"{on.GravityMs2:0.0#} m/s², " + (on.AirKgM3 <= 0 ? "no air" : on.OxygenKPa <= 0 ? "air without oxygen" : "air") };
        bool flies = parts.Any(p => p.Lift != GroundLiftKind.None);
        if (flies)
        {
            var rating = GroundFlight.Rate(parts, rules.Air, on);
            yield return Flying("Can fly", "Flies there", rating.Problem == "" ? "yes" : "NO. " + rating.Problem, "", rating.Problem != "");
            double weapons = parts.Where(p => p.Kind == GroundComponentKind.Ammunition).Sum(p => p.MassKg), all = kg + GroundPropulsion.Of(parts).FuelKg, lifted = GroundFlight.LiftedKg(parts, on);
            yield return Flying("Lift", "Lifts there", $"{lifted / 1000:0.0} t, and it has {all / 1000:0.0} t with fuel and a full load: " + (lifted >= all ? $"{100 * (lifted / all - 1):0} % to spare" : $"{(all - lifted) / 1000:0.0} t too much"),
                $"{lifted / 1000:0.0} t, " + (lifted >= all ? $"{100 * (lifted / all - 1):0} % to spare" : $"{(all - lifted) / 1000:0.0} t too little"), lifted < all);
            if (rating.Problem == "")
            {
                if (weapons > 0)
                    yield return Flying("Munitions", "Munitions there", $"{100 * rating.Load:0} % of a full load" + (rating.Load < 0.995 ? ": the rest stays on the ground" : ""), "", rating.Load < 0.995);
                yield return Flying("Radius", "Radius there", double.IsFinite(rating.RadiusKm) ? $"{rating.RadiusKm:N0} km out and back" : "no limit", "");
                yield return Flying("Speed", "Speed there", $"{rating.SpeedMs * 3.6:0} km/h", "");
            }
            double thin = parts.Max(p => p.LeastAirKgM3);
            yield return Row("Air there", (thin > 0 ? $"needs {thin:0.##} kg/m³ and gets {on.AirKgM3:0.###}" : "needs none to fly in") + (needs > 0 ? $"; its engine needs {needs:0.#} kPa of oxygen and gets {on.OxygenKPa:0.#}" : "; its engine needs no oxygen")) with { Under = section };
            yield break;
        }

        yield return Row("Weighs there", $"{kg * on.GravityMs2 / 1000:0.0#} kN, as much as {(kg * gravity < 1000 ? $"{kg * gravity:0.0} kg" : $"{kg * gravity / 1000:0.0} t")} on Earth") with { Under = person && GroundPowerArmour.FrameOf(parts) == null ? "Carries" : "Weight" };
        if (person)
            yield break;
        bool driven = parts.Any(p => p.Kind == GroundComponentKind.Engine), breathes = !Stalls(world, parts);
        if (driven)
        {
            if (parts.Where(p => p.Kind == GroundComponentKind.Engine).Sum(GroundCustomHull.PowerKw) is > 0 and var kw)
                yield return Row("Power to weight there", $"{kw / (kg / 1000):0.0} kW a tonne, which pull like {kw / (kg / 1000) / gravity:0.0} on Earth")
                    with { Under = "Power to weight", Brief = $"{kw / (kg / 1000):0.0} kW a tonne", Repeats = Math.Abs(gravity - 1) < 0.01 };
            yield return Row("Engine there", needs <= 0 ? "runs: it needs no air" : breathes ? "runs" : $"DOES NOT RUN. It needs {needs:0.#} kPa of oxygen, and the air has {on.OxygenKPa:0.#}: it cannot move in a fight.")
                with { Title = "Engine", Place = "Unit", Under = breathes ? section : "", Brief = breathes ? "" : $"DOES NOT RUN: it needs {needs:0.#} kPa of oxygen, and the air has {on.OxygenKPa:0.#}", Warns = !breathes };
        }
        var clash = rules.Clash!;
        yield return Row(GroundFloating.IsBoat(parts) ? "Speed there on water" : "Speed there", $"{(breathes ? ClashRunner.AdvanceMs(parts, false, clash) * 3.6 : 0):0.0} km/h in a fight") with { Under = SpeedName(parts, clash), Repeats = breathes };
        // Beside how it fares over the ground, when that is known.
        string ground = parts.Any(p => p.Kind == GroundComponentKind.RunningGear) && GroundGoing.MobilityOf(parts, false) is { } goes && clash.Mobility.ContainsKey(goes) ? "Cross-country" : section;
        if (parts.Sum(GroundGoing.ContactM2) is > 0 and var contact)
            yield return Row("Ground pressure there", $"{kg * on.GravityMs2 / 1000 / contact:0} kPa on about {contact:0.0#} m²" + (GroundGoing.PressureKPa(parts) is > 0 and var under ? $", {under * gravity:0} kPa under its wheels" : ""),
                "Estimated from the size of its tracks, or a tyre's footprint for each wheel. A track presses hardest under its road wheels: more of them, closer together, a wider track, a further set of tracks or less weight bring it down.") with { Under = ground };
        double pressure = GroundGoing.PressureOf(parts, clash);
        yield return Row("In battles", clash.SoftGround.Count == 0 || GroundGoing.MobilityOf(parts, false) is not { } kind || clash.Mobility.GetValueOrDefault(kind) is not { PressureKPa: > 0 } usual || GroundGoing.PressureKPa(parts) <= 0
            ? "gravity and ground pressure change nothing for it: of these figures only the oxygen for the engine counts"
            : $"it presses {(pressure == 1 ? "as hard" : $"{pressure:0.0#} times as hard")} as is usual ({usual.PressureKPa:0} kPa under the wheels on Earth), and is {(pressure == 1 ? "no slower" : pressure > 1 ? "slower" : "faster")} for that on soft ground: {100 * GroundGoing.Share(kind, Api.Surfaces.SurfaceKind.Sand, 0, 0, clash, pressure):0} % of its speed on sand, where the usual is {100 * GroundGoing.Share(kind, Api.Surfaces.SurfaceKind.Sand, 0, 0, clash):0} %. Gravity changes nothing yet") with { Under = ground };
    }
}
