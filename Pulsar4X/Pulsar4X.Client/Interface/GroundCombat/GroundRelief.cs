using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;

namespace Pulsar4X.Client;

/// <summary>
/// The ground of a battle in 3D: its height at any place, a mesh with woods and rocks on it, and a picture to lay over that. Heights are
/// from the lowest place, and <see cref="Steeper"/> times what they are, or a ridge of 40 m would not be seen on a field of 6 km.
/// </summary>
public sealed class GroundRelief
{
    public const float Steeper = 4;
    /// <summary>Pixels of the picture along a cell's side, and the mesh's squares along it.</summary>
    const int Texels = 12, Squares = 2;
    static readonly Vector3 _sun = Vector3.Normalize(new Vector3(-1, 1, 1.1f));

    readonly GroundMapView _map;
    readonly float _lowest, _cellM;

    public float LengthM { get; }
    public float WidthM { get; }

    /// <summary>How light a face is that points this way.</summary>
    public static float Light(Vector3 normal) => 0.48f + 0.62f * MathF.Max(0, Vector3.Dot(normal, _sun));

    public GroundRelief(GroundMapView map)
    {
        _map = map;
        _cellM = (float)map.CellM;
        LengthM = (float)map.LengthM;
        WidthM = (float)map.WidthM;
        _lowest = float.MaxValue;
        foreach (float height in map.HeightM)
            _lowest = MathF.Min(_lowest, height);
        if (map.HeightM.Length == 0)
            _lowest = 0;
    }

    /// <summary>The height at a place, a smooth surface through the middles of the cells. Off the map it is that of the edge.</summary>
    public float HeightAt(float x, float y)
    {
        if (_map.HeightM.Length == 0)
            return 0;
        float column = Math.Clamp(x / _cellM - 0.5f, 0, _map.Columns - 1), row = Math.Clamp(y / _cellM - 0.5f, 0, _map.Rows - 1);
        int c = (int)column, r = (int)row;
        float u = column - c, v = row - r;
        if (c > 0 && r > 0 && c + 2 < _map.Columns && r + 2 < _map.Rows)
        {
            // Away from the edges, where nearly all of it is.
            float Row(ReadOnlySpan<float> cells) => Curve(cells[0], cells[1], cells[2], cells[3], u);
            int first = (r - 1) * _map.Columns + c - 1;
            var heights = _map.HeightM;
            return (Curve(Row(heights.AsSpan(first, 4)), Row(heights.AsSpan(first + _map.Columns, 4)), Row(heights.AsSpan(first + 2 * _map.Columns, 4)), Row(heights.AsSpan(first + 3 * _map.Columns, 4)), v) - _lowest) * Steeper;
        }
        float Along(int at) => Curve(Cell(c - 1, at), Cell(c, at), Cell(c + 1, at), Cell(c + 2, at), u);
        return (Curve(Along(r - 1), Along(r), Along(r + 1), Along(r + 2), v) - _lowest) * Steeper;
    }

    float Cell(int column, int row) => _map.HeightM[Math.Clamp(row, 0, _map.Rows - 1) * _map.Columns + Math.Clamp(column, 0, _map.Columns - 1)];

