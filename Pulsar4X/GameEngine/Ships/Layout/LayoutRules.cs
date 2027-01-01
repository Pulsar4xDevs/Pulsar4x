using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Layout;

/// <summary>A clear arc worked out for one placed slot: a single direction, a half angle and a range in metres.</summary>
public readonly record struct ResolvedArc(LayoutFace Direction, double HalfAngleDeg, double RangeM);

/// <summary>
/// Rules shared by <see cref="AutoLayoutSolver"/> and <see cref="LayoutValidator"/>, so both read a slot the same way.
/// Plan-view coordinates: +X fore, +Y port (see <see cref="ShipLayout"/>).
/// </summary>
public static class LayoutRules
{
    /// <summary>Depth of the plan-view slice for a hull of diameter <paramref name="hullDiameterM"/>: PI * D / 4.</summary>
    public static double SliceDepthM(double hullDiameterM) => Math.PI * hullDiameterM / 4.0;

    /// <summary>Plan-view footprint of a component: VolumeM3 / SliceDepthM * SliceAreaScale.</summary>
    public static double SliceAreaM2(double volumeM3, double sliceDepthM, double sliceAreaScale)
        => volumeM3 / sliceDepthM * sliceAreaScale;

    /// <summary>
    /// The part's own length, width and height (job component-shapes): its <see cref="LayoutSlotInput.LengthM"/>,
    /// <see cref="LayoutSlotInput.WidthM"/> and <see cref="LayoutSlotInput.HeightM"/> when given; else the default box of its volume,
    /// <see cref="LayoutSlotInput.AspectHint"/> long (or <see cref="LayoutSlotInput.PreferredLengthM"/>), as tall as wide.
    /// </summary>
    public static (double Length, double Width, double Height) OwnSize(LayoutSlotInput slot)
    {
        if (slot.LengthM is > 0 && slot.WidthM is > 0 && slot.HeightM is > 0)
            return (slot.LengthM.Value, slot.WidthM.Value, slot.HeightM.Value);
        double volume = Math.Max(0, slot.VolumeM3);
        double preferred = slot.PreferredLengthM ?? 0;
        if (preferred > 0)
        {
            double side = Math.Sqrt(volume / preferred);
            return (preferred, side, side);
        }
        double aspect = slot.AspectHint > 0 ? slot.AspectHint : 1.0;
        double k = Math.Cbrt(volume / aspect);
        return (aspect * k, k, k);
    }

    /// <summary>
    /// Job solar-mounts-layout-1219: whether the slot may stand on the hull's spine (<see cref="SlotPlacement.Spine"/>): a solar
    /// panel outside the armour, not mounted on another part. Such a panel does so unless the player mounted it on a side
    /// (<see cref="LayoutSlotInput.SideMount"/>). Job dorsal-ventral-sensors-1219: also a sensor or survey scanner
    /// (<see cref="LayoutSlotInput.Scanner"/>) that is not inside the armour and not mounted on another part, when the player
    /// mounts it there (<see cref="LayoutSlotInput.Spine"/>). Item 47 R3: and a part that may sit on top of the hull
    /// (<see cref="LayoutSlotInput.DorsalMount"/>, a Command Room), dorsal only (<see cref="CanMountVentral"/>).
    /// </summary>
    public static bool CanMountOnSpine(LayoutSlotInput slot)
    {
        if (slot.MountedOnSlotId != null)
            return false;
        var kind = ClassifyKind(slot);
        if (slot.Category == CoreCategory.Solar)
            return kind is LayoutMountKind.External or LayoutMountKind.Surface;
        return (slot.Scanner || slot.DorsalMount) && kind != LayoutMountKind.Internal;
    }

    /// <summary>Item 47 R3: whether a slot that may stand on the spine may hang under the hull too; a Command Room may not.</summary>
    public static bool CanMountVentral(LayoutSlotInput slot) => CanMountOnSpine(slot) && (slot.Scanner || slot.Category == CoreCategory.Solar);

