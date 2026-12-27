using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Items of equipment that any unit can take along: optics, the gear of a forward observer, and supplies for others.</summary>
public partial class ArmyTests
{
    static readonly string[] _rifleman = { "helmet", "uniform", "rifle" };

    [Test]
    public void Equipment_IsOneList_WithWhatEachItemAdds_AndLimitsToWhatAUnitTakes()
    {
        var world = new World(_start);
        var (made, session) = Client(world, "Red home");
        using var server = made;
        var forces = server.GetGroundForces(session);
        var items = forces.Components.Where(c => c.Kind == GroundPartKind.Equipment).ToDictionary(c => c.Id);
        Assert.That(items.Values.Where(c => c.ForSoldiers).Select(c => c.Id), Is.EquivalentTo(new[] { "field-glasses", "forward-observer-kit", "supply-pack", "breaching-kit", "smoke-grenades", "medical-kit", "field-toolkit" }));
        Assert.That(items.Values.Where(c => !c.ForSoldiers).Select(c => c.Id), Is.EquivalentTo(new[] { "commander-periscope", "scout-optics", "fire-direction-suite", "ammunition-crate", "supply-rack", "smoke-dischargers", "field-hospital", "recovery-rig", "air-search-radar", "recon-camera-suite" }));
        Assert.That(items.Values.Where(c => c.Observer).Select(c => c.Id), Is.EquivalentTo(new[] { "forward-observer-kit", "fire-direction-suite", "recon-camera-suite" }));
        Assert.That((items["ammunition-crate"].SupplyPoints, items["supply-rack"].SupplyPoints, items["supply-pack"].SupplyPoints, items["scout-optics"].SupplyPoints), Is.EqualTo((400.0, 150.0, 20.0, 0.0)));
        Assert.That(items["forward-observer-kit"].Text, Is.EqualTo("directs artillery and strikes from orbit; spots 40 % further than plain eyes"));

        (string Problem, Dictionary<string, string> Stats) Look(string species, IEnumerable<string> parts)
        {
            var preview = server.PreviewGroundDesign(session, new GroundDesignSpec("Test", species, parts.ToList(), 2));
            foreach (var s in preview.Stats.Where(s => s.Section is "Equipment" or "Supplies" or "Spotting" or "Weapons"))
                TestContext.Out.WriteLine($"{s.Section}: {s.Name} {s.Value}");
            return (preview.Problem, preview.Stats.GroupBy(s => $"{s.Section}: {s.Name.Trim()}").ToDictionary(s => s.Key, s => s.First().Value));
        }

        const string human = "species-human";
        var plain = Look(human, _rifleman);
        Assert.That((plain.Stats["Equipment: Items"], plain.Stats["Equipment: Forward observer"], plain.Stats["Spotting: Spotting range"]), Is.EqualTo(("none", "no", "1200 m to a moving soldier, with plain eyes")));
        var observer = Look(human, _rifleman.Append("forward-observer-kit"));
        Assert.That(observer.Problem, Is.Empty);
        Assert.That(observer.Stats["Equipment: Forward observer"], Does.StartWith("yes: artillery and ships in orbit"));
        Assert.That(observer.Stats["Equipment: A soldier can carry"], Is.EqualTo("2 items and 25 kg; 1 and 16 kg left"));
        Assert.That(observer.Stats["Spotting: Spotting range"], Does.StartWith("1700 m"));
        var carrier = Look(human, _rifleman.Append("supply-pack"));
        Assert.That((carrier.Problem, carrier.Stats["Supplies: Supply points"]), Is.EqualTo(("", "20")));

        Assert.That(Look(human, _rifleman.Concat(new[] { "field-glasses", "field-glasses", "forward-observer-kit" })).Problem, Is.EqualTo("A soldier carries at most 2 items of equipment, and this one has 3."));
        Assert.That(Look(human, _rifleman.Concat(new[] { "supply-pack", "forward-observer-kit" })).Problem, Is.EqualTo("A soldier carries at most 25 kg of equipment, and this one has 29 kg."));
        Assert.That(Look(human, _rifleman.Append("fire-direction-suite")).Problem, Does.Contain("cannot carry"));

        // Not only a truck, and not only a scout.
        var tank = world.Game.StartingGameData.GroundDesigns["light-scout-tank"].Components.Where(c => !items.ContainsKey(c)).ToList();
        var bare = Look("", tank);
        Assert.That(bare.Stats["Equipment: Room left for"], Does.Contain("Fire-direction suite").And.Contain("Supply rack"));
        var fitted = Look("", tank.Append("fire-direction-suite").Append("supply-rack"));
        Assert.That((fitted.Problem, fitted.Stats["Supplies: Supply points"]), Is.EqualTo(("", "150")));
        Assert.That(fitted.Stats["Equipment: Forward observer"], Does.StartWith("yes"));
        Assert.That(Look("", tank.Concat(Enumerable.Repeat("supply-rack", 40))).Problem, Does.Contain("does not fit"));

        // The designs of the game data are made of the same items.
        var truck = Look("", world.Game.StartingGameData.GroundDesigns["supply-truck"].Components);
        Assert.That((truck.Problem, truck.Stats["Supplies: Supply points"], truck.Stats["Equipment: Items"]), Is.EqualTo(("", "2400", "6 x Supply crate; 2.4 t")));
        var gun = Look("", world.Game.StartingGameData.GroundDesigns["field-howitzer"].Components);
        Assert.That(gun.Stats["Weapons: 105 mm howitzer"], Does.StartWith("artillery: ").And.Contain("600 to 8000 m away"));
        Assert.That(gun.Stats["Weapons: Accuracy"], Is.EqualTo("shells land some 35 m off with a forward observer, some 100 m off and 2 times slower without"));
    }

