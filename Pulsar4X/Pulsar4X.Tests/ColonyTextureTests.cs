using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests;

/// <summary>A colony's textures: the atlas painted in code (<see cref="ColonyTextureAtlas"/>), and how a building's faces are laid out in it (<see cref="ColonyPatchSkin"/>).</summary>
[TestFixture]
public class ColonyTextureTests
{
    static readonly byte[] Atlas = ColonyTextureAtlas.Paint();
    static readonly ColonyTile[] Tiles = Enum.GetValues<ColonyTile>();

    static ColonyZoneView Zone(string id, string op, double length, double width, string? contents = null)
        => new(id, op, -length / 2, -width / 2, length / 2, width / 2, 0, contents, "", 1);

    /// <summary>One facility of one zone a lot, <paramref name="count"/> of it side by side.</summary>
    static ColonyGroundPatch Patch(ColonyZoneView zone, double height, int count = 1, string kind = "factory", string design = "design")
    {
        double l = zone.MaxX - zone.MinX + 10, w = zone.MaxY - zone.MinY + 10;
        var cells = Enumerable.Range(0, count).Select(i => new ColonyCellView((i - (count - 1) / 2.0) * l, 0, 1)).ToList();
        var lot = new ColonyLotView(design, "Lot", "lot", kind, count, count, l, w, height, 1e5, -count * l / 2, -w / 2, count * l, w, cells, new List<ColonyZoneView> { zone });
        return ColonyGroundPatchBuilder.Build(new ColonyLayoutView(count * l, w, new List<ColonyLotView> { lot }));
    }

    /// <summary>One of everything, small and very big, long and square.</summary>
    static IEnumerable<(string Name, ColonyGroundPatch Patch)> Everything()
    {
        foreach (var (id, op, contents) in new[]
        {
            ("hall", "rect", null), ("office", "rect", null), ("tank", "disc", "fuel"), ("tank", "rect", "fuel"), ("dome", "disc", null), ("containment-dome", "disc", null),
            ("greenhouse", "rect", null), ("basin-a", "disc", null), ("chimney", "disc", null), ("cooling-tower", "bell", null), ("gantry", "rect", null), ("tower-crane", "disc", null),
            ("solar-array", "rect", null), ("radiator", "rect", null), ("field-nw", "rect", null), ("spoil-heap", "disc", null), ("harvest-strip", "rect", null), ("yard", "rect", null),
            ("landing-pad", "disc", null), ("rig-platform", "disc", (string?)null),
        })
            foreach (var (l, w, h) in new[] { (4.0, 3.0, 2.0), (31.0, 6.0, 4.0), (60.0, 60.0, 18.0), (370.0, 90.0, 60.0), (40.0, 250.0, 0.3) })
                yield return ($"{id} {op} {l} x {w} x {h}", Patch(Zone(id, op, l, w, contents), h, kind: id == "landing-pad" ? "spaceport" : "factory"));
    }

    [Test]
    public void TheAtlas_IsTheSameEveryTime()
        => Assert.That(ColonyTextureAtlas.Paint().AsSpan().SequenceEqual(Atlas), Is.True);

    [Test]
    public void Tiles_AreInsideTheAtlas_AndDoNotOverlap_NorDoTheSmallerCopies()
    {
        foreach (var tile in Tiles)
        {
            var a = ColonyTextureAtlas.Tile(tile);
            Assert.That(a.Inner.X > 0 && a.Inner.Y > 0 && a.X + a.Width <= ColonyTextureAtlas.Size && a.Y + a.Height <= ColonyTextureAtlas.Height, Is.True, tile.ToString());
            foreach (var other in Tiles.Where(o => o > tile))
            {
                var b = ColonyTextureAtlas.Tile(other);
                Assert.That(a.X >= b.X + b.Width || b.X >= a.X + a.Width || a.Y >= b.Y + b.Height || b.Y >= a.Y + a.Height, Is.True, $"{tile} and {other}");
            }
        }
        Assert.That(ColonyAtlasTile.Gutter >> (ColonyTextureAtlas.Levels - 1), Is.EqualTo(1), "a texel of gutter at the smallest level");
        int below = 0;
        for (int level = 1; level < ColonyTextureAtlas.Levels; level++)
        {
            var (x, y) = ColonyTextureAtlas.Corner(level);
            Assert.That(x, Is.EqualTo(ColonyTextureAtlas.Size));
            Assert.That(y, Is.EqualTo(below), "under the last");
            below = y + (ColonyTextureAtlas.Height >> level);
        }
        Assert.That(below, Is.LessThanOrEqualTo(ColonyTextureAtlas.Height));
    }

