using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The groups that a faction puts together from unit designs, and the formations it puts together from groups and other formations
/// (<see cref="GroundFormationBlueprint"/>). Both are kept in the game's own copy of the mod data, like its designs, and can be changed at
/// any time: an army is made of what they hold when it is raised.
/// </summary>
public static class GroundFormations
{
    /// <summary>More of one thing than anybody can raise; counts stop here, so that they cannot overflow.</summary>
    const long Endless = 1_000_000;

    static bool Has(int? owner, int factionId) => (owner ?? factionId) == factionId;

    /// <summary>
    /// The groups that so many of some formations hold, with those of the formations in them. Null, with what is wrong, when one is unknown or
    /// holds itself.
    /// </summary>
    internal static Dictionary<string, long>? Expand(IReadOnlyDictionary<string, int> formations, ModDataStore data, out string problem)
    {
        var done = new Dictionary<string, Dictionary<string, long>>();
        var within = new List<string>();
        string wrong = "";
        Dictionary<string, long>? Of(string id)
        {
            if (done.TryGetValue(id, out var known))
                return known;
            if (!data.GroundFormations.TryGetValue(id, out var formation))
            {
                wrong = $"There is no formation '{id}' in the game data.";
                return null;
            }
            if (within.Contains(id))
            {
                wrong = $"{formation.Name} holds itself: " + string.Join(", in ", within.Skip(within.IndexOf(id)).Append(id).Reverse().Select(f => data.GroundFormations[f].Name)) + ".";
                return null;
            }
            within.Add(id);
            var all = Sum(formation.Groups.Select(g => (new Dictionary<string, long> { [g.Key] = 1 }, g.Value)), formation.Formations);
            within.RemoveAt(within.Count - 1);
            return all == null ? null : done[id] = all;
        }
        Dictionary<string, long>? Sum(IEnumerable<(Dictionary<string, long> Groups, int Count)> groups, IReadOnlyDictionary<string, int> parts)
        {
            var sum = new Dictionary<string, long>();
            foreach (var (some, count) in groups.Concat(parts.Select(p => (Of(p.Key)!, p.Value))))
            {
                if (some == null)
                    return null;
                foreach (var (group, number) in some)
                    sum[group] = Math.Min(Endless, sum.GetValueOrDefault(group) + number * count);
            }
            return sum;
        }
        var result = Sum(Array.Empty<(Dictionary<string, long>, int)>(), formations);
        problem = wrong;
        return result;
    }

    /// <summary>
    /// Tells the groups of a new army which formation each is in (<see cref="GroupState.Formation"/>): so many of some formations, whose groups are all among them, and the rest are in none.
    /// </summary>
    internal static List<GroupState> Arrange(IReadOnlyList<GroupState> groups, IReadOnlyDictionary<string, int> formations, ModDataStore data)
    {
        var arranged = groups.ToList();
        var free = groups.Select((g, i) => (g.GroupDesignId, i)).GroupBy(g => g.GroupDesignId, g => g.i).ToDictionary(g => g.Key, g => new Queue<int>(g));
        void Put(IReadOnlyDictionary<string, int> parts, string within)
        {
            int number = 0;
            foreach (var (id, count) in parts.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                // One without a group in it, however deep, is nothing.
                if (Expand(new Dictionary<string, int> { [id] = 1 }, data, out _) is not { } all || all.Values.Sum() == 0)
                    continue;
                for (int i = 0; i < count; i++)
                {
                    string formation = within + ++number;
                    foreach (var (group, many) in data.GroundFormations[id].Groups)
                        for (int n = 0; n < many && free.TryGetValue(group, out var those) && those.TryDequeue(out int at); n++)
                            arranged[at] = arranged[at] with { Formation = formation };
                    Put(data.GroundFormations[id].Formations, formation + ".");
                }
            }
        }
        Put(formations, "");
        return arranged;
    }

