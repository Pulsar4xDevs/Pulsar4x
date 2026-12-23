using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Logistics;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Concurrent transfers 1222: a ship takes on fuel and cargo at one colony at the same time. Both run as their own lines on each
/// end's <see cref="CargoTransferDB"/>, the end's rate shared between them, and anything queued after them (a move, a wait)
/// still waits for both.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ConcurrentTransferTests
{
    Game _game = null!;
    Entity _faction = null!;
    StarSystem _sol = null!;
    Entity _ship = null!;
    Entity _hq = null!;
    ICargoable _fuel = null!;
    ICargoable _goods = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var catalog = GameLifecycle.BuildCatalog(store);
        var request = GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        _game = result!.Value.game;
        _faction = result.Value.faction;
        _game.Settings.EnforceSingleThread = true;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        _ship = _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .Single(s => (s.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(_faction.Id) == "Starship I");
        _hq = _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .First(c => c.FactionOwnerID == _faction.Id
                        && (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == NameLookup.GetFirstEntityWithName(_sol, "Earth"));
        Assert.That(FuelSituation.TryGetFuelMass(_ship, out _fuel, out _, out _), Is.True);

        // Goods the colony holds plenty of, other than the fuel, and a hold for them aboard.
        if (!_ship.TryGetDataBlob<CargoStorageDB>(out var shipStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!_hq.TryGetDataBlob<CargoStorageDB>(out var hqStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        _goods = hqStore.TypeStores
            .Where(t => t.Key != _fuel.CargoTypeID)
            .SelectMany(t => t.Value.CurrentStoreInUnits.Where(u => u.Value >= 20_000).Select(u => t.Value.Cargoables[u.Key]))
            .Where(c => c.MassPerUnit > 0 && c.MassPerUnit <= 10 && c is not PackedCargo && c is not SpeciesCargo)
            .OrderByDescending(c => hqStore.GetUnitsStored(c, false))
            .FirstOrDefault()!;
        Assume.That(_goods, Is.Not.Null, "precondition: Earth HQ holds goods");
        if (!shipStore.TypeStores.ContainsKey(_goods.CargoTypeID))
            shipStore.TypeStores[_goods.CargoTypeID] = new TypeStore(1e7);
    }

    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    void Run(TimeSpan span, TimeSpan step)
    {
        var end = Now + span;
        while (Now < end)
        {
            _game.TimePulse.TimeStep(Now + step);
            _game.TimePulse.WaitUntilStopped();
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
        }
    }

    static long Units(Entity e, ICargoable item) => (e.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(item, false);

    void EmptyTank(long units)
    {
        if (!_ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        shipCargoStorageDB.RemoveCargoByUnit(_fuel, units);
        CargoTransferProcessor.UpdateMassFuelAndDeltaV(_ship);
    }

    long GoodsRoom() => Math.Min(Units(_hq, _goods), (_ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetFreeUnitSpace(_goods));

    /// <summary>A blocking order on the movement lane, standing in for a departure: notes when it is started.</summary>
    sealed class Departure : EntityAction
    {
        public bool Started;
        public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
        public override bool IsBlocking => true;
        public override string Name => "Depart";
        public override string Details => "";
        internal override bool IsValidCommand(Game game)
            => CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _, out _entityCommanding);
        internal override void Execute(DateTime atDateTime) { Started = true; MarkRunning(); }
        protected override void CheckProgress()
        {
            if (Started)
                Succeed();
        }
        public override EntityAction Clone() => throw new NotImplementedException();
    }

    [Test, Timeout(300000)]
    public void FuelAndCargo_AtOneColony_RunSideBySide_AndTheDepartureWaitsForBoth()
    {
        EmptyTank(150_000);
        long goods = Math.Min(GoodsRoom(), 60_000);
        Assume.That(goods, Is.GreaterThan(20_000), "precondition: room aboard for the goods");
        long fuelBefore = Units(_ship, _fuel), goodsBefore = Units(_ship, _goods);

        CargoTransferOrder.CreateCommands(_faction.Id, _ship, _hq, _fuel, CargoTransferOrder.Conditionals.WaitTillFull);
        Assert.That(CargoTransferOrder.CreateCommands(_faction.Id, _ship, _hq, new List<(ICargoable, long)> { (_goods, goods) }), Is.True);
        var departure = new Departure
        {
            RequestingFactionGuid = _faction.Id,
            EntityCommandingGuid = _ship.Id,
            CreatedDate = Now,
            ActionOnDate = Now,
        };
        Assert.That(_game.OrderHandler.HandleOrder(departure), Is.True);

        // A Background system's cargo pass runs every ten minutes.
        Run(TimeSpan.FromMinutes(11), TimeSpan.FromMinutes(1));
        if (!_ship.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
        Assert.That(cargoTransferDB.Lines, Has.Count.EqualTo(2), "fuel and goods run as two lines on the ship");
        if (!_hq.TryGetDataBlob<CargoTransferDB>(out var hqCargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
        Assert.That(hqCargoTransferDB.Lines, Has.Count.EqualTo(2), "and on the colony");
        Assert.That(Units(_ship, _fuel), Is.GreaterThan(fuelBefore), "fuel is coming aboard");
        Assert.That(Units(_ship, _goods), Is.GreaterThan(goodsBefore), "goods are coming aboard at the same time");
        Assert.That(departure.Started, Is.False, "the departure waits while the transfers run");

        var end = Now + TimeSpan.FromDays(3);
        while ((_ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB) ? actionQueueDB : throw new KeyNotFoundException(nameof(ActionQueueDB))).ActionList.OfType<CargoTransferOrder>().Any() && Now < end)
        {
            Assert.That(departure.Started, Is.False, "the departure waits until every transfer ahead of it is done");
            Run(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
        }
        Run(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
        Assert.That(Units(_ship, _goods) - goodsBefore, Is.EqualTo(goods));
        FuelSituation.TryGetFuelMass(_ship, out _, out double stored, out double capacity);
        Assert.That(stored / capacity, Is.GreaterThanOrEqualTo(0.98));
        Assert.That(departure.Started, Is.True, "both transfers done: the departure goes");
        Assert.That(_ship.HasDataBlob<CargoTransferDB>(), Is.False);
        Assert.That(_hq.HasDataBlob<CargoTransferDB>(), Is.False);
    }

    [Test, Timeout(300000)]
    public void TwoLinesOnTheColony_ShareItsRate()
    {
        EmptyTank(400_000);
        long goods = GoodsRoom();
        CargoTransferOrder.CreateCommands(_faction.Id, _ship, _hq, _fuel, CargoTransferOrder.Conditionals.WaitTillFull);
        CargoTransferOrder.CreateCommands(_faction.Id, _ship, _hq, new List<(ICargoable, long)> { (_goods, goods) });
        if (!_hq.TryGetDataBlob<CargoTransferDB>(out var colonyEnd)) throw new KeyNotFoundException(nameof(CargoTransferDB));
        Assert.That(colonyEnd.Lines, Has.Count.EqualTo(2), "precondition: both halves run on the colony");
        Assert.That(CargoTransferProcessor.ShareOf(colonyEnd), Is.EqualTo(0.5));

        var data = colonyEnd.Lines[0].TransferData;
        var leg = SurfaceLaunch.LegOf(data.PrimaryEntity, data.SecondaryEntity);
        if (!_hq.TryGetDataBlob<CargoStorageDB>(out var hqCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        double colonyRate = SurfaceLaunch.EndRate(_hq, hqCargoStorageDB, _hq, _ship, leg) * ShipCrew.WorkRate(_hq);
        Assume.That(colonyRate, Is.GreaterThan(0));
        const int seconds = 60;
        Assume.That(goods * _goods.MassPerUnit, Is.GreaterThan(colonyRate * seconds), "precondition: enough goods for a full pass");

        double fuelKg = Units(_ship, _fuel) * _fuel.MassPerUnit, goodsKg = Units(_ship, _goods) * _goods.MassPerUnit;
        new CargoTransferProcessor().ProcessEntity(colonyEnd, seconds);
        double movedFuel = Units(_ship, _fuel) * _fuel.MassPerUnit - fuelKg;
        double movedGoods = Units(_ship, _goods) * _goods.MassPerUnit - goodsKg;

        double budget = colonyRate * seconds;
        TestContext.Progress.WriteLine($"colony {colonyRate:0.##} kg/s: fuel {movedFuel:0} kg, goods {movedGoods:0} kg of {budget:0} kg");
        Assert.That(movedFuel + movedGoods, Is.LessThanOrEqualTo(budget + _fuel.MassPerUnit + _goods.MassPerUnit),
            "the colony never moves more than its rate, however many transfers it runs");
        Assert.That(movedFuel, Is.EqualTo(budget / 2).Within(budget * 0.05 + _fuel.MassPerUnit), "fuel has half the colony's rate");
        Assert.That(movedGoods, Is.EqualTo(budget / 2).Within(budget * 0.05 + _goods.MassPerUnit), "goods have the other half");
    }

    [Test]
    public void ShuttleView_RefuelBesideTheCargo_IsShown()
    {
        // Refuel animation 1222: the map's shuttle view used to take only the oldest line, so a top-off started after the cargo
        // (as FuelTopOff does) was never drawn; and the Early Tech Starship, with no shuttlebay, had no view at all.
        EmptyTank(150_000);
        long goods = Math.Min(GoodsRoom(), 10_000);
        Assert.That(CargoTransferOrder.CreateCommands(_faction.Id, _ship, _hq, new List<(ICargoable, long)> { (_goods, goods) }), Is.True);
        var cargoOnly = CargoShuttles.ViewOf(_ship);
        Assert.That(cargoOnly, Is.Not.Null, "the Spaceport's shuttles fly the cargo to a ship with no bay");
        Assert.That(cargoOnly!.Fuel || cargoOnly.FuelAlongside, Is.False, "cargo alone: no refuelling");
        Assert.That(cargoOnly.Manifest, Is.EqualTo(new[] { new Pulsar4X.Api.CargoManifestLine(_goods.Name, goods, goods * (double)_goods.MassPerUnit, true) }),
            "the manifest: the goods, going aboard");

        CargoTransferOrder.CreateCommands(_faction.Id, _ship, _hq, _fuel, CargoTransferOrder.Conditionals.WaitTillFull);
        if (!_ship.TryGetDataBlob<CargoTransferDB>(out var shipCargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
        Assert.That(shipCargoTransferDB.Lines, Has.Count.EqualTo(2), "precondition: the fuel runs beside the cargo");
        var both = CargoShuttles.ViewOf(_ship)!;
        Assert.That(both.FuelAlongside, Is.True, "the refuelling is shown beside the cargo");
        Assert.That(both.Fuel, Is.False);
        Assert.That(both.PartnerId, Is.EqualTo(_hq.Id));
        Assert.That(both.TotalKg, Is.GreaterThan(cargoOnly.TotalKg), "both transfers' mass");
    }

    [Test]
    public void ShuttleView_RefuelOnly_IsFuel()
    {
        EmptyTank(150_000);
        CargoTransferOrder.CreateCommands(_faction.Id, _ship, _hq, _fuel, CargoTransferOrder.Conditionals.WaitTillFull);
        var view = CargoShuttles.ViewOf(_ship);
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.Fuel, Is.True);
        Assert.That(view.FuelAlongside, Is.False);
    }

    [Test]
    public void SameGoodsAtTheSameColony_WaitTheirTurn()
    {
        long goods = Math.Min(GoodsRoom(), 4_000) / 2;
        CargoTransferOrder.CreateCommands(_faction.Id, _ship, _hq, new List<(ICargoable, long)> { (_goods, goods) });
        CargoTransferOrder.CreateCommands(_faction.Id, _ship, _hq, new List<(ICargoable, long)> { (_goods, goods) });
        if (!_ship.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
        Assert.That(cargoTransferDB.Lines, Has.Count.EqualTo(1), "a second order for the same goods there waits");
    }

    [Test, Timeout(300000)]
    public void LoadGoods_TopsTheTankOffBesideTheLoad_AndFinishesWhenBothAreDone()
    {
        EmptyTank(150_000);
        long goods = Math.Min(GoodsRoom(), 10_000);
        var lines = new List<MoveGoodsLine> { new() { ItemId = _goods.ID, Requested = goods } };
        var load = LoadGoodsAction.Create(_ship, _hq.Id, 0, lines, plotDestination: false);
        Assert.That(_game.OrderHandler.HandleOrder(load), Is.True);

        Run(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        if (!_ship.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
        var lineItems = cargoTransferDB.Lines
            .SelectMany(l => l.TransferData.OrderedToTransfer.Select(t => t.item.ID)).ToList();
        Assert.That(lineItems, Does.Contain(_fuel.ID), "the top-off runs beside the load");
        Assert.That(lineItems, Does.Contain(_goods.ID));

        var end = Now + TimeSpan.FromDays(3);
        while ((_ship.TryGetDataBlob<ActionQueueDB>(out var shipActionQueueDB) ? shipActionQueueDB : throw new KeyNotFoundException(nameof(ActionQueueDB))).ActionList.Contains(load) && Now < end)
            Run(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
        Assert.That(load.Status, Is.Not.EqualTo(ActionStatus.Failed), load.DetailText);
        FuelSituation.TryGetFuelMass(_ship, out _, out double stored, out double capacity);
        Assert.That(stored / capacity, Is.GreaterThanOrEqualTo(0.98), "the load finished only with the tank topped off");
        Assert.That(_hq.HasDataBlob<CargoTransferDB>(), Is.False);
    }

    [Test]
    public void TopOff_IsNotTakenAtAnotherFactionsColony_OrWhenTheCargoIsTheFuel()
    {
        EmptyTank(150_000);
        Assert.That(FuelTopOff.Start(_ship, _hq, new[] { _fuel }), Is.Null, "moving the fuel as cargo already fills the tank");
        var npc = _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().FirstOrDefault(c => c.FactionOwnerID != _faction.Id);
        if (npc != null)
            Assert.That(FuelTopOff.Start(_ship, npc, new[] { _goods }), Is.Null, "another faction's fuel is bought, not taken");
        Assert.That(FuelTopOff.Start(_ship, _hq, new[] { _goods }), Is.Not.Null, "own colony with fuel: topped off");
    }
}
