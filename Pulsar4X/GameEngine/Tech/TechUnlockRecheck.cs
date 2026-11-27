using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.Technology;

/// <summary>
/// A tech's Unlocks fire only when a level is researched, so a save made before the data moved an unlock to a lower
/// level (e.g. Construction Bay from Construction Automation 2 to 1) never gets it. <see cref="AfterLoad(Game)"/>
/// re-applies, for every faction, the current data's Unlocks of each researched tech for levels 1..its level, through
/// the research path's own <see cref="FactionDataStore.ApplyUnlocks"/>. It only adds: nothing is re-locked or removed,
/// and anything already unlocked or researched is left alone, so running it again changes nothing.
/// </summary>
public static class TechUnlockRecheck
{
    /// <summary>The current tech definitions of a save's mods, read from this install.</summary>
    public sealed class CurrentTechs
    {
        public Dictionary<string, TechBlueprint> Techs { get; } = new();

        /// <summary>The save's mods that were not found or did not load, each with why.</summary>
        public List<string> Missing { get; } = new();

        /// <summary>True when every one of the save's mods was read.</summary>
        public bool Complete => Missing.Count == 0;
    }

    /// <summary>
    /// The current tech definitions of <paramref name="game"/>'s mods. Each mod in the save's manifest list is looked up
    /// by its namespace in this install's mods folder (<paramref name="modsRoots"/>, by default
    /// <see cref="GameSetup.ModsPath"/>) and only then at the folder the save recorded (another machine's absolute path,
    /// or a path relative to the working directory or the app folder). Mods are handled one by one: one that is missing
    /// or does not load is listed in <see cref="CurrentTechs.Missing"/> and the rest are still read. Only techs are read
    /// (<see cref="ModLoader.LoadModTechs"/>), so this takes no entity ids. Null when no mod could be read.
    /// </summary>
    public static CurrentTechs? LoadCurrentTechs(Game game, IEnumerable<string>? modsRoots = null)
    {
        var manifests = game.StartingGameData?.ModManifests;
        if (manifests == null || manifests.Count == 0)
            return null;

        var roots = (modsRoots ?? (GameSetup.ModsPath is { } p ? new[] { p } : Array.Empty<string>()))
            .Where(r => !string.IsNullOrEmpty(r)).ToList();
        var installed = new Dictionary<string, string>();
        foreach (var root in roots.Where(Directory.Exists))
        {
            try
            {
                foreach (var (path, manifest) in GameSetup.FindModsIn(root))
                    if (!string.IsNullOrEmpty(manifest.Namespace))
                        installed.TryAdd(manifest.Namespace, path);
            }
            catch (Exception) { /* an unreadable root is like an empty one */ }
        }

        var result = new CurrentTechs();
        foreach (var manifest in manifests)
        {
            string name = string.IsNullOrEmpty(manifest.Namespace) ? manifest.ModDirectory ?? "?" : manifest.Namespace;
            string? path = Resolve(manifest, installed);
            if (path == null)
            {
                result.Missing.Add($"{name} (not in {(roots.Count == 0 ? "any mods folder" : string.Join(", ", roots))} or at {manifest.ModDirectory})");
                continue;
            }
            // One mod's techs go into a scratch copy first, so a mod that fails half-way leaves nothing behind.
            var scratch = result.Techs.ToDictionary(kv => kv.Key, kv => Clone(kv.Value));
            try
            {
                ModLoader.LoadModTechs(path, scratch);
            }
            catch (Exception ex)
            {
                result.Missing.Add($"{name} ({ex.Message})");
                continue;
            }
            result.Techs.Clear();
            foreach (var (id, tech) in scratch)
                result.Techs[id] = tech;
        }

        if (result.Missing.Count == manifests.Count)
        {
            Console.WriteLine($"Tech unlock re-check: none of the save's mods were found ({string.Join("; ", result.Missing)}); using the save's own tech data.");
            return null;
        }
        if (!result.Complete)
            Console.WriteLine($"Tech unlock re-check: some of the save's mods were not found ({string.Join("; ", result.Missing)}); their techs use the save's own data and nothing they unlock is dropped.");
        return result;
    }

