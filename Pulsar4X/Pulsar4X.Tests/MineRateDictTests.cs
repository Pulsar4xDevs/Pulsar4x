using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// MineRateDict / MineRateFactor: primary rate plus ByProducts fractions from the mineral store.
/// The dedicated-mine dropdown template is Tweaker's; these tests use a minimal local template.
/// </summary>
[TestFixture]
public class MineRateDictTests
{
    [Test]
    public void MineRateDict_PrimaryOnly_ReturnsThatMineralAtTheAmount()
    {
        var data = FactionWithByProducts();
        var rates = MineRates.Dict(data, "iron", 22500);
        Assert.That(rates.Keys, Is.EquivalentTo(new[] { "iron" }));
        Assert.That(rates["iron"], Is.EqualTo(22500));
    }

    [Test]
    public void MineRateDict_WithByProducts_IncludesFractionOfTheAmount()
    {
        var data = FactionWithByProducts();
        var rates = MineRates.Dict(data, "titanium", 22500);
        Assert.That(rates.Keys, Is.EquivalentTo(new[] { "titanium", "iron" }));
        Assert.That(rates["titanium"], Is.EqualTo(22500));
        Assert.That(rates["iron"], Is.EqualTo(5625));

        var nickel = MineRates.Dict(data, "nickel", 1000);
        Assert.That(nickel.Keys, Is.EquivalentTo(new[] { "nickel", "copper" }));
        Assert.That(nickel["nickel"], Is.EqualTo(1000));
        Assert.That(nickel["copper"], Is.EqualTo(250));
    }

    [Test]
    public void MineRateDict_AcceptsTheMineralDisplayName()
    {
        var data = FactionWithByProducts();
        var byId = MineRates.Dict(data, "rare-earth-elements", 100);
        var byName = MineRates.Dict(data, "Rare Earth Elements", 100);
        Assert.That(byName, Is.EquivalentTo(byId));
        Assert.That(byName["rare-earth-elements"], Is.EqualTo(100));
        Assert.That(byName["fissionables"], Is.EqualTo(25));
    }

    [Test]
    public void MineRateDict_UnknownMineral_ReturnsEmpty()
    {
        var data = FactionWithByProducts();
        Assert.That(MineRates.Dict(data, "not-a-mineral", 1000), Is.Empty);
        Assert.That(MineRates.Dict(data, null, 1000), Is.Empty);
        Assert.That(MineRates.Dict(data, "", 1000), Is.Empty);
        Assert.That(MineRates.Dict(null, "iron", 1000), Is.Empty);
    }

    [Test]
    public void MineRateDict_UnknownByProduct_IsOmitted()
    {
        var data = FactionWithByProducts();
        data.CargoGoods.GetMineral("iron").ByProducts = new Dictionary<string, double>
        {
            ["not-a-mineral"] = 0.25,
            ["titanium"] = 0.1,
        };
        var rates = MineRates.Dict(data, "iron", 1000);
        Assert.That(rates.Keys, Is.EquivalentTo(new[] { "iron", "titanium" }));
        Assert.That(rates["titanium"], Is.EqualTo(100));
    }

    [Test]
    public void MineRateFactor_IsOnePlusKnownByProductFractions()
    {
        var data = FactionWithByProducts();
        Assert.That(MineRates.Factor(data, "iron"), Is.EqualTo(1));
        Assert.That(MineRates.Factor(data, "titanium"), Is.EqualTo(1.25));
        Assert.That(MineRates.Factor(data, "nickel"), Is.EqualTo(1.25).Within(1e-9));
        Assert.That(MineRates.Factor(data, "not-a-mineral"), Is.EqualTo(1));
    }

