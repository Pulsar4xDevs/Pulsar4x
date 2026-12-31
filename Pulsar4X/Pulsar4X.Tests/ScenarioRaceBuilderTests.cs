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
/// The scenario creator's race builder (slice 2 of plans/scenario-creator.md): the race rules,
/// the gas list on the catalog, and an edited race saving, loading and playing as a species.
/// </summary>
[TestFixture]
public class ScenarioRaceBuilderTests
{
    private const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    private const string BaseModPath = "Data/basemod/modInfo.json";

    private static readonly IReadOnlyList<string> ModPaths = new[] { BaseModPath };
    private static readonly string[] Gases = { "O2", "N2" };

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

    private static RaceDraft Human() => new ()
    {
        Name = "Human",
        PortraitPack = "human",
        BreathableGasSymbol = "O2",
        GravityIdeal = 9.8, GravityMinimum = 0.1, GravityMaximum = 18.62,
        PressureIdeal = 1, PressureMinimum = 0.4, PressureMaximum = 4,
        TemperatureIdeal = 14, TemperatureMinimum = -15, TemperatureMaximum = 45,
    };

    [Test]
    public void Validate_AcceptsTheHumanRace()
    {
        Assert.That(RaceDraftRules.Validate(Human(), Gases, new[] { "human" }), Is.Empty);
    }

