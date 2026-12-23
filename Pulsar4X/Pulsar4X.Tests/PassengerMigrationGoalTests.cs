using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Energy;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Passengers and migration goal (Jon, 20 Dec 2026): migration needs no Logistics Office, higher frontier wages with open jobs
/// draw volunteers out of a comfortable colony, Trade and Haul never carry colonists, and the Passengers goal (one ship,
/// free-roaming or on a fixed route, or handed down by a fleet) boards waiting people, lands them and is paid a fare.
/// The scene is Earth HQ (8,971 people, room for 20,000, satisfaction 82) and Luna, a moon of Earth with no people,
/// room for 200 and no Logistics Office.
/// </summary>
[TestFixture]
public class PassengerMigrationGoalTests
{
    // ------------------------------------------------------------------ migration without a Logistics Office

    [Test]
    public void ANewColonyWithoutALogisticsOffice_AttractsAndReceivesColonists()
    {
        var sol = Sol.Build();
        sol.FrontierWage(2.0);
        Assert.That(sol.Luna.HasDataBlob<LogiBaseDB>() || sol.Earth.HasDataBlob<LogiBaseDB>(), Is.False, "no Logistics Office anywhere");

        MigrationBook.Refresh(sol.Manager);
        long waiting = MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id);
        Assert.That(waiting, Is.GreaterThan(0), "Luna draws colonists with no office");

