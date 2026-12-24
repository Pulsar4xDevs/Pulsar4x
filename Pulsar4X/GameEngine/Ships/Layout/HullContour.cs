using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Layout;

/// <summary>One placed slot as the armour contour sees it: its footprint, how it sits against the armour, and for a straddler the face it crosses.
/// <see cref="Pinned"/>: the player placed it there (designer-fixes-1218 item 5: a pinned part outside the armour on the nose stops the nose cap).</summary>
public readonly record struct HullPart(RectM Rect, LayoutMountKind Kind, LayoutFace Face, bool Pinned = false);

/// <summary>The nose and stern shapes the contour is wrapped to, and the slope of its sides. The default is the 45-degree cut at
/// both ends and 45-degree sides.</summary>
/// <param name="NoseFineness">Rounded or Taper: the cap's length as a share of the hull width (a taper's half-angle is
/// atan(1 / (2 × fineness)), see <see cref="TaperAngleDeg"/>). Blunt: its corner radius as a share of half the width.</param>
/// <param name="SideSlopeDeg">The angle to the ship's axis at which a side falls from a taller part to a lower one (sloped armour):
/// 45 is the old fall-off, less is a longer, shallower slope. Zero or less (a default value) is 45.</param>
/// <param name="Relax">Hull moulding 1219 (1 − <see cref="ResolvedLayoutStyle.HullMoulding"/>): how far the armour bridges a gap along
/// the ship between two internal parts instead of dipping into it. 0 (a default value) hugs every part; otherwise a gap up to
/// Relax / (1 − Relax) of the hull's width is bridged at the lower part's height (a fifth: a quarter of the width; 1: any gap).</param>
public readonly record struct HullEnds(HullEndShape Nose, double NoseFineness, HullEndShape Stern, double SternFineness, double SideSlopeDeg = 45,
    double Relax = 0)
{
    public static HullEnds Cut => default;

    /// <summary>The side's fall per metre along the axis: tan(<see cref="SideSlopeDeg"/>), 1 at 45 degrees.</summary>
    public double SideSlope => SideSlopeDeg > 0 && SideSlopeDeg != 45 ? Math.Tan(Math.Clamp(SideSlopeDeg, ResolvedLayoutStyle.MinSideSlopeDeg, ResolvedLayoutStyle.MaxSideSlopeDeg) * Math.PI / 180) : 1;

    /// <summary>A taper's half-angle at the tip, degrees, for a fineness (its length over the hull width).</summary>
    public static double TaperAngleDeg(double fineness) => Math.Atan(1 / (2 * Math.Max(fineness, 1e-9))) * 180 / Math.PI;

    /// <summary>The fineness of a taper with half-angle <paramref name="degrees"/> at the tip.</summary>
    public static double TaperFineness(double degrees) => 1 / (2 * Math.Tan(degrees * Math.PI / 180));

    /// <summary>The longest gap between two internal parts the armour bridges (<see cref="Relax"/>) on a hull <paramref name="widthM"/> wide.</summary>
    public double BridgeM(double widthM)
    {
        double r = Math.Clamp(Relax, 0, 1);
        return r >= 1 ? double.PositiveInfinity : widthM * r / (1 - r);
    }
}

