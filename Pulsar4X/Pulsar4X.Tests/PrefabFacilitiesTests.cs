using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

[TestFixture]
[Category("FastCheck")]
public class PrefabFacilitiesTests
{
    [Test]
    public void CratesStayFreightable_AndTheNewSitesDoNot()
    {
        var store = Load();

        Assert.That(store.ComponentTemplates.ContainsKey("space-port"), Is.False);

        AssertSiteOnly(store, "research-lab");
        AssertSiteOnly(store, "shipyard");
        AssertSiteOnly(store, "factory-site");
        AssertSiteOnly(store, "refinery-site");
        AssertSiteOnly(store, "local-construction-site");
        AssertSiteOnly(store, "admin-complex");
        AssertSiteOnly(store, "warehouse-site");
        AssertSiteOnly(store, "infrastructure-site");
        AssertSiteOnly(store, "spaceport");

        AssertCrate(store, "factory");
        AssertCrate(store, "refinery");
        AssertCrate(store, "local-construction");
        AssertCrate(store, "admin-complex-prefab");
        AssertCrate(store, "warehouse-facility");
        AssertCrate(store, "planetary-spaceport-crate");
        AssertCrate(store, "infrastructure");
        AssertCrate(store, "farm");
        AssertCrate(store, "prefab-power");
        AssertSiteOnly(store, "farm-site");

        var solar = store.ComponentTemplates["solarArray"];
        Assert.That(solar.MountType.HasFlag(ComponentMountType.ShipCargo), Is.True);
        Assert.That(solar.MountType.HasFlag(ComponentMountType.ShipComponent), Is.True);
        Assert.That(solar.MountType.HasFlag(ComponentMountType.PlanetInstallation), Is.False);
    }

    [Test]
    public void ThePrefabPortTransfers_AndTheSitePortAlsoStores()
    {
        var (faction, data, store) = Faction();
        var crate = Design(faction, data, store, "default-design-planetary-spaceport-crate");
        var port = Design(faction, data, store, "default-design-spaceport");

        Assert.That(crate.HasAttribute<CargoTransferAtb>(), Is.True);
        Assert.That(crate.HasAttribute<CargoStorageAtb>(), Is.False);
        Assert.That(port.HasAttribute<CargoTransferAtb>(), Is.True);
        Assert.That(port.HasAttribute<CargoStorageAtb>(), Is.True);
    }

