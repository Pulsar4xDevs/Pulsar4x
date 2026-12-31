using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.Client.Host;

/// <summary>
/// The host's implementation of the scenario-creator seam. A user scenario is a folder under
/// <see cref="Root"/> with scenarioInfo.json, species.json (one Species instruction) and
/// creator.json. The folder is the slug of the name on the first save; the namespace is
/// <c>User.Scenario.&lt;folder&gt;</c> and the species id <c>species-user-&lt;folder&gt;</c>.
/// </summary>
public sealed class UserScenarioStore : IScenarioStore
{
    private const string ManifestFile = "scenarioInfo.json";
    private const string SpeciesFile = "species.json";
    private const string CreatorFile = "creator.json";

    private readonly Func<IEnumerable<string>> _availableModPaths;

    /// <summary>The folder user scenarios are saved in; empty when there is no app data folder.</summary>
    public string Root { get; }

    /// <summary><c>&lt;app data&gt;/Scenarios</c>, separate from the mods folder; empty when SDL
    /// has no pref path.</summary>
    public static string DefaultRoot
    {
        get
        {
            string? appData = PulsarMainWindow.GetAppDataPath();
            return string.IsNullOrEmpty(appData) ? "" : Path.Combine(appData, "Scenarios");
        }
    }

    public UserScenarioStore()
        : this(DefaultRoot, () => ModsState.AvailableMods.Select(m => m.Path))
    {
    }

    /// <param name="root">The folder user scenarios are saved in and listed from.</param>
    /// <param name="availableModPaths">The installed mod manifests; the shipped scenarios are
    /// discovered next to them.</param>
    public UserScenarioStore(string root, Func<IEnumerable<string>> availableModPaths)
    {
        Root = root;
        _availableModPaths = availableModPaths;
    }

    /// <summary>What creator.json holds. It is not in DataFiles, so the mod loader never reads it.</summary>
    private sealed class CreatorInfo
    {
        public int FormatVersion { get; set; }
        public string BaseScenario { get; set; } = "";
        public int RandomSeed { get; set; }
        public string Namespace { get; set; } = "";

        /// <summary>The designs draft the design data files were written from. Missing in files
        /// saved before designs existed, which load as no designs.</summary>
        public ScenarioDesignsDraft? Designs { get; set; }
    }

    public (ScenarioDraft Draft, NewGameCatalog Catalog) NewDraft(IReadOnlyList<string> modManifestPaths, string baseScenarioId)
    {
        // Its own store: the lifecycle's loaded mod set is never replaced by the creator.
        var store = GameSetup.LoadModStore(modManifestPaths, _availableModPaths(), baseScenarioId);
        var catalog = GameLifecycle.BuildCatalog(store);

        var draft = new ScenarioDraft { BaseScenarioId = baseScenarioId };
        var start = store.ScenarioDefaultStart;
        if (start != null)
        {
            draft.System = start.System ?? "";
            draft.Body = start.Body ?? "";
            draft.Colony = start.Colony ?? "";
            draft.Theme = start.Theme ?? "";
            draft.StartingFunds = start.StartingFunds ?? 0;
            draft.MaxSystems = start.MaxSystems ?? 0;
            draft.EleStart = start.EleStart ?? false;
            draft.FactionName = start.FactionName ?? "";
            draft.FactionAbbreviation = start.FactionAbbreviation ?? "";
            draft.PinnedMasterSeed = start.MasterSeed;
            if (!string.IsNullOrEmpty(start.Species) && store.Species.TryGetValue(start.Species, out var species))
                draft.Race = RaceFrom(species);
        }

        return (draft, catalog);
    }

    public ScenarioDesignCatalog DesignCatalog(IReadOnlyList<string> modManifestPaths, string baseScenarioId)
        => ScenarioDesignWriter.CatalogFrom(GameSetup.LoadModStore(modManifestPaths, _availableModPaths(), baseScenarioId));