    static string? ProblemOfName(string id, string name, int factionId, IEnumerable<(string Id, string Name, int? Owner)> others)
        => name.Length is 0 or > 60 ? "It needs a name of up to 60 letters."
            : others.Any(o => o.Id != id && Has(o.Owner, factionId) && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)) ? $"There is one named {name} already. Give this one another name."
            : null;

    static string? ProblemOfGroup(GroundGroupSpec spec, ModDataStore data, int factionId)
    {
        if (spec.Members.Keys.Any(d => !data.GroundDesigns.TryGetValue(d, out var design) || !Has(design.OwnerFactionId, factionId)))
            return "The group has a unit that is not in the game data.";
        // One that the group has already may stay.
        var before = data.GroundGroups.GetValueOrDefault(spec.Id);
        if (spec.Members.Keys.FirstOrDefault(d => data.GroundDesigns[d].Deleted && before?.Members.ContainsKey(d) != true) is { } deleted)
            return $"{data.GroundDesigns[deleted].Name} was deleted, so it cannot be put in a group.";
        if (spec.Members.Values.Any(n => n < 1))
            return "The group has less than one of a unit.";
        if (spec.Members.Count == 0)
            return "A group needs at least one unit.";
        if (data.GroundCombatRules[CoreIds.GroundCombatRules].Raising is not { } rules)
            return null;
        long Count(bool people) => spec.Members.Where(m => data.GroundDesigns[m.Key].Species != "" == people).Sum(m => (long)m.Value);
        return Count(true) > rules.MostPeopleInGroup ? $"A group has at most {rules.MostPeopleInGroup} soldiers."
            : Count(false) > rules.MostVehiclesInGroup ? $"A group has at most {rules.MostVehiclesInGroup} vehicles and guns." : null;
    }

    static string? ProblemOfFormation(GroundFormationSpec spec, ModDataStore data, int factionId)
    {
        if (spec.Groups.Keys.Any(g => !data.GroundGroups.TryGetValue(g, out var group) || !Has(group.OwnerFactionId, factionId)))
            return "The formation has a group that is not in the game data.";
        var before = data.GroundFormations.GetValueOrDefault(spec.Id);
        if (spec.Groups.Keys.FirstOrDefault(g => data.GroundGroups[g].Deleted && before?.Groups.ContainsKey(g) != true) is { } deleted)
            return $"{data.GroundGroups[deleted].Name} was deleted, so it cannot be put in a formation.";
        if (spec.Formations.Keys.Any(f => !data.GroundFormations.TryGetValue(f, out var formation) || !Has(formation.OwnerFactionId, factionId)))
            return "The formation has a formation that is not in the game data.";
        if (spec.Groups.Values.Concat(spec.Formations.Values).Any(n => n is < 1 or > 1000))
            return "A formation has from 1 to 1000 of each of its parts.";
        if (spec.Groups.Count + spec.Formations.Count == 0)
            return "A formation needs at least one group or formation.";
        // Nothing that holds this one may be in it.
        var seen = new HashSet<string>();
        bool Holds(string formation) => formation == spec.Id || seen.Add(formation) && data.GroundFormations.TryGetValue(formation, out var its) && its.Formations.Keys.Any(Holds);
        if (spec.Id != "" && spec.Formations.Keys.FirstOrDefault(Holds) is { } around)
            return around == spec.Id ? "A formation cannot hold itself." : $"{data.GroundFormations[around].Name} holds {data.GroundFormations[spec.Id].Name} already, so it cannot be in it.";
        return null;
    }

    static string NewId(string kind, int factionId, Func<string, bool> taken) => Enumerable.Range(1, int.MaxValue).Select(n => $"{kind}-{factionId}-{n}").First(id => !taken(id));

    /// <summary>Saves a new group of a faction, or one of its own with other members. Its id, or null, with what is wrong.</summary>
    internal static string? Save(Game game, int factionId, GroundGroupSpec spec, out string problem)
    {
        var data = game.StartingGameData;
        string name = spec.Name.Trim();
        problem = spec.Id != "" && (data.GroundGroups.GetValueOrDefault(spec.Id) is not { Deleted: false } own || own.OwnerFactionId != factionId) ? "Only a group of your own can be changed."
            : ProblemOfName(spec.Id, name, factionId, data.GroundGroups.Values.Where(g => !g.Deleted).Select(g => (g.UniqueID, g.Name, g.OwnerFactionId))) ?? ProblemOfGroup(spec, data, factionId) ?? "";
        if (problem != "")
            return null;
        string id = spec.Id != "" ? spec.Id : NewId("group", factionId, data.GroundGroups.ContainsKey);
        // New dictionaries, since a clash may be reading the old ones.
        data.GroundGroups = new(data.GroundGroups) { [id] = new GroundGroupBlueprint { UniqueID = id, Name = name, Members = spec.Members.ToDictionary(m => m.Key, m => m.Value), OwnerFactionId = factionId } };
        return id;
    }

    /// <summary>The same for a formation.</summary>
    internal static string? Save(Game game, int factionId, GroundFormationSpec spec, out string problem)
    {
        var data = game.StartingGameData;
        string name = spec.Name.Trim();
        problem = spec.Id != "" && data.GroundFormations.GetValueOrDefault(spec.Id)?.OwnerFactionId != factionId ? "Only a formation of your own can be changed."
            : ProblemOfName(spec.Id, name, factionId, data.GroundFormations.Values.Select(f => (f.UniqueID, f.Name, f.OwnerFactionId))) ?? ProblemOfFormation(spec, data, factionId) ?? "";
        if (problem != "")
            return null;
        string id = spec.Id != "" ? spec.Id : NewId("formation", factionId, data.GroundFormations.ContainsKey);
        data.GroundFormations = new(data.GroundFormations)
        {
            [id] = new GroundFormationBlueprint
            {
                UniqueID = id, Name = name, Groups = spec.Groups.ToDictionary(g => g.Key, g => g.Value), Formations = spec.Formations.ToDictionary(f => f.Key, f => f.Value), OwnerFactionId = factionId,
            },
        };
        return id;
    }

    /// <summary>Marks a group of a faction's own obsolete, or takes it back into use. Formations and armies that have it keep it. Null, or why it cannot be.</summary>
    internal static string? SetObsolete(Game game, int factionId, string id, bool obsolete)
    {
        if (!game.StartingGameData.GroundGroups.TryGetValue(id, out var group) || group.OwnerFactionId != factionId || group.Deleted)
            return "You have no such group.";
        group.Obsolete = obsolete;
        return null;
    }

    /// <summary>Why no more of a group is raised by itself, or null: its faction has marked it obsolete.</summary>
    internal static string? WhyObsolete(GroundGroupBlueprint group) => group.Obsolete ? $"{group.Name} is obsolete, so no more of it can be raised. Take it back into use first." : null;

    /// <summary>Forgets a group or formation of a faction's own. A group that an army or a battle has stays for that, off the lists. Null, or why it cannot be.</summary>
    internal static string? Delete(Game game, int factionId, string id)
    {
        var data = game.StartingGameData;
        if (data.GroundFormations.Values.FirstOrDefault(f => f.Formations.ContainsKey(id) || f.Groups.ContainsKey(id)) is { } holder)
            return $"It is part of {holder.Name}. Take it out of that first.";
        if (data.GroundFormations.TryGetValue(id, out var formation) && formation.OwnerFactionId == factionId)
        {
            data.GroundFormations = data.GroundFormations.Where(f => f.Key != id).ToDictionary(f => f.Key, f => f.Value);
            return null;
        }
        if (!data.GroundGroups.TryGetValue(id, out var group) || group.OwnerFactionId != factionId || group.Deleted)
            return "You have no such group or formation.";
        // Armies and the reports of battles name their groups.
        if (new GroundDesignUse(game).HasGroup(id))
        {
            group.Deleted = true;
            return null;
        }
        data.GroundGroups = data.GroundGroups.Where(g => g.Key != id).ToDictionary(g => g.Key, g => g.Value);
        return null;
    }
}
