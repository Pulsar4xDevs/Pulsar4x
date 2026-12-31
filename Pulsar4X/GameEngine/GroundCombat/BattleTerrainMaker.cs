using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Makes the ground of a battle from the body and the place alone, in this order: hills and craters, the high ground of the objective, a river
/// or a lake, zones of ground, woods and rocks, roads with bridges, fords. The body's surface has nothing smaller than some 100 km, so it only
/// says what climate the site has. All chances come from the seed of the place. For a landing the sea takes the place of rivers and lakes.
/// </summary>
internal sealed class BattleTerrainMaker
{
    enum Climate
    {
        Temperate,
        /// <summary>Frozen, but not so cold that nothing grows in the valleys.</summary>
        Tundra,
        Ice,
        SeaIce,
        Desert,
        /// <summary>Bare rock and gravel under some air.</summary>
        Barren,
        Airless,
        Volcanic,
    }

    enum Landform { Rolling, Ridges, Mesas, Dunes }

    /// <summary>Water stays this far from the objective.</summary>
    const double DryRoundCrestM = 430;
    /// <summary>Land that water cuts off and that has fewer cells than this is flooded. More gets a crossing.</summary>
    const int SmallestIsland = 60;

    readonly BodySurface _surface;
    readonly BattleTerrainRulesBlueprint _rules;
    readonly Pcg32Random _random;
    readonly SphereNoise _noise;
    readonly SurfaceSample _site;
    readonly Climate _climate;
    /// <summary>Things grow here.</summary>
    readonly bool _green;
    /// <summary>Between 0 and 1, by the body's tectonics and size and by chance.</summary>
    readonly double _rugged;
    readonly int _columns, _rows, _cells;
    readonly double _length, _width;

    readonly double[] _height, _steep;
    readonly SurfaceKind[] _ground;
    readonly float[] _cover;
    readonly GroundWay[] _ways;
    /// <summary>How far a cell is from water, and how much of a crater's rim it is, 0 to 1.</summary>
    readonly double[] _shore, _rim;
    /// <summary>The side of the objective where the sea is, or null for a battle inland.</summary>
    readonly double? _seaDeg;
    /// <summary>How deep the water is, but for fords.</summary>
    readonly double[] _deep;
    /// <summary>For how deep the water is alone: a place keeps the ground that it had before its water had a depth.</summary>
    readonly Pcg32Random _depths;
    Vec2d _crest;
    /// <summary>Which water each cell is under (see <see cref="Features"/>), and which water the one being sunk now is.</summary>
    readonly TerrainWater[] _water;
    TerrainWater _sinking;
    readonly List<TerrainRiver> _rivers = new();
    readonly List<List<int>> _roads = new();

    /// <param name="sizeM">For a field of this length and width instead of that in the rules, as <paramref name="squareM"/>.</param>
    public BattleTerrainMaker(BodySurface surface, double latitudeDeg, double longitudeDeg, GroundClashRulesBlueprint rules, double? seaDeg = null, double? squareM = null,
        (double LengthM, double WidthM)? sizeM = null)
    {
        (_surface, _rules, _seaDeg) = (surface, rules.Terrain, seaDeg);
        // In hundredths of a degree. 180 west is 180 east.
        long north = (long)Math.Round(latitudeDeg * 100), east = (((long)Math.Round(longitudeDeg * 100) + 18000) % 36000 + 36000) % 36000 - 18000;
        ulong seed = SeedTree.Derive(SeedTree.Derive(SeedTree.Derive(SeedTree.Root(surface.Params.Seed), "battle-terrain", 0), "latitude", north), "longitude", east);
        _random = new Pcg32Random(seed);
        _noise = new SphereNoise((int)_random.NextUInt());
        _depths = new Pcg32Random(SeedTree.Derive(seed, "water-depth", 0));

        _columns = (int)Math.Round((sizeM?.LengthM ?? squareM ?? _rules.LengthM) / _rules.CellM);
        _rows = (int)Math.Round((sizeM?.WidthM ?? squareM ?? _rules.WidthM) / _rules.CellM);
        _cells = _columns * _rows;
        (_length, _width) = (_columns * _rules.CellM, _rows * _rules.CellM);
        (_height, _steep, _shore, _rim, _deep) = (new double[_cells], new double[_cells], new double[_cells], new double[_cells], new double[_cells]);
        (_ground, _cover, _ways, _water) = (new SurfaceKind[_cells], new float[_cells], new GroundWay[_cells], new TerrainWater[_cells]);
        Array.Fill(_shore, 1e6);

        var p = surface.Params;
        double latitude = north / 100.0;
        _site = surface.Sample(latitude, east / 100.0);
        double tempC = surface.TemperatureC(Math.Sin(latitude * Math.PI / 180)) - (p.PressureAtm > 0.05 ? BodySurface.LapseRateCPerKm * Math.Max(0, _site.HeightM) / 1000 : 0);
        _green = p.HydroExtentPercent > 0 && p.PressureAtm > 0.3 && tempC is > -20 and < 38;
        _climate = _site.Kind == SurfaceKind.Lava || p.SurfaceTempC > 400 && p.Tectonics > 0.6 ? Climate.Volcanic
            : p.Style == SurfaceStyle.Small || p.PressureAtm < 0.003 ? Climate.Airless
            : _site.Kind == SurfaceKind.SeaIce ? Climate.SeaIce
            : _site.Kind == SurfaceKind.Ice ? _green ? Climate.Tundra : Climate.Ice
            // Whoever fights at sea does so on the shore nearest to it.
            : _site.Kind == SurfaceKind.Lowland || _site.Kind == SurfaceKind.Ocean && _green ? Climate.Temperate
            : _site.Kind == SurfaceKind.Sand ? Climate.Desert
            : Climate.Barren;
        _rugged = Math.Clamp(0.15 + 0.45 * p.Tectonics + 0.25 * (1 - p.RadiusM / 6.4e6) + 0.3 * _random.NextDouble(), 0, 1);
    }

