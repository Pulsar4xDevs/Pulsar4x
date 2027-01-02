using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// What research does for ground components that nobody designs: a medical kit, field glasses, a crew (<see cref="GroundComponentBlueprint.Techs"/>).
/// Never for their weight, size or strength, so the hull of a unit and the duel tables stay as they are. A group has the techs with it that its
/// faction had when it went into the fight (<see cref="GroupState.Techs"/>): a fight does not change when research is finished elsewhere.
/// </summary>
internal static class GroundTech
{
    /// <summary>A figure that a tech can improve.</summary>
    /// <param name="Improve">A component's figure, so many times better. Changes the component.</param>
    /// <param name="Text">The figure as the player reads it.</param>
    sealed record Figure(Action<GroundComponentBlueprint, double> Improve, Func<GroundComponentBlueprint, string> Text);

    static readonly Dictionary<string, Figure> _figures = new()
    {
        [nameof(GroundComponentBlueprint.MedicalCare)] = new((c, by) => c.MedicalCare *= by, c => $"looks after {c.MedicalCare:0.##} people"),
        [nameof(GroundComponentBlueprint.RepairSkill)] = new((c, by) => c.RepairSkill *= by, c => $"looks after {c.RepairSkill:0.##} vehicles"),
        // What it adds to plain eyes.
        [nameof(GroundComponentBlueprint.SpotsShare)] = new((c, by) => (c.SpotsShare, c.AirSpotsShare) = (1 + (c.SpotsShare - 1) * by, c.AirSpotsShare > 1 ? 1 + (c.AirSpotsShare - 1) * by : c.AirSpotsShare),
            c => $"spots {100 * (c.SpotsShare - 1):0.#} % further than plain eyes"),
        [nameof(GroundComponentBlueprint.SelfSmokeShare)] = new((c, by) => c.SelfSmokeShare *= by, c => $"lays smoke {100 * c.SelfSmokeShare:0} % as thick"),
        [nameof(GroundComponentBlueprint.CrewSkill)] = new((c, by) => c.CrewSkill *= by, c => $"fires {100 * c.CrewSkill:0} % as many aimed rounds"),
        [nameof(GroundComponentBlueprint.Charge)] = new((c, by) => c.Charge = c.Charge == null ? null : new GroundChargeBlueprint { Count = c.Charge.Count, TntKg = c.Charge.TntKg * by }, c => $"charges worth {c.Charge?.TntKg ?? 0:0.##} kg of TNT"),
        [nameof(GroundComponentBlueprint.RangeM)] = new(
            (c, by) =>
            {
                if (c.RangeM > 0) c.RangeM *= by;
                if (c.DirectRangeM > 0) c.DirectRangeM *= by;
                if (c.AirRangeM > 0) c.AirRangeM *= by;
                if (c.AirToAirRangeM > 0) c.AirToAirRangeM *= by;
            },
            c => c.AirToAirRangeM > 0 ? $"reaches aircraft to {c.AirToAirRangeM:#,0} m"
                : c.AirRangeM > 0 && c.RangeM <= 0 ? $"reaches aircraft to {c.AirRangeM:#,0} m"
                : $"reaches to {c.RangeM:#,0} m"),
    };

    /// <summary>What a tech can improve.</summary>
    public static IReadOnlyCollection<string> Figures => _figures.Keys;

