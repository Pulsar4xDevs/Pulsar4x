using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The ground a battle is fought on: a grid of square cells, +X along its length (east), +Y across it (north), the origin at its south
/// west corner. The body's surface at the site gives the climate, the broad height and the depth of the regolith; <see cref="BattleTerrainMaker"/>
/// lays hills, water, zones of ground, woods and roads over it.
/// <para>The cells themselves are the data, not the seed: a battle under way keeps its ground when the generator changes.</para>
/// </summary>
public sealed class BattleTerrain
{
    public double CellM { get; init; }
    public int Columns { get; init; }
    public int Rows { get; init; }
    /// <summary>Per cell, by row from the south, west to east.</summary>
    public float[] HeightM { get; init; } = Array.Empty<float>();
    public SurfaceKind[] Ground { get; init; } = Array.Empty<SurfaceKind>();
    public float[] RegolithM { get; init; } = Array.Empty<float>();
    /// <summary>Share of a target that rocks, scrub or ruins hide, 0..1.</summary>
    public float[] Cover { get; init; } = Array.Empty<float>();
    /// <summary>What stands in the way of a view over the cell, above its ground.</summary>
    public float[] ObstacleM { get; init; } = Array.Empty<float>();
    /// <summary>The deepest dug-in level that anybody has dug in the cell, 0..3. It stays when they leave, and speeds up whoever digs there next.</summary>
    public float[] Trench { get; init; } = Array.Empty<float>();
    /// <summary>Burnt-out vehicles, and craters of strikes. Both also add to <see cref="Cover"/>.</summary>
    public int[] Wrecks { get; init; } = Array.Empty<int>();
    public int[] Craters { get; init; } = Array.Empty<int>();
    /// <summary>Roads, bridges and fords. Empty in battles from before there were any.</summary>
    public GroundWay[] Ways { get; init; } = Array.Empty<GroundWay>();
    /// <summary>How deep the water is, 0 on land and for ice and lava, which nothing floats on. Under a bridge it is as deep as beside it. Empty in battles from before it was known.</summary>
    public float[] WaterDepthM { get; init; } = Array.Empty<float>();
    /// <summary>The top of the high ground in the middle.</summary>
    public Vec2d CrestM { get; init; }

    public double LengthM => Columns * CellM;
    public double WidthM => Rows * CellM;

    public GroundWay WayAt(int cell) => cell < Ways.Length ? Ways[cell] : GroundWay.None;
    public double DepthAt(int cell) => cell < WaterDepthM.Length ? WaterDepthM[cell] : 0;

    /// <summary>
    /// The ground at a site. It hangs on the body and the place alone (to 0.01 degrees, about 1 km on Earth), not on when somebody fights there:
    /// every battle at the same place has the same ground.
    /// </summary>
    /// <param name="seaDeg">For a landing: the ground is a coast, with open sea on this side of the objective (0 is east, 90 north) and a beach before it.</param>
    /// <param name="squareM">For a field of this length and width instead of that in the rules. It is another field than the usual one there.</param>
    public static BattleTerrain Generate(BodySurface surface, double latitudeDeg, double longitudeDeg, GroundClashRulesBlueprint rules, double? seaDeg = null, double? squareM = null)
        => new BattleTerrainMaker(surface, latitudeDeg, longitudeDeg, rules, seaDeg, squareM).Make();

    /// <summary>Share of a target that a building of a colony hides.</summary>
    public const float BuildingCover = 0.6f;

