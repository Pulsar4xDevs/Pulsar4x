using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Movement;

namespace Pulsar4X.Tests;

/// <summary>
/// Rocket Engine Fuel Consumption is an efficiency gain: the same thrust from less fuel, so a higher exhaust velocity
/// (F = m_dot * v_e), for the Conventional Engine, the SRB and the Missile Liquid Engine.
/// </summary>
[TestFixture]
public class FuelConsumptionTechTests
{
    const string Tech = "tech-conventional-engine-fuel-consumption";

    Entity _faction = null!;
    int _designs;

    FactionDataStore Data => _faction.GetDataBlob<FactionInfoDB>().Data;

    [SetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _faction = FactionFactory.CreateBasicFaction(game, "Engines", "ENG", 0);
        _faction.FactionOwnerID = _faction.Id;
        foreach (var good in Data.LockedCargoGoods.GetAll().Values)
            Data.Unlock(good.UniqueID);
        Data.Unlock(Tech);
    }

    ComponentDesign Engine(string templateId, string massProperty, double mass)
    {
        Data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "engine-test-" + (++_designs),
            Name = "Engine",
            TemplateId = templateId,
            Properties = new List<ComponentDesignBlueprint.Property> { new() { Key = massProperty, Value = new JValue(mass) } },
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    [TestCase("conventional-engine", "Mass", 470, 3510)]
    [TestCase("missile-srb", "Engine Mass", 5, 4000)]
    [TestCase("missile-liquid-engine", "Engine Mass", 5, 4800)]
    public void MoreLevels_KeepTheThrust_AndGetMoreOfItFromEachKgOfFuel(string templateId, string massProperty, double mass, double exhaustVelocity)
    {
        var before = Engine(templateId, massProperty, mass);
        for (int level = 0; level < 20; level++)
            Data.IncrementTechLevel(Tech);
        var after = Engine(templateId, massProperty, mass);

        var old = before.GetAttribute<NewtonionThrustAtb>();
        var tuned = after.GetAttribute<NewtonionThrustAtb>();
        double oldThrust = old.ExhaustVelocity * old.FuelBurnRate;
        double newThrust = tuned.ExhaustVelocity * tuned.FuelBurnRate;
        TestContext.Out.WriteLine($"{templateId}: thrust {oldThrust:0} -> {newThrust:0} N, burn {old.FuelBurnRate:0.###} -> {tuned.FuelBurnRate:0.###} kg/s, "
            + $"exhaust {old.ExhaustVelocity:0.#} -> {tuned.ExhaustVelocity:0.#} m/s");

        Assert.That(old.ExhaustVelocity, Is.EqualTo(exhaustVelocity).Within(1e-6), "level 0 is unchanged");
        Assert.That(newThrust, Is.EqualTo(oldThrust).Within(oldThrust * 1e-9), "the thrust stays");
        Assert.That(tuned.FuelBurnRate, Is.EqualTo(old.FuelBurnRate * 0.8).Within(1e-9), "level 20 burns a fifth less");
        Assert.That(newThrust / tuned.FuelBurnRate, Is.EqualTo(oldThrust / old.FuelBurnRate / 0.8).Within(1e-6), "thrust per kg/s of fuel");
        Assert.That(after.DisplayProperties["Thrust"], Is.EqualTo(newThrust).Within(newThrust * 1e-6), "the designer shows the same thrust");
    }
}
