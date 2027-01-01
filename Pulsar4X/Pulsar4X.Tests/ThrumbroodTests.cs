using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Ships;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog item 18, slice 1 (docs/plans/thrumbrood.md): the queen and her spawning, growth, the 12 evolution triggers,
/// new-queen growth, and save/load. The creatures are made in test code; no scenario has them.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ThrumbroodTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    sealed record Scene(Game Game, Entity Brood, Entity Body, DateTime Start)
    {
        public EntityManager System => Body.Manager!;
        public ThrumbroodSettings Settings => (Brood.TryGetDataBlob<ThrumbroodFactionDB>(out var thrumbroodFactionDB) ? thrumbroodFactionDB : throw new KeyNotFoundException(nameof(ThrumbroodFactionDB))).Settings;
        public DateTime Day(double days) => Start + TimeSpan.FromDays(days);
        public List<Entity> Creatures => System.GetAllEntitiesWithDataBlob<ThrumbroodDB>()
            .Where(e => e.FactionOwnerID == Brood.Id).OrderBy(e => e.Id).ToList();
    }

    /// <summary>An early-tech game with a Thrumbrood faction and no creatures yet; the home body is where they live.</summary>
    static Scene Build(int seed = 1801, ThrumbroodSettings? settings = null)
    {
        var created = GameSetup.NewFromScenario("Data", EarlyTech, seed);
        var brood = ThrumbroodFactory.CreateFaction(created.Game, settings);
        return new Scene(created.Game, brood, created.Body, created.Body.StarSysDateTime);
    }

    static ThrumbroodDB Db(Entity e) => e.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB));

    static List<string> OrganIds(Entity e) => Db(e).Organs.Select(o => o.Id).ToList();

    // ----- normal games -----

    [TestCase(EarlyTech)]
    [TestCase(WarpTechStart)]
    public void ANormalScenario_HasTheThrumbroodFaction_ButNoCreatureUntilItsNestIsBuilt(string scenario)
    {
        // The nest is seeded when its procedural system is built (ThrumbroodStart; QuickstartCanopusThrumbroodTests).
        var game = GameSetup.NewFromScenario("Data", scenario, 1800).Game;
        Assert.That(game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ThrumbroodDB>()), Is.Empty);
        Assert.That(game.Factions.Values.Where(f => f.HasDataBlob<ThrumbroodFactionDB>()).ToList(), Has.Count.EqualTo(1));
    }

    // ----- growth and the evolution triggers -----

    [Test]
    public void ALarva_IsBornAtStage1_WithTheStage1Organ()
    {
        var s = Build();
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        var db = Db(larva);
        Assert.That(db.Stage, Is.EqualTo(1));
        Assert.That(db.IsQueen, Is.False);
        Assert.That(db.TriggersFired, Is.EqualTo(new[] { 1 }));
        Assert.That(OrganIds(larva), Is.EqualTo(new[] { s.Settings.EvolutionOrgans[0] }));
        if (!larva.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        Assert.That(massVolumeDB.MassDry, Is.EqualTo(s.Settings.NewOrganMass_kg));
        Assert.That(larva.HasDataBlob<JumpDriveAbilityDB>(), Is.False);
    }

    [Test]
    public void EachOfThe12Stages_StartsExactlyAtItsThreshold_AndAddsItsOrgan()
    {
        var s = Build();
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        var t = s.Settings.StageThresholds_kg;
        Assert.That(t.Count, Is.EqualTo(12));
        // Item 72: stage 2 sprouts solar-fins wings alongside ion-drive; stage 9 metamorphoses ion-drive into plasma-drive.
        static List<string> ExpectedOrgansAt(ThrumbroodSettings settings, int stage)
        {
            var list = new List<string>();
            for (int i = 0; i < stage; i++)
            {
                string id = settings.EvolutionOrgans[i];
                if (id == ThrumbroodGrowth.IonDrive)
                {
                    list.Add(ThrumbroodGrowth.IonDrive);
                    if (!list.Contains(ThrumbroodGrowth.SolarWings))
                        list.Add(ThrumbroodGrowth.SolarWings);
                }
                else if (id == ThrumbroodGrowth.PlasmaDrive)
                {
                    list.Remove(ThrumbroodGrowth.IonDrive);
                    list.Add(ThrumbroodGrowth.PlasmaDrive);
                }
                else
                    list.Add(id);
            }
            return list;
        }
        for (int stage = 2; stage <= 12; stage++)
        {
            ThrumbroodGrowth.Grow(larva, t[stage - 1] - 1 - Db(larva).GrowthMass_kg);
            Assert.That(Db(larva).Stage, Is.EqualTo(stage - 1), $"1 kg short of stage {stage}");
            Assert.That(OrganIds(larva), Is.EqualTo(ExpectedOrgansAt(s.Settings, stage - 1)));

            ThrumbroodGrowth.Grow(larva, 1);
            Assert.That(Db(larva).Stage, Is.EqualTo(stage), $"at the stage {stage} threshold");
            Assert.That(OrganIds(larva), Is.EqualTo(ExpectedOrgansAt(s.Settings, stage)));
        }
        Assert.That(Db(larva).TriggersFired, Is.EqualTo(Enumerable.Range(1, 12)));
    }

    [Test]
    public void OneBigMeal_FiresEveryTriggerOnceInOrder_AndStage12IsTheLast()
    {
        var s = Build();
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(larva, 1_000_000);
        Assert.That(Db(larva).Stage, Is.EqualTo(12));
        Assert.That(Db(larva).TriggersFired, Is.EqualTo(Enumerable.Range(1, 12)));
        var expectedStage12 = s.Settings.EvolutionOrgans.Where(id => id != ThrumbroodGrowth.IonDrive).ToList();
        expectedStage12.Insert(1, ThrumbroodGrowth.SolarWings);
        Assert.That(OrganIds(larva), Is.EqualTo(expectedStage12));

        ThrumbroodGrowth.Grow(larva, 1_000_000);
        Assert.That(Db(larva).Stage, Is.EqualTo(12));
        Assert.That(Db(larva).Organs.Count, Is.EqualTo(12), "no organ past the last stage");
        if (!s.Brood.TryGetDataBlob<ThrumbroodFactionDB>(out var broodThrumbroodFactionDB)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        Assert.That(ThrumbroodGrowth.FireTrigger(broodThrumbroodFactionDB, Db(larva), 5), Is.False, "a fired trigger does not fire again");
        Assert.That(Db(larva).Organs.Count, Is.EqualTo(12));
    }

    [Test]
    public void BetweenTriggers_GrowthOnlyEnlargesTheOrgans()
    {
        var s = Build();
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(larva, s.Settings.StageThresholds_kg[2]); // stage 3
        Assert.That(Db(larva).Stage, Is.EqualTo(3));
        var before = Db(larva).Organs.Select(o => o.Mass_kg).ToList();
        double organsBefore = Db(larva).OrganMass_kg;

        double meal = s.Settings.StageThresholds_kg[3] - s.Settings.StageThresholds_kg[2] - 1; // up to 1 kg short of stage 4
        ThrumbroodGrowth.Grow(larva, meal);

        Assert.That(Db(larva).Stage, Is.EqualTo(3));
        var after = Db(larva).Organs.Select(o => o.Mass_kg).ToList();
        Assert.That(after.Count, Is.EqualTo(before.Count), "no new organ between triggers");
        for (int i = 0; i < after.Count; i++)
            Assert.That(after[i], Is.GreaterThanOrEqualTo(before[i]));
        Assert.That(after.Sum() - before.Sum(), Is.EqualTo(meal).Within(1e-6), "the whole meal went into the existing organs");
        Assert.That(after.Zip(before).Count(p => p.First > p.Second), Is.GreaterThan(1), "the chunks spread over more than one organ");
        // The meal is a growth step (slice B): the mass is the body's supports, laid out again, plus the organs.
        if (!larva.TryGetDataBlob<MassVolumeDB>(out var larvaMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        Assert.That(larvaMassVolumeDB.MassDry,
            Is.EqualTo(ThrumbroodBody.BodyOf(larva)!.SupportMassKg + Db(larva).OrganMass_kg).Within(1e-6));
        Assert.That(Db(larva).OrganMass_kg, Is.EqualTo(organsBefore + meal).Within(1e-6));
    }

    /// <summary>The attribute each stage's organ brings (null: the carapace, which is the body's armour, not a part).</summary>
    static readonly Type?[] StageAbility =
    {
        typeof(Pulsar4X.Energy.EnergySolarGenerationAtb), // solar-skin
        typeof(Pulsar4X.Movement.NewtonionThrustAtb),     // ion-drive
        typeof(Pulsar4X.Energy.EnergyStoreAtb),           // energy-store
        typeof(ThrumbroodMandiblesAtb),                   // mandibles
        null,                                             // carapace
        typeof(Pulsar4X.Weapons.BeamFireControlAtbDB),    // sensor-pits (with the passive sensor)
        typeof(Pulsar4X.Storage.CargoStorageAtb),         // gut
        typeof(Pulsar4X.Weapons.KineticWeaponAtb),        // spine-launcher
        typeof(Pulsar4X.Movement.NewtonionThrustAtb),     // plasma-drive
        typeof(Pulsar4X.Weapons.PointDefenceAtb),         // heat-vents
        typeof(ThrumbroodOrganAtb),                       // brood-sac, the marker
        typeof(Pulsar4X.Weapons.GenericBeamWeaponAtb),    // resonance-crown
    };

    static List<string> PartIds(Entity e)
        => (e.TryGetDataBlob<Pulsar4X.Datablobs.ComponentInstancesDB>(out var parts) ? parts : throw new KeyNotFoundException("ComponentInstancesDB"))
            .AllComponents.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

    [Test]
    public void EachTrigger_BringsItsStagesComponent_AndBetweenTriggersThePartsOnlyGrow()
    {
        var s = Build();
        var creature = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        var t = s.Settings.StageThresholds_kg;
        Assert.That(StageAbility, Has.Length.EqualTo(s.Settings.StageCount));
        Assert.That(PartIds(creature), Has.Count.EqualTo(1), "stage 1 at birth: the solar skin");
        for (int stage = 2; stage <= s.Settings.StageCount; stage++)
        {
            var partsBefore = PartIds(creature);
            var massBefore = Db(creature).Organs.ToDictionary(o => o.Id, o => o.Mass_kg);

            ThrumbroodGrowth.Grow(creature, t[stage - 1] - 1 - Db(creature).GrowthMass_kg);
            Assert.That(Db(creature).Stage, Is.EqualTo(stage - 1));
            Assert.That(PartIds(creature), Is.EqualTo(partsBefore), $"no new part before the stage {stage} trigger");
            foreach (var organ in Db(creature).Organs)
                Assert.That(organ.Mass_kg, Is.GreaterThanOrEqualTo(massBefore[organ.Id]), organ.Id + " only grows");

            ThrumbroodGrowth.Grow(creature, 1);
            Assert.That(Db(creature).Stage, Is.EqualTo(stage));
            var organId = s.Settings.EvolutionOrgans[stage - 1];
            var newOrgan = Db(creature).Organs.Single(o => o.Id == organId);
            var ability = StageAbility[stage - 1];
            if (ability == null)
            {
                Assert.That(PartIds(creature), Is.EqualTo(partsBefore), "the carapace is armour, not a part");
                Assert.That(ThrumbroodBody.BodyOf(creature)!.Armor.thickness, Is.GreaterThan(0), "and the body has armour now");
                continue;
            }
            int expectedAdded = organId == ThrumbroodGrowth.IonDrive ? 2 : 1; // stage 2 adds ion-drive + solar-fins wings
            Assert.That(PartIds(creature).Except(partsBefore).ToList(), Has.Count.EqualTo(expectedAdded), $"the stage {stage} trigger adds {expectedAdded} part(s)");
            var part = ThrumbroodOrgans.ComponentOf(creature, newOrgan);
            Assert.That(part, Is.Not.Null, organId);
            Assert.That(part!.Design.AttributesByType.ContainsKey(ability), Is.True, $"{organId} carries {ability.Name}");
        }
        Assert.That(Db(creature).TriggersFired, Is.EqualTo(Enumerable.Range(1, s.Settings.StageCount)), "each fired once, in order");
    }

    [Test]
    public void SettingsOverride_ChangesTheThresholdsAndTheOrgans()
    {
        var settings = new ThrumbroodSettings
        {
            StageThresholds_kg = new() { 0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110 },
            EvolutionOrgans = Enumerable.Range(1, 12).Select(i => "organ-" + i).ToList(),
            NewOrganMass_kg = 7,
        };
        var s = Build(settings: settings);
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(larva, 25);
        Assert.That(Db(larva).Stage, Is.EqualTo(3));
        Assert.That(OrganIds(larva), Is.EqualTo(new[] { "organ-1", "organ-2", "organ-3" }));
        Assert.That(Db(larva).Organs.Sum(o => o.Mass_kg), Is.EqualTo(3 * 7 + 25).Within(1e-9));
    }

    [Test]
    public void TheSameSeed_GrowsTheSameCreature()
    {
        static List<double> Grow(int seed)
        {
            var s = Build(seed);
            var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
            foreach (double meal in new[] { 250.0, 1_300, 4_000, 9_999, 40_000 })
                ThrumbroodGrowth.Grow(larva, meal);
            return Db(larva).Organs.Select(o => o.Mass_kg).ToList();
        }

        var a = Grow(1802);
        var b = Grow(1802);
        Assert.That(b, Is.EqualTo(a));
        Assert.That(Grow(1803), Is.Not.EqualTo(a), "another seed enlarges other organs");
    }

    // ----- the queen -----

    [Test]
    public void TheQueen_SpawnsAfterTheInterval_AndNotBefore()
    {
        var s = Build(settings: new ThrumbroodSettings { BroodSacReserve_kgPerKg = 1e9 }); // her sac does not cap the reserve here
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        Assert.That(Db(queen).IsQueen, Is.True);

        ThrumbroodProcessor.Step(s.System, s.Day(29));
        Assert.That(s.Creatures.Count, Is.EqualTo(1), "day 29: before the interval");

        ThrumbroodProcessor.Step(s.System, s.Day(30));
        Assert.That(s.Creatures.Count, Is.EqualTo(2), "day 30: one larva");
        var larva = s.Creatures.Single(c => c != queen);
        Assert.That(Db(larva).Stage, Is.EqualTo(1));
        Assert.That(Db(larva).IsQueen, Is.False);
        double perDay = ThrumbroodProcessor.SolarKW(queen) * 24 * s.Settings.ReserveKgPerKWh; // slice 2: from her solar skin
        Assert.That(Db(queen).SpawnReserve_kg, Is.EqualTo(30 * perDay - s.Settings.SpawnMassCost_kg).Within(1e-9));

        ThrumbroodProcessor.Step(s.System, s.Day(31));
        ThrumbroodProcessor.Step(s.System, s.Day(59));
        Assert.That(s.Creatures.Count, Is.EqualTo(2), "the next one waits a whole interval");
        ThrumbroodProcessor.Step(s.System, s.Day(60));
        Assert.That(s.Creatures.Count, Is.EqualTo(3));
    }

    [Test]
    public void ASlowerReserve_DelaysTheSpawn()
    {
        var s = Build();
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        s.Settings.ReserveKgPerKWh = 5.001 / (ThrumbroodProcessor.SolarKW(queen) * 24); // a little over 5 kg a day: 400 kg takes 80 days
        ThrumbroodProcessor.Step(s.System, s.Day(30));
        ThrumbroodProcessor.Step(s.System, s.Day(79));
        Assert.That(s.Creatures.Count, Is.EqualTo(1), "the reserve is short");
        ThrumbroodProcessor.Step(s.System, s.Day(80));
        Assert.That(s.Creatures.Count, Is.EqualTo(2));
    }

    [Test]
    public void FeedingTheQueen_FillsHerReserve_AndSheStopsAtTheCap()
    {
        var s = Build(settings: new ThrumbroodSettings { SpawnInterval_days = 1, ReserveKgPerKWh = 0, MaxPerSystem = 4 });
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        double grown = Db(queen).GrowthMass_kg;
        ThrumbroodGrowth.Grow(queen, 10 * s.Settings.SpawnMassCost_kg);
        Assert.That(Db(queen).Stage, Is.EqualTo(s.Settings.StageCount), "a queen's meal goes to spawning, not her growth");
        Assert.That(Db(queen).GrowthMass_kg, Is.EqualTo(grown));

        for (int day = 1; day <= 10; day++)
            ThrumbroodProcessor.Step(s.System, s.Day(day));
        Assert.That(s.Creatures.Count, Is.EqualTo(4), "the queen counts towards the cap");
        Assert.That(Db(queen).SpawnReserve_kg, Is.EqualTo(7 * s.Settings.SpawnMassCost_kg).Within(1e-9), "only three larvae were paid for");
    }

    [Test]
    public void OneQueenPerSystem()
    {
        var s = Build();
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);

        Assert.Throws<InvalidOperationException>(() => ThrumbroodFactory.SeedQueen(s.Brood, s.Body));
        Assert.That(ThrumbroodFactory.TryMakeQueen(larva, s.Day(1)), Is.False);
        Assert.That(s.Creatures.Count(c => Db(c).IsQueen), Is.EqualTo(1));
        Assert.That(ThrumbroodFactory.QueenIn(s.System, s.Brood.Id), Is.SameAs(queen));

        ThrumbroodProcessor.Step(s.System, s.Day(400));
        Assert.That(s.Creatures.Count(c => Db(c).IsQueen), Is.EqualTo(1), "no second queen grows while one lives");
        Assert.That(Db(larva).QueenGrowthStartedAt, Is.Null);
    }

    [Test]
    public void TheQueen_HasNoJumpDrive_AndLosesOneWhenCrowned()
    {
        var s = Build();
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        larva.SetDataBlob(new JumpDriveAbilityDB(double.MaxValue, "electricity", 0)); // as if it had eaten a jump drive
        Assert.That(JumpDrive.CanJump(larva, out _), Is.True);

        Assert.That(ThrumbroodFactory.TryMakeQueen(larva, s.Day(0)), Is.True);
        Assert.That(larva.HasDataBlob<JumpDriveAbilityDB>(), Is.False);
        Assert.That(JumpDrive.CanJump(larva, out var reason), Is.False);
        Assert.That(reason, Is.EqualTo("no jump drive"));
    }

    [Test]
    public void ALostQueen_IsRegrownFromTheBiggestCreature_AfterTheGrowthTime()
    {
        var s = Build();
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        var small = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        var big = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(big, 2_000);
        ShipFactory.DestroyShip(queen);
        Assert.That(ThrumbroodFactory.QueenIn(s.System, s.Brood.Id), Is.Null);

        ThrumbroodProcessor.Step(s.System, s.Day(1));
        Assert.That(Db(big).QueenGrowthStartedAt, Is.EqualTo(s.Day(1)), "the biggest starts growing into a queen");
        Assert.That(Db(small).QueenGrowthStartedAt, Is.Null);

        double growth = s.Settings.NewQueenGrowth_days;
        ThrumbroodProcessor.Step(s.System, s.Day(growth)); // one day short
        Assert.That(Db(big).IsQueen, Is.False);
        ThrumbroodProcessor.Step(s.System, s.Day(1 + growth));
        Assert.That(Db(big).IsQueen, Is.True);
        Assert.That(Db(big).QueenGrowthStartedAt, Is.Null);
        Assert.That(Db(small).IsQueen, Is.False);
    }

    [Test]
    public void ACandidateThatDies_IsReplaced_AndTheTimeStartsOver()
    {
        var s = Build(settings: new ThrumbroodSettings { NewQueenGrowth_days = 100 });
        var first = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        var second = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodProcessor.Step(s.System, s.Day(1));
        Assert.That(Db(first).QueenGrowthStartedAt, Is.EqualTo(s.Day(1)), "equal size: the lower id");

        ShipFactory.DestroyShip(first);
        ThrumbroodProcessor.Step(s.System, s.Day(50));
        Assert.That(Db(second).QueenGrowthStartedAt, Is.EqualTo(s.Day(50)));
        ThrumbroodProcessor.Step(s.System, s.Day(149));
        Assert.That(Db(second).IsQueen, Is.False);
        ThrumbroodProcessor.Step(s.System, s.Day(150));
        Assert.That(Db(second).IsQueen, Is.True);
    }

    // ----- queen spawning, item 18 run of 1 Jan 2027 -----

    [Test]
    public void TheQueen_SpawnsOnlyStageOneLarvae_OneAPass_EvenWithAFullReserve()
    {
        var s = Build(settings: new ThrumbroodSettings { SpawnInterval_days = 1, ReserveKgPerKWh = 0 });
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(queen, 20 * s.Settings.SpawnMassCost_kg);

        ThrumbroodProcessor.Step(s.System, s.Day(1));
        ThrumbroodProcessor.Step(s.System, s.Day(2));

        var larvae = s.Creatures.Where(c => c != queen).ToList();
        Assert.That(larvae, Has.Count.EqualTo(2), "one larva a pass, however full the reserve");
        foreach (var larva in larvae)
        {
            Assert.That(Db(larva).Stage, Is.EqualTo(1), "she spawns only the smallest");
            Assert.That(Db(larva).TriggersFired, Is.EqualTo(new[] { 1 }));
            Assert.That(Db(larva).IsQueen, Is.False);
            if (!larva.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var position)) throw new KeyNotFoundException("PositionDB");
            Assert.That(position.Parent, Is.SameAs(s.Body), "born round the body she orbits");
        }
        Assert.That(s.Creatures.Count(c => Db(c).IsQueen), Is.EqualTo(1));
    }

    [Test]
    public void AQueenStillOnTheMove_SpawnsOnlyOnceTheMoveIsOver()
    {
        var s = Build(settings: new ThrumbroodSettings { SpawnInterval_days = 1, ReserveKgPerKWh = 0 });
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(queen, 10 * s.Settings.SpawnMassCost_kg);
        // As if she was crowned on her way to a rock: a move order is still running.
        var other = s.System.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().First(b => b != s.Body);
        if (!queen.TryGetDataBlob<GameEngine.Engine.Orders.ActionQueueDB>(out var queue))
        {
            queue = new GameEngine.Engine.Orders.ActionQueueDB();
            queen.SetDataBlob(queue);
        }
        var move = Pulsar4X.Movement.ThrustToTargetCmd.CreateCommand(s.Brood.Id, queen, s.Day(0), other);
        queue.Enqueue(move);

        ThrumbroodProcessor.Step(s.System, s.Day(2));
        Assert.That(s.Creatures, Has.Count.EqualTo(1), "no larva while she is moving");

        queue.ActionList.Remove(move);
        ThrumbroodProcessor.Step(s.System, s.Day(3));
        Assert.That(s.Creatures, Has.Count.EqualTo(2), "she spawns once she has settled");
    }

    [Test]
    public void ALostQueen_IsRegrownInTheSameSystem_AndAnotherSystemKeepsItsOwn()
    {
        var s = Build(settings: new ThrumbroodSettings { NewQueenGrowth_days = 10 });
        var gate = s.System.GetAllDataBlobsOfType<JumpPointDB>().OrderBy(j => j.TargetStarId).First(j => j.TargetStarId >= 0);
        s.Game.Galaxy!.RequestBuild(gate.TargetStarId!.Value);
        s.Game.Galaxy.RunPendingBuilds();
        var other = s.Game.Galaxy.SystemFor(gate.TargetStarId.Value)!;
        var otherBody = other.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().OrderBy(b => b.Id).FirstOrDefault()
                        ?? other.GetAllEntitiesWithDataBlob<StarInfoDB>().OrderBy(b => b.Id).First();
        var queenHere = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        var queenThere = ThrumbroodFactory.SeedQueen(s.Brood, otherBody);
        Assert.That(ThrumbroodFactory.QueenIn(other, s.Brood.Id), Is.SameAs(queenThere), "one queen per system, not per faction");
        var heir = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);

        ShipFactory.DestroyShip(queenHere);
        ThrumbroodProcessor.Step(s.System, s.Day(1));
        Assert.That(Db(heir).QueenGrowthStartedAt, Is.EqualTo(s.Day(1)));
        ThrumbroodProcessor.Step(s.System, s.Day(11));

        Assert.That(Db(heir).IsQueen, Is.True, "the lost queen is regrown (the fallback timer here)");
        Assert.That(Db(heir).Stage, Is.EqualTo(s.Settings.StageCount), "full size");
        Assert.That(heir.HasDataBlob<JumpDriveAbilityDB>(), Is.False);
        Assert.That(Db(queenThere).IsQueen, Is.True);
    }

    // ----- the brood sac holds the reserve (item 18 stretch, 1 Jan 2027) -----

    [Test]
    public void TheQueensBroodSac_HoldsHerReserve_AndTheRestIsLost()
    {
        var s = Build(settings: new ThrumbroodSettings { ReserveKgPerKWh = 0 });
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        double cap = ThrumbroodGrowth.ReserveCap_kg(Db(queen), s.Settings);
        double sac = Db(queen).Organs.Single(o => o.Id == ThrumbroodGrowth.BroodSac).Mass_kg;
        Assert.That(cap, Is.EqualTo(sac * s.Settings.BroodSacReserve_kgPerKg).Within(1e-9));
        Assert.That(cap, Is.GreaterThan(s.Settings.SpawnMassCost_kg), "a full-size queen's sac holds more than one larva");

        ThrumbroodGrowth.Grow(queen, 3 * cap);

        Assert.That(Db(queen).SpawnReserve_kg, Is.EqualTo(cap).Within(1e-9));
    }

    [Test]
    public void AQueenWhoseBroodSacIsShotOff_CannotSpawn()
    {
        var s = Build(settings: new ThrumbroodSettings { SpawnInterval_days = 1, ReserveKgPerKWh = 0 });
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(queen, 10 * s.Settings.SpawnMassCost_kg);
        Assume.That(Db(queen).SpawnReserve_kg, Is.GreaterThanOrEqualTo(s.Settings.SpawnMassCost_kg));
        var sac = Db(queen).Organs.Single(o => o.Id == ThrumbroodGrowth.BroodSac);
        queen.RemoveComponent(ThrumbroodOrgans.ComponentOf(queen, sac)!);

        ThrumbroodProcessor.Step(s.System, s.Day(2));

        Assume.That(queen.IsValid, Is.True);
        Assert.That(sac.Lost, Is.True);
        Assert.That(Db(queen).SpawnReserve_kg, Is.Zero, "the reserve spilled with the sac");
        Assert.That(s.Creatures, Has.Count.EqualTo(1), "no larva without a brood sac");
    }

    // ----- the clock and save/load -----

    [Test]
    public void TheGameClock_RunsTheProcessor_AndTheQueenSpawns()
    {
        var s = Build();
        ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        s.Game.Settings.EnforceSingleThread = true;
        var target = s.Game.TimePulse.GameGlobalDateTime.AddDays(32);
        for (int step = 0; step < 50 * 32 && s.Game.TimePulse.GameGlobalDateTime < target; step++)
        {
            s.Game.TimePulse.TimeStep(target);
            Assert.That(s.Game.TimePulse.LastFault, Is.Null, () => s.Game.TimePulse.LastFault!.Report);
        }
        Assert.That(s.Game.TimePulse.GameGlobalDateTime, Is.EqualTo(target));
        Assert.That(s.Creatures.Count, Is.EqualTo(2), "the daily pass spawned one larva after 30 days");
    }

    [Test]
    public void SaveAndLoad_KeepsStageGrowthOrgansQueenAndSettings_AndGrowthGoesOnTheSame()
    {
        var s = Build(settings: new ThrumbroodSettings { MaxPerSystem = 7 });
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(larva, 5_000);
        ThrumbroodGrowth.Grow(queen, 123);
        ThrumbroodProcessor.Step(s.System, s.Day(10));
        var big = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        Db(big).QueenGrowthStartedAt = s.Day(3); // not a real state with a queen alive; only to see the field saved

        string json = Game.Save(s.Game);
        var loaded = GameSetup.LoadSaveJson(json).Game;

        Entity Find(Entity e)
        {
            Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(e.Id, out var found), Is.True);
            return found;
        }

        foreach (var original in new[] { queen, larva, big })
        {
            var a = Db(original);
            var b = Db(Find(original));
            Assert.That(b.Stage, Is.EqualTo(a.Stage));
            Assert.That(b.GrowthMass_kg, Is.EqualTo(a.GrowthMass_kg));
            Assert.That(b.TriggersFired, Is.EqualTo(a.TriggersFired));
            Assert.That(b.Organs.Select(o => (o.Id, o.Mass_kg)), Is.EqualTo(a.Organs.Select(o => (o.Id, o.Mass_kg))));
            Assert.That(b.IsQueen, Is.EqualTo(a.IsQueen));
            Assert.That(b.SpawnReserve_kg, Is.EqualTo(a.SpawnReserve_kg));
            Assert.That(b.NextSpawnAt, Is.EqualTo(a.NextSpawnAt));
            Assert.That(b.LastStepAt, Is.EqualTo(a.LastStepAt));
            Assert.That(b.QueenGrowthStartedAt, Is.EqualTo(a.QueenGrowthStartedAt));
        }
        Assert.That(Db(Find(larva)).Stage, Is.EqualTo(4), "5 000 kg is past the 3 500 kg threshold of stage 4");

        if (!loaded.Factions[s.Brood.Id].TryGetDataBlob<ThrumbroodFactionDB>(out var brood)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        Assert.That(brood.Settings.MaxPerSystem, Is.EqualTo(7));
        Assert.That(brood.Settings.StageThresholds_kg, Is.EqualTo(new ThrumbroodSettings().StageThresholds_kg), "the defaults are replaced, not appended to");
        Assert.That(brood.Settings.EvolutionOrgans, Is.EqualTo(new ThrumbroodSettings().EvolutionOrgans));
        Assert.That(brood.Born, Is.EqualTo(3));

        ThrumbroodGrowth.Grow(larva, 30_000);
        ThrumbroodGrowth.Grow(Find(larva), 30_000);
        Assert.That(Db(Find(larva)).Organs.Select(o => o.Mass_kg), Is.EqualTo(Db(larva).Organs.Select(o => o.Mass_kg)),
            "the system's random stream is saved, so growth after a load picks the same organs");
    }
}
