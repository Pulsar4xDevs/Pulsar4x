using System;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests;

/// <summary>Ship textures 1224: the atlas painted in code, and a ship model's texture coordinates in it (<see cref="ShipSkin"/>).</summary>
[TestFixture]
public class ShipTextureTests
{
    static readonly byte[] Atlas = ShipTexturePainter.Paint();
    static readonly ShipTile[] Tiles = Enum.GetValues<ShipTile>();

    /// <summary>A hull 60 m long, a plain tube 8 m across amidships and narrower at both ends, with an engine, a dish and a solar box on it.</summary>
    internal static Mesh3D Ship(double scale = 1)
    {
        var b = new ModelMeshBuilder();
        b.Revolve(new[] { -30 * scale, -20 * scale, 20 * scale, 30 * scale }, new[] { 2 * scale, 4 * scale, 4 * scale, scale }, ShipMapModel.Hull);
        b.Cap(-30 * scale, 2 * scale, ShipMapModel.Hull);
        b.Revolve(new[] { -33 * scale, -30 * scale }, new[] { 1.5 * scale, 0.5 * scale }, (byte)ExternalPartKind.Engine);
        b.Revolve(new[] { 31 * scale, 32 * scale }, new[] { 0.5 * scale, scale }, (byte)ExternalPartKind.Antenna);
        b.Revolve(new[] { -2 * scale, 40 * scale }, new[] { 6 * scale, 6 * scale }, (byte)ExternalPartKind.Solar);
        return b.ToMesh();
    }

    static (double Mean, double Spread) Light(ShipTile tile)
    {
        var t = ShipTextureAtlas.Tile(tile);
        double sum = 0, squares = 0;
        int n = 0;
        for (int y = t.Y + t.Gutter; y < t.Y + t.Size - t.Gutter; y++)
            for (int x = t.X + t.Gutter; x < t.X + t.Size - t.Gutter; x++)
            {
                int at = 4 * (y * ShipTextureAtlas.Size + x);
                double v = (Atlas[at] + Atlas[at + 1] + Atlas[at + 2]) / 765.0;
                sum += v;
                squares += v * v;
                n++;
            }
        return (sum / n, Math.Sqrt(squares / n - sum / n * (sum / n)));
    }

    [Test]
    public void Atlas_IsTheSameEveryTime()
        => Assert.That(ShipTexturePainter.Paint().AsSpan().SequenceEqual(Atlas), Is.True);

    [Test]
    public void Tiles_AreInsideTheAtlas_AndDoNotOverlap()
    {
        foreach (var tile in Tiles)
        {
            var a = ShipTextureAtlas.Tile(tile);
            Assert.That(a.Size, Is.GreaterThan(0), tile.ToString());
            Assert.That(a.X >= 0 && a.Y >= 0 && a.X + a.Size <= ShipTextureAtlas.Size && a.Y + a.Size <= ShipTextureAtlas.Height, Is.True, tile.ToString());
            Assert.That(a.Gutter >> (ShipTextureAtlas.Levels - 1), Is.GreaterThanOrEqualTo(tile is ShipTile.Lattice or ShipTile.Craft ? 0 : 1), $"{tile}: a texel of gutter at the smallest level");
            foreach (var other in Tiles.Where(o => o > tile))
            {
                var b = ShipTextureAtlas.Tile(other);
                Assert.That(a.X >= b.X + b.Size || b.X >= a.X + a.Size || a.Y >= b.Y + b.Size || b.Y >= a.Y + a.Size, Is.True, $"{tile} and {other}");
            }
        }
    }

