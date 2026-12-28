using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// lunaAttempt-20261128: Earth HQ held a cargo transfer for Starship I (2,947,364 kg of methalox in
/// escrow) for a year. A colony has one transfer slot and a blocking transfer lane, so every later
/// load there ran on the ship's side only, at 3 kg/s. Cause: the refuel planner submitted the
/// supplier's half while the ship was still a trip away. These pin the planner, the cleanup when a
/// half is dropped, and the recovery of a save that already holds such a transfer.
/// </summary>
[TestFixture]
[NonParallelizable]
public class CargoTransferSlotTests
{
    Game _game = null!;
    Entity _faction = null!;
    StarSystem _sol = null!;
    Entity _ship = null!;
    Entity _hq = null!;
    ICargoable _fuel = null!;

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
        _hq = Hq(_sol);
        Assert.That(FuelSituation.TryGetFuelMass(_ship, out _fuel, out _, out _), Is.True);
    }

    Entity Hq(StarSystem sol) => sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
        .First(c => c.FactionOwnerID == _faction.Id
                    && (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == NameLookup.GetFirstEntityWithName(sol, "Earth"));

    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    static void Run(Game game, TimeSpan span, TimeSpan step)
    {
        var end = game.TimePulse.GameGlobalDateTime + span;
        while (game.TimePulse.GameGlobalDateTime < end)
        {
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + step);
            game.TimePulse.WaitUntilStopped();
            Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
        }
    }

    void RunUntil(Func<bool> done, TimeSpan limit, TimeSpan step)
    {
        var end = Now + limit;
        while (!done() && Now < end)
            Run(_game, step, step);
    }

    static long Units(Entity e, ICargoable item) => (e.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(item, false);

    static IEnumerable<CargoTransferOrder> Transfers(Entity e) =>
        e.TryGetDataBlob<ActionQueueDB>(out var q) ? q.ActionList.OfType<CargoTransferOrder>() : Enumerable.Empty<CargoTransferOrder>();

    /// <summary>The colony's single slot is empty and nothing is held for it.</summary>
    static void AssertSlotFree(Entity colony, string because)
    {
        Assert.That(colony.HasDataBlob<CargoTransferDB>(), Is.False, "transfer blob left on the colony: " + because);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var colonyCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(colonyCargoStorageDB.EscroItems, Is.Empty, "escrow left on the colony: " + because);
        Assert.That(Transfers(colony), Is.Empty, "transfer order left in the colony's queue: " + because);
    }

    void Park(Entity parent, double altitude_m)
    {
        if (!parent.TryGetDataBlob<MassVolumeDB>(out var mass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        if (!_ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        _ship.SetDataBlob(OrbitDB.FromAsteroidFormat_r(parent, mass.MassDry,
            massVolumeDB.MassDry, mass.RadiusInM + altitude_m, 0, 0, 0, 0, 0, Now));
        OrbitProcessor.ProcessEntity(_ship, Now);
    }

    void Remove(Entity ship, long units)
    {
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        shipCargoStorageDB.RemoveCargoByUnit(_fuel, units);
        CargoTransferProcessor.UpdateMassFuelAndDeltaV(ship);
    }

    Entity SecondShip(string name)
    {
        var faction = _faction;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = factionInfoDB.ShipDesigns["early-ship-design-starship"];
        var earth = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        if (!earth.TryGetDataBlob<MassVolumeDB>(out var earthMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double r = earthMassVolumeDB.RadiusInM * 6;
        return ShipFactory.CreateShip(design, faction, new Vector3(r, 0, 0), earth, name);
    }

    // -----------------------------------------------------------------------------------
    // The planner no longer takes the supplier's slot for the length of a trip
    // -----------------------------------------------------------------------------------

    [Test, Timeout(300000)]
    public void RefuelAt_ShipAway_ColonySlotStaysFreeUntilTheShipIsThere_ThenFillsAndFrees()
    {
        var earth = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        Park(earth, 30_000e3);
        Remove(_ship, Units(_ship, _fuel) / 4);
        long hqFuel = Units(_hq, _fuel);

        var goal = new Goal(GoalType.RefuelAt) { TargetEntityID = _hq.Id };
        AgentProcessor.AssignGoal(_ship, goal);
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Active), goal.Message);
        if (!_ship.TryGetDataBlob<ActionQueueDB>(out var queue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(queue.ActionList, Is.Not.Empty, "the ship is not alongside, so it has a move to fly");
        Assert.That(Transfers(_ship), Is.Empty, "the pair is built on arrival");

        // Mid-trip: the colony has no half, no escrow and no slot taken.
        Run(_game, TimeSpan.FromHours(1), TimeSpan.FromMinutes(10));
        AssertSlotFree(_hq, "the ship has not arrived");
        Assert.That(Units(_hq, _fuel), Is.EqualTo(hqFuel), "no fuel is held back from the colony for a ship still on its way");

        RunUntil(() => goal.Status is GoalStatus.Completed or GoalStatus.Failed, TimeSpan.FromDays(10), TimeSpan.FromHours(1));
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Completed), goal.Message);
        FuelSituation.TryGetFuelMass(_ship, out _, out double stored, out double capacity);
        Assert.That(stored / capacity, Is.GreaterThanOrEqualTo(0.98));
        AssertSlotFree(_hq, "the refuel finished");
        Assert.That(_ship.HasDataBlob<CargoTransferDB>(), Is.False);
    }

    // -----------------------------------------------------------------------------------
    // Finish, cancel and drop all free the slot; the next ship gets the colony's rate
    // -----------------------------------------------------------------------------------

    [Test, Timeout(300000)]
    public void FinishedTransfer_FreesTheColonySlot_AndASecondShipMovesAtTheColonysRate()
    {
        Remove(_ship, 100_000);
        CargoTransferOrder.CreateCommands(_faction.Id, _ship, _hq, _fuel, CargoTransferOrder.Conditionals.WaitTillFull);
        RunUntil(() => !Transfers(_ship).Any() && !Transfers(_hq).Any(), TimeSpan.FromDays(2), TimeSpan.FromMinutes(30));
        AssertSlotFree(_hq, "the first transfer finished");

        var buddy = SecondShip("Buddy");
        if (!buddy.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        double shipRate = storage.TransferRate;
        if (!_hq.TryGetDataBlob<CargoStorageDB>(out var hqCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        double colonyRate = hqCargoStorageDB.TransferRate;
        Assume.That(colonyRate, Is.GreaterThan(shipRate * 10), "precondition: the colony is the fast side");
        long before = Units(buddy, _fuel);

        Assert.That(CargoTransferOrder.CreateCommands(_faction.Id, buddy, _hq, new List<(ICargoable item, long amount)> { (_fuel, 60_000) }), Is.True);
        Run(_game, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(1));
        Assert.That(_hq.HasDataBlob<CargoTransferDB>(), Is.True, "the colony's half is running");
        long moved = Units(buddy, _fuel) - before;
        Assert.That(moved, Is.GreaterThan((long)(shipRate * 240 * 4)),
            $"moved {moved} in 4 min; ship alone would be at most {shipRate * 240:0}");
    }

    [Test]
    public void DroppingAGoalsLines_GivesTheEscrowBackAndFreesTheColony()
    {
        Remove(_ship, 200_000);
        long hqFuel = Units(_hq, _fuel);
        var goal = new Goal(GoalType.RefuelAt) { TargetEntityID = _hq.Id };
        var (primary, secondary) = CargoTransferOrder.CreateRefuelPair(_faction.Id, _ship, _hq, _fuel,
            CargoTransferOrder.Conditionals.WaitTillFull);
        primary.ParentGoalId = goal.Id;
        Assert.That(_game.OrderHandler.HandleOrder(primary), Is.True);
        Assert.That(_game.OrderHandler.HandleOrder(secondary), Is.True);
        Run(_game, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(1));
        Assert.That(_hq.HasDataBlob<CargoTransferDB>(), Is.True, "precondition: both halves running");
        Assert.That(Units(_hq, _fuel), Is.LessThan(hqFuel));

        // The way a failed goal drops its lines.
        if (!_ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        actionQueueDB.ClearFor(goal);

        AssertSlotFree(_hq, "the goal was dropped");
        Assert.That(_ship.HasDataBlob<CargoTransferDB>(), Is.False);
        if (!_ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.EscroItems, Is.Empty);
    }

    [Test]
    public void StoppedTransfer_FreesTheColonySlot()
    {
        Remove(_ship, 200_000);
        long hqFuel = Units(_hq, _fuel);
        long shipFuel = Units(_ship, _fuel);
        CargoTransferOrder.CreateCommands(_faction.Id, _ship, _hq, _fuel, CargoTransferOrder.Conditionals.WaitTillFull);
        Run(_game, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(1));
        var order = Transfers(_ship).Single();
        order.Stop(Now);
        if (!_ship.TryGetDataBlob<ActionQueueDB>(out var shipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        shipActionQueueDB.ActionList.Remove(order);
        AssertSlotFree(_hq, "the ship's order was cancelled");
        long moved = Units(_ship, _fuel) - shipFuel;
        Assert.That(Units(_hq, _fuel), Is.EqualTo(hqFuel - moved), "what moved stays moved; the rest is back on the colony");
    }

    // -----------------------------------------------------------------------------------
    // Saves that already hold a stuck slot
    // -----------------------------------------------------------------------------------

    (Game game, Entity ship, Entity hq) Reload()
    {
        var (loaded, faction) = GameSetup.LoadSaveJson(Game.Save(_game));
        var sol = loaded.Systems.Single(s => s.ID == "system-sol");
        var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(s => s.Id == _ship.Id);
        var hq = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Single(c => c.Id == _hq.Id);
        loaded.Settings.EnforceSingleThread = true;
        // A system nobody is watching runs its hotloops at a tenth of the rate. Watch it.
        foreach (var system in loaded.Systems)
        {
            system.ManagerSubpulses.FrequencyMultiplier = 1.0;
            system.ManagerSubpulses.HotLoopProcessorsNextRun[typeof(ActionQueueDB)] = loaded.TimePulse.GameGlobalDateTime;
        }
        return (loaded, ship, hq);
    }

    [Test, Timeout(300000)]
    public void LoadedSave_SupplierHalfWhoseShipHalfIsGone_IsReleased()
    {
        long hqFuel = Units(_hq, _fuel);
        // An older build dropped the ship's half without Stop: the colony's half runs for ever.
        Remove(_ship, 100_000);
        var (_, secondary) = CargoTransferOrder.CreateRefuelPair(_faction.Id, _ship, _hq, _fuel,
            CargoTransferOrder.Conditionals.WaitTillFull);
        Assert.That(_game.OrderHandler.HandleOrder(secondary), Is.True);
        Run(_game, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(1));
        Assert.That(_hq.HasDataBlob<CargoTransferDB>(), Is.True, "precondition: the colony's half is running");
        Assert.That(Units(_hq, _fuel), Is.LessThan(hqFuel));
        var (loaded, ship, hq) = Reload();
        Assert.That(hq.HasDataBlob<CargoTransferDB>(), Is.True, "precondition: the save carries the stuck slot");
        Run(loaded, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(10));
        Assert.That(hq.HasDataBlob<CargoTransferDB>(), Is.False);
        if (!hq.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.EscroItems, Is.Empty);
        Assert.That(Transfers(hq), Is.Empty);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB2.EscroItems, Is.Empty);
        if (!hq.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB3)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB3.GetUnitsStored(_fuel, false), Is.GreaterThanOrEqualTo(hqFuel - 100_000),
            "the held fuel is back on the colony");
    }

    /// <summary>
    /// The Starship I case: supplier half running at the colony, the ship's half still queued
    /// behind a cruise in another sphere, so no pass can move anything. A second ship's transfer
    /// is stuck behind it. The recovery frees the colony and drops the ship's queued half so the
    /// refuel goal builds a fresh pair on arrival.
    /// </summary>
    [Test, Timeout(300000)]
    public void LoadedSave_SupplierHalfStartedBeforeTheShipCouldArrive_IsReleased_AndTheNextShipRuns()
    {
        Park(NameLookup.GetFirstEntityWithName(_sol, "Mars"), 300e3);
        var goal = new Goal(GoalType.RefuelAt) { TargetEntityID = _hq.Id };
        Remove(_ship, 200_000);
        long hqFuel = Units(_hq, _fuel);

        var (primary, secondary) = CargoTransferOrder.CreateRefuelPair(_faction.Id, _ship, _hq, _fuel,
            CargoTransferOrder.Conditionals.WaitTillFull);
        primary.ParentGoalId = goal.Id;
        primary.ActionOnDate = Now + TimeSpan.FromDays(400); // queued behind the cruise
        Assert.That(_game.OrderHandler.HandleOrder(primary), Is.True);
        Assert.That(_game.OrderHandler.HandleOrder(secondary), Is.True);

        var buddy = SecondShip("Buddy");
        long buddyBefore = Units(buddy, _fuel);
        CargoTransferOrder.CreateCommands(_faction.Id, buddy, _hq, new List<(ICargoable item, long amount)> { (_fuel, 60_000) });
        // Short of the sweep's confirm time, which would already release it in this game.
        Run(_game, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(1));
        Assert.That(Transfers(_hq).Count(), Is.EqualTo(2), "precondition: the colony's queue holds the stuck half and the next ship's half");
        Assert.That(Units(buddy, _fuel) - buddyBefore, Is.LessThan(5_000),
            "precondition: the next ship is held to its own slow rate behind the stuck half");

        var (loaded, ship, hq) = Reload();
        var buddyLoaded = loaded.Systems.Single(s => s.ID == "system-sol").GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(s => s.Id == buddy.Id);
        Assert.That(Transfers(ship).Count(), Is.EqualTo(1), "precondition: the ship still holds its queued half");

        Run(loaded, TimeSpan.FromHours(1), TimeSpan.FromMinutes(10));

        Assert.That(Transfers(ship), Is.Empty, "the ship's queued half went with it");
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.EscroItems, Is.Empty);
        Assert.That(Units(hq, _fuel), Is.GreaterThanOrEqualTo(hqFuel - 60_000), "the stuck escrow is back on the colony");
        if (!ship.TryGetDataBlob<ShipLogDB>(out var shipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
        Assert.That(shipLogDB.Entries.Any(e => e.Text.StartsWith("Released the cargo transfer with")), Is.True);

        // The next ship now has the colony's slot and rate.
        Run(loaded, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1));
        long moved = Units(buddyLoaded, _fuel) - buddyBefore;
        Assert.That(moved, Is.GreaterThan(20_000), $"moved {moved}");
    }

    [Test]
    public void SweepWaitsForTwoPasses_SoAHalfBeingEnqueuedIsNotTakenForAnOrphan()
    {
        var (primary, secondary) = CargoTransferOrder.CreateRefuelPair(_faction.Id, _ship, _hq, _fuel,
            CargoTransferOrder.Conditionals.WaitTillFull);
        // Escrow exists (the constructor took it) but no order is queued yet.
        Remove(_ship, 1);
        var at = Now;
        CargoTransferOrphans.Sweep(_hq, at);
        if (!_hq.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.EscroItems, Is.Not.Empty, "first sighting only notes it");
        _game.OrderHandler.HandleOrder(primary);
        _game.OrderHandler.HandleOrder(secondary);
        CargoTransferOrphans.Sweep(_hq, at + TimeSpan.FromMinutes(10));
        if (!_hq.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB2.EscroItems, Is.Not.Empty, "both halves exist, so it is healthy");
        Assert.That(Transfers(_hq).Count(), Is.EqualTo(1));
    }
}
