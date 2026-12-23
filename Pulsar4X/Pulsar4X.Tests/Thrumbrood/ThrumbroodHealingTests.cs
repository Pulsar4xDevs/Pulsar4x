using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Ships;
using Pulsar4X.Thrumbrood;
using Pulsar4X.Weapons;
using static Pulsar4X.Tests.Thrumbrood.ThrumbroodScene;

namespace Pulsar4X.Tests.Thrumbrood;

/// <summary>
/// Thrumbrood combat slice F, Jon's healing rule (docs/plans/thrumbrood-combat-plan.md): a damaged organ heals slowly, a lost organ
/// grows back more slowly, the time scales with the damage; food goes to the stores, then repair, then growth; nothing heals near
/// an armed enemy (Q15).
/// </summary>
[TestFixture]
[NonParallelizable]
public class ThrumbroodHealingTests
{
    /// <summary>A creature at <paramref name="stage"/> with its stores full, so a meal goes past them.</summary>
    static Entity Creature(ThrumbroodScene s, int stage)
    {
        var creature = s.Creature(stage);
        while (ThrumbroodGrowth.Feed(creature, 10) >= 10) { } // fills the stores; the last few kg are growth
        Assume.That(ThrumbroodHealing.InCombat(creature, s.Settings), Is.False, "no armed enemy near");
        return creature;
    }

    static void Days(ThrumbroodScene s, int from, int to)
    {
        for (int day = from; day <= to; day++)
            ThrumbroodProcessor.Step(s.System, s.Day(day));
    }

    static float Health(Entity creature, string organ) => Part(creature, organ)!.HealthPercent;

    [Test]
    public void AnInjuredCreature_PutsItsFoodIntoRepair_NotGrowth()
    {
        var s = Build();
        var creature = Creature(s, 6);
        Part(creature, "mandibles")!.HealthPercent = 0.5f;
        double growth = Db(creature).GrowthMass_kg;

        ThrumbroodGrowth.Feed(creature, 300);

        Assert.That(Db(creature).GrowthMass_kg, Is.EqualTo(growth));
        Assert.That(Db(creature).RepairPool_kg, Is.EqualTo(300).Within(1e-9));
    }

    [Test]
    public void AHalfDamagedOrgan_HealsInAboutTwentyFiveDays()
    {
        var s = Build();
        var creature = Creature(s, 6);
        Part(creature, "mandibles")!.HealthPercent = 0.5f;
        Db(creature).RepairPool_kg = 100_000;

        Days(s, 1, 24);
        Assert.That(Health(creature, "mandibles"), Is.LessThan(1f));
        Assert.That(Health(creature, "mandibles"), Is.EqualTo(0.5 + 24 * s.Settings.HealFraction_perDay).Within(1e-4), "2 % a day");
        Days(s, 25, 26);
        Assert.That(Health(creature, "mandibles"), Is.EqualTo(1f));
    }

    [Test]
    public void ATenPercentDamagedOrgan_HealsFaster()
    {
        var s = Build();
        var creature = Creature(s, 6);
        Part(creature, "mandibles")!.HealthPercent = 0.9f;
        Db(creature).RepairPool_kg = 100_000;

        Days(s, 1, 4);
        Assert.That(Health(creature, "mandibles"), Is.LessThan(1f));
        Days(s, 5, 6);
        Assert.That(Health(creature, "mandibles"), Is.EqualTo(1f), "about five days");
    }

    [Test]
    public void ALostOrgan_GrowsBackMoreSlowly_AndComesBackWhole_AtAGrowthStep()
    {
        var s = Build();
        var creature = Creature(s, 6);
        var organ = Organ(creature, "mandibles");
        double mass = organ.Mass_kg;
        DamageResultApplier.Apply(creature, Destroying(creature, "mandibles"));
        Assert.That(organ.Lost, Is.True);
        Db(creature).RepairPool_kg = 100_000;
        int steps = Db(creature).StepsTaken;
        double days = 1 / s.Settings.RegrowFraction_perDay;

        ThrumbroodProcessor.Step(s.System, s.Day(days / 2));
        Assert.That(organ.Lost, Is.True, "half way");
        Assert.That(organ.Regrown_kg, Is.EqualTo(mass / 2).Within(1e-6));
        Assert.That(Db(creature).RepairPool_kg, Is.EqualTo(100_000 - mass / 2 * s.Settings.RegrowCostFactor).Within(1e-6), "it costs more than its mass");

        ThrumbroodProcessor.Step(s.System, s.Day(days));
        Assert.That(organ.Lost, Is.False);
        Assert.That(organ.Mass_kg, Is.EqualTo(mass), "at its recorded mass");
        var part = Part(creature, "mandibles");
        Assert.That(part, Is.Not.Null);
        Assert.That(part!.HealthPercent, Is.EqualTo(1f));
        Assert.That(Db(creature).StepsTaken, Is.EqualTo(steps + 1), "coming back is a growth step");
        Assert.That(ThrumbroodBody.BodyOf(creature)!.Components.Select(c => c.design), Does.Contain(part.Design));
    }

