using System;
using NUnit.Framework;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests
{
    [TestFixture]
    public class MissileInterceptOverlayTests
    {
        static void AssertFinite(Vector3 v)
        {
            Assert.That(double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z), Is.True);
        }

        [Test]
        public void StationaryTarget_HeadOn_InterceptIsTheTarget()
        {
            var r = MissileInterceptOverlayMath.Compute(
                new Vector3(0, 0, 0), new Vector3(1000, 0, 0),
                new Vector3(10000, 0, 0), Vector3.Zero);
            Assert.That(r.HasIntercept, Is.True);
            Assert.That(r.TimeToGo_s, Is.EqualTo(10).Within(1e-9));
            Assert.That(r.InterceptPosition_m.X, Is.EqualTo(10000).Within(1e-6));
            Assert.That(r.MissDistance_m, Is.EqualTo(0).Within(1e-6));
            Assert.That(r.TargetRelativeVelocity_mps.X, Is.EqualTo(1000).Within(1e-9));
        }

        [Test]
        public void SharedOrbitalVelocity_RelativeVectorPointsAtTarget_InterceptAheadOfTarget()
        {
            // Both share +250 m/s along +Y (orbit); missile adds 1000 m/s toward the target on +X.
            var orbit = new Vector3(0, 250, 0);
            var r = MissileInterceptOverlayMath.Compute(
                new Vector3(0, 0, 0), orbit + new Vector3(1000, 0, 0),
                new Vector3(10000, 0, 0), orbit);
            Assert.That(r.HasRelativeVelocity, Is.True);
            Assert.That(r.TargetRelativeVelocity_mps.X, Is.EqualTo(1000).Within(1e-9));
            Assert.That(r.TargetRelativeVelocity_mps.Y, Is.EqualTo(0).Within(1e-9), "shared orbital velocity cancels");
            Assert.That(r.HasIntercept, Is.True);
            Assert.That(r.TimeToGo_s, Is.EqualTo(10).Within(1e-9));
            Assert.That(r.InterceptPosition_m.X, Is.EqualTo(10000).Within(1e-6));
            Assert.That(r.InterceptPosition_m.Y, Is.EqualTo(2500).Within(1e-6), "target moves 250 m/s for 10 s");
            Assert.That(r.MissDistance_m, Is.EqualTo(0).Within(1e-6));
        }

        [Test]
        public void LateralMissVelocity_RelativeVectorAnglesOffLos_ClosestApproachMatchesGeometry()
        {
            // Target stationary at (10000, 0); missile flies at (1000, 100): misses by 1000 m at t = 9.901 s.
            var r = MissileInterceptOverlayMath.Compute(
                new Vector3(0, 0, 0), new Vector3(1000, 100, 0),
                new Vector3(10000, 0, 0), Vector3.Zero);
            Assert.That(r.HasIntercept, Is.True);
            double expectedT = 10000.0 * 1000 / (1000.0 * 1000 + 100.0 * 100);
            Assert.That(r.TimeToGo_s, Is.EqualTo(expectedT).Within(1e-9));
            Assert.That(r.InterceptPosition_m.X, Is.EqualTo(10000).Within(1e-6));
            double expectedMiss = 10000.0 * 100 / System.Math.Sqrt(1000.0 * 1000 + 100.0 * 100);
            Assert.That(r.MissDistance_m, Is.EqualTo(expectedMiss).Within(1e-6));
            double angle = System.Math.Atan2(r.TargetRelativeVelocity_mps.Y, r.TargetRelativeVelocity_mps.X);
            Assert.That(angle, Is.EqualTo(System.Math.Atan2(100, 1000)).Within(1e-12));
            Assert.That(System.Math.Abs(angle), Is.GreaterThan(0.05), "angled off the line of sight");
        }

        [Test]
        public void RecedingTarget_NoIntercept_ButRelativeVectorStillShown()
        {
            var r = MissileInterceptOverlayMath.Compute(
                new Vector3(0, 0, 0), new Vector3(-500, 0, 0),
                new Vector3(10000, 0, 0), Vector3.Zero);
            Assert.That(r.HasIntercept, Is.False);
            Assert.That(r.HasRelativeVelocity, Is.True);
            AssertFinite(r.InterceptPosition_m);
            Assert.That(double.IsFinite(r.TimeToGo_s), Is.True);
        }

        [Test]
        public void NoRelativeMotion_OrNonFiniteInput_ReturnsNothing()
        {
            var still = MissileInterceptOverlayMath.Compute(
                new Vector3(0, 0, 0), new Vector3(0, 250, 0),
                new Vector3(10000, 0, 0), new Vector3(0, 250, 0));
            Assert.That(still.HasIntercept, Is.False);
            Assert.That(still.HasRelativeVelocity, Is.False);

            var nan = MissileInterceptOverlayMath.Compute(
                new Vector3(double.NaN, 0, 0), new Vector3(1000, 0, 0),
                new Vector3(10000, 0, 0), Vector3.Zero);
            Assert.That(nan.HasIntercept, Is.False);
            Assert.That(nan.HasRelativeVelocity, Is.False);
            AssertFinite(nan.InterceptPosition_m);

            var inf = MissileInterceptOverlayMath.Compute(
                Vector3.Zero, new Vector3(double.PositiveInfinity, 0, 0),
                new Vector3(10000, 0, 0), Vector3.Zero);
            Assert.That(inf.HasIntercept, Is.False);
            AssertFinite(inf.TargetRelativeVelocity_mps);
        }

        [Test]
        public void VerySlowClosing_ClampsToHorizon()
        {
            var r = MissileInterceptOverlayMath.Compute(
                new Vector3(0, 0, 0), new Vector3(1, 0, 0),
                new Vector3(10000, 0, 0), Vector3.Zero);
            Assert.That(r.HasIntercept, Is.True);
            Assert.That(r.TimeToGo_s, Is.EqualTo(MissileInterceptOverlayMath.MaxHorizon_s).Within(1e-9));
            Assert.That(r.MissilePositionAtIntercept_m.X, Is.EqualTo(600).Within(1e-6));
        }

        [Test]
        public void ProjectileView_DefaultsToNoTarget()
        {
            Assert.That(new Pulsar4X.Api.ProjectileView().TargetId, Is.EqualTo(-1));
        }
    }
}

