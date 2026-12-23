using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Salvage;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Thrumbrood;
using Pulsar4X.Weapons;
using static Pulsar4X.Tests.Thrumbrood.ThrumbroodScene;

namespace Pulsar4X.Tests.Thrumbrood;

/// <summary>
/// Thrumbrood combat slice D (docs/plans/thrumbrood-combat-plan.md): creatures eat the wrecks beside them, dead siblings included,
/// through the shared <see cref="Wrecks.Take"/> (<see cref="WreckTakeOrder.Eat"/>), and learn to grow jump and reactor organs from
/// the parts they eat.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ThrumbroodSliceDTests
{
    /// <summary>A creature at <paramref name="stage"/> with its stores full, so a meal is growth.</summary>
    static Entity Creature(ThrumbroodScene s, int stage)
    {
        var creature = s.Creature(stage);
        while (ThrumbroodGrowth.Feed(creature, 10) >= 10) { }
        return creature;
    }

    /// <summary>A player ship on the creatures' orbit, <paramref name="distance_m"/> ahead of them.</summary>
    static Entity Ship(ThrumbroodScene s, double distance_m, bool armed = false, string name = "Freighter")
    {
        if (!s.Player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = factionInfoDB.ShipDesigns.Values
            .Where(d => d.Components.Any(c => c.design.HasAttribute<CargoStorageAtb>()))
            .OrderByDescending(d => d.Components.Count).ThenBy(d => d.UniqueID)
            .First();
        if (!s.Body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double r = 2 * massVolumeDB.RadiusInM; // where SpawnLarva puts the creatures
        var ship = ShipFactory.CreateShip(design, s.Player, s.Body, 2 * Math.Asin(distance_m / (2 * r)), name);
        if (armed)
            ship.SetDataBlob(new GenericFiringWeaponsDB(Array.Empty<ComponentInstance>()));
        return ship;
    }

    /// <summary>The wreck of a player freighter <paramref name="distance_m"/> from the creatures.</summary>
    static Entity WreckAt(ThrumbroodScene s, double distance_m)
    {
        var wreck = Wrecks.WreckAndDestroy(Ship(s, distance_m), "a test");
        Assert.That(wreck, Is.Not.Null);
        return wreck!;
    }

    static double Distance(Entity a, Entity b) => (MoveMath.GetAbsolutePosition(a) - MoveMath.GetAbsolutePosition(b)).Length();

    /// <summary>A whole part of the given kind added to the wreck (what an Early Tech freighter does not carry).</summary>
    static WreckPart AddPart(Entity wreck, string id, IComponentDesignAttribute attribute, long mass = 500)
    {
        var design = new ComponentDesign { UniqueID = id, Name = id, MassPerUnit = mass, CargoTypeID = "general-storage", ComponentType = "Engine" };
        design.AttributesByType[attribute.GetType()] = attribute;
        var part = new WreckPart("test-" + id, design, 1f);
        if (!wreck.TryGetDataBlob<WreckDB>(out var wreckDB)) throw new KeyNotFoundException(nameof(WreckDB));
        wreckDB.Parts.Add(part);
        return part;
    }

    static JumpDriveAtb JumpDrive() => new(100_000, "electricity", 15_000);

    static EnergyGenerationAtb Reactor() => new("uranium", 0.001, "electricity", 1_000, 1e9);

    static double KgPerDay(ThrumbroodScene s, Entity creature)
        => 1_000 * 24 / s.Settings.WreckEatTime_hours * Organ(creature, "mandibles").Mass_kg / s.Settings.NewOrganMass_kg;

    [Test]
    public void ACreatureNextToAWreck_EatsIt_AndGrows()
    {
        var s = Build();
        var creature = Creature(s, 4);
        var wreck = WreckAt(s, 1_000);
        double before = Wrecks.MassKg(wreck);
        double growth = Db(creature).GrowthMass_kg;
        double meal = KgPerDay(s, creature);
        Assume.That(before, Is.GreaterThan(meal), "more wreck than one day's meal");

        ThrumbroodProcessor.Step(s.System, s.Day(1));

        double eaten = before - Wrecks.MassKg(wreck);
        Assert.That(eaten, Is.EqualTo(meal).Within(1e-6), "a day's eating off the wreck");
        Assert.That(Db(creature).GrowthMass_kg - growth, Is.EqualTo(eaten * s.Settings.WreckGrowthYield).Within(1e-6));
    }

    [Test]
    public void ADeadSibling_FeedsAtTheSiblingYield()
    {
        var s = Build();
        var sibling = s.Creature(6);
        var creature = Creature(s, 4);
        ThrumbroodBody.Kill(sibling);
        var wreck = s.System.GetAllEntitiesWithDataBlob<WreckDB>().Single(w => w.IsValid);
        if (!wreck.TryGetDataBlob<WreckDB>(out var wreckWreckDB)) throw new KeyNotFoundException(nameof(WreckDB));
        Assert.That(wreckWreckDB.FormerOwnerId, Is.EqualTo(s.Brood.Id));
        double before = Wrecks.MassKg(wreck);
        double growth = Db(creature).GrowthMass_kg;

        ThrumbroodProcessor.Step(s.System, s.Day(1));

        double eaten = before - (wreck.IsValid ? Wrecks.MassKg(wreck) : 0);
        Assert.That(eaten, Is.GreaterThan(0));
        Assert.That(Db(creature).GrowthMass_kg - growth, Is.EqualTo(eaten * s.Settings.SiblingGrowthYield).Within(1e-6));
    }

    [Test]
    public void ACreature_DoesNotEat_WhileAnArmedEnemyIsNear()
    {
        var s = Build();
        var creature = Creature(s, 4);
        var wreck = WreckAt(s, 1_000);
        var warship = Ship(s, 10_000, armed: true, name: "Warship");
        double before = Wrecks.MassKg(wreck);

        ThrumbroodProcessor.Step(s.System, s.Day(1));
        Assert.That(Wrecks.MassKg(wreck), Is.EqualTo(before), "not while it is watched by guns");

        ShipFactory.DestroyShip(warship);
        ThrumbroodProcessor.Step(s.System, s.Day(2));
        Assert.That(Wrecks.MassKg(wreck), Is.LessThan(before), "once the enemy is gone");
    }

    [Test]
    public void AWreckTwoKmAway_IsNotEaten_YetAtOneKmItIs()
    {
        var s = Build();
        var creature = Creature(s, 4);
        var far = WreckAt(s, 2_050);
        Assert.That(Distance(creature, far), Is.GreaterThan(s.Settings.BiteRange_m));
        double farMass = Wrecks.MassKg(far);

        ThrumbroodProcessor.Step(s.System, s.Day(1));
        Assert.That(Wrecks.MassKg(far), Is.EqualTo(farMass), "out of reach");

        var near = WreckAt(s, 1_000);
        double nearMass = Wrecks.MassKg(near);
        ThrumbroodProcessor.Step(s.System, s.Day(2));
        Assert.That(Wrecks.MassKg(near), Is.LessThan(nearMass));
        Assert.That(Wrecks.MassKg(far), Is.EqualTo(farMass));
    }

    [Test]
    public void EatingAJumpDrive_CanUnlockTheJumpOrgan()
    {
        // No growth from the meal, so the creature stays below the jump organ's stage until it is grown there.
        var s = Build(settings: new ThrumbroodSettings { HarvestChance_Jump = 1, WreckEatTime_hours = 0.01, WreckGrowthYield = 0 });
        var creature = Creature(s, 5);
        var wreck = WreckAt(s, 1_000);
        AddPart(wreck, "jump-drive", JumpDrive());
        Assert.That(s.BroodDB.CanGrowJumpDrive, Is.False);

        ThrumbroodProcessor.Step(s.System, s.Day(1));

        Assert.That(s.BroodDB.CanGrowJumpDrive, Is.True, "the faction learned it");
        Assert.That(s.BroodDB.CanGrowReactor, Is.False);
        Assert.That(Db(creature).Organs.Any(o => o.Id == ThrumbroodGrowth.JumpOrgan), Is.False, "not until its next trigger");

        Assume.That(Db(creature).Stage, Is.LessThan(s.Settings.JumpOrganMinStage));
        ThrumbroodGrowth.Grow(creature, s.Settings.StageThresholds_kg[s.Settings.JumpOrganMinStage - 1]);

        var organ = Organ(creature, ThrumbroodGrowth.JumpOrgan);
        Assert.That(organ.Mass_kg, Is.GreaterThanOrEqualTo(s.Settings.NewOrganMass_kg), "grown in at the new organ mass, and fed since");
        if (!creature.TryGetDataBlob<JumpDriveAbilityDB>(out var ability)) throw new KeyNotFoundException(nameof(JumpDriveAbilityDB));
        Assert.That(ability.MaxJumpMass_kg, Is.EqualTo(organ.Mass_kg * s.Settings.JumpOrgan_MaxMassPerKg).Within(1e-6));

        organ.Mass_kg *= 2; // it grows; the next step resizes it, and the ability follows
        ThrumbroodBody.Step(creature, Db(creature), s.Settings);
        if (!creature.TryGetDataBlob<JumpDriveAbilityDB>(out var jumpDriveAbilityDB)) throw new KeyNotFoundException(nameof(JumpDriveAbilityDB));
        Assert.That(jumpDriveAbilityDB.MaxJumpMass_kg, Is.EqualTo(organ.Mass_kg * s.Settings.JumpOrgan_MaxMassPerKg).Within(1e-6));
    }

    [Test]
    public void EatingAReactor_CanUnlockTheReactorOrgan()
    {
        var s = Build(settings: new ThrumbroodSettings { HarvestChance_Reactor = 1, WreckEatTime_hours = 0.01 });
        var creature = Creature(s, 4);
        var wreck = WreckAt(s, 1_000);
        AddPart(wreck, "reactor", Reactor());

        ThrumbroodProcessor.Step(s.System, s.Day(1));
        Assert.That(s.BroodDB.CanGrowReactor, Is.True);

        var young = s.Creature(s.Settings.ReactorOrganMinStage);
        var part = Part(young, ThrumbroodGrowth.ReactorOrgan);
        Assert.That(part, Is.Not.Null);
        var cell = part!.Design.GetAttribute<EnergyGenerationAtb>();
        Assert.That(cell.FuelType, Is.EqualTo(s.Settings.BiomassId), "it burns biomass from the stores");
        if (!young.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(energyGenAbilityDB.MaxOutputFromCells, Is.EqualTo(cell.PowerOutputMax).Within(1e-9));
    }

    [Test]
    public void AQueen_NeverGrowsAJumpOrgan()
    {
        var s = Build();
        s.BroodDB.CanGrowJumpDrive = true;
        var creature = s.Creature(s.Settings.JumpOrganMinStage);
        Assert.That(creature.HasDataBlob<JumpDriveAbilityDB>(), Is.True);

        Assert.That(ThrumbroodFactory.TryMakeQueen(creature, s.Day(0)), Is.True);
        Assert.That(Db(creature).Organs.Any(o => o.Id == ThrumbroodGrowth.JumpOrgan), Is.False, "crowning takes it away");
        Assert.That(creature.HasDataBlob<JumpDriveAbilityDB>(), Is.False);

        ThrumbroodGrowth.FireTrigger(s.BroodDB, Db(creature), s.Settings.JumpOrganMinStage + 1);
        Assert.That(Db(creature).Organs.Any(o => o.Id == ThrumbroodGrowth.JumpOrgan), Is.False, "and a trigger never gives her one");
    }

    [Test]
    public void ASalvorThatTookTheJumpDrive_LeavesNothingToHarvest()
    {
        var s = Build(settings: new ThrumbroodSettings { HarvestChance_Jump = 1, WreckEatTime_hours = 0.01 });
        Creature(s, 5);
        var wreck = WreckAt(s, 1_000);
        var drive = AddPart(wreck, "jump-drive", JumpDrive());
        var took = Wrecks.Take(wreck, 1e9, WreckTakeOrder.Salvage);
        Assert.That(took.Parts, Does.Contain(drive), "the salvor got there first");

        ThrumbroodProcessor.Step(s.System, s.Day(1));

        Assert.That(s.BroodDB.CanGrowJumpDrive, Is.False);
    }

    [Test]
    public void AnEatenOutWreck_RemovesItself()
    {
        var s = Build(settings: new ThrumbroodSettings { WreckEatTime_hours = 0.001 });
        var sibling = s.Creature(4);
        if (!sibling.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!sibling.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var getFactionOwnerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        cargoStorageDB.AddCargoByUnit(getFactionOwnerFactionInfoDB.Data.CargoGoods.GetAny(s.Settings.BiomassId)!, 20);
        Creature(s, 4);
        ThrumbroodBody.Kill(sibling);
        var wreck = s.System.GetAllEntitiesWithDataBlob<WreckDB>().Single(w => w.IsValid);
        Assert.That(Wrecks.CargoMassKg(wreck), Is.GreaterThan(0), "its stores went into the wreck");

        ThrumbroodProcessor.Step(s.System, s.Day(1));

        Assert.That(wreck.IsValid, Is.False, "eaten down to nothing, biomass and all, and gone");
    }

    [Test]
    public void TheCreatures_LeaveAWrecksCargo_ForSalvors()
    {
        var s = Build(settings: new ThrumbroodSettings { WreckEatTime_hours = 0.001 });
        Creature(s, 4);
        var ship = Ship(s, 1_000);
        if (!s.Player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var steel = playerFactionInfoDB.Data.CargoGoods.GetAny("stainless-steel");
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(shipCargoStorageDB.AddCargoByUnit(steel!, 10), Is.EqualTo(10));
        var wreck = Wrecks.WreckAndDestroy(ship, "a test")!;
        double cargo = Wrecks.CargoMassKg(wreck);

        ThrumbroodProcessor.Step(s.System, s.Day(1));

        if (!wreck.TryGetDataBlob<WreckDB>(out var db)) throw new KeyNotFoundException(nameof(WreckDB));
        Assert.That(db.Parts, Is.Empty, "every part eaten");
        Assert.That(db.HullMassKg, Is.Zero);
        Assert.That(wreck.IsValid, Is.True, "the cargo keeps it");
        Assert.That(Wrecks.CargoMassKg(wreck), Is.EqualTo(cargo), "left for salvors");
    }

    [Test]
    public void AThrumbroodOrganFromAWreck_GivesMaterialsOnly()
    {
        var s = Build();
        s.BroodDB.CanGrowJumpDrive = true;
        var creature = s.Creature(s.Settings.JumpOrganMinStage);
        ThrumbroodBody.Kill(creature);
        var wreck = s.System.GetAllEntitiesWithDataBlob<WreckDB>().Single(w => w.IsValid);
        if (!wreck.TryGetDataBlob<WreckDB>(out var wreckDB)) throw new KeyNotFoundException(nameof(WreckDB));
        var organ = wreckDB.Parts.Single(p => p.Design.HasAttribute<JumpDriveAtb>());
        var ship = Ship(s, 1_000, name: "Salvor");

        Assert.That(ReverseEngineering.StudyRefusal(ship, new ComponentInstance(organ.Design)), Is.EqualTo(ReverseEngineering.OrganPart));
    }
}
