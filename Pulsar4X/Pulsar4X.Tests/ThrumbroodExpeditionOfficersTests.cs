using System;
using System.IO;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Fleets;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>Loads a copy of Jon's ThrumbroodDiscovery.sav (ADA_THRUMBROOD_SAVE) and checks the expedition officer setup.</summary>
[TestFixture]
public class ThrumbroodExpeditionOfficersTests
{
    static CommanderDB Db(Entity e) { e.TryGetDataBlob<CommanderDB>(out var db); return db!; }
    static string Name(Entity e) => e.TryGetDataBlob<NameDB>(out var n) ? n.DefaultName : "";

    [Test]
    public void LoadingTheThrumbroodSave_SetsUpTheExpeditionOfficers()
    {
        string? path = Environment.GetEnvironmentVariable("ADA_THRUMBROOD_SAVE");
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            Assert.Ignore("Set ADA_THRUMBROOD_SAVE to a copy of ThrumbroodDiscovery.sav");
        var game = Game.LoadFromFile(path!);
        var fleet = game.GlobalManagerDictionary.Values.SelectMany(m => m.GetAllEntitiesWithDataBlob<FleetDB>())
            .Single(f => Name(f) == ThrumbroodExpeditionOfficers.FleetName);
        var ships = FleetChildDuty.Descendants(fleet).Where(s => s.HasDataBlob<ShipInfoDB>()).ToList();
        Entity Ship(string key) => ships.Single(s => Name(s).EndsWith(key));
        Entity Captain(string key)
        {
            var s = Ship(key);
            s.TryGetDataBlob<ShipInfoDB>(out var info);
            Assert.That(s.Manager!.TryGetEntityById(info!.CommanderID, out var c), Is.True, key + " has a captain");
            return c!;
        }
        int Skill(Entity p, SkillDomain d) => CommanderSkills.Get(Db(p), d);

        foreach (var key in new[] { "Guardian", "Sentinel", "Vigilant", "Resolute", "Pathfinder" })
        {
            var c = Captain(key);
            TestContext.Out.WriteLine($"{key}: {Db(c).Name} rank {Db(c).Rank} Command {Skill(c, SkillDomain.Command)} Nav {Skill(c, SkillDomain.Nav)} Survey {Skill(c, SkillDomain.Survey)} caution {OfficerDoctrine.Of(Db(c)).Caution:0.00} {(OfficerDoctrine.Of(Db(c)).Bold ? "Bold" : OfficerDoctrine.Of(Db(c)).Cautious ? "Cautious" : "Balanced")}");
            Assert.That(Skill(c, SkillDomain.Command), Is.GreaterThan(0), key + " captain has Command");
        }
        var navs = new[] { "Sentinel", "Vigilant", "Resolute", "Pathfinder" }.Select(k => Skill(Captain(k), SkillDomain.Nav)).ToList();
        Assert.That(navs.Distinct().Count(), Is.EqualTo(navs.Count), "other captains have differing Nav");
        Assert.That(Skill(Captain("Pathfinder"), SkillDomain.Survey), Is.GreaterThan(0));

        Ship("Guardian").TryGetDataBlob<FlagBridgeDB>(out var flag);
        Assert.That(flag!.FlagOfficerID, Is.EqualTo(Captain("Guardian").Id), "Guardian captain is the Flag Officer");
        var fo = Captain("Guardian");
        Assert.That(Skill(fo, SkillDomain.Command), Is.GreaterThanOrEqualTo(25));
        Assert.That(Skill(fo, SkillDomain.Nav), Is.GreaterThanOrEqualTo(25));

        var spare = game.GlobalManagerDictionary.Values.SelectMany(m => m.GetAllEntitiesWithDataBlob<CommanderDB>())
            .Single(p => Db(p).Name == ThrumbroodExpeditionOfficers.SpareOfficerName);
        Assert.That(spare.FactionOwnerID, Is.EqualTo(fleet.FactionOwnerID));
        Assert.That(Db(spare).AssignedTo, Is.EqualTo(-1), "spare officer is free");
        Assert.That(ships.Any(s => s.TryGetDataBlob<ShipInfoDB>(out var i) && i.CommanderID == spare.Id), Is.False);
        Assert.That(Skill(spare, SkillDomain.Command), Is.GreaterThanOrEqualTo(25));
        Assert.That(Skill(spare, SkillDomain.Nav), Is.GreaterThanOrEqualTo(25));
        var foD = OfficerDoctrine.Of(Db(fo));
        var spD = OfficerDoctrine.Of(Db(spare));
        TestContext.Out.WriteLine($"Flag Officer {Db(fo).Name}: {(foD.Bold ? "Bold" : "Cautious")} ({foD.Caution:0.00}); spare {Db(spare).Name}: {(spD.Bold ? "Bold" : "Cautious")} ({spD.Caution:0.00}) Command {Skill(spare, SkillDomain.Command)} Nav {Skill(spare, SkillDomain.Nav)}");
        Assert.That(foD.Bold || foD.Cautious, Is.True);
        Assert.That(spD.Bold || spD.Cautious, Is.True);
        Assert.That(foD.Bold, Is.Not.EqualTo(spD.Bold), "opposite Caution");

        // Loading the saved result again changes nothing.
        var again = Game.Load(Game.Save(game));
        var spareCount = again.GlobalManagerDictionary.Values.SelectMany(m => m.GetAllEntitiesWithDataBlob<CommanderDB>())
            .Count(p => Db(p).Name == ThrumbroodExpeditionOfficers.SpareOfficerName);
        Assert.That(spareCount, Is.EqualTo(1));
    }
}