    [Test]
    public void AnObserverOfOnesOwn_IsSaved_Loaded_AndDirectsTheArtilleryOfItsArmy()
    {
        var world = new World(_start);
        world.Game.Settings.FreeArmies = true;
        var (made, session) = Client(world, "Red home");
        using var server = made;
        int red = world.Colony("Red home").FactionOwnerID, home = world.Colony("Red home").Id;
        string Saved(GameCommand command)
        {
            var result = server.SubmitCommand(session, command);
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            return result.CommandId!;
        }
        var scout = world.Game.StartingGameData.GroundDesigns["light-scout-tank"].Components.Where(c => c != "scout-optics").Append("fire-direction-suite").Append("supply-rack").ToList();
        string observers = Saved(new SaveGroundDesignCommand(red, new GroundDesignSpec("Eyes", "", scout, 2)));
        int army = int.Parse(Saved(new RaiseArmyCommand(home, "First army", new Dictionary<string, int>(TestForce) { [observers] = 2, ["field-howitzer-battery"] = 2, ["forward-observer-team"] = 1 }, GroundPosture.Attack)));
        world.Raise("Blue home", "Blue army", ArmyPosture.Defend);
        Saved(new MarchArmyCommand(army, world.Colony("Blue home").Id));
        var onTheMarch = Save(world.Game);
        var told = new List<string>();
        foreach (var w in new[] { world, new World(onTheMarch) })
        {
            Assert.That(w.Game.StartingGameData.GroundDesigns[observers].Components, Is.EquivalentTo(scout));
            Assert.That(w.Game.StartingGameData.GroundComponents["fire-direction-suite"].Observer, Is.True);
            w.Run(TimeSpan.FromHours(60));
            var (made2, session2) = Client(w, "Red home");
            using var other = made2;
            var battle = other.GetGroundForces(session2).Battles.Single();
            var clash = other.GetGroundClash(session2, battle.Id, 0);
            var report = w.Battles.Single().Reports[0];
            Assert.That(clash.Groups.Where(g => g.Kind == GroundUnitKind.Artillery), Has.Exactly(2).Items);
            Assert.That(clash.Groups.Where(g => g.Observer), Has.Exactly(3).Items);
            Assert.That(clash.Shelling.Select(s => (s.Beat, s.Rounds, s.Hits, s.Landed.Count)), Is.EqualTo(report.Events.OfType<GroupShelled>().Select(s => (s.Beat, s.Rounds, s.Hits, s.Rounds))));
            Assert.That(clash.Shelling.Where(s => s.Observer >= 0), Is.Not.Empty.And.All.Matches<GroundShellingView>(s => clash.Groups[s.Observer].Observer && clash.Groups[s.From].Kind == GroundUnitKind.Artillery));
            told.Add(string.Join("\n", clash.Log.Select(l => l.Text)));
        }
        Assert.That(told[0], Does.Contain("directed by "));
        Assert.That(told[1], Is.EqualTo(told[0]));
    }
}