    /// <summary>Through b and c, with the slopes that their neighbours give.</summary>
    static float Curve(float a, float b, float c, float d, float t) => b + 0.5f * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));

    public Vector3 On(float x, float y, float above = 0) => new(x, y, HeightAt(x, y) + above);

    /// <summary>Which way the ground faces, over a stretch of this many metres.</summary>
    public Vector3 Normal(float x, float y, float over)
        => Vector3.Normalize(new Vector3(HeightAt(x - over, y) - HeightAt(x + over, y), HeightAt(x, y - over) - HeightAt(x, y + over), 2 * over));

    /// <summary>A number from 0 to 1 that is always the same for the same place in a list.</summary>
    internal static float Chance(int n, int salt = 0)
    {
        uint h = (uint)n * 374761393u + (uint)salt * 668265263u;
        h = (h ^ h >> 13) * 1274126177u;
        return ((h ^ h >> 16) & 0xFFFFFF) / (float)0x1000000;
    }

    internal static float Noise(float x, float y, int salt)
    {
        int c = (int)MathF.Floor(x), r = (int)MathF.Floor(y);
        float u = x - c, v = y - r;
        (u, v) = (u * u * (3 - 2 * u), v * v * (3 - 2 * v));
        float At(int i, int j) => Chance(j * 7919 + i, salt);
        return (At(c, r) * (1 - u) + At(c + 1, r) * u) * (1 - v) + (At(c, r + 1) * (1 - u) + At(c + 1, r + 1) * u) * v;
    }

    /// <summary>The picture of the ground, south at the top: its kind, cover, trenches, craters, contours of 10 m and a grid of 1 km, in the sun.</summary>
    public (Vector3[] Colours, int Width, int Height) Picture()
    {
        int width = _map.Columns * Texels, height = _map.Rows * Texels;
        float texel = (float)_map.CellM / Texels, cellM = (float)_map.CellM;
        var heights = new float[width * height];
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
                heights[y * width + x] = HeightAt((x + 0.5f) * texel, (y + 0.5f) * texel);
        });
        var colours = new Vector3[width * height];
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                float Height(int i, int j) => heights[Math.Clamp(j, 0, height - 1) * width + Math.Clamp(i, 0, width - 1)];
                float east = (x + 0.5f) * texel, north = (y + 0.5f) * texel;
                // The edges of the cells are frayed.
                float frayed = cellM * 0.9f;
                int column = Math.Clamp((int)((east + (Noise(east / 23, north / 23, 1) - 0.5f) * frayed) / cellM), 0, _map.Columns - 1);
                int row = Math.Clamp((int)((north + (Noise(east / 23, north / 23, 2) - 0.5f) * frayed) / cellM), 0, _map.Rows - 1);
                int cell = row * _map.Columns + column;
                var colour = GroundMapRaster.Colour(_map.Ground[cell]) * 1.12f;
                colour *= 0.82f + 0.22f * Noise(east / 160, north / 160, 3) + 0.14f * Noise(east / 30, north / 30, 4) + 0.08f * Noise(east / 7, north / 7, 5);
                float cover = Math.Clamp(_map.Cover[cell], 0, 1);
                colour = Vector3.Lerp(colour, Wooded(_map.Ground[cell]) ? new Vector3(0.13f, 0.20f, 0.10f) : colour * 0.62f, MathF.Min(1, cover * 1.1f));
                int own = Math.Min(_map.Rows - 1, (int)(north / cellM)) * _map.Columns + Math.Min(_map.Columns - 1, (int)(east / cellM));
                if (_map.Trench[own] > 0)
                {
                    // A line that zigzags through the cell to those north and south of it, with the earth thrown up on both sides.
                    float off = MathF.Abs(east / cellM % 1 - 0.5f + 0.2f * (MathF.Abs(north / cellM * 4 % 2 - 1) - 0.5f)) * cellM;
                    colour = Vector3.Lerp(new Vector3(0.52f, 0.40f, 0.26f), colour, Math.Clamp((off - 8) / 3, 0, 1));
                    colour = Vector3.Lerp(new Vector3(0.13f, 0.10f, 0.07f), colour, Math.Clamp((off - 2.5f) / 2.5f, 0, 1));
                }
                for (int hole = Math.Min(3, _map.Craters[cell]) - 1; hole >= 0; hole--)
                {
                    float off = Vector2.Distance(new Vector2(east, north), new Vector2(column + 0.2f + 0.6f * Chance(cell, hole), row + 0.2f + 0.6f * Chance(cell, hole + 9)) * cellM);
                    if (off < 13)
                        colour *= off < 9 ? 0.4f : 0.7f;
                }
                float here = heights[y * width + x];
                var normal = Vector3.Normalize(new Vector3(Height(x - 1, y) - Height(x + 1, y), Height(x, y - 1) - Height(x, y + 1), 2 * texel));
                // As wide everywhere, however steep it is.
                float lines = here / Steeper / (float)GroundMapRaster.ContourM, rise = MathF.Sqrt(1 / (normal.Z * normal.Z) - 1) * texel / Steeper / (float)GroundMapRaster.ContourM;
                colour *= 1 - 0.3f * Math.Clamp(1.6f - MathF.Abs(lines - MathF.Round(lines)) / MathF.Max(rise, 0.004f), 0, 1);
                if (x > 1 && y > 1 && (east % 1000 < 1.5f * texel || north % 1000 < 1.5f * texel))
                    colour = Vector3.Lerp(colour, new Vector3(0.85f, 0.9f, 1), 0.16f);
                colours[y * width + x] = Vector3.Clamp(colour * Light(normal) * 1.08f, Vector3.Zero, Vector3.One);
            }
        });
        return (colours, width, height);
    }

    static bool Wooded(SurfaceKind kind) => kind == SurfaceKind.Lowland;

    /// <summary>The corners of the ground's mesh, row by row from the south.</summary>
    public (Vector3[] Corners, int Columns, int Rows) Mesh()
    {
        int columns = _map.Columns * Squares + 1, rows = _map.Rows * Squares + 1;
        float side = (float)_map.CellM / Squares;
        var corners = new Vector3[columns * rows];
        Parallel.For(0, rows, r =>
        {
            for (int c = 0; c < columns; c++)
                corners[r * columns + c] = On(c * side, r * side);
        });
        return (corners, columns, rows);
    }

    /// <summary>What stands on the ground where there is cover, trees or rocks, and the wrecks that lay there before. Also the cut edges of the ground.</summary>
    /// <param name="oldWrecks">By cell, how many wrecks to draw.</param>
    public List<(Vector3 A, Vector3 B, Vector3 C, Vector3 Colour)> Things(int[] oldWrecks)
    {
        var faces = new List<(Vector3, Vector3, Vector3, Vector3)>();
        float cellM = (float)_map.CellM;
        for (int cell = 0; cell < _map.Cover.Length; cell++)
        {
            Vector2 corner = new Vector2(cell % _map.Columns, cell / _map.Columns) * cellM;
            int count = (int)(_map.Cover[cell] * 4.2f + Chance(cell, 20) * 0.9f);
            for (int i = 0; i < count && _map.Cover[cell] > 0.08f; i++)
            {
                var at = corner + new Vector2(Chance(cell, 21 + i), Chance(cell, 31 + i)) * cellM;
                float size = 0.75f + 0.6f * Chance(cell, 41 + i), turn = Chance(cell, 51 + i) * MathF.Tau;
                if (Wooded(_map.Ground[cell]))
                    Cone(faces, On(at.X, at.Y), 8.5f * size, 27 * size, 6, turn, Vector3.Lerp(new(0.13f, 0.27f, 0.12f), new(0.24f, 0.34f, 0.13f), Chance(cell, 61 + i)));
                else
                    Cone(faces, On(at.X, at.Y, -2), 11 * size, 11 * size, 4 + i % 2, turn, GroundMapRaster.Colour(_map.Ground[cell]) * (0.75f + 0.3f * Chance(cell, 61 + i)));
            }
            for (int i = 0; i < Math.Min(4, oldWrecks[cell]); i++)
            {
                var at = corner + new Vector2(0.2f + 0.6f * Chance(cell, 71 + i), 0.2f + 0.6f * Chance(cell, 81 + i)) * cellM;
                foreach (var face in GroundModel3D.Wreck.Faces)
                {
                    Vector3 Placed(Vector3 p) => On(at.X, at.Y) + Vector3.Transform(p, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, Chance(cell, 91 + i) * MathF.Tau)) * 3;
                    faces.Add((Placed(face.A), Placed(face.B), Placed(face.C), new Vector3(0.13f, 0.11f, 0.10f) * Light(face.Normal)));
                }
            }
        }
        Edges(faces);
        return faces;
    }

    static void Cone(List<(Vector3, Vector3, Vector3, Vector3)> faces, Vector3 foot, float radius, float height, int sides, float turn, Vector3 colour)
    {
        Vector3 Corner(int i) => foot + radius * new Vector3(MathF.Cos(turn + i * MathF.Tau / sides), MathF.Sin(turn + i * MathF.Tau / sides), 0);
        var top = foot + new Vector3(0, 0, height);
        for (int i = 0; i < sides; i++)
        {
            Vector3 a = Corner(i), b = Corner(i + 1);
            faces.Add((a, b, top, colour * Light(Vector3.Normalize(Vector3.Cross(b - a, top - a))) * 1.1f));
        }
    }

    /// <summary>The sides of the piece of ground, cut straight down.</summary>
    void Edges(List<(Vector3, Vector3, Vector3, Vector3)> faces)
    {
        float step = (float)_map.CellM / Squares, foot = -0.012f * LengthM;
        void Side(Vector2 from, Vector2 to)
        {
            int parts = (int)MathF.Round(Vector2.Distance(from, to) / step);
            var way = (to - from) / MathF.Max(1, parts);
            float light = Light(new Vector3(Vector2.Normalize(new Vector2(way.Y, -way.X)), 0));
            for (int i = 0; i < parts; i++)
            {
                Vector2 a = from + way * i, b = from + way * (i + 1);
                Vector3 upA = On(a.X, a.Y), upB = On(b.X, b.Y);
                for (int layer = 0; layer < 3; layer++)
                {
                    float top = layer / 3f, bottom = (layer + 1) / 3f;
                    Vector3 At(Vector3 up, float share) => up with { Z = up.Z + (foot - up.Z) * share };
                    var colour = new Vector3(0.33f, 0.26f, 0.20f) * (light * (1 - 0.24f * layer));
                    faces.Add((At(upA, bottom), At(upB, bottom), At(upB, top), colour));
                    faces.Add((At(upA, bottom), At(upB, top), At(upA, top), colour));
                }
            }
        }
        Vector2 sw = Vector2.Zero, se = new(LengthM, 0), ne = new(LengthM, WidthM), nw = new(0, WidthM);
        Side(sw, se);
        Side(se, ne);
        Side(ne, nw);
        Side(nw, sw);
    }
}
