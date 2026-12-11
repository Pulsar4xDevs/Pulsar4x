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
    /// and the rest to port, starboard or fore. A slot's own faces are narrowed by the style face for solar and sensors,
    /// unless that leaves nothing, in which case the slot's own faces stand.
    /// </summary>
    public static LayoutFace AllowedFaces(LayoutSlotInput slot, ResolvedLayoutStyle style)
    {
        LayoutFace styleFace = slot.Category switch
        {
            CoreCategory.Solar => style.SolarFace,
            CoreCategory.Sensors => style.SensorFace,
            _ => LayoutFace.None,
        };
        if (slot.AllowedFaces == LayoutFace.None)
        {
            if (styleFace != LayoutFace.None)
                return styleFace;
            return slot.Category == CoreCategory.Engines ? LayoutFace.Aft : LayoutFace.Both | LayoutFace.Fore;
        }
        var narrowed = slot.AllowedFaces & styleFace;
        return narrowed != LayoutFace.None ? narrowed : slot.AllowedFaces;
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
        var direction = arc.Direction == LayoutFace.None ? placedFace : arc.Direction;
        if (direction != LayoutFace.Fore && direction != LayoutFace.Aft && direction != LayoutFace.Port && direction != LayoutFace.Starboard)
            return null;
        double extent = direction == LayoutFace.Fore || direction == LayoutFace.Aft ? rect.Length : rect.Width;
        double range = arc.RangeM > 0 ? arc.RangeM : settings.DefaultArcRangeFactor * extent;
        if (!(range > 0))
            return null;
        return new ResolvedArc(direction, Math.Clamp(arc.HalfAngleDeg, 0, 89), range);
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
    /// The region an arc must keep clear: a trapezoid starting at the rect's edge that faces the arc direction,
    /// widening by tan(half angle) each side, <see cref="ResolvedArc.RangeM"/> long.
    /// </summary>
    public static Polygon2 ArcPolygon(RectM rect, ResolvedArc arc)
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
        return new Polygon2(new[] { e1, far1, far2, e2 });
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
