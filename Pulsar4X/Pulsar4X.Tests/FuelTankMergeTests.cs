using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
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
/// volume and radius inputs and a shell material dropdown (stainless steel, aluminium, carbon fibre). Designs that name
/// an old id, or one of the removed legacy shells (legacy-fuel-hold, legacy-stainless-tank), load as a stainless steel
/// tank of the same size.
/// </summary>
[TestFixture]
public class FuelTankMergeTests
{
    const string Template = "fuel-tank";
    static readonly string[] MaterialLabels = { "Stainless steel", "Aluminium", "Carbon fibre" };
    static readonly string[] Materials = { "stainless-steel", "aluminium", "carbon-fibre" };

    static string Shell(ComponentDesign design)
        => (string)design.TemplatePropertyValues.Single(p => p.propName == "Shell Material").propValue;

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

    // The scenario starting tanks, now stainless steel shells: volume, mass, build points. Credits = mass, stainless
    // steel = mass. Before the legacy shells were removed they were flat 4 mm tanks (1000: 15461, 1500: 20261,
    // 3000: 32167, 25: 1319, 50: 2096, 135: 4066, 450: 9077; see docs/plans/legacy-fuel-tank-removal.md). With
    // stainless at 900 MPa and a 4 mm minimum gauge (Jon, 11 Dec 2026) all of them sit on the 4 mm floor again, so
    // each is that mass plus the 50 kg fittings. The colony fuel farm is a fuel-farm design (FuelFarmTests).
    [TestCase("warp-tech-start", "default-design-fuel-tank-1000", 1000, 15531, 1553)]
    [TestCase("warp-tech-start", "default-design-fuel-tank-1500", 1500, 20334, 2033)]
    [TestCase("warp-tech-start", "default-design-fuel-tank-3000", 3000, 32245, 3224)]
    [TestCase("testing", "default-design-fuel-tank-25", 25, 1375, 137)]
    [TestCase("testing", "default-design-fuel-tank-50", 50, 2153, 215)]
    [TestCase("testing", "default-design-fuel-tank-135", 135, 4126, 412)]
    [TestCase("testing", "default-design-fuel-tank-450", 450, 9142, 914)]
    public void ScenarioTankDesigns_AreStainlessFuelTanks_WithTheirVolume(string scenario, string designId, double volume, long mass, long buildPoints)
    {
        var blueprint = scenario == "testing" ? TestingScenarioDesign(designId) : WarpTechStore().ComponentDesigns[designId];
        Assert.That(blueprint.TemplateId, Is.EqualTo(Template), "the scenario JSON names the merged template");

        var (_, faction, data) = Faction();
        var design = Create(faction, data, blueprint);

        Assert.That(design.UniqueID, Is.EqualTo(designId));
        Assert.That(design.TemplateID, Is.EqualTo(Template));
        Assert.That(Shell(design), Is.EqualTo("stainless-steel"));
        AssertTank(design, mass, volume, (int)mass, buildPoints, new Dictionary<string, long> { ["stainless-steel"] = mass });
    }

    // An old id with no size keeps its old default size (2500 m^3, or an 8 m radius), and a given size is kept, on the
    // stainless steel shell: the same design as one made on fuel-tank with that input.
    [TestCase("stainless-steel-fuel-tank", null, null)]
    [TestCase("stainless-steel-fuel-tank", "Tank Volume", 1000.0)]
    [TestCase("fuel-cargo-hold", null, null)]
    [TestCase("fuel-cargo-hold", "Tank Radius", 12.5)]
    [TestCase("fuel-cargo-hold", "Tank Radius", 62.0)]
    public void OldIdDesigns_AreStainlessFuelTanks_OfTheSameSize(string oldId, string? sizeKey, double? size)
    {
        var (_, faction, data) = Faction();
        var oldDesign = sizeKey == null
            ? Create(faction, data, Blueprint("old", oldId))
            : Create(faction, data, Blueprint("old", oldId, (sizeKey, new JValue(size!.Value))));

        string expectedKey = sizeKey ?? (oldId == "fuel-cargo-hold" ? "Tank Radius" : "Tank Volume");
        double expectedSize = size ?? (oldId == "fuel-cargo-hold" ? 8 : 2500);
        var stainless = Create(faction, data, Blueprint("new", Template,
            ("Shell Material", new JValue("stainless-steel")), (expectedKey, new JValue(expectedSize))));

        Assert.That(oldDesign.TemplateID, Is.EqualTo(Template));
        Assert.That(Shell(oldDesign), Is.EqualTo("stainless-steel"));
        Assert.That(oldDesign.TemplatePropertyValues, Is.EquivalentTo(stainless.TemplatePropertyValues), "the size input is kept");
        AssertTank(oldDesign, stainless.MassPerUnit, stainless.GetAttribute<CargoStorageAtb>().MaxVolume, stainless.CreditCost, stainless.IndustryPointCosts,
            new Dictionary<string, long> { ["stainless-steel"] = stainless.MassPerUnit });
        if (oldId == "stainless-steel-fuel-tank" && size == null)
            Assert.That(oldDesign.MassPerUnit, Is.EqualTo(NewStainless2500));
    }

