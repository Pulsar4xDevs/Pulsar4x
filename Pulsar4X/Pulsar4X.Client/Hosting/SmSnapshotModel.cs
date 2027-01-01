using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Hosting;

public sealed record SmSystemRow(string SystemId, string Name, int Entities, int Stars, int Bodies, int Colonies, int Ships, int JumpPoints);
public sealed record SmCargoRow(string CargoId, string Name, string ItemKind, long Units);
public sealed record SmColonyRow(int EntityId, string Name, int FactionId, string SystemId, string SystemName, long Population, IReadOnlyList<SmCargoRow> Cargo);
public sealed record SmFactionRow(int FactionId, string Name, int Colonies, int Ships, bool IsNpc = false)
{
    public string Label => IsNpc ? Name + " (NPC)" : Name;
}

/// <summary>
/// What the SM window lists from one snapshot's galaxy: the systems, the factions that own things, and the colonies with their
/// cargo (so the Edit panel can offer real ids). A snapshot carries no faction funds or ledger, so none are shown. Pure: it only
/// reads the <see cref="IClientGalaxy"/> the snapshot made, which is a copy that never changes.
/// </summary>
public sealed class SmSnapshotModel
{
    public IReadOnlyList<SmSystemRow> Systems { get; }
    public IReadOnlyList<SmFactionRow> Factions { get; }
    public IReadOnlyList<SmColonyRow> Colonies { get; }
    public DateTime GameTime { get; }

    /// <summary>The faction picker: one entry per human and NPC faction the snapshot has an overview for (NPCs marked).</summary>
    public IReadOnlyList<SmFactionPick> FactionPicks { get; }

    /// <summary>The overview of one faction (funds, research, designs), or null when the snapshot has none for it.</summary>
    public FactionOverview? Overview(int factionId) => _galaxy.GetFactionOverview(factionId);

    private readonly IClientGalaxy _galaxy;

    private SmSnapshotModel(IClientGalaxy galaxy, IReadOnlyList<SmSystemRow> systems, IReadOnlyList<SmFactionRow> factions, IReadOnlyList<SmColonyRow> colonies)
    {
        _galaxy = galaxy; Systems = systems; Factions = factions; Colonies = colonies;
        GameTime = galaxy.Time.GameDateTime;
        FactionPicks = SmFactionOverviewModel.Picks(galaxy);
    }

