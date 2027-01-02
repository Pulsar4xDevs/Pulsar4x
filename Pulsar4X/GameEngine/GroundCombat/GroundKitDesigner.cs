using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NCalc;
using Newtonsoft.Json.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Technology;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The designer of ground weapons, and of the engines that were designed before they were adjusted on the unit (<see cref="GroundFittings"/>): a <see cref="GroundKitTemplateBlueprint"/> and what a player has set make an engine, or a
/// gun with its rounds and their ammunition, of a faction's own. They go into the game's own copy of the mod data, as the designs of <see cref="GroundDesigner"/> do, and like
/// those can be replaced by another of the same name.
/// </summary>
public static class GroundKitDesigner
{
    /// <param name="Part">The weapon or engine.</param>
    /// <param name="Problem">Empty when it can be built.</param>
    internal sealed record Kit(GroundComponentBlueprint Part, List<GroundRoundBlueprint> Rounds, List<GroundComponentBlueprint> Ammunition, List<GroundStatView> Stats, string Problem);

    /// <summary>What a template makes of these values. Throws <see cref="ArgumentException"/> when a formula of the template is wrong.</summary>
    internal static Kit Make(GroundKitTemplateBlueprint template, GroundKitSpec spec, string id, int? factionId)
    {
        string name = spec.Name.Trim();
        var values = ValuesOf(template, spec.Values);
        var formulas = new Formulas(template, values, name.Length > 0 ? name : template.Name);

        var part = formulas.Fill<GroundComponentBlueprint>(template.Component);
        (part.UniqueID, part.Name, part.OwnerFactionId, part.Template, part.TemplateValues) = (id, name, factionId, template.UniqueID, values);
        if (!template.Component.ContainsKey(nameof(part.Kind)))
            part.Kind = GroundComponentKind.Gun;
        var rounds = new List<GroundRoundBlueprint>();
        var ammunition = new List<GroundComponentBlueprint>();
        var loads = new List<(string Id, int Count)>();
        foreach (var kind in template.Rounds.Where(r => formulas.Holds(r.When)))
        {
            var round = formulas.Fill<GroundRoundBlueprint>(kind.Round);
            (round.UniqueID, round.OwnerFactionId) = ($"{id}-{kind.Id}", factionId);
            rounds.Add(round);
            var load = formulas.Fill<GroundComponentBlueprint>(kind.Ammunition);
            (load.UniqueID, load.Kind, load.Round, load.OwnerFactionId) = ($"{id}-{kind.Id}-load", GroundComponentKind.Ammunition, round.UniqueID, factionId);
            ammunition.Add(load);
            loads.Add((load.UniqueID, (int)formulas.Evaluate(kind.Loads)));
        }
        part.Round = rounds.FirstOrDefault()?.UniqueID ?? "";
        part.AlsoFires = rounds.Skip(1).Select(r => r.UniqueID).ToList();
        // One of each before a second of any, since they may not all find room.
        for (int i = 0; i < loads.Select(l => l.Count).DefaultIfEmpty(0).Max(); i++)
            part.StandardLoad.AddRange(loads.Where(l => l.Count > i).Select(l => l.Id));

        string problem = part.Kind == GroundComponentKind.Gun && rounds.Count == 0 ? "It needs at least one kind of round." : template.Checks.Where(c => formulas.Holds(c.When)).Select(c => formulas.Text(c.Text)).FirstOrDefault() ?? "";
        var stats = template.Stats.Where(s => formulas.Holds(s.When)).Select(s => new GroundStatView("Kit", s.Name, formulas.Text(s.Text))).ToList();
        foreach (var (round, load) in rounds.Zip(ammunition))
            stats.Add(new GroundStatView("Rounds", round.Name, (round.Beam is { } beam ? $"{Energy(beam.EnergyJ)} a pulse, {beam.SpotRadiusM * 2000:0.#} mm spot"
                : $"{Shot(round)} at {round.MuzzleSpeedMs:0} m/s, {Energy(round.Pellets * round.MassKg * round.MuzzleSpeedMs * round.MuzzleSpeedMs / 2)}")
                + (round.Burst is { BlastKg: > 0 } burst ? $", bursts like {Weight(burst.BlastKg)} of TNT" : round.Burst != null ? ", bursts" : round.Smoke > 0 ? ", smoke" : "") + $"; {load.Rounds} weigh {Weight(load.MassKg)}"));
        return new Kit(part, rounds, ammunition, stats, problem);
    }

