using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Technology;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// What a faction brain remembers between passes, and how that and being passed over change its priorities
/// (docs/design/goals-memory-and-convenience.md, phase 6). The events are published by the test and the clock stands still:
/// only the date handed to each pass moves.
/// </summary>
[TestFixture]
[NonParallelizable]
public class FactionAiMemoryTests
{
    const int Raider = 987654;

    Game _game = null!;
    Entity _luna = null!;
    FactionInfoDB _info = null!;
    FactionAiDB _db = null!;

    DateTime Now => _game.TimePulse.GameGlobalDateTime;
    Entity Colony => _info.Colonies.First(c => c.IsValid);

    [SetUp]
    public void SetUp()
    {
        _game = FactionAiTests.NewGame(12345678);
        FactionAi.Tick(_game, Now);
        Use("Luna Concord");
    }

    void Use(string name)
    {
        _luna = FactionAiTests.Faction(_game, name);
        _info = _luna.Blob<FactionInfoDB>();
        _db = _luna.Blob<FactionAiDB>();
    }

    FactionAiContext Pass(DateTime at)
    {
        var ctx = FactionAi.RunPass(_game, _luna, at)!;
        Assert.That(_db.Faults, Is.Zero, Log);
        return ctx;
    }

    string Log => string.Join("\n", _db.Log.Select(d => d.ToString()));

    void Hit(Entity colony, DateTime at, int shooter)
        => _game.Events.Publish(Event.Create(EventType.TargetHit, at, "hit", shooter, colony.Manager!.ManagerID, colony.Id,
            new List<int> { _luna.Id }, _luna.Id));

    void Publish(EventType type, DateTime at, int? entityId)
        => _game.Events.Publish(Event.Create(type, at, "test", _luna.Id, Colony.Manager!.ManagerID, entityId));

    static double DefendUrgency(FactionAiDB db) => db.Weights[FactionGoalType.Defend].Urgency;

    // ------------------------------------------------------------------ raids

    [Test]
    public void ARaidBetweenPasses_RaisesDefend_AndABurstCountsOnce()
    {
        Pass(Now.AddDays(1));
        Assert.That(DefendUrgency(_db), Is.Zero, "nothing hostile, nothing remembered");
        Assert.That(_db.Memory, Is.Null, "an empty book is not kept");

        for (int round = 0; round < 200; round++)
            Hit(Colony, Now.AddDays(5).AddSeconds(round), Raider);
        Pass(Now.AddDays(20));

        var raid = _db.Memory!.Entries.Single(e => e.Kind == MemoryKind.Raided);
        Assert.That(raid.SubjectId, Is.EqualTo(Colony.Id));
        Assert.That(raid.OtherId, Is.EqualTo(Raider));
        Assert.That(raid.Times, Is.EqualTo(1), "200 rounds are one raid");
        Assert.That(DefendUrgency(_db), Is.EqualTo(0.6 * 0.5).Within(1e-6));

        Pass(Now.AddDays(40));
        Assert.That(raid.Times, Is.EqualTo(1), "the same events are not read twice");
        Assert.That(DefendUrgency(_db), Is.GreaterThan(0).And.LessThan(0.3), "and it fades");

        Pass(Now.AddDays(20 + 200));
        Assert.That(DefendUrgency(_db), Is.Zero, "until no guard is kept");
    }

    [Test]
    public void AShotAtAnotherFactionsColony_OrAtOurShip_IsNotARaid()
    {
        var other = FactionAiTests.Faction(_game, "Ceres Depot").Blob<FactionInfoDB>().Colonies.First();
        _game.Events.Publish(Event.Create(EventType.TargetHit, Now.AddDays(1), "hit", _luna.Id, other.Manager!.ManagerID, other.Id,
            new List<int> { _luna.Id }, other.FactionOwnerID));
        _game.Events.Publish(Event.Create(EventType.TargetHit, Now.AddDays(1), "hit", Raider, Colony.Manager!.ManagerID, 123456789,
            new List<int> { _luna.Id }, _luna.Id));
        Pass(Now.AddDays(2));
        Assert.That(_db.Memory, Is.Null);
    }

    [Test]
    public void ARaidedColony_GetsAnIdleArmedShip_AndOnlyOne()
    {
        Use("Ceres Depot");
        var body = Colony.Blob<ColonyInfoDB>().PlanetEntity;
        var dry = ArmedShip("Dry Guard", fuelled: false);
        var guard = ArmedShip("First Guard");
        var spare = ArmedShip("Second Guard");
        Pass(Now.AddDays(1));
        Assert.That(new[] { dry, guard, spare }.All(FactionAiTools.IsIdle), Is.True, "no reason to move yet");

        Hit(Colony, Now.AddDays(5), Raider);
        Pass(Now.AddDays(11));
        Pass(Now.AddDays(21));
        Pass(Now.AddDays(31));

        var sent = _db.Log.Where(d => d.Goal == FactionGoalType.Defend && d.Action == nameof(MoveToBodyCommand)).ToList();
        Assert.That(sent.Select(d => (d.TargetId, d.Accepted)), Is.EqualTo(new[] { (dry.Id, false), (guard.Id, true) }), Log);
        Assert.That(sent[1].Reason, Does.StartWith("stand by at "));
        Assert.That(guard.Blob<GoalsDB>().ActiveGoal!.TargetEntityID, Is.EqualTo(body.Id));
        Assert.That(_db.Log.Any(d => d.Action == nameof(QueueIndustryJobCommand) && d.Goal == FactionGoalType.Defend), Is.False,
            "no warship is ordered");
    }

