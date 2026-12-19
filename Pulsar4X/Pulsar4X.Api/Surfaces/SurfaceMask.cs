using System.IO.Compression;

namespace Pulsar4X.Api.Surfaces;

/// <summary>
/// A premade land/sea picture over a body (docs/plans/map-3d.md §2.5): an equirectangular PNG, longitude -180° at the left edge
/// and 0 in the middle, north at the top, light for land and dark for sea (grey 128 and up is land). Where it says sea,
/// <see cref="BodySurface"/> puts sea, so Earth's continents in the impact cinematic and the strike scenes are where the picture
/// shows them.
/// </summary>
public sealed class SurfaceMask : ISurfaceMask
{
    readonly int _width, _height;
    readonly byte[] _grey;

    public SurfaceMask(int width, int height, byte[] grey)
    {
        if (grey.Length < width * height)
            throw new ArgumentException("grey is smaller than width x height", nameof(grey));
        _width = width;
        _height = height;
        _grey = grey;
    }

    public int Width => _width;
    public int Height => _height;

    public bool IsSea(double x, double y, double z)
    {
        double lat = Math.Asin(Math.Clamp(z, -1, 1)) * 180 / Math.PI;
        double lon = Math.Atan2(y, x) * 180 / Math.PI;
        return IsSeaAt(lat, lon);
    }

    /// <summary>Sea at a latitude and longitude, degrees (the nearest pixel).</summary>
    public bool IsSeaAt(double latDeg, double lonDeg)
    {
        int i = Math.Clamp((int)Math.Floor((lonDeg + 180) / 360 * _width), 0, _width - 1);
        int j = Math.Clamp((int)Math.Floor((90 - latDeg) / 180 * _height), 0, _height - 1);
        return _grey[j * _width + i] < 128;
    }

    /// <summary>The mask in a PNG file, or null with the reason when it is missing or cannot be read.</summary>
    public static SurfaceMask? Load(string path, out string? problem)
    {
        problem = null;
        if (!File.Exists(path))
        {
            problem = "not found";
            return null;
        }
        try
        {
            var (w, h, grey) = PngGrey.Read(File.ReadAllBytes(path));
            return new SurfaceMask(w, h, grey);
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException)
        {
            problem = e.Message;
            return null;
        }
    }
}

/// <summary>
/// A small PNG reader to one grey byte per pixel (luminance; alpha ignored), for land masks: bit depths 1, 2, 4 and 8, grey, grey
/// with alpha, RGB, RGBA and palette images, not interlaced. The client draws photo textures through SDL_image; this is for the
/// engine, which has no image library.
/// </summary>
public static class PngGrey
{
    public static (int Width, int Height, byte[] Grey) Read(byte[] file)
    {
        ReadOnlySpan<byte> sig = stackalloc byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        if (file.Length < 8 || !file.AsSpan(0, 8).SequenceEqual(sig))
            throw new InvalidDataException("not a PNG file");
        int width = 0, height = 0, depth = 0, colour = 0, interlace = 0;
        byte[]? palette = null;
        using var idat = new MemoryStream();
        int pos = 8;
        while (pos + 8 <= file.Length)
        {
            int length = BigEndian(file, pos);
            string type = System.Text.Encoding.ASCII.GetString(file, pos + 4, 4);
            int data = pos + 8;
            if (length < 0 || data + length > file.Length)
                throw new InvalidDataException("truncated PNG chunk");
            switch (type)
            {
                case "IHDR":
                    width = BigEndian(file, data);
                    height = BigEndian(file, data + 4);
                    depth = file[data + 8];
                    colour = file[data + 9];
                    interlace = file[data + 12];
                    break;
                case "PLTE":
                    palette = file.AsSpan(data, length).ToArray();
                    break;
                case "IDAT":
                    idat.Write(file, data, length);
                    break;
            }
            if (type == "IEND")
                break;
            pos = data + length + 4;
        }
        if (width <= 0 || height <= 0)
            throw new InvalidDataException("PNG has no image header");
        if (interlace != 0)
            throw new NotSupportedException("interlaced PNG");
        int channels = colour switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new NotSupportedException($"PNG colour type {colour}") };
        if (depth != 8 && !(depth is 1 or 2 or 4 && channels == 1))
            throw new NotSupportedException($"PNG bit depth {depth} for colour type {colour}");
        if (colour == 3 && palette == null)
            throw new InvalidDataException("palette PNG without a palette");

        int bitsPerPixel = depth * channels;
        int stride = (width * bitsPerPixel + 7) / 8;
        int bpp = Math.Max(1, bitsPerPixel / 8);
        var raw = new byte[(stride + 1) * height];
        idat.Position = 0;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress))
        {
            int read = 0;
            while (read < raw.Length)
            {
                int n = z.Read(raw, read, raw.Length - read);
                if (n == 0)
                    throw new InvalidDataException("PNG image data ends early");
                read += n;
            }
        }

        var grey = new byte[width * height];
        var prior = new byte[stride];
        var line = new byte[stride];
        for (int y = 0; y < height; y++)
        {
            int o = y * (stride + 1);
            byte filter = raw[o];
            Array.Copy(raw, o + 1, line, 0, stride);
            Unfilter(filter, line, prior, bpp);
            for (int x = 0; x < width; x++)
                grey[y * width + x] = Pixel(line, x, depth, colour, palette);
            (prior, line) = (line, prior);
        }
        return (width, height, grey);
    }

    static byte Pixel(byte[] line, int x, int depth, int colour, byte[]? palette)
    {
        int index;
        if (depth < 8)
        {
            int perByte = 8 / depth;
            int b = line[x / perByte];
            int shift = 8 - depth * (x % perByte + 1);
            index = (b >> shift) & ((1 << depth) - 1);
            if (colour == 0)
                return (byte)(index * 255 / ((1 << depth) - 1));
        }
        else
        {
            switch (colour)
            {
                case 0:
                case 4:
                    return line[x * (colour == 0 ? 1 : 2)];
                case 2:
                case 6:
                    int c = colour == 2 ? 3 : 4;
                    return Luma(line[x * c], line[x * c + 1], line[x * c + 2]);
            }
            index = line[x];
        }
        if (palette == null || 3 * index + 2 >= palette.Length)
            return 0;
        return Luma(palette[3 * index], palette[3 * index + 1], palette[3 * index + 2]);
    }

    static byte Luma(byte r, byte g, byte b) => (byte)((r * 77 + g * 150 + b * 29) >> 8);

    static void Unfilter(byte filter, byte[] line, byte[] prior, int bpp)
    {
        for (int i = 0; i < line.Length; i++)
        {
            int a = i >= bpp ? line[i - bpp] : 0;
            int b = prior[i];
            int c = i >= bpp ? prior[i - bpp] : 0;
            line[i] = filter switch
            {
                0 => line[i],
                1 => (byte)(line[i] + a),
                2 => (byte)(line[i] + b),
                3 => (byte)(line[i] + (a + b) / 2),
                4 => (byte)(line[i] + Paeth(a, b, c)),
                _ => throw new InvalidDataException($"PNG filter {filter}"),
            };
        }
    }

    static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    static int BigEndian(byte[] b, int i) => (b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3];
}
