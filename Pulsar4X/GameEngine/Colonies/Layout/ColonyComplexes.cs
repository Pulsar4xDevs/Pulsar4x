using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>
    /// Reserves facility complexes (<see cref="FacilityComplexBlueprint"/>) on a colony's saved layout and keeps their plots through their life:
    /// reserved, claimed by a queued build, built on, freed. Every change happens on the layout in the simulation; views only read it.
    /// <para>A complex goes at the colony's edge with its outward side (+Y of its own frame) facing open country, trying 16 headings and the
    /// mirrored arrangement in a fixed order. Beyond its outward edge a growth corridor is kept free; an upgrade past the reserved tier grows its
    /// envelope outward into it from the fixed anchor edge, so nothing built moves.</para>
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
            // Other complexes go on the town side of the founding spaceport complex, wholly behind its anchor line, so they never ring it;
            // only if none fits there, beside it, but never further out than the outer edge of its growth corridor.
            var port = layout.Complexes.FirstOrDefault(c => c.Founding && c.DefinitionId != bp.UniqueID);
            var limits = new List<(Vec2 Outward, double Limit)?> { null };
            if (port != null)
            {
                var u = Outward(port.Transform);
                double Out(Vec2 p) => p.X * u.X + p.Y * u.Y;
                double outer = port.ReservedBoundary.Concat(port.GrowthCorridor?.Corners() ?? Array.Empty<Vec2>()).Max(Out);
                limits = new List<(Vec2 Outward, double Limit)?> { (u, Out(port.Transform.OriginM) - EdgeGapM), (u, outer) };
            }
            foreach (var limit in limits)
                foreach (var variant in VariantsOf(bp))
                {
                    var best = BestSite(layout, variant, bp.AllowMirror, limit);
                    if (best == null)
                        continue;
                    reason = null;
                    return Commit(layout, bp, variant, best.Value.Transform, best.Value.Mirrored);
                }
            reason = $"No room for a {bp.Name}: no site on the colony's ground keeps it clear of water, steep ground, the map's edge and other plots.";
            return null;
        }

        readonly record struct Site(ColonyTransform Transform, bool Mirrored, double Score);

        static Site? BestSite(ColonyLayoutDB layout, FacilityComplexBlueprint.VariantBlueprint variant, bool allowMirror, (Vec2 Outward, double Limit)? behind)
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
                        if (!Clear(layout, variant, transform, mirrored, behind, out double runwaySpread, out int graded))
                            continue;
                        // Ground that needs no earthworks first, then the flattest runway, then nearer the middle; ties go to the first tried.
                        double score = graded * 10 + runwaySpread * 1000 + edge / 1000;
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
        /// Whether ground takes a runway or a member's pad: as it is, or with earthworks where only its slope is too much and the natural fall
        /// across it is at most <see cref="ColonyTerrain.EarthworksSlopeLimit"/>; <see cref="Commit"/> then grades it flat.
        /// </summary>
        static bool Workable(FootprintCheck check)
            => check.Fits || check.Problem == FootprintProblem.TooSteep && check.SpreadSlope <= ColonyTerrain.EarthworksSlopeLimit + 1e-9;

        static bool Clear(ColonyLayoutDB layout, FacilityComplexBlueprint.VariantBlueprint variant, ColonyTransform t, bool mirrored, (Vec2 Outward, double Limit)? behind,
            out double runwaySpread, out int graded)
        {
            runwaySpread = 0;
            var terrain = layout.Terrain;
            var shapes = new List<Vec2[]>();
            graded = 0;
            if (behind is { } keep)
            {
                // The whole reserved boundary, as Commit makes it, no further along the spaceport complex's outward side than the limit.
                double minX = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = 0;
                foreach (var e in variant.Members.SelectMany(m => m.Envelopes))
                    (minX, maxX, maxY) = (Math.Min(minX, e.X - e.Length / 2), Math.Max(maxX, e.X + e.Length / 2), Math.Max(maxY, e.Y + e.Width / 2));
                if (variant.Runway is { } rw)
                    (minX, maxX, maxY) = (Math.Min(minX, rw.X - rw.MaxLength / 2), Math.Max(maxX, rw.X + rw.MaxLength / 2), Math.Max(maxY, rw.Y + rw.MaxWidth / 2));
                var boundary = ToColony(t, mirrored, (minX + maxX) / 2, maxY / 2, maxX - minX, maxY);
                if (boundary.Corners().Any(p => p.X * keep.Outward.X + p.Y * keep.Outward.Y > keep.Limit))
                    return false;
            }
            foreach (var member in variant.Members)
                foreach (var e in member.Envelopes)
                {
                    var rect = ToColony(t, mirrored, e.X, e.Y, e.Length, e.Width);
                    var fit = terrain.Check(rect, member.SlopeLimit);
                    if (!Workable(fit))
                        return false;
                    if (!fit.Fits)
                        graded++;
                    shapes.Add(rect.Corners());
                }
            if (variant.Runway is { } r)
            {
                var runway = ToColony(t, mirrored, r.X, r.Y, r.MaxLength, r.MaxWidth);
                var check = terrain.Check(runway, r.SlopeLimit);
                if (!Workable(check))
                    return false;
                if (!check.Fits)
                    graded++;
                runwaySpread = check.SpreadSlope;
                shapes.Add(runway.Corners());
                foreach (var zone in Approaches(t, mirrored, r))
                {
                    // An approach zone is open ground: it may cross water, but not leave the map or cross another plot.
                    var area = terrain.BuildableArea;
                    if (zone.Any(p => p.X < area.MinX || p.X > area.MaxX || p.Y < area.MinY || p.Y > area.MaxY))
                        return false;
                    shapes.Add(zone);
                }
            }
            foreach (var shape in shapes)
                if (Blocked(layout, shape, null))
                    return false;
            return true;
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
            double minX = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = 0;
            void Extent(double x, double length, double y, double width)
                => (minX, maxX, maxY) = (Math.Min(minX, x - length / 2), Math.Max(maxX, x + length / 2), Math.Max(maxY, y + width / 2));

            int n = 0;
            foreach (var member in variant.Members)
                foreach (var e in member.Envelopes)
                {
                    var envelope = ToColony(t, mirrored, e.X, e.Y, e.Length, e.Width);
                    layout.Plots.Add(new ColonyPlot
                    {
                        Id = $"{id}-plot-{n++}", Status = PlotStatus.Reserved, Role = member.Role, ComplexId = id, Envelope = envelope,
                    });
                    // Too steep as it is, but within the earthworks limit (BestSite): its pad is graded flat now, in the saved heights.
                    if (layout.Terrain.Check(envelope, member.SlopeLimit).Problem == FootprintProblem.TooSteep)
                        layout.Terrain.Grade(envelope);
                    Extent(e.X, e.Length, e.Y, e.Width);
                }
            if (variant.Runway is { } r)
            {
                var runway = ToColony(t, mirrored, r.X, r.Y, r.MaxLength, r.MaxWidth);
                layout.Plots.Add(new ColonyPlot { Id = $"{id}-runway", Status = PlotStatus.Reserved, Role = RunwayRole, ComplexId = id, Envelope = runway });
                // Likewise the runway.
                if (layout.Terrain.Check(runway, r.SlopeLimit).Problem == FootprintProblem.TooSteep)
                    layout.Terrain.Grade(runway);
                Extent(r.X, r.MaxLength, r.Y, r.MaxWidth);
                int z = 0;
                foreach (var zone in Approaches(t, mirrored, r))
                    layout.ClearanceZones.Add(new ColonyClearanceZone { Id = $"{id}-approach-{z++}", Kind = ClearanceKind.Approach, ComplexId = id, Polygon = zone.ToList() });
                var runwayCentre = runway.Centre;
                foreach (var pad in variant.LaunchPads)
                {
                    var at = Point(t, mirrored, pad.X, pad.Y);
                    var away = at - runwayCentre;
                    complex.LaunchPads.Add(new ColonyLaunchPad(at, Math.Atan2(away.Y, away.X)));
                }
            }
            int w = 0;
            foreach (var way in variant.Ways)
                layout.Roads.Add(new ColonyLayoutRoad
                {
                    Id = $"{id}-way-{w++}", Kind = way.Kind == "Taxiway" ? LayoutRoadKind.Taxiway : LayoutRoadKind.Service, WidthM = way.Width,
                    Points = new List<Vec2> { Point(t, mirrored, way.FromX, way.FromY), Point(t, mirrored, way.ToX, way.ToY) },
                });
            // The reserved boundary takes in the members, the runway and the gaps between them, from the anchor edge out.
            double length = maxX - minX;
            var boundary = ToColony(t, mirrored, (minX + maxX) / 2, maxY / 2, length, maxY);
            complex.ReservedBoundary = boundary.Corners().ToList();
            if (variant.GrowthDepth > 0)
            {
                var corridor = ToColony(t, mirrored, (minX + maxX) / 2, maxY + variant.GrowthDepth / 2, length, variant.GrowthDepth);
                complex.GrowthCorridor = layout.Terrain.Check(corridor, 1e9).Problem == FootprintProblem.OffMap ? null : corridor;
            }
            layout.Complexes.Add(complex);
            layout.LayoutRevision++;
            return complex;
        }

        // ----- life of a plot -----

        /// <summary>
        /// Claims a plot for a facility when its construction is accepted (<paramref name="built"/> false: queued) or when it is installed at once.
        /// The next free envelope of its role, in fixed order; when every complex of that kind is full, a new complex at the best site left. Null,
        /// with the reason, when none fits: nothing is spent then. A facility no complex takes gets null and no reason, and so does one of a
        /// complex not reserved at founding (all but the spaceport) when no complex of its kind fits: it stands alone by the terrain.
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
                // Only the spaceport's members must stay together; a copy of any other complex then stands alone by the terrain (no reason).
                if (complex == null)
                {
                    if (!bp.ReservedAtFounding)
                        reason = null;
                    return null;
                }
                plot = FreeEnvelope(layout, bp, templateId, kind, footprint);
                if (plot == null)
                {
                    Release(layout, complex);
                    reason = bp.ReservedAtFounding
                        ? $"A {bp.Name} has no envelope for this facility ({footprint.LengthM:0} x {footprint.WidthM:0} m); build another complex type or a smaller design."
                        : null;
                    return null;
                }
            }
            plot.Status = built ? PlotStatus.Built : PlotStatus.Queued;
            plot.InstallationId = installationId;
            plot.DesignId = designId;
            plot.Footprint = Anchored(layout, plot, footprint);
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
        public static string? Upgrade(ColonyLayoutDB layout, string oldInstallationId, string newInstallationId, string newDesignId, FacilityFootprint footprint)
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
            }
            var own = layout.Plots.First(p => p.InstallationId == oldInstallationId);
            own.InstallationId = newInstallationId;
            own.DesignId = newDesignId;
            own.Footprint = Anchored(layout, own, footprint);
            layout.LayoutRevision++;
            return null;
        }

        sealed record Growth(ColonyComplex Complex, List<(ColonyPlot Plot, RotatedRect Envelope)> Envelopes, RotatedRect? Corridor, List<Vec2> Boundary);

        static string? PlanUpgrade(ColonyLayoutDB layout, string installationId, FacilityFootprint footprint, out Growth? growth)
        {
            growth = null;
            var plot = layout.Plots.FirstOrDefault(p => p.InstallationId == installationId);
            if (plot == null)
                return null;
            var e = plot.Envelope;
            if (Fits(footprint, e.Length, e.Width))
                return null;
            const string another = " Build another complex for it.";
            if (footprint.LengthM > e.Length + 1e-9)
                return $"The upgrade is {footprint.LengthM:0} m long; its plot holds {e.Length:0} m along the complex, and only grows outward." + another;
            var complex = layout.Complexes.First(c => c.Id == plot.ComplexId);
            if (complex.GrowthCorridor is not { } corridor)
                return "The upgrade does not fit its plot, and the complex has no growth corridor (the map's edge)." + another;
            double grow = footprint.WidthM - e.Width;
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
                    if (other.Envelope.Overlaps(sweep) || moving.Any(m => (m.Envelope with { Centre = m.Envelope.Centre + outward * grow }).Overlaps(other.Envelope)))
                    {
                        if (other.InstallationId != null || other.Role == RunwayRole)
                            return $"The upgrade would grow onto the {other.Role}'s plot, which is in use." + another;
                        moving.Add(other);
                        more = true;
                    }
            }
            foreach (var m in moving)
                envelopes.Add((m, m.Envelope with { Centre = m.Envelope.Centre + outward * grow }));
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
            growth = new Growth(complex, envelopes, left, boundary);
            return null;
        }
    }
}
