using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Thrumbrood;
using static Pulsar4X.Tests.Thrumbrood.ThrumbroodScene;

namespace Pulsar4X.Tests.Thrumbrood;

/// <summary>
/// Thrumbrood combat slice B (docs/plans/thrumbrood-combat-plan.md): each creature has its own body design, on no list, laid out
/// again only at growth steps (Jon's Q1, Q2); the carapace is chitin armour, and the damage engine uses the saved layout.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ThrumbroodSliceBTests
{
    static ShipDesign Body(Entity creature) => ThrumbroodBody.BodyOf(creature)!;

    static FactionInfoDB Info(ThrumbroodScene s) => s.Brood.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

    [Test]
    public void ABodyDesign_SurvivesSaveAndLoad_AndStaysOffEveryList()
    {
        var s = Build();
        var creature = s.Creature(6);
        string hash = ShipSceneBuilder.Build(creature).SceneHash;

        var loaded = GameSetup.LoadSaveJson(Game.Save(s.Game)).Game;
        Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(creature.Id, out var after), Is.True);
        var brood = loaded.Factions[s.Brood.Id];
        if (!brood.TryGetDataBlob<ThrumbroodFactionDB>(out var thrumbroodFactionDB)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        var body = thrumbroodFactionDB.Bodies[creature.Id];
        if (!after.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(shipInfoDB.Design, Is.SameAs(body), "the creature's design is the one in Bodies");
        if (!brood.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!brood.TryGetDataBlob<ThrumbroodFactionDB>(out var broodThrumbroodFactionDB)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        Assert.That(info.ShipDesigns.Keys, Is.EquivalentTo(new[] { broodThrumbroodFactionDB.LarvaDesignId }));
        Assert.That(info.IndustryDesigns.Values.OfType<ShipDesign>().Select(d => d.UniqueID),
            Is.EquivalentTo(new[] { (brood.TryGetDataBlob<ThrumbroodFactionDB>(out var thrumbroodFactionDB2) ? thrumbroodFactionDB2 : throw new KeyNotFoundException(nameof(ThrumbroodFactionDB))).LarvaDesignId }));
        Assert.That(ShipSceneBuilder.Build(after).SceneHash, Is.EqualTo(hash), "the loaded body lays out as before");

        int steps = Db(after).StepsTaken;
        ThrumbroodGrowth.Grow(after, 20_000);
        Assert.That(Db(after).StepsTaken, Is.GreaterThan(steps), "and still grows");
        if (!after.TryGetDataBlob<ShipInfoDB>(out var afterShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(afterShipInfoDB.Design, Is.SameAs(body), "in place");
    }

    [Test]
    public void TheDesignLists_AreUnchangedByThirtyCreatures()
    {
        var s = Build();
        var info = Info(s);
        var ships = info.ShipDesigns.Keys.ToList();
        var industry = info.IndustryDesigns.Keys.ToList();

        var creatures = Enumerable.Range(0, 30).Select(i => s.Creature(1 + i % 8)).ToList();

        Assert.That(info.ShipDesigns.Keys, Is.EquivalentTo(ships));
        Assert.That(info.IndustryDesigns.Keys, Is.EquivalentTo(industry));
        Assert.That(s.BroodDB.Bodies.Count, Is.EqualTo(30));
        Assert.That(creatures.Select(c => Body(c)).Distinct().Count(), Is.EqualTo(30), "one body each");
    }

    [Test]
    public void AHitOnACreature_UsesTheSavedLayout_NotAResolve()
    {
        var s = Build();
        var creature = s.Creature(7);
        var layout = ShipSceneBuilder.LayoutFor(Body(creature), creature.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB)), s.Game.StartingGameData);
        Assert.That(layout, Is.SameAs(Body(creature).Layout));
    }

    [Test]
    public void MealsBelowTheStep_DoNotResizeTheOrgans()
    {
        var s = Build();
        var creature = s.Creature(3);
        var db = Db(creature);
        int steps = db.StepsTaken;
        var parts = db.Organs.ToDictionary(o => o.Id, o => Part(creature, o.Id)!.Design.MassPerUnit);
        double area = ThrumbroodOrgans.SolarPanels(creature).Sum(p => p.Area_m2);

        ThrumbroodGrowth.Grow(creature, 0.10 * db.OrganMassAtLastStep_kg);

        Assert.That(db.StepsTaken, Is.EqualTo(steps));
        Assert.That(db.Organs.ToDictionary(o => o.Id, o => Part(creature, o.Id)!.Design.MassPerUnit), Is.EqualTo(parts));
        Assert.That(ThrumbroodOrgans.SolarPanels(creature).Sum(p => p.Area_m2), Is.EqualTo(area));
        Assert.That(Mass(creature), Is.EqualTo(Body(creature).SupportMassKg + db.OrganMass_kg).Within(1e-6), "the meal is in the mass");

        ThrumbroodGrowth.Grow(creature, 0.16 * db.OrganMassAtLastStep_kg); // 26 % in all

        Assert.That(db.Stage, Is.EqualTo(3), "no trigger: this is the growth rule");
        Assert.That(db.StepsTaken, Is.EqualTo(steps + 1));
        foreach (var organ in db.Organs)
            Assert.That(Part(creature, organ.Id)!.Design.MassPerUnit, Is.EqualTo((long)Math.Round(organ.Mass_kg)), organ.Id);
        Assert.That(ThrumbroodOrgans.SolarPanels(creature).Sum(p => p.Area_m2), Is.GreaterThan(area));
    }

    [Test]
    public void ATrigger_IsAStep()
    {
        var s = Build(settings: new ThrumbroodSettings { RelayoutGrowth_pct = 10_000 });
        var creature = s.Creature(3);
        var db = Db(creature);
        int steps = db.StepsTaken;

        ThrumbroodGrowth.Grow(creature, s.Settings.StageThresholds_kg[3] - db.GrowthMass_kg);

        Assert.That(db.Stage, Is.EqualTo(4));
        Assert.That(db.StepsTaken, Is.EqualTo(steps + 1));
        Assert.That(Body(creature).Components.Select(c => c.design), Does.Contain(Part(creature, "mandibles")!.Design));
    }

    [Test]
    public void LosingAnOrgan_IsAStep()
    {
        var s = Build();
        var creature = s.Creature(6);
        var db = Db(creature);
        int steps = db.StepsTaken;
        var smallest = db.Organs.Where(o => o.Id != ThrumbroodBody.Carapace).OrderBy(o => o.Mass_kg).First();
        var design = Part(creature, smallest.Id)!.Design;

        DamageResultApplier.Apply(creature, Destroying(creature, smallest.Id));

        Assert.That(creature.IsValid, Is.True);
        Assert.That(db.StepsTaken, Is.EqualTo(steps + 1));
        Assert.That(Body(creature).Components.Select(c => c.design), Does.Not.Contain(design));
        var layout = Body(creature).Layout!;
        foreach (var (slot, part) in (creature.TryGetDataBlob<ComponentInstancesDB>(out var creatureComponentInstancesDB) ? creatureComponentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).BySlot)
            Assert.That(layout.Find(slot)?.ComponentDesignId, Is.EqualTo(part.Design.UniqueID), "every part sits in its body slot");
    }

    [Test]
    public void AtStageFive_TheCarapace_IsArmour()
    {
        var s = Build();
        var creature = s.Creature(5);
        var body = Body(creature);

        Assert.That(body.Armor.type.UniqueID, Is.EqualTo("thrumbrood-chitin-armor"));
        Assert.That(body.Armor.thickness, Is.GreaterThan(0));
        Assert.That(Part(creature, ThrumbroodBody.Carapace), Is.Null, "no carapace component");
        Assert.That(body.Components.Select(c => c.design.Name), Has.None.Contains("carapace"));

        var plates = ShipSceneBuilder.Build(creature).Slices.SelectMany(sl => sl.Blocks).Where(b => b.Contents == BlockContents.Armor).ToList();
        Assert.That(plates, Is.Not.Empty);
        Assert.That(plates.Select(p => p.MaterialKey).Distinct(), Is.EqualTo(new[] { "armor:thrumbrood-chitin-armor" }));
        double carapace = Organ(creature, ThrumbroodBody.Carapace).Mass_kg;
        if (body.Armor.thickness > s.Settings.CarapaceThicknessFloor_mm && body.Armor.thickness < s.Settings.CarapaceThicknessCap_mm)
            Assert.That(plates.Sum(p => p.MassKg), Is.EqualTo(carapace).Within(carapace * 0.02), "the plates weigh what the carapace does");
    }

    [Test]
    public void NewPlates_StartAtTheOldAverageHealth()
    {
        var s = Build();
        var creature = s.Creature(6);
        var plates = ShipSceneBuilder.Build(creature).Slices.SelectMany(sl => sl.Blocks)
            .Where(b => b.Contents == BlockContents.Armor).Select(b => b.SlotId).Distinct().ToList();
        ShipArmor.SetArmorPlateHealth(creature, plates[0], 0.2f);
        ShipArmor.SetArmorPlateHealth(creature, plates[1], 0.4f);
        float mean = (0.2f + 0.4f + (plates.Count - 2)) / plates.Count;
        var outline = Body(creature).Layout!.ArmorOutlineM;

        ThrumbroodGrowth.Grow(creature, Db(creature).OrganMass_kg); // doubles it: a step, the body grows
        Assume.That(Body(creature).Layout!.ArmorOutlineM.Equals(outline), Is.False, "the outline changed");

        var after = ShipSceneBuilder.Build(creature).Slices.SelectMany(sl => sl.Blocks)
            .Where(b => b.Contents == BlockContents.Armor).Select(b => b.SlotId).Distinct().ToList();
        foreach (var plate in after)
            Assert.That(ShipArmor.GetArmorPlateHealth(creature, plate), Is.EqualTo(mean).Within(1e-4), plate);
    }

    [Test]
    public void TheMass_IsSupportsPlusLivingOrgans()
    {
        var s = Build();
        var creature = s.Creature(8);
        Assert.That(Body(creature).SupportMassKg, Is.GreaterThan(0));
        Assert.That(Mass(creature), Is.EqualTo(Body(creature).SupportMassKg + Db(creature).OrganMass_kg).Within(1e-6));

        var smallest = Db(creature).Organs.Where(o => o.Id != ThrumbroodBody.Carapace).OrderBy(o => o.Mass_kg).First();
        DamageResultApplier.Apply(creature, Destroying(creature, smallest.Id));
        Assert.That(Mass(creature), Is.EqualTo(Body(creature).SupportMassKg + Db(creature).OrganMass_kg).Within(1e-6));
    }

    [Test]
    public void ADeadCreature_LeavesNoBodyInTheFactionList()
    {
        var s = Build(settings: new ThrumbroodSettings { KillLostOrganShare = 1.0 });
        var shot = s.Creature(4);
        var starved = s.Creature(2);
        Assert.That(s.BroodDB.Bodies.Keys, Is.EquivalentTo(new[] { shot.Id, starved.Id }));

        DamageResultApplier.Apply(shot, Destroying(shot, Db(shot).Organs.Select(o => o.Id).ToArray()));
        starved.RemoveComponent(Part(starved, "solar-skin")!);
        ThrumbroodProcessor.Step(s.System, s.Day(1));

        Assert.That(shot.IsValid, Is.False);
        Assert.That(starved.IsValid, Is.False);
        Assert.That(s.BroodDB.Bodies, Is.Empty);
    }
}