    static string Shot(GroundRoundBlueprint round) => (round.Pellets > 1 ? $"{round.Pellets} pellets of " : "") + Weight(round.MassKg);
    static string Weight(double kg) => kg < 1 ? $"{kg * 1000:0.#} g" : kg < 1000 ? $"{kg:0.#} kg" : $"{kg / 1000:0.0} t";
    static string Energy(double joule) => joule < 1e5 ? $"{joule / 1000:0.0} kJ" : $"{joule / 1e6:0.0} MJ";

    /// <summary>
    /// What a weapon or engine is in the game, whatever its template would make of its values: a stock one has figures of its own. The same names for all, so
    /// that two can be set side by side.
    /// </summary>
    static List<GroundStatView> Facts(GroundComponentBlueprint part, IReadOnlyDictionary<string, GroundRoundBlueprint> rounds, IReadOnlyDictionary<string, GroundComponentBlueprint> components, ModDataStore data)
    {
        var facts = new List<GroundStatView>();
        void Add(string name, string value) => facts.Add(new GroundStatView("Facts", name, value));
        Add("Carried by", GroundPowerArmour.IsPartOf(part) ? "power armour" : GroundDesigner.ForSoldiers(part) ? "a soldier" : "a vehicle");
        Add("Weight", $"{part.MassKg:#,0.##} kg");
        if (part.Kind == GroundComponentKind.Engine)
        {
            Add("Full speed up to", part.HaulsKg > 0 ? $"{part.HaulsKg / 1000:0.#} t of vehicle" : "any weight");
            if (part.NeedsKw > 0)
                Add("Needs", $"a power supply of {part.NeedsKw:#,0} kW");
            else
                Add("Fuel", part.FuelKg > 0 ? $"{part.FuelKg:#,0} kg" : part.FuelKgPerKm > 0 ? "from a fuel tank" : "none");
            if (part.FuelKgPerKm > 0)
            {
                Add("Burns", $"{part.FuelKgPerKm:0.##} kg a km");
                if (part.FuelKg > 0)
                    Add("Range on full tanks", $"{part.FuelKg / part.FuelKgPerKm:#,0} km");
            }
            Add("Air", part.NeedsOxygenKPa > 0 ? $"needs {part.NeedsOxygenKPa:0.#} kPa of oxygen" : "needs none");
        }
        else
        {
            if (part.AirToAirRangeM > 0 || part.AirRangeM > 0)
            {
                Add("At aircraft", part.AirToAirRangeM > 0 ? $"from an aircraft, to {part.AirToAirRangeM:#,0} m" : $"to {part.AirRangeM:#,0} m");
                Add("Rounds at each aircraft", part.AirRounds.ToString() + (part.AirHitChance > 0 ? $", {100 * part.AirHitChance:0} % of them hit" : ""));
                Add("Drives attackers off", $"{100 * part.AirDeterrence:0} % of the time");
            }
            if (part.RangeM > 0)
                Add("Aimed rate of fire", $"{part.RoundsPerBeat / data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!.BeatMinutes:0.##} a minute");
            if (part.RangeM > 0)
                Add("Range", part.Indirect && part.DirectRangeM <= 0 ? $"{part.RangeM:#,0} m, some {part.ScatterM:0} m off" : part.Indirect ? $"{part.MinRangeM:#,0} to {part.RangeM:#,0} m over hills, {part.DirectRangeM:#,0} m straight" : $"{part.RangeM:#,0} m");
            if (part.SpreadMrad > 0)
                Add("Spread", $"{part.SpreadMrad:0.0} mrad" + (part.MovingSpreadMrad > 0 ? $", {part.MovingSpreadMrad:0.0} on the move" : ""));
            if (!part.Indirect && part.RangeM > 0 && rounds.TryGetValue(part.Round, out var first))
            {
                // By the rule of battles, for a man of ordinary size who has gone to ground.
                var clash = data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
                double area = clash.SpotAreaM2 * clash.StillPersonExposure;
                Add("Hits a still soldier", string.Join("\n", new[] { 100, 300, 600, part.RangeM }.Where(m => m <= part.RangeM).Distinct()
                    .Select(m => $"{100 * ClashState.HitChance(area, part, first, m, true, false, clash) * first.Pellets / ClashState.PelletsOn(first, area, m):0.0##} % of rounds at {m:0} m")));
            }
            var fight = data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
            if (part.RangeM > 0 && (!part.Indirect || part.DirectRangeM > 0) && fight.FireReveal is { } reveal)
            {
                double reach = part.Indirect ? part.DirectRangeM : part.RangeM, mm = GroundFireReveal.CalibreMm(part, part.AlsoFires.Prepend(part.Round).Where(rounds.ContainsKey).Select(id => rounds[id]), reveal);
                Add("Gives its shooters away", string.Join("\n", new[] { 100, 300, 600, 1000, reach }.Where(m => m <= reach).Distinct()
                    .Select(m => $"{100 * GroundFireReveal.Chance(mm, part.FireSeenShare, m, reveal):0} % in {fight.BeatMinutes:0} minutes of fire at {m:0} m")));
            }
            if (part.RangeM > 0)
                Add("Suppression", $"{part.SuppressionPerRound:0.##} a round");
            Add("Rounds", string.Join("\n", part.AlsoFires.Prepend(part.Round).Where(rounds.ContainsKey).Select(id => rounds[id]).Select(r => r.Beam is { } beam
                ? $"{r.Name}: {Energy(beam.EnergyJ)}, {beam.SpotRadiusM * 2000:0.#} mm spot" : $"{r.Name}: {Shot(r)} at {r.MuzzleSpeedMs:0} m/s")));
            var bursts = part.AlsoFires.Prepend(part.Round).Where(rounds.ContainsKey).Select(id => rounds[id])
                .Select(r => (r.Name, Burst: RoundDamage.BurstOf(part, r, data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!))).Where(r => r.Burst != null).ToList();
            if (bursts.Count > 0)
                Add("Radius in the open", string.Join("\n", bursts.Select(r => $"{r.Name}: {GroundBurstView.Metres(r.Burst!.OpenM)} (blast {GroundBurstView.Metres(r.Burst.BlastM)}, fragments {GroundBurstView.Metres(r.Burst.FragmentsM)})")));
            var load = part.StandardLoad.Where(components.ContainsKey).Select(id => components[id]).ToList();
            Add("Ammunition it comes with", $"{load.Sum(l => l.Rounds):#,0} rounds, {Weight(load.Sum(l => l.MassKg))}");
        }
        if (part.HitPoints > 0)
            Add("Hit points", $"{part.HitPoints:0.#}");
        if (part.SizeM.Any(m => m > 0))
            Add("Size", string.Join(" x ", part.SizeM.Select(m => $"{m:0.##}")) + " m");
        return facts;
    }

