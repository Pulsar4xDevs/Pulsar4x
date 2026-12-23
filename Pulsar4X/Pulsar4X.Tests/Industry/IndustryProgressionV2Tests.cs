using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Industry progression v2 (plan §4.3-4.5): oxygen and the rebalanced fuels, air separation, sector specialists, the facility
/// part families with their process scrap, and the tech-gated recycler that re-processes residue.
/// </summary>
[TestFixture]
public class IndustryProgressionV2Tests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    Game _game = null!;
    Entity _player = null!;

    /// <summary>Set by a test that changes the game: the next test then gets a new one. The others share it.</summary>
    bool _changed = true;

    [SetUp]
    public void SetUp()
    {
        if (!_changed)
            return;
        _changed = false;
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    Entity PlayerOn(string body) => Colonies().First(c => c.FactionOwnerID == _player.Id
        && c.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<NameDB>().DefaultName == body);

    static FactionInfoDB Info(Entity colony) => colony.Manager!.Game.Factions[colony.FactionOwnerID].GetDataBlob<FactionInfoDB>();
    static ICargoable Good(Entity colony, string id) => Info(colony).Data.CargoGoods.GetAny(id)!;
    ProcessedMaterial Recipe(string id) => new(_game.StartingGameData.ProcessedMaterials[id]);
    long MassOf(Entity colony, string id) => Good(colony, id).MassPerUnit;

    // ---- oxygen and fuels ----

    [TestCase("rp-1")]
    [TestCase("methalox")]
    [TestCase("hydrolox")]
    [TestCase("water-electrolysis")]
    [TestCase("regolith-smelting")]
    public void ARecipe_NeverMakesMoreMassThanItTakes(string id)
    {
        var earth = PlayerOn("Earth");
        var recipe = Recipe(id);
        double input = recipe.ResourceCosts.Sum(kv => kv.Value * (double)MassOf(earth, kv.Key));
        double output = (recipe.OutputAmount * MassOf(earth, recipe.UniqueID))
            + (recipe.ByProducts?.Sum(kv => kv.Value * (double)MassOf(earth, kv.Key)) ?? 0);
        Assert.That(output, Is.LessThanOrEqualTo(input));
        Assert.That(output, Is.GreaterThan(0.3 * input), "and loses no more than a believable share");
    }

    [Test]
    public void TheFuels_NowTakeOxygen_AndHydroloxLeavesSpareOxygen()
    {
        Assert.That(Recipe("rp-1").ResourceCosts.ContainsKey(AirSeparation.OxygenId));
        Assert.That(Recipe("methalox").ResourceCosts.ContainsKey(AirSeparation.OxygenId));
        var hydrolox = Recipe("hydrolox");
        Assert.That(hydrolox.ResourceCosts.Keys, Is.EquivalentTo(new[] { "water" }));
        Assert.That(hydrolox.ByProducts![AirSeparation.OxygenId], Is.EqualTo(2426));
        Assert.That(Recipe("rp-1").Sector, Is.EqualTo(Sectors.Chemical));
    }

    [Test]
    public void AHydroloxBatch_AddsItsSpareOxygen_ToTheFluidTanks()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var storage = earth.GetDataBlob<CargoStorageDB>();
        var oxygen = Good(earth, AirSeparation.OxygenId);
        storage.RemoveCargoByUnit(oxygen, storage.GetUnitsStored(oxygen, false));
        Sectors.AddByProducts(earth, storage, Recipe("hydrolox"));
        Assert.That(storage.GetUnitsStored(oxygen, false), Is.EqualTo(2426));
    }

    // ---- air separation ----

    [Test]
    public void EarthAir_GivesOxygenAndArgon_ByMass_AtNinetyPercent()
    {
        var earth = PlayerOn("Earth");
        var yield = AirSeparation.Yield(earth, 100_000);
        Assert.That(yield[AirSeparation.OxygenId], Is.EqualTo(100_000 * 0.231 * 0.9).Within(100_000 * 0.01), "about 23 % of air by mass");
        Assert.That(yield[AirSeparation.ArgonId], Is.InRange(800, 1_400), "about 1.3 % of air by mass");
        Assert.That(yield.Values.Sum(), Is.LessThan(100_000 * 0.9), "nitrogen is not kept");
    }

    [Test]
    public void TheStartingAtmosphereProcessor_FillsEarthsFluidTanksWithOxygen()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        Assert.That(AirSeparation.Capacity(earth), Is.GreaterThan(0), "Earth starts with a processor");
        var storage = earth.GetDataBlob<CargoStorageDB>();
        var oxygen = Good(earth, AirSeparation.OxygenId);
        Assert.That(oxygen.CargoTypeID, Is.EqualTo(FluidTanks.StoreTypeId));
        storage.RemoveCargoByUnit(oxygen, storage.GetUnitsStored(oxygen, false));
        var stored = AirSeparation.RunDays(earth, 1);
        Assert.That(stored.GetValueOrDefault(AirSeparation.OxygenId), Is.GreaterThan(0));
        Assert.That(storage.GetUnitsStored(oxygen, false), Is.EqualTo(stored[AirSeparation.OxygenId]));
    }

    [Test]
    public void MarsAir_GivesArgon_AndAnAirlessMoonGivesNothing()
    {
        var mars = PlayerOn("Mars");
        Assert.That(AirSeparation.Capacity(mars), Is.GreaterThan(0), "Mars starts with a processor");
        Assert.That(AirSeparation.Yield(mars, 100_000).GetValueOrDefault(AirSeparation.ArgonId), Is.GreaterThan(0));
        var luna = Colonies().First(c => c.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<NameDB>().DefaultName == "Luna");
        Assert.That(AirSeparation.Yield(luna, 100_000), Is.Empty);
    }

    [Test]
    public void Luna_HasARegolithDeposit_ForRegolithSmelting()
    {
        var luna = Colonies().First(c => c.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<NameDB>().DefaultName == "Luna");
        var regolith = _game.StartingGameData.Minerals["regolith"].ID;
        Assert.That(luna.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<MineralsDB>().Minerals.ContainsKey(regolith));
        Assert.That(Recipe("regolith-smelting").ByProducts!.Keys, Is.SupersetOf(new[] { "iron", "silicon", "aluminium" }));
        Assert.That(Recipe("regolith-smelting").Sector, Is.EqualTo(Sectors.Smelting));
    }

    // ---- sectors ----

    [Test]
    public void ASpecialist_IsFasterAndCheaperOnItsSector_SlowerOffIt_AndAGeneralistIsUnchanged()
    {
        var steel = Recipe("structural-steel");
        var plastic = Recipe("plastic");
        var smelter = new IndustryAbilityDB.ProductionLine { Sector = Sectors.Smelting };
        var refinery = new IndustryAbilityDB.ProductionLine();
        Assert.That(Sectors.PointFactor(smelter, steel), Is.EqualTo(1.5));
        Assert.That(Sectors.EnergyFactor(smelter, steel), Is.EqualTo(0.8));
        Assert.That(Sectors.PointFactor(smelter, plastic), Is.EqualTo(0.5), "off-sector still runs, so a queue never deadlocks");
        Assert.That(Sectors.EnergyFactor(smelter, plastic), Is.EqualTo(1));
        Assert.That(Sectors.PointFactor(refinery, steel), Is.EqualTo(1));
        Assert.That(Sectors.PointFactor(refinery, plastic), Is.EqualTo(1));
    }

    [Test]
    public void BuildingASpecialist_GivesItsLineTheSector()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var design = Info(earth).ComponentDesigns["default-design-smelter-foundry"];
        earth.AddComponent(design);
        var lines = earth.GetDataBlob<IndustryAbilityDB>().ProductionLines.Values;
        Assert.That(lines.Count(l => l.Sector == Sectors.Smelting), Is.EqualTo(1));
    }

    [Test]
    public void ASmelter_FinishesMoreSteelBatchesADay_ThanItsPoints_AtLessEnergyABatch()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var info = Info(earth);
        var storage = earth.GetDataBlob<CargoStorageDB>();
        var industry = earth.GetDataBlob<IndustryAbilityDB>();
        foreach (var l in industry.ProductionLines.Values)
            l.Jobs.Clear();
        earth.AddComponent(info.ComponentDesigns["default-design-smelter-foundry"]);
        var line = industry.ProductionLines.Single(kv => kv.Value.Sector == Sectors.Smelting).Value;
        storage.AddCargoByUnit(Good(earth, "stainless-steel"), 1_000_000);
        var recipe = (ProcessedMaterial)info.IndustryDesigns["structural-steel"];

        var job = new IndustryJob(info, "structural-steel") { NumberOrdered = 1000 };
        line.Jobs.Add(job);
        IndustryTools.ConstructStuff(earth);
        double generalist = line.IndustryTypeRates["refining"] / (double)recipe.IndustryPointCosts;
        Assert.That(job.NumberCompleted, Is.GreaterThan(1.3 * generalist), "about 1.5x a generalist's batches");
        Assert.That(job.NumberCompleted, Is.LessThanOrEqualTo(1.5 * generalist));
        Assert.That(job.EnergyUsed / job.NumberCompleted, Is.LessThan(recipe.BatchEnergy * 0.9), "0.8x energy a batch, less rounding");
    }

    // ---- parts and process scrap ----

    [TestCase("structural-steel")]
    [TestCase("light-structure")]
    [TestCase("fluid-system")]
    [TestCase("electric-motor")]
    [TestCase("power-harness")]
    [TestCase("control-unit")]
    public void APartBatch_LeavesProcessScrap_ThatClosesItsMassBalance(string id)
    {
        var earth = PlayerOn("Earth");
        var recipe = Recipe(id);
        double input = recipe.ResourceCosts.Sum(kv => kv.Value * (double)MassOf(earth, kv.Key));
        long scrapKg = Sectors.ProcessScrapKg(recipe, k => MassOf(earth, k));
        Assert.That(scrapKg, Is.EqualTo((long)Math.Floor(input * 0.045 + 1e-9)));
        Assert.That(recipe.OutputAmount * MassOf(earth, id) + scrapKg, Is.LessThanOrEqualTo(input));
    }

    [Test]
    public void ProcessScrap_IsBlendedByTheInputs()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var storage = earth.GetDataBlob<CargoStorageDB>();
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        storage.RemoveCargoByUnit(scrap, storage.GetUnitsStored(scrap, false));
        Sectors.AddByProducts(earth, storage, Recipe("structural-steel"));
        Assert.That(storage.GetUnitsStored(scrap, false), Is.EqualTo(4), "105 kg x 4.5 %, rounded down");
        Assert.That(Blends.Of(storage, scrap)["stainless-steel"], Is.EqualTo(1).Within(1e-9));
        Assert.That(Sectors.ProcessScrapKg(Recipe("plastic"), k => MassOf(earth, k)), Is.EqualTo(0), "fluids and chemicals leave none");
    }

    [Test]
    public void TheSpecialistBuildings_AreSiteBuiltFromLocalBulkAndParts()
    {
        var info = Info(PlayerOn("Earth"));
        foreach (var id in new[] { "default-design-smelter-foundry", "default-design-chemical-plant", "default-design-electronics-fab" })
        {
            var costs = info.ComponentDesigns[id].ResourceCosts;
            double total = costs.Values.Sum();
            double bulk = costs.GetValueOrDefault("iron") + costs.GetValueOrDefault("space-crete");
            Assert.That(bulk / total, Is.EqualTo(0.6).Within(0.01), id);
            Assert.That(costs.Keys.Except(new[] { "iron", "space-crete" }),
                Is.SubsetOf(new[] { "structural-steel", "light-structure", "fluid-system", "electric-motor", "power-harness", "control-unit" }), id);
        }
    }

    // ---- advanced recycler ----

    [Test]
    public void TheAdvancedRecycler_IsTechGated_AndRecoversResiduesHardConstituents()
    {
        var info = Info(PlayerOn("Earth"));
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-advanced-recycler"), Is.False, "not at the start");
        Assert.That(info.IndustryDesigns.ContainsKey("residue-reprocessing"), Is.False);

        var recipe = Recipe("residue-reprocessing");
        Assert.That(ScrapRecycling.InputId(recipe), Is.EqualTo(ScrapRecycling.ResidueId));
        Assert.That(recipe.ScrapLeavesResidue, Is.False);
        var mix = new Dictionary<string, double> { ["titanium"] = 0.6, ["electronics"] = 0.4 };
        var (returns, residueKg, _) = ScrapRecycling.Split(mix, recipe);
        long input = ScrapRecycling.InputKg(recipe);
        Assert.That(residueKg, Is.EqualTo(0));
        Assert.That(returns["titanium"], Is.EqualTo((long)Math.Floor(input * 0.6 * recipe.ScrapRecoveryYield!.Value + 1e-9)).Within(1));
        Assert.That(returns["electronics"], Is.GreaterThan(0));
    }
}
