using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Industry progression v1 (plan §4.2): the scrap blend fixes (input-time blend, trace exotics kept, emptied piles forget
/// their blend), early recyclers leaving residue, the scrap cap and the colony dump, and the Recycler's balance against mining.
/// </summary>
[TestFixture]
public class ScrapResidueDumpTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    Game _game = null!;
    Entity _player = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    Entity PlayerEarth() => Colonies().Single(c => c.FactionOwnerID == _player.Id
        && c.Blob<ColonyInfoDB>().PlanetEntity.Blob<NameDB>().DefaultName == "Earth");

    static FactionInfoDB Info(Entity colony) => colony.Manager!.Game.Factions[colony.FactionOwnerID].Blob<FactionInfoDB>();
    static ICargoable Good(Entity colony, string id) => Info(colony).Data.CargoGoods.GetAny(id)!;

    static void Empty(CargoStorageDB storage, ICargoable good) => storage.RemoveCargoByUnit(good, storage.GetUnitsStored(good, false));

    static void AddDump(Entity colony, double capacityKg)
    {
        var info = Info(colony);
        var design = info.ComponentDesigns["default-design-landfill"];
        Assert.That(design.GetAttribute<DumpAtb>().CapacityKg, Is.EqualTo(50_000_000));
        colony.AddComponent(design);
        Assert.That(Dumps.Capacity(colony), Is.GreaterThanOrEqualTo(capacityKg));
    }

    // ---- blend fixes ----

    [Test]
    public void Cap_KeepsTraceExoticConstituents_InsteadOfFoldingThemIntoOther()
    {
        var mix = new Dictionary<string, double> { ["iron"] = 0.97, ["electronics"] = 0.005, ["rare-earth-elements"] = 0.005, ["nickel"] = 0.02 };
        var capped = BlendMath.Cap(mix);
        Assert.That(capped["electronics"], Is.EqualTo(0.005).Within(1e-9), "a trace exotic is kept");
        Assert.That(capped["rare-earth-elements"], Is.EqualTo(0.005).Within(1e-9));
        Assert.That(capped.ContainsKey(BlendMath.Other), Is.False);
        var plain = BlendMath.Cap(new Dictionary<string, double> { ["iron"] = 0.99, ["nickel"] = 0.01 });
        Assert.That(plain.ContainsKey("nickel"), Is.False, "a plain trace still folds into Other");
    }

    [Test]
    public void AnEmptiedPile_ForgetsItsBlend()
    {
        var earth = PlayerEarth();
        var storage = earth.Blob<CargoStorageDB>();
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        Empty(storage, scrap);
        Blends.Add(storage, scrap, 100, new Dictionary<string, double> { ["copper"] = 1 });
        Assert.That(storage.BlendMaps.ContainsKey(scrap.UniqueID), Is.True);
        storage.RemoveCargoByUnit(scrap, 100);
        Assert.That(storage.BlendMaps.ContainsKey(scrap.UniqueID), Is.False);
        storage.AddCargoByUnit(scrap, 10);
        Assert.That(Blends.Of(storage, scrap), Is.EquivalentTo(Blends.Default(scrap)), "a later plain add takes the default, not the old copper");
    }

    [Test]
    public void ARecyclingJob_KeepsTheBlendItTook_NotTheBlendAtCompletion()
    {
        var earth = PlayerEarth();
        var info = Info(earth);
        var storage = earth.Blob<CargoStorageDB>();
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        var iron = Good(earth, "iron");
        var copper = Good(earth, "copper");
        var recipe = (ProcessedMaterial)info.IndustryDesigns["scrap-recycling"];
        Empty(storage, scrap);
        Blends.Add(storage, scrap, 1000, new Dictionary<string, double> { ["iron"] = 1 });

        var job = new IndustryJob(info, "scrap-recycling");
        var remaining = job.ResourcesRequiredRemaining;
        var take = ScrapRecycling.BeforeTake(earth, storage, recipe, remaining);
        Assert.That(take, Is.Not.Null);
        storage.RemoveCargoByUnit(scrap, 1000);
        remaining[ScrapRecycling.ScrapId] = 0;
        ScrapRecycling.AfterTake(job, take, remaining);
        Assert.That(job.InputBlendKg, Is.EqualTo(1000));

        // Richer scrap arrives before the batch finishes: it does not change what this batch melts.
        Blends.Add(storage, scrap, 1000, new Dictionary<string, double> { ["copper"] = 1 });
        long ironBefore = storage.GetUnitsStored(iron, false), copperBefore = storage.GetUnitsStored(copper, false);
        ScrapRecycling.AddReturns(earth, storage, recipe, job);
        Assert.That(storage.GetUnitsStored(iron, false) - ironBefore, Is.EqualTo(600), "1000 kg of iron scrap at 60 %");
        Assert.That(storage.GetUnitsStored(copper, false), Is.EqualTo(copperBefore), "the copper scrap was not in this batch");
        Assert.That(job.InputBlend, Is.Null, "cleared for the next batch");
    }

    // ---- residue ----

    [Test]
    public void TheEarlyRecycler_RecoversTheEasyConstituents_AndLeavesTheHardOnesAsResidue()
    {
        var earth = PlayerEarth();
        var info = Info(earth);
        var storage = earth.Blob<CargoStorageDB>();
        var residue = Good(earth, ScrapRecycling.ResidueId);
        var recipe = (ProcessedMaterial)info.IndustryDesigns["scrap-recycling"];
        Assert.That(recipe.ScrapLeavesResidue, Is.True);
        var mix = new Dictionary<string, double> { ["iron"] = 0.6, ["titanium"] = 0.2, ["electronics"] = 0.1, [BlendMath.Other] = 0.1 };

        var (returns, residueKg, residueMix) = ScrapRecycling.Split(mix, recipe);
        Assert.That(returns["iron"], Is.EqualTo(360), "1000 x 0.6 x 60 %");
        Assert.That(returns.ContainsKey("titanium") || returns.ContainsKey("electronics"), Is.False);
        Assert.That(residueKg, Is.EqualTo(300), "the hard constituents at full mass");
        Assert.That(residueMix["titanium"], Is.EqualTo(2.0 / 3).Within(1e-9));
        Assert.That(residueKg + returns.Values.Sum(), Is.LessThanOrEqualTo(1000), "mass is conserved");

        Empty(storage, residue);
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        Empty(storage, scrap);
        Blends.Add(storage, scrap, 1000, mix);
        ScrapRecycling.AddReturns(earth, storage, recipe);
        Assert.That(storage.GetUnitsStored(residue, false), Is.EqualTo(300));
        Assert.That(Blends.Of(storage, residue)["electronics"], Is.EqualTo(1.0 / 3).Within(1e-9), "residue keeps its own blend");
    }

    // ---- scrap cap and dump ----

    [Test]
    public void ScrapAboveTheCap_GoesToTheDumpWithItsBlend_AndComesBackForAJob()
    {
        var earth = PlayerEarth();
        var storage = earth.Blob<CargoStorageDB>();
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        AddDump(earth, 1_000_000);
        Empty(storage, scrap);
        Blends.Add(storage, scrap, Dumps.ScrapCapKg + 20_000, new Dictionary<string, double> { ["copper"] = 1 });

        Assert.That(Dumps.RunDay(earth), Is.EqualTo(0), "nothing written off: the dump has room");
        Assert.That(storage.GetUnitsStored(scrap, false), Is.EqualTo(Dumps.ScrapCapKg));
        Assert.That(Dumps.Held(earth, ScrapRecycling.ScrapId), Is.EqualTo(20_000));
        Assert.That(Dumps.BlendOf(earth, ScrapRecycling.ScrapId)["copper"], Is.EqualTo(1).Within(1e-9));

        // Reclaim: a queued job short of scrap gets it back from the dump.
        Empty(storage, scrap);
        long back = Dumps.Reclaim(earth, storage, scrap, 5_000);
        Assert.That(back, Is.EqualTo(5_000));
        Assert.That(Blends.Of(storage, scrap)["copper"], Is.EqualTo(1).Within(1e-9));
        Assert.That(Dumps.Held(earth, ScrapRecycling.ScrapId), Is.EqualTo(15_000));
    }

    [Test]
    public void WithNoDump_ScrapAboveTheCap_IsWrittenOff_NotStored()
    {
        var earth = PlayerEarth();
        var storage = earth.Blob<CargoStorageDB>();
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        Assume.That(Dumps.Capacity(earth), Is.EqualTo(0));
        Empty(storage, scrap);
        storage.AddCargoByUnit(scrap, Dumps.ScrapCapKg + 7_000);
        Assert.That(Dumps.RunDay(earth), Is.EqualTo(7_000));
        Assert.That(storage.GetUnitsStored(scrap, false), Is.EqualTo(Dumps.ScrapCapKg));
    }

    [Test]
    public void AMake_SetsTheScrapCap_AndAnOldIndustryMaxDoesNot()
    {
        var earth = PlayerEarth();
        var storage = earth.Blob<CargoStorageDB>();
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        Assert.That(Pulsar4X.Logistics.StockRules.SetRange(earth, ScrapRecycling.ScrapId, null, null, 1_000, null), Is.Null);
        Assert.That(Dumps.Cap(earth, ScrapRecycling.ScrapId), Is.EqualTo(Dumps.ScrapCapKg), "the player's colony ignores an old IndustryMax");
        Assert.That(Pulsar4X.Logistics.StockRules.SetRange(earth, ScrapRecycling.ScrapId, null, 1_000, null, null), Is.Null);
        Empty(storage, scrap);
        storage.AddCargoByUnit(scrap, 3_000);
        Dumps.RunDay(earth);
        Assert.That(storage.GetUnitsStored(scrap, false), Is.EqualTo(1_000));
    }

    // ---- balance ----

    [Test]
    public void FreshMining_IsCheaperThanRecycling_InPowerAndWorkforce()
    {
        var info = Info(PlayerEarth());
        var recycler = info.ComponentDesigns["default-design-recycler"];
        var mine = info.ComponentDesigns["default-design-start-iron-mine"];
        var recipe = (ProcessedMaterial)info.IndustryDesigns["scrap-recycling"];

        double points = recycler.GetAttribute<IndustryAtb>().IndustryPoints["recycling"];
        double recoveredPerDay = points / recipe.IndustryPointCosts * ScrapRecycling.InputKg(recipe) * recipe.ScrapRecoveryYield!.Value;
        double minedPerDay = mine.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick.Values.Sum();
        Assert.That((double)recycler.CrewReq / recoveredPerDay, Is.GreaterThan((double)mine.CrewReq / minedPerDay), "workers per kg a day");

        double recycleKwhPerKg = recipe.BatchEnergy / (ScrapRecycling.InputKg(recipe) * recipe.ScrapRecoveryYield.Value);
        Assert.That(recycleKwhPerKg, Is.GreaterThan(2.0), "about 2.8 kWh a kg recovered, against about 1 for a mine");
    }
}
