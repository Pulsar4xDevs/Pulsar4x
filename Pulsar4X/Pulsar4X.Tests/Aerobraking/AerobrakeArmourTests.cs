using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Aerobraking;

/// <summary>Armour as a heat shield: service temperatures, the peak heat flux each skin stands, the war armours and their techs.</summary>
[TestFixture]
public class AerobrakeArmourTests
{
    ModDataStore _store = null!;

    [OneTimeSetUp]
    public void Load()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
    }

    double Limit(string armour, double mm) => AerobrakeHeatLimit.Of(_store.Armor[armour], mm, _store);

    [TestCase("stainless-steel-armor", 1100)]
    [TestCase("plastic-armor", 380)]
    [TestCase("hdpe-armor", 350)]
    [TestCase("aluminium-armor", 450)]
    [TestCase("titanium-armor", 750)]
    [TestCase("thrumbrood-chitin-armor", 420)]
    [TestCase("zero-g-armor", 800)]
    [TestCase("armour-steel-armor", 800)]
    [TestCase("carbon-fibre-armor", 420)]
    [TestCase("ceramic-armor", 1600)]
    public void EveryArmour_GivesItsServiceTemperature(string id, double kelvin)
    {
        var armour = _store.Armor[id];
        var mat = MaterialTable.PartMatOf(_store, armour)!;
        Assert.That(mat.ServiceTemperature, Is.EqualTo(kelvin), "set in the data, not the fallback");
        Assert.That(mat.YieldStrength, Is.GreaterThan(0), "a solid");
        Assert.That(DamageMaterials.ForArmor(armour, new MaterialTable(_store)).ServiceTemperatureK, Is.EqualTo(kelvin));
    }

    [Test]
    public void EveryBasemodArmour_IsCovered()
        => Assert.That(_store.Armor.Values.Where(a => !(MaterialTable.PartMatOf(_store, a)?.ServiceTemperature > 0)).Select(a => a.UniqueID), Is.Empty);

    [Test]
    public void WithoutAServiceTemperature_ItIsSixTenthsOfTheMeltingPoint()
    {
        var mat = new ParticleMaterialBlueprint { UniqueID = "x", Density = 5000, MeltingPoint = 1500, YieldStrength = 3e8f };
        Assert.That(MaterialProfile.FromBlueprint("x", mat).ServiceTemperature, Is.EqualTo(900).Within(1e-9));
        mat.ServiceTemperature = 700;
        Assert.That(MaterialProfile.FromBlueprint("x", mat).ServiceTemperature, Is.EqualTo(700));
    }

    [Test]
    public void TheHeatLimit_PutsPlasticAtTheBareHull_AndTheWarArmoursWellAbove()
    {
        foreach (var id in _store.Armor.Keys.OrderBy(k => k))
            TestContext.Out.WriteLine($"{id,-24} " + string.Join("  ", new[] { 1.0, 2, 3, 10, 20, 50 }.Select(mm => $"{mm} mm {Limit(id, mm) / 1000:0.0}k")));
        double bare = Limit(ShipSupports.DefaultMaterialId, AerobrakeHeatLimit.BareSkinMm);
        Assert.That(bare, Is.EqualTo(4100).Within(5).Percent, "the bare hull");
        Assert.That(Limit("plastic-armor", 1), Is.EqualTo(1900).Within(10).Percent);
        Assert.That(Limit("plastic-armor", 1), Is.LessThan(bare));
        Assert.That(Limit("plastic-armor", 50), Is.LessThan(1.5 * bare), "more plastic hardly helps: its face softens");
        // The proposal's Table 2, "alone".
        Assert.That(Limit("stainless-steel-armor", 1), Is.EqualTo(53000).Within(10).Percent);
        Assert.That(Limit("stainless-steel-armor", 10), Is.EqualTo(196000).Within(10).Percent);
        Assert.That(Limit("armour-steel-armor", 10), Is.EqualTo(107000).Within(10).Percent);
        Assert.That(Limit("ceramic-armor", 1), Is.EqualTo(224000).Within(10).Percent);
        Assert.That(Limit("carbon-fibre-armor", 10), Is.EqualTo(12000).Within(10).Percent);
        foreach (var war in new[] { "armour-steel-armor", "carbon-fibre-armor", "ceramic-armor", "zero-g-armor", "titanium-armor" })
            Assert.That(Limit(war, 10), Is.GreaterThan(2 * bare), war);
    }

    [Test]
    public void AThickerSkin_NeverStandsLess()
    {
        foreach (var id in _store.Armor.Keys)
        {
            double last = 0;
            foreach (double mm in new[] { 0.5, 1, 2, 5, 10, 25, 60 })
            {
                double limit = Limit(id, mm);
                Assert.That(limit, Is.GreaterThanOrEqualTo(last * 0.99), $"{id} {mm} mm");
                last = limit;
            }
        }
    }

    [Test]
    public void ADesignsLimit_IsItsArmours_OrTheBareHulls()
    {
        double Of(ArmorBlueprint? armour, float mm, string? support = null)
        {
            var design = (ShipDesign)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ShipDesign));
            design.Armor = (armour!, mm);
            design.SupportMaterialId = support;
            return AerobrakeHeatLimit.Of(design, _store);
        }
        double bare = Limit("aluminium-armor", 2);
        Assert.That(Of(null, 0), Is.EqualTo(bare));
        Assert.That(Of(_store.Armor["ceramic-armor"], 0), Is.EqualTo(bare), "0 mm is no armour");
        Assert.That(Of(null, 0, "titanium-armor"), Is.EqualTo(Limit("titanium-armor", 2)), "its own support material");
        Assert.That(Of(_store.Armor["ceramic-armor"], 5), Is.EqualTo(Limit("ceramic-armor", 5)), "the support behind it does not bind");
    }

    [TestCase("tech-armour-steel", "tech-industry-basics", 1000, "armour-steel-armor", "armour-steel")]
    [TestCase("tech-composite-armour", "tech-composite-materials", 2000, "carbon-fibre-armor", null)]
    [TestCase("tech-ceramic-armour", "tech-composite-armour", 4000, "ceramic-armor", "ceramic")]
    public void AWarArmour_IsLockedUntilItsTech(string tech, string parent, int cost, string armour, string? good)
    {
        var data = new FactionDataStore(_store);
        Assert.That(data.Armor.ContainsKey(armour), Is.False);
        Assert.That(data.LockedArmor.ContainsKey(armour), Is.True);
        Assert.That(_store.Techs[parent].Unlocks[1], Does.Contain(tech));
        Assert.That(_store.Techs[tech].Category, Is.EqualTo("tech-category-defensive-systems"));

        data.Unlock(parent);
        data.IncrementTechLevel(parent);
        Assert.That(data.Techs[tech].ResearchCost, Is.EqualTo(cost));
        Assert.That(data.Armor.ContainsKey(armour), Is.False, "researchable is not researched");
        data.IncrementTechLevel(tech);
        Assert.That(data.Armor.ContainsKey(armour), Is.True);
        Assert.That(data.LockedArmor.ContainsKey(armour), Is.False);
        if (good != null)
            Assert.That(data.CargoGoods.GetAny(good), Is.Not.Null, "and its material");
    }

    [TestCase("armour-steel")]
    [TestCase("ceramic")]
    public void ANewArmoursGood_HasItsMaterialsDensity_AndMakesNoMassFromNothing(string id)
    {
        var recipe = _store.ProcessedMaterials[id];
        Assert.That(1 / recipe.VolumePerUnit, Is.EqualTo(_store.ParticleMaterials[id].Density).Within(0.1).Percent);
        Assert.That(recipe.ResourceCosts.Values.Sum(), Is.GreaterThanOrEqualTo(recipe.OutputAmount));
    }

    [Test]
    public void AMissilesSkin_IsWeighedAndHeated_AsAShipsArmour()
    {
        var faction = new FactionDataStore(_store);
        foreach (var armour in _store.Armor.Values)
            Assert.That(MissileArmor.Density_kgm3(armour, faction, _store), Is.EqualTo(ShipDesign.ArmorDensity(armour, faction.CargoGoods, _store)), armour.UniqueID);
        Assert.That(MissileArmor.Density_kgm3(_store.Armor["plastic-armor"], faction, _store), Is.EqualTo(1410), "Delrin, not the cargo's bulk 940");
        Assert.That(MissileArmor.Density_kgm3(_store.Armor["hdpe-armor"], faction, _store), Is.EqualTo(950));
        Assert.That(MissileArmor.Density_kgm3(_store.Armor["plastic-armor"], faction, null), Is.EqualTo(940).Within(0.5), "no mod data: the cargo's");
    }

    [Test]
    public void CarbonFibre_TakesTheHeatOfItsResinToAblate()
    {
        var rock = EntryRock.FromPartMat("carbon-fibre", _store.ParticleMaterials["carbon-fibre"], 1, 0);
        Assert.That(rock.AblationHeatJPerKg, Is.EqualTo(1.9e6).Within(1), "1000 J/(kg K) to 700 K and 1.5 MJ/kg");
    }
}