/// <summary>
/// The contoured armour: an outline that hugs the slots it holds instead of one box round them all.
/// Plan view: +X fore, +Y port (see <see cref="ShipLayout"/>).
/// <para>Every internal slot is grown by the bulkhead gap plus the armour, and every straddler adds the part of it that lies
/// inside the armour line. Along X the outline's port edge is the highest of these, and its starboard edge the lowest; where one
/// part stands taller than its neighbour the edge falls away from it at the side slope (<see cref="HullEnds.SideSlopeDeg"/>, 45
/// degrees by default) rather than in a step. The four corners at
/// the fore and aft ends are cut at 45 degrees as the old box outline's were (never into a straddler). A keel along the
/// centreline, as wide as the gap plus the armour, joins parts that lie apart, so the outline is always one piece.</para>
/// <para>A Rounded, Blunt or Taper nose (<see cref="HullEnds"/>; a taper is a straight wedge to a point) replaces the fore corner cuts with a cap: an elliptical curve (or a flat
/// end with round corners) fitted round the internals and round the inside part of every straddler on the fore face, so a wide
/// fore row is wrapped instead of poking out (no "hammerhead"). The cap starts as far aft as it can while it still holds them, and
/// joins the hull at the hull's own height there. It is shortened (made blunter) until its tip does not pass the outer face of any
/// held straddler, so each still crosses the armour and no hull lies in its arc. Straddlers' 45-degree fall-offs do not run out
/// over a cap. It is drawn as straight chords between points at equal angles, and
/// the chords, not the ideal curve, are what must hold the parts. The stern works the same way, mirrored.</para>
/// <para>The result is a simple polygon, usually concave, with edges along the axes, at the side slope or at 45 degrees at cut
/// ends (or along the caps).
/// Deterministic.</para>
/// <para>Hull moulding 1219: a relaxed wrap (<see cref="HullEnds.Relax"/>) bridges a short gap between two internal parts at the
/// lower one's height, so a small part between two big ones (a battery between a tank and a bay) leaves no notch.</para>
/// </summary>
public static class HullContour
{
    /// <summary>The smallest keel half-width, metres, so a ship with no gap and no armour still has an outline with area.</summary>
    public const double MinKeelHalfWidthM = 1e-3;

    /// <summary>
    /// The slots of <paramref name="layout"/> as the contour sees them: a straddler crosses the armour on the face of the layout's
    /// outline it is nearest (an engine on a side stands outside it, <see cref="LayoutRules.HullKind"/>); a spine panel, above or
    /// below the hull, is left out, and a slot with no input counts as outside the armour.
    /// </summary>
    public static List<HullPart> PartsOf(ShipLayout layout, IReadOnlyList<LayoutSlotInput> inputs)
    {
        var byId = new Dictionary<string, LayoutSlotInput>(StringComparer.Ordinal);
        foreach (var input in inputs)
            byId.TryAdd(input.SlotId, input);
        return layout.Slots.Where(s => !s.OnSpine).Select(s =>
        {
            if (!byId.TryGetValue(s.SlotId, out var input))
                return new HullPart(s.RectM, LayoutMountKind.External, LayoutFace.None, s.Pinned);
            bool straddles = LayoutRules.ClassifyKind(input) == LayoutMountKind.Straddle;
            var face = straddles ? LayoutRules.FaceOf(s.RectM, layout.ArmorOutlineM) : LayoutFace.None;
            return new HullPart(s.RectM, straddles ? LayoutRules.HullKind(input, face) : LayoutRules.ClassifyKind(input), face, s.Pinned);
        }).ToList();
    }

    /// <summary>
    /// The armour outline round <paramref name="parts"/> (the outer face of the armour), or the spaced-armour skin when
    /// <paramref name="extraM"/> is the spaced-armour gap. Surface and external parts are left out, except that a pinned one on the centreline in front of a capped end (a sensor on the nose) stops the cap at its inner face.
    /// </summary>
    /// <param name="gapM">Clearance between internal slots and the armour: the bulkhead gap and the armour standoff
    /// (<see cref="ResolvedLayoutStyle.ArmorClearanceM"/>).</param>
    /// <param name="armorM">Armour thickness.</param>
    /// <param name="straddleInsideFraction">Share of a straddler's depth that lies inside the armour line (0..1).</param>
    /// <param name="extraM">How far the outline stands off the armour's outer face (0 for the armour itself).</param>
    /// <param name="ends">Nose and stern shapes; the default cuts both at 45 degrees.</param>
    public static Polygon2 Outline(IReadOnlyList<HullPart> parts, double gapM, double armorM, double straddleInsideFraction, double extraM = 0,
        HullEnds ends = default)
    {
        var w = new Wrap(parts, gapM, armorM, straddleInsideFraction, extraM, ends);
        return Build(w.Internals, w.Straddlers, w.Chamfer, w.Keel, w.Nose?.Grown(w.G), w.Stern?.Grown(w.G), ends.SideSlope);
    }

