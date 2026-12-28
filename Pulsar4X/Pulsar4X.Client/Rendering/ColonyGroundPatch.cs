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

        /// <summary>The colony's runway, when its Spaceport has one (<see cref="SpaceportStyle.Runway"/>): its middle, on the ground. It runs east and west.</summary>
        public ColonyPadAnchor? Strip { get; init; }

        /// <summary>How far from the site anything of the patch lies, metres, its runway included.</summary>
        public double ReachM => Strip is { } strip
            ? Math.Max(SpanM, Math.Abs(strip.EastM) + strip.NorthM + ColonyGroundPatchBuilder.StripLengthM / 2) : SpanM;

        /// <summary>The texture of each of the mesh's triangles (<see cref="ColonyPatchSkin"/>).</summary>
        public required ColonySkin Skin { get; init; }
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
        static readonly (byte r, byte g, byte b) TarmacColour = (104, 106, 110), PaintColour = (228, 228, 218), SteelColour = (150, 154, 160);

        /// <summary>A runway's length and width, and how far its middle line lies north of the patch's edge, metres.</summary>
        public const double StripLengthM = 600, StripWidthM = 30, StripOffM = 45;

        // How long each length of it is laid in, metres.
        const double StripBayM = 30;

        /// <summary>The launch and catch tower's height over the pad, how far its mast stands from the pad's middle, and how far either side
        /// of that middle its arms lie, metres. The arms' tops are where a caught ferry's flaps and a caught booster's fins rest
        /// (<see cref="SpaceportFerryFlight.CatchLengths"/>, <see cref="SpaceportFerryFlight.BoosterCatchLengths"/>).</summary>
        public const double TowerHeightM = 3 * SpaceportShuttle.LengthM, TowerOffM = 9, ArmsApartM = 1.6, ArmsHeightM = 2.15 * SpaceportShuttle.LengthM;

        /// <summary>
        /// The patch of <paramref name="view"/>, with what its Spaceport's look adds: a runway north of it
        /// (<see cref="SpaceportStyle.Runway"/>) or a launch and catch tower over its pad (<see cref="SpaceportStyle.CatchTower"/>).
        /// Neither with no style given, or no Spaceport.
        /// </summary>
        public static ColonyGroundPatch Build(ColonyLayoutView view, SpaceportStyle? style = null)
        {
            var palette = new List<(byte r, byte g, byte b)>
            {
                (255, 255, 255), (255, 255, 255), (255, 255, 255), PitColour, PadColour,
            };
            var skin = new ColonyPatchSkin();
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
            AddFlat(b, -halfL, -halfW, halfL, halfW, 0, ColonyGroundPatch.GroundPart);
            skin.Cover(b, ColonyLook.Ground, 0, 0, halfL, halfW);
            AddFrame(b, halfL, halfW);
            skin.Cover(b, ColonyLook.Plain);

            bool simple = EstimateTriangles(view) > MaxDetailedTriangles;
            double top = BorderHeightM;
            for (int l = 0; l < view.Lots.Count; l++)
            {
                var lot = view.Lots[l];
                AddFlat(b, lot.MinX, lot.MinY, lot.MinX + lot.LengthM, lot.MinY + lot.WidthM, ApronHeightM, ColonyGroundPatch.ApronPart);
                // From the design and not the lot's place, so a facility keeps its look as the colony grows round it.
                uint seed = SeedOf(lot.DesignId);
                skin.Cover(b, ColonyLook.Concrete, lot.MinX + lot.LengthM / 2, lot.MinY + lot.WidthM / 2, lot.LengthM / 2, lot.WidthM / 2, seed: seed);
                var side = SideOf(view, l);
                var kind = ColonyLayoutMath.KindColour(lot.Kind);
                int pad = lot.Kind == "spaceport" ? PadZone(lot) : -1;
                if (simple)
                {
                    double h = Math.Max(MinPieceHeightM, side?.TopM > 0 ? side.TopM : lot.HeightM);
                    byte part = Colour(Tinted(kind.X, kind.Y, kind.Z));
                    for (int c = 0; c < lot.Cells.Count; c++)
                    {
                        var cell = lot.Cells[c];
                        AddPrism(b, cell.CentreX, cell.CentreY, lot.CellLengthM / 2, lot.CellWidthM / 2, ApronHeightM, ApronHeightM + h, 4, 1, part);
                        skin.Cover(b, ColonyLook.Hall, cell.CentreX, cell.CentreY, lot.CellLengthM / 2, lot.CellWidthM / 2, ApronHeightM, ApronHeightM + h,
                            seed: ColonyPatchSkin.Seed(seed, c), bare: true);
                    }
                    top = Math.Max(top, ApronHeightM + h);
                    continue;
                }
                for (int z = 0; z < lot.Zones.Count; z++)
                {
                    var zone = lot.Zones[z];
                    var (lo, hi) = Heights(lot, side, z);
                    double rx = (zone.MaxX - zone.MinX) / 2, ry = (zone.MaxY - zone.MinY) / 2;
                    if (!(rx > 0) || !(ry > 0) || z != pad && IsInsideAnother(lot, side, z))
                        continue;
                    double ox = (zone.MinX + zone.MaxX) / 2, oy = (zone.MinY + zone.MaxY) / 2;
                    if (hi <= 0)
                    {
                        // Wholly underground (a pit, a shaft): its mouth on the ground.
                        foreach (var cell in lot.Cells)
                        {
                            double px = cell.CentreX + ox, py = cell.CentreY + oy;
                            AddFlat(b, px - rx, py - ry, px + rx, py + ry, ApronHeightM + 0.02, ColonyGroundPatch.PitPart);
                            skin.Cover(b, zone.Op is "disc" or "bell" ? ColonyLook.Pit : ColonyLook.Plain, px, py, rx, ry);
                        }
                        continue;
                    }
                    double z0 = ApronHeightM + Math.Max(0, lo), z1 = ApronHeightM + Math.Max(hi, Math.Max(0, lo) + MinPieceHeightM);
                    top = Math.Max(top, z1);
                    bool round = zone.Op is "disc" or "bell";
                    var look = lot.Kind == "spaceport" && round && zone.Id.Contains("pad", StringComparison.Ordinal) ? ColonyLook.Pad : ColonyPatchSkin.LookOf(zone);
                    var c = ColonyLayoutMath.ZoneColour(zone, z, kind);
                    byte part = z == pad || look == ColonyLook.Pad ? ColonyGroundPatch.PadPart : Colour(look switch
                    {
                        ColonyLook.Heap or ColonyLook.Earth => ToBytes(c.X, c.Y, c.Z),
                        // A crop's green, with a hint of the plan's bright one.
                        ColonyLook.Field => ToBytes(0.2f * c.X + 0.27f, 0.2f * c.Y + 0.33f, 0.2f * c.Z + 0.17f),
                        _ => Tinted(c.X, c.Y, c.Z),
                    });
                    bool dome = round && ColonyPatchSkin.IsDome(look);
                    int sides = dome ? DomeSides : round ? DiscSides : 4;
                    double taper = zone.Op == "bell" ? 0.55 : 1;
                    for (int n = 0; n < lot.Cells.Count; n++)
                    {
                        double cx = lot.Cells[n].CentreX + ox, cy = lot.Cells[n].CentreY + oy;
                        if (dome)
                            AddDome(b, cx, cy, rx, ry, z0, z1, part);
                        else
                            AddPrism(b, cx, cy, rx, ry, z0, z1, sides, taper, part);
                        skin.Cover(b, look, cx, cy, rx, ry, z0, z1, sides, taper, ColonyPatchSkin.Seed(ColonyPatchSkin.Seed(seed, n), z));
                    }
                }
            }
            var landing = PadOf(view);
            ColonyPadAnchor? strip = null;
            if (landing.Source != ColonyPadSource.SiteCentre && style == SpaceportStyle.Runway)
            {
                strip = new ColonyPadAnchor(0, halfW + StripOffM, 0, landing.Source);
                AddStrip(b, skin, halfW, Math.Clamp(landing.EastM, 8 - halfL, halfL - 8), Colour(TarmacColour), Colour(PaintColour));
            }
            else if (landing.Source != ColonyPadSource.SiteCentre && style == SpaceportStyle.CatchTower)
            {
                AddTower(b, skin, landing, landing.EastM <= CellMiddleOf(view) ? -1 : 1, Colour(SteelColour));
                top = Math.Max(top, landing.UpM + TowerHeightM);
            }
            var mesh = b.ToMesh();
            return new ColonyGroundPatch(mesh, palette.ToArray(), halfL, halfW, top, landing, simple, Revision(view)) { Strip = strip, Skin = skin.Build(mesh) };
        }

        // Whether a zone stands wholly inside another one (the fuel in its tank, goods in their shed): it cannot be seen, and faces that
        // close would sort wrongly through the other's roof.
        static bool IsInsideAnother(ColonyLotView lot, ColonySideLotView? side, int zone)
        {
            var z = lot.Zones[zone];
            var (foot, top) = Heights(lot, side, zone);
            double x = (z.MinX + z.MaxX) / 2, y = (z.MinY + z.MaxY) / 2;
            // A round one's corners are cut off.
            double reach = z.Op is "disc" or "bell" ? Math.Sqrt(0.5) : 1;
            for (int o = 0; o < lot.Zones.Count; o++)
            {
                var other = lot.Zones[o];
                var (otherFoot, otherTop) = Heights(lot, side, o);
                if (o == zone || other.Op == "bell" || other.Op == "disc" && ColonyPatchSkin.IsDome(ColonyPatchSkin.LookOf(other))
                    || !(otherTop > 0) || top > otherTop || top == otherTop && o > zone || Math.Max(0, foot) < otherFoot
                    || z.MinX < other.MinX || z.MaxX > other.MaxX || z.MinY < other.MinY || z.MaxY > other.MaxY)
                    continue;
                if (other.Op != "disc")
                    return true;
                double dx = (Math.Abs(x - (other.MinX + other.MaxX) / 2) + reach * (z.MaxX - z.MinX) / 2) / ((other.MaxX - other.MinX) / 2);
                double dy = (Math.Abs(y - (other.MinY + other.MaxY) / 2) + reach * (z.MaxY - z.MinY) / 2) / ((other.MaxY - other.MinY) / 2);
                if (dx * dx + dy * dy <= 1)
                    return true;
            }
            return false;
        }

        // A design's seed, the same on every machine and run (a string's own hash is not).
        static uint SeedOf(string designId)
        {
            uint h = 2166136261;
            foreach (char c in designId)
                h = unchecked((h ^ c) * 16777619);
            return h;
        }

        // How far east the middle of the Spaceport's first cell is (PadOf's): the tower stands on the pad's other side.
        static double CellMiddleOf(ColonyLayoutView view) => view.Lots.First(l => l.Kind == "spaceport" && l.Cells.Count > 0).Cells[0].CentreX;

        // The runway along y = halfW + StripOffM, laid in bays that nowhere overlap: tarmac, white lines at its sides, dashes down the
        // middle and bars at either end; and a taxiway to it from the patch at taxiX.
        static void AddStrip(ModelMeshBuilder b, ColonyPatchSkin skin, double halfW, double taxiX, byte tarmac, byte paint)
        {
            const double half = StripWidthM / 2, line = 1;
            double y = halfW + StripOffM;
            void Lay(double x0, double y0, double x1, double y1, bool painted)
            {
                AddFlat(b, x0, y + y0, x1, y + y1, 0, painted ? paint : tarmac);
                skin.Cover(b, painted ? ColonyLook.Plain : ColonyLook.Concrete, (x0 + x1) / 2, y + (y0 + y1) / 2, (x1 - x0) / 2, (y1 - y0) / 2);
            }
            for (double x = -StripLengthM / 2; x < StripLengthM / 2 - 1; x += StripBayM)
            {
                double end = x + StripBayM;
                Lay(x, -half, end, -half + line, true);
                Lay(x, half - line, end, half, true);
                bool first = x < -StripLengthM / 2 + 1, last = end > StripLengthM / 2 - 1;
                if (first || last)
                {
                    // Bars along the runway over most of its last bay.
                    double bars0 = first ? x + 4 : x, bars1 = first ? end : end - 4;
                    Lay(first ? x : bars1, -half + line, first ? bars0 : end, half - line, false);
                    const int bars = 13;
                    for (int k = 0; k < bars; k++)
                        Lay(bars0, -half + line + k * (StripWidthM - 2 * line) / bars, bars1, -half + line + (k + 1) * (StripWidthM - 2 * line) / bars, k % 2 == 1);
                }
                else if ((int)Math.Round((x + StripLengthM / 2) / StripBayM) % 2 == 0)
                {
                    Lay(x, -half + line, end, -line / 2, false);
                    Lay(x, -line / 2, end, line / 2, true);
                    Lay(x, line / 2, end, half - line, false);
                }
                else
                    Lay(x, -half + line, end, half - line, false);
            }
            Lay(taxiX - 6, -StripOffM, taxiX + 6, -half, false);
        }

        // The tower beside the pad, on its west (side -1) or east: a lattice mast with a crane head, and two arms reaching past the pad's
        // middle on either side of it.
        static void AddTower(ModelMeshBuilder b, ColonyPatchSkin skin, ColonyPadAnchor pad, int side, byte steel)
        {
            double mast = pad.EastM + side * TowerOffM, y = pad.NorthM, z = pad.UpM;
            const double half = 2.5;
            void Add(ColonyLook look, double x, double yMid, double rx, double ry, double z0, double z1)
            {
                AddPrism(b, x, yMid, rx, ry, z0, z1, 4, 1, steel);
                skin.Cover(b, look, x, yMid, rx, ry, z0, z1);
            }
            Add(ColonyLook.Concrete, mast, y, half + 1, half + 1, z, z + 2);
            // The mast under the carriage the arms ride on and over it: one through the other would not sort.
            Add(ColonyLook.Truss, mast, y, half, half, z + 2, z + ArmsHeightM - 3);
            Add(ColonyLook.Truss, mast, y, half, half, z + ArmsHeightM, z + TowerHeightM);
            // The head's beam, over the pad's middle.
            Add(ColonyLook.Truss, pad.EastM + side * TowerOffM / 2, y, TowerOffM / 2 + 1, 0.7, z + TowerHeightM, z + TowerHeightM + 1.5);
            // The carriage the arms ride on, and the arms.
            Add(ColonyLook.Tank, mast, y, half + 0.6, half + 0.6, z + ArmsHeightM - 3, z + ArmsHeightM);
            double root = mast - side * half, tip = pad.EastM - side * 2.5;
            foreach (int arm in new[] { -1, 1 })
                Add(ColonyLook.Truss, (root + tip) / 2, y + arm * (ArmsApartM + 0.4), Math.Abs(tip - root) / 2, 0.4, z + ArmsHeightM - 1.6, z + ArmsHeightM);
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
                    perCell += zone.Op is not ("disc" or "bell") ? 10
                        : ColonyPatchSkin.IsDome(ColonyPatchSkin.LookOf(zone)) ? DomeTriangles : 3 * DiscSides - 2;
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

        // A building's paint: pale, with a hint of the colour its kind has on the layout plan (bare, that drowns the textures).
        static (byte r, byte g, byte b) Tinted(float r, float g, float b) => ToBytes(0.6f + 0.25f * r, 0.6f + 0.25f * g, 0.6f + 0.25f * b);

        static (byte r, byte g, byte b) ToBytes(float r, float g, float b)
            => ((byte)Math.Clamp(r * 255, 0, 255), (byte)Math.Clamp(g * 255, 0, 255), (byte)Math.Clamp(b * 255, 0, 255));

        // The low frame at the edge of the ground (four strips, each a box).
        static void AddFrame(ModelMeshBuilder b, double halfL, double halfW)
        {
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

        // How far up a dome each of its rings is, and how wide there.
        internal static readonly (double Up, double Wide)[] DomeRings = { (0, 1), (0.35, 0.96), (0.7, 0.74), (0.92, 0.4) };

        /// <summary>Triangles of a dome (<see cref="AddDome"/>).</summary>
        const int DomeTriangles = 7 * DomeSides;
        internal const int DomeSides = 14;

        /// <summary>A dome on the plan <see cref="AddPrism"/> gives a round solid, up to <paramref name="z1"/> at its middle.</summary>
        static void AddDome(ModelMeshBuilder b, double cx, double cy, double rx, double ry, double z0, double z1, byte part)
        {
            var below = new int[DomeSides];
            for (int ring = 0; ring < DomeRings.Length; ring++)
            {
                var (up, wide) = DomeRings[ring];
                var above = new int[DomeSides];
                for (int k = 0; k < DomeSides; k++)
                {
                    double a = 2 * Math.PI * k / DomeSides;
                    above[k] = b.Point(cx + Math.Cos(a) * rx * wide, cy + Math.Sin(a) * ry * wide, z0 + up * (z1 - z0));
                }
                for (int k = 0; ring > 0 && k < DomeSides; k++)
                {
                    int n = (k + 1) % DomeSides;
                    b.Tri(below[k], below[n], above[n], part, cx, cy, z0);
                    b.Tri(below[k], above[n], above[k], part, cx, cy, z0);
                }
                below = above;
            }
            int top = b.Point(cx, cy, z1);
            for (int k = 0; k < DomeSides; k++)
                b.Tri(below[k], below[(k + 1) % DomeSides], top, part, cx, cy, z0);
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
            public SpaceportStyle? Style;
        }

        readonly Dictionary<int, Entry> _entries = new();

        /// <summary>Patches built so far (for tests).</summary>
        public int Builds { get; private set; }

        /// <summary>The patch of colony <paramref name="colonyId"/> for <paramref name="view"/>, built when the layout or its Spaceport's look (<paramref name="style"/>) has changed.</summary>
        public ColonyGroundPatch Get(int colonyId, ColonyLayoutView view, SpaceportStyle? style = null)
        {
            if (_entries.TryGetValue(colonyId, out var entry) && entry.Style == style)
            {
                if (ReferenceEquals(entry.View, view))
                    return entry.Patch;
                if (entry.Patch.Revision == ColonyGroundPatchBuilder.Revision(view))
                {
                    entry.View = view;
                    return entry.Patch;
                }
            }
            var patch = ColonyGroundPatchBuilder.Build(view, style);
            Builds++;
            _entries[colonyId] = new Entry { View = view, Patch = patch, Style = style };
            return patch;
        }

        /// <summary>
        /// The pad of colony <paramref name="colonyId"/> (<see cref="ColonyPadAnchor"/>), for Phase 2's shuttles: from its patch when
        /// its layout was sent to us (<paramref name="view"/>), else the site (<see cref="ColonyPadAnchor.SiteCentre"/>).
        /// </summary>
        public ColonyPadAnchor PadOf(int colonyId, ColonyLayoutView? view, SpaceportStyle? style = null)
            => view != null ? Get(colonyId, view, style).Pad : ColonyPadAnchor.SiteCentre;

        /// <summary>Forgets every patch (a new game).</summary>
        public void Clear() => _entries.Clear();
    }
}
