using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The colony administrator warns the player before a store is full (<see cref="ColonyStorageWarning"/>): an Alert from the
/// colony's own administrator marked NeedsYou, posted once until the store falls back below the re-arm level, and nothing when
/// the colony has no administrator. One Warp Tech quickstart; each test gives the home colony a fresh 1,000 m³ fluid store.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ColonyStorageWarningTests
{
    Game _game = null!;
    Entity _player = null!;
    Entity _colony = null!;
    ICargoable _wasteWater = null!;
    TypeStore? _originalFluids;
    DateTime _day;

    [OneTimeSetUp]
    public void CreateGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _game = created.game;
        _game.Settings.EnforceSingleThread = true;
        _player = created.faction;
        var info = _player.Blob<FactionInfoDB>();
        _colony = info.Colonies.First(c => c.IsValid);
        _wasteWater = info.Data.CargoGoods.GetAny(FluidTanks.WasteWaterId) ?? throw new KeyNotFoundException(FluidTanks.WasteWaterId);
        _colony.Blob<CargoStorageDB>().TypeStores.TryGetValue(FluidTanks.StoreTypeId, out _originalFluids);
    }

    [OneTimeTearDown]
    public void RestoreFluids()
    {
        var cargo = _colony.Blob<CargoStorageDB>();
        if (_originalFluids != null)
            cargo.TypeStores[FluidTanks.StoreTypeId] = _originalFluids;
    }

    [SetUp]
    public void Fresh()
    {
        if (_player.HasDataBlob<FactionCommsDB>())
            _player.RemoveDataBlob<FactionCommsDB>();
        if (_colony.HasDataBlob<ColonyStorageWarningDB>())
            _colony.RemoveDataBlob<ColonyStorageWarningDB>();
        if (_colony.HasDataBlob<ColonyStockRulesDB>())
            _colony.RemoveDataBlob<ColonyStockRulesDB>();
        _day = _game.TimePulse.GameGlobalDateTime;
        // Every other store starts empty, so only the fluid tanks can warn.
        var cargo = _colony.Blob<CargoStorageDB>();
        foreach (var id in cargo.TypeStores.Keys.ToList())
            cargo.TypeStores[id] = new TypeStore(cargo.TypeStores[id].MaxVolume);
    }

    /// <summary>Sets the fluid store to one 1,000 m³ tank holding this much waste water, and runs the day's check.</summary>
    void Day(double wasteWater_m3)
    {
        var cargo = _colony.Blob<CargoStorageDB>();
        cargo.TypeStores[FluidTanks.StoreTypeId] = new TypeStore(1000) { TankSizes = new List<double> { 1000 } };
        Assert.That(cargo.AddRemoveCargoByVolume(_wasteWater, wasteWater_m3), Is.EqualTo(wasteWater_m3).Within(1));
        ColonyStorageWarning.RunDay(_colony, _day);
        _day = _day.AddDays(1);
    }

    List<CommsMessage> Warnings() => FactionComms.Of(_player).Messages.Where(m => m.NeedsYou).ToList();

    List<CommsMessage> Waiting() => Warnings().Where(m => !m.Dismissed).ToList();

    AdminSpaceAbilityState Chair() => _colony.Blob<AdminSpaceDB>().CommanderSeats.First(s => s.SeatType >= AdminLevel.Colony);

    [Test]
    public void FluidTanksFillingWithWasteWater_TheAdministratorWarnsBeforeTheyAreFull()
    {
        int administrator = Chair().CommanderID;
        Assert.That(administrator, Is.GreaterThanOrEqualTo(0), "the quickstart home colony has an administrator");

        Day(800);
        Assert.That(Warnings(), Is.Empty, "80% is below the early warning");
        Day(860);

        var warning = Warnings().Single();
        string colonyName = _colony.GetName(_player.Id);
        Assert.That(warning.Category, Is.EqualTo(CommsCategory.Alert));
        Assert.That(warning.SpeakerRole, Is.EqualTo(CommsSpeakerRole.Administrator));
        Assert.That(warning.SpeakerEntityId, Is.EqualTo(administrator), "the colony's own administrator speaks");
        Assert.That(warning.FocusEntityId, Is.EqualTo(_colony.Id));
        Assert.That(warning.Title, Does.Contain("Fluid Tanks").And.Contain(colonyName).And.Contain("nearly full"));
        Assert.That(warning.Body, Does.Contain("86%").And.Contain("Waste Water").And.Contain("full in about 2 days"));

        var projected = new GameProjector(_game).ProjectComms(_player.Id).Messages.Single(m => m.Id == warning.Id);
        Assert.That(projected.NeedsYou, Is.True, "the client lists it under NEEDS YOU");
    }

    [Test]
    public void ColonyWithoutAnAdministrator_GivesNoWarning_UntilOneIsSeated()
    {
        var chair = Chair();
        int administrator = chair.CommanderID;
        var commander = chair.Commander;
        chair.CommanderID = -1;
        chair.Commander = null;
        try
        {
            Day(800);
            Day(900);
            Day(1000);
            Assert.That(FactionComms.Of(_player).Messages, Is.Empty, "no administrator, no message of any kind");
        }
        finally
        {
            chair.CommanderID = administrator;
            chair.Commander = commander;
        }

        Day(1000);
        Assert.That(Warnings().Single().Title, Does.Contain("Storage full"), "once seated, the administrator warns of what is still full");
    }

    [Test]
    public void AWarning_IsNotRepeated_AndIsGivenAgainOnlyAfterTheStoreFallsBelowTheRearmLevel()
    {
        Day(800);
        Day(880);
        Day(900);
        Day(950);
        Assert.That(Warnings(), Has.Count.EqualTo(1), "one early warning while it stays high");

        Day(1000);
        Assert.That(Warnings(), Has.Count.EqualTo(2), "full is told once more");
        Assert.That(Waiting().Single().Title, Does.Contain("Storage full"), "the full warning replaces the early one under NEEDS YOU");
        Day(1000);
        Day(990);
        Assert.That(Warnings(), Has.Count.EqualTo(2));

        Day(800);
        Assert.That(Warnings(), Has.Count.EqualTo(2), "80% is above the re-arm level");
        Assert.That(Waiting(), Has.Count.EqualTo(1));
        Day(700);
        Assert.That(Waiting(), Is.Empty, "below 75% the warning is acknowledged");

        Day(800);
        Day(880);
        Assert.That(Warnings(), Has.Count.EqualTo(3), "re-armed, it warns again");
    }

    [Test]
    public void FastFilling_WarnsBelowTheEarlyLevel()
    {
        Day(400);
        Day(600);
        var warning = Warnings().Single();
        Assert.That(warning.Body, Does.Contain("60%").And.Contain("full in about 2 days"));
    }

    [Test]
    public void WasteWaterFillingItsOwnBasin_CountsAsFull_ThoughATankSetToWaterIsEmpty()
    {
        var cargo = _colony.Blob<CargoStorageDB>();
        var store = new TypeStore(1000)
        {
            Tanks = new List<FluidTankSlot>
            {
                new() { InstanceId = 1, Volume = 500, ReservedGoodId = FluidTanks.WasteWaterId },
                new() { InstanceId = 2, Volume = 500, ReservedGoodId = "water" },
            },
        };
        cargo.TypeStores[FluidTanks.StoreTypeId] = store;
        cargo.AddRemoveCargoByVolume(_wasteWater, 495);

        Assert.That(ColonyStorageWarning.Fill(FluidTanks.StoreTypeId, store), Is.EqualTo(0.99).Within(0.001),
            "the store is half empty, but waste water has 5 m³ left");
        ColonyStorageWarning.RunDay(_colony, _day);
        Assert.That(Warnings().Single().Body, Does.Contain("Waste Water"));
    }

    [Test]
    public void TheWarning_SuggestsReservingATank_OnlyWhenThatIsAcceptedAndAddsRoom()
    {
        var info = _player.Blob<FactionInfoDB>();
        var water = info.Data.CargoGoods.GetAny("water")!;
        var cargo = _colony.Blob<CargoStorageDB>();

        // Water nearly fills the two shared tanks; the big tank is set to oxygen but empty.
        var store = new TypeStore(1200)
        {
            Tanks = new List<FluidTankSlot>
            {
                new() { InstanceId = 1, Volume = 100 },
                new() { InstanceId = 2, Volume = 100 },
                new() { InstanceId = 3, Volume = 1000, ReservedGoodId = AirSeparation.OxygenId },
            },
        };
        cargo.TypeStores[FluidTanks.StoreTypeId] = store;
        cargo.AddRemoveCargoByVolume(water, 200);
        ColonyStorageWarning.RunDay(_colony, _day);
        var warning = Warnings().Single();
        Assert.That(warning.Body, Does.Contain("set the 1,000 m³ tank's Stores to Water under \"Fluid tanks\""),
            "the 1,000 m³ tank holds nothing, so it can be set to water");
        Assert.That(FluidTanks.UsefulReservation(store, water)?.InstanceId, Is.EqualTo(3));

        // The Red Coast Base layout: no reservation adds room for water until oxygen is reduced.
        _player.RemoveDataBlob<FactionCommsDB>();
        _colony.RemoveDataBlob<ColonyStorageWarningDB>();
        _day = _day.AddDays(1);
        RedCoastDay(250);
        RedCoastDay(258.3);
        var red = cargo.TypeStores[FluidTanks.StoreTypeId];
        Assert.That(FluidTanks.UsefulReservation(red, water), Is.Null);
        Assert.That(red.Tanks!.Select(x => x.ReservedGoodId), Is.EqualTo(new string?[] { null, null, null, FluidTanks.WasteWaterId, null }),
            "working out the advice changes no tank");
    }

    [Test]
    public void WhenOneFluidFillsTheWholeStore_TheWarningDoesNotRepeatTheOverallFill()
    {
        Day(800);
        Day(860);
        Assert.That(Warnings().Single().Body, Does.Not.Contain("Overall"));
    }

    void AssertExplainsWasteWater(CommsMessage warning)
    {
        Assert.That(warning.Body, Does.Contain("used water of the people here").And.Contain("farms' irrigation"), "where it comes from");
        Assert.That(warning.Body, Does.Contain("let go, with no harm to the colony"), "overflow is discarded without penalty");
        Assert.That(warning.Body, Does.Contain("Waste Water Treatment Plant").And.Contain("back into clean water"), "treatment");
        Assert.That(warning.Body, Does.Contain("crowd other fluids out of shared tanks"), "shared tanks");
    }

    [Test]
    public void AWasteWaterWarning_ExplainsWasteWater_AndSuggestsTheMakeSlider_OrTheAdministrator()
    {
        Day(800);
        Day(1000);
        var warning = Warnings().Single();
        AssertExplainsWasteWater(warning);
        Assert.That(warning.Body, Does.Contain("Lower its Make slider in Stock & Logistics")
            .And.Contain("turn on \"The administrator sets the rules\""));
        Assert.That(warning.ActionHint, Is.EqualTo("Lower the Waste Water Make slider, or turn on \"The administrator sets the rules\"."));
        Assert.That(StockRules.Get(_colony, FluidTanks.WasteWaterId), Is.Null, "the administrator is off: it sets nothing");

        Day(1000);
        Day(1000);
        Assert.That(Warnings(), Has.Count.EqualTo(1), "the suggestion is not repeated while the tanks stay full");
    }

    [Test]
    public void APlayerSetWasteWaterRule_IsLeftAlone_AndTheWarningSuggestsResetToAdmin()
    {
        Assert.That(StockRules.SetAdminManagesWarehouse(_colony, true), Is.Null);
        Assert.That(StockRules.SetRange(_colony, FluidTanks.WasteWaterId, null, 1_000, null, null), Is.Null, "the player's own rule");
        Day(1000);
        var warning = Warnings().Single();
        AssertExplainsWasteWater(warning);
        Assert.That(warning.Body, Does.Contain("You set the waste water rule yourself").And.Contain("press \"Reset to admin\""));
        Assert.That(warning.ActionHint, Does.Contain("Reset to admin"));
        Assert.That(StockRules.Get(_colony, FluidTanks.WasteWaterId)!.Min, Is.EqualTo(1_000), "the administrator leaves the player's rule alone");
        Day(1000);
        Assert.That(Warnings(), Has.Count.EqualTo(1));
    }

    [Test]
    public void WithTheAdministratorInCharge_ItLowersTheWasteWaterMake_UnderTheWarning_AndSaysSo()
    {
        Assert.That(StockRules.SetAdminManagesWarehouse(_colony, true), Is.Null);
        Day(1000);
        var warning = Warnings().Single();
        AssertExplainsWasteWater(warning);
        long make = StockRules.Get(_colony, FluidTanks.WasteWaterId)!.Min!.Value;
        Assert.That(warning.Body, Does.Contain($"its Make is now {make:N0} kg"));
        Assert.That(warning.Body, Does.Not.Contain("Lower its Make slider"));
        Assert.That(warning.ActionHint, Does.StartWith("Nothing to do for the waste water"));
        double perDay = Pulsar4X.Logistics.PassiveStock.Producers(_colony)[FluidTanks.WasteWaterId].PerDay;
        Assume.That(perDay * Pulsar4X.Logistics.WarehouseAdmin.WasteMinDays, Is.LessThan(500_000), "two days of waste water fit well in the tank");
        // One 1,000 m³ tank of waste water: 1,000,000 kg of room.
        Assert.That(make, Is.EqualTo((long)(1_000_000 * Pulsar4X.Logistics.WarehouseAdmin.WasteFillShare)), "70% of the tank");

        // Treated down to the Make, the tanks are under the re-arm level: the warning is acknowledged and nothing more is said.
        var cargo = _colony.Blob<CargoStorageDB>();
        for (int i = 0; i < 5; i++)
        {
            cargo.TypeStores[FluidTanks.StoreTypeId] = new TypeStore(1000) { TankSizes = new List<double> { 1000 } };
            cargo.AddCargoByUnit(_wasteWater, make);
            ColonyStorageWarning.RunDay(_colony, _day);
            _day = _day.AddDays(1);
        }
        Assert.That(Warnings(), Has.Count.EqualTo(1), "no repeat");
        Assume.That(make, Is.LessThan(1_000_000 * ColonyStorageWarning.RearmFill));
        Assert.That(Waiting(), Is.Empty);
    }

    [Test]
    public void WithTinyTanks_TheAdministratorKeepsTwoDaysOfWasteWater()
    {
        double perDay = Pulsar4X.Logistics.PassiveStock.Producers(_colony)[FluidTanks.WasteWaterId].PerDay;
        long leastWaste = Pulsar4X.Logistics.WarehouseAdmin.RoundUp((long)Math.Ceiling(perDay * Pulsar4X.Logistics.WarehouseAdmin.WasteMinDays));
        var cargo = _colony.Blob<CargoStorageDB>();
        double m3 = leastWaste * 1.2 * _wasteWater.VolumePerUnit;
        // A tank set to Waste Water, so no other fluid shares its room.
        cargo.TypeStores[FluidTanks.StoreTypeId] = new TypeStore(m3)
        {
            Tanks = new List<FluidTankSlot> { new() { InstanceId = 1, Volume = m3, ReservedGoodId = FluidTanks.WasteWaterId } },
        };
        Assert.That(StockRules.SetAdminManagesWarehouse(_colony, true), Is.Null);
        Assert.That(StockRules.Get(_colony, FluidTanks.WasteWaterId)!.Min, Is.EqualTo(leastWaste),
            "70% of the tank is under two days of waste water: two days win");
    }

    [Test]
    public void TanksFullOfAnotherFluid_SayNothingOfWasteWater()
    {
        var cargo = _colony.Blob<CargoStorageDB>();
        cargo.TypeStores[FluidTanks.StoreTypeId] = new TypeStore(1000) { TankSizes = new List<double> { 900, 100 } };
        var oxygen = _player.Blob<FactionInfoDB>().Data.CargoGoods.GetAny(AirSeparation.OxygenId)!;
        Assert.That(cargo.AddRemoveCargoByVolume(oxygen, 900), Is.EqualTo(900).Within(1));
        Assert.That(cargo.AddRemoveCargoByVolume(_wasteWater, 10), Is.EqualTo(10).Within(1));
        ColonyStorageWarning.RunDay(_colony, _day);
        var warning = Warnings().Single();
        Assert.That(warning.Body, Does.Not.Contain("used water"));
        Assert.That(warning.Body, Does.StartWith("Oxygen has used 900 of the 900 m³"));
        // 10 m³ of waste water in the 100 m³ tank: with that tank free oxygen would still be 90 % full, so it is not blamed.
        Assert.That(warning.Body, Does.Not.Contain("Stores to Oxygen"), "no reservation frees more room for oxygen");
        Assert.That(warning.ActionHint, Is.EqualTo("Build more fluid tanks or sell, ship out or use up some Oxygen."));
    }

    /// <summary>
    /// Red Coast Base (hostileNehbor-20261230.sav, 27 Apr 2050): three 100 m³ Any tanks, a 2,400 m³ tank set to Waste Water
    /// and a 5,000 m³ Any tank. Sets that layout with this much water and runs the day's check.
    /// </summary>
    void RedCoastDay(double water_m3)
    {
        var info = _player.Blob<FactionInfoDB>();
        var cargo = _colony.Blob<CargoStorageDB>();
        cargo.TypeStores[FluidTanks.StoreTypeId] = new TypeStore(7700)
        {
            Tanks = new List<FluidTankSlot>
            {
                new() { InstanceId = 1, Volume = 100 },
                new() { InstanceId = 2, Volume = 100 },
                new() { InstanceId = 3, Volume = 100 },
                new() { InstanceId = 4, Volume = 2400, ReservedGoodId = FluidTanks.WasteWaterId },
                new() { InstanceId = 5, Volume = 5000 },
            },
        };
        Assert.That(cargo.AddRemoveCargoByVolume(_wasteWater, 1110.9), Is.EqualTo(1110.9).Within(0.01));
        Assert.That(cargo.AddRemoveCargoByVolume(info.Data.CargoGoods.GetAny(AirSeparation.OxygenId)!, 312.5), Is.EqualTo(312.5).Within(0.01));
        Assert.That(cargo.AddRemoveCargoByVolume(info.Data.CargoGoods.GetAny("water")!, water_m3), Is.EqualTo(water_m3).Within(0.01));
        ColonyStorageWarning.RunDay(_colony, _day);
        _day = _day.AddDays(1);
    }

    [Test]
    public void RedCoastBase_TheWarningNamesWater_AndWhatTakesTheOtherTanks_NotWasteWater()
    {
        RedCoastDay(250);
        RedCoastDay(258.3);
        Assert.That(ColonyStorageWarning.Fill(FluidTanks.StoreTypeId, _colony.Blob<CargoStorageDB>().TypeStores[FluidTanks.StoreTypeId]),
            Is.EqualTo(258.3 / 300).Within(1e-3));

        var warning = Warnings().Single();
        Assert.That(warning.Title, Does.Contain("Water in the Fluid Tanks").And.Contain("nearly full"), "the short fluid is in the title");
        Assert.That(warning.Body, Does.StartWith("Water has used 258 of the 300 m³ it can use"), "what water holds and the room it has");
        Assert.That(warning.Body, Does.Contain("86%"));
        Assert.That(warning.Body, Does.Contain("Oxygen (312 m³) is taking the 5,000 m³ tank."), "what holds the big tank");
        Assert.That(warning.Body, Does.Contain("The 2,400 m³ tank is set to Waste Water."));
        Assert.That(warning.Body, Does.Contain("Overall the Fluid Tanks are 22% full"), "the warehouse's figure");
        Assert.That(warning.Body, Does.Contain("Lowering the Oxygen Make slider"));
        Assert.That(warning.Body, Does.Contain("reduce Oxygen to 300 m³ or less").And.Contain("then set the 5,000 m³ tank's Stores to Water"));
        Assert.That(warning.ActionHint, Does.Not.Contain("set a 100").And.Not.Contain("Waste Water"));
        Assert.That(warning.Body, Does.Not.Contain("used water of the people").And.Not.Contain("crowd them out"),
            "waste water in its own tank is not the cause");
        Assert.That(warning.ActionHint, Does.Contain("Build more fluid tanks").And.Contain("Water").And.Contain("reduce Oxygen")
            .And.Not.Contain("Waste Water"));

        RedCoastDay(260);
        RedCoastDay(262);
        Assert.That(Warnings(), Has.Count.EqualTo(1), "once per fill");
    }

    [Test]
    public void RedCoastBase_WithTheAdministratorInCharge_TheWasteWaterMakeIsNotForcedDown()
    {
        Assert.That(StockRules.SetAdminManagesWarehouse(_colony, true), Is.Null);
        RedCoastDay(250);
        long? before = StockRules.Get(_colony, FluidTanks.WasteWaterId)?.Min;
        RedCoastDay(258.3);
        var warning = Warnings().Single();
        Assert.That(warning.Body, Does.Not.Contain("I set the waste water rule"));
        Assert.That(warning.ActionHint, Does.Not.StartWith("Nothing to do for the waste water"));
        Assert.That(StockRules.Get(_colony, FluidTanks.WasteWaterId)?.Min, Is.EqualTo(before));
    }

    [Test]
    public void WasteWaterInASharedTank_CrowdingOutWater_GetsTheWasteWaterExplanation()
    {
        var info = _player.Blob<FactionInfoDB>();
        var water = info.Data.CargoGoods.GetAny("water")!;
        var cargo = _colony.Blob<CargoStorageDB>();
        foreach (var water_m3 in new[] { 80.0, 90.0 })
        {
            cargo.TypeStores[FluidTanks.StoreTypeId] = new TypeStore(1100)
            {
                Tanks = new List<FluidTankSlot> { new() { InstanceId = 1, Volume = 100 }, new() { InstanceId = 2, Volume = 1000 } },
            };
            Assert.That(cargo.AddRemoveCargoByVolume(_wasteWater, 800), Is.EqualTo(800).Within(0.01));
            Assert.That(cargo.AddRemoveCargoByVolume(water, water_m3), Is.EqualTo(water_m3).Within(0.01));
            ColonyStorageWarning.RunDay(_colony, _day);
            _day = _day.AddDays(1);
        }
        var warning = Warnings().Single();
        Assert.That(warning.Body, Does.StartWith("Water has used 90 of the 100 m³ it can use"));
        Assert.That(warning.Body, Does.Contain("Waste Water (800 m³) is taking the 1,000 m³ tank."));
        AssertExplainsWasteWater(warning);
        Assert.That(warning.ActionHint, Is.EqualTo("Lower the Waste Water Make slider, or turn on \"The administrator sets the rules\"."));
    }

    [Test]
    public void FullFromTheStart_WarnsAtOnce()
    {
        Day(1000);
        Assert.That(Warnings().Single().Title, Does.Contain("Storage full"));
    }
}
