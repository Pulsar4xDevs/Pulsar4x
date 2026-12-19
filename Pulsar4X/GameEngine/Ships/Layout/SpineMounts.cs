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
/// <para>Job dorsal-ventral-sensors-1219: a sensor or survey scanner the player mounts dorsal or ventral
/// (<see cref="LayoutSlotInput.Spine"/>) stands on the spine too, not turned into a fin (<see cref="IsFin"/>) but pitched (job
/// mount-roll-thirds-1220) so its sensing face, its fore end, looks straight up (dorsal) or straight down (ventral), its aft end
/// the root on the hull: its own height along the ship, its own width across, its own length up, on the centreline. Its clear
/// arc is a cone straight out from its face (<see cref="ArcBlockers"/>). Its side is the player's; a dorsal and a ventral one of
/// one design pair off at one spot. The scanners stand in a row of their own after the solar panels, centred half-way between
/// amidships and the bow (<see cref="ScannerX"/>), and are placed as the panels are (over the hull, clear of the parts at their
/// height, their arcs clear where they can be).</para>
/// </summary>
public static class SpineMounts
{
    /// <summary>The gap between a spine panel's root and the hull, metres, on top of the style's external standoff.</summary>
    public const double ClearanceM = 0.05;

    /// <summary>How far apart (metres) the spots tried along the ship for a spine panel are.</summary>
    public const double StepM = 0.25;

    /// <summary>The share of a spine panel's length at its middle that is its root, its gimbal (the solar array's middle fifth), which must stand over the hull.</summary>
    public const double RootShare = 0.2;

    /// <summary>
    /// A spine part's strip in the plan and its span: for a fin (<see cref="IsFin"/>) its own length along the ship, its own height
    /// (thickness) across, its own width up; for a scanner (job mount-roll-thirds-1220: pitched so its sensing face, its fore end,
    /// points straight away from the hull) its own height along the ship, its own width across, its own length up.
    /// </summary>
    public static (double Length, double Thickness, double Span) SizeOf(LayoutSlotInput input)
    {
        var (length, width, height) = LayoutRules.OwnSize(input);
        return IsFin(input.Category) ? (length, height, width) : (height, width, length);
    }

    /// <summary>
    /// Job dorsal-ventral-sensors-1219: whether a spine part of <paramref name="category"/> stands as a fin, turned so its width
    /// rises from the hull (a solar panel), rather than sitting on the hull as it is (a sensor or scanner).
    /// </summary>
    public static bool IsFin(CoreCategory category) => category == CoreCategory.Solar;

