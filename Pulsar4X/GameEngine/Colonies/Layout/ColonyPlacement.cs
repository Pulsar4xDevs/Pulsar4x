using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>
    /// Places facilities outside any complex on a colony's saved layout, one plot for each copy, by the terrain, and routes the road to each.
    /// A lot is turned along the local contour (or the other axis, or 15 degrees either way); on flat ground it faces the nearest road, with a
    /// small seeded turn. No lot, with its bank margin, touches water, frozen water, lava, steep ground, another plot, a reservation, a growth
    /// corridor, a clearance zone or a road. A lot is only placed with a road that reaches the network; both are committed together, and
    /// nothing already placed ever moves.
    /// <para>Roads are found by a fixed cost search over the terrain's cells (climbing costs more, existing roads cost less, plots and
    /// reservations are closed), smoothed into curves and checked again over their whole width. A river is crossed only by a straight
    /// bridge between two dry banks; lakes, sea, frozen water and lava are never crossed.</para>
    /// <para>The terrain's regional roads are taken into the layout (<see cref="RerouteRegionalRoads"/>); where one runs through a plot or a
    /// reservation it is routed round it, keeping where it comes from and where it goes.</para>
    /// </summary>
    public static class ColonyPlacement
    {
        /// <summary>Width of a branch road to a lot, metres.</summary>
        public const double LocalRoadWidthM = 6;

        /// <summary>Ground left between a lot and any road or other plot, metres.</summary>
        public const double LotGapM = 6;

        /// <summary>Longest bridge deck, metres.</summary>
        public const double MaxBridgeM = 250;

        /// <summary>The lots tried for each copy: this many that fit the ground, best first, each with its road.</summary>
        const int Shortlist = 12;

        /// <summary>How many shortlists are tried before a lot is refused for want of a road.</summary>
        const int ShortlistBatches = 4;

        const double RingStepM = 40;
        const double ClimbCost = 30;
        const double RoadReuse = 0.35;
        const double BridgeCost = 6;
        const double BridgeFixedM = 150;
        const double FlatTurnRad = 10 * Math.PI / 180;

        // ----- standalone lots -----

        /// <summary>
        /// A plot for one copy of a facility outside any complex: a freed lot it fits, else the best new lot by the terrain with its road.
        /// <paramref name="built"/> false claims it for a queued build. Null, with the reason, when no lot with a road fits; nothing changes then.
        /// </summary>
        public static ColonyPlot? PlaceStandalone(ColonyLayoutDB layout, string installationId, string designId, string kind, FacilityFootprint footprint,
            bool built, long seed, out string? reason)
        {
            reason = null;
            var existing = layout.Plots.FirstOrDefault(p => p.InstallationId == installationId);
            if (existing != null)
                return existing;
            if (kind == OffshoreKind)
                return PlaceOffshore(layout, installationId, designId, footprint, built, seed, out reason);

            // A freed lot of an earlier facility, with its road, in the order the lots were made.
            foreach (var free in layout.Plots.Where(p => p.ComplexId == null && p.Status == PlotStatus.Freed && p.InstallationId == null))
            {
                var e = free.Envelope;
                bool fits = footprint.LengthM <= e.Length + 1e-9 && footprint.WidthM <= e.Width + 1e-9;
                if (!fits)
                    continue;
                Claim(layout, free, installationId, designId, built, e with { Length = footprint.LengthM, Width = footprint.WidthM });
                return free;
            }

            // The town grows on the far side of the founding spaceport complex from its outward edge: first only lots wholly behind the
            // complex's anchor line, so none surround it, its approach zones or its growth corridor; anywhere else only if none fits there.
            var port = layout.Complexes.FirstOrDefault(c => c.Founding);
            foreach (bool townSide in port == null ? new[] { false } : new[] { true, false })
            {
                var plot = PlaceBy(layout, installationId, designId, kind, footprint, built, seed, townSide ? port : null, out reason);
                if (plot != null)
                    return plot;
            }
            return null;
        }

        static ColonyPlot? PlaceBy(ColonyLayoutDB layout, string installationId, string designId, string kind, FacilityFootprint footprint,
            bool built, long seed, ColonyComplex? behind, out string? reason)
        {
            reason = null;
            var terrain = layout.Terrain;
            var related = layout.Plots.Where(p => p.ComplexId == null && p.Role == kind).Select(p => p.Envelope.Centre).ToList();
            var outward = behind == null ? new Vec2(0, 0) : ColonyComplexes.Outward(behind.Transform);
            // The town keeps the same gap from the spaceport complex's anchor line as a further complex does.
            double anchor = behind == null ? 0 : Dot(behind.Transform.OriginM, outward) - ColonyComplexes.EdgeGapM;
            var centre = ColonyComplexes.TownCentre(layout);
            var occupancy = new Occupancy(layout);
            using var candidates = Candidates(layout, footprint, seed ^ layout.AllocationCounter * 7919).GetEnumerator();
            int order = 0, tried = 0;
            Grid? grid = null;
            // A shortlist of the lots that fit, best first, each tried with its road; when none of them has one, the next shortlist.
            for (int batch = 0; batch < ShortlistBatches; batch++)
            {
                var shortlist = new List<(RotatedRect Rect, double Score, int Order)>();
                while (shortlist.Count < Shortlist && candidates.MoveNext())
                {
                    var rect = candidates.Current;
                    order++;
                    if (behind != null && rect.Corners().Any(p => Dot(p, outward) > anchor))
                        continue;
                    if (!occupancy.Fits(rect))
                        continue;
                    var (_, spread) = terrain.SlopesUnder(rect);
                    double near = NearestRoadDistance(layout, rect.Centre) ?? (rect.Centre - centre).Length;
                    double score = spread * 2000 + near;
                    if (related.Any(r => (r - rect.Centre).Length < 400))
                        score -= 40;
                    shortlist.Add((rect, score, order));
                }
                tried += shortlist.Count;
                foreach (var (rect, _, _) in shortlist.OrderBy(s => s.Score).ThenBy(s => s.Order))
                {
                    // One search grid for every try: the layout does not change until a lot is taken.
                    var road = RoadTo(layout, rect, grid ??= new Grid(layout, LocalRoadWidthM, null, null));
                    if (road == null)
                        continue;
                    layout.AllocationCounter++;
                    var plot = new ColonyPlot { Id = $"plot-{layout.AllocationCounter}", Role = kind, Envelope = rect };
                    layout.Plots.Add(plot);
                    if (road.Points.Count > 1)
                    {
                        road.Id = $"road-{layout.AllocationCounter}";
                        layout.Roads.Add(road);
                    }
                    Claim(layout, plot, installationId, designId, built, rect);
                    return plot;
                }
                if (shortlist.Count < Shortlist)
                    break;
            }
            reason = tried == 0
                ? "No room for this facility: no dry, gentle ground is left clear of water, other plots, reservations and roads."
                : "No room for this facility: no free lot can be reached by a road.";
            return null;
        }

        /// <summary>The kind of a seabed mine (<see cref="ColonyLayouts"/>), the one facility built on water.</summary>
        public const string OffshoreKind = "seabed-mine";

        /// <summary>Size of a seabed mine's shore terminal, metres, and how far from its platform it may stand.</summary>
        public const double TerminalLengthM = 40, TerminalWidthM = 25, TerminalReachM = 600;

        /// <summary>
        /// A seabed mine, the explicit exception to keeping off water: its platform stands wholly on the sea (never a river, lake, ice or lava),
        /// with a small dry shore terminal (a plot of its own, role "<see cref="OffshoreKind"/>-terminal") joined to it by a straight pier, and the
        /// terminal's road to the network. Null, with the reason, when there is no such site.
        /// </summary>
        static ColonyPlot? PlaceOffshore(ColonyLayoutDB layout, string installationId, string designId, FacilityFootprint footprint, bool built, long seed, out string? reason)
        {
            reason = null;
            var terrain = layout.Terrain;
            int tried = 0;
            foreach (var rect in Candidates(layout, footprint, seed ^ layout.AllocationCounter * 7919))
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
                        if (++tried > Shortlist * 4)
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
            readonly List<(Vec2 A, Vec2 B, double HalfWidth)> _pieces = new();
            readonly Dictionary<(int, int), List<int>> _shapeBuckets = new(), _pieceBuckets = new();
            int[] _seen = Array.Empty<int>();
            int _stamp;

            public Occupancy(ColonyLayoutDB layout)
            {
                _layout = layout;
                foreach (var shape in Obstacles(layout))
                {
                    _shapes.Add(shape);
                    Bucket(_shapeBuckets, _shapes.Count - 1, Box(shape, 0));
                }
                foreach (var road in layout.Roads)
                    for (int i = 1; i < road.Points.Count; i++)
                    {
                        _pieces.Add((road.Points[i - 1], road.Points[i], road.WidthM / 2));
                        Bucket(_pieceBuckets, _pieces.Count - 1, Box(new[] { road.Points[i - 1], road.Points[i] }, road.WidthM / 2));
                    }
                _seen = new int[Math.Max(_shapes.Count, _pieces.Count)];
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

            /// <summary>Each index bucketed near a box, once.</summary>
            IEnumerable<int> Near(Dictionary<(int, int), List<int>> buckets, (double MinX, double MinY, double MaxX, double MaxY) box)
            {
                _stamp++;
                for (int i = (int)Math.Floor(box.MinX / BucketM); i <= (int)Math.Floor(box.MaxX / BucketM); i++)
                    for (int j = (int)Math.Floor(box.MinY / BucketM); j <= (int)Math.Floor(box.MaxY / BucketM); j++)
                        if (buckets.TryGetValue((i, j), out var list))
                            foreach (int index in list)
                                if (_seen[index] != _stamp)
                                {
                                    _seen[index] = _stamp;
                                    yield return index;
                                }
            }

            /// <summary>Whether a shape shares no ground with any plot, reserved boundary, growth corridor or clearance zone (as <see cref="ColonyComplexes.IsFree"/>).</summary>
            public bool Free(IReadOnlyList<Vec2> shape)
            {
                foreach (int i in Near(_shapeBuckets, Box(shape, 0)).ToList())
                    if (ColonyGeometry.PolygonsOverlap(shape, _shapes[i]))
                        return false;
                return true;
            }

            /// <summary>Whether any road runs into a shape.</summary>
            public bool Crossed(IReadOnlyList<Vec2> shape)
            {
                foreach (int i in Near(_pieceBuckets, Box(shape, 0)).ToList())
                    if (ColonyGeometry.SegmentHitsPolygon(_pieces[i].A, _pieces[i].B, shape))
                        return true;
                return false;
            }

            /// <summary>Whether a lot fits: clear of every plot, reservation and zone by <see cref="LotGapM"/>, of every road by that and its half width, and on ground it fits.</summary>
            public bool Fits(RotatedRect rect)
            {
                if (!Free(rect.Expanded(LotGapM).Corners()))
                    return false;
                var reach = rect.Expanded(LotGapM);
                foreach (int i in Near(_pieceBuckets, Box(reach.Corners(), 0)).ToList())
                    if (ColonyGeometry.SegmentHitsPolygon(_pieces[i].A, _pieces[i].B, rect.Expanded(LotGapM + _pieces[i].HalfWidth).Corners()))
                        return false;
                return _layout.Terrain.Check(rect, ColonyTerrain.BuildingSlopeLimit).Fits;
            }
        }

        /// <summary>
        /// Lots to try, in a fixed order: rings round the town's middle (<see cref="ColonyComplexes.TownCentre"/>) outward, a fixed number of
        /// points on each, and at each point the contour heading, 15 degrees either side of it and the other axis (on flat ground, facing the
        /// nearest road with a seeded turn).
        /// </summary>
        static IEnumerable<RotatedRect> Candidates(ColonyLayoutDB layout, FacilityFootprint footprint, long seed)
        {
            var terrain = layout.Terrain;
            var area = terrain.BuildableArea;
            var middle = ColonyComplexes.TownCentre(layout);
            double reach = Math.Max(Math.Max(Math.Abs(area.MinX - middle.X), Math.Abs(area.MaxX - middle.X)), Math.Max(Math.Abs(area.MinY - middle.Y), Math.Abs(area.MaxY - middle.Y)));
            double step = Math.Max(RingStepM, Math.Min(footprint.LengthM, footprint.WidthM) / 2);
            var random = new Random((int)(seed & 0x7fffffff));
            for (double radius = 0; radius <= reach * 1.42; radius += step)
            {
                int around = radius < 1 ? 1 : (int)Math.Ceiling(2 * Math.PI * radius / step);
                double phase = random.NextDouble();
                for (int k = 0; k < around; k++)
                {
                    double a = 2 * Math.PI * (k + phase) / around;
                    var centre = middle + new Vec2(radius * Math.Cos(a), radius * Math.Sin(a));
                    if (centre.X < area.MinX || centre.X > area.MaxX || centre.Y < area.MinY || centre.Y > area.MaxY)
                        continue;
                    double turn = (random.NextDouble() * 2 - 1) * FlatTurnRad;
                    double heading;
                    if (terrain.ContourHeadingRad(centre) is { } contour)
                        heading = contour;
                    else if (NearestRoadPoint(layout, centre) is { } road && (road - centre).Length > 1)
                        heading = Math.Atan2((road - centre).Y, (road - centre).X) + Math.PI / 2 + turn;
                    else
                        heading = a + Math.PI / 2 + turn;
                    foreach (double h in new[] { heading, heading + Math.PI / 12, heading - Math.PI / 12, heading + Math.PI / 2 })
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

        static double? NearestRoadDistance(ColonyLayoutDB layout, Vec2 p) => NearestRoadPoint(layout, p) is { } q ? (q - p).Length : null;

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
        /// Joins a complex's own ways to the road network by a gate road: a packed complex from the middle of its first lane, out across its
        /// anchor edge toward the town; another from each end of a service way that lies on the side of its reserved boundary, out that side.
        /// False when no gate could be routed. The gate roads go with the complex when it is released.
        /// </summary>
        public static bool ConnectComplex(ColonyLayoutDB layout, ColonyComplex complex)
        {
            var t = complex.Transform;
            var along = new Vec2(Math.Cos(t.HeadingRad), Math.Sin(t.HeadingRad));
            var outward = ColonyComplexes.Outward(t);
            var gates = new List<(Vec2 Door, Vec2 Side)>();
            var own = layout.Roads.Where(r => r.Id.StartsWith(complex.Id + "-way-", StringComparison.Ordinal) && r.Kind == LayoutRoadKind.Service).ToList();
            if (complex.Packed)
            {
                // The lanes start at the spine, x = 0 of the complex: the gate's door is on the town side of the first lane there.
                var lane = own.FirstOrDefault(r => r.Id.Contains("-way-lane0", StringComparison.Ordinal));
                if (lane == null)
                    return false;
                gates.Add((lane.Points[0] - outward * (lane.WidthM / 2), outward * -1));
            }
            else
            {
                var boundary = complex.ReservedBoundary;
                double Along(Vec2 p) => Dot(p - t.OriginM, along);
                double min = boundary.Min(Along), max = boundary.Max(Along);
                foreach (var way in own)
                    foreach (var end in new[] { way.Points[0], way.Points[^1] })
                    {
                        double x = Along(end);
                        if (Math.Abs(x - min) < 1)
                            gates.Add((end, along * -1));
                        else if (Math.Abs(x - max) < 1)
                            gates.Add((end, along));
                    }
            }
            bool any = false;
            int n = 0;
            foreach (var (door, side) in gates)
            {
                string id = $"{complex.Id}-way-gate{n++}";
                if (layout.Roads.Any(r => r.Id == id))
                {
                    any = true;
                    continue;
                }
                var road = RoadFrom(layout, door, side, null);
                if (road == null)
                    continue;
                road.Id = id;
                layout.Roads.Add(road);
                layout.LayoutRevision++;
                any = true;
            }
            return any;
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
        /// way round keeps its path. True when any road changed.
        /// </summary>
        public static bool RerouteRegionalRoads(ColonyLayoutDB layout)
        {
            bool changed = false;
            foreach (var regional in layout.Terrain.RegionalRoads)
            {
                var road = layout.Roads.FirstOrDefault(r => r.RegionalRoadId == regional.Id);
                if (road == null)
                {
                    road = new ColonyLayoutRoad
                    {
                        Id = "road-" + regional.Id, Kind = LayoutRoadKind.Regional, WidthM = ColonyTerrain.RegionalRoadWidthM, RegionalRoadId = regional.Id,
                        Points = DryPoints(regional), Bridges = BridgesOf(regional), OriginM = regional.OriginM, DestinationM = regional.DestinationM,
                    };
                    layout.Roads.Add(road);
                    changed = true;
                }
                if (!Obstructed(layout, road) && !CrossesNonRiverWater(layout, road))
                    continue;
                var grid = new Grid(layout, road.WidthM, null, road);
                var routed = grid.Route(regional.OriginM, regional.DestinationM);
                if (routed == null)
                    continue;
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

        static IEnumerable<IReadOnlyList<Vec2>> Obstacles(ColonyLayoutDB layout)
        {
            foreach (var plot in layout.Plots)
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
            /// Rounds the dry stretches between bridges into curves (two, then one, then no passes of corner cutting), keeping each bridge a
            /// straight deck, and keeps the first that stays clear of closed ground over the road's width.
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
                    var simple = Simplify(stretch);
                    List<Vec2> chosen = simple;
                    for (int passes = 2; passes >= 1; passes--)
                    {
                        var curved = simple;
                        for (int p = 0; p < passes; p++)
                            curved = Chaikin(curved);
                        if (Clear(curved))
                        {
                            chosen = curved;
                            break;
                        }
                    }
                    result.AddRange(chosen);
                }
                return (result, bridges);
            }

            /// <summary>Drops the middle points of straight runs of cells.</summary>
            static List<Vec2> Simplify(List<Vec2> points)
            {
                if (points.Count < 3)
                    return new List<Vec2>(points);
                var kept = new List<Vec2> { points[0] };
                for (int i = 1; i < points.Count - 1; i++)
                    if (Math.Abs(Vec2.Cross(points[i] - kept[^1], points[i + 1] - points[i])) > 1e-6)
                        kept.Add(points[i]);
                kept.Add(points[^1]);
                return kept;
            }

            /// <summary>One pass of corner cutting, keeping both ends.</summary>
            static List<Vec2> Chaikin(List<Vec2> points)
            {
                if (points.Count < 3)
                    return points;
                var cut = new List<Vec2> { points[0] };
                for (int i = 0; i < points.Count - 1; i++)
                {
                    var a = points[i];
                    var b = points[i + 1];
                    if (i > 0)
                        cut.Add(a * 0.75 + b * 0.25);
                    if (i < points.Count - 2)
                        cut.Add(a * 0.25 + b * 0.75);
                }
                cut.Add(points[^1]);
                return cut;
            }

            /// <summary>Whether a dry stretch stays off water and out of every obstacle over its whole width.</summary>
            bool Clear(List<Vec2> points)
            {
                for (int i = 1; i < points.Count; i++)
                {
                    var a = points[i - 1];
                    var b = points[i];
                    var d = b - a;
                    if (d.Length < 1e-6)
                        continue;
                    var band = new RotatedRect((a + b) * 0.5, d.Length, 2 * _halfWidth, Math.Atan2(d.Y, d.X));
                    bool endSegment = i == 1 || i == points.Count - 1;
                    foreach (int cell in _terrain.CellsUnder(band.Corners()))
                        if (_terrain.Water[cell] != TerrainWater.None)
                            return false;
                    if (endSegment)
                        continue;
                    foreach (var shape in _obstacles)
                        if (ColonyGeometry.PolygonsOverlap(band.Corners(), shape))
                            return false;
                }
                return true;
            }
        }
    }
}
