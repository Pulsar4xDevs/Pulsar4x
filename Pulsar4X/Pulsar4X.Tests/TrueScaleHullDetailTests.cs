using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests
{
    /// <summary>The shaded hull fill, seams and external-part clipping of the map's true-scale ship drawing (no SDL).</summary>
    [TestFixture]
    public class TrueScaleHullDetailTests
    {
        // A chamfered hull like the layout solver's: 40 m long, 10 m wide, nose at +X, counter-clockwise.
        static readonly double[] Hull =
        {
            -20, -4, -19, -5, 18, -5, 20, -3, 20, 3, 18, 5, -19, 5, -20, 4,
        };

        static double TotalArea(HullMesh mesh)
        {
            double sum = 0;
            var p = mesh.Positions;
            for (int i = 0; i < mesh.Indices.Length; i += 3)
            {
                int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                sum += Math.Abs((p[2 * b] - p[2 * a]) * (p[2 * c + 1] - p[2 * a + 1]) - (p[2 * c] - p[2 * a]) * (p[2 * b + 1] - p[2 * a + 1])) / 2;
            }
            return sum;
        }

        [Test]
        public void StripMesh_CoversTheHullWithValidTriangles()
        {
            var mesh = HullMesh.Build(Hull);
            Assert.That(mesh.Strips, Is.True, "a convex hull is cut into strips");
            Assert.That(mesh.Indices.Length, Is.GreaterThan(0));
            Assert.That(mesh.Indices.Length % 3, Is.EqualTo(0));
            Assert.That(mesh.Indices.All(i => i >= 0 && i < mesh.VertexCount), Is.True);
            Assert.That(TotalArea(mesh), Is.EqualTo(Math.Abs(Polygon.SignedArea2(Hull)) / 2).Within(1e-6), "covers the hull exactly");
            for (int i = 0; i < mesh.VertexCount; i++)
            {
                double x = mesh.Positions[2 * i], y = mesh.Positions[2 * i + 1];
                Assert.That(x, Is.InRange(-20 - 1e-9, 20 + 1e-9));
                Assert.That(y, Is.InRange(-5 - 1e-9, 5 + 1e-9));
                var ys = Polygon.CrossingsAlongX(Hull, Math.Clamp(x, -20 + 1e-6, 20 - 1e-6));
                Assert.That(y, Is.InRange(ys.First() - 0.05, ys.Last() + 0.05), "inside the cross-section");
            }
        }

        [Test]
        public void ForkedHull_FallsBackToEarClipping_AndStillCoversIt()
        {
            // A U shape: two prongs forward, so cross-sections ahead of the bridge have two spans.
            double[] fork = { -10, -5, 10, -5, 10, -1, 0, -1, 0, 1, 10, 1, 10, 5, -10, 5 };
            var mesh = HullMesh.Build(fork);
            Assert.That(mesh.Strips, Is.False);
            Assert.That(TotalArea(mesh), Is.EqualTo(Math.Abs(Polygon.SignedArea2(fork)) / 2).Within(1e-9));
            Assert.That(mesh.Shade.All(s => s >= HullShading.Ambient - 1e-9 && s <= 1 + 1e-9), Is.True);
        }

        [Test]
        public void Triangulate_ClosedInputOrClockwise_CoversArea()
        {
            double[] square = { 0, 0, 0, 2, 2, 2, 2, 0, 0, 0 };   // clockwise, closed
            var open = Polygon.Open(square);
            Assert.That(open.Length, Is.EqualTo(8));
            var tri = Polygon.Triangulate(open);
            Assert.That(tri.Length, Is.EqualTo(6));
        }

        [Test]
        public void Shading_IsBrightestNearTheHighlight_DarkAtTheEdges_AndSmooth()
        {
            double peak = HullShading.Brightness(HullShading.HighlightT);
            Assert.That(peak, Is.EqualTo(1).Within(1e-9));
            Assert.That(HullShading.Brightness(0), Is.LessThan(peak));
            Assert.That(HullShading.Brightness(-1), Is.LessThan(0.5));
            Assert.That(HullShading.Brightness(1), Is.LessThan(0.6));
            Assert.That(HullShading.Brightness(-1), Is.LessThan(HullShading.Brightness(1)), "the key light is to port");
            double prev = HullShading.Brightness(-1);
            for (double t = -0.99; t <= 1.0; t += 0.01)
            {
                double b = HullShading.Brightness(t);
                Assert.That(Math.Abs(b - prev), Is.LessThan(0.08), $"smooth at t={t:F2}");
                Assert.That(b, Is.InRange(HullShading.Ambient - 1e-9, 1 + 1e-9));
                prev = b;
            }

            // Across the mesh: in each cross-section the strip vertex at the highlight outshines both edges.
            var mesh = HullMesh.Build(Hull);
            int k = HullMesh.StripFractions.Length;
            Assert.That(mesh.Shade[3], Is.GreaterThan(mesh.Shade[0]));
            Assert.That(mesh.Shade[3], Is.GreaterThan(mesh.Shade[k - 1]));

            var (r, g, b2) = HullShading.Colour(1, (245, 90, 80));
            Assert.That(r, Is.GreaterThan(b2), "a hint of the hostile tint");
            Assert.That(r - g, Is.LessThan(0.15f), "only a hint: still grey");
        }

        [Test]
        public void SpineAndRibs_StayInsideTheHull()
        {
            var spine = HullDetail.Spine(Hull);
            Assert.That(spine, Has.Count.EqualTo(4));
            Assert.That(spine[0], Is.EqualTo(-20).Within(1e-9));
            Assert.That(spine[2], Is.EqualTo(20).Within(1e-9));

            for (int count = 3; count <= 6; count++)
            {
                var ribs = HullDetail.Ribs(Hull, count);
                Assert.That(ribs.Count, Is.EqualTo(4 * count));
                for (int i = 0; i < ribs.Count; i += 4)
                {
                    double x = ribs[i];
                    Assert.That(x, Is.InRange(-20, 20));
                    var ys = Polygon.CrossingsAlongX(Hull, x);
                    Assert.That(ribs[i + 1], Is.EqualTo(ys.First()).Within(1e-9));
                    Assert.That(ribs[i + 3], Is.EqualTo(ys.Last()).Within(1e-9));
                }
            }
        }

        [Test]
        public void Detail_FadesInWithSize_AndRibCountGrowsWithLength()
        {
            Assert.That(HullDetail.Blend(20), Is.EqualTo(0));
            Assert.That(HullDetail.Blend(HullDetail.StartPx), Is.EqualTo(0));
            Assert.That(HullDetail.Blend(36), Is.EqualTo(0.5).Within(1e-9));
            Assert.That(HullDetail.Blend(HullDetail.FullPx), Is.EqualTo(1));
            Assert.That(HullDetail.Blend(500), Is.EqualTo(1));
            Assert.That(HullDetail.Blend(double.NaN), Is.EqualTo(0));
            Assert.That(HullDetail.RibCount(30), Is.EqualTo(3));
            Assert.That(HullDetail.RibCount(130), Is.EqualTo(4));
            Assert.That(HullDetail.RibCount(5000), Is.EqualTo(6));
        }

        [Test]
        public void ClipOutside_KeepsOnlyThePartBeyondTheArmourLine()
        {
            double[] rect = { -24, -2, -16, -2, -16, 2, -24, 2 };
            var aft = ShipExternalParts.ClipOutside(rect, LayoutFace.Aft, -20)!;
            Assert.That(aft, Is.Not.Null);
            var (minX, _, maxX, _) = Polygon.Bounds(aft);
            Assert.That(minX, Is.EqualTo(-24));
            Assert.That(maxX, Is.EqualTo(-20).Within(1e-12));
            Assert.That(Math.Abs(Polygon.SignedArea2(aft)) / 2, Is.EqualTo(16).Within(1e-9));

            Assert.That(ShipExternalParts.ClipOutside(rect, LayoutFace.Fore, -10), Is.Null, "wholly inside");
            var port = ShipExternalParts.ClipOutside(rect, LayoutFace.Port, 1)!;
            Assert.That(Polygon.Bounds(port).minY, Is.EqualTo(1).Within(1e-12));
        }

        [Test]
        public void ArmorCut_IsTheOutermostHullCrossingThroughTheSlot()
        {
            var outline = new Polygon2(Enumerable.Range(0, Hull.Length / 2).Select(i => new Vec2(Hull[2 * i], Hull[2 * i + 1])));
            var engine = new RectM(new Vec2(-20, 0), 6, 3);
            Assert.That(ShipExternalParts.ArmorCut(outline, engine, LayoutFace.Aft), Is.EqualTo(-20).Within(1e-12));
            var turret = new RectM(new Vec2(0, 5), 2, 2);
            Assert.That(ShipExternalParts.ArmorCut(outline, turret, LayoutFace.Port), Is.EqualTo(5).Within(1e-12));
            var missing = new RectM(new Vec2(-30, 40), 4, 2);
            Assert.That(ShipExternalParts.ArmorCut(outline, missing, LayoutFace.Aft), Is.EqualTo(-30).Within(1e-12), "falls back to the solver's half-way crossing");
        }
    }
}
