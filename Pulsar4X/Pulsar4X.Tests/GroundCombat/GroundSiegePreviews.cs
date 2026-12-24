using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>
/// Pictures of the assault in the Ground Combat Test start, in the folder for temporary files. Explicit: it checks nothing, it is for looking at.
/// </summary>
[TestFixture, Explicit, Category("Slow"), NonParallelizable]
public class GroundSiegePreviews
{
    [Test, Explicit]
    public void Draw()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.GroundCombatTest", NewGameRequests.DefaultMasterSeed);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        void Run(TimeSpan time)
        {
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + time);
            Assert.That(game.TimePulse.LastFault, Is.Null);
        }
        Run(TimeSpan.FromSeconds(92));
        using var screen = new HeadlessClient(game, created.Faction.Id);
        void Save(string name) => screen.Save(Path.Combine(Path.GetTempPath(), $"ground-p2s2-{name}.png"));
        FunctionBar.GetInstance().SetActive();
        var forces = GroundForcesWindow.GetInstance();
        forces.Open("");
        screen.Frame(5);
        Save("forces-live");
        forces.SetActive(false);

        int colony = screen.Client.GetGroundForces().Sieges.Single().ColonyId;
        var window = GroundSiegeWindow.GetInstance();
        InteriorPlayer Player() => (InteriorPlayer)typeof(GroundSiegeWindow).GetField("_player", HeadlessClient.Any)!.GetValue(window)!;
        window.Open(colony);
        screen.Frame(5);
        Save("live");
        Run(TimeSpan.FromMinutes(30));
        window.Open(colony);
        var view = Player().View;
        foreach (var line in view.Log)
            TestContext.Out.WriteLine($"{line.Beat}: {line.Text}");
        for (int beat = 0; beat < view.Beats; beat++)
        {
            Player().Seek(beat + 0.35);
            screen.Frame(3);
            Save($"beat-{beat:00}");
        }
        Player().Seek(view.Beats);
        screen.Frame(3);
        Save("end");
        Run(TimeSpan.FromDays(1));
        window.Open(colony, now: true);
        screen.Frame(5);
        Save("ruins");
        window.SetActive(false);
        forces.Open("");
        screen.Frame(5);
        Save("forces-after");
    }
}