    public string Save(ScenarioDraft draft)
    {
        if (string.IsNullOrWhiteSpace(draft.Name))
            throw new InvalidOperationException("Give the scenario a name before saving.");
        if (string.IsNullOrEmpty(Root))
            throw new InvalidOperationException("There is no user data folder to save scenarios in.");

        var shipped = DiscoverShipped();
        if (string.IsNullOrEmpty(draft.BaseScenarioId) || !shipped.TryGetValue(draft.BaseScenarioId, out var baseScenario))
            throw new InvalidOperationException($"The base scenario '{draft.BaseScenarioId}' is not installed.");

        // The portrait pack is checked by the creator window against the loaded portrait packs,
        // not here: the store has no portrait folder, and an unknown pack shows human faces in game.
        var baseStore = BaseStore(baseScenario);
        var gasSymbols = baseStore.AtmosphericGas.Values.Select(g => g.ChemicalSymbol).ToHashSet();
        var problems = RaceDraftRules.Validate(draft.Race, gasSymbols, null);
        if (problems.Count > 0)
            throw new InvalidOperationException("The race cannot be saved. " + string.Join(" ", problems));

        // Checked before anything is written: a bad template or design id throws here, naming it.
        var designFiles = ScenarioDesignWriter.Build(draft.Designs, baseStore);

        string folderName;
        string ns;
        if (string.IsNullOrEmpty(draft.FolderName))
        {
            // First save: the slug, or the slug with -2, -3 ... when its folder or namespace is taken.
            Directory.CreateDirectory(Root);
            var existingFolders = Directory.GetDirectories(Root).Select(d => Path.GetFileName(d));
            var takenNamespaces = shipped.Keys.Concat(List(shipped.Keys).Select(s => s.Id)).ToList();
            folderName = ScenarioDraftRules.ChooseFolder(ScenarioDraftRules.Slug(draft.Name), existingFolders, takenNamespaces);
            ns = ScenarioDraftRules.NamespaceFor(folderName);
        }
        else
        {
            // Re-save: the slug was fixed on the first save. Overwrite only the folder whose
            // creator.json names this draft's namespace.
            folderName = draft.FolderName;
            ns = string.IsNullOrEmpty(draft.Namespace) ? ScenarioDraftRules.NamespaceFor(folderName) : draft.Namespace;
            if (shipped.ContainsKey(ns))
                throw new InvalidOperationException($"The namespace '{ns}' is already used by a shipped scenario.");

            string folder = FolderPath(folderName);
            if (Directory.Exists(folder))
            {
                string creatorPath = Path.Combine(folder, CreatorFile);
                if (!File.Exists(creatorPath) || ReadCreator(creatorPath).Namespace != ns)
                    throw new InvalidOperationException($"The folder '{folderName}' belongs to another scenario; it was not overwritten.");
            }
        }

        string scenarioFolder = FolderPath(folderName);
        Directory.CreateDirectory(scenarioFolder);
        string speciesId = ScenarioDraftRules.SpeciesIdFor(folderName);

        var race = draft.Race;
        var blueprint = new SpeciesBlueprint
        {
            UniqueID = speciesId,
            Name = race.Name,
            Playable = true,
            PortraitPack = race.PortraitPack,
            BreathableGasSymbol = race.BreathableGasSymbol,
            Gravity = new ValueRange { Ideal = race.GravityIdeal, Minimum = race.GravityMinimum, Maximum = race.GravityMaximum },
            Pressure = new ValueRange { Ideal = race.PressureIdeal, Minimum = race.PressureMinimum, Maximum = race.PressureMaximum },
            Temperature = new ValueRange { Ideal = race.TemperatureIdeal, Minimum = race.TemperatureMinimum, Maximum = race.TemperatureMaximum },
        };
        var speciesInstructions = new JArray(new JObject
        {
            ["Type"] = ModInstruction.DataType.Species.ToString(),
            ["Payload"] = JObject.FromObject(blueprint, JsonSerializer.Create(ScenarioManifest.SerializerSettings)),
        });

        var manifest = new ScenarioManifest
        {
            Author = draft.Author,
            ScenarioName = draft.Name,
            Version = string.IsNullOrWhiteSpace(draft.Version) ? "1" : draft.Version,
            Namespace = ns,
            Description = draft.Description,
            DefaultEnabled = false,
            RequiredMods = new List<string>(baseScenario.RequiredMods ?? new List<string>()),
            RequiredScenarios = new List<string> { draft.BaseScenarioId },
            DataFiles = new List<string> { SpeciesFile }.Concat(designFiles.Select(f => f.File)).ToList(),
            DefaultStart = new ScenarioManifest.ScenarioStart
            {
                Species = speciesId,
                Colony = NullIfEmpty(draft.Colony),
                System = NullIfEmpty(draft.System),
                Body = NullIfEmpty(draft.Body),
                Theme = NullIfEmpty(draft.Theme),
                StartingFunds = draft.StartingFunds,
                MaxSystems = draft.MaxSystems,
                EleStart = draft.EleStart,
                FactionName = NullIfEmpty(draft.FactionName),
                FactionAbbreviation = NullIfEmpty(draft.FactionAbbreviation),
                MasterSeed = draft.PinnedMasterSeed,
            },
        };

        var creator = new CreatorInfo
        {
            FormatVersion = ScenarioDraftRules.FormatVersion,
            BaseScenario = draft.BaseScenarioId,
            RandomSeed = draft.RandomSeed,
            Namespace = ns,
            Designs = draft.Designs.IsEmpty ? null : draft.Designs,
        };

        WriteAtomic(Path.Combine(scenarioFolder, SpeciesFile), speciesInstructions.ToString(Formatting.Indented));
        foreach (var (file, json) in designFiles)
            WriteAtomic(Path.Combine(scenarioFolder, file), json);
        // A design file the draft no longer fills is not in DataFiles; remove the old copy.
        foreach (var file in ScenarioDesignWriter.Files.Except(designFiles.Select(f => f.File)))
            File.Delete(Path.Combine(scenarioFolder, file));
        WriteAtomic(Path.Combine(scenarioFolder, CreatorFile), JsonConvert.SerializeObject(creator, Formatting.Indented, ScenarioManifest.SerializerSettings));
        string manifestPath = Path.Combine(scenarioFolder, ManifestFile);
        WriteAtomic(manifestPath, JsonConvert.SerializeObject(manifest, Formatting.Indented, ScenarioManifest.SerializerSettings));

        draft.FolderName = folderName;
        draft.Namespace = ns;
        return manifestPath;
    }

