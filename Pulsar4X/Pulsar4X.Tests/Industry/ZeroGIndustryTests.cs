using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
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
