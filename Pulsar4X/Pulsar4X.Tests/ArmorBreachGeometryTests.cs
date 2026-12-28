using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests;

/// <summary>
/// Armour holes and blown-off parts on the map: the outline-plate mapping (ShipArmorBreaches), the notch and trim geometry
/// (ArmorBreachMesh), and the ship view's destroyed-part filtering, on a real ship from the Sol Flashpoint scenario.
/// </summary>
[TestFixture]
public class ArmorBreachGeometryTests
{
    // A 10 x 4 m hull, counter-clockwise from the starboard aft corner.
    static readonly double[] Box = { -5, -2, 5, -2, 5, 2, -5, 2 };
    static readonly Polygon2 BoxOutline = new(new[] { new Vec2(-5, -2), new Vec2(5, -2), new Vec2(5, 2), new Vec2(-5, 2) });

    static readonly BayDoorSpan[] NoDoors = Array.Empty<BayDoorSpan>();

    static double TriangleArea(double[] p, int a, int b, int c)
        => ((p[2 * b] - p[2 * a]) * (p[2 * c + 1] - p[2 * a + 1]) - (p[2 * c] - p[2 * a]) * (p[2 * b + 1] - p[2 * a + 1])) / 2;

    static double Length(double[] pts)
    {
        double sum = 0;
        for (int i = 0; i + 3 < pts.Length; i += 2)
            sum += Math.Sqrt(Math.Pow(pts[i + 2] - pts[i], 2) + Math.Pow(pts[i + 3] - pts[i + 1], 2));
        return sum;
    }

    // ---- plate id to outline segment ----

    [Test]
    public void Plates_OfAnAxisAlignedOutline_AreOnePerEdge_AndFollowTheOutline()
    {
        var plates = ShipArmorBreaches.Plates(BoxOutline, NoDoors);
        Assert.That(plates.Select(p => p.Id), Is.EqualTo(new[] { "armor.0", "armor.1", "armor.2", "armor.3" }));
        Assert.That(plates[0], Is.EqualTo(new ShipArmorBreaches.Plate("armor.0", -5, -2, 5, -2)));
        Assert.That(plates[2], Is.EqualTo(new ShipArmorBreaches.Plate("armor.2", 5, 2, -5, 2)));
    }

    [Test]
    public void Plates_OfASlantedEdge_AreCutIntoPieces_SplitEndToEnd()
    {
        // Edge 1 runs (4,0) to (0,3) (length 5): ceil(5 / 0.5) = 10, capped at 8 pieces; edge 0 and 2 are axis aligned.
        var outline = new Polygon2(new[] { new Vec2(0, 0), new Vec2(4, 0), new Vec2(0, 3) });
        var plates = ShipArmorBreaches.Plates(outline, NoDoors);
        var slanted = plates.Where(p => p.Id.StartsWith("armor.1.")).ToList();
        Assert.That(slanted, Has.Count.EqualTo(ShipSceneBuilder.MaxSlantPieces));
        Assert.That(slanted.Select(p => p.Id), Is.EqualTo(Enumerable.Range(0, 8).Select(k => $"armor.1.{k}")));
        Assert.That((slanted[0].X0, slanted[0].Y0), Is.EqualTo((4.0, 0.0)));
        Assert.That(slanted[^1].X1, Is.EqualTo(0).Within(1e-12));
        Assert.That(slanted[^1].Y1, Is.EqualTo(3).Within(1e-12));
        for (int k = 1; k < slanted.Count; k++)
        {
            Assert.That(slanted[k].X0, Is.EqualTo(slanted[k - 1].X1).Within(1e-12));
            Assert.That(slanted[k].Y0, Is.EqualTo(slanted[k - 1].Y1).Within(1e-12));
        }
        Assert.That(plates.Count(p => p.Id == "armor.0"), Is.EqualTo(1));
        Assert.That(plates.Count(p => p.Id == "armor.2"), Is.EqualTo(1), "the closing edge (0,3) to (0,0) is axis aligned");
    }

