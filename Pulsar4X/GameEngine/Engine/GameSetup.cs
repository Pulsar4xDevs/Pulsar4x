using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Thrumbrood;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Api;

namespace Pulsar4X.Engine;

/// <summary>
/// Everything a new game needs, engine-side. Mirrors the client's NewGameRequest without the UI-only fields.
/// <see cref="GameSetup.OptionsFromDefaultStart"/> fills it from a loaded scenario's DefaultStart.
/// </summary>
public sealed record NewGameOptions(
    string SpeciesId,
    string ColonyId,
    string SystemId,
    string BodyId,
    IReadOnlyList<string> EnabledSystems,
    int MaxSystems,
    int MasterSeed,
    int StartingFunds,
    bool EleStart,
    string FactionName = "",
    string FactionAbbreviation = "",
    string SMPassword = "",
    string PlayerPassword = "",
    string? ThemeId = null,
    /// <summary>Stamped on the game as CreatedOnGitHash and LastSaveGitHash.</summary>
    string GitHash = "",
    /// <summary>
    /// Galaxy shape, link counts and the starting-system band. Null takes the defaults. Its StarCount is ignored: the
    /// procedural star count is <see cref="MaxSystems"/> minus the enabled pre-made systems (at least one).
    /// </summary>
    GalaxyGraphSettings? Galaxy = null,
    /// <summary>With <see cref="EleStart"/>: years from the start to the doom asteroid's impact on the starting body.</summary>
    double DoomAsteroidYears = AsteroidFactory.DefaultDoomYears);

/// <summary>A started game: the player faction, its starting system and body.</summary>
public sealed record NewGameResult(Game Game, Entity Faction, StarSystem System, Entity Body);

/// <summary>
/// Headless game setup: find mods, load a scenario's mod store, create a new game (the same sequence the client's
/// GameLifecycle runs, which delegates here) and load a save. No UI types.
/// </summary>
public static class GameSetup
{
    /// <summary>
    /// The mods folder this install starts new games from (set by <see cref="FindMods"/> and the client's mod list), or
    /// null before either ran. A loaded save's mods are looked up here by namespace, since its saved folders may be
    /// another machine's (see <see cref="Pulsar4X.Technology.TechUnlockRecheck"/>).
    /// </summary>
    public static string? ModsPath { get; set; }

    /// <summary>The standard mods folder, <c>&lt;app&gt;/Data</c> (where the builds copy GameData): the default of <see cref="ModsPath"/>.</summary>
    public static string DefaultModsPath => Path.Combine(AppContext.BaseDirectory, "Data");

    /// <summary>The <c>modInfo.json</c> manifests in the folders directly under <paramref name="modsPath"/>, in ordinal folder order.</summary>
    public static IReadOnlyList<(string Path, ModManifest Manifest)> FindMods(string modsPath)
    {
        ModsPath = modsPath;
        return FindModsIn(modsPath);
    }

    /// <summary><see cref="FindMods"/> without recording <paramref name="modsPath"/> as <see cref="ModsPath"/>.</summary>
    internal static IReadOnlyList<(string Path, ModManifest Manifest)> FindModsIn(string modsPath)
    {
        var found = new List<(string, ModManifest)>();
        foreach (var directory in Directory.GetDirectories(modsPath).OrderBy(d => d, StringComparer.Ordinal))
        {
            var manifestPath = Path.Combine(directory, "modInfo.json");
            if (!File.Exists(manifestPath))
                continue;
            var manifest = JsonConvert.DeserializeObject<ModManifest>(File.ReadAllText(manifestPath));
            if (manifest != null)
                found.Add((manifestPath, manifest));
        }
        return found;
    }

