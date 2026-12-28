using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>Zero-G work inside the sectors: recipes that need a line in orbit, and ones that run better there.</summary>
[TestFixture]
public class ZeroGIndustryTests
{
    Game _game = null!;
    Entity _earth = null!;
    FactionInfoDB _info = null!;
    IndustryAbilityDB _industry = null!;
    string _module = "";

    [OneTimeSetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        (_game, var player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        _info = player.Blob<FactionInfoDB>();
        _earth = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == player.Id && c.Blob<ColonyInfoDB>().PlanetEntity.Blob<NameDB>().DefaultName == "Earth");
        _industry = _earth.Blob<IndustryAbilityDB>();
        foreach (var line in _industry.ProductionLines.Values)
            line.Jobs.Clear();

        var before = _industry.ProductionLines.Keys.ToHashSet();
        var blueprint = _game.StartingGameData.ComponentDesigns["default-design-zero-g-module"];
        _info.Data.Unlock(blueprint.TemplateId);
        _earth.AddComponent(ComponentDesignFromJson.Create(player, _info.Data, blueprint));
        _module = _industry.ProductionLines.Keys.Single(id => !before.Contains(id));
    }

    ProcessedMaterial Recipe(string id) => new(_game.StartingGameData.ProcessedMaterials[id]);
    static IndustryAbilityDB.ProductionLine Line(string? sector, bool orbital) => new()
    {
        Sector = sector, Orbital = orbital, IndustryTypeRates = new Dictionary<string, int> { ["refining"] = 100, ["manufacturing"] = 100 },
    };

    [TestCase("zero-g-alloy", Sectors.Smelting)]
    [TestCase("zero-g-crystal", Sectors.Electronics)]
    [TestCase("casimir-lattice", Sectors.Electronics)]
    [TestCase("zero-g-optics", Sectors.Precision)]
    public void ARequiredRecipe_RunsOnlyInOrbit_InItsSector(string id, string sector)
    {
        var recipe = Recipe(id);
        Assert.That(recipe.Sector, Is.EqualTo(sector));
        Assert.That(IndustryTools.LineAccepts(Line(sector, false), recipe), Is.False, "not even on the ground's specialist");
        Assert.That(IndustryTools.LineAccepts(Line(null, true), recipe));
        Assert.That(IndustryTools.LineAccepts(_industry.ProductionLines[_module], recipe));
        Assert.That(ColonyAutomation.LineFor(_industry, new IndustryJob(recipe)), Is.EqualTo(_module));
        Assert.That(Sectors.PointFactor(Line(null, true), recipe), Is.EqualTo(1), "it has no ground speed to beat");
        Assert.That(Sectors.PointFactor(Line(sector, true), recipe), Is.EqualTo(Sectors.SpecialistPoints));
    }

    [Test]
    public void ABonusRecipe_IsFaster_AndScrapsLess_OnlyInOrbit()
    {
        var recipe = Recipe("light-structure");
        Assert.That(IndustryTools.LineAccepts(Line(null, false), recipe) && IndustryTools.LineAccepts(Line(null, true), recipe));
        Assert.That(Sectors.PointFactor(Line(null, false), recipe), Is.EqualTo(1));
        Assert.That(Sectors.PointFactor(Line(null, true), recipe), Is.EqualTo(1.25));
        Assert.That(Sectors.PointFactor(Line(Sectors.Smelting, false), recipe), Is.EqualTo(1.5), "the ground's specialist is as before");
        Assert.That(Sectors.PointFactor(Line(Sectors.Smelting, true), recipe), Is.EqualTo(1.5 * 1.25));
        Assert.That(Sectors.ProcessScrapKg(recipe, _ => 1), Is.EqualTo(4), "4.5 % of 105 kg");
        Assert.That(Sectors.ProcessScrapKg(recipe, _ => 1, zeroGBonus: true), Is.EqualTo(2));
    }

    /// <summary>What a sector's workshop on a station is: in orbit, with its sector.</summary>
    [Test]
    public void ASectorsWorkshopInOrbit_RunsEveryKindOfRecipe()
    {
        var fab = Line(Sectors.Electronics, true);
        var harness = Recipe("power-harness");
        var units = Recipe("control-unit");
        Assert.That(new[] { harness, units, Recipe("casimir-lattice"), Recipe("consumer-goods") }.All(r => IndustryTools.LineAccepts(fab, r)));
        Assert.That(Sectors.PointFactor(fab, harness), Is.EqualTo(1.5), "ordinary work gains nothing from orbit");
        Assert.That(Sectors.PointFactor(fab, units), Is.EqualTo(1.5 * 1.25));
        Assert.That(Sectors.EnergyFactor(fab, units), Is.EqualTo(0.8));
        Assert.That(Sectors.PointFactor(fab, Recipe("zero-g-optics")), Is.EqualTo(0.5), "another sector's work, at the usual half");
        Assert.That(Sectors.PointFactor(fab, Recipe("precision-assembly")), Is.EqualTo(0.5 * 1.25));
        Assert.That(IndustryTools.LineAccepts(Line(null, true), harness), Is.False, "the Zero-G Module is as before");
        Assert.That(IndustryTools.LineAccepts(Line("", true), harness), Is.False);
    }

