using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>
    /// One column of a lot in the side cut: the copy of the facility in the lot's front row at <see cref="CentreX"/>, standing
    /// for every installation of that column (<see cref="SlotIds"/>, front row first).
    /// </summary>
    public sealed record ColonySideCell(double CentreX, IReadOnlyList<string> SlotIds);

    /// <summary>A lot in the side cut: its columns from <see cref="MinX"/> east, each drawn with the facility's <see cref="Elevation"/>.</summary>
    public sealed record ColonySideLot(ColonyLot Lot, FacilityElevation Elevation, double MinX, IReadOnlyList<ColonySideCell> Cells)
    {
        public double MaxX => MinX + Lot.RectM.Length;
    }

    /// <summary>
    /// A colony seen side-on, looking north: every lot of the <see cref="ColonyLayout"/> stood up in one street west to east,
    /// in the plan's lot order, a road apart. A lot shows its columns (the front row; the rows behind it are hidden, and each
    /// column's copy stands for them). Metres: X east, centred on the street's middle; Y up, 0 the ground.
    /// <see cref="TopM"/> is the highest roof, <see cref="BottomM"/> the deepest dig (0 or below).
    /// </summary>
    public sealed record ColonySideCut(double LengthM, double TopM, double BottomM, IReadOnlyList<ColonySideLot> Lots)
    {
        /// <summary>The lot and column that stand for <paramref name="slotId"/>, or null.</summary>
        public (ColonySideLot Lot, ColonySideCell Cell)? Find(string slotId)
        {
            foreach (var lot in Lots)
                foreach (var cell in lot.Cells)
                    if (cell.SlotIds.Contains(slotId))
                        return (lot, cell);
            return null;
        }

        /// <summary>The side cut of <paramref name="layout"/>. Deterministic.</summary>
        public static ColonySideCut Of(ColonyLayout layout)
        {
            var placed = new List<(ColonyLot Lot, FacilityElevation Elevation, double MinX, List<(double X, List<string> Slots)> Columns)>();
            double x = 0, top = 0, bottom = 0;
            foreach (var lot in layout.Lots)
            {
                if (placed.Count > 0)
                    x += layout.RoadM;
                var elevation = FacilityElevation.Of(lot.Shape, lot.Footprint);
                top = Math.Max(top, elevation.TopM);
                bottom = Math.Min(bottom, elevation.BottomM);
                var columns = new List<(double X, List<string> Slots)>();
                for (int k = 0; k < lot.Cells.Count; k++)
                {
                    int column = k % lot.Columns;
                    if (column == columns.Count)
                        columns.Add((x + lot.Cells[k].RectM.Centre.X - lot.RectM.MinX, new List<string>()));
                    columns[column].Slots.AddRange(lot.Cells[k].SlotIds);
                }
                placed.Add((lot, elevation, x, columns));
                x += lot.RectM.Length;
            }
            double half = x / 2;
            var lots = placed.Select(p => new ColonySideLot(p.Lot, p.Elevation, p.MinX - half,
                p.Columns.Select(c => new ColonySideCell(c.X - half, c.Slots)).ToList())).ToList();
            return new ColonySideCut(x, top, bottom, lots);
        }
    }
}
