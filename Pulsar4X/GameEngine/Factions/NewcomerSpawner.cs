using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Movement;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Factions;

/// <summary>How far from the others a newcomer starts, and with what.</summary>
public sealed record NewcomerSettings
{
    /// <summary>Jumps from a player who has only just started.</summary>
    public int MinJumps { get; init; } = 3;
    public int MaxJumps { get; init; } = 10;

    /// <summary>One jump more for each this many points of the other player's <see cref="NewcomerSpawner.AdvancementScore"/>.</summary>
    public int PointsPerJump { get; init; } = 25;

    /// <summary>No newcomer is taken in once the game has this many human factions.</summary>
    public int MaxPlayers { get; init; } = 16;

    public string SpeciesId { get; init; } = "species-human";
    public string ColonyId { get; init; } = "colony-early-earth";

    /// <summary>The body whose air, water, ores and gravity the newcomer's planet is given: the start colony is made for it.</summary>
    public string HomeworldId { get; init; } = CoreIds.EarthBody;
    public int StartingFunds { get; init; } = 1_000_000;

    public string? Validate()
    {
        if (MinJumps < 1 || MaxJumps < MinJumps) return "Newcomer jumps must satisfy 1 <= min <= max.";
        if (PointsPerJump < 1) return "Points per jump must be at least 1.";
        if (MaxPlayers < 1 || MaxPlayers > Game.MaxFactions) return $"Max players must be 1 to {Game.MaxFactions}.";
        return null;
    }
}

/// <summary>A start set aside for a new empire when the game began (<see cref="NewEmpireSpawn.Premades"/>): the star system's id, its
/// homeworld's entity id and the system's name. Saved in <see cref="Game.PremadeStarts"/>; taken off the list when an empire starts there.</summary>
public sealed record PremadeStart(string SystemId, int BodyId, string Name);

/// <summary>A newcomer's start, and how many jumps it is from the nearest player (null with nobody else about).</summary>
public sealed record NewcomerSite(StarSystem System, Entity Body, int? Jumps);

/// <summary>
/// Founds a new player's faction in a running game, in a system nobody holds. Every human faction keeps newcomers off by a number of
/// jumps that grows with how advanced it is, so nobody starts beside an empire.
/// </summary>
public static class NewcomerSpawner
{
    /// <summary>Star systems looked at (and so built) in search of a rocky planet, before giving up.</summary>
    public const int MaxSystemsTried = 40;

