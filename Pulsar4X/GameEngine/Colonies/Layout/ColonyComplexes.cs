using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>
    /// Reserves facility complexes (<see cref="FacilityComplexBlueprint"/>) on a colony's saved layout and keeps their plots through their life:
    /// reserved, claimed by a queued build, built on, freed. Every change happens on the layout in the simulation; views only read it.
    /// <para>A complex is one large footprint, placed as a unit at the colony's edge with its outward side (+Y of its own frame) facing open country,
    /// trying 16 headings and the mirrored arrangement in a fixed order; its ground is graded to one level, and the town grows away from it in the
    /// other three directions (<see cref="ColonyTown"/>). Beyond its outward edge a growth corridor is kept free; an upgrade past the reserved tier
    /// grows its envelope outward into it from the fixed anchor edge (the town side), so nothing built moves. The Spaceport Complex has its shipyards
    /// on the town side, then the spaceport, and its runway and airfield on the outward side, so the approach zones lie out in open country; a
    /// growing spaceport pushes the runway (with its approach zones and taxiway) and an empty airfield envelope outward, unless a built airfield
    /// uses the runway.</para>
    /// </summary>
    public static class ColonyComplexes
    {
        public const int Headings = 16;

        /// <summary>Ground kept between a new complex and what stands already, metres.</summary>
        public const double EdgeGapM = 60;

        public const string RunwayRole = "runway";

        /// <summary>
        /// Ground kept between the colony's middle and a complex's anchor edge, metres, for the town core: the founding spaceport complex, placed
        /// before anything else, stands at the colony's edge and the town grows on the other side of it.
        /// </summary>
        public const double TownCoreM = 250;

        /// <summary>How many times, and how far each time, a complex that fits nowhere at the colony's edge is tried further out, metres.</summary>
        public const int EdgeSteps = 4;
        public const double EdgeStepM = 250;

        /// <summary>Ground kept round a complex's reserved boundary, clear of other plots and roads, metres: room for its gate road.</summary>
        public const double BoundaryGapM = 20;

        /// <summary>The middle the town grows round: on the main street, <see cref="TownCoreM"/> and a hundred metres from the founding complex's gate side. The colony's site without one.</summary>
        public static Vec2 TownCentre(ColonyLayoutDB layout)
        {
            var port = layout.Complexes.FirstOrDefault(c => c.Founding);
            return port == null ? new Vec2(0, 0) : port.Transform.OriginM - Outward(port.Transform) * (TownCoreM + 100);
        }

        // ----- mod validation -----

        /// <summary>Every problem with the complexes of a store: a template id or kind matched by two members, or an envelope smaller than its declared maximum.</summary>
        public static List<string> Validate(ModDataStore data)
        {
            var errors = new List<string>();
            // A template or kind belongs to one complex type: Claim takes the first that matches, so a second would never get it.
            var owners = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var bp in data.FacilityComplexes.Values.OrderBy(b => b.UniqueID, StringComparer.Ordinal))
                foreach (var key in bp.Full.Members.SelectMany(m => m.TemplateIds.Select(id => $"template '{id}'")
                             .Concat(m.Kind.Length > 0 ? new[] { $"kind '{m.Kind}'" } : Array.Empty<string>())).Distinct())
                    if (!owners.TryAdd(key, bp.UniqueID))
                        errors.Add($"{key} is a member of both '{owners[key]}' and '{bp.UniqueID}'.");
            foreach (var bp in data.FacilityComplexes.Values.OrderBy(b => b.UniqueID, StringComparer.Ordinal))
                foreach (var variant in VariantsOf(bp))
                {
                    var templates = new Dictionary<string, string>(StringComparer.Ordinal);
                    var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var member in variant.Members)
                    {
                        foreach (var id in member.TemplateIds)
                            if (!templates.TryAdd(id, member.Role))
                                errors.Add($"{bp.UniqueID} ({variant.Name}): template '{id}' matches both '{templates[id]}' and '{member.Role}'.");
                        if (member.Kind.Length > 0 && !kinds.TryAdd(member.Kind, member.Role))
                            errors.Add($"{bp.UniqueID} ({variant.Name}): kind '{member.Kind}' matches both '{kinds[member.Kind]}' and '{member.Role}'.");
                        foreach (var e in member.Envelopes)
                            if (e.Length + 1e-9 < member.MaxLengthM || e.Width + 1e-9 < member.MaxWidthM)
                                errors.Add($"{bp.UniqueID} ({variant.Name}): an envelope of '{member.Role}' ({e.Length} x {e.Width} m) is smaller than its largest facility ({member.MaxLengthM} x {member.MaxWidthM} m).");
                        foreach (var id in member.TemplateIds.Where(id => !data.ComponentTemplates.ContainsKey(id) && data.ComponentTemplates.Count > 0))
                            errors.Add($"{bp.UniqueID} ({variant.Name}): '{member.Role}' names template '{id}', which is not loaded.");
                    }
                }
            return errors;
        }

        /// <summary>
        /// Whether a design's footprint fits the reserved tier of its member, for mod validation against <see cref="FacilityFootprints"/>:
        /// null when it fits or no member takes it, else the reason.
        /// </summary>
        public static string? CheckReservedSize(FacilityComplexBlueprint bp, string templateId, string kind, FacilityFootprint footprint)
        {
            var member = MemberFor(bp.Full, templateId, kind);
            if (member == null)
                return null;
            return Fits(footprint, member.MaxLengthM, member.MaxWidthM) ? null
                : $"{bp.UniqueID}: '{templateId}' is {footprint.LengthM:0} x {footprint.WidthM:0} m, larger than the {member.MaxLengthM:0} x {member.MaxWidthM:0} m reserved for '{member.Role}'.";
        }

        static IEnumerable<FacilityComplexBlueprint.VariantBlueprint> VariantsOf(FacilityComplexBlueprint bp)
            => bp.Compact == null ? new[] { bp.Full } : new[] { bp.Full, bp.Compact };

        /// <summary>The member a facility fills: by template id first, else by kind.</summary>
        public static FacilityComplexBlueprint.MemberBlueprint? MemberFor(FacilityComplexBlueprint.VariantBlueprint variant, string templateId, string kind)
            => variant.Members.FirstOrDefault(m => m.TemplateIds.Contains(templateId))
               ?? variant.Members.FirstOrDefault(m => m.Kind.Length > 0 && m.Kind == kind);

        static bool Fits(FacilityFootprint f, double length, double width)
            => f.LengthM <= length + 1e-9 && f.WidthM <= width + 1e-9 || f.WidthM <= length + 1e-9 && f.LengthM <= width + 1e-9;

        // ----- reserving -----

        /// <summary>
        /// Reserves the complexes a new surface colony holds from its founding (<see cref="FacilityComplexBlueprint.ReservedAtFounding"/>), before
        /// any facility is placed. Null when all fit, else the reason one did not.
        /// </summary>
        public static string? ReserveAtFounding(ColonyLayoutDB layout, ModDataStore data)
        {
            foreach (var bp in data.FacilityComplexes.Values.Where(b => b.ReservedAtFounding).OrderBy(b => b.UniqueID, StringComparer.Ordinal))
            {
                if (layout.Complexes.Any(c => c.DefinitionId == bp.UniqueID && c.Founding))
                    continue;
                var complex = Reserve(layout, bp, out string? reason);
                if (complex == null)
                    return reason;
                complex.Founding = true;
            }
            return null;
        }

        /// <summary>
        /// Reserves one more complex at the best site left: the full variant in every heading and mirror, then the compact one as a last resort.
        /// Null, with the reason, when neither fits anywhere.
        /// </summary>
        public static ColonyComplex? Reserve(ColonyLayoutDB layout, FacilityComplexBlueprint bp, out string? reason)
        {
            var occupancy = new ColonyPlacement.Occupancy(layout);
            foreach (var variant in VariantsOf(bp))
                if (BestSite(layout, variant, bp.AllowMirror, occupancy) is { } best)
                {
                    reason = null;
                    return Commit(layout, bp, variant, best.Transform, best.Mirrored);
                }
            reason = $"No room for a {bp.Name}: no site on the colony's ground keeps it clear of water, steep ground, the map's edge and other plots.";
            return null;
        }

        readonly record struct Site(ColonyTransform Transform, bool Mirrored, double Score);

        /// <summary>Along the complex: the least and most x, and how far out from its anchor edge it reaches, of its members and runway.</summary>
        static (double MinX, double MaxX, double MaxY) Extents(FacilityComplexBlueprint.VariantBlueprint variant)
        {
            double minX = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = 0;
            foreach (var e in variant.Members.SelectMany(m => m.Envelopes))
                (minX, maxX, maxY) = (Math.Min(minX, e.X - e.Length / 2), Math.Max(maxX, e.X + e.Length / 2), Math.Max(maxY, e.Y + e.Width / 2));
            if (variant.Runway is { } rw)
                (minX, maxX, maxY) = (Math.Min(minX, rw.X - rw.MaxLength / 2), Math.Max(maxX, rw.X + rw.MaxLength / 2), Math.Max(maxY, rw.Y + rw.MaxWidth / 2));
            return (minX, maxX, maxY);
        }

        static Site? BestSite(ColonyLayoutDB layout, FacilityComplexBlueprint.VariantBlueprint variant, bool allowMirror,
            ColonyPlacement.Occupancy occupancy)
        {
            Site? best = null;
            // At the edge past the town core first; only if nothing fits there, a step further out each time; last, on a site too small for
            // that, against the colony's middle.
            var tries = Enumerable.Range(0, EdgeSteps).Select(s => (Core: TownCoreM, Out: s * EdgeStepM)).Append((Core: 0.0, Out: 0.0));
            foreach (var (core, further) in tries)
            {
                for (int h = 0; h < Headings; h++)
                {
                    double outward = 2 * Math.PI * h / Headings;
                    var dir = new Vec2(Math.Cos(outward), Math.Sin(outward));
                    // The colony's edge in that direction: the furthest corner of what is reserved already, and at least past the town core.
                    double edge = core;
                    foreach (var plot in layout.Plots)
                        foreach (var p in plot.Envelope.Corners())
                            edge = Math.Max(edge, p.X * dir.X + p.Y * dir.Y + EdgeGapM);
                    foreach (var complex in layout.Complexes)
                        foreach (var p in complex.ReservedBoundary.Concat(complex.GrowthCorridor?.Corners() ?? Array.Empty<Vec2>()))
                            edge = Math.Max(edge, p.X * dir.X + p.Y * dir.Y + EdgeGapM);
                    edge += further;
                    foreach (bool mirrored in allowMirror ? new[] { false, true } : new[] { false })
                    {
                        var transform = new ColonyTransform(dir * edge, outward - Math.PI / 2);
                        if (!Clear(layout, variant, transform, mirrored, occupancy, out double fall))
                            continue;
                        // The least earthworks and the best ground for the town beside it, then nearer the middle; ties go to the first tried.
                        double score = fall + TownGround(layout.Terrain, variant, transform, mirrored) + edge / 1000;
                        if (best == null || score < best.Value.Score - 1e-9)
                            best = new Site(transform, mirrored, score);
                    }
                }
                if (best != null)
                    return best;
            }
            return null;
        }

        /// <summary>
        /// How poor the ground on a complex's town side is, in metres of fall: a hundred and fifty when none of it takes a building, and twice the
        /// step between the complex's level and the ground its main street comes out on.
        /// </summary>
        static double TownGround(ColonyTerrain terrain, FacilityComplexBlueprint.VariantBlueprint variant, ColonyTransform t, bool mirrored)
        {
            var (minX, maxX, maxY) = Extents(variant);
            double middle = (minX + maxX) / 2;
            var cells = terrain.CellsUnder(ToColony(t, mirrored, middle, -TownCoreM * 1.5 - 50, 4 * TownCoreM, TownCoreM * 3).Corners()).ToList();
            if (cells.Count == 0)
                return 150;
            double unfit = cells.Count(c => terrain.Water[c] != TerrainWater.None || terrain.SteepnessAt(c) > 0.12) / (double)cells.Count;
            double level = terrain.CellsUnder(ToColony(t, mirrored, middle, maxY / 2, maxX - minX, maxY).Corners()).Average(c => (double)terrain.HeightsM[c]);
            double beside = terrain.CellsUnder(ToColony(t, mirrored, middle, -100, maxX - minX, 100).Corners()).Select(c => (double)terrain.HeightsM[c]).DefaultIfEmpty(level).Average();
            return 150 * unfit + 2 * Math.Abs(level - beside);
        }

        /// <summary>
        /// Whether a complex's ground can be graded to one level by <see cref="Commit"/>: dry under every member and the runway, and falling no more
        /// across the whole of it than <see cref="ColonyTerrain.EarthworksSlopeLimit"/>.
        /// </summary>
        static bool Clear(ColonyLayoutDB layout, FacilityComplexBlueprint.VariantBlueprint variant, ColonyTransform t, bool mirrored,
            ColonyPlacement.Occupancy occupancy, out double fall)
        {
            fall = 0;
            var terrain = layout.Terrain;
            // The whole reserved boundary, as Commit makes it, with room round it for its gate, and its growth corridor where that is on the map.
            var (minX, maxX, maxY) = Extents(variant);
            var boundary = ToColony(t, mirrored, (minX + maxX) / 2, maxY / 2, maxX - minX, maxY);
            var area = terrain.BuildableArea;
            bool OnMap(IEnumerable<Vec2> shape) => shape.All(p => p.X >= area.MinX && p.X <= area.MaxX && p.Y >= area.MinY && p.Y <= area.MaxY);
            if (!OnMap(boundary.Corners()))
                return false;
            var shapes = new List<Vec2[]> { boundary.Expanded(BoundaryGapM).Corners() };
            if (variant.GrowthDepth > 0)
            {
                var corridor = ToColony(t, mirrored, (minX + maxX) / 2, maxY + variant.GrowthDepth / 2, maxX - minX, variant.GrowthDepth);
                if (OnMap(corridor.Corners()))
                    shapes.Add(corridor.Corners());
            }
            if (variant.Runway is { } runwayBp)
            {
                var zones = Approaches(t, mirrored, runwayBp);
                // An approach zone is open ground: it may cross water, but not leave the map or cross another plot.
                if (!zones.All(OnMap))
                    return false;
                shapes.AddRange(zones);
            }
            // Nothing planned or built there, and no road through it: the geometry first, as it is cheap.
            foreach (var shape in shapes)
                if (!occupancy.Free(shape) || occupancy.Crossed(shape))
                    return false;
            foreach (var member in variant.Members)
                foreach (var e in member.Envelopes)
                    if (!Dry(ToColony(t, mirrored, e.X, e.Y, e.Length, e.Width)))
                        return false;
            if (variant.Runway is { } r && !Dry(ToColony(t, mirrored, r.X, r.Y, r.MaxLength, r.MaxWidth)))
                return false;
            bool Dry(RotatedRect rect) => terrain.Check(rect, double.PositiveInfinity).Fits;
            double spread = terrain.SlopesUnder(boundary).Spread;
            fall = spread * Math.Max(boundary.Length, boundary.Width);
            return spread <= ColonyTerrain.EarthworksSlopeLimit + 1e-9;
        }

        /// <summary>Whether a shape runs into any plot, reserved boundary, growth corridor or clearance zone, other than those of <paramref name="own"/>.</summary>
        static bool Blocked(ColonyLayoutDB layout, IReadOnlyList<Vec2> shape, string? own)
        {
            foreach (var plot in layout.Plots.Where(p => p.ComplexId == null || p.ComplexId != own))
                if (ColonyGeometry.PolygonsOverlap(shape, plot.Envelope.Corners()))
                    return true;
            foreach (var complex in layout.Complexes.Where(c => c.Id != own))
            {
                if (complex.ReservedBoundary.Count > 2 && ColonyGeometry.PolygonsOverlap(shape, complex.ReservedBoundary))
                    return true;
                if (complex.GrowthCorridor is { } corridor && ColonyGeometry.PolygonsOverlap(shape, corridor.Corners()))
                    return true;
            }
            foreach (var zone in layout.ClearanceZones.Where(z => z.ComplexId != own))
                if (ColonyGeometry.PolygonsOverlap(shape, zone.Polygon))
                    return true;
            return false;
        }

        /// <summary>Whether a shape is clear of every reservation, growth corridor and clearance zone of the layout, for a facility outside any complex.</summary>
        public static bool IsFree(ColonyLayoutDB layout, RotatedRect footprint) => !Blocked(layout, footprint.Corners(), null);

        static Vec2 Point(ColonyTransform t, bool mirrored, double x, double y)
        {
            if (mirrored)
                x = -x;
            var along = new Vec2(Math.Cos(t.HeadingRad), Math.Sin(t.HeadingRad));
            var outward = new Vec2(-along.Y, along.X);
            return t.OriginM + along * x + outward * y;
        }

        static RotatedRect ToColony(ColonyTransform t, bool mirrored, double x, double y, double length, double width)
            => new(Point(t, mirrored, x, y), length, width, t.HeadingRad);

        internal static Vec2 Outward(ColonyTransform t) => new(-Math.Sin(t.HeadingRad), Math.Cos(t.HeadingRad));

        /// <summary>The outward heading of a complex's frame (+Y, toward open country and away from the town), radians counter-clockwise from east: the single source of truth for launch downrange.</summary>
        public static double OutwardHeadingRad(ColonyTransform t)
        {
            var o = Outward(t);
            return Math.Atan2(o.Y, o.X);
        }

        /// <summary>
        /// Updates the complex's <see cref="ColonyComplex.LaunchPads"/> to the exact world centres of the built spaceport model's
        /// circular pad zones, keeping one source of truth between the 3D spaceport model, the layout and the launch animation.
        /// Every pad climbs out along <see cref="OutwardHeadingRad"/> (over open country, away from the town).
        /// </summary>
        static void SyncLaunchPads(ColonyLayoutDB layout, ColonyPlot plot, FacilityFootprint footprint, ComponentShapeSpec? shape)
        {
            if (plot.ComplexId == null || plot.Footprint is not { } fp || shape == null)
                return;
            var complex = layout.Complexes.FirstOrDefault(c => c.Id == plot.ComplexId);
            if (complex == null)
                return;
            var slot = new SlotPlacement { SlotId = "", ComponentDesignId = "", RectM = new RectM(0, 0, footprint.LengthM, footprint.WidthM) };
            double cos = Math.Cos(fp.HeadingRad), sin = Math.Sin(fp.HeadingRad);
            double downrange = OutwardHeadingRad(complex.Transform);
            var pads = new List<ColonyLaunchPad>();
            foreach (var zone in shape.Zones)
            {
                if (!zone.Id.Contains("pad", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (zone.Op is not (ZoneOp.Disc or ZoneOp.Bell) && zone.Form != ZoneForm.Cylinder)
                    continue;
                var r = ZonePlacement.ZoneBounds(slot, zone);
                double ox = r.Centre.X, oy = r.Centre.Y;
                var at = fp.Centre + new Vec2(ox * cos - oy * sin, ox * sin + oy * cos);
                pads.Add(new ColonyLaunchPad(at, downrange));
            }
            if (pads.Count > 0)
                complex.LaunchPads = pads;
            AlignSlipwayPad(layout, complex);
        }

        /// <summary>
        /// Item 74: a complex shipyard stands turned half round, so its slipway's open end (the model's -X end) faces +X, toward the
        /// spaceport's pads, and Pad 0 just outside that end stands on the spaceport apron.
        /// </summary>
        static RotatedRect ShipyardTurned(string role, RotatedRect envelope)
            => role == "shipyard" ? envelope with { HeadingRad = envelope.HeadingRad + Math.PI } : envelope;

        /// <summary>Item 74: turns a complex's shipyard plots half round (see <see cref="ShipyardTurned"/>).</summary>
        static void TurnShipyards(ColonyLayoutDB layout, ColonyComplex complex, bool mirrored)
        {
            // A mirrored complex already draws its shipyard the other way round, so only unmirrored ones turn.
            if (mirrored)
                return;
            foreach (var p in layout.Plots.Where(p => p.ComplexId == complex.Id && p.Role == "shipyard"))
            {
                p.Envelope = ShipyardTurned(p.Role, p.Envelope);
                if (p.Footprint is { } f)
                    p.Footprint = ShipyardTurned(p.Role, f);
            }
        }

        /// <summary>Gap between the shipyard slipway's open end and the edge of Pad 0, metres.</summary>
        public const double SlipwayPadGapM = 18;

        /// <summary>Radius shared by the saved launch pads and their drawing, small enough to fit the reserved complex.</summary>
        public static double ComplexPadRadiusM(double? portLengthM)
            => portLengthM is { } l ? Math.Min(40, 0.145 * l) : 40;

        /// <summary>
        /// Item 74: Pad 0 stands on the shipyard slipway's axis, just outside its open end. The other two pads stand in a row on the outward
        /// side, between the shipyard and the spaceport buildings, clear of the airfield. The layout is in the slipway's own frame, so it holds
        /// for mirrored and rotated complexes.
        /// </summary>
        static void AlignSlipwayPad(ColonyLayoutDB layout, ColonyComplex complex)
        {
            var yard = layout.Plots.Where(p => p.ComplexId == complex.Id && p.Role == "shipyard").OrderBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
            if (yard == null)
                return;
            var rect = yard.Footprint ?? yard.Envelope;
            double length = rect.Length, width = rect.Width;
            if (yard.Footprint == null && length < width)
                (length, width) = (width, length);
            var along = new Vec2(Math.Cos(rect.HeadingRad), Math.Sin(rect.HeadingRad));
            var exit = rect.Centre - along * (length / 2);
            var port = layout.Plots.FirstOrDefault(p => p.ComplexId == complex.Id && p.Role == "spaceport" && p.Footprint != null);
            double radius = ComplexPadRadiusM(port?.Footprint is { } pf ? Math.Max(pf.Length, pf.Width) : null);
            var exitDir = along * -1;
            double downrange = OutwardHeadingRad(complex.Transform);
            var outward = new Vec2(Math.Cos(downrange), Math.Sin(downrange));
            double p0 = SlipwayPadGapM + radius;
            double side = Math.Max(2 * radius + 18, width / 2 + radius + 14);
            double spacing = 2 * radius + 26;

            double X(Vec2 q) { var d = q - exit; return d.X * exitDir.X + d.Y * exitDir.Y; }
            double Y(Vec2 q) { var d = q - exit; return d.X * outward.X + d.Y * outward.Y; }
            double limit = complex.ReservedBoundary.Count > 0 ? complex.ReservedBoundary.Max(X) : double.PositiveInfinity;
            foreach (var air in layout.Plots.Where(p => p.ComplexId == complex.Id && p.Role == "airfield"))
            {
                var c = air.Envelope.Corners();
                if (c.Min(X) > 0 && c.Min(Y) < side + radius && c.Max(Y) > side - radius)
                    limit = Math.Min(limit, c.Min(X) - 6);
            }
            double first = p0 - 10;
            double excess = first + spacing + radius + 18 - limit;
            if (excess > 0)
                first -= excess;
            complex.LaunchPads = new List<ColonyLaunchPad>
            {
                new(exit + exitDir * p0, downrange),
                new(exit + exitDir * first + outward * side, downrange),
                new(exit + exitDir * (first + spacing) + outward * side, downrange),
            };
        }

        /// <summary>The two approach zones past the ends of the longest runway, widening outward.</summary>
        static List<Vec2[]> Approaches(ColonyTransform t, bool mirrored, FacilityComplexBlueprint.RunwayBlueprint r)
        {
            var zones = new List<Vec2[]>();
            foreach (int end in new[] { -1, 1 })
            {
                double x0 = r.X + end * r.MaxLength / 2, x1 = x0 + end * r.ApproachLength;
                double near = r.MaxWidth / 2, far = r.ApproachFarWidth / 2;
                var zone = new[] { Point(t, mirrored, x0, r.Y - near), Point(t, mirrored, x1, r.Y - far), Point(t, mirrored, x1, r.Y + far), Point(t, mirrored, x0, r.Y + near) };
                // Counter-clockwise whichever way it was built.
                if (Vec2.Cross(zone[1] - zone[0], zone[2] - zone[1]) < 0)
                    Array.Reverse(zone);
                zones.Add(zone);
            }
            return zones;
        }

        static ColonyComplex Commit(ColonyLayoutDB layout, FacilityComplexBlueprint bp, FacilityComplexBlueprint.VariantBlueprint variant, ColonyTransform t, bool mirrored)
        {
            layout.AllocationCounter++;
            string id = $"complex-{layout.AllocationCounter}";
            var complex = new ColonyComplex { Id = id, DefinitionId = bp.UniqueID, Transform = t, Mirrored = mirrored, Variant = variant.Name };
            var (minX, maxX, maxY) = Extents(variant);

            // Its reserved ground takes in the members, the runway and the gaps between them, from the anchor edge out, and is graded to one level in
            // the saved heights, so its buildings, taxiways and runway all stand level with each other.
            double length = maxX - minX;
            var boundary = ToColony(t, mirrored, (minX + maxX) / 2, maxY / 2, length, maxY);
            complex.ReservedBoundary = boundary.Corners().ToList();
            layout.Terrain.Grade(boundary);

            int n = 0;
            foreach (var member in variant.Members)
                foreach (var e in member.Envelopes)
                    layout.Plots.Add(new ColonyPlot
                    {
                        Id = $"{id}-plot-{n++}", Status = PlotStatus.Reserved, Role = member.Role, ComplexId = id, Envelope = ToColony(t, mirrored, e.X, e.Y, e.Length, e.Width),
                    });
            if (variant.Runway is { } r)
            {
                var runway = ToColony(t, mirrored, r.X, r.Y, r.MaxLength, r.MaxWidth);
                layout.Plots.Add(new ColonyPlot { Id = $"{id}-runway", Status = PlotStatus.Reserved, Role = RunwayRole, ComplexId = id, Envelope = runway });
                int z = 0;
                foreach (var zone in Approaches(t, mirrored, r))
                    layout.ClearanceZones.Add(new ColonyClearanceZone { Id = $"{id}-approach-{z++}", Kind = ClearanceKind.Approach, ComplexId = id, Polygon = zone.ToList() });
                double downrange = OutwardHeadingRad(t);
                foreach (var pad in variant.LaunchPads)
                {
                    var at = Point(t, mirrored, pad.X, pad.Y);
                    complex.LaunchPads.Add(new ColonyLaunchPad(at, downrange));
                }
            }
            int w = 0;
            foreach (var way in variant.Ways)
                layout.Roads.Add(new ColonyLayoutRoad
                {
                    Id = $"{id}-way-{w++}", Kind = way.Kind == "Taxiway" ? LayoutRoadKind.Taxiway : LayoutRoadKind.Service, WidthM = way.Width,
                    Points = new List<Vec2> { Point(t, mirrored, way.FromX, way.FromY), Point(t, mirrored, way.ToX, way.ToY) },
                });
            if (variant.GrowthDepth > 0)
            {
                var corridor = ToColony(t, mirrored, (minX + maxX) / 2, maxY + variant.GrowthDepth / 2, length, variant.GrowthDepth);
                complex.GrowthCorridor = layout.Terrain.Check(corridor, 1e9).Problem == FootprintProblem.OffMap ? null : corridor;
            }
            layout.Complexes.Add(complex);
            TurnShipyards(layout, complex, mirrored);
            AlignSlipwayPad(layout, complex);
            layout.LayoutRevision++;
            return complex;
        }

        // ----- life of a plot -----

        /// <summary>
        /// Claims a plot for a facility when its construction is accepted (<paramref name="built"/> false: queued) or when it is installed at once.
        /// The next free envelope of its role, in fixed order; when every complex of that kind is full, a new complex at the best site left. Null,
        /// with the reason, when none fits: nothing is spent then. A facility no complex takes gets null and no reason: it goes on the town's streets.
        /// </summary>
        public static ColonyPlot? Claim(ColonyLayoutDB layout, ModDataStore data, string installationId, string designId, string templateId, string kind,
            FacilityFootprint footprint, bool built, out string? reason)
        {
            reason = null;
            var bp = data.FacilityComplexes.Values.OrderBy(b => b.UniqueID, StringComparer.Ordinal).FirstOrDefault(b => MemberFor(b.Full, templateId, kind) != null);
            if (bp == null)
                return null;
            var existing = layout.Plots.FirstOrDefault(p => p.InstallationId == installationId);
            if (existing != null)
                return existing;
            ColonyPlot? plot = FreeEnvelope(layout, bp, templateId, kind, footprint);
            if (plot == null)
            {
                var before = layout.Complexes.Count;
                // A new complex, unless one with room was only too small for this footprint.
                var complex = Reserve(layout, bp, out reason);
                if (complex == null)
                    return null;
                plot = FreeEnvelope(layout, bp, templateId, kind, footprint);
                if (plot == null)
                {
                    Release(layout, complex);
                    reason = $"A {bp.Name} has no envelope for this facility ({footprint.LengthM:0} x {footprint.WidthM:0} m); build a smaller design.";
                    return null;
                }
            }
            plot.Status = built ? PlotStatus.Built : PlotStatus.Queued;
            plot.InstallationId = installationId;
            plot.DesignId = designId;
            plot.Footprint = Anchored(layout, plot, footprint);
            if (plot.Role == "spaceport")
                SyncLaunchPads(layout, plot, footprint, data.ComponentTemplates.TryGetValue(templateId, out var tpl) ? tpl.Shape : null);
            else if (plot.Role == "shipyard" && layout.Complexes.FirstOrDefault(c => c.Id == plot.ComplexId) is { } yardComplex)
                AlignSlipwayPad(layout, yardComplex);
            layout.AllocationCounter++;
            layout.LayoutRevision++;
            return plot;
        }

        static ColonyPlot? FreeEnvelope(ColonyLayoutDB layout, FacilityComplexBlueprint bp, string templateId, string kind, FacilityFootprint footprint)
        {
            foreach (var complex in layout.Complexes.Where(c => c.DefinitionId == bp.UniqueID))
            {
                var variant = complex.Variant == bp.Compact?.Name ? bp.Compact! : bp.Full;
                var member = MemberFor(variant, templateId, kind);
                if (member == null)
                    continue;
                foreach (var plot in layout.Plots.Where(p => p.ComplexId == complex.Id && p.Role == member.Role))
                    if (plot.Status is PlotStatus.Reserved or PlotStatus.Freed && plot.InstallationId == null
                        && Fits(footprint, plot.Envelope.Length, plot.Envelope.Width))
                        return plot;
            }
            return null;
        }

        static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;

        /// <summary>The footprint inside its envelope, against the envelope's anchor edge (the one toward the colony).</summary>
        static RotatedRect Anchored(ColonyLayoutDB layout, ColonyPlot plot, FacilityFootprint footprint)
        {
            var complex = layout.Complexes.First(c => c.Id == plot.ComplexId);
            var e = plot.Envelope;
            double length = footprint.LengthM, width = footprint.WidthM;
            if (length > e.Length + 1e-9 || width > e.Width + 1e-9)
                (length, width) = (width, length);
            var outward = Outward(complex.Transform);
            var centre = e.Centre - outward * (e.Width / 2) + outward * (width / 2);
            if (complex.DefinitionId == "spaceport-complex")
            {
                var firstYard = layout.Plots.Where(p => p.ComplexId == complex.Id && p.Role == "shipyard").OrderBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
                if (firstYard != null && plot.Id == firstYard.Id && length <= e.Length + 1e-9)
                {
                    // The yard stands at the back of its plot, leaving the ground beyond its slipway exit for the pads.
                    var exitDir = new Vec2(-Math.Cos(e.HeadingRad), -Math.Sin(e.HeadingRad));
                    centre -= exitDir * (Math.Max(0, e.Length - length) / 2);
                }
                else if (firstYard != null && plot.Role == "spaceport" && width <= e.Width + 1e-9)
                {
                    // The spaceport stands against the outward edge of its plot; its terminal and cargo buildings are on that edge,
                    // clear of the shipyard and the launch pads. An upgrade keeps the town-side edge where the new footprint fits.
                    centre = e.Centre + outward * ((e.Width - width) / 2);
                    if (plot.Footprint is { } previous)
                    {
                        var delta = previous.Centre - outward * (previous.Width / 2) - e.Centre;
                        double lower = delta.X * outward.X + delta.Y * outward.Y;
                        lower = Math.Max(-e.Width / 2, Math.Min(lower, e.Width / 2 - width));
                        centre = e.Centre + outward * (lower + width / 2);
                    }
                }
            }
            return new RotatedRect(centre, length, width, e.HeadingRad);
        }

        /// <summary>Marks a queued plot built when its facility is installed.</summary>
        public static void MarkBuilt(ColonyLayoutDB layout, string installationId)
        {
            var plot = layout.Plots.FirstOrDefault(p => p.InstallationId == installationId);
            if (plot == null || plot.Status == PlotStatus.Built)
                return;
            plot.Status = PlotStatus.Built;
            layout.LayoutRevision++;
        }

        /// <summary>Cancelling a queued build releases only its claim.</summary>
        public static void Cancel(ColonyLayoutDB layout, string installationId)
        {
            var plot = layout.Plots.FirstOrDefault(p => p.InstallationId == installationId && p.Status == PlotStatus.Queued);
            if (plot == null)
                return;
            Free(plot, PlotStatus.Reserved);
            layout.LayoutRevision++;
            ReleaseIfEmpty(layout, plot.ComplexId);
        }

        /// <summary>A removed facility frees its slot for another of its role. A secondary complex goes when nothing of it is left, built or queued.</summary>
        public static void Remove(ColonyLayoutDB layout, string installationId)
        {
            var plot = layout.Plots.FirstOrDefault(p => p.InstallationId == installationId);
            if (plot == null)
                return;
            Free(plot, PlotStatus.Freed);
            layout.LayoutRevision++;
            ReleaseIfEmpty(layout, plot.ComplexId);
        }

        static void Free(ColonyPlot plot, PlotStatus status)
        {
            plot.Status = status;
            plot.InstallationId = null;
            plot.DesignId = null;
            plot.Footprint = null;
        }

        static void ReleaseIfEmpty(ColonyLayoutDB layout, string? complexId)
        {
            var complex = layout.Complexes.FirstOrDefault(c => c.Id == complexId);
            if (complex == null || complex.Founding || layout.Plots.Any(p => p.ComplexId == complexId && p.InstallationId != null))
                return;
            Release(layout, complex);
        }

        static void Release(ColonyLayoutDB layout, ColonyComplex complex)
        {
            layout.Plots.RemoveAll(p => p.ComplexId == complex.Id);
            layout.ClearanceZones.RemoveAll(z => z.ComplexId == complex.Id);
            layout.Roads.RemoveAll(r => r.Id.StartsWith(complex.Id + "-way-", StringComparison.Ordinal));
            layout.Complexes.Remove(complex);
            layout.LayoutRevision++;
        }

        // ----- upgrades -----

        /// <summary>
        /// Whether an upgrade to a design of <paramref name="footprint"/> fits the plot of <paramref name="installationId"/>: inside its envelope, or
        /// grown outward into the complex's growth corridor from the fixed anchor edge, moving only envelopes nothing is built or queued on. Null
        /// when it fits, else the reason. Changes nothing.
        /// </summary>
        public static string? CheckUpgrade(ColonyLayoutDB layout, string installationId, FacilityFootprint footprint)
            => PlanUpgrade(layout, installationId, footprint, out _);

        /// <summary>
        /// The upgrade swap: the plot of <paramref name="oldInstallationId"/> passes to <paramref name="newInstallationId"/> with the new footprint,
        /// growing into the corridor when it must. All or nothing: on a refusal the layout is as it was. Null when done, else the reason.
        /// </summary>
        public static string? Upgrade(ColonyLayoutDB layout, string oldInstallationId, string newInstallationId, string newDesignId, FacilityFootprint footprint, ComponentShapeSpec? shape = null)
        {
            string? reason = PlanUpgrade(layout, oldInstallationId, footprint, out var plan);
            if (reason != null)
                return reason;
            if (plan is { } growth)
            {
                foreach (var (plot, envelope) in growth.Envelopes)
                    plot.Envelope = envelope;
                growth.Complex.GrowthCorridor = growth.Corridor;
                growth.Complex.ReservedBoundary = growth.Boundary;
                foreach (var (zone, polygon) in growth.Zones)
                    zone.Polygon = polygon;
                foreach (var (road, points) in growth.Taxiways)
                    road.Points = points;
            }
            var own = layout.Plots.FirstOrDefault(p => p.InstallationId == oldInstallationId);
            if (own == null)
                return null;
            own.InstallationId = newInstallationId;
            own.DesignId = newDesignId;
            if (own.ComplexId == null)
            {
                var size = FacilityPlot.Of(footprint);
                if (size.LengthM > own.Envelope.Length + 1e-9 || size.WidthM > own.Envelope.Width + 1e-9)
                    own.Envelope = GrownOnStreet(layout, own, size)!.Value;
                own.Footprint = size.On(own.Envelope);
            }
            else
            {
                own.Footprint = Anchored(layout, own, footprint);
                if (own.Role == "spaceport")
                    SyncLaunchPads(layout, own, footprint, shape);
                else if (own.Role == "shipyard" && layout.Complexes.FirstOrDefault(c => c.Id == own.ComplexId) is { } upgradedYard)
                    AlignSlipwayPad(layout, upgradedYard);
            }
            layout.LayoutRevision++;
            return null;
        }

        /// <summary>A plot on a street grown to a larger size, back from the street and to both sides of its entrance, which stays; null when there is no room.</summary>
        static RotatedRect? GrownOnStreet(ColonyLayoutDB layout, ColonyPlot plot, FacilityPlot size)
        {
            var e = plot.Envelope;
            double width = Math.Max(e.Width, size.WidthM);
            var grown = e with { Centre = FacilityPlot.Entrance(e) + e.Across * (width / 2), Length = Math.Max(e.Length, size.LengthM), Width = width };
            return new ColonyPlacement.Occupancy(layout, plot).Fits(grown) ? grown : null;
        }

        sealed record Growth(ColonyComplex Complex, List<(ColonyPlot Plot, RotatedRect Envelope)> Envelopes, RotatedRect? Corridor, List<Vec2> Boundary,
            List<(ColonyClearanceZone Zone, List<Vec2> Polygon)> Zones, List<(ColonyLayoutRoad Road, List<Vec2> Points)> Taxiways);

        static string? PlanUpgrade(ColonyLayoutDB layout, string installationId, FacilityFootprint footprint, out Growth? growth)
        {
            growth = null;
            var plot = layout.Plots.FirstOrDefault(p => p.InstallationId == installationId);
            if (plot == null)
                return null;
            var e = plot.Envelope;
            if (plot.ComplexId == null)
            {
                var size = FacilityPlot.Of(footprint);
                return size.LengthM <= e.Length + 1e-9 && size.WidthM <= e.Width + 1e-9 || GrownOnStreet(layout, plot, size) != null ? null
                    : $"The upgrade needs a {size.LengthM:0} x {size.WidthM:0} m plot; its plot is {e.Length:0} x {e.Width:0} m and there is no room behind or beside it. Build another one.";
            }
            // Item 74: a spaceport starts on the outward side of its plot. Its upgrades grow outward from its present town-side edge.
            double portOffset = 0;
            var owner = layout.Complexes.FirstOrDefault(c => c.Id == plot.ComplexId);
            if (owner?.DefinitionId == "spaceport-complex" && plot.Role == "spaceport" && plot.Footprint is { } currentPort)
            {
                var o = Outward(owner.Transform);
                var d = (currentPort.Centre - o * (currentPort.Width / 2)) - (e.Centre - o * (e.Width / 2));
                portOffset = Math.Max(0, d.X * o.X + d.Y * o.Y);
            }
            if (Fits(footprint, e.Length, e.Width) && (portOffset <= 1e-9 || portOffset + footprint.WidthM <= e.Width + 1e-9))
                return null;
            const string another = " Build another complex for it.";
            if (footprint.LengthM > e.Length + 1e-9)
                return $"The upgrade is {footprint.LengthM:0} m long; its plot holds {e.Length:0} m along the complex, and only grows outward." + another;
            var complex = layout.Complexes.First(c => c.Id == plot.ComplexId);
            if (complex.GrowthCorridor is not { } corridor)
                return "The upgrade does not fit its plot, and the complex has no growth corridor (the map's edge)." + another;
            double grow = footprint.WidthM + portOffset - e.Width;
            if (grow > corridor.Width + 1e-9)
                return $"The upgrade needs {grow:0} m more outward; the growth corridor has {corridor.Width:0} m left." + another;
            var outward = Outward(complex.Transform);
            var grown = e with { Centre = e.Centre + outward * (grow / 2), Width = e.Width + grow };
            var envelopes = new List<(ColonyPlot, RotatedRect)> { (plot, grown) };
            // Envelopes outward of it in its way move out as well, if nothing stands on them.
            var moving = new List<ColonyPlot>();
            var sweep = grown;
            bool more = true;
            while (more)
            {
                more = false;
                foreach (var other in layout.Plots.Where(p => p.ComplexId == complex.Id && p != plot && !moving.Contains(p)))
                {
                    // The first shipyard shares the town side of the spaceport's reserved ground; it stays where it is.
                    if (complex.DefinitionId == "spaceport-complex"
                        && (plot.Role == "spaceport" && other.Role == "shipyard" || plot.Role == "shipyard" && other.Role == "spaceport")
                        && other.Envelope.Overlaps(e))
                        continue;
                    if (other.Envelope.Overlaps(sweep) || moving.Any(m => (m.Envelope with { Centre = m.Envelope.Centre + outward * grow }).Overlaps(other.Envelope)))
                    {
                        if (other.InstallationId != null)
                            return $"The upgrade would grow onto the {other.Role}'s plot, which is in use." + another;
                        moving.Add(other);
                        more = true;
                    }
                }
            }
            foreach (var m in moving)
                envelopes.Add((m, m.Envelope with { Centre = m.Envelope.Centre + outward * grow }));
            // The runway goes out with its approach zones and taxiways, and only while it serves no other built member.
            var zones = new List<(ColonyClearanceZone Zone, List<Vec2> Polygon)>();
            var taxiways = new List<(ColonyLayoutRoad Road, List<Vec2> Points)>();
            if (moving.Any(m => m.Role == RunwayRole))
            {
                var runway = moving.First(m => m.Role == RunwayRole).Envelope;
                if (layout.Plots.FirstOrDefault(p => p.ComplexId == complex.Id && p != plot && p.InstallationId != null && p.Envelope.Expanded(25).Overlaps(runway)) is { } user)
                    return $"The upgrade would move the runway, which the {user.Role} uses." + another;
                foreach (var zone in layout.ClearanceZones.Where(z => z.ComplexId == complex.Id && z.Kind == ClearanceKind.Approach))
                {
                    var polygon = zone.Polygon.Select(p => p + outward * grow).ToList();
                    var area = layout.Terrain.BuildableArea;
                    if (polygon.Any(p => p.X < area.MinX || p.X > area.MaxX || p.Y < area.MinY || p.Y > area.MaxY))
                        return "The runway's approach zones would leave the map." + another;
                    if (Blocked(layout, polygon, complex.Id))
                        return "The runway's approach zones would run into another plot." + another;
                    zones.Add((zone, polygon));
                }
                foreach (var road in layout.Roads.Where(r => r.Kind == LayoutRoadKind.Taxiway && r.Id.StartsWith(complex.Id + "-way-", StringComparison.Ordinal)))
                    taxiways.Add((road, road.Points.Select(p => p + outward * grow).ToList()));
            }
            var terrain = layout.Terrain;
            foreach (var (p, rect) in envelopes)
            {
                double limit = p.Role == RunwayRole ? ColonyTerrain.RunwaySlopeLimit : ColonyTerrain.BuildingSlopeLimit;
                var check = terrain.Check(rect, limit);
                if (!check.Fits)
                    return $"The growth corridor is blocked ({check.Problem}) where the {p.Role}'s plot would grow." + another;
                if (Blocked(layout, rect.Corners(), complex.Id))
                    return $"The growth corridor is blocked by another plot where the {p.Role}'s plot would grow." + another;
            }
            RotatedRect? left = corridor.Width - grow < 1 ? null
                : corridor with { Centre = corridor.Centre + outward * (grow / 2), Width = corridor.Width - grow };
            var boundary = complex.ReservedBoundary.Count == 4
                ? new List<Vec2> { complex.ReservedBoundary[0], complex.ReservedBoundary[1], complex.ReservedBoundary[2] + outward * grow, complex.ReservedBoundary[3] + outward * grow }
                : complex.ReservedBoundary;
            growth = new Growth(complex, envelopes, left, boundary, zones, taxiways);
            return null;
        }
    }
}
