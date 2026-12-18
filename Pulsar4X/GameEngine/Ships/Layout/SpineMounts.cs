using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Layout;

/// <summary>
/// Job solar-mounts-layout-1219: solar panels standing upright on the hull's spine (<see cref="SlotPlacement.Spine"/>), a dorsal
/// one rising from the hull's top (+Z) and a ventral one hanging from its underside (-Z), like a fin. It is a solar panel's default
/// mount (the player may mount one on a side instead, <see cref="LayoutSlotInput.SideMount"/>).
/// <para>The panel's plane holds the ship's axis and Z: its own length runs along the ship, its span (its own width, out from its
/// gimbal) rises straight up or down, its gimbal at the root against the hull. From above it is a thin strip on the centreline,
/// its own length by its own thickness (<see cref="SizeOf"/>).</para>
/// <para>Two of one design are a pair, the first dorsal and the second ventral at one spot along the ship (mirrored across the
/// plan, so they balance as a side pair does); an odd one is dorsal. The pairs (and lone panels) stand one after another along the
/// spine, fore to aft in slot order with the style's mount spacing between them, the row centred on the middle of the fuel tanks
/// along the ship (<see cref="TargetX"/>; amidships with no fuel tank): one pair right at the middle. A pair that is not clear
/// there goes to the nearest spot in steps, aft before fore at each distance, where its root stands over the hull
/// (<see cref="OverHull"/>) and it is clear of the other parts at its height; failing that, the nearest spot clear of them. Its
/// root stands the style's external standoff plus <see cref="ClearanceM"/> off the hull there (<see cref="HullTop"/>).</para>
/// <para>A panel is held at its root, its gimbal (the middle <see cref="RootShare"/> of its length): that must stand over the hull,
/// but its ends may overhang the hull's ends, as on a probe too short for its panels (the Sensor Sat), as side panels may.</para>
/// <para>A spine panel is left out of the armour contour, the supports (its own gimbal holds it) and the plan's sides: with its root
/// over the armour outline it is above or below every side gun's arc and every side door. One the player moves out past the
/// outline is reported (<see cref="LayoutIssueCode.OffTheHull"/>) and is checked against arcs and doors as any outer part.</para>
/// </summary>
public static class SpineMounts
{
    /// <summary>The gap between a spine panel's root and the hull, metres, on top of the style's external standoff.</summary>
    public const double ClearanceM = 0.05;

    /// <summary>How far apart (metres) the spots tried along the ship for a spine panel are.</summary>
    public const double StepM = 0.25;

    /// <summary>The share of a spine panel's length at its middle that is its root, its gimbal (the solar array's middle fifth), which must stand over the hull.</summary>
    public const double RootShare = 0.2;

    /// <summary>A spine panel's strip in the plan and its span: its own length along the ship, its own height (thickness) across, its own width up.</summary>
    public static (double Length, double Thickness, double Span) SizeOf(LayoutSlotInput input)
    {
        var (length, width, height) = LayoutRules.OwnSize(input);
        return (length, height, width);
    }

    /// <summary>
    /// How far the hull reaches above (and below) the plan over <paramref name="minX"/>..<paramref name="maxX"/>, as the 3D hull
    /// is built (<see cref="Pulsar4X.Damage.ShipSceneBuilder"/>): the armour outline's half-width, no more than half the hull's
    /// diameter, at each end of the span and each outline corner in it; or more where a part inside or through the armour stands
    /// higher there (its |ZM| + HeightM / 2, plus <paramref name="marginM"/>: the armour and the bulkhead gap).
    /// </summary>
    public static double HullTop(ShipLayout layout, double minX, double maxX, double marginM)
    {
        double half = layout.SliceDepthM * 4 / Math.PI / 2;
        var v = layout.ArmorOutlineM.Vertices;
        double top = 0;
        foreach (double x in v.Select(p => p.X).Where(x => x > minX && x < maxX).Append(minX).Append(maxX))
            top = Math.Max(top, Math.Min(half, HalfWidthAt(v, x)));
        foreach (var s in layout.Slots)
        {
            if (s.OnSpine || s.Side == SlotSide.Outside || !(s.HeightM > 0) || s.RectM.MaxX <= minX || s.RectM.MinX >= maxX)
                continue;
            top = Math.Max(top, Math.Abs(s.ZM) + s.HeightM / 2 + marginM);
        }
        return top;
    }