    /// <summary>
    /// Job dorsal-ventral-sensors-1219: whether the slot stands on the spine unless the player mounted it elsewhere (a solar panel,
    /// <see cref="LayoutSlotInput.SideMount"/>), rather than only when the player mounted it there (a scanner,
    /// <see cref="LayoutSlotInput.Spine"/>).
    /// </summary>
    public static bool SpineByDefault(LayoutSlotInput slot) => slot.Category == CoreCategory.Solar;

    /// <summary>Whether the layout stands the slot on the hull's spine: it may (<see cref="CanMountOnSpine"/>), and it is a solar panel not mounted on a side or a scanner mounted dorsal or ventral.</summary>
    public static bool StandsOnSpine(LayoutSlotInput slot)
        => CanMountOnSpine(slot) && (SpineByDefault(slot) ? !slot.SideMount : slot.Spine != SpineMount.None);

    public static bool IsValidRotation(int rotationDeg)
        => rotationDeg == 0 || rotationDeg == 90 || rotationDeg == 180 || rotationDeg == 270;

    /// <summary>The slot's mount kind, with <see cref="LayoutMountKind.Auto"/> worked out from its category.</summary>
    public static LayoutMountKind ClassifyKind(LayoutSlotInput slot)
    {
        if (slot.MountKind != LayoutMountKind.Auto)
            return slot.MountKind;
        return slot.Category switch
        {
            CoreCategory.Engines => LayoutMountKind.Straddle,
            CoreCategory.Weapons => LayoutMountKind.Straddle,
            CoreCategory.Solar => LayoutMountKind.External,
            CoreCategory.Radiator => LayoutMountKind.External,
            CoreCategory.Antenna => LayoutMountKind.External,
            _ => LayoutMountKind.Internal,
        };
    }

    /// <summary>
    /// Faces the slot may be exposed on. Engines default to aft, solar to the style's SolarFace, sensors to its SensorFace,
    /// weapons to any face, and the rest to port, starboard or fore. A slot's own faces are narrowed by the style face for solar and sensors,
    /// unless that leaves nothing, in which case the slot's own faces stand. Ship designer 1224: an engine with a plume
    /// (<see cref="HasPlume"/>) may also stand on a side, as a pod or nacelle, still firing aft; what it needs is a clear plume.
    /// </summary>
    public static LayoutFace AllowedFaces(LayoutSlotInput slot, ResolvedLayoutStyle style)
    {
        LayoutFace styleFace = slot.Category switch
        {
            CoreCategory.Solar => style.SolarFace,
            CoreCategory.Sensors => style.SensorFace,
            _ => LayoutFace.None,
        };
        if (HasPlume(slot))
            return (slot.AllowedFaces == LayoutFace.None ? LayoutFace.Aft : slot.AllowedFaces) | LayoutFace.Both;
        if (slot.AllowedFaces == LayoutFace.None)
        {
            if (styleFace != LayoutFace.None)
                return styleFace;
            // Weapons may face aft too (a large one goes in the aft row, job designer-3d item 11).
            return slot.Category switch
            {
                CoreCategory.Weapons => LayoutFace.Both | LayoutFace.Fore | LayoutFace.Aft,
                _ => LayoutFace.Both | LayoutFace.Fore,
            };
        }
        var narrowed = slot.AllowedFaces & styleFace;
        return narrowed != LayoutFace.None ? narrowed : slot.AllowedFaces;
    }

    /// <summary>Ship designer 1224: an engine through or outside the armour, whose exhaust needs a clear cone aft of it wherever it stands.</summary>
    public static bool HasPlume(LayoutSlotInput slot) => slot.Category == CoreCategory.Engines && ClassifyKind(slot) != LayoutMountKind.Internal;

