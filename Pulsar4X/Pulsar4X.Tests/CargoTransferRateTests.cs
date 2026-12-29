using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Cargo transfer rate 1219: a running transfer moves its stated kg/s over game time, whether anyone watches its system
/// (Foreground) or not (Background, where the cargo hotloop runs a tenth as often), and whatever the length of the time step.
/// The hotloop was handed the sub-step span (time since the system's previous sub-step) instead of the time since its own
/// last pass, so in a Background system with one-minute steps a ten-minute pass moved one minute's worth.
/// </summary>
[TestFixture]
[NonParallelizable]
public class CargoTransferRateTests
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
        _hq = _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .First(c => c.FactionOwnerID == _faction.Id
                        && (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == NameLookup.GetFirstEntityWithName(_sol, "Earth"));
        Assert.That(FuelSituation.TryGetFuelMass(_ship, out _fuel, out _, out _), Is.True);
        // A flat rate slow enough that the ship's tank (500 m³, ~410 t) does not fill in the three hours measured: the stock
        // Spaceport's low-orbit rate is four times this.
        if (!_hq.TryGetDataBlob<CargoStorageDB>(out var ground)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        ground.SetTransferBays(new List<TransferBay> { new(100_000 / 3600.0, 14000) });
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

    double ShipFuelKg() => (_ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(_fuel, false) * _fuel.MassPerUnit;

    /// <summary>
    /// The colony-to-ship rate, kg/s, both ends together, worked out as the processor and the map's shuttles do:
    /// each end's bays for the leg, times its crew's work rate.
    /// </summary>
    double StatedRate()
    {
        if (!_ship.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
        var data = cargoTransferDB.TransferData;
        var leg = SurfaceLaunch.LegOf(data!.PrimaryEntity, data.SecondaryEntity);
        double rate = 0;
        foreach (var end in new[] { data.PrimaryEntity, data.SecondaryEntity })
        {
            if (!end.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            rate += SurfaceLaunch.EndRate(end, store, data.SecondaryEntity, data.PrimaryEntity, leg) * ShipCrew.WorkRate(end);
        }
        return rate;
    }

    /// <summary>
    /// Starts a refuel of Starship I from <paramref name="from"/> (Earth HQ unless given), runs it until fuel is moving, then
    /// measures the kg moved over <paramref name="span"/> in steps of <paramref name="step"/>. Returns moved kg, stated rate and
    /// the seconds measured.
    /// </summary>
    (double movedKg, double rate, double seconds) Measure(TimeSpan span, TimeSpan step, Action? halfway = null, Entity? from = null)
    {
        if (!_ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        shipCargoStorageDB.RemoveCargoByUnit(_fuel, 2_000_000);
        CargoTransferProcessor.UpdateMassFuelAndDeltaV(_ship);
        CargoTransferOrder.CreateCommands(_faction.Id, _ship, from ?? _hq, _fuel, CargoTransferOrder.Conditionals.WaitTillFull);

        // Until the transfer has made its first pass: then the measured span starts at a pass.
        double before = ShipFuelKg();
        var limit = Now + TimeSpan.FromHours(2);
        while (ShipFuelKg() == before && Now < limit)
            Run(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        Assert.That(ShipFuelKg(), Is.GreaterThan(before), "precondition: the refuel is moving fuel");
        Assert.That(_ship.HasDataBlob<CargoTransferDB>(), Is.True);

        double rate = StatedRate();
        Assert.That(rate, Is.GreaterThan(0), "precondition: a stated rate");
        double start = ShipFuelKg();
        var t0 = Now;
        if (halfway != null)
        {
            Run(span / 2, step);
            halfway();
            Run(span / 2, step);
        }
        else
            Run(span, step);
        Assert.That(_ship.HasDataBlob<CargoTransferDB>(), Is.True, "precondition: the refuel is still running at the end");
        double moved = ShipFuelKg() - start;
        double seconds = (Now - t0).TotalSeconds;
        TestContext.Progress.WriteLine($"{_sol.ActivityState} x{_sol.ManagerSubpulses.FrequencyMultiplier}, step {step}: " +
            $"moved {moved:0} kg in {seconds:0} s = {moved / seconds:0.###} kg/s; stated {rate:0.###} kg/s; ratio {moved / seconds / rate:0.###}");
        return (moved, rate, seconds);
    }

    /// <summary>Within one pass of the stated rate (a pass at the end of the span may not have run yet).</summary>
    static void AssertMatchesRate((double movedKg, double rate, double seconds) m, TimeSpan pass)
    {
        double expected = m.rate * m.seconds;
        Assert.That(m.movedKg, Is.LessThanOrEqualTo(expected + m.rate * 1 + 1e-6), "no more than the rate allows");
        Assert.That(m.movedKg, Is.GreaterThanOrEqualTo(expected - m.rate * pass.TotalSeconds - 1e-6),
            $"moved {m.movedKg:0} kg; the stated {m.rate:0.###} kg/s over {m.seconds:0} s is {expected:0} kg");
    }

    [Test, Timeout(600000)]
    public void Background_OneMinuteSteps_MovesTheStatedRate()
    {
        Assert.That(_sol.ActivityState, Is.EqualTo(SystemActivityState.Background), "precondition: nobody is watching Sol");
        var m = Measure(TimeSpan.FromHours(3), TimeSpan.FromMinutes(1));
        AssertMatchesRate(m, TimeSpan.FromMinutes(10));
    }

    [Test, Timeout(600000)]
    public void Background_HourSteps_MovesTheStatedRate()
    {
        var m = Measure(TimeSpan.FromHours(3), TimeSpan.FromHours(1));
        AssertMatchesRate(m, TimeSpan.FromMinutes(10));
    }

    [Test, Timeout(600000)]
    public void Foreground_OneMinuteSteps_MovesTheStatedRate()
    {
        _sol.IncrementExternalObserver(priority: true);
        Assert.That(_sol.ActivityState, Is.EqualTo(SystemActivityState.Foreground), "precondition: the player is watching Sol");
        var m = Measure(TimeSpan.FromHours(3), TimeSpan.FromMinutes(1));
        AssertMatchesRate(m, TimeSpan.FromMinutes(1));
    }

    [Test, Timeout(600000)]
    public void Foreground_FiveSecondSteps_MovesTheStatedRate()
    {
        _sol.IncrementExternalObserver(priority: true);
        var m = Measure(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(5));
        AssertMatchesRate(m, TimeSpan.FromMinutes(1));
    }

    [Test, Timeout(600000)]
    public void WatchedThenNot_MovesTheStatedRate()
    {
        _sol.IncrementExternalObserver(priority: true);
        var m = Measure(TimeSpan.FromHours(3), TimeSpan.FromMinutes(1), () =>
        {
            _sol.DecrementExternalObserver(priority: true);
            Assert.That(_sol.ActivityState, Is.EqualTo(SystemActivityState.Background));
        });
        AssertMatchesRate(m, TimeSpan.FromMinutes(10));
    }

    [Test, Timeout(600000)]
    public void NotWatchedThenWatched_MovesTheStatedRate()
    {
        var m = Measure(TimeSpan.FromHours(3), TimeSpan.FromMinutes(1), () =>
        {
            _sol.IncrementExternalObserver(priority: true);
            Assert.That(_sol.ActivityState, Is.EqualTo(SystemActivityState.Foreground));
        });
        AssertMatchesRate(m, TimeSpan.FromMinutes(10));
    }

    /// <summary>Ship to ship: a second Starship alongside Starship I refuels it, nobody watching.</summary>
    [Test, Timeout(600000)]
    public void Background_ShipToShip_MovesTheStatedRate()
    {
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = factionInfoDB.ShipDesigns["early-ship-design-starship"];
        if (!_ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var tanker = ShipFactory.CreateShip(design, _faction, positionDB.RelativePosition, _ship.GetSOIParentEntity()!, "Tanker");
        // A ship made here has no crew aboard yet, nor fuel to give.
        if (tanker.TryGetDataBlob<ShipCrewDB>(out var crew))
        {
            var split = ShipCrew.SplitOf(tanker);
            crew.Aboard = split.Engine + split.Bridge + split.Work;
        }
        if (!tanker.TryGetDataBlob<CargoStorageDB>(out var tankerStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        tankerStore.AddCargoByUnit(_fuel, CargoMath.GetFreeUnitSpace(tankerStore, _fuel));
        Assert.That(tankerStore.GetUnitsStored(_fuel, false), Is.GreaterThan(400_000), "precondition: the tanker has fuel to give");
        Assert.That(_sol.ActivityState, Is.EqualTo(SystemActivityState.Background));
        var m = Measure(TimeSpan.FromHours(3), TimeSpan.FromMinutes(1), from: tanker);
        AssertMatchesRate(m, TimeSpan.FromMinutes(10));
    }
}
