using System;
using System.Numerics;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;

namespace Pulsar4X.Client;

/// <summary>The ground of a battle as a picture: its kind of ground lit from the north-west, contour lines, cover in green and trenches in brown.</summary>
public static class GroundMapRaster
{
    /// <summary>Pixels along a cell's side.</summary>
    public const int Scale = 5;
    public const double ContourM = 10;

    static readonly Vector3 _cover = new(0.13f, 0.27f, 0.13f), _trench = new(0.36f, 0.24f, 0.13f);

    internal static Vector3 Colour(SurfaceKind kind) => kind switch
    {
        SurfaceKind.Ocean => new(0.10f, 0.20f, 0.34f),
        SurfaceKind.SeaIce or SurfaceKind.Ice => new(0.62f, 0.68f, 0.74f),
        SurfaceKind.Rock => new(0.38f, 0.36f, 0.34f),
        SurfaceKind.Regolith => new(0.42f, 0.40f, 0.38f),
        SurfaceKind.Sand => new(0.56f, 0.48f, 0.33f),
        SurfaceKind.Lowland => new(0.35f, 0.42f, 0.24f),
        SurfaceKind.Lava => new(0.45f, 0.17f, 0.08f),
        _ => new(0.42f, 0.42f, 0.46f),
    };

    /// <summary>Packed RGBA8888, <see cref="Scale"/> pixels to a cell, with north at the top.</summary>
    public static uint[] Pixels(GroundMapView map)
    {
        int width = map.Columns * Scale, height = map.Rows * Scale;
        var heights = new double[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                heights[y * width + x] = Between(map, map.HeightM, x, y);

        double pixelM = map.CellM / Scale;
        var pixels = new uint[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double Height(int px, int py) => heights[Math.Clamp(py, 0, height - 1) * width + Math.Clamp(px, 0, width - 1)];
                int cell = y / Scale * map.Columns + x / Scale;
                double here = Height(x, y);
                double east = (Height(x + 1, y) - Height(x - 1, y)) / (2 * pixelM), north = (Height(x, y + 1) - Height(x, y - 1)) / (2 * pixelM);
                // The slopes are gentle: five times as steep, they can be seen.
                var normal = Vector3.Normalize(new Vector3((float)(-5 * east), (float)(-5 * north), 1));
                float light = 0.45f + 0.75f * MathF.Max(0, Vector3.Dot(normal, Vector3.Normalize(new Vector3(-1, 1, 1.4f))));

                var colour = Colour(map.Ground[cell]);
                float cover = Math.Clamp((float)Between(map, map.Cover, x, y), 0, 1);
                colour = Vector3.Lerp(colour, _cover, cover * 0.9f);
                if (cover > 0.15f && (x + y) % 4 == 0)
                    colour *= 0.8f;
                if (map.Trench[cell] > 0 && (x - y + height) % 3 == 0)
                    colour = Vector3.Lerp(colour, _trench, Math.Clamp(0.4f + map.Trench[cell] / 5, 0, 1));
                double line = Math.Floor(here / ContourM);
                if (line != Math.Floor(Height(x + 1, y) / ContourM) || line != Math.Floor(Height(x, y + 1) / ContourM))
                    colour *= 0.78f;
                colour = Vector3.Clamp(colour * light, Vector3.Zero, Vector3.One) * 255;
                pixels[(height - 1 - y) * width + x] = (uint)colour.X << 24 | (uint)colour.Y << 16 | (uint)colour.Z << 8 | 255;
            }
        return pixels;
    }

    /// <summary>A value between the middles of the cells round a pixel.</summary>
    static double Between(GroundMapView map, float[] values, int x, int y)
    {
        double column = Math.Clamp((x + 0.5) / Scale - 0.5, 0, map.Columns - 1), row = Math.Clamp((y + 0.5) / Scale - 0.5, 0, map.Rows - 1);
        int c = Math.Min((int)column, Math.Max(0, map.Columns - 2)), r = Math.Min((int)row, Math.Max(0, map.Rows - 2));
        int c2 = Math.Min(c + 1, map.Columns - 1), r2 = Math.Min(r + 1, map.Rows - 1);
        double u = column - c, v = row - r;
        return (values[r * map.Columns + c] * (1 - u) + values[r * map.Columns + c2] * u) * (1 - v)
            + (values[r2 * map.Columns + c] * (1 - u) + values[r2 * map.Columns + c2] * u) * v;
    }
}
