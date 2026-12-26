using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// The ship summary's storage list dropped no row for an item emptied out of the hold: the transfer escrow left the
    /// item's entry at 0 units, and the projection listed it.
    /// </summary>
    [TestFixture]
    public class ZeroStorageRowsTests : ApiTestBase
    {
        private Mineral _mineral = null!;

        private Mineral FactionMineral(PlayerSession session)
        {
            if (!_game.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionInfoDB.Data;
            var mineral = data.LockedCargoGoods.GetMineralsList().First();
            data.Unlock(mineral.UniqueID);
            return mineral;
        }

        private Entity MakeStorageEntity(PlayerSession session, string name, double positionX, double maxVolume)
        {
            var star = _game.Systems[0].GetFirstEntityWithDataBlob<StarInfoDB>();
            var storage = new CargoStorageDB(_mineral.CargoTypeID, maxVolume)
            {
                TransferRate = 100,
                TransferRangeDv_mps = 1000,
            };
            var entity = Entity.Create(session.FactionId);
            _game.Systems[0].AddEntity(entity, new List<BaseDataBlob>
            {
                storage,
                new PositionDB { AbsolutePosition = new Vector3(positionX, 0, 0) },
                new MassVolumeDB { MassDry = 10000 },
                new OrbitDB(star),
                new NameDB(name, session.FactionId, name),
                new ActionQueueDB(),
            });
            return entity;
        }

        private CargoItemView? Row(Entity entity, PlayerSession session)
        {
            var view = _projector.ProjectEntity(entity, session.FactionId).GetView<CargoStorageView>();
            return view!.Stores.SelectMany(s => s.Items).SingleOrDefault(i => i.Id == _mineral.ID);
        }

        [Test]
        public void Unloading_a_whole_item_drops_its_row_once_the_transfer_is_done()
        {
            var session = Connect();
            _mineral = FactionMineral(session);
            var station = MakeStorageEntity(session, "Station", 1000000, 10000);
            var ship = MakeStorageEntity(session, "Ship", 1000100, 5000);
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            shipStore.AddCargoByUnit(_mineral, 40);

            var result = _server.SubmitCommand(session, new TransferCargoCommand(
                ship.Id, station.Id, new[] { new CargoTransferItem(_mineral.ID, 40) }));
            Assert.That(result.Accepted, Is.True, result.RejectionReason);

            // In transit the row stays, all of it in escrow.
            var inTransit = Row(ship, session);
            Assert.That(inTransit, Is.Not.Null, "expected the item still listed while its units are in transfer");
            Assert.That(inTransit!.Units, Is.EqualTo(0));
            Assert.That(inTransit.UnitsInEscrow, Is.EqualTo(40));

            _server.SetTimeControl(session,
                new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromDays(1)));

            if (!station.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            Assert.That(cargoStorageDB.GetUnitsStored(_mineral, false), Is.EqualTo(40));
            Assert.That(Row(ship, session), Is.Null, "an emptied item must not be listed at 0");
            var type = shipStore.TypeStores[_mineral.CargoTypeID];
            Assert.That(type.CurrentStoreInUnits.ContainsKey(_mineral.ID), Is.False, "the emptied entry should be removed");
            Assert.That(type.FreeVolume, Is.EqualTo(type.MaxVolume).Within(1e-6));
            Assert.That(shipStore.TotalStoredMass, Is.EqualTo(0).Within(1e-6));
        }

        [Test]
        public void Using_up_an_item_drops_its_row()
        {
            var session = Connect();
            _mineral = FactionMineral(session);
            var ship = MakeStorageEntity(session, "Ship", 1000100, 5000);
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            shipStore.AddCargoByUnit(_mineral, 40);

            shipStore.AddCargoByUnit(_mineral, -15);
            shipStore.RemoveCargoByUnit(_mineral, 25);

            Assert.That(Row(ship, session), Is.Null);
            Assert.That(shipStore.TypeStores[_mineral.CargoTypeID].CurrentStoreInUnits.ContainsKey(_mineral.ID), Is.False);
        }

        [Test]
        public void Loading_into_a_full_hold_lists_nothing()
        {
            var session = Connect();
            _mineral = FactionMineral(session);
            var ship = MakeStorageEntity(session, "Ship", 1000100, _mineral.VolumePerUnit * 0.5);

            if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            Assert.That(shipCargoStorageDB.AddCargoByUnit(_mineral, 10), Is.EqualTo(0));

            Assert.That(Row(ship, session), Is.Null);
        }
    }
}