    /// <summary>The levels that a faction has of the techs that do something for a ground component; null for none.</summary>
    public static IReadOnlyDictionary<string, int>? LevelsOf(Game game, int factionId)
    {
        if (!game.Factions.TryGetValue(factionId, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return null;
        var levels = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (string tech in game.StartingGameData.GroundComponents.Values.SelectMany(c => c.Techs).Select(t => t.Tech).Distinct())
            if (info.Data.Techs.TryGetValue(tech, out var known) && known.Level > 0)
                levels[tech] = known.Level;
        return levels.Count > 0 ? levels : null;
    }

    /// <summary>Research that a faction has not done yet.</summary>
    /// <param name="Reason">"Requires Heavy Ordnance (level 2)", with the setting that asks for it when there is one.</param>
    /// <param name="InSight">The tech is in the faction's research list. What waits for it can be designed with, and not built yet. What waits for any other tech is not shown at all.</param>
    internal sealed record Lack(string Reason, bool InSight)
    {
        /// <summary>Only for what is set on it now (<see cref="GroundKitTemplateBlueprint.Limits"/>): it can be set to less, and is on the lists.</summary>
        public bool CanBeLess { get; init; }
    }

    /// <summary>The tech that a faction does not know well enough yet, or null. The Space Master can build anything.</summary>
    static Lack? Requires(string tech, int level, Game game, int factionId)
    {
        if (tech == "" || !game.Factions.TryGetValue(factionId, out var faction) || factionId == game.GameMasterFaction.Id || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
            || info.Data.Techs.TryGetValue(tech, out var known) && known.Level >= level)
            return null;
        string name = info.Data.GetName(tech) is { Length: > 0 } found ? found : tech;
        return new Lack(level > 1 ? $"Requires {name} (level {level})" : $"Requires {name}", info.Data.IsResearchable(tech));
    }

    /// <summary>What a faction has to research before it can make anything from a template, or null.</summary>
    public static Lack? LackOf(GroundKitTemplateBlueprint template, Game game, int factionId) => Requires(template.NeedsTech, template.NeedsTechLevel, game, factionId);

    /// <summary>The values of a property that a faction cannot set yet, those that ask for most first, with the reason: "Calibre over 57 mm: Requires Heavy Ordnance (level 2)".</summary>
    public static IEnumerable<(GroundKitGateBlueprint Gate, Lack Lack)> LocksOf(GroundKitPropertyBlueprint property, Game game, int factionId)
    {
        foreach (var gate in property.Gates.OrderByDescending(g => g.Over))
        {
            if (Requires(gate.NeedsTech, gate.NeedsTechLevel, game, factionId) is not { } lack)
                continue;
            string value = gate.Option is { } option ? $"{property.Name} {property.Options.ElementAtOrDefault(option)}"
                : property.Toggle ? property.Name
                : FormattableString.Invariant($"{property.Name} over {gate.Over:0.##} {property.Unit}").TrimEnd();
            yield return (gate, lack with { Reason = $"{value}: {lack.Reason}" });
        }
    }

    /// <summary>All that a faction has to research before it can make something from a template with these values.</summary>
    public static IEnumerable<Lack> LacksOf(GroundKitTemplateBlueprint template, Func<GroundKitPropertyBlueprint, double> valueOf, Game game, int factionId)
        => new[] { LackOf(template, game, factionId) }.OfType<Lack>()
            .Concat(template.Properties.SelectMany(p => LocksOf(p, game, factionId).Where(l => l.Gate.AppliesTo(valueOf(p)))).Select(l => l.Lack));

    /// <summary>All that a faction has to research before it can build a component on a design, adjusted like this.</summary>
    /// <param name="fitted">What is set on the unit (<see cref="GroundDesignBlueprint.Fittings"/>); null for as it comes.</param>
    /// <param name="count">How many there are of it: each can have settings of its own.</param>
    public static IEnumerable<Lack> LacksOf(GroundComponentBlueprint part, IReadOnlyDictionary<string, double>? fitted, Game game, int factionId, int count = 1)
    {
        if (Requires(part.NeedsTech, part.NeedsTechLevel, game, factionId) is { } itself)
            yield return itself;
        var data = game.StartingGameData;
        var fitting = GroundFittings.TemplateOf(part, data);
        // An engine is adjusted by the template that it was made from: then the values on the unit are what counts.
        if (data.GroundKitTemplates.TryGetValue(part.Template, out var madeFrom) && madeFrom != fitting)
            foreach (var making in LacksOf(madeFrom, p => GroundKitDesigner.ValueOf(p, part.TemplateValues), game, factionId))
                yield return making;
        if (fitting != null)
            foreach (var values in GroundFittings.ValuesOfEach(fitting, fitted, count))
            {
                foreach (var set in LacksOf(fitting, p => GroundFittings.ValueOf(part, p, values), game, factionId))
                    yield return set;
                foreach (var limit in fitting.Limits)
                    if (limit.AppliesTo(GroundFittings.FigureOf(part, fitting, values, limit.Formula)) && Requires(limit.NeedsTech, limit.NeedsTechLevel, game, factionId) is { } lack)
                        yield return lack with { Reason = FormattableString.Invariant($"{limit.Name} over {limit.Over:#,0.##} {limit.Unit}: {lack.Reason}"), CanBeLess = true };
            }
    }

    /// <summary>The first thing a faction has to research before it can build a component on a design, adjusted like this, in words; null when it can already.</summary>
    public static string? Lacks(GroundComponentBlueprint part, IReadOnlyDictionary<string, double>? fitted, Game game, int factionId) => LacksOf(part, fitted, game, factionId).FirstOrDefault()?.Reason;

    /// <summary>What a faction has to research before it can make a hull of a material, or null.</summary>
    public static Lack? LackForHull(string material, Game game, int factionId)
        => Requires(game.GroundCombat.Rules.CustomHull.MaterialTechs.GetValueOrDefault(material, ""), 1, game, factionId);

    /// <summary>
    /// The components of the game data that wait for a tech which the faction cannot see yet: no list shows them. So it is with ammunition when every gun that fires it is one of them.
    /// </summary>
    internal static HashSet<string> OutOfSight(Game game, int factionId)
    {
        var stock = game.StartingGameData.GroundComponents.Values.Where(c => c.OwnerFactionId == null).ToList();
        var hidden = stock.Where(c => LacksOf(c, null, game, factionId).Any(l => !l.InSight && !l.CanBeLess)).Select(c => c.UniqueID).ToHashSet();
        var guns = stock.Where(c => c.Kind == GroundComponentKind.Gun).ToList();
        HashSet<string> FiredBy(IEnumerable<GroundComponentBlueprint> some) => some.SelectMany(g => g.AlsoFires.Prepend(g.Round)).ToHashSet();
        HashSet<string> fired = FiredBy(guns), seen = FiredBy(guns.Where(g => !hidden.Contains(g.UniqueID)));
        hidden.UnionWith(stock.Where(c => c.Kind == GroundComponentKind.Ammunition && fired.Contains(c.Round) && !seen.Contains(c.Round)).Select(c => c.UniqueID));
        return hidden;
    }

    /// <summary>Every tech that the game data ask for before something can be built, with where they do.</summary>
    internal static IEnumerable<(Blueprint In, string Field, string Tech, int Level)> AllNeeds(ModDataStore data)
    {
        foreach (var part in data.GroundComponents.Values.Where(p => p.NeedsTech != ""))
            yield return (part, nameof(part.NeedsTech), part.NeedsTech, part.NeedsTechLevel);
        foreach (var template in data.GroundKitTemplates.Values)
        {
            if (template.NeedsTech != "")
                yield return (template, nameof(template.NeedsTech), template.NeedsTech, template.NeedsTechLevel);
            foreach (var property in template.Properties)
                foreach (var gate in property.Gates)
                    yield return (template, $"{property.Id}.{nameof(gate.NeedsTech)}", gate.NeedsTech, gate.NeedsTechLevel);
            foreach (var limit in template.Limits)
                yield return (template, $"{limit.Formula}.{nameof(limit.NeedsTech)}", limit.NeedsTech, limit.NeedsTechLevel);
        }
        foreach (var rules in data.GroundCombatRules.Values)
            foreach (var (material, tech) in rules.CustomHull.MaterialTechs)
                yield return (rules, $"{nameof(rules.CustomHull.MaterialTechs)}.{material}", tech, 1);
    }

    /// <summary>For a faction that starts with everything unlocked, each tech at its first level: those of which ground kit needs more are raised to that.</summary>
    internal static void LearnAll(FactionDataStore known, ModDataStore data)
    {
        foreach (var need in AllNeeds(data))
            while (known.Techs.TryGetValue(need.Tech, out var tech) && tech.Level < need.Level)
                known.IncrementTechLevel(need.Tech);
    }

    /// <summary>A group of a faction that goes into a fight, with what its faction knows.</summary>
    public static GroupState Equipped(this GroupState group, Game game, int factionId) => group with { Techs = LevelsOf(game, factionId) };

    /// <summary>A component with what these techs do for it; the very same when that is nothing.</summary>
    public static GroundComponentBlueprint With(this GroundComponentBlueprint part, IReadOnlyDictionary<string, int>? levels)
    {
        if (levels == null || part.Techs.All(t => levels.GetValueOrDefault(t.Tech) <= 0))
            return part;
        var better = part.Copy();
        foreach (var tech in part.Techs)
            if (_figures.TryGetValue(tech.Property, out var figure))
                figure.Improve(better, 1 + tech.PerLevel * levels.GetValueOrDefault(tech.Tech));
        return better;
    }

    /// <summary>For the player: each tech that does something for a component, what it does now and what the next level would do.</summary>
    public static IEnumerable<GroundStatView> Told(GroundComponentBlueprint part, IReadOnlyDictionary<string, int>? levels, ModDataStore data)
    {
        foreach (var tech in part.Techs)
        {
            if (!_figures.TryGetValue(tech.Property, out var figure) || !data.Techs.TryGetValue(tech.Tech, out var about))
                continue;
            int level = levels?.GetValueOrDefault(tech.Tech) ?? 0;
            string At(int l) => figure.Text(part.With(new Dictionary<string, int> { [tech.Tech] = l }));
            yield return new GroundStatView("Technology", $"{about.Name} {level}", $"{At(level)}" + (level > 0 ? $"; without it {At(0)}" : "") + (level < about.MaxLevel ? $". At level {level + 1}: {At(level + 1)}" : ". There is no more to learn"))
                { Tip = about.Description, Brief = $"{about.Name} {level}", Under = "Technology" };
        }
    }
}