    /// <summary>A surface leaves a building as light as its plain colour, and is solid; what is laid over one is clear somewhere, or a solid trim.</summary>
    [Test]
    public void Surfaces_AreSolid_AndKeepTheColourCoding()
    {
        Assert.Multiple(() =>
        {
            foreach (var tile in Tiles.Where(t => !ColonyTextureAtlas.IsOverlay(t) && t != ColonyTile.Pit))
            {
                var t = ColonyTextureAtlas.Tile(tile);
                double r = 0, g = 0, b = 0;
                int n = 0, clear = 0;
                for (int y = t.Y + ColonyAtlasTile.Gutter; y < t.Y + t.Height - ColonyAtlasTile.Gutter; y++)
                    for (int x = t.X + ColonyAtlasTile.Gutter; x < t.X + t.Width - ColonyAtlasTile.Gutter; x++, n++)
                    {
                        int at = 4 * (y * ColonyTextureAtlas.Width + x);
                        (r, g, b) = (r + Atlas[at] / 255.0, g + Atlas[at + 1] / 255.0, b + Atlas[at + 2] / 255.0);
                        clear += Atlas[at + 3] == 255 ? 0 : 1;
                    }
                double light = (r + g + b) / 3 / n * t.Gain;
                TestContext.Out.WriteLine($"{tile}: {light:0.00} as light ({r / n * t.Gain:0.00}, {g / n * t.Gain:0.00}, {b / n * t.Gain:0.00})");
                Assert.That(clear, Is.Zero, $"{tile} is solid");
                Assert.That(light, Is.EqualTo(1).Within(0.1), tile.ToString());
            }
        });
    }

    [Test]
    public void EveryPiece_IsInsideItsTile_AtEveryLevel_AndHasAnArea()
    {
        foreach (var (name, patch) in Everything())
            foreach (var piece in patch.Skin.Pieces)
            {
                var tile = ColonyTextureAtlas.Tile(piece.Tile);
                Vector2 low = tile.Uv(0, 0), high = tile.Uv(1, 1);
                foreach (var c in new[] { piece.A, piece.B, piece.C })
                    if (!(c.Uv.X >= low.X && c.Uv.Y >= low.Y && c.Uv.X <= high.X && c.Uv.Y <= high.Y))
                        Assert.Fail($"{name}: {piece.Tile} at {c.Uv}");
                if (!(Vector3.Cross(piece.B.At - piece.A.At, piece.C.At - piece.A.At).Length() > 1e-4f))
                    Assert.Fail($"{name}: a sliver of {piece.Tile}");
                if (!float.IsFinite(piece.Detail) || piece.Tone.X <= 0 || piece.Tone.Y <= 0 || piece.Tone.Z <= 0)
                    Assert.Fail($"{name}: {piece.Tile} detail {piece.Detail}, tone {piece.Tone}");
            }
        for (int level = 0; level < ColonyTextureAtlas.Levels; level++)
        {
            var (x, y) = ColonyTextureAtlas.Corner(level);
            Vector2 a = ColonyTextureAtlas.At(Vector2.Zero, level), b = ColonyTextureAtlas.At(Vector2.One, level);
            Assert.That(a.X * ColonyTextureAtlas.Width, Is.EqualTo(x).Within(0.01));
            Assert.That(a.Y * ColonyTextureAtlas.Height, Is.EqualTo(y).Within(0.01));
            Assert.That(b.X, Is.LessThanOrEqualTo(1));
            Assert.That(b.Y, Is.LessThanOrEqualTo(1));
        }
    }