    [Test]
    public void Tiles_AreDistinct()
    {
        byte[] Sample(ShipTile tile)
        {
            var t = ShipTextureAtlas.Tile(tile);
            return Enumerable.Range(0, 200).SelectMany(i =>
            {
                var uv = t.Uv(i * 37 % 200 / 200f, i / 200f);
                int at = 4 * ((int)(uv.Y * ShipTextureAtlas.Height) * ShipTextureAtlas.Size + (int)(uv.X * ShipTextureAtlas.Size));
                return new[] { Atlas[at], Atlas[at + 1], Atlas[at + 2], Atlas[at + 3] };
            }).ToArray();
        }
        var samples = Tiles.ToDictionary(t => t, Sample);
        foreach (var a in Tiles)
            foreach (var b in Tiles.Where(b => b > a))
                Assert.That(samples[a].Zip(samples[b], (p, q) => Math.Abs(p - q)).Average(), Is.GreaterThan(1), $"{a} and {b}");
    }

    [Test]
    public void WhiteTile_IsWhite_ToItsEdge()
    {
        var t = ShipTextureAtlas.Tile(ShipTile.White);
        for (int y = t.Y; y < t.Y + t.Size; y++)
            for (int k = 4 * (y * ShipTextureAtlas.Size + t.X); k < 4 * (y * ShipTextureAtlas.Size + t.X + t.Size); k++)
                Assert.That(Atlas[k], Is.EqualTo(255));
    }

    [Test]
    public void Surfaces_AreOpaque_DecalsClearAtTheEdge()
    {
        foreach (var tile in Tiles)
        {
            var t = ShipTextureAtlas.Tile(tile);
            int strongest = 0;
            for (int y = t.Y; y < t.Y + t.Size; y++)
                for (int x = t.X; x < t.X + t.Size; x++)
                {
                    int alpha = Atlas[4 * (y * ShipTextureAtlas.Size + x) + 3];
                    strongest = Math.Max(strongest, alpha);
                    bool rim = x < t.X + t.Gutter || y < t.Y + t.Gutter || x >= t.X + t.Size - t.Gutter || y >= t.Y + t.Size - t.Gutter;
                    if (!ShipTextureAtlas.IsDecal(tile) && alpha != 255 || ShipTextureAtlas.IsDecal(tile) && rim && alpha != 0)
                        Assert.Fail($"{tile}: alpha {alpha} at {x - t.X}, {y - t.Y}");
                }
            Assert.That(strongest, Is.GreaterThan(150), tile.ToString());
        }
    }

    [Test]
    public void Surfaces_KeepAShipAsLightAsItWas()
    {
        Assert.Multiple(() =>
        {
            foreach (var tile in Tiles.Where(t => !ShipTextureAtlas.IsDecal(t)))
            {
                var (mean, spread) = Light(tile);
                TestContext.Out.WriteLine($"{tile}: mean {mean:0.000}, spread {spread:0.000}, lifted {mean * ShipTextureAtlas.Tile(tile).Gain:0.00}");
                Assert.That(mean * ShipTextureAtlas.Tile(tile).Gain, Is.EqualTo(1).Within(0.1), tile.ToString());
            }
        });
    }

