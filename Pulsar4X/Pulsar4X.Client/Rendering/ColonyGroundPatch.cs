using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Colony ground patch 1223: a colony's patch of ground and its facilities in 3D, built once from its layout
    /// (<see cref="ColonyLayoutView"/>) for the map to draw on the planet at the colony's site (<see cref="ColonyPatchRenderer"/>).
    /// <see cref="Mesh"/> is in the local site frame (<see cref="ColonySurfaceFrame"/>: metres, +X east, +Y north, +Z up, the ground
    /// at Z = 0, the layout's middle at the origin). Each triangle's part is an index into <see cref="Palette"/>; parts
    /// <see cref="GroundPart"/>, <see cref="BorderPart"/> and <see cref="ApronPart"/> take the host planet's colour when drawn, so one
    /// patch serves any planet. <see cref="HalfLengthM"/> and <see cref="HalfWidthM"/> are the patch's half sides (border included).
    /// </summary>
    public sealed record ColonyGroundPatch(
        Mesh3D Mesh,
        (byte r, byte g, byte b)[] Palette,
        double HalfLengthM,
        double HalfWidthM,
        double TopM,
        ColonyPadAnchor Pad,
        bool Simplified,
        string Revision)
    {
        /// <summary>The bare ground of the patch: the planet's colour.</summary>
        public const byte GroundPart = 0;
        /// <summary>The patch's framing border: the planet's colour, darker.</summary>
        public const byte BorderPart = 1;
        /// <summary>A lot's levelled apron under its facilities: the planet's colour toward concrete.</summary>
        public const byte ApronPart = 2;
        /// <summary>A pit or shaft mouth (a zone wholly below the ground).</summary>
        public const byte PitPart = 3;
        /// <summary>The Spaceport's landing pad top.</summary>
        public const byte PadPart = 4;
        /// <summary>The first facility colour.</summary>
        public const byte FirstFacilityPart = 5;

        /// <summary>The patch's longest side, metres (what its size on screen is judged by).</summary>
        public double SpanM => 2 * Math.Max(HalfLengthM, HalfWidthM);
    }

    /// <summary>
    /// Builds a <see cref="ColonyGroundPatch"/> from a <see cref="ColonyLayoutView"/>. Pure and deterministic. The ground is a flat
    /// rectangle a margin round the layout with a low raised frame at its edge; each lot gets a levelled apron; each cell (one drawn
    /// copy of a facility, as the Layout tab draws it) stands each of its shape zones up as a solid: its plan rectangle from the zone
    /// (<see cref="ColonyZoneView"/>, about the cell's middle), its base and top from the side cut's pieces of that zone
    /// (<see cref="ColonySideView"/>), a box for a rect or shell zone, an upright cylinder for a disc, a tapered one for a bell. A zone
    /// wholly under the ground is a dark mouth on the ground. A colony with more pieces than <see cref="MaxDetailedTriangles"/> allows
    /// draws each cell as one box (its footprint, its tallest zone's height).
    /// </summary>
    public static class ColonyGroundPatchBuilder
    {
        /// <summary>Above this many triangles in the detailed patch, each cell is one box (<see cref="ColonyGroundPatch.Simplified"/>).</summary>
        public const int MaxDetailedTriangles = 24000;

        /// <summary>Sides of a disc or bell zone's cylinder.</summary>
        public const int DiscSides = 10;

        /// <summary>Ground round the layout, as a share of its longer side, and at least <see cref="MinMarginM"/>.</summary>
        public const double MarginShare = 0.08;
        public const double MinMarginM = 10;

        /// <summary>The frame's width as a share of the patch's longer side (at least 1 m), and its height, metres.</summary>
        public const double BorderShare = 0.012;
        public const double BorderHeightM = 0.4;

        /// <summary>How high a lot's apron stands, metres (over the bare ground, under the facilities).</summary>
        public const double ApronHeightM = 0.05;

        /// <summary>Thinnest solid drawn, metres (a landing pad a few centimetres thick still shows).</summary>
        public const double MinPieceHeightM = 0.08;

        static readonly (byte r, byte g, byte b) PitColour = (38, 34, 32);
        static readonly (byte r, byte g, byte b) PadColour = (214, 214, 200);

        public static ColonyGroundPatch Build(ColonyLayoutView view)
        {
            var palette = new List<(byte r, byte g, byte b)>
            {
                (255, 255, 255), (255, 255, 255), (255, 255, 255), PitColour, PadColour,
            };
            var paletteIndex = new Dictionary<(byte, byte, byte), byte>();
            byte Colour((byte r, byte g, byte b) c)
            {
                if (paletteIndex.TryGetValue(c, out var at))
                    return at;
                if (palette.Count >= 255)
                    return ColonyGroundPatch.FirstFacilityPart;
                at = (byte)palette.Count;
                palette.Add(c);
                paletteIndex[c] = at;
                return at;
            }

            double halfL = Math.Max(view.LengthM, 0) / 2, halfW = Math.Max(view.WidthM, 0) / 2;
            double margin = Math.Max(MinMarginM, MarginShare * 2 * Math.Max(halfL, halfW));
            halfL += margin;
            halfW += margin;
            var b = new ModelMeshBuilder();
            AddGround(b, halfL, halfW);

            bool simple = EstimateTriangles(view) > MaxDetailedTriangles;
            double top = BorderHeightM;
            for (int l = 0; l < view.Lots.Count; l++)
            {
                var lot = view.Lots[l];
                AddFlat(b, lot.MinX, lot.MinY, lot.MinX + lot.LengthM, lot.MinY + lot.WidthM, ApronHeightM, ColonyGroundPatch.ApronPart);
                var side = SideOf(view, l);
                var kind = ColonyLayoutMath.KindColour(lot.Kind);
                int pad = lot.Kind == "spaceport" ? PadZone(lot) : -1;
                if (simple)
                {
                    double h = Math.Max(MinPieceHeightM, side?.TopM > 0 ? side.TopM : lot.HeightM);
                    byte part = Colour(ToBytes(kind.X, kind.Y, kind.Z));
                    foreach (var cell in lot.Cells)
                        AddPrism(b, cell.CentreX, cell.CentreY, lot.CellLengthM / 2, lot.CellWidthM / 2, ApronHeightM, ApronHeightM + h, 4, 1, part);
                    top = Math.Max(top, ApronHeightM + h);
                    continue;
                }
                for (int z = 0; z < lot.Zones.Count; z++)
                {
                    var zone = lot.Zones[z];
                    var (lo, hi) = Heights(lot, side, z);
                    double rx = (zone.MaxX - zone.MinX) / 2, ry = (zone.MaxY - zone.MinY) / 2;
                    if (!(rx > 0) || !(ry > 0))
                        continue;
                    double ox = (zone.MinX + zone.MaxX) / 2, oy = (zone.MinY + zone.MaxY) / 2;
                    if (hi <= 0)
                    {
                        // Wholly underground (a pit, a shaft): its mouth on the ground.
                        foreach (var cell in lot.Cells)
                            AddFlat(b, cell.CentreX + ox - rx, cell.CentreY + oy - ry, cell.CentreX + ox + rx, cell.CentreY + oy + ry,
                                ApronHeightM + 0.02, ColonyGroundPatch.PitPart);
                        continue;
                    }
                    double z0 = ApronHeightM + Math.Max(0, lo), z1 = ApronHeightM + Math.Max(hi, Math.Max(0, lo) + MinPieceHeightM);
                    top = Math.Max(top, z1);
                    var c = ColonyLayoutMath.ZoneColour(zone, z, kind);
                    byte part = z == pad ? ColonyGroundPatch.PadPart : Colour(ToBytes(c.X, c.Y, c.Z));
                    int sides = zone.Op is "disc" or "bell" ? DiscSides : 4;
                    double taper = zone.Op == "bell" ? 0.55 : 1;
                    foreach (var cell in lot.Cells)
                        AddPrism(b, cell.CentreX + ox, cell.CentreY + oy, rx, ry, z0, z1, sides, taper, part);
                }
            }
            return new ColonyGroundPatch(b.ToMesh(), palette.ToArray(), halfL, halfW, top, PadOf(view), simple, Revision(view));
        }

        /// <summary>
        /// The colony's pad (<see cref="ColonyPadAnchor"/>): the first Spaceport lot's first cell, at its first "pad" zone's middle on
        /// its top; that cell's middle on its roof when it has no pad zone; the site (0, 0, 0) with no Spaceport.
        /// </summary>
        public static ColonyPadAnchor PadOf(ColonyLayoutView? view)
        {
            if (view == null)
                return ColonyPadAnchor.SiteCentre;
            for (int l = 0; l < view.Lots.Count; l++)
            {
                var lot = view.Lots[l];
                if (lot.Kind != "spaceport" || lot.Cells.Count == 0)
                    continue;
                var cell = lot.Cells[0];
                var side = SideOf(view, l);
                int pad = PadZone(lot);
                if (pad >= 0)
                {
                    var zone = lot.Zones[pad];
                    var (lo, hi) = Heights(lot, side, pad);
                    double up = ApronHeightM + Math.Max(hi, Math.Max(0, lo) + MinPieceHeightM);
                    return new ColonyPadAnchor(cell.CentreX + (zone.MinX + zone.MaxX) / 2, cell.CentreY + (zone.MinY + zone.MaxY) / 2, up,
                        ColonyPadSource.SpaceportPad);
                }
                double roof = side?.TopM > 0 ? side.TopM : lot.HeightM;
                return new ColonyPadAnchor(cell.CentreX, cell.CentreY, ApronHeightM + Math.Max(roof, 0), ColonyPadSource.SpaceportCell);
            }
            return ColonyPadAnchor.SiteCentre;
        }

        /// <summary>
        /// What the patch depends on: the layout's size and, per lot, its design, kind, counts, cell places and zones, and whether a
        /// side cut came with it. Equal revisions give equal patches, so the map rebuilds only when this changes
        /// (<see cref="ColonyGroundPatchCache"/>).
        /// </summary>
        public static string Revision(ColonyLayoutView view)
        {
            var text = new StringBuilder();
            text.Append(F(view.LengthM)).Append('x').Append(F(view.WidthM)).Append(view.Side != null ? "|s" : "|-");
            foreach (var lot in view.Lots)
            {
                text.Append('|').Append(lot.DesignId).Append(':').Append(lot.Kind).Append(':').Append(lot.Count).Append(':')
                    .Append(F(lot.MinX)).Append(',').Append(F(lot.MinY)).Append(',').Append(F(lot.CellLengthM)).Append(',')
                    .Append(F(lot.CellWidthM)).Append(',').Append(F(lot.HeightM)).Append(':').Append(lot.Cells.Count).Append(':')
                    .Append(lot.Zones.Count);
            }
            return text.ToString();

            static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>Triangles the detailed patch would have (ground and frame left out).</summary>
        public static int EstimateTriangles(ColonyLayoutView view)
        {
            long total = 0;
            foreach (var lot in view.Lots)
            {
                int perCell = 0;
                foreach (var zone in lot.Zones)
                    perCell += zone.Op is "disc" or "bell" ? 3 * DiscSides - 2 : 10;
                total += (long)perCell * lot.Cells.Count + 2;
            }
            return (int)Math.Min(total, int.MaxValue);
        }

        /// <summary>The first zone of a Spaceport lot with "pad" in its id, or -1.</summary>
        static int PadZone(ColonyLotView lot)
        {
            for (int z = 0; z < lot.Zones.Count; z++)
                if (lot.Zones[z].Id.Contains("pad", StringComparison.Ordinal))
                    return z;
            return -1;
        }

        static ColonySideLotView? SideOf(ColonyLayoutView view, int lot)
            => view.Side?.Lots.FirstOrDefault(s => s.Lot == lot);

        /// <summary>A zone's base and top over the ground, metres: from the side cut's pieces of it; without any, the lot's height from
        /// the ground.</summary>
        static (double Lo, double Hi) Heights(ColonyLotView lot, ColonySideLotView? side, int zone)
        {
            double lo = double.MaxValue, hi = double.MinValue;
            if (side != null)
                foreach (var p in side.Pieces)
                    if (p.Zone == zone)
                    {
                        lo = Math.Min(lo, p.MinY);
                        hi = Math.Max(hi, p.MaxY);
                    }
            return hi > lo ? (lo, hi) : (0, Math.Max(lot.HeightM, MinPieceHeightM));
        }

        static (byte r, byte g, byte b) ToBytes(float r, float g, float b)
            => ((byte)Math.Clamp(r * 255, 0, 255), (byte)Math.Clamp(g * 255, 0, 255), (byte)Math.Clamp(b * 255, 0, 255));

        // The bare ground, and the low frame at its edge (four strips, each a box).
        static void AddGround(ModelMeshBuilder b, double halfL, double halfW)
        {
            AddFlat(b, -halfL, -halfW, halfL, halfW, 0, ColonyGroundPatch.GroundPart);
            double w = Math.Max(1, BorderShare * 2 * Math.Max(halfL, halfW));
            double h = BorderHeightM;
            AddBox(b, -halfL, -halfW, halfL, -halfW + w, 0, h, ColonyGroundPatch.BorderPart);
            AddBox(b, -halfL, halfW - w, halfL, halfW, 0, h, ColonyGroundPatch.BorderPart);
            AddBox(b, -halfL, -halfW + w, -halfL + w, halfW - w, 0, h, ColonyGroundPatch.BorderPart);
            AddBox(b, halfL - w, -halfW + w, halfL, halfW - w, 0, h, ColonyGroundPatch.BorderPart);
        }

        // A flat rectangle facing up at height z.
        static void AddFlat(ModelMeshBuilder b, double x0, double y0, double x1, double y1, double z, byte part)
        {
            int a = b.Point(x0, y0, z), c = b.Point(x1, y0, z), d = b.Point(x1, y1, z), e = b.Point(x0, y1, z);
            double cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
            b.Tri(a, c, d, part, cx, cy, z - 1);
            b.Tri(a, d, e, part, cx, cy, z - 1);
        }

        static void AddBox(ModelMeshBuilder b, double x0, double y0, double x1, double y1, double z0, double z1, byte part)
            => AddPrism(b, (x0 + x1) / 2, (y0 + y1) / 2, (x1 - x0) / 2, (y1 - y0) / 2, z0, z1, 4, 1, part);

        /// <summary>
        /// An upright prism round (<paramref name="cx"/>, <paramref name="cy"/>) from <paramref name="z0"/> to <paramref name="z1"/>: a box
        /// (<paramref name="sides"/> 4, its corners at ±<paramref name="rx"/>, ±<paramref name="ry"/>), else an elliptic cylinder of that
        /// many sides, its top <paramref name="taper"/> of its foot. Walls and roof, no floor (it stands on the ground).
        /// </summary>
        static void AddPrism(ModelMeshBuilder b, double cx, double cy, double rx, double ry, double z0, double z1, int sides, double taper, byte part)
        {
            var foot = new int[sides];
            var head = new int[sides];
            for (int k = 0; k < sides; k++)
            {
                double ux, uy;
                if (sides == 4)
                {
                    // Corners SW, SE, NE, NW.
                    ux = k is 1 or 2 ? 1 : -1;
                    uy = k >= 2 ? 1 : -1;
                }
                else
                {
                    double a = 2 * Math.PI * k / sides;
                    ux = Math.Cos(a);
                    uy = Math.Sin(a);
                }
                foot[k] = b.Point(cx + ux * rx, cy + uy * ry, z0);
                head[k] = b.Point(cx + ux * rx * taper, cy + uy * ry * taper, z1);
            }
            double mz = (z0 + z1) / 2;
            for (int k = 0; k < sides; k++)
            {
                int n = (k + 1) % sides;
                b.Tri(foot[k], foot[n], head[n], part, cx, cy, mz);
                b.Tri(foot[k], head[n], head[k], part, cx, cy, mz);
            }
            for (int k = 1; k + 1 < sides; k++)
                b.Tri(head[0], head[k], head[k + 1], part, cx, cy, z0);
        }
    }

    /// <summary>
    /// Colony ground patch 1223: how strongly the 3D patch, and the flat colony marker under it, are drawn by the patch's size on
    /// screen. Nothing of the patch while it is under <see cref="MinSpanPx"/> across (the marker shows alone), a smoothstep on the
    /// log of the size up to <see cref="FullSpanPx"/>, then the patch alone. The patch also fades out over the last
    /// <see cref="LimbFade"/> of the planet's edge (the site's up toward the viewer under that), so it does not pop at the limb.
    /// </summary>
    public static class ColonyGroundPatchFade
    {
        public const double MinSpanPx = 10;
        public const double FullSpanPx = 40;
        public const double LimbFade = 0.08;

        /// <summary>The patch's strength, 0..1, at <paramref name="spanPx"/> across on screen; NaN is 0.</summary>
        public static double Alpha(double spanPx)
        {
            if (!(spanPx > MinSpanPx))
                return 0;
            if (spanPx >= FullSpanPx)
                return 1;
            return PlanetaryTraffic.Smooth(Math.Log(spanPx / MinSpanPx) / Math.Log(FullSpanPx / MinSpanPx));
        }

        /// <summary>The patch's strength with its site's up at <paramref name="upTowardViewer"/> (the view Z of its unit up).</summary>
        public static double Alpha(double spanPx, double upTowardViewer)
            => Alpha(spanPx) * PlanetaryTraffic.Smooth(upTowardViewer / LimbFade);

        /// <summary>The flat marker's strength: what the patch leaves (1 when there is no patch).</summary>
        public static double MarkerAlpha(double patchAlpha) => 1 - Math.Clamp(patchAlpha, 0, 1);
    }

    /// <summary>
    /// Colony ground patch 1223: the built patches, one per colony, kept while its layout's revision
    /// (<see cref="ColonyGroundPatchBuilder.Revision"/>) is unchanged, so a patch is built once per layout change and not each frame.
    /// The same layout view object (the projector keeps one per layout) skips even the revision. UI thread only.
    /// </summary>
    public sealed class ColonyGroundPatchCache
    {
        public static ColonyGroundPatchCache Shared { get; } = new();

        sealed class Entry
        {
            public ColonyLayoutView View = null!;
            public ColonyGroundPatch Patch = null!;
        }

        readonly Dictionary<int, Entry> _entries = new();

        /// <summary>Patches built so far (for tests).</summary>
        public int Builds { get; private set; }

        /// <summary>The patch of colony <paramref name="colonyId"/> for <paramref name="view"/>, built when the layout has changed.</summary>
        public ColonyGroundPatch Get(int colonyId, ColonyLayoutView view)
        {
            if (_entries.TryGetValue(colonyId, out var entry))
            {
                if (ReferenceEquals(entry.View, view))
                    return entry.Patch;
                if (entry.Patch.Revision == ColonyGroundPatchBuilder.Revision(view))
                {
                    entry.View = view;
                    return entry.Patch;
                }
            }
            var patch = ColonyGroundPatchBuilder.Build(view);
            Builds++;
            _entries[colonyId] = new Entry { View = view, Patch = patch };
            return patch;
        }

        /// <summary>
        /// The pad of colony <paramref name="colonyId"/> (<see cref="ColonyPadAnchor"/>), for Phase 2's shuttles: from its patch when
        /// its layout was sent to us (<paramref name="view"/>), else the site (<see cref="ColonyPadAnchor.SiteCentre"/>).
        /// </summary>
        public ColonyPadAnchor PadOf(int colonyId, ColonyLayoutView? view) => view != null ? Get(colonyId, view).Pad : ColonyPadAnchor.SiteCentre;

        /// <summary>Forgets every patch (a new game).</summary>
        public void Clear() => _entries.Clear();
    }
}
