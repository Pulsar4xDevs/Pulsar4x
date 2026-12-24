using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.People;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>What a faction and its officers remember of their enemies, and how that changes the escort.</summary>
public class FleetSurveyIntelTests : FleetSurveyTestBase
{
    static readonly DamageEvent[] Blast = { new BlastHit(null!, 1e9, 0, "warhead") };

    MemoryBook Intel => _faction.Blob<FactionInfoDB>().Intel;

    ExpectedThreat Expect(DateTime? at = null) => CombatIntel.Expect(_fleet, FlagOfficer(), at ?? _epoch);

    /// <summary>One of ours is hit in this system, on a day of its own.</summary>
    void Hit(Entity ship, Entity attacker, bool destroyed, int day = 0)
        => CombatIntel.NoteHit(Game, ship.FactionOwnerID, _sys.ManagerID, CombatIntel.OfficersOver(ship), attacker, Blast, destroyed, _epoch.AddDays(day));

    [Test]
    public void AContactIsRemembered_AndTheMemoryFades()
    {
        Add(Surveyor("Vigilant"));
        Assert.That(Expect().Level, Is.Zero);

        Contact(_outer);
        var threat = Expect();
        Assert.That(threat.Level, Is.EqualTo(0.5).Within(0.01));
        Assert.That(threat.Reason, Does.Contain("in this system"));
        Assert.That(Expect(_epoch.AddDays(720)).Level, Is.LessThan(0.05));

        FlagOfficer().Doctrine = new OfficerDoctrine { Caution = 0.1f };
        Assert.That(Expect().Level, Is.EqualTo(0.25).Within(0.01), "a bold officer makes less of it");
    }

    [Test]
    public void AHitTeachesTheFactionTheWeapon_AndBothOfficersTheFight()
    {
        var ship = Add(Warship("Guardian"));
        var raider = Contact(_outer);
        var captain = BridgeTestKit.SeatCaptain(raider).Blob<CommanderDB>();
        Hit(ship, raider, destroyed: false);
        Hit(ship, raider, destroyed: false);

        Assert.That(Intel.Entries.Single(e => e.Kind == MemoryKind.WeaponSeen).Text, Is.EqualTo("missiles"));
        Assert.That(FlagOfficer().CombatMemory.Entries.Select(e => (e.Kind, e.Times)), Is.EqualTo(new[] { (MemoryKind.Fought, 1) }), "one fight a day");
        Assert.That(captain.CombatMemory.Entries.Select(e => e.Kind), Is.EqualTo(new[] { MemoryKind.Fought }));

        Hit(ship, raider, destroyed: true);
        Assert.That(FlagOfficer().CombatMemory.Entries.Exists(e => e.Kind == MemoryKind.ShipLost), Is.True);
        Assert.That(captain.CombatMemory.Entries.Exists(e => e.Kind == MemoryKind.EnemyBeaten), Is.True);
    }

    [Test]
    public void OurOwnFireAndAnUnknownSourceTeachNothing()
    {
        var ship = Add(Warship("Guardian"));
        Hit(ship, ship, destroyed: false);
        CombatIntel.NoteHit(Game, ship.FactionOwnerID, _sys.ManagerID, CombatIntel.OfficersOver(ship), null, Blast, false, _epoch);
        Assert.That(Intel.Entries, Is.Empty);
        Assert.That(FlagOfficer().CombatMemory.Entries, Is.Empty);
    }

    [Test]
    public void ShipsLostMakeAnOfficerWary_AndVictoriesTheOpposite()
    {
        var ship = Add(Warship("Guardian"));
        var raider = Contact(_outer);
        double before = Expect().Level;
        Hit(raider, ship, destroyed: true);
        double won = Expect().Level;
        Hit(ship, raider, destroyed: true);
        double lost = Expect().Level;

        Assert.That(won, Is.LessThan(before));
        Assert.That(lost, Is.GreaterThan(won));
    }

    [Test]
    public void ExpectedMissilesBringTheShipWithPointDefence_MoreEscorts_AndAReason()
    {
        Add(Surveyor("Resolute", guns: 3));
        var plain = Add(Warship("Plain"));
        var picket = Add(Warship("Shield"));
        picket.SetDataBlob(new PointDefenceDB());
        var surveyor = Add(Surveyor("Vigilant", guns: 1));
        Assert.That(ShareOf(PlanOnce(), plain)?.TargetEntityID, Is.EqualTo(surveyor.Id));
        Assert.That(ShareOf(PlanOnce(), picket)?.TargetEntityID, Is.EqualTo(_gate.Id), "one is enough in a quiet system");

        var raider = Contact(_star, 3e10);
        Hit(plain, raider, destroyed: false);
        var threat = Expect();
        Assert.That(threat.Missiles, Is.True);
        Assert.That(threat.Reason, Is.EqualTo("The last enemy we met carried missiles"));

        _order = new Goal(GoalType.SurveySystem) { TargetEntityID = _star.Id };
        var plan = PlanOnce();
        Assert.That(ShareOf(plan, picket)?.TargetEntityID, Is.EqualTo(surveyor.Id));
        Assert.That(ShareOf(plan, plain)?.TargetEntityID, Is.EqualTo(surveyor.Id));
    }

    [Test]
    public void TheMemoriesAreSavedAndCopied()
    {
        var ship = Add(Warship("Guardian"));
        Hit(ship, Contact(_outer), destroyed: true);

        var book = JsonConvert.DeserializeObject<MemoryBook>(JsonConvert.SerializeObject(Intel))!;
        Assert.That(book.Entries.Select(e => (e.Kind, e.OtherId, e.Text, e.Strength)),
            Is.EqualTo(Intel.Entries.Select(e => (e.Kind, e.OtherId, e.Text, e.Strength))));
        var copy = (CommanderDB)FlagOfficer().Clone();
        Assert.That(copy.CombatMemory.Entries, Has.Count.EqualTo(FlagOfficer().CombatMemory.Entries.Count));
        Assert.That(copy.CombatMemory, Is.Not.SameAs(FlagOfficer().CombatMemory));
    }
}

/// <summary>The memory is written by a real hit, not only by calling it.</summary>
public class FleetSurveyIntelHitTests
{
    [Test]
    public void ARealHitIsRemembered()
    {
        var kit = Weapons.OrdnanceTestKit.Quickstart();
        var ship = kit.Ship(kit.Faction, "Ours");
        var attacker = kit.Ship(kit.Enemy(), "Theirs");
        var captain = BridgeTestKit.SeatCaptain(ship).Blob<CommanderDB>();
        var impact = Pulsar4X.Damage.ShipFacing.GetFacing(ship, ship.StarSysDateTime).ImpactFrom(new Pulsar4X.Orbital.Vector3(-1, 0, 0));
        kit.Game.Damage.ResolveAndApply(ship, new DamageEvent[] { new BeamHit(impact, 2e6, 1, 700, 0.05, "") }, attacker);

        Assert.That(kit.Faction.Blob<FactionInfoDB>().Intel.Entries.Single(e => e.Kind == MemoryKind.WeaponSeen).Text, Is.EqualTo("beams"));
        Assert.That(captain.CombatMemory.Entries.Single().Kind, Is.EqualTo(MemoryKind.Fought));
    }
}
