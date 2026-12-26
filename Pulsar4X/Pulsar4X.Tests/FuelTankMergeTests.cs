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
/// One "fuel-tank" template with linked volume and radius inputs and a shell material dropdown (stainless steel,
/// aluminium, carbon fibre). The old tank ids and the legacy shells are gone from data and code (no save compatibility).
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
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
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
        AssertTank(design, mass, volume, (int)mass, buildPoints, new Dictionary<string, long> { ["pressure-vessel"] = mass });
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
    public void TheModDataHasOneFuelTankTemplate()
    {
        var store = WarpTechStore();
        Assert.That(store.ComponentTemplates.ContainsKey("fuel-cargo-hold"), Is.False);
        Assert.That(store.ComponentTemplates.ContainsKey("stainless-steel-fuel-tank"), Is.False);
        var template = store.ComponentTemplates[Template];

        var shell = template.Properties.Single(p => p.Name == "Shell Material");
        Assert.That(shell.DataDict.Keys, Is.EqualTo(MaterialLabels));
        Assert.That(shell.DataDict.Values, Is.EqualTo(Materials.Select(m => "'" + m + "'")));
        Assert.That(template.Properties.Select(p => p.Name), Has.No.Member("Shell Areal Mass"));
        Assert.That(template.Properties
                .SelectMany(p => new[] { p.PropertyFormula, p.DescriptionFormula }).Where(f => f != null)
                .Concat(template.Properties.SelectMany(p => p.DataDict?.Keys ?? Enumerable.Empty<string>())),
            Has.None.Contains("legacy"), "no formula or description is left for the legacy shells");
        Assert.That(template.Formulas["ResearchCost"], Does.StartWith("if(PropertyValue('Shell Material') = 'carbon-fibre'"),
            "only carbon fibre shells cost design research");
        Assert.That(store.ProcessedMaterials.ContainsKey("carbon-fibre"), Is.True);

        var errors = ModDataReferences.FindMissing(store);
        Assert.That(errors.Select(e => e.ToString()), Has.None.Contains("fuel"));
    }

    [Test]
    public void VolumeAndRadius_AreLinked_EitherCanBeTheInput()
    {
        var (_, faction, data) = Faction();
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(data.ComponentTemplates[Template], data, factionTechDB);
        var volume = designer.ComponentDesignProperties["Tank Volume"];
        var radius = designer.ComponentDesignProperties["Tank Radius"];
        Assert.That(volume.LinkedPropertyName, Is.EqualTo("Tank Radius"));
        Assert.That(radius.LinkedPropertyName, Is.EqualTo("Tank Volume"));
        Assert.That(volume.IsLinkDerived, Is.False, "volume is the default input");
        Assert.That(radius.IsLinkDerived, Is.True);
        Assert.That(designer.MassValue, Is.EqualTo(NewStainless2500));

        // The radius is the inner radius of the tank cylinder at its aspect ratio (default 1.5): V = Pi r^2 * 1.5 * 2r.
        radius.SetValueFromInput(10);
        Assert.That(radius.IsLinkDerived, Is.False);
        Assert.That(volume.IsLinkDerived, Is.True);
        Assert.That(volume.Value, Is.EqualTo(2 * Math.PI * 1.5 * 1000).Within(1e-9));
        Assert.That(designer.VolumeM3Value, Is.EqualTo(OuterVolume(volume.Value)).Within(1e-9 * volume.Value));
        long massAtTenMetres = designer.MassValue;
        Assert.That(massAtTenMetres, Is.GreaterThan(NewStainless2500));
        double sphere = Math.Pow(3 * volume.Value / (4 * Math.PI), 1.0 / 3);
        Assert.That(designer.ComponentDesignProperties["Shell Thickness"].Value, Is.EqualTo(0.3 * sphere / 900).Within(1e-12),
            "the wall is worked out on the sphere of the same volume (13.1 m): 0.3 MPa * 13.1 m / (2 * 900 MPa / 2) = 4.4 mm, over the 4 mm gauge");

        volume.SetValueFromInput(500);
        Assert.That(volume.IsLinkDerived, Is.False);
        Assert.That(radius.IsLinkDerived, Is.True);
        Assert.That(radius.Value, Is.EqualTo(Math.Pow(500 / (2 * Math.PI * 1.5), 1.0 / 3)).Within(1e-9));

        // Back and forth again: no loop between the two, and the numbers come back.
        radius.SetValueFromInput(10);
        Assert.That(designer.MassValue, Is.EqualTo(massAtTenMetres));
        volume.SetValueFromInput(2500);
        Assert.That(designer.MassValue, Is.EqualTo(NewStainless2500));
        Assert.That(radius.Value, Is.EqualTo(Math.Pow(2500 / (2 * Math.PI * 1.5), 1.0 / 3)).Within(1e-9));

        // The slider clamps to its own range, whose top is the radius of the largest volume at this aspect; the partner follows.
        radius.SetValueFromInput(1000);
        Assert.That(radius.Value, Is.EqualTo(Math.Pow(1e6 / (3 * Math.PI), 1.0 / 3)).Within(1e-9));
        Assert.That(volume.Value, Is.EqualTo(1e6).Within(1e-3));
    }

    [Test]
    public void OnlyTheInputOfThePair_IsSavedAndReplayed()
    {
        var (_, faction, data) = Faction();
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var template = data.ComponentTemplates[Template];
        var designer = DesignerInputs.Build(data, techs, template, new[]
        {
            new DesignerInput("Shell Material", StringValue: "Aluminium"),
            new DesignerInput("Tank Radius", 12.5),
        });

        var inputs = DesignerInputs.Extract(designer);
        // Ship designer 1222b: the aspect ratio slider is an input of its own (not part of the volume / radius pair).
        Assert.That(inputs.Select(i => i.PropertyName), Is.EquivalentTo(new[] { "Shell Material", "Tank Radius", "Tank Aspect Ratio" }));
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

    // Material, strength (MPa), minimum gauge, density, build points and credits per kg, the part it is built from
    // (industry plan v3: a steel shell is a pressure vessel, an aluminium one light structure).
    // At 10,000 m^3 (r 13.37 m) every material is pressure-limited.
    [TestCase("stainless-steel", 900, 0.004, 8000, 0.1, 1.0, "pressure-vessel")]
    [TestCase("aluminium", 250, 0.004, 2700, 0.15, 1.1, "light-structure")]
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
                new Dictionary<string, long> { ["pressure-vessel"] = NewStainless1000 });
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
        Assert.That(byLabel.ResourceCosts.Keys, Is.EquivalentTo(new[] { "light-structure" }));
    }

    [Test]
    public void ASave_KeepsTankDesigns_AndAReplayGivesTheSameNumbers()
    {
        var (game, faction, data) = Faction();
        var hold = Create(faction, data, Blueprint("hold-12", Template, ("Tank Radius", new JValue(12.5))));
        var steel = Create(faction, data, Blueprint("steel-1000", Template, ("Tank Volume", new JValue(1000))));
        var carbon = Create(faction, data, Blueprint("carbon-700", Template,
            ("Shell Material", new JValue("carbon-fibre")), ("Tank Volume", new JValue(700))));

        string json = Game.Save(game);
        var loaded = Game.Load(json);
        if (!loaded.Factions[faction.Id].TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!loaded.Factions[faction.Id].TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));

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

    [Test]
    public void DesignerApi_ListsEachMaterialWithItsStats()
    {
        var (_, faction, data) = Faction();
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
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
        Assert.That(steel.ResourceCosts, Is.EquivalentTo(new Dictionary<string, long> { ["pressure-vessel"] = NewStainless1000 }));
        Assert.That(steel.DisplayStats["Shell Density"], Is.EqualTo(8000));
        Assert.That(steel.DisplayStats["Shell Thickness"], Is.EqualTo(0.004).Within(1e-12));
        Assert.That(steel.DisplayStats["Fittings Mass"], Is.EqualTo(50));
        Assert.That(steel.DisplayStats["Dry Weight"], Is.EqualTo(NewStainless1000).Within(1));
        Assert.That(steel.DisplayStats.Keys, Has.No.Member("Shell Areal Mass"));

        var aluminium = options[1];
        Assert.That(aluminium.ResourceCosts.Keys, Is.EquivalentTo(new[] { "light-structure" }));
        Assert.That(aluminium.DisplayStats["Shell Density"], Is.EqualTo(2700));
        Assert.That(aluminium.DisplayStats["Fittings Mass"], Is.EqualTo(50));
        Assert.That(aluminium.Mass, Is.LessThan(steel.Mass));
        Assert.That(options[2].ResourceCosts.Keys, Is.EquivalentTo(new[] { "carbon-fibre" }));
        Assert.That(options[2].DisplayStats["Fittings Mass"], Is.EqualTo(50));
    }

    // Each material's numbers at 2500 m^3 as they were before the legacy shells were removed (stainless and carbon
    // fibre as given in docs/plans/fuel-tank-merge.md): removing them changes none of the three. Stainless steel then
    // moved from 300 MPa / 3 mm (59975 kg) to 900 MPa / 4 mm (Jon, 11 Dec 2026): gauge-limited, the old flat 4 mm
    // tank plus the 50 kg fittings.
    [TestCase("stainless-steel", "pressure-vessel", 28561, 28561, 2856)]
    [TestCase("carbon-fibre", "carbon-fibre", 6051, 72612, 9076)]
    public void TheThreeMaterials_KeepTheirNumbers(string material, string part, long mass, int credits, long buildPoints)
    {
        var (_, faction, data) = Faction();
        var design = Create(faction, data, Blueprint("tank-" + material, Template,
            ("Shell Material", new JValue(material)), ("Tank Volume", new JValue(2500))));
        Assert.That(design.MassPerUnit, Is.EqualTo(mass));
        Assert.That(design.CreditCost, Is.EqualTo(credits));
        Assert.That(design.IndustryPointCosts, Is.EqualTo(buildPoints));
        Assert.That(design.ResourceCosts, Is.EquivalentTo(new Dictionary<string, long> { [part] = mass }));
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
        if (!created!.Value.faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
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
