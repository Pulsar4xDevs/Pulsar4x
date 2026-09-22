using System;
using System.Linq;
using System.Numerics;
using GameEngine.Damage;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;
using Vector3 = Pulsar4X.Orbital.Vector3;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// Wall-clock of <see cref="DamagePhysicsSim.PhysicsLoop"/> against a Freighter damage map,
    /// once with a kinetic particle and once with a laser — same fire path as DamageViewerWindow.
    /// </summary>
    [TestFixture]
    public class DamagePhysicsLoopTimingTests
    {
        const string FreighterId = "default-ship-design-freighter";
        private Game _game;
        private Entity _faction;
        private Entity _sol;
        private ShipDesign _freighter;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            var modLoader = new ModLoader();
            var modData = new ModDataStore();
            modLoader.LoadModManifest("Data/basemod/modInfo.json", modData);
            _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, modData);

            _faction = FactionFactory.CreateFaction(_game, "Timing");
            UnlockAll(_faction.GetDataBlob<FactionInfoDB>().Data);

            var sys = new StarSystem();
            sys.Initialize(_game, "TimingSys", -1);
            _sol = TestingUtilities.BasicSol(sys);

            var data = _faction.GetDataBlob<FactionInfoDB>().Data;
            Assert.That(_game.StartingGameData.ShipDesigns.ContainsKey(FreighterId),
                "expected Freighter blueprint in basemod");

            ComponentDesigner.StartResearched = true;
            var blueprint = _game.StartingGameData.ShipDesigns[FreighterId];
            foreach (var component in blueprint.Components)
            {
                var id = component.Id;
                if (!_game.StartingGameData.ComponentDesigns.ContainsKey(id))
                    Assert.Fail($"freighter component '{id}' missing from mod ComponentDesigns");
                if (!_faction.GetDataBlob<FactionInfoDB>().InternalComponentDesigns.ContainsKey(id))
                    ComponentDesignFromJson.Create(_faction, data, _game.StartingGameData.ComponentDesigns[id]);
            }
            _freighter = ShipDesignFromJson.Create(_faction, data, blueprint);
            ComponentDesigner.StartResearched = false;
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            ComponentDesigner.StartResearched = false;
        }

        [Test]
        [Timeout(180000)]
        public void ParticleHit_Freighter_RecordsPhysicsLoopTime()
        {
            var map = MakeFreighterMap();
            FireParticle(map);

            DamagePhysicsSim.PhysicsLoop(map);

            TestContext.WriteLine(
                $"Freighter particle PhysicsLoop {DamagePhysicsSim.LastLoopElapsed.TotalMilliseconds:F2} ms " +
                $"({map.Width}x{map.Height}, sim {map.RunTime})");
            Assert.That(DamagePhysicsSim.LastLoopElapsed, Is.GreaterThan(TimeSpan.Zero));
        }

        [Test]
        [Timeout(180000)]
        public void LaserHit_Freighter_RecordsPhysicsLoopTime()
        {
            var map = MakeFreighterMap();
            FireLaser(map);

            DamagePhysicsSim.PhysicsLoop(map);

            TestContext.WriteLine(
                $"Freighter laser PhysicsLoop {DamagePhysicsSim.LastLoopElapsed.TotalMilliseconds:F2} ms " +
                $"({map.Width}x{map.Height}, sim {map.RunTime})");
            Assert.That(DamagePhysicsSim.LastLoopElapsed, Is.GreaterThan(TimeSpan.Zero));
        }

        DamageMap MakeFreighterMap()
        {
            var ship = ShipFactory.CreateShip(_freighter, _faction, _sol, "Timing Freighter");
            var map = new DamageMap(ship, _freighter);
            Assert.That(map.Width, Is.GreaterThan(0));
            Assert.That(map.Height, Is.GreaterThan(0));
            return map;
        }

        static void FireParticle(DamageMap map)
        {
            var mat = new ParticleMaterial
            {
                TensileStrength = 110,
                Elasticity = 0.5f,
                ThermalCapacity = 900,
                ThermalConductivity = 237,
                MeltingZeroPoint = 933.47f,
                TriplePoint = new PhasePoint(0.00001f, 933.47f),
                CriticalPoint = new PhasePoint(1150, 7500),
                Density = 7874
            };
            int y = Math.Max(0, map.Height / 2);
            var projectile = new DamageMap(-2, y, new Vector2(5000, 0), 3, 3, mat);
            map.MergeAndResize(projectile);
        }

        void FireLaser(DamageMap map)
        {
            var ship = ShipFactory.CreateShip(_freighter, _faction, _sol, "Laser Target");
            var beam = new BeamInfoDB(0, ship, true, 10000)
            {
                VelocityVector = new Vector3(2.998e8, 0, 0),
                Frequency = 700,
                Energy = 10000,
            };
            int y = Math.Max(0, map.Height / 2);
            var projectile = new DamageMap(0, y, beam, 30f);
            map.MergeAndResize(projectile);
        }

        static void UnlockAll(FactionDataStore data)
        {
            foreach (var id in data.LockedComponentTemplates.Keys.ToList())
                data.Unlock(id);
            foreach (var id in data.LockedArmor.Keys.ToList())
                data.Unlock(id);
            foreach (var id in data.LockedCargoTypes.Keys.ToList())
                data.Unlock(id);
            foreach (var id in data.LockedTechs.Keys.ToList())
                data.Unlock(id);
            foreach (var uniqueId in data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
                data.Unlock(uniqueId);
        }
    }
}
