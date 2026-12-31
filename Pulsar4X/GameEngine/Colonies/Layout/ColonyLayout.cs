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
    /// </summary>
    public sealed record ColonyLayout(double LengthM, double WidthM, IReadOnlyList<ColonyLot> Lots, double RoadM = ColonyLayoutBuilder.MinRoadM)
    {
        /// <summary>The lot holding <paramref name="slotId"/>, or null.</summary>
        public ColonyLot? LotOf(string slotId) => Lots.FirstOrDefault(l => l.Cells.Any(c => c.SlotIds.Contains(slotId)));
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

    /// <summary>
    /// Lays out a colony's installed components (see <see cref="ColonyLayout"/>). Pure and deterministic: the same installations
    /// give the same layout. Lots are packed in rows (widest first, then by design id) into a strip about
    /// <see cref="StripAspect"/> times as long as it is wide, with a road between lots.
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

        public static ColonyLayout Build(ComponentInstancesDB instances, ModDataStore? data)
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

            // Shelves: left to right (west to east), rows from south to north.
            var origins = new List<(double X, double Y)>();
            double x = 0, y = 0, rowWidth = 0, length = 0;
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
                    y += rowWidth + road;
                    x = 0;
                    rowWidth = 0;
                }
                origins.Add((x, y));
                length = Math.Max(length, x + d.LengthM);
                x += d.LengthM + road;
                rowWidth = Math.Max(rowWidth, d.WidthM);
            }
            double width = y + rowWidth;

            var lots = new List<ColonyLot>();
            for (int i = 0; i < drafts.Count; i++)
            {
                var d = drafts[i];
                double minX = origins[i].X - length / 2, minY = origins[i].Y - width / 2;
                var cells = new List<ColonyLayoutCell>();
                for (int k = 0; k < d.CellCount; k++)
                {
                    int column = k % d.Columns, row = k / d.Columns;
                    double cx = minX + column * (d.Footprint.LengthM + d.Gap) + d.Footprint.LengthM / 2;
                    double cy = minY + row * (d.Footprint.WidthM + d.Gap) + d.Footprint.WidthM / 2;
                    var ids = new List<string>();
                    for (int n = k; n < d.SlotIds.Count; n += d.CellCount)
                        ids.Add(d.SlotIds[n]);
                    cells.Add(new ColonyLayoutCell(new RectM(cx, cy, d.Footprint.LengthM, d.Footprint.WidthM), ids));
                }
                lots.Add(new ColonyLot(d.Design, d.Kind, d.Count, d.Operational, d.Footprint, d.Shape,
                    RectM.FromMinMax(minX, minY, minX + d.LengthM, minY + d.WidthM), d.Columns, d.Rows, cells));
            }
            return new ColonyLayout(length, width, lots, road);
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