    /// <summary>
    /// Where the nose and stern caps of the armour round <paramref name="parts"/> begin: the stern cap aft of
    /// <c>SternBaseX</c> and the nose cap fore of <c>NoseBaseX</c>. An end cut at 45 degrees has no cap (infinity outward).
    /// The solver keeps side slots between the two, on the straight part of the hull.
    /// </summary>
    public static (double SternBaseX, double NoseBaseX) EndStations(IReadOnlyList<HullPart> parts, double gapM, double armorM,
        double straddleInsideFraction, HullEnds ends)
    {
        var w = new Wrap(parts, gapM, armorM, straddleInsideFraction, 0, ends);
        return (w.Stern?.BaseX ?? double.NegativeInfinity, w.Nose?.BaseX ?? double.PositiveInfinity);
    }

    /// <summary>
    /// The outermost station along X (fore for <see cref="LayoutFace.Fore"/>, aft for <see cref="LayoutFace.Aft"/>) at which the
    /// cap round <paramref name="parts"/> still spans [<paramref name="minY"/>, <paramref name="maxY"/>] on both edges; the solver
    /// lays the fore (aft) straddler row's armour line there, so the row sits inside the curve. Null when that end is cut at 45 degrees.
    /// </summary>
    public static double? CapStation(IReadOnlyList<HullPart> parts, double gapM, double armorM, double straddleInsideFraction, HullEnds ends,
        LayoutFace face, double minY, double maxY)
    {
        var w = new Wrap(parts, gapM, armorM, straddleInsideFraction, 0, ends);
        var cap = face == LayoutFace.Fore ? w.Nose : face == LayoutFace.Aft ? w.Stern : null;
        if (cap == null)
            return null;
        bool Spans(double forward)
        {
            double x = cap.Mirror ? -forward : forward;
            return cap.Height(x, true) >= maxY - 1e-12 && cap.Height(x, false) >= -minY - 1e-12;
        }
        double lo = cap.X0, hi = cap.X0 + cap.A;
        if (!Spans(lo))
            return cap.BaseX;
        for (int i = 0; i < 60 && hi - lo > 1e-9; i++)
        {
            double mid = (lo + hi) / 2;
            if (Spans(mid))
                lo = mid;
            else
                hi = mid;
        }
        return cap.Mirror ? -lo : lo;
    }

    /// <summary>True when a rounded or blunt end holds <paramref name="part"/>: a straddler on the fore (aft) face with a capped nose (stern).</summary>
    public static bool IsHeld(HullPart part, HullEnds ends)
        => part.Kind == LayoutMountKind.Straddle
           && ((part.Face == LayoutFace.Fore && ends.Nose != HullEndShape.Cut45) || (part.Face == LayoutFace.Aft && ends.Stern != HullEndShape.Cut45));

    /// <summary>The parts sorted for the outline: grown internals, inside parts of straddlers, and the fitted caps.</summary>
    private sealed class Wrap
    {
        public readonly List<RectM> Internals = new(), Straddlers = new();
        public readonly double Chamfer, Keel, G;
        public readonly Cap? Nose, Stern;

