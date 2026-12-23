using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Luna Concord on the Early Tech start. Its days of water count the farms' draw as well as the people's, and, hands-off for a year,
/// it stays solvent (its life-support levy, <see cref="FactionInfoDB.TaxPerPersonPerMonth"/>, pays its staff) and keeps its water
/// (its water sector: four Prefab Ice Harvesters melt Luna's crust ice, <see cref="WaterSector.SourceDays"/>, and the Luna Treatment
/// Plant recovers its waste water, <see cref="WaterSector.TreatDays"/>).
/// </summary>
[TestFixture]
[NonParallelizable]
public class LunaConcordSurvivalTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    static (Game game, Entity luna, Entity colony) Start()
    {
        var created = GameSetup.NewFromScenario("Data", EarlyTech, 12345);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        created.System.IncrementExternalObserver(priority: true);
        var luna = game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Luna Concord");
        if (!luna.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var colony = factionInfoDB.Colonies.Single(c => c.IsValid);
        return (game, luna, colony);
    }

    static ColonySituation Situation(Game game, Entity luna, Entity colony)
        => FactionSituation.Build(game, luna, luna.TryGetDataBlob<FactionInfoDB>(out var lunaFactionInfoDB) ? lunaFactionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB)), luna.TryGetDataBlob<FactionAiDB>(out var factionAiDB) ? factionAiDB : throw new KeyNotFoundException(nameof(FactionAiDB)), game.TimePulse.GameGlobalDateTime)
            .Colonies.Single(c => c.Colony == colony);

    [Test]
    public void TheDaysOfWater_CountTheFarmsDraw_AsWellAsThePeoples()
    {
        var (game, luna, colony) = Start();
        double people = ColonyNeeds.WaterPerDay(colony);
        double farms = ColonyNeeds.FarmWaterPerDay(colony);
        long stock = ColonyNeeds.Stock(colony, ColonyNeeds.WaterId);
        Assert.That(people, Is.EqualTo(120_000), "10 kg a person a day");
        // Four farms grow up to 8,000 kg a day; with the food stock at its cap they only replace the 6,000 eaten.
        Assert.That(farms, Is.EqualTo(ColonyNeeds.FoodPerDay(colony)).Within(1));
        Assert.That(ColonyNeeds.WaterUsePerDay(colony), Is.EqualTo(people + farms));
        double days = stock / (people + farms);
        Assert.That(Situation(game, luna, colony).WaterDays, Is.EqualTo(days).Within(0.01));
        Assert.That(ColonyNeeds.DaysOfStock(colony, ColonyNeeds.WaterId), Is.EqualTo(days).Within(0.01));
        Assert.That(days, Is.LessThan(stock / people), "fewer days than the people alone would give");

        // With room under the food cap the farms run at their full rate.
        if (!luna.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var food = factionInfoDB.Data.CargoGoods.GetAny(ColonyNeeds.Good(colony, ColonyNeeds.FoodId));
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.RemoveCargoByUnit(food!, 500_000);
        Assert.That(ColonyNeeds.FarmWaterPerDay(colony), Is.GreaterThan(ColonyNeeds.FoodPerDay(colony)));
    }

    [Test, Timeout(1_800_000)]
    public void HandsOff_AYear_LunaStaysSolvent_AndKeepsItsWater()
    {
        var (game, luna, colony) = Start();
        if (!luna.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(FactionSpending.PaysWages(game, luna.Id), Is.True, "Luna runs its own economy and pays its staff");
        Assert.That(FactionSpending.TaxPerPersonPerMonth(game, info), Is.EqualTo(16m));
        Assert.That(WaterSector.Capacity(colony, WaterPlantKind.Ice), Is.EqualTo(40_000), "four Prefab Ice Harvesters");
        Assert.That(WaterSector.Works(colony, WaterPlantKind.Ice), Is.True, "Luna's crust water deposit feeds them");
        Assert.That(WaterSector.Capacity(colony, WaterPlantKind.Treatment), Is.EqualTo(120_000), "the Luna Treatment Plant");
        var start = game.TimePulse.GameGlobalDateTime;
        decimal startFunds = info.Money.GetCurrentFunds();
        for (int month = 1; month <= 12; month++)
        {
            game.TimePulse.TimeStep(start.AddMonths(month));
            Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
            var cs = Situation(game, luna, colony);
            decimal funds = info.Money.GetCurrentFunds();
            if (!colony.TryGetDataBlob<ColonyWorkforceDB>(out var colonyWorkforceDB)) throw new KeyNotFoundException(nameof(ColonyWorkforceDB));
            TestContext.Out.WriteLine($"{game.TimePulse.GameGlobalDateTime:yyyy-MM-dd} funds {funds:N0} people {cs.People:N0} "
                + $"staff {colony.Blob<ColonyWorkforceDB>().Employed:N0} water {ColonyNeeds.Stock(colony, ColonyNeeds.WaterId):N0} ({cs.WaterDays:0} d) "
                + $"waste {ColonyNeeds.Stock(colony, WaterSector.WasteWaterId):N0} ice {WaterSector.IceDeposit(colony)?.Amount.Actual:N0} "
                + $"food {ColonyNeeds.Stock(colony, ColonyNeeds.FoodId):N0} ({cs.FoodDays:0} d) running {FactionSpending.MonthlyRunningCosts(game, luna.Id):N0}/mo");
            Assert.That(funds, Is.GreaterThan(0), $"solvent in month {month}");
            Assert.That(cs.WaterDays, Is.GreaterThan(120), $"water above the Survive guard in month {month}");
            Assert.That(cs.FoodDays, Is.GreaterThan(120), $"food above the Survive guard in month {month}");
            if (!colony.TryGetDataBlob<ColonyNeedsDB>(out var colonyColonyNeedsDB)) throw new KeyNotFoundException(nameof(ColonyNeedsDB));
            Assert.That(colonyColonyNeedsDB.ShortSince, Is.Null, $"no shortage in month {month}");
        }
        Assert.That(info.Money.GetCurrentFunds(), Is.GreaterThanOrEqualTo(startFunds), "the levy covers the running costs");
        Assert.That(ColonyNeeds.People(colony), Is.GreaterThan(11_000));
    }
}
