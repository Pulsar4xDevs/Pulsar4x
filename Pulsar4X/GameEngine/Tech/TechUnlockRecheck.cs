using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.Technology;

/// <summary>
/// A tech's Unlocks fire only when a level is researched, so a save made before the data moved an unlock to a lower
/// level (e.g. Construction Bay from Construction Automation 2 to 1) never gets it. <see cref="AfterLoad"/> re-applies,
/// for every faction, the current data's Unlocks of each researched tech for levels 1..its level, through the research
/// path's own <see cref="FactionDataStore.ApplyUnlocks"/>. It only adds: nothing is re-locked or removed, and anything
/// already unlocked or researched is left alone, so running it again changes nothing.
/// </summary>
public static class TechUnlockRecheck
{
    /// <summary>
    /// The current mod data for <paramref name="game"/>: its mods re-read from disk (the folders its manifests were loaded
    /// from), or null when a folder is gone or the data does not load (the save's own data is then used).
    /// </summary>
    public static ModDataStore? LoadCurrentData(Game game)
    {
        var manifests = game.StartingGameData?.ModManifests;
        if (manifests == null || manifests.Count == 0)
            return null;
        try
        {
            var loader = new ModLoader();
            var store = new ModDataStore();
            foreach (var manifest in manifests)
            {
                if (string.IsNullOrEmpty(manifest.ModDirectory))
                    return null;
                string path = Path.Combine(manifest.ModDirectory, "modInfo.json");
                if (!File.Exists(path))
                {
                    Console.WriteLine($"Tech unlock re-check: {path} is gone; using the save's own tech data.");
                    return null;
                }
                loader.LoadModManifest(path, store);
            }
            return store;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Tech unlock re-check: the current mod data did not load ({ex.Message}); using the save's own tech data.");
            return null;
        }
    }

    /// <summary>Re-checks every faction (and the game master) against the current data. Returns the ids newly unlocked.</summary>
    internal static int AfterLoad(Game game) => AfterLoad(game, LoadCurrentData(game) ?? game.StartingGameData);

    /// <summary><see cref="AfterLoad(Game)"/> with the tech data given (tests pass their own).</summary>
    public static int AfterLoad(Game game, ModDataStore? current)
    {
        if (current == null)
            return 0;
        int unlocked = 0;
        foreach (var faction in game.Factions.Values.Append(game.GameMasterFaction).Distinct())
        {
            if (faction != null && faction.TryGetDataBlob<FactionInfoDB>(out var info) && info.Data != null)
                unlocked += Apply(info.Data, current);
        }
        return unlocked;
    }

    /// <summary>
    /// For each researched tech (level 1 or more) that the current data knows: its Unlocks become the current data's (so
    /// later research follows the current data too), then the current Unlocks for levels 1..its level are applied. An
    /// id the faction's data has never seen (added to the data since) is added locked first, then unlocked. Techs the
    /// current data does not have (designs' own techs, removed techs) are left as they are. Returns the ids newly unlocked.
    /// </summary>
    public static int Apply(FactionDataStore data, ModDataStore current)
    {
        int unlocked = 0;
        // A tech this unlocks starts at level 0 (it is researchable, not researched), so one pass over the researched
        // techs, snapshotted first, is enough.
        foreach (var tech in data.Techs.Values.Where(t => t.Level > 0).ToList())
        {
            if (!current.Techs.TryGetValue(tech.UniqueID, out var blueprint) || blueprint.Unlocks == null)
                continue;
            if (!SameUnlocks(tech.Unlocks, blueprint.Unlocks))
                tech.Unlocks = CopyUnlocks(blueprint.Unlocks);
            for (int level = 1; level <= tech.Level; level++)
            {
                if (!blueprint.Unlocks.TryGetValue(level, out var ids) || ids == null)
                    continue;
                var currentIds = ids.Select(TechIdMigration.Current).Where(id => !TechIdMigration.Removed.Contains(id)).ToList();
                foreach (var id in currentIds)
                    data.AddLockedFrom(current, id);
                unlocked += data.ApplyUnlocks(currentIds);
            }
        }
        return unlocked;
    }

    /// <summary>A deep copy, so a faction's tech never shares (and later rewrites) the data's lists.</summary>
    public static Dictionary<int, List<string>> CopyUnlocks(Dictionary<int, List<string>>? unlocks)
        => unlocks == null ? new() : unlocks.ToDictionary(kv => kv.Key, kv => new List<string>(kv.Value ?? new List<string>()));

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