        public Wrap(IReadOnlyList<HullPart> parts, double gapM, double armorM, double straddleInsideFraction, double extraM, HullEnds ends)
        {
            double gap = Math.Max(0, gapM);
            double e = gap + Math.Max(0, armorM);
            double g = Math.Max(0, extraM);
            double f = Math.Clamp(straddleInsideFraction, 0, 1);
            G = g;
            // The 45-degree end cut keeps at least the bulkhead gap between the cut and a slot's corner; the skin's cut stands
            // g off the armour's (the old box outline used the same two numbers).
            Chamfer = Math.Max(0, Math.Min(e, 2 * e - Math.Sqrt(2) * gap)) + g * (2 - Math.Sqrt(2));
            Keel = Math.Max(MinKeelHalfWidthM, e + g);

            // The caps are fitted to the armour (no skin gap); the skin's caps are the same grown by g.
            var armourInternals = new List<RectM>();
            var exposed = new List<RectM>();
            var noseHeld = new List<HeldPart>();
            var sternHeld = new List<HeldPart>();
            foreach (var part in parts)
            {
                if (part.Kind == LayoutMountKind.Internal)
                {
                    Internals.Add(part.Rect.Expanded(e + g));
                    armourInternals.Add(part.Rect.Expanded(e));
                }
                else if (part.Kind == LayoutMountKind.Straddle)
                {
                    var inside = InsidePart(part.Rect, part.Face, f);
                    Straddlers.Add(inside.Expanded(g));
                    if (IsHeld(part, ends))
                        (part.Face == LayoutFace.Fore ? noseHeld : sternHeld).Add(new HeldPart(inside, part.Rect));
                }
                else if (part.Kind is LayoutMountKind.External or LayoutMountKind.Surface && part.Pinned)
                {
                    exposed.Add(part.Rect);
                }
            }
            if (Internals.Count == 0 && Straddlers.Count == 0)
            {
                Internals.Add(new RectM(0, 0, 0, 0).Expanded(e + g));
                armourInternals.Add(new RectM(0, 0, 0, 0).Expanded(e));
            }
            // Hull moulding 1219: a gap along the ship between two internals no longer than the bridge is spanned at the lower one's
            // height (where they overlap across the ship), as if a part filled it.
            double bridge = armourInternals.Count > 1
                ? ends.BridgeM(armourInternals.Max(r => r.MaxY) - armourInternals.Min(r => r.MinY)) : 0;
            if (bridge > 0)
            {
                var bridges = new List<RectM>();
                foreach (var a in armourInternals)
                    foreach (var b in armourInternals)
                    {
                        double span = b.MinX - a.MaxX;
                        double minY = Math.Max(a.MinY, b.MinY), maxY = Math.Min(a.MaxY, b.MaxY);
                        if (span > 1e-9 && span <= bridge && maxY > minY)
                            bridges.Add(RectM.FromMinMax(a.MaxX, minY, b.MinX, maxY));
                    }
                foreach (var r in bridges.Distinct())
                {
                    armourInternals.Add(r);
                    Internals.Add(r.Expanded(g));
                }
            }
            double keel = Math.Max(MinKeelHalfWidthM, e);
            if (ends.Nose != HullEndShape.Cut45)
                Nose = Cap.Fit(armourInternals, noseHeld, ends.Nose, ends.NoseFineness, keel, mirror: false, ends.SideSlope, exposed);
            if (ends.Stern != HullEndShape.Cut45)
                Stern = Cap.Fit(armourInternals, sternHeld, ends.Stern, ends.SternFineness, keel, mirror: true, ends.SideSlope, exposed);
        }
    }

    /// <summary>A held slot as the cap sees it: the part inside the armour line, and the whole slot.</summary>
    private readonly record struct HeldPart(RectM Inside, RectM Whole);

    /// <summary>
    /// A rounded or blunt end. Worked in "forward" coordinates, where the end is at +x: the stern's are mirrored (x to -x).
    /// From the base station X0 the cap runs A metres to its tip; each edge (port, starboard) starts at its own height R there.
    /// </summary>
    private sealed class Cap
    {
        /// <summary>Chords per cap: points at equal angles from the base to the tip.</summary>
        public const int Segments = 12;
        /// <summary>Shortest cap, metres.</summary>
        const double MinLengthM = 1e-3;
        /// <summary>Base stations tried per cap length, from the front of the held parts aft.</summary>
        const int Steps = 48;

        public double X0, A, PortR, StarR;
        public HullEndShape Shape;
        public bool Mirror;

        public double BaseX => Mirror ? -X0 : X0;
        public double TipX => Mirror ? -(X0 + A) : X0 + A;

        /// <summary>The x of every chord point, in real coordinates.</summary>
        public IEnumerable<double> NodeXs() => Enumerable.Range(0, Segments + 1).Select(j =>
        {
            double x = X0 + A * Math.Sin(Angle(j));
            return Mirror ? -x : x;
        });

        /// <summary>This cap for the spaced-armour skin, standing <paramref name="g"/> further out at the tip and the sides.</summary>
        public Cap Grown(double g) => g <= 0 ? this : new Cap { X0 = X0, A = A + g, PortR = PortR + g, StarR = StarR + g, Shape = Shape, Mirror = Mirror };

        /// <summary>The edge's height at real <paramref name="x"/>: its base height before the cap, minus infinity past the tip.</summary>
        public double Height(double x, bool port) => Profile(Mirror ? -x : x, X0, A, port ? PortR : StarR, Shape);

        static double Angle(int j) => j * (Math.PI / 2) / Segments;