    /// <summary>The <see cref="Facts(GroundComponentBlueprint, IReadOnlyDictionary{string, GroundRoundBlueprint}, IReadOnlyDictionary{string, GroundComponentBlueprint}, ModDataStore)"/>
    /// of a weapon or engine of the game; none for what has no template.</summary>
    internal static List<GroundStatView> Facts(GroundComponentBlueprint part, ModDataStore data) => part.Template == "" ? new() : Facts(part, data.GroundRounds, data.GroundComponents, data);

    /// <summary>What was set for a property, brought to what it can be.</summary>
    internal static double ValueOf(GroundKitPropertyBlueprint property, IReadOnlyDictionary<string, double>? values)
    {
        if (values == null || !values.TryGetValue(property.Id, out double value) || !double.IsFinite(value))
            value = property.Default;
        return property.Toggle ? value != 0 ? 1 : 0
            : property.Options.Count > 0 ? Math.Clamp(Math.Round(value), 0, property.Options.Count - 1)
            : Math.Clamp(value, property.Min, property.Max);
    }

    /// <summary>The properties that a weapon with these values cannot have (<see cref="GroundKitPropertyBlueprint.When"/>).</summary>
    static List<GroundKitPropertyBlueprint> HiddenOf(GroundKitTemplateBlueprint template, IReadOnlyDictionary<string, double>? set)
    {
        var formulas = new Formulas(template, template.Properties.ToDictionary(p => p.Id, p => ValueOf(p, set)), template.Name);
        return template.Properties.Where(p => !formulas.Holds(p.When)).ToList();
    }

