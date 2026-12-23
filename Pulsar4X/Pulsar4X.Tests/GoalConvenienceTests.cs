using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// A freighter whose captain picks their own work (docs/design/goals-memory-and-convenience.md, phase 4). It stands at a colony with
/// iron for sale; the buyer is a 5-day warp away. Its own fuel is methalox, and a depot may stand beside it or 20 days off.
/// </summary>
[TestFixture]
public class GoalConvenienceTests
{
    const double Day = 86400;
    const double WarpSpeed = 181_481; // 0.52 au in 5 days
    const double TankUnits = 1000;

    static readonly Vector3 Here = new(1.496e11, 0, 0);
    static readonly Vector3 FiveDaysOut = new(1.496e11 + 5 * Day * WarpSpeed, 0, 0);
    // Nearer the star, not along the orbit: cargo range is judged by the Δv between the two radii.
    static readonly Vector3 ADayShort = new(1.496e11 - Day * WarpSpeed, 0, 0);
    static readonly Vector3 TwentyDaysOut = new(1.496e11, 20 * Day * WarpSpeed, 0);

    [Test]
    public void Convenience_FollowsTheTable()
    {
        double Of(double hours, double fuel) => OwnWork.Convenience(new GoalOffer(null!, hours, fuel));
        Assert.That(Of(0, 0), Is.EqualTo(1.5));
        Assert.That(Of(120, 0), Is.EqualTo(0.875));
        Assert.That(Of(120, 1), Is.EqualTo(0.5625));
        Assert.That(Of(200 * 24, 0), Is.EqualTo(0.28).Within(0.005));
    }

    [Test]
    public void DepotAlongside_AndALowTank_RefuelsFirst()
    {
        var scene = Scene.Build(tank: 0.3, depot: Here);
        var goal = scene.Pick();

        Assert.That(goal.Type, Is.EqualTo(GoalType.RefuelAt), goal.Choice!.Numbers());
        Assert.That(goal.TargetEntityID, Is.EqualTo(scene.Depot!.Id));
        Assert.That(goal.SelfChosen, Is.True);
        Assert.That(goal.Choice.Score, Is.EqualTo(0.45).Within(0.01), goal.Choice.Numbers());
        Assert.That(goal.Choice.RunnerUp, Is.EqualTo("Haul"));
        Assert.That(goal.Choice.RunnerUpScore, Is.EqualTo(0.35).Within(0.01), goal.Choice.Numbers());
    }

    [Test]
    public void DepotFarAway_AndALowTank_Hauls()
    {
        var goal = Scene.Build(tank: 0.3, depot: TwentyDaysOut).Pick();
        Assert.That(goal.Type, Is.EqualTo(GoalType.Freighter), goal.Choice!.Numbers());
        Assert.That(goal.Choice.RunnerUpScore, Is.EqualTo(0.15).Within(0.01), goal.Choice.Numbers());
    }

    [Test]
    public void DepotAlongside_AndNoPressingNeed_Hauls()
    {
        var goal = Scene.Build(tank: 0.4, depot: Here).Pick();
        Assert.That(goal.Type, Is.EqualTo(GoalType.Freighter), goal.Choice!.Numbers());
        Assert.That(goal.Choice.RunnerUpScore, Is.EqualTo(0.30).Within(0.01), goal.Choice.Numbers());
    }

    [Test]
    public void AFarJob_WinsWithinAFewDecisions()
    {
        var scene = Scene.Build(tank: 0.3, depot: TwentyDaysOut);
        var goals = scene.Ship.GetDataBlob<GoalsDB>();
        int decisions = 0;
        Goal goal;
        do
        {
            GoalWeighting.Recalculate(goals, scene.Ship, null);
            goal = OwnWork.Choose(scene.Ship, goals, scene.Now)!;
            decisions++;
        } while (goal.Type != GoalType.RefuelAt && decisions < 50);

        // 0.15 × (1 + 0.25 n) passes 0.35 after six losses.
        Assert.That(decisions, Is.EqualTo(7));
        Assert.That(goals.PassedOver.ContainsKey(GoalType.RefuelAt), Is.False, "chosen, so no longer passed over");
        Assert.That(goals.PassedOver[GoalType.Freighter], Is.EqualTo(1));
    }

