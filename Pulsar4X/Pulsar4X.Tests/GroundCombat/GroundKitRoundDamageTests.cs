using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What the kit designer says that the rounds of a weapon do.</summary>
[TestFixture, NonParallelizable]
public class GroundKitRoundDamageTests
{
    const string Slugthrower = "chemical-slugthrower", Laser = "energy-weapon", Railgun = "ground-railgun";
    const int Soldier = 0, Truck = 1, Carrier = 2, Tank = 3;

    Game _game = null!;
    int _faction;

    [OneTimeSetUp]
    public void AGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.GroundCombatTest", NewGameRequests.DefaultMasterSeed);
        (_game, _faction) = (created.Game, created.Faction.Id);
    }

    GroundKitStats Look(GroundKitSpec spec) => GroundKitDesigner.Stats(_game, _faction, spec);

    GroundKitSpec Preset(string template, string preset, params (string Id, double Value)[] changes)
    {
        var values = new Dictionary<string, double>(_game.StartingGameData.GroundKitTemplates[template].Presets.Single(p => p.Name == preset).Values);
        foreach (var (id, value) in changes)
            values[id] = value;
        return new GroundKitSpec("", template, values);
    }

    GroundKitStats Ready(GroundKitSpec spec)
    {
        var time = Stopwatch.StartNew();
        var stats = Look(spec);
        while (stats.Damage.Any(d => !d.Ready))
        {
            Assert.That(time.Elapsed, Is.LessThan(TimeSpan.FromSeconds(60)), "it is never ready");
            Thread.Sleep(5);
            stats = Look(spec);
        }
        Assert.That(stats.Damage, Has.Count.EqualTo(stats.Stats.Count(s => s.Section == "Rounds")));
        TestContext.Out.WriteLine($"after {time.ElapsedMilliseconds} ms, on {string.Join(", ", stats.DamageTargets.Select(t => t.Label))}");
        foreach (var (damage, line) in stats.Damage.Zip(stats.Stats.Where(s => s.Section == "Rounds")))
        {
            TestContext.Out.WriteLine($"{line.Name}: {line.Value}\n   {damage.Note}");
            foreach (var row in damage.Rows)
                TestContext.Out.WriteLine($"   {row.When}: {string.Join(", ", row.On.Select(o => $"{o.Out:P0} + {o.Hurt:P0}"))}");
        }
        return stats;
    }

    [Test]
    public void ARifleRound_HurtsASoldierMoreThanATank_AndATankSabotGoesThroughOne()
    {
        var stats = Ready(Preset(Slugthrower, "Infantry rifle"));
        var ball = stats.Damage.Single();
        Assert.That(stats.DamageTargets.Select(t => t.Label), Is.EqualTo(new[] { "Soldier", "Truck", "Carrier", "Tank" }));
        Assert.That(ball.Rows, Has.Count.EqualTo(3), "it slows through all the speed bands on its way");
        Assert.That(ball.Rows[^1].When, Does.EndWith("-" + stats.Stats.Single(s => s.Name == "Range").Value));
        Assert.That(ball.Rows[0].On[Soldier].Out + ball.Rows[0].On[Soldier].Hurt, Is.GreaterThan(0.3));
        Assert.That(ball.Rows[0].On[Soldier].Out, Is.GreaterThan(ball.Rows[0].On[Truck].Out));
        Assert.That(ball.Rows[0].On[Tank].Out, Is.Zero);

        var sabot = Ready(Preset(Slugthrower, "Tank cannon")).Damage[0];
        Assert.That(sabot.Rows[0].On[Tank].Out + sabot.Rows[0].On[Tank].Hurt, Is.GreaterThan(0.3 + ball.Rows[0].On[Tank].Out + ball.Rows[0].On[Tank].Hurt));
    }

    /// <summary>The numbers are those of the table that a battle would draw the round's hits from.</summary>
    [Test]
    public void TheShares_AreThoseOfTheDuelTable()
    {
        var spec = Preset(Slugthrower, "Anti-tank gun");
        var row = Ready(spec).Damage[0].Rows[0];
        var data = _game.StartingGameData;
        var round = GroundKitDesigner.Make(data.GroundKitTemplates[Slugthrower], spec, "draft", _faction).Rounds[0];
        foreach (var (target, design) in new[] { (Soldier, "rifle-soldier"), (Carrier, "troop-carrier") })
        {
            var cell = _game.GroundCombat.TestTable(round, data.GroundDesigns[design]).Row(GroundAspect.Front, GroundExposure.Open, 1, _game.GroundCombat.Rules);
            Assert.That(row.On[target].Out, Is.EqualTo(cell.ShareWithAny(GroundCondition.Out)));
            Assert.That(row.On[target].Out + row.On[target].Hurt, Is.EqualTo(1 - (double)cell.Counts[0] / cell.Shots).Within(1e-9).And.GreaterThan(0));
        }
    }

    [Test]
    public void ShellsTellOfFragmentsAndBlast_AndSmokeThatItDoesNoDamage()
    {
        var howitzer = Ready(Preset(Slugthrower, "Howitzer", ("Frag", 1)));
        var (he, frag, smoke) = (howitzer.Damage[0], howitzer.Damage[1], howitzer.Damage[2]);
        foreach (var shell in new[] { he, frag })
        {
            Assert.That(shell.Note, Does.Contain("blast radius " + GroundBurstView.Metres(shell.Burst!.BlastM)).And.Contain("fragment radius " + GroundBurstView.Metres(shell.Burst.FragmentsM)).And.Contain("Lobbed"));
            Assert.That(shell.Rows[^1].When, Is.EqualTo("a fragment"));
            Assert.That(shell.Rows[^1].On[Soldier].Out + shell.Rows[^1].On[Soldier].Hurt, Is.GreaterThan(0.1));
        }
        Assert.That(smoke.Note, Does.Contain("no damage"));
        Assert.That(smoke.Rows, Is.Empty);
        Assert.That(smoke.Burst, Is.Null);
        Assert.That(Ready(Preset(Slugthrower, "Tank cannon")).Damage[1].Note, Does.Contain("Bursts").And.Contain("small room").And.Not.Contain("Lobbed"), "nobody lobs it");
    }

    /// <summary>In metres, and the round that reaches further has the larger number.</summary>
    [Test]
    public void TheRadii_AreInMetres_AndFragmentationHasTheLarger()
    {
        var cannon = Look(Preset(Slugthrower, "Anti-tank gun", ("Frag", 1)));
        Assert.That(cannon.Damage.Select(d => d.Burst != null), Is.EqualTo(new[] { false, true, true }), "at once, without waiting for tables");
        var (he, frag) = (cannon.Damage[1].Burst!, cannon.Damage[2].Burst!);
        Assert.That((frag.OpenM > he.OpenM, frag.FragmentsM > he.BlastM, frag.DugInM < he.DugInM, frag.BlastM), Is.EqualTo((true, true, true, 0.0)));
        Assert.That(new[] { he.OpenM, he.DugInM, he.BlastM, he.FragmentsM }.Select(GroundBurstView.Metres), Is.EqualTo(new[] { "2.4 m", "1.7 m", "2.8 m", "1.8 m" }));
        Assert.That(new[] { frag.OpenM, frag.DugInM, frag.BlastM, frag.FragmentsM }.Select(GroundBurstView.Metres), Is.EqualTo(new[] { "3.3 m", "1.0 m", "-", "3.3 m" }));
        string fact = cannon.Facts.Single(f => f.Name == "Radius in the open").Value;
        Assert.That(fact.Split('\n'), Is.EqualTo(new[] { "75 mm high-explosive shell: 2.4 m (blast 2.8 m, fragments 1.8 m)", "75 mm fragmentation shell: 3.3 m (blast -, fragments 3.3 m)" }));
    }

    [Test]
    public void ALaserAndARailgunHaveTheirDamage_AndAnEngineHasNone()
    {
        var pulse = Ready(Preset(Laser, "Laser rifle")).Damage.Single();
        Assert.That(pulse.Rows[0].On[Soldier].Out + pulse.Rows[0].On[Soldier].Hurt, Is.GreaterThan(0.1));
        var cannon = Ready(Preset(Laser, "Laser cannon")).Damage.Single();
        Assert.That(cannon.Rows, Has.Count.EqualTo(2), "air takes a quarter of it on the way");
        Assert.That(cannon.Rows[1].On[Tank].Out, Is.LessThanOrEqualTo(cannon.Rows[0].On[Tank].Out));
        Assert.That(Ready(Preset(Railgun, "Tank railgun")).Damage.Single().Rows[0].On[Tank].Out, Is.GreaterThan(0));

        var engine = Look(new GroundKitSpec("", "combustion-engine", new Dictionary<string, double>()));
        Assert.That(engine.Damage, Is.Empty);
    }

    /// <summary>The panel shows the old numbers until the new ones are there. With a folder in the test parameter "pictures", it leaves pictures.</summary>
    [Test]
    public void TheDesignWindow_ShowsTheDamage_AndKeepsItWhileNewOnesAreWorkedOut()
    {
        using var screen = new HeadlessClient(_game, _faction);
        FunctionBar.GetInstance().SetActive();
        var panel = DesignPanel.GetInstance();
        var kit = GroundKitDesignWindow.GetInstance();
        panel.OpenDesigner(DesignTabs.GroundKit, null);
        void Picture(string name)
        {
            if (TestContext.Parameters["pictures"] is { } folder)
                screen.Save(Path.Combine(folder, name + ".png"));
        }
        void Show(string template, string preset)
        {
            // By another one, which clears the sliders.
            kit.SelectTemplate("bomb-rack");
            kit.SelectTemplate(template);
            foreach (var (id, value) in Preset(template, preset).Values)
                kit.Set(id, value);
            screen.Frame();
            var time = Stopwatch.StartNew();
            while (kit.StatsForTest!.Damage.Any(d => !d.Ready))
            {
                Assert.That(time.Elapsed, Is.LessThan(TimeSpan.FromSeconds(60)));
                Thread.Sleep(20);
                screen.Frame();
            }
            screen.Frame(2);
        }
        var shown = (Dictionary<string, IReadOnlyList<GroundDamageRowView>>)typeof(GroundKitDesignWindow).GetField("_damage", HeadlessClient.Any)!.GetValue(kit)!;
        Show(Slugthrower, "Infantry rifle");
        Picture("rifle");
        Assert.That(shown.Keys, Is.EqualTo(new[] { "draft-ball" }));
        var before = shown["draft-ball"];
        // Held back, or a quick machine has the new numbers before the window has drawn.
        var hold = new System.Threading.Tasks.TaskCompletionSource(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        _game.GroundCombat.RoundDamage.HoldForTest = hold.Task;
        try
        {
            kit.Set("CalibreMm", 6.25);
            screen.Frame(2);
            Assert.That(kit.StatsForTest!.Damage.Single().Ready, Is.False);
            Assert.That(shown["draft-ball"], Is.Not.Empty, "the numbers of before");
            Assert.That(shown["draft-ball"], Is.SameAs(before));
            Picture("rifle-working");
        }
        finally
        {
            _game.GroundCombat.RoundDamage.HoldForTest = null;
            hold.SetResult();
        }
        foreach (var (template, preset, name) in new[] { (Slugthrower, "Tank cannon", "tank-cannon"), (Slugthrower, "Howitzer", "howitzer"), (Laser, "Laser rifle", "laser-rifle"), (Railgun, "Tank railgun", "railgun") })
        {
            panel.OpenDesigner(DesignTabs.GroundKit, null);
            Show(template, preset);
            Picture(name);
        }
        panel.SetActive(false);
        screen.Frame();
    }

    /// <summary>Each step of a slider asks for a look, and none may wait for tables.</summary>
    [Test]
    public void ALook_NeverWaitsForTables()
    {
        Look(Preset(Slugthrower, "Tank cannon"));
        var cold = new List<double>();
        GroundKitStats stats = null!;
        double Time(GroundKitSpec spec)
        {
            var time = Stopwatch.StartNew();
            stats = Look(spec);
            return time.Elapsed.TotalMilliseconds;
        }
        for (int i = 0; i < 40; i++)
        {
            cold.Add(Time(Preset(Slugthrower, "Tank cannon", ("CalibreMm", 80 + i))));
            Assert.That(stats.Damage[0].Ready, Is.False);
        }
        var last = Preset(Slugthrower, "Tank cannon", ("CalibreMm", 119));
        Ready(last);
        var warm = Enumerable.Range(0, 40).Select(_ => Time(last)).ToList();
        TestContext.Out.WriteLine($"new rounds: {cold.Average():0.00} ms, at most {cold.Max():0.00}; known ones: {warm.Average():0.00} ms, at most {warm.Max():0.00}");
        Assert.That(cold.Order().ElementAt(20), Is.LessThan(20));
        Assert.That(warm.Order().ElementAt(20), Is.LessThan(20));
        // What does not change the round keeps its numbers.
        Assert.That(Look(Preset(Slugthrower, "Tank cannon", ("CalibreMm", 119), ("RoundsPerMinute", 0.5))).Damage, Has.All.Property("Ready").True);
    }
}
