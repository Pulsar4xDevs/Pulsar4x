using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

[TestFixture]
public class WaitOrderTests
{
    [Test]
    public void UntilDate_CompletesAtTheDate()
    {
        var scene = Scene.ShipOnly();
        var until = scene.Now + TimeSpan.FromHours(6);
        var wait = WaitOrder.UntilDate(scene.Ship, until);
        Assert.That(wait.IsValidCommand(scene.Game), Is.True);

        wait.Execute(scene.Now);
        Assert.That(wait.PollFinished(), Is.False);
        Assert.That(wait.Status, Is.EqualTo(ActionStatus.Running));
        Assert.That(wait.TryGetProgress(scene.Now), Is.EqualTo(0.0).Within(1e-9));
        Assert.That(wait.TryGetProgress(scene.Now + TimeSpan.FromHours(3)), Is.EqualTo(0.5).Within(1e-9));

        wait.Execute(until);
        Assert.That(wait.PollFinished(), Is.True);
        Assert.That(wait.Status, Is.EqualTo(ActionStatus.Succeeded));
        Assert.That(wait.TryGetProgress(until), Is.EqualTo(1.0).Within(1e-9));
        var log = Scene.Log(scene.Ship);
        Assert.That(log.Exists(l => l.StartsWith("Waiting until ")), Is.True);
        Assert.That(log, Does.Contain("Wait ended."));
    }

    [Test]
    public void UntilDate_AlreadyPast_SucceedsAtOnce()
    {
        var scene = Scene.ShipOnly();
        var until = scene.Now - TimeSpan.FromHours(1);
        var wait = WaitOrder.UntilDate(scene.Ship, until);
        Assert.That(wait.IsValidCommand(scene.Game), Is.True);
        wait.Execute(scene.Now);
        Assert.That(wait.PollFinished(), Is.True);
        Assert.That(wait.Status, Is.EqualTo(ActionStatus.Succeeded));
    }

    [Test]
    public void ForDuration_StartsWhenCurrent_AndCompletesAfterTheSpan()
    {
        var scene = Scene.ShipOnly();
        var wait = WaitOrder.ForDuration(scene.Ship, TimeSpan.FromHours(4));
        Assert.That(wait.IsValidCommand(scene.Game), Is.True);
        Assert.That(wait.TryGetProgress(scene.Now), Is.EqualTo(0.0));

        var start = scene.Now + TimeSpan.FromHours(2); // previous line overran the queue time
        wait.Execute(start);
        Assert.That(wait.PollFinished(), Is.False);
        Assert.That(wait.Status, Is.EqualTo(ActionStatus.Running));
        Assert.That(wait.TryGetProgress(start), Is.EqualTo(0.0).Within(1e-9));
        Assert.That(wait.TryGetProgress(start + TimeSpan.FromHours(2)), Is.EqualTo(0.5).Within(1e-9));

        wait.Execute(start + TimeSpan.FromHours(4));
        Assert.That(wait.PollFinished(), Is.True);
        Assert.That(wait.Status, Is.EqualTo(ActionStatus.Succeeded));
        Assert.That(Scene.Log(scene.Ship), Does.Contain("Waiting for 4 hours."));
        Assert.That(Scene.Log(scene.Ship), Does.Contain("Wait ended."));
    }

