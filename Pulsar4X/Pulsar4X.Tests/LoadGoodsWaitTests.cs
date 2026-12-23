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
public class LoadGoodsWaitTests
{
    [Test]
    public void NoStock_NotInProduction_FailsWithReason()
    {
        var scene = Scene.Build(hold: 20, stock: 0);
        var load = scene.QueueLoad(10);

        load.Execute(scene.Now);

        Assert.That(load.Status, Is.EqualTo(ActionStatus.Failed), load.FailureMessage);
        Assert.That(load.IsWaiting, Is.False);
        Assert.That(load.FailureMessage, Does.Contain("Stainless Steel").Or.Contain("stainless"));
        Assert.That(load.FailureMessage, Does.Contain("not in stock"));
        Assert.That(load.FailureMessage, Does.Contain("not in production"));
        Assert.That(load.FailureMessage, Does.Contain("Colony"));
        if (!scene.Source.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.EscroItems, Is.Empty);
        Assert.That(Scene.Log(scene.Ship).Count(l => l.Contains("Waiting for stock")), Is.EqualTo(0));
        Assert.That(Scene.Log(scene.Ship).Exists(l => l.Contains("not in stock") && l.Contains("not in production")), Is.True);
    }

    [Test]
    public void NoStock_InProduction_WaitsThenLoadsWhenStockIsAdded()
    {
        var scene = Scene.Build(hold: 20, stock: 0);
        scene.QueueProduction(10);
        var load = scene.QueueLoad(10);

        load.Execute(scene.Now);

        Assert.That(load.Status, Is.EqualTo(ActionStatus.Running), load.FailureMessage);
        Assert.That(load.PollFinished(), Is.False);
        Assert.That(load.IsWaiting, Is.True);
        Assert.That(load.StatusText, Is.EqualTo("Waiting for stock: Stainless Steel in production"));
        Assert.That(load.TryGetProgress(), Is.Null);
        Assert.That(GameEngine.Engine.Orders.EntityActionProgress.TryGet(load, scene.Now), Is.Null);
        var log = Scene.Log(scene.Ship);
        Assert.That(log.Count(l => l.Contains("Waiting for stock: Stainless Steel in production")), Is.EqualTo(1));
        Assert.That(log.Exists(l => l.Contains("at Colony")), Is.True);
        load.Execute(scene.Now);
        Assert.That(Scene.Log(scene.Ship).Count(l => l.Contains("Waiting for stock")), Is.EqualTo(1), "logs once per wait episode");

        scene.AddStock(10);
        load.Execute(scene.Now);
        Assert.That(load.IsWaiting, Is.False);
        Assert.That(load.Status, Is.EqualTo(ActionStatus.Running), load.FailureMessage);
        Scene.Drain(scene.Source, scene.Ship);
        Assert.That(load.PollFinished(), Is.True);
        Assert.That(load.Status, Is.Not.EqualTo(ActionStatus.Failed), load.FailureMessage);
        if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(shipCargoStorageDB.GetUnitsStored(scene.Steel, false), Is.EqualTo(10));
    }

    [Test]
    public void InProduction_JobRemovedWithoutStock_FailsOnRecheck()
    {
        var scene = Scene.Build(hold: 20, stock: 0);
        scene.QueueProduction(10);
        var load = scene.QueueLoad(10);
        load.Execute(scene.Now);
        Assert.That(load.IsWaiting, Is.True);

        scene.ClearProduction();
        load.Execute(scene.Now);

        Assert.That(load.Status, Is.EqualTo(ActionStatus.Failed), load.FailureMessage);
        Assert.That(load.IsWaiting, Is.False);
        Assert.That(load.FailureMessage, Does.Contain("not in stock"));
        Assert.That(load.FailureMessage, Does.Contain("not in production"));
        if (!scene.Source.TryGetDataBlob<CargoStorageDB>(out var sourceCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(sourceCargoStorageDB.EscroItems, Is.Empty);
        if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.EscroItems, Is.Empty);
    }

    [Test]
    public void CancelWhileWaiting_CleansEscrow()
    {
        var scene = Scene.Build(hold: 20, stock: 0);
        scene.QueueProduction(10);
        var load = scene.QueueLoad(10);
        load.Execute(scene.Now);
        Assert.That(load.IsWaiting, Is.True);

        GoalCancel.CancelLine(scene.Ship, load, scene.Now);

        if (!scene.Ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB.ActionList.OfType<LoadGoodsAction>(), Is.Empty);
        if (!scene.Source.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.EscroItems, Is.Empty);
        if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB2.EscroItems, Is.Empty);
    }

