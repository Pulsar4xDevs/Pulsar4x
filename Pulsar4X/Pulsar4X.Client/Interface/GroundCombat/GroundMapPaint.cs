using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;

namespace Pulsar4X.Client;

/// <summary>
/// The colours of a battle's ground at any place, without the light: its kind, woods and rocks, water with its banks, roads, bridges and fords. The
/// flat map and the 3D view both paint with it, so that they show the same field. The cells are 50 m wide; here their edges are frayed, and roads and
/// shores are smooth lines through them.
/// </summary>
internal sealed class GroundMapPaint
{
    const float DarkestM = 16;
    static readonly Vector3 _shallow = new(0.31f, 0.56f, 0.62f), _deep = new(0.05f, 0.15f, 0.29f);
    static readonly Vector3 _wood = new(0.10f, 0.20f, 0.09f), _road = new(0.74f, 0.64f, 0.47f), _roadEdge = new(0.20f, 0.17f, 0.13f), _deck = new(0.83f, 0.81f, 0.77f), _deckEdge = new(0.08f, 0.08f, 0.09f);

    readonly GroundMapView _map;
    readonly float _cellM;
    /// <summary>1 for water and lava, 0 for land; and 1 for fords.</summary>
    readonly float[] _wet, _ford;
    /// <summary>By cell, how dark its water is: 0 for shallows, 1 for the deepest. Null when the map tells of no depths.</summary>
    readonly float[]? _dark;
    readonly Vector3 _sand;
    /// <summary>By cell, the line of the road through it, as points one after another in several strands.</summary>
    readonly Vector2[][][] _strands;
    readonly bool[] _nearWay;

    public GroundMapPaint(GroundMapView map)
    {
        _map = map;
        _cellM = (float)map.CellM;
        _wet = map.Ground.Select(g => g is SurfaceKind.Ocean or SurfaceKind.Lava ? 1f : 0f).ToArray();
        _ford = Enumerable.Range(0, map.Ground.Length).Select(c => map.WayAt(c) == GroundWay.Ford ? 1f : 0f).ToArray();
        // The first metres tell most: a vessel cares for those.
        if (map.WaterDepthM.Length == map.Ground.Length)
            _dark = map.WaterDepthM.Select(d => MathF.Sqrt(Math.Clamp(d / DarkestM, 0, 1))).ToArray();
        // Yellow in a desert, mud and shingle on green ground, and dark dust or ash where there is nothing but rock.
        var most = map.Ground.GroupBy(g => g).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstOrDefault();
        _sand = most == SurfaceKind.Sand ? GroundMapRaster.Colour(SurfaceKind.Sand) : most == SurfaceKind.Lowland ? new(0.60f, 0.53f, 0.37f) : new(0.43f, 0.39f, 0.33f);
        _strands = Strands();
        _nearWay = new bool[map.Ground.Length];
        for (int cell = 0; cell < _nearWay.Length; cell++)
            _nearWay[cell] = Square(cell).Any(c => _strands[c].Length > 0);
    }

    bool Drives(int cell) => _map.WayAt(cell) is GroundWay.Road or GroundWay.Bridge;

    IEnumerable<int> Square(int cell)
    {
        int column = cell % _map.Columns, row = cell / _map.Columns;
        for (int r = Math.Max(0, row - 1); r <= Math.Min(_map.Rows - 1, row + 1); r++)
            for (int c = Math.Max(0, column - 1); c <= Math.Min(_map.Columns - 1, column + 1); c++)
                yield return r * _map.Columns + c;
    }

