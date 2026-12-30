using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Assaults by groups that have both soldiers and vehicles: the soldiers go in, the vehicles wait outside, and afterwards they are one group again.</summary>
public partial class ArmyTests
{
    /// <summary>A group of Red's or Blue's own: ten soldiers with two trucks.</summary>
    static string Lorried(World world, string colony, string soldier = "assault-trooper")
    {
        var (made, session) = Client(world, colony);
        using var server = made;
        var result = server.SubmitCommand(session, new SaveGroundGroupCommand(world.Colony(colony).FactionOwnerID,
            new GroundGroupSpec("", "Lorried section", new Dictionary<string, int> { [soldier] = 10, ["troop-truck"] = 2 })));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        return result.CommandId!;
    }

    static List<GroupState> Groups(Entity army) => army.Blob<ArmyDB>().Groups;
    static int Trucks(IEnumerable<GroupState> groups) => groups.Sum(g => g.Members.Where(m => m.DesignId == "troop-truck").Sum(m => m.Count));
    static int Soldiers(GroupState g, bool living) => g.Members.Where(m => m.DesignId != "troop-truck" && ((m.Condition & GroundCondition.Out) == 0) == living).Sum(m => m.Count);

    static void ToTheEnd(World world, Entity colony)
    {
        for (int i = 0; i < 20 && !Fight(colony).Over; i++)
            world.Run(TimeSpan.FromMinutes(10));
        Assert.That(Fight(colony).Over, Is.True);
    }

    [Test]
    public void AMixedGroup_LeavesItsTrucksOutside_AndIsWholeAgainAfterTheAssault()
    {
        var world = new World(_start);
        string group = Lorried(world, "Red home");
        var colony = world.Colony("Blue home");
        colony.Blob<ColonyInfoDB>().Population[colony.Blob<ColonyInfoDB>().Population.Keys.First()] = 20000;
        var army = GroundArmies.Raise(world.Colony("Red home"), "Red army", new Dictionary<string, int> { [group] = 5, ["tank-squad"] = 1 }, ArmyPosture.Attack);
        // One truck cannot drive, one is wrecked, and two soldiers of the same group are dead: none of that is changed by the assault.
        var hurt = Groups(army).First(g => g.GroupDesignId == group);
        var before = new List<GroupMembers> { new("assault-trooper", GroundCondition.NoEffect, 8), new("assault-trooper", GroundCondition.Out, 2), new("troop-truck", GroundCondition.MobilityOut, 1), new("troop-truck", GroundCondition.Out, 1) };
        Groups(army)[Groups(army).IndexOf(hurt)] = hurt with { Members = before };
        var fuel = Groups(army).ToDictionary(g => g.Id, g => g.Ammo[ClashRunner.Fuel]);

        Assert.That(GroundArmies.March(army, BlueSite), Is.True);
        world.Run(army.Blob<ArmyDB>().ArrivesAt(GroundArmies.RulesOf(world.Game), GroundArmies.RadiusM(GroundArmies.BodyOf(army))) - world.Now, 4);
        world.Run(TimeSpan.FromSeconds(5));
        var db = Fight(colony);
        var inside = db.Frames[0].Groups.Where(g => g.Side == 0).ToList();
        Assert.That(inside.Select(g => g.State.Members.Sum(m => m.Count)).OrderBy(n => n), Is.EqualTo(new[] { 8, 10, 10, 10, 10 }), "the living soldiers");
        Assert.That(inside.SelectMany(g => g.State.Members).Select(m => m.DesignId).Distinct(), Is.EqualTo(new[] { "assault-trooper" }));
        Assert.That(inside.All(g => !g.State.Ammo.ContainsKey(ClashRunner.Fuel)), Is.True);
        Assert.That(army.Blob<ArmyDB>().AssaultId, Is.EqualTo(colony.Id));
        Assert.That(Trucks(Groups(army)), Is.EqualTo(10), "they are still the army's");
        using (var screen = new HeadlessClient(world.Game, army.FactionOwnerID))
            Assert.That(screen.Client.GetGroundForces().Armies.Single(a => a.Id == army.Id).Strength, Is.EqualTo(50 + 10 + 3), "the player sees all of them, once");

        // Saved in the middle, it comes to the same end.
        world.Run(TimeSpan.FromMinutes(1));
        var loaded = new World(Save(world.Game));
        foreach (var w in new[] { world, loaded })
        {
            ToTheEnd(w, w.Colony("Blue home"));
            var end = Fight(w.Colony("Blue home")).Fight!;
            var its = Groups(w.Army("Red army"));
            TestContext.Out.WriteLine($"{end.Outcome}: {string.Join("; ", its.Select(g => $"{g.Id} {g.Morale:0} {string.Join(", ", g.Members)}"))}");
            Assert.That(its, Has.Count.EqualTo(6));
            Assert.That(Trucks(its), Is.EqualTo(10), "none lost, none twice");
            foreach (var g in its.Where(g => g.GroupDesignId == group))
            {
                var fought = end.Groups.Single(f => f.Side == 0 && f.State.Id % 1000 == g.Id);
                Assert.That(Soldiers(g, true) + Soldiers(g, false), Is.EqualTo(fought.Surrendered && end.Outcome == InteriorOutcome.Held ? 0 : 10));
                Assert.That(g.Ammo[ClashRunner.Fuel], Is.EqualTo(fuel[g.Id]));
                if (fought.Surrendered)
                    continue;
                Assert.That(g.Morale, Is.EqualTo(fought.State.Morale));
                foreach (var (round, left) in fought.State.Ammo)
                    Assert.That(g.Ammo[round], Is.EqualTo(left), "what they fired is gone");
            }
            var again = its.Single(g => g.Id == Groups(army).First(x => x.Members.Any(m => m is { DesignId: "troop-truck", Condition: GroundCondition.Out })).Id);
            Assert.That(again.Members.Where(m => m.DesignId == "troop-truck"), Is.EquivalentTo(before.Skip(2)), "neither repaired nor carried off");
            Assert.That(Soldiers(again, false), Is.GreaterThanOrEqualTo(2));
        }
        Assert.That(loaded.Record, Is.EqualTo(world.Record));
    }