    [Test]
    public void StockInfrastructureWindows_CoverTheirPlanets()
    {
        var (faction, data, store) = Faction();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        var sol = game.Systems.Single(s => s.ID == "system-sol");

        var mars = Design(faction, data, store, "default-design-infrastructure-mars");
        Assert.That(mars.GetAttribute<GravityToleranceAtb>().SupportsBodyGravity(3.72), Is.True);
        Assert.That(mars.GetAttribute<GravityToleranceAtb>().SupportsBodyGravity(9.81), Is.False);
        Assert.That(mars.GetAttribute<PressureToleranceAtb>().SupportsBodyPressure(0.87), Is.True);

        var luna = Design(faction, data, store, "default-design-infrastructure-luna");
        Assert.That(luna.GetAttribute<GravityToleranceAtb>().SupportsBodyGravity(1.625), Is.True);
        Assert.That(luna.GetAttribute<PressureToleranceAtb>().SupportsBodyPressure(0), Is.True);

        var ceresBody = NameLookup.GetFirstEntityWithName(sol, "Ceres");
        if (!ceresBody.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double ceresGravity = massVolumeDB.SurfaceGravity;
        var ceres = Design(faction, data, store, "default-design-infrastructure-ceres");
        Assert.That(ceres.GetAttribute<GravityToleranceAtb>().SupportsBodyGravity(ceresGravity), Is.True, $"Ceres gravity {ceresGravity}");
        Assert.That(ceres.GetAttribute<PressureToleranceAtb>().SupportsBodyPressure(0), Is.True);

        // Each stock window covers its planet's real temperature, and the Earth ones do not reach Mars or Ceres.
        double Temperature(string body) => TemperatureToleranceAtb.BodyTemperature(NameLookup.GetFirstEntityWithName(sol, body));
        var earth = Design(faction, data, store, "default-design-infrastructure");
        var site = Design(faction, data, store, "default-design-infrastructure-site");
        foreach (var (design, body) in new[] { (earth, "Earth"), (site, "Earth"), (luna, "Luna"), (mars, "Mars"), (ceres, "Ceres") })
        {
            var window = design.GetAttribute<TemperatureToleranceAtb>();
            Assert.That(window.SupportsBodyTemperature(Temperature(body)), Is.True,
                $"{design.UniqueID} {window.MinTemperature}..{window.MaxTemperature} °C on {body} at {Temperature(body):0.0} °C");
        }
        Assert.That(earth.GetAttribute<TemperatureToleranceAtb>().SupportsBodyTemperature(Temperature("Mars")), Is.False);
        Assert.That(earth.GetAttribute<TemperatureToleranceAtb>().SupportsBodyTemperature(Temperature("Ceres")), Is.False);
    }

    [Test]
    public void OutpostsStartOnCrates_AndOnlyLunaAndCeresKeepCityHall()
    {
        var store = Load();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);

        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.Species.Add(species);
        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        ColonyFactory.CreateFromBlueprint(game, player, species, sol, earth, store.Colonies["colony-earth"]);
        ColonyFactory.PlacePlayerColonies(game, store, player, species, "colony-earth");
        ColonyFactory.PlaceOwnedColonies(game, store, player, store.Species["species-human"]);

        var mars = ColonyOn(sol, "Mars");
        // Energy phase 2 seeds every start colony with a site-built power plant, and the scenario
        // banks add a site-built grid battery (no plant or grid-battery template ships as a crate
        // yet), so the outpost's grid equipment is the one exception.
        static bool Grid(ComponentDesign d) => d.HasAttribute<Pulsar4X.Energy.PowerPlantAtb>() || d.HasAttribute<Pulsar4X.Energy.EnergyStoreAtb>();
        // Multi-faction phase 7a: ice mines and the site Farm are site-built. Prefab audit 1219: Mars's Prefab Farm is a crate now.
        static bool Food(ComponentDesign d) => (d.UniqueID.Contains("farm") && !Fluid(d)) || d.UniqueID == "default-design-ice-mine";
        // Water in fluid storage (28 Dec 2026): every start colony gets a bulk Fluid Tank Farm, a colony-only template with no crate.
        static bool Fluid(ComponentDesign d) => d.UniqueID.StartsWith("default-design-fluid-tank-farm");
        Assert.That(SiteOnly(mars).Where(d => !Grid(d) && !Food(d) && !Fluid(d)), Is.Empty);
        Assert.That(SiteOnly(mars).Select(d => d.UniqueID), Is.EquivalentTo(new[] { "default-design-fission-plant-4", "default-design-grid-battery-50t",
            "default-design-ice-mine", "default-design-fluid-tank-farm", "default-design-fluid-tank-farm-5000" }));

        // NPC labs: Luna Concord and Ceres Depot also start with a research lab and an L1
        // construction site (both site-built). City hall remains unique to these two outposts.
        var lunaAndCeresSites = new[]
        {
            "default-design-city-hall-outpost",
            "default-design-local-construction-site",
            "default-design-research-lab",
        };
        // Luna also starts with a site-built Warehouse for its water (1c257af1f, tiered water), and a Fluid Tank Farm for it.
        Assert.That(SiteOnly(ColonyOn(sol, "Luna")).Where(d => !Grid(d) && !Food(d)).Select(d => d.UniqueID),
            Is.EquivalentTo(lunaAndCeresSites.Append("default-design-warehouse-luna").Append("default-design-fluid-tank-farm-96000")));
        Assert.That(SiteOnly(ColonyOn(sol, "Ceres")).Where(d => !Grid(d)).Select(d => d.UniqueID),
            Is.EquivalentTo(lunaAndCeresSites.Append("default-design-fluid-tank-farm-5000")));
    }

    [Test]
    public void EarthStartsWithSiteInfrastructure()
    {
        var store = Load();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);

        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;
        var earthBody = NameLookup.GetFirstEntityWithName(sol, "Earth");
        var earth = ColonyFactory.CreateFromBlueprint(game, player, species, sol, earthBody, store.Colonies["colony-earth"]);

        if (!earth.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        int site = instances.DesignsAndComponentCount
            .Where(row => row.Key.UniqueID == "default-design-infrastructure-site")
            .Sum(row => row.Value);
        int prefab = instances.DesignsAndComponentCount
            .Where(row => row.Key.UniqueID == "default-design-infrastructure")
            .Sum(row => row.Value);
        Assert.That(site, Is.EqualTo(5));
        Assert.That(prefab, Is.EqualTo(0));
        Assert.That(instances.GetPopulationSupportValue(earthBody), Is.EqualTo(20000));
    }

