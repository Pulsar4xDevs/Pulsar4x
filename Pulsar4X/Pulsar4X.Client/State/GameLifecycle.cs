using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Client;

/// <summary>
/// The game-lifecycle seam: creating, loading and saving games is composition-root work (it
/// builds the engine `Game` and wires the in-process server/adapter), so the UI library drives it
/// through this engine-free interface and <c>Pulsar4X.Client.Host</c> implements it. The
/// implementation binds the player faction and builds the <see cref="IGameClient"/> before
/// returning; the UI finishes up from the returned <see cref="GameActivation"/>.
/// </summary>
public interface IGameLifecycle
{
    /// <summary>The installed mod manifests, for the new-game menu's mod-selection page.</summary>
    IReadOnlyList<ModOption> GetAvailableMods();

    /// <summary>Installed scenarios, scanned from the scenarios folders next to the installed mods,
    /// then the user scenarios saved by the scenario creator.</summary>
    IReadOnlyList<ScenarioOption> GetAvailableScenarios();

    /// <summary>Load the chosen mods, then the chosen scenario (or the default when
    /// <paramref name="scenarioId"/> and <paramref name="scenarioManifestPath"/> are omitted),
    /// and return the option catalog the new-game setup pages build their pick-lists from.</summary>
    NewGameCatalog LoadMods(
        IReadOnlyList<string> modManifestPaths,
        string? scenarioId = null,
        string? scenarioManifestPath = null);

    /// <summary>Create a game from the request and bring it up (faction bound, client built).
    /// Null when creation fails (e.g. no valid starting body).</summary>
    GameActivation? CreateNewGame(NewGameRequest request);

    /// <summary>Create a game instantly with default settings and the given galaxy seed, bypassing the wizard.
    /// Throws with a player-facing message when quickstart cannot start a game.</summary>
    /// <param name="galaxy">The new-game screen's galaxy settings, or null for the defaults.</param>
    /// <param name="galaxySize">The new-game screen's galaxy size, or null for the scenario's.</param>
    GameActivation? Quickstart(int masterSeed, NewGameGalaxyOptions? galaxy = null, int? galaxySize = null, string? profileFolder = null, bool? profileLibraryEnabled = null);

    /// <summary>Load a saved game from disk and bring it up.</summary>
    GameActivation? LoadGame(string filePath);

    // ---- The same three in two halves, for the loading screen ----------------------------------------------------------
    // A Prepare call does the slow part (mods, building or reading the game) and may run off the UI thread; it touches no
    // UI state. Activate then binds the prepared game to the UI, on the UI thread. CreateNewGame, Quickstart and LoadGame
    // are a Prepare followed by Activate.

    /// <summary>Builds the game <see cref="CreateNewGame"/> would. Null when creation fails (no valid starting body).</summary>
    PreparedGame? PrepareNewGame(NewGameRequest request);

    /// <summary>Builds the game <see cref="Quickstart"/> would. Throws with a player-facing message when it cannot.</summary>
    PreparedGame PrepareQuickstart(int masterSeed, NewGameGalaxyOptions? galaxy = null, int? galaxySize = null, string? profileFolder = null, bool? profileLibraryEnabled = null);

    /// <summary>Reads the save <see cref="LoadGame"/> would.</summary>
    PreparedGame PrepareLoad(string filePath);

    /// <summary>Brings up a prepared game: faction bound, client built. On the UI thread.</summary>
    GameActivation Activate(PreparedGame prepared);

    /// <summary>Save the running game to disk.</summary>
    void SaveGame(string filePath);

    /// <summary>Switch this session between the player faction and the game-master faction.
    /// The implementation rebinds the game client (via <c>GlobalUIState.OnGameClientBound</c>)
    /// before returning.</summary>
    void SetGameMasterMode(bool enabled);

    /// <summary>The running game's engine processing rules, for the settings window's Game tab.
    /// Null when no game is loaded.</summary>
    GameRules? GetGameRules();

    void ApplyGameRules(GameRules rules);

    /// <summary>Ask a server which faction slots it offers (no credentials needed). Null if it can't be reached.
    /// Default: not supported, so other implementations and test doubles keep compiling.</summary>
    Task<LobbyInfo?> GetLobbyAsync(string host, int port) => Task.FromResult<LobbyInfo?>(null);

    /// <summary>Found a new empire on a server whose lobby offers it (<see cref="LobbyInfo.NewEmpires"/>); the answer carries its
    /// token. Null if the server can't be reached. Default: not supported.</summary>
    Task<NewEmpireResult?> StartNewEmpireAsync(string host, int port, NewEmpireRequest request) => Task.FromResult<NewEmpireResult?>(null);

    /// <summary>Connect to a multiplayer server, bind to the chosen slot with its token, and bring the UI up
    /// on it. The implementation sends the client's mod-manifest hash with the connect request.</summary>
    JoinResult JoinServer(JoinServerRequest request) => new(false, "Joining servers is not supported here.", null);