    [Test]
    public void Cancel_RemovesTheLine()
    {
        var scene = Scene.ShipOnly();
        var wait = WaitOrder.ForDuration(scene.Ship, TimeSpan.FromDays(1));
        Assert.That(wait.IsValidCommand(scene.Game), Is.True);
        Assert.That(scene.Game.OrderHandler.HandleOrder(wait), Is.True);
        if (!scene.Ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB.ActionList.OfType<WaitOrder>(), Is.Not.Empty);

        GoalCancel.CancelLine(scene.Ship, wait, scene.Now);

        if (!scene.Ship.TryGetDataBlob<ActionQueueDB>(out var shipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(shipActionQueueDB.ActionList.OfType<WaitOrder>(), Is.Empty);
    }

    [Test]
    public void MidWait_SurvivesSaveAndLoad()
    {
        var scene = Scene.ShipOnly();
        var until = scene.Now + TimeSpan.FromDays(3);
        var wait = WaitOrder.UntilDate(scene.Ship, until);
        Assert.That(wait.IsValidCommand(scene.Game), Is.True);
        Assert.That(scene.Game.OrderHandler.HandleOrder(wait), Is.True);
        wait.Execute(scene.Now);
        int shipId = scene.Ship.Id;

        string dir = Path.Combine("/tmp/pulsar4x-team/grokbuild/playtest-fixes", "wait-order-save");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "waiting.sav");
        Game.SaveToFile(scene.Game, path);
        var loaded = Game.LoadFromFile(path);

        Entity? ship = null;
        foreach (var sys in loaded.Systems)
        {
            if (sys.TryGetEntityById(shipId, out ship))
                break;
        }
        Assert.That(ship, Is.Not.Null);
        if (!ship!.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var again = actionQueueDB.ActionList.OfType<WaitOrder>().Single();
        Assert.That(again.IsValidCommand(loaded), Is.True);
        again.Rehydrate(loaded);
        Assert.That(again.PollFinished(), Is.False);
        Assert.That(again.Status, Is.EqualTo(ActionStatus.Running));
        Assert.That(again.TryGetProgress(scene.Now), Is.EqualTo(0.0).Within(1e-9));
        again.Execute(until);
        Assert.That(again.PollFinished(), Is.True);
    }

    [Test]
    public void CaptainStyleEnqueue_FactoryIsValidOnACaptainedShip()
    {
        var scene = Scene.ShipOnly(commanderId: 1);
        var wait = WaitOrder.UntilDate(scene.Ship, scene.Now + TimeSpan.FromHours(1));
        wait.ParentGoalId = "captain-goal-1";
        Assert.That(wait.IsValidCommand(scene.Game), Is.True);
        if (!scene.Ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        actionQueueDB.ActionList.Add(wait);
        if (!scene.Ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB2)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB2.ActionList.OfType<WaitOrder>().Single().ParentGoalId,
            Is.EqualTo("captain-goal-1"));
        wait.Execute(scene.Now);
        Assert.That(wait.PollFinished(), Is.False);
        Assert.That(wait.Status, Is.EqualTo(ActionStatus.Running));
    }

    [Test]
    public void UntilStock_InProduction_WaitsThenCompletesWhenStockArrives()
    {
        var scene = Scene.WithColony(stock: 0);
        scene.QueueProduction(5);
        var wait = WaitOrder.UntilColonyHas(scene.Ship, scene.Source.Id, scene.Steel.ID, 5);
        Assert.That(wait.IsValidCommand(scene.Game), Is.True);

        wait.Execute(scene.Now);
        Assert.That(wait.PollFinished(), Is.False);
        Assert.That(wait.IsWaiting, Is.True);
        Assert.That(wait.StatusText, Does.Contain("Waiting for stock: Stainless Steel in production"));
        Assert.That(wait.TryGetProgress(scene.Now), Is.Null);
        Assert.That(GameEngine.Engine.Orders.EntityActionProgress.TryGet(wait, scene.Now), Is.Null);

        scene.AddStock(5);
        wait.Execute(scene.Now);
        Assert.That(wait.PollFinished(), Is.True);
        Assert.That(wait.IsWaiting, Is.False);
        Assert.That(wait.Status, Is.EqualTo(ActionStatus.Succeeded));
        Assert.That(Scene.Log(scene.Ship), Does.Contain("Wait ended."));
    }

    [Test]
    public void UntilStock_NotInProduction_FailsWithReason()
    {
        var scene = Scene.WithColony(stock: 0);
        var wait = WaitOrder.UntilColonyHas(scene.Ship, scene.Source.Id, scene.Steel.ID, 5);
        Assert.That(wait.IsValidCommand(scene.Game), Is.True);
        wait.Execute(scene.Now);
        Assert.That(wait.Status, Is.EqualTo(ActionStatus.Failed), wait.FailureMessage);
        Assert.That(wait.FailureMessage, Does.Contain("not in stock"));
        Assert.That(wait.FailureMessage, Does.Contain("not in production"));
    }

    [Test]
    public void EmptyChair_WaitUntilCommand_QueuesTheOrder()
    {
        var scene = Scene.ShipOnly();
        var until = scene.Now + TimeSpan.FromHours(8);
        var result = new CommandTranslator(scene.Game).Translate(
            scene.Faction, scene.Ship, new WaitUntilCommand(scene.Ship.Id, until));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        if (!scene.Ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB.ActionList.OfType<WaitOrder>().Count(), Is.EqualTo(1));
    }

    sealed class Scene
    {
        public Game Game = null!;
        public StarSystem System = null!;
        public Entity Faction = null!;
        public Entity Star = null!;
        public Entity Ship = null!;
        public Entity Source = null!;
        public ICargoable Steel = null!;
        public DateTime Now => Ship.StarSysDateTime;
        const string LineId = "factory-line";

        public static Scene ShipOnly(int commanderId = -1)
        {
            var scene = NewGame();
            scene.Ship = scene.MakeShip(new Vector3(1.496e11, 0, 0), commanderId);
            return scene;
        }

        public static Scene WithColony(long stock)
        {
            var scene = NewGame();
            var at = new Vector3(1.496e11, 0, 0);
            scene.Source = scene.MakeColony(at, stock);
            scene.Ship = scene.MakeShip(at, commanderId: -1);
            return scene;
        }

        static Scene NewGame()
        {
            var modLoader = new ModLoader();
            var store = new ModDataStore();
            modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
            modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
            var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
            var faction = FactionFactory.CreateFaction(game, "Haulers");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            info.Data.Unlock("stainless-steel");
            var steel = info.Data.CargoGoods.GetAny("stainless-steel");
            Assert.That(steel, Is.Not.Null);
            info.IndustryDesigns["stainless-steel"] = (IConstructableDesign)steel!;

            var system = new StarSystem();
            system.Initialize(game, "Wait", -1);
            var star = Entity.Create();
            system.AddEntity(star, new List<BaseDataBlob>
            {
                new PositionDB(0, 0, 0),
                MassVolumeDB.NewFromMassAndRadius_m(1.989e30, 6.96342e8),
            });
            return new Scene
            {
                Game = game,
                System = system,
                Faction = faction,
                Star = star,
                Steel = steel!,
            };
        }

        public void QueueProduction(ushort units)
        {
            if (!Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var job = new IndustryJob(info, "stainless-steel") { NumberOrdered = units };
            if (!Source.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            industryAbilityDB.ProductionLines[LineId].Jobs.Add(job);
        }

        public void AddStock(long units)
            => Assert.That((Source.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).AddCargoByUnit(Steel, units), Is.EqualTo(units));

        Entity MakeShip(Vector3 at, int commanderId)
        {
            var ship = Entity.Create(Faction.Id);
            System.AddEntity(ship, new List<BaseDataBlob>
            {
                new ShipInfoDB { CommanderID = commanderId },
                new CargoStorageDB("general-storage", 1000),
                new PositionDB(at, Star),
                new ActionQueueDB(),
                new NameDB("Ship"),
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
            });
            return ship;
        }

        Entity MakeColony(Vector3 at, long stock)
        {
            var cargo = new CargoStorageDB(Steel.CargoTypeID, 100000);
            var planet = Entity.Create();
            System.AddEntity(planet, new List<BaseDataBlob>
            {
                new NameDB("Body"),
                new SystemBodyInfoDB { LengthOfDay = TimeSpan.Zero },
                new PositionDB(at, Star),
                MassVolumeDB.NewFromMassAndRadius_m(1e24, 6e6),
            });
            var line = new IndustryAbilityDB.ProductionLine { Name = "Factory" };
            var colony = Entity.Create(Faction.Id);
            System.AddEntity(colony, new List<BaseDataBlob>
            {
                new NameDB("Colony"),
                new ColonyInfoDB { PlanetEntity = planet },
                cargo,
                new PositionDB(at, Star),
                MassVolumeDB.NewFromMassAndRadius_m(1e24, 6e6),
                new ActionQueueDB(),
                new IndustryAbilityDB(LineId, line),
            });
            if (stock > 0)
                Assert.That(cargo.AddCargoByUnit(Steel, stock), Is.EqualTo(stock));
            return colony;
        }

        public static List<string> Log(Entity entity)
            => entity.TryGetDataBlob<ShipLogDB>(out var log)
                ? log.Entries.Select(entry => entry.Text).ToList()
                : new List<string>();
    }
}