    /// <summary>
    /// How the armour is wrapped round a slot on <paramref name="face"/>: as its own <see cref="ClassifyKind"/>, except that an
    /// engine on a side stands outside it (a pod on struts), since armour drawn out round it would lie in its plume.
    /// </summary>
    public static LayoutMountKind HullKind(LayoutSlotInput slot, LayoutFace face)
        => HasPlume(slot) && face is LayoutFace.Port or LayoutFace.Starboard ? LayoutMountKind.External : ClassifyKind(slot);

    /// <summary>The rotation of a slot on <paramref name="face"/>: turned to point out of it, except that an engine always fires aft.</summary>
    public static int RotationOn(LayoutSlotInput slot, LayoutFace face) => RotationFor(NaturalFace(slot), HasPlume(slot) ? LayoutFace.Aft : face);

    /// <summary>
    /// How much further out than <paramref name="rect"/> an engine on side <paramref name="face"/> must stand for its plume to pass
    /// clear of <paramref name="armour"/> (a nacelle beside a hull that runs on aft of it), metres; 0 for any other slot or face.
    /// </summary>
    public static double PlumeStandoffM(LayoutSlotInput slot, RectM rect, LayoutFace face, Polygon2 armour, LayoutSettings settings)
    {
        if (!HasPlume(slot) || face is not (LayoutFace.Port or LayoutFace.Starboard) || EffectiveArc(slot, ClassifyKind(slot), rect, face, settings) is not { } plume)
            return 0;
        var outward = Direction(face);
        bool Clear(double d) => armour.IntersectionArea(ArcPolygon(rect with { Centre = rect.Centre + outward * d }, plume)) <= settings.AreaToleranceM2;
        if (Clear(0))
            return 0;
        double lo = 0, hi = armour.Bounds.Width + rect.Width + plume.RangeM * Math.Tan(plume.HalfAngleDeg * Math.PI / 180);
        while (hi - lo > settings.DistanceToleranceM)
        {
            double mid = (lo + hi) / 2;
            if (Clear(mid))
                hi = mid;
            else
                lo = mid;
        }
        return hi;
    }

    /// <summary>
    /// Ship designer 1224: the placed parts that stand out of the parts list's order (<see cref="LayoutSlotInput.ListOrder"/>): a pair of
    /// slots of an earlier (<c>Before</c>) and a later (<c>After</c>) row whose centres along the ship are the wrong way round, by more
    /// than <paramref name="toleranceM"/>. Level centres are in order.
    /// </summary>
    public static IEnumerable<(string Before, string After)> OutOfListOrder(ShipLayout layout, IReadOnlyList<LayoutSlotInput> inputs, double toleranceM = 1e-3)
    {
        var placed = inputs.Select(i => (i.SlotId, i.ListOrder, X: layout.Find(i.SlotId)?.RectM.Centre.X)).Where(p => p.X != null).ToList();
        return placed.SelectMany(a => placed.Where(b => a.ListOrder < b.ListOrder && a.X < b.X - toleranceM).Select(b => (a.SlotId, b.SlotId)));
    }

    /// <summary>
    /// The face of the armour <paramref name="outline"/> a placed slot counts as on: <see cref="OutwardFace"/>, or at a step or corner of
    /// the contour the face of the hull's bounding box (<see cref="FaceOf"/>) when only that one is allowed it.
    /// </summary>
    public static LayoutFace PlacedFace(LayoutSlotInput slot, RectM rect, Polygon2 outline, ResolvedLayoutStyle style)
    {
        var allowed = AllowedFaces(slot, style);
        var face = OutwardFace(rect, outline);
        var boxFace = FaceOf(rect, outline);
        return (allowed & face) == 0 && (allowed & boxFace) != 0 ? boxFace : face;
    }