    /// <summary>
    /// The ground of a battle at a colony with a saved layout: a copy of its saved terrain (its heights, ground and ways; the cover, regolith
    /// and water depths that the terrain does not save are made again for the same site and size), with the colony on it. Each built
    /// facility stands in the cells under its footprint, as an obstacle as tall as it and as cover; the colony's roads join the terrain's,
    /// and its bridges cross on them. Reserved empty ground, runways and approaches are left as the terrain has them, open. The objective
    /// is the colony's site. Null for a colony without a saved layout, on flat ground (which has no site to make it for), or when the
    /// terrain made again is not the size of the saved one.
    /// </summary>
    public static BattleTerrain? AtColony(Entity colony, BodySurface surface, GroundClashRulesBlueprint rules)
    {
        if (Pulsar4X.Colonies.Layout.ColonyLayouts.Ensure(colony) is not { } layout || layout.Terrain is not { IsFlat: false, Frame: { SiteLatitudeDeg: { } lat, SiteLongitudeDeg: { } lon } } saved)
            return null;
        var made = new BattleTerrainMaker(surface, lat, lon, rules, sizeM: (saved.LengthM, saved.WidthM)).Make();
        if (made.Columns != saved.Columns || made.Rows != saved.Rows || Math.Abs(made.CellM - saved.CellM) > 1e-9)
            return null;
        int cells = made.Columns * made.Rows;
        var height = new float[cells];
        var ground = new SurfaceKind[cells];
        var ways = new GroundWay[cells];
        for (int c = 0; c < cells; c++)
            (height[c], ground[c], ways[c]) = (saved.HeightsM[c], saved.Ground[c], saved.Ways[c]);
        var cover = (float[])made.Cover.Clone();
        var obstacle = (float[])made.ObstacleM.Clone();
        var origin = saved.Frame.OriginInTerrainM;

        // The cells whose middles are within a box, colony frame.
        IEnumerable<int> Under(double minX, double minY, double maxX, double maxY)
        {
            int c0 = Math.Max(0, (int)Math.Floor((minX + origin.X) / saved.CellM)), c1 = Math.Min(saved.Columns - 1, (int)Math.Floor((maxX + origin.X) / saved.CellM));
            int r0 = Math.Max(0, (int)Math.Floor((minY + origin.Y) / saved.CellM)), r1 = Math.Min(saved.Rows - 1, (int)Math.Floor((maxY + origin.Y) / saved.CellM));
            for (int r = r0; r <= r1; r++)
                for (int c = c0; c <= c1; c++)
                    yield return r * saved.Columns + c;
        }

        var data = colony.Manager?.Game?.StartingGameData;
        var parts = colony.TryGetDataBlob<ComponentInstancesDB>(out var instances) ? instances.AllComponents : new Dictionary<string, Pulsar4X.Components.ComponentInstance>();
        var standing = new HashSet<int>();
        foreach (var plot in layout.Plots.Where(p => p.Status == PlotStatus.Built && p.Footprint != null))
        {
            var at = plot.Footprint!.Value;
            var box = at.Bounds();
            float tall = plot.InstallationId != null && parts.TryGetValue(plot.InstallationId, out var part) ? (float)FacilityFootprints.Of(part.Design, data).HeightM : 0;
            foreach (int c in Under(box.MinX, box.MinY, box.MaxX, box.MaxY).Where(c => at.Contains(saved.MiddleOf(c))))
            {
                obstacle[c] = Math.Max(obstacle[c], Math.Max(tall, 1));
                cover[c] = Math.Max(cover[c], BuildingCover);
                standing.Add(c);
            }
        }
        foreach (var road in layout.Roads)
        {
            void Lay(Ships.Layout.Vec2 a, Ships.Layout.Vec2 b, GroundWay way)
            {
                double reach = road.WidthM / 2 + saved.CellM * 0.72;
                foreach (int c in Under(Math.Min(a.X, b.X) - reach, Math.Min(a.Y, b.Y) - reach, Math.Max(a.X, b.X) + reach, Math.Max(a.Y, b.Y) + reach))
                {
                    var p = saved.MiddleOf(c);
                    if (standing.Contains(c) || ToSegment(new Vec2d(p.X, p.Y), new Vec2d(a.X, a.Y), new Vec2d(b.X, b.Y)) > reach)
                        continue;
                    if (way == GroundWay.Bridge || ways[c] == GroundWay.None)
                        ways[c] = way;
                }
            }
            for (int i = 0; i + 1 < road.Points.Count; i++)
                Lay(road.Points[i], road.Points[i + 1], GroundWay.Road);
            foreach (var bridge in road.Bridges)
                Lay(bridge.FromM, bridge.ToM, GroundWay.Bridge);
        }
        return new BattleTerrain
        {
            CellM = made.CellM, Columns = made.Columns, Rows = made.Rows, HeightM = height, Ground = ground, RegolithM = made.RegolithM, Cover = cover, ObstacleM = obstacle,
            Trench = new float[cells], Wrecks = new int[cells], Craters = new int[cells], Ways = ways, WaterDepthM = made.WaterDepthM, CrestM = new Vec2d(origin.X, origin.Y),
        };
    }

