using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.Storage;

/// <summary>Overlap audit L1: a fuel's density is its PartMat's, for cargo as for the damage scenes (<see cref="FuelVolumes"/>).</summary>
[TestFixture]
public class FuelVolumeTests
{
    static readonly string[] Fuels = { "rp-1", "methalox", "hydrolox", "ntp", "fissile-fuels", "xenon-propellant", "argon-propellant" };

    static ModDataStore Basemod()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        return store;
    }

    static double Density(ICargoable good) => good.MassPerUnit / good.VolumePerUnit;

    [Test]
    [Category("FastCheck")]
    public void EveryFuelsCargoDensity_IsItsPartMatsDensity()
    {
        var store = Basemod();
        var fuels = store.ProcessedMaterials.Values.Where(m => m.CargoTypeID == CoreIds.FuelStorage).ToList();
        Assert.That(fuels.Select(f => f.UniqueID), Is.EquivalentTo(Fuels), "a new fuel needs a PartMat or a Composition");
        foreach (var fuel in fuels)
        {
            // A tonne of the fuel, each part in its own room.
            var parts = fuel.Composition ?? new Dictionary<string, double> { [fuel.PartMatUniqueID] = 1 };
            double roomM3 = parts.Sum(p => 1000 * p.Value / parts.Values.Sum() / store.ParticleMaterials[p.Key].Density);
            Assert.That(Density(fuel), Is.EqualTo(1000 / roomM3).Within(1e-6).Percent, fuel.UniqueID);
        }
    }

    [TestCase("rp-1", 1027.77)]
    [TestCase("methalox", 819.48)]
    [TestCase("hydrolox", 360.05)]
    [TestCase("ntp", 70.85)]
    [TestCase("fissile-fuels", 10970)]
    [TestCase("xenon-propellant", 2000)]
    [TestCase("argon-propellant", 1395)]
    [Category("FastCheck")]
    public void FuelDensities_AreTheExpectedOnes(string id, double kgPerM3)
        => Assert.That(Density(Basemod().ProcessedMaterials[id]), Is.EqualTo(kgPerM3).Within(0.01));

    [Test]
    [Category("FastCheck")]
    public void NoFuel_HasAVolumeOfItsOwnInTheData()
    {
        foreach (var entry in JArray.Parse(System.IO.File.ReadAllText("Data/basemod/TemplateFiles/materials.json")))
            if ((string?)entry["Payload"]!["CargoTypeID"] == CoreIds.FuelStorage)
                Assert.That(entry["Payload"]!["VolumePerUnit"], Is.Null, (string?)entry["Payload"]!["UniqueID"]);
    }

    [Test]
    public void AChangedPartMat_ChangesTheFuel_AndAFuelWithNoneKeepsItsVolume()
    {
        var store = Basemod();
        store.ProcessedMaterials["modded"] = new ProcessedMaterial { UniqueID = "modded", CargoTypeID = CoreIds.FuelStorage, MassPerUnit = 2, VolumePerUnit = 0.5, PartMatUniqueID = "later" };
        FuelVolumes.Derive(store);
        Assert.That(store.ProcessedMaterials["modded"].VolumePerUnit, Is.EqualTo(0.5), "its PartMat is in a mod that is not loaded yet");

        store.ParticleMaterials["later"] = new ParticleMaterialBlueprint { UniqueID = "later", Density = 500 };
        store.ParticleMaterials["argon"].Density = 1000;
        FuelVolumes.Derive(store);
        Assert.That(store.ProcessedMaterials["modded"].VolumePerUnit, Is.EqualTo(2 / 500.0).Within(1e-12), "a unit is 2 kg");
        Assert.That(Density(store.ProcessedMaterials["argon-propellant"]), Is.EqualTo(1000).Within(1e-9));
    }
}