    [Test]
    public void Plates_SkipAZeroLengthEdge_ButKeepTheEdgeNumbering()
    {
        var outline = new Polygon2(new[] { new Vec2(0, 0), new Vec2(0, 0), new Vec2(4, 0), new Vec2(4, 2) });
        var ids = ShipArmorBreaches.Plates(outline, NoDoors).Select(p => p.Id).ToList();
        Assert.That(ids, Does.Not.Contain("armor.0"));
        Assert.That(ids, Does.Contain("armor.1"));
    }

    [Test]
    public void Of_IsNullWhenNothingIsDamaged()
    {
        Assert.That(ShipArmorBreaches.Of(BoxOutline, NoDoors, null), Is.Null);
        Assert.That(ShipArmorBreaches.Of(null, NoDoors, new Dictionary<string, float> { ["armor.0"] = 0f }), Is.Null);
        Assert.That(ShipArmorBreaches.Of(BoxOutline, NoDoors, new Dictionary<string, float>()), Is.Null);
        Assert.That(ShipArmorBreaches.Of(BoxOutline, NoDoors, new Dictionary<string, float> { ["armor.0"] = 1f, ["armor.1"] = 2f, ["armor.2"] = float.NaN, ["armor.9"] = 0f }), Is.Null,
            "full health, not a number and unknown plates are all intact");
    }

    [Test]
    public void Of_ListsDamagedPlates_InOutlineOrder_WithClampedHealth()
    {
        var health = new Dictionary<string, float> { ["armor.2"] = 0.4f, ["armor.0"] = 0f, ["armor.3"] = -0.5f, ["armor.1"] = 1f };
        var breaches = ShipArmorBreaches.Of(BoxOutline, NoDoors, health)!;
        Assert.That(breaches, Is.EqualTo(new[]
        {
            new ArmorBreachSegment(-5, -2, 5, -2, 0f),
            new ArmorBreachSegment(5, 2, -5, 2, 0.4f),
            new ArmorBreachSegment(-5, 2, -5, -2, 0f),
        }));
    }

    [Test]
    public void Of_FindsAPieceOfASlantedEdge_ByItsSubId()
    {
        var outline = new Polygon2(new[] { new Vec2(0, 0), new Vec2(4, 0), new Vec2(0, 3) });
        var breaches = ShipArmorBreaches.Of(outline, NoDoors, new Dictionary<string, float> { ["armor.1.2"] = 0f })!;
        Assert.That(breaches, Has.Length.EqualTo(1));
        var edge = new Vec2(-4, 3);
        Assert.That(breaches[0].X0, Is.EqualTo(4 + edge.X * 2 / 8).Within(1e-12));
        Assert.That(breaches[0].Y1, Is.EqualTo(0 + edge.Y * 3 / 8).Within(1e-12));
    }

    // ---- notch geometry ----

    [Test]
    public void DepthOf_IsZeroWhenIntact_AndShallowerWhenChipped()
    {
        Assert.That(ArmorBreachMesh.DepthOf(4, 1f, 0), Is.EqualTo(0));
        Assert.That(ArmorBreachMesh.DepthOf(4, 1.5f, 0), Is.EqualTo(0));
        Assert.That(ArmorBreachMesh.DepthOf(4, float.NaN, 0), Is.EqualTo(0));
        Assert.That(ArmorBreachMesh.DepthOf(0, 0f, 0), Is.EqualTo(0));
        double breach = ArmorBreachMesh.DepthOf(4, 0f, 0);
        double half = ArmorBreachMesh.DepthOf(4, 0.5f, 0);
        double light = ArmorBreachMesh.DepthOf(4, 0.9f, 0);
        Assert.That(breach, Is.EqualTo(4 * ArmorBreachMesh.DepthPerLength).Within(1e-12));
        Assert.That(half, Is.GreaterThan(0).And.LessThan(breach));
        Assert.That(light, Is.GreaterThan(0).And.LessThan(half), "the healthier the plate, the shallower the scuff");
    }

