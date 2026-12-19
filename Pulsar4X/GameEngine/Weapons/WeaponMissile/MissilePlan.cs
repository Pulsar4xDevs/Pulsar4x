using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// A missile design's plan view for the map's true-scale drawing, in the missile frame (+X nose, +Y port, metres, centred on
    /// the body), as flat x,y arrays like a ship's hull outline: the casing outline (body cylinder and rounded nose, see
    /// <see cref="MissileNoseProfile"/>), the seams where its sections meet, and the parts that show on the outside (the engine
    /// nozzle bell, and every zone of a part whose Shape is Surface mounted, such as fins). Built once per design and shared.
    /// </summary>
    public sealed class MissilePlan
    {
        /// <summary>The casing outline, counter-clockwise, not closed.</summary>
        public double[] OutlineM { get; }

        /// <summary>One line across the casing where each section meets the next, as x,y0,x,y1 quads.</summary>
        public double[] SeamsM { get; }

        /// <summary>The parts drawn over the casing.</summary>
        public ExternalPartShape[] Parts { get; }

        public double LengthM { get; }
        public double DiameterM { get; }

        public MissilePlan(double[] outlineM, double[] seamsM, ExternalPartShape[] parts, double lengthM, double diameterM)
        {
            OutlineM = outlineM;
            SeamsM = seamsM;
            Parts = parts;
            LengthM = lengthM;
            DiameterM = diameterM;
        }
    }

    /// <summary>One body section placed along the missile frame: x from its tail to its nose end, metres.</summary>
    public readonly record struct MissilePlacedSection(MissileBodySection Section, double TailX, double NoseX);

    /// <summary>Builds <see cref="MissilePlan"/>s from a missile's body (<see cref="MissileBody"/>). No UI.</summary>
    public static class MissilePlans
    {
        /// <summary>
        /// Where a part goes in the stack, nose (0) to tail: guidance, warhead, payload bay, anything else, the fuel tank
        /// (<paramref name="design"/> null), the engine. The same order as the Missile Designer's stack view.
        /// </summary>
        public static int StackRank(ComponentDesign? design)
        {
            if (design == null)
                return 4;
            OrdnancePayloadAtb? payload = null;
            foreach (var atb in design.AttributesByType.Values)
            {
                if (atb is OrdnancePayloadAtb p)
                {
                    payload = p;
                    break;
                }
            }
            if (payload is OrdnanceSubmunitionsPayload)
                return 2;
            if (payload != null)
                return 1;
            if (design.HasAttribute<NewtonionThrustAtb>())
                return 5;
            if (design.HasAttribute<ElectronicsSuite>() || design.HasAttribute<SensorReceiverAtb>())
                return 0;
            return 3;
        }

        /// <summary>
        /// The body's sections nose to tail (<see cref="StackRank"/>, sections of one rank in their own order), each placed at its
        /// own length, in the missile frame centred on the body: the first from +L/2 back, the last ending at -L/2.
        /// </summary>
        public static List<MissilePlacedSection> Place(MissileBodyGeometry body)
        {
            var order = new List<(MissileBodySection section, int index)>();
            for (int i = 0; i < body.Sections.Count; i++)
                order.Add((body.Sections[i], i));
            order.Sort((a, b) =>
            {
                int byRank = StackRank(a.section.Design).CompareTo(StackRank(b.section.Design));
                return byRank != 0 ? byRank : a.index.CompareTo(b.index);
            });

            double length = body.Length_m;
            var placed = new List<MissilePlacedSection>(order.Count);
            double x = length / 2;
            for (int i = 0; i < order.Count; i++)
            {
                double tail = i == order.Count - 1 ? -length / 2 : x - Math.Max(0, order[i].section.Length_m);
                placed.Add(new MissilePlacedSection(order[i].section, tail, x));
                x = tail;
            }
            return placed;
        }

        /// <summary>The plan of a missile design (its <see cref="OrdnanceDesign.Body"/>); parts are shaped with <paramref name="data"/>'s templates.</summary>
        public static MissilePlan Of(OrdnanceDesign design, ModDataStore? data) => Build(design.Body, data);

        /// <summary>
        /// The plan of <paramref name="body"/>: its casing outline, its section seams and its outside parts. A body with no size
        /// gets an empty plan.
        /// </summary>
        public static MissilePlan Build(MissileBodyGeometry body, ModDataStore? data)
        {
            double length = body.Length_m, diameter = body.Diameter_m;
            var outline = MissileNoseProfile.BodyOutline(length, diameter);
            if (outline.Length == 0)
                return new MissilePlan(outline, Array.Empty<double>(), Array.Empty<ExternalPartShape>(), 0, 0);

            var placed = Place(body);
            double radius = diameter / 2;
            double nose = MissileNoseProfile.Length_m(length, diameter);
            double HalfWidthAt(double x)
            {
                double fromTip = length / 2 - x;
                return fromTip >= nose || nose <= 0 ? radius : radius * MissileNoseProfile.HalfWidthFraction(fromTip / nose);
            }

            var seams = new List<double>();
            for (int i = 1; i < placed.Count; i++)
            {
                double x = placed[i].NoseX;
                double h = HalfWidthAt(x);
                if (x > -length / 2 + 1e-9 && x < length / 2 - 1e-9 && h > 0)
                    seams.AddRange(new[] { x, -h, x, h });
            }

            var parts = new List<ExternalPartShape>();
            for (int i = 0; i < placed.Count; i++)
            {
                var (section, tail, noseX) = placed[i];
                if (section.Design is not { } design || noseX - tail <= 0)
                    continue;
                var spec = data != null ? ShipDesignLayout.TemplateShapeOf(design, data) : null;
                if (spec == null || spec.Zones.Count == 0)
                    continue;
                // Nearly every missile part goes through the casing (External: the seeker, the engine); only a part mounted on
                // the outside (Surface: fins, antennas) shows whole. A nozzle bell shows on any part.
                bool outside = spec.Placement.Exposure == ShapeExposure.Surface;
                var kind = ShipExternalParts.KindOf(ShipDesignLayout.CategoryOf(design));
                double width = Math.Min(section.Diameter_m > 0 ? section.Diameter_m : diameter, diameter);
                var slot = new SlotPlacement
                {
                    SlotId = "missile.section." + i,
                    ComponentDesignId = design.UniqueID,
                    RectM = RectM.FromMinMax(tail, -width / 2, noseX, width / 2),
                    RotationDeg = 0,
                };
                foreach (var zone in spec.Zones)
                {
                    if (zone.Op == ZoneOp.Bell)
                        parts.Add(new ExternalPartShape(ExternalPartKind.Engine, true, ShipExternalParts.ZonePolygon(slot, zone), -1, 0, slot.SlotId));
                    else if (outside)
                        parts.Add(new ExternalPartShape(kind, true, ShipExternalParts.ZonePolygon(slot, zone), -1, 0, slot.SlotId));
                }
            }
            return new MissilePlan(outline, seams.ToArray(), parts.ToArray(), length, diameter);
        }
    }
}
