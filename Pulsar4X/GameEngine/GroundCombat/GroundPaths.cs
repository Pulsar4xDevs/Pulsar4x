using System;
using System.Collections.Generic;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>Ways over a grid of square cells: for units round water, and for the roads of a battlefield that is being made.</summary>
internal static class GroundPaths
{
    static readonly (int Column, int Row)[] _sides = { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) };
    static readonly double Diagonal = Math.Sqrt(2);

    interface ICost
    {
        double Of(int from, int to);
    }

    readonly struct Given(Func<int, int, double> cost) : ICost
    {
        public double Of(int from, int to) => cost(from, to);
    }

    readonly struct Over(int columns, int start, bool[] open, double[] slowness, Func<int, double> slow) : ICost
    {
        double Slow(int cell) => slowness[cell] > 0 ? slowness[cell] : slowness[cell] = slow(cell);
        bool Shut(int cell) => !open[cell] && cell != start;

        // Nor past the corner of a cell that is closed.
        public double Of(int a, int b)
        {
            if (Shut(b))
                return double.PositiveInfinity;
            int rowA = a / columns, rowB = b / columns;
            if (rowA != rowB && a - rowA * columns != b - rowB * columns && (Shut(rowA * columns + b - rowB * columns) || Shut(rowB * columns + a - rowA * columns)))
                return double.PositiveInfinity;
            double slowA = Slow(a);
            return (slowA + Slow(b)) / 2;
        }
    }

    /// <summary>What a search needs, kept to be used again by the next one. One search at a time.</summary>
    internal sealed class Search
    {
        internal double[] Spent = Array.Empty<double>(), Slowness = Array.Empty<double>();
        internal int[] Before = Array.Empty<int>();
        internal bool[] Done = Array.Empty<bool>();
        (double Ahead, int Cell)[] _heap = new (double, int)[256];
        int _count;

        internal void Begin(int cells)
        {
            if (Spent.Length < cells)
                (Spent, Before, Done) = (new double[cells], new int[cells], new bool[cells]);
            Array.Fill(Spent, double.PositiveInfinity, 0, cells);
            Array.Clear(Done, 0, cells);
            _count = 0;
        }

        // The number of the cell settles which of two that are as good comes first.
        static bool First((double Ahead, int Cell) a, (double Ahead, int Cell) b) => a.Ahead < b.Ahead || a.Ahead == b.Ahead && a.Cell < b.Cell;

        internal void Add(double ahead, int cell)
        {
            if (_count == _heap.Length)
                Array.Resize(ref _heap, 2 * _count);
            var entry = (ahead, cell);
            int at = _count++;
            while (at > 0)
            {
                int up = (at - 1) / 2;
                if (!First(entry, _heap[up]))
                    break;
                _heap[at] = _heap[up];
                at = up;
            }
            _heap[at] = entry;
        }

        internal bool Take(out int cell)
        {
            if (_count == 0)
            {
                cell = 0;
                return false;
            }
            cell = _heap[0].Cell;
            var last = _heap[--_count];
            int at = 0;
            while (2 * at + 1 < _count)
            {
                int down = 2 * at + 1;
                if (down + 1 < _count && First(_heap[down + 1], _heap[down]))
                    down++;
                if (!First(_heap[down], last))
                    break;
                _heap[at] = _heap[down];
                at = down;
            }
            _heap[at] = last;
            return true;
        }
    }

    /// <summary>The cheapest way from cell to cell (A*), both ends included; empty when there is none. The same input gives the same way.</summary>
    /// <param name="cost">Of a step to a neighbour, for each cell's length of it; endless where one cannot go.</param>
    /// <param name="least">No step costs less than this for its length.</param>
    public static List<int> Find(int columns, int rows, int from, int to, Func<int, int, double> cost, double least)
        => Find(new Search(), columns, rows, from, to, new Given(cost), least);

    static List<int> Find<T>(Search search, int columns, int rows, int from, int to, T cost, double least) where T : struct, ICost
    {
        search.Begin(columns * rows);
        var (spent, before, done) = (search.Spent, search.Before, search.Done);
        int toColumn = to % columns, toRow = to / columns;
        double Ahead(int c, int r)
        {
            c = Math.Abs(c - toColumn);
            r = Math.Abs(r - toRow);
            return least * (Math.Max(c, r) + (Diagonal - 1) * Math.Min(c, r));
        }
        spent[from] = 0;
        before[from] = -1;
        search.Add(Ahead(from % columns, from / columns), from);
        while (search.Take(out int cell))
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
            int row0 = cell / columns, column0 = cell - row0 * columns;
            double here = spent[cell];
            foreach (var (column, row) in _sides)
            {
                int c = column0 + column, r = row0 + row;
                if (c < 0 || r < 0 || c >= columns || r >= rows || done[r * columns + c])
                    continue;
                int next = r * columns + c;
                double then = here + cost.Of(cell, next) * (column != 0 && row != 0 ? Diagonal : 1);
                if (then < spent[next])
                {
                    (spent[next], before[next]) = (then, cell);
                    search.Add(then + Ahead(c, r), next);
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
    public static List<Vec2d> Around(BattleTerrain terrain, Vec2d from, Vec2d to, bool[] open, Func<int, double> slow, Search? search = null)
    {
        search ??= new Search();
        to = terrain.NearestOpen(to, open);
        int columns = terrain.Columns, start = terrain.CellAt(from);
        if (search.Slowness.Length < open.Length)
            search.Slowness = new double[open.Length];
        else
            Array.Clear(search.Slowness, 0, open.Length);
        var way = Find(search, columns, terrain.Rows, start, terrain.CellAt(to), new Over(columns, start, open, search.Slowness, slow), 0.7);
        var points = new List<Vec2d>();
        if (way.Count == 0)
            return points;
        var stops = new List<Vec2d>(way.Count + 2) { from };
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