    /// <summary>The road's line through each cell: a curve from one neighbour to the other, or arms that meet where there are more.</summary>
    Vector2[][][] Strands()
    {
        int columns = _map.Columns, cells = _map.Ground.Length;
        var strands = new Vector2[cells][][];
        Array.Fill(strands, Array.Empty<Vector2[]>());
        var links = new Dictionary<int, List<int>>();
        for (int cell = 0; cell < cells; cell++)
            if (Drives(cell))
                // Aslant only where there is no way round the corner.
                links[cell] = Square(cell).Where(o => o != cell && Drives(o) && (o % columns == cell % columns || o / columns == cell / columns
                    || !Drives(cell / columns * columns + o % columns) && !Drives(o / columns * columns + cell % columns))).ToList();
        var middles = links.Keys.ToDictionary(c => c, c => new Vector2(c % columns + 0.5f, c / columns + 0.5f) * _cellM);
        // The steps of the cells smoothed away.
        for (int pass = 0; pass < 3; pass++)
        {
            var before = new Dictionary<int, Vector2>(middles);
            foreach (var (cell, others) in links)
                if (others.Count == 2 && _map.WayAt(cell) == GroundWay.Road)
                    middles[cell] = 0.5f * before[cell] + 0.25f * (before[others[0]] + before[others[1]]);
        }
        foreach (var (cell, others) in links)
        {
            var at = middles[cell];
            var arms = others.Select(o => (at + middles[o]) / 2).ToList();
            if (arms.Count == 1)
            {
                // On to the edge of the map.
                var on = at + (at - arms[0]) * 2;
                arms.Add(Vector2.Clamp(on, Vector2.Zero, new Vector2((float)_map.LengthM, (float)_map.WidthM)));
            }
            strands[cell] = arms.Count == 2
                ? new[] { Enumerable.Range(0, 7).Select(i => i / 6f).Select(t => (1 - t) * (1 - t) * arms[0] + 2 * t * (1 - t) * at + t * t * arms[1]).ToArray() }
                : arms.Select(arm => new[] { arm, at }).ToArray();
        }
        return strands;
    }

    /// <summary>The line of the road through a cell, as <see cref="Road"/> goes by: strands of points, metres on the map. None without a road.</summary>
    public Vector2[][] StrandsOf(int cell) => _strands[cell];

    /// <summary>The strands of a cell on which there is a bridge, else none.</summary>
    public IEnumerable<Vector2[]> Decks(int cell) => _map.WayAt(cell) == GroundWay.Bridge ? _strands[cell] : Array.Empty<Vector2[]>();

    int CellAt(float east, float north) => Math.Clamp((int)(north / _cellM), 0, _map.Rows - 1) * _map.Columns + Math.Clamp((int)(east / _cellM), 0, _map.Columns - 1);

    /// <summary>How far the middle of the nearest road is, whether that is a bridge there, and how far along its line. Far when there is none in the next cell.</summary>
    public (float Off, bool Bridge, float Along) Road(float east, float north)
    {
        (float Off, bool Bridge, float Along) found = (1e6f, false, 0);
        int own = CellAt(east, north);
        if (!_nearWay[own])
            return found;
        var p = new Vector2(east, north);
        int column = own % _map.Columns, row = own / _map.Columns;
        for (int r = Math.Max(0, row - 1); r <= Math.Min(_map.Rows - 1, row + 1); r++)
            for (int c = Math.Max(0, column - 1); c <= Math.Min(_map.Columns - 1, column + 1); c++)
                foreach (var strand in _strands[r * _map.Columns + c])
                {
                    float gone = 0;
                    for (int i = 1; i < strand.Length; i++)
                    {
                        Vector2 a = strand[i - 1], way = strand[i] - a;
                        float length = way.Length(), t = length < 1e-3f ? 0 : Math.Clamp(Vector2.Dot(p - a, way) / (length * length), 0, 1), off = Vector2.Distance(p, a + way * t);
                        if (off < found.Off)
                            found = (off, _map.WayAt(r * _map.Columns + c) == GroundWay.Bridge, gone + t * length);
                        gone += length;
                    }
                }
        return found;
    }