    [Test]
    public void DepthOf_IsClamped_ToAMinimum_AndAFractionOfTheHullWidth()
    {
        Assert.That(ArmorBreachMesh.DepthOf(0.01, 0f, 0), Is.EqualTo(ArmorBreachMesh.MinDepthM));
        Assert.That(ArmorBreachMesh.DepthOf(50, 0f, 4), Is.EqualTo(4 * ArmorBreachMesh.MaxHullWidthFraction).Within(1e-12), "a long plate cannot cut across the ship");
        Assert.That(ArmorBreachMesh.DepthOf(50, 0f, 0), Is.EqualTo(50 * ArmorBreachMesh.DepthPerLength).Within(1e-12), "0 width: no cap");
    }

    [Test]
    public void Build_IsNullForAnIntactPlate_OrNoLength()
    {
        Assert.That(ArmorBreachMesh.Build(new ArmorBreachSegment(0, 0, 4, 0, 1f)), Is.Null);
        Assert.That(ArmorBreachMesh.Build(new ArmorBreachSegment(0, 0, 4, 0, 3f)), Is.Null);
        Assert.That(ArmorBreachMesh.Build(new ArmorBreachSegment(1, 1, 1, 1, 0f)), Is.Null);
    }

    [Test]
    public void Build_Breach_BitesInwardFromTheHullEdge_AndStaysWithinItsDepth()
    {
        // Along +X with the ship on the left (+Y).
        var mesh = ArmorBreachMesh.Build(new ArmorBreachSegment(-1, 0, 3, 0, 0f))!;
        Assert.That(mesh.Breached, Is.True);
        Assert.That(mesh.DepthM, Is.EqualTo(4 * ArmorBreachMesh.DepthPerLength).Within(1e-12));
        var p = mesh.Positions;
        double deepest = 0;
        for (int i = 0; i < mesh.VertexCount; i++)
        {
            double x = p[2 * i], y = p[2 * i + 1];
            Assert.That(x, Is.InRange(-1 - 1e-12, 3 + 1e-12), "within the plate's span");
            Assert.That(y, Is.InRange(-1e-12, mesh.DepthM + 1e-12), "inward only, never deeper than the depth");
            if (mesh.Rim[i] == 0)
                Assert.That(y, Is.EqualTo(0).Within(1e-12), "a rim weight of 0 is on the hull edge");
            deepest = Math.Max(deepest, y);
        }
        Assert.That(deepest, Is.GreaterThan(mesh.DepthM * 0.4), "it reads as a real bite");
        Assert.That((mesh.RimLine[0], mesh.RimLine[1]), Is.EqualTo((-1.0, 0.0)), "the notch starts on the plate's first end");
        Assert.That((mesh.RimLine[^2], mesh.RimLine[^1]), Is.EqualTo((3.0, 0.0)), "and ends on its second");
        Assert.That(mesh.RimLine.Length / 2, Is.InRange(ArmorBreachMesh.MinPoints + 2, ArmorBreachMesh.MaxPoints + 2));
    }

    [Test]
    public void Build_BitesToTheLeftOfTheSegmentWhicheverWayItRuns()
    {
        var up = ArmorBreachMesh.Build(new ArmorBreachSegment(2, -1, 2, 3, 0f))!;      // heading +Y: inside is -X
        for (int i = 0; i < up.VertexCount; i++)
            Assert.That(up.Positions[2 * i], Is.LessThanOrEqualTo(2 + 1e-12));
        Assert.That(Enumerable.Range(0, up.VertexCount).Min(i => up.Positions[2 * i]), Is.LessThan(2 - 0.3));

        var back = ArmorBreachMesh.Build(new ArmorBreachSegment(3, 0, -1, 0, 0f))!;    // heading -X: inside is -Y
        for (int i = 0; i < back.VertexCount; i++)
            Assert.That(back.Positions[2 * i + 1], Is.LessThanOrEqualTo(1e-12));
    }

