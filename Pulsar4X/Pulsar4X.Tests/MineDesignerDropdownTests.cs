using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Energy;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// The dedicated-mine Mineral Type dropdown stores mineral UniqueIDs (strings). The designer
/// used to read that property through <c>Value</c> / <c>DResult</c>, which only accepts numbers,
/// and crashed as soon as the window drew. This test walks the same getters the client uses.
/// </summary>
[TestFixture]
public class MineDesignerDropdownTests
{
    // Every ore but hydrocarbons and water ice also brings up regolith (regolith by-product, Jon 9 Dec 2026).
    static readonly Dictionary<string, string[]> ByProducts = new()
    {
        ["iron"] = new[] { "regolith" },
        ["aluminium"] = new[] { "regolith" },
        ["copper"] = new[] { "regolith" },
        ["titanium"] = new[] { "iron", "regolith" },
        ["lithium"] = new[] { "regolith" },
        ["chromium"] = new[] { "regolith" },
        ["fissionables"] = new[] { "regolith" },
        ["silicon"] = new[] { "regolith" },
        ["graphite"] = new[] { "regolith" },
        ["tungsten"] = new[] { "regolith" },
        ["nickel"] = new[] { "copper", "cobalt", "regolith" },
        ["rare-earth-elements"] = new[] { "fissionables", "regolith" },
    };

    [Test]
    public void Designer_ReadsEveryGuiHint_AndChangingMineralUpdatesRates()
    {
        var (designer, type) = OpenMineDesigner();

        Assert.That(type.GuiHint, Is.EqualTo(GuiHint.GuiTextSelectionFormula));
        Assert.That(() => type.Value, Throws.Exception
            .With.Message.Contains("System.String is not double or int"),
            "Value / DResult is the getter that crashed the designer; ResultAsString is the safe one");

        Assert.DoesNotThrow(() => ReadDesignerFrame(designer));
        Assert.That(type.ResultAsString, Is.EqualTo("iron"));
        Assert.That(type.SelectedDictionaryKey, Is.EqualTo("Iron"));
        Assert.That(type.ListSelection, Is.EqualTo(IndexOf(type, "Iron")));

        var options = type.GuidDictionary.Keys.ToArray();
        Assert.That(options, Is.Not.Empty);

        foreach (var label in options)
        {
            type.SetValueFromDictionaryExpression(label);
            Assert.DoesNotThrow(() => ReadDesignerFrame(designer), label);

            string mineralId = type.ResultAsString;
            Assert.That(mineralId, Is.Not.Empty, label);
            Assert.That(type.SelectedDictionaryKey, Is.EqualTo(label));
            Assert.That(type.ListSelection, Is.EqualTo(IndexOf(type, label)), label);
            Assert.That(type.ValueString, Is.EqualTo(mineralId));

            var rates = designer.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick;
            Assert.That(rates.ContainsKey(mineralId), Is.True, label);
            Assert.That(rates[mineralId], Is.EqualTo(22500), label + " main rate");

            var expectedKeys = new List<string> { mineralId };
            if (ByProducts.TryGetValue(mineralId, out var byProducts))
            {
                expectedKeys.AddRange(byProducts);
                foreach (var byProduct in byProducts)
                    Assert.That(rates[byProduct], Is.EqualTo(5625), label + " " + byProduct);
            }
            Assert.That(rates.Keys, Is.EquivalentTo(expectedKeys), label);

            double total = rates.Values.Sum();
            Assert.That(designer.GetAttribute<PowerConsumerAtb>().Draw_kW,
                Is.EqualTo(total * 1.0 / 24).Within(1e-6), label + " power");

            var extracted = DesignerInputs.Extract(designer);
            var mineralInput = extracted.Single(i => i.PropertyName == "Mineral Type");
            Assert.That(mineralInput.StringValue, Is.EqualTo(mineralId), label + " extract");
        }
    }

    [Test]
    public void Designer_ReloadedNickelDesign_SelectsTheNickelOption()
    {
        var (faction, data, store) = LoadFaction();
        data.Unlock("dedicated-mine");
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = DesignerInputs.Build(data, techs, store.ComponentTemplates["dedicated-mine"],
            new[] { new DesignerInput("Mineral Type", StringValue: "Nickel (copper, cobalt by-products)") });

        var type = designer.ComponentDesignProperties["Mineral Type"];
        Assert.DoesNotThrow(() => ReadDesignerFrame(designer));
        Assert.That(type.ResultAsString, Is.EqualTo("nickel"));
        Assert.That(type.SelectedDictionaryKey, Is.EqualTo("Nickel (copper, cobalt by-products)"));
        Assert.That(type.ListSelection, Is.EqualTo(IndexOf(type, "Nickel (copper, cobalt by-products)")));
        Assert.That(type.ListSelection, Is.Not.EqualTo(0), "must not stay on the default Iron row");
    }

    static void ReadDesignerFrame(ComponentDesigner designer)
    {
        foreach (var property in designer.ComponentDesignProperties.Values)
            ComponentDesignDisplay.ReadGuiHintValues(property);

        _ = designer.MassValue;
        _ = designer.VolumeM3Value;
        _ = designer.CrewReqValue;
        _ = designer.CreditCostValue;
        // Attributes are only built once SetValueFromDictionaryExpression (or SetAttributes)
        // has run, so a first paint of a new template must not require them.
        designer.TryGetAttribute<MineResourcesAtbDB>(out _);
        designer.TryGetAttribute<PowerConsumerAtb>(out _);
    }

    static int IndexOf(ComponentDesignProperty type, string key)
    {
        int i = 0;
        foreach (var kvp in type.GuidDictionary)
        {
            if (kvp.Key == key)
                return i;
            i++;
        }
        return -1;
    }

    static (ComponentDesigner Designer, ComponentDesignProperty MineralType) OpenMineDesigner()
    {
        var (faction, data, store) = LoadFaction();
        data.Unlock("dedicated-mine");
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(store.ComponentTemplates["dedicated-mine"], data,
            factionTechDB);
        return (designer, designer.ComponentDesignProperties["Mineral Type"]);
    }

    static (Entity Faction, FactionDataStore Data, ModDataStore Store) LoadFaction()
    {
        var store = new ModDataStore();
        var loader = new ModLoader();
        loader.LoadModManifest("Data/basemod/modInfo.json", store);
        loader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "MineDropdown", "MD", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
            data.Unlock(good);
        return (faction, data, store);
    }
}
