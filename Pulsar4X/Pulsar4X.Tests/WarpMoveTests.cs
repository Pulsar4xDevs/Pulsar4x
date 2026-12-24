using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Events;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// Contracts around warp intercept, exit points, and the Kepler drop-in used by
    /// WarpMoveProcessor.SetOrbitHereSimpleNewt.
    /// </summary>
    public class WarpMoveTests
    {
        private const double EpsilonLen = 1.0; // metres — same "oops" threshold as OrbitDB.FromVelocity

        private static Game _game = InitializeGame();
        private static StarSystem _starSys = null!;

        private static Game InitializeGame()
        {
            var modLoader = new ModLoader();
            var modDataStore = new ModDataStore();
            modLoader.LoadModManifest("Data/basemod/modInfo.json", modDataStore);
            modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", modDataStore);
            var game = new Game(new NewGameSettings(), modDataStore);
            // TimeStep is otherwise Task.Run and the test would race it.
            game.Settings.EnforceSingleThread = true;
            game.Settings.StrictNewtonion = true;
            return game;
        }

        [SetUp]
        public void SetUp()
        {
            // A fresh system each test: Initialize() does not clear entities, and leftover
            // WarpMovingDBs from other tests get processed by ProcessSystem.
            // TimePulse skips Stasis systems. A faction ship would otherwise promote
            // the new system to Background (10× slower orbit hotloops) via
            // HasFactionEntities — same as an unfocused system in-game. Pin it
            // Foreground like the player's focused map.
            foreach (var sys in _game.Systems)
                sys.SetActivityStateInternal(SystemActivityState.Stasis);
            _starSys = new StarSystem();
            _starSys.Initialize(_game, "Sol", -1);
            _starSys.IncrementExternalObserver(priority: true);
        }

        #region GetRalitivePosition

        [Test]
        public void GetRalitivePosition_EntityEntity_IsFirstMinusSecond()
        {
            var a = AddBody(new Vector3(10_000, 0, 0));
            var b = AddBody(new Vector3(0, 0, 0));

            var ab = MoveMath.GetRalitivePosition(a, b);
            Assert.AreEqual(10_000, ab.X, EpsilonLen, "a relative to b should be a - b");
            Assert.AreEqual(0, ab.Y, EpsilonLen);
            Assert.AreEqual(0, ab.Z, EpsilonLen);
        }

        [Test]
        public void GetRalitivePosition_EntityThenPoint_IsEntityMinusPoint()
        {
            var parent = AddBody(new Vector3(1_000, 0, 0));
            var exitAbs = new Vector3(4_000, 0, 0);

            var result = MoveMath.GetRalitivePosition(parent, exitAbs);
            Assert.AreEqual(-3_000, result.X, EpsilonLen,
                "old (Entity, Vector3) overload is entity minus point — parent as seen from the exit");
        }

        [Test]
        public void GetRalitivePosition_PointThenEntity_IsPointMinusEntity()
        {
            var parent = AddBody(new Vector3(1_000, 0, 0));
            var exitAbs = new Vector3(4_000, 0, 0);

            var result = MoveMath.GetRalitivePosition(exitAbs, parent);
            Assert.AreEqual(3_000, result.X, EpsilonLen,
                "new (Vector3, Entity) overload is point minus entity — exit as seen from the parent");
        }

        [Test]
        public void GetRalitivePosition_SnapshotIgnoresOrbitAtLaterTime()
        {
            var sol = TestingUtilities.BasicSol(_starSys);
            var epoch = new DateTime(2000, 1, 1);
            var planet = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);

            var later = epoch + TimeSpan.FromDays(90);
            var futureAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(planet, later);
            if (!planet.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var blobAbs = positionDB.AbsolutePosition;
            var exitAbs = futureAbs + new Vector3(200_000, 0, 0);

            var fromBlob = MoveMath.GetRalitivePosition(exitAbs, planet);
            var fromFuture = exitAbs - futureAbs;

            Assert.AreNotEqual(0, (futureAbs - blobAbs).Length(),
                "sanity: planet has moved in 90 days so blob-now and future pos must differ");
            Assert.Greater((fromBlob - fromFuture).Length(), 1_000,
                "snapshot relative pos is not the same as relative pos at 'later' — drop-in needs a DateTime");
        }

        #endregion

        #region Intercept and ExitPointAbsolute

        /// <summary>
        /// Two-tier warp (24 Dec 2026): the Superluminal drive flies at 1 to 5 c. The intercept search steps at 1% of
        /// the target's period and refines; at these speeds it must still meet Jupiter where Jupiter is on arrival.
        /// </summary>
        [TestCase(1.0)]
        [TestCase(5.0)]
        public void GetInterceptPosition_EarthToJupiter_AtLightSpeedAndAbove(double fractionOfC)
        {
            var sol = TestingUtilities.BasicSol(_starSys);
            var epoch = new DateTime(2000, 1, 1);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var jupiter = AddOrbitingBody(sol, 1.898e27, 69_911_000, smaAu: 5.2, epoch);
            if (!jupiter.TryGetDataBlob<OrbitDB>(out var jupiterOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
            var from = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            double speed = fractionOfC * Stringify.LightSecondMetres;

            var (exit, eti) = WarpMath.GetInterceptPosition_m(from, speed, jupiterOrbit, epoch);
            double flight = (eti - epoch).TotalSeconds;
            var jupiterAtExit = OrbitMath.GetAbsolutePosition(jupiterOrbit, eti);
            var jupiterNow = OrbitMath.GetAbsolutePosition(jupiterOrbit, epoch);
            double direct = (jupiterNow - from).Length() / speed;

            Assert.That(flight, Is.GreaterThan(0));
            Assert.That((exit - jupiterAtExit).Length(), Is.LessThan(1), "the exit is Jupiter's position at the exit time");
            Assert.That((exit - from).Length() / speed, Is.EqualTo(flight).Within(1.0), "flying the leg at this speed arrives at the exit time, within a second");
            Assert.That(flight, Is.EqualTo(direct).Within(0.01 * direct), "Jupiter barely moves in the light time");
            Assert.That((jupiterAtExit - jupiterNow).Length(), Is.GreaterThan(1e6), "the target did move: the solver led it");
        }

        [Test]
        public void GetInterceptPosition_OrbitTarget_AlreadyIncludesOffset()
        {
            var (ship, planet, offset, start) = MakeShipAndOrbitingPlanet();

            var intercept = WarpMath.GetInterceptPosition(ship, planet, start, offset);
            if (!planet.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            var bodyAtIntercept = OrbitMath.GetAbsolutePosition(orbitDB, intercept.etiDateTime);
            var expectedExit = bodyAtIntercept + offset;

            Assert.AreEqual(0, (intercept.position - expectedExit).Length(), 10,
                "intercept.position is already body(t) + offset, not the body's centre");
        }

        [Test]
        public void WarpMovingDB_ExitPointAbsolute_MustNotAddOffsetTwice()
        {
            var (ship, planet, offset, _) = MakeShipAndOrbitingPlanet();

            // Constructor starts the intercept search at StarSysDateTime, not at the
            // planet orbit epoch we used to build the scene. Using a different clock
            // here picks a different point on the same 1 AU circle (same magnitude,
            // different X/Y) and is not a double-offset.
            var startTime = ship.StarSysDateTime;
            var intercept = WarpMath.GetInterceptPosition(ship, planet, startTime, offset);
            var moveDB = new WarpMovingDB(ship, planet, offset, default);

            Assert.AreEqual(offset, moveDB.ExitPointrelative, "relative exit is the planning offset");
            Assert.AreEqual(startTime, moveDB.EntryDateTime,
                "constructor EntryDateTime is StarSysDateTime; intercept must use that same instant");

            var extraOffset = (moveDB.ExitPointAbsolute - intercept.position).Length();
            Assert.AreEqual(0, extraOffset, 10,
                "ExitPointAbsolute must equal intercept.position computed at EntryDateTime. " +
                "If this fails by about |offset|, the constructor is adding offset a second time.");

            if (!planet.TryGetDataBlob<OrbitDB>(out var planetOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            var bodyAtExit = OrbitMath.GetAbsolutePosition(planetOrbitDB, moveDB.PredictedExitTime);
            var expectedAbs = bodyAtExit + offset;
            Assert.AreEqual(0, (moveDB.ExitPointAbsolute - expectedAbs).Length(), 10,
                "ExitPointAbsolute should be one offset from the body at PredictedExitTime");
        }

        /// <summary>
        /// Live start: WarpMoveAction sets WarpMovingDB (OnSetToEntity strips OrbitDB)
        /// then TryStartWarp recomputes the intercept. GetAbsoluteFuturePosition used to
        /// fall through to (0,0) because MoveType was still Orbit with no orbit blob,
        /// so the search ran as if the ship sat at the sun.
        /// </summary>
        [Test]
        public void GetAbsoluteFuturePosition_AfterWarpBlobStripsOrbit_IsNotTheOrigin()
        {
            var (ship, planet, offset, start) = MakeShipInEarthOrbit();
            var before = (Vector3)MoveMath.GetAbsoluteFuturePosition(ship, start);
            Assert.Greater(before.Length(), 1e10, "precondition: ship is near 1 AU, not the sun");

            ship.SetDataBlob(new WarpMovingDB(ship, planet, offset, default));

            Assert.IsFalse(ship.HasDataBlob<OrbitDB>(), "OnSetToEntity must have stripped the orbit");
            if (!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Assert.AreEqual(PositionDB.MoveTypes.Orbit, shipPositionDB.MoveType,
                "MoveType stays Orbit until MoveStateProcessor; that is the live footgun");

            var after = (Vector3)MoveMath.GetAbsoluteFuturePosition(ship, start);
            Assert.Greater(after.Length(), 1e10,
                "future pos must not become the system origin after the orbit blob is gone");
            Assert.Less((after - before).Length(), 1e7,
                "stripped-orbit fallback should be the last AbsolutePosition, not a new Kepler");
        }

        [Test]
        public void TryStartWarp_AfterOrbitRemoved_AimsFromShipNotSun()
        {
            var (ship, planet, offset, start) = MakeShipInEarthOrbit();
            AttachWarpEnergy(ship);
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var startAbs = positionDB.AbsolutePosition;

            var moveDB = new WarpMovingDB(ship, planet, offset, default);
            ship.SetDataBlob(moveDB);
            Assert.IsFalse(ship.HasDataBlob<OrbitDB>());

            Assert.IsTrue(WarpMoveProcessor.TryStartWarp(ship, moveDB, start),
                "precondition: batteries are charged");

            if (!planet.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            var bodyAtExit = OrbitMath.GetAbsolutePosition(orbitDB, moveDB.PredictedExitTime);
            var exitError = (moveDB.ExitPointAbsolute - (bodyAtExit + offset)).Length();
            var flightDist = (moveDB.ExitPointAbsolute - (Vector3)moveDB._position).Length();
            var flightTime = (moveDB.PredictedExitTime - start).TotalSeconds;
            if (!ship.TryGetDataBlob<WarpAbilityDB>(out var warpAbilityDB)) throw new KeyNotFoundException(nameof(WarpAbilityDB));
            var expectedDist = warpAbilityDB.MaxSpeed * flightTime;

            Assert.Multiple(() =>
            {
                Assert.Greater(((Vector3)moveDB._position).Length(), 1e10,
                    "bubble start is the ship at Earth, not the sun");
                Assert.Less(((Vector3)moveDB._position - startAbs).Length(), 1e7,
                    "bubble start should match the ship's AbsolutePosition at start");
                Assert.Less(exitError, 1e6,
                    "ExitPointAbsolute must be the body at PredictedExitTime plus offset, not a sun-relative guess");
                Assert.AreEqual(0, flightDist - expectedDist, 1e6,
                    "PredictedExitTime must be the travel time from the ship's start, not from the origin");
            });
        }

        [Test]
        public void TryStartWarp_EarthToPhobos_ExitIsNearPhobosAtEti()
        {
            var sol = TestingUtilities.BasicSol(_starSys);
            var epoch = new DateTime(2000, 1, 1);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var phobos = AddMoon(mars, 1.06e16, 11_266, sma_m: 9_376_000, epoch);

            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = AddShip(earth, 1e6, earthAbs + new Vector3(6_571_000, 0, 0));
            ship.SetDataBlob(OrbitDB.FromPosition(earth, ship, epoch));
            OrbitProcessor.ProcessEntity(ship, epoch);
            AttachWarpEnergy(ship);

            var offset = new Vector3(13_000, 0, 0);
            var moveDB = new WarpMovingDB(ship, phobos, offset, default);
            ship.SetDataBlob(moveDB);
            Assert.IsTrue(WarpMoveProcessor.TryStartWarp(ship, moveDB, epoch));

            if (!phobos.TryGetDataBlob<OrbitDB>(out var phobosOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            var phobosAtExit = OrbitMath.GetAbsolutePosition(phobosOrbitDB, moveDB.PredictedExitTime);
            var miss = (moveDB.ExitPointAbsolute - (phobosAtExit + offset)).Length();
            var flightDist = (moveDB.ExitPointAbsolute - (Vector3)moveDB._position).Length();
            var flightTime = (moveDB.PredictedExitTime - epoch).TotalSeconds;
            if (!ship.TryGetDataBlob<WarpAbilityDB>(out var shipWarpAbilityDB)) throw new KeyNotFoundException(nameof(WarpAbilityDB));
            var expectedDist = shipWarpAbilityDB.MaxSpeed * flightTime;

            Assert.Multiple(() =>
            {
                Assert.Less(miss, 1e6,
                    "live TryStartWarp intercept must be at Phobos(eti)+offset, not a point aimed from the sun");
                Assert.AreEqual(0, flightDist - expectedDist, 1e6,
                    "eti must be the flight time from Earth, not from the origin");
            });
        }

        #endregion

        #region SOI parent switch



        /// <summary>
        /// Phobos SOI is smaller than a surface offset, so drop-in parents to Mars.
        ///
        /// This is the SetOrbitHereSimpleNewt branch (soi &lt; |offset|): r is Mars-relative,
        /// leftover v is still start-parent-relative (relative warp mode). That leftover is
        /// often enough for e ≥ 1 around Mars — that is the relative-mode rule, not a
        /// malformed orbit. Hyperbolic elements with finite a, e, µ are valid; Period is
        /// stored as MaxValue because there is no closed period.
        ///
        /// Failures that still matter: NaN/zero Kepler, parent still Phobos, r ≈ |offset|
        /// (used the Phobos frame), or r inside Mars (mixed-time ExitPointAbsolute vs Mars).
        /// </summary>
        [Test]
        public void WarpDropIn_Phobos_ParentsToMarsWithFiniteTrajectory()
        {
            var sol = TestingUtilities.BasicSol(_starSys);
            var epoch = new DateTime(2000, 1, 1);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var phobos = AddMoon(mars, 1.06e16, 11_266, sma_m: 9_376_000, epoch);

            if (!phobos.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            var phobosSoi = OrbitMath.GetSOIRadius(orbitDB);
            var offset = new Vector3(13_000, 0, 0);
            Assert.Less(phobosSoi, offset.Length(), "precondition: Phobos cannot keep this stop");

            // Circular around Sol so leftover v is start-parent-relative (Sol), as relative
            // mode stores it. Not transformed into Mars's frame on exit.
            var shipMass = 1e6;
            var shipStartAbs = new Vector3(1.0e11, 0, 0);
            var ship = AddShip(sol, shipMass, shipStartAbs);
            ship.SetDataBlob(OrbitDB.FromPosition(sol, ship, epoch));

            var moveDB = new WarpMovingDB(ship, phobos, offset, default);
            Assert.AreEqual(0, moveDB.EndpointTargetOrbit.StandardGravParameter, 0,
                "CreateWarpOnly / default endpoint orbit takes the FromKeplerElements path");

            var at = moveDB.PredictedExitTime;
            if (!phobos.TryGetDataBlob<OrbitDB>(out var orbitDB2)) throw new KeyNotFoundException(nameof(OrbitDB));
            var targetSoi = OrbitMath.GetSOIRadius(orbitDB2);
            Assert.Less(targetSoi, moveDB.ExitPointrelative.Length());

            // Same branch as SetOrbitHereSimpleNewt when soi < |offset|.
            var orbitalParent = phobos.GetSOIParentEntity();
            if (!orbitalParent!.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var combinedMass = shipMass + massVolumeDB.MassTotal;
            var sgp = GeneralMath.StandardGravitationalParameter(combinedMass);
            var parentAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(orbitalParent, at);
            var r = moveDB.ExitPointAbsolute - parentAbs;
            var ke = OrbitMath.KeplerFromPositionAndVelocity(sgp, r, moveDB.SavedNewtonionVector, at);

            AssertKeplerWellFormed(ke, "Kepler from Phobos parent-switch drop-in");

            var newOrbit = OrbitDB.FromKeplerElements(orbitalParent, shipMass, ke, at);
            ship.SetDataBlob(newOrbit);
            OrbitProcessor.ProcessEntity(ship, at);

            AssertOrbitWellFormed(newOrbit, "OrbitDB after Phobos parent-switch drop-in");

            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var pos2 = positionDB.RelativePosition;
            var posFromOrbit = OrbitMath.GetPosition(newOrbit, at);
            if (!mars.TryGetDataBlob<MassVolumeDB>(out var marsMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var marsRadius = marsMassVolumeDB.RadiusInM;
            if (!phobos.TryGetDataBlob<OrbitDB>(out var orbitDB3)) throw new KeyNotFoundException(nameof(OrbitDB));
            var phobosR = OrbitMath.GetPosition(orbitDB3, at).Length();
            double rLen = r.Length();

            Assert.Multiple(() =>
            {
                Assert.AreSame(mars, orbitalParent, "too-small SOI must parent the ship to Mars, not Phobos");
                Assert.AreSame(mars, newOrbit.Parent, "OrbitDB.Parent must be Mars");
                if (!ship.TryGetDataBlob<PositionDB>(out var positionDB2)) throw new KeyNotFoundException(nameof(PositionDB));
                Assert.AreSame(mars, positionDB2.Parent, "PositionDB.Parent must be Mars");

                AssertFiniteVec(pos2, "PositionDB.RelativePosition");
                AssertFiniteVec(posFromOrbit, "OrbitMath.GetPosition at epoch");

                Assert.Greater(rLen, marsRadius,
                    "Mars-relative r is inside Mars (Phobos-frame offset used as Mars-relative, " +
                    "or ExitPointAbsolute vs Mars at different times).");
                Assert.Greater(rLen, offset.Length() * 10,
                    "r is still ~the Phobos-relative offset; parent switch did not change frame");
                Assert.Less(rLen, 1e11,
                    "r is heliocentric-scale; drop-in parented to Sol or used an absolute vector as Mars-relative");
                // Intercept residual + frozen ExitPointAbsolute vs Mars(at) can shift |r|
                // vs Phobos SMA by thousands of km. That is not "inside Mars" or "13 km offset".
                Assert.Greater(rLen, phobosR * 0.5, "|r| much closer than Phobos — mixed-time intercept?");
                Assert.Less(rLen, phobosR * 2.0, "|r| much farther than Phobos — mixed-time intercept?");

                Assert.Greater(pos2.Length(), marsRadius, "PositionDB after attach is inside Mars");
            });
        }

        [Test]
        public void LargeBodySoi_LargerThanOffset_MeansOrbitTheTarget()
        {
            var sol = TestingUtilities.BasicSol(_starSys);
            var epoch = new DateTime(2000, 1, 1);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);

            if (!earth.TryGetDataBlob<OrbitDB>(out var earthOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            var soi = OrbitMath.GetSOIRadius(earthOrbitDB);
            var offset = new Vector3(200_000, 0, 0); // LEO-ish

            Assert.Greater(soi, offset.Length(),
                "Earth-class body: planned offset sits inside SOI, so drop-in should parent to the target");
        }

        #endregion



        #region Earth to Phobos warp order

        public enum EarthStartOrbit
        {
            /// <summary>Circular prograde LEO. Leftover v is ~7.8 km/s into Mars — often hyperbolic.</summary>
            CircularPrograde,
            /// <summary>Circular retrograde LEO (i = π).</summary>
            CircularRetrograde,
            /// <summary>e = 0.4 prograde, periapsis at the LEO radius.</summary>
            EccentricPrograde,
            /// <summary>
            /// Earth-relative leftover equals circular speed around Mars at the predicted
            /// drop-in r, so the relative-mode dump should be a near-circular Mars orbit.
            /// </summary>
            LeftoverCircularAtMars,
            /// <summary>Same as LeftoverCircularAtMars but retrograde around Mars.</summary>
            LeftoverCircularAtMarsRetrograde,
        }

        public static IEnumerable EarthToBodyStartOrbits()
        {
            foreach (EarthStartOrbit kind in Enum.GetValues(typeof(EarthStartOrbit)))
            {
                yield return new TestCaseData(kind, true).SetName($"{kind}-Phobos");
                yield return new TestCaseData(kind, false).SetName($"{kind}-Mars");
            }
        }

        /// <summary>
        /// In-game MoveTo codeflow: CommandTranslator → AssignGoal → warp → drop-in
        /// (WakeActionQueue → agent Plan from the world as it is) → next TimePulse
        /// (circularise Execute) → keep pulsing until the MoveTo goal itself completes.
        /// Must not start a second warp. Phobos SOI is smaller than a low-orbit offset,
        /// so drop-in parents to Mars; Mars is the destination well for both cases.
        /// </summary>
        [Test, TestCaseSource(nameof(EarthToBodyStartOrbits))]
        public void WarpOrder_EarthToPhobos_ArrivesOnTimeInPlaceWithWellFormedOrbit(
            EarthStartOrbit startOrbit, bool destIsPhobos)
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            // Real Phobos e=0.0151; tests used e=0 and missed the in-game Fail.
            var phobos = AddMoon(mars, 1.06e16, 11_266, sma_m: 9_376_000, epoch, eccentricity: 0.0151);
            mars.SetDataBlob(new SystemBodyInfoDB { BodyType = BodyType.Terrestrial });
            phobos.SetDataBlob(new SystemBodyInfoDB { BodyType = BodyType.Moon });

            Entity dest = destIsPhobos ? phobos : mars;
            Entity expectedParent = mars;

            var faction = CreateTestFaction("move-to-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var earthMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = earthMassVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            // The thrust blob says 20 km/s, but the cargo is only a short burn until the tank is filled.
            // Phobos now flies a real transfer. Mars still circularises on the blob the test used to build.
            if (destIsPhobos)
                FillTank(ship);

            var offsetGuess = new Vector3(OrbitMath.LowOrbitRadius(dest), 0, 0);
            ApplyEarthStartOrbit(startOrbit, ship, earth, mars, dest, epoch, offsetGuess);
            var offset = PhobosWarpOffset(ship, dest);
            if (startOrbit is EarthStartOrbit.LeftoverCircularAtMars
                or EarthStartOrbit.LeftoverCircularAtMarsRetrograde)
            {
                ApplyEarthStartOrbit(startOrbit, ship, earth, mars, dest, epoch, offset);
                offset = PhobosWarpOffset(ship, dest);
            }

            if (destIsPhobos)
            {
                if (!phobos.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
                var phobosSoi = OrbitMath.GetSOIRadius(orbitDB);
                Assert.Less(phobosSoi, offset.Length(), "precondition: drop-in parents to Mars");
            }

            var dropIns = new List<(int entityId, DateTime at)>();
            WarpMoveProcessor.TestDropIn = (entity, at) => dropIns.Add((entity.Id, at));
            try
            {
                // Same seam as CommandTranslator.TranslateMoveToBody.
                var goal = new Goal(GoalType.MoveTo) { TargetEntityID = dest.Id };
                AgentProcessor.AssignGoal(ship, goal);
                Assert.AreNotEqual(GoalStatus.Failed, goal.Status, DescribeMove(ship, goal));
                Assert.IsTrue(ship.HasDataBlob<WarpMovingDB>(),
                    "AssignGoal should have planned and started warp. " + DescribeMove(ship, goal));

                if (!ship.TryGetDataBlob<WarpMovingDB>(out var moveDB)) throw new KeyNotFoundException(nameof(WarpMovingDB));
                Assert.IsTrue(moveDB.HasStarted, "bubble should have started. " + DescribeMove(ship, goal));
                var eti = moveDB.PredictedExitTime;
                var exitAbs = moveDB.ExitPointAbsolute;
                Assert.Greater(eti, epoch, "intercept is in the future");
                AssertFiniteVec(exitAbs, "ExitPointAbsolute at warp start");

                AdvanceTo(eti);

                Assert.AreEqual(1, dropIns.Count,
                    "drop-in must run once at PredictedExitTime. " + DescribeMove(ship, goal));
                Assert.IsFalse(ship.HasDataBlob<WarpMovingDB>(),
                    "bubble is gone after arrival; a second warp must not have started. "
                    + DescribeMove(ship, goal));
                if (destIsPhobos)
                {
                    Assert.IsTrue(
                        ship.HasDataBlob<OrbitDB>()
                        || ship.HasDataBlob<NewtonSimpleMoveDB>()
                        || TransferBurnQueued(ship),
                        "drop-in leftover Kepler, circularise burn, or transfer. " + DescribeMove(ship, goal));
                }
                else
                {
                    Assert.IsTrue(
                        ship.HasDataBlob<OrbitDB>() || ship.HasDataBlob<NewtonSimpleMoveDB>(),
                        "drop-in leftover Kepler or circularise SimpleNewt. " + DescribeMove(ship, goal));
                }

                var dropAt = dropIns[0].at;
                if (!ship.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
                var rel = pos.RelativePosition;
                if (!dest.TryGetDataBlob<OrbitDB>(out var destOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
                var destAbsAtDrop = OrbitMath.GetAbsolutePosition(destOrbitDB, dropAt);
                if (!mars.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var marsRadius = massVolumeDB.RadiusInM;
                var absAtDrop = (Vector3)MoveMath.GetAbsoluteFuturePosition(ship, dropAt);

                Assert.Multiple(() =>
                {
                    Assert.AreEqual(ship.Id, dropIns[0].entityId);
                    Assert.AreEqual(eti, dropAt,
                        "drop-in datetime is PredictedExitTime, not a later hotloop");

                    Assert.AreSame(expectedParent, pos.Parent, "PositionDB.Parent");
                    AssertFiniteVec(rel, "PositionDB.RelativePosition");
                    AssertFiniteVec(pos.AbsolutePosition, "PositionDB.AbsolutePosition");
                    Assert.Less((absAtDrop - exitAbs).Length(), 1e6,
                        "ship absolute pos at drop-in should be the intercept exit");
                    Assert.Less((absAtDrop - (destAbsAtDrop + offset)).Length(), 1e6,
                        "ship should be one offset from the destination body at drop-in");
                    Assert.Greater(rel.Length(), marsRadius, "Mars-relative r is inside Mars");
                });

                // Price the replan at drop-in, before the next minute starts the burn.
                TripPreview? preview = null;
                double fuelAtPlan = 0;
                double massAtPlan = 0;
                double goNowDv = 0;
                if (destIsPhobos)
                {
                    preview = MovePlanner.Preview(ship, dest, _starSys.StarSysDateTime);
                    if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
                    fuelAtPlan = newtonThrustAbilityDB.TotalFuel_kg;
                    if (!ship.TryGetDataBlob<MassVolumeDB>(out var shipMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                    massAtPlan = shipMassVolumeDB.MassTotal;
                    Assert.AreEqual(DepartureTiming.BestWindow, preview.Timing, DescribeMove(ship, goal));
                    Assert.GreaterOrEqual(preview.WaitSeconds, 0);
                    goNowDv = GoNowDeltaV(ship, dest);
                    Assert.LessOrEqual(preview.DeltaV, goNowDv + 1e-3,
                        "Best window spends no more Δv than leaving now. " + DescribeMove(ship, goal));
                    TestContext.WriteLine(
                        $"{startOrbit}-Phobos wait={preview.WaitSeconds:0}s dv={preview.DeltaV:0} goNow={goNowDv:0}");
                }

                if (!destIsPhobos)
                {
                    // Hyperbolic leftover starts CirculariseAction, which strips OrbitDB until
                    // SimpleNewt completes. Wait for that before asserting a settled Kepler.
                    var circDeadline = eti + TimeSpan.FromDays(2);
                    while (ship.HasDataBlob<NewtonSimpleMoveDB>()
                           && _starSys.StarSysDateTime < circDeadline)
                        AdvanceTo(_starSys.StarSysDateTime + TimeSpan.FromMinutes(1));

                    Assert.IsFalse(ship.HasDataBlob<NewtonSimpleMoveDB>(),
                        "circularise should have finished. " + DescribeMove(ship, goal));
                    Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit),
                        "circularise / drop-in left an orbit. " + DescribeMove(ship, goal));

                    var now = _starSys.StarSysDateTime;
                    OrbitProcessor.ProcessEntity(ship, now);
                    var posFromOrbit = OrbitMath.GetPosition(orbit!, now);
                    if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                    rel = positionDB.RelativePosition;

                    Assert.Multiple(() =>
                    {
                        AssertOrbitWellFormed(orbit!, $"{startOrbit} orbit after circularise");
                        Assert.AreSame(expectedParent, orbit!.Parent, "SOI parent after circularise");
                        Assert.Less(orbit.Eccentricity, 0.05, "circularise left a near-circular orbit");
                        AssertFiniteVec(posFromOrbit, "OrbitMath.GetPosition after circularise");
                        Assert.Less((rel - posFromOrbit).Length(), 1e3,
                            "PositionDB.RelativePosition must match the orbit equations after circularise");
                    });
                }

                if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
                Assert.IsFalse(queue.ActionList.Any(a => a is WarpMoveAction && a.IsRunning),
                    "warp action must have finished at drop-in. " + DescribeMove(ship, goal));

                // In-game: next TimePulse after drop-in. Same-time follow-on after Split()
                // plus HandleOrder's GameGlobalDateTime lag both need this extra step.
                AdvanceTo(eti + TimeSpan.FromMinutes(1));
                Assert.AreEqual(1, dropIns.Count,
                    "must not warp again after drop-in. " + DescribeMove(ship, goal));
                Assert.IsFalse(ship.HasDataBlob<WarpMovingDB>(),
                    "must not start another warp after drop-in. " + DescribeMove(ship, goal));
                Assert.IsFalse(queue.ActionList.Any(a => a is WarpMoveAction
                                                         && a.Status is ActionStatus.Queued or ActionStatus.Running),
                    "must not have queued another warp. " + DescribeMove(ship, goal));

                if (!destIsPhobos)
                {
                    bool circulariseStarted = ship.HasDataBlob<NewtonSimpleMoveDB>()
                        || queue.ActionList.Any(a =>
                            (a is CirculariseAction or NewtonSimpleAction)
                            && a.Status is ActionStatus.Running or ActionStatus.Succeeded);
                    bool alreadyParked = ship.TryGetDataBlob<OrbitDB>(out var afterOrbit)
                        && afterOrbit.Eccentricity < 0.05
                        && afterOrbit.Parent == expectedParent;
                    Assert.IsTrue(circulariseStarted || alreadyParked || goal.Status == GoalStatus.Completed,
                        "expected circularise / parked orbit / completed goal after the next timestep. "
                        + DescribeMove(ship, goal));
                }
                else if (startOrbit is EarthStartOrbit.CircularPrograde
                         or EarthStartOrbit.CircularRetrograde
                         or EarthStartOrbit.EccentricPrograde)
                {
                    // Leftover e around Mars: circularise first (then flip if retrograde, then match).
                    Assert.That(goal.Message, Does.StartWith("Circularise to match")
                        .Or.StartWith("Flip orbit to match"),
                        "the replan circularises or flips around Mars first. " + DescribeMove(ship, goal));
                    if (!ship.TryGetDataBlob<ActionQueueDB>(out var queueAfter)) throw new KeyNotFoundException(nameof(ActionQueueDB));
                    Assert.IsTrue(queueAfter.ActionList.Any(a =>
                            (a is CirculariseAction or MatchOrbitAction)
                            && (a.Status is ActionStatus.Queued or ActionStatus.Running)),
                        "circularise or match is queued. " + DescribeMove(ship, goal));
                }

                // Mars parks in a couple of days. Phobos waits out the window the preview just priced.
                var deadline = eti + TimeSpan.FromDays(2);
                if (destIsPhobos)
                {
                    double seconds = Math.Max(preview!.EtaSeconds, preview.WaitSeconds);
                    if (!double.IsFinite(seconds) || seconds < 0)
                        seconds = 0;
                    deadline = dropAt + TimeSpan.FromSeconds(seconds) + TimeSpan.FromDays(1);
                    foreach (var burn in queue.ActionList.OfType<NewtonThrustAction>())
                    {
                        var afterBurn = burn.NodeDateTime + TimeSpan.FromDays(1);
                        if (afterBurn > deadline)
                            deadline = afterBurn;
                    }
                    // MatchOrbit after circularise: Hohmann window can be months out.
                    // Preview at drop-in is the circularise bill (wait=0), so extend explicitly.
                    deadline = dropAt + TimeSpan.FromDays(120);
                }

                while (goal.Status is not (GoalStatus.Completed or GoalStatus.Failed)
                       && _starSys.StarSysDateTime < deadline)
                {
                    // After circularise, MatchOrbit may wait months for a Hohmann window.
                    // Coarse steps once we are coasting; stay fine-grained near burns.
                    var step = TimeSpan.FromMinutes(30);
                    if (destIsPhobos
                        && !ship.HasDataBlob<NewtonSimpleMoveDB>()
                        && (_starSys.StarSysDateTime - dropAt).TotalDays > 1)
                        step = TimeSpan.FromHours(12);
                    AdvanceTo(_starSys.StarSysDateTime + step);
                    Assert.AreEqual(1, dropIns.Count,
                        "MoveTo must not warp again while working the goal. " + DescribeMove(ship, goal));
                    Assert.IsFalse(ship.HasDataBlob<WarpMovingDB>(),
                        "MoveTo must not start another warp. " + DescribeMove(ship, goal));
                }

                Assert.AreEqual(GoalStatus.Completed, goal.Status,
                    "MoveTo should complete. " + DescribeMove(ship, goal));
                Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var finalOrbit), "finished on an orbit");
                AssertOrbitWellFormed(finalOrbit!, "final orbit");
                Assert.AreSame(expectedParent, finalOrbit!.Parent);
                if (!ship.TryGetDataBlob<PositionDB>(out var positionDB2)) throw new KeyNotFoundException(nameof(PositionDB));
                Assert.Greater(positionDB2.RelativePosition.Length(), marsRadius);
                if (destIsPhobos)
                {
                    AssertArrivedMatchingPhobos(ship, mars, phobos);
                    if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var shipNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
                    double burned = fuelAtPlan - shipNewtonThrustAbilityDB.TotalFuel_kg;
                    if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB2)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
                    double ve = newtonThrustAbilityDB2.ExhaustVelocity;
                    double goNowFuel = OrbitMath.TsiolkovskyFuelUse(massAtPlan, ve, goNowDv);
                    if (double.IsFinite(goNowFuel) && goNowFuel > 0 && burned > 0)
                        Assert.LessOrEqual(burned, goNowFuel * 1.05 + 1,
                            "fuel burned after drop-in stays within the depart-now bill. " + DescribeMove(ship, goal));
                }
            }
            finally
            {
                WarpMoveProcessor.TestDropIn = null;
            }
        }

        /// <summary>
        /// One long tick past arrival must not fling a fueled ship out of Mars's well.
        /// The transfer may still be waiting; it must not have failed.
        /// </summary>
        [Test]
        public void WarpOrder_EarthToPhobos_SurvivesOneLongTickPastArrival_WithADrive_SurvivesOneLongTick()
        {
            var (ship, mars, goal, eti) = StartPhobosLongTick("long-tick-drive", fillTank: true);

            AdvanceTo(eti + TimeSpan.FromDays(1));

            Assert.IsFalse(ship.HasDataBlob<WarpMovingDB>(), "must not still be warping. " + DescribeMove(ship, goal));
            Assert.AreNotEqual(GoalStatus.Failed, goal.Status, DescribeMove(ship, goal));
            Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit), DescribeMove(ship, goal));
            AssertOrbitWellFormed(orbit!, "orbit after long tick");
            Assert.AreSame(mars, orbit!.Parent, "still parented to Mars, not escaped to Sol");
            bool nearCircular = orbit.Eccentricity < 0.05;
            bool transferQueued = TransferBurnQueued(ship);
            Assert.IsTrue(nearCircular || transferQueued,
                "near circular, or a transfer-window burn still queued. " + DescribeMove(ship, goal));
            AssertStaysInMarsSoi(ship, mars, goal);
        }

        /// <summary>
        /// The ship this test used to build has no usable Δv once the burn reconciles the tank.
        /// The goal fails with the Δv sentence and the ship stays bound to Mars.
        /// </summary>
        [Test]
        public void WarpOrder_EarthToPhobos_SurvivesOneLongTickPastArrival_WithAnEmptyTank_StaysBoundToMars()
        {
            var (ship, mars, goal, eti) = StartPhobosLongTick("long-tick-empty", fillTank: false);

            AdvanceTo(eti + TimeSpan.FromDays(1));

            Assert.IsFalse(ship.HasDataBlob<WarpMovingDB>(), "must not still be warping. " + DescribeMove(ship, goal));
            Assert.AreNotEqual(GoalStatus.Completed, goal.Status,
                "empty tank must not finish matching Phobos. " + DescribeMove(ship, goal));
            Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit), DescribeMove(ship, goal));
            AssertOrbitWellFormed(orbit!, "orbit after long tick");
            Assert.AreSame(mars, orbit!.Parent, "still parented to Mars, not escaped to Sol");
            Assert.Less(orbit.Eccentricity, 1, "bound, not a hyperbola. " + DescribeMove(ship, goal));
            AssertStaysInMarsSoi(ship, mars, goal);
        }

        /// <summary>
        /// A warp leaves now. Departure timing does not change the warp's arrival.
        /// </summary>
        [Test]
        public void Timing_IsIgnoredForWarp()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var faction = CreateTestFaction("warp-timing-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            ship.SetDataBlob(OrbitDB.FromPosition(earth, ship, epoch));
            OrbitProcessor.ProcessEntity(ship, epoch);

            var best = MovePlanner.Preview(ship, mars, epoch,
                new MoveOrderOptions(MoveDriveChoice.Warp, DepartureTiming.BestWindow));
            var now = MovePlanner.Preview(ship, mars, epoch,
                new MoveOrderOptions(MoveDriveChoice.Warp, DepartureTiming.DepartNow));

            Assert.IsTrue(best.Feasible, best.Reason);
            Assert.IsTrue(now.Feasible, now.Reason);
            Assert.AreEqual("Warp", best.Mode);
            Assert.AreEqual("Warp", now.Mode);
            Assert.AreEqual(0, best.WaitSeconds);
            Assert.AreEqual(0, now.WaitSeconds);
            Assert.AreEqual(best.EtaSeconds, now.EtaSeconds, 1.0);
            Assert.IsTrue(best.LocalTransferAfterWarp);
            Assert.IsEmpty(best.Timings);
            Assert.IsEmpty(now.Timings);
        }

        /// <summary>
        /// After the drop-in the Newtonian replan uses the timing stored on the goal.
        /// Depart now does not leave later than Best window.
        /// </summary>
        [Test]
        public void Goal_KeepsTheTimingAcrossAWarpDropIn()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var phobos = AddMoon(mars, 1.06e16, 11_266, sma_m: 9_376_000, epoch, eccentricity: 0.0151);
            phobos.SetDataBlob(new SystemBodyInfoDB { BodyType = BodyType.Moon });
            var faction = CreateTestFaction("timing-drop-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var offset = new Vector3(OrbitMath.LowOrbitRadius(phobos), 0, 0);

            var shipNow = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            var shipBest = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            FillTank(shipNow);
            FillTank(shipBest);
            ApplyEarthStartOrbit(EarthStartOrbit.CircularPrograde, shipNow, earth, mars, phobos, epoch, offset);
            ApplyEarthStartOrbit(EarthStartOrbit.CircularPrograde, shipBest, earth, mars, phobos, epoch, offset);

            var goalNow = new Goal(GoalType.MoveTo)
            {
                TargetEntityID = phobos.Id,
                Timing = DepartureTiming.DepartNow,
            };
            var goalBest = new Goal(GoalType.MoveTo)
            {
                TargetEntityID = phobos.Id,
                Timing = DepartureTiming.BestWindow,
            };
            AgentProcessor.AssignGoal(shipNow, goalNow);
            AgentProcessor.AssignGoal(shipBest, goalBest);
            Assert.IsTrue(shipNow.HasDataBlob<WarpMovingDB>() && shipBest.HasDataBlob<WarpMovingDB>());
            if (!shipNow.TryGetDataBlob<WarpMovingDB>(out var warpMovingDB)) throw new KeyNotFoundException(nameof(WarpMovingDB));
            var eti = warpMovingDB.PredictedExitTime;
            if (!shipBest.TryGetDataBlob<WarpMovingDB>(out var shipBestWarpMovingDB)) throw new KeyNotFoundException(nameof(WarpMovingDB));
            var etiBest = shipBestWarpMovingDB.PredictedExitTime;
            if (etiBest > eti)
                eti = etiBest;

            AdvanceTo(eti);

            Assert.AreEqual(DepartureTiming.DepartNow, goalNow.Timing);
            Assert.AreEqual(DepartureTiming.BestWindow, goalBest.Timing);
            // Leftover e circularises around Mars first; the stored timing is kept for the
            // MatchOrbit replan that follows (see CircularPrograde-Phobos for the full flight).
            Assert.That(goalNow.Message, Does.StartWith("Circularise to match"), DescribeMove(shipNow, goalNow));
            Assert.That(goalBest.Message, Does.StartWith("Circularise to match"), DescribeMove(shipBest, goalBest));
            Assert.IsTrue(shipNow.HasDataBlob<NewtonSimpleMoveDB>()
                          || (shipNow.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB) ? actionQueueDB : throw new KeyNotFoundException(nameof(ActionQueueDB))).ActionList.Any(a => a is CirculariseAction),
                DescribeMove(shipNow, goalNow));
            Assert.IsTrue(shipBest.HasDataBlob<NewtonSimpleMoveDB>()
                          || (shipBest.TryGetDataBlob<ActionQueueDB>(out var shipBestActionQueueDB) ? shipBestActionQueueDB : throw new KeyNotFoundException(nameof(ActionQueueDB))).ActionList.Any(a => a is CirculariseAction),
                DescribeMove(shipBest, goalBest));
        }

        (Entity ship, Entity mars, Goal goal, DateTime eti) StartPhobosLongTick(string name, bool fillTank)
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var phobos = AddMoon(mars, 1.06e16, 11_266, sma_m: 9_376_000, epoch, eccentricity: 0.0151);
            phobos.SetDataBlob(new SystemBodyInfoDB { BodyType = BodyType.Moon });

            var faction = CreateTestFaction(name + "-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            if (fillTank)
                FillTank(ship);
            ApplyEarthStartOrbit(EarthStartOrbit.CircularPrograde, ship, earth, mars, phobos, epoch,
                new Vector3(OrbitMath.LowOrbitRadius(phobos), 0, 0));

            var goal = new Goal(GoalType.MoveTo) { TargetEntityID = phobos.Id };
            AgentProcessor.AssignGoal(ship, goal);
            Assert.IsTrue(ship.HasDataBlob<WarpMovingDB>(), DescribeMove(ship, goal));
            if (!ship.TryGetDataBlob<WarpMovingDB>(out var shipWarpMovingDB)) throw new KeyNotFoundException(nameof(WarpMovingDB));
            return (ship, mars, goal, shipWarpMovingDB.PredictedExitTime);
        }

        static void FillTank(Entity ship, double deltaV = 20_000)
        {
            if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            if (!ship.TryGetDataBlob<MassVolumeDB>(out var mass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            if (!ship.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var fuel = factionInfoDB.Data.CargoGoods.GetAny(thrust.FuelType);
            Assert.IsNotNull(fuel);
            double dry = mass.MassDry;
            double fuelMass = dry * (Math.Exp(deltaV / thrust.ExhaustVelocity) - 1);
            long units = (long)Math.Ceiling(fuelMass / Math.Max(1, fuel!.MassPerUnit));
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            double have = storage.GetMassStored(fuel, false);
            if (have > 0)
                storage.AddRemoveCargoByMass(fuel, -have);
            // AddCargoByUnit truncates (volume * count) / volume, so a full tank can land one unit short.
            long added = storage.AddCargoByUnit(fuel, units);
            Assert.That(added, Is.GreaterThan(0).And.GreaterThanOrEqualTo(units - 1));
            mass.UpdateMassTotal(storage);
            NewtonionMovementProcessor.UpdateNewtonThrustAbilityDB(ship);
            Assert.Greater(thrust.DeltaV, 1_000, "the tank can fly a local transfer");
        }

        void AssertStaysInMarsSoi(Entity ship, Entity mars, Goal goal)
        {
            var abs = (Vector3)MoveMath.GetAbsoluteFuturePosition(ship, _starSys.StarSysDateTime);
            var marsAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(mars, _starSys.StarSysDateTime);
            Assert.Less((abs - marsAbs).Length(), mars.GetSOI_m(),
                "ship flew out of Mars SOI. " + DescribeMove(ship, goal));
            AssertFiniteVec(abs, "absolute position after long tick");
        }

        static bool IsTransferBurn(EntityAction action)
            => action is NewtonThrustAction thrust && thrust.Name == "Transfer window"
               || action is SoiTransferAction;

        static bool TransferBurnQueued(Entity ship)
        {
            if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue))
                return false;
            return queue.ActionList.Any(a =>
                a.Status is ActionStatus.Queued or ActionStatus.Running && IsTransferBurn(a));
        }

        static NewtonThrustAction FirstWindowBurn(Entity ship)
        {
            if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue))
                return null!;
            return queue.ActionList.OfType<NewtonThrustAction>()
                .FirstOrDefault(a => a.Name == "Transfer window")!;
        }

        static void AssertArrivedMatchingPhobos(Entity ship, Entity mars, Entity phobos)
        {
            Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit), "finished on an orbit");
            Assert.AreSame(mars, orbit!.Parent, "parent is Mars");
            Assert.Less(orbit.Eccentricity, 0.05, "matching Phobos is near circular");
            if (!phobos.TryGetDataBlob<OrbitDB>(out var phobosOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
            double targetA = phobosOrbit.SemiMajorAxis;
            Assert.AreEqual(targetA, orbit.SemiMajorAxis, Math.Abs(targetA) * 0.01, "SMA within 1% of Phobos");
            var now = ship.StarSysDateTime;
            double separation = ((Vector3)MoveMath.GetAbsoluteFuturePosition(ship, now)
                                 - (Vector3)MoveMath.GetAbsoluteFuturePosition(phobos, now)).Length();
            // Phobos e=0.0151 → a circular match at a still sees ~a*e radial swing.
            double along = MovePlanner.AlongTrackArrivedSeparation(phobos, targetA);
            double eccentricSwing = Math.Abs(targetA) * Math.Max(phobosOrbit.Eccentricity, 0) * 2.0;
            Assert.LessOrEqual(separation, Math.Max(along, eccentricSwing + along),
                "along-track separation");
        }

        static double GoNowDeltaV(Entity ship, Entity body)
        {
            var preview = MovePlanner.Preview(ship, body, ship.StarSysDateTime,
                new MoveOrderOptions(Timing: DepartureTiming.DepartNow));
            return preview.DeltaV;
        }

        #endregion

        #region Earth to asteroid warp leftover

        /// <summary>
        /// Cornelia-class belt rock: own SOI is larger than low-orbit offset (unlike Phobos),
        /// µ is tiny versus an Earth-relative leftover dump.
        /// </summary>
        const double BeltAsteroidMassKg = 4.1e17;
        const double BeltAsteroidRadiusM = 33_963;

        /// <summary>8 Flora: basemod asteroids-main-belt.json. Same SOI>LOR leftover as Cornelia.</summary>
        const double FloraMassKg = 4.1998636540399775e18;
        const double FloraRadiusM = 73_745.5;

        [Test]
        public void LeftoverDump_AroundBeltAsteroid_RoundTripsAtEpochWithoutThrowing()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var rock = AddBeltAsteroid(sol, epoch);
            var lor = OrbitMath.LowOrbitRadius(rock);
            Assert.Greater(rock.GetSOI_m(), lor, "precondition: drop-in parents to the rock");

            var shipMass = 1e6;
            if (!rock.TryGetDataBlob<MassVolumeDB>(out var rockMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double sgp = GeneralMath.StandardGravitationalParameter(
                shipMass + rockMassVolumeDB.MassTotal);
            var r = new Vector3(lor, 0, 0);
            var vel = new Vector3(0, 7_800, 0);

            KeplerElements ke = default;
            Assert.DoesNotThrow(() =>
                ke = OrbitMath.KeplerFromPositionAndVelocity(sgp, r, vel, epoch));
            AssertKeplerWellFormed(ke, "leftover dump Kepler");
            Assert.GreaterOrEqual(ke.Eccentricity, 1, "Earth-relative dump around a belt rock is hyperbolic");

            (Vector3 pos, Vector2 v) atEpoch = default;
            Assert.DoesNotThrow(() => atEpoch = OrbitMath.GetStateVectors(ke, epoch),
                "GetStateVectors at leftover epoch must not throw Speed Result is NaN");
            AssertFiniteVec(atEpoch.pos, "round-trip r at epoch");
            Assert.AreEqual(r.Length(), atEpoch.pos.Length(), 10,
                "epoch round-trip must recover leftover r");
            Assert.AreEqual(vel.Length(), atEpoch.v.Length(), 50,
                "epoch round-trip must recover leftover speed");

            (Vector3 pos1, Vector2 v1) later = default;
            Assert.DoesNotThrow(() => later = OrbitMath.GetStateVectors(ke, epoch + TimeSpan.FromSeconds(1)),
                "GetStateVectors one second later must not throw");
            AssertFiniteVec(later.pos1, "r at epoch+1s");
            AssertFinite(later.v1.X, "vx at epoch+1s");
            AssertFinite(later.v1.Y, "vy at epoch+1s");
            Assert.Less(later.pos1.Length(), rock.GetSOI_m(),
                "GetStateVectors +1s must stay in the rock SOI, not fly to an asymptotic radius");

            var leftoverOrbit = OrbitDB.FromKeplerElements(rock, shipMass, ke, epoch);
            AssertFiniteVec(leftoverOrbit.GetPosition(epoch), "OrbitDB.GetPosition at epoch");
            var laterOrbitPos = leftoverOrbit.GetPosition(epoch + TimeSpan.FromSeconds(1));
            AssertFiniteVec(laterOrbitPos, "OrbitDB.GetPosition one second later must stay finite (Flora-class leftover)");
            Assert.AreEqual(r.Length(), laterOrbitPos.Length(), 1000,
                "OrbitDB must keep leftover true anomaly instead of integrating the hyperbola");
        }

        [Test]
        public void CirculariseCreateCommand_AfterAsteroidDropIn_DoesNotThrow()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var rock = AddBeltAsteroid(sol, epoch);
            var lor = OrbitMath.LowOrbitRadius(rock);
            Assert.Greater(rock.GetSOI_m(), lor, "precondition: drop-in parents to the rock");

            var faction = CreateTestFaction("rock-circ-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            ship.SetDataBlob(OrbitDB.FromPosition(earth, ship, epoch));
            OrbitProcessor.ProcessEntity(ship, epoch);

            Assert.IsTrue(MovePlanner.TryBuildMoveActions(ship, rock, out var actions, out var reason, epoch),
                reason);
            Assert.IsInstanceOf<WarpMoveAction>(actions[0], reason);
            if (!ship.TryGetDataBlob<ActionQueueDB>(out var shipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            shipActionQueueDB.Enqueue(actions[0]);

            var dropIns = new List<(int entityId, DateTime at)>();
            WarpMoveProcessor.TestDropIn = (entity, at) => dropIns.Add((entity.Id, at));
            try
            {
                _game.ProcessorManager.GetInstanceProcessor(nameof(ActionQueueProcessor))
                    .ProcessEntity(ship, epoch);
                Assert.IsTrue(ship.HasDataBlob<WarpMovingDB>(), "warp should have started");
                if (!ship.TryGetDataBlob<WarpMovingDB>(out var warpMovingDB)) throw new KeyNotFoundException(nameof(WarpMovingDB));
                var eti = warpMovingDB.PredictedExitTime;
                AdvanceTo(eti);
                Assert.AreEqual(1, dropIns.Count, "drop-in at PredictedExitTime");
                Assert.AreSame(rock, ship.GetSOIParentEntity(), "drop-in parents to the asteroid");

                CirculariseAction? cmd = null;
                Assert.DoesNotThrow(() => cmd = CirculariseAction.CreateCommand(ship, eti),
                    "CreateCommand at drop-in must not throw Speed Result is NaN");
                Assert.IsNotNull(cmd);
                Assert.DoesNotThrow(() => CirculariseAction.CreateCommand(ship, eti + TimeSpan.FromSeconds(1)),
                    "CreateCommand one second after drop-in must not throw");

                Assert.IsTrue(CirculariseAction.TryCompute(ship, eti, out var parent, out var startKE, out var targetKE),
                    "circularise must be computable from leftover dump");
                Assert.AreSame(rock, parent);
                AssertKeplerWellFormed(startKE, "start leftover");
                AssertKeplerWellFormed(targetKE, "circular target");
                Assert.Less(targetKE.Eccentricity, 0.05);

                Assert.DoesNotThrow(
                    () => new NewtonSimpleMoveDB(parent, startKE, targetKE, startKE.Epoch));
            }
            finally
            {
                WarpMoveProcessor.TestDropIn = null;
            }
        }

        [Test]
        public void WarpOrder_EarthToBeltAsteroid_ArrivesWithoutThrowingAndCircularises()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var rock = AddBeltAsteroid(sol, epoch);
            var lor = OrbitMath.LowOrbitRadius(rock);
            Assert.Greater(rock.GetSOI_m(), lor, "precondition: drop-in parents to the rock");

            var faction = CreateTestFaction("rock-moveto-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            ship.SetDataBlob(OrbitDB.FromPosition(earth, ship, epoch));
            OrbitProcessor.ProcessEntity(ship, epoch);

            var dropIns = new List<(int entityId, DateTime at)>();
            WarpMoveProcessor.TestDropIn = (entity, at) => dropIns.Add((entity.Id, at));
            try
            {
                var goal = new Goal(GoalType.MoveTo) { TargetEntityID = rock.Id };
                AgentProcessor.AssignGoal(ship, goal);
                Assert.AreNotEqual(GoalStatus.Failed, goal.Status, DescribeMove(ship, goal));
                Assert.IsTrue(ship.HasDataBlob<WarpMovingDB>(),
                    "AssignGoal should have started warp. " + DescribeMove(ship, goal));
                if (!ship.TryGetDataBlob<WarpMovingDB>(out var warpMovingDB)) throw new KeyNotFoundException(nameof(WarpMovingDB));
                var eti = warpMovingDB.PredictedExitTime;

                Assert.DoesNotThrow(() => AdvanceTo(eti),
                    "FinishArrival → WakeActionQueue → replan Circularise.CreateCommand must not throw");

                Assert.AreEqual(1, dropIns.Count, DescribeMove(ship, goal));
                Assert.IsFalse(ship.HasDataBlob<WarpMovingDB>(), DescribeMove(ship, goal));
                Assert.AreSame(rock, ship.GetSOIParentEntity(), "drop-in parents to the asteroid");

                var circDeadline = eti + TimeSpan.FromDays(2);
                while (ship.HasDataBlob<NewtonSimpleMoveDB>()
                       && _starSys.StarSysDateTime < circDeadline)
                    AdvanceTo(_starSys.StarSysDateTime + TimeSpan.FromMinutes(1));

                Assert.IsFalse(ship.HasDataBlob<NewtonSimpleMoveDB>(),
                    "circularise should have finished. " + DescribeMove(ship, goal));
                Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit), DescribeMove(ship, goal));
                AssertOrbitWellFormed(orbit!, "orbit after circularise");
                Assert.AreSame(rock, orbit!.Parent);
                Assert.Less(orbit.Eccentricity, 0.05, "circularise left a near-circular orbit");
                if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                Assert.Greater(positionDB.RelativePosition.Length(),
                    (rock.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2) ? massVolumeDB2 : throw new KeyNotFoundException(nameof(MassVolumeDB))).RadiusInM);

                var deadline = eti + TimeSpan.FromDays(2);
                while (goal.Status is not (GoalStatus.Completed or GoalStatus.Failed)
                       && _starSys.StarSysDateTime < deadline)
                {
                    AdvanceTo(_starSys.StarSysDateTime + TimeSpan.FromMinutes(30));
                    Assert.AreEqual(1, dropIns.Count, "must not warp again. " + DescribeMove(ship, goal));
                    Assert.IsFalse(ship.HasDataBlob<WarpMovingDB>(), DescribeMove(ship, goal));
                }

                Assert.AreEqual(GoalStatus.Completed, goal.Status, DescribeMove(ship, goal));
            }
            finally
            {
                WarpMoveProcessor.TestDropIn = null;
            }
        }

        [Test]
        public void WarpOrder_EarthToBeltAsteroid_SurvivesOneLongTickPastArrival()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var rock = AddBeltAsteroid(sol, epoch);

            var faction = CreateTestFaction("rock-long-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            ship.SetDataBlob(OrbitDB.FromPosition(earth, ship, epoch));
            OrbitProcessor.ProcessEntity(ship, epoch);

            var goal = new Goal(GoalType.MoveTo) { TargetEntityID = rock.Id };
            AgentProcessor.AssignGoal(ship, goal);
            Assert.IsTrue(ship.HasDataBlob<WarpMovingDB>(), DescribeMove(ship, goal));
            if (!ship.TryGetDataBlob<WarpMovingDB>(out var warpMovingDB)) throw new KeyNotFoundException(nameof(WarpMovingDB));
            var eti = warpMovingDB.PredictedExitTime;

            Assert.DoesNotThrow(() => AdvanceTo(eti + TimeSpan.FromDays(1)),
                "one-day tick past asteroid arrival must not throw Speed Result is NaN");

            Assert.IsFalse(ship.HasDataBlob<WarpMovingDB>(), DescribeMove(ship, goal));
            Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit), DescribeMove(ship, goal));
            AssertOrbitWellFormed(orbit!, "orbit after long tick");
            Assert.AreSame(rock, orbit!.Parent, "still parented to the asteroid");
            Assert.Less(orbit.Eccentricity, 0.05,
                "leftover hyperbola must have circularised in the same tick. " + DescribeMove(ship, goal));

            var abs = (Vector3)MoveMath.GetAbsoluteFuturePosition(ship, _starSys.StarSysDateTime);
            var rockAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(rock, _starSys.StarSysDateTime);
            Assert.Less((abs - rockAbs).Length(), rock.GetSOI_m(),
                "ship left the asteroid SOI (leftover hyperbola integrated instead of circularise). "
                + DescribeMove(ship, goal));
        }

        [Test]
        public void WarpOrder_EarthToFloraClass_SurvivesOneSecondTicksAfterArrival()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var rock = AddFloraAsteroid(sol, epoch);
            var lor = OrbitMath.LowOrbitRadius(rock);
            Assert.Greater(rock.GetSOI_m(), lor, "precondition: drop-in parents to the rock");

            var faction = CreateTestFaction("flora-1s-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            ship.SetDataBlob(OrbitDB.FromPosition(earth, ship, epoch));
            OrbitProcessor.ProcessEntity(ship, epoch);

            var goal = new Goal(GoalType.MoveTo) { TargetEntityID = rock.Id };
            AgentProcessor.AssignGoal(ship, goal);
            Assert.IsTrue(ship.HasDataBlob<WarpMovingDB>(), DescribeMove(ship, goal));
            if (!ship.TryGetDataBlob<WarpMovingDB>(out var warpMovingDB)) throw new KeyNotFoundException(nameof(WarpMovingDB));
            var eti = warpMovingDB.PredictedExitTime;

            Assert.DoesNotThrow(() => AdvanceTo(eti), DescribeMove(ship, goal));
            Assert.AreSame(rock, ship.GetSOIParentEntity(), "drop-in parents to Flora");

            var until = eti + TimeSpan.FromSeconds(30);
            while (_starSys.StarSysDateTime < until)
            {
                Assert.DoesNotThrow(
                    () => AdvanceTo(_starSys.StarSysDateTime + TimeSpan.FromSeconds(1)),
                    "1s tick after Flora arrival. " + DescribeMove(ship, goal));
                AssertShipVisibleAtRock(ship, rock, goal);
            }

            var circDeadline = eti + TimeSpan.FromDays(2);
            while (ship.HasDataBlob<NewtonSimpleMoveDB>()
                   && _starSys.StarSysDateTime < circDeadline)
                AdvanceTo(_starSys.StarSysDateTime + TimeSpan.FromMinutes(1));

            Assert.IsFalse(ship.HasDataBlob<NewtonSimpleMoveDB>(), DescribeMove(ship, goal));
            Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit), DescribeMove(ship, goal));
            AssertOrbitWellFormed(orbit!, "orbit after 1s-tick circularise");
            Assert.AreSame(rock, orbit!.Parent);
            Assert.Less(orbit.Eccentricity, 0.05);
            AssertShipVisibleAtRock(ship, rock, goal);
        }

        [Test]
        public void GeoSurvey_EarthToFloraClass_SurveyorStaysVisibleAndStartsSurvey()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var rock = AddFloraAsteroid(sol, epoch);
            rock.SetDataBlob(new GeoSurveyableDB { PointsRequired = 147 });

            var faction = CreateTestFaction("flora-geo-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            ship.SetDataBlob(new GeoSurveyAbilityDB { Speed = 600 });
            ship.SetDataBlob(OrbitDB.FromPosition(earth, ship, epoch));
            OrbitProcessor.ProcessEntity(ship, epoch);

            var goal = new Goal(GoalType.ServeyBodies) { TargetEntityID = rock.Id };
            AgentProcessor.AssignGoal(ship, goal);
            Assert.AreNotEqual(GoalStatus.Failed, goal.Status, DescribeMove(ship, goal));
            Assert.IsTrue(ship.HasDataBlob<WarpMovingDB>(),
                "geo survey should warp to Flora. " + DescribeMove(ship, goal));
            if (!ship.TryGetDataBlob<WarpMovingDB>(out var warpMovingDB)) throw new KeyNotFoundException(nameof(WarpMovingDB));
            var eti = warpMovingDB.PredictedExitTime;

            Assert.DoesNotThrow(() => AdvanceTo(eti), DescribeMove(ship, goal));
            Assert.AreSame(rock, ship.GetSOIParentEntity());

            var until = eti + TimeSpan.FromSeconds(30);
            while (_starSys.StarSysDateTime < until)
            {
                Assert.DoesNotThrow(
                    () => AdvanceTo(_starSys.StarSysDateTime + TimeSpan.FromSeconds(1)),
                    "1s tick after Flora geo arrival. " + DescribeMove(ship, goal));
                AssertShipVisibleAtRock(ship, rock, goal);
            }

            var circDeadline = eti + TimeSpan.FromDays(2);
            while (ship.HasDataBlob<NewtonSimpleMoveDB>()
                   && _starSys.StarSysDateTime < circDeadline)
                AdvanceTo(_starSys.StarSysDateTime + TimeSpan.FromMinutes(1));

            AssertShipVisibleAtRock(ship, rock, goal);
            Assert.IsFalse(ship.HasDataBlob<NewtonSimpleMoveDB>(), DescribeMove(ship, goal));
            Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit), DescribeMove(ship, goal));
            AssertOrbitWellFormed(orbit!, "orbit after Flora geo arrival");
            Assert.AreSame(rock, orbit!.Parent);
            Assert.Less(orbit.Eccentricity, 0.05);

            var surveyDeadline = eti + TimeSpan.FromDays(3);
            // This faction has no crust-survey tech; the ship can only finish L1. The test is
            // that the surveyor arrives and does the work it can, not that L2 completes.
            while (_starSys.StarSysDateTime < surveyDeadline
                   && !(rock.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB) ? geoSurveyableDB : throw new KeyNotFoundException(nameof(GeoSurveyableDB))).HasLevel(faction.Id, 1)
                   && goal.Status is not GoalStatus.Failed)
            {
                AdvanceTo(_starSys.StarSysDateTime + TimeSpan.FromHours(1));
                AssertShipVisibleAtRock(ship, rock, goal);
            }

            if (!rock.TryGetDataBlob<GeoSurveyableDB>(out var rockGeoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            Assert.IsTrue(rockGeoSurveyableDB.HasLevel(faction.Id, 1)
                          || (ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB) ? actionQueueDB : throw new KeyNotFoundException(nameof(ActionQueueDB))).ActionList.Any(a => a is GeoSurveyOrder && a.IsRunning),
                "surveyor should be surveying Flora or have finished L1. " + DescribeMove(ship, goal));
        }

        [Test]
        public void FleetMoveTo_BeltAsteroid_MembersArriveWithoutThrowing()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var rock = AddBeltAsteroid(sol, epoch);

            var faction = CreateTestFaction("rock-fleet-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var a = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            var b = MakeMoveToShip(earth, earthAbs + new Vector3(0, leoR, 0), faction);
            a.SetDataBlob(OrbitDB.FromPosition(earth, a, epoch));
            b.SetDataBlob(OrbitDB.FromPosition(earth, b, epoch));
            OrbitProcessor.ProcessEntity(a, epoch);
            OrbitProcessor.ProcessEntity(b, epoch);

            var fleet = FleetFactory.Create(_starSys, faction.Id, "asteroid flotilla");
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.AddChild(a);
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetFleetDB.AddChild(b);
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB2)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB2.FlagShipID = a.Id;

            var goal = new Goal(GoalType.MoveTo) { TargetEntityID = rock.Id };
            AgentProcessor.AssignGoal(fleet, goal);
            Assert.AreNotEqual(GoalStatus.Failed, goal.Status, goal.Message);

            Assert.DoesNotThrow(() => AdvanceTo(epoch + TimeSpan.FromDays(30)),
                "fleet member asteroid arrival must not throw Speed Result is NaN");

            foreach (var ship in new[] { a, b })
            {
                Assert.IsFalse(ship.HasDataBlob<WarpMovingDB>(), DescribeMove(ship, goal));
                Assert.IsTrue(ship.TryGetDataBlob<OrbitDB>(out var orbit),
                    "member should have an orbit after arrival");
                Assert.AreSame(rock, orbit!.Parent, "member drop-in / circularise around the asteroid");
                Assert.Less(orbit.Eccentricity, 0.05);
            }
        }

        #endregion

        [Test]
        public void PlannedWarpExitOffset_Quality1_IsPerpendicularToVelocity()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var faction = CreateTestFaction("nav-off-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            var vel = new Vector3(0, 29780, 0);

            var offset = MovePlanner.PlannedWarpExitOffset(ship, mars, vel, navQuality: 1f);
            double r = OrbitMath.LowOrbitRadius(mars);
            Assert.AreEqual(r, offset.Length(), 1.0, "still at low-orbit radius");
            double along = Vector3.Dot(Vector3.Normalise(offset), Vector3.Normalise(vel));
            Assert.AreEqual(0, along, 1e-6, "quality 1 is 90° to departure velocity");
        }

        [Test]
        public void PlannedWarpExitOffset_Quality2_LeadsAlongTrack()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var faction = CreateTestFaction("nav-on-" + Guid.NewGuid().ToString("N"));
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
            var vel = new Vector3(0, 29780, 0);

            var q1 = MovePlanner.PlannedWarpExitOffset(ship, mars, vel, navQuality: 1f);
            var q2 = MovePlanner.PlannedWarpExitOffset(ship, mars, vel, navQuality: 2f);
            double r = OrbitMath.LowOrbitRadius(mars);
            Assert.AreEqual(r, q2.Length(), 1.0, "lead stays on the low-orbit circle");
            Assert.Greater((q2 - q1).Length(), 1.0, "quality 2 rotates the exit along-track");
            double along1 = Math.Abs(Vector3.Dot(Vector3.Normalise(q1), Vector3.Normalise(vel)));
            double along2 = Math.Abs(Vector3.Dot(Vector3.Normalise(q2), Vector3.Normalise(vel)));
            Assert.Greater(along2, along1, "along-track component grows with Nav quality");
        }

        /// <summary>
        /// Preview circularise after warp-to-Phobos must use the drop-in parent (Mars) µ.
        /// Phobos SOI is smaller than low-orbit offset, so SetOrbitHereSimpleNewt parents
        /// to Mars; a Phobos-frame Kepler here is how distance-to-parent became ~1.64e8 AU.
        /// </summary>
        [Test]
        public void MoveToPlan_EarthToPhobos_NewtonSimpleDistanceToParentIsNotInterstellar()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var phobos = AddMoon(mars, 1.06e16, 11_266, sma_m: 9_376_000, epoch);

            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var leoR = massVolumeDB.RadiusInM + 200_000;
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = AddPhobosWarpShip(earth, earthAbs + new Vector3(leoR, 0, 0));
            ApplyEarthStartOrbit(EarthStartOrbit.CircularPrograde, ship, earth, mars, phobos, epoch,
                new Vector3(OrbitMath.LowOrbitRadius(phobos), 0, 0));

            Assert.IsTrue(MovePlanner.TryBuildMoveActions(ship, phobos, out var actions, out var reason),
                reason);
            Assert.GreaterOrEqual(actions.Count, 2, "MoveTo warp plan is transit then circularise");
            Assert.IsInstanceOf<WarpMoveAction>(actions[0]);
            Assert.IsInstanceOf<CirculariseAction>(actions[1]);

            if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            queue.Enqueue(actions[0]);

            var dropIns = new List<(int entityId, DateTime at)>();
            WarpMoveProcessor.TestDropIn = (entity, at) => dropIns.Add((entity.Id, at));
            try
            {
                _game.ProcessorManager.GetInstanceProcessor(nameof(ActionQueueProcessor))
                    .ProcessEntity(ship, epoch);
                Assert.IsTrue(ship.HasDataBlob<WarpMovingDB>(), "warp should have started");
                if (!ship.TryGetDataBlob<WarpMovingDB>(out var warpMovingDB)) throw new KeyNotFoundException(nameof(WarpMovingDB));
                var eti = warpMovingDB.PredictedExitTime;
                _starSys.ManagerSubpulses.ProcessSystem(eti);
                Assert.AreEqual(1, dropIns.Count, "warp drop-in at PredictedExitTime");

                var parent = ship.GetSOIParentEntity();
                Assert.AreSame(mars, parent, "drop-in parents to Mars");
                Assert.IsTrue(CirculariseAction.TryCompute(ship, eti, out var circParent, out var startKE, out var targetKE),
                    "circularise reads leftover state after drop-in");
                Assert.AreSame(mars, circParent);
                if (!mars.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var marsSgp = GeneralMath.StandardGravitationalParameter(
                    massVolumeDB2.MassTotal);
                Assert.Greater(startKE.StandardGravParameter / marsSgp, 0.9, "leftover µ is Mars, not Phobos");
                Assert.Less(startKE.StandardGravParameter / marsSgp, 1.1);
                Assert.Greater(targetKE.StandardGravParameter / marsSgp, 0.9);
                Assert.Less(targetKE.StandardGravParameter / marsSgp, 1.1);

                var r = OrbitMath.GetStateVectors(startKE, eti).position;
                Assert.Greater(r.Length(), 1e6,
                    "leftover r is Mars-relative (Phobos SMA scale), not Phobos low-orbit ~13 km");
                Assert.Less(r.Length(), 5e7, "leftover r is still in the Mars system");

                Assert.DoesNotThrow(
                    () => new NewtonSimpleMoveDB(parent!, startKE, targetKE, eti));
            }
            finally
            {
                WarpMoveProcessor.TestDropIn = null;
            }
        }

        [Test]
        public void MoveToPlan_RetrogradeAroundMarsNearPhobos_FlipsThenMatches()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var phobos = AddMoon(mars, 1.06e16, 11_266, sma_m: 9_376_000, epoch, eccentricity: 0.0151);
            phobos.SetDataBlob(new SystemBodyInfoDB { BodyType = BodyType.Moon });

            var phobosAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(phobos, epoch);
            var faction = CreateTestFaction("phobos-ret-" + Guid.NewGuid().ToString("N"));
            var ship = MakeMoveToShip(mars, phobosAbs, faction);
            FillTank(ship);
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var r = positionDB.RelativePosition;
            double mu = OrbitMath.SGP(mars, ship);
            double vCirc = Math.Sqrt(mu / r.Length());
            var perp = Vector3.Normalise(new Vector3(-r.Y, r.X, 0));
            ship.SetDataBlob(OrbitDB.FromVelocity(mars, ship, -perp * vCirc, epoch));
            OrbitProcessor.ProcessEntity(ship, epoch);

            Assert.IsTrue(MovePlanner.TryBuildMoveActions(ship, phobos, out var actions, out var reason), reason);
            Assert.IsFalse(actions.Exists(a => a is WarpMoveAction), reason);
            Assert.IsTrue(actions.Count == 1 && actions[0] is MatchOrbitAction,
                "flip+match via MatchOrbit, not Lambert. " + reason);
            Assert.That(reason, Does.StartWith("Flip orbit to match"), reason);
            Assert.IsTrue(MatchOrbitAction.TryPlanBurns(ship, phobos, epoch, out var burns, out var planReason),
                planReason);
            Assert.GreaterOrEqual(burns.Count, 1, "plane-change burn at least");
            Assert.Less(burns[0].end.Inclination, 0.1, "first burn flips to the target plane");

            var goal = new Goal(GoalType.MoveTo) { TargetEntityID = phobos.Id };
            AgentProcessor.AssignGoal(ship, goal);
            DateTime deadline = epoch.AddDays(1);
            foreach (var b in burns)
            {
                var after = b.at.AddDays(1);
                if (after > deadline)
                    deadline = after;
            }
            while (goal.Status is not (GoalStatus.Completed or GoalStatus.Failed)
                   && _starSys.StarSysDateTime < deadline)
            {
                var step = TimeSpan.FromHours(6);
                // Jump toward the next planned burn so we do not crawl for weeks.
                foreach (var b in burns)
                {
                    if (b.at > _starSys.StarSysDateTime)
                    {
                        var jump = b.at - _starSys.StarSysDateTime;
                        if (jump > step && jump < TimeSpan.FromDays(60))
                            step = jump;
                        break;
                    }
                }
                AdvanceTo(_starSys.StarSysDateTime + step);
            }

            Assert.AreEqual(GoalStatus.Completed, goal.Status, DescribeMove(ship, goal));
            AssertArrivedMatchingPhobos(ship, mars, phobos);
        }

        [Test]
        public void MoveToPlan_HyperbolicAroundMarsNearPhobos_MatchesPhobosOrbit()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var phobos = AddMoon(mars, 1.06e16, 11_266, sma_m: 9_376_000, epoch);
            phobos.SetDataBlob(new SystemBodyInfoDB { BodyType = BodyType.Moon });

            var phobosAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(phobos, epoch);
            var faction = CreateTestFaction("phobos-hyp-" + Guid.NewGuid().ToString("N"));
            var ship = MakeMoveToShip(mars, phobosAbs, faction);
            FillTank(ship);
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var r = positionDB.RelativePosition;
            double mu = OrbitMath.SGP(mars, ship);
            double vCirc = Math.Sqrt(mu / r.Length());
            var perp = Vector3.Normalise(new Vector3(-r.Y, r.X, 0));
            ship.SetDataBlob(OrbitDB.FromVelocity(mars, ship, perp * vCirc * 1.5, epoch));
            OrbitProcessor.ProcessEntity(ship, epoch);

            Assert.IsTrue(MovePlanner.TryBuildMoveActions(ship, phobos, out var actions, out var reason),
                reason);
            Assert.IsFalse(actions.Exists(a => a is WarpMoveAction),
                "in Phobos's orbit with leftover e: circularise, do not warp. " + reason);
            Assert.IsTrue(actions.Count > 0 && actions[0] is CirculariseAction,
                "first action circularises around Mars before matching Phobos. " + reason);
            var preview = MovePlanner.Preview(ship, phobos, epoch);
            Assert.That(preview.Reason, Does.StartWith("Circularise to match"), reason);
            Assert.Greater(preview.DeltaV, 0, reason);

            Assert.DoesNotThrow(() =>
            {
                foreach (var action in actions)
                    action.Rehydrate(_game);
            });

            // The agent flies one burn at a time and replans the arrival from the orbit it actually has.
            var goal = new Goal(GoalType.MoveTo) { TargetEntityID = phobos.Id };
            AgentProcessor.AssignGoal(ship, goal);
            if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue)) throw new KeyNotFoundException(nameof(ActionQueueDB));

            DateTime deadline = epoch.AddDays(1);
            if (double.IsFinite(preview.EtaSeconds) && preview.EtaSeconds > 0)
            {
                var eta = epoch.AddSeconds(preview.EtaSeconds).AddDays(1);
                if (eta > deadline)
                    deadline = eta;
            }
            foreach (var burn in actions.OfType<NewtonThrustAction>())
            {
                var after = burn.NodeDateTime.AddHours(6);
                if (after > deadline)
                    deadline = after;
            }

            while (goal.Status is not (GoalStatus.Completed or GoalStatus.Failed)
                   && _starSys.StarSysDateTime < deadline)
                AdvanceTo(_starSys.StarSysDateTime + TimeSpan.FromMinutes(10));

            Assert.IsFalse(queue.ActionList.Any(a => a is NewtonThrustAction && a.Status == ActionStatus.Failed),
                "a transfer burn failed. " + DescribeMove(ship, goal));
            Assert.AreEqual(GoalStatus.Completed, goal.Status, DescribeMove(ship, goal));
            AssertArrivedMatchingPhobos(ship, mars, phobos);
        }

        [Test]
        public void MoveToPlan_CircularAroundMarsNearPhobos_IsAlreadyThere()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var phobos = AddMoon(mars, 1.06e16, 11_266, sma_m: 9_376_000, epoch);
            phobos.SetDataBlob(new SystemBodyInfoDB { BodyType = BodyType.Moon });

            var phobosAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(phobos, epoch);
            var offset = new Vector3(OrbitMath.LowOrbitRadius(phobos), 0, 0);
            var ship = AddPhobosWarpShip(mars, phobosAbs + offset);
            ship.SetDataBlob(OrbitDB.FromPosition(mars, ship, epoch));
            OrbitProcessor.ProcessEntity(ship, epoch);

            Assert.IsTrue(MovePlanner.TryBuildMoveActions(ship, phobos, out var actions, out var reason),
                reason);
            Assert.IsEmpty(actions, "matching Phobos's orbit around Mars and alongside is arrived");
        }

        [Test]
        public void MoveToPlan_CircularAroundMarsOppositePhobos_PhasesToMatch()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var phobos = AddMoon(mars, 1.06e16, 11_266, sma_m: 9_376_000, epoch);
            phobos.SetDataBlob(new SystemBodyInfoDB { BodyType = BodyType.Moon });

            var marsAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(mars, epoch);
            var phobosAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(phobos, epoch);
            var rPhobos = phobosAbs - marsAbs;
            var ship = AddPhobosWarpShip(mars, marsAbs - rPhobos);
            AttachThrust(ship);
            ship.SetDataBlob(OrbitDB.FromPosition(mars, ship, epoch));
            OrbitProcessor.ProcessEntity(ship, epoch);

            Assert.IsTrue(MovePlanner.TryBuildMoveActions(ship, phobos, out var actions, out var reason),
                reason);
            Assert.IsNotEmpty(actions, "same orbit, wrong place: phase, do not call it arrived");
            Assert.IsFalse(actions.Exists(a => a is WarpMoveAction), "do not warp; match Phobos's orbit");
            Assert.AreEqual(1, actions.Count);
            Assert.IsInstanceOf<MatchOrbitAction>(actions[0]);
            Assert.IsTrue(MatchOrbitAction.TryPlanBurns(ship, phobos, epoch, out var burns, out var planReason),
                planReason);
            Assert.GreaterOrEqual(burns.Count, 1, "phasing produces at least one burn");
        }

        [Test]
        public void MoveToPlan_CircularHighAroundMars_ChangesAltitudeToLowOrbit()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);

            var lor = OrbitMath.LowOrbitRadius(mars);
            var high = lor * 5;
            var marsAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(mars, epoch);
            var ship = AddPhobosWarpShip(mars, marsAbs + new Vector3(high, 0, 0));
            AttachThrust(ship);
            ship.SetDataBlob(OrbitDB.FromPosition(mars, ship, epoch));
            OrbitProcessor.ProcessEntity(ship, epoch);

            if (!ship.TryGetDataBlob<OrbitDB>(out var shipOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            Assert.Greater(shipOrbitDB.SemiMajorAxis, lor * 3,
                "precondition: high enough that AlreadyThere does not fire");

            Assert.IsTrue(MovePlanner.TryBuildMoveActions(ship, mars, out var actions, out var reason),
                reason);
            Assert.AreEqual(1, actions.Count, reason);
            Assert.IsInstanceOf<ChangeOrbitalAltitudeAction>(actions[0], reason);
            var alt = (ChangeOrbitalAltitudeAction)actions[0];
            Assert.AreEqual(lor, alt.TargetRadius_m, lor * 0.01);

            Assert.IsTrue(ChangeOrbitalAltitudeAction.TryPlanBurns(ship, lor, epoch, out var burns, out var planReason),
                planReason);
            Assert.AreEqual(2, burns.Count, "Hohmann is two burns");
            var end = burns[burns.Count - 1].end;
            Assert.Less(end.Eccentricity, 0.05, "end orbit is circular");
            Assert.AreEqual(lor, end.SemiMajorAxis, lor * 0.05);
        }

        #region Kepler drop-in reconstructs r

        [Test]
        public void KeplerFromExitRelative_ReconstructsSamePositionAtEpoch()
        {
            var sol = TestingUtilities.BasicSol(_starSys);
            var epoch = new DateTime(2000, 1, 1);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, epoch);

            var shipMass = 1e6;
            var ship = AddShip(sol, shipMass, new Vector3(1e11, 0, 0));

            var r = new Vector3(200_000, 0, 0);
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var combined = shipMass + massVolumeDB.MassTotal;
            var sgp = GeneralMath.StandardGravitationalParameter(combined);
            var circSpeed = Math.Sqrt(sgp / r.Length());
            var vel = new Vector3(0, circSpeed, 0);

            var ke = OrbitMath.KeplerFromPositionAndVelocity(sgp, r, vel, epoch);
            var newOrbit = OrbitDB.FromKeplerElements(earth, shipMass, ke, epoch);
            ship.SetDataBlob(newOrbit);
            OrbitProcessor.ProcessEntity(ship, epoch);

            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var pos2 = positionDB.RelativePosition;
            var reconstructed = OrbitMath.GetPosition(newOrbit, epoch);

            Assert.Multiple(() =>
            {
                Assert.AreEqual(0, (reconstructed - r).Length(), EpsilonLen,
                    "orbit equations at epoch must return the r used to build the elements");
                Assert.AreEqual(0, (pos2 - r).Length(), EpsilonLen,
                    "after SetDataBlob + ProcessEntity, PositionDB.RelativePosition must be that same r " +
                    "(the pos2 vs ExitPointrelative check for the inside-SOI path)");
            });
        }

        [Test]
        public void ParentSwitchDropIn_UsesExitAbsoluteMinusParentAtSameTime()
        {
            var sol = TestingUtilities.BasicSol(_starSys);
            var epoch = new DateTime(2000, 1, 1);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, smaAu: 1.524, epoch);
            var phobos = AddMoon(mars, 1.06e16, 11_266, sma_m: 9_376_000, epoch);

            var offset = new Vector3(13_000, 0, 0);
            if (!phobos.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            var soi = OrbitMath.GetSOIRadius(orbitDB);
            Assert.Less(soi, offset.Length(), "precondition: this is a parent-switch drop");

            var at = epoch + TimeSpan.FromHours(3);
            if (!phobos.TryGetDataBlob<OrbitDB>(out var orbitDB2)) throw new KeyNotFoundException(nameof(OrbitDB));
            var exitAbs = OrbitMath.GetAbsolutePosition(orbitDB2, at) + offset;
            var parentAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(mars, at);
            var r = exitAbs - parentAbs;

            var shipMass = 1e6;
            var ship = AddShip(sol, shipMass, exitAbs);
            if (!mars.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var combined = shipMass + massVolumeDB.MassTotal;
            var sgp = GeneralMath.StandardGravitationalParameter(combined);
            var vel = new Vector3(0, Math.Sqrt(sgp / r.Length()), 0);

            var ke = OrbitMath.KeplerFromPositionAndVelocity(sgp, r, vel, at);
            var newOrbit = OrbitDB.FromKeplerElements(mars, shipMass, ke, at);
            ship.SetDataBlob(newOrbit);
            OrbitProcessor.ProcessEntity(ship, at);

            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var pos2 = positionDB.RelativePosition;
            Assert.AreEqual(0, (pos2 - r).Length(), 10,
                "parent-switch path: pos2 must equal ExitPointAbsolute - parentAbs(atDateTime)");
        }

        #endregion

        #region Arrival interrupt

        [Test]
        public void WarpMoveProcessor_IsRegisteredAsInstanceProcessor()
        {
            var proc = _game.ProcessorManager.GetInstanceProcessor(nameof(WarpMoveProcessor));
            Assert.IsInstanceOf<WarpMoveProcessor>(proc);
        }

        [Test]
        public void ScheduleArrival_AddsInstanceInterruptAtPredictedExitTime()
        {
            var (ship, planet, offset, _) = MakeShipAndOrbitingPlanet();
            var moveDB = new WarpMovingDB(ship, planet, offset, default);
            moveDB.HasStarted = true;
            Assert.Greater(moveDB.PredictedExitTime, ship.StarSysDateTime,
                "precondition: intercept is in the future");

            WarpMoveProcessor.ScheduleArrival(ship, moveDB);

            bool found = false;
            foreach (var qi in ship.Manager!.ManagerSubpulses.InstanceProcessorsQueue)
            {
                if (qi.Time == moveDB.PredictedExitTime
                    && qi.Item.Item1 == nameof(WarpMoveProcessor)
                    && qi.Item.Item2 == ship)
                {
                    found = true;
                    break;
                }
            }
            Assert.IsTrue(found, "warp start must pin an instance interrupt at PredictedExitTime");
        }

        [Test]
        public void InstanceProcessEntity_NoWarpBlob_DoesNotThrow()
        {
            var ship = AddBody(new Vector3(1e11, 0, 0));
            var proc = (WarpMoveProcessor)_game.ProcessorManager.GetInstanceProcessor(nameof(WarpMoveProcessor));
            Assert.DoesNotThrow(() => proc.ProcessEntity(ship, ship.StarSysDateTime));
        }

        #endregion

        #region helpers

        private static void AssertFinite(double value, string name)
        {
            Assert.IsFalse(double.IsNaN(value), name + " is NaN");
            Assert.IsFalse(double.IsInfinity(value), name + " is Inf");
            Assert.AreNotEqual(value, double.MaxValue,  name + " is MaxValue");
            Assert.AreNotEqual(value, double.MinValue,  name + " is MinValue");
        }

        private static void AssertFiniteVec(Vector3 v, string name)
        {
            AssertFinite(v.X, name + ".X");
            AssertFinite(v.Y, name + ".Y");
            AssertFinite(v.Z, name + ".Z");
        }
        private static void AssertFiniteVec(Vector2 v, string name)
        {
            AssertFinite(v.X, name + ".X");
            AssertFinite(v.Y, name + ".Y");
        }

        private static void AssertKeplerWellFormed(KeplerElements ke, string label)
        {
            Assert.Multiple(() =>
            {
                AssertFinite(ke.SemiMajorAxis, label + " SMA");
                AssertFinite(ke.Eccentricity, label + " e");
                AssertFinite(ke.Inclination, label + " i");
                AssertFinite(ke.LoAN, label + " LoAN");
                AssertFinite(ke.AoP, label + " AoP");
                AssertFinite(ke.MeanAnomalyAtEpoch, label + " M0");
                AssertFinite(ke.MeanMotion, label + " n");
                AssertFinite(ke.StandardGravParameter, label + " µ");
                Assert.Greater(ke.StandardGravParameter, 0, label + " µ must be > 0");
                Assert.GreaterOrEqual(ke.Eccentricity, 0, label + " e must be >= 0");
            });
        }

        /// <summary>
        /// Finite Kepler on the OrbitDB. Hyperbolic (e ≥ 1) is allowed: Period is MaxValue
        /// because there is no closed orbit, not because the elements are garbage.
        /// </summary>
        private static void AssertOrbitWellFormed(OrbitDB orbit, string label)
        {
            Assert.Multiple(() =>
            {
                Assert.IsFalse(orbit.IsStationary, label + " should not be the empty stationary orbit");
                AssertFinite(orbit.SemiMajorAxis, label + " SMA");
                AssertFinite(orbit.Eccentricity, label + " e");
                AssertFinite(orbit.Inclination, label + " i");
                AssertFinite(orbit.LongitudeOfAscendingNode, label + " LoAN");
                AssertFinite(orbit.ArgumentOfPeriapsis, label + " AoP");
                AssertFinite(orbit.MeanAnomalyAtEpoch, label + " M0");
                AssertFinite(orbit.MeanMotion, label + " n");
                AssertFinite(orbit.GravitationalParameter_m3S2, label + " µ");
                Assert.Greater(orbit.GravitationalParameter_m3S2, 0, label + " µ must be > 0");
                Assert.GreaterOrEqual(orbit.Eccentricity, 0, label + " e must be >= 0");
                if (orbit.Eccentricity < 1)
                {
                    Assert.AreNotEqual(TimeSpan.Zero, orbit.OrbitalPeriod, label + " elliptical period is zero");
                    Assert.AreNotEqual(TimeSpan.MaxValue, orbit.OrbitalPeriod, label + " elliptical period is MaxValue");
                }
                AssertFiniteVec((Vector3)orbit._position,  label + " _position");
            });
        }

        private static Entity AddBody(Vector3 absolutePos)
        {
            var ent = Entity.Create();
            _starSys.AddEntity(ent, new BaseDataBlob[]
            {
                new PositionDB { AbsolutePosition = absolutePos },
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 10),
                new NameDB()
            });
            return ent;
        }

        private static Entity AddShip(Entity parent, double mass, Vector3 absolutePos)
        {
            var ent = Entity.Create();
            var pos = new PositionDB { AbsolutePosition = absolutePos };
            var warp = new WarpAbilityDB();
            warp.MaxSpeed = 1e7;
            _starSys.AddEntity(ent, new BaseDataBlob[]
            {
                pos,
                MassVolumeDB.NewFromMassAndRadius_m(mass, 20),
                warp,
                new NameDB()
            });
            pos.SetParent(parent);
            return ent;
        }

        private static Entity AddOrbitingBody(Entity parent, double mass, double radius_m, double smaAu, DateTime epoch)
        {
            if (!parent.TryGetDataBlob<MassVolumeDB>(out var parentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var parentMass = parentMassVolumeDB.MassDry;
            var orbit = OrbitDB.FromAsteroidFormat(parent, parentMass, mass, smaAu, 0, 0, 0, 0, 0, epoch);
            var ent = Entity.Create();
            var pos = new PositionDB();
            _starSys.AddEntity(ent, new BaseDataBlob[]
            {
                pos,
                MassVolumeDB.NewFromMassAndRadius_m(mass, radius_m),
                orbit,
                new NameDB()
            });
            OrbitProcessor.ProcessEntity(ent, epoch);
            return ent;
        }

        private static Entity AddBeltAsteroid(Entity sol, DateTime epoch)
        {
            var rock = AddOrbitingBody(sol, BeltAsteroidMassKg, BeltAsteroidRadiusM, smaAu: 2.77, epoch);
            rock.SetDataBlob(new SystemBodyInfoDB { BodyType = BodyType.Asteroid });
            return rock;
        }

        private static Entity AddFloraAsteroid(Entity sol, DateTime epoch)
        {
            var rock = AddOrbitingBody(sol, FloraMassKg, FloraRadiusM, smaAu: 2.201, epoch);
            rock.SetDataBlob(new SystemBodyInfoDB { BodyType = BodyType.Asteroid });
            return rock;
        }

        private static void AssertShipVisibleAtRock(Entity ship, Entity rock, Goal goal)
        {
            if (!ship.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
            AssertFiniteVec(pos.RelativePosition, "RelativePosition " + DescribeMove(ship, goal));
            AssertFiniteVec(pos.AbsolutePosition, "AbsolutePosition " + DescribeMove(ship, goal));
            Assert.AreSame(rock, ship.GetSOIParentEntity(),
                "left Flora SOI (leftover hyperbola integrated). " + DescribeMove(ship, goal));
            var abs = (Vector3)MoveMath.GetAbsoluteFuturePosition(ship, ship.StarSysDateTime);
            var rockAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(rock, ship.StarSysDateTime);
            AssertFiniteVec(abs, "absolute future pos " + DescribeMove(ship, goal));
            Assert.Less((abs - rockAbs).Length(), rock.GetSOI_m(),
                "ship not next to Flora. " + DescribeMove(ship, goal));
            Assert.Greater(pos.RelativePosition.Length(), (rock.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB) ? massVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).RadiusInM * 0.5,
                "ship inside Flora. " + DescribeMove(ship, goal));
        }

        private static Entity AddMoon(Entity parent, double mass, double radius_m, double sma_m, DateTime epoch,
            double eccentricity = 0)
        {
            if (!parent.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var parentMass = massVolumeDB.MassDry;
            // FromAsteroidFormat takes sma in AU
            double smaAu = Distance.MToAU(sma_m);
            var orbit = OrbitDB.FromAsteroidFormat(parent, parentMass, mass, smaAu, eccentricity, 0, 0, 0, 0, epoch);
            var ent = Entity.Create();
            var pos = new PositionDB();
            _starSys.AddEntity(ent, new BaseDataBlob[]
            {
                pos,
                MassVolumeDB.NewFromMassAndRadius_m(mass, radius_m),
                orbit,
                new NameDB()
            });
            OrbitProcessor.ProcessEntity(ent, epoch);
            return ent;
        }

        private static (Entity ship, Entity planet, Vector3 offset, DateTime start) MakeShipAndOrbitingPlanet()
        {
            var sol = TestingUtilities.BasicSol(_starSys);
            var start = new DateTime(2000, 1, 1);
            var planet = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, start);
            var planetAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(planet, start);
            var ship = AddShip(sol, 1e6, planetAbs + new Vector3(5e9, 0, 0));
            var offset = new Vector3(200_000, 0, 0);
            return (ship, planet, offset, start);
        }

        /// <summary>
        /// Live-like: ship has an OrbitDB around Earth so MoveType is Orbit.
        /// SetDataBlob(WarpMovingDB) then strips that orbit.
        /// </summary>
        private static (Entity ship, Entity planet, Vector3 offset, DateTime start) MakeShipInEarthOrbit()
        {
            var sol = TestingUtilities.BasicSol(_starSys);
            var start = new DateTime(2000, 1, 1);
            var planet = AddOrbitingBody(sol, 5.972e24, 6_371_000, smaAu: 1.0, start);
            var planetAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(planet, start);
            var ship = AddShip(planet, 1e6, planetAbs + new Vector3(6_571_000, 0, 0));
            ship.SetDataBlob(OrbitDB.FromPosition(planet, ship, start));
            OrbitProcessor.ProcessEntity(ship, start);
            var offset = new Vector3(200_000, 0, 0);
            return (ship, planet, offset, start);
        }

        private static void AttachWarpEnergy(Entity ship)
        {
            if (!ship.TryGetDataBlob<WarpAbilityDB>(out var warp)) throw new KeyNotFoundException(nameof(WarpAbilityDB));
            warp.EnergyType = "electricity";
            warp.BubbleCreationCost = 0;
            var energy = new EnergyGenAbilityDB(ship.StarSysDateTime)
            {
                EnergyType = new TestEnergyType()
            };
            energy.EnergyStored["electricity"] = 1e12;
            energy.EnergyStoreMax["electricity"] = 1e12;
            ship.SetDataBlob(energy);
        }

        private static void AttachThrust(Entity ship, double deltaVBudget = 20_000)
        {
            var thrust = new NewtonThrustAbilityDB("test-fuel")
            {
                ThrustInNewtons = 1e9,
                ExhaustVelocity = 10_000,
                FuelBurnRate = 1e9 / 10_000
            };
            if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double wet = massVolumeDB.MassTotal;
            double dry = wet / Math.Exp(deltaVBudget / thrust.ExhaustVelocity);
            thrust.SetFuel(wet - dry, wet);
            ship.SetDataBlob(thrust);
        }

        private static Entity AddPhobosWarpShip(Entity parent, Vector3 absolutePos)
        {
            var ent = Entity.Create();
            var pos = new PositionDB { AbsolutePosition = absolutePos };
            var warp = new WarpAbilityDB { MaxSpeed = 1e7, EnergyType = "electricity" };
            var energy = new EnergyGenAbilityDB(_starSys.StarSysDateTime)
            {
                EnergyType = new TestEnergyType()
            };
            energy.EnergyStored["electricity"] = 1e12;
            energy.EnergyStoreMax["electricity"] = 1e12;
            _starSys.AddEntity(ent, new BaseDataBlob[]
            {
                pos,
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
                warp,
                energy,
                new ActionQueueDB(),
                new NameDB("phobos-run")
            });
            pos.SetParent(parent);
            return ent;
        }

        private static Vector3 PhobosWarpOffset(Entity ship, Entity phobos)
        {
            var vel = MoveMath.GetRelativeState(ship).Velocity;
            return MovePlanner.PlannedWarpExitOffset(ship, phobos, vel, navQuality: 1f);
        }

        /// <summary>
        /// In-game time: TimePulse.TimeStep, which ProcessSystem's the focused system
        /// then advances GameGlobalDateTime. Tests that only ProcessSystem never
        /// move the global clock, so HandleOrder (which uses GameGlobalDateTime)
        /// would execute follow-on actions at the warp-start instant.
        /// </summary>
        [Test]
        public void RunningWarp_SurvivesSaveAndArrivesOnce()
        {
            int cargoIds = _game.EntityIDCounter;
            int nextId = _game.NextEntityID;
            try
            {
                var epoch = _starSys.StarSysDateTime;
                var sol = TestingUtilities.BasicSol(_starSys);
                var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, 1.0, epoch);
                var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, 1.524, epoch);
                var faction = CreateTestFaction("warp-save-" + Guid.NewGuid().ToString("N"));
                if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var leoR = massVolumeDB.RadiusInM + 200_000;
                var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
                var ship = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
                ship.SetDataBlob(OrbitDB.FromPosition(earth, ship, epoch));

                if (!ship.TryGetDataBlob<WarpAbilityDB>(out var ability)) throw new KeyNotFoundException(nameof(WarpAbilityDB));
                ability.BubbleCreationCost = 1000;
                ability.BubbleSustainCost = 0;
                var action = WarpMoveAction.CreateWarpOnly(ship, mars, epoch);
                Assert.IsTrue(_game.OrderHandler.HandleOrder(action), "warp order should be accepted");
                Assert.IsTrue(ship.HasDataBlob<WarpMovingDB>());
                if (!ship.TryGetDataBlob<WarpMovingDB>(out var move)) throw new KeyNotFoundException(nameof(WarpMovingDB));
                Assert.IsTrue(move.HasStarted);
                Assert.AreEqual(ActionStatus.Running, action.Status);

                if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
                double stored = energyGenAbilityDB.EnergyStored[ability.EnergyType];
                DateTime arrival = move.PredictedExitTime;
                int shipId = ship.Id;
                Assert.IsTrue(HasWarpArrival(_starSys, shipId, arrival));

                nextId = _game.NextEntityID;
                cargoIds = _game.EntityIDCounter;
                string json = Game.Save(_game);
                _game.NextEntityID = 0;
                _game.EntityIDCounter = 0;
                var loaded = Game.Load(json);
                loaded.Settings.EnforceSingleThread = true;

                Assert.IsTrue(TryFind(loaded, shipId, out var loadedSys, out var loadedShip));
                Assert.AreEqual(1, BubblesOn(loadedSys, shipId));
                if (!loadedShip.TryGetDataBlob<ActionQueueDB>(out var loadedShipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
                var loadedWarp = loadedShipActionQueueDB.ActionList.OfType<WarpMoveAction>().Single();
                Assert.AreEqual(ActionStatus.Running, loadedWarp.Status);
                if (!loadedShip.TryGetDataBlob<EnergyGenAbilityDB>(out var loadedShipEnergyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
                double loadedStored = loadedShipEnergyGenAbilityDB.EnergyStored[ability.EnergyType];
                Assert.AreEqual(stored, loadedStored);
                Assert.IsTrue(HasWarpArrival(loadedSys, shipId, arrival));

                loaded.TimePulse.TimeStep(arrival);

                Assert.IsFalse(loadedShip.HasDataBlob<WarpMovingDB>(), "the bubble is gone after arrival");
                if (!loadedShip.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
                Assert.IsFalse(actionQueueDB.ActionList.OfType<WarpMoveAction>()
                    .Any(a => a.Status == ActionStatus.Running), "the warp no longer holds the movement lane");
                if (!loadedShip.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB2)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
                double after = energyGenAbilityDB2.EnergyStored[ability.EnergyType];
                Assert.Greater(after, loadedStored - ability.BubbleCreationCost, "arrival must not charge bubble creation again");
            }
            finally
            {
                // Load puts the high-water mark back. Restoring the pre-test
                // value would reuse ids of entities still on this shared game.
                if (_game.EntityIDCounter < cargoIds)
                    _game.EntityIDCounter = cargoIds;
                if (_game.NextEntityID < nextId)
                    _game.NextEntityID = nextId;
            }
        }

        [Test]
        public void RunningCircularise_SurvivesSaveAndClearsTheLane()
        {
            int cargoIds = _game.EntityIDCounter;
            int nextId = _game.NextEntityID;
            try
            {
                var epoch = _starSys.StarSysDateTime;
                var sol = TestingUtilities.BasicSol(_starSys);
                var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, 1.0, epoch);
                var faction = CreateTestFaction("burn-save-" + Guid.NewGuid().ToString("N"));
                if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var leoR = massVolumeDB.RadiusInM + 200_000;
                var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
                var ship = MakeMoveToShip(earth, earthAbs + new Vector3(leoR, 0, 0), faction);
                if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var earthMass = massVolumeDB2.MassDry;
                if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB3)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var shipMass = massVolumeDB3.MassDry;
                if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                double r = positionDB.RelativePosition.Length();
                ship.SetDataBlob(OrbitDB.FromAsteroidFormat_r(
                    earth, earthMass, shipMass, r / 0.8, 0.2, 0, 0, 0, 0, epoch));

                var cmd = CirculariseAction.CreateCommand(ship);
                Assert.IsTrue(_game.OrderHandler.HandleOrder(cmd));
                Assert.IsTrue(ship.HasDataBlob<NewtonSimpleMoveDB>());
                if (!ship.TryGetDataBlob<NewtonSimpleMoveDB>(out var newtonSimpleMoveDB)) throw new KeyNotFoundException(nameof(NewtonSimpleMoveDB));
                Assert.IsFalse(newtonSimpleMoveDB.IsComplete);
                Assert.AreEqual(ActionStatus.Running, cmd.Status);
                int shipId = ship.Id;

                nextId = _game.NextEntityID;
                cargoIds = _game.EntityIDCounter;
                string json = Game.Save(_game);
                _game.NextEntityID = 0;
                _game.EntityIDCounter = 0;
                var loaded = Game.Load(json);
                loaded.Settings.EnforceSingleThread = true;
                Assert.IsTrue(TryFind(loaded, shipId, out var loadedSys, out var loadedShip));
                Assert.AreEqual(1, BurnsOn(loadedSys, shipId));
                if (!loadedShip.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
                var loadedBurn = actionQueueDB.ActionList.OfType<CirculariseAction>().Single();
                Assert.AreEqual(ActionStatus.Running, loadedBurn.Status);

                bool LaneHeld() => (loadedShip.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB2) ? actionQueueDB2 : throw new KeyNotFoundException(nameof(ActionQueueDB))).ActionList.Any(a =>
                    a.IsBlocking
                    && a.ActionLanes.HasFlag(EntityAction.ActionLaneTypes.Movement)
                    && a.Status == ActionStatus.Running);
                bool BurnOpen() => loadedShip.HasDataBlob<NewtonSimpleMoveDB>()
                    && !(loadedShip.TryGetDataBlob<NewtonSimpleMoveDB>(out var loadedShipNewtonSimpleMoveDB) ? loadedShipNewtonSimpleMoveDB : throw new KeyNotFoundException(nameof(NewtonSimpleMoveDB))).IsComplete;

                var deadline = loadedSys.StarSysDateTime + TimeSpan.FromHours(6);
                while ((BurnOpen() || LaneHeld()) && loadedSys.StarSysDateTime < deadline)
                {
                    loaded.TimePulse.TimeStep(loadedSys.StarSysDateTime + TimeSpan.FromMinutes(1));
                    Assert.LessOrEqual(BurnsOn(loadedSys, shipId), 1);
                }

                Assert.IsFalse(BurnOpen(), "the burn should finish");
                Assert.IsFalse(LaneHeld(), "the burn no longer holds the movement lane");
            }
            finally
            {
                if (_game.EntityIDCounter < cargoIds)
                    _game.EntityIDCounter = cargoIds;
                if (_game.NextEntityID < nextId)
                    _game.NextEntityID = nextId;
            }
        }

        static bool TryFind(Game game, int entityId, out StarSystem system, out Entity entity)
        {
            foreach (var candidate in game.Systems)
            {
                if (candidate.TryGetEntityById(entityId, out entity))
                {
                    system = candidate;
                    return true;
                }
            }
            system = null!;
            entity = null!;
            return false;
        }

        static bool HasWarpArrival(EntityManager manager, int entityId, DateTime when)
        {
            foreach (var entry in manager.ManagerSubpulses.InstanceProcessorsQueue)
            {
                var (processor, entity) = entry.Item;
                if (processor == nameof(WarpMoveProcessor) && entity.Id == entityId && entry.Time == when)
                    return true;
            }
            return false;
        }

        static int BubblesOn(EntityManager manager, int entityId)
        {
            return manager.GetAllDataBlobsOfType<WarpMovingDB>().Count(blob => blob.OwningEntity != null && blob.OwningEntity.Id == entityId);
        }

        static int BurnsOn(EntityManager manager, int entityId)
        {
            return manager.GetAllDataBlobsOfType<NewtonSimpleMoveDB>().Count(blob => blob.OwningEntity != null && blob.OwningEntity.Id == entityId);
        }

        /// <summary>
        /// These tests TimeStep through warp arrival and follow-on circularise
        /// in one go. Standing WarpExited is default-on and would pause at
        /// drop-in, so the fixture turns that halt off. Event-pause itself is
        /// covered by EventPausePass2Tests.
        /// </summary>
        static Entity CreateTestFaction(string name)
        {
            var faction = FactionFactory.CreateFaction(_game, name);
            if (faction.TryGetDataBlob<FactionInfoDB>(out var info) && info.EventLog != null)
                info.EventLog.SetHaltsOn(EventType.WarpExited, false);
            return faction;
        }

        private void AdvanceTo(DateTime when)
        {
            if (when <= _game.TimePulse.GameGlobalDateTime)
            {
                if (when > _starSys.StarSysDateTime)
                    _starSys.ManagerSubpulses.ProcessSystem(when);
                return;
            }

            _game.TimePulse.TimeStep(when);
            var fault = _game.TimePulse.LastFault;
            Assert.That(fault, Is.Null, fault?.Report);
        }

        private static string DescribeMove(Entity ship, Goal goal)
        {
            string orbit = ship.TryGetDataBlob<OrbitDB>(out var o)
                ? $"e={o.Eccentricity:G4} sma={o.SemiMajorAxis:G4} parent={o.Parent?.Id}"
                : "no-orbit";
            string blobs = (ship.HasDataBlob<WarpMovingDB>() ? " WarpMovingDB" : "")
                           + (ship.HasDataBlob<NewtonSimpleMoveDB>() ? " NewtonSimpleMoveDB" : "");
            string queue = "";
            if (ship.TryGetDataBlob<ActionQueueDB>(out var q))
            {
                queue = string.Join(", ", q.ActionList.Select(a =>
                    $"{a.GetType().Name}:{a.Status}{(a.IsRunning ? "/run" : "")}"));
            }

            return $"t={ship.StarSysDateTime:u} goal={goal.Status} '{goal.Message}' {orbit}{blobs} queue=[{queue}]";
        }

        private static Entity MakeMoveToShip(Entity parent, Vector3 absolutePos, Entity faction)
        {
            var ship = AddPhobosWarpShip(parent, absolutePos);
            ship.FactionOwnerID = faction.Id;
            ship.SetDataBlob(new ShipInfoDB());
            AttachThrust(ship);

            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionFactionInfoDB.Data;
            data.Unlock("methalox");
            var fuel = data.CargoGoods.GetAny("methalox");
            Assert.IsNotNull(fuel, "basemod should have methalox");
            if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            newtonThrustAbilityDB.FuelType = fuel!.UniqueID;
            var storage = new CargoStorageDB(fuel.CargoTypeID, 1e12);
            storage.AddCargoByUnit(fuel, 1_000_000);
            ship.SetDataBlob(storage);
            return ship;
        }

        private static void ApplyEarthStartOrbit(
            EarthStartOrbit kind, Entity ship, Entity earth, Entity mars, Entity dest,
            DateTime epoch, Vector3 interceptOffset)
        {
            if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var earthMass = massVolumeDB.MassDry;
            if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var shipMass = massVolumeDB2.MassDry;
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var rEarth = positionDB.RelativePosition.Length();

            switch (kind)
            {
                case EarthStartOrbit.CircularPrograde:
                    ship.SetDataBlob(OrbitDB.FromPosition(earth, ship, epoch));
                    break;
                case EarthStartOrbit.CircularRetrograde:
                    ship.SetDataBlob(OrbitDB.FromAsteroidFormat_r(
                        earth, earthMass, shipMass, rEarth, 0, Math.PI, 0, 0, 0, epoch));
                    break;
                case EarthStartOrbit.EccentricPrograde:
                    // Periapsis at current radius, e = 0.4.
                    ship.SetDataBlob(OrbitDB.FromAsteroidFormat_r(
                        earth, earthMass, shipMass, rEarth / 0.6, 0.4, 0, 0, 0, 0, epoch));
                    break;
                case EarthStartOrbit.LeftoverCircularAtMars:
                case EarthStartOrbit.LeftoverCircularAtMarsRetrograde:
                {
                    var intercept = WarpMath.GetInterceptPosition(ship, dest, epoch, interceptOffset);
                    var marsAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(mars, intercept.etiDateTime);
                    var rMars = intercept.position - marsAbs;
                    if (!mars.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB3)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                    var mu = GeneralMath.StandardGravitationalParameter(
                        shipMass + massVolumeDB3.MassTotal);
                    var speed = Math.Sqrt(mu / rMars.Length());
                    var perp = Vector3.Normalise(new Vector3(-rMars.Y, rMars.X, 0));
                    if (kind == EarthStartOrbit.LeftoverCircularAtMarsRetrograde)
                        perp = -perp;
                    ship.SetDataBlob(OrbitDB.FromVelocity(earth, ship, perp * speed, epoch));
                    break;
                }
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
            }

            OrbitProcessor.ProcessEntity(ship, epoch);
        }

        [Test]
        public void RunningWarp_CloneIsAFreshOrder()
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, 1.0, epoch);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, 1.524, epoch);
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = AddPhobosWarpShip(earth, earthAbs + new Vector3(6_571_000, 0, 0));
            ship.SetDataBlob(OrbitDB.FromPosition(earth, ship, epoch));

            var action = WarpMoveAction.CreateWarpOnly(ship, mars, epoch);
            action.Execute(epoch);

            Assert.IsTrue(action.IsRunning);
            Assert.AreEqual(1, BubblesOn(_starSys, ship.Id));

            var copy = (WarpMoveAction)action.Clone();
            Assert.AreNotSame(action, copy);
            Assert.AreNotEqual(action.CmdID, copy.CmdID);
            Assert.IsFalse(copy.IsRunning);
            Assert.AreEqual(ActionStatus.Queued, copy.Status);
            Assert.AreEqual(mars.Id, copy.TargetEntityGuid);
            Assert.AreEqual(1, BubblesOn(_starSys, ship.Id), "clone must not take or duplicate the live bubble");
        }

        [Test]
        public void Warp_StoreCannotHoldTheBubble_Fails()
        {
            var (ship, action, epoch) = QueueWarpWithPower(stored: 0, storeMax: 10, reactorKw: 100);

            _game.ProcessorManager.GetInstanceProcessor(nameof(ActionQueueProcessor))
                .ProcessEntity(ship, epoch);

            Assert.AreEqual(ActionStatus.Failed, action.Status);
            Assert.AreEqual("not enough power to open a warp", action.FailureMessage);
            Assert.AreEqual(0, BubblesOn(_starSys, ship.Id));
        }

        [Test]
        public void Warp_NothingGeneratingAndShort_Fails()
        {
            var (ship, action, epoch) = QueueWarpWithPower(stored: 0, storeMax: 5000, reactorKw: 0);

            _game.ProcessorManager.GetInstanceProcessor(nameof(ActionQueueProcessor))
                .ProcessEntity(ship, epoch);

            Assert.AreEqual(ActionStatus.Failed, action.Status);
            Assert.AreEqual("not enough power to open a warp", action.FailureMessage);
            Assert.AreEqual(0, BubblesOn(_starSys, ship.Id));
        }

        [Test]
        public void Warp_ShortButAbleToCharge_StaysQueued()
        {
            var (ship, action, epoch) = QueueWarpWithPower(stored: 0, storeMax: 5000, reactorKw: 100);

            _game.ProcessorManager.GetInstanceProcessor(nameof(ActionQueueProcessor))
                .ProcessEntity(ship, epoch);

            Assert.AreEqual(ActionStatus.Queued, action.Status);
            Assert.IsFalse(action.IsRunning);
            Assert.That(action.Details, Does.Contain("Charging batteries"));
            Assert.AreEqual(0, BubblesOn(_starSys, ship.Id));
        }

        static (Entity ship, WarpMoveAction action, DateTime epoch) QueueWarpWithPower(
            double stored, double storeMax, double reactorKw)
        {
            var epoch = _starSys.StarSysDateTime;
            var sol = TestingUtilities.BasicSol(_starSys);
            var earth = AddOrbitingBody(sol, 5.972e24, 6_371_000, 1.0, epoch);
            var mars = AddOrbitingBody(sol, 0.64174e24, 3_396_200, 1.524, epoch);
            var earthAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(earth, epoch);
            var ship = AddPhobosWarpShip(earth, earthAbs + new Vector3(6_571_000, 0, 0));
            if (!ship.TryGetDataBlob<WarpAbilityDB>(out var warp)) throw new KeyNotFoundException(nameof(WarpAbilityDB));
            warp.EnergyType = "electricity";
            warp.BubbleCreationCost = 1000;
            if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var energy)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
            energy.EnergyStored["electricity"] = stored;
            energy.EnergyStoreMax["electricity"] = storeMax;
            energy.MaxOutputFromReactor = reactorKw;

            var action = WarpMoveAction.CreateWarpOnly(ship, mars, epoch);
            if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            actionQueueDB.Enqueue(action);
            return (ship, action, epoch);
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

        #endregion
    }
}
