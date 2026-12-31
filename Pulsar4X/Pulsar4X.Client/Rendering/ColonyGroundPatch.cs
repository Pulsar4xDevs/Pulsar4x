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

        /// <summary>On the ground of a site (<see cref="GroundGrid"/>): it reaches at least this far from the site either way, metres, and for a
        /// large colony this many times its patch's longer half side.</summary>
        public const double MinGroundHalfM = 1500, GroundShare = 1.6;

        /// <summary>Most points of the ground's grid from the site to its edge: past that they are further apart than the cells of the ground.</summary>
        public const int MaxGroundSteps = 40;

        /// <summary>From this share of the way out to its edge the ground's rise and fall, and its colour, fade into the planet's sphere.</summary>
        public const double FadeFromShare = 0.6;

        /// <summary>How much a facility's pad is wider than it either side, and how far its walls reach under the ground, metres.</summary>
        public const double PadMarginM = 1, PadSinkM = 0.3;

        /// <summary>Half the width of a road and of a bridge, and how high over the ground and the water they are laid, metres.</summary>
        public const double RoadHalfM = 3.5, BridgeHalfM = 4.5, RoadLiftM = 0.3, DeckLiftM = 1.5;

        // Colours of the ground's triangles kept: the rest take the nearest of these.
        const int MaxGroundColours = 150;

        // As the battle map paints them (GroundMapPaint).
        static readonly (byte r, byte g, byte b) RoadColour = (189, 163, 120), DeckColour = (212, 207, 196);
        // The colony's own streets, paved.
        static readonly (byte r, byte g, byte b) StreetColour = (132, 130, 124);

        /// <summary>The launch and catch tower's height over the pad, how far its mast stands from the pad's middle, and how far either side
        /// of that middle its arms lie, metres. The arms' tops are where a caught ferry's flaps and a caught booster's fins rest
        /// (<see cref="SpaceportFerryFlight.CatchLengths"/>, <see cref="SpaceportFerryFlight.BoosterCatchLengths"/>).</summary>
        public const double TowerHeightM = 3 * SpaceportShuttle.LengthM, TowerOffM = 9, ArmsApartM = 1.6, ArmsHeightM = 2.15 * SpaceportShuttle.LengthM;

        /// <summary>
        /// The patch of <paramref name="view"/>, with what its Spaceport's look adds: a runway north of it
        /// (<see cref="SpaceportStyle.Runway"/>) or a launch and catch tower over its pad (<see cref="SpaceportStyle.CatchTower"/>).
        /// Neither with no style given, or no Spaceport.
        /// <para>With the <paramref name="ground"/> of its site, the patch stands on that: a square of it round the site, as a battle fought
        /// there has it (hills, water, the kinds of ground, woods and rocks, roads and bridges), its rise and fall fading down to the planet's
        /// sphere at its edge (<see cref="GroundGrid"/>). Each facility stands on a pad levelled into it, the runway on one of its own. Without,
        /// the ground is flat with a frame round it.</para>
        /// </summary>
        public static ColonyGroundPatch Build(ColonyLayoutView view, SpaceportStyle? style = null, ColonyGroundView? ground = null)
        {
            // On the ground of a site, a colony with a saved layout is drawn from it as it stands: its turned plots where the simulation put
            // them (no SiteFit moves), its curved roads and bridges (no streets of the patch's own), and each complex's one runway (an
            // airfield inside a spaceport complex has none of its own).
            if (ground != null && view.Saved is { Plots.Count: > 0 } saved)
                return BuildSaved(view, saved, ground);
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
            var landing = PadOf(view);
            bool runway = landing.Source != ColonyPadSource.SiteCentre && style == SpaceportStyle.Runway;
            double taxiX = Math.Clamp(landing.EastM, 8 - halfL, halfL - 8), stripY = halfW + StripOffM, stripX = 0;
            var b = new ModelMeshBuilder();
            var laid = view;

            // On the ground of a site: each facility, and the runway, put where the ground lets it stand (SiteFit), then their pads levelled
            // into it, then the ground and its ways laid.
            var paint = ground != null ? new GroundMapPaint(ground.Map) : null;
            var grid = ground != null ? new GroundGrid(ground, paint!, Math.Max(MinGroundHalfM, GroundShare * Math.Max(halfL, runway ? stripY + StripWidthM : halfW))) : null;
            var fit = grid != null ? new SiteFit(grid, paint!, ground!) : null;
            if (fit != null)
            {
                view = fit.Cells(view);
                landing = PadOf(view);
                taxiX = Math.Clamp(landing.EastM, 8 - halfL, halfL - 8);
                if (runway)
                    // From as far out from its lots as the flat patch has it from its edge.
                    (stripX, stripY, taxiX) = fit.Runway(halfW - margin + StripOffM, halfW - margin, taxiX);            }
            var ways = new List<ColonyWay>();
            // What each triangle stands on (BaseM).
            var bases = new List<float>();
            void Base(double up)
            {
                while (bases.Count < b.TriangleCount)
                    bases.Add((float)up);
            }
            var cellUp = new double[view.Lots.Count][];
            var cellFloor = new double[view.Lots.Count][];
            double stripUp = 0, stripFloor = 0;
            int groundTriangles = 0, wayTriangles = 0;
            var share = new List<byte>();
            if (grid != null)
            {
                GroundPad CellPad(ColonyLotView lot, int c, double up)
                    => GroundPad.About(lot.Cells[c].CentreX, lot.Cells[c].CentreY, lot.CellLengthM / 2 + PadMarginM, lot.CellWidthM / 2 + PadMarginM, up);
                var pads = new List<GroundPad>();
                for (int l = 0; l < view.Lots.Count; l++)
                {
                    var lot = view.Lots[l];
                    cellUp[l] = lot.Cells.Select(c => grid.At(c.CentreX, c.CentreY)).ToArray();
                    for (int c = 0; c < lot.Cells.Count; c++)
                        pads.Add(CellPad(lot, c, cellUp[l][c]));
                }
                if (runway)
                {
                    // Level along its length, at the height the ground has under it on the whole.
                    int steps = (int)(StripLengthM / grid.StepM) + 1;
                    stripUp = Enumerable.Range(0, steps + 1).Average(i => grid.At(stripX - StripLengthM / 2 + i * StripLengthM / steps, stripY));
                    pads.Add(GroundPad.About(stripX, stripY, StripLengthM / 2, StripWidthM / 2, stripUp));
                    var taxi = fit!.Taxi!.Value;
                    pads.Add(new GroundPad(taxi.MinX, taxi.MinY, taxi.MaxX, taxi.MaxY, stripUp));
                }
                grid.Level(pads);
                for (int l = 0; l < view.Lots.Count; l++)
                {
                    var lot = view.Lots[l];
                    cellFloor[l] = Enumerable.Range(0, lot.Cells.Count).Select(c => grid.Lowest(CellPad(lot, c, 0))).ToArray();
                }
                if (runway)
                    stripFloor = grid.Lowest(GroundPad.About(stripX, stripY, StripLengthM / 2, StripWidthM / 2, 0));

                var colours = new List<(byte r, byte g, byte b)>();
                byte GroundColour(System.Numerics.Vector3 c)
                {
                    var q = ToBytes(MathF.Round(c.X * 42) / 42, MathF.Round(c.Y * 42) / 42, MathF.Round(c.Z * 42) / 42);
                    if (paletteIndex.TryGetValue(q, out var at))
                        return at;
                    if (colours.Count < MaxGroundColours)
                    {
                        colours.Add(q);
                        return Colour(q);
                    }
                    return paletteIndex[colours.MinBy(k => (k.r - q.r) * (k.r - q.r) + (k.g - q.g) * (k.g - q.g) + (k.b - q.b) * (k.b - q.b))];
                }
                grid.AddGround(b, skin, GroundColour, share);
                groundTriangles = b.TriangleCount;
                ways = fit!.Ways(laid, halfL, halfW);
                double streetHalf = StreetHalf(laid);
                byte road = Colour(RoadColour), deck = Colour(DeckColour), street = Colour(StreetColour);
                grid.AddWays(b, ways, kind => kind switch
                {
                    ColonyWayKind.Bridge => (BridgeHalfM, DeckLiftM, deck),
                    ColonyWayKind.Street => (streetHalf, RoadLiftM, street),
                    _ => (RoadHalfM, RoadLiftM, road),
                }, share);
                skin.Cover(b, ColonyLook.Plain, 0, 0, grid.HalfM, grid.HalfM, draped: true);
                wayTriangles = b.TriangleCount - groundTriangles;
                Base(0);
                int port = Enumerable.Range(0, view.Lots.Count).FirstOrDefault(l => view.Lots[l].Kind == "spaceport" && view.Lots[l].Cells.Count > 0, -1);
                landing = landing with { UpM = port < 0 ? grid.At(0, 0) : landing.UpM + cellUp[port][0] };
            }
            else
            {
                AddFlat(b, -halfL, -halfW, halfL, halfW, 0, ColonyGroundPatch.GroundPart);
                skin.Cover(b, ColonyLook.Ground, 0, 0, halfL, halfW);
                AddFrame(b, halfL, halfW);
                skin.Cover(b, ColonyLook.Plain);
            }

            bool simple = EstimateTriangles(view) > MaxDetailedTriangles;
            double top = grid != null ? grid.Up.Max() : BorderHeightM;
            for (int l = 0; l < view.Lots.Count; l++)
            {
                var lot = view.Lots[l];
                // From the design and not the lot's place, so a facility keeps its look as the colony grows round it.
                uint seed = SeedOf(lot.DesignId);
                // On the flat patch one apron under the lot; on the ground of a site each facility its own pad, walled down to the ground
                // where that falls away under it.
                double Up(int cell) => grid != null ? cellUp[l][cell] : 0;
                if (grid == null)
                {
                    AddFlat(b, lot.MinX, lot.MinY, lot.MinX + lot.LengthM, lot.MinY + lot.WidthM, ApronHeightM, ColonyGroundPatch.ApronPart);
                    skin.Cover(b, ColonyLook.Concrete, lot.MinX + lot.LengthM / 2, lot.MinY + lot.WidthM / 2, lot.LengthM / 2, lot.WidthM / 2, seed: seed);
                }
                else
                    for (int c = 0; c < lot.Cells.Count; c++)
                    {
                        var cell = lot.Cells[c];
                        double rx = lot.CellLengthM / 2 + PadMarginM, ry = lot.CellWidthM / 2 + PadMarginM, up = cellUp[l][c], floor = cellFloor[l][c];
                        if (floor < up - 0.02)
                            AddPrism(b, cell.CentreX, cell.CentreY, rx, ry, floor - PadSinkM, up + ApronHeightM, 4, 1, ColonyGroundPatch.ApronPart);
                        else
                            AddFlat(b, cell.CentreX - rx, cell.CentreY - ry, cell.CentreX + rx, cell.CentreY + ry, up + ApronHeightM, ColonyGroundPatch.ApronPart);
                        skin.Cover(b, ColonyLook.Concrete, cell.CentreX, cell.CentreY, rx, ry, Math.Min(floor - PadSinkM, up), up + ApronHeightM, seed: ColonyPatchSkin.Seed(seed, c));
                        Base(up);
                    }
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
                        double up = Up(c);
                        AddPrism(b, cell.CentreX, cell.CentreY, lot.CellLengthM / 2, lot.CellWidthM / 2, up + ApronHeightM, up + ApronHeightM + h, 4, 1, part);
                        skin.Cover(b, ColonyLook.Hall, cell.CentreX, cell.CentreY, lot.CellLengthM / 2, lot.CellWidthM / 2, up + ApronHeightM, up + ApronHeightM + h,
                            seed: ColonyPatchSkin.Seed(seed, c), bare: true);
                        Base(up);
                        top = Math.Max(top, up + ApronHeightM + h);
                    }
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
                        for (int n = 0; n < lot.Cells.Count; n++)
                        {
                            double px = lot.Cells[n].CentreX + ox, py = lot.Cells[n].CentreY + oy;
                            AddFlat(b, px - rx, py - ry, px + rx, py + ry, Up(n) + ApronHeightM + 0.02, ColonyGroundPatch.PitPart);
                            skin.Cover(b, zone.Op is "disc" or "bell" ? ColonyLook.Pit : ColonyLook.Plain, px, py, rx, ry);
                            Base(Up(n));
                        }
                        continue;
                    }
                    double z0 = ApronHeightM + Math.Max(0, lo), z1 = ApronHeightM + Math.Max(hi, Math.Max(0, lo) + MinPieceHeightM);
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
                        double cx = lot.Cells[n].CentreX + ox, cy = lot.Cells[n].CentreY + oy, up = Up(n);
                        if (dome)
                            AddDome(b, cx, cy, rx, ry, up + z0, up + z1, part);
                        else
                            AddPrism(b, cx, cy, rx, ry, up + z0, up + z1, sides, taper, part);
                        skin.Cover(b, look, cx, cy, rx, ry, up + z0, up + z1, sides, taper, ColonyPatchSkin.Seed(ColonyPatchSkin.Seed(seed, n), z));
                        Base(up);
                        top = Math.Max(top, up + z1);
                    }
                }
            }
            ColonyPadAnchor? strip = null;
            if (runway)
            {
                strip = new ColonyPadAnchor(stripX, stripY, stripUp, landing.Source);
                if (grid != null && stripFloor < stripUp - 0.02)
                {
                    // Its embankment where the ground falls away under it, just under the runway's top (drawn before it).
                    AddPrism(b, stripX, stripY, StripLengthM / 2, StripWidthM / 2, stripFloor - PadSinkM, stripUp - 0.01, 4, 1, Colour(TarmacColour));
                    skin.Cover(b, ColonyLook.Concrete, stripX, stripY, StripLengthM / 2, StripWidthM / 2, stripFloor - PadSinkM, stripUp - 0.01);
                }
                // Its taxiway from the patch's edge on its side (on the ground of a site, from its lots' edge, as levelled).
                double taxiFrom = grid != null ? halfW - margin : halfW;
                AddStrip(b, skin, stripX, stripY, taxiX, stripY > 0 ? taxiFrom : -taxiFrom, stripUp, Colour(TarmacColour), Colour(PaintColour));
                Base(stripUp);
            }
            else if (landing.Source != ColonyPadSource.SiteCentre && style == SpaceportStyle.CatchTower)
            {
                AddTower(b, skin, landing, landing.EastM <= CellMiddleOf(view) ? -1 : 1, Colour(SteelColour));
                Base(landing.UpM);
                top = Math.Max(top, landing.UpM + TowerHeightM);
            }
            var mesh = b.ToMesh();
            var groundNormals = Array.Empty<float>();
            if (groundTriangles > 0)
            {
                groundNormals = new float[mesh.Points.Length];
                for (int k = 0; k < groundTriangles; k++)
                    for (int v = 0; v < 3; v++)
                        for (int axis = 0; axis < 3; axis++)
                            groundNormals[3 * mesh.Triangles[3 * k + v] + axis] += mesh.Normals[3 * k + axis];
                for (int i = 0; i + 2 < groundNormals.Length; i += 3)
                {
                    float length = MathF.Sqrt(groundNormals[i] * groundNormals[i] + groundNormals[i + 1] * groundNormals[i + 1] + groundNormals[i + 2] * groundNormals[i + 2]);
                    if (length > 0)
                        for (int axis = 0; axis < 3; axis++)
                            groundNormals[i + axis] /= length;
                }
            }
            return new ColonyGroundPatch(mesh, palette.ToArray(), halfL, halfW, top, landing, simple, Revision(laid))
            {
                Ways = ways, Layout = view, Ground = ground, GroundNormals = groundNormals,
                Strip = strip, Skin = skin.Build(mesh), GroundHalfM = grid?.HalfM ?? 0, GroundTriangles = groundTriangles, WayTriangles = wayTriangles,
                PlanetShare = share.ToArray(), BaseM = grid != null ? bases.ToArray() : Array.Empty<float>(), GroundKey = ground?.Key ?? "",
            };
        }

        /// <summary>
        /// The patch of a colony with a saved layout, colony frame (origin at the site): every built or queued plot a pad levelled into the
        /// ground at its saved centre and heading with its facility a turned block on it, each complex's runway once (only when a spaceport
        /// or airfield of it is built, <see cref="ColonyLayoutMath.RunwayDrawn"/>), and the saved roads and bridges as the ways.
        /// </summary>
        static ColonyGroundPatch BuildSaved(ColonyLayoutView view, ColonySavedLayoutView saved, ColonyGroundView ground)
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

            var standing = saved.Plots.Where(p => p.Status is "Built" or "Queued" && p.Role != "runway").ToList();
            var runways = saved.Plots.Where(p => p.Role == "runway" &&ColonyLayoutMath.RunwayDrawn(saved, p)).ToList();
            double reach = 0;
            foreach (var p in standing.Concat(runways))
                reach = Math.Max(reach, Math.Max(Math.Abs(p.Centre.X), Math.Abs(p.Centre.Y)) + Math.Max(p.LengthM, p.WidthM) / 2);
            foreach (var road in saved.Roads.Where(r => r.Kind != "Regional"))
                foreach (var q in road.Points)
                    reach = Math.Max(reach, Math.Max(Math.Abs(q.X), Math.Abs(q.Y)));
            reach = Math.Max(reach, 150);
            double half = reach + Math.Max(MinMarginM, MarginShare * 2 * reach);

            var skin = new ColonyPatchSkin();
            var b = new ModelMeshBuilder();
            var paint = new GroundMapPaint(ground.Map);
            double groundHalf = Math.Max(MinGroundHalfM, GroundShare * half);
            double mapHalf = Math.Min(
                Math.Min(ground.SiteXM, ground.Map.Columns * ground.Map.CellM - ground.SiteXM),
                Math.Min(ground.SiteYM, ground.Map.Rows * ground.Map.CellM - ground.SiteYM));
            if (mapHalf > 0)
                groundHalf = Math.Max(half, Math.Min(groundHalf, mapHalf));
            var grid = new GroundGrid(ground, paint, groundHalf);
            // Each plot's pad, and each runway's, at the height of the ground at its middle, levelled over the box that holds it turned.
            GroundPad PadOf(ColonyPlotView p, double up, double margin)
            {
                double c = Math.Abs(Math.Cos(p.HeadingRad)), s = Math.Abs(Math.Sin(p.HeadingRad));
                double hx = (p.LengthM * c + p.WidthM * s) / 2 + margin, hy = (p.LengthM * s + p.WidthM * c) / 2 + margin;
                return GroundPad.About(p.Centre.X, p.Centre.Y, hx, hy, up);
            }
            var ups = standing.Concat(runways).ToDictionary(p => p.Id, p => grid.At(p.Centre.X, p.Centre.Y));
            grid.Level(standing.Select(p => PadOf(p, ups[p.Id], PadMarginM)).Concat(runways.Select(p => PadOf(p, ups[p.Id], 0))).ToList());

            var bases = new List<float>();
            void Base(double up)
            {
                while (bases.Count < b.TriangleCount)
                    bases.Add((float)up);
            }
            var colours = new List<(byte r, byte g, byte b)>();
            byte GroundColour(System.Numerics.Vector3 c)
            {
                var q = ToBytes(MathF.Round(c.X * 42) / 42, MathF.Round(c.Y * 42) / 42, MathF.Round(c.Z * 42) / 42);
                if (paletteIndex.TryGetValue(q, out var at))
                    return at;
                if (colours.Count < MaxGroundColours)
                {
                    colours.Add(q);
                    return Colour(q);
                }
                return paletteIndex[colours.MinBy(k => (k.r - q.r) * (k.r - q.r) + (k.g - q.g) * (k.g - q.g) + (k.b - q.b) * (k.b - q.b))];
            }
            var share = new List<byte>();
            grid.AddGround(b, skin, GroundColour, share);
            int groundTriangles = b.TriangleCount;

            // The saved roads as they run, taxiways and service ways as the narrower streets, and the bridge decks over the water.
            // Segments of regional roads beyond the patch's ground square are clipped to its edge.
            var ways = new List<ColonyWay>();
            double clip = grid.HalfM;
            void AddClippedWay(double ax, double ay, double bx, double by, ColonyWayKind kind)
            {
                double t0 = 0, t1 = 1, dx = bx - ax, dy = by - ay;
                static bool Clip(double p, double q, ref double t0, ref double t1)
                {
                    if (Math.Abs(p) < 1e-12) return q >= 0;
                    double r = q / p;
                    if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
                    else { if (r < t0) return false; if (r < t1) t1 = r; }
                    return true;
                }
                if (!Clip(-dx, ax + clip, ref t0, ref t1) || !Clip(dx, clip - ax, ref t0, ref t1)
                    || !Clip(-dy, ay + clip, ref t0, ref t1) || !Clip(dy, clip - ay, ref t0, ref t1))
                    return;
                ways.Add(new ColonyWay(
                    new System.Numerics.Vector2((float)(ax + t0 * dx), (float)(ay + t0 * dy)),
                    new System.Numerics.Vector2((float)(ax + t1 * dx), (float)(ay + t1 * dy)), kind));
            }
            foreach (var road in saved.Roads)
            {
                var kind = road.Kind is "Taxiway" or "Service" ? ColonyWayKind.Street : ColonyWayKind.Road;
                for (int i = 0; i + 1 < road.Points.Count; i++)
                    AddClippedWay(road.Points[i].X, road.Points[i].Y, road.Points[i + 1].X, road.Points[i + 1].Y, kind);
                foreach (var bridge in road.Bridges)
                    AddClippedWay(bridge.From.X, bridge.From.Y, bridge.To.X, bridge.To.Y, ColonyWayKind.Bridge);
            }
            byte roadPart = Colour(RoadColour), deck = Colour(DeckColour), street = Colour(StreetColour);
            grid.AddWays(b, ways, kind => kind switch
            {
                ColonyWayKind.Bridge => (BridgeHalfM, DeckLiftM, deck),
                ColonyWayKind.Street => (StreetHalf(view), RoadLiftM, street),
                _ => (RoadHalfM, RoadLiftM, roadPart),
            }, share);
            skin.Cover(b, ColonyLook.Plain, 0, 0, grid.HalfM, grid.HalfM, draped: true);
            int wayTriangles = b.TriangleCount - groundTriangles;
            Base(0);

            double top = grid.Up.Max();
            ColonyPadAnchor? strip = null;
            byte tarmac = Colour(TarmacColour);
            foreach (var r in runways)
            {
                double up = ups[r.Id];
                double rFoot = grid.Lowest(PadOf(r, 0, 0)) - PadSinkM;
                AddTurnedBox(b, r.Centre.X, r.Centre.Y, r.LengthM / 2, r.WidthM / 2, r.HeadingRad, rFoot, up, tarmac);
                skin.Cover(b, ColonyLook.Concrete, r.Centre.X, r.Centre.Y, r.LengthM / 2, r.WidthM / 2, rFoot, up, headingRad: r.HeadingRad);
                Base(up);
                strip ??= new ColonyPadAnchor(r.Centre.X, r.Centre.Y, up, ColonyPadSource.SpaceportPad);
            }
            ColonyPadAnchor landing = ColonyPadAnchor.SiteCentre with { UpM = grid.At(0, 0) };
            foreach (var p in standing)
            {
                double up = ups[p.Id];
                var lot = view.Lots.FirstOrDefault(l => l.DesignId == p.DesignId);
                var tint = ColonyLayoutMath.KindColour(lot?.Kind ?? p.Role);
                double height = Math.Max(MinPieceHeightM, lot?.HeightM ?? MinPieceHeightM);
                // The pad, walled down to the ground where that falls away under it.
                double pFoot = grid.Lowest(PadOf(p, 0, PadMarginM)) - PadSinkM, pTop = up + ApronHeightM;
                AddTurnedBox(b, p.Centre.X, p.Centre.Y, p.LengthM / 2 + PadMarginM, p.WidthM / 2 + PadMarginM, p.HeadingRad, pFoot, pTop, ColonyGroundPatch.ApronPart);
                skin.Cover(b, ColonyLook.Concrete, p.Centre.X, p.Centre.Y, p.LengthM / 2 + PadMarginM, p.WidthM / 2 + PadMarginM, pFoot, pTop, seed: SeedOf(p.DesignId ?? p.Id), headingRad: p.HeadingRad);
                Base(up);
                var at = p.FootprintCentre ?? p.Centre;
                double hl = (p.FootprintCentre != null ? p.FootprintLengthM : p.LengthM) / 2, hw = (p.FootprintCentre != null ? p.FootprintWidthM : p.WidthM) / 2;
                AddTurnedBox(b, at.X, at.Y, hl, hw, p.HeadingRad, pTop, pTop + height, Colour(Tinted(tint.X, tint.Y, tint.Z)));
                skin.Cover(b, ColonyLook.Hall, at.X, at.Y, hl, hw, pTop, pTop + height, seed: SeedOf(p.DesignId ?? p.Id), bare: true, headingRad: p.HeadingRad);
                Base(up);
                top = Math.Max(top, up + ApronHeightM + height);
                if (p.Role == "spaceport" && landing.Source == ColonyPadSource.SiteCentre)
                    landing = new ColonyPadAnchor(at.X, at.Y, up + ApronHeightM + height, ColonyPadSource.SpaceportCell);
            }
            if (saved.LaunchPads.Count > 0)
            {
                var pad = saved.LaunchPads[0].Position;
                landing = new ColonyPadAnchor(pad.X, pad.Y, grid.At(pad.X, pad.Y) + ApronHeightM, ColonyPadSource.SpaceportPad);
            }

            var mesh = b.ToMesh();
            var groundNormals = new float[mesh.Points.Length];
            for (int k = 0; k < groundTriangles; k++)
                for (int v = 0; v < 3; v++)
                    for (int axis = 0; axis < 3; axis++)
                        groundNormals[3 * mesh.Triangles[3 * k + v] + axis] += mesh.Normals[3 * k + axis];
            for (int i = 0; i + 2 < groundNormals.Length; i += 3)
            {
                float length = MathF.Sqrt(groundNormals[i] * groundNormals[i] + groundNormals[i + 1] * groundNormals[i + 1] + groundNormals[i + 2] * groundNormals[i + 2]);
                if (length > 0)
                    for (int axis = 0; axis < 3; axis++)
                        groundNormals[i + axis] /= length;
            }
            return new ColonyGroundPatch(mesh, palette.ToArray(), half, half, top, landing, false, Revision(view))
            {
                Ways = ways, Layout = view, Ground = ground, GroundNormals = groundNormals,
                Strip = strip, Skin = skin.Build(mesh), GroundHalfM = grid.HalfM, GroundTriangles = groundTriangles, WayTriangles = wayTriangles,
                PlanetShare = share.ToArray(), BaseM = bases.ToArray(), GroundKey = ground.Key,
            };
        }

        /// <summary>An upright box about (<paramref name="cx"/>, <paramref name="cy"/>), its length along <paramref name="headingRad"/> (counter-clockwise from east): walls and roof.</summary>
        static void AddTurnedBox(ModelMeshBuilder b, double cx, double cy, double hl, double hw, double headingRad, double z0, double z1, byte part)
        {
            double c = Math.Cos(headingRad), s = Math.Sin(headingRad);
            var foot = new int[4];
            var head = new int[4];
            for (int k = 0; k < 4; k++)
            {
                // Corners back-right, front-right, front-left, back-left: counter-clockwise from above, as AddPrism's.
                double u = k is 1 or 2 ? hl : -hl, v = k >= 2 ? hw : -hw;
                double x = cx + u * c - v * s, y = cy + u * s + v * c;
                foot[k] = b.Point(x, y, z0);
                head[k] = b.Point(x, y, z1);
            }
            double mz = (z0 + z1) / 2;
            for (int k = 0; k < 4; k++)
            {
                int n = (k + 1) % 4;
                b.Tri(foot[k], foot[n], head[n], part, cx, cy, mz);
                b.Tri(foot[k], head[n], head[k], part, cx, cy, mz);
            }
            b.Tri(head[0], head[1], head[2], part, cx, cy, z0);
            b.Tri(head[0], head[2], head[3], part, cx, cy, z0);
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

        // The runway along y, its middle stripX east, at up, laid in bays that nowhere overlap: tarmac, white lines at its sides, dashes down
        // the middle and bars at either end; and a taxiway to it at taxiX from taxiFrom, south of it or north.
        static void AddStrip(ModelMeshBuilder b, ColonyPatchSkin skin, double stripX, double y, double taxiX, double taxiFrom, double up, byte tarmac, byte paint)
        {
            const double half = StripWidthM / 2, line = 1;
            void Lay(double x0, double y0, double x1, double y1, bool painted)
            {
                x0 += stripX;
                x1 += stripX;
                AddFlat(b, x0, y + y0, x1, y + y1, up, painted ? paint : tarmac);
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
            if (taxiFrom < y)
                Lay(taxiX - stripX - 6, taxiFrom - y, taxiX - stripX + 6, -half, false);
            else
                Lay(taxiX - stripX - 6, half, taxiX - stripX + 6, taxiFrom - y, false);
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
            if (view.Saved != null)
                text.Append("|saved:").Append(view.Saved.Revision);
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

        /// <summary>How much of the ground of a site's rise and fall, and of its own colour, is left at a place of ground reaching
        /// <paramref name="halfM"/> from the site: 1 out to <see cref="FadeFromShare"/> of the way to its edge, smoothly down to 0 at it (and its
        /// corners), along a rounded square.</summary>
        public static double Fade(double x, double y, double halfM)
        {
            double t = Math.Sqrt(Math.Sqrt(Math.Pow(x / halfM, 4) + Math.Pow(y / halfM, 4)));
            return 1 - PlanetaryTraffic.Smooth((t - FadeFromShare) / (1 - FadeFromShare));
        }

        /// <summary>A rectangle levelled into the ground of a site at <paramref name="Up"/> (a facility's pad, the runway), metres in the site frame.</summary>
        readonly record struct GroundPad(double MinX, double MinY, double MaxX, double MaxY, double Up)
        {
            public static GroundPad About(double x, double y, double halfX, double halfY, double up) => new(x - halfX, y - halfY, x + halfX, y + halfY, up);
        }

        /// <summary>
        /// The ground of a site under a patch (<see cref="ColonyGroundView"/>): a square grid of points round the site, as far apart as the
        /// ground's cells (further for a very large colony, <see cref="MaxGroundSteps"/>), each as high over the site as the ground is there
        /// (between the middles of the cells round it), that height faded to nothing toward the edge (<see cref="Fade"/>), so the whole edge
        /// lies on the planet's sphere with no step. The site is a cell's middle, so at the cells' spacing the points are the cells' middles.
        /// Each square is cut into two triangles along its south west to north east diagonal; <see cref="At"/> is the height on them.
        /// </summary>
        sealed class GroundGrid
        {
            public readonly int Steps;
            public readonly double StepM, HalfM;
            /// <summary>By row from the south, west to east: metres up from the site.</summary>
            public readonly double[] Up;
            readonly ColonyGroundView _ground;
            readonly GroundMapPaint _paint;
            int Side => 2 * Steps + 1;

            public GroundGrid(ColonyGroundView ground, GroundMapPaint paint, double reachM)
            {
                (_ground, _paint) = (ground, paint);
                StepM = ground.Map.CellM;
                Steps = (int)Math.Ceiling(reachM / StepM);
                if (Steps > MaxGroundSteps)
                    (Steps, StepM) = (MaxGroundSteps, reachM / MaxGroundSteps);
                HalfM = Steps * StepM;
                Up = new double[Side * Side];
                double site = Raw(0, 0);
                for (int j = 0; j < Side; j++)
                    for (int i = 0; i < Side; i++)
                    {
                        double x = (i - Steps) * StepM, y = (j - Steps) * StepM;
                        Up[j * Side + i] = Fade(x, y) * (Raw(x, y) - site);
                    }
            }

            // The ground's own height at a place of the site frame (off its map, its edge's).
            double Raw(double x, double y) => _paint.Between(_ground.Map.HeightM, (float)(x + _ground.SiteXM), (float)(y + _ground.SiteYM));

            /// <summary>How much of the ground's rise and fall is left at a place: 1 out to <see cref="FadeFromShare"/> of the way to the edge,
            /// smoothly down to 0 at it (and its corners), along a rounded square.</summary>
            public double Fade(double x, double y) => ColonyGroundPatchBuilder.Fade(x, y, HalfM);

            /// <summary>The height of the ground's mesh at a place, metres up from the site.</summary>
            public double At(double x, double y)
            {
                double u = Math.Clamp(x / StepM + Steps, 0, 2 * Steps), v = Math.Clamp(y / StepM + Steps, 0, 2 * Steps);
                int i = Math.Min((int)u, 2 * Steps - 1), j = Math.Min((int)v, 2 * Steps - 1);
                u -= i;
                v -= j;
                double h00 = Up[j * Side + i], h10 = Up[j * Side + i + 1], h01 = Up[(j + 1) * Side + i], h11 = Up[(j + 1) * Side + i + 1];
                return u >= v ? h00 + u * (h10 - h00) + v * (h11 - h10) : h00 + v * (h01 - h00) + u * (h11 - h01);
            }

            // The first and last columns and rows of points no further than reach from a pad, east or north.
            (int I0, int I1, int J0, int J1) Near(GroundPad pad, double reach)
            {
                int From(double m) => Math.Clamp((int)Math.Ceiling(m / StepM + Steps - 1e-9), 0, 2 * Steps);
                int To(double m) => Math.Clamp((int)Math.Floor(m / StepM + Steps + 1e-9), 0, 2 * Steps);
                return (From(pad.MinX - reach), To(pad.MaxX + reach), From(pad.MinY - reach), To(pad.MaxY + reach));
            }

            /// <summary>
            /// Levels the pads into the ground: each point of a square that a pad touches goes to the pad's height, so the ground under it is
            /// flat at it, and the points of the next squares out part of the way back to the ground's own. Where pads at different heights
            /// share a point it takes the lowest, so the ground nowhere stands over a pad; <see cref="Lowest"/> tells how far down the walls of
            /// the higher one must then reach.
            /// </summary>
            public void Level(IReadOnlyList<GroundPad> pads)
            {
                var flat = new double[Up.Length];
                var near = new double[Up.Length];
                var nearUp = new double[Up.Length];
                Array.Fill(flat, double.PositiveInfinity);
                Array.Fill(near, double.PositiveInfinity);
                foreach (var pad in pads)
                {
                    var (i0, i1, j0, j1) = Near(pad, StepM);
                    var (o0, o1, p0, p1) = Near(pad, 2 * StepM);
                    for (int j = p0; j <= p1; j++)
                        for (int i = o0; i <= o1; i++)
                        {
                            int k = j * Side + i;
                            double x = (i - Steps) * StepM, y = (j - Steps) * StepM;
                            double off = Math.Max(Math.Max(pad.MinX - x, x - pad.MaxX), Math.Max(pad.MinY - y, y - pad.MaxY));
                            if (i >= i0 && i <= i1 && j >= j0 && j <= j1)
                                flat[k] = Math.Min(flat[k], pad.Up);
                            else if (off < near[k])
                                (near[k], nearUp[k]) = (off, pad.Up);
                        }
                }
                for (int k = 0; k < Up.Length; k++)
                    if (flat[k] < double.PositiveInfinity)
                        Up[k] = flat[k];
                    else if (near[k] < 2 * StepM)
                        Up[k] = nearUp[k] + (Up[k] - nearUp[k]) * PlanetaryTraffic.Smooth((near[k] - StepM) / StepM);
            }

            /// <summary>The lowest the ground's mesh is anywhere under a pad: no lower than its lowest point of a square the pad touches.</summary>
            public double Lowest(GroundPad pad)
            {
                var (i0, i1, j0, j1) = Near(pad, StepM);
                double lowest = double.PositiveInfinity;
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                        lowest = Math.Min(lowest, Up[j * Side + i]);
                return lowest;
            }

            /// <summary>
            /// The ground's triangles, each coloured as the battle map paints the ground at its middle (<see cref="GroundMapPaint"/>), land then
            /// water, and what share of the planet's colour each takes in <paramref name="share"/>.
            /// </summary>
            public void AddGround(ModelMeshBuilder b, ColonyPatchSkin skin, Func<System.Numerics.Vector3, byte> colour, List<byte> share)
            {
                var map = _ground.Map;
                int start = b.Point((-Steps) * StepM, (-Steps) * StepM, Up[0]);
                for (int k = 1; k < Up.Length; k++)
                    b.Point((k % Side - Steps) * StepM, (k / Side - Steps) * StepM, Up[k]);
                foreach (bool wet in new[] { false, true })
                {
                    for (int j = 0; j < 2 * Steps; j++)
                        for (int i = 0; i < 2 * Steps; i++)
                        {
                            int p00 = start + j * Side + i, p10 = p00 + 1, p01 = p00 + Side, p11 = p01 + 1;
                            Lay(p00, p10, p11, (i + 2 / 3.0 - Steps) * StepM, (j + 1 / 3.0 - Steps) * StepM);
                            Lay(p00, p11, p01, (i + 1 / 3.0 - Steps) * StepM, (j + 2 / 3.0 - Steps) * StepM);
                        }
                    skin.Cover(b, wet ? ColonyLook.Plain : ColonyLook.Ground, 0, 0, HalfM, HalfM, draped: true);

                    void Lay(int p, int q, int r, double x, double y)
                    {
                        float mx = (float)(x + _ground.SiteXM), my = (float)(y + _ground.SiteYM);
                        int cell = Math.Clamp((int)(my / map.CellM), 0, map.Rows - 1) * map.Columns + Math.Clamp((int)(mx / map.CellM), 0, map.Columns - 1);
                        if ((map.Ground[cell] is Pulsar4X.Api.Surfaces.SurfaceKind.Ocean or Pulsar4X.Api.Surfaces.SurfaceKind.Lava) != wet)
                            return;
                        int had = b.TriangleCount;
                        b.Tri(p, q, r, colour(_paint.At(mx, my, 0)), x, y, At(x, y) - 1000);
                        if (b.TriangleCount > had)
                            share.Add((byte)Math.Round(255 * (1 - Fade(x, y))));
                    }
                }
            }

            /// <summary>The ways on the ground (<see cref="SiteFit.Ways"/>), each a strip over the ground's mesh, a bridge's higher over the water;
            /// <paramref name="look"/> gives a kind's half width, height over the ground and colour.</summary>
            public void AddWays(ModelMeshBuilder b, List<ColonyWay> ways, Func<ColonyWayKind, (double Half, double Lift, byte Part)> look, List<byte> share)
            {
                foreach (var way in ways)
                {
                    var (half, lift, part) = look(way.Kind);
                    Lay(way.A, way.B, half, lift, part);
                }

                void Lay(System.Numerics.Vector2 from, System.Numerics.Vector2 to, double half, double lift, byte part)
                {
                    double ax = from.X, ay = from.Y, dx = to.X - from.X, dy = to.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy);
                    if (length < 0.01)
                        return;
                    double sx = -dy / length * half, sy = dx / length * half;
                    int pieces = (int)Math.Ceiling(length / (StepM / 2));
                    for (int k = 0; k < pieces; k++)
                    {
                        double x0 = ax + dx * k / pieces, y0 = ay + dy * k / pieces, x1 = ax + dx * (k + 1) / pieces, y1 = ay + dy * (k + 1) / pieces;
                        int Corner(double x, double y) => b.Point(x, y, At(x, y) + lift);
                        int l0 = Corner(x0 + sx, y0 + sy), r0 = Corner(x0 - sx, y0 - sy), l1 = Corner(x1 + sx, y1 + sy), r1 = Corner(x1 - sx, y1 - sy);
                        double mx = (x0 + x1) / 2, my = (y0 + y1) / 2;
                        byte planet = (byte)Math.Round(255 * (1 - Fade(mx, my)));
                        foreach (var (p, q, r) in new[] { (l0, r0, r1), (l0, r1, l1) })
                        {
                            int had = b.TriangleCount;
                            b.Tri(p, q, r, part, mx, my, At(mx, my) - 1000);
                            if (b.TriangleCount > had)
                                share.Add(planet);
                        }
                    }
                }
            }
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