    /// <summary>
    /// The clear arc this slot needs, placed as <paramref name="rect"/> on <paramref name="placedFace"/>, or null.
    /// Engines that are not internal get a default aft plume.
    /// </summary>
    public static ResolvedArc? EffectiveArc(LayoutSlotInput slot, LayoutMountKind kind, RectM rect, LayoutFace placedFace, LayoutSettings settings)
    {
        var arc = slot.ClearArc;
        if (arc == null && slot.Category == CoreCategory.Engines && kind != LayoutMountKind.Internal)
            arc = new ClearArcRequirement(LayoutFace.Aft, settings.DefaultPlumeHalfAngleDeg, 0);
        if (arc == null)
            return null;
        var direction = arc.Direction != LayoutFace.None ? arc.Direction : slot.Category == CoreCategory.Engines ? LayoutFace.Aft : placedFace;
        if (direction != LayoutFace.Fore && direction != LayoutFace.Aft && direction != LayoutFace.Port && direction != LayoutFace.Starboard)
            return null;
        double extent = direction == LayoutFace.Fore || direction == LayoutFace.Aft ? rect.Length : rect.Width;
        double range = arc.RangeM > 0 ? arc.RangeM : settings.DefaultArcRangeFactor * extent;
        if (!(range > 0))
            return null;
        return new ResolvedArc(direction, Math.Clamp(arc.HalfAngleDeg, 0, 80), range);
    }

    /// <summary>Unit vector out of a single face.</summary>
    public static Vec2 Direction(LayoutFace face) => face switch
    {
        LayoutFace.Fore => new Vec2(1, 0),
        LayoutFace.Aft => new Vec2(-1, 0),
        LayoutFace.Port => new Vec2(0, 1),
        LayoutFace.Starboard => new Vec2(0, -1),
        _ => throw new ArgumentOutOfRangeException(nameof(face), face, "Need a single face."),
    };

    /// <summary>
    /// The face a slot's own frame points out of at rotation 0 (the frame of its template's Shape: +X fore, +Y port). It is the
    /// first of the slot's own faces in the order fore, aft, port, starboard; with none, aft for engines, port for solar,
    /// radiators and antennas (wings drawn long across the hull), else fore. A weapon whose template allows fore, port and
    /// starboard points fore, so on port it is turned a quarter turn to point out of port.
    /// </summary>
    public static LayoutFace NaturalFace(LayoutSlotInput slot)
    {
        var faces = slot.AllowedFaces;
        if (faces == LayoutFace.None)
        {
            faces = slot.Category switch
            {
                CoreCategory.Engines => LayoutFace.Aft,
                CoreCategory.Solar or CoreCategory.Radiator or CoreCategory.Antenna => LayoutFace.Port,
                _ => LayoutFace.Fore,
            };
        }
        foreach (var face in new[] { LayoutFace.Fore, LayoutFace.Aft, LayoutFace.Port, LayoutFace.Starboard })
        {
            if ((faces & face) != 0)
                return face;
        }
        return LayoutFace.Fore;
    }

    /// <summary>
    /// The rotation (counter-clockwise, as <see cref="SlotPlacement.RotationDeg"/>) that turns a slot whose own frame points out
    /// of <paramref name="natural"/> to point out of <paramref name="face"/>. Port and starboard twins get mirrored turns: a
    /// fore-pointing gun is 90 on port and 270 on starboard; a port-pointing panel is 0 on port and 180 on starboard.
    /// </summary>
    public static int RotationFor(LayoutFace natural, LayoutFace face)
    {
        static int Angle(LayoutFace f) => f switch
        {
            LayoutFace.Port => 90,
            LayoutFace.Aft => 180,
            LayoutFace.Starboard => 270,
            _ => 0,
        };
        return ((Angle(face) - Angle(natural)) % 360 + 360) % 360;
    }

    /// <summary>The face across the centreline: port and starboard swap, fore and aft stay.</summary>
    public static LayoutFace MirrorFace(LayoutFace face) => face switch
    {
        LayoutFace.Port => LayoutFace.Starboard,
        LayoutFace.Starboard => LayoutFace.Port,
        _ => face,
    };

