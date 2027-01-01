using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Layout;

/// <summary>
/// Rule-based, deterministic plan-view ship layout. Plan view: +X fore, -X aft, +Y port, -Y starboard, metres.
/// <para>Stages:</para>
/// <list type="number">
/// <item>Classify every slot (internal, surface, external, straddle), its allowed faces and clear arc (<see cref="LayoutRules"/>).</item>
/// <item>Lay the internal spine fore to aft in the parts list's order (<see cref="LayoutSlotInput.ListOrder"/>), or, when that is not
/// known, in the style's CoreOrderForeToAft with the engines last. Each row is symmetric:
/// one slot on the centreline (the most protected lone one), and pairs of one design mirrored port and starboard outward.</item>
/// <item>Size a working box round the internals with the armour clearance (BulkheadGapM plus ArmorStandoffM) plus the armor; the exposed slots are placed against it.</item>
/// <item>Place straddlers across the armor line: aft and fore in centred rows, port and starboard along the sides. With a rounded or
/// blunt nose (stern) the fore (aft) row crosses where the cap round the internals is as wide as the row (see <see cref="HullContour"/>),
/// and the side slots keep to the straight part of the hull between the caps.</item>
/// <item>Place surface and external slots outside the hull on their faces, clear of every arc; port/starboard pairs mirror when Symmetric.
/// Each then settles in toward the contoured armor until it sits on it (an external stands off the skin), unless something is in the way.</item>
/// <item>Place mounted slots against their targets.</item>
/// <item>Wrap the contoured armor outline (<see cref="HullContour"/>) round every internal slot, pinned ones too, and through every
/// straddler at its armor line (and the spaced-armor skin round that).</item>
/// </list>
/// <para>The style's nose and stern are always used (designer overhaul Q3: the rounded nose is kept). A rounded or blunt end cannot
/// always be laid out cleanly (a gun whose arc covers everything in front of it); the validator then reports it, and the designer's
/// valid-spot snap and Fix all move the part in the way. <see cref="ShipLayout.Ends"/> says which ends it used.</para>
/// <para>The style's own <see cref="LayoutSettings"/> knobs (<see cref="ResolvedLayoutStyle.ApplyTo"/>) go on top of <see cref="Settings"/>.</para>
/// <para>Ship designer 1224: with a known list order the outer parts follow it too, each placed where its centre along the ship lies
/// between those of the rows before and after it. A gun the list puts behind an inside part goes to a side instead of the bow, and
/// pairs of thrusters it puts ahead of one stand out on the sides as pods, far enough out that their plumes pass the hull. An odd
/// number of thrusters (a lone one, a ring of three) keeps the stern: the odd one on a side would push the ship round.</para>
/// <para>Pinned slots keep their placement; the rest flow around them. Inputs are sorted by SlotId (ordinal) first and no randomness
/// is used, so the same inputs in any order give the same layout.</para>
/// </summary>
public sealed class AutoLayoutSolver
{
    public AutoLayoutSolver(LayoutSettings? settings = null)
    {
        Settings = settings ?? LayoutSettings.Default;
    }

    public LayoutSettings Settings { get; }