    /// <summary>With all its soldiers dead or caught, the army has its trucks, and they go where it is told.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void WhenNoSoldierComesBack_TheTrucksAreStillThere(bool caught)
    {
        var world = new World(_start);
        string group = Lorried(world, "Red home");
        var colony = world.Colony("Blue home");
        var army = StandAt(GroundArmies.Raise(world.Colony("Red home"), "Red army", new Dictionary<string, int> { [group] = 2 }, ArmyPosture.Defend), BlueSite, ArmyPosture.Attack);
        world.Run(TimeSpan.FromSeconds(3));
        var db = Fight(colony);
        db.Fight = db.Fight! with
        {
            Groups = db.Fight!.Groups.Select(g => g.Side == 1 ? g : caught ? g with { Surrendered = true }
                : g with { State = g.State with { Members = g.State.Members.Select(m => m with { Condition = GroundCondition.Out }).ToList() } }).ToList(),
        };
        Assert.That(GroundArmies.March(army, RedSite), Is.False, "they are busy");
        GroundArmies.SetPosture(army, ArmyPosture.Withdraw);
        ToTheEnd(world, colony);
        Assert.That(db.Fight!.Outcome, Is.EqualTo(InteriorOutcome.Held));
        Assert.That(army.IsValid, Is.True);
        Assert.That((Trucks(Groups(army)), Groups(army).Sum(g => Soldiers(g, true))), Is.EqualTo((4, 0)));
        Assert.That((army.Blob<ArmyDB>().Posture, army.Blob<ArmyDB>().Marching), Is.EqualTo((ArmyPosture.Withdraw, true)), "ordered away meanwhile, it goes home");
        // Trucks alone take nothing.
        StandAt(army, BlueSite, ArmyPosture.Attack);
        world.Run(TimeSpan.FromDays(2));
        Assert.That((army.Blob<ArmyDB>().AssaultId, Fight(colony)), Is.EqualTo((-1, db)));
    }