    [Test]
    public void Build_IsDeterministic_AndDiffersFromPlateToPlate()
    {
        var seg = new ArmorBreachSegment(0, 0, 4, 0, 0f);
        var a = ArmorBreachMesh.Build(seg)!;
        var b = ArmorBreachMesh.Build(seg)!;
        Assert.That(b.Positions, Is.EqualTo(a.Positions));
        Assert.That(b.Indices, Is.EqualTo(a.Indices));
        var other = ArmorBreachMesh.Build(new ArmorBreachSegment(0, 5, 4, 5, 0f))!;
        double[] Heights(ArmorBreachMesh m) => Enumerable.Range(0, m.RimLine.Length / 2).Select(i => m.RimLine[2 * i + 1]).ToArray();
        Assert.That(Heights(other).Select(y => y - 5), Is.Not.EqualTo(Heights(a)), "a different plate gets a different jag");
    }

    [Test]
    public void Build_TrianglesFillExactlyTheCavity()
    {
        foreach (var seg in new[] { new ArmorBreachSegment(-1, 0, 3, 0, 0f), new ArmorBreachSegment(0, 0, 0.5, 0.5, 0f), new ArmorBreachSegment(4, 4, 1, -2, 0.3f) })
        {
            var mesh = ArmorBreachMesh.Build(seg)!;
            Assert.That(mesh.Indices.Length % 3, Is.EqualTo(0));
            Assert.That(mesh.Indices.All(i => i >= 0 && i < mesh.VertexCount), Is.True);
            double triangles = 0;
            for (int t = 0; t < mesh.Indices.Length; t += 3)
            {
                double a = TriangleArea(mesh.Positions, mesh.Indices[t], mesh.Indices[t + 1], mesh.Indices[t + 2]);
                Assert.That(a, Is.GreaterThan(0), "every triangle is counter-clockwise (none flipped or degenerate)");
                triangles += a;
            }
            // The cavity is the polygon of the rim line closed along the hull edge.
            double shoelace = 0;
            var r = mesh.RimLine;
            int n = r.Length / 2;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                shoelace += r[2 * i] * r[2 * j + 1] - r[2 * j] * r[2 * i + 1];
            }
            Assert.That(triangles, Is.EqualTo(Math.Abs(shoelace) / 2).Within(1e-9));
        }
    }

    [Test]
    public void Build_Chipped_IsShallowerAndFainterThanABreach()
    {
        var breach = ArmorBreachMesh.Build(new ArmorBreachSegment(0, 0, 4, 0, 0f))!;
        var chipped = ArmorBreachMesh.Build(new ArmorBreachSegment(0, 0, 4, 0, 0.5f))!;
        Assert.That(chipped.Breached, Is.False);
        Assert.That(chipped.DepthM, Is.LessThan(breach.DepthM));
        Assert.That(Enumerable.Range(0, chipped.VertexCount).Max(i => chipped.Positions[2 * i + 1]), Is.LessThanOrEqualTo(chipped.DepthM + 1e-12));
        Assert.That(chipped.Opacity, Is.LessThan(breach.Opacity));
        var scuffed = ArmorBreachMesh.Build(new ArmorBreachSegment(0, 0, 4, 0, 0.2f))!;
        var barely = ArmorBreachMesh.Build(new ArmorBreachSegment(0, 0, 4, 0, 0.9f))!;
        Assert.That(scuffed.DepthM, Is.GreaterThan(barely.DepthM));
        Assert.That(scuffed.Opacity, Is.GreaterThan(barely.Opacity), "more damage, more scorching");
    }

    [Test]
    public void Colours_AreDarkCavity_WithAWarmRim()
    {
        Assert.That(ArmorBreachShading.Cavity, Is.EqualTo(((byte)8, (byte)10, (byte)14)));
        var edge = ArmorBreachShading.Colour(true, 0);
        var rim = ArmorBreachShading.Colour(true, 1);
        Assert.That(edge, Is.EqualTo(ArmorBreachShading.Cavity));
        Assert.That(rim.r, Is.GreaterThan(rim.b), "the rim is warm");
        Assert.That(rim.r, Is.LessThan(60), "and still dark");
    }

    // ---- hull trim round the damage ----

    [Test]
    public void TrimRuns_WithoutDamage_IsTheWholeOutline()
    {
        var runs = ArmorBreachMesh.TrimRuns(Box, null);
        Assert.That(runs, Has.Count.EqualTo(1));
        Assert.That(runs[0].Brightness, Is.EqualTo(1));
        Assert.That(Length(runs[0].Points), Is.EqualTo(28).Within(1e-9), "the 10 x 4 hull's whole perimeter, closed");
        Assert.That((runs[0].Points[0], runs[0].Points[1]), Is.EqualTo((runs[0].Points[^2], runs[0].Points[^1])));
    }

    [Test]
    public void TrimRuns_OpensTheOutlineAtABreach_AndKeepsTheRestIntact()
    {
        var runs = ArmorBreachMesh.TrimRuns(Box, new[] { new ArmorBreachSegment(-1, -2, 1, -2, 0f) });
        Assert.That(runs, Has.Count.EqualTo(1), "one open run round the rest of the hull");
        var run = runs[0];
        Assert.That(run.Brightness, Is.EqualTo(1));
        Assert.That(Length(run.Points), Is.EqualTo(28 - 2).Within(1e-9), "the breached 2 m is omitted, nothing else");
        Assert.That((run.Points[0], run.Points[1]), Is.EqualTo((1.0, -2.0)), "the run starts where the hole ends");
        Assert.That((run.Points[^2], run.Points[^1]), Is.EqualTo((-1.0, -2.0)), "and stops where it begins");
        // No run passes through the hole.
        for (int i = 0; i + 3 < run.Points.Length; i += 2)
        {
            double mx = (run.Points[i] + run.Points[i + 2]) / 2, my = (run.Points[i + 1] + run.Points[i + 3]) / 2;
            Assert.That(my == -2 && mx > -1 && mx < 1, Is.False, "no trim over the breach");
        }
    }

    [Test]
    public void TrimRuns_ABreachAtACorner_SplitsAtTheVertex()
    {
        // The whole of the aft edge (armor.3) and the first metre of the starboard edge.
        var runs = ArmorBreachMesh.TrimRuns(Box, new[]
        {
            new ArmorBreachSegment(-5, 2, -5, -2, 0f),
            new ArmorBreachSegment(-5, -2, -4, -2, 0f),
        });
        Assert.That(runs, Has.Count.EqualTo(1));
        Assert.That(Length(runs[0].Points), Is.EqualTo(28 - 4 - 1).Within(1e-9));
    }

    [Test]
    public void TrimRuns_ChippedPlatesDimTheirStretch_BreachesRemoveIt()
    {
        var runs = ArmorBreachMesh.TrimRuns(Box, new[]
        {
            new ArmorBreachSegment(5, -2, 5, 2, 0.5f),     // chipped fore edge
            new ArmorBreachSegment(5, 2, -5, 2, 0f),       // breached port edge
        });
        var dim = runs.Single(r => r.Brightness < 1);
        Assert.That(dim.Brightness, Is.EqualTo(ArmorBreachMesh.TrimBrightness(0.5f)).Within(1e-12));
        Assert.That(dim.Brightness, Is.InRange(ArmorBreachMesh.ChippedTrimMin, ArmorBreachMesh.ChippedTrimMax));
        Assert.That(Length(dim.Points), Is.EqualTo(4).Within(1e-9));
        Assert.That(runs.Where(r => r.Brightness == 1).Sum(r => Length(r.Points)), Is.EqualTo(28 - 4 - 10).Within(1e-9));
        Assert.That(runs.Sum(r => Length(r.Points)), Is.EqualTo(28 - 10).Within(1e-9));
    }

    [Test]
    public void TrimRuns_MoreChippedMeansDimmer()
    {
        Assert.That(ArmorBreachMesh.TrimBrightness(0f), Is.EqualTo(0));
        Assert.That(ArmorBreachMesh.TrimBrightness(1f), Is.EqualTo(1));
        Assert.That(ArmorBreachMesh.TrimBrightness(0.2f), Is.LessThan(ArmorBreachMesh.TrimBrightness(0.8f)));
        Assert.That(ArmorBreachMesh.TrimBrightness(0.01f), Is.GreaterThan(0));
    }

    [Test]
    public void TrimRuns_IgnoresASegmentOffTheOutline()
    {
        var runs = ArmorBreachMesh.TrimRuns(Box, new[] { new ArmorBreachSegment(-1, 0, 1, 0, 0f) });
        Assert.That(runs, Has.Count.EqualTo(1));
        Assert.That(Length(runs[0].Points), Is.EqualTo(28).Within(1e-9));
    }

    [Test]
    public void TrimRuns_FollowTheBreachesOfARealOutline_Slanted_Pieces_Included()
    {
        var outline = new Polygon2(new[] { new Vec2(-4, -1), new Vec2(2, -2), new Vec2(5, 0), new Vec2(2, 2), new Vec2(-4, 1) });
        var flat = outline.Vertices.SelectMany(v => new[] { v.X, v.Y }).ToArray();
        var plates = ShipArmorBreaches.Plates(outline, NoDoors);
        var breaches = ShipArmorBreaches.Of(outline, NoDoors, plates.Where(p => p.Id.StartsWith("armor.2.")).ToDictionary(p => p.Id, _ => 0f))!;
        Assert.That(breaches, Is.Not.Empty);
        double perimeter = 0, hole = breaches.Sum(b => Math.Sqrt(Math.Pow(b.X1 - b.X0, 2) + Math.Pow(b.Y1 - b.Y0, 2)));
        for (int i = 0; i < flat.Length / 2; i++)
        {
            int j = (i + 1) % (flat.Length / 2);
            perimeter += Math.Sqrt(Math.Pow(flat[2 * j] - flat[2 * i], 2) + Math.Pow(flat[2 * j + 1] - flat[2 * i + 1], 2));
        }
        var runs = ArmorBreachMesh.TrimRuns(flat, breaches);
        Assert.That(runs.Sum(r => Length(r.Points)), Is.EqualTo(perimeter - hole).Within(1e-9));
    }

    [Test]
    public void ToScreenPolyline_TransformsWithoutClosing()
    {
        var pts = TrueScaleOutline.ToScreenPolyline(new double[] { 0, 0, 10, 0, 10, 5 }, 0, 2, 100, 100);
        Assert.That(pts, Has.Length.EqualTo(3));
        Assert.That((double)pts[2].X, Is.EqualTo(120.0).Within(1e-9), "+X is right");
        Assert.That((double)pts[2].Y, Is.EqualTo(90.0).Within(1e-9), "+Y (port) is up the screen");
        Assert.That(TrueScaleOutline.ToScreen(new double[] { 0, 0, 10, 0, 10, 5 }, 0, 2, 100, 100), Has.Length.EqualTo(4), "the outline version closes");
    }

    // ---- destroyed external parts ----

    static ExternalPartShape Part(string slot, ExternalPartKind kind = ExternalPartKind.Sensor)
        => new(kind, true, new double[] { 0, 0, 1, 0, 1, 1 }, SlotId: slot);

    [Test]
    public void Without_KeepsTheSharedArray_WhenNothingIsDestroyed()
    {
        var parts = new[] { Part("a"), Part("b"), Part("a") };
        Assert.That(ReferenceEquals(ShipExternalParts.Without(parts, null), parts), Is.True);
        Assert.That(ReferenceEquals(ShipExternalParts.Without(parts, new HashSet<string>()), parts), Is.True);
        Assert.That(ReferenceEquals(ShipExternalParts.Without(parts, new HashSet<string> { "zzz" }), parts), Is.True, "a slot with no external parts changes nothing");
    }

    [Test]
    public void Without_DropsEveryPartOfADestroyedSlot_AndKeepsTheSameInstances()
    {
        var a1 = Part("a"); var b = Part("b", ExternalPartKind.Engine); var a2 = Part("a");
        var parts = new[] { a1, b, a2 };
        var left = ShipExternalParts.Without(parts, new HashSet<string> { "a" });
        Assert.That(left, Has.Length.EqualTo(1));
        Assert.That(ReferenceEquals(left[0], b), Is.True);
        Assert.That(parts, Has.Length.EqualTo(3), "the shared array is untouched");
    }
}