    /// <summary>What counts of what was set for a weapon: every property, and those that it cannot have as they come.</summary>
    static Dictionary<string, double> ValuesOf(GroundKitTemplateBlueprint template, IReadOnlyDictionary<string, double>? set)
    {
        var hidden = HiddenOf(template, set);
        return template.Properties.ToDictionary(p => p.Id, p => ValueOf(p, hidden.Contains(p) ? null : set));
    }

    /// <summary>What the player is told about a weapon or engine.</summary>
    internal static GroundKitStats Stats(Game game, int factionId, GroundKitSpec spec)
    {
        var data = game.StartingGameData;
        if (!data.GroundKitTemplates.TryGetValue(spec.Template, out var template) || template.Kind == GroundKitTemplateBlueprint.FittingKind)
            return GroundKitStats.None($"There is no template '{spec.Template}' in the game data.");
        try
        {
            var kit = Make(template, spec, "draft", factionId);
            var goods = ArmyRaising.GoodsOf(kit.Part, data.GroundCombatRules[CoreIds.GroundCombatRules].Raising);
            var lacks = GroundTech.LacksOf(template, p => kit.Part.TemplateValues[p.Id], game, factionId).ToList();
            string problem = lacks.FirstOrDefault(l => !l.InSight) is { } hidden ? hidden.Reason + "." : kit.Problem;
            return new GroundKitStats(problem, GroundDesigner.ForSoldiers(kit.Part), kit.Part.MassKg, kit.Stats, goods)
            {
                DamageTargets = RoundDamage.Targets(game.GroundCombat.Runner),
                Damage = game.GroundCombat.RoundDamage.Of(factionId, kit.Part, kit.Rounds),
                SizeM = kit.Part.SizeM,
                Hidden = HiddenOf(template, spec.Values).Select(p => p.Id).ToList(),
                NeedsResearch = lacks.Count > 0 ? lacks[0].Reason + "." : "",
                Facts = Facts(kit.Part, kit.Rounds.ToDictionary(r => r.UniqueID), kit.Ammunition.ToDictionary(a => a.UniqueID), data),
            };
        }
        catch (ArgumentException e)
        {
            return GroundKitStats.None(e.Message);
        }
    }

    /// <summary>Whether a round or a component belongs to a weapon.</summary>
    static bool IsOf(string id, string weapon) => id.StartsWith(weapon + "-", StringComparison.Ordinal);