    /// <summary>
    /// The face of the armour <paramref name="outline"/> a slot outside or across it sits on: the outward normal of the outline
    /// edge nearest the rect (touching first, then nearest its centre), turned to the nearest of the four faces. Unlike
    /// <see cref="FaceOf"/> this follows a tapered or stepped contour, so a panel on the flank beside a narrow nose is on port,
    /// not fore. A 45-degree edge takes whichever of its two faces <see cref="FaceOf"/> gives, else the fore or aft one.
    /// Rotations are quarter turns, so a slot on a slope is turned to one of the two faces the slope lies between.
    /// </summary>
    public static LayoutFace OutwardFace(RectM rect, Polygon2 outline)
    {
        var v = outline.Vertices;
        if (v.Count < 3)
            return FaceOf(rect, outline);
        // A part that crosses the outline faces the way its outside part pokes out, when that is clear: a long straddler on the
        // centreline at a rounded nose's tip faces fore, not the slope beside it (designer overhaul phase 3, Q3).
        const int Samples = 6;
        var poke = new Vec2(0, 0);
        int outside = 0;
        for (int i = 0; i < Samples; i++)
        {
            for (int j = 0; j < Samples; j++)
            {
                var p = new Vec2(rect.MinX + (i + 0.5) * rect.Length / Samples, rect.MinY + (j + 0.5) * rect.Width / Samples);
                if (outline.SignedDistanceInside(p) > 0)
                    continue;
                poke += p - rect.Centre;
                outside++;
            }
        }
        if (outside > 0 && outside < Samples * Samples)
        {
            double px = Math.Abs(poke.X), py = Math.Abs(poke.Y);
            if (px > 2 * py)
                return poke.X > 0 ? LayoutFace.Fore : LayoutFace.Aft;
            if (py > 2 * px)
                return poke.Y > 0 ? LayoutFace.Port : LayoutFace.Starboard;
        }
        bool ccw = Polygon2.SignedArea(v) > 0;
        int best = -1;
        double bestGap = double.PositiveInfinity, bestCentre = double.PositiveInfinity;
        for (int i = 0; i < v.Count; i++)
        {
            var p = v[i];
            var q = v[(i + 1) % v.Count];
            if (p == q)
                continue;
            double gap = SegmentRectDistance(p, q, rect);
            double centre = PointSegmentDistance(rect.Centre, p, q);
            if (gap < bestGap - 1e-9 || (gap <= bestGap + 1e-9 && centre < bestCentre - 1e-9))
            {
                best = i;
                bestGap = gap;
                bestCentre = centre;
            }
        }
        if (best < 0)
            return FaceOf(rect, outline);
        var e = v[(best + 1) % v.Count] - v[best];
        var n = ccw ? new Vec2(e.Y, -e.X) : new Vec2(-e.Y, e.X);
        var foreAft = n.X >= 0 ? LayoutFace.Fore : LayoutFace.Aft;
        var side = n.Y >= 0 ? LayoutFace.Port : LayoutFace.Starboard;
        double ax = Math.Abs(n.X), ay = Math.Abs(n.Y);
        double tie = 1e-6 * (ax + ay);
        if (ax > ay + tie)
            return foreAft;
        if (ay > ax + tie)
            return side;
        var guess = FaceOf(rect, outline);
        return guess == side ? side : foreAft;
    }

    static double PointSegmentDistance(Vec2 point, Vec2 p, Vec2 q)
    {
        var d = q - p;
        double length2 = d.X * d.X + d.Y * d.Y;
        double t = length2 > 0 ? Math.Clamp(((point.X - p.X) * d.X + (point.Y - p.Y) * d.Y) / length2, 0, 1) : 0;
        return (point - (p + d * t)).Length;
    }