    /// <summary>
    /// Lays out <paramref name="slots"/> on <paramref name="hull"/> in <paramref name="style"/>.
    /// When <paramref name="previous"/> is given the result's LayoutVersion is one more than its, and pinned slots without their own
    /// <see cref="LayoutSlotInput.PinnedPlacement"/> keep the previous placement.
    /// </summary>
    public ShipLayout Solve(IReadOnlyList<LayoutSlotInput> slots, LayoutHullInput hull, ResolvedLayoutStyle style, ShipLayout? previous = null)
        => Solve(slots, hull, style, previous, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// <see cref="Solve(IReadOnlyList{LayoutSlotInput}, LayoutHullInput, ResolvedLayoutStyle, ShipLayout?)"/>, with the solar designs
    /// <paramref name="flat"/> whose side ring could not stand its roots on the hull laid on the plan's sides instead.
    /// </summary>
    ShipLayout Solve(IReadOnlyList<LayoutSlotInput> slots, LayoutHullInput hull, ResolvedLayoutStyle style, ShipLayout? previous, HashSet<string> flat)
    {
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(hull);
        ArgumentNullException.ThrowIfNull(style);
        if (!(hull.DiameterM > 0))
            throw new ArgumentOutOfRangeException(nameof(hull), hull.DiameterM, "Hull diameter must be above zero.");
        // Job solar-mounts-layout-1219: solar panels stand on the hull's spine unless the player mounted them on a side, so the rest
        // is laid out without them and they go on the spine after. Job dorsal-ventral-sensors-1219: so do the sensors and scanners
        // the player mounted dorsal or ventral. Job mount-roll-thirds-1220: and three or more side-mounted panels of one design, in a ring.
        var spine = slots.Where(s => LayoutRules.StandsOnSpine(s) || (SpineMounts.InSideRing(s, slots) && !flat.Contains(s.ComponentDesignId))).ToList();
        var rest = spine.Count == 0 ? slots : slots.Where(s => !spine.Contains(s)).ToList();
        // Designer overhaul (Q3): the style's own ends are always kept. A rounded nose is no longer swapped quietly for a plainer
        // one when it adds a layout error; the error shows, and the designer moves the part in the way (LayoutFix).
        var layout = new Run(Settings, rest, hull, style, previous, style.Ends).Execute();
        layout = SpineMounts.Place(layout, spine, slots, hull, style, style.ApplyTo(Settings), previous);
        // A hull too small to hold a panel's root anywhere (a probe shorter than its wings): that panel, and its twin, go on the
        // sides instead, as they would have been before the spine was the default. A scanner stays where the player mounted it
        // (the validator reports it off the hull).
        var homeless = spine.Where(s => LayoutRules.SpineByDefault(s) && !s.SideMount && !s.Pinned && !s.Held && !SpineMounts.OverHull(layout.ArmorOutlineM, layout.Find(s.SlotId)!))
            .Select(s => s.ComponentDesignId).ToHashSet(StringComparer.Ordinal);
        // Job mount-roll-thirds-1220: so does a side ring (three or more on a side) that cannot stand its roots on the hull, or finds
        // no spot clear of the other parts: its panels go on the plan's sides, port and starboard, as one or two do.
        bool Meets(SlotPlacement p) => layout.Slots.Any(o => o.SlotId != p.SlotId && o.RectM.OverlapArea(p.RectM) > Settings.AreaToleranceM2 && p.SharesHeightWith(o));
        var unrooted = spine.Where(s => LayoutRules.SpineByDefault(s) && s.SideMount && !s.Pinned && !s.Held
                                        && (!SpineMounts.OverHull(layout.ArmorOutlineM, layout.Find(s.SlotId)!) || Meets(layout.Find(s.SlotId)!)))
            .Select(s => s.ComponentDesignId).Where(flat.Add).ToList();
        if (homeless.Count == 0 && unrooted.Count == 0)
            return layout;
        // ADA-340: a side ring laid flat lets go of its panels' pins: they were kept at their places in the ring, which a panel on
        // the plan's side cannot stand in (it would be drawn flat at its ring box, off its side).
        return Solve(slots.Select(s => !spine.Contains(s) ? s
            : homeless.Contains(s.ComponentDesignId) ? s with { SideMount = true }
            : s.SideMount && flat.Contains(s.ComponentDesignId) && LayoutRules.SpineByDefault(s) ? s with { Pinned = false, Held = false, PinnedPlacement = null }
            : s).ToList(), hull, style, previous, flat);
    }

    private sealed class Item
    {
        public Item(LayoutSlotInput input) { Input = input; }

        public LayoutSlotInput Input { get; }
        public string Id => Input.SlotId;
        public LayoutMountKind Kind;
        public LayoutFace Faces;
        public double Length;
        public double Width;
        /// <summary>The part's own height (Z), and the height of its centre (its deck).</summary>
        public double Height;
        public double Z;
        /// <summary>On the bottom part of a stack of decks: the parts standing above it, at its spot of the plan.</summary>
        public List<Item>? Deck;
        /// <summary>A part standing on another's deck (placed with it).</summary>
        public bool OnDeck;
        public int Rotation;
        /// <summary>A pinned or held part's free tilt on top of <see cref="Rotation"/> (SlotPlacement.TiltDeg).</summary>
        public double Tilt;
        public RectM? Rect;
        public bool IsPinned;
        public bool IsMount;
        public LayoutFace Face;
        /// <summary>Set on the port item of a mirrored pair: its starboard twin.</summary>
        public Item? Twin;
        public bool IsTwin;
    }

    private sealed class Run
    {
        private readonly LayoutSettings _s;
        private readonly LayoutHullInput _hull;
        private readonly ResolvedLayoutStyle _style;
        private readonly ShipLayout? _previous;
        private readonly List<Item> _items;
        private readonly Dictionary<string, Item> _byId = new(StringComparer.Ordinal);
        private double _sliceDepth;
        // The hull's diameter: the input's, grown to hold the tallest part unless the input fixes it.
        private double _diameter;
        private readonly List<UnfittedPart> _unfitted = new();
        private readonly double _gap;
        /// <summary>Between an internal part and the armour: the bulkhead gap and the armour standoff (armour-standoff-1219).</summary>
        private readonly double _clear;
        private readonly double _armor;
        private readonly HullEnds _ends;
        // Where the nose and stern caps begin (infinity outward for a 45-degree end), once the fore and aft rows are placed.
        private double _sternBase = double.NegativeInfinity, _noseBase = double.PositiveInfinity;
        // One large weapon on the bow centreline (AssignFaces): the side weapons then cluster toward the bow round it, not amidships.
        private bool _spinal;
        // Ship designer 1224: the parts list's order is known (its rows differ), so every part keeps to it.
        private readonly bool _ordered;

        // Everything placed so far: footprints and clear-arc regions.
        private readonly List<RectM> _rects = new();
        private readonly List<Polygon2> _arcs = new();

        // Working box, set in stage 3: the exposed slots are placed against it. The final outline is the contour.
        private double _aftX, _foreX, _halfY, _chamfer;
        private Polygon2 _box = null!;
        private RectM _skinBox;
        // The contoured armor and skin round what is placed before the externals; they settle onto it.
        private Polygon2? _armorContour, _skinContour;

        public Run(LayoutSettings settings, IReadOnlyList<LayoutSlotInput> slots, LayoutHullInput hull, ResolvedLayoutStyle style, ShipLayout? previous,
            HullEnds ends)
        {
            _s = style.ApplyTo(settings);
            _ends = ends;
            _hull = hull;
            _style = style;
            _previous = previous;
            _diameter = hull.DiameterM;
            _sliceDepth = LayoutRules.SliceDepthM(hull.DiameterM);
            _gap = Math.Max(0, style.BulkheadGapM);
            _clear = style.ArmorClearanceM;
            _armor = Math.Max(0, hull.ArmorThicknessM);
            _ordered = slots.Select(s => s.ListOrder).Distinct().Count() > 1;
            _items = slots.OrderBy(s => s.SlotId, StringComparer.Ordinal).Select(s => new Item(s)).ToList();
            foreach (var item in _items)
            {
                if (string.IsNullOrEmpty(item.Id))
                    throw new ArgumentException("Every slot needs a SlotId.", nameof(slots));
                if (!_byId.TryAdd(item.Id, item))
                    throw new ArgumentException($"Slot id '{item.Id}' appears twice.", nameof(slots));
                if (!(item.Input.VolumeM3 >= 0))
                    throw new ArgumentException($"Slot '{item.Id}' has a negative or undefined volume.", nameof(slots));
            }
        }

        public ShipLayout Execute()
        {
            Classify();
            Pin();
            MarkMounts();
            FitDiameter();

            var internals = _items.Where(i => !i.IsPinned && !i.IsMount && i.Kind == LayoutMountKind.Internal).ToList();
            var exposed = _items.Where(i => !i.IsPinned && !i.IsMount && i.Kind != LayoutMountKind.Internal).ToList();

            var box = LayInternals(internals);
            SettleThrusters();
            AssignFaces(exposed);
            BuildOutline(box, exposed);
            PlaceRow(exposed, LayoutFace.Aft);
            PlaceRow(exposed, LayoutFace.Fore);
            (_sternBase, _noseBase) = HullContour.EndStations(Parts(), _clear, _armor, _s.StraddleInsideFraction, _ends);
            PlaceSideStraddlers(exposed);
            // Mounts on internals and straddlers go on before the externals, so the externals flow around them too.
            PlaceMounts(final: false);
            _armorContour = Contour(0);
            _skinContour = _style.SpacedArmor && _style.SpacedArmorGapM > 0 ? Contour(_style.SpacedArmorGapM) : null;
            // A rounded or blunt end reaches past the working box: the externals start from outside it.
            if (_ends.Nose != HullEndShape.Cut45 || _ends.Stern != HullEndShape.Cut45)
            {
                var reach = (_skinContour ?? _armorContour).Bounds;
                _aftX = Math.Min(_aftX, _armorContour.Bounds.MinX);
                _foreX = Math.Max(_foreX, _armorContour.Bounds.MaxX);
                _skinBox = RectM.FromMinMax(Math.Min(_skinBox.MinX, reach.MinX), _skinBox.MinY, Math.Max(_skinBox.MaxX, reach.MaxX), _skinBox.MaxY);
            }
            PlaceExternals(exposed);
            PlaceMounts(final: true);

            var outline = Contour(0);
            Polygon2? skin = _style.SpacedArmor && _style.SpacedArmorGapM > 0 ? Contour(_style.SpacedArmorGapM) : null;
            var placements = _items.Select(i => new SlotPlacement
            {
                SlotId = i.Id,
                ComponentDesignId = i.Input.ComponentDesignId,
                RectM = i.Rect!.Value,
                RotationDeg = i.Rotation,
                TiltDeg = i.Tilt,
                Side = LayoutRules.SideOf(i.Rect!.Value, outline, _s.AreaToleranceM2),
                MountedOnSlotId = i.Input.MountedOnSlotId,
                Pinned = i.Input.Pinned,
                Held = i.Input.Held && !i.Input.Pinned && i.IsPinned,
                ZM = i.Z,
                HeightM = i.Height,
                SideBySide = i.Input.SideBySide,
            }).ToList();

            return new ShipLayout
            {
                LayoutVersion = (_previous?.LayoutVersion ?? 0) + 1,
                StyleId = _style.Id,
                Slots = placements,
                ArmorOutlineM = outline,
                SpacedArmorOutlineM = skin,
                Ends = _ends,
                SliceDepthM = _sliceDepth,
                SliceAreaScale = _s.SliceAreaScale,
                Unfitted = _unfitted.OrderBy(u => u.SlotId, StringComparer.Ordinal).ToList(),
            };
        }

        // ---- Stage 1: classify and size ----

        private void Classify()
        {
            foreach (var item in _items)
            {
                item.Kind = LayoutRules.ClassifyKind(item.Input);
                item.Faces = LayoutRules.AllowedFaces(item.Input, _style);
                (item.Length, item.Width, item.Height) = LayoutRules.OwnSize(item.Input);
            }
        }

        /// <summary>Ship designer 1222b: an engine through the armour, which the internals never pass.</summary>
        private static bool IsThruster(Item item)
            => item.Input.Category == CoreCategory.Engines && item.Kind == LayoutMountKind.Straddle && (item.Faces & LayoutFace.Aft) != 0;

        /// <summary>
        /// Ship designer 1224: how far the parts list lets <paramref name="item"/>'s centre stand along the ship: no further fore than
        /// the placed parts of earlier rows, no further aft than those of later rows. Null when it says nothing, or the placed
        /// parts are themselves out of its order so that no spot fits.
        /// </summary>
        private (double Lo, double Hi)? Window(Item item)
        {
            if (!_ordered || item.Input.AnyOrder)
                return null;
            double lo = double.NegativeInfinity, hi = double.PositiveInfinity;
            foreach (var other in _items.Where(i => i.Rect != null && !i.Input.AnyOrder && i.Input.ListOrder != item.Input.ListOrder))
            {
                if (other.Input.ListOrder < item.Input.ListOrder)
                    hi = Math.Min(hi, other.Rect!.Value.Centre.X);
                else
                    lo = Math.Max(lo, other.Rect!.Value.Centre.X);
            }
            return lo > hi + _s.DistanceToleranceM ? null : (Math.Min(lo, hi), hi);
        }

        /// <summary>Whether a placed inside part stands in an earlier (<paramref name="earlier"/>) or later row than <paramref name="item"/>: the list keeps it off the bow, or off the stern.</summary>
        private bool HasInternal(Item item, bool earlier)
            => _ordered && !item.Input.AnyOrder && _items.Any(i => i.Rect != null && i.Kind == LayoutMountKind.Internal
                                           && (earlier ? i.Input.ListOrder < item.Input.ListOrder : i.Input.ListOrder > item.Input.ListOrder));

        // Ship designer 1222b: the pinned thrusters, placed after the internals (SettleThrusters) so they are never in the spine's way.
        private readonly List<Item> _thrustersPinned = new();

        private void Pin()
        {
            // A held slot (Q4: left where it was when another part moved) is kept like a pinned one.
            foreach (var item in _items.Where(i => i.Input.Pinned || i.Input.Held))
            {
                var previous = _previous?.Find(item.Id);
                RectM? rect = item.Input.PinnedPlacement?.RectM ?? previous?.RectM;
                if (rect == null)
                    continue; // Nothing to keep yet: lay it out normally this time.
                item.Rect = rect;
                item.Rotation = item.Input.PinnedPlacement?.RotationDeg ?? previous!.RotationDeg;
                item.Tilt = item.Input.PinnedPlacement?.TiltDeg ?? previous!.TiltDeg;
                item.Z = item.Input.PinnedPlacement?.ZM ?? previous!.ZM;
                item.IsPinned = true;
                if (IsThruster(item))
                    _thrustersPinned.Add(item);
                else
                    AddPlaced(item, rect.Value, LayoutFace.None);
            }
        }

        /// <summary>
        /// Ship designer 1222b (beads on a string): the pinned thrusters keep their height, but none is left standing in the spine:
        /// when one overlaps an internal part (along, across and up and down; a part tucked inside an engine ring, clear of its
        /// engines, may stay alongside them), that engine design's pinned engines move aft together until they are clear of every
        /// internal part they would meet, the armour clearance kept; or, when all of them stand off the centreline (side pods) and
        /// that is the shorter way, straight out from it. One pinned wholly clear of the internals (a nacelle beside the hull)
        /// stays where it was put.
        /// </summary>
        private void SettleThrusters()
        {
            const double Tol = 1e-6;
            var internals = _items.Where(i => i.Rect != null && i.Kind == LayoutMountKind.Internal).ToList();
            foreach (var group in _thrustersPinned.GroupBy(i => i.Input.ComponentDesignId))
            {
                bool Meets(Item engine, Item part)
                {
                    var e = engine.Rect!.Value;
                    var p = part.Rect!.Value;
                    bool across = Math.Min(e.MaxY, p.MaxY) - Math.Max(e.MinY, p.MinY) > Tol;
                    bool up = Math.Abs(engine.Z - part.Z) < (engine.Height + part.Height) / 2 - Tol || engine.Height <= 0 || part.Height <= 0;
                    return across && up;
                }
                bool inSpine = group.Any(e => internals.Any(p => Meets(e, p) && Math.Min(e.Rect!.Value.MaxX, p.Rect!.Value.MaxX)
                                                                - Math.Max(e.Rect!.Value.MinX, p.Rect!.Value.MinX) > Tol));
                double deficit = 0, outward = 0;
                if (inSpine)
                    foreach (var engine in group)
                        foreach (var part in internals.Where(p => Meets(engine, p)))
                        {
                            var e = engine.Rect!.Value;
                            var p = part.Rect!.Value;
                            deficit = Math.Max(deficit, e.MaxX - (p.MinX - _clear));
                            outward = Math.Max(outward, e.Centre.Y >= 0 ? p.MaxY + _clear + _armor - e.MinY : e.MaxY - (p.MinY - _clear - _armor));
                        }
                bool pods = inSpine && outward < deficit && group.All(e => Math.Abs(e.Rect!.Value.Centre.Y) > e.Width / 2 - Tol)
                            && group.Select(e => Math.Round(e.Z, 3)).Distinct().Count() == 1;
                foreach (var engine in group)
                {
                    if (pods)
                    {
                        var e = engine.Rect!.Value;
                        engine.Rect = new RectM(e.Centre.X, e.Centre.Y + (e.Centre.Y >= 0 ? outward : -outward), e.Length, e.Width);
                    }
                    else if (deficit > Tol)
                    {
                        var e = engine.Rect!.Value;
                        engine.Rect = new RectM(e.Centre.X - deficit, e.Centre.Y, e.Length, e.Width);
                    }
                    AddPlaced(engine, engine.Rect!.Value, LayoutFace.None);
                }
            }
        }

        /// <summary>A slot is laid against its target when the target exists, is not itself, and the mount chain has no loop.</summary>
        private void MarkMounts()
        {
            foreach (var item in _items.Where(i => !i.IsPinned && i.Input.MountedOnSlotId != null))
            {
                if (!_byId.TryGetValue(item.Input.MountedOnSlotId!, out var target) || target == item)
                    continue;
                var seen = new HashSet<Item> { item };
                var current = target;
                bool loop = false;
                while (!current.IsPinned && current.Input.MountedOnSlotId != null
                       && _byId.TryGetValue(current.Input.MountedOnSlotId, out var next))
                {
                    if (!seen.Add(current))
                    {
                        loop = true;
                        break;
                    }
                    current = next;
                }
                item.IsMount = !loop;
            }
        }

        /// <summary>
        /// The hull's height holds the tallest part inside it or through its armour (job component-shapes): the diameter grows to
        /// that part's height plus the armour and bulkhead gap each side. A hull whose diameter the design fixes keeps it; a part
        /// too tall (or too wide every way) for it is reported (<see cref="ShipLayout.Unfitted"/>) and placed at its own size anyway.
        /// </summary>
        private void FitDiameter()
        {
            double margin = 2 * (_armor + _clear);
            var held = _items.Where(i => !i.IsMount && i.Kind is LayoutMountKind.Internal or LayoutMountKind.Straddle).ToList();
            double tallest = held.Select(i => i.Height + 2 * Math.Abs(i.Z)).DefaultIfEmpty(0).Max();
            if (!_hull.FixedDiameter)
                _diameter = Math.Max(_diameter, tallest + margin);
            else
            {
                double inner = _diameter - margin;
                foreach (var item in held)
                {
                    if (item.Height + 2 * Math.Abs(item.Z) > inner + _s.DistanceToleranceM)
                        _unfitted.Add(new UnfittedPart(item.Id, string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "Slot '{0}' does not fit: it is {1:0.##} m tall; the hull's fixed {2:0.##} m diameter leaves {3:0.##} m inside the armour.", item.Id, item.Height, _diameter, Math.Max(0, inner))));
                    else if (item.Kind == LayoutMountKind.Internal && !item.Input.SpansBeam && Math.Min(item.Length, item.Width) > inner + _s.DistanceToleranceM)
                        _unfitted.Add(new UnfittedPart(item.Id, string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "Slot '{0}' does not fit: it is {1:0.##} m wide either way; the hull's fixed {2:0.##} m diameter leaves {3:0.##} m inside the armour.", item.Id, Math.Min(item.Length, item.Width), _diameter, Math.Max(0, inner))));
                }
            }
            _sliceDepth = LayoutRules.SliceDepthM(_diameter);
        }