    /// <summary>
    /// How advanced a faction is: a point for each tech level and each ship, five for each colony, and for each colony the number of
    /// digits of its population beyond ten thousand. A component design is kept as a tech too; those do not count.
    /// </summary>
    public static int AdvancementScore(Game game, int factionId)
    {
        if (!game.Factions[factionId].TryGetDataBlob<FactionInfoDB>(out var info)) return 0;
        int tech = info.Data.Techs.Values.Where(t => t.Category != "tech-category-designs").Sum(t => t.Level);
        int ships = game.Systems.Sum(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>().Count(e => e.FactionOwnerID == factionId));
        int colonies = 0;
        foreach (var colony in info.Colonies.Where(c => c.IsValid))
        {
            colonies += 5;
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo)) continue;
            for (long people = colonyInfo.Population.Values.Sum() / 10_000; people > 0; people /= 10) colonies++;
        }
        return tech + ships + colonies;
    }

    public static int JumpsFor(int score, NewcomerSettings settings)
        => Math.Min(settings.MaxJumps, settings.MinJumps + score / settings.PointsPerJump);

    /// <summary>
    /// Procedural stars, best first. The best are those that keep every player's distance and no more; then those further out; then,
    /// where the galaxy is too small to keep it, those that come closest to it. Equals go by a hash of the game's seed.
    /// </summary>
    public static IReadOnlyList<int> RankStars(Game game, NewcomerSettings settings)
    {
        var graph = Galaxy(game).Graph;
        var spare = new int[graph.StarCount];
        Array.Fill(spare, int.MaxValue);
        foreach (int player in Players(game))
        {
            int keep = JumpsFor(AdvancementScore(game, player), settings);
            var jumps = JumpsFrom(graph, Homes(game, player));
            foreach (var (star, distance) in jumps)
                if (star >= 0) spare[star] = Math.Min(spare[star], distance - keep);
        }
        ulong root = SeedTree.Root(game.Settings.MasterSeed);
        return Enumerable.Range(0, graph.StarCount)
            .OrderBy(s => spare[s] < 0)
            .ThenBy(s => Math.Abs((long)spare[s]))
            .ThenBy(s => SeedTree.Derive(root, "newcomer", s))
            .ToList();
    }

    /// <summary>
    /// Picks the start, building star systems as it looks: in the best star that has any, the rocky planet whose gravity the
    /// species likes best. Call it between steps (<see cref="MasterTimePulse.BetweenSteps"/>).
    /// </summary>
    public static NewcomerSite FindSite(Game game, NewcomerSettings settings) => FindSite(game, settings, null);

    /// <summary><see cref="FindSite(Game, NewcomerSettings)"/>, passing over the systems in <paramref name="skip"/> as well.</summary>
    public static NewcomerSite FindSite(Game game, NewcomerSettings settings, IReadOnlySet<string>? skip)
    {
        using var scope = game.EnterScope();
        var galaxy = Galaxy(game);
        if (!game.StartingGameData.Species.TryGetValue(settings.SpeciesId, out var blueprint))
            throw new InvalidOperationException($"Unknown species '{settings.SpeciesId}'.");
        var species = SpeciesFactory.CreateDB(blueprint);

        var others = JumpsFrom(galaxy.Graph, Players(game).SelectMany(p => Homes(game, p)));
        int tried = 0;
        foreach (int star in RankStars(game, settings))
        {
            var system = galaxy.Build(star);
            if (IsClaimed(game, system) || skip?.Contains(system.ID) == true) continue;
            if (tried++ == MaxSystemsTried) break;
            Entity? best = null;
            double bestGap = double.MaxValue;
            foreach (var body in system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().OrderBy(b => b.Id))
            {
                if (!body.TryGetDataBlob<SystemBodyInfoDB>(out var info) || info.BodyType != BodyType.Terrestrial || !species.CanSurviveGravityOn(body)) continue;
                double gap = Math.Abs(info.Gravity - species.BaseGravity);
                if (gap < bestGap) (best, bestGap) = (body, gap);
            }
            if (best != null) return new NewcomerSite(system, best, others.TryGetValue(star, out int jumps) ? jumps : null);
        }
        throw new InvalidOperationException("No free star system with a planet to live on was found.");
    }

    /// <summary>Finds the start, makes its planet a homeworld and founds the faction there. Call it between steps.</summary>
    public static (Entity Faction, NewcomerSite Site) Spawn(Game game, string name, NewcomerSettings settings)
    {
        if (!game.StartingGameData.SystemBodies.TryGetValue(settings.HomeworldId, out var homeworld))
            throw new InvalidOperationException($"Unknown body '{settings.HomeworldId}'.");
        var site = FindSite(game, settings);
        using (game.EnterScope())
            SystemBodyFactory.MakeHomeworld(game, site.Body, homeworld);
        var faction = GameSetup.AddHumanFaction(game, name, new string(name.Where(char.IsLetter).Take(3).ToArray()).ToUpperInvariant(),
            settings.StartingFunds, settings.SpeciesId, settings.ColonyId, site.System, site.Body);
        return (faction, site);
    }

    /// <summary>Up to <paramref name="count"/> different starts, best first (fewer when the galaxy runs out). Builds systems as
    /// <see cref="FindSite(Game, NewcomerSettings)"/> does. Call it between steps.</summary>
    public static List<NewcomerSite> FindSites(Game game, NewcomerSettings settings, int count)
    {
        var sites = new List<NewcomerSite>();
        var taken = new HashSet<string>();
        while (sites.Count < count)
        {
            NewcomerSite site;
            try { site = FindSite(game, settings, taken); }
            catch (InvalidOperationException) { break; }
            sites.Add(site);
            taken.Add(site.System.ID);
        }
        return sites;
    }

    /// <summary>
    /// Sets aside <paramref name="count"/> starts for new empires (<see cref="NewEmpireSpawn.Premades"/>): each planet is made a
    /// homeworld now and its system is kept off every later search. Gives how many were set aside. Call it between steps.
    /// </summary>
    public static int ReservePremades(Game game, NewcomerSettings settings, int count)
    {
        if (!game.StartingGameData.SystemBodies.TryGetValue(settings.HomeworldId, out var homeworld))
            throw new InvalidOperationException($"Unknown body '{settings.HomeworldId}'.");
        int made = 0;
        for (; made < count; made++)
        {
            NewcomerSite site;
            try { site = FindSite(game, settings); }
            catch (InvalidOperationException) { break; }
            using (game.EnterScope())
                SystemBodyFactory.MakeHomeworld(game, site.Body, homeworld);
            game.PremadeStarts.Add(new PremadeStart(site.System.ID, site.Body.Id, site.System.NameDB?.DefaultName ?? site.System.ID));
        }
        game.PremadesSetAside = true;
        return made;
    }

    static LazyGalaxy Galaxy(Game game)
        => game.Galaxy ?? throw new InvalidOperationException("This game has no galaxy to place a newcomer in.");

    static IEnumerable<int> Players(Game game) => game.Factions.Keys.Where(game.IsHumanFaction).OrderBy(id => id);

    /// <summary>The graph ids of the systems a player lives in: where it has colonies, or else ships.</summary>
    static HashSet<int> Homes(Game game, int factionId)
    {
        HashSet<int> With<T>() where T : BaseDataBlob
            => game.Systems.Where(s => s.GetAllEntitiesWithDataBlob<T>().Any(e => e.FactionOwnerID == factionId))
                .Select(Galaxy(game).GraphIdOf).OfType<int>().ToHashSet();
        var homes = With<ColonyInfoDB>();
        return homes.Count > 0 ? homes : With<ShipInfoDB>();
    }

    /// <summary>Some faction, a player's or not, has a colony, a ship or a nest there, or a player has already found it: its planets are
    /// no longer ours to change. A start set aside for a new empire is passed over too.</summary>
    static bool IsClaimed(Game game, StarSystem system)
        => system.GetAllEntitiesWithDataBlob<PositionDB>().Any(e => game.Factions.ContainsKey(e.FactionOwnerID))
            || Players(game).Any(p => game.Factions[p].TryGetDataBlob<FactionInfoDB>(out var info) && info.KnownSystems.Contains(system.ID))
            || game.PremadeStarts.Any(p => p.SystemId == system.ID);

    static Dictionary<int, int> JumpsFrom(GalaxyGraph graph, IEnumerable<int> starts)
    {
        var jumps = starts.Distinct().ToDictionary(s => s, _ => 0);
        var queue = new Queue<int>(jumps.Keys);
        while (queue.TryDequeue(out int at))
            foreach (int next in graph.LinksOf(at))
                if (jumps.TryAdd(next, jumps[at] + 1)) queue.Enqueue(next);
        return jumps;
    }
}