        /// <summary>The cap's chord line at forward <paramref name="x"/> for an edge of base height <paramref name="r"/>.</summary>
        static double Profile(double x, double x0, double a, double r, HullEndShape shape)
        {
            if (x <= x0)
                return r;
            if (x > x0 + a + 1e-12)
                return double.NegativeInfinity;
            if (shape == HullEndShape.Taper)
                return r * Math.Max(0, 1 - (x - x0) / a);
            double corner = shape == HullEndShape.Blunt ? Math.Min(a, r) : r;
            double H(int j) => r - corner + corner * Math.Cos(Angle(j));
            double X(int j) => x0 + a * Math.Sin(Angle(j));
            for (int j = 1; j <= Segments; j++)
            {
                double xj = X(j);
                if (x <= xj || j == Segments)
                {
                    double xi = X(j - 1);
                    double t = xj > xi ? Math.Clamp((x - xi) / (xj - xi), 0, 1) : 1;
                    return H(j - 1) + t * (H(j) - H(j - 1));
                }
            }
            return H(Segments);
        }

        /// <summary>
        /// The cap round <paramref name="internals"/> and the inside parts of <paramref name="held"/> (real coordinates): as long as
        /// the style asks, unless its tip would pass a held slot's outer face, or the inner face of a part outside the armour across
        /// the centreline in front of the hull (<paramref name="exposed"/>: a sensor on the nose), then the longest that does not.
        /// </summary>
        public static Cap? Fit(List<RectM> internals, List<HeldPart> held, HullEndShape shape, double fineness, double keel, bool mirror, double slope,
            IReadOnlyList<RectM>? exposed = null)
        {
            RectM Forward(RectM r) => mirror ? RectM.FromMinMax(-r.MaxX, r.MinY, -r.MinX, r.MaxY) : r;
            var rects = internals.Select(Forward).Concat(held.Select(h => Forward(h.Inside))).ToList();
            if (rects.Count == 0)
                return null;
            var wholes = held.Select(h => Forward(h.Whole)).ToList();
            var port = rects.Select(r => new Tent(r.MaxY, r.MinX, r.MaxX, slope)).ToList();
            var star = rects.Select(r => new Tent(-r.MinY, r.MinX, r.MaxX, slope)).ToList();
            double front = rects.Max(r => r.MaxX);
            double width = Math.Max(2 * keel, Math.Max(0, port.Max(t => t.H)) + Math.Max(0, star.Max(t => t.H)));
            double share = shape == HullEndShape.Blunt ? 0.5 : 1.0;
            double a = Math.Max(MinLengthM, Math.Clamp(fineness, ResolvedLayoutStyle.MinFineness, ResolvedLayoutStyle.MaxFineness) * share * width);

            // A taper keeps its angle: its length is its base height over tan(angle), so `length` (that of a base as high as half
            // the width) is scaled by the base height where the cap starts. The other shapes are `length` long wherever they start.
            double LengthAt(double x0, double length) => shape != HullEndShape.Taper ? length
                : Math.Max(MinLengthM, length * Math.Max(BaseHeight(port, x0, keel), BaseHeight(star, x0, keel)) / (width / 2));

            Cap Try(double length)
            {
                double best = front;
                for (int k = 1; k < Steps; k++)
                {
                    double x0 = front - length * k / Steps;
                    double l = LengthAt(x0, length);
                    if (!Holds(port, x0, l, keel, shape) || !Holds(star, x0, l, keel, shape))
                        break;
                    best = x0;
                }
                return new Cap
                {
                    X0 = best, A = LengthAt(best, length), Shape = shape, Mirror = mirror,
                    PortR = BaseHeight(port, best, keel), StarR = BaseHeight(star, best, keel),
                };
            }

            // No hull in front of a held slot, where its arc would widen into it: the tip does not pass any held slot's outer face.
            double limit = wholes.Count > 0 ? wholes.Min(w => w.MaxX) : double.PositiveInfinity;
            // Designer-fixes-1218 item 5: a part the player pinned outside the armour on the centreline in front of the hull (a
            // sensor on the nose, dragged aft) sits on the tip: the cap reaches no further than its inner face, so the nose shortens
            // when the part is moved aft (no shorter than the hull itself: a part moved in beside the body leaves the shortest cap).
            // A part the solver placed follows the hull instead.
            foreach (var part in (exposed ?? Array.Empty<RectM>()).Select(Forward))
            {
                if (part.MinY < -1e-9 && part.MaxY > 1e-9 && part.MaxX > front + 1e-9)
                    limit = Math.Min(limit, Math.Max(part.MinX, front));
            }
            bool Clear(Cap cap) => cap.X0 + cap.A <= limit + 1e-9;

            var cap = Try(a);
            if (Clear(cap))
                return cap;
            double lo = MinLengthM, hi = a;
            for (int i = 0; i < 40 && hi - lo > 1e-6; i++)
            {
                double mid = (lo + hi) / 2;
                if (Clear(Try(mid)))
                    lo = mid;
                else
                    hi = mid;
            }
            return Try(lo);
        }

