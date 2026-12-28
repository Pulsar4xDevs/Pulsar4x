using System;
using System.Collections.Generic;
using System.Linq;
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
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The Fluid Tank Farm is colony-only bulk fluid storage (fluid-storage), built from structural steel and fluid systems
/// instead of pressure vessels, at about 3 months for a 20,000 m^3 tank at 100 BP/day. Ships keep the pressurised
/// fluid-tank (pressure vessels), which no longer mounts on colonies.
/// </summary>
[TestFixture]
public class FluidTankFarmTests
{
    const string Farm = "fluid-tank-farm";
    const string ShipTank = "fluid-tank";
    const string FarmDesign = "default-design-fluid-tank-farm";

    static (Entity faction, FactionDataStore data) Faction()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock(Farm);
        data.Unlock(ShipTank);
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

    [Test]
    public void TheFluidTankFarm_IsAColonyInstallationOnly_HoldingFluidStorage()
    {
        var (faction, data) = Faction();
        Assert.That(data.ComponentTemplates[Farm].Name, Is.EqualTo("Fluid Tank Farm"));
        Assert.That(data.ComponentTemplates[Farm].MountType, Is.EqualTo(ComponentMountType.PlanetInstallation));

        var farm = Design(faction, data, Farm, 20000);
        Assert.That(farm.TemplateID, Is.EqualTo(Farm));
        Assert.That(ShipRefitJob.IsColonyInstallation(farm), Is.True);
        Assert.That(ShipRefitJob.IsShipPart(farm), Is.False, "a fluid tank farm cannot go on a ship");
        Assert.That(farm.ComponentMountType.HasFlag(ComponentMountType.ShipCargo), Is.False);
        var atb = farm.GetAttribute<CargoStorageAtb>();
        Assert.That(atb.StoreTypeID, Is.EqualTo(FluidTanks.StoreTypeId));
        Assert.That(atb.MaxVolume, Is.EqualTo(20000));
    }

    [Test]
    public void A20000m3Farm_IsStructuralSteel_AndTakesAboutThreeMonthsAt100BPPerDay()
    {
        var (faction, data) = Faction();
        var farm = Design(faction, data, Farm, 20000);
        Assert.That(farm.MassPerUnit, Is.EqualTo(400050).Within(1));
        Assert.That(farm.ResourceCosts.Keys, Is.EquivalentTo(new[] { "structural-steel", "fluid-system" }));
        Assert.That(farm.ResourceCosts.ContainsKey("pressure-vessel"), Is.False);
        Assert.That(farm.ResourceCosts["structural-steel"], Is.EqualTo(farm.MassPerUnit * 0.8).Within(1));
        Assert.That(farm.ResourceCosts["fluid-system"], Is.EqualTo(farm.MassPerUnit * 0.2).Within(1));
        Assert.That(farm.IndustryPointCosts, Is.EqualTo(9001).Within(1), "about 9,001 BP");
        double days = farm.IndustryPointCosts / 100.0;
        Assert.That(days, Is.InRange(85, 95), "about 3 months at 100 BP/day");
        TestContext.Out.WriteLine($"farm 20,000 m3: {farm.MassPerUnit:N0} kg, {farm.IndustryPointCosts:N1} BP, {days:N1} days");
    }

    [Test]
    public void TheShipFluidTank_StillMountsOnShips_KeepsPressureVessels_AndNotColonies()
    {
        var (faction, data) = Faction();
        var template = data.ComponentTemplates[ShipTank];
        Assert.That(template.MountType.HasFlag(ComponentMountType.ShipComponent), Is.True);
        Assert.That(template.MountType.HasFlag(ComponentMountType.ShipCargo), Is.True);
        Assert.That(template.MountType.HasFlag(ComponentMountType.PlanetInstallation), Is.False);

        var tank = Design(faction, data, ShipTank, 20000);
        Assert.That(ShipRefitJob.IsShipPart(tank), Is.True);
        Assert.That(tank.GetAttribute<CargoStorageAtb>().StoreTypeID, Is.EqualTo(FluidTanks.StoreTypeId));
        Assert.That(tank.ResourceCosts.Keys, Is.EquivalentTo(new[] { "pressure-vessel", "fluid-system" }));
        Assert.That(tank.IndustryPointCosts, Is.EqualTo(80010).Within(1), "ship tank keeps [Mass] * 0.2");
    }

    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void StartingColonies_StoreFluidsInFluidTankFarms(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(created, Is.Not.Null);
        var game = created!.Value.game;

        int farms = 0;
        foreach (var colony in game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()))
        {
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)) continue;
            foreach (var component in instances.AllComponents.Values)
            {
                var design = component.Design;
                if (!design.HasAttribute<CargoStorageAtb>() || design.GetAttribute<CargoStorageAtb>().StoreTypeID != FluidTanks.StoreTypeId)
                    continue;
                // Treatment plant holding basins are fluid tanks too; only the tank designs are checked.
                if (design.TemplateID != ShipTank && design.TemplateID != Farm)
                    continue;
                Assert.That(design.TemplateID, Is.EqualTo(Farm), design.UniqueID + " on a colony");
                Assert.That(design.UniqueID, Does.StartWith(FarmDesign), "a Fluid Tank Farm design (the 100 m3 default or a bulk starting farm)");
                farms++;
            }
        }
        Assert.That(farms, Is.GreaterThan(0), "starting colonies have fluid tank farms");

        var player = game.Factions.Values.First(f => f.Id == game.LocalHumanFactionId);
        var info = player.Blob<FactionInfoDB>();
        Assert.That(info.Data.ComponentTemplates.ContainsKey(Farm), Is.True, "the player can design Fluid Tank Farms from the start");
        Assert.That(info.ComponentDesigns.ContainsKey(FarmDesign), Is.True);
    }
}
