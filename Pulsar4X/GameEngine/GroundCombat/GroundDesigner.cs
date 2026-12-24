using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The unit designer: a list of ground components made into a design of a faction's own, with the group of so many of it that an army is
/// raised from. Both go into the game's own copy of the mod data, which is saved with the game. A design is never changed again, because
/// battles in progress and old reports name it: a better one is a new one.
/// </summary>
public static class GroundDesigner
{
    /// <summary>
    /// The design a player has put together. A vehicle's parts are put in the order in which they best find room, whatever order they were
    /// picked in; what a person wears stays in its order, the first outermost.
    /// </summary>
    internal static GroundDesignBlueprint Draft(GroundDesignSpec spec, ModDataStore data, string id, int factionId)
    {
        int Order(string component) => !data.GroundComponents.TryGetValue(component, out var c) ? 0 : c.Kind switch
        {
            GroundComponentKind.Hull => 0,
            GroundComponentKind.Gun => c.Secondary ? 6 : 1,
            GroundComponentKind.Crew => 2,
            GroundComponentKind.Engine => 3,
            GroundComponentKind.RunningGear => 4,
            GroundComponentKind.Ammunition => c.Secondary ? 7 : 5,
            _ => 8,
        };
        return new GroundDesignBlueprint
        {
            UniqueID = id, Name = spec.Name.Trim(), Species = spec.Species, OwnerFactionId = factionId,
            Components = spec.Components.OrderBy(c => spec.Species != "" ? 0 : Order(c)).ToList(),
        };
    }

    /// <summary>What a soldier wears or carries; everything else has a size, and a place in a vehicle.</summary>
    internal static bool ForSoldiers(GroundComponentBlueprint c) => c.Kind == GroundComponentKind.WornArmour || c.Kind != GroundComponentKind.Hull && c.SizeM.All(m => m == 0);

    /// <summary>What is wrong with a design, or null when it can be raised and fight.</summary>
    internal static string? Problem(GroundDesignBlueprint design, int members, ModDataStore data)
    {
        if (design.Components.FirstOrDefault(c => !data.GroundComponents.ContainsKey(c)) is { } unknown)
            return $"There is no component '{unknown}' in the game data.";
        var parts = design.Components.Select(c => data.GroundComponents[c]).ToList();
        bool person = design.Species != "";
        var guns = parts.Where(p => p.Kind == GroundComponentKind.Gun).ToList();
        if (parts.FirstOrDefault(p => ForSoldiers(p) != person) is { } other)
            return person ? $"A soldier cannot carry {other.Name}." : $"{other.Name} is for a soldier, not for a vehicle.";
        if (person && guns.Count != 1)
            return guns.Count == 0 ? "A soldier needs a weapon." : "A soldier carries one weapon.";
        if (!person)
        {
            if (parts.Count(p => p.Kind == GroundComponentKind.Hull) != 1)
                return "A vehicle needs one chassis.";
            if (parts.All(p => p.Kind != GroundComponentKind.Crew))
                return "It needs a crew.";
            if (parts.Any(p => p.Kind == GroundComponentKind.Engine) && parts.All(p => p.Kind != GroundComponentKind.RunningGear))
                return "It has an engine and no tracks or wheels.";
            if (guns.Count == 0 && parts.All(p => p.Kind != GroundComponentKind.Ammunition || p.Rounds > 0))
                return "It needs a gun, or supplies to carry.";
            if (guns.Count(g => !g.Secondary) > 1 || guns.Count(g => g.Secondary) > 1)
                return "It has room for one main gun and one machine gun.";
        }
        var fires = guns.SelectMany(g => g.AlsoFires.Prepend(g.Round)).ToHashSet();
        var rounds = parts.Where(p => p.Kind == GroundComponentKind.Ammunition && p.Rounds > 0).Select(p => (Part: p, Round: p.Round != "" ? p.Round : guns.FirstOrDefault()?.Round ?? "")).ToList();
        if (rounds.FirstOrDefault(r => !fires.Contains(r.Round)).Part is { } useless)
            return $"No gun of it fires what is in the {useless.Name}.";
        if (guns.FirstOrDefault(g => !rounds.Any(r => r.Round == g.Round || g.AlsoFires.Contains(r.Round))) is { } empty)
            return $"It has no ammunition for the {empty.Name}.";
        try
        {
            GroundSceneBuilder.Build(design, data);
        }
        catch (ArgumentException e)
        {
            return parts.Count == 0 ? "Pick its components." : (e.InnerException?.Message ?? e.Message);
        }
        if (data.GroundCombatRules[CoreIds.GroundCombatRules].Raising is { } rules && (person ? rules.MostPeopleInGroup : rules.MostVehiclesInGroup) is var most && (members < 1 || members > most))
            return $"A group has 1 to {most} of them.";
        return null;
    }

