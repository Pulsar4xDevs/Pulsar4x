using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Layout;

/// <summary>
/// Job solar-panels-1219: solar panels mounted ventrally (<see cref="SlotPlacement.Ventral"/>), flat under the hull's underside
/// (-Z) instead of on a side of the plan, so they keep clear of the guns and other parts on the hull's sides.
/// <para>In the plan a ventral panel lies under the hull, across the ship as a side-mounted wing lies (rotation 0 on port, 180 on
/// starboard, its gimbal toward the keel). Two of one design are a mirrored pair, one each side of the keel with the style's mount
/// spacing between them; an odd one lies across the keel. Each pair (or lone panel) goes amidships, then aft and fore in steps,
/// to the first spot where it lies wholly under the armour outline and clear of the other ventral panels; failing that, the first
/// spot clear of them. In height it hangs under the hull's belly there (<see cref="BellyDepth"/>), the style's external standoff
/// plus <see cref="ClearanceM"/> below it.</para>
/// <para>A ventral panel is left out of the armour contour, the supports and the map's top-down parts. Wholly under the armour
/// outline it is in the hull's shadow: no side gun's arc or bay door counts it. One that reaches out past the outline is checked
/// against arcs and doors as any outer part.</para>
/// </summary>
public static class VentralMounts
{
    /// <summary>The gap between a ventral panel's top and the hull's underside, metres, on top of the style's external standoff.</summary>
    public const double ClearanceM = 0.05;

    /// <summary>How far apart (metres) the spots tried along the ship for a ventral panel are.</summary>
    public const double StepM = 0.25;

    /// <summary>
    /// How deep the hull reaches below the plan over <paramref name="rect"/>'s span along the ship: half its diameter (the 3D hull
    /// is never taller than that, <see cref="Pulsar4X.Damage.ShipSceneBuilder"/>), or more where a part inside it stands lower
    /// (its |ZM| + HeightM / 2, plus <paramref name="marginM"/>: the armour and the bulkhead gap).
    /// </summary>
    public static double BellyDepth(ShipLayout layout, RectM rect, double marginM)
    {
        double depth = layout.SliceDepthM * 4 / Math.PI / 2;
        foreach (var s in layout.Slots)
        {
            if (s.Ventral || s.Side == SlotSide.Outside || !(s.HeightM > 0) || s.RectM.MaxX <= rect.MinX || s.RectM.MinX >= rect.MaxX)
                continue;
            depth = Math.Max(depth, Math.Abs(s.ZM) + s.HeightM / 2 + marginM);
        }
        return depth;
    }

    /// <summary>The height of a ventral panel's centre (ZM): <paramref name="heightM"/> tall, hanging under the belly over <paramref name="rect"/>.</summary>
    public static double ZFor(ShipLayout layout, RectM rect, double heightM, double marginM, double standoffM)
        => -(BellyDepth(layout, rect, marginM) + Math.Max(0, standoffM) + ClearanceM + heightM / 2);

    /// <summary>Whether <paramref name="rect"/> lies wholly under the armour <paramref name="outline"/> in the plan (in the hull's shadow).</summary>
    public static bool UnderHull(Polygon2 outline, RectM rect)
        => rect.Corners().All(c => outline.SignedDistanceInside(c) >= -1e-6);

    /// <summary>Whether ventral <paramref name="slot"/> reaches up into the hull: its top above the belly (<see cref="BellyDepth"/> with <paramref name="marginM"/>).</summary>
    public static bool IntoHull(ShipLayout layout, SlotPlacement slot, double marginM)
        => slot.ZM + slot.HeightM / 2 > -BellyDepth(layout, slot.RectM, marginM) + 1e-6;