    public static SmSnapshotModel Build(IClientGalaxy galaxy)
    {
        var systems = new List<SmSystemRow>();
        var colonies = new List<SmColonyRow>();
        var factionColonies = new Dictionary<int, int>();
        var factionShips = new Dictionary<int, int>();
        var factionIds = new SortedSet<int>();
        foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.SystemId, StringComparer.Ordinal))
        {
            var system = galaxy.GetSystem(summary.SystemId);
            if (system == null) { systems.Add(new SmSystemRow(summary.SystemId, summary.Name, 0, 0, 0, 0, 0, 0)); continue; }
            int stars = 0, bodies = 0, cols = 0, ships = 0, jumps = 0;
            foreach (var e in system.Entities)
            {
                if (e.FactionId > 0) factionIds.Add(e.FactionId);
                if (e.HasView<JumpPointView>()) jumps++;
                switch (e.Kind)
                {
                    case BodyKind.Star: stars++; break;
                    case BodyKind.Planet or BodyKind.DwarfPlanet or BodyKind.Moon or BodyKind.Asteroid or BodyKind.Comet: bodies++; break;
                    case BodyKind.Colony:
                        cols++;
                        factionColonies[e.FactionId] = factionColonies.GetValueOrDefault(e.FactionId) + 1;
                        colonies.Add(ToColony(e, system));
                        break;
                    case BodyKind.Ship:
                        ships++;
                        factionShips[e.FactionId] = factionShips.GetValueOrDefault(e.FactionId) + 1;
                        break;
                }
            }
            systems.Add(new SmSystemRow(summary.SystemId, summary.Name, system.Entities.Count, stars, bodies, cols, ships, jumps));
        }

        var names = galaxy.Stances.GroupBy(s => s.FactionId).ToDictionary(g => g.Key, g => g.First().Name);
        foreach (var o in galaxy.FactionOverviews)
        {
            if (!string.IsNullOrWhiteSpace(o.Faction.Name)) names[o.FactionId] = o.Faction.Name;   // the overview knows every faction's own name
            factionIds.Add(o.FactionId);
        }
        foreach (var s in galaxy.Stances) if (s.FactionId > 0) factionIds.Add(s.FactionId);
        var factions = factionIds
            .Select(id => new SmFactionRow(id, names.TryGetValue(id, out var n) && !string.IsNullOrWhiteSpace(n) ? n : $"Faction {id}",
                factionColonies.GetValueOrDefault(id), factionShips.GetValueOrDefault(id), galaxy.GetFactionOverview(id)?.IsNpc ?? false))
            .ToList();
        colonies.Sort((a, b) => a.FactionId != b.FactionId ? a.FactionId.CompareTo(b.FactionId)
            : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return new SmSnapshotModel(galaxy, systems, factions, colonies);
    }

    private static SmColonyRow ToColony(EntitySnapshot e, IClientSystem system)
    {
        string name = e.GetView<NameView>()?.Name is { Length: > 0 } n ? n : $"Colony {e.Id}";
        var cargo = new List<SmCargoRow>();
        if (e.GetView<CargoStorageView>() is { } storage)
            foreach (var store in storage.Stores)
                foreach (var item in store.Items)
                    cargo.Add(new SmCargoRow(item.CargoId, item.Name, item.ItemKind, item.Units));
        return new SmColonyRow(e.Id, name, e.FactionId, system.SystemId, system.Name, e.GetView<ColonyView>()?.Population ?? 0,
            cargo.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }

    public SmFactionRow? Faction(int id) => Factions.FirstOrDefault(f => f.FactionId == id);

    /// <summary>The name of a faction, or "Faction N" when the snapshot does not name it.</summary>
    public string FactionName(int id) => Faction(id)?.Name ?? $"Faction {id}";

    /// <summary>The system as the existing SM preview map draws it: every star, body and jump point with its position and orbit
    /// at the snapshot's date. Colonies and ships are left out (the map shows the natural system). Null when the system is not in the snapshot.</summary>
    public SmSystemPreview? ToPreview(string systemId)
    {
        var system = _galaxy.GetSystem(systemId);
        if (system == null) return null;
        var map = new List<SmMapEntity>();
        var stars = new List<SmPreviewBody>();
        var bodies = new List<SmPreviewBody>();
        var jumpPoints = new List<SmPreviewJumpPoint>();
        var names = system.Entities.ToDictionary(e => e.Id, e => e.GetView<NameView>()?.Name ?? $"Entity {e.Id}");
        foreach (var e in system.Entities.OrderBy(e => e.Id))
        {
            bool jump = e.HasView<JumpPointView>();
            if (!jump && e.Kind is BodyKind.Colony or BodyKind.Ship or BodyKind.Unknown) continue;
            if (!jump && e.Kind is not (BodyKind.Star or BodyKind.Planet or BodyKind.DwarfPlanet or BodyKind.Moon or BodyKind.Asteroid or BodyKind.Comet)) continue;
            var star = e.GetView<StarView>();
            var body = e.GetView<BodyView>();
            var mv = e.GetView<MassVolumeView>();
            var orbit = e.GetView<OrbitView>();
            map.Add(new SmMapEntity(e.Id, e.Kind, names[e.Id], e.GetView<PositionView>(), orbit, mv, star, body) { IsJumpPoint = jump });
            if (jump) { jumpPoints.Add(new SmPreviewJumpPoint(0, false)); continue; }
            string parent = orbit?.ParentId is int pid && names.TryGetValue(pid, out var pn) ? pn : "";
            var row = new SmPreviewBody(names[e.Id], star != null ? "Star" : body?.BodyType ?? e.Kind.ToString(), parent,
                mv?.MassKg ?? 0, (mv?.RadiusMetres ?? 0) / 1000.0, (orbit?.SemiMajorAxisKm ?? 0) / 1.495978707e8,
                orbit?.Eccentricity ?? 0, body?.SupportsPopulations ?? false);
            (e.Kind == BodyKind.Star ? stars : bodies).Add(row);
        }
        return new SmSystemPreview(Math.Abs(StableId(systemId)), system.Name, system.SystemId, stars, bodies, jumpPoints)
        {
            Date = system.DateTime,
            Map = map,
        };
    }

    private static int StableId(string text)
    {
        unchecked { int h = 17; foreach (char c in text) h = h * 31 + c; return h; }
    }
}
