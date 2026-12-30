using System;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// A short tank captures into an ellipse. A captain refuses the warp when even that is out of reach.
    /// </summary>
    public class CaptureEllipseTests
    {
        static readonly Game Game = InitializeGame();
        StarSystem _sys = null!;
        DateTime _epoch;
        internal DateTime Epoch => _epoch;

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
            _sys.Initialize(Game, "Capture", -1);
            _sys.IncrementExternalObserver(priority: true);
            _epoch = _sys.StarSysDateTime;
        }

        [Test]
        public void CaptureOrbitAtNinetyPercentSoi_IsBound()
        {
            var (mars, ship, r, mu) = MarsAndShip(deltaV: 1);
            if (!mars.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            double soi = OrbitMath.GetSOIRadius(orbitDB);
            double ra = OrbitMath.SoiCaptureFraction * soi;
            var pos = new Vector3(r, 0, 0);
            double a = (r + ra) / 2.0;
            double vCap = Math.Sqrt(mu * (2.0 / r - 1.0 / a));
            var ke = OrbitMath.KeplerFromPositionAndVelocity(mu, pos, new Vector3(0, vCap, 0), _epoch);

            Assert.Less(ke.Eccentricity, 1, "apoapsis at 90% of the sphere must be an ellipse");
            Assert.LessOrEqual(ke.Apoapsis, soi, "apoapsis must stay inside the sphere");
            Assert.Greater(ke.Apoapsis, r);
        }

        [Test]
        public void HyperbolicLeftover_BudgetBetweenCaptureAndCircularise_Captures()
        {
            var speeds = MarsSpeeds();
            double budget = (speeds.CaptureDv + speeds.CirculariseDv) / 2.0;
            var (mars, ship, _, _) = MarsAndShip(budget);
            Place(mars, ship, speeds.R, speeds.Hyperbolic);
            double fuelBefore = FuelMass(ship);
            if (!mars.TryGetDataBlob<OrbitDB>(out var marsOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            double soi = OrbitMath.GetSOIRadius(marsOrbitDB);

            var action = RunCircularise(ship);

            Assert.AreEqual(ActionStatus.Succeeded, action.Status, action.FailureMessage);
            Assert.That(action.Details, Does.StartWith("Elliptical orbit around"));
            Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit));
            Assert.Less(orbit!.Eccentricity, 1);
            Assert.GreaterOrEqual(orbit.Eccentricity, 0.05, "a partial burn is not a full circularise");
            Assert.LessOrEqual(orbit.Apoapsis, soi * OrbitMath.SoiCaptureFraction * 1.01);
            Assert.Less(FuelMass(ship), fuelBefore);
        }

        [Test]
        public void HyperbolicLeftover_BudgetUnderCapture_FailsWithoutSpending()
        {
            var speeds = MarsSpeeds();
            double budget = speeds.CaptureDv * 0.5;
            var (mars, ship, _, _) = MarsAndShip(budget);
            Place(mars, ship, speeds.R, speeds.Hyperbolic);
            double fuelBefore = FuelMass(ship);
            if (!ship.TryGetDataBlob<OrbitDB>(out var shipOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            double eBefore = shipOrbitDB.Eccentricity;

            var action = RunCircularise(ship);

            Assert.AreEqual(ActionStatus.Failed, action.Status);
            Assert.AreEqual("not enough ΔV", action.FailureMessage);
            Assert.AreEqual(fuelBefore, FuelMass(ship));
            if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            Assert.GreaterOrEqual(orbitDB.Eccentricity, 1);
            if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB2)) throw new KeyNotFoundException(nameof(OrbitDB));
            Assert.AreEqual(eBefore, orbitDB2.Eccentricity);
        }

        [Test]
        public void BudgetThatPaysCircularise_EndsNearCircular()
        {
            var speeds = MarsSpeeds();
            var (mars, ship, _, _) = MarsAndShip(speeds.CirculariseDv + 500);
            Place(mars, ship, speeds.R, speeds.Hyperbolic);

            var action = RunCircularise(ship);

            Assert.AreEqual(ActionStatus.Succeeded, action.Status, action.FailureMessage);
            Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit));
            Assert.Less(orbit!.Eccentricity, 0.05);
        }

        [Test]
        public void Ellipse_BudgetTrimsButCannotCircularise_SucceedsLower()
        {
            var (mars, ship, r, mu) = MarsAndShip(1);
            double e = 0.4;
            double a = r / (1.0 - e);
            double v = Math.Sqrt(mu * (2.0 / r - 1.0 / a));
            double vCirc = Math.Sqrt(mu / r);
            double circDv = v - vCirc;
            Assert.Greater(circDv, 1, "precondition: the trim is more than the 0.01 m/s snap");
            SetBudget(ship, circDv * 0.5);
            Place(mars, ship, r, v);
            if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            double eBefore = orbitDB.Eccentricity;

            var action = RunCircularise(ship);

            Assert.AreEqual(ActionStatus.Succeeded, action.Status, action.FailureMessage);
            Assert.That(action.Details, Does.StartWith("Elliptical orbit around"));
            Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit));
            Assert.Less(orbit!.Eccentricity, eBefore);
            Assert.GreaterOrEqual(orbit.Eccentricity, 0.05);
        }

        [Test]
        public void InWellMoveTo_QueuesTheEllipse()
        {
            var speeds = MarsSpeeds();
            double budget = (speeds.CaptureDv + speeds.CirculariseDv) / 2.0;
            var (mars, ship, _, _) = MarsAndShip(budget);
            Place(mars, ship, speeds.R, speeds.Hyperbolic);
            var goal = new Goal(GoalType.MoveTo) { TargetEntityID = mars.Id };

            var queued = new MoveToPlan().Plan(ship, goal, _epoch);

            Assert.AreEqual(GoalStatus.Active, queued.Status, queued.Message);
            Assert.IsNotNull(queued.Actions);
            Assert.AreEqual(1, queued.Actions.Count, queued.Message);
            Assert.IsInstanceOf<CirculariseAction>(queued.Actions[0]);

            RunCircularise(ship, (CirculariseAction)queued.Actions[0]);
            if (ship.TryGetDataBlob<ActionQueueDB>(out var queue))
                queue.ActionList.Clear();

            PlanResult done = default;
            for (int i = 0; i < 4 && done.Status != GoalStatus.Completed; i++)
            {
                done = new MoveToPlan().Plan(ship, goal, _epoch);
                if (done.Status == GoalStatus.Completed)
                    break;
                Assert.AreEqual(GoalStatus.Active, done.Status, done.Message);
                var next = done.Actions.OfType<CirculariseAction>().Single();
                RunCircularise(ship, next);
                if (ship.TryGetDataBlob<ActionQueueDB>(out queue))
                    queue.ActionList.Clear();
            }

            Assert.AreEqual(GoalStatus.Completed, done.Status, done.Message);
            Assert.That(done.Message, Does.StartWith("Elliptical orbit around"));
            goal.Status = GoalStatus.Completed;
            goal.Message = done.Message;
            ShipLogBook.NoteOutcome(ship, goal, _epoch);
            if (!ship.TryGetDataBlob<ShipLogDB>(out var shipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
            Assert.That(shipLogDB.Entries[^1].Text,
                Does.StartWith("Arrived at Mars. Elliptical orbit around"));
        }

        [Test]
        public void CaptainedShip_UnderCapture_RefusesTheWarp()
        {
            var (ship, mars) = EarthShipAimedAtMars(budget: 1, captained: true);

            bool ok = MovePlanner.TryBuildMoveActions(ship, mars, out var actions, out string reason, _epoch);

            Assert.IsFalse(ok);
            Assert.That(reason, Does.StartWith("Not enough Δv to orbit"));
            Assert.IsFalse(actions.OfType<WarpMoveAction>().Any());

            var goal = new Goal(GoalType.MoveTo)
            {
                TargetEntityID = mars.Id,
                Status = GoalStatus.Failed,
                Message = reason,
            };
            ShipLogBook.NoteOutcome(ship, goal, _epoch);
            if (!ship.TryGetDataBlob<ShipLogDB>(out var shipShipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
            string text = shipShipLogDB.Entries[^1].Text;
            Assert.That(text, Does.StartWith("Could not reach Mars."));
            Assert.That(text, Does.Contain("Not enough Δv to orbit"));
        }

        [Test]
        public void EmptyChair_UnderCapture_StillPlotsWarpAndCircularise()
        {
            var (ship, mars) = EarthShipAimedAtMars(budget: 1, captained: false);

            Assert.IsTrue(MovePlanner.TryBuildMoveActions(ship, mars, out var actions, out string reason, _epoch), reason);
            Assert.IsInstanceOf<WarpMoveAction>(actions[0]);
            Assert.IsInstanceOf<CirculariseAction>(actions[1]);
        }

        [Test]
        public void DivingLeftover_ShortOfCircularise_RaisesPeriapsisToTheLowOrbit()
        {
            var (mars, ship, low, mu) = MarsAndShip(1);
            double r = low * 3;
            var vel = Diving(mu, r);
            double toCircular = Math.Sqrt(mu / r + vel.Length() * vel.Length() - 2 * Math.Sqrt(mu / r) * vel.Y);
            double raise = RaiseCost(ship, mars, r, vel);
            Assert.Less(raise, toCircular * 0.9, "precondition: the raise is cheaper than the circularise");
            SetBudget(ship, (raise + toCircular) / 2);
            PlaceVelocity(mars, ship, r, vel);
            double fuelBefore = FuelMass(ship);
            var goal = new Goal(GoalType.MoveTo) { TargetEntityID = mars.Id };

            var queued = new MoveToPlan().Plan(ship, goal, _epoch);

            Assert.AreEqual(GoalStatus.Active, queued.Status, queued.Message);
            var action = queued.Actions.OfType<CirculariseAction>().Single();
            RunCircularise(ship, action);
            Assert.AreEqual(ActionStatus.Succeeded, action.Status, action.FailureMessage);
            Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit));
            Assert.Less(orbit!.Eccentricity, 1);
            Assert.GreaterOrEqual(orbit.Periapsis, low * 0.999);
            Assert.Less(FuelMass(ship), fuelBefore, "the raise is paid for");
            if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            Assert.That((raise + toCircular) / 2 - thrust.DeltaV, Is.EqualTo(raise).Within(raise * 0.02 + 1));

            if (ship.TryGetDataBlob<ActionQueueDB>(out var queue))
                queue.ActionList.Clear();
            // The rest of the tank may trim the ellipse; it stays clear of the body.
            var done = new MoveToPlan().Plan(ship, goal, _epoch);
            for (int i = 0; i < 3 && done.Status == GoalStatus.Active; i++)
            {
                RunCircularise(ship, done.Actions.OfType<CirculariseAction>().Single());
                queue?.ActionList.Clear();
                done = new MoveToPlan().Plan(ship, goal, _epoch);
            }
            Assert.AreEqual(GoalStatus.Completed, done.Status, done.Message);
            Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var held));
            if (!mars.TryGetDataBlob<MassVolumeDB>(out var body)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            Assert.Greater(held!.Periapsis, body.RadiusInM);
        }

        [Test]
        public void DivingLeftover_ShortOfTheLowOrbit_StillClearsTheBody()
        {
            var (mars, ship, low, mu) = MarsAndShip(1);
            if (!mars.TryGetDataBlob<MassVolumeDB>(out var body)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var vel = Diving(mu, low);
            double raise = RaiseCost(ship, mars, low, vel);
            PlaceVelocity(mars, ship, low, vel);
            SetBudget(ship, 1);
            var option = MovePlanner.Evaluate(ship, mars, _epoch);
            double least = MovePlanner.DeltaVFrom(option.Single(o => o.Mode == MoveMode.NewtonianTransfer).Reason);
            Assert.That(least, Is.GreaterThan(1).And.LessThan(raise));
            SetBudget(ship, (least + raise) / 2);

            var action = RunCircularise(ship);

            Assert.AreEqual(ActionStatus.Succeeded, action.Status, action.FailureMessage);
            Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit));
            Assert.Greater(orbit!.Periapsis, body.RadiusInM);
            Assert.Less(orbit.Periapsis, low);
        }

        [Test]
        public void DivingLeftover_TooLittleDeltaV_FailsWithoutSpending()
        {
            var (mars, ship, low, mu) = MarsAndShip(10);
            PlaceVelocity(mars, ship, low, Diving(mu, low));
            double fuelBefore = FuelMass(ship);
            var goal = new Goal(GoalType.MoveTo) { TargetEntityID = mars.Id };

            var plan = new MoveToPlan().Plan(ship, goal, _epoch);

            Assert.AreEqual(GoalStatus.Failed, plan.Status, plan.Message);
            Assert.That(plan.Message, Does.Contain("Δv to clear Mars"));
            var action = RunCircularise(ship);
            Assert.AreEqual(ActionStatus.Failed, action.Status);
            Assert.AreEqual("not enough ΔV", action.FailureMessage);
            Assert.AreEqual(fuelBefore, FuelMass(ship));
        }

        [Test]
        public void CaptainedShip_TooSlowToOrbit_RefusesTheWarp()
        {
            var (ship, mars) = EarthShipAimedAtMars(budget: 100, captained: true);
            if (!ship.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
            var earth = orbit.Parent!;
            double r = MoveMath.GetRelativeFutureState(ship, _epoch).pos.Length();
            PlaceVelocity(earth, ship, r, new Vector3(0, 500, 0));

            bool ok = MovePlanner.TryBuildMoveActions(ship, mars, out var actions, out string reason, _epoch);

            Assert.IsFalse(ok);
            Assert.That(reason, Does.StartWith("Not enough Δv to orbit"));
            Assert.IsFalse(actions.OfType<WarpMoveAction>().Any());
        }

        /// <summary>Falling steeply at <paramref name="r"/>, slower than a circular orbit, on a path through the body.</summary>
        static Vector3 Diving(double mu, double r)
        {
            double speed = 0.8 * Math.Sqrt(mu / r);
            return new Vector3(-0.95 * speed, Math.Sqrt(1 - 0.95 * 0.95) * speed, 0);
        }

        double RaiseCost(Entity ship, Entity body, double r, Vector3 vel)
        {
            var pos = new Vector3(r, 0, 0);
            double mu = OrbitMath.SGP(body, ship);
            Assert.IsTrue(MovePlanner.ThroughBody(body, mu, pos, vel), "precondition: the path goes through the body");
            var circ = OrbitMath.GetStateVectors3D(OrbitMath.KeplerCircularFromPosition(mu, pos, _epoch), _epoch).velocity;
            double budget = (circ - vel).Length() * 0.999;
            Assert.IsTrue(MovePlanner.TryArrivalBurn(ship, body, pos, vel, budget, _epoch, out bool circular, out bool hold, out var raised, out _));
            Assert.IsFalse(circular || hold);
            return (raised - vel).Length();
        }

        void PlaceVelocity(Entity body, Entity ship, double r, Vector3 vel)
        {
            var bodyAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(body, _epoch);
            if (!ship.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
            pos.SetParent(body);
            pos.RelativePosition = new Vector3(r, 0, 0);
            pos.AbsolutePosition = bodyAbs + pos.RelativePosition;
            ship.SetDataBlob(OrbitDB.FromVelocity(body, ship, vel, _epoch));
        }

        (double R, double Mu, double CaptureDv, double CirculariseDv, double Hyperbolic) MarsSpeeds()
        {
            var (mars, ship, r, mu) = MarsAndShip(1);
            if (!mars.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            double soi = OrbitMath.GetSOIRadius(orbitDB);
            double ra = OrbitMath.SoiCaptureFraction * soi;
            double a = (r + ra) / 2.0;
            double vCirc = Math.Sqrt(mu / r);
            double vEsc = Math.Sqrt(2.0 * mu / r);
            double vCap = Math.Sqrt(mu * (2.0 / r - 1.0 / a));
            double vHyper = vEsc + (vEsc - vCap) * 0.25;
            return (r, mu, vHyper - vCap, vHyper - vCirc, vHyper);
        }

        (Entity Mars, Entity Ship, double R, double Mu) MarsAndShip(double deltaV)
        {
            var sol = TestingUtilities.BasicSol(_sys);
            const double marsMass = 0.64174e24;
            if (!sol.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var orbit = OrbitDB.FromAsteroidFormat(sol, massVolumeDB.MassDry,
                marsMass, 1.524, 0, 0, 0, 0, 0, _epoch);
            var mars = Entity.Create();
            _sys.AddEntity(mars, new BaseDataBlob[]
            {
                new PositionDB(),
                MassVolumeDB.NewFromMassAndRadius_m(marsMass, 3_396_200),
                orbit,
                new NameDB("Mars"),
            });
            OrbitProcessor.ProcessEntity(mars, _epoch);

            var faction = FactionFactory.CreateFaction(Game, "cap-" + Guid.NewGuid().ToString("N"));
            var ship = Entity.Create();
            double r = OrbitMath.LowOrbitRadius(mars);
            var marsAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(mars, _epoch);
            var pos = new PositionDB { AbsolutePosition = marsAbs + new Vector3(r, 0, 0) };
            _sys.AddEntity(ship, new BaseDataBlob[]
            {
                pos,
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
                new NameDB("burner"),
                new ShipInfoDB(),
                new ActionQueueDB(),
            });
            pos.SetParent(mars);
            ship.FactionOwnerID = faction.Id;
            AttachFuel(ship, faction, deltaV);
            double mu = OrbitMath.SGP(mars, ship);
            return (mars, ship, r, mu);
        }

        internal void Place(Entity mars, Entity ship, double r, double speed)
        {
            var marsAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(mars, _epoch);
            if (!ship.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
            pos.SetParent(mars);
            pos.RelativePosition = new Vector3(r, 0, 0);
            pos.AbsolutePosition = marsAbs + pos.RelativePosition;
            ship.SetDataBlob(OrbitDB.FromVelocity(mars, ship, new Vector3(0, speed, 0), _epoch));
        }

        internal (Entity Ship, Entity Mars) EarthShipAimedAtMars(double budget, bool captained)
        {
            var sol = TestingUtilities.BasicSol(_sys);
            var earth = AddBody(sol, "Earth", 5.972e24, 6_371_000, 1.0);
            var mars = AddBody(sol, "Mars", 0.64174e24, 3_396_200, 1.524);
            var faction = FactionFactory.CreateFaction(Game, "gate-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var earthMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double leo = earthMassVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, _epoch);
            var pos = new PositionDB { AbsolutePosition = earthAbs + new Vector3(leo, 0, 0) };
            var ship = Entity.Create();
            _sys.AddEntity(ship, new BaseDataBlob[]
            {
                pos,
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
                new WarpAbilityDB { MaxSpeed = 1e7, EnergyType = "electricity" },
                new NameDB("pilot"),
                new ShipInfoDB(),
                new ActionQueueDB(),
            });
            pos.SetParent(earth);
            ship.FactionOwnerID = faction.Id;
            ship.SetDataBlob(OrbitDB.FromPosition(earth, ship, _epoch));
            OrbitProcessor.ProcessEntity(ship, _epoch);
            AttachFuel(ship, faction, budget);
            if (captained)
            {
                var commander = CommanderFactory.Create(_sys, faction.Id, CommanderFactory.CreateShipCaptain(Game));
                if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                shipInfoDB.CommanderID = commander.Id;
            }
            return (ship, mars);
        }

        Entity AddBody(Entity sol, string name, double mass, double radius, double smaAu)
        {
            if (!sol.TryGetDataBlob<MassVolumeDB>(out var solMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var orbit = OrbitDB.FromAsteroidFormat(sol, solMassVolumeDB.MassDry,
                mass, smaAu, 0, 0, 0, 0, 0, _epoch);
            var body = Entity.Create();
            _sys.AddEntity(body, new BaseDataBlob[]
            {
                new PositionDB(),
                MassVolumeDB.NewFromMassAndRadius_m(mass, radius),
                orbit,
                new NameDB(name),
            });
            OrbitProcessor.ProcessEntity(body, _epoch);
            return body;
        }

        void AttachFuel(Entity ship, Entity faction, double deltaV)
        {
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionInfoDB.Data;
            data.Unlock("methalox");
            var fuel = data.CargoGoods.GetAny("methalox");
            Assert.IsNotNull(fuel);
            var thrust = new NewtonThrustAbilityDB(fuel!.UniqueID)
            {
                ThrustInNewtons = 1e9,
                ExhaustVelocity = 10_000,
                FuelBurnRate = 1e6,
            };
            ship.SetDataBlob(thrust);
            var storage = new CargoStorageDB(fuel.CargoTypeID, 1e12);
            ship.SetDataBlob(storage);
            SetBudget(ship, deltaV);
        }

        void SetBudget(Entity ship, double deltaV)
        {
            if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            if (!ship.TryGetDataBlob<MassVolumeDB>(out var mass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var faction = ship.FactionOwnerID;
            Assert.IsTrue(Game.GlobalManager.TryGetGlobalEntityById(faction, out var factionEntity));
            if (!factionEntity.TryGetDataBlob<FactionInfoDB>(out var factionEntityFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var fuel = factionEntityFactionInfoDB.Data.CargoGoods.GetAny("methalox");
            double dry = mass.MassDry;
            double fuelMass = Math.Max(1, dry * (Math.Exp(deltaV / thrust.ExhaustVelocity) - 1));
            long units = Math.Max(1, (long)Math.Round(fuelMass / fuel!.MassPerUnit));
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            double have = storage.GetMassStored(fuel, false);
            if (have > 0)
                storage.AddRemoveCargoByMass(fuel, -have);
            storage.AddCargoByUnit(fuel, units);
            mass.UpdateMassTotal(storage);
            thrust.SetFuel(storage.GetMassStored(fuel, false), mass.MassTotal);
        }

        double FuelMass(Entity ship)
        {
            if (!ship.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var getFactionOwnerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var fuel = getFactionOwnerFactionInfoDB.Data.CargoGoods.GetAny("methalox");
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            return cargoStorageDB.GetMassStored(fuel!, false);
        }

        CirculariseAction RunCircularise(Entity ship, CirculariseAction? action = null)
        {
            action ??= CirculariseAction.CreateCommand(ship, _epoch);
            if (!ship.HasDataBlob<ActionQueueDB>())
                ship.SetDataBlob(new ActionQueueDB());
            if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            if (!queue.ActionList.Contains(action))
                queue.Enqueue(action);

            var processor = Game.ProcessorManager.GetInstanceProcessor(nameof(ActionQueueProcessor));
            processor.ProcessEntity(ship, _epoch);
            if (action.Status is ActionStatus.Failed or ActionStatus.Succeeded)
                return action;

            var until = _epoch + TimeSpan.FromHours(6);
            for (var t = _epoch + TimeSpan.FromMinutes(1); t <= until; t += TimeSpan.FromMinutes(1))
            {
                NewtonSimpleProcessor.ProcessEntity(ship, t);
                processor.ProcessEntity(ship, t);
                if (action.Status is ActionStatus.Failed or ActionStatus.Succeeded)
                    return action;
            }
            return action;
        }
    }
}