    [Test]
    public void SiteWindows_MatchThePrefab_AndAMarsWindowCoversMars()
    {
        var (faction, data, store) = Faction();
        data.Unlock("tech-infra-gravity-range");
        data.Unlock("tech-infra-pressure-range");
        if (!faction.TryGetDataBlob<FactionTechDB>(out var tech)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var site = new ComponentDesigner(store.ComponentTemplates["infrastructure-site"], data, tech, "site-window");
        var prefab = new ComponentDesigner(store.ComponentTemplates["infrastructure"], data, tech, "prefab-window");
        var siteGravity = site.ComponentDesignProperties["Min Gravity"];
        var prefabGravity = prefab.ComponentDesignProperties["Min Gravity"];
        var sitePressure = site.ComponentDesignProperties["Min Pressure"];
        var prefabPressure = prefab.ComponentDesignProperties["Min Pressure"];
        siteGravity.SetMaxRange();
        prefabGravity.SetMaxRange();
        sitePressure.SetMaxRange();
        prefabPressure.SetMaxRange();

        Assert.That(siteGravity.MaxRangeValue, Is.EqualTo(prefabGravity.MaxRangeValue).Within(1e-6));
        Assert.That(siteGravity.MaxRangeValue, Is.GreaterThanOrEqualTo(1.9));
        Assert.That(sitePressure.MaxRangeValue, Is.EqualTo(prefabPressure.MaxRangeValue).Within(1e-6));

        var mars = Design(faction, data, store, "mars-site-infra", "infrastructure-site",
            ("Min Gravity", 3.0),
            ("Max Gravity", 4.9),
            ("Min Pressure", 0.85),
            ("Max Pressure", 1.05));
        Assert.That(mars.GetAttribute<GravityToleranceAtb>().SupportsBodyGravity(3.72076), Is.True);
        Assert.That(mars.GetAttribute<PressureToleranceAtb>().SupportsBodyPressure(0.87), Is.True);
    }

    [Test]
    public void SiteInfrastructure_CostsMoreAwayFromEarth()
    {
        var (faction, data, store) = Faction();
        var earth = Design(faction, data, store, "default-design-infrastructure-site");
        var luna = Design(faction, data, store, "balance-luna-infra", "infrastructure-site",
            ("Min Gravity", 1.4),
            ("Max Gravity", 1.8),
            ("Min Pressure", 0.0),
            ("Max Pressure", 0.2));

        double earthFactor = earth.ResourceCosts["structural-steel"] / (earth.MassPerUnit * 0.55);
        double lunaFactor = luna.ResourceCosts["structural-steel"] / (luna.MassPerUnit * 0.55);
        Assert.That(earthFactor, Is.EqualTo(1).Within(0.05));
        Assert.That(lunaFactor, Is.GreaterThan(earthFactor));
    }

    static void AssertSiteOnly(ModDataStore store, string id)
    {
        var mount = store.ComponentTemplates[id].MountType;
        Assert.That(mount.HasFlag(ComponentMountType.PlanetInstallation), Is.True, id);
        Assert.That(mount.HasFlag(ComponentMountType.ShipCargo), Is.False, id);
    }

    static void AssertCrate(ModDataStore store, string id)
    {
        var mount = store.ComponentTemplates[id].MountType;
        Assert.That(mount.HasFlag(ComponentMountType.PlanetInstallation), Is.True, id);
        Assert.That(mount.HasFlag(ComponentMountType.ShipCargo), Is.True, id);
    }

    static List<ComponentDesign> SiteOnly(Entity colony)
    {
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        return componentInstancesDB.AllDesigns.Values
            .Where(design => design.ComponentMountType.HasFlag(ComponentMountType.PlanetInstallation)
                && !design.ComponentMountType.HasFlag(ComponentMountType.ShipCargo))
            .OrderBy(design => design.UniqueID)
            .ToList();
    }

    static Entity ColonyOn(StarSystem sol, string bodyName)
    {
        var body = NameLookup.GetFirstEntityWithName(sol, bodyName);
        return sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == body);
    }

    static ModDataStore Load()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        return store;
    }

    [Test]
    public void EveryTemplate_OpensInTheDesigner_WithGoodsStillLocked()
    {
        // A fresh faction keeps most materials locked; the designer must not throw on any template
        // (the fuel cell once listed a locked material and crashed the component designer).
        var store = Load();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Locked", "LK", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionFactionInfoDB.Data;
        if (!faction.TryGetDataBlob<FactionTechDB>(out var tech)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var failures = new List<string>();
        foreach (var (id, template) in store.ComponentTemplates)
        {
            try { new ComponentDesigner(template, data, tech, "probe-" + id); }
            catch (System.Exception e) { failures.Add(id + ": " + e.Message); }
        }
        Assert.That(failures, Is.Empty, string.Join("\n", failures));
        Assert.That(store.ComponentTemplates["fuel-cell"].ResourceCost.ContainsKey("electronics"), Is.False);
    }

    static (Entity Faction, FactionDataStore Data, ModDataStore Store) Faction()
    {
        var store = Load();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Prefab", "PF", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(cargo => cargo.UniqueID).ToList())
            data.Unlock(good);
        return (faction, data, store);
    }

    static ComponentDesign Design(Entity faction, FactionDataStore data, ModDataStore store, string designId)
    {
        var blueprint = store.ComponentDesigns[designId];
        data.Unlock(blueprint.TemplateId);
        ComponentDesigner.StartResearched = true;
        try
        {
            return ComponentDesignFromJson.Create(faction, data, blueprint);
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }

    static ComponentDesign Design(
        Entity faction,
        FactionDataStore data,
        ModDataStore store,
        string designId,
        string templateId,
        params (string Key, double Value)[] props)
    {
        data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = designId,
            Name = designId,
            TemplateId = templateId,
            Properties = props.Select(prop => new ComponentDesignBlueprint.Property
            {
                Key = prop.Key,
                Value = new JValue(prop.Value),
            }).ToList(),
        };
        ComponentDesigner.StartResearched = true;
        try
        {
            return ComponentDesignFromJson.Create(faction, data, blueprint);
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }
}
