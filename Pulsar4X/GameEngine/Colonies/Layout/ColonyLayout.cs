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
    /// A colony's installations laid out on a surface strip, top-down, metres: +X east along the strip, +Y north, the strip
    /// centred on the origin. One <see cref="ColonyLot"/> per installed design, each a grid of cells at the facility's own footprint.
    /// <see cref="Roads"/> reach every lot; <see cref="RiverM"/> is the river through the colony, if there is one.
    /// </summary>
    public sealed record ColonyLayout(double LengthM, double WidthM, IReadOnlyList<ColonyLot> Lots, double RoadM = ColonyLayoutBuilder.MinRoadM,
        IReadOnlyList<ColonyRoad>? Roads = null, RectM? RiverM = null)
    {
        /// <summary>The lot holding <paramref name="slotId"/>, or null.</summary>
        public ColonyLot? LotOf(string slotId) => Lots.FirstOrDefault(l => l.Cells.Any(c => c.SlotIds.Contains(slotId)));

        /// <summary>The roads: a street north of every shelf, connectors between the streets, and a drive to each lot. Never null.</summary>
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

    /// <summary>A river running south to north through the colony, <see cref="FromWestM"/> from the strip's west edge.</summary>
    public sealed record ColonyRiver(double FromWestM, double WidthM);

    /// <summary>
    /// Lays out a colony's installed components (see <see cref="ColonyLayout"/>). Pure and deterministic: the same installations
    /// give the same layout. Lots are packed in rows (widest first, then by design id) into a strip about
    /// <see cref="StripAspect"/> times as long as it is wide, with a road between lots. A lot lower than its row stands at a
    /// seeded place across it. A street runs north of each row, connectors join the streets, and a drive leads to each lot.
    /// </summary>
    public static class ColonyLayoutBuilder
    {
        /// <summary>Most cells a lot shows; above this each cell stands for several installations.</summary>
        public const int MaxCellsPerLot = 36;

        /// <summary>Length over width the strip aims for.</summary>
        public const double StripAspect = 3.0;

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
                int columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(cells * footprint.WidthM / footprint.LengthM)), 1, cells);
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

            drafts = drafts.OrderByDescending(d => d.WidthM).ThenBy(d => d.DesignId, StringComparer.Ordinal).ToList();

            // Shipyards stand next to the spaceport, so a finished hull goes straight onto the pad.
            var spaceport = drafts.FirstOrDefault(d => d.Kind == "spaceport");
            var shipyards = drafts.Where(d => d != spaceport && IsShipyard(d.Design)).ToList();
            if (spaceport != null && shipyards.Count > 0)
            {
                drafts.RemoveAll(shipyards.Contains);
                drafts.InsertRange(drafts.IndexOf(spaceport) + 1, shipyards);
            }
            double totalArea = drafts.Sum(d => d.LengthM * d.WidthM);
            double road = Math.Max(MinRoadM, RoadShare * Math.Sqrt(totalArea));
            double rowLimit = Math.Max(drafts.Max(d => d.LengthM), Math.Sqrt(totalArea * StripAspect) * 1.15);
            double riverWest = river?.FromWestM ?? 0, riverEast = river == null ? 0 : river.FromWestM + river.WidthM;

            // Shelves: left to right (west to east), rows from south to north, a street north of every shelf.
            var origins = new List<(double X, int Row)>();
            var rowY = new List<double> { 0 };
            var rowWidths = new List<double> { 0 };
            double x = 0, length = 0;
            foreach (var d in drafts)
            {
                // The spaceport and its shipyards share a shelf: break before the spaceport when the group does not fit.
                double need = d.LengthM;
                if (d == spaceport)
                    foreach (var yard in shipyards)
                        need += road + yard.LengthM;
                bool followsSpaceport = spaceport != null && shipyards.Contains(d);
                if (x > 0 && !followsSpaceport && x + need > rowLimit)
                {
                    rowY.Add(rowY[^1] + rowWidths[^1] + road);
                    rowWidths.Add(0);
                    x = 0;
                }
                // No lot, nor the road gap east of it, stands in the river: it goes over to the east bank.
                if (river != null && x < riverEast && x + d.LengthM + road > riverWest)
                    x = riverEast;
                origins.Add((x, rowY.Count - 1));
                length = Math.Max(length, x + d.LengthM);
                x += d.LengthM + road;
                rowWidths[^1] = Math.Max(rowWidths[^1], d.WidthM);
            }
            int rowCount = rowY.Count;
            double width = rowY[^1] + rowWidths[^1] + road;

            // Each shelf after the first has a connector in the gap east of its first lot, from the street south of it to the one north.
            var connectors = new List<(double MinX, double MinY, double MaxX, double MaxY)>();
            for (int r = 1; r < rowCount; r++)
            {
                int first = origins.FindIndex(o => o.Row == r);
                double from = origins[first].X + drafts[first].LengthM;
                connectors.Add((from, rowY[r], from + road, rowY[r] + rowWidths[r]));
                length = Math.Max(length, from + road);
            }
            if (river != null)
                length = Math.Max(length, riverEast);

            // A relaxed shelf: a lot lower than its shelf stands at a seeded place across it, by its design id, so the same
            // design stands at the same place in every run. The spaceport and its shipyards keep the shelf's south edge.
            double ox = -length / 2, oy = -width / 2;
            var lots = new List<ColonyLot>();
            var roads = new List<(double MinX, double MinY, double MaxX, double MaxY)>();
            for (int i = 0; i < drafts.Count; i++)
            {
                var d = drafts[i];
                int row = origins[i].Row;
                double spare = rowWidths[row] - d.WidthM;
                double shift = d == spaceport || shipyards.Contains(d) ? 0 : spare * SeedShare(d.DesignId);
                double minX = origins[i].X + ox, minY = rowY[row] + shift + oy;
                var cells = new List<ColonyLayoutCell>();
                for (int k = 0; k < d.CellCount; k++)
                {
                    int column = k % d.Columns, cellRow = k / d.Columns;
                    double cx = minX + column * (d.Footprint.LengthM + d.Gap) + d.Footprint.LengthM / 2;
                    double cy = minY + cellRow * (d.Footprint.WidthM + d.Gap) + d.Footprint.WidthM / 2;
                    var ids = new List<string>();
                    for (int n = k; n < d.SlotIds.Count; n += d.CellCount)
                        ids.Add(d.SlotIds[n]);
                    cells.Add(new ColonyLayoutCell(new RectM(cx, cy, d.Footprint.LengthM, d.Footprint.WidthM), ids));
                }
                lots.Add(new ColonyLot(d.Design, d.Kind, d.Count, d.Operational, d.Footprint, d.Shape,
                    RectM.FromMinMax(minX, minY, minX + d.LengthM, minY + d.WidthM), d.Columns, d.Rows, cells));

                // A drive from the lot's north side up to the street, inside the lot's own span west to east, where no other lot of the shelf is.
                double street = rowY[row] + rowWidths[row] + oy;
                if (street - (minY + d.WidthM) > 1e-9)
                {
                    double half = Math.Min(road, d.LengthM) / 2, mid = minX + d.LengthM / 2;
                    roads.Add((mid - half, minY + d.WidthM, mid + half, street));
                }
            }
            for (int r = 0; r < rowCount; r++)
                roads.Add((ox, rowY[r] + rowWidths[r] + oy, length + ox, rowY[r] + rowWidths[r] + road + oy));
            foreach (var c in connectors)
                roads.Add((c.MinX + ox, c.MinY + oy, c.MaxX + ox, c.MaxY + oy));

            // Where a road crosses the river it is a bridge.
            RectM? riverRect = river == null ? null : RectM.FromMinMax(riverWest + ox, oy, riverEast + ox, width + oy);
            double west = riverWest + ox, east = riverEast + ox;
            var pieces = new List<ColonyRoad>();
            foreach (var (minX, minY, maxX, maxY) in roads)
            {
                if (riverRect == null || maxX <= west || minX >= east)
                {
                    pieces.Add(new ColonyRoad(RectM.FromMinMax(minX, minY, maxX, maxY), false));
                    continue;
                }
                if (minX < west)
                    pieces.Add(new ColonyRoad(RectM.FromMinMax(minX, minY, west, maxY), false));
                pieces.Add(new ColonyRoad(RectM.FromMinMax(Math.Max(minX, west), minY, Math.Min(maxX, east), maxY), true));
                if (maxX > east)
                    pieces.Add(new ColonyRoad(RectM.FromMinMax(east, minY, maxX, maxY), false));
            }
            return new ColonyLayout(length, width, lots, road, pieces, riverRect);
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