    /// <summary>Distance from the segment p-q to the rect: zero when it touches or crosses it.</summary>
    static double SegmentRectDistance(Vec2 p, Vec2 q, RectM rect)
    {
        // Clip the segment to the rect (Liang-Barsky); any part left means they meet.
        double t0 = 0, t1 = 1;
        var d = q - p;
        bool Clip(double denominator, double numerator)
        {
            if (Math.Abs(denominator) < 1e-15)
                return numerator >= 0;
            double t = numerator / denominator;
            if (denominator > 0)
                t1 = Math.Min(t1, t);
            else
                t0 = Math.Max(t0, t);
            return t0 <= t1;
        }
        if (Clip(-d.X, p.X - rect.MinX) && Clip(d.X, rect.MaxX - p.X) && Clip(-d.Y, p.Y - rect.MinY) && Clip(d.Y, rect.MaxY - p.Y))
            return 0;
        double best = double.PositiveInfinity;
        foreach (var c in rect.Corners())
            best = Math.Min(best, PointSegmentDistance(c, p, q));
        foreach (var end in new[] { p, q })
        {
            double dx = Math.Max(0, Math.Max(rect.MinX - end.X, end.X - rect.MaxX));
            double dy = Math.Max(0, Math.Max(rect.MinY - end.Y, end.Y - rect.MaxY));
            best = Math.Min(best, Math.Sqrt(dx * dx + dy * dy));
        }
        return best;
    }

    /// <summary>
    /// The region an arc must keep clear:a trapezoid starting at the rect's edge that faces the arc direction,
    /// widening by tan(half angle) each side, <see cref="ResolvedArc.RangeM"/> long. A part at a free angle
    /// (<paramref name="tiltDeg"/>, <see cref="SlotPlacement.TiltDeg"/>, counter-clockwise) has its arc turned by that much about its centre.
    /// </summary>
    public static Polygon2 ArcPolygon(RectM rect, ResolvedArc arc, double tiltDeg = 0)
    {
        var d = Direction(arc.Direction);
        var perp = new Vec2(-d.Y, d.X);
        double halfEdge = d.X != 0 ? rect.Width / 2 : rect.Length / 2;
        double halfDepth = d.X != 0 ? rect.Length / 2 : rect.Width / 2;
        var edgeCentre = rect.Centre + d * halfDepth;
        var e1 = edgeCentre - perp * halfEdge;
        var e2 = edgeCentre + perp * halfEdge;
        double spread = arc.RangeM * Math.Tan(arc.HalfAngleDeg * Math.PI / 180.0);
        var far1 = e1 + d * arc.RangeM - perp * spread;
        var far2 = e2 + d * arc.RangeM + perp * spread;
        if (tiltDeg == 0)
            return new Polygon2(new[] { e1, far1, far2, e2 });
        double rad = tiltDeg * Math.PI / 180, cos = Math.Cos(rad), sin = Math.Sin(rad);
        var c = rect.Centre;
        Vec2 Turn(Vec2 p) => new(c.X + (p.X - c.X) * cos - (p.Y - c.Y) * sin, c.Y + (p.X - c.X) * sin + (p.Y - c.Y) * cos);
        return new Polygon2(new[] { Turn(e1), Turn(far1), Turn(far2), Turn(e2) });
    }

    /// <summary>
    /// The hull face a rect is on, from its centre relative to the outline's bounding box, normalised by the box's half extents.
    /// Fore/aft wins ties.
    /// </summary>
    public static LayoutFace FaceOf(RectM rect, Polygon2 outline)
    {
        var box = outline.Bounds;
        double hx = Math.Max(box.Length / 2, 1e-9);
        double hy = Math.Max(box.Width / 2, 1e-9);
        double dx = (rect.Centre.X - box.Centre.X) / hx;
        double dy = (rect.Centre.Y - box.Centre.Y) / hy;
        if (Math.Abs(dx) >= Math.Abs(dy))
            return dx >= 0 ? LayoutFace.Fore : LayoutFace.Aft;
        return dy >= 0 ? LayoutFace.Port : LayoutFace.Starboard;
    }

