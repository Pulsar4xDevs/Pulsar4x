using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>What a stretch of way on a colony's ground is (<see cref="ColonyWay"/>).</summary>
    public enum ColonyWayKind : byte
    {
        /// <summary>A road of the site's battle ground.</summary>
        Road,
        /// <summary>A bridge of the site's battle ground.</summary>
        Bridge,
        /// <summary>One of the colony's own streets, along the gaps its layout leaves between its lots and round them.</summary>
        Street,
        /// <summary>A stretch from where a road of the ground was cut off at a facility to the nearest street, or from a facility that
        /// was moved to the nearest street.</summary>
        Link,
    }

    /// <summary>A straight stretch of way on a colony's ground, from <paramref name="A"/> to <paramref name="B"/>, metres in the site frame.</summary>
    public readonly record struct ColonyWay(Vector2 A, Vector2 B, ColonyWayKind Kind);

    public static partial class ColonyGroundPatchBuilder
    {
        /// <summary>The steepest a facility's or the runway's pad is put on, rise over run across it: on steeper ground it is moved.</summary>
        public const double MaxPadSlope = 0.18;

        /// <summary>How far from the water's drawn edge a pad stays, metres, so that it stands on a dry bank.</summary>
        public const double BankM = 3;

        // Wetness (GroundMapPaint.Wetness) from which a place is too near the water for a pad.
        const float DampFrom = 0.35f;

        // How far a facility is looked for a place from where its layout has it: this many times its longer side, between these, metres.
        const double SearchShare = 3, MinSearchM = 120, MaxSearchM = 1200;

        // Between two pads at the least, metres.
        const double PadGapM = 1.5;

        // How far east or west and north or south (from where it is laid on the flat patch) a runway is looked for a place, and in what steps, metres.
        const double StripSearchEastM = 150, StripSearchNorthM = 240, StripSearchStepM = 30;

        // The steepest a runway is laid on: rise over its length.
        const double MaxStripSlope = 0.03;

        // The longest link from a road's cut end or a moved facility to a street, metres; links and streets shorter than this are left out.
        const double MaxLinkM = 220, ShortestWayM = 4;

        /// <summary>The half width of the colony's streets, metres: half the gap the layout leaves between its lots, within these.</summary>
        public const double MinStreetHalfM = 2;

        // A rectangle in the site frame, metres.
        readonly record struct Box(double MinX, double MinY, double MaxX, double MaxY)
        {
            public static Box About(double x, double y, double hx, double hy) => new(x - hx, y - hy, x + hx, y + hy);
            public Box Grown(double by) => new(MinX - by, MinY - by, MaxX + by, MaxY + by);
            public bool Overlaps(in Box o) => MinX < o.MaxX && o.MinX < MaxX && MinY < o.MaxY && o.MinY < MaxY;
            public bool Holds(Vector2 p) => p.X > MinX && p.X < MaxX && p.Y > MinY && p.Y < MaxY;
            public double CentreX => (MinX + MaxX) / 2;
            public double CentreY => (MinY + MaxY) / 2;
        }

        /// <summary>
        /// Fits a colony to the ground of its site, a facility at a time. A cell of a lot (one drawn copy of a facility) whose pad would be in or
        /// by the water, or on ground steeper than <see cref="MaxPadSlope"/>, is moved on its own to the nearest place round it that is dry, flat
        /// enough, off the ground's roads and clear of every other pad; the rest stay where the layout has them, so the colony keeps its layout and
        /// its lots their districts. Where no place is found the cell stays. The same ground and layout give the same places.
        /// </summary>
        sealed class SiteFit
        {
            readonly GroundGrid _grid;
            readonly GroundMapPaint _paint;
            readonly ColonyGroundView _ground;

            /// <summary>The pads of the cells as placed (with <see cref="PadMarginM"/>), by lot and cell; and which were moved.</summary>
            public Box[][] Pads = Array.Empty<Box[]>();
            public bool[][] Moved = Array.Empty<bool[]>();
            /// <summary>The runway's pad and its taxiway's, once laid.</summary>
            public Box? Strip, Taxi;

            public SiteFit(GroundGrid grid, GroundMapPaint paint, ColonyGroundView ground) => (_grid, _paint, _ground) = (grid, paint, ground);

            float Wetness(double x, double y) => _paint.Wetness((float)(x + _ground.SiteXM), (float)(y + _ground.SiteYM));

            public bool Wet(double x, double y) => Wetness(x, y) > GroundMapPaint.WaterFrom;

            // Points over a box no further apart than spacing, its edges and corners included.
            static IEnumerable<(double X, double Y)> Over(Box box, double spacing)
            {
                int nx = Math.Max(1, (int)Math.Ceiling((box.MaxX - box.MinX) / spacing)), ny = Math.Max(1, (int)Math.Ceiling((box.MaxY - box.MinY) / spacing));
                for (int j = 0; j <= ny; j++)
                    for (int i = 0; i <= nx; i++)
                        yield return (box.MinX + (box.MaxX - box.MinX) * i / nx, box.MinY + (box.MaxY - box.MinY) * j / ny);
            }

            /// <summary>Whether a pad would be in the water or on its bank.</summary>
            public bool Damp(Box pad, double spacing = 5) => Over(pad.Grown(BankM), spacing).Any(p => Wetness(p.X, p.Y) > DampFrom);

            /// <summary>How steep the ground is under a pad: its fall across it over its longer side.</summary>
            public double Slope(Box pad)
            {
                double low = double.PositiveInfinity, high = double.NegativeInfinity;
                foreach (var (x, y) in Over(pad, Math.Max(4, _grid.StepM / 4)))
                {
                    double h = _grid.At(x, y);
                    low = Math.Min(low, h);
                    high = Math.Max(high, h);
                }
                return (high - low) / Math.Max(1, Math.Max(pad.MaxX - pad.MinX, pad.MaxY - pad.MinY));
            }

            /// <summary>Whether a road of the ground runs over a pad.</summary>
            public bool OnRoad(Box pad)
            {
                const double spacing = 5;
                double clear = RoadHalfM + 1 + spacing * 0.71;
                return Over(pad, spacing).Any(p => _paint.Road((float)(p.X + _ground.SiteXM), (float)(p.Y + _ground.SiteYM)).Off < clear);
            }

            /// <summary>Places each cell of <paramref name="view"/> (see <see cref="SiteFit"/>); the view with its cells there.</summary>
            public ColonyLayoutView Cells(ColonyLayoutView view)
            {
                int lots = view.Lots.Count;
                Pads = new Box[lots][];
                Moved = new bool[lots][];
                var bad = new List<(int Lot, int Cell)>();
                // Clear of the faded edge, where the ground is no longer the site's.
                double reach = 0.8 * FadeFromShare * _grid.HalfM;
                for (int l = 0; l < lots; l++)
                {
                    var lot = view.Lots[l];
                    Pads[l] = lot.Cells.Select(c => Box.About(c.CentreX, c.CentreY, lot.CellLengthM / 2 + PadMarginM, lot.CellWidthM / 2 + PadMarginM)).ToArray();
                    Moved[l] = new bool[lot.Cells.Count];
                    for (int c = 0; c < lot.Cells.Count; c++)
                        if (Damp(Pads[l][c]) || Slope(Pads[l][c]) > MaxPadSlope)
                            bad.Add((l, c));
                }
                if (bad.Count == 0)
                    return view;
                // The Spaceport's first: the ferries' pad.
                bad = bad.OrderBy(b => view.Lots[b.Lot].Kind == "spaceport" ? 0 : 1).ThenBy(b => b.Lot).ThenBy(b => b.Cell).ToList();
                var core = Box.About(0, 0, view.LengthM / 2, view.WidthM / 2);
                var taken = new List<Box>();
                for (int l = 0; l < lots; l++)
                    taken.AddRange(Pads[l]);
                foreach (var (l, c) in bad)
                {
                    var lot = view.Lots[l];
                    var pad = Pads[l][c];
                    int own = taken.IndexOf(pad);
                    taken.RemoveAt(own);
                    double step = Math.Clamp(Math.Min(lot.CellLengthM, lot.CellWidthM) / 2, 3, 20);
                    // Out past the colony's other lots if need be.
                    double search = Math.Clamp(Math.Max(SearchShare * Math.Max(lot.CellLengthM, lot.CellWidthM), Math.Max(view.LengthM, view.WidthM) / 2), MinSearchM, MaxSearchM);
                    // At most 60 steps out, so a wide search for a small facility stays quick.
                    foreach (var (dx, dy) in Offsets(Math.Max(step, search / 60), search))
                    {
                        var at = pad with { MinX = pad.MinX + dx, MaxX = pad.MaxX + dx, MinY = pad.MinY + dy, MaxY = pad.MaxY + dy };
                        if (Math.Max(Math.Max(-at.MinX, at.MaxX), Math.Max(-at.MinY, at.MaxY)) > reach)
                            continue;
                        var spaced = at.Grown(PadGapM);
                        if (taken.Any(t => t.Overlaps(spaced)) || Damp(at) || Slope(at) > MaxPadSlope || OnRoad(at) || !Reaches(at, core))
                            continue;
                        (pad, Moved[l][c]) = (at, true);
                        break;
                    }
                    Pads[l][c] = pad;
                    taken.Add(pad);
                }
                var fitted = new List<ColonyLotView>(lots);
                for (int l = 0; l < lots; l++)
                {
                    var lot = view.Lots[l];
                    var pads = Pads[l];
                    fitted.Add(Moved[l].Any(m => m) ? lot with { Cells = lot.Cells.Select((c, n) => c with { CentreX = pads[n].CentreX, CentreY = pads[n].CentreY }).ToList() } : lot);
                }
                return view with { Lots = fitted };
            }

            // Whether a pad's middle has dry ground all the way, straight, to the colony's lots (core): it is not on the far side of the water.
            bool Reaches(Box pad, Box core)
            {
                var from = new Vector2((float)pad.CentreX, (float)pad.CentreY);
                var to = new Vector2((float)Math.Clamp(pad.CentreX, core.MinX, core.MaxX), (float)Math.Clamp(pad.CentreY, core.MinY, core.MaxY));
                int n = (int)Math.Ceiling(Vector2.Distance(from, to) / 4);
                for (int i = 1; i <= n; i++)
                {
                    var p = Vector2.Lerp(from, to, i / (float)n);
                    if (Wet(p.X, p.Y))
                        return false;
                }
                return true;
            }

            // Steps round a place, nearest first (and in a fixed order between those as near), out to reach.
            static IEnumerable<(double X, double Y)> Offsets(double step, double reach)
            {
                int n = (int)(reach / step);
                var all = new List<(int I, int J)>();
                for (int j = -n; j <= n; j++)
                    for (int i = -n; i <= n; i++)
                        if ((i != 0 || j != 0) && i * i + j * j <= n * n)
                            all.Add((i, j));
                return all.OrderBy(o => o.I * o.I + o.J * o.J).ThenBy(o => o.J).ThenBy(o => o.I).Select(o => (o.I * step, o.J * step));
            }

            /// <summary>
            /// Where the runway is laid: north of the colony as on the flat patch (<paramref name="stripY"/>, its middle east of the site by 0),
            /// unless that is in the water, on a pad, or steeper along it than <see cref="MaxStripSlope"/>; then the nearest place further north or
            /// east or west, or south of the colony, where it is not, with its taxiway from the colony's edge to it. As it was where there is none.
            /// </summary>
            public (double X, double Y, double TaxiX) Runway(double stripY, double edgeY, double padX)
            {
                double half = StripLengthM / 2;
                // Near as it was, north before south; a place steeper than MaxStripSlope costs much more. Looked at from the nearest, until
                // none left could be better than the best found.
                var places = new List<(double X, double Y, int Side, double Near)>();
                for (int k = 0; k * StripSearchStepM <= StripSearchNorthM; k++)
                    foreach (int side in new[] { 1, -1 })
                        for (int e = 0; e * StripSearchStepM <= StripSearchEastM; e++)
                            foreach (int way in e == 0 ? new[] { 1 } : new[] { 1, -1 })
                                places.Add((way * e * StripSearchStepM, side * (stripY + k * StripSearchStepM), side, k + e + (side < 0 ? 3 : 0)));
                (double X, double Y, double TaxiX, double Cost)? found = null;
                foreach (var (x, y, side, near) in places.OrderBy(p => p.Near))
                {
                    if (found is { } so && near >= so.Cost)
                        break;
                    var strip = Box.About(x, y, half, StripWidthM / 2);
                    // Every 10 m along it is enough for water that comes in cells of 50 m with smooth shores.
                    if (Pads.SelectMany(p => p).Any(p => p.Grown(PadGapM).Overlaps(strip)) || Damp(strip, 10))
                        continue;
                    // Its taxiway from by the Spaceport, or as near there as it is dry and past no pad.
                    double? taxiX = null;
                    for (int t = 0; t <= 12 && taxiX == null; t++)
                    {
                        double at = Math.Clamp(padX + (t % 2 == 0 ? 1 : -1) * ((t + 1) / 2) * 12, x - half + 8, x + half - 8);
                        var taxi = TaxiOf(at, side * edgeY, y);
                        if (!Pads.SelectMany(p => p).Any(p => p.Overlaps(taxi.Grown(-PadMarginM - 0.5))) && !Damp(taxi))
                            taxiX = at;
                    }
                    if (taxiX == null)
                        continue;
                    double slope = Slope(strip);
                    double cost = near + (slope > MaxStripSlope ? 1000 * slope : 0);
                    if (found == null || cost < found.Value.Cost)
                        found = (x, y, taxiX.Value, cost);
                }
                var best = found ?? (0, stripY, Math.Clamp(padX, 8 - half, half - 8), 0);
                Strip = Box.About(best.X, best.Y, half, StripWidthM / 2);
                Taxi = TaxiOf(best.TaxiX, Math.Sign(best.Y) * edgeY, best.Y);
                return (best.X, best.Y, best.TaxiX);
            }

            static Box TaxiOf(double x, double fromY, double stripY)
                => stripY > 0 ? new Box(x - 6, fromY, x + 6, stripY - StripWidthM / 2) : new Box(x - 6, stripY + StripWidthM / 2, x + 6, fromY);

            /// <summary>
            /// The ways of the colony on its ground (see <see cref="ColonyWayKind"/>): the ground's roads and bridges, cut where they would cross a
            /// pad or the runway; the colony's streets along the gaps between its lots and round them, left out over the water and where a moved
            /// facility or the runway stands; a link from each cut end of a road to the nearest street, and from each moved facility that no
            /// street passes to the nearest; none of them over the water but the ground's own bridges and fords.
            /// </summary>
            public List<ColonyWay> Ways(ColonyLayoutView layout, double edgeX, double edgeY)
            {
                var ways = new List<ColonyWay>();
                var pads = Pads.SelectMany(p => p).ToList();
                var blocks = pads.ToList();
                if (Strip is { } strip)
                    blocks.Add(strip);
                if (Taxi is { } taxi)
                    blocks.Add(taxi);

                // The streets: round the lots, and along the gaps between their rows and between the lots of a row.
                double streetHalf = StreetHalf(layout);
                var streets = new List<(Vector2 A, Vector2 B)>();
                double ringX = layout.LengthM / 2 + streetHalf + PadMarginM + 1.5, ringY = layout.WidthM / 2 + streetHalf + PadMarginM + 1.5;
                ringX = Math.Min(ringX, edgeX);
                ringY = Math.Min(ringY, edgeY);
                var corners = new[] { new Vector2((float)-ringX, (float)-ringY), new Vector2((float)ringX, (float)-ringY), new Vector2((float)ringX, (float)ringY), new Vector2((float)-ringX, (float)ringY) };
                for (int k = 0; k < 4; k++)
                    streets.Add((corners[k], corners[(k + 1) % 4]));
                var bands = Bands(layout.Lots.Select(l => (l.MinY, l.MinY + l.WidthM)));
                for (int b = 0; b < bands.Count; b++)
                {
                    double below = b == 0 ? -ringY : (bands[b - 1].Hi + bands[b].Lo) / 2, above = b + 1 == bands.Count ? ringY : (bands[b].Hi + bands[b + 1].Lo) / 2;
                    if (b > 0)
                        streets.Add((new Vector2((float)-ringX, (float)below), new Vector2((float)ringX, (float)below)));
                    var row = Bands(layout.Lots.Where(l => l.MinY >= bands[b].Lo - 1e-6 && l.MinY + l.WidthM <= bands[b].Hi + 1e-6).Select(l => (l.MinX, l.MinX + l.LengthM)));
                    for (int g = 1; g < row.Count; g++)
                    {
                        float x = (float)((row[g - 1].Hi + row[g].Lo) / 2);
                        streets.Add((new Vector2(x, (float)below), new Vector2(x, (float)above)));
                    }
                }
                foreach (var (a, b) in streets)
                    foreach (var (p, q) in Dry(Clip(a, b, blocks)))
                        if (Vector2.Distance(p, q) >= ShortestWayM)
                            ways.Add(new ColonyWay(p, q, ColonyWayKind.Street));
                var kept = ways.Where(w => w.Kind == ColonyWayKind.Street).ToList();

                // The ground's roads, cut off at the pads and the runway; where one is cut, the end is linked to a street.
                var map = _ground.Map;
                var site = new Vector2((float)_ground.SiteXM, (float)_ground.SiteYM);
                var ends = new Dictionary<Vector2, int>();
                var roads = new List<ColonyWay>();
                var roadBlocks = blocks.Select(b => b.Grown(RoadHalfM + 0.5)).ToList();
                // Inside the ring the colony's streets take over from the ground's roads (not from its bridges).
                var inRing = roadBlocks.Append(new Box(-ringX, -ringY, ringX, ringY)).ToList();
                // But the road onto a bridge is kept, so a crossing of the water in the colony still leads somewhere.
                var bridgeEnds = Enumerable.Range(0, map.Ground.Length).Where(c => map.WayAt(c) == GroundWay.Bridge)
                    .SelectMany(c => _paint.StrandsOf(c)).SelectMany(s => new[] { s[0] - site, s[^1] - site }).ToList();
                bool ToBridge(Vector2 a, Vector2 b) => bridgeEnds.Any(e => Vector2.Distance(e, a) < 0.75 * map.CellM || Vector2.Distance(e, b) < 0.75 * map.CellM);
                for (int cell = 0; cell < map.Ground.Length; cell++)
                {
                    var strands = _paint.StrandsOf(cell);
                    double cx = (cell % map.Columns + 0.5) * map.CellM - _ground.SiteXM, cy = (cell / map.Columns + 0.5) * map.CellM - _ground.SiteYM;
                    if (strands.Length == 0 || Math.Max(Math.Abs(cx), Math.Abs(cy)) > _grid.HalfM - _grid.StepM)
                        continue;
                    var kind = map.WayAt(cell) == GroundWay.Bridge ? ColonyWayKind.Bridge : ColonyWayKind.Road;
                    foreach (var strand in strands)
                        // Every other point of a curve is enough for its bend.
                        for (int n = 0; n + 1 < strand.Length; n += 2)
                        {
                            Vector2 a = strand[n] - site, b = strand[Math.Min(n + 2, strand.Length - 1)] - site;
                            ends[a] = ends.GetValueOrDefault(a) + 1;
                            ends[b] = ends.GetValueOrDefault(b) + 1;
                            foreach (var (p, q) in Clip(a, b, kind == ColonyWayKind.Road && !ToBridge(a, b) ? inRing : roadBlocks))
                                if (Vector2.Distance(p, q) > 0.01f)
                                    roads.Add(new ColonyWay(p, q, kind));
                        }
                }
                ways.AddRange(roads);
                // The cut ends: where a road now stops that went on before (its own ends, at a dead end or the edge, are not).
                var left = new Dictionary<Vector2, int>();
                foreach (var w in roads)
                {
                    left[w.A] = left.GetValueOrDefault(w.A) + 1;
                    left[w.B] = left.GetValueOrDefault(w.B) + 1;
                }
                var loose = left.Where(e => e.Value == 1 && ends.GetValueOrDefault(e.Key) != 1).Select(e => e.Key).OrderBy(p => p.X).ThenBy(p => p.Y);
                foreach (var end in loose)
                    if (Link(end, kept, pads, null) is { } link)
                        ways.Add(link);

                // A moved facility that no street or road passes: a link from its nearest side to the nearest street.
                for (int l = 0; l < Pads.Length; l++)
                    for (int c = 0; c < Pads[l].Length; c++)
                    {
                        var pad = Pads[l][c];
                        if (!Moved[l][c] || ways.Any(w => Distance(w.A, w.B, pad) < streetHalf + 3))
                            continue;
                        var middle = new Vector2((float)pad.CentreX, (float)pad.CentreY);
                        var near = Nearest(middle, kept);
                        if (near == null)
                            continue;
                        var to = near.Value.At;
                        // From the middle of its side toward the street.
                        var from = Math.Abs(to.X - middle.X) * (pad.MaxY - pad.MinY) > Math.Abs(to.Y - middle.Y) * (pad.MaxX - pad.MinX)
                            ? new Vector2((float)(to.X > middle.X ? pad.MaxX : pad.MinX), middle.Y) : new Vector2(middle.X, (float)(to.Y > middle.Y ? pad.MaxY : pad.MinY));
                        if (Link(from, kept, pads, pad) is { } link)
                            ways.Add(link);
                    }
                return ways;
            }

            // A link from a place to the nearest street it reaches over dry ground and past no pad (but the one it leaves), or none.
            ColonyWay? Link(Vector2 from, List<ColonyWay> streets, List<Box> pads, Box? leaving)
            {
                var near = streets.Select(s => (At: Closest(from, s.A, s.B), s)).Select(t => (t.At, Off: Vector2.Distance(from, t.At)))
                    .Where(t => t.Off <= MaxLinkM).OrderBy(t => t.Off).Take(12);
                foreach (var (at, off) in near)
                {
                    if (off < 0.5f)
                        return null;
                    bool clear = true;
                    for (int i = 0; i <= (int)Math.Ceiling(off / 3) && clear; i++)
                    {
                        var p = Vector2.Lerp(from, at, i / (float)Math.Ceiling(off / 3));
                        clear = !Wet(p.X, p.Y) && pads.All(b => b == leaving || !b.Holds(p));
                    }
                    if (clear)
                        return new ColonyWay(from, at, ColonyWayKind.Link);
                }
                return null;
            }

            static (Vector2 At, float Off)? Nearest(Vector2 p, List<ColonyWay> ways)
                => ways.Count == 0 ? null : ways.Select(w => Closest(p, w.A, w.B)).Select(at => (at, Vector2.Distance(p, at))).MinBy(t => t.Item2);

            static Vector2 Closest(Vector2 p, Vector2 a, Vector2 b)
            {
                var ab = b - a;
                float t = ab.LengthSquared() < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
                return a + ab * t;
            }

            // The least distance from a stretch to a box (0 when it crosses it).
            static double Distance(Vector2 a, Vector2 b, Box box)
            {
                if (Clip(a, b, new List<Box> { box }).Sum(s => Vector2.Distance(s.A, s.B)) < Vector2.Distance(a, b) - 1e-3)
                    return 0;
                double best = double.PositiveInfinity;
                var middle = new Vector2((float)box.CentreX, (float)box.CentreY);
                for (int i = 0; i <= 8; i++)
                {
                    var p = Vector2.Lerp(a, b, i / 8f);
                    double dx = Math.Max(0, Math.Abs(p.X - middle.X) - (box.MaxX - box.MinX) / 2), dy = Math.Max(0, Math.Abs(p.Y - middle.Y) - (box.MaxY - box.MinY) / 2);
                    best = Math.Min(best, Math.Sqrt(dx * dx + dy * dy));
                }
                return best;
            }

            // The parts of a stretch over dry ground (looked at every 3 m).
            IEnumerable<(Vector2 A, Vector2 B)> Dry(IEnumerable<(Vector2 A, Vector2 B)> stretches)
            {
                foreach (var (a, b) in stretches)
                {
                    int n = Math.Max(1, (int)Math.Ceiling(Vector2.Distance(a, b) / 3));
                    int start = -1;
                    for (int i = 0; i <= n; i++)
                    {
                        var p = Vector2.Lerp(a, b, i / (float)n);
                        bool dry = !Wet(p.X, p.Y);
                        if (dry && start < 0)
                            start = i;
                        if ((!dry || i == n) && start >= 0)
                        {
                            int end = dry ? i : i - 1;
                            if (end > start)
                                yield return (Vector2.Lerp(a, b, start / (float)n), Vector2.Lerp(a, b, end / (float)n));
                            start = -1;
                        }
                    }
                }
            }
        }

        // The half width of the colony's streets: half the narrowest gap between its rows of lots, or between the lots of a row.
        static double StreetHalf(ColonyLayoutView layout)
        {
            var gaps = new List<double>();
            var bands = Bands(layout.Lots.Select(l => (l.MinY, l.MinY + l.WidthM)));
            for (int b = 1; b < bands.Count; b++)
                gaps.Add(bands[b].Lo - bands[b - 1].Hi);
            foreach (var band in bands)
            {
                var row = Bands(layout.Lots.Where(l => l.MinY >= band.Lo - 1e-6 && l.MinY + l.WidthM <= band.Hi + 1e-6).Select(l => (l.MinX, l.MinX + l.LengthM)));
                for (int g = 1; g < row.Count; g++)
                    gaps.Add(row[g].Lo - row[g - 1].Hi);
            }
            return Math.Clamp(gaps.Where(g => g > 0).DefaultIfEmpty(2 * RoadHalfM).Min() / 2, MinStreetHalfM, RoadHalfM);
        }

        // The stretches covered by any of some, joined where they overlap, from the lowest.
        static List<(double Lo, double Hi)> Bands(IEnumerable<(double Lo, double Hi)> spans)
        {
            var joined = new List<(double Lo, double Hi)>();
            foreach (var (lo, hi) in spans.Where(s => s.Hi > s.Lo).OrderBy(s => s.Lo))
                if (joined.Count > 0 && lo <= joined[^1].Hi + 1e-6)
                    joined[^1] = (joined[^1].Lo, Math.Max(joined[^1].Hi, hi));
                else
                    joined.Add((lo, hi));
            return joined;
        }

        // The parts of a stretch outside all of some boxes.
        static List<(Vector2 A, Vector2 B)> Clip(Vector2 a, Vector2 b, IReadOnlyList<Box> boxes)
        {
            // The stretch's share inside each box (Liang and Barsky), and what is left between them.
            var inside = new List<(float T0, float T1)>();
            var d = b - a;
            foreach (var box in boxes)
            {
                float t0 = 0, t1 = 1;
                bool Edge(float p, float q)
                {
                    if (Math.Abs(p) < 1e-9f)
                        return q > 0;
                    float r = q / p;
                    if (p < 0)
                        t0 = Math.Max(t0, r);
                    else
                        t1 = Math.Min(t1, r);
                    return t0 < t1;
                }
                if (Edge(-d.X, (float)(a.X - box.MinX)) && Edge(d.X, (float)(box.MaxX - a.X)) && Edge(-d.Y, (float)(a.Y - box.MinY)) && Edge(d.Y, (float)(box.MaxY - a.Y)))
                    inside.Add((t0, t1));
            }
            var left = new List<(Vector2 A, Vector2 B)>();
            float from = 0;
            foreach (var (t0, t1) in inside.OrderBy(s => s.T0))
            {
                if (t0 > from)
                    left.Add((from == 0 ? a : a + d * from, a + d * t0));
                from = Math.Max(from, t1);
            }
            if (from < 1)
                left.Add((from == 0 ? a : a + d * from, b));
            return left;
        }
    }
}
