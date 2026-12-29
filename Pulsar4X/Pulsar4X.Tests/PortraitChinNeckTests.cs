using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>The shipped human packs keep a clean chin/neck join. No ImGui and no game.</summary>
[TestFixture]
public class PortraitChinNeckTests
{
    const int Size = 256;
    const int Centre = 128;

    [TestCase("human")]
    [TestCase("human-spacer")]
    public void EveryNeck_IsShadedUnderEveryChin(string species)
    {
        var (heads, necks) = Load(species);
        foreach (var head in heads)
        {
            int chin = LowestOpaque(head, Centre);
            double chinGrey = MeanGrey(head, chin - 8, chin - 2);
            foreach (var neck in necks)
            {
                double underChin = MeanGrey(neck, chin + 2, chin + 6);
                Assert.That(chinGrey - underChin, Is.GreaterThan(20),
                    $"{species}: the neck under a chin at y={chin} should be in shadow");
            }
        }
    }

    [TestCase("human")]
    [TestCase("human-spacer")]
    public void Chins_HaveNoBrightFringe(string species)
    {
        var (heads, _) = Load(species);
        foreach (var head in heads)
        {
            for (int x = 110; x <= 146; x++)
            {
                int y = LowestOpaque(head, x);
                int rise = Grey(head, x, y) - Grey(head, x, y - 3);
                Assert.That(rise, Is.LessThanOrEqualTo(10), $"{species}: bright fringe on the chin at x={x}");
            }
        }
    }

    [Test]
    public void HumanNecks_TuckUnderTheJaw()
    {
        var (_, necks) = Load("human");
        foreach (var neck in necks)
        {
            int width = Enumerable.Range(0, Size).Count(x => Alpha(neck, x, 160) > 128);
            Assert.That(width, Is.LessThanOrEqualTo(72), "a neck wider than the jaw merges into the face");
        }
    }

    [TestCase("human", "03.png")]
    [TestCase("human-spacer", "02.png")]
    public void WidenedNecks_FillTheOpenCollars(string species, string neckFile)
    {
        string dir = PortraitPickerTests.FindShippedPortraitsDir()!;
        byte[] neck = Decode(Path.Combine(dir, "species", species, "neck", neckFile));
        byte[] civilian = Decode(Path.Combine(dir, "species", species, "uniform", "civilian.png"));
        byte[] candidate = Decode(Path.Combine(dir, "species", species, "uniform", "candidate.png"));
        Assert.That(CollarGap(neck, civilian), Is.EqualTo(0), "background shows inside the civilian collar");
        Assert.That(CollarGap(neck, candidate), Is.LessThanOrEqualTo(40), "background shows inside the candidate collar");
    }

    [TestCase("human", "06.png")]
    [TestCase("human-spacer", "02.png")]
    public void RoundedChins_AreNotFlat(string species, string headFile)
    {
        string dir = PortraitPickerTests.FindShippedPortraitsDir()!;
        byte[] head = Decode(Path.Combine(dir, "species", species, "head", headFile));
        int chin = LowestOpaque(head, Centre);
        int flat = Enumerable.Range(90, 76).Count(x => LowestOpaque(head, x) >= chin - 1);
        Assert.That(flat, Is.LessThanOrEqualTo(24), $"{species} head {headFile} has a flat chin");
    }

    /// <summary>Pixels inside the collar opening, from y=180 to 199, that the neck leaves uncovered.</summary>
    static int CollarGap(byte[] neck, byte[] uniform)
    {
        int gap = 0;
        for (int y = 180; y < 200; y++)
        {
            if (Alpha(uniform, Centre, y) > 128)
                continue;
            int left = Centre, right = Centre;
            while (left > 0 && Alpha(uniform, left, y) <= 128) left--;
            while (right < Size - 1 && Alpha(uniform, right, y) <= 128) right++;
            for (int x = left + 1; x < right; x++)
                if (Alpha(neck, x, y) <= 128)
                    gap++;
        }
        return gap;
    }

    static (byte[][] Heads, byte[][] Necks) Load(string species)
    {
        string? dir = PortraitPickerTests.FindShippedPortraitsDir();
        Assert.That(dir, Is.Not.Null, "the shipped Portraits folder should be findable");
        var pack = PortraitCatalog.Load(dir!).ResolveSpecies(species);
        var heads = pack.FilesByFolder["head"].Select(f => Decode(Path.Combine(dir!, f))).ToArray();
        var necks = pack.FilesByFolder["neck"].Select(f => Decode(Path.Combine(dir!, f))).ToArray();
        Assert.That(heads, Is.Not.Empty);
        Assert.That(necks, Is.Not.Empty);
        return (heads, necks);
    }

    static int Grey(byte[] rgba, int x, int y) => rgba[(y * Size + x) * 4];
    static int Alpha(byte[] rgba, int x, int y) => rgba[(y * Size + x) * 4 + 3];

    static int LowestOpaque(byte[] rgba, int x)
    {
        for (int y = Size - 1; y >= 0; y--)
            if (Alpha(rgba, x, y) > 128)
                return y;
        throw new AssertionException($"no opaque pixel in column {x}");
    }

    static double MeanGrey(byte[] rgba, int fromY, int toY)
    {
        int sum = 0, count = 0;
        for (int y = fromY; y < toY; y++)
            for (int x = Centre - 4; x <= Centre + 4; x++)
            {
                sum += Grey(rgba, x, y);
                count++;
            }
        return (double)sum / count;
    }

    /// <summary>Decodes a 256x256 8-bit RGBA, non-interlaced PNG.</summary>
    static byte[] Decode(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        using var idat = new MemoryStream();
        int pos = 8;
        while (pos + 8 <= file.Length)
        {
            int length = BigEndian(file, pos);
            string type = System.Text.Encoding.ASCII.GetString(file, pos + 4, 4);
            if (type == "IHDR")
            {
                Assert.That(BigEndian(file, pos + 8), Is.EqualTo(Size), path);
                Assert.That(BigEndian(file, pos + 12), Is.EqualTo(Size), path);
                Assert.That(file[pos + 16], Is.EqualTo(8), path);
                Assert.That(file[pos + 17], Is.EqualTo(6), path);
                Assert.That(file[pos + 20], Is.EqualTo(0), path);
            }
            else if (type == "IDAT")
                idat.Write(file, pos + 8, length);
            pos += length + 12;
        }

        const int stride = Size * 4;
        var raw = new byte[(stride + 1) * Size];
        idat.Position = 0;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress))
            z.ReadExactly(raw);

        var pixels = new byte[stride * Size];
        for (int y = 0; y < Size; y++)
        {
            int filter = raw[y * (stride + 1)];
            for (int i = 0; i < stride; i++)
            {
                int value = raw[y * (stride + 1) + 1 + i];
                int at = y * stride + i;
                int left = i >= 4 ? pixels[at - 4] : 0;
                int up = y > 0 ? pixels[at - stride] : 0;
                int upLeft = i >= 4 && y > 0 ? pixels[at - stride - 4] : 0;
                value += filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => throw new InvalidDataException($"{path}: unknown PNG filter {filter}"),
                };
                pixels[at] = (byte)value;
            }
        }
        return pixels;
    }

    static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    static int BigEndian(byte[] b, int i) => (b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3];
}
