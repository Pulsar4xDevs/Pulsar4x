using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Regolith sifting (Jon's answers 7 and 8, 9 Dec 2026): a refinery recipe that takes 1,000 kg of regolith and gives back
/// 7 % as the colony's crust minerals, shared by amount x accessibility, without touching the deposits.
/// </summary>
[TestFixture]
public class RegolithSiftingTests
{
    const string Sift = "regolith-sifting";
    const string Regolith = "regolith";

    Game _game = null!;
    Entity _player = null!;
    Entity _earth = null!;

    [SetUp]
    public void Start()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var request = GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        _earth = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => c.FactionOwnerID == _player.Id
                && ((c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth");
        foreach (var line in Industry.ProductionLines.Values)
            line.Jobs.Clear();
    }

    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    IndustryAbilityDB Industry => _earth.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB) ? industryAbilityDB : throw new KeyNotFoundException(nameof(IndustryAbilityDB));
    ProcessedMaterial Recipe => (ProcessedMaterial)Info.IndustryDesigns[Sift];
    IndustryAbilityDB.ProductionLine Refinery => Industry.ProductionLines.Values.First(l => l.IndustryTypeRates.ContainsKey("refining"));
    Dictionary<int, MineralDeposit> Crust => ((_earth.TryGetDataBlob<ColonyInfoDB>(out var earthColonyInfoDB) ? earthColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<MineralsDB>(out var mineralsDB) ? mineralsDB : throw new KeyNotFoundException(nameof(MineralsDB))).Minerals;

    long Stock(string id) => (_earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(Info.Data.CargoGoods.GetAny(id)!, false);

    void SetStock(string id, long units)
    {
        if (!_earth.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var good = Info.Data.CargoGoods.GetAny(id)!;
        long have = storage.GetUnitsStored(good, false);
        if (have > units) storage.RemoveCargoByUnit(good, have - units);
        else if (units > have) storage.AddCargoByUnit(good, units - have);
    }

    IndustryJob QueueSifting(ushort batches)
    {
        var job = new IndustryJob(Info, Sift);
        job.InitialiseJob(batches, false);
        Refinery.Jobs.Add(job);
        return job;
    }

    /// <summary>The refinery's daily pass alone: no warehouse rule queues other jobs that would take the same minerals.</summary>
    void RunDays(int days)
    {
        for (int i = 0; i < days; i++)
        {
            ColonyPowerProcessor.Recalc(_earth);
            IndustryTools.ConstructStuff(_earth);
        }
    }

    [Test]
    public void TheRecipe_IsData_OnTheRefiningLine_AndListedWithTheOtherRecipes()
    {
        var recipe = Recipe;
        Assert.That(recipe.IndustryTypeID, Is.EqualTo("refining"), "answer 8: the existing refinery line");
        Assert.That(recipe.ResourceCosts, Is.EquivalentTo(new Dictionary<string, long> { [Regolith] = 1000 }));
        Assert.That(recipe.IndustryPointCosts, Is.EqualTo(25));
        Assert.That(recipe.BatchEnergy, Is.EqualTo(50));
        Assert.That(recipe.SiftReturnFraction, Is.EqualTo(0.07));
        Assert.That(recipe.OutputAmount, Is.EqualTo(0), "a batch makes nothing of itself");
        Assert.That(Sifting.IsSifting(recipe), Is.True);
        Assert.That(Sifting.IsSifting(Info.IndustryDesigns["space-crete"]), Is.False);
    }

    [Test]
    public void ABatch_Returns70Kg_SharedByAmountTimesAccessibility_WithoutRegolithOrWater()
    {
        var returns = Sifting.Returns(_earth, Recipe);
        Assert.That(returns.Values.Sum(), Is.EqualTo(70), "7 % of 1,000 kg");
        Assert.That(returns.Keys, Does.Not.Contain(Regolith));
        Assert.That(returns.Keys, Does.Not.Contain("water"));

        // The shares follow amount x accessibility of the crust deposits.
        var weights = new Dictionary<string, double>();
        foreach (var (id, deposit) in Crust)
        {
            var mineral = Info.Data.CargoGoods.GetMineral(id);
            if (mineral.UniqueID is Regolith or "water" or "spice")
                continue;
            weights[mineral.UniqueID] = deposit.Amount.Actual * deposit.Accessibility;
        }
        double sum = weights.Values.Sum();
        foreach (var (id, kg) in returns)
            Assert.That(kg, Is.EqualTo(70 * weights[id] / sum).Within(1.0 + 1e-9), id);
        Assert.That(Sifting.Returns(_earth, Recipe), Is.EqualTo(returns), "deterministic");
    }

    [Test]
    public void ARefineryJob_TurnsRegolithIntoMinerals_AndLeavesTheDepositsAlone()
    {
        SetStock(Regolith, 5_000);
        var expected = Sifting.Returns(_earth, Recipe);
        var before = expected.Keys.ToDictionary(id => id, Stock);
        var deposits = Crust.ToDictionary(kv => kv.Key, kv => kv.Value.Amount.Actual);
        var job = QueueSifting(2);

        RunDays(5);

        Assert.That(Refinery.Jobs, Does.Not.Contain(job), "both batches done");
        Assert.That(Stock(Regolith), Is.EqualTo(3_000), "two tonnes sifted");
        foreach (var (id, kg) in expected)
            Assert.That(Stock(id) - before[id], Is.EqualTo(2 * kg), id);
        foreach (var (id, amount) in deposits)
            Assert.That(Crust[id].Amount.Actual, Is.EqualTo(amount), "sifting does not deplete " + Info.Data.CargoGoods.GetAny(id)!.UniqueID);
    }

    // ---- answer 10: auto-sifting above the warehouse IndustryMax ----

    List<IndustryJob> SiftJobs() => Industry.ProductionLines.Values.SelectMany(l => l.Jobs).Where(j => j.ItemGuid == Sift).ToList();

    [Test]
    public void Regolith_MayHaveAnIndustryMax_OtherMineralsStillMayNot()
    {
        Assert.That(StockRules.SetRange(_earth, Regolith, null, null, 1_000, null), Is.Null);
        Assert.That(StockRules.Get(_earth, Regolith)!.IndustryMax, Is.EqualTo(1_000));
        Assert.That(StockRules.HasIndustryMax(_earth, Regolith), Is.True);
        Assert.That(StockRules.SetRange(_earth, "iron", null, null, 1_000, null), Is.Not.Null);
    }

    [Test]
    public void AboveIndustryMax_TheRefineryQueuesSifting_ForTheWholeBatchesOver_AndBurnsItDown()
    {
        SetStock(Regolith, 10_500);
        Assert.That(StockRules.SetRange(_earth, Regolith, null, null, 1_000, null), Is.Null);

        Assert.That(Sifting.QueueAboveIndustryMax(_earth), Is.EqualTo(1));
        var job = SiftJobs().Single();
        Assert.That(Refinery.Jobs, Does.Contain(job), "on the refinery line");
        Assert.That(job.NumberOrdered, Is.EqualTo(9), "9,500 kg over: nine whole batches");
        Assert.That(job.StockRuleCargoId, Is.EqualTo(Regolith), "the warehouse's job");

        RunDays(10);
        Assert.That(Stock(Regolith), Is.EqualTo(1_500), "sifted down to the IndustryMax and the part batch over it");
        Assert.That(SiftJobs(), Is.Empty);
        Assert.That(Sifting.QueueAboveIndustryMax(_earth), Is.EqualTo(0), "under one batch over: nothing more");
    }

    [Test]
    public void RunEveryDay_TheAutoJobDoesNotPileUp_ItGrowsWithTheStock()
    {
        SetStock(Regolith, 10_500);
        Assert.That(StockRules.SetRange(_earth, Regolith, null, null, 1_000, null), Is.Null);
        Sifting.QueueAboveIndustryMax(_earth);
        for (int day = 0; day < 5; day++)
            Assert.That(Sifting.QueueAboveIndustryMax(_earth), Is.EqualTo(0), "day " + day);
        Assert.That(SiftJobs().Single().NumberOrdered, Is.EqualTo(9), "the queued batches count as already handled");

        SetStock(Regolith, 13_500);
        Assert.That(Sifting.QueueAboveIndustryMax(_earth), Is.EqualTo(0), "no second job");
        Assert.That(SiftJobs().Single().NumberOrdered, Is.EqualTo(12), "the new surplus joins the warehouse's own job");
    }

    [Test]
    public void APlayersSiftingJob_CountsAsSupply_AndIsLeftAlone()
    {
        SetStock(Regolith, 10_500);
        var mine = QueueSifting(2);
        Assert.That(StockRules.SetRange(_earth, Regolith, null, null, 1_000, null), Is.Null);

        Assert.That(Sifting.QueueAboveIndustryMax(_earth), Is.EqualTo(1));
        var auto = SiftJobs().Single(j => !ReferenceEquals(j, mine));
        Assert.That(auto.NumberOrdered, Is.EqualTo(7), "10,500 - 2,000 for the player's job - 1,000 kept");
        Assert.That(mine.NumberOrdered, Is.EqualTo(2), "the player's job is not enlarged");
        Assert.That(mine.StockRuleCargoId, Is.Null);

        RunDays(10);
        Assert.That(Stock(Regolith), Is.EqualTo(1_500));
        Assert.That(SiftJobs(), Is.Empty, "both ran");
    }

    [Test]
    public void WithNoRefinery_NothingIsQueued()
    {
        foreach (var line in Industry.ProductionLines.Values)
            line.IndustryTypeRates.Remove("refining");
        SetStock(Regolith, 10_500);
        Assert.That(StockRules.SetRange(_earth, Regolith, null, null, 1_000, null), Is.Null);

        Assert.That(Sifting.QueueAboveIndustryMax(_earth), Is.EqualTo(0));
        Assert.That(SiftJobs(), Is.Empty);
        Assert.That(Stock(Regolith), Is.EqualTo(10_500), "it stays in the store until the mines find it full");
    }

    [Test]
    public void WithNoRule_OrUnderTheMax_NothingIsQueued()
    {
        SetStock(Regolith, 10_500);
        Assert.That(Sifting.QueueAboveIndustryMax(_earth), Is.EqualTo(0), "no rule");
        Assert.That(StockRules.SetRange(_earth, Regolith, null, null, 20_000, null), Is.Null);
        Assert.That(Sifting.QueueAboveIndustryMax(_earth), Is.EqualTo(0), "under the max");
        Assert.That(SiftJobs(), Is.Empty);
    }

    [Test]
    public void WithNothingInTheCrustToSiftFor_TheJobWaits_AndTakesNoRegolith()
    {
        foreach (var id in Crust.Keys.ToList())
        {
            if (Info.Data.CargoGoods.GetMineral(id).UniqueID is not (Regolith or "water"))
                Crust.Remove(id);
        }
        Assert.That(Sifting.CanSift(_earth, Recipe), Is.False);
        SetStock(Regolith, 5_000);
        var job = QueueSifting(1);

        RunDays(3);

        Assert.That(Stock(Regolith), Is.EqualTo(5_000), "no regolith is burned for nothing");
        Assert.That(job.Status, Is.EqualTo(IndustryJobStatus.MissingResources));
        Assert.That(job.WaitReason, Is.EqualTo(Sifting.NoDeposits));
        Assert.That(Refinery.Jobs, Does.Contain(job), "it waits on the line");
    }
}
