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
/// <para>Job mount-roll-thirds-1220: the panels of one design stand in a ring round the hull at one spot along the ship, evenly
/// spaced (<see cref="RingAngles"/>), each pointing straight out from the ship's axis: one alone is dorsal, two a dorsal and a
/// ventral (mirrored across the plan, so they balance as a side pair does), three one up and two lower ones 120° from it, four a
/// cross, and so on. Panels mounted on a side stand on the plan's sides when one or two, and from three (<see cref="RingFrom"/>)
/// in the same ring turned a quarter turn back about the ship's axis (a roll), the first out to port. A panel at an angle
/// (<see cref="SlotPlacement.RadialDeg"/>) has its root just off the hull's skin along its direction. The rings (and the
/// scanners' pairs, below) stand one after another along the spine, fore to aft in slot order with the style's mount spacing
/// between them, the row centred on the middle of the fuel tanks along the ship (<see cref="TargetX"/>; amidships with no fuel
/// tank): one ring right at the middle. A ring that is not clear there goes to the nearest spot in steps, aft before fore at each
/// distance, where its roots stand over the hull (<see cref="OverHull(Polygon2, SlotPlacement)"/>) and it is clear of the other
/// parts at its height; failing that, the nearest spot clear of them. Its root stands the style's external standoff plus
/// <see cref="ClearanceM"/> off the hull there (<see cref="HullTop"/>, <see cref="Reach"/>).</para>
/// <para>A panel is held at its root, its gimbal (the middle <see cref="RootShare"/> of its length): that must stand over the hull,
/// but its ends may overhang the hull's ends, as on a probe too short for its panels (the Sensor Sat), as side panels may.</para>
/// <para>A spine panel is left out of the armour contour, the supports (its own gimbal holds it) and the plan's sides: with its root
/// over the armour outline it is above or below every side gun's arc and every side door (a panel of a ring at an angle only where
/// it does not reach down to the plan's height). One the player moves out past the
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
        // Item 47 R3: a Command Room on the spine lies as it is, its deck forward and its tower up.
        if (input.DorsalMount && !input.Scanner)
            return (length, width, height);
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
    public static double ZFor(ShipLayout layout, RectM rect, double spanM, SpineMount mount, double marginM, double standoffM, bool halfSunk = false)
    {
        double top = HullTop(layout, rect.MinX, rect.MaxX, marginM);
        // Item 47 R3: a dorsal Command Room sits half sunk, its centre on the hull's top.
        double z = halfSunk && mount == SpineMount.Dorsal ? top : top + Math.Max(0, standoffM) + ClearanceM + spanM / 2;
        return mount == SpineMount.Ventral ? -z : z;
    }

    /// <summary>
    /// Job mount-roll-thirds-1220: a side-mounted group of this many solar panels of one design, or more, stands in a ring round the
    /// hull (<see cref="RingAngles"/>) instead of on the plan's sides; one or two stay on the sides (port and starboard).
    /// </summary>
    public const int RingFrom = 3;

    /// <summary>
    /// Job mount-roll-thirds-1220: the directions (degrees about the ship's X axis from port toward dorsal, <see cref="SlotPlacement.RadialDeg"/>)
    /// of <paramref name="count"/> solar panels of one design in a ring, evenly spaced, 360 / count apart: thirds for three, quarters
    /// for four, 72° for five, 60° for six. Mounted dorsal/ventral (the default) the first points straight up (one alone is dorsal,
    /// two a dorsal and a ventral, three one up and two lower ones mirrored port and starboard); mounted on a side the ring is the
    /// same turned a quarter turn back about the ship's axis, the first pointing out to port (three: port, and two to starboard,
    /// one above and one below). That quarter turn (a roll about X) is all the mount switch changes.
    /// </summary>
    public static double[] RingAngles(int count, bool side)
    {
        double start = side ? 0 : 90;
        return Enumerable.Range(0, Math.Max(0, count)).Select(k => Normalised(start + 360.0 * k / count)).ToArray();
    }

    /// <summary>An angle in degrees in 0..360, a hair off a quarter turn snapped onto it.</summary>
    static double Normalised(double deg)
    {
        double a = ((deg % 360) + 360) % 360;
        double q = Math.Round(a / 90) * 90;
        return Math.Abs(a - q) < 1e-9 ? q % 360 : a;
    }

    /// <summary>Whether a direction (degrees, <see cref="RingAngles"/>) is straight up or down.</summary>
    public static bool Vertical(double deg) => Math.Abs(Math.Cos(deg * Math.PI / 180)) < 1e-9;

    /// <summary>
    /// Job mount-roll-thirds-1220: whether <paramref name="slot"/> is a solar panel mounted on a side in a side ring: three or more
    /// of its design in <paramref name="all"/> are side-mounted (<see cref="RingFrom"/>).
    /// </summary>
    public static bool InSideRing(LayoutSlotInput slot, IReadOnlyList<LayoutSlotInput> all)
    {
        static bool SidePanel(LayoutSlotInput s) => s.SideMount && LayoutRules.CanMountOnSpine(s) && LayoutRules.SpineByDefault(s);
        return SidePanel(slot) && all.Count(o => SidePanel(o) && string.Equals(o.ComponentDesignId, slot.ComponentDesignId, StringComparison.Ordinal)) >= RingFrom;
    }

    /// <summary>Whether the layout stands <paramref name="slot"/> out of the hull with <see cref="Place"/>: on the spine (<see cref="LayoutRules.StandsOnSpine"/>) or in a side ring.</summary>
    public static bool StandsOut(LayoutSlotInput slot, IReadOnlyList<LayoutSlotInput> all) => LayoutRules.StandsOnSpine(slot) || InSideRing(slot, all);

    /// <summary>
    /// Job mount-roll-thirds-1220: how far from the ship's axis a panel pointing out along <paramref name="deg"/>, its root edge
    /// <paramref name="halfThicknessM"/> either side of that line, meets the hull: the hull's section taken as an ellipse
    /// <paramref name="halfWidthM"/> across and <paramref name="halfHeightM"/> up, both corners of the root on or outside it.
    /// </summary>
    public static double Reach(double halfWidthM, double halfHeightM, double deg, double halfThicknessM)
    {
        double a = Math.Max(1e-6, halfWidthM), b = Math.Max(1e-6, halfHeightM);
        double c = Math.Cos(deg * Math.PI / 180), s = Math.Sin(deg * Math.PI / 180);
        double A = c * c / (a * a) + s * s / (b * b);
        double best = 1 / Math.Sqrt(A);
        foreach (double o in new[] { -halfThicknessM, halfThicknessM })
        {
            // The corner rho * d + o * n (n = (-s, c)) on the ellipse.
            double B = 2 * (-c * o * s / (a * a) + s * o * c / (b * b));
            double C = o * o * s * s / (a * a) + o * o * c * c / (b * b) - 1;
            double disc = B * B - 4 * A * C;
            if (disc >= 0)
                best = Math.Max(best, (-B + Math.Sqrt(disc)) / (2 * A));
        }
        return best;
    }

    /// <summary>
    /// Job mount-roll-thirds-1220: the placement of a panel of a ring at <paramref name="deg"/> (not straight up or down) over
    /// <paramref name="rect"/>'s stretch of the ship: its root just off the hull there (the armour outline's widest half-width
    /// across, <see cref="HullTop"/> up, <see cref="Reach"/>), its span out along its direction; its box seen from above and from
    /// the side.
    /// </summary>
    static (RectM Rect, double ZM, double HeightM) AtAngle(ShipLayout layout, double x, double length, double thickness, double span, double deg,
        double marginM, double standoffM)
    {
        double minX = x - length / 2, maxX = x + length / 2;
        var v = layout.ArmorOutlineM.Vertices;
        double halfWidth = v.Select(p => p.X).Where(px => px > minX && px < maxX).Append(minX).Append(maxX).Max(px => HalfWidthAt(v, px));
        double top = HullTop(layout, minX, maxX, marginM);
        double root = Reach(halfWidth, top, deg, thickness / 2) + Math.Max(0, standoffM) + ClearanceM;
        double c = Math.Cos(deg * Math.PI / 180), s = Math.Sin(deg * Math.PI / 180);
        double out_ = root + span / 2;
        double across = Math.Abs(c) * span + Math.Abs(s) * thickness, up = Math.Abs(s) * span + Math.Abs(c) * thickness;
        return (new RectM(x, out_ * c, length, across), out_ * s, up);
    }

    /// <summary>
    /// Whether the root of a spine panel lying along <paramref name="rect"/> (the middle <see cref="RootShare"/> of it) stands wholly
    /// over the armour <paramref name="outline"/> in the plan.
    /// </summary>
    public static bool OverHull(Polygon2 outline, RectM rect)
        => (rect with { Length = rect.Length * RootShare }).Corners().All(c => outline.SignedDistanceInside(c) >= -1e-6);

    /// <summary>
    /// Job mount-roll-thirds-1220: whether spine <paramref name="slot"/>'s root stands over the hull: <see cref="OverHull(Polygon2, RectM)"/>
    /// for a part straight up or down; for a panel at an angle, the middle of its length on the centreline (it stands on the hull's
    /// skin at that stretch of the ship, out to one side).
    /// </summary>
    public static bool OverHull(Polygon2 outline, SlotPlacement slot)
        => OverHull(outline, slot.RadialDeg == null ? slot.RectM : new RectM(slot.RectM.Centre.X, 0, slot.RectM.Length, 0));

    /// <summary>Whether spine <paramref name="slot"/>'s root reaches into the hull (<see cref="HullTop"/> with <paramref name="marginM"/>; at an angle, <see cref="Reach"/>).</summary>
    public static bool IntoHull(ShipLayout layout, SlotPlacement slot, double marginM)
    {
        if (slot.RadialDeg is not double deg)
            return Math.Abs(slot.ZM) - slot.HeightM / 2 < HullTop(layout, slot.RectM.MinX, slot.RectM.MaxX, marginM) - 1e-6;
        var (_, thickness, _) = AngledSize(slot);
        var at = AtAngle(layout, slot.RectM.Centre.X, slot.RectM.Length, thickness, slot.SpanM, deg, marginM, 0);
        double c = Math.Cos(deg * Math.PI / 180), s = Math.Sin(deg * Math.PI / 180);
        double outNow = slot.RectM.Centre.Y * c + slot.ZM * s, outLeast = at.Rect.Centre.Y * c + at.ZM * s - ClearanceM;
        return outNow < outLeast - 1e-6;
    }

    /// <summary>A panel at an angle's own length, thickness and span, from its boxes (<see cref="SlotPlacement.SpanM"/> is its span).</summary>
    static (double Length, double Thickness, double Span) AngledSize(SlotPlacement slot)
    {
        double deg = slot.AroundDeg, c = Math.Abs(Math.Cos(deg * Math.PI / 180)), s = Math.Abs(Math.Sin(deg * Math.PI / 180));
        double thickness = s >= c ? (slot.RectM.Width - c * slot.SpanM) / s : (slot.HeightM - s * slot.SpanM) / c;
        return (slot.RectM.Length, Math.Max(0, thickness), slot.SpanM);
    }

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
    /// <see cref="LayoutSlotInput.PinnedPlacement"/>) keeps its spot along the ship and its side (dorsal or ventral, or its angle in a
    /// ring); its height follows the hull. <paramref name="inputs"/> are every slot's, for the fuel tanks and the bay doors.
    /// <para>Job mount-roll-thirds-1220: the solar panels of one design and one mount stand in a ring at one spot along the ship
    /// (<see cref="RingAngles"/>): mounted dorsal/ventral the first straight up, mounted on a side (three or more, <see cref="RingFrom"/>)
    /// the first out to port. A panel at an angle stands with its root just off the hull's skin along its direction and its span
    /// pointing straight out from the ship's axis (<see cref="AtAngle"/>); it keeps clear of the plan's parts at its height, of the
    /// bay doors where it reaches down to the plan, and of the outer parts' clear arcs where it can.</para>
    /// <para>Ship designer 1224: when the parts list's order is known (<see cref="LayoutSlotInput.ListOrder"/> differs), a spot between the
    /// parts of the rows before and after its own is looked for first.</para>
    /// </summary>
    public static ShipLayout Place(ShipLayout layout, IReadOnlyList<LayoutSlotInput> spine, IReadOnlyList<LayoutSlotInput> inputs, LayoutHullInput hull,
        ResolvedLayoutStyle style, LayoutSettings settings, ShipLayout? previous)
    {
        if (spine.Count == 0)
            return layout;
        double margin = Math.Max(0, hull.ArmorThicknessM) + style.ArmorClearanceM;
        double spacing = Math.Max(0, settings.MountSpacingM);
        var placed = new List<SlotPlacement>();

        SlotPlacement Placement(LayoutSlotInput input, double x, double deg, bool kept)
        {
            var (length, thickness, span) = SizeOf(input);
            bool sideRing = IsFin(input.Category) && input.SideMount;
            if (Vertical(deg))
            {
                var mount = Math.Sin(deg * Math.PI / 180) < 0 ? SpineMount.Ventral : SpineMount.Dorsal;
                var rect = new RectM(x, 0, length, thickness);
                return new SlotPlacement
                {
                    SlotId = input.SlotId,
                    ComponentDesignId = input.ComponentDesignId,
                    RectM = rect,
                    Side = SlotSide.Outside,
                    Pinned = input.Pinned,
                    Held = input.Held && !input.Pinned && kept,
                    ZM = ZFor(layout, rect, span, mount, margin, settings.ExternalStandoffM, input.DorsalMount && !input.Scanner),
                    HeightM = span,
                    Spine = mount,
                    SideRing = sideRing,
                };
            }
            var at = AtAngle(layout, x, length, thickness, span, deg, margin, settings.ExternalStandoffM);
            return new SlotPlacement
            {
                SlotId = input.SlotId,
                ComponentDesignId = input.ComponentDesignId,
                RectM = at.Rect,
                Side = SlotSide.Outside,
                Pinned = input.Pinned,
                Held = input.Held && !input.Pinned && kept,
                ZM = at.ZM,
                HeightM = at.HeightM,
                Spine = at.ZM < -1e-9 ? SpineMount.Ventral : SpineMount.Dorsal,
                RadialDeg = deg,
                SpanM = span,
                SideRing = sideRing,
            };
        }

        // Each solar panel's place in its ring: the panels of one design and one mount, in slot order (job mount-roll-thirds-1220).
        var angleOf = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var ring in spine.Where(i => IsFin(i.Category)).GroupBy(i => (i.ComponentDesignId, i.SideMount)))
        {
            var members = ring.OrderBy(i => i.SlotId, StringComparer.Ordinal).ToList();
            var angles = RingAngles(members.Count, ring.Key.SideMount);
            for (int k = 0; k < members.Count; k++)
                angleOf[members[k].SlotId] = angles[k];
        }

        // ADA-340: a ring stays one ring. When any panel of it was kept where the player put it (pinned or held), the whole ring
        // stands at that spot along the ship, every panel at its even angle for the ring's count now: copies added or taken away
        // join or leave the ring there, rather than a second ring standing elsewhere beside a ring with a gap in it. A ring whose
        // panels were all kept stands right there; one with a new copy looks for a clear spot from there, as a free ring does.
        var ringX = new Dictionary<(string, bool), double>();
        var anchored = new Dictionary<(string, bool), List<(LayoutSlotInput Input, double Deg)>>();
        foreach (var input in spine.Where(i => IsFin(i.Category) && (i.Pinned || i.Held)).OrderBy(i => i.SlotId, StringComparer.Ordinal))
        {
            var before = previous?.Find(input.SlotId);
            double? x = input.PinnedPlacement?.RectM.Centre.X ?? before?.RectM.Centre.X;
            if (x != null)
                ringX.TryAdd((input.ComponentDesignId, input.SideMount), x.Value);
        }

        var free = new List<LayoutSlotInput>();
        foreach (var input in spine.OrderBy(i => i.SlotId, StringComparer.Ordinal))
        {
            var before = previous?.Find(input.SlotId);
            var ringKey = (input.ComponentDesignId, input.SideMount);
            if (IsFin(input.Category) && ringX.TryGetValue(ringKey, out double atX))
            {
                bool allKept = spine.Where(i => IsFin(i.Category) && (i.ComponentDesignId, i.SideMount) == ringKey)
                    .All(i => (i.Pinned || i.Held) && previous?.Find(i.SlotId) != null);
                if (allKept)
                    placed.Add(Placement(input, atX, angleOf[input.SlotId], true));
                else
                {
                    if (!anchored.TryGetValue(ringKey, out var ring))
                        anchored[ringKey] = ring = new List<(LayoutSlotInput Input, double Deg)>();
                    ring.Add((input, angleOf[input.SlotId]));
                }
                continue;
            }
            if ((input.Pinned || input.Held) && before is { OnSpine: true })
            {
                // It keeps its side or its angle in its ring, when it is still of the same mount.
                double deg = IsFin(input.Category) && before.SideRing != input.SideMount ? angleOf[input.SlotId] : before.AroundDeg;
                placed.Add(Placement(input, input.PinnedPlacement?.RectM.Centre.X ?? before.RectM.Centre.X, deg, true));
                continue;
            }
            free.Add(input);
        }

        // The units that stand at one spot along the ship. A solar panel's ring: the free panels of one design and one mount, each
        // at its angle. A scanner's side is the player's; the dorsal and ventral ones of one design pair off in slot order and the
        // rest stand alone.
        var units = new List<List<(LayoutSlotInput Input, double Deg)>>();
        foreach (var ring in free.Where(i => IsFin(i.Category)).GroupBy(i => (i.ComponentDesignId, i.SideMount)))
            units.Add(ring.Select(i => (i, angleOf[i.SlotId])).ToList());
        foreach (var design in free.Where(i => !IsFin(i.Category)).GroupBy(i => i.ComponentDesignId, StringComparer.Ordinal))
        {
            var members = design.ToList();
            var dorsals = members.Where(m => m.Spine != SpineMount.Ventral).ToList();
            var ventrals = members.Except(dorsals).ToList();
            for (int k = 0; k < Math.Max(dorsals.Count, ventrals.Count); k++)
            {
                var unit = new List<(LayoutSlotInput, double)>();
                if (k < dorsals.Count)
                    unit.Add((dorsals[k], 90));
                if (k < ventrals.Count)
                    unit.Add((ventrals[k], 270));
                units.Add(unit);
            }
        }
        static LayoutSlotInput Lead(List<(LayoutSlotInput Input, double Deg)> u) => u[0].Input;
        var outline = layout.ArmorOutlineM;
        var box = outline.Bounds;
        var doors = BayDoorSpans.Of(layout, inputs, style.ArmorClearanceM);
        var inputById = inputs.GroupBy(i => i.SlotId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        // The clear arcs of the plan's outer parts (a gun on a side), which a panel reaching down to the plan stays out of where it can.
        var arcs = layout.Slots.Select(o =>
        {
            if (!inputById.TryGetValue(o.SlotId, out var input) || LayoutRules.ClassifyKind(input) == LayoutMountKind.Internal)
                return null;
            var arc = LayoutRules.EffectiveArc(input, LayoutRules.ClassifyKind(input), o.RectM, LayoutRules.OutwardFace(o.RectM, outline), settings);
            return arc == null ? null : new { Slot = o, Region = LayoutRules.ArcPolygon(o.RectM, arc.Value, o.TiltDeg) };
        }).Where(a => a != null).ToList();
        units = units.OrderBy(u => Lead(u).SlotId, StringComparer.Ordinal).ToList();
        // The solar panels' row centred on the fuel tanks, then the scanners' row forward of amidships.
        Row(units.Where(u => IsFin(Lead(u).Category)).ToList(), TargetX(layout, inputs));
        Row(units.Where(u => !IsFin(Lead(u).Category)).ToList(), ScannerX(layout));
        foreach (var (key, ring) in anchored)
            Row(new List<List<(LayoutSlotInput Input, double Deg)>> { ring }, ringX[key]);

        void Row(List<List<(LayoutSlotInput Input, double Deg)>> row, double target)
        {
            // The row of them, fore to aft, centred on the target.
            double LengthOf(List<(LayoutSlotInput Input, double Deg)> u) => u.Max(m => SizeOf(m.Input).Length);
            double cursor = target + (row.Sum(LengthOf) + spacing * Math.Max(0, row.Count - 1)) / 2;
            foreach (var members in row)
            {
                double length = LengthOf(members);
                double start = cursor - length / 2;
                cursor -= length + spacing;
                List<SlotPlacement> At(double x) => members.Select(m => Placement(m.Input, x, m.Deg, false)).ToList();
                // Clear of every part it would meet at its height: the other spine parts, and anything standing out above or below
                // the hull (or, for a panel reaching down to the plan, beside it); and of the bay doors there.
                bool Clear(List<SlotPlacement> unit) => unit.All(p => layout.Slots.Concat(placed).All(o =>
                    o.RectM.Expanded(spacing).OverlapArea(p.RectM) <= settings.AreaToleranceM2 || !p.SharesHeightWith(o))
                    && (p.RadialDeg == null || Math.Abs(p.ZM) >= p.HeightM / 2 || !BayDoorSpans.Blocked(p.RectM, doors, settings.AreaToleranceM2).Any()));

                // Where the parts list lets it stand: no further fore than the parts of earlier rows, no further aft than later ones'.
                int order = Lead(members).ListOrder;
                double least = double.NegativeInfinity, most = double.PositiveInfinity;
                foreach (var o in layout.Slots.Concat(placed))
                {
                    if (!inputById.TryGetValue(o.SlotId, out var other) || other.ListOrder == order)
                        continue;
                    if (other.ListOrder < order)
                        most = Math.Min(most, o.RectM.Centre.X);
                    else
                        least = Math.Max(least, o.RectM.Centre.X);
                }
                bool windowed = least <= most + 1e-6;
                if (windowed)
                    start = Math.Max(least, Math.Min(most, start));
                bool Listed(double x) => !windowed || x >= least - 1e-6 && x <= most + 1e-6;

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
                // further out than its face, and a panel out of the plan's clear arcs at its height, where they can be.
                bool ArcClear(List<SlotPlacement> unit) => unit.All(p =>
                {
                    var input = members.First(m => m.Input.SlotId == p.SlotId).Input;
                    if (!IsFin(input.Category))
                        return !ArcBlockers(p, input, layout.Slots.Concat(placed), settings.AreaToleranceM2).Any();
                    return p.RadialDeg == null
                           || arcs.All(a => !p.SharesHeightWith(a!.Slot) || a.Region.IntersectionArea(p.RectM) <= settings.AreaToleranceM2);
                });
                bool Rooted(List<SlotPlacement> unit) => unit.All(p => OverHull(outline, p));
                var found = xs.Where(Listed).Select(At).FirstOrDefault(u => Clear(u) && Rooted(u) && ArcClear(u))
                            ?? xs.Where(Listed).Select(At).FirstOrDefault(u => Clear(u) && Rooted(u))
                            ?? xs.Select(At).FirstOrDefault(u => Clear(u) && Rooted(u) && ArcClear(u))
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
    /// the armour was wrapped again, or a slot moved). Nothing moves along the ship; a panel at an angle keeps its angle.
    /// </summary>
    public static ShipLayout Settle(ShipLayout layout, LayoutHullInput hull, ResolvedLayoutStyle style, IReadOnlySet<string>? halfSunk = null)
    {
        halfSunk ??= new HashSet<string>(StringComparer.Ordinal);
        if (!layout.Slots.Any(s => s.OnSpine))
            return layout;
        double margin = Math.Max(0, hull.ArmorThicknessM) + style.ArmorClearanceM;
        double standoff = style.ApplyTo(LayoutSettings.Default).ExternalStandoffM;
        SlotPlacement Seated(SlotPlacement s)
        {
            if (s.RadialDeg is not double deg)
                return s with { Side = SlotSide.Outside, ZM = ZFor(layout, s.RectM, s.HeightM, s.Spine, margin, standoff, halfSunk.Contains(s.SlotId)) };
            var (length, thickness, span) = AngledSize(s);
            var at = AtAngle(layout, s.RectM.Centre.X, length, thickness, span, deg, margin, standoff);
            return s with { Side = SlotSide.Outside, RectM = at.Rect, ZM = at.ZM, HeightM = at.HeightM };
        }
        return layout with { Slots = layout.Slots.Select(s => s.OnSpine ? Seated(s) : s).ToList() };
    }
}