    double Between(double[] range) => range[0] + (range[1] - range[0]) * _random.NextDouble();
    double Between(double least, double most) => least + (most - least) * _random.NextDouble();
    Vec2d Middle(int cell) => new((cell % _columns + 0.5) * _rules.CellM, (cell / _columns + 0.5) * _rules.CellM);
    int CellAt(Vec2d p) => Math.Clamp((int)(p.Y / _rules.CellM), 0, _rows - 1) * _columns + Math.Clamp((int)(p.X / _rules.CellM), 0, _columns - 1);
    static double Smooth(double share) => Math.Clamp(share, 0, 1) is var t ? t * t * (3 - 2 * t) : 0;
    static Vec2d Turned(Vec2d p, double by) => new(p.X * Math.Cos(by) + p.Y * Math.Sin(by), p.Y * Math.Cos(by) - p.X * Math.Sin(by));

    static readonly (double Cos, double Sin)[] _turns = Enumerable.Range(0, 20).Select(layer => (Math.Cos(0.5 + 1.7 * layer), Math.Sin(0.5 + 1.7 * layer))).ToArray();

    /// <summary>
    /// Noise of about -1 to 1 with waves of this length. Each layer is another cut through it, turned another way and somewhat warped, or the straight
    /// lines of the noise's own grid would show as straight edges of woods and rock.
    /// </summary>
    double Noise(Vec2d at, double waveM, int octaves, int layer)
    {
        var (cos, sin) = _turns[layer];
        var p = new Vec2d(at.X * cos + at.Y * sin, at.Y * cos - at.X * sin) * (1 / waveM);
        double z = 7.31 * layer + 0.5;
        return _noise.Fbm(p.X + 0.35 * _noise.Noise(p.X * 1.3 + 40.2, p.Y * 1.3, z), p.Y + 0.35 * _noise.Noise(p.X * 1.3, p.Y * 1.3 + 71.7, z), z, octaves);
    }

    public BattleTerrain Make()
    {
        Hills();
        if (_climate == Climate.Airless || _surface.Params.PressureAtm < 0.1)
            Craters();
        RaiseCrest();
        var river = _seaDeg == null ? Water() : null;
        if (_seaDeg is { } sea)
            Sea(sea * Math.PI / 180);
        for (int cell = 0; cell < _cells; cell++)
            _steep[cell] = SteepnessAt(cell);
        Zones();
        Growth();
        if (_seaDeg != null)
            Beach();
        Roads();
        if (river != null)
            Fords(river);
        JoinTheLand();

        var terrain = new BattleTerrain
        {
            CellM = _rules.CellM, Columns = _columns, Rows = _rows, HeightM = new float[_cells], Ground = _ground, RegolithM = new float[_cells], Cover = _cover,
            ObstacleM = new float[_cells], Trench = new float[_cells], Wrecks = new int[_cells], Craters = new int[_cells], Ways = _ways, CrestM = _crest, WaterDepthM = new float[_cells],
        };
        double depth = Loose(_site.Kind) > 0 ? _site.RegolithDepthM / Loose(_site.Kind) : BodySurface.ThickAirSoilM;
        for (int cell = 0; cell < _cells; cell++)
        {
            if (_ways[cell] != GroundWay.None || Wet(cell))
                _cover[cell] = 0;
            terrain.HeightM[cell] = (float)(Math.Max(0, _site.HeightM) + _height[cell]);
            terrain.RegolithM[cell] = Wet(cell) ? 0 : (float)(depth * Loose(_ground[cell]));
            terrain.ObstacleM[cell] = _cover[cell] >= _rules.BlockingCoverShare ? (float)_rules.CoverHeightM : 0;
            if (_ground[cell] == SurfaceKind.Ocean)
                terrain.WaterDepthM[cell] = (float)(_ways[cell] == GroundWay.Ford ? _rules.FordDepthM[0] + (_rules.FordDepthM[1] - _rules.FordDepthM[0]) * _depths.NextDouble() : _deep[cell]);
        }
        return terrain;
    }

    /// <summary>
    /// What the making kept beside the cells (see <see cref="BattleTerrainFeatures"/>). Only after <see cref="Make"/>, which it does not change.
    /// </summary>
    public BattleTerrainFeatures Features()
    {
        var roads = new List<TerrainRoad>();
        foreach (var way in _roads)
        {
            int first = way[0], column = first % _columns, row = first / _columns;
            var start = Middle(first);
            // Where it comes in over the edge of the map.
            var from = column == 0 ? new Vec2d(0, start.Y) : column == _columns - 1 ? new Vec2d(_length, start.Y)
                : row == 0 ? new Vec2d(start.X, 0) : row == _rows - 1 ? new Vec2d(start.X, _width) : start;
            roads.Add(new TerrainRoad(way.Select(Middle).ToArray(), way.Select(c => _ways[c] == GroundWay.Bridge || Wet(c)).ToArray(), from, Middle(way[^1])));
        }
        return new BattleTerrainFeatures((TerrainWater[])_water.Clone(), _rivers.ToArray(), roads);
    }