    /// <summary>
    /// <paramref name="layout"/> (laid out without them) with the ventral slots <paramref name="ventral"/> placed under its hull, as
    /// the class summary says. A pinned or held one that was ventral in <paramref name="previous"/> (or has its own
    /// <see cref="LayoutSlotInput.PinnedPlacement"/>) keeps its spot in the plan; its height follows the hull.
    /// </summary>
    public static ShipLayout Place(ShipLayout layout, IReadOnlyList<LayoutSlotInput> ventral, LayoutHullInput hull, ResolvedLayoutStyle style,
        LayoutSettings settings, ShipLayout? previous)
    {
        if (ventral.Count == 0)
            return layout;
        double margin = Math.Max(0, hull.ArmorThicknessM) + Math.Max(0, style.BulkheadGapM);
        double spacing = Math.Max(0, settings.MountSpacingM);
        var placed = new List<SlotPlacement>();

        SlotPlacement Placement(LayoutSlotInput input, RectM rect, int rotation, double tilt, bool kept)
        {
            var (_, _, height) = LayoutRules.OwnSize(input);
            return new SlotPlacement
            {
                SlotId = input.SlotId,
                ComponentDesignId = input.ComponentDesignId,
                RectM = rect,
                RotationDeg = rotation,
                TiltDeg = tilt,
                Side = SlotSide.Outside,
                Pinned = input.Pinned,
                Held = input.Held && !input.Pinned && kept,
                ZM = ZFor(layout, rect, height, margin, settings.ExternalStandoffM),
                HeightM = height,
                Ventral = true,
            };
        }

        var free = new List<LayoutSlotInput>();
        foreach (var input in ventral.OrderBy(i => i.SlotId, StringComparer.Ordinal))
        {
            var before = previous?.Find(input.SlotId);
            if (input.Pinned || input.Held)
            {
                if (input.PinnedPlacement is { } pin)
                {
                    placed.Add(Placement(input, pin.RectM, pin.RotationDeg, pin.TiltDeg, true));
                    continue;
                }
                if (before is { Ventral: true })
                {
                    placed.Add(Placement(input, before.RectM, before.RotationDeg, before.TiltDeg, true));
                    continue;
                }
            }
            free.Add(input);
        }

        // Pairs of one design, in slot order: the first of each pair to port, the second to starboard; an odd one across the keel.
        var units = new List<(LayoutSlotInput Port, LayoutSlotInput? Starboard)>();
        foreach (var design in free.GroupBy(i => i.ComponentDesignId, StringComparer.Ordinal))
        {
            var members = design.ToList();
            for (int k = 0; k < members.Count; k += 2)
                units.Add((members[k], k + 1 < members.Count ? members[k + 1] : null));
        }
        var outline = layout.ArmorOutlineM;
        var box = outline.Bounds;
        foreach (var (port, starboard) in units.OrderBy(u => u.Port.SlotId, StringComparer.Ordinal))
        {
            var (length, width, _) = LayoutRules.OwnSize(port);
            double y = starboard != null ? width / 2 + spacing / 2 : 0;
            List<RectM> At(double x) => starboard != null
                ? new List<RectM> { new(x, y, length, width), new(x, -y, length, width) }
                : new List<RectM> { new(x, 0, length, width) };
            bool Clear(List<RectM> rects) => rects.All(r => placed.All(o => o.RectM.Expanded(spacing).OverlapArea(r) <= settings.AreaToleranceM2));

            // Amidships first, then aft and fore in steps, aft before fore at each distance.
            var xs = new List<double> { box.Centre.X };
            double reach = Math.Max(0, (box.Length - length) / 2);
            for (double d = StepM; d <= reach + 1e-9; d += StepM)
            {
                xs.Add(box.Centre.X - d);
                xs.Add(box.Centre.X + d);
            }
            double? at = xs.Cast<double?>().FirstOrDefault(x => At(x!.Value) is var r && Clear(r) && r.All(q => UnderHull(outline, q)))
                         ?? xs.Cast<double?>().FirstOrDefault(x => Clear(At(x!.Value)));
            var rects = At(at ?? box.Centre.X);
            placed.Add(Placement(port, rects[0], 0, 0, false));
            if (starboard != null)
                placed.Add(Placement(starboard, rects[1], 180, 0, false));
        }

        return layout with { Slots = layout.Slots.Concat(placed).OrderBy(s => s.SlotId, StringComparer.Ordinal).ToList() };
    }

    /// <summary>
    /// <paramref name="layout"/> with each ventral slot outside the armour and hung under the belly where it now lies (after the
    /// armour was wrapped again, or a slot moved). Nothing moves in the plan.
    /// </summary>
    public static ShipLayout Settle(ShipLayout layout, LayoutHullInput hull, ResolvedLayoutStyle style)
    {
        if (!layout.Slots.Any(s => s.Ventral))
            return layout;
        double margin = Math.Max(0, hull.ArmorThicknessM) + Math.Max(0, style.BulkheadGapM);
        double standoff = style.ApplyTo(LayoutSettings.Default).ExternalStandoffM;
        return layout with
        {
            Slots = layout.Slots.Select(s => s.Ventral
                ? s with { Side = SlotSide.Outside, ZM = ZFor(layout, s.RectM, s.HeightM, margin, standoff) }
                : s).ToList(),
        };
    }
}
