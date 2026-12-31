using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// The optional pinned game seed (backlog item 20, default: a scenario may pin the master seed).
/// A pinned seed is saved in DefaultStart.MasterSeed, comes back on load, reaches the catalog,
/// and wins over the seed passed by New game. Without a pin the passed seed is used.
/// </summary>
[TestFixture]
public class ScenarioPinnedSeedTests
{
    private const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    private static readonly IReadOnlyList<string> ModPaths = new[] { "Data/basemod/modInfo.json" };

    private string _root = "";
    private UserScenarioStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(TestContext.CurrentContext.WorkDirectory, "user-scenarios-pin-" + Guid.NewGuid().ToString("N"));
        _store = new UserScenarioStore(_root, () => ModPaths);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Test]
    public void PinnedSeed_RoundTrips_AndTheGameStartsWithIt()
    {
        var (draft, _) = _store.NewDraft(ModPaths, WarpTechStart);
        draft.Name = "Pinned Seed";
        Assert.That(draft.PinnedMasterSeed, Is.Null, "a new draft does not pin the seed");
        draft.PinnedMasterSeed = 424242;
        string manifestPath = _store.Save(draft);

        Assert.That(_store.Load(draft.FolderName).PinnedMasterSeed, Is.EqualTo(424242));

        var modStore = GameSetup.LoadModStore(ModPaths, ModPaths, null, manifestPath);
        var catalog = GameLifecycle.BuildCatalog(modStore);
        Assert.That(catalog.DefaultStart!.MasterSeed, Is.EqualTo(424242));

        var request = NewGameRequests.FromDefaultStart(catalog, ModPaths, "Pin Corp", "PC", 12345678, manifestPath);
        Assert.That(request.MasterSeed, Is.EqualTo(424242), "the pinned seed wins over the New game seed");
        Assert.That(GameSetup.OptionsFromDefaultStart(modStore, 99).MasterSeed, Is.EqualTo(424242));

        var result = GameLifecycle.CreateGameCore(modStore, request);
        Assert.That(result, Is.Not.Null);
        Assert.That(result!.Value.game.Settings.MasterSeed, Is.EqualTo(424242));
    }

    [Test]
    public void UnpinnedSeed_UsesTheNewGameSeed_AndUnpinningOnResaveClearsIt()
    {
        var (draft, _) = _store.NewDraft(ModPaths, WarpTechStart);
        draft.Name = "Unpinned Seed";
        draft.PinnedMasterSeed = 777;
        string manifestPath = _store.Save(draft);

        draft.PinnedMasterSeed = null;
        _store.Save(draft);
        Assert.That(_store.Load(draft.FolderName).PinnedMasterSeed, Is.Null);

        var modStore = GameSetup.LoadModStore(ModPaths, ModPaths, null, manifestPath);
        var catalog = GameLifecycle.BuildCatalog(modStore);
        Assert.That(catalog.DefaultStart!.MasterSeed, Is.Null);
        var request = NewGameRequests.FromDefaultStart(catalog, ModPaths, "Pin Corp", "PC", 12345678, manifestPath);
        Assert.That(request.MasterSeed, Is.EqualTo(12345678));
        Assert.That(GameSetup.OptionsFromDefaultStart(modStore, 99).MasterSeed, Is.EqualTo(99));
    }

    [Test]
    public void Merge_ALaterStartPinsTheSeed_AndAnUnsetOneKeepsTheBasePin()
    {
        var merged = ScenarioManifest.ScenarioStart.Merge(new ScenarioManifest.ScenarioStart?[]
        {
            new() { MasterSeed = 5 },
            new() { StartingFunds = 1 },
        });
        Assert.That(merged!.MasterSeed, Is.EqualTo(5));

        merged = ScenarioManifest.ScenarioStart.Merge(new ScenarioManifest.ScenarioStart?[]
        {
            new() { MasterSeed = 5 },
            new() { MasterSeed = 6 },
        });
        Assert.That(merged!.MasterSeed, Is.EqualTo(6));
    }

    [Test]
    public void GravityBoundsMessage_IsInG()
    {
        var race = new RaceDraft { Name = "G Folk", BreathableGasSymbol = "O2", GravityIdeal = 9.8, GravityMinimum = 0.1, GravityMaximum = 31 };
        var problems = RaceDraftRules.Validate(race, null, null);
        Assert.That(problems, Has.Some.Contains("between 0 and 3.06 g"));
    }
}
