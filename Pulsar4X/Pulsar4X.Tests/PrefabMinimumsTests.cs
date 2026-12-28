using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Every prefab facility at its smallest slider settings is a real piece of kit: some hundreds of kg, a build time and a material
/// bill in proportion (materials are 1 kg a unit), and it packs into drop pods without running past its pod limit. Before, the
/// smallest Prefab Warehouse came to 1 kg and 1 unit of aluminium, the stock one 3 kg; the smallest Prefab Spaceport 67 kg and the
/// Prefab Factory 80 kg.
/// </summary>
[TestFixture]
public class PrefabMinimumsTests
{
    /// <summary>The lightest a prefab may be at its minimum: a crate a ground crew handles with a crane, not a toy.</summary>
    const double MinMassKg = 200;
    /// <summary>
    /// Materials come to about half the mass or more (most templates bill close to all of it; Prefab Infrastructure with no
    /// gravity or pressure band bills half, less the whole-unit rounding of each line).
    /// </summary>
    const double MinResourceShareOfMass = 0.45;
    /// <summary>Every material line a template bills is at least this many units at the minimum.</summary>
    const long MinUnitsPerLine = 5;
    const long MinBuildPoints = 50;

    static (Entity Faction, FactionDataStore Data) Faction()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "PrefabMins", "PM", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(cargo => cargo.UniqueID).ToList())
            data.Unlock(good);
        return (faction, data);
    }

    static ComponentDesign Design(Entity faction, FactionDataStore data, string templateId, (string Key, object Value)[] props)
    {
        data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "prefab-mins-" + Guid.NewGuid().ToString("N"),
            Name = templateId,
            TemplateId = templateId,
            Properties = props.Select(prop => new ComponentDesignBlueprint.Property { Key = prop.Key, Value = new JValue(prop.Value) }).ToList(),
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

    static (string, object)[] P(params (string, object)[] props) => props;

    /// <summary>Each prefab with every slider at its minimum (each power source where there is a choice), and the Colony Admin at its largest too.</summary>
    static readonly object[] Minimums =
    {
        new object[] { "prefab-power", P(("Power Source", "Fold-out solar panels"), ("Power Output", 10.0)) },
        new object[] { "prefab-power", P(("Power Source", "Fuel cell"), ("Power Output", 10.0)) },
        new object[] { "prefab-power", P(("Power Source", "RTG"), ("Power Output", 10.0)) },
        new object[] { "warehouse-facility", P(("Storage Volume", 10.0)) },
        new object[] { "automine", P(("Size", 5.0)) },
        new object[] { "refinery", P(("Size", 1000.0)) },
        new object[] { "factory", P(("Size", 200.0)) },
        new object[] { "admin-complex-prefab", P(("Logistic Capacity", 0.0)) },
        new object[] { "admin-complex-prefab", P(("Logistic Capacity", 5.0), ("Seat 1", 2.0), ("Seat 2", 3.0), ("Seat 3", 4.0), ("Seat 4", 5.0), ("Seat 5", 6.0), ("Seat 6", 5.0)) },
        new object[] { "planetary-spaceport-crate", P(("Cargo Transfer Rate", 1.0), ("Transfer Range", 1000.0)) },
        new object[] { "infrastructure", P(("Power Source", "Fold-out solar panels"), ("Min Gravity", 8.829), ("Max Gravity", 8.829), ("Min Pressure", 0.0), ("Max Pressure", 0.0)) },
        new object[] { "infrastructure", P(("Power Source", "Fuel cell"), ("Min Gravity", 8.829), ("Max Gravity", 8.829), ("Min Pressure", 0.0), ("Max Pressure", 0.0)) },
        new object[] { "infrastructure", P(("Power Source", "RTG"), ("Min Gravity", 8.829), ("Max Gravity", 8.829), ("Min Pressure", 0.0), ("Max Pressure", 0.0)) },
        new object[] { "local-construction", P(("Power Source", "Fold-out solar panels"), ("Level", 1.0)) },
        new object[] { "local-construction", P(("Power Source", "Fuel cell"), ("Level", 1.0)) },
        new object[] { "local-construction", P(("Power Source", "RTG"), ("Level", 1.0)) },
        new object[] { "farm", P(("Size", 1000.0)) },
    };

    [TestCaseSource(nameof(Minimums))]
    public void SmallestPrefab_HasRealisticMassCostsAndBuildTime_AndFitsItsDropPods(string templateId, (string, object)[] props)
    {
        var (faction, data) = Faction();
        var design = Design(faction, data, templateId, props);

        Assert.That(design.MassPerUnit, Is.GreaterThanOrEqualTo(MinMassKg), "mass, kg");
        Assert.That(design.VolumePerUnit, Is.GreaterThan(0), "volume");
        Assert.That(design.MassPerUnit / design.VolumePerUnit, Is.LessThanOrEqualTo(1000), "no denser than 1000 kg/m3 packed");
        Assert.That(design.IndustryPointCosts, Is.GreaterThanOrEqualTo(MinBuildPoints), "build points");
        Assert.That(design.ResourceCosts.Values.Sum(), Is.GreaterThanOrEqualTo(MinResourceShareOfMass * design.MassPerUnit), "total materials against mass");
        Assert.That(design.ResourceCosts.Count, Is.GreaterThanOrEqualTo(2), "billed in more than one material");
        foreach (var (material, units) in design.ResourceCosts)
            Assert.That(units, Is.GreaterThanOrEqualTo(MinUnitsPerLine), material);

        Assert.That(design.TryGetAttribute<DropPodAtb>(out var pod), Is.True, "a prefab packs as drop pods");
        Assert.That(Math.Ceiling(design.MassPerUnit / pod!.KgPerPod), Is.LessThanOrEqualTo(pod.MaxPods), "fits within its pod limit");
        Assert.That(DropPods.PodsPerUnit(design), Is.GreaterThanOrEqualTo(1));
    }

    /// <summary>A prefab at its minimum, then at larger settings up to its stock or default size.</summary>
    static readonly object[] Growth =
    {
        new object[] { "prefab-power", new[] { P(("Power Output", 10.0)), P(("Power Output", 50.0)), P(("Power Output", 100.0)) } },
        new object[] { "warehouse-facility", new[] { P(("Storage Volume", 10.0)), P(("Storage Volume", 110.0)), P(("Storage Volume", 500.0)), P(("Storage Volume", 2000.0)) } },
        new object[] { "automine", new[] { P(("Size", 5.0)), P(("Size", 6.0)), P(("Size", 10.0)) } },
        new object[] { "refinery", new[] { P(("Size", 1000.0)), P(("Size", 1050.0)), P(("Size", 2000.0)) } },
        new object[] { "factory", new[] { P(("Size", 200.0)), P(("Size", 250.0)), P(("Size", 1000.0)) } },
        new object[] { "admin-complex-prefab", new[] { P(("Logistic Capacity", 0.0)), P(("Logistic Capacity", 2.0)), P(("Logistic Capacity", 5.0)), P(("Logistic Capacity", 5.0), ("Seat 1", 5.0)) } },
        new object[] { "planetary-spaceport-crate", new[]
        {
            P(("Cargo Transfer Rate", 1.0), ("Transfer Range", 1000.0)), P(("Cargo Transfer Rate", 2.0), ("Transfer Range", 1000.0)),
            P(("Cargo Transfer Rate", 10.0), ("Transfer Range", 7000.0)), P(("Cargo Transfer Rate", 25.0), ("Transfer Range", 10000.0)),
        } },
        new object[] { "infrastructure", new[]
        {
            P(("Min Gravity", 8.829), ("Max Gravity", 8.829), ("Min Pressure", 0.0), ("Max Pressure", 0.0)),
            P(("Min Gravity", 8.829), ("Max Gravity", 10.791), ("Min Pressure", 0.9), ("Max Pressure", 1.1)),
        } },
        new object[] { "local-construction", new[] { P(("Level", 1.0)), P(("Level", 2.0)) } },
        new object[] { "farm", new[] { P(("Size", 1000.0)), P(("Size", 1050.0)), P(("Size", 2500.0)) } },
    };

    [TestCaseSource(nameof(Growth))]
    public void BiggerPrefab_IsNeverLighterOrCheaper(string templateId, (string, object)[][] steps)
    {
        var (faction, data) = Faction();
        var designs = steps.Select(props => Design(faction, data, templateId, props)).ToList();
        for (int i = 1; i < designs.Count; i++)
        {
            var (smaller, bigger) = (designs[i - 1], designs[i]);
            Assert.That(bigger.MassPerUnit, Is.GreaterThanOrEqualTo(smaller.MassPerUnit), $"mass, step {i}");
            Assert.That(bigger.VolumePerUnit, Is.GreaterThanOrEqualTo(smaller.VolumePerUnit), $"volume, step {i}");
            Assert.That(bigger.IndustryPointCosts, Is.GreaterThanOrEqualTo(smaller.IndustryPointCosts), $"build points, step {i}");
            Assert.That(bigger.CreditCost, Is.GreaterThanOrEqualTo(smaller.CreditCost), $"credits, step {i}");
            Assert.That(bigger.ResourceCosts.Values.Sum(), Is.GreaterThanOrEqualTo(smaller.ResourceCosts.Values.Sum()), $"materials, step {i}");
        }
    }

    [Test]
    public void StockPrefabWarehouse_WeighsAboutATonne()
    {
        var (faction, data) = Faction();
        var design = Design(faction, data, "warehouse-facility", P(("Storage Volume", 500.0)));
        Assert.That(design.MassPerUnit, Is.InRange(1000, 2000));
        Assert.That(design.ResourceCosts.Values.Sum(), Is.InRange(0.9 * design.MassPerUnit, design.MassPerUnit));
    }
}