        decimal before = sol.Funds();
        var goal = new Goal(GoalType.Passengers) { FixedPassengerRoute = true, SourceEntityId = sol.Earth.Id, DestEntityId = sol.Luna.Id };
        sol.AtEarth();
        long boarded = sol.RunLeg(goal, PassengerSide.Board);
        Assert.That(boarded, Is.EqualTo(Math.Min(waiting, Sol.LinerBerths)));
        Assert.That(MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id), Is.EqualTo(waiting - boarded), "boarded people leave the queue");

        sol.AtLuna();
        sol.RunLeg(goal, PassengerSide.Land);
        Assert.That(sol.Population(sol.Luna), Is.EqualTo(boarded), "Luna now has people");
        Assert.That(sol.Population(sol.Earth), Is.EqualTo(Sol.EarthPeople - boarded), "nobody is created or lost");
        Assert.That(sol.Funds() - before, Is.EqualTo(SpeciesCargo.FareCreditsPerPerson * boarded), "the carrier is paid the fare on landing");
    }

    // ------------------------------------------------------------------ frontier wages (live path)

    [Test]
    public void FrontierWages_DrawWaitingPassengersOutOfAComfortableEarth_AfterOneDay()
    {
        var sol = Sol.Build();
        sol.FrontierWage(2.0);
        Assert.That(MigrationPlanner.Crowded(sol.Earth, sol.Species.Id), Is.EqualTo(0), "Earth HQ is not overcrowded or unhappy");
        Assert.That(ColonyNeeds.Satisfaction(sol.Earth), Is.EqualTo(82));
        Assert.That(MigrationPlanner.OpenJobs(sol.Luna), Is.EqualTo(Sol.LunaJobs));

        // Raising the wage refreshes the ledger at once: the route's first batch signs up.
        if (!sol.Earth.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        var row = colonyMigrationDB.Waiting.Single();
        Assert.That(row.DestinationId, Is.EqualTo(sol.Luna.Id));
        Assert.That(row.Pushed, Is.EqualTo(0), "nobody is pushed out of Earth");
        long expected = (long)Math.Floor(Sol.EarthPeople * MigrationPlanner.VoluntaryDailyShare * 0.5);
        Assert.That(row.Voluntary, Is.EqualTo(expected), "a batch: 1 % of civilians times the 0.5 pull gain (200 % against 100 %)");
        if (!sol.Luna.TryGetDataBlob<ColonyMigrationDB>(out var lunaColonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(lunaColonyMigrationDB.Accepting, Is.EqualTo(expected));
        if (!sol.Earth.TryGetDataBlob<ColonyMigrationDB>(out var earthColonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(earthColonyMigrationDB.Status, Does.Contain("waiting to leave"));

        // One game day of the live path: the daily workforce pass refreshes the ledgers and adds the day's batch.
        sol.Day();
        Assert.That(MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id), Is.EqualTo(2 * expected));

        // The queue grows a batch a day and stops at Luna's open jobs and room.
        for (int day = 0; day < 6; day++)
            sol.Day();
        long waiting = MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id);
        Assert.That(waiting, Is.EqualTo(Math.Min(Sol.LunaJobs, Sol.LunaRoom)), "capped by the open jobs and the housing room");
        Assert.That(sol.Population(sol.Earth), Is.EqualTo(Sol.EarthPeople), "signing up moves nobody; a ship does");
    }

    [Test]
    public void WageChanges_RefreshTheLedger_WithoutAddingABatchEachTime()
    {
        var sol = Sol.Build();
        Assert.That(sol.Earth.HasDataBlob<ColonyMigrationDB>(), Is.False, "no daily pass has run yet");

        sol.FrontierWage(2.0);
        long first = MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id);
        Assert.That(first, Is.EqualTo((long)Math.Floor(Sol.EarthPeople * MigrationPlanner.VoluntaryDailyShare * 0.5)), "one batch signs up at once");

        // Dragging the wage slider back and forth adds nobody.
        for (int i = 0; i < 20; i++)
            sol.FrontierWage(i % 2 == 0 ? 2.5 : 2.0);
        Assert.That(MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id), Is.EqualTo(first));

        // Cutting the wage to Earth's drops the volunteers, and the status says why.
        sol.FrontierWage(1.0);
        Assert.That(MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id), Is.EqualTo(0));
        if (!sol.Luna.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB.Status, Does.Contain("Wages here match other colonies"));

        // The daily pass still adds its batch.
        sol.FrontierWage(2.0);
        sol.Day();
        Assert.That(MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id), Is.EqualTo(2 * first));
    }

    [Test]
    public void ASaveWithNoLedger_ShowsWaitingPassengersAsSoonAsItLoads()
    {
        var sol = Sol.Build();
        sol.FrontierWage(2.0);
        foreach (var colony in new[] { sol.Earth, sol.Luna })
            colony.RemoveDataBlob<ColonyMigrationDB>();

        var loaded = Game.Load(Game.Save(sol.Game));
        var system = loaded.Systems.Single();
        var earth = NameLookup.GetFirstEntityWithName(system, "Earth HQ");
        var luna = NameLookup.GetFirstEntityWithName(system, "Luna");

        Assert.That(earth.HasDataBlob<ColonyMigrationDB>(), Is.True, "the ledger is made on load");
        long expected = (long)Math.Floor(Sol.EarthPeople * MigrationPlanner.VoluntaryDailyShare * 0.5);
        Assert.That(MigrationBook.Waiting(earth, luna.Id, sol.Species.Id), Is.EqualTo(expected));
        if (!luna.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB.Accepting, Is.EqualTo(expected));

        // Loading the same save again does not add a second batch.
        var again = Game.Load(Game.Save(loaded));
        var earthAgain = NameLookup.GetFirstEntityWithName(again.Systems.Single(), "Earth HQ");
        Assert.That(MigrationBook.Waiting(earthAgain, luna.Id, sol.Species.Id), Is.EqualTo(expected));
    }

    [Test]
    public void LunaAtItsRealTemperature_HasRoom_AndDrawsEarthPassengers()
    {
        // The playtest scene (lunaAttemptPax.sav): Luna with 200 support of Prefab Infra, a 250 % wage and 14 open jobs.
        var sol = Sol.Build();
        sol.RealOrbits();
        if (!sol.Luna.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var moon = colonyInfoDB.PlanetEntity;
        // As saved before the fix: the moon's orbit around Earth read as its distance from the sun.
        if (!moon.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        systemBodyInfoDB.BaseTemperature = 5481;
        Assert.That(MigrationPlanner.Room(sol.Luna, sol.Species.Id), Is.LessThan(5), "thousands of degrees leave almost no room");

        MoonTemperatureFix.AfterLoad(sol.Game);
        if (!moon.TryGetDataBlob<SystemBodyInfoDB>(out var moonSystemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        Assert.That(moonSystemBodyInfoDB.BaseTemperature, Is.InRange(-10f, 10f), "Earth-distance blackbody");
        Assert.That(MigrationPlanner.Room(sol.Luna, sol.Species.Id), Is.EqualTo(Sol.LunaRoom / 2), "airless: colony cost 2");

        Workforce.SetTarget(sol.Luna, 14);
        sol.FrontierWage(2.5);
        Assert.That(MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id), Is.EqualTo(14), "capped by Luna's open jobs");
        if (!sol.Earth.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB.Status, Does.Contain("waiting to leave"));
    }

    [Test]
    public void EqualWages_WithNoPush_DoNotDrainAComfortableEarth()
    {
        var sol = Sol.Build();
        sol.FrontierWage(1.0);

        for (int day = 0; day < 5; day++)
            sol.Day();

        Assert.That(MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id), Is.EqualTo(0));
        if (!sol.Earth.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB.Waiting, Is.Empty);
        if (!sol.Earth.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB2)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB2.Status, Does.Contain("no colony offering higher wages or open jobs"));
        if (!sol.Luna.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB3)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB3.Status, Does.Contain("Wages here match other colonies"));
    }

    [Test]
    public void FrontierWages_DrawNobody_WithoutOpenJobsOrHousingRoom()
    {
        var sol = Sol.Build();
        sol.FrontierWage(2.0);
        Workforce.SetTarget(sol.Luna, 0);
        MigrationBook.Refresh(sol.Manager);
        Assert.That(MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id), Is.EqualTo(0), "no open jobs, no volunteers");
        if (!sol.Luna.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB.Status, Does.Contain("No open jobs here"));

        Workforce.SetTarget(sol.Luna, Sol.LunaJobs);
        sol.Population(sol.Luna, Sol.LunaRoom);
        MigrationBook.Refresh(sol.Manager);
        Assert.That(MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id), Is.EqualTo(0), "no housing room, no volunteers");
        if (!sol.Luna.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB2)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB2.Status, Does.Contain("No housing room here"));
    }

    // ------------------------------------------------------------------ Trade and Haul never carry colonists

    [Test]
    public void TradeAndHaul_IgnoreColonists_EvenWithListingsForThem()
    {
        var sol = Sol.Build();
        sol.Ship.SetDataBlob(new WarpAbilityDB { MaxSpeed = 1e8 });
        foreach (var colony in new[] { sol.Earth, sol.Luna })
            colony.SetDataBlob(new LogiBaseDB { Capacity = 8 });
        string people = sol.People.UniqueID;
        Assert.That(MarketBook.SetListing(sol.Earth, new MarketListing { CargoId = people, SellQuantity = 500 }), Is.True);
        Assert.That(MarketBook.SetListing(sol.Luna, new MarketListing { CargoId = people, BuyQuantity = 500, Bid = 50 }), Is.True);
        sol.AtEarth();

        Assert.That(new TradePlan().Plan(sol.Ship, new Goal(GoalType.Trade), sol.Now).Message, Is.EqualTo("no route"));
        Assert.That(new FreighterPlan().Plan(sol.Ship, new Goal(GoalType.Freighter), sol.Now).Message, Is.EqualTo("no haul"));
        var tradePair = new Goal(GoalType.Trade) { CargoId = people, SourceEntityId = sol.Earth.Id, DestEntityId = sol.Luna.Id };
        Assert.That(new TradePlan().Plan(sol.Ship, tradePair, sol.Now).Message, Is.EqualTo(PassengerPlan.NotFreight));
        var haulPair = new Goal(GoalType.Freighter) { CargoId = people, SourceEntityId = sol.Earth.Id, DestEntityId = sol.Luna.Id };
        Assert.That(new FreighterPlan().Plan(sol.Ship, haulPair, sol.Now).Message, Is.EqualTo(PassengerPlan.NotFreight));

        var fleet = sol.FleetOf(sol.Ship);
        var fleetTrade = new FleetTradePlan().Plan(fleet, new Goal(GoalType.FleetTrade) { TargetEntityID = sol.EarthBody.Id }, sol.Now);
        Assert.That(fleetTrade.Status, Is.EqualTo(GoalStatus.Failed));
        Assert.That(fleetTrade.SubGoals, Is.Empty);
        var fleetHaul = new FleetFreighterPlan().Plan(fleet, new Goal(GoalType.FleetFreighter) { TargetEntityID = sol.EarthBody.Id }, sol.Now);
        Assert.That(fleetHaul.Status, Is.EqualTo(GoalStatus.Failed));
        Assert.That(fleetHaul.SubGoals, Is.Empty);
        Assert.That(sol.Aboard(), Is.EqualTo(0), "nobody boarded");
    }

    // ------------------------------------------------------------------ the Passengers goal

    [Test]
    public void Gate_PassengersIsAShipGoal_FleetPassengersAFleetGoal()
    {
        Assert.That(CommandGate.KindOf(new PassengersCommand(1)), Is.EqualTo(OrderKind.ShipGoal));
        Assert.That(CommandGate.KindOf(new PassengersCommand(1, 2, 3)), Is.EqualTo(OrderKind.ShipGoal));
        Assert.That(CommandGate.KindOf(new FleetPassengersCommand(1)), Is.EqualTo(OrderKind.FleetGoal));

        var sol = Sol.Build();
        var translator = new CommandTranslator(sol.Game);
        var noCaptain = sol.Liner("No captain", captain: false);
        var refused = translator.Translate(sol.Faction, noCaptain, new PassengersCommand(noCaptain.Id));
        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Does.Contain("captain"));

        var cargoShip = sol.Liner("Freighter", berths: 0);
        Assert.That(translator.Translate(sol.Faction, cargoShip, new PassengersCommand(cargoShip.Id)).RejectionReason,
            Is.EqualTo(PassengerPlan.NoBerths));

        // A fleet with no Flag Bridge takes no fleet goals.
        var fleet = sol.FleetOf(sol.Liner("Fleet liner"));
        var fleetRefused = translator.Translate(sol.Faction, fleet, new FleetPassengersCommand(fleet.Id));
        Assert.That(fleetRefused.Accepted, Is.False);
        Assert.That(fleetRefused.RejectionReason, Does.Contain("Flag Bridge"));
    }

    [Test]
    public void FixedRoute_OutsideTheShipsReach_IsRefused_AndFreeRoamingStaysInsideIt()
    {
        var sol = Sol.Build();
        var mars = sol.Mars();
        sol.FrontierWage(2.0);
        Workforce.SetWageLevel(mars, 2.0);
        Workforce.SetTarget(mars, 500);
        MigrationBook.Refresh(sol.Manager);
        Assert.That(MigrationBook.Waiting(sol.Earth, mars.Id, sol.Species.Id), Is.GreaterThan(0), "Mars draws volunteers too");

        // A captain's reach is the well: Earth and Luna share it, Mars does not.
        Assert.That(LogisticsSpan.ContractReaches(sol.Ship, sol.Earth, sol.Luna), Is.True);
        Assert.That(LogisticsSpan.ContractReaches(sol.Ship, sol.Earth, mars), Is.False);

        var reply = new CommandTranslator(sol.Game).Translate(sol.Faction, sol.Ship, new PassengersCommand(sol.Ship.Id, sol.Earth.Id, mars.Id));
        Assert.That(reply.Accepted, Is.False);
        Assert.That(reply.RejectionReason, Does.Contain("reach"));

        Assert.That(PassengerPlan.TryChoose(sol.Ship, sol.Ship, new Goal(GoalType.Passengers), new(), out var run), Is.True);
        Assert.That(run.Destination.Id, Is.EqualTo(sol.Luna.Id), "free-roaming picks only routes inside the bridge reach");
    }

    [Test]
    public void Scoring_HasNoTradeCutoff_SoAMultiDayEarthToLunaRunStillScores()
    {
        var sol = Sol.Build();
        sol.FrontierWage(2.0);
        // About 48 hours to Luna at this warp speed.
        double meters = MarketRun.DistanceMeters(sol.Earth, sol.Luna);
        sol.Ship.SetDataBlob(new WarpAbilityDB { MaxSpeed = meters / (48 * 3600.0) });
        MigrationBook.Refresh(sol.Manager);

        Assert.That(TradePlan.TryHours(sol.Ship, sol.Earth, sol.Luna, out var hours), Is.True);
        Assert.That(hours, Is.EqualTo(48).Within(0.5));
        Assert.That((double)SpeciesCargo.FareCreditsPerPerson - hours, Is.LessThan(0), "Trade's bid-less-hours score would refuse this run");

        Assert.That(PassengerPlan.TryChoose(sol.Ship, sol.Ship, new Goal(GoalType.Passengers), new(), out var run), Is.True);
        Assert.That(run.Origin.Id, Is.EqualTo(sol.Earth.Id));
        Assert.That(run.Destination.Id, Is.EqualTo(sol.Luna.Id));
        Assert.That(run.People, Is.GreaterThan(0));

        sol.AtEarth();
        var plan = new PassengerPlan().Plan(sol.Ship, new Goal(GoalType.Passengers), sol.Now);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        Assert.That(plan.Actions.OfType<PassengerExchangeAction>().Single().Side, Is.EqualTo(PassengerSide.Board));
        Assert.That(plan.Route, Is.Not.Null, "a free-roaming ship commits the route it picked");
        Assert.That(plan.Route!.DestEntityId, Is.EqualTo(sol.Luna.Id));
    }

    [Test]
    public void FreeRoaming_PicksUpDeliversAndEarnsFares_ThenWaitsWhenNobodyIsLeft()
    {
        var sol = Sol.Build();
        sol.FrontierWage(2.0);
        MigrationBook.Refresh(sol.Manager);
        long waiting = MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id);
        decimal before = sol.Funds();

        var goal = new Goal(GoalType.Passengers);
        sol.AtEarth();
        long boarded = sol.RunLeg(goal, PassengerSide.Board);
        Assert.That(boarded, Is.EqualTo(Math.Min(waiting, Sol.LinerBerths)));
        sol.AtLuna();
        sol.RunLeg(goal, PassengerSide.Land);
        Assert.That(sol.Population(sol.Luna), Is.EqualTo(boarded));
        Assert.That(sol.Funds() - before, Is.EqualTo(SpeciesCargo.FareCreditsPerPerson * boarded));

        // Everyone who signed up is moved; the next wake holds and looks again rather than failing.
        if (!sol.Earth.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        colonyMigrationDB.Waiting.Clear();
        var idle = new PassengerPlan().Plan(sol.Ship, goal, sol.Now);
        Assert.That(idle.Status, Is.EqualTo(GoalStatus.Active));
        Assert.That(idle.Message, Is.EqualTo(PassengerPlan.NobodyWaiting));
        Assert.That(idle.Actions.Single(), Is.InstanceOf<WaitOrder>());
    }

    [Test]
    public void FixedRoute_IsAStandingShuttle_ThatWaitsAtTheOrigin_AndResumesWhenPeopleSignUp()
    {
        var sol = Sol.Build();
        sol.FrontierWage(1.0);
        MigrationBook.Refresh(sol.Manager);
        var goal = new Goal(GoalType.Passengers) { FixedPassengerRoute = true, SourceEntityId = sol.Earth.Id, DestEntityId = sol.Luna.Id };

        sol.AtEarth();
        var wait = new PassengerPlan().Plan(sol.Ship, goal, sol.Now);
        Assert.That(wait.Status, Is.EqualTo(GoalStatus.Active), "nobody waiting is not a failure");
        Assert.That(wait.Message, Is.EqualTo(PassengerPlan.NobodyWaiting));
        Assert.That(wait.Actions.Single(), Is.InstanceOf<WaitOrder>());

        sol.FrontierWage(2.0);
        MigrationBook.Refresh(sol.Manager);
        var board = new PassengerPlan().Plan(sol.Ship, goal, sol.Now);
        Assert.That(board.Actions.OfType<PassengerExchangeAction>().Single().Side, Is.EqualTo(PassengerSide.Board));
    }

    [Test]
    public void FleetPassengers_HandsARunToACaptainedLiner_WhichDeliversItsShareAndIsDone()
    {
        var sol = Sol.Build();
        sol.FrontierWage(2.0);
        MigrationBook.Refresh(sol.Manager);
        long waiting = MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id);

        var uncaptained = sol.Liner("Drifter", captain: false);
        var noHandDown = new FleetPassengerPlan().Plan(sol.FleetOf(uncaptained), new Goal(GoalType.FleetPassengers), sol.Now);
        Assert.That(noHandDown.Status, Is.EqualTo(GoalStatus.Failed), "an empty chair takes no hand-down without a Flag Bridge");

        var fleet = sol.FleetOf(sol.Ship);
        var parent = new Goal(GoalType.FleetPassengers);
        var plan = new FleetPassengerPlan().Plan(fleet, parent, sol.Now);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        var (ship, child) = plan.SubGoals.Single();
        Assert.That(ship.Id, Is.EqualTo(sol.Ship.Id));
        Assert.That(child.Type, Is.EqualTo(GoalType.Passengers), "FleetPassengers hands down Passengers");
        Assert.That(child.ParentGoalId, Is.EqualTo(parent.Id));
        Assert.That(child.SourceEntityId, Is.EqualTo(sol.Earth.Id));
        Assert.That(child.DestEntityId, Is.EqualTo(sol.Luna.Id));
        Assert.That(child.UnitShare, Is.EqualTo(Math.Min(waiting, Sol.LinerBerths)));

        sol.AtEarth();
        long boarded = sol.RunLeg(child, PassengerSide.Board);
        sol.AtLuna();
        sol.RunLeg(child, PassengerSide.Land);
        Assert.That(sol.Population(sol.Luna), Is.EqualTo(boarded));
        var done = new PassengerPlan().Plan(sol.Ship, child, sol.Now);
        Assert.That(done.Status, Is.EqualTo(GoalStatus.Completed), "one share, then done; the fleet hands the next");
    }

    [Test]
    public void ACivilianLiner_TakesThePassengersGoalOnItsOwn_ACargoShipDoesNot()
    {
        var sol = Sol.Build();
        sol.Ship.SetDataBlob(new WarpAbilityDB { MaxSpeed = 1e6 });
        var linerGoals = new GoalsDB();
        GoalWeighting.Recalculate(linerGoals, sol.Ship, null);
        Assert.That(GoalWeighting.PickAutonomousTask(linerGoals)!.Type, Is.EqualTo(GoalType.Passengers),
            "a liner earns its living on fares");
        Assert.That(linerGoals.EffectiveGoals[GoalType.Trade].Weight, Is.LessThan(0), "Passenger Quarters alone carry no goods");

        var freighter = sol.Liner("Freighter", berths: 0);
        freighter.SetDataBlob(new WarpAbilityDB { MaxSpeed = 1e6 });
        var cargoGoals = new GoalsDB();
        GoalWeighting.Recalculate(cargoGoals, freighter, null);
        Assert.That(cargoGoals.EffectiveGoals[GoalType.Passengers].Weight, Is.LessThan(0), "no berths, no Passengers");
        Assert.That(GoalWeighting.PickAutonomousTask(cargoGoals)!.Type, Is.Not.EqualTo(GoalType.Passengers));
    }


    // ------------------------------------------------------------------ no 30-minute pause after instant boarding

    [Test]
    public void FixedShuttle_BoardsAtEarth_AndQueuesTheMoveToLuna_WithoutA30MinutePause()
    {
        var sol = Sol.Build();
        sol.FrontierWage(2.0);
        MigrationBook.Refresh(sol.Manager);
        sol.AtEarth();
        sol.MakeFlyable();
        var start = sol.Now;

        var goal = new Goal(GoalType.Passengers) { FixedPassengerRoute = true, SourceEntityId = sol.Earth.Id, DestEntityId = sol.Luna.Id };
        AgentProcessor.AssignGoal(sol.Ship, goal);

        AssertBoardedThenMoving(sol, goal, start);
    }

    [Test]
    public void FreeRoaming_BoardsAtEarth_AndQueuesTheMoveToLuna_WithoutA30MinutePause()
    {
        var sol = Sol.Build();
        sol.FrontierWage(2.0);
        MigrationBook.Refresh(sol.Manager);
        sol.AtEarth();
        sol.MakeFlyable();
        var start = sol.Now;

        var goal = new Goal(GoalType.Passengers);
        AgentProcessor.AssignGoal(sol.Ship, goal);

        AssertBoardedThenMoving(sol, goal, start);
    }

    [Test]
    public void FleetHandDown_BoardsAtEarth_AndQueuesTheMoveToLuna_WithoutA30MinutePause()
    {
        var sol = Sol.Build();
        sol.FrontierWage(2.0);
        MigrationBook.Refresh(sol.Manager);
        sol.AtEarth();
        sol.MakeFlyable();
        var fleet = sol.FleetOf(sol.Ship);
        var start = sol.Now;

        var parent = new Goal(GoalType.FleetPassengers);
        AgentProcessor.AssignGoal(fleet, parent);
        if (!sol.Ship.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var child = goalsDB.ActiveGoal;
        if (child == null || child.ParentGoalId != parent.Id || child.Status == GoalStatus.Planning)
        {
            // The hand-down pays the fleet's relay delay (about a second): run the ship's agent once it is handed.
            AgentProcessor.RunAgentNow(sol.Ship, start + TimeSpan.FromSeconds(2));
            if (!sol.Ship.TryGetDataBlob<GoalsDB>(out var shipGoalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
            child = shipGoalsDB.ActiveGoal;
        }
        Assert.That(child, Is.Not.Null, "the fleet handed the run down");
        Assert.That(child!.ParentGoalId, Is.EqualTo(parent.Id));

        AssertBoardedThenMoving(sol, child, start);
    }

    [Test]
    public void FixedShuttle_LandsAtLuna_AndPlansItsNextStep_WithoutA30MinutePause()
    {
        var sol = Sol.Build();
        sol.FrontierWage(2.0);
        MigrationBook.Refresh(sol.Manager);
        var goal = new Goal(GoalType.Passengers) { FixedPassengerRoute = true, SourceEntityId = sol.Earth.Id, DestEntityId = sol.Luna.Id };
        sol.AtEarth();
        sol.RunLeg(goal, PassengerSide.Board);
        Assert.That(sol.Aboard(), Is.GreaterThan(0));

        sol.AtLuna();
        sol.MakeFlyable();
        goal.Status = GoalStatus.Planning;
        var start = sol.Now;
        AgentProcessor.AssignGoal(sol.Ship, goal);

        Assert.That(sol.Now - start, Is.LessThan(TimeSpan.FromMinutes(1)), "no game time passed");
        Assert.That(sol.Aboard(), Is.EqualTo(0), "landed at Luna");
        if (!sol.Ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var queue = actionQueueDB.ActionList;
        Assert.That(queue.Any(a => a is PassengerExchangeAction && a.Status == ActionStatus.Succeeded), Is.False,
            "the finished landing is checked off straight away, not left sitting for 30 minutes");
        Assert.That(queue.Any(a => a.Status is ActionStatus.Queued or ActionStatus.Running && a is not PassengerExchangeAction), Is.True,
            "the shuttle plans its next step (back toward Earth, or waiting) straight away: " + goal.Status + " " + goal.Message);
    }

    [Test]
    public void InstantActionsThatKeepFinishing_DoNotLoopTheAgentForever()
    {
        var sol = Sol.Build();
        sol.MakeFlyable();
        sol.FrontierWage(2.0);
        MigrationBook.Refresh(sol.Manager);
        // Same colony at both ends: every board and land is instant and in range, so each pass wakes the agent again.
        var goal = new Goal(GoalType.Passengers) { FixedPassengerRoute = true, SourceEntityId = sol.Earth.Id, DestEntityId = sol.Earth.Id };
        sol.AtEarth();
        if (!sol.Earth.TryGetDataBlob<ColonyMigrationDB>(out var ledger)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        ledger.Waiting.Clear();
        ledger.Waiting.Add(new PassengerQueue { DestinationId = sol.Earth.Id, SpeciesId = sol.Species.Id, Voluntary = 1_000_000 });

        var sw = System.Diagnostics.Stopwatch.StartNew();
        AgentProcessor.AssignGoal(sol.Ship, goal);
        sw.Stop();
        Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(30)), "returns instead of spinning");
        Assert.That(sol.Ship.IsValid, Is.True);
    }

    static void AssertBoardedThenMoving(Sol sol, Goal goal, DateTime start)
    {
        if (!sol.Ship.TryGetDataBlob<ActionQueueDB>(out var shipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var queue = shipActionQueueDB.ActionList;
        Assert.That(sol.Now - start, Is.LessThan(TimeSpan.FromMinutes(1)), "no game time passed");
        Assert.That(sol.Aboard(), Is.GreaterThan(0), "boarded at Earth");
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Active), goal.Message);
        Assert.That(queue.Any(a => a is PassengerExchangeAction && a.Status == ActionStatus.Succeeded), Is.False,
            "the finished boarding is checked off straight away, not left sitting for 30 minutes");
        Assert.That(queue.Any(a => a.Status is ActionStatus.Queued or ActionStatus.Running && a is not PassengerExchangeAction), Is.True,
            "a move toward Luna is queued straight away");
    }


    // ------------------------------------------------------------------ slots reserved on order or pickup, not by waiting queues

    /// <summary>A big colony of another faction on Earth, with mutual trade, created after Earth HQ so it has a higher id.</summary>
    static Entity NpcEarthColony(Sol sol, long people = 6000)
    {
        var npc = FactionFactory.CreateFaction(sol.Game, "Rivals");
        if (!npc.TryGetDataBlob<FactionInfoDB>(out var npcInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!sol.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.Stances[npc.Id] = FactionStance.Friendly;
        npcInfo.Stances[sol.Faction.Id] = FactionStance.Friendly;
        FactionStanceRules.SetGrant(info, npc.Id, FactionGrants.Trade, true);
        FactionStanceRules.SetGrant(npcInfo, sol.Faction.Id, FactionGrants.Trade, true);
        npcInfo.Species.Add(sol.Species);
        SpeciesCargo.Register(npcInfo.Data, npcInfo.Species);

        var colonyInfo = new ColonyInfoDB { PlanetEntity = sol.EarthBody };
        colonyInfo.Population[sol.Species.Id] = people;
        var colony = Entity.Create(npc.Id);
        if (!sol.EarthBody.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        sol.System.AddEntity(colony, new List<BaseDataBlob>
        {
            new NameDB("Rival Earth"),
            colonyInfo,
            new ColonyLifeSupportDB { MaxPopulation = 20000 },
            new CargoStorageDB("general-storage", 1000),
            new ComponentInstancesDB(),
            new PositionDB(positionDB.AbsolutePosition, sol.Star),
            MassVolumeDB.NewFromMassAndRadius_m(5.972e24, 6.371e6),
            new ActionQueueDB(),
            new GoalsDB(),
        });
        var design = new ComponentDesign
        {
            UniqueID = "test-infrastructure-20000-npc",
            Name = "Infrastructure",
            CargoTypeID = "general-storage",
            VolumePerUnit = 1,
            MassPerUnit = 1,
            Density = 1,
        };
        design.AttributesByType[typeof(PopulationSupportAtbDB)] = new PopulationSupportAtbDB(20000);
        colony.AddComponent(design);
        Workforce.Ensure(colony);
        ColonyNeeds.Ensure(colony);
        if (!colony.TryGetDataBlob<ColonyNeedsDB>(out var colonyNeedsDB)) throw new KeyNotFoundException(nameof(ColonyNeedsDB));
        colonyNeedsDB.Satisfaction = 82;
        Assert.That(colony.Id, Is.GreaterThan(sol.Earth.Id), "the NPC colony comes after the player Earth colony in id order");
        return colony;
    }

    [Test]
    public void WaitingQueues_DoNotLockOtherOriginsOut_SoAnNpcColonyAlsoHasPassengersForLuna()
    {
        var sol = Sol.Build();
        var npc = NpcEarthColony(sol);
        sol.FrontierWage(2.0);
        long places = Math.Min(MigrationPlanner.OpenJobs(sol.Luna), MigrationPlanner.Room(sol.Luna, sol.Species.Id));
        Assert.That(places, Is.EqualTo(Sol.LunaJobs));

        MigrationBook.Refresh(sol.Manager);
        for (int day = 0; day < 8; day++)
            sol.Day();

        long earth = MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id);
        long rival = MigrationBook.Waiting(npc, sol.Luna.Id, sol.Species.Id);
        Assert.That(earth, Is.EqualTo(places), "the lower-id Earth colony queues up to Luna's places");
        Assert.That(rival, Is.GreaterThan(0), "the higher-id NPC colony also has passengers waiting for Luna");
        Assert.That(rival, Is.EqualTo(places), "each origin may queue up to Luna's places while nobody is committed");
        if (!sol.Luna.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB.Accepting, Is.EqualTo(places), "Luna still only takes its own places");
    }

    [Test]
    public void AnOrderUnderWay_BooksLunasPlaces_AndBoardingNeverOverfillsLuna()
    {
        var sol = Sol.Build();
        var npc = NpcEarthColony(sol);
        sol.FrontierWage(2.0);
        MigrationBook.Refresh(sol.Manager);
        for (int day = 0; day < 8; day++)
            sol.Day();
        long places = Math.Min(MigrationPlanner.OpenJobs(sol.Luna), MigrationPlanner.Room(sol.Luna, sol.Species.Id));
        Assert.That(MigrationBook.Waiting(npc, sol.Luna.Id, sol.Species.Id), Is.EqualTo(places));

        // A second liner is ordered to carry a fleet share of 120 from Earth to Luna and is on its way to board.
        var second = sol.Liner("Second liner", berths: 120);
        var booked = new Goal(GoalType.Passengers)
        {
            ParentGoalId = "fleet",
            FixedPassengerRoute = true,
            SourceEntityId = sol.Earth.Id,
            DestEntityId = sol.Luna.Id,
            CargoId = sol.Species.Id.ToString(),
            UnitShare = 120,
            Status = GoalStatus.Active,
        };
        second.SetDataBlob(new GoalsDB { ActiveGoal = booked });
        MigrationBook.Refresh(sol.Manager, accrueVoluntary: false, signUp: false);
        Assert.That(MigrationBook.Waiting(npc, sol.Luna.Id, sol.Species.Id), Is.EqualTo(places - 120), "the order books 120 of Luna's places for the other origins");
        Assert.That(MigrationBook.Waiting(sol.Earth, sol.Luna.Id, sol.Species.Id), Is.EqualTo(places), "the people the ordered ship collects still wait at its origin");
        Assert.That(MigrationPlanner.PlacesLeft(sol.Luna, sol.Species.Id), Is.EqualTo(places - 120));

        // The first liner boards at Earth: it may take only the places the other order left.
        var goal = new Goal(GoalType.Passengers) { FixedPassengerRoute = true, SourceEntityId = sol.Earth.Id, DestEntityId = sol.Luna.Id };
        sol.AtEarth();
        long boarded = sol.RunLeg(goal, PassengerSide.Board);
        Assert.That(boarded, Is.EqualTo(places - 120), "boards only what Luna can still accept beside the booked order");

        // Picked up: the people aboard are committed to Luna, so nothing is left for the NPC colony.
        sol.Ship.SetDataBlob(new GoalsDB { ActiveGoal = goal });
        goal.Status = GoalStatus.Active;
        MigrationBook.Refresh(sol.Manager, accrueVoluntary: false, signUp: false);
        Assert.That(MigrationBook.Waiting(npc, sol.Luna.Id, sol.Species.Id), Is.EqualTo(0), "Luna's places are all committed");
        Assert.That(MigrationPlanner.PlacesLeft(sol.Luna, sol.Species.Id), Is.EqualTo(0));

        // Even if the NPC queue were stale, a ship boarding there cannot overfill Luna.
        if (!npc.TryGetDataBlob<ColonyMigrationDB>(out var npcColonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        npcColonyMigrationDB.Waiting.Add(new PassengerQueue { DestinationId = sol.Luna.Id, SpeciesId = sol.Species.Id, Voluntary = 100 });
        var third = sol.Liner("Third liner");
        if (!third.TryGetDataBlob<PositionDB>(out var thirdPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!npc.TryGetDataBlob<PositionDB>(out var npcPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        thirdPositionDB.RelativePosition = npcPositionDB.AbsolutePosition;
        foreach (var holder in new[] { npc, third })
        {
            if (!holder.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            cargoStorageDB.TransferRate = 1_000_000;
            if (!holder.TryGetDataBlob<CargoStorageDB>(out var holderCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            holderCargoStorageDB.TransferRangeDv_mps = 1e12;
        }
        var board = PassengerExchangeAction.Create(third, npc.Id, sol.Luna.Id, sol.Species.Id, PassengerSide.Board, 100);
        Assert.That(board.IsValidCommand(sol.Game), Is.True);
        board.Execute(sol.Now);
        if (!third.TryGetDataBlob<CargoStorageDB>(out var thirdCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(thirdCargoStorageDB.GetUnitsStored(sol.People, false), Is.EqualTo(0), "nobody boards for a destination whose places are taken");
        Assert.That(board.Details, Does.Contain("already taken"));
    }

    // ------------------------------------------------------------------ same-body routes are not space shuttle routes

    /// <summary>Put <paramref name="people"/> waiting at <paramref name="origin"/> for <paramref name="dest"/>, straight into the ledger.</summary>
    static void Queue(Entity origin, Entity dest, Entity species, long people)
    {
        if (!origin.TryGetDataBlob<ColonyMigrationDB>(out var ledger))
            origin.SetDataBlob(ledger = new ColonyMigrationDB());
        ledger.Waiting.RemoveAll(row => row.DestinationId == dest.Id);
        ledger.Waiting.Add(new PassengerQueue { DestinationId = dest.Id, SpeciesId = species.Id, Voluntary = people });
    }

    [Test]
    public void SameBodyColonies_AreNotASpaceShuttleRoute_ButEarthToLunaStillIs()
    {
        var sol = Sol.Build();
        var npc = NpcEarthColony(sol);
        Assert.That(SameBody.Is(sol.Earth, npc), Is.True, "Earth HQ and the rival colony share Earth");
        Assert.That(SameBody.Is(sol.Earth, sol.Luna), Is.False, "Luna is a moon, a different body");

        // Only same-body migrants wait: no ship takes them, free-roaming or on the fixed route.
        Queue(sol.Earth, npc, sol.Species, 500);
        Queue(npc, sol.Earth, sol.Species, 500);
        Assert.That(PassengerPlan.TryChoose(sol.Ship, sol.Ship, new Goal(GoalType.Passengers), new(), out _), Is.False,
            "free-roaming skips Earth-to-Earth migrants");
        var fixedSame = new Goal(GoalType.Passengers) { FixedPassengerRoute = true, SourceEntityId = sol.Earth.Id, DestEntityId = npc.Id };
        Assert.That(PassengerPlan.TryChoose(sol.Ship, sol.Ship, fixedSame, new(), out _), Is.False,
            "a fixed Earth-to-Earth shuttle finds no run");

        sol.AtEarth();
        var free = new PassengerPlan().Plan(sol.Ship, new Goal(GoalType.Passengers), sol.Now);
        Assert.That(free.Message, Is.EqualTo(PassengerPlan.NobodyWaiting));
        Assert.That(free.Actions.Single(), Is.InstanceOf<WaitOrder>());
        var standing = new PassengerPlan().Plan(sol.Ship, fixedSame, sol.Now);
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Failed));
        Assert.That(standing.Message, Is.EqualTo(PassengerPlan.SameBodyRoute));

        // Earth to Luna still works beside the same-body queues.
        Queue(sol.Earth, sol.Luna, sol.Species, 120);
        Assert.That(PassengerPlan.TryChoose(sol.Ship, sol.Ship, new Goal(GoalType.Passengers), new(), out var run), Is.True);
        Assert.That(run.Origin.Id, Is.EqualTo(sol.Earth.Id));
        Assert.That(run.Destination.Id, Is.EqualTo(sol.Luna.Id), "the off-world route is picked, not the same-body one");
        var plan = new PassengerPlan().Plan(sol.Ship, new Goal(GoalType.Passengers), sol.Now);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        Assert.That(plan.Actions.OfType<PassengerExchangeAction>().Single().Side, Is.EqualTo(PassengerSide.Board));
        Assert.That(plan.Route!.DestEntityId, Is.EqualTo(sol.Luna.Id));

        var luna = new Goal(GoalType.Passengers) { FixedPassengerRoute = true, SourceEntityId = sol.Earth.Id, DestEntityId = sol.Luna.Id };
        var shuttle = new PassengerPlan().Plan(sol.Ship, luna, sol.Now);
        Assert.That(shuttle.Actions.OfType<PassengerExchangeAction>().Single().Side, Is.EqualTo(PassengerSide.Board), "a fixed Earth to Luna shuttle still boards");
    }

    [Test]
    public void FleetPassengers_HandsDownNoSameBodyRun_ButStillHandsDownEarthToLuna()
    {
        var sol = Sol.Build();
        var npc = NpcEarthColony(sol);
        var fleet = sol.FleetOf(sol.Ship);
        Queue(sol.Earth, npc, sol.Species, 500);
        Queue(npc, sol.Earth, sol.Species, 500);

        var onlySame = new FleetPassengerPlan().Plan(fleet, new Goal(GoalType.FleetPassengers), sol.Now);
        Assert.That(onlySame.SubGoals, Is.Empty, "the fleet hands no ship an Earth-to-Earth run");
        Assert.That(onlySame.Message, Is.EqualTo(PassengerPlan.NobodyWaiting));

        Queue(sol.Earth, sol.Luna, sol.Species, 120);
        var plan = new FleetPassengerPlan().Plan(fleet, new Goal(GoalType.FleetPassengers), sol.Now);
        var (_, child) = plan.SubGoals.Single();
        Assert.That(child.SourceEntityId, Is.EqualTo(sol.Earth.Id));
        Assert.That(child.DestEntityId, Is.EqualTo(sol.Luna.Id), "the fleet still hands down Earth to Luna");

        // A share already handed down for a same-body route closes instead of boarding.
        var stale = new Goal(GoalType.Passengers)
        {
            ParentGoalId = "fleet", SourceEntityId = sol.Earth.Id, DestEntityId = npc.Id, CargoId = sol.Species.Id.ToString(), UnitShare = 100,
        };
        sol.AtEarth();
        var closed = new PassengerPlan().Plan(sol.Ship, stale, sol.Now);
        Assert.That(closed.Status, Is.EqualTo(GoalStatus.Completed));
        Assert.That(closed.Message, Is.EqualTo(PassengerPlan.SameBodyRoute));
    }

    [Test]
    public void SameBodyFixedShuttleOrder_IsRefused()
    {
        var sol = Sol.Build();
        var npc = NpcEarthColony(sol);
        var translator = new CommandTranslator(sol.Game);

        var ship = translator.Translate(sol.Faction, sol.Ship, new PassengersCommand(sol.Ship.Id, sol.Earth.Id, npc.Id));
        Assert.That(ship.Accepted, Is.False);
        Assert.That(ship.RejectionReason, Is.EqualTo(PassengerPlan.SameBodyRoute));

        // A fleet order goes through the same PassengerRoute check.
        // A ship that can fly, with people waiting at Earth for Luna.
        sol.MakeFlyable();
        sol.FrontierWage(2.0);
        MigrationBook.Refresh(sol.Manager);
        sol.AtEarth();
        Assert.That(translator.Translate(sol.Faction, sol.Ship, new PassengersCommand(sol.Ship.Id, sol.Earth.Id, sol.Luna.Id)).Accepted, Is.True,
            "Earth to Luna is still a valid shuttle");
    }

    // ------------------------------------------------------------------ scene

    sealed class Sol
    {
        public const long EarthPeople = 8971;
        public const long EarthRoom = 20000;
        public const long LunaRoom = 200;
        public const long LunaJobs = 150;
        public const int LinerBerths = 100;

        public Game Game = null!;
        public StarSystem System = null!;
        public EntityManager Manager => System;
        public Entity Faction = null!;
        public Entity Species = null!;
        public Entity Star = null!;
        public Entity EarthBody = null!;
        public Entity Earth = null!;
        public Entity Luna = null!;
        public Entity Ship = null!;
        public SpeciesCargo People = null!;
        public DateTime Now => Ship.StarSysDateTime;

        public static Sol Build()
        {
            var modLoader = new ModLoader();
            var store = new ModDataStore();
            modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
            modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
            var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
            game.Settings.EnforceSingleThread = true;
            var faction = FactionFactory.CreateFaction(game, "Settlers");
            // The local player pays wages, so the wage level is part of the migration pull.
            game.LocalHumanFactionId = faction.Id;

            var system = new StarSystem();
            system.Initialize(game, "Sol", -1);
            system.SetActivityStateInternal(SystemActivityState.Stasis);
            var star = Entity.Create();
            system.AddEntity(star, new List<BaseDataBlob>
            {
                new NameDB("Sun"), new StarInfoDB(), new PositionDB(Vector3.Zero), MassVolumeDB.NewFromMassAndRadius_m(1.989e30, 6.96342e8),
            });
            var species = Entity.Create(faction.Id);
            system.AddEntity(species, new List<BaseDataBlob> { new NameDB("Humans"), Habitable() });
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            info.Species.Add(species);
            SpeciesCargo.Register(info.Data, info.Species);

            var sol = new Sol { Game = game, System = system, Faction = faction, Species = species, Star = star };
            sol.People = (SpeciesCargo)info.Data.CargoGoods.GetAny(species.Id.ToString())!;
            sol.EarthBody = sol.Body("Earth", new Vector3(1.496e11, 0, 0), star);
            sol.Earth = sol.Colony("Earth HQ", sol.EarthBody, EarthPeople, EarthRoom);
            if (!sol.Earth.TryGetDataBlob<ColonyNeedsDB>(out var earthColonyNeedsDB)) throw new KeyNotFoundException(nameof(ColonyNeedsDB));
            earthColonyNeedsDB.Satisfaction = 82;
            var moon = sol.Body("Moon", new Vector3(3.844e8, 0, 0), sol.EarthBody);
            sol.Luna = sol.Colony("Luna", moon, 0, LunaRoom);
            Assert.That(MarketRun.DistanceMeters(sol.Earth, sol.Luna), Is.EqualTo(3.844e8).Within(1), "Luna is a moon of Earth");
            Workforce.SetTarget(sol.Luna, LunaJobs);
            sol.Ship = sol.Liner("Liner");
            return sol;
        }

        /// <summary>Earth on a 1 AU orbit round the sun and Luna on its real orbit round Earth, so colony cost reads their temperature.</summary>
        public void RealOrbits()
        {
            var now = Game.TimePulse.GameGlobalDateTime;
            if (!Star.TryGetDataBlob<StarInfoDB>(out var starInfoDB)) throw new KeyNotFoundException(nameof(StarInfoDB));
            starInfoDB.Temperature = 5505; // the Sun's surface, in C
            Star.SetDataBlob(new OrbitDB());
            EarthBody.SetDataBlob(OrbitDB.FromMajorPlanetFormat(Star, 1.989e30, 5.972e24, 1.0, 0.0167, 0, 0, 0, 0, now));
            if (!Luna.TryGetDataBlob<ColonyInfoDB>(out var lunaColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var moon = lunaColonyInfoDB.PlanetEntity;
            moon.SetDataBlob(OrbitDB.FromMajorPlanetFormat(EarthBody, 5.972e24, 7.35e22, 384399e3 / UniversalConstants.Units.MetersPerAu, 0.0549, 0, 0, 0, 0, now));
        }

        /// <summary>Mars, a planet of its own: outside a captain's well reach from Earth.</summary>
        public Entity Mars() => Colony("Mars", Body("Mars", new Vector3(2.28e11, 0, 0), Star), 0, 1000);

        public void FrontierWage(double level) => Workforce.SetWageLevel(Luna, level);

        /// <summary>One game day of the live path: the daily workforce pass, which refreshes the migration ledgers.</summary>
        public void Day() => new WorkforceProcessor().ProcessManager(System, 86400);

        public decimal Funds() => (Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Money.GetCurrentFunds();

        public long Population(Entity colony)
            => (colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB) ? colonyColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).Population.TryGetValue(Species.Id, out var people) ? people : 0;

        public void Population(Entity colony, long people) => (colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).Population[Species.Id] = people;

        public long Aboard() => (Ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB) ? shipCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(People, false);


        /// <summary>Give the liner a warp drive, so it can fly the move to Luna.</summary>
        public void MakeFlyable()
        {
            if (!Ship.HasDataBlob<WarpAbilityDB>())
                Ship.SetDataBlob(new WarpAbilityDB { MaxSpeed = 1e6 });
            if (!Ship.TryGetDataBlob<WarpAbilityDB>(out var warpAbilityDB)) throw new KeyNotFoundException(nameof(WarpAbilityDB));
            warpAbilityDB.EnergyType = "electricity";
            if (!Ship.HasDataBlob<EnergyGenAbilityDB>())
                Ship.SetDataBlob(new EnergyGenAbilityDB(Game.TimePulse.GameGlobalDateTime)
                {
                    EnergyType = new TestEnergy(),
                    EnergyStored = { ["electricity"] = 1e12 },
                    EnergyStoreMax = { ["electricity"] = 1e12 },
                });
            RealOrbits();
            // Ordinary transfer range, so Luna is not in reach from Earth orbit the way the scene's huge test range makes it.
            foreach (var holder in new Entity[] { Ship, Earth, Luna })
            {
                if (!holder.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                cargoStorageDB.TransferRangeDv_mps = 0;
            }
        }

        public void AtEarth() => Place(Earth);
        public void AtLuna() => Place(Luna);

        void Place(Entity colony)
        {
            if (!Ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!colony.TryGetDataBlob<PositionDB>(out var colonyPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            shipPositionDB.RelativePosition = colonyPositionDB.AbsolutePosition;
            foreach (var holder in new[] { colony, Ship })
            {
                if (!holder.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                hold.TransferRate = 1_000_000;
                hold.TransferRangeDv_mps = 1e12;
            }
        }

        /// <summary>Plan the goal where the ship is, expect one board or land, run it. Returns the people moved.</summary>
        public long RunLeg(Goal goal, PassengerSide side)
        {
            var plan = new PassengerPlan().Plan(Ship, goal, Now);
            Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
            if (!string.IsNullOrEmpty(plan.Message))
                goal.Message = plan.Message;
            if (plan.Route != null)
            {
                goal.CargoId = plan.Route.CargoId;
                goal.SourceEntityId = plan.Route.SourceEntityId;
                goal.DestEntityId = plan.Route.DestEntityId;
            }
            var action = plan.Actions.OfType<PassengerExchangeAction>().Single();
            Assert.That(action.Side, Is.EqualTo(side));
            long before = Aboard();
            Assert.That(action.IsValidCommand(Game), Is.True);
            action.Execute(Now);
            Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.Details);
            return Math.Abs(Aboard() - before);
        }

        public Entity Liner(string name, bool captain = true, int berths = LinerBerths)
        {
            var ship = Entity.Create(Faction.Id);
            var hold = berths > 0
                ? new CargoStorageDB(SpeciesCargo.CargoType, berths * SpeciesCargo.VolumePerPerson)
                : new CargoStorageDB("general-storage", 1000);
            System.AddEntity(ship, new List<BaseDataBlob>
            {
                new NameDB(name),
                new ShipInfoDB(),
                hold,
                new PositionDB(new Vector3(5e11, 0, 0), Star),
                new ActionQueueDB(),
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
            });
            if (captain)
            {
                if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                shipInfoDB.CommanderID = 1;
            }
            return ship;
        }

        public Entity FleetOf(Entity ship)
        {
            var fleet = Entity.Create(Faction.Id);
            if (!ship.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            System.AddEntity(fleet, new List<BaseDataBlob> { new NameDB("Fleet of " + nameDB.DefaultName), new FleetDB() });
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.AddChild(ship);
            if (!ship.HasDataBlob<WarpAbilityDB>() && !ship.HasDataBlob<NewtonThrustAbilityDB>())
                ship.SetDataBlob(new WarpAbilityDB { MaxSpeed = 1e6 });
            return fleet;
        }

        Entity Body(string name, Vector3 at, Entity parent)
        {
            var body = Entity.Create();
            System.AddEntity(body, new List<BaseDataBlob>
            {
                new NameDB(name),
                Habitable(),
                // No orbit blob: a missing orbit stays a comfortable world, so support is the infrastructure.
                new SystemBodyInfoDB { Gravity = 9.8, BaseTemperature = 15, LengthOfDay = TimeSpan.FromDays(1) },
                new PositionDB(at, parent),
                MassVolumeDB.NewFromMassAndRadius_m(5.972e24, 6.371e6),
            });
            return body;
        }

        /// <summary>A colony with no Logistics Office: people, life support, support infrastructure, a workforce and needs record.</summary>
        Entity Colony(string name, Entity body, long people, long room)
        {
            var colony = Entity.Create(Faction.Id);
            var info = new ColonyInfoDB { PlanetEntity = body };
            if (people > 0)
                info.Population[Species.Id] = people;
            if (!body.TryGetDataBlob<PositionDB>(out var bodyPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            System.AddEntity(colony, new List<BaseDataBlob>
            {
                new NameDB(name),
                info,
                new ColonyLifeSupportDB { MaxPopulation = room },
                new CargoStorageDB("general-storage", 1000),
                new ComponentInstancesDB(),
                // Placed over its body in the star's frame, like the ship, so a ship parked here is in transfer range.
                new PositionDB(bodyPositionDB.AbsolutePosition, Star),
                MassVolumeDB.NewFromMassAndRadius_m(5.972e24, 6.371e6),
                new ActionQueueDB(),
                new GoalsDB(),
            });
            colony.AddComponent(Support(room));
            Workforce.Ensure(colony);
            ColonyNeeds.Ensure(colony);
            return colony;
        }

        static SpeciesDB Habitable() => new(9.8, 1.0, 15.0, 1.0, 0.1, 10.0, 15.0, -100.0, 100.0);

        static ComponentDesign Support(long capacity)
        {
            var design = new ComponentDesign
            {
                UniqueID = "test-infrastructure-" + capacity,
                Name = "Infrastructure",
                CargoTypeID = "general-storage",
                VolumePerUnit = 1,
                MassPerUnit = 1,
                Density = 1,
            };
            design.AttributesByType[typeof(PopulationSupportAtbDB)] = new PopulationSupportAtbDB(capacity);
            return design;
        }
    }

    sealed class TestEnergy : ICargoable
    {
        public int ID => 0;
        public string UniqueID => "electricity";
        public string CargoTypeID => "energy";
        public string Name => "electricity";
        public long MassPerUnit => 0;
        public double VolumePerUnit => 0;
    }
}
