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
/// The unit designer: a list of ground components made into a design of a faction's own, for the groups that armies are raised from
/// (<see cref="GroundFormations"/>). It goes into the game's own copy of the mod data, which is saved with the game. A faction can save
/// another design under the name of one of its own, which that then replaces. Armies, battles and old reports name their designs, so one that is in any of
/// those stays as it was, off the lists, and the new one gets an id of its own (<see cref="GroundDesignUse"/>).
/// </summary>
public static class GroundDesigner
{
    /// <summary>
    /// The design a player has put together. A vehicle's parts are put in the order in which they best find room, whatever order they were
    /// picked in; what a person wears stays in its order, the first outermost. A gun that nothing was picked for gets its standard load of
    /// ammunition, unless the player said that it is to have what is listed (<see cref="GroundDesignSpec.AmmoPickedFor"/>).
    /// The hull of a vehicle is wrapped round what comes of that. A chassis from the data of an old game is left out: there are none any more.
    /// </summary>
    internal static GroundDesignBlueprint Draft(GroundDesignSpec spec, ModDataStore data, string id, int factionId)
    {
        // So is ammunition that a gun of it had until the gun was changed.
        var components = spec.Components.Where(c => data.GroundComponents.TryGetValue(c, out var part) ? part.Kind != GroundComponentKind.Hull
            : !spec.Components.Any(gun => c.StartsWith(gun + "-", StringComparison.Ordinal) && data.GroundComponents.GetValueOrDefault(gun)?.OwnerFactionId != null)).ToList();
        foreach (var gun in spec.Components.Distinct().Select(c => data.GroundComponents.GetValueOrDefault(c)).Where(c => c?.Kind == GroundComponentKind.Gun).ToList())
        {
            var kinds = AmmunitionOf(gun!, data).Select(c => c.UniqueID).ToHashSet();
            if (spec.AmmoPickedFor.Contains(gun!.UniqueID) || components.Any(kinds.Contains))
                continue;
            components.AddRange(StandardLoadOf(gun, data).Select(c => c.UniqueID));
        }
        components = Ordered(spec.Species, components, data);
        var design = new GroundDesignBlueprint
        {
            UniqueID = id, Name = spec.Name.Trim(), Species = spec.Species, OwnerFactionId = factionId, Components = components, Fittings = GroundFittings.Within(spec.Fittings, components, data),
        };
        design.CustomHull = spec.Species != "" ? null : GroundCustomHull.Make(spec.CustomHull ?? new(), design.GearIn(data), data);
        return design;
    }

    /// <summary>The kinds of ammunition for a gun, by the rounds it fires, that for the main one first. A soldier's gun takes none that is made for a vehicle.</summary>
    internal static List<GroundComponentBlueprint> AmmunitionOf(GroundComponentBlueprint gun, ModDataStore data)
    {
        var fires = gun.AlsoFires.Prepend(gun.Round).ToList();
        return data.GroundComponents.Values.Where(c => c.Kind == GroundComponentKind.Ammunition && c.Rounds > 0 && fires.Contains(c.Round) && ForSoldiers(c) == ForSoldiers(gun))
            .OrderBy(c => fires.IndexOf(c.Round)).ThenBy(c => c.MassKg).ThenBy(c => c.UniqueID, StringComparer.Ordinal).ToList();
    }

    /// <summary>What a gun gets when nothing is picked for it, the first needed most: its <see cref="GroundComponentBlueprint.StandardLoad"/>, or the lightest ammunition there is for it.</summary>
    static List<GroundComponentBlueprint> StandardLoadOf(GroundComponentBlueprint gun, ModDataStore data)
    {
        var kinds = AmmunitionOf(gun, data);
        return gun.StandardLoad.Count > 0 ? gun.StandardLoad.Select(id => kinds.FirstOrDefault(c => c.UniqueID == id)).OfType<GroundComponentBlueprint>().ToList()
            : kinds.OrderBy(c => c.MassKg).ThenBy(c => c.UniqueID, StringComparer.Ordinal).Take(1).ToList();
    }

    /// <summary>The weight of the ammunition that a soldier has on top of the standard load of the weapon.</summary>
    static double ExtraAmmoKg(List<GroundComponentBlueprint> parts, ModDataStore data)
        => Math.Max(0, parts.Where(p => p.Kind == GroundComponentKind.Ammunition && p.Rounds > 0).Sum(p => p.MassKg)
            - parts.Where(p => p.Kind == GroundComponentKind.Gun).Sum(g => StandardLoadOf(g, data).Sum(c => c.MassKg)));

    /// <summary>A vehicle's parts in the order in which they best find room; a soldier's as they are.</summary>
    internal static List<string> Ordered(string species, IEnumerable<string> components, ModDataStore data)
        => components.OrderBy(id => species != "" || !data.GroundComponents.TryGetValue(id, out var c) ? 0 : c.Kind switch
        {
            GroundComponentKind.Gun => c.Secondary ? 6 : 1,
            GroundComponentKind.Crew => 2,
            GroundComponentKind.Engine or GroundComponentKind.FuelTank or GroundComponentKind.PowerSupply => 3,
            GroundComponentKind.RunningGear or GroundComponentKind.Lift or GroundComponentKind.Propulsion => 4,
            GroundComponentKind.Ammunition => c.Secondary ? 7 : 5,
            _ => 8,
        }).ToList();

    /// <summary>An item that is taken along for what it adds: optics, the gear of an observer, a medic or a mechanic, supplies for others. Also those of data from before they were one kind.</summary>
    internal static bool IsEquipment(GroundComponentBlueprint c) => c.Kind is GroundComponentKind.Equipment or GroundComponentKind.Sensor || ClashRunner.SuppliesOf(c) > 0;

    /// <summary>Why a soldier cannot carry these items of equipment and so much extra ammunition together, or null.</summary>
    static string? TooMuch(List<GroundComponentBlueprint> items, double extraAmmoKg, GroundRaisingRulesBlueprint? rules)
    {
        double kg = items.Sum(i => i.MassKg);
        return rules is { MostItemsOnPerson: > 0 } && items.Count > rules.MostItemsOnPerson ? $"A soldier carries at most {rules.MostItemsOnPerson} items of equipment, and this one has {items.Count}."
            : rules is { MostItemKgOnPerson: > 0 } && extraAmmoKg > 0 && kg + extraAmmoKg > rules.MostItemKgOnPerson
                ? $"A soldier carries at most {rules.MostItemKgOnPerson:0.#} kg of equipment and ammunition beyond the standard load, and this one has {kg + extraAmmoKg:0.#} kg."
            : rules is { MostItemKgOnPerson: > 0 } && kg > rules.MostItemKgOnPerson ? $"A soldier carries at most {rules.MostItemKgOnPerson:0.#} kg of equipment, and this one has {kg:0.#} kg." : null;
    }

    /// <summary>What a soldier wears or carries; everything else has a size, and a place in a vehicle.</summary>
    internal static bool ForSoldiers(GroundComponentBlueprint c) => c.Kind == GroundComponentKind.WornArmour || c.Kind != GroundComponentKind.Hull && !GroundPowerArmour.IsPartOf(c) && c.SizeM.All(m => m == 0);