    /// <summary>How deep the loose ground is on a kind of ground, against gravel, as on the body's surface.</summary>
    static double Loose(SurfaceKind kind) => kind switch { SurfaceKind.Lava => 0, SurfaceKind.Rock => 0.3, SurfaceKind.Ice => 0.5, SurfaceKind.Sand => 3, _ => 1 };

    /// <summary>Water or lava, also under a bridge.</summary>
    bool Wet(int cell) => _ground[cell] is SurfaceKind.Ocean or SurfaceKind.Lava;

    // ----- heights -----

    void Hills()
    {
        var forms = _climate switch
        {
            Climate.Temperate or Climate.Tundra => new[] { Landform.Rolling, Landform.Rolling, Landform.Ridges, Landform.Mesas },
            Climate.Ice or Climate.SeaIce or Climate.Airless => new[] { Landform.Rolling, Landform.Ridges },
            Climate.Desert => new[] { Landform.Dunes, Landform.Dunes, Landform.Mesas, Landform.Ridges },
            Climate.Barren => new[] { Landform.Ridges, Landform.Mesas },
            _ => new[] { Landform.Rolling, Landform.Ridges, Landform.Mesas },
        };
        var form = forms[_random.Next(forms.Length)];
        double relief = _rules.HillM[0] + (_rules.HillM[1] - _rules.HillM[0]) * _rugged;
        if (_climate == Climate.SeaIce)
            relief *= 0.3;
        double lie = Math.PI * _random.NextDouble(), wind = 2 * Math.PI * _random.NextDouble(), duneWave = Between(340, 480);
        for (int cell = 0; cell < _cells; cell++)
        {
            var at = Middle(cell);
            var along = Turned(at, lie);
            double rolling = 0.5 + 0.75 * Noise(at, 2100, 4, 1);
            double shape = form switch
            {
                // Long backs with valleys between them.
                Landform.Ridges => 1 - 1.9 * Math.Abs(Noise(new Vec2d(along.X * 0.4, along.Y), 1300, 3, 2)),
                // Flat tops, steep sides and a floor, with a second step on some.
                Landform.Mesas => Mesa(Noise(at, 1700, 4, 3)),
                _ => rolling,
            };
            double height = relief * (0.7 * shape + 0.3 * (0.5 + 0.7 * Noise(at, 1500, 3, 4))) + _rules.FoldM * Noise(at, 380, 2, 5);
            if (form == Landform.Dunes)
            {
                // Long to windward and short to leeward.
                double wave = (Turned(at, wind).X + 260 * Noise(at, 1100, 2, 6)) / duneWave, into = wave - Math.Floor(wave);
                height = 0.55 * height + 15 * (into < 0.68 ? Smooth(into / 0.68) : 1 - Smooth((into - 0.68) / 0.32)) * Smooth(0.75 + Noise(at, 1600, 2, 7));
            }
            _height[cell] = height;
        }
        static double Mesa(double noise) => 0.72 * Smooth((noise - 0.02) / 0.16) + 0.4 * Smooth((noise - 0.34) / 0.12);
    }

    void Craters()
    {
        int craters = _climate == Climate.Airless ? 16 + _random.Next(14) : 3 + _random.Next(4);
        for (int i = 0; i < craters; i++)
        {
            // Few large ones and many small ones.
            double radius = Math.Min(560, 85 * Math.Pow(1 - _random.NextDouble(), -0.62)), deep = 0.17 * radius, wall = 0.05 * radius;
            var middle = new Vec2d(_length * _random.NextDouble(), _width * _random.NextDouble());
            for (int cell = 0; cell < _cells; cell++)
            {
                double off = (Middle(cell) - middle).Length / radius;
                if (off > 2.4)
                    continue;
                _height[cell] += off < 1 ? (deep + wall) * off * off - deep : wall * Math.Exp(-(off - 1) / 0.3);
                _rim[cell] = Math.Max(_rim[cell], Math.Exp(-Math.Pow((off - 1) / 0.16, 2)));
            }
        }
    }

    /// <summary>Near the middle there is always a hill or a ridge worth fighting for, whatever the rest is like.</summary>
    void RaiseCrest()
    {
        var middle = new Vec2d(_length * Between(0.45, 0.55), _width * Between(0.42, 0.58));
        double high = Between(_rules.RidgeHeightM), halfWidth = Between(_rules.RidgeHalfWidthM) * 1.15, halfLength = Between(_rules.RidgeHalfLengthM) * Between(0.25, 0.9);
        // Across the way from west to east, or somewhat aslant.
        double turn = Math.PI / 2 + Between(-0.6, 0.6), usual = _height.Average(), bend = Between(-140, 140);
        for (int cell = 0; cell < _cells; cell++)
        {
            var off = Turned(Middle(cell) - middle, turn);
            double aside = off.Y - bend * (Math.Cos(off.X / 600) - 1) + 60 * Noise(Middle(cell), 500, 2, 8), along = off.X / halfLength;
            double share = Math.Exp(-aside * aside / (2 * halfWidth * halfWidth)) * Math.Exp(-along * along * along * along);
            _height[cell] = _height[cell] + (usual - _height[cell]) * 0.7 * share + (high + 0.2 * usual) * share;
        }
        int crest = CellAt(middle);
        for (int cell = 0; cell < _cells; cell++)
            if ((Middle(cell) - middle).Length < 300 && _height[cell] > _height[crest])
                crest = cell;
        _crest = Middle(crest);
    }