    /// <summary>True while the UI is bound to a remote server rather than a local game.</summary>
    bool IsRemote => false;

    /// <summary>Create a game from the request and write it to <paramref name="savePath"/> for a hosted server, without
    /// bringing it up here (the server child process loads it; the host then joins over the network like everyone
    /// else). Any game this client had open is left behind first. Default: not supported.</summary>
    HostedGameResult CreateGameForHosting(NewGameRequest request, string savePath)
        => new(false, "Hosting is not supported here.", null);

    /// <summary>Autosave files in <paramref name="folder"/>, newest first. Empty when listing is not supported.</summary>
    IReadOnlyList<AutosaveListEntry> ListAutosaves(string folder) => System.Array.Empty<AutosaveListEntry>();

    /// <summary>The running local game's autosave setting, or null when none is loaded or this is a remote session.</summary>
    AutosaveSettings? GetAutosaveSettings() => null;

    /// <summary>Applies <paramref name="settings"/> to the running local game. Null when it was accepted;
    /// otherwise a player-facing reason (including <see cref="AutosaveSettings.Validate"/>).</summary>
    string? ApplyAutosaveSettings(AutosaveSettings settings) => "Autosave settings cannot be changed here.";

    /// <summary>The last autosave attempt on the running local game (poll from the UI thread). Null when
    /// there is no local game or no attempt yet.</summary>
    AutosaveNoticeState? PeekAutosaveLastResult() => null;

    /// <summary>
    /// Benchmarks the running game's damage engine on this machine off the calling thread, saves the profile in the
    /// settings folder and makes it this machine's (used by Auto damage settings). The task gives the profile's summary
    /// line. Null when no game is loaded.
    /// </summary>
    System.Threading.Tasks.Task<string>? AutoTuneDamageEngine();
}

/// <summary>The outcome of <see cref="IGameLifecycle.CreateGameForHosting"/>: the save's human factions on success,
/// a player-facing <see cref="Error"/> on failure.</summary>
public sealed record HostedGameResult(bool Success, string? Error, Pulsar4X.Client.Hosting.SaveHumanFactions? Factions);

/// <summary>Where to connect and which slot to take. <see cref="FactionId"/> and <see cref="Token"/> come from the host.</summary>
public sealed record JoinServerRequest(string Host, int Port, int? FactionId, string? Token, string PlayerName);

/// <summary>The outcome of joining: on failure <see cref="Error"/> is player-facing.</summary>
public sealed record JoinResult(bool Success, string? Error, GameActivation? Activation);

/// <summary>A game a <see cref="IGameLifecycle"/> Prepare call built, not yet shown: hand it to <see cref="IGameLifecycle.Activate"/>.</summary>
public abstract class PreparedGame
{
}

/// <summary>Engine processing rules a running game exposes for live tweaking.
/// <see cref="DamageEngines"/> lists the registered damage engines for the picker; applying rules ignores it, and the
/// effective counts and the tuning summary too (they are read back from the settings and this machine's profile).</summary>
/// <param name="EffectiveThreadsPerHit">What <see cref="DamageEngineThreads"/> works out to on this machine.</param>
/// <param name="EffectiveConcurrentShips">What <see cref="MaxConcurrentShipResolves"/> works out to on this machine.</param>
/// <param name="DamageTuningSummary">This machine's auto-tuning result in one line, or null when it has none.</param>
public sealed record GameRules(
    bool EnableMultiThreading,
    bool EnforceSingleThread,
    bool UseRelativeVelocity,
    bool StrictNewtonion,
    string DamageEngineId,
    bool UseSimpleForOutOfViewNpcCombat,
    IReadOnlyList<DamageEngineOption> DamageEngines,
    int DamageEngineThreads = 0,
    int MaxConcurrentShipResolves = 0,
    int EffectiveThreadsPerHit = 1,
    int EffectiveConcurrentShips = 1,
    string? DamageTuningSummary = null,
    bool GasAndFireInNpcOnlyCombat = true);

/// <summary>A damage engine registered with the running game.</summary>
/// <param name="Details">Version, capabilities and cost as text, for the picker's tooltip; empty when unknown.</param>
public sealed record DamageEngineOption(string Id, string DisplayName, string Details = "");

/// <summary>An installed mod, as listed on the new-game menu's mod-selection page.
/// <see cref="Namespace"/> is the enable-state key.</summary>
public sealed record ModOption(
    string Name,
    string Namespace,
    string Version,
    string ManifestHash,
    string ManifestPath,
    bool EnabledByDefault);

/// <summary>An installed scenario, as listed for a new game. <see cref="Id"/> is the namespace.
/// <see cref="IsUser"/> marks one saved by the scenario creator, <see cref="IsMultiplayer"/> one that starts several human factions.</summary>
public sealed record ScenarioOption(
    string Id,
    string Name,
    string Description,
    bool DefaultEnabled,
    IReadOnlyList<string> RequiredMods,
    string ManifestPath,
    bool IsUser = false,
    bool IsMultiplayer = false);

