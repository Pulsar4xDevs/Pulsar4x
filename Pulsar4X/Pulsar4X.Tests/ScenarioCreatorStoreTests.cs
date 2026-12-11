using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// The scenario creator's store (slice 1 of plans/scenario-creator.md): a draft saves into
/// &lt;root&gt;/&lt;slug&gt;/, loads back unchanged, lists on New game as a user scenario, and plays
/// through the normal scenario load path.
/// </summary>
[TestFixture]
public class ScenarioCreatorStoreTests
{
    private const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    private const string BaseModPath = "Data/basemod/modInfo.json";

    private static readonly IReadOnlyList<string> ModPaths = new[] { BaseModPath };

    private string _root = "";
    private UserScenarioStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(TestContext.CurrentContext.WorkDirectory, "user-scenarios-" + Guid.NewGuid().ToString("N"));
        _store = new UserScenarioStore(_root, () => ModPaths);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private ScenarioDraft NewDraft(string name)
    {
        var (draft, _) = _store.NewDraft(ModPaths, WarpTechStart);
        draft.Name = name;
        return draft;
    }

    [Test]
    public void NewDraft_FillsTheStartAndRaceFromTheBase()
    {
        var (draft, catalog) = _store.NewDraft(ModPaths, WarpTechStart);

        Assert.That(draft.BaseScenarioId, Is.EqualTo(WarpTechStart));
        Assert.That(draft.System, Is.EqualTo("system-sol"));
        Assert.That(draft.Body, Is.EqualTo("planet-earth"));
        Assert.That(draft.Colony, Is.EqualTo("colony-earth"));
        Assert.That(draft.StartingFunds, Is.GreaterThan(0));
        Assert.That(draft.MaxSystems, Is.GreaterThan(0));
        Assert.That(draft.Race.Name, Is.EqualTo("Human"));
        Assert.That(draft.Race.BreathableGasSymbol, Is.EqualTo("O2"));
        Assert.That(draft.Race.GravityIdeal, Is.EqualTo(9.8));
        Assert.That(draft.FolderName, Is.Empty);
        Assert.That(draft.Namespace, Is.Empty);
        Assert.That(catalog.ScenarioId, Is.EqualTo(WarpTechStart));
    }

    [Test]
    public void SaveThenLoad_RoundTripsTheDraft()
    {
        var draft = NewDraft("Round Trip");
        draft.Description = "A test scenario.";
        draft.Author = "Tester";
        draft.Version = "0.3";
        draft.StartingFunds = 1234567;
        draft.MaxSystems = 7;
        draft.EleStart = false;
        draft.FactionName = "Test Corp";
        draft.FactionAbbreviation = "TC";
        draft.RandomSeed = 424242;
        draft.Race = new RaceDraft
        {
            Name = "Thaloxi",
            PortraitPack = "thalox",
            BreathableGasSymbol = "N2",
            GravityIdeal = 5.5, GravityMinimum = 1.25, GravityMaximum = 12,
            PressureIdeal = 2, PressureMinimum = 0.5, PressureMaximum = 6,
            TemperatureIdeal = -20, TemperatureMinimum = -80, TemperatureMaximum = 10,
        };

        _store.Save(draft);
        var loaded = _store.Load(draft.FolderName);

        Assert.That(JsonConvert.SerializeObject(loaded), Is.EqualTo(JsonConvert.SerializeObject(draft)));
        Assert.That(loaded.RandomSeed, Is.EqualTo(424242));
        Assert.That(loaded.Race.PortraitPack, Is.EqualTo("thalox"));
    }

    [Test]
    public void Save_WritesTheThreeFilesUnderTheRootSlugFolder()
    {
        var draft = NewDraft("My Grand Start!");
        string manifestPath = _store.Save(draft);

        string folder = Path.Combine(_root, "my-grand-start");
        Assert.That(draft.FolderName, Is.EqualTo("my-grand-start"));
        Assert.That(draft.Namespace, Is.EqualTo("User.Scenario.my-grand-start"));
        Assert.That(manifestPath, Is.EqualTo(Path.Combine(folder, "scenarioInfo.json")));
        Assert.That(Directory.GetFiles(folder).Select(Path.GetFileName),
            Is.EquivalentTo(new[] { "scenarioInfo.json", "species.json", "creator.json" }));

        var manifest = JsonConvert.DeserializeObject<ScenarioManifest>(
            File.ReadAllText(manifestPath), ScenarioManifest.SerializerSettings)!;
        Assert.That(manifest.Namespace, Is.EqualTo("User.Scenario.my-grand-start"));
        Assert.That(manifest.ScenarioName, Is.EqualTo("My Grand Start!"));
        Assert.That(manifest.DefaultEnabled, Is.False);
        Assert.That(manifest.RequiredMods, Is.EqualTo(new[] { "Pulsar4x" }));
        Assert.That(manifest.RequiredScenarios, Is.EqualTo(new[] { WarpTechStart }));
        Assert.That(manifest.DataFiles, Is.EqualTo(new[] { "species.json" }));
        Assert.That(manifest.DefaultStart.Species, Is.EqualTo("species-user-my-grand-start"));

        var species = JArray.Parse(File.ReadAllText(Path.Combine(folder, "species.json")));
        Assert.That(species.Count, Is.EqualTo(1));
        Assert.That((string?)species[0]["Type"], Is.EqualTo("Species"));
        Assert.That((string?)species[0]["Payload"]!["UniqueID"], Is.EqualTo("species-user-my-grand-start"));
        Assert.That((bool?)species[0]["Payload"]!["Playable"], Is.True);
        Assert.That((double?)species[0]["Payload"]!["Gravity"]!["Ideal"], Is.EqualTo(9.8));

        var creator = JObject.Parse(File.ReadAllText(Path.Combine(folder, "creator.json")));
        Assert.That((int?)creator["FormatVersion"], Is.EqualTo(1));
        Assert.That((string?)creator["BaseScenario"], Is.EqualTo(WarpTechStart));
        Assert.That(creator["RandomSeed"], Is.Not.Null);
    }