    [Test]
    public void PartialStock_InProduction_LoadsWhatIsThere_AndWaitsForTheRest()
    {
        var scene = Scene.Build(hold: 20, stock: 3);
        scene.QueueProduction(10);
        var load = scene.QueueLoad(10);

        load.Execute(scene.Now);
        Assert.That(load.IsWaiting, Is.False, "a transfer of the 3 on hand should have started");
        Scene.Drain(scene.Source, scene.Ship);
        Assert.That(load.PollFinished(), Is.False);
        // IsFinished itself should have entered the wait for the remaining 7.

        Assert.That(load.IsWaiting, Is.True, load.StatusText);
        Assert.That(load.StatusText, Is.EqualTo("Waiting for stock: Stainless Steel in production"));
        if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.GetUnitsStored(scene.Steel, false), Is.EqualTo(3));
        Assert.That(Scene.Log(scene.Ship).Count(l => l.Contains("Waiting for stock")), Is.EqualTo(1));

        scene.AddStock(7);
        load.Execute(scene.Now);
        Scene.Drain(scene.Source, scene.Ship);
        Assert.That(load.PollFinished(), Is.True);
        if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB2.GetUnitsStored(scene.Steel, false), Is.EqualTo(10));
    }

    [Test]
    public void PartialStock_NotInProduction_LoadsWhatIsThere_AndCompletes()
    {
        var scene = Scene.Build(hold: 20, stock: 3);
        var load = scene.QueueLoad(10);

        load.Execute(scene.Now);
        Scene.Drain(scene.Source, scene.Ship);
        Assert.That(load.PollFinished(), Is.True);
        Assert.That(load.Status, Is.Not.EqualTo(ActionStatus.Failed), load.FailureMessage);
        Assert.That(load.IsWaiting, Is.False);
        if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.GetUnitsStored(scene.Steel, false), Is.EqualTo(3));
    }

    [Test]
    public void WaitingAction_SurvivesSaveAndLoad()
    {
        var scene = Scene.Build(hold: 20, stock: 0);
        scene.QueueProduction(10);
        var load = scene.QueueLoad(10);
        load.Execute(scene.Now);
        Assert.That(load.IsWaiting, Is.True);
        int shipId = scene.Ship.Id;

        string dir = Path.Combine("/tmp/pulsar4x-team/grokbuild/playtest-fixes", "load-wait-save");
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
        var again = actionQueueDB.ActionList.OfType<LoadGoodsAction>().Single();
        Assert.That(again.IsValidCommand(loaded), Is.True);
        again.Rehydrate(loaded);
        Assert.That(again.IsWaiting, Is.True);
        Assert.That(again.StatusText, Is.EqualTo("Waiting for stock: Stainless Steel in production"));
        Assert.That(again.TryGetProgress(), Is.Null);
        Assert.That(again.Status, Is.EqualTo(ActionStatus.Running));
        Assert.That(again.PollFinished(), Is.False);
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

        public static Scene Build(int hold, long stock)
        {
            var modLoader = new ModLoader();
            var store = new ModDataStore();
            modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
            modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
            var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);

            var faction = FactionFactory.CreateFaction(game, "Haulers");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            info.Data.Unlock("stainless-steel");
            info.Data.Unlock("iron");
            var steel = info.Data.CargoGoods.GetAny("stainless-steel");
            Assert.That(steel, Is.Not.Null);
            info.IndustryDesigns["stainless-steel"] = (IConstructableDesign)steel!;

            var system = new StarSystem();
            system.Initialize(game, "Goods", -1);
            var star = Entity.Create();
            system.AddEntity(star, new List<BaseDataBlob>
            {
                new PositionDB(0, 0, 0),
                MassVolumeDB.NewFromMassAndRadius_m(1.989e30, 6.96342e8),
            });

            var scene = new Scene
            {
                Game = game,
                System = system,
                Faction = faction,
                Star = star,
                Steel = steel!,
            };
            var at = new Vector3(1.496e11, 0, 0);
            scene.Source = scene.Colony(at, stock);
            scene.Ship = scene.ShipAt(at, hold);
            if (!scene.Source.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            cargoStorageDB.TransferRangeDv_mps = 1e12;
            if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            cargoStorageDB2.TransferRangeDv_mps = 1e12;
            return scene;
        }

        public LoadGoodsAction QueueLoad(long units)
        {
            var result = new CommandTranslator(Game).Translate(
                Faction, Ship, new LoadGoodsCommand(Ship.Id, Source.Id, new[] { new CargoTransferItem(Steel.ID, units) }));
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            if (!Ship.TryGetDataBlob<ActionQueueDB>(out var shipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            var load = shipActionQueueDB.ActionList.OfType<LoadGoodsAction>().Single();
            Assert.That(load.IsValidCommand(Game), Is.True);
            return load;
        }

        public void QueueProduction(ushort units)
        {
            if (!Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            if (!info.IndustryDesigns.ContainsKey("stainless-steel"))
                info.IndustryDesigns["stainless-steel"] = (IConstructableDesign)Steel;
            var job = new IndustryJob(info, "stainless-steel") { NumberOrdered = units };
            if (!Source.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            industryAbilityDB.ProductionLines[LineId].Jobs.Add(job);
        }

        public void ClearProduction()
        {
            if (!Source.TryGetDataBlob<IndustryAbilityDB>(out var sourceIndustryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            sourceIndustryAbilityDB.ProductionLines[LineId].Jobs.Clear();
        }

        public void AddStock(long units)
        {
            if (!Source.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            Assert.That(cargoStorageDB.AddCargoByUnit(Steel, units), Is.EqualTo(units));
        }

        Entity ShipAt(Vector3 at, int holdUnits)
        {
            double hold = Math.Max(Steel.VolumePerUnit, 1) * (holdUnits + 0.5);
            var ship = Entity.Create(Faction.Id);
            System.AddEntity(ship, new List<BaseDataBlob>
            {
                new ShipInfoDB { CommanderID = -1 },
                new CargoStorageDB(Steel.CargoTypeID, hold),
                new PositionDB(at, Star),
                new ActionQueueDB(),
                new WarpAbilityDB { MaxSpeed = 1e9 },
                new NewtonThrustAbilityDB("iron"),
                new NewtonMoveDB(Star, Vector3.Zero),
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
            });
            return ship;
        }

        Entity Colony(Vector3 at, long stock)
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
            => (entity.TryGetDataBlob<ShipLogDB>(out var shipLogDB) ? shipLogDB : throw new KeyNotFoundException(nameof(ShipLogDB))).Entries.Select(entry => entry.Text).ToList();

        public static void Drain(params Entity[] holders)
        {
            CargoTransferDB? blob = null;
            foreach (var holder in holders)
            {
                if (!holder.TryGetDataBlob<CargoStorageDB>(out var holderCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                holderCargoStorageDB.TransferRate = 1_000_000;
                if (blob == null && holder.TryGetDataBlob<CargoTransferDB>(out var found))
                    blob = found;
            }
            Assert.That(blob, Is.Not.Null, "no cargo transfer was started");
            var processor = new CargoTransferProcessor();
            for (int i = 0; i < 8; i++)
            {
                processor.ProcessEntity(blob!, 10);
                if (Empty(blob!))
                    return;
            }
            Assert.That(Empty(blob!), Is.True, "transfer escrow did not clear");
        }

        static bool Empty(CargoTransferDB blob)
        {
            foreach (var tup in blob.TransferData!.EscroHeldInPrimary)
            {
                if (tup.count > 0)
                    return false;
            }
            foreach (var tup in blob.TransferData.EscroHeldInSecondary)
            {
                if (tup.count > 0)
                    return false;
            }
            return true;
        }
    }
}