    /// <summary>What is wrong with a design, or null when it can be raised and fight.</summary>
    /// <param name="members">Of a group of it; 0 for none.</param>
    /// <param name="spec">What the player asked for, when the design is a draft of it.</param>
    internal static string? Problem(GroundDesignBlueprint design, int members, ModDataStore data, GroundDesignSpec? spec = null)
    {
        if (design.Components.FirstOrDefault(c => !data.GroundComponents.ContainsKey(c)) is { } unknown)
            return $"There is no component '{unknown}' in the game data.";
        if (GroundFittings.Problem(design, data) is { } unfit)
            return unfit;
        var parts = design.PartsIn(data).ToList();
        if (parts.Any(p => p.OwnerFactionId is { } owner && owner != design.OwnerFactionId))
            return "It has a component that another faction designed.";
        if (parts.FirstOrDefault(p => p.Deleted) is { } deleted)
            return data.GroundComponents.Values.Any(c => !c.Deleted && c.OwnerFactionId == deleted.OwnerFactionId && string.Equals(c.Name, deleted.Name, StringComparison.OrdinalIgnoreCase))
                ? $"There is a newer {deleted.Name}. Take this one off, and put the newer one on." : $"{deleted.Name} was deleted, so a new design cannot have it.";
        bool person = design.Species != "", powered = person && GroundPowerArmour.FrameOf(parts) != null;
        var guns = parts.Where(p => p.Kind == GroundComponentKind.Gun).ToList();
        if (powered)
        {
            if (GroundPowerArmour.Problem(parts, GroundSceneBuilder.BodyPlanOf(design.Species, data)) is { } wrongFrame)
                return wrongFrame;
        }
        else if (parts.FirstOrDefault(GroundPowerArmour.IsPartOf) is { } frameless)
            return person ? $"Power armour needs a powered frame to have {frameless.Name} on." : $"{frameless.Name} is for power armour, not for a vehicle.";
        else if (parts.FirstOrDefault(p => ForSoldiers(p) != person) is { } other)
            return person ? $"A soldier cannot carry {other.Name}." : $"{other.Name} is for a soldier, not for a vehicle.";
        bool cares = parts.Any(p => p.MedicalCare > 0 || p.RepairSkill > 0);
        if (person && !powered && guns.Count == 0 && !cares)
            return "A soldier needs a weapon, or the gear of a medic or a mechanic.";
        if (person && !powered && guns.Count > 1)
            return "A soldier carries one weapon.";
        var raising = data.GroundCombatRules[CoreIds.GroundCombatRules].Raising;
        if (person && !powered && TooMuch(parts.Where(IsEquipment).ToList(), ExtraAmmoKg(parts, data), raising) is { } tooMuch)
            return tooMuch;
        if (!person)
        {
            if (parts.All(p => p.Kind != GroundComponentKind.Hull))
                return "Pick its components: the hull is wrapped round them.";
            if (parts.All(p => p.Kind != GroundComponentKind.Crew))
                return "It needs a crew.";
            bool flies = parts.Any(p => p.Lift != GroundLiftKind.None);
            var legs = parts.FirstOrDefault(p => p.Legs > 0);
            if (flies && legs != null)
                return "Walker legs are for a vehicle on the ground, and an aircraft has no use for them. Take off the legs, or what holds it up in the air.";
            if (legs != null && parts.Any(p => p.Kind == GroundComponentKind.RunningGear && p.Legs == 0))
                return "It walks on legs or drives on tracks and wheels, and not both. Take one of the two off.";
            if (flies && parts.Any(p => p.Kind == GroundComponentKind.RunningGear))
                return "It has room for tracks and wheels, or for wings, rotors and thrusters, and not for both.";
            if (GroundPropulsion.Problem(parts) is { } unpaired)
                return unpaired;
            if (GroundFloating.Problem(parts) is { } sinks)
                return sinks;
            if (parts.Any(p => p.Kind == GroundComponentKind.Engine) && !flies && parts.All(p => p.Kind != GroundComponentKind.RunningGear))
                return "It has an engine and no tracks, wheels or legs.";
            if (legs != null && LegProblem(legs, parts) is { } lame)
                return lame;
            if (GroundPropulsion.Unfuelled(parts) is { } dry)
                return dry;
            var air = data.GroundCombatRules[CoreIds.GroundCombatRules].Air;
            // With thrusters it flies wherever the gravity is low enough, and is judged where it is raised.
            if (flies && GroundFlight.Rate(parts, air, parts.Any(p => p.Lift == GroundLiftKind.Thrusters) ? FlightWorld.Earth with { GravityMs2 = GroundWorlds.LowGravityMs2 } : FlightWorld.Earth) is { Problem.Length: > 0 } rating)
                return rating.Problem;
            if (parts.FirstOrDefault(p => p.HarvestKgPerDay > 0) is { } digs && (flies || GroundFloating.HasDeck(parts)))
                return $"{digs.Name} digs in the ground: it is for a vehicle on tracks, wheels or legs.";
            if (parts.FirstOrDefault(p => p.ProcessKgPerDay > 0) is { } refines)
            {
                if (parts.All(p => p.HarvestKgPerDay <= 0))
                    return $"{refines.Name} works on what a harvester head digs up. Add one, or take it off.";
                if (parts.Where(p => p.Kind == GroundComponentKind.Engine).Sum(GroundCustomHull.PowerKw) is var has && has <= refines.NeedsKw)
                    return $"{refines.Name} takes {refines.NeedsKw:0} kW, and the engine has {has:0} kW. Give the engine more power, or the processor less capacity.";
            }
            if (flies && parts.FirstOrDefault(p => p.RationsKg > 0) is { } unneeded)
                return $"{unneeded.Name} is for a unit on the ground: the crew of an aircraft eats at its base. Take it off.";
            if (flies && guns.Count == 0 && parts.All(p => !p.Observer))
                return "An aircraft needs a gun, a rack for bombs, rockets or missiles, or cameras.";
            if ((flies || guns.Count == 0) && parts.FirstOrDefault(GroundGunMounts.IsSight) is { } sight)
                return $"{sight.Name} is for the guns of a vehicle or a vessel. " + (flies ? "An aircraft has its own." : "Add a gun, or take it off.");
            if (guns.Count == 0 && !flies && !cares && parts.All(p => ClashRunner.SuppliesOf(p) <= 0 && p.Seats == 0 && p.DeckKg <= 0 && !p.FuelForOthers && p.HarvestKgPerDay <= 0))
                return "It needs a gun, supplies, fuel for others, soldiers to carry, a vehicle deck, or the gear of a medic or a mechanic.";
            if (flies && guns.Count > air!.MostWeapons)
                return $"An aircraft has room for {air.MostWeapons} guns and racks.";
            if (!flies && guns.FirstOrDefault(g => g.AirToAirRangeM > 0 || g.SizeM[2] < 0.3 * g.SizeM[1]) is { } airborne)
                return $"{airborne.Name} is for an aircraft.";
            if (!flies && (guns.Count(g => !g.Secondary) > 1 || guns.Count(g => g.Secondary) > 1))
                return "It has room for one main gun and one machine gun.";
            if (parts.Where(p => p.Outside && p.Propulsion is not (GroundPropulsionKind.Propeller or GroundPropulsionKind.JetExhaust)).GroupBy(p => p.UniqueID).FirstOrDefault(p => p.Count() > 1) is { } twice)
                return $"There is place on the outside for one set of {twice.First().Name.ToLowerInvariant()}.";
        }
        var fires = guns.SelectMany(g => g.AlsoFires.Prepend(g.Round)).ToHashSet();
        var rounds = parts.Where(p => p.Kind == GroundComponentKind.Ammunition && p.Rounds > 0).Select(p => (Part: p, Round: p.Round != "" ? p.Round : guns.FirstOrDefault()?.Round ?? "")).ToList();
        if (rounds.FirstOrDefault(r => !fires.Contains(r.Round)).Part is { } useless)
            return $"No gun of it fires what is in the {useless.Name}.";
        if (guns.FirstOrDefault(g => !rounds.Any(r => r.Round == g.Round || g.AlsoFires.Contains(r.Round))) is { } empty)
            return $"The {empty.Name} has no ammunition. Load some, or take the gun off.";
        if (design.CustomHull is { } own && GroundCustomHull.Problem(own, parts) is { } wrong)
            return wrong;
        try
        {
            GroundSceneBuilder.Unhashed(design, data);
        }
        catch (ArgumentException e)
        {
            return parts.Count == 0 ? "Pick its components." : (e.InnerException?.Message ?? e.Message);
        }
        if (raising is { } rules && (person ? rules.MostPeopleInGroup : rules.MostVehiclesInGroup) is var most && (members < 0 || members > most))
            return $"A group has 1 to {most} of them.";
        return null;
    }

    /// <summary>The engine that legs need, and the weight that they carry; null when all is well.</summary>
    static string? LegProblem(GroundComponentBlueprint legs, List<GroundComponentBlueprint> parts)
    {
        const string movers = "a Combustion engine, an Electric drive or a Gas turbine";
        var engines = parts.Where(p => p.Kind == GroundComponentKind.Engine).ToList();
        if (engines.Count == 0)
            return $"Nothing moves its legs. Add {movers}.";
        if (engines.FirstOrDefault(e => GroundPropulsion.DriveOf(e) is GroundDrive.Jet or GroundDrive.Turboshaft or GroundDrive.Rocket) is { } airborne)
            return $"The {airborne.Name} is for an aircraft and does not move legs. Put {movers} in its place.";
        double kg = parts.Sum(p => p.MassKg), hauls = ClashRunner.HauledKg(parts);
        if (kg > legs.CarriesKg)
            return $"Its legs carry {legs.CarriesKg / 1000:0.0} t, and it weighs {kg / 1000:0.0} t. Give it another pair of legs or stronger joints, make the legs shorter, or take weight off.";
        double kw = engines.Sum(GroundCustomHull.PowerKw);
        return hauls >= LeastLegPull * kg ? null : $"Its engine is too weak for its legs: with {kg / 1000:0.0} t on them they need {Math.Ceiling(kw * LeastLegPull * kg / hauls / 10) * 10:0} kW at least, and it has {kw:0} kW. Give the engine more power, or take weight off.";
    }

    /// <summary>Legs that get less than this share of the pull that they need for a full pace do not get up at all.</summary>
    const double LeastLegPull = 0.5;

    /// <summary>All in a design that the faction has not learnt to make yet, in words: which part, and what it needs.</summary>
    static IEnumerable<GroundTech.Lack> LacksOf(GroundDesignBlueprint design, Game game, int factionId)
    {
        foreach (string id in design.Components.Distinct())
            if (game.StartingGameData.GroundComponents.TryGetValue(id, out var part))
                foreach (var lack in GroundTech.LacksOf(part, design.Fittings?.GetValueOrDefault(id), game, factionId, design.Components.Count(c => c == id)))
                    yield return lack with { Reason = $"{part.Name} cannot be built yet. {lack.Reason}." };
        if (design.CustomHull is { } hull && GroundTech.LackForHull(hull.Spec.Material, game, factionId) is { } plates)
            yield return plates with { Reason = $"A hull of {GroundDesignPreview.MaterialName(hull.Spec.Material)} cannot be built yet. {plates.Reason}." };
    }

    /// <summary>The first thing in a design that the faction has not learnt to make yet, in words, or null. None of it is raised until then; it can be designed and saved.</summary>
    internal static string? NotResearched(GroundDesignBlueprint design, Game game, int factionId) => LacksOf(design, game, factionId).FirstOrDefault()?.Reason;

    /// <summary>The first thing in a design that waits for a tech which the faction cannot even see yet, in words, or null: such a design cannot be saved either.</summary>
    internal static string? OutOfSight(GroundDesignBlueprint design, Game game, int factionId) => LacksOf(design, game, factionId).FirstOrDefault(l => !l.InSight)?.Reason;

    /// <summary>The same for a group: why none of it can be raised yet, or null.</summary>
    internal static string? NotResearched(GroundGroupBlueprint group, Game game, int factionId)
        => group.Members.Keys.Where(game.StartingGameData.GroundDesigns.ContainsKey).Select(m => NotResearched(game.StartingGameData.GroundDesigns[m], game, factionId)).FirstOrDefault(r => r != null);

    /// <summary>The group that was saved with a design, as long as it has nothing else in it; null when there is none.</summary>
    internal static GroundGroupBlueprint? GroupOf(GroundDesignBlueprint design, ModDataStore data)
        => data.GroundGroups.GetValueOrDefault(design.UniqueID) is { Deleted: false } group && group.OwnerFactionId == design.OwnerFactionId
            && group.Members.Count == 1 && group.Members.ContainsKey(design.UniqueID) ? group : null;