    static double ToSegment(Vec2d p, Vec2d a, Vec2d b)
    {
        var (along, to) = (b - a, p - a);
        double length2 = along.X * along.X + along.Y * along.Y;
        double t = length2 > 0 ? Math.Clamp((to.X * along.X + to.Y * along.Y) / length2, 0, 1) : 0;
        return (p - (a + along * t)).Length;
    }

    public Vec2d OnMap(Vec2d p) => new(Math.Clamp(p.X, 0, LengthM), Math.Clamp(p.Y, 0, WidthM));

    /// <summary>
    /// A point, or when that is too near to any of the others, the nearest place to it in an open cell that is not. Where there is none, the one that is
    /// furthest from them.
    /// </summary>
    /// <param name="onEdge">Only along the edge of the map.</param>
    public Vec2d Apart(Vec2d p, bool[] open, IReadOnlyCollection<Vec2d> others, double leastM, bool onEdge = false)
    {
        double Gap(Vec2d at)
        {
            double gap = double.PositiveInfinity;
            foreach (var other in others)
                gap = Math.Min(gap, (other - at).Length);
            return gap;
        }
        var (furthest, widest) = (p, Gap(p));
        if (widest >= leastM)
            return p;
        Vec2d? found = null;
        double nearest = double.PositiveInfinity;
        for (int cell = 0; cell < open.Length; cell++)
        {
            int column = cell % Columns, row = cell / Columns;
            if (!open[cell] || onEdge && column > 0 && row > 0 && column < Columns - 1 && row < Rows - 1)
                continue;
            var at = MiddleOf(cell);
            if (onEdge)
                at = new Vec2d(column == 0 ? 0 : column == Columns - 1 ? LengthM : at.X, row == 0 ? 0 : row == Rows - 1 ? WidthM : at.Y);
            double gap = Gap(at), away = (at - p).Length;
            if (gap >= leastM && away < nearest)
                (found, nearest) = (at, away);
            if (gap > widest)
                (furthest, widest) = (at, gap);
        }
        return found ?? furthest;
    }

    /// <summary>Where a line from a point leaves the map, in a direction: 0 is east, 90 north.</summary>
    public Vec2d Edge(Vec2d from, double towardsDeg)
    {
        double x = Math.Cos(towardsDeg * Math.PI / 180), y = Math.Sin(towardsDeg * Math.PI / 180);
        double AlongX() => x > 0 ? (LengthM - from.X) / x : -from.X / x;
        double AlongY() => y > 0 ? (WidthM - from.Y) / y : -from.Y / y;
        double far = Math.Min(Math.Abs(x) < 1e-9 ? double.PositiveInfinity : AlongX(), Math.Abs(y) < 1e-9 ? double.PositiveInfinity : AlongY());
        return OnMap(from + new Vec2d(x, y) * far);
    }

    /// <summary>The last dry place on the way from a point in a direction, before the water or the edge of the map.</summary>
    public Vec2d Waterline(Vec2d from, double towardsDeg)
    {
        var step = new Vec2d(Math.Cos(towardsDeg * Math.PI / 180), Math.Sin(towardsDeg * Math.PI / 180)) * (CellM / 5);
        var at = OnMap(from);
        while (at + step is var next && next == OnMap(next) && !Afloat(next))
            at = next;
        return at;
    }