        /// <summary>The edge's height where a cap based at <paramref name="x0"/> starts: the hull's own there, or a held part ahead if taller.</summary>
        static double BaseHeight(List<Tent> tents, double x0, double keel)
        {
            double r = Math.Max(keel, Envelope(tents, x0));
            foreach (var t in tents)
            {
                if (t.Q > x0 + 1e-12)
                    r = Math.Max(r, t.H);
            }
            return r;
        }

        /// <summary>True when every part reaching past <paramref name="x0"/> lies under the cap's chords (each flat top at its front end).</summary>
        static bool Holds(List<Tent> tents, double x0, double a, double keel, HullEndShape shape)
        {
            double r = BaseHeight(tents, x0, keel);
            foreach (var t in tents)
            {
                if (t.Q > x0 + 1e-12 && t.H > Profile(t.Q, x0, a, r, shape) + 1e-9)
                    return false;
            }
            return true;
        }
    }

    /// <summary>
    /// The part of a straddler inside the armour line: the inward <paramref name="fraction"/> of its depth across
    /// <paramref name="face"/>. A straddler with no single face (None, or several) counts whole.
    /// </summary>
    public static RectM InsidePart(RectM rect, LayoutFace face, double fraction) => face switch
    {
        LayoutFace.Aft => RectM.FromMinMax(rect.MaxX - fraction * rect.Length, rect.MinY, rect.MaxX, rect.MaxY),
        LayoutFace.Fore => RectM.FromMinMax(rect.MinX, rect.MinY, rect.MinX + fraction * rect.Length, rect.MaxY),
        LayoutFace.Port => RectM.FromMinMax(rect.MinX, rect.MinY, rect.MaxX, rect.MinY + fraction * rect.Width),
        LayoutFace.Starboard => RectM.FromMinMax(rect.MinX, rect.MaxY - fraction * rect.Width, rect.MaxX, rect.MaxY),
        _ => rect,
    };

    /// <summary>
    /// One part's edge as a height above the centreline (the starboard edge is worked with negated): H over its flat span
    /// [P, Q], falling away on both sides at the side slope <paramref name="K"/> (1 at 45 degrees), H - K d(x) with d the
    /// distance from x to the span.
    /// </summary>
    private readonly record struct Tent(double H, double P, double Q, double K)
    {
        public double At(double x) => H - K * Math.Max(0, Math.Max(P - x, x - Q));
    }

    /// <summary>One edge of the outline: the height function and the x values where it may bend.</summary>
    private sealed class Edge
    {
        public required List<Tent> Internals;
        public required List<Tent> Straddlers;
        public double Keel, Chamfer, MinX, MaxX;
        /// <summary>The rounded, blunt or tapered ends, or null where the end is cut at 45 degrees.</summary>
        public Cap? Nose, Stern;
        public bool Port;
        // The end cuts: lines rising at 45 degrees from the aft end and falling to the fore end, c below the internals' edge there.
        double _aftCut, _foreCut;