        // ---- Stage 2: internal spine ----

        private int SectionRank(CoreCategory category)
        {
            if (category == CoreCategory.Engines)
                return int.MaxValue;
            // A style with the fuel last before the engines (the default) has it there, aft of the parts it does not name too (drives, batteries).
            if (category == CoreCategory.Fuel && _style.CoreOrderForeToAft.Where(c => c != CoreCategory.Engines).Select(c => (CoreCategory?)c).LastOrDefault() == category)
                return int.MaxValue - 1;
            int index = -1;
            for (int i = 0; i < _style.CoreOrderForeToAft.Count; i++)
            {
                if (_style.CoreOrderForeToAft[i] == category)
                {
                    index = i;
                    break;
                }
            }
            return index >= 0 ? index : 1000 + (int)category;
        }

        /// <summary>
        /// Decks (job component-shapes). Parts keep their own height, so the hull's inner height (<paramref name="budget"/>) holds
        /// several one above another at one spot of the plan, centred on the plan (Z = 0): the copies of one part in one section
        /// stand in stacks, as many to a stack as the height holds, the stacks as even as can be (copies still pair port and
        /// starboard when there are two or more stacks). Only identical copies stack (designer-fixes item 4): different parts never
        /// stand on one another, they go one after another along the spine. Each stack is laid out as its first part
        /// (<see cref="Item.Deck"/> holds the rest, at its spot). A part laid across the ship (a shuttlebay) stands alone. Copies the
        /// player stood side by side (<see cref="LayoutSlotInput.SideBySide"/>) make a stack each side, alike, and an odd one in the middle.
        /// </summary>
        private List<Item> StackDecks(List<Item> internals, double budget)
        {
            var stacks = new List<Item>();
            double gapZ = Math.Max(0, _s.InternalSpacingM);
            foreach (var group in internals
                         .GroupBy(i => (i.Input.Category, i.Input.ComponentDesignId, i.Length, i.Width, i.Height,
                             LayoutRules.ProtectRank(i.Input, _style), i.Input.ProtectPriority, i.Input.SpansBeam, i.Input.ListOrder, i.Input.SideBySide))
                         .OrderBy(g => g.Key.ComponentDesignId, StringComparer.Ordinal).ThenBy(g => g.First().Id, StringComparer.Ordinal))
            {
                var members = group.OrderBy(i => i.Id, StringComparer.Ordinal).ToList();
                double h = members[0].Height;
                int per = h > 0 && budget > 0 ? Math.Max(1, (int)Math.Floor((budget + gapZ + _s.DistanceToleranceM) / (h + gapZ))) : 1;
                if (per < 2 || members.Count < 2 || group.Key.SpansBeam)
                {
                    stacks.AddRange(members);
                    continue;
                }
                if (group.Key.SideBySide && members.Count % 2 == 1)
                {
                    stacks.Add(members[0]);
                    members.RemoveAt(0);
                }
                int count = group.Key.SideBySide ? 2 * ((members.Count / 2 + per - 1) / per) : (members.Count + per - 1) / per;
                int next = 0;
                for (int k = 0; k < count; k++)
                {
                    int n = members.Count / count + (k < members.Count % count ? 1 : 0);
                    var deck = members.GetRange(next, n);
                    next += n;
                    deck[0].Deck = n > 1 ? deck.Skip(1).ToList() : null;
                    Restack(deck[0], gapZ);
                    stacks.Add(deck[0]);
                }
            }

            return SpineOrder(stacks);
        }

        /// <summary>Stands <paramref name="bottom"/> and its <see cref="Item.Deck"/> one above another, the whole centred on Z = 0.</summary>
        static void Restack(Item bottom, double gapZ)
        {
            var all = Members(bottom).ToList();
            double total = all.Sum(i => i.Height) + (all.Count - 1) * gapZ;
            double at = -total / 2;
            foreach (var part in all)
            {
                part.Z = at + part.Height / 2;
                part.OnDeck = !ReferenceEquals(part, bottom);
                at += part.Height + gapZ;
            }
        }

        /// <summary>A spine item and the parts on its decks.</summary>
        static IEnumerable<Item> Members(Item item) => item.Deck == null ? new[] { item } : item.Deck.Prepend(item);

        /// <summary>A spine item's height: its own, or its stack's or column's.</summary>
        static double StackHeight(Item item)
            => item.Deck == null ? item.Height : Members(item).Max(d => d.Z + d.Height / 2) - Members(item).Min(d => d.Z - d.Height / 2);

        /// <summary>A spine item's footprint: the largest length and width of its parts.</summary>
        static double FootLength(Item item) => item.Deck == null ? item.Length : Members(item).Max(i => i.Length);

        static double FootWidth(Item item) => item.Deck == null ? item.Width : Members(item).Max(i => i.Width);

        /// <summary>Spine items that may pair port and starboard: one design, one footprint, one protection, one stack size.</summary>
        (string, double, double, int, int, int) PairKey(Item i)
            => (i.Input.ComponentDesignId, FootLength(i), FootWidth(i), LayoutRules.ProtectRank(i.Input, _style), i.Input.ProtectPriority,
                i.Deck?.Count ?? 0);

        /// <summary>
        /// Spine items fore to aft: in the design's list order (designer overhaul phase 4, Q2; ship designer 1224: before any rule of
        /// the style), then, when that is not known, the style's sections (<see cref="SectionRank"/>: the engines last), most
        /// protected first, biggest, and by id.
        /// </summary>
        List<Item> SpineOrder(IEnumerable<Item> items)
            => items.OrderBy(i => i.Input.ListOrder)
                .ThenBy(i => SectionRank(i.Input.Category)).ThenBy(i => (int)i.Input.Category)
                .ThenBy(i => i, Comparer<Item>.Create((a, b) => LayoutRules.CompareProtection(a.Input, b.Input, _style)))
                .ThenByDescending(i => FootLength(i) * FootWidth(i))
                .ThenBy(i => i.Id, StringComparer.Ordinal)
                .ToList();

