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

    /// <summary>The name of the tech that a faction has to research before it can put a component on a design, or null when it can already. The Space Master can put on anything.</summary>
    public static string? Lacks(GroundComponentBlueprint part, Game game, int factionId)
    {
        if (part.NeedsTech == "" || !game.Factions.TryGetValue(factionId, out var faction) || factionId == game.GameMasterFaction.Id || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
            || info.Data.Techs.TryGetValue(part.NeedsTech, out var known) && known.Level > 0)
            return null;
        return info.Data.GetName(part.NeedsTech) is { Length: > 0 } name ? name : part.NeedsTech;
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
                { Tip = about.Description };
        }
    }
}
