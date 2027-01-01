using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>
    /// Where the colony frame (origin at the colony's site, +X east, +Y north, metres) lies on its terrain map: the site is at
    /// <see cref="OriginInTerrainM"/>, measured from the map's south west corner. Fixed when the terrain is made.
    /// </summary>
    public sealed record ColonyFrame(double? SiteLatitudeDeg, double? SiteLongitudeDeg, Vec2 OriginInTerrainM);

    /// <summary>The middle line of a river, colony frame, and its half width at the water line. <see cref="Kind"/> is River, Frozen or Lava.</summary>
    public sealed class ColonyRiverLine
    {
        public List<Vec2> CentreM { get; set; } = new();
        public double HalfWidthM { get; set; }
        public TerrainWater Kind { get; set; }
    }

    /// <summary>
    /// A road of the terrain map, colony frame: cell by cell from <see cref="OriginM"/>, where it comes over the edge of the map, to
    /// <see cref="DestinationM"/>, where it goes. <see cref="Bridge"/> says point by point where it is over water. A layout that reroutes it
    /// keeps both ends.
    /// </summary>
    public sealed class ColonyRegionalRoad
    {
        public string Id { get; set; } = "";
        public List<Vec2> PointsM { get; set; } = new();
        public List<bool> Bridge { get; set; } = new();
        public Vec2 OriginM { get; set; }
        public Vec2 DestinationM { get; set; }
    }

    /// <summary>A runway graded flat by earthworks (<see cref="ColonyTerrain.Grade"/>): the cells under <see cref="Pad"/> lie at <see cref="ElevationM"/>.</summary>
    public sealed class ColonyGradedPad
    {
        public RotatedRect Pad { get; set; }
        public double ElevationM { get; set; }
    }

    /// <summary>Why a footprint does not fit on the ground.</summary>
    public enum FootprintProblem
    {
        None,
        /// <summary>Not all of it is inside the buildable area, which is the map less <see cref="ColonyTerrain.EdgeInsetM"/>.</summary>
        OffMap,
        /// <summary>It, or its bank margin, is on a river, a lake or the sea.</summary>
        Water,
        Frozen,
        Lava,
        TooSteep,
    }

    /// <summary>What <see cref="ColonyTerrain.Check"/> found under a footprint: the steepest cell, and the fall across it over its longer side.</summary>
    public readonly record struct FootprintCheck(FootprintProblem Problem, double LocalSlope, double SpreadSlope)
    {
        public bool Fits => Problem == FootprintProblem.None;
    }

    /// <summary>
    /// The ground of a surface colony: the cells of its terrain map (heights, kinds of ground, water and lava, the map's roads) with the rivers'
    /// middle lines and the regional roads that the cells alone do not keep. Placement, the views and battles at the colony all read it. It is made
    /// once from the site (<see cref="Generate(BodySurface, double, double, GroundClashRulesBlueprint, double, double)"/>, a larger map than a
    /// battle's) and saved with the colony's layout, so a later change to the generator cannot put a saved building in water. The heights are the
    /// base terrain, not faded at the edge. The one change after it is made is earthworks: a runway laid on ground steeper than
    /// <see cref="RunwaySlopeLimit"/> (up to <see cref="EarthworksSlopeLimit"/>) is graded flat in the saved heights (<see cref="Grade"/>), so the
    /// views and battles see the level pad. Copies of a layout share their terrain, and so its grading.
    /// <para>All the queries take colony-frame metres (see <see cref="ColonyFrame"/>).</para>
    /// </summary>
    public sealed class ColonyTerrain
    {
        /// <summary>Length (east to west) and width of a colony's terrain map, metres: twice a battle map's each way, so complexes and their growth corridors fit.</summary>
        public const double DefaultLengthM = 12000, DefaultWidthM = 8000;

        /// <summary>Nothing is built nearer than this to the edge of the map, metres.</summary>
        public const double EdgeInsetM = 300;

        /// <summary>Steepest ground a building stands on, rise over run.</summary>
        public const double BuildingSlopeLimit = 0.18;

        /// <summary>Steepest ground a runway is laid on, rise over run.</summary>
        public const double RunwaySlopeLimit = 0.03;

        /// <summary>Steepest natural ground a runway is laid on with earthworks, which grade it flat (<see cref="Grade"/>). Up to <see cref="RunwaySlopeLimit"/> it needs none.</summary>
        public const double EarthworksSlopeLimit = 0.08;

        /// <summary>How far a footprint stays from water, frozen water and lava, metres.</summary>
        public const double BankMarginM = 3;

        /// <summary>Below this slope the ground has no contour to follow (<see cref="ContourHeadingRad"/>).</summary>
        public const double FlatSlope = 0.01;

        /// <summary>Cell size of the flat ground given where there is no local terrain, metres.</summary>
        public const double FlatCellM = 50;

        /// <summary>Width of a regional road of the terrain map, metres.</summary>
        public const double RegionalRoadWidthM = 8;

        public const string GeneratedSource = "battle-terrain", FlatSource = "flat";

        /// <summary>What made it: <see cref="GeneratedSource"/>, or <see cref="FlatSource"/> where a mod or body has no local terrain.</summary>
        [JsonProperty] public string Source { get; private set; } = FlatSource;
        [JsonProperty] public ColonyFrame Frame { get; private set; } = new(null, null, new Vec2(0, 0));
        [JsonProperty] public double CellM { get; private set; }
        [JsonProperty] public int Columns { get; private set; }
        [JsonProperty] public int Rows { get; private set; }
        [JsonProperty] public List<ColonyRiverLine> Rivers { get; private set; } = new();
        [JsonProperty] public List<ColonyRegionalRoad> RegionalRoads { get; private set; } = new();

        /// <summary>The runways graded flat by earthworks, in the order they were graded.</summary>
        [JsonProperty] public List<ColonyGradedPad> Graded { get; private set; } = new();

        float[] _height = Array.Empty<float>();
        SurfaceKind[] _ground = Array.Empty<SurfaceKind>();
        TerrainWater[] _water = Array.Empty<TerrainWater>();
        GroundWay[] _ways = Array.Empty<GroundWay>();

        // Saved packed, as the cells of one map are tens of thousands.
        [JsonProperty("Height")]
        byte[] PackedHeight
        {
            get
            {
                var raw = new byte[_height.Length * sizeof(float)];
                Buffer.BlockCopy(_height, 0, raw, 0, raw.Length);
                return Deflate(raw);
            }
            set
            {
                var raw = Inflate(value);
                _height = new float[raw.Length / sizeof(float)];
                Buffer.BlockCopy(raw, 0, _height, 0, raw.Length);
            }
        }

        [JsonProperty("Ground")]
        byte[] PackedGround
        {
            get => Deflate(_ground.Select(k => (byte)k).ToArray());
            set => _ground = Inflate(value).Select(b => (SurfaceKind)b).ToArray();
        }

        [JsonProperty("Water")]
        byte[] PackedWater
        {
            get => Deflate(_water.Select(w => (byte)w).ToArray());
            set => _water = Inflate(value).Select(b => (TerrainWater)b).ToArray();
        }

        [JsonProperty("Ways")]
        byte[] PackedWays
        {
            get => Deflate(_ways.Select(w => (byte)w).ToArray());
            set => _ways = Inflate(value).Select(b => (GroundWay)b).ToArray();
        }

        [JsonConstructor]
        ColonyTerrain() { }

        /// <summary>A terrain from its cells, terrain-map metres for <paramref name="frame"/>; rivers and roads in the colony frame.</summary>
        internal ColonyTerrain(string source, ColonyFrame frame, double cellM, int columns, int rows, float[] heightM, SurfaceKind[] ground, TerrainWater[] water,
            GroundWay[] ways, List<ColonyRiverLine>? rivers = null, List<ColonyRegionalRoad>? regionalRoads = null)
        {
            int cells = columns * rows;
            if (heightM.Length != cells || ground.Length != cells || water.Length != cells || ways.Length != cells)
                throw new ArgumentException("Every cell array needs one entry per cell.");
            (Source, Frame, CellM, Columns, Rows) = (source, frame, cellM, columns, rows);
            (_height, _ground, _water, _ways) = (heightM, ground, water, ways);
            Rivers = rivers ?? new List<ColonyRiverLine>();
            RegionalRoads = regionalRoads ?? new List<ColonyRegionalRoad>();
        }

        [JsonIgnore] public double LengthM => Columns * CellM;
        [JsonIgnore] public double WidthM => Rows * CellM;
        [JsonIgnore] public bool IsFlat => Source == FlatSource;

        /// <summary>Where buildings may stand, colony frame: the map less <see cref="EdgeInsetM"/> all round.</summary>
        [JsonIgnore]
        public RectM BuildableArea => RectM.FromMinMax(EdgeInsetM - Frame.OriginInTerrainM.X, EdgeInsetM - Frame.OriginInTerrainM.Y,
            LengthM - EdgeInsetM - Frame.OriginInTerrainM.X, WidthM - EdgeInsetM - Frame.OriginInTerrainM.Y);

        public Vec2 ToTerrain(Vec2 colonyM) => colonyM + Frame.OriginInTerrainM;
        public Vec2 ToColony(Vec2 terrainM) => terrainM - Frame.OriginInTerrainM;

        /// <summary>By cell, from the south row, west to east, as <see cref="BattleTerrain"/>.</summary>
        [JsonIgnore] public IReadOnlyList<float> HeightsM => _height;
        [JsonIgnore] public IReadOnlyList<SurfaceKind> Ground => _ground;
        [JsonIgnore] public IReadOnlyList<TerrainWater> Water => _water;
        [JsonIgnore] public IReadOnlyList<GroundWay> Ways => _ways;

        /// <summary>The cell a colony-frame point is in, or -1 off the map.</summary>
        public int CellAt(Vec2 colonyM)
        {
            var t = ToTerrain(colonyM);
            int column = (int)Math.Floor(t.X / CellM), row = (int)Math.Floor(t.Y / CellM);
            return column < 0 || row < 0 || column >= Columns || row >= Rows ? -1 : row * Columns + column;
        }

        /// <summary>The middle of a cell, colony frame.</summary>
        public Vec2 MiddleOf(int cell) => ToColony(new Vec2((cell % Columns + 0.5) * CellM, (cell / Columns + 0.5) * CellM));

        /// <summary>The water at a point; off the map there is none.</summary>
        public TerrainWater WaterAt(Vec2 colonyM) => CellAt(colonyM) is var cell && cell >= 0 ? _water[cell] : TerrainWater.None;

        public SurfaceKind GroundAt(Vec2 colonyM) => _ground[ClampedCell(colonyM)];

        int ClampedCell(Vec2 colonyM)
        {
            var t = ToTerrain(colonyM);
            return Math.Clamp((int)Math.Floor(t.Y / CellM), 0, Rows - 1) * Columns + Math.Clamp((int)Math.Floor(t.X / CellM), 0, Columns - 1);
        }

        double Height(int column, int row) => _height[Math.Clamp(row, 0, Rows - 1) * Columns + Math.Clamp(column, 0, Columns - 1)];

        /// <summary>Height of the base terrain at a point, metres, between the middles of the cells round it.</summary>
        public double HeightAt(Vec2 colonyM)
        {
            var t = ToTerrain(colonyM);
            double x = t.X / CellM - 0.5, y = t.Y / CellM - 0.5;
            int c = (int)Math.Floor(x), r = (int)Math.Floor(y);
            double fx = x - c, fy = y - r;
            double south = Height(c, r) + (Height(c + 1, r) - Height(c, r)) * fx;
            double north = Height(c, r + 1) + (Height(c + 1, r + 1) - Height(c, r + 1)) * fx;
            return south + (north - south) * fy;
        }

        /// <summary>How many metres the ground of a cell rises for each one ahead, at the steepest, as <see cref="BattleTerrain.SteepnessAt"/>.</summary>
        public double SteepnessAt(int cell)
        {
            int c = cell % Columns, r = cell / Columns;
            return new Vec2(Height(c + 1, r) - Height(c - 1, r), Height(c, r + 1) - Height(c, r - 1)).Length / (2 * CellM);
        }

        /// <summary>The way up the slope at a point, metres per metre east and north.</summary>
        public Vec2 GradientAt(Vec2 colonyM)
        {
            double step = CellM / 2;
            return new Vec2(HeightAt(colonyM + new Vec2(step, 0)) - HeightAt(colonyM - new Vec2(step, 0)),
                HeightAt(colonyM + new Vec2(0, step)) - HeightAt(colonyM - new Vec2(0, step))) * (1 / (2 * step));
        }

        /// <summary>
        /// The heading along the contour at a point, radians from east counter-clockwise, in [0, π): a lot turned to it lies level along its length.
        /// Null where the ground is flatter than <see cref="FlatSlope"/>, which has no contour to follow.
        /// </summary>
        public double? ContourHeadingRad(Vec2 colonyM)
        {
            var g = GradientAt(colonyM);
            if (g.Length < FlatSlope)
                return null;
            double heading = Math.Atan2(g.Y, g.X) + Math.PI / 2;
            heading %= Math.PI;
            return heading < 0 ? heading + Math.PI : heading;
        }

        /// <summary>
        /// The cells that share area with a colony-frame polygon, in cell order. The list is this thread's scratch, filled anew by each call: use it
        /// before calling again, and do not keep it.
        /// </summary>
        [ThreadStatic] static List<int>? _cellsUnder;

        public List<int> CellsUnder(IReadOnlyList<Vec2> polygon)
        {
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            for (int i = 0; i < polygon.Count; i++)
            {
                var t = ToTerrain(polygon[i]);
                (minX, minY, maxX, maxY) = (Math.Min(minX, t.X), Math.Min(minY, t.Y), Math.Max(maxX, t.X), Math.Max(maxY, t.Y));
            }
            var cells = _cellsUnder ??= new List<int>();
            cells.Clear();
            int c0 = Math.Max(0, (int)Math.Floor(minX / CellM)), c1 = Math.Min(Columns - 1, (int)Math.Floor(maxX / CellM));
            int r0 = Math.Max(0, (int)Math.Floor(minY / CellM)), r1 = Math.Min(Rows - 1, (int)Math.Floor(maxY / CellM));
            var polygonBox = ColonyGeometry.BoxOf(polygon);
            bool convex = ColonyGeometry.IsConvex(polygon);
            for (int r = r0; r <= r1; r++)
                for (int c = c0; c <= c1; c++)
                {
                    var corner = ToColony(new Vec2(c * CellM, r * CellM));
                    // Most have their middle inside: no need to test their edges.
                    if (ColonyGeometry.Contains(polygon, new Vec2(corner.X + CellM / 2, corner.Y + CellM / 2)) || ColonyGeometry.SquareHitsPolygon(corner.X, corner.Y, CellM, polygon, polygonBox, convex))
                        cells.Add(r * Columns + c);
                }
            return cells;
        }

        /// <summary>
        /// Whether a footprint fits on the ground: all of it inside the <see cref="BuildableArea"/>; no cell of water, frozen water or lava under
        /// any part of it or of its <see cref="BankMarginM"/> (the whole rotated polygon is tested against each cell, so narrow water cannot slip
        /// between sample points); and neither the steepest cell under it nor the fall across it over its longer side above
        /// <paramref name="slopeLimit"/> (<see cref="BuildingSlopeLimit"/>, or <see cref="RunwaySlopeLimit"/> for a runway). Base terrain only.
        /// </summary>
        /// <summary>Answers of <see cref="Check"/> since the ground was last graded, which is all that changes them.</summary>
        Dictionary<(RotatedRect Footprint, double SlopeLimit), FootprintCheck>? _checks;
        int _checksGraded = -1;

        public FootprintCheck Check(RotatedRect footprint, double slopeLimit)
        {
            if (_checks == null || _checksGraded != Graded.Count)
            {
                _checks = new();
                _checksGraded = Graded.Count;
            }
            if (_checks.TryGetValue((footprint, slopeLimit), out var known))
                return known;
            var result = CheckUncached(footprint, slopeLimit);
            _checks[(footprint, slopeLimit)] = result;
            return result;
        }

        FootprintCheck CheckUncached(RotatedRect footprint, double slopeLimit)
        {
            var area = BuildableArea;
            if (footprint.Corners().Any(p => p.X < area.MinX - 1e-9 || p.X > area.MaxX + 1e-9 || p.Y < area.MinY - 1e-9 || p.Y > area.MaxY + 1e-9))
                return new FootprintCheck(FootprintProblem.OffMap, 0, 0);
            foreach (int cell in CellsUnder(footprint.Expanded(BankMarginM).Corners()))
                switch (_water[cell])
                {
                    case TerrainWater.None:
                        continue;
                    case TerrainWater.Frozen:
                        return new FootprintCheck(FootprintProblem.Frozen, 0, 0);
                    case TerrainWater.Lava:
                        return new FootprintCheck(FootprintProblem.Lava, 0, 0);
                    default:
                        return new FootprintCheck(FootprintProblem.Water, 0, 0);
                }
            var (local, spread) = SlopesUnder(footprint);
            return new FootprintCheck(local > slopeLimit || spread > slopeLimit ? FootprintProblem.TooSteep : FootprintProblem.None, local, spread);
        }

        /// <summary>The steepest cell under a footprint, and the fall of the base terrain across it over its longer side.</summary>
        public (double Local, double Spread) SlopesUnder(RotatedRect footprint)
        {
            var corners = footprint.Corners();
            double local = 0;
            foreach (int cell in CellsUnder(corners))
                local = Math.Max(local, SteepnessAt(cell));
            // Heights at the corners, along the edges and over the inside on a grid of half cells, wider on a very large footprint.
            double step = Math.Max(CellM / 2, Math.Max(footprint.Length, footprint.Width) / 24);
            double low = double.PositiveInfinity, high = double.NegativeInfinity;
            int along = Math.Max(1, (int)Math.Ceiling(footprint.Length / step)), across = Math.Max(1, (int)Math.Ceiling(footprint.Width / step));
            for (int i = 0; i <= along; i++)
                for (int j = 0; j <= across; j++)
                {
                    var p = footprint.Centre + footprint.Along * (footprint.Length * (i / (double)along - 0.5)) + footprint.Across * (footprint.Width * (j / (double)across - 0.5));
                    double h = HeightAt(p);
                    (low, high) = (Math.Min(low, h), Math.Max(high, h));
                }
            return (local, (high - low) / Math.Max(1, Math.Max(footprint.Length, footprint.Width)));
        }

        /// <summary>
        /// Earthworks: every dry cell under <paramref name="pad"/> is set to the pad's mean height, so cut and fill balance, and the pad is recorded
        /// in <see cref="Graded"/>. Returns that elevation.
        /// </summary>
        public double Grade(RotatedRect pad)
        {
            var cells = CellsUnder(pad.Corners()).Where(c => _water[c] == TerrainWater.None).ToList();
            if (cells.Count == 0)
                return HeightAt(pad.Centre);
            double elevation = cells.Average(c => (double)_height[c]);
            foreach (int cell in cells)
                _height[cell] = (float)elevation;
            Graded.Add(new ColonyGradedPad { Pad = pad, ElevationM = elevation });
            return elevation;
        }

        // ----- making -----

        /// <summary>
        /// The ground of a colony's site: <see cref="BattleTerrain.Generate"/>'s ground for the site, on a <paramref name="lengthM"/> by
        /// <paramref name="widthM"/> map. The colony's site is the map's objective (<see cref="BattleTerrain.CrestM"/>), where a battle at the colony
        /// is fought. The same body, site and size always give the same ground.
        /// </summary>
        public static ColonyTerrain Generate(BodySurface surface, double latitudeDeg, double longitudeDeg, GroundClashRulesBlueprint rules,
            double lengthM = DefaultLengthM, double widthM = DefaultWidthM)
        {
            var maker = new BattleTerrainMaker(surface, latitudeDeg, longitudeDeg, rules, sizeM: (lengthM, widthM));
            var terrain = maker.Make();
            var features = maker.Features();
            var origin = new Vec2(terrain.CrestM.X, terrain.CrestM.Y);
            Vec2 Colony(Vec2d p) => new(p.X - origin.X, p.Y - origin.Y);
            var rivers = features.Rivers.Select(r => new ColonyRiverLine
            {
                CentreM = r.Centreline.Select(Colony).ToList(),
                HalfWidthM = r.HalfWidthM,
                Kind = r.Kind == SurfaceKind.SeaIce ? TerrainWater.Frozen : r.Kind == SurfaceKind.Lava ? TerrainWater.Lava : TerrainWater.River,
            }).ToList();
            var roads = features.Roads.Select((r, i) => new ColonyRegionalRoad
            {
                Id = "regional-" + i,
                PointsM = r.Points.Select(Colony).ToList(),
                Bridge = r.Bridge.ToList(),
                OriginM = Colony(r.From),
                DestinationM = Colony(r.To),
            }).ToList();
            return new ColonyTerrain(GeneratedSource, new ColonyFrame(latitudeDeg, longitudeDeg, origin), terrain.CellM, terrain.Columns, terrain.Rows,
                terrain.HeightM, terrain.Ground, features.Water, terrain.Ways, rivers, roads);
        }

        /// <summary>Flat dry ground, the site in the middle: for a body or a mod with no local terrain. The same rules apply on it.</summary>
        public static ColonyTerrain Flat(double lengthM = DefaultLengthM, double widthM = DefaultWidthM, double? latitudeDeg = null, double? longitudeDeg = null)
        {
            int columns = (int)Math.Round(lengthM / FlatCellM), rows = (int)Math.Round(widthM / FlatCellM), cells = columns * rows;
            var ground = new SurfaceKind[cells];
            Array.Fill(ground, SurfaceKind.Regolith);
            return new ColonyTerrain(FlatSource, new ColonyFrame(latitudeDeg, longitudeDeg, new Vec2(columns * FlatCellM / 2, rows * FlatCellM / 2)), FlatCellM, columns, rows,
                new float[cells], ground, new TerrainWater[cells], new GroundWay[cells]);
        }

        /// <summary>
        /// The ground of a colony: its saved terrain (<see cref="ColonyLayoutDB.Terrain"/>) when it has one, else made for its site. Null for an
        /// orbital station, which has no surface layout. Flat ground (<see cref="Flat"/>) without a site, on a body with no solid surface, or
        /// without ground combat rules in the mod.
        /// </summary>
        public static ColonyTerrain? For(Entity colony)
        {
            if (Pulsar4X.Ships.Stations.IsStation(colony))
                return null;
            if (colony.TryGetDataBlob<ColonyLayoutDB>(out var layout))
                return layout.Terrain;
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info))
                return null;
            var body = info.PlanetEntity;
            if (info.SiteLatitudeDeg is not { } lat || info.SiteLongitudeDeg is not { } lon || !body.IsValid || !body.HasDataBlob<SystemBodyInfoDB>()
                || colony.Manager?.Game?.StartingGameData?.GroundCombatRules.GetValueOrDefault(CoreIds.GroundCombatRules)?.Clash is not { } rules)
                return Flat(latitudeDeg: info.SiteLatitudeDeg, longitudeDeg: info.SiteLongitudeDeg);
            var surface = BodySurfaces.SurfaceFor(body);
            if (surface.Params.Style is not (SurfaceStyle.Rocky or SurfaceStyle.Small))
                return Flat(latitudeDeg: lat, longitudeDeg: lon);
            return Generate(surface, lat, lon, rules);
        }

        static byte[] Deflate(byte[] raw)
        {
            using var output = new MemoryStream();
            using (var deflate = new DeflateStream(output, CompressionLevel.Optimal))
                deflate.Write(raw, 0, raw.Length);
            return output.ToArray();
        }

        static byte[] Inflate(byte[] packed)
        {
            using var input = new DeflateStream(new MemoryStream(packed ?? Array.Empty<byte>()), CompressionMode.Decompress);
            using var output = new MemoryStream();
            input.CopyTo(output);
            return output.ToArray();
        }
    }
}