    /// <summary>The manifest path of a save's mod on this install: by namespace in the mods folder, then at the saved folder.</summary>
    static string? Resolve(ModManifest manifest, Dictionary<string, string> installed)
    {
        if (!string.IsNullOrEmpty(manifest.Namespace) && installed.TryGetValue(manifest.Namespace, out var byNamespace))
            return byNamespace;
        if (string.IsNullOrEmpty(manifest.ModDirectory))
            return null;
        var candidates = new List<string> { Path.Combine(manifest.ModDirectory, "modInfo.json") };
        if (!Path.IsPathRooted(manifest.ModDirectory))
            candidates.Add(Path.Combine(AppContext.BaseDirectory, manifest.ModDirectory, "modInfo.json"));
        foreach (var candidate in candidates)
        {
            if (!File.Exists(candidate))
                continue;
            try
            {
                var found = JsonConvert.DeserializeObject<ModManifest>(File.ReadAllText(candidate));
                if (found != null && (string.IsNullOrEmpty(manifest.Namespace) || found.Namespace == manifest.Namespace))
                    return candidate;
            }
            catch (Exception) { /* not a manifest: try the next one */ }
        }
        return null;
    }

    static TechBlueprint Clone(TechBlueprint t)
    {
        var copy = new TechBlueprint
        {
            Name = t.Name, Description = t.Description, MaxLevel = t.MaxLevel, CostFormula = t.CostFormula,
            DataFormula = t.DataFormula, Category = t.Category, Unlocks = CopyUnlocks(t.Unlocks),
            UniqueID = t.UniqueID, JsonFileName = t.JsonFileName,
        };
        string suffix = ":" + t.UniqueID;
        if (t.FullIdentifier != null && t.FullIdentifier.EndsWith(suffix, StringComparison.Ordinal))
            copy.SetFullIdentifier(t.FullIdentifier[..^suffix.Length]);
        return copy;
    }

    /// <summary>
    /// Re-checks every faction (and the game master) against the current tech data from disk. When it was read, the
    /// save's own tech data (StartingGameData) gets the same unlock lists, so a later load that has to fall back to it
    /// does not bring the old lists back. Without it, the save's own data is used. Returns the ids newly unlocked.
    /// </summary>
    internal static int AfterLoad(Game game)
    {
        var current = LoadCurrentTechs(game);
        if (current == null)
            return AfterLoad(game, game.StartingGameData?.Techs);
        return AfterLoad(game, current.Techs, current.Complete);
    }

    /// <summary><see cref="AfterLoad(Game, IReadOnlyDictionary{string, TechBlueprint}?, bool)"/> with a store's techs (tests pass their own).</summary>
    public static int AfterLoad(Game game, ModDataStore? current) => AfterLoad(game, current?.Techs);

    /// <summary>
    /// Re-checks every faction against <paramref name="techs"/>. With <paramref name="complete"/> false (some of the
    /// save's mods were missing) a tech's unlock lists are the union of the given and the save's, and a tech the given
    /// data lacks keeps the save's. Unless <paramref name="techs"/> is the save's own, the save's own tech data takes the
    /// resulting lists too. Returns the ids newly unlocked.
    /// </summary>
    public static int AfterLoad(Game game, IReadOnlyDictionary<string, TechBlueprint>? techs, bool complete = true)
    {
        if (techs == null)
            return 0;
        var saved = game.StartingGameData?.Techs;
        var effective = complete || saved == null ? techs : Merge(techs, saved);
        var unknown = new SortedSet<string>(StringComparer.Ordinal);
        int unlocked = 0;
        foreach (var faction in game.Factions.Values.Append(game.GameMasterFaction).Distinct())
        {
            if (faction != null && faction.TryGetDataBlob<FactionInfoDB>(out var info) && info.Data != null)
                unlocked += Apply(info.Data, effective, complete, unknown);
        }
        if (saved != null && !ReferenceEquals(techs, saved))
        {
            foreach (var (id, blueprint) in saved)
            {
                if (effective.TryGetValue(id, out var now) && now.Unlocks != null)
                {
                    var lists = complete ? now.Unlocks : Union(blueprint.Unlocks, now.Unlocks);
                    if (!SameUnlocks(blueprint.Unlocks, lists))
                        blueprint.Unlocks = CopyUnlocks(lists);
                }
            }
        }
        if (unknown.Count > 0)
            Console.WriteLine($"Tech unlock re-check: left out {unknown.Count} unlock id(s) this save has never had (only techs are added): {string.Join(", ", unknown)}.");
        return unlocked;
    }

