using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The two fuel tank templates (fuel-cargo-hold, stainless-steel-fuel-tank) are one "fuel-tank" template with linked
/// volume and radius inputs and a shell material dropdown. Designs that name an old id load with the numbers the old
/// templates gave (captured from the old templates before the merge).
/// </summary>
[TestFixture]
public class FuelTankMergeTests
{
    const string Template = "fuel-tank";

    static ModDataStore WarpTechStore()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        return store;
    }

    static (Game game, Entity faction, FactionDataStore data) Faction()
    {
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, WarpTechStore());
        var faction = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        var data = faction.GetDataBlob<FactionInfoDB>().Data;
        data.Unlock(Template);
        return (game, faction, data);
    }

    static ComponentDesign Create(Entity faction, FactionDataStore data, ComponentDesignBlueprint blueprint)
    {
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(faction, data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    static ComponentDesignBlueprint Blueprint(string id, string templateId, params (string key, JToken value)[] properties)
        => new ComponentDesignBlueprint
        {
            UniqueID = id,
            Name = id,
            TemplateId = templateId,
            Properties = properties.Select(p => new ComponentDesignBlueprint.Property { Key = p.key, Value = p.value }).ToList(),
        };

    // The testing scenario does not load as a scenario on its own (its theme is missing), so its design file is read directly.
    static ComponentDesignBlueprint TestingScenarioDesign(string id)
        => JArray.Parse(File.ReadAllText("Data/scenarios/testing/componentDesigns.json"))
            .Select(t => t["Payload"]!.ToObject<ComponentDesignBlueprint>()!)
            .Single(d => d.UniqueID == id);

    // Old stainless-steel-fuel-tank numbers: volume input, mass, build points. Credits = mass, stainless steel = mass.
    [TestCase("warp-tech-start", "default-design-fuel-farm-5000k", 1000000, 1547025, 154702)]
    [TestCase("warp-tech-start", "default-design-fuel-tank-1000", 1000, 15461, 1546)]
    [TestCase("warp-tech-start", "default-design-fuel-tank-1500", 1500, 20261, 2026)]
    [TestCase("warp-tech-start", "default-design-fuel-tank-3000", 3000, 32167, 3216)]
    [TestCase("testing", "default-design-fuel-tank-25", 25, 1319, 131)]
    [TestCase("testing", "default-design-fuel-tank-50", 50, 2096, 209)]
    [TestCase("testing", "default-design-fuel-tank-135", 135, 4066, 406)]
    [TestCase("testing", "default-design-fuel-tank-450", 450, 9077, 907)]
    public void ScenarioStainlessTankDesigns_KeepTheirNumbers(string scenario, string designId, double volume, long mass, long buildPoints)
    {
        var blueprint = scenario == "testing" ? TestingScenarioDesign(designId) : WarpTechStore().ComponentDesigns[designId];
        Assert.That(blueprint.TemplateId, Is.EqualTo("stainless-steel-fuel-tank"), "the scenario JSON still names the old id");

        var (_, faction, data) = Faction();
        var design = Create(faction, data, blueprint);

        Assert.That(design.TemplateID, Is.EqualTo(Template));
        AssertTank(design, mass, volume, (int)mass, buildPoints, new Dictionary<string, long> { ["stainless-steel"] = mass });
    }

    [Test]
    public void OldStainlessTankDesign_WithNoProperties_IsTheOldDefault()
    {
        var (_, faction, data) = Faction();
        var design = Create(faction, data, Blueprint("steel-default", "stainless-steel-fuel-tank"));
        AssertTank(design, 28484, 2500, 28484, 2848, new Dictionary<string, long> { ["stainless-steel"] = 28484 });
    }

    // Old fuel-cargo-hold numbers: radius input (null = the old default 8 m), mass (= credits = build points), volume,
    // stainless steel, aluminium. No fuel hold design JSON exists in the repo data, so these name the old id directly.
    [TestCase(null, 18899, 2144.660584850632, 14174, 4724)]
    [TestCase(1.0, 295, 4.1887902047863905, 221, 73)]
    [TestCase(3.0, 2657, 113.09733552923254, 1992, 664)]
    [TestCase(12.5, 46142, 8181.230868723419, 34606, 11535)]
    [TestCase(40.0, 472495, 268082.573106329, 354371, 118123)]
    [TestCase(62.0, 1135170, 998305.9919263308, 851377, 283792)]
    public void OldFuelHoldDesigns_KeepTheirNumbers(double? radius, long mass, double volume, long stainless, long aluminium)
    {
        var (_, faction, data) = Faction();
        var blueprint = radius == null
            ? Blueprint("hold", "fuel-cargo-hold")
            : Blueprint("hold", "fuel-cargo-hold", ("Tank Radius", new JValue(radius.Value)));
        var design = Create(faction, data, blueprint);

        Assert.That(design.TemplateID, Is.EqualTo(Template));
        AssertTank(design, mass, volume, (int)mass, mass,
            new Dictionary<string, long> { ["stainless-steel"] = stainless, ["aluminium"] = aluminium });
        Assert.That(design.TemplatePropertyValues.Select(p => p.propName), Has.Member("Tank Radius").And.No.Member("Tank Volume"),
            "the radius stays the input");
    }

    static void AssertTank(ComponentDesign design, long mass, double volume, int credits, long buildPoints, Dictionary<string, long> resources)
    {
        Assert.That(design.MassPerUnit, Is.EqualTo(mass));
        Assert.That(design.VolumePerUnit, Is.EqualTo(volume));
        var storage = design.GetAttribute<CargoStorageAtb>();
        Assert.That(storage.StoreTypeID, Is.EqualTo("fuel-storage"));
        Assert.That(storage.MaxVolume, Is.EqualTo(volume));
        Assert.That(design.CreditCost, Is.EqualTo(credits));
        Assert.That(design.IndustryPointCosts, Is.EqualTo(buildPoints));
        Assert.That(design.EnergyCost, Is.EqualTo(buildPoints * 10.0), "the old build energy, 10 kWh per installation point");
        Assert.That(design.ResearchCostValue, Is.EqualTo(0));
        Assert.That(design.CrewReq, Is.EqualTo(0));
        Assert.That(design.DestructionPercent, Is.EqualTo(0.5f));
        Assert.That(design.ResourceCosts, Is.EquivalentTo(resources));
    }

    [Test]
    public void TheModDataHasOneFuelTankTemplate_WithTheOldIdsAsFormerIds()
    {
        var store = WarpTechStore();
        Assert.That(store.ComponentTemplates.ContainsKey("fuel-cargo-hold"), Is.False);
        Assert.That(store.ComponentTemplates.ContainsKey("stainless-steel-fuel-tank"), Is.False);
        var template = store.ComponentTemplates[Template];
        Assert.That(template.FormerIds!.Keys, Is.EquivalentTo(new[] { "fuel-cargo-hold", "stainless-steel-fuel-tank" }));
        Assert.That(template.Formulas["ResearchCost"], Does.StartWith("if(PropertyValue('Shell Material') = 'carbon-fibre'"),
            "only carbon fibre shells cost design research");
        Assert.That(store.ProcessedMaterials.ContainsKey("carbon-fibre"), Is.True);

        var errors = ModDataReferences.FindMissing(store);
        Assert.That(errors.Select(e => e.ToString()), Has.None.Contains("fuel"));
    }

    [Test]
    public void AnOldIdInAStartList_UnlocksTheFuelTank()
    {
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, WarpTechStore());
        var data = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0).GetDataBlob<FactionInfoDB>().Data;
        Assert.That(data.ComponentTemplates.ContainsKey(Template), Is.False);

        Assert.That(data.Unlock("stainless-steel-fuel-tank"), Is.True);
        Assert.That(data.ComponentTemplates.ContainsKey(Template), Is.True);
        Assert.That(data.Unlock("fuel-cargo-hold"), Is.False, "already unlocked through the other old id");
        Assert.That(data.ComponentTemplates.ContainsKey("fuel-cargo-hold"), Is.False);
    }

    [Test]
    public void VolumeAndRadius_AreLinked_EitherCanBeTheInput()
    {
        var (_, faction, data) = Faction();
        var designer = new ComponentDesigner(data.ComponentTemplates[Template], data, faction.GetDataBlob<FactionTechDB>());
        var volume = designer.ComponentDesignProperties["Tank Volume"];
        var radius = designer.ComponentDesignProperties["Tank Radius"];
        Assert.That(volume.LinkedPropertyName, Is.EqualTo("Tank Radius"));
        Assert.That(radius.LinkedPropertyName, Is.EqualTo("Tank Volume"));
        Assert.That(volume.IsLinkDerived, Is.False, "volume is the default input");
        Assert.That(radius.IsLinkDerived, Is.True);
        Assert.That(designer.MassValue, Is.EqualTo(NewStainless2500));

        radius.SetValueFromInput(10);
        Assert.That(radius.IsLinkDerived, Is.False);
        Assert.That(volume.IsLinkDerived, Is.True);
        Assert.That(volume.Value, Is.EqualTo(4.0 / 3 * Math.PI * 1000).Within(1e-9));
        Assert.That(designer.VolumeM3Value, Is.EqualTo(volume.Value));
        long massAtTenMetres = designer.MassValue;
        Assert.That(massAtTenMetres, Is.GreaterThan(NewStainless2500));
        Assert.That(designer.ComponentDesignProperties["Shell Thickness"].Value, Is.EqualTo(0.01).Within(1e-12),
            "pressure-limited: 0.3 MPa * 10 m / (2 * 300 MPa / 2)");

        volume.SetValueFromInput(500);
        Assert.That(volume.IsLinkDerived, Is.False);
        Assert.That(radius.IsLinkDerived, Is.True);
        Assert.That(radius.Value, Is.EqualTo(Math.Pow(3 * 500 / (4 * Math.PI), 1.0 / 3)).Within(1e-9));

        // Back and forth again: no loop between the two, and the numbers come back.
        radius.SetValueFromInput(10);
        Assert.That(designer.MassValue, Is.EqualTo(massAtTenMetres));
        volume.SetValueFromInput(2500);
        Assert.That(designer.MassValue, Is.EqualTo(NewStainless2500));
        Assert.That(radius.Value, Is.EqualTo(Math.Pow(3 * 2500 / (4 * Math.PI), 1.0 / 3)).Within(1e-9));

        // The slider clamps to its own range; the partner follows the clamped value.
        radius.SetValueFromInput(1000);
        Assert.That(radius.Value, Is.EqualTo(62));
        Assert.That(volume.Value, Is.EqualTo(4.0 / 3 * Math.PI * 62 * 62 * 62).Within(1e-6));
    }

    [Test]
    public void OnlyTheInputOfThePair_IsSavedAndReplayed()
    {
        var (_, faction, data) = Faction();
        var techs = faction.GetDataBlob<FactionTechDB>();
        var template = data.ComponentTemplates[Template];
        var designer = DesignerInputs.Build(data, techs, template, new[]
        {
            new DesignerInput("Shell Material", StringValue: "Mixed steel and aluminium (legacy fuel hold)"),
            new DesignerInput("Tank Radius", 12.5),
        });
        Assert.That(designer.MassValue, Is.EqualTo(46142), "the old 12.5 m fuel hold");

        var inputs = DesignerInputs.Extract(designer);
        Assert.That(inputs.Select(i => i.PropertyName), Is.EquivalentTo(new[] { "Shell Material", "Tank Radius" }));
        Assert.That(inputs.Single(i => i.PropertyName == "Shell Material").StringValue, Is.EqualTo("legacy-fuel-hold"));

        var rebuilt = DesignerInputs.Build(data, techs, template, inputs);
        Assert.That(rebuilt.MassValue, Is.EqualTo(designer.MassValue));
        Assert.That(rebuilt.VolumeM3Value, Is.EqualTo(designer.VolumeM3Value));
        Assert.That(rebuilt.IndustryPointCostsValue, Is.EqualTo(designer.IndustryPointCostsValue));
    }

    // The pressure-vessel shell: wall t = Max(minimum gauge, P * r / (2 * strength / SF)), P 0.3 MPa, SF 2,
    // dry weight = 1.333 * Pi * (r^3 - (r - t)^3) * density + 50 kg fittings.
    const long NewStainless2500 = 59975; // t 8.42 mm (pressure-limited)
    const long NewStainless1000 = 24020; // t 6.20 mm (pressure-limited)

    // Material, strength (MPa), minimum gauge, density, build points and credits per kg, resource.
    // At 2500 m^3 (r 8.42 m) every material is pressure-limited.
    [TestCase("stainless-steel", 300, 0.003, 8000, 0.1, 1.0, "stainless-steel")]
    [TestCase("aluminium", 250, 0.004, 2700, 0.15, 1.1, "aluminium")]
    [TestCase("carbon-fibre", 600, 0.002, 1600, 1.5, 12.0, "carbon-fibre")]
    public void EachMaterial_SetsMassCostAndBuildPoints(string material, double strength, double minGauge, double density,
        double buildPointsPerKg, double creditsPerKg, string resource)
    {
        var (_, faction, data) = Faction();
        var design = Create(faction, data, Blueprint("tank-" + material, Template,
            ("Shell Material", new JValue(material)), ("Tank Volume", new JValue(2500))));

        double r = Math.Pow(3 * (2500 / (4 * Math.PI)), 1.0 / 3);
        double thickness = Math.Max(minGauge, 0.3 * r / (2 * strength / 2));
        Assert.That(thickness, Is.GreaterThan(minGauge));
        double shell = 1.333 * Math.PI * (Math.Pow(r, 3) - Math.Pow(r - thickness, 3)) * density + 50;
        Assert.That(design.MassPerUnit, Is.EqualTo((long)shell).Within(1));
        Assert.That(design.CreditCost, Is.EqualTo((int)(design.MassPerUnit * creditsPerKg)));
        Assert.That(design.IndustryPointCosts, Is.EqualTo((long)(design.MassPerUnit * buildPointsPerKg)));
        Assert.That(design.ResourceCosts, Is.EquivalentTo(new Dictionary<string, long> { [resource] = design.MassPerUnit }),
            "only the chosen material is a cost line");
        Assert.That(design.VolumePerUnit, Is.EqualTo(2500));
        Assert.That(design.DisplayProperties["Shell Density"], Is.EqualTo(density));
        Assert.That(design.DisplayProperties["Shell Thickness"], Is.EqualTo(thickness).Within(1e-12));
        Assert.That(design.DisplayProperties["Shell Strength"], Is.EqualTo(strength));
        Assert.That(design.DisplayProperties["Minimum Gauge"], Is.EqualTo(minGauge));
    }

    [Test]
    public void MaterialsCompare_AsDesigned()
    {
        var (_, faction, data) = Faction();
        ComponentDesign Tank(string material) => Create(faction, data, Blueprint("tank-" + material, Template,
            ("Shell Material", new JValue(material)), ("Tank Volume", new JValue(2500))));
        var steel = Tank("stainless-steel");
        var aluminium = Tank("aluminium");
        var carbon = Tank("carbon-fibre");

        Assert.That(aluminium.MassPerUnit, Is.LessThan(steel.MassPerUnit));
        Assert.That(carbon.MassPerUnit, Is.LessThan(aluminium.MassPerUnit));
        Assert.That(aluminium.CreditCost, Is.LessThan(steel.CreditCost));
        Assert.That(carbon.IndustryPointCosts, Is.GreaterThan(steel.IndustryPointCosts), "carbon fibre is slow to lay up");
    }

    [Test]
    public void AnUnknownOrMissingMaterial_IsStainlessSteel()
    {
        var (_, faction, data) = Faction();
        var unknown = Create(faction, data, Blueprint("unknown", Template,
            ("Shell Material", new JValue("unobtainium")), ("Tank Volume", new JValue(1000))));
        var missing = Create(faction, data, Blueprint("missing", Template, ("Tank Volume", new JValue(1000))));
        foreach (var design in new[] { unknown, missing })
            AssertTank(design, NewStainless1000, 1000, (int)NewStainless1000, NewStainless1000 / 10,
                new Dictionary<string, long> { ["stainless-steel"] = NewStainless1000 });
    }

    [Test]
    public void ADropdownLabelInDesignJson_PicksThatMaterial()
    {
        var (_, faction, data) = Faction();
        var byLabel = Create(faction, data, Blueprint("by-label", Template,
            ("Shell Material", new JValue("Aluminium")), ("Tank Volume", new JValue(1000))));
        var byId = Create(faction, data, Blueprint("by-id", Template,
            ("Shell Material", new JValue("aluminium")), ("Tank Volume", new JValue(1000))));
        Assert.That(byLabel.MassPerUnit, Is.EqualTo(byId.MassPerUnit));
        Assert.That(byLabel.ResourceCosts.Keys, Is.EquivalentTo(new[] { "aluminium" }));
    }

    [Test]
    public void ASave_KeepsMergedTankDesigns_AndAReplayGivesTheSameNumbers()
    {
        var (game, faction, data) = Faction();
        var hold = Create(faction, data, Blueprint("hold-12", "fuel-cargo-hold", ("Tank Radius", new JValue(12.5))));
        var steel = Create(faction, data, Blueprint("steel-1000", "stainless-steel-fuel-tank", ("Tank Volume", new JValue(1000))));
        var carbon = Create(faction, data, Blueprint("carbon-700", Template,
            ("Shell Material", new JValue("carbon-fibre")), ("Tank Volume", new JValue(700))));

        string json = Game.Save(game);
        var loaded = Game.Load(json);
        var info = loaded.Factions[faction.Id].GetDataBlob<FactionInfoDB>();
        var techs = loaded.Factions[faction.Id].GetDataBlob<FactionTechDB>();

        foreach (var before in new[] { hold, steel, carbon })
        {
            var after = info.ComponentDesigns[before.UniqueID];
            Assert.That(after.TemplateID, Is.EqualTo(Template));
            Assert.That(after.MassPerUnit, Is.EqualTo(before.MassPerUnit));
            Assert.That(after.VolumePerUnit, Is.EqualTo(before.VolumePerUnit));
            Assert.That(after.CreditCost, Is.EqualTo(before.CreditCost));
            Assert.That(after.IndustryPointCosts, Is.EqualTo(before.IndustryPointCosts));
            Assert.That(after.ResourceCosts, Is.EquivalentTo(before.ResourceCosts));
            Assert.That(after.GetAttribute<CargoStorageAtb>().MaxVolume, Is.EqualTo(before.VolumePerUnit));

            // The designer reloads a saved design from its stored inputs (as the Components window does).
            var inputs = after.TemplatePropertyValues.Select(p => p.propValue is double d
                ? new DesignerInput(p.propName, NumericValue: d)
                : new DesignerInput(p.propName, StringValue: p.propValue?.ToString())).ToList();
            var replay = DesignerInputs.Build(info.Data, techs, info.Data.ComponentTemplates[Template], inputs);
            Assert.That(replay.MassValue, Is.EqualTo(before.MassPerUnit), before.UniqueID);
            Assert.That(replay.VolumeM3Value, Is.EqualTo(before.VolumePerUnit), before.UniqueID);
            Assert.That(replay.CreditCostValue, Is.EqualTo(before.CreditCost), before.UniqueID);
            Assert.That(replay.IndustryPointCostsValue, Is.EqualTo(before.IndustryPointCosts), before.UniqueID);
        }
    }

    // The old stainless tank template, as installations.json had it, standing in for an old save's own copy.
    const string OldStainlessTemplateJson = @"{
      ""UniqueID"": ""stainless-steel-fuel-tank"",
      ""Name"": ""Stainless Steel Fuel Tank"",
      ""Formulas"": {
        ""Description"": ""Stores Fuel"",
        ""Mass"": ""PropertyValue('Dry Weight')"",
        ""Volume"": ""PropertyValue('Tank Volume')"",
        ""HTK"": ""0.5"", ""CrewReq"": ""0"", ""ResearchCost"": ""0"",
        ""CreditCost"": ""[Mass]"",
        ""BuildPointCost"": ""[Mass] * 0.1""
      },
      ""ResourceCost"": { ""stainless-steel"": ""[Mass]"" },
      ""ComponentType"": ""Fuel Storage"",
      ""MountType"": ""ShipComponent, ShipCargo, PlanetInstallation, Fighter"",
      ""CargoTypeID"": ""general-storage"",
      ""IndustryTypeID"": ""installation-construction"",
      ""Properties"": [
        { ""Name"": ""Tank Volume"", ""GuiHint"": ""GuiSelectionMaxMin"", ""MaxFormula"": ""1000000"", ""MinFormula"": ""1"", ""StepFormula"": ""1"", ""PropertyFormula"": ""2500"" },
        { ""Name"": ""Tank Radius"", ""Units"": ""m"", ""GuiHint"": ""GuiTextDisplay"", ""PropertyFormula"": ""Pow(3 * (PropertyValue('Tank Volume') / (4 * Pi) ), 1/3)"" },
        { ""Name"": ""Dry Weight"", ""Units"": ""kg"", ""GuiHint"": ""GuiTextDisplay"", ""PropertyFormula"": ""(1.333 * Pi * ( Pow(PropertyValue('Tank Radius'),3) - Pow( PropertyValue('Tank Radius') - 0.004, 3)  ) * 8000)"" },
        { ""Name"": ""DBargs"", ""GuiHint"": ""None"", ""PropertyFormula"": ""AtbConstrArgs('fuel-storage', PropertyValue('Tank Volume'))"", ""AttributeType"": ""Pulsar4X.Storage.CargoStorageAtb"" }
      ]
    }";

    [Test]
    public void AnOldSavesOwnOldTemplate_StillWins_ForItsOwnId()
    {
        var (game, faction, data) = Faction();
        var old = JsonConvert.DeserializeObject<ComponentTemplateBlueprint>(OldStainlessTemplateJson)!;
        data.ComponentTemplates.Add(old.UniqueID, old);
        var design = Create(faction, data, Blueprint("old-steel-1000", "stainless-steel-fuel-tank", ("Tank Volume", new JValue(1000))));
        Assert.That(design.TemplateID, Is.EqualTo("stainless-steel-fuel-tank"), "the save's own template, not the merged one");
        AssertTank(design, 15461, 1000, 15461, 1546, new Dictionary<string, long> { ["stainless-steel"] = 15461 });

        var loaded = Game.Load(Game.Save(game));
        var info = loaded.Factions[faction.Id].GetDataBlob<FactionInfoDB>();
        Assert.That(info.Data.ComponentTemplates.ContainsKey("stainless-steel-fuel-tank"), Is.True);
        var after = info.ComponentDesigns["old-steel-1000"];
        Assert.That(after.TemplateID, Is.EqualTo("stainless-steel-fuel-tank"));
        AssertTank(after, 15461, 1000, 15461, 1546, new Dictionary<string, long> { ["stainless-steel"] = 15461 });
    }

    [Test]
    public void DesignerApi_ListsEachMaterialWithItsStats()
    {
        var (_, faction, data) = Faction();
        var techs = faction.GetDataBlob<FactionTechDB>();
        var template = data.ComponentTemplates[Template];

        var options = DesignerInputs.OptionStats(data, techs, template, new[] { new DesignerInput("Tank Volume", 1000) }, "Shell Material");
        Assert.That(options.Select(o => o.Label), Is.EqualTo(new[]
            { "Stainless steel", "Aluminium", "Carbon fibre", "Mixed steel and aluminium (legacy fuel hold)",
              "Stainless steel, flat 4 mm (legacy tank)" }));
        Assert.That(options.Select(o => o.Value), Is.EqualTo(new[]
            { "stainless-steel", "aluminium", "carbon-fibre", "legacy-fuel-hold", "legacy-stainless-tank" }));

        // New stainless at 1000 m^3: r 6.20 m, t = 0.3 * r / (2 * 300 / 2) = 6.20 mm, shell + 50 kg fittings.
        var steel = options[0];
        Assert.That(steel.Mass, Is.EqualTo(NewStainless1000));
        Assert.That(steel.CreditCost, Is.EqualTo(NewStainless1000));
        Assert.That(steel.BuildPoints, Is.EqualTo(NewStainless1000 / 10));
        Assert.That(steel.Volume, Is.EqualTo(1000));
        Assert.That(steel.ResourceCosts, Is.EquivalentTo(new Dictionary<string, long> { ["stainless-steel"] = NewStainless1000 }));
        Assert.That(steel.DisplayStats["Shell Density"], Is.EqualTo(8000));
        Assert.That(steel.DisplayStats["Shell Thickness"], Is.EqualTo(0.3 * Math.Pow(3 * 1000 / (4 * Math.PI), 1.0 / 3) / 300).Within(1e-12));
        Assert.That(steel.DisplayStats["Fittings Mass"], Is.EqualTo(50));
        Assert.That(steel.DisplayStats["Dry Weight"], Is.EqualTo(NewStainless1000).Within(1));

        // The old flat 4 mm stainless tank, kept for old designs: the old 1000 m^3 numbers.
        var legacySteel = options[4];
        Assert.That(legacySteel.Mass, Is.EqualTo(15461));
        Assert.That(legacySteel.BuildPoints, Is.EqualTo(1546));
        Assert.That(legacySteel.ResourceCosts, Is.EquivalentTo(new Dictionary<string, long> { ["stainless-steel"] = 15461 }));
        Assert.That(legacySteel.DisplayStats["Shell Thickness"], Is.EqualTo(0.004));
        Assert.That(legacySteel.DisplayStats["Fittings Mass"], Is.EqualTo(0));

        var aluminium = options[1];
        Assert.That(aluminium.ResourceCosts.Keys, Is.EquivalentTo(new[] { "aluminium" }));
        Assert.That(aluminium.DisplayStats["Shell Density"], Is.EqualTo(2700));
        Assert.That(aluminium.Mass, Is.LessThan(steel.Mass));
        Assert.That(options[2].ResourceCosts.Keys, Is.EquivalentTo(new[] { "carbon-fibre" }));
        Assert.That(options[3].ResourceCosts.Keys, Is.EquivalentTo(new[] { "stainless-steel", "aluminium" }));
        Assert.That(options[3].DisplayStats["Shell Areal Mass"], Is.EqualTo(23.5));

        // The legacy mapping, read from the template, reproduces the old 8 m fuel hold through the same API.
        var holdPreset = template.FormerIds!["fuel-cargo-hold"]
            .Select(p => p.Value.Type == JTokenType.String
                ? new DesignerInput(p.Key, StringValue: p.AsString)
                : new DesignerInput(p.Key, p.AsDouble)).ToList();
        var hold = DesignerInputs.Build(data, techs, template, holdPreset);
        Assert.That(hold.MassValue, Is.EqualTo(18899));
        Assert.That(hold.IndustryPointCostsValue, Is.EqualTo(18899));
        Assert.That(hold.ComponentDesignProperties["Tank Radius"].IsLinkDerived, Is.False);
    }
}
