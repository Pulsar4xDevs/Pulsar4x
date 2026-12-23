using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry.Orders;
using Pulsar4X.People;
using Pulsar4X.Logistics;
using Pulsar4X.Energy;
using Pulsar4X.DataStructures;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// NPC labs and industry, session C (Jon, 2 Dec 2026): a chartered company starts with a small construction site,
/// a research lab and the production facility its output needs, runs the player's economy (NpcEconomy), and
/// queues its research on its own lab like the Earth blocs do.
/// </summary>
[TestFixture]
[NonParallelizable]
public class NpcLabsIndustryTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    Game _game = null!;
    Entity _amc = null!;
    StarSystem _sol = null!;
    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        _game = result!.Value.game;
        _game.Settings.EnforceSingleThread = true;
        // These pin NpcGeoPlan, the fallback a faction without a brain runs; FactionAi*Tests cover the brain.
        _game.Settings.FactionAiEnabled = false;
        _amc = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => c.GetDataBlob<NameDB>().DefaultName == "Americas Compact");
        _sol = (StarSystem)_amc.Manager!;
    }

    Entity Spawn(string cargoId)
    {
        _game.NpcCompanies.LastSpawnBySystem.Remove(_sol.ID);
        if (_game.Settings.MaxSpawnedFactions > 0 && _game.Settings.MaxSpawnedFactions < 8)
            _game.Settings.MaxSpawnedFactions = 8;
        var colony = FactionSpawner.TrySpawn(_game, _sol, cargoId, _amc, Now);
        Assert.That(colony, Is.Not.Null, "forced spawn of " + cargoId);
        return colony!;
    }

    static FactionInfoDB Info(Entity colony) => colony.GetFactionOwner.GetDataBlob<FactionInfoDB>();

    static HashSet<string> Installed(Entity colony)
        => colony.GetDataBlob<ComponentInstancesDB>().DesignsAndComponentCount
            .Where(kv => kv.Value > 0).Select(kv => kv.Key.UniqueID).ToHashSet();

    [TestCase("iron", "default-design-iron-mine")]
    [TestCase("stainless-steel", "default-design-refinery-site")]
    [TestCase("consumer-goods", "default-design-factory-site")]
    [TestCase("food", "default-design-farm-site")]
    public void ACharter_StartsWithASmallConstructionSite_ALab_AndTheFacilityItsOutputNeeds(string cargoId, string producer)
    {
        var colony = Spawn(cargoId);
        var installed = Installed(colony);
        Assert.That(installed, Does.Contain("default-design-local-construction-site"));
        Assert.That(installed, Does.Contain("default-design-research-lab"));
        Assert.That(installed, Does.Contain(producer), cargoId + " is made by " + producer);
        Assert.That(colony.TryGetDataBlob<LocalConstructionDB>(out var site) && site.PointsPerDay > 0, Is.True, "the site gives installation points");
        // A charter that must cover more than one kit's output is sent several kits (FactionSpawner.KitScale), each with its lab.
        int labs = colony.GetDataBlob<ComponentInstancesDB>().DesignsAndComponentCount.Single(kv => kv.Key.UniqueID == "default-design-research-lab").Value;
        Assert.That(NpcGeoPlan.Labs(_game, colony.FactionOwnerID), Has.Count.EqualTo(labs), "one lab entity per lab built, owned by the company");
    }

    [Test]
    public void ACharteredCompany_RunsThePlayersEconomy_AndPaysWages()
    {
        var colony = Spawn("iron");
        var info = Info(colony);
        Assert.That(info.NpcEconomy, Is.True);
        Assert.That(FactionSpending.PaysWages(_game, colony.FactionOwnerID), Is.True);
        Assert.That(info.AutoHires, Is.True);
    }

    [Test]
    public void ACharteredCompany_QueuesItsResearchOnItsOwnLab_AndTheLabDayAddsPoints()
    {
        var colony = Spawn("iron");
        var info = Info(colony);
        var cols = info.Colonies.ToList();
        string? next = NpcGeoPlan.NextTech(info, cols);
        Assert.That(next, Is.Not.Null, "the company has an open geo tech to research");
        int levelBefore = info.Data.Techs[next!].Level;

        FactionSpawner.TickSystem(_game, _sol, Now);

        var lab = NpcGeoPlan.Labs(_game, colony.FactionOwnerID).Single();
        var researcher = lab.GetDataBlob<ResearcherDB>();
        Assert.That(researcher.TechQueue.Contains(next), Is.True, next + " queued on the company's lab");
        Assert.That(info.Data.Techs[next].Level, Is.EqualTo(levelBefore), "not granted by the month tick");
        Assert.That(info.Money.GetAllTransactions().Any(t => t.Category == TransactionCategory.Research), Is.False, "no lump-sum research bill");

        int progress = info.Data.Techs[next].ResearchProgress;
        new ResearchProcessor().DoResearch(lab, Now);
        Assert.That(info.Data.Techs[next].ResearchProgress, Is.GreaterThan(progress), "the lab is powered and paid for, so its day adds points");
        Assert.That(info.AccruedResearch, Is.GreaterThan(0m), "the lab day is on the month's research bill");
    }

    [Test]
    public void ACharteredCompany_BuildsOnItsOwnConstructionSite_FromWarehouseMaterials()
    {
        var colony = Spawn("iron");
        var info = Info(colony);
        var lab = info.ComponentDesigns["default-design-research-lab"];
        var storage = colony.GetDataBlob<CargoStorageDB>();
        foreach (var (id, amount) in lab.ResourceCosts)
        {
            Assert.That(LocalConstructionProcessor.TryResolve(info, id, out var cargo), Is.True, id);
            long have = storage.GetUnitsStored(cargo, false);
            if (have < amount)
                storage.AddCargoByUnitUnbounded(cargo, amount - have);
        }
        var site = colony.GetDataBlob<LocalConstructionDB>();
        Assert.That(NpcGeoPlan.TryQueueBuild(_game, info, colony, lab), Is.True, "queued through AddToConstructionQueueOrder");
        Assert.That(site.BuildQueue.Count(j => j.Design.UniqueID == lab.UniqueID), Is.EqualTo(1));
        Assert.That(NpcGeoPlan.TryQueueBuild(_game, info, colony, lab), Is.True);
        Assert.That(site.BuildQueue.Count(j => j.Design.UniqueID == lab.UniqueID), Is.EqualTo(1), "not queued twice");

        var processor = new LocalConstructionProcessor();
        int days = 0;
        while (site.BuildQueue.Count > 0 && days++ < 20_000)
            processor.ProcessEntity(colony, 86_400);
        Assert.That(site.BuildQueue, Is.Empty);
        Assert.That(NpcGeoPlan.Labs(_game, colony.FactionOwnerID), Has.Count.EqualTo(2), "a second lab, built at the site's pace");
        Assert.That(days, Is.GreaterThan(1));
    }

    [Test]
    public void ACharteredCompany_ShortOfMaterials_QueuesNothing_AndAsksTheMarket()
    {
        var colony = Spawn("iron");
        var info = Info(colony);
        var lab = info.ComponentDesigns["default-design-research-lab"];
        var storage = colony.GetDataBlob<CargoStorageDB>();
        foreach (var id in lab.ResourceCosts.Keys)
            if (LocalConstructionProcessor.TryResolve(info, id, out var cargo))
                storage.RemoveCargoByUnit(cargo, storage.GetUnitsStored(cargo, false));
        Assert.That(NpcGeoPlan.TryQueueBuild(_game, info, colony, lab), Is.False);
        Assert.That(colony.GetDataBlob<LocalConstructionDB>().BuildQueue, Is.Empty);
        Assert.That(lab.ResourceCosts.Keys.All(id => (StockRules.Get(colony, id)?.MarketMin ?? 0) >= lab.ResourceCosts[id]),
            Is.True, "a buy-and-hold row for every missing input");
        Assert.That(lab.ResourceCosts.Keys.All(id => StockRules.Get(colony, id) is { AdminSet: false }),
            Is.True, "the hold was set through SetStockRange, not WriteAdminRule");
    }

    [Test]
    public void AStartLab_HasOnlyTheOldScientistTeam_UntilACommanderIsHired()
    {
        var earth = _amc;
        var labs = NpcGeoPlan.Labs(_game, earth.FactionOwnerID);
        Assert.That(labs, Is.Not.Empty, "Americas Compact starts with a lab");
        Assert.That(labs.All(l => l.GetDataBlob<ResearcherDB>().ScientistId < 0), Is.True, "no commander in the chair yet");
        Assert.That(earth.GetDataBlob<TeamsHousedDB>().TeamsByType.TryGetValue(TeamTypes.Science, out var science) && science.Count > 0,
            Is.True, "the start-game Scientist team is housed, which used to block AutoHire");

        Recruitment.Refresh(earth, Now);
        var lab = labs.Single();
        Assert.That(lab.GetDataBlob<ResearcherDB>().ScientistId, Is.GreaterThanOrEqualTo(0),
            "AutoHire hired a lab technician into the empty chair");
        Assert.That(_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<CommanderDB>())
            .Single(c => c.Id == lab.GetDataBlob<ResearcherDB>().ScientistId)
            .GetDataBlob<CommanderDB>().Type, Is.EqualTo(CommanderTypes.Scientist));
    }

    [Test]
    public void ACharteredCompany_HiresACommanderScientist_AndReseatsIfTheChairIsEmptied()
    {
        var colony = Spawn("iron");
        var lab = NpcGeoPlan.Labs(_game, colony.FactionOwnerID).Single();
        Assert.That(lab.GetDataBlob<ResearcherDB>().ScientistId, Is.LessThan(0), "the kit scientist team is not a lab chair");

        Recruitment.Refresh(colony, Now);
        FactionSpawner.TickSystem(_game, _sol, Now);
        int scientistId = lab.GetDataBlob<ResearcherDB>().ScientistId;
        Assert.That(scientistId, Is.GreaterThanOrEqualTo(0), "hired and seated through the recruitment path");

        // The tech is now queued (or will be). Empty the chair; the next planner pass must retry seating,
        // not return early just because the tech is already in the queue.
        _game.OrderHandler.HandleOrder(UnassignScientistOrder.Create(lab, scientistId));
        Assert.That(lab.GetDataBlob<ResearcherDB>().ScientistId, Is.LessThan(0));
        FactionSpawner.TickSystem(_game, _sol, Now);
        Assert.That(lab.GetDataBlob<ResearcherDB>().ScientistId, Is.EqualTo(scientistId), "the same free commander was reseated");
    }

    [Test]
    public void AConstructionHold_UsesThePlayersOpeningBid_ThenReopensAtARisenAsk_AndClearsWhenBuilt()
    {
        var colony = Spawn("iron");
        var info = Info(colony);
        var lab = info.ComponentDesigns["default-design-research-lab"];
        var storage = colony.GetDataBlob<CargoStorageDB>();
        foreach (var id in lab.ResourceCosts.Keys)
            if (LocalConstructionProcessor.TryResolve(info, id, out var cargo))
                storage.RemoveCargoByUnit(cargo, storage.GetUnitsStored(cargo, false));

        Assert.That(NpcGeoPlan.TryQueueBuild(_game, info, colony, lab), Is.False);
        var shortId = lab.ResourceCosts.Keys.First(id => (StockRules.Get(colony, id)?.MarketMin ?? 0) > 0);
        var rule = StockRules.Get(colony, shortId)!;
        Assert.That(rule.AdminSet, Is.False, "SetStockRange, not an admin rule");
        long holdMin = rule.MarketMin!.Value;
        colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy);
        Assert.That(policy!.Rows[shortId].Bid, Is.GreaterThanOrEqualTo(StockRules.OpeningBid(_game, colony, info, shortId)),
            "RequestHold opens at the player's opening bid (the best available ask)");

        // The best ask rises: the next pass re-opens the bid there, through the player's SetMarketPolicyCommand.
        decimal raised = policy.Rows[shortId].Bid * 2;
        colony.GetDataBlob<ColonyMarketPolicyDB>().Rows[shortId].Ask = raised;
        MarketBook.SetListing(_amc, new MarketListing { CargoId = shortId, SellQuantity = 1_000_000, Ask = raised });
        colony.GetDataBlob<LocalConstructionDB>().MaterialHolds[shortId].Touched = true;
        NpcGeoPlan.SettleConstructionHolds(_game, new[] { colony });
        Assert.That(policy.Rows[shortId].Bid, Is.GreaterThanOrEqualTo(StockRules.OpeningBid(_game, colony, info, shortId)),
            "bid follows the best ask");

        // Materials arrive and the job is built: the next settle (no longer touched, queue empty) restores the range.
        foreach (var (id, amount) in lab.ResourceCosts)
        {
            LocalConstructionProcessor.TryResolve(info, id, out var cargo);
            storage.AddCargoByUnitUnbounded(cargo, amount);
        }
        Assert.That(NpcGeoPlan.TryQueueBuild(_game, info, colony, lab), Is.True);
        var site = colony.GetDataBlob<LocalConstructionDB>();
        var processor = new LocalConstructionProcessor();
        int days = 0;
        while (site.BuildQueue.Count > 0 && days++ < 20_000)
            processor.ProcessEntity(colony, 86_400);
        Assert.That(site.BuildQueue, Is.Empty);
        foreach (var h in site.MaterialHolds.Values)
            h.Touched = false;
        NpcGeoPlan.SettleConstructionHolds(_game, new[] { colony });
        var after = StockRules.Get(colony, shortId);
        Assert.That(after?.MarketMin ?? 0, Is.LessThan(holdMin), "the construction hold was lowered once the job no longer needed it");
    }
    [TestCase("Luna Concord")]
    [TestCase("Ceres Depot")]
    public void LunaAndCeres_StartWithALabAndAnL1ConstructionSite_AndTheLabRuns(string colonyName)
    {
        var colony = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => c.GetDataBlob<NameDB>().DefaultName == colonyName);
        var installed = Installed(colony);
        Assert.That(installed, Does.Contain("default-design-local-construction-site"));
        Assert.That(installed, Does.Contain("default-design-research-lab"));
        Assert.That(colony.GetDataBlob<LocalConstructionDB>().PointsPerDay, Is.GreaterThan(0), "the site can build");
        Assert.That(colony.GetFactionOwner.GetDataBlob<FactionInfoDB>().ComponentDesigns.ContainsKey("default-design-research-lab"), Is.True);
        var lab = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ResearcherDB>())
            .Where(l => l.FactionOwnerID == colony.FactionOwnerID).ToList();
        Assert.That(lab, Is.Not.Empty, "the faction owns a lab chair");
        Assert.That(colony.GetDataBlob<ColonyPowerDB>().Balance_kW, Is.GreaterThanOrEqualTo(0), "the lab and site are powered");

        var finfo = colony.GetFactionOwner.GetDataBlob<FactionInfoDB>();
        string? next = NpcGeoPlan.NextTech(finfo, new[] { colony });
        FactionSpawner.TickSystem(_game, _sol, Now);
        // Ceres has no mine yet and its survey techs are already open, so it has nothing to research until it builds one.
        if (colonyName == "Luna Concord")
            Assert.That(next, Is.Not.Null, "Luna mines, so it has a mining tech to research");
        if (next != null)
            Assert.That(lab.Any(l => l.GetDataBlob<ResearcherDB>().TechQueue.Contains(next)), Is.True,
                colonyName + " queues " + next + " on its own lab");
    }
}