    [Test]
    public void TwoNearEqualJobs_DoNotAlternate()
    {
        // The ship is a day short of the source, so the work site is still ahead: only the commitment holds the choice.
        var scene = Scene.Build(tank: 0.4, depot: Here, shipAt: ADayShort);
        var ship = scene.Ship;
        var (haul, step) = scene.SetOut();
        Assert.That(haul.Type, Is.EqualTo(GoalType.Freighter));
        Assert.That(haul.Choice!.RunnerUpScore, Is.EqualTo(0.26).Within(0.01), haul.Choice.Numbers());
        // Losing once more brings the refuelling level: 0.26 × 1.25 = 0.32 against 0.33.
        var goals = ship.GetDataBlob<GoalsDB>();
        Assert.That(goals.PassedOver[GoalType.RefuelAt], Is.EqualTo(1));

        step.Status = ActionStatus.Succeeded;
        for (int i = 0; i < 100; i++)
        {
            GoalWeighting.Recalculate(goals, ship, null);
            Assert.That(OwnWork.Better(ship, goals, haul, scene.Now), Is.Null, "step boundary " + i);
        }
        Assert.That(goals.PassedOver[GoalType.RefuelAt], Is.EqualTo(1), "keeping the job is not a new decision");
    }

    [Test]
    public void AStepBoundary_TurnsToAClearlyBetterJob_ButNotWithCargoAboard()
    {
        var scene = Scene.Build(tank: 0.4, depot: Here, shipAt: ADayShort);
        var ship = scene.Ship;
        var (haul, step) = scene.SetOut();
        Assert.That(haul.Type, Is.EqualTo(GoalType.Freighter));
        var goals = ship.GetDataBlob<GoalsDB>();
        Goal? Better()
        {
            goals.PassedOver[GoalType.RefuelAt] = 100;
            GoalWeighting.Recalculate(goals, ship, null);
            return OwnWork.Better(ship, goals, haul, scene.Now);
        }

        Assert.That(Better(), Is.Null, "between steps nothing is weighed");
        step.Status = ActionStatus.Succeeded;
        Assert.That(Better()?.Type, Is.EqualTo(GoalType.RefuelAt));

        var hold = ship.GetDataBlob<CargoStorageDB>();
        Assert.That(hold.AddCargoByUnit(scene.Iron, 10), Is.EqualTo(10));
        Assert.That(Better(), Is.Null, "a loaded ship delivers");
    }

    [Test]
    public void AShip_FinishesOneJob_AndPicksAnother()
    {
        var scene = Scene.Build(tank: 0.3, depot: FiveDaysOut);
        var ship = scene.Ship;
        var haul = scene.Pick();
        Assert.That(haul.Type, Is.EqualTo(GoalType.Freighter), haul.Choice!.Numbers());

        scene.MoveShip(FiveDaysOut);
        foreach (var action in ship.GetDataBlob<ActionQueueDB>().ActionsFor(haul))
            action.Status = ActionStatus.Succeeded;
        AgentProcessor.RunAgentNow(ship);
        Assert.That(haul.Status, Is.EqualTo(GoalStatus.Completed), haul.Message);
        Assert.That(MarketBook.Stock(scene.Buyer, scene.Iron), Is.GreaterThan(0));

        AgentProcessor.RunAgentNow(ship);
        var next = ship.GetDataBlob<GoalsDB>().ActiveGoal!;
        Assert.That(next, Is.Not.SameAs(haul));
        Assert.That(next.SelfChosen, Is.True);
        Assert.That(next.Type, Is.EqualTo(GoalType.RefuelAt), next.Choice!.Numbers());
    }

    [Test]
    public void ACancelledJob_StaysCancelled_UntilTheSwitchIsSetAgain()
    {
        var scene = Scene.Build(tank: 0.3, depot: Here);
        var goal = scene.Pick();
        Assert.That(AgentProcessor.CancelGoal(scene.Ship, CancelTiming.Now, scene.Now), Is.True);

        AgentProcessor.RunAgentNow(scene.Ship);
        var goals = scene.Ship.GetDataBlob<GoalsDB>();
        Assert.That(goals.ActiveGoal, Is.Null);
        Assert.That(goals.GivenGoal, Is.SameAs(goal));

        scene.SetInitiative(true);
        Assert.That(goals.ActiveGoal, Is.Not.Null);
        Assert.That(goals.ActiveGoal, Is.Not.SameAs(goal));
    }

    [Test]
    public void WithoutTheSwitch_AShipWaitsForOrders()
    {
        var scene = Scene.Build(tank: 0.4, depot: Here);
        AgentProcessor.RunAgentNow(scene.Ship);
        Assert.That(scene.Ship.GetDataBlob<GoalsDB>().ActiveGoal, Is.Null);
    }