        private RectM? LayInternals(List<Item> parts)
        {
            double innerD = _diameter - 2 * (_armor + _clear);
            var internals = StackDecks(parts, Math.Max(0, innerD));
            double totalArea = internals.Sum(i => FootLength(i) * FootWidth(i));
            double width;
            if (_hull.LengthHintM is > 0)
                width = totalArea / Math.Max(_hull.LengthHintM.Value - 2 * (_armor + _clear), 1e-9);
            else
                width = Math.Sqrt(totalArea / (_style.TargetAspect > 0 ? _style.TargetAspect : 1.0));
            if (innerD > 0)
                width = Math.Min(width, innerD);
            // About as wide as the tallest stack of decks is high, so the section is not a tall slot.
            if (internals.Count > 0)
                width = Math.Max(width, Math.Min(innerD > 0 ? innerD : double.PositiveInfinity, internals.Max(StackHeight)));
            foreach (var item in internals)
                width = Math.Max(width, item.Input.SpansBeam ? item.Width : Math.Min(FootLength(item), FootWidth(item)));
            // Copies the player stood side by side share a row, however narrow the hull would be without them.
            foreach (var group in internals.Where(i => i.Input.SideBySide).GroupBy(i => (i.Input.ListOrder, i.Input.ComponentDesignId)))
            {
                var first = group.First();
                double across = Math.Min(FootLength(first), FootWidth(first));
                int abreast = Math.Min(2 + group.Count() % 2, group.Count());
                width = Math.Max(width, abreast * across + (abreast - 1) * _s.InternalSpacingM);
            }
            foreach (var item in internals)
            {
                // A part across the ship (a shuttlebay) keeps its own size, on the centreline (a lone slot in its row), never turned.
                if (item.Input.SpansBeam)
                    continue;
                if (FootWidth(item) > width + _s.DistanceToleranceM && FootLength(item) <= width + _s.DistanceToleranceM)
                {
                    foreach (var part in Members(item))
                    {
                        (part.Length, part.Width) = (part.Width, part.Length);
                        part.Rotation = 90;
                    }
                }
            }

            // Sections in spine order (a list row, or a category where the list order is not known); inside a section, most
            // protected first, then biggest, then by id.
            var sections = SpineOrder(internals)
                .GroupBy(i => (i.Input.ListOrder, SectionRank(i.Input.Category), (int)i.Input.Category))
                .Select(g => g.ToList())
                .ToList();

            // Pack each section into rows no wider than the width budget. Each row: (items, y offsets, first row of its section).
            // Every row is symmetric: at most one slot on the centreline, the rest in mirrored pairs of one design stacked
            // outward. A design with an odd count puts one on the centreline first. A lone slot that finds the centre taken
            // starts a new row, and a pair too wide for an empty row is laid as two lone slots, one row each.
            var rows = new List<(List<Item> Items, List<double> Ys, bool NewSection)>();
            double spacing = _s.InternalSpacingM;
            foreach (var section in sections)
            {
                bool first = true;
                Item? centre = null;
                var pairs = new List<(Item Port, Item Starboard)>();

                double RowWidth(double centreWidth) => centreWidth + pairs.Sum(p => 2 * (spacing + FootWidth(p.Port)));
                bool Fits(double rowWidth) => rowWidth <= width + _s.DistanceToleranceM;

                void Close()
                {
                    if (centre == null && pairs.Count == 0)
                        return;
                    var items = new List<Item>();
                    var ys = new List<double>();
                    double edge = -spacing / 2;
                    if (centre != null)
                    {
                        items.Add(centre);
                        ys.Add(0);
                        edge = FootWidth(centre) / 2;
                    }
                    foreach (var (port, starboard) in pairs)
                    {
                        double y = edge + spacing + FootWidth(port) / 2;
                        items.Add(port);
                        ys.Add(y);
                        items.Add(starboard);
                        ys.Add(-y);
                        edge = y + FootWidth(port) / 2;
                    }
                    rows.Add((items, ys, first));
                    first = false;
                    centre = null;
                    pairs.Clear();
                }

                void AddSingle(Item item)
                {
                    if (centre != null || (pairs.Count > 0 && !Fits(RowWidth(FootWidth(item)))))
                        Close();
                    centre = item;
                }

                void AddPair(Item port, Item starboard)
                {
                    if (centre != null || pairs.Count > 0)
                    {
                        double now = RowWidth(centre?.Width ?? -spacing);
                        if (!Fits(now + 2 * (spacing + FootWidth(port))))
                            Close();
                    }
                    if (centre == null && pairs.Count == 0 && !Fits(2 * FootWidth(port) + spacing))
                    {
                        AddSingle(port);
                        AddSingle(starboard);
                        return;
                    }
                    pairs.Add((port, starboard));
                }

                // Only equally protected slots pair up: a more protected one keeps the centreline.
                foreach (var group in section.GroupBy(PairKey))
                {
                    var members = group.ToList();
                    int k = 0;
                    if (members.Count % 2 == 1)
                        AddSingle(members[k++]);
                    for (; k + 1 < members.Count; k += 2)
                        AddPair(members[k], members[k + 1]);
                }
                Close();
            }

            double totalLength = 0;
            for (int r = 0; r < rows.Count; r++)
            {
                totalLength += rows[r].Items.Max(FootLength);
                if (r > 0)
                    totalLength += rows[r].NewSection ? _gap : _s.InternalSpacingM;
            }

            // Fore to aft, centred on X = 0 when nothing is pinned. A row that would hit a pinned slot moves aft past it; never past a
            // pinned thruster (ship designer 1222b), which moves out of the spine instead (SettleThrusters). Ship designer 1224: a row
            // listed after a pinned inside part starts no further fore than level with it, and the whole spine starts further fore when a
            // row listed before one would otherwise end up aft of it.
            var pinnedRects = _items.Where(i => i.IsPinned && !_thrustersPinned.Contains(i)).Select(i => i.Rect!.Value).ToList();
            var pinnedRows = !_ordered ? new List<(int Order, double X)>()
                : _items.Where(i => i.IsPinned && i.Kind == LayoutMountKind.Internal).Select(i => (Order: i.Input.ListOrder, X: i.Rect!.Value.Centre.X)).ToList();
            double begin = totalLength / 2;
            double[] centres = Stations(begin);
            for (int tries = 0; tries < 50; tries++)
            {
                double late = 0;
                for (int r = 0; r < rows.Count; r++)
                    foreach (var pin in pinnedRows.Where(p => p.Order > rows[r].Items[0].Input.ListOrder))
                        late = Math.Max(late, pin.X - centres[r]);
                if (late <= _s.DistanceToleranceM)
                    break;
                begin += late;
                centres = Stations(begin);
            }

            // Each row's centre along the ship, the first starting at `from`.
            double[] Stations(double from)
            {
                var at = new double[rows.Count];
                double cursor = from;
                for (int r = 0; r < rows.Count; r++)
                {
                    var row = rows[r];
                    if (r > 0)
                        cursor -= row.NewSection ? _gap : _s.InternalSpacingM;
                    double rowLength = row.Items.Max(FootLength);
                    foreach (var pin in pinnedRows.Where(p => p.Order < row.Items[0].Input.ListOrder))
                        cursor = Math.Min(cursor, pin.X + rowLength / 2);
                    while (true)
                    {
                        double centreX = cursor - rowLength / 2;
                        double pushTo = double.PositiveInfinity;
                        for (int k = 0; k < row.Items.Count; k++)
                        {
                            var rect = new RectM(centreX, row.Ys[k], FootLength(row.Items[k]), FootWidth(row.Items[k]));
                            foreach (var pinned in pinnedRects)
                            {
                                if (pinned.Expanded(_gap).OverlapArea(rect) > _s.AreaToleranceM2)
                                    pushTo = Math.Min(pushTo, pinned.MinX - _gap);
                            }
                        }
                        if (double.IsPositiveInfinity(pushTo))
                            break;
                        cursor = pushTo;
                    }
                    at[r] = cursor - rowLength / 2;
                    cursor -= rowLength;
                }
                return at;
            }

            for (int r = 0; r < rows.Count; r++)
            {
                for (int k = 0; k < rows[r].Items.Count; k++)
                {
                    // Each part of a stack or column at its own size, centred on the same spot.
                    foreach (var part in Members(rows[r].Items[k]))
                    {
                        var rect = new RectM(centres[r], rows[r].Ys[k], part.Length, part.Width);
                        part.Rect = rect;
                        AddPlaced(part, rect, LayoutFace.None);
                    }
                }
            }

            RectM? box = null;
            foreach (var item in _items.Where(i => i.Rect != null && i.Kind == LayoutMountKind.Internal))
                box = box == null ? item.Rect!.Value : box.Value.Union(item.Rect!.Value);
            return box;
        }

        // ---- Faces for exposed slots ----

