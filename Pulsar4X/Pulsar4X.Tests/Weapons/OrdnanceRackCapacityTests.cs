using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// The ordnance rack (<c>ordnance-cargo-hold</c>) stows missiles by their volume in m^3. Each tonne of rack stows
    /// 1 m^3 of missiles in 2 m^3 of rack, so a 2.5 t rack holds dozens of stock missiles, and the Sol Flashpoint
    /// warships start with every missile their launchers are given.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class OrdnanceRackCapacityTests
    {
        static ModDataStore _store = null!;
        static Entity _faction = null!;
        static FactionDataStore _data = null!;

        [OneTimeSetUp]
        public void Load()
        {
            _store = new ModDataStore();
            new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
            new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);
            var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
            _faction = FactionFactory.CreateBasicFaction(game, "Racks", "RK", 0);
            if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            _data = factionInfoDB.Data;
        }

        static ComponentDesign Stock(string designId)
        {
            var blueprint = _store.ComponentDesigns[designId];
            _data.Unlock(blueprint.TemplateId);
            ComponentDesigner.StartResearched = true;
            try { return ComponentDesignFromJson.Create(_faction, _data, blueprint); }
            finally { ComponentDesigner.StartResearched = false; }
        }

        static double Capacity(ComponentDesign rack)
        {
            Assert.That(rack.TryGetAttribute<CargoStorageAtb>(out var store), Is.True);
            Assert.That(store.StoreTypeID, Is.EqualTo("ordnance-storage"));
            return store.MaxVolume;
        }

        [Test]
        public void StockRack_2_5t_HoldsDozensOfStockMissiles_AndIsTwiceItsCapacityInVolume()
        {
            var rack = Stock("default-design-ordnance-rack-2.5t");
            if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var missile = new OrdnanceDesign(factionFactionInfoDB, "Stock Missile", 20, new List<(ComponentDesign, int)>
            {
                (Stock("default-design-missile-srb"), 1),
                (Stock("default-design-prox-frag-5kg"), 1),
                (Stock("default-design-missle-sensors"), 1),
            }, "rack-test-stock-missile", true);

            double capacity = Capacity(rack);
            int fits = (int)(capacity / missile.VolumePerUnit);
            TestContext.Out.WriteLine($"rack {rack.MassPerUnit} kg, {capacity:0.###} m^3 stowage, {rack.VolumePerUnit:0.###} m^3; missile {missile.VolumePerUnit:0.#####} m^3; fits {fits}");

            Assert.That(capacity, Is.EqualTo(rack.MassPerUnit / 1000.0).Within(0.01), "1 m^3 of missiles per tonne of rack");
            Assert.That(rack.VolumePerUnit, Is.EqualTo(capacity * 2).Within(1e-6), "missiles fill half the rack");
            Assert.That(fits, Is.InRange(24, 144), "a 2.5 t rack holds dozens of 25 kg missiles");
        }

        [Test]
        public void ExpanseWarships_StartWithEveryMissile_AndRoomToSpare()
        {
            var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
            var ships = created.System.GetAllEntitiesWithDataBlob<ShipInfoDB>()
                .Where(s => ExpanseFlashpointStart.Sides.Any(side => side.Name == (created.Game.Factions[s.FactionOwnerID].TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName))
                .ToList();
            int armed = 0;
            foreach (var ship in ships)
            {
                if (!ship.TryGetDataBlob<NameDB>(out var shipNameDB)) throw new KeyNotFoundException(nameof(NameDB));
                string name = shipNameDB.DefaultName;
                if (!created.Game.Factions[ship.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                var side = ExpanseFlashpointStart.Sides.Single(s => s.Name == (created.Game.Factions[ship.FactionOwnerID].TryGetDataBlob<NameDB>(out var nameDB2) ? nameDB2 : throw new KeyNotFoundException(nameof(NameDB))).DefaultName);
                if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
                var launchers = componentInstancesDB.AllComponents.Values
                    .Where(c => ExpanseFlashpointStart.Loadouts.ContainsKey(c.Design.UniqueID)).ToList();
                if (launchers.Count == 0)
                    continue;
                armed++;

                if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                var store = cargoStorageDB.TypeStores["ordnance-storage"];
                TestContext.Out.WriteLine($"{name}: {store.MaxVolume - store.FreeVolume:0.##} of {store.MaxVolume:0.##} m^3 ordnance");
                foreach (var byKind in launchers.GroupBy(l => ExpanseFlashpointStart.Loadouts[l.Design.UniqueID]))
                {
                    var design = info.MissileDesigns[ExpanseFlashpointStart.OrdnanceId(side, byKind.Key)];
                    long expected = byKind.Key == ExpanseFlashpointStart.Interceptor
                        ? ExpanseFlashpointStart.InterceptorStock[(ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID]
                        : byKind.Count() * ExpanseFlashpointStart.MissilesPerLauncher;
                    if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                    Assert.That(shipCargoStorageDB.GetUnitsStored(design, false), Is.EqualTo(expected), $"{name} {design.Name}");
                }
                Assert.That(store.FreeVolume, Is.GreaterThanOrEqualTo(store.MaxVolume * 0.15), $"{name} has room to spare");
            }
            Assert.That(armed, Is.GreaterThan(9), "task forces and home fleets");
        }
    }
}
