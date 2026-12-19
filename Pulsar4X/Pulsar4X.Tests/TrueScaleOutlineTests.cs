using System.Linq;
using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests
{
    [TestFixture]
    public class TrueScaleOutlineTests
    {
        [Test]
        public void PixelsPerMetre_IsZoomOverMetresPerAu()
        {
            Assert.That(TrueScaleOutline.PixelsPerMetre(1.496e11), Is.EqualTo(1.0).Within(1e-3));
            Assert.That(TrueScaleOutline.PixelsPerMetre(Camera.MaxZoomLevel), Is.GreaterThanOrEqualTo(20.0 - 1e-6));
        }

        [Test]
        public void MaxZoom_LetsAShortMissileReachItsOutlineThreshold()
        {
            double ppm = TrueScaleOutline.PixelsPerMetre(Camera.MaxZoomLevel);
            var (len, _) = TrueScaleOutline.MissileDimensions(0, 0, 35);   // a 35 kg dart
            Assert.That(TrueScaleOutline.ShouldDraw(len, ppm, TrueScaleOutline.MissileMinLengthPx), Is.True);
        }

        [Test]
        public void ShouldDraw_HonoursTheThresholdExactly()
        {
            Assert.That(TrueScaleOutline.ShouldDraw(100, 0.16, 16), Is.True);      // exactly 16 px
            Assert.That(TrueScaleOutline.ShouldDraw(100, 0.159, 16), Is.False);
            Assert.That(TrueScaleOutline.ShouldDraw(0, 100, 16), Is.False);
            Assert.That(TrueScaleOutline.ShouldDraw(100, double.NaN, 16), Is.False);
        }

        [Test]
        public void Blend_RampsFromStartBlendToOneAtTwiceTheThreshold()
        {
            Assert.That(TrueScaleOutline.Blend(10, 0.5, 16), Is.EqualTo(0), "5 px, below");
            Assert.That(TrueScaleOutline.Blend(32, 0.5, 16), Is.EqualTo(TrueScaleOutline.StartBlend).Within(1e-9), "at threshold");
            Assert.That(TrueScaleOutline.Blend(48, 0.5, 16), Is.EqualTo(0.2 + 0.8 * 0.5).Within(1e-9), "1.5x");
            Assert.That(TrueScaleOutline.Blend(64, 0.5, 16), Is.EqualTo(1).Within(1e-9), "2x");
            Assert.That(TrueScaleOutline.Blend(640, 0.5, 16), Is.EqualTo(1), "clamped");
        }

        [Test]
        public void MissileDimensions_UsesEngineBodyWhenGiven()
        {
            var (l, d) = TrueScaleOutline.MissileDimensions(1.5, 0.19, 250);
            Assert.That(l, Is.EqualTo(1.5));
            Assert.That(d, Is.EqualTo(0.38).Within(1e-12));
        }

        [Test]
        public void MissileDimensions_FromMass_KeepsDensityAndSlenderness()
        {
            foreach (double mass in new[] { 25.0, 250.0, 2000.0 })
            {
                var (l, d) = TrueScaleOutline.MissileDimensions(0, 0, mass);
                Assert.That(l / d, Is.EqualTo(TrueScaleOutline.MissileLengthToDiameter).Within(1e-9));
                double volume = Math.PI * d * d / 4 * l;
                Assert.That(mass / volume, Is.EqualTo(TrueScaleOutline.FallbackDensityKgM3).Within(1e-6));
            }
            var (l250, _) = TrueScaleOutline.MissileDimensions(0, 0, 250);
            Assert.That(l250, Is.EqualTo(1.50).Within(0.01));
            Assert.That(TrueScaleOutline.MissileDimensions(0, 0, 0), Is.EqualTo((0.0, 0.0)));
        }

        [Test]
        public void MissileOutline_IsClosedRoundNosedAndTrueSize()
        {
            var o = TrueScaleOutline.MissileOutline(1.5, 0.375);
            Assert.That(o[0], Is.EqualTo(o[o.Length - 2]));
            Assert.That(o[1], Is.EqualTo(o[o.Length - 1]));
            var (len, width) = TrueScaleOutline.Extent(o);
            Assert.That(len, Is.EqualTo(1.5).Within(1e-12));
            Assert.That(width, Is.EqualTo(0.375).Within(1e-12));
            // One point on the centreline at the nose tip (+X).
            var tips = Enumerable.Range(0, o.Length / 2 - 1).Where(i => o[2 * i] == 0.75).ToList();
            Assert.That(tips, Has.Count.EqualTo(1));
            Assert.That(o[2 * tips[0] + 1], Is.EqualTo(0).Within(1e-12));
            // Rounded, not pointed: a little way back from the tip the nose is already much wider than a cone would be.
            double nose = Pulsar4X.Api.MissileNoseProfile.Length_m(1.5, 0.375);
            double x = 0.75 - 0.05 * nose;
            double cone = 0.1875 * 0.05;
            double halfWidth = Enumerable.Range(0, o.Length / 2).Where(i => o[2 * i] >= x - 1e-9).Max(i => Math.Abs(o[2 * i + 1]));
            Assert.That(halfWidth, Is.GreaterThan(3 * cone));
        }

        [Test]
        public void SharedMissileOutline_IsOneArrayPerBodySize()
        {
            // A missile without a design outline is drawn from its size; its icon is rebuilt every tick, so the outline (and the
            // hull mesh cached on it) must not be a fresh array each time.
            var a = TrueScaleOutline.SharedMissileOutline(2.0, 0.3);
            Assert.That(TrueScaleOutline.SharedMissileOutline(2.0, 0.3), Is.SameAs(a));
            Assert.That(TrueScaleOutline.SharedMissileOutline(2.5, 0.3), Is.Not.SameAs(a));
            Assert.That(a, Is.EqualTo(TrueScaleOutline.MissileOutline(2.0, 0.3)));
            Assert.That(HullMesh.For(a), Is.SameAs(HullMesh.For(TrueScaleOutline.SharedMissileOutline(2.0, 0.3))));
        }

        [Test]
        public void ToScreen_HeadingEast_NoseGoesRight_PortGoesUpScreen()
        {
            // +X nose at heading 0 -> screen right; +Y port -> world up -> screen y smaller.
            var pts = TrueScaleOutline.ToScreen(new double[] { 10, 0, 0, 5 }, 0, 2, 100, 200);
            Assert.That(pts[0].X, Is.EqualTo(120).Within(1e-9));
            Assert.That(pts[0].Y, Is.EqualTo(200).Within(1e-9));
            Assert.That(pts[1].X, Is.EqualTo(100).Within(1e-9));
            Assert.That(pts[1].Y, Is.EqualTo(190).Within(1e-9), "port is up the screen (Y flip)");
        }

        [Test]
        public void ToScreen_HeadingNorth_NoseGoesUpScreen_PortGoesLeft()
        {
            var pts = TrueScaleOutline.ToScreen(new double[] { 10, 0, 0, 5 }, Math.PI / 2, 1, 0, 0);
            Assert.That(pts[0].X, Is.EqualTo(0).Within(1e-9));
            Assert.That(pts[0].Y, Is.EqualTo(-10).Within(1e-9), "nose north = up the screen");
            Assert.That(pts[1].X, Is.EqualTo(-5).Within(1e-9), "port of a north-facing ship is west = screen left");
            Assert.That(pts[1].Y, Is.EqualTo(0).Within(1e-9));
        }

        [Test]
        public void ToScreen_ScalesLengthByPixelsPerMetre_AndClosesAnOpenOutline()
        {
            var open = new double[] { -5, -2, 5, -2, 5, 2, -5, 2 };
            var pts = TrueScaleOutline.ToScreen(open, 0.7, 3, 0, 0);
            Assert.That(pts.Length, Is.EqualTo(5));
            Assert.That(pts[4].X, Is.EqualTo(pts[0].X));
            Assert.That(pts[4].Y, Is.EqualTo(pts[0].Y));
            // rotation keeps edge lengths: the 10 m edge is 30 px on screen
            double dx = pts[1].X - pts[0].X, dy = pts[1].Y - pts[0].Y;
            Assert.That(Math.Sqrt(dx * dx + dy * dy), Is.EqualTo(30).Within(1e-9));
        }

        [Test]
        public void HeadingFrom_FallsBackWhenStationary()
        {
            Assert.That(TrueScaleOutline.HeadingFrom(0, 5, 9), Is.EqualTo(Math.PI / 2).Within(1e-12));
            Assert.That(TrueScaleOutline.HeadingFrom(0, 0, 1.25), Is.EqualTo(1.25));
        }

        [Test]
        public void Extent_OfAHullOutline_GivesLengthAndWidth()
        {
            var hull = new double[] { -20, 0, -10, 6, 15, 4, 25, 0, 15, -4, -10, -6, -20, 0 };
            var (l, w) = TrueScaleOutline.Extent(hull);
            Assert.That(l, Is.EqualTo(45));
            Assert.That(w, Is.EqualTo(12));
        }

        [Test]
        public void ScaleAlpha_ClampsAndRounds()
        {
            Assert.That(TrueScaleOutline.ScaleAlpha(255, 0.5), Is.EqualTo((byte)128));
            Assert.That(TrueScaleOutline.ScaleAlpha(200, 0), Is.EqualTo((byte)0));
            Assert.That(TrueScaleOutline.ScaleAlpha(200, 5), Is.EqualTo((byte)255));
        }

        [Test]
        public void Tint_DistinguishesHostileFromOwned()
        {
            Assert.That(TrueScaleOutline.Tint(OwnerRelation.Hostile), Is.Not.EqualTo(TrueScaleOutline.Tint(OwnerRelation.Owned)));
        }
    }
}
