using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What each group did, as a player finds it after a battle or an assault.</summary>
public partial class ArmyTests
{
    static string Table(IReadOnlyList<GroundSideReport> report)
        => string.Join("\n", report.Select(s => s.Name + "\n" + string.Join("\n", s.Groups.Append(GroundAfterAction.Total(s.Groups)).Select(g => string.Join(" | ", GroundAfterAction.Cells(g))))));

    [Test]
    public void TheReportOfAnAssault_TellsWhatEachGroupDid_AndWhoStayedOutside()
    {
        var world = new World(_start);
        string group = Lorried(world, "Red home");
        var colony = world.Colony("Blue home");
        colony.Blob<ColonyInfoDB>().Population[colony.Blob<ColonyInfoDB>().Population.Keys.First()] = 20000;
        var army = StandAt(GroundArmies.Raise(world.Colony("Red home"), "Red army", new Dictionary<string, int> { [group] = 5, ["tank-squad"] = 2 }, ArmyPosture.Defend), BlueSite, ArmyPosture.Attack);
        world.Run(TimeSpan.FromSeconds(63));
        Assert.That(Fight(colony).Over, Is.False);

        var window = GroundSiegeWindow.GetInstance;
        using (var screen = new HeadlessClient(world.Game, army.FactionOwnerID))
        {
            var live = screen.Client.GetGroundInterior(colony.Id);
            AfterActionTests.AssertAddsUp(live.Report);
            window().Open(colony.Id, report: true);
            screen.Frame(3);
            Assert.That(Field<int>(window(), "_show"), Is.EqualTo(1));
            world.Run(TimeSpan.FromMinutes(1));
            typeof(GroundSiegeWindow).GetField("_asked", HeadlessClient.Any)!.SetValue(window(), 0L);
            screen.Frame(3);
            Assert.That(Field<InteriorPlayer>(window(), "_player").View.Report[0].Groups.Sum(g => g.Fired), Is.GreaterThan(live.Report[0].Groups.Sum(g => g.Fired)), "it grows with the fight");
            window().SetActive(false);
        }
        ToTheEnd(world, colony);
        var db = Fight(colony);
        IReadOnlyList<GroundSideReport> report;
        using (var screen = new HeadlessClient(world.Game, army.FactionOwnerID))
        {
            report = screen.Client.GetGroundInterior(colony.Id).Report;
            window().Open(colony.Id, report: true);
            screen.Frame(3);
            window().SetActive(false);
            var forces = GroundForcesWindow.GetInstance();
            forces.Open("");
            screen.Frame(3);
            forces.SetActive(false);
        }
        TestContext.Out.WriteLine($"{db.Fight!.Outcome}\n{Table(report)}");
        AfterActionTests.AssertAddsUp(report);
        var went = report[0].Groups.Where(g => g.Id >= 0).ToList();
        Assert.That(went, Has.Count.EqualTo(5));
        Assert.That(went.Select(g => (g.Started, g.Force)), Is.All.EqualTo((10, "Red army")), "the soldiers, not their trucks");
        Assert.That(went.Select(g => g.Note), Is.All.Contain("ehicles stayed outside"));
        var tanks = report[0].Groups.Single(g => g.Id < 0);
        Assert.That((tanks.Name, tanks.Started, tanks.Left, tanks.Fired, tanks.Note), Is.EqualTo(($"2 x {world.Game.StartingGameData.GroundGroups["tank-squad"].Name}", 6, 6, 0, "Vehicles only, stayed outside")));
        Assert.That(report[1].Groups.Select(g => g.Force), Is.All.EqualTo("Militia"));

        foreach (var row in report.SelectMany(s => s.Groups).Where(g => g.Id >= 0))
        {
            var hits = db.Fight.Events.OfType<MemberHit>().Where(h => h.ByGroupId == row.Id && db.Fight.Groups.Single(g => g.State.Id == h.GroupId).Side != db.Fight.Groups.Single(g => g.State.Id == row.Id).Side).ToList();
            Assert.That((row.Hits, row.PeopleOut), Is.EqualTo((hits.Count, hits.Count(h => (h.After & ~h.Before & GroundCondition.Out) != 0))));
            Assert.That(row.Fired, Is.EqualTo(db.Fight.Events.OfType<GroupFired>().Where(f => f.GroupId == row.Id).Sum(f => f.Rounds)));
            int breached = db.Fight.Events.OfType<ChargesWentOff>().Count(c => c.GroupId == row.Id && c.Breached);
            Assert.That(row.Note.Contains("reached "), Is.EqualTo(breached > 0), row.Note);
        }
        Assert.That(report[0].Groups.Any(g => g.Note.Contains("reached ")), Is.True, "somebody blew the way in");

        // A save from before fights kept who stayed outside.
        string save = Game.Save(world.Game), old = Regex.Replace(save, "\"StayedOutside\":\\s*\"[^\"]*\",", "");
        Assert.That(old, Has.Length.LessThan(save.Length));
        var loaded = Game.Load(old);
        var entity = loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<InteriorFightDB>()).Single(e => e.Id == colony.Id);
        Assert.That(entity.Blob<InteriorFightDB>().StayedOutside, Is.Null);
        using (var screen = new HeadlessClient(loaded, army.FactionOwnerID))
        {
            var before = screen.Client.GetGroundInterior(colony.Id).Report;
            Assert.That(JsonConvert.SerializeObject(before[0].Groups), Is.EqualTo(JsonConvert.SerializeObject(went)), "all but the tanks, of which it has no word");
            Assert.That(JsonConvert.SerializeObject(before[1]), Is.EqualTo(JsonConvert.SerializeObject(report[1])));
        }
    }

    [Test]
    public void TheReportOfABattle_IsInItsWindow_AndAClickOnARowPicksTheGroup()
    {
        var world = new World(_start).War();
        world.Run(TimeSpan.FromDays(3));
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var battle = screen.Client.GetGroundForces().Battles[0];
        Assert.That(battle.Clashes, Has.Count.GreaterThan(1));
        var clash = screen.Client.GetGroundClash(battle.Id, 0);
        TestContext.Out.WriteLine(Table(clash.BattleReport));
        AfterActionTests.AssertAddsUp(clash.Report);
        AfterActionTests.AssertAddsUp(clash.BattleReport);
        Assert.That(clash.BattleReport.Sum(s => s.Groups.Sum(g => g.Fired)), Is.GreaterThan(clash.Report.Sum(s => s.Groups.Sum(g => g.Fired))));
        Assert.That(clash.Report.SelectMany(s => s.Groups).Where(g => g.Id >= 0).Select(g => g.Id).Order(), Is.EqualTo(clash.Groups.Select(g => g.Id).Order()));

        var window = GroundBattleWindow.GetInstance();
        window.Open(battle.Id, 0, report: true);
        foreach (int scope in new[] { 0, 1 })
            foreach (int sight in new[] { 0, 1 })
            {
                typeof(GroundBattleWindow).GetField("_scope", HeadlessClient.Any)!.SetValue(window, scope);
                typeof(GroundBattleWindow).GetField("_sight", HeadlessClient.Any)!.SetValue(window, sight);
                screen.Frame(3);
            }
        Assert.That(Field<int>(window, "_group"), Is.EqualTo(-1));
        // Down the table, till a row is met.
        for (float y = 200; y < 500 && Field<int>(window, "_group") < 0; y += 9)
            screen.Click(300, y);
        Assert.That(Field<int>(window, "_group"), Is.GreaterThanOrEqualTo(0));
        Assert.That(clash.Groups[Field<int>(window, "_group")].Side, Is.Zero, "one's own side is the first");
        screen.Frame(3);
        window.Open(battle.Id, 0);
        Assert.That(Field<int>(window, "_view"), Is.Zero, "to watch it is to see the map");
        window.SetActive(false);
    }
}
