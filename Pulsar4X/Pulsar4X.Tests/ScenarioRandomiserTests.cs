using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests;

/// <summary>
/// The scenario creator's randomise buttons (slice 4 of plans/scenario-creator.md): the same seed
/// gives the same draft, each part re-rolls on its own, and every result validates, fits the
/// window's buffers, picks a start from the catalog and saves and plays like a hand-made draft.
/// </summary>
[TestFixture]
public class ScenarioRandomiserTests
{
    private const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    private const string BaseModPath = "Data/basemod/modInfo.json";

    private static readonly IReadOnlyList<string> ModPaths = new[] { BaseModPath };

    private static readonly ScenarioRandomPart[] Parts =
    {
        ScenarioRandomPart.Stats, ScenarioRandomPart.Name, ScenarioRandomPart.Portrait,
        ScenarioRandomPart.Gas, ScenarioRandomPart.Start,
    };

    private string _root = "";
    private UserScenarioStore _store = null!;

    // Loading the base scenario is slow, so it is read once and each test copies the draft.
    private static string _baseDraftJson = "";
    private static NewGameCatalog _catalog = null!;
    private static IReadOnlyList<string> _packIds = null!;

    [OneTimeSetUp]
    public void LoadBase()
    {
        var store = new UserScenarioStore(
            Path.Combine(TestContext.CurrentContext.WorkDirectory, "user-scenarios-unused"), () => ModPaths);
        var (draft, catalog) = store.NewDraft(ModPaths, WarpTechStart);
        _baseDraftJson = JsonConvert.SerializeObject(draft);
        _catalog = catalog;

        string? dir = PortraitPickerTests.FindShippedPortraitsDir();
        Assert.That(dir, Is.Not.Null, "the shipped Portraits folder should be findable");
        _packIds = ScenarioPortraitOptions.From(PortraitCatalog.Load(dir!)).PackIds!;
        Assert.That(_packIds, Is.Not.Empty);
        Assert.That(_catalog.Gases, Is.Not.Empty);
    }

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

    private static ScenarioDraft FreshDraft(int seed)
    {
        var draft = JsonConvert.DeserializeObject<ScenarioDraft>(_baseDraftJson)!;
        draft.RandomSeed = seed;
        return draft;
    }

    private static RaceDraft BaseRace() => FreshDraft(0).Race;

    private static ScenarioDraft Rolled(int seed)
    {
        var draft = FreshDraft(seed);
        ScenarioRandomiser.RollAll(draft, BaseRace(), _catalog, _packIds);
        return draft;
    }

    private static string Json(ScenarioDraft draft) => JsonConvert.SerializeObject(draft);

    private static void Reroll(ScenarioDraft draft, ScenarioRandomPart part, int roll)
    {
        switch (part)
        {
            case ScenarioRandomPart.Stats: ScenarioRandomiser.RandomiseStats(draft, BaseRace(), roll); break;
            case ScenarioRandomPart.Name: ScenarioRandomiser.RandomiseName(draft, roll); break;
            case ScenarioRandomPart.Portrait: ScenarioRandomiser.RandomisePortrait(draft, _packIds, roll); break;
            case ScenarioRandomPart.Gas: ScenarioRandomiser.RandomiseGas(draft, _catalog, roll); break;
            case ScenarioRandomPart.Start: ScenarioRandomiser.RandomiseStart(draft, _catalog, roll); break;
            default: throw new ArgumentOutOfRangeException(nameof(part));
        }
    }

    /// <summary>The fields each part sets, plus "Rest" for everything no part touches.</summary>
    private static Dictionary<string, string> PartValues(ScenarioDraft draft)
    {
        var r = draft.Race;
        var rest = JsonConvert.DeserializeObject<ScenarioDraft>(Json(draft))!;
        rest.Race = new RaceDraft();
        rest.FactionName = rest.FactionAbbreviation = rest.System = rest.Body = rest.Colony = "";
        return new Dictionary<string, string>
        {
            [nameof(ScenarioRandomPart.Stats)] = string.Join(",", r.GravityMinimum, r.GravityIdeal, r.GravityMaximum,
                r.PressureMinimum, r.PressureIdeal, r.PressureMaximum,
                r.TemperatureMinimum, r.TemperatureIdeal, r.TemperatureMaximum),
            [nameof(ScenarioRandomPart.Name)] = r.Name + "|" + draft.FactionName + "|" + draft.FactionAbbreviation,
            [nameof(ScenarioRandomPart.Portrait)] = r.PortraitPack,
            [nameof(ScenarioRandomPart.Gas)] = r.BreathableGasSymbol,
            [nameof(ScenarioRandomPart.Start)] = draft.System + "|" + draft.Body + "|" + draft.Colony,
            ["Rest"] = Json(rest),
        };
    }