    [Test]
    public void OwnWork_LeavesTheShipFreeForOrders()
    {
        var scene = Scene.Build(tank: 0.4, depot: Here);
        var own = scene.Pick();
        Assert.That(FactionAiTools.IsIdle(scene.Ship), Is.True, "the faction brain may command it");
        Assert.That(FleetChildDuty.BusyWithOwnWork(scene.Ship, new Goal(GoalType.FleetFreighter)), Is.False, "so may its fleet");

        var order = new Goal(GoalType.MoveTo) { TargetEntityID = scene.Buyer.Id };
        AgentProcessor.AssignGoal(scene.Ship, order);
        Assert.That(own.Status, Is.EqualTo(GoalStatus.Failed));
        Assert.That(scene.Ship.GetDataBlob<GoalsDB>().ActiveGoal, Is.SameAs(order));
        Assert.That(FactionAiTools.IsIdle(scene.Ship), Is.False);
    }

    [Test]
    public void ATradeTheCaptainChose_BuysNoMoreThanTheBuyerWants()
    {
        var scene = Scene.Build(tank: 1, depot: Here);
        MarketBook.TryGet(scene.Buyer, scene.Iron.UniqueID, out var listing);
        listing.BuyQuantity = 30;
        long Bought(bool selfChosen)
        {
            var goal = new Goal(GoalType.Trade)
            {
                CargoId = scene.Iron.UniqueID, SourceEntityId = scene.Depot!.Id, DestEntityId = scene.Buyer.Id, SelfChosen = selfChosen,
            };
            return new TradePlan().Plan(scene.Ship, goal, scene.Now).Actions.OfType<MarketExchangeAction>().Single().RequestedUnits;
        }

        Assert.That(Bought(selfChosen: true), Is.EqualTo(30));
        Assert.That(Bought(selfChosen: false), Is.EqualTo(100), "a given order fills the hold");
    }

    [Test]
    public void ACaptainWithEveryJobBlocked_SaysSo_ButNotOneWithNoJobs()
    {
        var scene = Scene.Build(tank: 1, depot: Here);
        scene.Game.LocalHumanFactionId = scene.Faction.Id;
        var goals = scene.Ship.GetDataBlob<GoalsDB>();
        int seller = scene.Depot!.Id;
        goals.Remember(MemoryKind.RouteClosed, scene.Now, seller, scene.Buyer.Id, scene.Iron.UniqueID);

        scene.SetInitiative(true);

        Assert.That(goals.ActiveGoal, Is.Null, goals.ActiveGoal?.Choice?.Numbers());
        Assert.That(goals.Memory!.Entries, Has.Count.EqualTo(1), "looking without the memory leaves it alone");
        Assert.That(scene.Game.CaptainReports.Post(scene.Game), Is.True);
        Assert.That(Pulsar4X.Comms.FactionComms.Of(scene.Faction).Messages.Single().Title, Is.EqualTo("Nothing left to do"));

        // Nothing for sale: the memory is not what holds the ship back.
        MarketBook.TryGet(scene.Depot, scene.Iron.UniqueID, out var listing);
        listing.SellQuantity = 0;
        AgentProcessor.RunAgentNow(scene.Ship);
        Assert.That(OwnWork.OnlyMemoryHoldsBack(scene.Ship, goals, scene.Now), Is.False);
    }

    sealed class Scene
    {
        public Game Game = null!;
        public Entity Faction = null!;
        public Entity Star = null!;
        public Entity Ship = null!;
        public Entity Buyer = null!;
        public Entity? Depot;
        public ICargoable Iron = null!;

        public DateTime Now => Ship.StarSysDateTime;

        public void SetInitiative(bool on)
            => Assert.That(new CommandTranslator(Game).Translate(Faction, Ship, new SetCaptainsInitiativeCommand(Ship.Id, on)).Accepted, Is.True);

        /// <summary>Turns the switch on, as a player does, and returns what the captain picked.</summary>
        public Goal Pick()
        {
            SetInitiative(true);
            var goal = Ship.GetDataBlob<GoalsDB>().ActiveGoal;
            Assert.That(goal, Is.Not.Null, "the captain found nothing to do");
            return goal!;
        }

        /// <summary>The captain chooses, and is under way: one plotted step stands in for the approach.</summary>
        public (Goal goal, EntityAction step) SetOut()
        {
            var goals = Ship.GetDataBlob<GoalsDB>();
            goals.CaptainsInitiative = true;
            GoalWeighting.Recalculate(goals, Ship, null);
            var goal = OwnWork.Choose(Ship, goals, Now)!;
            goal.Status = GoalStatus.Active;
            goals.ActiveGoal = goals.GivenGoal = goal;
            var step = WaitOrder.ForDuration(Ship, TimeSpan.FromDays(1));
            step.ParentGoalId = goal.Id;
            Ship.GetDataBlob<ActionQueueDB>().ActionList.Add(step);
            return (goal, step);
        }