    /// <summary>A captained ship round Earth that counts as armed.</summary>
    Entity ArmedShip(string name, bool fuelled = true)
    {
        var sol = (StarSystem)Colony.Manager!;
        var luna = FactionAiTests.Faction(_game, "Luna Concord");
        var design = FactionAi.ShipDesigns.DesignFor(_game, luna, AiShipRole.BeltMiner)!;
        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        var ship = ShipFactory.CreateShip(design, _luna, new Vector3(earth.Blob<MassVolumeDB>().RadiusInM * 4, 0, 0), earth, name);
        ship.Blob<ShipInfoDB>().CommanderID = CommanderFactory.Create(sol, _luna.Id, CommanderFactory.CreateShipCaptain(_game)).Id;
        ship.SetDataBlob(new FireControlAbilityDB());
        if (fuelled)
        {
            var thrust = ship.Blob<NewtonThrustAbilityDB>();
            var fuel = _info.Data.CargoGoods.GetAny(thrust.FuelType)!;
            var storage = ship.Blob<CargoStorageDB>();
            storage.AddCargoByUnit(fuel, (long)(ship.Blob<MassVolumeDB>().MassDry * 5 / Math.Max(1, fuel.MassPerUnit)));
            ship.Blob<MassVolumeDB>().UpdateMassTotal(storage);
            NewtonionMovementProcessor.UpdateNewtonThrustAbilityDB(ship);
        }
        return ship;
    }

    // ------------------------------------------------------------------ lost ships

    [Test]
    public void ALostShip_IsRememberedAtItsBody_OrInItsSystemWhenTheWreckIsGone()
    {
        // Any entity in orbit will do for the wreck.
        var wreck = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .First(s => s.FactionOwnerID == _luna.Id && s.GetSOIParentEntity() is { } p && !p.HasDataBlob<StarInfoDB>());
        var body = wreck.GetSOIParentEntity()!;
        Publish(EventType.ShipWrecked, Now.AddDays(1), wreck.Id);
        Publish(EventType.ShipWrecked, Now.AddDays(1), null);
        var ctx = Pass(Now.AddDays(2));

        var lost = _db.Memory!.Entries.Where(e => e.Kind == MemoryKind.ShipLost).ToList();
        Assert.That(lost, Has.Count.EqualTo(2));
        Assert.That(lost.Any(e => e.SubjectId == body.Id), Is.True);
        Assert.That(lost.Any(e => e.SubjectId == -1 && e.Text == Colony.Manager!.ManagerID), Is.True);
        Assert.That(FactionMemory.Appeal(ctx, body), Is.EqualTo(1 - 0.8 * 0.5).Within(1e-6), "less wanted now");
        Assert.That(FactionMemory.Appeal(ctx, NameLookup.GetFirstEntityWithName((StarSystem)Colony.Manager!, "Neptune")), Is.EqualTo(1));
    }

    // ------------------------------------------------------------------ shortages

    [Test]
    public void AShortage_RaisesThatColonysTarget_AndFades()
    {
        double normal = _db.Profile.FoodWaterDays;
        Publish(EventType.SupplyShortage, Now.AddDays(1), Colony.Id);
        var ctx = Pass(Now.AddDays(2));
        Assert.That(FactionMemory.FoodWaterDays(ctx, Colony), Is.EqualTo(normal * (1 + 0.5 * 0.4)).Within(1e-3));

        for (int i = 1; i <= 10; i++)
        {
            Publish(EventType.PopulationStarved, Now.AddDays(2 + i), Colony.Id);
            ctx = Pass(Now.AddDays(2 + i));
        }
        Assert.That(FactionMemory.FoodWaterDays(ctx, Colony), Is.GreaterThan(normal * 1.45).And.LessThanOrEqualTo(normal * 1.5), "never past half as much again");

        ctx = Pass(Now.AddDays(12 + 5 * 365));
        Assert.That(FactionMemory.FoodWaterDays(ctx, Colony), Is.EqualTo(normal).Within(normal * 0.01));
    }

    // ------------------------------------------------------------------ buildings given up

