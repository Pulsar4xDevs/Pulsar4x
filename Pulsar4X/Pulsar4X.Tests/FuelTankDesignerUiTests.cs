using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// The fuel tank designer widget: the linked volume / radius pair drawn as one widget, the shell material comparison,
/// and the fuel capacity row. Covers the ImGui-free <see cref="DesignerWidgetHelper"/> the display draws from.
/// </summary>
[TestFixture]
public class FuelTankDesignerUiTests
{
    const string Template = "fuel-tank";

    static readonly string[] Labels =
        { "Stainless steel", "Aluminium", "Carbon fibre", "Mixed steel and aluminium (legacy fuel hold)",
          "Stainless steel, flat 4 mm (legacy tank)" };

    static (FactionDataStore Data, FactionTechDB Techs) Faction()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        var data = faction.GetDataBlob<FactionInfoDB>().Data;
        data.Unlock(Template);
        return (data, faction.GetDataBlob<FactionTechDB>());
    }

    static ComponentDesigner Designer(FactionDataStore data, FactionTechDB techs)
        => new ComponentDesigner(data.ComponentTemplates[Template], data, techs);

    // A template with a dropdown and sliders but no linked pair and no fuel storage, opened as MineDesignerDropdownTests does.
    static ComponentDesigner MineDesigner(FactionDataStore data, FactionTechDB techs)
    {
        data.Unlock("dedicated-mine");
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
            data.Unlock(good);
        return new ComponentDesigner(data.ComponentTemplates["dedicated-mine"], data, techs);
    }

    [Test]
    public void DefaultPair_VolumeIsTheInput_AndTheWidgetDrawsItWithRadius()
    {
        var (data, techs) = Faction();
        var designer = Designer(data, techs);
        var volume = designer.ComponentDesignProperties["Tank Volume"];
        var radius = designer.ComponentDesignProperties["Tank Radius"];

        Assert.That(volume.IsLinkDerived, Is.False);
        Assert.That(radius.IsLinkDerived, Is.True);
        Assert.That(DesignerWidgetHelper.TryGetLinkedPartner(designer, volume, out var partner), Is.True);
        Assert.That(partner, Is.SameAs(radius));
        Assert.That(DesignerWidgetHelper.LinkedPartnersDrawnEarlier(designer), Is.EquivalentTo(new[] { "Tank Radius" }),
            "radius is drawn with volume, not again on its own");
        Assert.That(DesignerWidgetHelper.LinkedLabel(volume), Is.EqualTo("Tank Volume (m^3), input"));
        Assert.That(DesignerWidgetHelper.LinkedLabel(radius), Is.EqualTo("Tank Radius (m), follows Tank Volume"));

        volume.SetValueFromInput(1000);
        Assert.That(radius.Value, Is.EqualTo(Math.Pow(3 * 1000 / (4 * Math.PI), 1.0 / 3)).Within(1e-9));
        Assert.That(radius.IsLinkDerived, Is.True);
        Assert.That(DesignerInputs.Extract(designer).Select(i => i.PropertyName),
            Has.Member("Tank Volume").And.No.Member("Tank Radius"));
    }

    [Test]
    public void SettingRadius_MakesItTheInput_AndVolumeFollows()
    {
        var (data, techs) = Faction();
        var designer = Designer(data, techs);
        var volume = designer.ComponentDesignProperties["Tank Volume"];
        var radius = designer.ComponentDesignProperties["Tank Radius"];

        radius.SetValueFromInput(5);
        Assert.That(radius.IsLinkDerived, Is.False);
        Assert.That(volume.IsLinkDerived, Is.True);
        Assert.That(volume.Value, Is.EqualTo(4.0 / 3 * Math.PI * 125).Within(1e-9));
        Assert.That(DesignerWidgetHelper.LinkedLabel(radius), Is.EqualTo("Tank Radius (m), input"));
        Assert.That(DesignerWidgetHelper.LinkedLabel(volume), Is.EqualTo("Tank Volume (m^3), follows Tank Radius"));
        Assert.That(DesignerWidgetHelper.LinkedPartnersDrawnEarlier(designer), Is.EquivalentTo(new[] { "Tank Radius" }),
            "the widget stays in property order whichever side is the input");

        var inputs = DesignerInputs.Extract(designer);
        Assert.That(inputs.Select(i => i.PropertyName), Has.Member("Tank Radius").And.No.Member("Tank Volume"));
        Assert.That(inputs.Single(i => i.PropertyName == "Tank Radius").NumericValue, Is.EqualTo(5));
    }

    [Test]
    public void AnUnlinkedSlider_HasNoPartner()
    {
        var (data, techs) = Faction();
        var mine = MineDesigner(data, techs);
        Assert.That(DesignerWidgetHelper.LinkedPartnersDrawnEarlier(mine), Is.Empty);
        foreach (var property in mine.ComponentDesignProperties.Values)
            Assert.That(DesignerWidgetHelper.TryGetLinkedPartner(mine, property, out _), Is.False, property.Name);
    }

    [Test]
    public void ShellMaterialOptions_AreListedInTableOrder_WithDistinctStats()
    {
        var (data, techs) = Faction();
        var designer = Designer(data, techs);
        designer.ComponentDesignProperties["Tank Volume"].SetValueFromInput(1000);
        var inputs = DesignerInputs.Extract(designer);
        long massBefore = designer.MassValue;

        var options = DesignerInputs.OptionStats(data, techs, data.ComponentTemplates[Template], inputs, "Shell Material");

        Assert.That(designer.MassValue, Is.EqualTo(massBefore), "the live designer is not changed");
        Assert.That(options.Select(o => o.Label), Is.EqualTo(Labels));
        Assert.That(options.Select(o => o.Value),
            Is.EqualTo(new[] { "stainless-steel", "aluminium", "carbon-fibre", "legacy-fuel-hold", "legacy-stainless-tank" }));
        Assert.That(options.Select(o => o.Volume), Is.All.EqualTo(1000));
        Assert.That(options.Select(o => o.Mass).Distinct().Count(), Is.EqualTo(5));
        Assert.That(options.Select(o => o.BuildPoints).Distinct().Count(), Is.EqualTo(5));
        Assert.That(options.Select(o => (o.DisplayStats["Shell Thickness"], o.DisplayStats["Shell Density"],
                o.DisplayStats["Shell Areal Mass"], o.DisplayStats["Build Points per kg"]))
            .Distinct().Count(), Is.EqualTo(5), "each material has its own shell");
        Assert.That(DesignerWidgetHelper.OptionsDiffer(options), Is.True);

        var rows = DesignerWidgetHelper.OptionRows(options, designer.ComponentDesignProperties["Shell Material"].SelectedDictionaryKey,
            ComponentUpgradeHelper.DisplayUnits(designer), id => "<" + id + ">");
        Assert.That(rows.Select(r => r.Label), Is.EqualTo(Labels));
        Assert.That(rows.Where(r => r.Selected).Select(r => r.Label), Is.EqualTo(new[] { "Stainless steel" }));
        Assert.That(rows[0].Mass, Is.EqualTo(Stringify.Mass(options[0].Mass)));
        Assert.That(rows[0].Cost, Is.EqualTo(options[0].CreditCost.ToString(Styles.IntFormat)));
        Assert.That(rows[0].BuildPoints, Is.EqualTo(options[0].BuildPoints.ToString(Styles.IntFormat)));
        Assert.That(rows[0].Details, Does.Contain("Shell Density: ").And.Contain("kg/m^3"));
        Assert.That(rows[0].Details, Does.Contain("<stainless-steel>: ").And.Not.Contain("<aluminium>"));
        Assert.That(rows[3].Details, Does.Contain("<stainless-steel>: ").And.Contain("<aluminium>: "));
    }

    [Test]
    public void PickingAMaterial_MovesTheSelectedRow()
    {
        var (data, techs) = Faction();
        var designer = Designer(data, techs);
        var shell = designer.ComponentDesignProperties["Shell Material"];
        shell.SetValueFromDictionaryExpression("Carbon fibre");
        shell.SyncListSelectionFromFormula();
        Assert.That(shell.ListSelection, Is.EqualTo(2));

        var options = DesignerInputs.OptionStats(data, techs, data.ComponentTemplates[Template], DesignerInputs.Extract(designer), "Shell Material");
        var rows = DesignerWidgetHelper.OptionRows(options, shell.SelectedDictionaryKey, new Dictionary<string, string>(), id => id);
        Assert.That(rows.Where(r => r.Selected).Select(r => r.Label), Is.EqualTo(new[] { "Carbon fibre" }));
        Assert.That(options[2].Mass, Is.EqualTo(designer.MassValue), "the carbon row is the live design");
    }

    [Test]
    public void OptionsThatCostTheSame_GetNoComparison()
    {
        var same = new Dictionary<string, long> { ["iron"] = 10 };
        var display = new Dictionary<string, double>();
        var options = new List<DesignerOptionStats>
        {
            new("A", "a", 100, 5, 20, 3, same, display),
            new("B", "b", 100, 5, 20, 3, new Dictionary<string, long> { ["iron"] = 10 }, display),
        };
        Assert.That(DesignerWidgetHelper.OptionsDiffer(options), Is.False);

        options.Add(new("C", "c", 100, 5, 20, 3, new Dictionary<string, long> { ["copper"] = 10 }, display));
        Assert.That(DesignerWidgetHelper.OptionsDiffer(options), Is.True, "a different resource is a difference");
        Assert.That(DesignerWidgetHelper.OptionsDiffer(options.Take(1).ToList()), Is.False);
    }

    // Playtest 10 Dec 2026: a carbon fibre tank's resource list threw KeyNotFoundException before Composite Materials.
    [Test]
    public void ALockedResourceCost_HasAName_AndAnUnknownIdShowsTheId()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        var info = faction.GetDataBlob<FactionInfoDB>();
        info.Data.Unlock(Template);
        Assume.That(info.Data.CargoGoods.GetAny("carbon-fibre"), Is.Null, "carbon-fibre is locked at the start");
        Assume.That(info.Data.LockedCargoGoods.GetAny("carbon-fibre"), Is.Not.Null);

        var designer = new ComponentDesigner(info.Data.ComponentTemplates[Template], info.Data,
            faction.GetDataBlob<FactionTechDB>());
        var shell = designer.ComponentDesignProperties["Shell Material"];
        shell.SetValueFromDictionaryExpression("Carbon fibre");
        shell.SyncListSelectionFromFormula();
        designer.EvalAll();
        Assert.That(designer.ResourceCostValues.Keys, Has.Member("carbon-fibre"));

        foreach (var id in designer.ResourceCostValues.Keys)
            Assert.That(DesignerWidgetHelper.FindGood(info, id), Is.Not.Null, id);
        Assert.That(DesignerWidgetHelper.GoodName(info, "carbon-fibre"),
            Is.EqualTo(info.Data.LockedCargoGoods.GetAny("carbon-fibre")!.Name));
        Assert.That(DesignerWidgetHelper.FindGood(info, "no-such-good"), Is.Null);
        Assert.That(DesignerWidgetHelper.GoodName(info, "no-such-good"), Is.EqualTo("no-such-good"));
    }

    // Playtest 10 Dec 2026: the shell material dropdown listed carbon fibre before Composite Materials, and the
    // legacy shells for new designs.
    [Test]
    public void CarbonFibre_IsHiddenBeforeCompositeMaterials_AndShownAfter()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(created, Is.Not.Null);
        var player = created!.Value.faction;
        var data = player.GetDataBlob<FactionInfoDB>().Data;
        var techs = player.GetDataBlob<FactionTechDB>();
        var template = data.ComponentTemplates[Template];
        Assume.That(data.LockedCargoGoods.Contains("carbon-fibre"), Is.True, "carbon fibre is locked at the start");

        var shell = Designer(data, techs).ComponentDesignProperties["Shell Material"];
        Assert.That(DesignerWidgetHelper.VisibleOptions(data, template, shell, null),
            Is.EqualTo(new[] { "Stainless steel", "Aluminium" }), "no carbon fibre, no legacy shells");
        Assert.That(DesignerWidgetHelper.FallbackOption(template, shell, new[] { "Stainless steel", "Aluminium" }), Is.Null,
            "the default is listed");

        data.IncrementTechLevel("tech-composite-materials");
        shell = Designer(data, techs).ComponentDesignProperties["Shell Material"];
        Assert.That(DesignerWidgetHelper.VisibleOptions(data, template, shell, null),
            Is.EqualTo(new[] { "Stainless steel", "Aluminium", "Carbon fibre" }));
    }

    [Test]
    public void ALegacyShell_IsListedOnlyForTheDesignThatUsesIt_AndAHiddenSelectionFallsBackToTheDefault()
    {
        var (data, techs) = Faction();
        data.Unlock("stainless-steel");
        data.Unlock("aluminium");
        var template = data.ComponentTemplates[Template];
        var designer = Designer(data, techs);
        var shell = designer.ComponentDesignProperties["Shell Material"];
        shell.SetValueFromDictionaryExpression(Labels[3]);
        Assume.That(shell.ResultAsString, Is.EqualTo("legacy-fuel-hold"));

        var edited = DesignerWidgetHelper.VisibleOptions(data, template, shell, "legacy-fuel-hold");
        Assert.That(edited, Is.EqualTo(new[] { "Stainless steel", "Aluminium", Labels[3] }),
            "an old fuel hold keeps its own shell, not the other legacy one");
        Assert.That(DesignerWidgetHelper.FallbackOption(template, shell, edited), Is.Null);

        var fresh = DesignerWidgetHelper.VisibleOptions(data, template, shell, null);
        Assert.That(fresh, Is.EqualTo(new[] { "Stainless steel", "Aluminium" }));
        Assert.That(DesignerWidgetHelper.FallbackOption(template, shell, fresh), Is.EqualTo("Stainless steel"));
        Assert.That(DesignerWidgetHelper.FallbackOption(template, shell, new[] { "Aluminium" }), Is.EqualTo("Aluminium"),
            "the first listed when the default is hidden too");
    }

    [Test]
    public void FuelCapacity_IsTheTankVolume_FromAFreshDesigner()
    {
        var (data, techs) = Faction();
        var designer = Designer(data, techs);
        Assert.That(DesignerWidgetHelper.TryGetFuelCapacity(designer, out double capacity), Is.True);
        Assert.That(capacity, Is.EqualTo(2500));

        designer.ComponentDesignProperties["Tank Radius"].SetValueFromInput(3);
        Assert.That(DesignerWidgetHelper.TryGetFuelCapacity(designer, out capacity), Is.True);
        Assert.That(capacity, Is.EqualTo(designer.VolumeM3Value));
        Assert.That(capacity, Is.EqualTo(4.0 / 3 * Math.PI * 27).Within(1e-9));

        Assert.That(DesignerWidgetHelper.TryGetFuelCapacity(MineDesigner(data, techs), out _), Is.False);
    }
}