    /// <summary>Saves a design and its group for a faction. Null, with what is wrong, when it cannot be.</summary>
    internal static GroundGroupBlueprint? Save(Game game, int factionId, GroundDesignSpec spec, out string problem)
    {
        var data = game.StartingGameData;
        int n = 1;
        while (data.GroundDesigns.ContainsKey($"design-{factionId}-{n}") || data.GroundGroups.ContainsKey($"design-{factionId}-{n}"))
            n++;
        string id = $"design-{factionId}-{n}";
        var design = Draft(spec, data, id, factionId);
        problem = design.Name.Length is 0 or > 60 ? "The design needs a name of up to 60 letters."
            : data.GroundDesigns.Values.Any(d => (d.OwnerFactionId ?? factionId) == factionId && string.Equals(d.Name, design.Name, StringComparison.OrdinalIgnoreCase))
                ? $"There is a design named {design.Name} already. Give this one another name."
                : Problem(design, spec.Members, data) ?? "";
        if (problem != "")
            return null;
        var group = new GroundGroupBlueprint { UniqueID = id, Name = design.Name, Members = { [id] = spec.Members }, OwnerFactionId = factionId };
        // New dictionaries, since a clash may be reading the old ones.
        data.GroundDesigns = new(data.GroundDesigns) { [id] = design };
        data.GroundGroups = new(data.GroundGroups) { [id] = group };
        return group;
    }