    [Test]
    public void SameSeed_GivesTheSameDraft()
    {
        Assert.That(Json(Rolled(424242)), Is.EqualTo(Json(Rolled(424242))));

        var a = FreshDraft(7);
        var b = FreshDraft(7);
        ScenarioRandomiser.RandomiseAll(a, BaseRace(), _catalog, _packIds);
        ScenarioRandomiser.RandomiseAll(b, BaseRace(), _catalog, _packIds);
        Assert.That(a.RandomSeed, Is.Not.EqualTo(7), "Randomise all moves to a new seed");
        Assert.That(Json(a), Is.EqualTo(Json(b)));
        Assert.That(Json(a), Is.EqualTo(Json(Rolled(a.RandomSeed))), "the new seed, typed in, gives the same draft");

        foreach (var part in Parts)
        {
            var c = Rolled(99);
            var d = Rolled(99);
            Reroll(c, part, 3);
            Reroll(d, part, 3);
            Assert.That(Json(c), Is.EqualTo(Json(d)), part + " roll 3");
        }
    }

    [Test]
    public void DifferentSeeds_GiveDifferentDrafts()
    {
        var drafts = Enumerable.Range(1, 20).Select(seed => Rolled(seed)).ToList();
        Assert.That(drafts.Select(d => PartValues(d)[nameof(ScenarioRandomPart.Stats)]), Is.Unique);
        Assert.That(drafts.Select(d => d.Race.Name).Distinct().Count(), Is.GreaterThan(10));
        Assert.That(drafts.Select(d => d.FactionName).Distinct().Count(), Is.GreaterThan(5));
        Assert.That(drafts.Select(d => d.Race.PortraitPack).Distinct().Count(), Is.GreaterThan(1));
        if (_catalog.Gases.Count > 1)
            Assert.That(drafts.Select(d => d.Race.BreathableGasSymbol).Distinct().Count(), Is.GreaterThan(1));
    }

    [Test]
    public void RerollingOnePart_LeavesTheOthersAlone()
    {
        foreach (var part in Parts)
        {
            var draft = Rolled(31337);
            var before = PartValues(draft);
            bool changed = false;
            for (int roll = 1; roll <= 10; roll++)
            {
                Reroll(draft, part, roll);
                var after = PartValues(draft);
                foreach (var key in before.Keys.Where(k => k != part.ToString()))
                    Assert.That(after[key], Is.EqualTo(before[key]), $"re-rolling {part} changed {key}");
                changed |= after[part.ToString()] != before[part.ToString()];
            }
            if (part is ScenarioRandomPart.Stats or ScenarioRandomPart.Name or ScenarioRandomPart.Portrait)
                Assert.That(changed, Is.True, $"ten re-rolls of {part} should change it");
        }
    }

