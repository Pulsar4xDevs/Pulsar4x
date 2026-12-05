using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Colonies;
using Pulsar4X.Engine.Api;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Menus;

namespace Pulsar4X.Client.Host;

/// <summary>
/// The host's implementation of the game-lifecycle seam: all the engine work of creating,
/// loading and saving games (mod loading, factories, faction/species/colony setup) lives here,
/// in the composition root. After bringing a game up it hands the UI an engine-free
/// <see cref="GameActivation"/>.
/// </summary>
public sealed class GameLifecycle : IGameLifecycle, IDesignDataProvider
{
    private readonly GlobalUIState _state;
    private ModDataStore _modDataStore = new ();

    private Game? _game;
    private EngineGameServer? _server;
    private IGameClient? _client;
    private Entity? _playerFaction;

    // Multiplayer: the remote client (when joined) and the designer replica projected by the server.
    private Pulsar4X.Api.Clients.MultiplayerAdapter? _remote;
    private (FactionInfoDB Info, FactionTechDB Techs)? _remoteDesignData;

    /// <summary>The lifecycle instance the composition root built, for the host's dev tools —
    /// their window into the live engine objects the UI library no longer exposes.</summary>
    public static GameLifecycle? Instance { get; private set; }

    public GameLifecycle(GlobalUIState state)
    {
        // Ensure the composition root only constructs one lifecycle, so Instance is well-defined for the dev tools.
        Debug.Assert(Instance is null, "GameLifecycle constructed more than once; Instance would be overwritten.");

        _state = state;
        Instance = this;
        ModsState.RefreshModsList(PulsarMainWindow.ModsPath);
        // Unsaved local games autosave next to the player's Saves folder; the engine does not know that path.
        GameAutosaver.UserSavesFolder = FileDialogLocations.DefaultSavesFolder();
    }

    /// <summary>The running engine game; dev tooling only.</summary>
    public Game? Game => _game;

    /// <summary>The engine entity of the faction this session is bound to; dev tooling only.</summary>
    public Entity? Faction
        => _game != null && _game.Factions.TryGetValue(_state.FactionId, out var faction) ? faction : null;

    /// <summary>The engine star system the UI is looking at; dev tooling only.</summary>
    public StarSystem? SelectedSystem
        => _game?.Systems.FirstOrDefault(s => s.ID.Equals(_state.SelectedStarSystemId));

    /// <summary>The selected system wrapped for the dev-tool windows; dev tooling only.</summary>
    public SystemState? SelectedSystemState
        => SelectedSystem is { } system ? new SystemState(system) : null;

    public IReadOnlyList<ModOption> GetAvailableMods()
        => ModsState.AvailableMods
            .Select(m => new ModOption(m.Mod.ModName, m.Mod.Namespace, m.Mod.Version, m.ManifestHash, m.Path,
                ModsState.IsModEnabled.TryGetValue(m.Mod.Namespace, out bool enabled) && enabled))
            .ToList();

    public IReadOnlyList<ScenarioOption> GetAvailableScenarios()
    {
        var discovered = new ModLoader().DiscoverScenarios(ScenarioRoots(ModsState.AvailableMods.Select(m => m.Path)));
        return discovered.Values
            .OrderBy(s => s.Namespace, StringComparer.Ordinal)
            .Select(s => new ScenarioOption(
                s.Namespace,
                s.ScenarioName,
                s.Description,
                s.DefaultEnabled,
                s.RequiredMods ?? new List<string>(),
                Path.Combine(s.ScenarioDirectory, "scenarioInfo.json")))
            .ToList();
    }

    public NewGameCatalog LoadMods(
        IReadOnlyList<string> modManifestPaths,
        string? scenarioId = null,
        string? scenarioManifestPath = null)
    {
        // Load into a fresh store and keep it only if every mod and the start scenario load, so a
        // failed attempt never leaves a half-loaded set behind. Dependencies are pulled in and loaded
        // first, then the chosen scenario (or the default among those whose RequiredMods are loaded).
        var modDataStore = LoadModStore(
            modManifestPaths, ModsState.AvailableMods.Select(m => m.Path), scenarioId, scenarioManifestPath);
        _modDataStore = modDataStore;

        return BuildCatalog(_modDataStore);
    }

