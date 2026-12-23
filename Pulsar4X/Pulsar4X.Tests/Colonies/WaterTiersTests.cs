using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Tiered water use (industry progression follow-ups, 2026-12-23): 10 kg a person a day at comfort, rationing below it,
/// shortage under 4 kg and thirst deaths under 1 kg, plenty above it from the water buildings' spare output up to 200 kg;
/// Earth eats and drinks from stock like every colony, and its starting farms and water works keep it healthy.
/// </summary>
[TestFixture]
public class WaterTiersTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    Game _game = null!;
    Entity _player = null!;

    void Start(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    static string Body(Entity c) => c.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<NameDB>().DefaultName;
    static long Pop(Entity c) => NavalAcademyCourse.PopulationOf(c.GetDataBlob<ColonyInfoDB>());
    static ColonyNeedsDB Needs(Entity c) => c.GetDataBlob<ColonyNeedsDB>();
    static ICargoable Good(Entity c, string id) => c.GetFactionOwner.GetDataBlob<FactionInfoDB>().Data.CargoGoods.GetAny(id)!;

    static void SetStock(Entity c, string id, long units)
    {
        var storage = c.GetDataBlob<CargoStorageDB>();
        var good = Good(c, id);
        long have = storage.GetUnitsStored(good, false);
        if (have > units) storage.RemoveCargoByUnit(good, have - units);
        else if (units > have) storage.AddCargoByUnit(good, units - have);
    }

    /// <summary>The player's Mars outpost, with its water topped to <paramref name="kgPerPerson"/> a person before each day and no waste to treat.</summary>
    Entity Mars() => Colonies().Single(c => c.FactionOwnerID == _player.Id && Body(c) == "Mars");

    void RunOnRation(Entity colony, double kgPerPerson, int days)
    {
        var now = colony.StarSysDateTime;
        for (int d = 1; d <= days; d++)
        {
            SetStock(colony, "water", (long)(Pop(colony) * kgPerPerson));
            SetStock(colony, WaterSector.WasteWaterId, 0);
            SetStock(colony, "food", 1_000_000);
            ColonyNeeds.RunDay(colony, now.AddDays(d));
        }
    }

    [Test]
    public void WaterBonus_IsMinusTenRationed_ZeroAtComfort_AndUpToTenAtTwoHundredKilos()
    {
        Assert.That(ColonyNeeds.WaterBonus(4), Is.EqualTo(ColonyNeeds.WaterRationedPenalty));
        Assert.That(ColonyNeeds.WaterBonus(9.5), Is.EqualTo(-10));
        Assert.That(ColonyNeeds.WaterBonus(10), Is.EqualTo(0).Within(1e-9));
        Assert.That(ColonyNeeds.WaterBonus(45), Is.EqualTo(5).Within(0.1), "log scale: about halfway at 45 kg");
        Assert.That(ColonyNeeds.WaterBonus(200), Is.EqualTo(10).Within(1e-9));
        Assert.That(ColonyNeeds.WaterBonus(1000), Is.EqualTo(10).Within(1e-9), "capped at 200 kg");
    }

    [Test]
    public void Earth_EatsAndDrinksFromStock_AndItsWasteWaterIsNinetyPercentOfWhatItUses()
    {
        Start(WarpTechStart);
        var earth = Colonies().Single(c => c.FactionOwnerID == _player.Id && Body(c) == "Earth");
        Assert.That(ColonyNeeds.Habitable(earth), Is.True);
        long people = Pop(earth);
        Assert.That(ColonyNeeds.FoodPerDay(earth), Is.EqualTo(people * 0.5));
        Assert.That(ColonyNeeds.WaterPerDay(earth), Is.EqualTo(people * 10.0));
        Assert.That(WaterSector.PeopleWastePerDay(earth), Is.EqualTo(people * 10.0 * 0.9).Within(1e-6));

        // No farms grow and no treatment runs for the day, so the waste water is exactly 90 % of what was used.
        foreach (var line in earth.GetDataBlob<IndustryAbilityDB>().ProductionLines.Values)
            line.IndustryTypeRates?.Remove(ColonyNeeds.Agriculture(earth));
        SetStock(earth, "food", 100_000);
        SetStock(earth, WaterSector.WasteWaterId, 0);
        var treatment = earth.GetDataBlob<ComponentInstancesDB>().GetDesignsByType(typeof(WaterPlantAtb))
            .Where(d => d.GetAttribute<WaterPlantAtb>().Kind == WaterPlantKind.Treatment).ToList();
        foreach (var design in treatment)
            foreach (var unit in earth.GetDataBlob<ComponentInstancesDB>().GetComponentsBySpecificDesign(design.UniqueID))
                unit.IsEnabled = false;
        ColonyNeeds.RunDay(earth, earth.StarSysDateTime.AddDays(1));
        Assert.That(ColonyNeeds.Stock(earth, "food"), Is.EqualTo(100_000 - people / 2));
        double used = Needs(earth).WaterPerPerson * people;
        Assert.That(Needs(earth).WaterPerPerson, Is.GreaterThanOrEqualTo(10), "comfort from stock, and the Water Works' spare on top");
        Assert.That(ColonyNeeds.Stock(earth, WaterSector.WasteWaterId), Is.EqualTo(used * 0.9).Within(2));
    }

    [Test]
    public void SpareWaterWorksOutput_RaisesUseAboveComfort_CappedAtTwoHundredKilos()
    {
        Start(WarpTechStart);
        var earth = Colonies().Single(c => c.FactionOwnerID == _player.Id && Body(c) == "Earth");
        long people = Pop(earth);
        // Full to the water ceiling: everything the Water Works pump today is spare.
        SetStock(earth, "water", WaterSector.Ceiling(earth));
        long stocked = ColonyNeeds.Stock(earth, "water");
        Assume.That(WaterSector.Ceiling(earth) - stocked, Is.LessThan(people * 10), "the warehouse holds the ceiling");
        ColonyNeeds.RunDay(earth, earth.StarSysDateTime.AddDays(1));
        double pump = WaterSector.Capacity(earth, WaterPlantKind.Pump);
        Assert.That(Needs(earth).WaterPerPerson, Is.GreaterThan(10), "the Water Works' spare output is used");
        Assert.That(Needs(earth).WaterPerPerson, Is.LessThanOrEqualTo(Math.Min(200, 10 + pump / people) + 0.01));
    }

    [Test]
    public void UnderFourKilos_IsAShortage_ButNoOneDiesAboveOneKilo()
    {
        Start(WarpTechStart);
        var mars = Mars();
        long start = Pop(mars);
        RunOnRation(mars, 2, 40);
        Assert.That(Needs(mars).ShortSince, Is.Not.Null, "2 kg a person is short");
        Assert.That(Needs(mars).WaterShort, Is.True);
        Assert.That(Needs(mars).DeathsTotal, Is.EqualTo(0), "2 kg keeps people alive");
        Assert.That(Needs(mars).LeftTotal, Is.GreaterThan(0), "from day 30 people leave");
        Assert.That(Pop(mars), Is.LessThan(start));
    }

    [Test]
    public void UnderOneKilo_PeopleDieFromTheFirstTenDays_NotDayNinety()
    {
        Start(WarpTechStart);
        var mars = Mars();
        RunOnRation(mars, 0.5, 21);
        Assert.That(Needs(mars).DeathsTotal, Is.GreaterThan(0), "thirst kills within the first steps");
    }

    [Test]
    public void Rationed_IsNotAShortage_ButPeopleLeaveWhenAnotherNeedGoesUnmet()
    {
        Start(WarpTechStart);
        var mars = Mars();
        RunOnRation(mars, 6, 31);
        var db = Needs(mars);
        Assert.That(db.ShortSince, Is.Null, "6 kg a person is rationed, not short");
        Assert.That(db.WaterPerPersonMonth, Is.EqualTo(6).Within(0.01));
        Assert.That(ColonyNeeds.Breakdown(mars, db), Does.Contain(("Water rationed", -10.0)));

        db.ConsumerMet = db.MedicalMet = db.LuxuryMet = true;
        if (db.Satisfaction >= 30)
            Assert.That(ColonyNeeds.Leaving(mars), Is.EqualTo(0), "rationed with every other need met: they stay");
        db.MedicalMet = false;
        Assert.That(ColonyNeeds.Leaving(mars), Is.GreaterThan(0), "rationed and short of medical supplies: some leave");
    }

    /// <summary>
    /// Hands off for half a year, twice as long as the starting stocks of food and water last: Earth (the player's colony and the
    /// three blocs) stays fed and watered at comfort or better, with no shortage and no deaths from thirst or hunger.
    /// </summary>
    [TestCase(WarpTechStart), TestCase(EarlyTech), Timeout(600_000)]
    public void HandsOff_HalfAYear_EarthStaysFedAndWatered(string scenario)
    {
        Start(scenario);
        var earth = Colonies().Where(c => Body(c) == "Earth").ToList();
        Assert.That(earth, Has.Count.GreaterThanOrEqualTo(4), "the player's Earth colony and the three blocs");
        var startPeople = earth.ToDictionary(c => c.Id, Pop);
        var start = _game.TimePulse.GameGlobalDateTime;
        for (int month = 1; month <= 6; month++)
        {
            _game.TimePulse.TimeStep(start.AddMonths(month));
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
            foreach (var c in earth.Where(c => c.IsValid))
            {
                var db = Needs(c);
                TestContext.Out.WriteLine($"{_game.TimePulse.GameGlobalDateTime:yyyy-MM-dd} {c.GetName(c.FactionOwnerID)}: people {Pop(c):N0} "
                    + $"food {ColonyNeeds.Stock(c, "food"):N0} water {ColonyNeeds.Stock(c, "water"):N0} waste {ColonyNeeds.Stock(c, WaterSector.WasteWaterId):N0} "
                    + $"water/person {db.WaterPerPerson:0.0} (month {db.WaterPerPersonMonth:0.0}) satisfaction {db.Satisfaction:0} "
                    + $"short {db.ShortSince?.ToString("yyyy-MM-dd") ?? "-"} deaths {db.DeathsTotal} left {db.LeftTotal} "
                    + $"power {Pulsar4X.Energy.ColonyPowerProcessor.Satisfaction(c, Pulsar4X.Energy.PowerTier.LifeSupport):0.00} "
                    + $"staff {Workforce.Share(c, StaffTier.Essential):0.00} infra {InfrastructureProcessor.GetEfficiency(c):0.00} "
                    + $"pumps {WaterSector.Capacity(c, WaterPlantKind.Pump):N0} treatment {WaterSector.Capacity(c, WaterPlantKind.Treatment):N0} "
                    + $"funds {c.GetFactionOwner.GetDataBlob<FactionInfoDB>().Money.GetCurrentFunds():N0}");
                Assert.That(db.DeathsTotal, Is.EqualTo(0), $"{c.GetName(c.FactionOwnerID)}: no deaths by month {month}");
                Assert.That(db.ShortSince, Is.Null, $"{c.GetName(c.FactionOwnerID)}: no shortage in month {month}");
            }
        }
        foreach (var c in earth.Where(c => c.IsValid))
        {
            var db = Needs(c);
            Assert.That(db.WaterPerPersonMonth, Is.GreaterThanOrEqualTo(ColonyNeeds.WaterPerPersonPerDay - 0.05), c.GetName(c.FactionOwnerID) + " is not rationed");
            Assert.That(Pop(c), Is.GreaterThanOrEqualTo(startPeople[c.Id] * 0.98), c.GetName(c.FactionOwnerID) + " keeps its people");
        }
    }
}