    /// <summary>What the player is told about a design: its weight, armour, guns and price, and, when asked for, how it does against another.</summary>
    internal static GroundDesignStats Stats(Game game, int factionId, GroundDesignSpec spec)
    {
        var data = game.StartingGameData;
        var design = Draft(spec, data, "draft", factionId);
        string problem = Problem(design, spec.Members, data) ?? "";
        var stats = new List<GroundStatView>();
        void Add(string section, string name, string value) => stats.Add(new GroundStatView(section, name, value));
        var parts = design.Components.Where(data.GroundComponents.ContainsKey).Select(c => data.GroundComponents[c]).ToList();
        bool person = design.Species != "";
        var clash = data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;

        double kg = parts.Sum(p => p.MassKg);
        Add("Unit", person ? "Carries" : "Weight", Weight(kg));
        if (!person)
        {
            Add("Unit", "Crew", parts.Count(p => p.Kind == GroundComponentKind.Crew).ToString());
            bool driven = parts.Any(p => p.Kind == GroundComponentKind.Engine);
            double fuel = parts.Sum(p => p.FuelKg), burns = parts.Sum(p => p.FuelKgPerKm);
            Add("Unit", "Speed in a fight", $"{(driven ? clash.VehicleSpeedMs : clash.PushedSpeedMs) * 3.6:0.0} km/h" + (driven ? "" : ", pushed by its crew"));
            if (burns > 0)
                Add("Unit", "Fuel", $"{fuel:0} kg, {fuel / burns:0} km");
        }
        else
            Add("Unit", "Speed in a fight", $"{clash.PersonSpeedMs * 3.6:0.0} km/h");

        var layers = parts.SelectMany(p => p.Kind == GroundComponentKind.Hull ? p.Hull!.Layers : p.Kind == GroundComponentKind.WornArmour ? p.Layers : new()).ToList();
        string Over(Func<GroundLayerBlueprint, bool> covers) => layers.Any(covers) ? string.Join(" + ", layers.Where(covers).Select(l => $"{l.ThicknessMm:0.#} mm {MaterialName(l.Material)}")) : "none";
        if (person && GroundSceneBuilder.BodyPlanOf(design.Species, data) is { Areas.Count: > 0 } body)
        {
            foreach (var at in body.Areas.SelectMany(a => a.Stretches))
            {
                var sides = at.Zones.Where(z => z != HullZone.Stern).GroupBy(z => Over(l => GroundSceneBuilder.Covers(body, l, (at.FromM + at.ToM) / 2, z))).ToList();
                foreach (var side in sides)
                    Add("Armour", sides.Count == 1 ? at.Name : $"{at.Name}, {string.Join(" and ", side.Select(SideName))}", side.Key);
            }
        }
        else
        {
            foreach (var (zone, name) in person
                ? new[] { (HullZone.Bow, "Head"), (HullZone.Dorsal, "Front"), (HullZone.Ventral, "Back"), (HullZone.Broadside, "Sides") }
                : new[] { (HullZone.Bow, "Front"), (HullZone.Broadside, "Sides"), (HullZone.Stern, "Rear"), (HullZone.Dorsal, "Roof"), (HullZone.Ventral, "Belly") })
                Add("Armour", name, Over(l => l.Zones.Contains(zone)));
        }

        foreach (var gun in parts.Where(p => p.Kind == GroundComponentKind.Gun).DistinctBy(p => p.UniqueID))
        {
            Add("Weapons", gun.Name, $"{gun.RoundsPerBeat / clash.BeatMinutes:0.#} aimed a minute, to {gun.RangeM:0} m");
            foreach (string id in gun.AlsoFires.Prepend(gun.Round))
                if (data.GroundRounds.TryGetValue(id, out var round) && Rounds(parts, id) is var count and > 0)
                    Add("Weapons", "   " + round.Name, $"{count} rounds, {round.MuzzleSpeedMs:0} m/s, {Energy(round.MassKg * round.MuzzleSpeedMs * round.MuzzleSpeedMs / 2)}" + (round.Burst != null ? ", bursts" : ""));
        }

        var cost = ArmyRaising.CostOf(new GroundDesignBlueprint { Species = design.Species, Components = parts.Select(p => p.UniqueID).ToList() }, data);
        if (problem == "" && spec.TestAgainst != "" && data.GroundDesigns.TryGetValue(spec.TestAgainst, out var other))
        {
            TestFire(design, other, $"Its hits on {other.Name}");
            TestFire(other, design, $"Hits of {other.Name} on it");
        }
        return new GroundDesignStats(problem, stats, cost.People, cost.KitKg, cost.Goods);

        static string Weight(double kg) => kg < 1000 ? $"{kg:0.0} kg" : $"{kg / 1000:0.0} t";
        static string Energy(double joule) => joule < 1e5 ? $"{joule / 1000:0.0} kJ" : $"{joule / 1e6:0.0} MJ";
        string MaterialName(string id) => id.Replace('-', ' ');

        // Fresh hits at the muzzle: the same tables the clashes draw from.
        void TestFire(GroundDesignBlueprint shooter, GroundDesignBlueprint target, string section)
        {
            foreach (var round in RoundsOf(shooter, data))
            {
                var table = game.GroundCombat.TestTable(round, target);
                string Share(GroundAspect aspect) => $"{table.Row(aspect, GroundExposure.Open, 1, game.GroundCombat.Rules).ShareWithAny(GroundCondition.Out):P0}";
                Add(section, round.Name, $"out of the fight: front {Share(GroundAspect.Front)}, side {Share(GroundAspect.Side)}, rear {Share(GroundAspect.Rear)}");
            }
        }
    }