        /// <summary>
        /// The end cuts, each c below the internals' edge at its end, and never more than c into an internal's corner: at a side
        /// slope steeper than 45 degrees the edge has fallen far at the end (past an engine row), and a 45-degree cut from there
        /// ran through the part beside it (the early-tech Starship's fuel tank at 80 degrees left most of it outside the armour).
        /// At 45 degrees or less the corners are clear already and the cut is as it always was.
        /// </summary>
        public void Prepare()
        {
            _aftCut = Envelope(Internals, MinX) - Chamfer;
            _foreCut = Envelope(Internals, MaxX) - Chamfer;
            foreach (var t in Internals)
            {
                _aftCut = Math.Max(_aftCut, t.H - (t.P - MinX) - Chamfer);
                _foreCut = Math.Max(_foreCut, t.H - (MaxX - t.Q) - Chamfer);
            }
        }

        double AftLine(double x) => Stern != null ? double.PositiveInfinity : _aftCut + (x - MinX);
        double ForeLine(double x) => Nose != null ? double.PositiveInfinity : _foreCut + (MaxX - x);

        /// <summary>
        /// The edge height: the internals cut at the ends, the straddlers uncut, never inside the keel. Without internals the
        /// cut lines are minus infinity and drop out. Over a cap the cap's chords stand in for the internals, and the keel
        /// counts only past the tip, so the tip comes to a point.
        /// </summary>
        public double At(double x)
        {
            bool inNose = Nose != null && x >= Nose.BaseX;
            bool inStern = Stern != null && x <= Stern.BaseX;
            if (!inNose && !inStern)
            {
                double cut = Math.Min(Envelope(Internals, x), Math.Min(AftLine(x), ForeLine(x)));
                return Math.Max(Keel, Math.Max(Envelope(Straddlers, x), cut));
            }
            double body = double.PositiveInfinity;
            if (inNose)
                body = Math.Min(body, Nose!.Height(x, Port));
            if (inStern)
                body = Math.Min(body, Stern!.Height(x, Port));
            bool pastTip = (inNose && x > Nose!.TipX) || (inStern && x < Stern!.TipX);
            // A straddler's sloped fall-off does not run out over the cap: past its own end the cap takes over at once.
            double straddlers = double.NegativeInfinity;
            foreach (var t in Straddlers)
            {
                if ((inNose && x > t.Q) || (inStern && x < t.P))
                    continue;
                straddlers = Math.Max(straddlers, t.At(x));
            }
            return Math.Max(pastTip ? Keel : double.NegativeInfinity, Math.Max(straddlers, body));
        }

        public void AddBreaks(SortedSet<double> xs)
        {
            var all = Internals.Concat(Straddlers).ToList();
            // Pieces with a level: each tent's flat top and the keel. Every bend is where two pieces cross or a tent's span ends.
            var levels = all.Select(t => t.H).Append(Keel).ToList();
            foreach (var t in all)
            {
                xs.Add(t.P);
                xs.Add(t.Q);
            }
            foreach (var a in all)
            {
                double k = a.K;
                foreach (var h in levels)
                {
                    xs.Add(a.P - (a.H - h) / k); // rising flank meets a level
                    xs.Add(a.Q + (a.H - h) / k); // falling flank meets a level
                }
                foreach (var b in all)
                    xs.Add((b.H - a.H + k * (a.P + b.Q)) / (2 * k)); // a's rising flank meets b's falling flank (one slope for all)
                // The 45-degree end cuts against a's flanks.
                xs.Add((a.H + k * a.Q - _aftCut + MinX) / (k + 1));
                xs.Add((_foreCut + MaxX - a.H + k * a.P) / (k + 1));
            }
            foreach (var h in levels)
            {
                xs.Add(h - _aftCut + MinX);
                xs.Add(MaxX + _foreCut - h);
            }
            xs.Add((_foreCut + MaxX - _aftCut + MinX) / 2);
        }
    }

    private static double Envelope(List<Tent> tents, double x)
    {
        double best = double.NegativeInfinity;
        foreach (var t in tents)
            best = Math.Max(best, t.At(x));
        return best;
    }