    /// <summary>
    /// A bay door's leaf, whatever its size and whether shut or swung open: its rim is at the edge of the door tile, so the striped
    /// frame runs all round it, and nothing inside it comes near the tile's far side, where the frame comes round again.
    /// </summary>
    [TestCase(3, 1.2, 1.2, false)]
    [TestCase(6, 5, 5, false)]
    [TestCase(30, 4, 4, false)]
    [TestCase(3, 6, 6, false)]
    [TestCase(3, 2.2, 2.6, false, Description = "on a tapering hull")]
    [TestCase(6, 5, 5, true)]
    public void DoorLeaf_IsFramedByItsOwnEdges(double length, double aftHeight, double foreHeight, bool open)
    {
        var b = new ModelMeshBuilder();
        b.Revolve(new[] { -30.0, 30 }, new[] { 4.0, 4 }, ShipMapModel.Hull);
        var hull = b.ToMesh();
        float x0 = 2, x1 = 2 + (float)length, h0 = (float)aftHeight, h1 = (float)foreHeight;
        Vector3 P(float x, float up) => open ? new(x, 4 + up, 0) : new(x, 3.9f, up);
        var corners = new[] { P(x0, 0), P(x1, 0), P(x1, h1), P(x0, 0), P(x1, h1), P(x0, h0) };
        var n = open ? Vector3.UnitZ : Vector3.UnitY;
        int first = hull.Points.Length / 3;
        var mesh = new Mesh3D(
            hull.Points.Concat(corners.SelectMany(c => new[] { c.X, c.Y, c.Z })).ToArray(),
            hull.Triangles.Concat(Enumerable.Range(first, 6)).ToArray(),
            hull.Normals.Concat(new[] { n.X, n.Y, n.Z, n.X, n.Y, n.Z }).ToArray(),
            hull.Parts.Concat(Enumerable.Repeat(open ? ShipMapModel.DoorOpen : ShipMapModel.DoorClosed, 2)).ToArray());
        var skin = ShipSkin.For(mesh);
        var tile = ShipTextureAtlas.Tile(ShipTile.Door);
        Vector2 low = tile.Uv(0, 0), high = tile.Uv(1, 1);
        int seen = 0;
        for (int t = hull.TriangleCount; t < mesh.TriangleCount; t++)
            foreach (var piece in skin.Bare.On(t))
            {
                Assert.That(piece.Tile, Is.EqualTo(ShipTile.Door));
                foreach (var c in new[] { piece.A, piece.B, piece.C })
                {
                    var metres = (c.Uv - low) / (high - low) * tile.Metres;
                    float up = open ? c.At.Y - 4 : c.At.Z, h = h0 + (h1 - h0) * (c.At.X - x0) / (x1 - x0);
                    Assert.That(metres.X < 0.01f, Is.EqualTo(MathF.Min(c.At.X - x0, x1 - c.At.X) < 0.001f), $"along, {c.At}");
                    Assert.That(metres.Y < 0.01f, Is.EqualTo(MathF.Min(up, h - up) < 0.001f), $"across, {c.At}");
                    Assert.That(MathF.Max(metres.X, metres.Y), Is.LessThan(tile.Metres - 0.42f), "short of the far frame");
                    seen++;
                }
            }
        Assert.That(seen, Is.GreaterThan(11), "cut into quarters");
    }

    [Test]
    public void Levels_HalveInSize_AndAverageOut()
    {
        var atlas = new ShipTextureAtlas();
        for (int level = 0; level < ShipTextureAtlas.Levels; level++)
            Assert.That(atlas.Pixels(level), Has.Length.EqualTo(4 * (ShipTextureAtlas.Size >> level) * (ShipTextureAtlas.Height >> level)));
        int last = ShipTextureAtlas.Levels - 1, size = ShipTextureAtlas.Size >> last;
        var (u, v) = ((int)(ShipTextureAtlas.WhiteUv.X * size), (int)(ShipTextureAtlas.WhiteUv.Y * (ShipTextureAtlas.Height >> last)));
        for (int y = v - 1; y <= v + 1; y++)
            for (int x = u - 1; x <= u + 1; x++)
                Assert.That(atlas.Pixels(last).AsSpan(4 * (y * size + x), 4).ToArray(), Is.All.EqualTo(255), "white with room for filtering at the smallest level");
        Assert.That(ShipTextureAtlas.LevelFor(ShipTextureAtlas.TexelsPerMetre), Is.EqualTo(0));
        Assert.That(ShipTextureAtlas.LevelFor(0.5), Is.EqualTo(last), "far off: the plainest");
        Assert.That(Enumerable.Range(1, 200).Select(p => ShipTextureAtlas.LevelFor(p)).ToArray(), Is.Ordered.Descending);
    }

