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
        Assert.That(items.Values.Where(c => c.ForSoldiers).Select(c => c.Id), Is.EquivalentTo(new[] { "field-glasses", "forward-observer-kit", "supply-pack", "ration-pack", "breaching-kit", "smoke-grenades", "medical-kit", "field-toolkit" }));
        // The Spice Harvester Rig (Canopus spice) is equipment too: what makes a vehicle a harvester.
        Assert.That(items.Values.Where(c => !c.ForSoldiers).Select(c => c.Id), Is.EquivalentTo(new[] { "commander-periscope", "scout-optics", "gun-sight", "fire-direction-suite", "ammunition-crate", "supply-rack", "ration-box", "smoke-dischargers", "field-hospital", "recovery-rig", "air-search-radar", "recon-camera-suite", "spice-harvester-rig", "spice-processor" }));
        Assert.That(items.Values.Where(c => c.Observer).Select(c => c.Id), Is.EquivalentTo(new[] { "forward-observer-kit", "fire-direction-suite", "recon-camera-suite" }));
        Assert.That((items["ammunition-crate"].SupplyPoints, items["supply-rack"].SupplyPoints, items["supply-pack"].SupplyPoints, items["scout-optics"].SupplyPoints), Is.EqualTo((400.0, 150.0, 20.0, 0.0)));
        Assert.That(items["forward-observer-kit"].Text, Is.EqualTo("directs artillery and strikes from orbit; spots 40 % further than plain eyes"));

        (string Problem, Dictionary<string, string> Stats) Look(string species, IEnumerable<string> parts)
        {
            var preview = server.PreviewGroundDesign(session, new GroundDesignSpec("Test", species, parts.ToList(), 2));
            foreach (var s in preview.Stats.Where(s => s.Section is "Equipment" or "Supplies" or "Rations" or "Spotting" or "Weapons"))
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
        var fed = Look(human, _rifleman.Append("ration-pack"));
        Assert.That((fed.Problem, fed.Stats["Rations: Food and water"], fed.Stats.ContainsKey("Supplies: Supply points")), Is.EqualTo(("", "8 kg: 4 days at rest or riding, 2 days marching on foot", false)));
        Assert.That(fed.Stats["Equipment: A soldier can carry"], Is.EqualTo("2 items and 25 kg; 1 and 17 kg left"));
        Assert.That((items["ration-pack"].RationsKg, items["ration-pack"].Text, items["ration-box"].RationsKg, items["ration-box"].SupplyPoints), Is.EqualTo((8.0, "8 kg of food and water, for people only", 60.0, 0.0)));

        Assert.That(Look(human, _rifleman.Concat(new[] { "field-glasses", "field-glasses", "forward-observer-kit" })).Problem, Is.EqualTo("A soldier carries at most 2 items of equipment, and this one has 3."));
        Assert.That(Look(human, _rifleman.Concat(new[] { "supply-pack", "forward-observer-kit" })).Problem, Is.EqualTo("A soldier carries at most 25 kg of equipment, and this one has 29 kg."));
        Assert.That(Look(human, _rifleman.Append("fire-direction-suite")).Problem, Does.Contain("cannot carry"));

        // Not only a truck, and not only a scout.
        var tank = world.Game.StartingGameData.GroundDesigns["light-scout-tank"].Components.Where(c => !items.ContainsKey(c)).ToList();
        var fitted = Look("", tank.Append("fire-direction-suite").Append("supply-rack"));
        Assert.That((fitted.Problem, fitted.Stats["Supplies: Supply points"]), Is.EqualTo(("", "150")));
        Assert.That(fitted.Stats["Equipment: Forward observer"], Does.StartWith("yes"));
        int crew = tank.Count(c => c == "crewman");
        Assert.That(Look("", tank.Append("ration-box")).Stats["Rations: Food and water"], Is.EqualTo(FormattableString.Invariant($"60 kg: {30.0 / crew:0.#} days for its crew of {crew}")));
        var loaded = Look("", tank.Concat(Enumerable.Repeat("supply-rack", 6)));
        Assert.That((loaded.Problem, loaded.Stats["Supplies: Supply points"]), Is.EqualTo(("", "900")), "the hull grows round them");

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
        world.Raise("Blue home", "Blue army", ArmyPosture.Attack);
        Saved(new MarchArmyCommand(army, world.Colony("Blue home").Id));
        var onTheMarch = Save(world.Game);
        var told = new List<string>();
        foreach (var w in new[] { world, new World(onTheMarch) })
        {
            Assert.That(w.Game.StartingGameData.GroundDesigns[observers].Components, Is.EquivalentTo(scout));
            Assert.That(w.Game.StartingGameData.GroundComponents["fire-direction-suite"].Observer, Is.True);
            w.Run(TimeSpan.FromHours(72));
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