    [Test]
    public void DesignerInputs_MineralTypeIron_BuildsTheAtbFromMineRateDict()
    {
        var store = LoadWarp();
        var (faction, data) = Faction(store);
        SetByProducts(data);

        var techs = faction.GetDataBlob<FactionTechDB>();
        var designer = DesignerInputs.Build(
            data, techs, DropdownMineTemplate(),
            new[] { new DesignerInput("Mineral Type", StringValue: "iron") });

        ComponentDesigner.StartResearched = true;
        try
        {
            var design = designer.CreateDesign(faction);
            var rates = design.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick;
            Assert.That(rates.Keys, Is.EquivalentTo(new[] { "iron" }));
            Assert.That(rates["iron"], Is.EqualTo(1000));
            Assert.That(designer.ComponentDesignProperties["RateFactor"].Value, Is.EqualTo(1));
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }

    [Test]
    public void DesignerInputs_MineralTypeTitanium_IncludesTheIronByProduct()
    {
        var store = LoadWarp();
        var (faction, data) = Faction(store);
        SetByProducts(data);

        var techs = faction.GetDataBlob<FactionTechDB>();
        var designer = DesignerInputs.Build(
            data, techs, DropdownMineTemplate(),
            new[] { new DesignerInput("Mineral Type", StringValue: "titanium") });

        ComponentDesigner.StartResearched = true;
        try
        {
            var design = designer.CreateDesign(faction);
            var rates = design.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick;
            Assert.That(rates.Keys, Is.EquivalentTo(new[] { "titanium", "iron" }));
            Assert.That(rates["titanium"], Is.EqualTo(1000));
            Assert.That(rates["iron"], Is.EqualTo(250));
            Assert.That(designer.ComponentDesignProperties["RateFactor"].Value, Is.EqualTo(1.25));
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }

    /// <summary>
    /// Minimal local stand-in for Tweaker's dedicated-mine dropdown template (not in data yet).
    /// MiningAmount is a fixed 1000 so the atb numbers are easy to check.
    /// </summary>
    static ComponentTemplateBlueprint DropdownMineTemplate()
        => new()
        {
            UniqueID = "test-dedicated-mine",
            Name = "Test Dedicated Mine",
            Formulas = new Dictionary<string, string>
            {
                ["Description"] = "'A test mine that takes a mineral type.'",
                ["Mass"] = "1",
                ["Volume"] = "1",
                ["HTK"] = "1",
                ["CrewReq"] = "0",
                ["ResearchCost"] = "0",
                ["CreditCost"] = "0",
                ["BuildPointCost"] = "1",
            },
            ResourceCost = new Dictionary<string, string>(),
            ComponentType = "Facility",
            MountType = ComponentMountType.PlanetInstallation,
            CargoTypeID = "None",
            IndustryTypeID = "installation-construction",
            Properties = new List<ComponentTemplatePropertyBlueprint>
            {
                new()
                {
                    Name = "Mineral Type",
                    DescriptionFormula = "'The mineral this mine extracts.'",
                    GuiHint = GuiHint.GuiTextSelectionFormula,
                    DataDict = new Dictionary<string, string>
                    {
                        ["iron"] = "'iron'",
                        ["titanium"] = "'titanium'",
                        ["nickel"] = "'nickel'",
                    },
                    PropertyFormula = "'iron'",
                },
                new()
                {
                    Name = "MiningAmount",
                    DescriptionFormula = "'Kilograms per day before accessibility.'",
                    GuiHint = GuiHint.GuiTextDisplay,
                    PropertyFormula = "1000",
                },
                new()
                {
                    Name = "RateFactor",
                    DescriptionFormula = "''",
                    GuiHint = GuiHint.GuiTextDisplay,
                    PropertyFormula = "MineRateFactor(PropertyValue('Mineral Type'))",
                },
                new()
                {
                    Name = "MiningAmountDict",
                    DescriptionFormula = "''",
                    GuiHint = GuiHint.None,
                    PropertyFormula = "AtbConstrArgs(MineRateDict(PropertyValue('Mineral Type'), PropertyValue('MiningAmount')))",
                    AttributeType = "Pulsar4X.Industry.MineResourcesAtbDB",
                },
            },
        };

    // Test-local by-product table. Tweaker owns minerals.json; do not bake these into data here.
    static void SetByProducts(FactionDataStore data)
    {
        data.CargoGoods.GetMineral("titanium").ByProducts = new Dictionary<string, double> { ["iron"] = 0.25 };
        data.CargoGoods.GetMineral("nickel").ByProducts = new Dictionary<string, double>
        {
            ["copper"] = 0.25,
        };
        data.CargoGoods.GetMineral("rare-earth-elements").ByProducts =
            new Dictionary<string, double> { ["fissionables"] = 0.25 };
    }

    static FactionDataStore FactionWithByProducts()
    {
        var (_, data) = Faction(LoadWarp());
        SetByProducts(data);
        return data;
    }

    static ModDataStore LoadWarp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        return store;
    }

    static (Entity Faction, FactionDataStore Data) Faction(ModDataStore store)
    {
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "MineRateDict-" + Guid.NewGuid().ToString("N"), "MRD", 0);
        var data = faction.GetDataBlob<FactionInfoDB>().Data;
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
            data.Unlock(good);
        return (faction, data);
    }
}
