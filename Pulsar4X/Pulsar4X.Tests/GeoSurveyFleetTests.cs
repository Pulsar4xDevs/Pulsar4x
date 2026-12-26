using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using GameEngine.People;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Messaging;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Api;
using Pulsar4X.Engine.Api;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// Fleet <see cref="GoalType.ServeyBodies"/> on Mars: two surveyors + a tanker.
    /// <see cref="ServeyBodyPlanner"/> hands POIs (Mars + moons) to geo-capable ships
    /// and sends a flagged fleet tanker to orbit the parent via <see cref="GoalType.MoveTo"/>.
    /// </summary>
    public class GeoSurveyFleetTests
    {
        private static readonly Game Game = InitializeGame();
        private StarSystem _sys = null!;
        private DateTime _epoch;

        static Game InitializeGame()
        {
            var modLoader = new ModLoader();
            var modDataStore = new ModDataStore();
            modLoader.LoadModManifest("Data/basemod/modInfo.json", modDataStore);
            modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", modDataStore);
            var game = new Game(new NewGameSettings(), modDataStore);
            game.Settings.EnforceSingleThread = true;
            game.Settings.StrictNewtonion = true;
            return game;
        }

        [SetUp]
        public void SetUp()
        {
            foreach (var sys in Game.Systems)
                sys.SetActivityStateInternal(SystemActivityState.Stasis);
            _sys = new StarSystem();
            _sys.Initialize(Game, "Sol", -1);
            _sys.IncrementExternalObserver(priority: true);
            _epoch = _sys.StarSysDateTime;
        }

        [Test]
        public void GeoSurvey_PointsSurviveALoadAndTheNextDayAddsOnce()
        {
            var sol = TestingUtilities.BasicSol(_sys);
            var faction = FactionFactory.CreateFaction(Game, "survey-save-" + Guid.NewGuid().ToString("N"));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            GeoSurveyLevels.EnsureCrustSurveyTech(factionInfoDB.Data);
            var body = AddBody(sol, "Survey rock", 1e22, 1_000_000, 1.0, 10000);
            if (!body.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var abs = positionDB.AbsolutePosition
                + new Vector3(massVolumeDB.RadiusInM + 50_000, 0, 0);
            var ship = MakeSurveyShip(body, abs, faction, "Surveyor");
            var order = new GeoSurveyOrder(ship, body);
            Assert.IsTrue(Game.OrderHandler.HandleOrder(order));

            _sys.ManagerSubpulses.ProcessSystem(_epoch + TimeSpan.FromDays(1) + TimeSpan.FromHours(1));
            if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            uint stageCost = GeoSurveyLevels.LevelCost(geo.PointsRequired, 1);
            Assert.IsTrue(geo.GeoSurveyStatus.TryGetValue(faction.Id, out var remaining), "the first day should earn points");
            Assert.Less(remaining, stageCost);
            uint earned = stageCost - remaining;
            int shipId = ship.Id;
            int bodyId = body.Id;

            string json = Game.Save(Game);
            var loaded = Game.Load(json);
            loaded.Settings.EnforceSingleThread = true;
            var loadedSys = loaded.Systems.Single(s => s.ManagerID == _sys.ManagerID);
            Assert.IsTrue(loadedSys.TryGetEntityById(bodyId, out var loadedBody));
            Assert.IsTrue(loadedSys.TryGetEntityById(shipId, out var loadedShip));
            if (!loadedBody.TryGetDataBlob<GeoSurveyableDB>(out var loadedGeo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            Assert.IsTrue(loadedGeo.GeoSurveyStatus.TryGetValue(faction.Id, out var loadedRemaining));
            Assert.AreEqual(remaining, loadedRemaining);
            if (!loadedShip.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            var loadedOrder = actionQueueDB.ActionList.OfType<GeoSurveyOrder>().Single();
            Assert.AreSame(loadedBody, loadedOrder.Target);

            loadedSys.ManagerSubpulses.ProcessSystem(loadedSys.StarSysDateTime + TimeSpan.FromDays(1));
            Assert.IsTrue(loadedGeo.GeoSurveyStatus.TryGetValue(faction.Id, out var after));
            Assert.AreEqual(loadedRemaining - earned, after);
        }

        [Test]
        public void GeoSurveyOrder_NameAndDetails_UseOwnerFactionProgress()
        {
            var scene = BuildMarsSurveyFleet();
            var order = new GeoSurveyOrder(scene.SurveyorA, scene.Mars);

            Assert.That(order.Details, Is.EqualTo("0%"));
            Assert.That(order.Name, Does.Contain("(0%)"));

            if (!scene.Mars.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            uint l1 = GeoSurveyLevels.LevelCost(geo.PointsRequired, 1);
            geo.LevelPointsLeft[scene.Faction.Id] = l1 / 2;
            geo.GeoSurveyStatus[scene.Faction.Id] = l1 / 2;

            Assert.That(order.Details, Is.EqualTo("50%"));
            Assert.That(order.Name, Does.Contain("(50%)"));
        }

        [Test]
        public void GeoSurveyOrder_publishes_the_body_when_the_survey_completes()
        {
            var scene = BuildMarsSurveyFleet();
            var body = scene.Mars;
            if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            geo.PointsRequired = 1;

            var messages = new List<Message>();
            MessagePublisher.MessageHandler handler = m =>
            {
                messages.Add(m);
                return Task.CompletedTask;
            };
            Game.Messages.Subscribe(MessageTypes.EntityChanged, handler);
            try
            {
                var order = new GeoSurveyOrder(scene.SurveyorA, body);
                order.Execute(_epoch);
                messages.Clear();
                order.Execute(_epoch.AddDays(1));
            }
            finally
            {
                Game.Messages.Unsubscribe(MessageTypes.EntityChanged, handler);
            }

            Assert.That(geo.IsSurveyComplete(scene.Faction.Id), Is.True);
            Assert.That(messages.Any(m => m.EntityId == body.Id && m.FactionId == scene.Faction.Id),
                Is.True, "the body window reads GeoSurveyView from the body's snapshot");
        }

        [Test]
        public void ServeyBodyPlanner_AssignsMarsPhobos_AndTankerMoveToParent()
        {
            var scene = BuildMarsSurveyFleet();

            var planner = new ServeyBodyPlanner();
            var plan = planner.Plan(scene.Fleet, scene.Goal, _epoch);

            Assert.AreNotEqual(GoalStatus.Failed, plan.Status, plan.Message);
            Assert.AreEqual(3, plan.SubGoals.Count,
                "two surveyors + tanker MoveTo parent");

            var assignedShips = plan.SubGoals.Select(s => s.Sub.Id).ToHashSet();
            Assert.IsTrue(assignedShips.Contains(scene.SurveyorA.Id), "Surveyor A should be tasked");
            Assert.IsTrue(assignedShips.Contains(scene.SurveyorB.Id), "Surveyor B should be tasked");
            Assert.IsTrue(assignedShips.Contains(scene.Tanker.Id), "tanker should MoveTo the parent");

            var surveyGoals = plan.SubGoals.Where(s => s.Goal.Type == GoalType.ServeyBodies).ToList();
            Assert.AreEqual(2, surveyGoals.Count);
            Assert.AreEqual(scene.Mars.Id, surveyGoals[0].Goal.TargetEntityID,
                "targeted parent is first");
            Assert.AreEqual(scene.Phobos.Id, surveyGoals[1].Goal.TargetEntityID,
                "inner moon (Phobos) before outer (Deimos)");

            var tankerGoal = plan.SubGoals.Single(s => s.Sub.Id == scene.Tanker.Id);
            Assert.AreEqual(GoalType.MoveTo, tankerGoal.Goal.Type);
            Assert.AreEqual(scene.Mars.Id, tankerGoal.Goal.TargetEntityID,
                "tanker orbits the targeted parent, not a moon");
        }

        [Test]
        public void ServeyBodyPlanner_BodySpan_AssignsParentOnly()
        {
            var scene = BuildMarsSurveyFleet();
            AttachBridge(scene.SurveyorA, AdminLevel.Ship);

            var plan = new ServeyBodyPlanner().Plan(scene.Fleet, scene.Goal, _epoch);
            var surveyGoals = plan.SubGoals.Where(s => s.Goal.Type == GoalType.ServeyBodies).ToList();
            Assert.AreEqual(1, surveyGoals.Count, plan.Message);
            Assert.AreEqual(scene.Mars.Id, surveyGoals[0].Goal.TargetEntityID);
        }

        [Test]
        public void ServeyBodyPlanner_SystemSpan_MoonTarget_AssignsMoonNotMercury()
        {
            var scene = BuildEarthMoonSurveyFleet(AdminLevel.System, targetEarth: false);

            var plan = new ServeyBodyPlanner().Plan(scene.Fleet, scene.Goal, _epoch);

            Assert.AreNotEqual(GoalStatus.Failed, plan.Status, plan.Message);
            var ids = SurveyTargets(plan);
            Assert.That(ids, Is.EquivalentTo(new[] { scene.Luna.Id }),
                "Luna has no children; System span must not take Earth or Mercury");

            var tankerGoal = plan.SubGoals.Single(s => s.Sub.Id == scene.Tanker.Id);
            Assert.AreEqual(GoalType.MoveTo, tankerGoal.Goal.Type);
            Assert.AreEqual(scene.Luna.Id, tankerGoal.Goal.TargetEntityID);
        }

        [Test]
        public void ServeyBodyPlanner_SystemSpan_Star_SurveysBodies_NotTheStar()
        {
            var scene = BuildEarthMoonSurveyFleet(AdminLevel.System, targetEarth: true);
            if (!scene.Earth.TryGetDataBlob<PositionDB>(out var earthPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var sol = earthPositionDB.Parent;
            Assert.That(sol, Is.Not.Null);
            sol!.SetDataBlob(new StarInfoDB());
            sol.SetDataBlob(new GeoSurveyableDB { PointsRequired = 50 });
            scene.Goal.TargetEntityID = sol.Id;

            var plan = new ServeyBodyPlanner().Plan(scene.Fleet, scene.Goal, _epoch);

            Assert.AreNotEqual(GoalStatus.Failed, plan.Status, plan.Message);
            var ids = SurveyTargets(plan);
            Assert.That(ids, Does.Not.Contain(sol.Id));
            Assert.That(ids.Count, Is.EqualTo(2));
            Assert.That(ids.All(id => id == scene.Mercury.Id || id == scene.Earth.Id || id == scene.Luna.Id), Is.True);
            Assert.That(plan.SubGoals.Any(s => s.Sub.Id == scene.Tanker.Id), Is.False,
                "tanker must not be sent to the star");
        }

        [Test]
        public void ServeyBodyPlanner_SystemSpan_Planet_IncludesMoonNotMercury()
        {
            var scene = BuildEarthMoonSurveyFleet(AdminLevel.System, targetEarth: true);

            var plan = new ServeyBodyPlanner().Plan(scene.Fleet, scene.Goal, _epoch);
            var ids = SurveyTargets(plan);

            Assert.That(ids, Is.EquivalentTo(new[] { scene.Earth.Id, scene.Luna.Id }),
                "Earth plus its moon; Mercury is a sibling and stays out");
        }

        [Test]
        public void ServeyBodyPlanner_Asteroid_AssignsNeighborsInsideBaseRadius()
        {
            var scene = BuildAsteroidSurveyFleet(tanker: false, surveyors: 3);

            var plan = new ServeyBodyPlanner().Plan(scene.Fleet, scene.Goal, _epoch);
            var ids = SurveyTargets(plan);

            Assert.AreNotEqual(GoalStatus.Failed, plan.Status, plan.Message);
            Assert.That(ids, Is.EquivalentTo(new[] { scene.Anchor.Id, scene.Near.Id }));
        }

        [Test]
        public void ServeyBodyPlanner_Asteroid_TankerWidensTheRadius()
        {
            var scene = BuildAsteroidSurveyFleet(tanker: true, surveyors: 3);

            var plan = new ServeyBodyPlanner().Plan(scene.Fleet, scene.Goal, _epoch);
            var ids = SurveyTargets(plan);

            Assert.That(ids, Is.EquivalentTo(new[] { scene.Anchor.Id, scene.Near.Id, scene.Mid.Id }));
            var tankerGoal = plan.SubGoals.Single(s => s.Sub.Id == scene.Tanker.Id);
            Assert.AreEqual(GoalType.MoveTo, tankerGoal.Goal.Type);
            Assert.AreEqual(scene.Anchor.Id, tankerGoal.Goal.TargetEntityID);
        }

        [Test]
        public void ServeyBodyPlanner_Asteroid_StuckTankerKeepsTheBaseRadius()
        {
            var scene = BuildAsteroidSurveyFleet(tanker: true, surveyors: 3);
            scene.Tanker.RemoveDataBlob<WarpAbilityDB>();
            scene.Tanker.RemoveDataBlob<NewtonThrustAbilityDB>();

            var plan = new ServeyBodyPlanner().Plan(scene.Fleet, scene.Goal, _epoch);
            var ids = SurveyTargets(plan);

            Assert.That(ids, Is.EquivalentTo(new[] { scene.Anchor.Id, scene.Near.Id }));
            Assert.IsFalse(plan.SubGoals.Any(s => s.Sub.Id == scene.Tanker.Id));
        }

        [Test]
        public void ServeyBodyPlanner_Asteroid_ShipSpanStillIncludesTheNearRock()
        {
            var scene = BuildAsteroidSurveyFleet(tanker: false, surveyors: 2);
            AttachBridge(scene.SurveyorA, AdminLevel.Ship);
            if (!scene.Fleet.TryGetDataBlob<FleetDB>(out var fleetFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetFleetDB.FlagShipID = scene.SurveyorA.Id;

            var plan = new ServeyBodyPlanner().Plan(scene.Fleet, scene.Goal, _epoch);
            var ids = SurveyTargets(plan);

            Assert.That(ids, Is.EquivalentTo(new[] { scene.Anchor.Id, scene.Near.Id }));
        }

        [Test]
        public void ServeyBodyPlanner_PlanetTarget_IgnoresNearbyAsteroid()
        {
            var scene = BuildMarsSurveyFleet();
            if (!scene.Mars.TryGetDataBlob<PositionDB>(out var marsPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var sol = marsPositionDB.Parent!;
            if (!scene.Mars.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var marsPos = positionDB.AbsolutePosition;
            var rock = AddPlacedBody(sol, "Nearby rock", marsPos + new Vector3(0.1 * AuMetres, 0, 0), BodyType.Asteroid);
            if (!scene.SurveyorA.TryGetDataBlob<PositionDB>(out var surveyorAPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var earth = surveyorAPositionDB.Parent!;
            if (!earth.TryGetDataBlob<PositionDB>(out var positionDB2)) throw new KeyNotFoundException(nameof(PositionDB));
            var earthAbs = positionDB2.AbsolutePosition;
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var earthMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = earthMassVolumeDB.RadiusInM + 200_000;
            if (!scene.Fleet.TryGetDataBlob<FleetDB>(out var fleet)) throw new KeyNotFoundException(nameof(FleetDB));
            fleet.AddChild(MakeSurveyShip(earth, earthAbs + new Vector3(leoR, leoR, 0), scene.Faction, "Surveyor C"));
            fleet.AddChild(MakeSurveyShip(earth, earthAbs + new Vector3(-leoR, leoR, 0), scene.Faction, "Surveyor D"));

            var plan = new ServeyBodyPlanner().Plan(scene.Fleet, scene.Goal, _epoch);
            var ids = SurveyTargets(plan);

            Assert.That(ids, Is.EquivalentTo(new[] { scene.Mars.Id, scene.Phobos.Id, scene.Deimos.Id }));
            Assert.IsFalse(ids.Contains(rock.Id));
        }

        [Test, Timeout(15000)]
        public void FleetSurvey_MarsAndMoons_ShipsSurvey_TankerMovesToParent()
        {
            var scene = BuildMarsSurveyFleet();

            AgentProcessor.AssignGoal(scene.Fleet, scene.Goal);
            Assert.AreNotEqual(GoalStatus.Failed, scene.Goal.Status, scene.Goal.Message);

            // ProcessSystem, not TimeStep. One day is past Earth→Mars warp and
            // before the first survey tick. GeoSurveyOrder gates points to +1 day
            // after Execute starts (~t+26h). Mars is 575 points and the kit Speed
            // is 600, so that tick finishes Mars.
            var wall = Stopwatch.StartNew();
            _sys.ManagerSubpulses.ProcessSystem(_epoch + TimeSpan.FromDays(1));
            Assert.Less(wall.ElapsedMilliseconds, 10000,
                "1-day ProcessSystem hung. " + Describe(scene));

            string dump = Describe(scene);
            Assert.AreNotEqual(GoalStatus.Failed, scene.Goal.Status, dump);
            Assert.IsTrue(IsSurveying(scene.SurveyorA), "Surveyor A should be geo-surveying. " + dump);
            Assert.IsTrue(IsSurveying(scene.SurveyorB), "Surveyor B should be geo-surveying. " + dump);

            var targets = new HashSet<int>();
            if (scene.SurveyorA.TryGetDataBlob<GoalsDB>(out var ga) && ga.ActiveGoal != null)
                targets.Add(ga.ActiveGoal.TargetEntityID);
            if (scene.SurveyorB.TryGetDataBlob<GoalsDB>(out var gb) && gb.ActiveGoal != null)
                targets.Add(gb.ActiveGoal.TargetEntityID);
            Assert.IsTrue(targets.SetEquals(new[] { scene.Mars.Id, scene.Phobos.Id }),
                "parent then inner moon; Deimos waits. " + dump);

            Assert.IsFalse(HasSurveySubgoal(scene.Tanker, scene.Goal),
                "tanker is support, not a surveyor. " + dump);
            Assert.IsTrue(scene.Tanker.TryGetDataBlob<GoalsDB>(out var tankerGoals)
                          && tankerGoals.ActiveGoal != null
                          && tankerGoals.ActiveGoal.Type == GoalType.MoveTo
                          && tankerGoals.ActiveGoal.TargetEntityID == scene.Mars.Id,
                "tanker should MoveTo the parent body. " + dump);

            var pastTick = _epoch + TimeSpan.FromHours(30);
            _sys.ManagerSubpulses.ProcessSystem(pastTick);
            Assert.Less(wall.ElapsedMilliseconds, 14000,
                "ProcessSystem past the first survey tick hung. " + Describe(scene));
            Assert.That(_sys.StarSysDateTime, Is.GreaterThanOrEqualTo(pastTick), Describe(scene));
            if (!scene.Mars.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            Assert.That(geoSurveyableDB.HasLevel(scene.Faction.Id, 1), Is.True,
                "Mars finishes L1 on the first survey tick (L1+L2 is 690, the kit does 600). " + Describe(scene));
            var secondTick = pastTick + TimeSpan.FromDays(1);
            _sys.ManagerSubpulses.ProcessSystem(secondTick);
            if (!scene.Mars.TryGetDataBlob<GeoSurveyableDB>(out var marsGeoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            Assert.That(marsGeoSurveyableDB.IsSurveyComplete(scene.Faction.Id), Is.True,
                "Mars completes L2 on the second survey tick. " + Describe(scene));
        }

        [Test]
        public void ServeyBodyPlanner_LeavesAShipOnItsOwnGoal_AndTasksTheSibling()
        {
            var scene = BuildMarsSurveyFleet();
            GiveOwnGoal(scene.SurveyorA, GoalType.MoveTo, scene.Mars.Id);
            var plan = new ServeyBodyPlanner().Plan(scene.Fleet, scene.Goal, _epoch);

            Assert.AreEqual(GoalStatus.Active, plan.Status, plan.Message);
            Assert.IsFalse(plan.SubGoals.Any(s => s.Sub.Id == scene.SurveyorA.Id),
                "a ship with its own order is not given a survey");
            Assert.IsTrue(plan.SubGoals.Any(s => s.Sub.Id == scene.SurveyorB.Id));
        }

        [Test]
        public void FleetSurvey_SkipsABodyNoShipCanReach_SurveysTheRest_AndSaysSo()
        {
            var scene = BuildMarsSurveyFleet();
            scene.Goal.Status = GoalStatus.Active;
            scene.Fleet.SetDataBlob(new GoalsDB { ActiveGoal = scene.Goal, GivenGoal = scene.Goal });
            GiveOwnGoal(scene.Tanker, GoalType.MoveTo, scene.Mars.Id);
            GeoSurveyLevels.MarkComplete(scene.Mars.Blob<GeoSurveyableDB>(), scene.Faction.Id, GeoSurveyLevels.CrustLevel);
            var planner = new ServeyBodyPlanner();

            // One ship failing leaves the body to the other.
            FailToReach(scene, scene.SurveyorA, scene.Phobos);
            var plan = planner.Plan(scene.Fleet, scene.Goal, _epoch);
            Assert.That(plan.SubGoals.Single(s => s.Goal.TargetEntityID == scene.Phobos.Id).Sub.Id, Is.EqualTo(scene.SurveyorB.Id));

            FailToReach(scene, scene.SurveyorB, scene.Phobos);
            var ids = SurveyTargets(planner.Plan(scene.Fleet, scene.Goal, _epoch));
            Assert.That(ids, Is.EquivalentTo(new[] { scene.Deimos.Id }));

            GeoSurveyLevels.MarkComplete(scene.Deimos.Blob<GeoSurveyableDB>(), scene.Faction.Id, GeoSurveyLevels.CrustLevel);
            plan = planner.Plan(scene.Fleet, scene.Goal, _epoch);
            Assert.That(plan.Status, Is.EqualTo(GoalStatus.Completed), plan.Message);
            Assert.That(plan.Message, Is.EqualTo("1 body skipped: could not reach it"));
        }

        void FailToReach(Scene scene, Entity ship, Entity body)
        {
            var failed = new Goal(GoalType.ServeyBodies)
            {
                TargetEntityID = body.Id,
                ParentGoalId = scene.Goal.Id,
                IssuerEntityId = scene.Fleet.Id,
                Status = GoalStatus.Failed,
                FailCause = FailCause.Unreachable,
            };
            if (!ship.TryGetDataBlob<GoalsDB>(out var goals))
                ship.SetDataBlob(goals = new GoalsDB());
            goals.ActiveGoal = goals.GivenGoal = failed;
            GoalMemory.NoteOutcome(ship, failed, _epoch);
        }

        [Test]
        public void ServeyBodyPlanner_DoesNotRetaskATankerOnItsOwnGoal()
        {
            var scene = BuildMarsSurveyFleet();
            GiveOwnGoal(scene.Tanker, GoalType.MoveTo, scene.Mars.Id);
            var plan = new ServeyBodyPlanner().Plan(scene.Fleet, scene.Goal, _epoch);

            Assert.IsFalse(plan.SubGoals.Any(s => s.Sub.Id == scene.Tanker.Id));
            Assert.IsTrue(plan.SubGoals.Any(s => s.Goal.Type == GoalType.ServeyBodies));
        }

        [Test]
        public void ServeyBodyPlanner_TasksAShipOnceItsOwnGoalHasFinished()
        {
            var scene = BuildMarsSurveyFleet();
            var done = new Goal(GoalType.MoveTo)
            {
                TargetEntityID = scene.Mars.Id,
                Status = GoalStatus.Completed,
            };
            scene.SurveyorA.SetDataBlob(new GoalsDB { ActiveGoal = done, GivenGoal = done });
            var plan = new ServeyBodyPlanner().Plan(scene.Fleet, scene.Goal, _epoch);

            Assert.IsTrue(plan.SubGoals.Any(s => s.Sub.Id == scene.SurveyorA.Id));
        }


        [Test]
        public void ServeyBodyPlanner_MixedFleet_AssignsAnL1BodyToTheCrustShip_NotACloserSurfaceShip()
        {
            var sol = TestingUtilities.BasicSol(_sys);
            var earth = AddBody(sol, "Earth", 5.972e24, 6_371_000, smaAu: 1.0, geoPoints: 50);
            var rock = AddBody(sol, "Rock", 1e18, 100_000, smaAu: 1.2, geoPoints: 50);

            var faction = FactionFactory.CreateFaction(Game, "mixed-tier-" + Guid.NewGuid().ToString("N"));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            GeoSurveyLevels.EnsureCrustSurveyTech(factionFactionInfoDB.Data);

            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, _epoch);
            var rockAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(rock, _epoch);
            // Surface ship sits next to the L1 body; the Crust Surveyor is left at Earth, much farther.
            var surface = MakeSurveyShip(rock, rockAbs + new Vector3(20_000, 0, 0), faction, "Surface Surveyor");
            if (!surface.TryGetDataBlob<GeoSurveyAbilityDB>(out var geoSurveyAbilityDB)) throw new KeyNotFoundException(nameof(GeoSurveyAbilityDB));
            geoSurveyAbilityDB.CrustSpeed = 0;
            var crust = MakeSurveyShip(earth, earthAbs + new Vector3(200_000, 0, 0), faction, "Crust Surveyor");
            Assert.That(GeoSurveyLevels.ShipSurveyTier(surface), Is.EqualTo(1));
            Assert.That(GeoSurveyLevels.ShipSurveyTier(crust), Is.EqualTo(2));

            if (!rock.TryGetDataBlob<GeoSurveyableDB>(out var rockGeoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            GeoSurveyLevels.MarkComplete(rockGeoSurveyableDB, faction.Id, GeoSurveyLevels.SurfaceLevel);
            if (!rock.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            Assert.That(geoSurveyableDB.HasLevel(faction.Id, GeoSurveyLevels.CrustLevel), Is.False);

            var fleet = FleetFactory.Create(_sys, faction.Id, "Mixed Survey");
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.AddChild(surface);
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB2)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB2.AddChild(crust);
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB3)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB3.FlagShipID = surface.Id;
            AttachBridge(surface, AdminLevel.Planet);
            SeatCaptain(surface);

            if (!surface.TryGetDataBlob<PositionDB>(out var surfacePositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!rock.TryGetDataBlob<PositionDB>(out var rockPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var closer = surfacePositionDB.GetDistanceTo_m(rockPositionDB);
            if (!crust.TryGetDataBlob<PositionDB>(out var crustPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!rock.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var farther = crustPositionDB.GetDistanceTo_m(positionDB);
            Assert.That(closer, Is.LessThan(farther), "the Surface Surveyor must be the closer ship");

            var goal = new Goal(GoalType.ServeyBodies) { TargetEntityID = rock.Id };
            var plan = new ServeyBodyPlanner().Plan(fleet, goal, _epoch);

            Assert.That(plan.Status, Is.Not.EqualTo(GoalStatus.Completed),
                "an L1 body is not done while a Crust Surveyor in the fleet can still raise it: " + plan.Message);
            var surveyGoals = plan.SubGoals.Where(g => g.Goal.Type == GoalType.ServeyBodies).ToList();
            Assert.That(surveyGoals, Has.Count.EqualTo(1), plan.Message);
            Assert.That(surveyGoals[0].Goal.TargetEntityID, Is.EqualTo(rock.Id));
            Assert.That(surveyGoals[0].Sub.Id, Is.EqualTo(crust.Id),
                "the closer Surface Surveyor must not be sent to a body that only needs L2");
            Assert.That(surveyGoals.All(g => g.Sub.Id != surface.Id), Is.True);

            var surfacePlan = new ServeyBodyPlanner().PlanActions(surface, goal);
            Assert.That(surfacePlan.Status, Is.EqualTo(GoalStatus.Completed),
                "a Surface-only ship itself is finished with an L1 body, which is why it must not be assigned");
        }

        [Test]
        public void MoveToPlan_LeavesOwnGoalAndPlayerPlot_AndStaysActive()
        {
            var scene = BuildMarsSurveyFleet();
            GiveOwnGoal(scene.SurveyorA, GoalType.MoveTo, scene.Mars.Id);
            if (!scene.SurveyorB.TryGetDataBlob<ActionQueueDB>(out var surveyorBActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            surveyorBActionQueueDB.Enqueue(new RenameAction());
            var fleetGoal = new Goal(GoalType.MoveTo) { TargetEntityID = scene.Mars.Id };
            var plan = new MoveToPlan().Plan(scene.Fleet, fleetGoal, _epoch);

            Assert.AreEqual(GoalStatus.Active, plan.Status, plan.Message);
            Assert.IsFalse(plan.SubGoals.Any(s => s.Sub.Id == scene.SurveyorA.Id));
            Assert.IsFalse(plan.SubGoals.Any(s => s.Sub.Id == scene.SurveyorB.Id));
            Assert.IsTrue(plan.SubGoals.Any(s => s.Sub.Id == scene.Tanker.Id),
                "a ship with no order of its own is still tasked");
        }

        [Test]
        public void MoveToBody_RequiresACaptain_WarpDoesNot()
        {
            var scene = BuildMarsSurveyFleet();
            var translator = new CommandTranslator(Game);
            if (!scene.SurveyorA.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            shipInfoDB.CommanderID = -1;

            var blocked = translator.Translate(scene.Faction, scene.SurveyorA,
                new MoveToBodyCommand(scene.SurveyorA.Id, scene.Mars.Id));
            Assert.IsFalse(blocked.Accepted);
            Assert.That(blocked.RejectionReason, Does.Contain("captain"));

            // Warp rejects a body this faction has not seen. Test planets are unowned until marked neutral.
            scene.Mars.FactionOwnerID = Pulsar4X.Engine.Game.NeutralFactionId;
            _sys.ShowNeutralEntityToFaction(scene.Faction.Id, scene.Mars.Id);
            var warp = translator.Translate(scene.Faction, scene.SurveyorA,
                new WarpMoveCommand(scene.SurveyorA.Id, scene.Mars.Id));
            Assert.IsTrue(warp.Accepted, warp.RejectionReason);
            if (!scene.SurveyorA.TryGetDataBlob<ActionQueueDB>(out var surveyorAActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            Assert.IsTrue(surveyorAActionQueueDB.ActionList.Count > 0);

            var captain = CommanderFactory.Create(_sys, scene.Faction.Id, CommanderFactory.CreateShipCaptain(Game));
            if (!scene.SurveyorB.TryGetDataBlob<ShipInfoDB>(out var surveyorBShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            surveyorBShipInfoDB.CommanderID = captain.Id;
            var allowed = translator.Translate(scene.Faction, scene.SurveyorB,
                new MoveToBodyCommand(scene.SurveyorB.Id, scene.Mars.Id));
            Assert.IsTrue(allowed.Accepted, allowed.RejectionReason);
            Assert.IsTrue(scene.SurveyorB.TryGetDataBlob<GoalsDB>(out var goals)
                          && goals.ActiveGoal != null
                          && goals.ActiveGoal.Type == GoalType.MoveTo);
        }

        [Test]
        public void GoToBody_EmptyChair_QueuesActions_WithoutAGoal()
        {
            var scene = BuildMarsSurveyFleet();
            var translator = new CommandTranslator(Game);
            scene.Mars.FactionOwnerID = Pulsar4X.Engine.Game.NeutralFactionId;
            _sys.ShowNeutralEntityToFaction(scene.Faction.Id, scene.Mars.Id);

            var plotted = translator.Translate(scene.Faction, scene.SurveyorA,
                new GoToBodyCommand(scene.SurveyorA.Id, scene.Mars.Id));
            Assert.IsTrue(plotted.Accepted, plotted.RejectionReason);
            Assert.IsFalse(scene.SurveyorA.HasDataBlob<GoalsDB>());
            if (!scene.SurveyorA.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            Assert.Greater(actionQueueDB.ActionList.Count, 0);

            if (!scene.SurveyorB.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            shipInfoDB.CommanderID =
                CommanderFactory.Create(_sys, scene.Faction.Id, CommanderFactory.CreateShipCaptain(Game)).Id;
            var plottedToo = translator.Translate(scene.Faction, scene.SurveyorB,
                new GoToBodyCommand(scene.SurveyorB.Id, scene.Mars.Id));
            Assert.IsTrue(plottedToo.Accepted, plottedToo.RejectionReason);
            Assert.IsFalse(scene.SurveyorB.TryGetDataBlob<GoalsDB>(out var goals) && goals.ActiveGoal != null);
            if (!scene.SurveyorB.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB2)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            Assert.Greater(actionQueueDB2.ActionList.Count, 0);
        }

        [Test]
        public void Execute_SendsTheOptionsThePanelShows()
        {
            var scene = BuildMarsSurveyFleet();
            var translator = new CommandTranslator(Game);
            See(scene, scene.Mars);
            var depart = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
            var window = new WindowChoice(depart, depart.AddDays(20), new Vec3(1, 2, 3), new Vec3(4, 5, 6));

            var flyby = translator.Translate(scene.Faction, scene.SurveyorA,
                new MoveToBodyCommand(scene.SurveyorA.Id, scene.Mars.Id, Arrival: ArrivalKind.Flyby));
            Assert.IsFalse(flyby.Accepted);
            Assert.AreEqual("not built", flyby.RejectionReason);

            var sent = translator.Translate(scene.Faction, scene.SurveyorA,
                new MoveToBodyCommand(scene.SurveyorA.Id, scene.Mars.Id,
                    7_000_000, 8_000_000,
                    MoveDriveChoice.Warp, DepartureTiming.DepartNow, window, ArrivalKind.Orbit));
            Assert.IsTrue(sent.Accepted, sent.RejectionReason);
            if (!scene.SurveyorA.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
            var goal = goalsDB.ActiveGoal;
            Assert.IsNotNull(goal);
            Assert.AreEqual(MoveDriveChoice.Warp, goal!.Mode);
            Assert.AreEqual(DepartureTiming.DepartNow, goal.Timing);
            Assert.AreEqual(ArrivalKind.Orbit, goal.Arrival);
            Assert.AreEqual(7_000_000, goal.ArrivalPeriapsis, 0.1);
            Assert.AreEqual(8_000_000, goal.ArrivalApoapsis, 0.1);
            Assert.IsTrue(goal.HasPickedWindow);
            Assert.AreEqual(depart, goal.PickedDepart);
            Assert.AreEqual(1, goal.PickedDepartDx, 0.001);
            Assert.AreEqual(6, goal.PickedArriveDz, 0.001);

            var plotted = translator.Translate(scene.Faction, scene.SurveyorB,
                new GoToBodyCommand(scene.SurveyorB.Id, scene.Mars.Id,
                    0, 0, MoveDriveChoice.Newtonian, DepartureTiming.BestWindow, null, ArrivalKind.Flyby));
            Assert.IsFalse(plotted.Accepted);
            Assert.AreEqual("not built", plotted.RejectionReason);
        }

        [Test]
        public void Translator_RejectsJumpFromAWarpShipWithoutAJumpDrive()
        {
            // Item 19: warp moves a ship, only a jump drive takes it through. These ships have warp and no jump drive.
            var scene = BuildMarsSurveyFleet();
            var translator = new CommandTranslator(Game);
            Assert.That(scene.SurveyorA.HasDataBlob<WarpAbilityDB>(), Is.True);

            var ship = translator.Translate(scene.Faction, scene.SurveyorA,
                new JumpCommand(scene.SurveyorA.Id, -1));
            Assert.IsFalse(ship.Accepted);
            Assert.AreEqual("This ship has no jump drive, so it cannot jump.", ship.RejectionReason);

            var fleet = translator.Translate(scene.Faction, scene.Fleet,
                new JumpCommand(scene.Fleet.Id, -1));
            Assert.IsFalse(fleet.Accepted);
            Assert.AreEqual("No ship in this fleet has a jump drive, so it cannot jump.", fleet.RejectionReason);
        }

        [Test]
        public void Preview_ForcedWarp_DoesNotPickNewtonian()
        {
            var scene = BuildMarsSurveyFleet();
            See(scene, scene.Mars);
            var now = scene.SurveyorA.StarSysDateTime;
            var auto = MovePlanner.Preview(scene.SurveyorA, scene.Mars, now);
            Assert.AreEqual("Warp", auto.Mode, auto.Reason);
            Assert.IsTrue(auto.Feasible, auto.Reason);

            var forced = MovePlanner.Preview(scene.SurveyorA, scene.Mars, now,
                new MoveOrderOptions(Mode: MoveDriveChoice.Warp, Timing: DepartureTiming.DepartNow));
            Assert.AreEqual("Warp", forced.Mode, forced.Reason);
            Assert.IsTrue(forced.Feasible, forced.Reason);
            Assert.IsEmpty(forced.Timings);
            Assert.AreEqual(0, forced.WaitSeconds);
            Assert.IsTrue(forced.LocalTransferAfterWarp);

            var newton = MovePlanner.Preview(scene.SurveyorA, scene.Mars, now,
                new MoveOrderOptions(Mode: MoveDriveChoice.Newtonian));
            Assert.AreEqual("Newtonian", newton.Mode, newton.Reason);
        }

        [Test]
        public void Preview_WithApoapsis_ReportsTheSmallerDeltaV()
        {
            var scene = BuildEarthMoonSurveyFleet(AdminLevel.Planet, targetEarth: false);
            See(scene, scene.Luna);
            var now = scene.SurveyorA.StarSysDateTime;
            var low = MovePlanner.Preview(scene.SurveyorA, scene.Luna, now);
            if (!scene.Luna.TryGetDataBlob<MassVolumeDB>(out var lunaMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double high = lunaMassVolumeDB.RadiusInM * 8;
            var up = MovePlanner.Preview(scene.SurveyorA, scene.Luna, now,
                new MoveOrderOptions(Periapsis: high, Apoapsis: high));

            Assert.IsTrue(low.Feasible, low.Reason);
            Assert.IsTrue(up.Feasible, up.Reason);
            Assert.That(up.DeltaV, Is.LessThan(low.DeltaV),
                $"low {low.DeltaV:F0} m/s, high {up.DeltaV:F0} m/s");
        }

        void See(Scene scene, Entity body)
        {
            body.FactionOwnerID = Pulsar4X.Engine.Game.NeutralFactionId;
            _sys.ShowNeutralEntityToFaction(scene.Faction.Id, body.Id);
        }

        [Test]
        public void GeoSurvey_EmptyChair_AtBody_QueuesOrderWithoutAGoal()
        {
            var scene = BuildMarsSurveyFleet();
            var translator = new CommandTranslator(Game);
            if (!scene.SurveyorA.TryGetDataBlob<ShipInfoDB>(out var surveyorAShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            surveyorAShipInfoDB.CommanderID = -1;
            scene.Mars.FactionOwnerID = Pulsar4X.Engine.Game.NeutralFactionId;
            _sys.ShowNeutralEntityToFaction(scene.Faction.Id, scene.Mars.Id);
            ParkAtBody(scene.SurveyorA, scene.Mars);

            var plotted = translator.Translate(scene.Faction, scene.SurveyorA,
                new GeoSurveyCommand(scene.SurveyorA.Id, scene.Mars.Id));
            Assert.IsTrue(plotted.Accepted, plotted.RejectionReason);
            Assert.IsFalse(scene.SurveyorA.HasDataBlob<GoalsDB>());
            if (!scene.SurveyorA.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            Assert.That(actionQueueDB.ActionList,
                Has.Some.InstanceOf<GeoSurveyOrder>());
        }

        [Test]
        public void GeoSurvey_EmptyChair_NotAtBody_PlotsTheTripThenTheSurvey()
        {
            // Since 0afcb47c6 an empty-chair ship away from the body plots the move there, then the survey,
            // as a captain's survey goal would (CommandTranslator.PlotGeoSurvey). Still no goal without a captain.
            var scene = BuildMarsSurveyFleet();
            var translator = new CommandTranslator(Game);
            if (!scene.SurveyorA.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            shipInfoDB.CommanderID = -1;
            scene.Mars.FactionOwnerID = Pulsar4X.Engine.Game.NeutralFactionId;
            _sys.ShowNeutralEntityToFaction(scene.Faction.Id, scene.Mars.Id);

            var plotted = translator.Translate(scene.Faction, scene.SurveyorA,
                new GeoSurveyCommand(scene.SurveyorA.Id, scene.Mars.Id));
            Assert.IsTrue(plotted.Accepted, plotted.RejectionReason);
            Assert.IsFalse(scene.SurveyorA.HasDataBlob<GoalsDB>());
            if (!scene.SurveyorA.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            var queued = actionQueueDB.ActionList;
            Assert.That(queued.Count, Is.GreaterThan(1), "the trip comes before the survey");
            Assert.That(queued[0], Is.Not.InstanceOf<GeoSurveyOrder>());
            Assert.That(queued[^1], Is.InstanceOf<GeoSurveyOrder>());
        }

        [Test]
        public void MoveToNearestGeoSurvey_Tier1SkipsAnL1Body_AndTier2GoesBackToIt()
        {
            var sol = TestingUtilities.BasicSol(_sys);
            var closer = AddBody(sol, "Closer", 1e22, 1_000_000, smaAu: 0.2, geoPoints: 50);
            var farther = AddBody(sol, "Farther", 1e22, 1_000_000, smaAu: 1.2, geoPoints: 50);

            var faction = FactionFactory.CreateFaction(Game, "tier-target-" + Guid.NewGuid().ToString("N"));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(GeoSurveyLevels.FactionSurveyTierCap(factionInfoDB), Is.EqualTo(1));

            if (!sol.TryGetDataBlob<PositionDB>(out var solPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var origin = solPositionDB.AbsolutePosition;
            var ship = MakeSurveyShip(sol, origin + new Vector3(1_000_000, 0, 0), faction, "Surveyor");
            var fleet = FleetFactory.Create(_sys, faction.Id, "Tier Survey");
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.AddChild(ship);
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB2)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB2.FlagShipID = ship.Id;

            closer.FactionOwnerID = Pulsar4X.Engine.Game.NeutralFactionId;
            farther.FactionOwnerID = Pulsar4X.Engine.Game.NeutralFactionId;
            _sys.ShowNeutralEntityToFaction(faction.Id, closer.Id);
            _sys.ShowNeutralEntityToFaction(faction.Id, farther.Id);

            if (!ship.TryGetDataBlob<PositionDB>(out var shipPos)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!closer.TryGetDataBlob<PositionDB>(out var closerPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            double nearDist = closerPositionDB.GetDistanceTo_m(shipPos);
            if (!farther.TryGetDataBlob<PositionDB>(out var fartherPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            double farDist = fartherPositionDB.GetDistanceTo_m(shipPos);
            Assert.That(nearDist, Is.LessThan(farDist), "the L1 body must be the closer of the two");

            if (!closer.TryGetDataBlob<GeoSurveyableDB>(out var closerGeoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            GeoSurveyLevels.MarkComplete(closerGeoSurveyableDB, faction.Id, GeoSurveyLevels.ReconLevel);
            if (!closer.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            Assert.That(geoSurveyableDB.HasLevel(faction.Id, GeoSurveyLevels.ReconLevel), Is.True);
            if (!closer.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB2)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            Assert.That(geoSurveyableDB2.IsSurveyComplete(faction.Id), Is.False);

            var tier1 = MoveToNearestGeoSurveyAction.CreateCommand(faction.Id, fleet);
            Assert.That(tier1.Filter(closer), Is.False, "a recon-only ship is done with an L1 body");
            Assert.That(tier1.Filter(farther), Is.True, "an unsurveyed body is still needed");
            tier1.Execute(_epoch);
            Assert.That(WarpTargetId(ship), Is.EqualTo(farther.Id),
                "tier-1 skips the closer L1 body and moves on to the unsurveyed one");

            ClearWarpOrders(ship, sol, _epoch);
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            GeoSurveyLevels.EnsureCrustSurveyTech(factionInfoDB2.Data);
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB3)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(GeoSurveyLevels.FactionSurveyTierCap(factionInfoDB3), Is.EqualTo(2));
            var stillTier1 = MoveToNearestGeoSurveyAction.CreateCommand(faction.Id, fleet);
            Assert.That(stillTier1.Filter(closer), Is.False,
                "researching Crust Survey alone does not upgrade a ship that only carries a Surface Surveyor");

            // Fitting a Crust Surveyor is what raises the ship's tier.
            if (!ship.TryGetDataBlob<GeoSurveyAbilityDB>(out var shipGeoSurveyAbilityDB)) throw new KeyNotFoundException(nameof(GeoSurveyAbilityDB));
            if (!ship.TryGetDataBlob<GeoSurveyAbilityDB>(out var geoSurveyAbilityDB)) throw new KeyNotFoundException(nameof(GeoSurveyAbilityDB));
            shipGeoSurveyAbilityDB.CrustSpeed = geoSurveyAbilityDB.Speed;
            var tier2 = MoveToNearestGeoSurveyAction.CreateCommand(faction.Id, fleet);
            Assert.That(tier2.Filter(closer), Is.True, "a crust-capable ship still has L2 to do on the L1 body");
            Assert.That(tier2.Filter(farther), Is.True);
            tier2.Execute(_epoch);
            Assert.That(WarpTargetId(ship), Is.EqualTo(closer.Id),
                "tier-2 goes back to the closer body that still needs a crust survey");
        }

        static int? WarpTargetId(Entity ship)
        {
            if (ship.TryGetDataBlob<ActionQueueDB>(out var queue))
            {
                var warp = queue.ActionList.OfType<WarpMoveAction>().LastOrDefault();
                if (warp != null)
                    return warp.TargetEntityGuid;
            }
            if (ship.TryGetDataBlob<WarpMovingDB>(out var moving) && moving.TargetEntity != null)
                return moving.TargetEntity.Id;
            return null;
        }

        static void ClearWarpOrders(Entity ship, Entity parent, DateTime epoch)
        {
            if (ship.TryGetDataBlob<ActionQueueDB>(out var queue))
                queue.ActionList.RemoveAll(_ => true);
            if (ship.HasDataBlob<WarpMovingDB>())
                ship.RemoveDataBlob<WarpMovingDB>();
            // The first warp order strips OrbitDB. Put the ship back on a parent
            // orbit so the second MoveToNearest can price a cruise.
            if (!ship.HasDataBlob<OrbitDB>())
            {
                if (!ship.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
                pos.SetParent(parent);
                ship.SetDataBlob(OrbitDB.FromPosition(parent, ship, epoch));
                OrbitProcessor.ProcessEntity(ship, epoch);
            }
        }

        static void ParkAtBody(Entity ship, Entity body)
        {
            if (ship.HasDataBlob<OrbitDB>())
                ship.RemoveDataBlob<OrbitDB>();
            if (!ship.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
            pos.SetParent(body);
            pos.RelativePosition = Vector3.Zero;
        }

        static void GiveOwnGoal(Entity ship, GoalType type, int targetId)
        {
            var goal = new Goal(type) { TargetEntityID = targetId, Status = GoalStatus.Active };
            ship.SetDataBlob(new GoalsDB { ActiveGoal = goal, GivenGoal = goal });
        }

        Scene BuildMarsSurveyFleet()
        {
            var sol = TestingUtilities.BasicSol(_sys);
            var earth = AddBody(sol, "Earth", 5.972e24, 6_371_000, smaAu: 1.0, geoPoints: 50);
            var mars = AddBody(sol, "Mars", 0.64174e24, 3_396_200, smaAu: 1.524, geoPoints: 575);
            var phobos = AddMoon(mars, "Phobos", 1.07e16, 11_100, sma_m: 9_376_000, geoPoints: 100, e: 0.0151);
            var deimos = AddMoon(mars, "Deimos", 1.51e15, 6_200, sma_m: 23_463_200, geoPoints: 50, e: 0.00033);

            if (!mars.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Assert.Contains(phobos, positionDB.Children.ToList(),
                "Phobos must be a PositionDB child of Mars for PlanSubGoals");
            if (!mars.TryGetDataBlob<PositionDB>(out var positionDB2)) throw new KeyNotFoundException(nameof(PositionDB));
            Assert.Contains(deimos, positionDB2.Children.ToList(),
                "Deimos must be a PositionDB child of Mars for PlanSubGoals");

            var faction = FactionFactory.CreateFaction(Game, "survey-" + Guid.NewGuid().ToString("N"));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            GeoSurveyLevels.EnsureCrustSurveyTech(factionInfoDB.Data);
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, _epoch);

            var surveyorA = MakeSurveyShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction, "Surveyor A");
            var surveyorB = MakeSurveyShip(earth, earthAbs + new Vector3(0, leoR, 0), faction, "Surveyor B");
            var tanker = MakeTanker(earth, earthAbs + new Vector3(-leoR, 0, 0), faction, "Tanker");

            var fleet = FleetFactory.Create(_sys, faction.Id, "Mars Survey Flotilla");
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.AddChild(surveyorA);
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB2)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB2.AddChild(surveyorB);
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB3)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB3.AddChild(tanker);
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB4)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB4.FlagShipID = surveyorA.Id;
            AttachBridge(surveyorA, AdminLevel.Planet);
            SeatCaptain(surveyorA);

            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var fuel = factionInfoDB2.Data.CargoGoods.GetAny("methalox");
            Assert.IsTrue(FuelSituation.TryFindFleetTanker(surveyorA, fuel!, out var tankerId, out var tankerReason),
                tankerReason);
            Assert.AreEqual(tanker.Id, tankerId, "FuelSituation should pick the fleet mate with the most fuel");

            return new Scene
            {
                Faction = faction,
                Fleet = fleet,
                Goal = new Goal(GoalType.ServeyBodies) { TargetEntityID = mars.Id },
                SurveyorA = surveyorA,
                SurveyorB = surveyorB,
                Tanker = tanker,
                Mars = mars,
                Phobos = phobos,
                Deimos = deimos,
            };
        }

        Scene BuildEarthMoonSurveyFleet(AdminLevel flagshipLevel, bool targetEarth)
        {
            var sol = TestingUtilities.BasicSol(_sys);
            var mercury = AddBody(sol, "Mercury", 0.330e24, 2_440_000, smaAu: 0.387, geoPoints: 50);
            var earth = AddBody(sol, "Earth", 5.972e24, 6_371_000, smaAu: 1.0, geoPoints: 50);
            var luna = AddMoon(earth, "Luna", 7.346e22, 1_737_400, sma_m: 384_400_000, geoPoints: 50, e: 0.055);

            var faction = FactionFactory.CreateFaction(Game, "luna-" + Guid.NewGuid().ToString("N"));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            GeoSurveyLevels.EnsureCrustSurveyTech(factionInfoDB.Data);
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, _epoch);
            var surveyorA = MakeSurveyShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction, "Surveyor A");
            var surveyorB = MakeSurveyShip(earth, earthAbs + new Vector3(0, leoR, 0), faction, "Surveyor B");
            var tanker = MakeTanker(earth, earthAbs + new Vector3(-leoR, 0, 0), faction, "Tanker");

            var fleet = FleetFactory.Create(_sys, faction.Id, "Earth Moon Survey");
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.AddChild(surveyorA);
            fleetDB.AddChild(surveyorB);
            fleetDB.AddChild(tanker);
            fleetDB.FlagShipID = surveyorA.Id;
            AttachBridge(surveyorA, flagshipLevel);
            SeatCaptain(surveyorA);

            return new Scene
            {
                Faction = faction,
                Fleet = fleet,
                Goal = new Goal(GoalType.ServeyBodies)
                {
                    TargetEntityID = targetEarth ? earth.Id : luna.Id,
                },
                SurveyorA = surveyorA,
                SurveyorB = surveyorB,
                Tanker = tanker,
                Mercury = mercury,
                Earth = earth,
                Luna = luna,
            };
        }

        static double AuMetres => SbdbSmallBodyImporter.AuInKm * 1000.0;

        static HashSet<int> SurveyTargets(PlanResult plan)
        {
            return plan.SubGoals
                .Where(s => s.Goal.Type == GoalType.ServeyBodies)
                .Select(s => s.Goal.TargetEntityID)
                .ToHashSet();
        }

        AsteroidScene BuildAsteroidSurveyFleet(bool tanker, int surveyors)
        {
            var sol = TestingUtilities.BasicSol(_sys);
            if (!sol.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var origin = positionDB.AbsolutePosition;
            var anchor = AddPlacedBody(sol, "Anchor", origin + new Vector3(3 * AuMetres, 0, 0), BodyType.Asteroid);
            var near = AddPlacedBody(sol, "Near", origin + new Vector3(3.1 * AuMetres, 0, 0), BodyType.Asteroid);
            var mid = AddPlacedBody(sol, "Mid", origin + new Vector3(3.35 * AuMetres, 0, 0), BodyType.Asteroid);
            var far = AddPlacedBody(sol, "Far", origin + new Vector3(3.8 * AuMetres, 0, 0), BodyType.Asteroid);

            var faction = FactionFactory.CreateFaction(Game, "rocks-" + Guid.NewGuid().ToString("N"));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            GeoSurveyLevels.EnsureCrustSurveyTech(factionInfoDB.Data);
            var fleet = FleetFactory.Create(_sys, faction.Id, "Rock Survey");
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            Entity first = null!;
            for (int i = 0; i < surveyors; i++)
            {
                var ship = MakeSurveyShip(sol, origin + new Vector3(3 * AuMetres, 10_000 * (i + 1), 0), faction, "Surveyor " + i);
                fleetDB.AddChild(ship);
                if (i == 0)
                    first = ship;
            }
            fleetDB.FlagShipID = first.Id;

            Entity tankerEntity = null!;
            if (tanker)
            {
                tankerEntity = MakeTanker(sol, origin + new Vector3(3 * AuMetres, -10_000, 0), faction, "Tanker");
                fleetDB.AddChild(tankerEntity);
            }

            return new AsteroidScene
            {
                Fleet = fleet,
                Goal = new Goal(GoalType.ServeyBodies) { TargetEntityID = anchor.Id },
                SurveyorA = first,
                Tanker = tankerEntity,
                Anchor = anchor,
                Near = near,
                Mid = mid,
                Far = far,
            };
        }

        Entity AddPlacedBody(Entity parent, string name, Vector3 absolute, BodyType kind)
        {
            var ent = Entity.Create();
            var pos = new PositionDB();
            _sys.AddEntity(ent, new BaseDataBlob[]
            {
                pos,
                MassVolumeDB.NewFromMassAndRadius_m(1e18, 100_000),
                new NameDB(name),
                new GeoSurveyableDB { PointsRequired = 100 },
            });
            ent.SetDataBlob(new SystemBodyInfoDB { BodyType = kind });
            pos.SetParent(parent);
            pos.AbsolutePosition = absolute;
            return ent;
        }

        Entity AddBody(Entity parent, string name, double mass, double radius_m, double smaAu, uint geoPoints)
        {
            if (!parent.TryGetDataBlob<MassVolumeDB>(out var parentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var parentMass = parentMassVolumeDB.MassDry;
            var orbit = OrbitDB.FromAsteroidFormat(parent, parentMass, mass, smaAu, 0, 0, 0, 0, 0, _epoch);
            var ent = Entity.Create();
            var pos = new PositionDB();
            _sys.AddEntity(ent, new BaseDataBlob[]
            {
                pos,
                MassVolumeDB.NewFromMassAndRadius_m(mass, radius_m),
                orbit,
                new NameDB(name),
                new GeoSurveyableDB { PointsRequired = geoPoints },
            });
            OrbitProcessor.ProcessEntity(ent, _epoch);
            return ent;
        }

        Entity AddMoon(Entity parent, string name, double mass, double radius_m, double sma_m, uint geoPoints, double e)
        {
            if (!parent.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var parentMass = massVolumeDB.MassDry;
            double smaAu = Distance.MToAU(sma_m);
            var orbit = OrbitDB.FromAsteroidFormat(parent, parentMass, mass, smaAu, e, 0, 0, 0, 0, _epoch);
            var ent = Entity.Create();
            var pos = new PositionDB();
            _sys.AddEntity(ent, new BaseDataBlob[]
            {
                pos,
                MassVolumeDB.NewFromMassAndRadius_m(mass, radius_m),
                orbit,
                new NameDB(name),
                new GeoSurveyableDB { PointsRequired = geoPoints },
            });
            OrbitProcessor.ProcessEntity(ent, _epoch);
            return ent;
        }

        static void AttachBridge(Entity ship, AdminLevel level)
        {
            var admin = new AdminSpaceDB();
            admin.CommanderSeats.Add(new AdminSpaceAbilityState(level, "command-bridge"));
            ship.SetDataBlob(admin);
            // Bridge levels: reach wider than Ship comes from a Flag Bridge with a Flag Officer (docs/plans/bridge-levels-review.md).
            BridgeTestKit.FlagForAdminLevel(ship, level);
        }

        static void SeatCaptain(Entity ship, int rank = 6)
        {
            var db = CommanderFactory.CreateShipCaptain(ship.Manager!.Game);
            db.Rank = rank;
            var officer = CommanderFactory.Create(ship.Manager, ship.FactionOwnerID, db);
            if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            shipShipInfoDB.CommanderID = officer.Id;
            db.AssignedTo = ship.Id;
        }

        Entity MakeSurveyShip(Entity parent, Vector3 abs, Entity faction, string name)
        {
            var ship = MakeFueledWarpShip(parent, abs, faction, name);
            // A survey ship carries a Crust Surveyor when its faction has the Crust Survey tech (the tech
            // unlocks the component), otherwise a Surface Surveyor.
            bool crust = faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
                         && GeoSurveyLevels.FactionSurveyTierCap(factionInfo) >= GeoSurveyLevels.CrustLevel;
            ship.SetDataBlob(new GeoSurveyAbilityDB { Speed = 600, CrustSpeed = crust ? 600u : 0u });
            return ship;
        }

        Entity MakeTanker(Entity parent, Vector3 abs, Entity faction, string name)
        {
            var ship = MakeFueledWarpShip(parent, abs, faction, name);
            if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            shipInfoDB.Tanker = true;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var fuel = factionInfoDB.Data.CargoGoods.GetAny("methalox");
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            cargoStorageDB.AddCargoByUnit(fuel!, 20_000_000);
            return ship;
        }

        Entity MakeFueledWarpShip(Entity parent, Vector3 abs, Entity faction, string name)
        {
            var pos = new PositionDB { AbsolutePosition = abs };
            var warp = new WarpAbilityDB { MaxSpeed = 1e7, EnergyType = "electricity" };
            var energy = new EnergyGenAbilityDB(_epoch)
            {
                EnergyType = new TestEnergyType(),
                EnergyStored = { ["electricity"] = 1e12 },
                EnergyStoreMax = { ["electricity"] = 1e12 },
            };
            var ship = Entity.Create();
            _sys.AddEntity(ship, new BaseDataBlob[]
            {
                pos,
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
                warp,
                energy,
                new ActionQueueDB(),
                new ShipInfoDB(),
                new NameDB(name, faction.Id, name),
            });
            pos.SetParent(parent);
            ship.FactionOwnerID = faction.Id;
            ship.SetDataBlob(OrbitDB.FromPosition(parent, ship, _epoch));
            OrbitProcessor.ProcessEntity(ship, _epoch);

            var thrust = new NewtonThrustAbilityDB("test-fuel")
            {
                ThrustInNewtons = 1e9,
                ExhaustVelocity = 10_000,
                FuelBurnRate = 1e9 / 10_000,
            };
            if (!ship.TryGetDataBlob<MassVolumeDB>(out var shipMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double wet = shipMassVolumeDB.MassTotal;
            double dry = wet / Math.Exp(20_000 / thrust.ExhaustVelocity);
            thrust.SetFuel(Math.Max(wet - dry, 1), wet);
            ship.SetDataBlob(thrust);

            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionInfoDB.Data;
            data.Unlock("methalox");
            var fuel = data.CargoGoods.GetAny("methalox");
            thrust.FuelType = fuel!.UniqueID;
            var storage = new CargoStorageDB(fuel.CargoTypeID, 1e12);
            storage.AddCargoByUnit(fuel, 1_000_000);
            ship.SetDataBlob(storage);
            return ship;
        }

        static bool HasSurveySubgoal(Entity ship, Goal parent)
        {
            if (!ship.TryGetDataBlob<GoalsDB>(out var goals) || goals.ActiveGoal == null)
                return false;
            return goals.ActiveGoal.ParentGoalId == parent.Id
                   && goals.ActiveGoal.Type == GoalType.ServeyBodies;
        }

        static bool IsSurveying(Entity ship)
        {
            return ship.TryGetDataBlob<ActionQueueDB>(out var q)
                   && q.ActionList.Any(a => a is GeoSurveyOrder && a.Status != ActionStatus.Failed);
        }

        string Describe(Scene scene)
        {
            string Body(Entity e)
            {
                e.TryGetDataBlob<GeoSurveyableDB>(out var g);
                var done = g != null && g.IsSurveyComplete(scene.Fleet.FactionOwnerID);
                var left = g != null && g.GeoSurveyStatus.TryGetValue(scene.Fleet.FactionOwnerID, out var v) ? v : g?.PointsRequired;
                var n = e.TryGetDataBlob<NameDB>(out var ndb) ? ndb.DefaultName : e.Id.ToString();
                return $"{n}:done={done} left={left}";
            }

            string Ship(Entity s)
            {
                var g = s.TryGetDataBlob<GoalsDB>(out var gd) && gd.ActiveGoal != null
                    ? $"{gd.ActiveGoal.Type}:{gd.ActiveGoal.Status} tgt={gd.ActiveGoal.TargetEntityID} '{gd.ActiveGoal.Message}'"
                    : "no-goal";
                var q = s.TryGetDataBlob<ActionQueueDB>(out var aq)
                    ? string.Join(",", aq.ActionList.Select(x => $"{x.GetType().Name}:{x.Status}"))
                    : "";
                var n = s.TryGetDataBlob<NameDB>(out var ndb) ? ndb.DefaultName : s.Id.ToString();
                double fuelFrac = -1;
                if (FuelSituation.TryGetFuelMass(s, out _, out var stored, out var cap) && cap > 0)
                    fuelFrac = stored / cap;
                return $"{n} [{g}] fuel={fuelFrac:0.00} queue=[{q}]";
            }

            return $"t={_sys.StarSysDateTime:u} fleetGoal={scene.Goal.Status} '{scene.Goal.Message}' "
                   + $"{Body(scene.Mars)}; {Body(scene.Phobos)}; {Body(scene.Deimos)} | "
                   + $"{Ship(scene.SurveyorA)}; {Ship(scene.SurveyorB)}; {Ship(scene.Tanker)}";
        }

        class AsteroidScene
        {
            public Entity Fleet = null!;
            public Goal Goal = null!;
            public Entity SurveyorA = null!;
            public Entity Tanker = null!;
            public Entity Anchor = null!;
            public Entity Near = null!;
            public Entity Mid = null!;
            public Entity Far = null!;
        }

        class Scene
        {
            public Entity Faction = null!;
            public Entity Fleet = null!;
            public Goal Goal = null!;
            public Entity SurveyorA = null!;
            public Entity SurveyorB = null!;
            public Entity Tanker = null!;
            public Entity Mars = null!;
            public Entity Phobos = null!;
            public Entity Deimos = null!;
            public Entity Mercury = null!;
            public Entity Earth = null!;
            public Entity Luna = null!;
        }

        class TestEnergyType : ICargoable
        {
            public int ID => 0;
            public string UniqueID => "electricity";
            public string CargoTypeID => "energy";
            public string Name => "electricity";
            public long MassPerUnit => 0;
            public double VolumePerUnit => 0;
        }
    }
}