        private void AssignFaces(List<Item> exposed)
        {
            var used = new Dictionary<LayoutFace, int>
            {
                [LayoutFace.Port] = 0, [LayoutFace.Starboard] = 0, [LayoutFace.Fore] = 0, [LayoutFace.Aft] = 0,
            };
            // Weapons (item 11): a large one goes in the fore or aft row, pairs of one design together, alternating fore and aft;
            // exactly one large weapon is a spinal mount, alone in the fore row on the centreline. Small ones stay on the sides.
            double total = _items.Sum(i => i.Input.VolumeM3);
            var large = exposed.Where(i => i.Input.Category == CoreCategory.Weapons && i.Kind == LayoutMountKind.Straddle
                                           && (i.Faces & LayoutFace.Fore) != 0 && !HasInternal(i, earlier: true) && i.Input.VolumeM3 >= _s.LargeWeaponShare * total && total > 0)
                .OrderBy(i => i.Input.ComponentDesignId, StringComparer.Ordinal).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();
            _spinal = large.Count == 1;
            for (int k = 0; k < large.Count; k++)
                large[k].Face = k / 2 % 2 == 1 && (large[k].Faces & LayoutFace.Aft) != 0 && !HasInternal(large[k], earlier: false) ? LayoutFace.Aft : LayoutFace.Fore;
            var groups = exposed
                .Where(i => !large.Contains(i))
                .OrderBy(i => i.Input.ComponentDesignId, StringComparer.Ordinal)
                .ThenBy(i => i.Id, StringComparer.Ordinal)
                .GroupBy(i => (i.Input.ComponentDesignId, i.Kind, i.Faces, i.Length, i.Width, i.Input.ListOrder));
            foreach (var group in groups)
            {
                var members = group.ToList();
                if (members[0].Input.Category == CoreCategory.Engines && (members[0].Faces & LayoutFace.Aft) != 0)
                {
                    // At the stern, the style's place for them, unless the list puts them ahead of a part inside the hull: pairs
                    // of them then stand out on the sides as pods. An odd number cannot thrust evenly there and keeps the stern.
                    foreach (var m in members)
                        m.Face = LayoutFace.Aft;
                    if (members.Count % 2 == 0 && IsThruster(members[0]) && HasInternal(members[0], earlier: false))
                        for (int k = 0; k + 1 < members.Count; k += 2)
                        {
                            Pair(members[k], members[k + 1]);
                            members[k].Kind = members[k + 1].Kind = LayoutMountKind.External;
                        }
                    continue;
                }
                if (_style.Symmetric && (members[0].Faces & LayoutFace.Both) == LayoutFace.Both)
                {
                    for (int k = 0; k + 1 < members.Count; k += 2)
                        Pair(members[k], members[k + 1]);
                    if (members.Count % 2 == 1)
                    {
                        var last = members[^1];
                        last.Face = (last.Faces & LayoutFace.Fore) != 0 && !HasInternal(last, earlier: true) ? LayoutFace.Fore
                            : (last.Faces & LayoutFace.Aft) != 0 && !HasInternal(last, earlier: false) ? LayoutFace.Aft
                            : LayoutFace.Port;
                    }
                    continue;
                }
                foreach (var m in members)
                {
                    LayoutFace best = LayoutFace.None;
                    foreach (var face in new[] { LayoutFace.Port, LayoutFace.Starboard, LayoutFace.Fore, LayoutFace.Aft })
                    {
                        if ((m.Faces & face) != 0 && (best == LayoutFace.None || used[face] < used[best]))
                            best = face;
                    }
                    m.Face = best == LayoutFace.None ? LayoutFace.Port : best;
                    used[m.Face]++;
                }
                // Symmetric: on the fore or aft face too, surface and external slots of one design go in mirrored pairs
                // either side of the centreline (a pair of fore sensors), and an odd one on it (PlaceExternals).
                if (_style.Symmetric && members[0].Kind is LayoutMountKind.External or LayoutMountKind.Surface)
                {
                    foreach (var face in new[] { LayoutFace.Fore, LayoutFace.Aft })
                    {
                        var onFace = members.Where(m => m.Face == face).ToList();
                        for (int k = 0; k + 1 < onFace.Count; k += 2)
                        {
                            onFace[k].Twin = onFace[k + 1];
                            onFace[k + 1].IsTwin = true;
                        }
                    }
                }
            }

            static void Pair(Item port, Item starboard)
            {
                port.Face = LayoutFace.Port;
                starboard.Face = LayoutFace.Starboard;
                port.Twin = starboard;
                starboard.IsTwin = true;
            }

            // Each exposed slot turns to point out of its face (an engine always fires aft); a quarter turn swaps its length and width.
            foreach (var item in exposed)
            {
                item.Rotation = LayoutRules.RotationOn(item.Input, item.Face);
                if (item.Rotation % 180 != 0)
                    (item.Length, item.Width) = (item.Width, item.Length);
            }
        }

        // ---- Stage 3: armor outline ----

        private void BuildOutline(RectM? box, List<Item> exposed)
        {
            double f = Math.Clamp(_s.StraddleInsideFraction, 0, 1);
            var straddlers = exposed.Where(i => i.Kind == LayoutMountKind.Straddle).ToList();
            double aftDepth = straddlers.Where(i => i.Face == LayoutFace.Aft).Select(i => f * i.Length).DefaultIfEmpty(0).Max();
            double foreDepth = straddlers.Where(i => i.Face == LayoutFace.Fore).Select(i => f * i.Length).DefaultIfEmpty(0).Max();
            double sideDepth = straddlers.Where(i => i.Face is LayoutFace.Port or LayoutFace.Starboard).Select(i => f * i.Width).DefaultIfEmpty(0).Max();

            var inner = box ?? new RectM(0, 0, 0, 0);
            double halfInner = Math.Max(Math.Abs(inner.MinY), Math.Abs(inner.MaxY));
            double e = _clear + _armor;
            // The 45-degree corner cut keeps at least the armour clearance (bulkhead gap and armour standoff) between the cut and the internal box corner.
            _chamfer = Math.Max(0, Math.Min(e, 2 * e - Math.Sqrt(2) * _clear));

            _aftX = inner.MinX - _clear - Math.Max(_armor, aftDepth);
            _foreX = inner.MaxX + _clear + Math.Max(_armor, foreDepth);
            _halfY = halfInner + _clear + Math.Max(_armor, sideDepth);
            _halfY = Math.Max(_halfY, RowWidth(straddlers, LayoutFace.Aft) / 2 + _chamfer);
            _halfY = Math.Max(_halfY, RowWidth(straddlers, LayoutFace.Fore) / 2 + _chamfer);
            _box = LayoutRules.ChamferedOutline(_aftX, _foreX, _halfY, _chamfer);

            double g = _style.SpacedArmor && _style.SpacedArmorGapM > 0 ? _style.SpacedArmorGapM : 0;
            _skinBox = RectM.FromMinMax(_aftX - g, -_halfY - g, _foreX + g, _halfY + g);

            // Pinned slots were placed before there was an outline to tell their face; now their arcs can be kept clear too.
            foreach (var item in _items.Where(i => i.IsPinned && i.Kind != LayoutMountKind.Internal))
            {
                var rect = item.Rect!.Value;
                var arc = LayoutRules.EffectiveArc(item.Input, item.Kind, rect, LayoutRules.FaceOf(rect, _box), _s);
                if (arc != null)
                    _arcs.Add(LayoutRules.ArcPolygon(rect, arc.Value, item.Tilt));
            }
        }

        private double RowWidth(List<Item> items, LayoutFace face)
        {
            var row = items.Where(i => i.Face == face).ToList();
            return row.Count == 0 ? 0 : row.Sum(i => i.Width) + _s.MountSpacingM * (row.Count - 1);
        }

        // ---- Stage 4: straddlers ----

