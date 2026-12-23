using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// Map 3D phase 5 (docs/plans/map-3d.md §2.5): premade Sol textures and Earth's land mask. The blueprint's <c>Surface</c> block
/// reaches the body and the map; a missing picture falls back to the generated look with one log line; a mask decides land and
/// sea in the generated surface.
/// </summary>
[TestFixture]
public class PremadeSurfaceTests
{
    static Game NewGame() => GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 7).Game;

    static IEnumerable<Pulsar4X.Engine.Entity> Bodies(Game game)
        => game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>());

    static string NameOf(Pulsar4X.Engine.Entity e) => (e.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName;

    [Test]
    public void Blueprint_GivesTheSolBodiesTheirTexturePaths()
    {
        var game = NewGame();
        var bodies = Bodies(game).ToList();
        var earth = bodies.First(b => NameOf(b) == "Earth").TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB) ? systemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        string sol = Path.Combine("systems", "sol", "surfaces");
        Assert.That(Path.IsPathRooted(earth.SurfaceTexture!), "resolved against the system's folder");
        Assert.That(earth.SurfaceTexture, Does.EndWith(Path.Combine(sol, "earth-2048.png")));
        Assert.That(earth.SurfaceMask, Does.EndWith(Path.Combine(sol, "earth-landmask-2048.png")));

        foreach (var name in new[] { "Mercury", "Venus", "Luna", "Mars", "Jupiter", "Saturn", "Uranus", "Neptune" })
        {
            var info = bodies.First(b => NameOf(b) == name).TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB2) ? systemBodyInfoDB2 : throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
            Assert.That(info.SurfaceTexture, Does.EndWith(Path.Combine(sol, name.ToLowerInvariant() + "-2048.png")), name);
            Assert.That(info.SurfaceMask, Is.Null, name);
        }
        Assert.That((bodies.First(b => NameOf(b) == "Phobos").TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB3) ? systemBodyInfoDB3 : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).SurfaceTexture, Is.Null);

        // The projector hands them to the client.
        var earthEntity = bodies.First(b => NameOf(b) == "Earth");
        var view = new GameProjector(game).ProjectEntity(earthEntity, game.Factions.Keys.First()).GetView<BodySurfaceView>();
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.TexturePath, Is.EqualTo(earth.SurfaceTexture));
        Assert.That(view.MaskPath, Is.EqualTo(earth.SurfaceMask));
    }

    [Test]
    public void MissingTexture_FallsBackWithOneLogLine()
    {
        var log = new List<string>();
        int textures = 0;
        var cache = new BodySurfaceCache(1 << 20, (_, _, _, _) => (IntPtr)(++textures), _ => { }, inline: true, log: log.Add);
        var p = new BodySurfaceParams(1, SurfaceStyle.Rocky, 6e6, 0.3, 15, 1, 70, 0.6, 0, 0);
        string missing = Path.Combine(Path.GetTempPath(), "pulsar-no-such-texture-" + Guid.NewGuid() + ".png");

        Assert.That(cache.TryTexture(new BodySurfaceCache.Key(p, 2048, missing), IntPtr.Zero), Is.EqualTo(IntPtr.Zero));
        Assert.That(cache.TryTexture(new BodySurfaceCache.Key(p, 2048, missing), IntPtr.Zero), Is.EqualTo(IntPtr.Zero));
        Assert.That(cache.FileFailed(missing));
        Assert.That(log, Has.Count.EqualTo(1));
        Assert.That(log[0], Does.Contain(missing).And.Contain("not found").And.Contain("generated"));
        Assert.That(cache.Count, Is.EqualTo(0), "the failed entry holds no budget");

        // The generated look for the same body still comes.
        var key = new BodySurfaceCache.Key(p, 32);
        cache.TryTexture(key, IntPtr.Zero);
        Assert.That(cache.TryTexture(key, IntPtr.Zero), Is.Not.EqualTo(IntPtr.Zero));

        // A missing mask: the surface is built without it, with one log line.
        Assert.That(cache.Mask(missing), Is.Null);
        Assert.That(cache.Mask(missing), Is.Null);
        Assert.That(log, Has.Count.EqualTo(2));
        Assert.That(BodySurfaces.MaskAt(missing), Is.Null);
    }

    [Test]
    public void Mask_DecidesLandAndSea()
    {
        // A synthetic Earth mask: sea everywhere but a block of land round Paris.
        const int W = 360, H = 180;
        var grey = new byte[W * H];
        for (int j = 0; j < H; j++)
            for (int i = 0; i < W; i++)
            {
                double lat = 90 - (j + 0.5), lon = -180 + (i + 0.5);
                grey[j * W + i] = (byte)(lat is > 40 and < 55 && lon is > -5 and < 10 ? 255 : 0);
            }
        string path = Path.Combine(Path.GetTempPath(), "pulsar-mask-" + Guid.NewGuid() + ".png");
        try
        {
            File.WriteAllBytes(path, GreyPng(W, H, grey));
            var mask = SurfaceMask.Load(path, out var problem);
            Assert.That(mask, Is.Not.Null, problem);
            Assert.That(mask!.IsSeaAt(0, 0));
            Assert.That(mask.IsSeaAt(48.9, 2.3), Is.False);

            var earth = new BodySurfaceParams(BodySurfaceSeeds.ByName("Earth"), SurfaceStyle.Rocky, 6.371e6, 0.306, 14.76, 1, 71, 0.66, 0, 0.05);
            var surface = new BodySurface(earth, mask);
            Assert.That(surface.Sample(0, 0).Kind, Is.AnyOf(SurfaceKind.Ocean, SurfaceKind.SeaIce));
            Assert.That(surface.Sample(0, 0).WaterDepthM, Is.GreaterThan(0));
            var paris = surface.Sample(48.9, 2.3);
            Assert.That(paris.Kind, Is.Not.AnyOf(SurfaceKind.Ocean, SurfaceKind.SeaIce));
            Assert.That(paris.WaterDepthM, Is.EqualTo(0));
            Assert.That(paris.HeightM, Is.GreaterThan(0));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void PngGrey_ReadsEveryFilter()
    {
        // Rows filtered with each of the five PNG filters decode to the same pixels.
        const int W = 7, H = 10;
        var grey = new byte[W * H];
        for (int k = 0; k < grey.Length; k++)
            grey[k] = (byte)(k * 37 % 251);
        var (w, h, back) = PngGrey.Read(GreyPng(W, H, grey));
        Assert.That((w, h), Is.EqualTo((W, H)));
        Assert.That(back, Is.EqualTo(grey));
    }

    /// <summary>
    /// Earth's real mask, once it is in GameData (verify the file): (0°, 0°) in the Gulf of Guinea is sea and Paris (48.9° N,
    /// 2.3° E) is land. Inconclusive while the file is missing.
    /// </summary>
    [Test]
    public void EarthMask_GulfOfGuineaIsSea_ParisIsLand()
    {
        string path = Path.GetFullPath(Path.Combine("Data", "systems", "sol", "surfaces", "earth-landmask-2048.png"));
        Assume.That(File.Exists(path), "Earth's land mask is not in the data yet: " + path);
        var mask = SurfaceMask.Load(path, out var problem);
        Assert.That(mask, Is.Not.Null, problem);
        Assert.That(mask!.IsSeaAt(0, 0));
        Assert.That(mask.IsSeaAt(48.9, 2.3), Is.False);
    }

    // A grey 8-bit PNG, row k filtered with filter k % 5.
    static byte[] GreyPng(int width, int height, byte[] grey)
    {
        using var file = new MemoryStream();
        file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        BigEndian(header, 0, (uint)width);
        BigEndian(header, 4, (uint)height);
        header[8] = 8;
        header[9] = 0;
        Chunk(file, "IHDR", header);
        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Fastest, true))
            {
                for (int y = 0; y < height; y++)
                {
                    int filter = y % 5;
                    z.WriteByte((byte)filter);
                    for (int x = 0; x < width; x++)
                    {
                        int v = grey[y * width + x];
                        int a = x > 0 ? grey[y * width + x - 1] : 0;
                        int b = y > 0 ? grey[(y - 1) * width + x] : 0;
                        int c = x > 0 && y > 0 ? grey[(y - 1) * width + x - 1] : 0;
                        int predictor = filter switch { 1 => a, 2 => b, 3 => (a + b) / 2, 4 => Paeth(a, b, c), _ => 0 };
                        z.WriteByte((byte)(v - predictor));
                    }
                }
            }
            Chunk(file, "IDAT", raw.ToArray());
        }
        Chunk(file, "IEND", Array.Empty<byte>());
        return file.ToArray();
    }

    static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        BigEndian(len, 0, (uint)data.Length);
        s.Write(len);
        var body = new byte[4 + data.Length];
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(body, 0);
        data.CopyTo(body, 4);
        s.Write(body);
        var crc = new byte[4];
        BigEndian(crc, 0, Crc32(body));
        s.Write(crc);
    }

    static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    static void BigEndian(byte[] b, int i, uint v)
    {
        b[i] = (byte)(v >> 24);
        b[i + 1] = (byte)(v >> 16);
        b[i + 2] = (byte)(v >> 8);
        b[i + 3] = (byte)v;
    }
}
