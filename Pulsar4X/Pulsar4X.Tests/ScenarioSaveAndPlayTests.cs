using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

/// <summary>
/// Save and play (slice 5 of plans/scenario-creator.md): the creator saves the draft, and only a
/// saved draft opens New game on it; the saved scenario lists as a user scenario, loads, and
/// creates a game whose player species has the saved race.
/// </summary>
[TestFixture]
public class ScenarioSaveAndPlayTests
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
    public void InvalidDraft_IsNotSaved_AndDoesNotOpenNewGame()
    {
        var draft = NewDraft("Broken Race");
        draft.Race.GravityMinimum = 12;
        draft.Race.GravityIdeal = 5;
        var opened = new List<string>();

        var result = ScenarioSaveAndPlay.Save(_store, draft, opened.Add);

        Assert.That(result.Saved, Is.False);
        Assert.That(result.ManifestPath, Is.Null);
        Assert.That(result.Error, Does.StartWith("Could not save the scenario: The race cannot be saved."));
        Assert.That(opened, Is.Empty);
        Assert.That(_store.List(), Is.Empty);
    }

    [Test]
    public void UnnamedDraft_ReturnsTheStoreError_AndDoesNotOpenNewGame()
    {
        var draft = NewDraft("");
        var opened = new List<string>();

        var result = ScenarioSaveAndPlay.Save(_store, draft, opened.Add);

        Assert.That(result.Error, Is.EqualTo("Could not save the scenario: Give the scenario a name before saving."));
        Assert.That(opened, Is.Empty);
    }

    [Test]
    public void ValidDraft_IsSaved_AndOpensNewGameOnceWithItsNamespace()
    {
        var draft = NewDraft("Play Me");
        var opened = new List<string>();

        var result = ScenarioSaveAndPlay.Save(_store, draft, opened.Add);

        Assert.That(result.Saved, Is.True);
        Assert.That(result.Error, Is.Null);
        Assert.That(result.ManifestPath, Is.EqualTo(Path.Combine(_root, "play-me", "scenarioInfo.json")));
        Assert.That(opened, Is.EqualTo(new[] { "User.Scenario.play-me" }));
        Assert.That(_store.List().Select(s => s.Id), Is.EqualTo(new[] { "User.Scenario.play-me" }));
    }

    [Test]
    public void EditedRace_SavesListsLoadsAndCreatesAGameWithThatSpecies()
    {
        var draft = NewDraft("Edited Race");
        draft.Race.Name = "Nitrofolk";
        draft.Race.BreathableGasSymbol = "N2";
        draft.Race.GravityIdeal = 7.5;
        draft.Race.GravityMinimum = 2;
        draft.Race.GravityMaximum = 14;
        draft.Race.PressureIdeal = 0.8;
        draft.Race.PressureMinimum = 0.3;
        draft.Race.PressureMaximum = 3;
        draft.Race.TemperatureIdeal = 10;
        draft.Race.TemperatureMinimum = -30;
        draft.Race.TemperatureMaximum = 40;

        var species = SaveAndCreateGame(draft);

        if (!species.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(nameDB.DefaultName, Is.EqualTo("Nitrofolk"));
        if (!species.TryGetDataBlob<SpeciesDB>(out var speciesDB)) throw new KeyNotFoundException(nameof(SpeciesDB));
        AssertSpeciesMatches(speciesDB, draft.Race);
    }

    [Test]
    public void RandomisedRace_SavesListsLoadsAndCreatesAGameWithThatSpecies()
    {
        var (draft, catalog) = _store.NewDraft(ModPaths, WarpTechStart);
        var baseRace = draft.Race.Copy();
        draft.RandomSeed = 2026;
        // The start stays on the base (Sol, Earth), so the game is the same size as the edited one.
        ScenarioRandomiser.RandomiseStats(draft, baseRace);
        ScenarioRandomiser.RandomiseName(draft);
        ScenarioRandomiser.RandomiseGas(draft, catalog);
        draft.Name = "Random Race";
        Assert.That(draft.Race.Name, Is.Not.EqualTo("Human"));

        var species = SaveAndCreateGame(draft);

        if (!species.TryGetDataBlob<NameDB>(out var speciesNameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(speciesNameDB.DefaultName, Is.EqualTo(draft.Race.Name));
        if (!species.TryGetDataBlob<SpeciesDB>(out var speciesSpeciesDB)) throw new KeyNotFoundException(nameof(SpeciesDB));
        AssertSpeciesMatches(speciesSpeciesDB, draft.Race);
    }

    /// <summary>Save and play's whole path without the GUI: save through the coordinator, list
    /// as New game does, load the saved manifest, build the request from its DefaultStart and
    /// create the game. Returns the player faction's species entity.</summary>
    private Entity SaveAndCreateGame(ScenarioDraft draft)
    {
        string? selectId = null;
        var saved = ScenarioSaveAndPlay.Save(_store, draft, id => selectId = id);
        Assert.That(saved.Saved, Is.True, saved.Error);

        var listed = GameLifecycle.ListScenarios(ModPaths, _store);
        var option = listed.Single(s => s.Id == selectId);
        Assert.That(option.IsUser, Is.True);
        Assert.That(option.ManifestPath, Is.EqualTo(saved.ManifestPath));
        Assert.That(listed.Any(s => s.Id == WarpTechStart && !s.IsUser), Is.True);

        var modStore = GameSetup.LoadModStore(ModPaths, ModPaths, null, option.ManifestPath);
        var catalog = GameLifecycle.BuildCatalog(modStore);
        var request = NewGameRequests.FromDefaultStart(catalog, ModPaths, "Play Corp", "PC", 12345678, option.ManifestPath);
        string speciesId = "species-user-" + draft.FolderName;
        Assert.That(request.SpeciesId, Is.EqualTo(speciesId));
        Assert.That(request.ScenarioId, Is.EqualTo(draft.Namespace));

        var result = GameLifecycle.CreateGameCore(modStore, request);
        Assert.That(result, Is.Not.Null);

        if (!result!.Value.faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var factionSpecies = factionInfoDB.Species;
        Assert.That(factionSpecies, Is.Not.Empty);
        return factionSpecies[0];
    }

    private static void AssertSpeciesMatches(SpeciesDB species, RaceDraft race)
    {
        Assert.That(species.BreathableGasSymbol, Is.EqualTo(race.BreathableGasSymbol));
        Assert.That(species.BaseGravity, Is.EqualTo(race.GravityIdeal));
        Assert.That(species.MinimumGravityConstraint, Is.EqualTo(race.GravityMinimum));
        Assert.That(species.MaximumGravityConstraint, Is.EqualTo(race.GravityMaximum));
        Assert.That(species.BasePressure, Is.EqualTo(race.PressureIdeal));
        Assert.That(species.MinimumPressureConstraint, Is.EqualTo(race.PressureMinimum));
        Assert.That(species.MaximumPressureConstraint, Is.EqualTo(race.PressureMaximum));
        Assert.That(species.BaseTemperature, Is.EqualTo(race.TemperatureIdeal));
        Assert.That(species.MinimumTemperatureConstraint, Is.EqualTo(race.TemperatureMinimum));
        Assert.That(species.MaximumTemperatureConstraint, Is.EqualTo(race.TemperatureMaximum));
        Assert.That(species.PortraitPack, Is.EqualTo(race.PortraitPack));
    }
}
