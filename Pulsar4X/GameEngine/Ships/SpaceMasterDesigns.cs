using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Names;

namespace Pulsar4X.Ships;

/// <summary>Where a design in the space master's spawn list comes from (<see cref="SpaceMasterDesigns"/>).</summary>
public enum SpawnDesignSource
{
    /// <summary>A ship design blueprint of the mods or the scenario (<see cref="Game.StartingGameData"/>).</summary>
    Stock,
    /// <summary>A design some faction made (player, NPC or the space master).</summary>
    Faction,
    /// <summary>A design saved in a faction's profile, still waiting on research.</summary>
    Saved,
}

/// <summary>One row of the space master's spawn list.</summary>
public sealed class SpawnDesignEntry
{
    /// <summary>"stock:&lt;blueprint id&gt;", "design:&lt;design id&gt;" or "saved:&lt;name&gt;".</summary>
    public string Key = "";
    public string Name = "";
    public SpawnDesignSource Kind;
    /// <summary>Where it comes from and who holds it, for the list.</summary>
    public string Source = "";
    /// <summary>Factions that hold the design (or, for a saved one, whose profile is waiting on it).</summary>
    public List<int> HolderFactionIds = new();
    /// <summary>The first holder's own copy, when one holds it.</summary>
    public ShipDesign? Held;
    public ShipDesignBlueprint? Blueprint;
    public SavedShipDesign? Saved;
    /// <summary>Listed by a scenario faction or colony to start with.</summary>
    public bool ScenarioStart;
    public bool Obsolete;
}

/// <summary>
/// Every ship design the space master can spawn: stock blueprints, every faction's designs and saved designs still waiting
/// on research, one row each (<see cref="Catalog"/>). <see cref="Build"/> makes the design to spawn without the owner's
/// research rule: any design at any tech level, as an SM-only copy that leaves the owner's techs and lists alone.
/// </summary>
public static class SpaceMasterDesigns
{
    public static List<SpawnDesignEntry> Catalog(Game game)
    {
        var rows = new Dictionary<string, SpawnDesignEntry>(StringComparer.Ordinal);
        var stock = game.StartingGameData?.ShipDesigns ?? new Dictionary<string, ShipDesignBlueprint>();
        var scenarioStart = new HashSet<string>(StringComparer.Ordinal);
        foreach (var faction in game.StartingGameData?.Factions.Values ?? Enumerable.Empty<FactionBlueprint>())
            scenarioStart.UnionWith(faction.ShipDesigns ?? new List<string>());
        foreach (var colony in game.StartingGameData?.Colonies.Values ?? Enumerable.Empty<ColonyBlueprint>())
            scenarioStart.UnionWith(colony.ShipDesigns ?? new List<string>());

        foreach (var blueprint in stock.Values.Where(b => b != null && !string.IsNullOrEmpty(b.UniqueID)))
        {
            rows["stock:" + blueprint.UniqueID] = new SpawnDesignEntry
            {
                Key = "stock:" + blueprint.UniqueID,
                Name = blueprint.Name,
                Kind = SpawnDesignSource.Stock,
                Blueprint = blueprint,
                ScenarioStart = scenarioStart.Contains(blueprint.UniqueID),
            };
        }

        var factions = game.Factions.Values.Where(f => f.IsValid && f.HasDataBlob<FactionInfoDB>()).OrderBy(f => f.Id).ToList();
        foreach (var faction in factions)
        {
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                continue;
            foreach (var design in info.ShipDesigns.Values.Where(d => d != null).OrderBy(d => d.Name, StringComparer.Ordinal))
            {
                string key = stock.ContainsKey(design.UniqueID) ? "stock:" + design.UniqueID : "design:" + design.UniqueID;
                if (!rows.TryGetValue(key, out var row))
                    rows[key] = row = new SpawnDesignEntry { Key = key, Name = design.Name, Kind = SpawnDesignSource.Faction };
                row.HolderFactionIds.Add(faction.Id);
                row.Held ??= design;
                row.Obsolete |= design.IsObsolete;
            }
        }

        foreach (var faction in factions)
        {
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.ProfileState?.PendingShips is not { } pending)
                continue;
            foreach (var saved in pending.Where(s => !string.IsNullOrWhiteSpace(s.Name)))
            {
                // The profile library drops a saved design whose name the faction already holds.
                if (info.ShipDesigns.Values.Any(d => string.Equals(d.Name, saved.Name, StringComparison.OrdinalIgnoreCase)))
                    continue;
                string key = "saved:" + saved.Name.ToLowerInvariant();
                if (!rows.TryGetValue(key, out var row))
                    rows[key] = row = new SpawnDesignEntry { Key = key, Name = saved.Name, Kind = SpawnDesignSource.Saved, Saved = saved };
                row.HolderFactionIds.Add(faction.Id);
            }
        }

