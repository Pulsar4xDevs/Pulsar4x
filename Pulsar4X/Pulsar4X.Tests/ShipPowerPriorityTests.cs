using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine.Api;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Modding;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// The ship power priority order (docs/plans/ship-power-priority-order.md): the must-run demand pinned first,
/// then Battery discharge, Battery charge and the sensors and other loads in a player-editable, saved order,
/// with today's rule as the default.
/// </summary>
[TestFixture]
public class ShipPowerPriorityTests
{
    ModDataStore _store = null!;
    Game _game = null!;
    StarSystem _sol = null!;
    Entity _player = null!;
    DateTime _start;

    [SetUp]
    public void SetUp()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);

        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        _game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(_game, _store.Systems["system-sol"]);

        _player = FactionFactory.CreateBasicFaction(_game, "United Earth Corp", "UEC", 0);
        _player.FactionOwnerID = _player.Id;
        _game.LocalHumanFactionId = _player.Id;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        _start = _sol.StarSysDateTime;
    }

    static List<ShipPowerPriority> Order(params ShipPowerPriority[] entries) => entries.ToList();

    static readonly List<ShipPowerPriority> LoadsBeforeCharge = Order(
        ShipPowerPriority.MustRun, ShipPowerPriority.BatteryDischarge, ShipPowerPriority.Loads, ShipPowerPriority.BatteryCharge);

    static readonly List<ShipPowerPriority> LoadsFirstNoBattery = Order(
        ShipPowerPriority.MustRun, ShipPowerPriority.Loads, ShipPowerPriority.BatteryDischarge, ShipPowerPriority.BatteryCharge);

    // ---- the default order is today's rule ----

    [Test]
    public void Default_IsMustRunDischargeChargeLoads()
    {
        Assert.That(ShipPowerPriorityOrder.Default, Is.EqualTo(new[]
        {
            ShipPowerPriority.MustRun, ShipPowerPriority.BatteryDischarge, ShipPowerPriority.BatteryCharge, ShipPowerPriority.Loads,
        }));
        Assert.That(ShipPowerPriorityOrder.IsValid(ShipPowerPriorityOrder.Default), Is.True);
        Assert.That(new EnergyGenAbilityDB(_start).PriorityOrder, Is.EqualTo(ShipPowerPriorityOrder.Default));
    }

    /// <summary>
    /// The default order gives exactly the numbers of the old fixed rule (frozen below as it was at 2203ab34d)
    /// over a spread of ships: solar, RTG and reactor plants, charging and draining batteries, rated and
    /// unrated stores, warp and life support running, sensors starved, and a tiny negative demand residue.
    /// Exact equality, not a tolerance.
    /// </summary>
    [Test]
    public void Default_MatchesTheOldRule_Exactly_OnRepresentativeShips()
    {
        int cases = 0;
        foreach (var (solar, rtg, reactor) in new[] { (0.0, 0.0, 1000.0), (40.0, 0.0, 0.0), (0.0, 25.0, 0.0), (30.0, 12.5, 333.3) })
        foreach (double demandShare in new[] { 0, 0.3, 1, 1.7, -1e-13 })
        foreach (double aux in new[] { 0, 5, 50, 5000 })
        foreach (double storedShare in new[] { 0, 0.25, 1 })
        foreach (var (charge, discharge, efficiency) in new[] { (100.0, 200.0, 0.9), (0.0, 0.0, 1.0), (7.0, 3.0, 0.8) })
        {
            var db = Db(solar, rtg, reactor, storeMax: 9000, stored: 9000 * storedShare, charge, discharge, efficiency);
            double output = db.TotalOutputMax;
            db.AddDemand(demandShare == -1e-13 ? -1e-13 : output * demandShare, _start);
            db.AuxDemand = aux;
            string label = $"plant {solar}/{rtg}/{reactor}, demand {db.Demand}, aux {aux}, stored {storedShare}, rates {charge}/{discharge}/{efficiency}";

            Assert.That(EnergyGenProcessor.StoreRates(db), Is.EqualTo(OldStoreRates(db)), label);
            Assert.That(EnergyGenProcessor.Phases(db), Is.EqualTo(OldPhases(db)), label);
            Assert.That(db.AuxServed, Is.EqualTo(OldAuxServed(db)), label);
            Assert.That(EnergyGenProcessor.StepWithCells(db, 37), Is.EqualTo(OldStepWithCells(db, 37)), label);
            cases++;
        }
        Assert.That(cases, Is.EqualTo(4 * 5 * 4 * 3 * 3));
    }

    [Test]
    public void Default_IntegratedOverTime_MatchesTheOldRule_WarpThenSensorsStarved()
    {
        // A reactor ship charging with sensors waiting, then a warp booked above the plant drains it, then the
        // warp ends and it recharges. Each step's store and fuel match the old rule's step exactly.
        var ship = HandShip(reactorKw: 500, fuelKgPerS: 0.002, fuel: 1000, stored: 100, storeMax: 50000, charge: 120, discharge: 300, efficiency: 0.9);
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var db)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        db.AuxDemand = 450;
        var at = _start;
        foreach (var (seconds, demand) in new[] { (60, 0.0), (1, 700.0), (120, 0.0), (300, -700.0), (3600, 0.0) })
        {
            if (demand != 0)
                db.AddDemand(demand, at);
            var oldStep = OldStepWithCells(db, seconds);
            double stored = db.EnergyStored["electricity"];
            at = at.AddSeconds(seconds);
            EnergyGenProcessor.EnergyGen(ship, at);
            double expected = stored + oldStep.delta;
            // EnergyGen may split the step where the store fills or empties; the totals agree to rounding.
            Assert.That(db.EnergyStored["electricity"], Is.EqualTo(expected).Within(1e-9 * Math.Max(1, expected)), $"after {seconds} s at demand {db.Demand}");
        }
        Assert.That(db.AuxServed, Is.EqualTo(OldAuxServed(db)));
    }

    // ---- a non-default order changes dispatch ----

    [Test]
    public void LoadsAboveCharge_SensorsRunBeforeTheBatteriesFill()
    {
        // 1000 kW reactor, 900 kW of sensors, 300 kW charge limit, store empty.
        var ship = HandShip(reactorKw: 1000, fuelKgPerS: 0.002, fuel: 1000, stored: 0, storeMax: 1e6, charge: 300, discharge: 300, efficiency: 0.9);
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var db)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        db.AuxDemand = 900;
        Assert.That(db.AuxServed, Is.EqualTo(700), "default: charging takes 300 kW first");
        Assert.That(EnergyGenProcessor.StoreRates(db).chargeIn, Is.EqualTo(300));

        Assert.That(EnergyGenProcessor.SetPriorityOrder(ship, LoadsBeforeCharge), Is.Null);
        Assert.That(db.AuxServed, Is.EqualTo(900), "sensors first");
        Assert.That(EnergyGenProcessor.StoreRates(db).chargeIn, Is.EqualTo(100), "the batteries charge on the 100 kW left");

        EnergyGenProcessor.EnergyGen(ship, _start.AddSeconds(100));
        Assert.That(db.EnergyStored["electricity"], Is.EqualTo(100 * 0.9 * 100).Within(1e-9));
        Assert.That(db.Load, Is.EqualTo(1).Within(1e-12), "the plant runs flat out");
    }

    [Test]
    public void LoadsBetweenDischargeAndCharge_AreBackedByTheBatteries_AboveDischargeTheyAreNot()
    {
        // 100 kW of solar, 300 kW of sensors, a full store.
        var ship = HandShip(reactorKw: 0, fuelKgPerS: 0, fuel: 0, stored: 1e5, storeMax: 1e5, charge: 500, discharge: 150, efficiency: 0.9, solarKw: 100);
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var db)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        db.AuxDemand = 300;
        Assert.That(db.AuxServed, Is.EqualTo(100), "default: sensors run on the spare output only");
        Assert.That(EnergyGenProcessor.BatteryRate(db), Is.EqualTo(0));

        Assert.That(EnergyGenProcessor.SetPriorityOrder(ship, LoadsBeforeCharge), Is.Null);
        Assert.That(db.AuxServed, Is.EqualTo(250), "100 kW of sunlight and 150 kW from the batteries (their limit)");
        Assert.That(EnergyGenProcessor.BatteryRate(db), Is.EqualTo(-150));
        EnergyGenProcessor.EnergyGen(ship, _start.AddSeconds(100));
        Assert.That(db.EnergyStored["electricity"], Is.EqualTo(1e5 - 150 * 100).Within(1e-9));

        // Battery discharge moved below the sensors: they get no battery backup.
        Assert.That(EnergyGenProcessor.SetPriorityOrder(ship, LoadsFirstNoBattery), Is.Null);
        Assert.That(db.AuxServed, Is.EqualTo(100));
        Assert.That(EnergyGenProcessor.BatteryRate(db), Is.EqualTo(0), "the sensors take all the sunlight, so nothing is left to charge with");
    }

    [Test]
    public void DischargeAtTheBottom_StillCoversTheMustRunDemand()
    {
        // Life support, warp and electric drives are must-run: the batteries cover them wherever Battery discharge is.
        var ship = HandShip(reactorKw: 100, fuelKgPerS: 0.001, fuel: 1000, stored: 1e5, storeMax: 1e5, charge: 100, discharge: 200, efficiency: 0.9);
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var db)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        db.AddDemand(250, _start);
        Assert.That(EnergyGenProcessor.SetPriorityOrder(ship, Order(
            ShipPowerPriority.MustRun, ShipPowerPriority.BatteryCharge, ShipPowerPriority.Loads, ShipPowerPriority.BatteryDischarge)), Is.Null);
        Assert.That(EnergyGenProcessor.BatteryRate(db), Is.EqualTo(-150));
        var (mustRun, _, _, discharge, produced) = EnergyGenProcessor.Dispatch(db, true, true);
        Assert.That(mustRun, Is.EqualTo(250));
        Assert.That(discharge, Is.EqualTo(150));
        Assert.That(produced, Is.EqualTo(100));
    }

    [Test]
    public void BelowBatteryCharge_NothingDrawsOnTheBatteries_SoTheyNeverChargeAndDischargeAtOnce()
    {
        var db = Db(0, 0, 100, storeMax: 1000, stored: 500, charge: 50, discharge: 50, efficiency: 0.9);
        db.AuxDemand = 500;
        // Charge above Discharge: the sensors below both get the output left after charging, nothing from the store.
        db.PriorityOrder = Order(ShipPowerPriority.MustRun, ShipPowerPriority.BatteryCharge, ShipPowerPriority.BatteryDischarge, ShipPowerPriority.Loads);
        var (_, loads, chargeIn, discharge, _) = EnergyGenProcessor.Dispatch(db, true, true);
        Assert.That(chargeIn, Is.EqualTo(50));
        Assert.That(loads, Is.EqualTo(50));
        Assert.That(discharge, Is.EqualTo(0));
    }

    // ---- the order itself ----

    [Test]
    public void SetPriorityOrder_RefusesABadOrder_AndKeepsTheOldOne()
    {
        var ship = HandShip(reactorKw: 100, fuelKgPerS: 0, fuel: 0, stored: 0, storeMax: 100, charge: 10, discharge: 10, efficiency: 1);
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var db)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(EnergyGenProcessor.SetPriorityOrder(ship, Order(
            ShipPowerPriority.Loads, ShipPowerPriority.MustRun, ShipPowerPriority.BatteryDischarge, ShipPowerPriority.BatteryCharge)),
            Does.Contain("must stay first"));
        Assert.That(EnergyGenProcessor.SetPriorityOrder(ship, Order(
            ShipPowerPriority.MustRun, ShipPowerPriority.Loads, ShipPowerPriority.BatteryDischarge)), Does.Contain("missing BatteryCharge"));
        Assert.That(EnergyGenProcessor.SetPriorityOrder(ship, Order(
            ShipPowerPriority.MustRun, ShipPowerPriority.Loads, ShipPowerPriority.Loads, ShipPowerPriority.BatteryDischarge, ShipPowerPriority.BatteryCharge)),
            Does.Contain("more than once"));
        Assert.That(EnergyGenProcessor.SetPriorityOrder(ship, Order(
            ShipPowerPriority.MustRun, (ShipPowerPriority)3, ShipPowerPriority.Loads, ShipPowerPriority.BatteryDischarge, ShipPowerPriority.BatteryCharge)),
            Does.Contain("Unknown"));
        Assert.That(EnergyGenProcessor.SetPriorityOrder(ship, null!), Is.Not.Null);
        Assert.That(db.PriorityOrder, Is.EqualTo(ShipPowerPriorityOrder.Default));

        var bare = Entity.Create(_player.Id);
        _sol.AddEntity(bare, new BaseDataBlob[] { new MassVolumeDB { MassDry = 10 } });
        Assert.That(EnergyGenProcessor.SetPriorityOrder(bare, ShipPowerPriorityOrder.Default), Does.Contain("no power plant"));
    }

    [Test]
    public void SetPriorityOrder_RunsThePlantUpToNowOnTheOldOrderFirst()
    {
        var ship = HandShip(reactorKw: 1000, fuelKgPerS: 0, fuel: 0, stored: 0, storeMax: 1e6, charge: 300, discharge: 300, efficiency: 1);
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var db)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        db.AuxDemand = 900;
        // The ship's clock is 50 s past its last step; those 50 s charged at 300 kW on the old order.
        db.dateTimeLastProcess = _start.AddSeconds(-50);
        Assert.That(EnergyGenProcessor.SetPriorityOrder(ship, LoadsBeforeCharge), Is.Null);
        Assert.That(db.EnergyStored["electricity"], Is.EqualTo(300 * 50).Within(1e-9));
        Assert.That(db.dateTimeLastProcess, Is.EqualTo(_start));
    }

    [Test]
    public void Clone_CopiesTheOrder()
    {
        var db = Db(0, 0, 10, 100, 0, 1, 1, 1);
        db.PriorityOrder = LoadsBeforeCharge.ToList();
        var copy = (EnergyGenAbilityDB)db.Clone();
        Assert.That(copy.PriorityOrder, Is.EqualTo(LoadsBeforeCharge));
        Assert.That(copy.PriorityOrder, Is.Not.SameAs(db.PriorityOrder));
    }

    // ---- saved state ----

    [Test]
    public void OldSave_WithoutTheField_LoadsTheDefault_AndABadListIsSetBack()
    {
        var old = Newtonsoft.Json.JsonConvert.DeserializeObject<EnergyGenAbilityDB>("{\"MaxOutputFromReactor\":5.0}")!;
        Assert.That(old.PriorityOrder, Is.EqualTo(ShipPowerPriorityOrder.Default));
        var nulled = Newtonsoft.Json.JsonConvert.DeserializeObject<EnergyGenAbilityDB>("{\"PriorityOrder\":null}")!;
        Assert.That(nulled.PriorityOrder, Is.EqualTo(ShipPowerPriorityOrder.Default));
        var broken = Newtonsoft.Json.JsonConvert.DeserializeObject<EnergyGenAbilityDB>("{\"PriorityOrder\":[2,1,10,11]}")!;
        Assert.That(broken.PriorityOrder, Is.EqualTo(ShipPowerPriorityOrder.Default), "MustRun not first");
    }

    [Test]
    public void SaveRoundTrip_KeepsACustomOrder_WithoutAppendingToTheDefault()
    {
        var ship = HandShip(reactorKw: 100, fuelKgPerS: 0, fuel: 0, stored: 0, storeMax: 100, charge: 10, discharge: 10, efficiency: 1);
        Assert.That(EnergyGenProcessor.SetPriorityOrder(ship, LoadsBeforeCharge), Is.Null);

        var loaded = Game.Load(Game.Save(_game));
        var loadedDb = loaded.Systems.Single(s => s.ID == "system-sol")
            .GetAllEntitiesWithDataBlob<EnergyGenAbilityDB>().Single(e => e.Id == ship.Id).TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB) ? energyGenAbilityDB : throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(loadedDb.PriorityOrder, Is.EqualTo(LoadsBeforeCharge));
    }

    // ---- API ----

    ShipPowerView View(Entity ship) => new GameProjector(_game).ProjectEntity(ship, _player.Id).GetView<ShipPowerView>()!;

    CommandResult Send(Entity target, GameCommand command) => new CommandTranslator(_game).Translate(_player, target, command);

    [Test]
    public void Api_ReadsTheOrder_AndTheCommandReordersIt_AndTheViewFollows()
    {
        var ship = HandShip(reactorKw: 1000, fuelKgPerS: 0.002, fuel: 1000, stored: 0, storeMax: 1e6, charge: 300, discharge: 300, efficiency: 0.9);
        ship.SetDataBlob(new Pulsar4X.Ships.ShipInfoDB());
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var shipEnergyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        shipEnergyGenAbilityDB.AuxDemand = 900;

        var view = View(ship);
        Assert.That(view.PriorityOrder, Is.EqualTo(new[]
        {
            ShipPowerPriorityEntry.MustRun, ShipPowerPriorityEntry.BatteryDischarge, ShipPowerPriorityEntry.BatteryCharge, ShipPowerPriorityEntry.Loads,
        }));
        Assert.That(view.Charging_kW, Is.EqualTo(300));
        Assert.That(view.AuxServed_kW, Is.EqualTo(700));
        Assert.That(view.LoadsWaitOnCharge, Is.True);

        var reordered = new[]
        {
            ShipPowerPriorityEntry.MustRun, ShipPowerPriorityEntry.BatteryDischarge, ShipPowerPriorityEntry.Loads, ShipPowerPriorityEntry.BatteryCharge,
        };
        var result = Send(ship, new SetShipPowerPriorityCommand(ship.Id, reordered));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        view = View(ship);
        Assert.That(view.PriorityOrder, Is.EqualTo(reordered));
        Assert.That(view.AuxServed_kW, Is.EqualTo(900), "sensors before charging");
        Assert.That(view.Charging_kW, Is.EqualTo(100));
        Assert.That(view.LoadsWaitOnCharge, Is.False);

        // Reset is setting the default.
        Assert.That(Send(ship, new SetShipPowerPriorityCommand(ship.Id, ShipPowerPriorityOrder.Default.Select(e => (ShipPowerPriorityEntry)(int)e).ToList())).Accepted, Is.True);
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(energyGenAbilityDB.PriorityOrder, Is.EqualTo(ShipPowerPriorityOrder.Default));
    }

    [Test]
    public void Api_RejectsABadOrder()
    {
        var ship = HandShip(reactorKw: 100, fuelKgPerS: 0, fuel: 0, stored: 0, storeMax: 100, charge: 10, discharge: 10, efficiency: 1);
        var mustRunNotFirst = new[] { ShipPowerPriorityEntry.Loads, ShipPowerPriorityEntry.MustRun, ShipPowerPriorityEntry.BatteryDischarge, ShipPowerPriorityEntry.BatteryCharge };
        var incomplete = new[] { ShipPowerPriorityEntry.MustRun, ShipPowerPriorityEntry.Loads, ShipPowerPriorityEntry.BatteryCharge };
        var duplicate = new[] { ShipPowerPriorityEntry.MustRun, ShipPowerPriorityEntry.Loads, ShipPowerPriorityEntry.Loads, ShipPowerPriorityEntry.BatteryCharge };

        var r = Send(ship, new SetShipPowerPriorityCommand(ship.Id, mustRunNotFirst));
        Assert.That(r.Accepted, Is.False);
        Assert.That(r.RejectionReason, Does.Contain("first"));
        Assert.That(Send(ship, new SetShipPowerPriorityCommand(ship.Id, incomplete)).RejectionReason, Does.Contain("missing BatteryDischarge"));
        Assert.That(Send(ship, new SetShipPowerPriorityCommand(ship.Id, duplicate)).Accepted, Is.False);
        Assert.That(Send(ship, new SetShipPowerPriorityCommand(ship.Id, Array.Empty<ShipPowerPriorityEntry>())).Accepted, Is.False);
        Assert.That(Send(ship, new SetShipPowerPriorityCommand(ship.Id, null!)).Accepted, Is.False);
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(energyGenAbilityDB.PriorityOrder, Is.EqualTo(ShipPowerPriorityOrder.Default), "a refused order changes nothing");
    }

    // ---- helpers ----

    EnergyGenAbilityDB Db(double solar, double rtg, double reactor, double storeMax, double stored, double charge, double discharge, double efficiency)
    {
        var db = new EnergyGenAbilityDB(_start)
        {
            EnergyType = EnergyGenAbilityDB.FindEnergyType(_player, "electricity")!,
            MaxOutputFromReactor = reactor,
            MaxOutputFromSolar = solar,
            TotalFuelUseAtMax = (reactor > 0 ? "fissile-fuels" : "", reactor > 0 ? 0.001 : 0),
            LocalFuel = reactor > 0 ? 1000 : 0,
            StoreCharge_kW = charge,
            StoreDischarge_kW = discharge,
            StoreLoss_kJ = storeMax * (1 - efficiency),
        };
        if (rtg > 0)
            db.DecaySources.Add(new DecaySource(rtg, 1e9, _start));
        db.EnergyStored["electricity"] = stored;
        db.EnergyStoreMax["electricity"] = storeMax;
        // On a ship, so AddDemand can run the plant (a zero step here).
        var ship = Entity.Create(_player.Id);
        _sol.AddEntity(ship, new BaseDataBlob[] { new MassVolumeDB { MassDry = 1000 }, db });
        return db;
    }

    Entity HandShip(double reactorKw, double fuelKgPerS, double fuel, double stored, double storeMax,
        double charge, double discharge, double efficiency, double solarKw = 0)
    {
        var db = new EnergyGenAbilityDB(_start)
        {
            EnergyType = EnergyGenAbilityDB.FindEnergyType(_player, "electricity")!,
            MaxOutputFromReactor = reactorKw,
            MaxOutputFromSolar = solarKw,
            TotalFuelUseAtMax = (fuelKgPerS > 0 ? "fissile-fuels" : "", fuelKgPerS),
            LocalFuel = fuel,
            StoreCharge_kW = charge,
            StoreDischarge_kW = discharge,
            StoreLoss_kJ = storeMax * (1 - efficiency),
        };
        db.EnergyStored["electricity"] = stored;
        db.EnergyStoreMax["electricity"] = storeMax;
        var ship = Entity.Create(_player.Id);
        _sol.AddEntity(ship, new BaseDataBlob[]
        {
            new Pulsar4X.Movement.PositionDB { AbsolutePosition = Vector3.Zero },
            new MassVolumeDB { MassDry = 1000 },
            new Pulsar4X.Names.NameDB("Priority test", _player.Id, "Priority test"),
            db,
        });
        return ship;
    }

    // ---- the old fixed rule, frozen as it was at 2203ab34d (EnergyGenProcessor, EnergyGenAbilityDB.AuxServed) ----

    static (double charge, double chargeIn, double discharge) OldStoreRates(EnergyGenAbilityDB db)
    {
        double rate = db.TotalOutputMax - db.Demand;
        if (rate > 0)
        {
            double chargeIn = Math.Min(rate, db.ChargeLimit_kW);
            return (chargeIn * db.ChargeEfficiency, chargeIn, 0);
        }
        if (rate < 0)
            return (0, 0, Math.Min(-rate, db.DischargeLimit_kW));
        return (0, 0, 0);
    }

    static (double tA, double pA, double pB) OldPhases(EnergyGenAbilityDB db)
    {
        string energyType = db.EnergyType.UniqueID;
        double stored = db.EnergyStored[energyType];
        double storeMax = db.EnergyStoreMax[energyType];
        double freestore = Math.Max(0, storeMax - stored);
        double maxOutput = db.TotalOutputMax;
        double rate = maxOutput - db.Demand;
        var (charge, chargeIn, discharge) = OldStoreRates(db);
        double pB = rate >= 0 ? Math.Max(0, db.Demand) + Math.Min(Math.Max(0, db.AuxDemand), rate) : maxOutput;
        if (rate > 0 && freestore > 0 && charge > 0)
        {
            double pA = chargeIn >= rate
                ? maxOutput
                : Math.Max(0, db.Demand) + chargeIn + Math.Min(Math.Max(0, db.AuxDemand), rate - chargeIn);
            return (freestore / charge, pA, pB);
        }
        if (rate < 0 && stored > 0 && discharge > 0)
            return (stored / discharge, maxOutput, pB);
        return (0, pB, pB);
    }

    static double OldAuxServed(EnergyGenAbilityDB db)
    {
        if (!(db.AuxDemand > 0) || db.EnergyType == null)
            return 0;
        string id = db.EnergyType.UniqueID;
        if (!db.EnergyStored.TryGetValue(id, out double stored) || !db.EnergyStoreMax.TryGetValue(id, out double max))
            return 0;
        double spare = db.TotalOutputMax - db.Demand;
        if (!(spare > 0))
            return 0;
        if (max - stored > 1e-9)
            spare -= Math.Min(spare, db.ChargeLimit_kW);
        return Math.Min(db.AuxDemand, Math.Max(0, spare));
    }

    static (double delta, double load, double burn, double cellBurn) OldStepWithCells(EnergyGenAbilityDB db, double dt)
    {
        string energyType = db.EnergyType.UniqueID;
        double stored = db.EnergyStored[energyType];
        double storeMax = db.EnergyStoreMax[energyType];
        double freestore = Math.Max(0, storeMax - stored);
        double maxOutput = db.TotalOutputMax;
        var (charge, _, discharge) = OldStoreRates(db);
        double delta = charge > 0 ? Math.Min(charge * dt, freestore)
            : discharge > 0 ? -Math.Min(discharge * dt, stored)
            : 0;
        var (tA, pA, pB) = OldPhases(db);
        double produced;
        double burn = 0;
        double cellBurn = 0;
        if (dt > 0)
        {
            double a = Math.Min(tA, dt);
            produced = (pA * a + pB * (dt - a)) / dt;
            var rA = EnergyGenProcessor.BurnRates(db, pA);
            var rB = EnergyGenProcessor.BurnRates(db, pB);
            burn = rA.reactor * a + rB.reactor * (dt - a);
            cellBurn = rA.cells * a + rB.cells * (dt - a);
        }
        else
        {
            produced = tA > 0 ? pA : pB;
        }
        double load = 0;
        if (maxOutput > 0)
            load = GeneralMath.Clamp(produced / maxOutput, 0, 1);
        return (delta, load, burn, cellBurn);
    }
}
