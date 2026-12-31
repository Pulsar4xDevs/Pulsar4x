using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Pulsar4X.Api;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>The colony layout as the colony window's <see cref="ColonyLayoutView"/>, and the signature it is cached on.</summary>
    public static class ColonyLayoutViews
    {
        public static ColonyLayoutView Of(ColonyLayout layout)
        {
            var lots = new List<ColonyLotView>();
            foreach (var lot in layout.Lots)
            {
                var design = lot.Design;
                var cells = lot.Cells.Select(c => new ColonyCellView(c.RectM.Centre.X, c.RectM.Centre.Y, c.SlotIds.Count)).ToList();
                lots.Add(new ColonyLotView(design.UniqueID, design.Name, design.TemplateName ?? "", lot.Kind, lot.Count, lot.OperationalCount,
                    lot.Footprint.LengthM, lot.Footprint.WidthM, lot.Footprint.HeightM, design.MassPerUnit,
                    lot.RectM.MinX, lot.RectM.MinY, lot.RectM.Length, lot.RectM.Width, cells, Zones(lot)));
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