    [Test]
    public void ABuildingGivenUp_IsHeldAgainstTheMaterialsItLacked()
    {
        var lab = FactionAiTools.DesignOfTemplate(_info, "research-lab")!;
        _info.Money.AddIncome(Now, TransactionCategory.Trade, "test", 1_000_000_000m);
        _db.Builds.Clear();
        _db.Builds.Add(new FactionAiBuildIntent { ColonyId = Colony.Id, DesignId = lab.UniqueID, Since = Now.AddDays(-_db.Profile.BuildAbandonDays) });

        var ctx = Pass(Now.AddDays(1));

        Assert.That(_db.Log.Any(d => d.Action == "give up"), Is.True, Log);
        var starved = _db.Memory!.Entries.Where(e => e.Kind == MemoryKind.BuildStarved).ToList();
        Assert.That(starved, Is.Not.Empty);
        Assert.That(starved.All(e => e.SubjectId == Colony.Id && lab.ResourceCosts.ContainsKey(e.Text)), Is.True);
        Assert.That(FactionMemory.Starved(ctx, Colony, lab), Is.True);
        Assert.That(FactionMemory.Starved(Pass(Now.AddDays(200)), Colony, lab), Is.False, "tried in its usual place again later");
    }

    // ------------------------------------------------------------------ the ship's own book

    [Test]
    public void ProspectSkipsABodyItsMinerCouldNotReach()
    {
        var ship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => s.FactionOwnerID == _luna.Id && ProspectPlanner.IsBeltMiner(s));
        var nearest = ProspectPlanner.BeltBodies((StarSystem)ship.Manager!)
            .OrderBy(b => AiGeography.Distance(ship, b)).ThenBy(b => b.Id).First();
        if (!ship.TryGetDataBlob<GoalsDB>(out var goals))
            ship.SetDataBlob(goals = new GoalsDB());
        goals.Remember(MemoryKind.Unreachable, Now, nearest.Id);

        // Economy spends Luna's whole first budget, so Prospect gets one of its own here.
        var ctx = Pass(Now.AddDays(1));
        ctx.Goal = FactionGoalType.Prospect;
        ctx.CommandsLeft = 1;
        new ProspectPlanner().Plan(ctx);

        var sent = _db.Log.Single(d => d.Goal == FactionGoalType.Prospect && d.Action == nameof(MoveToBodyCommand));
        Assert.That(sent.Reason, Does.StartWith("prospect ").And.Not.EqualTo("prospect " + nearest.GetDefaultName()));
    }

    // ------------------------------------------------------------------ neglect

    /// <summary>
    /// A bloc has two commands a pass. With Economy using both every pass, Expand (0.1 against 1.0) is passed over until its
    /// neglect outweighs the difference. Research has an allowance of its own and is never passed over.
    /// </summary>
    [Test]
    public void ABlocsExpand_GetsItsTurn_WhileEconomyUsesEveryCommand()
    {
        Use("Americas Compact");
        _info.Money.AddIncome(Now, TransactionCategory.Trade, "test", 1_000_000_000_000m);

        // Start near the point where neglect outweighs Economy, so the test does not run hundreds of passes.
        int passes = 0;
        int seeded = 0;
        do
        {
            // Six bids to withdraw keep Economy as ready as a goal can be, and use up the pass's commands.
            _db.Builds.Clear();
            var busy = new FactionAiBuildIntent { ColonyId = Colony.Id, Releasing = true };
            for (int i = 0; i < 6; i++)
                busy.RaisedBid["test-" + i] = null;
            _db.Builds.Add(busy);
            Assert.That(_db.PassedOver.GetValueOrDefault(FactionGoalType.Expand), Is.EqualTo(seeded + passes), Log);
            Pass(Now.AddDays(_db.Profile.ExpandNotBeforeDays + 1 + passes));
            passes++;
            if (passes == 1)
            {
                var expand = _db.Weights[FactionGoalType.Expand];
                var economy = _db.Weights[FactionGoalType.Economy];
                double ratio = economy.Base * economy.Urgency * economy.Convenience / (expand.Base * expand.Urgency * expand.Convenience);
                seeded = Math.Max(0, (int)Math.Floor((ratio - 1) / FactionAiSettings.NeglectPerPass) - 3);
                _db.PassedOver[FactionGoalType.Expand] = seeded + passes;
            }
        } while (passes < 10 && _db.PassedOver.ContainsKey(FactionGoalType.Expand));

        Assert.That(passes, Is.InRange(2, 9), "passed over at first, then first in line: " + _db.Weights[FactionGoalType.Expand].Numbers());
        Assert.That(_db.Log.Any(d => d.Goal == FactionGoalType.Expand), Is.True, Log);
    }

    // ------------------------------------------------------------------ the record

    [Test]
    public void ACloneKeepsItsOwnMemory()
    {
        Hit(Colony, Now.AddDays(1), Raider);
        Pass(Now.AddDays(2));
        _db.PassedOver[FactionGoalType.Research] = 2;

        var copy = (FactionAiDB)_db.Clone();
        Assert.That(copy.LastLook, Is.EqualTo(_db.LastLook));
        Assert.That(copy.PassedOver[FactionGoalType.Research], Is.EqualTo(2));
        copy.Memory!.ForgetAll(MemoryKind.Raided);
        copy.PassedOver.Clear();
        Assert.That(_db.Memory!.Entries, Has.Count.EqualTo(1));
        Assert.That(_db.PassedOver[FactionGoalType.Research], Is.EqualTo(2));
    }
}
