using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;
using ShapeMaterial = Pulsar4X.Ships.Shapes.MaterialProfile;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// Pulsar's PartMat data is the one source of material physics (docs/plans/material-data-tidy.md): the new fields reach the
/// profiles, blends mix them by the documented rules, and stainless steel from the data is the default material.
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class MaterialDataTests
{
    static ModDataStore Basemod()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        return store;
    }

    [Test]
    public void BasemodPartMats_GiveTheirPhysics_ToTheProfiles()
    {
        var store = Basemod();
        foreach (var (id, blueprint) in store.ParticleMaterials)
        {
            Assert.That(blueprint.Source, Is.Not.Empty, id + " has no source note");
            Assert.That(blueprint.Density, Is.GreaterThan(0), id);
        }

        var table = new MaterialTable(store);
        var steel = DamageMaterials.FromShape(table.ProfileOf("stainless-steel"));
        Assert.That(steel.TensileStrengthPa, Is.EqualTo(505e6));
        Assert.That(steel.HardnessBrinell, Is.EqualTo(201), "the data's own hardness, not UTS / 3.45 MPa");
        Assert.That(steel.YoungsModulusPa, Is.EqualTo(193e9));
        Assert.That(steel.FractureStrain, Is.EqualTo(0.40));
        Assert.That(steel.BoilingPointK, Is.EqualTo(3134));
        Assert.That(steel.HugoniotC0Ms, Is.EqualTo(4570));
        Assert.That(steel.HugoniotS, Is.EqualTo(1.49));
        Assert.That(steel.HeatOfCombustionJKg, Is.Null, "steel does not burn");

        var ceramic = DamageMaterials.FromShape(table.PartMatProfile("ceramic"));
        Assert.That(ceramic.HardnessBrinell, Is.EqualTo(1400));
        Assert.That(ceramic.CompressiveStrengthPa, Is.EqualTo(2500e6));

        var kerosene = DamageMaterials.FromShape(table.PartMatProfile("kerosene"));
        Assert.That(kerosene.HeatOfCombustionJKg, Is.EqualTo(43.2e6));
        Assert.That(kerosene.IgnitionTemperatureK, Is.EqualTo(483));
        Assert.That(kerosene.StoichO2PerKg, Is.EqualTo(3.41));
        Assert.That(DamageMaterials.FromShape(table.PartMatProfile("lox")).IsOxidiser, Is.True);

        // Iron gives no hardness: UTS / 3.45 MPa.
        var iron = DamageMaterials.FromShape(table.ProfileOf("iron"));
        Assert.That(iron.HardnessBrinell, Is.EqualTo(350e6 / 3.45e6).Within(1e-9));
        Assert.That(iron.HugoniotC0Ms, Is.Null, "not in the data: left for the engine to derive");
    }

    [Test]
    public void ABlueprintWithoutTheNewFields_LeavesThemNull_AndDerivesHardness()
    {
        var bp = new ParticleMaterialBlueprint { UniqueID = "x", Density = 5000, MeltingPoint = 1500, YieldStrength = 300e6f, TensileStrength = 690 };
        var p = ShapeMaterial.FromBlueprint("x", bp);
        Assert.That(p.HardnessBrinell, Is.EqualTo(690e6 / 3.45e6).Within(1e-9));
        Assert.That(p.YoungsModulus, Is.Null);
        Assert.That(p.BoilingPoint, Is.Null);
        Assert.That(p.HeatOfCombustion, Is.Null);
        Assert.That(p.Oxidiser, Is.False);
        var fluid = ShapeMaterial.FromBlueprint("f", new ParticleMaterialBlueprint { UniqueID = "f", Density = 800 });
        Assert.That(fluid.HardnessBrinell, Is.Null, "no strength, no hardness");
    }

    [Test]
    public void Blends_MixTheNewFields_ByTheirRules()
    {
        // Equal masses; densities 1000 and 3000, so volume shares 0.75 and 0.25.
        var a = new ShapeMaterial("a", 1000, 1000, 1, 400, 10e6, 20e6)
        {
            HardnessBrinell = 10, YoungsModulus = 2e9, FractureStrain = 0.5, BoilingPoint = 600, LatentHeatFusion = 100e3,
            LatentHeatVaporisation = 1e6, MolarMass = 0.030, HeatOfCombustion = 40e6, IgnitionTemperature = 500, StoichO2PerKg = 3,
        };
        var b = new ShapeMaterial("b", 3000, 500, 1, 2000, 300e6, 400e6)
        {
            HardnessBrinell = 1000, YoungsModulus = 400e9, FractureStrain = 0.001, BoilingPoint = 3000, LatentHeatFusion = 1e6,
            LatentHeatVaporisation = 5e6, MolarMass = 0.100,
        };
        var profiles = new Dictionary<string, ShapeMaterial> { ["a"] = a, ["b"] = b };
        var blend = CompositeMaterialBuilder.Blend(new Dictionary<string, double> { ["a"] = 1, ["b"] = 1 }, id => profiles[id]);

        Assert.That(blend.HardnessBrinell, Is.EqualTo(0.75 * 10 + 0.25 * 1000).Within(1e-9), "by volume");
        Assert.That(blend.YoungsModulus, Is.EqualTo(0.75 * 2e9 + 0.25 * 400e9).Within(1));
        Assert.That(blend.FractureStrain, Is.EqualTo(0.75 * 0.5 + 0.25 * 0.001).Within(1e-12));
        Assert.That(blend.BoilingPoint, Is.EqualTo(600), "the lowest");
        Assert.That(blend.LatentHeatFusion, Is.EqualTo(0.5 * 100e3 + 0.5 * 1e6).Within(1e-6), "by mass");
        Assert.That(blend.LatentHeatVaporisation, Is.EqualTo(3e6).Within(1e-6));
        Assert.That(blend.MolarMass, Is.EqualTo(1 / (0.5 / 0.030 + 0.5 / 0.100)).Within(1e-12), "moles add up");
        Assert.That(blend.HeatOfCombustion, Is.EqualTo(20e6).Within(1e-6), "the part that does not burn counts 0");
        Assert.That(blend.IgnitionTemperature, Is.EqualTo(500));
        Assert.That(blend.StoichO2PerKg, Is.EqualTo(1.5).Within(1e-12));
        Assert.That(blend.SoundSpeed, Is.Null, "neither part gives it");
        Assert.That(blend.Emissivity, Is.Null);

        var noBoil = b with { BoilingPoint = null };
        profiles["b"] = noBoil;
        var partial = CompositeMaterialBuilder.Blend(new Dictionary<string, double> { ["a"] = 1, ["b"] = 1 }, id => profiles[id]);
        Assert.That(partial.BoilingPoint, Is.Null, "a part without it leaves the blend without it");
    }

    [TestCase("methalox", "methane", 1.0, 3.333, false)]
    [TestCase("hydrolox", "lh2", 2.7, 1.0, true)]
    [TestCase("rp-1", "kerosene", 0.52, 1.0, true)]
    public void ABipropellant_HasItsMixAsData_MatchingItsDescription(string id, string fuel, double fuelPart, double loxPart, bool byVolume)
    {
        var store = Basemod();
        var material = store.ProcessedMaterials[id];
        Assert.That(material.Composition, Is.Not.Null.And.Count.EqualTo(2), id);
        Assert.That(material.Composition.Values.Sum(), Is.EqualTo(1).Within(1e-9), "mass fractions");
        Assert.That(material.PartMatUniqueID, Is.Null.Or.Empty, "a mix has no single PartMat");
        var fuelMat = store.ParticleMaterials[fuel];
        var lox = store.ParticleMaterials["lox"];
        Assert.That(lox.Oxidiser, Is.True);
        Assert.That(fuelMat.Oxidiser, Is.False);
        Assert.That(fuelMat.HeatOfCombustion, Is.GreaterThan(0));
        // The description's ratio, by volume through the liquid densities where it is given by volume.
        double fuelMass = byVolume ? fuelPart * fuelMat.LiquidDensity : fuelPart;
        double loxMass = byVolume ? loxPart * lox.LiquidDensity : loxPart;
        Assert.That(material.Composition[fuel], Is.EqualTo(fuelMass / (fuelMass + loxMass)).Within(5e-5), id);
        Assert.That(material.Composition["lox"], Is.EqualTo(loxMass / (fuelMass + loxMass)).Within(5e-5), id);
    }

    [Test]
    public void LoxWithAPartThatDoesNotBurn_IsStillAnOxidiser()
    {
        var store = Basemod();
        var table = new MaterialTable(store);
        var lox = table.PartMatProfile("lox");
        var steel = table.PartMatProfile("stainless-steel");
        var wet = CompositeMaterialBuilder.Blend(new Dictionary<string, double> { ["lox"] = 3, ["stainless-steel"] = 1 }, id => id == "lox" ? lox : steel);
        Assert.That(wet.Oxidiser, Is.True, "the dominant part's");
        Assert.That(DamageMaterials.FromShape(wet).SelfOxidisedFraction, Is.Null, "Pulsar no longer sets it");

        // The oxygen share is the data's (lox is all oxidiser), blended by mass; a material without it leaves it unset.
        Assert.That(DamageMaterials.FromShape(lox).OxidiserFraction, Is.EqualTo(1));
        Assert.That(DamageMaterials.FromShape(wet).OxidiserFraction, Is.EqualTo(0.75).Within(1e-12));
        Assert.That(DamageMaterials.FromShape(steel).OxidiserFraction, Is.Null);
    }

    [Test]
    public void Metals_BurnToTheirOxides()
    {
        var store = Basemod();
        var table = new MaterialTable(store);
        var expected = new Dictionary<string, (string Product, double Heat, double O2)>
        {
            ["aluminum"] = ("ceramic", 31.05e6, 0.8895),
            ["titanium"] = ("titania", 19.72e6, 0.6685),
            ["lithium"] = ("lithium-oxide", 43.08e6, 1.1526),
            ["magnesium"] = ("magnesia", 24.75e6, 0.6583),
        };
        foreach (var (id, (product, heat, o2)) in expected)
        {
            var metal = DamageMaterials.FromShape(table.PartMatProfile(id));
            Assert.That(metal.CombustionProductKey, Is.EqualTo(product), id);
            Assert.That(store.ParticleMaterials.ContainsKey(product), id + "'s oxide is a PartMat");
            Assert.That(metal.HeatOfCombustionJKg, Is.EqualTo(heat), id);
            Assert.That(metal.StoichO2PerKg, Is.EqualTo(o2), id);
            Assert.That(metal.IgnitionTemperatureK, Is.GreaterThan(0), id);
        }

        // A blend takes the product of the part that brings the most heat.
        var al = table.PartMatProfile("aluminum");
        var plastic = table.PartMatProfile("hdpe");
        var mostlyAl = CompositeMaterialBuilder.Blend(new Dictionary<string, double> { ["aluminum"] = 9, ["hdpe"] = 1 }, id => id == "aluminum" ? al : plastic);
        Assert.That(mostlyAl.CombustionProduct, Is.EqualTo("ceramic"));
        var mostlyPlastic = CompositeMaterialBuilder.Blend(new Dictionary<string, double> { ["aluminum"] = 1, ["hdpe"] = 1 }, id => id == "aluminum" ? al : plastic);
        Assert.That(mostlyPlastic.CombustionProduct, Is.Null, "plastic brings more heat: the hydrocarbon rule");
    }

    [Test]
    public void Contents_UseTheirPartMat_OrLooseGoodsAtTheCargosDensity()
    {
        var store = Basemod();
        var table = new MaterialTable(store);
        var xenon = table.ContentsProfileOf("xenon-propellant", 1);
        Assert.That(xenon.Key, Is.EqualTo("xenon-propellant"));
        Assert.That(xenon.Density, Is.EqualTo(2000), "the compressed-xenon PartMat's density");
        Assert.That(xenon.BoilingPoint, Is.EqualTo(165.05).Within(1e-9), "xenon's");
        Assert.That(xenon.LatentHeatVaporisation, Is.GreaterThan(0));

        var crates = table.ContentsProfileOf("no-such-good", 650);
        Assert.That(crates.Key, Is.EqualTo("contents:no-such-good"));
        Assert.That(crates.Density, Is.EqualTo(650));
        Assert.That(crates.YieldStrength, Is.EqualTo(0), "loose goods have no strength");
        Assert.That(crates.BoilingPoint, Is.EqualTo(2900), "the loose-goods PartMat");
    }

    [Test]
    public void StainlessSteelFromTheData_IsTheDefaultMaterial()
    {
        var store = Basemod();
        var table = new MaterialTable(store);
        var stainless = DamageMaterials.FromShape(table.PartMatProfile(MaterialKeys.DefaultMaterialId));

        var unknown = new ArmorBlueprint { UniqueID = "mystery-armor", ResourceID = "unobtainium", Density = 6000 };
        var armor = DamageMaterials.ForArmor(unknown, table);
        Assert.That(armor.Key, Is.EqualTo("armor:unobtainium"));
        Assert.That(armor.DensityKgM3, Is.EqualTo(6000), "the armour's own density");
        Assert.That(armor.TensileStrengthPa, Is.EqualTo(stainless.TensileStrengthPa));
        Assert.That(armor.HardnessBrinell, Is.EqualTo(stainless.HardnessBrinell));
        Assert.That(armor.YoungsModulusPa, Is.EqualTo(stainless.YoungsModulusPa));

        var game = new Pulsar4X.Engine.Game(new Pulsar4X.Engine.NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        Pulsar4X.Damage.Abstractions.MaterialProfile component;
        using (game.EnterScope())
            component = DamageMaterials.ForComponent(new ComponentDesign { UniqueID = "widget", Density = 1234 }, table);
        Assert.That(component.Key, Is.EqualTo("component:widget"));
        Assert.That(component.DensityKgM3, Is.EqualTo(1234));
        Assert.That(component with { Key = stainless.Key, DensityKgM3 = stainless.DensityKgM3 }, Is.EqualTo(stainless),
            "everything but key and density is stainless steel's");

        var library = DamageMaterials.Library(store);
        Assert.That(library.Select(m => m.Key), Is.Ordered.Using((IComparer<string>)System.StringComparer.Ordinal));
        Assert.That(library.Select(m => m.Key), Is.SupersetOf(new[] { "stainless-steel", "lox", "nitrogen", "water", "carbon-dioxide", "graphite" }));
        Assert.That(library.Single(m => m.Key == MaterialKeys.DefaultMaterialId), Is.EqualTo(stainless));
    }

    /// <summary>
    /// One source of truth (all-in-3d phase E): each basemod armour's 3D material is its resource's PartMat, density and all;
    /// armor.json gives no density of its own. (The resources' bulk densities, which the game charges armour mass by, still
    /// differ for plastic and titanium: an open question for Jon.)
    /// </summary>
    [Test]
    public void EveryArmour_IsItsPartMat_InDensityToo_AndItsMassIsChargedAtIt()
    {
        var store = Basemod();
        var table = new MaterialTable(store);
        Assert.That(store.Armor, Is.Not.Empty);
        foreach (var armor in store.Armor.Values)
        {
            var partMat = !string.IsNullOrEmpty(armor.PartMatUniqueID) ? armor.PartMatUniqueID : MaterialTable.PartMatIdOf(store, armor.ResourceID);
            Assert.That(partMat, Is.Not.Null, armor.UniqueID);
            Assert.That(DamageMaterials.ForArmor(armor, table).DensityKgM3, Is.EqualTo(store.ParticleMaterials[partMat!].Density), armor.UniqueID);
        }
    }

    /// <summary>Designer-3d item 2: both plastics are armour, Delrin (1410) and HDPE (950), each its own 3D material, and the armour
    /// mass is charged at that density; both start unlocked in the Warp Tech start.</summary>
    [Test]
    public void DelrinAndHdpe_AreBothArmour_AtTheirOwnDensities()
    {
        var store = Basemod();
        var table = new MaterialTable(store);
        var delrin = DamageMaterials.ForArmor(store.Armor["plastic-armor"], table);
        var hdpe = DamageMaterials.ForArmor(store.Armor["hdpe-armor"], table);
        Assert.That(delrin.DensityKgM3, Is.EqualTo(1410));
        Assert.That(hdpe.DensityKgM3, Is.EqualTo(950));
        Assert.That(hdpe.Key, Is.Not.EqualTo(delrin.Key), "two materials, two keys in the scene's library");
        Assert.That(store.Armor["hdpe-armor"].PartMatUniqueID, Is.EqualTo("hdpe"), "HDPE is a material of its own, not named after the plastic (Delrin) resource");
        Assert.That(store.ParticleMaterials.ContainsKey("plastic"), Is.False);
        Assert.That(hdpe.YieldStrengthPa, Is.LessThan(delrin.YieldStrengthPa));
        Assert.That(store.Armor["plastic-armor"].Name, Does.Contain("Delrin"));
        Assert.That(store.Armor["hdpe-armor"].Name, Does.Contain("HDPE"));
        Assert.That(store.Armor["hdpe-armor"].ResourceID, Is.EqualTo("plastic"), "made from the plastic resource");

        var cargo = new Pulsar4X.Storage.CargoDefinitionsLibrary(store.Minerals.Values.ToList(), store.ProcessedMaterials.Values.ToList(), new List<Pulsar4X.Storage.ICargoable>());
        Assert.That(Pulsar4X.Ships.ShipDesign.ArmorDensity(store.Armor["plastic-armor"], cargo, store), Is.EqualTo(1410));
        Assert.That(Pulsar4X.Ships.ShipDesign.ArmorDensity(store.Armor["hdpe-armor"], cargo, store), Is.EqualTo(950));
        Assert.That(Pulsar4X.Ships.ShipDesign.ArmorDensity(store.Armor["hdpe-armor"], cargo, null), Is.EqualTo(940).Within(0.5), "no mod data: the resource's bulk density");

        string colonies = System.IO.File.ReadAllText("Data/scenarios/warp-tech-start/colonies.json");
        Assert.That(colonies, Does.Contain("\"hdpe-armor\""), "unlocked from the start, beside the Delrin armour");
    }

    [Test]
    public void ArmourComesFromItsResourcesPartMat_DensityAndAll_WithTheArmoursSurface()
    {
        var store = Basemod();
        var table = new MaterialTable(store);
        var plastic = DamageMaterials.ForArmor(store.Armor["plastic-armor"], table);
        var delrin = DamageMaterials.FromShape(table.ProfileOf("plastic"));
        Assert.That(plastic.Key, Is.EqualTo("armor:plastic"));
        Assert.That(plastic.DensityKgM3, Is.EqualTo(delrin.DensityKgM3), "the Delrin PartMat's density, not armor.json's");
        Assert.That(plastic.Reflectivity, Is.EqualTo(0.05).Within(1e-6), "armor.json's surface");
        Assert.That(plastic.YieldStrengthPa, Is.EqualTo(delrin.YieldStrengthPa), "the Delrin PartMat");
        Assert.That(plastic.MeltingPointK, Is.EqualTo(delrin.MeltingPointK));
    }
}
