using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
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
    /// <summary>The current unlockable data (techs and what they unlock) of a save's mods, read from this install.</summary>
    public sealed class CurrentTechs
    {
        public ModLoader.UnlockableData Data { get; } = new();

        public Dictionary<string, TechBlueprint> Techs => Data.Techs;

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
    /// or does not load is listed in <see cref="CurrentTechs.Missing"/> and the rest are still read. Only techs and what they unlock are read
    /// (<see cref="ModLoader.LoadModUnlockables"/>), so this takes no entity ids. Null when no mod could be read.
    /// </summary>
    public static CurrentTechs? LoadCurrentTechs(Game game, IEnumerable<string>? modsRoots = null)
    {
        var manifests = game.StartingGameData?.ModManifests;
        if (manifests == null || manifests.Count == 0)
            return null;

        var roots = (modsRoots ?? new[] { GameSetup.ModsPath ?? GameSetup.DefaultModsPath })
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
            // A mod with a missing or corrupt file leaves the data as it was (every file is read before merging).
            try
            {
                ModLoader.LoadModUnlockables(path, result.Data);
            }
            catch (Exception ex)
            {
                result.Missing.Add($"{name} ({ex.Message})");
            }
        }

        if (result.Missing.Count == manifests.Count)
        {
            Console.WriteLine($"Tech unlock re-check: none of the save's mods were found ({string.Join("; ", result.Missing)}); using the save's own tech data.");
            return null;
        }
        if (!result.Complete)
            Console.WriteLine($"Tech unlock re-check: some of the save's mods were not found ({string.Join("; ", result.Missing)}); their techs use the save's own data, and unlock ids no found mod defines are kept.");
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

    /// <summary>
    /// Re-checks every faction (and the game master) against the current tech data from disk. When it was read, the
    /// save's own tech data (StartingGameData) gets the same unlock lists, so a later load that has to fall back to it
    /// does not bring the old lists back. Without it, the save's own data is used. Returns the ids newly unlocked.
    /// </summary>
    internal static int AfterLoad(Game game) => AfterLoad(game, out _);

    /// <param name="current">What was read from disk, for others that need it after a load; null when no mod was found.</param>
    internal static int AfterLoad(Game game, out CurrentTechs? current)
    {
        current = LoadCurrentTechs(game);
        if (current == null)
            return AfterLoad(game, game.StartingGameData?.Techs);
        return AfterLoad(game, current);
    }

    /// <summary><see cref="AfterLoad(Game, CurrentTechs)"/> with a store's techs (tests pass their own).</summary>
    public static int AfterLoad(Game game, ModDataStore? current) => AfterLoad(game, current?.Techs);

    /// <summary><see cref="AfterLoad(Game, CurrentTechs)"/> with just techs, as if every mod was found.</summary>
    public static int AfterLoad(Game game, IReadOnlyDictionary<string, TechBlueprint>? techs)
    {
        if (techs == null)
            return 0;
        var current = new CurrentTechs();
        foreach (var (id, tech) in techs)
            current.Techs[id] = tech;
        current.Data.DefinedIds.UnionWith(techs.Keys);
        return AfterLoad(game, current, ReferenceEquals(techs, game.StartingGameData?.Techs));
    }

    /// <summary>
    /// Re-checks every faction against <paramref name="current"/>. When it is incomplete (some of the save's mods were
    /// missing), a tech the found mods lack keeps the save's lists, and a found tech's lists keep the saved ids that no
    /// found mod defines (a missing mod's); an id a found mod still defines but no longer lists stays removed. Unless
    /// <paramref name="isSavesOwn"/>, the save's own tech data takes the resulting lists too, and items the save never
    /// had that a tech now unlocks are added to it. Returns the ids newly unlocked.
    /// </summary>
    public static int AfterLoad(Game game, CurrentTechs current, bool isSavesOwn = false)
    {
        var store = game.StartingGameData;
        var saved = store?.Techs;
        var effective = current.Complete || saved == null ? current.Techs : Merge(current.Techs, saved);
        var unknown = new SortedSet<string>(StringComparer.Ordinal);
        int unlocked = 0;
        foreach (var faction in game.Factions.Values.Append(game.GameMasterFaction).Distinct())
        {
            if (faction != null && faction.TryGetDataBlob<FactionInfoDB>(out var info) && info.Data != null)
                unlocked += Apply(info.Data, effective, current, store, unknown);
        }
        if (saved != null && !isSavesOwn)
        {
            foreach (var (id, blueprint) in saved)
            {
                if (current.Techs.TryGetValue(id, out var now) && now.Unlocks != null)
                {
                    var lists = Lists(blueprint.Unlocks, now.Unlocks, current);
                    if (!SameUnlocks(blueprint.Unlocks, lists))
                        blueprint.Unlocks = CopyUnlocks(lists);
                }
            }
        }
        if (unknown.Count > 0)
            Console.WriteLine($"Tech unlock re-check: {unknown.Count} unlock id(s) are not in this save or the current data (or need data the save lacks), so they were not unlocked; they stay in the techs' lists: {string.Join(", ", unknown)}.");
        return unlocked;
    }

    /// <summary>A found tech's lists: the current ones, plus (with a mod missing) the saved ids no found mod defines.</summary>
    static Dictionary<int, List<string>> Lists(Dictionary<int, List<string>>? savedLists, Dictionary<int, List<string>> currentLists, CurrentTechs current)
    {
        if (current.Complete || savedLists == null)
            return currentLists;
        var kept = savedLists.ToDictionary(kv => kv.Key,
            kv => (kv.Value ?? new List<string>()).Where(id => !current.Data.DefinedIds.Contains(TechIdMigration.Current(id))).ToList());
        return Union(currentLists, kept.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key, kv => kv.Value));
    }

    /// <summary>
    /// The current data's unlock lists go to every tech of the faction that the found mods define (so later research
    /// follows them), then, for each researched tech (level 1 or more), its lists for levels 1..its level are applied.
    /// An id the faction's data has never seen (added to the data since) is added locked first, as the faction's own
    /// copy, then unlocked: a tech, or a component template, industry type, armor or cargo type whose own references
    /// (industry type, cargo type, resources) the save has. Anything else is listed in <paramref name="unknown"/> and left
    /// in the tech's list, so a later load picks it up once the item exists. Returns the ids newly unlocked.
    /// </summary>
    public static int Apply(FactionDataStore data, IReadOnlyDictionary<string, TechBlueprint> effective, CurrentTechs current,
        ModDataStore? store = null, ISet<string>? unknown = null)
    {
        foreach (var tech in data.Techs.Values.Concat(data.LockedTechs.Values).ToList())
        {
            if (!current.Techs.TryGetValue(tech.UniqueID, out var blueprint) || blueprint.Unlocks == null)
                continue;
            var lists = Lists(tech.Unlocks, blueprint.Unlocks, current);
            if (!SameUnlocks(tech.Unlocks, lists))
                tech.Unlocks = CopyUnlocks(lists);
        }

        int unlocked = 0;
        // A tech this unlocks starts at level 0 (it is researchable, not researched), so one pass over the researched
        // techs, snapshotted first, is enough.
        foreach (var tech in data.Techs.Values.Where(t => t.Level > 0).ToList())
        {
            if (!effective.ContainsKey(tech.UniqueID))
                continue;
            for (int level = 1; level <= tech.Level; level++)
            {
                if (tech.Unlocks == null || !tech.Unlocks.TryGetValue(level, out var ids) || ids == null)
                    continue;
                var currentIds = ids.Select(TechIdMigration.Current).Where(id => !TechIdMigration.Removed.Contains(id)).ToList();
                foreach (var id in currentIds)
                    if (!data.Knows(id) && !AddFromCurrent(data, id, effective, current, store))
                        unknown?.Add(id);
                unlocked += data.ApplyUnlocks(currentIds.Where(data.Knows));
            }
        }
        return unlocked;
    }

    /// <summary><see cref="Apply(FactionDataStore, IReadOnlyDictionary{string, TechBlueprint}, CurrentTechs, ModDataStore?, ISet{string}?)"/> with a store's techs.</summary>
    public static int Apply(FactionDataStore data, ModDataStore current)
    {
        var techs = new CurrentTechs();
        foreach (var (id, tech) in current.Techs)
            techs.Techs[id] = tech;
        return Apply(data, current.Techs, techs, current);
    }

    /// <summary>Adds <paramref name="id"/> to the faction's locked lists from the current data, if it can be. True when added.</summary>
    static bool AddFromCurrent(FactionDataStore data, string id, IReadOnlyDictionary<string, TechBlueprint> effective, CurrentTechs current, ModDataStore? store)
    {
        if (effective.TryGetValue(id, out var newTech))
            return data.AddLockedTech(newTech);
        var d = current.Data;
        if (d.CargoTypes.TryGetValue(id, out var cargoType))
            return AddBoth(data, store?.CargoTypes, cargoType);
        if (d.IndustryTypes.TryGetValue(id, out var industry))
            return AddBoth(data, store?.IndustryTypes, industry);
        if (d.Armor.TryGetValue(id, out var armor))
            return HasResource(armor.ResourceID, data, store) && AddBoth(data, store?.Armor, armor);
        if (d.ComponentTemplates.TryGetValue(id, out var template))
        {
            bool ok = (string.IsNullOrEmpty(template.IndustryTypeID) || data.Knows(template.IndustryTypeID) || store?.IndustryTypes.ContainsKey(template.IndustryTypeID) == true)
                && (string.IsNullOrEmpty(template.CargoTypeID) || data.Knows(template.CargoTypeID) || store?.CargoTypes.ContainsKey(template.CargoTypeID) == true)
                && (template.ResourceCost ?? new()).Keys.All(r => HasResource(r, data, store));
            return ok && AddBoth(data, store?.ComponentTemplates, template);
        }
        return false;
    }

    /// <summary>True when the save has <paramref name="id"/> as a mineral, material or anything a faction knows.</summary>
    static bool HasResource(string? id, FactionDataStore data, ModDataStore? store)
        => string.IsNullOrEmpty(id) || data.Knows(id) || store?.Minerals.ContainsKey(id) == true
           || store?.ProcessedMaterials.ContainsKey(id) == true || store?.ComponentTemplates.ContainsKey(id) == true;

    /// <summary>Adds a copy of <paramref name="blueprint"/> to the faction (locked) and another to the save's own data.</summary>
    static bool AddBoth<T>(FactionDataStore data, Dictionary<string, T>? saved, T blueprint) where T : Blueprint
    {
        if (saved != null && !saved.ContainsKey(blueprint.UniqueID))
            saved[blueprint.UniqueID] = Copy(blueprint);
        return data.AddLockedBlueprint(Copy(blueprint));
    }

    /// <summary>A separate instance of a blueprint (through the same json it was read from), keeping its namespace.</summary>
    internal static T Copy<T>(T blueprint) where T : Blueprint
    {
        var copy = (T)JObject.FromObject(blueprint).ToObject(blueprint.GetType())!;
        if (!string.IsNullOrEmpty(blueprint.ModNamespace))
            copy.SetFullIdentifier(blueprint.ModNamespace);
        copy.JsonFileName = blueprint.JsonFileName;
        return copy;
    }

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
