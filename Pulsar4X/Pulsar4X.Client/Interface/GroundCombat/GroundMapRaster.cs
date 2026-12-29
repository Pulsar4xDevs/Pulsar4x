using System;
using System.Numerics;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;

namespace Pulsar4X.Client;

/// <summary>The ground of a battle as a picture: what <see cref="GroundMapPaint"/> paints, lit from the north-west, with contour lines and trenches in brown.</summary>
public static class GroundMapRaster
{
    /// <summary>Pixels along a cell's side.</summary>
    public const int Scale = 8;
    public const double ContourM = 10;

    static readonly Vector3 _trench = new(0.36f, 0.24f, 0.13f), _sun = Vector3.Normalize(new Vector3(-1, 1, 1.4f));

    internal static Vector3 Colour(SurfaceKind kind) => kind switch
    {
        SurfaceKind.Ocean => new(0.11f, 0.27f, 0.42f),
        SurfaceKind.SeaIce => new(0.50f, 0.64f, 0.74f),
        SurfaceKind.Ice => new(0.76f, 0.80f, 0.85f),
        SurfaceKind.Rock => new(0.37f, 0.33f, 0.31f),
        SurfaceKind.Regolith => new(0.50f, 0.47f, 0.43f),
        SurfaceKind.Sand => new(0.68f, 0.57f, 0.37f),
        SurfaceKind.Lowland => new(0.37f, 0.46f, 0.23f),
        SurfaceKind.Lava => new(0.80f, 0.28f, 0.06f),
        _ => new(0.42f, 0.42f, 0.46f),
    };

    /// <summary>Packed RGBA8888, <see cref="Scale"/> pixels to a cell, with north at the top.</summary>
    public static uint[] Pixels(GroundMapView map)
    {
        int width = map.Columns * Scale, height = map.Rows * Scale;
        float pixelM = (float)map.CellM / Scale;
        var paint = new GroundMapPaint(map);
        var heights = new float[width * height];
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
                heights[y * width + x] = paint.Between(map.HeightM, (x + 0.5f) * pixelM, (y + 0.5f) * pixelM);
        });

        var pixels = new uint[width * height];
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                float Height(int px, int py) => heights[Math.Clamp(py, 0, height - 1) * width + Math.Clamp(px, 0, width - 1)];
                int cell = y / Scale * map.Columns + x / Scale;
                float here = Height(x, y), east = (Height(x + 1, y) - Height(x - 1, y)) / (2 * pixelM), north = (Height(x, y + 1) - Height(x, y - 1)) / (2 * pixelM);
                // The slopes are gentle: four times as steep, they can be seen.
                var normal = Vector3.Normalize(new Vector3(-4 * east, -4 * north, 1));
                float light = 0.45f + 0.75f * MathF.Max(0, Vector3.Dot(normal, _sun));

                var colour = paint.At((x + 0.5f) * pixelM, (y + 0.5f) * pixelM, 9);
                if (map.Trench[cell] > 0 && (x - y + height) % 3 == 0)
                    colour = Vector3.Lerp(colour, _trench, Math.Clamp(0.4f + map.Trench[cell] / 5, 0, 1));
                double line = Math.Floor(here / ContourM);
                if (map.Ground[cell] is not (SurfaceKind.Ocean or SurfaceKind.Lava) && (line != Math.Floor(Height(x + 1, y) / ContourM) || line != Math.Floor(Height(x, y + 1) / ContourM)))
                    colour *= 0.8f;
                colour = Vector3.Clamp(colour * light, Vector3.Zero, Vector3.One) * 255;
                pixels[(height - 1 - y) * width + x] = (uint)colour.X << 24 | (uint)colour.Y << 16 | (uint)colour.Z << 8 | 255;
            }
        });
        return pixels;
    }
}