        public void MoveShip(Vector3 to) => Ship.SetDataBlob(new PositionDB(to, Star));

        public static Scene Build(double tank, Vector3 depot, Vector3? shipAt = null)
        {
            var modLoader = new ModLoader();
            var store = new ModDataStore();
            modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
            modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
            var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
            var faction = FactionFactory.CreateFaction(game, "Haulers");
            var data = faction.GetDataBlob<FactionInfoDB>().Data;
            data.Unlock("iron");
            data.Unlock("methalox");
            var iron = data.CargoGoods.GetAny("iron");
            var fuel = data.CargoGoods.GetAny("methalox");

            var system = new StarSystem();
            system.Initialize(game, "Freight", -1);
            var star = Entity.Create();
            system.AddEntity(star, new List<BaseDataBlob>
            {
                new PositionDB(0, 0, 0),
                MassVolumeDB.NewFromMassAndRadius_m(1.989e30, 6.96342e8),
            });

            var scene = new Scene { Game = game, Faction = faction, Star = star, Iron = iron };
            var seller = scene.Colony(system, Here, sell: 100, buy: 0);
            scene.Buyer = scene.Colony(system, FiveDaysOut, sell: 0, buy: 100);
            scene.Depot = depot == Here ? seller : depot == FiveDaysOut ? scene.Buyer : scene.Colony(system, depot, 0, 0);
            Assert.That(scene.Depot.GetDataBlob<CargoStorageDB>().AddCargoByUnit(fuel, 100_000), Is.EqualTo(100_000));

            var hold = new CargoStorageDB("general-storage", iron.VolumePerUnit * 100.5);
            hold.TypeStores.Add(fuel.CargoTypeID, new TypeStore(fuel.VolumePerUnit * TankUnits));
            var ship = Entity.Create(faction.Id);
            system.AddEntity(ship, new List<BaseDataBlob>
            {
                new ShipInfoDB(),
                hold,
                new PositionDB(shipAt ?? Here, star),
                new ActionQueueDB(),
                new GoalsDB(),
                new WarpAbilityDB { MaxSpeed = WarpSpeed },
                new NewtonThrustAbilityDB("methalox") { ExhaustVelocity = 3500 },
                new NewtonMoveDB(star, Vector3.Zero),
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
            });
            AutonomousTradeTests.GiveWarpPower(ship, game);
            hold.AddCargoByUnit(fuel, (long)(TankUnits * tank));

            // A Flag Bridge's reach, so two planets are one haul. The captain does the choosing.
            var admin = new AdminSpaceDB();
            admin.CommanderSeats.Add(new AdminSpaceAbilityState(AdminLevel.Planet, "command-bridge"));
            ship.SetDataBlob(admin);
            BridgeTestKit.FlagForAdminLevel(ship, AdminLevel.Planet);
            var captain = CommanderFactory.CreateShipCaptain(game);
            var officer = CommanderFactory.Create(system, faction.Id, captain);
            ship.GetDataBlob<ShipInfoDB>().CommanderID = officer.Id;
            captain.AssignedTo = ship.Id;
            scene.Ship = ship;
            return scene;
        }

        Entity Colony(StarSystem system, Vector3 at, long sell, long buy)
        {
            var planet = Entity.Create();
            system.AddEntity(planet, new List<BaseDataBlob>
            {
                new NameDB("Body"),
                new SystemBodyInfoDB { LengthOfDay = TimeSpan.Zero },
                new PositionDB(at, Star),
                MassVolumeDB.NewFromMassAndRadius_m(1e24, 6e6),
            });
            var colony = Entity.Create(Faction.Id);
            var cargo = new CargoStorageDB("general-storage", 100000);
            cargo.TypeStores.Add("fuel-storage", new TypeStore(100000));
            system.AddEntity(colony, new List<BaseDataBlob>
            {
                new NameDB("Colony"),
                new ColonyInfoDB { PlanetEntity = planet },
                cargo,
                new LogiBaseDB { Capacity = 5 },
                new PositionDB(at, Star),
                MassVolumeDB.NewFromMassAndRadius_m(1e24, 6e6),
                new ActionQueueDB(),
            });
            if (sell > 0)
                Assert.That(cargo.AddCargoByUnit(Iron, sell), Is.EqualTo(sell));
            if (sell + buy > 0)
                Assert.That(MarketBook.SetListing(colony, new MarketListing
                {
                    CargoId = "iron", SellQuantity = sell, Ask = 10, BuyQuantity = buy, Bid = 12,
                }), Is.True);
            return colony;
        }
    }
}
