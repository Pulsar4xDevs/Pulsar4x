using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests;

/// <summary>
/// The scenario creator's portrait picker (slice 3 of plans/scenario-creator.md): the packs it
/// offers, the human fallback for an unknown pack, the preview seeds, and the chosen pack id
/// saving as the species' PortraitPack.
/// </summary>
[TestFixture]
public class ScenarioPortraitPickerTests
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

    private static ScenarioPortraitOptions ShippedOptions()
    {
        string? dir = PortraitPickerTests.FindShippedPortraitsDir();
        Assert.That(dir, Is.Not.Null, "the shipped Portraits folder should be findable");
        return ScenarioPortraitOptions.From(PortraitCatalog.Load(dir!));
    }

    [Test]
    public void Options_ListTheShippedPacksWithNameAuthorAndLicense()
    {
        string? dir = PortraitPickerTests.FindShippedPortraitsDir();
        Assert.That(dir, Is.Not.Null);
        var catalog = PortraitCatalog.Load(dir!);
        var options = ScenarioPortraitOptions.From(catalog);

        Assert.That(options.Available, Is.True);
        Assert.That(options.Packs.Select(p => p.Id), Is.EquivalentTo(new[] { "human", "human-spacer", "kzari", "thalox" }));
        Assert.That(options.PackIds, Is.EquivalentTo(new[] { "human", "human-spacer", "kzari", "thalox" }));
        Assert.That(options.PackIds, Does.Not.Contain("thrumbrood"), "creature packs are not race portrait packs");
        foreach (var pack in catalog.Packs.Where(p => p.Roles.Count == 0))
        {
            var option = options.Packs.Single(p => p.Id == pack.Id);
            Assert.That(option.Name, Is.EqualTo(pack.Name));
            Assert.That(option.Author, Is.EqualTo(pack.Author));
            Assert.That(option.License, Is.EqualTo(pack.License));
        }
        Assert.That(options.Packs.Single(p => p.Id == "human").Name, Is.EqualTo("Human"));
    }

    [Test]
    public void Options_AreEmptyWhenThePortraitsFolderIsMissing()
    {
        var missing = PortraitCatalog.Load(Path.Combine(_root, "no-portraits-here"));
        var options = ScenarioPortraitOptions.From(missing);

        Assert.That(options.Available, Is.False);
        Assert.That(options.PackIds, Is.Null, "no list, so the race check skips the pack");
        Assert.That(options.Resolve("human"), Is.EqualTo(((PortraitPackOption?)null, false)));
        Assert.That(ScenarioPortraitOptions.From(null).Available, Is.False);
    }

    [Test]
    public void Resolve_FallsBackToHumanAndSaysTheIdWasUnknown()
    {
        var options = ShippedOptions();

        var (kzari, kzariKnown) = options.Resolve("kzari");
        Assert.That(kzari!.Id, Is.EqualTo("kzari"));
        Assert.That(kzariKnown, Is.True);

        var (fallback, known) = options.Resolve("no-such-pack");
        Assert.That(fallback!.Id, Is.EqualTo("human"));
        Assert.That(known, Is.False);

        Assert.That(options.Resolve(null), Is.EqualTo((fallback, false)));
        Assert.That(options.Resolve("").Known, Is.False);
    }

    [Test]
    public void Validate_RefusesAPackThatIsNotLoaded()
    {
        var options = ShippedOptions();
        var race = new RaceDraft
        {
            Name = "Tester",
            PortraitPack = "no-such-pack",
            BreathableGasSymbol = "O2",
            GravityIdeal = 9.8, GravityMinimum = 0.1, GravityMaximum = 18.62,
            PressureIdeal = 1, PressureMinimum = 0.4, PressureMaximum = 4,
            TemperatureIdeal = 14, TemperatureMinimum = -15, TemperatureMaximum = 45,
        };

        Assert.That(RaceDraftRules.Validate(race, null, options.PackIds), Has.Count.EqualTo(1));
        race.PortraitPack = "thalox";
        Assert.That(RaceDraftRules.Validate(race, null, options.PackIds), Is.Empty);
    }

    [Test]
    public void PreviewSeeds_AreDeterministicAndChangeWithTheIndex()
    {
        var first = ScenarioPortraitOptions.PreviewSeeds(424242, 0);
        Assert.That(first, Has.Length.EqualTo(ScenarioPortraitOptions.PreviewCount));
        Assert.That(ScenarioPortraitOptions.PreviewSeeds(424242, 0), Is.EqualTo(first));
        Assert.That(first, Is.Unique);
        Assert.That(first, Has.None.EqualTo(0), "seed 0 draws an empty chair");

        var other = ScenarioPortraitOptions.PreviewSeeds(424242, 1);
        Assert.That(other, Is.Not.EqualTo(first));
        Assert.That(other.Intersect(first), Is.Empty);
        Assert.That(ScenarioPortraitOptions.PreviewSeeds(424243, 0), Is.Not.EqualTo(first));
    }

    [Test]
    public void ChosenPack_RoundTripsAndIsTheSavedSpeciesPortraitPack()
    {
        var options = ShippedOptions();
        var (draft, _) = _store.NewDraft(ModPaths, WarpTechStart);
        draft.Name = "Bug Hunt";
        draft.Race.Name = "Kzari";
        draft.Race.PortraitPack = options.Resolve("kzari").Pack!.Id;

        string manifestPath = _store.Save(draft);
        Assert.That(_store.Load(draft.FolderName).Race.PortraitPack, Is.EqualTo("kzari"));

        var store = GameSetup.LoadModStore(ModPaths, ModPaths, null, manifestPath);
        Assert.That(store.Species["species-user-bug-hunt"].PortraitPack, Is.EqualTo("kzari"));
    }
}
