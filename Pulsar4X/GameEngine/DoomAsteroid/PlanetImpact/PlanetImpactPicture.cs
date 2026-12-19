using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Pulsar4X.DoomAsteroid.PlanetImpact;

/// <summary>An RGB picture: cross-sections of a <see cref="PlanetImpactSim"/>, stacked and written as a PNG.</summary>
public sealed class PlanetImpactPicture
{
    public int Width { get; }
    public int Height { get; }
    public readonly byte[] Rgb;

    public PlanetImpactPicture(int width, int height)
    {
        Width = width;
        Height = height;
        Rgb = new byte[width * height * 3];
    }

    /// <summary>
    /// The cut through the impact line, mirrored about it: x across (-halfWidth..halfWidth around the axis), z up from zLow to
    /// zHigh. Colour is the blocks' material mix, dimmed by how full they are; melt is orange, vapour pale. With
    /// <paramref name="outlines"/>, block edges are drawn dark so the coarse and fine blocks show.
    /// </summary>
    public static PlanetImpactPicture Section(PlanetImpactSim sim, int width, int height, double halfWidthM, double zLowM, double zHighM, bool outlines)
    {
        var pic = new PlanetImpactPicture(width, height);
        var row = new Block?[width];
        var above = new Block?[width];
        for (int py = 0; py < height; py++)
        {
            double z = zHighM - (py + 0.5) / height * (zHighM - zLowM);
            for (int px = 0; px < width; px++)
            {
                double x = -halfWidthM + (px + 0.5) / width * 2 * halfWidthM;
                var b = sim.Grid.LeafAt(Math.Abs(x), z);
                row[px] = b;
                uint colour = b == null ? 0 : Colour(b);
                bool edge = outlines && b != null && ((px > 0 && row[px - 1] != b) || (py > 0 && above[px] != b));
                if (edge) colour = Darken(colour == 0 ? 0x303030u : colour, 0.45);
                int o = (py * width + px) * 3;
                pic.Rgb[o] = (byte)(colour >> 16);
                pic.Rgb[o + 1] = (byte)(colour >> 8);
                pic.Rgb[o + 2] = (byte)colour;
            }
            (row, above) = (above, row);
        }
        return pic;
    }

    static uint Colour(Block b)
    {
        double vol = 0, r = 0, g = 0, bl = 0, melt = 0, vapour = 0, mass = 0;
        for (int s = 0; s < Block.S; s++)
        {
            if (b.Mass[s] == 0) continue;
            var mat = PlanetModel.Materials[s];
            double v = b.Mass[s] * BlockGrid.MassUnitKg / mat.Rho0;
            vol += v;
            r += v * (mat.Colour >> 16 & 0xFF);
            g += v * (mat.Colour >> 8 & 0xFF);
            bl += v * (mat.Colour & 0xFF);
            if (s != PlanetModel.Water) melt += b.Tag[Block.Melted * Block.S + s];
            vapour += b.Tag[Block.Vaporised * Block.S + s];
            mass += b.Mass[s];
        }
        if (vol <= 0) return 0;
        r /= vol; g /= vol; bl /= vol;
        double fm = melt / mass, fv = vapour / mass;
        r = r * (1 - fm) + 255 * fm; g = g * (1 - fm) + 120 * fm; bl = bl * (1 - fm) + 30 * fm;
        r = r * (1 - fv) + 250 * fv; g = g * (1 - fv) + 240 * fv; bl = bl * (1 - fv) + 220 * fv;
        double fill = Math.Clamp(vol / b.Volume, 0, 1);
        double light = 0.25 + 0.75 * Math.Sqrt(fill);
        return (uint)(r * light) << 16 | (uint)(g * light) << 8 | (uint)(bl * light);
    }

    static uint Darken(uint c, double f) =>
        (uint)((c >> 16 & 0xFF) * f) << 16 | (uint)((c >> 8 & 0xFF) * f) << 8 | (uint)((c & 0xFF) * f);

    /// <summary>Pictures side by side in rows, with a grey gap.</summary>
    public static PlanetImpactPicture Grid(IReadOnlyList<IReadOnlyList<PlanetImpactPicture>> rows, int gap = 6)
    {
        int width = 0, height = gap;
        foreach (var row in rows)
        {
            int w = gap, h = 0;
            foreach (var p in row) { w += p.Width + gap; h = Math.Max(h, p.Height); }
            width = Math.Max(width, w);
            height += h + gap;
        }
        var all = new PlanetImpactPicture(width, height);
        Array.Fill(all.Rgb, (byte)0x60);
        int y = gap;
        foreach (var row in rows)
        {
            int x = gap, h = 0;
            foreach (var p in row)
            {
                for (int py = 0; py < p.Height; py++)
                    Array.Copy(p.Rgb, py * p.Width * 3, all.Rgb, ((y + py) * width + x) * 3, p.Width * 3);
                x += p.Width + gap;
                h = Math.Max(h, p.Height);
            }
            y += h + gap;
        }
        return all;
    }

    public void WritePng(string path)
    {
        using var file = File.Create(path);
        file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        WriteBigEndian(header, 0, (uint)Width);
        WriteBigEndian(header, 4, (uint)Height);
        header[8] = 8; // bit depth
        header[9] = 2; // RGB
        Chunk(file, "IHDR", header);
        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Optimal, true))
            {
                for (int y = 0; y < Height; y++)
                {
                    z.WriteByte(0); // no filter
                    z.Write(Rgb, y * Width * 3, Width * 3);
                }
            }
            Chunk(file, "IDAT", raw.ToArray());
        }
        Chunk(file, "IEND", Array.Empty<byte>());
    }

    static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        WriteBigEndian(len, 0, (uint)data.Length);
        s.Write(len);
        var body = new byte[4 + data.Length];
        for (int k = 0; k < 4; k++) body[k] = (byte)type[k];
        Array.Copy(data, 0, body, 4, data.Length);
        s.Write(body);
        var crc = new byte[4];
        WriteBigEndian(crc, 0, Crc32(body));
        s.Write(crc);
    }

    static void WriteBigEndian(byte[] b, int o, uint v)
    {
        b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
    }

    static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte d in data)
        {
            crc ^= d;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }
}