    // ----- water -----

    /// <summary>A river, a lake, both or neither. Where it is too cold they are frozen and in nobody's way; on a volcanic world they are lava.</summary>
    /// <returns>The middle of the river, when it is one that has to be crossed.</returns>
    List<Vec2d>? Water()
    {
        var p = _surface.Params;
        var kind = _climate is Climate.Tundra or Climate.Ice or Climate.SeaIce ? SurfaceKind.SeaIce : SurfaceKind.Ocean;
        double chance = p.HydroExtentPercent <= 0 || p.PressureAtm < 0.006 ? 0 : _rules.WaterChance[0] + (_rules.WaterChance[1] - _rules.WaterChance[0]) * Math.Min(1, p.HydroExtentPercent / 100);
        if (_climate is Climate.Desert or Climate.Barren)
            chance /= 3;
        if (_site.Kind == SurfaceKind.Ocean)
            chance = 1;
        if (_climate == Climate.Volcanic)
            (kind, chance) = (SurfaceKind.Lava, _rules.LavaChance);
        bool any = _random.NextDouble() < chance;
        double which = _random.NextDouble();
        if (!any)
            return null;
        var river = which < 0.75 ? River(kind) : null;
        if (which > 0.55)
            Lake(kind, river);
        return kind == SurfaceKind.SeaIce ? null : river;
    }

    List<Vec2d> River(SurfaceKind kind)
    {
        const int points = 140;
        double halfWidth = Between(_rules.RiverHalfWidthM), side = _random.Next(2) == 0 ? 1 : -1, sway = Between(130, 300), bends = Between(1, 2.1), phase = Between(0, 2 * Math.PI);
        // Mostly between one side and the objective, sometimes along the way from west to east.
        bool across = _random.NextDouble() < 0.65;
        double off = side * (across ? Between(650, 1350) : Between(620, 1150)), run = across ? _width : _length, room = across ? _length : _width, middle = across ? _crest.X : _crest.Y;
        var river = new List<Vec2d>();
        for (int i = 0; i < points; i++)
        {
            double t = (double)i / (points - 1), along = -100 + (run + 200) * t;
            double aside = middle + off + sway * Math.Sin(2 * Math.PI * bends * t + phase) + 190 * Noise(new Vec2d(along, 0), 900, 3, 9);
            double keep = middle + side * Math.Max(DryRoundCrestM + 60, side * (aside - middle));
            // It keeps clear of the objective only where it passes it.
            aside += (keep - aside) * Math.Exp(-Math.Pow((along - (across ? _crest.Y : _crest.X)) / 900, 4));
            aside = Math.Clamp(aside, 250, room - 250);
            river.Add(across ? new Vec2d(aside, along) : new Vec2d(along, aside));
        }

        // It falls all the way, from the end that is higher.
        var level = river.Select(at => _height[CellAt(at)]).ToArray();
        if (level[0] < level[^1])
        {
            river.Reverse();
            Array.Reverse(level);
        }
        level[0] -= 3;
        for (int i = 1; i < points; i++)
            level[i] = Math.Min(level[i - 1] - 0.03, level[i] - 3);

        const double valley = 330;
        // Deeper in the middle than by the banks, and not every river is as deep as the deepest.
        double midstream = _rules.RiverDepthM[0] + (_rules.RiverDepthM[1] - _rules.RiverDepthM[0]) * (0.6 + 0.4 * _depths.NextDouble());
        var course = river.ToArray();
        _rivers.Add(new TerrainRiver(course, halfWidth, kind));
        _sinking = TerrainWater.River;
        for (int cell = 0; cell < _cells; cell++)
        {
            var at = Middle(cell);
            int nearest = 0;
            double distance = double.PositiveInfinity;
            for (int i = 0; i < points; i++)
            {
                var gap = course[i] - at;
                if (Math.Abs(gap.X) > distance || Math.Abs(gap.Y) > distance)
                    continue;
                if (gap.Length is var d && d < distance)
                    (nearest, distance) = (i, d);
            }
            Sink(cell, distance - halfWidth, valley, level[nearest], kind, _rules.RiverDepthM[0] + (midstream - _rules.RiverDepthM[0]) * Smooth(1.4 * (1 - distance / halfWidth)));
        }
        return river;
    }

