using System;
using System.Diagnostics;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;

namespace Pulsar4X.Tests
{
    [TestFixture, Description("Tests kepler form velocity")]
    public class OrbitTests
    {
        private EntityManager _entityManager = null!;
        const double Tolerance = 1e-14;



        [SetUp]
        public void Init()
        {
            var game = TestingUtilities.CreateTestUniverse(1);
            _entityManager = game.Systems[0];
        }



        [Test]
        public void OrbitsFromVectorTests()
        {
            double parentMass = 5.97237e24;
            double objMass = 7.342e22;
            Vector3 position = new Vector3() { X = Distance.KmToM(405400) }; //moon at apoapsis
            Vector3 velocity = new Vector3() { Y = 970 }; //approx velocity of moon at apoapsis
            TestOrbitDBFromVectors(parentMass, objMass, position, velocity);

            //test high eccentricity orbit
            parentMass = 1.989e30;
            objMass = 2.2e+15;
            position = new Vector3() { X = Distance.AuToMt(0.57) }; //Halley's Comet at periapse aprox
            velocity = new Vector3() { Y = Distance.KmToM(54) };
            TestOrbitDBFromVectors(parentMass, objMass, position, velocity);



            parentMass = 1.989e30;
            objMass = 2.2e+15;
            position = new Vector3() { X = Distance.AuToMt(0.25), Y = Distance.AuToMt(0.25) };
            velocity = new Vector3() { Y = Distance.KmToM(54) };
            TestOrbitDBFromVectors(parentMass, objMass, position, velocity);

            parentMass = 1.989e30;
            objMass = 10000;
            position = new Vector3() { X = Distance.AuToMt(0.25), Y = Distance.AuToMt(0.25) };
            velocity = new Vector3() { X = Distance.KmToM(0), Y = 1000 };
            TestOrbitDBFromVectors(parentMass, objMass, position, velocity);

        }

        [Test]
        public void FailingOrbitsFromVectorTests()
        {
            double parentMass = 1.989e30;
            double objMass = 10000;
            Vector3 position = new Vector3() { X = Distance.AuToMt(0.25), Y = Distance.AuToMt(0.25) };
            Vector3 velocity = new Vector3() { X = Distance.KmToM(0), Y = Distance.KmToM(1) }; //passes
            TestOrbitDBFromVectors(parentMass, objMass, position, velocity);

            /*
            velocity = new Vector3() { X = Distance.KmToM(0), Y = -Distance.KmToM(2) }; //fails
            TestOrbitDBFromVectors(parentMass, objMass, position, velocity);

            velocity = new Vector3() { X = Distance.KmToM(1), Y = Distance.KmToM(0) }; //fails
            TestOrbitDBFromVectors(parentMass, objMass, position, velocity);

            velocity = new Vector3() { X = Distance.KmToM(-1), Y = Distance.KmToM(0) }; //fails
            TestOrbitDBFromVectors(parentMass, objMass, position, velocity);
            */
        }

