using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.JumpPoints;
using Pulsar4X.Names;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Galaxy;

/// <summary>An anchored system as saved: what was asked for and which attempt placed it.</summary>
public sealed class AnchorRecord
{
    public string Name { get; set; } = "";
    public bool IsStartingSystem { get; set; }
    public int Links { get; set; } = 1;
    public int Attempt { get; set; }
    /// <summary>Blueprint override (null in saves made before it existed, which is the same as none).</summary>
    public string? JumpsFrom { get; set; }
    public int? Jumps { get; set; }
}

/// <summary>A survey hit on a stub jump point: the far side is revealed once the target system is built.</summary>
public sealed class PendingReveal
{
    public int FactionId { get; set; }
    public int JumpPointId { get; set; }
    public DateTime At { get; set; }
}

/// <summary>
/// The game's lazy galaxy: the <see cref="GalaxyGraph"/> (recomputed from the seed, never saved), which graph ids have a
/// built system, and the builds and reveals waiting for the main thread. Systems are built only when something enters
/// them or a survey needs them, always on the main thread between steps (<see cref="RunPendingBuilds"/>), in ascending
/// graph-id order. See docs/design/determinism.md.
/// </summary>
[JsonObject(MemberSerialization.OptIn)]
public sealed class LazyGalaxy
{
    [JsonProperty]
    public int GeneratorVersion { get; private set; } = GalaxyGraph.GeneratorVersion;

    [JsonProperty]
    public GalaxyGraphSettings Settings { get; private set; } = new();

    [JsonProperty]
    public List<AnchorRecord> AnchorRecords { get; private set; } = new();

    /// <summary>Graph id to the built system's ManagerID.</summary>
    [JsonProperty]
    SortedDictionary<int, string> _built = new();

    [JsonProperty]
    SortedSet<int> _pendingBuilds = new();

    [JsonProperty]
    List<PendingReveal> _pendingReveals = new();

    [JsonIgnore]
    public GalaxyGraph Graph { get; private set; } = null!;

    [JsonIgnore]
    Game _game = null!;

    readonly object _lock = new();

    [JsonConstructor]
    LazyGalaxy() { }

    /// <summary>A new galaxy for <paramref name="game"/>; places the anchored systems but builds nothing.</summary>
    public static LazyGalaxy Create(Game game, GalaxyGraphSettings settings, IEnumerable<AnchorRequest> anchors)
    {
        var galaxy = new LazyGalaxy { Settings = settings.Clone(), _game = game };
        galaxy.Graph = new GalaxyGraph(game.Settings.MasterSeed, galaxy.Settings, anchors);
        foreach (var anchor in galaxy.Graph.Anchors)
        {
            var request = anchors.First(r => r.Name == anchor.Name);
            galaxy.AnchorRecords.Add(new AnchorRecord
            {
                Name = anchor.Name, IsStartingSystem = anchor.IsStartingSystem, Links = request.Links, Attempt = anchor.Attempt,
                JumpsFrom = request.JumpsFrom, Jumps = request.Jumps,
            });
        }
        return galaxy;
    }

    /// <summary>
    /// After a load: refuses a save made by another generator version, then recomputes the graph from the seed and the
    /// saved settings and checks the anchored systems land where they did.
    /// </summary>
    internal void AfterLoad(Game game)
    {
        if (GeneratorVersion != GalaxyGraph.GeneratorVersion)
            throw new UnsupportedSaveException(
                $"This save's galaxy was made by galaxy generator version {GeneratorVersion}, and this build has version {GalaxyGraph.GeneratorVersion}. The unexplored part of the galaxy would come out different, so the save cannot be loaded.");
        _game = game;
        Graph = new GalaxyGraph(game.Settings.MasterSeed, Settings,
            AnchorRecords.Select(r => new AnchorRequest(r.Name, r.IsStartingSystem, r.Links, r.JumpsFrom, r.Jumps)));
        foreach (var record in AnchorRecords)
            if (Graph.Anchor(record.Name).Attempt != record.Attempt)
                throw new UnsupportedSaveException(
                    $"This save's galaxy does not match this build: anchored system {record.Name} would be placed differently.");
    }

    /// <summary>The graph id of a built system, or null when the system is not part of the galaxy graph.</summary>
    public int? GraphIdOf(StarSystem system)
    {
        lock (_lock)
            foreach (var (id, managerId) in _built)
                if (managerId == system.ManagerID) return id;
        return null;
    }

    /// <summary>The built system for a graph id, or null when it is not built yet.</summary>
    public StarSystem? SystemFor(int graphId)
    {
        string? managerId;
        lock (_lock)
            if (!_built.TryGetValue(graphId, out managerId)) return null;
        return _game.Systems.FirstOrDefault(s => s.ManagerID == managerId);
    }