    /// <summary>
    /// Saves a design for a faction, and a group of it when it names its members. The id of both; null, with what is wrong, when it cannot be.
    /// Under the name of one of the faction's own it takes the place of that: under its id while nothing in the game names it, else under a new one, and the old one is
    /// deleted (<see cref="Delete"/>). The group that was saved with the old one goes over to it, as large as it was when the new one names no members.
    /// </summary>
    internal static string? Save(Game game, int factionId, GroundDesignSpec spec, out string problem)
    {
        var data = game.StartingGameData;
        var old = data.GroundDesigns.Values.FirstOrDefault(d => !d.Deleted && d.OwnerFactionId == factionId && string.Equals(d.Name, spec.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        bool inPlace = old != null && !new GroundDesignUse(game).Has(old);
        int n = 1;
        while (data.GroundDesigns.ContainsKey($"design-{factionId}-{n}") || data.GroundGroups.ContainsKey($"design-{factionId}-{n}"))
            n++;
        string id = inPlace ? old!.UniqueID : $"design-{factionId}-{n}";
        var design = Draft(spec, data, id, factionId);
        problem = design.Name.Length is 0 or > 60 ? "The design needs a name of up to 60 letters."
            : data.GroundDesigns.Values.Any(d => !d.Deleted && d.OwnerFactionId == null && string.Equals(d.Name, design.Name, StringComparison.OrdinalIgnoreCase))
                ? $"There is a stock design named {design.Name} already, and it cannot be changed. Give this one another name."
                : OutOfSight(design, game, factionId) ?? Problem(design, spec.Members, data, spec) ?? "";
        if (problem != "")
            return null;
        var group = old == null ? null : GroupOf(old, data);
        int members = spec.Members > 0 ? spec.Members : group?.Members[old!.UniqueID] ?? 0;
        // One that the player has renamed keeps its name, and one that has other units in it by now stays as it is.
        string called = group != null && !string.Equals(group.Name, old!.Name, StringComparison.OrdinalIgnoreCase) ? group.Name : design.Name;
        bool grouped = members > 0 && (group != null || !data.GroundGroups.ContainsKey(id));
        if (old != null && !inPlace)
            Delete(game, factionId, old.UniqueID);
        // New dictionaries, since a clash may be reading the old ones.
        data.GroundDesigns = new(data.GroundDesigns) { [id] = design };
        if (grouped)
            data.GroundGroups = new(data.GroundGroups) { [id] = new GroundGroupBlueprint { UniqueID = id, Name = called, Members = { [id] = members }, OwnerFactionId = factionId } };
        if (inPlace)
            game.GroundCombat.ForgetRunner();
        return id;
    }

    /// <summary>
    /// A design after a weapon that it has was replaced under its id. It has the new one's figures by itself. Ammunition that there is no more is taken out, with the standard
    /// load in its place when that was all there was for the gun, and a hull is wrapped round the parts anew.
    /// </summary>
    /// <param name="wasFit">Nothing was wrong with it before: what is now is kept with it (<see cref="GroundDesignBlueprint.Unfit"/>).</param>
    internal static GroundDesignBlueprint WithChangedPart(GroundDesignBlueprint before, string part, bool wasFit, ModDataStore data)
    {
        var design = before.Copy();
        design.Components = before.Components.Where(c => data.GroundComponents.ContainsKey(c) || !c.StartsWith(part + "-", StringComparison.Ordinal)).ToList();
        if (design.Components.Count < before.Components.Count)
        {
            var gun = data.GroundComponents[part];
            if (gun.Kind == GroundComponentKind.Gun && !AmmunitionOf(gun, data).Any(a => design.Components.Contains(a.UniqueID)))
                design.Components.AddRange(StandardLoadOf(gun, data).Select(a => a.UniqueID));
            design.Components = Ordered(design.Species, design.Components, data);
        }
        if (before.CustomHull is { } hull)
        {
            // One from before it was kept what was asked for has the places of all parts, and does not say which were given by hand.
            var asked = hull.Asked ?? hull.Spec with { Places = Array.Empty<GroundPartPlace>() };
            design.CustomHull = GroundCustomHull.Make(asked, design.GearIn(data), data);
            // Places that a player gave to parts may be too near together for the room that the parts take now: then they are arranged anew.
            if (asked.Places.Count > 0 && design.CustomHull is { } tight && GroundCustomHull.Problem(tight, design.GearIn(data)) != null)
                design.CustomHull = GroundCustomHull.Make(asked with { Places = Array.Empty<GroundPartPlace>() }, design.GearIn(data), data);
        }
        design.Unfit = wasFit || before.Unfit != null ? Problem(design, 1, data) : null;
        return design;
    }

    /// <summary>Why no more of a group is raised since a weapon of its units was changed, or null.</summary>
    internal static string? WhyNotRaise(GroundGroupBlueprint group, ModDataStore data)
        => group.Members.Keys.Select(d => data.GroundDesigns.GetValueOrDefault(d)).FirstOrDefault(d => d?.Unfit != null) is { } design
            ? $"{design.Name} cannot be raised since a part of it was changed. {design.Unfit} Open it in the unit designer and save it again." : null;

    /// <summary>
    /// Marks a design of a faction's own obsolete, or takes it back into use, with the group that was saved with it: no more of that group is raised. Whatever has the
    /// design keeps it, and so does the profile library. Null, or why it cannot be.
    /// </summary>
    internal static string? SetObsolete(Game game, int factionId, string id, bool obsolete)
    {
        var data = game.StartingGameData;
        if (!data.GroundDesigns.TryGetValue(id, out var design) || design.OwnerFactionId != factionId || design.Deleted)
            return "You have no such unit design.";
        design.Obsolete = obsolete;
        if (GroupOf(design, data) is { } group)
            group.Obsolete = obsolete;
        return null;
    }

    /// <summary>
    /// Deletes a design of a faction's own, with the group that was saved with it. Both are only taken off the lists: armies, groups, battles
    /// and reports go on naming them. Null, or why it cannot be.
    /// </summary>
    internal static string? Delete(Game game, int factionId, string id)
    {
        var data = game.StartingGameData;
        if (!data.GroundDesigns.TryGetValue(id, out var design) || design.OwnerFactionId != factionId || design.Deleted)
            return "You have no such unit design.";
        design.Deleted = true;
        // A group that has been given other units since is one of the player's own making.
        if (data.GroundGroups.TryGetValue(id, out var group) && group.OwnerFactionId == factionId && group.Members.Keys.All(m => m == id))
            group.Deleted = true;
        return null;
    }

    /// <summary>What the player is told about a design: its weight, armour, guns and price, and, when asked for, how it does against another.</summary>
    internal static GroundDesignStats Stats(Game game, int factionId, GroundDesignSpec spec)
    {
        var data = game.StartingGameData;
        var design = Draft(spec, data, "draft", factionId);
        string problem = OutOfSight(design, game, factionId) ?? Problem(design, spec.Members, data, spec) ?? "";
        var stats = new List<GroundStatView>();
        // What it says in a few words, and in whose popup it is on the Stats tab: see GroundStatView.
        void Add(string section, string name, string value, string brief = "", string under = "", string tip = "", bool warns = false, bool repeats = false)
            => stats.Add(new GroundStatView(section, name, value) { Brief = brief, Under = under, Tip = tip, Warns = warns, Repeats = repeats });
        var levels = GroundTech.LevelsOf(game, factionId);
        var parts = design.PartsIn(data).Select(p => p.With(levels)).ToList();
        bool person = design.Species != "", powered = person && GroundPowerArmour.FrameOf(parts) != null;
        var clash = data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
        var battle = data.GroundCombatRules[CoreIds.GroundCombatRules].Battle;
        var crewRules = battle?.Crew ?? new();
        var worlds = GroundWorlds.For(game, factionId);
        var on = worlds.FirstOrDefault(w => w.Id == spec.World) ?? worlds[0];
        string onWorld = "On " + on.Name;
        double landMs = 0;
        GroundMobilityView? going = null;

        // A vehicle without wheels or tracks yet is not on foot for that.
        void CrossCountry(double speedMs)
        {
            if ((person || parts.Any(p => p.Kind == GroundComponentKind.RunningGear)) && GroundGoing.ViewOf(GroundGoing.MobilityOf(parts, person), clash, GroundGoing.PressureOf(parts, clash)) is { } mobility)
            {
                (landMs, going) = (speedMs, mobility);
                Add("Unit", "Cross-country", mobility.Note, brief: mobility.Note.Split(" cross-country")[0],
                    tip: string.Join("\n", mobility.Going.Select(g => $"{g.Ground}: {100 * g.Share:0} %, {speedMs * g.Share * 3.6:0.0} km/h")));
            }
        }

        double kg = parts.Sum(p => p.MassKg);
        string weighs = person && !powered ? "Carries" : "Weight";
        Add("Unit", weighs, Weight(kg) + (powered ? ", without its pilot" : ""), brief: Weight(kg));
        if (powered)
        {
            Add("Unit", "Actuators carry", $"{Weight(GroundPowerArmour.CarriesKg(parts))}; {Weight(Math.Max(0, GroundPowerArmour.CarriesKg(parts) - kg))} left", warns: GroundPowerArmour.CarriesKg(parts) < kg);
            Add("Unit", "Power", $"{parts.Sum(p => p.PowerKw):0.#} kW, of which it needs {parts.Sum(p => p.NeedsKw):0.#} kW", warns: parts.Sum(p => p.PowerKw) < parts.Sum(p => p.NeedsKw));
            Add("Unit", "Air", parts.Any(p => p.Sealed) ? "sealed: it keeps its own air, in a vacuum too" : "not sealed: its pilot breathes the air there is", brief: parts.Any(p => p.Sealed) ? "sealed" : "not sealed");
            Add("Unit", "In a transport", $"takes {GroundPowerArmour.SeatsFor(design, data)} seats of soldiers", under: weighs);
        }
        if (!person)
        {
            int crew = parts.Count(p => p.Kind == GroundComponentKind.Crew);
            string jobs = GroundCrewWork.Summary(parts, person, crewRules);
            // What one more would do stays in view.
            Add("Unit", "Crew", crew.ToString(), brief: jobs.Split(" — ") is { Length: 2 } hint ? $"{crew}: {hint[1]}" : "");
            if (jobs.Length > 0)
                Add("Unit", "Crew jobs", jobs, under: "Crew", tip: $"The crew take the jobs in this order by themselves. One who drives alone cannot fire on the move, and spots only {crewRules.LoneMovingArcDeg:0}° ahead then; without a commander a crew on the move spots {crewRules.MovingArcDeg:0}° ahead. A commander sees all round and {100 * (crewRules.CommanderSightShare - 1):0}% further. When one of the crew is wounded, the last job on the list is left undone.");
            if (parts.Sum(p => p.Seats) is > 0 and var seats)
                Add("Unit", "Passengers", $"{seats} soldiers");
            if (parts.Sum(p => p.DeckKg) is > 0 and var deckKg)
                Add("Unit", "Vehicle deck", $"{Weight(deckKg)} of vehicles and guns; the unit weighs {Weight(kg + deckKg)} when it is full", brief: Weight(deckKg));
            bool driven = parts.Any(p => p.Kind == GroundComponentKind.Engine);
            bool flies = parts.Any(p => p.Lift != GroundLiftKind.None);
            var push = GroundPropulsion.Of(parts);
            double fuel = parts.Where(p => !p.FuelForOthers).Sum(p => p.FuelKg), burns = flies ? push.FuelKgPerKm : GroundPropulsion.BurnOf(parts);
            double speed = ClashRunner.AdvanceMs(parts, false, clash), dashes = ClashRunner.DashMsOf(parts, false, clash);
            bool weak = driven && ClashRunner.HauledKg(parts) < kg;
            bool stalls = GroundWorlds.Stalls(on, parts);
            if (flies)
            {
                stats.AddRange(GroundWorlds.Stats(on, parts, person, data.GroundCombatRules[CoreIds.GroundCombatRules]));
                string Attacks(FlightWorld world) => GroundFlight.Rate(parts, data.GroundCombatRules[CoreIds.GroundCombatRules].Air, world) is { Problem: "" } can
                    ? $"attacks up to {can.RadiusKm:N0} km away with {100 * can.Load:0} % of its munitions, at {can.SpeedMs * 3.6:0} km/h" : "it cannot fly";
                bool likeEarth = Math.Abs(on.Is.AirKgM3 - FlightWorld.Earth.AirKgM3) < 0.01 && Math.Abs(on.Is.GravityMs2 - FlightWorld.Earth.GravityMs2) < 0.1;
                foreach (var (name, world) in new[] { ("On Earth", FlightWorld.Earth), ("On a moon without air", new FlightWorld(0, GroundWorlds.LowGravityMs2, 0)) })
                    Add("Flight", name, Attacks(world), under: "Can fly", repeats: name == "On Earth" && likeEarth && Attacks(world) == Attacks(on.Is));
                if (parts.Max(p => p.LeastAirKgM3) is > 0 and var thin)
                    Add("Flight", "Air", $"needs {thin:0.##} kg/m³; Earth's has {FlightWorld.Earth.AirKgM3:0.##}", under: onWorld, repeats: likeEarth);
                Add("Flight", "Lift", $"{Weight(parts.Sum(p => p.LiftKg))} on Earth", under: "Lift", repeats: likeEarth);
                if (parts.Count(p => p.Lift == GroundLiftKind.Rotors) is > 0 and var rotors)
                    Add("Flight", "Rotors", rotors == 1 ? "one, and a small one at the tail that keeps the body from turning with it"
                        : (rotors == 2 ? "two, one in front of the other" : $"{rotors} on booms round the body") + ": neighbours turn opposite ways, so it needs none at the tail", under: "Lift");
                if (driven && double.IsFinite(push.HaulsKg))
                    Add("Flight", "Thrust", $"carries {Weight(push.HaulsKg)} at full speed on Earth; it has {Weight(kg + push.FuelKg)} with fuel and a full load", under: "Lift");
                var role = GroundFlight.RoleOf(parts);
                Add("Flight", "Flies as", role switch
                {
                    GroundAirRole.Fighter => "a fighter: it circles over the battlefield and meets the enemy's aircraft",
                    GroundAirRole.Recon => "a scout: it circles over the battlefield, finds the enemy and directs fire on them",
                    _ => "a ground-attack aircraft: it comes when it is called in on somebody",
                }, brief: role switch { GroundAirRole.Fighter => "a fighter", GroundAirRole.Recon => "a scout", _ => "a ground-attack aircraft" });
                var ceiling = parts.Where(p => p.Lift != GroundLiftKind.None).Min(p => p.Ceiling);
                Add("Flight", "Highest over a battlefield", ceiling switch
                {
                    GroundAirBand.Low => "low: in reach of guns and missiles", GroundAirBand.Medium => "medium: hard to reach for guns, and best for missiles", _ => "high: out of reach of guns",
                } + (role == GroundAirRole.Strike ? "; it attacks from low" : ""), brief: ceiling.ToString().ToLowerInvariant());
            }
            else if (!GroundFloating.IsBoat(parts))
                Add("Unit", GroundWorlds.SpeedName(parts, clash), $"{speed * 3.6:0.0} km/h" + (!driven ? ", pushed by its crew"
                : weak ? $", too heavy for its engine: at up to {Weight(ClashRunner.HauledKg(parts))} it would do {speed * kg / ClashRunner.HauledKg(parts) * 3.6:0.0} km/h" : "") + (stalls ? ", where its engine runs" : ""),
                    brief: $"{(stalls ? 0 : speed * 3.6):0.0} km/h" + (!driven ? ", pushed by its crew" : !stalls && weak ? ", too heavy for its engine" : ""),
                    warns: stalls || weak, tip: driven ? AboutSpeed() : "");
            if (driven && !flies && !stalls)
            {
                string advance = GroundWorlds.SpeedName(parts, clash);
                if (dashes > 0)
                    Dashes(dashes);
                double Haste(double pace) => ClashRunner.HasteMs(parts, false, pace, clash);
                double leaves = Haste(clash.Haste.WithdrawPace), flanks = Haste(clash.Haste.FlankPace), fetches = Haste(clash.Haste.SupplyPace);
                if (Math.Max(leaves, flanks) > speed)
                    Add("Unit", "Away from the enemy", $"{leaves * 3.6:0.0} km/h when it withdraws, {flanks * 3.6:0.0} km/h round a flank while nobody has spotted it", under: advance, tip: $"On good level ground; sand, woods, slopes and damage slow it down as always. Within {clash.Haste.WaryWithinM:0} m of an enemy ahead it goes on at the speed of an advance.");
                if (fetches > speed)
                    Add("Unit", "Supply runs", $"{fetches * 3.6:0.0} km/h on the way to supplies and back, and as a truck behind the line", under: advance);
            }
            if (GroundFloating.SpeedOf(parts, clash) is > 0 and var afloat)
            {
                double full = GroundFloating.FullSpeedOf(parts, clash);
                Add("Unit", "Speed on water", $"{afloat * 3.6:0.0} km/h in a fight" + (afloat < full - 1e-6 ? $"; with more power for its weight it would do {full * 3.6:0.0} km/h" : ""),
                    brief: $"{(stalls ? 0 : afloat * 3.6):0.0} km/h" + (!stalls && afloat < full - 1e-6 ? ", too heavy for its power" : ""), warns: stalls || afloat < full - 1e-6,
                    tip: "Its top speed comes from what drives it on the water. It reaches that with enough power for its weight, and more power adds nothing.");
                double draft = GroundFloating.DraftM(parts);
                Add("Unit", "Draft", GroundFloating.IsBoat(parts) ? $"{draft:0.0} m: it goes only where the water is at least so deep{(parts.Any(p => p.DeckKg > 0) ? ", which is with a full vehicle deck" : "")}"
                    : draft > 0 ? $"{draft:0.0} m when it swims" : "none: it is above the water", brief: draft > 0 ? $"{draft:0.0} m" : "none");
                Add("Unit", "Goes on", GroundFloating.IsBoat(parts) ? "water only: rivers, lakes and the sea"
                    : GroundFloating.Swims(parts) ? "land, and it swims over rivers and lakes; not over lava"
                    : "water of any depth and level land; not up steep slopes, through thick woods or over lava",
                    brief: GroundFloating.IsBoat(parts) ? "water only" : GroundFloating.Swims(parts) ? "land, rivers and lakes" : "water and level land");
            }
            if (parts.FirstOrDefault(p => p.Legs > 0) is { } legs)
                Add("Unit", "Stands", $"on {2 * legs.Legs} legs, its belly {legs.LegM:0.0} m over the ground; they carry {Weight(legs.CarriesKg)}", brief: $"on {2 * legs.Legs} legs, {legs.LegM:0.0} m up",
                    tip: "From higher up it sees and fires over more of the ground before it, and more of it is seen and hit over that. Legs are at their best on rock, in woods and between ruins, and uphill.");
            CrossCountry(stalls ? 0 : speed);
            if (driven && !flies && battle is { MountedMarchKmPerDay: > 0 })
            {
                double share = GroundTransports.DriveShareOf(parts, battle), kmPerDay = share > 0 ? Math.Max(battle.MarchKmPerDay, battle.MountedMarchKmPerDay * share) : battle.MountedMarchKmPerDay;
                Add("Unit", "Map speed", $"{kmPerDay:0} km a day", tip: "How far it marches in a day over open, level ground. An army goes as fast as its slowest vehicle, and on foot when not all of its soldiers have seats."
                    + (battle.MarchPower == null || GroundFloating.HasDeck(parts) ? "" : " More power for its weight makes it faster, though each further kW adds less."));
            }
            if (burns > 0)
                Add("Unit", "Fuel", $"{fuel:0} kg, {fuel / burns:0} km");
            else if (driven)
                Add("Unit", "Fuel", "it needs none");
            if (parts.Any(p => p.HarvestKgPerDay > 0))
            {
                double delivers = SpiceHarvesting.KgPerDay(parts, GroundCondition.NoEffect), dug = parts.Sum(p => p.HarvestKgPerDay), capacity = parts.Sum(p => p.ProcessKgPerDay);
                Add("Unit", "Spice", $"{delivers:#,0} kg a day from a deposit that is easy to get at, less from others"
                    + (capacity <= 0 ? $"; with a processor it would be {dug:#,0} kg" : capacity < dug ? $"; the processor keeps up with {capacity:#,0} of the {dug:#,0} kg that it digs" : $"; {SpiceHarvesting.KgPerDay(parts, GroundCondition.ProcessorOut):#,0} kg while the processor is wrecked"),
                    brief: $"{delivers:#,0} kg a day", warns: capacity < dug, tip: $"Raw sand gives {100 * SpiceHarvesting.RawYieldShare:0} % of the spice that a processor gets out of it. The engine drives the processor, and has so much less power to move the vehicle.");
            }
            if (GroundPropulsion.PoweredShare(parts) is < 1 and var pull)
                Add("Unit", "Power supply", $"TOO SMALL: it gives {parts.Where(p => p.Kind == GroundComponentKind.PowerSupply).Sum(p => p.PowerKw):0} kW, and the motors need {parts.Where(p => p.Kind == GroundComponentKind.Engine).Sum(p => p.NeedsKw):0} kW. They pull {100 * pull:0} % of what they could",
                    brief: $"TOO SMALL: the motors pull {100 * pull:0} % of what they could", warns: true);
            if (GroundPropulsion.NeedsOxygenOf(parts) is > 0 and var oxygen)
                Add("Unit", "Air", $"its engine needs {oxygen:0.#} kPa of oxygen: where the air has less it cannot {(flies ? "fly" : "move in a fight")}", under: onWorld);
        }
        else
        {
            double pace = ClashRunner.AdvanceMs(parts, true, clash);
            Add("Unit", "Speed in a fight", $"{pace * 3.6:0.0} km/h" + (powered ? $"; it marches at {100 * GroundPowerArmour.PaceOf(parts):0} % of the pace of soldiers" : ""), brief: $"{pace * 3.6:0.0} km/h",
                tip: clash.Dash == null ? "" : "This is the average: they go in dashes, some at a time while the others cover them.");
            if (ClashRunner.DashMsOf(parts, true, clash) is > 0 and var runs)
                Dashes(runs);
            CrossCountry(pace);
            if (battle != null)
                Add("Unit", "Map speed", $"{battle.MarchKmPerDay * GroundPowerArmour.PaceOf(parts):0} km a day on foot", brief: $"{battle.MarchKmPerDay * GroundPowerArmour.PaceOf(parts):0} km a day");
        }
        if (stats.All(s => s.Section != onWorld))
            stats.AddRange(GroundWorlds.Stats(on, parts, person, data.GroundCombatRules[CoreIds.GroundCombatRules]));

        GroundTarget? shape = null;
        try
        {
            shape = GroundSceneBuilder.Unhashed(design, data);
        }
        catch (ArgumentException)
        {
            // Not finished: how it looks is not known yet.
        }
        // Measured once: it takes a while.
        var size = shape == null ? default : ClashRunner.SizeOf(shape);
        var made = design.CustomHull is { } own ? GroundCrewWork.WithJobs(GroundCustomHull.ViewOf(own, spec.CustomHull ?? new(), parts) with
            { Mount = GroundCustomHull.MountOf(own, parts, data.GroundCombatRules[CoreIds.GroundCombatRules].CustomHull) }, parts, crewRules) : null;
        if (made != null)
        {
            var hull = design.CustomHull!;
            Add("Hull", "Size", $"{made.LengthM:0.0} m long, {made.WidthM:0.0} m wide, {made.HeightM:0.0} m high", brief: $"{made.LengthM:0.0} x {made.WidthM:0.0} x {made.HeightM:0.0} m");
            Add("Hull", "Weight of the hull", $"{Weight(made.MassKg)}: {Weight(hull.PlatesKg)} of plates{(hull.MountKg > 0 ? $", {Weight(hull.MountKg)} of gun mount" : "")} and {Weight(made.MassKg - hull.PlatesKg - hull.MountKg)} of frame", brief: Weight(made.MassKg));
            Add("Hull", "Plates", $"{hull.SurfaceM2:0} m² of {MaterialName(hull.Spec.Material)}", under: "Weight of the hull");
            if (made.Mount is { } mount)
                Add("Hull", "Gun mount", (mount.Casemate ? "a casemate in the hull" : mount.ArcDeg < 360 ? "a turret that turns only so far" : "a turret") + (mount.ArcDeg < 360 ? $": it fires up to {mount.ArcDeg / 2:0.#}° to each side" : ": it fires all round"),
                    brief: $"{(mount.Casemate ? "casemate" : "turret")}, {mount.ArcDeg:0}°", tip: "For an enemy outside its arc the whole vehicle has to turn first. A wider arc needs a heavier ring and drive.");
            Add("Hull", "Room inside", $"{hull.InsideM3:0.0} m³, of which the parts take {made.Parts.Sum(p => p.SizeM[0] * p.SizeM[1] * p.SizeM[2]):0.0} m³", under: "Size");
            if (shape != null)
                Add("Hull", "Shows", $"{size.FrontM2:0.0} m² from the front, {size.SideM2:0.0} m² from the side, {size.TopM2:0.0} m² from above", under: "Size");
            if (parts.Where(p => p.Kind == GroundComponentKind.Engine).Sum(GroundCustomHull.PowerKw) is > 0 and var kw)
                stats.Add(new GroundStatView("Hull", "Power to weight", $"{kw / (kg / 1000):0.0} kW a tonne" + (parts.All(p => p.Lift == GroundLiftKind.None) && parts.Sum(p => p.HaulsKg) > 0 ? $"; full speed in an advance up to {Weight(ClashRunner.HauledKg(parts))}" : ""))
                    { Place = "Unit", Brief = $"{kw / (kg / 1000):0.0} kW a tonne" });
        }
        if (shape != null)
        {
            double seen = ClashRunner.VisibilityOf(size.FrontM2, size.SideM2, parts, clash), optics = ClashRunner.SightOf(parts);
            var lookouts = GroundCrewWork.Of(parts, person, crewRules);
            double sight = lookouts.Sight(optics, 0, crewRules);
            string From(double share) => $"{Math.Round(clash.SpotRangeM * share / 50) * 50:0} m";
            Add("Spotting", "Visibility", $"{100 * seen:0} % of a soldier's", under: "How easy to spot");
            Add("Spotting", "How easy to spot", $"moving in the open from {From(seen)}, standing still from {From(seen * clash.StillSpotShare)}, once it has fired from {From(seen * GroundFireReveal.SpotShare(parts.Where(p => p.Kind == GroundComponentKind.Gun).Select(p => p.FireSeenShare).DefaultIfEmpty(1).Max(), clash))}", brief: $"from {From(seen)}");
            Add("Spotting", "Spotting range", $"{From(sight)} to a moving soldier" + (sight > 1 ? $", {100 * sight:0} % of plain eyes" : ", with plain eyes"), brief: From(sight));
            if (lookouts.Crew > 0 && optics > 1 && !lookouts.HasCommander(0) && crewRules.OpticsShareWithoutCommander < 1)
                Add("Spotting", "Without a commander", $"its optics do {100 * crewRules.OpticsShareWithoutCommander:0} % of what they could, since nobody has the time to look through them. With one more of the crew it would spot a moving soldier from {From(optics * crewRules.CommanderSightShare)}", under: "Spotting range");
            if (parts.Any(p => p.Lift != GroundLiftKind.None) && parts.Max(p => p.AirSpotsShare) is > 0 and var fromAir)
                Add("Spotting", "From the air", $"{From(fromAir)} to a moving soldier in the open", brief: From(fromAir));
            Add("Spotting", "Through smoke", ClashRunner.SeeThroughOf(parts) is > 0 and var through ? $"sees through {100 * through:0} % of ordinary smoke, and no better than plain eyes through smoke that hides heat"
                : "plain eyes: thin smoke shortens its sight and spoils its aim, thick smoke hides the enemy", under: "Spotting range");
        }

        var layers = parts.SelectMany(p => p.Kind == GroundComponentKind.Hull ? p.Hull!.Layers : p.Kind is GroundComponentKind.WornArmour or GroundComponentKind.PoweredShell or GroundComponentKind.PoweredFrame ? p.Layers : new()).OrderBy(l => l.Area == "" && powered).ToList();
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
            int loaded = gun.AlsoFires.Prepend(gun.Round).Distinct().Where(data.GroundRounds.ContainsKey).Sum(r => Rounds(parts, r));
            string has = $", {loaded} rounds", aircraft = gun.AirRangeM > 0 ? $", aircraft to {gun.AirRangeM:0} m" : "";
            if (gun.AirToAirRangeM > 0)
                Add("Weapons", gun.Name, $"at other aircraft to {gun.AirToAirRangeM:0} m, {gun.AirRounds} each time they meet" + (gun.AirHitChance > 0 ? $", {100 * gun.AirHitChance:0} % of them hit" : ""), brief: $"at aircraft to {gun.AirToAirRangeM:0} m{has}");
            else if (parts.Any(p => p.Lift != GroundLiftKind.None))
                Add("Weapons", gun.Name, $"{gun.RoundsPerBeat:0} in an attack" + (gun.Indirect ? $", some {gun.ScatterM * clash.IndirectFire.ObservedScatterShare:0} m off when a forward observer calls it in, some {gun.ScatterM:0} m off otherwise"
                    : gun.Profiles.Contains(AttackProfile.TopAttack) ? ", at vehicles only" : ", on the roof and the side towards it"), brief: $"{gun.RoundsPerBeat:0} in an attack{has}");
            else if (gun.RangeM <= 0)
                Add("Weapons", gun.Name, "for aircraft only", brief: "aircraft only" + (gun.AirRangeM > 0 ? $", to {gun.AirRangeM:0} m" : "") + has);
            else if (gun.Indirect)
            {
                Add("Weapons", gun.Name, $"artillery: {gun.RoundsPerBeat / clash.BeatMinutes:0.#} a minute over hills, at what others have spotted {gun.MinRangeM:0} to {gun.RangeM:0} m away"
                    + (gun.DirectRangeM > 0 ? $"; straight at an enemy it sees within {gun.DirectRangeM:0} m" : ""),
                    brief: $"artillery: {gun.RoundsPerBeat / clash.BeatMinutes:0.#} a minute, {gun.MinRangeM:0} to {gun.RangeM:0} m{has}");
                Add("Weapons", "   Accuracy", $"shells land some {gun.ScatterM * clash.IndirectFire.ObservedScatterShare:0} m off with a forward observer, some {gun.ScatterM:0} m off and {1 / clash.IndirectFire.UnobservedFireShare:0.#} times slower without", under: gun.Name);
                double lagS = clash.IndirectFire.FireDirectionDelayS + (gun.FlightSpeedMs > 0 ? 3000 / gun.FlightSpeedMs : 0);
                Add("Weapons", "   Moving targets", $"at 3000 m shells land where the target was {lagS * clash.IndirectFire.ObservedLeadLagShare:0} s before with a forward observer, {lagS:0} s without", under: gun.Name);
            }
            else
                Add("Weapons", gun.Name, $"{gun.RoundsPerBeat / clash.BeatMinutes:0.#} aimed a minute, to {gun.RangeM:0} m", brief: $"{gun.RoundsPerBeat / clash.BeatMinutes:0.#} a minute, to {gun.RangeM:0} m{aircraft}{has}");
            if (!person && !gun.Secondary && parts.All(p => p.Lift == GroundLiftKind.None) && gun.RangeM > 0 && (!gun.Indirect || gun.DirectRangeM > 0))
                Add("Weapons", "   Aim", GroundGunMounts.Aimed(gun, parts).PlaceErrorShare is < 1 and var error ? $"through a sight: from a halt its gunner is {100 * (1 - error):0} % less wrong about where a target is" : "with plain sights; a gunner's sight would help from a halt", under: gun.Name);
            if (GroundCrewWork.Of(parts, person, crewRules) is { Crew: > 0 } work && !work.HasLoader(0) && GroundCrewWork.ShareWithoutLoader(gun, crewRules) is < 1 and var byHand)
                Add("Weapons", "   Without a loader", $"{100 * byHand:0} % of that rate, since the gunner loads it too", brief: $"{100 * byHand:0} % of that rate", warns: true);
            if (gun.AirRangeM > 0)
                Add("Weapons", "   At aircraft", $"to {gun.AirRangeM:0} m, {gun.AirRounds:0} at each attack" + (gun.AirHitChance > 0 ? $", {100 * gun.AirHitChance:0} % of them hit" : "")
                    + (gun.AirBandShare.Count == 0 ? "" : "; accuracy by altitude: " + string.Join(", ", gun.AirBandShare.Select((s, band) => $"{((GroundAirBand)band).ToString().ToLowerInvariant()} {(s <= 0 ? "does not fire" : $"{100 * s:0} %")}"))), under: gun.Name);
            if (gun.Profiles.Count > 0)
                Add("Weapons", "   Aim points", string.Join(", ", gun.Profiles.Select(p => p switch { AttackProfile.TopAttack => "the roof", AttackProfile.BunkerBuster => "dug-in positions", _ => "straight ahead" })) + "; the crew takes the best", under: gun.Name);
            foreach (string id in gun.AlsoFires.Prepend(gun.Round))
                if (data.GroundRounds.TryGetValue(id, out var round) && Rounds(parts, id) is var count and > 0)
                    Add("Weapons", "   " + round.Name, round.Beam is { } beam ? $"{count} pulses of {Energy(beam.EnergyJ)}; smoke weakens it" : round.Smoke > 0 ? $"{count} rounds, laid on enemies with lasers, and before enemies who could stop an advance over open ground; the smoke hides who is in it or behind it{(round.BlocksThermal ? ", from thermal sights too" : "")}"
                        : $"{count} rounds, {(round.Pellets > 1 ? $"{round.Pellets} pellets each, " : "")}{round.MuzzleSpeedMs:0} m/s, {Energy(round.Pellets * round.MassKg * round.MuzzleSpeedMs * round.MuzzleSpeedMs / 2)}" + (round.Burst != null ? ", bursts" : ""), under: gun.Name);
        }

        var items = parts.Where(IsEquipment).ToList();
        var raising = data.GroundCombatRules[CoreIds.GroundCombatRules].Raising;
        string carried = items.Count == 0 ? "none" : string.Join(", ", items.GroupBy(i => i.Name).Select(i => i.Count() == 1 ? i.Key : $"{i.Count()} x {i.Key}"));
        Add("Equipment", "Items", carried + (items.Count == 0 ? "" : $"; {Weight(items.Sum(i => i.MassKg))}"), brief: carried);
        double extraAmmo = person && !powered ? ExtraAmmoKg(parts, data) : 0;
        if (person && !powered && raising is { MostItemsOnPerson: > 0 })
            Add("Equipment", "A soldier can carry", $"{raising.MostItemsOnPerson} items and {raising.MostItemKgOnPerson:0.#} kg; {Math.Max(0, raising.MostItemsOnPerson - items.Count)} and {Math.Max(0, raising.MostItemKgOnPerson - items.Sum(i => i.MassKg) - extraAmmo):0.#} kg left"
                + (extraAmmo > 0 ? $", with {extraAmmo:0.#} kg of extra ammunition" : ""), under: weighs);
        Add("Equipment", "Forward observer", parts.Any(p => p.Observer)
            ? $"yes: artillery and ships in orbit hit what it sees with {100 * clash.IndirectFire.ObservedScatterShare:0} % of their usual scatter, and hit that first" : "no", brief: "yes", under: parts.Any(p => p.Observer) ? "" : "Items");

        var smoke = parts.Where(p => p.SelfSmokeCharges > 0 && data.GroundRounds.ContainsKey(p.SelfSmokeRound)).ToList();
        string salvos = string.Join(", ", smoke.Select(p => $"{p.SelfSmokeCharges} x {data.GroundRounds[p.SelfSmokeRound].Name}"));
        Add("Equipment", "Smoke of its own", smoke.Count == 0 ? "none" : salvos + "; " + SelfSmoke(smoke.Any(p => data.GroundRounds[p.SelfSmokeRound].BlocksThermal)), brief: salvos, under: smoke.Count == 0 ? "Items" : "");

        if (parts.Sum(p => p.MedicalCare) is > 0 and var medical)
        {
            Add("Medic", "Medical care", $"for {medical:0.#} people");
            Add("Medic", "In a fight", $"up to {100 * clash.Care.MostPeopleSaved:0} % of those who would die in its group are kept alive, though out of the fight, and losses cost up to {100 * clash.Care.MostMoraleSavedByMedics:0} % less morale; other groups get up to {100 * clash.Care.SupportShare:0} % of that", under: "Medical care");
            if (battle != null)
                Add("Medic", "After it", $"up to {100 * battle.MostWoundedBackByMorning:0} % of the wounded are back for the next clash, and of the rest up to {100 * battle.MostWoundedReturn:0} % when the battle is over; without medics {100 * battle.WoundedReturnShare:0} %, and only then", under: "Medical care");
        }
        if (parts.Sum(p => p.RepairSkill) is > 0 and var skill)
        {
            Add("Mechanic", "Repair skill", $"for {skill:0.#} vehicles");
            Add("Mechanic", "In a fight", $"up to {100 * clash.Care.MostVehiclesSaved:0} % of the vehicles knocked out in its group can be put right, though not in the fight, and their loss costs up to {100 * clash.Care.MostMoraleSavedByMechanics:0} % less morale; other groups get up to {100 * clash.Care.SupportShare:0} % of that", under: "Repair skill");
            if (battle != null)
                Add("Mechanic", "After it", $"repairs between clashes succeed up to {100 * battle.MostRepairChance:0} % of the time, without mechanics {100 * battle.RepairChance:0} %, and take up to {100 * battle.MostRepairKgSaved:0} % less supplies; up to {100 * battle.MostRepairedAfterBattle:0} % of what is still broken is put right when the battle is over", under: "Repair skill");
        }

        double supplies = parts.Sum(ClashRunner.SuppliesOf);
        if (supplies > 0)
        {
            Add("Supplies", "Supply points", $"{supplies:0}");
            Add("Supplies", "What they do", "refill the magazines of others, repair vehicles, and feed the troops away from home: a round takes one point for each kilogram it weighs, and so do food and water", under: "Supply points");
        }

        if (parts.Sum(p => p.RationsKg) is > 0 and var rations)
        {
            int crew = parts.Count(p => p.Kind == GroundComponentKind.Crew);
            double days = rations / GroundRations.KgPerPersonPerDay;
            string lasts = person ? $"{days:0.#} days at rest or riding, {days / 2:0.#} days marching on foot" : crew == 0 ? $"{days:0.#} days for one person" : $"{days / crew:0.#} days for its crew of {crew}";
            Add("Rations", "Food and water", $"{rations:0.#} kg: {lasts}", brief: person ? $"{days:0.#} days, {days / 2:0.#} marching" : crew == 0 ? $"{rations:0.#} kg" : $"{days / crew:0.#} days for the crew");
            Add("Rations", "What they do", $"feed the people of its army away from a colony, before its supply points do, and are never used for ammunition or repairs. All share them. A colony fills them up with food and water." + (battle == null ? "" : $" They come on top of the {battle.RationDays:0.#} days of food that everybody has in the pockets."), under: "Food and water");
        }

        if (!person && GroundPropulsion.FuelOf(parts, battle?.OwnFuelKm ?? 0).ForOthersKg is > 0 and var forOthers)
        {
            Add("Tanker", "Fuel for others", $"{forOthers:#,0} kg" + (parts.Any(p => p.FuelForOthers) ? "" : $": what it has beyond {battle!.OwnFuelKm:0} km of its own"), brief: $"{forOthers:#,0} kg");
            Add("Tanker", "What it does", "refills the vehicles of its army, in battle and on the march", under: "Fuel for others");
        }

        foreach (var part in design.GearIn(data).DistinctBy(p => p.UniqueID))
            foreach (var known in GroundTech.Told(part, levels, data))
                stats.Add(known with { Name = $"{part.Name}: {known.Name}" });

        var cost = ArmyRaising.CostOf(new GroundDesignBlueprint { Species = design.Species, Components = design.Components, Fittings = design.Fittings, CustomHull = design.CustomHull }, data);
        if (problem == "" && spec.TestAgainst != "" && data.GroundDesigns.TryGetValue(spec.TestAgainst, out var other))
        {
            TestFire(design, other, $"Its hits on {other.Name}");
            TestFire(other, design, $"Hits of {other.Name} on it");
        }
        string ammoRoom = "";
        if (powered)
            ammoRoom = $"Its actuators carry {GroundPowerArmour.CarriesKg(parts):0} kg, and it weighs {kg:0} kg.";
        else if (person && raising is { MostItemKgOnPerson: > 0 })
            ammoRoom = $"Equipment and ammunition beyond the standard load: {items.Sum(i => i.MassKg) + extraAmmo:0.#} of the {raising.MostItemKgOnPerson:0.#} kg a soldier can carry.";
        return new GroundDesignStats(problem, stats, cost.People, cost.KitKg, cost.Goods) 
        {
            Fitted = design.Components.Distinct().Where(data.GroundComponents.ContainsKey).Select(c => data.GroundComponents[c]).Where(c => GroundFittings.TemplateOf(c, data) != null).Select(c =>
            {
                var (text, facts) = GroundFittings.Told(c, design.Components.Count(o => o == c.UniqueID), design.Fittings!.GetValueOrDefault(c.UniqueID), data);
                return new GroundFittedView(c.UniqueID, text, parts.Where(p => p.UniqueID == c.UniqueID).Sum(p => p.MassKg), facts);
            }).ToList(),
            SpeedMs = landMs, Mobility = going,
            Ammo = AmmoOf(design, data), AmmoRoom = ammoRoom, Hull = made, NeedsResearch = NotResearched(design, game, factionId) ?? "",
        };

        static string Weight(double kg) => kg < 1000 ? $"{kg:0.0} kg" : $"{kg / 1000:0.0} t";
        static string Energy(double joule) => joule < 1e5 ? $"{joule / 1000:0.0} kJ" : $"{joule / 1e6:0.0} MJ";
        string MaterialName(string id) => id.Replace('-', ' ');

        void Dashes(double ms) => Add("Unit", "Dash speed", $"{ms * 3.6:0.0} km/h", tip: $"On good level ground. A group crosses the ground in short dashes, with pauses between: all of it when no contact is likely, {100 * clash.Dash!.Possible.Share:0} % at a time when it is possible, and {100 * clash.Dash.UnderFire.Share:0} % under fire, while the others halt and cover. One that is alone moves and halts by turns."
            + (person ? "" : $" A vehicle with {10 * clash.Dash.Power.Usual:0.#} kW a tonne does about {clash.Dash.VehicleMs * 3.6:0} km/h, and more power makes it faster, up to about {10 * Math.Pow(clash.Dash.Power.Most, 1 / clash.Dash.Power.Returns):0} kW a tonne. The faster it is, the harder it is to hit in a dash."));

        // What more power does for it, and what it does not.
        string AboutSpeed()
        {
            if (ClashRunner.DashMsOf(parts, false, clash) > 0)
                return "This is its average speed when it advances on the enemy, pauses and the time in which it covers others included. It grows with the speed of a dash: the running gear and about 10 kW a tonne make a usual one, and more power a faster one, though each further kW adds less. Away from the enemy, on supply runs and on the map it is faster."
                    + (ClashRunner.HauledKg(parts) is var pulls && double.IsFinite(pulls) && parts.Where(p => p.Kind == GroundComponentKind.Engine).Sum(GroundCustomHull.PowerKw) is > 0 and var has ? $" It has {has / (kg / 1000):0.0} kW a tonne." : "")
                    + (GroundWorlds.Stalls(on, parts) ? $" {onWorld} its engine does not run for want of oxygen; where it runs, the vehicle does {ClashRunner.AdvanceMs(parts, false, clash) * 3.6:0.0} km/h." : "");
            double top = ClashRunner.FullSpeedOf(parts, clash) * 3.6, hauls = ClashRunner.HauledKg(parts), kw = parts.Where(p => p.Kind == GroundComponentKind.Engine).Sum(GroundCustomHull.PowerKw);
            return $"This is its speed when it advances on the enemy. It takes about 10 kW a tonne; more adds nothing to it, as its running gear sets the top speed, {top:0.0} km/h for this one."
                + (Math.Max(clash.Haste.WithdrawPace, clash.Haste.SupplyPace) > 1 ? " More power does make it faster away from the enemy, on supply runs and on the map, though each further kW adds less." : "")
                + (double.IsFinite(hauls) && kw > 0 ? $" It has {kw / (kg / 1000):0.0} kW a tonne, and its engine drives up to {Weight(hauls)} at full speed in an advance." : "")
                + (GroundWorlds.Stalls(on, parts) ? $" {onWorld} its engine does not run for want of oxygen; where it runs, the vehicle does {ClashRunner.SpeedOf(parts, false, clash) * 3.6:0.0} km/h." : "");
        }

        // Fresh hits at the muzzle: the same tables the clashes draw from.
        void TestFire(GroundDesignBlueprint shooter, GroundDesignBlueprint target, string section)
        {
            foreach (var round in RoundsOf(shooter, data))
            {
                var table = game.GroundCombat.TestTable(round, target);
                string Share(GroundAspect aspect) => $"{table.Row(aspect, GroundExposure.Open, 1, game.GroundCombat.Rules).ShareWithAny(GroundCondition.Out):P0}";
                Add(section, round.Name, $"out of the fight: front {Share(GroundAspect.Front)}, side {Share(GroundAspect.Side)}, rear {Share(GroundAspect.Rear)}, above {Share(GroundAspect.Roof)}");
            }
        }
    }

    /// <summary>A hull grows round its ammunition. No more than this of one kind is offered.</summary>
    const int MostInHull = 40;

    static double SpaceOf(GroundComponentBlueprint c) => c.SizeM[0] * c.SizeM[1] * c.SizeM[2];

    /// <summary>The ammunition of each gun of a design: what there is for it, how much it has, and how much would find room.</summary>
    static List<GroundAmmoView> AmmoOf(GroundDesignBlueprint design, ModDataStore data)
    {
        var parts = design.GearIn(data).ToList();
        var rules = data.GroundCombatRules[CoreIds.GroundCombatRules];
        var views = new List<GroundAmmoView>();
        // What two guns can fire is shown with the first.
        var shown = new HashSet<string>();
        foreach (var gun in parts.Where(p => p.Kind == GroundComponentKind.Gun).DistinctBy(p => p.UniqueID).OrderBy(p => p.Secondary))
        {
            var standard = StandardLoadOf(gun, data);
            var packs = AmmunitionOf(gun, data).Where(c => (!c.Deleted || parts.Any(p => p.UniqueID == c.UniqueID)) && shown.Add(c.UniqueID)).Select(c => new GroundAmmoPackView(c.UniqueID, c.Name,
                data.GroundRounds.TryGetValue(c.Round, out var round) ? round.Name : c.Round, OnIt(c).Rounds, OnIt(c).MassKg, SpaceOf(OnIt(c)), parts.Count(p => p.UniqueID == c.UniqueID), standard.Count(p => p == c), Most(OnIt(c)))).ToList();
            if (packs.Count > 0)
                views.Add(new GroundAmmoView(gun.UniqueID, gun.Name, gun.RoundsPerBeat, rules.Clash!.BeatMinutes, packs));
        }
        return views;

        // With its rounds as the design has them.
        GroundComponentBlueprint OnIt(GroundComponentBlueprint kind) => parts.FirstOrDefault(p => p.UniqueID == kind.UniqueID) ?? kind;

        // How many of a kind it could have beside all the rest that it has.
        int Most(GroundComponentBlueprint kind)
        {
            if (design.Species == "")
                return MostInHull;
            var with = parts.Where(p => p.UniqueID != kind.UniqueID).ToList();
            if (GroundPowerArmour.FrameOf(parts) != null)
                return Math.Clamp((int)((GroundPowerArmour.CarriesKg(parts) - with.Sum(p => p.MassKg)) / Math.Max(0.01, kind.MassKg)), 0, GroundAmmoPackView.MostShown);
            double items = with.Where(IsEquipment).Sum(p => p.MassKg);
            for (int n = 0; ; n++)
            {
                with.Add(kind);
                bool room = rules.Raising is not { MostItemKgOnPerson: > 0 } raising || ExtraAmmoKg(with, data) is var extra && (extra <= 0 || items + extra <= raising.MostItemKgOnPerson);
                if (!room || n == GroundAmmoPackView.MostShown)
                    return n;
            }
        }
    }

    /// <summary>How many of a round the parts of a design hold.</summary>
    static int Rounds(List<GroundComponentBlueprint> parts, string round)
        => parts.Where(p => p.Kind == GroundComponentKind.Ammunition && (p.Round != "" ? p.Round : parts.FirstOrDefault(g => g.Kind == GroundComponentKind.Gun)?.Round) == round).Sum(p => p.Rounds);

    /// <summary>The rounds that a design's guns fire and that it carries.</summary>
    internal static List<GroundRoundBlueprint> RoundsOf(GroundDesignBlueprint design, ModDataStore data)
    {
        var parts = design.GearIn(data).ToList();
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

    /// <summary>Where worn armour goes, in words: "Head", "Chest, belly and arms". Empty for anything else, and on a body without areas.</summary>
    internal static string WornOn(GroundComponentBlueprint c, ModDataStore data)
    {
        var areas = c.Kind is GroundComponentKind.WornArmour or GroundComponentKind.PoweredShell ? c.Layers.SelectMany(l => AreasOf(l, data)).Distinct().ToList() : new();
        if (areas.Count > 0 && data.BodyPlans.Values.Any(b => b.Areas.Count == areas.Count))
            return "Whole body";
        var names = areas.Select((a, i) => i == 0 ? a.Name : a.Name.ToLowerInvariant()).ToList();
        return names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";
    }

    /// <summary>What the smoke that a unit carries for itself is for.</summary>
    static string SelfSmoke(bool blocksThermal) => "a group that is spotted and under fire hides itself in smoke when it pulls back, is pinned or shaken in the open, or lets soldiers out"
        + (blocksThermal ? "; thermal sights do not see through it" : "");

    /// <summary>What a component is, in a line.</summary>
    internal static string Describe(GroundComponentBlueprint c, ModDataStore data)
    {
        string Round(string id) => data.GroundRounds.TryGetValue(id, out var round) ? round.Name : id;
        string Armour(IEnumerable<GroundLayerBlueprint> layers, HullZone zone) => string.Join(" + ", layers.Where(l => l.Zones.Contains(zone)).Select(l => $"{l.ThicknessMm:0.#}"));
        return c.Kind switch
        {
            GroundComponentKind.Hull => $"armour front {Armour(c.Hull!.Layers, HullZone.Bow)} mm, sides {Armour(c.Hull.Layers, HullZone.Broadside)} mm, rear {Armour(c.Hull.Layers, HullZone.Stern)} mm"
                + (c.SpottedShare < 1 ? "; hard to spot" : c.SpottedShare > 1 ? "; easy to spot" : ""),
            _ when IsEquipment(c) => string.Join("; ", new[]
            {
                c.Observer ? "directs artillery and strikes from orbit" : "", c.SpotsShare > 1 ? $"spots {100 * (c.SpotsShare - 1):0} % further than plain eyes{(ForSoldiers(c) || c.AirSpotsShare > 1 ? "" : ", for a commander to look through")}" : "",
                GroundGunMounts.IsSight(c) ? $"for the gunner: from a halt, {100 * (1 - c.PlaceErrorShare):0} % less wrong about where a target is, with every gun of the vehicle" : "",
                c.AirSpotsShare > 1 ? $"in an aircraft it finds those on the ground {c.AirSpotsShare:0.#} times as far away" : "",
                c.SelfSmokeCharges > 0 && data.GroundRounds.TryGetValue(c.SelfSmokeRound, out var smoke) ? $"{c.SelfSmokeCharges} x {smoke.Name}: {SelfSmoke(smoke.BlocksThermal)}" : "",
                c.SmokeSeeThrough > 0 ? $"sees through {100 * c.SmokeSeeThrough:0} % of ordinary smoke" : "",
                c.MedicalCare > 0 ? $"medic for {c.MedicalCare:0.#} people: fewer die, and more of the wounded come back" : "",
                c.RepairSkill > 0 ? $"mechanic for {c.RepairSkill:0.#} vehicle{(c.RepairSkill == 1 ? "" : "s")}: fewer are lost, and more are repaired" : "",
                ClashRunner.SuppliesOf(c) > 0 ? $"{ClashRunner.SuppliesOf(c):0} supply points for others" : "",
                c.HarvestKgPerDay > 0 ? $"digs up to {c.HarvestKgPerDay:#,0} kg of spice a day; without a processor half of that is lost" : "",
                c.ProcessKgPerDay > 0 ? $"processes up to {c.ProcessKgPerDay:#,0} kg of spice a day, and takes {c.NeedsKw:0} kW from the engine" : "",
                c.RationsKg > 0 ? $"{c.RationsKg:0.#} kg of food and water, for people only" : "",
                c.Charge is { Count: > 0 } charge ? $"{charge.Count} breaching charges of {charge.TntKg:0.#} kg for doors and walls" : "",
            }.Where(t => t != "")),
            GroundComponentKind.PoweredFrame => $"{(c.Closed ? "a closed frame, which a shell all round and life support seal" : "an open frame, which cannot be sealed")}; {c.StandoffM * 100:0} cm round the pilot; takes {c.SeatsTaken} seats of soldiers in a transport",
            GroundComponentKind.PowerPack => $"gives {c.PowerKw:0.#} kW, on the back",
            GroundComponentKind.Actuators => $"carry {c.CarriesKg:0} kg, the armour itself with it, at {100 * c.PaceShare:0} % of the pace of soldiers; need {c.NeedsKw:0.#} kW",
            GroundComponentKind.LifeSupport => $"air, seals and cooling: it fights in a vacuum and in bad air; needs {c.NeedsKw:0.#} kW, a closed frame and a shell all round",
            GroundComponentKind.WeaponMount => $"holds a gun of a vehicle of up to {c.CarriesKg:0} kg beside the weapon in the hands",
            GroundComponentKind.WornArmour or GroundComponentKind.PoweredShell => (c.Sealed ? "keeps its own air; " : "") + string.Join("; ", c.Layers.GroupBy(l => (l.ThicknessMm, l.Material)).Select(g => $"{g.Key.ThicknessMm:0.#} mm {g.Key.Material.Replace('-', ' ')}: "
                + string.Join(", ", g.SelectMany(l => l.Area == "" ? l.Zones.Select(SideName) : l.Zones.Select(SideName).Prepend(AreasOf(l, data).FirstOrDefault()?.Name.ToLowerInvariant() ?? l.Area))))),
            GroundComponentKind.Lift => (c.Lift == GroundLiftKind.FanPods ? "a pair of tilting pods; each " : c.Lift == GroundLiftKind.FlappingWings ? "a pair of beating wings; each " : "") + $"lifts {c.LiftKg / 1000:0.#} t on Earth, at {c.AirSpeedMs * 3.6:0} km/h" + (c.LeastAirKgM3 > 0 ? $"; needs {c.LeastAirKgM3:0.##} kg/m³ of air" : "; needs no air")
                + $"; flies {(c.Ceiling == GroundAirBand.Low ? "low" : c.Ceiling == GroundAirBand.Medium ? "up to medium altitude" : "high")}",
            GroundComponentKind.Propulsion when c.Propulsion == GroundPropulsionKind.Propeller => $"{2 * c.BladeM:0.0} m across with {c.Blades} blades, for some {c.ShaftKw:#,0} kW; up to {c.AirSpeedMs * 3.6:0} km/h",
            GroundComponentKind.Propulsion when c.Propulsion == GroundPropulsionKind.ThrustFan => $"two fans in ducts at the stern that push a hovercraft, at {100 * c.SpeedShare:0} % of the speed of plain ones",
            GroundComponentKind.Propulsion when c.Propulsion == GroundPropulsionKind.SwimDrive => $"waterjets, a trim vane and floats for {c.FloatsKg / 1000:0.0} t: a vehicle on wheels or tracks swims with it, at {100 * c.WaterPace:0} % of the speed that it has on land with a good engine",
            GroundComponentKind.Propulsion => "what a jet engine or a gas turbine blows out of; it can have an afterburner",
            GroundComponentKind.Gun when c.AirToAirRangeM > 0 => $"for an aircraft, at other aircraft to {c.AirToAirRangeM:0} m; fires " + string.Join(", ", c.AlsoFires.Prepend(c.Round).Select(Round)),
            GroundComponentKind.Gun when c.AirRangeM > 0 => $"at aircraft to {c.AirRangeM:0} m" + (c.RangeM > 0 ? $", at the ground to {c.RangeM:0} m" : "") + "; fires " + string.Join(", ", c.AlsoFires.Prepend(c.Round).Select(Round)),
            GroundComponentKind.Gun => (c.Indirect ? $"artillery, {c.MinRangeM:0} to {c.RangeM:0} m; fires " : $"to {c.RangeM:0} m; fires ") + string.Join(", ", c.AlsoFires.Prepend(c.Round).Select(Round)),
            GroundComponentKind.Ammunition => $"{c.Rounds} x {(c.Round != "" ? Round(c.Round) : "the first gun's round")}",
            GroundComponentKind.Cargo when c.Seats > 0 => $"seats for {c.Seats} soldiers",
            GroundComponentKind.Cargo when c.DeckKg > 0 => $"takes {c.DeckKg / 1000:0.#} t of vehicles and guns across water, on a vessel or a hovercraft",
            GroundComponentKind.Engine => (c.NeedsKw > 0 ? $"needs a power supply of {c.NeedsKw:0} kW" : c.FuelKgPerKm > 0 ? (c.FuelKg > 0 ? $"{c.FuelKg:0} kg of fuel, " : "burns ") + $"{c.FuelKgPerKm:0.##} kg a km" : "needs no fuel")
                + (c.HaulsKg > 0 ? $"; full speed in an advance up to {c.HaulsKg / 1000:0.#} t" : "") + (c.NeedsOxygenKPa > 0 ? "; needs oxygen in the air" : ""),
            GroundComponentKind.PowerSupply => $"gives electric motors {c.PowerKw:0} kW; " + (c.FuelKgPerKm > 0 ? $"burns {c.FuelKgPerKm:0.##} kg a km" : "needs no fuel") + (c.NeedsOxygenKPa > 0 ? "; needs oxygen in the air" : ""),
            GroundComponentKind.FuelTank => $"{c.FuelKg:0} kg of fuel{(c.OwnOxygen ? " and oxygen" : "")}" + (c.FuelForOthers ? " for other vehicles" : " for its own engine"),
            GroundComponentKind.RunningGear when c.Mobility == GroundMobility.Boat => $"drives a boat on water, and nowhere else; takes up to {c.ShaftKw:#,0} kW",
            GroundComponentKind.RunningGear when c.Mobility == GroundMobility.Hover => $"an air cushion that holds up {c.CarriesKg / 1000:0.0} t over water and level land; it needs Thrust fans to push it",
            GroundComponentKind.RunningGear => (c.Legs > 0 ? "Hips, knees and feet on both sides of the hull. " : "") + GroundGoing.ViewOf(c.Mobility, data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!)?.Note ?? "",
            _ => "",
        };
    }
}