        public bool TestVectorsAreEqual(Vector3 expected, Vector3 actual, double requiredAccuracy = 0.01)
        {
            Assert.AreEqual(expected.X, actual.X, requiredAccuracy);
            Assert.AreEqual(expected.Y, actual.Y, requiredAccuracy);
            Assert.AreEqual(expected.Z, actual.Z, requiredAccuracy);

            return true;
        }
        public void TestOrbitDBFromVectors(double parentMass, double objMass, Vector3 position_InMeters, Vector3 velocity_InMetersSec)
        {
            double angleΔ = 0.0000000001;
            double sgp_m = GeneralMath.StandardGravitationalParameter(objMass + parentMass);
            KeplerElements ke_m = OrbitMath.KeplerFromPositionAndVelocity(sgp_m, position_InMeters, velocity_InMetersSec, new DateTime());

            BaseDataBlob[] parentblobs = new BaseDataBlob[3];
            parentblobs[0] = new PositionDB() { AbsolutePosition = Vector3.Zero };
            parentblobs[1] = new MassVolumeDB() { MassDry = parentMass };
            parentblobs[2] = new OrbitDB();
            Entity parentEntity = Entity.Create();
            _entityManager.AddEntity(parentEntity, parentblobs);


            OrbitDB objOrbit = OrbitDB.FromVector(parentEntity, objMass, parentMass, position_InMeters, velocity_InMetersSec, new DateTime());
            //Vector3 resultPos_AU = OrbitProcessor.GetPosition_AU(objOrbit, new DateTime());

            //check LoAN
            var objLoAN = objOrbit.LongitudeOfAscendingNode;
            var keLoAN = ke_m.LoAN;
            var loANDifference = objLoAN - keLoAN;
            Assert.AreEqual(keLoAN, objLoAN, angleΔ);

            //check AoP
            var objAoP = objOrbit.ArgumentOfPeriapsis;
            var keAoP = ke_m.AoP;
            var difference = objAoP - keAoP;
            Assert.AreEqual(keAoP, objAoP, angleΔ);


            //check MeanAnomalyAtEpoch
            var objM0 = objOrbit.MeanAnomalyAtEpoch;
            var keM0 = ke_m.MeanAnomalyAtEpoch;
            Assert.AreEqual(keM0, objM0, angleΔ);
            Assert.AreEqual(objM0, OrbitMath.GetMeanAnomalyFromTime(objM0, Angle.ToDegrees(objOrbit.MeanMotion), 0), Tolerance, "meanAnomalyError");

            //checkEpoch
            var objEpoch = objOrbit.Epoch;
            var keEpoch = ke_m.Epoch;
            Assert.AreEqual(keEpoch, objEpoch);



            //check EccentricAnomaly:
            // I feel like this should be in radians
            var objE = OrbitMath.GetEccentricAnomaly(objOrbit, Angle.ToDegrees(objOrbit.MeanAnomalyAtEpoch));
            //var keE =   (OrbitMath.Gete(position, ke.SemiMajorAxis, ke.LinearEccentricity, ke.AoP));
            /*
            if (objE != keE)
            {
                var dif = objE - keE;
                Assert.AreEqual(keE, objE, angleΔ);
            }
*/
            //check trueAnomaly
            var orbTrueAnom = objOrbit.GetTrueAnomaly(new DateTime());
            var orbtaDeg = Angle.ToDegrees(orbTrueAnom);
            var differenceInRadians = orbTrueAnom - ke_m.TrueAnomalyAtEpoch;
            var differenceInDegrees = Angle.ToDegrees(differenceInRadians);
            if (ke_m.TrueAnomalyAtEpoch != orbTrueAnom)
            {

                Vector3 eccentVector = OrbitMath.EccentricityVector(sgp_m, position_InMeters, velocity_InMetersSec);
                var tacalc1 = OrbitMath.TrueAnomaly(eccentVector, position_InMeters, velocity_InMetersSec);
                var tacalc2 = OrbitMath.TrueAnomaly(sgp_m, position_InMeters, velocity_InMetersSec);

                var diffa = differenceInDegrees;
                var diffb = Angle.ToDegrees(orbTrueAnom - tacalc1);
                var diffc = Angle.ToDegrees(orbTrueAnom - tacalc2);

                var ketaDeg = Angle.ToDegrees(tacalc1);
            }

            Assert.AreEqual(0, Angle.DifferenceBetweenRadians(ke_m.TrueAnomalyAtEpoch, orbTrueAnom), angleΔ,
                "more than " + angleΔ + " radians difference, at " + differenceInRadians + " \n " +
                "(more than " + Angle.ToDegrees(angleΔ) + " degrees difference at " + differenceInDegrees + ")" + " \n " +
                "ke Angle: " + ke_m.TrueAnomalyAtEpoch + " obj Angle: " + orbTrueAnom + " \n " +
                "ke Angle: " + Angle.ToDegrees(ke_m.TrueAnomalyAtEpoch) + " obj Angle: " + Angle.ToDegrees(orbTrueAnom));

            Assert.AreEqual(ke_m.Eccentricity, objOrbit.Eccentricity);
            Assert.AreEqual(ke_m.SemiMajorAxis, objOrbit.SemiMajorAxis);


            var majAxisLenke = ke_m.SemiMajorAxis * 2;
            var majAxisLenke2 = ke_m.Apoapsis + ke_m.Periapsis;
            Assert.AreEqual(majAxisLenke, majAxisLenke2, 1.0E-4);
            var majAxisLendb = objOrbit.SemiMajorAxis * 2;
            var majAxisLendb2 = objOrbit.Apoapsis + objOrbit.Periapsis;
            Assert.AreEqual(majAxisLendb, majAxisLendb2, 1.0E-4 );
            Assert.AreEqual(majAxisLenke, majAxisLendb, 1.0E-4 );
            Assert.AreEqual(majAxisLenke2, majAxisLendb2, 1.0E-4 );



            var ke_apm = ke_m.Apoapsis;
            var db_apm = objOrbit.Apoapsis;
            var differnce = ke_apm - db_apm;
            Assert.AreEqual(ke_m.Apoapsis, objOrbit.Apoapsis, 1.0E-4 );
            Assert.AreEqual(ke_m.Periapsis, objOrbit.Periapsis, 1.0E-4 );

            Vector3 pos_m = position_InMeters;
            Vector3 result_m = objOrbit.GetPosition(new DateTime());

            double keslr = EllipseMath.SemiLatusRectum(ke_m.SemiMajorAxis, ke_m.Eccentricity);
            double keradius = EllipseMath.RadiusAtTrueAnomaly(ke_m.TrueAnomalyAtEpoch, keslr, ke_m.Eccentricity);
            Vector3 kemathPos = OrbitMath.GetRelativePosition(ke_m.LoAN, ke_m.AoP, ke_m.Inclination, ke_m.TrueAnomalyAtEpoch, keradius);

            Assert.AreEqual(kemathPos.Length(), pos_m.Length(), 0.02);

            Assert.AreEqual(kemathPos.Length(), result_m.Length(), 0.02, "TA: " + orbtaDeg);
            Assert.AreEqual(kemathPos.X, result_m.X, 0.01, "TA: " + orbtaDeg);
            Assert.AreEqual(kemathPos.Y, result_m.Y, 0.5, "TA: " + orbtaDeg);
            Assert.AreEqual(kemathPos.Z, result_m.Z, 0.01, "TA: " + orbtaDeg);

            Assert.AreEqual(pos_m.Length(), result_m.Length(), 0.02, "TA: " + orbtaDeg);
            Assert.AreEqual(pos_m.X, result_m.X, 0.01, "TA: " + orbtaDeg);
            Assert.AreEqual(pos_m.Y, result_m.Y, 0.5, "TA: " + orbtaDeg);
            Assert.AreEqual(pos_m.Z, result_m.Z, 0.01, "TA: " + orbtaDeg);

            if (velocity_InMetersSec.Z == 0)
            {
                Assert.IsTrue(ke_m.Inclination == 0);
                Assert.IsTrue(objOrbit.Inclination == 0);
            }

            //var speedVectorAU = OrbitProcessor.PreciseOrbitalVector(sgp, position, ke.SemiMajorAxis);
            //var speedVectorAU2 = OrbitProcessor.PreciseOrbitalVector(objOrbit, new DateTime());
            //Assert.AreEqual(speedVectorAU, speedVectorAU2);
    }