    void Lake(SurfaceKind kind, List<Vec2d>? river)
    {
        double along = Between(220, 480), wide = along * Between(0.55, 0.9), turn = Between(0, Math.PI);
        Vec2d? found = null;
        double lowest = double.PositiveInfinity;
        for (int i = 0; i < 40; i++)
        {
            var at = new Vec2d(Between(700, _length - 700), Between(600, _width - 600));
            if ((at - _crest).Length > DryRoundCrestM + 1.2 * along && !(river?.Any(r => (r - at).Length < 1.3 * along + 200) ?? false) && _height[CellAt(at)] < lowest)
                (found, lowest) = (at, _height[CellAt(at)]);
        }
        if (found is not { } middle)
            return;
        double Beyond(int cell)
        {
            var off = Turned(Middle(cell) - middle, turn);
            return (new Vec2d(off.X / along, off.Y / wide).Length - 1 + 0.45 * Noise(Middle(cell), 420, 2, 10)) * wide;
        }
        var beyond = Enumerable.Range(0, _cells).Select(Beyond).ToArray();
        double level = Enumerable.Range(0, _cells).Where(cell => beyond[cell] <= 0).Select(cell => _height[cell]).DefaultIfEmpty(lowest).Min();
        _sinking = TerrainWater.Lake;
        for (int cell = 0; cell < _cells; cell++)
            Sink(cell, beyond[cell], 260, level, kind, Math.Min(_rules.LakeDepthM[1], _rules.LakeDepthM[0] + _rules.LakeBedSlope * -beyond[cell]));
    }

    /// <summary>
    /// Open sea beyond a coast across one side of the objective. The beach is flat, and the land rises behind it. Vessels float right up to it, whatever the climate:
    /// they would not have come here through ice.
    /// </summary>
    void Sea(double towards)
    {
        const double bends = 60;
        double Beyond(int cell)
        {
            var off = Turned(Middle(cell) - _crest, towards);
            return _rules.CoastFromObjectiveM + bends * (1 + Noise(new Vec2d(off.Y, 0), 900, 2, 18)) - off.X;
        }
        var beyond = Enumerable.Range(0, _cells).Select(Beyond).ToArray();
        double level = Enumerable.Range(0, _cells).Where(cell => beyond[cell] <= 0).Select(cell => _height[cell]).DefaultIfEmpty(_height[CellAt(_crest)]).Min();
        _sinking = TerrainWater.Sea;
        for (int cell = 0; cell < _cells; cell++)
            Sink(cell, beyond[cell], _rules.BeachWidthM + 300, level, SurfaceKind.Ocean, Math.Min(_rules.LakeDepthM[1], _rules.LakeDepthM[0] + _rules.LakeBedSlope * -beyond[cell]));
    }

    /// <summary>Open sand by the sea, and a strip of dunes and scrub behind it that one can see over.</summary>
    void Beach()
    {
        for (int cell = 0; cell < _cells; cell++)
        {
            double inland = _shore[cell] - _rules.BeachWidthM;
            if (Wet(cell) || inland > _rules.ShoreCoverDepthM)
                continue;
            if (inland <= 0)
                (_ground[cell], _cover[cell]) = (SurfaceKind.Sand, (float)Math.Min(_cover[cell], _rules.BeachCover));
            else
                _cover[cell] = (float)(_rules.ShoreCover[0] + (_rules.ShoreCover[1] - _rules.ShoreCover[0]) * Math.Clamp(0.5 + Noise(Middle(cell), 170, 2, 19), 0, 1));
        }
    }

    /// <summary>Puts a cell under water, or on the slope down to it.</summary>
    /// <param name="beyond">Metres from the bank, less than 0 in the water.</param>
    /// <param name="deep">How deep the water is there, when it is under it.</param>
    void Sink(int cell, double beyond, double valley, double level, SurfaceKind kind, double deep)
    {
        if (beyond <= 0)
        {
            _ground[cell] = kind;
            _water[cell] = kind == SurfaceKind.SeaIce ? TerrainWater.Frozen : kind == SurfaceKind.Lava ? TerrainWater.Lava : _sinking;
            _height[cell] = level;
            _shore[cell] = 0;
            _deep[cell] = Math.Max(_deep[cell], deep);
        }
        else if (_shore[cell] > 0)
        {
            _height[cell] = level + 1.5 + (_height[cell] - level - 1.5) * Smooth(beyond / valley);
            _shore[cell] = Math.Min(_shore[cell], beyond);
        }
    }

    double SteepnessAt(int cell)
    {
        int c = cell % _columns, r = cell / _columns;
        double Height(int column, int row) => _height[Math.Clamp(row, 0, _rows - 1) * _columns + Math.Clamp(column, 0, _columns - 1)];
        return new Vec2d(Height(c + 1, r) - Height(c - 1, r), Height(c, r + 1) - Height(c, r - 1)).Length / (2 * _rules.CellM);
    }

    // ----- zones -----

