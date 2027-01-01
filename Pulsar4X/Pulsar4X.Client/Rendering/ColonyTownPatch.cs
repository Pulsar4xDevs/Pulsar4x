using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>What a stretch of way on a colony's ground is (<see cref="ColonyWay"/>).</summary>
    public enum ColonyWayKind : byte
    {
        /// <summary>A road of the country round the colony.</summary>
        Road,
        /// <summary>A bridge.</summary>
        Bridge,
        /// <summary>One of the colony's own streets, service ways and taxiways.</summary>
        Street,
    }

    /// <summary>A straight stretch of way on a colony's ground, from <paramref name="A"/> to <paramref name="B"/>, metres in the site frame.</summary>
    public readonly record struct ColonyWay(Vector2 A, Vector2 B, ColonyWayKind Kind);

    public static partial class ColonyGroundPatchBuilder
    {
        /// <summary>The ground of a site reaches at least this far from it either way, metres, and for a large colony this many times its longer half side.</summary>
        public const double MinGroundHalfM = 1500, GroundShare = 1.6;

        /// <summary>From this share of the way out to its edge the ground's rise and fall, and its colour, fade into the planet's sphere, and over the
        /// last this many metres to the edge of the site's map, past which nothing is known of it.</summary>
        public const double FadeFromShare = 0.6, MapEdgeM = 400;

        /// <summary>How high over the ground a road and over the water a bridge's deck are laid, metres.</summary>
        public const double RoadLiftM = 0.1, DeckLiftM = 1.5;

        /// <summary>The steepest a drive climbs from the street to its plot, and the steepest earth is banked, rise over run: steeper than that
        /// between two levels it is held by a wall.</summary>
        public const double DriveSlope = 0.08, BankSlope = 0.4;

        // How far the ground is level round a plot, a runway or a road, and how far its banks reach at most, metres.
        const double ShoulderM = 4;
        const double BankReachM = 60;

        // Colours of the ground's triangles kept: the rest take the nearest of these.
        const int MaxGroundColours = 150;

        static readonly (byte r, byte g, byte b) StreetColour = (98, 99, 102), DeckColour = (188, 186, 178), WallColour = (168, 164, 154);

        /// <summary>How much of the ground of a site's rise and fall, and of its own colour, is left at a place of ground reaching
        /// <paramref name="halfM"/> from the site: 1 out to <see cref="FadeFromShare"/> of the way to its edge, smoothly down to 0 at it (and its
        /// corners), along a rounded square; and down to 0 at the edge of the site's map.</summary>
        public static double Fade(ColonyGroundView ground, double x, double y, double halfM)
        {
            double u = x / halfM, v = y / halfM, t = Math.Sqrt(Math.Sqrt(u * u * u * u + v * v * v * v));
            double toEdge = Math.Min(Math.Min(ground.SiteXM + x, ground.Map.LengthM - ground.SiteXM - x), Math.Min(ground.SiteYM + y, ground.Map.WidthM - ground.SiteYM - y));
            return (1 - PlanetaryTraffic.Smooth((t - FadeFromShare) / (1 - FadeFromShare))) * PlanetaryTraffic.Smooth(toEdge / MapEdgeM);
        }

        /// <summary>
        /// The patch of a colony with a saved layout on the ground of its site, colony frame (origin at the site): each plot and runway cut and
        /// filled level into the ground where the layout has it (<see cref="TownGround"/>), its entrance level with its street and a drive between,
        /// its facility's 3D model on it; the layout's roads graded into the slope, its bridges over the water; and walls only where two levels are
        /// too near for a bank.
        /// </summary>
        static ColonyGroundPatch BuildTown(ColonyLayoutView view, ColonySavedLayoutView saved, ColonyGroundView ground)
        {
            var draft = new Draft();
            var (b, skin) = (draft.Mesh, draft.Skin);
            var plots = saved.Plots.Where(p => p.Status is "Built" or "Queued" && p.Role != "runway").ToList();
            var runways = saved.Plots.Where(p => p.Role == "runway" && ColonyLayoutMath.RunwayDrawn(saved, p)).ToList();
            double reach = 150;
            foreach (var p in plots.Concat(runways))
                reach = Math.Max(reach, Math.Max(Math.Abs(p.Centre.X), Math.Abs(p.Centre.Y)) + Math.Max(p.LengthM, p.WidthM) / 2);
            foreach (var road in saved.Roads.Where(r => r.Kind != "Regional"))
                foreach (var q in road.Points)
                    reach = Math.Max(reach, Math.Max(Math.Abs(q.X), Math.Abs(q.Y)));
            double half = reach + Math.Max(MinMarginM, MarginShare * 2 * reach);
            var town = new TownGround(ground, Math.Max(MinGroundHalfM, GroundShare * half), saved.Roads);

            // Levels: a complex and its runway stand on one, any other plot on its street's at its entrance.
            var levels = new double[plots.Count];
            var drives = new (Vector2 From, Vector2 To, double Up)?[plots.Count];
            var complexes = plots.Concat(runways).Where(p => p.ComplexId != null).GroupBy(p => p.ComplexId!).ToDictionary(g => g.Key, g => g.Average(town.Mean));
            for (int i = 0; i < plots.Count; i++)
            {
                var p = plots[i];
                levels[i] = p.ComplexId != null ? complexes[p.ComplexId] : town.Mean(p);
                double fx = Math.Sin(p.HeadingRad), fy = -Math.Cos(p.HeadingRad);
                double ex = p.Centre.X + fx * p.WidthM / 2, ey = p.Centre.Y + fy * p.WidthM / 2;
                if (town.Street(ex, ey) is not { } street || (street.X - ex) * fx + (street.Y - ey) * fy < 0)
                    continue;
                double off = Math.Sqrt((street.X - ex) * (street.X - ex) + (street.Y - ey) * (street.Y - ey));
                if (p.ComplexId == null)
                    levels[i] = Math.Clamp(levels[i], street.Up - DriveSlope * off, street.Up + DriveSlope * off);
                drives[i] = (new((float)street.X, (float)street.Y), new((float)ex, (float)ey), street.Up);
            }
            for (int i = 0; i < plots.Count; i++)
                town.Level(plots[i], levels[i]);
            foreach (var r in runways)
                town.Level(r, complexes[r.ComplexId!]);

            var share = new List<byte>();
            town.AddGround(draft, share);
            int groundTriangles = b.TriangleCount;

            // The roads as saved, the bridges' decks over the water, and a drive from its street to each plot.
            var ways = new List<ColonyWay>();
            byte paved = draft.Colour(StreetColour), deck = draft.Colour(DeckColour);
            foreach (var road in saved.Roads)
            {
                for (int i = 0; i + 1 < road.Points.Count; i++)
                    ways.Add(new ColonyWay(At(road.Points[i]), At(road.Points[i + 1]), road.Kind == "Regional" ? ColonyWayKind.Road : ColonyWayKind.Street));
                town.AddRoad(draft, road, paved, share);
                foreach (var bridge in road.Bridges)
                {
                    ways.Add(new ColonyWay(At(bridge.From), At(bridge.To), ColonyWayKind.Bridge));
                    town.AddDeck(draft, bridge, road.WidthM / 2 + 1, deck, share);
                }
            }
            for (int i = 0; i < plots.Count; i++)
                if (drives[i] is { } drive)
                {
                    var side = new Vector2((float)Math.Cos(plots[i].HeadingRad), (float)Math.Sin(plots[i].HeadingRad)) * (float)Math.Clamp(0.08 * plots[i].LengthM, 2.5, 7);
                    town.AddPaving(draft, drive.From - side, drive.From + side, drive.Up, drive.To + side, drive.To - side, levels[i], paved, share);
                }
            skin.Cover(b, ColonyLook.Plain, 0, 0, town.HalfM, town.HalfM, draped: true);
            int wayTriangles = b.TriangleCount - groundTriangles;

            // What each triangle stands on (BaseM).
            var bases = new List<float>();
            void Base(double up)
            {
                while (bases.Count < b.TriangleCount)
                    bases.Add((float)up);
            }
            Base(0);
            draft.TopM = town.TopM;
            ColonyPadAnchor? strip = null;
            foreach (var r in runways)
            {
                double up = complexes[r.ComplexId!];
                town.AddWalls(draft, r, up);
                AddStrip(draft, r.Centre.X, r.Centre.Y, r.HeadingRad, r.LengthM, r.WidthM, up + ApronHeightM);
                Base(up);
                strip ??= new ColonyPadAnchor(r.Centre.X, r.Centre.Y, up, ColonyPadSource.SpaceportPad);
            }
            var copies = new Dictionary<string, int>();
            var landing = ColonyPadAnchor.SiteCentre with { UpM = town.At(0, 0) };
            for (int i = 0; i < plots.Count; i++)
            {
                var p = plots[i];
                double up = levels[i], floor = up + ApronHeightM;
                string design = p.DesignId ?? p.Id;
                copies[design] = copies.GetValueOrDefault(design) + 1;
                town.AddWalls(draft, p, up);
                AddPrism(b, p.Centre.X, p.Centre.Y, p.LengthM / 2, p.WidthM / 2, p.HeadingRad, floor, floor, 4, 1, 1, ColonyGroundPatch.ApronPart);
                var lot = view.Lots.FirstOrDefault(l => l.DesignId == p.DesignId);
                // Crops, dug ground and panels stand on earth, and so does what is still to be built.
                bool bare = p.Status == "Queued" || lot?.Kind is "farm" or "mine";
                skin.Cover(b, bare ? ColonyLook.Earth : ColonyLook.Concrete, p.Centre.X, p.Centre.Y, p.LengthM / 2, p.WidthM / 2, floor, floor, seed: ColonyPatchSkin.Seed(SeedOf(design), copies[design]), headingRad: p.HeadingRad);
                if (p.FootprintCentre is { } at && drives[i] != null)
                    AddCarPark(draft, p, at, floor + 0.01, paved);
                if (p.FootprintCentre is { } middle && p.Status == "Built" && lot != null)
                {
                    AddFacility(draft, lot, copies[design], middle.X, middle.Y, p.HeadingRad, floor);
                    if (p.Role == "spaceport" && landing.Source == ColonyPadSource.SiteCentre)
                        landing = new ColonyPadAnchor(middle.X, middle.Y, floor + RoofOf(lot), ColonyPadSource.SpaceportCell);
                }
                Base(up);
            }
            // Item 74: Pad 0 stands outside the shipyard slipway, off the spaceport model, so it and its 36 m tower are drawn here.
            foreach (var pad in saved.LaunchPads)
            {
                bool onPort = plots.Any(p => p.Role == "spaceport" && p.FootprintCentre is { } fc
                    && Math.Abs(pad.Position.X - fc.X) <= p.FootprintLengthM / 2 + 1 && Math.Abs(pad.Position.Y - fc.Y) <= p.FootprintLengthM / 2 + 1
                    && InsideTurned(p, pad.Position.X, pad.Position.Y));
                if (onPort)
                    continue;
                double up = (complexes.TryGetValue(pad.ComplexId, out double pu) ? pu : town.At(pad.Position.X, pad.Position.Y)) + ApronHeightM;
                double radius = 46;
                var port = plots.FirstOrDefault(p => p.Role == "spaceport" && p.FootprintCentre != null);
                if (port != null)
                    radius = 0.145 * Math.Max(port.FootprintLengthM, port.FootprintWidthM);
                AddPrism(b, pad.Position.X, pad.Position.Y, radius, radius, 0, up, up + 0.6, ColonyGroundPatchBuilder.DiscSides, 1, 1, ColonyGroundPatch.PadPart);
                skin.Cover(b, ColonyLook.Pad, pad.Position.X, pad.Position.Y, radius, radius, up, up + 0.6, ColonyGroundPatchBuilder.DiscSides, 1);
                // Its tower stands on the outward side of the pad, clear of the rollout from the slipway.
                double tx = pad.Position.X + Math.Cos(pad.DownrangeRad) * (radius + 9), ty = pad.Position.Y + Math.Sin(pad.DownrangeRad) * (radius + 9);
                AddPrism(b, tx, ty, 4, 4, 0, up, up + 36, 4, 1, 0.7, draft.Colour(((byte)150, (byte)154, (byte)160)));
                skin.Cover(b, ColonyLook.Truss, tx, ty, 4, 4, up, up + 36, 4, 0.7);
                Base(up);
            }
            if (saved.LaunchPads.Count > 0)
            {
                var pad = saved.LaunchPads[0];
                landing = new ColonyPadAnchor(pad.Position.X, pad.Position.Y, (complexes.TryGetValue(pad.ComplexId, out double up) ? up : town.At(pad.Position.X, pad.Position.Y)) + ApronHeightM,
                    ColonyPadSource.SpaceportPad);
            }

            var mesh = b.ToMesh();
            return new ColonyGroundPatch(mesh, draft.Palette.ToArray(), half, half, draft.TopM, landing, false, Revision(view))
            {
                Ways = ways, Layout = view, Ground = ground, GroundNormals = NormalsOf(mesh, groundTriangles),
                Strip = strip, Skin = skin.Build(mesh), GroundHalfM = town.HalfM, GroundTriangles = groundTriangles, WayTriangles = wayTriangles,
                PlanetShare = share.ToArray(), BaseM = bases.ToArray(), GroundKey = ground.Key,
            };

            static Vector2 At(ColonyPointView p) => new((float)p.X, (float)p.Y);
        }

        // Paved ground before a building, over the drive's end: along most of its front, back to a step from its wall.
        static void AddCarPark(Draft draft, ColonyPlotView p, ColonyPointView building, double up, byte part)
        {
            double cos = Math.Cos(p.HeadingRad), sin = Math.Sin(p.HeadingRad);
            double wall = -(building.X - p.Centre.X) * sin + (building.Y - p.Centre.Y) * cos - p.FootprintWidthM / 2, deep = (wall + p.WidthM / 2 - 1) / 2;
            if (deep < 0.75)
                return;
            double hx = 0.36 * p.LengthM, v = deep - p.WidthM / 2, x = p.Centre.X - v * sin, y = p.Centre.Y + v * cos;
            AddPrism(draft.Mesh, x, y, hx, deep, p.HeadingRad, up, up, 4, 1, 1, part);
            draft.Skin.Cover(draft.Mesh, ColonyLook.Plain, x, y, hx, deep, headingRad: p.HeadingRad);
        }

        // The normal of the ground's mesh at each of its points, the mean of the triangles' round it by their size.
        static float[] NormalsOf(Mesh3D mesh, int groundTriangles)
        {
            var normals = new float[mesh.Points.Length];
            for (int k = 0; k < groundTriangles; k++)
                for (int v = 0; v < 3; v++)
                    for (int axis = 0; axis < 3; axis++)
                        normals[3 * mesh.Triangles[3 * k + v] + axis] += mesh.Normals[3 * k + axis];
            for (int i = 0; i + 2 < normals.Length; i += 3)
            {
                float length = MathF.Sqrt(normals[i] * normals[i] + normals[i + 1] * normals[i + 1] + normals[i + 2] * normals[i + 2]);
                for (int axis = 0; length > 0 && axis < 3; axis++)
                    normals[i + axis] /= length;
            }
            return normals;
        }

        /// <summary>
        /// The earthworks of a colony: the ground of its site (<see cref="ColonyGroundView"/>, its rise and fall faded to nothing toward the edge,
        /// <see cref="Fade"/>), with every plot and runway cut and filled level over its own turned rectangle (<see cref="Level"/>), every road level
        /// across at the height of the ground along its middle, and between them banks of <see cref="BankSlope"/> from each back to the ground's own
        /// height, or to the next one's. <see cref="At"/> is the height of that anywhere. Its mesh is squares split where the ground needs it, down
        /// to a few metres along the edges of the banks.
        /// </summary>
        sealed class TownGround
        {
            readonly record struct Flat(double X, double Y, double Cos, double Sin, double HalfX, double HalfY, double Up);
            readonly record struct Stretch(double AX, double AY, double BX, double BY, double Half, double UpA, double UpB, bool Street);

            // What lies on or near a square of the ground.
            sealed class Near
            {
                public readonly List<Flat> Flats = new();
                public readonly List<Stretch> Roads = new();
            }

            const double SquareM = 100, NearM = 40, StretchM = 15;
            // Times a square is halved at most, and the most squares kept.
            const int Halvings = 4, MaxSquares = 9000;
            // How far the mesh may be off the ground by the colony, metres, and further off.
            const double Exact = 0.25, Rough = 1;

            public readonly double HalfM;
            public double TopM { get; private set; }
            readonly ColonyGroundView _ground;
            readonly GroundMapPaint _paint;
            readonly double _site;
            readonly Dictionary<(int, int), Near> _near = new();

            public TownGround(ColonyGroundView ground, double reachM, IReadOnlyList<ColonyWayView> roads)
            {
                (_ground, _paint) = (ground, new GroundMapPaint(ground.Map));
                HalfM = Math.Ceiling(reachM / SquareM) * SquareM;
                _site = Raw(0, 0);
                foreach (var road in roads)
                    for (int i = 0; i + 1 < road.Points.Count; i++)
                        foreach (var (a, b, dry) in Pieces(road, i))
                            if (dry)
                            {
                                var s = new Stretch(a.X, a.Y, b.X, b.Y, road.WidthM / 2 + 0.5, Natural(a.X, a.Y), Natural(b.X, b.Y), road.Kind != "Regional");
                                foreach (var near in Round(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)))
                                    near.Roads.Add(s);
                            }
            }

            double Raw(double x, double y) => _paint.Between(_ground.Map.HeightM, (float)(x + _ground.SiteXM), (float)(y + _ground.SiteYM));

            double FadeAt(double x, double y) => Fade(_ground, x, y, HalfM);

            /// <summary>The ground's own height over the site, before anything is built.</summary>
            double Natural(double x, double y)
            {
                double fade = FadeAt(x, y);
                return fade > 0 ? fade * (Raw(x, y) - _site) : 0;
            }

            /// <summary>The mean height of the ground under a plot.</summary>
            public double Mean(ColonyPlotView p)
            {
                double cos = Math.Cos(p.HeadingRad), sin = Math.Sin(p.HeadingRad), sum = 0;
                for (int i = -2; i <= 2; i++)
                    for (int j = -2; j <= 2; j++)
                    {
                        double u = i * p.LengthM / 5, v = j * p.WidthM / 5;
                        sum += Natural(p.Centre.X + u * cos - v * sin, p.Centre.Y + u * sin + v * cos);
                    }
                return sum / 25;
            }

            /// <summary>Levels the ground under a plot or a runway, once every road is laid.</summary>
            public void Level(ColonyPlotView p, double up)
            {
                double cos = Math.Cos(p.HeadingRad), sin = Math.Sin(p.HeadingRad), hx = p.LengthM / 2, hy = p.WidthM / 2;
                double ex = Math.Abs(hx * cos) + Math.Abs(hy * sin), ey = Math.Abs(hx * sin) + Math.Abs(hy * cos);
                foreach (var near in Round(p.Centre.X - ex, p.Centre.Y - ey, p.Centre.X + ex, p.Centre.Y + ey))
                    near.Flats.Add(new Flat(p.Centre.X, p.Centre.Y, cos, sin, hx, hy, up));
            }

            // The squares of ground that something over a box reaches with its banks.
            IEnumerable<Near> Round(double minX, double minY, double maxX, double maxY)
            {
                for (int j = Index(minY - BankReachM); j <= Index(maxY + BankReachM); j++)
                    for (int i = Index(minX - BankReachM); i <= Index(maxX + BankReachM); i++)
                    {
                        if (!_near.TryGetValue((i, j), out var near))
                            _near[(i, j)] = near = new Near();
                        yield return near;
                    }
            }

            static int Index(double m) => (int)Math.Floor(m / NearM);

            // A stretch of a road in short pieces, and whether each is on the ground (not on a bridge).
            static IEnumerable<((double X, double Y) A, (double X, double Y) B, bool Dry)> Pieces(ColonyWayView road, int i)
            {
                var (p, q) = (road.Points[i], road.Points[i + 1]);
                double dx = q.X - p.X, dy = q.Y - p.Y;
                int n = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dy * dy) / StretchM));
                for (int k = 0; k < n; k++)
                {
                    double mx = p.X + dx * (k + 0.5) / n, my = p.Y + dy * (k + 0.5) / n;
                    yield return ((p.X + dx * k / n, p.Y + dy * k / n), (p.X + dx * (k + 1) / n, p.Y + dy * (k + 1) / n),
                        !road.Bridges.Any(b => Along(b.From.X, b.From.Y, b.To.X, b.To.Y, mx, my) is { Off: < 2, T: > 0 and < 1 }));
                }
            }

            // How far a place is from a line, and how far along it the nearest point is, as a share of its length.
            static (double Off, double T) Along(double ax, double ay, double bx, double by, double x, double y)
            {
                double dx = bx - ax, dy = by - ay, length2 = dx * dx + dy * dy;
                double t = length2 > 0 ? Math.Clamp(((x - ax) * dx + (y - ay) * dy) / length2, 0, 1) : 0;
                double ox = x - ax - t * dx, oy = y - ay - t * dy;
                return (Math.Sqrt(ox * ox + oy * oy), t);
            }

            /// <summary>The nearest place on the middle of a street within its banks' reach, and its height.</summary>
            public (double X, double Y, double Up)? Street(double x, double y)
            {
                (double X, double Y, double Up)? found = null;
                double nearest = BankReachM;
                if (_near.TryGetValue((Index(x), Index(y)), out var near))
                    foreach (var s in near.Roads)
                    {
                        if (!s.Street)
                            continue;
                        var (off, t) = Along(s.AX, s.AY, s.BX, s.BY, x, y);
                        if (off < nearest)
                            (nearest, found) = (off, (s.AX + t * (s.BX - s.AX), s.AY + t * (s.BY - s.AY), s.UpA + t * (s.UpB - s.UpA)));
                    }
                return found;
            }

            /// <summary>The height of the ground at a place, metres over the site, with the earthworks done.</summary>
            public double At(double x, double y)
            {
                double own = Natural(x, y);
                if (!_near.TryGetValue((Index(x), Index(y)), out var near))
                    return own;
                double low = double.NegativeInfinity, high = double.PositiveInfinity;
                foreach (var f in near.Flats)
                {
                    double dx = x - f.X, dy = y - f.Y;
                    double u = Math.Max(0, Math.Abs(dx * f.Cos + dy * f.Sin) - f.HalfX), v = Math.Max(0, Math.Abs(dy * f.Cos - dx * f.Sin) - f.HalfY);
                    double off = Math.Sqrt(u * u + v * v);
                    if (off <= 1e-6)
                        return f.Up;
                    Bank(off, f.Up);
                }
                double middle = double.PositiveInfinity, road = 0;
                foreach (var s in near.Roads)
                {
                    var (off, t) = Along(s.AX, s.AY, s.BX, s.BY, x, y);
                    double up = s.UpA + t * (s.UpB - s.UpA);
                    if (off < s.Half && off < middle)
                        (middle, road) = (off, up);
                    Bank(off - s.Half, up);
                }
                if (middle < double.PositiveInfinity)
                    return road;
                return low > high ? (low + high) / 2 : Math.Clamp(own, low, high);

                void Bank(double off, double up)
                {
                    if (off > BankReachM)
                        return;
                    double fall = BankSlope * Math.Max(0, off - ShoulderM);
                    low = Math.Max(low, up - fall);
                    high = Math.Min(high, up + fall);
                }
            }

            /// <summary>
            /// The ground's triangles, each coloured as the battle map paints the ground at its middle (<see cref="GroundMapPaint"/>), and what share
            /// of the planet's colour each takes in <paramref name="share"/>. The square the mesh is furthest off the ground on is split in four, until
            /// none is further off than it may be or there are <see cref="MaxSquares"/>. A square with smaller neighbours has their corners on its edge,
            /// so nothing gapes.
            /// </summary>
            public void AddGround(Draft draft, List<byte> share)
            {
                // In units of half the smallest square, from the south west corner.
                const int whole = 2 << Halvings;
                double unit = SquareM / whole;
                int side = (int)Math.Round(2 * HalfM / SquareM);
                var heights = new Dictionary<(int, int), double>();
                double X(double i) => i * unit - HalfM;
                double Height(int i, int j) => heights.TryGetValue((i, j), out double h) ? h : heights[(i, j)] = At(X(i), X(j));

                var toSplit = new PriorityQueue<(int I, int J, int Size), double>();
                var done = new List<(int I, int J, int Size)>();
                void Add(int i, int j, int size)
                {
                    double off = size > 2 ? Off(i, j, size) : 0;
                    if (off > 1)
                        toSplit.Enqueue((i, j, size), -off);
                    else
                        done.Add((i, j, size));
                }
                // How far the mesh would be off the ground on a square, as a share of how far it may be.
                double Off(int i, int j, int size)
                {
                    double x0 = X(i), y0 = X(j), length = size * unit;
                    bool built = false;
                    for (int q = Index(y0); q <= Index(y0 + length) && !built; q++)
                        for (int p = Index(x0); p <= Index(x0 + length) && !built; p++)
                            built = _near.ContainsKey((p, q));
                    // The bare ground runs straight between places 50 m apart.
                    if (!built && length <= SquareM / 2)
                        return 0;
                    double h00 = Height(i, j), h10 = Height(i + size, j), h01 = Height(i, j + size), h11 = Height(i + size, j + size), worst = 0;
                    int n = built ? Math.Max(2, (int)(length / 7)) : 2;
                    for (int q = 0; q <= n; q++)
                        for (int p = 0; p <= n; p++)
                        {
                            double u = (double)p / n, v = (double)q / n;
                            double flat = (h00 * (1 - u) + h10 * u) * (1 - v) + (h01 * (1 - u) + h11 * u) * v;
                            worst = Math.Max(worst, Math.Abs(At(x0 + u * length, y0 + v * length) - flat));
                        }
                    return worst / (built ? Exact : Rough);
                }
                for (int j = 0; j < side; j++)
                    for (int i = 0; i < side; i++)
                        Add(i * whole, j * whole, whole);
                while (toSplit.Count > 0 && done.Count + toSplit.Count < MaxSquares)
                {
                    var (i, j, size) = toSplit.Dequeue();
                    int h = size / 2;
                    foreach (var (di, dj) in new[] { (0, 0), (h, 0), (0, h), (h, h) })
                        Add(i + di, j + dj, h);
                }
                while (toSplit.Count > 0)
                    done.Add(toSplit.Dequeue());

                var corners = new HashSet<(int, int)>();
                foreach (var (i, j, size) in done)
                    foreach (var c in new[] { (i, j), (i + size, j), (i, j + size), (i + size, j + size) })
                        corners.Add(c);
                var (b, map) = (draft.Mesh, _ground.Map);
                var points = new Dictionary<(int, int), int>();
                int Point(int i, int j)
                {
                    if (!points.TryGetValue((i, j), out int at))
                    {
                        double up = Height(i, j);
                        TopM = Math.Max(TopM, up);
                        points[(i, j)] = at = b.Point(X(i), X(j), up);
                    }
                    return at;
                }
                var colours = new Dictionary<(byte r, byte g, byte b), byte>();
                // The corners along an edge, its end left out.
                var ring = new List<(int I, int J)>();
                void Edge(int i0, int j0, int i1, int j1)
                {
                    int mi = (i0 + i1) / 2, mj = (j0 + j1) / 2;
                    if (Math.Abs(i1 - i0) + Math.Abs(j1 - j0) > 2 && corners.Contains((mi, mj)))
                    {
                        Edge(i0, j0, mi, mj);
                        Edge(mi, mj, i1, j1);
                    }
                    else
                        ring.Add((i0, j0));
                }
                foreach (var (i, j, size) in done)
                {
                    ring.Clear();
                    Edge(i, j, i + size, j);
                    Edge(i + size, j, i + size, j + size);
                    Edge(i + size, j + size, i, j + size);
                    Edge(i, j + size, i, j);
                    if (ring.Count == 4)
                    {
                        // Cut along the diagonal between the two corners nearer in height.
                        int from = Math.Abs(Height(i, j) - Height(i + size, j + size)) <= Math.Abs(Height(i + size, j) - Height(i, j + size)) ? 0 : 1;
                        Lay(ring[from], ring[from + 1], ring[from + 2]);
                        Lay(ring[from], ring[from + 2], ring[(from + 3) % 4]);
                    }
                    else
                        for (int k = 0; k < ring.Count; k++)
                            Lay((i + size / 2, j + size / 2), ring[k], ring[(k + 1) % ring.Count]);
                }

                void Lay((int I, int J) p, (int I, int J) q, (int I, int J) r)
                {
                    double x = X((p.I + q.I + r.I) / 3.0), y = X((p.J + q.J + r.J) / 3.0);
                    float mx = (float)(x + _ground.SiteXM), my = (float)(y + _ground.SiteYM);
                    int cell = Math.Clamp((int)(my / map.CellM), 0, map.Rows - 1) * map.Columns + Math.Clamp((int)(mx / map.CellM), 0, map.Columns - 1);
                    int had = b.TriangleCount;
                    b.Tri(Point(p.I, p.J), Point(q.I, q.J), Point(r.I, r.J), Colour(_paint.At(mx, my, 0)), x, y, -1e6);
                    draft.Skin.Cover(b, map.Ground[cell] is SurfaceKind.Ocean or SurfaceKind.Lava ? ColonyLook.Plain : ColonyLook.Ground, 0, 0, HalfM, HalfM, draped: true);
                    if (b.TriangleCount > had)
                        share.Add((byte)Math.Round(255 * (1 - FadeAt(x, y))));
                }
                byte Colour(Vector3 c)
                {
                    var q = ToBytes(MathF.Round(c.X * 42) / 42, MathF.Round(c.Y * 42) / 42, MathF.Round(c.Z * 42) / 42);
                    if (!colours.TryGetValue(q, out byte part))
                        colours[q] = part = draft.Palette.Count < MaxGroundColours ? draft.Colour(q)
                            : colours.MinBy(k => (k.Key.r - q.r) * (k.Key.r - q.r) + (k.Key.g - q.g) * (k.Key.g - q.g) + (k.Key.b - q.b) * (k.Key.b - q.b)).Value;
                    return part;
                }
            }

            /// <summary>A road over the ground, level across, its corners mitred; where a bridge carries it, nothing.</summary>
            public void AddRoad(Draft draft, ColonyWayView road, byte part, List<byte> share)
            {
                int last = road.Points.Count - 1;
                // Half its width out to its left, square to it, at a corner halfway between the two ways.
                Vector2 Out(int i)
                {
                    Vector2 Left(int k)
                    {
                        var way = new Vector2((float)(road.Points[k + 1].X - road.Points[k].X), (float)(road.Points[k + 1].Y - road.Points[k].Y));
                        return way.LengthSquared() > 0 ? Vector2.Normalize(new Vector2(-way.Y, way.X)) : Vector2.Zero;
                    }
                    Vector2 before = Left(Math.Max(0, i - 1)), after = Left(Math.Min(last - 1, i)), both = before + after;
                    if (both.LengthSquared() < 0.2f)
                        return after * (float)(road.WidthM / 2);
                    both = Vector2.Normalize(both);
                    return both * (float)(road.WidthM / 2 / Math.Max(0.5, Vector2.Dot(both, after)));
                }
                for (int i = 0; i < last; i++)
                {
                    var pieces = Pieces(road, i).ToList();
                    Vector2 from = Out(i), to = Out(i + 1), straight = pieces.Count > 1 ? Square(road.Points[i], road.Points[i + 1]) : default;
                    for (int k = 0; k < pieces.Count; k++)
                    {
                        var (a, c, dry) = pieces[k];
                        if (!dry)
                            continue;
                        Vector2 oa = k == 0 ? from : straight, oc = k == pieces.Count - 1 ? to : straight, pa = new((float)a.X, (float)a.Y), pc = new((float)c.X, (float)c.Y);
                        AddPaving(draft, pa - oa, pa + oa, Natural(a.X, a.Y), pc + oc, pc - oc, Natural(c.X, c.Y), part, share);
                    }
                }

                Vector2 Square(ColonyPointView p, ColonyPointView q) => Vector2.Normalize(new Vector2((float)(p.Y - q.Y), (float)(q.X - p.X))) * (float)(road.WidthM / 2);
            }

            /// <summary>A bridge's deck, straight from bank to bank.</summary>
            public void AddDeck(Draft draft, ColonyBridgeView bridge, double half, byte part, List<byte> share)
            {
                Vector2 a = new((float)bridge.From.X, (float)bridge.From.Y), c = new((float)bridge.To.X, (float)bridge.To.Y), way = c - a;
                if (way.LengthSquared() < 1e-4f)
                    return;
                var side = Vector2.Normalize(new Vector2(-way.Y, way.X)) * (float)half;
                double up = Natural(a.X, a.Y), to = Natural(c.X, c.Y);
                int pieces = Math.Max(1, (int)(way.Length() / StretchM));
                for (int k = 0; k < pieces; k++)
                {
                    Vector2 p = a + way * k / pieces, q = a + way * (k + 1) / pieces;
                    AddPaving(draft, p - side, p + side, up + (to - up) * k / pieces + DeckLiftM, q + side, q - side, up + (to - up) * (k + 1) / pieces + DeckLiftM, part, share);
                }
            }

            /// <summary>A four-sided piece of paving, its first two corners at one height and its last two at another, off the ground's edge left out.</summary>
            public void AddPaving(Draft draft, Vector2 a, Vector2 b, double up, Vector2 c, Vector2 d, double to, byte part, List<byte> share)
            {
                var middle = (a + b + c + d) / 4;
                double planet = 1 - FadeAt(middle.X, middle.Y);
                if (planet >= 1)
                    return;
                var mesh = draft.Mesh;
                int pa = mesh.Point(a.X, a.Y, up + RoadLiftM), pb = mesh.Point(b.X, b.Y, up + RoadLiftM), pc = mesh.Point(c.X, c.Y, to + RoadLiftM), pd = mesh.Point(d.X, d.Y, to + RoadLiftM);
                foreach (var (p, q, r) in new[] { (pa, pb, pc), (pa, pc, pd) })
                {
                    int had = mesh.TriangleCount;
                    mesh.Tri(p, q, r, part, middle.X, middle.Y, -1e6);
                    if (mesh.TriangleCount > had)
                        share.Add((byte)Math.Round(255 * planet));
                }
            }

            /// <summary>
            /// The retaining walls of a level plot: along each side of it, down to the ground where that falls away at once below it, and up to the
            /// ground where that stands at once above it. None where there is room for a bank.
            /// </summary>
            public void AddWalls(Draft draft, ColonyPlotView p, double up)
            {
                const double pieceM = 8, outM = 1.5, least = 0.9;
                double cos = Math.Cos(p.HeadingRad), sin = Math.Sin(p.HeadingRad), hx = p.LengthM / 2, hy = p.WidthM / 2;
                byte part = draft.Colour(WallColour);
                foreach (var (nx, ny, along, off) in new[] { (0, -1, hx, hy), (1, 0, hy, hx), (0, 1, hx, hy), (-1, 0, hy, hx) })
                {
                    int pieces = Math.Max(1, (int)Math.Round(2 * along / pieceM));
                    // The ground just outside, at each end of a piece.
                    var beside = new double[pieces + 1];
                    for (int k = 0; k <= pieces; k++)
                    {
                        var (x, y) = Place(k, outM);
                        beside[k] = At(x, y) - up;
                    }
                    foreach (int sign in new[] { -1, 1 })
                    {
                        double high = beside.Max(h => sign * h);
                        if (high < least)
                            continue;
                        int before = draft.Mesh.TriangleCount;
                        double foot = sign < 0 ? up - high - 0.3 : up, top = sign < 0 ? up + ApronHeightM : up + high + 0.3;
                        for (int k = 0; k < pieces; k++)
                        {
                            double h0 = sign * beside[k], h1 = sign * beside[k + 1];
                            if (Math.Max(h0, h1) < least)
                                continue;
                            var (x0, y0) = Place(k, 0);
                            var (x1, y1) = Place(k + 1, 0);
                            double Far(double h) => sign < 0 ? Math.Max(foot, up - Math.Max(0, h) - 0.3) : up + Math.Max(0, h) + 0.3;
                            var b = draft.Mesh;
                            double near = sign < 0 ? top : foot;
                            int a0 = b.Point(x0, y0, near), a1 = b.Point(x1, y1, near), f0 = b.Point(x0, y0, Far(h0)), f1 = b.Point(x1, y1, Far(h1));
                            // Facing out below the plot, and into it above.
                            var (ix, iy) = Place(k + 0.5, sign * 10);
                            b.Tri(a0, a1, f1, part, ix, iy, up);
                            b.Tri(a0, f1, f0, part, ix, iy, up);
                        }
                        if (draft.Mesh.TriangleCount > before)
                            draft.Skin.Cover(draft.Mesh, ColonyLook.Concrete, p.Centre.X, p.Centre.Y, hx, hy, foot, top, headingRad: p.HeadingRad);
                    }

                    (double X, double Y) Place(double k, double outside)
                    {
                        double run = -along + 2 * along * k / pieces, u = nx * (off + outside) - ny * run, v = ny * (off + outside) + nx * run;
                        return (p.Centre.X + u * cos - v * sin, p.Centre.Y + u * sin + v * cos);
                    }
                }
            }
        }

        /// <summary>Whether a colony point lies inside a saved plot's footprint.</summary>
        static bool InsideTurned(ColonyPlotView p, double x, double y)
        {
            if (p.FootprintCentre is not { } fc)
                return false;
            double cos = Math.Cos(p.HeadingRad), sin = Math.Sin(p.HeadingRad);
            double dx = x - fc.X, dy = y - fc.Y;
            double lx = dx * cos + dy * sin, ly = -dx * sin + dy * cos;
            return Math.Abs(lx) <= p.FootprintLengthM / 2 + 1 && Math.Abs(ly) <= p.FootprintWidthM / 2 + 1;
        }
    }
}
