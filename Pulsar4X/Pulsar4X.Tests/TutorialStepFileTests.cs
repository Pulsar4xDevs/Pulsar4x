using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Comms;

namespace Pulsar4X.Tests;

/// <summary>The tutorial's JSON file: reading, writing and checking the steps, where the file is, and the trigger descriptions.</summary>
[TestFixture]
[NonParallelizable]
[Category("FastCheck")]
public class TutorialStepFileTests
{
    string _folder = null!;

    static TutorialStep Step(string id) => new(id, CommsSpeakerRole.Captain, "Title", "Body", TutorialFocus.None, TutorialTrigger.Acknowledge);

    [SetUp]
    public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("tutorial-steps").FullName;

    [TearDown]
    public void CleanUp()
    {
        Directory.Delete(_folder, true);
        Assert.That(TutorialDirector.ReloadSteps(), Is.Null);
    }

    string Touch(params string[] parts)
    {
        string path = Path.Combine(parts.Prepend(_folder).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    [Test]
    public void EveryShippedStep_SurvivesARoundTrip()
    {
        var steps = TutorialStepFile.Load(TutorialStepFile.FindPath()!, out var problem);
        Assert.That(problem, Is.Null);
        Assert.That(steps, Has.Count.GreaterThan(20));
        Assert.That(steps!.Any(s => s.CaptainedBody != null) && steps!.Any(s => s.Body.Contains('\n')), Is.True);
        // Records: equal means every field is.
        Assert.That(TutorialStepFile.Parse(TutorialStepFile.ToJson(steps!)), Is.EqualTo(steps));
        Assert.That(TutorialDirector.Steps, Is.EqualTo(steps));
        Assert.That(TutorialStepFile.BuiltIn(), Is.EqualTo(steps), "the fallback is the same file");
        Assert.That(File.ReadAllText(TutorialStepFile.FindPath()!).ReplaceLineEndings("\n"), Is.EqualTo(TutorialStepFile.ToJson(steps!)),
            "saving with no edits changes nothing");
    }

    [Test]
    public void EveryField_SurvivesARoundTrip()
    {
        var full = new TutorialStep("full", CommsSpeakerRole.ChiefScientist, "A \"title\"", "One\nTwo > 100% é", TutorialFocus.TutorialShip,
            TutorialTrigger.CargoShipReady, "hint", "a:{ship} > b | c", "captained");
        var read = TutorialStepFile.Parse(TutorialStepFile.ToJson(new[] { full, Step("bare") }));
        Assert.That(read, Is.EqualTo(new[] { full, Step("bare") }));
        Assert.That(read[1].ActionHint ?? read[1].Targets ?? read[1].CaptainedBody, Is.Null);
    }

    [Test]
    public void SavedSteps_AreTheOnesReloaded()
    {
        string path = Path.Combine(_folder, "tutorial.json");
        var changed = TutorialDirector.Steps.Skip(1).Append(Step("extra")).ToArray();
        Assert.That(TutorialDirector.SaveSteps(path, changed), Is.Null);
        Assert.That(TutorialDirector.Steps, Is.Not.EqualTo(changed), "saving alone does not change what runs");
        Assert.That(TutorialDirector.ReloadSteps(path), Is.Null);
        Assert.That(TutorialDirector.Steps, Is.EqualTo(changed));
        Assert.That(Directory.GetFiles(_folder), Has.Length.EqualTo(1), "no part file is left");
    }

    [Test]
    public void ABadList_IsRefused_AndNothingChanges()
    {
        string path = Path.Combine(_folder, "tutorial.json");
        File.WriteAllText(path, "old");
        var before = TutorialDirector.Steps;
        var bad = new[]
        {
            Array.Empty<TutorialStep>(),
            new[] { Step("") },
            new[] { Step(" a") },
            new[] { Step("a"), Step("a") },
            new[] { Step("a") with { Title = " " } },
            new[] { Step("a") with { Body = "" } },
            new[] { Step("a") with { Trigger = (TutorialTrigger)999 } },
            new[] { Step("a") with { Focus = (TutorialFocus)999 } },
            new[] { Step("a") with { Speaker = (CommsSpeakerRole)999 } },
        };
        foreach (var steps in bad)
        {
            Assert.That(TutorialStepFile.Validate(steps), Has.Count.EqualTo(1));
            Assert.That(TutorialDirector.SaveSteps(path, steps), Is.Not.Null);
            Assert.That(TutorialDirector.ApplySteps(steps), Is.Not.Null);
        }
        Assert.That(File.ReadAllText(path), Is.EqualTo("old"));
        Assert.That(TutorialDirector.Steps, Is.SameAs(before));
    }

    [TestCase("")]
    [TestCase("not json")]
    [TestCase("{}")]
    [TestCase("""{ "Steps": [ null ] }""")]
    [TestCase("""{ "Steps": [ { "Id": "a", "Speaker": "Captain", "Title": "t", "Body": "b", "Focus": "None" } ] }""")]
    [TestCase("""{ "Steps": [ { "Id": "a", "Speaker": "Captain", "Title": "t", "Body": "b", "Focus": "None", "Trigger": "Nonsense" } ] }""")]
    [TestCase("""{ "Steps": [ { "Id": "a", "Speaker": "Captain", "Title": "t", "Body": "b", "Focus": "None", "Trigger": "Acknowledge", "Tirgger": 1 } ] }""")]
    public void ABrokenFile_KeepsTheRunningSteps(string json)
    {
        string path = Path.Combine(_folder, "tutorial.json");
        File.WriteAllText(path, json);
        var before = TutorialDirector.Steps;
        Assert.That(TutorialDirector.ReloadSteps(path), Is.Not.Null);
        Assert.That(TutorialDirector.ReloadSteps(Path.Combine(_folder, "none.json")), Is.Not.Null);
        Assert.That(TutorialDirector.Steps, Is.SameAs(before));
    }

    [Test]
    public void FindPath_PrefersShippedData_ThenTheCheckout_ThenTheModsFolder()
    {
        string mods = Path.Combine(_folder, "mods");
        string app = Path.Combine(_folder, "repo", "Host", "bin");
        Directory.CreateDirectory(app);
        Assert.That(TutorialStepFile.FindPath(app, mods), Is.Null);

        string modsFile = Touch("mods", "basemod", "tutorial.json");
        Assert.That(TutorialStepFile.FindPath(app, mods), Is.EqualTo(modsFile));

        string source = Touch("repo", "GameData", "basemod", "tutorial.json");
        Touch("repo", "Pulsar4X.sln");
        Assert.That(TutorialStepFile.FindPath(app, mods), Is.EqualTo(source));
        Assert.That(TutorialStepFile.IsSource(source), Is.True);
        Assert.That(TutorialStepFile.IsSource(modsFile), Is.False);

        string shipped = Touch("repo", "Host", "bin", "Data", "basemod", "tutorial.json");
        Assert.That(TutorialStepFile.FindPath(app, null), Is.EqualTo(shipped));
        Assert.That(TutorialStepFile.FindPath(app, mods), Is.EqualTo(modsFile), "a published game started on another mods folder");
    }

    [Test]
    public void EveryTrigger_IsDescribed_AndSorted()
    {
        foreach (var trigger in Enum.GetValues<TutorialTrigger>())
            Assert.That(TutorialTriggers.Describe(trigger), Is.Not.Empty, trigger.ToString());
        Assert.That(Enum.GetValues<TutorialTrigger>().Where(t => !TutorialTriggers.IsEngineChecked(t)), Is.EquivalentTo(new[]
        {
            TutorialTrigger.Acknowledge, TutorialTrigger.ColonyWindowOpened, TutorialTrigger.FocusSelected,
            TutorialTrigger.CameraPinned, TutorialTrigger.TargetClicked,
        }), "the ones OfficerCommsWindow reports; a new trigger is one or the other");
    }
}