        [Test]
        public void TestIntercept()
        {
            double myMass = 10000;
            double parentMass = 1.989e30; //solar mass.

            BaseDataBlob[] parentblobs = new BaseDataBlob[3];
            parentblobs[0] = new PositionDB() { AbsolutePosition = Vector3.Zero };
            parentblobs[1] = new MassVolumeDB() { MassDry = parentMass };
            parentblobs[2] = new OrbitDB();
            Entity parentEntity = Entity.Create();
            _entityManager.AddEntity(parentEntity, parentblobs);

            Vector3 currentPos_m = new Vector3 { X= Distance.AuToMt( -0.77473184638034), Y =Distance.AuToMt( 0.967145228951685) };
            Vector3 currentVelocity_m = new Vector3 { Y = Distance.KmToM(40) };
            double nonNewtSpeed_m = Distance.KmToM( 283.018);

            Vector3 targetObjPosition = new Vector3 { X = Distance.AuToMt(0.149246434443459),  Y= Distance.AuToMt(-0.712107888348067) };
            Vector3 targetObjVelocity = new Vector3 { Y = Distance.KmToM(35) };


            double sgp_m = GeneralMath.StandardGravitationalParameter(myMass + parentMass);
            //KeplerElements ke = OrbitMath.KeplerFromVelocityAndPosition(sgp, targetObjPosition, targetObjVelocity);

            var currentDateTime = new DateTime(2000, 1, 1);

            OrbitDB targetOrbit = OrbitDB.FromVector(parentEntity, myMass, parentMass, targetObjPosition, targetObjVelocity, currentDateTime);



            var intercept_m = WarpMath.GetInterceptPosition_m(currentPos_m, nonNewtSpeed_m, targetOrbit ,currentDateTime);

            var futurePos1_m = OrbitMath.GetAbsolutePosition(targetOrbit ,intercept_m.Item2);

            var futurePos2_m =  intercept_m.Item1;




            Assert.AreEqual(futurePos1_m.Length(), futurePos2_m.Length(), 0.01);
            Assert.AreEqual(futurePos1_m.X, futurePos2_m.X, 0.01);
            Assert.AreEqual(futurePos1_m.Y, futurePos2_m.Y, 0.01);
            Assert.AreEqual(futurePos1_m.Z, futurePos2_m.Z, 0.01);
            var time = intercept_m.Item2 - currentDateTime;
            var distance_m = (currentPos_m - intercept_m.Item1).Length();
            var speed = distance_m / time.TotalSeconds;
            var distb_m = nonNewtSpeed_m * time.TotalSeconds;

            var timeb = distance_m / nonNewtSpeed_m;

            Assert.AreEqual(nonNewtSpeed_m, speed, 1.0e-4 );

            var dif = distance_m - distb_m;
            Assert.AreEqual(distance_m, distb_m, 100.0, "Out by a difference of " + dif + " meters");
        }

