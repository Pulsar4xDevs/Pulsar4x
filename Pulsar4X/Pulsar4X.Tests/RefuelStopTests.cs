using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// A stop for fuel at a move boundary (goals-memory-and-convenience.md, phase 5): how much is taken, from whom, and that the order
/// that wanted the leg carries on. The Early Tech start: a reaction-drive ship in Earth orbit beside our Earth colony.
/// <see cref="PlaytestMovementTests"/> has the detour, the margin and the order that cannot be flown.
/// </summary>
[TestFixture]
[NonParallelizable]
public class RefuelStopTests
{
    Game _game = null!;
    Entity _faction = null!;
    StarSystem _sol = null!;
    Entity _ship = null!;
    Entity _hq = null!;
    Entity _luna = null!;
    ICargoable _fuel = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var request = GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        _game = result!.Value.game;
        _faction = result.Value.faction;
        _game.Settings.EnforceSingleThread = true;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        _ship = _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .Single(s => s.GetDataBlob<NameDB>().GetName(_faction.Id) == "Starship I");
        var officer = Info.Commanders.First(c => c.GetDataBlob<CommanderDB>().Type == CommanderTypes.Navy);
        Assert.That(new CommandTranslator(_game).Translate(_faction, _ship, new AssignCaptainCommand(_ship.Id, officer.Id)).Accepted, Is.True);
        _luna = NameLookup.GetFirstEntityWithName(_sol, "Luna");
        _hq = _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .First(c => c.FactionOwnerID == _faction.Id
                        && c.GetDataBlob<ColonyInfoDB>().PlanetEntity == NameLookup.GetFirstEntityWithName(_sol, "Earth"));
        Assert.That(FuelSituation.TryGetFuelMass(_ship, out _fuel, out _, out _), Is.True);
    }

    FactionInfoDB Info => _faction.GetDataBlob<FactionInfoDB>();
    DateTime Now => _game.TimePulse.GameGlobalDateTime;
    long Free => _ship.GetDataBlob<CargoStorageDB>().GetFreeUnitSpace(_fuel);
    double LunaDv => MovePlanner.Preview(_ship, _luna, Now).DeltaV;

    void DrainTo(double deltaV)
    {
        var store = _ship.GetDataBlob<CargoStorageDB>();
        long step = Math.Max(1, store.GetUnitsStored(_fuel, false) / 400);
        while (_ship.GetDataBlob<NewtonThrustAbilityDB>().DeltaV > deltaV && store.GetUnitsStored(_fuel, false) > step)
        {
            store.RemoveCargoByUnit(_fuel, step);
            CargoTransferProcessor.UpdateMassFuelAndDeltaV(_ship);
        }
    }

    /// <summary>Our colony on Luna, with this much of our fuel.</summary>
    Entity LunaDepot(long units)
    {
        var colony = ColonyFactory.CreateColony(_faction, Info.Species[0], _luna, 0);
        var store = colony.GetDataBlob<CargoStorageDB>();
        store.TypeStores[_fuel.CargoTypeID] = new TypeStore(1e9);
        Assert.That(store.AddCargoByUnit(_fuel, units), Is.EqualTo(units));
        return colony;
    }

    FuelStop Decide()
    {
        Assert.That(MoveRefuelStop.TryDecide(_ship, _luna, Now, null, out var stop), Is.True);
        return stop;
    }

    void RunUntil(Func<bool> done, TimeSpan limit)
    {
        var end = Now + limit;
        while (!done() && Now < end)
        {
            _game.TimePulse.TimeStep(Now + TimeSpan.FromHours(1));
            _game.TimePulse.WaitUntilStopped();
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
        }
    }

    string Describe()
    {
        var goal = _ship.GetDataBlob<GoalsDB>().GivenGoal;
        string log = _ship.TryGetDataBlob<ShipLogDB>(out var book) ? string.Join(" / ", book.Entries.Select(e => e.Text)) : "";
        return $"{goal?.Status} '{goal?.Message}' queue: "
               + string.Join(" | ", _ship.GetDataBlob<ActionQueueDB>().ActionList.Select(a => $"{a.Name}[{a.Status}]")) + " log: " + log;
    }

    [Test]
    public void AFullTank_IsTaken_WhenTheDestinationHasNoFuel()
    {
        // Enough for the leg, not for both ways: a ship alongside fuel still fills up.
        DrainTo(LunaDv * 1.2);
        var stop = Decide();
        Assert.That(stop.At.Entity, Is.EqualTo(_hq));
        Assert.That(stop.Units, Is.EqualTo(Free));
        StringAssert.Contains("and back", stop.Why);

        DrainTo(LunaDv * 0.5);
        stop = Decide();
        Assert.That(stop.At.Entity, Is.EqualTo(_hq));
        Assert.That(stop.Units, Is.EqualTo(Free));
    }

    [Test]
    public void ACaptain_TakesNoJobHeCouldNotComeAwayFrom()
    {
        bool Takes() => OwnWork.TryPrice(_ship, new Goal(GoalType.ServeyBodies) { TargetEntityID = _luna.Id }, Now, out _);

        DrainTo(LunaDv * 2.2);
        Assert.That(Takes(), Is.True, "there and back");
        DrainTo(LunaDv * 1.5);
        Assert.That(Takes(), Is.False, "there, and no further");
        LunaDepot(100_000_000);
        Assert.That(Takes(), Is.True, "fuel to be had there");
    }

    [Test]
    public void FetchingGoodsForWhereTheShipIs_IsPricedAsTwoLegs()
    {
        var depot = LunaDepot(1);
        Assert.That(OwnWork.TryPrice(_ship, new Goal(GoalType.ServeyBodies) { TargetEntityID = _luna.Id }, Now, out var there), Is.True);
        Assert.That(OwnWork.TryPrice(_ship, new Goal(GoalType.Freighter) { CargoId = "iron", SourceEntityId = depot.Id, DestEntityId = _hq.Id },
            Now, out var andBack), Is.True, "the Earth colony has fuel");

        Assert.That(there.FuelShare, Is.GreaterThan(0));
        Assert.That(andBack.FuelShare, Is.EqualTo(2 * there.FuelShare).Within(1e-6));
        Assert.That(andBack.Hours, Is.EqualTo(2 * there.Hours).Within(1e-6));
    }

    [Test, Timeout(300000)]
    public void APartLoad_IsTaken_WhenTheDestinationHasPlenty_AndTheSameOrderFliesTheTrip()
    {
        LunaDepot(100_000_000);
        DrainTo(LunaDv * 0.5);
        var stop = Decide();
        Assert.That(stop.At.Entity, Is.EqualTo(_hq));
        Assert.That(stop.Units, Is.GreaterThan(0).And.LessThan(Free));

        var goal = new Goal(GoalType.MoveTo) { TargetEntityID = _luna.Id };
        long wanted = Free;
        AgentProcessor.AssignGoal(_ship, goal);
        Assert.That(_ship.GetDataBlob<ActionQueueDB>().ActionList.OfType<CargoTransferOrder>().Count(), Is.EqualTo(1), Describe());

        RunUntil(() => _ship.GetDataBlob<ActionQueueDB>().ActionList.OfType<SoiTransferAction>().Any()
                       || goal.Status is GoalStatus.Completed or GoalStatus.Failed, TimeSpan.FromDays(5));
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Active), Describe());
        Assert.That(_ship.GetDataBlob<GoalsDB>().ActiveGoal, Is.SameAs(goal));
        Assert.That(Free, Is.GreaterThan(0).And.LessThan(wanted), "part of a tank");
        Assert.That(_ship.GetDataBlob<ShipLogDB>().Entries.Count(e => e.Text.StartsWith("Refuelling")), Is.EqualTo(1), Describe());
    }

    [Test]
    public void ACoveredLeg_ToADepot_DoesNotStop()
    {
        LunaDepot(100_000_000);
        DrainTo(LunaDv * 1.2);
        Assert.That(MoveRefuelStop.TryDecide(_ship, _luna, Now, null, out _), Is.False);
    }

    [Test]
    public void BesideAPickup_TheCargoCounts()
    {
        var luna = LunaDepot(100_000_000);
        DrainTo(LunaDv * 0.2);
        long empty = MoveRefuelStop.UnitsForLeg(_ship, luna, 0, Now);
        long loaded = MoveRefuelStop.UnitsForLeg(_ship, luna, _ship.GetDataBlob<MassVolumeDB>().MassDry * 0.2, Now);
        Assert.That(empty, Is.GreaterThan(0));
        Assert.That(loaded, Is.GreaterThan(empty));
    }

    [Test]
    public void AMarketWeMayTradeWith_SellsUsFuel_ButNotWithoutTheMoney()
    {
        // The Earth colony changes hands: it has the Spaceport and the fuel.
        var other = FactionFactory.CreateFaction(_game, "Sellers");
        var otherInfo = other.GetDataBlob<FactionInfoDB>();
        otherInfo.Data.Unlock(_fuel.UniqueID);
        otherInfo.Grants[_faction.Id] = FactionGrants.Trade;
        Info.Grants[other.Id] = FactionGrants.Trade;
        _hq.FactionOwnerID = other.Id;
        if (!_hq.HasDataBlob<LogiBaseDB>())
            _hq.SetDataBlob(new LogiBaseDB { Capacity = 50 });
        Assert.That(MarketBook.SetListing(_hq, new MarketListing { CargoId = _fuel.UniqueID, SellQuantity = 100_000_000, Ask = 0.0001m }), Is.True);
        DrainTo(LunaDv * 0.5);

        var stop = Decide();
        Assert.That(stop.At.Entity, Is.EqualTo(_hq));
        Assert.That(stop.At.PricePerKg, Is.GreaterThan(0));
        var goal = new Goal(GoalType.MoveTo) { TargetEntityID = _luna.Id };
        Assert.That(MoveRefuelStop.TryPlan(_ship, _luna, goal, Now, out var plan), Is.True);
        Assert.That(plan.Actions.Single(), Is.InstanceOf<MarketExchangeAction>());

        MarketBook.TryGet(_hq, _fuel.UniqueID, out var listing);
        listing.Ask = 1e12m;
        Assert.That(MoveRefuelStop.TryDecide(_ship, _luna, Now, null, out _), Is.False);
    }

    [Test, Timeout(300000)]
    public void AFleetOrder_StaysOpenWhileItsShipRefuels()
    {
        DrainTo(LunaDv * 0.5);
        var fleet = FleetFactory.Create(_sol, _faction.Id, "Flotilla");
        fleet.GetDataBlob<FleetDB>().AddChild(_ship);
        fleet.GetDataBlob<FleetDB>().FlagShipID = _ship.Id;
        var order = new Goal(GoalType.MoveTo) { TargetEntityID = _luna.Id };
        AgentProcessor.AssignGoal(fleet, order);

        Goal? Share() => _ship.TryGetDataBlob<GoalsDB>(out var goals) ? goals.ActiveGoal : null;
        bool stopped = false;
        RunUntil(() =>
        {
            stopped |= Share()?.Message?.StartsWith("Refuelling") == true;
            return order.Status is GoalStatus.Completed or GoalStatus.Failed
                || _ship.GetDataBlob<ActionQueueDB>().ActionList.OfType<SoiTransferAction>().Any();
        }, TimeSpan.FromDays(5));

        Assert.That(stopped, Is.True, Describe());
        Assert.That(order.Status, Is.EqualTo(GoalStatus.Active), order.Message + " " + Describe());
        Assert.That(Share()!.ParentGoalId, Is.EqualTo(order.Id));
        Assert.That(Share()!.Status, Is.EqualTo(GoalStatus.Active), Describe());
    }
}