    public ScenarioDraft Load(string folderName)
    {
        string folder = FolderPath(folderName);
        var creator = ReadCreator(Path.Combine(folder, CreatorFile));
        ScenarioDraftRules.CheckFormatVersion(creator.FormatVersion, folderName);

        var manifest = ReadManifest(Path.Combine(folder, ManifestFile));
        var start = manifest.DefaultStart ?? new ScenarioManifest.ScenarioStart();
        var species = ReadSpecies(Path.Combine(folder, SpeciesFile), start.Species);

        string baseScenario = creator.BaseScenario;
        if (string.IsNullOrEmpty(baseScenario) && manifest.RequiredScenarios is { Count: > 0 } required)
            baseScenario = required[0];

        return new ScenarioDraft
        {
            Name = manifest.ScenarioName ?? "",
            Description = manifest.Description ?? "",
            Author = manifest.Author ?? "",
            Version = manifest.Version ?? "1",
            BaseScenarioId = baseScenario,
            Namespace = manifest.Namespace,
            FolderName = folderName,
            System = start.System ?? "",
            Body = start.Body ?? "",
            Colony = start.Colony ?? "",
            Theme = start.Theme ?? "",
            StartingFunds = start.StartingFunds ?? 0,
            MaxSystems = start.MaxSystems ?? 0,
            EleStart = start.EleStart ?? false,
            FactionName = start.FactionName ?? "",
            FactionAbbreviation = start.FactionAbbreviation ?? "",
            PinnedMasterSeed = start.MasterSeed,
            RandomSeed = creator.RandomSeed,
            Race = RaceFrom(species),
            Designs = creator.Designs ?? new ScenarioDesignsDraft(),
        };
    }