    [Test]
    public void SavedScenario_IsListedAsAUserScenario()
    {
        var draft = NewDraft("Listed");
        string manifestPath = _store.Save(draft);

        var scenarios = GameLifecycle.ListScenarios(ModPaths, _store);

        var user = scenarios.Single(s => s.Id == "User.Scenario.listed");
        Assert.That(user.IsUser, Is.True);
        Assert.That(user.Name, Is.EqualTo("Listed"));
        Assert.That(user.ManifestPath, Is.EqualTo(manifestPath));
        Assert.That(user.RequiredMods, Is.EqualTo(new[] { "Pulsar4x" }));
        Assert.That(scenarios.Single(s => s.Id == WarpTechStart).IsUser, Is.False);
        Assert.That(_store.List().Select(s => s.Id), Is.EqualTo(new[] { "User.Scenario.listed" }));
    }

    [Test]
    public void List_SkipsABrokenFolderAndAShippedNamespaceClash()
    {
        _store.Save(NewDraft("Good"));

        string broken = Path.Combine(_root, "broken");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "scenarioInfo.json"), "{ this is not json");

        string clash = Path.Combine(_root, "clash");
        Directory.CreateDirectory(clash);
        File.WriteAllText(Path.Combine(clash, "scenarioInfo.json"),
            "{ \"Namespace\": \"" + WarpTechStart + "\", \"ScenarioName\": \"Impostor\" }");

        List<ScenarioOption> scenarios = null!;
        Assert.DoesNotThrow(() => scenarios = GameLifecycle.ListScenarios(ModPaths, _store));

        Assert.That(scenarios.Where(s => s.IsUser).Select(s => s.Id), Is.EqualTo(new[] { "User.Scenario.good" }));
        var shipped = scenarios.Single(s => s.Id == WarpTechStart);
        Assert.That(shipped.IsUser, Is.False);
        Assert.That(shipped.Name, Is.Not.EqualTo("Impostor"));
    }

    [Test]
    public void SavedScenario_LoadsThroughTheScenarioPathAndStartsANewGameRequest()
    {
        var draft = NewDraft("Playable");
        draft.Race.Name = "Playable Folk";
        string manifestPath = _store.Save(draft);

        var store = GameSetup.LoadModStore(ModPaths, ModPaths, null, manifestPath);

        Assert.That(store.ScenarioNamespace, Is.EqualTo("User.Scenario.playable"));
        Assert.That(store.Species.ContainsKey("species-user-playable"), Is.True);
        Assert.That(store.Species["species-user-playable"].Name, Is.EqualTo("Playable Folk"));
        Assert.That(store.Species["species-user-playable"].Playable, Is.True);
        Assert.That(store.Species.ContainsKey("species-human"), Is.True, "the base's data is applied first");
        var start = store.ScenarioDefaultStart!;
        Assert.That(start.Species, Is.EqualTo("species-user-playable"));
        Assert.That(start.System, Is.EqualTo("system-sol"));
        Assert.That(start.Body, Is.EqualTo("planet-earth"));
        Assert.That(store.LoadedSystems, Is.Not.Empty, "the base's system packs are applied");

        var catalog = GameLifecycle.BuildCatalog(store);
        Assert.That(catalog.Species.Select(s => s.Id), Does.Contain("species-user-playable"));
        var request = NewGameRequests.FromDefaultStart(catalog, ModPaths, "Corp", "C", 12345, manifestPath);
        Assert.That(request.SpeciesId, Is.EqualTo("species-user-playable"));
        Assert.That(request.ScenarioId, Is.EqualTo("User.Scenario.playable"));
        Assert.That(request.ScenarioManifestPath, Is.EqualTo(manifestPath));
        Assert.That(request.EnabledSystems, Is.Not.Empty);
    }

    [Test]
    public void Slug_LowerCasesReplacesRunsTrimsAndCaps()
    {
        Assert.That(ScenarioDraftRules.Slug("My Grand Start!"), Is.EqualTo("my-grand-start"));
        Assert.That(ScenarioDraftRules.Slug("  --Alpha__Beta 9--  "), Is.EqualTo("alpha-beta-9"));
        Assert.That(ScenarioDraftRules.Slug(""), Is.EqualTo("scenario"));
        Assert.That(ScenarioDraftRules.Slug("!!!"), Is.EqualTo("scenario"));

        string longSlug = ScenarioDraftRules.Slug(new string('a', 39) + " bcd");
        Assert.That(longSlug, Is.EqualTo(new string('a', 39)), "cut at 40, then trimmed of '-'");
        Assert.That(ScenarioDraftRules.Slug(new string('x', 60)).Length, Is.EqualTo(40));
    }

    [Test]
    public void ChooseFolder_AddsASuffixWhenTheFolderOrNamespaceIsTaken()
    {
        Assert.That(ScenarioDraftRules.ChooseFolder("foo", new string[0], new string[0]), Is.EqualTo("foo"));
        Assert.That(ScenarioDraftRules.ChooseFolder("foo", new[] { "foo" }, new string[0]), Is.EqualTo("foo-2"));
        Assert.That(ScenarioDraftRules.ChooseFolder("foo", new[] { "foo", "foo-2" }, new string[0]), Is.EqualTo("foo-3"));
        Assert.That(ScenarioDraftRules.ChooseFolder("foo", new string[0], new[] { "User.Scenario.foo" }), Is.EqualTo("foo-2"));
    }

    [Test]
    public void Save_TwoNewDraftsWithTheSameName_GetSeparateFolders()
    {
        var first = NewDraft("Twin");
        var second = NewDraft("Twin");
        _store.Save(first);
        _store.Save(second);

        Assert.That(first.FolderName, Is.EqualTo("twin"));
        Assert.That(second.FolderName, Is.EqualTo("twin-2"));
        Assert.That(second.Namespace, Is.EqualTo("User.Scenario.twin-2"));
        Assert.That(_store.Load("twin-2").Race.Name, Is.EqualTo(second.Race.Name));
        Assert.That(_store.List().Select(s => s.Id), Is.EqualTo(new[] { "User.Scenario.twin", "User.Scenario.twin-2" }));
    }

    [Test]
    public void Load_RefusesANewerFormatVersion_ButTheScenarioStillLists()
    {
        var draft = NewDraft("Future");
        _store.Save(draft);
        string creatorPath = Path.Combine(_root, "future", "creator.json");
        var creator = JObject.Parse(File.ReadAllText(creatorPath));
        creator["FormatVersion"] = ScenarioDraftRules.FormatVersion + 1;
        File.WriteAllText(creatorPath, creator.ToString());

        var ex = Assert.Throws<NotSupportedException>(() => _store.Load("future"));
        Assert.That(ex!.Message, Does.Contain("newer"));
        Assert.That(_store.List().Select(s => s.Id), Does.Contain("User.Scenario.future"));
    }

    [Test]
    public void Resave_OverwritesTheSameFolder()
    {
        var draft = NewDraft("Again");
        _store.Save(draft);
        draft.Description = "Second version";
        draft.StartingFunds = 99;
        _store.Save(draft);

        Assert.That(Directory.GetDirectories(_root).Select(Path.GetFileName), Is.EqualTo(new[] { "again" }));
        Assert.That(Directory.GetFiles(Path.Combine(_root, "again"), "*.tmp"), Is.Empty);
        var loaded = _store.Load("again");
        Assert.That(loaded.Description, Is.EqualTo("Second version"));
        Assert.That(loaded.StartingFunds, Is.EqualTo(99));
    }

    [Test]
    public void Rename_KeepsTheSlugNamespaceAndSpeciesId()
    {
        var draft = NewDraft("Alpha");
        _store.Save(draft);
        draft.Name = "Beta";
        _store.Save(draft);

        Assert.That(draft.FolderName, Is.EqualTo("alpha"));
        Assert.That(draft.Namespace, Is.EqualTo("User.Scenario.alpha"));
        Assert.That(Directory.GetDirectories(_root).Select(Path.GetFileName), Is.EqualTo(new[] { "alpha" }));
        var listed = _store.List().Single();
        Assert.That(listed.Id, Is.EqualTo("User.Scenario.alpha"));
        Assert.That(listed.Name, Is.EqualTo("Beta"));

        var loaded = _store.Load("alpha");
        Assert.That(loaded.Name, Is.EqualTo("Beta"));
        var manifest = JsonConvert.DeserializeObject<ScenarioManifest>(
            File.ReadAllText(Path.Combine(_root, "alpha", "scenarioInfo.json")), ScenarioManifest.SerializerSettings)!;
        Assert.That(manifest.DefaultStart.Species, Is.EqualTo("species-user-alpha"));
    }

    [Test]
    public void Resave_RefusesAFolderThatBelongsToAnotherScenario()
    {
        var mine = NewDraft("Mine");
        _store.Save(mine);
        var other = NewDraft("Other");
        _store.Save(other);

        // A draft that claims the folder "mine" under another namespace must not overwrite it.
        other.FolderName = "mine";
        Assert.Throws<InvalidOperationException>(() => _store.Save(other));
        Assert.That(_store.Load("mine").Name, Is.EqualTo("Mine"));
    }
}
