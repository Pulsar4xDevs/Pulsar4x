using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The Fuel Farm (Jon, 11 Dec 2026) is colony-only bulk fuel storage: a flat-bottomed stainless steel ground tank at
/// 0.2 bar, as tall as it is wide, with no flight loads. Wall = Max(3.5 mm, P * r / (strength / SF)), dry weight =
/// 6 * Pi * r^2 * wall * 8000 kg/m^3 + 500 kg fittings. The starting colonies' fuel farms are built from it; ships
/// keep the pressurised fuel-tank.
/// </summary>
[TestFixture]
public class FuelFarmTests
{
    const string Template = "fuel-farm";
    const string FarmDesign = "default-design-fuel-farm-5000k";

    static (Entity faction, FactionDataStore data) Faction()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock(Template);
        data.Unlock("fuel-tank");
        return (faction, data);
    }

    static ComponentDesign Design(Entity faction, FactionDataStore data, string templateId, double volume)
    {
        string id = templateId + "-" + volume;
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = id,
            Name = id,
            TemplateId = templateId,
            Properties = new() { new ComponentDesignBlueprint.Property { Key = "Tank Volume", Value = new JValue(volume) } },
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(faction, data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    static long ExpectedFarmMass(double volume)
    {
        double r = Math.Pow(volume / (2 * Math.PI), 1.0 / 3);
        double wall = Math.Max(0.0035, 0.02 * r / (900.0 / 2));
        return (long)(6 * Math.PI * r * r * wall * 8000 + 500);
    }

    [Test]
    public void TheFuelFarm_IsAColonyInstallationOnly()
    {
        var (faction, data) = Faction();
        Assert.That(data.ComponentTemplates[Template].MountType, Is.EqualTo(ComponentMountType.PlanetInstallation));

        var farm = Design(faction, data, Template, 100000);
        Assert.That(ShipRefitJob.IsColonyInstallation(farm), Is.True);
        Assert.That(ShipRefitJob.IsShipPart(farm), Is.False, "a fuel farm cannot go on a ship");
        Assert.That(farm.ComponentMountType.HasFlag(ComponentMountType.ShipCargo), Is.False);
        Assert.That(farm.ComponentMountType.HasFlag(ComponentMountType.Fighter), Is.False);
        Assert.That(farm.ComponentType, Is.EqualTo("Fuel Storage"));
        Assert.That(farm.GetAttribute<CargoStorageAtb>().StoreTypeID, Is.EqualTo("fuel-storage"));
        Assert.That(farm.GetAttribute<CargoStorageAtb>().MaxVolume, Is.EqualTo(100000));
    }

    [TestCase(1000.0)]
    [TestCase(100000.0)]
    [TestCase(1000000.0)]
    public void TheFarmMass_FollowsTheGroundTankFormula(double volume)
    {
        var (faction, data) = Faction();
        var farm = Design(faction, data, Template, volume);
        Assert.That(farm.MassPerUnit, Is.EqualTo(ExpectedFarmMass(volume)).Within(1));
        Assert.That(farm.VolumePerUnit, Is.EqualTo(volume));
        Assert.That(farm.CreditCost, Is.EqualTo((int)farm.MassPerUnit));
        Assert.That(farm.IndustryPointCosts, Is.EqualTo(farm.MassPerUnit / 10));
        Assert.That(farm.ResourceCosts.Keys, Is.EquivalentTo(new[] { "structural-steel", "fluid-system" }));
        Assert.That(farm.ResearchCostValue, Is.EqualTo(0));
    }

    // At large volume the flight-rated sphere is pressure-limited (its wall grows with the radius); the ground tank stays
    // on its gauge, so it is several times lighter and cheaper per m^3. At 1,000 m^3 both sit on their gauges.
    [TestCase(100000.0, 2.0)]
    [TestCase(1000000.0, 4.0)]
    public void AtLargeVolume_TheFarm_IsLighterAndCheaperPerM3_ThanAStainlessFuelTank(double volume, double atLeastTimes)
    {
        var (faction, data) = Faction();
        var farm = Design(faction, data, Template, volume);
        var tank = Design(faction, data, "fuel-tank", volume);
        Assert.That(tank.TemplateID, Is.EqualTo("fuel-tank"));
        Assert.That((double)tank.MassPerUnit / farm.MassPerUnit, Is.GreaterThan(atLeastTimes), "mass per m^3");
        Assert.That((double)tank.CreditCost / farm.CreditCost, Is.GreaterThan(atLeastTimes), "credits per m^3");
        Assert.That((double)tank.IndustryPointCosts / farm.IndustryPointCosts, Is.GreaterThan(atLeastTimes), "build points per m^3");
    }

    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void StartingColonyFuelFarms_AreFuelFarms_OfTheExpectedMass(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(created, Is.Not.Null);
        var game = created!.Value.game;

        long expected = ExpectedFarmMass(1000000);
        Assert.That(expected, Is.InRange(1500000, 1600000), "a million m^3 farm is about 1,550 t");

        var colonies = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
        int farms = 0;
        foreach (var colony in colonies)
        {
            if (!colony.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            string name = nameDB.DefaultName;
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            foreach (var component in componentInstancesDB.AllComponents.Values)
            {
                var design = component.Design;
                if (design.ComponentType != "Fuel Storage")
                    continue;
                // Mars Outpost and Ceres Depot store fuel in ship-size fuel-tank-3000s; every bulk store is a farm.
                if (design.UniqueID != FarmDesign)
                {
                    Assert.That(design.GetAttribute<Pulsar4X.Storage.CargoStorageAtb>().MaxVolume, Is.LessThanOrEqualTo(3000), name + ": " + design.UniqueID);
                    continue;
                }
                Assert.That(design.TemplateID, Is.EqualTo(Template), name);
                Assert.That(design.MassPerUnit, Is.EqualTo(expected).Within(1), name);
                Assert.That(design.VolumePerUnit, Is.EqualTo(1000000), name);
                farms++;
            }
        }
        Assert.That(farms, Is.GreaterThanOrEqualTo(5), "Earth HQ alone starts with five");
    }
}