    /// <summary>
    /// The current data's unlock lists go to every tech of the faction that the data knows (so later research follows
    /// it), then, for each researched tech (level 1 or more), its lists for levels 1..its level are applied. A tech id
    /// the faction's data has never seen (added to the data since) is added locked first, then unlocked; another kind of
    /// id it has never seen is left out and listed in <paramref name="unknown"/>. Techs the data does not have (designs'
    /// own techs, removed techs) are left as they are. Returns the ids newly unlocked.
    /// </summary>
    public static int Apply(FactionDataStore data, IReadOnlyDictionary<string, TechBlueprint> current, bool complete = true, ISet<string>? unknown = null)
    {
        foreach (var tech in data.Techs.Values.Concat(data.LockedTechs.Values).ToList())
        {
            if (!current.TryGetValue(tech.UniqueID, out var blueprint) || blueprint.Unlocks == null)
                continue;
            var lists = complete ? blueprint.Unlocks : Union(tech.Unlocks, blueprint.Unlocks);
            if (!SameUnlocks(tech.Unlocks, lists))
                tech.Unlocks = CopyUnlocks(lists);
        }

        int unlocked = 0;
        // A tech this unlocks starts at level 0 (it is researchable, not researched), so one pass over the researched
        // techs, snapshotted first, is enough.
        foreach (var tech in data.Techs.Values.Where(t => t.Level > 0).ToList())
        {
            if (!current.TryGetValue(tech.UniqueID, out var blueprint) || blueprint.Unlocks == null)
                continue;
            for (int level = 1; level <= tech.Level; level++)
            {
                if (tech.Unlocks == null || !tech.Unlocks.TryGetValue(level, out var ids) || ids == null)
                    continue;
                var currentIds = ids.Select(TechIdMigration.Current).Where(id => !TechIdMigration.Removed.Contains(id)).ToList();
                foreach (var id in currentIds)
                {
                    if (data.Knows(id))
                        continue;
                    if (current.TryGetValue(id, out var newTech))
                        data.AddLockedTech(newTech);
                    else
                        unknown?.Add(id);
                }
                unlocked += data.ApplyUnlocks(currentIds.Where(data.Knows));
            }
        }
        return unlocked;
    }

    /// <summary><see cref="Apply(FactionDataStore, IReadOnlyDictionary{string, TechBlueprint}, bool, ISet{string}?)"/> with a store's techs.</summary>
    public static int Apply(FactionDataStore data, ModDataStore current) => Apply(data, current.Techs);

    /// <summary>A deep copy, so a faction's tech never shares (and later rewrites) the data's lists.</summary>
    public static Dictionary<int, List<string>> CopyUnlocks(Dictionary<int, List<string>>? unlocks)
        => unlocks == null ? new() : unlocks.ToDictionary(kv => kv.Key, kv => new List<string>(kv.Value ?? new List<string>()));

    /// <summary>The given techs, plus the save's for any the given data lacks (a missing mod's).</summary>
    static Dictionary<string, TechBlueprint> Merge(IReadOnlyDictionary<string, TechBlueprint> techs, IReadOnlyDictionary<string, TechBlueprint> saved)
    {
        var merged = techs.ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var (id, tech) in saved)
            merged.TryAdd(id, tech);
        return merged;
    }

    /// <summary>Per level, the ids of <paramref name="a"/> then those of <paramref name="b"/> it lacks.</summary>
    static Dictionary<int, List<string>> Union(Dictionary<int, List<string>>? a, Dictionary<int, List<string>>? b)
    {
        var union = CopyUnlocks(a);
        foreach (var (level, ids) in b ?? new())
        {
            if (!union.TryGetValue(level, out var list))
                union[level] = list = new List<string>();
            foreach (var id in ids ?? new List<string>())
                if (!list.Contains(id))
                    list.Add(id);
        }
        return union;
    }

    static bool SameUnlocks(Dictionary<int, List<string>>? a, Dictionary<int, List<string>> b)
    {
        if (a == null)
            return b.Count == 0;
        if (a.Count != b.Count)
            return false;
        foreach (var (level, ids) in b)
            if (!a.TryGetValue(level, out var other) || other == null || !other.SequenceEqual(ids ?? new List<string>()))
                return false;
        return true;
    }
}