    [Test]
    public void EveryPiece_IsInsideItsTile()
    {
        var skin = ShipSkin.For(Ship());
        var livery = skin.Livery(ShipLivery.Of(3));
        var marks = skin.Damage(new ShipDamage(5, null, 0.4))!;
        foreach (var layer in new[] { skin.Bare, livery, marks })
        {
            Assert.That(layer.Pieces, Is.Not.Empty);
            foreach (var piece in layer.Pieces)
            {
                Vector2 low = ShipTextureAtlas.Tile(piece.Tile).Uv(0, 0), high = ShipTextureAtlas.Tile(piece.Tile).Uv(1, 1);
                foreach (var c in new[] { piece.A, piece.B, piece.C })
                    Assert.That(c.Uv.X >= low.X && c.Uv.Y >= low.Y && c.Uv.X <= high.X && c.Uv.Y <= high.Y, Is.True, $"{piece.Tile} {c.Uv}");
            }
        }
    }

    [Test]
    public void Pieces_CoverTheirTriangle_AndNoMore()
    {
        var mesh = Ship();
        var skin = ShipSkin.For(mesh);
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            Vector3 P(int k) => new(mesh.Points[3 * mesh.Triangles[3 * t + k]], mesh.Points[3 * mesh.Triangles[3 * t + k] + 1], mesh.Points[3 * mesh.Triangles[3 * t + k] + 2]);
            var whole = Vector3.Cross(P(1) - P(0), P(2) - P(0));
            float area = 0;
            foreach (var piece in skin.Bare.On(t))
            {
                var part = Vector3.Cross(piece.B.At - piece.A.At, piece.C.At - piece.A.At);
                Assert.That(Vector3.Dot(part, whole), Is.GreaterThan(0), "wound the same way");
                area += part.Length();
            }
            Assert.That(area, Is.EqualTo(whole.Length()).Within(0.5).Percent, $"triangle {t}, part {mesh.Parts[t]}");
        }
    }

    [Test]
    public void HullPlates_KeepOneScale_AcrossShipSizes()
    {
        foreach (double size in new[] { 1.0, 2.5 })
        {
            var skin = ShipSkin.For(Ship(size));
            Assert.That(skin.Scale, Is.EqualTo(1), "2 to 4 m plates");
            int seen = 0;
            for (int t = 0; t < skin.TriangleCount; t++)
                foreach (var piece in skin.Bare.On(t))
                {
                    // The straight tube amidships.
                    if (piece.Tile != ShipTile.Hull || Math.Abs(piece.A.At.X) > 19.9 * size || Math.Abs(skin.Mesh.Normals[3 * t]) > 0.01)
                        continue;
                    foreach (var (p, q) in new[] { (piece.A, piece.B), (piece.B, piece.C), (piece.C, piece.A) })
                    {
                        float metres = Vector3.Distance(p.At, q.At);
                        if (metres < 0.5f)
                            continue;
                        double texels = ((q.Uv - p.Uv) * new Vector2(ShipTextureAtlas.Size, ShipTextureAtlas.Height)).Length();
                        Assert.That(texels / metres, Is.EqualTo(ShipTextureAtlas.TexelsPerMetre).Within(20).Percent);
                        seen++;
                    }
                }
            Assert.That(seen, Is.GreaterThan(50));
        }
        Assert.That(ShipSkin.For(Ship(0.05)).Scale, Is.LessThan(1), "a satellite 3 m long has small plates");
    }

    [Test]
    public void Parts_TakeTheirOwnTile()
    {
        Assert.That(ShipSkin.TileOf(ShipMapModel.Hull), Is.EqualTo(ShipTile.Hull));
        Assert.That(ShipSkin.TileOf(ShipMapModel.DoorClosed), Is.EqualTo(ShipTile.Door));
        Assert.That(ShipSkin.TileOf(ShipMapModel.DoorOpen), Is.EqualTo(ShipTile.Door));
        Assert.That(ShipSkin.TileOf((byte)ExternalPartKind.Radiator), Is.EqualTo(ShipTile.Radiator));
        Assert.That(ShipSkin.TileOf((byte)ExternalPartKind.Solar), Is.EqualTo(ShipTile.Solar));
        Assert.That(ShipSkin.TileOf((byte)ExternalPartKind.Engine), Is.EqualTo(ShipTile.Engine));
        Assert.That(ShipSkin.TileOf((byte)ExternalPartKind.Other, new ShipSkin.PartGroup { Round = true }), Is.EqualTo(ShipTile.Tank));
        foreach (byte glow in new[] { EnginePlume.PlumeCore, EnginePlume.PlumeOuter, EnginePlume.VacuumBandFirst, CargoShuttle.Glow, DropPodCapsule.Retro, DropPodCapsule.ReentryCore })
            Assert.That(ShipSkin.TileOf(glow), Is.EqualTo(ShipTile.White), $"part {glow}");
    }

    static ShipModelRenderer Built(Mesh3D mesh, ShipSkin? skin, ShipDamage? damage = null, double ppm = 10)
    {
        var renderer = new ShipModelRenderer();
        renderer.Build(mesh, 0.3, ppm, 500, 400, 0.6, 0, 0, (160, 160, 160), (90, 175, 255), 1, skin: skin, livery: skin == null ? null : ShipLivery.Of(3), damage: damage);
        return renderer;
    }

    /// <summary>Plumes added to a skinned model stay on the white tile, in the same draw as the hull.</summary>
    [Test]
    public void Plumes_StayUntextured_BesideASkinnedHull()
    {
        var bare = Ship();
        var plumed = EnginePlume.WithPlumes(bare, new[] { new EngineNozzle(-33, 0, 0, -1, 0, 0, 1.5) }, 1);
        Assert.That(plumed.TriangleCount, Is.GreaterThan(bare.TriangleCount));
        int White(ShipModelRenderer r) => r.Vertices.ToArray().Count(v => v.TexCoord.X == ShipTextureAtlas.WhiteUv.X && v.TexCoord.Y == ShipTextureAtlas.WhiteUv.Y);
        Assert.That(White(Built(bare, ShipSkin.For(bare))), Is.EqualTo(0));
        int glowing = White(Built(plumed, ShipSkin.For(bare)));
        Assert.That(glowing, Is.GreaterThan(0));
        Assert.That(glowing, Is.EqualTo(White(Built(plumed, null))), "the same plume triangles with and without a skin");
    }

    /// <summary>With no texture the marks, which are only texture, are not left as solid patches, and nothing throws.</summary>
    [Test]
    public void NoTexture_DrawsPlain()
    {
        int asked = 0;
        var atlas = new ShipTextureAtlas((_, _, _) => { asked++; return IntPtr.Zero; });
        atlas.Pixels(0);
        Assert.That(atlas.Ready, Is.True);
        Assert.That(atlas.Texture(IntPtr.Zero, 10), Is.EqualTo(IntPtr.Zero), "no renderer");
        Assert.That(atlas.Texture(new IntPtr(1), 10), Is.EqualTo(IntPtr.Zero));
        Assert.That(atlas.Ready, Is.False, "ships are built with no skin from now on");
        Assert.That(atlas.Texture(new IntPtr(1), 10), Is.EqualTo(IntPtr.Zero));
        Assert.That(asked, Is.EqualTo(1), "a failed texture is not tried every frame");

        SDL3.SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        var surface = SDL3.SDL.CreateSurface(64, 64, SDL3.SDL.PixelFormat.ARGB8888);
        var renderer = SDL3.SDL.CreateSoftwareRenderer(surface);
        Assume.That(renderer, Is.Not.EqualTo(IntPtr.Zero), SDL3.SDL.GetError());
        var mesh = Ship();
        var hurt = Built(mesh, ShipSkin.For(mesh), new ShipDamage(5, null, 0.4));
        int before = hurt.Vertices.ToArray().Count(v => v.Color.A == 0);
        hurt.Draw(renderer, atlas);
        Assert.That(before, Is.EqualTo(0));
        Assert.That(hurt.Vertices.ToArray().Count(v => v.Color.A == 0), Is.GreaterThan(0), "the marks are hidden");
        SDL3.SDL.DestroyRenderer(renderer);
        SDL3.SDL.DestroySurface(surface);
    }
}