    /// <summary>The cell a point is in, or the nearest one to a point off the map.</summary>
    public int CellAt(Vec2d p)
        => Math.Clamp((int)(p.Y / CellM), 0, Rows - 1) * Columns + Math.Clamp((int)(p.X / CellM), 0, Columns - 1);

    public Vec2d MiddleOf(int cell) => new((cell % Columns + 0.5) * CellM, (cell / Columns + 0.5) * CellM);

    /// <summary>By cell, whether anybody can cross it: not water or lava, but for bridges and fords.</summary>
    public bool[] OpenCells(GroundClashRulesBlueprint rules)
    {
        var open = new bool[Ground.Length];
        for (int cell = 0; cell < open.Length; cell++)
            open[cell] = IsOpen(cell, rules);
        return open;
    }

    bool IsOpen(int cell, GroundClashRulesBlueprint rules) => WayAt(cell) is GroundWay.Bridge or GroundWay.Ford || rules.GroundSpeed.GetValueOrDefault(Ground[cell], 1) > 0;

    public Vec2d NearestOpen(Vec2d p, GroundClashRulesBlueprint rules)
    {
        p = OnMap(p);
        return IsOpen(CellAt(p), rules) ? p : NearestOpen(p, OpenCells(rules));
    }

    /// <summary>Whether somebody there is on open water, and not in a ford or on a bridge. A vessel is on the water under it.</summary>
    public bool Afloat(Vec2d at, bool vessel = false) => CellAt(at) is var cell && DepthAt(cell) > 0 && (vessel || WayAt(cell) == GroundWay.None);

    /// <summary>By cell, whether a vessel with this draft floats there. Ponds too small to go anywhere in are left out.</summary>
    public bool[] NavigableCells(double draftM)
    {
        const int smallestPond = 12;
        var open = new bool[Ground.Length];
        for (int cell = 0; cell < open.Length; cell++)
            open[cell] = DepthAt(cell) > 0 && DepthAt(cell) >= draftM;
        var seen = new bool[open.Length];
        for (int cell = 0; cell < open.Length; cell++)
        {
            if (!open[cell] || seen[cell])
                continue;
            var water = JoinedTo(cell, open);
            foreach (int wet in water)
                (seen[wet], open[wet]) = (true, water.Count >= smallestPond);
        }
        return open;
    }

    /// <summary>A cell, and all those that one can get to from it over the sides of open ones.</summary>
    public List<int> JoinedTo(int from, bool[] open)
    {
        var joined = new List<int> { from };
        var seen = new bool[open.Length];
        seen[from] = true;
        for (int i = 0; i < joined.Count; i++)
        {
            int cell = joined[i], column = cell % Columns, row = cell / Columns;
            void Join(int c, int r)
            {
                if (c >= 0 && r >= 0 && c < Columns && r < Rows && !seen[r * Columns + c] && open[r * Columns + c])
                {
                    seen[r * Columns + c] = true;
                    joined.Add(r * Columns + c);
                }
            }
            Join(column - 1, row);
            Join(column + 1, row);
            Join(column, row - 1);
            Join(column, row + 1);
        }
        return joined;
    }

    /// <summary>How many metres the ground rises for each one ahead, at the steepest.</summary>
    public double SteepnessAt(int cell)
    {
        int c = cell % Columns, r = cell / Columns;
        double Height(int column, int row) => HeightM[Math.Clamp(row, 0, Rows - 1) * Columns + Math.Clamp(column, 0, Columns - 1)];
        return new Vec2d(Height(c + 1, r) - Height(c - 1, r), Height(c, r + 1) - Height(c, r - 1)).Length / (2 * CellM);
    }

    /// <summary>A point as far as it is on the map and open, else the middle of the nearest cell that is.</summary>
    public Vec2d NearestOpen(Vec2d p, bool[] open)
    {
        p = OnMap(p);
        if (open[CellAt(p)])
            return p;
        var found = p;
        double nearest = double.PositiveInfinity;
        for (int cell = 0; cell < open.Length; cell++)
            if (open[cell] && (MiddleOf(cell) - p).Length is var distance && distance < nearest)
                (found, nearest) = (MiddleOf(cell), distance);
        return found;
    }