    public IReadOnlyList<ScenarioOption> List() => List(DiscoverShipped().Keys);

    /// <summary>The master seed the start score's game is built with, so the same draft always scores
    /// the same. A random start system can land elsewhere in a real game.</summary>
    internal const int ScoreSeed = 12345;

    /// <summary>A copy of the draft is saved into a temporary folder by a store of its own, a game is
    /// built from it the way New game builds one, and the player corporation is appraised. The folder
    /// is deleted afterwards; this store's folder and the draft are not touched.</summary>
    public AssetsValuationView Appraise(IReadOnlyList<string> modManifestPaths, ScenarioDraft draft)
    {
        string root = Path.Combine(Path.GetTempPath(), "pulsar4x-scenario-score-" + Guid.NewGuid().ToString("N"));
        try
        {
            var copy = JsonConvert.DeserializeObject<ScenarioDraft>(JsonConvert.SerializeObject(draft))!;
            copy.Name = "Start score";
            copy.FolderName = "";
            copy.Namespace = "";
            string manifestPath = new UserScenarioStore(root, _availableModPaths).Save(copy);

            var modStore = GameSetup.LoadModStore(modManifestPaths, _availableModPaths(), null, manifestPath);
            var catalog = GameLifecycle.BuildCatalog(modStore);
            var request = NewGameRequests.FromDefaultStart(catalog, modManifestPaths, draft.FactionName, draft.FactionAbbreviation, draft.PinnedMasterSeed ?? ScoreSeed, manifestPath);
            // The scenario creator calls this off the UI thread; the lock keeps it apart from a real new game or load.
            FactionAppraisal.Result appraisal;
            lock (GameLifecycle.EngineBuildLock)
            {
                var created = GameLifecycle.CreateGameCore(modStore, request)
                    ?? throw new InvalidOperationException("The starting system or body was not found.");
                appraisal = FactionAppraisal.Appraise(created.game, created.faction.Id)
                    ?? throw new InvalidOperationException("The starting corporation could not be appraised.");
            }
            return new AssetsValuationView(
                appraisal.Bank,
                appraisal.Ships,
                appraisal.InstallationsAndComponents,
                appraisal.Stockpiles,
                appraisal.InProduction,
                appraisal.Tech,
                appraisal.Total,
                appraisal.PopulationHeadCount)
            {
                LedgerBalance = appraisal.LedgerBalance,
                AccruedWages = appraisal.AccruedWages,
                AccruedLabCosts = appraisal.AccruedLabCosts,
            };
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>The user scenarios, by folder name. Each folder is read on its own: a broken one,
    /// or one whose namespace is already taken (by a shipped scenario or an earlier user folder),
    /// is logged and skipped, and never fails the list.</summary>
    internal List<ScenarioOption> List(IEnumerable<string> shippedNamespaces)
    {
        var result = new List<ScenarioOption>();
        if (string.IsNullOrEmpty(Root) || !Directory.Exists(Root))
            return result;

        string[] folders;
        try
        {
            folders = Directory.GetDirectories(Root);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"User scenarios: could not read {Root}: {ex.Message}");
            return result;
        }

        var taken = new HashSet<string>(shippedNamespaces, StringComparer.Ordinal);
        foreach (var folder in folders.OrderBy(d => d, StringComparer.Ordinal))
        {
            string manifestPath = Path.Combine(folder, ManifestFile);
            try
            {
                if (!File.Exists(manifestPath))
                    continue;

                var manifest = ReadManifest(manifestPath);
                if (!taken.Add(manifest.Namespace))
                {
                    Console.WriteLine($"User scenarios: skipped {folder}: the namespace '{manifest.Namespace}' is already used.");
                    continue;
                }

                result.Add(new ScenarioOption(
                    manifest.Namespace,
                    manifest.ScenarioName ?? manifest.Namespace,
                    manifest.Description ?? "",
                    manifest.DefaultEnabled,
                    manifest.RequiredMods ?? new List<string>(),
                    manifestPath,
                    IsUser: true));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"User scenarios: skipped {folder}: {ex.Message}");
            }
        }

        return result;
    }