public sealed record CatalogOption(string Id, string Name);

/// <summary>The effective DefaultStart of the applied scenario chain.</summary>
public sealed record CatalogDefaultStart(
    string SpeciesId,
    string? ColonyId,
    string? SystemId,
    string? BodyId,
    string? ThemeId = null,
    int? StartingFunds = null,
    int? MaxSystems = null,
    bool? EleStart = null,
    string? FactionName = null,
    string? FactionAbbreviation = null,
    int? MasterSeed = null);

/// <summary>A mod-defined star system; <see cref="StartingBodies"/> are its bodies a new game can
/// start on (empty when the system can be included but not started in).</summary>
public sealed record CatalogSystemOption(string Id, string Name, IReadOnlyList<CatalogOption> StartingBodies);

/// <summary>The mod-defined options a new game is configured from (species pre-filtered to
/// playable ones). <see cref="IncludedSystemIds"/> are the systems from the scenario's
/// included packs, in store order.</summary>
public sealed record NewGameCatalog(
    IReadOnlyList<CatalogOption> Species,
    IReadOnlyList<CatalogOption> Themes,
    IReadOnlyList<CatalogOption> Colonies,
    IReadOnlyList<CatalogSystemOption> Systems,
    CatalogDefaultStart? DefaultStart = null,
    string? ScenarioId = null)
{
    /// <summary>System ids from the scenario's included packs, in store order.</summary>
    public IReadOnlyList<string> IncludedSystemIds { get; init; } = Array.Empty<string>();

    /// <summary>The atmospheric gases, by chemical symbol (the id a species' breathable gas uses)
    /// and name, ordered by name.</summary>
    public IReadOnlyList<CatalogOption> Gases { get; init; } = Array.Empty<CatalogOption>();
}

/// <summary>Everything the composition root needs to create a game. <see cref="SystemId"/> may be
/// "random" to start in a randomly generated system. <see cref="ThemeId"/>, when set, becomes
/// the game's current theme; an empty id keeps the engine default.</summary>
public sealed record NewGameRequest(
    IReadOnlyList<string> ModManifestPaths,
    string FactionName,
    string FactionAbbreviation,
    string SpeciesId,
    string ColonyId,
    string SystemId,
    string BodyId,
    IReadOnlyList<string> EnabledSystems,
    int MaxSystems,
    int MasterSeed,
    int StartingFunds,
    bool EleStart,
    string SMPassword,
    string PlayerPassword,
    string? ScenarioId = null,
    string? ScenarioManifestPath = null,
    string? ThemeId = null,
    /// <summary>Galaxy shape, link counts and start band from the new-game screen; null takes the defaults.</summary>
    NewGameGalaxyOptions? Galaxy = null,
    /// <summary>The rotating autosave for this new game; null keeps the engine defaults (on, every day, three files).</summary>
    AutosaveSettings? Autosave = null,
    /// <summary>Optional user-space faction profile folder name to apply and sync designs with.</summary>
    string? ProfileFolder = null,
    /// <summary>Optional override for whether the attached profile's design library is enabled.</summary>
    bool? ProfileLibraryEnabled = null);

/// <summary>
/// Galaxy options from the new-game screen. Mirrors the engine's GalaxyGraphSettings (the client does not reference the
/// engine); the host maps it across, and a test checks the defaults and shape names match.
/// </summary>
public sealed class NewGameGalaxyOptions
{
    /// <summary>The largest galaxy size the screen offers (the engine's GalaxyGraphSettings.MaxStarCount).</summary>
    public const int MaxGalaxySize = 1000;

    /// <summary>The engine's GalaxyShape names, in order.</summary>
    public static readonly string[] Shapes = { "Disc", "Ring", "Spiral", "Elliptical" };

    public string Shape { get; set; } = "Disc";
    public int MinLinks { get; set; } = 1;
    public int MaxLinks { get; set; } = 6;
    public double AverageLinks { get; set; } = 2.5;
    public int MinStartSeparationJumps { get; set; } = 2;
    public int MaxStartSeparationJumps { get; set; } = 6;
    public int StartingSystemLinks { get; set; } = 2;

    public NewGameGalaxyOptions Clone() => (NewGameGalaxyOptions)MemberwiseClone();
}

/// <summary>
/// What the UI needs to finish bringing a game on screen. By the time this is returned the
/// lifecycle has already cleared old state, bound the player faction and built the game client;
/// the UI selects the system, points the camera and opens its default windows.
/// </summary>
public sealed record GameActivation(string SystemId)
{
    /// <summary>Where to centre the camera (the starting body), metres; null to leave it.</summary>
    public Vec3? CameraPositionM { get; init; }

    public float? CameraZoom { get; init; }
}
