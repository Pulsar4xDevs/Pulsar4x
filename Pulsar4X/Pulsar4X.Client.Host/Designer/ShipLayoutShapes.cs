using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Client
{
    /// <summary>
    /// One zone of a placed component in the ship's plan frame (+X fore, +Y port, metres). <see cref="RimM"/> is the wall
    /// thickness of a shell zone, 0 for the others. <see cref="OutlineM"/> is the nozzle outline of a bell zone (flat x,y metres,
    /// counter-clockwise), null for the others.
    /// </summary>
    public sealed record ZonePiece(ShapeZone Zone, RectM Bounds, double RimM, double[]? OutlineM = null);

    /// <summary>The members of a support's truss on the plan (<see cref="ShipLayoutShapes.Truss"/>).</summary>
    public enum TrussMember { Chord, Rung, Diagonal }

    /// <summary>One member of a support's truss on the plan, from <see cref="A"/> to <see cref="B"/> (metres, ship frame).</summary>
    public readonly record struct TrussLine(Vec2 A, Vec2 B, TrussMember Member);

    /// <summary>
    /// Ship designer 1224: the cone a placed part needs clear (an engine's exhaust, a gun's field of fire, a sensor's view) on the plan,
    /// and whether a part or the hull stands in it. Other cones and docking zones may.
    /// </summary>
    public sealed record ClearCone(string SlotId, CoreCategory Category, Polygon2 RegionM, bool Blocked);

    /// <summary>A hardpoint of a placed component, in the ship's plan frame.</summary>
    public sealed record HardpointPiece(ShapeHardpoint Hardpoint, Vec2 Point);

    /// <summary>
    /// The pure side of drawing a component's multi-zone shape in the ship layout view: where each zone of a
    /// <see cref="ComponentShapeSpec"/> lies once the component is placed (and turned) on the ship, which zone is under a point,
    /// and what tint a zone gets. Mirrors how the damage scene builder cuts a placed component into blocks, so the layout view
    /// shows the same machinery the damage engine will see.
    /// </summary>
    public static class ShipLayoutShapes
    {
        /// <summary>The component's own length (along its X) and width before the placement's rotation.</summary>
        public static (double LengthM, double WidthM) Envelope(SlotPlacement placement) => ZonePlacement.Envelope(placement);

        /// <summary>A zone's rectangle in the ship frame (see <see cref="ZonePlacement.ZoneBounds"/>).</summary>
        public static RectM ZoneBounds(SlotPlacement placement, ShapeZone zone) => ZonePlacement.ZoneBounds(placement, zone);

        static Vec2 Turn(SlotPlacement placement, double u, double v) => ZonePlacement.Turn(placement, u, v);

        /// <summary>Every zone of <paramref name="spec"/> where it lies on the ship, in paint order (later covers earlier).</summary>
        public static List<ZonePiece> Project(SlotPlacement placement, ComponentShapeSpec spec)
        {
            var (lengthM, widthM) = Envelope(placement);
            var pieces = new List<ZonePiece>(spec.Zones.Count);
            foreach (var zone in spec.Zones)
            {
                double rim = zone.Op == ZoneOp.Shell ? zone.Thickness * Math.Min(lengthM, widthM) : 0;
                var outline = zone.Op == ZoneOp.Bell ? ShipExternalParts.ZonePolygon(placement, zone) : null;
                pieces.Add(new ZonePiece(zone, ZoneBounds(placement, zone), rim, outline));
            }
            return pieces;
        }

        /// <summary>
        /// The clear cone of every outer part of <paramref name="layout"/> that needs one, as the layout check sees it: blocked when
        /// <paramref name="check"/> says so. A scanner on the hull's spine looks up or down, not across the plan, so it has none here.
        /// </summary>
        public static List<ClearCone> Cones(ShipLayout layout, IReadOnlyList<LayoutSlotInput> inputs, ResolvedLayoutStyle style, LayoutValidationResult check)
        {
            var settings = style.ApplyTo(LayoutSettings.Default);
            var cones = new List<ClearCone>();
            foreach (var input in inputs.Where(i => LayoutRules.ClassifyKind(i) != LayoutMountKind.Internal))
            {
                if (layout.Find(input.SlotId) is not { OnSpine: false } slot)
                    continue;
                var face = LayoutRules.PlacedFace(input, slot.RectM, layout.ArmorOutlineM, style);
                if (LayoutRules.EffectiveArc(input, LayoutRules.ClassifyKind(input), slot.RectM, face, settings) is { } arc)
                    cones.Add(new ClearCone(input.SlotId, input.Category, LayoutRules.ArcPolygon(slot.RectM, arc, slot.TiltDeg),
                        check.Has(LayoutIssueCode.BlockedClearArc, input.SlotId)));
            }
            return cones;
        }

        /// <summary>The hardpoints of <paramref name="spec"/> on the ship. A hardpoint's own Y is 0 at the port edge.</summary>
        public static List<HardpointPiece> Hardpoints(SlotPlacement placement, ComponentShapeSpec spec)
        {
            var (lengthM, widthM) = Envelope(placement);
            var c = placement.RectM.Centre;
            var list = new List<HardpointPiece>(spec.Hardpoints.Count);
            foreach (var hardpoint in spec.Hardpoints)
            {
                var p = Turn(placement, (hardpoint.X - 0.5) * lengthM, (0.5 - hardpoint.Y) * widthM);
                list.Add(new HardpointPiece(hardpoint, new Vec2(c.X + p.X, c.Y + p.Y)));
            }
            return list;
        }

        /// <summary>
        /// The topmost zone under <paramref name="point"/>, or null. A disc only counts inside its ellipse and a shell only on its
        /// rim, so what lies inside a shell (its contents) is found behind it.
        /// </summary>
        public static ZonePiece? ZoneAt(IReadOnlyList<ZonePiece> pieces, Vec2 point)
        {
            for (int i = pieces.Count - 1; i >= 0; i--)
            {
                var piece = pieces[i];
                var r = piece.Bounds;
                if (point.X < r.MinX || point.X > r.MaxX || point.Y < r.MinY || point.Y > r.MaxY)
                    continue;
                switch (piece.Zone.Op)
                {
                    case ZoneOp.Disc:
                    {
                        double rx = r.Length / 2, ry = r.Width / 2;
                        if (rx <= 0 || ry <= 0)
                            continue;
                        double dx = (point.X - r.Centre.X) / rx, dy = (point.Y - r.Centre.Y) / ry;
                        if (dx * dx + dy * dy > 1)
                            continue;
                        break;
                    }
                    case ZoneOp.Shell:
                    {
                        double rim = Math.Min(piece.RimM, Math.Min(r.Length, r.Width) / 2);
                        bool inside = point.X > r.MinX + rim && point.X < r.MaxX - rim && point.Y > r.MinY + rim && point.Y < r.MaxY - rim;
                        if (inside)
                            continue;
                        break;
                    }
                }
                return piece;
            }
            return null;
        }

        /// <summary>The tint of a contents zone ("fuel", "crew"...); null for structure.</summary>
        public static Vector4? ContentsColour(string? contents) => contents switch
        {
            null => null,
            // Fuel as the 3D view draws a tank's contents: its colour (green) paler (designer-fixes-1218 item 2).
            "fuel" => new Vector4(PartColours.Contents(PartColours.Of("FuelTank")!.Value), 1f),
            "cargo" => new Vector4(0.72f, 0.55f, 0.30f, 1f),
            "crew" => new Vector4(PartColours.Contents(PartColours.Of("Bridge")!.Value), 1f),
            "coolant" => new Vector4(0.30f, 0.70f, 1.00f, 1f),
            "explosive" or "ordnance" => new Vector4(0.95f, 0.25f, 0.25f, 1f),
            "electronics" => new Vector4(0.30f, 0.90f, 0.90f, 1f),
            "machinery" => new Vector4(0.70f, 0.72f, 0.80f, 1f),
            _ => new Vector4(0.65f, 0.40f, 0.85f, 1f),
        };

        /// <summary>
        /// The colour of a zone: contents by what they hold, structure in the component's category colour, lighter or darker by its
        /// main resource so zones of one material match and different ones tell apart (a wall a little darker than a block).
        /// </summary>
        public static Vector4 ZoneColour(ShapeZone zone, Vector4 category)
        {
            var contents = ContentsColour(zone.Contents);
            if (contents != null)
                return contents.Value;
            string main = zone.Resources.Where(r => r.Value > 0).OrderByDescending(r => r.Value).ThenBy(r => r.Key, StringComparer.Ordinal)
                .Select(r => r.Key).FirstOrDefault() ?? "";
            // A stable shade from the resource id (string.GetHashCode changes between runs).
            uint hash = 2166136261;
            foreach (char c in main)
                hash = (hash ^ c) * 16777619;
            float shade = main.Length == 0 ? 0.85f : 0.62f + (hash % 100) / 100f * 0.38f;
            if (zone.Op == ZoneOp.Shell)
                shade *= 0.8f;
            return new Vector4(Math.Min(1f, category.X * shade), Math.Min(1f, category.Y * shade), Math.Min(1f, category.Z * shade), 1f);
        }

        /// <summary>
        /// Designer-fixes-1218 item 1: a structural support seen from above as a truss, in the plan frame (metres), as the 3D view
        /// draws it (<see cref="Pulsar4X.Damage.DesignModel3D.Truss"/>): its two chords (two of its four struts, along the gap it spans,
        /// across the ship for a radial one), a rung across at the end of each bay, and a diagonal across each bay, turned the other way
        /// each bay. As many bays as the 3D truss (<see cref="Pulsar4X.Damage.DesignModel3D.TrussBays"/>).
        /// </summary>
        public static List<TrussLine> Truss(SupportStrut support)
        {
            var r = support.PlanRect;
            double spread = support.Radial ? r.Length : r.Width;
            double length = support.Radial ? r.Width : r.Length;
            double d = Math.Min(support.StrutDiameterM, spread / 2);
            double offset = Math.Max(0, spread / 2 - d / 2);
            var c = r.Centre;
            // (along, across) in the truss's own frame, from its middle, to the plan.
            Vec2 At(double along, double across) => support.Radial ? new Vec2(c.X + across, c.Y + along) : new Vec2(c.X + along, c.Y + across);
            var lines = new List<TrussLine>();
            foreach (int side in new[] { 1, -1 })
                lines.Add(new TrussLine(At(-length / 2, side * offset), At(length / 2, side * offset), TrussMember.Chord));
            int bays = Pulsar4X.Damage.DesignModel3D.TrussBays(length, offset);
            double bay = length / bays;
            for (int k = 0; k <= bays; k++)
            {
                double along = -length / 2 + k * bay;
                lines.Add(new TrussLine(At(along, -offset), At(along, offset), TrussMember.Rung));
                if (k == bays)
                    continue;
                int turn = k % 2 == 0 ? 1 : -1;
                lines.Add(new TrussLine(At(along, -turn * offset), At(along + bay, turn * offset), TrussMember.Diagonal));
            }
            return lines;
        }

        /// <summary>Whether a component whose smaller side is <paramref name="minSidePx"/> pixels wide is big enough to draw its zones.</summary>
        public static bool ShowDetail(float minSidePx) => minSidePx >= 8f;
    }

    /// <summary>
    /// How the layout view is zoomed and panned relative to the fitted plan: a zoom factor about the canvas centre (1 is the fit)
    /// and a pan in pixels on top of that. All pure, so the maths is testable without a canvas.
    /// </summary>
    public readonly record struct PlanViewport(float Zoom, Vector2 Pan)
    {
        public const float MinZoom = 0.5f;
        public const float MaxZoom = 64f;

        /// <summary>The whole plan fitted to the canvas.</summary>
        public static PlanViewport Fit => new(1f, Vector2.Zero);

        public bool IsFit => Zoom == 1f && Pan == Vector2.Zero;

        /// <summary>Zoom as a whole percent of the fit, for the readout.</summary>
        public int Percent => (int)Math.Round(Zoom * 100f);

        /// <summary>The fitted transform of a canvas with this zoom and pan applied. The nose stays left and port down.</summary>
        public PlanTransform Apply(PlanTransform fit, Vector2 canvasOrigin, Vector2 canvasSize)
        {
            var c = canvasOrigin + canvasSize / 2;
            return new PlanTransform(c + (fit.Origin - c) * Zoom + Pan, fit.MaxX, fit.MinY, fit.Scale * Zoom);
        }

        /// <summary>Zoomed by <paramref name="factor"/> so the plan point under <paramref name="cursor"/> stays under it.</summary>
        public PlanViewport ZoomAt(Vector2 cursor, Vector2 canvasOrigin, Vector2 canvasSize, float factor)
        {
            float zoom = Math.Clamp(Zoom * factor, MinZoom, MaxZoom);
            var c = canvasOrigin + canvasSize / 2;
            var d = cursor - c;
            return new PlanViewport(zoom, d - (d - Pan) * (zoom / Zoom));
        }

        /// <summary>Zoomed by <paramref name="factor"/> about the canvas centre.</summary>
        public PlanViewport Zoomed(float factor)
        {
            float zoom = Math.Clamp(Zoom * factor, MinZoom, MaxZoom);
            return new PlanViewport(zoom, Pan * (zoom / Zoom));
        }

        public PlanViewport Panned(Vector2 delta) => this with { Pan = Pan + delta };

        /// <summary>One mouse-wheel notch as a zoom factor.</summary>
        public static float WheelFactor(float wheel) => (float)Math.Pow(1.15, wheel);
    }
}