    /// <summary>Loads the mods (and the mods they depend on, found among
    /// <paramref name="availableManifestPaths"/>) into a fresh store, then the chosen
    /// scenario and the system packs it includes. When neither <paramref name="scenarioId"/> nor
    /// <paramref name="scenarioManifestPath"/> is given, the default among discovered
    /// scenarios whose RequiredMods are loaded is applied. A store with no qualifying
    /// scenario loads no scenario.</summary>
    internal static ModDataStore LoadModStore(
        IEnumerable<string> modManifestPaths,
        IEnumerable<string> availableManifestPaths,
        string? scenarioId = null,
        string? scenarioManifestPath = null)
        => GameSetup.LoadModStore(modManifestPaths, availableManifestPaths, scenarioId, scenarioManifestPath);

    /// <summary>Scenario folders next to the folders that contain the given mod manifests,
    /// existing ones only, each once.</summary>
    internal static List<string> ScenarioRoots(IEnumerable<string> modManifestPaths) => GameSetup.ScenarioRoots(modManifestPaths);

    /// <summary>System pack folders next to the folders that contain the given mod manifests,
    /// existing ones only, each once.</summary>
    internal static List<string> SystemRoots(IEnumerable<string> modManifestPaths) => GameSetup.SystemRoots(modManifestPaths);

    internal static NewGameCatalog BuildCatalog(ModDataStore data)
    {
        var systems = new List<CatalogSystemOption>();
        var includedSystemIds = new List<string>();
        foreach (var (id, system) in data.Systems)
        {
            var startingBodies = data.SystemBodies
                .Where(kvp => kvp.Value.CanStartHere && system.Bodies.Contains(kvp.Key))
                .Select(kvp => new CatalogOption(kvp.Key, kvp.Value.Name))
                .ToList();
            systems.Add(new CatalogSystemOption(id, system.Name, startingBodies));
            if (data.LoadedSystems.Contains(system.ModNamespace))
                includedSystemIds.Add(id);
        }

        CatalogDefaultStart? defaultStart = null;
        if (data.ScenarioDefaultStart != null)
        {
            var start = data.ScenarioDefaultStart;
            defaultStart = new CatalogDefaultStart(
                start.Species,
                start.Colony,
                start.System,
                start.Body,
                start.Theme,
                start.StartingFunds,
                start.MaxSystems,
                start.EleStart,
                start.FactionName,
                start.FactionAbbreviation);
        }

        return new NewGameCatalog(
            data.Species.Where(kvp => kvp.Value.Playable)
                .Select(kvp => new CatalogOption(kvp.Key, kvp.Value.Name)).ToList(),
            data.Themes.Select(kvp => new CatalogOption(kvp.Key, kvp.Value.Name)).ToList(),
            data.Colonies
                .Where(kvp => string.IsNullOrEmpty(kvp.Value.OwnerFaction) && string.IsNullOrEmpty(kvp.Value.Body))
                .Select(kvp => new CatalogOption(kvp.Key, kvp.Value.Name)).ToList(),
            systems,
            defaultStart,
            data.ScenarioNamespace)
        {
            IncludedSystemIds = includedSystemIds
        };
    }

    public GameActivation? CreateNewGame(NewGameRequest request)
    {
        // Reload the requested mod set so creation is self-contained (Quickstart and a re-entered
        // wizard both pass through here with their own paths).
        LoadMods(request.ModManifestPaths, request.ScenarioId, request.ScenarioManifestPath);

        var result = CreateGameCore(_modDataStore, request);
        if (result == null) return null;

        var (game, playerFaction, startingSystem, startingBody) = result.Value;
        return Activate(game, playerFaction, startingSystem.ManagerID, startingBody);
    }