    /// <summary>
    /// Kinds of ground in patches that hang together: rock on the heights and the steep slopes, sand and mud low down and by the water, gravel, ash,
    /// snow or grass in between. What there is of each is a share of the map, so that no site is all alike.
    /// </summary>
    void Zones()
    {
        var high = Ranks(_height);
        var steep = Ranks(_steep);
        double High(int c) => high[c] + 0.7 * steep[c] + 1.2 * _rim[c] + 0.5 * Noise(Middle(c), 700, 3, 11);
        double Low(int c) => 0.9 * Math.Exp(-_shore[c] / 130) - high[c] - 0.5 * steep[c] + 0.6 * Noise(Middle(c), 900, 3, 12);
        double Patch(int c) => Noise(Middle(c), 1200, 3, 13) - 0.2 * steep[c];
        double Banks(int c) => Math.Exp(-_shore[c] / 200) + 0.25 * Noise(Middle(c), 600, 2, 14) - 0.4 * high[c];

        var water = _shore.Select(s => s <= 0).ToArray();
        var free = Enumerable.Range(0, _cells).Where(c => !water[c]).ToList();
        void Zone(Func<int, double> score, double share, SurfaceKind kind)
        {
            foreach (var (cell, _) in Best(free, score, (int)(share * _cells)))
                _ground[cell] = kind;
            free = free.Where(c => _ground[c] != kind).ToList();
        }
        void Rest(SurfaceKind kind)
        {
            foreach (int cell in free)
                _ground[cell] = kind;
        }
        // Nothing is marked yet but the water.
        foreach (int cell in free)
            _ground[cell] = SurfaceKind.Cloud;
        double some = Between(0.8, 1.25);
        switch (_climate)
        {
            case Climate.Temperate:
                Zone(High, (0.05 + 0.09 * _rugged) * some, SurfaceKind.Rock);
                Zone(Low, 0.09 * some, SurfaceKind.Sand);
                Zone(Patch, 0.08 * some, SurfaceKind.Regolith);
                Rest(SurfaceKind.Lowland);
                break;
            case Climate.Tundra:
                Zone(High, 0.12 * some, SurfaceKind.Rock);
                Zone(Low, 0.26 * some, SurfaceKind.Lowland);
                Zone(Patch, 0.07 * some, SurfaceKind.Regolith);
                Rest(SurfaceKind.Ice);
                break;
            case Climate.Ice:
                Zone(High, 0.14 * some, SurfaceKind.Rock);
                Zone(Patch, 0.12 * some, SurfaceKind.Regolith);
                if (_surface.Params.HydroExtentPercent > 0)
                    Zone(c => Low(c) - 1.5 * steep[c], 0.07 * some, SurfaceKind.SeaIce);
                Rest(SurfaceKind.Ice);
                break;
            case Climate.SeaIce:
                Zone(High, 0.04 * some, SurfaceKind.Rock);
                Zone(High, 0.33 * some, SurfaceKind.Ice);
                Rest(SurfaceKind.SeaIce);
                break;
            case Climate.Desert:
                Zone(High, 0.15 * some, SurfaceKind.Rock);
                if (_green)
                    Zone(Banks, 0.05 * some, SurfaceKind.Lowland);
                Zone(Patch, 0.24 * some, SurfaceKind.Regolith);
                Rest(SurfaceKind.Sand);
                break;
            case Climate.Airless:
                bool icy = _site.Kind is SurfaceKind.Ice or SurfaceKind.SeaIce;
                Zone(High, 0.13 * some, SurfaceKind.Rock);
                Zone(Low, 0.13 * some, icy ? SurfaceKind.SeaIce : SurfaceKind.Sand);
                if (icy)
                    Zone(Patch, 0.18 * some, SurfaceKind.Regolith);
                Rest(icy ? SurfaceKind.Ice : SurfaceKind.Regolith);
                break;
            case Climate.Volcanic:
                Zone(Patch, 0.33 * some, SurfaceKind.Regolith);
                Zone(Low, 0.08 * some, SurfaceKind.Sand);
                Rest(SurfaceKind.Rock);
                break;
            default:
                Zone(Low, 0.17 * some, SurfaceKind.Sand);
                if (_green)
                    Zone(Banks, 0.14 * some, SurfaceKind.Lowland);
                Zone(Patch, 0.27 * some, SurfaceKind.Regolith);
                Rest(SurfaceKind.Rock);
                break;
        }

        // Single cells go to what is round them.
        var before = (SurfaceKind[])_ground.Clone();
        Span<SurfaceKind> round = stackalloc SurfaceKind[9];
        for (int cell = 0; cell < _cells; cell++)
            if (!water[cell])
            {
                // Only one kind can have five of the nine.
                int c = cell % _columns, r = cell / _columns, count = 0;
                for (int row = Math.Max(0, r - 1); row <= Math.Min(_rows - 1, r + 1); row++)
                    for (int column = Math.Max(0, c - 1); column <= Math.Min(_columns - 1, c + 1); column++)
                        if (!water[row * _columns + column])
                            round[count++] = before[row * _columns + column];
                for (int i = 0; i + 4 < count; i++)
                    if (round[..count].Count(round[i]) >= 5)
                    {
                        _ground[cell] = round[i];
                        break;
                    }
            }
    }


    /// <summary>From 0 for the least to 1 for the most.</summary>
    static double[] Ranks(double[] values)
    {
        var ranks = new double[values.Length];
        var order = new (double Value, int Cell)[values.Length];
        for (int i = 0; i < values.Length; i++)
            order[i] = (values[i], i);
        Array.Sort(order, static (a, b) => a.Value.CompareTo(b.Value) is var by && by != 0 ? by : a.Cell.CompareTo(b.Cell));
        for (int i = 0; i < order.Length; i++)
            ranks[order[i].Cell] = i / (values.Length - 1.0);
        return ranks;
    }