    /// <summary>Whether one can go straight from a point to another: all cells that the line touches are open, but for the first, where one is already.</summary>
    public bool Clear(Vec2d from, Vec2d to, bool[] open)
    {
        int column = CellAt(from) % Columns, row = CellAt(from) / Columns, last = CellAt(to);
        var way = to - from;
        int east = way.X > 0 ? 1 : -1, north = way.Y > 0 ? 1 : -1;
        // As shares of the way: to the next side of a cell, and from one to the one after it.
        double acrossX = Math.Abs(way.X) < 1e-9 ? double.PositiveInfinity : ((column + (east > 0 ? 1 : 0)) * CellM - from.X) / way.X, stepX = CellM / Math.Abs(way.X);
        double acrossY = Math.Abs(way.Y) < 1e-9 ? double.PositiveInfinity : ((row + (north > 0 ? 1 : 0)) * CellM - from.Y) / way.Y, stepY = CellM / Math.Abs(way.Y);
        bool Open(int c, int r) => c < 0 || r < 0 || c >= Columns || r >= Rows || open[r * Columns + c];
        for (int i = Columns + Rows; i > 0 && row * Columns + column != last && Math.Min(acrossX, acrossY) <= 1; i--)
        {
            // Through a corner it touches the cells on both sides.
            if (Math.Abs(acrossX - acrossY) < 1e-6 && !(Open(column + east, row) && Open(column, row + north)))
                return false;
            if (acrossX < acrossY)
            {
                column += east;
                acrossX += stepX;
            }
            else
            {
                row += north;
                acrossY += stepY;
            }
            if (!Open(column, row))
                return false;
        }
        return open[last];
    }

    /// <summary>
    /// How much of the height of something at each end of a line can be seen from the other, 0..1. The one looking has their eyes at
    /// nine tenths of their height. Ground and cover between hides from below; the cells of the two ends hide nothing.
    /// </summary>
    public (double OfA, double OfB) Shown(Vec2d a, double tallA, Vec2d b, double tallB)
    {
        int cellA = CellAt(a), cellB = CellAt(b);
        var line = b - a;
        double distance = Math.Max(1, line.Length);
        double groundA = HeightM[cellA], groundB = HeightM[cellB], eyeA = groundA + 0.9 * tallA, eyeB = groundB + 0.9 * tallB;
        // The steepest line up from each eye that something between touches.
        double fromA = double.NegativeInfinity, fromB = double.NegativeInfinity;
        // As steep as this, and nothing of the other end is left to see.
        double hidesB = (groundB + tallB - eyeA) / distance, hidesA = (groundA + tallA - eyeB) / distance;
        int steps = (int)(distance / CellM) + 1;
        // More than any rounding: what is lower than this cannot be steeper, and needs no division. This is where a large clash spends its time.
        const double Slack = 1e-6;
        for (int i = 1; i < steps; i++)
        {
            double share = (double)i / steps;
            int cell = CellAt(a + line * share);
            if (cell == cellA || cell == cellB)
                continue;
            double top = HeightM[cell] + ObstacleM[cell], along = distance * share, riseA = top - eyeA, riseB = top - eyeB;
            bool higherA = riseA > fromA * along - Slack, higherB = riseB > fromB * (distance - along) - Slack;
            if (!higherA && !higherB)
                continue;
            if (higherA)
                fromA = Math.Max(fromA, riseA / along);
            if (higherB)
                fromB = Math.Max(fromB, riseB / (distance - along));
            if (fromA >= hidesB && fromB >= hidesA)
                return (0, 0);
        }
        return (Math.Clamp((groundA + tallA - eyeB - fromB * distance) / tallA, 0, 1), Math.Clamp((groundB + tallB - eyeA - fromA * distance) / tallB, 0, 1));
    }
}