    public HostedGameResult CreateGameForHosting(NewGameRequest request, string savePath)
    {
        // Creating a game resets the engine's process-wide state, so leave whatever this client had open first.
        _state.ClearGameState();
        _remote?.Remote.Dispose();
        _server?.Dispose();
        _server = null; _game = null; _client = null; _playerFaction = null;
        _remote = null; _remoteDesignData = null;

        LoadMods(request.ModManifestPaths, request.ScenarioId, request.ScenarioManifestPath);
        var result = CreateGameCore(_modDataStore, request);
        if (result == null)
            return new HostedGameResult(false, "Could not create the game: the chosen system and starting location were not found.", null);

        // Written and dropped: the server child loads it, and this client never runs it (or shows any of it).
        var (game, faction, _, _) = result.Value;
        game.LastSaveGitHash = AssemblyInfo.GetGitHash();
        var dir = Path.GetDirectoryName(Path.GetFullPath(savePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        Game.SaveToFile(game, savePath);

        var humans = new List<int> { faction.Id };
        humans.AddRange(game.AdditionalHumanFactionIds.Where(id => id != faction.Id).OrderBy(id => id));
        return new HostedGameResult(true, null, new Pulsar4X.Client.Hosting.SaveHumanFactions(faction.Id, humans));
    }

    public GameActivation? Quickstart(int masterSeed, NewGameGalaxyOptions? galaxy = null, int? galaxySize = null)
    {
        var defaultEnabled = ModsState.AvailableMods
            .Where(m => ModsState.IsModEnabled.TryGetValue(m.Mod.Namespace, out bool on) && on)
            .ToList();
        var enabledNamespaces = new HashSet<string>(defaultEnabled.Select(m => m.Mod.Namespace));
        var scenario = GetAvailableScenarios()
            .Where(s => s.DefaultEnabled && s.RequiredMods.All(ns => enabledNamespaces.Contains(ns)))
            .OrderBy(s => s.Id, StringComparer.Ordinal)
            .FirstOrDefault();

        var modManifestPaths = defaultEnabled.Select(m => m.Path).ToList();
        if (scenario != null)
        {
            foreach (var ns in scenario.RequiredMods)
            {
                var mod = ModsState.AvailableMods.FirstOrDefault(m => m.Mod.Namespace == ns);
                if (mod != null && !modManifestPaths.Contains(mod.Path))
                    modManifestPaths.Add(mod.Path);
            }
        }

        var catalog = LoadMods(modManifestPaths, scenario?.Id);
        // The seed the new-game screen shows (its default, or what the player typed or rerolled there).
        var request = BuildQuickstartRequest(modManifestPaths, catalog, masterSeed);
        // ...and its galaxy settings, when the screen was opened.
        request = request with { Galaxy = galaxy, MaxSystems = galaxySize ?? request.MaxSystems };

        var result = CreateGameCore(_modDataStore, request);
        if (result == null)
            throw new InvalidOperationException(
                "Quickstart: could not create the game: the starting system or body was not found.");

        var (game, playerFaction, system, startingBody) = result.Value;
        return Activate(game, playerFaction, system.ManagerID, startingBody);
    }

    /// <summary>Builds the quickstart NewGameRequest from the catalog's DefaultStart.
    /// Throws with a player-facing message when the catalog has nothing a quickstart
    /// game can start from, or when that DefaultStart is incomplete.</summary>
    internal static NewGameRequest BuildQuickstartRequest(
        IReadOnlyList<string> modManifestPaths,
        NewGameCatalog catalog,
        int masterSeed)
    {
        if (catalog.Species.Count == 0)
            throw new InvalidOperationException("Quickstart: the loaded mods have no playable species.");

        if (catalog.Colonies.Count == 0)
            throw new InvalidOperationException("Quickstart: the loaded mods have no colonies.");

        if (!catalog.Systems.Any(system => system.StartingBodies.Count > 0))
            throw new InvalidOperationException("Quickstart: the loaded mods have no startable systems.");

        var start = catalog.DefaultStart;
        return NewGameRequests.FromDefaultStart(
            catalog,
            modManifestPaths,
            start?.FactionName ?? "",
            start?.FactionAbbreviation ?? "",
            masterSeed);
    }

    public GameActivation? LoadGame(string filePath)
    {
        Entity? faction = null;
        string? systemId = null;
        // A gzip save or an older plain-json one.
        var loadedGame = Game.LoadFromFile(filePath, candidate =>
        {
            faction = RequireHumanFaction(candidate, out var known);
            systemId = known;
        });

        _state.ClearGameState();
        SetGame(loadedGame);
        BindFaction(faction!, setAsPlayer: true);

        return new GameActivation(systemId!);
    }

    public void SaveGame(string filePath)
    {
        if (_game == null) return;

        if (_game.TimePulse.IsRunning)
        {
            _game.TimePulse.PauseTime();
            _game.TimePulse.WaitUntilStopped();
        }

        // Update the save git hash
        _game.LastSaveGitHash = AssemblyInfo.GetGitHash();

        // Streamed as gzip-compressed json, without the whole save in memory as one string.
        Game.SaveToFile(_game, filePath);
    }

    private static Entity RequireHumanFaction(Game game, out string systemId)
    {
        systemId = "";
        if (!game.Factions.TryGetValue(game.LocalHumanFactionId, out var faction))
            throw new InvalidOperationException("This save has no human faction.");

        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.KnownSystems.Count == 0)
            throw new InvalidOperationException("This faction has no known system.");

        string known = info.KnownSystems[0];
        if (game.Systems.All(system => system.ID != known))
            throw new InvalidOperationException("This faction's system is not in the save.");

        systemId = known;

        return faction;
    }

    public void SetGameMasterMode(bool enabled)
    {
        if (_game == null) return;

        if (enabled)
            BindFaction(_game.GameMasterFaction, setAsPlayer: false);
        else if (_playerFaction != null)
            BindFaction(_playerFaction, setAsPlayer: false);
    }

    public GameRules? GetGameRules()
        => _game == null
            ? null
            : new GameRules(
                _game.Settings.EnableMultiThreading,
                _game.Settings.EnforceSingleThread,
                _game.Settings.UseRelativeVelocity,
                _game.Settings.StrictNewtonion);

    public void ApplyGameRules(GameRules rules)
    {
        if (_game == null) return;

        _game.Settings.EnableMultiThreading = rules.EnableMultiThreading;
        _game.Settings.EnforceSingleThread = rules.EnforceSingleThread;
        _game.Settings.UseRelativeVelocity = rules.UseRelativeVelocity;
        _game.Settings.StrictNewtonion = rules.StrictNewtonion;
    }

    public IReadOnlyList<AutosaveListEntry> ListAutosaves(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return Array.Empty<AutosaveListEntry>();
        try
        {
            return GameAutosaver.List(folder)
                .Select(f => new AutosaveListEntry(f.Path, f.BaseName, f.Slot, f.WrittenUtc))
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Array.Empty<AutosaveListEntry>();
        }
    }

    public AutosaveSettings? GetAutosaveSettings()
        => _game == null || IsRemote ? null : _game.Autosave;

    public string? ApplyAutosaveSettings(AutosaveSettings settings)
    {
        if (_game == null || IsRemote)
            return "Autosave settings can be changed on a local game only.";
        if (settings.Validate() is { } error)
            return error;
        _game.Autosave = settings;
        return null;
    }

    public AutosaveNoticeState? PeekAutosaveLastResult()
    {
        if (_game == null || IsRemote) return null;
        var r = _game.Autosaver.LastResult;
        return r == null ? null : new AutosaveNoticeState(r.Success, r.Path, r.Slot, r.GameDate, r.Error);
    }

    public bool IsRemote => _remote != null;

    public Task<LobbyInfo?> GetLobbyAsync(string host, int port)
    {
        using var probe = new Pulsar4X.Api.Clients.RemoteGameServer(host, port);
        return probe.GetLobbyAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
    }

    public JoinResult JoinServer(JoinServerRequest request)
    {
        Pulsar4X.Api.Clients.MultiplayerAdapter? remote = null;
        JoinResult Fail(string why)
        {
            remote?.Remote.Dispose();
            return new JoinResult(false, why, null);
        }

        try
        {
            // The same hash the server computes over its own mods folder; a mismatch is refused there.
            string hash = ModManifestHasher.ComputeForModsDirectory(PulsarMainWindow.ModsPath);
            remote = new Pulsar4X.Api.Clients.MultiplayerAdapter(request.Host, request.Port);
            var connectTask = remote.ConnectAsync(new ConnectRequest
            {
                PlayerName = request.PlayerName,
                FactionId = request.FactionId,
                Credential = request.Token,
                ModManifestHash = hash,
            });
            if (!connectTask.Wait(TimeSpan.FromSeconds(10))) return Fail("The server did not answer.");
            var result = connectTask.Result;
            if (result is not { Success: true }) return Fail(result?.FailureReason ?? "The server refused the connection.");

            // The server pushes the initial state right after connect; wait briefly for it so the UI opens on a system.
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (remote.Galaxy.KnownSystems.Count == 0 && DateTime.UtcNow < deadline)
            {
                remote.Update();
                Thread.Sleep(50);
            }
            if (remote.Galaxy.KnownSystems.Count == 0) return Fail("The server sent no game state.");
            string systemId = remote.Galaxy.KnownSystems.First().SystemId;

            // Leave any local game behind, then bind the UI to the remote client.
            _state.ClearGameState();
            _server?.Dispose();
            _server = null; _game = null; _client = null; _playerFaction = null;
            _remote = remote;
            _remoteDesignData = null;
            remote.EventReceived += e =>
            {
                if (e.Type is GameEventType.ComponentDesignsChanged or GameEventType.ResearchChanged)
                    _remoteDesignData = null;
            };
            _state.OnGameClientBound(remote, result.Game);
            return new JoinResult(true, null, new GameActivation(systemId));
        }
        catch (Exception ex)
        {
            return Fail(ex.InnerException?.Message ?? ex.Message);
        }
    }

    public bool TryGetDesignData(out FactionInfoDB info, out FactionTechDB techs)
    {
        info = null!;
        techs = null!;
        if (_remote != null)
        {
            // Rule 1: a remote client never sees live DataBlobs; it gets the server's projection, cached
            // until the server says the faction's research or designs changed.
            if (_remoteDesignData == null && _state.GameClient is { } rc
                && _remote.Remote.GetDesignDataSnapshot(rc.Session) is { } snapshot)
                _remoteDesignData = DesignDataProjection.Materialize(snapshot);
            if (_remoteDesignData is not { } replica) return false;
            (info, techs) = replica;
            return true;
        }
        if (_server == null || _state.GameClient is not { } client) return false;
        if (_server.GetFactionDesignData(client.Session) is not { } data) return false;

        (info, techs) = data;
        return true;
    }

    private void SetGame(Game game)
    {
        _server?.Dispose();
        _game = game;
        _server = new EngineGameServer(game);
        _client = ClientFactory.CreateLocalClient(_server);
        _playerFaction = null;
        _remote = null;
        _remoteDesignData = null;
    }

    /// <summary>Connects the game's client session to the faction and hands it to the UI.
    /// Rebinding (e.g. game-master toggle) reconnects the same client.</summary>
    private void BindFaction(Entity faction, bool setAsPlayer)
    {
        if (_client == null) throw new InvalidOperationException("No game is loaded.");

        if (setAsPlayer)
            _playerFaction = faction;

        // The trusted host presents the SM credential so it can bind to the GameMaster for SM mode.
        string? credential = faction == _game?.GameMasterFaction ? ConnectRequest.SpaceMasterCredential : null;
        var connect = _client.ConnectAsync(new ConnectRequest { PlayerName = "Player", FactionId = faction.Id, Credential = credential }).Result;
        _state.OnGameClientBound(_client, connect?.Game);
    }

    /// <summary>Binds the freshly created game to the UI state (faction + game client) and
    /// describes the rest engine-free.</summary>
    private GameActivation Activate(Game game, Entity playerFaction, string systemId, Entity startingBody)
    {
        _state.ClearGameState();
        SetGame(game);
        BindFaction(playerFaction, setAsPlayer: true);

        Vec3? cameraPos = null;
        if (startingBody.TryGetDataBlob<PositionDB>(out var position))
        {
            var absolute = position.AbsolutePosition;
            cameraPos = new Vec3(absolute.X, absolute.Y, absolute.Z);
        }

        return new GameActivation(systemId)
        {
            CameraPositionM = cameraPos,
            CameraZoom = 2_245_000f,
        };
    }

    /// <summary>The new-game screen's galaxy options as engine settings; null keeps the engine defaults.</summary>
    internal static Pulsar4X.Galaxy.GalaxyGraphSettings? ToGalaxySettings(NewGameGalaxyOptions? options)
    {
        if (options == null) return null;
        return new Pulsar4X.Galaxy.GalaxyGraphSettings
        {
            Shape = Enum.TryParse<Pulsar4X.Galaxy.GalaxyShape>(options.Shape, out var shape) ? shape : Pulsar4X.Galaxy.GalaxyShape.Disc,
            MinLinks = options.MinLinks,
            MaxLinks = options.MaxLinks,
            AverageLinks = options.AverageLinks,
            MinStartSeparationJumps = options.MinStartSeparationJumps,
            MaxStartSeparationJumps = options.MaxStartSeparationJumps,
            StartingSystemLinks = options.StartingSystemLinks,
        };
    }

    /// <summary>Creates the game through the engine's <see cref="GameSetup.Create"/>, stamped with this build's git hash.</summary>
    internal static (Game game, Entity faction, StarSystem system, Entity body)? CreateGameCore(
        ModDataStore modDataStore, NewGameRequest request)
    {
        var created = GameSetup.Create(modDataStore, new NewGameOptions(
            request.SpeciesId, request.ColonyId, request.SystemId, request.BodyId, request.EnabledSystems,
            request.MaxSystems, request.MasterSeed, request.StartingFunds, request.EleStart,
            request.FactionName, request.FactionAbbreviation, request.SMPassword, request.PlayerPassword,
            request.ThemeId, AssemblyInfo.GetGitHash(), ToGalaxySettings(request.Galaxy)));
        if (created == null) return null;
        if (request.Autosave != null)
            created.Game.Autosave = request.Autosave;
        return (created.Game, created.Faction, created.System, created.Body);
    }
}