    [Test]
    public void WithNoFood_NothingHeals()
    {
        var s = Build();
        var creature = Creature(s, 6);
        Part(creature, "mandibles")!.HealthPercent = 0.5f;

        Days(s, 1, 10);

        Assert.That(Health(creature, "mandibles"), Is.EqualTo(0.5f));
    }

    /// <summary>A ship of the player (hostile: no stance set) 10 km from the creature, with its weapons firing.</summary>
    static Entity Warship(ThrumbroodScene s)
    {
        if (!s.Player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = factionInfoDB.ShipDesigns.Values.OrderBy(d => d.UniqueID).First();
        if (!s.Body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double r = 2 * massVolumeDB.RadiusInM; // where SpawnLarva puts the creature
        var ship = ShipFactory.CreateShip(design, s.Player, s.Body, 10_000 / r, "Warship");
        ship.SetDataBlob(new GenericFiringWeaponsDB(Array.Empty<ComponentInstance>()));
        return ship;
    }

    [Test]
    public void NothingHeals_WhileAnArmedEnemyIsNear()
    {
        var s = Build();
        var creature = Creature(s, 6);
        Part(creature, "mandibles")!.HealthPercent = 0.5f;
        Db(creature).RepairPool_kg = 100_000;
        var warship = Warship(s);
        Assert.That(ThrumbroodHealing.InCombat(creature, s.Settings), Is.True);

        Days(s, 1, 10);
        Assert.That(Health(creature, "mandibles"), Is.EqualTo(0.5f));

        ShipFactory.DestroyShip(warship);
        Days(s, 11, 11);
        Assert.That(Health(creature, "mandibles"), Is.GreaterThan(0.5f), "it heals once the enemy is gone");
    }

    [Test]
    public void FoodStillGoesToThePool_WhileInCombat()
    {
        var s = Build();
        var creature = Creature(s, 6);
        Part(creature, "mandibles")!.HealthPercent = 0.5f;
        Warship(s);
        double growth = Db(creature).GrowthMass_kg;

        ThrumbroodGrowth.Feed(creature, 300);

        Assert.That(Db(creature).RepairPool_kg, Is.EqualTo(300).Within(1e-9));
        Assert.That(Db(creature).GrowthMass_kg, Is.EqualTo(growth));
    }

    [Test]
    public void OnceHealed_TheRestOfThePool_GoesToGrowth()
    {
        var s = Build();
        var creature = Creature(s, 6);
        double mass = Organ(creature, "mandibles").Mass_kg;
        Part(creature, "mandibles")!.HealthPercent = 0.9f;
        ThrumbroodGrowth.Feed(creature, 1_000);
        double growth = Db(creature).GrowthMass_kg;

        Days(s, 1, 6);

        Assert.That(Health(creature, "mandibles"), Is.EqualTo(1f));
        Assert.That(Db(creature).RepairPool_kg, Is.Zero);
        double healCost = 0.1f * mass * s.Settings.HealCost_kgPerKg;
        Assert.That(Db(creature).GrowthMass_kg, Is.EqualTo(growth + 1_000 - healCost).Within(0.01 * mass), "the rest grew it");
    }

    [Test]
    public void TheCarapace_HealsPlateByPlate()
    {
        var s = Build(settings: new ThrumbroodSettings { HealFraction_perDay = 0.001 }); // slow, so one day's budget is under a plate
        var creature = Creature(s, 6);
        var plates = ThrumbroodBody.Plates(creature).OrderBy(p => p.Id, StringComparer.Ordinal).ToList();
        Assert.That(plates.Count, Is.GreaterThan(2));
        ShipArmor.SetArmorPlateHealth(creature, plates[0].Id, 0.2f);
        ShipArmor.SetArmorPlateHealth(creature, plates[1].Id, 0.6f);
        Db(creature).RepairPool_kg = 100_000;
        double budget = s.Settings.HealFraction_perDay * Organ(creature, ThrumbroodBody.Carapace).Mass_kg;
        Assume.That(budget, Is.LessThan(0.4 * plates[0].MassKg), "one day heals less than the weakest plate needs");

        Days(s, 1, 1);

        Assert.That(ShipArmor.GetArmorPlateHealth(creature, plates[0].Id), Is.EqualTo(0.2 + budget / plates[0].MassKg).Within(1e-4), "the weakest first");
        Assert.That(ShipArmor.GetArmorPlateHealth(creature, plates[1].Id), Is.EqualTo(0.6f), "the next waits");

        Days(s, 2, 100);
        Assert.That(ShipArmor.DamagedPlates(creature), Is.Empty, "in time, all whole");
    }

    [Test]
    public void AStarvedCreature_DiesBeforeItCanRegrow()
    {
        var s = Build(settings: new ThrumbroodSettings { KillLostOrganShare = 1.0 });
        var creature = s.Creature(4);
        creature.RemoveComponent(Part(creature, "solar-skin")!);
        creature.RemoveComponent(Part(creature, "energy-store")!);
        Db(creature).RepairPool_kg = 1_000_000;

        ThrumbroodProcessor.Step(s.System, s.Day(1 / s.Settings.RegrowFraction_perDay));

        Assert.That(creature.IsValid, Is.False);
    }
}
