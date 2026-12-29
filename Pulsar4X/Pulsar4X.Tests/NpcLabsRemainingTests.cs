using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// The gaps left in NPC labs and industry (docs/plans/npc-labs-remaining.md): the Surface Surveyor for chartered companies, the
/// prefab path of the Economy goal, and power for every company kit.
/// </summary>
[TestFixture]
[NonParallelizable]
public class NpcLabsRemainingTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    static ComponentDesign Design(Entity faction, string designId)
    {
        var info = faction.Blob<FactionInfoDB>();
        if (info.ComponentDesigns.TryGetValue(designId, out var have))
            return have;
        var blueprint = faction.Manager!.Game.StartingGameData.ComponentDesigns[designId];
        info.Data.Unlock(blueprint.TemplateId);
        return ComponentDesignFromJson.Create(faction, info.Data, blueprint);
    }

    [Test]
    public void ACharteredCompany_GetsBothTheSurfaceAndTheCrustSurveyor_ItInherited()
    {
        var game = FactionAiTests.NewGame(12345678);
        var sponsor = FactionAiTests.Faction(game, "Americas Compact").Blob<FactionInfoDB>();
        sponsor.Data.Unlock("geo-surveyor");
        sponsor.Data.Unlock("crust-surveyor");
        var home = sponsor.Colonies.First();
        var colony = FactionSpawner.TrySpawn(game, (StarSystem)home.Manager!, "iron", home, game.TimePulse.GameGlobalDateTime);
        Assert.That(colony, Is.Not.Null);
        var info = game.Factions[colony!.FactionOwnerID].Blob<FactionInfoDB>();
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-geo-surveyor"), Is.True, "the Surface Surveyor");
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-crust-surveyor"), Is.True, "the Crust Surveyor");
    }

    /// <summary>Americas Compact, full of people, with only the prefab infrastructure to build and a factory to make it.</summary>
    static (Game Game, Entity Faction, Entity Colony, ComponentDesign Prefab) PrefabWorld()
    {
        var game = FactionAiTests.NewGame(12345678);
        var faction = FactionAiTests.Faction(game, "Americas Compact");
        var info = faction.Blob<FactionInfoDB>();
        var colony = info.Colonies.Single(c => c.IsValid);
        var prefab = Design(faction, "default-design-infrastructure");
        foreach (var site in info.ComponentDesigns.Values.Where(d => d.TemplateID == "infrastructure-site"))
            site.IsObsolete = true;
        if (FactionAiTools.LineFor(colony, prefab) == null)
            colony.AddComponent(Design(faction, "default-design-factory-site"));
        Assert.That(FactionAiTools.LineFor(colony, prefab), Is.Not.Null);
        FactionAi.Attach(game, faction, FactionAiProfileKind.BureaucraticBloc);
        return (game, faction, colony, prefab);
    }

    static void PlanEconomy(Game game, Entity faction)
    {
        var info = faction.Blob<FactionInfoDB>();
        var db = faction.Blob<FactionAiDB>();
        var situation = FactionSituation.Build(game, faction, info, db, game.TimePulse.GameGlobalDateTime);
        situation.RunwayWithoutLabs = FactionSituation.NoRunwayLimit;
        situation.RunwayWithLabs = FactionSituation.NoRunwayLimit;
        foreach (var cs in situation.Colonies)
            cs.MaxPopulation = cs.People;
        var ctx = new FactionAiContext(game, faction, info, db, db.Profile, FactionAiDifficulty.Normal, situation, new Random(1))
        {
            Goal = FactionGoalType.Economy,
            CommandsLeft = 50,
        };
        new EconomyPlanner().Plan(ctx);
    }

    static List<IndustryJob> Installs(Entity colony)
        => colony.Blob<IndustryAbilityDB>().ProductionLines.Values.SelectMany(l => l.Jobs).Where(j => j.InstallOn != null).ToList();

    static void StockFor(Entity faction, Entity colony, ComponentDesign design)
    {
        var info = faction.Blob<FactionInfoDB>();
        var storage = colony.Blob<CargoStorageDB>();
        foreach (var (id, amount) in design.ResourceCosts)
        {
            Assert.That(LocalConstructionProcessor.TryResolve(info, id, out var cargo), Is.True, id);
            storage.AddCargoByUnitUnbounded(cargo, amount * 3);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void APrefab_IsMadeOnAFactory_AndTheColonyStartsNothingElseMeanwhile(bool withHead)
    {
        var (game, faction, colony, prefab) = PrefabWorld();
        if (!withHead)
            IndustrySeat.Unseat(colony, colony.StarSysDateTime);
        Assert.That(ColonyAutomation.RunsIndustry(colony), Is.EqualTo(withHead));
        StockFor(faction, colony, prefab);
        var db = faction.Blob<FactionAiDB>();

        PlanEconomy(game, faction);
        var job = Installs(colony).Single();
        Assert.That(job.ItemGuid, Is.EqualTo(prefab.UniqueID));
        string sent = withHead ? "AddToConstructionQueueCommand" : "QueueIndustryJobCommand";
        Assert.That(db.Log.Single(d => d.Reason.StartsWith("make and install")).Action, Is.EqualTo(sent));

        int before = db.Log.Count;
        PlanEconomy(game, faction);
        Assert.That(Installs(colony), Has.Count.EqualTo(1), "not made twice");
        Assert.That(db.Builds, Is.Empty, "and no other building is started while it is made");
        Assert.That(colony.Blob<LocalConstructionDB>().BuildQueue, Is.Empty);
        Assert.That(db.Log.Skip(before).Where(d => d.Action == "skip"), Is.Empty, "the busy colony is not looked at");

        var lineId = colony.Blob<IndustryAbilityDB>().ProductionLines.Single(kv => kv.Value.Jobs.Contains(job)).Key;
        prefab.OnConstructionComplete(colony, colony.Blob<CargoStorageDB>(), lineId, job, prefab);
        Assert.That(Installs(colony), Is.Empty);
        Assert.That(colony.Blob<LocalConstructionDB>().BuildQueue.Single().Design.UniqueID, Is.EqualTo(prefab.UniqueID), "the crate goes on the installation queue");
    }

    [Test]
    public void APrefabCrateInTheWarehouse_IsMountedWithoutMaterials()
    {
        var (game, faction, colony, prefab) = PrefabWorld();
        var info = faction.Blob<FactionInfoDB>();
        var storage = colony.Blob<CargoStorageDB>();
        foreach (var id in prefab.ResourceCosts.Keys)
            if (LocalConstructionProcessor.TryResolve(info, id, out var cargo))
                storage.RemoveCargoByUnit(cargo, storage.GetUnitsStored(cargo, false));
        var crate = new ComponentInstance(prefab);
        Assert.That(storage.AddCargoByUnit(crate, 1), Is.EqualTo(1));

        PlanEconomy(game, faction);
        Assert.That(Installs(colony), Is.Empty);
        Assert.That(colony.Blob<LocalConstructionDB>().BuildQueue.Single().Instance, Is.SameAs(crate));
    }

    static FactionAiContext EconomyContext(Game game, Entity faction)
    {
        var info = faction.Blob<FactionInfoDB>();
        var db = faction.Blob<FactionAiDB>();
        var situation = FactionSituation.Build(game, faction, info, db, game.TimePulse.GameGlobalDateTime);
        situation.RunwayWithoutLabs = FactionSituation.NoRunwayLimit;
        situation.RunwayWithLabs = FactionSituation.NoRunwayLimit;
        db.Builds.Clear();
        db.Cooldowns.Clear();
        foreach (var cs in situation.Colonies)
        {
            cs.MaxPopulation = 0; // no infrastructure ahead of the farm
            cs.Colony.Blob<LocalConstructionDB>().BuildQueue.Clear();
        }
        db.Log.Clear();
        return new FactionAiContext(game, faction, info, db, db.Profile, FactionAiDifficulty.Normal, situation, new Random(1))
        {
            Goal = FactionGoalType.Economy,
            CommandsLeft = 50,
        };
    }

    static bool WantsAFarm(FactionAiContext ctx)
    {
        new EconomyPlanner().Plan(ctx);
        return ctx.Db.Log.Any(d => d.Reason.Contains("days of food"));
    }

    [TestCase(WarpTechStart)]
    [TestCase(EarlyTech)]
    public void TheEarthBlocs_StartWithFoodToSpare_AndDoNotChaseAFarm(string scenario)
    {
        var game = GameSetup.NewFromScenario("Data", scenario, 12345).Game;
        FactionAi.Tick(game, game.TimePulse.GameGlobalDateTime);
        foreach (var name in new[] { "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" })
        {
            var faction = FactionAiTests.Faction(game, name);
            var db = faction.Blob<FactionAiDB>();
            Assert.That(db.Kind, Is.EqualTo(FactionAiProfileKind.BureaucraticBloc), name);
            var colony = faction.Blob<FactionInfoDB>().Colonies.First();
            double eat = ColonyNeeds.FoodPerDay(colony);
            Assert.That(ColonyNeeds.Stock(colony, ColonyNeeds.FoodId) / eat, Is.GreaterThan(db.Profile.FoodWaterDays), name + " starts with a stockpile");
            Assert.That(ColonyNeeds.FoodCap(colony) / eat, Is.GreaterThan(db.Profile.FoodWaterDays + 1), name + "'s farms keep it up");
            Assert.That(colony.Blob<ColonyMarketPolicyDB>().Rows["food"].Min / eat, Is.GreaterThan(db.Profile.FoodWaterDays), name + " does not sell it");
            Assert.That(ColonyNeeds.FarmPoints(colony), Is.GreaterThan(eat), name + "'s farms feed it");
            Assert.That(WantsAFarm(EconomyContext(game, faction)), Is.False, name);
        }
    }

    [Test]
    public void AColonyItsFarmsFeed_WantsNoFarm_WhileItsStoreIsNearTheFarmsCap()
    {
        var game = FactionAiTests.NewGame(12345678);
        var faction = FactionAiTests.Faction(game, "Americas Compact");
        FactionAi.Attach(game, faction, FactionAiProfileKind.BureaucraticBloc);
        var info = faction.Blob<FactionInfoDB>();
        var colony = info.Colonies.First();
        // The farms stop just above 30 days of eating, far below the bloc's 90.
        StockRules.WriteAdminRule(colony, "food", null, 450_000, null, null);
        var food = info.Data.CargoGoods.GetAny("food")!;
        var storage = colony.Blob<CargoStorageDB>();
        storage.RemoveCargoByUnit(food, storage.GetUnitsStored(food, false));
        storage.AddCargoByUnit(food, ColonyNeeds.FoodCap(colony));
        Assert.That(ColonyNeeds.DaysOfStock(colony, "food"), Is.LessThan(90));
        Assert.That(WantsAFarm(EconomyContext(game, faction)), Is.False, "a full store");

        storage.RemoveCargoByUnit(food, storage.GetUnitsStored(food, false) / 2);
        Assert.That(WantsAFarm(EconomyContext(game, faction)), Is.True, "a store that is running down");
    }

    [TestCase(FactionAiProfileKind.BureaucraticBloc)]
    [TestCase(FactionAiProfileKind.ColonyEconomy)]
    [TestCase(FactionAiProfileKind.NarrowCompany)]
    [TestCase(FactionAiProfileKind.NimbleExpansion)]
    public void Research_HasCommandsOfItsOwn_WhenEconomyUsesUpThePass(FactionAiProfileKind kind)
    {
        var game = FactionAiTests.NewGame(12345678);
        var now = game.TimePulse.GameGlobalDateTime;
        FactionAi.Tick(game, now);
        var faction = FactionAiTests.Faction(game, "Americas Compact");
        var info = faction.Blob<FactionInfoDB>();
        var db = FactionAi.Attach(game, faction, kind);
        Assert.That(db.Profile.Has(FactionGoalType.Research), Is.True);
        info.Money.AddIncome(now, TransactionCategory.Trade, "test", 1_000_000_000_000m);
        var lab = NpcGeoPlan.Labs(game, faction.Id).Single().Blob<ResearcherDB>();
        while (lab.TechQueue.TryDequeue(out _)) { }
        // Bids to withdraw keep Economy first and use up every command of the pass.
        var busy = new FactionAiBuildIntent { ColonyId = info.Colonies.First().Id, Releasing = true };
        for (int i = 0; i < 10; i++)
            busy.RaisedBid["test-" + i] = null;
        db.Builds.Add(busy);
        db.PassedOver[FactionGoalType.Research] = 3; // left over from an older save

        var ctx = FactionAi.RunPass(game, faction, now.AddDays(1))!;
        string log = string.Join("\n", db.Log.Select(d => d.ToString()));
        Assert.That(db.Faults, Is.Zero, log);
        Assert.That(ctx.SurviveActive || ctx.LabsStopped, Is.False, log);
        int Sent(FactionGoalType goal) => db.Log.Count(d => d.Goal == goal && d.Action.EndsWith("Command"));
        Assert.That(Sent(FactionGoalType.Economy), Is.EqualTo(db.Profile.CommandsPerPass), "Economy used the whole shared budget: " + log);
        Assert.That(Sent(FactionGoalType.Research), Is.InRange(1, FactionAiSettings.ResearchCommandsPerPass), log);
        Assert.That(db.Log.Any(d => d.Goal == FactionGoalType.Research && d.Action == nameof(AddTechToQueueCommand) && d.Accepted), Is.True, log);
        Assert.That(lab.TechQueue.Count, Is.GreaterThan(0));
        Assert.That(db.PassedOver.ContainsKey(FactionGoalType.Research), Is.False);
        Assert.That(ctx.CommandsLeft, Is.Zero, "Research's allowance is not handed to the other goals");
    }

    [TestCase(WarpTechStart)]
    [TestCase(EarlyTech)]
    public void EveryCompanyKit_PowersAllItsFacilitiesWorkingAtOnce_AtTheLargestScale(string scenario)
    {
        var game = GameSetup.NewFromScenario("Data", scenario, 12345).Game;
        var faction = FactionAiTests.Faction(game, "Americas Compact");
        var info = faction.Blob<FactionInfoDB>();
        var home = info.Colonies.First();
        var body = home.Blob<ColonyInfoDB>().PlanetEntity;
        int scale = FactionSpawner.MaxFundedKitScale;
        Assert.That(game.StartingGameData.NpcCompanyKits, Is.Not.Empty);

        var shortOf = new List<string>();
        foreach (var kit in game.StartingGameData.NpcCompanyKits.Values.OrderBy(k => k.UniqueID, StringComparer.Ordinal))
        {
            var installations = FactionSpawner.ScaledInstallations(game, kit, scale);
            var colony = ColonyFactory.CreateFromBlueprint(game, faction, info.Species.First(), (StarSystem)home.Manager!, body, new ColonyBlueprint
            {
                UniqueID = "power-" + kit.UniqueID,
                Name = kit.UniqueID,
                OwnerFaction = "Americas Compact",
                StartingPopulation = FactionSpawner.PeopleForScale(scale),
                StartingCrewPool = 0,
                Installations = installations,
                Cargo = kit.Cargo,
                ComponentDesigns = installations.Select(i => i.Id).Distinct().Where(id => !info.ComponentDesigns.ContainsKey(id)).ToList(),
                SeatAdministrator = true,
                TechFromStartingItems = true,
            }, exactMineralReadings: false);
            FactionSpawner.SeedPlantFuel(colony, info, "");
            ColonyPowerProcessor.Recalc(colony);

            var power = colony.Blob<ColonyPowerDB>();
            Assert.That(power.Delivered_kW, Is.GreaterThan(0), kit.UniqueID + " has a working plant");
            Assert.That(power.Plants.Where(p => p.Note != null).Select(p => p.Note), Is.Empty, kit.UniqueID);
            double working = power.Consumers.Sum(c => c.Nameplate_kW > 0 ? c.Nameplate_kW : c.Draw_kW);
            if (working > power.Delivered_kW)
                shortOf.Add($"{kit.UniqueID}: {working:N0} kW working of {power.Delivered_kW:N0} kW");
        }
        Assert.That(shortOf, Is.Empty);
    }
}
