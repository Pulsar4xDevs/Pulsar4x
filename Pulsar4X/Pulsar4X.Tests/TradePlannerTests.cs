using Pulsar4X.Energy;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

[TestFixture]
public class TradePlannerTests
{
    [Test]
    public void InRangeShip_BuysAtEarth_AndTheAgentStoresTheRoute()
    {
        var scene = Scene.Build();
        var result = scene.Trade();

        Assert.That(result.Accepted, Is.True);
        if (!scene.Ship.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var goal = goalsDB.ActiveGoal;
        Assert.That(goal, Is.Not.Null);
        Assert.That(goal!.Type, Is.EqualTo(GoalType.Trade));
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Active));
        Assert.That(goal.CargoId, Is.EqualTo("iron"));
        Assert.That(goal.SourceEntityId, Is.EqualTo(scene.Earth.Id));
        Assert.That(goal.DestEntityId, Is.EqualTo(scene.Mars.Id));
        Assert.That(MarketBook.Stock(scene.Ship, scene.Iron), Is.EqualTo(30));

        if (!scene.Ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var queued = actionQueueDB.ActionList;
        Assert.That(queued, Has.Count.EqualTo(1));
        // The buy is instant, so the agent checks it off straight away and queues the leg to Mars in the same call,
        // instead of leaving the finished buy sitting for a 30-minute recheck.
        Assert.That(queued[0], Is.InstanceOf<WarpMoveAction>());
        Assert.That(queued.OfType<MarketExchangeAction>(), Is.Empty, "the finished buy is checked off");
    }