    [Test]
    public void Validate_RefusesABlankName()
    {
        var race = Human();
        race.Name = "   ";
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Has.Some.Contains("name"));
    }

    [Test]
    public void Validate_RefusesAnUnknownGas_UnlessThereIsNoGasList()
    {
        var race = Human();
        race.BreathableGasSymbol = "Xx";
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Has.Some.Contains("'Xx'"));
        race.BreathableGasSymbol = "";
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Has.Count.EqualTo(1));
        Assert.That(RaceDraftRules.Validate(race, null, null), Is.Empty);
    }

    [Test]
    public void Validate_RefusesAnUnknownPortraitPack_WhenGivenAList()
    {
        var race = Human();
        race.PortraitPack = "nobody";
        Assert.That(RaceDraftRules.Validate(race, Gases, new[] { "human", "thalox" }), Has.Some.Contains("'nobody'"));
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Is.Empty);
    }

    [Test]
    public void Validate_RefusesMinIdealMaxOutOfOrder()
    {
        var race = Human();
        race.GravityMinimum = 10;
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Has.Some.StartsWith("Gravity").And.Some.Contains("Min ≤ Ideal ≤ Max"));

        race = Human();
        race.PressureMaximum = 0.5;
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Has.Some.StartsWith("Pressure"));

        race = Human();
        race.TemperatureIdeal = 50;
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Has.Some.StartsWith("Temperature"));
    }

    [Test]
    public void Validate_RefusesValuesOutsideTheUiBounds()
    {
        var race = Human();
        race.GravityMaximum = 30.5;
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Has.Some.Contains("between 0 and 3.06 g"));

        race = Human();
        race.PressureMinimum = -0.1;
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Has.Some.Contains("between 0 and 10"));

        race = Human();
        race.TemperatureMinimum = -151;
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Has.Some.Contains("between -150 and 150"));

        race = Human();
        race.GravityMinimum = 0; race.GravityIdeal = 0; race.GravityMaximum = 30;
        race.PressureMinimum = 0; race.PressureMaximum = 10;
        race.TemperatureMinimum = -150; race.TemperatureMaximum = 150;
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Is.Empty, "the bounds themselves are allowed");
    }

    [Test]
    public void Clamp_HoldsInsideTheBounds()
    {
        Assert.That(RaceDraftRules.Clamp(-5, 0, 30), Is.EqualTo(0));
        Assert.That(RaceDraftRules.Clamp(31, 0, 30), Is.EqualTo(30));
        Assert.That(RaceDraftRules.Clamp(9.8, 0, 30), Is.EqualTo(9.8));
        Assert.That(RaceDraftRules.Clamp(double.NaN, -150, 150), Is.EqualTo(-150));
    }

    [Test]
    public void Normalize_KeepsTheChangedValueAndPushesTheOthers()
    {
        // Min dragged above Ideal and Max: both follow it up.
        double min = 25, ideal = 9.8, max = 18.62;
        RaceDraftRules.Normalize(ref min, ref ideal, ref max, RangeEdge.Minimum, 0, 30);
        Assert.That((min, ideal, max), Is.EqualTo((25.0, 25.0, 25.0)));

        // Max dragged below Ideal and Min: both follow it down.
        min = 0.1; ideal = 9.8; max = 0.05;
        RaceDraftRules.Normalize(ref min, ref ideal, ref max, RangeEdge.Maximum, 0, 30);
        Assert.That((min, ideal, max), Is.EqualTo((0.05, 0.05, 0.05)));

        // Ideal dragged past Max: Max follows, Min stays.
        min = -15; ideal = 60; max = 45;
        RaceDraftRules.Normalize(ref min, ref ideal, ref max, RangeEdge.Ideal, -150, 150);
        Assert.That((min, ideal, max), Is.EqualTo((-15.0, 60.0, 60.0)));

        // Ideal dragged below Min: Min follows, Max stays.
        min = 0.4; ideal = 0.2; max = 4;
        RaceDraftRules.Normalize(ref min, ref ideal, ref max, RangeEdge.Ideal, 0, 10);
        Assert.That((min, ideal, max), Is.EqualTo((0.2, 0.2, 4.0)));

        // Already in order: unchanged.
        min = 0.4; ideal = 1; max = 4;
        RaceDraftRules.Normalize(ref min, ref ideal, ref max, RangeEdge.Ideal, 0, 10);
        Assert.That((min, ideal, max), Is.EqualTo((0.4, 1.0, 4.0)));
    }

    [Test]
    public void Normalize_ClampsToTheBoundsFirst()
    {
        double min = -20, ideal = 14, max = 400;
        RaceDraftRules.Normalize(ref min, ref ideal, ref max, RangeEdge.Maximum, -150, 150);
        Assert.That((min, ideal, max), Is.EqualTo((-20.0, 14.0, 150.0)));

        min = 35; ideal = 12; max = 40;
        RaceDraftRules.Normalize(ref min, ref ideal, ref max, RangeEdge.Minimum, 0, 30);
        Assert.That((min, ideal, max), Is.EqualTo((30.0, 30.0, 30.0)));

        var race = Human();
        race.GravityMinimum = 25;
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Is.Not.Empty);
        double gMin = race.GravityMinimum, gIdeal = race.GravityIdeal, gMax = race.GravityMaximum;
        RaceDraftRules.Normalize(ref gMin, ref gIdeal, ref gMax, RangeEdge.Minimum, RaceDraftRules.GravityLower, RaceDraftRules.GravityUpper);
        race.GravityMinimum = gMin; race.GravityIdeal = gIdeal; race.GravityMaximum = gMax;
        Assert.That(RaceDraftRules.Validate(race, Gases, null), Is.Empty, "a normalized race is valid");
    }

    [Test]
    public void BuildCatalog_ListsTheBaseModGasesBySymbol()
    {
        var store = GameSetup.LoadModStore(ModPaths, ModPaths, WarpTechStart);
        var catalog = GameLifecycle.BuildCatalog(store);

        Assert.That(catalog.Gases, Is.Not.Empty);
        Assert.That(catalog.Gases.Count, Is.EqualTo(store.AtmosphericGas.Count));
        Assert.That(catalog.Gases, Does.Contain(new CatalogOption("O2", "Oxygen")));
        Assert.That(catalog.Gases, Does.Contain(new CatalogOption("N2", "Nitrogen")));
        Assert.That(catalog.Gases.Select(g => g.Name), Is.Ordered.Using((IComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void NewDraft_RaceIsValidAgainstItsCatalog()
    {
        var (draft, catalog) = _store.NewDraft(ModPaths, WarpTechStart);
        Assert.That(RaceDraftRules.Validate(draft.Race, catalog.Gases.Select(g => g.Id), null), Is.Empty);
    }

    [Test]
    public void EditedRace_RoundTripsAndLoadsAsTheSpecies()
    {
        var (draft, _) = _store.NewDraft(ModPaths, WarpTechStart);
        draft.Name = "Heavyworld";
        draft.Race.Name = "Gravitons";
        draft.Race.BreathableGasSymbol = "N2";
        draft.Race.GravityIdeal = 20; draft.Race.GravityMinimum = 12.5; draft.Race.GravityMaximum = 29;
        draft.Race.PressureIdeal = 3; draft.Race.PressureMinimum = 1.5; draft.Race.PressureMaximum = 9;
        draft.Race.TemperatureIdeal = -40; draft.Race.TemperatureMinimum = -120; draft.Race.TemperatureMaximum = 5;

        string manifestPath = _store.Save(draft);
        var loaded = _store.Load(draft.FolderName).Race;
        Assert.That(loaded.Name, Is.EqualTo("Gravitons"));
        Assert.That(loaded.BreathableGasSymbol, Is.EqualTo("N2"));
        Assert.That((loaded.GravityMinimum, loaded.GravityIdeal, loaded.GravityMaximum), Is.EqualTo((12.5, 20.0, 29.0)));
        Assert.That((loaded.PressureMinimum, loaded.PressureIdeal, loaded.PressureMaximum), Is.EqualTo((1.5, 3.0, 9.0)));
        Assert.That((loaded.TemperatureMinimum, loaded.TemperatureIdeal, loaded.TemperatureMaximum), Is.EqualTo((-120.0, -40.0, 5.0)));

        var store = GameSetup.LoadModStore(ModPaths, ModPaths, null, manifestPath);
        var species = store.Species["species-user-heavyworld"];
        Assert.That(species.Name, Is.EqualTo("Gravitons"));
        Assert.That(species.Playable, Is.True);
        Assert.That(species.BreathableGasSymbol, Is.EqualTo("N2"));
        Assert.That((species.Gravity.Minimum, species.Gravity.Ideal, species.Gravity.Maximum), Is.EqualTo(((double?)12.5, (double?)20.0, (double?)29.0)));
        Assert.That((species.Pressure.Minimum, species.Pressure.Ideal, species.Pressure.Maximum), Is.EqualTo(((double?)1.5, (double?)3.0, (double?)9.0)));
        Assert.That((species.Temperature.Minimum, species.Temperature.Ideal, species.Temperature.Maximum), Is.EqualTo(((double?)-120.0, (double?)-40.0, (double?)5.0)));
        Assert.That(store.ScenarioDefaultStart!.Species, Is.EqualTo("species-user-heavyworld"));
    }

    [Test]
    public void Save_RefusesAnInvalidRace_AndWritesNothing()
    {
        var (draft, _) = _store.NewDraft(ModPaths, WarpTechStart);
        draft.Name = "Broken Race";
        draft.Race.Name = "";
        draft.Race.BreathableGasSymbol = "Unobtainium";
        draft.Race.PressureMinimum = 5;

        var ex = Assert.Throws<InvalidOperationException>(() => _store.Save(draft));
        Assert.That(ex!.Message, Does.Contain("race"));
        Assert.That(ex.Message, Does.Contain("name"));
        Assert.That(ex.Message, Does.Contain("'Unobtainium'"));
        Assert.That(ex.Message, Does.Contain("Pressure"));
        Assert.That(draft.FolderName, Is.Empty);
        Assert.That(Directory.Exists(Path.Combine(_root, "broken-race")), Is.False);
    }
}
