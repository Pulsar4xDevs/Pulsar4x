using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>Where the colony layout canvas looks: the world point at its centre and the pixels per metre. North is up.</summary>
    public readonly record struct ColonyLayoutCamera(double CentreX, double CentreY, double PxPerM)
    {
        /// <summary>A world point (metres, +X east, +Y north) on a canvas whose centre pixel is (<paramref name="cx"/>, <paramref name="cy"/>).</summary>
        public Vector2 ToScreen(double x, double y, float cx, float cy)
            => new((float)(cx + (x - CentreX) * PxPerM), (float)(cy - (y - CentreY) * PxPerM));

        /// <summary>The world point under a pixel; the inverse of <see cref="ToScreen"/>.</summary>
        public (double X, double Y) ToWorld(float px, float py, float cx, float cy)
            => PxPerM > 0 ? (CentreX + (px - cx) / PxPerM, CentreY - (py - cy) / PxPerM) : (CentreX, CentreY);
    }

    /// <summary>
    /// What is under the mouse on the colony layout: a lot, the cell (plan) or column (side) in it (or -1), the zone there (or -1),
    /// and how many installations that cell or column stands for.
    /// </summary>
    public readonly record struct ColonyLayoutHit(ColonyLotView Lot, int Cell, int Zone, int Units = 1);

    /// <summary>The pure side of the colony window's Layout tab: fitting, zooming, hit tests, colours and tooltips.</summary>
    public static class ColonyLayoutMath
    {
        /// <summary>Share of the canvas the whole strip fills when fitted.</summary>
        public const double FitFraction = 0.92;

        /// <summary>A cell smaller than this many pixels is a plain rectangle, without its zones.</summary>
        public const float ZoneDetailPx = 6f;

        /// <summary>A cell smaller than this many pixels is not drawn on its own: the lot is one filled rectangle.</summary>
        public const float CellDetailPx = 1.5f;

        /// <summary>The camera that shows the whole strip on a canvas, centred.</summary>
        public static ColonyLayoutCamera Fit(ColonyLayoutView view, double canvasW, double canvasH)
        {
            double l = Math.Max(view.LengthM, 1), w = Math.Max(view.WidthM, 1);
            double ppm = FitFraction * Math.Min(Math.Max(canvasW, 1) / l, Math.Max(canvasH, 1) / w);
            return new ColonyLayoutCamera(0, 0, ppm);
        }

        /// <summary>The camera zoomed by <paramref name="factor"/> about a world point, which stays under the same pixel.</summary>
        public static ColonyLayoutCamera ZoomAbout(ColonyLayoutCamera camera, double factor, double worldX, double worldY)
        {
            if (!(factor > 0) || !double.IsFinite(factor))
                return camera;
            double ppm = Math.Clamp(camera.PxPerM * factor, 1e-6, 1e4);
            double kept = camera.PxPerM / ppm;
            return new ColonyLayoutCamera(worldX - (worldX - camera.CentreX) * kept, worldY - (worldY - camera.CentreY) * kept, ppm);
        }

        /// <summary>The lot, cell and zone at a world point, or null when it is on no lot.</summary>
        public static ColonyLayoutHit? HitTest(ColonyLayoutView view, double x, double y)
        {
            foreach (var lot in view.Lots)
            {
                if (x < lot.MinX || x > lot.MinX + lot.LengthM || y < lot.MinY || y > lot.MinY + lot.WidthM)
                    continue;
                for (int c = 0; c < lot.Cells.Count; c++)
                {
                    var cell = lot.Cells[c];
                    double lx = x - cell.CentreX, ly = y - cell.CentreY;
                    if (Math.Abs(lx) > lot.CellLengthM / 2 || Math.Abs(ly) > lot.CellWidthM / 2)
                        continue;
                    return new ColonyLayoutHit(lot, c, ZoneAt(lot.Zones, lx, ly), cell.Units);
                }
                return new ColonyLayoutHit(lot, -1, -1);
            }
            return null;
        }

        /// <summary>
        /// The camera that shows the whole side cut on a canvas: the street's length and everything from the bottom of the ground
        /// to the highest roof, centred.
        /// </summary>
        public static ColonyLayoutCamera FitSide(ColonySideView side, double canvasW, double canvasH)
        {
            double l = Math.Max(side.LengthM, 1), h = Math.Max(side.TopM + side.GroundDepthM, 1);
            double ppm = FitFraction * Math.Min(Math.Max(canvasW, 1) / l, Math.Max(canvasH, 1) / h);
            return new ColonyLayoutCamera(0, (side.TopM - side.GroundDepthM) / 2, ppm);
        }

        /// <summary>
        /// The lot, column and zone at a point of the side cut (X east, Y up), or null when it is on no column. The zone is the
        /// topmost piece there (a hall only on its walls); a point in a column's box but on no piece is the column with no zone.
        /// </summary>
        public static ColonyLayoutHit? HitTestSide(ColonyLayoutView view, double x, double y)
        {
            if (view.Side == null)
                return null;
            foreach (var side in view.Side.Lots)
            {
                if (x < side.MinX || x > side.MaxX || side.Lot < 0 || side.Lot >= view.Lots.Count)
                    continue;
                var lot = view.Lots[side.Lot];
                for (int c = 0; c < side.Cells.Count; c++)
                {
                    double lx = x - side.Cells[c].CentreX;
                    if (Math.Abs(lx) > lot.CellLengthM / 2)
                        continue;
                    int zone = PieceAt(side.Pieces, lx, y);
                    double bottom = side.Pieces.Count > 0 ? Math.Min(0, side.Pieces.Min(p => p.MinY)) : 0;
                    if (zone < 0 && (y < bottom || y > side.TopM))
                        return null;
                    return new ColonyLayoutHit(lot, c, zone, side.Cells[c].Units);
                }
            }
            return null;
        }

        /// <summary>The zone of the topmost piece (the last in paint order) at a point about the column's centre, or -1. A shell is hit only on its wall.</summary>
        public static int PieceAt(IReadOnlyList<ColonyPieceView> pieces, double x, double y)
        {
            for (int i = pieces.Count - 1; i >= 0; i--)
            {
                var p = pieces[i];
                if (x < p.MinX || x > p.MaxX || y < p.MinY || y > p.MaxY)
                    continue;
                if (p.Shell)
                {
                    double wall = Math.Max(p.WallM, 1e-9);
                    if (x > p.MinX + wall && x < p.MaxX - wall && y > p.MinY + wall && y < p.MaxY - wall)
                        continue;
                }
                return p.Zone;
            }
            return -1;
        }

        /// <summary>The topmost zone (the last in paint order) at a point about the cell centre, or -1. A shell is hit only on its wall.</summary>
        public static int ZoneAt(IReadOnlyList<ColonyZoneView> zones, double x, double y)
        {
            for (int i = zones.Count - 1; i >= 0; i--)
            {
                var z = zones[i];
                if (x < z.MinX || x > z.MaxX || y < z.MinY || y > z.MaxY)
                    continue;
                if (z.Op is "disc" or "bell")
                {
                    double rx = (z.MaxX - z.MinX) / 2, ry = (z.MaxY - z.MinY) / 2;
                    double dx = (x - (z.MinX + rx)) / Math.Max(rx, 1e-9), dy = (y - (z.MinY + ry)) / Math.Max(ry, 1e-9);
                    if (dx * dx + dy * dy > 1)
                        continue;
                }
                else if (z.Op == "shell")
                {
                    double rim = Math.Max(z.RimM, 1e-9);
                    bool inside = x > z.MinX + rim && x < z.MaxX - rim && y > z.MinY + rim && y < z.MaxY - rim;
                    if (inside)
                        continue;
                }
                return i;
            }
            return -1;
        }

        static readonly Dictionary<string, Vector4> KindColours = new(StringComparer.Ordinal)
        {
            ["mine"] = new(0.80f, 0.55f, 0.30f, 1f),
            ["industry"] = new(0.55f, 0.62f, 0.72f, 1f),
            ["refinery"] = new(0.85f, 0.45f, 0.35f, 1f),
            ["research"] = new(0.45f, 0.70f, 0.95f, 1f),
            ["power"] = new(0.95f, 0.85f, 0.30f, 1f),
            ["storage"] = new(0.68f, 0.52f, 0.36f, 1f),
            ["fuel"] = new(0.95f, 0.55f, 0.20f, 1f),
            ["habitat"] = new(0.40f, 0.80f, 0.50f, 1f),
            ["admin"] = new(0.80f, 0.70f, 0.95f, 1f),
            ["logistics"] = new(0.50f, 0.78f, 0.78f, 1f),
            ["spaceport"] = new(0.72f, 0.82f, 0.95f, 1f),
            ["shipyard"] = new(0.60f, 0.65f, 0.88f, 1f),
            ["academy"] = new(0.88f, 0.60f, 0.75f, 1f),
            ["airfield"] = new(0.58f, 0.72f, 0.62f, 1f),
            ["survey"] = new(0.78f, 0.72f, 0.45f, 1f),
            ["farm"] = new(0.55f, 0.82f, 0.30f, 1f),
        };

        /// <summary>The colour of a facility kind; grey for a kind not in the list.</summary>
        public static Vector4 KindColour(string kind)
            => KindColours.TryGetValue(kind, out var c) ? c : new Vector4(0.62f, 0.62f, 0.62f, 1f);

        /// <summary>A zone's colour: what it holds for a store, else the kind's colour lightened or darkened by its place in the shape.</summary>
        public static Vector4 ZoneColour(ColonyZoneView zone, int index, Vector4 kind)
        {
            if (zone.Contents == "fuel")
                return new Vector4(0.85f, 0.45f, 0.15f, 1f);
            if (zone.Contents == "cargo")
                return new Vector4(0.50f, 0.40f, 0.30f, 1f);
            float k = (index % 3) switch { 0 => 0.8f, 1 => 1.0f, _ => 1.15f };
            return new Vector4(Math.Min(kind.X * k, 1f), Math.Min(kind.Y * k, 1f), Math.Min(kind.Z * k, 1f), 1f);
        }

        /// <summary>A lot's label: its name, and the count when there is more than one.</summary>
        public static string LotLabel(ColonyLotView lot) => lot.Count > 1 ? $"{lot.Name} x{lot.Count}" : lot.Name;

        public static string Metres(double m)
            => m >= 10000 ? (m / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " km"
             : m >= 100 ? m.ToString("0", CultureInfo.InvariantCulture) + " m"
             : m >= 10 ? m.ToString("0.0", CultureInfo.InvariantCulture) + " m"
             : m.ToString("0.00", CultureInfo.InvariantCulture) + " m";

        static string Area(double m2)
            => m2 >= 1e6 ? (m2 / 1e6).ToString("0.00", CultureInfo.InvariantCulture) + " km²" : m2.ToString("N0", CultureInfo.InvariantCulture) + " m²";

        static string Mass(double kg)
            => kg >= 1000 ? (kg / 1000).ToString("N1", CultureInfo.InvariantCulture) + " t" : kg.ToString("N0", CultureInfo.InvariantCulture) + " kg";

        /// <summary>The hover text for a hit.</summary>
        public static string Tooltip(ColonyLayoutHit hit)
        {
            var lot = hit.Lot;
            var lines = new List<string>
            {
                lot.TemplateName.Length > 0 && lot.TemplateName != lot.Name ? $"{lot.Name} ({lot.TemplateName})" : lot.Name,
                $"{lot.Kind}: {lot.Count} installed, {lot.OperationalCount} operational",
                $"Each: {Metres(lot.CellLengthM)} x {Metres(lot.CellWidthM)}, {Metres(lot.HeightM)} tall, {Area(lot.CellLengthM * lot.CellWidthM)}, {Mass(lot.UnitMassKg)}",
                $"Lot: {Metres(lot.LengthM)} x {Metres(lot.WidthM)}",
            };
            if (hit.Cell >= 0 && hit.Units > 1)
                lines.Add($"This copy stands for {hit.Units} installations");
            if (hit.Zone >= 0)
            {
                var zone = lot.Zones[hit.Zone];
                lines.Add("");
                lines.Add($"{zone.Id} ({zone.Op})");
                if (zone.Contents != null)
                    lines.Add($"Holds: {zone.Contents}");
                if (zone.Materials.Length > 0)
                    lines.Add($"Material: {zone.Materials}");
                lines.Add(string.Format(CultureInfo.InvariantCulture, "{0:0.#}% of the mass, about {1}", zone.MassShare * 100, Mass(zone.MassShare * lot.UnitMassKg)));
                lines.Add($"Size: {Metres(zone.MaxX - zone.MinX)} x {Metres(zone.MaxY - zone.MinY)}");
            }
            return string.Join("\n", lines);
        }

        /// <summary>The grid spacing: the smallest 1, 2, 5 x 10^n metres at least <paramref name="minPx"/> pixels apart.</summary>
        public static double GridStepM(double pxPerM, double minPx = 40)
        {
            if (!(pxPerM > 0))
                return 1;
            double want = minPx / pxPerM;
            double p = Math.Pow(10, Math.Floor(Math.Log10(want)));
            foreach (double m in new[] { 1.0, 2.0, 5.0, 10.0 })
            {
                if (m * p >= want * (1 - 1e-9))
                    return m * p;
            }
            return 10 * p;
        }
    }
}