    // Design JSON or saved inputs written while the legacy shells existed (e.g. a save made with the merged template
    // before 11 Dec 2026) load as stainless steel and keep their size input.
    [TestCase(Template, "legacy-fuel-hold", "Tank Radius", 12.5)]
    [TestCase(Template, "legacy-stainless-tank", "Tank Volume", 1000.0)]
    [TestCase(Template, "legacy-fuel-hold", "Tank Volume", 1000.0)]
    [TestCase("fuel-cargo-hold", "legacy-fuel-hold", "Tank Radius", 3.0)]
    [TestCase("stainless-steel-fuel-tank", "legacy-stainless-tank", "Tank Volume", 3000.0)]
    public void AnExplicitLegacyShell_LoadsAsStainlessSteel_KeepingTheSize(string templateId, string legacy, string sizeKey, double size)
    {
        var (_, faction, data) = Faction();
        var techs = faction.GetDataBlob<FactionTechDB>();
        var stainless = Create(faction, data, Blueprint("new", Template,
            ("Shell Material", new JValue("stainless-steel")), (sizeKey, new JValue(size))));

        var fromJson = Create(faction, data, Blueprint("old", templateId,
            ("Shell Material", new JValue(legacy)), (sizeKey, new JValue(size))));
        Assert.That(fromJson.TemplateID, Is.EqualTo(Template));
        Assert.That(Shell(fromJson), Is.EqualTo("stainless-steel"));
        Assert.That(fromJson.TemplatePropertyValues, Is.EquivalentTo(stainless.TemplatePropertyValues));
        AssertTank(fromJson, stainless.MassPerUnit, stainless.GetAttribute<CargoStorageAtb>().MaxVolume, stainless.CreditCost, stainless.IndustryPointCosts,
            new Dictionary<string, long> { ["stainless-steel"] = stainless.MassPerUnit });

        // The designer's replay of saved inputs (the Components window, the server's design check).
        var replay = DesignerInputs.Build(data, techs, data.ComponentTemplates[Template],
            new[] { new DesignerInput("Shell Material", StringValue: legacy), new DesignerInput(sizeKey, size) });
        Assert.That(replay.ComponentDesignProperties["Shell Material"].ResultAsString, Is.EqualTo("stainless-steel"));
        Assert.That(replay.ComponentDesignProperties["Shell Material"].SelectedDictionaryKey, Is.EqualTo("Stainless steel"));
        Assert.That(replay.MassValue, Is.EqualTo(stainless.MassPerUnit));
        Assert.That(replay.VolumeM3Value, Is.EqualTo(stainless.VolumePerUnit));
        Assert.That(DesignerInputs.Extract(replay).Single(i => i.PropertyName == "Shell Material").StringValue,
            Is.EqualTo("stainless-steel"));
    }

    /// <summary>All-in-3d phase B: a tank holding <paramref name="held"/> m^3 takes that over (1 - 2 x 0.02)^3 of room (its wall allowance).</summary>
    static double OuterVolume(double held) => held / Math.Pow(1 - 2 * 0.02, 3);

