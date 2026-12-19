using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog 23 (docs/plans/assets-valuation.md), run 2: the scenario creator's start score. A draft is scored
/// by building its starting game without saving it; a new component design and starter ship score higher;
/// a start that cannot be built shows the fallback text and still saves.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ScenarioScoreTests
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
    public void PlainDraft_HasAScore_WhoseTotalIsTheFiveCategories_AndNothingIsSaved()
    {
        var draft = NewDraft("");

        var score = ScenarioScore.Compute(_store, ModPaths, draft);

        Assert.That(score.Error, Is.Null);
        var v = score.Valuation!;
        TestContext.Progress.WriteLine($"Warp Tech draft start score: bank {v.Bank:N2}, ships {v.Ships:N2}, installations/components {v.InstallationsAndComponents:N2}, " +
                                       $"stockpiles {v.Stockpiles:N2}, tech {v.Tech:N2}, total {v.Total:N2}; population {v.PopulationHeadCount:N0}");
        Assert.That(v.Ships.Build, Is.GreaterThan(0m));
        Assert.That(v.InstallationsAndComponents.Build, Is.GreaterThan(0m));
        Assert.That(v.PopulationHeadCount, Is.GreaterThan(0));
        Assert.That(v.Total, Is.EqualTo(v.Bank + v.Ships + v.InstallationsAndComponents + v.Stockpiles + v.InProduction + v.Tech));

        Assert.That(draft.Name, Is.Empty, "the draft is not changed");
        Assert.That(draft.FolderName, Is.Empty);
        Assert.That(draft.Namespace, Is.Empty);
        Assert.That(Directory.Exists(_root), Is.False, "nothing is written to the user scenario folder");
    }

    [Test]
    public void NewComponentDesignAndStarterShip_ScoreHigher()
    {
        var plain = ScenarioScore.Compute(_store, ModPaths, NewDraft("Plain")).Valuation!;
        var bunk = ScenarioScore.Compute(_store, ModPaths, ScenarioDesignWriterTests.DraftWithBunkhouse(_store, "Bunk")).Valuation!;

        Assert.That(bunk.Ships.Build, Is.GreaterThan(plain.Ships.Build), "the Bunkhouse I starter ship is valued");
        Assert.That(bunk.Total.Build, Is.GreaterThan(plain.Total.Build));
        Assert.That(bunk.Bank, Is.EqualTo(plain.Bank));
    }

    [Test]
    public void StartThatCannotBeBuilt_ShowsTheFallback_AndStillSaves()
    {
        var draft = NewDraft("No Such Body");
        draft.Body = "no-such-body";

        var score = ScenarioScore.Compute(_store, ModPaths, draft);

        Assert.That(score.Valuation, Is.Null);
        Assert.That(score.Error, Does.StartWith(ScenarioScore.Fallback + ": "));

        var saved = ScenarioSaveAndPlay.Save(_store, draft, _ => { });
        Assert.That(saved.Saved, Is.True, saved.Error);
    }
}
