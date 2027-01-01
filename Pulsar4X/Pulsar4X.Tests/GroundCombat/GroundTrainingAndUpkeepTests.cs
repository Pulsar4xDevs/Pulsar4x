using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.GroundCombat;

[TestFixture]
public class GroundTrainingAndUpkeepTests
{
    static (Game Game, Entity PlayerFaction, Entity Earth) CreateScenario(string scenarioId)
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), scenarioId);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 4242))!.Value;
        created.game.Settings.EnforceSingleThread = true;
        var earth = created.game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == created.faction.Id);
        return (created.game, created.faction, earth);
    }

    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void GroundTrainingBase_StatsAndScenarioPlacement(string scenarioId)
    {
        var (game, player, earth) = CreateScenario(scenarioId);

        // Verify template & default 200-place design stats
        var info = player.Need<FactionInfoDB>();
        Assert.That(info.InternalComponentDesigns.TryGetValue("default-design-ground-training-base", out var design), Is.True);
        Assert.That(design!.MassPerUnit, Is.EqualTo(40_000).Within(1), "30 t + 50 kg * 200 = 40 t");
        Assert.That(design.IndustryPointCosts, Is.EqualTo(20_000).Within(1), "40,000 * 0.5 = 20,000 BP");
        Assert.That(design.CrewReq, Is.EqualTo(20), "10 + 200/20 = 20 staff");
        Assert.That(design.ResourceCosts["structural-steel"], Is.EqualTo(20_000).Within(1));
        Assert.That(design.ResourceCosts["space-crete"], Is.EqualTo(12_000).Within(1));
        Assert.That(design.ResourceCosts["light-structure"], Is.EqualTo(4_000).Within(1));
        Assert.That(design.ResourceCosts["power-harness"], Is.EqualTo(4_000).Within(1));

        // Player Earth starts with 1 base (200 capacity, 200 trained ready)
        Assert.That(GroundTraining.HousingCapacity(earth), Is.EqualTo(200));
        Assert.That(GroundTraining.TrainedSoldiers(earth), Is.EqualTo(200));

        // All 3 Earth blocs start with 1 base; Luna, Ceres, Mars start without one
        var allColonies = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
        var earthBlocs = allColonies.Where(c =>
            c.FactionOwnerID != player.Id &&
            c.Need<ColonyInfoDB>().PlanetEntity == earth.Need<ColonyInfoDB>().PlanetEntity).ToList();
        Assert.That(earthBlocs.Count, Is.EqualTo(3));
        foreach (var bloc in earthBlocs)
        {
            Assert.That(GroundTraining.HousingCapacity(bloc), Is.EqualTo(200), bloc.GetDefaultName());
            Assert.That(GroundTraining.TrainedSoldiers(bloc), Is.EqualTo(200), bloc.GetDefaultName());
        }

        var nonEarth = allColonies.Where(c => c.Need<ColonyInfoDB>().PlanetEntity != earth.Need<ColonyInfoDB>().PlanetEntity).ToList();
        Assert.That(nonEarth, Is.Not.Empty);
        foreach (var c in nonEarth)
            Assert.That(GroundTraining.HousingCapacity(c), Is.EqualTo(0), $"{c.GetDefaultName()} should not start with a Ground Training Base");
    }

    [Test]
    public void GroundTrainingBase_TrainsCiviliansOverOneMonth_AndCapsAtCapacity()
    {
        var (game, player, earth) = CreateScenario("Pulsar4x.Scenario.WarpTechStart");
        var db = earth.Need<GroundTrainingDB>();
        db.TrainedSoldiers = 0;
        db.InTraining = 0;
        db.TrainingProgress = 0;

        long popBefore = Workforce.PopulationOf(earth);

        // Day 1 enrolls 200 civilians into training
        GroundTraining.RunDays(earth, 1);
        Assert.That(GroundTraining.InTraining(earth), Is.EqualTo(200));
        Assert.That(Workforce.PopulationOf(earth), Is.EqualTo(popBefore - 200));

        // After 15 more days, ~100 have graduated and ~100 remain in training
        GroundTraining.RunDays(earth, 15);
        Assert.That(GroundTraining.TrainedSoldiers(earth), Is.InRange(95, 105));
        Assert.That(GroundTraining.TrainedSoldiers(earth) + GroundTraining.InTraining(earth), Is.EqualTo(200));

        // After 20 more days (36 total), all 200 are trained and no extra civilians are drained
        GroundTraining.RunDays(earth, 20);
        Assert.That(GroundTraining.TrainedSoldiers(earth), Is.EqualTo(200));
        Assert.That(GroundTraining.InTraining(earth), Is.EqualTo(0));
        Assert.That(Workforce.PopulationOf(earth), Is.EqualTo(popBefore - 200), "must cap at base capacity and not drain workforce");
    }

    /// <summary>Soldiers the colony's base trains in 12 days from a full course, its usual 80 when nothing holds it back.</summary>
    static int TrainedIn12Days(Entity colony)
    {
        var db = colony.Need<GroundTrainingDB>();
        (db.TrainedSoldiers, db.InTraining, db.TrainingProgress) = (0, 200, 0);
        GroundTraining.RunDays(colony, 12);
        return db.TrainedSoldiers;
    }

    /// <summary>A colony whose base has all the power and staff it asks for, and whose people are neither glad nor sorry.</summary>
    static Entity ContentEarth()
    {
        var (_, _, earth) = CreateScenario("Pulsar4x.Scenario.WarpTechStart");
        Workforce.Ensure(earth);
        ColonyPowerProcessor.Recalc(earth);
        earth.Need<ColonyNeedsDB>().Satisfaction = 50;
        Assert.That(ColonyPowerProcessor.Satisfaction(earth, PowerTier.Control), Is.EqualTo(1));
        Assert.That(Workforce.Share(earth, StaffTier.Control), Is.EqualTo(1));
        Assert.That(TrainedIn12Days(earth), Is.EqualTo(80), "200 places a 30-day month");
        return earth;
    }

    [Test]
    public void TrainingSlows_InABlackout()
    {
        var earth = ContentEarth();
        var power = earth.Need<ColonyPowerDB>();
        Assert.That(power.DemandByTier[PowerTier.Control], Is.GreaterThan(0), "the base draws from the Control tier");

        power.TierSatisfaction[PowerTier.Industry] = 0;
        Assert.That(TrainedIn12Days(earth), Is.EqualTo(80), "industry's power is not the base's");
        power.TierSatisfaction[PowerTier.Control] = 0.5;
        Assert.That(TrainedIn12Days(earth), Is.EqualTo(40));
        power.TierSatisfaction[PowerTier.Control] = 0;
        Assert.That(TrainedIn12Days(earth), Is.EqualTo(0));
    }

    [Test]
    public void TrainingSlows_WhenTheBaseIsShortOfStaff()
    {
        var earth = ContentEarth();
        var staff = earth.Need<ColonyWorkforceDB>();
        staff.TierStaffing[StaffTier.Industry] = 0;
        Assert.That(TrainedIn12Days(earth), Is.EqualTo(80), "industry's workers are not the base's");
        staff.TierStaffing[StaffTier.Control] = 0.25;
        Assert.That(TrainedIn12Days(earth), Is.EqualTo(20));
    }

    [Test]
    public void TrainingSlows_InAnOccupiedColony()
    {
        var earth = ContentEarth();
        earth.SetDataBlob(new ColonyOccupationDB { Control = 20 });
        double share = ColonyOccupations.OutputShare(earth);
        Assert.That(share, Is.EqualTo(0.4).Within(1e-9), "a quarter with no control, and a fifth of the rest");
        Assert.That(TrainedIn12Days(earth), Is.EqualTo(32), "the occupation counts once");
    }

    [Test]
    public void ArmyWages_BaseRateAndBilletingSurcharge_BookMonthlyLedgerLine()
    {
        var (game, player, earth) = CreateScenario("Pulsar4x.Scenario.WarpTechStart");
        // Raise 25 rifle sections = 250 soldiers at Earth (housing capacity = 200 -> 200 @ 4 cr + 50 @ 5 cr = 1,050 cr/day)
        var groups = new Dictionary<string, int> { ["rifle-section"] = 25 };
        GroundArmies.Raise(earth, "First Corps", groups, ArmyPosture.Defend);

        decimal perDay = GroundArmyUpkeep.ArmyWagesPerDay(game, player.Id, Pulsar4X.Engine.GameSettings.DefaultArmyWagePerDay, out long active, out long excess);
        Assert.That(active, Is.EqualTo(250));
        Assert.That(excess, Is.EqualTo(50));
        Assert.That(perDay, Is.EqualTo(200 * 4m + 50 * 5m)); // 1050 cr/day

        // Accrue across a month boundary and verify TransactionCategory.ArmyWages ledger entry
        var start = game.TimePulse.GameGlobalDateTime;
        var info = player.Need<FactionInfoDB>();
        info.LastCrewPayday = null;
        info.AccrualMonth = null;
        FactionSpending.PayDay(game, player.Id, start);
        var nextMonth = new DateTime(start.Year, start.Month, 1).AddMonths(1);
        FactionSpending.PayDay(game, player.Id, nextMonth);

        var armyTx = info.Money.GetAllTransactions().Where(t => t.Category == TransactionCategory.ArmyWages).ToList();
        Assert.That(armyTx, Has.Count.EqualTo(1));
        Assert.That(armyTx[0].Amount, Is.LessThan(0m));
        Assert.That(armyTx[0].Description, Does.Contain("Army wages"));
    }

    [Test]
    public void ArmyConsumables_AreFoodAndWater_WhereTheArmyIs_AndNothingOnceItHasGone()
    {
        var (game, player, earth) = CreateScenario("Pulsar4x.Scenario.WarpTechStart");
        var data = player.Need<FactionInfoDB>().Data;
        var store = earth.Need<CargoStorageDB>();

        // Ensure known stocks of food, water, iron, precision-assembly, hydrocarbons
        foreach (var (id, kg) in new[] { (ColonyNeeds.FoodId, 100_000.0), (ColonyNeeds.WaterId, 100_000.0), ("iron", 100_000.0), ("precision-assembly", 10_000.0), ("hydrocarbons", 100_000.0) })
            CargoTransferProcessor.AddRemoveCargoMass(earth, data.CargoGoods.GetAny(id)!, kg);

        double StockKg(string id)
        {
            var item = data.CargoGoods.GetAny(id)!;
            return store.GetUnitsStored(item, false) * (double)item.MassPerUnit;
        }

        // 10 rifle sections (100 soldiers) + 1 tank squad (3 tanks, 12 crew) = 112 soldiers, 3 motorized vehicles
        var army = GroundArmies.Raise(earth, "Armoured Column", new Dictionary<string, int> { ["rifle-section"] = 10, ["tank-squad"] = 1 }, ArmyPosture.Defend);
        var now = game.TimePulse.GameGlobalDateTime;

        // At home: food and water, and no goods of ammunition, as its magazines are full
        double food0 = StockKg(ColonyNeeds.FoodId), water0 = StockKg(ColonyNeeds.WaterId), iron0 = StockKg("iron"), prec0 = StockKg("precision-assembly"), fuel0 = StockKg("hydrocarbons");
        GroundArmyUpkeep.ConsumeSupplies(earth, 1, now);
        Assert.That(food0 - StockKg(ColonyNeeds.FoodId), Is.EqualTo(112 * 0.5).Within(2));
        Assert.That(water0 - StockKg(ColonyNeeds.WaterId), Is.EqualTo(112 * 1.5).Within(2));
        Assert.That(iron0 - StockKg("iron"), Is.EqualTo(0).Within(0.1));
        Assert.That(prec0 - StockKg("precision-assembly"), Is.EqualTo(0).Within(0.1));
        Assert.That(fuel0 - StockKg("hydrocarbons"), Is.EqualTo(0).Within(0.1));

        // On the march, once out of reach of the colony, it lives on what it carries.
        var earthBlocs = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID != player.Id && c.Need<ColonyInfoDB>().PlanetEntity == earth.Need<ColonyInfoDB>().PlanetEntity)
            .ToList();
        bool marched = earthBlocs.Any(b => GroundArmies.SiteOf(b) is { } s && GroundArmies.March(army, s, now));
        Assert.That(marched, Is.True, "expected at least one land-reachable Earth bloc");

        var then = now.AddDays(2);
        Assert.That(GroundFuel.ColonyAt(army, then), Is.Null);
        double[] All() => new[] { ColonyNeeds.FoodId, ColonyNeeds.WaterId, "iron", "precision-assembly", "hydrocarbons" }.Select(StockKg).ToArray();
        var before = All();
        GroundArmyUpkeep.ConsumeSupplies(earth, 1, then);
        Assert.That(All(), Is.EqualTo(before));
    }

    [Test]
    public void DisbandArmyCommand_ReturnsSoldiersToPopulation_AndRemovesArmy()
    {
        var (game, player, earth) = CreateScenario("Pulsar4x.Scenario.WarpTechStart");
        using var server = new EngineGameServer(game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = player.Id }).Session!;

        var army = GroundArmies.Raise(earth, "Home Guard", new Dictionary<string, int> { ["rifle-section"] = 5 }, ArmyPosture.Defend);
        long popBefore = Workforce.PopulationOf(earth);

        var result = server.SubmitCommand(session, new DisbandArmyCommand(army.Id));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(army.IsValid, Is.False);
        Assert.That(Workforce.PopulationOf(earth), Is.EqualTo(popBefore + 50));
        Assert.That(server.GetGroundForces(session).Armies, Is.Empty);
    }
}
