using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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

        /// <summary>How far from the site anything of the patch lies, metres, its runway and the ground of its site included.</summary>
        public double ReachM => Math.Max(Math.Sqrt(2) * GroundHalfM, Strip is { } strip
            ? Math.Max(SpanM, Math.Abs(strip.EastM) + Math.Abs(strip.NorthM) +ColonyGroundPatchBuilder.StripLengthM / 2) : SpanM);

        /// <summary>The texture of each of the mesh's triangles (<see cref="ColonyPatchSkin"/>).</summary>
        public required ColonySkin Skin { get; init; }

        /// <summary>
        /// Built on the ground of its site (<see cref="ColonyGroundView"/>): half the side of that square of ground round the site, metres,
        /// its rise and fall down to nothing at its edge. 0 for the flat patch.
        /// </summary>
        public double GroundHalfM { get; init; }

        /// <summary>The mesh's first triangles are that ground, this many; the roads and bridges on it come next (<see cref="WayTriangles"/>).
        /// Both are drawn before everything else and lit as the planet's own surface is.</summary>
        public int GroundTriangles { get; init; }
        public int WayTriangles { get; init; }

        /// <summary>For each of the ground's and the ways' triangles, how much of the planet's own colour it takes, 0 to 255: none near the
        /// colony, all at the edge.</summary>
        public byte[] PlanetShare { get; init; } = Array.Empty<byte>();

        /// <summary>For each triangle on the ground of a site, how high the pad it stands on is, metres (the height that what lies flat on it
        /// is drawn first above). Empty for the flat patch, where it is 0.</summary>
        public float[] BaseM { get; init; } = Array.Empty<float>();

        /// <summary>The <see cref="ColonyGroundView.Key"/> of the ground it was built on, "" for none.</summary>
        public string GroundKey { get; init; } = "";

        /// <summary>On the ground of a site, its ways as laid (<see cref="ColonyWay"/>): the ground's roads and bridges, the colony's streets and the
        /// links between them. Empty for the flat patch.</summary>
        public IReadOnlyList<ColonyWay> Ways { get; init; } = Array.Empty<ColonyWay>();

        /// <summary>The layout as the patch stands it: on the ground of a site each facility where it was fitted to that ground
        /// (<see cref="ColonyGroundPatchBuilder"/>), else the layout as it was sent.</summary>
        public ColonyLayoutView? Layout { get; init; }

        /// <summary>The ground of the site it was built on (what its ground texture is baked from, <see cref="ColonyGroundBake"/>); null for none.</summary>
        public ColonyGroundView? Ground { get; init; }

        /// <summary>On the ground of a site, the normal of the ground's mesh at each of its points (x, y, z by point, the mean of the
        /// ground triangles' round it; zero for the rest), so that the ground is lit smoothly from corner to corner.</summary>
        public float[] GroundNormals { get; init; } = Array.Empty<float>();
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
    public static partial class ColonyGroundPatchBuilder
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
        /// <para>With the <paramref name="ground"/> of its site, the colony's saved layout stands on that (<see cref="BuildTown"/>), its runway
        /// the layout's own. Without, the ground is flat with a frame round it, and the facilities stand as the Layout tab's strip has them.</para>
        /// </summary>
        public static ColonyGroundPatch Build(ColonyLayoutView view, SpaceportStyle? style = null, ColonyGroundView? ground = null)
        {
            if (ground != null && view.Saved is { } saved)
                return BuildTown(view, saved, ground);
            var draft = new Draft();
            var (b, skin) = (draft.Mesh, draft.Skin);
            double halfL = Math.Max(view.LengthM, 0) / 2, halfW = Math.Max(view.WidthM, 0) / 2;
            double margin = Math.Max(MinMarginM, MarginShare * 2 * Math.Max(halfL, halfW));
            halfL += margin;
            halfW += margin;
            var landing = PadOf(view);
            AddFlat(b, -halfL, -halfW, halfL, halfW, 0, ColonyGroundPatch.GroundPart);
            skin.Cover(b, ColonyLook.Ground, 0, 0, halfL, halfW);
            AddFrame(b, halfL, halfW);
            skin.Cover(b, ColonyLook.Plain);

            bool simple = EstimateTriangles(view) > MaxDetailedTriangles;
            draft.TopM = BorderHeightM;
            foreach (var lot in view.Lots)
            {
                AddFlat(b, lot.MinX, lot.MinY, lot.MinX + lot.LengthM, lot.MinY + lot.WidthM, ApronHeightM, ColonyGroundPatch.ApronPart);
                skin.Cover(b, ColonyLook.Concrete, lot.MinX + lot.LengthM / 2, lot.MinY + lot.WidthM / 2, lot.LengthM / 2, lot.WidthM / 2, seed: SeedOf(lot.DesignId));
                for (int c = 0; c < lot.Cells.Count; c++)
                    AddFacility(draft, simple ? lot with { Solids = Array.Empty<ColonySolidView>() } : lot, c, lot.Cells[c].CentreX, lot.Cells[c].CentreY, 0, ApronHeightM);
            }
            ColonyPadAnchor? strip = null;
            if (landing.Source != ColonyPadSource.SiteCentre && style == SpaceportStyle.Runway)
            {
                double y = halfW + StripOffM, taxiX = Math.Clamp(landing.EastM, 8 - halfL, halfL - 8);
                strip = new ColonyPadAnchor(0, y, 0, landing.Source);
                AddStrip(draft, 0, y, 0, StripLengthM, StripWidthM, 0);
                AddFlat(b, taxiX - 6, halfW, taxiX + 6, y - StripWidthM / 2, 0, draft.Colour(TarmacColour));
                skin.Cover(b, ColonyLook.Concrete, taxiX, (halfW + y - StripWidthM / 2) / 2, 6, (y - StripWidthM / 2 - halfW) / 2);
            }
            else if (landing.Source != ColonyPadSource.SiteCentre && style == SpaceportStyle.CatchTower)
            {
                AddTower(b, skin, landing, landing.EastM <= CellMiddleOf(view) ? -1 : 1, draft.Colour(SteelColour));
                draft.TopM = Math.Max(draft.TopM, landing.UpM + TowerHeightM);
            }
            var mesh = b.ToMesh();
            return new ColonyGroundPatch(mesh, draft.Palette.ToArray(), halfL, halfW, draft.TopM, landing, simple, Revision(view))
            {
                Layout = view, Strip = strip, Skin = skin.Build(mesh), GroundKey = ground?.Key ?? "",
            };
        }

        /// <summary>A patch being built: its mesh, how each of its solids is dressed, its colours and its highest point.</summary>
        sealed class Draft
        {
            public readonly ModelMeshBuilder Mesh = new();
            public readonly ColonyPatchSkin Skin = new();
            public readonly List<(byte r, byte g, byte b)> Palette = new() { (255, 255, 255), (255, 255, 255), (255, 255, 255), PitColour, PadColour };
            readonly Dictionary<(byte, byte, byte), byte> _index = new();
            public double TopM;

            public byte Colour((byte r, byte g, byte b) c)
            {
                if (_index.TryGetValue(c, out var at))
                    return at;
                if (Palette.Count >= 255)
                    return ColonyGroundPatch.FirstFacilityPart;
                at = (byte)Palette.Count;
                Palette.Add(c);
                _index[c] = at;
                return at;
            }
        }

        /// <summary>
        /// One copy (<paramref name="copy"/>) of a facility, its middle at (<paramref name="cx"/>, <paramref name="cy"/>), its length along
        /// <paramref name="headingRad"/> (counter-clockwise from east), standing on <paramref name="floor"/>: each solid of its 3D model
        /// (<see cref="ColonyLotView.Solids"/>, the same the designer, the 3D layout and a siege have), in the colour and texture of the zone it
        /// stands for. One with no model (nothing to build it of yet) is a box of its footprint and height, as in the designer.
        /// </summary>
        static void AddFacility(Draft draft, ColonyLotView lot, int copy, double cx, double cy, double headingRad, double floor)
        {
            var (b, skin) = (draft.Mesh, draft.Skin);
            double cos = Math.Cos(headingRad), sin = Math.Sin(headingRad);
            // From the design and not the lot's place, so a facility keeps its look as the colony grows round it.
            uint seed = ColonyPatchSkin.Seed(SeedOf(lot.DesignId), copy);
            var kind = ColonyLayoutMath.KindColour(lot.Kind);
            if (lot.Solids.Count == 0)
            {
                double z1 = floor + Math.Max(MinPieceHeightM, lot.HeightM);
                AddPrism(b, cx, cy, lot.CellLengthM / 2, lot.CellWidthM / 2, headingRad, floor, z1, 4, 1, 1, draft.Colour(Tinted(kind.X, kind.Y, kind.Z)));
                skin.Cover(b, ColonyLook.Hall, cx, cy, lot.CellLengthM / 2, lot.CellWidthM / 2, floor, z1, seed: seed, bare: true, headingRad: headingRad);
                draft.TopM = Math.Max(draft.TopM, z1);
                return;
            }
            int pad = lot.Kind == "spaceport" ? PadSolid(lot) : -1;
            for (int n = 0; n < lot.Solids.Count; n++)
            {
                var solid = lot.Solids[n];
                double rx = (solid.MaxX - solid.MinX) / 2, ry = (solid.MaxY - solid.MinY) / 2;
                if (!(rx > 0) || !(ry > 0) || n != pad && IsInsideAnother(lot.Solids, n))
                    continue;
                var zone = lot.Zones[solid.Zone];
                double ox = (solid.MinX + solid.MaxX) / 2, oy = (solid.MinY + solid.MaxY) / 2;
                double x = cx + ox * cos - oy * sin, y = cy + ox * sin + oy * cos;
                bool round = solid.Form is "Cylinder" or "Dome" or "Ellipsoid" or "Cone" or "Tower" || solid.Form is "Pit" or "Shaft" && zone.Op is "disc" or "bell";
                if (solid.MaxZ <= 0)
                {
                    // Wholly underground: the mouth of a pit or a shaft on the ground; a buried piece is not seen.
                    if (solid.Form is not ("Pit" or "Shaft"))
                        continue;
                    AddPrism(b, x, y, rx, ry, headingRad, floor + 0.02, floor + 0.02, 4, 1, 1, ColonyGroundPatch.PitPart);
                    skin.Cover(b, round ? ColonyLook.Pit : ColonyLook.Plain, x, y, rx, ry, headingRad: headingRad);
                    // The benches of an open pit, one inside another and darker the deeper.
                    for (int bench = 0; bench < 4 && solid.Form == "Pit" && !round; bench++)
                    {
                        double wide = 0.97 - 0.18 * bench, z = floor + 0.022 + 0.002 * bench;
                        float light = 0.42f - 0.07f * bench;
                        AddPrism(b, x, y, rx * wide, ry * wide, headingRad, z, z, 4, 1, 1, draft.Colour(ToBytes(light, 0.88f * light, 0.76f * light)));
                        skin.Cover(b, ColonyLook.Earth, x, y, rx * wide, ry * wide, z, z, seed: ColonyPatchSkin.Seed(seed, 50 + bench), headingRad: headingRad);
                    }
                    continue;
                }
                double z0 = floor + Math.Max(0, solid.MinZ), z1 = floor + Math.Max(solid.MaxZ, Math.Max(0, solid.MinZ) + MinPieceHeightM);
                var look = lot.Kind == "spaceport" && round && zone.Id.Contains("pad", StringComparison.Ordinal) ? ColonyLook.Pad : ColonyPatchSkin.LookOf(zone, solid.Form);
                var c = ColonyLayoutMath.ZoneColour(zone, solid.Zone, kind);
                byte part = n == pad || look == ColonyLook.Pad ? ColonyGroundPatch.PadPart : draft.Colour(look switch
                {
                    // Earth, with a hint of it.
                    ColonyLook.Heap or ColonyLook.Earth => ToBytes(0.3f * c.X + 0.28f, 0.3f * c.Y + 0.24f, 0.3f * c.Z + 0.2f),
                    // A crop's green, with a hint of the plan's bright one.
                    ColonyLook.Field => ToBytes(0.2f * c.X + 0.27f, 0.2f * c.Y + 0.33f, 0.2f * c.Z + 0.17f),
                    _ => Tinted(c.X, c.Y, c.Z),
                });
                uint own = ColonyPatchSkin.Seed(seed, solid.Zone);
                switch (solid.Form)
                {
                    case "Dome":
                        AddDome(b, x, y, rx, ry, headingRad, z0, z1, part);
                        skin.Cover(b, look, x, y, rx, ry, z0, z1, DomeSides, 1, own, headingRad: headingRad);
                        break;
                    case "Ellipsoid":
                    {
                        // The lower half narrowing to the ground, the upper a dome.
                        double mid = (z0 + z1) / 2;
                        AddPrism(b, x, y, rx, ry, headingRad, z0, mid, DomeSides, 0.55, 1, part, roof: false);
                        skin.Cover(b, ColonyLook.Tank, x, y, rx, ry, z0, mid, DomeSides, 1, own, headingRad: headingRad);
                        AddDome(b, x, y, rx, ry, headingRad, mid, z1, part);
                        skin.Cover(b, ColonyLook.Shell, x, y, rx, ry, mid, z1, DomeSides, 1, own, headingRad: headingRad);
                        break;
                    }
                    case "Tower":
                    {
                        // Waisted three quarters of the way up.
                        double waist = z0 + 0.75 * (z1 - z0);
                        AddPrism(b, x, y, rx, ry, headingRad, z0, waist, DiscSides, 1, 0.66, part, roof: false);
                        AddPrism(b, x, y, rx, ry, headingRad, waist, z1, DiscSides, 0.66, 0.74, part);
                        skin.Cover(b, look, x, y, rx, ry, z0, z1, DiscSides, 0.74, own, headingRad: headingRad);
                        break;
                    }
                    case "Fence":
                    {
                        // Its four walls, a thickness to be seen.
                        double wall = Math.Min(Math.Max(solid.WallM, 0.4), Math.Min(rx, ry)) / 2;
                        foreach (var (u, v, hu, hv) in new[] { (0.0, ry - wall, rx, wall), (0.0, wall - ry, rx, wall), (rx - wall, 0.0, wall, ry - 2 * wall), (wall - rx, 0.0, wall, ry - 2 * wall) })
                        {
                            double wx = x + u * cos - v * sin, wy = y + u * sin + v * cos;
                            AddPrism(b, wx, wy, hu, hv, headingRad, z0, z1, 4, 1, 1, part);
                            skin.Cover(b, ColonyLook.Concrete, wx, wy, hu, hv, z0, z1, seed: own, headingRad: headingRad);
                        }
                        break;
                    }
                    default:
                    {
                        double taper = solid.Form == "Cone" ? 0.12 : 1;
                        int sides = round ? DiscSides : 4;
                        AddPrism(b, x, y, rx, ry, headingRad, z0, z1, sides, 1, taper, part);
                        skin.Cover(b, look, x, y, rx, ry, z0, z1, sides, taper, own, headingRad: headingRad);
                        break;
                    }
                }
                draft.TopM = Math.Max(draft.TopM, z1);
            }
        }

        // Whether a solid stands wholly inside another one (the fuel in its tank, goods in their shed): it cannot be seen, and faces that
        // close would sort wrongly through the other's roof.
        static bool IsInsideAnother(IReadOnlyList<ColonySolidView> solids, int solid)
        {
            var z = solids[solid];
            double x = (z.MinX + z.MaxX) / 2, y = (z.MinY + z.MaxY) / 2;
            // A round one's corners are cut off.
            double reach = z.Form is "Box" or "Frame" or "Fence" ? 1 : Math.Sqrt(0.5);
            for (int o = 0; o < solids.Count; o++)
            {
                var other = solids[o];
                if (o == solid || other.Form is not ("Box" or "Cylinder")
                    || !(other.MaxZ > 0) || z.MaxZ > other.MaxZ || z.MaxZ == other.MaxZ && o > solid || Math.Max(0, z.MinZ) < other.MinZ
                    || z.MinX < other.MinX || z.MaxX > other.MaxX || z.MinY < other.MinY || z.MaxY > other.MaxY)
                    continue;
                if (other.Form == "Box")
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

        // A runway about (cx, cy) along headingRad at up, laid in bays that nowhere overlap: tarmac, white lines at its sides, dashes down the
        // middle and bars at either end.
        static void AddStrip(Draft draft, double cx, double cy, double headingRad, double length, double width, double up)
        {
            byte tarmac = draft.Colour(TarmacColour), paint = draft.Colour(PaintColour);
            double cos = Math.Cos(headingRad), sin = Math.Sin(headingRad), half = width / 2;
            const double line = 1;
            void Lay(double x0, double y0, double x1, double y1, bool painted)
            {
                double u = (x0 + x1) / 2, v = (y0 + y1) / 2, x = cx + u * cos - v * sin, y = cy + u * sin + v * cos;
                AddPrism(draft.Mesh, x, y, (x1 - x0) / 2, (y1 - y0) / 2, headingRad, up, up, 4, 1, 1, painted ? paint : tarmac);
                draft.Skin.Cover(draft.Mesh, painted ? ColonyLook.Plain : ColonyLook.Concrete, x, y, (x1 - x0) / 2, (y1 - y0) / 2, headingRad: headingRad);
            }
            int bays = Math.Max(3, (int)Math.Round(length / StripBayM));
            for (int bay = 0; bay < bays; bay++)
            {
                double x = length * bay / bays - length / 2, end = length * (bay + 1) / bays - length / 2;
                Lay(x, -half, end, -half + line, true);
                Lay(x, half - line, end, half, true);
                bool first = bay == 0, last = bay == bays - 1;
                if (first || last)
                {
                    // Bars along the runway over most of its last bay.
                    double bars0 = first ? x + 4 : x, bars1 = first ? end : end - 4;
                    Lay(first ? x : bars1, -half + line, first ? bars0 : end, half - line, false);
                    const int bars = 13;
                    for (int k = 0; k < bars; k++)
                        Lay(bars0, -half + line + k * (width - 2 * line) / bars, bars1, -half + line + (k + 1) * (width - 2 * line) / bars, k % 2 == 1);
                }
                else if (bay % 2 == 0)
                {
                    Lay(x, -half + line, end, -line / 2, false);
                    Lay(x, -line / 2, end, line / 2, true);
                    Lay(x, line / 2, end, half - line, false);
                }
                else
                    Lay(x, -half + line, end, half - line, false);
            }
        }

        // The tower beside the pad, on its west (side -1) or east: a lattice mast with a crane head, and two arms reaching past the pad's
        // middle on either side of it.
        static void AddTower(ModelMeshBuilder b, ColonyPatchSkin skin, ColonyPadAnchor pad, int side, byte steel)
        {
            double mast = pad.EastM + side * TowerOffM, y = pad.NorthM, z = pad.UpM;
            const double half = 2.5;
            void Add(ColonyLook look, double x, double yMid, double rx, double ry, double z0, double z1)
            {
                AddPrism(b, x, yMid, rx, ry, 0, z0, z1, 4, 1, 1, steel);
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
                if (PadSolid(lot) is >= 0 and var pad)
                {
                    var solid = lot.Solids[pad];
                    return new ColonyPadAnchor(cell.CentreX + (solid.MinX + solid.MaxX) / 2, cell.CentreY + (solid.MinY + solid.MaxY) / 2,
                        ApronHeightM + Math.Max(solid.MaxZ, Math.Max(0, solid.MinZ) + MinPieceHeightM), ColonyPadSource.SpaceportPad);
                }
                return new ColonyPadAnchor(cell.CentreX, cell.CentreY, ApronHeightM + RoofOf(lot), ColonyPadSource.SpaceportCell);
            }
            return ColonyPadAnchor.SiteCentre;
        }

        /// <summary>
        /// What the patch depends on: the layout's size and, per lot, its design, kind, counts, cell places and its model. Equal revisions give equal patches, so the map rebuilds only when this changes
        /// (<see cref="ColonyGroundPatchCache"/>).
        /// </summary>
        public static string Revision(ColonyLayoutView view)
        {
            var text = new StringBuilder();
            text.Append(F(view.LengthM)).Append('x').Append(F(view.WidthM));
            if (view.Saved != null)
                text.Append("|saved:").Append(view.Saved.Revision);
            foreach (var lot in view.Lots)
            {
                text.Append('|').Append(lot.DesignId).Append(':').Append(lot.Kind).Append(':').Append(lot.Count).Append(':')
                    .Append(F(lot.MinX)).Append(',').Append(F(lot.MinY)).Append(',').Append(F(lot.CellLengthM)).Append(',')
                    .Append(F(lot.CellWidthM)).Append(',').Append(F(lot.HeightM)).Append(':').Append(lot.Cells.Count).Append(':')
                    .Append(lot.Zones.Count).Append('/').Append(lot.Solids.Count);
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
                foreach (var solid in lot.Solids)
                    perCell += solid.Form switch { "Dome" or "Ellipsoid" => DomeTriangles, "Cylinder" or "Cone" or "Tower" => 3 * DiscSides - 2, _ => 10 };
                total += (long)perCell * lot.Cells.Count + 2;
            }
            return (int)Math.Min(total, int.MaxValue);
        }

        /// <summary>The first solid of a Spaceport lot whose zone has "pad" in its id, or -1.</summary>
        static int PadSolid(ColonyLotView lot)
        {
            for (int n = 0; n < lot.Solids.Count; n++)
                if (lot.Zones[lot.Solids[n].Zone].Id.Contains("pad", StringComparison.Ordinal))
                    return n;
            return -1;
        }

        /// <summary>How high a facility stands: its model's top, or its height with no model.</summary>
        static double RoofOf(ColonyLotView lot) => lot.Solids.Count > 0 ? Math.Max(0, lot.Solids.Max(s => s.MaxZ)) : lot.HeightM;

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
            => AddPrism(b, (x0 + x1) / 2, (y0 + y1) / 2, (x1 - x0) / 2, (y1 - y0) / 2, 0, z0, z1, 4, 1, 1, part);

        /// <summary>
        /// An upright prism round (<paramref name="cx"/>, <paramref name="cy"/>), its length along <paramref name="headingRad"/>, from
        /// <paramref name="z0"/> to <paramref name="z1"/>: a box (<paramref name="sides"/> 4, its corners at ±<paramref name="rx"/>,
        /// ±<paramref name="ry"/>), else an elliptic cylinder of that many sides, <paramref name="foot"/> and <paramref name="taper"/> of that
        /// size at its foot and top. Walls and <paramref name="roof"/>, no floor (it stands on the ground); as high as its foot, the roof alone.
        /// </summary>
        static void AddPrism(ModelMeshBuilder b, double cx, double cy, double rx, double ry, double headingRad, double z0, double z1, int sides, double foot, double taper,
            byte part, bool roof = true)
        {
            double cos = Math.Cos(headingRad), sin = Math.Sin(headingRad);
            var low = new int[sides];
            var high = new int[sides];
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
                double x = ux * rx * cos - uy * ry * sin, y = ux * rx * sin + uy * ry * cos;
                if (z1 > z0)
                    low[k] = b.Point(cx + x * foot, cy + y * foot, z0);
                high[k] = b.Point(cx + x * taper, cy + y * taper, z1);
            }
            double mz = (z0 + z1) / 2;
            for (int k = 0; k < sides && z1 > z0; k++)
            {
                int n = (k + 1) % sides;
                b.Tri(low[k], low[n], high[n], part, cx, cy, mz);
                b.Tri(low[k], high[n], high[k], part, cx, cy, mz);
            }
            for (int k = 1; roof && k + 1 < sides; k++)
                b.Tri(high[0], high[k], high[k + 1], part, cx, cy, z0 - 1);
        }

        // How far up a dome each of its rings is, and how wide there.
        internal static readonly (double Up, double Wide)[] DomeRings = { (0, 1), (0.35, 0.96), (0.7, 0.74), (0.92, 0.4) };

        /// <summary>Triangles of a dome (<see cref="AddDome"/>).</summary>
        const int DomeTriangles = 7 * DomeSides;
        internal const int DomeSides = 14;

        /// <summary>A dome on the plan <see cref="AddPrism"/> gives a round solid, up to <paramref name="z1"/> at its middle.</summary>
        static void AddDome(ModelMeshBuilder b, double cx, double cy, double rx, double ry, double headingRad, double z0, double z1, byte part)
        {
            double cos = Math.Cos(headingRad), sin = Math.Sin(headingRad);
            var below = new int[DomeSides];
            for (int ring = 0; ring < DomeRings.Length; ring++)
            {
                var (up, wide) = DomeRings[ring];
                var above = new int[DomeSides];
                for (int k = 0; k < DomeSides; k++)
                {
                    double a = 2 * Math.PI * k / DomeSides, u = Math.Cos(a) * rx * wide, v = Math.Sin(a) * ry * wide;
                    above[k] = b.Point(cx + u * cos - v * sin, cy + u * sin + v * cos, z0 + up * (z1 - z0));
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
    /// The same layout view object (the projector keeps one per layout) skips even the revision. <see cref="Prewarm"/> builds one in the
    /// background before it is asked for. UI thread only.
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
        readonly Dictionary<int, (ColonyLayoutView View, SpaceportStyle? Style, ColonyGroundView? Ground, Task<ColonyGroundPatch> Building)> _prewarmed = new();
        static bool s_drawingWarmedUp;

        /// <summary>Patches built so far (for tests).</summary>
        public int Builds { get; private set; }

        /// <summary>The patch of colony <paramref name="colonyId"/> for <paramref name="view"/>, built when the layout, its Spaceport's look
        /// (<paramref name="style"/>) or the ground of its site (<paramref name="ground"/>, by its <see cref="ColonyGroundView.Key"/>) has changed.</summary>
        public ColonyGroundPatch Get(int colonyId, ColonyLayoutView view, SpaceportStyle? style = null, ColonyGroundView? ground = null)
        {
            if (_entries.TryGetValue(colonyId, out var entry) && entry.Style == style && entry.Patch.GroundKey == (ground?.Key ?? ""))
            {
                if (ReferenceEquals(entry.View, view))
                    return entry.Patch;
                if (entry.Patch.Revision == ColonyGroundPatchBuilder.Revision(view))
                {
                    entry.View = view;
                    return entry.Patch;
                }
            }
            var patch = _prewarmed.Remove(colonyId, out var ahead) && ReferenceEquals(ahead.View, view) && ahead.Style == style && ReferenceEquals(ahead.Ground, ground)
                ? ahead.Building.GetAwaiter().GetResult() : ColonyGroundPatchBuilder.Build(view, style, ground);
            Builds++;
            _entries[colonyId] = new Entry { View = view, Patch = patch, Style = style };
            return patch;
        }

        /// <summary>Starts building the patch of colony <paramref name="colonyId"/> in the background when it has none yet, so that it is there when the
        /// colony is first zoomed to; <see cref="Get"/> asked sooner waits for the rest of it.</summary>
        public void Prewarm(int colonyId, ColonyLayoutView view, SpaceportStyle? style = null, ColonyGroundView? ground = null)
        {
            if (_entries.ContainsKey(colonyId) || _prewarmed.TryGetValue(colonyId, out var ahead) && ReferenceEquals(ahead.View, view) && ahead.Style == style
                && ReferenceEquals(ahead.Ground, ground))
                return;
            // On a thread of its own: just after a load the pool is busy with the textures.
            var building = Task.Factory.StartNew(() => ColonyGroundPatchBuilder.Build(view, style, ground), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            _prewarmed[colonyId] = (view, style, ground, building);
            if (s_drawingWarmedUp)
                return;
            s_drawingWarmedUp = true;
            building.ContinueWith(b => ColonyPatchRenderer.WarmUp(b.Result), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.LongRunning, TaskScheduler.Default);
        }

        /// <summary>
        /// The pad of colony <paramref name="colonyId"/> (<see cref="ColonyPadAnchor"/>), for Phase 2's shuttles: from its patch when
        /// its layout was sent to us (<paramref name="view"/>), else the site (<see cref="ColonyPadAnchor.SiteCentre"/>).
        /// </summary>
        public ColonyPadAnchor PadOf(int colonyId, ColonyLayoutView? view, SpaceportStyle? style = null, ColonyGroundView? ground = null)
            => view != null ? Get(colonyId, view, style, ground).Pad : ColonyPadAnchor.SiteCentre;

        /// <summary>Forgets every patch (a new game).</summary>
        public void Clear()
        {
            _entries.Clear();
            _prewarmed.Clear();
        }
    }
}
