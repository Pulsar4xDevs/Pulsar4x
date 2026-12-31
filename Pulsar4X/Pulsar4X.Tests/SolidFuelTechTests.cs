using Pulsar4X.Api;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;
using Pulsar4X.Movement;

namespace Pulsar4X.Tests;

/// <summary>
/// Solid Fuel improves the space Missile SRB (less fuel burn and higher exhaust velocity for the same thrust)
/// and extends the range of ground rockets and missiles without changing their weight.
/// </summary>
[TestFixture]
public class SolidFuelTechTests
{
    const string Tech = "tech-solid-fuel";

    ModDataStore _store = null!;
    Game _game = null!;
    Entity _faction = null!;
    int _designs;

    FactionDataStore Data => _faction.Blob<FactionInfoDB>().Data;

    [SetUp]
    public void SetUp()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        _faction = FactionFactory.CreateBasicFaction(_game, "SolidFuel", "SF", 0);
        _faction.FactionOwnerID = _faction.Id;
        foreach (var good in Data.LockedCargoGoods.GetAll().Values)
            Data.Unlock(good.UniqueID);
        Data.Unlock(Tech);
    }

    ComponentDesign Srb(double mass = 5)
    {
        Data.Unlock("missile-srb");
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "srb-test-" + (++_designs),
            Name = "SRB",
            TemplateId = "missile-srb",
            Properties = new List<ComponentDesignBlueprint.Property> { new() { Key = "Engine Mass", Value = new JValue(mass) } },
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    [Test]
    public void MissileSrb_ImprovesWithSolidFuel_KeepingThrustConstant()
    {
        var before = Srb();
        for (int level = 0; level < 10; level++)
            Data.IncrementTechLevel(Tech);
        var after = Srb();

        var old = before.GetAttribute<NewtonionThrustAtb>();
        var tuned = after.GetAttribute<NewtonionThrustAtb>();
        double oldThrust = old.ExhaustVelocity * old.FuelBurnRate;
        double newThrust = tuned.ExhaustVelocity * tuned.FuelBurnRate;

        Assert.That(old.ExhaustVelocity, Is.EqualTo(4000).Within(1e-6), "level 0 is unchanged");
        Assert.That(newThrust, Is.EqualTo(oldThrust).Within(oldThrust * 1e-9), "thrust stays constant");
        Assert.That(tuned.FuelBurnRate, Is.EqualTo(old.FuelBurnRate * 0.8).Within(1e-9), "level 10 burns 20% less");
        Assert.That(tuned.ExhaustVelocity, Is.EqualTo(5000).Within(1e-6), "level 10 exhaust velocity rises to match");
    }

    [TestCase("guided-missile-launcher", "RangeM")]
    [TestCase("rocket-pod", "RangeM")]
    [TestCase("air-to-ground-missile-rack", "RangeM")]
    [TestCase("air-to-air-missile-rack", "AirToAirRangeM")]
    [TestCase("surface-to-air-launcher", "AirRangeM")]
    public void StockGroundRocketsAndMissiles_GainRangeFromSolidFuel_WithoutChangingWeight(string id, string field)
    {
        var part = _store.GroundComponents[id];
        Assert.That(part.Techs.Any(t => t.Tech == Tech), Is.True, id);

        var at0 = part.With(new Dictionary<string, int> { [Tech] = 0 });
        var at5 = part.With(new Dictionary<string, int> { [Tech] = 5 });
        var at10 = part.With(new Dictionary<string, int> { [Tech] = 10 });

        double Range(GroundComponentBlueprint p) => field switch
        {
            "AirToAirRangeM" => p.AirToAirRangeM,
            "AirRangeM" => p.AirRangeM,
            _ => p.RangeM,
        };

        Assert.That(Range(at5), Is.EqualTo(Range(at0) * 1.15).Within(1e-6));
        Assert.That(Range(at10), Is.EqualTo(Range(at0) * 1.30).Within(1e-6));
        Assert.That(at10.MassKg, Is.EqualTo(part.MassKg), "weight is unchanged");
        Assert.That(GroundTech.Told(part, new Dictionary<string, int> { [Tech] = 1 }, _store).Any(v => v.Name.StartsWith("Solid Fuel")), Is.True);
    }

    [TestCase("guided-missile")]
    [TestCase("air-to-ground-missile")]
    [TestCase("anti-air-missile")]
    [TestCase("rocket-pod")]
    public void CustomGroundRocketAndMissileTemplates_InheritSolidFuelScaling(string templateId)
    {
        var template = _store.GroundKitTemplates[templateId];
        var kit = GroundKitDesigner.Make(template, new GroundKitSpec("Custom " + templateId, templateId, new Dictionary<string, double>()), "custom-" + templateId, _faction.Id);
        Assert.That(kit.Part.Techs.Any(t => t.Tech == Tech), Is.True, templateId);

        var at0 = kit.Part.With(null);
        var at10 = kit.Part.With(new Dictionary<string, int> { [Tech] = 10 });
        double r0 = at0.RangeM + at0.AirRangeM + at0.AirToAirRangeM;
        double r10 = at10.RangeM + at10.AirRangeM + at10.AirToAirRangeM;
        Assert.That(r10, Is.EqualTo(r0 * 1.30).Within(1e-6));
        Assert.That(at10.MassKg, Is.EqualTo(at0.MassKg));
    }
}
