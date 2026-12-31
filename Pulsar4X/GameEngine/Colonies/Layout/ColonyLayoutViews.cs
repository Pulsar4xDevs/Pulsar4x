using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Pulsar4X.Api;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>The colony layout as the colony window's <see cref="ColonyLayoutView"/>, and the signature it is cached on.</summary>
    public static class ColonyLayoutViews
    {
        /// <summary>The saved layout as the views read it: turned plots, road polylines with bridges, the terrain's rivers and the reserved outlines.</summary>
        public static ColonySavedLayoutView Of(ColonyLayoutDB layout)
        {
            static ColonyPointView P(Ships.Layout.Vec2 p) => new(p.X, p.Y);
            static List<ColonyPointView> Ps(IEnumerable<Ships.Layout.Vec2> points) => points.Select(P).ToList();
            var plots = layout.Plots.Select(p => new ColonyPlotView(p.Id, p.Status.ToString(), p.Role, p.ComplexId, p.InstallationId, p.DesignId,
                P(p.Envelope.Centre), p.Envelope.Length, p.Envelope.Width, p.Envelope.HeadingRad,
                p.Footprint is { } f ? P(f.Centre) : null, p.Footprint?.Length ?? 0, p.Footprint?.Width ?? 0)).ToList();
            var roads = layout.Roads.Select(r => new ColonyWayView(r.Id, r.Kind.ToString(), r.WidthM, Ps(r.Points),
                r.Bridges.Select(b => new ColonyBridgeView(P(b.FromM), P(b.ToM))).ToList(),
                r.OriginM is { } o ? P(o) : null, r.DestinationM is { } d ? P(d) : null)).ToList();
            var rivers = layout.Terrain.Rivers.Select(r => new ColonyWaterLineView(r.Kind.ToString(), r.HalfWidthM, Ps(r.CentreM))).ToList();
            var outlines = new List<ColonyOutlineView>();
            foreach (var complex in layout.Complexes)
            {
                outlines.Add(new ColonyOutlineView(complex.Id, "Complex", Ps(complex.ReservedBoundary)));
                if (complex.GrowthCorridor is { } corridor)
                    outlines.Add(new ColonyOutlineView(complex.Id + "-corridor", "Corridor", Ps(corridor.Corners())));
            }
            foreach (var zone in layout.ClearanceZones)
                outlines.Add(new ColonyOutlineView(zone.Id, zone.Kind.ToString(), Ps(zone.Polygon)));
            // Earthworks: each runway or pad graded flat, as far as its graded cells reach.
            int g = 0;
            foreach (var graded in layout.Terrain.Graded)
                outlines.Add(new ColonyOutlineView($"graded-{g++}", "Graded", Ps(graded.Pad.Expanded(layout.Terrain.CellM / 2).Corners())));
            var pads = layout.Complexes.SelectMany(c => c.LaunchPads.Select(p => new ColonyLaunchPadView(c.Id, P(p.PositionM), p.DownrangeRad))).ToList();
            return new ColonySavedLayoutView(layout.LayoutRevision, plots, roads, rivers, outlines) { LaunchPads = pads };
        }

        /// <summary>The colony's installations as the layout tab and the map draw them; the 3D models are made with the materials of <paramref name="data"/>.</summary>
        public static ColonyLayoutView Of(ColonyLayout layout, ModDataStore data)
        {
            var lots = new List<ColonyLotView>();
            foreach (var lot in layout.Lots)
            {
                var design = lot.Design;
                var cells = lot.Cells.Select(c => new ColonyCellView(c.RectM.Centre.X, c.RectM.Centre.Y, c.SlotIds.Count)).ToList();
                lots.Add(new ColonyLotView(design.UniqueID, design.Name, design.TemplateName ?? "", lot.Kind, lot.Count, lot.OperationalCount,
                    lot.Footprint.LengthM, lot.Footprint.WidthM, lot.Footprint.HeightM, design.MassPerUnit,
                    lot.RectM.MinX, lot.RectM.MinY, lot.RectM.Length, lot.RectM.Width, cells, Zones(lot)) { Solids = Solids(lot, data) });
            }
            var roads = layout.RoadsOrEmpty.Select(r => new ColonyRoadView(r.RectM.MinX, r.RectM.MinY, r.RectM.MaxX, r.RectM.MaxY, r.Bridge)).ToList();
            // The synthetic straight river is retired; rivers come from the colony's saved terrain (slice 5 draws them).
            return new ColonyLayoutView(layout.LengthM, layout.WidthM, lots, Side(layout), roads, null);
        }

        /// <summary>The side cut of the layout, as <see cref="ColonySceneBuilder"/> builds the damage scene from it.</summary>
        static ColonySideView Side(ColonyLayout layout)
        {
            var cut = ColonySideCut.Of(layout);
            var lots = new List<ColonySideLotView>();
            foreach (var side in cut.Lots)
            {
                var pieces = side.Elevation.Pieces.Select(p => new ColonyPieceView(p.Zone, p.RectM.X, p.RectM.Y, p.RectM.MaxX, p.RectM.MaxY, p.Shell, p.WallM)).ToList();
                var cuts = side.Elevation.Cuts.Select(c => new ColonyPieceView(-1, c.X, c.Y, c.MaxX, c.MaxY)).ToList();
                var cells = side.Cells.Select(c => new ColonyCellView(c.CentreX, 0, c.SlotIds.Count)).ToList();
                int index = -1;
                for (int i = 0; i < layout.Lots.Count; i++)
                    if (ReferenceEquals(layout.Lots[i], side.Lot))
                        index = i;
                lots.Add(new ColonySideLotView(index, side.MinX, side.MaxX, side.Elevation.TopM, cells, pieces, cuts));
            }
            return new ColonySideView(cut.LengthM, cut.TopM, cut.BottomM, ColonySceneBuilder.RegolithM, ColonySceneBuilder.GroundDepthM(cut), lots);
        }

        /// <summary>One copy's 3D model as <see cref="ColonySite3DBuilder"/> builds it: its pieces and the pits and shafts dug for it.</summary>
        static List<ColonySolidView> Solids(ColonyLot lot, ModDataStore data)
        {
            var site = ColonySite3DBuilder.Facility(lot.Design, lot.Shape, lot.Footprint, data);
            var solids = site.Pieces.Select(p => new ColonySolidView(p.Zone, p.Solid.ToString(), p.Min.X, p.Min.Y, p.Min.Z, p.Max.X, p.Max.Y, p.Max.Z, p.WallM)).ToList();
            foreach (var dig in site.Digs.Where(d => d.Kind is RiseForm.Pit or RiseForm.Shaft))
                solids.Add(new ColonySolidView(dig.Zone, dig.Kind.ToString(), dig.Min.X, dig.Min.Y, dig.Min.Z, dig.Max.X, dig.Max.Y, dig.Max.Z));
            return solids;
        }

        /// <summary>A lot's zones about its cell centre, with their materials and mass shares split as the damage scene splits them.</summary>
        static List<ColonyZoneView> Zones(ColonyLot lot)
        {
            var shape = lot.Shape;
            var result = new List<ColonyZoneView>();
            ZoneMassResult? masses = null;
            try
            {
                masses = ZoneMassNormalizer.Normalize(shape, lot.Design.ResourceCosts);
            }
            catch (ArgumentException)
            {
            }
            double total = masses?.Zones.Sum(z => (double)z.Total) ?? 0;
            double minSide = Math.Min(lot.Footprint.LengthM, lot.Footprint.WidthM);
            for (int i = 0; i < shape.Zones.Count; i++)
            {
                var zone = shape.Zones[i];
                var r = ColonySceneBuilder.ZoneRect(lot.Footprint, zone);
                string materials = "";
                double share = 0;
                if (masses != null && i < masses.Zones.Count)
                {
                    var zm = masses.Zones[i];
                    materials = string.Join(", ", zm.Masses.Where(m => m.Value > 0).OrderByDescending(m => m.Value)
                        .ThenBy(m => m.Key, StringComparer.Ordinal).Select(m => m.Key));
                    share = total > 0 ? zm.Total / total : 0;
                }
                result.Add(new ColonyZoneView(zone.Id, zone.Op.ToString().ToLowerInvariant(), r.X, r.Y, r.X + r.Width, r.Y + r.Height,
                    zone.Op == ZoneOp.Shell ? zone.Thickness * minSide : 0, zone.Contents, materials, share));
            }
            return result;
        }

        /// <summary>
        /// What the layout view depends on: each design, its version and its installed and operational counts. Equal signatures
        /// give equal views, so the projector rebuilds the view only when this changes.
        /// </summary>
        public static string Signature(ComponentInstancesDB instances)
        {
            var text = new StringBuilder();
            foreach (var (designId, list) in instances.ComponentsByDesign.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (list.Count == 0)
                    continue;
                text.Append(designId).Append(':').Append(list[0].Design.DesignVersion).Append(':').Append(list.Count).Append(':')
                    .Append(list.Count(i => i.IsEnabled && i.IsWorking)).Append('|');
            }
            return text.ToString();
        }
    }
}