    [Test]
    public void AGarrisonOfMixedGroups_FightsInside_AndTakesItsTrucksAlongWhenItLoses()
    {
        var world = new World(_start);
        string group = Lorried(world, "Blue home", "rifle-soldier");
        var colony = world.Colony("Blue home");
        var guard = GroundArmies.Raise(colony, "Blue guard", new Dictionary<string, int> { [group] = 1 }, ArmyPosture.Defend);
        // They have just met, so there is no battle outside first.
        guard.Blob<ArmyDB>().NoContactBefore = world.Now.AddDays(1);
        StandAt(GroundArmies.Raise(world.Colony("Red home"), "Red army", new Dictionary<string, int> { ["assault-section"] = 9 }, ArmyPosture.Defend), BlueSite, ArmyPosture.Attack);
        world.Run(TimeSpan.FromSeconds(3));
        var db = Fight(colony);
        Assert.That(db.Parties.Single(p => p.ArmyId == guard.Id).Side, Is.EqualTo(1));
        Assert.That(db.Frames[0].Groups.Where(g => g.Side == 1).SelectMany(g => g.State.Members).Any(m => m.DesignId == "troop-truck"), Is.False);
        ToTheEnd(world, colony);
        Assert.That(db.Fight!.Outcome, Is.EqualTo(InteriorOutcome.Captured));
        Assert.That(guard.IsValid, Is.True);
        Assert.That(Trucks(Groups(guard)), Is.EqualTo(2));
        Assert.That((guard.Blob<ArmyDB>().HomeColonyId, guard.Blob<ArmyDB>().Marching), Is.EqualTo((world.Colony("Blue north").Id, true)));
    }

    /// <summary>An army that came to a colony when mixed groups could not go in stands there on Attack with nothing planned. It goes in with the next day at the latest.</summary>
    [TestCase("day")]
    [TestCase("load")]
    [TestCase("march")]
    [TestCase("posture")]
    public void AnArmyStuckBeforeAColony_GoesIn(string by)
    {
        var world = new World(_start);
        string group = Lorried(world, "Red home");
        var army = GroundArmies.Raise(world.Colony("Red home"), "Red army", new Dictionary<string, int> { [group] = 2, ["tank-squad"] = 1 }, ArmyPosture.Defend);
        // The day of the armies has begun then.
        world.Run(TimeSpan.FromHours(1));
        StandAt(army, BlueSite, ArmyPosture.Attack).Blob<ArmyDB>().NextEvent = null;
        world.Run(TimeSpan.FromHours(1));
        Assert.That(world.Colony("Blue home").HasDataBlob<InteriorFightDB>(), Is.False, "it is stuck");
        if (by == "day")
            for (int i = 0; i < 1440 && army.Blob<ArmyDB>().AssaultId < 0; i++)
                world.Run(TimeSpan.FromMinutes(1));
        else if (by == "load")
            world = new World(Save(world.Game));
        else if (by == "march")
            Assert.That(GroundArmies.March(army, BlueSite), Is.True);
        else
            GroundArmies.SetPosture(army, ArmyPosture.Attack);
        world.Run(TimeSpan.FromSeconds(5));
        Assert.That(world.Army("Red army").Blob<ArmyDB>().AssaultId, Is.EqualTo(world.Colony("Blue home").Id));
        ToTheEnd(world, world.Colony("Blue home"));
        Assert.That(Trucks(Groups(world.Army("Red army"))), Is.EqualTo(4));
    }

    [Test]
    public void ALoad_StartsNoAssault_OfAnArmyThatDefends_OrHasOnlyVehicles()
    {
        var world = new World(_start);
        string group = Lorried(world, "Red home");
        StandAt(GroundArmies.Raise(world.Colony("Red home"), "Waiting", new Dictionary<string, int> { [group] = 1 }, ArmyPosture.Defend), BlueSite, ArmyPosture.Defend);
        StandAt(GroundArmies.Raise(world.Colony("Red home"), "Tanks", new Dictionary<string, int> { ["tank-squad"] = 1 }, ArmyPosture.Defend), BlueSite, ArmyPosture.Attack);
        world = new World(Save(world.Game));
        world.Run(TimeSpan.FromHours(1));
        Assert.That(world.Colony("Blue home").HasDataBlob<InteriorFightDB>(), Is.False);
    }
}
