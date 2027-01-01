using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>
    /// Packs a colony's plots along its streets. Every facility holds a plot of known size (<see cref="FacilityPlot"/>); a plot stands with its
    /// front on a street, at one of three places, whichever scores best: beside a street or regional road there is, beside a street made longer
    /// at its open end, or beside a new street off one there is. So every plot is on the road network by where it stands, the town is blocks of
    /// buildings facing their streets, and nothing placed ever moves.
    /// <para>The main street leaves the gate of the founding complex away from it (<see cref="LayMainStreet"/>), and the town grows round its
    /// middle (<see cref="ColonyComplexes.TownCentre"/>), behind the complex's anchor edge: small plots nearest, large ones (over
    /// <see cref="CorePlotM"/>) outside the core, kinds beside their own, on the levellest ground. Streets are straight, keep off steep ground
    /// and still water, and cross a river by a straight bridge.</para>
    /// </summary>
    public static class ColonyTown
    {
        public const double StreetWidthM = 8;

        /// <summary>Between a street's edge and the plots along it, metres.</summary>
        public const double VergeM = 3;

        /// <summary>Steepest a street climbs, rise over run; roads are graded, so it is the ground's own fall over <see cref="SampleM"/> twice.</summary>
        public const double StreetSlopeLimit = 0.15;

        /// <summary>How far the main street runs from the gate when the ground lets it, and the least that is worth laying.</summary>
        public const double MainStreetM = 600, MinMainStreetM = 80;

        /// <summary>A plot longer than this stays out of the town's core, <see cref="CoreM"/> round its middle.</summary>
        public const double CorePlotM = 135, CoreM = 300;

        const double SampleM = 10;
        /// <summary>Steps along a street between the places tried for a plot, and for a side street.</summary>
        const double FrontStepM = 8, BranchStepM = 32;
        /// <summary>Between the openings a road keeps on both its sides for side streets, and how far back from it they are kept.</summary>
        const double BlockM = 160, OpeningM = 90;
        /// <summary>What closing an opening costs in the score, and what a side street off one that is not at an opening does.</summary>
        const double ClosingCost = 150, OffBlockCost = 40;
        /// <summary>How far a main street may still be on the embankment of the complex it leaves: a ramp there, <see cref="RampSlopeLimit"/> steep at most.</summary>
        const double RampM = 80, RampSlopeLimit = 0.25;
        /// <summary>Ground between a new street and any other road beside it.</summary>
        const double StreetGapM = 25;
        /// <summary>What a new street costs in the score, and by its metre; what a metre of fall across a plot costs; and what a neighbour of its kind is worth.</summary>
        const double StreetCost = 60, StreetMetreCost = 0.25, FallCost = 6, KinWorth = 80, KinM = 300;

        /// <summary>How many places for a street of its own are tried for a road to the network.</summary>
        const int NewStreetTries = 12;
        /// <summary>How far one of those is from the next, metres: ground that is cut off is cut off all round.</summary>
        const double NewStreetApartM = 400;

        internal enum Manner : byte { Beside, Longer, Branch }

        /// <summary>A place to try: at <paramref name="T"/> along a stretch of road, on one of its sides, or on a street made there.</summary>
        internal readonly record struct Place(int Stretch, double T, sbyte Side, Manner Manner, sbyte Flank, double Turn, double On);

        /// <summary>One straight piece of a road that plots may front.</summary>
        /// <param name="Before">How far along its road it starts.</param>
        internal sealed record Stretch(ColonyLayoutRoad Road, Vec2 A, Vec2 Along, double Length, double Before, bool Last)
        {
            public Vec2 Left { get; } = new(-Along.Y, Along.X);
            /// <summary>Whether the ground at its middle is steep enough for turned side streets; worked out once.</summary>
            public bool? Steep;
            /// <summary>Goes up whenever a place beside it stops being open.</summary>
            public int Version;
            /// <summary>For each plot size, the places on it and their cost, with the <see cref="Version"/> they were found at.</summary>
            public readonly Dictionary<FacilityPlot, (int Version, List<(Place Place, double Cost)> Places)> Candidates = new();
            /// <summary>Every <see cref="FrontStepM"/> along it, whether the ground beside it is still open, on the left and on the right.</summary>
            public bool[] OpenLeft = Array.Empty<bool>(), OpenRight = Array.Empty<bool>();
        }

        /// <summary>
        /// What a town's roads have left to build on, kept with the layout between placements and only added to, so a place taken once is never tried
        /// again. Worked out anew when the layout was changed by anything else.
        /// </summary>
        internal sealed class Frontage
        {
            readonly ColonyLayoutDB _layout;
            public readonly ColonyPlacement.Occupancy Occupancy;
            internal readonly List<Stretch> Stretches = new();
            /// <summary>The strips kept open along the roads for side streets: every <see cref="BlockM"/>, on both sides, where the ground is still clear.</summary>
            internal readonly List<RotatedRect> Openings = new();
            /// <summary>The sizes no place was found for since the last street was laid; one no smaller finds none either.</summary>
            internal readonly List<FacilityPlot> Refused = new();
            /// <summary>For each size, the places it did not fit: nothing placed ever goes, so it never will.</summary>
            internal readonly Dictionary<FacilityPlot, HashSet<Place>> Unfit = new();
            /// <summary>The layout revision it stands for.</summary>
            public int Revision;

            public Frontage(ColonyLayoutDB layout)
            {
                _layout = layout;
                Occupancy = new ColonyPlacement.Occupancy(layout);
                foreach (var road in layout.Roads.Where(Fronted))
                    Front(road, 1);
                Revision = layout.LayoutRevision;
            }

            /// <summary>Adds a road's stretches from one of its points on.</summary>
            void Front(ColonyLayoutRoad road, int first)
            {
                double before = 0;
                for (int i = 1; i < road.Points.Count; i++)
                {
                    var a = road.Points[i - 1];
                    var d = road.Points[i] - a;
                    double length = d.Length;
                    before += length;
                    if (i < first || length < 1 || road.Bridges.Any(b => Same(b, a, road.Points[i])))
                        continue;
                    var stretch = new Stretch(road, a, d * (1 / length), length, before - length, i == road.Points.Count - 1);
                    int n = (int)(length / FrontStepM) + 1;
                    stretch.OpenLeft = Enumerable.Range(0, n).Select(k => Open(Door(stretch, k, 1))).ToArray();
                    stretch.OpenRight = Enumerable.Range(0, n).Select(k => Open(Door(stretch, k, -1))).ToArray();
                    Stretches.Add(stretch);
                    for (double t = NextOpening(stretch); t <= length; t += BlockM)
                        foreach (int side in new[] { 1, -1 })
                        {
                            var way = stretch.Left * side;
                            var strip = new RotatedRect(stretch.A + stretch.Along * t + way * ((road.WidthM + 2 + OpeningM) / 2), OpeningM, StreetWidthM + 2 * VergeM, Math.Atan2(way.Y, way.X));
                            if (Occupancy.Free(strip.Corners()) && _layout.Terrain.CellsUnder(strip.Corners()).All(c => _layout.Terrain.Water[c] == TerrainWater.None))
                                Openings.Add(strip);
                        }
                }
            }

            /// <summary>Just inside the front of a plot at a place along a stretch.</summary>
            static Vec2 Door(Stretch s, int k, int side) => s.A + s.Along * (k * FrontStepM) + s.Left * (side * (s.Road.WidthM / 2 + VergeM + 1));

            bool Open(Vec2 door)
            {
                var terrain = _layout.Terrain;
                int cell = terrain.CellAt(door);
                return cell >= 0 && terrain.Water[cell] == TerrainWater.None && terrain.SteepnessAt(cell) <= ColonyTerrain.BuildingSlopeLimit
                    && Occupancy.Free(new RotatedRect(door, 0.5, 0.5, 0).Corners());
            }

            /// <summary>How many openings a plot would close.</summary>
            public int Closed(RotatedRect plot)
            {
                double reach = (plot.Length + plot.Width + OpeningM + StreetWidthM + 2 * VergeM) / 2;
                return Openings.Count(o => (o.Centre - plot.Centre).Length < reach && plot.Overlaps(o));
            }

            /// <summary>A plot was laid: no place in it, or in the gap round it, is open any more.</summary>
            public void Add(RotatedRect plot)
            {
                Occupancy.Add(plot.Corners());
                Openings.RemoveAll(plot.Overlaps);
                var taken = plot.Expanded(ColonyPlacement.LotGapM - 0.5);
                double reach = (taken.Length + taken.Width) / 2;
                foreach (var s in Stretches)
                {
                    var to = taken.Centre - s.A;
                    double at = Dot(to, s.Along);
                    if (Math.Abs(Dot(to, s.Left)) > reach + 20 || at < -reach || at > s.Length + reach)
                        continue;
                    for (int k = Math.Max(0, (int)((at - reach) / FrontStepM)); k < s.OpenLeft.Length && k * FrontStepM <= at + reach; k++)
                    {
                        bool left = s.OpenLeft[k], right = s.OpenRight[k];
                        s.OpenLeft[k] &= !taken.Contains(Door(s, k, 1));
                        s.OpenRight[k] &= !taken.Contains(Door(s, k, -1));
                        if (left != s.OpenLeft[k] || right != s.OpenRight[k])
                            s.Version++;
                    }
                }
            }

            /// <summary>A street was laid, or made longer from one of its points on.</summary>
            public void Add(ColonyLayoutRoad street, int first)
            {
                // A new road can close a street's open end, which decides its Longer places.
                foreach (var s in Stretches)
                    if (s.Last)
                        s.Version++;
                Occupancy.Add(street, first);
                Refused.Clear();
                for (int i = first; i < street.Points.Count; i++)
                {
                    var d = street.Points[i] - street.Points[i - 1];
                    var band = new RotatedRect((street.Points[i] + street.Points[i - 1]) * 0.5, d.Length, street.WidthM, Math.Atan2(d.Y, d.X));
                    foreach (var s in Stretches)
                        for (int k = 0; k < s.OpenLeft.Length; k++)
                        {
                            bool left = s.OpenLeft[k], right = s.OpenRight[k];
                            s.OpenLeft[k] &= !band.Contains(Door(s, k, 1));
                            s.OpenRight[k] &= !band.Contains(Door(s, k, -1));
                            if (left != s.OpenLeft[k] || right != s.OpenRight[k])
                                s.Version++;
                        }
                    Openings.RemoveAll(o => band.Contains(o.Centre));
                }
                Front(street, first);
            }
        }

        /// <summary>
        /// The best plot for one facility on the town's streets, claimed for it; the street it needs is laid with it. Null, with the reason, when
        /// there is none; nothing changes then.
        /// </summary>
        public static ColonyPlot? PlaceOnStreet(ColonyLayoutDB layout, string kind, FacilityPlot size, out string? reason)
        {
            reason = null;
            var port = layout.Complexes.FirstOrDefault(c => c.Founding);
            if (!layout.Roads.Any(Fronted) && !LayNewStreet(layout, new ColonyPlacement.Occupancy(layout), size))
            {
                reason = NoRoom;
                return null;
            }
            if (layout.Frontage?.Revision != layout.LayoutRevision)
                layout.Frontage = new Frontage(layout);
            var frontage = layout.Frontage;
            if (frontage.Refused.Any(f => f.LengthM <= size.LengthM && f.WidthM <= size.WidthM))
            {
                reason = NoRoom;
                return null;
            }
            // The town keeps behind the founding complex's anchor edge, so it never rings the complex; past it only when nothing fits there.
            foreach (bool behind in port == null ? new[] { false } : new[] { true, false })
            {
                var outward = port == null ? new Vec2(0, 0) : ColonyComplexes.Outward(port.Transform);
                double anchor = behind ? Dot(port!.Transform.OriginM, outward) : double.PositiveInfinity;
                if (!frontage.Unfit.TryGetValue(size, out var unfit))
                    frontage.Unfit[size] = unfit = new HashSet<Place>();
                (Place Place, RotatedRect Rect, NewStreet? Street, double Score)? best = null;
                var town = new Town(layout, kind, size, outward, anchor);
                // The roads nearest the middle first, until none left can have a better place; the places on each in order of their score without the
                // ground's fall and the openings they close, which only add to it.
                foreach (var (index, least) in frontage.Stretches.Select((s, n) => (n, Least: town.Least(s))).OrderBy(s => s.Least))
                {
                    if (best is { } sofar && least >= sofar.Score)
                        break;
                    var places = Places(layout, frontage, index, unfit, town);
                    while (places.TryDequeue(out var place, out double known) && (best == null || known < best.Value.Score))
                    {
                        var stretch = frontage.Stretches[place.Stretch];
                        var (rect, from, way, length) = PlotAt(stretch, place, size);
                        if (!frontage.Occupancy.Fits(rect, out double fall))
                        {
                            unfit.Add(place);
                            continue;
                        }
                        double score = known + FallCost * fall + ClosingCost * frontage.Closed(rect);
                        if (best != null && score >= best.Value.Score)
                            continue;
                        NewStreet? street = null;
                        if (place.Manner != Manner.Beside)
                        {
                            street = StreetFrom(layout, frontage.Occupancy, from, way, length, stretch.Road);
                            if (street == null)
                            {
                                unfit.Add(place);
                                continue;
                            }
                        }
                        best = (place, rect, street, score);
                    }
                }
                if (best is not { } chosen)
                    continue;
                layout.AllocationCounter++;
                var plot = new ColonyPlot { Id = $"plot-{layout.AllocationCounter}", Role = kind, Envelope = chosen.Rect };
                layout.Plots.Add(plot);
                frontage.Add(chosen.Rect);
                if (chosen.Street is { } laid)
                {
                    var (street, first) = Lay(layout, laid, chosen.Place.Manner == Manner.Longer ? frontage.Stretches[chosen.Place.Stretch].Road : null);
                    frontage.Add(street, first);
                }
                return plot;
            }
            int roadsBefore = layout.Roads.Count;
            var lengthsBefore = layout.Roads.Select(r => r.Points.Count).ToList();
            if (LayNewStreet(layout, frontage.Occupancy, size))
            {
                // The frontage takes in the new street and its road itself, as a rebuild would, instead of being made again.
                if (frontage.Revision == layout.LayoutRevision - 1)
                {
                    for (int i = 0; i < layout.Roads.Count; i++)
                    {
                        var road = layout.Roads[i];
                        if (i >= roadsBefore)
                            frontage.Add(road, 1);
                        else if (road.Points.Count > lengthsBefore[i])
                            frontage.Add(road, lengthsBefore[i]);
                    }
                    frontage.Unfit.Clear();
                    frontage.Revision = layout.LayoutRevision;
                }
                return PlaceOnStreet(layout, kind, size, out reason);
            }
            frontage.Refused.Add(size);
            reason = NoRoom;
            return null;
        }

        const string NoRoom = "No room for this facility: no dry, gentle ground beside a street is left clear of other plots, reservations and roads.";

        static bool Fronted(ColonyLayoutRoad road) => road.Kind is LayoutRoadKind.Local or LayoutRoadKind.Main or LayoutRoadKind.Regional;

        static bool Same(ColonyBridge b, Vec2 p, Vec2 q)
            => (b.FromM - p).Length < 0.01 && (b.ToM - q).Length < 0.01 || (b.FromM - q).Length < 0.01 && (b.ToM - p).Length < 0.01;

        /// <summary>The first opening of a road on one of its stretches, along the stretch.</summary>
        static double NextOpening(Stretch s) => (Math.Ceiling(s.Before / BlockM - 0.5 - 1e-9) + 0.5) * BlockM - s.Before;

        /// <summary>What one plot wants of its place: near the town's middle, or outside its core for a large one, beside its own kind, and none of it further out than the anchor.</summary>
        sealed class Town
        {
            public readonly FacilityPlot Size;
            readonly Vec2 _middle, _outward;
            readonly double _anchor, _core;
            readonly List<Vec2> _kin;

            public Town(ColonyLayoutDB layout, string kind, FacilityPlot size, Vec2 outward, double anchor)
            {
                (Size, _outward, _anchor) = (size, outward, anchor);
                _middle = ColonyComplexes.TownCentre(layout);
                _kin = layout.Plots.Where(p => p.ComplexId == null && p.Role == kind).Select(p => p.Envelope.Centre).ToList();
                double longest = Math.Max(size.LengthM, size.WidthM);
                _core = longest > CorePlotM ? CoreM + longest / 2 : 0;
            }

            /// <summary>The score of a plot there, without what it costs: lower is better. Null when it is too far out.</summary>
            public double? Score(RotatedRect rect)
            {
                if (Dot(rect.Centre, _outward) + (Math.Abs(Dot(rect.Along, _outward)) * rect.Length + Math.Abs(Dot(rect.Across, _outward)) * rect.Width) / 2 > _anchor)
                    return null;
                double from = (rect.Centre - _middle).Length;
                // A large plot short of the core's edge is as good as one as far past it.
                double score = Math.Max(from, 2 * _core - from);
                foreach (var other in _kin)
                    if ((other - rect.Centre).Length < KinM + Size.LengthM / 2)
                        return score - KinWorth;
                return score;
            }

            /// <summary>No plot on a stretch or on a street off it scores less than this.</summary>
            public double Least(Stretch s)
            {
                double along = Math.Clamp(Dot(_middle - s.A, s.Along), 0, s.Length);
                double reach = Size.LengthM + Size.WidthM * 1.5 + Reaches[^1] + 40;
                return Math.Max((s.A + s.Along * along - _middle).Length - reach, _core) - KinWorth;
            }
        }

        /// <summary>How far in behind the plots along a road the first plot of a side street may stand, metres.</summary>
        static readonly double[] Reaches = { 0, 50, 100, 180 };

        /// <summary>Every place to try on one stretch of road, by its score with the street it needs.</summary>
        static PriorityQueue<Place, double> Places(ColonyLayoutDB layout, Frontage frontage, int i, HashSet<Place> unfit, Town town)
        {
            var size = town.Size;
            var s = frontage.Stretches[i];
            if (!s.Candidates.TryGetValue(size, out var cached) || cached.Version != s.Version)
            {
                cached = (s.Version, Candidates(layout, s, i, size));
                s.Candidates[size] = cached;
            }
            var places = new List<(Place, double)>(cached.Places.Count);
            foreach (var (place, cost) in cached.Places)
                Add(place, cost);
            return new PriorityQueue<Place, double>(places);

            void Add(Place place, double cost)
            {
                if (unfit.Contains(place))
                    return;
                var (rect, _, _, length) = PlotAt(s, place, size);
                if (town.Score(rect) is { } score)
                    places.Add((place, score + cost + (place.Manner == Manner.Beside ? 0 : StreetMetreCost * length)));
            }
        }

        /// <summary>Every place on one stretch that the ground beside it leaves open, with what its street costs, before scoring.</summary>
        static List<(Place Place, double Cost)> Candidates(ColonyLayoutDB layout, Stretch s, int i, FacilityPlot size)
        {
            var places = new List<(Place, double)>();
            // How many steps either way of its entrance a plot's front takes.
            int half = (int)((size.LengthM / 2 - 1) / FrontStepM);
            for (int sideIndex = 0; sideIndex < 2; sideIndex++)
            {
                sbyte side = sideIndex == 0 ? (sbyte)1 : (sbyte)-1;
                var open = side > 0 ? s.OpenLeft : s.OpenRight;
                // The last place along it that is taken, and the next one.
                int taken = -1000, next = Array.IndexOf(open, false);
                for (int k = 0; k < open.Length; k++)
                {
                    if (!open[k])
                    {
                        taken = k;
                        next = Array.IndexOf(open, false, k + 1);
                    }
                    else if (k - taken > half && (next < 0 || next - k > half))
                        Add(new Place(i, k * FrontStepM, side, Manner.Beside, side, 0, 0), 0);
                }
                if (s.Last && s.Road.Kind != LayoutRoadKind.Regional && OpenEnd(layout, s.Road))
                    for (int onIndex = 0; onIndex < 3; onIndex++)
                    {
                        double on = onIndex == 0 ? 0 : onIndex == 1 ? size.LengthM / 4 : size.LengthM / 2 + 1;
                        Add(new Place(i, s.Length, side, Manner.Longer, side, 0, on), StreetCost / 2);
                    }
                bool steep = s.Steep ??= layout.Terrain.GradientAt(s.A + s.Along * (s.Length / 2)).Length > 0.04;
                // The places step from an opening to the next, so a side street is at one where it can be. One at an opening may also reach in
                // behind the plots along this road.
                double opening = NextOpening(s);
                for (double t = opening % BranchStepM; t <= s.Length; t += BranchStepM)
                {
                    if (!open[Math.Clamp((int)Math.Round(t / FrontStepM), 0, open.Length - 1)])
                        continue;
                    bool at = Math.Abs(Math.IEEERemainder(t - opening, BlockM)) < 1;
                    for (int flankIndex = 0; flankIndex < 2; flankIndex++)
                    {
                        sbyte flank = flankIndex == 0 ? (sbyte)1 : (sbyte)-1;
                        for (int turnIndex = 0; turnIndex < (steep ? 3 : 1); turnIndex++)
                        {
                            double turn = turnIndex == 0 ? 0 : turnIndex == 1 ? 0.45 : -0.45;
                            for (int onIndex = 0; onIndex < (at && turn == 0 ? Reaches.Length : 1); onIndex++)
                            {
                                double on = Reaches[onIndex];
                                Add(new Place(i, t, side, Manner.Branch, flank, turn, on), StreetCost + (turn != 0 ? 20 : 0) + (at ? 0 : OffBlockCost));
                            }
                        }
                    }
                }
            }

            void Add(Place place, double cost) => places.Add((place, cost));
            return places;
        }

        /// <summary>Whether a street's end meets no other road, so it may be made longer.</summary>
        static bool OpenEnd(ColonyLayoutDB layout, ColonyLayoutRoad street)
            => !layout.Roads.Any(r => r != street && r.Points.Count > 1 && ColonyPlacement.DistanceTo(r, street.Points[^1]) < (r.WidthM + street.WidthM) / 2 + 1);

        /// <summary>A place's plot, and for one on a new piece of street where that starts, which way it runs and how far.</summary>
        static (RotatedRect Rect, Vec2 From, Vec2 Way, double Length) PlotAt(Stretch stretch, Place place, FacilityPlot size)
        {
            double half = stretch.Road.WidthM / 2, front = size.LengthM / 2;
            // Past the plot's entrance the street runs on along the rest of its front, but no further than makes a street.
            double past = Math.Min(front, 40);
            var from = stretch.A + stretch.Along * place.T;
            var way = stretch.Along;
            double at = place.On;
            if (place.Manner == Manner.Branch)
            {
                way = Turned(stretch.Left * place.Side, place.Turn);
                at += half + ColonyPlacement.LotGapM + front + size.WidthM * Math.Abs(Math.Tan(place.Turn));
                half = StreetWidthM / 2;
            }
            var back = new Vec2(-way.Y, way.X) * place.Flank;
            var rect = new RotatedRect(from + way * at + back * (half + VergeM + size.WidthM / 2), size.LengthM, size.WidthM, Math.Atan2(back.Y, back.X) - Math.PI / 2);
            return (rect, from, way, at + past);
        }

        static Vec2 Turned(Vec2 v, double angle) => angle == 0 ? v : new(v.X * Math.Cos(angle) - v.Y * Math.Sin(angle), v.X * Math.Sin(angle) + v.Y * Math.Cos(angle));

        // ----- streets -----

        sealed record NewStreet(List<Vec2> Points, List<ColonyBridge> Bridges);

        /// <summary>Adds a new street, or its points to the one it makes longer; the road, and the first of its points that is new.</summary>
        static (ColonyLayoutRoad Road, int First) Lay(ColonyLayoutDB layout, NewStreet street, ColonyLayoutRoad? longer)
        {
            if (longer != null)
            {
                int first = longer.Points.Count;
                longer.Points.AddRange(street.Points.Skip(1));
                longer.Bridges.AddRange(street.Bridges);
                return (longer, first);
            }
            var road = new ColonyLayoutRoad { Id = $"road-{layout.AllocationCounter}", Kind = LayoutRoadKind.Local, WidthM = StreetWidthM, Points = street.Points, Bridges = street.Bridges };
            layout.Roads.Add(road);
            return (road, 1);
        }

        /// <summary>
        /// A straight street from a road's middle line or a street's open end, or null when its ground is not clear: it keeps off every plot and
        /// reservation, off steep ground and still water, and <see cref="StreetGapM"/> from every other road than <paramref name="off"/>. A river
        /// on its way is bridged. One that ends just short of another road runs on to it.
        /// </summary>
        static NewStreet? StreetFrom(ColonyLayoutDB layout, ColonyPlacement.Occupancy occupancy, Vec2 from, Vec2 way, double length, ColonyLayoutRoad? off)
        {
            if (Straight(layout, occupancy, from, way, length, off, StreetGapM) is not { } street)
                return null;
            if (NextRoad(layout, from + way * (length + 1), way, 80, off) is { } ahead && Straight(layout, occupancy, from, way, length + 1 + ahead, off, -1) is { } joined)
                return joined;
            return street;
        }

        /// <param name="gap">Ground kept from other roads; below zero they may be run into.</param>
        /// <param name="ramp">How far from its start it may be on an embankment, steeper than a street is elsewhere.</param>
        static NewStreet? Straight(ColonyLayoutDB layout, ColonyPlacement.Occupancy occupancy, Vec2 from, Vec2 way, double length, ColonyLayoutRoad? off, double gap, double ramp = 0)
        {
            var terrain = layout.Terrain;
            var end = from + way * length;
            var area = terrain.BuildableArea;
            if (end.X < area.MinX || end.X > area.MaxX || end.Y < area.MinY || end.Y > area.MaxY)
                return null;
            double heading = Math.Atan2(way.Y, way.X);
            var band = new RotatedRect((from + end) * 0.5, length, StreetWidthM + 2, heading);
            if (!occupancy.Free(band.Corners()) || gap >= 0 && occupancy.Crossed(band.Expanded(gap).Corners(), off))
                return null;
            if (terrain.CellsUnder(band.Corners()).Any(c => terrain.Water[c] is not (TerrainWater.None or TerrainWater.River)))
                return null;
            var points = new List<Vec2> { from };
            var bridges = new List<ColonyBridge>();
            int n = Math.Max(1, (int)Math.Ceiling(length / SampleM));
            Vec2 At(int i) => from + way * (length * i / n);
            bool Wet(int i) => terrain.WaterAt(At(i)) != TerrainWater.None;
            if (Wet(0) || Wet(n))
                return null;
            int up = (int)Math.Min(n, ramp / SampleM);
            if (Math.Abs(terrain.HeightAt(At(up)) - terrain.HeightAt(from)) > RampSlopeLimit * (At(up) - from).Length)
                return null;
            for (int i = 1; i <= n; i++)
            {
                if (!Wet(i))
                {
                    if (i >= up + 2 && !Wet(i - 1) && !Wet(i - 2) && Math.Abs(terrain.HeightAt(At(i)) - terrain.HeightAt(At(i - 2))) > StreetSlopeLimit * (At(i) - At(i - 2)).Length)
                        return null;
                    continue;
                }
                int bank = i - 1;
                while (Wet(i))
                    i++;
                if ((At(i) - At(bank)).Length > ColonyPlacement.MaxBridgeM)
                    return null;
                if (bank > 0)
                    points.Add(At(bank));
                points.Add(At(i));
                bridges.Add(new ColonyBridge(At(bank), At(i)));
            }
            if ((points[^1] - end).Length > 0.01)
                points.Add(end);
            return new NewStreet(points, bridges);
        }

        /// <summary>How far ahead of a place the next road's middle line is, if one is within reach.</summary>
        static double? NextRoad(ColonyLayoutDB layout, Vec2 from, Vec2 way, double reach, ColonyLayoutRoad? off)
        {
            double? nearest = null;
            foreach (var road in layout.Roads.Where(r => r != off && Fronted(r)))
                for (int i = 1; i < road.Points.Count; i++)
                {
                    Vec2 a = road.Points[i - 1], d = road.Points[i] - a;
                    double turn = Vec2.Cross(way, d);
                    // One it would run along is not one it meets.
                    if (Math.Abs(turn) < 0.5 * d.Length || road.Bridges.Any(b => Same(b, a, road.Points[i])))
                        continue;
                    double along = Vec2.Cross(a - from, d) / turn, on = Vec2.Cross(a - from, way) / turn;
                    if (along >= 0 && along <= Math.Min(reach, nearest ?? reach) && on >= 0 && on <= 1)
                        nearest = along;
                }
            return nearest;
        }

        /// <summary>
        /// The main street: from a complex's gate away from it, straight, as far as the ground lets it up to <see cref="MainStreetM"/>, and on from
        /// its end to the regional roads when it meets none. False when the ground at the gate takes none.
        /// </summary>
        public static bool LayMainStreet(ColonyLayoutDB layout, string id, Vec2 gate, Vec2 way)
        {
            var occupancy = new ColonyPlacement.Occupancy(layout);
            for (double length = MainStreetM; length >= MinMainStreetM; length -= 40)
                foreach (double turn in new[] { 0, 0.26, -0.26, 0.52, -0.52 })
                {
                    if (Straight(layout, occupancy, gate, Turned(way, turn), length, null, -1, RampM) is not { } street)
                        continue;
                    var road = new ColonyLayoutRoad { Id = id, Kind = LayoutRoadKind.Main, WidthM = StreetWidthM + 2, Points = street.Points, Bridges = street.Bridges };
                    bool met = layout.Roads.Where(Fronted).Any(r => r.Points.Zip(r.Points.Skip(1)).Any(s => street.Points.Zip(street.Points.Skip(1)).Any(m => ColonyGeometry.SegmentsCross(s.First, s.Second, m.First, m.Second))));
                    if (!met && layout.Roads.Any(Fronted) && ColonyPlacement.RoadOn(layout, street.Points[^1], Turned(way, turn)) is { } on)
                    {
                        on.Id = id + "-on";
                        layout.Roads.Add(on);
                    }
                    layout.Roads.Add(road);
                    layout.LayoutRevision++;
                    return true;
                }
            return false;
        }

        /// <summary>
        /// A street of its own for a plot no street has room for, on the nearest clear ground to the town's middle, along the contour where it slopes,
        /// joined to the network by a road; the first street of a colony that has no road. The town grows on from it. False when there is no such ground.
        /// </summary>
        static bool LayNewStreet(ColonyLayoutDB layout, ColonyPlacement.Occupancy occupancy, FacilityPlot size)
        {
            double length = Math.Min(size.LengthM + 20, 200);
            bool network = layout.Roads.Any(Fronted);
            var tried = new List<Vec2>();
            var search = new ColonyPlacement.RoadSearch(layout);
            foreach (var rect in ColonyPlacement.Candidates(layout, new FacilityFootprint(length, size.WidthM, 1)))
            {
                if (tried.Any(p => (p - rect.Centre).Length < NewStreetApartM))
                    continue;
                // The street runs along the front of its first plot.
                var plot = rect with { Length = size.LengthM };
                if (!occupancy.Fits(plot))
                    continue;
                var from = FacilityPlot.Entrance(plot) - rect.Across * (StreetWidthM / 2 + VergeM) - rect.Along * (length / 2);
                if (Straight(layout, occupancy, from, rect.Along, length, null, StreetGapM) is not { Bridges.Count: 0 } street)
                    continue;
                ColonyLayoutRoad? on = null;
                if (network)
                {
                    if (tried.Count == NewStreetTries)
                        return false;
                    tried.Add(rect.Centre);
                    on = search.RoadOn(from, rect.Along * -1);
                    if (on == null || on.Points.Zip(on.Points.Skip(1)).Any(s => ColonyGeometry.SegmentHitsPolygon(s.First, s.Second, plot.Corners())))
                        continue;
                }
                layout.AllocationCounter++;
                Lay(layout, street, null);
                if (on != null)
                {
                    on.Id = $"road-{layout.AllocationCounter}-on";
                    layout.Roads.Add(on);
                }
                layout.LayoutRevision++;
                return true;
            }
            return false;
        }

        static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;
    }
}
