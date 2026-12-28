using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The Prospect goal on the Warp Tech Start: Luna Concord (Nimble Expansion) starts with its Prospector and no yard. Without a belt
/// miner (here its starting Prospector is taken away) its brain puts up a shipyard and orders a belt miner with a Passive Sensor S50
/// there; it sends a miner prospecting the main belt, and sends it to look at an odd rock its own sensors have tracked once that rock
/// is back in the belt on its confirming pass. Each step is driven by brain passes; the yard and the ship are placed by the test rather
/// than built over years of clock (Luna's construction site would take about seven years over the yard).
/// </summary>
[TestFixture]
[NonParallelizable]
public class ProspectGoalTests
{
    Game _game = null!;
    Entity _luna = null!;
    FactionInfoDB _info = null!;
    FactionAiDB _db = null!;
    StarSystem _sol = null!;

    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    [SetUp]
    public void SetUp()
    {
        _game = FactionAiTests.NewGame(12345678);
        FactionAi.Tick(_game, Now);
        _luna = FactionAiTests.Faction(_game, "Luna Concord");
        if (!_luna.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
        if (!_luna.TryGetDataBlob<FactionAiDB>(out var factionAiDB)) throw new KeyNotFoundException(nameof(FactionAiDB));
        _db = factionAiDB;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
    }

    string Log => string.Join("\n", _db.Log.Select(d => d.ToString()));

    Entity Colony => _info.Colonies.First(c => c.IsValid);

    /// <summary>Luna's starting Prospector.</summary>
    Entity StartingProspector()
        => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => s.FactionOwnerID == _luna.Id && ProspectPlanner.IsBeltMiner(s));

    Entity Miner(ShipDesign design, string name)
    {
        var body = NameLookup.GetFirstEntityWithName(_sol, "Luna");
        if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double r = massVolumeDB.RadiusInM * 4;
        var ship = ShipFactory.CreateShip(design, _luna, new Vector3(r, 0, 0), body, name);
        CargoTransferProcessor.AddRemoveCargoMass(ship, _info.Data.CargoGoods.GetAny("methalox")!, 1_000_000);
        var captain = CommanderFactory.Create(_sol, _luna.Id, CommanderFactory.CreateShipCaptain(_game));
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        shipInfoDB.CommanderID = captain.Id;
        return ship;
    }