    /// <summary>How many of a round the parts of a design hold.</summary>
    static int Rounds(List<GroundComponentBlueprint> parts, string round)
        => parts.Where(p => p.Kind == GroundComponentKind.Ammunition && (p.Round != "" ? p.Round : parts.FirstOrDefault(g => g.Kind == GroundComponentKind.Gun)?.Round) == round).Sum(p => p.Rounds);

    /// <summary>The rounds that a design's guns fire and that it carries.</summary>
    internal static List<GroundRoundBlueprint> RoundsOf(GroundDesignBlueprint design, ModDataStore data)
    {
        var parts = design.Components.Where(data.GroundComponents.ContainsKey).Select(c => data.GroundComponents[c]).ToList();
        return parts.Where(p => p.Kind == GroundComponentKind.Gun).SelectMany(g => g.AlsoFires.Prepend(g.Round)).Distinct()
            .Where(r => Rounds(parts, r) > 0 && data.GroundRounds.ContainsKey(r)).Select(r => data.GroundRounds[r]).ToList();
    }

    /// <summary>A side of a person.</summary>
    static string SideName(HullZone zone) => zone switch
    {
        HullZone.Bow => "head", HullZone.Dorsal => "front", HullZone.Ventral => "back", HullZone.Broadside => "sides", _ => "feet",
    };

    /// <summary>The areas of the body that a layer is on, of the first species whose body has it.</summary>
    static List<BodyAreaBlueprint> AreasOf(GroundLayerBlueprint layer, ModDataStore data)
        => data.BodyPlans.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => b.Value.Areas.Where(a => layer.Area != "" ? a.Id == layer.Area : a.Stretches.Any(s => s.Zones.Any(layer.Zones.Contains))).ToList())
            .FirstOrDefault(areas => areas.Count > 0) ?? new();

    /// <summary>Where worn armour goes, in words: "Head", "Torso and limbs". Empty for anything else, and on a body without areas.</summary>
    internal static string WornOn(GroundComponentBlueprint c, ModDataStore data)
    {
        var areas = c.Kind == GroundComponentKind.WornArmour ? c.Layers.SelectMany(l => AreasOf(l, data)).Distinct().ToList() : new();
        return areas.Count > 2 ? "Whole body" : string.Join(" and ", areas.Select((a, i) => i == 0 ? a.Name : a.Name.ToLowerInvariant()));
    }

    /// <summary>What a component is, in a line.</summary>
    internal static string Describe(GroundComponentBlueprint c, ModDataStore data)
    {
        string Round(string id) => data.GroundRounds.TryGetValue(id, out var round) ? round.Name : id;
        string Armour(IEnumerable<GroundLayerBlueprint> layers, HullZone zone) => string.Join(" + ", layers.Where(l => l.Zones.Contains(zone)).Select(l => $"{l.ThicknessMm:0.#}"));
        return c.Kind switch
        {
            GroundComponentKind.Hull => $"armour front {Armour(c.Hull!.Layers, HullZone.Bow)} mm, sides {Armour(c.Hull.Layers, HullZone.Broadside)} mm, rear {Armour(c.Hull.Layers, HullZone.Stern)} mm",
            GroundComponentKind.WornArmour => string.Join("; ", c.Layers.Select(l => $"{l.ThicknessMm:0.#} mm {l.Material.Replace('-', ' ')}: " + string.Join(", ", l.Area == "" ? l.Zones.Select(SideName) : l.Zones.Select(SideName).Prepend(AreasOf(l, data).FirstOrDefault()?.Name.ToLowerInvariant() ?? l.Area)))),
            GroundComponentKind.Gun => $"to {c.RangeM:0} m; fires " + string.Join(", ", c.AlsoFires.Prepend(c.Round).Select(Round)),
            GroundComponentKind.Ammunition => c.Rounds > 0 ? $"{c.Rounds} x {(c.Round != "" ? Round(c.Round) : "the first gun's round")}" : "supplies for others",
            GroundComponentKind.Engine => $"{c.FuelKg:0} kg of fuel, {c.FuelKgPerKm:0.#} kg a km",
            _ => "",
        };
    }
}
