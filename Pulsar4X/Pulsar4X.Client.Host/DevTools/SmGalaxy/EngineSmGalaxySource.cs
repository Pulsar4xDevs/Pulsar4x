using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Client.Host;

/// <summary>
/// The SM galaxy browser's view of the live game's <see cref="LazyGalaxy"/>. Read-only: it reads the immutable graph and
/// the galaxy's locked built/pending sets, never builds anything, never draws from a game stream and never takes an id.
/// A preview is made from a copy of the save in a separate, collectible load context (<see cref="SmSystemPreviewIsolation"/>).
/// </summary>
public sealed class EngineSmGalaxySource : ISmGalaxySource
{
    readonly Func<Game?> _game;
    readonly Func<string?> _modsPath;
    readonly Func<long> _clock;

    // Names learned from finished previews, per graph (the graph never changes for a game). Unbuilt stars nobody has
    // previewed show as "Star <id>". Previews finish on a worker thread, hence the concurrent map.
    GalaxyGraph? _cachedGraph;
    ConcurrentDictionary<int, string> _previewNames = new();
    volatile SmGalaxySnapshot? _snapshot;
    long _snapshotAt;

    public const long RefreshMs = 1000;

    public EngineSmGalaxySource(Func<Game?> game, Func<string?>? modsPath = null, Func<long>? clock = null)
    {
        _game = game;
        _modsPath = modsPath ?? (() => GameSetup.ModsPath);
        _clock = clock ?? (() => Environment.TickCount64);
    }

    public SmGalaxySnapshot? Snapshot()
    {
        var game = _game();
        var galaxy = game?.Galaxy;
        if (game == null || galaxy?.Graph == null) return null;
        if (_snapshot != null && ReferenceEquals(_cachedGraph, galaxy.Graph) && _clock() - _snapshotAt < RefreshMs)
            return _snapshot;
        _snapshot = Build(game, galaxy);
        _snapshotAt = _clock();
        return _snapshot;
    }

    SmGalaxySnapshot Build(Game game, LazyGalaxy galaxy)
    {
        var graph = galaxy.Graph;
        if (!ReferenceEquals(graph, _cachedGraph))
        {
            _cachedGraph = graph;
            _previewNames = new ConcurrentDictionary<int, string>();
        }

        var built = new HashSet<int>(galaxy.BuiltIds);
        var pending = new HashSet<int>(galaxy.PendingBuildIds);
        var stars = new List<SmGalaxyStar>(graph.StarCount + graph.Anchors.Count);
        int? home = null;

        foreach (var anchor in graph.Anchors)
        {
            bool isBuilt = built.Contains(anchor.Id);
            var system = isBuilt ? SafeSystemFor(galaxy, anchor.Id) : null;
            stars.Add(new SmGalaxyStar(anchor.Id, system?.NameDB?.DefaultName ?? anchor.Name, isBuilt, pending.Contains(anchor.Id),
                IsAnchor: true, anchor.IsStartingSystem, graph.LinksOf(anchor.Id), system?.ID ?? (isBuilt ? anchor.Name : null)));
            if (anchor.Name == "system-sol") home = anchor.Id;
        }
        home ??= graph.Anchors.FirstOrDefault(a => a.IsStartingSystem)?.Id;

        for (int id = 0; id < graph.StarCount; id++)
        {
            bool isBuilt = built.Contains(id);
            var system = isBuilt ? SafeSystemFor(galaxy, id) : null;
            string name = system?.NameDB?.DefaultName ?? (_previewNames.TryGetValue(id, out var seen) ? seen : UnbuiltName(id));
            stars.Add(new SmGalaxyStar(id, name, isBuilt, pending.Contains(id), IsAnchor: false, IsStartingSystem: false,
                graph.LinksOf(id), system?.ID, graph.TargetLinks(id)));
        }

        return new SmGalaxySnapshot(stars, home, game.Settings.MasterSeed, graph.Settings.ToString());
    }

    /// <summary>How an unbuilt star nobody has previewed is listed. Its real name only exists once it is generated.</summary>
    public static string UnbuiltName(int star) => $"Star {star}";

    // SystemFor scans game.Systems, which the simulation thread can grow between steps. A failed read just shows the
    // "Star <id>" name until the next refresh.
    static StarSystem? SafeSystemFor(LazyGalaxy galaxy, int id)
    {
        try { return galaxy.SystemFor(id); }
        catch (InvalidOperationException) { return null; }
    }

    public Task<SmSystemPreview>? BeginPreview(int starId, out string? refusal)
    {
        var game = _game();
        var galaxy = game?.Galaxy;
        refusal = null;
        if (game == null || galaxy?.Graph == null) { refusal = "This game has no lazy galaxy."; return null; }
        if (!galaxy.Graph.Contains(starId)) { refusal = "No such star."; return null; }
        if (starId < 0) { refusal = "Anchored systems are built by game setup."; return null; }
        if (galaxy.IsBuilt(starId)) { refusal = "Already built."; return null; }
        if (game.TimePulse.IsRunning) { refusal = "Pause time first: the preview copies the game while nothing is running."; return null; }

        // The copy is the save text, read on this thread while time is stopped. Everything after this works on the
        // text only, in its own load context, off the UI thread.
        string save = Game.Save(game);
        string modsPath = _modsPath() ?? GameSetup.DefaultModsPath;
        var names = _previewNames;
        return Task.Run(() =>
        {
            var preview = SmSystemPreviewIsolation.Generate(save, modsPath, starId);
            names[starId] = preview.Name; // the list shows the real name from now on
            _snapshot = null;
            return preview;
        });
    }
}