    /// <summary>The cells with the highest scores, the highest first.</summary>
    static (int Cell, double Score)[] Best(List<int> cells, Func<int, double> score, int count)
    {
        var scored = new (int Cell, double Score)[cells.Count];
        for (int i = 0; i < scored.Length; i++)
            scored[i] = (cells[i], score(cells[i]));
        Array.Sort(scored, static (a, b) => b.Score.CompareTo(a.Score) is var by && by != 0 ? by : a.Cell.CompareTo(b.Cell));
        return scored.AsSpan(0, Math.Clamp(count, 0, scored.Length)).ToArray();
    }

    // ----- woods and rocks -----

    void Growth()
    {
        double Open(int cell) => Smooth(1.15 - (Middle(cell) - _crest).Length / _rules.OpenGroundM);
        // Woods are green ground in belts, denser inside.
        var fields = _green ? Enumerable.Range(0, _cells).Where(c => _ground[c] == SurfaceKind.Lowland).ToList() : new List<int>();
        double share = _climate == Climate.Temperate ? Between(0.18, 0.42) : Between(0.2, 0.4), lie = Between(0, Math.PI);
        if (fields.Count > 0)
        {
            var steep = Ranks(_steep);
            double Score(int cell)
            {
                var along = Turned(Middle(cell), lie);
                return Noise(new Vec2d(along.X * 0.5, along.Y), 800, 3, 15) + 0.3 * steep[cell] + 0.2 * Math.Exp(-_shore[cell] / 180) - 1.1 * Open(cell);
            }
            var scored = Best(fields, Score, (int)(share * fields.Count));
            foreach (var (cell, score) in scored)
                _cover[cell] = (float)(_rules.CoverShare[0] + (_rules.CoverShare[1] - _rules.CoverShare[0]) * Smooth((score - scored[^1].Score) / 0.3));
        }

        // Rocks, scrub and ruins in patches with ragged edges.
        int patches = _climate == Climate.Temperate ? _rules.CoverPatches / 4 : _rules.CoverPatches * 2 / 3;
        for (int i = 0; i < patches; i++)
        {
            var at = new Vec2d(_length * _random.NextDouble(), _width * _random.NextDouble());
            double radius = Between(_rules.CoverRadiusM), hides = Between(_rules.CoverShare);
            for (int cell = 0; cell < _cells; cell++)
            {
                double off = (Middle(cell) - at).Length / radius;
                if (off > 1.5 || Wet(cell) || _ground[cell] == SurfaceKind.SeaIce)
                    continue;
                off = Math.Max(0, off + 0.6 * Noise(Middle(cell), 170, 2, 16));
                // More of them on rock than on sand and snow.
                double most = hides * (_ground[cell] is SurfaceKind.Rock ? 1 : _ground[cell] is SurfaceKind.Sand or SurfaceKind.Ice ? 0.6 : 0.8) * (1 - 0.8 * Open(cell));
                if (off < 1 && most * (1 - off * off) is var here && here > Math.Max(0.12, _cover[cell]))
                    _cover[cell] = (float)here;
            }
        }
    }

    // ----- roads and crossings -----

    /// <summary>A road from the west edge over the objective to the east edge, and often one from the north or the south that meets it there.</summary>
    void Roads()
    {
        int crest = CellAt(_crest);
        var rough = new double[_cells];
        Array.Fill(rough, double.NaN);
        double Rough(int cell) => double.IsNaN(rough[cell]) ? rough[cell] = 0.9 * Math.Max(0, 0.5 + Noise(Middle(cell), 650, 2, 17)) : rough[cell];
        double Cost(int from, int to)
        {
            bool wet = Wet(from) || Wet(to);
            if (wet)
            {
                if (from % _columns != to % _columns && from / _columns != to / _columns)
                    return double.PositiveInfinity;
                // Only rivers are bridged by regional roads; route around lakes, frozen water and lava.
                if (_water[to] is TerrainWater.Lake or TerrainWater.Frozen or TerrainWater.Lava
                    || _water[from] is TerrainWater.Lake or TerrainWater.Frozen or TerrainWater.Lava)
                    return double.PositiveInfinity;
            }
            double slope = Math.Abs(_height[to] - _height[from]) / _rules.CellM / 0.06;
            double cost = 1 + Math.Min(12, slope * slope) + 1.5 * _cover[to] + Rough(to) + (wet ? _seaDeg != null ? 500 : 14 : _ground[to] == SurfaceKind.SeaIce && _climate != Climate.SeaIce ? 2 : 0);
            // On what there is already, but no road runs along the edge of the map.
            return (_ways[to] != GroundWay.None ? 0.3 : 1) * cost + (to % _columns is 0 || to % _columns == _columns - 1 || to / _columns is 0 || to / _columns == _rows - 1 ? 6 : 0);
        }
        void Lay(int from)
        {
            var way = GroundPaths.Find(_columns, _rows, from, crest, Cost, 0.3);
            foreach (int cell in way)
                _ways[cell] = Wet(cell) ? GroundWay.Bridge : GroundWay.Road;
            if (way.Count > 0)
                _roads.Add(way);
        }
        // Where a road comes in: a level place in the middle half of an edge.
        int Gate(Func<double, int> edge) => Enumerable.Range(0, 7).Select(_ => edge(Between(0.25, 0.75))).Where(c => !Wet(c)).OrderBy(c => _steep[c]).ThenBy(c => c).DefaultIfEmpty(-1).First();
        int west = Gate(t => (int)(t * _rows) * _columns), east = Gate(t => (int)(t * _rows) * _columns + _columns - 1);
        int north = Gate(t => (_rows - 1) * _columns + (int)(t * _columns)), south = Gate(t => (int)(t * _columns));
        double more = _random.NextDouble() / Math.Max(1e-6, _rules.CrossroadsChance);
        bool fromNorth = _random.Next(2) == 0;
        var gates = new List<int> { west, east };
        if (more < 1)
            gates.Add(fromNorth ? north : south);
        if (more < 0.5)
            gates.Add(fromNorth ? south : north);
        foreach (int gate in gates.Where(g => g >= 0))
            Lay(gate);
    }