        [Test]
        public void TestNewtonTrajectory()
        {
            Entity parentEntity = TestingUtilities.BasicEarth(_entityManager);

            Vector3 absolutePosition = new Vector3(0, Distance.AuToMt(8.52699302490434E-05), 0);

			PositionDB pos1 = new PositionDB(parentEntity) { AbsolutePosition = absolutePosition };
            var newt1 = new NewtonMoveDB(parentEntity, new Vector3(-10.0, 0, 0)){ ManuverDeltaV = new Vector3(0,1,0)};
            BaseDataBlob[] objBlobs1 = new BaseDataBlob[4];
            objBlobs1[0] = pos1;
            objBlobs1[1] = new MassVolumeDB() { MassDry = 10000 };
            objBlobs1[2] = new NewtonThrustAbilityDB(_entityManager.ManagerID);
            objBlobs1[3] = newt1;
            Entity objEntity1 = Entity.Create();
            _entityManager.AddEntity(objEntity1, objBlobs1);


            PositionDB pos2 = new PositionDB(parentEntity) { AbsolutePosition = absolutePosition };
            var newt2 = new NewtonMoveDB(parentEntity, new Vector3(-10.0, 0, 0)){ ManuverDeltaV = new Vector3(0,1,0)};
            BaseDataBlob[] objBlobs2 = new BaseDataBlob[4];
            objBlobs2[0] = pos2;
            objBlobs2[1] = new MassVolumeDB() { MassDry = 10000 };
            objBlobs2[2] = new NewtonThrustAbilityDB(_entityManager.ManagerID);
            objBlobs2[3] = newt2;
            Entity objEntity2 = Entity.Create();
            _entityManager.AddEntity(objEntity2, objBlobs2);

            /*
            var nowTime = DateTime.Now;
            var timeSpan = TimeSpan.FromSeconds(1);
            for (int i = 0; i < 100; i++)
            {
                NewtonionMovementProcessor.NewtonMove(newt1, nowTime);

                nowTime += timeSpan;
                //this is a hacky way to allow us to increment each second,
                //since the above method looks at the manager datetime and we're not updating that.
                newt1.LastProcessDateTime -= TimeSpan.FromSeconds(1);
            }
            NewtonionMovementProcessor.NewtonMove(newt2, nowTime);
            var distance1 = (pos1.RelativePosition.Length());
            var distance2 = (pos2.RelativePosition.Length());

            Assert.AreEqual(distance1, distance2); //if we put the variable timstep which is related to the speed of the object in we'll have to give this a delta
            */
        }

    }
}