    /// <summary>
    /// Job dorsal-ventral-sensors-1219: where along the ship the dorsal and ventral scanners go by default: half-way between the
    /// middle of the hull and its bow, clear of the engines and of the solar panels' row on the fuel tanks.
    /// </summary>
    public static double ScannerX(ShipLayout layout)
    {
        var box = layout.ArmorOutlineM.Bounds;
        return box.Centre.X + box.Length / 4;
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
    /// Job mount-roll-thirds-1220: the parts in the clear arc of <paramref name="scanner"/>, a sensor or scanner on the spine, which
    /// looks straight out from the hull (up when dorsal, down when ventral) in a cone of its arc's half angle
    /// (<see cref="LayoutSlotInput.ClearArc"/>; none without one): every other part on its side of the plan that stands further out
    /// than its face and, in the plan, meets its footprint widened by how far the cone has spread at that part's far end.
    /// </summary>
    public static IEnumerable<SlotPlacement> ArcBlockers(SlotPlacement scanner, LayoutSlotInput input, IEnumerable<SlotPlacement> others, double areaToleranceM2)
    {
        if (input.ClearArc == null)
            yield break;
        double tan = Math.Tan(Math.Clamp(input.ClearArc.HalfAngleDeg, 0, 80) * Math.PI / 180);
        int sign = scanner.Spine == SpineMount.Ventral ? -1 : 1;
        double face = sign * scanner.ZM + scanner.HeightM / 2;
        foreach (var o in others)
        {
            if (string.Equals(o.SlotId, scanner.SlotId, StringComparison.Ordinal))
                continue;
            double far = sign * o.ZM + o.HeightM / 2;
            if (far <= face + 1e-6)
                continue;
            if (scanner.RectM.Expanded(tan * (far - face)).OverlapArea(o.RectM) > areaToleranceM2)
                yield return o;
        }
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
        double margin = Math.Max(0, hull.ArmorThicknessM) + style.ArmorClearanceM;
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

        // Pairs of one design, in slot order, a dorsal one and a ventral one at one spot. A solar panel's side is the layout's:
        // the first of each two dorsal, the second ventral, an odd one dorsal. A scanner's is the player's; the dorsal and ventral
        // ones of one design pair off in slot order and the rest stand alone.
        var units = new List<(LayoutSlotInput? Dorsal, LayoutSlotInput? Ventral)>();
        foreach (var design in free.GroupBy(i => i.ComponentDesignId, StringComparer.Ordinal))
        {
            var members = design.ToList();
            var dorsals = members.Where((m, k) => LayoutRules.SpineByDefault(m) ? k % 2 == 0 : m.Spine != SpineMount.Ventral).ToList();
            var ventrals = members.Except(dorsals).ToList();
            for (int k = 0; k < Math.Max(dorsals.Count, ventrals.Count); k++)
                units.Add((k < dorsals.Count ? dorsals[k] : null, k < ventrals.Count ? ventrals[k] : null));
        }
        static LayoutSlotInput Lead((LayoutSlotInput? Dorsal, LayoutSlotInput? Ventral) u) => (u.Dorsal ?? u.Ventral)!;
        var outline = layout.ArmorOutlineM;
        var box = outline.Bounds;
        units = units.OrderBy(u => Lead(u).SlotId, StringComparer.Ordinal).ToList();
        // The solar panels' row centred on the fuel tanks, then the scanners' row forward of amidships.
        Row(units.Where(u => IsFin(Lead(u).Category)).ToList(), TargetX(layout, inputs));
        Row(units.Where(u => !IsFin(Lead(u).Category)).ToList(), ScannerX(layout));

        void Row(List<(LayoutSlotInput? Dorsal, LayoutSlotInput? Ventral)> row, double target)
        {
            // The row of them, fore to aft, centred on the target.
            double cursor = target + (row.Sum(u => SizeOf(Lead(u)).Length) + spacing * Math.Max(0, row.Count - 1)) / 2;
            foreach (var (dorsal, ventral) in row)
            {
                var (length, _, _) = SizeOf((dorsal ?? ventral)!);
                double start = cursor - length / 2;
                cursor -= length + spacing;
                List<SlotPlacement> At(double x)
                {
                    var unit = new List<SlotPlacement>();
                    if (dorsal != null)
                        unit.Add(Placement(dorsal, x, SpineMount.Dorsal, false));
                    if (ventral != null)
                        unit.Add(Placement(ventral, x, SpineMount.Ventral, false));
                    return unit;
                }
                // Clear of every part it would meet at its height: the other spine parts, and anything standing out above or below the hull.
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
                // A scanner's clear arc (its sensor's field of view, straight up or down from it) clear of the parts standing
                // further out than its face, where it can be.
                bool ArcClear(List<SlotPlacement> unit) => unit.All(p =>
                {
                    var input = (p.Spine == SpineMount.Dorsal ? dorsal : ventral)!;
                    return IsFin(input.Category) || !ArcBlockers(p, input, layout.Slots.Concat(placed), settings.AreaToleranceM2).Any();
                });
                bool Rooted(List<SlotPlacement> unit) => unit.All(p => OverHull(outline, p.RectM));
                var found = xs.Select(At).FirstOrDefault(u => Clear(u) && Rooted(u) && ArcClear(u))
                            ?? xs.Select(At).FirstOrDefault(u => Clear(u) && Rooted(u))
                            ?? xs.Select(At).FirstOrDefault(Clear)
                            ?? At(start);
                placed.AddRange(found);
            }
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
        double margin = Math.Max(0, hull.ArmorThicknessM) + style.ArmorClearanceM;
        double standoff = style.ApplyTo(LayoutSettings.Default).ExternalStandoffM;
        return layout with
        {
            Slots = layout.Slots.Select(s => s.OnSpine
                ? s with { Side = SlotSide.Outside, ZM = ZFor(layout, s.RectM, s.HeightM, s.Spine, margin, standoff) }
                : s).ToList(),
        };
    }
}
