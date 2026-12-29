using System;
using System.Collections.Generic;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>Ways over a grid of square cells: for units round water, and for the roads of a battlefield that is being made.</summary>
internal static class GroundPaths
{
    static readonly (int Column, int Row)[] _sides = { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) };

    /// <summary>The cheapest way from cell to cell (A*), both ends included; empty when there is none. The same input gives the same way.</summary>
    /// <param name="cost">Of a step to a neighbour, for each cell's length of it; endless where one cannot go.</param>
    /// <param name="least">No step costs less than this for its length.</param>
    public static List<int> Find(int columns, int rows, int from, int to, Func<int, int, double> cost, double least)
    {
        var spent = new double[columns * rows];
        Array.Fill(spent, double.PositiveInfinity);
        var before = new int[spent.Length];
        var done = new bool[spent.Length];
        double Ahead(int cell)
        {
            int c = Math.Abs(cell % columns - to % columns), r = Math.Abs(cell / columns - to / columns);
            return least * (Math.Max(c, r) + (Math.Sqrt(2) - 1) * Math.Min(c, r));
        }
        // The number of the cell settles which of two that are as good comes first.
        var open = new PriorityQueue<int, (double, int)>();
        spent[from] = 0;
        before[from] = -1;
        open.Enqueue(from, (Ahead(from), from));
        while (open.TryDequeue(out int cell, out _))
        {
            if (done[cell])
                continue;
            done[cell] = true;
            if (cell == to)
            {
                var way = new List<int>();
                for (int at = to; at >= 0; at = before[at])
                    way.Add(at);
                way.Reverse();
                return way;
            }
            foreach (var (column, row) in _sides)
            {
                int c = cell % columns + column, r = cell / columns + row;
                if (c < 0 || r < 0 || c >= columns || r >= rows || done[r * columns + c])
                    continue;
                int next = r * columns + c;
                double then = spent[cell] + cost(cell, next) * (column != 0 && row != 0 ? Math.Sqrt(2) : 1);
                if (then < spent[next])
                {
                    (spent[next], before[next]) = (then, cell);
                    open.Enqueue(next, (then + Ahead(next), next));
                }
            }
        }
        return new List<int>();
    }

    /// <summary>
    /// The points at which somebody turns on the way to a place that cannot be reached straight, that place last (or the nearest to it where one
    /// can stand). Empty when there is no way.
    /// </summary>
    /// <param name="slow">How long a cell takes, against one at full speed on good ground.</param>
    public static List<Vec2d> Around(BattleTerrain terrain, Vec2d from, Vec2d to, bool[] open, Func<int, double> slow)
    {
        to = terrain.NearestOpen(to, open);
        int columns = terrain.Columns, start = terrain.CellAt(from);
        var slowness = new double[open.Length];
        double Slow(int cell) => slowness[cell] > 0 ? slowness[cell] : slowness[cell] = slow(cell);
        bool Shut(int cell) => !open[cell] && cell != start;
        // Nor past the corner of a cell that is closed.
        var way = Find(columns, terrain.Rows, start, terrain.CellAt(to), (a, b) => Shut(b) || Shut(a / columns * columns + b % columns) || Shut(b / columns * columns + a % columns)
            ? double.PositiveInfinity : (Slow(a) + Slow(b)) / 2, 0.7);
        var points = new List<Vec2d>();
        if (way.Count == 0)
            return points;
        var stops = new List<Vec2d> { from };
        foreach (int cell in way)
            stops.Add(terrain.MiddleOf(cell));
        stops.Add(to);
        // From each point straight on to the last one that can be reached so. From where it stands to the middle of its own cell it always can.
        for (int at = 0; at < stops.Count - 1;)
        {
            int next = at + 1;
            while (next < stops.Count - 1 && terrain.Clear(stops[at], stops[next + 1], open))
                next++;
            points.Add(stops[at = next]);
        }
        return points;
    }
}