    [Test]
    public void LunaConcord_BuildsUpFromNoYard_ToAnS50BeltMiner_ProspectingTheBelt()
    {
        Assert.That(_db.Profile.Has(FactionGoalType.Prospect), Is.True, "Nimble Expansion prospects");
        // The fallback when Luna has lost its starting Prospector.
        StartingProspector().Destroy();
        Assert.That(_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Any(s => s.IsValid && s.FactionOwnerID == _luna.Id && ProspectPlanner.IsBeltMiner(s)), Is.False, "no belt miner now");

        // The design: the catalog's Prospector, a Passive Sensor S50 and an asteroid miner, granted from parts Luna holds.
        var design = FactionAi.ShipDesigns.DesignFor(_game, _luna, AiShipRole.BeltMiner);
        Assert.That(design, Is.Not.Null);
        Assert.That(design!.Components.Any(c => c.design.UniqueID == "default-design-passive-sensor-s50"), Is.True, design.Name);
        Assert.That(design.Components.Any(c => c.design.HasAttribute<AsteroidMinerAtb>()), Is.True, design.Name);
        Assert.That(FactionAiTools.LineFor(Colony, design), Is.Null, "no yard at Luna yet");

        // 1. No yard: the Economy goal starts a shipyard (queued, or waiting on its materials).
        for (int pass = 0; pass < 4 && !(_db.Log.Any(d => d.Reason.Contains("a shipyard to build a belt miner"))
                                         && _db.Log.Any(d => d.Reason.Contains("a shipyard first"))); pass++)
            FactionAi.RunPass(_game, _luna, Now.AddDays(pass));
        Assert.That(_db.Log.Any(d => d.Goal == FactionGoalType.Economy && d.Reason.Contains("a shipyard to build a belt miner") && d.Accepted),
            Is.True, Log);
        Assert.That(_db.Log.Any(d => d.Goal == FactionGoalType.Prospect && d.Reason.Contains("a shipyard first")), Is.True, Log);

        // 2. With the yard up, the belt miner is ordered there.
        _db.Builds.Clear();
        Colony.AddComponent(new ComponentInstance(_info.ComponentDesigns["default-design-shipyard"]));
        var line = FactionAiTools.LineFor(Colony, design);
        Assert.That(line, Is.Not.Null, "the yard builds the Prospector");
        FactionAi.RunPass(_game, _luna, Now.AddDays(10));
        if (!Colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        var jobs = industryAbilityDB.ProductionLines.Values.SelectMany(l => l.Jobs).ToList();
        Assert.That(jobs.Any(j => j.ItemGuid == design.UniqueID), Is.True, Log);
        Assert.That(_db.Log.Any(d => d.Goal == FactionGoalType.Prospect && d.Action == nameof(QueueIndustryJobCommand) && d.Accepted), Is.True, Log);

        // 3. The miner, once built, goes prospecting a belt body.
        var miner = Miner(design, "Lode Star");
        FactionAi.RunPass(_game, _luna, Now.AddDays(20));
        var sent = _db.Log.LastOrDefault(d => d.Goal == FactionGoalType.Prospect && d.Action == nameof(MoveToBodyCommand) && d.TargetId == miner.Id);
        Assert.That(sent, Is.Not.Null, Log);
        Assert.That(sent!.Accepted, Is.True, sent.ToString());
        Assert.That(sent.Reason, Does.StartWith("prospect "));
        string bodyName = sent.Reason.Substring("prospect ".Length);
        Assert.That(ProspectPlanner.BeltBodies(_sol).Any(b => b.GetDefaultName() == bodyName), Is.True, bodyName + " is in the main belt");
        Assert.That(FactionAiTools.IsIdle(miner), Is.False, "the miner has its orders");
    }

    [Test]
    public void AnOddRockOurSensorsTrack_BackInTheBelt_GetsACloseLook_OnlyOnItsConfirmingPass()
    {
        var design = FactionAi.ShipDesigns.DesignFor(_game, _luna, AiShipRole.BeltMiner)!;
        var earth = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        // 4.5 years out the rock is near its second-to-last aphelion, about 3.1 AU from the Sun: in the belt, on its confirming pass.
        var rock = DoomAsteroidBeltSightingTests.SolStartRock(_sol, earth, 4.5);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(ProspectPlanner.SunDistanceAU(rock), Is.GreaterThan(ProspectPlanner.BeltInnerAU));
        Assert.That(Now, Is.GreaterThanOrEqualTo(DoomAsteroidComms.PublicSightingFrom(doom)));

        // Not seen by Luna: the miner just prospects.
        var first = Miner(design, "First Look");
        FactionAi.RunPass(_game, _luna, Now);
        Assert.That(_db.Log.Any(d => d.TargetId == first.Id && d.Reason.Contains("close look")), Is.False, Log);

        // Seen by Luna's own sensors: the next idle miner goes to look at it.
        doom.DetectedBy[_luna.Id] = Now;
        var second = Miner(design, "Second Look");
        FactionAi.RunPass(_game, _luna, Now.AddDays(1));
        var look = _db.Log.LastOrDefault(d => d.TargetId == second.Id && d.Action == nameof(MoveToBodyCommand));
        Assert.That(look, Is.Not.Null, Log);
        Assert.That(look!.Reason, Does.Contain("close look"));
        Assert.That(look.Accepted, Is.True, look.ToString());

        // A rock on an earlier pass (more than 4.75 years out) is only an odd rock: no close look yet.
        var early = DoomAsteroidBeltSightingTests.SolStartRock(_sol, earth, 7.25);
        if (!early.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        doomsdayAsteroidDB.DetectedBy[_luna.Id] = Now;
        rock.Destroy();
        var third = Miner(design, "Third Look");
        FactionAi.RunPass(_game, _luna, Now.AddDays(2));
        Assert.That(_db.Log.Any(d => d.TargetId == third.Id && d.Reason.Contains("close look")), Is.False, Log);
    }
}
