using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// Survey scanners: a ship's survey tier comes from the scanners it carries (Surface Surveyor = L1,
/// Crust Surveyor = L2), not from the faction's Crust Survey tech.
/// </summary>
[TestFixture]
public class GeoScannerTierTests
{
    static ModDataStore LoadWarp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        return store;
    }

    static (Game game, StarSystem sys, Entity faction, FactionInfoDB info, Entity body, Entity ship) Setup(int scannerTier, uint speed = 10_000)
    {
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, LoadWarp());
        game.Settings.EnforceSingleThread = true;
        var sys = new StarSystem();
        sys.Initialize(game, "Test", -1);
        var faction = FactionFactory.CreateBasicFaction(game, "Scanners", "SC", 0);
        faction.FactionOwnerID = faction.Id;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));

        var body = Entity.Create();
        sys.AddEntity(body, new Pulsar4X.Datablobs.BaseDataBlob[]
        {
            new NameDB("Rock"),
            new SystemBodyInfoDB { BodyType = BodyType.Asteroid },
            new GeoSurveyableDB { PointsRequired = 50 },
            new MineralsDB(),
            MassVolumeDB.NewFromMassAndRadius_m(1e18, 100_000),
            new Pulsar4X.Movement.PositionDB(),
        });

        var ship = Entity.Create();
        sys.AddEntity(ship, new Pulsar4X.Datablobs.BaseDataBlob[] { new NameDB("Surveyor") });
        ship.FactionOwnerID = faction.Id;
        game.Factions[faction.Id] = faction;
        // Installing the attribute is what a Surface Surveyor / Crust Surveyor component does to the ship.
        new GeoSurveyAtb((int)speed, scannerTier).OnComponentInstallation(ship, null!);
        return (game, sys, faction, info, body, ship);
    }

    static void Survey(Entity ship, Entity body, StarSystem sys)
        => new GeoSurveyProcessor(ship, body).ProcessEntity(ship, sys.StarSysDateTime);

    [Test]
    public void SurfaceOnlyShip_ReachesL1Only()
    {
        var (_, sys, faction, _, body, ship) = Setup(scannerTier: 1);
        if (!ship.TryGetDataBlob<GeoSurveyAbilityDB>(out var geoSurveyAbilityDB)) throw new KeyNotFoundException(nameof(GeoSurveyAbilityDB));
        Assert.That(geoSurveyAbilityDB.Tier, Is.EqualTo(1));
        Assert.That(GeoSurveyLevels.ShipSurveyTier(ship), Is.EqualTo(1));

        for (int i = 0; i < 3; i++)
            Survey(ship, body, sys);

        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geo.HasLevel(faction.Id, GeoSurveyLevels.SurfaceLevel), Is.True, "Surface survey done");
        Assert.That(geo.HasLevel(faction.Id, GeoSurveyLevels.CrustLevel), Is.False, "a Surface Surveyor cannot do Crust");
        Assert.That(geo.IsSurveyComplete(faction.Id), Is.False);
    }

    [Test]
    public void CrustSurveyor_ReachesL2()
    {
        var (_, sys, faction, _, body, ship) = Setup(scannerTier: 2);
        if (!ship.TryGetDataBlob<GeoSurveyAbilityDB>(out var shipGeoSurveyAbilityDB)) throw new KeyNotFoundException(nameof(GeoSurveyAbilityDB));
        Assert.That(shipGeoSurveyAbilityDB.Tier, Is.EqualTo(2));
        Assert.That(GeoSurveyLevels.ShipSurveyTier(ship), Is.EqualTo(2));

        for (int i = 0; i < 3; i++)
            Survey(ship, body, sys);

        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geo.HasLevel(faction.Id, GeoSurveyLevels.CrustLevel), Is.True);
        Assert.That(geo.IsSurveyComplete(faction.Id), Is.True);
    }

    [Test]
    public void ResearchingCrustSurveyAlone_DoesNotUpgradeASurfaceOnlyShip()
    {
        var (_, sys, faction, info, body, ship) = Setup(scannerTier: 1);
        GeoSurveyLevels.EnsureCrustSurveyTech(info.Data);
        Assert.That(GeoSurveyLevels.FactionSurveyTierCap(info), Is.EqualTo(2), "the faction can now field a Crust Surveyor");
        Assert.That(GeoSurveyLevels.ShipSurveyTier(ship), Is.EqualTo(1), "but this ship still carries only a Surface Surveyor");

        for (int i = 0; i < 3; i++)
            Survey(ship, body, sys);

        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geo.HasLevel(faction.Id, GeoSurveyLevels.SurfaceLevel), Is.True);
        Assert.That(geo.HasLevel(faction.Id, GeoSurveyLevels.CrustLevel), Is.False);
    }

    [Test]
    public void AShipsTierFollowsTheScannersItCarries()
    {
        var (_, _, _, _, _, ship) = Setup(scannerTier: 1, speed: 5);
        var crust = new GeoSurveyAtb(3, 2);
        crust.OnComponentInstallation(ship, null!);
        if (!ship.TryGetDataBlob<GeoSurveyAbilityDB>(out var ability)) throw new KeyNotFoundException(nameof(GeoSurveyAbilityDB));
        Assert.That(ability.Speed, Is.EqualTo(8u));
        Assert.That(ability.CrustSpeed, Is.EqualTo(3u));
        Assert.That(ability.Tier, Is.EqualTo(2));

        crust.OnComponentUninstallation(ship, null!);
        Assert.That(ability.Speed, Is.EqualTo(5u));
        Assert.That(ability.CrustSpeed, Is.EqualTo(0u));
        Assert.That(ability.Tier, Is.EqualTo(1), "removing the Crust Surveyor drops the ship back to Surface");
    }

    [Test]
    public void AFleetTakesTheBestTierOfItsShips()
    {
        var (_, sys, _, _, _, surface) = Setup(scannerTier: 1);
        var crustShip = Entity.Create();
        sys.AddEntity(crustShip, new Pulsar4X.Datablobs.BaseDataBlob[] { new NameDB("Crust") });
        new GeoSurveyAtb(1, 2).OnComponentInstallation(crustShip, null!);
        var fleet = Pulsar4X.Fleets.FleetFactory.Create(sys, surface.FactionOwnerID, "Mixed");
        if (!fleet.TryGetDataBlob<Pulsar4X.Fleets.FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Fleets.FleetDB));
        fleetDB.AddChild(surface);
        Assert.That(GeoSurveyLevels.ShipSurveyTier(fleet), Is.EqualTo(1));
        if (!fleet.TryGetDataBlob<Pulsar4X.Fleets.FleetDB>(out var fleetFleetDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Fleets.FleetDB));
        fleetFleetDB.AddChild(crustShip);
        Assert.That(GeoSurveyLevels.ShipSurveyTier(fleet), Is.EqualTo(2));
    }

    [Test]
    public void ColonyGate_NeedsTheSurfaceLevel()
    {
        var (game, sys, faction, _, body, ship) = Setup(scannerTier: 1);
        var species = Entity.Create();
        sys.AddEntity(species, new Pulsar4X.Datablobs.BaseDataBlob[] { new NameDB("Human") });
        species.FactionOwnerID = faction.Id;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.Species.Add(species);

        Assert.That(GeoSurveyLevels.CanFoundColony(body, faction.Id), Is.False, "unsurveyed");
        Assert.That(CreateColonyOrder.CreateCommand(faction, species, body).IsValidCommand(game), Is.False);

        // A Surface Surveyor is enough to open the gate.
        Survey(ship, body, sys);
        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geoSurveyableDB.HasLevel(faction.Id, GeoSurveyLevels.SurfaceLevel), Is.True);
        Assert.That(GeoSurveyLevels.CanFoundColony(body, faction.Id), Is.True);
        Assert.That(CreateColonyOrder.CreateCommand(faction, species, body).IsValidCommand(game), Is.True);
    }

    [Test]
    public void SurfaceAndCrustSurveyorTemplates_CarryTheirTier_AndTheTechUnlocksTheCrustOne()
    {
        var store = LoadWarp();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Templates", "TP", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionFactionInfoDB.Data;
        foreach (var id in new[] { "geo-surveyor", "crust-surveyor", "stainless-steel", "plastic", "aluminium", "copper" })
            data.Unlock(id);

        var surface = Design(faction, data, "geo-surveyor", 4);
        var crust = Design(faction, data, "crust-surveyor", 4);
        Assert.That(surface.GetAttribute<GeoSurveyAtb>().Tier, Is.EqualTo(1));
        Assert.That(surface.GetAttribute<GeoSurveyAtb>().AtbName(), Is.EqualTo("Surface Surveyor"));
        Assert.That(crust.GetAttribute<GeoSurveyAtb>().Tier, Is.EqualTo(2));
        Assert.That(crust.GetAttribute<GeoSurveyAtb>().AtbName(), Is.EqualTo("Crust Surveyor"));
        Assert.That(crust.GetAttribute<GeoSurveyAtb>().Speed, Is.EqualTo(4u));
        Assert.That(crust.MassPerUnit, Is.GreaterThan(surface.MassPerUnit), "a Crust Surveyor is heavier");
        Assert.That(crust.CreditCost, Is.GreaterThan(surface.CreditCost), "and dearer");

        // tech-geo-surveyor unlocks the Surface Surveyor; tech-crust-survey unlocks the Crust Surveyor.
        Assert.That(store.Techs[GeoSurveyLevels.CrustSurveyTechId].Unlocks.Values.SelectMany(v => v), Does.Contain("crust-surveyor"));
        Assert.That(store.Techs["tech-geo-surveyor"].Unlocks.Values.SelectMany(v => v), Does.Contain("geo-surveyor"));
        Assert.That(store.Techs["tech-geo-surveyor"].Unlocks.Values.SelectMany(v => v), Does.Not.Contain("crust-surveyor"));
        Assert.That(store.Techs[GeoSurveyLevels.CrustSurveyTechId].Description, Does.Not.Contain("existing survey ships pick it up"));
    }

    [Test]
    public void SeabedSurvey_IsCheaperThanMantleSurvey_InTechAndStationCost()
    {
        var store = LoadWarp();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Costs", "CO", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        GeoSurveyLevels.EnsureCrustSurveyTech(info.Data);

        var seabedTech = info.Data.Techs[GeoSurveyLevels.SeabedSurveyTechId];
        var mantleTech = info.Data.Techs[GeoSurveyLevels.MantleSurveyTechId];
        Assert.That(seabedTech.MaxLevel, Is.EqualTo(3));
        Assert.That(mantleTech.MaxLevel, Is.EqualTo(3));
        Assert.That(seabedTech.ResearchCost, Is.LessThan(mantleTech.ResearchCost), "seabed research is cheaper (level 1)");
        Assert.That(seabedTech.ResearchCost, Is.EqualTo(500));
        Assert.That(mantleTech.ResearchCost, Is.EqualTo(2500));

        foreach (var id in new[] { "seabed-survey-station", "mantle-survey-station", "iron", "space-crete", "stainless-steel", "copper", "silicon", "aluminium" })
            info.Data.Unlock(id);
        var seabed = Design(faction, info.Data, "seabed-survey-station", 10);
        var mantle = Design(faction, info.Data, "mantle-survey-station", 10);
        Assert.That(seabed.MassPerUnit, Is.LessThan(mantle.MassPerUnit), "mass");
        Assert.That(seabed.CreditCost, Is.LessThan(mantle.CreditCost), "credits");
        Assert.That(seabed.CrewReq, Is.LessThan(mantle.CrewReq), "crew");
        Assert.That(seabed.GetAttribute<Pulsar4X.Energy.PowerConsumerAtb>().Draw_kW,
            Is.LessThan(mantle.GetAttribute<Pulsar4X.Energy.PowerConsumerAtb>().Draw_kW), "power");
        Assert.That(GeoSurveyLevels.LayerCost(1000, DepositLayer.Seabed), Is.LessThan(GeoSurveyLevels.LayerCost(1000, DepositLayer.Mantle)),
            "seabed needs fewer survey points than mantle");
    }

    [Test]
    public void LayersStayCrustMantleSeabed_AndThereIsOneCrustMine()
    {
        Assert.That(MiningHelper.Layers, Is.EqualTo(new[] { DepositLayer.Crust, DepositLayer.Mantle, DepositLayer.Seabed }));
        var store = LoadWarp();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        Assert.That(store.ComponentTemplates.ContainsKey("dedicated-mine"), Is.True, "the one crust mine");
        Assert.That(store.ComponentTemplates.Keys.Where(k => k.Contains("crust") && k.Contains("mine")), Is.Empty,
            "no second crust mine");
        Assert.That(store.ComponentTemplates.ContainsKey("mantle-mine"), Is.True);
        Assert.That(store.ComponentTemplates.ContainsKey("seabed-mine"), Is.True);
    }

    [Test]
    public void ResearchingCrustSurvey_GrantsTheCatalogCrustSurveyorDesignToThePlayer()
    {
        var store = LoadWarp();
        // Early Tech also loads the warp catalog, plus its own Mk0 crust design.
        new ModLoader().LoadScenario("Data/scenarios/early-tech/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Early", "ET", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-crust-surveyor"), Is.False);
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-crust-surveyor-early"), Is.False);

        GeoSurveyLevels.EnsureCrustSurveyTech(info.Data);
        NpcCatalogDesigns.GrantCatalogDesignsFor(game, info, new[] { "crust-surveyor" });

        Assert.That(info.ComponentDesigns.ContainsKey("default-design-crust-surveyor"), Is.True, "warp catalog design");
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-crust-surveyor-early"), Is.True, "early-tech Mk0");
        Assert.That(info.ComponentDesigns["default-design-crust-surveyor-early"].GetAttribute<GeoSurveyAtb>().Tier, Is.EqualTo(2));
    }

        static ComponentDesign Design(Entity faction, FactionDataStore data, string templateId, int speed)
    {
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = templateId + "-tier-" + speed,
            Name = templateId + " " + speed,
            TemplateId = templateId,
            Properties = new()
            {
                new ComponentDesignBlueprint.Property { Key = "Survey Speed", Value = new JValue(speed) },
            },
        };
        return ComponentDesignFromJson.Create(faction, data, blueprint);
    }
}
