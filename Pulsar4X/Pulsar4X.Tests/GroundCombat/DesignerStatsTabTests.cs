using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine.Api;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The Stats tab of the unit designer: short values, and the rest in popups (<see cref="GroundStatSheet"/>).</summary>
[TestFixture]
[NonParallelizable]
public class DesignerStatsTabTests
{
    byte[] _start = Array.Empty<byte>();

    [OneTimeSetUp]
    public void Start() => _start = ArmyTests.NewWorld();

    static GroundDesignStats StatsOf(EngineGameServer server, PlayerSession session, string design, string world)
    {
        var view = server.GetGroundForces(session).Designs.Single(d => d.Id == design);
        return server.PreviewGroundDesign(session, new GroundDesignSpec("", view.Species, view.Components, 0) { CustomHull = view.CustomHull, Fittings = view.Fittings, World = world });
    }

    [TestCase("earth-like"), TestCase("airless-moon")]
    public void EveryDesign_ShowsAllItsStats_OnceEach(string on)
    {
        var world = new ArmyTests.World(_start);
        using var server = new EngineGameServer(world.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = world.Colony("Red home").FactionOwnerID }).Session!;
        Assert.Multiple(() =>
        {
            foreach (string design in server.GetGroundForces(session).Designs.Select(d => d.Id))
            {
                var stats = StatsOf(server, session, design, on);
                var rows = GroundStatSheet.Arrange(stats.Stats);
                foreach (var s in stats.Stats)
                {
                    Assert.That(s.Repeats || rows.Any(r => r.Value == s.Value || r.Lines.Contains(s)), Is.True, $"{design}: {s.Name}: {s.Value}");
                    Assert.That(s.Tip.Length == 0 || rows.Any(r => r.Note == s.Tip || r.Lines.Any(l => l.Tip == s.Tip)), Is.True, $"{design}: tip of {s.Name}");
                    Assert.That(!s.Value.StartsWith("NO.") && !s.Value.StartsWith("DOES NOT") && !s.Value.StartsWith("TOO SMALL") || rows.Any(r => r.Warns && r.Value.StartsWith(s.Value[..3])), Is.True, $"{design}: warning {s.Value}");
                }
                Assert.That(rows.Where(r => r.Section != "Weapons").Select(r => (r.Section, r.Title)), Is.Unique, design);
                Assert.That(rows.Count(r => r.Title.StartsWith("Speed") && r.Title != "Speed on water"), Is.LessThanOrEqualTo(1), design);
                Assert.That(rows.Select(r => r.Title), Has.None.EndsWith(" there"), design);
                Assert.That(rows.Where(r => r.Value.Length > 90 && !r.Warns).Select(r => r.Value), Is.Empty, design);
                // The chart is of the speed in the row.
                if (stats.Mobility != null)
                    Assert.That(rows.Single(r => r.Title is "Speed in a fight" or "Speed on land").Value, Does.StartWith($"{stats.SpeedMs * 3.6:0.0} km/h"), design);
            }
        });
    }

    /// <summary>The speed is that on the planet that is picked, and the one elsewhere is in the popup.</summary>
    [Test]
    public void WhereItsEngineDoesNotRun_TheSpeedIsZero_AndTheUsualOneIsInThePopup()
    {
        var world = new ArmyTests.World(_start);
        using var server = new EngineGameServer(world.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = world.Colony("Red home").FactionOwnerID }).Session!;
        GroundStatSheet.Row Speed(string on) => GroundStatSheet.Arrange(StatsOf(server, session, "hovercraft", on).Stats).Single(r => r.Title == "Speed on land");
        var (home, moon) = (Speed("earth-like"), Speed("airless-moon"));
        Assert.That(home.Warns, Is.False);
        Assert.That(home.Lines.Select(l => l.Name), Is.EqualTo(new[] { "Away from the enemy", "Supply runs" }));
        Assert.That((moon.Value, moon.Warns), Is.EqualTo(("0.0 km/h", true)));
        Assert.That(moon.Lines.Select(l => l.Value), Is.EqualTo(new[] { $"{home.Value}, where its engine runs", "0.0 km/h in a fight" }));
        Assert.That(home.Note, Does.Contain("about 10 kW a tonne").And.Contain("running gear").And.Contain("Away from the enemy"));
        Assert.That(StatsOf(server, session, "hovercraft", "airless-moon").SpeedMs, Is.Zero, "no chart");
    }

    [Test]
    public void DashesAndTheMapSpeed_HaveShortRows_AndTheFasterSpeedsAreInThePopup()
    {
        var world = new ArmyTests.World(_start);
        using var server = new EngineGameServer(world.Game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = world.Colony("Red home").FactionOwnerID }).Session!;
        System.Collections.Generic.List<GroundStatSheet.Row> All(string design, string on = "earth-like") => GroundStatSheet.Arrange(StatsOf(server, session, design, on).Stats);
        string[] Rows(string design, string on = "earth-like") => All(design, on).Where(r => r.Title is "Dash speed" or "Away from the enemy" or "Supply runs" or "Map speed").Select(r => $"{r.Title}: {r.Value}").ToArray();
        foreach (string design in new[] { "supply-truck", "tank", "gunboat", "rifle-soldier" })
            TestContext.Out.WriteLine($"{design}: {string.Join("; ", Rows(design))}");
        var view = server.GetGroundForces(session).Designs.Single(d => d.Id == "tank");
        Assert.That(Rows("tank"), Is.EqualTo(new[] { "Dash speed: 29.4 km/h", $"Map speed: {GroundHasteTests.KmPerDay(world.Game.StartingGameData, "tank"):0} km a day" }));
        var speed = All("tank").Single(r => r.Title == "Speed in a fight");
        Assert.That(speed.Lines.Select(l => l.Name), Is.EqualTo(new[] { "Away from the enemy", "Supply runs" }));
        Assert.That((speed.Lines[0].Value, speed.Lines[1].Value), Is.EqualTo(($"{view.WithdrawMs * 3.6:0.0} km/h when it withdraws, {view.FlankMs * 3.6:0.0} km/h round a flank while nobody has spotted it", $"{view.SupplyMs * 3.6:0.0} km/h on the way to supplies and back, and as a truck behind the line")));
        Assert.That(Rows("hovercraft", "airless-moon"), Has.Length.EqualTo(1), "its engine does not run in a fight there");
        Assert.That(Rows("gunboat"), Is.EqualTo(new[] { "Map speed: 600 km a day" }));
        Assert.That(Rows("rifle-soldier"), Has.Length.EqualTo(2).And.Member("Dash speed: 10.8 km/h"));
    }

    [TestCase(1360), TestCase(700)]
    public void AClickOnAStat_OpensItsPopup(int width)
    {
        var world = new ArmyTests.World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, width);
        FunctionBar.GetInstance().SetActive();
        GroundForcesSource.Refresh();
        DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, "tank");
        screen.Frame(4);
        screen.Click("tab-Stats");
        Assert.That(screen.Items.Keys, Does.Contain("terrain-speeds").And.Not.Contain("about-Speed in a fight"));
        screen.Click("stat-Speed in a fight");
        Assert.That(screen.Items.Keys, Does.Contain("about-Speed in a fight"));
        DesignPanel.GetInstance().SetActive(false);
        screen.Frame();
    }

    /// <summary>Pictures to look at, into the folder in DESIGNER_PICTURES. Run by name.</summary>
    [TestCase(1360, 1500), TestCase(700, 860), Explicit("Writes pictures to look at.")]
    public void Pictures(int width, int height)
    {
        string folder = Environment.GetEnvironmentVariable("DESIGNER_PICTURES") ?? Path.Combine(Path.GetTempPath(), "stats-tab-previews");
        Directory.CreateDirectory(folder);
        var world = new ArmyTests.World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, width, height);
        var before = GroundUnitDesigner.Picture;
        GroundUnitDesigner.Picture = new GroundDesignViewer();
        try
        {
            FunctionBar.GetInstance().SetActive();
            GroundForcesSource.Refresh();
            foreach (var (kind, design) in new[] { ("vehicle", "tank"), ("soldier", "rifle-soldier"), ("power-armour", "sealed-power-armour"), ("boat", "gunboat"), ("hovercraft", "hovercraft"), ("aircraft", "attack-jet") })
            {
                DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, design);
                screen.Frame(4);
                if (!screen.Items.ContainsKey("tab-Stats"))
                {
                    TestContext.Out.WriteLine("no Stats tab in view: " + string.Join(", ", screen.Items.Keys));
                    screen.Save(Path.Combine(folder, $"{kind}-{width}-notab.png"));
                    continue;
                }
                screen.Click("tab-Stats");
                screen.Save(Path.Combine(folder, $"{kind}-{width}.png"));
                var shown = (GroundDesignStats)typeof(GroundUnitDesigner).GetField("_stats", HeadlessClient.Any)!.GetValue(GroundUnitDesignWindow.GetInstance().DesignerForTest)!;
                foreach (var s in shown.Stats)
                    TestContext.Out.WriteLine($"{kind} | {s.Section} | {s.Name} | {s.Value} | {s.Tip.Replace("\n", " / ")}");
                foreach (var r in GroundStatSheet.Arrange(shown.Stats))
                    TestContext.Out.WriteLine($"{kind} ROW {r.Section} | {r.Title} | {r.Value} | {(r.Warns ? "WARNS" : "")} | {string.Join(", ", r.Lines.Select(l => l.Name.Trim()))}");
                foreach (string stat in new[] { "Speed in a fight", "Cross-country", "Can fly" }.Where(s => screen.Items.ContainsKey("stat-" + s)))
                {
                    screen.Click("stat-" + stat);
                    screen.Save(Path.Combine(folder, $"{kind}-{width}-popup-{stat.Replace(' ', '-').ToLowerInvariant()}.png"));
                    // A click elsewhere closes it.
                    screen.Click(width / 2f, 25);
                    screen.Frame(2);
                }
            }
            // Where its engine gets no oxygen: warnings, and no chart.
            DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, "hovercraft");
            typeof(GroundUnitDesigner).GetField("_world", HeadlessClient.Any)!.SetValue(GroundUnitDesignWindow.GetInstance().DesignerForTest, "airless-moon");
            screen.Frame(4);
            screen.Click("stat-Speed on land");
            screen.Save(Path.Combine(folder, $"hovercraft-moon-{width}-popup-speed.png"));
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
        }
    }
}