    /// <summary>
    /// Loads the mods (and the mods they depend on, found among <paramref name="availableManifestPaths"/>) into a
    /// fresh store, then the chosen scenario and the system packs it includes. With neither a scenario id nor a
    /// manifest path, the default among discovered scenarios whose RequiredMods are loaded is applied.
    /// </summary>
    public static ModDataStore LoadModStore(
        IEnumerable<string> modManifestPaths,
        IEnumerable<string> availableManifestPaths,
        string? scenarioId = null,
        string? scenarioManifestPath = null)
    {
        var requested = modManifestPaths.ToList();
        var available = availableManifestPaths.ToList();
        var modLoader = new ModLoader();
        var modDataStore = new ModDataStore();
        modLoader.LoadModManifests(requested, available, modDataStore);

        var modPaths = requested.Concat(available).ToList();
        var discovered = modLoader.DiscoverScenarios(ScenarioRoots(modPaths));
        var systems = modLoader.DiscoverSystems(SystemRoots(modPaths));
        string? chosenId = scenarioId;
        if (string.IsNullOrEmpty(scenarioManifestPath) && string.IsNullOrEmpty(chosenId))
            chosenId = ModLoader.ChooseDefaultScenario(discovered.Values, modDataStore);

        if (!string.IsNullOrEmpty(scenarioManifestPath) || !string.IsNullOrEmpty(chosenId))
            modLoader.ApplyScenario(chosenId, scenarioManifestPath, discovered, modDataStore, systems);

        return modDataStore;
    }

    /// <summary>Scenario folders next to the folders that contain the given mod manifests, existing ones only, each once.</summary>
    public static List<string> ScenarioRoots(IEnumerable<string> modManifestPaths) => SiblingRoots(modManifestPaths, "scenarios");

    /// <summary>System pack folders next to the folders that contain the given mod manifests, existing ones only, each once.</summary>
    public static List<string> SystemRoots(IEnumerable<string> modManifestPaths) => SiblingRoots(modManifestPaths, "systems");