        /// <summary>
        /// Aft or fore straddlers: one row across the belt line, centred on the centreline (a palindrome when Symmetric). With a rounded
        /// or blunt end the row crosses the armour where the cap round the internals is still as wide as the row, so it sits inside the
        /// curve, but its armour line at least the armour clearance (bulkhead gap and armour standoff) clear of the internals behind each slot.
        /// <para>Designer-fixes item 2: at the stern, three or more of one engine design stand in a ring round the ship's axis (one at
        /// the top, the rest evenly round), unless the style puts them side by side (<see cref="ResolvedLayoutStyle.EnginesSideBySide"/>)
        /// or the hull's fixed diameter cannot hold the ring. The ring takes the middle of the row, as wide as it is across.</para>
        /// </summary>
        private void PlaceRow(List<Item> exposed, LayoutFace face)
        {
            var row = exposed.Where(i => i.Kind == LayoutMountKind.Straddle && i.Face == face)
                .OrderBy(i => i.Input.ComponentDesignId, StringComparer.Ordinal)
                .ThenBy(i => i.Id, StringComparer.Ordinal)
                .ToList();
            if (row.Count == 0)
                return;

            // The rings: each its members, its radius, and how wide it stands across the row.
            var rings = new List<(List<Item> Members, double Radius, double Across)>();
            if (face == LayoutFace.Aft && !_style.EnginesSideBySide)
            {
                double margin = 2 * (_armor + _clear);
                foreach (var group in row.Where(i => i.Input.Category == CoreCategory.Engines)
                             .GroupBy(i => (i.Input.ComponentDesignId, i.Length, i.Width, i.Height)))
                {
                    var members = group.ToList();
                    if (members.Count < 3)
                        continue;
                    double radius = RingRadius(members.Count, members[0].Width, members[0].Height);
                    double across = 2 * radius + Math.Max(members[0].Width, members[0].Height);
                    if (_hull.FixedDiameter && across > _diameter - margin + _s.DistanceToleranceM)
                        continue;
                    rings.Add((members, radius, across));
                    if (!_hull.FixedDiameter && across + margin > _diameter)
                    {
                        _diameter = across + margin;
                        _sliceDepth = LayoutRules.SliceDepthM(_diameter);
                    }
                }
            }
            var ringed = rings.SelectMany(r => r.Members).ToHashSet();
            row = row.Where(i => !ringed.Contains(i)).ToList();

            // The row's entries left to right: a lone part (radius 0), or a whole ring.
            var entries = new List<(List<Item> Members, double Radius, double Across)>();
            if (_style.Symmetric)
            {
                var left = new List<Item>();
                var right = new List<Item>();
                var middle = new List<Item>();
                foreach (var group in row.GroupBy(i => (i.Input.ComponentDesignId, i.Width)))
                {
                    var members = group.ToList();
                    for (int k = 0; k + 1 < members.Count; k += 2)
                    {
                        left.Add(members[k]);
                        right.Add(members[k + 1]);
                    }
                    if (members.Count % 2 == 1)
                        middle.Add(members[^1]);
                }
                right.Reverse();
                entries.AddRange(left.Select(i => (new List<Item> { i }, 0.0, i.Width)));
                entries.AddRange(rings);
                entries.AddRange(middle.Concat(right).Select(i => (new List<Item> { i }, 0.0, i.Width)));
            }
            else
            {
                entries.AddRange(rings);
                entries.AddRange(row.Select(i => (new List<Item> { i }, 0.0, i.Width)));
            }

            double f = Math.Clamp(_s.StraddleInsideFraction, 0, 1);
            double total = entries.Sum(e => e.Across) + _s.MountSpacingM * (entries.Count - 1);
            double y = -total / 2;
            bool capped = face == LayoutFace.Fore ? _ends.Nose != HullEndShape.Cut45 : _ends.Stern != HullEndShape.Cut45;
            double? station = capped ? HullContour.CapStation(Parts(), _clear, _armor, f, _ends, face, -total / 2, total / 2) : null;
            foreach (var (members, radius, width) in entries)
            {
                var item = members[0];
                double centreX = face == LayoutFace.Aft
                    ? _aftX + f * item.Length - item.Length / 2
                    : _foreX - f * item.Length + item.Length / 2;
                if (station != null)
                {
                    var band = RectM.FromMinMax(-1e6, y - _gap, 1e6, y + width + _gap);
                    var behind = _items.Where(i => i.Rect != null && i.Kind == LayoutMountKind.Internal && i.Rect.Value.OverlapArea(band) > 0)
                        .Select(i => i.Rect!.Value).ToList();
                    if (face == LayoutFace.Fore)
                    {
                        double clear = behind.Count > 0 ? behind.Max(r => r.MaxX) + _clear + f * item.Length : double.NegativeInfinity;
                        centreX = Math.Max(station.Value, clear) - f * item.Length + item.Length / 2;
                    }
                    else
                    {
                        double clear = behind.Count > 0 ? behind.Min(r => r.MinX) - _clear - f * item.Length : double.PositiveInfinity;
                        centreX = Math.Min(station.Value, clear) + f * item.Length - item.Length / 2;
                    }
                }
                if (members.Count > 1)
                {
                    // A ring: one at the top, the rest evenly round, mirrored port and starboard.
                    double middleY = y + width / 2;
                    for (int k = 0; k < members.Count; k++)
                    {
                        double angle = Math.PI / 2 + 2 * Math.PI * k / members.Count;
                        var member = members[k];
                        var at = new RectM(centreX, middleY + radius * Math.Cos(angle), member.Length, member.Width);
                        member.Z = radius * Math.Sin(angle);
                        member.Rect = at;
                        AddPlaced(member, at, face);
                    }
                    y += width + _s.MountSpacingM;
                    continue;
                }
                var rect = new RectM(centreX, y + item.Width / 2, item.Length, item.Width);
                y += item.Width + _s.MountSpacingM;
                if (Blockers(rect, item, face, alongX: false).Count > 0)
                {
                    // No spot keeps every arc clear: at least one that overlaps no placed slot (as the side and external
                    // fallbacks do), before the row's own spot.
                    rect = Scan(v => new RectM(centreX, v, item.Length, item.Width), 0, -_halfY, _halfY, alongX: false, item, face, mirrored: false)
                           ?? Scan(v => new RectM(centreX, v, item.Length, item.Width), 0, -_halfY, _halfY, alongX: false, item, face, mirrored: false, slotsOnly: true)
                           ?? rect;
                }
                item.Rect = rect;
                AddPlaced(item, rect, face);
            }
        }

        /// <summary>
        /// The radius of a ring of <paramref name="count"/> parts <paramref name="width"/> wide (Y) and <paramref name="height"/> tall
        /// (Z) round the axis: neighbours <see cref="LayoutSettings.MountSpacingM"/> apart, and wide enough that no two parts' boxes
        /// overlap both across and up (the validator's overlap test).
        /// </summary>
        double RingRadius(int count, double width, double height)
        {
            double spacing = _s.MountSpacingM;
            double radius = (Math.Max(width, height) + spacing) / (2 * Math.Sin(Math.PI / count));
            for (int tries = 0; tries < 100; tries++)
            {
                bool clear = true;
                for (int a = 0; a < count && clear; a++)
                    for (int b = a + 1; b < count && clear; b++)
                    {
                        double ta = Math.PI / 2 + 2 * Math.PI * a / count, tb = Math.PI / 2 + 2 * Math.PI * b / count;
                        double dy = Math.Abs(radius * (Math.Cos(ta) - Math.Cos(tb))), dz = Math.Abs(radius * (Math.Sin(ta) - Math.Sin(tb)));
                        clear = dy >= width - _s.DistanceToleranceM || dz >= height - _s.DistanceToleranceM;
                    }
                if (clear)
                    return radius;
                radius *= 1.05;
            }
            return radius;
        }

        /// <summary>Port and starboard straddlers along the straight part of each side, fore first.</summary>
        private void PlaceSideStraddlers(List<Item> exposed)
        {
            double f = Math.Clamp(_s.StraddleInsideFraction, 0, 1);
            foreach (var item in exposed.Where(i => i.Kind == LayoutMountKind.Straddle && !i.IsTwin
                                                    && i.Face is LayoutFace.Port or LayoutFace.Starboard))
            {
                double sign = item.Face == LayoutFace.Port ? 1 : -1;
                double centreY = sign * (_halfY - f * item.Width + item.Width / 2);
                PlaceAlongSide(item, centreY);
            }
        }

        // ---- Stage 5: surface and external slots ----

        private void PlaceExternals(List<Item> exposed)
        {
            foreach (var item in exposed.Where(i => i.Kind is LayoutMountKind.External or LayoutMountKind.Surface && !i.IsTwin))
            {
                bool surface = item.Kind == LayoutMountKind.Surface;
                double standoff = surface ? 0 : _s.ExternalStandoffM;
                if (item.Face is LayoutFace.Port or LayoutFace.Starboard)
                {
                    // An engine pod starts out where its plume, however far the hull runs on aft of it, passes clear of the hull; it
                    // then settles in as far as the plume allows.
                    if (LayoutRules.HasPlume(item.Input) && LayoutRules.EffectiveArc(item.Input, item.Kind, new RectM(0, 0, item.Length, item.Width), item.Face, _s) is { } plume)
                        standoff += plume.RangeM * Math.Tan(plume.HalfAngleDeg * Math.PI / 180);
                    double baseY = (surface ? _halfY : _skinBox.MaxY) + standoff;
                    double sign = item.Face == LayoutFace.Port ? 1 : -1;
                    RectM? found = null;
                    for (int k = 0; k < _s.MaxScanRows && found == null; k++)
                    {
                        double centreY = sign * (baseY + k * (item.Width + _s.MountSpacingM) + item.Width / 2);
                        found = TryAlongSide(item, centreY);
                    }
                    if (found == null)
                        PlaceAlongSide(item, sign * (baseY + item.Width / 2));
                    else
                        Commit(item, Settle(item, found.Value));
                }
                else
                {
                    bool fore = item.Face == LayoutFace.Fore;
                    double baseX = fore ? (surface ? _foreX : _skinBox.MaxX) + standoff : (surface ? _aftX : _skinBox.MinX) - standoff;
                    double sign = fore ? 1 : -1;
                    double lo = -Math.Max(0, _halfY - item.Width / 2);
                    double hi = -lo;
                    RectM? found = null;
                    RectM first = default;
                    // A mirrored pair: the port one of the two, clear of its starboard twin, scanning out from the centreline.
                    double pairLo = item.Width / 2 + _s.MountSpacingM / 2;
                    bool paired = item.Twin != null && pairLo <= hi;
                    // Item 47 R3: a fore sensor does not sit on the centreline in front of a fore Command Room's deck.
                    double sensorFrom = 0;
                    if (fore && !paired && item.Input.Category == CoreCategory.Sensors)
                    {
                        var bridge = _items.FirstOrDefault(o => o.Rect != null && o.Face == LayoutFace.Fore && o.Input.DorsalMount && !o.Input.Scanner && Math.Abs(o.Rect.Value.Centre.Y) < 1e-3);
                        if (bridge != null)
                            sensorFrom = Math.Min(hi, bridge.Rect!.Value.Width / 2 + item.Width / 2 + _s.MountSpacingM);
                    }
                    for (int k = 0; k < _s.MaxScanRows && found == null; k++)
                    {
                        double centreX = baseX + sign * (k * (item.Length + _s.MountSpacingM) + item.Length / 2);
                        if (k == 0)
                            first = new RectM(centreX, 0, item.Length, item.Width);
                        found = paired
                            ? Scan(v => new RectM(centreX, v, item.Length, item.Width), pairLo, pairLo, hi, alongX: false, item, item.Face, mirrored: true)
                            : Scan(v => new RectM(centreX, v, item.Length, item.Width), sensorFrom, lo, hi, alongX: false, item, item.Face, mirrored: false);
                    }
                    if (paired && found != null)
                    {
                        Commit(item, Settle(item, found.Value));
                        continue;
                    }
                    // No room for the pair: each goes where it can, as an unpaired slot would.
                    var twin = item.Twin;
                    item.Twin = null;
                    if (paired)
                        found = Scan(v => new RectM(first.Centre.X, v, item.Length, item.Width), 0, lo, hi, alongX: false, item, item.Face, mirrored: false);
                    item.Rect = found != null ? Settle(item, found.Value) : FreeForeAft(item, first.Centre.X, sign, lo, hi);
                    AddPlaced(item, item.Rect.Value, item.Face);
                    if (twin != null)
                    {
                        var spot = Scan(v => new RectM(first.Centre.X, v, twin.Length, twin.Width), 0, lo, hi, alongX: false, twin, twin.Face, mirrored: false);
                        twin.Rect = spot != null ? Settle(twin, spot.Value) : FreeForeAft(twin, first.Centre.X, sign, lo, hi);
                        AddPlaced(twin, twin.Rect.Value, twin.Face);
                    }
                }
            }
        }