    private static Polygon2 Build(List<RectM> internals, List<RectM> straddlers, double chamfer, double keel, Cap? nose, Cap? stern, double slope)
    {
        var all = internals.Concat(straddlers).ToList();
        double minX = all.Min(r => r.MinX);
        double maxX = all.Max(r => r.MaxX);
        if (nose != null)
            maxX = Math.Max(maxX, nose.TipX);
        if (stern != null)
            minX = Math.Min(minX, stern.TipX);
        if (maxX - minX < 2 * MinKeelHalfWidthM)
        {
            double mid = (minX + maxX) / 2;
            minX = mid - MinKeelHalfWidthM;
            maxX = mid + MinKeelHalfWidthM;
        }
        double c = Math.Min(chamfer, (maxX - minX) / 2);
        var port = new Edge
        {
            Internals = Prune(internals.Select(r => new Tent(r.MaxY, r.MinX, r.MaxX, slope))),
            Straddlers = Prune(straddlers.Select(r => new Tent(r.MaxY, r.MinX, r.MaxX, slope))),
            Keel = keel, Chamfer = c, MinX = minX, MaxX = maxX, Nose = nose, Stern = stern, Port = true,
        };
        var starboard = new Edge
        {
            Internals = Prune(internals.Select(r => new Tent(-r.MinY, r.MinX, r.MaxX, slope))),
            Straddlers = Prune(straddlers.Select(r => new Tent(-r.MinY, r.MinX, r.MaxX, slope))),
            Keel = keel, Chamfer = c, MinX = minX, MaxX = maxX, Nose = nose, Stern = stern, Port = false,
        };
        port.Prepare();
        starboard.Prepare();

        // Both edges are piecewise linear and bend only at the x values gathered here, so sampling there and joining the
        // samples with straight lines is exact.
        var xs = new SortedSet<double> { minX, maxX };
        port.AddBreaks(xs);
        starboard.AddBreaks(xs);
        foreach (var cap in new[] { nose, stern })
        {
            if (cap == null)
                continue;
            foreach (double x in cap.NodeXs())
                xs.Add(x);
            // Just before the base, so a cap that starts higher than the hull beside it rises there, not along a slope.
            xs.Add(cap.BaseX);
            xs.Add(cap.Mirror ? cap.BaseX + 1e-9 : cap.BaseX - 1e-9);
            xs.Add(cap.TipX);
            // Just past each straddler's end over the cap, where the outline drops from it to the cap.
            foreach (var r in straddlers)
                xs.Add(cap.Mirror ? r.MinX - 1e-9 : r.MaxX + 1e-9);
        }
        var samples = xs.Where(x => x >= minX && x <= maxX).ToList();

        // Counter-clockwise: starboard edge aft to fore, then port edge fore to aft.
        var ring = samples.Select(x => new Vec2(x, -starboard.At(x))).ToList();
        for (int i = samples.Count - 1; i >= 0; i--)
            ring.Add(new Vec2(samples[i], port.At(samples[i])));
        return new Polygon2(DropStraightPoints(ring));
    }

    /// <summary>Drops a tent that never rises above another: it cannot change the envelope.</summary>
    private static List<Tent> Prune(IEnumerable<Tent> tents)
    {
        var sorted = tents.Distinct().OrderByDescending(t => t.H).ThenBy(t => t.P).ThenBy(t => t.Q).ToList();
        var kept = new List<Tent>();
        foreach (var t in sorted)
        {
            // t lies under k everywhere when k is at least t's height at both ends of t's span.
            if (!kept.Any(k => Math.Min(k.At(t.P), k.At(t.Q)) >= t.H))
                kept.Add(t);
        }
        return kept;
    }

    /// <summary>Drops repeated points and points on a straight line between their neighbours.</summary>
    private static List<Vec2> DropStraightPoints(List<Vec2> ring)
    {
        var points = new List<Vec2>(ring);
        bool changed = true;
        while (changed && points.Count > 3)
        {
            changed = false;
            for (int i = 0; i < points.Count && points.Count > 3; i++)
            {
                var prev = points[(i + points.Count - 1) % points.Count];
                var cur = points[i];
                var next = points[(i + 1) % points.Count];
                var a = cur - prev;
                var b = next - cur;
                double scale = Math.Max(1, Math.Max(a.Length, b.Length));
                bool same = a.Length <= 1e-12 || b.Length <= 1e-12;
                bool straight = Math.Abs(Vec2.Cross(a, b)) <= 1e-12 * scale * scale && a.X * b.X + a.Y * b.Y >= 0;
                if (same || straight)
                {
                    points.RemoveAt(i);
                    changed = true;
                    i--;
                }
            }
        }
        return points;
    }
}
