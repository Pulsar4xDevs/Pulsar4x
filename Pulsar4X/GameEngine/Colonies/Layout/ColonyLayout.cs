using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>
    /// A colony's installations laid out on the ground, top-down, metres: +X east, +Y north, the spaceport's centre at the
    /// origin. <see cref="LengthM"/> by <see cref="WidthM"/> is the frame about the origin that holds every lot and road.
    /// One <see cref="ColonyLot"/> per installed design, each a grid of cells at the facility's own footprint.
    /// <see cref="Roads"/> reach every lot; <see cref="RiverM"/> is the river through the colony, if there is one.
    /// </summary>
    public sealed record ColonyLayout(double LengthM, double WidthM, IReadOnlyList<ColonyLot> Lots, double RoadM = ColonyLayoutBuilder.MinRoadM,
        IReadOnlyList<ColonyRoad>? Roads = null, RectM? RiverM = null)
    {
        /// <summary>The lot holding <paramref name="slotId"/>, or null.</summary>
        public ColonyLot? LotOf(string slotId) => Lots.FirstOrDefault(l => l.Cells.Any(c => c.SlotIds.Contains(slotId)));

        /// <summary>The roads: the spaceport's gate road, and a branch from the nearest road to each lot. Never null.</summary>
        public IReadOnlyList<ColonyRoad> RoadsOrEmpty => Roads ?? Array.Empty<ColonyRoad>();
    }

    /// <summary>
    /// All installations of one design: <see cref="Count"/> of them shown as <see cref="Cells"/>, each one copy of the facility.
    /// With more installations than cells, a cell stands for several (<see cref="ColonyLayoutCell.SlotIds"/>).
    /// </summary>
    public sealed record ColonyLot(
        ComponentDesign Design,
        string Kind,
        int Count,
        int OperationalCount,
        FacilityFootprint Footprint,
        ComponentShapeSpec Shape,
        RectM RectM,
        int Columns,
        int Rows,
        IReadOnlyList<ColonyLayoutCell> Cells);

    /// <summary>One drawn copy of a facility at <see cref="RectM"/> (unturned), standing for the installations in <see cref="SlotIds"/>.</summary>
    public sealed record ColonyLayoutCell(RectM RectM, IReadOnlyList<string> SlotIds);

    /// <summary>A piece of road, axis-aligned; <see cref="Bridge"/> where it crosses the river.</summary>
    public sealed record ColonyRoad(RectM RectM, bool Bridge);

    /// <summary>
    /// A river running south to north through the colony, its west bank <see cref="FromWestM"/> east of the spaceport's centre
    /// (negative: west of it). A river that would run through the spaceport goes east of the spaceport instead.
    /// </summary>
    public sealed record ColonyRiver(double FromWestM, double WidthM);

    /// <summary>
    /// Lays out a colony's installed components (see <see cref="ColonyLayout"/>). Pure and deterministic: the same installations
    /// give the same layout. The spaceport stands at the origin and the colony grows out from it, one lot at a time in the order
    /// the designs were installed, so a new design never moves a lot laid before it (see <see cref="Grow"/>).
    /// </summary>
    public static class ColonyLayoutBuilder
    {
        /// <summary>Most cells a lot shows; above this each cell stands for several installations.</summary>
        public const int MaxCellsPerLot = 36;

        /// <summary>Gap between the cells of a lot, as a share of the cell's smaller side.</summary>
        public const double CellGapShare = 0.15;

        /// <summary>Narrowest road between lots, metres.</summary>
        public const double MinRoadM = 4;

        /// <summary>Road width as a share of the square root of the lots' total area.</summary>
        public const double RoadShare = 0.02;

        /// <param name="river">A river through the colony, or null: the lots keep out of it and the roads cross it on bridges.</param>
        public static ColonyLayout Build(ComponentInstancesDB instances, ModDataStore? data, ColonyRiver? river = null)
        {
            var drafts = new List<Draft>();
            foreach (var (designId, list) in instances.ComponentsByDesign)
            {
                if (list.Count == 0)
                    continue;
                var design = list[0].Design;
                var shape = FacilityFootprints.ShapeOf(design, data);
                var footprint = FacilityFootprints.Of(design.VolumePerUnit, shape, ShapeDrives.LookupOf(design));
                int cells = Math.Min(list.Count, MaxCellsPerLot);
                // A seeded shape of the grid, from a long row to a deep block, so lots of many cells do not all look alike.
                double stretch = 0.6 + SeedShare(designId + "#grid");
                int columns = Math.Clamp((int)Math.Ceiling(stretch * Math.Sqrt(cells * footprint.WidthM / footprint.LengthM)), 1, cells);
                int rows = (cells + columns - 1) / columns;
                double gap = CellGapShare * Math.Min(footprint.LengthM, footprint.WidthM);
                var slotIds = list.Select(i => i.SlotId ?? i.UniqueID).OrderBy(s => s, StringComparer.Ordinal).ToList();
                drafts.Add(new Draft
                {
                    DesignId = designId,
                    Design = design,
                    Kind = FacilityFootprints.KindOf(design, shape),
                    Count = list.Count,
                    Operational = list.Count(i => i.IsEnabled && i.IsWorking),
                    Footprint = footprint,
                    Shape = shape,
                    Columns = columns,
                    Rows = rows,
                    CellCount = cells,
                    Gap = gap,
                    SlotIds = slotIds,
                    LengthM = columns * footprint.LengthM + (columns - 1) * gap,
                    WidthM = rows * footprint.WidthM + (rows - 1) * gap,
                });
            }
            if (drafts.Count == 0)
                return new ColonyLayout(0, 0, Array.Empty<ColonyLot>());
            return Grow(drafts, river);
        }

        /// <summary>
        /// Grows the colony out from the spaceport at the origin, one lot at a time in the order the designs were installed
        /// (<see cref="ComponentInstancesDB.ComponentsByDesign"/>), so a design installed later never moves a lot laid before it.
        /// Each lot takes the first free place on rings around the spaceport, starting at a bearing seeded by its design id, with
        /// a seeded extra gap; a road then branches to it from the nearest road. Shipyards go east of the spaceport in a chain
        /// along its south edge, in a lane the other lots keep out of. Road width is fixed by the first lots' area (see
        /// <see cref="RoadShare"/>) and so is the same for every lot laid with it.
        /// </summary>
        static ColonyLayout Grow(List<Draft> drafts, ColonyRiver? river)
        {
            var spaceport = drafts.FirstOrDefault(d => d.Kind == "spaceport") ?? drafts[0];
            bool hasSpaceport = spaceport.Kind == "spaceport";
            var order = new List<Draft> { spaceport };
            order.AddRange(drafts.Where(d => d != spaceport));
            // The road width comes from the spaceport alone, so a new lot does not widen the roads already laid.
            double road = Math.Max(MinRoadM, RoadShare * 5 * Math.Sqrt(spaceport.LengthM * spaceport.WidthM));

            var spaceRect = new RectM(0, 0, spaceport.LengthM, spaceport.WidthM);
            double riverWest = 0, riverEast = 0;
            if (river != null)
            {
                riverWest = river.FromWestM;
                if (riverWest < spaceRect.MaxX + road && riverWest + river.WidthM > spaceRect.MinX - road)
                    riverWest = spaceRect.MaxX + road;
                riverEast = riverWest + river.WidthM;
            }
            var yardLane = RectM.FromMinMax(spaceRect.MaxX, spaceRect.MinY - road, spaceRect.MaxX + 4 * spaceRect.Length + 2 * road,
                spaceRect.MinY + 2 * spaceRect.Width);

            var placed = new Dictionary<Draft, RectM>();
            var lotRects = new List<RectM>();
            var legs = new List<(Vec2 A, Vec2 B)>();
            var legRects = new List<RectM>();

            bool InRiver(RectM r, double margin) => river != null && r.MaxX > riverWest - margin && r.MinX < riverEast + margin;

            // Clear of the river, the other lots by the clearance, the roads by half a road, and (but for a shipyard) the yard lane.
            bool Free(RectM r, double clearance, bool yard)
            {
                if (InRiver(r, road))
                    return false;
                var grown = r.Expanded(clearance);
                if (!yard && grown.OverlapArea(yardLane) > 0)
                    return false;
                foreach (var other in lotRects)
                    if (grown.OverlapArea(other) > 0)
                        return false;
                var nearRoads = r.Expanded(road / 2);
                foreach (var leg in legRects)
                    if (nearRoads.OverlapArea(leg) > 0)
                        return false;
                return true;
            }

            RectM LegRect(Vec2 a, Vec2 b) => RectM.FromMinMax(Math.Min(a.X, b.X) - road / 2, Math.Min(a.Y, b.Y) - road / 2,
                Math.Max(a.X, b.X) + road / 2, Math.Max(a.Y, b.Y) + road / 2);

            bool LegClear(RectM leg, RectM own, bool yard)
            {
                if (leg.OverlapArea(own) > 1e-9)
                    return false;
                if (!yard && leg.OverlapArea(yardLane) > 1e-9)
                    return false;
                foreach (var other in lotRects)
                    if (leg.OverlapArea(other) > 1e-9)
                        return false;
                // A road meets the river only to cross it, east to west, from dry bank to dry bank.
                if (river != null && leg.MaxX > riverWest && leg.MinX < riverEast)
                    return leg.Width <= road + 1e-9 && leg.MinX < riverWest - road / 2 && leg.MaxX > riverEast + road / 2;
                return true;
            }

            // The shortest road from the lot to the roads laid so far: out from the middle of one of its sides, then one turn.
            List<(Vec2 A, Vec2 B)>? Route(RectM r, bool yard)
            {
                var c = r.Centre;
                var starts = new[]
                {
                    new Vec2(c.X, r.MaxY + road / 2), new Vec2(r.MaxX + road / 2, c.Y), new Vec2(c.X, r.MinY - road / 2), new Vec2(r.MinX - road / 2, c.Y),
                };
                List<(Vec2 A, Vec2 B)>? best = null;
                double bestCost = double.MaxValue;
                for (int side = 0; side < 4; side++)
                {
                    var s = starts[side];
                    bool outVertical = side % 2 == 0;
                    foreach (var (a, b) in legs)
                    {
                        var t = new Vec2(Math.Clamp(s.X, Math.Min(a.X, b.X), Math.Max(a.X, b.X)), Math.Clamp(s.Y, Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y)));
                        var turn = outVertical ? new Vec2(s.X, t.Y) : new Vec2(t.X, s.Y);
                        bool outward = side switch
                        {
                            0 => turn.Y >= s.Y - 1e-9,
                            1 => turn.X >= s.X - 1e-9,
                            2 => turn.Y <= s.Y + 1e-9,
                            _ => turn.X <= s.X + 1e-9,
                        };
                        if (!outward)
                            continue;
                        double cost = Math.Abs(turn.X - s.X) + Math.Abs(turn.Y - s.Y) + Math.Abs(t.X - turn.X) + Math.Abs(t.Y - turn.Y);
                        if (cost >= bestCost)
                            continue;
                        var path = new List<(Vec2 A, Vec2 B)> { (s, turn) };
                        if (Math.Abs(t.X - turn.X) + Math.Abs(t.Y - turn.Y) > 1e-9)
                            path.Add((turn, t));
                        if (path.All(p => LegClear(LegRect(p.A, p.B), r, yard)))
                        {
                            best = path;
                            bestCost = cost;
                        }
                    }
                }
                return best;
            }

            void Lay(Draft d, RectM r, List<(Vec2 A, Vec2 B)> path)
            {
                placed[d] = r;
                lotRects.Add(r);
                foreach (var p in path)
                {
                    legs.Add(p);
                    legRects.Add(LegRect(p.A, p.B));
                }
            }

            // The spaceport at the origin, with its gate road running north as far again as the spaceport is wide, so the
            // shipyards beside it reach it from their north side.
            var gate = new Vec2(0, spaceRect.MaxY + road / 2);
            Lay(spaceport, spaceRect, new List<(Vec2 A, Vec2 B)> { (gate, new Vec2(0, gate.Y + spaceRect.Width + 2 * road)) });

            double yardX = spaceRect.MaxX + road;
            foreach (var d in order.Skip(1))
            {
                if (hasSpaceport && IsShipyard(d.Design))
                {
                    // East of the spaceport and the shipyards before it, along the spaceport's south edge.
                    for (int tries = 0; tries < 400 && !placed.ContainsKey(d); tries++, yardX += road)
                    {
                        var r = RectM.FromMinMax(yardX, spaceRect.MinY, yardX + d.LengthM, spaceRect.MinY + d.WidthM);
                        if (InRiver(r, road))
                        {
                            yardX = riverEast + road;
                            r = RectM.FromMinMax(yardX, spaceRect.MinY, yardX + d.LengthM, spaceRect.MinY + d.WidthM);
                        }
                        if (!Free(r, road - 1e-9, true) || Route(r, true) is not { } path)
                            continue;
                        Lay(d, r, path);
                        yardX = r.MaxX;
                    }
                    if (placed.ContainsKey(d))
                        continue;
                }

                double clearance = road * (1.5 + 3 * SeedShare(d.DesignId + "#gap"));
                double step = Math.Max(2 * road, 0.35 * Math.Sqrt(d.LengthM * d.WidthM));
                double bearing = 2 * Math.PI * SeedShare(d.DesignId);
                double start = 0.5 * Math.Max(spaceRect.Length, spaceRect.Width) + 0.5 * Math.Min(d.LengthM, d.WidthM);
                for (int ring = 0; ring < 4000 && !placed.ContainsKey(d); ring++)
                {
                    double radius = start + ring * step;
                    int around = Math.Max(8, (int)(2 * Math.PI * radius / step));
                    for (int k = 0; k < around; k++)
                    {
                        // Either side of the lot's own bearing in turn, so it settles near that bearing first.
                        int j = (k + 1) / 2 * (k % 2 == 0 ? 1 : -1);
                        double angle = bearing + 2 * Math.PI * j / around;
                        double wobble = 1 + 0.25 * (SeedShare(d.DesignId + "#" + ring + ":" + k) - 0.5);
                        var r = new RectM(new Vec2(radius * wobble * Math.Cos(angle), radius * wobble * Math.Sin(angle)), d.LengthM, d.WidthM);
                        if (!Free(r, clearance, false) || Route(r, false) is not { } path)
                            continue;
                        Lay(d, r, path);
                        break;
                    }
                }
            }

            // Listed spaceport first, then its shipyards, then the rest in the order they were laid.
            var listed = new List<Draft> { spaceport };
            listed.AddRange(order.Where(d => d != spaceport && hasSpaceport && IsShipyard(d.Design)));
            listed.AddRange(order.Where(d => !listed.Contains(d)));
            var lots = new List<ColonyLot>();
            foreach (var d in listed)
            {
                var rect = placed[d];
                var cells = new List<ColonyLayoutCell>();
                for (int k = 0; k < d.CellCount; k++)
                {
                    int column = k % d.Columns, cellRow = k / d.Columns;
                    double cx = rect.MinX + column * (d.Footprint.LengthM + d.Gap) + d.Footprint.LengthM / 2;
                    double cy = rect.MinY + cellRow * (d.Footprint.WidthM + d.Gap) + d.Footprint.WidthM / 2;
                    var ids = new List<string>();
                    for (int n = k; n < d.SlotIds.Count; n += d.CellCount)
                        ids.Add(d.SlotIds[n]);
                    cells.Add(new ColonyLayoutCell(new RectM(cx, cy, d.Footprint.LengthM, d.Footprint.WidthM), ids));
                }
                lots.Add(new ColonyLot(d.Design, d.Kind, d.Count, d.Operational, d.Footprint, d.Shape, rect, d.Columns, d.Rows, cells));
            }

            // The frame about the spaceport that holds everything.
            double halfX = 0, halfY = 0;
            foreach (var r in lotRects.Concat(legRects))
            {
                halfX = Math.Max(halfX, Math.Max(Math.Abs(r.MinX), Math.Abs(r.MaxX)));
                halfY = Math.Max(halfY, Math.Max(Math.Abs(r.MinY), Math.Abs(r.MaxY)));
            }
            if (river != null)
                halfX = Math.Max(halfX, Math.Max(Math.Abs(riverWest), Math.Abs(riverEast)));

            // Where a road crosses the river it is a bridge.
            RectM? riverRect = river == null ? null : RectM.FromMinMax(riverWest, -halfY, riverEast, halfY);
            var pieces = new List<ColonyRoad>();
            foreach (var leg in legRects)
            {
                if (riverRect == null || leg.MaxX <= riverWest || leg.MinX >= riverEast)
                {
                    pieces.Add(new ColonyRoad(leg, false));
                    continue;
                }
                if (leg.MinX < riverWest)
                    pieces.Add(new ColonyRoad(RectM.FromMinMax(leg.MinX, leg.MinY, riverWest, leg.MaxY), false));
                pieces.Add(new ColonyRoad(RectM.FromMinMax(Math.Max(leg.MinX, riverWest), leg.MinY, Math.Min(leg.MaxX, riverEast), leg.MaxY), true));
                if (leg.MaxX > riverEast)
                    pieces.Add(new ColonyRoad(RectM.FromMinMax(riverEast, leg.MinY, leg.MaxX, leg.MaxY), false));
            }
            return new ColonyLayout(2 * halfX, 2 * halfY, lots, road, pieces, riverRect);
        }

        /// <summary>A share 0..1 that depends on the design id only (FNV-1a), the same in every run.</summary>
        static double SeedShare(string designId)
        {
            uint hash = 2166136261;
            foreach (char c in designId)
                hash = (hash ^ c) * 16777619;
            return hash % 1000 / 1000.0;
        }

        /// <summary>True when the design builds ships: an industry with ship assembly points.</summary>
        public static bool IsShipyard(ComponentDesign design)
            => design.TryGetAttribute<Pulsar4X.Industry.IndustryAtb>(out var industry)
               && industry.IndustryPoints.ContainsKey(Pulsar4X.Industry.IndustryTools.ShipAssemblyIndustryType);

        sealed class Draft
        {
            public string DesignId = "";
            public ComponentDesign Design = null!;
            public string Kind = "";
            public int Count, Operational, Columns, Rows, CellCount;
            public FacilityFootprint Footprint;
            public ComponentShapeSpec Shape = null!;
            public double Gap, LengthM, WidthM;
            public List<string> SlotIds = new();
        }
    }
}