    /// <summary>Two or three places where the river can be waded, or where lava has a crust, as far as can be from the bridges and from each other.</summary>
    void Fords(List<Vec2d> river)
    {
        var crossings = Enumerable.Range(0, _cells).Where(c => _ways[c] == GroundWay.Bridge).Select(Middle).ToList();
        bool Inside(Vec2d p) => p.X > 350 && p.X < _length - 350 && p.Y > 350 && p.Y < _width - 350;
        var places = Enumerable.Range(4, river.Count - 8).Where(i => Inside(river[i])).ToList();
        for (int left = 2 + _random.Next(2); left > 0 && places.Count > 0; left--)
        {
            int at = places.MaxBy(i => (crossings.Select(c => (c - river[i]).Length).DefaultIfEmpty(5000).Min() + Between(0, 250), i));
            crossings.Add(river[at]);
            var flows = river[at + 2] - river[at - 2];
            flows *= 1 / flows.Length;
            // Straight over, as wide as two cells and more, so that its cells touch along their sides.
            for (int cell = 0; cell < _cells; cell++)
                if (Wet(cell) && _ways[cell] == GroundWay.None && Middle(cell) - river[at] is var off && Math.Abs(off.X * flows.X + off.Y * flows.Y) < 60 && Math.Abs(off.Y * flows.X - off.X * flows.Y) < 200)
                    Shallow(cell);
        }
    }

    void Shallow(int cell)
    {
        if (_ground[cell] == SurfaceKind.Lava)
            (_ground[cell], _water[cell]) = (SurfaceKind.Rock, TerrainWater.None);
        else
            _ways[cell] = GroundWay.Ford;
    }

    /// <summary>
    /// Whatever the water has cut off from the objective gets a ford, or is flooded when it is small. After this one can get from every place
    /// that is not water to every other, so from each edge that an army comes over to the objective.
    /// </summary>
    void JoinTheLand()
    {
        bool Open(int cell) => !Wet(cell) || _ways[cell] is GroundWay.Bridge or GroundWay.Ford;
        IEnumerable<int> Beside(int cell)
        {
            if (cell % _columns > 0)
                yield return cell - 1;
            if (cell % _columns < _columns - 1)
                yield return cell + 1;
            if (cell >= _columns)
                yield return cell - _columns;
            if (cell < _cells - _columns)
                yield return cell + _columns;
        }
        // All that can be reached through cells of one sort, each with the cell from which it was reached.
        Dictionary<int, int> Spread(IEnumerable<int> from, Func<int, bool> through)
        {
            var reached = from.ToDictionary(c => c, _ => -1);
            var next = new Queue<int>(reached.Keys.OrderBy(c => c));
            void Reach(int cell, int other)
            {
                if (!reached.ContainsKey(other) && through(other))
                {
                    reached[other] = cell;
                    next.Enqueue(other);
                }
            }
            while (next.TryDequeue(out int cell))
            {
                if (cell % _columns > 0)
                    Reach(cell, cell - 1);
                if (cell % _columns < _columns - 1)
                    Reach(cell, cell + 1);
                if (cell >= _columns)
                    Reach(cell, cell - _columns);
                if (cell < _cells - _columns)
                    Reach(cell, cell + _columns);
            }
            return reached;
        }

        while (true)
        {
            var land = Spread(new[] { CellAt(_crest) }, Open);
            int apart = Enumerable.Range(0, _cells).FirstOrDefault(c => Open(c) && !land.ContainsKey(c), -1);
            if (apart < 0)
                return;
            var island = Spread(new[] { apart }, Open);
            if (island.Count < SmallestIsland)
            {
                int bank = island.Keys.SelectMany(Beside).First(Wet);
                foreach (int cell in island.Keys)
                    (_ground[cell], _ways[cell], _height[cell], _deep[cell], _water[cell]) = (_ground[bank], GroundWay.None, _height[bank], _rules.RiverDepthM[0], _water[bank]);
                continue;
            }
            var over = Spread(land.Keys, c => !Open(c));
            int shore = over.Keys.Where(c => Beside(c).Any(island.ContainsKey)).OrderBy(c => Steps(over, c)).ThenBy(c => c).First();
            for (int cell = shore; !land.ContainsKey(cell); cell = over[cell])
                Shallow(cell);
        }
    }

    static int Steps(Dictionary<int, int> from, int cell)
    {
        int steps = 0;
        for (; from[cell] >= 0; cell = from[cell])
            steps++;
        return steps;
    }
}
