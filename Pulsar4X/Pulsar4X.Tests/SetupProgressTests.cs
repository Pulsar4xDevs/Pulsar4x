using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests;

/// <summary>Item 70: the loading screen's progress reports. The reporter hears a new game's and a load's steps in order,
/// and with no reporter (or a broken one) setup is unchanged.</summary>
[TestFixture]
[NonParallelizable]
public class SetupProgressTests
{
    const string Scenario = "Pulsar4x.Scenario.WarpTechStart";

    sealed class Recorder : ISetupProgress
    {
        public readonly List<(string Step, int Index, int Count)> Steps = new();
        public void Report(string step, int stepIndex, int stepCount) => Steps.Add((step, stepIndex, stepCount));
    }

    sealed class Thrower : ISetupProgress
    {
        public void Report(string step, int stepIndex, int stepCount) => throw new InvalidOperationException("reporter broke");
    }

    static List<string> Signature(Game game)
    {
        var lines = new List<string>();
        foreach (var system in game.Systems.OrderBy(s => s.ManagerID, StringComparer.Ordinal))
        {
            var ids = system.GetAllDataBlobsOfType<Pulsar4X.Names.NameDB>().Select(n => n.OwningEntity?.Id ?? -1).OrderBy(id => id).ToList();
            lines.Add($"system {system.ManagerID} {ids.Count}");
            lines.AddRange(ids.Select(id => $"  {id}"));
        }
        lines.Add($"factions {game.Factions.Count}");
        lines.Add($"galaxy {game.Galaxy?.Graph.StarCount}");
        return lines;
    }

    [Test]
    public void NewGame_ReportsItsSteps_InOrder()
    {
        var recorder = new Recorder();
        using (SetupProgress.Attach(recorder))
            GameSetup.NewFromScenario("Data", Scenario, 12345);

        var expected = Enumerable.Range(NewGameSteps.CreatingGame, NewGameSteps.FinishingSetup - NewGameSteps.CreatingGame + 1)
            .Select(i => (NewGameSteps.Name(i), i, NewGameSteps.Count)).ToList();
        Assert.That(recorder.Steps, Is.EqualTo(expected));
        Assert.That(SetupProgress.Current, Is.Null, "the reporter is detached afterwards");
    }

    [Test]
    public void Load_ReportsItsSteps_InOrder()
    {
        var created = GameSetup.NewFromScenario("Data", Scenario, 12345);
        string path = Path.Combine(Path.GetTempPath(), $"setup-progress-{Guid.NewGuid():N}.sav");
        try
        {
            Game.SaveToFile(created.Game, path);
            var recorder = new Recorder();
            using (SetupProgress.Attach(recorder))
                GameSetup.LoadSave(path);

            var expected = Enumerable.Range(LoadGameSteps.ReadingSave, LoadGameSteps.FinishingLoad - LoadGameSteps.ReadingSave + 1)
                .Select(i => (LoadGameSteps.Name(i), i, LoadGameSteps.Count)).ToList();
            Assert.That(recorder.Steps, Is.EqualTo(expected));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Test]
    public void NoReporter_OrABrokenOne_ChangesNothing()
    {
        Assert.That(SetupProgress.Current, Is.Null);
        var plain = Signature(GameSetup.NewFromScenario("Data", Scenario, 4242).Game);

        var recorder = new Recorder();
        Game reported;
        using (SetupProgress.Attach(recorder))
            reported = GameSetup.NewFromScenario("Data", Scenario, 4242).Game;
        Assert.That(recorder.Steps, Is.Not.Empty);
        Assert.That(Signature(reported), Is.EqualTo(plain));

        Game broken;
        using (SetupProgress.Attach(new Thrower()))
            broken = GameSetup.NewFromScenario("Data", Scenario, 4242).Game;
        Assert.That(Signature(broken), Is.EqualTo(plain));
    }

    [Test]
    public void ScreenProgress_TurnsStepsIntoAFraction_ThatNeverGoesBack()
    {
        var progress = new LoadingProgress();
        Assert.That(LoadingProgress.Current, Is.Null);
        using (LoadingProgress.MakeCurrent(progress))
            Assert.That(LoadingProgress.Current, Is.SameAs(progress));
        Assert.That(LoadingProgress.Current, Is.Null);

        progress.Report("Loading mod data", 0, 9);
        Assert.That(progress.Snapshot().Fraction, Is.EqualTo(1f / 9f).Within(1e-6));
        progress.Report("Founding colonies", 5, 9);
        Assert.That(progress.Snapshot(), Is.EqualTo(("Founding colonies", 5, 9, 6f / 9f)).Using<(string, int, int, float)>((a, b) =>
            a.Item1 == b.Item1 && a.Item2 == b.Item2 && a.Item3 == b.Item3 && Math.Abs(a.Item4 - b.Item4) < 1e-6 ? 0 : 1));
        progress.Report("Creating the game", 1, 9);
        Assert.That(progress.Snapshot().Fraction, Is.EqualTo(6f / 9f).Within(1e-6), "never goes backwards");
        progress.Report("Bringing the game up", 8, 9);
        Assert.That(progress.Snapshot().Fraction, Is.EqualTo(1f).Within(1e-6));
    }
}
