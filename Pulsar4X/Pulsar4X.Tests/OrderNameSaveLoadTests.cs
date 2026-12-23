using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.JumpPoints;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

[TestFixture]
public class OrderNameSaveLoadTests
{
    [Test]
    public void QueuedOrderNames_SurviveSaveAndLoad()
    {
        var scene = Scene.Build();
        var now = scene.Ship.StarSysDateTime;
        var items = new List<(ICargoable, long)> { (scene.Iron, 5) };
        var (transfer, secondary) = CargoTransferOrder.CreateLoadPair(
            scene.Faction.Id, scene.Ship, scene.Colony, items);
        var wait = WaitOrder.UntilDate(scene.Ship, now + TimeSpan.FromDays(2));
        var load = LoadGoodsAction.Create(
            scene.Ship, scene.Colony.Id, 0,
            new[] { new MoveGoodsLine { ItemId = scene.Iron.ID, Requested = 5 } },
            plotDestination: false);
        var rename = new RenameAction
        {
            RequestingFactionGuid = scene.Faction.Id,
            EntityCommandingGuid = scene.Ship.Id,
            CreatedDate = now,
            ActionOnDate = now,
        };
        var jump = new JumpOrder
        {
            RequestingFactionGuid = scene.Faction.Id,
            EntityCommandingGuid = scene.Ship.Id,
            CreatedDate = now,
            ActionOnDate = now,
        };
        var transit = new ShipJumpAction
        {
            RequestingFactionGuid = scene.Faction.Id,
            EntityCommandingGuid = scene.Ship.Id,
            CreatedDate = now,
            ActionOnDate = now,
        };
        var launch = new LaunchShipAction
        {
            RequestingFactionGuid = scene.Faction.Id,
            EntityCommandingGuid = scene.Ship.Id,
            CreatedDate = now,
            ActionOnDate = now,
        };
        var weapons = new SetWeaponsFireControlOrder
        {
            RequestingFactionGuid = scene.Faction.Id,
            EntityCommandingGuid = scene.Ship.Id,
            CreatedDate = now,
            ActionOnDate = now,
        };
        var industry = IndustryOrder2.CreateCancelJobOrder(
            scene.Faction.Id, scene.Colony, "line", "job");
        var refuel = new RefuelAction
        {
            RequestingFactionGuid = scene.Faction.Id,
            EntityCommandingGuid = scene.Ship.Id,
            CreatedDate = now,
            ActionOnDate = now,
        };

        if (!scene.Ship.TryGetDataBlob<ActionQueueDB>(out var shipQueue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        foreach (var action in new EntityAction[] { transfer, wait, load, rename, jump, transit, launch, weapons, refuel })
            shipQueue.ActionList.Add(action);
        if (!scene.Colony.TryGetDataBlob<ActionQueueDB>(out var colonyQueue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        colonyQueue.ActionList.Add(secondary);
        colonyQueue.ActionList.Add(industry);

        AssertNames(scene.Ship, scene.Colony, "before save");

        int shipId = scene.Ship.Id;
        int colonyId = scene.Colony.Id;
        string json = Game.Save(scene.Game);
        var loaded = Game.Load(json);

        Entity? ship = null, colony = null!;
        foreach (var sys in loaded.Systems)
        {
            if (ship == null)
                sys.TryGetEntityById(shipId, out ship);
            if (colony == null)
                sys.TryGetEntityById(colonyId, out colony);
        }
        Assert.That(ship, Is.Not.Null);
        Assert.That(colony, Is.Not.Null);
        AssertNames(ship!, colony!, "after load");
    }

    static void AssertNames(Entity ship, Entity colony, string when)
    {
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var shipOrders = actionQueueDB.ActionList;
        Assert.That(NameOf<CargoTransferOrder>(shipOrders), Is.EqualTo("Cargo Transfer"), when);
        Assert.That(NameOf<WaitOrder>(shipOrders), Is.EqualTo("Wait"), when);
        Assert.That(NameOf<LoadGoodsAction>(shipOrders), Is.EqualTo("Load goods"), when);
        Assert.That(NameOf<RenameAction>(shipOrders), Is.EqualTo("Rename"), when);
        Assert.That(DetailsOf<RenameAction>(shipOrders), Is.EqualTo("Renames This Entity"), when);
        Assert.That(NameOf<JumpOrder>(shipOrders), Is.EqualTo("Jump fleet through gate"), when);
        Assert.That(DetailsOf<JumpOrder>(shipOrders), Is.EqualTo("Warp fleet to jump gate and transit"), when);
        Assert.That(NameOf<ShipJumpAction>(shipOrders), Is.EqualTo("Transit jump gate"), when);
        Assert.That(DetailsOf<ShipJumpAction>(shipOrders), Is.EqualTo("Transit through the jump gate"), when);
        Assert.That(NameOf<LaunchShipAction>(shipOrders), Is.EqualTo("Launch Ship"), when);
        Assert.That(DetailsOf<LaunchShipAction>(shipOrders), Is.EqualTo(""), when);
        Assert.That(NameOf<SetWeaponsFireControlOrder>(shipOrders), Is.EqualTo("Fire Control Set Weapons"), when);
        var refuel = shipOrders.OfType<RefuelAction>().Single();
        Assert.That(refuel.Name, Is.EqualTo("Refuel"), when);
        Assert.That(refuel.ActionLanes, Is.EqualTo(
            EntityAction.ActionLaneTypes.InteractWithSelf | EntityAction.ActionLaneTypes.InteractWithEntitySameFleet), when);

        if (!colony.TryGetDataBlob<ActionQueueDB>(out var colonyActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var colonyOrders = colonyActionQueueDB.ActionList;
        Assert.That(NameOf<CargoTransferOrder>(colonyOrders), Is.EqualTo("Cargo Transfer"), when);
        Assert.That(NameOf<IndustryOrder2>(colonyOrders), Is.EqualTo("Industry: CancelJob"), when);
        Assert.That(DetailsOf<IndustryOrder2>(colonyOrders), Is.EqualTo("Instant"), when);
    }

    static string NameOf<T>(IEnumerable<EntityAction> orders) where T : EntityAction
        => orders.OfType<T>().Single().Name;

    static string DetailsOf<T>(IEnumerable<EntityAction> orders) where T : EntityAction
        => orders.OfType<T>().Single().Details;

    sealed class Scene
    {
        public Game Game = null!;
        public Entity Faction = null!;
        public Entity Ship = null!;
        public Entity Colony = null!;
        public ICargoable Iron = null!;

        public static Scene Build()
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

            var system = new StarSystem();
            system.Initialize(game, "Names", -1);
            var star = Entity.Create();
            system.AddEntity(star, new List<BaseDataBlob>
            {
                new PositionDB(0, 0, 0),
                MassVolumeDB.NewFromMassAndRadius_m(1.989e30, 6.96342e8),
            });
            var at = new Vector3(1.496e11, 0, 0);
            var colony = Entity.Create(faction.Id);
            var cargo = new CargoStorageDB("general-storage", 100000);
            var planet = Entity.Create();
            system.AddEntity(planet, new List<BaseDataBlob>
            {
                new NameDB("Body"),
                new SystemBodyInfoDB { LengthOfDay = TimeSpan.Zero },
                new PositionDB(at, star),
                MassVolumeDB.NewFromMassAndRadius_m(1e24, 6e6),
            });
            system.AddEntity(colony, new List<BaseDataBlob>
            {
                new NameDB("Colony"),
                new ColonyInfoDB { PlanetEntity = planet },
                cargo,
                new PositionDB(at, star),
                MassVolumeDB.NewFromMassAndRadius_m(1e24, 6e6),
                new ActionQueueDB(),
            });
            Assert.That(cargo.AddCargoByUnit(iron!, 20), Is.EqualTo(20));
            cargo.TransferRangeDv_mps = 1e12;

            var ship = Entity.Create(faction.Id);
            system.AddEntity(ship, new List<BaseDataBlob>
            {
                new ShipInfoDB { CommanderID = -1 },
                new NameDB("Ship"),
                new CargoStorageDB("general-storage", 1000),
                new PositionDB(at, star),
                new ActionQueueDB(),
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
            });
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            cargoStorageDB.TransferRangeDv_mps = 1e12;

            return new Scene { Game = game, Faction = faction, Ship = ship, Colony = colony, Iron = iron! };
        }
    }
}
