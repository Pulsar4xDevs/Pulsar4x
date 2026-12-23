using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.DataStructures;
using Pulsar4X.GeoSurveys;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests
{
    public class CommanderSkillsTests
    {
        private static readonly Game Game = InitializeGame();
        private StarSystem _sys = null!;

        static Game InitializeGame()
        {
            var modLoader = new ModLoader();
            var modDataStore = new ModDataStore();
            modLoader.LoadModManifest("Data/basemod/modInfo.json", modDataStore);
            modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", modDataStore);
            var game = new Game(new NewGameSettings(), modDataStore);
            game.Settings.EnforceSingleThread = true;
            return game;
        }

        [SetUp]
        public void SetUp()
        {
            foreach (var sys in Game.Systems)
                sys.SetActivityStateInternal(SystemActivityState.Stasis);
            _sys = new StarSystem();
            _sys.Initialize(Game, "Sol", -1);
        }

        [Test]
        public void RelayDelay_NoCommander_IsDefault()
        {
            var ship = BareShip();
            Assert.AreEqual(CommanderSkills.DefaultRelayDelay, CommanderSkills.RelayDelay(ship));
            Assert.AreEqual(CommanderSkills.DefaultRecheckInterval, CommanderSkills.RecheckInterval(ship));
        }

        [Test]
        public void RelayDelay_HighCommandSkill_IsShorter()
        {
            var (ship, db) = ShipWithCommander();
            db.ExperienceCap = 100;
            CommanderSkills.Grant(db, SkillDomain.Command, 100);

            var delay = CommanderSkills.RelayDelay(ship);
            Assert.Less(delay, CommanderSkills.DefaultRelayDelay);
            Assert.AreEqual(TimeSpan.FromTicks(CommanderSkills.DefaultRelayDelay.Ticks / 2), delay);

            var recheck = CommanderSkills.RecheckInterval(ship);
            Assert.Greater(recheck, CommanderSkills.DefaultRecheckInterval);
        }

        [Test]
        public void GrantForCompleted_MoveTo_IsNav_Survey_IsSurvey_Fleet_IsCommand()
        {
            var (ship, db) = ShipWithCommander();
            var fleet = FleetFactory.Create(_sys, ship.FactionOwnerID, "flotilla");
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.FlagShipID = ship.Id;

            var move = new Goal(GoalType.MoveTo) { Status = GoalStatus.Completed };
            CommanderSkills.GrantForCompleted(ship, move);
            Assert.AreEqual(1, CommanderSkills.Get(db, SkillDomain.Nav));
            Assert.AreEqual(0, CommanderSkills.Get(db, SkillDomain.Survey));
            Assert.AreEqual(0, CommanderSkills.Get(db, SkillDomain.Command));

            var survey = new Goal(GoalType.ServeyBodies) { Status = GoalStatus.Completed };
            CommanderSkills.GrantForCompleted(ship, survey);
            Assert.AreEqual(1, CommanderSkills.Get(db, SkillDomain.Survey));
            Assert.AreEqual(1, CommanderSkills.Get(db, SkillDomain.Nav));

            var fleetGoal = new Goal(GoalType.ServeyBodies) { Status = GoalStatus.Completed };
            CommanderSkills.GrantForCompleted(fleet, fleetGoal);
            Assert.AreEqual(1, CommanderSkills.Get(db, SkillDomain.Command));
            Assert.AreEqual(1, CommanderSkills.Get(db, SkillDomain.Survey));
        }

        [Test]
        public void DomainOf_BootstrapColony_IsIndustry()
        {
            Assert.AreEqual(SkillDomain.Industry, SkillDomains.DomainOf(GoalType.BootstrapColony, false));
            Assert.IsNull(SkillDomains.DomainOf(GoalType.BootstrapColony, true));
            Assert.IsNotEmpty(SkillDomains.Effect(SkillDomain.Industry));
        }

        [Test]
        public void GrantForCompleted_Bootstrap_IsIndustry_OnlyWhenCompleted()
        {
            var (ship, db) = ShipWithCommander();

            CommanderSkills.GrantForCompleted(ship, new Goal(GoalType.BootstrapColony) { Status = GoalStatus.Active });
            Assert.AreEqual(0, CommanderSkills.Get(db, SkillDomain.Industry));

            CommanderSkills.GrantForCompleted(ship, new Goal(GoalType.BootstrapColony) { Status = GoalStatus.Completed });
            Assert.AreEqual(1, CommanderSkills.Get(db, SkillDomain.Industry));
            Assert.AreEqual(0, CommanderSkills.Get(db, SkillDomain.Nav));
            Assert.AreEqual(0, CommanderSkills.Get(db, SkillDomain.Command));
            Assert.AreEqual(1, db.Experience);
        }

        [Test]
        public void Effect_IndustryAndTrade_AreListed()
        {
            Assert.IsNotEmpty(SkillDomains.Effect(SkillDomain.Industry));
            Assert.IsNotEmpty(SkillDomains.Effect(SkillDomain.Trade));
            Assert.That(SkillDomains.TryParse("Construction", out var alias), Is.True);
            Assert.AreEqual(SkillDomain.Industry, alias);
            Assert.That(SkillDomains.TryParse("Industry", out var industry), Is.True);
            Assert.AreEqual(SkillDomain.Industry, industry);
        }

        [Test]
        public void Skills_SaveAndLoad_MapsConstructionToIndustry()
        {
            var settings = new JsonSerializerSettings
            {
                PreserveReferencesHandling = PreserveReferencesHandling.Objects,
                TypeNameHandling = TypeNameHandling.Objects,
                ContractResolver = new NonPublicResolver(),
            };
            var db = new CommanderDB("Ada", 1, CommanderTypes.Civilian) { ExperienceCap = 100 };
            CommanderSkills.Grant(db, SkillDomain.Industry, 12);
            CommanderSkills.Grant(db, SkillDomain.Nav, 3);
            string json = JsonConvert.SerializeObject(db, settings);
            Assert.That(json, Does.Contain("Industry"));
            Assert.That(json, Does.Not.Contain("Construction"));

            var loaded = JsonConvert.DeserializeObject<CommanderDB>(json, settings)!;
            Assert.AreEqual(12, CommanderSkills.Get(loaded, SkillDomain.Industry));
            Assert.AreEqual(3, CommanderSkills.Get(loaded, SkillDomain.Nav));
            Assert.AreEqual(15, loaded.Experience);

            const string oldSave = """
                {"Name":"Old","Rank":1,"Type":0,"Experience":12,"ExperienceCap":100,
                 "Skills":{"Construction":12,"Nav":3}}
                """;
            var loose = new JsonSerializerSettings { ContractResolver = new NonPublicResolver() };
            var fromOld = JsonConvert.DeserializeObject<CommanderDB>(oldSave, loose)!;
            Assert.AreEqual(12, CommanderSkills.Get(fromOld, SkillDomain.Industry));
            Assert.AreEqual(3, CommanderSkills.Get(fromOld, SkillDomain.Nav));
            Assert.That(fromOld.Skills.ContainsKey(SkillDomain.Industry), Is.True);
            Assert.That(fromOld.Skills.Count, Is.EqualTo(2));
        }


        [Test]
        public void SurveyRate_NoCommander_IsKitSpeed_CapSurvey_Doubles()
        {
            var ship = BareShip();
            Assert.AreEqual(100u, CommanderSkills.SurveyRate(100, ship));

            var (skilled, db) = ShipWithCommander();
            db.ExperienceCap = 100;
            CommanderSkills.Grant(db, SkillDomain.Survey, 100);
            Assert.AreEqual(200u, CommanderSkills.SurveyRate(100, skilled));
        }

        [Test]
        public void GeoSurveyTick_SurveySkill_ScalesPoints()
        {
            var (ship, db) = ShipWithCommander();
            db.ExperienceCap = 100;
            ship.SetDataBlob(new GeoSurveyAbilityDB { Speed = 100 });
            var body = SurveyBody(250);
            new GeoSurveyProcessor(ship, body).ProcessEntity(ship, _sys.StarSysDateTime);
            if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            Assert.AreEqual(150u, geoSurveyableDB.GeoSurveyStatus[ship.FactionOwnerID]);

            CommanderSkills.Grant(db, SkillDomain.Survey, 100);
            var body2 = SurveyBody(250);
            new GeoSurveyProcessor(ship, body2).ProcessEntity(ship, _sys.StarSysDateTime);
            if (!body2.TryGetDataBlob<GeoSurveyableDB>(out var body2GeoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            Assert.AreEqual(50u, body2GeoSurveyableDB.GeoSurveyStatus[ship.FactionOwnerID]);
        }

        [Test]
        public void GravSurveyTick_SurveySkill_ScalesPoints()
        {
            var (ship, db) = ShipWithCommander();
            db.ExperienceCap = 100;
            ParkTogether(ship, out var anomaly);
            ship.SetDataBlob(new JPSurveyAbilityDB { Speed = 100 });
            ship.SetDataBlob(new JPSurveyDB { TargetId = anomaly.Id });

            new JPSurveyProcessor().ProcessEntity(ship, 3600);
            if (!anomaly.TryGetDataBlob<JPSurveyableDB>(out var jPSurveyableDB)) throw new KeyNotFoundException(nameof(JPSurveyableDB));
            Assert.AreEqual(150u, jPSurveyableDB.SurveyPointsRemaining[ship.FactionOwnerID]);

            CommanderSkills.Grant(db, SkillDomain.Survey, 100);
            if (!anomaly.TryGetDataBlob<JPSurveyableDB>(out var anomalyJPSurveyableDB)) throw new KeyNotFoundException(nameof(JPSurveyableDB));
            anomalyJPSurveyableDB.SurveyPointsRemaining[ship.FactionOwnerID] = 250;
            new JPSurveyProcessor().ProcessEntity(ship, 3600);
            if (!anomaly.TryGetDataBlob<JPSurveyableDB>(out var jPSurveyableDB2)) throw new KeyNotFoundException(nameof(JPSurveyableDB));
            Assert.AreEqual(50u, jPSurveyableDB2.SurveyPointsRemaining[ship.FactionOwnerID]);
        }

        Entity SurveyBody(uint points)
        {
            var ent = Entity.Create();
            _sys.AddEntity(ent, new BaseDataBlob[]
            {
                new PositionDB(),
                new NameDB("body"),
                new GeoSurveyableDB { PointsRequired = points },
            });
            return ent;
        }

        void ParkTogether(Entity ship, out Entity anomaly)
        {
            anomaly = Entity.Create();
            var apos = new PositionDB();
            _sys.AddEntity(anomaly, new BaseDataBlob[]
            {
                apos,
                new NameDB("anomaly"),
                new JPSurveyableDB(250, new SafeDictionary<int, uint>(), 10_000_000),
            });
            if (!ship.TryGetDataBlob<PositionDB>(out var spos))
            {
                spos = new PositionDB();
                ship.SetDataBlob(spos);
            }
            spos.SetParent(anomaly);
            spos.RelativePosition = Vector3.Zero;
        }

        (Entity ship, CommanderDB db) ShipWithCommander()
        {
            var faction = FactionFactory.CreateFaction(Game, "cmd-" + Guid.NewGuid().ToString("N"));
            var db = CommanderFactory.CreateShipCaptain(Game);
            var commander = CommanderFactory.Create(_sys, faction.Id, db);
            var ship = BareShip(faction.Id);
            if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            shipInfoDB.CommanderID = commander.Id;
            return (ship, db);
        }

        Entity BareShip(int factionId = -1)
        {
            var ship = Entity.Create();
            _sys.AddEntity(ship, new BaseDataBlob[]
            {
                new ShipInfoDB(),
                new NameDB("skiff"),
            });
            if (factionId >= 0)
                ship.FactionOwnerID = factionId;
            return ship;
        }
    }
}