    /// <summary>The outline's widest |Y| at <paramref name="x"/>; 0 off its ends.</summary>
    static double HalfWidthAt(IReadOnlyList<Vec2> outline, double x)
    {
        double half = 0;
        for (int i = 0; i < outline.Count; i++)
        {
            var p = outline[i];
            var q = outline[(i + 1) % outline.Count];
            if (x < Math.Min(p.X, q.X) || x > Math.Max(p.X, q.X))
                continue;
            double y = p.X == q.X ? Math.Max(Math.Abs(p.Y), Math.Abs(q.Y)) : Math.Abs(p.Y + (q.Y - p.Y) * (x - p.X) / (q.X - p.X));
            half = Math.Max(half, y);
        }
        return half;
    }

    /// <summary>The height of a spine panel's centre (ZM): <paramref name="spanM"/> tall, its root just off the hull over <paramref name="rect"/>.</summary>
    public static double ZFor(ShipLayout layout, RectM rect, double spanM, SpineMount mount, double marginM, double standoffM)
    {
        double z = HullTop(layout, rect.MinX, rect.MaxX, marginM) + Math.Max(0, standoffM) + ClearanceM + spanM / 2;
        return mount == SpineMount.Ventral ? -z : z;
    }

    /// <summary>Whether the root of a spine panel lying along <paramref name="rect"/> (the middle <see cref="RootShare"/> of it) stands wholly over the armour <paramref name="outline"/> in the plan.</summary>
    public static bool OverHull(Polygon2 outline, RectM rect)
        => (rect with { Length = rect.Length * RootShare }).Corners().All(c => outline.SignedDistanceInside(c) >= -1e-6);

    /// <summary>Whether spine <paramref name="slot"/>'s root reaches into the hull (<see cref="HullTop"/> with <paramref name="marginM"/>).</summary>
    public static bool IntoHull(ShipLayout layout, SlotPlacement slot, double marginM)
        => Math.Abs(slot.ZM) - slot.HeightM / 2 < HullTop(layout, slot.RectM.MinX, slot.RectM.MaxX, marginM) - 1e-6;

    /// <summary>
    /// Where along the ship solar panels go by default (job solar-mounts-layout-1219): the middle of the fuel tanks' span along
    /// the ship (from the fore end of the fore-most to the aft end of the aft-most); with no fuel tank, the middle of the hull.
    /// </summary>
    public static double TargetX(ShipLayout layout, IReadOnlyList<LayoutSlotInput> inputs)
    {
        var fuel = inputs.Where(i => i.Category == CoreCategory.Fuel).Select(i => layout.Find(i.SlotId)).OfType<SlotPlacement>().ToList();
        if (fuel.Count > 0)
            return (fuel.Min(f => f.RectM.MinX) + fuel.Max(f => f.RectM.MaxX)) / 2;
        return layout.ArmorOutlineM.Bounds.Centre.X;
    }

