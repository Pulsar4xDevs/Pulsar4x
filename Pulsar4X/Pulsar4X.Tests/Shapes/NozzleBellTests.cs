using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Tests.Shapes;

/// <summary>
/// The engine nozzle bell: the basemod thrusters use it and still validate, its outline is a simple polygon that narrows from
/// the lip to a throat, it lands on the ship with its lip at the component's aft end, and the map shades the part round its axis.
/// </summary>
[TestFixture]
public class NozzleBellTests
{
    static readonly string[] BellEngines = { "conventional-engine", "missile-liquid-engine", "missile-srb", "plasma-engine", "scntr-engine" };

    static double SignedArea2(double[] p)
    {
        double a = 0;
        int n = p.Length / 2;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            a += p[2 * i] * p[2 * j + 1] - p[2 * j] * p[2 * i + 1];
        }
        return a;
    }

    static double Cross(double ax, double ay, double bx, double by, double cx, double cy) => (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);

    static bool SegmentsCross(double[] p, int i, int j)
    {
        int n = p.Length / 2;
        int i2 = (i + 1) % n, j2 = (j + 1) % n;
        double d1 = Cross(p[2 * j], p[2 * j + 1], p[2 * j2], p[2 * j2 + 1], p[2 * i], p[2 * i + 1]);
        double d2 = Cross(p[2 * j], p[2 * j + 1], p[2 * j2], p[2 * j2 + 1], p[2 * i2], p[2 * i2 + 1]);
        double d3 = Cross(p[2 * i], p[2 * i + 1], p[2 * i2], p[2 * i2 + 1], p[2 * j], p[2 * j + 1]);
        double d4 = Cross(p[2 * i], p[2 * i + 1], p[2 * i2], p[2 * i2 + 1], p[2 * j2], p[2 * j2 + 1]);
        return d1 * d2 < 0 && d3 * d4 < 0;
    }

    static void AssertSimple(double[] p, string what)
    {
        int n = p.Length / 2;
        for (int i = 0; i < n; i++)
            for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1)
                    continue;
                Assert.That(SegmentsCross(p, i, j), Is.False, $"{what}: edges {i} and {j} cross");
            }
    }

    static double[] Flat((double Along, double Across)[] points) => points.SelectMany(q => new[] { q.Along, q.Across }).ToArray();

    [Test]
    public void ThrusterTemplates_UseTheBell_AndValidate()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        var withBell = store.ComponentTemplates.Values.Where(t => t.Shape?.Zones.Any(z => z.Op == ZoneOp.Bell) == true)
            .Select(t => t.UniqueID).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Assert.That(withBell, Is.EqualTo(BellEngines));
        foreach (var id in BellEngines)
        {
            var shape = store.ComponentTemplates[id].Shape!;
            Assert.That(ComponentShapes.Validate(shape), Is.Empty, id);
            Assert.That(shape.Placement.Exposure, Is.EqualTo(ShapeExposure.External), id);
            Assert.That(shape.Placement.Faces, Is.EqualTo(ShapeFaces.Aft), id);
            var bell = shape.Zones.Single(z => z.Op == ZoneOp.Bell);
            // The lip is the bell's aft edge, so it must sit on the envelope's aft end, the face the engine fires out of.
            Assert.That(bell.Side, Is.EqualTo(ShapeSide.Aft), id);
            Assert.That(bell.X, Is.EqualTo(0), id);
            Assert.That(bell.ArmorLineX, Is.Not.Null.And.InRange(bell.X, bell.X + bell.W), id);
        }
    }

    [Test]
    public void Outline_IsASimpleMirroredPolygonInsideTheBox()
    {
        var outline = BellProfile.Outline();
        int perSide = outline.Length / 2;
        Assert.That(perSide, Is.InRange(10, 16));
        foreach (var (along, across) in outline)
        {
            Assert.That(along, Is.InRange(0.0, 1.0));
            Assert.That(across, Is.InRange(0.0, 1.0));
        }
        for (int i = 0; i < perSide; i++)
        {
            var (a, lo) = outline[i];
            var (b, hi) = outline[outline.Length - 1 - i];
            Assert.That(b, Is.EqualTo(a));
            Assert.That(lo + hi, Is.EqualTo(1).Within(1e-12), $"station {i} is not mirrored");
        }
        var flat = Flat(outline);
        Assert.That(SignedArea2(flat), Is.GreaterThan(0), "counter-clockwise");
        AssertSimple(flat, "bell");
        // Not a box: the throat pinches it well in.
        Assert.That(SignedArea2(flat) / 2, Is.LessThan(0.8));
    }

    [Test]
    public void Bell_WidensSteadilyFromThroatToLip_AndTheThroatIsTheNarrowest()
    {
        var stations = BellProfile.Stations;
        Assert.That(stations[0].Along, Is.EqualTo(0));
        Assert.That(stations[0].Width, Is.EqualTo(1).Within(1e-12), "the lip fills the box");
        Assert.That(stations[^1].Along, Is.EqualTo(1));
        int throat = Enumerable.Range(0, stations.Count).OrderBy(i => stations[i].Width).First();
        Assert.That(stations[throat].Along, Is.EqualTo(BellProfile.ThroatAt).Within(1e-12));
        Assert.That(stations[throat].Width, Is.EqualTo(BellProfile.ThroatWidth).Within(1e-12));
        for (int i = 0; i < throat; i++)
            Assert.That(stations[i].Width, Is.GreaterThan(stations[i + 1].Width), $"bell station {i}");
        for (int i = throat; i + 1 < stations.Count; i++)
            Assert.That(stations[i + 1].Width, Is.GreaterThan(stations[i].Width), $"inlet station {i}");

        // A curve, not a cone: it widens fastest near the throat and flattens out towards the lip, leaving the throat level.
        Assert.That(BellProfile.BellWidth(0.5), Is.GreaterThan((BellProfile.ThroatWidth + 1) / 2));
        double Slope(double s) => (BellProfile.BellWidth(s + 1e-4) - BellProfile.BellWidth(s - 1e-4)) / 2e-4;
        Assert.That(Slope(0.3), Is.GreaterThan(Slope(0.95)));
        Assert.That(Slope(1e-4), Is.LessThan(0.05));
    }

    [TestCase(0)]
    [TestCase(90)]
    [TestCase(180)]
    [TestCase(270)]
    public void OnTheShip_TheLipIsAtTheComponentsAftEnd(int rotation)
    {
        var rect = rotation is 90 or 270 ? new RectM(3, 1, 4, 8) : new RectM(3, 1, 8, 4);
        var slot = new SlotPlacement { SlotId = "e", ComponentDesignId = "c", RectM = rect, RotationDeg = rotation };
        var zone = new ShapeZone { Id = "nozzle", Side = ShapeSide.Aft, Op = ZoneOp.Bell, X = 0, W = 0.35, H = 0.8 };
        var poly = ShipExternalParts.ZonePolygon(slot, zone);
        Assert.That(poly.Length, Is.EqualTo(BellProfile.Outline().Length * 2));
        Assert.That(SignedArea2(poly), Is.GreaterThan(0), "turning keeps it counter-clockwise");
        AssertSimple(poly, $"bell at {rotation}");
        var bounds = ZonePlacement.ZoneBounds(slot, zone);
        for (int i = 0; i < poly.Length; i += 2)
        {
            Assert.That(poly[i], Is.InRange(bounds.MinX - 1e-9, bounds.MaxX + 1e-9));
            Assert.That(poly[i + 1], Is.InRange(bounds.MinY - 1e-9, bounds.MaxY + 1e-9));
        }
        // The first and last points are the two ends of the lip; they lie on the component's aft side of the zone.
        var aft = ZonePlacement.Turn(slot, -1, 0);
        double Out(int i) => poly[2 * i] * aft.X + poly[2 * i + 1] * aft.Y;
        int n = poly.Length / 2;
        double lip = Out(0);
        Assert.That(Out(n - 1), Is.EqualTo(lip).Within(1e-9));
        for (int i = 1; i < n - 1; i++)
            Assert.That(Out(i), Is.LessThanOrEqualTo(lip + 1e-9));
    }

    [Test]
    public void ClippedAtTheArmour_TheBellTriangulatesWithoutGapsOrOverlap()
    {
        var slot = new SlotPlacement { SlotId = "e", ComponentDesignId = "c", RectM = new RectM(0, 0, 8, 4) };
        var zone = new ShapeZone { Id = "nozzle", Side = ShapeSide.Aft, Op = ZoneOp.Bell, X = 0, W = 0.35, H = 0.8 };
        var poly = ShipExternalParts.ZonePolygon(slot, zone);
        // Cut past the throat so the piece outside still has the pinch in it: a concave polygon.
        double throatX = -4 + 8 * 0.35 * BellProfile.ThroatAt;
        var outside = ShipExternalParts.ClipOutside(poly, LayoutFace.Aft, throatX + 0.2);
        Assert.That(outside, Is.Not.Null);
        AssertSimple(outside!, "clipped bell");
        var triangles = Polygon.Triangulate(outside!);
        Assert.That(triangles.Length, Is.EqualTo((outside!.Length / 2 - 2) * 3), "ear clipping got every vertex");
        double sum = 0;
        for (int t = 0; t < triangles.Length; t += 3)
        {
            int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
            double area = Cross(outside[2 * a], outside[2 * a + 1], outside[2 * b], outside[2 * b + 1], outside[2 * c], outside[2 * c + 1]);
            Assert.That(area, Is.GreaterThan(0), "every triangle keeps the polygon's winding");
            sum += area;
        }
        Assert.That(sum, Is.EqualTo(SignedArea2(outside)).Within(1e-9));
    }

    static double Luma((float r, float g, float b) c) => 0.3 * c.r + 0.59 * c.g + 0.11 * c.b;

    [TestCase(-1.0, 0.0)]
    [TestCase(0.0, -1.0)]
    public void EnginePart_IsLitAcrossItsAxis_WithAWarmLip(double aftX, double aftY)
    {
        // A bell on a slot turned so its aft end points along (aftX, aftY).
        int rotation = aftX < 0 ? 0 : 90;
        var rect = rotation == 0 ? new RectM(0, 0, 8, 4) : new RectM(0, 0, 4, 8);
        var slot = new SlotPlacement { SlotId = "e", ComponentDesignId = "c", RectM = rect, RotationDeg = rotation };
        var turned = ZonePlacement.Turn(slot, -1, 0);
        Assert.That((turned.X, turned.Y), Is.EqualTo((aftX, aftY)));
        var zone = new ShapeZone { Id = "nozzle", Side = ShapeSide.Aft, Op = ZoneOp.Bell, X = 0, W = 0.35, H = 0.8 };
        var part = new ExternalPartShape(ExternalPartKind.Engine, false, ShipExternalParts.ZonePolygon(slot, zone), aftX, aftY);
        var mesh = PartMesh.Build(part);

        double area = 0;
        var p = mesh.Positions;
        for (int t = 0; t < mesh.Indices.Length; t += 3)
        {
            int a = mesh.Indices[t], b = mesh.Indices[t + 1], c = mesh.Indices[t + 2];
            area += Math.Abs(Cross(p[2 * a], p[2 * a + 1], p[2 * b], p[2 * b + 1], p[2 * c], p[2 * c + 1])) / 2;
        }
        Assert.That(area, Is.EqualTo(SignedArea2(part.PolygonM) / 2).Within(1e-6), "the strips cover the bell exactly");

        // At each station along the axis, the vertices across it: the key-lit one is brighter than both edges.
        double Along(int i) => -(p[2 * i] * aftX + p[2 * i + 1] * aftY);
        // Across the axis towards the component's port side (its fore direction turned a quarter left).
        double Across(int i) => p[2 * i] * aftY - p[2 * i + 1] * aftX;
        var stations = Enumerable.Range(0, mesh.VertexCount).GroupBy(i => Math.Round(Along(i), 6)).ToList();
        Assert.That(stations.Count, Is.GreaterThanOrEqualTo(10));
        foreach (var station in stations)
        {
            var across = station.OrderBy(Across).ToList();
            var colours = across.Select(i => ExternalPartShading.Colour(ExternalPartKind.Engine, mesh.Shade[i], 0)).ToList();
            double brightest = colours.Max(Luma);
            Assert.That(brightest, Is.GreaterThan(Luma(colours[0]) * 1.5), $"station {station.Key}: starboard edge");
            Assert.That(brightest, Is.GreaterThan(Luma(colours[^1]) * 1.5), $"station {station.Key}: port edge");
            // The key light is a little to port of the centre (across > 0 is port).
            int lit = across[colours.FindIndex(c => Luma(c) == brightest)];
            Assert.That(Across(lit), Is.GreaterThanOrEqualTo(Across(across[0]) + (Across(across[^1]) - Across(across[0])) / 2 - 1e-9));
        }

        // The lip end is warm: there the rim is in full, one station in it has faded.
        double lipEnd = stations.Max(s => -s.Key);
        Assert.That(Enumerable.Range(0, mesh.VertexCount).Where(i => Math.Abs(-Along(i) - lipEnd) < 1e-6).All(i => mesh.Lip[i] == 1), Is.True);
        var plain = ExternalPartShading.Colour(ExternalPartKind.Engine, 0.6, 0);
        var rim = ExternalPartShading.Colour(ExternalPartKind.Engine, 0.6, 1);
        Assert.That(Luma(rim), Is.GreaterThan(Luma(plain)));
        Assert.That(rim.r - rim.b, Is.GreaterThan(plain.r - plain.b), "warmer");
    }

    [Test]
    public void OtherParts_AreShadedMoreSubtlyThanEngines_AndHaveNoRim()
    {
        double Spread(ExternalPartKind kind) => Luma(ExternalPartShading.Colour(kind, 1, 0)) / Luma(ExternalPartShading.Colour(kind, HullShading.Ambient, 0));
        Assert.That(Spread(ExternalPartKind.Weapon), Is.GreaterThan(1.05));
        Assert.That(Spread(ExternalPartKind.Weapon), Is.LessThan(Spread(ExternalPartKind.Engine)));
        Assert.That(ExternalPartShading.Colour(ExternalPartKind.Sensor, 0.7, 1), Is.EqualTo(ExternalPartShading.Colour(ExternalPartKind.Sensor, 0.7, 0)));
    }
}
