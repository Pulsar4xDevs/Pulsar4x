using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;
using Pulsar4X.Storage;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog item 18, slice 2 (docs/plans/thrumbrood.md): organs are real components on the creature and grow with it,
/// the queen's reserve comes from her solar organs and falls off with distance from the star, and creatures with
/// mandibles eat the asteroid they are at. The creatures and the asteroid are made in test code.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ThrumbroodSlice2Tests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const double AU = 1.495978707e11;

    sealed record Scene(Game Game, Entity Brood, Entity Body, DateTime Start)
    {
        public EntityManager System => Body.Manager!;
        public ThrumbroodSettings Settings => (Brood.TryGetDataBlob<ThrumbroodFactionDB>(out var thrumbroodFactionDB) ? thrumbroodFactionDB : throw new KeyNotFoundException(nameof(ThrumbroodFactionDB))).Settings;
        public Entity Star => (Body.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB))).Parent!;
        public DateTime Day(double days) => Start + TimeSpan.FromDays(days);
    }

    static Scene Build(int seed = 1811, ThrumbroodSettings? settings = null)
    {
        var created = GameSetup.NewFromScenario("Data", EarlyTech, seed);
        var brood = ThrumbroodFactory.CreateFaction(created.Game, settings);
        return new Scene(created.Game, brood, created.Body, created.Body.StarSysDateTime);
    }

    static ThrumbroodDB Db(Entity e) => e.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB));

    static ThrumbroodOrgan Organ(Entity e, string id) => Db(e).Organs.Single(o => o.Id == id);

    static ComponentDesign DesignOf(Entity e, string organId) => ThrumbroodOrgans.ComponentOf(e, Organ(e, organId))!.Design;

    /// <summary>An asteroid circling the star at <paramref name="distance_m"/> with one iron deposit.</summary>
    static Entity Rock(Scene s, double distance_m, long iron = 100_000, BodyType kind = BodyType.Asteroid)
    {
        var rock = Entity.Create();
        var pos = new PositionDB();
        s.System.AddEntity(rock, new BaseDataBlob[]
        {
            pos,
            MassVolumeDB.NewFromMassAndRadius_m(1e18, 100_000),
            new NameDB("Thrumbrood test rock"),
            new MineralsDB(),
        });
        rock.SetDataBlob(new SystemBodyInfoDB { BodyType = kind });
        pos.SetParent(s.Star);
        if (!s.Star.TryGetDataBlob<PositionDB>(out var starPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        pos.AbsolutePosition = starPositionDB.AbsolutePosition + new Vector3(distance_m, 0, 0);
        pos.MoveType = PositionDB.MoveTypes.None;
        rock.SetDataBlob(OrbitDB.FromPosition(s.Star, rock, s.Start));
        if (!s.Brood.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock("iron");
        var ironMineral = data.CargoGoods.GetMineral("iron");
        if (!rock.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        mineralsDB.Minerals[ironMineral.ID] = new MineralDeposit
        {
            Amount = new Masked<long>(iron, AccessLevel.Full),
            HalfOriginalAmount = iron / 2,
            Accessibility = 1,
        };
        return rock;
    }

    /// <summary>Biomass in the creature's stores, kg (slice C: a meal fills them first).</summary>
    static double Biomass(Scene s, Entity creature)
    {
        if (!s.Brood.TryGetDataBlob<FactionInfoDB>(out var broodFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var biomass = broodFactionInfoDB.Data.CargoGoods.GetAny(s.Settings.BiomassId);
        return creature.TryGetDataBlob<CargoStorageDB>(out var cargo) ? cargo.GetUnitsStored(biomass!, false) * biomass!.MassPerUnit : 0;
    }

    static long Iron(Entity rock) => (rock.TryGetDataBlob<MineralsDB>(out var rockMineralsDB) ? rockMineralsDB : throw new KeyNotFoundException(nameof(MineralsDB))).Minerals.Values.Single().Amount.Actual;

    static double DistanceToStar(Scene s, Entity e)
        => Vector3.Distance((e.TryGetDataBlob<PositionDB>(out var ePositionDB) ? ePositionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition, (s.Star.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition);

    // ----- organs are components -----

    [Test]
    public void EveryOrgan_IsAnInstalledComponent_WithItsAbility()
    {
        var s = Build();
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(larva, 1_000_000);
        var db = Db(larva);
        Assert.That(db.Organs.Count, Is.EqualTo(12));
        if (!larva.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(instances.AllComponents.Count, Is.EqualTo(11), "one component per organ but the carapace, which is armour (slice B)");
        foreach (var organ in db.Organs.Where(o => o.Id != ThrumbroodBody.Carapace))
        {
            var part = ThrumbroodOrgans.ComponentOf(larva, organ);
            Assert.That(part, Is.Not.Null, organ.Id);
            Assert.That(part!.Design.MassPerUnit, Is.EqualTo((long)Math.Round(organ.Mass_kg)), organ.Id);
        }

        Assert.That(DesignOf(larva, "solar-skin").GetAttribute<EnergySolarGenerationAtb>().Area_m2,
            Is.EqualTo(Organ(larva, "solar-skin").Mass_kg * s.Settings.SolarArea_m2PerKg).Within(1e-9));
        Assert.That(DesignOf(larva, "solar-fins").HasAttribute<EnergySolarGenerationAtb>(), Is.True);
        if (!larva.TryGetDataBlob<EnergyGenAbilityDB>(out var gen)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(gen.SolarPanels, Has.Count.EqualTo(2));
        Assert.That(gen.MaxOutputFromSolar, Is.GreaterThan(0), "the solar organs make power at 1 AU");
        Assert.That(gen.EnergyStoreMax["electricity"], Is.EqualTo(Organ(larva, "energy-store").Mass_kg * s.Settings.StoreKJPerKg).Within(1e-6));
        if (!larva.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assert.That(newtonThrustAbilityDB.ThrustInNewtons, Is.GreaterThan(0), "the ion drive organ installs thrust");
        Assert.That(larva.HasDataBlob<SensorAbilityDB>(), Is.True, "the sensor pits join the sensor ability");
        Assert.That(ThrumbroodOrgans.BitePerDay(larva),
            Is.EqualTo(s.Settings.AsteroidBite_kgPerDay * Organ(larva, "mandibles").Mass_kg / s.Settings.NewOrganMass_kg).Within(1e-9));
        // Slice C gave the gut, spines, vents and crown their working attributes; the brood sac stays a marker (Q8).
        Assert.That(DesignOf(larva, "brood-sac").GetAttribute<ThrumbroodOrganAtb>().OrganId, Is.EqualTo("brood-sac"));
        if (!larva.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        Assert.That(massVolumeDB.MassDry, Is.EqualTo(ThrumbroodBody.BodyOf(larva)!.SupportMassKg + db.OrganMass_kg).Within(1e-6),
            "the mass is the body's supports and the organs");
    }

    [Test]
    public void Enlarging_ScalesTheOrgansOutput()
    {
        var s = Build();
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(larva, s.Settings.StageThresholds_kg[2]); // stage 3: solar-skin, ion-drive, energy-store
        if (!larva.TryGetDataBlob<EnergyGenAbilityDB>(out var gen)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        double skinBefore = Organ(larva, "solar-skin").Mass_kg;
        double solarMassBefore = skinBefore + Organ(larva, "solar-fins").Mass_kg;
        double solarBefore = gen.MaxOutputFromSolar;
        double storeBefore = gen.EnergyStoreMax["electricity"];

        ThrumbroodGrowth.Grow(larva, s.Settings.StageThresholds_kg[3] - s.Settings.StageThresholds_kg[2] - 1);
        Assert.That(Db(larva).Stage, Is.EqualTo(3));
        double skin = Organ(larva, "solar-skin").Mass_kg;
        double solarMass = skin + Organ(larva, "solar-fins").Mass_kg;
        double store = Organ(larva, "energy-store").Mass_kg;
        Assert.That(skin, Is.GreaterThan(skinBefore), "this seed enlarges the skin");
        Assert.That(DesignOf(larva, "solar-skin").GetAttribute<EnergySolarGenerationAtb>().Area_m2, Is.EqualTo(skin * s.Settings.SolarArea_m2PerKg).Within(1e-9));
        Assert.That(gen.MaxOutputFromSolar, Is.EqualTo(solarBefore * solarMass / solarMassBefore).Within(solarBefore * 1e-9), "solar output follows total solar mass");

        var battery = DesignOf(larva, "energy-store").GetAttribute<EnergyStoreAtb>();
        Assert.That(battery.MaxStore, Is.EqualTo(store * s.Settings.StoreKJPerKg).Within(1e-6));
        Assert.That(gen.EnergyStoreMax["electricity"], Is.EqualTo(battery.MaxStore).Within(1e-6));
        Assert.That(gen.EnergyStoreMax["electricity"], Is.GreaterThanOrEqualTo(storeBefore));
        Assert.That(gen.StoreCharge_kW, Is.EqualTo(battery.MaxCharge_kW).Within(1e-9), "the rates follow too");
        if (!larva.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(componentInstancesDB.AllComponents.Count, Is.EqualTo(4), "enlarging adds no component");
    }

    // ----- solar -----

    [Test]
    public void SolarIntake_FallsOffWithDistance()
    {
        var s = Build();
        var near = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        var far = ThrumbroodFactory.SpawnLarva(s.Brood, Rock(s, 3 * AU));
        double nearKW = ThrumbroodProcessor.SolarKW(near);
        double farKW = ThrumbroodProcessor.SolarKW(far);
        Assert.That(nearKW, Is.GreaterThan(0));
        double expected = Math.Pow(DistanceToStar(s, near) / DistanceToStar(s, far), 2);
        Assert.That(farKW / nearKW, Is.EqualTo(expected).Within(expected * 0.05), "inverse square");
    }

    [Test]
    public void TheQueensReserve_FollowsHerSolarIntake_LessFarFromTheStar()
    {
        double Gain(bool far)
        {
            var s = Build(settings: new ThrumbroodSettings { BroodSacReserve_kgPerKg = 1e9 }); // her sac does not cap the reserve here
            var queen = ThrumbroodFactory.SeedQueen(s.Brood, far ? Rock(s, 3 * AU, iron: 0) : s.Body);
            double kW = ThrumbroodProcessor.SolarKW(queen);
            ThrumbroodProcessor.Step(s.System, s.Day(10));
            Assert.That(Db(queen).SpawnReserve_kg, Is.EqualTo(kW * 24 * 10 * s.Settings.ReserveKgPerKWh).Within(1e-9));
            return Db(queen).SpawnReserve_kg;
        }

        double near = Gain(false);
        double far = Gain(true);
        Assert.That(near, Is.GreaterThan(0));
        Assert.That(far, Is.LessThan(near / 5), "about a ninth of the 1 AU gain at 3 AU");
    }

    // ----- eating -----

    [Test]
    public void ACreatureWithMandibles_EatsTheAsteroidItOrbits_AndGrowsByTheYield()
    {
        var s = Build();
        var rock = Rock(s, 2.5 * AU);
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, rock);
        ThrumbroodGrowth.Grow(larva, s.Settings.StageThresholds_kg[3]); // stage 4: mandibles
        Assert.That(Db(larva).Stage, Is.EqualTo(4));
        double bite = ThrumbroodOrgans.BitePerDay(larva);
        double growth = Db(larva).GrowthMass_kg;
        Assert.That(bite, Is.EqualTo(s.Settings.AsteroidBite_kgPerDay).Within(1e-9), "new mandibles bite the base rate");

        ThrumbroodProcessor.Step(s.System, s.Day(3));

        long eaten = (long)Math.Floor(3 * bite + 1e-9);
        Assert.That(Iron(rock), Is.EqualTo(100_000 - eaten), "the asteroid's minerals really go down");
        // Slice C: the meal tops up the biomass store first, the rest is growth.
        Assert.That(Db(larva).GrowthMass_kg + Biomass(s, larva), Is.EqualTo(growth + eaten * s.Settings.AsteroidGrowthYield).Within(1e-9));
    }

    [Test]
    public void ACreature_EatsARockWithinRange_ButNotOneOutOfRange()
    {
        var s = Build();
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(larva, s.Settings.StageThresholds_kg[3]);
        if (!larva.TryGetDataBlob<PositionDB>(out var larvaPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!s.Star.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var here = larvaPositionDB.AbsolutePosition - positionDB.AbsolutePosition;
        double r = here.Length();
        var outOfRange = Rock(s, r + 2 * s.Settings.EatRange_km * 1000);
        if (!outOfRange.TryGetDataBlob<PositionDB>(out var outOfRangePositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!larva.TryGetDataBlob<PositionDB>(out var positionDB2)) throw new KeyNotFoundException(nameof(PositionDB));
        outOfRangePositionDB.AbsolutePosition = positionDB2.AbsolutePosition + new Vector3(0, 0, 2 * s.Settings.EatRange_km * 1000);
        Assert.That(ThrumbroodProcessor.FoodFor(larva, s.Settings), Is.Null, "Earth is not edible and the rock is too far");

        var inRange = Rock(s, r);
        if (!inRange.TryGetDataBlob<PositionDB>(out var inRangePositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!larva.TryGetDataBlob<PositionDB>(out var positionDB3)) throw new KeyNotFoundException(nameof(PositionDB));
        inRangePositionDB.AbsolutePosition = positionDB3.AbsolutePosition + new Vector3(0, 0, s.Settings.EatRange_km * 500);
        Assert.That(ThrumbroodProcessor.FoodFor(larva, s.Settings), Is.SameAs(inRange));
        ThrumbroodProcessor.Step(s.System, s.Day(1));
        Assert.That(Iron(inRange), Is.LessThan(100_000));
        Assert.That(Iron(outOfRange), Is.EqualTo(100_000));
    }

    [Test]
    public void NoMandibles_GrazesAtTheLarvaRate_AndNoAsteroid_EatsNothing()
    {
        var s = Build();
        var rock = Rock(s, 2.5 * AU);
        var young = ThrumbroodFactory.SpawnLarva(s.Brood, rock); // stage 1: no mandibles
        var hungry = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(hungry, s.Settings.StageThresholds_kg[3]);
        double youngGrowth = Db(young).GrowthMass_kg;
        double hungryGrowth = Db(hungry).GrowthMass_kg;

        ThrumbroodProcessor.Step(s.System, s.Day(5));

        // Item 18, 1 Jan 2027: before this a larva with no mandibles ate nothing and so could never grow.
        long grazed = (long)Math.Floor(5 * s.Settings.LarvaGraze_kgPerDay + 1e-9);
        Assert.That(Iron(rock), Is.EqualTo(100_000 - grazed), "a larva grazes the rock it is at");
        Assert.That(Db(young).GrowthMass_kg + Biomass(s, young), Is.EqualTo(youngGrowth + grazed * s.Settings.AsteroidGrowthYield).Within(1e-9));
        Assert.That(Db(hungry).GrowthMass_kg, Is.EqualTo(hungryGrowth), "Earth is not an asteroid");
    }

    [Test]
    public void ALarvaGrazing_ReachesStageTwo_AndGrowsItsIonDrive()
    {
        var s = Build();
        var rock = Rock(s, 2.5 * AU);
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, rock);
        double days = (s.Settings.StageThresholds_kg[1] + 200) / (s.Settings.LarvaGraze_kgPerDay * s.Settings.AsteroidGrowthYield);

        ThrumbroodProcessor.Step(s.System, s.Day(days));

        Assert.That(Db(larva).Stage, Is.EqualTo(2), "slow, but it grows on rock alone");
        Assert.That(Db(larva).Organs.Select(o => o.Id), Does.Contain("ion-drive"));
        Assert.That(larva.HasDataBlob<NewtonThrustAbilityDB>(), Is.True);
    }

    [Test, Category("FastCheck")]
    public void TheDefaults_GrowSlowlyOnRock_AndFasterOnShipsAndSiblings()
    {
        var d = new ThrumbroodSettings();
        Assert.That(d.AsteroidGrowthYield, Is.LessThan(d.WreckGrowthYield));
        Assert.That(d.WreckGrowthYield, Is.LessThanOrEqualTo(d.SiblingGrowthYield));
        Assert.That(d.LarvaGraze_kgPerDay, Is.LessThan(d.AsteroidBite_kgPerDay), "a larva grazes more slowly than new mandibles bite");
        double wreckPerDay = 1_000 * 24 / d.WreckEatTime_hours; // per new pair of mandibles (ThrumbroodProcessor.EatWreck)
        Assert.That(wreckPerDay * d.WreckGrowthYield, Is.GreaterThan(d.AsteroidBite_kgPerDay * d.AsteroidGrowthYield), "a wreck feeds faster than a rock");
    }

    // ----- the ion drive grows with its organ (item 18, 1 Jan 2027) -----

    static double Thrust(Entity e) => (e.TryGetDataBlob<NewtonThrustAbilityDB>(out var t) ? t : throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB))).ThrustInNewtons;

    static double ExpectedThrust(Scene s, double driveKg) => s.Settings.IonExhaustVelocity_ms * s.Settings.IonFuelBurn_kgPerSPerKg * driveKg;

    [Test]
    public void TheIonDrive_GrowsWithItsOrgan_AndIsNeverCountedTwice()
    {
        var s = Build();
        var creature = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(creature, s.Settings.StageThresholds_kg[1]); // stage 2: the drive grows in
        Assert.That(Thrust(creature), Is.EqualTo(ExpectedThrust(s, Organ(creature, "ion-drive").Mass_kg)).Within(1e-9));
        double first = Thrust(creature);

        ThrumbroodGrowth.Grow(creature, 900); // still stage 2: enlarging only
        ThrumbroodBody.Step(creature, Db(creature), s.Settings); // a growth step resizes the organs
        double drive = Organ(creature, "ion-drive").Mass_kg;
        Assume.That(drive, Is.GreaterThan(s.Settings.DriveInitialMass_kg), "this seed enlarges the drive");
        Assert.That(Thrust(creature), Is.EqualTo(ExpectedThrust(s, drive)).Within(1e-9), "thrust follows the organ's mass");
        Assert.That(Thrust(creature), Is.GreaterThan(first));
        var designBurn = DesignOf(creature, "ion-drive").GetAttribute<NewtonionThrustAtb>().FuelBurnRate;
        if (!creature.TryGetDataBlob<NewtonThrustAbilityDB>(out var ability)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assert.That(ability.FuelBurnRate, Is.EqualTo(designBurn).Within(1e-15));
        Assert.That(ability.PowerDraw_kW, Is.EqualTo(DesignOf(creature, "ion-drive").GetAttribute<NewtonionThrustAtb>().PowerDraw_kW).Within(1e-9));

        ThrumbroodBody.Step(creature, Db(creature), s.Settings);
        ThrumbroodBody.Step(creature, Db(creature), s.Settings);
        Assert.That(Thrust(creature), Is.EqualTo(ExpectedThrust(s, drive)).Within(1e-9), "more steps do not add it again");
    }

    [Test]
    public void ALostIonDrive_TakesItsThrustWithIt()
    {
        var s = Build();
        var creature = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(creature, s.Settings.StageThresholds_kg[2]); // stage 3, so losing the drive alone does not kill it
        Assume.That(Thrust(creature), Is.GreaterThan(0));
        creature.RemoveComponent(ThrumbroodOrgans.ComponentOf(creature, Organ(creature, "ion-drive"))!);

        ThrumbroodProcessor.Step(s.System, s.Day(1));

        Assume.That(creature.IsValid, Is.True);
        Assert.That(Organ(creature, "ion-drive").Lost, Is.True);
        Assert.That(Thrust(creature), Is.Zero, "no drive organ, no thrust (the engine's uninstall would have kept it)");
    }

    [Test]
    public void TheThrumbroodPass_LeavesANormalShipsThrustAlone()
    {
        var s = Build();
        var ship = s.System.GetAllEntitiesWithDataBlob<NewtonThrustAbilityDB>().Where(e => !e.HasDataBlob<ThrumbroodDB>()).OrderBy(e => e.Id).First();
        double before = Thrust(ship);
        var creature = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(creature, s.Settings.StageThresholds_kg[2]);
        ThrumbroodProcessor.Step(s.System, s.Day(1));
        Assert.That(Thrust(ship), Is.EqualTo(before));
    }

    [Test]
    public void Eating_StopsWhenTheRockIsBare()
    {
        var s = Build();
        var rock = Rock(s, 2.5 * AU, iron: 30);
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, rock);
        ThrumbroodGrowth.Grow(larva, s.Settings.StageThresholds_kg[3]);
        double growth = Db(larva).GrowthMass_kg;
        ThrumbroodProcessor.Step(s.System, s.Day(2));
        Assert.That(Iron(rock), Is.EqualTo(0));
        Assert.That(Db(larva).GrowthMass_kg + Biomass(s, larva), Is.EqualTo(growth + 30 * s.Settings.AsteroidGrowthYield).Within(1e-9));
    }

    // ----- save and load -----

    [Test]
    public void SaveAndLoad_KeepsTheOrganComponents_AndTheyStillGrow()
    {
        var s = Build();
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(larva, 60_000);
        ThrumbroodProcessor.Step(s.System, s.Day(5));

        var loaded = GameSetup.LoadSaveJson(Game.Save(s.Game)).Game;
        Entity Find(Entity e)
        {
            Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(e.Id, out var found), Is.True);
            return found;
        }

        var after = Find(larva);
        Assert.That(Db(Find(queen)).SpawnReserve_kg, Is.EqualTo(Db(queen).SpawnReserve_kg));
        foreach (var organ in Db(larva).Organs.Where(o => o.Id != ThrumbroodBody.Carapace))
        {
            var a = ThrumbroodOrgans.ComponentOf(larva, organ)!;
            var b = ThrumbroodOrgans.ComponentOf(after, Organ(after, organ.Id))!;
            Assert.That(b, Is.Not.Null, organ.Id);
            Assert.That(b.UniqueID, Is.EqualTo(a.UniqueID));
            Assert.That(b.Design.AttributesByType.Keys, Is.EquivalentTo(a.Design.AttributesByType.Keys), organ.Id);
        }
        if (!after.TryGetDataBlob<EnergyGenAbilityDB>(out var gen)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        if (!larva.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(gen.EnergyStoreMax["electricity"], Is.EqualTo(energyGenAbilityDB.EnergyStoreMax["electricity"]).Within(1e-6));
        Assert.That(gen.SolarPanels, Does.Contain(DesignOf(after, "solar-skin").GetAttribute<EnergySolarGenerationAtb>()),
            "the plant holds the organ's own attribute, so resizing it reaches the plant");
        Assert.That(ThrumbroodOrgans.BitePerDay(after), Is.EqualTo(ThrumbroodOrgans.BitePerDay(larva)));

        ThrumbroodGrowth.Grow(larva, 5_000);
        ThrumbroodGrowth.Grow(after, 5_000);
        foreach (var organ in Db(larva).Organs.Where(o => o.Id != ThrumbroodBody.Carapace))
            Assert.That(DesignOf(after, organ.Id).MassPerUnit, Is.EqualTo(DesignOf(larva, organ.Id).MassPerUnit), organ.Id);
        if (!after.TryGetDataBlob<EnergyGenAbilityDB>(out var afterEnergyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        if (!larva.TryGetDataBlob<EnergyGenAbilityDB>(out var larvaEnergyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(afterEnergyGenAbilityDB.MaxOutputFromSolar,
            Is.EqualTo(larvaEnergyGenAbilityDB.MaxOutputFromSolar).Within(1e-9));
    }

    [Test]
    public void ASlice1Save_GetsItsOrganComponents_AndIgnoresTheOldReserveSetting()
    {
        var s = Build(settings: new ThrumbroodSettings { ReserveKgPerKWh = 3 });
        var larva = ThrumbroodFactory.SpawnLarva(s.Brood, s.Body);
        ThrumbroodGrowth.Grow(larva, 8_000); // stage 5
        // Slice 1 had the organs as records only: take the components off and forget them.
        foreach (var organ in Db(larva).Organs.Where(o => o.Id != ThrumbroodBody.Carapace))
        {
            larva.RemoveComponent(ThrumbroodOrgans.ComponentOf(larva, organ)!);
            organ.ComponentId = "";
        }
        if (!larva.TryGetDataBlob<ComponentInstancesDB>(out var larvaComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(larvaComponentInstancesDB.AllComponents, Is.Empty);
        // ...and its settings named the flat reserve rate.
        string json = Game.Save(s.Game).Replace("\"ReserveKgPerKWh\":", "\"QueenReservePerDay_kg\":");

        var loaded = GameSetup.LoadSaveJson(json).Game;
        Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(larva.Id, out var after), Is.True);
        if (!loaded.Factions[s.Brood.Id].TryGetDataBlob<ThrumbroodFactionDB>(out var brood)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        Assert.That(brood.Settings.ReserveKgPerKWh, Is.EqualTo(new ThrumbroodSettings().ReserveKgPerKWh), "the old name is ignored; the default applies");

        ThrumbroodProcessor.Step(after.Manager!, s.Day(1));
        if (!after.TryGetDataBlob<ComponentInstancesDB>(out var afterComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(afterComponentInstancesDB.AllComponents.Count, Is.EqualTo(5), "the next pass installs every organ but the carapace");
        foreach (var organ in Db(after).Organs.Where(o => o.Id != ThrumbroodBody.Carapace))
            Assert.That(ThrumbroodOrgans.ComponentOf(after, organ)!.Design.MassPerUnit, Is.EqualTo((long)Math.Round(organ.Mass_kg)), organ.Id);
        if (!after.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(energyGenAbilityDB.SolarPanels, Has.Count.EqualTo(2));
    }
}