    /// <summary>
    /// <paramref name="layout"/> (laid out without them) with the spine panels <paramref name="spine"/> placed on its spine, as the
    /// class summary says. A pinned or held one that was on the spine in <paramref name="previous"/> (or has its own
    /// <see cref="LayoutSlotInput.PinnedPlacement"/>) keeps its spot along the ship and its side (dorsal or ventral); its height
    /// follows the hull. <paramref name="inputs"/> are every slot's, for the fuel tanks.
    /// </summary>
    public static ShipLayout Place(ShipLayout layout, IReadOnlyList<LayoutSlotInput> spine, IReadOnlyList<LayoutSlotInput> inputs, LayoutHullInput hull,
        ResolvedLayoutStyle style, LayoutSettings settings, ShipLayout? previous)
    {
        if (spine.Count == 0)
            return layout;
        double margin = Math.Max(0, hull.ArmorThicknessM) + Math.Max(0, style.BulkheadGapM);
        double spacing = Math.Max(0, settings.MountSpacingM);
        var placed = new List<SlotPlacement>();

        SlotPlacement Placement(LayoutSlotInput input, double x, SpineMount mount, bool kept)
        {
            var (length, thickness, span) = SizeOf(input);
            var rect = new RectM(x, 0, length, thickness);
            return new SlotPlacement
            {
                SlotId = input.SlotId,
                ComponentDesignId = input.ComponentDesignId,
                RectM = rect,
                Side = SlotSide.Outside,
                Pinned = input.Pinned,
                Held = input.Held && !input.Pinned && kept,
                ZM = ZFor(layout, rect, span, mount, margin, settings.ExternalStandoffM),
                HeightM = span,
                Spine = mount,
            };
        }

        var free = new List<LayoutSlotInput>();
        foreach (var input in spine.OrderBy(i => i.SlotId, StringComparer.Ordinal))
        {
            var before = previous?.Find(input.SlotId);
            if ((input.Pinned || input.Held) && before is { OnSpine: true })
            {
                placed.Add(Placement(input, input.PinnedPlacement?.RectM.Centre.X ?? before.RectM.Centre.X, before.Spine, true));
                continue;
            }
            free.Add(input);
        }

        // Pairs of one design, in slot order: the first of each pair dorsal, the second ventral; an odd one dorsal.
        var units = new List<(LayoutSlotInput Dorsal, LayoutSlotInput? Ventral)>();
        foreach (var design in free.GroupBy(i => i.ComponentDesignId, StringComparer.Ordinal))
        {
            var members = design.ToList();
            for (int k = 0; k < members.Count; k += 2)
                units.Add((members[k], k + 1 < members.Count ? members[k + 1] : null));
        }
        var outline = layout.ArmorOutlineM;
        var box = outline.Bounds;
        double target = TargetX(layout, inputs);
        units = units.OrderBy(u => u.Dorsal.SlotId, StringComparer.Ordinal).ToList();
        // The row of them, fore to aft, centred on the target.
        double cursor = target + (units.Sum(u => SizeOf(u.Dorsal).Length) + spacing * Math.Max(0, units.Count - 1)) / 2;
        foreach (var (dorsal, ventral) in units)
        {
            var (length, _, _) = SizeOf(dorsal);
            double start = cursor - length / 2;
            cursor -= length + spacing;
            List<SlotPlacement> At(double x) => ventral != null
                ? new List<SlotPlacement> { Placement(dorsal, x, SpineMount.Dorsal, false), Placement(ventral, x, SpineMount.Ventral, false) }
                : new List<SlotPlacement> { Placement(dorsal, x, SpineMount.Dorsal, false) };
            // Clear of every part it would meet at its height: the other spine panels, and anything standing out above or below the hull.
            bool Clear(List<SlotPlacement> unit) => unit.All(p => layout.Slots.Concat(placed).All(o =>
                o.RectM.Expanded(spacing).OverlapArea(p.RectM) <= settings.AreaToleranceM2 || !p.SharesHeightWith(o)));

            // Its spot in the row first, then aft and fore in steps, aft before fore at each distance, its middle along the hull.
            var xs = new List<double> { start };
            for (double d = StepM; d <= box.Length + Math.Abs(start - box.Centre.X) + 1e-9; d += StepM)
            {
                if (start - d >= box.MinX - 1e-9)
                    xs.Add(start - d);
                if (start + d <= box.MaxX + 1e-9)
                    xs.Add(start + d);
            }
            var unit = xs.Select(At).FirstOrDefault(u => Clear(u) && u.All(p => OverHull(outline, p.RectM)))
                       ?? xs.Select(At).FirstOrDefault(Clear)
                       ?? At(start);
            placed.AddRange(unit);
        }

        return layout with { Slots = layout.Slots.Concat(placed).OrderBy(s => s.SlotId, StringComparer.Ordinal).ToList() };
    }

    /// <summary>
    /// <paramref name="layout"/> with each spine panel outside the armour and its root just off the hull where it now stands (after
    /// the armour was wrapped again, or a slot moved). Nothing moves in the plan.
    /// </summary>
    public static ShipLayout Settle(ShipLayout layout, LayoutHullInput hull, ResolvedLayoutStyle style)
    {
        if (!layout.Slots.Any(s => s.OnSpine))
            return layout;
        double margin = Math.Max(0, hull.ArmorThicknessM) + Math.Max(0, style.BulkheadGapM);
        double standoff = style.ApplyTo(LayoutSettings.Default).ExternalStandoffM;
        return layout with
        {
            Slots = layout.Slots.Select(s => s.OnSpine
                ? s with { Side = SlotSide.Outside, ZM = ZFor(layout, s.RectM, s.HeightM, s.Spine, margin, standoff) }
                : s).ToList(),
        };
    }
}