        /// <summary>
        /// <paramref name="rect"/>, a free spot for a surface or external slot found against the working box, moved straight in
        /// toward the hull as far as it can go: a surface slot until it sits on the contoured armor, an external until it stands
        /// <see cref="LayoutSettings.ExternalStandoffM"/> off the skin (or the armor). It stops short where it would meet a slot or
        /// an arc, or its own arc would cross the hull. A port slot with a starboard twin moves only as far as both can.
        /// </summary>
        private RectM Settle(Item item, RectM rect)
        {
            if (_armorContour == null || item.Face is not (LayoutFace.Port or LayoutFace.Starboard or LayoutFace.Fore or LayoutFace.Aft))
                return rect;
            bool surface = item.Kind == LayoutMountKind.Surface;
            var hull = surface ? _armorContour : _skinContour ?? _armorContour;
            double standoff = surface ? 0 : Math.Max(0, _s.ExternalStandoffM);
            var inward = LayoutRules.Direction(item.Face) * -1;
            var mirrorFace = item.Face switch
            {
                LayoutFace.Port => LayoutFace.Starboard,
                LayoutFace.Starboard => LayoutFace.Port,
                _ => item.Face, // a fore or aft pair mirrors across the centreline on its own face
            };

            double Reach(RectM r, Vec2 dir)
            {
                var span = hull.Bounds.Union(r);
                double far = span.Length + span.Width;
                double t = LayoutSnap.HullContact(r, dir * far, hull);
                return double.IsPositiveInfinity(t) ? 0 : t * far - standoff;
            }
            double reach = Reach(rect, inward);
            if (item.Twin != null)
                reach = Math.Min(reach, Reach(rect.MirroredY, inward with { Y = -inward.Y }));
            if (!(reach > _s.DistanceToleranceM))
                return rect;

            bool Fits(RectM r, LayoutFace face)
            {
                if (hull.IntersectionArea(r) > _s.AreaToleranceM2 || Blockers(r, item, face, alongX: face is LayoutFace.Port or LayoutFace.Starboard).Count > 0)
                    return false;
                var arc = LayoutRules.EffectiveArc(item.Input, item.Kind, r, face, _s);
                return arc == null || _armorContour.IntersectionArea(LayoutRules.ArcPolygon(r, arc.Value)) <= _s.AreaToleranceM2;
            }
            bool FitsAt(double d)
            {
                var r = rect with { Centre = rect.Centre + inward * d };
                return Fits(r, item.Face) && (item.Twin == null || Fits(r.MirroredY, mirrorFace));
            }
            if (!FitsAt(0))
                return rect;
            if (FitsAt(reach))
                return rect with { Centre = rect.Centre + inward * reach };
            double lo = 0, hi = reach;
            for (int i = 0; i < 40 && hi - lo > _s.DistanceToleranceM; i++)
            {
                double mid = (lo + hi) / 2;
                if (FitsAt(mid))
                    lo = mid;
                else
                    hi = mid;
            }
            return rect with { Centre = rect.Centre + inward * lo };
        }

        /// <summary>Place on a side at <paramref name="centreY"/>, scanning fore to aft; falls back to <see cref="FreeAlongSide"/>.</summary>
        private void PlaceAlongSide(Item item, double centreY)
        {
            var found = TryAlongSide(item, centreY);
            Commit(item, found ?? FreeAlongSide(item, centreY));
        }

        /// <summary>
        /// The fallback when no spot on a side keeps every arc clear: the first spot that at least overlaps no placed slot,
        /// moving out from the hull row by row past whatever is in the way.
        /// </summary>
        private RectM FreeAlongSide(Item item, double centreY)
        {
            var (lo, hi, start) = SideRange(item);
            double sign = item.Face == LayoutFace.Starboard ? -1 : 1;
            for (int guard = 0; guard <= _rects.Count; guard++)
            {
                double y = centreY;
                var found = Scan(v => new RectM(v, y, item.Length, item.Width), start, lo, hi, alongX: true, item, item.Face, mirrored: item.Twin != null, slotsOnly: true,
                    nearStart: Amidships(item));
                if (found != null)
                    return found.Value;
                var band = RectM.FromMinMax(lo - item.Length / 2, y - item.Width / 2, hi + item.Length / 2, y + item.Width / 2);
                var inBand = _rects.Where(r => r.OverlapArea(band) > _s.AreaToleranceM2).ToList();
                if (inBand.Count == 0)
                    break;
                centreY = sign > 0 ? inBand.Max(r => r.MaxY) + _s.MountSpacingM + item.Width / 2 : inBand.Min(r => r.MinY) - _s.MountSpacingM - item.Width / 2;
            }
            return new RectM(start, centreY, item.Length, item.Width);
        }

        /// <summary>
        /// The fallback when no row on the fore or aft face keeps every arc clear: the first spot that at least overlaps no
        /// placed slot, moving out from the hull (<paramref name="sign"/> +1 fore, -1 aft) row by row past whatever is in the way.
        /// </summary>
        private RectM FreeForeAft(Item item, double centreX, double sign, double lo, double hi)
        {
            for (int guard = 0; guard <= _rects.Count; guard++)
            {
                double x = centreX;
                var found = Scan(v => new RectM(x, v, item.Length, item.Width), 0, lo, hi, alongX: false, item, item.Face, mirrored: false, slotsOnly: true);
                if (found != null)
                    return found.Value;
                var band = RectM.FromMinMax(x - item.Length / 2, lo - item.Width / 2, x + item.Length / 2, hi + item.Width / 2);
                var inBand = _rects.Where(r => r.OverlapArea(band) > _s.AreaToleranceM2).ToList();
                if (inBand.Count == 0)
                    break;
                centreX = sign > 0 ? inBand.Max(r => r.MaxX) + _s.MountSpacingM + item.Length / 2 : inBand.Min(r => r.MinX) - _s.MountSpacingM - item.Length / 2;
            }
            return new RectM(centreX, 0, item.Length, item.Width);
        }

        private RectM? TryAlongSide(Item item, double centreY)
        {
            var (lo, hi, start) = SideRange(item);
            RectM? Along(List<RectM>? keepOff) => Scan(v => new RectM(v, centreY, item.Length, item.Width), start, lo, hi, alongX: true, item, item.Face,
                mirrored: item.Twin != null, nearStart: Amidships(item), keepOff: keepOff);
            // A gun keeps off the sides of the cargo holds and fuel tanks, where shuttles come alongside, when it finds room elsewhere.
            var docks = item.Input.Category != CoreCategory.Weapons ? new List<RectM>()
                : _items.Where(i => i.Rect != null && i.Kind == LayoutMountKind.Internal && i.Input.Category is CoreCategory.Cargo or CoreCategory.Fuel).Select(i => i.Rect!.Value).ToList();
            return (docks.Count > 0 ? Along(docks) : null) ?? Along(null);
        }

        /// <summary>
        /// Centre-X range that keeps the item on the straight part of the side, and where the scan starts (the fore end). A
        /// straddler also stays behind a rounded or blunt nose and ahead of such a stern, when it fits there, so its armour line
        /// meets a straight side; surface and external slots are settled onto the curve instead.
        /// On a hull too short for the surface and external slots bound for this side (a probe with two pairs of solar wings),
        /// they may run out to the hull's ends, so half of each still lies beside the hull, and the scan starts where the row
        /// of them, centred on the hull, begins; otherwise the second pair would be pushed out past the tips of the first.
        /// </summary>
        private (double Lo, double Hi, double Start) SideRange(Item item)
        {
            var (lo, hi, start) = StyleRange(item);
            if (Window(item) is not { } window)
                return (lo, hi, start);
            // Ship designer 1224: only where the parts list lets it stand, off the straight part of the side if it must. An engine pod
            // goes as far aft as it may.
            double least = Math.Max(lo, window.Lo), most = Math.Min(hi, window.Hi);
            if (least > most)
                least = most = Math.Clamp((lo + hi) / 2, window.Lo, window.Hi);
            return (least, most, LayoutRules.HasPlume(item.Input) ? least : Math.Clamp(start, least, most));
        }

        /// <summary><see cref="SideRange"/> as the style has it, without the parts list's order.</summary>
        private (double Lo, double Hi, double Start) StyleRange(Item item)
        {
            double lo = _aftX + _chamfer + item.Length / 2;
            double hi = _foreX - _chamfer - item.Length / 2;
            if (item.Kind == LayoutMountKind.Straddle)
            {
                double capLo = Math.Max(_aftX + _chamfer, _sternBase) + item.Length / 2;
                double capHi = Math.Min(_foreX - _chamfer, _noseBase) - item.Length / 2;
                if (capLo <= capHi)
                    (lo, hi) = (capLo, capHi);
            }
            if (item.Kind is LayoutMountKind.External or LayoutMountKind.Surface)
            {
                var row = _items.Where(i => i.Kind is LayoutMountKind.External or LayoutMountKind.Surface
                                            && !i.IsTwin && !i.IsPinned && !i.IsMount && i.Face == item.Face).ToList();
                double needed = row.Sum(i => i.Length) + _s.MountSpacingM * (row.Count - 1);
                if (needed > _foreX - _aftX - 2 * _chamfer + _s.DistanceToleranceM)
                {
                    double mid = (_aftX + _foreX) / 2;
                    return (_aftX, _foreX, Math.Clamp(mid + needed / 2 - item.Length / 2, _aftX, _foreX));
                }
            }
            if (lo > hi)
                lo = hi = (_aftX + _foreX) / 2;
            // A side weapon aims amidships (item 11): its scan starts at the middle of the hull, unless a spinal mount draws the
            // weapons to the bow. A side solar panel (job solar-mounts-layout-1219) starts at the middle of the fuel tanks.
            if (item.Input.Category == CoreCategory.Solar)
                return (lo, hi, Math.Clamp(SolarX(), lo, hi));
            if (Amidships(item))
                return (lo, hi, Math.Clamp((_aftX + _foreX) / 2, lo, hi));
            return (lo, hi, hi);
        }

