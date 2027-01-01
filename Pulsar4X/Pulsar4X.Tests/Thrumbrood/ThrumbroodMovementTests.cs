using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Thrumbrood;
using static Pulsar4X.Tests.Thrumbrood.ThrumbroodScene;

namespace Pulsar4X.Tests.Thrumbrood;

/// <summary>
/// Item 18, slice 4 of the 1 Jan 2027 run (thrumbrood.md, current plan): creatures order their own moves through the ordinary
/// order handler. A grazer with no food in reach sets off for a rock, a full carrier for the candidate, and rival candidates close
/// on each other. A move that could not be ordered is tried again after <see cref="ThrumbroodSettings.MoveRetry_days"/>.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ThrumbroodMovementTests
{
    /// <summary>
    /// Big biomass stores (so a young creature has Δv to burn), and nobody hunted: the Early Tech ships about Earth are left alone.
    /// </summary>
    static ThrumbroodSettings Travellers() => new() { SkinStore_m3PerKg = 0.05, HuntRange_km = 0, NoticeRange_km = 0 };

    static void Day(ThrumbroodScene s, double day) => ThrumbroodProcessor.Step(s.System, s.Day(day));

    static List<EntityAction> Queue(Entity e)
        => e.TryGetDataBlob<ActionQueueDB>(out var queue) ? queue.ActionList.ToList() : new List<EntityAction>();

    static bool Moving(Entity e) => Queue(e).Any(a => (a.ActionLanes & EntityAction.ActionLaneTypes.Movement) != 0);

    /// <summary>Fills the creature's stores with biomass, its propellant.</summary>
    static void Fuel(Entity creature)
    {
        while (ThrumbroodGrowth.Feed(creature, 1_000) >= 1) { }
    }

    static Entity Mars(ThrumbroodScene s)
        => s.System.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Where(b => b.Id != s.Body.Id
               && (b.TryGetDataBlob<SystemBodyInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType == BodyType.Terrestrial)
            .OrderBy(b => b.Id).First();

    /// <summary>
    /// The grazer asks the ordinary move planner for the best rock. Today the planner refuses a low-thrust spiral down to a small
    /// asteroid ("the spiral misses ..."): that is Kepler request 1 (thrumbrood.md), not Thrumbrood code, so the test accepts either
    /// an order or the planner's refusal noted against that rock.
    /// </summary>
    [Test]
    public void AGrazerWithNoFoodInReach_AsksThePlannerForTheBestRock()
    {
        var s = Build(settings: Travellers());
        var grazer = s.Creature(4);
        Fuel(grazer);
        Assume.That(ThrumbroodProcessor.FoodFor(grazer, s.Settings), Is.Null, "Earth is not food");

        Day(s, 1);

        Assert.That(Db(grazer).Mode, Is.EqualTo(ThrumbroodMode.Graze));
        var rock = ThrumbroodAI.BestRock(grazer, s.Settings);
        Assert.That(rock, Is.Not.Null);
        Assert.That(Db(grazer).TargetId, Is.EqualTo(rock!.Id));
        Assert.That(Moving(grazer) || Db(grazer).MoveNoteBodyId == rock.Id, Is.True, "ordered, or refused by the planner for that rock");
        Assert.That(Db(grazer).MoveNote, Does.Not.Contain("NaN"), "the stores' biomass counts in its mass, so its Δv is a number");
    }

    [Test]
    public void ARefusedMove_IsTriedAgain_AfterTheRetryDays()
    {
        var s = Build(settings: Travellers());
        var grazer = s.Creature(4); // grown, not fed: its stores are empty, so it has nothing to burn and the move is refused
        Day(s, 1);
        Assume.That(Moving(grazer), Is.False);
        Assert.That(Db(grazer).MoveNote, Is.Not.Empty, "the refusal is noted");
        Assert.That(Db(grazer).MoveNoteAt, Is.EqualTo(s.Day(1)));

        Fuel(grazer);
        Day(s, 2);
        Assert.That(Moving(grazer), Is.False, "the same target waits out the retry time");
        Assert.That(Db(grazer).MoveNoteAt, Is.EqualTo(s.Day(1)), "not tried again yet");

        Day(s, 1 + s.Settings.MoveRetry_days);
        Assert.That(Moving(grazer) || Db(grazer).MoveNoteAt == s.Day(1 + s.Settings.MoveRetry_days), Is.True,
            "tried again: ordered, or refused afresh");
    }

    [Test]
    public void AFullCarrier_AsksThePlannerForTheCandidatesBody()
    {
        var s = Build(settings: Travellers());
        var candidate = ThrumbroodFactory.SpawnLarva(s.Brood, Mars(s));
        ThrumbroodGrowth.Grow(candidate, s.Settings.StageThresholds_kg[7]); // stage 8, the biggest: the candidate
        var carrier = s.Creature(4);
        Fuel(carrier);
        Day(s, 1);
        Assume.That(Db(carrier).Mode, Is.EqualTo(ThrumbroodMode.FeedCandidate));

        // Nothing carried yet and no food in reach, so day 1 may have sent it grazing; that order is dropped (it never ran).
        if (carrier.TryGetDataBlob<ActionQueueDB>(out var queue))
            queue.ActionList.Clear();
        Db(carrier).CarriedFood_kg = s.Settings.CarryLoad_kg;
        Day(s, 2);

        Assert.That(Db(carrier).TargetId, Is.EqualTo(candidate.Id));
        // Asked for her body even though the grazing move to a rock was refused the day before (the note was for the rock). The
        // planner may still refuse a low-thrust spiral to a planet (Kepler request 1), so a refusal noted for her body also passes.
        var herBody = (candidate.TryGetDataBlob<PositionDB>(out var position) ? position : throw new KeyNotFoundException(nameof(PositionDB))).Parent!;
        Assert.That(Moving(carrier) || Db(carrier).MoveNoteBodyId == herBody.Id, Is.True, "a full load goes to her: " + Db(carrier).MoveNote);
        Assert.That(Db(carrier).CarriedFood_kg, Is.EqualTo(s.Settings.CarryLoad_kg), "handed over only beside her");
    }

    [Test]
    public void RivalCandidatesApart_CloseOnEachOther()
    {
        var s = Build(settings: Travellers());
        var a = s.Creature(4);
        var b = ThrumbroodFactory.SpawnLarva(s.Brood, Mars(s));
        ThrumbroodGrowth.Grow(b, s.Settings.StageThresholds_kg[3]);
        Fuel(a);
        Fuel(b);

        Day(s, 1);
        Assert.That(Db(a).RivalCandidate && Db(b).RivalCandidate, Is.True);
        Assert.That(Db(a).Mode, Is.EqualTo(ThrumbroodMode.Hunt));
        Assert.That(Db(a).TargetId, Is.EqualTo(b.Id));

        ThrumbroodAI.Fight(a); // the combat pass: a biter with no ranged organ closes with an intercept
        Assert.That(Queue(a).OfType<ThrustToTargetCmd>().Count(), Is.EqualTo(1), Db(a).MoveNote);
    }
}
