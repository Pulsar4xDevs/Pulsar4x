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

    static readonly string[] Labels = { "Stainless steel", "Aluminium", "Carbon fibre" };

    static (FactionDataStore Data, FactionTechDB Techs) Faction()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock(Template);
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        return (data, factionTechDB);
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
        Assert.That(radius.Value, Is.EqualTo(Math.Pow(1000 / (2 * Math.PI * 1.5), 1.0 / 3)).Within(1e-9), "the cylinder's inner radius at aspect 1.5");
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
        Assert.That(volume.Value, Is.EqualTo(2 * Math.PI * 1.5 * 125).Within(1e-9), "Pi r^2 L, L = 1.5 * 2r");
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
            Is.EqualTo(new[] { "stainless-steel", "aluminium", "carbon-fibre" }));
        Assert.That(options.Select(o => o.Volume), Is.All.EqualTo(1000 / Math.Pow(0.96, 3)).Within(1e-6), "1000 m^3 held, with the wall allowance round it");
        Assert.That(options.Select(o => o.Mass).Distinct().Count(), Is.EqualTo(3));
        Assert.That(options.Select(o => o.BuildPoints).Distinct().Count(), Is.EqualTo(3));
        Assert.That(options.Select(o => (o.DisplayStats["Shell Thickness"], o.DisplayStats["Shell Density"],
                o.DisplayStats["Build Points per kg"]))
            .Distinct().Count(), Is.EqualTo(3), "each material has its own shell");
        Assert.That(DesignerWidgetHelper.OptionsDiffer(options), Is.True);

        var rows = DesignerWidgetHelper.OptionRows(options, designer.ComponentDesignProperties["Shell Material"].SelectedDictionaryKey,
            ComponentUpgradeHelper.DisplayUnits(designer), id => "<" + id + ">");
        Assert.That(rows.Select(r => r.Label), Is.EqualTo(Labels));
        Assert.That(rows.Where(r => r.Selected).Select(r => r.Label), Is.EqualTo(new[] { "Stainless steel" }));
        Assert.That(rows[0].Mass, Is.EqualTo(Stringify.Mass(options[0].Mass)));
        Assert.That(rows[0].Cost, Is.EqualTo(options[0].CreditCost.ToString(Styles.IntFormat)));
        Assert.That(rows[0].BuildPoints, Is.EqualTo(options[0].BuildPoints.ToString(Styles.IntFormat)));
        Assert.That(rows[0].Details, Does.Contain("Shell Density: ").And.Contain("kg/m^3"));
        Assert.That(rows[0].Details, Does.Contain("<pressure-vessel>: ").And.Not.Contain("<light-structure>"));
        Assert.That(rows[1].Details, Does.Contain("<light-structure>: ").And.Not.Contain("<pressure-vessel>"));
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
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.Data.Unlock(Template);
        Assume.That(info.Data.CargoGoods.GetAny("carbon-fibre"), Is.Null, "carbon-fibre is locked at the start");
        Assume.That(info.Data.LockedCargoGoods.GetAny("carbon-fibre"), Is.Not.Null);

        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionFactionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(info.Data.ComponentTemplates[Template], info.Data,
            factionFactionTechDB);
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

    // Playtest 10 Dec 2026: the shell material dropdown listed carbon fibre before Composite Materials.
    [Test]
    public void CarbonFibre_IsHiddenBeforeCompositeMaterials_AndShownAfter()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(created, Is.Not.Null);
        var player = created!.Value.faction;
        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = playerFactionInfoDB.Data;
        if (!player.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var template = data.ComponentTemplates[Template];
        Assume.That(data.LockedCargoGoods.Contains("carbon-fibre"), Is.True, "carbon fibre is locked at the start");

        var shell = Designer(data, techs).ComponentDesignProperties["Shell Material"];
        Assert.That(DesignerWidgetHelper.VisibleOptions(data, shell, null),
            Is.EqualTo(new[] { "Stainless steel", "Aluminium" }), "no carbon fibre");
        Assert.That(DesignerWidgetHelper.FallbackOption(template, shell, new[] { "Stainless steel", "Aluminium" }), Is.Null,
            "the default is listed");

        data.IncrementTechLevel("tech-composite-materials");
        shell = Designer(data, techs).ComponentDesignProperties["Shell Material"];
        Assert.That(DesignerWidgetHelper.VisibleOptions(data, shell, null), Is.EqualTo(Labels));
    }

    [Test]
    public void ALockedShell_IsListedOnlyForTheDesignThatUsesIt_AndAHiddenSelectionFallsBackToTheDefault()
    {
        var (data, techs) = Faction();
        data.Unlock("stainless-steel");
        data.Unlock("aluminium");
        Assume.That(data.LockedCargoGoods.Contains("carbon-fibre"), Is.True);
        var template = data.ComponentTemplates[Template];
        var designer = Designer(data, techs);
        var shell = designer.ComponentDesignProperties["Shell Material"];
        shell.SetValueFromDictionaryExpression("Carbon fibre");

        var edited = DesignerWidgetHelper.VisibleOptions(data, shell, "carbon-fibre");
        Assert.That(edited, Is.EqualTo(Labels), "a carbon tank being edited keeps its own shell");
        Assert.That(DesignerWidgetHelper.FallbackOption(template, shell, edited), Is.Null);

        var fresh = DesignerWidgetHelper.VisibleOptions(data, shell, null);
        Assert.That(fresh, Is.EqualTo(new[] { "Stainless steel", "Aluminium" }));
        Assert.That(DesignerWidgetHelper.FallbackOption(template, shell, fresh), Is.EqualTo("Stainless steel"));
        Assert.That(DesignerWidgetHelper.FallbackOption(template, shell, new[] { "Aluminium" }), Is.EqualTo("Aluminium"),
            "the first listed when the default is hidden too");
    }

    // Ship designer 1222b: the length-over-diameter slider.
    [Test]
    public void AspectRatio_KeepsTheVolume_WhileItSetsTheLengthAndDiameter()
    {
        var (data, techs) = Faction();
        var designer = Designer(data, techs);
        var aspect = designer.ComponentDesignProperties["Tank Aspect Ratio"];
        Assert.That(aspect.Value, Is.EqualTo(1.5), "the default keeps the tank's old proportions (envelope aspect 1.5)");
        Assert.That(data.ComponentTemplates[Template].Shape!.Envelope.Aspect, Is.EqualTo(1.5));
        double volume = designer.VolumeM3Value;
        double lastLength = 0, lastDiameter = double.MaxValue;
        foreach (double a in new[] { 0.5, 1, 1.5, 3, 6 })
        {
            aspect.SetValueFromInput(a);
            designer.EvalAll();
            Assert.That(designer.VolumeM3Value, Is.EqualTo(volume).Within(1e-6 * volume), $"aspect {a}: the tank takes the same room");
            double d = designer.ComponentDesignProperties["Tank Diameter"].Value, l = designer.ComponentDesignProperties["Tank Length"].Value;
            Assert.That(l / d, Is.EqualTo(a).Within(1e-9));
            Assert.That(Math.PI * d * d / 4 * l, Is.EqualTo(volume).Within(1e-6 * volume), "V = Pi r^2 L");
            Assert.That(l, Is.GreaterThan(lastLength), "longer");
            Assert.That(d, Is.LessThan(lastDiameter), "and slimmer");
            (lastLength, lastDiameter) = (l, d);
        }
    }

    // Playtest 1223: the aspect slider moves the radius slider. The radius is the cylinder's inner radius, so it stays the
    // Tank Diameter display less the wall, and the mass goes by the volume alone.
    [Test]
    public void AspectRatio_MovesTheRadiusSlider_WhileTheVolumeIsTheInput()
    {
        var (data, techs) = Faction();
        var designer = Designer(data, techs);
        var volume = designer.ComponentDesignProperties["Tank Volume"];
        var radius = designer.ComponentDesignProperties["Tank Radius"];
        var aspect = designer.ComponentDesignProperties["Tank Aspect Ratio"];
        long mass = designer.MassValue;
        double lastRadius = double.MaxValue;
        foreach (double a in new[] { 0.5, 1.5, 3, 6 })
        {
            aspect.SetValueFromInput(a);
            designer.EvalAll();
            Assert.That(volume.Value, Is.EqualTo(2500), $"aspect {a}: the volume input is kept");
            Assert.That(radius.IsLinkDerived, Is.True);
            Assert.That(radius.Value, Is.EqualTo(Math.Pow(2500 / (2 * Math.PI * a), 1.0 / 3)).Within(1e-9), "V = Pi r^2 * a * 2r");
            Assert.That(radius.Value, Is.LessThan(lastRadius), "a longer tank is slimmer");
            Assert.That(2 * radius.Value / designer.ComponentDesignProperties["Tank Diameter"].Value, Is.EqualTo(1 - 2 * 0.02).Within(1e-9),
                "the inner diameter is the outer one less the 2 % wall each side");
            radius.SetMax();
            Assert.That(radius.MaxValue, Is.EqualTo(Math.Pow(1e6 / (2 * Math.PI * a), 1.0 / 3)).Within(1e-9),
                "the radius track ends at the largest volume");
            Assert.That(designer.MassValue, Is.EqualTo(mass), "the shape does not change the mass");
            lastRadius = radius.Value;
        }
    }

    [Test]
    public void AspectRatio_KeepsTheRadius_WhileTheRadiusIsTheInput()
    {
        var (data, techs) = Faction();
        var designer = Designer(data, techs);
        var volume = designer.ComponentDesignProperties["Tank Volume"];
        var radius = designer.ComponentDesignProperties["Tank Radius"];
        var aspect = designer.ComponentDesignProperties["Tank Aspect Ratio"];
        radius.SetValueFromInput(4);
        aspect.SetValueFromInput(3);
        designer.EvalAll();
        Assert.That(radius.Value, Is.EqualTo(4));
        Assert.That(volume.Value, Is.EqualTo(2 * Math.PI * 3 * 64).Within(1e-9), "a longer tank of that radius holds more");
        Assert.That(designer.VolumeM3Value, Is.EqualTo(volume.Value / Math.Pow(1 - 2 * 0.02, 3)).Within(1e-6));

        // Saved and replayed (radius before aspect, in property order), it comes back the same.
        var rebuilt = DesignerInputs.Build(data, techs, data.ComponentTemplates[Template], DesignerInputs.Extract(designer));
        Assert.That(rebuilt.ComponentDesignProperties["Tank Volume"].Value, Is.EqualTo(volume.Value).Within(1e-9));
        Assert.That(rebuilt.MassValue, Is.EqualTo(designer.MassValue));
    }

    [Test]
    public void AspectRatio_IsHeldToItsBounds_InTheShape()
    {
        var (data, _) = Faction();
        var shape = data.ComponentTemplates[Template].Shape!;
        Assert.That(shape.Envelope.AspectProperty, Is.EqualTo("Tank Aspect Ratio"));
        Assert.That(Pulsar4X.Ships.Shapes.ShapeDrives.AspectOf(shape, _ => 100), Is.EqualTo(6), "max");
        Assert.That(Pulsar4X.Ships.Shapes.ShapeDrives.AspectOf(shape, _ => 0.1), Is.EqualTo(0.5), "min");
        Assert.That(Pulsar4X.Ships.Shapes.ShapeDrives.AspectOf(shape, _ => 3), Is.EqualTo(3));
        Assert.That(Pulsar4X.Ships.Shapes.ShapeDrives.AspectOf(shape, _ => null), Is.EqualTo(1.5), "a saved tank without the property: the default");
        Assert.That(Pulsar4X.Ships.Shapes.ShapeDrives.AspectOf(shape, null), Is.EqualTo(1.5));
        var resolved = Pulsar4X.Ships.Shapes.ShapeDrives.Resolve(shape, _ => 4);
        Assert.That(resolved.Envelope.Aspect, Is.EqualTo(4));
        Assert.That(resolved.Envelope.AspectProperty, Is.Null, "resolved once");
        Assert.That(shape.Envelope.Aspect, Is.EqualTo(1.5), "the template is not changed");
    }

    [Test]
    public void TheShipLayout_UsesTheShapedTank_LongAndSlimOrSquatAndWide()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionFactionInfoDB.Data;
        data.Unlock(Template);
        Pulsar4X.Components.ComponentDesign Tank(double aspect)
        {
            var blueprint = new Pulsar4X.Blueprints.ComponentDesignBlueprint
            {
                UniqueID = "tank-aspect-" + aspect, Name = "tank " + aspect, TemplateId = Template,
                Properties = new()
                {
                    new Pulsar4X.Blueprints.ComponentDesignBlueprint.Property { Key = "Tank Volume", Value = new Newtonsoft.Json.Linq.JValue(2500.0) },
                    new Pulsar4X.Blueprints.ComponentDesignBlueprint.Property { Key = "Tank Aspect Ratio", Value = new Newtonsoft.Json.Linq.JValue(aspect) },
                },
            };
            ComponentDesigner.StartResearched = true;
            try { return Pulsar4X.Engine.Factories.ComponentDesignFromJson.Create(faction, data, blueprint); }
            finally { ComponentDesigner.StartResearched = false; }
        }
        var squat = Tank(0.5);
        var slender = Tank(6);
        Assert.That(squat.VolumePerUnit, Is.EqualTo(slender.VolumePerUnit), "one volume");
        var (sl, sw, sh) = Pulsar4X.Ships.ShipDesignLayout.OwnSizeOf(squat, store);
        var (ll, lw, lh) = Pulsar4X.Ships.ShipDesignLayout.OwnSizeOf(slender, store);
        Assert.That(sl / sw, Is.EqualTo(0.5).Within(1e-6), "the squat tank's plan footprint");
        Assert.That(ll / lw, Is.EqualTo(6).Within(1e-6), "the slender tank's");
        Assert.That(ll, Is.GreaterThan(sl), "longer along the spine");
        Assert.That(lw, Is.LessThan(sw), "and narrower");
        Assert.That(lh, Is.LessThan(sh), "a round tank: as tall as it is wide");
        var input = Pulsar4X.Ships.ShipDesignLayout.SlotInput("s1", slender, store);
        Assert.That((input.LengthM, input.WidthM), Is.EqualTo((ll, lw)), "the layout solver lays it out at that size");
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
        Assert.That(capacity, Is.EqualTo(2 * Math.PI * 1.5 * 27).Within(1e-9), "the space inside the shell (3 m inner radius)");
        Assert.That(designer.VolumeM3Value, Is.GreaterThan(capacity), "all-in-3d phase B: the tank takes more room than it holds");

        Assert.That(DesignerWidgetHelper.TryGetFuelCapacity(MineDesigner(data, techs), out _), Is.False);
    }
}
