using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.Industry;

/// <summary>The part tiers: basic buildings need basic parts, advanced products need parts of their own, and the blocs sell what the player cannot mine.</summary>
[TestFixture]
[NonParallelizable]
public class IndustryTiersTests
{
    static readonly string[] AdvancedParts = { "magnet-coil", "advanced-control-unit", "superalloy", "carbon-fibre" };

    /// <summary>The ores the player starts with a stock of and no mine for.</summary>
    static readonly string[] Unmined = { "chromium", "titanium", "lithium", "silicon", "graphite", "tungsten", "nickel", "cobalt", "rare-earth-elements" };

    static ModDataStore Load(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        return GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario." + scenario);
    }

    static (Game game, Entity player) Start(string scenario)
    {
        var store = Load(scenario);
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var made = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        made.game.Settings.EnforceSingleThread = true;
        return (made.game, made.faction);
    }

    [Test]
    public void AProductsInputs_AddUpToItsMass()
    {
        // Each input is cut to whole kilograms, so a small part can come out a kilogram an input short. The cargo hold
        // for ordnance once cost 120 kg whatever its size, and missile parts twice their mass.
        foreach (var product in new IndustryMapGraph(IndustryMapData.From(Load("EarlyTech"))).Products)
            Assert.That(product.Inputs.Values.Sum(), Is.InRange(product.Mass * 0.98 - product.Inputs.Count - product.OptionalInputs.Count, product.Mass * 1.02 + 1), product.Id);
    }

    [Test]
    public void BasicBuildings_NeedNoControlUnits_AndNoSiteBuildingUsesRawIron()
    {
        var templates = Load("EarlyTech").ComponentTemplates;
        foreach (var id in new[] { "dedicated-mine", "factory-site", "refinery-site", "warehouse-site", "local-construction-site", "farm-site", "smelter-foundry", "chemical-plant", "thermal-plant" })
            Assert.That(templates[id].ResourceCost.Keys, Does.Not.Contain("control-unit"), id);
        Assert.That(templates.Values.Where(t => t.ResourceCost.ContainsKey("iron")).Select(t => t.UniqueID), Is.Empty);
    }

    [Test]
    public void EveryPart_HasAUse()
    {
        var graph = new IndustryMapGraph(IndustryMapData.From(Load("EarlyTech")));
        foreach (var id in AdvancedParts.Append("electronics").Append("cobalt"))
            Assert.That(graph.Consumers(id).Any() || graph.Products.Any(p => p.OptionalInputs.Contains(id)), Is.True, id);
        Assert.That(graph.Checks().Single(c => c.Title == "Goods nothing uses").Lines, Is.Empty);
    }

    [Test]
    public void ATechThatUnlocksAProduct_UnlocksItsAdvancedParts()
    {
        var store = Load("EarlyTech");
        var parents = new Dictionary<string, List<string>>();
        foreach (var (id, tech) in store.Techs)
            foreach (var unlocked in tech.Unlocks?.Values.SelectMany(u => u) ?? Enumerable.Empty<string>())
                (parents.TryGetValue(unlocked, out var list) ? list : parents[unlocked] = new List<string>()).Add(id);
        foreach (var template in store.ComponentTemplates.Values.Where(t => parents.ContainsKey(t.UniqueID)))
            foreach (var part in template.ResourceCost.Keys.Intersect(AdvancedParts))
                foreach (var tech in parents[template.UniqueID])
                    Assert.That(store.Techs[tech].Unlocks.Values.SelectMany(u => u), Does.Contain(part), $"{tech} unlocks {template.UniqueID}, which needs {part}");
    }

    [Test]
    public void AShipsArmour_IsChargedInItsMaterial()
    {
        var (_, player) = Start("WarpTechStart");
        var info = player.Blob<FactionInfoDB>();
        var design = info.ShipDesigns.Values.First(d => d.Armor.type?.ResourceID == "stainless-steel" && d.Armor.thickness > 0);
        long Steel() => design.MaterialCosts.GetValueOrDefault("stainless-steel");
        long mass = design.MassPerUnit, steel = Steel();
        design.Armor = (design.Armor.type, design.Armor.thickness * 2);
        design.Recalculate(info);
        Assert.That(steel, Is.GreaterThan(0));
        Assert.That(Steel() - steel, Is.GreaterThan(0));
        // The hull's extra mass is the armour's, and what the supports grow by to carry it (charged in their own material).
        Assert.That(Steel() - steel, Is.LessThanOrEqualTo(design.MassPerUnit - mass + 2));
    }

    [TestCase("EarlyTech")]
    [TestCase("WarpTechStart")]
    public void TheBlocs_SellDifferentThings_AndBetweenThemEveryOreThePlayerHasNoMineFor(string scenario)
    {
        var (game, player) = Start(scenario);
        var blocs = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.Blob<NameDB>().DefaultName is "Americas Compact" or "Sino-Pacific Coalition" or "Euro Consortium").ToList();
        Assert.That(blocs, Has.Count.EqualTo(3));
        for (int day = 0; day < 40; day += 10)
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(10));
        Assert.That(game.TimePulse.LastFault, Is.Null);

        var offers = blocs.ToDictionary(b => b.Blob<NameDB>().DefaultName, b => b.Blob<LogiBaseDB>().Listings.Values.ToList());
        foreach (var (bloc, listings) in offers)
            foreach (var l in listings.OrderBy(l => l.CargoId))
                TestContext.Out.WriteLine($"{bloc}: {l.CargoId} sells {l.SellQuantity:N0} at {l.Ask}, buys {l.BuyQuantity:N0} at {l.Bid}");
        foreach (var ore in Unmined)
            Assert.That(offers.Count(o => o.Value.Any(l => l.CargoId == ore && l.SellQuantity > 0)), Is.GreaterThan(0), ore + " is for sale");
        // What the player's own starting mines and refinery make finds a buyer.
        foreach (var good in new[] { "iron", "aluminium", "copper", "methalox" })
            Assert.That(offers.Any(o => o.Value.Any(l => l.CargoId == good && l.BuyQuantity > 0 && l.Bid > 0)), Is.True, good + " is wanted");
        // Each bloc has a trade of its own.
        var made = blocs.Select(b => b.Blob<ColonyMarketPolicyDB>().Rows.Values.Where(r => r.OutputPerDayPerMillion > 0).Select(r => r.CargoId).ToList()).ToList();
        Assert.That(made, Has.All.Count.GreaterThanOrEqualTo(4));
        Assert.That(made.SelectMany(m => m), Is.Unique);
    }
}