    static List<string> SiblingRoots(IEnumerable<string> modManifestPaths, string folder)
    {
        var roots = new List<string>();
        foreach (var path in modManifestPaths)
        {
            var modDir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(modDir)) continue;
            var parent = Path.GetDirectoryName(modDir);
            if (string.IsNullOrEmpty(parent)) continue;
            var root = Path.Combine(parent, folder);
            if (Directory.Exists(root) && !roots.Contains(root))
                roots.Add(root);
        }
        return roots;
    }

    /// <summary>
    /// New-game options from the store's scenario DefaultStart: species, colony, system, body, theme, funds, galaxy
    /// size and end-of-life setting; the enabled systems are the store's included packs. Throws when it is incomplete.
    /// </summary>
    public static NewGameOptions OptionsFromDefaultStart(ModDataStore data, int masterSeed, string gitHash = "")
    {
        var start = data.ScenarioDefaultStart;
        if (start == null
            || string.IsNullOrEmpty(start.Species)
            || string.IsNullOrEmpty(start.Colony)
            || string.IsNullOrEmpty(start.System)
            || (string.IsNullOrEmpty(start.Body) && start.System != "random")
            || start.StartingFunds == null
            || start.MaxSystems == null
            || start.EleStart == null)
        {
            throw new InvalidOperationException(
                "This scenario has no complete default start. It needs a species, a colony, a system, a body (unless the system is random), starting funds, a galaxy size, and an end-of-life setting.");
        }

        var included = data.Systems.Where(kvp => data.LoadedSystems.Contains(kvp.Value.ModNamespace)).Select(kvp => kvp.Key).ToList();
        return new NewGameOptions(
            start.Species, start.Colony, start.System, start.Body ?? "", included,
            start.MaxSystems.Value, start.MasterSeed ?? masterSeed, start.StartingFunds.Value, start.EleStart.Value,
            start.FactionName ?? "", start.FactionAbbreviation ?? "",
            ThemeId: string.IsNullOrEmpty(start.Theme) ? null : start.Theme,
            GitHash: gitHash);
    }

    /// <summary>
    /// A new game of scenario <paramref name="scenarioId"/> (e.g. <c>Pulsar4x.Scenario.WarpTechStart</c>) from the
    /// mods under <paramref name="modsPath"/>: the default-enabled mods plus the scenario's required mods, started
    /// from its DefaultStart like the client's quickstart. Throws when the scenario is unknown or cannot start.
    /// </summary>
    public static NewGameResult NewFromScenario(string modsPath, string scenarioId, int masterSeed = 12345, string gitHash = "")
    {
        var mods = FindMods(modsPath);
        var all = mods.Select(m => m.Path).ToList();
        var scenario = new ModLoader().DiscoverScenarios(ScenarioRoots(all)).Values
            .FirstOrDefault(s => s.Namespace == scenarioId)
            ?? throw new InvalidOperationException($"Unknown scenario '{scenarioId}' under {modsPath}.");
        var paths = mods.Where(m => m.Manifest.DefaultEnabled).Select(m => m.Path).ToList();
        foreach (var ns in scenario.RequiredMods ?? new List<string>())
        {
            var mod = mods.FirstOrDefault(m => m.Manifest.Namespace == ns);
            if (mod.Path != null && !paths.Contains(mod.Path))
                paths.Add(mod.Path);
        }

        var store = LoadModStore(paths, all, scenarioId);
        return Create(store, OptionsFromDefaultStart(store, masterSeed, gitHash))
            ?? throw new InvalidOperationException($"Scenario '{scenarioId}': the starting system or body was not found.");
    }

    /// <summary>
    /// Loads a save file and returns the game and its human faction. Throws when the save has none. With
    /// <see cref="ModsPath"/> unset, it becomes <see cref="DefaultModsPath"/> first. The file may be gzip-compressed (as
    /// <see cref="Game.SaveToFile"/> writes) or plain json (older saves).
    /// </summary>
    public static (Game Game, Entity Faction) LoadSave(string path)
    {
        // A headless load has no client mod list: the save's mods are looked up in the standard mods folder.
        ModsPath ??= DefaultModsPath;
        Entity? faction = null;
        var game = Game.LoadFromFile(path, candidate => faction = HumanFaction(candidate));
        return (game, faction!);
    }

    /// <summary><see cref="LoadSave"/> from save json.</summary>
    public static (Game Game, Entity Faction) LoadSaveJson(string json)
    {
        // A headless load has no client mod list: the save's mods are looked up in the standard mods folder.
        ModsPath ??= DefaultModsPath;
        Entity? faction = null;
        var game = Game.Load(json, candidate => faction = HumanFaction(candidate));
        return (game, faction!);
    }

    /// <summary>The save's human faction; throws when it has none, or its known system is missing.</summary>
    public static Entity HumanFaction(Game game, out string systemId)
    {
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

    static Entity HumanFaction(Game game) => HumanFaction(game, out _);

    /// <summary>Creates the game, systems, player faction, species, colonies and starting people. Null when the start system or body is not found.</summary>
    public static NewGameResult? Create(ModDataStore modDataStore, NewGameOptions request)
    {
        // A full mod load must define every id the engine names (CoreIds.Required); the game constructor checks the
        // references inside the data. Tests that build a partial store make a Game directly and skip this.
        var missingCoreIds = ModDataReferences.FindMissingCoreIds(modDataStore);
        if (missingCoreIds.Count > 0)
            throw new ModLoadException(missingCoreIds);

        var gameSettings = new NewGameSettings
        {
            MaxSystems = Math.Min(request.MaxSystems, GalaxyGraphSettings.MaxStarCount),
            SMPassword = request.SMPassword,
            CreatePlayerFaction = true,
            DefaultFactionName = request.FactionName,
            DefaultPlayerPassword = request.PlayerPassword,
            DefaultSolStart = true,
            MasterSeed = request.MasterSeed,
            EleStart = request.EleStart
        };
        // A theme from the scenario replaces the engine default. An empty id keeps it.
        if (!string.IsNullOrEmpty(request.ThemeId))
            gameSettings.CurrentTheme = request.ThemeId;

        NewGameSteps.Report(NewGameSteps.CreatingGame);
        Game game = GameFactory.CreateGame(modDataStore, gameSettings);
        // Every id the setup below takes comes from this game, whichever game was made last on this thread.
        using var scope = game.EnterScope();
        game.CreatedOnGitHash = request.GitHash;
        game.LastSaveGitHash = request.GitHash;

        // The lazy galaxy: "Galaxy Size" minus the pre-made systems procedural stars, none of them built yet. The
        // pre-made systems are anchored onto it; the player's starting system (Sol, say) is a starting system and sits
        // inside the start band. See docs/design/determinism.md.
        var galaxySettings = (request.Galaxy ?? new GalaxyGraphSettings()).Clone();
        var enabledSystems = request.EnabledSystems.ToList();
        // A blueprint can break the rules with JumpsFrom/Jumps (Alpha Centauri is 1 jump from Sol); the override is
        // only used when the system it counts from is in the game too.
        List<AnchorRequest> Anchors() => enabledSystems
            .Select(id =>
            {
                var blueprint = modDataStore.Systems[id];
                bool hasOverride = blueprint.JumpsFrom != null && blueprint.Jumps != null && enabledSystems.Contains(blueprint.JumpsFrom);
                return new AnchorRequest(id,
                    IsStartingSystem: id == request.SystemId,
                    Links: id == request.SystemId ? galaxySettings.StartingSystemLinks : 1,
                    JumpsFrom: hasOverride ? blueprint.JumpsFrom : null,
                    Jumps: hasOverride ? blueprint.Jumps : null);
            })
            .ToList();
        galaxySettings.StarCount = Math.Max(1, gameSettings.MaxSystems - enabledSystems.Count);
        NewGameSteps.Report(NewGameSteps.LayingOutGalaxy);
        var anchors = Anchors();
        try
        {
            game.Galaxy = LazyGalaxy.Create(game, galaxySettings, anchors);
        }
        catch (InvalidOperationException) when (anchors.Any(a => a.Jumps > 1))
        {
            // A galaxy too small to have a star that far out (Canopus, 8 jumps from Sol, in a small galaxy) is made
            // without the far systems, exactly as it was before they were included (docs/plans/canopus-spice.md).
            enabledSystems.RemoveAll(id => anchors.Any(a => a.Name == id && a.Jumps > 1));
            galaxySettings.StarCount = Math.Max(1, gameSettings.MaxSystems - enabledSystems.Count);
            game.Galaxy = LazyGalaxy.Create(game, galaxySettings, Anchors());
        }

        // Load in the pre-made systems and attach each to the galaxy.
        NewGameSteps.Report(NewGameSteps.GeneratingSystems);
        foreach (var id in enabledSystems)
        {
            var system = StarSystemFactory.LoadFromBlueprint(game, modDataStore.Systems[id]);
            game.Galaxy.Attach(system, game.Galaxy.Graph.Anchor(id).Id);
        }

        StarSystem? startingSystem = null;
        Entity? startingBody = null;

        if (request.SystemId.Equals("random"))
        {
            // Build procedural stars in a seed-derived order until one has a terrestrial planet; start on the first
            // such planet. Stars built on the way stay built.
            var order = new Pcg32Random(SeedTree.Derive(SeedTree.Root(game.Settings.MasterSeed), "random-start", 0));
            int stars = game.Galaxy.Graph.StarCount;
            var tried = new HashSet<int>();
            for (int attempt = 0; attempt < Math.Min(stars, 50) && startingSystem == null; attempt++)
            {
                int star = order.Next(stars);
                if (!tried.Add(star)) continue;
                var system = game.Galaxy.Build(star);
                var terrestrial = system.GetAllDataBlobsOfType<SystemBodyInfoDB>()
                    .FirstOrDefault(b => b.BodyType == BodyType.Terrestrial && b.OwningEntity != null);
                if (terrestrial != null)
                {
                    startingSystem = system;
                    startingBody = terrestrial.OwningEntity;
                }
            }

            if (startingSystem == null) return null;
        }
        else
        {
            var startingBodyBlueprint = modDataStore.SystemBodies[request.BodyId];

            foreach (var system in game.Systems)
            {
                if (system.ManagerID != request.SystemId) continue;

                startingSystem = system;
                foreach (var systemBody in system.GetAllDataBlobsOfType<SystemBodyInfoDB>())
                {
                    if (systemBody.OwningEntity?.GetDefaultName()?.Equals(startingBodyBlueprint.Name) == true)
                    {
                        startingBody = systemBody.OwningEntity;
                    }
                }
            }
        }

        if (startingSystem == null || startingBody == null) return null;

        // Create the player's faction
        NewGameSteps.Report(NewGameSteps.CreatingFactions);
        var playerFaction = FactionFactory.CreateBasicFaction(
            game,
            request.FactionName,
            request.FactionAbbreviation,
            request.StartingFunds);

        if (playerFaction == null) return null;
        game.LocalHumanFactionId = playerFaction.Id;
        if (!playerFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB))
        {
            throw new Exception("Missing FactionInfoDB on the players faction");
        }

        playerFaction.FactionOwnerID = playerFaction.Id;
        factionInfoDB.KnownSystems.Add(startingSystem.ID);

        var playerSpecies = SpeciesFactory.CreateFromBlueprint(startingSystem, modDataStore.Species[request.SpeciesId]);
        playerSpecies.FactionOwnerID = playerFaction.Id;
        factionInfoDB.Species.Add(playerSpecies);
        SpeciesCargo.Register(factionInfoDB.Data, factionInfoDB.Species);

        // Setup the starting colony
        NewGameSteps.Report(NewGameSteps.FoundingColonies);
        ColonyFactory.CreateFromBlueprint(game, playerFaction, playerSpecies, startingSystem, startingBody, modDataStore.Colonies[request.ColonyId]);
        ColonyFactory.PlacePlayerColonies(game, modDataStore, playerFaction, playerSpecies, request.ColonyId);
        if (modDataStore.Species.TryGetValue(request.SpeciesId, out var speciesBlueprint))
            ColonyFactory.PlaceOwnedColonies(game, modDataStore, playerFaction, speciesBlueprint);
        NewGameSteps.Report(NewGameSteps.PlacingOtherFactions);
        FactionFactory.PlaceFactions(game, modDataStore);
        // The Sol Flashpoint combat test builds its other two sides, fleets and opening engagement round the player's start.
        if (ExpanseFlashpointStart.IsFlashpointStart(request.ColonyId))
            ExpanseFlashpointStart.Apply(game, modDataStore, playerFaction, startingSystem, request.SpeciesId, request.ColonyId);
        // The Orbital Strike QA start puts the player's warship in low orbit over its hostile colony on Earth.
        if (OrbitalStrikeQaStart.IsInStore(modDataStore))
            OrbitalStrikeQaStart.Apply(game, modDataStore, playerFaction, startingSystem);
        // The Ground Combat Test start has the player's army in a battle on Earth that began the day before.
        if (GroundCombatTestStart.IsInStore(modDataStore))
            GroundCombatTestStart.Apply(game, modDataStore, playerFaction, startingSystem, startingBody);
        // Earth crust is known at L2 to every starting faction (scenario / Earth exemption, not the tech).
        GeoSurveyLevels.GrantEarthCrustToStartingFactions(game);
        // A scenario's DoomAsteroidDays (the "about to hit" test start) brings the impact days away, already detected (below).
        double? doomDays = modDataStore.ScenarioDefaultStart?.DoomAsteroidDays;
        Entity? doomAsteroid = null;
        if (request.EleStart && !request.SystemId.Equals("random"))
        {
            var start = modDataStore.ScenarioDefaultStart;
            double years = doomDays is { } days ? days / 365.25 : request.DoomAsteroidYears;
            var (mass, radius) = AsteroidFactory.DoomMassAndRadius(modDataStore, start?.DoomAsteroidDiameterM, start?.DoomAsteroidMaterial);
            // A scenario's impact point: the orbit is built to meet the surface there at the scenario's angle. Its latitude is brought
            // into the colonies' band (ColonySites.InBand), as the colonies' own sites are, so the scenario's geography holds.
            // The site where the body has turned to at the impact (map-zoom item 9).
            var impactDate = game.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(365.25 * years);
            Pulsar4X.Orbital.Vector3? site = start?.DoomAsteroidImpactLatitudeDeg is { } siteLat && start.DoomAsteroidImpactLongitudeDeg is { } siteLon
                ? Pulsar4X.Colonies.ColonySites.UpAt(startingBody, Pulsar4X.Colonies.ColonySites.InBand(siteLat), siteLon, impactDate) : null;
            doomAsteroid = AsteroidFactory.CreateDoomAsteroid(startingSystem, startingBody,
                impactDate, mass, radius,
                impactSpeedMs: start?.DoomAsteroidSpeedMs, angleDeg: start?.DoomAsteroidAngleDeg ?? AsteroidFactory.DefaultDoomAngleDeg, impactUp: site);
            if (!doomAsteroid.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomDB)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
            // If the player has not seen the rock by then, an NPC in the system comes across it and makes it public.
            doomDB.LateDiscoveryDate = DoomAsteroidComms.LateDiscoveryDate(game.TimePulse.GameGlobalDateTime, impactDate);
            if (start?.DoomAsteroidImpactLatitudeDeg is { } impactLat && start.DoomAsteroidImpactLongitudeDeg is { } impactLon)
            {
                doomDB.ImpactLatitudeDeg = Pulsar4X.Colonies.ColonySites.InBand(impactLat);
                doomDB.ImpactLongitudeDeg = impactLon;
            }
        }

        // Create starting people
        var scientistDB = CommanderFactory.CreateScientist(game);
        var scientist = CommanderFactory.Create(startingSystem, playerFaction.Id, scientistDB);

        var adminDB = CommanderFactory.CreateAdmin(game);
        CommanderFactory.Create(startingSystem, playerFaction.Id, adminDB);

        if (scientist.TryGetDataBlob<BonusesDB>(out var bonusesDB))
        {
            bonusesDB.Bonuses.Add(new Bonus(
                "Research Points",
                0.1,
                BonusType.Perentage,
                BonusCategory.ResearchPoints,
                CoreIds.PowerPropulsionTechCategory
            ));
        }

        // After the starting people, so the administrator gives the alert.
        if (doomAsteroid != null && doomDays != null)
            DoomAsteroidComms.Detected(doomAsteroid, playerFaction.Id, game.TimePulse.GameGlobalDateTime);

        // The scenario's Thrumbrood (Warp Tech Start, and so Early Tech): their nest is a procedural system some jumps out,
        // seeded when it is first built, so the start system stays quiet until the player explores.
        int thrumbroodJumps = modDataStore.ScenarioDefaultStart?.ThrumbroodJumps ?? 0;
        if (thrumbroodJumps > 0)
            ThrumbroodStart.Apply(game, startingSystem, thrumbroodJumps, modDataStore.ScenarioDefaultStart!.ThrumbroodLarvae ?? 0);

        NewGameSteps.Report(NewGameSteps.FinishingSetup);
        game.PostNewGameInitialization();

        return new NewGameResult(game, playerFaction, startingSystem, startingBody);
    }
}