        foreach (var row in rows.Values)
            row.Source = SourceText(game, row);
        return rows.Values.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Key, StringComparer.Ordinal).ToList();
    }

    public static SpawnDesignEntry? Find(Game game, string key) => Catalog(game).FirstOrDefault(r => r.Key == key);

    static string SourceText(Game game, SpawnDesignEntry row)
    {
        var holders = string.Join(", ", row.HolderFactionIds.Select(id => game.Factions[id].GetDefaultName()));
        string text = row.Kind switch
        {
            SpawnDesignSource.Stock => $"Stock ({row.Blueprint?.ModNamespace ?? "mod"})" + (row.ScenarioStart ? ", scenario start" : ""),
            SpawnDesignSource.Saved => "Saved design, waiting on research",
            _ => row.HolderFactionIds.Count == 1 && row.HolderFactionIds[0] == game.GameMasterFaction.Id ? "Space master design" : "Faction design",
        };
        if (row.Kind != SpawnDesignSource.Saved && holders.Length > 0)
            text += "; held by " + holders;
        else if (row.Kind == SpawnDesignSource.Saved)
            text += " for " + holders;
        if (row.Obsolete)
            text += " (obsolete)";
        return text;
    }

    /// <summary>
    /// The design to spawn for <paramref name="ownerFactionId"/>: its own copy when it holds the design and
    /// <paramref name="preset"/> is <see cref="SpawnTechPreset.SameAsOwner"/> with no <paramref name="levels"/>; else an SM-only
    /// copy at those tech levels (<see cref="SpaceMasterShips.DesignAtTech"/>), built from the blueprint or saved design when no
    /// faction holds it. No research is asked for and nothing of the owner's changes.
    /// </summary>
    public static ShipDesign Build(Game game, SpawnDesignEntry entry, int ownerFactionId, SpawnTechPreset preset, IReadOnlyDictionary<string, int>? levels = null)
    {
        bool plain = preset == SpawnTechPreset.SameAsOwner && (levels == null || levels.Count == 0);
        if (plain && entry.HolderFactionIds.Contains(ownerFactionId) && entry.Kind != SpawnDesignSource.Saved
            && game.Factions[ownerFactionId].TryGetDataBlob<FactionInfoDB>(out var ownerInfo)
            && ownerInfo.ShipDesigns.TryGetValue(entry.Held!.UniqueID, out var own))
            return own;
        if (entry.Held != null)
            return SpaceMasterShips.DesignAtTech(game, entry.Held, ownerFactionId, preset, levels);
        if (entry.Blueprint != null)
            return FromBlueprint(game, entry.Blueprint, ownerFactionId, preset, levels);
        if (entry.Saved != null)
            return FromSaved(game, entry.Saved, ownerFactionId, preset, levels);
        throw new ArgumentException($"Nothing to build {entry.Name} from.");
    }

    /// <summary>
    /// A copy of the owner's data at the chosen tech levels with every component template and armour open, so a part the owner
    /// has not researched is still built. The owner's own data is not touched.
    /// </summary>
    static FactionDataStore OpenData(Game game, int ownerFactionId, SpawnTechPreset preset, IReadOnlyDictionary<string, int>? levels)
    {
        var data = SpaceMasterShips.TechData(game, ownerFactionId, preset, levels);
        foreach (var (id, template) in data.LockedComponentTemplates.ToList())
            data.ComponentTemplates[id] = template;
        foreach (var (id, armor) in data.LockedArmor.ToList())
            data.Armor[id] = armor;
        return data;
    }

    static ArmorBlueprint ArmorOf(Game game, FactionDataStore data, string id)
        => data.Armor.TryGetValue(id, out var armor) ? armor
            : game.StartingGameData.Armor.TryGetValue(id, out var stock) ? stock
            : throw new ArgumentException($"Unknown armour {id}.");

    static ShipDesign FromBlueprint(Game game, ShipDesignBlueprint blueprint, int ownerFactionId, SpawnTechPreset preset, IReadOnlyDictionary<string, int>? levels)
    {
        if (!game.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var sm)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = OpenData(game, ownerFactionId, preset, levels);
        var owner = game.Factions[ownerFactionId];
        var components = new List<(ComponentDesign design, int count)>();
        foreach (var part in blueprint.Components)
        {
            if (!game.StartingGameData.ComponentDesigns.TryGetValue(part.Id, out var partBlueprint))
                throw new ArgumentException($"{blueprint.Name}: unknown part {part.Id}.");
            components.Add((Part(game, owner, data, partBlueprint), (int)part.Amount));
        }
        return new ShipDesign(sm, blueprint.Name + " (SM)", components, (ArmorOf(game, data, blueprint.Armor.Id), blueprint.Armor.Thickness), station: blueprint.Station,
            armorTopBottom: blueprint.Armor.TopBottomThickness)
        {
            Tanker = blueprint.Tanker,
        };
    }

    // A stock part built under a new id, so the space master's copy never takes the id of a faction's part.
    static ComponentDesign Part(Game game, Entity owner, FactionDataStore data, ComponentDesignBlueprint blueprint)
    {
        var copy = new ComponentDesignBlueprint
        {
            UniqueID = Guid.NewGuid().ToString(),
            Name = blueprint.Name,
            TemplateId = blueprint.TemplateId,
            Properties = blueprint.Properties,
        };
        return ComponentDesignFromJson.Designer(owner, data, copy).CreateDesign(game.GameMasterFaction);
    }

    static ShipDesign FromSaved(Game game, SavedShipDesign saved, int ownerFactionId, SpawnTechPreset preset, IReadOnlyDictionary<string, int>? levels)
    {
        if (!game.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var sm)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = OpenData(game, ownerFactionId, preset, levels);
        var owner = game.Factions[ownerFactionId];
        if (!owner.TryGetDataBlob<FactionTechDB>(out var ownerTech)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var factions = new[] { owner }.Concat(game.Factions.Values.Where(f => f.Id != ownerFactionId)).ToList();
        var components = new List<(ComponentDesign design, int count)>();
        foreach (var entry in saved.Components ?? new List<SavedNamedComponentCount>())
        {
            ComponentDesign? part = null;
            // A part some faction designed already, by name and then by id; else a part saved in a profile; else a stock part.
            foreach (var faction in factions)
            {
                if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                    continue;
                part = info.InternalComponentDesigns.Values.FirstOrDefault(c => !c.IsDeleted && string.Equals(c.Name, entry.ComponentName, StringComparison.OrdinalIgnoreCase))
                       ?? (entry.FallbackId != null && info.InternalComponentDesigns.TryGetValue(entry.FallbackId, out var byId) ? byId : null);
                if (part != null)
                    break;
                var pending = info.ProfileState?.PendingComponents?.FirstOrDefault(c => string.Equals(c.Name, entry.ComponentName, StringComparison.OrdinalIgnoreCase));
                if (pending != null && data.ComponentTemplates.TryGetValue(pending.TemplateId, out var template))
                {
                    var designer = DesignerInputs.Build(data, ownerTech, template, pending.Inputs ?? new List<DesignerInput>());
                    designer.Name = pending.Name;
                    part = designer.CreateDesign(game.GameMasterFaction);
                    break;
                }
            }
            if (part == null && game.StartingGameData.ComponentDesigns.Values.FirstOrDefault(c => string.Equals(c.Name, entry.ComponentName, StringComparison.OrdinalIgnoreCase)) is { } stockPart)
                part = Part(game, owner, data, stockPart);
            if (part == null)
                throw new ArgumentException($"{saved.Name}: part {entry.ComponentName} is not designed anywhere.");
            components.Add((part, entry.Count));
        }
        var source = new ShipDesign(sm, saved.Name, components, (ArmorOf(game, data, saved.ArmorId), saved.ArmorThickness), station: saved.Station,
            armorTopBottom: saved.ArmorTopBottom)
        {
            Tanker = saved.Tanker,
        };
        return SpaceMasterShips.DesignAtTech(game, source, ownerFactionId, preset, levels);
    }

    /// <summary>A plain role for the preview: Station, Warship, Belt miner, Surveyor, Freighter or Other (the AI's role tests).</summary>
    public static string RoleOf(ShipDesign design)
    {
        if (design.Station) return "Station";
        if (CatalogShipDesignSource.Fits(design, AiShipRole.Warship)) return "Warship";
        if (CatalogShipDesignSource.Fits(design, AiShipRole.BeltMiner)) return "Belt miner";
        if (CatalogShipDesignSource.Fits(design, AiShipRole.Surveyor)) return "Surveyor";
        if (CatalogShipDesignSource.Fits(design, AiShipRole.Freighter)) return "Freighter";
        return "Other";
    }
}