        /// <summary>
        /// Where along the ship a side solar panel goes first (job solar-mounts-layout-1219, as <see cref="SpineMounts.TargetX"/>):
        /// the middle of the fuel tanks' span; with none, the middle of the hull.
        /// </summary>
        private double SolarX()
        {
            var fuel = _items.Where(i => i.Input.Category == CoreCategory.Fuel && i.Rect != null).Select(i => i.Rect!.Value).ToList();
            return fuel.Count > 0 ? (fuel.Min(r => r.MinX) + fuel.Max(r => r.MaxX)) / 2 : (_aftX + _foreX) / 2;
        }

        /// <summary>
        /// A part on a side placed from its start out (nearest it first) instead of from the bow: a small weapon (amidships) or a
        /// solar panel (the middle of the fuel tanks), or an engine pod (as far aft as the list lets it stand).
        /// </summary>
        private bool Amidships(Item item)
            => item.Face is LayoutFace.Port or LayoutFace.Starboard
               && (item.Input.Category == CoreCategory.Solar || LayoutRules.HasPlume(item.Input) || item.Input.Category == CoreCategory.Weapons && !_spinal);

        private void Commit(Item item, RectM rect)
        {
            item.Rect = rect;
            AddPlaced(item, rect, item.Face);
            if (item.Twin != null)
            {
                item.Twin.Rect = rect.MirroredY;
                AddPlaced(item.Twin, rect.MirroredY, item.Twin.Face);
            }
        }

        // ---- Stage 6: mounts ----

        /// <summary>
        /// Places every mount whose target is placed, against the target's outward edge. Before the externals
        /// (<paramref name="final"/> false) mounts on unplaced targets wait; on the final pass every mount must resolve.
        /// </summary>
        private void PlaceMounts(bool final)
        {
            var pending = _items.Where(i => i.IsMount && i.Rect == null).ToList();
            while (pending.Count > 0)
            {
                bool progress = false;
                foreach (var item in pending.ToList())
                {
                    var target = _byId[item.Input.MountedOnSlotId!];
                    if (target.Rect == null)
                        continue;
                    var t = target.Rect.Value;
                    var face = LayoutRules.FaceOf(t, _box);
                    var rect = face switch
                    {
                        LayoutFace.Port => new RectM(t.Centre.X, t.MaxY + item.Width / 2, item.Length, item.Width),
                        LayoutFace.Starboard => new RectM(t.Centre.X, t.MinY - item.Width / 2, item.Length, item.Width),
                        LayoutFace.Fore => new RectM(t.MaxX + item.Length / 2, t.Centre.Y, item.Length, item.Width),
                        _ => new RectM(t.MinX - item.Length / 2, t.Centre.Y, item.Length, item.Width),
                    };
                    item.Face = face;
                    item.Rect = rect;
                    AddPlaced(item, rect, face);
                    pending.Remove(item);
                    progress = true;
                }
                if (!progress)
                {
                    if (!final)
                        return;
                    throw new InvalidOperationException("Mount chain could not be resolved: " + string.Join(", ", pending.Select(p => p.Id)));
                }
            }
        }

        // ---- Stage 7: the contoured armor ----

        /// <summary>
        /// The armor outline round the placed slots, standing <paramref name="extra"/> metres off the armor's outer face
        /// (the spaced-armor gap for the skin). A straddler crosses on the face it was placed on; a pinned one on the face of the
        /// working box it is nearest. With a rounded or blunt end, the end is a cap round the internals and the slots it holds.
        /// </summary>
        private Polygon2 Contour(double extra)
            => HullContour.Outline(Parts(), _clear, _armor, _s.StraddleInsideFraction, extra, _ends);

        /// <summary>Every placed slot as the contour sees it.</summary>
        private List<HullPart> Parts() => _items.Where(i => i.Rect != null).Select(i =>
        {
            var face = i.Kind != LayoutMountKind.Straddle ? LayoutFace.None : i.Face != LayoutFace.None ? i.Face : LayoutRules.FaceOf(i.Rect!.Value, _box);
            return new HullPart(i.Rect!.Value, i.Kind == LayoutMountKind.Straddle ? LayoutRules.HullKind(i.Input, face) : i.Kind, face, i.Input.Pinned);
        }).ToList();

        // ---- Free-space search ----

        private void AddPlaced(Item item, RectM rect, LayoutFace face)
        {
            _rects.Add(rect);
            if (face == LayoutFace.None)
                return;
            var arc = LayoutRules.EffectiveArc(item.Input, item.Kind, rect, face, _s);
            if (arc != null)
                _arcs.Add(LayoutRules.ArcPolygon(rect, arc.Value));
        }

        /// <summary>
        /// What stops <paramref name="rect"/> going here, as boxes to jump past along the scan axis: placed slots it overlaps,
        /// the part of any arc it sits in, and placed slots that would sit in its own arc. Arcs are clipped to the band the rect
        /// sweeps along the axis, so a widening cone blocks only as much as it really covers there. With <paramref name="slotsOnly"/>
        /// only the placed slots count.
        /// </summary>
        private List<RectM> Blockers(RectM rect, Item item, LayoutFace face, bool alongX, bool slotsOnly = false)
        {
            const double far = 1e6;
            RectM Band(RectM r) => alongX ? RectM.FromMinMax(-far, r.MinY, far, r.MaxY) : RectM.FromMinMax(r.MinX, -far, r.MaxX, far);

            var blockers = new List<RectM>();
            foreach (var placed in _rects)
            {
                if (placed.OverlapArea(rect) > _s.AreaToleranceM2)
                    blockers.Add(placed);
            }
            if (slotsOnly)
                return blockers;
            foreach (var arc in _arcs)
            {
                if (arc.IntersectionArea(rect) > _s.AreaToleranceM2)
                    blockers.Add(arc.ClippedBounds(Band(rect)) ?? arc.Bounds);
            }
            var own = LayoutRules.EffectiveArc(item.Input, item.Kind, rect, face, _s);
            if (own != null)
            {
                var ownPolygon = LayoutRules.ArcPolygon(rect, own.Value);
                foreach (var placed in _rects)
                {
                    if (ownPolygon.IntersectionArea(placed) > _s.AreaToleranceM2)
                    {
                        // Express the blocker so that moving the rect past it also moves the arc past it.
                        var ownBox = ownPolygon.ClippedBounds(Band(placed)) ?? ownPolygon.Bounds;
                        blockers.Add(RectM.FromMinMax(
                            placed.MinX - (ownBox.MaxX - rect.MaxX), placed.MinY - (ownBox.MaxY - rect.MaxY),
                            placed.MaxX + (rect.MinX - ownBox.MinX), placed.MaxY + (rect.MinY - ownBox.MinY)));
                    }
                }
            }
            return blockers;
        }

        /// <summary>
        /// Best-first search along one axis for a free position. Candidates start at <paramref name="start"/>; each blocker adds the
        /// positions just past either end of it. Along X the fore-most candidate is tried first; along Y the one nearest the centreline
        /// (port before starboard). With <paramref name="mirrored"/> the mirror image across the centreline must be free too.
        /// </summary>
        /// <param name="keepOff">Along X, parts whose whole stretch of the ship is kept clear of too.</param>
        /// <param name="nearStart">Along X, try the candidate nearest <paramref name="start"/> first (fore of two as far), not the fore-most.</param>
        private RectM? Scan(Func<double, RectM> rectAt, double start, double lo, double hi, bool alongX, Item item, LayoutFace face, bool mirrored,
            bool slotsOnly = false, bool nearStart = false, List<RectM>? keepOff = null)
        {
            var candidates = new List<double> { Math.Clamp(start, lo, hi) };
            var seen = new List<double>(candidates);
            for (int iteration = 0; iteration < _s.MaxScanCandidates && candidates.Count > 0; iteration++)
            {
                double v = alongX
                    ? nearStart ? candidates.OrderBy(c => Math.Abs(c - start)).ThenByDescending(c => c).First() : candidates.Max()
                    : candidates.OrderBy(Math.Abs).ThenByDescending(c => c).First();
                candidates.Remove(v);
                var rect = rectAt(v);
                var blockers = Blockers(rect, item, face, alongX, slotsOnly);
                if (mirrored)
                {
                    var mirrorFace = face == LayoutFace.Port ? LayoutFace.Starboard : face == LayoutFace.Starboard ? LayoutFace.Port : face;
                    blockers.AddRange(Blockers(rect.MirroredY, item, mirrorFace, alongX, slotsOnly).Select(b => b.MirroredY));
                }
                if (keepOff != null)
                    blockers.AddRange(keepOff.Where(k => Math.Min(k.MaxX, rect.MaxX) - Math.Max(k.MinX, rect.MinX) > _s.DistanceToleranceM));
                if (blockers.Count == 0)
                    return rect;
                foreach (var b in blockers)
                {
                    double half = alongX ? rect.Length / 2 : rect.Width / 2;
                    double bMin = alongX ? b.MinX : b.MinY;
                    double bMax = alongX ? b.MaxX : b.MaxY;
                    foreach (var next in new[] { bMax + _s.MountSpacingM + half, bMin - _s.MountSpacingM - half })
                    {
                        if (next < lo - _s.DistanceToleranceM || next > hi + _s.DistanceToleranceM)
                            continue;
                        if (seen.Any(s => Math.Abs(s - next) <= _s.DistanceToleranceM))
                            continue;
                        seen.Add(next);
                        candidates.Add(next);
                    }
                }
            }
            return null;
        }
    }
}