namespace Pulsar4X.Tests
{
    [TestFixture]
    public class MissileInterceptOverlayFrameTests
    {
        // Ceres: GM ~ 6.26325e10 m^3/s^2; circular orbit at 1000 km -> ~250 m/s.
        const double MuCeres = 6.26325e10;
        static readonly DateTime Now = new DateTime(2050, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        static Pulsar4X.Orbital.KeplerElements Circular(double radius, double phase, double mu)
        {
            double v = System.Math.Sqrt(mu / radius);
            return Pulsar4X.Orbital.OrbitalMath.KeplerFromPositionAndVelocity(mu,
                new Vector3(radius * System.Math.Cos(phase), radius * System.Math.Sin(phase), 0),
                new Vector3(-v * System.Math.Sin(phase), v * System.Math.Cos(phase), 0), Now);
        }

        [Test]
        public void ParentOrbitingSol_GhostStaysAroundParent_NotCarriedDownParentsOrbit()
        {
            var ceresNow = new Vector3(4.0e11, 1.0e11, 0);
            var ceresVel = new Vector3(3000, 17700, 0);

            var target = Circular(1.0e6, 0.0, MuCeres);
            var (tRel, tVel) = Pulsar4X.Orbital.OrbitalMath.GetStateVectors(target, Now);
            var tVel3 = new Vector3(tVel.X, tVel.Y, 0);
            var mRel = tRel + new Vector3(-50000, 0, 0);
            var mVel = tVel3 + new Vector3(1000, 0, 0);

            var r = MissileInterceptOverlayMath.Compute(mRel, mVel, tRel, tVel3);
            Assert.That(r.HasIntercept, Is.True);
            var at = Now + TimeSpan.FromSeconds(r.TimeToGo_s);
            var ghostRel = Pulsar4X.Orbital.OrbitalMath.GetPosition(target, at);
            var ghost = MissileInterceptOverlayMath.AnchorToParentNow(ceresNow, ghostRel);

            Assert.That((ghost - ceresNow).Length(), Is.LessThan(1.1e6), "ghost stays around Ceres");
            Assert.That((ghostRel - tRel).Length(), Is.LessThan(300 * r.TimeToGo_s + 1), "ghost just ahead of the target");

            // Old absolute-frame placement: the target's absolute velocity carries Ceres's ~18 km/s solar motion.
            var old = MissileInterceptOverlayMath.Compute(ceresNow + mRel, mVel + ceresVel, ceresNow + tRel, tVel3 + ceresVel);
            Assert.That((old.InterceptPosition_m - ghost).Length(), Is.GreaterThan(100000), "absolute placement drifts off by the parent's motion");
        }

        [Test]
        public void GhostOnCurvedOrbit_LiesOnTheOrbit_WhereStraightLineWouldDriftOff()
        {
            var target = Circular(1.0e6, 0.0, MuCeres);
            double period = 2 * System.Math.PI * System.Math.Sqrt(System.Math.Pow(1.0e6, 3) / MuCeres);
            double tGo = period / 4;
            var at = Now + TimeSpan.FromSeconds(tGo);
            var (p0, v0) = Pulsar4X.Orbital.OrbitalMath.GetStateVectors(target, Now);
            var onOrbit = Pulsar4X.Orbital.OrbitalMath.GetPosition(target, at);
            var straight = p0 + new Vector3(v0.X, v0.Y, 0) * tGo;

            Assert.That(onOrbit.Length(), Is.EqualTo(1.0e6).Within(1.0), "on the circular orbit");
            Assert.That((straight - onOrbit).Length(), Is.GreaterThan(100000), "straight tangent drifts off the curve");
        }
    }
}
