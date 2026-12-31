using System;
using System.IO;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Tests.GroundCombat;

namespace Pulsar4X.Tests;

/// <summary>The People window (docs/design/ui-people-window.md).</summary>
[TestFixture]
public class PeoplePanelTests
{
    [Test]
    public void TheLeadershipTab_CountsOnlyEmptySeats()
    {
        Assert.That(PeoplePanel.LeadershipTab(0), Is.EqualTo("Leadership"));
        Assert.That(PeoplePanel.LeadershipTab(3), Is.EqualTo("Leadership · 3 empty"));
    }

    [Test, Explicit("Draws the window to pictures in PULSAR_SHOTS")]
    public void DrawPeople()
    {
        string folder = Environment.GetEnvironmentVariable("PULSAR_SHOTS") ?? Path.GetTempPath();
        var (game, faction, _) = LaunchPanelTests.Start();
        using var screen = new HeadlessClient(game, faction.Id, height: 1200);
        FunctionBar.GetInstance().SetActive();
        var panel = PeoplePanel.GetInstance();
        void Shot(string name)
        {
            ImGuiNET.ImGui.GetIO().AddMousePosEvent(1300, 1190);
            screen.Client.Update();
            screen.Frame(25);
            screen.Save(Path.Combine(folder, name + ".png"));
        }
        panel.Open();
        Shot("people-leadership");
        panel.OpenRoster();
        Shot("people-roster");
        panel.Open(workforce: true);
        Shot("people-workforce");
        panel.OpenCrew();
        Shot("people-crew");
        panel.SetActive(false);
    }
}