    /// <summary>Inside, Outside or Straddle, from how much of the rect lies inside the outline.</summary>
    public static SlotSide SideOf(RectM rect, Polygon2 outline, double areaTolerance)
    {
        double inside = outline.IntersectionArea(rect);
        if (rect.Area <= areaTolerance)
            return outline.SignedDistanceInside(rect.Centre) > 0 ? SlotSide.Inside : SlotSide.Outside;
        if (inside >= rect.Area - areaTolerance)
            return SlotSide.Inside;
        if (inside <= areaTolerance)
            return SlotSide.Outside;
        return SlotSide.Straddle;
    }

    /// <summary>
    /// How deep the rect is: the distance from its centre to the edge of the outline's bounding box. Measured at the centre so
    /// that a big slot on the centreline does not count as shallower than a small one just for being big, and against the box
    /// (what the outline was before it was contoured) so that a narrow section's own close armour does not count against the
    /// spine order the style asked for: depth is how far in the ship's envelope a slot sits.
    /// </summary>
    public static double Depth(RectM rect, Polygon2 outline) => Polygon2.FromRect(outline.Bounds).SignedDistanceInside(rect.Centre);

    /// <summary>Index of the slot in the style's ProtectFirst list (by category name, slot id or design id), or int.MaxValue.</summary>
    public static int ProtectRank(LayoutSlotInput slot, ResolvedLayoutStyle style)
    {
        var category = slot.Category.ToString();
        for (int i = 0; i < style.ProtectFirst.Count; i++)
        {
            var entry = style.ProtectFirst[i];
            if (string.Equals(entry, category, StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry, slot.SlotId, StringComparison.Ordinal)
                || string.Equals(entry, slot.ComponentDesignId, StringComparison.Ordinal))
                return i;
        }
        return int.MaxValue;
    }

    public static bool IsProtected(LayoutSlotInput slot, ResolvedLayoutStyle style)
        => ProtectRank(slot, style) != int.MaxValue || slot.ProtectPriority > 0;

    /// <summary>Orders slots most protected first: by ProtectFirst rank, then by higher ProtectPriority.</summary>
    public static int CompareProtection(LayoutSlotInput a, LayoutSlotInput b, ResolvedLayoutStyle style)
    {
        int byRank = ProtectRank(a, style).CompareTo(ProtectRank(b, style));
        return byRank != 0 ? byRank : b.ProtectPriority.CompareTo(a.ProtectPriority);
    }

    /// <summary>
    /// Builds the armor outline: the box [minX, maxX] x [-halfY, halfY] with its four corners cut at 45 degrees by
    /// <paramref name="chamfer"/> metres along each axis. Convex and symmetric about the centreline.
    /// </summary>
    public static Polygon2 ChamferedOutline(double minX, double maxX, double halfY, double chamfer)
    {
        double c = Math.Max(0, Math.Min(chamfer, Math.Min((maxX - minX) / 2, halfY)));
        if (c <= 0)
            return Polygon2.FromRect(RectM.FromMinMax(minX, -halfY, maxX, halfY));
        var points = new List<Vec2>
        {
            new(minX + c, -halfY), new(maxX - c, -halfY),
            new(maxX, -halfY + c), new(maxX, halfY - c),
            new(maxX - c, halfY), new(minX + c, halfY),
            new(minX, halfY - c), new(minX, -halfY + c),
        };
        // Drop repeated points where a chamfer uses a whole side.
        var distinct = new List<Vec2>();
        foreach (var p in points)
        {
            if (distinct.Count == 0 || distinct[^1] != p)
                distinct.Add(p);
        }
        if (distinct.Count > 1 && distinct[0] == distinct[^1])
            distinct.RemoveAt(distinct.Count - 1);
        return new Polygon2(distinct);
    }
}
