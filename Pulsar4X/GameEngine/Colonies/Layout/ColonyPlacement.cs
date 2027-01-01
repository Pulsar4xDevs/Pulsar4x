using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>
    /// Plots outside any complex on a colony's saved layout, and its roads. A plot goes on the town's streets (<see cref="ColonyTown"/>); the one
    /// exception is a seabed mine, which stands on the sea. No plot, with its bank margin, touches water, frozen water, lava, steep ground, another
    /// plot, a reservation, a growth corridor, a clearance zone or a road, and nothing already placed ever moves.
    /// <para>Roads between places are found by a fixed cost search over the terrain's cells (climbing costs more, existing roads cost less, plots and
    /// reservations are closed), smoothed into curves and checked again over their whole width. A river is crossed only by a straight
    /// bridge between two dry banks; lakes, sea, frozen water and lava are never crossed.</para>
    /// <para>The terrain's regional roads are taken into the layout (<see cref="RerouteRegionalRoads"/>); where one runs through a plot or a
    /// reservation it is routed round it, keeping where it comes from and where it goes.</para>
    /// </summary>
    public static class ColonyPlacement
    {
        /// <summary>Width of a road to a lot that no street fronts, metres.</summary>
        public const double LocalRoadWidthM = 6;

        /// <summary>Ground left between two plots, metres.</summary>
        public const double LotGapM = 6;

        /// <summary>Longest bridge deck, metres.</summary>
        public const double MaxBridgeM = 250;

        const double RingStepM = 40;
        const double ClimbCost = 30;
        const double RoadReuse = 0.35;
        const double BridgeCost = 6;
        const double BridgeFixedM = 150;

        // ----- standalone lots -----

        /// <summary>
        /// A plot for one copy of a facility outside any complex: a freed plot it fits, else a new one on the town's streets.
        /// <paramref name="built"/> false claims it for a queued build. Null, with the reason, when none fits; nothing changes then.
        /// </summary>
        public static ColonyPlot? PlaceStandalone(ColonyLayoutDB layout, string installationId, string designId, string kind, FacilityFootprint footprint,
            bool built, out string? reason)
        {
            reason = null;
            var existing = layout.Plots.FirstOrDefault(p => p.InstallationId == installationId);
            if (existing != null)
                return existing;
            if (kind == OffshoreKind)
                return PlaceOffshore(layout, installationId, designId, footprint, built, out reason);
            var size = FacilityPlot.Of(footprint);
            var plot = layout.Plots.FirstOrDefault(p => p.ComplexId == null && p.Status == PlotStatus.Freed && p.InstallationId == null
                    && size.LengthM <= p.Envelope.Length + 1e-9 && size.WidthM <= p.Envelope.Width + 1e-9)
                ?? ColonyTown.PlaceOnStreet(layout, kind, size, out reason);
            if (plot != null)
            {
                bool kept = layout.Frontage?.Revision == layout.LayoutRevision;
                Claim(layout, plot, installationId, designId, built, size.On(plot.Envelope));
                // The claim itself changes no ground.
                if (kept)
                    layout.Frontage!.Revision = layout.LayoutRevision;
            }
            return plot;
        }

        /// <summary>The kind of a seabed mine (<see cref="ColonyLayouts"/>), the one facility built on water.</summary>
        public const string OffshoreKind = "seabed-mine";

        /// <summary>Size of a seabed mine's shore terminal, metres, and how far from its platform it may stand.</summary>
        public const double TerminalLengthM = 40, TerminalWidthM = 25, TerminalReachM = 600;

        /// <summary>How many terminals are tried for a road before a seabed mine is refused.</summary>
        const int TerminalTries = 48;

        /// <summary>
        /// A seabed mine, the explicit exception to keeping off water: its platform stands wholly on the sea (never a river, lake, ice or lava),
        /// with a small dry shore terminal (a plot of its own, role "<see cref="OffshoreKind"/>-terminal") joined to it by a straight pier, and the
        /// terminal's road to the network. Null, with the reason, when there is no such site.
        /// </summary>
        static ColonyPlot? PlaceOffshore(ColonyLayoutDB layout, string installationId, string designId, FacilityFootprint footprint, bool built, out string? reason)
        {
            reason = null;
            var terrain = layout.Terrain;
            int tried = 0;
            foreach (var rect in Candidates(layout, footprint))
            {
                var area = terrain.BuildableArea;
                if (rect.Corners().Any(p => p.X < area.MinX || p.X > area.MaxX || p.Y < area.MinY || p.Y > area.MaxY))
                    continue;
                if (terrain.CellsUnder(rect.Expanded(ColonyTerrain.BankMarginM).Corners()).Any(c => terrain.Water[c] != TerrainWater.Sea))
                    continue;
                if (!ColonyComplexes.IsFree(layout, rect.Expanded(LotGapM)))
                    continue;
                // The terminal: the nearest dry lot to the platform, on rings round it, that a road reaches.
                for (double radius = Math.Max(rect.Length, rect.Width) / 2 + TerminalWidthM; radius <= TerminalReachM; radius += RingStepM / 2)
                {
                    int around = (int)Math.Ceiling(2 * Math.PI * radius / RingStepM);
                    for (int k = 0; k < around; k++)
                    {
                        double a = 2 * Math.PI * k / around;
                        var at = rect.Centre + new Vec2(Math.Cos(a), Math.Sin(a)) * radius;
                        var terminal = new RotatedRect(at, TerminalLengthM, TerminalWidthM, a + Math.PI / 2);
                        if (!Fits(layout, terminal))
                            continue;
                        // The pier, from the platform's edge to the terminal's sea side, crosses nothing but water and the shore.
                        var pierFrom = rect.Centre + (at - rect.Centre) * (Math.Min(rect.Length, rect.Width) / 2 / radius);
                        var pierTo = terminal.Centre - (at - rect.Centre) * (TerminalWidthM / 2 / radius);
                        if (Obstacles(layout).Any(s => ColonyGeometry.SegmentHitsPolygon(pierFrom, pierTo, s)))
                            continue;
                        if (++tried > TerminalTries)
                            goto none;
                        var road = RoadTo(layout, terminal, null);
                        if (road == null)
                            continue;
                        layout.AllocationCounter++;
                        var plot = new ColonyPlot { Id = $"plot-{layout.AllocationCounter}", Role = OffshoreKind, Envelope = rect };
                        layout.Plots.Add(plot);
                        layout.Plots.Add(new ColonyPlot { Id = plot.Id + "-terminal", Role = OffshoreKind + "-terminal", Status = PlotStatus.Built, Envelope = terminal, Footprint = terminal });
                        road.Id = $"road-{layout.AllocationCounter}";
                        road.Bridges.Insert(0, new ColonyBridge(pierFrom, pierTo));
                        road.Points.InsertRange(0, new[] { pierFrom, pierTo });
                        layout.Roads.Add(road);
                        Claim(layout, plot, installationId, designId, built, rect);
                        return plot;
                    }
                }
            }
            none:
            reason = "No room for a seabed mine: no open sea inside the colony's ground has a dry shore within reach for its terminal.";
            return null;
        }

        static void Claim(ColonyLayoutDB layout, ColonyPlot plot, string installationId, string designId, bool built, RotatedRect footprint)
        {
            plot.Status = built ? PlotStatus.Built : PlotStatus.Queued;
            plot.InstallationId = installationId;
            plot.DesignId = designId;
            plot.Footprint = footprint;
            layout.AllocationCounter++;
            layout.LayoutRevision++;
        }

        /// <summary>A removed or cancelled standalone facility leaves its lot and road, free for a later one that fits.</summary>
        public static void Free(ColonyLayoutDB layout, string installationId)
        {
            var plot = layout.Plots.FirstOrDefault(p => p.InstallationId == installationId && p.ComplexId == null);
            if (plot == null)
                return;
            plot.Status = PlotStatus.Freed;
            plot.InstallationId = null;
            plot.DesignId = null;
            plot.Footprint = null;
            layout.LayoutRevision++;
        }

        /// <summary>Whether a lot fits the ground and is clear of every plot, reservation, zone and road.</summary>
        public static bool Fits(ColonyLayoutDB layout, RotatedRect rect) => new Occupancy(layout).Fits(rect);

        /// <summary>
        /// What stands, is reserved or kept clear on a layout, and its roads, bucketed by place so that a test of one lot looks only at what is
        /// near it. Made once for many tests while the layout does not change.
        /// </summary>
        internal sealed class Occupancy
        {
            const double BucketM = 250;

            readonly ColonyLayoutDB _layout;
            readonly List<IReadOnlyList<Vec2>> _shapes = new();
            readonly List<(double MinX, double MinY, double MaxX, double MaxY)> _boxes = new();
            readonly List<(Vec2 A, Vec2 B, double HalfWidth, ColonyLayoutRoad Road)> _pieces = new();
            readonly Dictionary<(int, int), List<int>> _shapeBuckets = new(), _pieceBuckets = new();
            int[] _seen = Array.Empty<int>();
            int _stamp;

            /// <summary>The ground in squares of <see cref="SquareM"/>: true where the whole square is under one shape, or its ground takes no building.</summary>
            readonly bool[] _taken;
            readonly int _columns, _rows;
            const double SquareM = 10;

            /// <param name="but">A plot left out, to test its own growth.</param>
            public Occupancy(ColonyLayoutDB layout, ColonyPlot? but = null)
            {
                _layout = layout;
                var terrain = layout.Terrain;
                (_columns, _rows) = ((int)(terrain.LengthM / SquareM), (int)(terrain.WidthM / SquareM));
                _taken = new bool[_columns * _rows];
                for (int cell = 0; cell < terrain.Columns * terrain.Rows; cell++)
                    if (terrain.Water[cell] != TerrainWater.None || terrain.SteepnessAt(cell) > ColonyTerrain.BuildingSlopeLimit)
                    {
                        var m = terrain.MiddleOf(cell);
                        Take(new RotatedRect(m, terrain.CellM, terrain.CellM, 0).Corners());
                    }
                foreach (var shape in Obstacles(layout, but))
                    Add(shape);
                foreach (var road in layout.Roads)
                    Add(road, 1);
            }

            public void Add(IReadOnlyList<Vec2> shape)
            {
                _shapes.Add(shape);
                _boxes.Add(Box(shape, 0));
                Bucket(_shapeBuckets, _shapes.Count - 1, _boxes[^1]);
                Seen();
                Take(shape);
            }

            /// <summary>Marks the squares wholly inside a convex shape.</summary>
            void Take(IReadOnlyList<Vec2> shape)
            {
                var o = _layout.Terrain.Frame.OriginInTerrainM;
                var (minX, minY, maxX, maxY) = Box(shape, 0);
                bool turned = Vec2.Cross(shape[1] - shape[0], shape[2] - shape[1]) < 0;
                for (int row = Math.Max(0, (int)((minY + o.Y) / SquareM)); row < _rows && row * SquareM - o.Y < maxY; row++)
                    for (int column = Math.Max(0, (int)((minX + o.X) / SquareM)); column < _columns && column * SquareM - o.X < maxX; column++)
                    {
                        // Inside every edge by the square's own half size across that edge.
                        var middle = new Vec2((column + 0.5) * SquareM - o.X, (row + 0.5) * SquareM - o.Y);
                        bool inside = true;
                        for (int i = 0, j = shape.Count - 1; inside && i < shape.Count; j = i++)
                        {
                            var edge = shape[i] - shape[j];
                            double from = Vec2.Cross(edge, middle - shape[j]) * (turned ? -1 : 1);
                            inside = from >= (Math.Abs(edge.X) + Math.Abs(edge.Y)) * SquareM / 2 - 1e-6;
                        }
                        if (inside)
                            _taken[row * _columns + column] = true;
                    }
            }

            /// <summary>Whether any of a few points spread over a lot is on a taken square, so it cannot fit: a quick answer before <see cref="Fits"/>.</summary>
            bool Taken(RotatedRect rect)
            {
                var o = _layout.Terrain.Frame.OriginInTerrainM;
                Vec2 along = rect.Along * (rect.Length * 0.2425), across = rect.Across * (rect.Width * 0.2425);
                for (int i = -2; i <= 2; i++)
                    for (int j = -2; j <= 2; j++)
                    {
                        var p = rect.Centre + along * i + across * j;
                        int column = (int)Math.Floor((p.X + o.X) / SquareM), row = (int)Math.Floor((p.Y + o.Y) / SquareM);
                        if (column < 0 || row < 0 || column >= _columns || row >= _rows || _taken[row * _columns + column])
                            return true;
                    }
                return false;
            }

            /// <summary>Adds a road from one of its points on.</summary>
            public void Add(ColonyLayoutRoad road, int first)
            {
                for (int i = first; i < road.Points.Count; i++)
                {
                    _pieces.Add((road.Points[i - 1], road.Points[i], road.WidthM / 2, road));
                    Bucket(_pieceBuckets, _pieces.Count - 1, Box(new[] { road.Points[i - 1], road.Points[i] }, road.WidthM / 2));
                }
                Seen();
            }

            void Seen()
            {
                if (_seen.Length < Math.Max(_shapes.Count, _pieces.Count))
                    Array.Resize(ref _seen, 2 * Math.Max(_shapes.Count, _pieces.Count));
            }

            static (double MinX, double MinY, double MaxX, double MaxY) Box(IReadOnlyList<Vec2> points, double margin)
            {
                double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
                foreach (var p in points)
                    (minX, minY, maxX, maxY) = (Math.Min(minX, p.X), Math.Min(minY, p.Y), Math.Max(maxX, p.X), Math.Max(maxY, p.Y));
                return (minX - margin, minY - margin, maxX + margin, maxY + margin);
            }

            static void Bucket(Dictionary<(int, int), List<int>> buckets, int index, (double MinX, double MinY, double MaxX, double MaxY) box)
            {
                for (int i = (int)Math.Floor(box.MinX / BucketM); i <= (int)Math.Floor(box.MaxX / BucketM); i++)
                    for (int j = (int)Math.Floor(box.MinY / BucketM); j <= (int)Math.Floor(box.MaxY / BucketM); j++)
                    {
                        if (!buckets.TryGetValue((i, j), out var list))
                            buckets[(i, j)] = list = new List<int>();
                        list.Add(index);
                    }
            }

            readonly List<int> _near = new();

            /// <summary>Each index bucketed near a box, once, in <see cref="_near"/>.</summary>
            List<int> Near(Dictionary<(int, int), List<int>> buckets, (double MinX, double MinY, double MaxX, double MaxY) box)
            {
                _stamp++;
                _near.Clear();
                for (int i = (int)Math.Floor(box.MinX / BucketM); i <= (int)Math.Floor(box.MaxX / BucketM); i++)
                    for (int j = (int)Math.Floor(box.MinY / BucketM); j <= (int)Math.Floor(box.MaxY / BucketM); j++)
                        if (buckets.TryGetValue((i, j), out var list))
                            foreach (int index in list)
                                if (_seen[index] != _stamp)
                                {
                                    _seen[index] = _stamp;
                                    _near.Add(index);
                                }
                return _near;
            }

            /// <summary>Whether a shape shares no ground with any plot, reserved boundary, growth corridor or clearance zone (as <see cref="ColonyComplexes.IsFree"/>).</summary>
            public bool Free(IReadOnlyList<Vec2> shape)
            {
                var box = Box(shape, 0);
                foreach (int i in Near(_shapeBuckets, box))
                    if (_boxes[i].MinX <= box.MaxX && _boxes[i].MaxX >= box.MinX && _boxes[i].MinY <= box.MaxY && _boxes[i].MaxY >= box.MinY
                        && ColonyGeometry.PolygonsOverlap(shape, _shapes[i]))
                        return false;
                return true;
            }

            /// <summary>Whether any road, other than <paramref name="off"/>, runs into a shape.</summary>
            public bool Crossed(IReadOnlyList<Vec2> shape, ColonyLayoutRoad? off = null)
            {
                foreach (int i in Near(_pieceBuckets, Box(shape, 0)))
                    if (_pieces[i].Road != off && ColonyGeometry.SegmentHitsPolygon(_pieces[i].A, _pieces[i].B, shape))
                        return true;
                return false;
            }

            /// <summary>Whether a lot fits: clear of every plot, reservation and zone by <see cref="LotGapM"/>, of every road by <see cref="ColonyTown.VergeM"/>, and on ground it fits.</summary>
            /// <param name="fall">The fall of the ground across it.</param>
            public bool Fits(RotatedRect rect, out double fall)
            {
                fall = 0;
                if (Taken(rect) || !Free(rect.Expanded(LotGapM).Corners()))
                    return false;
                var box = Box(rect.Expanded(LotGapM).Corners(), 0);
                foreach (int i in Near(_pieceBuckets, box))
                    if (Math.Min(_pieces[i].A.X, _pieces[i].B.X) <= box.MaxX + _pieces[i].HalfWidth && Math.Max(_pieces[i].A.X, _pieces[i].B.X) >= box.MinX - _pieces[i].HalfWidth
                        && Math.Min(_pieces[i].A.Y, _pieces[i].B.Y) <= box.MaxY + _pieces[i].HalfWidth && Math.Max(_pieces[i].A.Y, _pieces[i].B.Y) >= box.MinY - _pieces[i].HalfWidth
                        && ColonyGeometry.SegmentHitsPolygon(_pieces[i].A, _pieces[i].B, rect.Expanded(ColonyTown.VergeM - 0.01 + _pieces[i].HalfWidth).Corners()))
                        return false;
                var check = _layout.Terrain.Check(rect, ColonyTerrain.BuildingSlopeLimit);
                fall = check.SpreadSlope * Math.Max(rect.Length, rect.Width);
                return check.Fits;
            }

            public bool Fits(RotatedRect rect) => Fits(rect, out _);
        }

        /// <summary>
        /// Places to try off the streets, in a fixed order: rings round the town's middle (<see cref="ColonyComplexes.TownCentre"/>) outward, and at
        /// each point the contour heading and the other axis (on flat ground, round the middle).
        /// </summary>
        internal static IEnumerable<RotatedRect> Candidates(ColonyLayoutDB layout, FacilityFootprint footprint)
        {
            var terrain = layout.Terrain;
            var area = terrain.BuildableArea;
            var middle = ColonyComplexes.TownCentre(layout);
            double reach = Math.Max(Math.Max(Math.Abs(area.MinX - middle.X), Math.Abs(area.MaxX - middle.X)), Math.Max(Math.Abs(area.MinY - middle.Y), Math.Abs(area.MaxY - middle.Y)));
            double step = Math.Max(RingStepM, Math.Min(footprint.LengthM, footprint.WidthM) / 2);
            for (double radius = 0; radius <= reach * 1.42; radius += step)
            {
                int around = radius < 1 ? 1 : (int)Math.Ceiling(2 * Math.PI * radius / step);
                for (int k = 0; k < around; k++)
                {
                    double a = 2 * Math.PI * k / around;
                    var centre = middle + new Vec2(radius * Math.Cos(a), radius * Math.Sin(a));
                    if (centre.X < area.MinX || centre.X > area.MaxX || centre.Y < area.MinY || centre.Y > area.MaxY)
                        continue;
                    double heading = terrain.ContourHeadingRad(centre) ?? a + Math.PI / 2;
                    foreach (double h in new[] { heading, heading + Math.PI / 2 })
                        yield return new RotatedRect(centre, footprint.LengthM, footprint.WidthM, h);
                }
            }
        }

        static Vec2? NearestRoadPoint(ColonyLayoutDB layout, Vec2 p)
        {
            Vec2? best = null;
            double bestD = double.PositiveInfinity;
            foreach (var road in layout.Roads.Where(r => r.Kind is LayoutRoadKind.Local or LayoutRoadKind.Main or LayoutRoadKind.Regional))
                for (int i = 1; i < road.Points.Count; i++)
                {
                    var q = Closest(road.Points[i - 1], road.Points[i], p);
                    double d = (q - p).Length;
                    if (d < bestD)
                        (bestD, best) = (d, q);
                }
            return best;
        }

        /// <summary>How far a point is from a road's middle line, metres.</summary>
        internal static double DistanceTo(ColonyLayoutRoad road, Vec2 p)
        {
            double nearest = double.PositiveInfinity;
            for (int i = 1; i < road.Points.Count; i++)
                nearest = Math.Min(nearest, (Closest(road.Points[i - 1], road.Points[i], p) - p).Length);
            return nearest;
        }

        static Vec2 Closest(Vec2 a, Vec2 b, Vec2 p)
        {
            var ab = b - a;
            double l2 = ab.X * ab.X + ab.Y * ab.Y;
            if (l2 < 1e-12)
                return a;
            double t = Math.Clamp(((p - a).X * ab.X + (p - a).Y * ab.Y) / l2, 0, 1);
            return a + ab * t;
        }

        /// <summary>
        /// The road from a lot's entrance, the middle of its long side toward the network, to the nearest road. Null when none reaches it.
        /// With no road yet, the lot starts the network with a stub at its entrance.
        /// </summary>
        static ColonyLayoutRoad? RoadTo(ColonyLayoutDB layout, RotatedRect lot, Grid? grid)
        {
            var target = NearestRoadPoint(layout, lot.Centre);
            var side = lot.Across;
            if (target is { } t && Dot(t - lot.Centre, side) < 0)
                side = side * -1;
            return RoadFrom(layout, lot.Centre + side * (lot.Width / 2), side, lot, grid: grid);
        }

        /// <summary>
        /// A local road from a door facing <paramref name="side"/> to the nearest road of the network, leaving it straight for a few metres first;
        /// with no road yet, a stub that starts the network. <paramref name="extra"/> is ground not yet in the layout that it keeps out of.
        /// <paramref name="grid"/>, when given, is the search grid of the layout as it is, made once for many tries.
        /// </summary>
        static ColonyLayoutRoad? RoadFrom(ColonyLayoutDB layout, Vec2 door, Vec2 side, RotatedRect? extra, ColonyPlot? own = null, Grid? grid = null)
        {
            var entrance = door + side * (LotGapM + LocalRoadWidthM / 2 + 1);
            // The first road of the network reaches two cells out, so that the next joins it in the open, not at the door.
            var points = new List<Vec2> { door, entrance + side * (2 * layout.Terrain.CellM) };
            var bridges = new List<ColonyBridge>();
            if (NearestRoadPoint(layout, door) != null)
            {
                grid ??= new Grid(layout, LocalRoadWidthM, null, null);
                // The lot being tried is closed for this search only.
                var closed = extra is { } lot ? grid.Close(lot.Corners()) : new List<int>();
                var routed = grid.Route(entrance, null);
                grid.Reopen(closed);
                if (routed == null)
                    return null;
                (points, bridges) = routed.Value;
                points.Insert(0, door);
            }
            // The search keeps to open cells, but its ends (the door, and the step onto the road it joins) do not: a road whose middle line
            // runs into a plot, its own lot included, is refused. It may meet a plot's edge, at a door.
            var plots = layout.Plots.Where(p => p != own).Select(p => p.Envelope).ToList();
            if ((extra ?? own?.Footprint) is { } self)
                plots.Add(self);
            var inner = plots.Where(p => p.Length > 1 && p.Width > 1).Select(p => (p with { Length = p.Length - 1, Width = p.Width - 1 }).Corners()).ToList();
            for (int i = 1; i < points.Count; i++)
                if (inner.Any(p => ColonyGeometry.SegmentHitsPolygon(points[i - 1], points[i], p)))
                    return null;
            return new ColonyLayoutRoad { Kind = LayoutRoadKind.Local, WidthM = LocalRoadWidthM, Points = points, Bridges = bridges };
        }

        // ----- complexes on the network -----

        /// <summary>
        /// Joins a complex's own ways to the road network. Its gate is where a service way reaches its anchor edge: the main street leaves it there
        /// (<see cref="ColonyTown.LayMainStreet"/>). When the ground takes no street, or no way reaches that edge, a road is found from each end of a
        /// way on the reserved boundary instead. False when none could be. These roads go with the complex when it is released.
        /// </summary>
        public static bool ConnectComplex(ColonyLayoutDB layout, ColonyComplex complex)
        {
            string id = $"{complex.Id}-way-gate";
            if (layout.Roads.Any(r => r.Id.StartsWith(id, StringComparison.Ordinal)))
                return true;
            var t = complex.Transform;
            var along = new Vec2(Math.Cos(t.HeadingRad), Math.Sin(t.HeadingRad));
            var outward = ColonyComplexes.Outward(t);
            double Along(Vec2 p) => Dot(p - t.OriginM, along);
            double min = complex.ReservedBoundary.Min(Along), max = complex.ReservedBoundary.Max(Along);
            var ends = layout.Roads.Where(r => r.Id.StartsWith(complex.Id + "-way-", StringComparison.Ordinal) && r.Kind == LayoutRoadKind.Service)
                .SelectMany(r => new[] { r.Points[0], r.Points[^1] }).ToList();
            var gates = ends.Where(p => Math.Abs(Dot(p - t.OriginM, outward)) < 1).Select(p => (Door: p, Side: outward * -1)).ToList();
            foreach (var (door, side) in gates)
                if (ColonyTown.LayMainStreet(layout, id, door, side))
                    return true;
            gates.AddRange(ends.Where(p => Math.Abs(Along(p) - min) < 1).Select(p => (p, along * -1)));
            gates.AddRange(ends.Where(p => Math.Abs(Along(p) - max) < 1).Select(p => (p, along)));
            foreach (var (door, side) in gates)
                if (RoadFrom(layout, door, side, null) is { } road)
                {
                    road.Id = id;
                    layout.Roads.Add(road);
                    layout.LayoutRevision++;
                    return true;
                }
            return false;
        }

        /// <summary>A road on from a street's end to the nearest road of the network; null when none is found.</summary>
        internal static ColonyLayoutRoad? RoadOn(ColonyLayoutDB layout, Vec2 end, Vec2 way) => RoadFrom(layout, end, way, null);

        /// <summary>
        /// Road searches of one layout as it is, on one search grid made at the first search: the same roads as <see cref="RoadOn"/>, without
        /// making the grid again for each try.
        /// </summary>
        internal sealed class RoadSearch
        {
            readonly ColonyLayoutDB _layout;
            Grid? _grid;

            public RoadSearch(ColonyLayoutDB layout) => _layout = layout;

            public ColonyLayoutRoad? RoadOn(Vec2 end, Vec2 way)
            {
                _grid ??= new Grid(_layout, LocalRoadWidthM, null, null);
                return RoadFrom(_layout, end, way, null, grid: _grid);
            }
        }

        /// <summary>Whether a footprint has a road at its side: one that is not a taxiway, no further than <see cref="LotGapM"/> and a metre and a half from it.</summary>
        public static bool Reached(ColonyLayoutDB layout, RotatedRect footprint)
        {
            foreach (var road in layout.Roads.Where(r => r.Kind != LayoutRoadKind.Taxiway))
            {
                var corners = footprint.Expanded(LotGapM + road.WidthM / 2 + 1.5).Corners();
                for (int i = 1; i < road.Points.Count; i++)
                    if (ColonyGeometry.SegmentHitsPolygon(road.Points[i - 1], road.Points[i], corners))
                        return true;
            }
            return false;
        }

        /// <summary>
        /// Gives a complex's member a road when it has none at its side: a straight drive to the nearest of its complex's own service ways that
        /// runs through no other plot, else a local road from its side toward the colony's middle (its anchor edge) to the network. False when
        /// neither is found.
        /// </summary>
        public static bool ConnectPlot(ColonyLayoutDB layout, ColonyPlot plot)
        {
            if (plot.Footprint is not { } f || Reached(layout, f))
                return true;
            var complex = layout.Complexes.FirstOrDefault(c => c.Id == plot.ComplexId);
            string prefix = complex == null ? "road-" : complex.Id + "-way-drive-";
            if (complex != null)
            {
                var others = layout.Plots.Where(p => p != plot).Select(p => p.Envelope.Corners()).ToList();
                (Vec2 From, Vec2 To)? best = null;
                foreach (var way in layout.Roads.Where(r => r.Id.StartsWith(complex.Id + "-way-", StringComparison.Ordinal) && r.Kind == LayoutRoadKind.Service))
                    foreach (var side in new[] { f.Along, f.Along * -1, f.Across, f.Across * -1 })
                    {
                        var door = f.Centre + side * (Math.Abs(Dot(side, f.Along)) > 0.5 ? f.Length / 2 : f.Width / 2);
                        for (int i = 1; i < way.Points.Count; i++)
                        {
                            var to = Closest(way.Points[i - 1], way.Points[i], door);
                            if (Dot(to - door, side) <= 1e-6 || best is { } b && (b.To - b.From).Length <= (to - door).Length)
                                continue;
                            var band = new RotatedRect((door + to) * 0.5, (to - door).Length, LocalRoadWidthM, Math.Atan2((to - door).Y, (to - door).X));
                            var bandCorners = band.Corners();
                            if (layout.Terrain.CellsUnder(bandCorners).Any(c => layout.Terrain.Water[c] != TerrainWater.None)
                                || others.Any(o => ColonyGeometry.PolygonsOverlap(bandCorners, o)))
                                continue;
                            best = (door, to);
                        }
                    }
                if (best is { } drive)
                {
                    layout.Roads.Add(new ColonyLayoutRoad { Id = prefix + plot.Id, Kind = LayoutRoadKind.Service, WidthM = LocalRoadWidthM, Points = new List<Vec2> { drive.From, drive.To } });
                    layout.LayoutRevision++;
                    return true;
                }
            }
            var toward = complex == null ? f.Across : ColonyComplexes.Outward(complex.Transform) * -1;
            var road = RoadFrom(layout, f.Centre + toward * (Math.Abs(Dot(toward, f.Across)) > 0.5 ? f.Width / 2 : f.Length / 2), toward, null, plot);
            if (road == null)
                return false;
            road.Id = prefix + plot.Id;
            layout.Roads.Add(road);
            layout.LayoutRevision++;
            return true;
        }

        static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;

        // ----- regional roads -----

        /// <summary>
        /// Takes the terrain's regional roads into the layout, and routes any that runs through a plot, a reservation, a growth corridor or a
        /// clearance zone round it, from the same origin to the same destination, following the terrain and bridging rivers. A road with no
        /// way round is left out: it never runs over a runway or through a building. True when any road changed.
        /// </summary>
        public static bool RerouteRegionalRoads(ColonyLayoutDB layout)
        {
            bool changed = false;
            foreach (var regional in layout.Terrain.RegionalRoads)
            {
                var road = layout.Roads.FirstOrDefault(r => r.RegionalRoadId == regional.Id);
                bool known = road != null;
                if (road == null)
                {
                    road = new ColonyLayoutRoad
                    {
                        Id = "road-" + regional.Id, Kind = LayoutRoadKind.Regional, WidthM = ColonyTerrain.RegionalRoadWidthM, RegionalRoadId = regional.Id,
                        Points = DryPoints(regional), Bridges = BridgesOf(regional), OriginM = regional.OriginM, DestinationM = regional.DestinationM,
                    };
                    layout.Roads.Add(road);
                }
                changed |= !known;
                if (!Obstructed(layout, road) && !CrossesNonRiverWater(layout, road))
                    continue;
                var grid = new Grid(layout, road.WidthM, null, road);
                var routed = grid.Route(regional.OriginM, regional.DestinationM);
                if (routed == null)
                {
                    layout.Roads.Remove(road);
                    changed |= known;
                    continue;
                }
                road.Points = routed.Value.Points;
                road.Points.Insert(0, regional.OriginM);
                road.Bridges = routed.Value.Bridges;
                changed = true;
            }
            if (changed)
                layout.LayoutRevision++;
            return changed;
        }

        /// <summary>The road's points less those over water, so each bridge is one straight segment between its banks.</summary>
        static List<Vec2> DryPoints(ColonyRegionalRoad road)
        {
            var points = new List<Vec2>();
            for (int i = 0; i < road.PointsM.Count; i++)
                if (i == 0 || i == road.PointsM.Count - 1 || i >= road.Bridge.Count || !road.Bridge[i])
                    points.Add(road.PointsM[i]);
            return points;
        }

        static List<ColonyBridge> BridgesOf(ColonyRegionalRoad road)
        {
            var bridges = new List<ColonyBridge>();
            for (int i = 0; i < road.PointsM.Count; i++)
            {
                if (i >= road.Bridge.Count || !road.Bridge[i])
                    continue;
                int j = i;
                while (j + 1 < road.PointsM.Count && j + 1 < road.Bridge.Count && road.Bridge[j + 1])
                    j++;
                bridges.Add(new ColonyBridge(road.PointsM[Math.Max(0, i - 1)], road.PointsM[Math.Min(road.PointsM.Count - 1, j + 1)]));
                i = j;
            }
            return bridges;
        }

        /// <summary>Whether any segment of a road crosses a lake, sea, frozen water or lava cell.</summary>
        public static bool CrossesNonRiverWater(ColonyLayoutDB layout, ColonyLayoutRoad road)
        {
            for (int i = 1; i < road.Points.Count; i++)
            {
                var a = road.Points[i - 1];
                var b = road.Points[i];
                var d = b - a;
                if (d.Length < 1e-6)
                    continue;
                var band = new RotatedRect((a + b) * 0.5, d.Length, Math.Max(1, road.WidthM), Math.Atan2(d.Y, d.X));
                foreach (int cell in layout.Terrain.CellsUnder(band.Corners()))
                    if (layout.Terrain.Water[cell] is TerrainWater.Lake or TerrainWater.Sea or TerrainWater.Frozen or TerrainWater.Lava)
                        return true;
            }
            return false;
        }

        /// <summary>Whether a road runs through any plot, reserved boundary, growth corridor or clearance zone.</summary>
        public static bool Obstructed(ColonyLayoutDB layout, ColonyLayoutRoad road)
        {
            var shapes = Obstacles(layout).ToList();
            for (int i = 1; i < road.Points.Count; i++)
                foreach (var shape in shapes)
                    if (ColonyGeometry.SegmentHitsPolygon(road.Points[i - 1], road.Points[i], shape))
                        return true;
            return false;
        }

        static IEnumerable<IReadOnlyList<Vec2>> Obstacles(ColonyLayoutDB layout, ColonyPlot? but = null)
        {
            foreach (var plot in layout.Plots.Where(p => p != but))
                yield return plot.Envelope.Corners();
            foreach (var complex in layout.Complexes)
            {
                if (complex.ReservedBoundary.Count > 2)
                    yield return complex.ReservedBoundary;
                if (complex.GrowthCorridor is { } corridor)
                    yield return corridor.Corners();
            }
            foreach (var zone in layout.ClearanceZones)
                yield return zone.Polygon;
        }

        // ----- the search -----

        /// <summary>The terrain's cells, closed where a road may not go, with the cost of each step.</summary>
        sealed class Grid
        {
            readonly ColonyLayoutDB _layout;
            readonly ColonyTerrain _terrain;
            readonly bool[] _closed;
            readonly bool[] _onRoad;
            readonly double _halfWidth;
            readonly List<IReadOnlyList<Vec2>> _obstacles;

            /// <param name="extra">A lot not yet in the layout, closed as well.</param>
            /// <param name="self">A road being rerouted: its own cells do not count as network.</param>
            public Grid(ColonyLayoutDB layout, double width, RotatedRect? extra, ColonyLayoutRoad? self)
            {
                _layout = layout;
                _terrain = layout.Terrain;
                _halfWidth = width / 2;
                int cells = _terrain.Columns * _terrain.Rows;
                _closed = new bool[cells];
                _onRoad = new bool[cells];
                _obstacles = Obstacles(layout).ToList();
                if (extra is { } lot)
                    _obstacles.Add(lot.Corners());
                foreach (var shape in _obstacles)
                    foreach (int cell in _terrain.CellsUnder(Grow(shape, _halfWidth + 1)))
                        _closed[cell] = true;
                for (int i = 0; i < cells; i++)
                    if (_terrain.Water[i] != TerrainWater.None)
                        _closed[i] = true;
                foreach (var road in layout.Roads.Where(r => r != self && r.Kind is LayoutRoadKind.Local or LayoutRoadKind.Main or LayoutRoadKind.Regional))
                    for (int i = 1; i < road.Points.Count; i++)
                    {
                        var a = road.Points[i - 1];
                        var b = road.Points[i];
                        int n = Math.Max(1, (int)Math.Ceiling((b - a).Length / (_terrain.CellM / 2)));
                        for (int k = 0; k <= n; k++)
                        {
                            int cell = _terrain.CellAt(a + (b - a) * (k / (double)n));
                            if (cell >= 0)
                                _onRoad[cell] = true;
                        }
                    }
            }

            /// <summary>Closes the cells under a shape and its margin that are open; returns those, for <see cref="Reopen"/>.</summary>
            public List<int> Close(IReadOnlyList<Vec2> shape)
            {
                var closed = new List<int>();
                foreach (int cell in _terrain.CellsUnder(Grow(shape, _halfWidth + 1)))
                    if (!_closed[cell])
                    {
                        _closed[cell] = true;
                        closed.Add(cell);
                    }
                return closed;
            }

            public void Reopen(List<int> cells)
            {
                foreach (int cell in cells)
                    _closed[cell] = false;
            }

            /// <summary>A polygon pushed out from its middle by <paramref name="margin"/>; enough for the convex shapes plots and zones are.</summary>
            static Vec2[] Grow(IReadOnlyList<Vec2> shape, double margin)
            {
                var mid = new Vec2(shape.Average(p => p.X), shape.Average(p => p.Y));
                return shape.Select(p => { var d = p - mid; double l = d.Length; return l < 1e-9 ? p : p + d * (margin / l); }).ToArray();
            }

            static readonly (int dc, int dr)[] Steps = { (1, 0), (0, 1), (-1, 0), (0, -1), (1, 1), (-1, 1), (-1, -1), (1, -1) };

            /// <summary>
            /// The cheapest way from <paramref name="from"/> to <paramref name="to"/>, or with <paramref name="to"/> null to the nearest cell of a
            /// road. The points (without <paramref name="from"/>, ending at <paramref name="to"/> or on the road) and the bridges. Null when none.
            /// </summary>
            public (List<Vec2> Points, List<ColonyBridge> Bridges)? Route(Vec2 from, Vec2? to)
            {
                int columns = _terrain.Columns, rows = _terrain.Rows;
                int start = _terrain.CellAt(from);
                int goal = to is { } g ? _terrain.CellAt(g) : -1;
                if (start < 0 || to != null && goal < 0)
                    return null;
                // The ends of a regional road are at the map's edge and may be inside closed ground; they are opened. A branch may end on a
                // road cell that is closed (one shared with a small lot): the search stops there, so it never goes on through it.
                bool Open(int cell) => !_closed[cell] || cell == start || cell == goal || to == null && _onRoad[cell];
                if (!Open(start))
                    return null;
                var cost = new Dictionary<int, double> { [start] = 0 };
                var came = new Dictionary<int, (int From, bool Bridge)>();
                var queue = new PriorityQueue<int, (double, int)>();
                queue.Enqueue(start, (0, start));
                int found = -1;
                Vec2 goalAt = to ?? from;
                while (queue.TryDequeue(out int cell, out var key))
                {
                    if (key.Item1 > cost[cell] + Heuristic(cell, to) + 1e-9)
                        continue;
                    if (cell == goal || to == null && _onRoad[cell] && cell != start)
                    {
                        found = cell;
                        break;
                    }
                    int c = cell % columns, r = cell / columns;
                    double h0 = _terrain.HeightsM[cell];
                    foreach (var (dc, dr) in Steps)
                    {
                        int nc = c + dc, nr = r + dr;
                        if (nc < 0 || nr < 0 || nc >= columns || nr >= rows)
                            continue;
                        int next = nr * columns + nc;
                        double length = _terrain.CellM * Math.Sqrt(dc * dc + dr * dr);
                        if (Open(next))
                        {
                            // Diagonals may not cut the corner of closed ground.
                            if (dc != 0 && dr != 0 && (!Open(r * columns + nc) || !Open(nr * columns + c)))
                                continue;
                            double climb = Math.Abs(_terrain.HeightsM[next] - h0) / length;
                            double step = length * (1 + ClimbCost * climb * climb * 10 + ClimbCost * climb) * (_onRoad[next] ? RoadReuse : 1);
                            Relax(cell, next, cost[cell] + step, false);
                        }
                        else if (_terrain.Water[next] == TerrainWater.River)
                        {
                            // A straight bridge over the river from this bank to the first dry cell beyond it.
                            int k = 1;
                            int bc = nc, br = nr;
                            while (k * length <= MaxBridgeM && bc >= 0 && br >= 0 && bc < columns && br < rows && _terrain.Water[br * columns + bc] == TerrainWater.River)
                                (bc, br, k) = (bc + dc, br + dr, k + 1);
                            if (k * length > MaxBridgeM || bc < 0 || br < 0 || bc >= columns || br >= rows)
                                continue;
                            int land = br * columns + bc;
                            if (!Open(land))
                                continue;
                            Relax(cell, land, cost[cell] + k * length * BridgeCost + BridgeFixedM, true);
                        }
                    }
                }
                if (found < 0)
                    return null;

                void Relax(int cell, int next, double total, bool bridge)
                {
                    if (cost.TryGetValue(next, out double old) && old <= total + 1e-9)
                        return;
                    cost[next] = total;
                    came[next] = (cell, bridge);
                    queue.Enqueue(next, (total + Heuristic(next, to), next));
                }

                // Back along the way, cell middles, with the bridges as pairs of banks.
                var cells = new List<(int Cell, bool BridgeIn)>();
                for (int at = found; at != start; at = came[at].From)
                    cells.Add((at, came[at].Bridge));
                cells.Reverse();
                var raw = new List<Vec2> { from };
                var bridgeAt = new List<bool> { false };
                foreach (var (cell, bridgeIn) in cells)
                {
                    raw.Add(_terrain.MiddleOf(cell));
                    bridgeAt.Add(bridgeIn);
                }
                if (to is { } end)
                    raw[^1] = end;
                else if (NearestRoadPoint(_layout, raw[^1]) is { } onRoad && (onRoad - raw[^1]).Length < _terrain.CellM * 1.5)
                    raw.Add(onRoad);
                if (raw.Count > bridgeAt.Count)
                    bridgeAt.Add(false);
                var (points, bridges) = Smooth(raw, bridgeAt);
                points.RemoveAt(0);
                return (points, bridges);
            }

            double Heuristic(int cell, Vec2? to) => to is { } g ? (_terrain.MiddleOf(cell) - g).Length * RoadReuse : 0;

            /// <summary>
            /// Pulls the dry stretches between bridges straight where the ground lets them (<see cref="Straighten"/>) and rounds their corners, keeping
            /// each bridge a straight deck. Each piece is kept only when it stays clear of water and closed ground over the road's width.
            /// </summary>
            (List<Vec2>, List<ColonyBridge>) Smooth(List<Vec2> raw, List<bool> bridgeAt)
            {
                // Stretches: a bridge is the segment into a point marked bridgeAt.
                var stretches = new List<List<Vec2>>();
                var bridges = new List<ColonyBridge>();
                var current = new List<Vec2> { raw[0] };
                for (int i = 1; i < raw.Count; i++)
                {
                    if (bridgeAt[i])
                    {
                        bridges.Add(new ColonyBridge(raw[i - 1], raw[i]));
                        stretches.Add(current);
                        current = new List<Vec2> { raw[i] };
                    }
                    else
                        current.Add(raw[i]);
                }
                stretches.Add(current);
                var result = new List<Vec2>();
                foreach (var stretch in stretches)
                {
                    var pulled = Straighten(stretch);
                    result.Add(pulled[0]);
                    for (int i = 1; i < pulled.Count - 1; i++)
                        result.AddRange(Corner(result[^1], pulled[i], pulled[i + 1]));
                    if (pulled.Count > 1)
                        result.Add(pulled[^1]);
                }
                return (result, bridges);
            }

            /// <summary>Longest straight piece a found road is pulled into, metres; how far a corner is cut back to round it.</summary>
            const double StraightM = 700, CornerM = 45;

            /// <summary>
            /// The way through the fewest of a stretch's points: from each on to the furthest within <see cref="StraightM"/> that a straight piece
            /// reaches over clear ground no steeper than a street, or than the way found was.
            /// </summary>
            List<Vec2> Straighten(List<Vec2> points)
            {
                var kept = new List<Vec2> { points[0] };
                for (int i = 0; i < points.Count - 1;)
                {
                    double steepest = ColonyTown.StreetSlopeLimit;
                    int last = i + 1;
                    for (int j = i + 1; j < points.Count && (points[j] - points[i]).Length <= StraightM; j++)
                    {
                        steepest = Math.Max(steepest, Steepest(points[j - 1], points[j]));
                        if (j > i + 1 && Clear(points[i], points[j]) && Steepest(points[i], points[j]) <= steepest)
                            last = j;
                    }
                    kept.Add(points[last]);
                    i = last;
                }
                return kept;
            }

            /// <summary>The steepest fall over a cell's length along a straight piece, rise over run.</summary>
            double Steepest(Vec2 a, Vec2 b)
            {
                double length = (b - a).Length, steepest = 0;
                int n = Math.Max(1, (int)Math.Ceiling(length / _terrain.CellM));
                for (int k = 1; k <= n; k++)
                    steepest = Math.Max(steepest, Math.Abs(_terrain.HeightAt(a + (b - a) * (k / (double)n)) - _terrain.HeightAt(a + (b - a) * ((k - 1) / (double)n))) / Math.Max(1, length / n));
                return steepest;
            }

            /// <summary>A corner rounded into a few points where the cut across it is clear, else as it is.</summary>
            List<Vec2> Corner(Vec2 before, Vec2 at, Vec2 after)
            {
                Vec2 back = before - at, on = after - at;
                double r = Math.Min(CornerM, Math.Min(back.Length, on.Length) / 2.5);
                Vec2 p = at + back * (r / Math.Max(1e-9, back.Length)), q = at + on * (r / Math.Max(1e-9, on.Length));
                if (r < 2 || !Clear(p, q))
                    return new List<Vec2> { at };
                Vec2 Along(double t) => p * ((1 - t) * (1 - t)) + at * (2 * t * (1 - t)) + q * (t * t);
                return new List<Vec2> { p, Along(0.33), Along(0.67), q };
            }

            /// <summary>Whether a straight piece stays off water and out of every obstacle over its whole width, but one that its own end is in.</summary>
            bool Clear(Vec2 a, Vec2 b)
            {
                var d = b - a;
                if (d.Length < 1e-6)
                    return true;
                var band = new RotatedRect((a + b) * 0.5, d.Length, 2 * _halfWidth, Math.Atan2(d.Y, d.X)).Corners();
                foreach (int cell in _terrain.CellsUnder(band))
                    if (_terrain.Water[cell] != TerrainWater.None)
                        return false;
                foreach (var shape in _obstacles)
                    if (ColonyGeometry.PolygonsOverlap(band, shape) && !ColonyGeometry.Contains(shape, a) && !ColonyGeometry.Contains(shape, b))
                        return false;
                return true;
            }
        }
    }
}
