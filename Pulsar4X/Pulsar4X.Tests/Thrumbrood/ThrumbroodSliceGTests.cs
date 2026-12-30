using System;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.DataStructures;
using Pulsar4X.Damage;
using Pulsar4X.Extensions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Salvage;
using Pulsar4X.Thrumbrood;
using static Pulsar4X.Tests.Thrumbrood.ThrumbroodScene;

namespace Pulsar4X.Tests.Thrumbrood;

/// <summary>
/// Thrumbrood slice G (thrumbrood.md section 3, Q15-Q21; docs/plans/thrumbrood-combat-plan.md): with no queen, the others feed the
/// candidate until she reaches the last stage and is crowned; rival candidates of one stage fight and the winner eats the dead;
/// a migrant jumps out and becomes the candidate where it lands; the queen never jumps; the start setting; larva names per system.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ThrumbroodSliceGTests
{
    static ThrumbroodScene Fight(ThrumbroodSettings? settings = null)
    {
        var s = Build(settings: settings);
        s.Game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        s.Game.Settings.GasAndFireInNpcOnlyCombat = false;
        s.Game.Settings.EnforceSingleThread = true;
        return s;
    }

    static void Day(ThrumbroodScene s, double day) => ThrumbroodProcessor.Step(s.System, s.Day(day));

    /// <summary>A body of the system other than the scene's.</summary>
    static Entity Elsewhere(ThrumbroodScene s)
        => s.System.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Where(b => b.Id != s.Body.Id).OrderBy(b => b.Id).First();

    static Entity Asteroid(ThrumbroodScene s)
        => s.System.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
            .Where(b => (b.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB) ? systemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType == BodyType.Asteroid && b.HasDataBlob<Pulsar4X.Industry.MineralsDB>())
            .OrderBy(b => b.Id).First();

    [Test]
    public void ASeededQueen_IsFullSize()
    {
        var s = Build();
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);

        Assert.That(Db(queen).IsQueen, Is.True);
        Assert.That(Db(queen).Stage, Is.EqualTo(s.Settings.StageCount), "Q15: every trigger fired");
        Assert.That(Db(queen).TriggersFired, Is.EqualTo(Enumerable.Range(1, s.Settings.StageCount)));
    }

    [Test]
    public void WithNoQueen_TheOthersFeedTheCandidate_AndSheIsCrownedAtTheLastStage()
    {
        var s = Build();
        var candidate = s.Creature(11);
        var bringer = s.Creature(4);

        Day(s, 1);
        Assert.That(Db(candidate).QueenGrowthStartedAt, Is.Not.Null, "the biggest is the candidate");
        Assert.That(Db(bringer).Mode, Is.EqualTo(ThrumbroodMode.FeedCandidate));
        Assert.That(Db(bringer).TargetId, Is.EqualTo(candidate.Id));

        while (ThrumbroodGrowth.Feed(candidate, 1_000) > 0) { } // her stores full, so what she is brought is growth
        double need = s.Settings.StageThresholds_kg[^1] - Db(candidate).GrowthMass_kg;
        Db(bringer).CarriedFood_kg = need + 10_000; // it has brought her this much (a day's upkeep comes out of her stores first)
        Day(s, 2);
        Assert.That(Db(bringer).CarriedFood_kg, Is.Zero, "handed over beside her");
        Assert.That(Db(candidate).Stage, Is.EqualTo(s.Settings.StageCount));
        Assert.That(Db(candidate).IsQueen, Is.False, "crowned at the next pass");

        Day(s, 3);
        Assert.That(Db(candidate).IsQueen, Is.True);
        Assert.That(Db(candidate).Stage, Is.EqualTo(s.Settings.StageCount));
    }

    [Test]
    public void ACandidateBelowTheLastStage_IsNotCrowned()
    {
        var s = Build();
        var candidate = s.Creature(6);
        Day(s, 1);
        Day(s, 100);
        Assert.That(Db(candidate).IsQueen, Is.False, "before slice G the timer crowned her at any stage; now she must be full size");
    }

    [Test]
    public void TheTimerFallback_GrowsTheCandidateToFullSize_ThenCrownsHer()
    {
        var s = Build();
        var candidate = s.Creature(6);
        Day(s, 1);
        Day(s, 1 + s.Settings.NewQueenGrowth_days);
        Assert.That(Db(candidate).IsQueen, Is.True);
        Assert.That(Db(candidate).Stage, Is.EqualTo(s.Settings.StageCount));
    }

    [Test]
    public void ACreatureFeedingTheCandidate_CarriesAShareOfItsMeal_AndGrowsFromTheRest()
    {
        var s = Build();
        var rock = Asteroid(s);
        var candidate = s.Creature(8);
        var bringer = ThrumbroodFactory.SpawnLarva(s.Brood, rock);
        ThrumbroodGrowth.Grow(bringer, s.Settings.StageThresholds_kg[3]); // stage 4: mandibles
        while (ThrumbroodGrowth.Feed(bringer, 10) >= 10) { } // its stores full, so a meal is growth
        Day(s, 1);
        Assert.That(Db(bringer).Mode, Is.EqualTo(ThrumbroodMode.FeedCandidate));
        double growth = Db(bringer).GrowthMass_kg;

        Day(s, 2);

        double meal = ThrumbroodOrgans.BitePerDay(bringer) * s.Settings.AsteroidGrowthYield;
        Assume.That(meal, Is.GreaterThan(0));
        Assert.That(Db(bringer).CarriedFood_kg, Is.EqualTo(meal * s.Settings.CandidateShare).Within(meal * 0.05), "set aside for her");
        Assert.That(Db(bringer).GrowthMass_kg - growth, Is.EqualTo(meal * (1 - s.Settings.CandidateShare)).Within(meal * 0.05), "Q21: it grows from the rest");
    }

    [Test]
    public void TwoSameStageCandidates_Fight_AndTheSurvivorEatsTheRival()
    {
        var s = Fight(new ThrumbroodSettings { BiteSlugShare = 1, BiteJawSpeed_ms = 5_000 });
        var a = s.Creature(4);
        var b = s.Creature(4);

        Day(s, 0.5);
        Assert.That(Db(a).RivalCandidate && Db(b).RivalCandidate, Is.True, "same stage, both can fight");
        Assert.That(Db(a).QueenGrowthStartedAt ?? Db(b).QueenGrowthStartedAt, Is.Null, "no candidate while they fight");
        Assert.That(Db(a).Mode, Is.EqualTo(ThrumbroodMode.Hunt));
        Assert.That(Db(a).TargetId, Is.EqualTo(b.Id));
        Assert.That(Db(b).TargetId, Is.EqualTo(a.Id));

        for (int minute = 0; minute < 120 && a.IsValid && b.IsValid; minute++)
        {
            s.Game.TimePulse.TimeStep(s.Game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            Assert.That(s.Game.TimePulse.LastFault, Is.Null, s.Game.TimePulse.LastFault?.Report);
        }
        Assert.That(a.IsValid ^ b.IsValid, Is.True, "one is dead");
        var winner = a.IsValid ? a : b;
        var wreck = s.System.GetAllEntitiesWithDataBlob<WreckDB>().Single(w => w.IsValid);
        if (!wreck.TryGetDataBlob<WreckDB>(out var wreckDB)) throw new KeyNotFoundException(nameof(WreckDB));
        Assert.That(wreckDB.FormerOwnerId, Is.EqualTo(s.Brood.Id));
        double left = Wrecks.MassKg(wreck);

        double day = (s.Game.TimePulse.GameGlobalDateTime - s.Start).TotalDays;
        Day(s, Math.Ceiling(day) + 1);
        Day(s, Math.Ceiling(day) + 2);

        Assert.That(Db(winner).RivalCandidate, Is.False);
        Assert.That(Db(winner).QueenGrowthStartedAt, Is.Not.Null, "the survivor is the candidate");
        Assert.That(!wreck.IsValid || Wrecks.MassKg(wreck) < left, Is.True, "and eats the dead");
    }

    [Test]
    public void AMigrant_JumpsThroughAKnownJumpPoint_AndIsTheCandidateWhereItLands()
    {
        var s = Build(settings: new ThrumbroodSettings { MaxPerSystem = 2, JumpGateRange_km = 1e12 });
        s.Game.Settings.EnforceSingleThread = true;
        s.BroodDB.CanGrowJumpDrive = true;
        ThrumbroodFactory.SeedQueen(s.Brood, Elsewhere(s)); // with a queen it is not the candidate, and the system is full
        var migrant = s.Creature(s.Settings.MigrateMinStage);
        Assert.That(JumpDrive.CanJump(migrant, out var why), Is.True, why);
        var gate = s.System.GetAllDataBlobsOfType<JumpPointDB>().OrderBy(j => j.TargetStarId).First(j => j.TargetStarId >= 0);
        if (gate.IsStub)
        {
            s.Game.Galaxy!.RequestBuild(gate.TargetStarId!.Value);
            s.Game.Galaxy.RunPendingBuilds();
        }
        gate.IsDiscovered.Add(s.Brood.Id);
        // The point is known, the system beyond it is not: an AI still goes through, and learns the system by arriving.
        if (!s.Brood.TryGetDataBlob<FactionInfoDB>(out var broodInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!s.Game.GlobalManager.TryGetGlobalEntityById(gate.DestinationId, out var farGate)) throw new KeyNotFoundException("far gate");
        string farSystemId = farGate.Manager!.ManagerID;
        Assert.That(broodInfo.KnownSystems, Does.Not.Contain(farSystemId), "an unexplored star for the brood");

        Day(s, 0.5);
        Assert.That(Db(migrant).Mode, Is.EqualTo(ThrumbroodMode.Migrate), Db(migrant).MoveNote);
        if (!migrant.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB.ActionList.OfType<ShipJumpAction>().Count(), Is.EqualTo(1), Db(migrant).MoveNote);

        var sol = s.System;
        for (int step = 0; step < 200 && migrant.Manager == sol; step++)
        {
            s.Game.TimePulse.TimeStep(s.Game.TimePulse.GameGlobalDateTime + TimeSpan.FromHours(1));
            Assert.That(s.Game.TimePulse.LastFault, Is.Null, s.Game.TimePulse.LastFault?.Report);
        }
        Assert.That(migrant.Manager, Is.Not.SameAs(sol), "it went through");
        Assert.That(broodInfo.KnownSystems, Does.Contain(farSystemId), "arriving revealed the system to the brood");

        var there = migrant.Manager!;
        ThrumbroodProcessor.Step(there, there.StarSysDateTime + TimeSpan.FromDays(1));
        Assert.That(Db(migrant).QueenGrowthStartedAt, Is.Not.Null, "alone in an empty system, it is the candidate");
    }

    [Test]
    public void TheQueen_NeverJumps()
    {
        var s = Build(settings: new ThrumbroodSettings { MaxPerSystem = 1, JumpGateRange_km = 1e12 });
        s.BroodDB.CanGrowJumpDrive = true;
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        foreach (var gate in s.System.GetAllDataBlobsOfType<JumpPointDB>())
            gate.IsDiscovered.Add(s.Brood.Id);

        Day(s, 1);

        Assert.That(Db(queen).Organs.Any(o => o.Id == ThrumbroodGrowth.JumpOrgan), Is.False);
        Assert.That(Db(queen).Mode, Is.Not.EqualTo(ThrumbroodMode.Migrate));
        if (!queen.TryGetDataBlob<ActionQueueDB>(out var queenActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(queenActionQueueDB.ActionList.OfType<ShipJumpAction>(), Is.Empty);
    }

    [Test]
    public void LarvaNames_AreCountedPerSystem_AndUnique()
    {
        var s = Build();
        var gate = s.System.GetAllDataBlobsOfType<JumpPointDB>().OrderBy(j => j.TargetStarId).First(j => j.TargetStarId >= 0);
        s.Game.Galaxy!.RequestBuild(gate.TargetStarId!.Value);
        s.Game.Galaxy.RunPendingBuilds();
        var other = s.Game.Galaxy.SystemFor(gate.TargetStarId.Value)!;
        var otherBody = other.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().OrderBy(b => b.Id).FirstOrDefault()
                        ?? other.GetAllEntitiesWithDataBlob<StarInfoDB>().OrderBy(b => b.Id).First();

        var here = Enumerable.Range(0, 3).Select(_ => ThrumbroodFactory.SpawnLarva(s.Brood, s.Body)).ToList();
        var there = Enumerable.Range(0, 2).Select(_ => ThrumbroodFactory.SpawnLarva(s.Brood, otherBody)).ToList();

        var names = here.Concat(there).Select(c => c.GetDefaultName()).ToList();
        Assert.That(names, Is.Unique);
        Assert.That(s.BroodDB.BornIn[s.System.ManagerID], Is.EqualTo(3));
        Assert.That(s.BroodDB.BornIn[other.ManagerID], Is.EqualTo(2));
        Assert.That(there[0].GetDefaultName(), Does.EndWith("-1"), "each system counts from one");
        Assert.That(s.BroodDB.Born, Is.EqualTo(5));
    }

    [Test]
    public void TheStartSetting_IsOff_AtZeroJumps()
    {
        var s = Build();
        int factions = s.Game.Factions.Count;
        Assert.That(ThrumbroodStart.Apply(s.Game, (StarSystem)s.System, 0, 3), Is.Null, "the test starts carry ThrumbroodJumps 0");
        Assert.That(s.Game.Factions.Count, Is.EqualTo(factions));
    }
}