    /// <summary><paramref name="volume"/> is what the tank holds (its store); the design's volume is <see cref="OuterVolume"/>.</summary>
    static void AssertTank(ComponentDesign design, long mass, double volume, int credits, long buildPoints, Dictionary<string, long> resources)
    {
        Assert.That(design.MassPerUnit, Is.EqualTo(mass));
        Assert.That(design.VolumePerUnit, Is.EqualTo(OuterVolume(volume)).Within(1e-9 * volume));
        var storage = design.GetAttribute<CargoStorageAtb>();
        Assert.That(storage.StoreTypeID, Is.EqualTo("fuel-storage"));
        Assert.That(storage.MaxVolume, Is.EqualTo(volume).Within(1e-9 * volume), "the store is the space inside the shell");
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
        Assert.That(template.FormerIds["fuel-cargo-hold"].Select(p => (p.Key, p.Value.ToString())),
            Is.EqualTo(new[] { ("Shell Material", "stainless-steel"), ("Tank Radius", "8") }));
        Assert.That(template.FormerIds["stainless-steel-fuel-tank"].Select(p => (p.Key, p.Value.ToString())),
            Is.EqualTo(new[] { ("Shell Material", "stainless-steel"), ("Tank Volume", "2500") }));

        var shell = template.Properties.Single(p => p.Name == "Shell Material");
        Assert.That(shell.DataDict.Keys, Is.EqualTo(MaterialLabels));
        Assert.That(shell.DataDict.Values, Is.EqualTo(Materials.Select(m => "'" + m + "'")));
        Assert.That(shell.FormerValues, Is.EquivalentTo(new Dictionary<string, string>
            { ["legacy-fuel-hold"] = "stainless-steel", ["legacy-stainless-tank"] = "stainless-steel" }));
        Assert.That(template.Properties.Select(p => p.Name), Has.No.Member("Shell Areal Mass"));
        Assert.That(template.Properties.Where(p => p.Name != "Shell Material")
                .SelectMany(p => new[] { p.PropertyFormula, p.DescriptionFormula }).Where(f => f != null),
            Has.None.Contains("legacy"), "no formula or description is left for the legacy shells");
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
        Assert.That(designer.VolumeM3Value, Is.EqualTo(OuterVolume(volume.Value)).Within(1e-9 * volume.Value));
        long massAtTenMetres = designer.MassValue;
        Assert.That(massAtTenMetres, Is.GreaterThan(NewStainless2500));
        Assert.That(designer.ComponentDesignProperties["Shell Thickness"].Value, Is.EqualTo(0.004).Within(1e-12),
            "gauge-limited: 0.3 MPa * 10 m / (2 * 900 MPa / 2) = 3.3 mm, under the 4 mm minimum gauge");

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
            new DesignerInput("Shell Material", StringValue: "Aluminium"),
            new DesignerInput("Tank Radius", 12.5),
        });

        var inputs = DesignerInputs.Extract(designer);
        Assert.That(inputs.Select(i => i.PropertyName), Is.EquivalentTo(new[] { "Shell Material", "Tank Radius" }));
        Assert.That(inputs.Single(i => i.PropertyName == "Shell Material").StringValue, Is.EqualTo("aluminium"));

        var rebuilt = DesignerInputs.Build(data, techs, template, inputs);
        Assert.That(rebuilt.MassValue, Is.EqualTo(designer.MassValue));
        Assert.That(rebuilt.VolumeM3Value, Is.EqualTo(designer.VolumeM3Value));
        Assert.That(rebuilt.IndustryPointCostsValue, Is.EqualTo(designer.IndustryPointCostsValue));
    }

    // The pressure-vessel shell: wall t = Max(minimum gauge, P * r / (2 * strength / SF)), P 0.3 MPa, SF 2,
    // dry weight = 1.333 * Pi * ((r + t)^3 - r^3) * density + 50 kg fittings: since all-in-3d phase B the shell is built round the
    // space the tank holds (r is the inner radius), so each tank is a little heavier than before.
    // Stainless steel: 900 MPa, 4 mm minimum gauge, so tanks up to r 12 m (about 7,200 m^3) sit on the gauge.
    const long NewStainless2500 = 28561; // t 4 mm (gauge-limited; pressure would need 2.8 mm)
    const long NewStainless1000 = 15531; // t 4 mm (gauge-limited; pressure would need 2.1 mm)

    // Material, strength (MPa), minimum gauge, density, build points and credits per kg, resource.
    // At 10,000 m^3 (r 13.37 m) every material is pressure-limited.
    [TestCase("stainless-steel", 900, 0.004, 8000, 0.1, 1.0, "stainless-steel")]
    [TestCase("aluminium", 250, 0.004, 2700, 0.15, 1.1, "aluminium")]
    [TestCase("carbon-fibre", 600, 0.002, 1600, 1.5, 12.0, "carbon-fibre")]
    public void EachMaterial_SetsMassCostAndBuildPoints(string material, double strength, double minGauge, double density,
        double buildPointsPerKg, double creditsPerKg, string resource)
    {
        var (_, faction, data) = Faction();
        var design = Create(faction, data, Blueprint("tank-" + material, Template,
            ("Shell Material", new JValue(material)), ("Tank Volume", new JValue(10000))));

        double r = Math.Pow(3 * (10000 / (4 * Math.PI)), 1.0 / 3);
        double thickness = Math.Max(minGauge, 0.3 * r / (2 * strength / 2));
        Assert.That(thickness, Is.GreaterThan(minGauge));
        double shell = 1.333 * Math.PI * (Math.Pow(r + thickness, 3) - Math.Pow(r, 3)) * density + 50;
        Assert.That(design.MassPerUnit, Is.EqualTo((long)shell).Within(1));
        Assert.That(design.CreditCost, Is.EqualTo((int)(design.MassPerUnit * creditsPerKg)));
        Assert.That(design.IndustryPointCosts, Is.EqualTo((long)(design.MassPerUnit * buildPointsPerKg)));
        Assert.That(design.ResourceCosts, Is.EquivalentTo(new Dictionary<string, long> { [resource] = design.MassPerUnit }),
            "only the chosen material is a cost line");
        Assert.That(design.VolumePerUnit, Is.EqualTo(OuterVolume(10000)).Within(1e-6));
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
            Assert.That(after.GetAttribute<CargoStorageAtb>().MaxVolume, Is.EqualTo(before.GetAttribute<CargoStorageAtb>().MaxVolume));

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
        // The save's own template predates the inside-out tank (all-in-3d phase B): its tank is as big as it holds.
        Assert.That(design.MassPerUnit, Is.EqualTo(15461));
        Assert.That(design.VolumePerUnit, Is.EqualTo(1000));
        Assert.That(design.GetAttribute<CargoStorageAtb>().MaxVolume, Is.EqualTo(1000));

        var loaded = Game.Load(Game.Save(game));
        var info = loaded.Factions[faction.Id].GetDataBlob<FactionInfoDB>();
        Assert.That(info.Data.ComponentTemplates.ContainsKey("stainless-steel-fuel-tank"), Is.True);
        var after = info.ComponentDesigns["old-steel-1000"];
        Assert.That(after.TemplateID, Is.EqualTo("stainless-steel-fuel-tank"));
        // The save's own template predates the inside-out tank (all-in-3d phase B): its tank is as big as it holds.
        Assert.That(after.MassPerUnit, Is.EqualTo(15461));
        Assert.That(after.VolumePerUnit, Is.EqualTo(1000));
        Assert.That(after.GetAttribute<CargoStorageAtb>().MaxVolume, Is.EqualTo(1000));
    }

    [Test]
    public void DesignerApi_ListsEachMaterialWithItsStats()
    {
        var (_, faction, data) = Faction();
        var techs = faction.GetDataBlob<FactionTechDB>();
        var template = data.ComponentTemplates[Template];

        var options = DesignerInputs.OptionStats(data, techs, template, new[] { new DesignerInput("Tank Volume", 1000) }, "Shell Material");
        Assert.That(options.Select(o => o.Label), Is.EqualTo(MaterialLabels));
        Assert.That(options.Select(o => o.Value), Is.EqualTo(Materials));

        // New stainless at 1000 m^3: r 6.20 m, pressure needs 0.3 * r / (2 * 900 / 2) = 2.07 mm, so t is the 4 mm
        // minimum gauge; shell + 50 kg fittings.
        var steel = options[0];
        Assert.That(steel.Mass, Is.EqualTo(NewStainless1000));
        Assert.That(steel.CreditCost, Is.EqualTo(NewStainless1000));
        Assert.That(steel.BuildPoints, Is.EqualTo(NewStainless1000 / 10));
        Assert.That(steel.Volume, Is.EqualTo(OuterVolume(1000)).Within(1e-6), "1000 m^3 held, with the wall allowance round it");
        Assert.That(steel.ResourceCosts, Is.EquivalentTo(new Dictionary<string, long> { ["stainless-steel"] = NewStainless1000 }));
        Assert.That(steel.DisplayStats["Shell Density"], Is.EqualTo(8000));
        Assert.That(steel.DisplayStats["Shell Thickness"], Is.EqualTo(0.004).Within(1e-12));
        Assert.That(steel.DisplayStats["Fittings Mass"], Is.EqualTo(50));
        Assert.That(steel.DisplayStats["Dry Weight"], Is.EqualTo(NewStainless1000).Within(1));
        Assert.That(steel.DisplayStats.Keys, Has.No.Member("Shell Areal Mass"));

        var aluminium = options[1];
        Assert.That(aluminium.ResourceCosts.Keys, Is.EquivalentTo(new[] { "aluminium" }));
        Assert.That(aluminium.DisplayStats["Shell Density"], Is.EqualTo(2700));
        Assert.That(aluminium.DisplayStats["Fittings Mass"], Is.EqualTo(50));
        Assert.That(aluminium.Mass, Is.LessThan(steel.Mass));
        Assert.That(options[2].ResourceCosts.Keys, Is.EquivalentTo(new[] { "carbon-fibre" }));
        Assert.That(options[2].DisplayStats["Fittings Mass"], Is.EqualTo(50));

        // The old fuel hold's preset, read from the template, is an 8 m stainless tank with the radius as its input.
        var holdPreset = template.FormerIds!["fuel-cargo-hold"]
            .Select(p => p.Value.Type == JTokenType.String
                ? new DesignerInput(p.Key, StringValue: p.AsString)
                : new DesignerInput(p.Key, p.AsDouble)).ToList();
        var hold = DesignerInputs.Build(data, techs, template, holdPreset);
        var eightMetres = DesignerInputs.Build(data, techs, template, new[] { new DesignerInput("Tank Radius", 8) });
        Assert.That(hold.ComponentDesignProperties["Shell Material"].ResultAsString, Is.EqualTo("stainless-steel"));
        Assert.That(hold.MassValue, Is.EqualTo(eightMetres.MassValue));
        Assert.That(hold.IndustryPointCostsValue, Is.EqualTo(eightMetres.MassValue / 10));
        Assert.That(hold.ComponentDesignProperties["Tank Radius"].IsLinkDerived, Is.False);
    }

    // Each material's numbers at 2500 m^3 as they were before the legacy shells were removed (stainless and carbon
    // fibre as given in docs/plans/fuel-tank-merge.md): removing them changes none of the three. Stainless steel then
    // moved from 300 MPa / 3 mm (59975 kg) to 900 MPa / 4 mm (Jon, 11 Dec 2026): gauge-limited, the old flat 4 mm
    // tank plus the 50 kg fittings.
    [TestCase("stainless-steel", 28561, 28561, 2856)]
    [TestCase("carbon-fibre", 6051, 72612, 9076)]
    public void TheThreeMaterials_KeepTheirNumbers(string material, long mass, int credits, long buildPoints)
    {
        var (_, faction, data) = Faction();
        var design = Create(faction, data, Blueprint("tank-" + material, Template,
            ("Shell Material", new JValue(material)), ("Tank Volume", new JValue(2500))));
        Assert.That(design.MassPerUnit, Is.EqualTo(mass));
        Assert.That(design.CreditCost, Is.EqualTo(credits));
        Assert.That(design.IndustryPointCosts, Is.EqualTo(buildPoints));
        Assert.That(design.ResourceCosts, Is.EquivalentTo(new Dictionary<string, long> { [material] = mass }));
    }

    [Test]
    public void ASaveFromBeforeTheRemoval_LosesTheLegacyShells_AndItsLegacyInputsLoadAsStainless()
    {
        var (game, faction, data) = Faction();
        var techs = faction.GetDataBlob<FactionTechDB>();

        // The save's own copy of the template as it was before the removal: the two legacy options in the dropdown,
        // no FormerValues, and old-id presets that name the legacy shells.
        var old = JObject.FromObject(data.ComponentTemplates[Template]).ToObject<ComponentTemplateBlueprint>()!;
        var oldShell = old.Properties.Single(p => p.Name == "Shell Material");
        oldShell.DataDict["Mixed steel and aluminium (legacy fuel hold)"] = "'legacy-fuel-hold'";
        oldShell.DataDict["Stainless steel, flat 4 mm (legacy tank)"] = "'legacy-stainless-tank'";
        oldShell.FormerValues = null!;
        old.FormerIds!["fuel-cargo-hold"][0] = new ComponentDesignBlueprint.Property { Key = "Shell Material", Value = new JValue("legacy-fuel-hold") };
        old.FormerIds!["stainless-steel-fuel-tank"][0] = new ComponentDesignBlueprint.Property { Key = "Shell Material", Value = new JValue("legacy-stainless-tank") };
        data.ComponentTemplates[Template] = old;

        var loaded = Game.Load(Game.Save(game));
        var loadedData = loaded.Factions[faction.Id].GetDataBlob<FactionInfoDB>().Data;
        var template = loadedData.ComponentTemplates[Template];
        var shell = template.Properties.Single(p => p.Name == "Shell Material");
        Assert.That(shell.DataDict.Keys, Is.EqualTo(MaterialLabels));
        Assert.That(shell.FormerValues, Is.EquivalentTo(new Dictionary<string, string>
            { ["legacy-fuel-hold"] = "stainless-steel", ["legacy-stainless-tank"] = "stainless-steel" }));
        Assert.That(template.FormerIds!.Values.Select(inputs => inputs[0].AsString), Is.All.EqualTo("stainless-steel"));

        var replay = DesignerInputs.Build(loadedData, techs, template,
            new[] { new DesignerInput("Shell Material", StringValue: "legacy-stainless-tank"), new DesignerInput("Tank Volume", 1000) });
        Assert.That(replay.ComponentDesignProperties["Shell Material"].ResultAsString, Is.EqualTo("stainless-steel"));
        Assert.That(replay.MassValue, Is.EqualTo(NewStainless1000));

        // Running it again changes nothing.
        FuelTankShellMigration.Patch(template);
        Assert.That(shell.DataDict.Keys, Is.EqualTo(MaterialLabels));
        Assert.That(shell.FormerValues.Count, Is.EqualTo(2));
    }

    // The starting ships of both player scenarios load and find their tanks, which are stainless fuel-tank designs.
    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void ScenarioStartingShips_FindTheirStainlessTanks(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(created, Is.Not.Null);
        var info = created!.Value.faction.GetDataBlob<FactionInfoDB>();
        Assert.That(info.Data.ComponentTemplates.ContainsKey(Template), Is.True, "the start list unlocks fuel-tank");

        var withTanks = info.ShipDesigns.Values
            .Where(s => s.Components.Any(c => c.design.ComponentType == "Fuel Storage")).ToList();
        Assert.That(withTanks, Is.Not.Empty);
        foreach (var ship in withTanks)
        {
            foreach (var (tank, _) in ship.Components.Where(c => c.design.ComponentType == "Fuel Storage"))
            {
                Assert.That(tank.UniqueID, Does.StartWith("default-design-fuel-tank-"), ship.Name);
                Assert.That(info.ComponentDesigns[tank.UniqueID], Is.SameAs(tank), ship.Name);
                Assert.That(tank.TemplateID, Is.EqualTo(Template), ship.Name);
                Assert.That(Shell(tank), Is.EqualTo("stainless-steel"), ship.Name);
                Assert.That(OuterVolume(tank.GetAttribute<CargoStorageAtb>().MaxVolume), Is.EqualTo(tank.VolumePerUnit).Within(1e-6 * tank.VolumePerUnit), ship.Name);
            }
        }
    }
}