    /// <summary>The store of the mods the base scenario requires and the base scenario itself.</summary>
    private ModDataStore BaseStore(ScenarioManifest baseScenario)
    {
        var required = baseScenario.RequiredMods ?? new List<string>();
        var available = _availableModPaths().ToList();
        var requiredPaths = available
            .Where(p => required.Contains(JsonConvert.DeserializeObject<ModManifest>(File.ReadAllText(p))?.Namespace ?? ""))
            .ToList();
        return GameSetup.LoadModStore(requiredPaths, available, baseScenario.Namespace);
    }

    private Dictionary<string, ScenarioManifest> DiscoverShipped()
        => new ModLoader().DiscoverScenarios(GameSetup.ScenarioRoots(_availableModPaths()));

    /// <summary>The scenario folder for a folder name; a name that is not a single folder throws.</summary>
    private string FolderPath(string folderName)
    {
        if (string.IsNullOrEmpty(folderName) || Path.GetFileName(folderName) != folderName || folderName == "." || folderName == "..")
            throw new ArgumentException($"'{folderName}' is not a scenario folder name.", nameof(folderName));
        return Path.Combine(Root, folderName);
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;

    private static RaceDraft RaceFrom(SpeciesBlueprint species) => new ()
    {
        Name = species.Name ?? "",
        PortraitPack = species.PortraitPack ?? "human",
        BreathableGasSymbol = species.BreathableGasSymbol ?? "",
        GravityIdeal = species.Gravity.Ideal ?? 0,
        GravityMinimum = species.Gravity.Minimum ?? 0,
        GravityMaximum = species.Gravity.Maximum ?? 0,
        PressureIdeal = species.Pressure.Ideal ?? 0,
        PressureMinimum = species.Pressure.Minimum ?? 0,
        PressureMaximum = species.Pressure.Maximum ?? 0,
        TemperatureIdeal = species.Temperature.Ideal ?? 0,
        TemperatureMinimum = species.Temperature.Minimum ?? 0,
        TemperatureMaximum = species.Temperature.Maximum ?? 0,
    };

    /// <summary>Writes beside the target first, then moves over it, so a failed write never
    /// leaves a half-written file in place.</summary>
    private static void WriteAtomic(string path, string text)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }

    private static CreatorInfo ReadCreator(string path)
        => JsonConvert.DeserializeObject<CreatorInfo>(File.ReadAllText(path))
           ?? throw new InvalidDataException($"{path} is empty.");

    private static ScenarioManifest ReadManifest(string path)
    {
        var manifest = JsonConvert.DeserializeObject<ScenarioManifest>(File.ReadAllText(path), ScenarioManifest.SerializerSettings);
        if (manifest == null || string.IsNullOrEmpty(manifest.Namespace))
            throw new InvalidDataException($"{path} is not a valid scenario manifest (missing Namespace).");
        manifest.ScenarioDirectory = Path.GetDirectoryName(path) ?? "";
        return manifest;
    }

    /// <summary>The Species instruction with <paramref name="speciesId"/>, or the first one.</summary>
    private static SpeciesBlueprint ReadSpecies(string path, string? speciesId)
    {
        var species = JArray.Parse(File.ReadAllText(path))
            .OfType<JObject>()
            .Where(i => (string?)i["Type"] == ModInstruction.DataType.Species.ToString() && i["Payload"] is JObject)
            .Select(i => i["Payload"]!.ToObject<SpeciesBlueprint>()!)
            .ToList();
        return species.FirstOrDefault(s => s.UniqueID == speciesId)
               ?? species.FirstOrDefault()
               ?? throw new InvalidDataException($"{path} has no Species instruction.");
    }
}
