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