    /// <summary>A value between the middles of the cells round a place.</summary>
    public float Between(float[] values, float east, float north)
    {
        float column = Math.Clamp(east / _cellM - 0.5f, 0, _map.Columns - 1), row = Math.Clamp(north / _cellM - 0.5f, 0, _map.Rows - 1);
        int c = (int)column, r = (int)row, c2 = Math.Min(c + 1, _map.Columns - 1), r2 = Math.Min(r + 1, _map.Rows - 1);
        float u = column - c, v = row - r;
        return (values[r * _map.Columns + c] * (1 - u) + values[r * _map.Columns + c2] * u) * (1 - v) + (values[r2 * _map.Columns + c] * (1 - u) + values[r2 * _map.Columns + c2] * u) * v;
    }

    /// <summary>The same with more of the cells round a place in it, so that a line at half the way between two values has no corners.</summary>
    float Rounded(float[] values, float east, float north)
    {
        float column = east / _cellM - 0.5f, row = north / _cellM - 0.5f;
        int c = (int)MathF.Round(column), r = (int)MathF.Round(row);
        float u = column - c, v = row - r, sum = 0;
        static float Share(float off, int side) => side == 0 ? 0.75f - off * off : 0.5f * (0.5f + side * off) * (0.5f + side * off);
        for (int j = -1; j <= 1; j++)
            for (int i = -1; i <= 1; i++)
                sum += Share(u, i) * Share(v, j) * values[Math.Clamp(r + j, 0, _map.Rows - 1) * _map.Columns + Math.Clamp(c + i, 0, _map.Columns - 1)];
        return sum;
    }

    /// <summary>The same place in the same cell or the one next to it: the edges of the cells are frayed.</summary>
    int Frayed(float east, float north)
    {
        float by = _cellM * 1.1f;
        return CellAt(east + (GroundRelief.Noise(east / 34, north / 34, 1) + 0.4f * GroundRelief.Noise(east / 9, north / 9, 6) - 0.7f) * by,
            north + (GroundRelief.Noise(east / 34, north / 34, 2) + 0.4f * GroundRelief.Noise(east / 9, north / 9, 7) - 0.7f) * by);
    }

    /// <summary>The colour at a place.</summary>
    /// <param name="roadM">Half the width that a road is drawn with.</param>
    public Vector3 At(float east, float north, float roadM)
    {
        Vector3 ground = Ground(east, north), colour = ground;
        var (off, bridge, along) = Road(east, north);
        float wide = bridge ? 1.25f * roadM : roadM, rim = 0.7f * roadM;
        if (off < wide + rim)
        {
            var top = bridge ? _deck * (along % 12 < 2.5f ? 0.8f : 1) : _road * (0.92f + 0.16f * GroundRelief.Noise(east / 14, north / 14, 9));
            colour = Vector3.Lerp(top, bridge ? _deckEdge : Vector3.Lerp(colour, _roadEdge, 0.75f), Math.Clamp((off - wide) / (0.45f * roadM) + 0.5f, 0, 1));
            if (!bridge && off > wide + 0.5f * rim)
                colour = Vector3.Lerp(colour, ground, (off - wide - 0.5f * rim) / (0.5f * rim));
        }
        return colour;
    }

    /// <summary>How wet a place is: water is drawn over <see cref="WaterFrom"/>, so that the shores are smooth curves through the cells.</summary>
    public float Wetness(float east, float north) => Rounded(_wet, east, north) + 0.08f * (GroundRelief.Noise(east / 26, north / 26, 8) - 0.5f);

    /// <summary>The <see cref="Wetness"/> from which a place is water.</summary>
    public const float WaterFrom = 0.45f;

    /// <summary>The colour of the ground at a place, without its roads.</summary>
    public Vector3 Ground(float east, float north)
    {
        float wet = Wetness(east, north);
        int own = CellAt(east, north);
        return wet > WaterFrom ? Water(own, east, north, wet) : Land(own, east, north, wet);
    }

