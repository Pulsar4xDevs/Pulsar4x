using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Prefab audit 1219: every facility labelled "Prefab" is a genuine prefab (a colony facility that rides in a ship's hold as a crate and
/// packs as drop pods), every stock design built from a prefab template says so, the Prefab Farm is a real prefab twin of the site
/// Farm, the Prefab Power Generator powers a bare colony from an Early Tech start, and the Prefab filters pick exactly the prefabs.
/// </summary>
[TestFixture]
public class PrefabAuditTests
{
    /// <summary>The prefabs that set themselves up where they land; every other prefab lands packed for a Construction Office.</summary>
    static readonly string[] SelfDeploying = { "infrastructure", "local-construction" };

    static (Game Game, Entity Faction) NewGame(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        created!.Value.game.Settings.EnforceSingleThread = true;
        return (created.Value.game, created.Value.faction);
    }

    /// <summary>Every stock component design in every scenario's data files: (file, id, name, template id).</summary>
    static List<(string File, string Id, string Name, string TemplateId)> StockDesigns()
    {
        var designs = new List<(string, string, string, string)>();
        foreach (var file in Directory.GetFiles("Data/scenarios", "*.json", SearchOption.AllDirectories))
        {
            if (JToken.Parse(File.ReadAllText(file)) is not JArray entries)
                continue;
            foreach (var entry in entries.OfType<JObject>())
            {
                if ((string?)entry["Type"] != "ComponentDesign" || entry["Payload"] is not JObject payload)
                    continue;
                designs.Add((file, (string)payload["UniqueId"]!, (string)payload["Name"]!, (string)payload["TemplateId"]!));
            }
        }
        return designs;
    }

    [Test]
    public void EveryTemplateNamedPrefab_IsAGenuinePrefab_AndEveryPrefabTemplateIsNamedSo()
    {
        var (game, _) = NewGame("Pulsar4x.Scenario.WarpTechStart");
        var templates = game.StartingGameData.ComponentTemplates.Values.ToList();
        var named = templates.Where(t => t.Name.Contains("Prefab")).ToList();
        Assert.That(named.Select(t => t.UniqueID), Is.SupersetOf(new[]
        {
            "automine", "refinery", "factory", "admin-complex-prefab", "planetary-spaceport-crate", "infrastructure",
            "local-construction", "warehouse-facility", "farm", "prefab-power", "water-works", "ice-harvester",
        }));

        foreach (var template in named)
        {
            Assert.That(DropPods.IsPrefab(template), Is.True, template.UniqueID + " is cargo- and colony-mountable with drop pods");
            Assert.That(template.CargoTypeID, Is.EqualTo("general-storage"), template.UniqueID);
        }
        foreach (var template in templates.Where(DropPods.IsPrefab))
            Assert.That(template.Name, Does.Contain("Prefab"), template.UniqueID);
    }

    [Test]
    public void EveryStockDesignNamedPrefab_IsBuiltFromAPrefabTemplate_AndTheReverse()
    {
        var (game, faction) = NewGame("Pulsar4x.Scenario.WarpTechStart");
        var templates = game.StartingGameData.ComponentTemplates;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var known = factionFactionInfoDB.ComponentDesigns;
        var stock = StockDesigns();
        Assert.That(stock.Select(d => d.Id), Does.Contain("default-design-farm-small"));

        foreach (var (file, id, name, templateId) in stock)
        {
            if (!templates.TryGetValue(templateId, out var template))
                continue;
            bool prefab = DropPods.IsPrefab(template);
            if (name.Contains("Prefab"))
                Assert.That(prefab, Is.True, $"{id} \"{name}\" ({file}) is built from {templateId}, which is not a prefab");
            if (prefab)
                Assert.That(name, Does.Contain("Prefab"), $"{id} ({file}) is built from the prefab {templateId}");
        }

        // Built, each one is a prefab design: a crate that packs as drop pods, packed unless it is one of the two seeds.
        foreach (var (_, id, _, templateId) in stock.Where(d => templates.TryGetValue(d.TemplateId, out var t) && DropPods.IsPrefab(t)))
        {
            if (!known.TryGetValue(id, out var design))
            {
                if (!game.StartingGameData.ComponentDesigns.TryGetValue(id, out var blueprint))
                    continue;
                data.Unlock(templateId);
                ComponentDesigner.StartResearched = true;
                try { design = ComponentDesignFromJson.Create(faction, data, blueprint); }
                finally { ComponentDesigner.StartResearched = false; }
            }
            Assert.That(DropPods.IsPrefab(design), Is.True, id);
            Assert.That(DropPods.PodsPerUnit(design), Is.GreaterThanOrEqualTo(1), id);
            Assert.That(DropPods.SelfDeploys(design), Is.EqualTo(SelfDeploying.Contains(templateId)), id);
        }
    }

    [Test]
    public void ThePrefabFarm_IsALighterFreightableTwinOfTheSiteFarm_WithTheSameFoodPerSize()
    {
        var (_, faction) = NewGame("Pulsar4x.Scenario.WarpTechStart");
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var designs = factionInfoDB.ComponentDesigns;
        var prefab = designs["default-design-farm-small"];
        var site = designs["default-design-farm-site"];

        Assert.That(prefab.Name, Is.EqualTo("Prefab Farm"));
        Assert.That(prefab.TemplateID, Is.EqualTo("farm"));
        Assert.That(DropPods.IsPrefab(prefab), Is.True);
        Assert.That(DropPods.SelfDeploys(prefab), Is.False, "lands packed, for a Construction Office to assemble");
        Assert.That(DropPods.IsPrefab(site), Is.False, "the site Farm stays site-built");
        Assert.That(LocalConstructionJob.IsSiteOnly(site), Is.True);

        // Size 2500 against the site Farm's 5000: half the food, and far less than half the mass.
        double prefabFood = prefab.GetAttribute<IndustryAtb>().IndustryPoints["agriculture"];
        double siteFood = site.GetAttribute<IndustryAtb>().IndustryPoints["agriculture"];
        Assert.That(prefabFood, Is.EqualTo(1000).Within(1e-6));
        Assert.That(prefabFood / siteFood, Is.EqualTo(0.5).Within(1e-6));
        Assert.That(prefab.MassPerUnit, Is.LessThan(site.MassPerUnit / 2 / 3), "a prefab is much lighter for its size");
        Assert.That(prefab.GetAttribute<PowerConsumerAtb>().Draw_kW, Is.EqualTo(prefabFood / 24).Within(1e-6), "1 kWh per kg of food");
    }

    [Test]
    public void ThePrefabPowerGenerator_IsAPrefab_AvailableInEarlyTech_AndPowersABareLunaColony()
    {
        var (game, faction) = NewGame("Pulsar4x.Scenario.EarlyTech");
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.Data.ComponentTemplates.ContainsKey("prefab-power"), Is.True, "unlocked from the start");
        Assert.That(info.Data.LockedComponentTemplates.ContainsKey("prefab-power"), Is.False);
        Assert.That(info.Data.ComponentTemplates.ContainsKey("farm"), Is.True, "the Prefab Farm template too");
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-farm-small"), Is.True);

        var power = info.ComponentDesigns["default-design-prefab-power-solar"];
        Assert.That(power.Name, Is.EqualTo("Prefab Solar Power 100 kW"));
        Assert.That(DropPods.IsPrefab(power), Is.True);
        Assert.That(DropPods.SelfDeploys(power), Is.False);
        Assert.That(power.HasAttribute<EnergySolarGenerationAtb>(), Is.True);
        Assert.That(power.HasAttribute<PowerPlantAtb>(), Is.False);
        Assert.That(power.MassPerUnit, Is.EqualTo(100 + 100 * 2 + 100 * 100 * 0.2).Within(1), "frame + 0.2 kg/m² panels");

        // Early Tech: only the fold-out panels are offered until Fuel Cells and Nuclear Power are researched.
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(info.Data.ComponentTemplates["prefab-power"], info.Data, factionTechDB);
        Assert.That(DesignerWidgetHelper.VisibleOptions(info.Data, designer.ComponentDesignProperties["Power Source"], null),
            Is.EqualTo(new[] { "Fold-out solar panels" }));

        // On a bare Luna colony it powers a Prefab Farm.
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var colony = ColonyFactory.CreateColony(faction, info.Species[0], NameLookup.GetFirstEntityWithName(sol, "Luna"), 0);
        colony.AddComponent(power);
        colony.AddComponent(info.ComponentDesigns["default-design-farm-small"]);
        ColonyPowerProcessor.Recalc(colony);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var grid)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var panels = grid.Plants.Single(p => p.Name == power.Name);
        double farmDraw = info.ComponentDesigns["default-design-farm-small"].GetAttribute<PowerConsumerAtb>().Draw_kW;
        // Colony solar has day and night from the colony's site (23 Dec 2026): a row's Output_kW is its average over the coming
        // day, none through a lunar night. The prefab is sized on the day average of its full-sun nameplate.
        double dayAverage = panels.Nameplate_kW * ColonyPowerProcessor.SolarDayFraction;
        Assert.That(dayAverage, Is.GreaterThan(farmDraw), $"{dayAverage:0} kW of panels on Luna (day average) for a {farmDraw:0} kW farm");
        Assert.That(panels.Output_kW, Is.EqualTo(panels.Nameplate_kW * grid.SunlitShare).Within(1e-6), "the coming day's average");
        Assert.That(ColonyPowerProcessor.Satisfaction(colony, PowerTier.Industry), Is.EqualTo(1));
    }

    [Test]
    public void ThePrefabFilters_SelectPrefabs_AndLeaveSiteBuiltFacilitiesOut()
    {
        var (game, faction) = NewGame("Pulsar4x.Scenario.WarpTechStart");
        var snapshot = new GameProjector(game).ProjectComponentDesigns(faction.Id)!;

        // Component Designer template list.
        var filter = new DesignFilterWidget { SelectedCategory = DesignFilterWidget.Prefab };
        var templates = filter.Filter(snapshot.Templates, DesignFilterWidget.DescribeTemplate).Select(t => t.Id).ToList();
        Assert.That(templates, Does.Contain("farm").And.Contain("prefab-power").And.Contain("refinery").And.Contain("local-construction"));
        Assert.That(templates, Does.Not.Contain("farm-site").And.Not.Contain("refinery-site").And.Not.Contain("solar-farm"));
        Assert.That(templates, Does.Not.Contain("passive-sensor").And.Not.Contain("fuel-tank"), "crate-able parts without drop pods are not prefabs");
        Assert.That(snapshot.Templates.Where(t => t.IsPrefab).Select(t => t.Id), Is.EquivalentTo(templates));

        // Designs carry the flag too.
        var designs = snapshot.Designs.ToDictionary(d => d.Id);
        Assert.That(designs["default-design-farm-small"].IsPrefab, Is.True);
        Assert.That(designs["default-design-farm-site"].IsPrefab, Is.False);

        // Production New Job picker.
        var jobs = new[]
        {
            new ConstructibleItemView("p", "Prefab Farm", 1, 1, true) { MountFlags = ComponentMountFlags.ShipCargo | ComponentMountFlags.PlanetInstallation, IsPrefab = true },
            new ConstructibleItemView("s", "Farm", 1, 1, true) { MountFlags = ComponentMountFlags.PlanetInstallation },
            new ConstructibleItemView("m", "Steel", 1, 1, false) { IsMaterial = true },
        };
        Assert.That(filter.Filter(jobs, DesignFilterWidget.DescribeConstructible).Select(j => j.DesignId), Is.EqualTo(new[] { "p" }));
        Assert.That(new DesignFilterWidget { SelectedCategory = "Colony" }.Filter(jobs, DesignFilterWidget.DescribeConstructible).Select(j => j.DesignId),
            Is.EqualTo(new[] { "p", "s" }), "the Colony category still lists both");

        // Warehouse tab.
        var rows = new[]
        {
            new WarehouseStockRow("p", "Prefab Farm", null, null, 1, 0, false) { IsPrefab = true },
            new WarehouseStockRow("f", "Food", null, null, 5, 0, false),
        };
        Assert.That(WarehouseStockFilter.Sectors(rows, null), Does.Contain(WarehouseStockFilter.Prefab));
        Assert.That(WarehouseStockFilter.ApplySector(rows, "", WarehouseStockFilter.Prefab, null).Select(r => r.CargoId), Is.EqualTo(new[] { "p" }));
        Assert.That(WarehouseStockFilter.ApplySector(rows, "", "", null), Has.Count.EqualTo(2));
    }
}