    [Test]
    public void AfterTheBuy_TheNextPlanMovesTowardMars_AndKeepsThePair()
    {
        var scene = Scene.Build();
        Assert.That(scene.Trade().Accepted, Is.True);
        if (!scene.Ship.TryGetDataBlob<GoalsDB>(out var shipGoalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var goal = shipGoalsDB.ActiveGoal!;

        var next = new TradePlan().Plan(scene.Ship, goal, scene.Ship.StarSysDateTime);

        Assert.That(next.Status, Is.EqualTo(GoalStatus.Active), next.Message);
        Assert.That(next.Actions, Is.Not.Empty);
        Assert.That(next.Actions[0], Is.InstanceOf<WarpMoveAction>());
        Assert.That(next.Actions.OfType<MarketExchangeAction>(), Is.Empty);
        Assert.That(goal.CargoId, Is.EqualTo("iron"));
        Assert.That(goal.SourceEntityId, Is.EqualTo(scene.Earth.Id));
        Assert.That(goal.DestEntityId, Is.EqualTo(scene.Mars.Id));
    }

    [Test]
    public void NoPositiveScore_FailsWithNoRoute()
    {
        var scene = Scene.Build(ask: 20, bid: 10);
        var result = scene.Trade();

        Assert.That(result.Accepted, Is.False);
        Assert.That(result.RejectionReason, Is.EqualTo("no route"));
        if (!scene.Ship.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var goal = goalsDB.ActiveGoal;
        Assert.That(goal!.Status, Is.EqualTo(GoalStatus.Failed));
        Assert.That(goal.Message, Is.EqualTo("no route"));
        Assert.That(goal.Type, Is.EqualTo(GoalType.Trade));
    }

    [Test]
    public void AClosedRoute_IsNotChosenAgain_UntilTheMemoryFades()
    {
        var scene = Scene.Build();
        var goals = new GoalsDB();
        scene.Ship.SetDataBlob(goals);
        var now = scene.Ship.StarSysDateTime;
        goals.Remember(MemoryKind.RouteClosed, now, scene.Earth.Id, scene.Mars.Id, "iron");

        var plan = new TradePlan().Plan(scene.Ship, new Goal(GoalType.Trade), now);
        Assert.That(plan.Message, Is.EqualTo("no route"));

        goals.Memory!.Entries.Single().At = now.AddDays(-30);
        plan = new TradePlan().Plan(scene.Ship, new Goal(GoalType.Trade), now);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
    }

    [Test]
    public void HostileMarket_IsNotACandidate()
    {
        var scene = Scene.Build(marsFriendly: false, bid: 1000);
        var result = scene.Trade();

        Assert.That(result.RejectionReason, Is.EqualTo("no route"));
        if (!scene.Ship.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB.ActiveGoal!.Message, Is.EqualTo("no route"));
        Assert.That(MarketBook.Stock(scene.Ship, scene.Iron), Is.EqualTo(0));
    }

    [Test]
    public void AnEmptyTank_AndACautiousCaptain_StillTradeByWarp()
    {
        var scene = Scene.Build(cautious: true);
        var result = scene.Trade();

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        var goal = scene.Ship.Blob<GoalsDB>().ActiveGoal;
        Assert.That(goal!.Status, Is.EqualTo(GoalStatus.Active), goal.Message);
        Assert.That(goal.Type, Is.EqualTo(GoalType.Trade));
    }

    [Test]
    public void Fleet_Fails()
    {
        var scene = Scene.Build();
        var fleet = Entity.Create(scene.Ship.FactionOwnerID);
        scene.System.AddEntity(fleet, new System.Collections.Generic.List<BaseDataBlob>
        {
            new FleetDB(),
            new CargoStorageDB("general-storage", 1000),
            new ActionQueueDB(),
        });

        var result = new CommandTranslator(scene.Game).Translate(
            scene.Faction, fleet, new TradeCommand(fleet.Id));

        Assert.That(result.RejectionReason, Is.EqualTo("Trade is one ship"));
        if (!fleet.TryGetDataBlob<GoalsDB>(out var fleetGoalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(fleetGoalsDB.ActiveGoal!.Type, Is.EqualTo(GoalType.Trade));
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB.ActiveGoal!.Status, Is.EqualTo(GoalStatus.Failed));
    }

    [Test]
    public void ShipWithoutCargoStorage_IsRejected()
    {
        var scene = Scene.Build();
        var bare = Entity.Create(scene.Faction.Id);
        scene.System.AddEntity(bare, new System.Collections.Generic.List<BaseDataBlob>
        {
            new ShipInfoDB(),
            new ActionQueueDB(),
        });
        var seated = CommanderFactory.CreateShipCaptain(scene.Game);
        var person = CommanderFactory.Create(scene.System, scene.Faction.Id, seated);
        if (!bare.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        shipInfoDB.CommanderID = person.Id;
        seated.AssignedTo = bare.Id;

        var result = new CommandTranslator(scene.Game).Translate(
            scene.Faction, bare, new TradeCommand(bare.Id));

        Assert.That(result.Accepted, Is.False);
        Assert.That(result.RejectionReason, Is.EqualTo("The ship has no cargo storage."));
        Assert.That(bare.HasDataBlob<GoalsDB>(), Is.False);
    }

    [Test]
    public void Prune_TradeNeedsCargoAndADrive()
    {
        var scene = Scene.Build();
        var goals = new GoalsDB();
        AgentProcessor.PruneImpossibleGoals(goals, scene.Ship);
        Assert.That(goals.CapabilityModifiers.ContainsKey(GoalType.Trade), Is.False);
        Assert.That(goals.CapabilityModifiers.ContainsKey(GoalType.Freighter), Is.False);

        scene.Ship.RemoveDataBlob<WarpAbilityDB>();
        AgentProcessor.PruneImpossibleGoals(goals, scene.Ship);
        Assert.That(goals.CapabilityModifiers.ContainsKey(GoalType.Trade), Is.False);
        Assert.That(goals.CapabilityModifiers.ContainsKey(GoalType.Freighter), Is.False);

        scene.Ship.RemoveDataBlob<NewtonThrustAbilityDB>();
        AgentProcessor.PruneImpossibleGoals(goals, scene.Ship);
        Assert.That(goals.CapabilityModifiers[GoalType.Trade], Is.EqualTo(-1f));
        Assert.That(goals.CapabilityModifiers[GoalType.Freighter], Is.EqualTo(-1f));
    }

    sealed class Scene
    {
        public Game Game = null!;
        public StarSystem System = null!;
        public Entity Faction = null!;
        public Entity Ship = null!;
        public Entity Earth = null!;
        public Entity Mars = null!;
        public ICargoable Iron = null!;

        public CommandResult Trade()
            => new CommandTranslator(Game).Translate(Faction, Ship, new TradeCommand(Ship.Id));

        public static Scene Build(decimal ask = 10, decimal bid = 12, bool marsFriendly = true, bool cautious = false)
        {
            var modLoader = new ModLoader();
            var store = new ModDataStore();
            modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
            modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
            var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);

            var faction = FactionFactory.CreateFaction(game, "Haulers");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            factionInfoDB.Data.Unlock("iron");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var iron = factionFactionInfoDB.Data.CargoGoods.GetAny("iron");

            Entity marsFaction = faction;
            if (!marsFriendly)
            {
                marsFaction = FactionFactory.CreateFaction(game, "Closed");
                if (!marsFaction.TryGetDataBlob<FactionInfoDB>(out var marsFactionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                marsFactionFactionInfoDB.Data.Unlock("iron");
            }

            var system = new StarSystem();
            system.Initialize(game, "Trade", -1);
            var star = Entity.Create();
            system.AddEntity(star, new System.Collections.Generic.List<BaseDataBlob>
            {
                new PositionDB(0, 0, 0),
                MassVolumeDB.NewFromMassAndRadius_m(1.989e30, 6.96342e8),
            });

            var earthPos = new Vector3(1.496e11, 0, 0);
            var marsPos = new Vector3(2.28e11, 0, 0);

            var earth = Market(system, faction, earthPos, star, sell: 30, ask: ask, buy: 0, bid: 0, stock: 40);
            var mars = Market(system, marsFaction, marsPos, star, sell: 0, ask: 0, buy: 30, bid: bid, stock: 0);

            var ship = Entity.Create(faction.Id);
            var warp = new WarpAbilityDB { MaxSpeed = 1e9 };
            system.AddEntity(ship, new System.Collections.Generic.List<BaseDataBlob>
            {
                new ShipInfoDB(),
                new CargoStorageDB("general-storage", 100000),
                new PositionDB(earthPos, star),
                new ActionQueueDB(),
                warp,
                new NewtonThrustAbilityDB("iron"),
                new NewtonMoveDB(star, Vector3.Zero),
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
            });
            GiveWarpPower(ship, game);
            if (cautious)
                ship.SetDataBlob(new AgentDB { Caution = 4f });
            var captain = CommanderFactory.CreateShipCaptain(game);
            var officer = CommanderFactory.Create(system, faction.Id, captain);
            if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            shipShipInfoDB.CommanderID = officer.Id;
            captain.AssignedTo = ship.Id;

            return new Scene
            {
                Game = game,
                System = system,
                Faction = faction,
                Ship = ship,
                Earth = earth,
                Mars = mars,
                Iron = iron!,
            };
        }

        static Entity Market(
            StarSystem system, Entity owner, Vector3 at, Entity star,
            long sell, decimal ask, long buy, decimal bid, long stock)
        {
            var market = Entity.Create(owner.Id);
            var cargo = new CargoStorageDB("general-storage", 100000);
            system.AddEntity(market, new System.Collections.Generic.List<BaseDataBlob>
            {
                cargo,
                new LogiBaseDB { Capacity = 5 },
                new PositionDB(at, star),
                MassVolumeDB.NewFromMassAndRadius_m(1e24, 6e6),
                new ActionQueueDB(),
            });
            if (stock > 0)
            {
                if (!owner.TryGetDataBlob<FactionInfoDB>(out var ownerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                var good = ownerFactionInfoDB.Data.CargoGoods.GetAny("iron");
                Assert.That(cargo.AddCargoByUnit(good!, stock), Is.EqualTo(stock));
            }
            Assert.That(MarketBook.SetListing(market, new MarketListing
            {
                CargoId = "iron",
                SellQuantity = sell,
                Ask = ask,
                BuyQuantity = buy,
                Bid = bid,
            }), Is.True);
            return market;
        }
    }

    internal static void GiveWarpPower(Entity ship, Game game)
    {
        if (ship.TryGetDataBlob<WarpAbilityDB>(out var w))
            w.EnergyType = "electricity";
        ship.SetDataBlob(new EnergyGenAbilityDB(game.TimePulse.GameGlobalDateTime)
        {
            EnergyType = new TradeTestEnergy(),
            EnergyStored = { ["electricity"] = 1e12 },
            EnergyStoreMax = { ["electricity"] = 1e12 },
        });
    }

    sealed class TradeTestEnergy : ICargoable
    {
        public int ID => 0;
        public string UniqueID => "electricity";
        public string CargoTypeID => "energy";
        public string Name => "electricity";
        public long MassPerUnit => 0;
        public double VolumePerUnit => 0;
    }
}