    [TestCase("light-structure", Sectors.Smelting)]
    [TestCase("electronics", Sectors.Electronics)]
    [TestCase("control-unit", Sectors.Electronics)]
    [TestCase("precision-assembly", Sectors.Precision)]
    [TestCase("lab-instruments", Sectors.Precision)]
    [TestCase("fusion-fuel", Sectors.Chemical)]
    [TestCase("medical-supplies", Sectors.Bio)]
    public void EverySector_HasBonusWork_ThatNeverMakesMassFromNothing(string id, string sector)
    {
        var recipe = Recipe(id);
        Assert.That(recipe.Sector, Is.EqualTo(sector));
        Assert.That(Sectors.ZeroGOf(recipe), Is.EqualTo(Sectors.ZeroGBonus));
        Assert.That(IndustryTools.LineAccepts(Line(null, false), recipe), "it still runs on the ground");
        long input = recipe.ResourceCosts.Values.Sum(), extra = Sectors.ZeroGExtraUnits(recipe, _ => 1);
        Assert.That(recipe.OutputAmount + extra + Sectors.ProcessScrapKg(recipe, _ => 1, zeroGBonus: true), Is.LessThanOrEqualTo(input));
        Assert.That(extra, Is.LessThanOrEqualTo(recipe.OutputAmount * 0.05), "a batch of one stays one");
    }

    [Test]
    public void EveryZeroGTag_IsOneTheEngineKnows()
    {
        foreach (var recipe in _game.StartingGameData.ProcessedMaterials.Values.Where(m => m.ZeroG != null))
            Assert.That(recipe.ZeroG, Is.AnyOf(Sectors.ZeroGBonus, Sectors.ZeroGRequired, "none"), recipe.UniqueID);
        Assert.That(Sectors.ZeroGOf(new ProcessedMaterial { ZeroG = "none" }), Is.Null);
    }

    [Test]
    public void ZeroGOptics_GoIntoLabInstruments_AndOneTechOpensBoth()
    {
        Assert.That(Recipe("lab-instruments").ResourceCosts.Keys, Does.Contain("zero-g-optics"));
        Assert.That(_game.StartingGameData.Techs["tech-lab-instruments"].Unlocks[1], Is.SupersetOf(new[] { "zero-g-optics", "lab-instruments" }));
    }

    [Test]
    public void TheProductionPanel_TagsZeroGLinesAndRecipes()
    {
        var lines = new GameProjector(_game).ProjectEntity(_earth, _earth.FactionOwnerID).GetView<IndustryView>()!.ProductionLines;
        var module = lines.Single(l => l.Id == _module);
        Assert.That(ZeroGUi.LineBadge(module), Is.EqualTo("Zero-G"));
        var orbit = module.Constructibles.Single(c => c.DesignId == "light-structure");
        Assert.That(orbit.PointFactor, Is.EqualTo(1.25));
        Assert.That(ZeroGUi.RecipeTag(module, orbit), Is.EqualTo("+25% Zero-G"));
        Assert.That(ZeroGUi.RecipeNote(module, orbit), Does.Contain("25% faster, with 50% less process scrap"));

        var refinery = lines.First(l => !l.IsOrbital && l.Constructibles.Any(c => c.DesignId == "light-structure"));
        Assert.That(ZeroGUi.LineBadge(refinery), Is.Empty);
        Assert.That(ZeroGUi.RecipeTag(refinery, refinery.Constructibles.Single(c => c.DesignId == "light-structure")), Is.EqualTo("+25% in Zero-G"));
        Assert.That(ZeroGUi.RecipeTag(refinery, refinery.Constructibles.Single(c => c.DesignId == "stainless-steel")), Is.Empty);
        Assert.That(ZeroGUi.RecipeTag(module, orbit with { ZeroG = ZeroGRecipes.Required }), Is.EqualTo("Zero-G required"));
    }

    [Test]
    public void GroundWork_StaysOnTheGround()
    {
        var steel = Recipe("stainless-steel");
        Assert.That(IndustryTools.LineAccepts(_industry.ProductionLines[_module], steel), Is.False);
        Assert.That(IndustryTools.RejectionReason(_industry.ProductionLines[_module], steel), Does.Contain("weightlessness"));
        Assert.That(ColonyAutomation.LineFor(_industry, new IndustryJob(steel)), Is.Not.Null.And.Not.EqualTo(_module));
    }

    [Test]
    public void ADayOnTheModule_MakesMoreThanADayOnAGroundLineOfItsPoints()
    {
        var recipe = (ProcessedMaterial)_info.IndustryDesigns["light-structure"];
        var storage = _earth.Blob<CargoStorageDB>();
        foreach (var id in recipe.ResourceCosts.Keys)
            storage.AddCargoByUnit(_info.Data.CargoGoods.GetAny(id)!, 10_000);
        int points = _industry.ProductionLines[_module].IndustryTypeRates["refining"];
        _industry.ProductionLines["test-ground"] = new() { Name = "Ground", IndustryTypeRates = new Dictionary<string, int> { ["refining"] = points } };

        long Done(string line, out long made)
        {
            var job = new IndustryJob(recipe);
            job.InitialiseJob(50, false);
            IndustryTools.AddJob(_industry, line, job);
            long had = storage.GetUnitsStored(recipe, false);
            IndustryTools.ConstructStuff(_earth);
            made = storage.GetUnitsStored(recipe, false) - had;
            _industry.ProductionLines[line].Jobs.Clear();
            Assert.That(job.NumberCompleted, Is.GreaterThan(0));
            Assert.That(made, Is.EqualTo(job.NumberCompleted * (recipe.OutputAmount + (line == _module ? 2 : 0))));
            return job.NumberCompleted * job.ProductionPointsCost + (job.ProductionPointsCost - job.ProductionPointsLeft);
        }
        long ground = Done("test-ground", out _);
        long orbit = Done(_module, out _);
        _industry.ProductionLines.Remove("test-ground");
        // The first batch also practises the line (2.5 % a batch), the same on both.
        Assert.That(orbit / (double)ground, Is.EqualTo(1.25).Within(0.04));
    }
}
