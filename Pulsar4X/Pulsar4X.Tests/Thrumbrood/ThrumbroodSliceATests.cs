using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Damage;
using Pulsar4X.Thrumbrood;
using static Pulsar4X.Tests.Thrumbrood.ThrumbroodScene;

namespace Pulsar4X.Tests.Thrumbrood;

/// <summary>
/// Thrumbrood combat slice A (docs/plans/thrumbrood-combat-plan.md): a lost organ stays lost, the mass follows the living organs,
/// the kill rule (Jon's Q4) holds, and the organs are chitin and tissue to the damage engine.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ThrumbroodSliceATests
{
    [Test]
    public void ALostOrgan_StaysLost_AfterTheDailyPass()
    {
        var s = Build();
        var creature = s.Creature(4);
        var drive = Organ(creature, "ion-drive");
        Assume.That(drive.Mass_kg / Db(creature).RecordedOrganMass_kg, Is.LessThan(s.Settings.KillLostOrganShare), "losing it alone does not kill");
        double mass = Mass(creature);
        int parts = creature.GetDataBlob<ComponentInstancesDB>().AllComponents.Count;

        creature.RemoveComponent(Part(creature, "ion-drive")!);
        ThrumbroodProcessor.Step(s.System, s.Day(1));

        Assert.That(creature.IsValid, Is.True);
        Assert.That(drive.Lost, Is.True);
        Assert.That(Part(creature, "ion-drive"), Is.Null, "no component comes back");
        Assert.That(creature.GetDataBlob<ComponentInstancesDB>().AllComponents.Count, Is.EqualTo(parts - 1));
        Assert.That(Mass(creature), Is.EqualTo(mass - drive.Mass_kg).Within(1), "the mass falls by the organ's");

        ThrumbroodProcessor.Step(s.System, s.Day(2));
        Assert.That(Part(creature, "ion-drive"), Is.Null, "still lost the next day");
    }

    [Test]
    public void AMeal_NeverEnlargesALostOrgan()
    {
        var s = Build();
        var creature = s.Creature(4);
        creature.RemoveComponent(Part(creature, "ion-drive")!);
        ThrumbroodProcessor.Step(s.System, s.Day(1));
        double lostMass = Organ(creature, "ion-drive").Mass_kg;
        double living = Db(creature).OrganMass_kg;

        ThrumbroodGrowth.Feed(creature, 2_000);

        Assert.That(Organ(creature, "ion-drive").Mass_kg, Is.EqualTo(lostMass));
        Assert.That(Db(creature).OrganMass_kg, Is.EqualTo(living + 2_000).Within(1e-6), "all of the meal went to living organs");
        Assert.That(Part(creature, "ion-drive"), Is.Null);
    }

    [Test]
    public void ACreatureShotDownToHalfItsOrganMass_Dies()
    {
        var s = Build();
        var creature = s.Creature(6);
        var db = Db(creature);
        double half = s.Settings.KillLostOrganShare * db.RecordedOrganMass_kg;
        var shot = db.Organs.OrderByDescending(o => o.Mass_kg).Select(o => o.Id).ToList();
        int take = 1;
        while (shot.Take(take).Sum(id => Organ(creature, id).Mass_kg) < half)
            take++;
        Assume.That(take, Is.LessThan(db.Organs.Count), "organs are left alive: this is rule 2, not rule 1");

        var applied = DamageResultApplier.Apply(creature, Destroying(creature, shot.Take(take).ToArray()));

        Assert.That(applied.ShipDestroyed, Is.True);
        Assert.That(creature.IsValid, Is.False, "the entity is gone");
    }

    [Test]
    public void ACreatureThatLosesLess_LivesOn()
    {
        var s = Build();
        var creature = s.Creature(6);
        var db = Db(creature);
        var smallest = db.Organs.OrderBy(o => o.Mass_kg).First();
        double mass = Mass(creature);

        var applied = DamageResultApplier.Apply(creature, Destroying(creature, smallest.Id));

        Assert.That(applied.ShipDestroyed, Is.False);
        Assert.That(creature.IsValid, Is.True);
        Assert.That(smallest.Lost, Is.True, "the hit marks it lost at once");
        Assert.That(Mass(creature), Is.EqualTo(mass - smallest.Mass_kg).Within(1));
    }

    [Test]
    public void ACreatureWithNoSolarAndNoStore_StarvesInTheDailyPass()
    {
        var s = Build(settings: new ThrumbroodSettings { KillLostOrganShare = 1.0 }); // rule 3 alone
        var creature = s.Creature(4);
        creature.RemoveComponent(Part(creature, "solar-skin")!);
        creature.RemoveComponent(Part(creature, "energy-store")!);

        ThrumbroodProcessor.Step(s.System, s.Day(1));

        Assert.That(creature.IsValid, Is.False);
    }

    [Test]
    public void AYoungCreatureWithNoSolar_StarvesToo()
    {
        var s = Build(settings: new ThrumbroodSettings { KillLostOrganShare = 1.0 });
        var creature = s.Creature(2); // no store grown yet: it counts as lost
        creature.RemoveComponent(Part(creature, "solar-skin")!);

        ThrumbroodProcessor.Step(s.System, s.Day(1));

        Assert.That(creature.IsValid, Is.False);
    }

    [Test]
    public void ACreatureWithAStoreButNoSolar_Lives()
    {
        var s = Build(settings: new ThrumbroodSettings { KillLostOrganShare = 1.0 });
        var creature = s.Creature(4);
        creature.RemoveComponent(Part(creature, "solar-skin")!);

        ThrumbroodProcessor.Step(s.System, s.Day(1));

        Assert.That(creature.IsValid, Is.True);
        Assert.That(Organ(creature, "solar-skin").Lost, Is.True);
    }

    [Test]
    public void TheOrgans_AreChitinAndTissue_ToTheDamageEngine()
    {
        var s = Build();
        var creature = s.Creature(4);
        var mandibles = Part(creature, "mandibles")!.Design;
        Assert.That(mandibles.ResourceCosts[s.Settings.ChitinId], Is.EqualTo((long)Math.Round(mandibles.MassPerUnit * 0.9)).Within(1));
        Assert.That(mandibles.ResourceCosts.Values.Sum(), Is.EqualTo(mandibles.MassPerUnit));

        var scene = ShipSceneBuilder.Build(creature);
        var blocks = scene.Slices.SelectMany(sl => sl.Blocks).ToList();
        var mandibleKeys = blocks.Where(b => b.SlotId == Part(creature, "mandibles")!.SlotId).Select(b => b.MaterialKey).ToList();
        Assert.That(mandibleKeys, Does.Contain("thrumbrood-chitin"), string.Join(", ", mandibleKeys));
        var organSlots = Db(creature).Organs.Select(o => Part(creature, o.Id)!.SlotId).ToHashSet();
        var steel = blocks.Where(b => organSlots.Contains(b.SlotId) && b.MaterialKey.Contains("stainless")).Select(b => b.SlotId).ToList();
        Assert.That(steel, Is.Empty, "no organ is the stainless-steel default");
    }

    [Test]
    public void ASliceTwoSave_StillGetsItsOrgansInstalled()
    {
        var s = Build();
        var creature = s.Creature(3);
        foreach (var organ in Db(creature).Organs)
        {
            creature.RemoveComponent(Part(creature, organ.Id)!);
            organ.ComponentId = ""; // never installed, as a slice-1 save
        }

        ThrumbroodProcessor.Step(s.System, s.Day(1));

        Assert.That(creature.IsValid, Is.True);
        Assert.That(Db(creature).Organs.All(o => !o.Lost), Is.True, "an organ with no component id is installed, not lost");
        Assert.That(Db(creature).Organs.All(o => Part(creature, o.Id) != null), Is.True);
    }
}