    [Test]
    public void Outputs_AlwaysValidateFitTheBuffersAndKeepTheBaseIdealLivable()
    {
        var baseRace = BaseRace();
        var gasIds = _catalog.Gases.Select(g => g.Id).ToList();
        for (int seed = -100; seed < 200; seed++)
        {
            var draft = Rolled(seed);
            var race = draft.Race;
            Assert.That(RaceDraftRules.Validate(race, gasIds, _packIds), Is.Empty, $"seed {seed}");

            Assert.That(race.GravityMinimum, Is.LessThanOrEqualTo(race.GravityIdeal));
            Assert.That(race.GravityIdeal, Is.LessThanOrEqualTo(race.GravityMaximum));
            Assert.That(race.PressureMinimum, Is.LessThanOrEqualTo(race.PressureIdeal));
            Assert.That(race.PressureIdeal, Is.LessThanOrEqualTo(race.PressureMaximum));
            Assert.That(race.TemperatureMinimum, Is.LessThanOrEqualTo(race.TemperatureIdeal));
            Assert.That(race.TemperatureIdeal, Is.LessThanOrEqualTo(race.TemperatureMaximum));

            Assert.That(baseRace.GravityIdeal, Is.InRange(race.GravityMinimum, race.GravityMaximum), $"seed {seed}");
            Assert.That(baseRace.PressureIdeal, Is.InRange(race.PressureMinimum, race.PressureMaximum), $"seed {seed}");
            Assert.That(baseRace.TemperatureIdeal, Is.InRange(race.TemperatureMinimum, race.TemperatureMaximum), $"seed {seed}");

            // ImGui's InputText keeps at most the buffer size in UTF-8 bytes.
            Assert.That(Encoding.UTF8.GetByteCount(race.Name), Is.InRange(1, RaceDraftRules.NameBytes));
            Assert.That(Encoding.UTF8.GetByteCount(draft.FactionName), Is.InRange(1, ScenarioRandomiser.FactionNameBytes));
            Assert.That(Encoding.UTF8.GetByteCount(draft.FactionAbbreviation), Is.InRange(1, ScenarioRandomiser.FactionAbbreviationBytes));
        }
    }

    [Test]
    public void StartPicks_ExistInTheCatalog()
    {
        var startable = _catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        Assert.That(startable, Is.Not.Empty, "WarpTechStart has systems to start in");
        bool anyIncluded = startable.Any(s => _catalog.IncludedSystemIds.Contains(s.Id));

        for (int seed = 0; seed < 50; seed++)
        {
            var draft = Rolled(seed);
            var system = _catalog.Systems.SingleOrDefault(s => s.Id == draft.System);
            Assert.That(system, Is.Not.Null, $"seed {seed}: system '{draft.System}'");
            Assert.That(system!.StartingBodies.Select(b => b.Id), Does.Contain(draft.Body), $"seed {seed}");
            if (anyIncluded)
                Assert.That(_catalog.IncludedSystemIds, Does.Contain(draft.System), $"seed {seed}");
            Assert.That(_catalog.Colonies.Select(c => c.Id), Does.Contain(draft.Colony), $"seed {seed}");
        }
    }

    [Test]
    public void RandomisedDraft_SavesLoadsAndPlays()
    {
        var draft = FreshDraft(2026);
        ScenarioRandomiser.RandomiseAll(draft, BaseRace(), _catalog, _packIds);
        draft.Name = "Random Run";

        string manifestPath = _store.Save(draft);
        var loaded = _store.Load(draft.FolderName);
        Assert.That(Json(loaded), Is.EqualTo(Json(draft)));

        var store = GameSetup.LoadModStore(ModPaths, ModPaths, null, manifestPath);
        Assert.That(store.ScenarioNamespace, Is.EqualTo("User.Scenario.random-run"));
        var species = store.Species["species-user-random-run"];
        Assert.That(species.Name, Is.EqualTo(draft.Race.Name));
        Assert.That(species.PortraitPack, Is.EqualTo(draft.Race.PortraitPack));
        Assert.That(species.BreathableGasSymbol, Is.EqualTo(draft.Race.BreathableGasSymbol));
        Assert.That(species.Gravity.Ideal, Is.EqualTo(draft.Race.GravityIdeal));
        Assert.That(species.Pressure.Minimum, Is.EqualTo(draft.Race.PressureMinimum));
        Assert.That(species.Temperature.Maximum, Is.EqualTo(draft.Race.TemperatureMaximum));
        Assert.That(store.ScenarioDefaultStart!.System, Is.EqualTo(draft.System));
        Assert.That(store.ScenarioDefaultStart.Body, Is.EqualTo(draft.Body));
        Assert.That(store.ScenarioDefaultStart.Colony, Is.EqualTo(draft.Colony));
        Assert.That(store.ScenarioDefaultStart.FactionName, Is.EqualTo(draft.FactionName));
        Assert.That(store.ScenarioDefaultStart.FactionAbbreviation, Is.EqualTo(draft.FactionAbbreviation));
    }
}