    public bool IsBuilt(int graphId)
    {
        lock (_lock) return _built.ContainsKey(graphId);
    }

    /// <summary>Graph ids with a built system, ascending.</summary>
    public IReadOnlyList<int> BuiltIds
    {
        get { lock (_lock) return _built.Keys.ToList(); }
    }

    /// <summary>Graph ids waiting to be built, ascending.</summary>
    public IReadOnlyList<int> PendingBuildIds
    {
        get { lock (_lock) return _pendingBuilds.ToList(); }
    }

    /// <summary>Asks for a system to be built at the next step boundary. Safe from any thread.</summary>
    public void RequestBuild(int graphId)
    {
        if (!Graph.Contains(graphId)) throw new ArgumentOutOfRangeException(nameof(graphId));
        lock (_lock)
            if (!_built.ContainsKey(graphId))
                _pendingBuilds.Add(graphId);
    }

    /// <summary>A faction found a stub jump point: build its target and reveal the far side then. Safe from any thread.</summary>
    internal void RequestReveal(int factionId, Entity jumpPoint, int targetStarId, DateTime at)
    {
        lock (_lock)
            _pendingReveals.Add(new PendingReveal { FactionId = factionId, JumpPointId = jumpPoint.Id, At = at });
        RequestBuild(targetStarId);
    }

    /// <summary>
    /// Builds every requested system, in ascending graph-id order, then applies the reveals that were waiting on them.
    /// Main thread only, between steps: builds take ids from the game counter, never from a system's id block or stream.
    /// </summary>
    public void RunPendingBuilds()
    {
        List<int> ids;
        lock (_lock)
        {
            if (_pendingBuilds.Count == 0 && _pendingReveals.Count == 0) return;
            ids = _pendingBuilds.ToList();
            _pendingBuilds.Clear();
        }
        foreach (int id in ids)
            if (!IsBuilt(id))
                Build(id);

        List<PendingReveal> reveals;
        lock (_lock)
        {
            reveals = _pendingReveals.OrderBy(r => r.FactionId).ThenBy(r => r.JumpPointId).ToList();
            _pendingReveals.Clear();
        }
        foreach (var reveal in reveals)
            if (_game.GlobalManager.TryGetGlobalEntityById(reveal.JumpPointId, out var jumpPoint))
                JumpPointReveal.RevealFarSide(_game, reveal.FactionId, jumpPoint, reveal.At);
    }

    /// <summary>Builds the system of procedural star <paramref name="star"/> now and links it in. Main thread only.</summary>
    internal StarSystem Build(int star)
    {
        if (star < 0) throw new InvalidOperationException("Anchored systems are built by game setup.");
        var existing = SystemFor(star);
        if (existing != null) return existing;
        ulong root = SeedTree.Root(_game.Settings.MasterSeed);
        string name = NameFactory.GetSystemName(_game, new Pcg32Random(SeedTree.Derive(root, "star-name", star)));
        int seed = SeedTree.ToInt(Graph.SystemSeed(star));
        var system = _game.GalaxyGen.GenerateSystem(_game, name, seed);
        Attach(system, star);
        ThrumbroodStart.SeedNestsAt(_game, system, star);
        return system;
    }

    /// <summary>
    /// Records <paramref name="system"/> as graph id <paramref name="graphId"/>, gives it one jump point per link and
    /// links each one whose far end is already built. The rest stay stubs until their target is built.
    /// </summary>
    internal void Attach(StarSystem system, int graphId)
    {
        lock (_lock)
        {
            if (_built.ContainsKey(graphId))
                throw new InvalidOperationException($"Graph id {graphId} is already built.");
            _built[graphId] = system.ManagerID;
            _pendingBuilds.Remove(graphId);
        }

        foreach (int other in Graph.LinksOf(graphId))
        {
            var jumpPoint = JPFactory.CreateGraphJumpPoint(system, other, Graph.JumpPointSeed(graphId, other));
            if (jumpPoint == null) continue;
            var otherSystem = SystemFor(other);
            if (otherSystem == null) continue;
            var farSide = otherSystem.GetAllEntitiesWithDataBlob<JumpPointDB>()
                .FirstOrDefault(e => (e.TryGetDataBlob<JumpPointDB>(out var jumpPointDB) ? jumpPointDB : throw new KeyNotFoundException(nameof(JumpPointDB))).TargetStarId == graphId);
            if (farSide != null)
                JPFactory.LinkJumpPoints(jumpPoint, farSide);
        }
    }
}