    /// <summary>The surface pieces of a triangle cover it once; what is laid over it stays on it.</summary>
    [Test]
    public void Surfaces_CoverTheirFaceOnce()
    {
        foreach (var (name, patch) in Everything())
        {
            var mesh = patch.Mesh;
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                Vector3 P(int k) => new(mesh.Points[3 * mesh.Triangles[3 * t + k]], mesh.Points[3 * mesh.Triangles[3 * t + k] + 1], mesh.Points[3 * mesh.Triangles[3 * t + k] + 2]);
                float whole = Vector3.Cross(P(1) - P(0), P(2) - P(0)).Length(), area = 0;
                foreach (var piece in patch.Skin.On(t))
                    if (piece.FeatureM == 0)
                        area += Vector3.Cross(piece.B.At - piece.A.At, piece.C.At - piece.A.At).Length();
                Assert.That(area, Is.EqualTo(whole).Within(1).Percent, $"{name}, triangle {t}");
            }
        }
    }

    /// <summary>Whatever its size, a building is a few large shapes and not hundreds of small tiles.</summary>
    [Test]
    public void AFacility_TakesAFewPieces_WhateverItsSize()
    {
        Assert.Multiple(() =>
        {
            foreach (var (name, patch) in Everything())
            {
                int solid = Enumerable.Range(0, patch.Mesh.TriangleCount).Where(t => patch.Mesh.Parts[t] > ColonyGroundPatch.ApronPart).Sum(t => patch.Skin.On(t).Length);
                Assert.That(solid, Is.LessThan(420), name);
            }
        });
        var factory = Patch(Zone("assembly-hall", "rect", 60, 40), 18);
        TestContext.Out.WriteLine($"a 60 by 40 m hall: {factory.Skin.Pieces.Length} pieces, {factory.Mesh.TriangleCount} triangles");
        Assert.That(factory.Skin.Pieces.Count(p => p.Tile == ColonyTile.Roof), Is.LessThan(30));
    }

    /// <summary>A hall's roof has its parapet along all four edges, and its walls their cornice at the top and plinth at the foot.</summary>
    [TestCase(60, 40)]
    [TestCase(40, 130)]
    public void AHall_IsTrimmedAtItsOwnEdges(double length, double width)
    {
        var patch = Patch(Zone("assembly-hall", "rect", length, width), 18);
        float top = (float)patch.TopM, foot = (float)ColonyGroundPatchBuilder.ApronHeightM;
        IEnumerable<Vector3> Corners(ColonyTile tile) => patch.Skin.Pieces.Where(p => p.Tile == tile).SelectMany(p => new[] { p.A.At, p.B.At, p.C.At });
        var rim = Corners(ColonyTile.Parapet).ToList();
        Assert.That(new[] { -rim.Min(p => p.X), rim.Max(p => p.X) }, Is.All.EqualTo(length / 2).Within(1e-3));
        Assert.That(new[] { -rim.Min(p => p.Y), rim.Max(p => p.Y) }, Is.All.EqualTo(width / 2).Within(1e-3));
        foreach (var p in rim)
            Assert.That(Math.Min(length / 2 - Math.Abs(p.X), width / 2 - Math.Abs(p.Y)), Is.LessThan(1.5), "only along the edge");
        Assert.That(Corners(ColonyTile.Cornice).Max(p => p.Z), Is.EqualTo(top).Within(1e-3));
        Assert.That(Corners(ColonyTile.Plinth).Min(p => p.Z), Is.EqualTo(foot).Within(1e-3));
        Assert.That(patch.Skin.Pieces.Count(p => p.Tile is ColonyTile.Hvac or ColonyTile.Fan), Is.GreaterThan(0), "something stands on every roof");
    }

    /// <summary>The same layout gives the same patch to the last number, and identical buildings beside each other are not alike.</summary>
    [Test]
    public void ABuild_IsRepeatable_AndNeighboursDiffer()
    {
        var hall = Zone("assembly-hall", "rect", 90, 50);
        ColonyGroundPatch first = Patch(hall, 15, count: 6), again = Patch(hall, 15, count: 6);
        Assert.That(again.Skin.First, Is.EqualTo(first.Skin.First));
        Assert.That(again.Skin.Pieces, Is.EqualTo(first.Skin.Pieces));

        // Each hall's ten triangles, by the texture on them.
        int from = Enumerable.Range(0, first.Mesh.TriangleCount).First(t => first.Mesh.Parts[t] > ColonyGroundPatch.ApronPart);
        string Look(ColonyGroundPatch patch, int n) => string.Join("|", Enumerable.Range(from + 10 * n, 10).SelectMany(t => patch.Skin.On(t).ToArray())
            .Select(p => $"{p.Tile} {p.A.Uv.X:0.000} {p.A.Uv.Y:0.000} {p.Tone.X:0.000}"));
        var looks = Enumerable.Range(0, 6).Select(i => Look(first, i)).ToList();
        Assert.That(looks.Distinct().Count(), Is.EqualTo(6));

        // A building already there keeps its look when another is built beside it.
        Assert.That(Look(Patch(hall, 15, count: 1), 0), Is.EqualTo(looks[0]));
    }

    /// <summary>The fuel inside its tank is left out; what stands above it, or partly outside, is not.</summary>
    [TestCase(8, 0, 9, false)]
    [TestCase(8, 0, 7, true)]
    [TestCase(14, 0, 9, true, Description = "sticks out")]
    [TestCase(8, 3, 9, true, Description = "seen under a raised one")]
    public void AZoneInsideAnother_IsLeftOut(double length, double tankFoot, double tankHeight, bool shown)
    {
        var zones = new List<ColonyZoneView> { Zone("tank", "disc", 12, 12), Zone("contents", "disc", length, 8, "fuel") };
        var cells = new List<ColonyCellView> { new(0, 0, 1) };
        var lot = new ColonyLotView("t", "Tank", "tank", "fuel", 1, 1, 20, 20, 9, 1, -10, -10, 20, 20, cells, zones);
        var side = new ColonySideView(20, 9, 0, 1, 1, new List<ColonySideLotView>
        {
            new(0, -10, 10, 9, cells, new List<ColonyPieceView> { new(0, -6, tankFoot, 6, tankHeight), new(1, -4, 0, 4, 8) }, new List<ColonyPieceView>()),
        });
        var patch = ColonyGroundPatchBuilder.Build(new ColonyLayoutView(20, 20, new List<ColonyLotView> { lot }, side));
        int cylinders = patch.Mesh.Parts.Count(p => p > ColonyGroundPatch.ApronPart) / (3 * ColonyGroundPatchBuilder.DiscSides - 2);
        Assert.That(cylinders, Is.EqualTo(shown ? 2 : 1));
    }

    /// <summary>A level for each surface: a roof of large bays and a small fan on it are each drawn near a texel a pixel.</summary>
    [Test]
    public void TheLevel_FollowsTheSurfaceAndTheZoom()
    {
        Assert.That(ColonyTextureAtlas.LevelFor(5, 5), Is.EqualTo(0));
        Assert.That(ColonyTextureAtlas.LevelFor(5, 3), Is.EqualTo(2));
        Assert.That(ColonyTextureAtlas.LevelFor(3, 9), Is.EqualTo(0), "right in: the full size");
        Assert.That(ColonyTextureAtlas.LevelFor(9, -1), Is.EqualTo(ColonyTextureAtlas.Levels - 1), "far out: the smallest");

        // Drawn before the atlas is painted, and far out, it is plain and one triangle a face.
        var patch = Patch(Zone("assembly-hall", "rect", 60, 40), 18);
        var frame = new ColonySurfaceFrame(new Orbital.Vector3(0, 0, 1), new Orbital.Vector3(1, 0, 0), new Orbital.Vector3(0, 1, 0), 6.4e6);
        var renderer = new ColonyPatchRenderer();
        int Drawn(double ppm, bool textured)
        {
            renderer.Build(patch, frame, 0, 0, ppm, (0, 0, 1), (180, 120, 90), 1, textured);
            return renderer.Vertices.Length / 3;
        }
        Assert.That(Drawn(4, false), Is.EqualTo(renderer.TriangleCount));
        Assert.That(renderer.Vertices.ToArray().All(v => v.TexCoord.X == ColonyTextureAtlas.WhiteUv.X && v.TexCoord.Y == ColonyTextureAtlas.WhiteUv.Y), Is.True);
        Assert.That(Drawn(0.1, true), Is.EqualTo(renderer.TriangleCount));
        Assert.That(Drawn(20, true), Is.GreaterThan(Drawn(0.6, true)), "trims under a pixel are left out");
        Assert.That(Drawn(0.6, true), Is.GreaterThan(renderer.TriangleCount));
    }
}