    /// <summary>The weapon or engine of a faction's own that has a name, or null.</summary>
    internal static GroundComponentBlueprint? Named(string name, int factionId, ModDataStore data)
        => data.GroundComponents.Values.FirstOrDefault(c => !c.Deleted && c.OwnerFactionId == factionId && c.Template != "" && string.Equals(c.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The names of a weapon's ammunition, by what their ids have after the weapon's.</summary>
    internal static Dictionary<string, string> AmmunitionNames(string weapon, ModDataStore data)
        => data.GroundComponents.Values.Where(c => IsOf(c.UniqueID, weapon)).ToDictionary(c => c.UniqueID[weapon.Length..], c => c.Name);

    /// <summary>
    /// Saves a weapon with its rounds and ammunition, or an engine, for a faction. Its id; null, with what is wrong, when it cannot be.
    /// Under the name of one of the faction's own it takes the place of that. While no unit in the game has the old one, that is under its id, and the unit designs with it
    /// get the new one (<see cref="GroundDesigner.WithChangedPart"/>). Else it gets an id of its own, and the old one is deleted (<see cref="Delete"/>): the designs with that keep it.
    /// </summary>
    internal static string? Save(Game game, int factionId, GroundKitSpec spec, out string problem)
    {
        var data = game.StartingGameData;
        if (!data.GroundKitTemplates.TryGetValue(spec.Template, out var template) || template.Kind == GroundKitTemplateBlueprint.FittingKind)
        {
            problem = $"There is no template '{spec.Template}' in the game data.";
            return null;
        }
        var old = Named(spec.Name, factionId, data);
        var having = old == null ? new() : data.GroundDesigns.Values.Where(d => d.Components.Any(c => c == old.UniqueID || IsOf(c, old.UniqueID))).ToList();
        bool inPlace = old != null && (having.Count == 0 || new GroundDesignUse(game) is var use && !having.Any(use.Has));
        int n = 1;
        while (data.GroundComponents.ContainsKey($"kit-{factionId}-{n}"))
            n++;
        Kit kit;
        try
        {
            kit = Make(template, spec, inPlace ? old!.UniqueID : $"kit-{factionId}-{n}", factionId);
        }
        catch (ArgumentException e)
        {
            problem = e.Message;
            return null;
        }
        string name = kit.Part.Name;
        problem = name.Length is 0 or > 60 ? "It needs a name of up to 60 letters."
            : data.GroundComponents.Values.Any(c => !c.Deleted && c.OwnerFactionId == null && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                ? $"There is stock ground kit named {name} already, and it cannot be changed. Give this one another name."
            // Ammunition of another weapon.
            : data.GroundComponents.Values.Any(c => !c.Deleted && c.OwnerFactionId == factionId && c.Template == "" && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase) && (old == null || !IsOf(c.UniqueID, old.UniqueID)))
                ? $"There is ground kit named {name} already. Give this one another name."
                : GroundTech.LacksOf(template, p => kit.Part.TemplateValues[p.Id], game, factionId).FirstOrDefault(l => !l.InSight) is { } hidden ? hidden.Reason + "." : kit.Problem;
        if (problem != "")
            return null;
        // As they are while the old one is in the game data.
        var fit = inPlace ? having.Where(d => GroundDesigner.Problem(d, 1, data) == null).ToHashSet() : new();
        if (old != null && !inPlace)
            Delete(game, factionId, old.UniqueID);
        // New dictionaries, since a clash may be reading the old ones. What the old one had beside the new one's rounds goes with it.
        var rounds = data.GroundRounds.Where(r => !inPlace || !IsOf(r.Key, old!.UniqueID)).ToDictionary(r => r.Key, r => r.Value);
        foreach (var round in kit.Rounds)
            rounds[round.UniqueID] = round;
        var components = data.GroundComponents.Where(c => !inPlace || !IsOf(c.Key, old!.UniqueID)).ToDictionary(c => c.Key, c => c.Value);
        foreach (var component in kit.Ammunition.Prepend(kit.Part))
            components[component.UniqueID] = component;
        data.GroundRounds = rounds;
        data.GroundComponents = components;
        if (inPlace)
        {
            var designs = new Dictionary<string, GroundDesignBlueprint>(data.GroundDesigns);
            foreach (var design in having)
                designs[design.UniqueID] = GroundDesigner.WithChangedPart(design, kit.Part.UniqueID, fit.Contains(design), data);
            data.GroundDesigns = designs;
            game.GroundCombat.ForgetRunner();
        }
        return kit.Part.UniqueID;
    }

    /// <summary>Marks a weapon, with its ammunition, or an engine of a faction's own obsolete, or takes it back into use. Unit designs that have it are raised as before. Null, or why it cannot be.</summary>
    internal static string? SetObsolete(Game game, int factionId, string id, bool obsolete)
    {
        var data = game.StartingGameData;
        if (!data.GroundComponents.TryGetValue(id, out var part) || part.OwnerFactionId != factionId || part.Template == "" || part.Deleted)
            return "You have no such ground kit.";
        part.Obsolete = obsolete;
        foreach (var load in data.GroundComponents.Values.Where(c => c.OwnerFactionId == factionId && IsOf(c.UniqueID, id)))
            load.Obsolete = obsolete;
        return null;
    }

    /// <summary>
    /// Deletes a weapon, with its ammunition, or an engine of a faction's own. It is only taken off the lists: unit designs and battles go on
    /// naming it. Null, or why it cannot be.
    /// </summary>
    internal static string? Delete(Game game, int factionId, string id)
    {
        var data = game.StartingGameData;
        // Ammunition has no template: it goes with its weapon.
        if (!data.GroundComponents.TryGetValue(id, out var part) || part.OwnerFactionId != factionId || part.Template == "" || part.Deleted)
            return "You have no such ground kit.";
        part.Deleted = true;
        foreach (var load in data.GroundComponents.Values.Where(c => c.OwnerFactionId == factionId && IsOf(c.UniqueID, id)))
            load.Deleted = true;
        return null;
    }

    internal static GroundKitTemplateView ViewOf(GroundKitTemplateBlueprint t, Game game, int factionId) => new(t.UniqueID, t.Name, t.Kind, t.Description,
        t.Properties.Select(p => new GroundKitPropertyView(p.Id, p.Name, p.Description, p.Unit, p.Min, p.Max, p.Step, p.Default, p.Log, p.Toggle, p.Options)
            { Each = p.Each, Locks = GroundTech.LocksOf(p, game, factionId).Select(l => new GroundKitLockView(l.Gate.Over, l.Gate.Option, l.Lack.Reason) { InSight = l.Lack.InSight }).ToList() }).ToList(),
        t.Presets.Select(p => new GroundKitPresetView(p.Name, p.Values)).ToList()) { Most = t.Pair?.Most ?? t.Most, InSets = GroundFittings.IsInSets(t), CountName = t.CountName, CountText = t.CountText, Locked = GroundTech.LackOf(t, game, factionId)?.Reason ?? "", OutOfSight = GroundTech.LackOf(t, game, factionId) is { InSight: false } };

    /// <summary>
    /// A save gets the templates that its mods have now and it does not, and its stock weapons and engines the template and values that they have now, so that
    /// they open in the designer. Those it has stay as they are, and so do all figures of its stock kit. Only a fitting that can do more now is the new one: a rotor that has a number
    /// of blades, a crew of which each has a posture, fuel tanks of which each has a size, and tracks that come in sets; and one that had settings that there are no more, as tracks had for their return rollers and sprocket. A design that has one of these for each road wheel gets one set with as many, so that it keeps its length.
    /// The stock crew and benches get the room that people take now, and the designs that it has keep them as they were.
    /// The engines of its ground vehicles had their fuel tanks and power supplies in them once: those become parts of their own (<see cref="GroundTankSplit"/>).
    /// Fuel tanks were set by the kilogram for a time, and are by their size now (<see cref="GroundTankShape"/>).
    /// Light tracks were a part of their own, and are tracks that are set lighter now (<see cref="GroundTrackMerge"/>).
    /// The scope and support of a gun that no soldier can carry are not shown there either, a gunner's sight can be had, and the error about where people are shrinks with the distance as it does now
    /// (<see cref="GroundClashRulesBlueprint.PersonPlaceErrorFullAtM"/>). Fire gives its shooters away there too (<see cref="GroundClashRulesBlueprint.FireReveal"/>), and new guns can have a suppressor.
    /// An army costs what it does now (<see cref="ArmyRaising.AfterLoad"/>).
    /// Hunger brings nobody below the floor that it has now (<see cref="GroundRations.AfterLoad"/>). All other rules of a fight stay as they are.
    /// It also gets the ration pack and box, the spice processor, the stock engines, propellers, exhausts, running gear and lifts that came later, and an aircraft with a jet its exhaust, which changes nothing of what it does.
    /// </summary>
    /// <param name="current">Null when no mod of it could be read.</param>
    internal static void AfterLoad(Game game, TechUnlockRecheck.CurrentTechs? current)
    {
        var data = game.StartingGameData;
        if (data == null || current == null || data.GroundCombatRules.Count == 0)
            return;
        if (data.GroundCombatRules.GetValueOrDefault(CoreIds.GroundCombatRules)?.Clash is { PersonPlaceErrorFullAtM: 0 } clash && current.Data.GroundCombatRules.GetValueOrDefault(CoreIds.GroundCombatRules)?.Clash is { } newer)
            (clash.PersonPlaceErrorFullAtM, clash.PersonPlaceErrorLeastM) = (newer.PersonPlaceErrorFullAtM, newer.PersonPlaceErrorLeastM);
        if (data.GroundCombatRules.GetValueOrDefault(CoreIds.GroundCombatRules)?.Clash is { FireReveal: null } unseen)
            unseen.FireReveal = current.Data.GroundCombatRules.GetValueOrDefault(CoreIds.GroundCombatRules)?.Clash?.FireReveal;
        GroundRations.AfterLoad(game, current.Data.GroundCombatRules.GetValueOrDefault(CoreIds.GroundCombatRules)?.Battle);
        bool inSets = true;
        foreach (var (id, template) in current.Data.GroundKitTemplates)
        {
            foreach (var property in template.Properties.Where(p => p.When != ""))
                if (data.GroundKitTemplates.GetValueOrDefault(id)?.Properties.FirstOrDefault(p => p.Id == property.Id) is { When: "" } shown)
                    shown.When = property.When;
            // Weapons made from now on can have what they could not before. Those there are keep their figures.
            if (template.Kind is not (GroundKitTemplateBlueprint.FittingKind or GroundKitTemplateBlueprint.EngineKind) && data.GroundKitTemplates.GetValueOrDefault(id) is { } weapon && template.Properties.Any(p => weapon.Properties.All(h => h.Id != p.Id)))
                data.GroundKitTemplates[id] = template;
            if (data.GroundKitTemplates.TryAdd(id, template) || template.Kind != GroundKitTemplateBlueprint.FittingKind || data.GroundKitTemplates[id] is not { Kind: GroundKitTemplateBlueprint.FittingKind } had)
                continue;
            if (template.Properties.All(p => had.Properties.Any(h => h.Id == p.Id && h.Each == p.Each)) && had.Properties.Count == template.Properties.Count && template.CountName == had.CountName)
                continue;
            inSets &= !GroundFittings.IsInSets(template) || GroundFittings.IsInSets(had);
            data.GroundKitTemplates[id] = template;
        }
        if (!inSets)
            foreach (var design in data.GroundDesigns.Values.Where(d => d.Fittings != null))
                (design.Components, design.Fittings) = GroundFittings.InSets(design.Components, design.Fittings!, 0, data);
        foreach (var (id, now) in current.Data.GroundComponents)
        {
            if (now.OwnerFactionId == null && (GroundGunMounts.IsSight(now) || now.RationsKg > 0 || now.ProcessKgPerDay > 0))
                data.GroundComponents.TryAdd(id, now);
            if (now is { OwnerFactionId: null, Superseded: false, Kind: GroundComponentKind.Engine or GroundComponentKind.Propulsion or GroundComponentKind.RunningGear or GroundComponentKind.Lift
                or GroundComponentKind.FuelTank or GroundComponentKind.PowerSupply } && GroundFittings.TemplateOf(now, data) != null)
                data.GroundComponents.TryAdd(id, now);
            if (now.Superseded && data.GroundComponents.TryGetValue(id, out var older) && older.OwnerFactionId == null)
                older.Superseded = true;
            if ((now.Kind == GroundComponentKind.Crew || now.Seats > 0) && data.GroundComponents.TryGetValue(id, out var people) && people.OwnerFactionId == null && people.Kind == now.Kind && !people.SizeM.SequenceEqual(now.SizeM))
            {
                foreach (var design in data.GroundDesigns.Values.Where(d => d.Components.Contains(id)))
                    (design.SizesBefore ??= new()).TryAdd(id, people.SizeM);
                people.SizeM = now.SizeM;
            }
            // Its designs from before there were fittings go on as they were (GroundDesignBlueprint.Fittings).
            if (now.Fitting != "" && data.GroundKitTemplates.ContainsKey(now.Fitting) && data.GroundComponents.TryGetValue(id, out var old)
                && old is { OwnerFactionId: null, Fitting: "" } && old.Kind == now.Kind)
                (old.Fitting, old.Wheels, old.WheelM, old.WheelWideM, old.BladeM) = (now.Fitting, now.Wheels, now.WheelM, now.WheelWideM, now.BladeM);
            if (now.Blades > 0 && data.GroundComponents.TryGetValue(id, out var rotor) && rotor is { OwnerFactionId: null, Blades: 0 } && rotor.Kind == now.Kind)
                rotor.Blades = now.Blades;
            if (now.Techs.Count > 0 && data.GroundComponents.TryGetValue(id, out var known) && known is { OwnerFactionId: null, Techs.Count: 0 } && known.Kind == now.Kind)
                known.Techs = now.Techs;
            if (now.Template != "" && data.GroundKitTemplates.ContainsKey(now.Template) && data.GroundComponents.TryGetValue(id, out var saved)
                && saved is { OwnerFactionId: null, Template: "" } && saved.Kind == now.Kind)
                (saved.Template, saved.TemplateValues) = (now.Template, new(now.TemplateValues));
        }
        ArmyRaising.AfterLoad(game, current.Data.GroundCombatRules.GetValueOrDefault(CoreIds.GroundCombatRules)?.Raising);
        GroundTankSplit.AfterLoad(data, current.Data);
        GroundTankShape.AfterLoad(data);
        GroundTrackMerge.AfterLoad(data, current.Data);
        foreach (var design in data.GroundDesigns.Values)
            design.Components = GroundPropulsion.WithExhausts(design.Components, data);
    }

    /// <summary>The formulas of a template with what a player has set.</summary>
    internal sealed class Formulas
    {
        readonly GroundKitTemplateBlueprint _template;
        readonly Dictionary<string, double> _values;
        readonly HashSet<string> _open = new();
        readonly string _name;

        public Formulas(GroundKitTemplateBlueprint template, IReadOnlyDictionary<string, double> properties, string name)
        {
            _template = template;
            _values = new(properties);
            _name = name;
        }

        public bool Holds(string when) => when == "" || Evaluate(when) != 0;

        public double Evaluate(string formula)
        {
            var expression = new Expression(formula);
            expression.EvaluateParameter += (name, args) => args.Result = Value(name);
            // NCalc's own would turn the second into the type of the first.
            expression.EvaluateFunction += (name, args) =>
            {
                if (name is "Min" or "Max")
                {
                    var of = args.Parameters.Select(p => Convert.ToDouble(p.Evaluate(), CultureInfo.InvariantCulture));
                    args.Result = name == "Min" ? of.Min() : of.Max();
                }
            };
            try
            {
                return Convert.ToDouble(expression.Evaluate(), CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is not ArgumentException { Source: Source })
            {
                throw Wrong($"cannot work out '{formula}': {e.Message}");
            }
        }

        double Value(string name)
        {
            if (_values.TryGetValue(name, out double value))
                return value;
            if (!_template.Formulas.TryGetValue(name, out var formula))
                throw Wrong($"has nothing called '{name}'");
            if (!_open.Add(name))
                throw Wrong($"needs '{name}' to work out '{name}'");
            return _values[name] = Evaluate(formula);
        }

        const string Source = nameof(GroundKitDesigner);

        /// <summary>Passes through the formulas it was met in as it is.</summary>
        ArgumentException Wrong(string what) => new($"The template {_template.UniqueID} {what}.") { Source = Source };

        public string Text(string text) => Regex.Replace(text, @"\{(\w+)(?::([^}]*))?\}",
            m => m.Groups[1].Value == "Name" ? _name : Value(m.Groups[1].Value).ToString(m.Groups[2].Value, CultureInfo.InvariantCulture));

        public T Fill<T>(JObject payload) where T : Blueprint => Fill((JToken)payload).ToObject<T>()!;

        public JToken Filled(JObject payload) => Fill((JToken)payload);

        JToken Fill(JToken token) => token switch
        {
            JObject o => new JObject(o.Properties().Select(p => new JProperty(p.Name, Fill(p.Value)))),
            JArray a => new JArray(a.Select(Fill)),
            { Type: JTokenType.String } when (string)token! is var text => !text.StartsWith('=') ? new JValue(Text(text)) : Number(Evaluate(text[1..])),
            _ => token.DeepClone(),
        };

        /// <summary>Whole numbers as such, for counts and switches.</summary>
        static JValue Number(double value) => double.IsFinite(value) && value == Math.Round(value) && Math.Abs(value) < int.MaxValue ? new JValue((int)value) : new JValue(value);
    }
}