    Vector3 Water(int own, float east, float north, float wet)
    {
        bool lava = Square(own).Any(c => _map.Ground[c] == SurfaceKind.Lava);
        if (lava)
        {
            // Dark skin on it, torn open here and there.
            float torn = MathF.Abs(GroundRelief.Noise(east / 42, north / 42, 10) - 0.5f) + 0.5f * MathF.Abs(GroundRelief.Noise(east / 15, north / 15, 11) - 0.5f);
            return Vector3.Lerp(new(1.0f, 0.62f, 0.16f), new(0.62f, 0.16f, 0.04f), Math.Clamp(torn * 4.5f, 0, 1)) * (wet < 0.56f ? 0.6f : 1);
        }
        float deep = Math.Clamp((wet - 0.45f) / 0.5f, 0, 1);
        var water = (_dark != null ? Vector3.Lerp(_shallow, _deep, Rounded(_dark, east, north)) : Vector3.Lerp(new(0.24f, 0.46f, 0.56f), GroundMapRaster.Colour(SurfaceKind.Ocean), deep)) * (0.95f + 0.1f * GroundRelief.Noise(east / 40, north / 12, 12));
        if (wet < 0.52f)
            water = Vector3.Lerp(water, new(0.66f, 0.76f, 0.76f), 0.55f);
        // Shallow, with stones and gravel banks that show.
        float ford = Math.Clamp((Rounded(_ford, east, north) - 0.3f) / 0.15f, 0, 1);
        if (ford > 0)
            water = Vector3.Lerp(water, Vector3.Lerp(new(0.42f, 0.62f, 0.64f), new(0.86f, 0.82f, 0.68f), GroundRelief.Noise(east / 15, north / 15, 13) > 0.5f ? 0.95f : 0.1f), ford);
        return water;
    }

    Vector3 Land(int own, float east, float north, float wet)
    {
        int cell = Frayed(east, north);
        var kind = _wet[cell] == 0 ? _map.Ground[cell] : _wet[own] == 0 ? _map.Ground[own] : SurfaceKind.Sand;
        float broad = GroundRelief.Noise(east / 160, north / 160, 3), fine = GroundRelief.Noise(east / 30, north / 30, 4), grain = GroundRelief.Noise(east / 9, north / 9, 5);
        var colour = (kind == SurfaceKind.Sand ? _sand : GroundMapRaster.Colour(kind)) * (0.84f + 0.16f * broad + 0.12f * fine + 0.08f * grain);
        colour *= kind switch
        {
            // Ripples.
            SurfaceKind.Sand => 1 + 0.07f * MathF.Sin((east + 0.4f * north + 90 * GroundRelief.Noise(east / 210, north / 210, 14)) / 6.5f),
            // Cracks and ledges.
            SurfaceKind.Rock => MathF.Abs(GroundRelief.Noise(east / 38, north / 38, 15) - 0.5f) < 0.045f ? 0.66f : 0.88f + 0.3f * GroundRelief.Noise(east / 19, north / 19, 16),
            SurfaceKind.Regolith => grain > 0.74f ? 0.82f : 1,
            SurfaceKind.Ice => 0.97f + 0.07f * GroundRelief.Noise(east / 120, north / 18, 17),
            // Cracked where it is thin.
            SurfaceKind.SeaIce => MathF.Abs(GroundRelief.Noise(east / 95, north / 95, 18) - 0.5f) < 0.014f ? 1.3f : 1,
            _ => 1,
        };
        // Damp by the water.
        if (wet > 0.08f)
            colour *= 1 - 0.55f * Math.Min(wet, 0.45f);
        float cover = Math.Clamp(Between(_map.Cover, east, north) + 0.16f * (fine - 0.5f), 0, 1);
        if (kind == SurfaceKind.Lowland)
        {
            // Crowns close together where the woods are thick, and a clear edge.
            float woods = Math.Clamp((cover - 0.20f) / 0.10f, 0, 1);
            colour = Vector3.Lerp(colour, _wood * (0.75f + 0.75f * GroundRelief.Noise(east / 13, north / 13, 19)), woods * (0.78f + 0.2f * cover));
        }
        else if (cover > 0.12f && GroundRelief.Noise(east / 12, north / 12, 20) < 0.25f + 0.6f * cover)
            colour *= 0.58f;
        return colour;
    }
}
